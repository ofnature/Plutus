using Plutus.Market;
using Xunit;

namespace Plutus.Tests;

public class PriceMathTests
{
    private static readonly List<MarketSale> Sales =
    [
        new(100, 1, false, 10), new(200, 1, false, 9), new(300, 1, false, 8),
        new(5000, 1, true, 7), new(6000, 1, true, 6),
    ];

    private static bool Fleet(string n) => n is "Mine" or "Bob";

    [Fact]
    public void Median_is_per_quality()
    {
        Assert.Equal(200u, PriceMath.MedianSold(Sales, hq: false).Median);
        Assert.Equal(5500u, PriceMath.MedianSold(Sales, hq: true).Median);
    }

    [Fact]
    public void Median_trims_outliers()
    {
        var many = Enumerable.Range(1, 10).Select(i => new MarketSale((uint)(i * 100), 1, false, i))
            .Append(new MarketSale(1_000_000, 1, false, 11)).ToList();
        Assert.Equal(600u, PriceMath.MedianSold(many, false).Median);
    }

    [Fact]
    public void Lowest_competitor_excludes_fleet()
    {
        var listings = new List<MarketListing> { new(900, 1, false, "Mine", 0), new(1000, 1, false, "Rando", 0) };
        var v = PriceMath.Build(listings, Sales, false, 10, Fleet, "Bob");
        Assert.Equal(1000u, v.LowestCompetitor?.UnitPrice);
        Assert.Equal(999u, v.UndercutTarget);
    }

    [Fact]
    public void Never_prices_below_another_fleet_member()
    {
        var listings = new List<MarketListing> { new(800, 1, false, "Rando", 0), new(900, 1, false, "Mine", 0) };
        var v = PriceMath.Build(listings, Sales, false, 10, Fleet, "Bob");
        Assert.Equal(900u, v.UndercutTarget);
    }

    [Fact]
    public void Floor_is_twice_vendor_and_flags_vendor_it()
    {
        var listings = new List<MarketListing> { new(1000, 1, false, "Rando", 0) };
        var v = PriceMath.Build(listings, Sales, false, vendorPrice: 600, Fleet, "Bob"); // floor 1,200
        Assert.Equal(1200u, v.Floor);
        Assert.True(v.VendorIt);
        Assert.Null(v.UndercutTarget);
    }

    [Fact]
    public void No_hq_sales_means_no_hq_median()
    {
        var nqOnly = Sales.Where(s => !s.Hq).ToList();
        var v = PriceMath.Build([], nqOnly, hq: true, 10, Fleet);
        Assert.Null(v.MedianSold);
        Assert.Null(v.MedianTarget);
    }

    // The game's history window for Lar Ingot, 2026-10-30, newest first (one HQ sale at 6,969 among them).
    private static readonly List<MarketSale> LarIngotHistory = new[]
    {
        (3000u, false), (3000u, false), (2998u, false), (6969u, true), (2912u, false), (2997u, false), (2000u, false),
        (2500u, false), (2499u, false), (399u, false), (300u, false), (400u, false), (2499u, false), (2499u, false),
        (2500u, false), (2250u, false), (2997u, false), (2490u, false), (2997u, false), (2000u, false),
    }.Select((s, i) => new MarketSale(s.Item1, 1, s.Item2, 1000 - i)).ToList();

    private static readonly List<MarketListing> LarIngotBoard =
    [
        new(3995, 10, false, "Hilary", 0), new(3999, 2, false, "Angelsparkledust", 0), new(4000, 2, false, "Kalistra", 0),
        new(7301, 4, false, "Shoshawna", 0), new(8012, 92, false, "Mammonn", 0),
    ];

    [Fact]
    public void Split_is_a_third_up_from_recent_sales_to_the_lowest_listing()
    {
        // Last 10 NQ sales, extremes trimmed → 2,706 (the operator's "sells for about 2,700");
        // 2,706 + (3,995 − 2,706) / 3 = 3,136. The operator listed at 3,000 by hand.
        var v = PriceMath.Build(LarIngotBoard, LarIngotHistory, hq: false, vendorPrice: 12, Fleet);

        Assert.Equal(2706u, v.RecentSold);
        Assert.Equal(3136u, v.SplitTarget);
    }

    [Theory]
    [InlineData(2700u, 3700u, 3033u)] // the operator's own example: "around 3,000–3,300"
    [InlineData(3000u, 2950u, 2949u)] // a listing already under recent sales: no gap, undercut it
    [InlineData(3000u, 3000u, 2999u)]
    public void Split_rule(uint sold, uint lowest, uint expected) =>
        Assert.Equal(expected, PriceMath.Split(sold, lowest));

    [Fact]
    public void Split_needs_both_recent_sales_and_a_listing()
    {
        Assert.Null(PriceMath.Split(null, 3700));
        Assert.Null(PriceMath.Split(2700, null));
    }

    [Fact]
    public void Split_is_clamped_like_the_others()
    {
        // Another fleet box listed at 3,500 → the split (3,136) matches it instead of going under.
        var withFleet = LarIngotBoard.Append(new MarketListing(3500, 1, false, "Mine", 0)).ToList();
        Assert.Equal(3500u, PriceMath.Build(withFleet, LarIngotHistory, false, 12, Fleet, "Bob").SplitTarget);

        // Vendor 2,000 → floor 4,000: the split is under it → no target.
        Assert.Null(PriceMath.Build(LarIngotBoard, LarIngotHistory, false, 2000, Fleet).SplitTarget);
    }

    [Fact]
    public void Pace_counts_this_quality_in_the_last_week()
    {
        const long now = 1_000_000;
        List<MarketSale> sales =
        [
            new(100, 1, false, now - 3_600), new(100, 1, false, now - 6 * 86_400), new(100, 1, false, now - 8 * 86_400),
            new(500, 1, true, now - 60),
        ];

        Assert.Equal((2, now - 3_600), PriceMath.Pace(sales, hq: false, now));
        Assert.Equal((1, now - 60), PriceMath.Pace(sales, hq: true, now));
        Assert.Equal((0, (long?)null), PriceMath.Pace([], hq: false, now));
    }

    [Theory]
    [InlineData(1000u, 995u, false)]
    [InlineData(1000u, 980u, true)]
    public void Undercut_tolerance_is_one_percent(uint ours, uint theirs, bool expected) =>
        Assert.Equal(expected, PriceMath.IsUndercut(ours, theirs));
}
