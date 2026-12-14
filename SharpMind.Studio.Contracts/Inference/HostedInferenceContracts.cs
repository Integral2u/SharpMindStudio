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
