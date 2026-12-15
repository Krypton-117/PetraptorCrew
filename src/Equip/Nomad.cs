using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using Barotrauma;
using HarmonyLib;

namespace PetraptorCrew;

internal static partial class Equip
{
    private static readonly Identifier ConditionKey = "condition".ToIdentifier();

    private static void InstallNomad(Harmony h)
    {
        Patch(h, typeof(StatusEffect), "ApplyToProperty", prefix: nameof(CellDebit));
        h.Patch(AccessTools.DeclaredMethod(typeof(Ragdoll), "UpdateHullFlowForces"),
            transpiler: new HarmonyMethod(typeof(Equip), nameof(HullCurrent)));
        h.Patch(AccessTools.DeclaredMethod(typeof(LevelTrigger), "ApplyForce"),
            transpiler: new HarmonyMethod(typeof(Equip), nameof(SeaCurrent)));
    }

    // Scale the original signed amount before vanilla applies delta time or clamps the cell.
    // Verify the exact native effect instance, because damage and charging also touch Condition.
    private static void CellDebit(StatusEffect __instance, ISerializableEntity target, SerializableProperty property, ref object value)
    {
        if (target is not Item cell || cell.ParentInventory?.Owner is not Item device ||
            device.ParentInventory?.Owner is not Item collar || Id(collar) != Collar ||
            collar.ParentInventory?.Owner is not Character c || !Managed(c) || !Ptc.Active ||
            !Ptc.Has(c, "e4") || Ptc.ItemAt(c, "collar") != collar || !cell.HasTag(Battery) ||
            !cell.SerializableProperties.TryGetValue(ConditionKey, out var prop) || property != prop ||
            !__instance.HasTargetType(StatusEffect.TargetType.Contained)) { return; }
        int index = Array.IndexOf(Devices, Id(device));
        if (index < 0 || Device(collar, index) != device || At(device, 0) != cell) { return; }
        float delta = value switch { float f => f, int n => n, _ => 0f };
        if (delta >= 0) { return; }
        foreach (var effect in device.GetStatusEffectsOfType(index == 0 ? ActionType.OnActive : ActionType.OnUse))
        {
            if (effect != __instance) { continue; }
            value = delta * .5f;
            return;
        }
    }

    // Only the two native current producers are patched, never PhysicsBody.ApplyForce.
    private static IEnumerable<CodeInstruction> HullCurrent(IEnumerable<CodeInstruction> instructions)
    {
        var stat = AccessTools.Method(typeof(Character), nameof(Character.GetStatValue));
        int count = 0;
        foreach (var instruction in instructions)
        {
            yield return instruction;
            if (!instruction.Calls(stat)) { continue; }
            count++;
            yield return new CodeInstruction(OpCodes.Ldarg_0);
            yield return CodeInstruction.Call(typeof(Equip), nameof(FlowResistance));
        }
        if (count != 1) { throw new InvalidOperationException("Unexpected hull flow expression"); }
    }

    private static float FlowResistance(float resistance, Ragdoll ragdoll) =>
        Ptc.Has(ragdoll.Character, "e1") && Ptc.Active ? 1f - (1f - Math.Clamp(resistance, 0, 1)) * .5f : resistance;

    private static IEnumerable<CodeInstruction> SeaCurrent(IEnumerable<CodeInstruction> instructions)
    {
        // Native local initialized to 1 before falloff is overwritten when ForceFalloff is true.
        // Scale the final input vector, leaving falloff, velocity caps, mass and fluctuation intact.
        var force = AccessTools.PropertyGetter(typeof(LevelTrigger), nameof(LevelTrigger.Force));
        int count = 0;
        foreach (var i in instructions)
        {
            yield return i;
            if (!i.Calls(force)) { continue; }
            count++;
            yield return new CodeInstruction(OpCodes.Ldarg_0);
            yield return new CodeInstruction(OpCodes.Ldarg_1);
            yield return CodeInstruction.Call(typeof(Equip), nameof(FlowVector));
        }
        if (count < 6) { throw new InvalidOperationException("Unexpected level current expression"); }
    }

    private static Microsoft.Xna.Framework.Vector2 FlowVector(Microsoft.Xna.Framework.Vector2 force, LevelTrigger trigger, PhysicsBody body)
    {
        Character c = body.UserData switch { Character owner => owner, Limb l => l.character, _ => null };
        return c != null && Ptc.Has(c, "e1") && Ptc.Active && c.AnimController.InWater &&
            trigger.GetWaterFlowVelocity() != Microsoft.Xna.Framework.Vector2.Zero ? force * .5f : force;
    }
}
