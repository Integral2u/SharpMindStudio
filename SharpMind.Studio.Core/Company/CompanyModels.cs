using System.Text.Json.Serialization;
using SharpMind.Studio.Core.Agents;
using SharpMind.Studio.Core.Serialization;

namespace SharpMind.Studio.Core.Company;

[JsonConverter(typeof(JsonStringEnumConverter<CompanyAuthority>))]
public enum CompanyAuthority
{
    /// <summary>May decide ordinary internal work without asking.</summary>
    Decide,

    /// <summary>Decides when the answer is clear, escalates ambiguity.</summary>
    AskWhenUnsure,

    /// <summary>Escalates anything that leaves the company or spends money.</summary>
    AskForExternal,
}

[JsonConverter(typeof(JsonStringEnumConverter<ExternalAccess>))]
public enum ExternalAccess
{
    Off,
    Ask,
    Allow,
}

[JsonConverter(typeof(JsonStringEnumConverter<CompanyStartApproval>))]
public enum CompanyStartApproval
{
    /// <summary>Every new run waits for the CEO. This is the default.</summary>
    AskCeo,

    /// <summary>The Executive Assistant may approve the start when its authority is Decide.</summary>
    EaDecides,
}

[JsonConverter(typeof(JsonStringEnumConverter<CompanyFailureHandling>))]
public enum CompanyFailureHandling
{
    /// <summary>A failed unit goes straight to the CEO.</summary>
    AskCeo,

    /// <summary>The Executive Assistant may continue, retry once, or stop.</summary>
    EaDecides,
}

/// <summary>Who approves a run start, and how a failed unit is handled.</summary>
public sealed record CompanyAutonomy
{
    public CompanyStartApproval StartApproval { get; init; } = CompanyStartApproval.AskCeo;
    public CompanyFailureHandling FailureHandling { get; init; } = CompanyFailureHandling.AskCeo;
    public CompanyStartApproval PublishApproval { get; init; } = CompanyStartApproval.AskCeo;
    public int MaxRetries { get; init; } = 1;
}

/// <summary>
/// A git repository the company publishes deliverables into. The working copy
/// lives inside the company workspace at <c>Repository</c>; agents write there
/// with the normal company file tools. Credentials are the machine's git
/// credentials, never stored in the company document.
/// </summary>
public sealed record CompanyRepository
{
    public bool Enabled { get; init; }

    /// <summary>HTTPS, SSH or local path. Empty means the repository is not configured yet.</summary>
    public string Url { get; init; } = "";

    /// <summary>Leave empty to use the repository's default branch.</summary>
    public string Branch { get; init; } = "";

    /// <summary>Commit and push automatically after a completed run.</summary>
    public bool AutoPublish { get; init; }

    public DateTimeOffset? LastConnectedUtc { get; init; }
    public DateTimeOffset? LastPublishedUtc { get; init; }
    public string LastStatus { get; init; } = "";
    public string LastCommit { get; init; } = "";

    public bool IsConfigured => Enabled && !string.IsNullOrWhiteSpace(Url);

    public string BranchOrDefault =>
        string.IsNullOrWhiteSpace(Branch) ? "" : Branch.Trim();
}

/// <summary>What a company may touch outside its own workspace.</summary>
public sealed record CompanyExternalPolicy
{
    public ExternalAccess Web { get; init; } = ExternalAccess.Off;
    public ExternalAccess Apis { get; init; } = ExternalAccess.Off;
    public ExternalAccess Publishing { get; init; } = ExternalAccess.Off;
    public ExternalAccess Email { get; init; } = ExternalAccess.Off;
    public ExternalAccess Cloud { get; init; } = ExternalAccess.Off;
    public ExternalAccess Purchases { get; init; } = ExternalAccess.Off;

    /// <summary>Hosts or providers the company may reach when a category is Allow.</summary>
    public List<string> AllowedHosts { get; init; } = [];

    public bool AnyAllowed =>
        Web == ExternalAccess.Allow
        || Apis == ExternalAccess.Allow
        || Publishing == ExternalAccess.Allow
        || Email == ExternalAccess.Allow
        || Cloud == ExternalAccess.Allow
        || Purchases == ExternalAccess.Allow;
}

/// <summary>
/// Limits for one company. MaxDepth and MaxToolCallsPerRole are enforced;
/// SpendLimit, MaxAgentsPerTurn, MaxRevisions and MaxRunMinutes are reserved
/// for a later release and are not shown in the company UI.
/// </summary>
public sealed record CompanyBudget
{
    /// <summary>Reserved for a later release; not enforced or shown yet.</summary>
    public decimal SpendLimit { get; init; }
    public int MaxAgentsPerTurn { get; init; } = 12;
    public int MaxDepth { get; init; } = 6;
    /// <summary>
    /// Cap on tool calls for one role turn. Review roles need to read a whole
    /// build and then write their finding, so 20 is too tight; the role timeout
    /// and the run budget still bound a stuck loop.
    /// </summary>
    public int MaxToolCallsPerRole { get; init; } = 40;
    public int MaxRevisions { get; init; } = 2;
    public int MaxRunMinutes { get; init; } = 60;
}

/// <summary>A position in the company. The agent is the person; the role is the job.</summary>
public sealed record CompanyRole
{
    public string Id { get; init; } = "";
    public string AgentId { get; init; } = "";
    public string Title { get; init; } = "";
    public string UnitId { get; init; } = "";
    public string? ReportsToRoleId { get; init; }
    public CompanyAuthority Authority { get; init; } = CompanyAuthority.AskWhenUnsure;
    public decimal? SpendLimit { get; init; }
    public string DeliverableScope { get; init; } = "";

    /// <summary>False for a role that must answer without tools, such as a pure text build.</summary>
    public bool AllowTools { get; init; } = true;
}

/// <summary>A team or department. Units nest through <see cref="ParentUnitId"/>.</summary>
public sealed record CompanyUnit
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Mission { get; init; } = "";
    public string? ParentUnitId { get; init; }
    public string? ManagerRoleId { get; init; }
    public List<string> MemberRoleIds { get; init; } = [];

    /// <summary>Pause before this unit and ask the CEO to approve it.</summary>
    public bool RequiresCeoApproval { get; init; }

    /// <summary>Free-text acceptance criteria the unit and QA must satisfy.</summary>
    public string AcceptanceCriteria { get; init; } = "";

    /// <summary>Optional checkable acceptance items, one per line in the editor.</summary>
    public List<string> AcceptanceChecklist { get; init; } = [];
}

/// <summary>The company document. Agents live beside it in agents.json.</summary>
public sealed record CompanyDocument
{
    public const string CurrentSchema = "studio-company/1";

    public string Schema { get; init; } = CurrentSchema;
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Mission { get; init; } = "";
    public string Principles { get; init; } = "";

    /// <summary>Example directive shown by the Use example button. Empty uses a generic one.</summary>
    public string ExampleDirective { get; init; } = "";

    /// <summary>The Executive Assistant role. Null means the company has no EA yet.</summary>
    public string? ExecutiveRoleId { get; init; }

    public CompanyExternalPolicy External { get; init; } = new();
    public CompanyBudget Budget { get; init; } = new();
    public CompanyAutonomy Autonomy { get; init; } = new();
    public CompanyRepository Repository { get; init; } = new();

    /// <summary>Default false: the console shows reports, escalations, decisions and approvals.</summary>
    public bool ShowAllActivity { get; init; }

    /// <summary>Units whose full activity is visible. Empty means the default view.</summary>
    public List<string> ShowAllUnits { get; init; } = [];

    /// <summary>While true the first consolidated plan always waits for the CEO.</summary>
    public bool RequireCeoPlanApproval { get; init; } = true;

    public List<CompanyUnit> Units { get; init; } = [];
    public List<CompanyRole> Roles { get; init; } = [];

    public DateTimeOffset CreatedUtc { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedUtc { get; init; } = DateTimeOffset.UtcNow;

    public CompanyRole? Role(string? roleId) =>
        string.IsNullOrWhiteSpace(roleId)
            ? null
            : Roles.FirstOrDefault(role =>
                string.Equals(role.Id, roleId, StringComparison.OrdinalIgnoreCase));

    public CompanyUnit? Unit(string? unitId) =>
        string.IsNullOrWhiteSpace(unitId)
            ? null
            : Units.FirstOrDefault(unit =>
                string.Equals(unit.Id, unitId, StringComparison.OrdinalIgnoreCase));

    public CompanyRole? ExecutiveRole => Role(ExecutiveRoleId);
}

/// <summary>A lightweight row for the company list.</summary>
public sealed record CompanySummary(
    string Id,
    string Name,
    string Mission,
    int Units,
    int Roles,
    DateTimeOffset UpdatedUtc);

/// <summary>The company roster, using the same agent schema as Chat and Work.</summary>
public sealed class CompanyStore
{
    public const string DocumentFile = "company.json";
    public const string AgentsFile = "agents.json";
    public const string HandbookFile = "handbook.md";
    public const string DecisionsFile = "decisions.md";

    private readonly StudioAgentStore _agents;

    public CompanyStore(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        Root = System.IO.Path.GetFullPath(root);
        Directory.CreateDirectory(Root);
        Path = System.IO.Path.Combine(Root, DocumentFile);
        Artifacts = System.IO.Path.Combine(Root, "Artifacts");
        Threads = System.IO.Path.Combine(Root, "Threads");
        Runs = System.IO.Path.Combine(Root, "Runs");
        Directory.CreateDirectory(Artifacts);
        Directory.CreateDirectory(Threads);
        Directory.CreateDirectory(Runs);
        _agents = new StudioAgentStore(Root);
    }

    public string Root { get; }
    public string Path { get; }
    public string Artifacts { get; }
    public string Threads { get; }
    public string Runs { get; }
    public string HandbookPath => System.IO.Path.Combine(Root, HandbookFile);
    public string DecisionsPath => System.IO.Path.Combine(Root, DecisionsFile);
    public string RepositoryPath => System.IO.Path.Combine(Root, "Repository");
    public StudioAgentStore Agents => _agents;

    public static CompanyStore ForId(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        return new CompanyStore(System.IO.Path.Combine(
            SharpMind.Studio.Core.Storage.StudioPaths.Companies, id));
    }

    public CompanyDocument Load()
    {
        if (!File.Exists(Path)) return new CompanyDocument { Id = System.IO.Path.GetFileName(Root) };
        try
        {
            CompanyDocument document = JsonFile.Read<CompanyDocument>(Path);
            if (document.Schema != CompanyDocument.CurrentSchema)
                return new CompanyDocument { Id = System.IO.Path.GetFileName(Root) };

            return document with
            {
                Units = NormalizeUnits(document.Units),
                Roles = [.. (document.Roles ?? [])],
                External = document.External ?? new CompanyExternalPolicy(),
                Budget = document.Budget ?? new CompanyBudget(),
                Autonomy = document.Autonomy ?? new CompanyAutonomy(),
                Repository = document.Repository ?? new CompanyRepository(),
                ShowAllUnits = [.. (document.ShowAllUnits ?? [])],
            };
        }
        catch
        {
            return new CompanyDocument { Id = System.IO.Path.GetFileName(Root) };
        }
    }

    public void Save(CompanyDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        JsonFile.Write(Path, document with
        {
            Id = string.IsNullOrWhiteSpace(document.Id)
                ? System.IO.Path.GetFileName(Root)
                : document.Id.Trim(),
            Name = document.Name?.Trim() ?? "",
            Mission = document.Mission?.Trim() ?? "",
            Principles = document.Principles?.Trim() ?? "",
            ExampleDirective = document.ExampleDirective?.Trim() ?? "",
            Units = NormalizeUnits(document.Units),
            Roles = [.. (document.Roles ?? [])],
            Autonomy = document.Autonomy ?? new CompanyAutonomy(),
            Repository = document.Repository ?? new CompanyRepository(),
            ShowAllUnits = [.. (document.ShowAllUnits ?? [])],
            UpdatedUtc = DateTimeOffset.UtcNow,
        });
    }

    private static List<CompanyUnit> NormalizeUnits(IEnumerable<CompanyUnit>? units) =>
        [.. (units ?? [])
            .Where(unit => !string.IsNullOrWhiteSpace(unit.Id))
            .Select(unit => unit with
            {
                MemberRoleIds = [.. (unit.MemberRoleIds ?? [])],
                AcceptanceChecklist = [.. (unit.AcceptanceChecklist ?? [])],
            })];

    public string ReadHandbook()
    {
        try
        {
            return File.Exists(HandbookPath) ? File.ReadAllText(HandbookPath) : "";
        }
        catch
        {
            return "";
        }
    }

    public void WriteHandbook(string text) => File.WriteAllText(HandbookPath, text ?? "");

    public string ReadDecisions()
    {
        try
        {
            return File.Exists(DecisionsPath) ? File.ReadAllText(DecisionsPath) : "";
        }
        catch
        {
            return "";
        }
    }

    public void AppendDecision(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        string line = $"- {DateTimeOffset.Now:yyyy-MM-dd HH:mm} — {text.Trim()}";
        File.AppendAllLines(DecisionsPath, [line]);
    }
}

/// <summary>Creates, lists and deletes company workspaces.</summary>
public static class CompanyWorkspaces
{
    public static IReadOnlyList<CompanySummary> List()
    {
        string root = SharpMind.Studio.Core.Storage.StudioPaths.Companies;
        if (!Directory.Exists(root)) return [];

        var rows = new List<CompanySummary>();
        foreach (string directory in Directory.EnumerateDirectories(root))
        {
            var store = new CompanyStore(directory);
            CompanyDocument document = store.Load();
            if (string.IsNullOrWhiteSpace(document.Name)) continue;
            rows.Add(new CompanySummary(
                document.Id,
                document.Name,
                document.Mission,
                document.Units.Count,
                document.Roles.Count,
                document.UpdatedUtc));
        }

        return [.. rows.OrderByDescending(row => row.UpdatedUtc)];
    }

    public static CompanyStore Create(string name, string mission = "")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        string id = "company-" + Guid.NewGuid().ToString("n")[..10];
        var store = CompanyStore.ForId(id);
        var document = new CompanyDocument
        {
            Id = id,
            Name = name.Trim(),
            Mission = mission?.Trim() ?? "",
        };
        store.Save(document);
        store.WriteHandbook(
            $"# {document.Name}\n\n## Mission\n\n{document.Mission}\n\n## Principles\n\n");
        File.WriteAllText(store.DecisionsPath, "# Decisions\n\n");
        store.Agents.Save(new StudioAgentsDocument());
        return store;
    }

    public static CompanyStore CreateFromTemplate(
        CompanyTemplates.Template template,
        string? name = null)
    {
        ArgumentNullException.ThrowIfNull(template);
        string id = "company-" + Guid.NewGuid().ToString("n")[..10];
        var store = CompanyStore.ForId(id);
        CompanyDocument document = template.Document with
        {
            Id = id,
            Name = string.IsNullOrWhiteSpace(name) ? template.Document.Name : name.Trim(),
        };
        store.Save(document);
        store.Agents.Save(template.Agents);
        store.WriteHandbook(
            $"# {document.Name}\n\n## Mission\n\n{document.Mission}\n\n"
            + $"## Principles\n\n{document.Principles}\n");
        File.WriteAllText(store.DecisionsPath, "# Decisions\n\n");
        return store;
    }

    public static void Delete(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        string root = System.IO.Path.Combine(
            SharpMind.Studio.Core.Storage.StudioPaths.Companies, id);
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
    }
}
