using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Barotrauma;
using Barotrauma.Items.Components;
using FarseerPhysics;
using HarmonyLib;
using Microsoft.Xna.Framework;
using static PetraptorCrew.Ptc;

namespace PetraptorCrew;

internal static partial class Actions
{
    // Owned by the same round-local actor as the attack. Never retain a corpse or an
    // input across a change of selection, even if the next character reuses its ID.
    private sealed class Grip
    {
        internal double Request = -1, Dragged = -1;
        internal Character Body;
        internal bool Corpse, Manual, Fresh = true;
        internal Vector2 Offset;
    }
    private static readonly ConditionalWeakTable<Actor, Grip> grips = new();

    private static void InstallMouth(Harmony h)
    {
        void Hook(Type type, string method, string before = null, string after = null, string il = null)
        {
            var original = AccessTools.DeclaredMethod(type, method) ?? throw new MissingMethodException(type.FullName, method);
            HarmonyMethod Patch(string name) => name == null ? null : new HarmonyMethod(typeof(Actions), name);
            h.Patch(original, prefix: Patch(before), postfix: Patch(after), transpiler: Patch(il));
        }
        var fish = typeof(Character).Assembly.GetType("Barotrauma.FishAnimController", true);
        Hook(typeof(Character), "get_CanEat", after: nameof(ConsumptionAccess));
        Hook(typeof(Character), nameof(Character.CanBeDraggedBy), nameof(GrabAccess));
        Hook(typeof(Character), nameof(Character.DoInteractionUpdate), nameof(ReadGrab), nameof(ToggleGrip));
        Hook(typeof(Character), "set_SelectedCharacter", nameof(SelectionChanged));
        Hook(typeof(EnemyAIController), "UpdateEating", il: nameof(MealApproach));
        Hook(typeof(Character), nameof(Character.Control), il: nameof(GripRange));
        Hook(typeof(CharacterInventory), nameof(CharacterInventory.TryPutItemWithAutoEquipCheck), nameof(PickIntoMouth));
        Hook(fish, "CanDrag", nameof(AllowPreyFlip));
        Hook(fish, nameof(AnimController.DragCharacter), nameof(DragOrEat), il: nameof(NativeMeal));
    }

    // OtherInterface also blocks on SelectedCharacter. During a grip that is the
    // intended target, but the selected inventory, health window and UI still own clicks.
    private static bool MouthInputBusy(Character c) => c.SelectedCharacter == null ? InputBusy(c) :
        c != viewer || expanded || quiet > 0 || OverUI() || GameMain.Instance.Paused || GUI.DisableHUD ||
        CharacterHUD.HideHUD || GUI.InputBlockingMenuOpen || ModalOpen() || Character.DisableControls ||
        CrewManager.IsCommandInterfaceOpen || ConversationAction.IsDialogOpen || GUI.KeyboardDispatcher.Subscriber != null ||
        CharacterHealth.OpenHealthWindow != null || Inventory.DraggingItems.Count > 0 || Inventory.DraggingInventory != null ||
        c.SelectedItem != null || c.ShowInteractionLabels || c == sonarUser && Timing.TotalTime <= sonarUntil;

    private static bool NearMeal(Character c, Character target) =>
        MouthPoint(c, out var mouth) && GripContact(c, target, mouth, false, out _);

    private static bool SelectionChanged(Character __instance, Character __0)
    {
        var c = __instance;
        if (!Managed(c)) return true;
        if (__0 != null && c != Character.Controlled && !NearMeal(c, __0))
        {
            if (c.SelectedCharacter == __0) c.DeselectCharacter();
            return false;
        }
        if (c.SelectedCharacter == __0) return true;
        Get(c).Feeding = false;
        if (actors.TryGetValue(c, out var a))
        {
            grips.Remove(a);
            CancelStrike(a);
            a.HeldAttack = a.HeldRam = false;
        }
        if (c == Character.Controlled) swallowShoot = true;
        return true;
    }

    // Vanilla's land test is signed (delta.X > range). For a distant target on
    // the left, rejecting SelectCharacter alone would strand the AI in place.
    // Gate only the first visibility branch. Its seek/doors/avoidance code still
    // reads the real visibility and retains the same SelectedAiTarget and memory.
    private static bool MealInReach(bool visible, EnemyAIController ai)
    {
        var c = ai.Character;
        if (!Managed(c) || c == Character.Controlled || ai.SelectedAiTarget?.Entity is not Character target) return visible;
        if (visible && NearMeal(c, target)) return true;
        if (c.SelectedCharacter == target) c.DeselectCharacter();
        return false;
    }

    private static IEnumerable<CodeInstruction> MealApproach(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        var seen = AccessTools.Field(typeof(EnemyAIController), "canSeeTarget");
        int i = code.FindIndex(op => op.LoadsField(seen));
        if (i < 0 || i + 1 >= code.Count || (code[i + 1].opcode != OpCodes.Brfalse && code[i + 1].opcode != OpCodes.Brfalse_S))
            throw new InvalidOperationException("Unexpected EnemyAIController.UpdateEating visibility branch");
        code.InsertRange(i + 1, new[] { new CodeInstruction(OpCodes.Ldarg_0),
            new CodeInstruction(OpCodes.Call, AccessTools.DeclaredMethod(typeof(Actions), nameof(MealInReach))) });
        return code;
    }

    // Control also drops targets based on distance from the carrier's centre. Its
    // single automatic release must not undo a verified grip on a large body's edge.
    private static IEnumerable<CodeInstruction> GripRange(IEnumerable<CodeInstruction> instructions)
    {
        var release = AccessTools.DeclaredMethod(typeof(Character), nameof(Character.DeselectCharacter));
        int sites = 0;
        foreach (var op in instructions)
        {
            if (op.Calls(release))
            {
                sites++;
                op.opcode = OpCodes.Call;
                op.operand = AccessTools.DeclaredMethod(typeof(Actions), nameof(ReleaseOutOfReach));
            }
            yield return op;
        }
        if (sites != 1) throw new InvalidOperationException($"Unexpected automatic release count: {sites}");
    }

    private static void ReleaseOutOfReach(Character c)
    {
        if (!Managed(c) || !MouthPoint(c, out var mouth) || !GripContact(c, c.SelectedCharacter, mouth, true, out _))
            c.DeselectCharacter();
    }

    // Consume just the configurable Grab hit before vanilla can grab/deselect twice.
    // DoInteractionUpdate still refreshes the native focus and all other interactions.
    private static void ReadGrab(Character __instance, out bool __state)
    {
        var c = __instance;
        __state = c == Character.Controlled && Managed(c) && c.IsKeyHit(InputType.Grab);
        if (!__state) return;
        c.ClearInput(InputType.Grab);
        __state = !c.DisableInteract && !c.DisableFocusingOnEntities && !MouthInputBusy(c) &&
            Able(c) && !c.IsClimbing && !c.IsKeyDown(InputType.Ragdoll);
    }

    private static void ToggleGrip(Character __instance, bool __state)
    {
        var c = __instance;
        if (!__state || c != Character.Controlled || MouthInputBusy(c)) return;
        var a = State(c);
        if (!a.Manual) TakeControl(c, a);
        CancelStrike(a);
        swallowShoot = true;
        if (c.SelectedCharacter != null) { c.DeselectCharacter(); return; }
        if (Ptc.Mouth(c) is { } held) { held.Drop(c); return; }
        if (!MouthPoint(c, out var mouth)) return;

        // Vanilla focus excludes non-draggable species and tests their centre. Scan
        // only on the key edge, so even a tail belonging to a giant can be selected.
        Character best = null;
        float score = float.PositiveInfinity;
        foreach (var other in Character.CharacterList)
        {
            if (other == c || !other.Enabled || other.Removed || other.InvisibleTimer > 0 || other.AnimController == null) continue;
            float pointer = PointerDistance(other, c.CursorWorldPosition);
            // Simplified creatures have no selectable limbs in the native focus pass.
            if (!float.IsFinite(pointer) && other.AnimController.Collider is { Removed: false, Enabled: true } collider &&
                SurfaceGapSquared(collider, c.CursorWorldPosition - other.WorldPosition) <= .0025f)
                pointer = ConvertUnits.ToSimUnits(c.CursorWorldPosition - other.WorldPosition).LengthSquared();
            if (!float.IsFinite(pointer) && (other != c.FocusedCharacter || c.FocusedItem != null)) continue;
            if (!float.IsFinite(pointer)) pointer = float.MaxValue;
            if (pointer >= score || !GripContact(c, other, mouth, false, out _)) continue;
            score = pointer;
            best = other;
        }
        if (best != null) c.SelectCharacter(best);
        else GrabItem(c, c.FocusedItem, mouth);
    }

    private const InvSlotType Hands = InvSlotType.LeftHand | InvSlotType.RightHand;
    [ThreadStatic] private static Item mouthPickup;
    private static void GrabItem(Character c, Item item, Vector2 mouth)
    {
        if (item is not { Removed: false, IsInRemoveQueue: false, ParentInventory: null, body: { Removed: false, Enabled: true } } ||
            c.Inventory == null || !c.CanInteractWith(item, checkLinked: false) || CampaignMode.BlocksInteraction(item.CampaignInteractionType) ||
            item.GetComponent<Holdable>()?.Attached == true || SurfaceGapSquared(item.body, mouth - item.WorldPosition) > 1f ||
            Tether.Obstructed(ConvertUnits.ToSimUnits(mouth), ConvertUnits.ToSimUnits(item.WorldPosition), c.Submarine, item.Submarine)) return;
        // Do not start a deferred detach/pick which could complete after control or
        // mouth ownership changes. Loose attachables run OnPicked synchronously.
        var pick = item.GetComponents<Pickable>().FirstOrDefault(p => p.CanBePicked && CanPickPart(p) &&
            (p.PickingTime <= 0 || p is Holdable { Attachable: true, Attached: false }) &&
            p.AllowedSlots.Any(s => s is InvSlotType.LeftHand or InvSlotType.RightHand or Hands) && p.HasRequiredItems(c, false));
        if (pick == null) return;
        // Preserve Pickable's checks, ownership, stack and OnPicked handling. Only
        // the requested entity is routed to Equip's one/two-slot mouth transaction.
        try { mouthPickup = item; pick.Pick(c); }
        finally { mouthPickup = null; }
    }

    private static void PickIntoMouth(Item item, Character user, ref IEnumerable<InvSlotType> allowedSlots)
    {
        if (mouthPickup != null && item == mouthPickup && Managed(user) && allowedSlots != null)
            allowedSlots = allowedSlots.Where(s => s is InvSlotType.LeftHand or InvSlotType.RightHand or Hands).ToArray();
    }

    private static bool MouthPoint(Character c, out Vector2 mouth)
    {
        mouth = default;
        if (!Able(c) || c.IsClimbing || Get(c).Feigning || Ptc.Mouth(c) != null ||
            c.AnimController.GetLimb(LimbType.Head) is not { Removed: false, IsSevered: false, body.Removed: false } head) return false;
        mouth = c.AnimController.SimplePhysicsEnabled ? c.WorldPosition :
            ConvertUnits.ToDisplayUnits(c.AnimController.GetMouthPosition(head) ?? head.SimPosition) + (c.Submarine?.Position ?? Vector2.Zero);
        return true;
    }

    // Evaluate the actual surface, without any species, team or mass cut-off. The
    // small separation allowance while pulling does not authorize an attack.
    private static bool GripContact(Character c, Character target, Vector2 mouth, bool pulling, out Vector2 offset)
    {
        offset = default;
        if (target == null || target == c || target.Removed || !target.Enabled || target.IdFreed ||
            target.AnimController is not { } anim || Entity.Spawner?.IsInRemoveQueue(target) == true) return false;
        float nearest = float.PositiveInfinity;
        Vector2 anchor = target.WorldPosition;
        if (!anim.SimplePhysicsEnabled) foreach (var part in anim.Limbs)
        {
            if (part.Removed || part.IsSevered || part.Params.IgnoreCollisions || part.body is not { Removed: false, Enabled: true }) continue;
            var gap = SurfaceOffset(part.body, mouth - part.WorldPosition);
            float size = gap.LengthSquared();
            if (size >= nearest) continue;
            nearest = size;
            offset = gap;
            anchor = part.WorldPosition;
        }
        if (float.IsPositiveInfinity(nearest) && anim.Collider is { Removed: false, Enabled: true } collider)
        {
            offset = SurfaceOffset(collider, mouth - anchor);
            nearest = offset.LengthSquared();
        }
        float reach = Math.Max(1f, c.AnimController.GetLimb(LimbType.Head).body.GetMaxExtent());
        if (pulling) reach += .35f;
        if (!(nearest <= reach * reach)) return false;
        var start = ConvertUnits.ToSimUnits(mouth);
        // CheckVisibility discards rays shorter than 0.1 simulation units. If
        // touching, probe to the limb centre rather than issuing a zero-length ray.
        var end = nearest < .01f ? ConvertUnits.ToSimUnits(anchor) : start - offset;
        return !Tether.Obstructed(start, end, c.Submarine, target.Submarine);
    }

    private static bool GrabAccess(Character __instance, Character character, ref bool __result)
    {
        if (!Managed(character)) return true;
        __result = MouthPoint(character, out var mouth) && GripContact(character, __instance, mouth, false, out _);
        return false;
    }

    // CanDrag is used by FishAnimController.Mirror to teleport prey across the carrier.
    private static bool AllowPreyFlip(AnimController __instance, ref bool __result)
    {
        if (!Managed(__instance.Character)) return true;
        __result = false;
        return false;
    }

    private static void Pull(Character c, Character target, Vector2 offset)
    {
        float distance = offset.Length();
        if (distance <= .05f) return;
        static PhysicsBody Anchor(AnimController anim) => anim.ColliderControlsMovement && anim.Collider.Enabled ?
            anim.Collider : anim.MainLimb?.body;
        var a = Anchor(c.AnimController);
        var b = Anchor(target.AnimController);
        if (a is not { Enabled: true, Removed: false } || b is not { Enabled: true, Removed: false }) return;
        Vector2 dir = offset / distance;
        var relative = a.LinearVelocity - b.LinearVelocity;
        if (c.Submarine != target.Submarine)
            relative += (c.Submarine?.Velocity ?? Vector2.Zero) - (target.Submarine?.Velocity ?? Vector2.Zero);
        var force = dir * ActionInput.GripForce(distance, Vector2.Dot(relative, dir), a.Mass, b.Mass);
        a.ApplyForce(-force);
        b.ApplyForce(force);
    }

    private static Grip GripFor(Actor a, Character target)
    {
        var grip = grips.GetOrCreateValue(a);
        // SelectedBy can also modify the backing field without going through the setter.
        if (grip.Body != target)
        {
            grip.Body = target;
            grip.Request = -1;
            grip.Fresh = true;
        }
        return grip;
    }

    // Called only on the aim/shoot chord or after the native AI has chosen this
    // specific meal. A selection alone never grants permission to eat.
    private static void FeedSelected(Character c, Character target, float dt)
    {
        if (!Managed(c) || target == null || !(dt > 0) || !float.IsFinite(dt) || GameMain.Instance.Paused) return;
        var a = State(c);
        var p = Get(c);
        bool manual = c == Character.Controlled;
        bool ordered = !manual && p.Order == "eat" && p.Target == target;
        if (!manual && (!target.IsDead && !ordered || !LegalPrey(c, target, true))) return;
        if (c.SelectedCharacter != target && !(ordered && c.SelectedCharacter == null)) return;
        if (!MouthPoint(c, out var mouth) || !GripContact(c, target, mouth, false, out _))
        {
            p.Feeding = false;
            CancelStrike(a);
            return;
        }
        if (c.SelectedCharacter == null) c.SelectCharacter(target);
        if (c.SelectedCharacter != target) return;
        var grip = GripFor(a, target);
        if (grip.Request == Timing.TotalTimeUnpaused) return;
        grip.Request = Timing.TotalTimeUnpaused;
        grip.Manual = manual;
        grip.Corpse = target.IsDead; // latch before damage: a lethal hit cannot authorize a second meal
        p.BoostWanted = false;
        if (grip.Corpse)
        {
            CancelStrike(a);
            p.Feeding = !target.IsMachine && p.Recovery <= 0;
            return; // FishAnimController advances its native clock in UpdateAnim
        }
        if (a.Strike != null && (a.Victim != target || a.Obstacle != null || IsKick(a.Strike) || RamLimb(a.Strike)))
            CancelStrike(a);
        var limb = a.Strike ?? Ready(c, feeding: true);
        p.Feeding = limb != null;
        if (limb != null) Strike(c, a, limb, target, dt);
    }

    private static void ConsumptionAccess(Character __instance, ref bool __result)
    {
        if (Managed(__instance)) __result = Get(__instance).Feeding && __instance.SelectedCharacter is { IsDead: true, IsMachine: false } &&
            actors.TryGetValue(__instance, out var a) && grips.TryGetValue(a, out var grip) &&
            grip.Corpse && grip.Body == __instance.SelectedCharacter && grip.Manual == (__instance == Character.Controlled) &&
            grip.Request == Timing.TotalTimeUnpaused;
    }

    private static bool DragOrEat(AnimController __instance, Character target, float deltaTime, ref float ___eatTimer)
    {
        var c = __instance.Character;
        if (!Managed(c)) return true;
        if (target == null || c.SelectedCharacter != target || !(deltaTime > 0) || GameMain.Instance.Paused) return false;
        var a = State(c);
        var grip = GripFor(a, target);
        if (grip.Dragged == Timing.TotalTimeUnpaused) return false;
        grip.Dragged = Timing.TotalTimeUnpaused;
        bool requested = grip.Request == grip.Dragged && grip.Manual == (c == Character.Controlled);
        if (!MouthPoint(c, out var mouth) || !GripContact(c, target, mouth, true, out grip.Offset) ||
            c != Character.Controlled && (!requested || !LegalPrey(c, target, true)))
        {
            c.DeselectCharacter();
            return false;
        }
        // SelectedBy is just the last of potentially many selectors in vanilla.
        // Each eater owns only its own grip. The removal queue closes a shared body.
        Pull(c, target, grip.Offset);
        if (!requested || !grip.Corpse || !c.CanEat || Get(c).Recovery > 0) return false;
        if (grip.Fresh) { ___eatTimer = 0f; grip.Fresh = false; }
        return true;
    }

    private static bool FishPartner(AnimController anim) => Managed(anim.Character);
    private static Vector2 MealOffset(AnimController anim) => -grips.GetOrCreateValue(State(anim.Character)).Offset;

    private static bool ConfirmBite(bool success, AnimController anim, Character body)
    {
        var c = anim.Character;
        if (!success || !Managed(c)) return success;
        if (c == Character.Controlled) State(c).ImpactUntil = Timing.TotalTime + .12;
#if !MODULE_TEST
        Combat.FeastBite(c, body);
#endif
        return true;
    }

    private static bool LastBite(AnimController anim, Character body)
    {
        if (!Managed(anim.Character)) return true;
        if (body.Removed || body.IdFreed || !body.IsDead || Entity.Spawner == null || Entity.Spawner.IsInRemoveQueue(body)) return false;
        if (body.Inventory is { } inventory)
        {
            // Character.Remove queues every remaining root (including its children)
            // for deletion. Drop roots once, keeping container contents and IDs intact.
            foreach (var item in inventory.AllItems.Distinct().ToArray())
                if (!item.Removed && item.ParentInventory == inventory)
                    item.Drop(body, createNetworkEvent: false, ignoreStuckInHand: true);
            if (inventory.AllItems.Any() || Entity.Spawner.IsInRemoveQueue(body)) return false;
        }
        return ConfirmBite(true, anim, body);
    }

    // 1.15.38.1: enter vanilla DragCharacter after its centre-only visibility and
    // distance checks. Our prefix checked the actual limb in both submarine frames.
    // Keep EatingSpeed / (sqrt(mass) * 10), eatTimer, head/jaw animation, OnEating,
    // gore, the native whole-cycle gate, joint selection and final removal/OnEat.
    private static IEnumerable<CodeInstruction> NativeMeal(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
    {
        var code = instructions.ToList();
        var fish = typeof(Character).Assembly.GetType("Barotrauma.FishAnimController", true);
        int Find(int from, Func<CodeInstruction, bool> match)
        {
            int i = code.FindIndex(from, op => match(op));
            if (i < 0) throw new MissingMethodException($"Unexpected FishAnimController.DragCharacter after {from}");
            return i;
        }
        int gate = Find(0, op => op.Calls(AccessTools.PropertyGetter(typeof(GameMain), nameof(GameMain.NetworkMember))));
        int mass = Find(gate, op => op.Calls(AccessTools.PropertyGetter(typeof(CharacterParams), nameof(CharacterParams.EatingSpeed)))) - 3;
        int delta = code.FindLastIndex(mass, op => op.Calls(AccessTools.Method(typeof(Vector2), "op_Subtraction"))) + 1;
        int pull = Find(mass, op => op.StoresField(AccessTools.Field(fish, "eatTimer"))) + 1;
        int motion = Find(pull, op => op.Calls(AccessTools.PropertyGetter(typeof(Ragdoll), nameof(Ragdoll.InWater)))) - 1;
        int last = Find(motion, op => op.Calls(AccessTools.PropertyGetter(typeof(Ragdoll), nameof(Ragdoll.Mass)))) - 1;
        int severed = Find(last, op => op.Calls(AccessTools.Method(typeof(Ragdoll), nameof(Ragdoll.SeverLimbJoint)))) + 1;
        if (delta <= gate || !code[delta].IsStloc() || code[mass].opcode != OpCodes.Ldarg_0 ||
            code[motion].opcode != OpCodes.Ldarg_0 || code[last].opcode != OpCodes.Ldarg_0 ||
            code[severed].opcode != OpCodes.Pop) throw new InvalidOperationException("Unexpected native eating branches");

        CodeInstruction Call(string name) => new(OpCodes.Call, AccessTools.DeclaredMethod(typeof(Actions), name));
        Label Mark(int i) { var label = generator.DefineLabel(); code[i].labels.Add(label); return label; }
        // The non-null head check branches here, rather than falling through.
        var entry = new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(code[gate]);
        var vanilla = Mark(gate);
        var begin = Mark(mass);
        var animate = Mark(motion);
        var consume = Mark(last);
        for (int i = 0; i < code.Count; i++)
        {
            if (i == gate)
            {
                yield return entry;
                yield return Call(nameof(FishPartner));
                yield return new CodeInstruction(OpCodes.Brfalse, vanilla);
                yield return new CodeInstruction(OpCodes.Ldarg_0);
                yield return Call(nameof(MealOffset));
                yield return new CodeInstruction(code[delta].opcode, code[delta].operand);
                yield return new CodeInstruction(OpCodes.Br, begin);
            }
            if (i == pull)
            {
                // Already applied a two-way force. Skip vanilla's unilateral MoveToPos.
                yield return new CodeInstruction(OpCodes.Ldarg_0);
                yield return Call(nameof(FishPartner));
                yield return new CodeInstruction(OpCodes.Brtrue, animate);
            }
            if (i == last)
            {
                yield return new CodeInstruction(OpCodes.Ldarg_0);
                yield return new CodeInstruction(OpCodes.Ldarg_1);
                yield return Call(nameof(LastBite));
                yield return new CodeInstruction(OpCodes.Brtrue, consume);
                yield return new CodeInstruction(OpCodes.Ret);
            }
            if (i == severed)
            {
                yield return new CodeInstruction(OpCodes.Ldarg_0);
                yield return new CodeInstruction(OpCodes.Ldarg_1);
                yield return Call(nameof(ConfirmBite));
            }
            yield return code[i];
        }
    }
}
