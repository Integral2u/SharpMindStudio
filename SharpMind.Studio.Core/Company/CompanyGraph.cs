namespace SharpMind.Studio.Core.Company;

/// <summary>
/// Validates the org chart and answers the two questions the orchestrator must
/// not leave to the model: who may talk to whom, and what may this role decide.
/// </summary>
public static class CompanyGraph
{
    public static IReadOnlyList<string> Validate(CompanyDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var errors = new List<string>();

        var unitIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (CompanyUnit unit in document.Units)
        {
            if (string.IsNullOrWhiteSpace(unit.Id)) errors.Add("A unit has no id.");
            else if (!unitIds.Add(unit.Id)) errors.Add($"Duplicate unit id '{unit.Id}'.");
        }

        var roleIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (CompanyRole role in document.Roles)
        {
            if (string.IsNullOrWhiteSpace(role.Id)) errors.Add("A role has no id.");
            else if (!roleIds.Add(role.Id)) errors.Add($"Duplicate role id '{role.Id}'.");
            if (string.IsNullOrWhiteSpace(role.AgentId)) errors.Add($"Role '{role.Id}' has no agent.");
            if (string.IsNullOrWhiteSpace(role.UnitId)) errors.Add($"Role '{role.Id}' has no unit.");
            else if (!unitIds.Contains(role.UnitId)) errors.Add($"Role '{role.Id}' points at a missing unit.");
        }

        foreach (CompanyUnit unit in document.Units)
        {
            if (!string.IsNullOrWhiteSpace(unit.ParentUnitId)
                && !unitIds.Contains(unit.ParentUnitId))
            {
                errors.Add($"Unit '{unit.Id}' points at a missing parent.");
            }
            if (!string.IsNullOrWhiteSpace(unit.ManagerRoleId)
                && !roleIds.Contains(unit.ManagerRoleId))
            {
                errors.Add($"Unit '{unit.Id}' points at a missing manager role.");
            }
        }

        foreach (CompanyRole role in document.Roles)
        {
            if (!string.IsNullOrWhiteSpace(role.ReportsToRoleId)
                && !roleIds.Contains(role.ReportsToRoleId))
            {
                errors.Add($"Role '{role.Id}' reports to a missing role.");
            }
        }

        if (document.ExecutiveRoleId is { Length: > 0 } executive
            && !roleIds.Contains(executive))
        {
            errors.Add("The executive role is missing.");
        }

        if (HasCycle(document.Roles.Select(role => (role.Id, role.ReportsToRoleId))))
            errors.Add("The reporting lines contain a cycle.");

        if (HasCycle(document.Units.Select(unit => (unit.Id, unit.ParentUnitId))))
            errors.Add("The unit tree contains a cycle.");

        if (UnitDepth(document) > Math.Max(1, document.Budget.MaxDepth))
            errors.Add($"The org chart is deeper than the {document.Budget.MaxDepth}-level limit.");

        return errors;
    }

    public static int UnitDepth(CompanyDocument document)
    {
        int deepest = 0;
        foreach (CompanyUnit unit in document.Units)
            deepest = Math.Max(deepest, DepthOf(document, unit, new HashSet<string>(StringComparer.OrdinalIgnoreCase)));
        return deepest;
    }

    private static int DepthOf(CompanyDocument document, CompanyUnit unit, HashSet<string> seen)
    {
        if (!string.IsNullOrWhiteSpace(unit.Id) && !seen.Add(unit.Id)) return 0;
        int depth = 1;
        if (!string.IsNullOrWhiteSpace(unit.ParentUnitId)
            && document.Unit(unit.ParentUnitId) is { } parent)
        {
            depth += DepthOf(document, parent, seen);
        }
        return depth;
    }

    public static IReadOnlyList<CompanyRole> DirectReports(
        CompanyDocument document,
        string roleId) =>
        [.. document.Roles.Where(role =>
            string.Equals(role.ReportsToRoleId, roleId, StringComparison.OrdinalIgnoreCase))];

    /// <summary>
    /// The CEO (a null sender) reaches anyone. The EA reaches any manager or
    /// member. Everyone reaches their manager and the EA. A manager reaches
    /// direct reports. Nothing else is a valid channel.
    /// </summary>
    public static bool CanCommunicate(
        CompanyDocument document,
        string? fromRoleId,
        string toRoleId)
    {
        if (string.IsNullOrWhiteSpace(toRoleId)) return false;
        if (string.IsNullOrWhiteSpace(fromRoleId)) return true;

        CompanyRole? from = document.Role(fromRoleId);
        CompanyRole? to = document.Role(toRoleId);
        if (from is null || to is null) return false;
        if (string.Equals(from.Id, to.Id, StringComparison.OrdinalIgnoreCase)) return false;

        if (string.Equals(from.Id, document.ExecutiveRoleId, StringComparison.OrdinalIgnoreCase))
            return true;
        if (string.Equals(to.Id, document.ExecutiveRoleId, StringComparison.OrdinalIgnoreCase))
            return true;
        if (string.Equals(from.ReportsToRoleId, to.Id, StringComparison.OrdinalIgnoreCase))
            return true;
        if (string.Equals(to.ReportsToRoleId, from.Id, StringComparison.OrdinalIgnoreCase))
            return true;

        // Two managers in the same unit may coordinate; members stay on their
        // manager's line.
        if (string.Equals(from.UnitId, to.UnitId, StringComparison.OrdinalIgnoreCase)
            && IsManager(document, from)
            && IsManager(document, to))
        {
            return true;
        }

        return false;
    }

    public static bool IsManager(CompanyDocument document, CompanyRole role) =>
        document.Units.Any(unit =>
            string.Equals(unit.ManagerRoleId, role.Id, StringComparison.OrdinalIgnoreCase));

    public static CompanyRole? ManagerOf(CompanyDocument document, CompanyRole role)
    {
        if (string.IsNullOrWhiteSpace(role.ReportsToRoleId)) return null;
        return document.Role(role.ReportsToRoleId);
    }

    /// <summary>
    /// A role inherits the company policy. A role may narrow it, but the result
    /// is never wider than the company setting for external categories.
    /// </summary>
    public static CompanyExternalPolicy EffectiveExternal(
        CompanyDocument document,
        CompanyRole role)
    {
        CompanyExternalPolicy company = document.External;

        // There is no per-role external policy in the first version; the hook
        // exists so a future role editor can only narrow the company ceiling.
        _ = role;
        return company;
    }

    public static decimal SpendLimitFor(CompanyDocument document, CompanyRole? role) =>
        Math.Min(
            document.Budget.SpendLimit,
            role?.SpendLimit ?? document.Budget.SpendLimit);

    private static bool HasCycle(IEnumerable<(string Id, string? Parent)> edges)
    {
        var map = edges
            .Where(edge => !string.IsNullOrWhiteSpace(edge.Id))
            .ToDictionary(edge => edge.Id, edge => edge.Parent, StringComparer.OrdinalIgnoreCase);

        foreach (string start in map.Keys)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string? current = start;
            while (!string.IsNullOrWhiteSpace(current) && map.TryGetValue(current, out string? parent))
            {
                if (!seen.Add(current)) return true;
                current = parent;
            }
        }

        return false;
    }
}
