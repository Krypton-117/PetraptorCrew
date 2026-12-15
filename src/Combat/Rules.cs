using System;

namespace PetraptorCrew;

// No game objects here. These are the rules exercised by verify.ps1.
internal static class CombatRules
{
    internal const float ComboSeconds = 15f, RoarSeconds = 45f, BleedCost = 1f;
    internal const int MaxBites = 4, MaxCombo = 5;
    internal const float FeignDelay = 2f;
    internal enum Wound { Other, Gun, Cut, Blunt, Bite, Bleed, Burn, Deep, Organ }
    internal static Wound Classify(string id) => id?.ToLowerInvariant() switch
    {
        "organdamage"=>Wound.Organ, "gunshotwound"=>Wound.Gun, "lacerations"=>Wound.Cut,
        "blunttrauma"=>Wound.Blunt, "bitewounds"=>Wound.Bite, "bleeding"=>Wound.Bleed,
        "burn"=>Wound.Burn, "explosiondamage"=>Wound.Deep, _=>Wound.Other
    };

    // The host multiplies by the native joint factor and rolls a single sample afterwards.
    internal static float ShellChance(float raw, bool armor, bool g1) => raw * (armor ? .2f : 1f) * (g1 ? .5f : 1f);

    internal static bool WildRaptor(string species) =>
        string.Equals(species, "mudraptor", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(species, "mudraptor_unarmored", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(species, "mudraptor_veteran", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(species, "mudraptor_hatchling", StringComparison.OrdinalIgnoreCase);

    internal static void Advance(Partner p, float dt, bool frenzy)
    {
        p.RoarLeft = Math.Max(0f, p.RoarLeft - dt);
        p.ComboLeft = frenzy ? Math.Max(0f, p.ComboLeft - dt) : 0f;
        if (p.ComboLeft == 0f) p.Combo = 0;
    }

    internal static void Chain(Partner p)
    {
        p.Combo = Math.Clamp(p.Combo + 1, 1, MaxCombo);
        p.ComboLeft = ComboSeconds;
    }

    // Character.Update echoes the pose into input during the stand-up lock.
    // Only a continuous player key hold and the native pose can arm E3.
    internal static bool AdvanceFeign(Partner p, float dt, bool eligible, bool pose, bool held)
    {
        bool previous = p.Feigning;
        if (!eligible || !pose || !held) p.FeignSeconds = 0f;
        else if (dt > 0f && float.IsFinite(dt))
        {
            p.FeignSeconds = Math.Min(FeignDelay, p.FeignSeconds + dt);
            // 120 single-precision 60 Hz steps fall short by about one microsecond.
            if (p.FeignSeconds >= FeignDelay - .000002f) p.FeignSeconds = FeignDelay;
        }
        p.Feigning = p.FeignSeconds >= FeignDelay;
        return !previous && p.Feigning;
    }

    internal static bool Trauma(Wound w) => w is Wound.Gun or Wound.Cut or Wound.Blunt or Wound.Bite or Wound.Deep;
    internal static bool Edible(Wound w) => w is Wound.Bite or Wound.Cut or Wound.Blunt or Wound.Bleed or Wound.Organ;
    internal static float MaxBonus(bool c1, bool g2) => (c1 ? 25f : 0f) + (g2 ? 50f : 0f);
    internal static float Threshold(float max, bool g6) => -max * (g6 ? 4f : 1f);
    internal static float Physical(bool g3) => g3 ? .85f : 1f;
    internal static float Outgoing(Wound w, bool p1, bool p5, bool g4) =>
        1f + (p1 && w is Wound.Bite or Wound.Bleed ? .25f : 0f) + (p5 ? .25f : 0f) + (g4 ? .15f : 0f);
    internal static float Cooldown(float basis, bool p2, int stacks) =>
        basis * (p2 ? .8f : 1f) / (1f + .05f * Math.Clamp(stacks, 0, MaxCombo));
    internal static float BiteInterval(float basis, bool p2, int stacks, bool feedingBite) =>
        Cooldown(feedingBite ? .5f * basis : basis, p2, stacks);
    internal static float Remaining(float seconds, float cap) => float.IsFinite(seconds) ? Math.Clamp(seconds, 0f, cap) : 0f;

    // Each eligible non-bleeding vanilla effect is linear through the origin.
    // Derive its actual cost from the health instance, including limb multipliers.
    internal static float HealStrength(float strength, float cost, float budget) =>
        strength > 0f && cost > 0f && budget > 0f ? strength * Math.Min(1f, budget / cost) : 0f;
}
