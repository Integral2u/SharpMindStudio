using System.Text.Json.Serialization;
using SharpMind.Studio.Core.Serialization;

namespace SharpMind.Studio.Core.Company;

[JsonConverter(typeof(JsonStringEnumConverter<CompanyPhase>))]
public enum CompanyPhase
{
    Draft,
    Planning,
    PlanReady,
    AwaitingApproval,
    Executing,
    Reviewing,
    Completed,
    Stopped,
    Failed,
}

[JsonConverter(typeof(JsonStringEnumConverter<CompanyMessageKind>))]
public enum CompanyMessageKind
{
    Task,
    Report,
    Question,
    Decision,
    Escalation,
    Approval,
    Note,
}

[JsonConverter(typeof(JsonStringEnumConverter<CompanyTaskStatus>))]
public enum CompanyTaskStatus
{
    Pending,
    Running,
    AwaitingReview,
    Revision,
    Done,
    Failed,
    Skipped,
}

/// <summary>One entry in the company timeline.</summary>
public sealed record CompanyMessage
{
    public string Id { get; init; } = Guid.NewGuid().ToString("n")[..12];
    public string? FromRoleId { get; init; }
    public string? ToRoleId { get; init; }
    public CompanyMessageKind Kind { get; init; } = CompanyMessageKind.Note;
    public string Subject { get; init; } = "";
    public string Body { get; init; } = "";
    public string? TaskId { get; init; }
    public DateTimeOffset CreatedUtc { get; init; } = DateTimeOffset.UtcNow;

    /// <summary>True for the default console view.</summary>
    public bool IsDefaultVisible => Kind is
        CompanyMessageKind.Report or
        CompanyMessageKind.Escalation or
        CompanyMessageKind.Decision or
        CompanyMessageKind.Approval;
}

/// <summary>One unit of work assigned to one role.</summary>
public sealed record CompanyTask
{
    public string Id { get; init; } = Guid.NewGuid().ToString("n")[..12];
    public string Title { get; init; } = "";
    public string Description { get; init; } = "";
    public string UnitId { get; init; } = "";
    public string OwnerRoleId { get; init; } = "";
    public List<string> DependsOn { get; init; } = [];
    public string Deliverable { get; init; } = "";
    public CompanyTaskStatus Status { get; init; } = CompanyTaskStatus.Pending;
    public int Attempts { get; init; }
    public string Result { get; init; } = "";
    public List<string> ArtifactPaths { get; init; } = [];
}

/// <summary>The plan the EA consolidates from the managers' drafts.</summary>
public sealed record CompanyPlan
{
    public string Summary { get; init; } = "";
    public List<CompanyTask> Tasks { get; init; } = [];
    public List<string> ExternalRequests { get; init; } = [];
    public int EstimatedAgents { get; init; }
    public string Notes { get; init; } = "";
    public DateTimeOffset CreatedUtc { get; init; } = DateTimeOffset.UtcNow;
}

/// <summary>One company directive and everything that happened because of it.</summary>
public sealed record CompanyRun
{
    public string Id { get; init; } = Guid.NewGuid().ToString("n")[..12];
    public string CompanyId { get; init; } = "";
    public string Directive { get; init; } = "";

    /// <summary>The run this cycle followed, when planning from a previous report.</summary>
    public string? PreviousRunId { get; init; }

    /// <summary>1 for the first directive, 2 for the next cycle, and so on.</summary>
    public int Cycle { get; init; } = 1;

    public CompanyPhase Phase { get; init; } = CompanyPhase.Draft;
    public CompanyPlan? Plan { get; init; }
    public List<CompanyTask> Tasks { get; init; } = [];
    public List<CompanyMessage> Messages { get; init; } = [];
    public List<string> ArtifactPaths { get; init; } = [];
    public string? Error { get; init; }

    /// <summary>The CEO's latest rejection note for the plan.</summary>
    public string PlanFeedback { get; init; } = "";

    /// <summary>Per-unit rejection notes from the CEO.</summary>
    public Dictionary<string, string> UnitFeedback { get; init; } =
        new(StringComparer.OrdinalIgnoreCase);

    public DateTimeOffset? RejectedUtc { get; init; }
    public DateTimeOffset StartedUtc { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedUtc { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? ApprovedUtc { get; init; }
    public DateTimeOffset? CompletedUtc { get; init; }

    public CompanyRun Touch() => this with { UpdatedUtc = DateTimeOffset.UtcNow };

    public IReadOnlyList<CompanyMessage> VisibleMessages(bool showAll) =>
        showAll ? Messages : [.. Messages.Where(message => message.IsDefaultVisible)];
}

/// <summary>Saves and loads company runs under the company's Runs folder.</summary>
public sealed class CompanyRunStore
{
    private readonly string _folder;

    public CompanyRunStore(string companyRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(companyRoot);
        _folder = System.IO.Path.Combine(
            System.IO.Path.GetFullPath(companyRoot), "Runs");
        Directory.CreateDirectory(_folder);
    }

    public string Folder => _folder;

    public string PathFor(string runId) =>
        System.IO.Path.Combine(_folder, runId + ".json");

    public void Save(CompanyRun run)
    {
        ArgumentNullException.ThrowIfNull(run);
        JsonFile.Write(PathFor(run.Id), run);
    }

    public CompanyRun? Load(string runId)
    {
        string path = PathFor(runId);
        if (!File.Exists(path)) return null;
        try
        {
            return JsonFile.Read<CompanyRun>(path);
        }
        catch
        {
            return null;
        }
    }

    public void Delete(string runId)
    {
        string path = PathFor(runId);
        if (File.Exists(path)) File.Delete(path);
    }

    public IReadOnlyList<CompanyRun> List()
    {
        if (!Directory.Exists(_folder)) return [];
        return
        [
            .. Directory.EnumerateFiles(_folder, "*.json")
                .Select(path =>
                {
                    try { return JsonFile.Read<CompanyRun>(path); }
                    catch { return null; }
                })
                .Where(run => run is not null)
                .Cast<CompanyRun>()
                .OrderByDescending(run => run.StartedUtc),
        ];
    }
}
