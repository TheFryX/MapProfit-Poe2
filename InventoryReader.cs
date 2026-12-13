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

    private static readonly string[] EquipmentPathPrefixes =
    [
        "Metadata/Items/Armours/",
        "Metadata/Items/Weapons/",
        "Metadata/Items/Amulets/",
        "Metadata/Items/Rings/",
        "Metadata/Items/Belts/",
        "Metadata/Items/Quivers/",
        "Metadata/Items/Flasks/",
        "Metadata/Items/Charms/",
        "Metadata/Items/Trinkets/"
    ];

    public bool TryRead(long now, Func<long, bool> isKnownEquipped, out Dictionary<string, ItemSnapshot> result, out HashSet<long> equippedAddresses, out string reason)
    {
        result = [];
        equippedAddresses = [];
        reason = "Waiting for inventory";
        try
        {
            var holders = controller.IngameState.ServerData.PlayerInventories;
            if (holders == null || holders.Count == 0) return false;
            bool mainFound = false;
            var seen = new HashSet<long>();
            var inventories = new HashSet<long>();
            var backpackInventories = new List<ServerInventory>();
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
                if (inv.InventSlot is InventorySlotE.MainInventory1 or
                    InventorySlotE.ExpandedInventory1 or InventorySlotE.Cursor1)
                {
                    backpackInventories.Add(inv);
                    continue;
                }
                try
                {
                    var equipment = inv.InventorySlotItems;
                    if (equipment == null) continue;
                    foreach (var slot in equipment)
                        RememberOwnedItem(slot?.Item, equippedAddresses, seen);
                }
                catch (Exception) { }
            }
            foreach (var inv in backpackInventories)
            {
                reason = "Waiting for " + inv.InventSlot;
                var countBefore = inv.ItemCount;
                var items = inv.InventorySlotItems;
                if (items == null || countBefore < 0 || countBefore != items.Count) return false;
                foreach (var slot in items)
                    if (!ReadItem(slot?.Item, now, isKnownEquipped, equippedAddresses, result, seen)) return false;
                if (inv.ItemCount != countBefore) return false;
            }
            reason = mainFound ? "Inventory ready" : "Main inventory unavailable";
            return mainFound;
        }
        catch (Exception ex) { reason = "Inventory read pending: " + ex.GetType().Name; return false; }
    }

    private static void RememberOwnedItem(Entity? entity, HashSet<long> equippedAddresses, HashSet<long> seen)
    {
        try
        {
            if (entity == null || entity.Address == 0 || string.IsNullOrEmpty(entity.Path)) return;
            equippedAddresses.Add(entity.Address);
            if (seen.Add(entity.Address))
                RememberSockets(entity, equippedAddresses, seen);
        }
        catch (Exception) { }
    }

    private static void RememberSockets(Entity entity, HashSet<long> equippedAddresses, HashSet<long> seen)
    {
        try
        {
            if (entity.GetComponent<Sockets>()?.SocketedItems is { } inserted)
                foreach (var socketed in inserted)
                    RememberOwnedItem(socketed?.ItemEntity, equippedAddresses, seen);
        }
        catch (Exception) { }
    }

    private bool ReadItem(Entity? entity, long now, Func<long, bool> isKnownEquipped, HashSet<long> equippedAddresses, Dictionary<string, ItemSnapshot> result, HashSet<long> seen)
    {
        if (entity == null || entity.Address == 0 || !entity.IsValid || string.IsNullOrEmpty(entity.Path)) return false;
        if (!seen.Add(entity.Address)) return true;
        if (equippedAddresses.Contains(entity.Address) || isKnownEquipped(entity.Address))
        {
            RememberSockets(entity, equippedAddresses, seen);
            return true;
        }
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
        bool isUnique = mods?.ItemRarity == ItemRarity.Unique;
        bool isNonUniqueEquipment = !fungible && IsEquipment(entity) && !isUnique;
        string key = (fungible ? "stack:" : "item:") + entity.Path + ":" + name;
        double? unit = prices.GetUnitPrice(entity, key, now);
        if (result.TryGetValue(key, out var current))
            result[key] = current with { Quantity = checked(current.Quantity + quantity), UnitExalted = unit ?? current.UnitExalted };
        else
            result[key] = new ItemSnapshot(key, name, quantity, unit, false, isNonUniqueEquipment, isUnique);

        if (!fungible) RememberSockets(entity, equippedAddresses, seen);
        return true;
    }

    public static bool IsEquipmentPath(string path) =>
        EquipmentPathPrefixes.Any(prefix => path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

    private static bool IsEquipment(Entity entity) =>
        IsEquipmentPath(entity.Path)
        || entity.GetComponent<Armour>() != null
        || entity.GetComponent<Weapon>() != null;
}
