using SharpMind.Studio.Core.Work;
using Xunit;

namespace SharpMind.Studio.Tests;

public sealed class WorkToolFeedbackTests
{
    [Fact]
    public async Task RunShell_ReportsCommandDirectoryAndFlags()
    {
        using var temp = new TempDirectory();
        SoftShellRunner runner = ShellRunner(temp);

        string result = await runner.RunAsync("helper echo hello");

        Assert.Contains("Exit code 0.", result);
        Assert.Contains("Command: helper echo hello", result);
        Assert.Contains($"Working directory: {temp.Path}", result);
        Assert.Contains("Elapsed:", result);
        Assert.Contains("Timed out: false.", result);
        Assert.Contains("Truncated: false.", result);
        Assert.Contains("hello", result);
    }

    [Fact]
    public async Task RunShell_ReportsTimeoutAndKeepsCapturedOutput()
    {
        using var temp = new TempDirectory();
        SoftShellRunner runner = ShellRunner(temp);

        string result = await runner.RunAsync("helper sleep 3000", timeoutSeconds: 1);

        Assert.Contains("Timed out: true.", result);
        Assert.Contains("Timed out; the process tree was killed.", result);
    }

    [Fact]
    public async Task RunShell_TruncationIsExplicitWithCounts()
    {
        using var temp = new TempDirectory();
        SoftShellRunner runner = ShellRunner(temp);

        string result = await runner.RunAsync("helper repeat 12000 x");

        Assert.Contains("Truncated: true", result);
        Assert.Contains("[output truncated: showing", result);
        Assert.Contains("body chars]", result);
    }

    [Fact]
    public async Task RunProcess_ReportsCommandDirectoryAndFlags()
    {
        using var temp = new TempDirectory();
        var tools = new WorkProcessTools(temp.Path, [temp.Path], _ => Task.FromResult(true));

        string result = await tools.RunProcess(
            "cmd", "/c echo hello", workingDirectory: ".");

        Assert.Contains("Exit code 0.", result);
        Assert.Contains("Command: cmd /c echo hello", result);
        Assert.Contains($"Working directory: {temp.Path}", result);
        Assert.Contains("Timed out: false.", result);
        Assert.Contains("Truncated: false.", result);
    }

    [Fact]
    public async Task CliRunner_ReportsCommandDirectoryAndFlags()
    {
        using var temp = new TempDirectory();
        var policy = new CommandPolicy([ShellHelper.Command()], temp.Path);
        var runner = new WorkCommandRunner(
            policy,
            new WorkPathPolicy(temp.Path, [temp.Path]),
            _ => Task.FromResult(true));
        var cli = new CliToolRunner(runner);

        string result = await cli.RunAsync("test_wrapper", "helper", ["echo", "hello"], ".");

        Assert.Contains("Exit code 0.", result);
        Assert.Contains("Command: helper echo hello", result);
        Assert.Contains($"Working directory: {temp.Path}", result);
        Assert.Contains("Truncated: false.", result);
        Assert.Contains("hello", result);
    }

    [Fact]
    public async Task ReadFile_SlicesWithNumbersAndContinuationHint()
    {
        using var temp = new TempDirectory();
        const string content = "alpha\nbeta\ngamma\ndelta\nepsilon\n";
        await File.WriteAllTextAsync(temp.Combine("lines.txt"), content);
        var tools = new WorkFileTools(temp.Path, _ => Task.FromResult(true));

        Assert.Equal(content, await tools.ReadFile("lines.txt"));

        string slice = await tools.ReadFile("lines.txt", startLine: 2, maxLines: 2);

        Assert.Contains("lines.txt (lines 2-3 of 5):", slice);
        Assert.Contains("2: beta", slice);
        Assert.Contains("3: gamma", slice);
        Assert.DoesNotContain("4: delta", slice);
        Assert.Contains("pass startLine=4 to continue", slice);

        string tail = await tools.ReadFile("lines.txt", startLine: 5, maxLines: 2);
        Assert.Contains("lines.txt (lines 5-5 of 5):", tail);
        Assert.Contains("5: epsilon", tail);
        Assert.DoesNotContain("truncated", tail);
    }

    [Fact]
    public async Task SearchFiles_OffsetPagesAndReportsMoreMatches()
    {
        using var temp = new TempDirectory();
        await File.WriteAllTextAsync(
            temp.Combine("many.txt"),
            "needle 1\nneedle 2\nneedle 3\nneedle 4\nneedle 5\n");
        var tools = new WorkFileTools(temp.Path, _ => Task.FromResult(true));

        string first = await tools.SearchFiles("needle", maxResults: 2);
        Assert.Contains("many.txt:1", first);
        Assert.Contains("many.txt:2", first);
        Assert.DoesNotContain("many.txt:3", first);
        Assert.Contains("more matches exist", first);
        Assert.Contains("offset=2", first);

        string second = await tools.SearchFiles("needle", maxResults: 2, offset: 2);
        Assert.DoesNotContain("many.txt:2", second);
        Assert.Contains("many.txt:3", second);
        Assert.Contains("many.txt:4", second);
        Assert.Contains("offset=4", second);

        string last = await tools.SearchFiles("needle", maxResults: 2, offset: 4);
        Assert.Contains("many.txt:5", last);
        Assert.Contains("end of results", last);
    }

    [Fact]
    public async Task EditFile_ReturnsSuccessDiffWithLineNumbers()
    {
        using var temp = new TempDirectory();
        await File.WriteAllTextAsync(temp.Combine("notes.md"), "alpha\nbeta\ngamma\n");
        var tools = new WorkFileTools(temp.Path, _ => Task.FromResult(true));

        string result = await tools.EditFile("notes.md", "beta", "BETA");

        Assert.Contains("Edited notes.md.", result);
        Assert.Contains("Match count: 1.", result);
        Assert.Contains("@@ -2,1 +2,1 @@", result);
        Assert.Contains("-beta", result);
        Assert.Contains("+BETA", result);
    }

    [Fact]
    public async Task EditFile_AmbiguousAndMissShowLineHints()
    {
        using var temp = new TempDirectory();
        await File.WriteAllTextAsync(
            temp.Combine("dup.txt"),
            "first\nsame\nthird\nsame\n");
        await File.WriteAllTextAsync(
            temp.Combine("near.txt"),
            "first\nAlpha Beta\nlast\n");
        var tools = new WorkFileTools(temp.Path, _ => Task.FromResult(true));

        string ambiguous = await tools.EditFile("dup.txt", "same", "other");
        Assert.Contains("appears 2 times", ambiguous);
        Assert.Contains("first lines: 2, 4", ambiguous);

        string miss = await tools.EditFile("near.txt", "alpha Beta", "x");
        Assert.Contains("was not found", miss);
        Assert.Contains("match count: 0", miss);
        Assert.Contains("Nearest lines in the file:", miss);
        Assert.Contains("2: Alpha Beta", miss);
    }

    [Fact]
    public void DotnetFormatter_BuildParsesErrorsWarningsAndProjects()
    {
        var result = WorkCommandResult.From(
            1,
            """
            C:\src\App.cs(12,34): error CS1002: ; expected [C:\src\App.csproj]
            C:\src\App.cs(8,5): warning CS0168: The variable 'x' is declared but never used [C:\src\App.csproj]
            C:\src\App.csproj : error NU1101: Unable to find package Foo [C:\src\App.csproj]
            C:\src\App.cs(12,34): error CS1002: ; expected [C:\src\App.csproj]
            """,
            "",
            [],
            timedOut: false);

        string text = DotnetToolFormatter.FormatBuild(result);

        Assert.Contains("Build: failed.", text);
        Assert.Contains("Diagnostics: 3 (2 errors, 1 warning).", text);
        Assert.Contains("- error CS1002 at C:\\src\\App.cs:12:34: ; expected", text);
        Assert.Contains("- warning CS0168 at C:\\src\\App.cs:8:5:", text);
        Assert.Contains("- error NU1101 at C:\\src\\App.csproj:", text);
        Assert.Contains("Unable to find package Foo", text);
        Assert.DoesNotContain("[C:\\src\\App.csproj]", text);
    }

    [Fact]
    public void DotnetFormatter_BuildSuccessWithNoDiagnostics()
    {
        var result = WorkCommandResult.From(0, "Build succeeded.\n    0 Warning(s)\n    0 Error(s)\n", "", [], false);

        string text = DotnetToolFormatter.FormatBuild(result);

        Assert.Contains("Build: succeeded.", text);
        Assert.Contains("Diagnostics: 0 (0 errors, 0 warnings).", text);
        Assert.Contains("Artifacts: 0", text);
        Assert.Contains("(no project outputs were reported)", text);
    }

    [Fact]
    public void DotnetFormatter_BuildReportsArtifactsWithExistenceAndMetadata()
    {
        using var temp = new TempDirectory();
        string existing = temp.Combine("bin", "Debug", "net10.0", "Hello.dll");
        Directory.CreateDirectory(Path.GetDirectoryName(existing)!);
        File.WriteAllBytes(existing, [1, 2, 3, 4]);
        string missing = temp.Combine("bin", "Debug", "net10.0", "Missing.dll");

        var result = WorkCommandResult.From(
            0,
            $"  Hello -> {existing}\n  Missing -> {missing}\nBuild succeeded.\n",
            "",
            [],
            timedOut: false);

        string text = DotnetToolFormatter.FormatBuild(result);

        Assert.Contains("Artifacts: 2", text);
        Assert.Contains($"- Hello -> {existing} (exists, 4 bytes, modified ", text);
        Assert.Contains($"- Missing -> {missing} (reported by MSBuild but not found on disk)", text);
    }

    [Fact]
    public void DotnetFormatter_TestParsesSummaryAndFailureDetails()
    {
        var result = WorkCommandResult.From(
            1,
            """
              Failed MyTests.Math.Adds [12 ms]
              Error Message:
               Assert.Equal() Failure
            Expected: 4
            Actual:   5
              Stack Trace:
                 at MyTests.Math.Adds() in C:\src\Tests.cs:line 10
              Failed MyTests.Math.Subtracts [< 1 ms]
              Error Message:
               boom
              Stack Trace:
                 at MyTests.Math.Subtracts() in C:\src\Tests.cs:line 20

            Failed!  - Failed:     2, Passed:    10, Skipped:     1, Total:    13, Duration: 1 s - MyTests.dll (net10.0)
            """,
            "",
            [],
            timedOut: false);

        string text = DotnetToolFormatter.FormatTest(result);

        Assert.Contains("Test result: failed.", text);
        Assert.Contains("Passed: 10; Failed: 2; Skipped: 1; Total: 13.", text);
        Assert.Contains("Duration: 1 s.", text);
        Assert.Contains("Failures (2):", text);
        Assert.Contains("- MyTests.Math.Adds", text);
        Assert.Contains("message: Assert.Equal() Failure", text);
        Assert.Contains("Expected: 4", text);
        Assert.Contains("Actual:   5", text);
        Assert.Contains("stack: at MyTests.Math.Adds() in C:\\src\\Tests.cs:line 10", text);
        Assert.Contains("- MyTests.Math.Subtracts", text);
    }

    [Fact]
    public void DotnetFormatter_TestParsesPassingRun()
    {
        var result = WorkCommandResult.From(
            0,
            "Passed!  - Failed:     0, Passed:   997, Skipped:     0, Total:   997, Duration: 1 m 24 s - SharpMind.Studio.Tests.dll (net10.0)\n",
            "",
            [],
            timedOut: false);

        string text = DotnetToolFormatter.FormatTest(result);

        Assert.Contains("Test result: succeeded.", text);
        Assert.Contains("Passed: 997; Failed: 0; Skipped: 0; Total: 997.", text);
        Assert.Contains("Duration: 1 m 24 s.", text);
        Assert.DoesNotContain("Failures", text);
    }

    [Fact]
    public void DotnetFormatter_TestWithoutSummaryShowsDiagnostics()
    {
        var result = WorkCommandResult.From(
            1,
            "C:\\src\\Tests.cs(4,1): error CS1002: ; expected [C:\\src\\Tests.csproj]\n",
            "",
            [],
            timedOut: false);

        string text = DotnetToolFormatter.FormatTest(result);

        Assert.Contains("Test result: failed (no test summary was found).", text);
        Assert.Contains("Diagnostics: 1 (1 error, 0 warnings).", text);
        Assert.Contains("- error CS1002 at C:\\src\\Tests.cs:4:1: ; expected", text);
    }

    private static SoftShellRunner ShellRunner(TempDirectory temp)
    {
        var policy = new CommandPolicy([ShellHelper.Command()], temp.Path);
        return new SoftShellRunner(
            new WorkPathPolicy(temp.Path, [temp.Path]),
            policy,
            _ => Task.FromResult(true));
    }
}
