using System.Text;
using System.Text.Json;
using Plutus.Storage;

namespace Plutus.Fleet;

/// <summary>Plutus's channels on the Daedalus relay (PLAN.md §2). Opaque to Daedalus.</summary>
public static class FleetChannel
{
    /// <summary>"I just came online": everyone re-announces their own character.</summary>
    public const string Hello = "plutus.hello";

    /// <summary>One character's retainers (id, name, town, captured-at, listing count). Retainers not in it are dropped.</summary>
    public const string Retainers = "plutus.retainers";

    /// <summary>One retainer's listings, chunked to fit one datagram.</summary>
    public const string Listings = "plutus.listings";

    /// <summary>A sale chat line on the owner's client.</summary>
    public const string Sold = "plutus.sold";
}

/// <param name="Name">"Name@World" — the home world name is the part after '@'.</param>
public sealed record FleetOwner(ulong ContentId, string Name, ushort WorldId)
{
    public string World => Name.Contains('@') ? Name[(Name.LastIndexOf('@') + 1)..] : "";
}

public sealed record FleetRetainerInfo(ulong RetainerId, string Name, string Town, long CapturedUnix, int Count);

public sealed record FleetRetainers(FleetOwner Owner, IReadOnlyList<FleetRetainerInfo> Retainers);

/// <param name="UnitPrice">0 = not captured.</param>
public sealed record FleetRow(uint ItemId, bool Hq, int Quantity, uint UnitPrice, int Slot, long FirstSeenUnix);

/// <param name="Id">One announce: all its chunks carry the same id.</param>
public sealed record FleetListingsChunk(
    string Id, FleetOwner Owner, ulong RetainerId, string RetainerName, long CapturedUnix, int Index, int Total, IReadOnlyList<FleetRow> Rows);

/// <summary>A retainer's listings once every chunk of one announce has arrived.</summary>
public sealed record FleetRetainerListings(FleetOwner Owner, ulong RetainerId, string RetainerName, long CapturedUnix, IReadOnlyList<FleetRow> Rows);

public sealed record FleetSale(FleetOwner Owner, uint ItemId, bool Hq, int Quantity, long Gil, long Unix);

/// <summary>
/// Pure (unit tested): the wire format of PLAN.md §5, compact on purpose. Daedalus wraps our JSON as an escaped string
/// inside its own JSON envelope, twice, and System.Text.Json writes a quote as " — so every quote of ours costs 7
/// bytes on the wire. Hence positional arrays and few keys. Every message stays inside one UDP datagram that fits an
/// Ethernet frame (<see cref="MaxWireBytes"/>); a retainer with many listings is split into chunks.
/// </summary>
public static class FleetPayloads
{
    public const int Version = 1;

    /// <summary>1,472 bytes fit one 1,500-byte Ethernet frame after the IP and UDP headers; leave room to spare.</summary>
    public const int MaxWireBytes = 1400;

    private static readonly DateTime Epoch = DateTime.UnixEpoch;

    public static long ToUnix(DateTime utc) => utc <= Epoch ? 0 : (long)(utc - Epoch).TotalSeconds;

    public static DateTime FromUnix(long unix) => unix <= 0 ? default : Epoch.AddSeconds(unix);

    /// <summary>
    /// The size of the datagram Daedalus sends for this message: <c>LanPluginRelayPayload {ch, data}</c> serialized into
    /// <c>LanMessage.p</c>, with a long sender / machine id. Mirrors Daedalus's LanCoordinator.Send.
    /// </summary>
    public static int WireBytes(string channel, string json)
    {
        var relay = JsonSerializer.Serialize(new Dictionary<string, string> { ["ch"] = channel, ["data"] = json });
        var envelope = JsonSerializer.Serialize(new
        {
            s = new string('x', 48),
            m = new string('x', 36),
            t = 99,
            p = relay,
            ts = DateTime.MaxValue.Ticks,
            v = 1,
        });
        return Encoding.UTF8.GetByteCount(envelope);
    }

    // ── Writing ──────────────────────────────────────────────────────

    public static string Hello(FleetOwner owner) => Write(w => WriteOwner(w, owner));

    public static string Retainers(FleetRetainers m) => Write(w =>
    {
        WriteOwner(w, m.Owner);
        w.WriteStartArray("r");
        foreach (var r in m.Retainers)
        {
            w.WriteStartArray();
            w.WriteNumberValue(r.RetainerId);
            w.WriteStringValue(r.Name);
            w.WriteStringValue(r.Town);
            w.WriteNumberValue(r.CapturedUnix);
            w.WriteNumberValue(r.Count);
            w.WriteEndArray();
        }
        w.WriteEndArray();
    });

    public static string Sold(FleetSale s) => Write(w =>
    {
        WriteOwner(w, s.Owner);
        w.WriteStartArray("s");
        w.WriteNumberValue(s.ItemId);
        w.WriteNumberValue(s.Hq ? 1 : 0);
        w.WriteNumberValue(s.Quantity);
        w.WriteNumberValue(s.Gil);
        w.WriteNumberValue(s.Unix);
        w.WriteEndArray();
    });

    /// <summary>One retainer's listings as one or more messages, each within <see cref="MaxWireBytes"/> on the wire.</summary>
    public static List<string> Listings(FleetOwner owner, ulong retainerId, string retainerName, long capturedUnix, IReadOnlyList<FleetRow> rows, string id)
    {
        // Measure with a two-digit chunk count (the most it can print), then write the real one: never larger.
        var groups = new List<List<FleetRow>>();
        var current = new List<FleetRow>();
        foreach (var row in rows)
        {
            current.Add(row);
            if (current.Count > 1 && WireBytes(FleetChannel.Listings, ListingsChunk(owner, retainerId, retainerName, capturedUnix, 99, 99, current, id)) > MaxWireBytes)
            {
                current.RemoveAt(current.Count - 1);
                groups.Add(current);
                current = [row];
            }
        }
        if (current.Count > 0 || groups.Count == 0)
            groups.Add(current);

        return groups.Select((g, i) => ListingsChunk(owner, retainerId, retainerName, capturedUnix, i, groups.Count, g, id)).ToList();
    }

    private static string ListingsChunk(FleetOwner owner, ulong retainerId, string retainerName, long capturedUnix, int index, int total, IReadOnlyList<FleetRow> rows, string id) =>
        Write(w =>
        {
            w.WriteString("id", id);
            WriteOwner(w, owner);
            w.WriteStartArray("r");
            w.WriteNumberValue(retainerId);
            w.WriteStringValue(retainerName);
            w.WriteNumberValue(capturedUnix);
            w.WriteEndArray();
            w.WriteStartArray("c");
            w.WriteNumberValue(index);
            w.WriteNumberValue(total);
            w.WriteEndArray();
            w.WriteStartArray("l");
            foreach (var r in rows)
            {
                w.WriteStartArray();
                w.WriteNumberValue(r.ItemId);
                w.WriteNumberValue(r.Hq ? 1 : 0);
                w.WriteNumberValue(r.Quantity);
                w.WriteNumberValue(r.UnitPrice);
                w.WriteNumberValue(r.Slot);
                w.WriteNumberValue(r.FirstSeenUnix);
                w.WriteEndArray();
            }
            w.WriteEndArray();
        });

    private static string Write(Action<Utf8JsonWriter> body)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteNumber("v", Version);
            body(w);
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static void WriteOwner(Utf8JsonWriter w, FleetOwner o)
    {
        w.WriteStartArray("o");
        w.WriteNumberValue(o.ContentId);
        w.WriteStringValue(o.Name);
        w.WriteNumberValue(o.WorldId);
        w.WriteEndArray();
    }

    // ── Reading (null on anything malformed or another version — never throws) ──

    public static FleetOwner? ReadHello(string json) => Read(json, ReadOwner);

    public static FleetRetainers? ReadRetainers(string json) => Read(json, root =>
    {
        var owner = ReadOwner(root);
        if (owner == null || !root.TryGetProperty("r", out var r))
            return null;
        var list = r.EnumerateArray()
            .Select(a => new FleetRetainerInfo(a[0].GetUInt64(), a[1].GetString() ?? "", a[2].GetString() ?? "", a[3].GetInt64(), a[4].GetInt32()))
            .ToList();
        return new FleetRetainers(owner, list);
    });

    public static FleetListingsChunk? ReadListings(string json) => Read(json, root =>
    {
        var owner = ReadOwner(root);
        if (owner == null)
            return null;
        var r = root.GetProperty("r");
        var c = root.GetProperty("c");
        var rows = root.GetProperty("l").EnumerateArray()
            .Select(a => new FleetRow(a[0].GetUInt32(), a[1].GetInt32() != 0, a[2].GetInt32(), a[3].GetUInt32(), a[4].GetInt32(), a[5].GetInt64()))
            .ToList();
        return new FleetListingsChunk(root.GetProperty("id").GetString() ?? "", owner, r[0].GetUInt64(), r[1].GetString() ?? "", r[2].GetInt64(),
            c[0].GetInt32(), c[1].GetInt32(), rows);
    });

    public static FleetSale? ReadSold(string json) => Read(json, root =>
    {
        var owner = ReadOwner(root);
        if (owner == null)
            return null;
        var s = root.GetProperty("s");
        return new FleetSale(owner, s[0].GetUInt32(), s[1].GetInt32() != 0, s[2].GetInt32(), s[3].GetInt64(), s[4].GetInt64());
    });

    private static T? Read<T>(string json, Func<JsonElement, T?> body) where T : class
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("v", out var v) || v.GetInt32() != Version)
                return null;
            return body(root);
        }
        catch
        {
            return null;
        }
    }

    private static FleetOwner? ReadOwner(JsonElement root)
    {
        if (!root.TryGetProperty("o", out var o) || o.GetArrayLength() < 3)
            return null;
        var owner = new FleetOwner(o[0].GetUInt64(), o[1].GetString() ?? "", o[2].GetUInt16());
        return owner.ContentId == 0 ? null : owner;
    }

    // ── The owner's side ─────────────────────────────────────────────

    public static FleetOwner OwnerOf(CharacterListings c) => new(c.ContentId, c.Owner, c.HomeWorldId);

    public static FleetRetainers RetainersOf(CharacterListings c) => new(OwnerOf(c), c.Retainers.Values
        .OrderBy(r => r.RetainerId)
        .Select(r => new FleetRetainerInfo(r.RetainerId, r.RetainerName, r.Town, ToUnix(r.CapturedUtc), r.Listings.Count))
        .ToList());

    /// <summary>
    /// The rows of a snapshot, minus what sold since it was captured. The owner's file only changes at the next bell
    /// visit, so without this every re-announce would bring a sold listing back on the other boxes.
    /// Each chat sale removes one row of the same item, quality and (when known) quantity.
    /// </summary>
    public static List<FleetRow> RowsOf(RetainerSnapshot snap, IEnumerable<SaleRecord> sales)
    {
        var rows = snap.Listings
            .OrderBy(l => l.Slot)
            .Select(l => new FleetRow(l.ItemId, l.Hq, l.Quantity, l.UnitPrice ?? 0, l.Slot, ToUnix(l.FirstSeenUtc)))
            .ToList();
        foreach (var sale in sales.Where(s => s.Source == "chat" && s.Utc > snap.CapturedUtc))
        {
            var i = rows.FindIndex(r => r.ItemId == sale.ItemId && r.Hq == sale.Hq && (sale.Quantity <= 0 || r.Quantity == sale.Quantity));
            if (i >= 0)
                rows.RemoveAt(i);
        }
        return rows;
    }

    /// <summary>Everything one character announces: its retainers, then each retainer's listings.</summary>
    public static List<(string Channel, string Json)> Announce(CharacterListings c, IEnumerable<SaleRecord> sales, string id)
    {
        var saleList = sales.ToList();
        var owner = OwnerOf(c);
        var messages = new List<(string, string)> { (FleetChannel.Retainers, Retainers(RetainersOf(c))) };
        foreach (var snap in c.Retainers.Values.OrderBy(r => r.RetainerId))
            foreach (var json in Listings(owner, snap.RetainerId, snap.RetainerName, ToUnix(snap.CapturedUtc), RowsOf(snap, saleList), id))
                messages.Add((FleetChannel.Listings, json));
        return messages;
    }
}

/// <summary>Pure (unit tested): collects listing chunks until every chunk of one announce is in. Unfinished ones expire.</summary>
public sealed class FleetAssembler
{
    public static readonly TimeSpan GiveUpAfter = TimeSpan.FromSeconds(60);
    private const int MaxChunks = 64;

    private readonly Dictionary<(ulong Cid, ulong Rid, string Id), (DateTime First, FleetListingsChunk?[] Parts)> _open = [];

    public int Open => _open.Count;

    public FleetRetainerListings? Add(FleetListingsChunk chunk, DateTime nowUtc)
    {
        foreach (var key in _open.Where(kv => nowUtc - kv.Value.First > GiveUpAfter).Select(kv => kv.Key).ToList())
            _open.Remove(key);

        if (chunk.Total is <= 0 or > MaxChunks || chunk.Index < 0 || chunk.Index >= chunk.Total)
            return null;

        var k = (chunk.Owner.ContentId, chunk.RetainerId, chunk.Id);
        if (!_open.TryGetValue(k, out var entry) || entry.Parts.Length != chunk.Total)
            entry = (nowUtc, new FleetListingsChunk?[chunk.Total]);
        entry.Parts[chunk.Index] = chunk;

        if (entry.Parts.Any(p => p == null))
        {
            _open[k] = entry;
            return null;
        }
        _open.Remove(k);
        return new FleetRetainerListings(chunk.Owner, chunk.RetainerId, chunk.RetainerName, chunk.CapturedUnix,
            entry.Parts.SelectMany(p => p!.Rows).ToList());
    }
}

/// <summary>
/// Pure (unit tested): other machines' characters as last heard over the relay, in the same shape as the local
/// listings files so the Listings window and the fleet checks read them the same way.
/// </summary>
public sealed class FleetBook
{
    public Dictionary<ulong, CharacterListings> Characters { get; } = [];

    private CharacterListings For(FleetOwner o, DateTime nowUtc)
    {
        if (!Characters.TryGetValue(o.ContentId, out var c))
            Characters[o.ContentId] = c = new CharacterListings { ContentId = o.ContentId };
        if (o.Name.Length > 0)
            c.Owner = o.Name;
        if (o.WorldId != 0)
            c.HomeWorldId = o.WorldId;
        if (o.World.Length > 0)
            c.HomeWorld = o.World;
        c.ReceivedUtc = nowUtc;
        return c;
    }

    /// <summary>The owner's retainer list: drops retainers it no longer has, keeps names and towns current.</summary>
    public void ApplyRetainers(FleetRetainers m, DateTime nowUtc)
    {
        var c = For(m.Owner, nowUtc);
        var ids = m.Retainers.Select(r => r.RetainerId).ToHashSet();
        foreach (var gone in c.Retainers.Keys.Where(id => !ids.Contains(id)).ToList())
            c.Retainers.Remove(gone);
        foreach (var r in m.Retainers)
            if (c.Retainers.TryGetValue(r.RetainerId, out var snap))
            {
                snap.RetainerName = r.Name;
                snap.Town = r.Town;
            }
    }

    /// <summary>Replaces a retainer's listings — unless what we hold was captured later (a stale announce). False = ignored.</summary>
    public bool ApplyListings(FleetRetainerListings l, DateTime nowUtc)
    {
        var captured = FleetPayloads.FromUnix(l.CapturedUnix);
        if (Characters.TryGetValue(l.Owner.ContentId, out var known)
            && known.Retainers.TryGetValue(l.RetainerId, out var held) && held.CapturedUtc > captured)
            return false;

        var c = For(l.Owner, nowUtc);
        var town = c.Retainers.TryGetValue(l.RetainerId, out var old) ? old.Town : "";
        c.Retainers[l.RetainerId] = new RetainerSnapshot
        {
            RetainerId = l.RetainerId,
            RetainerName = l.RetainerName,
            Town = town,
            CapturedUtc = captured,
            Listings = l.Rows.Select(r => new ListingRow
            {
                Slot = r.Slot,
                ItemId = r.ItemId,
                Hq = r.Hq,
                Quantity = r.Quantity,
                UnitPrice = r.UnitPrice == 0 ? null : r.UnitPrice,
                PriceSource = "lan",
                FirstSeenUtc = FleetPayloads.FromUnix(r.FirstSeenUnix),
            }).ToList(),
        };
        return true;
    }

    /// <summary>Drops the listing that sold: same item, quality and quantity (any quantity when unknown). False = no match.</summary>
    public bool ApplySold(FleetSale s, DateTime nowUtc)
    {
        if (!Characters.TryGetValue(s.Owner.ContentId, out var c))
            return false;
        foreach (var snap in c.Retainers.Values.OrderBy(r => r.RetainerId))
        {
            var i = snap.Listings.FindIndex(r => r.ItemId == s.ItemId && r.Hq == s.Hq && (s.Quantity <= 0 || r.Quantity == s.Quantity));
            if (i < 0)
                continue;
            snap.Listings.RemoveAt(i);
            c.ReceivedUtc = nowUtc;
            return true;
        }
        return false;
    }
}

/// <summary>One entry of <c>Daedalus.Party.GetRosterJson</c> (extend-only schema; unknown fields ignored).</summary>
public sealed record FleetRosterEntry(string Name, string World, string Machine, bool Online, ulong ContentId);

public static class FleetRoster
{
    /// <summary>Pure (unit tested). Empty on anything malformed.</summary>
    public static List<FleetRosterEntry> Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.EnumerateArray().Select(e => new FleetRosterEntry(
                Str(e, "name"), Str(e, "world"), Str(e, "machine"),
                e.TryGetProperty("online", out var on) && on.ValueKind == JsonValueKind.True,
                e.TryGetProperty("contentId", out var cid) && cid.TryGetUInt64(out var id) ? id : 0)).ToList();
        }
        catch
        {
            return [];
        }
    }

    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
}
