using System.Text;
using SharpMind.Studio.Core.Vault;

namespace SharpMind.Studio.Core.Work;

/// <summary>Formats and redacts the result of a curated CLI wrapper.</summary>
public sealed class CliToolRunner(WorkCommandRunner runner)
{
    private const int MaxOutput = 20_000;

    public async Task<string> RunAsync(
        string toolName,
        string executable,
        IReadOnlyList<string> arguments,
        string workingDirectory,
        int timeoutSeconds = 120,
        Func<WorkCommandResult, string>? format = null)
    {
        WorkCommandResult result = await runner.RunAsync(
            toolName,
            executable,
            arguments,
            workingDirectory,
            timeoutSeconds: timeoutSeconds).ConfigureAwait(false);

        if (result.Error is not null) return result.Error;

        string body;
        if (format is not null)
        {
            body = format(result).TrimEnd();
        }
        else
        {
            var text = new StringBuilder();
            if (result.TimedOut)
                text.Append($"Timed out after {timeoutSeconds}s; the process tree was killed.\n");
            if (!string.IsNullOrWhiteSpace(result.Stdout))
                text.Append("\nstdout:\n").Append(result.Stdout.TrimEnd()).Append('\n');
            if (!string.IsNullOrWhiteSpace(result.Stderr))
                text.Append("\nstderr:\n").Append(result.Stderr.TrimEnd()).Append('\n');
            body = text.ToString().TrimEnd();
        }

        var prefix = new StringBuilder();
        prefix.Append($"Exit code {result.ExitCode}.\n");
        prefix.Append($"Command: {FormatCommand(executable, arguments)}\n");
        prefix.Append($"Working directory: {result.WorkingDirectory ?? workingDirectory}\n");
        prefix.Append($"Elapsed: {result.Duration.TotalSeconds:0.00}s.\n");
        prefix.Append($"Timed out: {(result.TimedOut ? "true" : "false")}.\n");

        var truncations = new List<string>();
        if (result.StdoutTruncated)
            truncations.Add(
                $"stdout exceeded 2 MB capture limit ({result.StdoutTotalChars:N0} chars total)");
        if (result.StderrTruncated)
            truncations.Add(
                $"stderr exceeded 2 MB capture limit ({result.StderrTotalChars:N0} chars total)");

        int originalLength = body.Length;
        int budget = Math.Max(0, MaxOutput - prefix.Length - 200);
        if (originalLength > budget)
        {
            body = body[..budget]
                + $"\n[output truncated: showing {budget:N0} of {originalLength:N0} body chars]\n";
            truncations.Add(
                $"body cut to {budget:N0} of {originalLength:N0} chars");
        }

        var output = new StringBuilder();
        output.Append(prefix);
        output.Append(truncations.Count == 0
            ? "Truncated: false.\n"
            : $"Truncated: true ({string.Join("; ", truncations)}).\n");
        if (body.Length > 0) output.Append(body);

        return SecretTemplate.Redact(output.ToString().TrimEnd(), result.SecretValues);
    }

    private static string FormatCommand(string executable, IReadOnlyList<string> arguments)
    {
        var text = new StringBuilder(executable);
        foreach (string argument in arguments)
            text.Append(' ').Append(QuoteArgument(argument));
        return text.ToString();
    }

    private static string QuoteArgument(string argument)
    {
        if (argument.Length == 0 || argument.Any(char.IsWhiteSpace) || argument.Contains('"'))
            return "\"" + argument.Replace("\"", "\\\"") + "\"";
        return argument;
    }
}
