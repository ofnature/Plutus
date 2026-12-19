using System.Text.Json.Serialization;

namespace Plutus.Storage;

/// <summary>NQ and HQ of one item, kept apart (they are separate markets).</summary>
public readonly record struct ItemCount(int Nq, int Hq)
{
    [JsonIgnore]
    public int Total => Nq + Hq;

    public static ItemCount Of(bool hq, int quantity) => hq ? new(0, quantity) : new(quantity, 0);

    public static ItemCount operator +(ItemCount a, ItemCount b) => new(a.Nq + b.Nq, a.Hq + b.Hq);
}

/// <summary>What one place (your bags, or one retainer's bags) held when it was last read.</summary>
public sealed class HeldItems
{
    public string Name { get; set; } = "";
    public DateTime SeenUtc { get; set; }
    public Dictionary<uint, ItemCount> Items { get; set; } = [];
}

/// <summary>Per-character inventory file: inventory-{contentId}.json. Saddlebag, retainer bags and FC chest pages are only
/// readable once the game has loaded them (opened), so they are learned then and can be out of date (SeenUtc says how much).</summary>
public sealed class CharacterInventory
{
    public ulong ContentId { get; set; }
    public string Owner { get; set; } = "";
    public HeldItems Bags { get; set; } = new() { Name = "Bags" };
    public HeldItems Armoury { get; set; } = new() { Name = "Armoury" };
    public HeldItems Saddlebag { get; set; } = new() { Name = "Saddlebag" };
    public Dictionary<ulong, HeldItems> Retainers { get; set; } = [];

    /// <summary>The FC chest belongs to the FC, not the character: several characters may hold a copy; the newest wins.</summary>
    public ulong FcId { get; set; }

    /// <summary>By page (0–4 = item pages, 5 = crystals). Pages load one at a time as they are viewed.</summary>
    public Dictionary<int, HeldItems> FcChest { get; set; } = [];
}
