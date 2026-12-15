using System;
using Barotrauma;
using FarseerPhysics;
using FarseerPhysics.Dynamics;
using Microsoft.Xna.Framework;
using static PetraptorCrew.TetherRules;

namespace PetraptorCrew;

internal static partial class Tether
{
    private static float MetresPerSimUnit => ConvertUnits.ToDisplayUnits(1f) * Physics.DisplayToRealWorldRatio;
    private static bool Finite(Vector2 v) => float.IsFinite(v.X) && float.IsFinite(v.Y);

    // In ragdoll the locomotion collider can be disabled and slaved to the main limb.
    private static PhysicsBody AnchorBody(Character c)
    {
        var anim = c?.AnimController;
        if (anim == null) return null;
        static bool Active(PhysicsBody p) => p is { Removed: false, Enabled: true, PhysEnabled: true,
            BodyType: BodyType.Dynamic, FarseerBody.Enabled: true };
        if (Active(anim.Collider) && anim.ColliderControlsMovement) return anim.Collider;
        var limb = anim.MainLimb?.body;
        return Active(limb) ? limb : Active(anim.Collider) ? anim.Collider : null;
    }

    private static TetherFrame Frame(Submarine sub) => sub == null ? default : new(sub.SimPosition, sub.Velocity);

    private static bool Near(Character a, Character b, float metres)
    {
        if (a == b) return true;
        if (a == null || b == null || a.Removed || b.Removed) return false;
        Vector2 p = ConvertUnits.ToSimUnits(a.WorldPosition), q = ConvertUnits.ToSimUnits(b.WorldPosition);
        return Finite(p) && Finite(q) && Vector2.Distance(p, q) * MetresPerSimUnit <= metres &&
            !Obstructed(p, q, a.Submarine, b.Submarine);
    }

    internal static bool Obstructed(Vector2 a, Vector2 b, Submarine first, Submarine second)
    {
        // World ray for terrain, then transform BOTH endpoints into each affected submarine's
        // hidden physics frame. Ignore the exterior proxy: the detailed local fixtures decide.
        static bool Hit(Vector2 from, Vector2 to, bool local) => Submarine.CheckVisibility(from, to,
            ignoreLevel: local, ignoreSubs: true, ignoreSensors: true, ignoreDisabledWalls: true) != null;
        if (Hit(a, b, false)) return true;
        var lo = ConvertUnits.ToDisplayUnits(Vector2.Min(a, b));
        var hi = ConvertUnits.ToDisplayUnits(Vector2.Max(a, b));
        foreach (var sub in Submarine.Loaded)
        {
            if (sub.Removed) continue;
            if (sub != first && sub != second)
            {
                var r = sub.Borders;
                var pos = sub.WorldPosition;
                const float margin = 150f;
                if (hi.X < pos.X + r.Left - margin || lo.X > pos.X + r.Right + margin ||
                    hi.Y < pos.Y + r.Y - r.Height - margin || lo.Y > pos.Y + r.Y + margin) continue;
            }
            var frame = Frame(sub);
            var x = frame.Local(a);
            var y = frame.Local(b);
            if (!Finite(x) || !Finite(y) || Hit(x, y, true)) return true;
        }
        return false;
    }

    // Tick authorizes at most one simulation for a fully resolved line. Recheck ownership
    // after character/inventory updates, before the engine locks the world for integration.
    private static void BeforePhysics(World __instance, float __0)
    {
        if (!started || lines.Count == 0 || __instance != GameMain.World || !__instance.Enabled ||
            __instance.IsLocked || !InRound || GameMain.Instance.Paused || !(__0 > 0) || !float.IsFinite(__0)) return;
        foreach (var l in lines)
        {
            if (!l.Pending) continue;
            l.Pending = false;
            try
            {
                if (!l.Linked || !Live(l.Gear) || !Live(l.Control) || l.Holder.Removed || l.Pet.Removed || l.Pet.IsDead ||
                    Mounted(l.Gear) != l.Pet || l.Control.ParentInventory is not CharacterInventory owner || owner.Owner != l.Holder)
                    continue;
                Simulate(l, __0);
            }
            catch (Exception ex)
            {
                // A failed adapter must not abort World.Step. Commit will return the original
                // controller on the next Tick, outside of this physics callback.
                l.Stop();
                l.Returning = true;
                Warn(l.Gear, string.Format(Ptc.L("ptc.ui.physics_error", "Tether physics failed. Line disabled. {0}"), ex.Message));
            }
        }
    }

    private static void Simulate(Line l, float dt)
    {
        var pet = l.Pet;
        var human = l.Holder;
        var a = AnchorBody(pet);
        var b = AnchorBody(human);
        var previous = l.Last;
        l.Last = default;
        if (a == null || b == null || !pet.Enabled || !human.Enabled ||
            a.FarseerBody.World != GameMain.World || b.FarseerBody.World != GameMain.World)
        {
            // A short disable is normal when changing ragdoll or hull.
            if ((l.Missing += dt) > 2f) Recall(l, Ptc.L("ptc.ui.endpoint_missing", "Tether endpoint unavailable. Controller returned."));
            return;
        }
        l.Missing = 0;
        var petFrame = Frame(a.Submarine);
        var humanFrame = Frame(b.Submarine);
        float metres = MetresPerSimUnit;
        var step = new TetherConstraint(a.FarseerBody, b.FarseerBody, petFrame, humanFrame, dt);
        l.Distance = step.Distance * metres;
        if (!float.IsFinite(step.Predicted) || !float.IsFinite(l.Distance) || !(metres > 0) ||
            l.Distance > BreakDistance || !float.IsFinite(a.Mass + b.Mass) || !(a.Mass > 0 && b.Mass > 0) ||
            a.Submarine?.Removed == true || b.Submarine?.Removed == true || Level.Loaded == null)
        {
            Recall(l, Ptc.L("ptc.ui.unsafe_span", "Unsafe tether span or physics state. Controller returned."));
            return;
        }
        // Include the first step that would use up the slack. No cached ray may authorize a pull.
        l.CheckDelay -= dt;
        bool checkNow = l.CheckDelay <= 0 || Math.Max(step.Distance, step.Predicted) >= l.Paid / metres || l.Target < l.Paid;
        bool blocked = checkNow ? Obstructed(petFrame.World(a.SimPosition), humanFrame.World(b.SimPosition),
            a.Submarine, b.Submarine) : l.Blocked;
        if (checkNow) l.CheckDelay = .2f;
        if (blocked && !l.Blocked && l.Warning <= 0)
        {
            l.Warning = 3f;
            Ptc.Notice(Ptc.L("ptc.ui.obstructed", "Tether obstructed. Open the path, move closer or pay out cable."));
        }
        l.Blocked = blocked;
        bool powered = Acting(human) || pet.AllowInput;
        bool towing = !blocked && pet.AllowInput && !pet.IsRagdolled && !pet.IsForceRagdolled &&
            Vector2.Dot(pet.AnimController.TargetMovement, step.Direction) < -.01f;
        l.Last = step.Solve(ref l.Paid, l.Target, metres, blocked, powered, previous,
            towing, towing && Ptc.Has(pet, "e5"));
    }
}
