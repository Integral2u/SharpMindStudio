using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using SharpMind.Studio.Core.Chat;
using SharpMind.Studio.Core.Projects;
using SharpMind.Studio.Core.Storage;
using SharpMind.Studio.Services;
using Xunit;

namespace SharpMind.Studio.Tests;

[Collection("studio-paths")]
public sealed class WorkChatEntitlementTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly StudioWorkspaceService _workspace;

    public WorkChatEntitlementTests()
    {
        StudioPaths.UseRoot(_temp.Path);
        var options = Options.Create(new StudioOptions
        {
            ProjectRoot = _temp.Combine("Project"),
            ModelsFolder = _temp.Combine("Models"),
            CorpusFolder = _temp.Combine("Corpus"),
            TrainingFolder = _temp.Combine("Training"),
            PluginsFolder = _temp.Combine("Plugins"),
        });
        _workspace = new StudioWorkspaceService(
            options,
            new TestHostEnvironment { ContentRootPath = _temp.Path });
    }

    public void Dispose() => _temp.Dispose();

    [Theory]
    [InlineData(false, "free", null, 3)]
    [InlineData(true, "free", null, 3)]
    [InlineData(true, "paid", null, 5)]
    [InlineData(true, "remote", null, 5)]
    [InlineData(true, "starter", null, 10)]
    [InlineData(true, "standard", null, 25)]
    [InlineData(true, "pro", null, 50)]
    [InlineData(true, "internal", null, -1)]
    [InlineData(true, "starter", 12, 12)]
    public void Resolve_UsesPlanLimitThenTierFallback(
        bool signedIn,
        string tier,
        int? maxWork,
        int expected)
    {
        WorkChatEntitlement entitlement = WorkChatEntitlement.Resolve(tier, signedIn, maxWork, used: 2);

        Assert.Equal(expected, entitlement.Limit);
        Assert.Equal(2, entitlement.Used);
    }

    [Fact]
    public void CountWorkChats_CountsDefaultWorkSessionsActiveProjectsAndArchives()
    {
        // Default project: one Chat session (not counted) and one Work session (counted).
        var defaultStore = new ChatSessionStore(_workspace.Project.ChatsDirectory);
        defaultStore.Create("model.smm", null, null, null, null, mode: "chat");
        defaultStore.Create("model.smm", null, null, null, null, mode: "work");

        // Work project with two saved sessions.
        StudioProject work = _workspace.CreateProject("Work project");
        var workStore = new ChatSessionStore(work.ChatsDirectory);
        workStore.Create("model.smm", null, null, null, null, mode: "work");
        workStore.Create("model.smm", null, null, null, null, mode: "work");

        // Archived Work project still counts so archiving does not free a Work chat slot.
        StudioProject archived = _workspace.CreateProject("Archived project");
        new ChatSessionStore(archived.ChatsDirectory)
            .Create("model.smm", null, null, null, null, mode: "work");
        _workspace.ArchiveProject(archived.Root);

        Assert.Equal(4, WorkChatEntitlementService.CountWorkChats(_workspace));
    }

    [Fact]
    public void Work_chat_limit_blocks_only_when_used_reaches_limit()
    {
        WorkChatEntitlement full = WorkChatEntitlement.Resolve("remote", signedIn: true, maxWork: 5, used: 5);
        WorkChatEntitlement room = WorkChatEntitlement.Resolve("remote", signedIn: true, maxWork: 5, used: 4);
        WorkChatEntitlement unlimited = WorkChatEntitlement.Resolve("internal", signedIn: true, maxWork: -1, used: 99);

        Assert.False(full.CanCreate);
        Assert.Contains("5 Work chats", full.LimitMessage, StringComparison.Ordinal);
        Assert.True(room.CanCreate);
        Assert.True(unlimited.CanCreate);
    }

    private sealed class TestHostEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Development";
        public string ApplicationName { get; set; } = "tests";
        public string ContentRootPath { get; set; } = "";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
