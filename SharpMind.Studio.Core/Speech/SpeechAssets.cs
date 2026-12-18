using SharpMind.Model.Speech;

namespace SharpMind.Studio.Core.Speech;

/// <summary>
/// Resolves speech-sidecar assets the same way the engine does so Studio can
/// show a diagnostic when the optional Silero VAD GGUF is not installed.
/// </summary>
public static class SpeechAssets
{
    public const string VadEnvVariable = "SHARPMIND_VAD";
    public const string MissingVadMessage =
        "Silero VAD GGUF not found (set SHARPMIND_VAD or place silero-vad*.gguf beside the speech model); silence gating falls back to the pre-VAD path.";

    public static string? FindVadPath(string? modelPath, string? projectorPath = null)
    {
        string? env = Environment.GetEnvironmentVariable(VadEnvVariable);
        if (!string.IsNullOrWhiteSpace(env))
        {
            string full = Path.GetFullPath(env.Trim());
            if (File.Exists(full)) return full;
        }

        var folders = new List<string>();
        AddFolder(folders, modelPath);
        AddFolder(folders, projectorPath);
        foreach (string folder in folders.Distinct(StringComparer.OrdinalIgnoreCase).ToArray())
            AddFolder(folders, folder);

        foreach (string folder in folders.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Directory.Exists(folder)) continue;
            string? match = Directory.EnumerateFiles(
                    folder, "silero-vad*.gguf", SearchOption.TopDirectoryOnly)
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault();
            if (match is not null) return Path.GetFullPath(match);
        }

        return null;
    }

    public static string? Diagnostic(string? modelPath, string? projectorPath = null) =>
        FindVadPath(modelPath, projectorPath) is null ? MissingVadMessage : null;

    public static SpeechModelKind? InspectKind(string? modelPath)
    {
        if (string.IsNullOrWhiteSpace(modelPath)) return null;
        try
        {
            return SpeechModel.Inspect(modelPath).Kind;
        }
        catch
        {
            return null;
        }
    }

    public static SpeechCapabilities? Inspect(string? modelPath, string? projectorPath = null)
    {
        if (string.IsNullOrWhiteSpace(modelPath)) return null;
        try
        {
            return SpeechModel.Inspect(modelPath, projectorPath);
        }
        catch
        {
            return null;
        }
    }

    private static void AddFolder(List<string> folders, string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            string full = Path.GetFullPath(path);
            string? directory = File.Exists(full) ? Path.GetDirectoryName(full) : full;
            if (string.IsNullOrWhiteSpace(directory)) return;
            folders.Add(directory);
            string? parent = Path.GetDirectoryName(directory);
            if (!string.IsNullOrWhiteSpace(parent)) folders.Add(parent);
        }
        catch
        {
            // A bad path simply gives no VAD sidecar.
        }
    }
}
