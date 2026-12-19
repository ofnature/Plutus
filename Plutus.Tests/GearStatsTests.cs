using Plutus.Market;
using Xunit;

namespace Plutus.Tests;

public class GearStatsTests
{
    // Courtly Lover's War Scythe as the sheet has it (2026-12-14).
    private static readonly GearFacts Scythe = new(138, 69, 3200, 0, 0, 0, 0,
        [(1, 681), (3, 750), (22, 382), (27, 267)],
        [(12, 15), (13, 8), (1, 76), (3, 83), (22, 42), (27, 30)]);

    [Fact]
    public void Nq_is_the_sheet_values_with_zeroes_left_out()
    {
        var stats = GearStats.Of(Scythe, hq: false);
        Assert.Equal(138, stats[GearStats.PhysicalDamage]);
        Assert.Equal(69, stats[GearStats.MagicDamage]);
        Assert.Equal(3200, stats[GearStats.Delay]);
        Assert.Equal(681, stats[1]);
        Assert.False(stats.ContainsKey(GearStats.Defense));
        Assert.False(stats.ContainsKey(GearStats.BlockRate));
    }

    [Fact]
    public void Hq_adds_the_hq_bonus_to_damage_and_stats()
    {
        var stats = GearStats.Of(Scythe, hq: true);
        Assert.Equal(153, stats[GearStats.PhysicalDamage]);
        Assert.Equal(77, stats[GearStats.MagicDamage]);
        Assert.Equal(757, stats[1]);
        Assert.Equal(424, stats[22]);
    }

    [Fact]
    public void Hq_can_add_a_stat_the_nq_piece_lacks()
    {
        // Rakshasa Necklace of Slaying: no defense NQ, +1 / +1 HQ.
        var necklace = new GearFacts(0, 0, 0, 0, 0, 0, 0, [(1, 60)], [(21, 1), (24, 1), (1, 7)]);
        Assert.False(GearStats.Of(necklace, false).ContainsKey(GearStats.Defense));
        Assert.Equal(1, GearStats.Of(necklace, true)[GearStats.Defense]);
        Assert.Equal(67, GearStats.Of(necklace, true)[1]);
    }

    [Fact]
    public void Slots_follow_the_equip_slot_category()
    {
        Assert.Equal([0], GearStats.Slots(1, -1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0));   // two-handed weapon
        Assert.Equal([1], GearStats.Slots(0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0));    // shield
        Assert.Equal([3], GearStats.Slots(0, 0, -1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0));   // body that also covers the head
        Assert.Equal([9], GearStats.Slots(0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0));    // necklace
        Assert.Equal([11, 12], GearStats.Slots(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 1)); // ring
        Assert.Empty(GearStats.Slots(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0));
    }
}
