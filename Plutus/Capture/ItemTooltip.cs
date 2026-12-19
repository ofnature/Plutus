using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.Hooking;
using Dalamud.Memory;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using Plutus.Debug;
using Plutus.Market;
using Plutus.Storage;

namespace Plutus.Capture;

/// <summary>
/// Appends "where is it" lines to the game's item tooltip: every character's bags, armoury, saddlebag, retainer bags,
/// FC chest, plus our market listings with prices (all characters on this install — the 4 clients share the config dir).
/// Hooks AddonItemDetail.GenerateItemTooltip and edits the string array BEFORE the original runs: at that point the
/// fields hold the hovered item's freshly generated text (same approach as Allagan Tools' TooltipService).
/// </summary>
internal sealed unsafe class ItemTooltip : IDisposable
{
    // ItemDetail string array fields and their "shown" bits in number array 30, slot 5
    // (CriticalCommonLib ItemTooltipField / ItemTooltipFieldVisibility). A hidden field can still hold the PREVIOUS
    // item's text — gear has no description, and field 13 kept the last material's (seen 2026-10-30) — so only a
    // field the game will show is written.
    private const int FieldDescription = 13, FieldEffects = 16, FieldLevels = 23;
    private const int VisibilitySlot = 5;
    private const int ShowDescription = 2, ShowEffects = 256, ShowLevels = 32768;
    private static readonly (int Field, int Shown)[] TargetFields =
        [(FieldDescription, ShowDescription), (FieldEffects, ShowEffects), (FieldLevels, ShowLevels)];

    private static readonly TimeSpan OtherFilesTtl = TimeSpan.FromSeconds(10);

    private readonly DebugLog _log;
    private readonly Func<Configuration> _cfg;
    private readonly InventoryTracker _inventory;
    private readonly RetainerProbe _retainers;
    private readonly string _configDir;
    private readonly Hook<AddonItemDetail.Delegates.GenerateItemTooltip>? _hook;

    private List<CharacterInventory> _otherInventories = [];
    private List<CharacterListings> _otherListings = [];
    private DateTime _otherLoadedUtc;
    private ulong _otherLoadedFor;
    private bool _errorLogged;
    private readonly HashSet<uint> _mismatchLogged = [];

    public ItemTooltip(DebugLog log, Func<Configuration> cfg, InventoryTracker inventory, RetainerProbe retainers, string configDir)
    {
        _log = log;
        _cfg = cfg;
        _inventory = inventory;
        _retainers = retainers;
        _configDir = configDir;

        try
        {
            _hook = Service.GameInterop.HookFromAddress<AddonItemDetail.Delegates.GenerateItemTooltip>(
                (nint)AddonItemDetail.MemberFunctionPointers.GenerateItemTooltip, GenerateItemTooltipDetour);
            _hook.Enable();
        }
        catch (Exception ex)
        {
            _log.Add("ERROR", $"Item tooltip hook: {ex.Message}");
        }
    }

    private void GenerateItemTooltipDetour(AddonItemDetail* addon, NumberArrayData* numbers, StringArrayData* strings)
    {
        try
        {
            if (_cfg().ShowItemTooltip && strings != null)
                Append(strings, AtkStage.Instance()->GetNumberArrayData(NumberArrayType.ItemDetail));
        }
        catch (Exception ex)
        {
            if (!_errorLogged)
                _log.Add("ERROR", $"Item tooltip: {ex.Message}");
            _errorLogged = true;
        }

        _hook!.Original(addon, numbers, strings);
    }

    private void Append(StringArrayData* strings, NumberArrayData* numbers)
    {
        if (numbers == null || numbers->AtkArrayData.Size <= VisibilitySlot)
            return;
        var shown = numbers->IntArray[VisibilitySlot];

        // HoveredItem: +1,000,000 = HQ, +500,000 = collectable, 2,000,000+ = key items (no locations).
        var raw = Service.GameGui.HoveredItem;
        if (raw == 0 || raw >= 2_000_000)
            return;
        var itemId = (uint)(raw % 500_000);
        if (Service.DataManager.GetExcelSheet<Item>().GetRowOrDefault(itemId) is not { } item)
            return;

        // Guard against the field numbers moving in a patch: a shown description must start like the sheet's.
        // Letters and digits only — the game renders some sheet characters differently (en dashes in
        // "Heaven–on–High" failed an exact compare on Platinum-haloed Sack, 2026-10-30).
        var description = Signature(item.Description.ExtractText());
        if ((shown & ShowDescription) != 0 && description.Length > 0
            && !Signature(Read(strings, FieldDescription).TextValue).StartsWith(description, StringComparison.Ordinal))
        {
            // Either the field numbers moved, or the tooltip is for a different item than HoveredItem says.
            // Skipped for this tooltip; logged once per item with what the field held, to tell the two apart.
            if (_mismatchLogged.Add(itemId))
                _log.Add("TOOLTIP", $"Skipped {item.Name}: field {FieldDescription} starts \"{Signature(Read(strings, FieldDescription).TextValue)}\", expected \"{description}\"");
            return;
        }

        // First of description / effects / levels that the game shows and that has text (gear has no description).
        var field = -1;
        SeString current = new();
        foreach (var (f, bit) in TargetFields)
        {
            if ((shown & bit) == 0)
                continue;
            current = Read(strings, f);
            if (current.TextValue.Trim().Length > 0) { field = f; break; }
        }
        if (field < 0 || current.TextValue.Contains(ItemLocations.Header))
            return;

        var lines = ItemLocations.Format(ItemLocations.Find(itemId, Inventories(), Listings()), DateTime.UtcNow);
        if (lines.Count == 0)
            return;

        var b = new SeStringBuilder().Append(current).Add(NewLinePayload.Payload).Add(NewLinePayload.Payload);
        for (var i = 0; i < lines.Count; i++)
        {
            if (i > 0) b.Add(NewLinePayload.Payload);
            b.AddText(lines[i]);
        }

        strings->SetValue(field, [.. b.Build().Encode(), 0], false, true, false);
    }

    private static SeString Read(StringArrayData* array, int index)
    {
        if (index >= array->Size)
            return new SeString();
        var ptr = (nint)array->StringArray[index].Value;
        return ptr == 0 ? new SeString() : MemoryHelper.ReadSeStringNullTerminated(ptr);
    }

    /// <summary>The first 24 letters/digits — enough to recognise a description, blind to punctuation and spacing.</summary>
    private static string Signature(string s) => new(s.Where(char.IsLetterOrDigit).Take(24).ToArray());

    // ── Data: this character from memory, the others from their files (re-read at most every 10 s) ──

    internal IEnumerable<CharacterInventory> Inventories()
    {
        RefreshOthers();
        return _otherInventories.Prepend(_inventory.Inventory);
    }

    internal IEnumerable<CharacterListings> Listings()
    {
        RefreshOthers();
        return _otherListings.Prepend(_retainers.Listings);
    }

    private void RefreshOthers()
    {
        var me = GameContext.ContentId;
        if (me == _otherLoadedFor && DateTime.UtcNow - _otherLoadedUtc < OtherFilesTtl)
            return;

        _otherInventories = LoadOthers<CharacterInventory>("inventory", me, i => i.ContentId);
        _otherListings = LoadOthers<CharacterListings>("listings", me, l => l.ContentId);
        _otherLoadedFor = me;
        _otherLoadedUtc = DateTime.UtcNow;
    }

    private List<T> LoadOthers<T>(string prefix, ulong me, Func<T, ulong> cid) where T : new()
    {
        var list = new List<T>();
        foreach (var file in Directory.EnumerateFiles(_configDir, $"{prefix}-*.json"))
        {
            if (Path.GetFileNameWithoutExtension(file) == $"{prefix}-{me}")
                continue;
            var data = JsonStore.Load<T>(file);
            if (cid(data) != 0 && cid(data) != me)
                list.Add(data);
        }
        return list;
    }

    public void Dispose() => _hook?.Dispose();
}
