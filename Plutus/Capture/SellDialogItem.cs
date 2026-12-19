using FFXIVClientStructs.FFXIV.Client.Game;

namespace Plutus.Capture;

/// <summary>Which item (and quality) the price dialog is for, and how we know. Container/Slot only when read from the dialog's source.</summary>
public sealed record DialogItem(uint ItemId, bool Hq, string How, InventoryType? Container = null, int Slot = -1);

/// <summary>
/// The price dialog shows an icon and a coloured name, not an item id. Find the item:
/// 1. its source container/slot (<see cref="SellDialog.SourceCode"/>, mapped from captures) — checked against icon, HQ and name;
/// 2. otherwise a scan of every container an item can be listed from for one item matching icon + HQ + name
///    (covers Adjust Price on an existing listing, whose source code is not mapped yet).
/// Null when nothing — or more than one item — matches: the panel then refuses to price.
/// </summary>
internal static unsafe class SellDialogItem
{
    private static readonly InventoryType[] PlayerBags =
        [InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4];

    private static readonly InventoryType[] RetainerPages =
    [
        InventoryType.RetainerPage1, InventoryType.RetainerPage2, InventoryType.RetainerPage3, InventoryType.RetainerPage4,
        InventoryType.RetainerPage5, InventoryType.RetainerPage6, InventoryType.RetainerPage7,
    ];

    private static readonly InventoryType[] ScanOrder =
    [
        .. PlayerBags, .. RetainerPages, InventoryType.RetainerMarket,
        InventoryType.ArmoryMainHand, InventoryType.ArmoryOffHand, InventoryType.ArmoryHead, InventoryType.ArmoryBody,
        InventoryType.ArmoryHands, InventoryType.ArmoryLegs, InventoryType.ArmoryFeets, InventoryType.ArmoryEar,
        InventoryType.ArmoryNeck, InventoryType.ArmoryWrist, InventoryType.ArmoryRings,
    ];

    /// <summary>Player bag N → code N−1, retainer page N → 9+N (captures 2026-10-30); 20 = the market listing (2026-11-21).</summary>
    private static InventoryType? Container(int code) => code switch
    {
        >= 0 and <= 3 => PlayerBags[code],
        >= 10 and <= 16 => RetainerPages[code - 10],
        SellDialog.MarketSource => InventoryType.RetainerMarket,
        _ => null,
    };

    public static DialogItem? Resolve(SellDialog dialog)
    {
        var inventory = InventoryManager.Instance();
        if (inventory == null)
            return null;

        if (Container(dialog.SourceCode) is { } source && Slot(inventory, source, dialog.SourceSlot) is { } item && Matches(dialog, item))
            return new DialogItem(item.ItemId, dialog.Hq, $"{source} slot {dialog.SourceSlot}", source, dialog.SourceSlot);

        var found = new HashSet<uint>();
        foreach (var type in ScanOrder)
        {
            var container = inventory->GetInventoryContainer(type);
            if (container == null || !container->IsLoaded)
                continue;
            for (var i = 0; i < container->Size; i++)
                if (Slot(inventory, type, i) is { } candidate && Matches(dialog, candidate))
                    found.Add(candidate.ItemId);
        }

        return found.Count == 1 ? new DialogItem(found.First(), dialog.Hq, "matched by icon + name") : null;
    }

    public static bool IsPlayerBag(InventoryType type) => Array.IndexOf(PlayerBags, type) >= 0;

    /// <summary>True while that slot still holds this item and quality (checked again right before a vendor sale).</summary>
    public static bool StillHolds(InventoryType type, int index, uint itemId, bool hq)
    {
        var inventory = InventoryManager.Instance();
        return inventory != null && Slot(inventory, type, index) is { } item && item.ItemId == itemId && item.Hq == hq;
    }

    private readonly record struct SlotItem(uint ItemId, bool Hq);

    private static SlotItem? Slot(InventoryManager* inventory, InventoryType type, int index)
    {
        var container = inventory->GetInventoryContainer(type);
        if (container == null || !container->IsLoaded || index < 0 || index >= container->Size)
            return null;
        var slot = container->GetInventorySlot(index);
        if (slot == null || slot->ItemId == 0)
            return null;
        return new SlotItem(slot->ItemId, slot->Flags.HasFlag(InventoryItem.ItemFlags.HighQuality));
    }

    private static bool Matches(SellDialog dialog, SlotItem item) =>
        item.Hq == dialog.Hq
        && ItemInfo.Icon(item.ItemId) == dialog.BaseIcon
        && (dialog.NameText.Length == 0 || dialog.NameText.Contains(ItemInfo.Name(item.ItemId), StringComparison.Ordinal));
}
