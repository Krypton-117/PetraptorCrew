using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using System.Xml.Linq;
using Barotrauma;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using static PetraptorCrew.CombatRules;

namespace PetraptorCrew;

internal static partial class Combat
{
    private static readonly Action<CharacterHealth, float> SetMax = AccessTools.PropertySetter(
        typeof(CharacterHealth), nameof(CharacterHealth.MaxVitality)).CreateDelegate<Action<CharacterHealth, float>>();

    private static void AddMaxVitality(CharacterHealth __instance)
    {
        var c = __instance.Character;
        if (!Managed(c)) return;
        // Original has just recomputed the baseline from the prefab, job and campaign.
        SetMax(__instance, __instance.MaxVitality + MaxBonus(Ptc.Has(c, "c1"), Ptc.Has(c, "g2")));
    }

    private static void DeathThreshold(CharacterHealth __instance, ref float __result)
    {
        if (Managed(__instance.Character)) __result = Threshold(__instance.MaxVitality, Ptc.Has(__instance.Character, "g6"));
    }

    private static void EnableTreatment(CharacterHealth __instance, ref bool __result)
    {
        if (Managed(__instance.Character)) __result = true;
    }

    private static IEnumerable<CodeInstruction> AllowRescue(IEnumerable<CodeInstruction> instructions) =>
        ReplaceCall(instructions, AccessTools.PropertyGetter(typeof(Character), nameof(Character.IsPet)), nameof(ExcludedPet));

    // Preserve all the doctor's checks except the unconditional exclusion of pets.
    private static bool ExcludedPet(Character target) => target.IsPet && !(Managed(target) && Ptc.Crew(target));

    private static float StunFactor(Character c) => (Ptc.Plated(c) ? .5f : 1f) * (Ptc.Has(c, "c5") ? .6f : 1f) * (Ptc.Has(c, "e5") ? .8f : 1f);

    private static void DirectStun(Character __instance, ref float newStun, bool allowStunDecrease, bool isNetworkMessage)
    {
        // Stun afflictions already went through GetResistance. Their setter passes both flags as true.
        if (!isNetworkMessage && !allowStunDecrease && newStun > 0f && Managed(__instance))
            newStun *= StunFactor(__instance);
    }

    private static void Resistance(CharacterHealth __instance, AfflictionPrefab afflictionPrefab, ref float __result)
    {
        if (!Ptc.Active || afflictionPrefab == null) return;
        var c = __instance.Character;
        float remaining = 1f;
        if (afflictionPrefab.Identifier == "psychosis" && Ptc.Crew(c) && Aura("g5")) remaining = .5f;
        else if (Ptc.Is(c))
        {
            if (afflictionPrefab.Identifier == "stun") remaining = StunFactor(c);
            else if (afflictionPrefab.Identifier == "electricshock" && Ptc.Plated(c)) remaining = 0f;
            else if (afflictionPrefab.Identifier == "organdamage" && Ptc.Plated(c)) remaining = .8f;
            else
            {
                var w = Classify(afflictionPrefab.Identifier.Value);
                if (!source.Periodic && (Trauma(w) || (w == Wound.Bleed && source.Direct)))
                    remaining = Physical(Guarding(c));
            }
        }
        if (remaining != 1f) __result = 1f - (1f - __result) * remaining;
    }

    // A hit to Head (ID 0) can roll for the jaw, neck and shell together. Only
    // scale the shell joint at the native live, damage-caused multiplier site.
    private static IEnumerable<CodeInstruction> ProtectShellJoints(IEnumerable<CodeInstruction> instructions)
    {
        var body = new List<CodeInstruction>(instructions);
        var parameters = AccessTools.Field(typeof(LimbJoint), nameof(LimbJoint.Params));
        var multiplier = AccessTools.PropertyGetter(typeof(RagdollParams.JointParams), nameof(RagdollParams.JointParams.SeveranceProbabilityModifier));
        int matches = 0;
        for (int i = 1; i < body.Count; ++i)
        {
            if (!body[i].Calls(multiplier) || !body[i - 1].LoadsField(parameters)) continue;
            // Keep the joint on the stack and preserve labels and exception blocks.
            body[i - 1].opcode = OpCodes.Ldarg_0;
            body[i - 1].operand = null;
            body[i].opcode = OpCodes.Call;
            body[i].operand = AccessTools.DeclaredMethod(typeof(Combat), nameof(ShellJoint));
            matches++;
        }
        if (matches != 1) throw new InvalidOperationException($"Combat: expected one joint damage multiplier, found {matches}");
        return body;
    }

    private static float ShellJoint(LimbJoint joint, Character owner)
    {
        float native = joint.Params.SeveranceProbabilityModifier;
        var plate = joint.LimbB;
        if (!Ptc.Shell(plate) || plate.character != owner || !Managed(owner)) return native;
        return ShellChance(native, Ptc.Plated(owner), Ptc.Has(owner, "g1"));
    }

    private enum Treatment { Feast, Trauma, Bleeding }

    private static bool Eligible(Wound w, Treatment mode) => mode switch
    {
        Treatment.Feast => Edible(w),
        Treatment.Trauma => Trauma(w),
        _ => w == Wound.Bleed
    };

    private static bool Treat(CharacterHealth health, Treatment mode, float budget)
    {
        // Never merge different limbs. Zero-strength objects are removed by CharacterHealth.Update.
        bool changed = false;
        while (budget > 0f)
        {
            Affliction chosen = null;
            float cost = 0f;
            bool bleeding = false;
            foreach (var a in health.GetAllAfflictions())
            {
                if (a.Strength <= 0f) continue;
                var w = Classify(a.Identifier.Value);
                if (!Eligible(w, mode)) continue;
                bool bleed = w == Wound.Bleed;
                float total = bleed ? a.Strength * BleedCost : health.GetVitalityDecreaseWithVitalityMultipliers(a, a.Strength);
                if (!(total > 0f) || (bleeding && !bleed) || (bleed == bleeding && total <= cost)) continue;
                chosen = a;
                cost = total;
                bleeding = bleed;
            }
            if (chosen == null) break;
            float before = chosen.Strength;
            chosen.Strength = before - HealStrength(before, cost, budget);
            if (chosen.Strength >= before) break;
            changed = true;
            if (cost >= budget || chosen.Strength > 0f) break;
            budget -= cost;
        }
        return changed;
    }

    private static void Regenerate(CharacterHealth health, float dt)
    {
        bool changed = Treat(health, Treatment.Trauma, .15f * dt);
        changed |= Treat(health, Treatment.Bleeding, .1f * dt * BleedCost);
        if (changed) health.RecalculateVitality();
    }

    // The inherited pet health has five LimbHealth entries without IndicatorSprite.
    // Reuse the native selection fields so drag/drop and the treatment list address the same limb.
    private static Rectangle Region(Rectangle area, int i)
    {
        int h = area.Height / 5;
        return new Rectangle(area.X + 2, area.Y + i * h + 1, Math.Max(1, area.Width - 4), Math.Max(1, h - 2));
    }

    private static void SelectRegion(CharacterHealth __instance, Rectangle drawArea,
        ref int ___highlightedLimbIndex, ref int ___selectedLimbIndex)
    {
        if (!Managed(__instance.Character) || __instance.InventorySlotContainer.Visible) return;
        for (int i = 0; i < 5; i++)
        {
            if (!Region(drawArea, i).Contains(PlayerInput.MousePosition)) continue;
            ___highlightedLimbIndex = i;
            if (PlayerInput.PrimaryMouseButtonClicked()) ___selectedLimbIndex = i;
            break;
        }
    }

    private static void DrawRegions(CharacterHealth __instance, SpriteBatch spriteBatch, Rectangle drawArea,
        int ___highlightedLimbIndex, int ___selectedLimbIndex)
    {
        if (!Managed(__instance.Character) || __instance.InventorySlotContainer.Visible) return;
        Span<float> damage = stackalloc float[5];
        damage.Clear();
        foreach (var a in __instance.GetAllAfflictions())
        {
            if (a.Strength <= 0f || a.Prefab.IsBuff) continue;
            int index = __instance.GetAfflictionLimb(a)?.HealthIndex ?? 0;
            if ((uint)index < 5) damage[index] += __instance.GetVitalityDecreaseWithVitalityMultipliers(a, a.Strength);
        }
        for (int i = 0; i < 5; ++i)
        {
            var r = Region(drawArea, i);
            string name = i switch
            {
                0 => Ptc.L("ptc.ui.torso", "Torso / body"), 1 => Ptc.L("ptc.ui.head", "Head"),
                2 => Ptc.L("ptc.ui.left_leg", "Left leg"), 3 => Ptc.L("ptc.ui.right_leg", "Right leg"), _ => Ptc.L("ptc.ui.tail", "Tail")
            };
            GUI.DrawRectangle(spriteBatch, r, Color.Black * .65f, true);
            GUI.DrawRectangle(spriteBatch, r, i == ___selectedLimbIndex ? Color.Gold :
                i == ___highlightedLimbIndex ? Color.White : Color.SlateGray);
            GUI.DrawString(spriteBatch, new Vector2(r.X + 5, r.Center.Y - GUIStyle.SmallFont.LineHeight / 2),
                damage[i] > 0f ? $"{name}  -{damage[i]:0.#}" : name, damage[i] > 0f ? Color.Salmon : Color.White, font: GUIStyle.SmallFont);
        }
    }
}
