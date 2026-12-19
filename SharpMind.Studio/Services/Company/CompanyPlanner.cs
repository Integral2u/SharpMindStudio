using SharpMind.Studio.Core.Company;

namespace SharpMind.Studio.Services.Company;

/// <summary>
/// Builds the deterministic company plan. Managers still produce plan drafts and
/// the EA summarizes them, but the task list comes from the org chart: one unit
/// task per non-executive unit, in declaration order, each depending on the one
/// before it. That keeps the run inspectable and avoids parsing a model's plan.
/// </summary>
public static class CompanyPlanner
{
    public static CompanyPlan Build(CompanyDocument company, string directive)
    {
        ArgumentNullException.ThrowIfNull(company);
        ArgumentException.ThrowIfNullOrWhiteSpace(directive);

        var tasks = new List<CompanyTask>();
        string? previous = null;
        string? executiveUnit = company.ExecutiveRole?.UnitId;
        foreach (CompanyUnit unit in company.Units.Where(unit =>
            !string.Equals(unit.Id, executiveUnit, StringComparison.OrdinalIgnoreCase)))
        {
            CompanyRole? owner =
                company.Role(unit.ManagerRoleId)
                ?? company.Role(unit.MemberRoleIds.FirstOrDefault());
            if (owner is null) continue;

            string deliverable = string.IsNullOrWhiteSpace(owner.DeliverableScope)
                ? unit.Mission
                : owner.DeliverableScope;
            var task = new CompanyTask
            {
                Id = "task-" + unit.Id,
                Title = unit.Name,
                Description =
                    $"Directive: {directive.Trim()}\n\n"
                    + $"Unit: {unit.Name} — {unit.Mission}\n\n"
                    + $"Owner: {owner.Title}\n\n"
                    + $"Deliverable: {deliverable}",
                UnitId = unit.Id,
                OwnerRoleId = owner.Id,
                DependsOn = previous is null ? [] : [previous],
                Deliverable = deliverable,
                AcceptanceCriteria = unit.AcceptanceCriteria,
                AcceptanceChecklist = [.. unit.AcceptanceChecklist],
            };
            tasks.Add(task);
            previous = task.Id;
        }

        return new CompanyPlan
        {
            Summary = tasks.Count == 0
                ? "No units are configured."
                : $"{tasks.Count} unit task(s), run in order. "
                  + "Each unit writes its deliverables into the company Artifacts folder.",
            Tasks = tasks,
            EstimatedAgents = company.Roles.Count,
            ExternalRequests = [],
        };
    }

    public static IReadOnlyList<CompanyUnit> PlanningUnits(CompanyDocument company)
    {
        string? executiveUnit = company.ExecutiveRole?.UnitId;
        return
        [
            .. company.Units.Where(unit =>
                !string.Equals(unit.Id, executiveUnit, StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(unit.ManagerRoleId)),
        ];
    }
}
