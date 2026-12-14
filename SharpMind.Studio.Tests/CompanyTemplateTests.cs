using SharpMind.Studio.Core.Agents;
using SharpMind.Studio.Core.Company;
using SharpMind.Studio.Core.Storage;
using SharpMind.Studio.Services.Company;
using Xunit;

namespace SharpMind.Studio.Tests;

[Collection("studio-paths")]
public sealed class CompanyTemplateTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public CompanyTemplateTests()
    {
        StudioPaths.UseRoot(_temp.Path);
    }

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void Samples_DefaultAgentsToInherit()
    {
        foreach (CompanyTemplates.Template sample in CompanyTemplates.All)
        {
            Assert.NotEmpty(sample.Agents.Agents);
            Assert.All(sample.Agents.Agents, agent =>
                Assert.Single(agent.ModelChain));
            Assert.All(sample.Agents.Agents, agent =>
                Assert.Equal(AgentModelKind.Inherit, agent.ModelChain[0].Kind));
            Assert.Empty(CompanyGraph.Validate(sample.Document));
        }
    }

    [Fact]
    public void SaveAndImport_RemapsIdsAndKeepsTheHandbook()
    {
        CompanyTemplates.Template sample = CompanyTemplates.EntertainmentGame();
        var store = new CompanyTemplateStore();
        CompanyTemplateDocument saved = store.Save(CompanyTemplateStore.FromCompany(
            sample.Document,
            sample.Agents,
            "# Handbook\n\nKeep it small.",
            "My game company",
            "Reusable game company"));

        CompanyTemplateDocument? loaded = store.Load(saved.Id);
        Assert.NotNull(loaded);
        Assert.Contains("Keep it small", loaded.Handbook);
        Assert.Single(store.List());

        CompanyStore company = CompanyTemplateImporter.CreateCompany(loaded!);
        CompanyDocument document = company.Load();
        StudioAgentsDocument agents = company.Agents.Load();

        Assert.Empty(CompanyGraph.Validate(document));
        Assert.Equal(saved.Name, document.Name);
        Assert.Contains("Keep it small", File.ReadAllText(company.HandbookPath));
        Assert.Equal(saved.Units.Count, document.Units.Count);
        Assert.Equal(saved.Roles.Count, document.Roles.Count);
        Assert.Equal(saved.Agents.Count, agents.Agents.Count);

        // Fresh ids everywhere, but the same graph shape.
        Assert.DoesNotContain(document.Units, unit => saved.Units.Any(old => old.Id == unit.Id));
        Assert.DoesNotContain(document.Roles, role => saved.Roles.Any(old => old.Id == role.Id));
        Assert.DoesNotContain(agents.Agents, agent => saved.Agents.Any(old => old.Id == agent.Id));
    }

    [Fact]
    public void PersonalTemplates_KeepTheModelChoice()
    {
        var agent = new StudioAgentDefinition
        {
            Id = "agent-1",
            Name = "Coder",
            Description = "Writes code",
            ModelChain =
            [
                new AgentModelChoice
                {
                    Kind = AgentModelKind.Remote,
                    ProviderId = "opencode-go",
                    Model = "deepseek-v4.1-flash",
                },
                new AgentModelChoice { Kind = AgentModelKind.Inherit },
            ],
        };
        var document = new CompanyDocument
        {
            Name = "Personal",
            ExecutiveRoleId = "role-1",
            Units = [new CompanyUnit { Id = "unit-1", Name = "Team" }],
            Roles =
            [
                new CompanyRole
                {
                    Id = "role-1",
                    AgentId = "agent-1",
                    Title = "Coder",
                    UnitId = "unit-1",
                },
            ],
        };

        var store = new CompanyTemplateStore();
        CompanyTemplateDocument saved = store.Save(CompanyTemplateStore.FromCompany(
            document,
            new StudioAgentsDocument { Agents = [agent] },
            "handbook",
            "Personal template",
            "Mine"));

        CompanyStore company = CompanyTemplateImporter.CreateCompany(saved);
        StudioAgentDefinition imported = Assert.Single(company.Agents.Load().Agents);

        Assert.Equal(AgentModelKind.Remote, imported.ModelChain[0].Kind);
        Assert.Equal("opencode-go", imported.ModelChain[0].ProviderId);
        Assert.Equal("deepseek-v4.1-flash", imported.ModelChain[0].Model);
    }

    [Fact]
    public void Delete_RemovesTheTemplateFile()
    {
        var store = new CompanyTemplateStore();
        CompanyTemplateDocument saved = store.Save(new CompanyTemplateDocument
        {
            Name = "Delete me",
            Description = "Temporary",
        });

        Assert.True(store.Delete(saved.Id));
        Assert.Empty(store.List());
        Assert.False(store.Delete(saved.Id));
    }

    [Theory]
    [InlineData("remote", "Studio Remote")]
    [InlineData("starter", "Studio Starter")]
    [InlineData("standard", "Studio Standard")]
    [InlineData("pro", "Studio Pro")]
    public void Plan_codes_have_customer_labels_and_allow_templates(string tier, string label)
    {
        var entitlement = new CompanyEntitlement(10, 0, tier, true);

        Assert.Equal(label, entitlement.TierLabel);
        Assert.True(entitlement.CanUsePersonalTemplates);
    }

    [Fact]
    public void Entitlement_MatchesTheOfflineFreeStarterAndInternalMatrix()
    {
        var offline = new CompanyEntitlement(1, 0, "free", false);
        Assert.True(offline.CanUse);
        Assert.True(offline.CanCreate);
        Assert.False(offline.CanUseSamples);
        Assert.False(offline.CanUsePersonalTemplates);

        var free = new CompanyEntitlement(3, 0, "free", true);
        Assert.True(free.CanUseSamples);
        Assert.False(free.CanUsePersonalTemplates);
        Assert.True(free.CanCreate);

        var starter = new CompanyEntitlement(10, 0, "paid", true);
        Assert.True(starter.CanUseSamples);
        Assert.True(starter.CanUsePersonalTemplates);
        Assert.True(starter.CanCreate);
        Assert.Equal("Studio Remote", starter.TierLabel);

        var internalAccount = new CompanyEntitlement(-1, 9, "internal", true);
        Assert.True(internalAccount.Unlimited);
        Assert.True(internalAccount.CanCreate);
        Assert.True(internalAccount.CanUsePersonalTemplates);

        var full = new CompanyEntitlement(1, 1, "free", false);
        Assert.False(full.CanCreate);
    }
}
