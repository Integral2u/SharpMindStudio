using SharpMind.Studio.Core.Evaluation;

namespace SharpMind.Studio.Services;

/// <summary>
/// Runs one generic eval suite against a packaged model in the background and
/// persists its JSON/Markdown report. One run at a time; the Training page reads
/// the same state whether or not the Evals tab stays open.
/// </summary>
public sealed class StudioEvalService
{
    private readonly Lock _gate = new();
    private bool _running;
    private string _status = "No eval run yet.";
    private string? _error;
    private CancellationTokenSource? _cts;
    private EvalSuiteResult? _result;
    private IReadOnlyList<EvalSuiteInfo> _suites = [];
    private IReadOnlyList<EvalSuiteResult> _history = [];

    public event Action? Changed;

    public bool IsRunning { get { lock (_gate) return _running; } }
    public string Status { get { lock (_gate) return _status; } }
    public string? Error { get { lock (_gate) return _error; } }
    public EvalSuiteResult? Result { get { lock (_gate) return _result; } }
    public IReadOnlyList<EvalSuiteInfo> Suites { get { lock (_gate) return _suites; } }
    public IReadOnlyList<EvalSuiteResult> History { get { lock (_gate) return _history; } }

    /// <summary>Reloads suites and result history; installs the starter suite when no suite exists.</summary>
    public void Refresh()
    {
        try
        {
            // First-run convenience only: once any suite exists, the folder is the user's.
            if (EvalSuiteCatalog.ListSuiteFiles().Count == 0) EvalSuiteCatalog.EnsureStarterSuite();
        }
        catch
        {
            // A read-only workspace must still let people pick an existing suite.
        }

        IReadOnlyList<EvalSuiteInfo> suites = EvalSuiteCatalog.List();
        IReadOnlyList<EvalSuiteResult> history = EvalResultStore.List();
        lock (_gate)
        {
            _suites = suites;
            _history = history;
        }
        Changed?.Invoke();
    }

    /// <summary>Writes the built-in starter suite and refreshes the suite list.</summary>
    public string? InstallStarterSuite(bool force = false)
    {
        string? path = EvalSuiteCatalog.EnsureStarterSuite(force: force);
        Refresh();
        return path;
    }

    /// <summary>Starts one eval run. Returns false when a run is already in progress.</summary>
    public bool Start(
        string suitePath,
        string modelPath,
        int? limitPerTask = null,
        int? maxNewTokens = null,
        float? temperature = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(suitePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(modelPath);

        lock (_gate)
        {
            if (_running) return false;
            _running = true;
            _error = null;
            _result = null;
            _cts?.Dispose();
            _cts = new CancellationTokenSource();
            _status = $"Starting eval {Path.GetFileName(suitePath)} on {Path.GetFileName(modelPath)}...";
        }

        Changed?.Invoke();
        CancellationToken token;
        lock (_gate) token = _cts!.Token;
        _ = Task.Run(() => RunCoreAsync(suitePath, modelPath, limitPerTask, maxNewTokens, temperature, token));
        return true;
    }

    public void Cancel()
    {
        lock (_gate) _cts?.Cancel();
    }

    private async Task RunCoreAsync(
        string suitePath,
        string modelPath,
        int? limitPerTask,
        int? maxNewTokens,
        float? temperature,
        CancellationToken cancellationToken)
    {
        try
        {
            var options = new EvalRunOptions
            {
                LimitPerTask = limitPerTask,
                MaxNewTokensOverride = maxNewTokens,
                TemperatureOverride = temperature,
                SaveReport = true,
                Log = line =>
                {
                    lock (_gate) _status = line;
                    Changed?.Invoke();
                },
            };

            EvalSuiteResult result = await EvalSuiteRunner.RunAsync(
                suitePath, modelPath, options, cancellationToken).ConfigureAwait(false);
            IReadOnlyList<EvalSuiteResult> history = EvalResultStore.List();
            lock (_gate)
            {
                _result = result;
                _history = history;
                _error = null;
                _status = result.Accuracy is { } accuracy
                    ? $"Eval: {result.SuiteName} - accuracy {accuracy:P1} ({result.ClassifiedCorrect}/{result.ClassifiedSamples})"
                    : result.BitsPerByte is { } bpb
                        ? $"Eval: {result.SuiteName} - {bpb:0.0000} bits/byte"
                        : $"Eval: {result.SuiteName} finished.";
            }
        }
        catch (OperationCanceledException)
        {
            lock (_gate)
            {
                _error = "Eval cancelled.";
                _status = "Eval cancelled.";
            }
        }
        catch (Exception ex)
        {
            lock (_gate)
            {
                _error = ex.Message;
                _status = "Eval failed.";
            }
        }
        finally
        {
            lock (_gate)
            {
                _running = false;
                _cts?.Dispose();
                _cts = null;
            }
            Changed?.Invoke();
        }
    }
}
