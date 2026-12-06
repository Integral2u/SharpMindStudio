using Microsoft.Extensions.Hosting;
using SharpMind.Studio.Contracts.Billing;
using SharpMind.Studio.Core.Company;
using SharpMind.Studio.Registry;

namespace SharpMind.Studio.Services.Company;

/// <summary>
/// How many company workspaces the signed-in account may keep. The server can
/// send MaxCompanies; until it does, the tier is the fallback: free 0, paid 1,
/// internal unlimited. Internal handles are always unlimited. A local
/// Development build may preview Company without an account.
/// </summary>
public sealed record CompanyEntitlement(
    int MaxCompanies,
    int Used,
    string Tier,
    bool SignedIn,
    bool Development = false)
{
    public bool Unlimited => MaxCompanies < 0;
    public bool CanUse => Development || (SignedIn && (Unlimited || MaxCompanies > 0 || Used > 0));
    public bool CanCreate => Development || (SignedIn && (Unlimited || Used < MaxCompanies));

    public string Label => Development
        ? "Local development · unlimited companies"
        : !SignedIn
            ? "Sign in to use Company"
            : Unlimited
                ? "Unlimited companies"
                : MaxCompanies <= 0
                    ? "Companies are not included on this plan"
                    : $"{Used} of {MaxCompanies} company(s)";
}

public sealed class CompanyEntitlementService(
    RegistrySession session,
    IHostEnvironment environment)
{
    public CompanyEntitlement Get()
    {
        int used = CompanyWorkspaces.List().Count;
        PlanSummary? plan = session.Plan;
        string tier = (plan?.Tier ?? "free").Trim().ToLowerInvariant();

        int max = plan?.MaxCompanies ?? 0;
        if (max == 0)
        {
            max = tier switch
            {
                "internal" => -1,
                "paid" => 1,
                _ => 0,
            };
        }

        if (string.Equals(
                session.Account?.Handle, "integral2u", StringComparison.OrdinalIgnoreCase))
        {
            max = -1;
        }

        bool development = environment.IsDevelopment() && !session.IsSignedIn;
        if (development) max = -1;

        return new CompanyEntitlement(max, used, tier, session.IsSignedIn, development);
    }
}

