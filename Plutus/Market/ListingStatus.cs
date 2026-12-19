namespace Plutus.Market;

public enum ListingState
{
    /// <summary>We don't know our own price yet (open the retainer's sell list once).</summary>
    NoPrice,

    /// <summary>No market data fetched for this item yet.</summary>
    NoData,

    /// <summary>A non-fleet listing of the same quality is more than the tolerance below us.</summary>
    Undercut,

    /// <summary>No outsider below us, but another fleet retainer is: we don't go under them.</summary>
    FleetHolds,

    /// <summary>Looks fine, but this retainer hasn't been opened at the bell for a while — the listing may have changed.</summary>
    Stale,

    Ok,
}

/// <summary>One of our listings against the market. Numbers are for the listing's own quality only.</summary>
public sealed record ListingCheck(ListingState State, MarketListing? Cheapest, uint? FleetMin, uint? Median);

/// <summary>Pure (unit tested): the Listings window's status column and the undercut alert trigger (plan §4.4, §4.7).</summary>
public static class ListingStatus
{
    /// <summary>A retainer not opened at the bell for this long shows STALE instead of OK.</summary>
    public static readonly TimeSpan StaleAfter = TimeSpan.FromDays(7);

    /// <param name="ourPrice">Our unit price (null = not captured).</param>
    /// <param name="ourRetainer">The retainer holding this listing: its own Universalis listing is fleet, not "another" fleet member.</param>
    /// <param name="listings">Home-world listings, both qualities; null = not fetched.</param>
    public static ListingCheck Check(
        uint? ourPrice, bool hq, string ourRetainer, IReadOnlyList<MarketListing>? listings, IReadOnlyList<MarketSale>? sales,
        Func<string, bool> isFleet, double tolerance, bool stale)
    {
        var median = sales == null ? null : PriceMath.MedianSold(sales, hq).Median;
        if (listings == null)
            return new ListingCheck(ourPrice == null ? ListingState.NoPrice : ListingState.NoData, null, null, median);

        var cheapest = PriceMath.Lowest(listings, hq, n => !isFleet(n));
        var fleetMin = PriceMath.Lowest(listings, hq, isFleet)?.UnitPrice;
        var otherFleet = PriceMath.Lowest(listings, hq,
            n => isFleet(n) && !string.Equals(n, ourRetainer, StringComparison.OrdinalIgnoreCase));

        var state = ourPrice is not { } ours ? ListingState.NoPrice
            : cheapest is { } c && PriceMath.IsUndercut(ours, c.UnitPrice, tolerance) ? ListingState.Undercut
            : otherFleet is { } f && PriceMath.IsUndercut(ours, f.UnitPrice, tolerance) ? ListingState.FleetHolds
            : stale ? ListingState.Stale
            : ListingState.Ok;
        return new ListingCheck(state, cheapest, fleetMin, median);
    }
}

/// <summary>
/// Pure (unit tested): when an undercut is worth a chat line. Once per listing while it stays undercut — again only if
/// the cheapest competitor drops further and the cooldown has passed. Back to OK clears it, so the next undercut alerts.
/// </summary>
public sealed class UndercutAlertGate
{
    private readonly Dictionary<string, (uint Price, DateTime Utc)> _alerted = [];

    public bool ShouldAlert(string listingKey, uint competitorPrice, DateTime nowUtc, TimeSpan cooldown)
    {
        if (_alerted.TryGetValue(listingKey, out var last) && (competitorPrice >= last.Price || nowUtc - last.Utc < cooldown))
            return false;
        _alerted[listingKey] = (competitorPrice, nowUtc);
        return true;
    }

    /// <summary>The listing is no longer undercut (or gone).</summary>
    public void Clear(string listingKey) => _alerted.Remove(listingKey);

    /// <summary>Forget listings that no longer exist.</summary>
    public void KeepOnly(IReadOnlySet<string> listingKeys)
    {
        foreach (var key in _alerted.Keys.Where(k => !listingKeys.Contains(k)).ToList())
            _alerted.Remove(key);
    }
}
