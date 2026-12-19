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
    [InlineData("local", "local", "Local / offline")]
    [InlineData("guest", "guest", "Guest")]
    public void Plan_codes_map_to_picker_keys_and_names(string tier, string key, string name)
    {
        Assert.Equal(key, StudioPlanCatalog.Key(tier));
        Assert.Equal(name, StudioPlanCatalog.Name(tier));
    }

    [Theory]
    [InlineData("paid")]
    [InlineData("remote")]
    [InlineData("starter")]
    [InlineData("standard")]
    [InlineData("pro")]
    [InlineData("PRO")]
    public void Paid_plans_are_recognised(string tier) =>
        Assert.True(StudioPlanCatalog.IsPaid(tier));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("free")]
    [InlineData("internal")]
    [InlineData("local")]
    [InlineData("guest")]
    public void Non_paid_tiers_are_not_reported_as_paid(string? tier) =>
        Assert.False(StudioPlanCatalog.IsPaid(tier));

    [Fact]
    public void Guest_access_is_recognised_from_tier_or_owner()
    {
        Assert.True(StudioPlanCatalog.IsGuest("guest", null));
        Assert.True(StudioPlanCatalog.IsGuest("free", "integral2u"));
        Assert.False(StudioPlanCatalog.IsGuest("free", null));
        Assert.False(StudioPlanCatalog.IsGuest("paid", ""));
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
