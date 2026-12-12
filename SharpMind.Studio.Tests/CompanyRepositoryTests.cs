using System.ComponentModel;
using System.Diagnostics;
using SharpMind.Studio.Core.Company;
using SharpMind.Studio.Core.Storage;
using SharpMind.Studio.Services.Company;
using Xunit;

namespace SharpMind.Studio.Tests;

[Collection("studio-paths")]
public sealed class CompanyRepositoryTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public CompanyRepositoryTests()
    {
        StudioPaths.UseRoot(_temp.Path);
    }

    public void Dispose() => _temp.Dispose();

    [Theory]
    [InlineData("https://github.com/example/games.git")]
    [InlineData("ssh://git@github.com/example/games.git")]
    [InlineData("git@github.com:example/games.git")]
    public void SafeUrl_AcceptsGitRemotes(string url)
    {
        Assert.True(CompanyRepositoryService.IsSafeUrl(url));
    }

    [Theory]
    [InlineData("")]
    [InlineData("javascript:alert(1)")]
    [InlineData("https://example.com/games.git\nrm -rf /")]
    [InlineData("-u")]
    public void SafeUrl_RejectsUnsafeValues(string url)
    {
        Assert.False(CompanyRepositoryService.IsSafeUrl(url));
    }

    [Theory]
    [InlineData("main")]
    [InlineData("release/1.1.4")]
    [InlineData("feature/company-mode")]
    public void Branch_AcceptsNormalNames(string branch)
    {
        Assert.True(CompanyRepositoryService.IsValidBranch(branch));
    }

    [Fact]
    public void Branch_BlankMeansTheRepositoryDefault()
    {
        Assert.True(CompanyRepositoryService.IsValidBranch(""));
    }

    [Theory]
    [InlineData("-main")]
    [InlineData("a..b")]
    [InlineData("a b")]
    [InlineData("a\\b")]
    [InlineData("a//b")]
    public void Branch_RejectsUnsafeNames(string branch)
    {
        Assert.False(CompanyRepositoryService.IsValidBranch(branch));
    }

    [Fact]
    public void Slug_UsesTheLockedConceptThenTheDirective()
    {
        var locked = new CompanyRun
        {
            Cycle = 1,
            LockedConcept = "## NEON DRIFT\nA neon arcade game.",
            Directive = "Something else",
        };
        Assert.Equal("neon-drift", CompanyRepositoryService.Slug(locked));

        var fallback = new CompanyRun { Cycle = 3, Directive = "  !!!  " };
        Assert.Equal("game-cycle-3", CompanyRepositoryService.Slug(fallback));
    }

    [Fact]
    public void IsConfigured_RequiresEnabledAndAUrl()
    {
        Assert.False(new CompanyRepository().IsConfigured);
        Assert.False(new CompanyRepository
        {
            Enabled = true,
            Url = "",
        }.IsConfigured);
        Assert.True(new CompanyRepository
        {
            Enabled = true,
            Url = "https://example.com/games.git",
        }.IsConfigured);
    }

    [Fact]
    public async Task Publish_StagesTheGameAndPushesToTheRemote()
    {
        if (!GitAvailable()) return;

        string origin = Path.Combine(_temp.Path, "origin.git");
        Assert.True(Git(_temp.Path, "init", "--bare", "--initial-branch=main", origin).Ok);

        CompanyStore store = CompanyWorkspaces.CreateFromTemplate(
            CompanyTemplates.EntertainmentGame());
        CompanyDocument company = store.Load() with
        {
            Repository = store.Load().Repository with
            {
                Enabled = true,
                Url = origin,
            },
        };
        store.Save(company);

        var repositoryService = new CompanyRepositoryService();
        CompanyRepositoryResult connected = await repositoryService.ConnectAsync(
            store, company.Repository);
        Assert.True(connected.Ok, connected.Message);

        var run = new CompanyRun
        {
            CompanyId = company.Id,
            Cycle = 1,
            Directive = "Build a retro arcade game.",
            LockedConcept = "NEON DRIFT\nA neon arcade game.",
        };
        string prototype = $"Artifacts/{run.Id}/prototype/index.html";
        string report = $"Artifacts/{run.Id}/exec-report.md";
        CompanyArtifacts.Ensure(store, prototype, "<!doctype html><canvas></canvas>");
        CompanyArtifacts.Ensure(store, report, "# Executive report");
        run = run with { ArtifactPaths = [prototype, report] };

        CompanyRepositoryResult published = await repositoryService.PublishAsync(
            store, company, run);
        Assert.True(published.Ok, published.Message);

        string slug = CompanyRepositoryService.Slug(run);
        Assert.True(File.Exists(Path.Combine(
            store.RepositoryPath, "deliverables", slug, "index.html")));
        Assert.True(File.Exists(Path.Combine(
            store.RepositoryPath, "deliverables", slug, "REPORT.md")));
        Assert.Contains(slug, File.ReadAllText(
            Path.Combine(store.RepositoryPath, "README.md")),
            StringComparison.OrdinalIgnoreCase);

        (bool ok, string log) = Git(origin, "log", "--oneline");
        Assert.True(ok, log);
        Assert.Contains("Company cycle 1", log);

        // A post update reuses the published folder even when the new title changes.
        var update = new CompanyRun
        {
            CompanyId = company.Id,
            Cycle = run.Cycle,
            Directive = "Post update: make the game faster.",
            PostUpdateOfRunId = run.Id,
            DeliverableFolder = slug,
            LockedConcept = run.LockedConcept,
        };
        string updatePrototype = $"Artifacts/{update.Id}/prototype/index.html";
        CompanyArtifacts.Ensure(
            store,
            updatePrototype,
            "<!doctype html><title>NEON DRIFT v2</title><canvas id='updated'></canvas>");
        update = update with { ArtifactPaths = [updatePrototype] };

        CompanyRepositoryResult updated = await repositoryService.PublishAsync(
            store, company, update);
        Assert.True(updated.Ok, updated.Message);
        Assert.True(File.Exists(Path.Combine(
            store.RepositoryPath, "deliverables", slug, "index.html")));
        Assert.Contains("id='updated'", File.ReadAllText(
            Path.Combine(store.RepositoryPath, "deliverables", slug, "index.html")));

        string readmeAfterUpdate = File.ReadAllText(
            Path.Combine(store.RepositoryPath, "README.md"));
        Assert.DoesNotContain(
            "neon-drift-v2", readmeAfterUpdate, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, readmeAfterUpdate.Split("- [neon-drift]").Length - 1);
    }

    private static bool GitAvailable()
    {
        try
        {
            (bool ok, _) = Git(AppContext.BaseDirectory, "--version");
            return ok;
        }
        catch
        {
            return false;
        }
    }

    private static (bool Ok, string Output) Git(string directory, params string[] arguments)
    {
        var startInfo = new ProcessStartInfo("git")
        {
            WorkingDirectory = directory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (string argument in arguments)
            startInfo.ArgumentList.Add(argument);

        try
        {
            using Process process = Process.Start(startInfo)
                ?? throw new InvalidOperationException("git could not start.");
            string output = process.StandardOutput.ReadToEnd()
                + process.StandardError.ReadToEnd();
            process.WaitForExit();
            return (process.ExitCode == 0, output);
        }
        catch (Win32Exception ex)
        {
            return (false, ex.Message);
        }
    }
}
