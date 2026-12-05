namespace SharpMind.Studio.Contracts.Admin;

/// <summary>One account in the master admin list.</summary>
public sealed record AdminAccount(
    string Id,
    string Handle,
    string Email,
    string Tier,
    string Role,
    string Status,
    bool EmailVerified,
    DateTimeOffset CreatedAt,
    string? StripeCustomerId,
    int MaxInstances,
    int MaxGuests,
    string? SubscriptionStatus = null,
    DateTimeOffset? CurrentPeriodEnd = null,
    bool CancelAtPeriodEnd = false);

/// <summary>Master admin account list.</summary>
public sealed record AdminAccountsResponse(IReadOnlyList<AdminAccount> Accounts);

/// <summary>Grant or remove the internal testing tier. Only internal tiers can be removed.</summary>
public sealed record AdminSetInternalRequest(bool Internal);
