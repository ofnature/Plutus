namespace Plutus.Market;

/// <summary>Pure (unit tested): series for the market window's charts.</summary>
public static class SalesChart
{
    private const long Day = 86_400;

    /// <summary>Units sold per day of the given time zone, oldest first: (the day's first second as Unix time, units).
    /// Days without a sale are left out.</summary>
    public static List<(long DayUnix, int Units)> UnitsPerDay(IEnumerable<MarketSale> sales, TimeSpan utcOffset)
    {
        var offset = (long)utcOffset.TotalSeconds;
        return sales.GroupBy(s => (s.Unix + offset) / Day)
            .OrderBy(g => g.Key)
            .Select(g => (g.Key * Day - offset, g.Sum(s => s.Quantity)))
            .ToList();
    }
}
