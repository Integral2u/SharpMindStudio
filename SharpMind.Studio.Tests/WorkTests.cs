using SharpMind.Studio.Core.Serialization;
using SharpMind.Studio.Core.Work;
using SharpMind.Inference.Agent;
using System.Text.Json.Nodes;

namespace SharpMind.Studio.Tests;

public sealed class WorkFileToolsTests
{
    [Fact]
    public async Task ReadAndWrite_StayInsideTheProject()
    {
        using var temp = new TempDirectory();
        var tools = new WorkFileTools(temp.Path, _ => Task.FromResult(true));

        string write = await tools.WriteFile("notes/today.md", "hello");
        string read = await tools.ReadFile("notes/today.md");

        Assert.Contains("Wrote", write);
        Assert.Equal("hello", read);
        Assert.Equal("hello", await File.ReadAllTextAsync(temp.Combine("notes", "today.md")));
    }

    [Fact]
    public async Task PathTraversal_IsDeniedBeforeTheFileSystem()
    {
        using var temp = new TempDirectory();
        var tools = new WorkFileTools(temp.Combine("project"), _ => Task.FromResult(true));

        string result = await tools.ReadFile("../outside.txt");

        Assert.Contains("outside the allowed project locations", result, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task AbsolutePathOutsideTheProject_IsDenied()
    {
        using var temp = new TempDirectory();
        var tools = new WorkFileTools(temp.Combine("project"), _ => Task.FromResult(true));
        string outside = temp.Combine("outside.txt");

        string result = await tools.ReadFile(outside);

        Assert.Contains("outside the allowed project locations", result, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task PermissionDenial_PreventsTheWrite()
    {
        using var temp = new TempDirectory();
        var tools = new WorkFileTools(temp.Path, access =>
            Task.FromResult(access.Category != WorkToolCategory.Write));

        string result = await tools.WriteFile("secret.txt", "no");
        string listed = await tools.ListFiles(".");

        Assert.Contains("Permission denied", result, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(temp.Combine("secret.txt")));
        Assert.DoesNotContain("secret.txt", listed);
    }

    [Fact]
    public void UiTools_RegisterChoiceAndUtilityToolsAndRespectDisabledTools()
    {
        var tools = new WorkUiTools((_, _, _) => Task.FromResult("ok"));
        var builder = new AgentBuilder("Work") { DisabledTools = ["Echo"] }
            .WithTools(tools)
            .WithTools(new SystemClockTools());

        Assert.Contains("UIShowOptionSelection", builder.RegisteredToolNames);
        Assert.Contains("UIGetFreeMemory", builder.RegisteredToolNames);
        Assert.Contains("GetCurrentDateTime", builder.RegisteredToolNames);
        Assert.DoesNotContain("Echo", builder.RegisteredToolNames);
    }

    [Fact]
    public void ClockTool_ReturnsLocalAndUtc()
    {
        string value = SystemClockTools.GetCurrentDateTime();

        Assert.Contains("Local:", value);
        Assert.Contains("UTC:", value);
    }
    [Fact]
    public async Task UiChoiceTool_DispatchesThroughTheAgent()
    {
        var builder = new AgentBuilder("Work").WithTools(
            new WorkUiTools((prompt, options, free) =>
            {
                Assert.Equal("Pick one", prompt);
                Assert.Equal(["one", "two"], options);
                return Task.FromResult("two");
            }));

        System.Text.Json.Nodes.JsonObject result = await builder.CallToolAsync(new System.Text.Json.Nodes.JsonObject
        {
            ["tool"] = "UIShowOptionSelection",
            ["arguments"] = new System.Text.Json.Nodes.JsonObject
            {
                ["prompt"] = "Pick one",
                ["options"] = new System.Text.Json.Nodes.JsonArray("one", "two"),
            },
        });

        Assert.Equal("success", result["status"]?.GetValue<string>());
        Assert.Equal("two", result["data"]?.GetValue<string>());
    }
    [Fact]
    public async Task MultipleAllowedRoots_AllowASecondContext()
    {
        using var temp = new TempDirectory();
        string project = temp.Combine("project");
        string external = temp.Combine("external");
        Directory.CreateDirectory(project);
        Directory.CreateDirectory(external);
        string file = Path.Combine(external, "note.txt");
        await File.WriteAllTextAsync(file, "context");

        var tools = new WorkFileTools(project, [project, external], _ => Task.FromResult(true));
        string result = await tools.ReadFile(file);

        Assert.Equal("context", result);
    }
    [Fact]
    public void AgentBuilder_RegistersTheWorkTools()
    {
        using var temp = new TempDirectory();
        var builder = new AgentBuilder("Work")
            .WithTools(new WorkFileTools(temp.Path, _ => Task.FromResult(true)));

        Assert.Contains(nameof(WorkFileTools.ReadFile), builder.RegisteredToolNames);
        Assert.Contains(nameof(WorkFileTools.WriteFile), builder.RegisteredToolNames);
        Assert.Contains("ReadFile", builder.BuildAgentPrompt());
    }

    [Fact]
    public async Task AgentDispatch_InvokesAWorkTool()
    {
        using var temp = new TempDirectory();
        await File.WriteAllTextAsync(temp.Combine("hello.txt"), "hello");
        var builder = new AgentBuilder("Work")
            .WithTools(new WorkFileTools(temp.Path, _ => Task.FromResult(true)));

        JsonObject result = await builder.CallToolAsync(new JsonObject
        {
            ["tool"] = "ReadFile",
            ["arguments"] = new JsonObject { ["relativePath"] = "hello.txt" },
        });

        Assert.Equal("success", result["status"]?.GetValue<string>());
        Assert.Equal("hello", result["data"]?.GetValue<string>());
    }
    [Fact]
    public async Task Search_ReturnsRelativeMatchesAndSkipsBuildFolders()
    {
        using var temp = new TempDirectory();
        Directory.CreateDirectory(temp.Combine("src"));
        Directory.CreateDirectory(temp.Combine("bin"));
        Directory.CreateDirectory(temp.Combine("obj"));
        await File.WriteAllTextAsync(temp.Combine("src", "a.txt"), "first\nneedle here\n");
        await File.WriteAllTextAsync(temp.Combine("bin", "b.txt"), "needle in bin");

        var tools = new WorkFileTools(temp.Path, _ => Task.FromResult(true));
        string result = await tools.SearchFiles("needle");

        Assert.Contains("src/a.txt:2", result);
        Assert.DoesNotContain("bin/b.txt", result);
    }

    [Fact]
    public async Task Search_SupportsRegexAndCaseSensitivity()
    {
        using var temp = new TempDirectory();
        await File.WriteAllTextAsync(
            temp.Combine("a.cs"),
            "var name = \"Alpha\";\nvar other = \"beta\";\n");

        var tools = new WorkFileTools(temp.Path, _ => Task.FromResult(true));
        string insensitive = await tools.SearchFiles("alpha", regex: true);
        string sensitive = await tools.SearchFiles("Alpha", regex: true, caseSensitive: true);
        string lowerSensitive = await tools.SearchFiles("alpha", regex: true, caseSensitive: true);
        string pattern = await tools.SearchFiles(@"name\s*=\s*""(?<value>\w+)""", regex: true);

        Assert.Contains("a.cs:1", insensitive);
        Assert.Contains("a.cs:1", sensitive);
        Assert.DoesNotContain("a.cs", lowerSensitive);
        Assert.Contains("a.cs:1", pattern);
    }

    [Fact]
    public async Task Search_AppliesIncludeGlob()
    {
        using var temp = new TempDirectory();
        await File.WriteAllTextAsync(temp.Combine("a.cs"), "needle");
        await File.WriteAllTextAsync(temp.Combine("b.txt"), "needle");

        var tools = new WorkFileTools(temp.Path, _ => Task.FromResult(true));
        string result = await tools.SearchFiles("needle", include: "*.cs");

        Assert.Contains("a.cs", result);
        Assert.DoesNotContain("b.txt", result);
    }

    [Fact]
    public async Task Search_RespectsGitIgnoreAndSkipsBinaries()
    {
        using var temp = new TempDirectory();
        Directory.CreateDirectory(temp.Combine("generated"));
        await File.WriteAllTextAsync(temp.Combine(".gitignore"), "generated/\n*.log\n");
        await File.WriteAllTextAsync(temp.Combine("keep.txt"), "needle");
        await File.WriteAllTextAsync(temp.Combine("generated", "out.txt"), "needle");
        await File.WriteAllTextAsync(temp.Combine("trace.log"), "needle");
        await File.WriteAllBytesAsync(
            temp.Combine("blob.dat"),
            [0x6E, 0x65, 0x65, 0x64, 0x6C, 0x65, 0x00, 0x01]);

        var tools = new WorkFileTools(temp.Path, _ => Task.FromResult(true));
        string result = await tools.SearchFiles("needle");

        Assert.Contains("keep.txt:1", result);
        Assert.DoesNotContain("generated/out.txt", result);
        Assert.DoesNotContain("trace.log", result);
        Assert.DoesNotContain("blob.dat", result);
    }

    [Fact]
    public async Task Search_ReportsInvalidRegex()
    {
        using var temp = new TempDirectory();
        await File.WriteAllTextAsync(temp.Combine("a.txt"), "needle");

        var tools = new WorkFileTools(temp.Path, _ => Task.FromResult(true));
        string result = await tools.SearchFiles("(", regex: true);

        Assert.Contains("Invalid regular expression", result);
    }
}

public sealed class SystemWorkSkillsStoreTests
{
    [Fact]
    public void SaveAndLoad_RoundTripsNamedSkills()
    {
        using var temp = new TempDirectory();
        var store = new SystemWorkSkillsStore(temp.Combine("work-skills.json"));

        store.Save([
            new WorkSkill { Name = "Review", Content = "Check the diff." },
            new WorkSkill { Id = "fixed", Name = "Tone", Content = "Be terse." },
        ]);

        IReadOnlyList<WorkSkill> skills = store.Load();

        Assert.Equal(2, skills.Count);
        Assert.All(skills, skill => Assert.False(string.IsNullOrWhiteSpace(skill.Id)));
        Assert.Contains(skills, skill => skill.Id == "fixed" && skill.Name == "Tone");
    }

    [Fact]
    public void Save_DropsBlankNamesAndLoadRejectsUnknownSchema()
    {
        using var temp = new TempDirectory();
        var store = new SystemWorkSkillsStore(temp.Combine("work-skills.json"));
        store.Save([new WorkSkill { Name = " ", Content = "ignored" }]);
        Assert.Empty(store.Load());

        JsonFile.Write(store.FilePath, new SystemWorkSkillsDocument { Schema = "studio-work-skills/999" });
        Assert.Throws<InvalidDataException>(() => store.Load());
    }
}
public sealed class WorkSkillRepositoryTests
{
    [Fact]
    public void ReplaceAll_WritesFilesAndKeepsStableIdsAndDefaults()
    {
        using var temp = new TempDirectory();
        var repo = new WorkSkillRepository(temp.Combine("skills"), temp.Combine("work-skills.json"));

        IReadOnlyList<WorkSkill> saved = repo.ReplaceAll([
            new WorkSkill { Name = "Review", Content = "Check the diff.", DefaultEnabled = true },
            new WorkSkill { Name = "Tone", Content = "Be terse.", DefaultEnabled = false },
        ]);

        Assert.Equal(2, saved.Count);
        Assert.True(File.Exists(Path.Combine(repo.Folder, "review.md")));
        Assert.Contains(saved, skill => skill.Name == "Tone" && !skill.DefaultEnabled);

        string reviewId = saved.Single(skill => skill.Name == "Review").Id;
        IReadOnlyList<WorkSkill> edited = repo.ReplaceAll([
            new WorkSkill { Id = reviewId, Name = "Review", Content = "Changed.", DefaultEnabled = true },
        ]);

        Assert.Single(edited);
        Assert.Equal("Changed.", edited[0].Content);
        Assert.False(File.Exists(Path.Combine(repo.Folder, "tone.md")));
    }

    [Fact]
    public void List_MigratesTheLegacyJsonSkillList()
    {
        using var temp = new TempDirectory();
        string state = temp.Combine("work-skills.json");
        JsonFile.Write(state, new SystemWorkSkillsDocument
        {
            Skills = [new WorkSkill { Name = "Legacy", Content = "old content" }],
        });
        var repo = new WorkSkillRepository(temp.Combine("skills"), state);

        WorkSkill skill = Assert.Single(repo.List());

        Assert.Equal("Legacy", skill.Name);
        Assert.Equal("old content", skill.Content);
        Assert.True(File.Exists(Path.Combine(repo.Folder, skill.Id)));
    }

    [Fact]
    public void List_PicksUpFilesCopiedIntoTheFolder()
    {
        using var temp = new TempDirectory();
        var repo = new WorkSkillRepository(temp.Combine("skills"), temp.Combine("work-skills.json"));
        File.WriteAllText(Path.Combine(repo.Folder, "copied-skill.md"), "From disk.");

        WorkSkill skill = Assert.Single(repo.List());
        Assert.Equal("copied skill", skill.Name);
        Assert.Equal("From disk.", skill.Content);
        Assert.True(skill.DefaultEnabled);
    }

    [Fact]
    public void Delete_RemovesFileAndSelectionState()
    {
        using var temp = new TempDirectory();
        var repo = new WorkSkillRepository(temp.Combine("skills"), temp.Combine("work-skills.json"));
        WorkSkill skill = repo.ReplaceAll([
            new WorkSkill { Name = "Delete me", Content = "x" },
        ])[0];

        repo.Delete(skill.Id);

        Assert.Empty(repo.List());
        Assert.False(File.Exists(Path.Combine(repo.Folder, skill.Id)));
    }
}
public sealed class WorkSettingsStoreTests
{
    [Fact]
    public void SaveAndLoad_RoundTripsPromptPermissionsMemoryAndSkills()
    {
        using var temp = new TempDirectory();
        var store = new WorkSettingsStore(temp.Path);
        var settings = new WorkSettings
        {
            SystemPrompt = "Be concise.",
            Permissions = new WorkPermissions
            {
                Read = WorkPermission.Always,
                Write = WorkPermission.Ask,
                Delete = WorkPermission.Never,
            },
            DisabledSystemSkills = ["system-review"],
        };

        store.Save(settings);
        store.WriteMemory("Client prefers metric units.");
        store.WriteSkills("## Review\nCheck the diff.");

        WorkSettings loaded = store.Load();

        Assert.Equal("Be concise.", loaded.SystemPrompt);
        Assert.Equal(WorkPermission.Always, loaded.Permissions.Read);
        Assert.Equal(WorkPermission.Ask, loaded.Permissions.Write);
        Assert.Equal(WorkPermission.Never, loaded.Permissions.Delete);
        Assert.Equal(["system-review"], loaded.DisabledSystemSkills);
        Assert.Equal("Client prefers metric units.", store.ReadMemory());
        Assert.Contains("Check the diff.", store.ReadSkills());

        string json = File.ReadAllText(store.WorkFile);
        Assert.Contains("\"Always\"", json);
    }

    [Fact]
    public void SaveAndLoad_RoundTripsAllowedCommands()
    {
        using var temp = new TempDirectory();
        var store = new WorkSettingsStore(temp.Path);
        var settings = new WorkSettings
        {
            AllowedCommands =
            [
                new AllowedCommand
                {
                    Name = "helper",
                    Executable = "dotnet",
                    ArgumentsPrefix = ["tool.dll", "--quiet"],
                    Description = "Test alias.",
                    UsesNetwork = true,
                },
            ],
        };

        store.Save(settings);
        WorkSettings loaded = store.Load();

        AllowedCommand command = Assert.Single(loaded.AllowedCommands);
        Assert.Equal("helper", command.Name);
        Assert.Equal("dotnet", command.Executable);
        Assert.Equal(["tool.dll", "--quiet"], command.ArgumentsPrefix);
        Assert.Equal("Test alias.", command.Description);
        Assert.True(command.UsesNetwork);
    }

    [Fact]
    public void Load_FillsAMissingCommandNameFromTheExecutable()
    {
        using var temp = new TempDirectory();
        var store = new WorkSettingsStore(temp.Path);
        store.Save(new WorkSettings
        {
            AllowedCommands =
            [
                new AllowedCommand
                {
                    Executable = Path.Combine("bin", "my-tool.exe"),
                },
            ],
        });

        AllowedCommand command = Assert.Single(store.Load().AllowedCommands);

        Assert.Equal("my-tool", command.Name);
    }

    [Fact]
    public void SaveAndLoad_RoundTripsCommandAccess()
    {
        using var temp = new TempDirectory();
        var store = new WorkSettingsStore(temp.Path);
        store.Save(new WorkSettings { CommandAccess = CommandAccessMode.Unrestricted });

        WorkSettings loaded = store.Load();

        Assert.Equal(CommandAccessMode.Unrestricted, loaded.CommandAccess);
    }

    [Fact]
    public void Load_DefaultsCommandAccessToInherit()
    {
        using var temp = new TempDirectory();
        var store = new WorkSettingsStore(temp.Path);
        store.Save(new WorkSettings());

        WorkSettings loaded = store.Load();

        Assert.Null(loaded.CommandAccess);
    }

    [Fact]
    public void Load_AddsTheProjectRootContextWhenMissing()
    {
        using var temp = new TempDirectory();
        var store = new WorkSettingsStore(temp.Path);
        store.Save(new WorkSettings());

        WorkSettings loaded = store.Load();

        WorkContext context = Assert.Single(loaded.Contexts);
        Assert.Equal(".", context.Path);
        Assert.Equal(WorkPermission.Ask, context.Permissions.Read);
    }

    [Fact]
    public void Load_RejectsAnUnknownSchema()
    {
        using var temp = new TempDirectory();
        var store = new WorkSettingsStore(temp.Path);
        JsonFile.Write(store.WorkFile, new WorkSettings { Schema = "studio-work/999" });

        Assert.Throws<InvalidDataException>(() => store.Load());
    }

    [Fact]
    public void ClearMemoryAndSkills_DeletesTheirFiles()
    {
        using var temp = new TempDirectory();
        var store = new WorkSettingsStore(temp.Path);
        store.WriteMemory("old");
        store.WriteSkills("old");

        store.WriteMemory(null);
        store.WriteSkills("");

        Assert.False(File.Exists(store.MemoryFile));
        Assert.False(File.Exists(store.SkillsFile));
    }

    [Fact]
    public async Task Edit_ReplacesAUniqueLine()
    {
        using var temp = new TempDirectory();
        await File.WriteAllTextAsync(temp.Combine("notes.md"), "alpha\nbeta\ngamma\n");
        var tools = new WorkFileTools(temp.Path, _ => Task.FromResult(true));

        string result = await tools.EditFile("notes.md", "beta", "BETA");

        Assert.Contains("Edited", result);
        Assert.Equal("alpha\nBETA\ngamma\n",
            await File.ReadAllTextAsync(temp.Combine("notes.md")));
    }

    [Fact]
    public async Task Edit_InsertsByAnchoringOnContext()
    {
        using var temp = new TempDirectory();
        await File.WriteAllTextAsync(temp.Combine("file.cs"), "class A\n{\n}\n");
        var tools = new WorkFileTools(temp.Path, _ => Task.FromResult(true));

        string result = await tools.EditFile(
            "file.cs", "class A\n{", "class A\n{\n    void B() { }");

        Assert.Contains("Edited", result);
        Assert.Contains("void B()",
            await File.ReadAllTextAsync(temp.Combine("file.cs")));
    }

    [Fact]
    public async Task Edit_RemovesWhenTheReplacementIsEmpty()
    {
        using var temp = new TempDirectory();
        await File.WriteAllTextAsync(temp.Combine("file.txt"), "keep\ndrop this line\nkeep too\n");
        var tools = new WorkFileTools(temp.Path, _ => Task.FromResult(true));

        string result = await tools.EditFile("file.txt", "drop this line\n", "");

        Assert.Contains("Edited", result);
        Assert.Equal("keep\nkeep too\n",
            await File.ReadAllTextAsync(temp.Combine("file.txt")));
    }

    [Fact]
    public async Task Edit_RefusesAmbiguousText()
    {
        using var temp = new TempDirectory();
        await File.WriteAllTextAsync(temp.Combine("dup.txt"), "same\nsame\n");
        var tools = new WorkFileTools(temp.Path, _ => Task.FromResult(true));

        string result = await tools.EditFile("dup.txt", "same", "other");

        Assert.Contains("appears 2 times", result);
        Assert.Equal("same\nsame\n",
            await File.ReadAllTextAsync(temp.Combine("dup.txt")));
    }

    [Fact]
    public async Task Edit_ReplacesEveryOccurrenceWhenAsked()
    {
        using var temp = new TempDirectory();
        await File.WriteAllTextAsync(temp.Combine("dup.txt"), "same\nsame\n");
        var tools = new WorkFileTools(temp.Path, _ => Task.FromResult(true));

        string result = await tools.EditFile("dup.txt", "same", "other", replaceAll: true);

        Assert.Contains("2 replacements", result);
        Assert.Equal("other\nother\n",
            await File.ReadAllTextAsync(temp.Combine("dup.txt")));
    }

    [Fact]
    public async Task Edit_MatchesLfSnippetsInACrlfFile()
    {
        using var temp = new TempDirectory();
        await File.WriteAllTextAsync(temp.Combine("win.txt"), "alpha\r\nbeta\r\ngamma\r\n");
        var tools = new WorkFileTools(temp.Path, _ => Task.FromResult(true));

        string result = await tools.EditFile("win.txt", "beta\ngamma", "BETA\nGAMMA");

        Assert.Contains("Edited", result);
        Assert.Equal("alpha\r\nBETA\r\nGAMMA\r\n",
            await File.ReadAllTextAsync(temp.Combine("win.txt")));
    }

    [Fact]
    public async Task Edit_ExplainsAMiss()
    {
        using var temp = new TempDirectory();
        await File.WriteAllTextAsync(temp.Combine("file.txt"), "alpha\n");
        var tools = new WorkFileTools(temp.Path, _ => Task.FromResult(true));

        string result = await tools.EditFile("file.txt", "missing", "x");

        Assert.Contains("was not found", result);
    }

    [Fact]
    public async Task Edit_RespectsThePermissionGate()
    {
        using var temp = new TempDirectory();
        await File.WriteAllTextAsync(temp.Combine("file.txt"), "alpha\n");
        var tools = new WorkFileTools(temp.Path,
            access => Task.FromResult(access.Category != WorkToolCategory.Write));

        string result = await tools.EditFile("file.txt", "alpha", "beta");

        Assert.Contains("Permission denied", result);
        Assert.Equal("alpha\n", await File.ReadAllTextAsync(temp.Combine("file.txt")));
    }
}













public sealed class WorkProcessToolsTests
{
    [Fact]
    public async Task Run_ReturnsOutput()
    {
        using var temp = new TempDirectory();
        var tools = new WorkProcessTools(temp.Path, [temp.Path], _ => Task.FromResult(true));

        string result = await tools.RunProcess("cmd", "/c echo hello");

        Assert.Contains("hello", result);
        Assert.Contains("Exit code 0", result);
    }

    [Fact]
    public async Task Run_IsDeniedByTheGate()
    {
        using var temp = new TempDirectory();
        var tools = new WorkProcessTools(temp.Path, [temp.Path], _ => Task.FromResult(false));

        string result = await tools.RunProcess("cmd", "/c echo hello");

        Assert.Contains("Permission denied", result);
    }

    [Fact]
    public async Task Run_ExpandsASecretAndRedactsItsValue()
    {
        using var temp = new TempDirectory();
        var secrets = new TestSecretResolver(("TOKEN", "s3cret-value"));
        var tools = new WorkProcessTools(
            temp.Path, [temp.Path], _ => Task.FromResult(true), secrets);

        string result = await tools.RunProcess("cmd", "/c echo %vault:TOKEN%");

        Assert.Contains("***", result);
        Assert.DoesNotContain("s3cret-value", result);
    }

    [Fact]
    public async Task Run_PermissionDetailShowsTheReferenceNotTheValue()
    {
        using var temp = new TempDirectory();
        var secrets = new TestSecretResolver(("TOKEN", "s3cret-value"));
        string? detail = null;
        var tools = new WorkProcessTools(
            temp.Path,
            [temp.Path],
            access =>
            {
                detail = access.Detail;
                return Task.FromResult(true);
            },
            secrets);

        await tools.RunProcess("cmd", "/c echo %vault:TOKEN%");

        Assert.NotNull(detail);
        Assert.Contains("%vault:TOKEN%", detail);
        Assert.Contains("uses secret: TOKEN", detail);
        Assert.DoesNotContain("s3cret-value", detail);
    }

    [Fact]
    public async Task Run_RefusesAMissingSecretWithoutStarting()
    {
        using var temp = new TempDirectory();
        var tools = new WorkProcessTools(
            temp.Path, [temp.Path], _ => Task.FromResult(true), new TestSecretResolver());

        string result = await tools.RunProcess("cmd", "/c echo %vault:MISSING%");

        Assert.Contains("MISSING", result);
        Assert.Contains("not in the Vault", result);
        Assert.DoesNotContain("Exit code", result);
    }

    [Fact]
    public async Task WorkingDirectoryOutsideTheRoot_IsRefused()
    {
        using var temp = new TempDirectory();
        var tools = new WorkProcessTools(temp.Path, [temp.Path], _ => Task.FromResult(true));

        string result = await tools.RunProcess("cmd", "/c echo hi", "../");

        Assert.Contains("outside the allowed project locations", result);
    }

    [Fact]
    public async Task RestrictedEmptyPolicy_RefusesEveryProgram()
    {
        using var temp = new TempDirectory();
        var policy = new CommandPolicy([], temp.Path);
        var tools = new WorkProcessTools(
            temp.Path, [temp.Path], _ => Task.FromResult(true), policy: policy);

        string result = await tools.RunProcess("cmd", "/c echo hello");

        Assert.Contains("No commands are allowed", result);
        Assert.DoesNotContain("hello", result);
    }

    [Fact]
    public async Task RestrictedPolicy_RefusesAnUnlistedProgram()
    {
        using var temp = new TempDirectory();
        var policy = new CommandPolicy(
            [new AllowedCommand { Name = "dotnet", Executable = "dotnet" }],
            temp.Path);
        var tools = new WorkProcessTools(
            temp.Path, [temp.Path], _ => Task.FromResult(true), policy: policy);

        string result = await tools.RunProcess("cmd", "/c echo hello");

        Assert.Contains("not in the allowed list", result);
    }

    [Fact]
    public async Task WorkingDirectory_DefaultsToTheSessionDirectory()
    {
        using var temp = new TempDirectory();
        string sub = temp.Combine("sub");
        Directory.CreateDirectory(sub);
        var tools = new WorkProcessTools(
            temp.Path,
            [temp.Path],
            _ => Task.FromResult(true),
            currentDirectory: () => sub);

        string result = await tools.RunProcess("cmd", "/c cd");

        Assert.Contains(sub, result);
    }
}
