using SharpMind.Studio.Core.Serialization;
using Xunit;

namespace SharpMind.Studio.Tests;

/// <summary>
/// Company runs write status snapshots while an agent turn is also streaming.
/// Two writers used to share one <c>.tmp</c> path, so the losing move failed with
/// access denied. These tests pin the concurrent-write contract.
/// </summary>
public sealed class JsonFileTests
{
    [Fact]
    public async Task ConcurrentWrites_ToTheSamePath_DoNotCollide()
    {
        using var temp = new TempDirectory();
        string path = temp.Combine("run.json");

        Task[] writers = [.. Enumerable.Range(0, 12).Select(worker => Task.Run(() =>
        {
            for (int i = 0; i < 20; i++)
            {
                JsonFile.Write(path, new Snapshot
                {
                    Worker = worker,
                    Counter = i,
                    Text = new string('x', 64),
                });
            }
        }))];

        await Task.WhenAll(writers);

        Snapshot saved = JsonFile.Read<Snapshot>(path);
        Assert.InRange(saved.Worker, 0, 11);
        Assert.InRange(saved.Counter, 0, 19);
        Assert.Empty(Directory.GetFiles(temp.Path, "*.tmp"));
    }

    [Fact]
    public async Task Reads_DuringConcurrentWrites_DoNotThrow()
    {
        using var temp = new TempDirectory();
        string path = temp.Combine("run.json");
        JsonFile.Write(path, new Snapshot { Worker = 0, Counter = 0 });

        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        Task writer = Task.Run(async () =>
        {
            int counter = 0;
            while (!stop.IsCancellationRequested)
            {
                JsonFile.Write(path, new Snapshot { Worker = 1, Counter = counter++ });
                await Task.Yield();
            }
        });

        while (!stop.IsCancellationRequested)
        {
            Snapshot saved = JsonFile.Read<Snapshot>(path);
            Assert.NotNull(saved.Text);
        }

        await writer;
    }

    public sealed class Snapshot
    {
        public int Worker { get; set; }
        public int Counter { get; set; }
        public string? Text { get; set; } = "";
    }
}
