using System.Diagnostics;
using System.Text;
using SharpMind.Studio.Core.Serialization;
using SharpMind.Studio.Core.Storage;
using SharpMind.Studio.Core.Vault;

namespace SharpMind.Studio.Core.Work;

public sealed record WorkBackgroundProcessRecord
{
    public string JobId { get; init; } = "";
    public int Pid { get; init; }
    public long StartStamp { get; init; }
    public string ExecutablePath { get; init; } = "";
    public string Command { get; init; } = "";
    public string WorkingDirectory { get; init; } = "";
    public string WorkspaceRoot { get; init; } = "";
    public string SessionId { get; init; } = "";
    public DateTimeOffset StartedUtc { get; init; }
    public string OwnerInstanceId { get; init; } = "";
}

public sealed record WorkBackgroundRegistry
{
    public const string CurrentSchema = "studio-work-processes/1";
    public string Schema { get; init; } = CurrentSchema;
    public List<WorkBackgroundProcessRecord> Records { get; init; } = [];
}

public sealed record WorkBackgroundJobInfo(
    string JobId,
    string Status,
    string Command,
    string WorkingDirectory,
    DateTimeOffset StartedUtc);

public sealed record WorkBackgroundPollResult(
    string JobId,
    string Status,
    int? ExitCode,
    TimeSpan Elapsed,
    string Command,
    string WorkingDirectory,
    string Stdout,
    string Stderr,
    long NextStdoutOffset,
    long NextStderrOffset,
    bool StdoutTruncated,
    bool StderrTruncated,
    long StdoutTotalChars,
    long StderrTotalChars);

public sealed record WorkBackgroundInputResult(bool Success, string Message);

public sealed record WorkBackgroundStopResult(bool Stopped, bool AlreadyExited, string Message);

public sealed record WorkBackgroundOrphan(
    string JobId,
    string Command,
    string WorkingDirectory,
    DateTimeOffset StartedUtc,
    TimeSpan Elapsed);

public sealed record WorkBackgroundOrphanStopResult(
    bool Stopped,
    bool Removed,
    string Message);

/// <summary>
/// Owns background processes started in this Studio process and persists enough
/// identity metadata to detect orphans after a restart. Stop operations only
/// accept job IDs owned by the caller; historical orphans are stopped solely
/// from the explicit startup panel after re-verifying process identity.
/// </summary>
public sealed class WorkBackgroundProcessManager : IDisposable
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, LiveJob> _jobs = new(StringComparer.Ordinal);
    private readonly string _registryPath;
    private readonly string _instanceId = Guid.NewGuid().ToString("N");
    private readonly int _maxConcurrent;
    private readonly int _maxOutputChars;
    private readonly int _maxStdinChars;
    private bool _disposed;

    public WorkBackgroundProcessManager(
        string? registryPath = null,
        int maxConcurrent = 8,
        int maxOutputChars = 32_000,
        int maxStdinChars = 64 * 1024)
    {
        _registryPath = registryPath ?? StudioPaths.WorkProcessesFile;
        _maxConcurrent = Math.Clamp(maxConcurrent, 1, 64);
        _maxOutputChars = Math.Clamp(maxOutputChars, 256, 512_000);
        _maxStdinChars = Math.Clamp(maxStdinChars, 1, 1024 * 1024);
    }

    public WorkBackgroundJobInfo Start(
        ProcessStartInfo startInfo,
        string displayCommand,
        string workingDirectory,
        string workspaceRoot,
        string sessionId,
        IReadOnlyList<string> secretValues)
    {
        ArgumentNullException.ThrowIfNull(startInfo);
        ArgumentException.ThrowIfNullOrWhiteSpace(displayCommand);
        ArgumentException.ThrowIfNullOrWhiteSpace(workingDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(workspaceRoot);

        startInfo.RedirectStandardInput = true;
        startInfo.RedirectStandardOutput = true;
        startInfo.RedirectStandardError = true;
        startInfo.UseShellExecute = false;
        startInfo.CreateNoWindow = true;
        if (string.IsNullOrWhiteSpace(startInfo.WorkingDirectory))
            startInfo.WorkingDirectory = workingDirectory;

        var process = new Process { StartInfo = startInfo };
        lock (_gate)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(WorkBackgroundProcessManager));
            int running = _jobs.Values.Count(job => !job.HasExited);
            if (running >= _maxConcurrent)
                throw new InvalidOperationException(
                    $"At most {_maxConcurrent} background process(es) can run at once. "
                    + "Stop one before starting another.");
            if (!process.Start())
                throw new InvalidOperationException("The process could not be started.");
            long startStamp = ProcessIdentity.GetStartStamp(process);
            string imagePath = ProcessIdentity.GetImagePath(process) ?? "";
            IntPtr jobHandle = ProcessIdentity.TryCreateJob();
            if (jobHandle != IntPtr.Zero && !ProcessIdentity.TryAssignJob(jobHandle, process.Id))
            {
                ProcessIdentity.CloseJob(jobHandle);
                jobHandle = IntPtr.Zero;
            }

            string jobId = $"proc-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..8]}";
            var record = new WorkBackgroundProcessRecord
            {
                JobId = jobId,
                Pid = process.Id,
                StartStamp = startStamp,
                ExecutablePath = imagePath,
                Command = displayCommand,
                WorkingDirectory = workingDirectory,
                WorkspaceRoot = Path.GetFullPath(workspaceRoot),
                SessionId = sessionId ?? "",
                StartedUtc = DateTimeOffset.UtcNow,
                OwnerInstanceId = _instanceId,
            };
            var live = new LiveJob(
                record, process, jobHandle, secretValues.ToArray(), _maxOutputChars);
            _jobs[jobId] = live;
            UpdateRegistryLocked();
            live.Start(OnLiveJobExited);
            return new WorkBackgroundJobInfo(
                jobId, "running", displayCommand, workingDirectory, record.StartedUtc);
        }
    }

    public async Task<WorkBackgroundPollResult?> PollAsync(
        string jobId,
        string workspaceRoot,
        string sessionId,
        long stdoutOffset = 0,
        long stderrOffset = 0,
        int waitSeconds = 0,
        CancellationToken cancellationToken = default)
    {
        LiveJob? live = ResolveOwned(jobId, workspaceRoot, sessionId);
        if (live is null) return null;

        if (waitSeconds > 0)
        {
            Task exit = live.ExitTask ?? Task.CompletedTask;
            if (!exit.IsCompleted)
            {
                using var delayCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                Task delay = Task.Delay(
                    TimeSpan.FromSeconds(Math.Clamp(waitSeconds, 1, 30)), delayCts.Token);
                Task winner = await Task.WhenAny(exit, delay).ConfigureAwait(false);
                if (winner == exit) delayCts.Cancel();
                else cancellationToken.ThrowIfCancellationRequested();
            }
        }

        return live.Poll(Math.Max(0, stdoutOffset), Math.Max(0, stderrOffset));
    }

    public async Task<WorkBackgroundInputResult> WriteInputAsync(
        string jobId,
        string workspaceRoot,
        string sessionId,
        string? text,
        bool closeStdin,
        CancellationToken cancellationToken = default)
    {
        LiveJob? live = ResolveOwned(jobId, workspaceRoot, sessionId);
        if (live is null) return new WorkBackgroundInputResult(false, "No matching background job.");

        string input = text ?? "";
        if (input.Length > _maxStdinChars)
        {
            return new WorkBackgroundInputResult(
                false,
                $"Input is larger than {_maxStdinChars:N0} characters; send smaller chunks.");
        }
        return await live.WriteInputAsync(input, closeStdin, cancellationToken).ConfigureAwait(false);
    }

    public async Task<WorkBackgroundStopResult> StopAsync(
        string jobId,
        string workspaceRoot,
        string sessionId,
        int timeoutSeconds = 5,
        CancellationToken cancellationToken = default)
    {
        LiveJob? live = ResolveOwned(jobId, workspaceRoot, sessionId);
        if (live is null)
            return new WorkBackgroundStopResult(false, false, "No matching background job.");
        if (live.HasExited)
        {
            int? code = live.ExitCode;
            return new WorkBackgroundStopResult(
                false, true, $"Process already exited{(code is int value ? $" with code {value}" : "")}.");
        }

        int waitMs = Math.Clamp(timeoutSeconds, 1, 30) * 1000;

        bool killed = false;
        string message = "";
        // A live job may have a Windows Job Object created by this manager:
        // terminate it by that handle so only this process tree is targeted.
        if (OperatingSystem.IsWindows() && live.JobHandle != IntPtr.Zero)
        {
            killed = ProcessIdentity.TryTerminateJob(live.JobHandle);
            if (!killed)
                message = "TerminateJobObject failed; trying the verified process handle.";
        }

        if (!killed)
        {
            ProcessStopResult result = ProcessIdentity.StopVerified(
                live.Record.Pid,
                live.Record.StartStamp,
                live.Record.ExecutablePath,
                entireTree: !OperatingSystem.IsWindows(),
                waitMilliseconds: waitMs);
            if (result.Outcome == ProcessStopOutcome.AlreadyExited)
                return new WorkBackgroundStopResult(false, true, result.Message);
            if (result.Outcome is ProcessStopOutcome.IdentityMismatch or ProcessStopOutcome.Failed)
                return new WorkBackgroundStopResult(false, false, result.Message);
            killed = result.Outcome == ProcessStopOutcome.Stopped;
            message = result.Message;
        }

        if (killed)
            live.MarkStopRequested();

        Task exitTask = live.ExitTask ?? Task.CompletedTask;
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Task timeout = Task.Delay(waitMs, timeoutCts.Token);
        Task winner = await Task.WhenAny(exitTask, timeout).ConfigureAwait(false);
        if (winner == exitTask) timeoutCts.Cancel();

        if (live.HasExited)
        {
            int? code = live.ExitCode;
            return new WorkBackgroundStopResult(
                true,
                false,
                $"Process stopped{(code is int value ? $" (exit code {value})" : "")}.");
        }
        return new WorkBackgroundStopResult(
            false,
            false,
            string.IsNullOrWhiteSpace(message)
                ? "Stop was requested but the process has not exited yet."
                : message);
    }

    /// <summary>
    /// Lists processes recorded by an earlier Studio instance that are still
    /// alive with the exact same identity. Dead, reused-PID or mismatched
    /// records are removed without touching any process.
    /// </summary>
    public IReadOnlyList<WorkBackgroundOrphan> FindOrphans()
    {
        lock (_gate)
        {
            List<WorkBackgroundProcessRecord> records = ReadRegistry();
            var orphans = new List<WorkBackgroundOrphan>();
            var kept = new List<WorkBackgroundProcessRecord>();
            bool changed = false;
            foreach (WorkBackgroundProcessRecord record in records)
            {
                if (string.Equals(record.OwnerInstanceId, _instanceId, StringComparison.Ordinal)
                    || _jobs.ContainsKey(record.JobId))
                {
                    kept.Add(record);
                    continue;
                }

                if (ProcessIdentity.IsAliveWithIdentity(
                    record.Pid, record.StartStamp, record.ExecutablePath))
                {
                    kept.Add(record);
                    orphans.Add(new WorkBackgroundOrphan(
                        record.JobId,
                        record.Command,
                        record.WorkingDirectory,
                        record.StartedUtc,
                        DateTimeOffset.UtcNow - record.StartedUtc));
                }
                else
                {
                    changed = true;
                }
            }

            if (changed)
                WriteRegistry(kept);
            return orphans;
        }
    }

    /// <summary>
    /// Stops one verified orphan from the startup panel. This is intentionally
    /// not exposed as an agent tool: the text-only UI action is the only path.
    /// </summary>
    public WorkBackgroundOrphanStopResult StopOrphan(string jobId)
    {
        WorkBackgroundProcessRecord? record;
        lock (_gate)
        {
            List<WorkBackgroundProcessRecord> records = ReadRegistry();
            record = records.FirstOrDefault(value =>
                string.Equals(value.JobId, jobId, StringComparison.Ordinal));
            if (record is null)
                return new WorkBackgroundOrphanStopResult(false, true, "The process record is no longer present.");
            if (string.Equals(record.OwnerInstanceId, _instanceId, StringComparison.Ordinal)
                && _jobs.ContainsKey(record.JobId))
            {
                return new WorkBackgroundOrphanStopResult(
                    false, false, "This process is managed by the current Studio session.");
            }
        }

        ProcessStopResult result = ProcessIdentity.StopVerified(
            record.Pid,
            record.StartStamp,
            record.ExecutablePath,
            entireTree: false,
            waitMilliseconds: 3000);

        if (result.Outcome == ProcessStopOutcome.Failed)
            return new WorkBackgroundOrphanStopResult(false, false, result.Message);

        bool removed = RemoveRecord(record.JobId, record.OwnerInstanceId);
        string message = result.Outcome switch
        {
            ProcessStopOutcome.Stopped => "Orphan process stopped and its record removed.",
            ProcessStopOutcome.AlreadyExited => "The process had already exited; its record was removed.",
            ProcessStopOutcome.IdentityMismatch =>
                "The process identity did not match the SharpMind record, so it was NOT stopped; the stale record was removed.",
            _ => result.Message,
        };
        return new WorkBackgroundOrphanStopResult(
            result.Outcome == ProcessStopOutcome.Stopped,
            removed,
            message);
    }

    private void OnLiveJobExited(LiveJob live)
    {
        lock (_gate)
        {
            UpdateRegistryLocked();
        }
    }

    private LiveJob? ResolveOwned(string jobId, string workspaceRoot, string sessionId)
    {
        lock (_gate)
        {
            if (string.IsNullOrWhiteSpace(jobId) || !_jobs.TryGetValue(jobId, out LiveJob? live))
                return null;
            if (!string.Equals(
                Path.GetFullPath(workspaceRoot),
                live.Record.WorkspaceRoot,
                StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
            if (!string.Equals(sessionId ?? "", live.Record.SessionId, StringComparison.Ordinal))
                return null;
            return live;
        }
    }

    private void UpdateRegistryLocked()
    {
        List<WorkBackgroundProcessRecord> existing = ReadRegistry();
        var replaced = new List<WorkBackgroundProcessRecord>();
        foreach (WorkBackgroundProcessRecord record in existing)
        {
            if (string.Equals(record.OwnerInstanceId, _instanceId, StringComparison.Ordinal)
                || _jobs.ContainsKey(record.JobId))
            {
                continue;
            }
            replaced.Add(record);
        }

        foreach (LiveJob live in _jobs.Values)
        {
            if (!live.HasExited)
                replaced.Add(live.Record);
        }
        WriteRegistry(replaced);
    }

    private bool RemoveRecord(string jobId, string ownerInstanceId)
    {
        lock (_gate)
        {
            List<WorkBackgroundProcessRecord> records = ReadRegistry();
            int removed = records.RemoveAll(record =>
                string.Equals(record.JobId, jobId, StringComparison.Ordinal)
                && string.Equals(record.OwnerInstanceId, ownerInstanceId, StringComparison.Ordinal));
            if (removed > 0) WriteRegistry(records);
            return !records.Any(record =>
                string.Equals(record.JobId, jobId, StringComparison.Ordinal)
                && string.Equals(record.OwnerInstanceId, ownerInstanceId, StringComparison.Ordinal));
        }
    }

    private List<WorkBackgroundProcessRecord> ReadRegistry()
    {
        try
        {
            if (!File.Exists(_registryPath)) return [];
            WorkBackgroundRegistry? registry = JsonFile.Read<WorkBackgroundRegistry>(_registryPath);
            if (registry is null
                || !string.Equals(registry.Schema, WorkBackgroundRegistry.CurrentSchema, StringComparison.Ordinal))
            {
                return [];
            }
            return registry.Records ?? [];
        }
        catch
        {
            return [];
        }
    }

    private void WriteRegistry(List<WorkBackgroundProcessRecord> records)
    {
        try
        {
            JsonFile.Write(_registryPath, new WorkBackgroundRegistry { Records = records });
        }
        catch
        {
            // Registry persistence is a safety aid, never a reason to fail a run.
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            // Close our Job Object handles without killing: leaving Studio must
            // leave processes running so the startup orphan panel can offer to
            // stop them. The registry record stays in place.
            foreach (LiveJob live in _jobs.Values)
            {
                if (live.JobHandle != IntPtr.Zero)
                {
                    ProcessIdentity.CloseJob(live.JobHandle);
                    live.JobHandle = IntPtr.Zero;
                }
            }
        }
    }

    private sealed class LiveJob
    {
        private readonly Lock _gate = new();
        private readonly Process _process;
        private readonly IReadOnlyList<string> _secrets;
        private readonly BoundedTextBuffer _stdout;
        private readonly BoundedTextBuffer _stderr;
        private readonly SemaphoreSlim _stdinGate = new(1, 1);
        private readonly DateTimeOffset _started;
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private bool _exited;
        private int? _exitCode;
        private bool _stoppedByUser;

        public WorkBackgroundProcessRecord Record { get; }
        public IntPtr JobHandle { get; set; }
        public Task? ExitTask { get; private set; }
        public string WorkspaceRoot => Record.WorkspaceRoot;
        public string SessionId => Record.SessionId;

        public bool HasExited
        {
            get
            {
                lock (_gate) return _exited;
            }
        }

        public int? ExitCode
        {
            get
            {
                lock (_gate) return _exitCode;
            }
        }

        public LiveJob(
            WorkBackgroundProcessRecord record,
            Process process,
            IntPtr jobHandle,
            IReadOnlyList<string> secrets,
            int maxOutputChars)
        {
            Record = record;
            _process = process;
            JobHandle = jobHandle;
            _secrets = secrets;
            _stdout = new BoundedTextBuffer(maxOutputChars);
            _stderr = new BoundedTextBuffer(maxOutputChars);
            _started = record.StartedUtc;
        }

        public void Start(Action<LiveJob> onExited)
        {
            _ = PumpAsync(_process.StandardOutput, _stdout);
            _ = PumpAsync(_process.StandardError, _stderr);
            ExitTask = Task.Run(async () =>
            {
                try
                {
                    await _process.WaitForExitAsync().ConfigureAwait(false);
                }
                catch
                {
                }
                int? code = null;
                try { code = _process.ExitCode; } catch { }
                lock (_gate)
                {
                    _exited = true;
                    _exitCode = code;
                }
                onExited(this);
            });
        }

        public void MarkStopRequested()
        {
            lock (_gate) _stoppedByUser = true;
        }

        public WorkBackgroundPollResult Poll(long stdoutOffset, long stderrOffset)
        {
            BufferRead stdout = _stdout.Read(stdoutOffset);
            BufferRead stderr = _stderr.Read(stderrOffset);
            string stdoutText = SecretTemplate.Redact(stdout.Text, _secrets);
            string stderrText = SecretTemplate.Redact(stderr.Text, _secrets);
            lock (_gate)
            {
                string status = !_exited
                    ? "running"
                    : _stoppedByUser
                        ? "stopped"
                        : "exited";
                return new WorkBackgroundPollResult(
                    Record.JobId,
                    status,
                    _exited ? _exitCode : null,
                    _clock.Elapsed,
                    Record.Command,
                    Record.WorkingDirectory,
                    stdoutText,
                    stderrText,
                    stdout.NextOffset,
                    stderr.NextOffset,
                    stdout.Truncated,
                    stderr.Truncated,
                    stdout.TotalChars,
                    stderr.TotalChars);
            }
        }

        public async Task<WorkBackgroundInputResult> WriteInputAsync(
            string text,
            bool closeStdin,
            CancellationToken cancellationToken)
        {
            if (HasExited)
                return new WorkBackgroundInputResult(false, "The process has already exited.");
            if (text.Length == 0 && !closeStdin)
                return new WorkBackgroundInputResult(true, "No input sent.");

            await _stdinGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (HasExited)
                    return new WorkBackgroundInputResult(false, "The process has already exited.");
                try
                {
                    if (text.Length > 0)
                    {
                        await _process.StandardInput.WriteAsync(text.AsMemory(), cancellationToken)
                            .ConfigureAwait(false);
                        await _process.StandardInput.FlushAsync(cancellationToken).ConfigureAwait(false);
                    }
                    if (closeStdin)
                        _process.StandardInput.Close();
                    return new WorkBackgroundInputResult(
                        true,
                        closeStdin
                            ? $"Wrote {text.Length:N0} character(s) and closed stdin."
                            : $"Wrote {text.Length:N0} character(s) to stdin.");
                }
                catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException)
                {
                    return new WorkBackgroundInputResult(
                        false, $"Could not write stdin: {ex.GetBaseException().Message}");
                }
            }
            finally
            {
                _stdinGate.Release();
            }
        }

        private static async Task PumpAsync(StreamReader reader, BoundedTextBuffer target)
        {
            var buffer = new char[8192];
            try
            {
                while (true)
                {
                    int read = await reader.ReadAsync(buffer.AsMemory()).ConfigureAwait(false);
                    if (read == 0) break;
                    target.Append(new string(buffer, 0, read));
                }
            }
            catch
            {
                // A broken pipe after the process ends is expected.
            }
        }
    }

    private sealed class BoundedTextBuffer(int maxChars)
    {
        private readonly Lock _gate = new();
        private readonly StringBuilder _text = new();
        private long _start;
        private long _total;

        public void Append(string text)
        {
            if (text.Length == 0) return;
            lock (_gate)
            {
                _text.Append(text);
                _total += text.Length;
                if (_text.Length > maxChars)
                {
                    int remove = _text.Length - maxChars;
                    _text.Remove(0, remove);
                    _start += remove;
                }
            }
        }

        public BufferRead Read(long offset)
        {
            lock (_gate)
            {
                long start = Math.Max(0, offset);
                bool truncated = start < _start;
                long from = Math.Max(start, _start);
                int index = (int)Math.Min(from - _start, _text.Length);
                string text = index >= _text.Length ? "" : _text.ToString(index, _text.Length - index);
                return new BufferRead(
                    text,
                    _start + _text.Length,
                    truncated,
                    _total);
            }
        }
    }

    private sealed record BufferRead(
        string Text,
        long NextOffset,
        bool Truncated,
        long TotalChars);
}
