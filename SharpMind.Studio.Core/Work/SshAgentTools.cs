using System.Text;
using SharpMind.Core;
using SharpMind.Studio.Core.Compute;

namespace SharpMind.Studio.Core.Work;

/// <summary>The tool-facing description of a saved Compute host.</summary>
public sealed record SshToolProfile(string Id, string Name, string Target);

/// <summary>
/// Agent tools for the Compute hosts that already have SSH configured. The
/// caller supplies the profiles and credentials, so this class never reads the
/// settings file and never accepts a host, user or key from the model.
/// </summary>
public sealed class SshAgentTools(
    Func<IReadOnlyList<SshToolProfile>> profiles,
    Func<string, SshCredentials?> resolve,
    ISshCommandRunner ssh)
{
    public const string Group = "Remote · SSH";
    private const int MaxOutput = 12_000;

    [ToolDesc(
        "Lists the saved Compute hosts that can be reached over SSH. "
        + "Use the returned name with ssh_run or ssh_probe.")]
    public Task<string> ssh_profiles()
    {
        IReadOnlyList<SshToolProfile> saved = profiles();
        if (saved.Count == 0)
        {
            return Task.FromResult(
                "No Compute host has SSH configured. Add a host in Settings > Providers > Compute.");
        }

        var output = new StringBuilder();
        foreach (SshToolProfile profile in saved)
            output.AppendLine($"- {profile.Name} ({profile.Id}): {profile.Target}");
        return Task.FromResult(output.ToString().TrimEnd());
    }

    [ToolDesc(
        "Runs a shell command on a saved Compute host over SSH and returns the exit code, "
        + "stdout and stderr. The host must already exist in Settings > Providers > Compute. "
        + "This is a real remote command; ask before changing anything.")]
    public async Task<string> ssh_run(
        [ToolDesc("Saved host name or id from ssh_profiles.")] string profile,
        [ToolDesc("Shell command to run on the remote host.")] string command,
        [ToolDesc("Timeout in seconds. Clamped to 5-600.")] int timeoutSeconds = 120)
    {
        if (string.IsNullOrWhiteSpace(command))
            return "A command is required.";

        SshCredentials? credentials = Resolve(profile, out string? error);
        if (credentials is null) return error!;

        int timeout = Math.Clamp(timeoutSeconds, 5, 600);
        try
        {
            SshRunResult result = await ssh.ExecuteAsync(
                credentials,
                command,
                TimeSpan.FromSeconds(timeout)).ConfigureAwait(false);

            var output = new StringBuilder();
            output.AppendLine($"Exit code {result.ExitCode}.");
            if (!string.IsNullOrWhiteSpace(result.Output))
                output.AppendLine().AppendLine("stdout:").AppendLine(Truncate(result.Output));
            if (!string.IsNullOrWhiteSpace(result.Error))
                output.AppendLine().AppendLine("stderr:").AppendLine(Truncate(result.Error));
            if (string.IsNullOrWhiteSpace(result.Output) && string.IsNullOrWhiteSpace(result.Error))
                output.AppendLine("No output.");
            return output.ToString().TrimEnd();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return $"SSH command failed: {ex.Message}";
        }
    }

    [ToolDesc(
        "Shows the operating system, Docker, NVIDIA GPU and free disk status of a saved "
        + "Compute host over SSH. Use it before running a longer remote command.")]
    public async Task<string> ssh_probe(
        [ToolDesc("Saved host name or id from ssh_profiles.")] string profile)
    {
        SshCredentials? credentials = Resolve(profile, out string? error);
        if (credentials is null) return error!;

        try
        {
            SshProbe probe = await ssh.ProbeAsync(
                credentials, timeout: TimeSpan.FromSeconds(60)).ConfigureAwait(false);
            return probe.Summary;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return $"SSH probe failed: {ex.Message}";
        }
    }

    private SshCredentials? Resolve(string profile, out string? error)
    {
        IReadOnlyList<SshToolProfile> saved = profiles();
        SshToolProfile? match = saved.FirstOrDefault(value =>
            string.Equals(value.Id, profile?.Trim(), StringComparison.OrdinalIgnoreCase)
            || string.Equals(value.Name, profile?.Trim(), StringComparison.OrdinalIgnoreCase));

        if (match is null)
        {
            error = saved.Count == 0
                ? "No Compute host has SSH configured. Add one in Settings > Providers > Compute."
                : $"Unknown SSH profile '{profile}'. Call ssh_profiles for the saved hosts.";
            return null;
        }

        SshCredentials? credentials = resolve(match.Id);
        if (credentials is null)
        {
            error = $"The SSH credentials for {match.Name} are not saved. Open Settings > Providers "
                + "> Compute and add the host, user and key or password.";
            return null;
        }

        error = null;
        return credentials;
    }

    private static string Truncate(string text) =>
        text.Length <= MaxOutput ? text : text[..MaxOutput] + "\n[output truncated]";
}
