using SharpMind.Studio.Core.Billing;
using Xunit;

namespace SharpMind.Studio.Tests;

public sealed class StudioPlanCatalogTests
{
    [Theory]
    [InlineData("paid", "remote", "Studio Remote")]
    [InlineData("remote", "remote", "Studio Remote")]
    [InlineData("starter", "starter", "Studio Starter")]
    [InlineData("standard", "standard", "Studio Standard")]
    [InlineData("pro", "pro", "Studio Pro")]
    [InlineData("free", "free", "Free")]
    [InlineData("internal", "internal", "Internal")]
    public void Plan_codes_map_to_picker_keys_and_names(string tier, string key, string name)
    {
        Assert.Equal(key, StudioPlanCatalog.Key(tier));
        Assert.Equal(name, StudioPlanCatalog.Name(tier));
    }

    [Fact]
    public void Catalog_lists_the_four_paid_plans_in_order()
    {
        Assert.Equal(
            ["remote", "starter", "standard", "pro"],
            StudioPlanCatalog.Plans.Select(plan => plan.Key).ToArray());
        Assert.Equal(
            [5m, 10m, 25m, 50m],
            StudioPlanCatalog.Plans.Select(plan => plan.MonthlyPrice).ToArray());
    }
}
