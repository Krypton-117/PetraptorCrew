using System;

namespace PetraptorCrew;

internal static class GearMovement
{
    // No equipment inputs. Injury, terrain and native movement limits remain upstream.
    internal static float Factor(bool water, bool fast, bool agile, bool followingBonus, bool hydrodynamics, bool predator)
    {
        float bonus = (agile ? .10f : 0) + (followingBonus ? .10f : 0);
        if (water) { bonus += (hydrodynamics ? .20f : 0) + (fast && predator ? .15f : 0); }
        return 1f + bonus;
    }

    // FishAnimController blends velocity halfway to the input at cruising speed. At equilibrium
    // v = blend - drag(blend)/(60*m), blend = (v + input)/2. Solve for unassisted v,
    // then supply the extra impulse through Propulsion.Use, including the change in water drag.
    // No adjustment to the animation's target, final velocity, external currents or joint forces.
    internal static float ScooterForce(float input, float mass, float height, float radius, float ratedForce)
    {
        float span = height + 2 * radius;
        if (!float.IsFinite(input + mass + span + ratedForce) || input <= 0 || mass <= 0 || span <= 0 || ratedForce <= 0) { return 0; }
        float drag = 4 * span;
        // blend + drag * blend² / (60 * mass) = input (positive quadratic root).
        float blend = 2 * input / (1 + MathF.Sqrt(1 + 4 * drag * input / (60 * mass)));
        float cruise = 1.35f * (2 * blend - input);
        float poweredBlend = (cruise + input) * .5f;
        float force = (cruise - poweredBlend) * mass * 60 + Math.Min(drag * poweredBlend * poweredBlend, mass * 500);
        return Math.Max(0, force) * (ratedForce / 150f);
    }
}
