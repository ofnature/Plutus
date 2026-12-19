using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Inventory;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Utility;
using Lumina.Excel.Sheets;
using Plutus.Market;

namespace Plutus.Windows;

/// <summary>
/// Gear side by side (built 2026-12-14): right-click → "Compare" on a piece opens this with what the character
/// wears in that slot first, then every piece compared so far (up to <see cref="MaxItems"/>). Differences are
/// against the first column. A piece for another slot starts a new comparison.
/// Sheet values only: melded materia on the equipped piece is not counted.
/// </summary>
internal sealed class CompareWindow : PlutusWindow
{
    private const int MaxItems = 6;

    private static Vector4 Grey => PlutusTheme.TextSecondary;

    private readonly Plugin _p;
    private readonly List<uint> _items = [];
    private int[] _slots = [];
    private bool _hq = true;

    /// <summary>BaseParam id → (name, the game's own order), read once.</summary>
    private static Dictionary<uint, (string Name, int Order)>? _params;

    private sealed record Column(Item Item, bool Hq, bool Equipped, Dictionary<uint, int> Stats);

    public CompareWindow(Plugin plugin) : base("Plutus · Compare###PlutusCompare", ImGuiWindowFlags.AlwaysAutoResize)
    {
        _p = plugin;
    }

    /// <summary>Add a piece of gear (base id) and open. Not gear → nothing.</summary>
    public void Add(uint itemId)
    {
        if (Service.DataManager.GetExcelSheet<Item>().GetRowOrDefault(itemId) is not { } item)
            return;
        var slots = SlotsOf(item);
        if (slots.Length == 0)
            return;
        if (!slots.SequenceEqual(_slots))
        {
            _items.Clear();
            _slots = slots;
        }
        if (!_items.Contains(itemId))
        {
            if (_items.Count == MaxItems)
                _items.RemoveAt(0);
            _items.Add(itemId);
        }
        IsOpen = true;
        BringToFront();
    }

    private static int[] SlotsOf(Item item)
    {
        if (item.EquipSlotCategory.ValueNullable is not { } c)
            return [];
        return GearStats.Slots(c.MainHand, c.OffHand, c.Head, c.Body, c.Gloves, c.Waist, c.Legs, c.Feet, c.Ears, c.Neck,
            c.Wrists, c.FingerL, c.FingerR);
    }

    private static GearFacts Facts(Item item)
    {
        var stats = new List<(uint, int)>();
        for (var i = 0; i < item.BaseParam.Count; i++)
            stats.Add((item.BaseParam[i].RowId, item.BaseParamValue[i]));
        var hq = new List<(uint, int)>();
        // The "special" columns are the HQ bonus only on items that can be HQ; elsewhere they are set bonuses.
        if (item.CanBeHq)
            for (var i = 0; i < item.BaseParamSpecial.Count; i++)
                hq.Add((item.BaseParamSpecial[i].RowId, item.BaseParamValueSpecial[i]));
        return new GearFacts(item.DamagePhys, item.DamageMag, item.Delayms, item.BlockRate, item.Block, item.DefensePhys,
            item.DefenseMag, stats, hq);
    }

    private List<Column> Columns()
    {
        var sheet = Service.DataManager.GetExcelSheet<Item>();
        var columns = new List<Column>();
        // What is worn in the slot(s) right now, read every frame so a gear change shows.
        var equipped = Service.GameInventory.GetInventoryItems(GameInventoryType.EquippedItems);
        foreach (var slot in _slots)
            if (slot < equipped.Length && !equipped[slot].IsEmpty && sheet.GetRowOrDefault(equipped[slot].BaseItemId) is { } worn)
                columns.Add(new Column(worn, equipped[slot].IsHq, true, GearStats.Of(Facts(worn), equipped[slot].IsHq)));
        foreach (var id in _items)
            if (sheet.GetRowOrDefault(id) is { } item)
            {
                var hq = _hq && item.CanBeHq;
                columns.Add(new Column(item, hq, false, GearStats.Of(Facts(item), hq)));
            }
        return columns;
    }

    public override void Draw()
    {
        if (_items.Count == 0)
        {
            ImGui.TextColored(Grey, "Right-click a piece of gear in Plutus and choose Compare.");
            return;
        }
        _params ??= Service.DataManager.GetExcelSheet<BaseParam>()
            .ToDictionary(p => p.RowId, p => (p.Name.ExtractText(), (int)p.OrderPriority));

        ImGui.Checkbox("HQ stats where an item can be HQ", ref _hq);
        ImGui.SameLine();
        if (ImGui.Button("Clear"))
        {
            _items.Clear();
            return;
        }

        var columns = Columns();
        var scale = ImGuiHelpers.GlobalScale;
        if (ImGui.BeginTable("##compare", columns.Count + 1, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.SizingFixedFit))
        {
            ImGui.TableSetupColumn("##stat", ImGuiTableColumnFlags.WidthFixed, 150 * scale);
            for (var i = 0; i < columns.Count; i++)
                ImGui.TableSetupColumn($"##c{i}", ImGuiTableColumnFlags.WidthFixed, 170 * scale);

            uint? remove = null;
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            for (var i = 0; i < columns.Count; i++)
            {
                ImGui.TableNextColumn();
                ImGui.PushID(i);
                if (DrawHead(columns[i]))
                    remove = columns[i].Item.RowId;
                ImGui.PopID();
            }

            Row("Item level", columns, c => (int)c.Item.LevelItem.RowId);
            Row("Equip level", columns, c => c.Item.LevelEquip);
            Row("Materia slots", columns, c => c.Item.MateriaSlotCount);
            foreach (var param in columns.SelectMany(c => c.Stats.Keys).Distinct()
                         .OrderBy(p => _params.GetValueOrDefault(p).Order).ThenBy(p => p))
                Row(_params.GetValueOrDefault(param).Name ?? $"#{param}", columns, c => c.Stats.GetValueOrDefault(param),
                    delay: param == GearStats.Delay);
            ImGui.EndTable();

            if (remove is { } id)
                _items.Remove(id);
        }

        ImGui.TextColored(Grey, "Differences are against the first column. Melded materia is not counted.");
    }

    /// <summary>Icon, name, what it is. True when its Remove button was clicked.</summary>
    private bool DrawHead(Column column)
    {
        var icon = Service.Textures.GetFromGameIcon(new GameIconLookup(column.Item.Icon)).GetWrapOrEmpty();
        ImGui.Image(icon.Handle, new Vector2(40, 40) * ImGuiHelpers.GlobalScale);
        var open = ImGui.IsItemClicked();
        var top = ImGui.GetCursorPosY();
        ImGui.TextWrapped(column.Item.Name.ExtractText() + (column.Hq ? " (HQ)" : ""));
        open |= ImGui.IsItemClicked();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Click to open this item");
        // Room for two lines of name, so "Equipped" / Remove line up across the columns.
        ImGui.SetCursorPosY(Math.Max(ImGui.GetCursorPosY(), top + 2 * ImGui.GetTextLineHeightWithSpacing()));
        if (open)
            _p.ShowItem(column.Item.RowId);

        if (column.Equipped)
        {
            ImGui.TextColored(PlutusTheme.Accent, "Equipped");
            return false;
        }
        return ImGui.SmallButton("Remove");
    }

    /// <summary>One stat across the columns; from the second column on, the difference to the first in green / red.
    /// Delay is seconds and has no better or worse.</summary>
    private static void Row(string label, List<Column> columns, Func<Column, int> value, bool delay = false)
    {
        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        ImGui.TextColored(Grey, label);
        var first = value(columns[0]);
        for (var i = 0; i < columns.Count; i++)
        {
            ImGui.TableNextColumn();
            var v = value(columns[i]);
            if (v == 0)
            {
                ImGui.TextColored(Grey, "–");
                if (i == 0 || delay || first == 0)
                    continue;
            }
            else
                ImGui.TextUnformatted(delay ? (v / 1000f).ToString("0.00") : v.ToString("N0"));
            if (i == 0 || delay || v == first)
                continue;
            ImGui.SameLine();
            ImGui.TextColored(v > first ? PlutusTheme.StatusGreen : PlutusTheme.StatusRed, $"({v - first:+#,0;-#,0})");
        }
    }
}
