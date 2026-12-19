using System.Text.Json;
using Plutus.Market;
using Xunit;

namespace Plutus.Tests;

/// <summary>Shapes from a real reply, 2026-11-21 (trimmed).</summary>
public class UniversalisParseTests
{
    private static readonly DateTime T = new(2026, 11, 21, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Multi_item_reply_is_keyed_by_id()
    {
        using var doc = JsonDocument.Parse("""
            {"itemIDs":[5111,5106],"items":{
              "5111":{"itemID":5111,"lastUploadTime":1795216315773,
                "listings":[{"lastReviewTime":1795216314,"pricePerUnit":130,"quantity":1,"hq":false,"retainerName":"Mah'ni"}],
                "recentHistory":[{"hq":false,"pricePerUnit":65,"quantity":9,"timestamp":1795207226}]},
              "5106":{"itemID":5106,"listings":[],"recentHistory":[]}},
             "unresolvedItems":[]}
            """);

        var items = UniversalisClient.ParseMany(doc.RootElement, "Cerberus", T);

        Assert.Equal([5106u, 5111u], items.Keys.Order().ToArray());
        var it = items[5111];
        Assert.Equal(new MarketListing(130, 1, false, "Mah'ni", 1795216314), Assert.Single(it.Listings));
        Assert.Equal(new MarketSale(65, 9, false, 1795207226), Assert.Single(it.Sales));
        Assert.Equal(1795216315773, it.LastUploadUnixMs);
    }

    [Fact]
    public void Single_item_reply_is_the_bare_item()
    {
        using var doc = JsonDocument.Parse("""{"itemID":5111,"listings":[{"pricePerUnit":130,"quantity":2,"hq":true,"retainerName":"X"}]}""");
        var items = UniversalisClient.ParseMany(doc.RootElement, "Cerberus", T);
        Assert.True(Assert.Single(items.Values).Listings[0].Hq);
    }

    /// <summary>Data-centre read, trimmed from a real reply (2026-12-14): every row names its world.</summary>
    [Fact]
    public void Data_centre_reply_carries_the_world_of_each_row()
    {
        using var doc = JsonDocument.Parse("""
            {"itemID":5111,"lastUploadTime":1797281235485,
             "listings":[{"lastReviewTime":1797244728,"pricePerUnit":55,"quantity":99,"worldName":"Faerie","worldID":54,"hq":false,"retainerName":"Xyleeha","total":5445}],
             "recentHistory":[{"hq":false,"pricePerUnit":60,"quantity":1,"timestamp":1797274465,"worldName":"Midgardsormr","worldID":65,"buyerName":"Some Buyer","total":60}],
             "dcName":"Aether"}
            """);

        var item = UniversalisClient.ParseItem(doc.RootElement, 5111, "Aether", T);

        Assert.Equal(new MarketListing(55, 99, false, "Xyleeha", 1797244728, "Faerie"), Assert.Single(item.Listings));
        Assert.Equal(new MarketSale(60, 1, false, 1797274465, "Midgardsormr", "Some Buyer"), Assert.Single(item.Sales));
    }
}
