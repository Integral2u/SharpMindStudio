using System.Collections.Concurrent;
using SharpMind.Studio.Core.Training;
using SharpMind.Training;

namespace SharpMind.Studio.ComputeHost;

/// <summary>
/// Runs training jobs in the background and keeps their status/logs in memory.
/// A job's data and model paths are host paths; mount the data volume.
/// </summary>
public sealed class TrainingJobManager
{
    private readonly ComputeAccelerators _accelerators;
    private readonly ConcurrentDictionary<string, TrainingJobState> _jobs = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _cancellations = new(StringComparer.Ordinal);

    public TrainingJobManager(ComputeAccelerators accelerators)
    {
        _accelerators = accelerators ?? throw new ArgumentNullException(nameof(accelerators));
    }

    public TrainingJobState Start(TrainingJobRequest request, ComputeOptions options)
    {
        string id = $"job-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("n")[..8]}";
        var state = new TrainingJobState { Id = id, Status = "queued" };
        _jobs[id] = state;
        var cancellation = new CancellationTokenSource();
        _cancellations[id] = cancellation;

        _ = Task.Run(() => RunAsync(id, request, options, cancellation.Token));
        return state;
    }

    public TrainingJobState? Get(string id) =>
        _jobs.TryGetValue(id, out TrainingJobState? state) ? state : null;

    public IReadOnlyList<TrainingJobState> List() =>
        [.. _jobs.Values.OrderByDescending(job => job.CreatedUtc)];

    public bool Cancel(string id)
    {
        if (!_cancellations.TryGetValue(id, out CancellationTokenSource? cts)) return false;
        cts.Cancel();
        return true;
    }

    private async Task RunAsync(
        string id,
        TrainingJobRequest request,
        ComputeOptions options,
        CancellationToken cancellationToken)
    {
        TrainingJobState state = _jobs[id];
        state.Status = "running";
        state.StartedUtc = DateTimeOffset.UtcNow;

        ResolveRelativePaths(request, options);
        ApplyAccelerator(request, options);
        state.CheckpointDir = request.Job.CheckpointDir;

        var status = new InlineProgress<string>(line =>
        {
            lock (state.Log)
            {
                state.Log.Add(line);
                if (state.Log.Count > 2_000)
                    state.Log.RemoveRange(0, state.Log.Count - 2_000);
            }
        });
        var progress = new InlineProgress<float>(value => state.Progress = value);
        Action<TrainStepResult> onStep = step =>
        {
            state.Step = step.Step;
            state.Loss = step.Loss;
            state.ValLoss = step.ValLoss is { } value && double.IsFinite(value) ? value : null;
            state.LearningRate = double.IsFinite(step.LearningRate) ? step.LearningRate : null;
            state.GradNorm = double.IsFinite(step.GradNorm) ? step.GradNorm : null;
            state.TokensPerSecond = double.IsFinite(step.TokensPerSecond) ? step.TokensPerSecond : null;
        };

        try
        {
            TrainingRunResult result = await RunOnceAsync();

            if (!result.Success
                && !string.IsNullOrWhiteSpace(result.AcceleratorReason)
                && options.AcceleratorFallback)
            {
                string requested = result.AcceleratorRequested ?? request.Job.Accelerator ?? "accelerator";
                status.Report(
                    $"Accelerator '{requested}' declined: {result.AcceleratorReason} " +
                    "Retrying on the CPU. Set SHARPMIND_ACCELERATOR_FALLBACK=false to fail instead.");

                string? refusal = result.AcceleratorReason;
                request.Job.Accelerator = null;
                state.Progress = 0;
                state.Step = null;
                state.Loss = null;
                state.ValLoss = null;
                state.LearningRate = null;
                state.GradNorm = null;
                state.TokensPerSecond = null;
                state.StartedUtc = DateTimeOffset.UtcNow;
                result = await RunOnceAsync();

                state.Success = result.Success;
                state.ExportPath = result.ExportPath;
                state.AdapterPath = result.AdapterPath;
                state.Error = result.Success
                    ? null
                    : $"After Accelerator '{requested}' declined ({refusal}), the CPU retry failed: "
                      + (result.Error ?? "no error given");
                state.Status = result.Success ? "succeeded" : "failed";
                return;
            }

            state.Success = result.Success;
            state.ExportPath = result.ExportPath;
            state.AdapterPath = result.AdapterPath;
            state.Error = result.Error
                ?? (string.IsNullOrWhiteSpace(result.AcceleratorReason)
                    ? null
                    : $"Accelerator '{result.AcceleratorRequested}' declined: {result.AcceleratorReason}");
            state.Status = result.Success
                ? "succeeded"
                : string.Equals(state.Error, "cancelled", StringComparison.OrdinalIgnoreCase)
                    ? "cancelled"
                    : "failed";

            async Task<TrainingRunResult> RunOnceAsync() =>
                await TrainingRunner.RunAsync(
                    request.Job,
                    request.PluginsFolder ?? options.PluginsFolder,
                    status,
                    progress,
                    onStep: onStep,
                    cancellationToken: cancellationToken,
                    recipeFolder: request.RecipeFolder).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            state.Status = "cancelled";
            state.Error = "cancelled";
        }
        catch (Exception ex)
        {
            state.Status = "failed";
            state.Error = ex.Message;
            status.Report($"{ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            state.FinishedUtc = DateTimeOffset.UtcNow;
            _cancellations.TryRemove(id, out CancellationTokenSource? cts);
            cts?.Dispose();
        }
    }

    /// <summary>
    /// Treats relative export, tokenizer, resume and adapter paths as relative to the
    /// data root so a client can post a portable job without knowing the container layout.
    /// </summary>
    private static void ResolveRelativePaths(TrainingJobRequest request, ComputeOptions options)
    {
        request.Job.ExportPath = ResolveUnderTrainingFolder(request.Job.ExportPath, options);
        request.Job.TokenizerCachePath = ResolveUnderTrainingFolder(request.Job.TokenizerCachePath, options);
        request.Job.ResumeFrom = ResolveUnderTrainingFolder(request.Job.ResumeFrom, options);
        request.Job.WarmRestartFrom = ResolveUnderTrainingFolder(request.Job.WarmRestartFrom, options);
        request.Job.AdapterPath = ResolveUnderTrainingFolder(request.Job.AdapterPath, options);
    }

    private static string? ResolveUnderTrainingFolder(string? path, ComputeOptions options)
    {
        if (string.IsNullOrWhiteSpace(path))
            return path;

        return Path.IsPathRooted(path)
            ? path
            : Path.GetFullPath(Path.Combine(options.TrainingFolder, path));
    }

    /// <summary>
    /// Applies the host's default accelerator to jobs that do not name one. A job
    /// that explicitly asks for an accelerator is never overridden.
    /// </summary>
    private void ApplyAccelerator(TrainingJobRequest request, ComputeOptions options)
    {
        if (!string.IsNullOrWhiteSpace(request.Job.Accelerator)) return;
        string? configured = options.Accelerator?.Trim();
        if (string.IsNullOrWhiteSpace(configured)) return;

        request.Job.Accelerator = string.Equals(configured, "auto", StringComparison.OrdinalIgnoreCase)
            ? _accelerators.DefaultName
            : configured;
    }

    private sealed class InlineProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
