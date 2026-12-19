namespace Plutus.Market;

/// <summary><c>World</c> is only filled by a data-centre read (the market window); a home-world read leaves it empty.</summary>
public readonly record struct MarketListing(uint UnitPrice, int Quantity, bool Hq, string RetainerName, long ReviewUnix, string World = "");
public readonly record struct MarketSale(uint UnitPrice, int Quantity, bool Hq, long Unix, string World = "", string Buyer = "");

/// <summary>Per-quality numbers for one item — the edge panel's two columns.</summary>
public sealed record QualityView(
    bool Hq,
    MarketListing? LowestCompetitor,
    MarketListing? LowestFleet,
    uint? MedianSold,
    int SalesUsed,
    uint Floor,
    uint? MedianTarget,
    uint? UndercutTarget,
    bool VendorIt,
    uint? RecentSold = null,
    uint? SplitTarget = null);

/// <summary>
/// Pure pricing rules (plan §4.4, locked 2026-10-24). No game or network access — unit tested.
/// NQ and HQ never mix: every function takes the quality and filters to it.
/// </summary>
public static class PriceMath
{
    /// <summary>Median of the most recent <paramref name="maxSales"/> sales of this quality, trimming
    /// the top/bottom <paramref name="trim"/> fraction once there are at least 5 sales.</summary>
    public static (uint? Median, int Used) MedianSold(IEnumerable<MarketSale> sales, bool hq, int maxSales = 20, double trim = 0.1)
    {
        var prices = sales.Where(s => s.Hq == hq && s.UnitPrice > 0)
            .OrderByDescending(s => s.Unix)
            .Take(maxSales)
            .Select(s => s.UnitPrice)
            .OrderBy(p => p)
            .ToList();

        if (prices.Count == 0)
            return (null, 0);

        if (prices.Count >= 5)
        {
            var cut = (int)Math.Floor(prices.Count * trim);
            prices = prices.Skip(cut).Take(prices.Count - 2 * cut).ToList();
        }

        var mid = prices.Count / 2;
        var median = prices.Count % 2 == 1
            ? prices[mid]
            : (uint)Math.Round((prices[mid - 1] + (double)prices[mid]) / 2.0, MidpointRounding.AwayFromZero);
        return (median, prices.Count);
    }

    /// <summary>How far the default price goes from what it recently sold for toward the cheapest listing
    /// (decided 2026-10-30 from the operator's own method: "history 2,700, lowest listing 3,700 → I list around 3,000–3,300").</summary>
    public const double SplitFraction = 1.0 / 3.0;

    /// <summary>Sales the split looks at — the operator reads the last 10 in the game's history window.</summary>
    public const int SplitRecentSales = 10;

    /// <summary>
    /// The default price: a third of the way from the recent selling price up to the cheapest competitor.
    /// When a competitor already sits at or below the recent price there is no gap — undercut them instead.
    /// Null without both numbers. Not clamped here (see <see cref="Clamp"/>).
    /// </summary>
    public static uint? Split(uint? recentSold, uint? lowestCompetitor, int undercutStep = 1)
    {
        if (recentSold is not { } sold || lowestCompetitor is not { } low)
            return null;
        if (low <= sold)
            return low > (uint)undercutStep ? low - (uint)undercutStep : null;
        return sold + (uint)Math.Round((low - sold) * SplitFraction, MidpointRounding.AwayFromZero);
    }

    /// <summary>How often it sells (shown, never priced in): sales of this quality in the 7 days before
    /// <paramref name="nowUnix"/>, and when the newest one was (unix seconds; null = none).</summary>
    public static (int Last7Days, long? LastUnix) Pace(IEnumerable<MarketSale> sales, bool hq, long nowUnix)
    {
        var mine = sales.Where(s => s.Hq == hq && s.Unix > 0).ToList();
        return (mine.Count(s => s.Unix >= nowUnix - 7 * 86_400), mine.Count == 0 ? null : mine.Max(s => s.Unix));
    }

    public static MarketListing? Lowest(IEnumerable<MarketListing> listings, bool hq, Func<string, bool> include) =>
        listings.Where(l => l.Hq == hq && l.UnitPrice > 0 && include(l.RetainerName))
            .OrderBy(l => l.UnitPrice)
            .Cast<MarketListing?>()
            .FirstOrDefault();

    /// <summary>The floor: twice what a merchant pays. Below this, vendor it.</summary>
    public static uint Floor(uint vendorPrice) => checked(vendorPrice * 2);

    /// <summary>True when a competitor is more than <paramref name="tolerance"/> (fraction) below us.</summary>
    public static bool IsUndercut(uint ours, uint competitor, double tolerance = 0.01) =>
        competitor < ours * (1.0 - tolerance);

    /// <summary>Apply a target to the two clamps: never below the floor, never below another fleet member.
    /// Returns null when the result would sit at/below the floor (→ VENDOR IT).</summary>
    public static uint? Clamp(uint target, uint floor, uint? otherFleetLowest)
    {
        if (otherFleetLowest is { } f && target < f)
            target = f; // match the fleet member, never go under them
        return target <= floor ? null : target;
    }

    public static QualityView Build(
        IReadOnlyList<MarketListing> listings, IReadOnlyList<MarketSale> sales, bool hq, uint vendorPrice,
        Func<string, bool> isFleet, string? ownRetainerName = null, int undercutStep = 1)
    {
        var floor = Floor(vendorPrice);
        var lowestComp = Lowest(listings, hq, n => !isFleet(n));
        var lowestOtherFleet = Lowest(listings, hq, n => isFleet(n) && !string.Equals(n, ownRetainerName, StringComparison.OrdinalIgnoreCase));
        var (median, used) = MedianSold(sales, hq);

        var medianTarget = median is { } m ? Clamp(m, floor, lowestOtherFleet?.UnitPrice) : null;
        uint? undercutTarget = null;
        if (lowestComp is { } lc && lc.UnitPrice > (uint)undercutStep)
            undercutTarget = Clamp(lc.UnitPrice - (uint)undercutStep, floor, lowestOtherFleet?.UnitPrice);

        var (recent, _) = MedianSold(sales, hq, SplitRecentSales);
        var split = Split(recent, lowestComp?.UnitPrice, undercutStep);
        var splitTarget = split is { } sp ? Clamp(sp, floor, lowestOtherFleet?.UnitPrice) : null;

        var vendorIt = (median != null || lowestComp != null) && medianTarget == null && undercutTarget == null && splitTarget == null;
        return new QualityView(hq, lowestComp, Lowest(listings, hq, isFleet), median, used, floor, medianTarget, undercutTarget, vendorIt,
            recent, splitTarget);
    }
}
