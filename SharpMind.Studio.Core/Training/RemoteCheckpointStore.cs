using SharpMind.Studio.Core.Compute;
using SharpMind.Training;

namespace SharpMind.Studio.Core.Training;

/// <summary>
/// Local mirror bookkeeping for checkpoints retained from a Compute-host training run.
/// </summary>
public static class RemoteCheckpointStore
{
    /// <summary>A checkpoint folder name is a single <c>step-*</c> segment.</summary>
    public static bool IsSafeCheckpointName(string? name) =>
        !string.IsNullOrWhiteSpace(name)
        && name.StartsWith("step-", StringComparison.Ordinal)
        && name.IndexOfAny(['/', '\\']) < 0
        && name is not "." and not ".."
        && string.Equals(Path.GetFileName(name), name, StringComparison.Ordinal);

    /// <summary>Resolves a relative checkpoint file path inside <paramref name="root"/> without escapes.</summary>
    public static bool TryGetSafeRelativePath(string? root, string? relative, out string fullPath)
    {
        fullPath = "";
        if (string.IsNullOrWhiteSpace(root) || string.IsNullOrWhiteSpace(relative))
            return false;

        string cleaned = relative.Replace('\\', '/').TrimStart('/');
        if (cleaned.Length == 0
            || cleaned.Split('/').Any(part => part is "" or "." or ".."))
            return false;

        string normalizedRoot = Path.GetFullPath(root);
        if (!normalizedRoot.EndsWith(Path.DirectorySeparatorChar))
            normalizedRoot += Path.DirectorySeparatorChar;

        string candidate = Path.GetFullPath(
            Path.Combine(normalizedRoot, cleaned.Replace('/', Path.DirectorySeparatorChar)));
        if (!candidate.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase))
            return false;

        fullPath = candidate;
        return true;
    }

    /// <summary>
    /// True when the local folder already has every listed file with the same size
    /// and a meta.json written last by the checkpoint save.
    /// </summary>
    public static bool LocalCheckpointMatches(
        string target,
        IReadOnlyList<ComputeCheckpointFile> files)
    {
        if (!Directory.Exists(target) || !File.Exists(Path.Combine(target, "meta.json")))
            return false;

        bool hasMeta = false;
        foreach (ComputeCheckpointFile file in files)
        {
            if (!TryGetSafeRelativePath(target, file.Name, out string path) || !File.Exists(path))
                return false;
            if (new FileInfo(path).Length != file.Bytes)
                return false;
            if (string.Equals(file.Name, "meta.json", StringComparison.OrdinalIgnoreCase))
                hasMeta = true;
        }

        return hasMeta;
    }

    /// <summary>Deletes local step-* checkpoint folders no longer retained by the host.</summary>
    public static void PruneLocalCheckpoints(string checkpointDir, IReadOnlySet<string> keepNames)
    {
        if (!Directory.Exists(checkpointDir))
            return;

        foreach (string dir in Directory.EnumerateDirectories(checkpointDir, "step-*"))
        {
            string name = Path.GetFileName(dir);
            if (keepNames.Contains(name))
                continue;
            try
            {
                Directory.Delete(dir, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>
    /// The local checkpoint to upload when a remote run resumes without an explicit
    /// ResumeFrom path, or null when the job is starting fresh.
    /// </summary>
    public static string? FindLocalAutoResume(TrainingJobSettings job) =>
        !job.StartFresh && string.IsNullOrWhiteSpace(job.ResumeFrom)
            ? Checkpoint.FindLatest(job.CheckpointDir)
            : null;
}
