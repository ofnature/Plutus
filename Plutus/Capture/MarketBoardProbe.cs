using Dalamud.Game.Network.Structures;
using Plutus.Debug;

namespace Plutus.Capture;

public sealed record ObservedListing(uint ItemId, bool Hq, uint UnitPrice, int Quantity, string RetainerName, ulong RetainerId, bool Ours);

public sealed class ObservedOfferings
{
    public uint ItemId { get; init; }
    public DateTime Utc { get; init; }
    public List<ObservedListing> Listings { get; init; } = [];
}

/// <summary>
/// Whenever you open an item on the in-game market board, Dalamud hands us the exact listings the server
/// sent (the same data Universalis uploads come from). Two uses in the debug phase:
/// 1. It is the most reliable way to learn the unit price of OUR OWN listings (match by RetainerId).
/// 2. A ground-truth comparison for whatever Universalis returns.
/// </summary>
internal sealed class MarketBoardProbe : IDisposable
{
    private readonly DebugLog _log;
    private readonly RetainerProbe _retainers;
    private readonly Func<HashSet<string>> _fleetNames;

    /// <summary>Last offerings per item (all pages merged until a new item is opened).</summary>
    public Dictionary<uint, ObservedOfferings> Latest { get; } = [];

    public MarketBoardProbe(DebugLog log, RetainerProbe retainers, Func<HashSet<string>> fleetNames)
    {
        _log = log;
        _retainers = retainers;
        _fleetNames = fleetNames;
        Service.MarketBoard.OfferingsReceived += OnOfferings;
    }

    private void OnOfferings(IMarketBoardCurrentOfferings offerings)
    {
        try
        {
            var ourIds = _retainers.Roster.Select(r => r.RetainerId).ToHashSet();
            var fleet = _fleetNames();

            foreach (var group in offerings.ItemListings.GroupBy(l => l.ItemId))
            {
                var rows = group.Select(l => new ObservedListing(
                    l.ItemId, l.IsHq, l.PricePerUnit, (int)l.ItemQuantity, l.RetainerName, l.RetainerId,
                    ourIds.Contains(l.RetainerId) || fleet.Contains(l.RetainerName))).ToList();

                if (!Latest.TryGetValue(group.Key, out var obs) || (DateTime.UtcNow - obs.Utc).TotalSeconds > 20)
                {
                    obs = new ObservedOfferings { ItemId = group.Key, Utc = DateTime.UtcNow };
                    Latest[group.Key] = obs;
                }
                obs.Listings.AddRange(rows);

                var ours = rows.Where(r => ourIds.Contains(r.RetainerId)).ToList();
                var cheapestNq = rows.Where(r => !r.Hq && !r.Ours).Select(r => (uint?)r.UnitPrice).Min();
                var cheapestHq = rows.Where(r => r.Hq && !r.Ours).Select(r => (uint?)r.UnitPrice).Min();
                _log.Add("MB", $"{ItemInfo.Name(group.Key)}: {rows.Count} listings this page · cheapest non-fleet NQ {cheapestNq?.ToString("N0") ?? "-"} / HQ {cheapestHq?.ToString("N0") ?? "-"} · ours {ours.Count}",
                    rows);

                foreach (var o in ours)
                    _retainers.ApplyObservedPrice(o.RetainerId, o.ItemId, o.Hq, o.Quantity, o.UnitPrice, "market board");
            }
        }
        catch (Exception ex)
        {
            _log.Add("ERROR", $"MB offerings handler: {ex.Message}");
        }
    }

    public void Dispose() => Service.MarketBoard.OfferingsReceived -= OnOfferings;
}
