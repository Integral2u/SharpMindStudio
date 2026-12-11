using SharpMind.Studio.Core.Company;
using Xunit;

namespace SharpMind.Studio.Tests;

public sealed class CompanyBudgetTests
{
    [Fact]
    public void DefaultBudget_GivesReviewRolesEnoughToolCalls()
    {
        var budget = new CompanyBudget();

        // A review role must read a whole build and then write its finding.
        // Twenty calls ran out before the write; forty leaves room for both.
        Assert.Equal(40, budget.MaxToolCallsPerRole);
    }
}
