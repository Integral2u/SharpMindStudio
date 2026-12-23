using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using SharpMind.Data.Sources;
using SharpMind.Studio.Core.Compute;
using SharpMind.Studio.Core.Inference;
using SharpMind.Studio.Core.Serialization;
using SharpMind.Studio.Core.Storage;
using SharpMind.Studio.Core.Training;
using SharpMind.Training;

namespace SharpMind.Studio.Services;

/// <summary>
/// Owns the one training run Studio can execute at a time. The UI creates or
/// loads a <see cref="TrainingJobSettings"/>, calls <see cref="Start"/>, and
/// reads progress snapshots while <see cref="Changed"/> fires from the run
/// thread. All shared state is guarded so a Blazor circuit can poll it safely.
/// </summary>
public sealed class StudioTrainingService : IDisposable
{
    private readonly ComputeProviderService _compute;
    private readonly Lock _gate = new();
    private readonly List<string> _log = [];
    private readonly List<TrainingCurvePoint> _curve = [];
    private IReadOnlyList<TrainingRunSummary>? _historyCache;
    private readonly Stopwatch _clock = new();
    private TimeSpan _elapsedOffset = TimeSpan.Zero;
    private const int MaxPollFailures = 30;
    private static readonly TimeSpan RemotePollTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan MaxPollFailureDuration = TimeSpan.FromMinutes(2);

    private CancellationTokenSource? _cts;

    private TrainingJobSettings? _job;
    private TrainingJobSettings? _draft;
    private TrainingRunResult? _result;
    private Task? _run;    private string _status = "No training run yet.";
    private string? _error;
    private string? _exportPath;
    private string? _adapterPath;
    private string? _remoteProviderId;
    private string? _remoteJobId;
    private float _progress;
    private int _currentStep;
    private int _totalSteps;
    private double? _loss;
    private double? _valLoss;
    private double? _learningRate;
    private double? _gradNorm;
    private double? _tokensPerSecond;
    private double? _bestValLoss;
    private int? _bestValStep;
    private bool _running;
    private bool _attachedRemote;
    private volatile bool _detached;

    public event Action? Changed;

    public StudioTrainingService(ComputeProviderService compute)
    {
        _compute = compute ?? throw new ArgumentNullException(nameof(compute));
    }

    /// <summary>The Compute host used by the current remote run, if any.</summary>
    public string? RemoteProviderId { get { lock (_gate) return _remoteProviderId; } }
    public string? RemoteJobId { get { lock (_gate) return _remoteJobId; } }
    public bool IsRemoteRun => RemoteProviderId is not null;
    public bool IsAttachedRemote { get { lock (_gate) return _attachedRemote; } }

    public bool IsRunning { get { lock (_gate) return _running; } }
    public string Status { get { lock (_gate) return _status; } }
    public string? Error { get { lock (_gate) return _error; } }
    public string? ExportPath { get { lock (_gate) return _exportPath; } }
    public string? AdapterPath { get { lock (_gate) return _adapterPath; } }
    public TrainingJobSettings? Job { get { lock (_gate) return _job; } }
    public TrainingRunResult? Result { get { lock (_gate) return _result; } }

    /// <summary>
    /// Unsaved New-model editor state, kept on the singleton so switching tabs
    /// does not throw away a half-configured job. In-memory only; Start/Save
    /// still write the `.smmt`.
    /// </summary>
    public TrainingJobSettings? Draft
    {
        get { lock (_gate) return _draft; }
        set { lock (_gate) _draft = value; }
    }

    /// <summary>The Improve form's values, kept across page navigation.</summary>
    public FineTuneDraft? FineTuneDraft { get; set; }

    /// <summary>
    /// The architecture template last sent from the Model visualizer. The New
    /// model editor can re-apply it after other fields change.
    /// </summary>
    public ModelArchitectureTemplate? PendingTemplate { get; set; }

    /// <summary>Build-map planner selection, kept across tab switches.</summary>
    public PlannerStart PlannerStart { get; set; } = PlannerStart.Nothing;

    /// <summary>Plain-language intake behind the planner rules.</summary>
    public PlannerIntake Intake { get; set; } = new();

    /// <summary>Build-map goals; mutable so the panel can toggle them.</summary>
    public HashSet<PlannerGoal> PlannerGoals { get; } = [];
    public float Progress { get { lock (_gate) return _progress; } }
    public int CurrentStep { get { lock (_gate) return _currentStep; } }
    public int TotalSteps { get { lock (_gate) return _totalSteps; } }
    public double? Loss { get { lock (_gate) return _loss; } }
    public double? ValLoss { get { lock (_gate) return _valLoss; } }
    public double? LearningRate { get { lock (_gate) return _learningRate; } }
    public double? GradNorm { get { lock (_gate) return _gradNorm; } }
    public double? TokensPerSecond { get { lock (_gate) return _tokensPerSecond; } }
    public double? BestValLoss { get { lock (_gate) return _bestValLoss; } }
    public int? BestValStep { get { lock (_gate) return _bestValStep; } }
    public TimeSpan Elapsed
    {
        get
        {
            lock (_gate)
            {
                TimeSpan value = _clock.Elapsed + _elapsedOffset;
                return value < TimeSpan.Zero ? TimeSpan.Zero : value;
            }
        }
    }
    public IReadOnlyList<string> Log { get { lock (_gate) return [.. _log]; } }

    /// <summary>Logged steps in order, for the live loss curve.</summary>
    public IReadOnlyList<TrainingCurvePoint> Curve { get { lock (_gate) return [.. _curve]; } }

    public IReadOnlyList<string> SavedJobs
    {
        get
        {
            try { return TrainingJobSettings.ListSaved(); }
            catch { return []; }
        }
    }

    /// <summary>Persisted run history, newest first. Cached until a run finishes.</summary>
    public IReadOnlyList<TrainingRunSummary> RunHistory
    {
        get
        {
            lock (_gate)
            {
                if (_historyCache is null) _historyCache = TrainingRunStore.List();
                return _historyCache;
            }
        }
    }

    public void DeleteRun(string path)
    {
        TrainingRunStore.Delete(path);
        lock (_gate) _historyCache = null;
        Changed?.Invoke();
    }

    public void RefreshRunHistory()
    {
        lock (_gate) _historyCache = null;
        Changed?.Invoke();
    }

    public string Folder => TrainingJobSettings.DefaultFolder;

    /// <summary>User-saved pretrain and LoRA playbooks under Training/playbooks.</summary>
    public TrainingPlaybookStore Playbooks { get; } =
        new(Path.Combine(StudioPaths.Training, "playbooks"));

    /// <summary>Starts a run. Returns false when one is already running.</summary>
    public bool Start(TrainingJobSettings job, string pluginsFolder, string? computeProviderId = null)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (job.NumLoops > 1)
            throw new NotSupportedException(LoopedModelPolicy.TrainingMessage);
        if (job.IsFineTune && TrainingJobValidation.LoopedBaseModelError(job.BaseModelPath) is { } looped)
            throw new NotSupportedException(looped);

        lock (_gate)
        {
            if (_running) return false;

            _job = job;
            _result = null;
            _error = null;
            _exportPath = null;
            _adapterPath = null;
            _progress = 0;
            _currentStep = 0;
            _totalSteps = Math.Max(1, job.TotalSteps);
            _loss = _valLoss = _learningRate = _gradNorm = _tokensPerSecond = null;
            _bestValLoss = null;
            _bestValStep = null;
            _remoteProviderId = computeProviderId;
            _remoteJobId = null;
            _attachedRemote = false;
            _detached = false;
            _status = computeProviderId is null
                ? "Preparing training…"
                : "Preparing remote training…";
            _log.Clear();
            _curve.Clear();
            _running = true;
            _elapsedOffset = TimeSpan.Zero;
            _clock.Restart();
            _cts = new CancellationTokenSource();
        }

        SaveWorkingCopy(job);
        _run = computeProviderId is null
            ? Task.Run(() => RunCoreAsync(job, pluginsFolder, _cts.Token))
            : Task.Run(() => RunRemoteCoreAsync(job, computeProviderId, _cts.Token));
        Changed?.Invoke();
        return true;
    }

    public void Cancel()
    {
        string? providerId = null;
        string? remoteId = null;
        lock (_gate)
        {
            if (!_running || _cts is null) return;
            if (!_cts.IsCancellationRequested)
            {
                _cts.Cancel();
                _status = "Interrupting — saving a checkpoint, then stopping…";
                providerId = _remoteProviderId;
                remoteId = _remoteJobId;
            }
        }

        if (providerId is not null && remoteId is not null
            && _compute.Resolve(providerId) is { } provider)
        {
            _ = Task.Run(async () =>
            {
                try { await _compute.Client.CancelJobAsync(provider, remoteId); }
                catch { }
            });
        }

        Changed?.Invoke();
    }

    /// <summary>
    /// Stops following an attached host job without cancelling it on the host.
    /// A run started in Studio keeps its normal Interrupt/Cancel controls.
    /// </summary>
    public void Detach()
    {
        lock (_gate)
        {
            if (!_running || !_attachedRemote || _cts is null) return;
            _detached = true;
            _cts.Cancel();
        }
        Changed?.Invoke();
    }

    /// <summary>
    /// Follows a training job that is already running on a Compute host, for
    /// example one started before Studio opened or from another client. The
    /// live panel reads its progress and logs, and the export is downloaded to
    /// <paramref name="localExportPath"/> when the host finishes.
    /// Returns false when Studio is already following another run.
    /// </summary>
    public async Task<bool> AttachRemoteJobAsync(
        string providerId,
        string jobId,
        string? localExportPath = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(providerId) || string.IsNullOrWhiteSpace(jobId))
            return false;

        ComputeProvider provider = _compute.Resolve(providerId)
            ?? throw new InvalidOperationException("The Compute host was not found.");
        if (!provider.IsUsable)
            throw new InvalidOperationException(
                "The Compute host needs a URL and token. Add them in Settings → Providers.");

        ComputeJob snapshot = await _compute.Client
            .GetJobAsync(provider, jobId, cancellationToken)
            .ConfigureAwait(false);
        IReadOnlyList<string> logs = await _compute.Client
            .GetJobLogAsync(provider, jobId, cancellationToken)
            .ConfigureAwait(false);

        string exportPath = string.IsNullOrWhiteSpace(localExportPath)
            ? Path.Combine(
                TrainingJobSettings.DefaultFolder,
                $"host-{Sanitize(jobId)}.smm")
            : localExportPath;
        int totalSteps = ParseTotalSteps(logs);
        if (totalSteps <= 0) totalSteps = Math.Max(1, snapshot.Step ?? 1);

        CancellationToken token;
        lock (_gate)
        {
            if (_running) return false;

            _job = null;
            _result = null;
            _error = null;
            _exportPath = null;
            _adapterPath = null;
            _progress = (float)Math.Clamp(snapshot.Progress, 0, 1);
            _currentStep = snapshot.Step ?? 0;
            _totalSteps = totalSteps;
            _loss = snapshot.Loss;
            _valLoss = snapshot.ValLoss;
            _learningRate = snapshot.LearningRate;
            _gradNorm = snapshot.GradNorm;
            _tokensPerSecond = snapshot.TokensPerSecond;
            _elapsedOffset = snapshot.ElapsedSeconds is { } elapsed
                ? TimeSpan.FromSeconds(Math.Max(0, elapsed))
                : TimeSpan.Zero;
            _bestValLoss = snapshot.ValLoss;
            _bestValStep = snapshot.ValLoss is not null ? snapshot.Step : null;
            _remoteProviderId = providerId;
            _remoteJobId = jobId;
            _attachedRemote = true;
            _detached = false;
            _status = snapshot.Step is int current
                ? $"Remote {snapshot.Status} · step {current}"
                : $"Remote {snapshot.Status}…";
            _log.Clear();
            _log.AddRange(logs);
            _curve.Clear();
            if (snapshot.Step is int curveStep)
            {
                _curve.Add(new TrainingCurvePoint(
                    curveStep, snapshot.Loss ?? 0, 0, snapshot.ValLoss));
            }
            _running = true;
            _clock.Restart();
            _cts = new CancellationTokenSource();
            token = _cts.Token;
        }

        AddLog($"Opened host job {jobId} on {provider.Name}.");
        _run = Task.Run(() => RunAttachedRemoteCoreAsync(
            providerId, jobId, exportPath, logs.Count, token));
        Changed?.Invoke();
        return true;
    }

    private async Task RunAttachedRemoteCoreAsync(
        string providerId,
        string jobId,
        string localExportPath,
        int lastLogCount,
        CancellationToken cancellationToken)
    {
        TrainingRunResult result;
        int lastStep = 0;
        bool connectionLost = false;
        bool downloadFailed = false;
        int consecutiveFailures = 0;
        string? lastPollError = null;
        DateTimeOffset? failureSince = null;
        string? lastLogError = null;
        try
        {
            ComputeProvider provider = _compute.Resolve(providerId)
                ?? throw new InvalidOperationException("The Compute host was not found.");
            while (true)
            {
                await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken).ConfigureAwait(false);
                ComputeJob state;
                try
                {
                    state = await GetRemoteJobAsync(provider, jobId, cancellationToken)
                        .ConfigureAwait(false);
                    if (consecutiveFailures > 0)
                    {
                        AddLog($"Reconnected to {provider.Name}.");
                        consecutiveFailures = 0;
                        lastPollError = null;
                        failureSince = null;
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    consecutiveFailures++;
                    failureSince ??= DateTimeOffset.UtcNow;
                    if (!string.Equals(lastPollError, ex.Message, StringComparison.Ordinal))
                    {
                        lastPollError = ex.Message;
                        AddLog($"Remote status check failed (will retry): {ex.Message}");
                    }
                    bool expired = consecutiveFailures >= MaxPollFailures
                        || DateTimeOffset.UtcNow - failureSince >= MaxPollFailureDuration;
                    if (expired)
                    {
                        connectionLost = true;
                        result = new TrainingRunResult
                        {
                            Success = false,
                            Error = $"Lost contact with {provider.Name} while checking {jobId}. "
                                + "The job may still be running on the host; refresh or reopen "
                                + $"Training to reconnect. Last error: {lastPollError}",
                            FinalStep = lastStep,
                        };
                        break;
                    }

                    lock (_gate)
                    {
                        _status = $"Remote connection issue · retrying ({consecutiveFailures})";
                    }
                    Changed?.Invoke();
                    continue;
                }

                lastStep = state.Step ?? lastStep;

                lock (_gate)
                {
                    _progress = (float)Math.Clamp(state.Progress, 0, 1);
                    if (state.Step is int step) _currentStep = step;
                    if (state.Loss is { } loss) _loss = loss;
                    if (state.LearningRate is { } learningRate) _learningRate = learningRate;
                    if (state.GradNorm is { } gradNorm) _gradNorm = gradNorm;
                    if (state.TokensPerSecond is { } tokensPerSecond)
                        _tokensPerSecond = tokensPerSecond;
                    if (state.ElapsedSeconds is { } elapsedSeconds)
                    {
                        _elapsedOffset = TimeSpan.FromSeconds(Math.Max(0, elapsedSeconds))
                            - _clock.Elapsed;
                    }
                    if (state.ValLoss is { } valLoss)
                    {
                        _valLoss = valLoss;
                        if (_bestValLoss is null || valLoss < _bestValLoss)
                        {
                            _bestValLoss = valLoss;
                            _bestValStep = state.Step ?? _bestValStep;
                        }
                    }
                    if (state.Step is int curveStep
                        && (_curve.Count == 0 || curveStep > _curve[^1].Step))
                    {
                        _curve.Add(new TrainingCurvePoint(
                            curveStep,
                            state.Loss ?? 0,
                            0,
                            state.ValLoss));
                    }
                    _status = state.Step is int current
                        ? $"Remote {state.Status} · step {current}"
                        : $"Remote {state.Status}…";
                }
                Changed?.Invoke();

                try
                {
                    IReadOnlyList<string> logs = await GetRemoteJobLogsAsync(
                        provider, jobId, cancellationToken).ConfigureAwait(false);
                    lastLogError = null;
                    if (logs.Count > lastLogCount)
                    {
                        for (int i = lastLogCount; i < logs.Count; i++)
                            AddLog(logs[i]);
                        lastLogCount = logs.Count;
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    if (!string.Equals(lastLogError, ex.Message, StringComparison.Ordinal))
                    {
                        lastLogError = ex.Message;
                        AddLog($"Remote log check failed (will retry): {ex.Message}");
                    }
                }

                if (string.Equals(state.Status, "succeeded", StringComparison.OrdinalIgnoreCase))
                {
                    AddLog("Downloading the trained model.");
                    try
                    {
                        await DownloadArtifactWithRetryAsync(
                            provider, jobId, localExportPath, artifact: null, cancellationToken)
                            .ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        downloadFailed = true;
                        result = new TrainingRunResult
                        {
                            Success = false,
                            Error = "The remote job finished, but downloading the model failed: "
                                + $"{ex.GetType().Name}: {ex.Message}",
                            FinalStep = lastStep,
                        };
                        break;
                    }
                    lock (_gate)
                    {
                        result = new TrainingRunResult
                        {
                            Success = true,
                            ExportPath = localExportPath,
                            FinalStep = lastStep,
                            BestValLoss = _bestValLoss,
                            BestValStep = _bestValStep,
                        };
                    }
                    break;
                }

                if (state.Status is "failed" or "cancelled")
                {
                    result = new TrainingRunResult
                    {
                        Success = false,
                        Error = state.Error ?? state.Status,
                        FinalStep = lastStep,
                    };
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (_detached)
        {
            lock (_gate)
            {
                _running = false;
                _result = null;
                _error = null;
                _exportPath = null;
                _adapterPath = null;
                _status = "Stopped watching the host job. It continues on the compute host.";
                _clock.Stop();
                _cts?.Dispose();
                _cts = null;
                _attachedRemote = false;
                _detached = false;
                _remoteProviderId = null;
                _remoteJobId = null;
                _job = null;
            }
            Changed?.Invoke();
            return;
        }
        catch (OperationCanceledException)
        {
            result = new TrainingRunResult
            {
                Success = false,
                Error = "cancelled",
                FinalStep = lastStep,
            };
        }
        catch (Exception ex)
        {
            result = new TrainingRunResult
            {
                Success = false,
                Error = $"{ex.GetType().Name}: {ex.Message}",
                FinalStep = lastStep,
            };
            AddLog($"Remote training failed: {result.Error}");
        }

        lock (_gate)
        {
            _running = false;
            _result = result;
            _error = result.Success ? null : result.Error;
            _exportPath = result.Success ? result.ExportPath : null;
            _adapterPath = null;
            _attachedRemote = false;
            _detached = false;
            _status = result.Success
                ? $"Finished on the remote host at step {result.FinalStep}. Model downloaded."
                : connectionLost
                    ? "Lost contact with the remote host. The job may still be running."
                    : downloadFailed
                        ? "Remote job finished, but the model download failed."
                        : string.Equals(result.Error, "cancelled", StringComparison.OrdinalIgnoreCase)
                            ? "Remote training cancelled."
                            : "Remote training failed.";
            _clock.Stop();
            _cts?.Dispose();
            _cts = null;
            _historyCache = null;
        }

        Changed?.Invoke();
    }

    private static int ParseTotalSteps(IReadOnlyList<string> logs)
    {
        foreach (string line in logs)
        {
            int value = NumberAfter(line, "Training ");
            if (value > 0) return value;
            value = NumberAfter(line, "Continuing to step ");
            if (value > 0) return value;
        }
        return 0;
    }

    private static int NumberAfter(string line, string prefix)
    {
        int index = line.IndexOf(prefix, StringComparison.Ordinal);
        if (index < 0) return 0;
        index += prefix.Length;
        int start = index;
        while (index < line.Length && char.IsDigit(line[index])) index++;
        return index > start
            && int.TryParse(line.AsSpan(start, index - start), out int value)
                ? value
                : 0;
    }

    public TrainingJobSettings? LoadJob(string path, out string? error)
        => TrainingJobSettings.Load(path, out error);

    public bool SaveJob(TrainingJobSettings job, out string? error)
    {
        string path = string.IsNullOrWhiteSpace(job.SourcePath)
            ? Path.Combine(TrainingJobSettings.DefaultFolder, Sanitize(job.Name) + TrainingJobSettings.JobExtension)
            : job.SourcePath;
        job.SourcePath = path;
        return job.Save(path, out error);
    }

    private async Task RunCoreAsync(TrainingJobSettings job, string pluginsFolder, CancellationToken cancellationToken)
    {
        TrainingRunResult result;
        try
        {
            result = await TrainingRunner.RunAsync(
                job,
                pluginsFolder,
                new Relay<string>(AddLog),
                new Relay<float>(value => SetProgress(value)),
                step => ReportStep(step),
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            result = new TrainingRunResult { Success = false, Error = $"{ex.GetType().Name}: {ex.Message}" };
            AddLog($"Training failed: {result.Error}");
        }

        TrainingRunRecord? record = null;
        lock (_gate)
        {
            _running = false;
            _result = result;
            _error = result.Success ? null : result.Error;
            _exportPath = result.Success ? result.ExportPath : null;
            _adapterPath = result.Success ? result.AdapterPath : null;
            _bestValLoss = result.BestValLoss ?? _bestValLoss;
            _bestValStep = result.BestValStep ?? _bestValStep;
            _status = result.Success
                ? result.Cached
                    ? $"Recipe cache hit. Reused {Path.GetFileName(result.ExportPath)}."
                    : result.NothingToTrain
                        ? "Nothing new to train."
                        : result.ExportPath is null && result.AdapterPath is not null
                            ? $"Finished at step {result.FinalStep}. Adapter saved."
                            : $"Finished at step {result.FinalStep}. Model saved."
                : string.Equals(result.Error, "cancelled", StringComparison.OrdinalIgnoreCase)
                    ? "Training interrupted. The latest checkpoint was kept."
                    : "Training failed.";
            _clock.Stop();
            _cts?.Dispose();
            _cts = null;

            if (_job is { } settings)
                record = TrainingRunRecord.From(settings, result, _curve, _clock.Elapsed,
                    result.Success ? result.ExportPath : null);
            _historyCache = null;
        }

        if (record is not null)
        {
            try { TrainingRunStore.Save(record); }
            catch
            {
                // History is a convenience; losing it must not change the run result.
            }
        }

        Changed?.Invoke();
    }

    /// <summary>
    /// Runs the job on a SharpMind Compute host. Local source files are uploaded
    /// first and their paths rewritten to the host's container paths; the export
    /// is downloaded back to the path the Training page already shows.
    /// </summary>
    private async Task RunRemoteCoreAsync(
        TrainingJobSettings job,
        string providerId,
        CancellationToken cancellationToken)
    {
        string? localExport = null;
        string? localAdapter = null;
        TrainingRunResult result;
        int lastStep = 0;
        bool connectionLost = false;
        bool downloadFailed = false;

        try
        {
            ComputeProvider provider = _compute.Resolve(providerId)
                ?? throw new InvalidOperationException("The Compute host was not found.");
            if (!provider.IsUsable)
                throw new InvalidOperationException(
                    "The Compute host needs a URL and token. Add them in Settings → Providers.");

            AddLog($"Remote training on {provider.Name}.");
            string bucket = $"jobs/{Sanitize(job.Name)}";
            localExport = job.ExportFilePath;

            TrainingJobSettings remoteJob = CloneJob(job);
            remoteJob.SourcePath = null;
            remoteJob.IncrementalMode = false;
            remoteJob.SourceHashes = [];
            remoteJob.SourceFileHashes = [];
            remoteJob.ExportPath = $"{bucket}/out.smm";
            remoteJob.TokenizerCachePath = $"{bucket}/tokenizer.json";
            if (remoteJob.IsFineTune)
                remoteJob.AdapterPath = $"{bucket}/adapter.smlora";

            if (!remoteJob.IsFineTune && !job.UsesCharacterTokenizer
                && !string.IsNullOrWhiteSpace(job.TokenizerFilePath)
                && File.Exists(job.TokenizerFilePath))
            {
                string tokenizerName = Path.GetFileName(job.TokenizerFilePath);
                AddLog($"Uploading tokenizer {tokenizerName}.");
                ComputeUploadResult tokenizer = await _compute
                    .UploadFileAsync(
                        provider.Id,
                        job.TokenizerFilePath,
                        $"{bucket}/tokenizer.json",
                        UploadProgress(tokenizerName),
                        cancellationToken)
                    .ConfigureAwait(false);
                remoteJob.TokenizerCachePath = tokenizer.Path;
            }

            string? localAutoResume = RemoteCheckpointStore.FindLocalAutoResume(job);
            if (localAutoResume is not null)
            {
                remoteJob.ResumeFrom = localAutoResume;
                AddLog($"Resuming from local checkpoint {Path.GetFileName(localAutoResume)}.");
            }

            await UploadSourcesAsync(provider, remoteJob, bucket, cancellationToken)
                .ConfigureAwait(false);

            JsonObject payload = JsonSerializer.SerializeToNode(remoteJob, StudioJson.Event)
                as JsonObject
                ?? throw new InvalidOperationException("The training job could not be serialized.");

            ComputeJob created = await _compute.Client
                .StartTrainingAsync(provider, payload, cancellationToken)
                .ConfigureAwait(false);
            lock (_gate) _remoteJobId = created.Id;
            AddLog($"Queued {created.Id} on {provider.Name}.");

            using CancellationTokenSource? syncCts = job.RetainComputeCheckpointsLocally
                ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken)
                : null;
            Task? syncTask = null;
            if (job.RetainComputeCheckpointsLocally)
            {
                AddLog($"Retaining compute checkpoints locally in {job.CheckpointDir}.");
                syncTask = SyncCheckpointsLoopAsync(provider, created.Id, job, syncCts!.Token);
            }

            try
            {
            int lastLogCount = 0;
            int consecutiveFailures = 0;
            string? lastPollError = null;
            DateTimeOffset? failureSince = null;
            string? lastLogError = null;
            while (true)
            {
                await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken).ConfigureAwait(false);

                ComputeJob state;
                try
                {
                    state = await GetRemoteJobAsync(provider, created.Id, cancellationToken)
                        .ConfigureAwait(false);
                    if (consecutiveFailures > 0)
                    {
                        AddLog($"Reconnected to {provider.Name}.");
                        consecutiveFailures = 0;
                        lastPollError = null;
                        failureSince = null;
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    consecutiveFailures++;
                    failureSince ??= DateTimeOffset.UtcNow;
                    if (!string.Equals(lastPollError, ex.Message, StringComparison.Ordinal))
                    {
                        lastPollError = ex.Message;
                        AddLog($"Remote status check failed (will retry): {ex.Message}");
                    }
                    bool expired = consecutiveFailures >= MaxPollFailures
                        || DateTimeOffset.UtcNow - failureSince >= MaxPollFailureDuration;
                    if (expired)
                    {
                        connectionLost = true;
                        result = new TrainingRunResult
                        {
                            Success = false,
                            Error = $"Lost contact with {provider.Name} while checking {created.Id}. "
                                + "The job may still be running on the host; refresh or reopen "
                                + $"Training to reconnect. Last error: {lastPollError}",
                            FinalStep = lastStep,
                        };
                        break;
                    }

                    lock (_gate)
                    {
                        _status = $"Remote connection issue · retrying ({consecutiveFailures})";
                    }
                    Changed?.Invoke();
                    continue;
                }

                lastStep = state.Step ?? lastStep;
                lock (_gate)
                {
                    _progress = (float)Math.Clamp(state.Progress, 0, 1);
                    if (state.Step is int step) _currentStep = step;
                    if (state.Loss is { } loss) _loss = loss;
                    if (state.LearningRate is { } learningRate) _learningRate = learningRate;
                    if (state.GradNorm is { } gradNorm) _gradNorm = gradNorm;
                    if (state.TokensPerSecond is { } tokensPerSecond)
                        _tokensPerSecond = tokensPerSecond;
                    if (state.ElapsedSeconds is { } elapsedSeconds)
                    {
                        _elapsedOffset = TimeSpan.FromSeconds(Math.Max(0, elapsedSeconds))
                            - _clock.Elapsed;
                    }
                    if (state.ValLoss is { } valLoss) _valLoss = valLoss;
                    if (state.Step is int curveStep
                        && (_curve.Count == 0 || curveStep > _curve[^1].Step))
                    {
                        _curve.Add(new TrainingCurvePoint(
                            curveStep,
                            state.Loss ?? 0,
                            0,
                            state.ValLoss));
                    }
                    _status = state.Step is int current
                        ? $"Remote {state.Status} · step {current}"
                        : $"Remote {state.Status}…";
                }
                Changed?.Invoke();

                try
                {
                    IReadOnlyList<string> logs = await GetRemoteJobLogsAsync(
                        provider, created.Id, cancellationToken).ConfigureAwait(false);
                    lastLogError = null;
                    if (logs.Count > lastLogCount)
                    {
                        for (int i = lastLogCount; i < logs.Count; i++)
                            AddLog(logs[i]);
                        lastLogCount = logs.Count;
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    if (!string.Equals(lastLogError, ex.Message, StringComparison.Ordinal))
                    {
                        lastLogError = ex.Message;
                        AddLog($"Remote log check failed (will retry): {ex.Message}");
                    }
                }

                if (string.Equals(state.Status, "succeeded", StringComparison.OrdinalIgnoreCase))
                {
                    if (localExport is not null)
                    {
                        AddLog("Downloading the trained model…");
                        try
                        {
                            await DownloadArtifactWithRetryAsync(
                                provider, created.Id, localExport, artifact: null, cancellationToken)
                                .ConfigureAwait(false);
                        }
                        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                        {
                            throw;
                        }
                        catch (Exception ex)
                        {
                            downloadFailed = true;
                            result = new TrainingRunResult
                            {
                                Success = false,
                                Error = "The remote job finished, but downloading the model failed: "
                                    + $"{ex.GetType().Name}: {ex.Message}",
                                FinalStep = lastStep,
                            };
                            break;
                        }
                    }

                    if (!string.IsNullOrWhiteSpace(state.AdapterPath) && localExport is not null)
                    {
                        localAdapter = job.AdapterFilePath;
                        try
                        {
                            await DownloadArtifactWithRetryAsync(
                                provider, created.Id, localAdapter, "adapter", cancellationToken)
                                .ConfigureAwait(false);
                        }
                        catch
                        {
                            localAdapter = null;
                        }
                    }

                    result = new TrainingRunResult
                    {
                        Success = true,
                        ExportPath = localExport,
                        AdapterPath = localAdapter,
                        FinalStep = lastStep,
                        BestValLoss = _bestValLoss,
                        BestValStep = _bestValStep,
                    };
                    break;
                }

                if (state.Status is "failed" or "cancelled")
                {
                    result = new TrainingRunResult
                    {
                        Success = false,
                        Error = state.Error ?? state.Status,
                        FinalStep = lastStep,
                    };
                    break;
                }
            }
            }
            finally
            {
                if (syncCts is not null)
                    syncCts.Cancel();
                if (syncTask is not null)
                {
                    try
                    {
                        await syncTask.ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                    }
                    catch
                    {
                    }
                }
            }

            if (job.RetainComputeCheckpointsLocally)
            {
                try
                {
                    await SyncRemoteCheckpointsAsync(provider, created.Id, job, CancellationToken.None)
                        .ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    AddLog($"Could not retain the final compute checkpoints: {ex.Message}");
                }
            }
        }
        catch (OperationCanceledException)
        {
            result = new TrainingRunResult { Success = false, Error = "cancelled", FinalStep = lastStep };
        }
        catch (Exception ex)
        {
            result = new TrainingRunResult
            {
                Success = false,
                Error = $"{ex.GetType().Name}: {ex.Message}",
                FinalStep = lastStep,
            };
            AddLog($"Remote training failed: {result.Error}");
        }

        TrainingRunRecord? record = null;
        lock (_gate)
        {
            _running = false;
            _result = result;
            _error = result.Success ? null : result.Error;
            _exportPath = result.Success ? result.ExportPath : null;
            _adapterPath = result.Success ? result.AdapterPath : null;
            _status = result.Success
                ? $"Finished on the remote host at step {result.FinalStep}. Model downloaded."
                : connectionLost
                    ? "Lost contact with the remote host. The job may still be running."
                    : downloadFailed
                        ? "Remote job finished, but the model download failed."
                        : string.Equals(result.Error, "cancelled", StringComparison.OrdinalIgnoreCase)
                            ? "Remote training cancelled."
                            : "Remote training failed.";
            _clock.Stop();
            _cts?.Dispose();
            _cts = null;

            if (_job is { } settings)
            {
                record = TrainingRunRecord.From(
                    settings, result, _curve, _clock.Elapsed,
                    result.Success ? result.ExportPath : null);
            }
            _historyCache = null;
        }

        if (record is not null)
        {
            try { TrainingRunStore.Save(record); }
            catch
            {
                // History is a convenience; losing it must not change the run result.
            }
        }

        Changed?.Invoke();
    }

    /// <summary>
    /// Mirrors retained compute checkpoints into the local checkpoint folder while a
    /// remote run is active. The host already applies KeepRecent; this keeps the local
    /// copy in step so another host can resume from the latest one.
    /// </summary>
    private async Task SyncCheckpointsLoopAsync(
        ComputeProvider provider,
        string jobId,
        TrainingJobSettings job,
        CancellationToken cancellationToken)
    {
        string? lastError = null;
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await SyncRemoteCheckpointsAsync(provider, jobId, job, cancellationToken)
                    .ConfigureAwait(false);
                lastError = null;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (ComputeException ex) when (ex.StatusCode == 404)
            {
                AddLog("This Compute host does not support checkpoint retention; update the host image.");
                return;
            }
            catch (Exception ex)
            {
                if (!string.Equals(lastError, ex.Message, StringComparison.Ordinal))
                {
                    lastError = ex.Message;
                    AddLog($"Checkpoint sync failed: {ex.Message}");
                }
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task SyncRemoteCheckpointsAsync(
        ComputeProvider provider,
        string jobId,
        TrainingJobSettings job,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<ComputeCheckpoint> remote = await _compute.Client
            .ListCheckpointsAsync(provider, jobId, cancellationToken)
            .ConfigureAwait(false);

        string localRoot = job.CheckpointDir;
        if (remote.Count == 0)
            return;

        Directory.CreateDirectory(localRoot);
        var keepNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (ComputeCheckpoint checkpoint in remote)
        {
            if (!RemoteCheckpointStore.IsSafeCheckpointName(checkpoint.Name))
                continue;

            keepNames.Add(checkpoint.Name);
            string target = Path.Combine(localRoot, checkpoint.Name);
            if (RemoteCheckpointStore.LocalCheckpointMatches(target, checkpoint.Files))
                continue;

            await DownloadCheckpointAsync(provider, jobId, checkpoint, localRoot, target, cancellationToken)
                .ConfigureAwait(false);
            AddLog($"Retained checkpoint {checkpoint.Name} locally.");
        }

        RemoteCheckpointStore.PruneLocalCheckpoints(localRoot, keepNames);
    }

    private async Task DownloadCheckpointAsync(
        ComputeProvider provider,
        string jobId,
        ComputeCheckpoint checkpoint,
        string localRoot,
        string target,
        CancellationToken cancellationToken)
    {
        string temp = Path.Combine(localRoot, $".{checkpoint.Name}.download-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temp);
        try
        {
            foreach (ComputeCheckpointFile file in checkpoint.Files
                .OrderBy(entry => string.Equals(entry.Name, "meta.json", StringComparison.OrdinalIgnoreCase) ? 1 : 0))
            {
                if (!RemoteCheckpointStore.TryGetSafeRelativePath(temp, file.Name, out string destination))
                    throw new InvalidDataException($"Checkpoint file path is not safe: {file.Name}");

                string? folder = Path.GetDirectoryName(destination);
                if (!string.IsNullOrEmpty(folder))
                    Directory.CreateDirectory(folder);

                await using Stream stream = await _compute.Client
                    .DownloadCheckpointFileAsync(provider, jobId, checkpoint.Name, file.Name, cancellationToken)
                    .ConfigureAwait(false);
                await using var output = new FileStream(
                    destination, FileMode.Create, FileAccess.Write, FileShare.None, 81_920, useAsync: true);
                await stream.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
            }

            if (Directory.Exists(target))
                Directory.Delete(target, recursive: true);
            Directory.Move(temp, target);
        }
        catch
        {
            try { if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true); } catch { }
            throw;
        }
    }

    private static TrainingJobSettings CloneJob(TrainingJobSettings job)
    {
        string json = JsonSerializer.Serialize(job, StudioJson.Event);
        return JsonSerializer.Deserialize<TrainingJobSettings>(json, StudioJson.Event)
            ?? throw new InvalidOperationException("The training job could not be cloned.");
    }

    /// <summary>Logs upload progress in 25% steps so a large corpus does not look stalled.</summary>
    private IProgress<double> UploadProgress(string name)
    {
        int next = 25;
        return new Progress<double>(value =>
        {
            int percent = (int)Math.Round(Math.Clamp(value, 0, 1) * 100);
            if (percent < next) return;
            AddLog($"Uploading {name}: {percent}%");
            next = percent + 25;
        });
    }

    private async Task UploadSourcesAsync(
        ComputeProvider provider,
        TrainingJobSettings job,
        string bucket,
        CancellationToken cancellationToken)
    {
        int files = 0;

        async Task<string> UploadInputAsync(string localPath, string remotePath, string label)
        {
            cancellationToken.ThrowIfCancellationRequested();
            AddLog($"Uploading {label}…");
            ComputeUploadResult result = await _compute
                .UploadFileAsync(
                    provider.Id, localPath, remotePath,
                    UploadProgress(label), cancellationToken)
                .ConfigureAwait(false);
            files++;
            if (files > 1 && files % 10 == 0)
                AddLog($"Uploaded {files} input file(s).");
            return result.Path;
        }

        async Task<string> UploadFolderAsync(string folder, string remoteRoot, string label)
        {
            AddLog($"Uploading folder {label}…");
            string? fullRoot = null;
            foreach (string file in Directory.EnumerateFiles(
                folder, "*", SearchOption.AllDirectories))
            {
                string relative = Path.GetRelativePath(folder, file).Replace('\\', '/');
                string remote = await UploadInputAsync(
                    file, $"{remoteRoot}/{relative}", relative).ConfigureAwait(false);
                fullRoot ??= remote[..^("/" + relative).Length];
            }
            return fullRoot ?? throw new InvalidOperationException(
                $"Folder has no files to upload: {folder}");
        }

        if (!string.IsNullOrWhiteSpace(job.BaseModelPath) && File.Exists(job.BaseModelPath))
        {
            string name = Path.GetFileName(job.BaseModelPath);
            job.BaseModelPath = await UploadInputAsync(
                job.BaseModelPath, $"{bucket}/base/{name}", name).ConfigureAwait(false);
        }

        if (!string.IsNullOrWhiteSpace(job.ResumeFrom))
        {
            if (File.Exists(job.ResumeFrom))
            {
                string name = Path.GetFileName(job.ResumeFrom);
                job.ResumeFrom = await UploadInputAsync(
                    job.ResumeFrom, $"{bucket}/resume/{name}", name).ConfigureAwait(false);
            }
            else if (Directory.Exists(job.ResumeFrom))
            {
                job.ResumeFrom = await UploadFolderAsync(
                    job.ResumeFrom, $"{bucket}/resume", "resume checkpoints")
                    .ConfigureAwait(false);
            }
        }

        for (int index = 0; index < job.Sources.Count; index++)
        {
            JobComponent component = job.Sources[index].Component;
            foreach (string key in component.Args.Keys.ToList())
            {
                string value = component.Args[key];
                if (string.IsNullOrWhiteSpace(value)) continue;

                if (File.Exists(value))
                {
                    string name = Path.GetFileName(value);
                    component.Args[key] = await UploadInputAsync(
                        value, $"{bucket}/inputs/s{index}/{name}", name).ConfigureAwait(false);
                }
                else if (Directory.Exists(value))
                {
                    string folder = Path.GetFileName(
                        value.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                    component.Args[key] = await UploadFolderAsync(
                        value, $"{bucket}/inputs/s{index}/{folder}", folder).ConfigureAwait(false);
                }
                else if (value.IndexOfAny(['*', '?']) >= 0)
                {
                    // A glob matches no local file or directory, so upload the
                    // resolved files and rebuild the pattern against their remote
                    // directory. The host resolves it with the same glob rules.
                    string[] matches = GlobResolver.Resolve(value);
                    if (matches.Length == 0)
                        throw new InvalidOperationException($"Source path matched no files: {value}");

                    (string baseDirectory, string patternTail) = SplitGlob(value);
                    string? remoteRoot = null;
                    foreach (string file in matches)
                    {
                        string relative = baseDirectory.Length == 0
                            ? Path.GetFileName(file)
                            : Path.GetRelativePath(baseDirectory, file).Replace('\\', '/');
                        string remote = await UploadInputAsync(
                            file, $"{bucket}/inputs/s{index}/{key}/glob/{relative}", relative)
                            .ConfigureAwait(false);
                        remoteRoot ??= remote[..^("/" + relative).Length];
                    }

                    component.Args[key] = $"{remoteRoot}/{patternTail.Replace('\\', '/')}";
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(job.SystemPromptPath) && File.Exists(job.SystemPromptPath))
        {
            string name = Path.GetFileName(job.SystemPromptPath);
            job.SystemPromptPath = await UploadInputAsync(
                job.SystemPromptPath, $"{bucket}/system-prompt/{name}", name).ConfigureAwait(false);
        }

        if (!string.IsNullOrWhiteSpace(job.SkillsFolder) && Directory.Exists(job.SkillsFolder))
        {
            job.SkillsFolder = await UploadFolderAsync(
                job.SkillsFolder, $"{bucket}/skills", "skills").ConfigureAwait(false);
        }

        if (job.PluginDllPaths.Count > 0)
        {
            var remotePlugins = new List<string>(job.PluginDllPaths.Count);
            for (int i = 0; i < job.PluginDllPaths.Count; i++)
            {
                string plugin = job.PluginDllPaths[i];
                if (!File.Exists(plugin))
                {
                    remotePlugins.Add(plugin);
                    continue;
                }
                string name = Path.GetFileName(plugin);
                remotePlugins.Add(await UploadInputAsync(
                    plugin, $"{bucket}/plugins/{i}/{name}", name).ConfigureAwait(false));
            }
            job.PluginDllPaths = remotePlugins;
        }

        if (files > 0) AddLog($"Uploaded {files} input file(s).");
    }

    private static (string BaseDirectory, string PatternTail) SplitGlob(string pattern)
    {
        int wildcard = pattern.IndexOfAny(['*', '?']);
        int separator = wildcard < 0 ? -1 : pattern.LastIndexOfAny(['/', '\\'], wildcard);
        return separator < 0
            ? ("", pattern)
            : (pattern[..(separator + 1)], pattern[(separator + 1)..]);
    }

    private async Task<ComputeJob> GetRemoteJobAsync(
        ComputeProvider provider,
        string jobId,
        CancellationToken cancellationToken)
    {
        using var requestTimeout =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        requestTimeout.CancelAfter(RemotePollTimeout);
        return await _compute.Client
            .GetJobAsync(provider, jobId, requestTimeout.Token)
            .ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<string>> GetRemoteJobLogsAsync(
        ComputeProvider provider,
        string jobId,
        CancellationToken cancellationToken)
    {
        using var requestTimeout =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        requestTimeout.CancelAfter(RemotePollTimeout);
        return await _compute.Client
            .GetJobLogAsync(provider, jobId, requestTimeout.Token)
            .ConfigureAwait(false);
    }

    private async Task DownloadArtifactWithRetryAsync(
        ComputeProvider provider,
        string jobId,
        string localPath,
        string? artifact,
        CancellationToken cancellationToken)
    {
        const int attempts = 4;
        Exception? last = null;
        for (int attempt = 1; attempt <= attempts; attempt++)
        {
            try
            {
                await DownloadArtifactAsync(
                    provider, jobId, localPath, artifact, cancellationToken)
                    .ConfigureAwait(false);
                return;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                last = ex;
                AddLog($"Download attempt {attempt}/{attempts} failed: {ex.Message}");
                if (attempt < attempts)
                {
                    await Task.Delay(
                        TimeSpan.FromSeconds(Math.Min(2 * attempt, 6)), cancellationToken)
                        .ConfigureAwait(false);
                }
            }
        }
        throw new IOException($"Download failed after {attempts} attempts.", last);
    }

    private async Task DownloadArtifactAsync(
        ComputeProvider provider,
        string jobId,
        string localPath,
        string? artifact,
        CancellationToken cancellationToken)
    {
        string? folder = Path.GetDirectoryName(localPath);
        if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);

        await using Stream stream = await _compute.Client
            .DownloadArtifactAsync(provider, jobId, artifact, cancellationToken)
            .ConfigureAwait(false);
        await using var file = new FileStream(
            localPath, FileMode.Create, FileAccess.Write, FileShare.None, 81_920, useAsync: true);
        await stream.CopyToAsync(file, cancellationToken).ConfigureAwait(false);
    }

    private void ReportStep(TrainStepResult step)
    {
        lock (_gate)
        {
            _currentStep = step.Step;
            _totalSteps = Math.Max(_totalSteps, step.Step);
            _loss = step.Loss;
            _valLoss = step.ValLoss;
            _learningRate = step.LearningRate;
            _gradNorm = step.GradNorm;
            _tokensPerSecond = step.TokensPerSecond;

            // One point per logged step. A resumed run starts at its recorded
            // step, so keep the curve monotonic rather than appending an older
            // step after the head.
            if (_curve.Count == 0 || step.Step > _curve[^1].Step)
            {
                _curve.Add(new TrainingCurvePoint(
                    step.Step, step.Loss, step.LearningRate,
                    step.ValLoss is { } val && double.IsFinite(val) ? val : null));
            }

            if (step.ValLoss is { } valLoss && double.IsFinite(valLoss)
                && (_bestValLoss is null || valLoss < _bestValLoss))
            {
                _bestValLoss = valLoss;
                _bestValStep = step.Step;
            }
        }
        Changed?.Invoke();
    }

    private void SetProgress(float value)
    {
        lock (_gate) _progress = Math.Clamp(value, 0, 1);
        Changed?.Invoke();
    }

    private void AddLog(string line)
    {
        lock (_gate)
        {
            _log.Add(line);
            // A very chatty run should not grow the circuit's memory without bound.
            if (_log.Count > 2000) _log.RemoveRange(0, _log.Count - 2000);
            _status = line;
        }
        Changed?.Invoke();
    }

    private void SaveWorkingCopy(TrainingJobSettings job)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(job.SourcePath))
            {
                string path = Path.Combine(
                    TrainingJobSettings.DefaultFolder,
                    Sanitize(job.Name) + TrainingJobSettings.JobExtension);
                if (job.Save(path, out _)) job.SourcePath = path;
            }
            else
            {
                job.Save(job.SourcePath, out _);
            }
        }
        catch
        {
            // A failed save must not stop a run: the runner derives its own
            // tokenizer and checkpoint locations from the job.
        }
    }

    private static string Sanitize(string name)
    {
        foreach (char invalid in Path.GetInvalidFileNameChars())
            name = name.Replace(invalid, '_');
        return string.IsNullOrWhiteSpace(name) ? "training-job" : name.Trim();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _cts?.Cancel();
            _cts?.Dispose();
            _cts = null;
        }
    }

    private sealed class Relay<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
