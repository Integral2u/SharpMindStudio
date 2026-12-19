using SharpMind.Studio.Core.Agents;
using SharpMind.Studio.Core.Serialization;
using SharpMind.Studio.Core.Storage;

namespace SharpMind.Studio.Core.Company;

/// <summary>
/// A saved company blueprint. Personal templates keep the owner's model choices;
/// built-in samples default every agent to Inherit. Only mission, org, roles,
/// agents and the handbook are stored; runs, decisions and artifacts are not.
/// </summary>
public sealed record CompanyTemplateDocument
{
    public const string CurrentSchema = "studio-company-template/1";

    public string Schema { get; init; } = CurrentSchema;
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public string Mission { get; init; } = "";
    public string Principles { get; init; } = "";
    public string ExampleDirective { get; init; } = "";
    public string Handbook { get; init; } = "";

    public string? ExecutiveRoleId { get; init; }
    public CompanyExternalPolicy External { get; init; } = new();
    public CompanyBudget Budget { get; init; } = new();
    public CompanyAutonomy Autonomy { get; init; } = new();
    public CompanyRepository Repository { get; init; } = new();
    public List<CompanyUnit> Units { get; init; } = [];
    public List<CompanyRole> Roles { get; init; } = [];
    public List<StudioAgentDefinition> Agents { get; init; } = [];

    public string? SourceCompanyId { get; init; }
    public bool Sample { get; init; }
    public DateTimeOffset CreatedUtc { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedUtc { get; init; } = DateTimeOffset.UtcNow;
}

/// <summary>The local personal-template library under %USERPROFILE%\SharpMind\Company Templates.</summary>
public sealed class CompanyTemplateStore
{
    public CompanyTemplateStore(string? root = null)
    {
        Root = System.IO.Path.GetFullPath(root ?? StudioPaths.CompanyTemplates);
        Directory.CreateDirectory(Root);
    }

    public string Root { get; }

    public string PathFor(string id) => System.IO.Path.Combine(Root, id + ".json");

    public IReadOnlyList<CompanyTemplateDocument> List()
    {
        if (!Directory.Exists(Root)) return [];
        var rows = new List<CompanyTemplateDocument>();
        foreach (string path in Directory.EnumerateFiles(Root, "*.json"))
        {
            try
            {
                CompanyTemplateDocument document = JsonFile.Read<CompanyTemplateDocument>(path);
                if (document.Schema == CompanyTemplateDocument.CurrentSchema
                    && !string.IsNullOrWhiteSpace(document.Name))
                {
                    rows.Add(Normalize(document));
                }
            }
            catch
            {
                // A hand-edited template must not stop the gallery loading.
            }
        }

        return [.. rows.OrderByDescending(row => row.UpdatedUtc)];
    }

    public CompanyTemplateDocument? Load(string id)
    {
        string path = PathFor(id);
        if (!File.Exists(path)) return null;
        try
        {
            CompanyTemplateDocument document = JsonFile.Read<CompanyTemplateDocument>(path);
            return document.Schema == CompanyTemplateDocument.CurrentSchema
                ? Normalize(document)
                : null;
        }
        catch
        {
            return null;
        }
    }

    public CompanyTemplateDocument Save(CompanyTemplateDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        string id = string.IsNullOrWhiteSpace(document.Id)
            ? "template-" + Guid.NewGuid().ToString("n")[..10]
            : document.Id.Trim();
        CompanyTemplateDocument saved = document with
        {
            Id = id,
            Name = document.Name?.Trim() ?? "",
            Description = document.Description?.Trim() ?? "",
            Mission = document.Mission?.Trim() ?? "",
            Principles = document.Principles?.Trim() ?? "",
            ExampleDirective = document.ExampleDirective?.Trim() ?? "",
            Handbook = document.Handbook ?? "",
            Units = [.. (document.Units ?? [])],
            Roles = [.. (document.Roles ?? [])],
            Agents = [.. (document.Agents ?? [])],
            UpdatedUtc = DateTimeOffset.UtcNow,
        };
        JsonFile.Write(PathFor(id), saved);
        return saved;
    }

    public bool Delete(string id)
    {
        string path = PathFor(id);
        if (!File.Exists(path)) return false;
        File.Delete(path);
        return true;
    }

    private static CompanyTemplateDocument Normalize(CompanyTemplateDocument document) =>
        document with
        {
            Units = [.. (document.Units ?? [])],
            Roles = [.. (document.Roles ?? [])],
            Agents = [.. (document.Agents ?? [])],
            External = document.External ?? new CompanyExternalPolicy(),
            Budget = document.Budget ?? new CompanyBudget(),
            Autonomy = document.Autonomy ?? new CompanyAutonomy(),
            Repository = document.Repository ?? new CompanyRepository(),
        };

    public static CompanyTemplateDocument FromCompany(
        CompanyDocument company,
        StudioAgentsDocument agents,
        string handbook,
        string name,
        string description)
    {
        ArgumentNullException.ThrowIfNull(company);
        ArgumentNullException.ThrowIfNull(agents);
        return new CompanyTemplateDocument
        {
            Name = name,
            Description = description,
            Mission = company.Mission,
            Principles = company.Principles,
            ExampleDirective = company.ExampleDirective,
            Handbook = handbook,
            ExecutiveRoleId = company.ExecutiveRoleId,
            External = company.External,
            Budget = company.Budget,
            Autonomy = company.Autonomy,
            Repository = company.Repository with
            {
                LastConnectedUtc = null,
                LastPublishedUtc = null,
                LastStatus = "",
                LastCommit = "",
            },
            Units = [.. company.Units],
            Roles = [.. company.Roles],
            Agents = [.. agents.Agents],
            SourceCompanyId = company.Id,
            Sample = false,
        };
    }
}

/// <summary>Creates an independent company from a template with fresh ids.</summary>
public static class CompanyTemplateImporter
{
    public static CompanyStore CreateCompany(
        CompanyTemplateDocument template,
        string? name = null)
    {
        ArgumentNullException.ThrowIfNull(template);

        var unitMap = template.Units
            .Where(unit => !string.IsNullOrWhiteSpace(unit.Id))
            .ToDictionary(
                unit => unit.Id,
                _ => "unit-" + Guid.NewGuid().ToString("n")[..8],
                StringComparer.OrdinalIgnoreCase);
        var roleMap = template.Roles
            .Where(role => !string.IsNullOrWhiteSpace(role.Id))
            .ToDictionary(
                role => role.Id,
                _ => "role-" + Guid.NewGuid().ToString("n")[..8],
                StringComparer.OrdinalIgnoreCase);
        var agentMap = template.Agents
            .Where(agent => !string.IsNullOrWhiteSpace(agent.Id))
            .ToDictionary(
                agent => agent.Id,
                _ => Guid.NewGuid().ToString("n"),
                StringComparer.OrdinalIgnoreCase);

        string MapUnit(string? id) =>
            id is not null && unitMap.TryGetValue(id, out string? mapped) ? mapped : "";
        string? MapRole(string? id) =>
            id is not null && roleMap.TryGetValue(id, out string? mapped) ? mapped : null;
        string MapAgent(string? id) =>
            id is not null && agentMap.TryGetValue(id, out string? mapped) ? mapped : "";

        var units = template.Units.Select(unit => unit with
        {
            Id = MapUnit(unit.Id),
            ParentUnitId = string.IsNullOrWhiteSpace(unit.ParentUnitId)
                ? null
                : MapUnit(unit.ParentUnitId),
            ManagerRoleId = MapRole(unit.ManagerRoleId),
            MemberRoleIds = [.. unit.MemberRoleIds.Select(MapRole).OfType<string>()],
        }).ToList();

        var roles = template.Roles.Select(role => role with
        {
            Id = MapRole(role.Id) ?? "",
            AgentId = MapAgent(role.AgentId),
            UnitId = MapUnit(role.UnitId),
            ReportsToRoleId = MapRole(role.ReportsToRoleId),
        }).ToList();

        var agents = template.Agents.Select(agent => agent with
        {
            Id = MapAgent(agent.Id),
        }).ToList();

        string id = "company-" + Guid.NewGuid().ToString("n")[..10];
        var store = CompanyStore.ForId(id);
        var document = new CompanyDocument
        {
            Id = id,
            Name = string.IsNullOrWhiteSpace(name) ? template.Name : name.Trim(),
            Mission = template.Mission,
            Principles = template.Principles,
            ExampleDirective = template.ExampleDirective,
            ExecutiveRoleId = MapRole(template.ExecutiveRoleId),
            External = template.External,
            Budget = template.Budget,
            Autonomy = template.Autonomy,
            Repository = template.Repository,
            Units = units,
            Roles = roles,
            RequireCeoPlanApproval = true,
            ShowAllUnits = [],
        };
        IReadOnlyList<string> errors = CompanyGraph.Validate(document);
        if (errors.Count > 0)
            throw new InvalidOperationException(
                "This template is not a valid company: " + string.Join(" ", errors));

        store.Save(document);
        store.Agents.Save(new StudioAgentsDocument { Agents = agents });
        store.WriteHandbook(string.IsNullOrWhiteSpace(template.Handbook)
            ? $"# {document.Name}\n\n## Mission\n\n{document.Mission}\n\n## Principles\n\n{document.Principles}\n"
            : template.Handbook);
        File.WriteAllText(store.DecisionsPath, "# Decisions\n\n");
        return store;
    }
}
