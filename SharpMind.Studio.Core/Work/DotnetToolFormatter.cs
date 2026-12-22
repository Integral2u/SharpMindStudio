using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace SharpMind.Studio.Core.Work;

/// <summary>
/// Turns dotnet build/test console output into compact structured fields so the
/// agent can act on failures without re-reading the whole log.
/// </summary>
internal static partial class DotnetToolFormatter
{
    private const int MaxDiagnostics = 50;
    private const int MaxFailures = 20;
    private const int MaxRawExcerpt = 4000;

    internal sealed record Diagnostic(
        string Severity,
        string Code,
        string? File,
        int? Line,
        int? Column,
        string Message)
    {
        public string Location => File is null
            ? "(no location)"
            : Line is null
                ? File
                : Column is null
                    ? $"{File}:{Line}"
                    : $"{File}:{Line}:{Column}";
    }

    internal sealed record TestFailure(string Name, string Message, string StackTrace);

    internal sealed record BuildArtifact(string Project, string Path);

    [GeneratedRegex(
        @"(?<result>Passed|Failed)!\s+-\s+Failed:\s*(?<failed>\d+),\s*Passed:\s*(?<passed>\d+),\s*Skipped:\s*(?<skipped>\d+),\s*Total:\s*(?<total>\d+),\s*Duration:\s*(?<duration>[^\r\n]+?)\s+-\s+(?<assembly>[^\r\n]+)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TestSummaryRegex();

    [GeneratedRegex(
        @"^\s*(?<project>[^\r\n]+?)\s+->\s+(?<path>[^\r\n]+?)\s*$",
        RegexOptions.CultureInvariant)]
    private static partial Regex ArtifactRegex();

    [GeneratedRegex(
        @"^Failed\s+(?<name>.+?)\s*\[[^\]]*\]$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FailedTestRegex();

    public static string FormatBuild(WorkCommandResult result)
    {
        string combined = Combine(result);
        List<Diagnostic> diagnostics = ParseDiagnostics(combined);
        int errors = diagnostics.Count(d => d.Severity == "error");
        bool succeeded = result.ExitCode == 0 && !result.TimedOut && errors == 0;

        var text = new StringBuilder();
        text.Append($"Build: {(succeeded ? "succeeded" : "failed")}.\n");
        if (result.TimedOut) text.Append("Timed out before the build completed.\n");
        if (diagnostics.Count > 0)
            AppendDiagnostics(text, diagnostics);
        else
            text.Append("Diagnostics: 0 (0 errors, 0 warnings).\n");

        AppendArtifacts(text, combined);

        if (!succeeded && diagnostics.Count == 0)
        {
            string raw = RawTail(combined);
            if (raw.Length > 0)
                text.Append("Raw output:\n").Append(raw).Append('\n');
        }
        return text.ToString().TrimEnd();
    }

    public static string FormatTest(WorkCommandResult result)
    {
        string combined = Combine(result);
        List<Diagnostic> diagnostics = ParseDiagnostics(combined);
        var summaries = new List<TestSummary>();
        foreach (Match match in TestSummaryRegex().Matches(combined))
        {
            summaries.Add(new TestSummary(
                match.Groups["result"].Value,
                ParseInt(match.Groups["failed"].Value),
                ParseInt(match.Groups["passed"].Value),
                ParseInt(match.Groups["skipped"].Value),
                ParseInt(match.Groups["total"].Value),
                match.Groups["duration"].Value.Trim(),
                match.Groups["assembly"].Value.Trim()));
        }

        List<TestFailure> failures = ParseFailures(combined);
        int failed = summaries.Sum(summary => summary.Failed);
        int passed = summaries.Sum(summary => summary.Passed);
        int skipped = summaries.Sum(summary => summary.Skipped);
        int total = summaries.Sum(summary => summary.Total);

        var text = new StringBuilder();
        if (summaries.Count == 0)
        {
            bool success = result.ExitCode == 0 && !result.TimedOut
                && diagnostics.All(d => d.Severity != "error");
            text.Append($"Test result: {(success ? "succeeded" : "failed")} (no test summary was found).\n");
            if (result.TimedOut) text.Append("Timed out before the test run completed.\n");
            if (diagnostics.Count > 0)
            {
                AppendDiagnostics(text, diagnostics);
            }
            else
            {
                string raw = RawTail(combined);
                if (raw.Length > 0)
                    text.Append("Raw output:\n").Append(raw).Append('\n');
            }
            return text.ToString().TrimEnd();
        }

        bool testsSucceeded = failed == 0 && result.ExitCode == 0 && !result.TimedOut
            && summaries.All(summary => string.Equals(summary.Result, "Passed", StringComparison.OrdinalIgnoreCase));
        text.Append($"Test result: {(testsSucceeded ? "succeeded" : "failed")}.\n");
        text.Append($"Passed: {passed}; Failed: {failed}; Skipped: {skipped}; Total: {total}.\n");
        string duration = string.Join(" + ", summaries
            .Select(summary => summary.Duration)
            .Where(value => value.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase));
        if (duration.Length > 0) text.Append($"Duration: {duration}.\n");
        if (summaries.Count > 1)
        {
            text.Append("Assemblies:\n");
            foreach (TestSummary summary in summaries)
                text.Append($"- {summary.Assembly}: {summary.Result} ({summary.Passed}/{summary.Total})\n");
        }

        if (diagnostics.Count > 0)
            AppendDiagnostics(text, diagnostics);

        if (failures.Count > 0)
        {
            text.Append($"Failures ({failed}):\n");
            foreach (TestFailure failure in failures.Take(MaxFailures))
            {
                text.Append($"- {failure.Name}\n");
                if (failure.Message.Length > 0)
                    text.Append("  message: ").Append(Clip(failure.Message, 1200)).Append('\n');
                if (failure.StackTrace.Length > 0)
                    text.Append("  stack: ").Append(Clip(failure.StackTrace, 1200)).Append('\n');
            }
            if (failures.Count > MaxFailures)
                text.Append($"- ... {failures.Count - MaxFailures} more failing tests\n");
        }
        else if (failed > 0)
        {
            string raw = RawTail(combined);
            if (raw.Length > 0)
                text.Append("Raw output:\n").Append(raw).Append('\n');
        }

        return text.ToString().TrimEnd();
    }

    internal static List<BuildArtifact> ParseArtifacts(string output)
    {
        var artifacts = new List<BuildArtifact>();
        var seen = new HashSet<string>(
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (string rawLine in output.Replace("\r\n", "\n").Split('\n'))
        {
            string line = rawLine.TrimEnd();
            if (line.Length == 0) continue;
            Match match = ArtifactRegex().Match(line);
            if (!match.Success) continue;
            string path = match.Groups["path"].Value.Trim();
            if (!Path.IsPathRooted(path)) continue;
            try
            {
                path = Path.GetFullPath(path);
            }
            catch
            {
                continue;
            }
            if (!seen.Add(path)) continue;
            artifacts.Add(new BuildArtifact(match.Groups["project"].Value.Trim(), path));
        }
        return artifacts;
    }

    internal static List<Diagnostic> ParseDiagnostics(string output)
    {
        var diagnostics = new List<Diagnostic>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string rawLine in output.Replace("\r\n", "\n").Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.Length == 0) continue;
            Diagnostic? diagnostic = ParseDiagnostic(line);
            if (diagnostic is null) continue;

            string key = string.Join(
                "|",
                diagnostic.Severity,
                diagnostic.Code,
                diagnostic.File,
                diagnostic.Line,
                diagnostic.Column,
                diagnostic.Message);
            if (seen.Add(key)) diagnostics.Add(diagnostic);
        }
        return diagnostics;
    }

    internal static List<TestFailure> ParseFailures(string output)
    {
        string[] lines = output.Replace("\r\n", "\n").Split('\n');
        var failures = new List<TestFailure>();
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].Trim();
            if (line.StartsWith("Failed!", StringComparison.OrdinalIgnoreCase)) continue;
            Match match = FailedTestRegex().Match(line);
            if (!match.Success) continue;

            string name = match.Groups["name"].Value.Trim();
            var message = new StringBuilder();
            var stack = new StringBuilder();
            string? section = null;
            for (int j = i + 1; j < lines.Length; j++)
            {
                string raw = lines[j];
                string trimmed = raw.Trim();
                if (trimmed.StartsWith("Failed!", StringComparison.OrdinalIgnoreCase)
                    || trimmed.StartsWith("Passed!", StringComparison.OrdinalIgnoreCase)
                    || FailedTestRegex().IsMatch(trimmed))
                {
                    break;
                }

                if (trimmed.StartsWith("Error Message:", StringComparison.OrdinalIgnoreCase))
                {
                    section = "message";
                    string after = trimmed["Error Message:".Length..].Trim();
                    if (after.Length > 0) message.Append(after);
                    continue;
                }
                if (trimmed.StartsWith("Stack Trace:", StringComparison.OrdinalIgnoreCase))
                {
                    section = "stack";
                    continue;
                }
                if (trimmed.StartsWith("Standard Output Messages:", StringComparison.OrdinalIgnoreCase)
                    || trimmed.StartsWith("Standard Error Messages:", StringComparison.OrdinalIgnoreCase))
                {
                    section = null;
                    continue;
                }

                if (section == "message")
                {
                    if (trimmed.Length == 0) continue;
                    if (message.Length > 0) message.Append('\n');
                    message.Append(raw.TrimEnd());
                }
                else if (section == "stack")
                {
                    if (trimmed.Length == 0) continue;
                    if (stack.Length > 0) stack.Append('\n');
                    stack.Append(raw.TrimEnd());
                }
            }

            failures.Add(new TestFailure(
                name,
                message.ToString().Trim(),
                stack.ToString().Trim()));
        }
        return failures;
    }

    private static Diagnostic? ParseDiagnostic(string line)
    {
        int marker = line.IndexOf(": error ", StringComparison.OrdinalIgnoreCase);
        string severity = "error";
        if (marker < 0)
        {
            marker = line.IndexOf(": warning ", StringComparison.OrdinalIgnoreCase);
            severity = "warning";
        }

        string locationText;
        string body;
        if (marker >= 0)
        {
            locationText = line[..marker].Trim();
            body = line[(marker + 2)..];
        }
        else if (line.StartsWith("error ", StringComparison.OrdinalIgnoreCase))
        {
            locationText = "";
            body = line;
            severity = "error";
        }
        else if (line.StartsWith("warning ", StringComparison.OrdinalIgnoreCase))
        {
            locationText = "";
            body = line;
            severity = "warning";
        }
        else
        {
            return null;
        }

        if (!body.StartsWith(severity + " ", StringComparison.OrdinalIgnoreCase)) return null;
        string rest = body[(severity.Length + 1)..];
        int colon = rest.IndexOf(':');
        if (colon <= 0) return null;

        string code = rest[..colon].Trim();
        if (code.Length == 0 || code.Any(char.IsWhiteSpace)) return null;
        string detail = rest[(colon + 1)..].Trim();
        detail = StripProjectSuffix(detail);
        (string? file, int? lineNumber, int? column) = ParseLocation(locationText);
        return new Diagnostic(severity, code, file, lineNumber, column, detail);
    }

    private static string StripProjectSuffix(string message)
    {
        if (!message.EndsWith(']')) return message;
        int bracket = message.LastIndexOf(" [", StringComparison.Ordinal);
        if (bracket <= 0) return message;

        string project = message[(bracket + 2)..^1];
        if (project.Contains(".csproj", StringComparison.OrdinalIgnoreCase)
            || project.Contains(".fsproj", StringComparison.OrdinalIgnoreCase)
            || project.Contains(".vbproj", StringComparison.OrdinalIgnoreCase)
            || project.Contains(".proj", StringComparison.OrdinalIgnoreCase)
            || project.Contains(".sln", StringComparison.OrdinalIgnoreCase))
        {
            return message[..bracket].TrimEnd();
        }
        return message;
    }

    private static (string? File, int? Line, int? Column) ParseLocation(string text)
    {
        if (text.Length == 0) return (null, null, null);

        int close = text.LastIndexOf(')');
        int open = text.LastIndexOf('(', close >= 0 ? close : text.Length - 1);
        if (open > 0 && close > open)
        {
            string inside = text[(open + 1)..close];
            string[] parts = inside.Split(',');
            if (parts.Length is 1 or 2
                && int.TryParse(parts[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int line))
            {
                int? column = null;
                if (parts.Length == 2)
                {
                    if (!int.TryParse(
                        parts[1].Trim(),
                        NumberStyles.Integer,
                        CultureInfo.InvariantCulture,
                        out int parsedColumn))
                    {
                        return (text, null, null);
                    }
                    column = parsedColumn;
                }
                return (text[..open].Trim(), line, column);
            }
        }

        return (text, null, null);
    }

    private static void AppendArtifacts(StringBuilder text, string output)
    {
        List<BuildArtifact> artifacts = ParseArtifacts(output);
        text.Append($"Artifacts: {artifacts.Count}\n");
        if (artifacts.Count == 0)
        {
            text.Append("  (no project outputs were reported)\n");
            return;
        }
        foreach (BuildArtifact artifact in artifacts)
        {
            string status;
            try
            {
                if (File.Exists(artifact.Path))
                {
                    var info = new FileInfo(artifact.Path);
                    status = $"exists, {info.Length:N0} bytes, modified {info.LastWriteTimeUtc:yyyy-MM-dd HH:mm:ss}Z";
                }
                else
                {
                    status = "reported by MSBuild but not found on disk";
                }
            }
            catch (Exception ex)
            {
                status = $"could not inspect: {ex.Message}";
            }
            text.Append($"- {artifact.Project} -> {artifact.Path} ({status})\n");
        }
    }

    private static void AppendDiagnostics(StringBuilder text, List<Diagnostic> diagnostics)
    {
        if (diagnostics.Count == 0) return;
        int errors = diagnostics.Count(d => d.Severity == "error");
        int warnings = diagnostics.Count - errors;
        text.Append($"Diagnostics: {diagnostics.Count} ({Plural(errors, "error")}, {Plural(warnings, "warning")}).\n");
        foreach (Diagnostic diagnostic in diagnostics.Take(MaxDiagnostics))
        {
            text.Append($"- {diagnostic.Severity} {diagnostic.Code} at {diagnostic.Location}: ")
                .Append(diagnostic.Message)
                .Append('\n');
        }
        if (diagnostics.Count > MaxDiagnostics)
            text.Append($"- ... {diagnostics.Count - MaxDiagnostics} more diagnostics\n");
    }

    private static string Combine(WorkCommandResult result)
    {
        if (string.IsNullOrEmpty(result.Stderr)) return result.Stdout;
        if (string.IsNullOrEmpty(result.Stdout)) return result.Stderr;
        return result.Stdout + "\n" + result.Stderr;
    }

    private static string RawTail(string text)
    {
        string trimmed = text.Trim();
        if (trimmed.Length <= MaxRawExcerpt) return trimmed;
        return $"[first {trimmed.Length - MaxRawExcerpt:N0} chars omitted]\n"
               + trimmed[^MaxRawExcerpt..] + "\n[raw output truncated]";
    }

    private static string Clip(string value, int max) =>
        value.Length <= max ? value : value[..max] + "\n  ... [truncated]";

    private static int ParseInt(string value) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int result) ? result : 0;

    private static string Plural(int count, string noun) =>
        $"{count} {noun}{(count == 1 ? "" : "s")}";

    internal sealed record TestSummary(
        string Result,
        int Failed,
        int Passed,
        int Skipped,
        int Total,
        string Duration,
        string Assembly);
}
