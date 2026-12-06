using SharpMind.Core;
using SharpMind.Inference.Agent;
using SharpMind.Studio.Core.Agents;
using SharpMind.Studio.Core.Company;
using SharpMind.Studio.Core.Work;

namespace SharpMind.Studio.Services.Company;

/// <summary>
/// Builds the tool surface for one company role. Company agents get the file
/// tools jailed to the company workspace and the clock. Shell and process tools
/// stay out of the first version. Web access is added only when the company
/// policy allows it.
/// </summary>
public sealed class CompanyToolFactory(
    CompanyDocument company,
    string companyRoot)
{
    public IAgentBuilder Build(StudioAgentDefinition agent, string prompt)
    {
        var builder = new AgentBuilder($"Company-{agent.Name}");
        builder.WithCustomRule(prompt);
        builder.WithTools(new WorkFileTools(
            companyRoot,
            [companyRoot],
            access => Task.FromResult(access.Category != WorkToolCategory.Delete)));
        builder.WithTools(new SystemClockTools());

        if (company.External.Web == ExternalAccess.Allow)
        {
            builder.WithTools(new WorkWebTools(access =>
                Task.FromResult(IsWebAllowed(access.Path))));
        }

        return builder;
    }

    private bool IsWebAllowed(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)) return false;
        if (uri.Scheme is not ("http" or "https")) return false;
        if (company.External.AllowedHosts.Count == 0) return true;
        return company.External.AllowedHosts.Any(host =>
            string.Equals(host.Trim(), uri.Host, StringComparison.OrdinalIgnoreCase)
            || uri.Host.EndsWith("." + host.Trim(), StringComparison.OrdinalIgnoreCase));
    }
}
