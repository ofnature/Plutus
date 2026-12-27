using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Plutus.Alerts;
using Plutus.Capture;
using Plutus.Debug;
using Plutus.Market;
using Plutus.Windows;

namespace Plutus;

public sealed class Plugin : IDalamudPlugin
{
    private const string Command = "/plutus";
    private const string DebugCommand = "/pdebug";

    internal static Configuration Config { get; private set; } = null!;

    internal DebugLog Log { get; }
    internal SaleTracker Sales { get; }
    internal RetainerProbe Retainers { get; }
    internal MarketBoardProbe MarketBoard { get; }
    internal AddonProbe Addons { get; }
    internal InventoryTracker Inventory { get; }
    internal ItemTooltip Tooltip { get; }
    internal UndercutWatcher Undercut { get; }
    internal ItemBookLoader Books { get; }
    internal Storage.FavoritesStore Favorites { get; }
    internal Fleet.FleetRelay Fleet { get; }

    /// <summary>Last non-zero IGameGui.HoveredItem (raw: +1,000,000 = HQ). Lets the Market tab follow the mouse.</summary>
    internal ulong LastHoveredItemRaw { get; private set; }

    private readonly WindowSystem _windows = new("Plutus");
    private readonly MainWindow _mainWindow;
    private readonly Windows.Dock.DockLayoutShare _dockLayout;
    private readonly ItemWindow _itemWindow;
    private readonly CompareWindow _compareWindow;
    private readonly MarketPanel _market;
    private readonly ItemSearchPanel _items;
    private readonly ItemInfoMenu _itemMenu;
    private readonly SellPanel _sellPanel;
    private readonly Ipc.PriceGate _priceGate;

    public Plugin(IDalamudPluginInterface pluginInterface)
    {
        pluginInterface.Create<Service>();
        Config = pluginInterface.GetPluginConfig() as Configuration ?? new Configuration();

        var configDir = pluginInterface.GetPluginConfigDirectory();
        Directory.CreateDirectory(configDir);

        Log = new DebugLog(configDir);
        Log.Add("SESSION", $"Plutus {GetType().Assembly.GetName().Version} loaded · log {Log.FilePath}");

        Sales = new SaleTracker(Log, () => Config, configDir);
        Retainers = new RetainerProbe(Log, Sales, configDir);
        Fleet = new Fleet.FleetRelay(this, Log, configDir);
        Retainers.FleetNames = Fleet.RetainerNames;
        MarketBoard = new MarketBoardProbe(Log, Retainers, () => Retainers.KnownFleetRetainerNames(Config));
        Addons = new AddonProbe(Log, () => Config);
        Addons.Dumped += Retainers.OnAddonDump;
        Inventory = new InventoryTracker(Log, configDir);
        Tooltip = new ItemTooltip(Log, () => Config, Inventory, Retainers, configDir);
        Undercut = new UndercutWatcher(this, Log, configDir);
        Books = new ItemBookLoader(Service.DataManager.Excel, error => Log.Add("ERROR", $"Item book: {error}"));

        Favorites = new Storage.FavoritesStore(configDir);
        _market = new MarketPanel(this);
        _items = new ItemSearchPanel(this);
        _mainWindow = new MainWindow(new ListingsPanel(this), _market, _items, new SettingsPanel(this), new DebugPanel(this));
        _windows.AddWindow(_mainWindow);
        if (Config.OpenDebugOnLoad && !Config.MinimizedToTab)
            _mainWindow.Show(MainSection.Debug);

        // Minimized, the main window is a tab on a screen edge, laid out with the other plugins' tabs
        // (Daedalus 10, Charon 20, Odysseus / Mercury / Selene / SealBreaker 30, Demeter 40, Hephaestus / Theseus 50).
        // Hidden while the real window is open: what is opened on purpose is a window, not a pop-out.
        _dockLayout = new Windows.Dock.DockLayoutShare(pluginInterface, "Plutus", order: 60);
        _windows.AddWindow(new Windows.Dock.EdgeDockWindow(
            [new Windows.Dock.EdgeDockWindow.Tab("main", "Plutus", () => true, _mainWindow.DrawDocked, MainWindow.DockedWidth, _mainWindow.Restore)],
            _ => (Config.EdgeTabEdge, Config.EdgeTabAlong),
            (_, edge, along) =>
            {
                Config.EdgeTabEdge = edge;
                Config.EdgeTabAlong = along;
                Config.Save();
            },
            _dockLayout,
            () => Config.MinimizedToTab && !_mainWindow.IsOpen && Service.ClientState.IsLoggedIn));
        _itemWindow = new ItemWindow(this);
        _windows.AddWindow(_itemWindow);
        _compareWindow = new CompareWindow(this);
        _windows.AddWindow(_compareWindow);
        _itemMenu = new ItemInfoMenu(ShowItem, ShowMarket);
        _sellPanel = new SellPanel(this);
        _windows.AddWindow(_sellPanel);
        _priceGate = new Ipc.PriceGate(pluginInterface);

        Service.CommandManager.AddHandler(Command, new CommandInfo(OnCommand)
        {
            HelpMessage = "Open Plutus on Listings. '/plutus item <name>' opens an item, '/plutus market [name]' the market board (search by part of a name), '/plutus search [name]' the item search, '/plutus settings' the settings, '/plutus debug' the debug section, '/plutus dump <AddonName>' dumps an addon.",
        });
        Service.CommandManager.AddHandler(DebugCommand, new CommandInfo(OnCommand)
        {
            HelpMessage = "Open Plutus on its debug section.",
        });

        pluginInterface.UiBuilder.Draw += DrawUi;
        pluginInterface.UiBuilder.OpenMainUi += ToggleListings;
        pluginInterface.UiBuilder.OpenConfigUi += ToggleSettings;
        Service.Framework.Update += OnFrameworkUpdate;
    }

    private void OnFrameworkUpdate(Dalamud.Plugin.Services.IFramework _)
    {
        var hovered = Service.GameGui.HoveredItem;
        if (hovered != 0)
            LastHoveredItemRaw = hovered;
    }

    private void OnCommand(string command, string args)
    {
        var parts = args.Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 2 && parts[0].Equals("dump", StringComparison.OrdinalIgnoreCase))
        {
            var dump = Addons.Dump(parts[1].Trim(), "command");
            Service.ChatGui.Print(dump == null
                ? $"[Plutus] {parts[1]} is not open."
                : $"[Plutus] dumped {dump.Name}: {dump.Values.Count} values, {dump.Texts.Count} text nodes (see Addons tab).");
            return;
        }

        if (parts.Length > 0 && parts[0].Equals("search", StringComparison.OrdinalIgnoreCase))
        {
            _items.Search(parts.Length == 2 ? parts[1] : "");
            _mainWindow.Show(MainSection.Items);
            return;
        }

        var market = parts.Length > 0 && parts[0].Equals("market", StringComparison.OrdinalIgnoreCase);
        if (market && parts.Length == 1)
        {
            _market.Search();
            _mainWindow.Show(MainSection.Market);
            return;
        }
        if (market || (parts.Length == 2 && parts[0].Equals("item", StringComparison.OrdinalIgnoreCase)))
        {
            if (ItemInfo.FindByName(parts[1]) is not { } itemId)
            {
                // Not an exact name: the market window searches by part of a name.
                if (market)
                {
                    _market.Search(parts[1]);
                    _mainWindow.Show(MainSection.Market);
                }
                else
                    Service.ChatGui.Print($"[Plutus] No item named \"{parts[1].Trim()}\".");
            }
            else if (market)
                ShowMarket(itemId);
            else
                ShowItem(itemId);
            return;
        }

        if (command == DebugCommand || args.Trim().Equals("debug", StringComparison.OrdinalIgnoreCase))
            _mainWindow.Toggle(MainSection.Debug);
        else if (args.Trim().Equals("settings", StringComparison.OrdinalIgnoreCase))
            ToggleSettings();
        else
            ToggleListings();
    }

    private void ToggleSettings() => _mainWindow.Toggle(MainSection.Settings);

    private void ToggleListings() => _mainWindow.Toggle(MainSection.Listings);

    /// <summary>Open the item window on this item (base id, no HQ offset).</summary>
    internal void ShowItem(uint itemId) => _itemWindow.Show(itemId);

    /// <summary>Put this piece of gear in the compare window, beside what is worn in its slot.</summary>
    internal void Compare(uint itemId) => _compareWindow.Add(itemId);

    /// <summary>Open the market window (all listings + recent sales) on this item.</summary>
    internal void ShowMarket(uint itemId)
    {
        _market.Show(itemId);
        _mainWindow.Show(MainSection.Market);
    }

    private void DrawUi() => _windows.Draw();

    public void Dispose()
    {
        Service.Framework.Update -= OnFrameworkUpdate;
        Service.PluginInterface.UiBuilder.Draw -= DrawUi;
        Service.PluginInterface.UiBuilder.OpenMainUi -= ToggleListings;
        Service.PluginInterface.UiBuilder.OpenConfigUi -= ToggleSettings;
        Service.CommandManager.RemoveHandler(Command);
        Service.CommandManager.RemoveHandler(DebugCommand);
        _windows.RemoveAllWindows();
        _dockLayout.Dispose();
        _itemMenu.Dispose();
        _priceGate.Dispose();

        Undercut.Dispose();
        Fleet.Dispose();
        Tooltip.Dispose();
        Inventory.Dispose();
        Addons.Dumped -= Retainers.OnAddonDump;
        Addons.Dispose();
        MarketBoard.Dispose();
        Retainers.Dispose();
        Sales.Dispose();
        Log.Add("SESSION", "Plutus unloaded");
        Log.Dispose();
    }
}
