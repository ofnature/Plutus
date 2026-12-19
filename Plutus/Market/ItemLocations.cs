using Plutus.Storage;

namespace Plutus.Market;

/// <summary>One place an item is: a character's bags, a retainer's bags, or a retainer's market listing (with price).</summary>
public sealed record ItemLocation(string Owner, string Place, ItemCount Count, uint? UnitPrice, DateTime SeenUtc);

/// <summary>Pure: where is an item across every character's inventory and listings files (unit tested).</summary>
public static class ItemLocations
{
    public const string Header = "Plutus · owned";

    /// <summary>Characters in the order given (put the current one first); per character: bags, armoury, saddlebag,
    /// retainer bags, listings. Then one line per FC chest (newest copy when several characters are in the same FC).</summary>
    public static List<ItemLocation> Find(uint itemId, IEnumerable<CharacterInventory> inventories, IEnumerable<CharacterListings> listings)
    {
        var inventoryList = inventories.ToList();
        var listingsByOwner = listings.GroupBy(l => l.ContentId).ToDictionary(g => g.Key, g => g.First());
        var result = new List<ItemLocation>();

        foreach (var inv in inventoryList)
        {
            var owner = ShortName(inv.Owner);
            foreach (var place in new[] { inv.Bags, inv.Armoury, inv.Saddlebag }.Concat(inv.Retainers.Values.OrderBy(r => r.Name, StringComparer.Ordinal)))
                if (place.Items.TryGetValue(itemId, out var held) && held.Total > 0)
                    result.Add(new ItemLocation(owner, place.Name, held, null, place.SeenUtc));

            if (listingsByOwner.Remove(inv.ContentId, out var mine))
                result.AddRange(Listed(itemId, mine));
        }

        // Characters with listings but no inventory file yet.
        foreach (var rest in listingsByOwner.Values)
            result.AddRange(Listed(itemId, rest));

        foreach (var copies in inventoryList.Where(i => i.FcId != 0 && i.FcChest.Count > 0).GroupBy(i => i.FcId))
        {
            var newest = copies.MaxBy(i => i.FcChest.Values.Max(p => p.SeenUtc))!;
            var count = default(ItemCount);
            foreach (var page in newest.FcChest.Values)
                count += page.Items.GetValueOrDefault(itemId);
            if (count.Total > 0)
                result.Add(new ItemLocation(ShortName(newest.Owner), "FC chest", count, null, newest.FcChest.Values.Min(p => p.SeenUtc)));
        }

        return result;
    }

    private static IEnumerable<ItemLocation> Listed(uint itemId, CharacterListings listings) =>
        listings.Retainers.Values
            .OrderBy(r => r.RetainerName, StringComparer.Ordinal)
            .SelectMany(r => r.Listings
                .Where(l => l.ItemId == itemId)
                .OrderBy(l => l.Hq).ThenBy(l => l.Slot)
                .Select(l => new ItemLocation(ShortName(listings.Owner), $"{r.RetainerName} · market",
                    ItemCount.Of(l.Hq, l.Quantity), l.UnitPrice, r.CapturedUtc)));

    /// <summary>Tooltip text lines; empty when the item is nowhere.</summary>
    public static List<string> Format(List<ItemLocation> locations, DateTime nowUtc)
    {
        if (locations.Count == 0)
            return [];

        var total = locations.Aggregate(default(ItemCount), (sum, l) => sum + l.Count);
        var lines = new List<string> { $"{Header} {Count(total)}" };
        foreach (var l in locations)
        {
            var price = l.UnitPrice is { } p ? $" @ {p:N0}" : l.Place.EndsWith("market") ? " @ ?" : "";
            lines.Add($"{l.Owner} · {l.Place} · {Count(l.Count)}{price}{Age(l.SeenUtc, nowUtc)}");
        }
        return lines;
    }

    private static string Count(ItemCount c) => (c.Nq, c.Hq) switch
    {
        (_, 0) => $"{c.Nq:N0}",
        (0, _) => $"{c.Hq:N0} HQ",
        _ => $"{c.Nq:N0} + {c.Hq:N0} HQ",
    };

    private static string Age(DateTime seenUtc, DateTime nowUtc)
    {
        var age = nowUtc - seenUtc;
        if (seenUtc == default || age < TimeSpan.FromHours(1))
            return "";
        return age < TimeSpan.FromDays(1) ? $" · {(int)age.TotalHours}h ago" : $" · {(int)age.TotalDays}d ago";
    }

    /// <summary>"Main Character@Maduin" → "Main Character".</summary>
    private static string ShortName(string owner)
    {
        var at = owner.IndexOf('@');
        return at > 0 ? owner[..at] : owner.Length > 0 ? owner : "?";
    }
}
