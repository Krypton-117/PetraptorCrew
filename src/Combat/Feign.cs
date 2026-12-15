using System.Collections.Generic;
using System.Linq;
using Barotrauma;
using HarmonyLib;
using static PetraptorCrew.CombatRules;

namespace PetraptorCrew;

internal static partial class Combat
{
    private static bool resonating;
    private static readonly AccessTools.FieldRef<EnemyAIController, Dictionary<AITarget, AITargetMemory>> WildMemories =
        AccessTools.FieldRefAccess<EnemyAIController, Dictionary<AITarget, AITargetMemory>>("targetMemories");
    private static readonly AccessTools.FieldRef<EnemyAIController, float> WildRefresh =
        AccessTools.FieldRefAccess<EnemyAIController, float>("updateTargetsTimer");

    private static readonly AccessTools.FieldRef<EnemyAIController, AITargetMemory> WildMemory =
        AccessTools.FieldRefAccess<EnemyAIController, AITargetMemory>("currentTargetMemory");
    private static readonly AccessTools.FieldRef<EnemyAIController, CharacterParams.TargetParams> WildParameters =
        AccessTools.FieldRefAccess<EnemyAIController, CharacterParams.TargetParams>("currentTargetingParams");

    private static bool TickFeign(Character c, float dt)
    {
#if PTC_LAB
        if (Lab.TryFeignKey(c, out bool held)) return SampleFeign(c, dt, held);
#endif
        return SampleFeign(c, dt, c == Character.Controlled && c.IsRagdolled && PlayerInput.KeyDown(InputType.Ragdoll));
    }

    private static bool SampleFeign(Character c, float dt, bool physicalKey)
    {
        var p = Ptc.Get(c);
        // Character.Stun reports a synthetic 1 while ragdolled. AllowInput uses
        // that property, so check the actual health affliction here instead.
        bool eligible = c == Character.Controlled && !c.Removed && !c.IsDead && c.Enabled &&
            !c.IsIncapacitated && c.Vitality > 0f && c.CharacterHealth.Stun <= 0f &&
            !c.IsForceRagdolled && Ptc.Crew(c) && Ptc.Has(c, "e3");
        bool held = eligible && physicalKey && c.IsKeyDown(InputType.Ragdoll);
        return AdvanceFeign(p, dt, eligible, c.IsRagdolled, held);
    }

    private static bool HiddenFromHunter(Character hunter, Entity target)
    {
        if (hunter == null || target == null || hunter == Character.Controlled || Ptc.Is(hunter)) return false;
        var c = target as Character ?? (target as Item)?.GetRootInventoryOwner() as Character;
        if (Ptc.Get(c)?.Feigning != true || c.Removed || c.IsDead || c != Character.Controlled ||
            hunter == c || Ptc.Crew(hunter) || Ptc.OwnedPet(hunter)) return false;
        // At an actual attack site an attack is itself evidence of hostile intent.
        // A neutral animal need not have the generic AttackHumans target tag.
        return !hunter.IsOnFriendlyTeam(c) || Hostile(c, hunter);
    }

    private static bool BlockedCombat(Character hunter, Character target) =>
        Ptc.Active && (Friendly(hunter, target) || HiddenFromHunter(hunter, target));

    private static bool ReleaseWildTarget(EnemyAIController ai, bool attacking)
    {
        var hunter = ai.Character;
        var old = ai.SelectedAiTarget;
        if (!attacking || old == null || Ptc.Is(hunter) || hunter == Character.Controlled) return false;
        if (!Protected(hunter, old.Entity) && !HiddenFromHunter(hunter, old.Entity)) return false;
        // EnemyAI.SelectTarget(null) dereferences the missing memory. AIController.Reset
        // clears both selected and last target without detaching the prey's ropes.
        WildMemories(ai)?.Remove(old);
        if (ai.AttackLimb?.attack is { IsRunning: true } active) active.ResetAttackTimer();
        ai.State = AIState.Idle;
        ai.Reset();
        WildMemory(ai) = null;
        WildParameters(ai) = null;
        WildRefresh(ai) = 0f;
        return true;
    }

    private static void CancelCombat(AIObjectiveCombat fight)
    {
        // GoTo also sets SelectedAiTarget for ordinary movement and medical work.
        // Only release the selection belonging to this particular combat objective.
        if (fight.character.AIController is HumanAIController ai && ai.SelectedAiTarget?.Entity == fight.Enemy)
            ai.SelectTarget(null);
        fight.Priority = 0f;
        if (!fight.Abandon) fight.Abandon = true;
    }

    // Run on entry, even for hunters whose native retarget timer hasn't expired.
    // Do not touch a doctor's selected patient, transport, orders or rescue objectives.
    private static void ReleaseProtectedTargets()
    {
        foreach (var hunter in Character.CharacterList)
        {
            if (hunter.Removed || hunter.IsDead || hunter == Character.Controlled || Ptc.Is(hunter)) continue;
            if (hunter.AIController is EnemyAIController wild)
            {
                ReleaseWildTarget(wild, AttackState(wild.State));
                continue;
            }
            if (hunter.AIController is not HumanAIController { ObjectiveManager: { } manager }) continue;
            foreach (var fight in manager.GetActiveObjectives<AIObjectiveCombat>().ToArray())
                if (CombatMode(fight.Mode) && BlockedCombat(hunter, fight.Enemy)) CancelCombat(fight);
        }
    }
}
