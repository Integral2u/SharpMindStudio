using SharpMind.Studio.Core.Company;

namespace SharpMind.Studio.Services.Company;

/// <summary>Writes and lists company artifacts without leaving the workspace.</summary>
public static class CompanyArtifacts
{
    public static string UnitFolder(CompanyStore store, string unitId)
    {
        string folder = Path.Combine(store.Artifacts, Safe(unitId));
        Directory.CreateDirectory(folder);
        return folder;
    }

    public static string Ensure(
        CompanyStore store,
        string relativePath,
        string content)
    {
        string path = Resolve(store, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (!File.Exists(path) || new FileInfo(path).Length == 0)
            File.WriteAllText(path, content ?? "");
        return path;
    }

    public static IReadOnlyList<string> ListUnit(CompanyStore store, string unitId)
    {
        string folder = UnitFolder(store, unitId);
        return
        [
            .. Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
                .Select(path => Path.GetRelativePath(store.Root, path).Replace('\\', '/'))
                .Order(StringComparer.OrdinalIgnoreCase),
        ];
    }

    /// <summary>
    /// Lists every file under a workspace-relative folder (for example a run's
    /// artifact folder) so files written by agent tools are visible and previewable
    /// even when the agent did not report their path.
    /// </summary>
    public static IReadOnlyList<string> ListFolder(CompanyStore store, string relativeFolder)
    {
        string folder = Resolve(store, relativeFolder);
        if (!Directory.Exists(folder)) return [];
        return
        [
            .. Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
                .Select(path => Path.GetRelativePath(store.Root, path).Replace('\\', '/'))
                .Order(StringComparer.OrdinalIgnoreCase),
        ];
    }

    public static void DeleteRun(CompanyStore store, string runId)
    {
        string folder = Path.Combine(store.Artifacts, Safe(runId));
        if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
    }

    public static string Resolve(CompanyStore store, string relativePath)
    {
        string candidate = Path.GetFullPath(Path.Combine(
            store.Root, relativePath.Replace('/', Path.DirectorySeparatorChar)));
        string root = Path.GetFullPath(store.Root);
        if (!candidate.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException(
                $"Artifact path '{relativePath}' is outside the company workspace.");
        return candidate;
    }

    private static string Safe(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string([.. value.Select(ch => invalid.Contains(ch) ? '-' : ch)]);
    }
}
