namespace SharpMind.Studio.Services.HostedInference;

/// <summary>
/// The hosted catalog payload. Every collection is optional so a newer server
/// can add fields without breaking an older Studio build.
/// </summary>
public sealed class HostedCatalog
{
    public List<HostedModel> Models { get; init; } = [];
}

/// <summary>One hosted model as advertised by the registry.</summary>
public sealed class HostedModel
{
    public string Id { get; init; } = "";
    public string? DisplayName { get; init; }
    public string? Modality { get; init; }
    public string? Description { get; init; }
    public List<string>? Tiers { get; init; }
    public List<string>? Capabilities { get; init; }
    public HostedLimits? Limits { get; init; }
    public HostedDefaults? Defaults { get; init; }
    public List<HostedOption>? Options { get; init; }
    public List<HostedPreset>? Presets { get; init; }
    public List<HostedVoice>? Voices { get; init; }
    public HostedPricing? Pricing { get; init; }

    /// <summary>Display name with the id as a fallback.</summary>
    public string Name => string.IsNullOrWhiteSpace(DisplayName) ? Id : DisplayName;

    /// <summary>True when the server says the model accepts native tool calls.</summary>
    public bool SupportsTools => Capabilities?.Any(capability =>
        capability.Equals("tools", StringComparison.OrdinalIgnoreCase)) == true;

    /// <summary>True when the server says the model streams.</summary>
    public bool SupportsStreaming => Capabilities?.Any(capability =>
        capability.Equals("streaming", StringComparison.OrdinalIgnoreCase)) == true;
}

/// <summary>Per-model limits from the catalog.</summary>
public sealed class HostedLimits
{
    public int? ContextTokens { get; init; }
    public int? MaxOutputTokens { get; init; }
    public int? MaxConcurrentPerUser { get; init; }
    public int? MaxSessionsPerUser { get; init; }
    public int? MaxTierConcurrency { get; init; }
}

/// <summary>Default sampling and window values from the catalog.</summary>
public sealed class HostedDefaults
{
    public string? Quality { get; init; }
    public int? ContextTokens { get; init; }
    public int? MaxTokens { get; init; }
    public double? Temperature { get; init; }
}

/// <summary>One tunable option, e.g. quality or voice.</summary>
public sealed class HostedOption
{
    public string Key { get; init; } = "";
    public string? Label { get; init; }
    public string? Type { get; init; }
    public string? Default { get; init; }
    public List<HostedChoice>? Choices { get; init; }
}

/// <summary>A choice inside an enum option.</summary>
public sealed class HostedChoice
{
    public string Value { get; init; } = "";
    public string? Label { get; init; }
}

/// <summary>A named bundle of option values.</summary>
public sealed class HostedPreset
{
    public string Id { get; init; } = "";
    public string? Label { get; init; }
    public Dictionary<string, object>? Values { get; init; }
}

/// <summary>TTS voice metadata. Hosted speech is not routed yet.</summary>
public sealed class HostedVoice
{
    public string Id { get; init; } = "";
    public string? Label { get; init; }
    public string? Language { get; init; }
    public string? Gender { get; init; }
}

/// <summary>Retail pricing advertised for a hosted model.</summary>
public sealed class HostedPricing
{
    public decimal? Input { get; init; }
    public decimal? Output { get; init; }
    public string? Unit { get; init; }
}
