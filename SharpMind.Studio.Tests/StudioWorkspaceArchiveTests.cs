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
public sealed class StudioWorkspaceArchiveTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly StudioWorkspaceService _workspace;
    private readonly IOptions<StudioOptions> _options;
    private readonly IHostEnvironment _environment;

    public StudioWorkspaceArchiveTests()
    {
        StudioPaths.UseRoot(_temp.Path);
        _options = Options.Create(new StudioOptions
        {
            ProjectRoot = _temp.Combine("Project"),
            ModelsFolder = _temp.Combine("Models"),
            CorpusFolder = _temp.Combine("Corpus"),
            TrainingFolder = _temp.Combine("Training"),
            PluginsFolder = _temp.Combine("Plugins"),
        });
        _environment = new TestHostEnvironment { ContentRootPath = _temp.Path };
        _workspace = new StudioWorkspaceService(_options, _environment);
    }

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void Two_workspaces_keep_independent_current_projects()
    {
        StudioProject isolated = _workspace.CreateProject("Isolated");
        var other = new StudioWorkspaceService(_options, _environment);
        string otherStart = other.Project.Root;

        _workspace.SwitchProject(isolated.Root);

        Assert.Equal(isolated.Root, _workspace.Project.Root);
        Assert.Equal(otherStart, other.Project.Root);
        Assert.NotEqual(_workspace.Project.Root, other.Project.Root);
    }

    [Fact]
    public void ArchiveRestoreAndDelete_KeepTheProjectFilesRecoverable()
    {
        StudioProject project = _workspace.CreateProject("Dotnet Test");
        Assert.Contains(_workspace.Projects, item => item.Path == project.Root);
        Assert.True(File.Exists(project.ProjectFile));

        _workspace.ArchiveProject(project.Root);

        Assert.DoesNotContain(_workspace.Projects, item => item.Path == project.Root);
        StudioProjectInfo archived = Assert.Single(
            _workspace.ArchivedProjects.Where(item => item.Name == "Dotnet Test"));
        Assert.True(Directory.Exists(archived.Path));
        Assert.NotNull(_workspace.FindArchivedProject("dotnet test"));

        StudioProject restored = _workspace.RestoreArchivedProject(archived.Path);

        Assert.Contains(_workspace.Projects, item => item.Path == restored.Root);
        Assert.Empty(_workspace.ArchivedProjects);
        Assert.True(File.Exists(restored.ProjectFile));

        _workspace.ArchiveProject(restored.Root);
        StudioProjectInfo second = Assert.Single(_workspace.ArchivedProjects);
        _workspace.DeleteArchivedProject(second.Path);

        Assert.Empty(_workspace.ArchivedProjects);
        Assert.False(Directory.Exists(second.Path));
    }

    [Fact]
    public void DeleteProject_RemovesTheWholeRoot()
    {
        StudioProject project = _workspace.CreateProject("Disposable");
        File.WriteAllText(Path.Combine(project.Root, "keep.txt"), "x");

        _workspace.DeleteProject(project.Root);

        Assert.False(Directory.Exists(project.Root));
        Assert.DoesNotContain(_workspace.Projects, item => item.Name == "Disposable");
    }

    [Fact]
    public void MoveSession_MovesOneWorkSessionWithoutChangingItsMode()
    {
        StudioProject source = _workspace.CreateProject("Source");
        StudioProject target = _workspace.CreateProject("Target");
        var sourceStore = new ChatSessionStore(source.ChatsDirectory);
        ChatSessionDocument document = sourceStore.Create(
            "model.smm", null, null, null, null, mode: "work");

        _workspace.MoveSession(source.Root, target.Root, document.Id);

        Assert.False(Directory.Exists(Path.Combine(source.ChatsDirectory, document.Id)));
        var targetStore = new ChatSessionStore(target.ChatsDirectory);
        ChatSessionDocument moved = targetStore.Open(document.Id);
        Assert.Equal("work", moved.Mode);
    }

    [Fact]
    public void MoveSession_PromotesAChatSessionToWork()
    {
        StudioProject source = _workspace.Project;
        StudioProject target = _workspace.CreateProject("Promotion target");
        var sourceStore = new ChatSessionStore(source.ChatsDirectory);
        ChatSessionDocument document = sourceStore.Create(
            "model.smm", null, null, null, null, mode: "chat");

        _workspace.MoveSession(source.Root, target.Root, document.Id);

        var targetStore = new ChatSessionStore(target.ChatsDirectory);
        ChatSessionDocument moved = targetStore.Open(document.Id);
        Assert.Equal("work", moved.Mode);
    }

    private sealed class TestHostEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Development";
        public string ApplicationName { get; set; } = "tests";
        public string ContentRootPath { get; set; } = "";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
