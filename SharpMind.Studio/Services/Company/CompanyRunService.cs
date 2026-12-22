using System.Text;
using Microsoft.Extensions.DependencyInjection;
using SharpMind.Studio.Core.Agents;
using SharpMind.Studio.Core.Company;

namespace SharpMind.Studio.Services.Company;

/// <summary>
/// Runs one company directive: plan, wait for the CEO, execute each unit in
/// order, then write the executive report. The org chart supplies the routing;
/// the model only supplies the content. This service is a singleton so a run
/// survives the browser circuit closing; each run gets its own DI scope.
/// </summary>
public sealed class CompanyRunService(IServiceScopeFactory scopes)
{
    private readonly Dictionary<string, CancellationTokenSource> _running =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _gate = new();

    public event Action? Changed;

    public bool IsRunning(string companyId)
    {
        lock (_gate) return _running.ContainsKey(companyId);
    }

    public void Stop(string companyId)
    {
        lock (_gate)
        {
            if (_running.TryGetValue(companyId, out CancellationTokenSource? cts))
                cts.Cancel();
        }
    }

    /// <summary>
    /// After a restart, a run can still say Executing even though its in-memory
    /// loop is gone. Mark those runs Paused so the console offers Resume instead
    /// of showing a dead run. Runs with a live loop are left alone.
    /// </summary>
    public IReadOnlyList<CompanyRun> RecoverInterruptedRuns(CompanyStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        var runs = new CompanyRunStore(store.Root);
        CompanyDocument company = store.Load();
        var recovered = new List<CompanyRun>();
        foreach (CompanyRun run in runs.List())
        {
            if (IsRunning(run.CompanyId)) continue;

            // A run that failed while a unit was still marked Running is an
            // interrupted model call, not a clean unit failure. Turn it into a
            // CEO decision so it can be retried, skipped or stopped.
            if (run.Phase == CompanyPhase.Failed)
            {
                CompanyTask? running = run.Tasks.FirstOrDefault(task =>
                    task.Status == CompanyTaskStatus.Running);
                if (running is null) continue;

                string error = string.IsNullOrWhiteSpace(run.Error)
                    ? "The unit failed."
                    : run.Error;
                CompanyTask failedTask = running with
                {
                    Status = CompanyTaskStatus.Failed,
                    Attempts = running.Attempts + 1,
                    LastError = error,
                };
                CompanyRun failedRun = ReplaceTask(run, running.Id, failedTask) with
                {
                    Phase = CompanyPhase.AwaitingDecision,
                    PendingDecision = FailureDecision(
                        company, failedTask, error, failedTask.ArtifactPaths),
                    Error = null,
                    CurrentUnitId = null,
                    CurrentActivity = "",
                    Messages =
                    [
                        .. run.Messages,
                        new CompanyMessage
                        {
                            Kind = CompanyMessageKind.Decision,
                            Subject = "Run needs a decision",
                            Body = error,
                            TaskId = running.Id,
                        },
                    ],
                };
                runs.Save(failedRun);
                recovered.Add(failedRun);
                continue;
            }

            if (run.Phase is not (CompanyPhase.Executing or CompanyPhase.Reviewing))
                continue;

            CompanyRun paused = run with
            {
                Phase = CompanyPhase.Paused,
                PendingDecision = null,
                InterruptRequested = false,
                CurrentUnitId = null,
                CurrentActivity = "",
                Error = "Execution stopped when the app closed. Resume to continue "
                    + "from the next pending unit.",
                Tasks =
                [
                    .. run.Tasks.Select(task =>
                        task.Status is CompanyTaskStatus.Running or CompanyTaskStatus.Revision
                            ? task with { Status = CompanyTaskStatus.Pending }
                            : task),
                ],
                Messages =
                [
                    .. run.Messages,
                    new CompanyMessage
                    {
                        Kind = CompanyMessageKind.Note,
                        Subject = "Run interrupted",
                        Body = "The app stopped before this run finished, so no unit is "
                            + "running. Resume to continue from the next pending unit.",
                    },
                ],
            };
            runs.Save(paused);
            recovered.Add(paused);
        }

        if (recovered.Count > 0) Notify();
        return recovered;
    }

    public async Task<CompanyRun> PlanAsync(
        CompanyStore store,
        string directive,
        string? previousRunId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentException.ThrowIfNullOrWhiteSpace(directive);

        CompanyDocument company = store.Load();
        IReadOnlyList<string> errors = CompanyGraph.Validate(company);
        if (errors.Count > 0)
        {
            throw new InvalidOperationException(
                "The company org chart is not ready: " + string.Join(" ", errors));
        }

        var runs = new CompanyRunStore(store.Root);
        CompanyRun? previous = null;
        if (!string.IsNullOrWhiteSpace(previousRunId))
        {
            previous = runs.Load(previousRunId)
                ?? throw new InvalidOperationException("The previous run was not found.");
            if (previous.Phase != CompanyPhase.Completed)
                throw new InvalidOperationException(
                    "Only a completed run can be used as the previous cycle.");
        }

        using var scope = scopes.CreateScope();
        ICompanyAgentInvoker invoker = scope.ServiceProvider
            .GetRequiredService<ICompanyAgentInvoker>();
        CompanyRun run = new()
        {
            CompanyId = company.Id,
            Directive = directive.Trim(),
            PreviousRunId = previous?.Id,
            Cycle = (previous?.Cycle ?? 0) + 1,
            Phase = CompanyPhase.Planning,
        };
        runs.Save(run);
        Notify();
        CompanyRun planned = await PlanRunAsync(
            store, company, run, runs, invoker,
            previous is null ? "" : PreviousContext(store, previous),
            cancellationToken).ConfigureAwait(false);

        if (planned.Phase != CompanyPhase.AwaitingApproval ||
            company.Autonomy.StartApproval != CompanyStartApproval.EaDecides)
        {
            return planned;
        }

        CompanyRole? executive = company.ExecutiveRole;
        if (executive is not { Authority: CompanyAuthority.Decide }
            || FindAgent(store, executive) is not { } eaAgent)
        {
            return planned;
        }

        string decision = await EaStartDecisionAsync(
            company, store, planned, executive, eaAgent, invoker, cancellationToken)
            .ConfigureAwait(false);
        planned = planned with
        {
            Messages =
            [
                .. planned.Messages,
                new CompanyMessage
                {
                    FromRoleId = executive.Id,
                    Kind = CompanyMessageKind.Decision,
                    Subject = "EA start decision",
                    Body = decision,
                },
            ],
        };
        runs.Save(planned);
        Notify();

        return decision.Contains("START: approve", StringComparison.OrdinalIgnoreCase)
            ? await ExecuteAsync(store, planned.Id, cancellationToken).ConfigureAwait(false)
            : planned;
    }

    /// <summary>
    /// Creates a focused update run for an already published game. It reuses the
    /// published folder and runs only the units that can revise the game:
    /// Engineering, then QA and Showcase when the company has them.
    /// </summary>
    public Task<CompanyRun> PlanPostUpdateAsync(
        CompanyStore store,
        string sourceRunId,
        string note,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceRunId);
        string update = note?.Trim() ?? "";
        if (update.Length == 0)
            throw new InvalidOperationException("Describe the change for this update.");

        var runs = new CompanyRunStore(store.Root);
        CompanyRun source = runs.Load(sourceRunId)
            ?? throw new InvalidOperationException("The source run was not found.");
        bool pendingPublish = source.Phase == CompanyPhase.AwaitingDecision
            && source.PendingDecision is { Kind: CompanyDecisionKind.Publish };
        if (source.Phase != CompanyPhase.Completed && !pendingPublish)
            throw new InvalidOperationException(
                "Only a completed run or a run waiting to publish can receive a post update.");
        if (IsRunning(source.CompanyId))
            throw new InvalidOperationException("This company is already running.");

        CompanyDocument company = store.Load();
        CompanyUnit? engineering = PostUpdateUnit(company, "unit-engineering", "Engineering");
        if (engineering is null)
            throw new InvalidOperationException(
                "The company has no Engineering unit to apply the update.");
        CompanyUnit? qa = PostUpdateUnit(company, "unit-qa", "QA");
        CompanyUnit? showcase = PostUpdateUnit(company, "unit-showcase", "Showcase");

        string folder = CompanyRepositoryService.DeliverableFolder(store, source);
        string repositoryTarget = $"Repository/deliverables/{folder}/index.html";
        bool publishedFolder = File.Exists(Path.Combine(
            store.RepositoryPath, "deliverables", folder, "index.html"));
        string? sourcePrototype = source.ArtifactPaths.FirstOrDefault(path =>
            path.EndsWith("prototype/index.html", StringComparison.OrdinalIgnoreCase));
        string sourceBuild = sourcePrototype is not null
            && File.Exists(CompanyArtifacts.Resolve(store, sourcePrototype))
            ? sourcePrototype
            : "";
        if (!publishedFolder && sourceBuild.Length == 0)
            throw new InvalidOperationException(
                "No published game folder or staged prototype is available to update.");
        string target = publishedFolder ? repositoryTarget : sourceBuild;
        string directive = publishedFolder
            ? $"Post update to the published game at {target}. "
              + $"Requested change: {update} "
              + "Read the published file first. Keep the existing game identity, controls, "
              + "loop and README entry unless the change asks for a rename. Write the updated "
              + "single-file build; the showcase card updates automatically. Do not create a "
              + "new game, folder or duplicate showcase card."
            : $"Post update to the staged game build at {target}. "
              + $"Requested change: {update} "
              + "Read the staged build first. Keep the existing game identity, controls, loop "
              + "and README entry unless the change asks for a rename. Write the updated "
              + $"single-file build; it will publish to {repositoryTarget} with the showcase "
              + "card updated automatically. Do not create a new game or folder.";
        string previous = PreviousContext(store, source);
        string guidance = publishedFolder
            ? $"This is a post update to an existing published game. Target: {target}. "
              + "Edit that game in place; keep the existing identity and README entry. "
              + "Do not create a new deliverables folder or a duplicate showcase card. "
              + "The existing showcase card may be updated in place with an update tag."
            : $"This is a post update to a finished game build that has not been published yet. "
              + $"Source build: {target}. Update it in place; keep the identity, README entry "
              + "and single-file format. It will publish to the existing game folder with an "
              + "automatic showcase card; do not create a new game or folder.";
        guidance += previous.Length > 0 ? "\n\n" + Truncate(previous, 6000) : "";

        var tasks = new List<CompanyTask>();
        string? previousTask = null;

        CompanyTask AddTask(
            CompanyUnit unit, string title, string deliverable, string acceptance)
        {
            string taskId = $"task-post-{unit.Id}";
            var task = new CompanyTask
            {
                Id = taskId,
                Title = title,
                Description =
                    $"Post update request: {update}\n\n"
                    + $"Target: {target}\n\n"
                    + $"Unit: {unit.Name} — {unit.Mission}\n\n"
                    + $"Deliverable: {deliverable}",
                UnitId = unit.Id,
                OwnerRoleId = unit.ManagerRoleId ?? unit.MemberRoleIds.FirstOrDefault() ?? "",
                DependsOn = previousTask is null ? [] : [previousTask],
                Deliverable = deliverable,
                AcceptanceCriteria = acceptance,
            };
            tasks.Add(task);
            previousTask = taskId;
            return task;
        }

        AddTask(
            engineering,
            "Post update",
            "Updated playable prototype",
            "The published game is updated at the existing path, the requested change is "
            + "visible, and it still starts with no console errors.");
        if (qa is not null)
        {
            AddTask(
                qa,
                "Update QA",
                "Review of the post update",
                "The updated build is checked against the request and still starts, runs "
                + "and restarts.");
        }
        if (showcase is not null)
        {
            AddTask(
                showcase,
                "Showcase update",
                publishedFolder
                    ? "Updated cabinet card and release note"
                    : "Cabinet card and release note for the published game",
                publishedFolder
                    ? $"The existing card for {folder} is updated in place; no duplicate card is "
                      + "added and every link still resolves."
                    : $"The showcase card for {folder} is added automatically when the game "
                      + "publishes; no duplicate card is added and every link still resolves.");
        }

        var plan = new CompanyPlan
        {
            Summary = $"Post update to Cycle {source.Cycle}: {Truncate(update, 200)}",
            Tasks = tasks,
            EstimatedAgents = tasks.Count,
            ExternalRequests = [],
        };

        var run = new CompanyRun
        {
            CompanyId = company.Id,
            Directive = directive,
            PreviousRunId = source.Id,
            PostUpdateOfRunId = source.Id,
            DeliverableFolder = folder,
            Cycle = source.Cycle,
            Phase = CompanyPhase.AwaitingApproval,
            Plan = plan,
            Tasks = [.. tasks],
            LockedConcept = source.LockedConcept,
            Guidance = guidance,
            Messages =
            [
                new CompanyMessage
                {
                    Kind = CompanyMessageKind.Note,
                    Subject = "Post update planned",
                    Body = $"Update for the {(publishedFolder ? "published game" : "game build")} in `{folder}`:\n\n{update}",
                },
                new CompanyMessage
                {
                    FromRoleId = company.ExecutiveRoleId,
                    Kind = CompanyMessageKind.Report,
                    Subject = "Post update plan ready",
                    Body = plan.Summary,
                },
            ],
        };
        if (pendingPublish)
        {
            source = source with
            {
                Phase = CompanyPhase.Completed,
                CompletedUtc = source.CompletedUtc ?? DateTimeOffset.UtcNow,
                PendingDecision = null,
                Messages =
                [
                    .. source.Messages,
                    new CompanyMessage
                    {
                        Kind = CompanyMessageKind.Decision,
                        Subject = "CEO held the publish for changes",
                        Body = "The CEO chose Make changes before publishing.",
                    },
                ],
            };
            runs.Save(source);
        }
        runs.Save(run);
        Notify();
        return Task.FromResult(run);
    }

    private static CompanyUnit? PostUpdateUnit(
        CompanyDocument company, string preferredId, string namePart) =>
        company.Units.FirstOrDefault(unit =>
            string.Equals(unit.Id, preferredId, StringComparison.OrdinalIgnoreCase))
        ?? company.Units.FirstOrDefault(unit =>
            unit.Name.Contains(namePart, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Rejects the current plan, records the CEO's feedback and runs the planning
    /// round again on the same run. The deterministic unit tasks stay; managers
    /// and the EA see the feedback in their prompts.
    /// </summary>
    public async Task<CompanyRun> RejectAsync(
        CompanyStore store,
        string runId,
        string feedback,
        string? unitId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentException.ThrowIfNullOrWhiteSpace(runId);

        CompanyDocument company = store.Load();
        var runs = new CompanyRunStore(store.Root);
        CompanyRun? run = runs.Load(runId)
            ?? throw new InvalidOperationException("The company run was not found.");
        if (run.Phase != CompanyPhase.AwaitingApproval)
            throw new InvalidOperationException("Only a plan waiting for approval can be rejected.");

        string note = string.IsNullOrWhiteSpace(feedback)
            ? "Please revise this part of the plan."
            : feedback.Trim();
        CompanyUnit? unit = string.IsNullOrWhiteSpace(unitId) ? null : company.Unit(unitId);
        if (!string.IsNullOrWhiteSpace(unitId) && unit is null)
            throw new InvalidOperationException("The unit to reject was not found.");

        var unitFeedback = new Dictionary<string, string>(
            run.UnitFeedback, StringComparer.OrdinalIgnoreCase);
        if (unit is not null) unitFeedback[unit.Id] = note;

        run = run with
        {
            Phase = CompanyPhase.Planning,
            PlanFeedback = unit is null ? note : run.PlanFeedback,
            UnitFeedback = unitFeedback,
            RejectedUtc = DateTimeOffset.UtcNow,
            Messages =
            [
                .. run.Messages,
                new CompanyMessage
                {
                    ToRoleId = unit?.ManagerRoleId ?? company.ExecutiveRoleId,
                    Kind = CompanyMessageKind.Decision,
                    Subject = unit is null
                        ? "CEO rejected the plan"
                        : $"CEO rejected the {unit.Name} plan",
                    Body = note,
                },
            ],
        };
        runs.Save(run);
        Notify();

        using var scope = scopes.CreateScope();
        ICompanyAgentInvoker invoker = scope.ServiceProvider
            .GetRequiredService<ICompanyAgentInvoker>();
        CompanyRun? previous = string.IsNullOrWhiteSpace(run.PreviousRunId)
            ? null
            : runs.Load(run.PreviousRunId);
        return await PlanRunAsync(
            store, company, run, runs, invoker,
            previous is null ? "" : PreviousContext(store, previous),
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<CompanyRun> PlanRunAsync(
        CompanyStore store,
        CompanyDocument company,
        CompanyRun run,
        CompanyRunStore runs,
        ICompanyAgentInvoker invoker,
        string previousContext,
        CancellationToken cancellationToken)
    {
        string feedback = run.PlanFeedback.Trim();
        // Managers draft their unit plan. Sequential for determinism; the UI
        // can show each draft as it arrives.
        CompanyRole? executive = company.ExecutiveRole;
        foreach (CompanyUnit unit in CompanyPlanner.PlanningUnits(company))
        {
            cancellationToken.ThrowIfCancellationRequested();
            CompanyRole? manager = company.Role(unit.ManagerRoleId);
            if (manager is null) continue;

            StudioAgentDefinition? agent = FindAgent(store, manager);
            if (agent is null) continue;

            string unitFeedback = run.UnitFeedback.TryGetValue(unit.Id, out string? unitNote)
                ? unitNote
                : "";
            string combined = string.Join(
                "\n",
                new[] { feedback, unitFeedback }.Where(value => !string.IsNullOrWhiteSpace(value)));
            string prompt =
                $"Planning round for the {unit.Name} unit. The CEO's directive is: "
                + $"{run.Directive}\n\n"
                + $"Unit mission: {unit.Mission}\n\n"
                + (previousContext.Length > 0
                    ? $"Previous cycle result:\n{previousContext}\n\n"
                    : "")
                + (combined.Length > 0
                    ? $"The CEO rejected the previous plan with this feedback: {combined}\n\n"
                    : "")
                + "Write a short plan for your unit: 1-3 tasks, the deliverable for each, "
                + "dependencies, and any external access or spend you would need. Keep it "
                + "under 200 words. Do not start the work yet.";
            string draft = await invoker.RunAsync(
                new CompanyAgentRequest(
                    company, store, manager, unit, agent, run.Directive, prompt,
                    AllowTools: false,
                    Transcript: RoleTranscript(store, run, company, manager)),
                cancellationToken).ConfigureAwait(false);
            if (IsEmptyAnswer(draft))
                draft = $"{manager.Title} produced no plan draft.";

            run = run with
            {
                Messages =
                [
                    .. run.Messages,
                    new CompanyMessage
                    {
                        FromRoleId = manager.Id,
                        ToRoleId = executive?.Id,
                        Kind = CompanyMessageKind.Note,
                        Subject = $"{unit.Name} plan draft",
                        Body = draft,
                    },
                ],
            };
            runs.Save(run);
            Notify();
        }

        CompanyPlan plan = CompanyPlanner.Build(company, run.Directive);
        if (executive is not null && FindAgent(store, executive) is { } eaAgent)
        {
            DateTimeOffset since = run.RejectedUtc ?? DateTimeOffset.MinValue;
            string drafts = string.Join(
                "\n\n",
                run.Messages
                    .Where(message => message.Kind == CompanyMessageKind.Note
                        && message.CreatedUtc >= since)
                    .Select(message => $"### {message.Subject}\n{message.Body}"));
            string unitNotes = string.Join(
                "\n",
                run.UnitFeedback.Select(pair =>
                    $"- {company.Unit(pair.Key)?.Name ?? pair.Key}: {pair.Value}"));
            string prompt =
                $"The CEO's directive is: {run.Directive}\n\n"
                + (previousContext.Length > 0
                    ? $"Previous cycle result:\n{previousContext}\n\n"
                    : "")
                + (feedback.Length > 0
                    ? $"The CEO rejected the previous plan with this feedback: {feedback}\n\n"
                    : "")
                + (unitNotes.Length > 0
                    ? $"Per-unit feedback from the CEO:\n{unitNotes}\n\n"
                    : "")
                + $"The deterministic unit plan is:\n{PlanText(plan)}\n\n"
                + $"Manager drafts:\n{drafts}\n\n"
                + "Write a short consolidated plan for the CEO. Keep the unit order and "
                + "deliverables. Address the CEO's feedback if there is any. Call out one "
                + "risk and any decision the CEO must make. If you need a choice from the "
                + "CEO, include a line starting with 'DECISION NEEDED:'. Do not start the work yet.";
            string summary = await invoker.RunAsync(
                new CompanyAgentRequest(
                    company, store, executive, company.Unit(executive.UnitId), eaAgent,
                    run.Directive, prompt, AllowTools: false,
                    Transcript: RoleTranscript(store, run, company, executive)),
                cancellationToken).ConfigureAwait(false);
            if (IsEmptyAnswer(summary))
                summary = feedback.Length > 0
                    ? "Revised plan ready. Review the unit tasks below."
                    : "The consolidated plan is ready. Review the unit tasks below.";

            run = run with
            {
                Messages =
                [
                    .. run.Messages,
                    new CompanyMessage
                    {
                        FromRoleId = executive.Id,
                        Kind = CompanyMessageKind.Report,
                        Subject = feedback.Length > 0
                            ? "Revised plan ready for the CEO"
                            : "Plan ready for the CEO",
                        Body = summary,
                    },
                ],
            };
        }

        run = run with
        {
            Plan = plan,
            Tasks = [.. plan.Tasks],
            Phase = CompanyPhase.AwaitingApproval,
        };
        runs.Save(run);
        Notify();
        return run;
    }

    public async Task<CompanyRun> ExecuteAsync(
        CompanyStore store,
        string runId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentException.ThrowIfNullOrWhiteSpace(runId);

        CompanyDocument company = store.Load();
        var runs = new CompanyRunStore(store.Root);
        CompanyRun? existing = runs.Load(runId)
            ?? throw new InvalidOperationException("The company run was not found.");
        if (existing.Phase is not (
                CompanyPhase.AwaitingApproval
                or CompanyPhase.Executing
                or CompanyPhase.Paused
                or CompanyPhase.Stopped
                or CompanyPhase.Failed))
        {
            throw new InvalidOperationException(
                $"The run is {existing.Phase} and cannot start execution.");
        }

        using var scope = scopes.CreateScope();
        ICompanyAgentInvoker invoker = scope.ServiceProvider
            .GetRequiredService<ICompanyAgentInvoker>();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        lock (_gate) _running[company.Id] = cts;

        // A stopped or failed run resumes from the pending work. A task that was
        // still running when the process stopped goes back to pending.
        CompanyRun run = existing with
        {
            Phase = CompanyPhase.Executing,
            Error = null,
            PendingDecision = null,
            InterruptRequested = false,
            ApprovedUtc = existing.ApprovedUtc ?? DateTimeOffset.UtcNow,
            Tasks =
            [
                .. existing.Tasks.Select(task =>
                    task.Status is CompanyTaskStatus.Running or CompanyTaskStatus.Revision
                        ? task with { Status = CompanyTaskStatus.Pending }
                        : task),
            ],
        };
        runs.Save(run);
        Notify();

        try
        {
            int guard = Math.Max(
                16, run.Tasks.Count * (Math.Clamp(company.Autonomy.MaxRetries, 0, 1) + 3));
            while (guard-- > 0)
            {
                cts.Token.ThrowIfCancellationRequested();

                // Company edits and CEO guidance are re-read before every unit.
                company = store.Load();
                run = runs.Load(run.Id) ?? run;

                if (run.InterruptRequested)
                {
                    run = run with
                    {
                        InterruptRequested = false,
                        Phase = CompanyPhase.Paused,
                        CurrentUnitId = null,
                        CurrentActivity = "",
                    };
                    runs.Save(run);
                    Notify();
                    return run;
                }

                // A completed unit can require a CEO checkpoint. Present it even
                // when the run was resumed after an interrupt.
                if (PendingUnitGate(company, run) is { } gate)
                {
                    run = run with
                    {
                        Phase = CompanyPhase.AwaitingDecision,
                        PendingDecision = UnitGateDecision(gate.Unit, gate.Task),
                        CurrentUnitId = null,
                        CurrentActivity = "",
                    };
                    runs.Save(run);
                    Notify();
                    return run;
                }

                CompanyTask? pending = run.Tasks.FirstOrDefault(task =>
                    task.Status is not (CompanyTaskStatus.Done or CompanyTaskStatus.Skipped));
                if (pending is null) break;

                CompanyTask task = pending;
                CompanyUnit? unit = company.Unit(task.UnitId)
                    ?? throw new InvalidOperationException(
                        $"Unit '{task.UnitId}' was not found.");

                run = ReplaceTask(run, task.Id, task with { Status = CompanyTaskStatus.Running }) with
                {
                    CurrentUnitId = unit.Id,
                    CurrentActivity = $"Starting {unit.Name}...",
                    Messages =
                    [
                        .. run.Messages,
                        new CompanyMessage
                        {
                            Kind = CompanyMessageKind.Activity,
                            Subject = "Activity",
                            Body = $"Starting {unit.Name}...",
                            FromRoleId = unit.ManagerRoleId,
                            TaskId = task.Id,
                        },
                    ],
                };
                runs.Save(run);
                Notify();

                UnitRun result = await RunUnitAsync(
                    store, company, run, task, invoker, cts.Token,
                    (activity, roleId) =>
                    {
                        try
                        {
                            CompanyRun latestRun = runs.Load(run.Id) ?? run;
                            CompanyMessage? lastActivity = latestRun.Messages.LastOrDefault(message =>
                                message.Kind == CompanyMessageKind.Activity
                                && message.TaskId == task.Id);
                            if (lastActivity?.Body == activity
                                && string.Equals(lastActivity.FromRoleId, roleId, StringComparison.OrdinalIgnoreCase)
                                && latestRun.CurrentActivity == activity)
                            {
                                return;
                            }

                            bool duplicate = lastActivity?.Body == activity
                                && string.Equals(lastActivity.FromRoleId, roleId, StringComparison.OrdinalIgnoreCase);
                            run = latestRun with
                            {
                                CurrentUnitId = unit.Id,
                                CurrentActivity = activity,
                                Messages = duplicate
                                    ? latestRun.Messages
                                    : [.. latestRun.Messages, new CompanyMessage
                                    {
                                        Kind = CompanyMessageKind.Activity,
                                        Subject = "Activity",
                                        Body = activity,
                                        FromRoleId = roleId,
                                        TaskId = task.Id,
                                    }],
                            };
                            runs.Save(run);
                            Notify();
                        }
                        catch
                        {
                            // A status save collision must never abort a running agent turn.
                        }
                    }).ConfigureAwait(false);

                // Keep any guidance or interrupt that arrived while the unit ran.
                CompanyRun latest = runs.Load(run.Id) ?? run;

                if (!result.Succeeded)
                {
                    CompanyRun afterFailure = await HandleFailureAsync(
                        store, company, latest, task, result, runs, invoker, cts.Token)
                        .ConfigureAwait(false);
                    if (afterFailure.Phase != CompanyPhase.Executing)
                        return afterFailure;
                    run = afterFailure;
                    continue;
                }

                CompanyTask done = task with
                {
                    Status = CompanyTaskStatus.Done,
                    Attempts = task.Attempts + 1,
                    Result = result.Summary,
                    LastError = "",
                    ArtifactPaths = [.. result.Artifacts],
                };
                run = ReplaceTask(latest, task.Id, done) with
                {
                    CurrentUnitId = null,
                    CurrentActivity = "",
                    Messages = [.. latest.Messages, .. result.Messages],
                    ArtifactPaths = [.. latest.ArtifactPaths.Union(
                        result.Artifacts, StringComparer.OrdinalIgnoreCase)],
                };
                runs.Save(run);
                Notify();
            }

            run = run with { Phase = CompanyPhase.Reviewing };
            runs.Save(run);
            Notify();

            CompanyRole? executive = company.ExecutiveRole;
            if (executive is not null && FindAgent(store, executive) is { } eaAgent)
            {
                string prompt =
                    $"The CEO's directive was: {run.Directive}\n\n"
                    + (string.IsNullOrWhiteSpace(run.LockedConcept)
                        ? ""
                        : $"The locked concept was:\n{run.LockedConcept}\n\n")
                    + $"The plan was:\n{PlanText(run.Plan)}\n\n"
                    + $"The unit results are:\n{ResultsText(run)}\n\n"
                    + "Write the executive report for the CEO. Cover what was produced, "
                    + "the artifact paths, whether the units actually converged, what is "
                    + "still weak, and the next decision. Keep it concise.";
                string report = await invoker.RunAsync(
                    new CompanyAgentRequest(
                        company, store, executive, company.Unit(executive.UnitId), eaAgent,
                        run.Directive, prompt, AllowTools: false,
                        Transcript: RoleTranscript(store, run, company, executive)),
                    cts.Token).ConfigureAwait(false);
                string reportPath = $"Artifacts/{run.Id}/exec-report.md";
                if (IsEmptyAnswer(report))
                    report = "The run finished. Review the artifacts and unit summaries.";
                CompanyArtifacts.Ensure(store, reportPath, report);
                run = run with
                {
                    Messages =
                    [
                        .. run.Messages,
                        new CompanyMessage
                        {
                            FromRoleId = executive.Id,
                            Kind = CompanyMessageKind.Report,
                            Subject = "Executive report",
                            Body = report,
                        },
                    ],
                    ArtifactPaths = [.. run.ArtifactPaths.Union(
                        [reportPath], StringComparer.OrdinalIgnoreCase)],
                };
            }

            // The first run is the one that needs a CEO plan approval. Later
            // directives can use the established plan shape.
            bool companyChanged = false;
            if (company.RequireCeoPlanApproval)
            {
                company = company with { RequireCeoPlanApproval = false };
                companyChanged = true;
            }

            if (company.Repository.IsConfigured)
            {
                StudioAgentDefinition? publishAgent = executive is null
                    ? null
                    : FindAgent(store, executive);
                bool eaPublishes =
                    company.Autonomy.PublishApproval == CompanyStartApproval.EaDecides
                    && executive is { Authority: CompanyAuthority.Decide }
                    && publishAgent is not null;

                if (eaPublishes)
                {
                    string decision = await EaPublishDecisionAsync(
                        company, store, run, executive!, publishAgent!, invoker, cts.Token)
                        .ConfigureAwait(false);
                    run = run with
                    {
                        Messages =
                        [
                            .. run.Messages,
                            new CompanyMessage
                            {
                                FromRoleId = executive!.Id,
                                Kind = CompanyMessageKind.Decision,
                                Subject = "EA publish decision",
                                Body = decision,
                            },
                        ],
                    };
                    runs.Save(run);
                    Notify();

                    if (decision.Contains("PUBLISH: approve", StringComparison.OrdinalIgnoreCase))
                    {
                        CompanyRepositoryResult published = await PublishRunAsync(
                            scope.ServiceProvider, store, company, run, cts.Token)
                            .ConfigureAwait(false);
                        company = company with { Repository = published.Repository };
                        companyChanged = true;
                        if (published.Ok)
                        {
                            run = run with
                            {
                                Phase = CompanyPhase.Completed,
                                CompletedUtc = DateTimeOffset.UtcNow,
                                PublishedUtc = DateTimeOffset.UtcNow,
                                PublishedCommit = published.Repository.LastCommit,
                                Messages = [.. run.Messages, PublishMessage(published)],
                            };
                            runs.Save(run);
                            if (companyChanged) store.Save(company);
                            Notify();
                            return run;
                        }

                        run = run with
                        {
                            Phase = CompanyPhase.AwaitingDecision,
                            PendingDecision = PublishDecision(company, run, published.Message),
                        };
                        runs.Save(run);
                        if (companyChanged) store.Save(company);
                        Notify();
                        return run;
                    }
                }

                run = run with
                {
                    Phase = CompanyPhase.AwaitingDecision,
                    PendingDecision = PublishDecision(company, run, ""),
                };
                runs.Save(run);
                if (companyChanged) store.Save(company);
                Notify();
                return run;
            }

            run = run with
            {
                Phase = CompanyPhase.Completed,
                CompletedUtc = DateTimeOffset.UtcNow,
            };
            runs.Save(run);
            if (companyChanged) store.Save(company);
            Notify();
            return run;
        }
        catch (OperationCanceledException)
        {
            run = (runs.Load(run.Id) ?? run) with
            {
                Phase = CompanyPhase.Stopped,
                Error = "Stopped.",
                InterruptRequested = false,
                CurrentUnitId = null,
                CurrentActivity = "",
            };
            runs.Save(run);
            Notify();
            return run;
        }
        catch (Exception ex)
        {
            run = (runs.Load(run.Id) ?? run) with
            {
                Phase = CompanyPhase.Failed,
                Error = ex.Message,
                InterruptRequested = false,
                CurrentUnitId = null,
                CurrentActivity = "",
            };
            runs.Save(run);
            Notify();
            return run;
        }
        finally
        {
            lock (_gate) _running.Remove(company.Id);
        }
    }

    private async Task<UnitRun> RunUnitAsync(
        CompanyStore store,
        CompanyDocument company,
        CompanyRun run,
        CompanyTask task,
        ICompanyAgentInvoker invoker,
        CancellationToken cancellationToken,
        Action<string, string?>? reportActivity = null)
    {
        CompanyUnit unit = company.Unit(task.UnitId)
            ?? throw new InvalidOperationException($"Unit '{task.UnitId}' was not found.");
        CompanyRole? manager = company.Role(unit.ManagerRoleId);
        List<CompanyRole> members =
        [
            .. unit.MemberRoleIds
                .Select(company.Role)
                .Where(role => role is not null)
                .Cast<CompanyRole>(),
        ];
        if (members.Count == 0 && manager is not null) members.Add(manager);

        int attempt = task.Attempts + 1;
        void WriteTranscript(CompanyTranscriptEntry entry) =>
            CaptureTranscript(store, run.Id, unit.Id, attempt, entry);
        CompanyTranscriptStore.ClearLive(store.Root, run.Id, unit.Id);
        CompanyTranscriptStore.Append(store.Root, run.Id, unit.Id, new CompanyTranscriptEntry
        {
            Kind = CompanyTranscriptKinds.Attempt,
            RoleTitle = unit.Name,
            Body = $"Attempt {attempt} started",
            Attempt = attempt,
        });

        var messages = new List<CompanyMessage>();
        var artifacts = new List<string>();
        var summaries = new List<string>();
        var failures = new List<string>();
        string runRoot = $"Artifacts/{run.Id}";
        string priorWork = PriorWorkContext(run, unit.Id);
        string acceptance = AcceptanceText(task);
        string repository = RepositoryPrompt(company);

        foreach (CompanyRole role in members)
        {
            cancellationToken.ThrowIfCancellationRequested();
            StudioAgentDefinition? agent = FindAgent(store, role);
            if (agent is null)
            {
                string missing = $"{role.Title} has no agent in the company roster.";
                failures.Add(missing);
                messages.Add(new CompanyMessage
                {
                    Kind = CompanyMessageKind.Note,
                    Subject = $"{role.Title} has no agent",
                    Body = missing,
                    TaskId = task.Id,
                });
                continue;
            }

            bool prototype =
                string.Equals(unit.Id, "unit-engineering", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(role.Id, unit.ManagerRoleId, StringComparison.OrdinalIgnoreCase);
            bool allowTools = role.AllowTools;
            string artifactPath = prototype
                ? $"{runRoot}/prototype/index.html"
                : $"{runRoot}/{unit.Id}/{role.Id}.md";

            string prompt =
                $"Company directive: {run.Directive}\n\n"
                + (priorWork.Length > 0 ? $"Prior work:\n{priorWork}\n\n" : "")
                + $"Unit task: {task.Title} — {task.Description}\n\n"
                + (acceptance.Length > 0 ? $"Acceptance criteria:\n{acceptance}\n\n" : "")
                + (prototype || repository.Length == 0 ? "" : repository)
                + $"Your role: {role.Title}. {role.DeliverableScope}\n\n"
                + "Build on the prior work and the locked concept. Do not invent a "
                + "different concept; if the prior work conflicts, say so instead of "
                + "silently diverging.\n\n"
                + (prototype
                    ? (allowTools
                        ? $"Write the playable build with the WriteFile tool to {artifactPath}. "
                          + "Use canvas 2D, no external assets, no libraries and no network. "
                          + "Include keyboard controls, a score, a win/lose state and restart. "
                          + "Return a short summary of what you produced."
                        : "Return one complete, self-contained playable HTML file in your "
                          + "answer, starting with <!doctype html>. Use canvas 2D, no external "
                          + "assets, no libraries and no network. Include keyboard controls, a "
                          + "score, a win/lose state and restart. Do not use tools; the "
                          + "orchestrator will save the file and the publish step will put it "
                          + "in the company repository.")
                    : (allowTools
                        ? $"Write your deliverable with the WriteFile tool to {artifactPath}. "
                          + "Keep it focused and short. Return a 3-5 line summary of what you produced."
                        : "Return the complete deliverable in your answer. Do not use tools; "
                          + "the orchestrator will save it. Keep it focused and short."));

            string result;
            try
            {
                reportActivity?.Invoke($"{role.Title} is working on {task.Title}...", role.Id);
                result = await invoker.RunAsync(
                    new CompanyAgentRequest(
                        company, store, role, unit, agent, run.Directive, prompt,
                        AllowTools: allowTools,
                        Status: text => reportActivity?.Invoke(text, role.Id),
                        Transcript: WriteTranscript),
                    cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                string failed = $"{role.Title}: {ex.Message}";
                failures.Add(failed);
                messages.Add(new CompanyMessage
                {
                    FromRoleId = role.Id,
                    ToRoleId = manager?.Id ?? company.ExecutiveRoleId,
                    Kind = CompanyMessageKind.Note,
                    Subject = $"{role.Title} — failed",
                    Body = ex.Message,
                    TaskId = task.Id,
                });
                continue;
            }

            if (IsEmptyAnswer(result))
            {
                string existingPath = CompanyArtifacts.Resolve(store, artifactPath);
                result = File.Exists(existingPath) && new FileInfo(existingPath).Length > 0
                    ? await File.ReadAllTextAsync(existingPath, cancellationToken)
                        .ConfigureAwait(false)
                    : "";
            }

            if (IsEmptyAnswer(result))
            {
                string missing = $"{role.Title} returned no deliverable for {task.Title}.";
                failures.Add(missing);
                messages.Add(new CompanyMessage
                {
                    FromRoleId = role.Id,
                    ToRoleId = manager?.Id ?? company.ExecutiveRoleId,
                    Kind = CompanyMessageKind.Note,
                    Subject = $"{role.Title} — no deliverable",
                    Body = missing,
                    TaskId = task.Id,
                });
                continue;
            }

            if (prototype && !allowTools)
            {
                result = NormalizeHtml(result);
                if (!LooksLikeHtml(result))
                {
                    string missing = $"{role.Title} did not return a complete HTML file.";
                    failures.Add(missing);
                    messages.Add(new CompanyMessage
                    {
                        FromRoleId = role.Id,
                        ToRoleId = manager?.Id ?? company.ExecutiveRoleId,
                        Kind = CompanyMessageKind.Note,
                        Subject = $"{role.Title} — no HTML build",
                        Body = missing,
                        TaskId = task.Id,
                    });
                    continue;
                }
            }

            bool looksHtml = LooksLikeHtml(result);
            bool wrotePrototype = false;
            if (prototype && !looksHtml)
            {
                // The model may have written the game with the file tool and
                // returned prose. Keep the real HTML file and store the summary
                // separately instead of overwriting the build with text.
                string existing = CompanyArtifacts.Resolve(
                    store, $"{runRoot}/prototype/index.html");
                if (File.Exists(existing) && new FileInfo(existing).Length > 0)
                {
                    string existingText = await File.ReadAllTextAsync(existing, cancellationToken)
                        .ConfigureAwait(false);
                    wrotePrototype = LooksLikeHtml(existingText);
                }

                if (!wrotePrototype)
                    artifactPath = $"{runRoot}/{unit.Id}/{role.Id}.md";
            }
            if (looksHtml) artifactPath = $"{runRoot}/prototype/index.html";

            if (!wrotePrototype)
                CompanyArtifacts.Ensure(store, artifactPath, result);

            // A unit may write its real deliverable with a tool and return only a
            // short status. Use the artifact for the report/result so the EA and
            // CEO see the review, not "I'll start by examining".
            if (!prototype)
            {
                string storedPath = CompanyArtifacts.Resolve(store, artifactPath);
                if (File.Exists(storedPath))
                {
                    string stored = await File.ReadAllTextAsync(
                        storedPath, cancellationToken).ConfigureAwait(false);
                    if (stored.Length > result.Length
                        && (result.Length < 400
                            || result.Contains(
                                "I'll start by examining",
                                StringComparison.OrdinalIgnoreCase)))
                    {
                        result = stored;
                    }
                }
            }

            artifacts.Add(artifactPath);
            summaries.Add($"{role.Title}: {result}");
            messages.Add(new CompanyMessage
            {
                FromRoleId = role.Id,
                ToRoleId = manager?.Id ?? company.ExecutiveRoleId,
                Kind = CompanyMessageKind.Report,
                Subject = $"{role.Title} — {task.Title}",
                Body = result,
                TaskId = task.Id,
            });
        }

        if (manager is not null
            && summaries.Count > 0
            && members.Any(role => !string.Equals(role.Id, manager.Id, StringComparison.OrdinalIgnoreCase))
            && FindAgent(store, manager) is { } managerAgent)
        {
            string synthesisPrompt =
                $"Company directive: {run.Directive}\n\n"
                + (priorWork.Length > 0 ? $"Prior work:\n{priorWork}\n\n" : "")
                + $"Your unit task: {task.Title} — {task.Description}\n\n"
                + (acceptance.Length > 0 ? $"Acceptance criteria:\n{acceptance}\n\n" : "")
                + (repository.Length > 0 ? repository : "")
                + $"Your team reported:\n{string.Join("\n\n", summaries)}\n\n"
                + (failures.Count > 0
                    ? $"These parts failed and must be called out:\n"
                      + string.Join("\n", failures) + "\n\n"
                    : "")
                + "Consolidate the team's work into the unit deliverable. Keep the "
                + "artifact paths. Check the acceptance criteria and point out any gap. "
                + "Return a short summary; the orchestrator will save it.";
            string synthesis;
            try
            {
                reportActivity?.Invoke(
                    $"{manager.Title} is consolidating {unit.Name}...",
                    manager.Id);
                synthesis = await invoker.RunAsync(
                    new CompanyAgentRequest(
                        company, store, manager, unit, managerAgent,
                        run.Directive, synthesisPrompt, AllowTools: false,
                        Transcript: WriteTranscript),
                    cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                failures.Add($"{manager.Title}: {ex.Message}");
                synthesis = string.Join("\n\n", summaries);
            }
            if (IsEmptyAnswer(synthesis))
                synthesis = string.Join("\n\n", summaries);
            string path = $"{runRoot}/{unit.Id}/summary.md";
            CompanyArtifacts.Ensure(store, path, synthesis);
            artifacts.Add(path);
            summaries.Add($"{manager.Title} summary: {synthesis}");
            messages.Add(new CompanyMessage
            {
                FromRoleId = manager.Id,
                ToRoleId = company.ExecutiveRoleId,
                Kind = CompanyMessageKind.Report,
                Subject = $"{unit.Name} summary",
                Body = synthesis,
                TaskId = task.Id,
            });
        }

        foreach (string discovered in CompanyArtifacts.ListFolder(store, runRoot))
            artifacts.Add(discovered);

        bool succeeded = failures.Count == 0 && summaries.Count > 0;
        string error = succeeded
            ? ""
            : failures.Count > 0
                ? string.Join(" ", failures)
                : $"{unit.Name} produced no deliverable.";

        return new UnitRun(
            [.. artifacts.Distinct(StringComparer.OrdinalIgnoreCase)],
            messages,
            string.Join("\n\n", summaries),
            succeeded,
            error);
    }

    /// <summary>
    /// Approves the pending CEO decision. A unit checkpoint continues the run and
    /// locks the concept; a failure decision retries the unit.
    /// </summary>
    public async Task<CompanyRun> ApproveDecisionAsync(
        CompanyStore store,
        string runId,
        string? feedback = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentException.ThrowIfNullOrWhiteSpace(runId);

        var runs = new CompanyRunStore(store.Root);
        CompanyRun run = runs.Load(runId)
            ?? throw new InvalidOperationException("The company run was not found.");
        CompanyDecision decision = run.PendingDecision
            ?? throw new InvalidOperationException("The run is not waiting for a decision.");

        string note = feedback?.Trim() ?? "";
        var messages = new List<CompanyMessage>();
        if (note.Length > 0) messages.Add(GuidanceMessage(note));
        string guidance = AppendGuidance(run.Guidance, note);

        switch (decision.Kind)
        {
            case CompanyDecisionKind.UnitGate:
            {
                string unitId = decision.UnitId ?? "";
                string locked = run.LockedConcept;
                if (string.IsNullOrWhiteSpace(locked))
                {
                    CompanyTask? done = run.Tasks.FirstOrDefault(task =>
                        string.Equals(task.UnitId, unitId, StringComparison.OrdinalIgnoreCase));
                    locked = ExtractConcept(done?.Result ?? "");
                }

                run = run with
                {
                    Phase = CompanyPhase.Executing,
                    PendingDecision = null,
                    Guidance = guidance,
                    LockedConcept = locked,
                    ApprovedUnitIds =
                    [
                        .. run.ApprovedUnitIds.Union(
                            [unitId], StringComparer.OrdinalIgnoreCase),
                    ],
                    Messages =
                    [
                        .. run.Messages,
                        .. messages,
                        new CompanyMessage
                        {
                            Kind = CompanyMessageKind.Approval,
                            Subject = "CEO approved the unit checkpoint",
                            Body = string.IsNullOrWhiteSpace(locked)
                                ? "Approved. Execution continues with the remaining units."
                                : $"Approved and locked: {Truncate(locked, 600)}",
                        },
                    ],
                };
                break;
            }

            case CompanyDecisionKind.Failure:
            {
                CompanyTask? failed = run.Tasks.FirstOrDefault(task =>
                    string.Equals(task.UnitId, decision.UnitId, StringComparison.OrdinalIgnoreCase)
                    && task.Status == CompanyTaskStatus.Failed);
                if (failed is not null)
                {
                    run = ReplaceTask(run, failed.Id, failed with
                    {
                        Status = CompanyTaskStatus.Pending,
                        LastError = "",
                    });
                }

                run = run with
                {
                    Phase = CompanyPhase.Executing,
                    PendingDecision = null,
                    Guidance = guidance,
                    Error = null,
                    Messages =
                    [
                        .. run.Messages,
                        .. messages,
                        new CompanyMessage
                        {
                            Kind = CompanyMessageKind.Approval,
                            Subject = "CEO approved a retry",
                            Body = note.Length > 0 ? note : "Retry the failed unit once more.",
                        },
                    ],
                };
                break;
            }

            case CompanyDecisionKind.Publish:
            {
                CompanyDocument company = store.Load();
                using var scope = scopes.CreateScope();
                CompanyRepositoryResult published = await PublishRunAsync(
                    scope.ServiceProvider, store, company, run, cancellationToken)
                    .ConfigureAwait(false);
                company = company with { Repository = published.Repository };
                store.Save(company);
                run = run with
                {
                    Phase = published.Ok
                        ? CompanyPhase.Completed
                        : CompanyPhase.AwaitingDecision,
                    CompletedUtc = published.Ok
                        ? DateTimeOffset.UtcNow
                        : run.CompletedUtc,
                    PublishedUtc = published.Ok
                        ? DateTimeOffset.UtcNow
                        : run.PublishedUtc,
                    PublishedCommit = published.Ok
                        ? published.Repository.LastCommit
                        : run.PublishedCommit,
                    PendingDecision = published.Ok
                        ? null
                        : PublishDecision(company, run, published.Message),
                    Messages = [.. run.Messages, PublishMessage(published)],
                };
                runs.Save(run);
                Notify();
                return run;
            }

            default:
                run = run with
                {
                    Phase = CompanyPhase.Executing,
                    PendingDecision = null,
                    Guidance = guidance,
                    Messages = [.. run.Messages, .. messages],
                };
                break;
        }

        runs.Save(run);
        Notify();
        return await ExecuteAsync(store, run.Id, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Rejects the pending decision. A unit checkpoint sends the work back with
    /// feedback; a failure decision stops the run.
    /// </summary>
    public async Task<CompanyRun> RejectDecisionAsync(
        CompanyStore store,
        string runId,
        string feedback,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentException.ThrowIfNullOrWhiteSpace(runId);

        var runs = new CompanyRunStore(store.Root);
        CompanyRun run = runs.Load(runId)
            ?? throw new InvalidOperationException("The company run was not found.");
        CompanyDecision decision = run.PendingDecision
            ?? throw new InvalidOperationException("The run is not waiting for a decision.");

        string note = string.IsNullOrWhiteSpace(feedback)
            ? decision.Kind == CompanyDecisionKind.Publish
                ? "Held for now. Publish later from Review the result when ready."
                : "The CEO sent this back for another pass."
            : feedback.Trim();

        if (decision.Kind == CompanyDecisionKind.Publish)
        {
            run = run with
            {
                Phase = CompanyPhase.Completed,
                CompletedUtc = run.CompletedUtc ?? DateTimeOffset.UtcNow,
                PendingDecision = null,
                Messages =
                [
                    .. run.Messages,
                    new CompanyMessage
                    {
                        Kind = CompanyMessageKind.Decision,
                        Subject = "CEO held the publish",
                        Body = note,
                    },
                ],
            };
            runs.Save(run);
            Notify();
            return run;
        }

        if (decision.Kind == CompanyDecisionKind.Failure)
        {
            run = run with
            {
                Phase = CompanyPhase.Stopped,
                PendingDecision = null,
                Error = note,
                Messages =
                [
                    .. run.Messages,
                    GuidanceMessage(note),
                    new CompanyMessage
                    {
                        Kind = CompanyMessageKind.Decision,
                        Subject = "CEO stopped the run",
                        Body = note,
                    },
                ],
            };
            runs.Save(run);
            Notify();
            return run;
        }

        if (decision.Kind == CompanyDecisionKind.UnitGate)
        {
            CompanyTask? done = run.Tasks.FirstOrDefault(task =>
                string.Equals(task.UnitId, decision.UnitId, StringComparison.OrdinalIgnoreCase));
            if (done is not null)
            {
                int gateIndex = run.Tasks.FindIndex(task => task.Id == done.Id);
                List<CompanyTask> tasks =
                [
                    .. run.Tasks.Select((task, index) => index >= gateIndex
                        ? task with
                        {
                            Status = CompanyTaskStatus.Pending,
                            Result = "",
                            LastError = "",
                            ArtifactPaths = [],
                        }
                        : task),
                ];
                run = run with
                {
                    Tasks = tasks,
                    Phase = CompanyPhase.Executing,
                    PendingDecision = null,
                    Guidance = AppendGuidance(run.Guidance, note),
                    LockedConcept = "",
                    Messages =
                    [
                        .. run.Messages,
                        GuidanceMessage(note),
                        new CompanyMessage
                        {
                            Kind = CompanyMessageKind.Decision,
                            Subject = "CEO sent the unit back",
                            Body = note,
                        },
                    ],
                };
                runs.Save(run);
                Notify();
                return await ExecuteAsync(store, run.Id, cancellationToken).ConfigureAwait(false);
            }
        }

        run = run with
        {
            Phase = CompanyPhase.AwaitingApproval,
            PendingDecision = null,
            PlanFeedback = note,
            Messages = [.. run.Messages, GuidanceMessage(note)],
        };
        runs.Save(run);
        Notify();
        return run;
    }

    /// <summary>Skips the failed unit and continues with the remaining units.</summary>
    public async Task<CompanyRun> SkipUnitAsync(
        CompanyStore store,
        string runId,
        string? feedback = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentException.ThrowIfNullOrWhiteSpace(runId);

        var runs = new CompanyRunStore(store.Root);
        CompanyRun run = runs.Load(runId)
            ?? throw new InvalidOperationException("The company run was not found.");
        CompanyDecision decision = run.PendingDecision
            ?? throw new InvalidOperationException("The run is not waiting for a decision.");
        string unitId = decision.UnitId ?? "";
        string note = string.IsNullOrWhiteSpace(feedback)
            ? "Continue with the remaining units."
            : feedback.Trim();

        CompanyTask? failed = run.Tasks.FirstOrDefault(task =>
            string.Equals(task.UnitId, unitId, StringComparison.OrdinalIgnoreCase)
            && task.Status == CompanyTaskStatus.Failed);
        if (failed is not null)
        {
            run = ReplaceTask(run, failed.Id, failed with
            {
                Status = CompanyTaskStatus.Skipped,
                LastError = failed.LastError,
            });
        }

        run = run with
        {
            Phase = CompanyPhase.Executing,
            PendingDecision = null,
            Error = null,
            Guidance = AppendGuidance(run.Guidance, note),
            Messages =
            [
                .. run.Messages,
                GuidanceMessage(note),
                new CompanyMessage
                {
                    Kind = CompanyMessageKind.Decision,
                    Subject = "CEO skipped the failed unit",
                    Body = note,
                },
            ],
        };
        runs.Save(run);
        Notify();
        return await ExecuteAsync(store, run.Id, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Stops the run with a CEO note.</summary>
    public Task<CompanyRun> StopRunAsync(
        CompanyStore store,
        string runId,
        string? feedback = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentException.ThrowIfNullOrWhiteSpace(runId);

        var runs = new CompanyRunStore(store.Root);
        CompanyRun run = runs.Load(runId)
            ?? throw new InvalidOperationException("The company run was not found.");
        string note = string.IsNullOrWhiteSpace(feedback)
            ? "The CEO stopped the run."
            : feedback.Trim();

        run = run with
        {
            Phase = CompanyPhase.Stopped,
            PendingDecision = null,
            InterruptRequested = false,
            Error = note,
            Messages =
            [
                .. run.Messages,
                GuidanceMessage(note),
                new CompanyMessage
                {
                    Kind = CompanyMessageKind.Decision,
                    Subject = "CEO stopped the run",
                    Body = note,
                },
            ],
        };
        runs.Save(run);
        Notify();
        return Task.FromResult(run);
    }

    /// <summary>
    /// Records CEO guidance and asks the run to pause after the current unit.
    /// Guidance is included in every later unit prompt.
    /// </summary>
    public Task<CompanyRun> SendGuidanceAsync(
        CompanyStore store,
        string runId,
        string guidance,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentException.ThrowIfNullOrWhiteSpace(runId);

        var runs = new CompanyRunStore(store.Root);
        CompanyRun run = runs.Load(runId)
            ?? throw new InvalidOperationException("The company run was not found.");
        string note = guidance?.Trim() ?? "";
        if (note.Length == 0) return Task.FromResult(run);

        run = run with
        {
            Guidance = AppendGuidance(run.Guidance, note),
            Messages = [.. run.Messages, GuidanceMessage(note)],
        };
        runs.Save(run);
        Notify();
        return Task.FromResult(run);
    }

    /// <summary>Pauses after the current unit. An empty note still pauses.</summary>
    public Task<CompanyRun> PauseAsync(
        CompanyStore store,
        string runId,
        string? guidance = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentException.ThrowIfNullOrWhiteSpace(runId);

        var runs = new CompanyRunStore(store.Root);
        CompanyRun run = runs.Load(runId)
            ?? throw new InvalidOperationException("The company run was not found.");
        string note = string.IsNullOrWhiteSpace(guidance)
            ? "The CEO paused the run after the current unit."
            : guidance.Trim();
        bool running = IsRunning(run.CompanyId);

        run = run with
        {
            Guidance = AppendGuidance(run.Guidance, note),
            Messages = [.. run.Messages, GuidanceMessage(note)],
            InterruptRequested = running && run.Phase == CompanyPhase.Executing,
            Phase = !running && run.Phase == CompanyPhase.Executing
                ? CompanyPhase.Paused
                : run.Phase,
        };
        runs.Save(run);
        Notify();
        return Task.FromResult(run);
    }

    /// <summary>
    /// Adds guidance for one unit. It is included in that unit's next prompt and
    /// recorded in the timeline. It does not pause a running run.
    /// </summary>
    public Task<CompanyRun> SendUnitGuidanceAsync(
        CompanyStore store,
        string runId,
        string unitId,
        string guidance,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentException.ThrowIfNullOrWhiteSpace(runId);
        ArgumentException.ThrowIfNullOrWhiteSpace(unitId);

        var runs = new CompanyRunStore(store.Root);
        CompanyRun run = runs.Load(runId)
            ?? throw new InvalidOperationException("The company run was not found.");
        string note = guidance?.Trim() ?? "";
        if (note.Length == 0) return Task.FromResult(run);

        CompanyDocument company = store.Load();
        string unitName = company.Unit(unitId)?.Name ?? unitId;
        var map = new Dictionary<string, string>(
            run.UnitGuidance, StringComparer.OrdinalIgnoreCase);
        map[unitId] = AppendGuidance(
            map.TryGetValue(unitId, out string? existing) ? existing : "",
            note);

        run = run with
        {
            UnitGuidance = map,
            Messages =
            [
                .. run.Messages,
                new CompanyMessage
                {
                    Kind = CompanyMessageKind.Guidance,
                    Subject = $"CEO guidance — {unitName}",
                    Body = note,
                },
            ],
        };
        runs.Save(run);
        Notify();
        return Task.FromResult(run);
    }

    /// <summary>
    /// Publishes a completed run now. Used for the Publish now button after a
    /// run finished or its publish was held, without asking for a second decision.
    /// </summary>
    public async Task<CompanyRun> PublishCompletedAsync(
        CompanyStore store,
        string runId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentException.ThrowIfNullOrWhiteSpace(runId);

        CompanyDocument company = store.Load();
        if (!company.Repository.IsConfigured)
            throw new InvalidOperationException("The company has no repository configured.");
        var runs = new CompanyRunStore(store.Root);
        CompanyRun run = runs.Load(runId)
            ?? throw new InvalidOperationException("The company run was not found.");
        if (run.Phase != CompanyPhase.Completed)
            throw new InvalidOperationException("Only a completed run can be published now.");
        if (run.IsPublished) return run;

        using var scope = scopes.CreateScope();
        CompanyRepositoryResult published = await PublishRunAsync(
            scope.ServiceProvider, store, company, run, cancellationToken)
            .ConfigureAwait(false);
        company = company with { Repository = published.Repository };
        store.Save(company);
        run = published.Ok
            ? run with
            {
                Phase = CompanyPhase.Completed,
                PendingDecision = null,
                PublishedUtc = DateTimeOffset.UtcNow,
                PublishedCommit = published.Repository.LastCommit,
                Messages = [.. run.Messages, PublishMessage(published)],
            }
            : run with
            {
                Phase = CompanyPhase.AwaitingDecision,
                PendingDecision = PublishDecision(company, run, published.Message),
                Messages = [.. run.Messages, PublishMessage(published)],
            };
        runs.Save(run);
        Notify();
        return run;
    }

    /// <summary>
    /// Turns a completed, unpublished run into a CEO publish decision. Used for
    /// runs finished before publish became part of the flow.
    /// </summary>
    public Task<CompanyRun> RequestPublishDecisionAsync(
        CompanyStore store,
        string runId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentException.ThrowIfNullOrWhiteSpace(runId);

        CompanyDocument company = store.Load();
        if (!company.Repository.IsConfigured)
            throw new InvalidOperationException("The company has no repository configured.");
        var runs = new CompanyRunStore(store.Root);
        CompanyRun run = runs.Load(runId)
            ?? throw new InvalidOperationException("The company run was not found.");
        if (run.Phase != CompanyPhase.Completed)
            throw new InvalidOperationException("Only a completed run can request a publish decision.");

        run = run with
        {
            Phase = CompanyPhase.AwaitingDecision,
            PendingDecision = PublishDecision(company, run, ""),
            Messages =
            [
                .. run.Messages,
                new CompanyMessage
                {
                    Kind = CompanyMessageKind.Decision,
                    Subject = "Publish requested",
                    Body = "The CEO asked for a publish decision on this run.",
                },
            ],
        };
        runs.Save(run);
        Notify();
        return Task.FromResult(run);
    }

    /// <summary>Resumes a paused, stopped or failed run with optional new guidance.</summary>
    public async Task<CompanyRun> ResumeAsync(
        CompanyStore store,
        string runId,
        string? guidance = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentException.ThrowIfNullOrWhiteSpace(runId);

        var runs = new CompanyRunStore(store.Root);
        CompanyRun run = runs.Load(runId)
            ?? throw new InvalidOperationException("The company run was not found.");
        if (run.Phase is CompanyPhase.Completed
            or CompanyPhase.AwaitingApproval
            or CompanyPhase.AwaitingDecision
            or CompanyPhase.Planning)
        {
            throw new InvalidOperationException(
                $"The run is {run.Phase} and cannot resume.");
        }

        string note = guidance?.Trim() ?? "";
        run = run with
        {
            Phase = CompanyPhase.Executing,
            PendingDecision = null,
            InterruptRequested = false,
            Error = null,
            Guidance = AppendGuidance(run.Guidance, note),
            Messages = note.Length > 0
                ? [.. run.Messages, GuidanceMessage(note)]
                : run.Messages,
        };
        runs.Save(run);
        Notify();
        return await ExecuteAsync(store, run.Id, cancellationToken).ConfigureAwait(false);
    }

    private async Task<CompanyRun> HandleFailureAsync(
        CompanyStore store,
        CompanyDocument company,
        CompanyRun run,
        CompanyTask task,
        UnitRun result,
        CompanyRunStore runs,
        ICompanyAgentInvoker invoker,
        CancellationToken cancellationToken)
    {
        string unitName = company.Unit(task.UnitId)?.Name ?? task.Title;
        string error = string.IsNullOrWhiteSpace(result.Error)
            ? $"{unitName} produced no deliverable."
            : result.Error;

        CompanyTask failedTask = task with
        {
            Status = CompanyTaskStatus.Failed,
            Attempts = task.Attempts + 1,
            LastError = error,
        };
        run = ReplaceTask(run, task.Id, failedTask) with
        {
            CurrentUnitId = null,
            CurrentActivity = "",
            Messages = [.. run.Messages, .. result.Messages],
            ArtifactPaths = [.. run.ArtifactPaths.Union(
                result.Artifacts, StringComparer.OrdinalIgnoreCase)],
        };
        runs.Save(run);
        Notify();

        CompanyRole? executive = company.ExecutiveRole;
        StudioAgentDefinition? eaAgent = executive is null ? null : FindAgent(store, executive);
        bool eaMayDecide =
            company.Autonomy.FailureHandling == CompanyFailureHandling.EaDecides
            && executive is { Authority: CompanyAuthority.Decide }
            && eaAgent is not null;

        int maxRetries = Math.Clamp(company.Autonomy.MaxRetries, 0, 1);
        string eaReview = "";
        if (executive is not null && eaAgent is not null)
        {
            try
            {
                eaReview = await EaFailureDecisionAsync(
                    company, store, run, failedTask, error, executive, eaAgent, invoker,
                    cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                eaReview =
                    $"The Executive Assistant could not review the failure: {ex.Message}";
            }

            run = run with
            {
                Messages =
                [
                    .. run.Messages,
                    new CompanyMessage
                    {
                        FromRoleId = executive.Id,
                        Kind = CompanyMessageKind.Decision,
                        Subject = "Executive Assistant failure review",
                        Body = eaReview,
                        TaskId = task.Id,
                    },
                ],
            };
            runs.Save(run);
            Notify();
        }

        if (eaMayDecide
            && failedTask.Retries < maxRetries
            && !string.IsNullOrWhiteSpace(eaReview))
        {
            string decision = eaReview;
            string normalized = decision.ToLowerInvariant();

            if (normalized.Contains("retry", StringComparison.Ordinal))
            {
                string change = ExtractChangeNote(decision);
                run = ReplaceTask(run, task.Id, failedTask with
                {
                    Status = CompanyTaskStatus.Pending,
                    Retries = failedTask.Retries + 1,
                }) with
                {
                    Guidance = AppendGuidance(run.Guidance, change),
                    Messages =
                    [
                        .. run.Messages,
                        new CompanyMessage
                        {
                            FromRoleId = executive!.Id,
                            Kind = CompanyMessageKind.Decision,
                            Subject = "Executive Assistant retry decision",
                            Body = decision,
                            TaskId = task.Id,
                        },
                    ],
                };
                runs.Save(run);
                Notify();
                return run;
            }

            if (normalized.Contains("continue", StringComparison.Ordinal))
            {
                run = ReplaceTask(run, task.Id, failedTask with
                {
                    Status = CompanyTaskStatus.Done,
                    Result = string.IsNullOrWhiteSpace(failedTask.Result)
                        ? "The Executive Assistant continued after a failed deliverable."
                        : failedTask.Result,
                }) with
                {
                    Messages =
                    [
                        .. run.Messages,
                        new CompanyMessage
                        {
                            FromRoleId = executive!.Id,
                            Kind = CompanyMessageKind.Decision,
                            Subject = "Executive Assistant continued after a failure",
                            Body = decision,
                            TaskId = task.Id,
                        },
                    ],
                };
                runs.Save(run);
                Notify();
                return run;
            }

            if (normalized.Contains("stop", StringComparison.Ordinal))
            {
                run = run with
                {
                    Phase = CompanyPhase.Failed,
                    PendingDecision = null,
                    Error = $"The Executive Assistant stopped after {unitName}: {error}",
                    Messages =
                    [
                        .. run.Messages,
                        new CompanyMessage
                        {
                            FromRoleId = executive!.Id,
                            Kind = CompanyMessageKind.Decision,
                            Subject = "Executive Assistant stopped the run",
                            Body = decision,
                            TaskId = task.Id,
                        },
                    ],
                };
                runs.Save(run);
                Notify();
                return run;
            }
        }

        run = run with
        {
            Phase = CompanyPhase.AwaitingDecision,
            PendingDecision = FailureDecision(company, failedTask, error, result.Artifacts) with
            {
                Recommendation = string.IsNullOrWhiteSpace(eaReview)
                    ? "Retry once with a stricter prompt, or stop and change the directive."
                    : Truncate(eaReview, 1200),
            },
        };
        runs.Save(run);
        Notify();
        return run;
    }

    private static (CompanyUnit Unit, CompanyTask Task)? PendingUnitGate(
        CompanyDocument company,
        CompanyRun run)
    {
        // Check every completed unit, not just the last one. A recovered or
        // migrated run can have several completed units and an unapproved gate
        // from earlier in the order.
        foreach (CompanyTask task in run.Tasks)
        {
            if (task.Status != CompanyTaskStatus.Done) continue;
            CompanyUnit? unit = company.Unit(task.UnitId);
            if (unit is null || !unit.RequiresCeoApproval) continue;
            if (run.ApprovedUnitIds.Contains(unit.Id, StringComparer.OrdinalIgnoreCase))
                continue;
            return (unit, task);
        }

        return null;
    }

    private static CompanyDecision UnitGateDecision(CompanyUnit unit, CompanyTask task) =>
        new()
        {
            Kind = CompanyDecisionKind.UnitGate,
            UnitId = unit.Id,
            Subject = $"Approve the {unit.Name} deliverable",
            Question = "Approve this unit and continue, or send it back with feedback?",
            Recommendation = string.IsNullOrWhiteSpace(unit.AcceptanceCriteria)
                ? "Review the deliverable before the next unit runs."
                : unit.AcceptanceCriteria,
            Proposal = task.Result,
            Context = task.Deliverable,
            ArtifactPaths = [.. task.ArtifactPaths],
            Options = ["Approve and continue", "Send back with feedback"],
        };

    private static CompanyDecision FailureDecision(
        CompanyDocument company,
        CompanyTask task,
        string error,
        IReadOnlyList<string> artifacts)
    {
        string unitName = company.Unit(task.UnitId)?.Name ?? task.Title;
        return new CompanyDecision
        {
            Kind = CompanyDecisionKind.Failure,
            UnitId = task.UnitId,
            Subject = $"{unitName} failed",
            Question = "Retry the unit, skip it, or stop the run?",
            Recommendation = "Retry once with a stricter prompt, or stop and change the directive.",
            Proposal = task.Result,
            Context = error,
            ArtifactPaths = [.. artifacts],
            Options = ["Retry the unit", "Skip the unit", "Stop the run"],
        };
    }

    private static CompanyDecision PublishDecision(
        CompanyDocument company,
        CompanyRun run,
        string error)
    {
        string? prototype = run.ArtifactPaths.FirstOrDefault(path =>
            path.EndsWith("prototype/index.html", StringComparison.OrdinalIgnoreCase));
        return new CompanyDecision
        {
            Kind = CompanyDecisionKind.Publish,
            Subject = "Publish this cycle?",
            Question = "Publish the deliverable and README/showcase updates to the company "
                + "repository now, or hold it and publish later?",
            Recommendation = string.IsNullOrWhiteSpace(error)
                ? "Publish now. The game, README entry and showcase card are updated together."
                : "The publish attempt failed: " + error,
            Context = company.Repository.Url,
            ArtifactPaths = prototype is null ? [] : [prototype],
            Options = ["Publish now", "Hold publish"],
        };
    }

    private static CompanyMessage PublishMessage(CompanyRepositoryResult published) => new()
    {
        Kind = published.Ok ? CompanyMessageKind.Approval : CompanyMessageKind.Note,
        Subject = published.Ok ? "Published to the repository" : "Publish failed",
        Body = published.Message
            + (string.IsNullOrWhiteSpace(published.Repository.LastCommit)
                ? ""
                : $" Commit {published.Repository.LastCommit}."),
    };

    private static async Task<CompanyRepositoryResult> PublishRunAsync(
        IServiceProvider services,
        CompanyStore store,
        CompanyDocument company,
        CompanyRun run,
        CancellationToken cancellationToken)
    {
        ICompanyRepositoryPublisher? publisher = services
            .GetService<ICompanyRepositoryPublisher>();
        if (publisher is null)
        {
            return new CompanyRepositoryResult(
                false, "Repository publishing is not available.", company.Repository);
        }

        return await publisher.PublishAsync(store, company, run, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<string> EaPublishDecisionAsync(
        CompanyDocument company,
        CompanyStore store,
        CompanyRun run,
        CompanyRole executive,
        StudioAgentDefinition eaAgent,
        ICompanyAgentInvoker invoker,
        CancellationToken cancellationToken)
    {
        string report = run.Messages
            .LastOrDefault(message =>
                message.Kind == CompanyMessageKind.Report
                && message.Subject.Equals(
                    "Executive report", StringComparison.OrdinalIgnoreCase))?.Body
            ?? "";
        string prompt =
            $"The run is complete. The company repository is {company.Repository.Url}.\n\n"
            + (report.Length > 0
                ? $"Executive report:\n{Truncate(report, 5000)}\n\n"
                : "")
            + "Decide whether to publish this cycle. Approve only when the deliverable "
            + "is complete, the repository README is updated, and nothing external or "
            + "over budget is involved. Reply with exactly one line: "
            + "PUBLISH: approve or PUBLISH: hold.";
        string answer = await invoker.RunAsync(
            new CompanyAgentRequest(
                company, store, executive, company.Unit(executive.UnitId), eaAgent,
                run.Directive, prompt, AllowTools: false,
                Transcript: RoleTranscript(store, run, company, executive)),
            cancellationToken).ConfigureAwait(false);
        return IsEmptyAnswer(answer) ? "PUBLISH: hold" : answer.Trim();
    }

    private async Task<string> EaStartDecisionAsync(
        CompanyDocument company,
        CompanyStore store,
        CompanyRun run,
        CompanyRole executive,
        StudioAgentDefinition eaAgent,
        ICompanyAgentInvoker invoker,
        CancellationToken cancellationToken)
    {
        string prompt =
            $"The CEO asked the company to: {run.Directive}\n\n"
            + $"The plan is:\n{PlanText(run.Plan)}\n\n"
            + "Decide whether to start this run now or ask the CEO first. Start only "
            + "when the work is internal, the plan fits the company mission, and "
            + "nothing external or over budget is involved. You may not grant "
            + "external access or extra spend. Reply with exactly one line: "
            + "START: approve or START: ask CEO.";
        string answer = await invoker.RunAsync(
            new CompanyAgentRequest(
                company, store, executive, company.Unit(executive.UnitId), eaAgent,
                run.Directive, prompt, AllowTools: false,
                Transcript: RoleTranscript(store, run, company, executive)),
            cancellationToken).ConfigureAwait(false);
        return IsEmptyAnswer(answer) ? "START: ask CEO" : answer.Trim();
    }

    private async Task<string> EaFailureDecisionAsync(
        CompanyDocument company,
        CompanyStore store,
        CompanyRun run,
        CompanyTask task,
        string error,
        CompanyRole executive,
        StudioAgentDefinition eaAgent,
        ICompanyAgentInvoker invoker,
        CancellationToken cancellationToken)
    {
        string unitName = company.Unit(task.UnitId)?.Name ?? task.Title;
        string prompt =
            $"The {unitName} unit failed.\n\n"
            + $"Error: {error}\n\n"
            + (string.IsNullOrWhiteSpace(task.AcceptanceCriteria)
                ? ""
                : $"Acceptance criteria: {task.AcceptanceCriteria}\n\n")
            + $"The CEO's directive is: {run.Directive}\n\n"
            + "Decide what to do. You may retry once with a specific change, continue "
            + "and record the gap, stop the run, or ask the CEO. If the error is a model "
            + "timeout or no available model, recommend retrying with tools off, changing "
            + "the model, or asking the CEO. If the directive or concept is ambiguous, ask "
            + "the CEO one to three short clarification questions. You may not grant "
            + "external access or extra spend. Reply with one line: DECISION: retry, "
            + "DECISION: continue, DECISION: stop, or DECISION: ask CEO. If you retry, "
            + "add a second line starting with CHANGE:. If you ask the CEO, add a line "
            + "starting with QUESTIONS:.";
        string answer = await invoker.RunAsync(
            new CompanyAgentRequest(
                company, store, executive, company.Unit(executive.UnitId), eaAgent,
                run.Directive, prompt, AllowTools: false,
                Transcript: RoleTranscript(store, run, company, executive)),
            cancellationToken).ConfigureAwait(false);
        return IsEmptyAnswer(answer) ? "DECISION: ask CEO" : answer.Trim();
    }

    private static CompanyMessage GuidanceMessage(string body) => new()
    {
        Kind = CompanyMessageKind.Guidance,
        Subject = "CEO guidance",
        Body = body,
    };

    private static string AppendGuidance(string current, string note)
    {
        if (string.IsNullOrWhiteSpace(note)) return current;
        string line = "- " + note.Trim();
        return string.IsNullOrWhiteSpace(current) ? line : current + "\n" + line;
    }

    private static string ExtractChangeNote(string decision)
    {
        string? change = decision
            .Split('\n')
            .Select(line => line.Trim())
            .FirstOrDefault(line =>
                line.StartsWith("CHANGE:", StringComparison.OrdinalIgnoreCase));
        return change is null
            ? ""
            : change["CHANGE:".Length..].Trim();
    }

    private static string AcceptanceText(CompanyTask task)
    {
        var text = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(task.AcceptanceCriteria))
            text.AppendLine(task.AcceptanceCriteria.Trim());
        foreach (string item in task.AcceptanceChecklist.Where(item =>
            !string.IsNullOrWhiteSpace(item)))
        {
            text.AppendLine("- " + item.Trim());
        }
        return text.ToString().Trim();
    }

    private static string RepositoryPrompt(CompanyDocument company)
    {
        if (!company.Repository.IsConfigured) return "";
        string branch = company.Repository.BranchOrDefault;
        string where = branch.Length > 0
            ? $"on branch {branch}"
            : "on the repository's default branch";
        return "Company git repository: the working copy is the local folder "
            + $"'Repository' inside the company workspace, {where}. The repository "
            + "structure is yours to decide: follow any structure named in the company "
            + "mission, or put each deliverable in a clear, self-describing folder with "
            + "its own short README. Keep the root README up to date with the deliverable "
            + "name, a one-line description and how to use it. Write only the deliverable, "
            + "its notes and the relevant README; do not touch unrelated files. Use "
            + "relative paths.\n\n";
    }

    private static string PriorWorkContext(
        CompanyRun run,
        string unitId)
    {
        var text = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(run.LockedConcept))
        {
            text.AppendLine("Locked concept (do not replace it):");
            text.AppendLine(run.LockedConcept.Trim());
            text.AppendLine();
        }

        if (!string.IsNullOrWhiteSpace(run.Guidance))
        {
            text.AppendLine("CEO guidance for the remaining units:");
            text.AppendLine(run.Guidance.Trim());
            text.AppendLine();
        }

        if (run.UnitGuidance.TryGetValue(unitId, out string? unitNote)
            && !string.IsNullOrWhiteSpace(unitNote))
        {
            text.AppendLine("CEO guidance for this unit:");
            text.AppendLine(unitNote.Trim());
            text.AppendLine();
        }

        List<CompanyTask> completed =
        [
            .. run.Tasks.Where(task =>
                task.Status == CompanyTaskStatus.Done
                && !string.Equals(
                    task.UnitId, unitId, StringComparison.OrdinalIgnoreCase)),
        ];
        if (completed.Count == 0) return text.ToString().Trim();

        text.AppendLine("Completed units (build on this work; do not invent a different concept):");
        foreach (CompanyTask task in completed)
        {
            text.AppendLine($"- {task.Title} ({task.UnitId})");
            if (!string.IsNullOrWhiteSpace(task.Result))
            {
                text.AppendLine("  Summary: "
                    + Truncate(task.Result, 1600).Replace("\n", "\n  "));
            }
            if (task.ArtifactPaths.Count > 0)
            {
                text.AppendLine("  Artifacts: " + string.Join(", ", task.ArtifactPaths));
            }
        }

        return text.ToString().Trim();
    }

    private static string ExtractConcept(string result)
    {
        if (string.IsNullOrWhiteSpace(result)) return "";
        string text = result.Trim();

        // Ideation reports often open with a note about a missing artifact or a
        // conflict. Prefer the recommendation/selected section so the locked
        // concept starts with the chosen concept, not with bookkeeping.
        string[] markers =
        [
            "## Recommendation",
            "**Recommended:",
            "Recommended:",
            "Recommendation:",
            "## Selected concept",
            "Selected concept",
            "LOCKED CONCEPT",
            "Locked concept",
        ];
        foreach (string marker in markers)
        {
            int index = text.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (index > 0)
            {
                text = text[index..];
                break;
            }
        }

        return Truncate(text.Trim(), 1200);
    }

    private static StudioAgentDefinition? FindAgent(CompanyStore store, CompanyRole role)
    {
        if (string.IsNullOrWhiteSpace(role.AgentId)) return null;
        return store.Agents.Load().Agents.FirstOrDefault(agent =>
            string.Equals(agent.Id, role.AgentId, StringComparison.OrdinalIgnoreCase));
    }

    private static string PlanText(CompanyPlan? plan)
    {
        if (plan is null) return "(no plan)";
        var text = new StringBuilder(plan.Summary);
        foreach (CompanyTask task in plan.Tasks)
            text.AppendLine().Append($"- {task.Title}: {task.Deliverable}");
        return text.ToString();
    }

    private static string ResultsText(CompanyRun run) =>
        string.Join(
            "\n\n",
            run.Tasks.Select(task =>
                $"### {task.Title} ({task.Status})\n{task.Result}\n"
                + $"Artifacts: {string.Join(", ", task.ArtifactPaths)}"));

    private static string PreviousContext(CompanyStore store, CompanyRun previous)
    {
        var text = new StringBuilder();
        text.AppendLine($"Cycle {previous.Cycle}: {previous.Directive}");
        string? report = ReadPreviousReport(store, previous);
        if (!string.IsNullOrWhiteSpace(report))
        {
            text.AppendLine("Executive report:");
            text.AppendLine(Truncate(report, 8000));
        }
        string? qaPath = previous.ArtifactPaths.FirstOrDefault(path =>
            path.Contains("unit-qa", StringComparison.OrdinalIgnoreCase)
            && path.EndsWith(".md", StringComparison.OrdinalIgnoreCase));
        if (qaPath is not null)
        {
            try
            {
                string full = CompanyArtifacts.Resolve(store, qaPath);
                if (File.Exists(full))
                {
                    text.AppendLine("Previous QA report:");
                    text.AppendLine(Truncate(File.ReadAllText(full), 4000));
                }
            }
            catch
            {
                // The artifact path is still in the list below.
            }
        }
        if (previous.ArtifactPaths.Count > 0)
        {
            text.AppendLine("Artifacts:");
            text.AppendLine(string.Join("\n", previous.ArtifactPaths));
        }
        return text.ToString().Trim();
    }

    private static string? ReadPreviousReport(CompanyStore store, CompanyRun previous)
    {
        string? relative = previous.ArtifactPaths.FirstOrDefault(path =>
            path.EndsWith("exec-report.md", StringComparison.OrdinalIgnoreCase));
        if (relative is not null)
        {
            try
            {
                string full = CompanyArtifacts.Resolve(store, relative);
                if (File.Exists(full)) return File.ReadAllText(full);
            }
            catch
            {
                // Fall through to the message body.
            }
        }

        return previous.Messages.LastOrDefault(message =>
            message.Kind == CompanyMessageKind.Report
            && message.Subject.Contains("report", StringComparison.OrdinalIgnoreCase))?.Body
            ?? previous.Messages.LastOrDefault(message =>
                message.Kind == CompanyMessageKind.Report)?.Body;
    }

    private static string Truncate(string text, int max) =>
        text.Length <= max ? text : text[..max].TrimEnd() + "\n[truncated]";

    private static bool IsEmptyAnswer(string text) =>
        string.IsNullOrWhiteSpace(text)
        || (text.StartsWith("Role '", StringComparison.Ordinal)
            && text.Contains("produced no text", StringComparison.OrdinalIgnoreCase))
        || (text.StartsWith("Agent '", StringComparison.Ordinal)
            && text.Contains("produced no text", StringComparison.OrdinalIgnoreCase));

    private static bool LooksLikeHtml(string text) =>
        text.Contains("<html", StringComparison.OrdinalIgnoreCase)
        || text.Contains("<!doctype html", StringComparison.OrdinalIgnoreCase)
        || text.Contains("<canvas", StringComparison.OrdinalIgnoreCase);

    private static string NormalizeHtml(string text)
    {
        string trimmed = (text ?? "").Trim();
        if (!trimmed.StartsWith("```", StringComparison.Ordinal)) return trimmed;

        int firstLine = trimmed.IndexOf('\n');
        if (firstLine < 0) return trimmed;
        string body = trimmed[(firstLine + 1)..];
        int lastFence = body.LastIndexOf("```", StringComparison.Ordinal);
        return lastFence >= 0 ? body[..lastFence].Trim() : body.Trim();
    }

    private static CompanyRun ReplaceTask(
        CompanyRun run,
        string taskId,
        CompanyTask replacement) =>
        run with
        {
            Tasks =
            [
                .. run.Tasks.Select(task =>
                    string.Equals(task.Id, taskId, StringComparison.OrdinalIgnoreCase)
                        ? replacement
                        : task),
            ],
        };

    private void Notify() => Changed?.Invoke();

    private void CaptureTranscript(
        CompanyStore store,
        string runId,
        string unitId,
        int attempt,
        CompanyTranscriptEntry entry)
    {
        try
        {
            CompanyTranscriptEntry tagged = entry with { Attempt = attempt };
            if (tagged.Partial)
            {
                CompanyTranscriptStore.WriteLive(store.Root, runId, unitId, tagged);
            }
            else
            {
                CompanyTranscriptStore.Append(store.Root, runId, unitId, tagged);
                CompanyTranscriptStore.ClearLive(store.Root, runId, unitId);
            }
            Notify();
        }
        catch
        {
            // Transcript capture must never abort a running agent turn.
        }
    }

    private Action<CompanyTranscriptEntry>? RoleTranscript(
        CompanyStore store,
        CompanyRun run,
        CompanyDocument company,
        CompanyRole? role,
        int attempt = 0)
    {
        if (role is null || company.Unit(role.UnitId) is not { } unit) return null;
        return entry => CaptureTranscript(store, run.Id, unit.Id, attempt, entry);
    }

    private sealed record UnitRun(
        IReadOnlyList<string> Artifacts,
        IReadOnlyList<CompanyMessage> Messages,
        string Summary,
        bool Succeeded,
        string Error);
}
