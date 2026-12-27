using System.Text.Json;
using Plutus.Market;
using Xunit;

namespace Plutus.Tests;

public class PriceReplyTests
{
    [Fact]
    public void Qualities_are_apart_cheapest_first_and_capped()
    {
        var item = new UniversalisItem
        {
            ItemId = 7,
            Listings = [new(900, 1, true, "a", 0), .. Enumerable.Range(1, 8).Select(i => new MarketListing((uint)(100 - i), 1, false, "b", 0))],
        };

        using var doc = JsonDocument.Parse(PriceReply.Build(new Dictionary<uint, UniversalisItem> { [7] = item }, "Maduin", "OK · 1 items", true));

        var prices = doc.RootElement.GetProperty("items").GetProperty("7");
        Assert.Equal([92, 93, 94, 95, 96], prices.GetProperty("nq").EnumerateArray().Select(p => p.GetInt32()));
        Assert.Equal([900], prices.GetProperty("hq").EnumerateArray().Select(p => p.GetInt32()));
        Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
    }

    /// <summary>Nobody selling is an empty list; an item that was not read is missing. A caller must tell them apart.</summary>
    [Fact]
    public void Nobody_selling_is_an_empty_list_not_a_missing_item()
    {
        using var doc = JsonDocument.Parse(PriceReply.Build(new Dictionary<uint, UniversalisItem> { [7] = new() { ItemId = 7 } }, "Maduin", "HTTP 500", false));

        Assert.Equal(0, doc.RootElement.GetProperty("items").GetProperty("7").GetProperty("nq").GetArrayLength());
        Assert.False(doc.RootElement.GetProperty("items").TryGetProperty("8", out _));
        Assert.False(doc.RootElement.GetProperty("ok").GetBoolean());
    }
}
