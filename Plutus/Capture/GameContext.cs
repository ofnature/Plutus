using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Lumina.Excel.Sheets;

namespace Plutus.Capture;

/// <summary>Who/where we are, read fresh every call (never cached across frames).</summary>
internal static class GameContext
{
    public static unsafe ulong ContentId
    {
        get
        {
            var ui = UIState.Instance();
            return ui != null ? ui->PlayerState.ContentId : 0;
        }
    }

    public static string CharacterName => Service.ObjectTable.LocalPlayer?.Name.TextValue ?? "";

    public static ushort HomeWorldId => (ushort)(Service.ObjectTable.LocalPlayer?.HomeWorld.RowId ?? 0);

    public static string HomeWorldName
    {
        get
        {
            var p = Service.ObjectTable.LocalPlayer;
            return p == null ? "" : p.HomeWorld.Value.Name.ToString();
        }
    }

    /// <summary>The home world's data centre ("Aether"): Universalis takes it in place of a world name.</summary>
    public static string DataCentreName =>
        Service.ObjectTable.LocalPlayer?.HomeWorld.ValueNullable?.DataCenter.ValueNullable?.Name.ToString() ?? "";

    public static string Owner => CharacterName.Length == 0 ? "" : $"{CharacterName}@{HomeWorldName}";

    public static bool AtSummoningBell => Service.Condition[ConditionFlag.OccupiedSummoningBell];
}

/// <summary>Lumina item lookups with a small cache.</summary>
internal static class ItemInfo
{
    private static readonly Dictionary<uint, (string Name, uint PriceLow, bool CanBeHq, uint Icon)> Cache = [];
    private static Dictionary<string, uint>? _byName;

    public static string Name(uint itemId) => Get(itemId).Name;

    /// <summary>NQ vendor sell price (Item.PriceLow). HQ vendor price is higher — the exact HQ value is a
    /// Phase 0 check (compare the debug window's guess against what a merchant actually offers).</summary>
    public static uint VendorPriceNq(uint itemId) => Get(itemId).PriceLow;

    /// <summary>GUESS ONLY, labelled as such in the UI: +10% rounded up. Replace once verified in game.</summary>
    public static uint VendorPriceHqGuess(uint itemId) => (uint)Math.Ceiling(Get(itemId).PriceLow * 1.1);

    public static bool CanBeHq(uint itemId) => Get(itemId).CanBeHq;

    public static uint Icon(uint itemId) => Get(itemId).Icon;

    public static uint? FindByName(string name)
    {
        if (_byName == null)
        {
            _byName = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
            var sheet = Service.DataManager.GetExcelSheet<Item>();
            foreach (var row in sheet)
            {
                var n = row.Name.ToString();
                if (n.Length > 0)
                    _byName.TryAdd(n, row.RowId);
            }
        }

        return _byName.TryGetValue(name.Trim(), out var id) ? id : null;
    }

    private static (string Name, uint PriceLow, bool CanBeHq, uint Icon) Get(uint itemId)
    {
        if (Cache.TryGetValue(itemId, out var hit))
            return hit;

        var row = Service.DataManager.GetExcelSheet<Item>().GetRowOrDefault(itemId);
        var info = row == null
            ? ($"#{itemId}", 0u, false, 0u)
            : (row.Value.Name.ToString(), row.Value.PriceLow, row.Value.CanBeHq, (uint)row.Value.Icon);
        Cache[itemId] = info;
        return info;
    }
}
