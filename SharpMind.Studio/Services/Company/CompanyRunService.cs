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
        return await PlanRunAsync(
            store, company, run, runs, invoker,
            previous is null ? "" : PreviousContext(store, previous),
            cancellationToken).ConfigureAwait(false);
    }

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
                    AllowTools: false),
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
                    run.Directive, prompt, AllowTools: false),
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

        CompanyRun run = existing with
        {
            Phase = CompanyPhase.Executing,
            ApprovedUtc = existing.ApprovedUtc ?? DateTimeOffset.UtcNow,
        };
        runs.Save(run);
        Notify();

        try
        {
            foreach (CompanyTask task in run.Tasks.ToList())
            {
                cts.Token.ThrowIfCancellationRequested();
                if (task.Status == CompanyTaskStatus.Done) continue;

                run = ReplaceTask(run, task.Id, task with { Status = CompanyTaskStatus.Running });
                runs.Save(run);
                Notify();

                UnitRun result = await RunUnitAsync(
                    store, company, run, task, invoker, cts.Token).ConfigureAwait(false);

                run = ReplaceTask(run, task.Id, task with
                {
                    Status = CompanyTaskStatus.Done,
                    Attempts = task.Attempts + 1,
                    Result = result.Summary,
                    ArtifactPaths = [.. result.Artifacts],
                }) with
                {
                    Messages = [.. run.Messages, .. result.Messages],
                    ArtifactPaths = [.. run.ArtifactPaths.Union(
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
                    + $"The plan was:\n{PlanText(run.Plan)}\n\n"
                    + $"The unit results are:\n{ResultsText(run)}\n\n"
                    + "Write the executive report for the CEO. Cover what was produced, "
                    + "the artifact paths, what is still weak, and the next decision. "
                    + "Keep it concise.";
                string report = await invoker.RunAsync(
                    new CompanyAgentRequest(
                        company, store, executive, company.Unit(executive.UnitId), eaAgent,
                        run.Directive, prompt, AllowTools: false),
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

            run = run with
            {
                Phase = CompanyPhase.Completed,
                CompletedUtc = DateTimeOffset.UtcNow,
            };
            runs.Save(run);

            // The first run is the one that needs a CEO plan approval. Later
            // directives can use the established plan shape.
            if (company.RequireCeoPlanApproval)
            {
                store.Save(company with { RequireCeoPlanApproval = false });
            }

            Notify();
            return run;
        }
        catch (OperationCanceledException)
        {
            run = run with { Phase = CompanyPhase.Stopped, Error = "Stopped." };
            runs.Save(run);
            Notify();
            return run;
        }
        catch (Exception ex)
        {
            run = run with { Phase = CompanyPhase.Failed, Error = ex.Message };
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
        CancellationToken cancellationToken)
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

        var messages = new List<CompanyMessage>();
        var artifacts = new List<string>();
        var summaries = new List<string>();
        string runRoot = $"Artifacts/{run.Id}";

        foreach (CompanyRole role in members)
        {
            cancellationToken.ThrowIfCancellationRequested();
            StudioAgentDefinition? agent = FindAgent(store, role);
            if (agent is null)
            {
                messages.Add(new CompanyMessage
                {
                    Kind = CompanyMessageKind.Note,
                    Subject = $"{role.Title} has no agent",
                    Body = "The role points at an agent that is not in the company roster.",
                    TaskId = task.Id,
                });
                continue;
            }

            bool prototype =
                string.Equals(unit.Id, "unit-engineering", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(role.Id, unit.ManagerRoleId, StringComparison.OrdinalIgnoreCase);
            string artifactPath = prototype
                ? $"{runRoot}/prototype/index.html"
                : $"{runRoot}/{unit.Id}/{role.Id}.md";

            string prompt =
                $"Company directive: {run.Directive}\n\n"
                + $"Unit task: {task.Title} — {task.Description}\n\n"
                + $"Your role: {role.Title}. {role.DeliverableScope}\n\n"
                + (prototype
                    ? "Produce a tiny playable prototype as one self-contained HTML file "
                      + "using canvas 2D. No external assets, no libraries, no network. "
                      + "Use keyboard controls, a score, a win/lose state and restart. "
                      + $"Write it with the WriteFile tool to {runRoot}/prototype/index.html. "
                    : $"Write your deliverable with the WriteFile tool to {artifactPath}. ")
                + "Keep it focused and short. Return a 3-5 line summary of what you produced.";

            string result = await invoker.RunAsync(
                new CompanyAgentRequest(
                    company, store, role, unit, agent, run.Directive, prompt),
                cancellationToken).ConfigureAwait(false);

            if (IsEmptyAnswer(result))
            {
                string existingPath = CompanyArtifacts.Resolve(store, artifactPath);
                result = File.Exists(existingPath) && new FileInfo(existingPath).Length > 0
                    ? await File.ReadAllTextAsync(existingPath, cancellationToken)
                        .ConfigureAwait(false)
                    : $"{role.Title} returned no text for this task.";
            }

            bool looksHtml = LooksLikeHtml(result);
            if (looksHtml) artifactPath = $"{runRoot}/prototype/index.html";
            CompanyArtifacts.Ensure(store, artifactPath, result);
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
            && members.Any(role => !string.Equals(role.Id, manager.Id, StringComparison.OrdinalIgnoreCase))
            && FindAgent(store, manager) is { } managerAgent)
        {
            string synthesisPrompt =
                $"Company directive: {run.Directive}\n\n"
                + $"Your unit task: {task.Title} — {task.Description}\n\n"
                + $"Your team reported:\n{string.Join("\n\n", summaries)}\n\n"
                + "Consolidate the team's work into the unit deliverable. Keep the "
                + "artifact paths. Point out any gap. Return a short summary; the "
                + "orchestrator will save it.";
            string synthesis = await invoker.RunAsync(
                new CompanyAgentRequest(
                    company, store, manager, unit, managerAgent,
                    run.Directive, synthesisPrompt, AllowTools: false),
                cancellationToken).ConfigureAwait(false);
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

        return new UnitRun(
            [.. artifacts.Distinct(StringComparer.OrdinalIgnoreCase)],
            messages,
            string.Join("\n\n", summaries));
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

    private sealed record UnitRun(
        IReadOnlyList<string> Artifacts,
        IReadOnlyList<CompanyMessage> Messages,
        string Summary);
}
