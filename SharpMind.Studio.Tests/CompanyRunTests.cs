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

        CompanyRun completed = await RunToCompletionAsync(service, store, planned);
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

        CompanyRun first = await RunToCompletionAsync(
            service, store, await service.PlanAsync(store, "Design a tiny 2D game."));
        Assert.Equal(CompanyPhase.Completed, first.Phase);

        invoker.Prompts.Clear();
        CompanyRun next = await service.PlanAsync(
            store, "Review the previous cycle and plan the next one.", first.Id);

        Assert.Equal(2, next.Cycle);
        Assert.Equal(first.Id, next.PreviousRunId);
        Assert.Contains(invoker.Prompts, prompt =>
            prompt.Contains("Previous cycle result", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ExampleDirective_MatchesTheCompanyMission()
    {
        var arcade = new CompanyDocument { Mission = "Create retro arcade games." };
        var software = new CompanyDocument { Mission = "Ship software increments." };
        var custom = new CompanyDocument { Mission = "Write a novel." };

        Assert.Contains("arcade", CompanyTemplates.ExampleDirectiveFor(arcade),
            StringComparison.OrdinalIgnoreCase);
        Assert.Contains("software", CompanyTemplates.ExampleDirectiveFor(software),
            StringComparison.OrdinalIgnoreCase);
        Assert.Equal(CompanyTemplates.GenericExample,
            CompanyTemplates.ExampleDirectiveFor(custom));
        Assert.Equal("Do this.",
            CompanyTemplates.ExampleDirectiveFor(custom with
            {
                ExampleDirective = "Do this.",
            }));
    }

    [Fact]
    public async Task StartGate_WaitsForTheCeoByDefault()
    {
        CompanyStore store = CompanyWorkspaces.CreateFromTemplate(
            CompanyTemplates.EntertainmentGame());
        var invoker = new FakeInvoker();
        var service = NewService(invoker);

        CompanyRun planned = await service.PlanAsync(store, "Design a tiny 2D game.");

        Assert.Equal(CompanyPhase.AwaitingApproval, planned.Phase);
        Assert.Null(planned.PendingDecision);
        Assert.DoesNotContain(invoker.Prompts, prompt =>
            prompt.Contains("START: approve", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task EaDecides_WithAuthorityDecide_StartsWithoutTheCeo()
    {
        CompanyStore store = CompanyWorkspaces.CreateFromTemplate(
            CompanyTemplates.EntertainmentGame());
        store.Save(WithAutonomy(store.Load(),
            CompanyStartApproval.EaDecides,
            CompanyFailureHandling.AskCeo,
            CompanyAuthority.Decide,
            requiresCeoApproval: false));
        var invoker = new FakeInvoker { EaStartAnswer = "START: approve" };
        var service = NewService(invoker);

        CompanyRun run = await service.PlanAsync(store, "Design a tiny 2D game.");

        Assert.Equal(CompanyPhase.Completed, run.Phase);
        Assert.Contains(invoker.Prompts, prompt =>
            prompt.Contains("START: approve", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task EaDecides_WithAskWhenUnsure_StillWaitsForTheCeo()
    {
        CompanyStore store = CompanyWorkspaces.CreateFromTemplate(
            CompanyTemplates.EntertainmentGame());
        store.Save(WithAutonomy(store.Load(),
            CompanyStartApproval.EaDecides,
            CompanyFailureHandling.AskCeo,
            CompanyAuthority.AskWhenUnsure,
            requiresCeoApproval: false));
        var invoker = new FakeInvoker { EaStartAnswer = "START: approve" };
        var service = NewService(invoker);

        CompanyRun run = await service.PlanAsync(store, "Design a tiny 2D game.");

        Assert.Equal(CompanyPhase.AwaitingApproval, run.Phase);
        Assert.DoesNotContain(invoker.Prompts, prompt =>
            prompt.Contains("START: approve", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task UnitGate_PausesAfterTheUnitAndLocksTheConcept()
    {
        CompanyStore store = CompanyWorkspaces.CreateFromTemplate(
            CompanyTemplates.EntertainmentGame());
        var invoker = new FakeInvoker();
        var service = NewService(invoker);

        CompanyRun planned = await service.PlanAsync(store, "Design a tiny 2D game.");
        CompanyRun gated = await service.ExecuteAsync(store, planned.Id);

        Assert.Equal(CompanyPhase.AwaitingDecision, gated.Phase);
        Assert.NotNull(gated.PendingDecision);
        Assert.Equal(CompanyDecisionKind.UnitGate, gated.PendingDecision!.Kind);
        Assert.Equal("unit-ideation", gated.PendingDecision.UnitId);
        Assert.Equal("", gated.LockedConcept);
        Assert.Equal(CompanyTaskStatus.Done,
            gated.Tasks.First(task => task.UnitId == "unit-ideation").Status);

        invoker.Prompts.Clear();
        CompanyRun resumed = await service.ApproveDecisionAsync(store, gated.Id);

        Assert.Equal(CompanyPhase.Completed, resumed.Phase);
        Assert.False(string.IsNullOrWhiteSpace(resumed.LockedConcept));
        Assert.Contains(invoker.Prompts, prompt =>
            prompt.Contains("Locked concept", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task UnitGate_RejectionRerunsTheUnitWithFeedback()
    {
        CompanyStore store = CompanyWorkspaces.CreateFromTemplate(
            CompanyTemplates.EntertainmentGame());
        var invoker = new FakeInvoker();
        var service = NewService(invoker);

        CompanyRun planned = await service.PlanAsync(store, "Design a tiny 2D game.");
        CompanyRun gated = await service.ExecuteAsync(store, planned.Id);
        invoker.Prompts.Clear();

        CompanyRun rejected = await service.RejectDecisionAsync(
            store, gated.Id, "The concept is too generic. Pick something stranger.");

        Assert.True(rejected.Phase is CompanyPhase.AwaitingDecision or CompanyPhase.Completed);
        Assert.Contains("stranger", rejected.Guidance, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(invoker.Prompts, prompt =>
            prompt.Contains("stranger", StringComparison.OrdinalIgnoreCase));
        Assert.NotEqual("", rejected.Tasks.First(task => task.UnitId == "unit-ideation").Result);
    }

    [Fact]
    public async Task Failure_AsksTheCeoByDefault()
    {
        CompanyStore store = CompanyWorkspaces.CreateFromTemplate(
            CompanyTemplates.EntertainmentGame());
        var invoker = new FakeInvoker { FailRoleId = "role-concept", FailCalls = 10 };
        var service = NewService(invoker);

        CompanyRun planned = await service.PlanAsync(store, "Design a tiny 2D game.");
        CompanyRun failed = await service.ExecuteAsync(store, planned.Id);

        Assert.Equal(CompanyPhase.AwaitingDecision, failed.Phase);
        Assert.NotNull(failed.PendingDecision);
        Assert.Equal(CompanyDecisionKind.Failure, failed.PendingDecision!.Kind);
        Assert.Equal("unit-ideation", failed.PendingDecision.UnitId);

        CompanyTask task = failed.Tasks.First(task => task.UnitId == "unit-ideation");
        Assert.Equal(CompanyTaskStatus.Failed, task.Status);
        Assert.Contains("no deliverable", task.LastError, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("DECISION: ask CEO", failed.PendingDecision.Recommendation,
            StringComparison.OrdinalIgnoreCase);
        Assert.Contains(failed.Messages, message =>
            message.Subject.Contains("failure review", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Failure_EaRetriesOnceAndAppliesTheChangeNote()
    {
        CompanyStore store = CompanyWorkspaces.CreateFromTemplate(
            CompanyTemplates.EntertainmentGame());
        store.Save(WithAutonomy(store.Load(),
            CompanyStartApproval.AskCeo,
            CompanyFailureHandling.EaDecides,
            CompanyAuthority.Decide,
            requiresCeoApproval: false));
        var invoker = new FakeInvoker
        {
            FailRoleId = "role-concept",
            FailCalls = 1,
            FailureAnswer = "DECISION: retry\nCHANGE: give the concept a concrete name.",
        };
        var service = NewService(invoker);

        CompanyRun planned = await service.PlanAsync(store, "Design a tiny 2D game.");
        CompanyRun completed = await service.ExecuteAsync(store, planned.Id);

        Assert.Equal(CompanyPhase.Completed, completed.Phase);
        CompanyTask ideation = completed.Tasks.First(task => task.UnitId == "unit-ideation");
        Assert.Equal(1, ideation.Retries);
        Assert.Contains("concrete name", completed.Guidance, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(invoker.Prompts, prompt =>
            prompt.Contains("concrete name", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Failure_SecondAttemptGoesToTheCeo()
    {
        CompanyStore store = CompanyWorkspaces.CreateFromTemplate(
            CompanyTemplates.EntertainmentGame());
        store.Save(WithAutonomy(store.Load(),
            CompanyStartApproval.AskCeo,
            CompanyFailureHandling.EaDecides,
            CompanyAuthority.Decide,
            requiresCeoApproval: false));
        var invoker = new FakeInvoker
        {
            FailRoleId = "role-concept",
            FailCalls = 10,
            FailureAnswer = "DECISION: retry\nCHANGE: try again.",
        };
        var service = NewService(invoker);

        CompanyRun planned = await service.PlanAsync(store, "Design a tiny 2D game.");
        CompanyRun failed = await service.ExecuteAsync(store, planned.Id);

        Assert.Equal(CompanyPhase.AwaitingDecision, failed.Phase);
        Assert.Equal(CompanyDecisionKind.Failure, failed.PendingDecision!.Kind);
        Assert.Equal(1, failed.Tasks.First(task => task.UnitId == "unit-ideation").Retries);
    }

    [Fact]
    public async Task Interrupt_PausesAfterTheUnitAndGuidanceReachesLaterUnits()
    {
        CompanyStore store = CompanyWorkspaces.CreateFromTemplate(
            CompanyTemplates.EntertainmentGame());
        var invoker = new FakeInvoker();
        var service = NewService(invoker);

        CompanyRun planned = await service.PlanAsync(store, "Design a tiny 2D game.");
        invoker.InterruptAfterCall = () =>
            service.PauseAsync(store, planned.Id, "Keep the game very small.");

        CompanyRun paused = await service.ExecuteAsync(store, planned.Id);

        Assert.Equal(CompanyPhase.Paused, paused.Phase);
        Assert.Contains("very small", paused.Guidance, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(CompanyTaskStatus.Done,
            paused.Tasks.First(task => task.UnitId == "unit-ideation").Status);

        invoker.Prompts.Clear();
        CompanyRun completed = await RunToCompletionAsync(service, store, paused);

        Assert.Equal(CompanyPhase.Completed, completed.Phase);
        Assert.Contains(invoker.Prompts, prompt =>
            prompt.Contains("very small", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task PriorWork_FlowsIntoLaterUnits()
    {
        CompanyStore store = CompanyWorkspaces.CreateFromTemplate(
            CompanyTemplates.EntertainmentGame());
        var invoker = new FakeInvoker();
        var service = NewService(invoker);

        CompanyRun planned = await service.PlanAsync(store, "Design a tiny 2D game.");
        invoker.Prompts.Clear();
        CompanyRun completed = await RunToCompletionAsync(service, store, planned);
        Assert.Equal(CompanyPhase.Completed, completed.Phase);

        Assert.Contains(invoker.Prompts, prompt =>
            prompt.Contains("Completed units", StringComparison.OrdinalIgnoreCase)
            && prompt.Contains("unit-ideation", StringComparison.OrdinalIgnoreCase)
            && prompt.Contains("unit-design", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(invoker.Prompts, prompt =>
            prompt.Contains("Locked concept", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task AcceptanceCriteria_TravelWithThePlanAndThePrompt()
    {
        CompanyStore store = CompanyWorkspaces.CreateFromTemplate(
            CompanyTemplates.EntertainmentGame());
        var invoker = new FakeInvoker();
        var service = NewService(invoker);

        CompanyRun planned = await service.PlanAsync(store, "Design a tiny 2D game.");
        CompanyTask ideation = planned.Tasks.First(task => task.UnitId == "unit-ideation");

        Assert.False(string.IsNullOrWhiteSpace(ideation.AcceptanceCriteria));
        Assert.NotEmpty(ideation.AcceptanceChecklist);

        await service.ExecuteAsync(store, planned.Id);
        Assert.Contains(invoker.Prompts, prompt =>
            prompt.Contains("Acceptance criteria", StringComparison.OrdinalIgnoreCase)
            && prompt.Contains("core loop", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task PersonalTemplate_KeepsAutonomyAndUnitQualityFields()
    {
        CompanyStore store = CompanyWorkspaces.CreateFromTemplate(
            CompanyTemplates.EntertainmentGame());
        store.Save(WithAutonomy(store.Load(),
            CompanyStartApproval.EaDecides,
            CompanyFailureHandling.EaDecides,
            CompanyAuthority.Decide,
            requiresCeoApproval: true) with
        {
            Repository = new CompanyRepository
            {
                Enabled = true,
                Url = "https://example.com/games.git",
                Branch = "main",
                AutoPublish = true,
                LastPublishedUtc = DateTimeOffset.UtcNow,
                LastStatus = "Published.",
                LastCommit = "abc123",
            },
        });

        var templateStore = new CompanyTemplateStore();
        CompanyDocument company = store.Load();
        CompanyTemplateDocument saved = templateStore.Save(CompanyTemplateStore.FromCompany(
            company,
            store.Agents.Load(),
            store.ReadHandbook(),
            "Quality template",
            "Keeps autonomy and acceptance"));

        CompanyStore imported = CompanyTemplateImporter.CreateCompany(saved);
        CompanyDocument copy = imported.Load();
        CompanyUnit ideation = copy.Units.First(unit => unit.Mission.Contains(
            "concept", StringComparison.OrdinalIgnoreCase));

        Assert.Equal(CompanyStartApproval.EaDecides, copy.Autonomy.StartApproval);
        Assert.Equal(CompanyFailureHandling.EaDecides, copy.Autonomy.FailureHandling);
        Assert.True(ideation.RequiresCeoApproval);
        Assert.False(string.IsNullOrWhiteSpace(ideation.AcceptanceCriteria));
        Assert.NotEmpty(ideation.AcceptanceChecklist);
        Assert.Equal("https://example.com/games.git", copy.Repository.Url);
        Assert.True(copy.Repository.AutoPublish);
        Assert.Equal("", copy.Repository.LastStatus);
        Assert.Equal("", copy.Repository.LastCommit);
        Assert.Null(copy.Repository.LastPublishedUtc);
        Assert.Contains("arcade", copy.ExampleDirective, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void EntertainmentSample_IsARetroArcadeCompanyWithRepository()
    {
        CompanyStore store = CompanyWorkspaces.CreateFromTemplate(
            CompanyTemplates.EntertainmentGame());
        CompanyDocument document = store.Load();

        Assert.Contains("retro", document.Mission, StringComparison.OrdinalIgnoreCase);
        Assert.True(document.Repository.Enabled);
        Assert.Contains("arcade", document.ExampleDirective, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(6, document.Units.Count);
        Assert.Equal(12, document.Roles.Count);
        Assert.Equal(40, document.Budget.MaxToolCallsPerRole);
        Assert.DoesNotContain(document.Units, unit => unit.Id == "unit-release");
        Assert.DoesNotContain(document.Roles, role => role.Id == "role-release");
        Assert.All(
            document.Units.Where(unit => unit.Id != "unit-executive"),
            unit => Assert.False(string.IsNullOrWhiteSpace(unit.AcceptanceCriteria)));
    }

    [Fact]
    public void RecoverInterruptedRuns_PausesAnOrphanedExecutingRun()
    {
        CompanyStore store = CompanyWorkspaces.CreateFromTemplate(
            CompanyTemplates.EntertainmentGame());
        var service = NewService(new FakeInvoker());
        CompanyRun run = new()
        {
            CompanyId = store.Load().Id,
            Directive = "Design a tiny 2D game.",
            Phase = CompanyPhase.Executing,
            Tasks =
            [
                new CompanyTask
                {
                    Id = "task-unit-ideation",
                    UnitId = "unit-ideation",
                    Title = "Ideation",
                    Status = CompanyTaskStatus.Running,
                },
                new CompanyTask
                {
                    Id = "task-unit-design",
                    UnitId = "unit-design",
                    Title = "Game Design",
                    Status = CompanyTaskStatus.Pending,
                },
            ],
        };
        new CompanyRunStore(store.Root).Save(run);

        IReadOnlyList<CompanyRun> recovered = service.RecoverInterruptedRuns(store);

        CompanyRun paused = Assert.Single(recovered);
        Assert.Equal(CompanyPhase.Paused, paused.Phase);
        Assert.Contains("Resume", paused.Error, StringComparison.OrdinalIgnoreCase);
        Assert.All(paused.Tasks, task =>
            Assert.NotEqual(CompanyTaskStatus.Running, task.Status));
        Assert.Equal(CompanyPhase.Paused,
            new CompanyRunStore(store.Root).Load(run.Id)!.Phase);
    }

    [Fact]
    public void RecoverInterruptedRuns_TurnsAFailedRunningUnitIntoADecision()
    {
        CompanyStore store = CompanyWorkspaces.CreateFromTemplate(
            CompanyTemplates.EntertainmentGame());
        var service = NewService(new FakeInvoker());
        var run = new CompanyRun
        {
            CompanyId = store.Load().Id,
            Directive = "Design a tiny 2D game.",
            Phase = CompanyPhase.Failed,
            Error = "Company role 'Gameplay Programmer' has no available model: "
                + "timed out after 10 minutes.",
            Tasks =
            [
                new CompanyTask
                {
                    Id = "task-unit-engineering",
                    UnitId = "unit-engineering",
                    Title = "Engineering",
                    Status = CompanyTaskStatus.Running,
                },
            ],
        };
        new CompanyRunStore(store.Root).Save(run);

        IReadOnlyList<CompanyRun> recovered = service.RecoverInterruptedRuns(store);

        CompanyRun decision = Assert.Single(recovered);
        Assert.Equal(CompanyPhase.AwaitingDecision, decision.Phase);
        Assert.NotNull(decision.PendingDecision);
        Assert.Equal(CompanyDecisionKind.Failure, decision.PendingDecision!.Kind);
        Assert.Equal("unit-engineering", decision.PendingDecision.UnitId);
        Assert.Equal(CompanyTaskStatus.Failed, decision.Tasks[0].Status);
        Assert.Contains("timed out", decision.PendingDecision.Context,
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Resume_PicksUpAnUnapprovedGateAfterLaterUnitsRan()
    {
        CompanyStore store = CompanyWorkspaces.CreateFromTemplate(
            CompanyTemplates.EntertainmentGame());
        var service = NewService(new FakeInvoker());
        var run = new CompanyRun
        {
            CompanyId = store.Load().Id,
            Directive = "Design a tiny 2D game.",
            Phase = CompanyPhase.Paused,
            Tasks =
            [
                new CompanyTask
                {
                    Id = "task-unit-ideation",
                    UnitId = "unit-ideation",
                    Title = "Ideation",
                    Status = CompanyTaskStatus.Done,
                    Result = "Concept: NEON DRIFT",
                },
                new CompanyTask
                {
                    Id = "task-unit-design",
                    UnitId = "unit-design",
                    Title = "Game Design",
                    Status = CompanyTaskStatus.Done,
                    Result = "GDD",
                },
                new CompanyTask
                {
                    Id = "task-unit-art",
                    UnitId = "unit-art",
                    Title = "Art",
                    Status = CompanyTaskStatus.Pending,
                },
            ],
        };
        new CompanyRunStore(store.Root).Save(run);

        CompanyRun resumed = await service.ExecuteAsync(store, run.Id);

        Assert.Equal(CompanyPhase.AwaitingDecision, resumed.Phase);
        Assert.NotNull(resumed.PendingDecision);
        Assert.Equal(CompanyDecisionKind.UnitGate, resumed.PendingDecision!.Kind);
        Assert.Equal("unit-ideation", resumed.PendingDecision.UnitId);

        CompanyRun rejected = await service.RejectDecisionAsync(
            store, resumed.Id, "Use a sharper concept.");

        Assert.Equal(CompanyPhase.AwaitingDecision, rejected.Phase);
        Assert.Equal(CompanyTaskStatus.Pending,
            rejected.Tasks.First(task => task.UnitId == "unit-design").Status);
        Assert.Equal(CompanyTaskStatus.Pending,
            rejected.Tasks.First(task => task.UnitId == "unit-art").Status);
        Assert.Contains("sharper", rejected.Guidance, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RecoverInterruptedRuns_LeavesALiveRunAlone()
    {
        CompanyStore store = CompanyWorkspaces.CreateFromTemplate(
            CompanyTemplates.EntertainmentGame());
        var invoker = new FakeInvoker();
        var service = NewService(invoker);
        CompanyRun planned = await service.PlanAsync(store, "Design a tiny 2D game.");

        invoker.InterruptAfterCall = async () =>
        {
            Assert.Empty(service.RecoverInterruptedRuns(store));
            await service.PauseAsync(store, planned.Id, "Pause after this unit.");
        };

        CompanyRun paused = await service.ExecuteAsync(store, planned.Id);

        Assert.Equal(CompanyPhase.Paused, paused.Phase);
    }

    [Fact]
    public async Task RoleException_BecomesACeoFailureDecision()
    {
        CompanyStore store = CompanyWorkspaces.CreateFromTemplate(
            CompanyTemplates.EntertainmentGame());
        store.Save(WithAutonomy(store.Load(),
            CompanyStartApproval.AskCeo,
            CompanyFailureHandling.AskCeo,
            CompanyAuthority.AskWhenUnsure,
            requiresCeoApproval: false));
        var invoker = new FakeInvoker
        {
            ThrowRoleId = "role-concept",
            ThrowMessage = "remote opencode-go/deepseek-v4.1-flash: timed out after 10 minutes",
        };
        var service = NewService(invoker);

        CompanyRun planned = await service.PlanAsync(store, "Design a tiny 2D game.");
        CompanyRun failed = await service.ExecuteAsync(store, planned.Id);

        Assert.Equal(CompanyPhase.AwaitingDecision, failed.Phase);
        Assert.NotNull(failed.PendingDecision);
        Assert.Equal(CompanyDecisionKind.Failure, failed.PendingDecision!.Kind);
        Assert.Contains("timed out", failed.PendingDecision.Context,
            StringComparison.OrdinalIgnoreCase);
        Assert.Equal(CompanyTaskStatus.Failed,
            failed.Tasks.First(task => task.UnitId == "unit-ideation").Status);
    }

    [Fact]
    public async Task RoleAllowTools_DefaultsOnAndCanBeDisabledPerRole()
    {
        CompanyStore store = CompanyWorkspaces.CreateFromTemplate(
            CompanyTemplates.EntertainmentGame());
        Assert.All(store.Load().Roles, role => Assert.True(role.AllowTools));

        store.Save(store.Load() with
        {
            Roles =
            [
                .. store.Load().Roles.Select(role => role.Id == "role-gameplay"
                    ? role with { AllowTools = false }
                    : role),
            ],
        });
        var invoker = new FakeInvoker();
        var service = NewService(invoker);

        CompanyRun planned = await service.PlanAsync(store, "Design a tiny 2D game.");
        CompanyRun completed = await RunToCompletionAsync(service, store, planned);

        Assert.Equal(CompanyPhase.Completed, completed.Phase);
        Assert.Contains(invoker.ToolFlags, flag =>
            flag.RoleId == "role-gameplay" && !flag.AllowTools);
        Assert.Contains(invoker.ToolFlags, flag =>
            flag.RoleId == "role-concept" && flag.AllowTools);
    }

    [Fact]
    public async Task UnitGuidance_IsIncludedOnlyInThatUnitsPrompt()
    {
        CompanyStore store = CompanyWorkspaces.CreateFromTemplate(
            CompanyTemplates.EntertainmentGame());
        var invoker = new FakeInvoker();
        var service = NewService(invoker);

        CompanyRun planned = await service.PlanAsync(store, "Design a tiny 2D game.");
        CompanyRun guided = await service.SendUnitGuidanceAsync(
            store, planned.Id, "unit-engineering", "Use a blue palette and a 3-life rule.");
        Assert.Contains("blue palette", guided.UnitGuidance["unit-engineering"],
            StringComparison.OrdinalIgnoreCase);

        invoker.Prompts.Clear();
        CompanyRun completed = await RunToCompletionAsync(service, store, guided);
        Assert.Equal(CompanyPhase.Completed, completed.Phase);

        Assert.Contains(invoker.Prompts, prompt =>
            prompt.Contains("blue palette", StringComparison.OrdinalIgnoreCase)
            && prompt.Contains("guidance for this unit", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task CompletedRun_WithRepository_AsksTheCeoToPublish()
    {
        CompanyStore store = CompanyWorkspaces.CreateFromTemplate(
            CompanyTemplates.EntertainmentGame());
        store.Save(WithAutonomy(store.Load(),
            CompanyStartApproval.AskCeo,
            CompanyFailureHandling.AskCeo,
            CompanyAuthority.AskWhenUnsure,
            requiresCeoApproval: false) with
        {
            Repository = new CompanyRepository
            {
                Enabled = true,
                Url = "https://example.com/games.git",
            },
        });
        var invoker = new FakeInvoker();
        var publisher = new FakePublisher();
        var service = NewService(invoker, publisher);

        CompanyRun planned = await service.PlanAsync(store, "Design a tiny 2D game.");
        CompanyRun run = await service.ExecuteAsync(store, planned.Id);

        Assert.Equal(CompanyPhase.AwaitingDecision, run.Phase);
        Assert.NotNull(run.PendingDecision);
        Assert.Equal(CompanyDecisionKind.Publish, run.PendingDecision!.Kind);
        Assert.Equal(0, publisher.Calls);

        CompanyRun published = await service.ApproveDecisionAsync(store, run.Id);

        Assert.Equal(CompanyPhase.Completed, published.Phase);
        Assert.True(published.IsPublished);
        Assert.NotNull(published.PublishedUtc);
        Assert.Equal("test123", published.PublishedCommit);
        Assert.Equal(1, publisher.Calls);
        Assert.Contains(published.Messages, message =>
            message.Subject.Contains("Published", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task PublishDecision_CanBeHeldWithoutPublishing()
    {
        CompanyStore store = CompanyWorkspaces.CreateFromTemplate(
            CompanyTemplates.EntertainmentGame());
        store.Save(WithAutonomy(store.Load(),
            CompanyStartApproval.AskCeo,
            CompanyFailureHandling.AskCeo,
            CompanyAuthority.AskWhenUnsure,
            requiresCeoApproval: false) with
        {
            Repository = new CompanyRepository
            {
                Enabled = true,
                Url = "https://example.com/games.git",
            },
        });
        var invoker = new FakeInvoker();
        var publisher = new FakePublisher();
        var service = NewService(invoker, publisher);

        CompanyRun planned = await service.PlanAsync(store, "Design a tiny 2D game.");
        CompanyRun run = await service.ExecuteAsync(store, planned.Id);
        CompanyRun held = await service.RejectDecisionAsync(store, run.Id, "Not yet.");

        Assert.Equal(CompanyPhase.Completed, held.Phase);
        Assert.False(held.IsPublished);
        Assert.Null(held.PublishedUtc);
        Assert.Equal(0, publisher.Calls);
        Assert.Contains(held.Messages, message =>
            message.Subject.Contains("held the publish", StringComparison.OrdinalIgnoreCase));

        // The held cycle can be published later in one step.
        CompanyRun later = await service.PublishCompletedAsync(store, held.Id);
        Assert.Equal(CompanyPhase.Completed, later.Phase);
        Assert.True(later.IsPublished);
        Assert.NotNull(later.PublishedUtc);
        Assert.Equal("test123", later.PublishedCommit);
        Assert.Equal(1, publisher.Calls);
        Assert.Contains(later.Messages, message =>
            message.Subject.Contains("Published to the repository", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task NextCycle_IncludesThePreviousQaReport()
    {
        CompanyStore store = CompanyWorkspaces.CreateFromTemplate(
            CompanyTemplates.EntertainmentGame());
        var invoker = new FakeInvoker();
        var service = NewService(invoker);

        CompanyRun first = await RunToCompletionAsync(
            service, store, await service.PlanAsync(store, "Design a tiny 2D game."));
        string qa = $"Artifacts/{first.Id}/unit-qa/role-playtest.md";
        File.WriteAllText(
            CompanyArtifacts.Resolve(store, qa),
            "# QA report\n\nNOT READY: fix the README before publishing.");

        invoker.Prompts.Clear();
        await service.PlanAsync(store, "Plan a simple racing game.", first.Id);

        Assert.Contains(invoker.Prompts, prompt =>
            prompt.Contains("Previous QA report", StringComparison.OrdinalIgnoreCase)
            && prompt.Contains("NOT READY", StringComparison.OrdinalIgnoreCase));
    }

    private static CompanyRunService NewService(
        ICompanyAgentInvoker invoker,
        ICompanyRepositoryPublisher? publisher = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton(invoker);
        services.AddSingleton(publisher ?? new FakePublisher());
        // Keep the provider alive for the service's scopes.
        ServiceProvider provider = services.BuildServiceProvider();
        return new CompanyRunService(
            provider.GetRequiredService<IServiceScopeFactory>());
    }

    private static CompanyDocument WithAutonomy(
        CompanyDocument document,
        CompanyStartApproval start,
        CompanyFailureHandling failure,
        CompanyAuthority eaAuthority,
        bool requiresCeoApproval)
    {
        return document with
        {
            Autonomy = document.Autonomy with
            {
                StartApproval = start,
                FailureHandling = failure,
                MaxRetries = 1,
            },
            Units =
            [
                .. document.Units.Select(unit => unit with
                {
                    RequiresCeoApproval = requiresCeoApproval && unit.RequiresCeoApproval,
                }),
            ],
            Roles =
            [
                .. document.Roles.Select(role => role.Id == document.ExecutiveRoleId
                    ? role with { Authority = eaAuthority }
                    : role),
            ],
        };
    }

    private static async Task<CompanyRun> RunToCompletionAsync(
        CompanyRunService service,
        CompanyStore store,
        CompanyRun run)
    {
        run = await service.ExecuteAsync(store, run.Id);
        int guard = 0;
        while (run.Phase == CompanyPhase.AwaitingDecision && guard++ < 20)
        {
            run = await service.ApproveDecisionAsync(store, run.Id);
        }

        return run;
    }

    private sealed class FakePublisher : ICompanyRepositoryPublisher
    {
        public int Calls { get; private set; }

        public Task<CompanyRepositoryResult> PublishAsync(
            CompanyStore store,
            CompanyDocument company,
            CompanyRun run,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            CompanyRepository repository = company.Repository with
            {
                LastPublishedUtc = DateTimeOffset.UtcNow,
                LastStatus = "Published.",
                LastCommit = "test123",
            };
            return Task.FromResult(new CompanyRepositoryResult(
                true, "Published.", repository));
        }
    }

    private sealed class FakeInvoker : ICompanyAgentInvoker
    {
        public bool EmptyPlanSummary { get; init; }
        public string EaStartAnswer { get; init; } = "START: approve";
        public string FailureAnswer { get; init; } = "DECISION: ask CEO";
        public string FailRoleId { get; init; } = "";
        public int FailCalls { get; init; }
        public string ThrowRoleId { get; init; } = "";
        public string ThrowMessage { get; init; } = "role failed";
        public Func<Task>? InterruptAfterCall { get; set; }
        public List<string> Prompts { get; } = [];
        public List<(string RoleId, bool AllowTools)> ToolFlags { get; } = [];
        private int _failCalls;
        private bool _interrupted;

        public async Task<string> RunAsync(
            CompanyAgentRequest request,
            CancellationToken cancellationToken = default)
        {
            Prompts.Add(request.Task);
            ToolFlags.Add((request.Role.Id, request.AllowTools));

            if (!string.IsNullOrWhiteSpace(ThrowRoleId)
                && string.Equals(request.Role.Id, ThrowRoleId, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(ThrowMessage);
            }

            if (!string.IsNullOrWhiteSpace(FailRoleId)
                && string.Equals(request.Role.Id, FailRoleId, StringComparison.OrdinalIgnoreCase)
                && _failCalls++ < FailCalls)
            {
                return "";
            }

            if (InterruptAfterCall is not null && !_interrupted)
            {
                _interrupted = true;
                await InterruptAfterCall();
            }

            if (request.Task.Contains("START: approve", StringComparison.OrdinalIgnoreCase))
                return EaStartAnswer;

            if (request.Task.Contains("DECISION: retry", StringComparison.OrdinalIgnoreCase))
                return FailureAnswer;

            if (request.Task.Contains("Planning round", StringComparison.OrdinalIgnoreCase))
                return $"{request.Role.Title} unit plan draft.";

            if (request.Task.Contains("consolidated plan", StringComparison.OrdinalIgnoreCase))
            {
                return EmptyPlanSummary
                    ? "Role 'Executive Assistant' produced no text."
                    : "Plan ready. One risk: scope.";
            }

            if (request.Task.Contains("executive report", StringComparison.OrdinalIgnoreCase))
                return "Executive report with artifact paths.";

            if (request.Task.Contains("Consolidate the team's work", StringComparison.OrdinalIgnoreCase))
                return $"{request.Unit?.Name} summary.";

            if (request.Role.Id == "role-gameplay")
                return "<!doctype html><html><body><canvas id=\"game\"></canvas></body></html>";

            return $"# {request.Role.Title}\n\nDeliverable for {request.Unit?.Name}.";
        }
    }
}
