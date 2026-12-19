using SharpMind.Studio.Core.Agents;
using SharpMind.Studio.Core.Company;
using SharpMind.Studio.Core.Storage;
using SharpMind.Studio.Services.Company;
using Xunit;

namespace SharpMind.Studio.Tests;

[Collection("studio-paths")]
public sealed class CompanyBuilderTests
{
    [Fact]
    public void Parse_ReadsFencedJsonWithSnakeCaseAliases()
    {
        const string raw = """
            Here is the draft:
            ```json
            {
              "summary": "Drafted a small game studio.",
              "name": "Pocket Arcade Studio",
              "mission": "Make small retro arcade games.",
              "example_directive": "Build one playable arcade game.",
              "standing_instructions": "# Handbook\nKeep scope small.",
              "units": [
                { "name": "Design", "mission": "Shape the game.", "manager_agent": "Design Lead" }
              ],
              "agents": [
                {
                  "name": "Studio Director",
                  "title": "Executive Assistant",
                  "specialty": "Planning",
                  "rules": "Plan the work.",
                  "unit": "Executive",
                  "executive": true
                },
                {
                  "name": "Design Lead",
                  "title": "Game Designer",
                  "rules": "Design the loop.",
                  "unit": "Design",
                  "reports_to": "Studio Director"
                }
              ]
            }
            ```
            """;

        bool parsed = CompanyBuilder.TryParse(raw, out CompanyBuilderSuggestion? suggestion, out string? error);

        Assert.True(parsed, error);
        Assert.NotNull(suggestion);
        Assert.Equal("Drafted a small game studio.", suggestion!.Summary);
        Assert.Equal("Pocket Arcade Studio", suggestion.Name);
        Assert.Equal("Make small retro arcade games.", suggestion.Mission);
        Assert.Equal("Build one playable arcade game.", suggestion.ExampleDirective);
        Assert.Contains("Keep scope small", suggestion.Handbook);
        CompanyBuilderUnit unit = Assert.Single(suggestion.Units);
        Assert.Equal("Design Lead", unit.ManagerAgent);
        Assert.Equal(2, suggestion.Agents.Count);
        Assert.True(suggestion.Agents[0].Executive);
        Assert.Equal("Studio Director", suggestion.Agents[1].ReportsTo);
    }

    [Fact]
    public void ListFolder_FindsAgentWrittenFilesUnderARun()
    {
        string root = Path.Combine(
            Path.GetTempPath(), "sharpmind-artifacts-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            StudioPaths.UseRoot(root);
            CompanyStore store = CompanyWorkspaces.Create("Artifact Co");
            string file = Path.Combine(
                store.Root, "Artifacts", "run-1", "unit-1", "app", "calculator.html");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, "<!doctype html>");

            IReadOnlyList<string> files = CompanyArtifacts.ListFolder(store, "Artifacts/run-1");

            Assert.Equal(["Artifacts/run-1/unit-1/app/calculator.html"], files.ToArray());
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public void Parse_RejectsRepliesWithoutACompanyObject()
    {
        Assert.False(CompanyBuilder.TryParse("No changes needed.", out _, out string? error));
        Assert.NotNull(error);
    }

    [Fact]
    public void Apply_FromBlankBuildsAValidOrgAndUsesTheDefaultModel()
    {
        var company = new CompanyDocument { Id = "company-1", Name = "New company" };
        var agents = new StudioAgentsDocument();
        var defaultModel = new AgentModelChoice
        {
            Kind = AgentModelKind.Local,
            Model = @"C:\Models\builder.smm",
        };
        var suggestion = new CompanyBuilderSuggestion(
            "Pocket Arcade Studio",
            "Make compact retro arcade games.",
            "Build and publish one small arcade game.",
            "# Handbook\nKeep every game small.",
            [new CompanyBuilderUnit("Design", "Shape the game.", "Design Lead")],
            [
                new CompanyBuilderAgent(
                    "Studio Director", "Executive Assistant", "Planning",
                    "Plan the work.", "Executive", Executive: true),
                new CompanyBuilderAgent(
                    "Design Lead", "Game Designer", "Design",
                    "Design the loop.", "Design", ReportsTo: "Studio Director"),
                new CompanyBuilderAgent(
                    "Engineer", "Gameplay Programmer", "Code",
                    "Build the prototype.", "Engineering"),
            ],
            "Drafted a studio.");

        CompanyBuilderResult applied = CompanyBuilder.Apply(
            company, agents, "# Old handbook", suggestion, defaultModel);

        CompanyDocument built = applied.Company;
        Assert.Empty(CompanyGraph.Validate(built));
        Assert.Equal("Pocket Arcade Studio", built.Name);
        Assert.Equal("Make compact retro arcade games.", built.Mission);
        Assert.Equal("Build and publish one small arcade game.", built.ExampleDirective);
        Assert.Equal("# Handbook\nKeep every game small.", applied.Handbook);
        Assert.Equal(3, applied.Agents.Agents.Count);
        Assert.Equal(3, built.Roles.Count);
        Assert.Equal(3, built.Units.Count);
        Assert.Contains(built.Units, unit => unit.Name == "Executive");
        Assert.Contains(built.Units, unit => unit.Name == "Design" && unit.ManagerRoleId is not null);
        Assert.Contains(built.Units, unit => unit.Name == "Engineering" && unit.ManagerRoleId is not null);

        CompanyRole? executive = built.ExecutiveRole;
        Assert.NotNull(executive);
        Assert.Null(executive!.ReportsToRoleId);
        Assert.All(
            applied.Agents.Agents,
            agent =>
            {
                Assert.Equal(defaultModel.Kind, agent.ModelChain[0].Kind);
                Assert.Equal(defaultModel.Model, agent.ModelChain[0].Model);
            });
        Assert.All(
            built.Roles.Where(role => role.Id != executive.Id),
            role => Assert.Equal(executive.Id, role.ReportsToRoleId));
    }

    [Fact]
    public void Apply_AmendsAnExistingDraftWithoutDuplicatingAgentsOrUnits()
    {
        var company = new CompanyDocument { Id = "company-1", Name = "New company" };
        var agents = new StudioAgentsDocument();
        var first = new CompanyBuilderSuggestion(
            null, "Make small games.", "Build a game.", "# First handbook",
            [new CompanyBuilderUnit("Design", "Design it.", "Design Lead")],
            [
                new CompanyBuilderAgent(
                    "Studio Director", "Executive Assistant", "Planning",
                    "Plan the work.", "Executive", Executive: true),
                new CompanyBuilderAgent(
                    "Design Lead", "Game Designer", "Design",
                    "Design the loop.", "Design"),
            ]);
        CompanyBuilderResult once = CompanyBuilder.Apply(company, agents, "", first);

        var amendment = new CompanyBuilderSuggestion(
            null,
            "Make small retro arcade games for browsers.",
            "Build one arcade game this cycle.",
            "# Second handbook\nKeep it tiny.",
            [new CompanyBuilderUnit("Design", "Shape the retro game.", "Design Lead")],
            [
                new CompanyBuilderAgent(
                    "Design Lead", "Game Designer", "Design",
                    "Design a tiny retro loop.", "Design", ReportsTo: "Studio Director"),
                new CompanyBuilderAgent(
                    "QA Lead", "QA and Playtest Manager", "Review",
                    "Test the build.", "QA"),
            ]);
        CompanyBuilderResult twice = CompanyBuilder.Apply(
            once.Company, once.Agents, once.Handbook, amendment);

        Assert.Empty(CompanyGraph.Validate(twice.Company));
        Assert.Equal(3, twice.Agents.Agents.Count);
        Assert.Equal(3, twice.Company.Roles.Count);
        Assert.Equal(3, twice.Company.Units.Count);
        Assert.Equal("Make small retro arcade games for browsers.", twice.Company.Mission);
        Assert.Equal("# Second handbook\nKeep it tiny.", twice.Handbook);
        Assert.Contains(
            twice.Agents.Agents,
            agent => agent.Name == "Design Lead" && agent.Rules.Contains("tiny retro loop"));
        Assert.Contains(
            twice.Company.Units,
            unit => unit.Name == "QA" && unit.ManagerRoleId is not null);
    }
}
