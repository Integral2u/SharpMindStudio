namespace SharpMind.Studio.Contracts.Billing;

/// <summary>Where to send the browser to complete a subscription.</summary>
/// <param name="Url">Provider-hosted checkout page.</param>
public sealed record CheckoutResponse(string Url);

/// <summary>Where to send the browser to manage an existing subscription.</summary>
/// <param name="Url">Provider-hosted billing portal.</param>
public sealed record PortalResponse(string Url);

/// <summary>Change the signed-in account to another Studio plan.</summary>
/// <param name="Plan">remote, starter, standard or pro.</param>
public sealed record ChangePlanRequest(string Plan);

/// <summary>Schedule or resume cancellation at period end.</summary>
/// <param name="Cancel">True schedules cancellation; false resumes the subscription.</param>
public sealed record CancelPlanRequest(bool Cancel = true);

/// <summary>Result of an in-app plan change or cancellation.</summary>
/// <param name="Tier">The account tier after the change.</param>
/// <param name="Simulated">True when an internal/test account was simulated without Stripe.</param>
/// <param name="CancelAtPeriodEnd">Whether cancellation is scheduled at period end.</param>
/// <param name="CurrentPeriodEnd">Current billing period end when known.</param>
public sealed record BillingChangeResponse(
    string Tier,
    bool Simulated = false,
    bool CancelAtPeriodEnd = false,
    DateTimeOffset? CurrentPeriodEnd = null);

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
    int MaxCompanies = 0,
    int? MaxSessions = null,
    int? MaxWork = null,
    int? MaxConcurrent = null,
    int? MaxInvites = null,
    int SessionsUsed = 0);
