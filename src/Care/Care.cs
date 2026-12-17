using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection.Emit;
using Barotrauma;
using HarmonyLib;
using Microsoft.Xna.Framework.Graphics;

namespace PetraptorCrew;

internal static partial class Care
{
    internal static void Install(Harmony h)
    {
        static HarmonyMethod Patch(string name) => new(typeof(Care), name);
        var production = AccessTools.Inner(typeof(PetBehavior), "ItemProduction")
            ?? throw new MissingMemberException("PetBehavior.ItemProduction");
        h.Patch(AccessTools.Method(production, "Update", new[] { typeof(PetBehavior), typeof(float) }),
            transpiler: Patch(nameof(RouteProduction)));
        h.Patch(AccessTools.Method(typeof(EntitySpawner), nameof(EntitySpawner.ProcessAll), new[] { typeof(bool) }),
            postfix: Patch(nameof(CommitProducts)));
        h.Patch(AccessTools.Method(typeof(EntitySpawner), nameof(EntitySpawner.Reset), Type.EmptyTypes),
            prefix: Patch(nameof(CancelProducts)));
        h.Patch(AccessTools.Method(typeof(PetBehavior), nameof(PetBehavior.Update), new[] { typeof(float) }),
            transpiler: Patch(nameof(UpdateCare)));
        h.Patch(AccessTools.Method(typeof(PetBehavior), nameof(PetBehavior.Play), new[] { typeof(Character) }),
            prefix: Patch(nameof(Play)));
        h.Patch(AccessTools.Method(typeof(Character), nameof(Character.PlaySound),
            new[] { typeof(CharacterSound.SoundType), typeof(float), typeof(float) }), prefix: Patch(nameof(Sound)));
    }

    private static bool Owned(Character c) => Ptc.Active && c != null && Ptc.OwnedPet(c);
    private static bool Managed(Character c) => Ptc.Active && Ptc.Is(c) && Ptc.OwnedPet(c);

    // Only replace writes inside Update. Keep the native rates, OnEat, owner cleanup,
    // cooldown, food AI and all production timers intact, including on ownership loss.
    private static void SetHunger(PetBehavior pet, float value)
    {
        bool owned = Owned(pet.AIController.Character);
        pet.Hunger = owned ? 0f : value;
        if (!owned) ForgetFood(pet);
    }

    private static void SetHappiness(PetBehavior pet, float value) =>
        pet.Happiness = Owned(pet.AIController.Character) ? 100f : value;

    // Hide selection only from pet play physics. Do not touch the real selection,
    // medical window, stun, ragdoll or velocity, even for a previously tossed pet.
    private static Character PlaySelector(Character c) => Managed(c) ? null : c.SelectedBy;
    private static float? PlayHeight(float? y, PetBehavior pet) =>
        y.HasValue && Managed(pet.AIController.Character) ? null : y;

    private static IEnumerable<CodeInstruction> UpdateCare(IEnumerable<CodeInstruction> instructions)
    {
        var hunger = AccessTools.PropertySetter(typeof(PetBehavior), nameof(PetBehavior.Hunger));
        var happiness = AccessTools.PropertySetter(typeof(PetBehavior), nameof(PetBehavior.Happiness));
        var selector = AccessTools.PropertyGetter(typeof(Character), nameof(Character.SelectedBy));
        var height = AccessTools.PropertyGetter(typeof(PetBehavior), "UnstunY");
        int hungerWrites = 0, happinessWrites = 0, selectors = 0, heights = 0;
        foreach (var code in instructions)
        {
            string replacement = null;
            if (code.Calls(hunger)) { replacement = nameof(SetHunger); hungerWrites++; }
            else if (code.Calls(happiness)) { replacement = nameof(SetHappiness); happinessWrites++; }
            else if (code.Calls(selector)) { replacement = nameof(PlaySelector); selectors++; }
            if (replacement != null)
            {
                code.opcode = OpCodes.Call;
                code.operand = AccessTools.Method(typeof(Care), replacement);
            }
            yield return code;
            if (code.Calls(height))
            {
                heights++;
                yield return new CodeInstruction(OpCodes.Ldarg_0);
                yield return CodeInstruction.Call(typeof(Care), nameof(PlayHeight));
            }
        }
        if (hungerWrites != 1 || happinessWrites != 1 || selectors != 4 || heights != 2)
            throw new InvalidOperationException("Unexpected PetBehavior.Update IL; refusing to install an incompatible rewrite.");
    }

    private static bool Play(PetBehavior __instance, Character player)
    {
        var c = __instance.AIController.Character;
        if (!Managed(c)) return true;
        if (player != null && !player.Removed && !player.IsDead && !c.Removed && !c.IsDead && !c.IsIncapacitated &&
            player.SelectedCharacter == null && CharacterHealth.OpenHealthWindow == null &&
            __instance.PlayTimer <= 0f && __instance.CanPlayWith(player))
        {
            __instance.PlayTimer = __instance.PlayCooldown;
            __instance.Happiness = 100f;
            c.PlaySound(CharacterSound.SoundType.Happy);
        }
        return false;
    }

    private static bool Sound(Character __instance, CharacterSound.SoundType soundType) =>
        soundType is not (CharacterSound.SoundType.Idle or CharacterSound.SoundType.Unhappy) || !Managed(__instance);

    // At Hunger=0 native food thresholds would disable voluntary feeding. Give only
    // loose ranching food its own target, never the broad tags shared by supplies.
    private static readonly Dictionary<PetBehavior, CharacterParams.TargetParams> foodTargets = new();
    private static float refreshLeft;

    private static void OfferFood(PetBehavior pet)
    {
        if (foodTargets.ContainsKey(pet)) return;
        var ai = pet.AIController.AIParams;
        var foodTag = "ranchingfood".ToIdentifier();
        var rules = ai.Element?.GetChildElement("petbehavior")?.GetChildElements("eat");
        CharacterParams.TargetParams added = null;
        if (ItemPrefab.Prefabs.TryGet("food".ToIdentifier(), out var food) &&
            food.Tags.Contains(foodTag) && !ai.HasTag(foodTag) &&
            rules?.Any(rule => food.Tags.Contains(rule.GetAttributeIdentifier("tag", Identifier.Empty))) == true &&
            ai.TryAddNewTarget(foodTag, AIState.Eat, 10f, out added))
        {
            added.IgnoreContained = true;
        }
        foodTargets.Add(pet, added);
    }

    private static void ForgetFood(PetBehavior pet)
    {
        if (foodTargets.Remove(pet, out var target) && target != null)
            pet.AIController.AIParams.RemoveTarget(target);
    }

    // Include disabled pets loaded with stale values, even before their first AI update.
    private static void Refresh(bool offerFood)
    {
        if (!Ptc.Active) return;
        foreach (var c in Character.CharacterList)
        {
            if (c.Removed || c.IsDead || c.AIController is not EnemyAIController { PetBehavior: { } pet } || !Ptc.OwnedPet(c)) continue;
            pet.Hunger = 0f;
            pet.Happiness = 100f;
            if (Ptc.Is(c)) ForgetFood(pet);
            else if (offerFood) OfferFood(pet);
        }
        foreach (var pet in foodTargets.Keys)
        {
            var c = pet.AIController.Character;
            if (c == null || c.Removed || c.IsDead || c.AIController != pet.AIController || !Ptc.OwnedPet(c)) ForgetFood(pet);
        }
    }

    internal static void Tick(float dt)
    {
        refreshLeft -= dt;
        if (refreshLeft > 0f) return;
        refreshLeft = 1f;
        Refresh(offerFood: true);
    }

    internal static void Save()
    {
        DiscardProducts();
        Refresh(offerFood: false);
    }

    internal static void Reset()
    {
        DiscardProducts();
        reportedFailure = false;
        refreshLeft = 0f;
        foreach (var pet in foodTargets.Keys) ForgetFood(pet);
    }

    internal static void Gui() { }
    internal static void Draw(SpriteBatch batch) { }
}
