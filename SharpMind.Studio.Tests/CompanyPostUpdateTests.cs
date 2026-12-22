using Microsoft.Extensions.DependencyInjection;
using SharpMind.Studio.Core.Company;
using SharpMind.Studio.Core.Storage;
using SharpMind.Studio.Services.Company;
using Xunit;

namespace SharpMind.Studio.Tests;

[Collection("studio-paths")]
public sealed class CompanyPostUpdateTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public CompanyPostUpdateTests() => StudioPaths.UseRoot(_temp.Path);

    public void Dispose() => _temp.Dispose();

    [Fact]
    public async Task PlanPostUpdate_CreatesFocusedTasksAndReusesFolder()
    {
        CompanyStore store = CompanyWorkspaces.CreateFromTemplate(
            CompanyTemplates.EntertainmentGame());
        var source = new CompanyRun
        {
            CompanyId = store.Load().Id,
            Directive = "Create a wireframe space racer.",
            Phase = CompanyPhase.Completed,
            Cycle = 1,
            LockedConcept = "STARLACE - thread the rings.",
            ArtifactPaths = ["Artifacts/source/prototype/index.html"],
        };

        string prototypeDir = Path.Combine(store.Root, "Artifacts", "source", "prototype");
        Directory.CreateDirectory(prototypeDir);
        File.WriteAllText(
            Path.Combine(prototypeDir, "index.html"),
            "<!doctype html><html><head><title>STARLACE</title></head><body></body></html>");
        new CompanyRunStore(store.Root).Save(source);

        var services = new ServiceCollection();
        services.AddSingleton<ICompanyAgentInvoker>(new NoopInvoker());
        using ServiceProvider provider = services.BuildServiceProvider();
        var service = new CompanyRunService(
            provider.GetRequiredService<IServiceScopeFactory>());

        CompanyRun update = await service.PlanPostUpdateAsync(
            store, source.Id, "Make it faster and remove the tether.");

        Assert.Equal(CompanyPhase.AwaitingApproval, update.Phase);
        Assert.Equal(source.Id, update.PostUpdateOfRunId);
        Assert.Equal(source.Cycle, update.Cycle);
        Assert.Equal("starlace", update.DeliverableFolder);
        Assert.Equal(
            "starlace", CompanyRepositoryService.DeliverableFolder(store, update));
        Assert.Contains(update.Tasks, task => task.UnitId == "unit-engineering");
        Assert.Contains(update.Tasks, task => task.UnitId == "unit-qa");
        Assert.Contains(update.Messages, message => message.Subject == "Post update plan ready");
        Assert.Contains("deliverables/starlace/index.html", update.Directive);
        Assert.Equal(source.LockedConcept, update.LockedConcept);
    }

    [Fact]
    public async Task PlanPostUpdate_BeforePublishTargetsStagedBuildAndHoldsSource()
    {
        CompanyStore store = CompanyWorkspaces.CreateFromTemplate(
            CompanyTemplates.EntertainmentGame());
        string prototype = "Artifacts/source/prototype/index.html";
        Directory.CreateDirectory(
            Path.Combine(store.Root, "Artifacts", "source", "prototype"));
        File.WriteAllText(
            Path.Combine(store.Root, "Artifacts", "source", "prototype", "index.html"),
            "<!doctype html><html><head><title>KNUCKLE HEAT - SharpMind Arcade cabinet 08</title></head><body></body></html>");
        var source = new CompanyRun
        {
            CompanyId = store.Load().Id,
            Directive = "Create a brawler.",
            Phase = CompanyPhase.AwaitingDecision,
            PendingDecision = new CompanyDecision
            {
                Kind = CompanyDecisionKind.Publish,
                Subject = "Publish this cycle?",
            },
            Cycle = 1,
            LockedConcept = "KNUCKLE HEAT - one-button brawler.",
            ArtifactPaths = [prototype],
        };
        var runs = new CompanyRunStore(store.Root);
        runs.Save(source);

        var services = new ServiceCollection();
        services.AddSingleton<ICompanyAgentInvoker>(new NoopInvoker());
        using ServiceProvider provider = services.BuildServiceProvider();
        var service = new CompanyRunService(
            provider.GetRequiredService<IServiceScopeFactory>());

        CompanyRun update = await service.PlanPostUpdateAsync(
            store, source.Id, "Rename the hero to Jansen.");

        Assert.Equal(CompanyPhase.AwaitingApproval, update.Phase);
        Assert.Equal(source.Id, update.PostUpdateOfRunId);
        Assert.Equal("knuckle-heat-sharpmind-arcade-cabinet-08", update.DeliverableFolder);
        Assert.Contains(prototype, update.Directive);
        Assert.Contains("deliverables/knuckle-heat-sharpmind-arcade-cabinet-08/index.html", update.Directive);
        CompanyRun heldSource = runs.Load(source.Id)!;
        Assert.Equal(CompanyPhase.Completed, heldSource.Phase);
        Assert.Null(heldSource.PendingDecision);
        Assert.Contains(heldSource.Messages, message =>
            message.Subject.Contains("held the publish for changes", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void DeliverableFolder_PrefersTheStoredUpdateFolder()
    {
        CompanyStore store = CompanyWorkspaces.CreateFromTemplate(
            CompanyTemplates.EntertainmentGame());
        var run = new CompanyRun { Cycle = 4, DeliverableFolder = "starlace" };

        Assert.Equal(
            "starlace", CompanyRepositoryService.DeliverableFolder(store, run));
    }

    private sealed class NoopInvoker : ICompanyAgentInvoker
    {
        public Task<string> RunAsync(
            CompanyAgentRequest request,
            CancellationToken cancellationToken = default) =>
            Task.FromResult("ok");
    }
}
