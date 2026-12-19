using Plutus.Market;
using Xunit;

namespace Plutus.Tests;

public class ListingStatusTests
{
    private static readonly HashSet<string> Fleet = new(StringComparer.OrdinalIgnoreCase) { "Mine", "Alt" };

    private static MarketListing L(uint price, string who, bool hq = false) => new(price, 1, hq, who, 0);

    private static ListingCheck Check(uint? ours, params MarketListing[] listings) =>
        ListingStatus.Check(ours, false, "Mine", listings, [], Fleet.Contains, 0.01, stale: false);

    [Fact]
    public void Outsider_more_than_1_percent_below_is_undercut()
    {
        var c = Check(1000, L(1000, "Mine"), L(980, "Stranger"));
        Assert.Equal(ListingState.Undercut, c.State);
        Assert.Equal(980u, c.Cheapest!.Value.UnitPrice);
        Assert.Equal(1000u, c.FleetMin);
    }

    [Fact]
    public void Within_tolerance_is_ok() =>
        Assert.Equal(ListingState.Ok, Check(1000, L(1000, "Mine"), L(995, "Stranger")).State);

    [Fact]
    public void Our_own_listing_is_not_a_competitor() =>
        Assert.Equal(ListingState.Ok, Check(1000, L(900, "mine"), L(1200, "Stranger")).State);

    [Fact]
    public void Fleet_member_below_us_holds()
    {
        var c = Check(1000, L(800, "Alt"), L(1000, "Mine"), L(1100, "Stranger"));
        Assert.Equal(ListingState.FleetHolds, c.State);
        Assert.Equal(800u, c.FleetMin);
    }

    [Fact]
    public void Outsider_below_the_fleet_member_is_still_undercut() =>
        Assert.Equal(ListingState.Undercut, Check(1000, L(800, "Alt"), L(700, "Stranger")).State);

    [Fact]
    public void Other_quality_never_counts()
    {
        var c = Check(1000, L(500, "Stranger", hq: true));
        Assert.Equal(ListingState.Ok, c.State);
        Assert.Null(c.Cheapest);
    }

    [Fact]
    public void Unknown_price_and_missing_data()
    {
        Assert.Equal(ListingState.NoPrice, Check(null, L(500, "Stranger")).State);
        Assert.Equal(ListingState.NoData, ListingStatus.Check(1000, false, "Mine", null, null, Fleet.Contains, 0.01, false).State);
    }

    [Fact]
    public void Stale_only_replaces_ok()
    {
        Assert.Equal(ListingState.Stale, ListingStatus.Check(1000, false, "Mine", [L(1200, "Stranger")], [], Fleet.Contains, 0.01, true).State);
        Assert.Equal(ListingState.Undercut, ListingStatus.Check(1000, false, "Mine", [L(900, "Stranger")], [], Fleet.Contains, 0.01, true).State);
    }

    [Fact]
    public void Median_is_per_quality()
    {
        MarketSale[] sales = [new(100, 1, false, 3), new(120, 1, false, 2), new(5000, 1, true, 1)];
        var c = ListingStatus.Check(1000, false, "Mine", [], sales, Fleet.Contains, 0.01, false);
        Assert.Equal(110u, c.Median);
    }

    [Fact]
    public void Alert_once_then_only_when_deeper_after_cooldown()
    {
        var gate = new UndercutAlertGate();
        var t = new DateTime(2026, 11, 21, 12, 0, 0, DateTimeKind.Utc);
        var cooldown = TimeSpan.FromMinutes(10);

        Assert.True(gate.ShouldAlert("k", 900, t, cooldown));
        Assert.False(gate.ShouldAlert("k", 900, t.AddHours(1), cooldown));   // same undercut: once
        Assert.False(gate.ShouldAlert("k", 850, t.AddMinutes(5), cooldown)); // deeper but inside cooldown
        Assert.True(gate.ShouldAlert("k", 850, t.AddMinutes(11), cooldown)); // deeper, cooldown passed

        gate.Clear("k");                                                     // back to OK
        Assert.True(gate.ShouldAlert("k", 990, t.AddMinutes(12), cooldown));
    }
}
