using System.Text.Json.Nodes;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using SharpMind.Inference.Agent;
using SharpMind.Studio.Core.Storage;
using SharpMind.Studio.Core.Vault;
using SharpMind.Studio.Core.Work;
using SharpMind.Studio.Services;
using Xunit;

namespace SharpMind.Studio.Tests;

[Collection("studio-paths")]
public sealed class WorkCapabilitiesTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly StudioAgentService _agents;
    private readonly StudioWorkService _work;

    public WorkCapabilitiesTests()
    {
        StudioPaths.UseRoot(_temp.Path);
        string project = _temp.Combine("Project");
        Directory.CreateDirectory(project);
        var options = Options.Create(new StudioOptions
        {
            ProjectRoot = project,
            ModelsFolder = _temp.Combine("Models"),
            CorpusFolder = _temp.Combine("Corpus"),
            TrainingFolder = _temp.Combine("Training"),
            PluginsFolder = _temp.Combine("Plugins"),
        });
        var environment = new TestHostEnvironment { ContentRootPath = _temp.Path };
        var workspace = new StudioWorkspaceService(options, environment);
        var tools = new WorkToolService(
            options, new SharpMind.Studio.Core.Mcp.McpServerHost());
        _agents = new StudioAgentService(workspace);
        _work = new StudioWorkService(
            workspace,
            new SystemWorkSkillsService(),
            tools,
            new StudioDeviceAccess(),
            _agents,
            new InferenceSettingsService(),
            new SharpMind.Studio.Core.Mcp.McpServerHost(),
            NullSecretResolver.Instance);
    }

    public void Dispose()
    {
        _work.Dispose();
        _agents.Dispose();
        _temp.Dispose();
    }

    [Fact]
    public async Task ListToolsTool_UsesTheSnapshotProvider()
    {
        var tool = new WorkCapabilityTools(() => "snapshot text");
        Assert.Equal("snapshot text", await tool.ListTools());
    }

    [Fact]
    public void DescribeCapabilities_ReportsBucketsSourcesCommandsAndPaths()
    {
        var profile = new ToolPermissionProfile
        {
            Session = new ToolPermissionSet
            {
                Tools =
                {
                    ["ReadFile"] = WorkToolPermission.Always,
                    ["ListTools"] = WorkToolPermission.Ask,
                    ["DeleteFile"] = WorkToolPermission.Never,
                    ["RunProcess"] = WorkToolPermission.Off,
                    ["CreateFile"] = WorkToolPermission.Off,
                },
            },
        };
        var access = new EffectiveCommandAccess(
            CommandAccessMode.Restricted,
            [
                new AllowedCommand { Name = "dotnet", Executable = "dotnet" },
                new AllowedCommand { Name = "rg", Executable = "rg" },
            ],
            new HashSet<string>(StringComparer.OrdinalIgnoreCase));
        string root = _temp.Combine("Project");

        string text = _work.DescribeCapabilities(
            profile,
            access,
            ["ReadFile", "ListTools", "DeleteFile", "RunProcess"],
            "Work",
            root,
            includePaths: true);

        Assert.Contains("SharpMind capabilities snapshot (live,", text);
        Assert.Contains("Mode: Work", text);
        Assert.Contains($"Project: {root}", text);
        Assert.Contains($"Working directory: {root}", text);
        Assert.Contains("Always (1):", text);
        Assert.Contains("- ReadFile [", text);
        Assert.Contains("source: Session", text);
        Assert.Contains("Ask (1):", text);
        Assert.Contains("- ListTools [", text);
        Assert.Contains("Never (1):", text);
        Assert.Contains("- DeleteFile [", text);
        Assert.Contains("Registered this turn but now Off/refused (1):", text);
        Assert.Contains("- RunProcess [", text);
        Assert.Contains("Hidden/off tools not registered for this agent:", text);
        Assert.Contains("Mode: Restricted", text);
        Assert.Contains("Allowed commands: dotnet, rg", text);
        Assert.Contains("RunShell available: no", text);
        Assert.Contains("RunProcess available: no", text);
    }

    [Fact]
    public void DescribeCapabilities_HidesPathsForGuests()
    {
        var profile = new ToolPermissionProfile();
        var access = new EffectiveCommandAccess(
            CommandAccessMode.Unrestricted,
            [],
            new HashSet<string>(StringComparer.OrdinalIgnoreCase));

        string text = _work.DescribeCapabilities(
            profile, access, ["ReadFile"], "Work", _temp.Combine("Project"),
            includePaths: false);

        Assert.Contains("local paths hidden for this guest", text);
        Assert.DoesNotContain(_temp.Path, text);
        Assert.Contains("Allowed commands: unrestricted", text);
    }

    [Fact]
    public async Task CreatedAgent_RegistersListToolsAndReturnsLiveCapabilities()
    {
        IAgentBuilder? agent = _work.CreateAgent(
            "work",
            temperature: null,
            profile: new ToolPermissionProfile
            {
                Session = new ToolPermissionSet
                {
                    Tools = { ["ReadFile"] = WorkToolPermission.Always },
                },
            });
        Assert.NotNull(agent);
        Assert.Contains("ListTools", agent.RegisteredToolNames);

        var builder = Assert.IsType<AgentBuilder>(agent);
        JsonObject result = await builder.CallToolAsync(new JsonObject
        {
            ["tool"] = "ListTools",
            ["arguments"] = new JsonObject(),
        });

        string json = result.ToJsonString();
        Assert.Contains("SharpMind capabilities snapshot", json);
        Assert.Contains("ReadFile", json);
        Assert.Contains("Command access", json);
    }

    private sealed class TestHostEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Development";
        public string ApplicationName { get; set; } = "tests";
        public string ContentRootPath { get; set; } = "";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
