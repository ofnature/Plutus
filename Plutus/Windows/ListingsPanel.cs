using System.Numerics;
using Dalamud.Bindings.ImGui;
using Plutus.Capture;
using Plutus.Market;
using Plutus.Storage;

namespace Plutus.Windows;

/// <summary>
/// Every listing on every character of this install, grouped character → retainer (plan §4.7), against the
/// latest Universalis read from <see cref="Alerts.UndercutWatcher"/>. Numbers are for the listing's own quality.
/// A section of <see cref="MainWindow"/>.
/// </summary>
internal sealed class ListingsPanel
{
    private static Vector4 Grey => PlutusTheme.TextSecondary;
    private static Vector4 Good => PlutusTheme.StatusGreen;
    private static Vector4 Warn => PlutusTheme.Accent;
    private static Vector4 Bad => PlutusTheme.StatusRed;

    private readonly Plugin _p;
    private bool _onlyProblems;

    public ListingsPanel(Plugin plugin) => _p = plugin;

    public void Draw()
    {
        var cfg = Plugin.Config;
        var watcher = _p.Undercut;
        var fleet = _p.Retainers.KnownFleetRetainerNames(cfg);
        var now = DateTime.UtcNow;

        DrawHeader(watcher, now);

        var characters = watcher.Characters()
            .OrderBy(c => c.ContentId == _p.Retainers.Listings.ContentId ? 0 : 1)
            .ThenBy(c => c.Owner, StringComparer.Ordinal)
            .ToList();
        if (characters.Count == 0 || characters.All(c => c.Retainers.Values.All(r => r.Listings.Count == 0)))
        {
            ImGui.TextColored(Grey, "No listings on file. Open each retainer's sell list at a summoning bell once.");
            return;
        }

        foreach (var c in characters)
            DrawCharacter(c, watcher, fleet, cfg, now);

        ImGui.Spacing();
        ImGui.TextColored(Grey, "Universalis only knows what players' clients uploaded. Click an item for its info window.");
    }

    private void DrawHeader(Alerts.UndercutWatcher watcher, DateTime now)
    {
        var checkedText = watcher.LastCheckUtc == default ? "not checked yet" : $"checked {Ago(watcher.LastCheckUtc, now)}";
        ImGui.TextUnformatted($"Prices {checkedText}");
        ImGui.SameLine();
        ImGui.TextColored(Grey, watcher.Checking ? "· checking…"
            : watcher.NextCheckUtc == DateTime.MaxValue ? ""
            : $"· next in {Math.Max(0, (int)Math.Ceiling((watcher.NextCheckUtc - now).TotalMinutes))}m");
        ImGui.SameLine();
        var checking = watcher.Checking; // read once: the check finishes on another thread
        if (checking) ImGui.BeginDisabled();
        if (ImGui.SmallButton("Check now"))
            watcher.CheckNow();
        if (checking) ImGui.EndDisabled();

        var alerts = Plugin.Config.UndercutAlerts;
        if (ImGui.Checkbox("Undercut alerts in chat (this character's retainers)", ref alerts))
        {
            Plugin.Config.UndercutAlerts = alerts;
            Plugin.Config.Save();
        }
        ImGui.SameLine();
        ImGui.Checkbox("Only problems", ref _onlyProblems);
        ImGui.TextColored(Grey, watcher.Status);
        ImGui.Separator();
    }

    private void DrawCharacter(CharacterListings c, Alerts.UndercutWatcher watcher, HashSet<string> fleet, Configuration cfg, DateTime now)
    {
        var rows = c.Retainers.Values
            .OrderBy(r => r.RetainerName, StringComparer.Ordinal)
            .Select(r => (Retainer: r, Rows: r.Listings
                .OrderBy(l => l.Slot)
                .Select(l =>
                {
                    var u = watcher.Price(c.HomeWorld, l.ItemId);
                    return (Row: l, Check: ListingStatus.Check(l.UnitPrice, l.Hq, r.RetainerName, u?.Listings, u?.Sales, fleet.Contains,
                        cfg.UndercutTolerance, now - r.CapturedUtc > ListingStatus.StaleAfter));
                })
                .Where(x => !_onlyProblems || x.Check.State is ListingState.Undercut or ListingState.FleetHolds or ListingState.NoPrice)
                .ToList()))
            .Where(x => x.Rows.Count > 0)
            .ToList();

        var total = c.Retainers.Values.Sum(r => r.Listings.Count);
        var undercut = rows.Sum(x => x.Rows.Count(r => r.Check.State == ListingState.Undercut));
        // Owner is "Name@World" already.
        var label = $"{(c.Owner.Length > 0 ? c.Owner : $"{c.ContentId} · {c.HomeWorld}")} · {total} listings"
                    + (undercut > 0 ? $" · {undercut} undercut" : "")
                    + (c.ReceivedUtc is { } heard ? $" · over the LAN, heard {Ago(heard, now)}" : "");
        if (!ImGui.CollapsingHeader($"{label}###char{c.ContentId}", ImGuiTreeNodeFlags.DefaultOpen) || rows.Count == 0)
            return;

        const ImGuiTableFlags flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.SizingStretchProp;
        if (!ImGui.BeginTable($"##listings{c.ContentId}", 8, flags))
            return;
        ImGui.TableSetupColumn("Item", ImGuiTableColumnFlags.WidthStretch, 3f);
        ImGui.TableSetupColumn("Qty", ImGuiTableColumnFlags.WidthFixed, 40);
        ImGui.TableSetupColumn("Mine", ImGuiTableColumnFlags.WidthFixed, 75);
        ImGui.TableSetupColumn("Cheapest other", ImGuiTableColumnFlags.WidthStretch, 2.2f);
        ImGui.TableSetupColumn("Fleet min", ImGuiTableColumnFlags.WidthFixed, 70);
        ImGui.TableSetupColumn("Median", ImGuiTableColumnFlags.WidthFixed, 70);
        ImGui.TableSetupColumn("Status", ImGuiTableColumnFlags.WidthFixed, 90);
        ImGui.TableSetupColumn("Listed", ImGuiTableColumnFlags.WidthFixed, 50);
        ImGui.TableHeadersRow();

        foreach (var (retainer, list) in rows)
        {
            ImGui.TableNextRow();
            ImGui.TableSetColumnIndex(0);
            ImGui.TextColored(Warn, retainer.RetainerName);
            ImGui.SameLine();
            // Town is the enum name ("LimsaLominsa"): space it for display only.
            var town = System.Text.RegularExpressions.Regex.Replace(retainer.Town, "(?<=[a-z])(?=[A-Z])", " ");
            ImGui.TextColored(Grey, $"· {town} · seen {Ago(retainer.CapturedUtc, now)}");

            foreach (var (row, check) in list)
                DrawRow(c.ContentId, retainer.RetainerId, row, check, now);
        }
        ImGui.EndTable();
    }

    private void DrawRow(ulong cid, ulong retainerId, ListingRow row, ListingCheck check, DateTime now)
    {
        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        if (ImGui.Selectable($"   {ItemInfo.Name(row.ItemId)}{(row.Hq ? " [HQ]" : "")}###{cid}:{retainerId}:{row.Key}"))
            _p.ShowItem(row.ItemId);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Item info");

        ImGui.TableNextColumn();
        ImGui.TextUnformatted(row.Quantity.ToString("N0"));
        ImGui.TableNextColumn();
        ImGui.TextUnformatted(row.UnitPrice is { } p ? p.ToString("N0") : "?");

        ImGui.TableNextColumn();
        if (check.Cheapest is { } lc)
        {
            ImGui.TextUnformatted($"{lc.UnitPrice:N0}");
            ImGui.SameLine();
            ImGui.TextColored(Grey, $"{lc.RetainerName}{(lc.ReviewUnix > 0 ? $" · {Ago(DateTimeOffset.FromUnixTimeSeconds(lc.ReviewUnix).UtcDateTime, now)}" : "")}");
        }
        else
            ImGui.TextColored(Grey, check.State == ListingState.NoData ? "" : "none");

        ImGui.TableNextColumn();
        ImGui.TextUnformatted(check.FleetMin is { } f ? f.ToString("N0") : "");
        ImGui.TableNextColumn();
        ImGui.TextUnformatted(check.Median is { } m ? m.ToString("N0") : "");

        ImGui.TableNextColumn();
        var (text, colour) = check.State switch
        {
            ListingState.Undercut => ("UNDERCUT", Bad),
            ListingState.FleetHolds => ("FLEET-HOLDS", PlutusTheme.StatusYellow),
            ListingState.Stale => ("STALE", Grey),
            ListingState.Ok => ("OK", Good),
            ListingState.NoPrice => ("no price", Grey),
            _ => ("not checked", Grey),
        };
        ImGui.TextColored(colour, text);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(check.State switch
            {
                ListingState.Undercut => "A non-fleet retainer lists this quality more than the tolerance below you.",
                ListingState.FleetHolds => "Another fleet retainer is cheaper — Plutus won't go under them.",
                ListingState.Stale => $"This retainer hasn't been opened at the bell for {ListingStatus.StaleAfter.Days}+ days.",
                ListingState.NoPrice => "Price not captured — open this retainer's sell list at the bell.",
                ListingState.NoData => "No Universalis data yet — wait for the next check.",
                _ => "You're the cheapest (or within the tolerance).",
            });

        ImGui.TableNextColumn();
        ImGui.TextColored(Grey, row.FirstSeenUtc == default ? "" : Age(now - row.FirstSeenUtc));
    }

    private static string Age(TimeSpan age) =>
        age.TotalHours < 1 ? $"{Math.Max(0, (int)age.TotalMinutes)}m" : age.TotalDays < 1 ? $"{(int)age.TotalHours}h" : $"{(int)age.TotalDays}d";

    private static string Ago(DateTime utc, DateTime now) => now - utc < TimeSpan.FromMinutes(1) ? "just now" : $"{Age(now - utc)} ago";
}
