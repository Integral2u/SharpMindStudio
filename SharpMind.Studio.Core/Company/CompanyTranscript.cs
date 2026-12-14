using System.Collections.Concurrent;
using System.Text.Json;
using SharpMind.Studio.Core.Serialization;

namespace SharpMind.Studio.Core.Company;

/// <summary>The kinds of event kept in a company role's chat transcript.</summary>
public static class CompanyTranscriptKinds
{
    public const string Attempt = "attempt";
    public const string User = "user";
    public const string Assistant = "assistant";
    public const string Reasoning = "reasoning";
    public const string ToolCall = "tool_call";
    public const string ToolResult = "tool_result";
    public const string Error = "error";
}

/// <summary>
/// One visible step from a company role. The system prompt is never stored;
/// only the task, model text, reasoning, tool names and tool results.
/// </summary>
public sealed record CompanyTranscriptEntry
{
    public string Kind { get; init; } = CompanyTranscriptKinds.Assistant;
    public string? RoleId { get; init; }
    public string? RoleTitle { get; init; }
    public string? Name { get; init; }
    public string? Body { get; init; }
    public string? Reasoning { get; init; }
    public int Turn { get; init; }
    public bool Partial { get; init; }
    public int Attempt { get; init; }
    public DateTimeOffset CreatedUtc { get; init; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// Append-only JSONL transcript per run and unit, plus one small live snapshot
/// that is overwritten while a model is still streaming. Keeping this out of the
/// run document avoids turning every token into a run save.
/// </summary>
public static class CompanyTranscriptStore
{
    private const int MaxBody = 24_000;
    private static readonly ConcurrentDictionary<string, object> Gates =
        new(StringComparer.OrdinalIgnoreCase);

    public static string Folder(string root, string runId, string unitId) =>
        Path.Combine(root, "Artifacts", Safe(runId), Safe(unitId));

    public static string TranscriptPath(string root, string runId, string unitId) =>
        Path.Combine(Folder(root, runId, unitId), "transcript.jsonl");

    public static string LivePath(string root, string runId, string unitId) =>
        Path.Combine(Folder(root, runId, unitId), "transcript-live.json");

    public static void Append(
        string root,
        string runId,
        string unitId,
        CompanyTranscriptEntry entry)
    {
        string path = TranscriptPath(root, runId, unitId);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string line = JsonSerializer.Serialize(Trim(entry), StudioJson.Event);
        lock (Gate(path)) File.AppendAllText(path, line + Environment.NewLine);
    }

    public static IReadOnlyList<CompanyTranscriptEntry> Load(
        string root,
        string runId,
        string unitId,
        int max = 400)
    {
        string path = TranscriptPath(root, runId, unitId);
        if (!File.Exists(path)) return [];

        var entries = new List<CompanyTranscriptEntry>();
        try
        {
            using var stream = new FileStream(
                path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(stream);
            while (reader.ReadLine() is { } line)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                try
                {
                    if (JsonSerializer.Deserialize<CompanyTranscriptEntry>(
                        line, StudioJson.Event) is { } entry)
                        entries.Add(entry);
                }
                catch (JsonException)
                {
                    // A partial final line is expected while a write is in flight.
                }
            }
        }
        catch (IOException)
        {
            return entries;
        }

        return entries.Count <= max ? entries : [.. entries.Skip(entries.Count - max)];
    }

    public static void WriteLive(
        string root,
        string runId,
        string unitId,
        CompanyTranscriptEntry entry)
    {
        JsonFile.Write(
            LivePath(root, runId, unitId),
            Trim(entry with { Partial = true }));
    }

    public static CompanyTranscriptEntry? LoadLive(
        string root,
        string runId,
        string unitId)
    {
        string path = LivePath(root, runId, unitId);
        if (!File.Exists(path)) return null;
        try
        {
            return JsonFile.Read<CompanyTranscriptEntry>(path);
        }
        catch (Exception ex) when (ex is IOException or JsonException
            or InvalidDataException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static void ClearLive(string root, string runId, string unitId)
    {
        try
        {
            string path = LivePath(root, runId, unitId);
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The next write will replace it anyway.
        }
    }

    private static object Gate(string path) =>
        Gates.GetOrAdd(Path.GetFullPath(path), _ => new object());

    private static CompanyTranscriptEntry Trim(CompanyTranscriptEntry entry) => entry with
    {
        Body = TrimText(entry.Body),
        Reasoning = TrimText(entry.Reasoning),
    };

    private static string? TrimText(string? text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        return text.Length <= MaxBody
            ? text
            : text[..MaxBody].TrimEnd() + "\n… (truncated)";
    }

    private static string Safe(string value)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        return string.Concat(value.Select(ch => invalid.Contains(ch) ? '-' : ch));
    }
}
