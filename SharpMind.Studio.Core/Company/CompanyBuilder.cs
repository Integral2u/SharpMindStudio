using System.Text;
using System.Text.Json;
using SharpMind.Studio.Core.Agents;
using SharpMind.Studio.Core.Work;

namespace SharpMind.Studio.Core.Company;

/// <summary>One unit the Company Builder suggests.</summary>
public sealed record CompanyBuilderUnit(
    string Name,
    string? Mission = null,
    string? ManagerAgent = null);

/// <summary>One agent the Company Builder suggests adding or amending.</summary>
public sealed record CompanyBuilderAgent(
    string Name,
    string Title,
    string? Specialty = null,
    string? Rules = null,
    string? Unit = null,
    bool Executive = false,
    string? ReportsTo = null);

/// <summary>Structured amendments returned by the Company Builder chat.</summary>
public sealed record CompanyBuilderSuggestion(
    string? Name,
    string? Mission,
    string? ExampleDirective,
    string? Handbook,
    IReadOnlyList<CompanyBuilderUnit> Units,
    IReadOnlyList<CompanyBuilderAgent> Agents,
    string? Summary = null);

/// <summary>One line of the Builder chat shown to the model as history.</summary>
public sealed record CompanyBuilderTurn(bool IsUser, string Text);

/// <summary>The applied draft plus the summary line shown in the chat.</summary>
public sealed record CompanyBuilderResult(
    CompanyDocument Company,
    StudioAgentsDocument Agents,
    string Handbook,
    string Summary);

/// <summary>
/// Prompting, JSON parsing and draft application for the Company Builder chat.
/// The chat proposes mission, example directive, handbook and agents; the editor
/// keeps the result as an unsaved draft until the user presses Save company.
/// </summary>
public static class CompanyBuilder
{
    public const string SystemPrompt = """
        You are the Company Builder inside SharpMind Studio. The user describes the
        kind of company they want. Amend the current company draft to match their
        request: mission, example directive, standing instructions (handbook), units
        and agents. Keep what the user already has unless their request changes it.

        Return ONLY one valid JSON object, with no markdown, code fences or prose
        outside the object, using this shape:
        {
          "summary": "one short sentence describing what changed",
          "name": "full replacement company name (always include a concise name)",
          "mission": "full replacement mission",
          "exampleDirective": "full replacement example directive",
          "handbook": "full replacement standing instructions / handbook in Markdown",
          "units": [
            { "name": "unit name", "mission": "what this unit is responsible for", "managerAgent": "agent name" }
          ],
          "agents": [
            {
              "name": "agent name",
              "title": "role title",
              "specialty": "short specialty",
              "rules": "who this agent is and how it works",
              "unit": "unit name",
              "executive": false,
              "reportsTo": "optional agent name"
            }
          ]
        }

        Requirements:
        - Always return a concise, distinctive company name in the name field as a full
          replacement. Keep the current name only if it already fits the user's request.
        - Always return full replacement values for mission, exampleDirective and
          handbook, written plainly for the user to review and edit.
        - When starting from an empty company, include one executive assistant agent
          with "executive": true in an "Executive" unit. Add 2-5 specialist agents in
          1-3 working units. Every agent belongs to exactly one unit, every
          non-executive unit has a managerAgent matching one of its agents, and every
          unit has at least one agent.
        - When the company already has staff, amend only what the request needs and
          keep existing names where they still fit.
        - "rules" is the agent's system prompt. "reportsTo" may name the executive
          assistant, a manager or another agent; non-executive agents default to the
          executive assistant.
        - The example directive should describe a concrete outcome, deliverable and
          verification for this company. The handbook is durable standing guidance.
        - Be concise. Do not run tools, write code, invent credentials or promise
          actions outside this JSON object.
        """;

    /// <summary>Task prompt carrying the draft, recent chat and the new request.</summary>
    public static string BuildTaskPrompt(
        CompanyDocument company,
        StudioAgentsDocument agents,
        string handbook,
        IReadOnlyList<CompanyBuilderTurn> history,
        string request)
    {
        ArgumentNullException.ThrowIfNull(company);
        ArgumentNullException.ThrowIfNull(agents);
        ArgumentNullException.ThrowIfNull(history);
        ArgumentException.ThrowIfNullOrWhiteSpace(request);

        var text = new StringBuilder();
        text.AppendLine("Current company draft (amend this; keep existing details unless asked):");
        text.AppendLine($"Company name: {company.Name}");
        text.AppendLine($"Mission: {OrNone(company.Mission)}");
        text.AppendLine($"Example directive: {OrNone(company.ExampleDirective)}");
        text.AppendLine("Standing instructions / handbook:");
        text.AppendLine(Truncate(handbook, 6_000));
        text.AppendLine();
        text.AppendLine("Units:");
        if (company.Units.Count == 0)
        {
            text.AppendLine("- (none yet)");
        }
        else
        {
            foreach (CompanyUnit unit in company.Units)
            {
                string manager = company.Role(unit.ManagerRoleId)?.Title ?? "none";
                text.AppendLine(
                    $"- {unit.Name}: {OrNone(unit.Mission)} (manager: {manager}; "
                    + $"{unit.MemberRoleIds.Count} member role(s))");
            }
        }

        text.AppendLine();
        text.AppendLine("Agents and roles:");
        if (company.Roles.Count == 0 || agents.Agents.Count == 0)
        {
            text.AppendLine("- (none yet)");
        }
        else
        {
            foreach (CompanyRole role in company.Roles)
            {
                StudioAgentDefinition? agent = agents.Agents.FirstOrDefault(candidate =>
                    string.Equals(candidate.Id, role.AgentId, StringComparison.OrdinalIgnoreCase));
                CompanyUnit? unit = company.Unit(role.UnitId);
                bool executive = string.Equals(
                    role.Id, company.ExecutiveRoleId, StringComparison.OrdinalIgnoreCase);
                text.AppendLine(
                    $"- {agent?.Name ?? role.Title} ({role.Title}) in {unit?.Name ?? "?"}"
                    + $"{(executive ? ", executive" : "")}: "
                    + Truncate(agent?.Rules ?? "", 900));
            }
        }

        text.AppendLine();
        text.AppendLine("Recent Builder conversation:");
        foreach (CompanyBuilderTurn turn in history.TakeLast(12))
            text.AppendLine($"{(turn.IsUser ? "User" : "Builder")}: {Truncate(turn.Text, 2_000)}");

        text.AppendLine();
        text.AppendLine($"User request: {request.Trim()}");
        text.AppendLine();
        text.AppendLine("Return the JSON object now.");
        return text.ToString();
    }

    /// <summary>
    /// Reads the model's JSON reply, tolerating markdown fences and leading or
    /// trailing prose around the object.
    /// </summary>
    public static bool TryParse(
        string? raw,
        out CompanyBuilderSuggestion? suggestion,
        out string? error)
    {
        suggestion = null;
        error = null;
        if (string.IsNullOrWhiteSpace(raw))
        {
            error = "The Builder returned an empty reply.";
            return false;
        }

        string text = raw.Trim();
        int start = text.IndexOf('{');
        int end = text.LastIndexOf('}');
        if (start < 0 || end <= start)
        {
            error = "The Builder reply did not contain a JSON object.";
            return false;
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(
                text[start..(end + 1)],
                new JsonDocumentOptions
                {
                    AllowTrailingCommas = true,
                    CommentHandling = JsonCommentHandling.Skip,
                });
        }
        catch (JsonException ex)
        {
            error = $"The Builder reply was not valid JSON: {ex.Message}";
            return false;
        }

        using (document)
        {
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                error = "The Builder reply was not a JSON object.";
                return false;
            }

            string? name = ReadText(root, "name", "companyName", "company_name");
            string? mission = ReadText(root, "mission");
            string? example = ReadText(
                root, "exampleDirective", "example_directive", "example");
            string? handbook = ReadText(
                root, "handbook", "standingInstructions", "standing_instructions", "instructions");
            string? summary = ReadText(root, "summary", "note");

            var units = new List<CompanyBuilderUnit>();
            if (TryGet(root, out JsonElement unitsElement, "units", "teams")
                && unitsElement.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in unitsElement.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;
                    string unitName = ReadText(item, "name", "title")?.Trim() ?? "";
                    if (unitName.Length == 0) continue;
                    units.Add(new CompanyBuilderUnit(
                        unitName,
                        ReadText(item, "mission", "purpose"),
                        ReadText(item, "managerAgent", "manager_agent", "manager")));
                }
            }

            var agents = new List<CompanyBuilderAgent>();
            if (TryGet(root, out JsonElement agentsElement, "agents", "roles")
                && agentsElement.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in agentsElement.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;
                    string agentName = ReadText(item, "name")?.Trim() ?? "";
                    if (agentName.Length == 0) continue;
                    string title = ReadText(item, "title", "description", "role")?.Trim() ?? agentName;
                    agents.Add(new CompanyBuilderAgent(
                        agentName,
                        title,
                        ReadText(item, "specialty"),
                        ReadText(item, "rules", "instructions"),
                        ReadText(item, "unit", "team"),
                        ReadBool(item, "executive", "isExecutive", "is_executive"),
                        ReadText(item, "reportsTo", "reports_to", "manager")));
                }
            }

            if (string.IsNullOrWhiteSpace(name)
                && string.IsNullOrWhiteSpace(mission)
                && string.IsNullOrWhiteSpace(example)
                && string.IsNullOrWhiteSpace(handbook)
                && units.Count == 0
                && agents.Count == 0)
            {
                error = "The Builder reply did not contain any company changes.";
                return false;
            }

            suggestion = new CompanyBuilderSuggestion(
                Clean(name), Clean(mission), Clean(example), Clean(handbook),
                units, agents, Clean(summary));
            return true;
        }
    }

    /// <summary>
    /// Applies a parsed suggestion to a copy of the draft. Existing units, roles
    /// and agents are updated by name/agent id; missing ones are created.
    /// </summary>
    /// <param name="defaultAgentModel">
    /// Model target given to newly created agents when the company had no agents
    /// before this chat turn.
    /// </param>
    public static CompanyBuilderResult Apply(
        CompanyDocument company,
        StudioAgentsDocument agentsDocument,
        string handbook,
        CompanyBuilderSuggestion suggestion,
        AgentModelChoice? defaultAgentModel = null)
    {
        ArgumentNullException.ThrowIfNull(company);
        ArgumentNullException.ThrowIfNull(agentsDocument);
        ArgumentNullException.ThrowIfNull(suggestion);

        var units = company.Units
            .Select(unit => unit with { MemberRoleIds = [.. unit.MemberRoleIds] })
            .ToList();
        var roles = company.Roles.ToList();
        var agents = agentsDocument.Agents.ToList();
        var changes = new List<string>();
        bool hadAgents = agents.Count > 0;

        string name = !string.IsNullOrWhiteSpace(suggestion.Name) ? suggestion.Name.Trim() : company.Name;
        string mission = !string.IsNullOrWhiteSpace(suggestion.Mission)
            ? suggestion.Mission.Trim()
            : company.Mission;
        string example = !string.IsNullOrWhiteSpace(suggestion.ExampleDirective)
            ? suggestion.ExampleDirective.Trim()
            : company.ExampleDirective;
        string nextHandbook = !string.IsNullOrWhiteSpace(suggestion.Handbook)
            ? suggestion.Handbook.Trim()
            : handbook;

        if (!string.Equals(name, company.Name, StringComparison.Ordinal)) changes.Add("name");
        if (!string.Equals(mission, company.Mission, StringComparison.Ordinal)) changes.Add("mission");
        if (!string.Equals(example, company.ExampleDirective, StringComparison.Ordinal))
            changes.Add("example directive");
        if (!string.Equals(nextHandbook, handbook, StringComparison.Ordinal)) changes.Add("handbook");

        int unitsAdded = 0;
        int agentsAdded = 0;

        CompanyUnit? FindUnit(string? unitName)
        {
            string trimmed = unitName?.Trim() ?? "";
            if (trimmed.Length == 0) return null;
            return units.FirstOrDefault(unit =>
                string.Equals(unit.Name, trimmed, StringComparison.OrdinalIgnoreCase));
        }

        CompanyUnit EnsureUnit(string? unitName, string? unitMission = null)
        {
            string trimmed = unitName?.Trim() ?? "";
            if (trimmed.Length == 0) trimmed = "Operations";
            CompanyUnit? existing = FindUnit(trimmed);
            if (existing is not null)
            {
                if (!string.IsNullOrWhiteSpace(unitMission)
                    && !string.Equals(existing.Mission, unitMission.Trim(), StringComparison.Ordinal))
                {
                    CompanyUnit updated = existing with { Mission = unitMission.Trim() };
                    units[units.IndexOf(existing)] = updated;
                    return updated;
                }
                return existing;
            }

            var created = new CompanyUnit
            {
                Id = "unit-" + Guid.NewGuid().ToString("n")[..8],
                Name = trimmed,
                Mission = unitMission?.Trim() ?? "",
            };
            units.Add(created);
            unitsAdded++;
            return created;
        }

        foreach (CompanyBuilderUnit suggestedUnit in suggestion.Units)
            _ = EnsureUnit(suggestedUnit.Name, suggestedUnit.Mission);

        CompanyBuilderAgent? executiveSuggestion =
            suggestion.Agents.FirstOrDefault(agent => agent.Executive)
            ?? suggestion.Agents.FirstOrDefault(agent =>
                LooksExecutive(agent.Title) || LooksExecutive(agent.Name));

        string? executiveUnitId = null;
        if (executiveSuggestion is not null)
        {
            CompanyRole? existingExecutive = company.ExecutiveRole;
            CompanyUnit? existingExecutiveUnit = company.Unit(existingExecutive?.UnitId);
            executiveUnitId = existingExecutiveUnit?.Id
                ?? FindUnit("Executive")?.Id
                ?? EnsureUnit("Executive", "Mission, decisions and escalation.").Id;
        }

        AgentModelChoice[] NewAgentModelChain()
        {
            AgentModelChoice? inherited = agents
                .SelectMany(agent => agent.ModelChain)
                .FirstOrDefault(choice => choice.Kind != AgentModelKind.Inherit);
            AgentModelChoice? primary = !hadAgents && defaultAgentModel is not null
                ? defaultAgentModel
                : inherited ?? defaultAgentModel;
            if (primary is null || primary.Kind == AgentModelKind.Inherit)
                return [new AgentModelChoice { Kind = AgentModelKind.Inherit }];
            return
            [
                primary,
                new AgentModelChoice { Kind = AgentModelKind.Inherit },
            ];
        }

        string? executiveRoleId = company.ExecutiveRoleId;
        var roleByAgentName = new Dictionary<string, CompanyRole>(StringComparer.OrdinalIgnoreCase);
        var agentBySuggestedName = new Dictionary<string, StudioAgentDefinition>(StringComparer.OrdinalIgnoreCase);
        var handled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (CompanyBuilderAgent suggested in suggestion.Agents)
        {
            string agentName = suggested.Name.Trim();
            if (agentName.Length == 0 || !handled.Add(agentName)) continue;

            string title = string.IsNullOrWhiteSpace(suggested.Title)
                ? agentName
                : suggested.Title.Trim();
            string specialty = string.IsNullOrWhiteSpace(suggested.Specialty)
                ? title
                : suggested.Specialty.Trim();
            bool isExecutive = executiveSuggestion is not null
                && string.Equals(suggested.Name, executiveSuggestion.Name, StringComparison.OrdinalIgnoreCase);

            string unitName = suggested.Unit?.Trim() ?? "";
            if (isExecutive)
            {
                executiveUnitId ??= EnsureUnit("Executive", "Mission, decisions and escalation.").Id;
            }
            else if (unitName.Length == 0 || string.Equals(unitName, "Executive", StringComparison.OrdinalIgnoreCase))
            {
                unitName = "Operations";
            }

            CompanyUnit unit = isExecutive
                ? units.First(candidate => candidate.Id == executiveUnitId)
                : EnsureUnit(unitName, null);

            int agentIndex = agents.FindIndex(agent =>
                string.Equals(agent.Name, agentName, StringComparison.OrdinalIgnoreCase));
            StudioAgentDefinition agent;
            if (agentIndex >= 0)
            {
                StudioAgentDefinition existing = agents[agentIndex];
                agent = existing with
                {
                    Name = agentName,
                    Description = title,
                    Specialty = specialty,
                    Rules = string.IsNullOrWhiteSpace(suggested.Rules)
                        ? existing.Rules
                        : suggested.Rules.Trim(),
                };
                agents[agentIndex] = agent;
            }
            else
            {
                agent = new StudioAgentDefinition
                {
                    Id = Guid.NewGuid().ToString("n"),
                    Name = agentName,
                    Description = title,
                    Specialty = specialty,
                    Rules = string.IsNullOrWhiteSpace(suggested.Rules)
                        ? $"You are {title} at {name}. Keep your work small, concrete and inside the company workspace."
                        : suggested.Rules.Trim(),
                    ModelChain = [.. NewAgentModelChain()],
                    Permissions = new WorkPermissions
                    {
                        Read = WorkPermission.Always,
                        Write = WorkPermission.Always,
                        Delete = WorkPermission.Ask,
                        Web = WorkPermission.Ask,
                    },
                    MaxToolCalls = 40,
                    TtlMinutes = 60,
                };
                agents.Add(agent);
                agentsAdded++;
            }
            agentBySuggestedName[agentName] = agent;

            int roleIndex = roles.FindIndex(role =>
                string.Equals(role.AgentId, agent.Id, StringComparison.OrdinalIgnoreCase));
            CompanyRole role;
            if (roleIndex >= 0)
            {
                CompanyRole existing = roles[roleIndex];
                role = existing with
                {
                    AgentId = agent.Id,
                    Title = title,
                    UnitId = unit.Id,
                    DeliverableScope = string.IsNullOrWhiteSpace(existing.DeliverableScope)
                        ? title
                        : existing.DeliverableScope,
                };
                roles[roleIndex] = role;
            }
            else
            {
                role = new CompanyRole
                {
                    Id = "role-" + Guid.NewGuid().ToString("n")[..8],
                    AgentId = agent.Id,
                    Title = title,
                    UnitId = unit.Id,
                    Authority = CompanyAuthority.AskWhenUnsure,
                    DeliverableScope = title,
                };
                roles.Add(role);
            }

            roleByAgentName[agentName] = role;
            if (isExecutive)
                executiveRoleId = role.Id;
        }

        CompanyRole? executiveRole = roles.FirstOrDefault(role =>
            string.Equals(role.Id, executiveRoleId, StringComparison.OrdinalIgnoreCase));

        if (executiveRole is not null)
        {
            if (executiveUnitId is not null)
            {
                roles[roles.IndexOf(executiveRole)] = executiveRole with { UnitId = executiveUnitId };
                executiveRole = roles.First(role => role.Id == executiveRoleId);
            }
            roles[roles.IndexOf(executiveRole)] = executiveRole with { ReportsToRoleId = null };
            executiveRole = roles.First(role => role.Id == executiveRoleId);
        }

        foreach (CompanyBuilderAgent suggested in suggestion.Agents)
        {
            if (!roleByAgentName.TryGetValue(suggested.Name.Trim(), out CompanyRole? role)
                || role.Id == executiveRole?.Id)
            {
                continue;
            }

            string? reportsToId = null;
            if (!string.IsNullOrWhiteSpace(suggested.ReportsTo))
            {
                string target = suggested.ReportsTo.Trim();
                CompanyRole? found = roleByAgentName.Values.FirstOrDefault(candidate =>
                    candidate.Title.Equals(target, StringComparison.OrdinalIgnoreCase))
                    ?? roles.FirstOrDefault(candidate =>
                        candidate.Title.Equals(target, StringComparison.OrdinalIgnoreCase)
                        || agents.Any(agent => agent.Id == candidate.AgentId
                            && agent.Name.Equals(target, StringComparison.OrdinalIgnoreCase)));
                if (found is not null && found.Id != role.Id)
                    reportsToId = found.Id;
            }

            reportsToId ??= executiveRole is not null && executiveRole.Id != role.Id
                ? executiveRole.Id
                : role.ReportsToRoleId;
            roles[roles.IndexOf(role)] = role with { ReportsToRoleId = reportsToId };
        }

        foreach (CompanyBuilderUnit suggestedUnit in suggestion.Units)
        {
            CompanyUnit? unit = FindUnit(suggestedUnit.Name);
            if (unit is null) continue;
            var members = roles
                .Where(role => string.Equals(role.UnitId, unit.Id, StringComparison.OrdinalIgnoreCase))
                .ToList();
            CompanyRole? manager = members.FirstOrDefault(role =>
                agents.Any(agent => agent.Id == role.AgentId
                    && string.Equals(agent.Name, suggestedUnit.ManagerAgent, StringComparison.OrdinalIgnoreCase)));
            unit = unit with
            {
                ManagerRoleId = manager?.Id ?? unit.ManagerRoleId,
                MemberRoleIds = [.. members.Select(role => role.Id)],
            };
            units[units.IndexOf(units.First(candidate => candidate.Id == unit.Id))] = unit;
        }

        // Keep every unit's membership and manager consistent after roles moved.
        for (int i = 0; i < units.Count; i++)
        {
            CompanyUnit unit = units[i];
            var members = roles
                .Where(role => string.Equals(role.UnitId, unit.Id, StringComparison.OrdinalIgnoreCase))
                .ToList();
            string? managerId = unit.Id == executiveUnitId
                ? executiveRole?.Id
                : members.Any(role => role.Id == unit.ManagerRoleId)
                    ? unit.ManagerRoleId
                    : members.FirstOrDefault()?.Id;
            units[i] = unit with
            {
                ManagerRoleId = managerId,
                MemberRoleIds = [.. members.Select(role => role.Id)],
            };
        }

        if (!string.IsNullOrWhiteSpace(executiveRoleId))
            changes.Add("agents");

        CompanyDocument nextCompany = company with
        {
            Name = name,
            Mission = mission,
            ExampleDirective = example,
            Units = units,
            Roles = roles,
            ExecutiveRoleId = executiveRoleId,
        };

        IReadOnlyList<string> errors = CompanyGraph.Validate(nextCompany);
        if (errors.Count > 0)
            throw new InvalidOperationException(
                "The Builder result did not form a valid company: " + string.Join(" ", errors));

        if (agentsAdded > 0) changes.Add($"{agentsAdded} new agent(s)");
        int updatedAgents = suggestion.Agents.Count - agentsAdded;
        if (updatedAgents > 0) changes.Add($"{updatedAgents} agent(s) updated");
        if (unitsAdded > 0) changes.Add($"{unitsAdded} unit(s)");

        string summary = !string.IsNullOrWhiteSpace(suggestion.Summary)
            ? suggestion.Summary.Trim()
            : changes.Count == 0
                ? "No changes were needed."
                : "Updated " + string.Join(", ", changes) + ".";

        return new CompanyBuilderResult(
            nextCompany,
            agentsDocument with { Agents = agents },
            nextHandbook,
            summary);
    }

    private static bool LooksExecutive(string? text) =>
        !string.IsNullOrWhiteSpace(text)
        && (text.Contains("executive assistant", StringComparison.OrdinalIgnoreCase)
            || text.Contains("studio director", StringComparison.OrdinalIgnoreCase)
            || text.Contains("chief of staff", StringComparison.OrdinalIgnoreCase)
            || string.Equals(text.Trim(), "executive", StringComparison.OrdinalIgnoreCase));

    private static string? Clean(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string OrNone(string? value) =>
        string.IsNullOrWhiteSpace(value) ? "(empty)" : value.Trim();

    private static string Truncate(string? value, int max)
    {
        if (string.IsNullOrWhiteSpace(value)) return "(empty)";
        string trimmed = value.Trim();
        return trimmed.Length <= max ? trimmed : trimmed[..max].TrimEnd() + "\n[truncated]";
    }

    private static bool TryGet(JsonElement element, out JsonElement value, params string[] names)
    {
        foreach (JsonProperty property in element.EnumerateObject())
        {
            string candidate = Normalize(property.Name);
            if (names.Any(name => string.Equals(candidate, Normalize(name), StringComparison.OrdinalIgnoreCase)))
            {
                value = property.Value;
                return true;
            }
        }
        value = default;
        return false;
    }

    private static string? ReadText(JsonElement element, params string[] names)
    {
        if (!TryGet(element, out JsonElement value, names)
            || value.ValueKind != JsonValueKind.String)
        {
            return null;
        }
        return value.GetString();
    }

    private static bool ReadBool(JsonElement element, params string[] names)
    {
        if (!TryGet(element, out JsonElement value, names))
            return false;
        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.String => bool.TryParse(value.GetString(), out bool parsed) && parsed,
            _ => false,
        };
    }

    private static string Normalize(string name) =>
        new string([.. name.Where(char.IsLetterOrDigit)]);
}
