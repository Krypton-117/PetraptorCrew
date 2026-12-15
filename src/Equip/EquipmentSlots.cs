using System;
using System.Collections.Generic;
using System.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;

namespace PetraptorCrew;

internal static partial class Equip
{
    private const InvSlotType BothHands = InvSlotType.RightHand | InvSlotType.LeftHand;
    private static readonly InvSlotType[] OnlyAny = { InvSlotType.Any };
    private delegate void Insert(CharacterInventory inventory, Item item, int index, Character user,
                                 bool removeItem, bool createNetworkEvent, bool triggerOnInsertedEffects);
    private static Insert insert;

    private static void InstallInventory(Harmony h)
    {
        Patch(h, typeof(Character), nameof(Character.Kill), prefix: nameof(BeforeDeath), postfix: nameof(DropOnDeath));
        Patch(h, typeof(ItemComponent), "get_DrawHudWhenEquipped", postfix: nameof(MouthHud));
        var ci = typeof(CharacterInventory);
        insert = AccessTools.DeclaredMethod(ci, "PutItem").CreateDelegate<Insert>();
        Type it = typeof(Item), index = typeof(int), actor = typeof(Character), b = typeof(bool);
        Type slots = typeof(IEnumerable<InvSlotType>);
        Patch(h, ci, nameof(CharacterInventory.CanBePutInSlot), new[] { it, index, b, b }, postfix: nameof(CheckSlot));
        Patch(h, ci, nameof(CharacterInventory.CanBePutInSlot),
            new[] { typeof(ItemPrefab), index, typeof(float?), typeof(int?) }, postfix: nameof(CheckPrefab));
        Patch(h, ci, nameof(CharacterInventory.TryPutItem), new[] { it, index, b, b, actor, b, b, b, b, b },
            prefix: nameof(BeforeIndexed));
        Patch(h, ci, nameof(CharacterInventory.TryPutItem), new[] { it, actor, slots, b, b, b, b, b },
            prefix: nameof(BeforeSlots));
        Patch(h, ci, nameof(CharacterInventory.TryPutItemWithAutoEquipCheck), prefix: nameof(BeforeAuto));
        Patch(h, typeof(ItemInventory), nameof(ItemInventory.CanBePutInSlot), new[] { it, index, b, b },
            postfix: nameof(CheckContainer));
        Patch(h, typeof(Inventory), nameof(Inventory.IsInventoryHoverAvailable), postfix: nameof(CheckHover));
    }

    private static void BeforeDeath(Character __instance, out bool __state) =>
        __state = Ptc.Active && Managed(__instance) && !__instance.IsDead;

    private static void DropOnDeath(Character __instance, bool __state)
    {
        if (!__state || !Ptc.Active || !Managed(__instance) || !__instance.IsDead) { return; }
        var inventory = __instance.Inventory;
        // Kill already drops eligible hand items. Snapshot the remaining top-level entities once,
        // before non-human Despawn/Remove or a campaign transition can delete their inventories.
        foreach (var item in inventory.AllItems.Distinct().ToArray())
        {
            if (!item.Removed && item.ParentInventory == inventory)
            { item.Drop(__instance, createNetworkEvent: false, ignoreStuckInHand: true); }
        }
        if (panelOwner == __instance) { ClosePanel(); }
        ReleaseDetachedDevices();
    }

    private static void MouthHud(ItemComponent __instance, ref bool __result)
    {
        // CharacterHUD also enumerates equipped components directly, bypassing ShouldDrawHUD.
        if (__result && Ptc.Active && __instance.Item?.ParentInventory?.Owner is Character c &&
            Managed(c) && Ptc.Mouth(c) == __instance.Item && __instance is not ItemContainer) { __result = false; }
    }

    private static bool IsGear(string id) => id is Armor or Pack or Collar or Tether;
    private static bool CanInstall(Character user) => user == null || (user.IsHuman && !user.Removed &&
        !user.IsDead && !user.IsIncapacitated && !user.IsUnconscious && user.Stun <= 0 && !user.IsRagdolled);

    // Human inventories are affected only for our four IDs. Ordinary clothes, cards and pets keep their rules.
    private static bool Matches(CharacterInventory inv, int index, string id)
    {
        if (inv.Owner is not Character c || index < 0 || index >= inv.Capacity) { return false; }
        if (!Managed(c)) { return !IsGear(id) || inv.SlotTypes[index] == InvSlotType.Any; }
        if (id == Controller) { return false; }
        return index < FirstGear ? index < Right || !IsGear(id) : id == Gear[index - FirstGear];
    }

    private static bool Portable(Item item) => item is { Removed: false, body: { Removed: false } } &&
        item.GetComponent<Pickable>() != null && item.GetComponent<Holdable>()?.Attached != true &&
        item.AllowedSlots.Any(s => s is InvSlotType.RightHand or InvSlotType.LeftHand or BothHands);

    private static void CheckSlot(CharacterInventory __instance, Item item, int i, ref bool __result)
    {
        if (!__result || !Ptc.Active) { return; }
        __result = Matches(__instance, i, Id(item));
        if (__result && i is Right or Left && __instance.Owner is Character c && Managed(c))
        {
            __result = Portable(item) && (Ptc.Mouth(c) is not Item current || current == item);
        }
    }

    private static void CheckPrefab(CharacterInventory __instance, ItemPrefab itemPrefab, int i, ref bool __result)
    {
        if (__result && Ptc.Active) { __result = Matches(__instance, i, itemPrefab?.Identifier.Value); }
    }

    private static bool BeforeIndexed(CharacterInventory __instance, Item item, ref int index, Character user,
                                      bool allowCombine, ref bool __result)
    {
        if (!Ptc.Active || item == null || __instance.Owner is not Character c) { return true; }
        if (!Managed(c) && !IsGear(Id(item))) { return true; }
        __result = false;
        if (index < 0 || index >= __instance.Capacity) { return false; }
        // Let native Combine attempt insertion into an equipped container without permitting a slot swap.
        if (!Matches(__instance, index, Id(item)))
        {
            var target = __instance.GetItemAt(index);
            if (allowCombine && Managed(c) && target?.OwnInventory != null && target != item &&
                index >= FirstGear && (Id(item) != Controller || Id(target) == Tether))
            {
                __result = target.OwnInventory.TryPutItem(item, user);
            }
            return false;
        }
        if (!Managed(c)) { return true; }
        if (index == 9 && !CanInstall(user)) { return false; }
        if (index is Right or Left)
        {
            if (!Portable(item) || Ptc.Mouth(c) is Item held && held != item) { return false; }
            var hand = __instance.SlotTypes[index];
            if (!item.AllowedSlots.Any(s => (s & hand) != 0))
            {
                index = index == Right ? Left : Right;
            }
        }
        return true;
    }

    // Prevent TryPutItemWithAutoEquipCheck from dropping a different item before validating its replacement.
    private static bool BeforeAuto(CharacterInventory __instance, Item item, ref IEnumerable<InvSlotType> allowedSlots,
                                   ref bool __result)
    {
        if (!Ptc.Active || item == null || __instance.Owner is not Character c) { return true; }
        if (IsGear(Id(item))) { allowedSlots = OnlyAny; }
        if (!Managed(c)) { return true; }
        __result = false;
        if (Id(item) == Controller || item.GetComponent<Holdable>()?.Attached == true) { return false; }
        return allowedSlots == null || allowedSlots.Contains(InvSlotType.Any) || Ptc.Mouth(c) == null || Ptc.Mouth(c) == item;
    }

    private static bool BeforeSlots(CharacterInventory __instance, Item item, Character user,
        ref IEnumerable<InvSlotType> allowedSlots, bool createNetworkEvent, bool ignoreCondition,
        bool triggerOnInsertedEffects, bool ignoreStuckInHand, ref bool __result)
    {
        if (!Ptc.Active || item == null || allowedSlots == null || __instance.Owner is not Character c) { return true; }
        string id = Id(item);
        __result = false;
        if (IsGear(id))
        {
            // A null user is the native load path. World pickups never implicitly fit a tether.
            if (!Managed(c) || id == Tether && !CanInstall(user))
            {
                if (!allowedSlots.Contains(InvSlotType.Any)) { return false; }
                allowedSlots = OnlyAny;
            }
            return true;
        }
        if (!Managed(c)) { return true; }
        if (id == Controller || item.GetComponent<Holdable>()?.Attached == true) { return false; }
        bool ordinary = allowedSlots.Contains(InvSlotType.Any) && item.AllowedSlots.Contains(InvSlotType.Any);
        if (ordinary && (__instance.IsInLimbSlot(item, InvSlotType.Any) || __instance.IsAnySlotAvailable(item)))
        {
            allowedSlots = OnlyAny;
            return true;
        }
        // No humanoid hand limbs exist. Preflight both physical slots before detaching a single entity.
        if (!Portable(item) || (!ignoreStuckInHand && item.IsStuckInHandSlot)) { return false; }
        var requested = allowedSlots.FirstOrDefault(s => (s & BothHands) != 0 && item.AllowedSlots.Contains(s));
        if (requested == InvSlotType.None) { return false; }
        if (Ptc.Mouth(c) is Item old)
        {
            __result = old == item;
            return false;
        }
        int first = requested == InvSlotType.LeftHand ? Left : Right;
        if (!__instance.CanBePutInSlot(item, first, ignoreCondition) ||
            (requested == BothHands && !__instance.CanBePutInSlot(item, Left, ignoreCondition))) { return false; }
        insert(__instance, item, first, user, true, createNetworkEvent, triggerOnInsertedEffects);
        if (__instance.GetItemAt(first) != item) { return false; }
        // Match HeldItems and RemoveItem semantics. No second Drop, Equip, OnInserted or copy.
        if (requested == BothHands) { __instance.ForceToSlot(item, Left); }
        __instance.CreateSlots();
        UpdateMouth(c);
        __result = true;
        return false;
    }

    private static void CheckHover(Inventory __instance, ref bool __result)
    {
        if (!__result || !Ptc.Active || __instance.Owner is not Item item || !IsGear(Id(item))) { return; }
        __result = item.ParentInventory?.Owner is Character c && Managed(c) &&
            c.Inventory.GetItemAt(Array.IndexOf(Gear, Id(item)) + FirstGear) == item;
    }

    private static void CheckContainer(ItemInventory __instance, Item item, int i, ref bool __result)
    {
        if (!__result || !Ptc.Active || __instance.Owner is not Item parent) { return; }
        switch (Id(parent))
        {
            case Tether:
                __result = i == 0 && Id(item) == Controller; // Tether additionally checks the binding.
                return;
            case Collar:
                __result = i >= 0 && i < Devices.Length && Id(item) == Devices[i];
                return;
        }
        // Native ItemOwnsSelf already rejects cycles. Also check both halves of a nested transfer:
        // the destination's ancestors and preloaded containers inside the incoming item.
        bool inPack = false;
        for (Item p = parent; p != null; p = p.Container)
        {
            if (Id(p) == Pack) { inPack = true; break; }
        }
        if (!inPack) { return; }
        bool mount = Id(parent) == Pack && (i == PackSize || i == PackSize + 1);
        if (Id(item) == Pack || mount != item.HasTag(CrateTag) || mount && item.OwnInventory == null)
        {
            __result = false;
            return;
        }
        if (item.OwnInventory != null)
        {
            __result = item.OwnInventory.FindItem(it => Id(it) == Pack || it.HasTag(CrateTag), recursive: true) == null;
        }
    }
}
