using Plutus.Market;
using Xunit;

namespace Plutus.Tests;

/// <summary>Headers and row shapes as in the bundled LuminaSupplemental files (2026-12-14).</summary>
public class DropTablesTests
{
    private static DropTables Parse(Dictionary<string, string> files) => DropTables.Parse(f => files.GetValueOrDefault(f, ""));

    [Fact]
    public void Item_maps_to_its_sectors_once_each()
    {
        // Item 12534 in sectors 22 and 50, plus junk lines.
        var t = Parse(new()
        {
            ["SubmarineDrop"] = "ItemId,SubmarineExplorationId,LootTier,NormalMin,NormalMax,PoorMin,PoorMax,OptimalMin,OptimalMax\r\n" +
                                "10,1,1,30,35,25,30,35,40\r\n12534,22,1,30,35,20,25,40,45\r\n12534,50,2,30,35,20,25,40,45\r\n12534,22,3,1,1,1,1,1,1\r\n\r\nx,y\r\n7\r\n",
        });

        Assert.Equal([10u, 12534u], t.Submarine.Keys.Order().ToArray());
        Assert.Equal([22u, 50u], t.Submarine[12534]);
        Assert.Empty(t.Monsters);
    }

    [Fact]
    public void Airship_point_zero_is_a_real_row()
    {
        var t = Parse(new() { ["AirshipDrop"] = "ItemId,AirshipExplorationPointId\n12224,0\n5717,24\n" });
        Assert.Equal([0u], t.Airship[12224]);
    }

    [Fact]
    public void Duties_merge_the_four_files_and_resolve_chests()
    {
        var t = Parse(new()
        {
            ["DungeonDrop"] = "RowId,ItemId,ContentFinderConditionId\n1,100,285\n",
            ["DungeonBossDrop"] = "RowId,ContentFinderConditionId,FightNo,ItemId,Quantity\n1,4,2,100,1\n",
            ["DungeonBossChest"] = "RowId,ItemId,ContentFinderConditionId,Quantity,FightNo,CofferNo\n1,100,4,1,0,0\n2,200,6,1,0,0\n",
            ["DungeonChest"] = "RowId,ChestNo,ContentFinderConditionId,MapId,TerritoryTypeId,TreasureId,DungeonBossId,Position\n1,1,9,31,1036,93,3,-324.5;5.5;348.9\n",
            ["DungeonChestItem"] = "RowId,ItemId,ChestId,Min,Max,Probability\n1,100,1,1,1,12.4\n2,300,77,1,1,5\n",
        });

        Assert.Equal([285u, 4u, 9u], t.Duties[100]);
        Assert.Equal([6u], t.Duties[200]);
        Assert.False(t.Duties.ContainsKey(300)); // chest 77 is not in DungeonChest
    }

    [Fact]
    public void Supplement_rows_read_both_ways_with_blank_numbers()
    {
        var t = Parse(new() { ["ItemSupplement"] = "ItemId,SourceItemId,ItemSupplementSource,Min,Max,Probability\n2,1602,1,1,1,100\n500,24141,14,1,1,22.73\n501,24141,14,,,\n500,24141,3,,,\n" });

        Assert.Equal(new ItemYield(1602, 1, 1, 1, 100f), Assert.Single(t.FromItems[2]));
        Assert.Equal([new ItemYield(500, 14, 1, 1, 22.73f), new ItemYield(501, 14, 0, 0, null)], t.Gives[24141]);
        Assert.Equal("Eureka Hydatos", DropTables.YieldKind(14)); // the chance-less duplicate of 500 is dropped
    }

    [Fact]
    public void Field_coffers_keep_place_chest_and_chance()
    {
        var t = Parse(new() { ["FieldOpCoffer"] = "ItemId,Type,ChestType,Min,Max,Probability\n5668,Hydatos,Bronze,1,1,14.83\n" });
        Assert.Equal(new CofferDrop("Hydatos", "Bronze", 14.83f), Assert.Single(t.FieldCoffers[5668]));
    }
}
