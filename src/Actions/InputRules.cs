using System;
using Barotrauma;
namespace PetraptorCrew;

internal enum BodyAction { None, Bite, Kick, Ram }

internal static class ActionInput
{
    // Nonmodal side notices only own their actual mouse footprint, via GUI.MouseOn.
    internal static bool Blocks(GUIMessageBox.Type kind) => kind is not
        (GUIMessageBox.Type.Hint or GUIMessageBox.Type.InGame or GUIMessageBox.Type.Vote);

    internal static bool WithinAim(float along, float lateral, float reach, bool forgiving) =>
        along >= -10f && along <= reach + (forgiving ? 65f : 45f) && lateral <= (forgiving ? 70f : 55f);

    // Relative to the current body's own DamageRange. Keep each native attack and its cooldown intact.
    internal static float ReachFactor(BodyAction action) => action switch
    {
        BodyAction.Bite => 1.45f, BodyAction.Ram => 1.60f, BodyAction.Kick => 1.35f, _ => 1f
    };

    // Never substitute a different kind of attack while the chosen limb cools down.
    internal static BodyAction Choose(bool occupied, bool water, bool grounded, bool feeding, bool ram = false)
    {
        if (!occupied) return ram && !feeding ? BodyAction.Ram : BodyAction.Bite;
        return grounded && !water && !feeding ? BodyAction.Kick : BodyAction.None;
    }

    // Short, tension-only link in simulation units. The same force acts on both bodies.
    // Reduced mass keeps a tiny limb stable and lets a large animal pull the carrier back.
    internal static float GripForce(float distance, float separationSpeed, float carrierMass, float targetMass)
    {
        if (distance <= .05f || carrierMass <= 0 || targetMass <= 0) return 0;
        float reduced = carrierMass / (1f + carrierMass / targetMass);
        return reduced * Math.Clamp((distance - .05f) * 180f + separationSpeed * 22f, 0f, 80f);
    }

    // The UI may mask Character.Shoot while the physical binding is still down.
    // Require a fresh press after a drag, a menu or a click begun without aiming.
    internal static bool Trigger(bool aim, bool shoot, bool held, bool blocked, ref bool swallowed)
    {
        if (!held) swallowed = false;
        else if (blocked || !aim || !shoot) swallowed = true;
        return aim && shoot && held && !blocked && !swallowed;
    }
}
