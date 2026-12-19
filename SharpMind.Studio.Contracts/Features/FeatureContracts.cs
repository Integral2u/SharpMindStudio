namespace SharpMind.Studio.Contracts.Features;

/// <summary>One feature's state for the caller. <c>Hidden</c> is never sent: it is omitted.</summary>
/// <param name="State">available | restricted.</param>
/// <param name="Reason">tier | rollout | override — why it is restricted.</param>
/// <param name="RequiresTier">Minimum tier, when the reason is a tier.</param>
public sealed record FeatureState(
    string State,
    string? Reason = null,
    string? RequiresTier = null,
    string? Endpoint = null,
    string? Model = null);

/// <summary>Map of feature id to state. Ids are opaque strings; unknown ones are ignored by clients.</summary>
public sealed record FeaturesResponse(IReadOnlyDictionary<string, FeatureState> Features);
