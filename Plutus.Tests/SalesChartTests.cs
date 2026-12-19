using Plutus.Market;
using Xunit;

namespace Plutus.Tests;

public class SalesChartTests
{
    // 2026-12-13 00:00 UTC
    private const long Midnight = 1797120000;

    [Fact]
    public void Units_are_summed_per_day_oldest_first()
    {
        MarketSale[] sales =
        [
            new(100, 5, false, Midnight + 3600),
            new(100, 2, true, Midnight + 7200),
            new(100, 9, false, Midnight - 60),
        ];

        Assert.Equal([(Midnight - 86400, 9), (Midnight, 7)], SalesChart.UnitsPerDay(sales, TimeSpan.Zero));
    }

    [Fact]
    public void The_day_follows_the_time_zone()
    {
        // 01:00 UTC is still the day before at UTC-6; that day starts 06:00 UTC.
        MarketSale[] sales = [new(100, 4, false, Midnight + 3600)];

        Assert.Equal([(Midnight - 86400 + 6 * 3600, 4)], SalesChart.UnitsPerDay(sales, TimeSpan.FromHours(-6)));
    }
}
