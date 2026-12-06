using Microsoft.Extensions.DependencyInjection;
using SharpMind.Studio.Core.Company;
using SharpMind.Studio.Core.Storage;
using SharpMind.Studio.Services.Company;
using Xunit;

namespace SharpMind.Studio.Tests;

[Collection("studio-paths")]
public sealed class CompanyRunTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public CompanyRunTests()
    {
        StudioPaths.UseRoot(_temp.Path);
    }

    public void Dispose() => _temp.Dispose();

    [Fact]
    public async Task Plan_And_Execute_ProduceTheExpectedArtifacts()
    {
        CompanyStore store = CompanyWorkspaces.CreateFromTemplate(
            CompanyTemplates.EntertainmentGame());
        var invoker = new FakeInvoker();
        var services = new ServiceCollection();
        services.AddSingleton<ICompanyAgentInvoker>(invoker);
        using ServiceProvider provider = services.BuildServiceProvider();
        var service = new CompanyRunService(
            provider.GetRequiredService<IServiceScopeFactory>());

        CompanyRun planned = await service.PlanAsync(store, "Design a tiny 2D game.");
        Assert.Equal(CompanyPhase.AwaitingApproval, planned.Phase);
        Assert.Equal(5, planned.Tasks.Count);
        Assert.Contains(planned.Messages, message => message.Subject.Contains("Plan ready"));

        CompanyRun completed = await service.ExecuteAsync(store, planned.Id);
        Assert.Equal(CompanyPhase.Completed, completed.Phase);
        Assert.All(completed.Tasks, task => Assert.Equal(CompanyTaskStatus.Done, task.Status));
        Assert.Contains($"Artifacts/{planned.Id}/prototype/index.html", completed.ArtifactPaths);
        Assert.Contains($"Artifacts/{planned.Id}/exec-report.md", completed.ArtifactPaths);
        Assert.True(File.Exists(Path.Combine(
            store.Root, "Artifacts", planned.Id, "prototype", "index.html")));
        Assert.True(File.Exists(Path.Combine(
            store.Root, "Artifacts", planned.Id, "exec-report.md")));
        Assert.False(store.Load().RequireCeoPlanApproval);

        // The file tools are the only write path; the fake returns HTML for the
        // gameplay role, and the orchestrator stores it.
        string html = await File.ReadAllTextAsync(Path.Combine(
            store.Root, "Artifacts", planned.Id, "prototype", "index.html"));
        Assert.Contains("<canvas", html);
    }

    [Fact]
    public async Task Reject_ReplansTheSameRunWithFeedback()
    {
        CompanyStore store = CompanyWorkspaces.CreateFromTemplate(
            CompanyTemplates.EntertainmentGame());
        var services = new ServiceCollection();
        services.AddSingleton<ICompanyAgentInvoker>(new FakeInvoker());
        using ServiceProvider provider = services.BuildServiceProvider();
        var service = new CompanyRunService(
            provider.GetRequiredService<IServiceScopeFactory>());

        CompanyRun planned = await service.PlanAsync(store, "Design a tiny 2D game.");
        CompanyRun revised = await service.RejectAsync(
            store, planned.Id, "The scope is too large. Make the prototype smaller.");

        Assert.Equal(planned.Id, revised.Id);
        Assert.Equal(CompanyPhase.AwaitingApproval, revised.Phase);
        Assert.Contains("too large", revised.PlanFeedback);
        Assert.Contains(revised.Messages, message =>
            message.Subject.Contains("rejected", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(revised.Messages, message =>
            message.Subject.Contains("Revised plan", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Reject_CanTargetOneUnit()
    {
        CompanyStore store = CompanyWorkspaces.CreateFromTemplate(
            CompanyTemplates.EntertainmentGame());
        var services = new ServiceCollection();
        services.AddSingleton<ICompanyAgentInvoker>(new FakeInvoker());
        using ServiceProvider provider = services.BuildServiceProvider();
        var service = new CompanyRunService(
            provider.GetRequiredService<IServiceScopeFactory>());

        CompanyRun planned = await service.PlanAsync(store, "Design a tiny 2D game.");
        CompanyRun revised = await service.RejectAsync(
            store, planned.Id, "Make the prototype even smaller.", "unit-engineering");

        Assert.Equal(CompanyPhase.AwaitingApproval, revised.Phase);
        Assert.Contains("unit-engineering", revised.UnitFeedback.Keys);
        Assert.Contains(revised.Messages, message =>
            message.Subject.Contains("Engineering", StringComparison.OrdinalIgnoreCase)
            && message.Subject.Contains("rejected", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Plan_WithAnEmptyEaAnswerStillProducesASummary()
    {
        CompanyStore store = CompanyWorkspaces.CreateFromTemplate(
            CompanyTemplates.EntertainmentGame());
        var invoker = new FakeInvoker { EmptyPlanSummary = true };
        var services = new ServiceCollection();
        services.AddSingleton<ICompanyAgentInvoker>(invoker);
        using ServiceProvider provider = services.BuildServiceProvider();
        var service = new CompanyRunService(
            provider.GetRequiredService<IServiceScopeFactory>());

        CompanyRun planned = await service.PlanAsync(store, "Design a tiny 2D game.");

        CompanyMessage message = Assert.Single(planned.Messages.Where(message =>
            message.Subject.Contains("Plan ready", StringComparison.OrdinalIgnoreCase)));
        Assert.Contains("consolidated plan", message.Body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task NextCycle_ReceivesThePreviousReport()
    {
        CompanyStore store = CompanyWorkspaces.CreateFromTemplate(
            CompanyTemplates.EntertainmentGame());
        var invoker = new FakeInvoker();
        var services = new ServiceCollection();
        services.AddSingleton<ICompanyAgentInvoker>(invoker);
        using ServiceProvider provider = services.BuildServiceProvider();
        var service = new CompanyRunService(
            provider.GetRequiredService<IServiceScopeFactory>());

        CompanyRun first = await service.PlanAsync(store, "Design a tiny 2D game.");
        first = await service.ExecuteAsync(store, first.Id);
        Assert.Equal(CompanyPhase.Completed, first.Phase);

        invoker.Prompts.Clear();
        CompanyRun next = await service.PlanAsync(
            store, "Review the previous cycle and plan the next one.", first.Id);

        Assert.Equal(2, next.Cycle);
        Assert.Equal(first.Id, next.PreviousRunId);
        Assert.Contains(invoker.Prompts, prompt =>
            prompt.Contains("Previous cycle result", StringComparison.OrdinalIgnoreCase));
    }

    private sealed class FakeInvoker : ICompanyAgentInvoker
    {
        public bool EmptyPlanSummary { get; init; }
        public List<string> Prompts { get; } = [];

        public Task<string> RunAsync(
            CompanyAgentRequest request,
            CancellationToken cancellationToken = default)
        {
            Prompts.Add(request.Task);
            if (request.Task.Contains("Planning round", StringComparison.OrdinalIgnoreCase))
                return Task.FromResult($"{request.Role.Title} unit plan draft.");

            if (request.Task.Contains("consolidated plan", StringComparison.OrdinalIgnoreCase))
            {
                return Task.FromResult(EmptyPlanSummary
                    ? "Role 'Executive Assistant' produced no text."
                    : "Plan ready. One risk: scope.");
            }

            if (request.Task.Contains("executive report", StringComparison.OrdinalIgnoreCase))
                return Task.FromResult("Executive report with artifact paths.");

            if (request.Task.Contains("Consolidate the team's work", StringComparison.OrdinalIgnoreCase))
                return Task.FromResult($"{request.Unit?.Name} summary.");

            if (request.Role.Id == "role-gameplay")
                return Task.FromResult(
                    "<!doctype html><html><body><canvas id=\"game\"></canvas></body></html>");

            return Task.FromResult($"# {request.Role.Title}\n\nDeliverable for {request.Unit?.Name}.");
        }
    }
}
