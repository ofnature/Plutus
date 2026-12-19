using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Windowing;
using Dalamud.Utility;
using Lumina.Excel.Sheets;
using Plutus.Capture;
using Plutus.Market;
using Plutus.Storage;

namespace Plutus.Windows;

/// <summary>
/// One item: what it is, who holds it (every character's files), the home-world market per quality, where it comes
/// from and what it is used in (<see cref="ItemBook"/> — game sheets only). Opened from the item right-click menu
/// ("Item Info"), a Listings row, or '/plutus item &lt;name&gt;'. Item names inside the window open that item.
/// </summary>
internal sealed class ItemWindow : PlutusWindow
{
    private static Vector4 Grey => PlutusTheme.TextSecondary;
    private static Vector4 Good => PlutusTheme.StatusGreen;
    private static Vector4 Warn => PlutusTheme.Accent;

    private static readonly TimeSpan OwnedTtl = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan RefetchAfter = TimeSpan.FromMinutes(5);
    private const int MaxUsedInRows = 150, MaxGatherLines = 12, MaxVendorNames = 12, MaxDropNames = 20, MaxFromItems = 30, MaxShopOffers = 12, FromItemsOpenUpTo = 6;

    private readonly Plugin _p;
    private readonly Stack<uint> _back = new();
    private uint _itemId;

    private ItemBook? _book;

    private volatile UniversalisItem? _univ;
    private volatile string _univStatus = "";
    private volatile bool _fetching;

    private List<ItemLocation> _owned = [];
    private Dictionary<uint, int> _have = [];
    private uint _ownedFor;
    private DateTime _ownedUtc;

    public ItemWindow(Plugin plugin) : base("Plutus · Item###PlutusItem")
    {
        _p = plugin;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(420, 300), MaximumSize = new Vector2(2000, 4000) };
        Size = new Vector2(520, 700);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    public void Show(uint itemId, bool fromInside = false)
    {
        if (itemId == 0 || Service.DataManager.GetExcelSheet<Item>().GetRowOrDefault(itemId) == null)
            return;
        if (itemId != _itemId)
        {
            if (fromInside && _itemId != 0)
                _back.Push(_itemId);
            else if (!fromInside)
                _back.Clear();
            _itemId = itemId;
        }

        WindowName = $"Plutus · {ItemInfo.Name(itemId)}###PlutusItem";
        IsOpen = true;
        BringToFront();
    }

    public override void Draw()
    {
        if (Service.DataManager.GetExcelSheet<Item>().GetRowOrDefault(_itemId) is not { } item)
            return;

        _book = _p.Books.Get();
        DrawHeader(item);
        DrawOwned();
        DrawMarket(item);

        if (_book is not { } book)
        {
            ImGui.TextColored(Grey, _p.Books.Error is { } e ? $"Recipes and sources failed to load: {e}" : "Loading recipes and sources…");
            return;
        }
        RefreshOwned(book);
        DrawSources(item, book);
        DrawGives(book);
        DrawBuys(book);
        DrawUsedIn(book);
    }

    // ── Header ───────────────────────────────────────────────────────

    private void DrawHeader(Item item)
    {
        var icon = Service.Textures.GetFromGameIcon(new GameIconLookup(item.Icon)).GetWrapOrEmpty();
        ImGui.Image(icon.Handle, new Vector2(48, 48));
        var menu = ImGui.IsItemClicked(ImGuiMouseButton.Right);
        ImGui.SameLine();
        ImGui.BeginGroup();
        ImGui.TextUnformatted(item.Name.ExtractText());
        var category = item.ItemUICategory.ValueNullable?.Name.ExtractText() ?? "";
        ImGui.TextColored(Grey, $"{(category.Length > 0 ? $"{category} · " : "")}item level {item.LevelItem.RowId}"
                                + (item.LevelEquip > 1 ? $" · equip level {item.LevelEquip}" : ""));
        ImGui.TextColored(Grey, item.PriceLow == 0 ? "Vendors won't buy it"
            : $"Sells to a vendor for {item.PriceLow:N0} gil" + (item.CanBeHq ? $" (HQ {ItemInfo.VendorPriceHqGuess(item.RowId):N0})" : ""));
        ImGui.EndGroup();

        // Gear: right-click the icon or the name block → the game's fitting room, or the compare window.
        if (item.EquipSlotCategory.RowId > 0)
        {
            if (menu || ImGui.IsItemClicked(ImGuiMouseButton.Right))
                ImGui.OpenPopup("##header");
            if (ImGui.BeginPopup("##header"))
            {
                GearMenuEntries(item.RowId);
                ImGui.EndPopup();
            }
        }

        var description = item.Description.ExtractText();
        if (description.Length > 0)
            ImGui.TextWrapped(description);

        if (_back.Count > 0)
        {
            if (ImGui.SmallButton($"< {ItemInfo.Name(_back.Peek())}"))
            {
                _itemId = _back.Pop();
                WindowName = $"Plutus · {ItemInfo.Name(_itemId)}###PlutusItem";
                return;
            }
            ImGui.SameLine();
        }
        if (item.ItemSearchCategory.RowId != 0 && ImGui.SmallButton("Open in Universalis"))
            Util.OpenLink($"https://universalis.app/market/{item.RowId}");
        ImGui.Spacing();
    }

    // ── Owned ────────────────────────────────────────────────────────

    /// <summary>Locations of this item, and how many of each crafting ingredient we hold (not counting market listings).</summary>
    private void RefreshOwned(ItemBook? book)
    {
        if (_ownedFor == _itemId && DateTime.UtcNow - _ownedUtc < OwnedTtl && (book == null || _have.Count > 0 || book.CraftedBy(_itemId).Count == 0))
            return;

        var inventories = _p.Tooltip.Inventories().ToList();
        var listings = _p.Tooltip.Listings().ToList();
        _owned = ItemLocations.Find(_itemId, inventories, listings);
        _have = [];
        foreach (var id in book?.CraftedBy(_itemId).SelectMany(r => r.Ingredients).Select(i => i.ItemId).Distinct() ?? [])
            _have[id] = ItemLocations.Find(id, inventories, listings).Where(l => !IsListing(l)).Sum(l => l.Count.Total);
        _ownedFor = _itemId;
        _ownedUtc = DateTime.UtcNow;
    }

    private static bool IsListing(ItemLocation l) => l.UnitPrice != null || l.Place.EndsWith("market", StringComparison.Ordinal);

    private void DrawOwned()
    {
        RefreshOwned(_book);
        var total = _owned.Sum(l => l.Count.Total);
        if (!ImGui.CollapsingHeader($"Owned ({total:N0})###owned", ImGuiTreeNodeFlags.DefaultOpen))
            return;
        if (_owned.Count == 0)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, Grey);
            ImGui.TextWrapped("None on record. Saddlebag, retainers and the FC chest are learned when you open them.");
            ImGui.PopStyleColor();
            return;
        }
        if (!ImGui.BeginTable("##owned", 4, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp))
            return;
        ImGui.TableSetupColumn("Who", ImGuiTableColumnFlags.WidthStretch, 1.4f);
        ImGui.TableSetupColumn("Where", ImGuiTableColumnFlags.WidthStretch, 2f);
        ImGui.TableSetupColumn("Qty", ImGuiTableColumnFlags.WidthStretch, 1.2f);
        ImGui.TableSetupColumn("Seen", ImGuiTableColumnFlags.WidthFixed, 60);
        ImGui.TableHeadersRow();
        var now = DateTime.UtcNow;
        foreach (var l in _owned)
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(l.Owner);
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(l.Place);
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(Qty(l.Count) + (l.UnitPrice is { } p ? $" @ {p:N0}" : ""));
            ImGui.TableNextColumn();
            ImGui.TextColored(Grey, l.SeenUtc == default ? "" : Ago(l.SeenUtc, now));
        }
        ImGui.EndTable();
    }

    // ── Market ───────────────────────────────────────────────────────

    private void DrawMarket(Item item)
    {
        var world = GameContext.HomeWorldName;
        if (!ImGui.CollapsingHeader($"Market{(world.Length > 0 ? $" · {world}" : "")}###market", ImGuiTreeNodeFlags.DefaultOpen))
            return;
        if (item.ItemSearchCategory.RowId == 0)
        {
            ImGui.TextColored(Grey, "Can't be sold on the market board.");
            return;
        }

        var u = _univ;
        var current = u != null && u.ItemId == item.RowId && u.World == world;
        if (!_fetching && world.Length > 0 && (!current || DateTime.UtcNow - u!.FetchedUtc > RefetchAfter) && _univStatus != Failed(item.RowId))
            StartFetch(world, item.RowId);
        if (!current)
        {
            ImGui.TextColored(Grey, _fetching ? "Fetching Universalis…" : world.Length == 0 ? "Log in to see prices." : "Universalis didn't answer.");
            if (!_fetching && world.Length > 0 && ImGui.SmallButton("Retry"))
                StartFetch(world, item.RowId);
            return;
        }

        var fleet = _p.Retainers.KnownFleetRetainerNames(Plugin.Config);
        var now = DateTimeOffset.UtcNow;
        if (ImGui.BeginTable("##market", 6, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp))
        {
            ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, 26);
            ImGui.TableSetupColumn("Cheapest", ImGuiTableColumnFlags.WidthStretch, 2.4f);
            ImGui.TableSetupColumn("Listed", ImGuiTableColumnFlags.WidthStretch, 1.2f);
            ImGui.TableSetupColumn("Median sold", ImGuiTableColumnFlags.WidthStretch, 1.2f);
            ImGui.TableSetupColumn("Sold 7d", ImGuiTableColumnFlags.WidthFixed, 52);
            ImGui.TableSetupColumn("Last sold", ImGuiTableColumnFlags.WidthFixed, 64);
            ImGui.TableHeadersRow();
            foreach (var hq in item.CanBeHq ? new[] { false, true } : [false])
            {
                var mine = u!.Listings.Where(l => l.Hq == hq).ToList();
                var cheapest = PriceMath.Lowest(u.Listings, hq, _ => true);
                var (week, last) = PriceMath.Pace(u.Sales, hq, now.ToUnixTimeSeconds());

                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(hq ? "HQ" : "NQ");
                ImGui.TableNextColumn();
                if (cheapest is { } c)
                {
                    ImGui.TextUnformatted($"{c.UnitPrice:N0}");
                    ImGui.SameLine();
                    var ours = fleet.Contains(c.RetainerName);
                    ImGui.TextColored(ours ? Good : Grey, ours ? $"{c.RetainerName} (yours)" : c.RetainerName);
                }
                else
                    ImGui.TextColored(Grey, "none listed");
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(mine.Count == 0 ? "" : $"{mine.Sum(l => l.Quantity):N0} in {mine.Count}");
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(PriceMath.MedianSold(u.Sales, hq).Median is { } m ? m.ToString("N0") : "");
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(week.ToString("N0"));
                ImGui.TableNextColumn();
                ImGui.TextColored(Grey, last is { } t ? Ago(DateTimeOffset.FromUnixTimeSeconds(t).UtcDateTime, now.UtcDateTime) : "never");
            }
            ImGui.EndTable();
        }

        var upload = u!.LastUploadUnixMs > 0 ? Ago(DateTimeOffset.FromUnixTimeMilliseconds(u.LastUploadUnixMs).UtcDateTime, now.UtcDateTime) : "never";
        ImGui.TextColored(Grey, $"Universalis · uploaded {upload}{(u.Listings.Count >= 50 ? " · cheapest 50 listings" : "")}");
        ImGui.SameLine();
        // Read once: the click (and the fetch task) change _fetching, and Begin/EndDisabled must pair up
        // (ImGui assertion "DisabledStackSize > 0", 2026-12-14).
        var fetching = _fetching;
        if (fetching) ImGui.BeginDisabled();
        if (ImGui.SmallButton("Refresh"))
            StartFetch(world, item.RowId);
        if (fetching) ImGui.EndDisabled();
        ImGui.SameLine();
        if (ImGui.SmallButton("All listings"))
            _p.ShowMarket(item.RowId);
    }

    /// <summary>Status marker of a failed fetch for this item, so a failure isn't retried every frame.</summary>
    private static string Failed(uint itemId) => $"#{itemId} failed";

    private void StartFetch(string world, uint itemId)
    {
        _fetching = true;
        _univStatus = "";
        Task.Run(async () =>
        {
            var (item, status) = await UniversalisClient.FetchAsync(world, itemId).ConfigureAwait(false);
            if (item != null)
                _univ = item;
            else
                _p.Log.Add("ITEM", $"Universalis for {ItemInfo.Name(itemId)}: {status}");
            _univStatus = item != null ? status : Failed(itemId);
            _fetching = false;
        });
    }

    // ── Sources / uses ───────────────────────────────────────────────

    private void DrawSources(Item item, ItemBook book)
    {
        var recipes = book.CraftedBy(item.RowId);
        var gathered = book.Gathered(item.RowId);
        var vendors = book.Vendors(item.RowId);
        var drops = book.Drops(item.RowId);
        var fromItems = book.FromItems(item.RowId);
        var offers = book.BoughtWith(item.RowId);
        var count = recipes.Count + gathered.Count + (vendors.Count > 0 ? 1 : 0) + drops.Count + (fromItems.Count > 0 ? 1 : 0)
                    + (offers.Count > 0 ? 1 : 0);
        if (!ImGui.CollapsingHeader($"Sources ({count})###sources", ImGuiTreeNodeFlags.DefaultOpen))
            return;

        foreach (var r in recipes)
        {
            ImGui.TextColored(Warn, Crafter(r));
            ImGui.SameLine();
            ImGui.TextColored(Grey, $"makes {r.ResultAmount}");
            if (!ImGui.BeginTable($"##recipe{r.RecipeId}", 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp))
                continue;
            ImGui.TableSetupColumn("Ingredient", ImGuiTableColumnFlags.WidthStretch, 3f);
            ImGui.TableSetupColumn("Need", ImGuiTableColumnFlags.WidthFixed, 50);
            ImGui.TableSetupColumn("Have", ImGuiTableColumnFlags.WidthFixed, 70);
            ImGui.TableHeadersRow();
            foreach (var (id, amount) in r.Ingredients)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ItemLink(id, $"r{r.RecipeId}");
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(amount.ToString("N0"));
                ImGui.TableNextColumn();
                var have = _have.GetValueOrDefault(id);
                ImGui.TextColored(have >= amount ? Good : Grey, have.ToString("N0"));
            }
            ImGui.EndTable();
        }

        foreach (var g in gathered.Take(MaxGatherLines))
            ImGui.TextUnformatted($"{g.Kind} · level {g.Level}{Stars(g.Stars)}");
        if (gathered.Count > MaxGatherLines)
            ImGui.TextColored(Grey, $"…and {gathered.Count - MaxGatherLines} more places");

        if (vendors.Count > 0)
            ImGui.TextWrapped($"Sold for {item.PriceMid:N0} gil by {string.Join(", ", vendors.Take(MaxVendorNames))}"
                              + (vendors.Count > MaxVendorNames ? $" and {vendors.Count - MaxVendorNames} more" : ""));

        if (offers.Count > 0 && ImGui.BeginTable("##offers", 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp))
        {
            ImGui.TableSetupColumn("Currency shop price", ImGuiTableColumnFlags.WidthStretch, 3f);
            ImGui.TableSetupColumn("For", ImGuiTableColumnFlags.WidthFixed, 36);
            ImGui.TableSetupColumn("From", ImGuiTableColumnFlags.WidthStretch, 2.2f);
            ImGui.TableHeadersRow();
            var n = 0;
            foreach (var o in offers.OrderBy(o => o.Costs[0].Amount).Take(MaxShopOffers))
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                CostLink(o, $"o{n++}");
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(o.Gets.FirstOrDefault(g => g.ItemId == item.RowId).Amount.ToString("N0"));
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(o.Seller);
            }
            ImGui.EndTable();
            if (offers.Count > MaxShopOffers)
                ImGui.TextColored(Grey, $"…and {offers.Count - MaxShopOffers:N0} more offers (cheapest shown)");
        }

        foreach (var group in drops)
        {
            ImGui.TextColored(Warn, group.Label);
            ImGui.TextWrapped(string.Join(", ", group.Names.Take(MaxDropNames))
                              + (group.Names.Count > MaxDropNames ? $" and {group.Names.Count - MaxDropNames} more" : ""));
        }

        if (fromItems.Count > 0)
        {
            // Long for anything desynthesis gives: folded behind an arrow unless it is short.
            ImGui.PushStyleColor(ImGuiCol.Text, Warn);
            var open = ImGui.TreeNodeEx($"From other items ({fromItems.Count:N0})###fromitems",
                fromItems.Count <= FromItemsOpenUpTo ? ImGuiTreeNodeFlags.DefaultOpen : ImGuiTreeNodeFlags.None);
            ImGui.PopStyleColor();
            if (open)
            {
                YieldTable("##fromitems", "From", fromItems, MaxFromItems);
                ImGui.TreePop();
            }
        }

        ImGui.PushStyleColor(ImGuiCol.Text, Grey);
        ImGui.TextWrapped("Drops are community data (LuminaSupplemental) and can be incomplete. Not covered: currency shops with no named NPC.");
        ImGui.PopStyleColor();
    }

    /// <summary>What this item gives when opened, desynthesised or reduced (a lockbox's contents, with the odds).</summary>
    private void DrawGives(ItemBook book)
    {
        var gives = book.Gives(_itemId);
        if (gives.Count > 0 && ImGui.CollapsingHeader($"Gives ({gives.Count:N0})###gives", ImGuiTreeNodeFlags.DefaultOpen))
            YieldTable("##gives", "Item", gives, MaxUsedInRows);
    }

    /// <summary>What this item buys when it is the currency (tomestones, scrips, seals, tokens).</summary>
    private void DrawBuys(ItemBook book)
    {
        var buys = book.Buys(_itemId);
        if (buys.Count == 0 || !ImGui.CollapsingHeader($"Buys ({buys.Count:N0})###buys", buys.Count <= 20 ? ImGuiTreeNodeFlags.DefaultOpen : ImGuiTreeNodeFlags.None))
            return;
        if (!ImGui.BeginTable("##buys", 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp))
            return;
        ImGui.TableSetupColumn("Item", ImGuiTableColumnFlags.WidthStretch, 3f);
        ImGui.TableSetupColumn("Price", ImGuiTableColumnFlags.WidthStretch, 2.6f);
        ImGui.TableSetupColumn("From", ImGuiTableColumnFlags.WidthStretch, 2f);
        ImGui.TableHeadersRow();
        var n = 0;
        foreach (var o in buys.Take(MaxUsedInRows))
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            var (got, amount) = o.Gets[0];
            if (ImGui.Selectable($"{(amount > 1 ? $"{amount:N0} " : "")}{ItemInfo.Name(got)}{(o.Gets.Count > 1 ? $" +{o.Gets.Count - 1}" : "")}###b{n}"))
                Show(got, fromInside: true);
            TryOnMenu(got, $"b{n++}");
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(Costs(o));
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(o.Seller);
        }
        ImGui.EndTable();
        if (buys.Count > MaxUsedInRows)
            ImGui.TextColored(Grey, $"…and {buys.Count - MaxUsedInRows:N0} more");
    }

    private static string Costs(ShopOffer o) => string.Join(" + ", o.Costs.Select(c =>
        $"{(c.Amount > 0 ? $"{c.Amount:N0} " : "")}{(c.ItemId == ItemBook.CompanyCredits ? "company credits" : ItemInfo.Name(c.ItemId))}"));

    /// <summary>The offer's price; clicking opens the (first) currency item, which lists everything it buys.</summary>
    private void CostLink(ShopOffer o, string scope)
    {
        var currency = o.Costs[0].ItemId;
        if (currency == ItemBook.CompanyCredits)
            ImGui.TextUnformatted(Costs(o));
        else if (ImGui.Selectable($"{Costs(o)}###{scope}"))
            Show(currency, fromInside: true);
    }

    /// <summary>Most likely first; rows without a known chance last.</summary>
    private void YieldTable(string id, string itemHeader, IReadOnlyList<ItemYield> rows, int max)
    {
        if (!ImGui.BeginTable(id, 4, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp))
            return;
        ImGui.TableSetupColumn(itemHeader, ImGuiTableColumnFlags.WidthStretch, 3f);
        ImGui.TableSetupColumn("How", ImGuiTableColumnFlags.WidthStretch, 2f);
        ImGui.TableSetupColumn("Qty", ImGuiTableColumnFlags.WidthFixed, 46);
        ImGui.TableSetupColumn("Chance", ImGuiTableColumnFlags.WidthFixed, 58);
        ImGui.TableHeadersRow();
        var n = 0;
        foreach (var y in rows.OrderByDescending(y => y.Chance ?? -1).Take(max))
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ItemLink(y.OtherItemId, $"{id}{n++}");
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(DropTables.YieldKind(y.Kind));
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(y.Max <= 0 ? "" : y.Min == y.Max || y.Min <= 0 ? y.Max.ToString("N0") : $"{y.Min:N0}-{y.Max:N0}");
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(y.Chance is { } c ? $"{c:0.##}%" : "");
        }
        ImGui.EndTable();
        if (rows.Count > max)
            ImGui.TextColored(Grey, $"…and {rows.Count - max:N0} more (most likely shown)");
    }

    private void DrawUsedIn(ItemBook book)
    {
        var uses = book.UsedIn(_itemId);
        if (uses.Count == 0 || !ImGui.CollapsingHeader($"Used in ({uses.Count:N0})###usedin", uses.Count <= 20 ? ImGuiTreeNodeFlags.DefaultOpen : ImGuiTreeNodeFlags.None))
            return;
        if (!ImGui.BeginTable("##usedin", 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp))
            return;
        ImGui.TableSetupColumn("Makes", ImGuiTableColumnFlags.WidthStretch, 3f);
        ImGui.TableSetupColumn("By", ImGuiTableColumnFlags.WidthStretch, 2f);
        ImGui.TableSetupColumn("Takes", ImGuiTableColumnFlags.WidthFixed, 50);
        ImGui.TableHeadersRow();
        foreach (var r in uses.OrderBy(r => r.Level).ThenBy(r => r.Stars).Take(MaxUsedInRows))
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ItemLink(r.ResultId, $"u{r.RecipeId}");
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(Crafter(r));
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(r.Ingredients.FirstOrDefault(i => i.ItemId == _itemId).Amount.ToString("N0"));
        }
        ImGui.EndTable();
        if (uses.Count > MaxUsedInRows)
            ImGui.TextColored(Grey, $"…and {uses.Count - MaxUsedInRows:N0} more (lowest levels shown)");
    }

    /// <summary>An item name that opens that item in this window.</summary>
    private void ItemLink(uint itemId, string scope)
    {
        if (ImGui.Selectable($"{ItemInfo.Name(itemId)}###{scope}:{itemId}"))
            Show(itemId, fromInside: true);
        TryOnMenu(itemId, $"{scope}:{itemId}");
    }

    private void GearMenuEntries(uint itemId)
    {
        if (ImGui.MenuItem("Try on"))
            ItemSearchPanel.TryOn(itemId);
        if (ImGui.MenuItem("Compare"))
            _p.Compare(itemId);
    }

    /// <summary>Gear: right-click the item name just drawn → "Try on" (the game's fitting room) / "Compare".</summary>
    private void TryOnMenu(uint itemId, string id)
    {
        var popup = $"##try{id}";
        if (ImGui.IsItemClicked(ImGuiMouseButton.Right)
            && Service.DataManager.GetExcelSheet<Item>().GetRowOrDefault(itemId)?.EquipSlotCategory.RowId > 0)
            ImGui.OpenPopup(popup);
        if (!ImGui.BeginPopup(popup))
            return;
        GearMenuEntries(itemId);
        ImGui.EndPopup();
    }

    private static string Crafter(RecipeLine r) =>
        r.Crafter == ItemBook.CompanyWorkshop ? r.Crafter : $"{r.Crafter} · level {r.Level}{Stars(r.Stars)}";

    private static string Stars(int stars) => stars switch { 0 => "", 1 => " (1 star)", _ => $" ({stars} stars)" };

    private static string Qty(ItemCount c) => (c.Nq, c.Hq) switch
    {
        (_, 0) => $"{c.Nq:N0}",
        (0, _) => $"{c.Hq:N0} HQ",
        _ => $"{c.Nq:N0} + {c.Hq:N0} HQ",
    };

    internal static string Ago(DateTime utc, DateTime now)
    {
        var age = now - utc;
        return age.TotalMinutes < 1 ? "just now"
            : age.TotalHours < 1 ? $"{(int)age.TotalMinutes}m ago"
            : age.TotalDays < 1 ? $"{(int)age.TotalHours}h ago"
            : $"{(int)age.TotalDays}d ago";
    }
}
