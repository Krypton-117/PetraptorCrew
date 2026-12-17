using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection.Emit;
using Barotrauma;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace PetraptorCrew;

internal static partial class Care
{
    // The native timer has already reset and rolled a non-null prefab. Pass the
    // producing PetBehavior alongside the original five queue arguments.
    private static IEnumerable<CodeInstruction> RouteProduction(IEnumerable<CodeInstruction> instructions)
    {
        var spawn = AccessTools.Method(typeof(EntitySpawner), nameof(EntitySpawner.AddItemToSpawnQueue),
            new[] { typeof(ItemPrefab), typeof(Vector2), typeof(float?), typeof(int?), typeof(Action<Item>) });
        int calls = 0;
        foreach (var code in instructions)
        {
            if (!code.Calls(spawn)) { yield return code; continue; }
            calls++;
            code.opcode = OpCodes.Ldarg_1;
            code.operand = null;
            yield return code;
            yield return CodeInstruction.Call(typeof(Care), nameof(Produce));
        }
        if (calls != 1) throw new InvalidOperationException("Unexpected PetBehavior.ItemProduction.Update IL; refusing to install an incompatible rewrite.");
    }

    private sealed class Product
    {
        internal readonly PetBehavior Pet;
        internal readonly ItemPrefab Prefab;
        internal int Count;
        internal Product(PetBehavior pet, ItemPrefab prefab) { Pet = pet; Prefab = prefab; }
    }

    // Reservations contain no item entities. A slot may have several reservations
    // for the same stack, but cannot simultaneously accept two different prefabs.
    private sealed class Batch
    {
        internal readonly EntitySpawner Spawner = Entity.Spawner;
        internal readonly GameSession Session = GameMain.GameSession;
        internal readonly Dictionary<(CharacterInventory Inventory, int Slot), Product> Slots = new();
        internal bool Committing;
    }

    private static Batch pending;
    private static bool reportedFailure;

    private static bool Ordinary(CharacterInventory inv, int index) =>
        index >= 0 && index < inv.Capacity && inv.SlotTypes[index] == InvSlotType.Any &&
        (index < 4 || !Ptc.Is(inv.Owner as Character));

    private static bool Live(EntitySpawner spawner, PetBehavior pet, CharacterInventory inv)
    {
        var c = pet.AIController.Character;
        return spawner == Entity.Spawner && GameMain.GameSession is { IsRunning: true, RoundEnding: false } &&
            c is { Removed: false, IsDead: false, IdFreed: false } && c.AIController == pet.AIController &&
            pet.AIController.PetBehavior == pet && inv != null && inv.Owner == c && c.Inventory == inv &&
            !spawner.IsInRemoveQueue(c) && Owned(c);
    }

    private static void Produce(EntitySpawner spawner, ItemPrefab prefab, Vector2 worldPosition,
        float? condition, int? quality, Action<Item> onSpawned, PetBehavior pet)
    {
        var c = pet.AIController.Character;
        if (!Owned(c))
        {
            spawner.AddItemToSpawnQueue(prefab, worldPosition, condition, quality, onSpawned);
            return;
        }
        var inv = c.Inventory;
        if (!Live(spawner, pet, inv) || prefab == null) return;
        if (pending != null && (pending.Spawner != spawner || pending.Session != GameMain.GameSession)) DiscardProducts();
        if (pending?.Committing == true) return;

        // Native production uses full condition, default quality and no callback.
        // Prefer an existing stack (including a reserved empty slot) over a new slot.
        int destination = -1;
        for (int i = 0; i < inv.Capacity; i++)
        {
            if (!Ordinary(inv, i) || !inv.CanBePutInSlot(prefab, i, prefab.Health, 0)) continue;
            Product reserved = null;
            pending?.Slots.TryGetValue((inv, i), out reserved);
            if (reserved != null && (reserved.Pet != pet || reserved.Prefab != prefab)) continue;
            if (inv.HowManyCanBePut(prefab, i, prefab.Health) <= (reserved?.Count ?? 0)) continue;
            if (reserved != null) { reserved.Count++; return; }
            if (!inv.IsSlotEmpty(i)) { destination = i; break; }
            if (destination < 0) destination = i;
        }
        if (destination < 0) return;
        pending ??= new Batch();
        pending.Slots.Add((inv, destination), new Product(pet, prefab) { Count = 1 });
    }

    private static void CommitProducts(EntitySpawner __instance)
    {
        var batch = pending;
        if (batch == null || batch.Committing) return;
        if (!Ptc.Active || batch.Spawner != Entity.Spawner || batch.Session != GameMain.GameSession)
        {
            DiscardProducts();
            return;
        }
        if (batch.Spawner != __instance) return;
        batch.Committing = true;
        try
        {
            foreach (var (key, product) in batch.Slots)
            {
                for (int i = 0; i < product.Count; i++)
                {
                    if (pending != batch) return;
                    try { CommitOne(batch, product, key.Inventory, key.Slot); }
                    catch (Exception ex)
                    {
                        if (reportedFailure) continue;
                        reportedFailure = true;
                        Ptc.Notice(Ptc.L("ptc.ui.product_failed", "Pet product commit failed: ") + ex.GetType().Name);
                    }
                }
            }
        }
        finally
        {
            if (pending == batch) DiscardProducts();
        }
    }

    private static void CommitOne(Batch batch, Product product, CharacterInventory inv, int index)
    {
        bool Valid() => pending == batch && batch.Session == GameMain.GameSession &&
            Live(batch.Spawner, product.Pet, inv) && Ordinary(inv, index);

        var prefab = product.Prefab;
        if (!Valid() || !inv.CanBePutInSlot(prefab, index, prefab.Health, 0)) return;
        // Same constructor and local coordinates as ItemSpawnInfo.Spawn(Inventory).
        // No world queue, unrestricted inventory search, swap or container combine.
        var item = new Item(prefab, inv.Owner.Position, inv.Owner.Submarine);
        bool committed = false;
        try
        {
            if (!Valid() || item.Removed || item.IsInRemoveQueue || item.ParentInventory != null ||
                !item.AllowedSlots.Contains(InvSlotType.Any) || !inv.CanBePutInSlot(item, index)) return;
            committed = inv.TryPutItem(item, index, allowSwapping: false, allowCombine: false,
                user: null, createNetworkEvent: false) && Valid() && !item.Removed && !item.IsInRemoveQueue &&
                item.ParentInventory == inv && inv.IsInSlot(item, index);
        }
        finally
        {
            if (!committed && !item.Removed && !item.IsInRemoveQueue) item.Remove();
        }
        if (committed) batch.Session.EventManager?.EntitySpawned(item);
    }

    private static void CancelProducts(EntitySpawner __instance)
    {
        if (pending?.Spawner == __instance) DiscardProducts();
    }

    private static void DiscardProducts() => pending = null;
}
