namespace Plutus.Market;

/// <summary>Pure (unit tested): name search for the market window.</summary>
public static class ItemSearch
{
    /// <summary>Items whose name contains the text, ignoring case: names starting with it first, shorter names
    /// before longer (so an exact name leads), then A–Z.</summary>
    public static List<T> Rank<T>(IEnumerable<T> items, Func<T, string> name, string text, int max) =>
        items.Where(i => name(i).Contains(text, StringComparison.OrdinalIgnoreCase))
            .OrderBy(i => name(i).StartsWith(text, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(i => name(i).Length)
            .ThenBy(i => name(i), StringComparer.OrdinalIgnoreCase)
            .Take(max)
            .ToList();
}

/// <summary>What the item search knows about one item (read once from the Item sheet; Patch = the patch that
/// added it, from <see cref="ItemPatches"/>, "" when unknown).</summary>
public sealed record ItemFacts(
    uint Id, string Name, uint Icon, uint Category, int ItemLevel, int EquipLevel, int Rarity, uint JobCategory,
    bool Gear, bool CanBeHq, bool Tradable, bool Marketable, bool Desynthable, bool Dyeable, bool Unique,
    string Patch = "");

/// <summary>
/// Pure (unit tested): the item search's filter. Every part left at its default lets everything through; the
/// "only" switches narrow to items that have the property (off = don't care, never "items without it").
/// </summary>
public sealed record ItemFilter
{
    public string Text { get; init; } = "";

    /// <summary>ItemUICategory row; 0 = any.</summary>
    public uint Category { get; init; }

    /// <summary>Item.Rarity (1 common, 2 green, 3 blue, 4 purple, 7 pink); 0 = any.</summary>
    public int Rarity { get; init; }

    /// <summary>The patch that added the item ("5.45"); "" = any. Items with no known patch never pass one.</summary>
    public string Patch { get; init; } = "";

    public int MinItemLevel { get; init; }
    public int MaxItemLevel { get; init; } = int.MaxValue;
    public int MinEquipLevel { get; init; }
    public int MaxEquipLevel { get; init; } = int.MaxValue;

    /// <summary>ClassJobCategory rows a chosen class can equip; null = any class. Non-gear never passes a class.</summary>
    public IReadOnlySet<uint>? JobCategories { get; init; }

    /// <summary>Only these items (the character's favorites); null = any.</summary>
    public IReadOnlySet<uint>? OnlyIds { get; init; }

    public bool OnlyHq { get; init; }
    public bool OnlyTradable { get; init; }
    public bool OnlyMarketable { get; init; }
    public bool OnlyDesynthable { get; init; }
    public bool OnlyDyeable { get; init; }
    public bool OnlyUnique { get; init; }

    /// <summary>Has a recipe / is sold for gil by an NPC (from the item book); null = don't care.</summary>
    public Func<uint, bool>? Craftable { get; init; }
    public Func<uint, bool>? SoldByNpc { get; init; }

    public bool Matches(ItemFacts i) =>
        (Text.Length == 0 || i.Name.Contains(Text, StringComparison.OrdinalIgnoreCase))
        && (Category == 0 || i.Category == Category)
        && (Rarity == 0 || i.Rarity == Rarity)
        && (Patch.Length == 0 || i.Patch == Patch)
        && i.ItemLevel >= MinItemLevel && i.ItemLevel <= MaxItemLevel
        && i.EquipLevel >= MinEquipLevel && i.EquipLevel <= MaxEquipLevel
        && (JobCategories == null || (i.Gear && JobCategories.Contains(i.JobCategory)))
        && (OnlyIds == null || OnlyIds.Contains(i.Id))
        && (!OnlyHq || i.CanBeHq)
        && (!OnlyTradable || i.Tradable)
        && (!OnlyMarketable || i.Marketable)
        && (!OnlyDesynthable || i.Desynthable)
        && (!OnlyDyeable || i.Dyeable)
        && (!OnlyUnique || i.Unique)
        && (Craftable == null || Craftable(i.Id))
        && (SoldByNpc == null || SoldByNpc(i.Id));
}
