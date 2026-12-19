using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace Plutus.Windows;

/// <summary>
/// The settings an operator changes, in one place (a section of <see cref="MainWindow"/>). Logging switches stay
/// in Debug; the locked pricing rules (tolerance, step, 2× vendor floor) are not settings.
/// The config file is shared by every client on this install: a change here reaches the others when they reload.
/// </summary>
internal sealed class SettingsPanel
{
    private static Vector4 Grey => PlutusTheme.TextSecondary;
    private static Vector4 Warn => PlutusTheme.Accent;

    private readonly Plugin _p;
    private string _manualFleet = "";

    public SettingsPanel(Plugin plugin) => _p = plugin;

    public void Draw()
    {
        var cfg = Plugin.Config;

        ImGui.TextColored(Warn, "Item tooltips");
        var tip = cfg.ShowItemTooltip;
        if (ImGui.Checkbox("Add owned, locations and listings (all characters) to item tooltips", ref tip)) { cfg.ShowItemTooltip = tip; cfg.Save(); }

        ImGui.Spacing();
        ImGui.TextColored(Warn, "Selling");
        var panel = cfg.ShowSellPanel;
        if (ImGui.Checkbox("Price panel next to the game's price dialog", ref panel)) { cfg.ShowSellPanel = panel; cfg.Save(); }
        var confirm = cfg.ConfirmFromPanel;
        if (ImGui.Checkbox("Confirm on click: a panel price button also presses the game's Confirm", ref confirm)) { cfg.ConfirmFromPanel = confirm; cfg.Save(); }

        ImGui.Spacing();
        ImGui.TextColored(Warn, "Undercut check");
        var alerts = cfg.UndercutAlerts;
        if (ImGui.Checkbox("Undercut alerts in chat (this character's retainers)", ref alerts)) { cfg.UndercutAlerts = alerts; cfg.Save(); }
        var minutes = cfg.UndercutCheckMinutes;
        ImGui.SetNextItemWidth(60);
        if (ImGui.InputInt("Minutes between price checks (5 or more)", ref minutes, 0, 0))
            cfg.UndercutCheckMinutes = Math.Clamp(minutes, 5, 240);
        if (ImGui.IsItemDeactivatedAfterEdit())
            cfg.Save();

        ImGui.Spacing();
        ImGui.TextColored(Warn, "Fleet retainers");
        ImGui.TextColored(Grey, "Never undercut. Learned automatically from every character on this install and, over the LAN,");
        ImGui.TextColored(Grey, "from every client running Plutus with Daedalus. Add a retainer here only if its owner doesn't.");
        var relay = cfg.FleetRelay;
        if (ImGui.Checkbox("Share listings with the other clients and machines (Daedalus LAN relay)", ref relay)) { cfg.FleetRelay = relay; cfg.Save(); }
        ImGui.SameLine();
        ImGui.TextColored(_p.Fleet.DaedalusPresent && relay ? PlutusTheme.StatusGreen : Grey, _p.Fleet.Status);
        var saleChat = cfg.FleetSaleChat;
        if (ImGui.Checkbox("Chat line when another fleet character's item sells", ref saleChat)) { cfg.FleetSaleChat = saleChat; cfg.Save(); }
        var fleet = _p.Retainers.KnownFleetRetainerNames(cfg);
        ImGui.TextWrapped(fleet.Count == 0 ? "(none yet — open your retainers once)" : string.Join(", ", fleet.OrderBy(n => n)));
        ImGui.SetNextItemWidth(220);
        ImGui.InputText("##manualfleet", ref _manualFleet, 32);
        ImGui.SameLine();
        if (ImGui.Button("Add fleet retainer") && _manualFleet.Trim().Length > 0)
        {
            cfg.ManualFleetRetainers.Add(_manualFleet.Trim());
            cfg.Save();
            _manualFleet = "";
        }
        foreach (var name in cfg.ManualFleetRetainers.ToList())
        {
            ImGui.BulletText(name);
            ImGui.SameLine();
            if (ImGui.SmallButton($"remove##{name}"))
            {
                cfg.ManualFleetRetainers.Remove(name);
                cfg.Save();
            }
        }
    }
}
