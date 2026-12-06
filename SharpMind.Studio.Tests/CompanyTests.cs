using SharpMind.Studio.Core.Agents;
using SharpMind.Studio.Core.Company;
using SharpMind.Studio.Core.Storage;
using SharpMind.Studio.Services.Company;
using Xunit;

namespace SharpMind.Studio.Tests;

[Collection("studio-paths")]
public sealed class CompanyTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public CompanyTests()
    {
        StudioPaths.UseRoot(_temp.Path);
    }

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void Create_SavesAndListsAClankCompany()
    {
        CompanyStore store = CompanyWorkspaces.Create("Blank Co", "Do one small thing.");

        CompanyDocument loaded = store.Load();
        Assert.Equal("Blank Co", loaded.Name);
        Assert.Equal("Do one small thing.", loaded.Mission);
        Assert.True(File.Exists(store.Path));
        Assert.True(Directory.Exists(store.Artifacts));

        CompanySummary summary = Assert.Single(CompanyWorkspaces.List());
        Assert.Equal("Blank Co", summary.Name);
    }

    [Fact]
    public void Template_HasAValidEditableOrg()
    {
        CompanyTemplates.Template template = CompanyTemplates.EntertainmentGame();
        CompanyStore store = CompanyWorkspaces.CreateFromTemplate(template);

        CompanyDocument loaded = store.Load();
        Assert.Empty(CompanyGraph.Validate(loaded));
        Assert.Equal("role-ea", loaded.ExecutiveRoleId);
        Assert.Equal(6, loaded.Units.Count);
        Assert.Equal(12, loaded.Roles.Count);
        Assert.Equal(0m, loaded.Budget.SpendLimit);
        Assert.True(loaded.RequireCeoPlanApproval);
        Assert.False(loaded.External.AnyAllowed);

        StudioAgentsDocument agents = store.Agents.Load();
        Assert.Equal(12, agents.Agents.Count);
        Assert.All(agents.Agents, agent =>
            Assert.Contains(agent.ModelChain, choice =>
                choice.Kind == AgentModelKind.Remote
                && choice.ProviderId == "opencode-go"
                && choice.Model == "deepseek-v4.1-flash"));
    }

    [Fact]
    public void Graph_EnforcesReportingLines()
    {
        CompanyStore store = CompanyWorkspaces.CreateFromTemplate(
            CompanyTemplates.EntertainmentGame());
        CompanyDocument company = store.Load();

        // A member reaches its manager and the EA.
        Assert.True(CompanyGraph.CanCommunicate(company, "role-concept", "role-ideation-lead"));
        Assert.True(CompanyGraph.CanCommunicate(company, "role-concept", "role-ea"));

        // The manager reaches the member and the EA.
        Assert.True(CompanyGraph.CanCommunicate(company, "role-ideation-lead", "role-concept"));
        Assert.True(CompanyGraph.CanCommunicate(company, "role-ideation-lead", "role-ea"));

        // The EA reaches anyone.
        Assert.True(CompanyGraph.CanCommunicate(company, "role-ea", "role-gameplay"));

        // The CEO (null sender) reaches anyone.
        Assert.True(CompanyGraph.CanCommunicate(company, null, "role-gameplay"));

        // Two members in different teams do not talk directly.
        Assert.False(CompanyGraph.CanCommunicate(company, "role-concept", "role-ux"));
        Assert.False(CompanyGraph.CanCommunicate(company, "role-ux", "role-gameplay"));
    }

    [Fact]
    public void Graph_RejectsACycle()
    {
        CompanyStore store = CompanyWorkspaces.Create("Cycle Co");
        CompanyDocument company = store.Load() with
        {
            Units =
            [
                new CompanyUnit { Id = "u1", ParentUnitId = "u2" },
                new CompanyUnit { Id = "u2", ParentUnitId = "u1" },
            ],
            Roles =
            [
                new CompanyRole { Id = "r1", AgentId = "a1", UnitId = "u1", ReportsToRoleId = "r2" },
                new CompanyRole { Id = "r2", AgentId = "a2", UnitId = "u1", ReportsToRoleId = "r1" },
            ],
            ExecutiveRoleId = "r1",
        };

        IReadOnlyList<string> errors = CompanyGraph.Validate(company);

        Assert.Contains(errors, error => error.Contains("reporting lines"));
        Assert.Contains(errors, error => error.Contains("unit tree"));
    }

    [Fact]
    public void Artifacts_StayInsideTheCompanyWorkspace()
    {
        CompanyStore store = CompanyWorkspaces.Create("Artifact Co");
        string inside = CompanyArtifacts.Resolve(store, "Artifacts/prototype/index.html");
        Assert.StartsWith(store.Artifacts, inside, StringComparison.OrdinalIgnoreCase);

        Assert.Throws<UnauthorizedAccessException>(() =>
            CompanyArtifacts.Resolve(store, "../outside.txt"));
    }

    [Fact]
    public void RunStore_RoundTripsTheTimeline()
    {
        CompanyStore store = CompanyWorkspaces.Create("Run Co");
        var runs = new CompanyRunStore(store.Root);
        var run = new CompanyRun
        {
            CompanyId = store.Load().Id,
            Directive = "Make a game.",
            Phase = CompanyPhase.PlanReady,
            Messages =
            [
                new CompanyMessage
                {
                    Kind = CompanyMessageKind.Report,
                    Subject = "Concept ready",
                    Body = "Three concepts.",
                },
                new CompanyMessage
                {
                    Kind = CompanyMessageKind.Task,
                    Subject = "Internal task",
                },
            ],
        };

        runs.Save(run);
        CompanyRun? loaded = new CompanyRunStore(store.Root).Load(run.Id);

        Assert.NotNull(loaded);
        Assert.Equal(CompanyPhase.PlanReady, loaded.Phase);
        Assert.Equal(2, loaded.Messages.Count);
        Assert.Single(loaded.VisibleMessages(showAll: false));
        Assert.Equal(2, loaded.VisibleMessages(showAll: true).Count);
        Assert.Single(runs.List());
    }
}
