using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Info;
using Plutus.Debug;
using Plutus.Storage;

namespace Plutus.Capture;

/// <summary>
/// Keeps this character's inventory-{cid}.json for the item tooltip. Every 2 s reads whatever the game has loaded:
/// bags, armoury, saddlebag and FC chest pages (only while their window is open), and (at the bell) the open retainer's bags. A place whose required pages
/// are not loaded yet is skipped and keeps its last saved contents — a partial read is never saved.
/// Retainer reading follows Hephaestus' RetainerWatcher (InventoryManager + IsLoaded, AgentRetainer active).
/// </summary>
internal sealed unsafe class InventoryTracker : IDisposable
{
    private static readonly InventoryType[] BagPages =
    [
        InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4,
        InventoryType.Crystals,
    ];

    // ArmoryWaist left out: belts are gone and the container may never load.
    private static readonly InventoryType[] ArmouryPages =
    [
        InventoryType.ArmoryMainHand, InventoryType.ArmoryOffHand, InventoryType.ArmoryHead, InventoryType.ArmoryBody,
        InventoryType.ArmoryHands, InventoryType.ArmoryLegs, InventoryType.ArmoryFeets, InventoryType.ArmoryEar,
        InventoryType.ArmoryNeck, InventoryType.ArmoryWrist, InventoryType.ArmoryRings, InventoryType.ArmorySoulCrystal,
    ];

    private static readonly InventoryType[] SaddlebagPages = [InventoryType.SaddleBag1, InventoryType.SaddleBag2];

    // Only loaded with the companion app subscription.
    private static readonly InventoryType[] PremiumSaddlebagPages = [InventoryType.PremiumSaddleBag1, InventoryType.PremiumSaddleBag2];

    private static readonly InventoryType[] FcChestPages =
    [
        InventoryType.FreeCompanyPage1, InventoryType.FreeCompanyPage2, InventoryType.FreeCompanyPage3,
        InventoryType.FreeCompanyPage4, InventoryType.FreeCompanyPage5, InventoryType.FreeCompanyCrystals,
    ];

    private static readonly InventoryType[] RetainerPages =
    [
        InventoryType.RetainerPage1, InventoryType.RetainerPage2, InventoryType.RetainerPage3, InventoryType.RetainerPage4,
        InventoryType.RetainerPage5, InventoryType.RetainerPage6, InventoryType.RetainerPage7, InventoryType.RetainerCrystals,
    ];

    private static readonly TimeSpan Resample = TimeSpan.FromSeconds(2);

    private readonly DebugLog _log;
    private readonly string _configDir;
    private ulong _loadedFor;
    private DateTime _nextRead;
    private DateTime _lastSaveUtc;
    private bool _changed;

    public CharacterInventory Inventory { get; private set; } = new();

    public InventoryTracker(DebugLog log, string configDir)
    {
        _log = log;
        _configDir = configDir;
        Service.Framework.Update += OnUpdate;
    }

    private string PathFor(ulong cid) => Path.Combine(_configDir, $"inventory-{cid}.json");

    private void OnUpdate(Dalamud.Plugin.Services.IFramework _)
    {
        var now = DateTime.UtcNow;
        if (!Service.ClientState.IsLoggedIn || now < _nextRead)
            return;
        _nextRead = now + Resample;

        try
        {
            var cid = GameContext.ContentId;
            if (cid == 0)
                return;
            if (cid != _loadedFor)
            {
                Inventory = JsonStore.Load<CharacterInventory>(PathFor(cid));
                Inventory.ContentId = cid;
                _loadedFor = cid;
            }
            if (Inventory.Owner.Length == 0)
                Inventory.Owner = GameContext.Owner;

            if (Read(BagPages) is { } bags) Store(Inventory.Bags, bags, now);
            if (Read(ArmouryPages) is { } armoury) Store(Inventory.Armoury, armoury, now);
            // Saddlebag and FC chest pages read as "loaded but empty" whenever their window isn't open (logs 2026-10-26,
            // 10-28, 11-04 wiped both), and chest tabs not clicked yet read empty even while it is open. So: read them only
            // with their window up (saddlebag: InventoryBuddy or InventoryBuddy2, both seen 2026-11-17), and never let an
            // empty read replace items on record.
            if (WindowOpen("InventoryBuddy", "InventoryBuddy2") && Read(SaddlebagPages, PremiumSaddlebagPages) is { } saddle && !EmptyOver(saddle, Inventory.Saddlebag))
                Store(Inventory.Saddlebag, saddle, now);
            if (WindowOpen("FreeCompanyChest", "FreeCompanyChestLarge"))
                ReadFcChest(now);
            if (GameContext.AtSummoningBell)
                ReadOpenRetainer(now);

            // Unchanged reads still refresh "seen" on disk hourly, so other clients don't show it as older than it is.
            if (_changed || now - _lastSaveUtc > TimeSpan.FromHours(1))
            {
                JsonStore.Save(PathFor(cid), Inventory);
                _lastSaveUtc = now;
                _changed = false;
            }
        }
        catch (Exception ex)
        {
            _log.Add("ERROR", $"InventoryTracker: {ex.Message}");
        }
    }

    private void ReadFcChest(DateTime now)
    {
        var fc = InfoProxyFreeCompany.Instance();
        var fcId = fc == null ? 0 : fc->Id;
        if (fcId == 0)
            return; // not in an FC, or its info is not loaded yet: keep what we have

        if (fcId != Inventory.FcId)
        {
            Inventory.FcId = fcId;
            Inventory.FcChest.Clear();
            _changed = true;
        }

        for (var page = 0; page < FcChestPages.Length; page++)
        {
            if (Read([FcChestPages[page]]) is not { } items)
                continue;
            if (items.Count == 0)
                continue; // a tab not clicked yet reads empty: never record a chest page as empty
            if (!Inventory.FcChest.TryGetValue(page, out var held))
                Inventory.FcChest[page] = held = new HeldItems { Name = "FC chest" };
            Store(held, items, now, logName: $"FC chest page {page + 1}");
        }
    }

    private void ReadOpenRetainer(DateTime now)
    {
        var manager = RetainerManager.Instance();
        var agent = AgentRetainer.Instance();
        if (manager == null || !manager->IsReady || agent == null || !agent->IsAgentActive())
            return;

        var active = manager->GetActiveRetainer();
        if (active == null || active->RetainerId == 0 || Read(RetainerPages) is not { } items)
            return;

        // Drop retainers that were dismissed (no longer in the roster).
        var roster = new HashSet<ulong>();
        foreach (var r in manager->Retainers)
            if (r.RetainerId != 0) roster.Add(r.RetainerId);
        foreach (var id in Inventory.Retainers.Keys.Where(id => !roster.Contains(id)).ToList())
        {
            Inventory.Retainers.Remove(id);
            _changed = true;
        }

        if (!Inventory.Retainers.TryGetValue(active->RetainerId, out var held))
            Inventory.Retainers[active->RetainerId] = held = new HeldItems();
        held.Name = active->NameString;
        Store(held, items, now);
    }

    /// <summary>An empty read over a place that has items: the window's data hasn't arrived, not a real emptying.</summary>
    private static bool EmptyOver(Dictionary<uint, ItemCount> read, HeldItems place) => read.Count == 0 && place.Items.Count > 0;

    private static bool WindowOpen(params string[] addons)
    {
        foreach (var name in addons)
        {
            var addon = Service.GameGui.GetAddonByName<FFXIVClientStructs.FFXIV.Component.GUI.AtkUnitBase>(name);
            if (addon != null && addon->IsVisible)
                return true;
        }
        return false;
    }

    /// <summary>Replace a place's items; flags a save (and logs) only when something changed.</summary>
    private void Store(HeldItems place, Dictionary<uint, ItemCount> items, DateTime now, string? logName = null)
    {
        var changed = place.Items.Count != items.Count
                      || items.Any(kv => !place.Items.TryGetValue(kv.Key, out var old) || old != kv.Value);
        place.Items = items;
        place.SeenUtc = now;
        if (!changed)
            return;

        _changed = true;
        _log.Add("INVENTORY", $"{logName ?? place.Name}: {items.Count} item kinds, {items.Values.Sum(c => c.Total):N0} items");
    }

    /// <summary>All required pages (+ optional ones that are loaded), NQ and HQ apart; null while a required page is loading.</summary>
    private static Dictionary<uint, ItemCount>? Read(InventoryType[] required, InventoryType[]? optional = null)
    {
        var inventory = InventoryManager.Instance();
        if (inventory == null)
            return null;

        var items = new Dictionary<uint, ItemCount>();
        foreach (var page in required)
            if (!AddPage(inventory, page, items))
                return null;
        foreach (var page in optional ?? [])
            AddPage(inventory, page, items);
        return items;
    }

    private static bool AddPage(InventoryManager* inventory, InventoryType page, Dictionary<uint, ItemCount> items)
    {
        var container = inventory->GetInventoryContainer(page);
        if (container == null || !container->IsLoaded)
            return false;

        for (var i = 0; i < container->Size; i++)
        {
            var slot = container->GetInventorySlot(i);
            if (slot == null || slot->ItemId == 0 || slot->Quantity == 0)
                continue;
            var hq = slot->Flags.HasFlag(InventoryItem.ItemFlags.HighQuality);
            items[slot->ItemId] = items.GetValueOrDefault(slot->ItemId) + ItemCount.Of(hq, (int)slot->Quantity);
        }
        return true;
    }

    public void Dispose() => Service.Framework.Update -= OnUpdate;
}
