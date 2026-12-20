using Plutus.Market;
using Plutus.Storage;
using Xunit;

namespace Plutus.Tests;

public class ItemLocationsTests
{
    private const uint Marble = 5118;
    private static readonly DateTime Now = new(2026, 10, 25, 12, 0, 0, DateTimeKind.Utc);

    private static CharacterInventory MainCharacter() => new()
    {
        ContentId = 1,
        Owner = "Main Character@Maduin",
        Bags = new HeldItems { Name = "Bags", SeenUtc = Now, Items = { [Marble] = new ItemCount(22, 0) } },
        Retainers =
        {
            [10] = new HeldItems { Name = "Retainer A", SeenUtc = Now.AddDays(-3), Items = { [Marble] = new ItemCount(5, 2) } },
            [11] = new HeldItems { Name = "T'sala", SeenUtc = Now, Items = { [99] = new ItemCount(1, 0) } },
        },
    };

    private static CharacterListings MainListings() => new()
    {
        ContentId = 1,
        Owner = "Main Character@Maduin",
        Retainers =
        {
            [10] = new RetainerSnapshot
            {
                RetainerName = "Retainer A", CapturedUtc = Now,
                Listings =
                {
                    new ListingRow { Slot = 3, ItemId = Marble, Quantity = 10, UnitPrice = 40, PriceSource = "sell list" },
                    new ListingRow { Slot = 4, ItemId = Marble, Hq = true, Quantity = 1 },
                    new ListingRow { Slot = 5, ItemId = 99, Quantity = 1, UnitPrice = 7 },
                },
            },
        },
    };

    [Fact]
    public void Lists_bags_then_retainer_bags_then_listings_with_prices()
    {
        var lines = ItemLocations.Format(ItemLocations.Find(Marble, [MainCharacter()], [MainListings()]), Now);

        Assert.Equal(
        [
            "Plutus · owned 37 + 3 HQ",
            "Main Character · Bags · 22",
            "Main Character · Retainer A · 5 + 2 HQ · 3d ago",
            "Main Character · Retainer A · market · 10 @ 40",
            "Main Character · Retainer A · market · 1 HQ @ ?",
        ], lines);
    }

    [Fact]
    public void Covers_other_characters_including_ones_with_only_listings()
    {
        var alt = new CharacterInventory
        {
            ContentId = 2, Owner = "Alt Two@Maduin",
            Bags = new HeldItems { Name = "Bags", SeenUtc = Now.AddHours(-5), Items = { [Marble] = new ItemCount(0, 4) } },
        };
        var third = new CharacterListings
        {
            ContentId = 3, Owner = "Third One@Maduin",
            Retainers = { [30] = new RetainerSnapshot { RetainerName = "Zed", CapturedUtc = Now, Listings = { new ListingRow { ItemId = Marble, Quantity = 2, UnitPrice = 55 } } } },
        };

        var lines = ItemLocations.Format(ItemLocations.Find(Marble, [MainCharacter(), alt], [MainListings(), third]), Now);

        Assert.Contains("Alt Two · Bags · 4 HQ · 5h ago", lines);
        Assert.Equal("Third One · Zed · market · 2 @ 55", lines[^1]);
        Assert.Equal("Plutus · owned 39 + 7 HQ", lines[0]);
    }

    [Fact]
    public void Armoury_saddlebag_and_shared_fc_chest_shown_once()
    {
        var main = MainCharacter();
        main.Armoury.Items[Marble] = new ItemCount(0, 1);
        main.Armoury.SeenUtc = Now;
        main.Saddlebag.Items[Marble] = new ItemCount(3, 0);
        main.Saddlebag.SeenUtc = Now.AddDays(-2);
        main.FcId = 77;
        main.FcChest[0] = new HeldItems { Name = "FC chest", SeenUtc = Now.AddDays(-1), Items = { [Marble] = new ItemCount(100, 0) } };

        // Same FC, opened the chest more recently: its copy wins, and the chest is not counted twice.
        var alt = new CharacterInventory
        {
            ContentId = 2, Owner = "Alt Two@Maduin", FcId = 77,
            FcChest =
            {
                [0] = new HeldItems { Name = "FC chest", SeenUtc = Now, Items = { [Marble] = new ItemCount(90, 0) } },
                [1] = new HeldItems { Name = "FC chest", SeenUtc = Now, Items = { [Marble] = new ItemCount(0, 5) } },
            },
        };

        var lines = ItemLocations.Format(ItemLocations.Find(Marble, [main, alt], []), Now);

        Assert.Equal(
        [
            "Plutus · owned 120 + 8 HQ",
            "Main Character · Bags · 22",
            "Main Character · Armoury · 1 HQ",
            "Main Character · Saddlebag · 3 · 2d ago",
            "Main Character · Retainer A · 5 + 2 HQ · 3d ago",
            "Alt Two · FC chest · 90 + 5 HQ",
        ], lines);
    }

    [Fact]
    public void Old_inventory_file_without_new_places_still_loads()
    {
        const string json = """{"ContentId":1,"Owner":"Main Character@Maduin","Bags":{"Name":"Bags","SeenUtc":"2026-10-25T12:00:00Z","Items":{"5118":{"Nq":22,"Hq":0}}},"Retainers":{}}""";
        var inv = System.Text.Json.JsonSerializer.Deserialize<CharacterInventory>(json)!;
        Assert.Equal("Armoury", inv.Armoury.Name);
        Assert.Single(ItemLocations.Find(Marble, [inv], []));
    }

    [Fact]
    public void Nothing_owned_means_no_lines() =>
        Assert.Empty(ItemLocations.Format(ItemLocations.Find(12345, [MainCharacter()], [MainListings()]), Now));

    [Fact]
    public void Inventory_file_round_trips_through_json()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(MainCharacter());
        var back = System.Text.Json.JsonSerializer.Deserialize<CharacterInventory>(json)!;
        Assert.Equal(new ItemCount(5, 2), back.Retainers[10].Items[Marble]);
    }
}
