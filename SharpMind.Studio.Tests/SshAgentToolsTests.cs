using SharpMind.Studio.Core.Compute;
using SharpMind.Studio.Core.Work;
using Xunit;

namespace SharpMind.Studio.Tests;

public sealed class SshAgentToolsTests
{
    private static readonly SshToolProfile Host =
        new("compute-1", "Akamai Cloud", "root@203.0.113.5:22");

    private static SshCredentials Credentials() =>
        new(new SshTarget("203.0.113.5", 22, "root"), null, null, null);

    [Fact]
    public async Task Profiles_ListsSavedHosts()
    {
        var tools = new SshAgentTools(() => [Host], _ => Credentials(), new FakeSsh());

        string result = await tools.ssh_profiles();

        Assert.Contains("Akamai Cloud", result);
        Assert.Contains("root@203.0.113.5:22", result);
    }

    [Fact]
    public async Task Profiles_ExplainsWhenNothingIsConfigured()
    {
        var tools = new SshAgentTools(() => [], _ => null, new FakeSsh());

        string result = await tools.ssh_profiles();

        Assert.Contains("No Compute host has SSH configured", result);
    }

    [Fact]
    public async Task Run_ReturnsExitCodeAndStreams()
    {
        var ssh = new FakeSsh { Result = new SshRunResult(3, "hello", "bad thing") };
        var tools = new SshAgentTools(() => [Host], _ => Credentials(), ssh);

        string result = await tools.ssh_run("Akamai Cloud", "false");

        Assert.Contains("Exit code 3.", result);
        Assert.Contains("hello", result);
        Assert.Contains("bad thing", result);
        Assert.Equal("false", ssh.LastCommand);
    }

    [Fact]
    public async Task Run_RejectsAnUnknownProfile()
    {
        var tools = new SshAgentTools(() => [Host], _ => Credentials(), new FakeSsh());

        string result = await tools.ssh_run("Missing", "true");

        Assert.Contains("Unknown SSH profile", result);
    }

    [Fact]
    public async Task Run_RequiresACommand()
    {
        var tools = new SshAgentTools(() => [Host], _ => Credentials(), new FakeSsh());

        string result = await tools.ssh_run("Akamai Cloud", " ");

        Assert.Contains("A command is required", result);
    }

    [Fact]
    public async Task Run_ClampsTheTimeout()
    {
        var ssh = new FakeSsh();
        var tools = new SshAgentTools(() => [Host], _ => Credentials(), ssh);

        await tools.ssh_run("Akamai Cloud", "true", timeoutSeconds: 10_000);

        Assert.Equal(TimeSpan.FromSeconds(600), ssh.LastTimeout);
    }

    [Fact]
    public async Task Probe_ReturnsTheSummary()
    {
        var tools = new SshAgentTools(() => [Host], _ => Credentials(), new FakeSsh());

        string result = await tools.ssh_probe("compute-1");

        Assert.Contains("Linux", result);
        Assert.Contains("Docker 27.0", result);
    }

    [Fact]
    public async Task Run_IsBlockedWhenPermissionIsDenied()
    {
        var ssh = new FakeSsh();
        WorkToolAccess? seen = null;
        var tools = new SshAgentTools(
            () => [Host],
            _ => Credentials(),
            ssh,
            access =>
            {
                seen = access;
                return Task.FromResult(false);
            },
            @"C:\workspace\project");

        string result = await tools.ssh_run("Akamai Cloud", "rm -rf /tmp/example");

        Assert.Contains("Permission denied", result);
        Assert.Null(ssh.LastCommand);
        Assert.NotNull(seen);
        Assert.Equal("ssh_run", seen!.Tool);
        Assert.Equal(WorkToolCategory.Execute, seen.Category);
        Assert.Equal(@"C:\workspace\project", seen.Path);
        Assert.Contains("rm -rf /tmp/example", seen.Detail);
    }

    [Fact]
    public async Task Probe_IsBlockedWhenPermissionIsDenied()
    {
        var ssh = new FakeSsh();
        WorkToolAccess? seen = null;
        var tools = new SshAgentTools(
            () => [Host],
            _ => Credentials(),
            ssh,
            access =>
            {
                seen = access;
                return Task.FromResult(false);
            },
            @"C:\workspace\project");

        string result = await tools.ssh_probe("Akamai Cloud");

        Assert.Contains("Permission denied", result);
        Assert.NotNull(seen);
        Assert.Equal("ssh_probe", seen!.Tool);
        Assert.Equal(WorkToolCategory.Execute, seen.Category);
    }

    [Fact]
    public async Task Run_ProceedsWhenPermissionIsGranted()
    {
        var ssh = new FakeSsh { Result = new SshRunResult(0, "ok", "") };
        int checks = 0;
        var tools = new SshAgentTools(
            () => [Host],
            _ => Credentials(),
            ssh,
            _ =>
            {
                checks++;
                return Task.FromResult(true);
            },
            @"C:\workspace\project");

        string result = await tools.ssh_run("Akamai Cloud", "echo ok");

        Assert.Contains("Exit code 0.", result);
        Assert.Equal(1, checks);
        Assert.Equal("echo ok", ssh.LastCommand);
    }

    private sealed class FakeSsh : ISshCommandRunner
    {
        public SshRunResult Result { get; init; } = new(0, "ok", "");
        public string? LastCommand { get; private set; }
        public TimeSpan LastTimeout { get; private set; }

        public Task<SshRunResult> ExecuteAsync(
            SshCredentials credentials,
            string command,
            TimeSpan timeout,
            CancellationToken cancellationToken = default)
        {
            LastCommand = command;
            LastTimeout = timeout;
            return Task.FromResult(Result);
        }

        public Task<SshProbe> ProbeAsync(
            SshCredentials credentials,
            IProgress<SshProgress>? progress = null,
            CancellationToken cancellationToken = default,
            TimeSpan? timeout = null) =>
            Task.FromResult(new SshProbe(
                "Linux 6.8", "x64", "27.0", null, false, "20 GB"));
    }
}
