using System.Globalization;
using System.Text;
using System.Text.Json;
using SharpMind.Studio.Core.Storage;

namespace SharpMind.Studio.Core.Evaluation;

/// <summary>Saves, lists and renders eval results beneath the workspace's Evals/Results folder.</summary>
public static class EvalResultStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    public static string Save(EvalSuiteResult result, string? folder = null, string? jsonPath = null, string? markdownPath = null)
    {
        ArgumentNullException.ThrowIfNull(result);
        folder ??= StudioPaths.EvalResults;
        Directory.CreateDirectory(folder);

        string baseName = $"{result.CompletedUtc.ToLocalTime():yyyyMMdd-HHmmss}-" +
                          $"{Sanitize(result.SuiteId)}-{Sanitize(result.ModelName)}-" +
                          $"{result.Id[..Math.Min(8, result.Id.Length)]}";
        jsonPath ??= Path.Combine(folder, baseName + ".json");
        markdownPath ??= Path.ChangeExtension(jsonPath, ".md");

        result.ReportPath = Path.GetFullPath(jsonPath);
        result.MarkdownPath = Path.GetFullPath(markdownPath);

        Directory.CreateDirectory(Path.GetDirectoryName(result.ReportPath)!);
        Directory.CreateDirectory(Path.GetDirectoryName(result.MarkdownPath)!);

        File.WriteAllText(result.ReportPath, JsonSerializer.Serialize(result, JsonOptions));
        File.WriteAllText(result.MarkdownPath, EvalReportWriter.ToMarkdown(result), new UTF8Encoding(false));
        return result.ReportPath;
    }

    public static IReadOnlyList<EvalSuiteResult> List(string? folder = null)
    {
        folder ??= StudioPaths.EvalResults;
        if (!Directory.Exists(folder)) return [];

        var results = new List<EvalSuiteResult>();
        try
        {
            foreach (string path in Directory.EnumerateFiles(folder, "*.json", SearchOption.TopDirectoryOnly))
            {
                try
                {
                    EvalSuiteResult? result = JsonSerializer.Deserialize<EvalSuiteResult>(
                        File.ReadAllText(path), JsonOptions);
                    if (result is null) continue;
                    result.ReportPath ??= Path.GetFullPath(path);
                    result.MarkdownPath ??= Path.ChangeExtension(Path.GetFullPath(path), ".md");
                    results.Add(result);
                }
                catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
                {
                    // One corrupt report must not hide the rest of the history.
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        return [.. results
            .OrderByDescending(result => result.CompletedUtc)
            .Take(100)];
    }

    private static string Sanitize(string value)
    {
        foreach (char invalid in Path.GetInvalidFileNameChars())
            value = value.Replace(invalid, '_');
        value = value.Trim();
        return string.IsNullOrWhiteSpace(value) ? "eval" : value;
    }
}

/// <summary>Renders an eval result as a compact Markdown report.</summary>
public static class EvalReportWriter
{
    public static string ToMarkdown(EvalSuiteResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var sb = new StringBuilder();
        sb.AppendLine($"# Eval: {result.SuiteName}");
        sb.AppendLine();
        sb.AppendLine($"- Suite: `{result.SuiteId}` (`{result.SuiteSha256[..Math.Min(12, result.SuiteSha256.Length)]}`)");
        sb.AppendLine($"- Model: `{result.ModelName}`");
        sb.AppendLine($"- Format: {result.ModelFormat}");
        if (!string.IsNullOrWhiteSpace(result.ModelFingerprint))
            sb.AppendLine($"- Model fingerprint: `{result.ModelFingerprint}`");
        sb.AppendLine($"- Started: {result.StartedUtc:yyyy-MM-dd HH:mm:ss} UTC");
        sb.AppendLine($"- Duration: {result.DurationSeconds:0.0} s");
        sb.AppendLine();

        sb.AppendLine("## Summary");
        sb.AppendLine();
        if (result.Accuracy is { } accuracy)
        {
            string ci = result.AccuracyLow is { } low && result.AccuracyHigh is { } high
                ? $" (95% CI {low:P1} - {high:P1})"
                : "";
            sb.AppendLine($"- Accuracy: **{accuracy:P1}**{ci} on {result.ClassifiedSamples:N0} item(s)");
        }
        if (result.BitsPerByte is { } bpb)
        {
            sb.AppendLine($"- Bits per byte: **{bpb:0.0000}**");
            if (result.Loss is { } loss) sb.AppendLine($"- Loss: **{loss:0.0000}**");
            if (result.Tokens is { } tokens) sb.AppendLine($"- Perplexity tokens: {tokens:N0}");
        }
        if (result.Accuracy is null && result.BitsPerByte is null)
            sb.AppendLine("- No scorable items.");
        sb.AppendLine();

        sb.AppendLine("## Tasks");
        sb.AppendLine();
        sb.AppendLine("| Task | Type | Samples | Result | Duration |");
        sb.AppendLine("|---|---|---:|---|---:|");
        foreach (EvalTaskResult task in result.Tasks)
        {
            string value = task.Accuracy is { } acc
                ? $"{acc:P1} ({task.Correct}/{task.Samples})"
                : task.BitsPerByte is { } taskBpb
                    ? $"{taskBpb:0.0000} bits/byte, loss {task.Loss:0.0000}"
                    : "-";
            sb.AppendLine($"| {Escape(task.Name)} | {task.Type} | {task.Samples} | {value} | {task.DurationSeconds:0.0}s |");
        }
        sb.AppendLine();

        if (result.Categories.Count > 0)
        {
            sb.AppendLine("## Categories");
            sb.AppendLine();
            sb.AppendLine("| Category | Classified | Accuracy | Perplexity bits/byte |");
            sb.AppendLine("|---|---:|---:|---:|");
            foreach (EvalCategoryResult category in result.Categories)
            {
                string acc = category.Accuracy is { } a
                    ? $"{a:P1} ({category.ClassifiedCorrect}/{category.ClassifiedSamples})"
                    : "-";
                string catBpb = category.BitsPerByte is { } b ? $"{b:0.0000}" : "-";
                sb.AppendLine($"| {Escape(category.Category)} | {category.ClassifiedSamples} | {acc} | {catBpb} |");
            }
            sb.AppendLine();
        }

        foreach (EvalTaskResult task in result.Tasks)
        {
            sb.AppendLine($"## Task: {task.Name}");
            sb.AppendLine();
            sb.AppendLine($"Type: {task.Type}. Samples: {task.Samples}. Duration: {task.DurationSeconds:0.0}s.");
            if (task.TruncatedDocuments is > 0)
                sb.AppendLine($"Truncated documents: {task.TruncatedDocuments}.");
            foreach (EvalItemResult item in task.Items)
            {
                string status = item.Passed switch
                {
                    true => "PASS",
                    false => "FAIL",
                    null => "DOC",
                };
                sb.Append($"- **{status}** `{item.Id}`");
                if (item.Passed is false && item.Note is { Length: > 0 })
                    sb.Append($" - {Escape(item.Note)}");
                if (item.BitsPerByte is { } itemBpb)
                    sb.Append($" - loss {item.Loss:0.0000}, bpb {itemBpb:0.0000}, {item.Tokens} tok");
                if (item.CompletionTokens is { } completionTokens)
                    sb.Append($" - {completionTokens} generated tok");
                sb.AppendLine();
                if (item.Passed is false && !string.IsNullOrWhiteSpace(item.Generated))
                    sb.AppendLine($"  - generated: `{Escape(Truncate(item.Generated!, 240))}`");
            }
            sb.AppendLine();
        }

        return sb.ToString();
    }

    private static string Escape(string text) => text.Replace("|", "\\|").Replace("\r", " ").Replace("\n", " ");
    private static string Truncate(string text, int max) => text.Length <= max ? text : text[..max] + "...";
}
