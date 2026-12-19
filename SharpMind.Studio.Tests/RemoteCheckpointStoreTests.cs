using SharpMind.Studio.Core.Compute;
using SharpMind.Studio.Core.Training;

namespace SharpMind.Studio.Tests;

public sealed class RemoteCheckpointStoreTests
{
    [Theory]
    [InlineData("step-0000010", true)]
    [InlineData("step-0000010-final", true)]
    [InlineData("best", false)]
    [InlineData("step-../secret", false)]
    [InlineData("step-a/b", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Checkpoint_names_are_single_step_segments(string? name, bool safe) =>
        Assert.Equal(safe, RemoteCheckpointStore.IsSafeCheckpointName(name));

    [Fact]
    public void Local_checkpoint_matches_only_when_all_files_and_meta_exist()
    {
        using var temp = new TempDirectory();
        string target = temp.Combine("step-0000010");
        Directory.CreateDirectory(target);
        File.WriteAllBytes(Path.Combine(target, "model.bin"), [1, 2, 3, 4]);
        File.WriteAllText(Path.Combine(target, "meta.json"), "{}");

        ComputeCheckpointFile[] files =
        [
            new("model.bin", 4),
            new("meta.json", 2),
        ];

        Assert.True(RemoteCheckpointStore.LocalCheckpointMatches(target, files));

        files[0] = files[0] with { Bytes = 5 };
        Assert.False(RemoteCheckpointStore.LocalCheckpointMatches(target, files));

        File.Delete(Path.Combine(target, "meta.json"));
        Assert.False(RemoteCheckpointStore.LocalCheckpointMatches(
            target,
            [new ComputeCheckpointFile("model.bin", 4)]));
    }

    [Fact]
    public void Prune_keeps_listed_checkpoints_and_leaves_other_folders()
    {
        using var temp = new TempDirectory();
        string root = temp.Combine("checkpoints");
        Directory.CreateDirectory(Path.Combine(root, "step-0000010"));
        Directory.CreateDirectory(Path.Combine(root, "step-0000020"));
        Directory.CreateDirectory(Path.Combine(root, "step-0000030"));
        Directory.CreateDirectory(Path.Combine(root, "best"));

        RemoteCheckpointStore.PruneLocalCheckpoints(
            root,
            new HashSet<string>(["step-0000010", "step-0000030"], StringComparer.OrdinalIgnoreCase));

        Assert.True(Directory.Exists(Path.Combine(root, "step-0000010")));
        Assert.False(Directory.Exists(Path.Combine(root, "step-0000020")));
        Assert.True(Directory.Exists(Path.Combine(root, "step-0000030")));
        Assert.True(Directory.Exists(Path.Combine(root, "best")));
    }

    [Fact]
    public void Auto_resume_picks_the_latest_local_checkpoint_unless_starting_fresh()
    {
        using var temp = new TempDirectory();
        string export = temp.Combine("model.smm");
        var job = new TrainingJobSettings
        {
            Name = "resume-test",
            ExportPath = export,
            StartFresh = false,
        };
        string checkpoints = job.CheckpointDir;
        Directory.CreateDirectory(Path.Combine(checkpoints, "step-0000010"));
        Directory.CreateDirectory(Path.Combine(checkpoints, "step-0000020"));

        Assert.Equal(
            Path.Combine(checkpoints, "step-0000020"),
            RemoteCheckpointStore.FindLocalAutoResume(job));

        job.StartFresh = true;
        Assert.Null(RemoteCheckpointStore.FindLocalAutoResume(job));

        job.StartFresh = false;
        job.ResumeFrom = Path.Combine(checkpoints, "step-0000010");
        Assert.Null(RemoteCheckpointStore.FindLocalAutoResume(job));
    }
}
