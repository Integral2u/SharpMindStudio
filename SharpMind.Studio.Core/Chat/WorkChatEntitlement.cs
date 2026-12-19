namespace SharpMind.Studio.Core.Chat;

/// <summary>
/// What the current account may do with saved Work chats. Offline is local 3;
/// signed-in accounts use the server's plan limit and fall back to the tier
/// defaults when an older server does not send the field.
/// </summary>
public sealed record WorkChatEntitlement(int Limit, int Used, string Tier, bool SignedIn)
{
    public bool Unlimited => Limit < 0;
    public bool CanCreate => Unlimited || Used < Limit;

    public string UsageLabel => Unlimited ? "Unlimited" : $"{Used} of {Limit}";
    public string Label => SignedIn ? $"Work chats: {UsageLabel}" : $"Local Work chats: {UsageLabel}";

    public string LimitMessage => Limit <= 0
        ? "Your plan does not include Work chats. Upgrade to create one."
        : $"Your plan includes {Limit} Work chat{(Limit == 1 ? "" : "s")}. "
          + "Delete one or upgrade to create another.";

    public static WorkChatEntitlement Resolve(
        string? tier,
        bool signedIn,
        int? maxWork,
        int used)
    {
        string normalized = (tier ?? string.Empty).Trim().ToLowerInvariant();

        if (!signedIn)
            return new WorkChatEntitlement(3, used, "local", false);

        int fallback = normalized switch
        {
            "internal" => -1,
            "paid" or "remote" => 5,
            "starter" => 10,
            "standard" => 25,
            "pro" => 50,
            "free" => 3,
            _ => 3,
        };

        return new WorkChatEntitlement(
            maxWork ?? fallback,
            used,
            normalized.Length == 0 ? "free" : normalized,
            true);
    }
}
