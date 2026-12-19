using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using Dalamud.Bindings.ImGui;
using Plutus.Capture;
using Plutus.Debug;
using Plutus.Market;
using Plutus.Storage;

namespace Plutus.Windows;

/// <summary>
/// Phase 0/1 debug section of <see cref="MainWindow"/>. Tabs:
///  Status · Retainers · Listings · Sales · Market · Fleet · Addons · Events
/// Everything shown here is also in the JSONL log (Status tab → Open log folder).
/// </summary>
internal sealed class DebugPanel
{
    private static Vector4 Grey => PlutusTheme.TextSecondary;
    private static Vector4 Good => PlutusTheme.StatusGreen;
    private static Vector4 Warn => PlutusTheme.StatusYellow;
    private static Vector4 Bad => PlutusTheme.StatusRed;

    private readonly Plugin _p;

    // Market tab
    private int _itemId;
    private bool _followHover = true;
    private bool _marketHq;
    private volatile UniversalisItem? _univ;
    private string _univStatus = "";
    private bool _fetching;

    // Addons tab
    private string _addonName = "RetainerSellList";
    private string _selectedDump = "";

    // Events tab
    private string _eventFilter = "";
    private bool _newestFirst = true;

    public DebugPanel(Plugin plugin) => _p = plugin;

    public void Draw()
    {
        if (!ImGui.BeginTabBar("##plutus-tabs"))
            return;

        Tab("Status", DrawStatus);
        Tab("Retainers", DrawRetainers);
        Tab("Listings", DrawListings);
        Tab("Sales", DrawSales);
        Tab("Market", DrawMarket);
        Tab("Fleet", DrawFleet);
        Tab("Addons", DrawAddons);
        Tab("Events", DrawEvents);

        ImGui.EndTabBar();
    }

    private static void Tab(string label, Action body)
    {
        if (!ImGui.BeginTabItem(label))
            return;
        try { body(); }
        catch (Exception ex) { ImGui.TextColored(Bad, $"draw error: {ex.Message}"); }
        ImGui.EndTabItem();
    }

    // ── Status ────────────────────────────────────────────────────────

    private void DrawStatus()
    {
        var cfg = Plugin.Config;
        ImGui.TextUnformatted($"Character: {(GameContext.Owner.Length > 0 ? GameContext.Owner : "(not logged in)")}   content id {GameContext.ContentId}");
        ImGui.TextUnformatted($"Home world: {GameContext.HomeWorldName} ({GameContext.HomeWorldId})");
        ImGui.TextColored(GameContext.AtSummoningBell ? Good : Grey,
            GameContext.AtSummoningBell ? "At a summoning bell" : "Not at a summoning bell");
        var active = _p.Retainers.Roster.FirstOrDefault(r => r.RetainerId == _p.Retainers.ActiveRetainerId);
        ImGui.TextUnformatted($"Active retainer: {active?.Name ?? "-"}");

        ImGui.Separator();
        var sniffBell = cfg.SniffAddonsAtBell;
        if (ImGui.Checkbox("Log addons opening/closing at the bell", ref sniffBell)) { cfg.SniffAddonsAtBell = sniffBell; cfg.Save(); }
        var sniffAll = cfg.SniffAddonsAlways;
        if (ImGui.Checkbox("Log addons everywhere (noisy)", ref sniffAll)) { cfg.SniffAddonsAlways = sniffAll; cfg.Save(); }
        var chat = cfg.LogMarketChatLines;
        if (ImGui.Checkbox("Log market/retainer chat lines", ref chat)) { cfg.LogMarketChatLines = chat; cfg.Save(); }
        var cb = cfg.LogAddonCallbacks;
        if (ImGui.Checkbox("Log addon callbacks (hook — for learning the sell/price-adjust clicks)", ref cb))
        {
            cfg.LogAddonCallbacks = cb;
            cfg.Save();
            _p.Addons.SetCallbackLogging(cb);
        }
        ImGui.SameLine();
        ImGui.TextColored(_p.Addons.CallbackLoggingActive ? Good : Grey, _p.Addons.CallbackLoggingActive ? "active" : "off");
        var open = cfg.OpenDebugOnLoad;
        if (ImGui.Checkbox("Open Plutus on this section when the plugin loads", ref open)) { cfg.OpenDebugOnLoad = open; cfg.Save(); }

        ImGui.Separator();
        ImGui.TextUnformatted($"Log file: {_p.Log.FilePath}");
        ImGui.TextUnformatted($"Events logged this session: {_p.Log.Total}");
        if (ImGui.Button("Open log folder"))
            OpenFolder(_p.Log.Directory);
        ImGui.SameLine();
        if (ImGui.Button("Open data folder"))
            OpenFolder(Service.PluginInterface.GetPluginConfigDirectory());
        ImGui.SameLine();
        if (ImGui.Button("Clear on-screen events"))
            _p.Log.Clear();
    }

    // ── Retainers ─────────────────────────────────────────────────────

    private void DrawRetainers()
    {
        if (ImGui.Button("Refresh roster"))
            _p.Retainers.RefreshRoster();
        ImGui.SameLine();
        ImGui.TextColored(Grey, "Readable anywhere after login. Market count drops when something sells.");

        if (!ImGui.BeginTable("##roster", 7, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.Resizable))
            return;
        foreach (var h in new[] { "#", "Name", "Town", "On market", "Market expires", "Lv", "Retainer id" })
            ImGui.TableSetupColumn(h);
        ImGui.TableHeadersRow();
        foreach (var r in _p.Retainers.Roster)
        {
            ImGui.TableNextRow();
            Cell(r.SortedIndex.ToString());
            Cell(r.Name, r.RetainerId == _p.Retainers.ActiveRetainerId ? Good : null);
            Cell(r.Town);
            Cell(r.MarketItemCount.ToString());
            Cell(r.MarketExpireUtc is { } e ? $"{e.ToLocalTime():g} ({Until(e)})" : "-");
            Cell(r.Level.ToString());
            Cell(r.RetainerId.ToString());
        }
        ImGui.EndTable();
    }

    // ── Listings ──────────────────────────────────────────────────────

    private void DrawListings()
    {
        ImGui.TextColored(Grey, "Captured when you open a retainer at the bell. Prices fill in when you view the item on the market board");
        ImGui.TextColored(Grey, "(the sell-list price columns get mapped from the Addons tab dumps in Phase 0).");
        var data = _p.Retainers.Listings;
        if (data.Retainers.Count == 0)
        {
            ImGui.TextUnformatted("Nothing captured yet. Go to a summoning bell and open a retainer.");
            return;
        }

        foreach (var snap in data.Retainers.Values.OrderBy(s => s.RetainerName))
        {
            var header = $"{snap.RetainerName} — {snap.Listings.Count} listings · captured {Ago(snap.CapturedUtc)}###ret{snap.RetainerId}";
            if (!ImGui.CollapsingHeader(header, ImGuiTreeNodeFlags.DefaultOpen))
                continue;

            if (!ImGui.BeginTable($"##lst{snap.RetainerId}", 7, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.Resizable))
                continue;
            foreach (var h in new[] { "Slot", "Item", "Q", "Qty", "Unit price", "Price source", "Listed" })
                ImGui.TableSetupColumn(h);
            ImGui.TableHeadersRow();
            foreach (var l in snap.Listings.OrderBy(l => l.Slot))
            {
                ImGui.TableNextRow();
                Cell(l.Slot.ToString());
                Cell(ItemInfo.Name(l.ItemId));
                Cell(l.Hq ? "HQ" : "NQ", l.Hq ? Warn : null);
                Cell(l.Quantity.ToString());
                Cell(l.UnitPrice?.ToString("N0") ?? "?", l.UnitPrice == null ? Grey : null);
                Cell(l.PriceSource);
                Cell(Ago(l.FirstSeenUtc));
                ImGui.SameLine();
                if (ImGui.SmallButton($"market##{snap.RetainerId}-{l.Slot}"))
                {
                    _itemId = (int)l.ItemId;
                    _marketHq = l.Hq;
                    _followHover = false;
                    StartFetch();
                }
            }
            ImGui.EndTable();
        }
    }

    // ── Sales ─────────────────────────────────────────────────────────

    private void DrawSales()
    {
        var sales = _p.Sales.Sales.Sales;
        var chatGil = sales.Where(s => s.Source == "chat").Sum(s => s.Gil);
        ImGui.TextUnformatted($"{sales.Count} records · {chatGil:N0} gil confirmed by sale messages");
        ImGui.TextColored(Grey, "chat = live sale message · inferred = gone between two bell visits with no sale message (sold offline, or expired)");

        if (!ImGui.BeginTable("##sales", 7, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.Resizable | ImGuiTableFlags.ScrollY))
            return;
        foreach (var h in new[] { "When", "Item", "Q", "Gil", "Market", "Retainer", "Source" })
            ImGui.TableSetupColumn(h);
        ImGui.TableHeadersRow();
        foreach (var s in sales.OrderByDescending(s => s.Utc).Take(500))
        {
            ImGui.TableNextRow();
            Cell(s.Utc.ToLocalTime().ToString("g"));
            Cell(s.ItemName);
            Cell(s.Hq ? "HQ" : "NQ", s.Hq ? Warn : null);
            Cell(s.Gil > 0 ? s.Gil.ToString("N0") : "?");
            Cell(s.Market);
            Cell(s.Retainer);
            Cell(s.Source, s.Source == "chat" ? Good : Warn);
            if (ImGui.IsItemHovered() && s.Raw.Length > 0)
                ImGui.SetTooltip(s.Raw);
        }
        ImGui.EndTable();
    }

    // ── Market ────────────────────────────────────────────────────────

    private void DrawMarket()
    {
        ImGui.Checkbox("Follow hovered item", ref _followHover);
        if (_followHover && _p.LastHoveredItemRaw != 0)
        {
            var raw = _p.LastHoveredItemRaw;
            var hq = raw >= 1_000_000 && raw < 2_000_000;
            var id = (int)(hq ? raw - 1_000_000 : raw % 500_000);
            if (id != _itemId || hq != _marketHq)
            {
                _itemId = id;
                _marketHq = hq;
            }
        }

        ImGui.SetNextItemWidth(120);
        ImGui.InputInt("Item id", ref _itemId);
        ImGui.SameLine();
        ImGui.Checkbox("HQ", ref _marketHq);
        ImGui.SameLine();
        if (ImGui.Button(_fetching ? "Fetching..." : "Fetch from Universalis") && !_fetching)
            StartFetch();
        ImGui.SameLine();
        ImGui.TextColored(Grey, _univStatus);

        if (_itemId <= 0)
            return;

        var itemId = (uint)_itemId;
        var nqVendor = ItemInfo.VendorPriceNq(itemId);
        ImGui.TextUnformatted($"{ItemInfo.Name(itemId)}  ·  vendor NQ {nqVendor:N0} (floor {PriceMath.Floor(nqVendor):N0})"
            + (ItemInfo.CanBeHq(itemId) ? $"  ·  vendor HQ ≈{ItemInfo.VendorPriceHqGuess(itemId):N0} (GUESS — check a merchant)" : "  ·  no HQ version"));

        var cfg = Plugin.Config;
        var fleet = _p.Retainers.KnownFleetRetainerNames(cfg);

        var u = _univ;
        if (u != null && u.ItemId == itemId)
        {
            ImGui.Separator();
            ImGui.TextUnformatted($"Universalis · {u.World} · fetched {Ago(u.FetchedUtc)} · last upload {(u.LastUploadUnixMs > 0 ? Ago(DateTimeOffset.FromUnixTimeMilliseconds(u.LastUploadUnixMs).UtcDateTime) : "?")}");

            var nq = PriceMath.Build(u.Listings, u.Sales, false, nqVendor, fleet.Contains, undercutStep: cfg.UndercutStepGil);
            var hqv = PriceMath.Build(u.Listings, u.Sales, true, ItemInfo.VendorPriceHqGuess(itemId), fleet.Contains, undercutStep: cfg.UndercutStepGil);
            if (ImGui.BeginTable("##qv", 3, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg))
            {
                ImGui.TableSetupColumn("");
                ImGui.TableSetupColumn(_marketHq ? "HQ (this)" : "HQ");
                ImGui.TableSetupColumn(_marketHq ? "NQ" : "NQ (this)");
                ImGui.TableHeadersRow();
                Row("Lowest (non-fleet)", Fmt(hqv.LowestCompetitor), Fmt(nq.LowestCompetitor));
                Row("Lowest fleet", Fmt(hqv.LowestFleet), Fmt(nq.LowestFleet));
                Row("Median sold", MedianText(hqv), MedianText(nq));
                Row("Floor (2× vendor)", hqv.Floor.ToString("N0"), nq.Floor.ToString("N0"));
                Row("Sold (last 10)", hqv.RecentSold?.ToString("N0") ?? "no sales", nq.RecentSold?.ToString("N0") ?? "no sales");
                Row("→ Split (1/3 up from sold)", TargetText(hqv.SplitTarget, hqv.VendorIt), TargetText(nq.SplitTarget, nq.VendorIt));
                Row("→ Apply median", TargetText(hqv.MedianTarget, hqv.VendorIt), TargetText(nq.MedianTarget, nq.VendorIt));
                Row("→ Undercut lowest", TargetText(hqv.UndercutTarget, hqv.VendorIt), TargetText(nq.UndercutTarget, nq.VendorIt));
                ImGui.EndTable();
            }

            ImGui.TextColored(Grey, "Listings (fleet rows green):");
            DrawListingTable("univ", u.Listings.Where(l => l.Hq == _marketHq).OrderBy(l => l.UnitPrice).Take(25)
                .Select(l => (l.UnitPrice, l.Quantity, l.Hq, l.RetainerName, fleet.Contains(l.RetainerName), Ago(DateTimeOffset.FromUnixTimeSeconds(l.ReviewUnix).UtcDateTime))));
        }

        if (_p.MarketBoard.Latest.TryGetValue(itemId, out var mb))
        {
            ImGui.Separator();
            ImGui.TextUnformatted($"In-game market board (ground truth) · seen {Ago(mb.Utc)} · {mb.Listings.Count} listings");
            DrawListingTable("mb", mb.Listings.Where(l => l.Hq == _marketHq).OrderBy(l => l.UnitPrice).Take(25)
                .Select(l => (l.UnitPrice, l.Quantity, l.Hq, l.RetainerName, l.Ours, "")));
        }
    }

    private void StartFetch()
    {
        if (_itemId <= 0) return;
        var world = GameContext.HomeWorldName;
        var id = (uint)_itemId;
        _fetching = true;
        _univStatus = "...";
        _ = Task.Run(async () =>
        {
            var (item, status) = await UniversalisClient.FetchAsync(world, id).ConfigureAwait(false);
            if (item != null) _univ = item;
            _univStatus = status;
            _fetching = false;
            _p.Log.Add("UNIV", $"{ItemInfo.Name(id)} @ {world}: {status}");
        });
    }

    private static void DrawListingTable(string id, IEnumerable<(uint Price, int Qty, bool Hq, string Retainer, bool Fleet, string Age)> rows)
    {
        if (!ImGui.BeginTable($"##ltab{id}", 5, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg))
            return;
        foreach (var h in new[] { "Unit", "Qty", "Q", "Retainer", "Reviewed" })
            ImGui.TableSetupColumn(h);
        ImGui.TableHeadersRow();
        foreach (var r in rows)
        {
            ImGui.TableNextRow();
            var c = r.Fleet ? Good : (Vector4?)null;
            Cell(r.Price.ToString("N0"), c);
            Cell(r.Qty.ToString(), c);
            Cell(r.Hq ? "HQ" : "NQ", c);
            Cell(r.Retainer, c);
            Cell(r.Age, c);
        }
        ImGui.EndTable();
    }

    private static string Fmt(MarketListing? l) => l is { } x ? $"{x.UnitPrice:N0} ({x.RetainerName})" : "-";
    private static string MedianText(QualityView v) => v.MedianSold is { } m ? $"{m:N0} ({v.SalesUsed} sales)" : "no sales";
    private static string TargetText(uint? t, bool vendorIt) => vendorIt ? "VENDOR IT" : t?.ToString("N0") ?? "-";

    private static void Row(string label, string hq, string nq)
    {
        ImGui.TableNextRow();
        Cell(label, Grey);
        Cell(hq, hq == "VENDOR IT" ? Bad : null);
        Cell(nq, nq == "VENDOR IT" ? Bad : null);
    }

    // ── Addons ────────────────────────────────────────────────────────

    private void DrawAddons()
    {
        ImGui.SetNextItemWidth(220);
        ImGui.InputText("Addon name", ref _addonName, 64);
        ImGui.SameLine();
        if (ImGui.Button("Dump now"))
        {
            var d = _p.Addons.Dump(_addonName.Trim(), "manual");
            if (d != null) _selectedDump = d.Name;
        }

        ImGui.TextColored(Grey, "Auto-dumped on open/refresh: " + string.Join(", ", AddonProbe.AutoDumpAddons));
        ImGui.TextColored(Grey, "Recently opened at the bell (click to dump):");
        foreach (var name in _p.Addons.OpenClose.Where(o => o.Event == "open").Select(o => o.Name).Reverse().Distinct().Take(16))
        {
            ImGui.SameLine();
            if (ImGui.SmallButton(name))
            {
                _addonName = name;
                var d = _p.Addons.Dump(name, "manual");
                if (d != null) _selectedDump = d.Name;
            }
        }
        ImGui.NewLine();

        ImGui.Separator();
        foreach (var name in _p.Addons.LastDumps.Keys.OrderBy(k => k))
        {
            if (ImGui.SmallButton(_selectedDump == name ? $"[{name}]##dumpsel" : $"{name}##dumpsel"))
                _selectedDump = name;
            ImGui.SameLine();
        }
        ImGui.NewLine();

        if (!_p.Addons.LastDumps.TryGetValue(_selectedDump, out var dump))
            return;

        ImGui.TextUnformatted($"{dump.Name} · {dump.Reason} · {Ago(dump.Utc)} · {dump.Values.Count} values · {dump.Texts.Count} text nodes");
        ImGui.SameLine();
        if (ImGui.SmallButton("Copy as JSON"))
            ImGui.SetClipboardText(JsonSerializer.Serialize(new { dump.Name, dump.Reason, dump.Utc, dump.Values, dump.Texts }));

        var avail = ImGui.GetContentRegionAvail();
        if (ImGui.BeginChild("##vals", new Vector2(avail.X * 0.45f, avail.Y), true))
        {
            foreach (var v in dump.Values.Where(v => v.Value.Length > 0))
                ImGui.TextUnformatted($"[{v.Index}] {v.Type}: {v.Value}");
        }
        ImGui.EndChild();
        ImGui.SameLine();
        if (ImGui.BeginChild("##texts", new Vector2(0, avail.Y), true))
        {
            foreach (var t in dump.Texts)
                ImGui.TextColored(t.Visible ? new Vector4(1, 1, 1, 1) : Grey, $"{t.Path}: {t.Text}");
        }
        ImGui.EndChild();
    }

    // ── Fleet ─────────────────────────────────────────────────────────

    private void DrawFleet()
    {
        var f = _p.Fleet;
        ImGui.TextColored(f.DaedalusPresent && Plugin.Config.FleetRelay ? Good : Warn, $"Relay: {f.Status}");
        ImGui.TextUnformatted($"Queued {f.Queued} · dropped {f.Dropped} · unfinished chunk sets {f.OpenAssemblies} · "
                              + $"last announce {Ago(f.LastAnnounceUtc)} ({f.LastAnnounceMessages} messages)");
        if (ImGui.SmallButton("Announce now"))
            f.AnnounceNow();
        ImGui.SameLine();
        if (ImGui.SmallButton("Say hello (everyone re-announces)"))
            f.SayHello();

        ImGui.Separator();
        ImGui.TextColored(Grey, $"Messages (wire size = the datagram Daedalus sends; limit {Fleet.FleetPayloads.MaxWireBytes} bytes)");
        if (ImGui.BeginTable("##fleetstats", 7, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingFixedFit))
        {
            foreach (var h in new[] { "Channel", "In", "Out", "Bad", "Last bytes", "Max bytes", "Last" })
                ImGui.TableSetupColumn(h);
            ImGui.TableHeadersRow();
            foreach (var (channel, s) in f.Stats)
            {
                ImGui.TableNextRow();
                Cell(channel);
                Cell(s.In.ToString());
                Cell(s.Out.ToString());
                Cell(s.Bad.ToString(), s.Bad > 0 ? Bad : null);
                Cell(s.LastWireBytes.ToString());
                Cell(s.MaxWireBytes.ToString(), s.MaxWireBytes > Fleet.FleetPayloads.MaxWireBytes ? Bad : null);
                Cell(Ago(s.LastUtc));
            }
            ImGui.EndTable();
        }

        ImGui.Separator();
        ImGui.TextColored(Grey, $"Daedalus LAN roster ({f.Roster.Count})");
        foreach (var r in f.Roster)
            ImGui.TextColored(r.Online ? Good : Grey,
                $"{r.Name}@{r.World} · machine {(r.Machine.Length > 8 ? r.Machine[..8] : r.Machine)}{(r.Online ? "" : " · offline")}");

        ImGui.Separator();
        var chars = f.Characters;
        ImGui.TextColored(Grey, $"Heard over the LAN ({chars.Count}; saved in fleet\\listings-{{cid}}.json)");
        foreach (var c in chars.OrderBy(c => c.Owner, StringComparer.Ordinal))
            ImGui.TextUnformatted($"{c.Owner} · {c.Retainers.Count} retainers · {c.Retainers.Values.Sum(r => r.Listings.Count)} listings · "
                                 + $"heard {Ago(c.ReceivedUtc ?? default)}");
    }

    // ── Events ────────────────────────────────────────────────────────

    private void DrawEvents()
    {
        ImGui.SetNextItemWidth(260);
        ImGui.InputText("Filter (kind or text)", ref _eventFilter, 128);
        ImGui.SameLine();
        ImGui.Checkbox("Newest first", ref _newestFirst);
        ImGui.SameLine();
        if (ImGui.SmallButton("Copy visible"))
            ImGui.SetClipboardText(string.Join("\n", Filtered().Select(e => $"{e.Utc.ToLocalTime():HH:mm:ss} [{e.Kind}] {e.Text}{(e.DataJson != null ? " " + e.DataJson : "")}")));

        if (!ImGui.BeginChild("##events", Vector2.Zero, true))
        {
            ImGui.EndChild();
            return;
        }
        foreach (var e in Filtered())
        {
            ImGui.TextColored(KindColor(e.Kind), $"{e.Utc.ToLocalTime():HH:mm:ss} [{e.Kind}]");
            ImGui.SameLine();
            ImGui.TextWrapped(e.Text);
            if (e.DataJson != null && ImGui.IsItemHovered())
                ImGui.SetTooltip(e.DataJson.Length > 1500 ? e.DataJson[..1500] + "…" : e.DataJson);
        }
        ImGui.EndChild();
    }

    private IEnumerable<DebugEvent> Filtered()
    {
        IEnumerable<DebugEvent> all = _p.Log.Snapshot();
        if (_eventFilter.Length > 0)
            all = all.Where(e => e.Kind.Contains(_eventFilter, StringComparison.OrdinalIgnoreCase)
                              || e.Text.Contains(_eventFilter, StringComparison.OrdinalIgnoreCase));
        if (_newestFirst)
            all = all.Reverse();
        return all.Take(800);
    }

    private static Vector4 KindColor(string kind) => kind switch
    {
        "SALE" => Good,
        "GONE" or "LISTING-" => Warn,
        "LISTING+" or "LISTING~" or "SNAPSHOT" => new Vector4(0.55f, 0.75f, 1f, 1f),
        "ERROR" => Bad,
        _ => Grey,
    };

    // ── helpers ───────────────────────────────────────────────────────

    private static void Cell(string text, Vector4? color = null)
    {
        ImGui.TableNextColumn();
        if (color is { } c) ImGui.TextColored(c, text);
        else ImGui.TextUnformatted(text);
    }

    private static string Ago(DateTime utc)
    {
        if (utc == default) return "-";
        var d = DateTime.UtcNow - utc;
        if (d.TotalSeconds < 60) return $"{(int)d.TotalSeconds}s ago";
        if (d.TotalMinutes < 60) return $"{(int)d.TotalMinutes}m ago";
        if (d.TotalHours < 48) return $"{(int)d.TotalHours}h ago";
        return $"{(int)d.TotalDays}d ago";
    }

    private static string Until(DateTime utc)
    {
        var d = utc - DateTime.UtcNow;
        if (d.TotalSeconds <= 0) return "expired";
        return d.TotalHours >= 24 ? $"{(int)d.TotalDays}d {d.Hours}h" : $"{(int)d.TotalHours}h {d.Minutes}m";
    }

    private static void OpenFolder(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception ex) { Service.Log.Warning(ex, "Plutus: open folder failed"); }
    }
}
