using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Utility;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Lumina.Excel.Sheets;
using Plutus.Market;

namespace Plutus.Windows;

/// <summary>
/// Main window section: search every item in the game, owned or not (the Item Search plugin's job), by name and
/// by filters. Click a row → the item window; right-click → item info, market board, a link in the chat log,
/// try on (gear), copy the name. Read-only: nothing here lists, buys or prices.
/// </summary>
internal sealed class ItemSearchPanel(Plugin plugin)
{
    /// <summary>Rows drawn at most; the count line says how many matched.</summary>
    private const int MaxShown = 500;

    private static Vector4 Grey => PlutusTheme.TextSecondary;

    /// <summary>Item.Rarity values that items use.</summary>
    private static readonly (string Label, int Rarity)[] Rarities =
    [
        ("Any rarity", 0), ("Common (white)", 1), ("Uncommon (green)", 2), ("Rare (blue)", 3),
        ("Relic (purple)", 4), ("Aetherial (pink)", 7),
    ];
    private static readonly string[] RarityNames = Rarities.Select(r => r.Label).ToArray();

    /// <summary>Every named item, the categories (ItemUICategory, in the game's own order) that hold any, and the
    /// patches items came in ("Any patch" first, then newest first; Patches[0] = "").</summary>
    private sealed record Catalogue(
        List<ItemFacts> Items, uint[] CategoryIds, string[] CategoryNames, Dictionary<uint, string> CategoryName,
        int MaxItemLevel, int MaxEquipLevel, string[] Patches, string[] PatchNames);

    private volatile Catalogue? _catalogue;
    private volatile string? _error;
    private bool _started;

    private string _text = "";
    private bool _focus;
    private int _category, _rarity, _job, _patch;
    private HashSet<uint>? _jobCategories;
    private int _minItemLevel = 1, _maxItemLevel, _minEquipLevel = 1, _maxEquipLevel;
    private bool _hq, _tradable, _marketable, _craftable, _sold, _desynthable, _dyeable, _unique, _favorites;

    private List<ItemFacts>? _shown;
    private int _matched;
    private int _favoritesVersion = -1;

    /// <summary>Start over on this text, cursor in the box.</summary>
    public void Search(string text = "")
    {
        _text = text.Trim();
        _focus = true;
        _shown = null;
    }

    public void Draw()
    {
        if (!_started)
        {
            _started = true;
            Task.Run(() =>
            {
                try { _catalogue = Read(); }
                catch (Exception ex) { _error = ex.Message; plugin.Log.Add("ERROR", $"Item search: {ex.Message}"); }
            });
        }
        if (_catalogue is not { } catalogue)
        {
            ImGui.TextColored(Grey, _error is { } e ? $"The item list failed to load: {e}" : "Loading items…");
            return;
        }
        if (_maxItemLevel == 0)
            (_maxItemLevel, _maxEquipLevel) = (catalogue.MaxItemLevel, catalogue.MaxEquipLevel);

        // Recipes and gil vendors come from the item book (~2 s off-thread, shared with the item window).
        var book = plugin.Books.Get();
        // Starred here, on the market board, or another character logged in: the Favorites switch reads the new list.
        plugin.Favorites.Refresh();
        if (DrawFilters(catalogue, book) || _favoritesVersion != plugin.Favorites.Version)
            _shown = null;
        _favoritesVersion = plugin.Favorites.Version;
        _shown ??= Find(catalogue, book);

        ImGui.TextColored(Grey, _matched > MaxShown
            ? $"{_matched:N0} items — showing the first {MaxShown}; narrow the search for the rest."
            : $"{_matched:N0} items.");
        DrawResults(catalogue);
    }

    private bool DrawFilters(Catalogue catalogue, ItemBook? book)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var changed = false;

        if (_focus)
        {
            ImGui.SetKeyboardFocusHere();
            _focus = false;
        }
        ImGui.SetNextItemWidth(280 * scale);
        changed |= ImGui.InputTextWithHint("##text", "Search for item", ref _text, 64);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(200 * scale);
        changed |= ImGui.Combo("##category", ref _category, catalogue.CategoryNames, catalogue.CategoryNames.Length);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(150 * scale);
        changed |= ImGui.Combo("##rarity", ref _rarity, RarityNames, RarityNames.Length);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(160 * scale);
        if (ImGui.Combo("##job", ref _job, JobGear.Names, JobGear.Names.Length))
        {
            changed = true;
            _jobCategories = JobGear.Categories(_job);
        }
        ImGui.SameLine();
        ImGui.SetNextItemWidth(110 * scale);
        changed |= ImGui.Combo("##patch", ref _patch, catalogue.PatchNames, catalogue.PatchNames.Length);

        changed |= Range("Item level", "ilvl", ref _minItemLevel, ref _maxItemLevel, catalogue.MaxItemLevel);
        ImGui.SameLine(0, 18 * scale);
        changed |= Range("Equip level", "elvl", ref _minEquipLevel, ref _maxEquipLevel, catalogue.MaxEquipLevel);
        ImGui.SameLine(0, 18 * scale);
        if (ImGui.Button("Reset"))
        {
            (_text, _category, _rarity, _job, _patch, _jobCategories) = ("", 0, 0, 0, 0, null);
            (_minItemLevel, _maxItemLevel, _minEquipLevel, _maxEquipLevel) = (1, catalogue.MaxItemLevel, 1, catalogue.MaxEquipLevel);
            _hq = _tradable = _marketable = _craftable = _sold = _desynthable = _dyeable = _unique = _favorites = false;
            changed = true;
        }

        changed |= ImGui.Checkbox("Favorites", ref _favorites);
        ImGui.SameLine();
        changed |= ImGui.Checkbox("Can be HQ", ref _hq);
        ImGui.SameLine();
        changed |= ImGui.Checkbox("Tradable", ref _tradable);
        ImGui.SameLine();
        changed |= ImGui.Checkbox("On the market board", ref _marketable);
        ImGui.SameLine();
        changed |= ImGui.Checkbox("Desynthable", ref _desynthable);
        ImGui.SameLine();
        changed |= ImGui.Checkbox("Dyeable", ref _dyeable);
        ImGui.SameLine();
        changed |= ImGui.Checkbox("Unique", ref _unique);
        ImGui.SameLine();
        ImGui.BeginDisabled(book == null);
        changed |= ImGui.Checkbox("Craftable", ref _craftable);
        ImGui.SameLine();
        changed |= ImGui.Checkbox("Sold by NPC", ref _sold);
        ImGui.EndDisabled();
        if (book == null && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(plugin.Books.Error is { } e ? $"Recipes and vendors failed to load: {e}" : "Loading recipes and vendors…");
        return changed;
    }

    private static bool Range(string label, string id, ref int min, ref int max, int cap)
    {
        var width = 48 * ImGuiHelpers.GlobalScale;
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(label);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(width);
        var changed = ImGui.InputInt($"##min{id}", ref min, 0, 0);
        ImGui.SameLine();
        ImGui.TextUnformatted("to");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(width);
        changed |= ImGui.InputInt($"##max{id}", ref max, 0, 0);
        min = Math.Clamp(min, 1, cap);
        max = Math.Clamp(max, 1, cap);
        return changed;
    }

    /// <summary>Matches, best first: with a name typed, names that start with it, then shorter, then A–Z; with
    /// only filters, highest item level first.</summary>
    private List<ItemFacts> Find(Catalogue catalogue, ItemBook? book)
    {
        var filter = new ItemFilter
        {
            Text = _text.Trim(),
            Category = catalogue.CategoryIds[_category],
            Rarity = Rarities[_rarity].Rarity,
            Patch = catalogue.Patches[_patch],
            // Items with no level (item level 0, equip level 0) pass while the range still starts at 1.
            MinItemLevel = _minItemLevel > 1 ? _minItemLevel : 0,
            MaxItemLevel = _maxItemLevel,
            MinEquipLevel = _minEquipLevel > 1 ? _minEquipLevel : 0,
            MaxEquipLevel = _maxEquipLevel,
            JobCategories = _jobCategories,
            OnlyIds = _favorites ? plugin.Favorites.ItemIds.ToHashSet() : null,
            OnlyHq = _hq,
            OnlyTradable = _tradable,
            OnlyMarketable = _marketable,
            OnlyDesynthable = _desynthable,
            OnlyDyeable = _dyeable,
            OnlyUnique = _unique,
            Craftable = _craftable && book != null ? id => book.CraftedBy(id).Count > 0 : null,
            SoldByNpc = _sold && book != null ? id => book.Vendors(id).Count > 0 : null,
        };
        var matches = catalogue.Items.Where(filter.Matches).ToList();
        _matched = matches.Count;
        return filter.Text.Length > 0
            ? ItemSearch.Rank(matches, i => i.Name, filter.Text, MaxShown)
            : matches.OrderByDescending(i => i.ItemLevel).ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase).Take(MaxShown).ToList();
    }

    private void DrawResults(Catalogue catalogue)
    {
        const ImGuiTableFlags flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY | ImGuiTableFlags.BordersInnerV
                                      | ImGuiTableFlags.Resizable;
        if (!ImGui.BeginTable("##items", 5, flags, Vector2.Zero))
            return;
        var scale = ImGuiHelpers.GlobalScale;
        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("Item", ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableSetupColumn("Category", ImGuiTableColumnFlags.WidthFixed, 200 * scale);
        ImGui.TableSetupColumn("Item lv", ImGuiTableColumnFlags.WidthFixed, 56 * scale);
        ImGui.TableSetupColumn("Equip lv", ImGuiTableColumnFlags.WidthFixed, 60 * scale);
        ImGui.TableSetupColumn("Patch", ImGuiTableColumnFlags.WidthFixed, 48 * scale);
        ImGui.TableHeadersRow();

        var iconSize = new Vector2(ImGui.GetTextLineHeight());
        foreach (var item in _shown!)
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            // Icons only for rows on screen.
            if (ImGui.IsRectVisible(iconSize))
                ImGui.Image(Service.Textures.GetFromGameIcon(new GameIconLookup(item.Icon)).GetWrapOrEmpty().Handle, iconSize);
            else
                ImGui.Dummy(iconSize);
            ImGui.SameLine();
            // Favorites read in the accent.
            var starred = plugin.Favorites.Contains(item.Id);
            if (starred)
                ImGui.PushStyleColor(ImGuiCol.Text, PlutusTheme.Accent);
            var clicked = ImGui.Selectable($"{item.Name}###i{item.Id}", false, ImGuiSelectableFlags.SpanAllColumns);
            if (starred)
                ImGui.PopStyleColor();
            if (clicked)
                plugin.ShowItem(item.Id);
            if (ImGui.BeginPopupContextItem($"##menu{item.Id}"))
            {
                DrawMenu(item);
                ImGui.EndPopup();
            }
            ImGui.TableNextColumn();
            ImGui.TextColored(Grey, catalogue.CategoryName.GetValueOrDefault(item.Category, ""));
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(item.ItemLevel > 0 ? item.ItemLevel.ToString() : "");
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(item.Gear ? item.EquipLevel.ToString() : "");
            ImGui.TableNextColumn();
            ImGui.TextColored(Grey, item.Patch);
        }
        ImGui.EndTable();
    }

    private void DrawMenu(ItemFacts item)
    {
        if (ImGui.MenuItem("Item info"))
            plugin.ShowItem(item.Id);
        if (item.Marketable && ImGui.MenuItem("Search Market Board"))
            plugin.ShowMarket(item.Id);
        // Into your own chat log, where the link can be clicked or copied on — nothing is sent to anyone.
        if (ImGui.MenuItem("Link in chat log"))
            Service.ChatGui.Print(new SeStringBuilder().AddItemLink(item.Id, false).Build());
        if (item.Gear && ImGui.MenuItem("Try on"))
            TryOn(item.Id);
        if (item.Gear && ImGui.MenuItem("Compare"))
            plugin.Compare(item.Id);
        if (plugin.Favorites.Available
            && ImGui.MenuItem(plugin.Favorites.Contains(item.Id) ? "Remove from favorites" : "Add to favorites"))
            plugin.Favorites.Toggle(item.Id);
        if (ImGui.MenuItem("Copy name"))
            ImGui.SetClipboardText(item.Name);
    }

    /// <summary>The game's fitting room, undyed, as the Item Search plugin opens it.</summary>
    internal static unsafe void TryOn(uint itemId) => AgentTryon.TryOn(0, itemId, 0, 0, 0, false);

    private static Catalogue Read()
    {
        // Not in the game's sheets: bundled community data (Data\README.md).
        var patches = ItemPatches.Parse(ItemBookLoader.ReadData("ItemPatch.csv"));
        var items = Service.DataManager.GetExcelSheet<Item>()
            .Where(i => !i.Name.IsEmpty)
            .Select(i => new ItemFacts(
                i.RowId, i.Name.ExtractText(), i.Icon, i.ItemUICategory.RowId, (int)i.LevelItem.RowId, i.LevelEquip, i.Rarity,
                i.ClassJobCategory.RowId, i.EquipSlotCategory.RowId > 0, i.CanBeHq, !i.IsUntradable,
                i.ItemSearchCategory.RowId > 0, i.Desynth > 0, i.DyeCount > 0, i.IsUnique, patches.PatchOf(i.RowId)))
            .ToList();
        var used = items.Select(i => i.Category).ToHashSet();
        var categories = Service.DataManager.GetExcelSheet<ItemUICategory>()
            .Where(c => used.Contains(c.RowId) && !c.Name.IsEmpty)
            .OrderBy(c => c.OrderMajor).ThenBy(c => c.OrderMinor)
            .Select(c => (Id: c.RowId, Name: c.Name.ExtractText()))
            .ToList();
        return new Catalogue(
            items,
            categories.Select(c => c.Id).Prepend(0u).ToArray(),
            categories.Select(c => c.Name).Prepend("All categories").ToArray(),
            categories.ToDictionary(c => c.Id, c => c.Name),
            items.Max(i => i.ItemLevel),
            items.Max(i => i.EquipLevel),
            patches.Patches.Reverse().Prepend("").ToArray(),
            patches.Patches.Reverse().Select(p => $"Patch {p}").Prepend("Any patch").ToArray());
    }
}
