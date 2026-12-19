namespace SharpMind.Studio.Core.Billing;

/// <summary>One paid Studio plan shown in the in-app plan picker.</summary>
public sealed record StudioPlanOption(
    string Key,
    string Name,
    decimal MonthlyPrice,
    string LimitsSummary);

/// <summary>
/// Display copy for the four paid plans. Limits are enforced by the registry;
/// keep this list in sync with the shipped plan defaults.
/// </summary>
public static class StudioPlanCatalog
{
    public static readonly IReadOnlyList<StudioPlanOption> Plans =
    [
        new("remote", "Studio Remote", 5m,
            "1 guest seat, 5 Work chats, 3 active sessions, 10 companies"),
        new("starter", "Studio Starter", 10m,
            "1 guest seat, 10 Work chats, 4 active sessions, 10 companies"),
        new("standard", "Studio Standard", 25m,
            "3 guest seats, 25 Work chats, 5 active sessions, 25 companies"),
        new("pro", "Studio Pro", 50m,
            "5 guest seats, 50 Work chats, 10 active sessions, unlimited companies"),
    ];

    public static bool IsPaid(string? tier) =>
        Key(tier) is "remote" or "starter" or "standard" or "pro";

    public static bool IsGuest(string? tier, string? ownerHandle = null) =>
        string.Equals(tier?.Trim(), "guest", StringComparison.OrdinalIgnoreCase)
        || !string.IsNullOrWhiteSpace(ownerHandle);

    public static string Key(string? tier) => tier?.Trim().ToLowerInvariant() switch
    {
        "paid" or "remote" => "remote",
        "starter" => "starter",
        "standard" => "standard",
        "pro" => "pro",
        _ => tier?.Trim().ToLowerInvariant() ?? "free",
    };

    public static string Name(string? tier) => tier?.Trim().ToLowerInvariant() switch
    {
        "paid" or "remote" => "Studio Remote",
        "starter" => "Studio Starter",
        "standard" => "Studio Standard",
        "pro" => "Studio Pro",
        "internal" => "Internal",
        "local" => "Local / offline",
        "guest" => "Guest",
        "free" or null => "Free",
        { } other => other,
    };
}
