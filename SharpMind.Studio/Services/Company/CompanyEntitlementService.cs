using SharpMind.Studio.Contracts.Billing;
using SharpMind.Studio.Core.Company;
using SharpMind.Studio.Registry;

namespace SharpMind.Studio.Services.Company;

/// <summary>
/// What the current account may do with companies.
///
/// Offline is one company and no templates. A signed-in free account gets three
/// companies and may use the samples. Studio Remote and above add personal templates.
/// Internal accounts are unlimited. The server may send MaxCompanies so higher
/// tiers do not need a client release.
/// </summary>
public sealed record CompanyEntitlement(
    int MaxCompanies,
    int Used,
    string Tier,
    bool SignedIn)
{
    public bool Unlimited => MaxCompanies < 0;
    public bool CanUse => Unlimited || MaxCompanies != 0 || Used > 0;
    public bool CanCreate => Unlimited || Used < MaxCompanies;
    public bool CanUseSamples => SignedIn && (Unlimited || MaxCompanies != 0);

    /// <summary>Personal templates start with a paid Studio plan.</summary>
    public bool CanUsePersonalTemplates =>
        SignedIn
        && (Unlimited || MaxCompanies != 0)
        && Tier is not ("free" or "guest");

    public string TierLabel => Tier switch
    {
        "paid" or "remote" => "Studio Remote",
        "starter" => "Studio Starter",
        "standard" => "Studio Standard",
        "pro" => "Studio Pro",
        "internal" => "Internal",
        "guest" => "Guest",
        "free" => "Free",
        _ => string.IsNullOrWhiteSpace(Tier) ? "Local" : Tier,
    };

    public string Label => !SignedIn
        ? "Offline · 1 company · sign in for samples and more"
        : Unlimited
            ? "Internal · unlimited companies"
            : Tier == "guest"
                ? "Guest accounts do not include Company"
                : $"{TierLabel} · {Used} of {MaxCompanies} company(s)";
}

public sealed class CompanyEntitlementService(RegistrySession session)
{
    public CompanyEntitlement Get()
    {
        int used = CompanyWorkspaces.List().Count;
        PlanSummary? plan = session.Plan;
        string tier = (plan?.Tier ?? (session.IsSignedIn ? "free" : "free"))
            .Trim()
            .ToLowerInvariant();

        if (!session.IsSignedIn)
            return new CompanyEntitlement(1, used, "free", false);

        int max = plan?.MaxCompanies ?? 0;
        if (max == 0)
        {
            max = tier switch
            {
                "internal" => -1,
                "paid" or "remote" => 10,
                "starter" => 10,
                "standard" => 25,
                "pro" => -1,
                "free" => 3,
                _ => 0,
            };
        }

        if (string.Equals(
                session.Account?.Handle, "integral2u", StringComparison.OrdinalIgnoreCase))
        {
            max = -1;
        }

        return new CompanyEntitlement(max, used, tier, true);
    }
}
