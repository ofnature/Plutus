using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace Plutus.Market;

public sealed class UniversalisItem
{
    public uint ItemId { get; init; }
    public string World { get; init; } = "";
    public DateTime FetchedUtc { get; init; }
    public long LastUploadUnixMs { get; init; }
    public List<MarketListing> Listings { get; init; } = [];
    public List<MarketSale> Sales { get; init; } = [];
}

/// <summary>
/// Home-world only for every price decision (2026-10-24). <see cref="FetchAsync"/>: one item (the panel); the market
/// window also passes a data-centre name, and each listing / sale then carries its <c>worldName</c> (checked 2026-12-14).
/// <see cref="FetchManyAsync"/>: up to 100 ids per call (the undercut check) — the reply is then
/// <c>{"itemIDs": [...], "items": {"5111": {...}, ...}}</c> (checked 2026-11-21).
/// </summary>
internal static class UniversalisClient
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };
    private static DateTime _retryAfterUtc = DateTime.MinValue;

    static UniversalisClient()
    {
        Http.DefaultRequestHeaders.UserAgent.ParseAdd($"Plutus-Dalamud/{typeof(UniversalisClient).Assembly.GetName().Version?.ToString(3)}");
    }

    public static async Task<(UniversalisItem? Item, string Status)> FetchAsync(string world, uint itemId, int listings = 50)
    {
        if (DateTime.UtcNow < _retryAfterUtc)
            return (null, $"rate limited until {_retryAfterUtc:HH:mm:ss}");
        if (string.IsNullOrEmpty(world) || itemId == 0)
            return (null, "no world / item");

        try
        {
            var url = $"https://universalis.app/api/v2/{Uri.EscapeDataString(world)}/{itemId}?listings={listings}&entries=100";
            using var resp = await Http.GetAsync(url).ConfigureAwait(false);
            if (resp.StatusCode == HttpStatusCode.TooManyRequests)
            {
                _retryAfterUtc = DateTime.UtcNow.AddSeconds(30);
                return (null, "429 — backing off 30s");
            }
            if (!resp.IsSuccessStatusCode)
                return (null, $"HTTP {(int)resp.StatusCode}");

            await using var stream = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream).ConfigureAwait(false);
            var item = ParseItem(doc.RootElement, itemId, world, DateTime.UtcNow);
            return (item, $"OK · {item.Listings.Count} listings · {item.Sales.Count} sales");
        }
        catch (Exception ex)
        {
            return (null, $"error: {ex.Message}");
        }
    }

    public const int MaxIdsPerCall = 100;

    /// <summary>Many items, in calls of up to 100 ids. Items Universalis doesn't know are left out.
    /// Stops at the first failed call and returns what it has, with that call's status.</summary>
    public static async Task<(Dictionary<uint, UniversalisItem> Items, string Status)> FetchManyAsync(
        string world, IReadOnlyCollection<uint> itemIds, int listings = 50, int entries = 20)
    {
        var result = new Dictionary<uint, UniversalisItem>();
        if (string.IsNullOrEmpty(world) || itemIds.Count == 0)
            return (result, "no world / items");

        foreach (var chunk in itemIds.Distinct().Chunk(MaxIdsPerCall))
        {
            if (DateTime.UtcNow < _retryAfterUtc)
                return (result, $"rate limited until {_retryAfterUtc:HH:mm:ss}");
            try
            {
                // A single id comes back as the bare item, not {"items": ...}: ParseMany handles both.
                var url = $"https://universalis.app/api/v2/{Uri.EscapeDataString(world)}/{string.Join(',', chunk)}?listings={listings}&entries={entries}";
                using var resp = await Http.GetAsync(url).ConfigureAwait(false);
                if (resp.StatusCode == HttpStatusCode.TooManyRequests)
                {
                    _retryAfterUtc = DateTime.UtcNow.AddSeconds(30);
                    return (result, "429 — backing off 30s");
                }
                if (!resp.IsSuccessStatusCode)
                    return (result, $"HTTP {(int)resp.StatusCode}");

                await using var stream = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false);
                using var doc = await JsonDocument.ParseAsync(stream).ConfigureAwait(false);
                foreach (var (id, item) in ParseMany(doc.RootElement, world, DateTime.UtcNow))
                    result[id] = item;
            }
            catch (Exception ex)
            {
                return (result, $"error: {ex.Message}");
            }
        }
        return (result, $"OK · {result.Count} items");
    }

    /// <summary>A multi-item reply (<c>items</c> keyed by id) or a single item (has <c>itemID</c>).</summary>
    public static Dictionary<uint, UniversalisItem> ParseMany(JsonElement root, string world, DateTime fetchedUtc)
    {
        var result = new Dictionary<uint, UniversalisItem>();
        if (root.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in items.EnumerateObject())
                if (uint.TryParse(p.Name, out var id) && p.Value.ValueKind == JsonValueKind.Object)
                    result[id] = ParseItem(p.Value, id, world, fetchedUtc);
        }
        else if (GetLong(root, "itemID") is > 0 and var single)
            result[(uint)single] = ParseItem(root, (uint)single, world, fetchedUtc);
        return result;
    }

    public static UniversalisItem ParseItem(JsonElement root, uint itemId, string world, DateTime fetchedUtc)
    {
        var item = new UniversalisItem
        {
            ItemId = itemId,
            World = world,
            FetchedUtc = fetchedUtc,
            LastUploadUnixMs = GetLong(root, "lastUploadTime"),
        };

        if (root.TryGetProperty("listings", out var ls) && ls.ValueKind == JsonValueKind.Array)
            foreach (var l in ls.EnumerateArray())
                item.Listings.Add(new MarketListing(
                    (uint)GetLong(l, "pricePerUnit"), (int)GetLong(l, "quantity"), GetBool(l, "hq"),
                    GetString(l, "retainerName"), GetLong(l, "lastReviewTime"), GetString(l, "worldName")));

        if (root.TryGetProperty("recentHistory", out var hs) && hs.ValueKind == JsonValueKind.Array)
            foreach (var h in hs.EnumerateArray())
                item.Sales.Add(new MarketSale(
                    (uint)GetLong(h, "pricePerUnit"), (int)GetLong(h, "quantity"), GetBool(h, "hq"), GetLong(h, "timestamp"),
                    GetString(h, "worldName"), GetString(h, "buyerName")));
        return item;
    }

    private static long GetLong(JsonElement e, string p) =>
        e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var r) ? r : 0;

    private static string GetString(JsonElement e, string p) =>
        e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static bool GetBool(JsonElement e, string p) =>
        e.TryGetProperty(p, out var v) && v.ValueKind is JsonValueKind.True;
}
