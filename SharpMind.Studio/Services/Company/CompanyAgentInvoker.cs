using System.Text;
using SharpMind.Inference.Chat;
using SharpMind.Studio.Core.Agents;
using SharpMind.Studio.Core.Chat;
using SharpMind.Studio.Core.Company;
using SharpMind.Studio.Core.Inference;
using SharpMind.Studio.Core.OpenRouter;
using SharpMind.Studio.Services.Chat;

namespace SharpMind.Studio.Services.Company;

/// <summary>Everything one company role needs for one task.</summary>
public sealed record CompanyAgentRequest(
    CompanyDocument Company,
    CompanyStore Store,
    CompanyRole Role,
    CompanyUnit? Unit,
    StudioAgentDefinition Agent,
    string Directive,
    string Task,
    bool AllowTools = true,
    LoadedStudioModel? CurrentModel = null,
    ResolvedInference? CurrentProfile = null,
    Action<string>? Status = null,
    Action<CompanyTranscriptEntry>? Transcript = null);

/// <summary>Runs one company role. Implemented by the local/remote invoker and faked in tests.</summary>
public interface ICompanyAgentInvoker
{
    Task<string> RunAsync(
        CompanyAgentRequest request,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Runs one company role on the first usable model target. Remote roles are the
/// normal path; a local target works when the caller already has a local model
/// loaded. Compute hosts are inference-only, so they cannot run company roles
/// that need file tools.
/// </summary>
public sealed class CompanyAgentInvoker(
    StudioAgentRunner localRunner,
    OpenRouterSettingsService openRouter,
    OpenRouterChatBackend remoteBackend) : ICompanyAgentInvoker
{
    // A remote or local role call should not hold the whole run forever. A full
    // single-file game can stream for more than ten minutes on a busy provider,
    // so allow 25 minutes; the tool-call budget stops a stuck agent loop.
    private static readonly TimeSpan RoleTimeout = TimeSpan.FromMinutes(25);

    public async Task<string> RunAsync(
        CompanyAgentRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        string prompt = BuildPrompt(request);
        var factory = new CompanyToolFactory(request.Company, request.Store.Root);
        var failures = new List<string>();

        request.Transcript?.Invoke(new CompanyTranscriptEntry
        {
            Kind = CompanyTranscriptKinds.User,
            RoleId = request.Role.Id,
            RoleTitle = request.Role.Title,
            Body = TrimText(request.Task, 12_000),
        });

        foreach (AgentModelChoice choice in request.Agent.EffectiveModelChain())
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(RoleTimeout);
            try
            {
                Task<string?> call = choice.Kind switch
                {
                    AgentModelKind.Inherit => request.CurrentModel is null
                        ? Task.FromResult<string?>(null)
                        : RunLocalAsync(
                            request, choice, prompt, factory, timeout.Token),
                    AgentModelKind.Local => RunLocalAsync(
                        request, choice, prompt, factory, timeout.Token),
                    AgentModelKind.Remote => RunRemoteAsync(
                        request, choice, prompt, factory, timeout.Token),
                    AgentModelKind.Compute => throw new NotSupportedException(
                        "A Compute host is inference-only and cannot run a company role "
                        + "that needs file tools. Use a local model or a remote provider."),
                    _ => Task.FromResult<string?>(null),
                };

                string? result = await call
                    .WaitAsync(RoleTimeout, cancellationToken)
                    .ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(result)) return result;
                failures.Add($"{ChoiceLabel(choice)}: no answer");
            }
            catch (TimeoutException)
            {
                var timedOut = new TimeoutException(
                    $"Role timed out after {RoleTimeout.TotalMinutes:0} minutes.");
                TryLogFailure(request, timedOut);
                failures.Add($"{ChoiceLabel(choice)}: timed out after "
                    + $"{RoleTimeout.TotalMinutes:0} minutes");
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                var timedOut = new TimeoutException(
                    $"Role timed out after {RoleTimeout.TotalMinutes:0} minutes.");
                TryLogFailure(request, timedOut);
                failures.Add($"{ChoiceLabel(choice)}: timed out after "
                    + $"{RoleTimeout.TotalMinutes:0} minutes");
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (UnauthorizedAccessException ex) when (request.AllowTools)
            {
                TryLogFailure(request, ex);
                request.Status?.Invoke(
                    "Remote tool access denied. Retrying the same model without tools...");
                try
                {
                    Task<string?> safeCall = RunRemoteAsync(
                        request with { AllowTools = false },
                        choice, prompt, factory, timeout.Token);
                    string? safeResult = await safeCall
                        .WaitAsync(RoleTimeout, cancellationToken)
                        .ConfigureAwait(false);
                    if (!string.IsNullOrWhiteSpace(safeResult)) return safeResult;
                    failures.Add($"{ChoiceLabel(choice)}: tools-off retry returned no answer");
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception safeEx)
                {
                    TryLogFailure(request, safeEx);
                    failures.Add($"{ChoiceLabel(choice)}: tools-off retry: "
                        + DescribeException(safeEx));
                }
            }
            catch (Exception ex)
            {
                TryLogFailure(request, ex);
                failures.Add($"{ChoiceLabel(choice)}: {DescribeException(ex)}");
            }
        }

        throw new InvalidOperationException(
            $"Company role '{request.Role.Title}' has no available model. Tried: "
            + (failures.Count == 0 ? "no targets" : string.Join(", ", failures))
            + ".");
    }

    private async Task<string?> RunLocalAsync(
        CompanyAgentRequest request,
        AgentModelChoice choice,
        string prompt,
        CompanyToolFactory factory,
        CancellationToken cancellationToken)
    {
        StudioAgentDefinition effective = request.Agent with
        {
            Rules = prompt,
            ModelChain = [choice],
            MaxToolCalls = Math.Max(1, request.Company.Budget.MaxToolCallsPerRole),
        };

        request.Status?.Invoke("Running the local model...");
        string? result = await localRunner.RunAsync(
            effective,
            request.Task,
            request.CurrentModel,
            request.CurrentProfile,
            cancellationToken,
            depth: 0,
            sessionId: null,
            sessionCommands: null,
            workMode: true,
            toolsFactory: request.AllowTools
                ? agent => factory.Build(agent, prompt)
                : _ => null,
            nestedDelegates: false).ConfigureAwait(false);

        if (!string.IsNullOrWhiteSpace(result))
        {
            request.Transcript?.Invoke(new CompanyTranscriptEntry
            {
                Kind = CompanyTranscriptKinds.Assistant,
                RoleId = request.Role.Id,
                RoleTitle = request.Role.Title,
                Body = TrimText(result, 24_000),
            });
        }

        return result;
    }

    private async Task<string?> RunRemoteAsync(
        CompanyAgentRequest request,
        AgentModelChoice choice,
        string prompt,
        CompanyToolFactory factory,
        CancellationToken cancellationToken)
    {
        string providerId = RemoteProviders.NormalizeId(choice.ProviderId);
        RemoteProviderPreset preset = RemoteProviders.Find(providerId);
        if (!openRouter.ConnectionFor(providerId).IsUsable) return null;

        string model = choice.Model?.Trim() ?? "";
        if (model.Length == 0) return null;

        var document = new ChatSessionDocument
        {
            Id = $"company-{Guid.NewGuid():n}",
            Name = request.Agent.Name,
            ModelPath = "openrouter",
            Provider = "openrouter",
            RemoteProvider = providerId,
            RemoteModel = model,
            FamilyId = providerId,
            FamilyName = preset.Name,
            Mode = "company",
            SystemPrompt = prompt,
            Messages =
            [
                ChatMessage.User(request.Task, "You"),
                ChatMessage.Agent("", request.Agent.Name),
            ],
            Overrides = new InferenceOverrides
            {
                Temperature = request.Agent.Temperature,
                Seed = request.Agent.Seed,
            },
        };
        ChatMessage assistant = document.Messages[^1];

        string? validation = remoteBackend.Validate(document);
        if (validation is not null)
            throw new InvalidOperationException(validation);

        int maxToolCalls = request.Agent.MaxToolCalls > 0
            ? Math.Min(
                request.Agent.MaxToolCalls,
                Math.Max(1, request.Company.Budget.MaxToolCallsPerRole))
            : Math.Max(1, request.Company.Budget.MaxToolCallsPerRole);

        void EmitTranscript(ChatTranscriptEvent evt)
        {
            int max = evt.Kind == CompanyTranscriptKinds.ToolResult ? 8_000 : 24_000;
            request.Transcript?.Invoke(new CompanyTranscriptEntry
            {
                Kind = evt.Kind,
                RoleId = request.Role.Id,
                RoleTitle = request.Role.Title,
                Name = evt.Name,
                Body = TrimText(evt.Body, max),
                Reasoning = TrimText(evt.Reasoning, 24_000),
                Turn = evt.Turn,
                Partial = evt.Partial,
            });
        }

        await remoteBackend.RunTurnAsync(
            new ChatBackendContext
            {
                Document = document,
                Assistant = assistant,
                UserText = request.Task,
                Agent = request.AllowTools
                    ? factory.Build(request.Agent, prompt)
                    : null,
                UseWorkToolGate = false,
                MaxToolCalls = maxToolCalls,
                SetStatus = status => request.Status?.Invoke(status),
                Transcript = EmitTranscript,
                Notify = () => { },
            },
            cancellationToken).ConfigureAwait(false);

        string answer = (document.Messages
            .LastOrDefault(message =>
                message.Role == ChatRole.Agent
                && !string.IsNullOrWhiteSpace(message.Content))?.Content
            ?? assistant.Content).Trim();
        return answer.Length == 0
            ? $"Role '{request.Role.Title}' produced no text."
            : answer;
    }

    private static string BuildPrompt(CompanyAgentRequest request)
    {
        CompanyDocument company = request.Company;
        var text = new StringBuilder();
        text.AppendLine($"You are {request.Role.Title} at {company.Name}.");
        if (!string.IsNullOrWhiteSpace(company.Mission))
            text.AppendLine($"Company mission: {company.Mission.Trim()}");
        if (!string.IsNullOrWhiteSpace(company.Principles))
            text.AppendLine($"Company principles: {company.Principles.Trim()}");
        if (request.Unit is { } unit)
        {
            text.AppendLine($"Your unit: {unit.Name}. {unit.Mission}".Trim());
        }
        if (!string.IsNullOrWhiteSpace(request.Role.DeliverableScope))
            text.AppendLine($"Your scope: {request.Role.DeliverableScope.Trim()}");
        if (!string.IsNullOrWhiteSpace(request.Agent.Specialty))
            text.AppendLine($"Your specialty: {request.Agent.Specialty.Trim()}");

        CompanyRole? manager = company.Role(request.Role.ReportsToRoleId);
        if (manager is not null)
            text.AppendLine($"You report to {manager.Title}.");

        text.AppendLine($"Your authority: {AuthorityText(request.Role.Authority)}");
        bool isExecutive = string.Equals(
            request.Role.Id, company.ExecutiveRoleId, StringComparison.OrdinalIgnoreCase);
        text.AppendLine(isExecutive
            ? "You are the bridge between the CEO and the teams. Managers report to you. "
              + "If you cannot make a decision safely, stop and ask the CEO through the "
              + "plan approval gate."
            : "Your manager is your bridge to the CEO. Escalate a decision you cannot "
              + "safely make to your manager, and the manager will take it to the CEO.");

        text.AppendLine($"Current company directive: {request.Directive.Trim()}");
        text.AppendLine();
        text.AppendLine("Company handbook:");
        text.AppendLine(Truncate(request.Store.ReadHandbook(), 6000));
        text.AppendLine(
            "Standing instructions in the handbook are permanent. Apply them to every "
            + "plan, report and publish decision; do not ask the CEO to repeat them.");
        text.AppendLine("Decisions:");
        text.AppendLine(Truncate(request.Store.ReadDecisions(), 3000));
        text.AppendLine();
        text.AppendLine(request.Agent.Rules);
        text.AppendLine();
        text.AppendLine(AgentPromptText.DelegatedTask);
        return text.ToString().Trim();
    }

    private static string AuthorityText(CompanyAuthority authority) => authority switch
    {
        CompanyAuthority.Decide =>
            "decide ordinary internal work yourself. External actions, spend, or a change "
            + "to the company mission always go to the CEO.",
        CompanyAuthority.AskForExternal =>
            "decide ordinary internal work. Any external action or spend must go to the CEO.",
        _ =>
            "decide ordinary internal work. If you are unsure, stop and ask the CEO. "
            + "External actions and spend always go to the CEO.",
    };

    private static string Truncate(string text, int max) =>
        string.IsNullOrWhiteSpace(text)
            ? "(none yet)"
            : text.Length <= max
                ? text.Trim()
                : text[..max].TrimEnd() + "\n[truncated]";

    private static string? TrimText(string? text, int max) =>
        string.IsNullOrEmpty(text) || text.Length <= max
            ? text
            : text[..max].TrimEnd() + "\n… (truncated)";

    private static string ChoiceLabel(AgentModelChoice choice) => choice.Kind switch
    {
        AgentModelKind.Inherit => "inherit",
        AgentModelKind.Local => $"local {choice.Model ?? "?"}",
        AgentModelKind.Remote => $"remote {choice.ProviderId ?? "?"}/{choice.Model ?? "?"}",
        AgentModelKind.Compute => $"compute {choice.ProviderId ?? "?"}/{choice.Model ?? "?"}",
        _ => choice.Kind.ToString(),
    };

    private static string DescribeException(Exception ex)
    {
        Exception root = ex.GetBaseException();
        string text = $"{ex.GetType().Name}: {ex.Message}";
        if (!ReferenceEquals(root, ex))
            text += $" | {root.GetType().Name}: {root.Message}";
        string? frame = ex.StackTrace?
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault()?
            .Trim();
        if (!string.IsNullOrWhiteSpace(frame))
            text += $" | {frame}";
        return text.Length <= 900 ? text : text[..900].TrimEnd() + "…";
    }

    private static void TryLogFailure(CompanyAgentRequest request, Exception ex)
    {
        try
        {
            string folder = Path.Combine(request.Store.Root, "Logs");
            Directory.CreateDirectory(folder);
            File.AppendAllText(
                Path.Combine(folder, "company-errors.log"),
                $"{DateTimeOffset.Now:O} | {request.Role.Title} | {ex}\n\n");
        }
        catch
        {
            // Diagnostic logging must never break the run.
        }
    }
}
