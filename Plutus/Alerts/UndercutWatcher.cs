using Dalamud.Game.Text.SeStringHandling;
using Plutus.Capture;
using Plutus.Debug;
using Plutus.Market;
using Plutus.Storage;

namespace Plutus.Alerts;

/// <summary>
/// Every <see cref="Configuration.UndercutCheckMinutes"/> (and on "Check now"): one batched Universalis read per home world
/// for every item listed by any character on this install (their listings-*.json) or heard over the LAN relay, kept
/// for the Listings window.
/// Chat alerts only for THIS character's listings — each client alerts for its own retainers, so 4 clients don't
/// post the same line 4 times. REST polling for now; the plan's WebSocket comes later.
/// </summary>
internal sealed class UndercutWatcher : IDisposable
{
    private static readonly TimeSpan FirstCheckAfterLogin = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan RereadFilesAfter = TimeSpan.FromSeconds(5);

    /// <summary>More alerts than this in one check become one summary line (plan §4.6).</summary>
    private const int MaxSingleAlerts = 3;

    private readonly Plugin _p;
    private readonly DebugLog _log;
    private readonly string _configDir;
    private readonly UndercutAlertGate _gate = new();

    private volatile Dictionary<(string World, uint ItemId), UniversalisItem> _prices = [];
    private List<CharacterListings> _characters = [];
    private DateTime _charactersUtc;
    private DateTime _nextCheckUtc = DateTime.MaxValue;
    private volatile bool _checking;

    public DateTime LastCheckUtc { get; private set; }
    public string Status { get; private set; } = "not checked yet";
    public bool Checking => _checking;
    public DateTime NextCheckUtc => _nextCheckUtc;

    public UndercutWatcher(Plugin plugin, DebugLog log, string configDir)
    {
        _p = plugin;
        _log = log;
        _configDir = configDir;
        Service.Framework.Update += OnUpdate;
    }

    public UniversalisItem? Price(string world, uint itemId) => _prices.GetValueOrDefault((world, itemId));

    /// <summary>Every character's listings on this install, then other machines' from the LAN relay; this character's
    /// from memory (newest). Reread at most every 5 s.</summary>
    public IReadOnlyList<CharacterListings> Characters()
    {
        if (DateTime.UtcNow - _charactersUtc < RereadFilesAfter)
            return _characters;

        var mine = _p.Retainers.Listings;
        var list = new List<CharacterListings>();
        if (mine.ContentId != 0)
            list.Add(mine);
        try
        {
            foreach (var file in Directory.EnumerateFiles(_configDir, "listings-*.json"))
            {
                var other = JsonStore.Load<CharacterListings>(file);
                if (other.ContentId != 0 && other.ContentId != mine.ContentId)
                    list.Add(other);
            }
        }
        catch (Exception ex)
        {
            _log.Add("ERROR", $"UndercutWatcher: reading listings files: {ex.Message}");
        }
        foreach (var fleet in _p.Fleet.Characters)
            if (list.All(c => c.ContentId != fleet.ContentId))
                list.Add(fleet);

        _characters = list;
        _charactersUtc = DateTime.UtcNow;
        return list;
    }

    public void CheckNow() => _nextCheckUtc = DateTime.UtcNow;

    private void OnUpdate(Dalamud.Plugin.Services.IFramework framework)
    {
        var now = DateTime.UtcNow;
        if (!Service.ClientState.IsLoggedIn || GameContext.ContentId == 0)
        {
            _nextCheckUtc = DateTime.MaxValue;
            return;
        }
        if (_nextCheckUtc == DateTime.MaxValue)
            _nextCheckUtc = now + FirstCheckAfterLogin;
        if (_checking || now < _nextCheckUtc)
            return;

        _nextCheckUtc = now + TimeSpan.FromMinutes(Math.Max(5, Plugin.Config.UndercutCheckMinutes));
        _charactersUtc = DateTime.MinValue; // fresh files for the check
        var byWorld = Characters()
            .Where(c => c.HomeWorld.Length > 0)
            .GroupBy(c => c.HomeWorld)
            .ToDictionary(g => g.Key, g => g.SelectMany(c => c.Retainers.Values).SelectMany(r => r.Listings).Select(l => l.ItemId).ToHashSet());
        if (byWorld.Values.All(ids => ids.Count == 0))
        {
            Status = "nothing listed";
            LastCheckUtc = now;
            return;
        }

        _checking = true;
        _ = CheckAsync(byWorld);
    }

    private async Task CheckAsync(Dictionary<string, HashSet<uint>> byWorld)
    {
        try
        {
            var prices = new Dictionary<(string, uint), UniversalisItem>();
            var statuses = new List<string>();
            foreach (var (world, ids) in byWorld)
            {
                var (items, status) = await UniversalisClient.FetchManyAsync(world, ids).ConfigureAwait(false);
                foreach (var (id, item) in items)
                    prices[(world, id)] = item;
                statuses.Add($"{world}: {status}");
            }
            // Keep the old numbers for anything this check failed to get.
            foreach (var (key, old) in _prices)
                prices.TryAdd(key, old);
            _prices = prices;

            await Service.Framework.RunOnTick(() =>
            {
                LastCheckUtc = DateTime.UtcNow;
                Status = string.Join(" · ", statuses);
                _log.Add("UNDERCUT", $"Checked {byWorld.Values.Sum(s => s.Count)} items · {Status}");
                AlertForMine();
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Status = $"error: {ex.Message}";
            _log.Add("ERROR", $"UndercutWatcher: {ex.Message}");
        }
        finally
        {
            _checking = false;
        }
    }

    /// <summary>Framework thread. This character's listings only.</summary>
    private void AlertForMine()
    {
        var cfg = Plugin.Config;
        var mine = _p.Retainers.Listings;
        var fleet = _p.Retainers.KnownFleetRetainerNames(cfg);
        var now = DateTime.UtcNow;
        var cooldown = TimeSpan.FromMinutes(cfg.AlertCooldownMinutes);
        var keys = new HashSet<string>();
        var alerts = new List<(RetainerSnapshot Retainer, ListingRow Row, MarketListing Cheapest)>();

        foreach (var snap in mine.Retainers.Values)
            foreach (var row in snap.Listings)
            {
                var key = $"{snap.RetainerId}:{row.Key}";
                keys.Add(key);
                var u = Price(mine.HomeWorld, row.ItemId);
                var check = ListingStatus.Check(row.UnitPrice, row.Hq, snap.RetainerName, u?.Listings, u?.Sales, fleet.Contains,
                    cfg.UndercutTolerance, stale: false);
                if (check.State != ListingState.Undercut || check.Cheapest is not { } cheapest)
                    _gate.Clear(key);
                else if (_gate.ShouldAlert(key, cheapest.UnitPrice, now, cooldown))
                    alerts.Add((snap, row, cheapest));
            }
        _gate.KeepOnly(keys);

        foreach (var (snap, row, cheapest) in alerts)
            _log.Add("UNDERCUT", $"{snap.RetainerName}: {RetainerProbe.Describe(row)} — {cheapest.RetainerName} lists at {cheapest.UnitPrice:N0}");

        if (!cfg.UndercutAlerts || alerts.Count == 0)
            return;
        if (alerts.Count > MaxSingleAlerts)
        {
            Service.ChatGui.Print($"[Plutus] {alerts.Count} listings undercut — /plutus for the list.");
            return;
        }
        foreach (var (snap, row, cheapest) in alerts)
            Service.ChatGui.Print(new SeStringBuilder()
                .AddText("[Plutus] Undercut: ")
                .AddItemLink(row.ItemId, row.Hq)
                .AddText($" — yours {row.UnitPrice:N0} ({snap.RetainerName}), {cheapest.RetainerName} {cheapest.UnitPrice:N0}")
                .Build());
    }

    public void Dispose() => Service.Framework.Update -= OnUpdate;
}
