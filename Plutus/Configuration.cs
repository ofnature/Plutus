using Dalamud.Configuration;

namespace Plutus;

[Serializable]
public sealed class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 1;

    // ── Debug / Phase 0 ──────────────────────────────────────────────
    // New installs start quiet (public release 2026-12-18); a saved config keeps its own values.
    /// <summary>Log PostSetup/PreFinalize of every addon while standing at a summoning bell.
    /// Discovery only: the sell list and price dialog are read by their own hooks either way.</summary>
    public bool SniffAddonsAtBell { get; set; }

    /// <summary>Log PostSetup/PreFinalize of every addon everywhere (noisy — discovery only).</summary>
    public bool SniffAddonsAlways { get; set; }

    /// <summary>Hook AtkUnitBase.FireCallback and log callbacks from retainer/market addons.
    /// Off by default; turned on from the debug window when we need callback args (Phase 5 prep).</summary>
    public bool LogAddonCallbacks { get; set; }

    /// <summary>Log every chat line that mentions markets/retainers (to find sale/expire wording).</summary>
    public bool LogMarketChatLines { get; set; }

    public bool OpenDebugOnLoad { get; set; }

    // ── Item tooltip ─────────────────────────────────────────────────
    /// <summary>Add owned/locations/listings lines (all characters on this install) to item tooltips.</summary>
    public bool ShowItemTooltip { get; set; } = true;

    // ── Listing helper ───────────────────────────────────────────────
    /// <summary>Price panel docked to the game's price dialog. Fills the price box (and confirms if <see cref="ConfirmFromPanel"/>).</summary>
    public bool ShowSellPanel { get; set; } = true;

    /// <summary>A panel price click also presses the game's Confirm — once the dialog reads back that exact price.</summary>
    public bool ConfirmFromPanel { get; set; } = true;

    // ── Fleet (v1 decision: our boxes + roommate) ────────────────────
    /// <summary>Retainer names (any world) that belong to the fleet but have never been seen locally.</summary>
    public List<string> ManualFleetRetainers { get; set; } = [];

    /// <summary>Share this character's retainers and listings with the other clients and machines over the Daedalus
    /// LAN relay, and take in theirs. Needs Daedalus loaded with its LAN coordinator on; otherwise Plutus stays local.</summary>
    public bool FleetRelay { get; set; } = true;

    /// <summary>A chat line when another fleet character's item sells (off by default: every client would print it).</summary>
    public bool FleetSaleChat { get; set; }

    // ── Pricing rules (locked 2026-10-24) ────────────────────────────
    public double UndercutTolerance { get; set; } = 0.01;
    public int UndercutStepGil { get; set; } = 1;
    public int AlertCooldownMinutes { get; set; } = 10;

    // ── Undercut check ───────────────────────────────────────────────
    /// <summary>Chat line when one of this character's listings gets undercut by a non-fleet retainer.</summary>
    public bool UndercutAlerts { get; set; } = true;

    /// <summary>How often Universalis is read for every listed item (minimum 5).</summary>
    public int UndercutCheckMinutes { get; set; } = 10;

    // ── Main window ──────────────────────────────────────────────────
    /// <summary>The main window is a tab on a screen edge (hover pops it out) instead of a window.</summary>
    public bool MinimizedToTab { get; set; }

    /// <summary>Which edge the tab is pinned to, and where along it (0..1) its centre sits.</summary>
    public Windows.Dock.DockEdge EdgeTabEdge { get; set; } = Windows.Dock.DockEdge.Left;

    public float EdgeTabAlong { get; set; } = 0.5f;

    public void Save() => Service.PluginInterface.SavePluginConfig(this);
}
