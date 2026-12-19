namespace SharpMind.Studio.ComputeHost;

/// <summary>Reads retained training checkpoints from one job's checkpoint folder.</summary>
internal static class TrainingCheckpoints
{
    public sealed record CheckpointFile(string Name, long Bytes);

    public sealed record CheckpointInfo(string Name, long Step, IReadOnlyList<CheckpointFile> Files);

    /// <summary>Lists complete step-* checkpoints in ascending step order.</summary>
    public static IReadOnlyList<CheckpointInfo> List(string? checkpointDir)
    {
        if (string.IsNullOrWhiteSpace(checkpointDir) || !Directory.Exists(checkpointDir))
            return [];

        var checkpoints = new List<CheckpointInfo>();
        foreach (string directory in Directory.EnumerateDirectories(checkpointDir, "step-*"))
        {
            string name = Path.GetFileName(directory);
            if (!IsSafeCheckpointName(name))
                continue;

            // meta.json is published last by Checkpoint.Save, so its presence marks a
            // complete checkpoint while a new one is still being written.
            if (!File.Exists(Path.Combine(directory, "meta.json")))
                continue;

            var files = new List<CheckpointFile>();
            foreach (string file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
            {
                string relative = Path.GetRelativePath(directory, file).Replace('\\', '/');
                files.Add(new CheckpointFile(relative, new FileInfo(file).Length));
            }

            if (files.Count == 0)
                continue;

            checkpoints.Add(new CheckpointInfo(name, ParseStep(name), files));
        }

        return [.. checkpoints.OrderBy(checkpoint => checkpoint.Step)
                              .ThenBy(checkpoint => checkpoint.Name, StringComparer.Ordinal)];
    }

    public static bool IsSafeCheckpointName(string? name) =>
        !string.IsNullOrWhiteSpace(name)
        && name.StartsWith("step-", StringComparison.Ordinal)
        && name.IndexOfAny(['/', '\\']) < 0
        && name is not "." and not ".."
        && string.Equals(Path.GetFileName(name), name, StringComparison.Ordinal);

    public static bool TryResolveFile(
        string? checkpointDir,
        string checkpoint,
        string file,
        out string fullPath)
    {
        fullPath = "";
        if (string.IsNullOrWhiteSpace(checkpointDir) || !IsSafeCheckpointName(checkpoint)
            || string.IsNullOrWhiteSpace(file))
            return false;

        string directory = Path.Combine(checkpointDir, checkpoint);
        return Directory.Exists(directory)
            && HostFiles.TryResolve(directory, file, out fullPath);
    }

    private static long ParseStep(string name)
    {
        if (!name.StartsWith("step-", StringComparison.Ordinal))
            return 0;
        int end = name.IndexOf('-', 5);
        string number = end < 0 ? name[5..] : name[5..end];
        return long.TryParse(number, out long step) ? step : 0;
    }
}
