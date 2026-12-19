using Dalamud.Game.Gui.ContextMenu;
using Lumina.Excel.Sheets;

namespace Plutus.Capture;

/// <summary>
/// "Item Info" and, for items the market board takes, "Search Market Board" in item right-click menus (prefix P). Inventory-style menus (bags, armoury, retainer, saddlebag, FC chest)
/// name their item; every other menu uses the item under the mouse (<c>IGameGui.HoveredItem</c>: recipe log, market
/// board, …) and gets no entry when there is none. Chat item links are not covered: the chat agent's ContextItemId
/// keeps the last linked item, so the entry would also show on player-name menus.
/// </summary>
internal sealed class ItemInfoMenu : IDisposable
{
    /// <summary>UIColor row 31: gold (F3CC64).</summary>
    private const ushort PrefixColour = 31;

    private readonly Action<uint> _open;
    private readonly Action<uint> _market;

    public ItemInfoMenu(Action<uint> open, Action<uint> market)
    {
        _open = open;
        _market = market;
        Service.ContextMenu.OnMenuOpened += OnMenuOpened;
    }

    private void OnMenuOpened(IMenuOpenedArgs args)
    {
        var itemId = args.Target is MenuTargetInventory inventory
            ? inventory.TargetItem is { IsEmpty: false } item ? BaseId(item.BaseItemId) : 0
            : BaseId(Service.GameGui.HoveredItem);
        if (itemId == 0)
            return;

        if (Service.DataManager.GetExcelSheet<Item>().GetRowOrDefault(itemId)?.ItemSearchCategory.RowId > 0)
            args.AddMenuItem(new MenuItem
            {
                Name = "Search Market Board",
                PrefixChar = 'P',
                PrefixColor = PrefixColour,
                OnClicked = _ => _market(itemId),
            });

        args.AddMenuItem(new MenuItem
        {
            Name = "Item Info",
            PrefixChar = 'P',
            PrefixColor = PrefixColour,
            OnClicked = _ => _open(itemId),
        });
    }

    /// <summary>+1,000,000 = HQ, +500,000 = collectable; 2,000,000+ = key items (no info).</summary>
    private static uint BaseId(ulong raw) => raw is 0 or >= 2_000_000 ? 0 : (uint)(raw % 500_000);

    public void Dispose() => Service.ContextMenu.OnMenuOpened -= OnMenuOpened;
}
