using Plutus.Capture;
using Xunit;

namespace Plutus.Tests;

/// <summary>Values copied from the 2026-10-25 in-game capture (one retainer, Limsa, 5 listings).</summary>
public class RetainerAddonParsersTests
{
    private static AtkValueDump I(int i, int v) => new(i, "Int", v.ToString());
    private static AtkValueDump S(int i, string v, string type = "ManagedString") => new(i, type, v);

    private static List<AtkValueDump> Row(int b, int icon, string name, int qty, string price, string total, int slot, int flag) =>
    [
        I(b, icon), S(b + 1, $"H�%I�&{name}IH"), I(b + 2, qty), S(b + 3, price), S(b + 4, total),
        I(b + 5, slot), I(b + 6, flag), new(b + 7, "UInt", "2"), new(b + 8, "UInt", "2"),
        new(b + 11, "UInt", "0"), new(b + 12, "Bool", "True"),
    ];

    // RetainerSellList PostRefresh 03:40:48, right after Potters Stone was put up for 500.
    private static List<AtkValueDump> SellList() =>
    [
        S(0, "5/20", "String"), new(1, "Bool", "False"), I(5, 60881), S(6, "Limsa Lominsa", "String"), I(8, 0), I(9, 5),
        .. Row(10, 21251, "Potters Stone", 1, "500", "500", 1, 64),
        .. Row(23, 26110, "Dravanian Mote", 1, "5,000", "5,000", 0, 64),
        .. Row(36, 59472, "Moogle Miniature", 1, "40,000", "40,000", 2, 64),
        .. Row(49, 26074, "The Faces We Wear - Simple Oval Spectacles", 1, "7,000", "7,000", 7, 16),
        .. Row(62, 26074, "The Faces We Wear - Simple Oval Spectacles", 1, "7,000", "7,000", 9, 16),
    ];

    [Fact]
    public void Sell_list_rows_map_to_container_slots_with_prices()
    {
        var rows = RetainerAddonParsers.ParseSellList(SellList());

        Assert.NotNull(rows);
        Assert.Equal(
            [(1, 21251u, 500u), (0, 26110u, 5000u), (2, 59472u, 40000u), (7, 26074u, 7000u), (9, 26074u, 7000u)],
            rows.Select(r => (r.Slot, r.IconId, r.UnitPrice)).ToList());
        Assert.All(rows, r => Assert.Equal(1, r.Quantity));
    }

    [Fact]
    public void Unit_price_is_the_smaller_column_for_stacks()
    {
        var values = SellList();
        values.RemoveAll(v => v.Index is 13 or 14 or 12);
        values.AddRange([I(12, 3), S(13, "1,500"), S(14, "500")]);

        var row = RetainerAddonParsers.ParseSellList(values)![0];

        Assert.Equal(500u, row.UnitPrice);
        Assert.Equal(1500u, row.TotalPrice);
    }

    [Fact]
    public void Empty_sell_list_parses_as_no_rows()
    {
        var rows = RetainerAddonParsers.ParseSellList([S(0, "0/20", "String"), I(9, 0)]);
        Assert.NotNull(rows);
        Assert.Empty(rows);
    }

    [Fact]
    public void Changed_layout_returns_null_instead_of_guessing()
    {
        var values = SellList();
        values.RemoveAll(v => v.Index == 15); // first row's slot missing
        Assert.Null(RetainerAddonParsers.ParseSellList(values));

        Assert.Null(RetainerAddonParsers.ParseSellList([S(9, "five", "String")]));
    }

    [Theory]
    [InlineData("40.000")]
    [InlineData("40 000")]
    [InlineData("40,000")]
    public void Gil_text_ignores_thousands_separators(string text)
    {
        var values = SellList();
        values.RemoveAll(v => v.Index is 13 or 14);
        values.AddRange([S(13, text), S(14, text)]);
        Assert.Equal(40000u, RetainerAddonParsers.ParseSellList(values)![0].UnitPrice);
    }

    [Fact]
    public void Price_dialog_reads_asking_price_and_quantity()
    {
        // RetainerSell PostRefresh 03:40:46, after typing 500.
        List<AtkValueDump> values =
        [
            I(0, 21251), S(1, "H�%I�&Potters StoneIH", "String"), I(2, 64), I(3, 2), I(4, 3), I(5, 500), I(6, 1),
            I(7, 999999999), I(8, 1), S(13, "When the item is sold, you will be charged a 5% tax (25).", "String"), S(14, "500", "String"),
        ];

        var d = RetainerAddonParsers.ParseSellDialog(values)!;
        Assert.Equal((21251u, 500u, 1, false), (d.IconId, d.UnitPrice, d.Quantity, d.Hq));
        Assert.Equal((2, 3), (d.SourceCode, d.SourceSlot)); // Inventory3 slot 3
        Assert.Equal(999_999_999u, d.MaxUnitPrice);
        Assert.Contains("Potters Stone", d.NameText);
    }

    [Fact]
    public void Price_dialog_quantity_is_index_8_for_stacks()
    {
        // RetainerSell PostRefresh 2026-10-30 14:58:26, Lar Ingot x3 at 3,000 each.
        List<AtkValueDump> values =
        [
            I(0, 20826), S(1, "H�%I�&Lar IngotIH", "String"), I(2, 64), I(3, 15), I(4, 24), I(5, 3000), I(6, 1),
            I(7, 333333333), I(8, 3), I(10, 1), I(11, 3), I(12, 0), S(14, "9,000", "String"),
        ];

        var d = RetainerAddonParsers.ParseSellDialog(values)!;
        Assert.Equal((20826u, 3000u, 3), (d.IconId, d.UnitPrice, d.Quantity));
        Assert.Equal((15, 24), (d.SourceCode, d.SourceSlot)); // RetainerPage6 slot 24
        Assert.Equal(333_333_333u, d.MaxUnitPrice);
    }

    [Fact]
    public void Price_dialog_hq_comes_from_the_icon()
    {
        // HQ Rakshasa Necklace of Slaying from Inventory2 slot 8, 2026-10-30.
        var d = RetainerAddonParsers.ParseSellDialog([I(0, 1054993), I(3, 1), I(4, 8), I(5, 285), I(6, 1), I(7, 999999999), I(8, 1)])!;
        Assert.True(d.Hq);
        Assert.Equal(54993u, d.BaseIcon);
        Assert.Equal((1, 8), (d.SourceCode, d.SourceSlot));
    }

    [Fact]
    public void Adjust_price_dialog_comes_from_the_market()
    {
        // Adjust Price on Sandteak Log x60 listed in RetainerMarket slot 5, 2026-11-21.
        var d = RetainerAddonParsers.ParseSellDialog([I(0, 22403), I(3, 20), I(4, 5), I(5, 158), I(6, 1), I(7, 16666666), I(8, 60)])!;
        Assert.True(d.IsAdjust);
        Assert.Equal((20, 5, 60), (d.SourceCode, d.SourceSlot, d.Quantity));

        var putUp = RetainerAddonParsers.ParseSellDialog([I(0, 21251), I(3, 2), I(4, 3), I(5, 500), I(8, 1)])!;
        Assert.False(putUp.IsAdjust);
    }

    [Fact]
    public void Price_dialog_missing_price_returns_null() =>
        Assert.Null(RetainerAddonParsers.ParseSellDialog([I(0, 21251), I(6, 1)]));
}
