using Plutus.Market;
using Xunit;

namespace Plutus.Tests;

public class ItemPatchesTests
{
    private const string Csv = "StartItemId,EndItemId,PatchNo\r\n0,6140,2.0\r\n6141,6180,2.1\r\n6183,6200,2.1\r\n\r\nnot,a,row\r\n32650,32700,5.45\r\n9000,9010,2.25\r\n";

    [Fact]
    public void Finds_the_patch_of_an_id_inside_a_range()
    {
        var patches = ItemPatches.Parse(Csv);
        Assert.Equal("2.0", patches.PatchOf(0));
        Assert.Equal("2.0", patches.PatchOf(6140));
        Assert.Equal("2.1", patches.PatchOf(6141));
        Assert.Equal("2.1", patches.PatchOf(6200));
        Assert.Equal("5.45", patches.PatchOf(32671));
        Assert.Equal("2.25", patches.PatchOf(9005));
    }

    [Fact]
    public void An_id_in_a_gap_or_past_the_end_has_no_patch()
    {
        var patches = ItemPatches.Parse(Csv);
        Assert.Equal("", patches.PatchOf(6181));
        Assert.Equal("", patches.PatchOf(8999));
        Assert.Equal("", patches.PatchOf(99999));
        Assert.Equal("", ItemPatches.Parse("").PatchOf(1));
    }

    [Fact]
    public void Patches_are_listed_once_oldest_first_by_number()
    {
        Assert.Equal(["2.0", "2.1", "2.25", "5.45"], ItemPatches.Parse(Csv).Patches);
    }
}
