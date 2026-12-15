using System;
using System.Collections.Generic;
using System.Reflection;
using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace PetraptorCrew;

internal static partial class Equip
{
    private static readonly Identifier LampOn = "ptc_light_on".ToIdentifier();
    private static readonly Identifier ActivePing = "ptc_sonar_active".ToIdentifier();
    private static readonly Identifier SonarName = "sonar".ToIdentifier();
    private static readonly Identifier PropulsionName = "propulsion".ToIdentifier();
    private static readonly Identifier Battery = "mobilebattery".ToIdentifier();
    private static readonly Dictionary<Item, Character> lit = new();
    private static readonly Dictionary<Item, Character> running = new();
    private static readonly List<Item> stale = new();
    private static PropertyInfo sonarMode, motorForce;
    private static object passive, active;
    [ThreadStatic] private static Character pilot;

    private static void InstallDevices(Harmony h)
    {
        // Both component classes are internal in 1.15.38.1. Use the public ItemComponent surface.
        var sonar = typeof(ItemComponent).Assembly.GetType("Barotrauma.Items.Components.Sonar", true);
        sonarRange = (float)AccessTools.Field(sonar, "DefaultSonarRange").GetRawConstantValue();
        sonarMode = AccessTools.Property(sonar, "CurrentMode") ?? throw new MissingMemberException(sonar.FullName, "CurrentMode");
        active = Enum.Parse(sonarMode.PropertyType, "Active");
        passive = Enum.Parse(sonarMode.PropertyType, "Passive");
        var propulsion = typeof(ItemComponent).Assembly.GetType("Barotrauma.Items.Components.Propulsion", true);
        motorForce = AccessTools.Property(propulsion, "Force") ?? throw new MissingMemberException(propulsion.FullName, "Force");
        var fish = typeof(Character).Assembly.GetType("Barotrauma.FishAnimController", true);
        Patch(h, fish, "UpdateSineAnim", prefix: nameof(DriveSwimmer));
        Patch(h, typeof(Character), nameof(Character.IsKeyDown), new[] { typeof(InputType) }, prefix: nameof(PropulsionAim));
    }

    private static bool PropulsionAim(Character __instance, InputType inputType, ref bool __result)
    {
        if (pilot != __instance || inputType != InputType.Aim || !Ptc.Active || !Managed(__instance)) { return true; }
        __result = true;
        return false;
    }

    private static bool Powered(Item device) => device is { Removed: false, IsDisabled: false, IsInRemoveQueue: false, Condition: > 0, body.Removed: false } &&
        At(device, 0) is { IsDisabled: false, IsInRemoveQueue: false, Condition: > 0 } cell && cell.HasTag(Battery);

    private static void SetFlag(Item item, Identifier tag, bool value)
    {
        if (item == null || item.Removed || item.HasTag(tag) == value) { return; }
        if (value) { item.AddTag(tag); } else { item.RemoveTag(tag); }
    }

    private static void UpdateDevices(Character c, Item collar, float dt)
    {
        var lamp = Device(collar, 0);
        var sonar = Device(collar, 1);
        var motor = Device(collar, 2);
        bool ready = Ready(c) && collar.Condition > 0;
        var head = c.AnimController.GetLimb(LimbType.Head);
        var torso = c.AnimController.GetLimb(LimbType.Torso);
        if (Usable(head))
        {
            MoveContained(c, lamp, AnchorPosition(head, 19, 28), head.Rotation);
            MoveContained(c, sonar, AnchorPosition(head, -43, 22), head.Rotation);
        }
        if (lamp != null)
        {
            if (ready && Usable(head) && collar.HasTag(LampOn) && Powered(lamp)) { Illuminate(c, lamp, head, dt); }
            else if (lit.Remove(lamp)) { ReleaseLamp(lamp); }
        }
        // A handheld sonar can keep pinging while inside another container. Park it in passive
        // until its panel is opened, preserving the selected mode on the actual device.
        if (sonar != null && sonar != panel?.Item && sonar.GetComponentByName(SonarName) is ItemComponent sensor &&
            active.Equals(sonarMode.GetValue(sensor)))
        {
            SetFlag(sonar, ActivePing, true);
            sonarMode.SetValue(sensor, passive);
        }
        if (motor == null) { return; }
        if (Usable(torso)) { MoveContained(c, motor, AnchorPosition(torso, -72, -29), torso.Rotation); }
        // Stop even when the engine will skip swimming altogether (stun, ragdoll, dry land).
        if (running.ContainsKey(motor) && !CanDrive(c, collar, motor)) { ReleaseMotor(motor); }
    }

    private static bool CanDrive(Character c, Item collar, Item motor)
    {
        if (!Ready(c) || !c.AllowInput || c.IsClimbing || c.IsKnockedDownOrRagdolled ||
            c.AnimController is not { InWater: true, IsAiming: false, IsAimingMelee: false } anim ||
            anim.Collider is not { Enabled: true, Removed: false } || !Usable(anim.GetLimb(LimbType.Torso)) ||
            collar is not { Removed: false, Condition: > 0 } || !Powered(motor) || !Ptc.Get(c).BoostWanted ||
            Ptc.Get(c).Feeding || Ptc.Get(c).Feigning || c.IsKeyDown(InputType.Aim) || c.IsKeyDown(InputType.Ragdoll)) { return false; }
        Vector2 movement = anim.TargetMovement;
        if (!float.IsFinite(movement.LengthSquared()) || movement.LengthSquared() < .01f) { return false; }
        if (c == Character.Controlled)
        {
            return c.IsKeyDown(InputType.Run) && Ptc.CanUseBar(c) && panel == null && GUI.MouseOn == null &&
                !Inventory.IsMouseOnInventory && Inventory.DraggingItems.Count == 0 && Inventory.DraggingInventory == null;
        }
        return Submarine.CheckVisibility(c.SimPosition, c.SimPosition + Vector2.Normalize(movement) * 2.5f) == null;
    }

    // Called after Character.Update and the native AI steering step, before Ragdoll water drag
    // and World.Step. Using the earlier GameMode hook here would consume stale movement intent.
    private static void DriveSwimmer(AnimController __instance, float deltaTime)
    {
        var c = __instance.Character;
        if (!Managed(c) || !Ptc.Active || !float.IsFinite(deltaTime) || deltaTime <= 0) { return; }
        var collar = Ptc.ItemAt(c, "collar");
        var motor = Device(collar, 2);
        if (motor == null) { return; }
        if (CanDrive(c, collar, motor) && Thrust(c, motor, deltaTime)) { running[motor] = c; }
        else { ReleaseMotor(motor); }
    }

    private static void ReleaseMotor(Item motor)
    {
        if (running.Remove(motor)) { StopMotor(motor); }
    }

    private static void Illuminate(Character c, Item lamp, Limb head, float dt)
    {
        var holder = lamp.GetComponent<Holdable>();
        if (holder == null || lamp.body.Enabled) { return; }
        lit[lamp] = c;
        // The contained body remains disabled. Holdable.Update returns before its OnActive debit
        // in this state. Supply that one native effect here and let both native beam conditionals run.
        if (!holder.IsActive) { holder.IsActive = true; }
        foreach (var light in lamp.GetComponents<LightComponent>())
        {
            light.ParentBody = head.body;
            light.SetLightSourceTransform();
        }
        holder.ApplyStatusEffects(ActionType.OnActive, dt, c);
    }

    private static void ReleaseLamp(Item lamp)
    {
        if (lamp.Removed) { return; }
        bool held = lamp.ParentInventory?.Owner is Character c && c.HasEquippedItem(lamp);
        if (!held && lamp.GetComponent<Holdable>() is Holdable holder) { holder.IsActive = false; }
        foreach (var light in lamp.GetComponents<LightComponent>())
        {
            light.ParentBody = null;
            if (!held) { light.IsActive = false; }
            light.SetLightSourceTransform();
        }
    }

    private static bool Thrust(Character c, Item motor, float dt)
    {
        var component = motor.GetComponentByName(PropulsionName);
        var movement = c.AnimController.TargetMovement;
        if (component == null || !float.IsFinite(movement.LengthSquared()) || movement.LengthSquared() < .0001f ||
            !component.HasRequiredContainedItems(c, false) || pilot != null) { return false; }
        var cursor = c.CursorPosition;
        var direction = Vector2.Normalize(movement);
        float angle = MathF.Atan2(direction.Y, direction.X);
        var collider = c.AnimController.Collider;
        float original = (float)motorForce.GetValue(component);
        float force = GearMovement.ScooterForce(movement.Length(), collider.Mass, collider.Height, collider.Radius, original);
        if (force <= 0 || !float.IsFinite(force) || c.PropulsionSpeedMultiplier <= 0) { return false; }
        var torso = c.AnimController.GetLimb(LimbType.Torso);
        MoveContained(c, motor, AnchorPosition(torso, -72, -29), angle - (motor.body.Dir > 0 ? 0 : MathF.PI));
        // The native component uses the local cursor vector, sets TargetMovement to a unit
        // vector, pushes the collider, plays its loop and debits OnUse once. Scope all overrides.
        try
        {
            motorForce.SetValue(component, force);
            pilot = c;
            c.CursorPosition = c.Position + direction * 200f;
            if (!motor.UseItemComponent(component, dt, c)) { return false; }
            if (motor.AiTarget is { } noise) { noise.SoundRange = noise.MaxSoundRange; }
            return true;
        }
        finally
        {
            pilot = null;
            c.CursorPosition = cursor;
            c.AnimController.TargetMovement = movement;
            motorForce.SetValue(component, original);
        }
    }

    private static void StopMotor(Item motor)
    {
        if (motor.Removed || motor.ParentInventory?.Owner is Character c && c.HasEquippedItem(motor)) { return; }
        var component = motor.GetComponentByName(PropulsionName);
        if (component == null) { return; }
        component.WasUsed = false;
        component.IsActive = false;
        component.StopSounds(ActionType.OnUse);
    }

    private static void ReleaseDetachedDevices()
    {
        ReleaseMissing(lit, 0, ReleaseLamp);
        ReleaseMissing(running, 2, StopMotor);
    }

    private static void ReleaseMissing(Dictionary<Item, Character> map, int slot, Action<Item> release)
    {
        stale.Clear();
        foreach (var (item, c) in map)
        {
            if (!Managed(c) || c.AnimController == null || Device(Ptc.ItemAt(c, "collar"), slot) != item)
            { stale.Add(item); }
        }
        foreach (var item in stale) { map.Remove(item); release(item); }
        stale.Clear();
    }

    private static void ResetDevices()
    {
        foreach (var item in lit.Keys) { ReleaseLamp(item); }
        foreach (var item in running.Keys) { StopMotor(item); }
        lit.Clear();
        running.Clear();
        stale.Clear();
        pilot = null;
    }
}
