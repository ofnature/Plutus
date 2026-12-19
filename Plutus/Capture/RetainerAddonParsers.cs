namespace Plutus.Capture;

/// <summary>One row of the retainer sell list. Slot is the RetainerMarket container slot, not the row's position on screen.</summary>
public sealed record SellListEntry(int Slot, uint IconId, int Quantity, uint UnitPrice, uint TotalPrice);

/// <summary>The price dialog ("put up for sale" / "adjust price") as it reads right now, before or after Confirm.</summary>
/// <param name="IconId">UI icon: +1,000,000 for HQ.</param>
/// <param name="SourceCode">Where the item comes from: player bag N → N−1, retainer page N → 9+N, 20 = already on the market
/// (Adjust Price; slot = RetainerMarket slot). Other values not mapped yet.</param>
/// <param name="SourceSlot">Slot in that container.</param>
/// <param name="MaxUnitPrice">The game's cap for this quantity (999,999,999 ÷ qty).</param>
/// <param name="NameText">The item name with the colour macros' leftover bytes — check with Contains, never equality.</param>
public sealed record SellDialog(
    uint IconId, uint UnitPrice, int Quantity, int SourceCode = -1, int SourceSlot = -1, uint MaxUnitPrice = 0, string NameText = "")
{
    public const int MarketSource = 20;

    public bool Hq => IconId >= 1_000_000;

    /// <summary>Adjust Price on an existing listing: the game locks the quantity (2026-11-21).</summary>
    public bool IsAdjust => SourceCode == MarketSource;
    public uint BaseIcon => IconId % 1_000_000;
}

/// <summary>
/// Pure parsers over addon dumps (unit tested). AtkValue layouts mapped from the 2026-10-25 capture — see CLAUDE.md.
/// Any value missing or of the wrong type → null, so a layout change after a game patch is never guessed through.
/// </summary>
public static class RetainerAddonParsers
{
    // RetainerSellList: [9] = listing count, rows start at [10], 13 values per row.
    private const int SellListCount = 9, SellListFirst = 10, SellListStride = 13;
    private const int RowIcon = 0, RowQty = 2, RowPriceA = 3, RowPriceB = 4, RowSlot = 5;

    // RetainerSell: [0] icon, [5] asking price, [8] quantity ([6] is always 1 — a Lar Ingot x3 showed [6]=1, [8]=3, [11]=3;
    // whether [8] or [11] is the quantity being listed vs the stack held is unconfirmed).
    private const int DialogIcon = 0, DialogName = 1, DialogSourceCode = 3, DialogSourceSlot = 4, DialogPrice = 5, DialogMax = 7, DialogQty = 8;

    public static List<SellListEntry>? ParseSellList(IReadOnlyList<AtkValueDump> values)
    {
        var v = ByIndex(values);
        if (!TryInt(v, SellListCount, out var count) || count is < 0 or > 20)
            return null;

        var rows = new List<SellListEntry>(count);
        for (var i = 0; i < count; i++)
        {
            var b = SellListFirst + i * SellListStride;
            if (!TryInt(v, b + RowIcon, out var icon) || !TryInt(v, b + RowQty, out var qty) || !TryInt(v, b + RowSlot, out var slot)
                || !TryGil(v, b + RowPriceA, out var a) || !TryGil(v, b + RowPriceB, out var c) || qty <= 0 || slot < 0)
                return null;

            // +3 is the unit price, +4 the total (Lar Ingot x3: "3,000" / "9,000", 2026-10-30).
            // Taking the smaller is the same thing and survives the columns ever swapping.
            rows.Add(new SellListEntry(slot, (uint)icon, qty, Math.Min(a, c), Math.Max(a, c)));
        }
        return rows;
    }

    public static SellDialog? ParseSellDialog(IReadOnlyList<AtkValueDump> values)
    {
        var v = ByIndex(values);
        if (!TryInt(v, DialogIcon, out var icon) || !TryInt(v, DialogPrice, out var price) || !TryInt(v, DialogQty, out var qty)
            || price <= 0 || qty <= 0)
            return null;
        var code = TryInt(v, DialogSourceCode, out var c) ? c : -1;
        var slot = TryInt(v, DialogSourceSlot, out var s) ? s : -1;
        var max = TryInt(v, DialogMax, out var m) && m > 0 ? (uint)m : 0;
        var name = v.TryGetValue(DialogName, out var n) ? n.Value : "";
        return new SellDialog((uint)icon, (uint)price, qty, code, slot, max, name);
    }

    private static Dictionary<int, AtkValueDump> ByIndex(IReadOnlyList<AtkValueDump> values)
    {
        var map = new Dictionary<int, AtkValueDump>(values.Count);
        foreach (var x in values)
            map[x.Index] = x;
        return map;
    }

    private static bool TryInt(Dictionary<int, AtkValueDump> v, int index, out int result)
    {
        result = 0;
        return v.TryGetValue(index, out var x) && x.Type is "Int" or "UInt" && int.TryParse(x.Value, out result);
    }

    /// <summary>Gil shown as text ("40,000"; other clients may use "." or spaces) or as a plain int.</summary>
    private static bool TryGil(Dictionary<int, AtkValueDump> v, int index, out uint result)
    {
        result = 0;
        if (!v.TryGetValue(index, out var x))
            return false;
        var digits = new string(x.Value.Where(char.IsAsciiDigit).ToArray());
        return digits.Length > 0 && uint.TryParse(digits, out result);
    }
}
