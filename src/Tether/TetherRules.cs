using System;
using System.Globalization;

namespace PetraptorCrew;

// Pure rules. Lengths are HUD metres; the adapter converts speed/extension to sim units.
internal static class TetherRules
{
    internal const float Min = 2f, Max = 8f, Step = .5f, Rate = 2f;
    internal const float Reach = 2f, BreakDistance = 32f;

    internal static float Target(float value) => float.IsFinite(value)
        ? Math.Clamp(MathF.Round(value / Step, MidpointRounding.AwayFromZero) * Step, Min, Max) : Max;

    internal static float ReadLength(string value) =>
        float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float n) && float.IsFinite(n)
            ? Math.Clamp(n, Min, Max) : Max;

    internal static float Reel(float paid, float target, float dt, bool blocked, bool powered)
    {
        if (!powered || !(dt > 0) || !float.IsFinite(dt) || (blocked && target < paid)) return paid;
        return paid + Math.Clamp(target - paid, -Rate * dt, Rate * dt);
    }

    // Unilateral spring + radial damper. Limit both acceleration (via reduced mass)
    // and absolute force. Ramp up only; slack/block must release on this very step.
    internal static float Pull(float stretch, float separating, float a, float b, float previous, float dt)
    {
        if (!(stretch > 0 && a > 0 && b > 0 && dt > 0)) return 0;
        float reduced = 1f / (1f / a + 1f / b);
        float desired = reduced * Math.Clamp(36f * stretch + 9f * separating, 0f, 30f);
        return Math.Min(Math.Min(desired, 1800f), previous + reduced * 120f * dt);
    }

    // Additional dissipative towing resistance on the actively swimming/walking pet.
    // Never modifies cable tension, collider mass, propulsion, or the movement stat.
    internal static float Burden(float outwardSpeed, float mass, float tension, bool towing, bool e5)
    {
        if (!towing || outwardSpeed <= 0 || tension <= 0) return 0;
        float resistance = Math.Min(mass * 1.6f * outwardSpeed, .35f * tension);
        return e5 ? .5f * resistance : resistance;
    }

    internal static bool CanIssue(bool fresh, bool paired, bool saved, bool occupied) =>
        fresh && !paired && !saved && !occupied;

    internal enum Binding { Wait, Bind, Reject }

    internal static Binding CheckIds(string expectedPet, string expectedHolder, string pet, string holder,
        bool petResolved, bool holderResolved)
    {
        if (string.IsNullOrEmpty(pet) || string.IsNullOrEmpty(holder) || !petResolved || !holderResolved)
            return Binding.Wait;
        if (expectedPet != "" && expectedPet != pet || expectedHolder != "" && expectedHolder != holder)
            return Binding.Reject;
        return Binding.Bind;
    }

    internal enum Transfer { Reject, Direct, Recall }

    internal static Transfer Decide(bool actor, bool sameOwner, bool recipient, bool occupied,
        bool accessible, bool nested)
    {
        if (!actor) return Transfer.Reject;
        if (nested) return Transfer.Recall;
        if (sameOwner || (recipient && !occupied && accessible)) return Transfer.Direct;
        return Transfer.Reject;
    }
}
