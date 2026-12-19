using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Plutus.Capture;
using Plutus.Market;

namespace Plutus.Windows;

/// <summary>
/// The listing helper (plan §4.10): docked to the right of the game's price dialog (<c>RetainerSell</c>).
/// Shows recent sales, how often it sells and the cheapest listing for the dialog's item and quality, and offers
/// Split / Median / Undercut / Custom. A click writes the price into the game's price box (callback <c>2, price</c> —
/// what the game itself sends when you type). With "Confirm on click" it then presses Confirm (callback <c>0</c>), but only
/// after the dialog reads back that exact price for the same item. Only ever from the operator's click — no loop.
/// </summary>
internal sealed class SellPanel : PlutusWindow
{
    private const string Addon = "RetainerSell";
    private const int AtkIcon = 0, AtkPrice = 5, AtkQty = 8;
    private static readonly TimeSpan RefetchAfter = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan BoardFreshFor = TimeSpan.FromMinutes(5);

    private static Vector4 Grey => PlutusTheme.TextSecondary;
    private static Vector4 Good => PlutusTheme.StatusGreen;
    private static Vector4 Warn => PlutusTheme.StatusYellow;
    private static Vector4 Bad => PlutusTheme.StatusRed;

    private readonly Plugin _p;

    private SellDialog? _resolvedFor;
    private DialogItem? _item;

    private volatile UniversalisItem? _univ;
    private string _univStatus = "";
    private bool _fetching;

    private uint? _pending;
    private DateTime _pendingUtc;
    private volatile string? _confirmRefused;
    private volatile bool _vendorSelling;

    /// <summary>The bag menu's entry for a merchant sale through the open retainer (English client; the log lists what the menu held).</summary>
    private const string VendorSellEntry = "Have Retainer Sell Items";
    private int _custom;
    private int _qty, _heldQty;
    private int _lastFrame = -10;

    public SellPanel(Plugin plugin) : base("Plutus###PlutusSellPanel",
        ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoFocusOnAppearing
        | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoResize)
    {
        _p = plugin;
        IsOpen = true;
        RespectCloseHotkey = false;
        ShowCloseButton = false;
        PositionCondition = ImGuiCond.Always;
    }

    private static unsafe AtkUnitBase* Dialog()
    {
        var addon = Service.GameGui.GetAddonByName<AtkUnitBase>(Addon);
        return addon != null && addon->IsVisible && addon->IsReady ? addon : null;
    }

    private static unsafe bool DialogOpen() => Dialog() != null;

    private static unsafe int? LiveQty()
    {
        var addon = Dialog();
        return addon != null && addon->AtkValuesCount > AtkQty && addon->AtkValues[AtkQty].Int > 0 ? addon->AtkValues[AtkQty].Int : null;
    }

    public override bool DrawConditions() => Plugin.Config.ShowSellPanel && DialogOpen();

    public override unsafe void PreDraw()
    {
        // Dock to the dialog's right edge; follows it every frame.
        var addon = Dialog();
        if (addon == null || addon->RootNode == null)
            return;
        var width = addon->RootNode->Width * addon->Scale;
        Position = ImGuiHelpers.MainViewport.Pos + new Vector2(addon->X + width + 4, addon->Y);
    }

    public override void Draw()
    {
        // Not drawn last frame = a new dialog: start over even if it's the same item and slot as before
        // (e.g. the rest of a stack whose first 99 were just listed — the old qty stuck on 2026-11-21).
        var frame = ImGui.GetFrameCount();
        if (frame != _lastFrame + 1)
            _resolvedFor = null;
        _lastFrame = frame;

        if (!_p.Addons.LastDumps.TryGetValue(Addon, out var dump) || RetainerAddonParsers.ParseSellDialog(dump.Values) is not { } dialog)
        {
            ImGui.TextColored(Grey, "Reading the price dialog…");
            return;
        }

        // Re-identify when a different item is in the dialog (not on every price change).
        if (_resolvedFor is null || _resolvedFor.IconId != dialog.IconId || _resolvedFor.SourceCode != dialog.SourceCode
            || _resolvedFor.SourceSlot != dialog.SourceSlot || _resolvedFor.NameText != dialog.NameText)
        {
            _resolvedFor = dialog;
            _item = SellDialogItem.Resolve(dialog);
            _pending = null;
            _confirmRefused = null;
            _custom = 0;
            _qty = _heldQty = LiveQty() ?? dialog.Quantity; // the dump can still be the previous dialog's
            if (_item != null)
                _p.Log.Add("PANEL", $"Price dialog: {ItemInfo.Name(_item.ItemId)}{(_item.Hq ? " [HQ]" : "")} x{dialog.Quantity} ({_item.How})", _item);
        }

        if (_item is not { } item)
        {
            ImGui.TextColored(Warn, "Can't tell which item this is —");
            ImGui.TextColored(Warn, "no prices offered. (Logged as PANEL.)");
            return;
        }

        ImGui.TextUnformatted($"{ItemInfo.Name(item.ItemId)}{(item.Hq ? "  [HQ]" : "")}  x{dialog.Quantity}");

        var u = _univ;
        if (!_fetching && (u == null || u.ItemId != item.ItemId || DateTime.UtcNow - u.FetchedUtc > RefetchAfter))
            StartFetch(item.ItemId);
        if (u == null || u.ItemId != item.ItemId)
        {
            ImGui.TextColored(Grey, _fetching ? "Fetching Universalis…" : _univStatus);
            return;
        }

        var cfg = Plugin.Config;
        var fleet = _p.Retainers.KnownFleetRetainerNames(cfg);
        var own = _p.Retainers.Roster.FirstOrDefault(r => r.RetainerId == _p.Retainers.ActiveRetainerId)?.Name;
        var vendor = item.Hq ? ItemInfo.VendorPriceHqGuess(item.ItemId) : ItemInfo.VendorPriceNq(item.ItemId);
        var (listings, listingSource) = Listings(item.ItemId, u);
        var view = PriceMath.Build(listings, u.Sales, item.Hq, vendor, fleet.Contains, own, cfg.UndercutStepGil);
        var otherFleet = PriceMath.Lowest(listings, item.Hq, n => fleet.Contains(n) && !string.Equals(n, own, StringComparison.OrdinalIgnoreCase));
        var (week, last) = PriceMath.Pace(u.Sales, item.Hq, DateTimeOffset.UtcNow.ToUnixTimeSeconds());

        ImGui.TextColored(Grey, $"Vendor {vendor:N0} · floor {view.Floor:N0}");
        ImGui.Separator();

        ImGui.TextUnformatted($"Sold (last 10)  {(view.RecentSold is { } rs ? rs.ToString("N0") : "no sales")}");
        ImGui.TextColored(Grey, $"   {week} sales in 7 days · last {(last is { } l ? Ago(DateTimeOffset.FromUnixTimeSeconds(l).UtcDateTime) : "never")}");
        ImGui.TextUnformatted($"Lowest listing  {(view.LowestCompetitor is { } lc ? $"{lc.UnitPrice:N0} ({lc.RetainerName})" : "none")}");
        ImGui.TextColored(Grey, $"   {listingSource}");
        if (otherFleet is { } of)
            ImGui.TextColored(Warn, $"Fleet listing  {of.UnitPrice:N0} ({of.RetainerName}) — won't go under");

        ImGui.Separator();

        // How many to list: sent with the next price click (callback 3, qty — ECommons' AddonMaster.RetainerSell).
        // Adjust Price locks the quantity in the game, so no box there.
        if (dialog.IsAdjust)
        {
            _qty = dialog.Quantity;
            ImGui.TextColored(Grey, $"Qty {dialog.Quantity:N0} (fixed once listed)");
        }
        else
        {
            ImGui.SetNextItemWidth(110);
            if (ImGui.InputInt("##qty", ref _qty, 1))
                _qty = Math.Clamp(_qty, 1, Math.Max(1, _heldQty));
            ImGui.SameLine();
            ImGui.TextColored(Grey, $"qty of {_heldQty:N0}");
        }

        if (view.VendorIt)
        {
            ImGui.TextColored(Bad, $"VENDOR IT — market is at or below 2× vendor ({view.Floor:N0}).");
        }
        else
        {
            PriceButton("Split", view.SplitTarget, dialog);
            ImGui.SameLine();
            PriceButton("Median", view.MedianTarget, dialog);
            ImGui.SameLine();
            PriceButton("Undercut", view.UndercutTarget, dialog);
        }

        ImGui.SetNextItemWidth(110);
        ImGui.InputInt("##custom", ref _custom, 0);
        ImGui.SameLine();
        var custom = _custom > 0 ? (uint)_custom : 0;
        var refuse = custom == 0 ? "type a price"
            : custom <= view.Floor ? $"at/below 2× vendor ({view.Floor:N0})"
            : otherFleet is { } f && custom < f.UnitPrice ? $"under fleet listing {f.UnitPrice:N0}"
            : dialog.MaxUnitPrice > 0 && custom > dialog.MaxUnitPrice ? $"over the game's max {dialog.MaxUnitPrice:N0}"
            : null;
        using (ImRaii.Disabled(refuse != null))
            if (ImGui.Button("Set##custom"))
                Fill(custom, dialog);
        if (refuse != null && custom != 0)
            ImGui.TextColored(Warn, refuse);

        // Retainer sells the stack to a merchant (she keeps the gil): the bag item's "Have Retainer Sell Items" menu entry.
        // Free when the market says VENDOR IT; otherwise hold Ctrl, so a stray click can't dump a stack worth listing.
        if (item.Container is { } bag && SellDialogItem.IsPlayerBag(bag))
        {
            var armed = view.VendorIt || ImGui.GetIO().KeyCtrl;
            using (ImRaii.Disabled(!armed || _vendorSelling))
                if (ImGui.Button($"Retainer sells to vendor · {vendor * (uint)dialog.Quantity:N0} gil##vendor"))
                    _ = VendorSellAsync(item, bag, item.Slot);
            if (!view.VendorIt)
            {
                ImGui.SameLine();
                ImGui.TextColored(Grey, "hold Ctrl");
            }
        }

        var confirm = cfg.ConfirmFromPanel;
        if (ImGui.Checkbox("Confirm on click", ref confirm)) { cfg.ConfirmFromPanel = confirm; cfg.Save(); }

        DrawFillStatus();
    }

    private void PriceButton(string label, uint? target, SellDialog dialog)
    {
        var ok = target is { } t && (dialog.MaxUnitPrice == 0 || t <= dialog.MaxUnitPrice);
        using (ImRaii.Disabled(!ok))
            if (ImGui.Button(target is { } p ? $"{label} {p:N0}##{label}" : $"{label} —##{label}") && ok)
                Fill(target!.Value, dialog);
    }

    /// <summary>
    /// Write the price into the game's price box (the same callback the game sends when you type), then — with
    /// "Confirm on click" — press Confirm a couple of frames later, once the dialog holds that price.
    /// </summary>
    private void Fill(uint price, SellDialog dialog)
    {
        _pending = price;
        _pendingUtc = DateTime.UtcNow;
        _confirmRefused = null;
        _ = FillAsync(price, _qty, dialog, Plugin.Config.ConfirmFromPanel);
    }

    /// <summary>Quantity first (the game's price cap depends on it), then the price a frame later, then maybe Confirm.</summary>
    private async Task FillAsync(uint price, int qty, SellDialog dialog, bool confirm)
    {
        try
        {
            var was = await Service.Framework.RunOnTick(() => SendQtyIfChanged(qty));
            if (was is { } old)
                _p.Log.Add("PANEL", $"Quantity set to {qty:N0} (was {old:N0})");
            if (!await Service.Framework.RunOnTick(() => SendPrice(price), delayTicks: 1))
                return;
            _p.Log.Add("PANEL", $"Filled {price:N0} into the price box (was {dialog.UnitPrice:N0})");
            if (confirm)
                await Service.Framework.RunOnTick(() => ConfirmIfSet(price, qty, dialog), delayTicks: 2);
        }
        catch (Exception e)
        {
            _p.Log.Add("PANEL", $"Fill {price:N0} x{qty} failed: {e.Message}");
        }
    }

    /// <summary>The previous quantity when it had to be changed; null when it already matched (or no dialog).</summary>
    private static unsafe int? SendQtyIfChanged(int qty)
    {
        var addon = Dialog();
        if (addon == null || addon->AtkValuesCount <= AtkQty || addon->AtkValues[AtkQty].Int == qty)
            return null;
        var old = addon->AtkValues[AtkQty].Int;
        var values = stackalloc AtkValue[2];
        values[0].SetInt(3);
        values[1].SetInt(qty);
        addon->FireCallback(2, values, true);
        return old;
    }

    /// <summary>
    /// Close the price dialog, open the bag slot's right-click menu and pick "Have Retainer Sell Items" — the clicks the
    /// operator would make. The slot is re-checked for the same item and quality before the menu opens. Steps are a few
    /// frames apart (the menu needs a frame to build); any yes/no the game shows afterwards is left to the operator.
    /// </summary>
    private async Task VendorSellAsync(DialogItem item, FFXIVClientStructs.FFXIV.Client.Game.InventoryType bag, int slot)
    {
        _vendorSelling = true;
        var name = $"{ItemInfo.Name(item.ItemId)}{(item.Hq ? " [HQ]" : "")} ({bag}#{slot})";
        try
        {
            await Service.Framework.RunOnTick(CloseDialog);

            var opened = false;
            for (var i = 0; i < 20 && !opened; i++)
                opened = await Service.Framework.RunOnTick(() =>
                    SellDialogItem.StillHolds(bag, slot, item.ItemId, item.Hq) ? ItemContextMenu.Open(bag, slot) : throw new InvalidOperationException("the slot no longer holds it"),
                    delayTicks: 3);
            if (!opened)
            {
                _p.Log.Add("PANEL", $"Vendor sale of {name} stopped: the inventory window didn't open");
                return;
            }

            for (var i = 0; i < 30; i++)
            {
                var (click, seen) = await Service.Framework.RunOnTick(() => (ItemContextMenu.TryClick(VendorSellEntry, out var s), s), delayTicks: 2);
                if (click == ItemContextMenu.Click.NotReady)
                    continue;
                _p.Log.Add("PANEL", click == ItemContextMenu.Click.Clicked
                    ? $"Vendor sale: picked '{VendorSellEntry}' for {name}. Menu: {seen}"
                    : $"Vendor sale of {name} stopped: no enabled '{VendorSellEntry}' entry. Menu: {seen}");
                return;
            }
            _p.Log.Add("PANEL", $"Vendor sale of {name} stopped: the item menu never appeared");
        }
        catch (Exception e)
        {
            _p.Log.Add("PANEL", $"Vendor sale of {name} stopped: {e.Message}");
        }
        finally
        {
            _vendorSelling = false;
        }
    }

    private static unsafe void CloseDialog()
    {
        var addon = Dialog();
        if (addon != null)
            addon->Close(true);
    }

    /// <summary>Press Confirm only if the open dialog is still this item and reads back this exact quantity and price.</summary>
    private unsafe void ConfirmIfSet(uint price, int qty, SellDialog dialog)
    {
        var addon = Dialog();
        if (addon == null || addon->AtkValuesCount <= AtkQty)
        {
            _confirmRefused = "Not confirmed: the dialog closed.";
            return;
        }
        var v = addon->AtkValues;
        var refused = v[AtkIcon].Int != (int)dialog.IconId ? "the dialog changed item"
            : v[AtkQty].Int != qty ? $"the dialog's quantity is {v[AtkQty].Int:N0}, not {qty:N0}"
            : v[AtkPrice].Int != (int)price ? $"the dialog says {v[AtkPrice].Int:N0}, not {price:N0}"
            : null;
        if (refused != null)
        {
            _confirmRefused = $"Not confirmed: {refused}.";
            _p.Log.Add("PANEL", $"Confirm skipped for {price:N0}: {refused}");
            return;
        }

        var values = stackalloc AtkValue[1];
        values[0].SetInt(0);
        addon->FireCallback(1, values, true);
        _p.Log.Add("PANEL", $"Confirmed {price:N0} x{qty}");
    }

    private static unsafe bool SendPrice(uint price)
    {
        var addon = Dialog();
        if (addon == null)
            return false;
        var values = stackalloc AtkValue[2];
        values[0].SetInt(2);
        values[1].SetInt((int)price);
        addon->FireCallback(2, values, true);
        return true;
    }

    /// <summary>Read the game's own price value back: the fill only counts once the dialog holds it.</summary>
    private unsafe void DrawFillStatus()
    {
        if (_pending is not { } want)
            return;
        var addon = Dialog();
        var now = addon != null && addon->AtkValuesCount > AtkPrice ? addon->AtkValues[AtkPrice].Int : -1;
        if (_confirmRefused is { } why)
            ImGui.TextColored(Bad, $"{why} Check it and press Confirm yourself.");
        else if (now == want && Plugin.Config.ConfirmFromPanel)
            ImGui.TextColored(Grey, "Confirming…");
        else if (now == want)
            ImGui.TextColored(Good, $"Price set to {want:N0} — check it, then press Confirm.");
        else if (DateTime.UtcNow - _pendingUtc > TimeSpan.FromSeconds(2))
            ImGui.TextColored(Bad, $"The dialog still says {now:N0}, not {want:N0}. Type it in by hand.");
        else
            ImGui.TextColored(Grey, "Setting…");
    }

    /// <summary>Listings from the in-game board when you opened it in the last 5 minutes (exact), else Universalis.</summary>
    private (List<MarketListing>, string) Listings(uint itemId, UniversalisItem u)
    {
        if (_p.MarketBoard.Latest.TryGetValue(itemId, out var obs) && DateTime.UtcNow - obs.Utc < BoardFreshFor)
            return (obs.Listings.Select(l => new MarketListing(l.UnitPrice, l.Quantity, l.Hq, l.RetainerName, 0)).ToList(),
                $"from the market board, {Ago(obs.Utc)}");
        var upload = u.LastUploadUnixMs > 0 ? Ago(DateTimeOffset.FromUnixTimeMilliseconds(u.LastUploadUnixMs).UtcDateTime) : "?";
        return (u.Listings, $"from Universalis (uploaded {upload}) — Compare prices for exact");
    }

    private void StartFetch(uint itemId)
    {
        _fetching = true;
        var world = GameContext.HomeWorldName;
        Task.Run(async () =>
        {
            var (item, status) = await UniversalisClient.FetchAsync(world, itemId).ConfigureAwait(false);
            if (item != null)
                _univ = item;
            _univStatus = status;
            _fetching = false;
        });
    }

    private static string Ago(DateTime utc)
    {
        var age = DateTime.UtcNow - utc;
        return age.TotalMinutes < 1 ? "just now"
            : age.TotalHours < 1 ? $"{(int)age.TotalMinutes}m ago"
            : age.TotalDays < 1 ? $"{(int)age.TotalHours}h ago"
            : $"{(int)age.TotalDays}d ago";
    }
}
