namespace Plutus.Market;

/// <summary>One piece of gear as the Item sheet has it: the fixed columns, its bonus stats (BaseParam id → value)
/// and what HQ adds on top (BaseParamSpecial, only meaningful when the item can be HQ).</summary>
public sealed record GearFacts(
    int DamagePhys, int DamageMag, int DelayMs, int BlockRate, int Block, int DefensePhys, int DefenseMag,
    IReadOnlyList<(uint Param, int Value)> Params, IReadOnlyList<(uint Param, int Value)> HqBonus);

/// <summary>Pure (unit tested): the numbers the compare window puts side by side.</summary>
public static class GearStats
{
    // BaseParam rows the fixed columns belong to (checked offline 2026-12-14; HQ bonuses for them arrive as
    // BaseParamSpecial with these ids — Courtly Lover's War Scythe: 12 = +15, 13 = +8).
    public const uint PhysicalDamage = 12, MagicDamage = 13, Delay = 14, BlockRate = 17, BlockStrength = 18,
        Defense = 21, MagicDefense = 24;

    /// <summary>BaseParam id → value, zeroes left out. Delay is in milliseconds. HQ adds the HQ bonus; NQ never does.</summary>
    public static Dictionary<uint, int> Of(GearFacts gear, bool hq)
    {
        var stats = new Dictionary<uint, int>();
        void Add(uint param, int value)
        {
            if (param != 0 && value != 0)
                stats[param] = stats.GetValueOrDefault(param) + value;
        }

        Add(PhysicalDamage, gear.DamagePhys);
        Add(MagicDamage, gear.DamageMag);
        Add(Delay, gear.DelayMs);
        Add(BlockRate, gear.BlockRate);
        Add(BlockStrength, gear.Block);
        Add(Defense, gear.DefensePhys);
        Add(MagicDefense, gear.DefenseMag);
        foreach (var (param, value) in gear.Params)
            Add(param, value);
        if (hq)
            foreach (var (param, value) in gear.HqBonus)
                Add(param, value);
        return stats;
    }

    /// <summary>
    /// Which equipped slots (the EquippedItems container: 0 main hand, 1 off hand, 2 head, 3 body, 4 hands, 5 waist,
    /// 6 legs, 7 feet, 8 ears, 9 neck, 10 wrists, 11 / 12 rings) a piece goes in, from its EquipSlotCategory columns
    /// (1 = goes here, -1 = also blocks this slot). A ring goes in either ring slot; nothing wearable → empty.
    /// </summary>
    public static int[] Slots(
        int mainHand, int offHand, int head, int body, int gloves, int waist, int legs, int feet, int ears, int neck,
        int wrists, int fingerL, int fingerR)
    {
        int[] single = [mainHand, offHand, head, body, gloves, waist, legs, feet, ears, neck, wrists];
        for (var slot = 0; slot < single.Length; slot++)
            if (single[slot] > 0)
                return [slot];
        return fingerL > 0 || fingerR > 0 ? [11, 12] : [];
    }
}
