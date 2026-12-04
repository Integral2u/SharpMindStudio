using SharpMind.Inference.Chat;
using SharpMind.Studio.Core.Inference;
using SharpMind.Studio.Core.Work;

namespace SharpMind.Studio.Core.Chat;

public sealed record ChatSessionDocument
{
    public const string CurrentSchema = "studio-chat/1";

    public string Schema { get; init; } = CurrentSchema;
    public required string Id { get; init; }
    public string Name { get; set; } = "New chat";
    public required string ModelPath { get; set; }
    public string Provider { get; set; } = "local";
    public string? RemoteModel { get; set; }
    /// <summary>Compute provider id when <see cref="Provider"/> is "compute".</summary>
    public string? RemoteProvider { get; set; }
    public string? ModelFingerprint { get; set; }
    public string? FamilyId { get; set; }
    public string? FamilyName { get; set; }
    public string? InferenceVersion { get; init; }
    public string? TunePreset { get; set; }
    public string? TuneTarget { get; set; }
    public string Mode { get; init; } = "chat";
    public string? SystemPrompt { get; set; }

    /// <summary>The guest credential that started this chat, when a guest created it.</summary>
    public string? CreatedByGuestId { get; init; }
    public DateTimeOffset CreatedUtc { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedUtc { get; set; } = DateTimeOffset.UtcNow;
    public List<ChatMessage> Messages { get; set; } = [];
    public InferenceOverrides Overrides { get; set; } = new();

    /// <summary>
    /// Session-level tool permission overrides. An empty set inherits from the
    /// model, family and system layers.
    /// </summary>
    public ToolPermissionSet ToolPermissions { get; set; } = new();

    /// <summary>
    /// Session-level command access and allowlist. Null inherits the model,
    /// family, project and system layers.
    /// </summary>
    public CommandAccessLayer? CommandLine { get; set; }

    /// <summary>
    /// Names of plugin assemblies embedded in the .smm that this session may
    /// load. Empty by default; the code only runs after the user enables it.
    /// </summary>
    public List<string> EnabledEmbeddedPlugins { get; set; } = [];

    public double? LastTokensPerSecond { get; set; }
    public decimal? LastCost { get; set; }

    /// <summary>ISO currency of <see cref="LastCost"/>, e.g. USD or EUR.</summary>
    public string? LastCostCurrency { get; set; }
    public int? LastPromptTokens { get; set; }
    public int? LastCompletionTokens { get; set; }
    public int? LastToolCalls { get; set; }
}

public sealed record ChatSessionSummary
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string ModelPath { get; init; }
    public string Provider { get; init; } = "local";
    public string? RemoteModel { get; init; }
    public string Mode { get; init; } = "chat";
    public string? CreatedByGuestId { get; init; }
    public string? TunePreset { get; init; }
    public DateTimeOffset UpdatedUtc { get; init; }
    public int MessageCount { get; init; }
    public string Preview { get; init; } = "";
}





