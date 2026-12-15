using System;
using System.Collections.Generic;
using System.Linq;
using Barotrauma;
using HarmonyLib;
using Microsoft.Xna.Framework;
using static PetraptorCrew.TetherRules;

namespace PetraptorCrew;

internal static partial class Tether
{
    internal static void Install(Harmony h)
    {
        HarmonyMethod Hook(string name, int priority = Priority.Normal) => new(typeof(Tether), name) { priority = priority };
        h.Patch(TetherConstraint.StepMethod, prefix: Hook(nameof(BeforePhysics), Priority.Last));
        Type it = typeof(Item), i = typeof(int), b = typeof(bool), c = typeof(Character);
        var indexed = new[] { it, i, b, b, c, b, b, b, b, b };
        var slots = new[] { it, c, typeof(IEnumerable<InvSlotType>), b, b, b, b, b };
        h.Patch(AccessTools.DeclaredMethod(typeof(CharacterInventory), nameof(CharacterInventory.Update)), postfix: Hook(nameof(ShowSocket)));
        h.Patch(AccessTools.Constructor(it, new[] { typeof(Rectangle), typeof(ItemPrefab), typeof(Submarine), b, typeof(ushort) }),
            postfix: Hook(nameof(Constructed)));
        h.Patch(AccessTools.DeclaredMethod(it, nameof(Item.Drop), new[] { c, b, b, b }), prefix: Hook(nameof(AllowDrop)));
        h.Patch(AccessTools.DeclaredMethod(c, nameof(Character.Unequip), new[] { it }), prefix: Hook(nameof(Stow)));
        h.Patch(AccessTools.DeclaredMethod(c, nameof(Character.Remove), Type.EmptyTypes), prefix: Hook(nameof(Leaving)));
        h.Patch(AccessTools.DeclaredMethod(it, nameof(Item.Remove), Type.EmptyTypes), prefix: Hook(nameof(Removing)));
        h.Patch(AccessTools.DeclaredMethod(typeof(EntitySpawner), nameof(EntitySpawner.AddItemToRemoveQueue)), prefix: Hook(nameof(AllowRemoval)));
        h.Patch(AccessTools.DeclaredMethod(typeof(Inventory), "TrySwapping", new[] { i, it, c, b, b, b }), prefix: Hook(nameof(AllowSwap)));
        h.Patch(AccessTools.DeclaredMethod(typeof(CharacterInventory), nameof(Inventory.TryPutItem), indexed), prefix: Hook(nameof(BeforeIndex), Priority.First));
        h.Patch(AccessTools.DeclaredMethod(typeof(CharacterInventory), nameof(Inventory.TryPutItem), slots), prefix: Hook(nameof(BeforeSlots), Priority.First));
        h.Patch(AccessTools.DeclaredMethod(typeof(CharacterInventory), nameof(CharacterInventory.TryPutItemWithAutoEquipCheck)), prefix: Hook(nameof(BeforeAuto), Priority.First));
        foreach (var signature in new[] { slots, indexed })
            h.Patch(AccessTools.DeclaredMethod(typeof(ItemInventory), nameof(Inventory.TryPutItem), signature), prefix: Hook(nameof(BeforeContainer), Priority.First));
        h.Patch(AccessTools.DeclaredMethod(typeof(ItemInventory), nameof(Inventory.CanBePutInSlot), new[] { it, i, b, b }),
            postfix: Hook(nameof(SocketFilter), Priority.Last));
    }

    private static void Constructed(Item __instance, bool callOnItemLoaded)
    {
        if (internalMove == 0 && Ptc.Active && (IsDevice(__instance) || IsControl(__instance)))
            arrivals.Enqueue((__instance, callOnItemLoaded && IsDevice(__instance)));
    }

    private static bool MatchesSocket(Item gear, Item control)
    {
        if (!IsControl(control)) return false;
        if (byControl.TryGetValue(control, out var l)) return gear == l.Gear;
        if (byGear.TryGetValue(gear, out var attached) && Live(attached.Control)) return control == attached.Control;
        string g = Tag(control, DeviceTag), u = Tag(gear, ControllerTag);
        return (g == "" || g == Tag(gear, DeviceTag)) && (u == "" || u == Tag(control, ControllerTag));
    }

    private static void SocketFilter(ItemInventory __instance, Item item, int i, ref bool __result)
    {
        if (__result && Ptc.Active && __instance.Owner is Item gear && IsDevice(gear))
            __result = i == 0 && MatchesSocket(gear, item);
    }

    private static bool AllowRemoval(Item item)
    {
        if (internalMove != 0 || !InRound || !IsControl(item)) return true;
        return !byControl.TryGetValue(item, out var l) || !Live(l.Gear);
    }

    private static void Leaving(Character __instance)
    {
        if (!InRound || __instance.Removed) return;
        foreach (var l in lines)
        {
            if (!Live(l.Gear)) continue;
            if (l.Holder == __instance || l.Pet == __instance ||
                l.Control?.ParentInventory?.Owner == __instance) Recall(l);
            // Despawn may already have moved the gear into its loot bag. Do not drop it twice.
            if (__instance.IsDead && l.Gear.ParentInventory?.Owner == __instance && Ptc.Is(__instance))
                l.Gear.Drop(__instance, createNetworkEvent: false);
        }
    }

    private static void Removing(Item __instance)
    {
        // EndRound -> SaveInventory -> DeleteAllItems also calls Remove. Never cascade during teardown.
        if (!InRound || (!IsDevice(__instance) && !IsControl(__instance))) return;
        dirty = true;
        if (byGear.TryGetValue(__instance, out var l))
        {
            l.Stop();
            Retire(l.Control);
        }
    }

    private static bool Stow(Character __instance, Item item, ref bool __result)
    {
        if (internalMove != 0 || !InRound || !IsControl(item) || !byControl.ContainsKey(item)) return true;
        // Native Unequip falls back to a bag and then Drop. A full belt should keep the item in hand.
        __result = Acting(__instance) && __instance.HasEquippedItem(item) && item.IsInteractable(__instance) &&
            !item.IsStuckInHandSlot && __instance.TryPutItemInAnySlot(item);
        return false;
    }

    private static bool AllowDrop(Item __instance, Character dropper, bool setTransform)
    {
        // Inventory.PutItem calls Drop(setTransform:false) in the middle of transfers.
        if (!setTransform || internalMove != 0 || !InRound || !IsControl(__instance) || !Live(__instance)) return true;
        if (__instance.ParentInventory?.Owner is Character owner && owner.Removed) return true;
        // Kill drops held items. Keep this controller with its body until another human takes it.
        return Acting(dropper);
    }

    private static bool AllowSwap(Inventory __instance, int index, Item item)
    {
        if (internalMove != 0 || !InRound || item == null || index < 0 || index >= __instance.Capacity) return true;
        if (IsDevice(__instance.Owner as Item) || IsDevice(item.ParentInventory?.Owner as Item)) return false;
        var other = __instance.GetItemAt(index);
        // Native swap empties both slots before calling TryPutItem. Do not let its fallback
        // move a protected object to another owner implicitly. Same-inventory hand swaps are fine.
        if (item.ParentInventory != __instance && (IsControl(item) || IsControl(other))) return false;
        return !IsDevice(other) || Mounted(other) == null;
    }

    private static bool LoadingInto(Inventory dest, Item item, Character actor) => actor == null &&
        (item.ParentInventory == null || item.ParentInventory == dest) &&
        (!byControl.TryGetValue(item, out var l) || l.Loading) && (!byGear.TryGetValue(item, out var g) || g.Loading);

    private static string NestedNotice() => Ptc.L("ptc.ui.carry_controller", "Carry the controller directly. Returned to the tether.");

    private static bool BeforeContainer(ItemInventory __instance, Item item, Character user)
    {
        if (internalMove != 0 || !Ptc.Active) return true;
        var parent = __instance.Owner as Item;
        bool socket = IsDevice(parent);
        if (socket && !MatchesSocket(parent, item)) return false;
        if (!InRound || !IsControl(item) && !IsDevice(item) || LoadingInto(__instance, item, user)) return true;
        if (IsDevice(item)) return Mounted(item) is not Character pet || Acting(user) || user == null && pet.IsDead;
        if (!byControl.TryGetValue(item, out var l) || l.Loading) return false;
        var move = Decide(Acting(user), l.Gear == parent, false, false, false, !socket);
        if (move == Transfer.Direct) return true;
        if (move == Transfer.Recall && item.ParentInventory is CharacterInventory) Recall(l, NestedNotice());
        return false;
    }

    private static bool BeforeIndex(CharacterInventory __instance, Item item, int index, Character user)
    {
        if (internalMove != 0 || !InRound || !IsControl(item) && !IsDevice(item)) return true;
        if (index < 0 || index >= __instance.Capacity) return false;
        if (LoadingInto(__instance, item, user)) return true;
        if (IsControl(item))
        {
            // Dropping on the equipped device icon is also a native Combine into its socket.
            var target = __instance.GetItemAt(index);
            if (IsDevice(target)) return Acting(user) && MatchesSocket(target, item);
            return CanCarry(__instance, item, user);
        }
        if (__instance.SlotTypes[index] == InvSlotType.Card) return CanMount(__instance, user);
        return Mounted(item) == null || Acting(user);
    }

    private static bool BeforeSlots(CharacterInventory __instance, Item item, Character user, ref IEnumerable<InvSlotType> allowedSlots)
    {
        if (internalMove != 0 || !InRound || !IsControl(item) && !IsDevice(item) || LoadingInto(__instance, item, user)) return true;
        if (IsControl(item)) return CanCarry(__instance, item, user);
        if (Mounted(item) != null && !Acting(user)) return false;
        if (!CanMount(__instance, user) && allowedSlots != null)
        {
            allowedSlots = allowedSlots.Where(s => (s & InvSlotType.Card) == 0).ToArray();
            return allowedSlots.Any();
        }
        return true;
    }

    private static bool BeforeAuto(CharacterInventory __instance, Item item, Character user)
    {
        if (internalMove != 0 || !InRound || !IsControl(item) && !IsDevice(item) || LoadingInto(__instance, item, user)) return true;
        if (IsControl(item)) return CanCarry(__instance, item, user);
        return !Ptc.Is(__instance.Owner as Character) || CanMount(__instance, user);
    }

    private static bool CanMount(CharacterInventory dest, Character user) => dest.Owner is Character pet && Ptc.Is(pet) &&
        !pet.IsDead && Acting(user) && Near(user, pet, Reach);

    private static bool CanCarry(CharacterInventory dest, Item control, Character actor)
    {
        if (!byControl.TryGetValue(control, out var l) || l.Loading || l.Returning || !Live(l.Gear)) return false;
        if (dest.Owner is not Character human || !human.IsHuman) return false;
        var pet = Mounted(l.Gear);
        if (pet == null || pet.IsDead) return false;
        bool same = control.ParentInventory == dest;
        var from = control.ParentInventory?.Owner as Character ?? l.Holder ?? pet;
        bool occupied = !same && dest.AllItems.Any(i => i != control && IsControl(i));
        bool near = same || Near(actor, from, Reach) && Near(human, from, Reach) && Near(actor, human, Reach) &&
            (from == pet || Near(human, pet, Max));
        bool legal = Acting(human) && Ptc.Crew(human) && !string.IsNullOrEmpty(Ptc.Id(human));
        if (Decide(Acting(actor), same, legal, occupied, near, false) == Transfer.Direct) return true;
        if (actor == Character.Controlled && l.Warning <= 0)
        {
            l.Warning = 2f;
            Ptc.Notice(Ptc.L("ptc.ui.move_closer", "Move closer to an able human without another tether."));
        }
        return false;
    }
}
