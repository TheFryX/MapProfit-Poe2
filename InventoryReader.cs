using ExileCore2;
using ExileCore2.PoEMemory.Components;
using ExileCore2.PoEMemory.MemoryObjects;
using ExileCore2.Shared.Enums;
using MapProfit.Core;

namespace MapProfit;

internal sealed class InventoryReader(GameController controller, NinjaPriceBridge prices)
{
    private static readonly HashSet<InventorySlotE> OwnedSlots =
    [
        InventorySlotE.MainInventory1, InventorySlotE.ExpandedInventory1,
        InventorySlotE.Cursor1, InventorySlotE.BodyArmour1, InventorySlotE.Weapon1,
        InventorySlotE.Weapon2, InventorySlotE.Offhand1, InventorySlotE.Offhand2,
        InventorySlotE.Helm1, InventorySlotE.Amulet1, InventorySlotE.Ring1,
        InventorySlotE.Ring2, InventorySlotE.Ring3, InventorySlotE.Gloves1,
        InventorySlotE.Boots1, InventorySlotE.Belt1, InventorySlotE.Flask1,
        InventorySlotE.PassiveJewels1, InventorySlotE.Trinket1,
        InventorySlotE.Weapon3, InventorySlotE.Offhand3, InventorySlotE.SkillSlots1
    ];

    public bool TryRead(long now, out Dictionary<string, ItemSnapshot> result, out string reason)
    {
        result = [];
        reason = "Waiting for inventory";
        try
        {
            var holders = controller.IngameState.ServerData.PlayerInventories;
            if (holders == null || holders.Count == 0) return false;
            bool mainFound = false;
            var seen = new HashSet<long>();
            var inventories = new HashSet<long>();
            foreach (var holder in holders)
            {
                var inv = holder.Inventory;
                if (inv == null || inv.Address == 0 || !OwnedSlots.Contains(inv.InventSlot)) continue;
                if (!inventories.Add(inv.Address)) continue;
                if (inv.InventSlot == InventorySlotE.MainInventory1)
                {
                    if (inv.Columns <= 0 || inv.Rows <= 0) return false;
                    mainFound = true;
                }
                if (inv.InventSlot is not (InventorySlotE.MainInventory1 or
                    InventorySlotE.ExpandedInventory1 or InventorySlotE.Cursor1))
                {
                    try
                    {
                        var equipment = inv.InventorySlotItems;
                        if (equipment == null) continue;
                        foreach (var slot in equipment)
                            RememberOwnedItem(slot?.Item, result, seen);
                    }
                    catch (Exception) { }
                    continue;
                }

                reason = "Waiting for " + inv.InventSlot;
                var countBefore = inv.ItemCount;
                var items = inv.InventorySlotItems;
                if (items == null || countBefore < 0 || countBefore != items.Count) return false;
                foreach (var slot in items)
                    if (!ReadItem(slot?.Item, now, result, seen)) return false;
                if (inv.ItemCount != countBefore) return false;
            }
            reason = mainFound ? "Inventory ready" : "Main inventory unavailable";
            return mainFound;
        }
        catch (Exception ex) { reason = "Inventory read pending: " + ex.GetType().Name; return false; }
    }

    private static void RememberOwnedItem(Entity? entity, Dictionary<string, ItemSnapshot> result, HashSet<long> seen)
    {
        try
        {
            if (entity == null || entity.Address == 0 || string.IsNullOrEmpty(entity.Path)) return;
            string key = "inventory:" + entity.Address + ":" + entity.Path;
            if (result.TryGetValue(key, out var item))
                result[key] = item with { IsEquipped = true };
            else
                result[key] = new ItemSnapshot(key, entity.Path, 1, null, true);
            if (seen.Add(entity.Address))
                RememberSockets(entity, result, seen);
        }
        catch (Exception) { }
    }

    private static void RememberSockets(Entity entity, Dictionary<string, ItemSnapshot> result, HashSet<long> seen)
    {
        try
        {
            if (entity.GetComponent<Sockets>()?.SocketedItems is { } inserted)
                foreach (var socketed in inserted)
                    RememberOwnedItem(socketed?.ItemEntity, result, seen);
        }
        catch (Exception) { }
    }

    private bool ReadItem(Entity? entity, long now, Dictionary<string, ItemSnapshot> result, HashSet<long> seen)
    {
        if (entity == null || entity.Address == 0 || !entity.IsValid || string.IsNullOrEmpty(entity.Path)) return false;
        if (!seen.Add(entity.Address)) return true;
        var stack = entity.GetComponent<Stack>();
        int quantity = stack?.Size ?? 1;
        if (quantity < 1 || quantity > 10000000) return false;
        var baseType = controller.Files.BaseItemTypes.Translate(entity.Path);
        var itemBase = entity.GetComponent<Base>();
        string name = baseType?.BaseName ?? itemBase?.Name ?? entity.Path.Split('/').Last();
        var mods = entity.GetComponent<Mods>();
        if (mods?.ItemRarity == ItemRarity.Unique)
            name = string.IsNullOrWhiteSpace(mods.UniqueName) ? name + " (unique)" : mods.UniqueName;
        int tier = entity.GetComponent<Map>()?.Tier ?? 0;
        if (tier > 0) name += $" (T{tier})";
        var gem = entity.GetComponent<SkillGem>();
        if (gem != null)
            name += $" (L{gem.Level}/Q{entity.GetComponent<Quality>()?.ItemQuality ?? 0})";
        else if (baseType?.ClassName is "UncutReservationGemStackable" or "UncutSkillGemStackable" or "UncutSupportGemStackable"
            && itemBase?.CurrencyItemLevel > 0)
            name += $" (L{itemBase.CurrencyItemLevel})";
        if (itemBase?.isCorrupted == true) name += " [corrupted]";

        bool fungible = stack?.Info?.MaxStackSize > 1;
        string key = fungible ? "stack:" + entity.Path + ":" + name
            : "inventory:" + entity.Address + ":" + entity.Path;
        double? unit = prices.GetUnitPrice(entity, fungible ? key : key + ":" + name, now);
        if (result.TryGetValue(key, out var current))
        {
            if (!fungible) return false;
            result[key] = current with { Quantity = checked(current.Quantity + quantity), UnitExalted = unit ?? current.UnitExalted };
        }
        else result[key] = new ItemSnapshot(key, name, quantity, unit);

        if (!fungible) RememberSockets(entity, result, seen);
        return true;
    }
}
