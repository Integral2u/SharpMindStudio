namespace SharpMind.Studio.Contracts.Inference;

/// <summary>Hosted inference credit and tier for the signed-in account.</summary>
public sealed record HostedBalance(string Tier, decimal Balance, string Currency);

/// <summary>One settled hosted inference usage row.</summary>
public sealed record HostedUsageRecord(
    string Id,
    string Model,
    string Tier,
    int PromptTokens,
    int CompletionTokens,
    decimal RetailCost,
    DateTimeOffset CreatedAt);

/// <summary>Recent usage plus the account's current inference tier.</summary>
public sealed record HostedUsageResponse(string Tier, IReadOnlyList<HostedUsageRecord> Usage);

/// <summary>One month of retail spend and request counts.</summary>
public sealed record HostedUsageMonth(
    string Month,
    int Requests,
    int PromptTokens,
    int CompletionTokens,
    decimal RetailCost);

/// <summary>Monthly usage for the account chart.</summary>
public sealed record HostedMonthlyUsageResponse(
    string Tier,
    IReadOnlyList<HostedUsageMonth> Months);

/// <summary>A Stripe checkout URL, or a simulated internal test credit.</summary>
public sealed record HostedTopUpResult(string? Url, bool Simulated = false, decimal? Balance = null);
