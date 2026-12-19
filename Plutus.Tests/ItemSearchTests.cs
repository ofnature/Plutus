using Plutus.Market;
using Xunit;

namespace Plutus.Tests;

public class ItemSearchTests
{
    private static readonly string[] Names = ["Cobalt Ingot", "Iron Ore", "Darksteel Ore", "Iron Ingot", "High Iron Ore", "Iron"];

    [Fact]
    public void Starts_with_first_then_shorter_then_alphabetical()
    {
        Assert.Equal(["Iron", "Iron Ore", "Iron Ingot", "High Iron Ore"], ItemSearch.Rank(Names, n => n, "iron", 10));
    }

    [Fact]
    public void Stops_at_the_limit_and_finds_nothing_for_a_miss()
    {
        Assert.Equal(["Iron Ore", "Darksteel Ore"], ItemSearch.Rank(Names, n => n, "ore", 2));
        Assert.Empty(ItemSearch.Rank(Names, n => n, "mythril", 10));
    }
}
