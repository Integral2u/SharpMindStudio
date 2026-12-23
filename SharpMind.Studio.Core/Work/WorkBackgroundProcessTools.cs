using System.Diagnostics;
using System.Text;
using SharpMind.Core;
using SharpMind.Studio.Core.Mcp;
using SharpMind.Studio.Core.Vault;

namespace SharpMind.Studio.Core.Work;

/// <summary>
/// Background process lifecycle tools. Start uses the same command allowlist,
/// path jail, permission gate and secret handling as RunProcess. Poll, input
/// and stop only accept job IDs owned by the calling workspace/session; there
/// is no way to name an arbitrary PID.
/// </summary>
public sealed class WorkBackgroundProcessTools(
    WorkBackgroundProcessManager manager,
    string projectRoot,
    IReadOnlyList<string> allowedRoots,
    Func<WorkToolAccess, Task<bool>>? permission = null,
    ISecretResolver? secrets = null,
    CommandPolicy? policy = null,
    Func<string>? currentDirectory = null,
    string? sessionId = null,
    Func<string, bool>? refused = null)
{
    private readonly WorkPathPolicy _paths = new(projectRoot, allowedRoots);
    private readonly string _workspaceRoot = Path.GetFullPath(projectRoot);
    private readonly ISecretResolver _secrets = secrets ?? NullSecretResolver.Instance;
    private readonly CommandPolicy? _policy = policy;
    private readonly Func<string>? _currentDirectory = currentDirectory;
    private readonly string _sessionId = sessionId ?? "";
    private readonly Func<string, bool>? _refused = refused;

    [ToolDesc(
        "Starts a program in the background inside an allowed context folder and returns its job ID. "
        + "Use PollProcess to read output, SendProcessInput to write stdin, and StopProcess to end it. "
        + "No shell interprets arguments. The program must be allowed by the project's command policy, "
        + "and StartProcess needs Run permission like RunProcess. The job belongs to this Work session; "
        + "closing Studio leaves it running until the startup orphan panel offers to stop it.")]
    public async Task<string> StartProcess(
        [ToolDesc("Executable to run, for example dotnet, git or rg. A bare name is resolved from PATH.")] string fileName,
        [ToolDesc("Arguments as one command-line string. Quotes group a value; no shell expansion happens.")] string arguments = "",
        [ToolDesc("Working directory relative to the session directory. Defaults to the current session directory.")] string workingDirectory = ".")
    {
        try
        {
            if (string.IsNullOrWhiteSpace(fileName))
                return "A program name is required.";

            string baseDirectory = _currentDirectory?.Invoke() ?? _paths.Root;
            string target = string.IsNullOrWhiteSpace(workingDirectory) || workingDirectory == "."
                ? baseDirectory
                : workingDirectory;
            string cwd = _paths.ResolveDirectory(target, baseDirectory);

            AllowedCommandMatch? match = null;
            if (_policy is not null)
            {
                if (_policy.IsEmpty)
                {
                    return "No commands are allowed for this project. Add a command to the "
                        + "allowlist or switch Command access to Unrestricted.";
                }
                match = _policy.Resolve(fileName);
                if (match is null)
                {
                    if (_policy.HasUnresolvedEntry(fileName))
                    {
                        return $"Command '{fileName}' is allowed but could not be resolved to a "
                            + "native executable. Install it, or update the allowlist entry with its full path.";
                    }
                    return $"Command '{fileName}' is not in the allowed list. Allowed: {_policy.AllowedNames}.";
                }
            }

            string executable = match?.Executable ?? fileName;
            string prefix = match is null ? "" : string.Join(" ", match.PrefixArguments);
            string commandLine = string.Join(
                " ",
                new[] { fileName, prefix, arguments }.Where(value => !string.IsNullOrWhiteSpace(value)));
            IReadOnlyList<string> secretNames = match is null
                ? SecretTemplate.Names(arguments)
                : [.. SecretTemplate.Names(prefix).Concat(SecretTemplate.Names(arguments))];
            string detail = secretNames.Count > 0
                ? $"{commandLine} (uses secret: {string.Join(", ", secretNames)})"
                : commandLine;

            if (permission is null
                || !await permission(new WorkToolAccess(
                    nameof(StartProcess), WorkToolCategory.Execute, cwd) { Detail = detail })
                    .ConfigureAwait(false))
            {
                return $"Permission denied for StartProcess. Set StartProcess to Ask or Always "
                    + "under Enabled tools; if it is already Ask, set the Run permission for "
                    + $"'{cwd}' to Ask or Always.";
            }

            var used = new List<SecretUse>();
            var expanded = new List<string>();
            if (match is not null)
            {
                foreach (string prefixArgument in match.PrefixArguments)
                {
                    SecretExpansion expansion = SecretTemplate.Expand(prefixArgument, _secrets.Resolve);
                    if (expansion.Missing.Count > 0)
                        return new SecretMissingException(expansion.Missing).Message;
                    used.AddRange(expansion.Used);
                    expanded.Add(expansion.Text);
                }
            }
            foreach (string argument in SplitArguments(arguments ?? ""))
            {
                SecretExpansion expansion = SecretTemplate.Expand(argument, _secrets.Resolve);
                if (expansion.Missing.Count > 0)
                    return new SecretMissingException(expansion.Missing).Message;
                used.AddRange(expansion.Used);
                expanded.Add(expansion.Text);
            }

            string[] secretValues = [.. used
                .Select(use => use.Value)
                .Where(value => value.Length > 0)
                .Distinct(StringComparer.Ordinal)];
            ProcessStartInfo startInfo = McpCommandResolver.CreateStartInfo(
                executable, expanded, new Dictionary<string, string>());
            startInfo.WorkingDirectory = cwd;

            WorkBackgroundJobInfo info = manager.Start(
                startInfo, detail, cwd, _workspaceRoot, _sessionId, secretValues);
            return $"Started background process.\n"
                + $"Job: {info.JobId}\n"
                + "Status: running\n"
                + $"Command: {info.Command}\n"
                + $"Working directory: {info.WorkingDirectory}\n"
                + "Use PollProcess to read output, SendProcessInput to write stdin, "
                + "and StopProcess to end it.";
        }
        catch (Exception ex)
        {
            return $"Error starting background process: {ex.GetBaseException().Message}";
        }
    }

    [ToolDesc(
        "Reads new output and status for a background process started in this Work session. "
        + "Pass the next stdout/stderr offsets from the previous poll to read only new output. "
        + "waitSeconds optionally waits for the process to finish (up to 30 seconds).")]
    public async Task<string> PollProcess(
        [ToolDesc("Job ID returned by StartProcess.")] string jobId,
        [ToolDesc("Character offset already read from stdout. Defaults to 0.")] long stdoutOffset = 0,
        [ToolDesc("Character offset already read from stderr. Defaults to 0.")] long stderrOffset = 0,
        [ToolDesc("Seconds to wait for exit before returning the current snapshot. 0 does not wait.")] int waitSeconds = 0)
    {
        if (string.IsNullOrWhiteSpace(jobId)) return "A job ID is required.";
        if (_refused?.Invoke(nameof(PollProcess)) == true)
            return "Permission denied: PollProcess is set to Off or Never for this session.";
        WorkBackgroundPollResult? result = await manager.PollAsync(
            jobId, _workspaceRoot, _sessionId,
            stdoutOffset, stderrOffset, waitSeconds).ConfigureAwait(false);
        if (result is null)
            return $"Background process not found in this session: {jobId}";

        var text = new StringBuilder();
        text.AppendLine($"Job: {result.JobId}");
        text.AppendLine($"Status: {result.Status}");
        text.AppendLine($"Exit code: {(result.ExitCode is int code ? code.ToString() : "none")}");
        text.AppendLine($"Elapsed: {result.Elapsed.TotalSeconds:0.00}s");
        text.AppendLine($"Command: {result.Command}");
        text.AppendLine($"Working directory: {result.WorkingDirectory}");
        text.AppendLine(
            $"Stdout: nextOffset={result.NextStdoutOffset}, totalChars={result.StdoutTotalChars}, "
            + $"truncated={(result.StdoutTruncated ? "true" : "false")}");
        text.AppendLine(FormatStream(result.Stdout));
        text.AppendLine(
            $"Stderr: nextOffset={result.NextStderrOffset}, totalChars={result.StderrTotalChars}, "
            + $"truncated={(result.StderrTruncated ? "true" : "false")}");
        text.Append(FormatStream(result.Stderr));
        return text.ToString().TrimEnd();
    }

    [ToolDesc(
        "Writes UTF-8 text to the stdin of a background process started in this Work session. "
        + "Set closeStdin=true to close stdin after this write (many programs wait for EOF).")]
    public async Task<string> SendProcessInput(
        [ToolDesc("Job ID returned by StartProcess.")] string jobId,
        [ToolDesc("Text to write to stdin. Backslash escapes are literal.")] string text = "",
        [ToolDesc("Close stdin after writing the text.")] bool closeStdin = false)
    {
        if (string.IsNullOrWhiteSpace(jobId)) return "A job ID is required.";
        if (_refused?.Invoke(nameof(SendProcessInput)) == true)
            return "Permission denied: SendProcessInput is set to Off or Never for this session.";
        WorkBackgroundInputResult result = await manager.WriteInputAsync(
            jobId, _workspaceRoot, _sessionId, text ?? "", closeStdin).ConfigureAwait(false);
        return result.Success ? result.Message : $"Input not sent: {result.Message}";
    }

    [ToolDesc(
        "Stops a background process started in this Work session. It kills the process tree "
        + "(through the job handle on Windows) and waits for exit. It cannot stop arbitrary "
        + "processes or jobs owned by another session.")]
    public async Task<string> StopProcess(
        [ToolDesc("Job ID returned by StartProcess.")] string jobId,
        [ToolDesc("Seconds to wait for the process tree to exit.")] int timeoutSeconds = 5)
    {
        if (string.IsNullOrWhiteSpace(jobId)) return "A job ID is required.";
        if (_refused?.Invoke(nameof(StopProcess)) == true)
            return "Permission denied: StopProcess is set to Off or Never for this session.";
        WorkBackgroundStopResult result = await manager.StopAsync(
            jobId, _workspaceRoot, _sessionId, timeoutSeconds).ConfigureAwait(false);
        return $"Stopped: {(result.Stopped ? "true" : "false")}\n"
            + $"Already exited: {(result.AlreadyExited ? "true" : "false")}\n"
            + result.Message;
    }

    private static string FormatStream(string text) =>
        string.IsNullOrEmpty(text) ? "(no new output)" : text.TrimEnd('\n', '\r');

    private static IEnumerable<string> SplitArguments(string text)
    {
        var current = new StringBuilder();
        bool quoted = false;
        foreach (char character in text)
        {
            if (character == '"')
            {
                quoted = !quoted;
                continue;
            }
            if (!quoted && char.IsWhiteSpace(character))
            {
                if (current.Length == 0) continue;
                yield return current.ToString();
                current.Clear();
                continue;
            }
            current.Append(character);
        }
        if (current.Length > 0) yield return current.ToString();
    }
}
