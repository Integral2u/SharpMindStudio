using System.Diagnostics;
using SharpMind.Studio.Core.Mcp;
using SharpMind.Studio.Core.Serialization;
using SharpMind.Studio.Core.Work;
using Xunit;

namespace SharpMind.Studio.Tests;

public sealed class WorkBackgroundProcessTests
{
    [Fact]
    public async Task Start_PollAnd_ReadsOutputAndExitCode()
    {
        using var temp = new TempDirectory();
        string registry = temp.Combine("work-processes.json");
        using var manager = new WorkBackgroundProcessManager(registry);
        WorkBackgroundJobInfo job = manager.Start(
            StartInfo(temp, "echo", "hello"),
            "helper echo hello",
            temp.Path,
            temp.Path,
            "session-1",
            []);

        WorkBackgroundPollResult? poll = await manager.PollAsync(
            job.JobId, temp.Path, "session-1", waitSeconds: 5);

        Assert.NotNull(poll);
        Assert.Equal("exited", poll.Status);
        Assert.Equal(0, poll.ExitCode);
        Assert.Contains("hello", poll.Stdout);
        Assert.False(poll.StdoutTruncated);
        Assert.True(poll.NextStdoutOffset > 0);

        WorkBackgroundPollResult? again = await manager.PollAsync(
            job.JobId, temp.Path, "session-1",
            stdoutOffset: poll.NextStdoutOffset,
            stderrOffset: poll.NextStderrOffset);
        Assert.NotNull(again);
        Assert.Equal("", again.Stdout);
        Assert.Equal(poll.NextStdoutOffset, again.NextStdoutOffset);
    }

    [Fact]
    public async Task Input_RoundTripsAndClosingStdinLetsTheProcessExit()
    {
        using var temp = new TempDirectory();
        using var manager = new WorkBackgroundProcessManager(temp.Combine("work-processes.json"));
        WorkBackgroundJobInfo job = manager.Start(
            StartInfo(temp, "cat"),
            "helper cat",
            temp.Path,
            temp.Path,
            "session-1",
            []);

        WorkBackgroundInputResult input = await manager.WriteInputAsync(
            job.JobId, temp.Path, "session-1", "hello stdin\n", closeStdin: true);
        Assert.True(input.Success);

        WorkBackgroundPollResult? poll = await manager.PollAsync(
            job.JobId, temp.Path, "session-1", waitSeconds: 5);
        Assert.NotNull(poll);
        Assert.Equal("exited", poll.Status);
        Assert.Equal(0, poll.ExitCode);
        Assert.Contains("hello stdin", poll.Stdout);
    }

    [Fact]
    public async Task Stop_RequiresOwnershipAndStopsOnlyOwnedJob()
    {
        using var temp = new TempDirectory();
        using var manager = new WorkBackgroundProcessManager(temp.Combine("work-processes.json"));
        string otherWorkspace = temp.Combine("other");
        Directory.CreateDirectory(otherWorkspace);
        WorkBackgroundJobInfo job = manager.Start(
            StartInfo(temp, "sleep", "30000"),
            "helper sleep 30000",
            temp.Path,
            temp.Path,
            "session-1",
            []);

        Assert.Null(await manager.PollAsync(job.JobId, temp.Path, "session-2"));
        Assert.Null(await manager.PollAsync(job.JobId, otherWorkspace, "session-1"));

        WorkBackgroundStopResult denied = await manager.StopAsync(
            job.JobId, temp.Path, "session-2");
        Assert.False(denied.Stopped);
        Assert.Contains("No matching", denied.Message);

        WorkBackgroundPollResult? stillRunning = await manager.PollAsync(
            job.JobId, temp.Path, "session-1");
        Assert.NotNull(stillRunning);
        Assert.Equal("running", stillRunning.Status);

        WorkBackgroundStopResult stopped = await manager.StopAsync(
            job.JobId, temp.Path, "session-1", timeoutSeconds: 5);
        Assert.True(stopped.Stopped, stopped.Message);

        WorkBackgroundPollResult? after = await manager.PollAsync(
            job.JobId, temp.Path, "session-1", waitSeconds: 5);
        Assert.NotNull(after);
        Assert.Equal("stopped", after.Status);

        WorkBackgroundStopResult second = await manager.StopAsync(
            job.JobId, temp.Path, "session-1");
        Assert.False(second.Stopped);
        Assert.True(second.AlreadyExited);
    }

    [Fact]
    public async Task Poll_MarksTruncationExplicitlyWithCounts()
    {
        using var temp = new TempDirectory();
        using var manager = new WorkBackgroundProcessManager(
            temp.Combine("work-processes.json"), maxOutputChars: 256);
        WorkBackgroundJobInfo job = manager.Start(
            StartInfo(temp, "repeat", "200", "abcdefghij"),
            "helper repeat 200 abcdefghij",
            temp.Path,
            temp.Path,
            "session-1",
            []);

        WorkBackgroundPollResult? poll = await manager.PollAsync(
            job.JobId, temp.Path, "session-1", waitSeconds: 5);
        Assert.NotNull(poll);
        Assert.Equal("exited", poll.Status);
        Assert.True(poll.StdoutTruncated);
        Assert.True(poll.StdoutTotalChars > 2000);
        Assert.True(poll.Stdout.Length <= 256);
        Assert.Equal(poll.StdoutTotalChars, poll.NextStdoutOffset);
    }

    [Fact]
    public async Task OrphanScan_DetectsVerifiedRecordAndStopsItExplicitly()
    {
        using var temp = new TempDirectory();
        string registry = temp.Combine("work-processes.json");
        var first = new WorkBackgroundProcessManager(registry);
        WorkBackgroundJobInfo job = first.Start(
            StartInfo(temp, "sleep", "30000"),
            "helper sleep 30000",
            temp.Path,
            temp.Path,
            "session-1",
            []);
        first.Dispose();

        using var restarted = new WorkBackgroundProcessManager(registry);
        WorkBackgroundOrphan orphan = Assert.Single(restarted.FindOrphans());
        Assert.Equal(job.JobId, orphan.JobId);
        Assert.Contains("sleep 30000", orphan.Command);
        Assert.Equal(temp.Path, orphan.WorkingDirectory);

        WorkBackgroundOrphanStopResult stop = restarted.StopOrphan(job.JobId);
        Assert.True(stop.Stopped, stop.Message);
        Assert.True(stop.Removed, stop.Message);
        Assert.Empty(restarted.FindOrphans());
    }

    [Fact]
    public void OrphanScan_NeverKillsAProcessWithAMismatchedIdentity()
    {
        using var temp = new TempDirectory();
        string registry = temp.Combine("work-processes.json");
        int currentPid = Environment.ProcessId;
        JsonFile.Write(registry, new WorkBackgroundRegistry
        {
            Records =
            [
                new WorkBackgroundProcessRecord
                {
                    JobId = "forged-job",
                    Pid = currentPid,
                    StartStamp = 1,
                    ExecutablePath = Environment.ProcessPath ?? "",
                    Command = "not actually started by SharpMind",
                    WorkingDirectory = temp.Path,
                    WorkspaceRoot = temp.Path,
                    SessionId = "old-session",
                    StartedUtc = DateTimeOffset.UtcNow.AddHours(-1),
                    OwnerInstanceId = "old-instance",
                },
            ],
        });

        using var manager = new WorkBackgroundProcessManager(registry);
        WorkBackgroundOrphanStopResult result = manager.StopOrphan("forged-job");

        Assert.False(result.Stopped);
        Assert.True(result.Removed);
        Assert.Contains("NOT stopped", result.Message);
        Assert.NotNull(Process.GetProcessById(currentPid));
        Assert.Empty(manager.FindOrphans());
    }

    [Fact]
    public void OrphanScan_PrunesDeadRecordWithoutKillingAnything()
    {
        using var temp = new TempDirectory();
        string registry = temp.Combine("work-processes.json");
        JsonFile.Write(registry, new WorkBackgroundRegistry
        {
            Records =
            [
                new WorkBackgroundProcessRecord
                {
                    JobId = "dead-job",
                    Pid = int.MaxValue,
                    StartStamp = 123,
                    ExecutablePath = "",
                    Command = "helper sleep 1",
                    WorkingDirectory = temp.Path,
                    WorkspaceRoot = temp.Path,
                    SessionId = "old-session",
                    StartedUtc = DateTimeOffset.UtcNow.AddHours(-2),
                    OwnerInstanceId = "old-instance",
                },
            ],
        });

        using var manager = new WorkBackgroundProcessManager(registry);

        Assert.Empty(manager.FindOrphans());
        Assert.Empty(JsonFile.Read<WorkBackgroundRegistry>(registry).Records);
    }

    [Fact]
    public async Task Tools_StartRequiresPermissionAndCannotActOnForeignSession()
    {
        using var temp = new TempDirectory();
        string registry = temp.Combine("work-processes.json");
        using var manager = new WorkBackgroundProcessManager(registry);
        var policy = new CommandPolicy([ShellHelper.Command()], temp.Path);
        var denied = new WorkBackgroundProcessTools(
            manager,
            temp.Path,
            [temp.Path],
            _ => Task.FromResult(false),
            policy: policy,
            currentDirectory: () => temp.Path,
            sessionId: "session-1");

        string deniedText = await denied.StartProcess("helper", "sleep 30000");
        Assert.Contains("Permission denied", deniedText);

        var allowed = new WorkBackgroundProcessTools(
            manager,
            temp.Path,
            [temp.Path],
            _ => Task.FromResult(true),
            policy: policy,
            currentDirectory: () => temp.Path,
            sessionId: "session-1");
        string start = await allowed.StartProcess("helper", "sleep 30000");
        string jobId = start
            .Split('\n')
            .First(line => line.StartsWith("Job: ", StringComparison.Ordinal))["Job: ".Length..]
            .Trim();

        var foreign = new WorkBackgroundProcessTools(
            manager,
            temp.Path,
            [temp.Path],
            _ => Task.FromResult(true),
            policy: policy,
            currentDirectory: () => temp.Path,
            sessionId: "session-2");
        string foreignPoll = await foreign.PollProcess(jobId);
        Assert.Contains("not found in this session", foreignPoll);
        string foreignStop = await foreign.StopProcess(jobId);
        Assert.Contains("Stopped: false", foreignStop);

        string poll = await allowed.PollProcess(jobId, waitSeconds: 1);
        Assert.Contains("Status: running", poll);
        string stop = await allowed.StopProcess(jobId);
        Assert.Contains("Stopped: true", stop);
    }

    [Fact]
    public async Task Tools_NeverRefusesSessionOperationsWithoutPrompting()
    {
        using var temp = new TempDirectory();
        using var manager = new WorkBackgroundProcessManager(temp.Combine("work-processes.json"));
        var policy = new CommandPolicy([ShellHelper.Command()], temp.Path);
        int permissionChecks = 0;
        var tools = new WorkBackgroundProcessTools(
            manager,
            temp.Path,
            [temp.Path],
            _ =>
            {
                permissionChecks++;
                return Task.FromResult(true);
            },
            policy: policy,
            currentDirectory: () => temp.Path,
            sessionId: "session-1",
            refused: name => name is "PollProcess" or "SendProcessInput" or "StopProcess");
        string start = await tools.StartProcess("helper", "sleep 30000");
        string jobId = start
            .Split('\n')
            .First(line => line.StartsWith("Job: ", StringComparison.Ordinal))["Job: ".Length..]
            .Trim();
        Assert.Equal(1, permissionChecks);

        Assert.Contains("Permission denied", await tools.PollProcess(jobId));
        Assert.Contains("Permission denied", await tools.SendProcessInput(jobId, "x"));
        Assert.Contains("Permission denied", await tools.StopProcess(jobId));
        Assert.Equal(1, permissionChecks);

        WorkBackgroundPollResult? running = await manager.PollAsync(
            jobId, temp.Path, "session-1");
        Assert.NotNull(running);
        Assert.Equal("running", running.Status);

        var cleanup = new WorkBackgroundProcessTools(
            manager,
            temp.Path,
            [temp.Path],
            _ => Task.FromResult(true),
            policy: policy,
            currentDirectory: () => temp.Path,
            sessionId: "session-1");
        string stopped = await cleanup.StopProcess(jobId);
        Assert.Contains("Stopped: true", stopped);
    }

    private static ProcessStartInfo StartInfo(TempDirectory temp, string mode, params string[] args)
    {
        string[] command = [ShellHelper.DllPath, mode, .. args];
        ProcessStartInfo info = McpCommandResolver.CreateStartInfo(
            "dotnet", command, new Dictionary<string, string>());
        info.WorkingDirectory = temp.Path;
        return info;
    }
}
