using SharpMind.Studio.Core.Company;
using Xunit;

namespace SharpMind.Studio.Tests;

public sealed class CompanyTranscriptTests
{
    [Fact]
    public void AppendAndLoad_KeepsEntriesInOrder()
    {
        using var temp = new TempDirectory();

        CompanyTranscriptStore.Append(temp.Path, "run-1", "unit-1", new CompanyTranscriptEntry
        {
            Kind = CompanyTranscriptKinds.User,
            RoleId = "role-1",
            RoleTitle = "Designer",
            Body = "Design the race.",
        });
        CompanyTranscriptStore.Append(temp.Path, "run-1", "unit-1", new CompanyTranscriptEntry
        {
            Kind = CompanyTranscriptKinds.ToolCall,
            RoleId = "role-1",
            RoleTitle = "Designer",
            Name = "ReadFile",
            Body = "{\"path\":\"brief.md\"}",
        });
        CompanyTranscriptStore.Append(temp.Path, "run-1", "unit-1", new CompanyTranscriptEntry
        {
            Kind = CompanyTranscriptKinds.Assistant,
            RoleId = "role-1",
            RoleTitle = "Designer",
            Body = "Done.",
        });

        IReadOnlyList<CompanyTranscriptEntry> entries =
            CompanyTranscriptStore.Load(temp.Path, "run-1", "unit-1");

        Assert.Equal(3, entries.Count);
        Assert.Equal(CompanyTranscriptKinds.User, entries[0].Kind);
        Assert.Equal("ReadFile", entries[1].Name);
        Assert.Equal("Done.", entries[2].Body);
    }

    [Fact]
    public void Load_CanReturnOnlyTheNewestEntries()
    {
        using var temp = new TempDirectory();
        for (int i = 0; i < 20; i++)
        {
            CompanyTranscriptStore.Append(temp.Path, "run-2", "unit-2", new CompanyTranscriptEntry
            {
                Kind = CompanyTranscriptKinds.Assistant,
                Body = $"step {i}",
            });
        }

        IReadOnlyList<CompanyTranscriptEntry> entries =
            CompanyTranscriptStore.Load(temp.Path, "run-2", "unit-2", max: 5);

        Assert.Equal(5, entries.Count);
        Assert.Equal("step 15", entries[0].Body);
        Assert.Equal("step 19", entries[^1].Body);
    }

    [Fact]
    public void LiveSnapshot_IsPartialAndCanBeCleared()
    {
        using var temp = new TempDirectory();

        CompanyTranscriptStore.WriteLive(temp.Path, "run-3", "unit-3", new CompanyTranscriptEntry
        {
            Kind = CompanyTranscriptKinds.Assistant,
            RoleTitle = "Systems Designer",
            Body = "Writing the rules...",
            Reasoning = "Check the wake meter.",
        });

        CompanyTranscriptEntry? live =
            CompanyTranscriptStore.LoadLive(temp.Path, "run-3", "unit-3");

        Assert.NotNull(live);
        Assert.True(live.Partial);
        Assert.Equal("Writing the rules...", live.Body);
        Assert.Equal("Check the wake meter.", live.Reasoning);

        CompanyTranscriptStore.ClearLive(temp.Path, "run-3", "unit-3");
        Assert.Null(CompanyTranscriptStore.LoadLive(temp.Path, "run-3", "unit-3"));
    }

    [Fact]
    public void VeryLargeBodies_AreTruncated()
    {
        using var temp = new TempDirectory();
        string huge = new('x', 40_000);

        CompanyTranscriptStore.Append(temp.Path, "run-4", "unit-4", new CompanyTranscriptEntry
        {
            Kind = CompanyTranscriptKinds.ToolResult,
            Body = huge,
        });

        CompanyTranscriptEntry entry =
            Assert.Single(CompanyTranscriptStore.Load(temp.Path, "run-4", "unit-4"));
        Assert.Contains("truncated", entry.Body);
        Assert.True(entry.Body!.Length < huge.Length);
    }
}
