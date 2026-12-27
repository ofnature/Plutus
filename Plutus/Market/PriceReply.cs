using System.Text.Json;

namespace Plutus.Market;

/// <summary>
/// The answer of the <c>Plutus.GetPricesJson</c> gate: what each item is offered for on the home world.
/// <code>{"ok":true,"status":"OK · 2 items","world":"Maduin","items":{"5057":{"nq":[199,200],"hq":[450]}}}</code>
/// Prices are per unit, cheapest first, at most <see cref="PerQuality"/> of each quality. An item that is asked
/// for and missing from <c>items</c> was not read (unknown to Universalis, or the read failed: <c>ok</c> false) —
/// that is not the same as an empty list, which means nobody is selling one. Pure; add fields, never rename.
/// </summary>
public static class PriceReply
{
    public const int PerQuality = 5;

    public static string Build(IReadOnlyDictionary<uint, UniversalisItem> items, string world, string status, bool ok) =>
        JsonSerializer.Serialize(new
        {
            ok,
            status,
            world,
            items = items.ToDictionary(i => i.Key.ToString(), i => new { nq = Cheapest(i.Value, false), hq = Cheapest(i.Value, true) }),
        });

    private static uint[] Cheapest(UniversalisItem item, bool hq) =>
        item.Listings.Where(l => l.Hq == hq && l.UnitPrice > 0).Select(l => l.UnitPrice).Order().Take(PerQuality).ToArray();
}
