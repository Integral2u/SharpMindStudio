namespace SharpMind.Studio.Contracts.Contexts;

/// <summary>
/// One place a signed-in person can act: their own account, or a membership in someone else's.
/// </summary>
/// <param name="Id">Stable identifier. <c>self</c> for the personal context.</param>
/// <param name="Kind">personal | guest.</param>
/// <param name="Label">Display text, e.g. "Personal" or "Guest of alice".</param>
/// <param name="OwnerHandle">Set for guest contexts.</param>
/// <param name="Role">owner for personal; viewer/editor for guest.</param>
public sealed record ContextSummary(
    string Id,
    string Kind,
    string Label,
    string? OwnerHandle,
    string Role,
    bool Online = true,
    bool Usable = true);

/// <summary>Every context the signed-in account may act in.</summary>
public sealed record ContextsResponse(IReadOnlyList<ContextSummary> Contexts);
