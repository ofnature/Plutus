using Plutus.Market;
using Xunit;

namespace Plutus.Tests;

public class ItemFilterTests
{
    private static ItemFacts Item(uint id, string name, uint category = 1, int itemLevel = 1, int equipLevel = 1, int rarity = 1,
        uint jobCategory = 0, bool gear = false, bool hq = false, bool tradable = true, bool marketable = true) =>
        new(id, name, 0, category, itemLevel, equipLevel, rarity, jobCategory, gear, hq, tradable, marketable, false, false, false);

    private static readonly ItemFacts Ore = Item(1, "Iron Ore", category: 48);
    private static readonly ItemFacts Scythe = Item(2, "Courtly Lover's War Scythe", category: 108, itemLevel: 740, equipLevel: 100,
        rarity: 2, jobCategory: 180, gear: true, hq: true);
    private static readonly ItemFacts Token = Item(3, "Irregular Tomestone", tradable: false, marketable: false);

    [Fact]
    public void An_empty_filter_lets_everything_through()
    {
        var filter = new ItemFilter();
        Assert.All(new[] { Ore, Scythe, Token }, i => Assert.True(filter.Matches(i)));
    }

    [Fact]
    public void Text_category_rarity_and_levels_narrow()
    {
        Assert.True(new ItemFilter { Text = "iron" }.Matches(Ore));
        Assert.False(new ItemFilter { Text = "iron" }.Matches(Scythe));
        Assert.True(new ItemFilter { Category = 108, Rarity = 2, MinItemLevel = 700, MinEquipLevel = 100 }.Matches(Scythe));
        Assert.False(new ItemFilter { MaxItemLevel = 700 }.Matches(Scythe));
        Assert.False(new ItemFilter { Rarity = 3 }.Matches(Scythe));
        Assert.True(new ItemFilter { Patch = "7.0" }.Matches(Scythe with { Patch = "7.0" }));
        Assert.False(new ItemFilter { Patch = "7.0" }.Matches(Scythe with { Patch = "6.4" }));
        Assert.False(new ItemFilter { Patch = "7.0" }.Matches(Scythe));
    }

    [Fact]
    public void A_class_only_passes_gear_it_can_equip()
    {
        var reaper = new ItemFilter { JobCategories = new HashSet<uint> { 180 } };
        Assert.True(reaper.Matches(Scythe));
        Assert.False(reaper.Matches(Ore));
        Assert.False(new ItemFilter { JobCategories = new HashSet<uint> { 5 } }.Matches(Scythe));
    }

    [Fact]
    public void Only_switches_and_book_lookups_narrow()
    {
        Assert.False(new ItemFilter { OnlyTradable = true }.Matches(Token));
        Assert.False(new ItemFilter { OnlyMarketable = true }.Matches(Token));
        Assert.True(new ItemFilter { OnlyIds = new HashSet<uint> { 2 } }.Matches(Scythe));
        Assert.False(new ItemFilter { OnlyIds = new HashSet<uint> { 2 } }.Matches(Ore));
        Assert.True(new ItemFilter { OnlyHq = true }.Matches(Scythe));
        Assert.False(new ItemFilter { OnlyHq = true }.Matches(Ore));
        Assert.True(new ItemFilter { Craftable = id => id == 2 }.Matches(Scythe));
        Assert.False(new ItemFilter { Craftable = id => id == 2, SoldByNpc = _ => false }.Matches(Scythe));
    }
}
