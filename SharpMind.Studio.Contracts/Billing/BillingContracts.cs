namespace SharpMind.Studio.Contracts.Billing;

/// <summary>Where to send the browser to complete a subscription.</summary>
/// <param name="Url">Provider-hosted checkout page.</param>
public sealed record CheckoutResponse(string Url);

/// <summary>Where to send the browser to manage an existing subscription.</summary>
/// <param name="Url">Provider-hosted billing portal.</param>
public sealed record PortalResponse(string Url);

/// <summary>What the signed-in account may do, and what it is using.</summary>
/// <param name="Tier">free, paid, internal, guest.</param>
/// <param name="MaxInstances">-1 means unlimited.</param>
/// <param name="MaxGuests">-1 means unlimited.</param>
/// <param name="GuestsUsed">Active memberships plus unexpired pending invitations.</param>
/// <param name="EmailVerified">Whether the address has been confirmed.</param>
public sealed record PlanSummary(
    string Tier,
    int MaxInstances,
    int MaxGuests,
    int GuestsUsed,
    bool EmailVerified,
    string? SubscriptionStatus = null,
    DateTimeOffset? CurrentPeriodEnd = null,
    bool CancelAtPeriodEnd = false,
    int MaxCompanies = 0);
