using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Bindings.ImPlot;
using Dalamud.Interface;
using Dalamud.Interface.Components;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Utility;
using Dalamud.Utility;
using Lumina.Excel.Sheets;
using Plutus.Capture;
using Plutus.Market;

namespace Plutus.Windows;

/// <summary>
/// The market board for one item, from anywhere: every listing and the recent sales Universalis has, on the home
/// world or the whole data centre. Read-only — nothing is bought or listed from here. A section of
/// <see cref="MainWindow"/>, opened from the item right-click menu ("Search Market Board"), the item window, or
/// '/plutus market [name]'. Left pane: a search box
/// (any marketable item by part of its name) over this character's favorites and the market board's own category
/// list. Right pane: Market Data (listings + recent sales) and Charts (those sales over time).
/// </summary>
internal sealed class MarketPanel
{
    private static Vector4 Grey => PlutusTheme.TextSecondary;
    private static Vector4 Good => PlutusTheme.StatusGreen;
    private static Vector4 Warn => PlutusTheme.Accent;

    private static readonly TimeSpan RefetchAfter = TimeSpan.FromMinutes(5);
    private const int MaxListings = 100, MaxResults = 60, MinSearchLength = 2;

    private const float BrowseWidth = 230;

    /// <summary>Group = ItemSearchCategory.Category (1 arms and tools, 2 armour, 3 items, 4 housing); JobCategory =
    /// the item's ClassJobCategory row (0 = not gear).</summary>
    private sealed record Entry(uint Id, string Name, uint Icon, int Group = 0, int EquipLevel = 0, uint JobCategory = 0);

    private static readonly string[] Groups = ["All categories", "Arms & tools", "Armor & accessories", "Items", "Housing"];

    /// <summary>The market board's categories in its own order (ItemSearchCategory: Category 1 arms/tools, 2 armour,
    /// 3 items, 4 housing, then Order), each with its items, highest item level first. Read once from the sheets.</summary>
    private static List<(string Name, List<Entry> Items)>? _categories;
    private static List<Entry>? _marketable;
    private static HashSet<uint> _marketableIds = [];
    private static int _levelCap = 100;

    private readonly Plugin _p;
    private uint _itemId;

    private bool _dataCentre;
    private int _quality; // 0 both, 1 NQ, 2 HQ

    private string _search = "";
    private string _searchedFor = "";
    private List<Entry> _results = [];
    private bool _focusSearch;

    // Advanced search: the first four narrow the item list, the last one the listings.
    private int _group;
    private int _job;
    private int _minLevel = 1;
    private int _maxLevel = _levelCap;
    private int _minQuantity = 1;
    private HashSet<uint>? _jobCategories;
    private List<(string Name, List<Entry> Items)>? _shown;
    private List<Entry> _shownItems = [];

    private volatile UniversalisItem? _data;
    private volatile string _failed = "";
    private volatile bool _fetching;

    public MarketPanel(Plugin plugin)
    {
        _p = plugin;
    }

    public void Show(uint itemId)
    {
        if (itemId == 0 || Service.DataManager.GetExcelSheet<Item>().GetRowOrDefault(itemId) == null)
            return;
        if (itemId != _itemId)
            _quality = 0;
        _itemId = itemId;
    }

    /// <summary>Put the cursor in the search box; with text, show its matches.</summary>
    public void Search(string text = "")
    {
        _search = text.Trim();
        _focusSearch = true;
    }

    public void Draw()
    {
        _p.Favorites.Refresh();
        if (ImGui.BeginChild("##browse", new Vector2(BrowseWidth * ImGuiHelpers.GlobalScale, 0)))
            DrawBrowse();
        ImGui.EndChild();
        ImGui.SameLine();
        if (ImGui.BeginChild("##item"))
            DrawItem();
        ImGui.EndChild();
    }

    /// <summary>Left pane: the search box; under it the matches (2+ letters typed) or the category list.</summary>
    private void DrawBrowse()
    {
        if (_focusSearch)
        {
            ImGui.SetKeyboardFocusHere();
            _focusSearch = false;
        }
        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##search", "Search for item", ref _search, 64);
        var enter = ImGui.IsItemDeactivated() && (ImGui.IsKeyPressed(ImGuiKey.Enter) || ImGui.IsKeyPressed(ImGuiKey.KeypadEnter));

        if (_categories == null)
        {
            ReadCategories();
            _maxLevel = _levelCap;
        }
        DrawAdvanced();
        if (_shown == null)
        {
            _shown = !Filtering ? _categories! : _categories!
                .Select(c => (c.Name, Items: c.Items.Where(Passes).ToList()))
                .Where(c => c.Items.Count > 0)
                .ToList();
            _shownItems = !Filtering ? _marketable! : _shown.SelectMany(c => c.Items).ToList();
            _searchedFor = "";
        }
        var text = _search.Trim();
        if (text.Length < MinSearchLength)
        {
            if (ImGui.BeginChild("##categories"))
            {
                // The list is shared with the item search, which can star items the board doesn't sell.
                var favorites = _p.Favorites.ItemIds.Where(_marketableIds.Contains).ToList();
                if (ImGui.TreeNodeEx($"Favorites ({favorites.Count})###favorites", ImGuiTreeNodeFlags.DefaultOpen))
                {
                    if (favorites.Count == 0)
                        ImGui.TextColored(Grey, "Star an item to keep it here.");
                    foreach (var id in favorites)
                        ItemRow(new Entry(id, ItemInfo.Name(id), ItemInfo.Icon(id)));
                    ImGui.TreePop();
                }
                if (_shown.Count == 0)
                    ImGui.TextColored(Grey, "Nothing matches the advanced search.");
                foreach (var (name, items) in _shown)
                    if (ImGui.TreeNode(Filtering ? $"{name} ({items.Count})###c{name}" : $"{name}###c{name}"))
                    {
                        foreach (var entry in items)
                            ItemRow(entry);
                        ImGui.TreePop();
                    }
            }
            ImGui.EndChild();
            return;
        }

        if (text != _searchedFor)
        {
            _results = ItemSearch.Rank(_shownItems, i => i.Name, text, MaxResults);
            _searchedFor = text;
        }
        if (enter && _results.Count > 0)
            Show(_results[0].Id);

        ImGui.TextColored(Grey, _results.Count == 0 ? "No match."
            : _results.Count >= MaxResults ? $"First {MaxResults} — keep typing"
            : $"{_results.Count} matches · Enter = first");
        if (ImGui.BeginChild("##results"))
            foreach (var entry in _results)
                ItemRow(entry);
        ImGui.EndChild();
    }

    private bool Filtering => _group != 0 || _job != 0 || _minLevel > 1 || _maxLevel < _levelCap;

    private bool Passes(Entry e) =>
        (_group == 0 || e.Group == _group)
        && e.EquipLevel >= _minLevel && e.EquipLevel <= _maxLevel
        && (_jobCategories == null || _jobCategories.Contains(e.JobCategory));

    /// <summary>Category group, class, equip level range (item list) and minimum quantity (listings).</summary>
    private void DrawAdvanced()
    {
        var on = Filtering || _minQuantity > 1;
        if (!ImGui.CollapsingHeader(on ? "Advanced search (on)###advanced" : "Advanced search###advanced"))
            return;

        var changed = false;
        ImGui.SetNextItemWidth(-1);
        changed |= ImGui.Combo("##group", ref _group, Groups, Groups.Length);
        ImGui.SetNextItemWidth(-1);
        if (ImGui.Combo("##job", ref _job, JobGear.Names, JobGear.Names.Length))
        {
            changed = true;
            _jobCategories = JobGear.Categories(_job);
        }

        var width = 44 * ImGuiHelpers.GlobalScale;
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("Equip level");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(width);
        changed |= ImGui.InputInt("##minlevel", ref _minLevel, 0, 0);
        ImGui.SameLine();
        ImGui.TextUnformatted("to");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(width);
        changed |= ImGui.InputInt("##maxlevel", ref _maxLevel, 0, 0);
        _minLevel = Math.Clamp(_minLevel, 1, _levelCap);
        _maxLevel = Math.Clamp(_maxLevel, 1, _levelCap);

        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("Min qty per listing");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(width);
        ImGui.InputInt("##minqty", ref _minQuantity, 0, 0);
        _minQuantity = Math.Clamp(_minQuantity, 1, 9999);

        if (on && ImGui.SmallButton("Reset"))
        {
            (_group, _job, _minLevel, _maxLevel, _minQuantity, _jobCategories) = (0, 0, 1, _levelCap, 1, null);
            changed = true;
        }
        if (changed)
            _shown = null;
        ImGui.Separator();
    }

    private void ItemRow(Entry entry)
    {
        // Icons only for rows on screen: an open category can hold 1,700 items (Seafood).
        var size = new Vector2(ImGui.GetTextLineHeight());
        if (ImGui.IsRectVisible(size))
            ImGui.Image(Service.Textures.GetFromGameIcon(new GameIconLookup(entry.Icon)).GetWrapOrEmpty().Handle, size);
        else
            ImGui.Dummy(size);
        ImGui.SameLine();
        if (ImGui.Selectable($"{entry.Name}###i{entry.Id}", entry.Id == _itemId))
            Show(entry.Id);
    }

    private static void ReadCategories()
    {
        var groups = Service.DataManager.GetExcelSheet<ItemSearchCategory>().Where(c => c.Category > 0).ToList();
        var groupOf = groups.ToDictionary(c => c.RowId, c => (int)c.Category);
        var byCategory = Service.DataManager.GetExcelSheet<Item>()
            .Where(i => groupOf.ContainsKey(i.ItemSearchCategory.RowId) && !i.Name.IsEmpty)
            .GroupBy(i => i.ItemSearchCategory.RowId)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(i => i.LevelItem.RowId).ThenBy(i => i.Name.ExtractText(), StringComparer.OrdinalIgnoreCase)
                .Select(i => new Entry(i.RowId, i.Name.ExtractText(), i.Icon, groupOf[g.Key], i.LevelEquip, i.ClassJobCategory.RowId)).ToList());
        _categories = groups
            .Where(c => byCategory.ContainsKey(c.RowId))
            .OrderBy(c => c.Category).ThenBy(c => c.Order)
            .Select(c => (c.Name.ExtractText(), byCategory[c.RowId]))
            .ToList();
        _marketable = byCategory.Values.SelectMany(l => l).ToList();
        _marketableIds = _marketable.Select(e => e.Id).ToHashSet();
        _levelCap = _marketable.Max(e => e.EquipLevel);
    }

    /// <summary>Right pane: the picked item's listings and sales.</summary>
    private void DrawItem()
    {
        if (Service.DataManager.GetExcelSheet<Item>().GetRowOrDefault(_itemId) is not { } item)
        {
            ImGui.TextColored(Grey, "Search for an item or pick one from a category.");
            return;
        }

        var icon = Service.Textures.GetFromGameIcon(new GameIconLookup(item.Icon)).GetWrapOrEmpty();
        ImGui.Image(icon.Handle, new Vector2(32, 32));
        ImGui.SameLine();
        ImGui.BeginGroup();
        ImGui.TextUnformatted(item.Name.ExtractText());
        ImGui.TextColored(Grey, item.ItemUICategory.ValueNullable?.Name.ExtractText() ?? "");
        ImGui.EndGroup();
        if (_p.Favorites.Available)
        {
            var starred = _p.Favorites.Contains(_itemId);
            ImGui.SameLine(0, 16);
            ImGui.PushStyleColor(ImGuiCol.Text, starred ? Warn : Grey);
            var clicked = ImGuiComponents.IconButton(FontAwesomeIcon.Star);
            ImGui.PopStyleColor();
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(starred ? "Remove from favorites" : "Add to favorites");
            if (clicked)
                _p.Favorites.Toggle(_itemId);
        }

        if (item.ItemSearchCategory.RowId == 0)
        {
            ImGui.TextColored(Grey, "Can't be sold on the market board.");
            return;
        }
        var home = GameContext.HomeWorldName;
        if (home.Length == 0)
        {
            ImGui.TextColored(Grey, "Log in to see prices.");
            return;
        }

        var centre = GameContext.DataCentreName;
        if (ImGui.RadioButton(home, !_dataCentre))
            _dataCentre = false;
        if (centre.Length > 0)
        {
            ImGui.SameLine();
            if (ImGui.RadioButton($"{centre} (all worlds)", _dataCentre))
                _dataCentre = true;
        }
        if (item.CanBeHq)
        {
            ImGui.SameLine(0, 24);
            ImGui.RadioButton("All##quality", ref _quality, 0);
            ImGui.SameLine();
            ImGui.RadioButton("NQ##quality", ref _quality, 1);
            ImGui.SameLine();
            ImGui.RadioButton("HQ##quality", ref _quality, 2);
        }

        var scope = _dataCentre && centre.Length > 0 ? centre : home;
        var key = $"{scope}/{_itemId}";
        var d = _data;
        var current = d != null && d.ItemId == _itemId && d.World == scope;
        var fetching = _fetching; // read once: the fetch finishes on another thread
        if (!fetching && (!current || DateTime.UtcNow - d!.FetchedUtc > RefetchAfter) && _failed != key)
            StartFetch(scope, _itemId);

        if (fetching) ImGui.BeginDisabled();
        if (ImGui.SmallButton("Refresh"))
            StartFetch(scope, _itemId);
        if (fetching) ImGui.EndDisabled();
        ImGui.SameLine();
        if (ImGui.SmallButton("Item info"))
            _p.ShowItem(_itemId);
        ImGui.SameLine();
        if (ImGui.SmallButton("Open in Universalis"))
            Util.OpenLink($"https://universalis.app/market/{_itemId}");

        if (!current)
        {
            ImGui.TextColored(Grey, fetching || _failed != key ? "Fetching Universalis…" : "Universalis didn't answer.");
            return;
        }

        var now = DateTime.UtcNow;
        var upload = d!.LastUploadUnixMs > 0 ? ItemWindow.Ago(DateTimeOffset.FromUnixTimeMilliseconds(d.LastUploadUnixMs).UtcDateTime, now) : "never";
        ImGui.SameLine();
        ImGui.TextColored(Grey, $"· uploaded {upload}{(fetching ? " · refreshing…" : "")}");

        var sales = d.Sales.Where(s => _quality == 0 || s.Hq == (_quality == 2)).ToList();
        if (!ImGui.BeginTabBar("##tabs"))
            return;
        if (ImGui.BeginTabItem("Market Data"))
        {
            DrawMarketData(d, sales, home, scope != home, now);
            ImGui.EndTabItem();
        }
        if (ImGui.BeginTabItem("Charts"))
        {
            DrawCharts(sales);
            ImGui.EndTabItem();
        }
        ImGui.EndTabBar();
    }

    private void DrawMarketData(UniversalisItem d, List<MarketSale> sales, string home, bool worlds, DateTime now)
    {
        var listings = d.Listings.Where(Wanted).ToList();
        var line = ImGui.GetTextLineHeightWithSpacing();
        var room = ImGui.GetContentRegionAvail().Y - 2 * line;
        // No taller than its rows need (6 listings left a half-empty table, 2026-12-14); at most 60% when long.
        var rowHeight = ImGui.GetTextLineHeight() + 2 * ImGui.GetStyle().CellPadding.Y;
        var listingsHeight = Math.Min((listings.Count + 1) * rowHeight + 4, Math.Max(140, room * 0.6f));
        var salesHeight = Math.Max(100, room - listingsHeight - ImGui.GetStyle().ItemSpacing.Y);

        ImGui.TextColored(Warn, $"Listings ({listings.Count:N0}){(d.Listings.Count >= MaxListings ? $" · cheapest {MaxListings}" : "")}");
        ImGui.SameLine();
        // The price a seller typed — what an undercut is compared with. Buyers pay 5% on top (other plugins show that).
        ImGui.TextColored(Grey, $"· prices as listed, before the 5% buyer tax{(_minQuantity > 1 ? $" · qty {_minQuantity}+" : "")}");
        DrawListings(listings, home, worlds, now, listingsHeight);
        ImGui.TextColored(Warn, $"Recent sales ({sales.Count:N0})");
        DrawSales(sales, home, worlds, now, salesHeight);
    }

    /// <summary>The recent sales over time: each sale's unit price (NQ / HQ), and units sold per day. Local time.</summary>
    private static void DrawCharts(List<MarketSale> sales)
    {
        if (sales.Count == 0)
        {
            ImGui.TextColored(Grey, "No sales on record.");
            return;
        }
        if (ImPlot.GetCurrentContext().IsNull)
        {
            ImGui.TextColored(Grey, "Charts aren't available (no ImPlot context).");
            return;
        }

        // ImPlot's time axis is UTC unless the shared style says local: set for our plots only, then put back.
        var style = ImPlot.GetStyle();
        var wasLocal = style.UseLocalTime;
        style.UseLocalTime = true;

        var height = Math.Max(140, (ImGui.GetContentRegionAvail().Y - ImGui.GetStyle().ItemSpacing.Y) / 2);
        if (ImPlot.BeginPlot($"Price per unit · last {sales.Count} sales###price", new Vector2(-1, height)))
        {
            ImPlot.SetupAxis(ImAxis.X1, ImPlotAxisFlags.AutoFit);
            ImPlot.SetupAxis(ImAxis.Y1, "gil", ImPlotAxisFlags.AutoFit);
            ImPlot.SetupAxisScale(ImAxis.X1, ImPlotScale.Time);
            Scatter("NQ", sales.Where(s => !s.Hq).ToList());
            Scatter("HQ", sales.Where(s => s.Hq).ToList());
            ImPlot.EndPlot();
        }

        if (ImPlot.BeginPlot("Units sold per day###volume", new Vector2(-1, height)))
        {
            ImPlot.SetupAxis(ImAxis.X1, ImPlotAxisFlags.AutoFit);
            ImPlot.SetupAxis(ImAxis.Y1, "units", ImPlotAxisFlags.AutoFit);
            ImPlot.SetupAxisScale(ImAxis.X1, ImPlotScale.Time);
            var days = SalesChart.UnitsPerDay(sales, TimeZoneInfo.Local.GetUtcOffset(DateTime.UtcNow));
            // Bars sit on the middle of their day.
            var xs = days.Select(d => d.DayUnix + 43_200.0).ToArray();
            var ys = days.Select(d => (double)d.Units).ToArray();
            ImPlot.PlotBars("Sold", ref xs[0], ref ys[0], xs.Length, 86_400 * 0.8);
            ImPlot.EndPlot();
        }

        style.UseLocalTime = wasLocal;
    }

    private static void Scatter(string label, List<MarketSale> sales)
    {
        if (sales.Count == 0)
            return;
        var xs = sales.Select(s => (double)s.Unix).ToArray();
        var ys = sales.Select(s => (double)s.UnitPrice).ToArray();
        ImPlot.PlotScatter(label, ref xs[0], ref ys[0], xs.Length);
    }

    private bool Wanted(MarketListing l) => (_quality == 0 || l.Hq == (_quality == 2)) && l.Quantity >= _minQuantity;

    private void DrawListings(List<MarketListing> listings, string home, bool worlds, DateTime now, float height)
    {
        const ImGuiTableFlags flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY | ImGuiTableFlags.SizingStretchProp;
        if (!ImGui.BeginTable("##listings", worlds ? 7 : 6, flags, new Vector2(0, height)))
            return;
        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, 26);
        ImGui.TableSetupColumn("Price", ImGuiTableColumnFlags.WidthStretch, 1.3f);
        ImGui.TableSetupColumn("Qty", ImGuiTableColumnFlags.WidthFixed, 44);
        ImGui.TableSetupColumn("Total", ImGuiTableColumnFlags.WidthStretch, 1.4f);
        ImGui.TableSetupColumn("Retainer", ImGuiTableColumnFlags.WidthStretch, 2.2f);
        if (worlds)
            ImGui.TableSetupColumn("World", ImGuiTableColumnFlags.WidthStretch, 1.5f);
        ImGui.TableSetupColumn("Checked", ImGuiTableColumnFlags.WidthFixed, 64);
        ImGui.TableHeadersRow();

        var fleet = _p.Retainers.KnownFleetRetainerNames(Plugin.Config);
        foreach (var l in listings)
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(l.Hq ? "HQ" : "");
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(l.UnitPrice.ToString("N0"));
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(l.Quantity.ToString("N0"));
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(((long)l.UnitPrice * l.Quantity).ToString("N0"));
            ImGui.TableNextColumn();
            // A retainer name is only ours on the home world: other worlds can have the same name.
            var ours = fleet.Contains(l.RetainerName) && (l.World.Length == 0 || l.World == home);
            if (ours)
                ImGui.TextColored(Good, $"{l.RetainerName} (yours)");
            else
                ImGui.TextUnformatted(l.RetainerName);
            if (worlds)
            {
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(l.World);
            }
            ImGui.TableNextColumn();
            ImGui.TextColored(Grey, l.ReviewUnix > 0 ? ItemWindow.Ago(DateTimeOffset.FromUnixTimeSeconds(l.ReviewUnix).UtcDateTime, now) : "");
        }
        ImGui.EndTable();
    }

    private static void DrawSales(List<MarketSale> sales, string home, bool worlds, DateTime now, float height)
    {
        // Universalis keeps the buyer's name only, not their home world (reply fields checked 2026-12-14). The world
        // shown is the board the sale happened on — on a home-world read that is the home world for every row.
        var board = $" {(char)Dalamud.Game.Text.SeIconChar.CrossWorld}{home}";
        const ImGuiTableFlags flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY | ImGuiTableFlags.SizingStretchProp;
        if (!ImGui.BeginTable("##sales", worlds ? 7 : 6, flags, new Vector2(0, height)))
            return;
        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, 26);
        ImGui.TableSetupColumn("Price", ImGuiTableColumnFlags.WidthStretch, 1.3f);
        ImGui.TableSetupColumn("Qty", ImGuiTableColumnFlags.WidthFixed, 44);
        ImGui.TableSetupColumn("Total", ImGuiTableColumnFlags.WidthStretch, 1.4f);
        if (worlds)
            ImGui.TableSetupColumn("World", ImGuiTableColumnFlags.WidthStretch, 1.5f);
        ImGui.TableSetupColumn("Buyer", ImGuiTableColumnFlags.WidthStretch, 2.2f);
        ImGui.TableSetupColumn("Date", ImGuiTableColumnFlags.WidthFixed, 132);
        ImGui.TableHeadersRow();

        foreach (var s in sales)
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(s.Hq ? "HQ" : "");
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(s.UnitPrice.ToString("N0"));
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(s.Quantity.ToString("N0"));
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(((long)s.UnitPrice * s.Quantity).ToString("N0"));
            if (worlds)
            {
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(s.World);
            }
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(worlds || s.Buyer.Length == 0 ? s.Buyer : s.Buyer + board);
            ImGui.TableNextColumn();
            // Local time in the PC's own date format; the age on hover.
            var sold = DateTimeOffset.FromUnixTimeSeconds(s.Unix);
            ImGui.TextColored(Grey, sold.LocalDateTime.ToString("g"));
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(ItemWindow.Ago(sold.UtcDateTime, now));
        }
        ImGui.EndTable();
    }

    private void StartFetch(string scope, uint itemId)
    {
        _fetching = true;
        _failed = "";
        Task.Run(async () =>
        {
            var (item, status) = await UniversalisClient.FetchAsync(scope, itemId, MaxListings).ConfigureAwait(false);
            if (item != null)
                _data = item;
            else
            {
                _failed = $"{scope}/{itemId}";
                _p.Log.Add("MARKET", $"Universalis for {ItemInfo.Name(itemId)} on {scope}: {status}");
            }
            _fetching = false;
        });
    }
}
