using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;
using Plutus.Windows.Dock;

namespace Plutus.Windows;

internal enum MainSection { Listings, Market, Items, Settings, Debug }

/// <summary>
/// The one Plutus window (Demeter's layout): sections down the left, the chosen one beside them.
/// '/plutus' opens it; the item window and the price panel stay windows of their own.
/// <para>
/// Minimized (<see cref="Configuration.MinimizedToTab"/>), it is a tab on a screen edge whose pop-out is this same
/// body (<see cref="DrawDocked"/>). Anything that opens it on purpose — a command, the right-click "Search Market
/// Board" — still opens the real window; the tab is hidden while that window is up and returns when it closes.
/// </para>
/// </summary>
internal sealed class MainWindow : PlutusWindow
{
    private const float SidebarWidth = 140f;

    /// <summary>The pop-out's size beside the edge tab, unscaled. It sizes itself to its content, so the body
    /// needs a fixed height there ("the rest of the height" would be none).</summary>
    public const float DockedWidth = 1000f;
    private const float DockedHeight = 600f;

    private bool _inDock;

    private readonly ListingsPanel _listings;
    private readonly MarketPanel _market;
    private readonly ItemSearchPanel _items;
    private readonly SettingsPanel _settings;
    private readonly DebugPanel _debug;

    public MainSection Section { get; private set; } = MainSection.Listings;

    public MainWindow(ListingsPanel listings, MarketPanel market, ItemSearchPanel items, SettingsPanel settings, DebugPanel debug)
        : base($"Plutus v{typeof(MainWindow).Assembly.GetName().Version?.ToString(3)}###PlutusMain")
    {
        _listings = listings;
        _market = market;
        _items = items;
        _settings = settings;
        _debug = debug;
        // The market section needs room for its own left pane beside ours.
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(900, 380), MaximumSize = new Vector2(4000, 4000) };
        Size = new Vector2(1080, 680);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    /// <summary>Open on this section, in front.</summary>
    public void Show(MainSection section)
    {
        Section = section;
        IsOpen = true;
        BringToFront();
    }

    /// <summary>Open on this section; close when it is already the one showing.</summary>
    public void Toggle(MainSection section)
    {
        if (IsOpen && Section == section)
            IsOpen = false;
        else
            Show(section);
    }

    /// <summary>The body, drawn inside the edge tab's pop-out panel.</summary>
    public void DrawDocked()
    {
        _inDock = true;
        try { Draw(); }
        finally { _inDock = false; }
    }

    /// <summary>Right-click on the edge tab, or the pop-out's own button: back to the ordinary window for good.</summary>
    public void Restore()
    {
        Plugin.Config.MinimizedToTab = false;
        Plugin.Config.Save();
        IsOpen = true;
    }

    public override void Draw()
    {
        var scale = ImGuiHelpers.GlobalScale;
        var height = _inDock ? DockedHeight * scale : 0f;
        if (ImGui.BeginChild("##sections", new Vector2(SidebarWidth * scale, height), false))
        {
            Tab("Listings", FontAwesomeIcon.Tags, MainSection.Listings);
            Tab("Market Board", FontAwesomeIcon.ChartLine, MainSection.Market);
            Tab("Item Search", FontAwesomeIcon.Search, MainSection.Items);
            Tab("Settings", FontAwesomeIcon.Cog, MainSection.Settings);
            Tab("Debug", FontAwesomeIcon.Bug, MainSection.Debug);

            // Bottom of the list: to the edge tab and back.
            ImGui.SetCursorPosY(ImGui.GetWindowHeight() - ImGui.GetFrameHeight() - 4f * scale);
            if (_inDock)
            {
                if (PlutusTheme.IconButton("dock", FontAwesomeIcon.WindowRestore, "Restore the window"))
                    Restore();
            }
            else if (PlutusTheme.IconButton("dock", FontAwesomeIcon.WindowMinimize, "Minimize to a tab on the screen edge"))
            {
                Plugin.Config.MinimizedToTab = true;
                Plugin.Config.Save();
                IsOpen = false;
            }
        }
        ImGui.EndChild();
        ImGui.SameLine();
        // The chosen section sits on the panel tone; the list beside it stays on the ground.
        ImGui.PushStyleColor(ImGuiCol.ChildBg, PlutusTheme.BgPanel);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(10f, 8f) * scale);
        var open = ImGui.BeginChild("##section", new Vector2(0f, height), false, ImGuiWindowFlags.AlwaysUseWindowPadding);
        ImGui.PopStyleVar();
        if (open)
        {
            // Caught here: an exception leaving before EndChild would corrupt ImGui's stack for every plugin.
            try
            {
                switch (Section)
                {
                    case MainSection.Market: _market.Draw(); break;
                    case MainSection.Items: _items.Draw(); break;
                    case MainSection.Settings: _settings.Draw(); break;
                    case MainSection.Debug: _debug.Draw(); break;
                    default: _listings.Draw(); break;
                }
            }
            catch (Exception ex)
            {
                ImGui.TextColored(PlutusTheme.StatusRed, $"This section could not be drawn: {ex.Message}");
            }
        }
        ImGui.EndChild();
        ImGui.PopStyleColor();
    }

    private void Tab(string label, FontAwesomeIcon icon, MainSection section)
    {
        if (SidebarTab.Draw(label, icon, Section == section))
            Section = section;
    }
}
