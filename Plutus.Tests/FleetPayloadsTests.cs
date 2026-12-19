using Plutus.Capture;
using Plutus.Fleet;
using Plutus.Storage;
using Xunit;

namespace Plutus.Tests;

public class FleetPayloadsTests
{
    private static readonly FleetOwner Owner = new(18014398509481984, "Main Character@Maduin", 407);
    private static readonly DateTime Now = new(2026, 12, 18, 12, 0, 0, DateTimeKind.Utc);

    private static List<FleetRow> Rows(int n) =>
        Enumerable.Range(0, n).Select(i => new FleetRow(40000u + (uint)i, i % 2 == 0, 99, 1_234_567, i, 1_797_000_000 + i)).ToList();

    private static List<FleetListingsChunk> Chunks(int rows, string id = "abc12345", long at = 1_797_000_000) =>
        FleetPayloads.Listings(Owner, 987654321, "Longretainername", at, Rows(rows), id)
            .Select(j => FleetPayloads.ReadListings(j)!).ToList();

    [Fact]
    public void Owner_world_is_the_part_after_the_at_sign() => Assert.Equal("Maduin", Owner.World);

    [Fact]
    public void Twenty_listings_fit_one_datagram()
    {
        var json = FleetPayloads.Listings(Owner, 987654321, "Longretainername", 1_797_000_000, Rows(20), "abc12345");
        Assert.Single(json);
        Assert.True(FleetPayloads.WireBytes(FleetChannel.Listings, json[0]) <= FleetPayloads.MaxWireBytes);
    }

    [Fact]
    public void Many_listings_split_into_chunks_that_each_fit()
    {
        var json = FleetPayloads.Listings(Owner, 987654321, "Longretainername", 1_797_000_000, Rows(120), "abc12345");
        Assert.True(json.Count > 1);
        Assert.All(json, j => Assert.True(FleetPayloads.WireBytes(FleetChannel.Listings, j) <= FleetPayloads.MaxWireBytes));
    }

    [Fact]
    public void Chunks_round_trip_in_any_order()
    {
        var chunks = Chunks(120);
        var asm = new FleetAssembler();
        FleetRetainerListings? done = null;
        foreach (var c in Enumerable.Reverse(chunks))
        {
            Assert.Null(done);
            done = asm.Add(c, Now);
        }
        Assert.NotNull(done);
        Assert.Equal(Rows(120), done!.Rows);
        Assert.Equal("Longretainername", done.RetainerName);
        Assert.Equal(Owner, done.Owner);
        Assert.Equal(0, asm.Open);
    }

    [Fact]
    public void Chunks_of_two_announces_do_not_mix()
    {
        var a = Chunks(120, "aaaaaaaa");
        var b = Chunks(120, "bbbbbbbb");
        var asm = new FleetAssembler();
        Assert.Null(asm.Add(a[0], Now));
        foreach (var c in b.Skip(1))
            Assert.Null(asm.Add(c, Now));
        Assert.Equal(2, asm.Open);
    }

    [Fact]
    public void Unfinished_chunk_sets_expire()
    {
        var chunks = Chunks(120);
        var asm = new FleetAssembler();
        asm.Add(chunks[0], Now);
        foreach (var c in chunks.Skip(1))
            Assert.Null(asm.Add(c, Now + FleetAssembler.GiveUpAfter + TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public void Empty_retainer_is_one_message()
    {
        var chunks = Chunks(0);
        Assert.Single(chunks);
        var done = new FleetAssembler().Add(chunks[0], Now);
        Assert.NotNull(done);
        Assert.Empty(done!.Rows);
    }

    [Fact]
    public void Ten_retainers_fit_one_datagram()
    {
        var m = new FleetRetainers(Owner, Enumerable.Range(0, 10)
            .Select(i => new FleetRetainerInfo(1000u + (ulong)i, "Longretainername", "LimsaLominsa", 1_797_000_000, 20)).ToList());
        var json = FleetPayloads.Retainers(m);
        Assert.True(FleetPayloads.WireBytes(FleetChannel.Retainers, json) <= FleetPayloads.MaxWireBytes);
        Assert.Equal(m.Retainers, FleetPayloads.ReadRetainers(json)!.Retainers);
    }

    [Fact]
    public void Hello_and_sold_round_trip()
    {
        Assert.Equal(Owner, FleetPayloads.ReadHello(FleetPayloads.Hello(Owner)));
        var sale = new FleetSale(Owner, 5057, true, 22, 2070, 1_797_000_000);
        Assert.Equal(sale, FleetPayloads.ReadSold(FleetPayloads.Sold(sale)));
    }

    [Fact]
    public void Malformed_or_other_version_reads_as_null()
    {
        Assert.Null(FleetPayloads.ReadHello("not json"));
        Assert.Null(FleetPayloads.ReadHello("{\"v\":2,\"o\":[1,\"A@B\",1]}"));
        Assert.Null(FleetPayloads.ReadListings("{\"v\":1,\"o\":[1,\"A@B\",1]}"));
        Assert.Null(FleetPayloads.ReadHello("{\"v\":1,\"o\":[0,\"A@B\",1]}"));
    }

    private static FleetRetainerListings Snapshot(long at, params FleetRow[] rows) => new(Owner, 7, "Ret", at, rows);

    [Fact]
    public void Book_rejects_an_older_snapshot_but_takes_the_same_one_again()
    {
        var book = new FleetBook();
        var row = new FleetRow(5057, false, 10, 800, 0, 1_797_000_000);
        Assert.True(book.ApplyListings(Snapshot(2000, row), Now));
        Assert.False(book.ApplyListings(Snapshot(1000), Now));
        Assert.Single(book.Characters[Owner.ContentId].Retainers[7].Listings);
        Assert.True(book.ApplyListings(Snapshot(2000), Now));
        Assert.Empty(book.Characters[Owner.ContentId].Retainers[7].Listings);
        var c = book.Characters[Owner.ContentId];
        Assert.Equal("Maduin", c.HomeWorld);
        Assert.Equal(Now, c.ReceivedUtc);
    }

    [Fact]
    public void Book_keeps_unknown_price_as_null()
    {
        var book = new FleetBook();
        book.ApplyListings(Snapshot(2000, new FleetRow(5057, false, 10, 0, 0, 0)), Now);
        Assert.Null(book.Characters[Owner.ContentId].Retainers[7].Listings[0].UnitPrice);
    }

    [Fact]
    public void Retainer_list_drops_retainers_the_owner_no_longer_has_and_sets_town()
    {
        var book = new FleetBook();
        book.ApplyListings(Snapshot(2000), Now);
        book.ApplyListings(Snapshot(2000) with { RetainerId = 8 }, Now);
        book.ApplyRetainers(new FleetRetainers(Owner, [new FleetRetainerInfo(7, "Ret", "Gridania", 2000, 0)]), Now);
        var c = book.Characters[Owner.ContentId];
        Assert.Equal([7ul], c.Retainers.Keys.ToList());
        Assert.Equal("Gridania", c.Retainers[7].Town);
    }

    [Fact]
    public void Sold_drops_the_matching_stack_only()
    {
        var book = new FleetBook();
        book.ApplyListings(Snapshot(2000, new FleetRow(5057, false, 10, 800, 0, 0), new FleetRow(5057, false, 22, 800, 1, 0),
            new FleetRow(5057, true, 22, 900, 2, 0)), Now);
        Assert.True(book.ApplySold(new FleetSale(Owner, 5057, false, 22, 1000, 0), Now));
        Assert.Equal([0, 2], book.Characters[Owner.ContentId].Retainers[7].Listings.Select(l => l.Slot).ToList());
        Assert.False(book.ApplySold(new FleetSale(Owner, 5057, false, 5, 1000, 0), Now));
    }

    [Fact]
    public void Owner_leaves_out_what_sold_since_the_snapshot()
    {
        var snap = new RetainerSnapshot
        {
            RetainerId = 7,
            CapturedUtc = Now,
            Listings =
            [
                new ListingRow { Slot = 0, ItemId = 5057, Quantity = 22, UnitPrice = 800 },
                new ListingRow { Slot = 1, ItemId = 5057, Quantity = 22, UnitPrice = 800 },
                new ListingRow { Slot = 2, ItemId = 5333, Quantity = 1 },
            ],
        };
        var sales = new List<SaleRecord>
        {
            new() { Utc = Now.AddMinutes(5), ItemId = 5057, Quantity = 22, Source = "chat" },
            new() { Utc = Now.AddMinutes(-5), ItemId = 5333, Quantity = 1, Source = "chat" },     // before the snapshot
            new() { Utc = Now.AddMinutes(5), ItemId = 5333, Quantity = 1, Source = "inferred" }, // already gone from it
        };
        var rows = FleetPayloads.RowsOf(snap, sales);
        Assert.Equal([1, 2], rows.Select(r => r.Slot).ToList());
        Assert.Equal(0u, rows[1].UnitPrice);
    }

    [Fact]
    public void Announce_is_retainers_then_each_retainers_listings()
    {
        var c = new CharacterListings { ContentId = Owner.ContentId, Owner = Owner.Name, HomeWorldId = 407 };
        c.Retainers[2] = new RetainerSnapshot { RetainerId = 2, RetainerName = "B", CapturedUtc = Now };
        c.Retainers[1] = new RetainerSnapshot { RetainerId = 1, RetainerName = "A", CapturedUtc = Now };
        var m = FleetPayloads.Announce(c, [], "id");
        Assert.Equal([FleetChannel.Retainers, FleetChannel.Listings, FleetChannel.Listings], m.Select(x => x.Channel).ToList());
        Assert.Equal("A", FleetPayloads.ReadListings(m[1].Json)!.RetainerName);
    }

    [Fact]
    public void Roster_parse_reads_daedalus_fields_and_ignores_the_rest()
    {
        var r = FleetRoster.Parse("[{\"name\":\"A B\",\"world\":\"Maduin\",\"machine\":\"abcdef1234\",\"online\":true,\"hp\":1,\"contentId\":42,\"role\":\"MT\"}]");
        Assert.Equal(new FleetRosterEntry("A B", "Maduin", "abcdef1234", true, 42), Assert.Single(r));
        Assert.Empty(FleetRoster.Parse("oops"));
        Assert.Empty(FleetRoster.Parse("[]"));
    }

    [Theory]
    [InlineData("22 beech logs", 22)]
    [InlineData("1,200 bricks", 1200)]
    [InlineData("Sapphire", 1)]
    [InlineData("2nd Edition Tome", 1)]
    public void Sale_line_quantity(string item, int qty) => Assert.Equal(qty, SaleTracker.QuantityOf(item));
}
