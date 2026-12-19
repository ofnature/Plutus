using Dalamud.Memory;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace Plutus.Capture;

/// <summary>
/// The item right-click menu, driven the way Charon's <c>InventoryContextMenu</c> does it (proven there):
/// <c>AgentInventoryContext.OpenForItemSlot</c> opens it (the inventory window must be visible, and the menu needs a frame to
/// build); entries are the context addon's AtkValues — count at [0], entry i's text at [i + 8]; a click is callback (0, i, 0).
/// </summary>
internal static unsafe class ItemContextMenu
{
    public enum Click { NotReady, Clicked, Missing }

    /// <summary>False = the inventory window wasn't visible and was asked to open; call again next tick.</summary>
    public static bool Open(InventoryType container, int slot)
    {
        var agent = AgentInventoryContext.Instance();
        var inventoryAgent = AgentModule.Instance()->GetAgentByInternalId(AgentId.Inventory);
        if (agent == null || inventoryAgent == null || !EnsureInventoryOpen(inventoryAgent))
            return false;
        agent->OpenForItemSlot(container, slot, 0, inventoryAgent->GetAddonId());
        return true;
    }

    private static bool EnsureInventoryOpen(AgentInterface* inventoryAgent)
    {
        var id = inventoryAgent->GetAddonId();
        var addon = id == 0 ? null : RaptureAtkUnitManager.Instance()->GetAddonById((ushort)id);
        if (addon == null)
        {
            inventoryAgent->Show();
            return false;
        }
        if (!addon->IsVisible)
        {
            addon->Open(1);
            return false;
        }
        return true;
    }

    /// <summary>
    /// Click the open menu's entry with this exact text. Any terminal outcome closes the menu.
    /// <paramref name="seen"/> lists every entry (for the log — it is how the entry's text gets pinned down).
    /// </summary>
    public static Click TryClick(string wanted, out string seen)
    {
        seen = "";
        var agent = AgentInventoryContext.Instance();
        if (agent == null || !agent->AgentInterface.IsAgentActive())
            return Click.NotReady;
        var id = agent->AgentInterface.GetAddonId();
        var menu = id == 0 ? null : RaptureAtkUnitManager.Instance()->GetAddonById((ushort)id);
        if (menu == null || !menu->IsVisible)
            return Click.NotReady;

        var clicked = false;
        var entries = new List<string>();
        var count = menu->AtkValuesCount > 0 ? (int)menu->AtkValues[0].UInt : 0;
        var list = menu->GetComponentListById(2);
        var values = stackalloc AtkValue[3];
        for (var i = 0; i < count && i + 8 < menu->AtkValuesCount; i++)
        {
            var v = menu->AtkValues[i + 8];
            if (v.Type is not (AtkValueType.String or AtkValueType.ManagedString))
                continue;
            var text = MemoryHelper.ReadSeStringNullTerminated((nint)v.String.Value).TextValue;
            var renderer = list == null ? null : list->GetItemRenderer(i);
            var enabled = renderer == null || renderer->IsEnabled;
            entries.Add(enabled ? text : $"{text} (disabled)");
            if (clicked || !enabled || !string.Equals(text, wanted, StringComparison.Ordinal))
                continue;
            values[0].SetInt(0);
            values[1].SetInt(i);
            values[2].SetUInt(0);
            menu->FireCallback(3, values, true);
            clicked = true;
        }

        seen = string.Join(" | ", entries);
        agent->AgentInterface.Hide();
        menu->Close(false);
        return clicked ? Click.Clicked : Click.Missing;
    }
}
