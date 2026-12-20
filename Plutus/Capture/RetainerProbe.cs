using Dalamud.Game.Inventory;
using Dalamud.Game.Inventory.InventoryEventArgTypes;
using FFXIVClientStructs.FFXIV.Client.Game;
using Plutus.Debug;
using Plutus.Storage;

namespace Plutus.Capture;

public sealed record RetainerRow(
    int SortedIndex, ulong RetainerId, string Name, string Town, int MarketItemCount,
    DateTime? MarketExpireUtc, bool Available, int Level, int ClassJob);

/// <summary>
/// Phase 0/1 capture of retainer state:
/// - roster (names, town, how many items on the market, market expiry) — readable without a bell;
/// - the ACTIVE retainer's market container (items/qty/HQ) — only valid at a bell with a retainer open.
/// Polls once a second while at the bell and diffs against (a) the previous poll = live changes you make,
/// and (b) the snapshot saved on the previous bell visit = what sold/expired while you were away.
/// </summary>
internal sealed class RetainerProbe : IDisposable
{
    private readonly DebugLog _log;
    private readonly SaleTracker _sales;
    private readonly string _configDir;

    private DateTime _nextPollUtc;
    private ulong _lastActiveRetainer;
    private string _lastContainerHash = "";
    private bool _visitDiffDone;
    private ulong _loadedFor;

    // Latest parsed sell list / price dialog, tagged with the retainer that was open when they were read.
    private (ulong RetainerId, List<SellListEntry> Rows)? _sellList;
    private (ulong RetainerId, SellDialog Dialog, DateTime Utc)? _sellDialog;

    public List<RetainerRow> Roster { get; private set; } = [];
    public CharacterListings Listings { get; private set; } = new();
    public ulong ActiveRetainerId => _lastActiveRetainer;

    public RetainerProbe(DebugLog log, SaleTracker sales, string configDir)
    {
        _log = log;
        _sales = sales;
        _configDir = configDir;
        Service.Framework.Update += OnUpdate;
        Service.GameInventory.InventoryChanged += OnInventoryChanged;
    }

    private string ListingsPath(ulong cid) => Path.Combine(_configDir, $"listings-{cid}.json");

    /// <summary>Retainer names heard over the LAN relay (other machines' characters); set by the plugin.</summary>
    public Func<IEnumerable<string>>? FleetNames { get; set; }

    /// <summary>All retainer names from every character's listings file on this install, the LAN relay's characters + manual fleet entries.</summary>
    private HashSet<string>? _fleetCache;
    private DateTime _fleetCacheUtc;

    public HashSet<string> KnownFleetRetainerNames(Configuration cfg)
    {
        // Called from UI every frame — reread the other characters' files at most every 5 s.
        if (_fleetCache != null && (DateTime.UtcNow - _fleetCacheUtc).TotalSeconds < 5)
            return _fleetCache;

        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in Listings.Retainers.Values) set.Add(r.RetainerName);
        foreach (var r in Roster) set.Add(r.Name);
        try
        {
            foreach (var file in System.IO.Directory.EnumerateFiles(_configDir, "listings-*.json"))
            {
                var other = JsonStore.Load<CharacterListings>(file);
                foreach (var r in other.Retainers.Values)
                    if (r.RetainerName.Length > 0) set.Add(r.RetainerName);
            }
        }
        catch { /* best effort */ }

        try
        {
            foreach (var n in FleetNames?.Invoke() ?? [])
                set.Add(n);
        }
        catch { /* best effort */ }

        foreach (var n in cfg.ManualFleetRetainers)
            if (!string.IsNullOrWhiteSpace(n)) set.Add(n.Trim());
        set.Remove("");
        _fleetCache = set;
        _fleetCacheUtc = DateTime.UtcNow;
        return set;
    }

    private void EnsureLoaded()
    {
        var cid = GameContext.ContentId;
        if (cid == 0)
            return;

        if (cid != _loadedFor)
        {
            Listings = JsonStore.Load<CharacterListings>(ListingsPath(cid));

            // Files written before the BaseItemId fix can hold HQ rows as id + 1,000,000.
            foreach (var row in Listings.Retainers.Values.SelectMany(r => r.Listings).Where(r => r.ItemId >= 500_000))
                row.ItemId %= 500_000;
            Listings.ContentId = cid;
            _loadedFor = cid;
            _log.Add("SESSION", $"Loaded listings for {cid} ({Listings.Retainers.Count} retainers on file)");
        }

        // At login the content id can come before the player object (and so the name and home world):
        // never stamp them empty, fill them in once they are there.
        var owner = GameContext.Owner;
        if (owner.Length > 0 && (owner != Listings.Owner || Listings.HomeWorldId == 0))
        {
            Listings.Owner = owner;
            Listings.HomeWorldId = GameContext.HomeWorldId;
            Listings.HomeWorld = GameContext.HomeWorldName;
            SaveListings();
            _log.Add("SESSION", $"Listings owner {owner}");
        }
    }

    public void SaveListings()
    {
        if (_loadedFor != 0)
            JsonStore.Save(ListingsPath(_loadedFor), Listings);
    }

    private void OnUpdate(Dalamud.Plugin.Services.IFramework _)
    {
        if (!Service.ClientState.IsLoggedIn)
            return;

        var now = DateTime.UtcNow;
        if (now < _nextPollUtc)
            return;
        _nextPollUtc = now.AddSeconds(GameContext.AtSummoningBell ? 1 : 15);

        try
        {
            EnsureLoaded();
            RefreshRoster();
            if (GameContext.AtSummoningBell)
                PollActiveRetainer();
            else if (_lastActiveRetainer != 0)
            {
                _lastActiveRetainer = 0;
                _lastContainerHash = "";
            }
        }
        catch (Exception ex)
        {
            _log.Add("ERROR", $"RetainerProbe poll failed: {ex.Message}");
        }
    }

    public unsafe void RefreshRoster()
    {
        var rm = RetainerManager.Instance();
        if (rm == null)
            return;

        var count = rm->GetRetainerCount();
        var rows = new List<RetainerRow>((int)count);
        for (uint i = 0; i < count; i++)
        {
            var r = rm->GetRetainerBySortedIndex(i);
            if (r == null || r->RetainerId == 0)
                continue;

            DateTime? expire = r->MarketExpire == 0 ? null : DateTimeOffset.FromUnixTimeSeconds(r->MarketExpire).UtcDateTime;
            rows.Add(new RetainerRow((int)i, r->RetainerId, r->NameString, r->Town.ToString(),
                r->MarketItemCount, expire, Convert.ToBoolean(r->Available), r->Level, r->ClassJob));
        }

        // Log only when something changed (market counts tick when items sell — useful signal on its own).
        if (!rows.SequenceEqual(Roster))
        {
            foreach (var row in rows)
            {
                var old = Roster.FirstOrDefault(o => o.RetainerId == row.RetainerId);
                if (old != null && old.MarketItemCount != row.MarketItemCount)
                    _log.Add("ROSTER", $"{row.Name}: market items {old.MarketItemCount} → {row.MarketItemCount}", row);
            }
            if (Roster.Count == 0 && rows.Count > 0)
                _log.Add("ROSTER", $"{rows.Count} retainers: {string.Join(", ", rows.Select(r => $"{r.Name}({r.MarketItemCount})"))}", rows);
            Roster = rows;
        }
    }

    private unsafe void PollActiveRetainer()
    {
        var rm = RetainerManager.Instance();
        if (rm == null)
            return;

        var active = rm->GetActiveRetainer();
        var activeId = active == null ? 0UL : active->RetainerId;
        if (activeId != _lastActiveRetainer)
        {
            if (activeId != 0)
                _log.Add("SESSION", $"Retainer opened: {active->NameString} ({activeId})");
            _lastActiveRetainer = activeId;
            _lastContainerHash = "";
            _visitDiffDone = false;
            _sellList = null;
            _sellDialog = null;
        }

        if (activeId == 0)
            return;

        var items = ReadMarketContainer();
        var hash = string.Join("|", items.Select(i => $"{i.Slot}:{i.ItemId}:{i.Hq}:{i.Quantity}"));

        // The market container can lag the retainer switch by a few frames; an empty read right after
        // opening is not trusted for the visit diff until the roster says the retainer really has 0 listed.
        var expected = Roster.FirstOrDefault(r => r.RetainerId == activeId)?.MarketItemCount ?? -1;
        if (items.Count == 0 && expected > 0)
            return;

        if (hash == _lastContainerHash)
            return;

        var retainerName = active->NameString;
        Listings.Retainers.TryGetValue(activeId, out var previous);
        FillPricesFromAddons(activeId, items, previous);

        if (!_visitDiffDone)
        {
            // First trusted read of this visit → compare with the last visit's snapshot.
            if (previous != null)
                DiffVisit(previous, items, retainerName);
            else
                _log.Add("SNAPSHOT", $"{retainerName}: first time seen, {items.Count} listings");
            _visitDiffDone = true;
        }
        else if (previous != null)
        {
            DiffLive(previous, items, retainerName);
        }

        var snap = new RetainerSnapshot
        {
            RetainerId = activeId,
            RetainerName = retainerName,
            Town = Roster.FirstOrDefault(r => r.RetainerId == activeId)?.Town ?? "",
            CapturedUtc = DateTime.UtcNow,
            Listings = items,
        };

        // Carry known prices / first-seen forward for rows that are still the same item in the same slot.
        if (previous != null)
        {
            foreach (var row in snap.Listings)
            {
                var old = previous.Listings.FirstOrDefault(o => o.Slot == row.Slot && o.ItemId == row.ItemId && o.Hq == row.Hq);
                if (old == null) continue;
                row.FirstSeenUtc = old.FirstSeenUtc;
                row.UnitPrice ??= old.UnitPrice;
                if (row.PriceSource.Length == 0) row.PriceSource = old.PriceSource;
            }
        }

        Listings.Retainers[activeId] = snap;
        _lastContainerHash = hash;
        SaveListings();
        _log.Add("SNAPSHOT", $"{retainerName}: {items.Count} listings captured", snap.Listings.Select(Describe));
    }

    private List<ListingRow> ReadMarketContainer()
    {
        var list = new List<ListingRow>();
        var now = DateTime.UtcNow;
        foreach (var item in Service.GameInventory.GetInventoryItems(GameInventoryType.RetainerMarket))
        {
            // ItemId carries the +1,000,000 HQ offset (seen 2026-10-30: HQ necklace stored as 1023832); BaseItemId doesn't.
            if (item.BaseItemId == 0)
                continue;
            list.Add(new ListingRow
            {
                Slot = (int)item.InventorySlot,
                ItemId = item.BaseItemId,
                Hq = item.IsHq,
                Quantity = (int)item.Quantity,
                FirstSeenUtc = now,
            });
        }
        return list;
    }

    /// <summary>Since last visit: anything gone was sold (if a sale message matches) or expired/pulled.</summary>
    private void DiffVisit(RetainerSnapshot previous, List<ListingRow> now, string retainer)
    {
        foreach (var old in previous.Listings)
        {
            var still = now.FirstOrDefault(n => n.ItemId == old.ItemId && n.Hq == old.Hq && n.Slot == old.Slot);
            if (still != null)
            {
                if (still.Quantity != old.Quantity)
                    _log.Add("LISTING~", $"{retainer}: {Describe(old)} qty {old.Quantity} → {still.Quantity} since last visit");
                continue;
            }

            var sale = _sales.FindSaleSince(old.ItemId, old.Hq, previous.CapturedUtc);
            if (sale != null)
            {
                _log.Add("GONE", $"{retainer}: {Describe(old)} — SOLD (matched sale {sale.Gil:N0} gil at {sale.Utc:u})", old);
                sale.Retainer = retainer;
            }
            else
            {
                _log.Add("GONE", $"{retainer}: {Describe(old)} — gone since {previous.CapturedUtc:u}; no sale message seen (sold while offline, or expired)", old);
                _sales.RecordInferred(old, retainer, previous.CapturedUtc);
            }
        }

        foreach (var n in now.Where(n => !previous.Listings.Any(o => o.ItemId == n.ItemId && o.Hq == n.Hq && o.Slot == n.Slot)))
            _log.Add("LISTING+", $"{retainer}: {Describe(n)} (new since last visit — listed from another client?)", n);
    }

    /// <summary>Changes while you are standing at the bell = you listing / pulling / a sale landing right now.</summary>
    private void DiffLive(RetainerSnapshot previous, List<ListingRow> now, string retainer)
    {
        foreach (var n in now)
        {
            var old = previous.Listings.FirstOrDefault(o => o.Slot == n.Slot);
            if (old == null || old.ItemId != n.ItemId || old.Hq != n.Hq)
                _log.Add("LISTING+", $"{retainer}: listed {Describe(n)} in slot {n.Slot}", n);
            else if (old.Quantity != n.Quantity)
                _log.Add("LISTING~", $"{retainer}: {Describe(n)} qty {old.Quantity} → {n.Quantity}", n);
        }

        foreach (var old in previous.Listings)
        {
            var same = now.FirstOrDefault(n => n.Slot == old.Slot && n.ItemId == old.ItemId && n.Hq == old.Hq);
            if (same != null) continue;

            var sale = _sales.FindSaleSince(old.ItemId, old.Hq, DateTime.UtcNow.AddSeconds(-30));
            _log.Add("LISTING-", sale != null
                ? $"{retainer}: {Describe(old)} removed — SOLD just now ({sale.Gil:N0} gil)"
                : $"{retainer}: {Describe(old)} removed (pulled back to inventory)", old);
        }
    }

    /// <summary>Raw inventory events — logged for discovery so we can see exactly what listing/pulling emits.</summary>
    private void OnInventoryChanged(IReadOnlyCollection<InventoryEventArgs> events)
    {
        try
        {
            foreach (var e in events)
            {
                if (e.Item.ContainerType != GameInventoryType.RetainerMarket && !e.ToString().Contains("RetainerMarket"))
                    continue;
                _log.Add("INV", $"{e.Type}: {ItemInfo.Name(e.Item.BaseItemId)}{(e.Item.IsHq ? " HQ" : "")} x{e.Item.Quantity} slot {e.Item.InventorySlot} — {e}");
            }
        }
        catch (Exception ex)
        {
            _log.Add("ERROR", $"InventoryChanged handler: {ex.Message}");
        }
    }

    /// <summary>AddonProbe.Dumped: the sell list or price dialog changed. Only dumps that differ from the last one arrive here.</summary>
    public unsafe void OnAddonDump(AddonDump dump)
    {
        if (dump.Name is not ("RetainerSellList" or "RetainerSell"))
            return;

        try
        {
            var rm = RetainerManager.Instance();
            var active = rm == null ? null : rm->GetActiveRetainer();
            if (active == null || active->RetainerId == 0)
                return;
            var retainerId = active->RetainerId;

            if (dump.Name == "RetainerSell")
            {
                if (RetainerAddonParsers.ParseSellDialog(dump.Values) is { } dialog)
                    _sellDialog = (retainerId, dialog, DateTime.UtcNow);
                return;
            }

            var rows = RetainerAddonParsers.ParseSellList(dump.Values);
            if (rows == null)
            {
                _log.Add("ERROR", "RetainerSellList layout not recognised — listing prices not read (game patch?)");
                return;
            }

            foreach (var e in rows.Where(e => e.TotalPrice != e.UnitPrice * (uint)e.Quantity))
                _log.Add("CHECK", $"Sell list slot {e.Slot}: total {e.TotalPrice:N0} ≠ {e.UnitPrice:N0} × {e.Quantity} — unit/total columns need a look", e);

            _sellList = (retainerId, rows);
            ApplySellListToSnapshot(retainerId);
        }
        catch (Exception ex)
        {
            _log.Add("ERROR", $"Sell list parse: {ex.Message}");
        }
    }

    /// <summary>A sell list arrived for rows we already hold (first open of the visit, or an adjusted price).</summary>
    private void ApplySellListToSnapshot(ulong retainerId)
    {
        if (!Listings.Retainers.TryGetValue(retainerId, out var snap))
            return;

        var changed = false;
        foreach (var row in snap.Listings)
        {
            if (SellListPrice(retainerId, row) is not { } price || row.UnitPrice == price)
                continue;
            var old = row.UnitPrice;
            row.UnitPrice = price;
            row.PriceSource = "sell list";
            changed = true;
            _log.Add("LISTING~", $"{snap.RetainerName}: {Describe(row)} price {(old?.ToString("N0") ?? "?")} → {price:N0} (sell list)", row);
        }

        if (changed)
            SaveListings();
    }

    /// <summary>
    /// Fresh container read: prefer the sell list (matched by container slot + qty). For a row that is new this
    /// poll and not in the sell list yet, fall back to the price dialog confirmed in the last minute (icon + qty).
    /// </summary>
    private void FillPricesFromAddons(ulong retainerId, List<ListingRow> items, RetainerSnapshot? previous)
    {
        foreach (var row in items)
        {
            if (SellListPrice(retainerId, row) is { } price)
            {
                row.UnitPrice = price;
                row.PriceSource = "sell list";
                continue;
            }

            var isNew = previous?.Listings.Any(o => o.Slot == row.Slot && o.ItemId == row.ItemId && o.Hq == row.Hq) != true;
            if (isNew && _sellDialog is { } d && d.RetainerId == retainerId && (DateTime.UtcNow - d.Utc).TotalSeconds < 60
                && d.Dialog.Quantity == row.Quantity && SameIcon(d.Dialog.IconId, row.ItemId))
            {
                row.UnitPrice = d.Dialog.UnitPrice;
                row.PriceSource = "price dialog";
            }
        }
    }

    private uint? SellListPrice(ulong retainerId, ListingRow row)
    {
        if (_sellList is not { } list || list.RetainerId != retainerId)
            return null;
        var e = list.Rows.FirstOrDefault(r => r.Slot == row.Slot);
        return e != null && e.Quantity == row.Quantity && SameIcon(e.IconId, row.ItemId) ? e.UnitPrice : null;
    }

    /// <summary>UI icons carry +1,000,000 for HQ; compare against the item's base icon.</summary>
    private static bool SameIcon(uint uiIcon, uint itemId) => uiIcon % 1_000_000 == ItemInfo.Icon(itemId);

    /// <summary>Market board offerings told us the price of one of OUR listings (matched by retainer + item + qty).</summary>
    public void ApplyObservedPrice(ulong retainerId, uint itemId, bool hq, int qty, uint unitPrice, string source)
    {
        if (!Listings.Retainers.TryGetValue(retainerId, out var snap))
            return;

        var row = snap.Listings.FirstOrDefault(l => l.ItemId == itemId && l.Hq == hq && l.Quantity == qty && l.UnitPrice != unitPrice)
               ?? snap.Listings.FirstOrDefault(l => l.ItemId == itemId && l.Hq == hq && l.UnitPrice == null);
        if (row == null)
            return;

        var old = row.UnitPrice;
        row.UnitPrice = unitPrice;
        row.PriceSource = source;
        SaveListings();
        _log.Add("LISTING~", $"{snap.RetainerName}: {Describe(row)} price {(old?.ToString("N0") ?? "?")} → {unitPrice:N0} ({source})", row);
    }

    public static string Describe(ListingRow r) =>
        $"{ItemInfo.Name(r.ItemId)}{(r.Hq ? " [HQ]" : "")} x{r.Quantity}{(r.UnitPrice is { } p ? $" @ {p:N0}" : "")}";

    public void Dispose()
    {
        Service.Framework.Update -= OnUpdate;
        Service.GameInventory.InventoryChanged -= OnInventoryChanged;
        SaveListings();
    }
}
