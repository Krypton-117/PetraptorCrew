using System.Linq;
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Barotrauma;
using Barotrauma.Items.Components;
using static PetraptorCrew.CombatRules;

namespace PetraptorCrew;

internal static partial class Combat
{
    // Scopes nest (e.g. a projectile hits, triggers a status effect and detonates).
    // Harmony finalizers restore the parent even if the host throws or skips the original.
    private readonly struct Attempt
    {
        internal readonly Attack Attack;
        internal readonly Character Owner;
        internal readonly int Stacks;
        internal readonly bool Hunting, FeedingBite, Ram;

        internal Attempt(Limb limb, IDamageable damageTarget)
        {
            Owner = limb.character;
            Attack = limb.attack;
            Ram = Ptc.RamLimb(limb);
            var p = Ptc.Get(Owner);
            Stacks = Ptc.Has(Owner, "p4") && p.ComboLeft > 0f ? p.Combo : 0;
            Hunting = Ptc.Has(Owner, "p2");
            FeedingBite = p.Feeding && Bite(limb) && damageTarget is Character { Removed: false, IsDead: false } victim &&
                Owner.SelectedCharacter == victim && victim != Owner;
        }
    }

    private sealed class Swing
    {
        internal readonly Limb Limb;
        internal readonly Attempt Snapshot;
        internal bool Consumed;
        internal Swing(Limb limb, IDamageable target)
        {
            Limb = limb;
            // Snapshot at contact, before a killing blow, deselection or combo refresh.
            Snapshot = new Attempt(limb, target);
        }
    }

    private sealed class MealStamp { internal double Last = double.NegativeInfinity; }
    private static ConditionalWeakTable<Character, MealStamp> meals = new();

    private readonly struct Source
    {
        internal readonly Character Owner;
        internal readonly Swing Melee;
        internal readonly bool Direct, Periodic;
        internal Source(Character owner, Swing melee = null, bool periodic = false)
        {
            Owner = owner;
            Melee = melee;
            Direct = !periodic;
            Periodic = periodic;
        }
    }

    [ThreadStatic] private static Swing swing;
    [ThreadStatic] private static Source source;
    [ThreadStatic] private static Attempt attempt;

    // A skipped original cannot initialize the caller's out slot (Limb.UpdateAttack / ExecuteAttack).
    private static bool SkipAttack(out AttackResult result)
    {
        result = default;
        return false;
    }

    private static bool PrepareAttack(Limb __instance, IDamageable damageTarget, ref AttackResult attackResult, out Attempt __state)
    {
        __state = attempt;
        attempt = default;
        var c = __instance.character;
        if (!Managed(c)) return true;
        if (!Awake(c) || Ptc.Get(c).Feigning) return SkipAttack(out attackResult);
        RestoreCooldowns(c);
        if (__instance.attack is { Ranged: false } attack)
        {
            if ((attack.CoolDownTimer > 0f || Ptc.Get(c).Recovering(Ptc.RamLimb(__instance))) && !attack.IsRunning) return SkipAttack(out attackResult);
            attempt = new Attempt(__instance, damageTarget);
        }
        return true;
    }

    private static void EndAttempt(Attempt __state) => attempt = __state;

    private static bool BeginSwing(Limb __instance, IDamageable damageTarget, ref AttackResult attackResult, out Swing __state)
    {
        __state = swing;
        swing = null;
        if (!Ptc.Active) return true;
        var c = __instance.character;
        if (!Ptc.Is(c))
        {
            if (c != Character.Controlled && c.AIController is EnemyAIController && damageTarget is Entity target &&
                (Protected(c, target) || HiddenFromHunter(c, target))) return SkipAttack(out attackResult);
            return true;
        }
        if (!Awake(c) || Ptc.Get(c).Feigning) return SkipAttack(out attackResult);
        if (__instance.attack is not { Ranged: false } attack) return true;
        // UpdateAttack can set a timeout just before ExecuteAttack in the same step.
        if (attempt.Attack != attack && (attack.CoolDownTimer > 0f || Ptc.Get(c).Recovering(Ptc.RamLimb(__instance))))
            return SkipAttack(out attackResult);
        swing = new Swing(__instance, damageTarget);
        if (damageTarget is Character { IsDead: false }) meals.GetOrCreateValue(c).Last = Timing.TotalTimeUnpaused;
        return true;
    }

    private static void EndSwing(Swing __state) => swing = __state;

    private static void SetCooldown(Attack __instance)
    {
        // Native SetCoolDown writes fresh timers on both timeout and contact. Scale
        // only those writes in their own scope, never a restored or ticking timer.
        var shot = swing?.Snapshot ?? attempt;
        if (shot.Attack != __instance || !Ptc.Active || Ptc.Get(shot.Owner) is not { } p) return;
        __instance.CoolDownTimer = BiteInterval(__instance.CoolDownTimer, shot.Hunting, shot.Stacks, shot.FeedingBite);
        __instance.SecondaryCoolDownTimer = BiteInterval(__instance.SecondaryCoolDownTimer, shot.Hunting, shot.Stacks, shot.FeedingBite);
        if (shot.Ram) p.RamRecovery = __instance.CoolDownTimer;
        else p.Recovery = __instance.CoolDownTimer;
    }

    private static readonly System.Reflection.PropertyInfo CurrentThrower = typeof(Projectile).Assembly
        .GetType("Barotrauma.Items.Components.Throwable", true).GetProperty("CurrentThrower");

    private static readonly System.Reflection.PropertyInfo MeleeUser = typeof(Projectile).Assembly
        .GetType("Barotrauma.Items.Components.MeleeWeapon", true).GetProperty("User");

    private static Character Operator(Item item, Character attacker)
    {
        // Turret.Launch records both User and Attacker; Projectile.Launch sets User even for hitscan.
        // Never use the currently controlled character, currently occupied station or a team fallback.
        var projectile = item?.GetComponent<Projectile>();
        if (projectile?.User != null) return projectile.User;
        if (item?.GetComponentByName("throwable".ToIdentifier()) is { } thrown &&
            CurrentThrower.GetValue(thrown) is Character thrower) return thrower;
        if (projectile?.Attacker != null) return projectile.Attacker;
        if (attacker == null && item?.GetComponentByName("meleeweapon".ToIdentifier()) is { } melee)
            return MeleeUser.GetValue(melee) as Character;
        return attacker;
    }

    private static bool BeginAttack(Character __instance, Character attacker, Attack attack, out Source __state)
    {
        __state = source;
        if (!Ptc.Active) return true;
        if (Managed(__instance) && Ptc.Plated(__instance) && attack.Afflictions.Keys.Any(a=>a.Identifier=="electricshock")) return false;
        var action = swing != null && swing.Limb.attack == attack && swing.Limb.character == attacker ? swing : null;
        source = new Source(Operator(attack.SourceItem, attacker), action);
        return true;
    }

    private static void BeginExplosion(Entity damageSource, Character attacker, out Source __state)
    {
        __state = source;
        if (Ptc.Active) source = new Source(Operator(damageSource as Item, attacker));
    }

    private static void BeginEffect(StatusEffect __instance, Entity entity, ref IReadOnlyList<ISerializableEntity> targets, out Source __state)
    {
        __state = source;
        if (!Ptc.Active) return;
        if (entity is Item { Prefab.Identifier: var egg } && egg=="petraptoregg")
            Acquisition.AllowCompanions(__instance);
        // Discharge attacks and tool-failure status bundles each contain several effects.
        // Remove only this recipient. Never mask the device, its contents, or bystanders.
        if (targets!=null && (__instance.Afflictions.Any(a=>a.Identifier=="electricshock") ||
            (__instance.Type==ActionType.OnFailure && entity is Item device && device.Prefab.Identifier=="surveillancecenter")))
        {
            static bool Shielded(ISerializableEntity e)
            {
                var c=e as Character ?? (e as Limb)?.character;
                return Ptc.Is(c) && Ptc.Plated(c);
            }
            if (targets.Any(Shielded)) targets=targets.Where(t=>!Shielded(t)).ToArray();
        }
        if (__state.Periodic) return;
        if (entity is Item it && __instance.Type is ActionType.OnImpact or ActionType.OnUse or ActionType.OnSuccess &&
            (it.GetComponent<Projectile>() != null || it.GetComponentByName("throwable".ToIdentifier()) != null || it.GetComponentByName("meleeweapon".ToIdentifier()) != null))
            source = new Source(Operator(it, null));
        else
            source = entity is Character && __instance.Type == ActionType.OnActive
                ? new Source(null, periodic: true) : default;
    }

    private static void BeginDuration(out Source __state)
    {
        __state = source;
        if (Ptc.Active) source = new Source(null, periodic: true);
    }

    private static void EndSource(Source __state) => source = __state;

    private static bool Bite(Limb limb) => limb.type==LimbType.Jaw || limb.Name=="WaterAttack";

    // The input/physics owner calls this once per confirmed corpse feeding action.
    // Grabbing, OnEating, and ordinary ExecuteAttack never grant extra healing.
    internal static bool FeastBite(Character eater, Character body)
    {
        if (!Managed(eater) || !Awake(eater) || eater.IsRagdolled || eater.IsForceRagdolled ||
            Ptc.Get(eater) is not { Feeding: true, Feigning: false } || !Ptc.Has(eater, "p3") ||
            body == null || eater.SelectedCharacter != body || body.Removed || !body.IsDead || body.IsMachine ||
            Ptc.Mouth(eater) != null || BitesUsed(body) >= MaxBites || GameMain.Instance?.Paused == true ||
            (eater != Character.Controlled && !HostileCorpse(eater, body))) return false;
        var stamp = meals.GetOrCreateValue(eater);
        if (stamp.Last == Timing.TotalTimeUnpaused) return false;
        stamp.Last = Timing.TotalTimeUnpaused;
        if (!Treat(eater.CharacterHealth, Treatment.Feast, .05f * eater.MaxVitality)) return false;
        ConsumeBite(body);
        eater.CharacterHealth.RecalculateVitality();
        Calls.Emit(eater, "feed");
        return true;
    }

    [ThreadStatic] private static Hit pending;

    private readonly struct Hit
    {
        internal readonly Character Target;
        internal readonly Swing Action;
        internal readonly bool Provoke;
        internal Hit(Character target, Swing action, bool provoke) { Target = target; Action = action; Provoke = provoke; }
    }

    // The single damage application site. Damage is never keyed by time, target or projectile id.
    private static void BeforeHit(Character __instance, Character attacker, ref IEnumerable<Affliction> afflictions, out Hit __state)
    {
        __state = pending;
        pending = default;
        if (!Ptc.Active || !source.Direct || __instance.Removed || __instance.IsDead || __instance.GodMode ||
            __instance.CharacterHealth.Unkillable || afflictions == null) return;
        var owner = source.Owner ?? attacker;
        if (owner == null || owner.Removed || owner == __instance || !Ptc.Crew(owner)) return;
        bool provoke = Peaceful(__instance);
        bool melee = source.Melee != null && owner == source.Melee.Limb.character && Ptc.Is(owner);
        bool hostile = Hostile(owner, __instance);
        if ((melee && hostile) || provoke) pending = new Hit(__instance, melee && hostile ? source.Melee : null, provoke);
        bool p1 = melee && Ptc.Has(owner, "p1");
        bool p5 = melee && hostile && !__instance.Params.IsMachine && Ptc.Has(owner, "p5");
        bool g4 = hostile && Wild(__instance) && Aura("g4");
        if (!(p1 || p5 || g4)) return;
        var adjusted = new List<Affliction>();
        foreach (var a in afflictions)
        {
            var kind = Classify(a.Identifier.Value);
            bool damage = a.AffectedByAttackMultipliers && !a.Prefab.IsBuff &&
                (kind != Wound.Other || a.Prefab.AfflictionType == "damage" || a.GetVitalityDecrease(null) > 0f);
            float multiplier = damage ? Outgoing(kind, p1, p5, g4) : 1f;
            adjusted.Add(multiplier == 1f ? a : a.CreateMultiplied(multiplier, a));
        }
        afflictions = adjusted;
    }

    private static void EndHit(Hit __state) => pending = __state;

    // Limb.AddDamage has rolled each affliction. Confirm before health changes, mission callbacks
    // and EnemyAIController.OnAttacked, so the first provocation already permits retaliation.
    private static void ConfirmHit(CharacterHealth __instance, Limb hitLimb, AttackResult attackResult)
    {
        var hit = pending;
        if (hit.Target == null || hit.Target != __instance.Character || !Ptc.Active) return;
        pending = default;
        if (hit.Target.IsDead || !(attackResult.Damage > 0f) ||
            !(__instance.GetDamageAfterResistances(attackResult, hitLimb.type) > 0f)) return;
        if (hit.Provoke) Provoke(hit.Target);
        var action = hit.Action;
        if (action == null || action.Consumed) return;
        action.Consumed = true;
        var c = action.Limb.character;
        var member = Ptc.Get(c);
        if (member != null && member.ConfirmedHits < int.MaxValue) member.ConfirmedHits++;
        if (!Ptc.Has(c, "p4")) return;
        Chain(Ptc.Get(c));
    }
}
