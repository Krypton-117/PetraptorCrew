using System;
using System.Linq;
using System.Collections.Generic;
using System.Reflection.Emit;
using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;

namespace PetraptorCrew;

internal static partial class Combat
{
    private static bool Aura(string key)
    {
        foreach (var c in Ptc.All)
            if (!c.Removed && !c.IsDead && Ptc.Crew(c) && Ptc.Has(c, key)) return true;
        return false;
    }

    private static bool Wild(Character c) => !c.IsHuman && !c.Params.IsMachine && !c.IsPet && c.Group != "human" &&
        !Ptc.Is(c) && !Ptc.Crew(c) && !Ptc.OwnedPet(c) && c.AIController is EnemyAIController;

    private static bool Resonates(Character c) => CombatRules.WildRaptor(c.SpeciesName.Value) &&
        !Provoked(c) && Aura("e6");

    private static bool Peaceful(Character c) => c != null && !c.Removed && !c.IsDead &&
        Resonates(c) && Wild(c);

    // This answers the additional alliance question. Never call the native friend queries here.
    public static bool Friendly(Character a, Character b) => Ptc.Active && a != null && b != null && a != b &&
        ((Peaceful(a) && Ptc.Crew(b)) || (Peaceful(b) && Ptc.Crew(a)));

    private static void CharacterFriend(Character me, Character other, ref bool __result)
    {
        if (!__result && Friendly(me, other)) __result = true;
    }

    private static void HumanFriend(Character me, Character other, bool onlySameTeam, ref bool __result)
    {
        // Never turn a wild animal into a same-team candidate for rescue or crew orders.
        if (!__result && !onlySameTeam && Friendly(me, other)) __result = true;
    }

    // Only the native witness filter needs the player exception. Keep the controller
    // attached and leave native damage, range, visibility and response decisions alone.
    private static EnemyAIController WitnessAnimal(AIController controller)
    {
        if (controller is not EnemyAIController animal) return null;
        var attacker = animal.Character;
        return attacker != null && attacker == Character.Controlled && Managed(attacker) && Ptc.Crew(attacker) &&
            attacker.Submarine?.Info?.IsOutpost == true ? null : animal;
    }

    private static IEnumerable<CodeInstruction> ReportCrewAttack(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        var getter = AccessTools.PropertyGetter(typeof(Character), nameof(Character.AIController));
        var test = Enumerable.Range(2, code.Count - 2).Single(i =>
            code[i].opcode == OpCodes.Isinst && Equals(code[i].operand, typeof(EnemyAIController)) &&
            code[i - 1].Calls(getter) && code[i - 2].opcode == OpCodes.Ldfld &&
            code[i - 2].operand is System.Reflection.FieldInfo { Name: "attacker" });
        code[test].opcode = OpCodes.Call;
        code[test].operand = AccessTools.DeclaredMethod(typeof(Combat), nameof(WitnessAnimal));
        return code;
    }

    private static bool PlayerHull(Submarine sub) => sub != null && sub.TeamID == CharacterTeamType.Team1 &&
        (sub == Submarine.MainSub || sub.Info?.IsPlayer == true);

    // E6 applies to the particular wild animal, its targets and the player's hull.
    // E3 is checked only at combat sites; it must never affect friendly/team queries.
    private static bool Protected(Character hunter, Entity target)
    {
        if (target == null || hunter == null || Ptc.Is(hunter) || !Peaceful(hunter)) return false;
        if (target is Character c) return Ptc.Crew(c);
        if (target is Item it && it.GetRootInventoryOwner() is Character owner) return Ptc.Crew(owner);
        return PlayerHull(target as Submarine ?? target.Submarine);
    }

    private static bool CombatMode(AIObjectiveCombat.CombatMode mode) =>
        mode is AIObjectiveCombat.CombatMode.Defensive or AIObjectiveCombat.CombatMode.Offensive;

    private static bool EngagingCrew(Character ally, Character target)
    {
        if (target.AIController is HumanAIController human)
        {
            var fight = human.ObjectiveManager?.GetFirstActiveObjective<AIObjectiveCombat>();
            return fight is { Abandon: false, Enemy: { } victim } && CombatMode(fight.Mode) &&
                (victim == ally || Ptc.Crew(victim));
        }
        return target.AIController is EnemyAIController { IsInAggressiveState: true } ai &&
            ai.SelectedAiTarget?.Entity is Character other && (other == ally || Ptc.Crew(other));
    }

    // A different species/group (the usual human vs pet case) or Team.None is
    // insufficient evidence. Ceasefires, pacification and a current ally win.
    internal static bool Hostile(Character ally, Character target)
    {
        if (!Ptc.Active || ally == null || ally.Removed || ally.IsDead || target == null || target == ally ||
            target.Removed || target.IsDead || target.TeamID == ally.TeamID || target.IsPet || Ptc.Is(target) ||
            target.ForceDisableTargetingTimer > 0f || Ptc.Crew(target) || Ptc.OwnedPet(target) || Friendly(ally, target)) return false;
        bool opposing = ally.TeamID == CharacterTeamType.Team1 && target.TeamID == CharacterTeamType.Team2;
        if (target.IsHuman || target.AIController is HumanAIController)
        {
            var human = target.AIController as HumanAIController;
            // Native IsFriendly short-circuits for pets on FriendlyNPC before
            // checking the NPC's actual hostile team or faction. Require positive
            // evidence instead; neither a missing AI nor Team.None is enough.
            if (human?.Ceasefire == true) return false;
            return opposing || target.IsHostileEscortee || human?.IsInHostileTeam(ally) == true ||
                (ally.TeamID == CharacterTeamType.Team1 && human?.IsAggressiveDueToHostileFaction() == true) ||
                EngagingCrew(ally, target);
        }
        if (target.IsOnFriendlyTeam(ally) || target.IsFriendly(ally) || target.Group == "human") return false;
        return opposing || (target.AIController is EnemyAIController ai &&
            (ai.AttackHumans || EngagingCrew(ally, target) || (CombatRules.WildRaptor(target.SpeciesName.Value) && Provoked(target))));
    }

    private static bool Guarding(Character c)
    {
        var p = Ptc.Get(c);
        if (p == null || !p.Guarding || !Ptc.Has(c, "g3") || !Ptc.Crew(c) || c.IsIncapacitated ||
            p.Stance == "passive" || p.Order == "return" || string.IsNullOrEmpty(p.FollowId)) return false;
        var ally = Ptc.Find(p.FollowId);
        return ally != null && !ally.IsDead && Ptc.Crew(ally) && Nearby(c, ally, 5f) && Hostile(c, p.Target) &&
            (p.Target.IsTryingToAttack(ally) || p.Target.AIController?.SelectedAiTarget?.Entity == ally);
    }

    private static bool Taunts(Character hunter, Character c) => Managed(c) && Ptc.Crew(c) && Ptc.Has(c, "g6") &&
        !c.IsDead && !c.IsUnconscious && c.Vitality > 0f && !Ptc.Get(c).Feigning && !hunter.Params.IsMachine &&
        hunter.AIController?.IsCurrentPathUnreachable != true && Hostile(c, hunter) &&
        ISpatialEntity.CheckVisibility(c, hunter, false, false);

    private static bool AttackState(AIState state) => state is AIState.Attack or AIState.Aggressive or
        AIState.PassiveAggressive or AIState.Eat;

    private static IEnumerable<CodeInstruction> WeighTargets(IEnumerable<CodeInstruction> instructions)
    {
        var filtered = instructions.ToList();
        // Recover the winning TargetParams local from its perception check. Never
        // infer the candidate's action from the hunter's previous frame state.
        var perception = AccessTools.PropertyGetter(typeof(CharacterParams.TargetParams), "PerceptionDistanceMultiplier");
        var priority = AccessTools.PropertyGetter(typeof(AITargetMemory), nameof(AITargetMemory.Priority));
        int index = filtered.FindIndex(i => i.Calls(perception));
        int score = filtered.FindIndex(i => i.Calls(priority));
        if (index < 1 || score <= index || !filtered[index - 1].IsLdloc())
            throw new InvalidOperationException("Combat: native candidate parameters missing");
        var load = filtered[index - 1].Clone().MoveLabelsFrom(filtered[score]).MoveBlocksFrom(filtered[score]);
        filtered.Insert(score, load);
        return ReplaceCall(filtered, priority, nameof(MemoryPriority), OpCodes.Ldarg_0);
    }

    private static float MemoryPriority(AITargetMemory memory, CharacterParams.TargetParams candidate, EnemyAIController ai)
    {
        if (!Ptc.Active || Ptc.Is(ai.Character) || candidate == null || !AttackState(candidate.State)) return memory.Priority;
        var entity = memory.Target.Entity;
        if (Protected(ai.Character, entity) || HiddenFromHunter(ai.Character, entity)) return 0f;
        return entity is Character c && Taunts(ai.Character, c) ? memory.Priority * 3f : memory.Priority;
    }

    private static bool CheckSelection(EnemyAIController __instance, AITarget target) => !Ptc.Active ||
        (!Protected(__instance.Character, target?.Entity) && !HiddenFromHunter(__instance.Character, target?.Entity));

    private static bool CheckWildAttack(EnemyAIController __instance)
    {
        if (!Ptc.Active || Ptc.Is(__instance.Character)) return true;
        return !ReleaseWildTarget(__instance, attacking: true);
    }

    private static bool CheckCombatOrder(HumanAIController __instance, AIObjectiveCombat.CombatMode mode, Character target) =>
        !CombatMode(mode) || !BlockedCombat(__instance.Character, target);

    private static void CheckIntruder(Character character, Character target, ref bool __result)
    {
        if (__result && BlockedCombat(character, target)) __result = false;
    }

    private static void HumanPriority(AIObjectiveCombat __instance, ref float __result)
    {
        if (!Ptc.Active || !CombatMode(__instance.Mode)) return;
        var hunter = __instance.character;
        var target = __instance.Enemy;
        if (BlockedCombat(hunter, target))
        {
            CancelCombat(__instance);
            __result = 0f;
        }
        else if (__result > 0f && Taunts(hunter, target) &&
            ((hunter.Submarine == null && target.Submarine == null) || AIObjectiveFightIntruders.IsValidTarget(target, hunter, true)))
            __result = __instance.Priority = __result * 3f;
    }

    private static bool CheckHumanTarget(AIObjectiveCombat __instance)
    {
        if (!CombatMode(__instance.Mode) || !BlockedCombat(__instance.character, __instance.Enemy)) return true;
        CancelCombat(__instance);
        return false;
    }

    private static readonly Func<ISpatialEntity, bool> NativeTurretTarget = AccessTools.DeclaredMethod(
        typeof(Turret), "IsValidTarget").CreateDelegate<Func<ISpatialEntity, bool>>();

    // Native CrewAIOperate tests the cached target, characters and items separately.
    private static IEnumerable<CodeInstruction> FilterGunnerTargets(IEnumerable<CodeInstruction> instructions) =>
        ReplaceCall(instructions, NativeTurretTarget.Method, nameof(GunnerTarget), OpCodes.Ldarg_2, expected: 3);

    private static bool GunnerTarget(ISpatialEntity target, Character gunner) => NativeTurretTarget(target) &&
        (target is not Character c || !BlockedCombat(gunner, c));

    private static void ReleaseTurretTarget(Character character, ref ISpatialEntity ___currentTarget)
    {
        if (___currentTarget is not Character c || !BlockedCombat(character, c)) return;
        ___currentTarget = null;
        if (character.AIController is HumanAIController ai && ai.SelectedAiTarget?.Entity == c) ai.SelectTarget(null);
    }

    private static void CheckTurret(Turret __instance, Character target, ref bool __result)
    {
        if (!__result || !Ptc.Active || target == null) return;
        var sub = __instance.Item.Submarine;
        if ((PlayerHull(sub) && Peaceful(target)) ||
            (Ptc.Get(target)?.Feigning == true && (sub == null || !target.IsOnFriendlyTeam(sub.TeamID)))) __result = false;
    }
}
