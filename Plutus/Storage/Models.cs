namespace Plutus.Storage;

/// <summary>One retainer listing as last seen at the bell.</summary>
public sealed class ListingRow
{
    public int Slot { get; set; }
    public uint ItemId { get; set; }
    public bool Hq { get; set; }
    public int Quantity { get; set; }

    /// <summary>Unit price, when known. Filled from the market board offerings (our own RetainerId),
    /// from the RetainerSellList addon ("sell list") or the price dialog ("price dialog"). Null = not captured yet.</summary>
    public uint? UnitPrice { get; set; }

    public string PriceSource { get; set; } = "";
    public DateTime FirstSeenUtc { get; set; }

    public string Key => $"{ItemId}:{(Hq ? 1 : 0)}:{Slot}";
}

public sealed class RetainerSnapshot
{
    public ulong RetainerId { get; set; }
    public string RetainerName { get; set; } = "";
    public string Town { get; set; } = "";
    public DateTime CapturedUtc { get; set; }
    public List<ListingRow> Listings { get; set; } = [];
}

/// <summary>Per-character listings file: listings-{contentId}.json.</summary>
public sealed class CharacterListings
{
    public ulong ContentId { get; set; }
    public string Owner { get; set; } = "";
    public ushort HomeWorldId { get; set; }
    public string HomeWorld { get; set; } = "";
    public Dictionary<ulong, RetainerSnapshot> Retainers { get; set; } = [];

    /// <summary>Set only on characters heard over the LAN relay (fleet/listings-{cid}.json): when the last message came. Null = this install's own file.</summary>
    public DateTime? ReceivedUtc { get; set; }
}

public sealed class SaleRecord
{
    public DateTime Utc { get; set; }
    public uint ItemId { get; set; }
    public bool Hq { get; set; }
    public string ItemName { get; set; } = "";
    public string Market { get; set; } = "";
    public long Gil { get; set; }

    /// <summary>Stack size from the sale line ("The 22 beech logs…" = 22, no number = 1). 0 on records written before 2026-12-18.</summary>
    public int Quantity { get; set; }

    /// <summary>"chat" (live sale message) or "inferred" (listing gone between bell visits).</summary>
    public string Source { get; set; } = "";
    public string Retainer { get; set; } = "";
    public string Raw { get; set; } = "";
}

public sealed class CharacterSales
{
    public ulong ContentId { get; set; }
    public string Owner { get; set; } = "";
    public List<SaleRecord> Sales { get; set; } = [];
}

/// <summary>This character's starred items, in the order they were added (favorites-{cid}.json; see FavoritesStore).</summary>
public sealed class CharacterFavorites
{
    public List<uint> ItemIds { get; set; } = [];
}
