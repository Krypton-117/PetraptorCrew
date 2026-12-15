using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using static PetraptorCrew.CombatRules;

namespace PetraptorCrew;

internal static partial class Combat
{
    internal static void Install(Harmony h)
    {
        Bindings((target, pre, post, il, cleanup) =>
        {
            var installed = Harmony.GetPatchInfo(target);
            if (installed != null && installed.Prefixes.Concat(installed.Postfixes).Concat(installed.Transpilers).Any(p =>
                p.owner == h.Id && p.PatchMethod.DeclaringType == typeof(Combat))) return;
            static HarmonyMethod Wrap(MethodInfo hook) => hook == null ? null : new HarmonyMethod(hook);
            h.Patch(target, Wrap(pre), Wrap(post), Wrap(il), Wrap(cleanup), null);
        });
    }

    // The offline check can resolve this exact manifest without installing patches or starting a game.
    private static void Bindings(Action<MethodInfo, MethodInfo, MethodInfo, MethodInfo, MethodInfo> bind)
    {
        void Patch(Type type, string name, string pre = null, string post = null, string il = null,
                   string cleanup = null, Type[] args = null)
        {
            var target = AccessTools.DeclaredMethod(type, name, args) ?? throw new MissingMethodException(type.FullName, name);
            MethodInfo Hook(string hook) => hook == null ? null : AccessTools.DeclaredMethod(typeof(Combat), hook)
                ?? throw new MissingMethodException(typeof(Combat).FullName, hook);
            bind(target, Hook(pre), Hook(post), Hook(il), Hook(cleanup));
        }

        var health = typeof(CharacterHealth);
        Patch(health, "CalculateMaxVitality", post: nameof(AddMaxVitality));
        Patch(health, "get_MinVitality", post: nameof(DeathThreshold));
        Patch(health, "get_UseHealthWindow", post: nameof(EnableTreatment));
        Patch(health, "GetResistance", post: nameof(Resistance));
        Patch(typeof(Character), "SetStun", pre: nameof(DirectStun));
        Patch(health, "UpdateLimbIndicators", post: nameof(SelectRegion));
        Patch(health, "DrawHealthWindow", post: nameof(DrawRegions));
        Patch(typeof(AIObjectiveRescueAll), "IsValidTarget", il: nameof(AllowRescue),
            args: new[] { typeof(Character), typeof(Character), typeof(bool).MakeByRefType(), typeof(bool) });
        Patch(typeof(Character), "Kill", pre: nameof(BeforeDeath), post: nameof(AfterDeath));
        Patch(typeof(Character), "Revive", post: nameof(AfterRevive));
        Patch(health, "Save", post: nameof(SaveBody));
        Patch(health, "Load", post: nameof(LoadBody));

        Patch(typeof(Limb), "UpdateAttack", pre: nameof(PrepareAttack), cleanup: nameof(EndAttempt));
        Patch(typeof(Limb), "ExecuteAttack", pre: nameof(BeginSwing), cleanup: nameof(EndSwing));
        Patch(typeof(Attack), "SetCoolDown", post: nameof(SetCooldown));
        Patch(typeof(Character), "ApplyAttack", pre: nameof(BeginAttack), cleanup: nameof(EndSource));
        Patch(typeof(Explosion), "DamageCharacters", pre: nameof(BeginExplosion), cleanup: nameof(EndSource));
        Patch(typeof(StatusEffect), "Apply", pre: nameof(BeginEffect), cleanup: nameof(EndSource),
            args: new[] { typeof(float), typeof(Entity), typeof(IReadOnlyList<ISerializableEntity>), typeof(Vector2?) });
        Patch(typeof(StatusEffect), "UpdateAll", pre: nameof(BeginDuration), cleanup: nameof(EndSource));
        Patch(typeof(Character), "DamageLimb", pre: nameof(BeforeHit), cleanup: nameof(EndHit));
        Patch(health, "ApplyDamage", pre: nameof(ConfirmHit));
        Patch(typeof(Character), "TrySeverLimbJoints", il: nameof(ProtectShellJoints));

        Patch(typeof(Character), "IsFriendly", post: nameof(CharacterFriend), args: new[] { typeof(Character), typeof(Character) });
        Patch(typeof(HumanAIController), "IsFriendly", post: nameof(HumanFriend),
            args: new[] { typeof(Character), typeof(Character), typeof(bool), typeof(bool), typeof(bool) });
        // Compiler-generated suffix and display-class number vary between builds.
        var report = typeof(HumanAIController).GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic)
            .SelectMany(t => t.GetMethods(BindingFlags.Instance | BindingFlags.DeclaredOnly | BindingFlags.Public | BindingFlags.NonPublic))
            .Single(m => m.Name.StartsWith("<RespondToAttack>g__InformOtherNPCs|", StringComparison.Ordinal) &&
                m.ReturnType == typeof(void) && m.GetParameters() is { Length: 1 } args && args[0].ParameterType == typeof(float));
        Patch(report.DeclaringType, report.Name, il: nameof(ReportCrewAttack));
        Patch(typeof(EnemyAIController), "UpdateTargets", il: nameof(WeighTargets));
        Patch(typeof(EnemyAIController), "UpdateAttack", pre: nameof(CheckWildAttack));
        Patch(typeof(EnemyAIController), "SelectTarget", pre: nameof(CheckSelection), args: new[] { typeof(AITarget), typeof(float) });
        Patch(typeof(HumanAIController), "AddCombatObjective", pre: nameof(CheckCombatOrder));
        Patch(typeof(AIObjectiveFightIntruders), "IsValidTarget", post: nameof(CheckIntruder),
            args: new[] { typeof(Character), typeof(Character), typeof(bool) });
        Patch(typeof(AIObjectiveCombat), "GetPriority", post: nameof(HumanPriority));
        Patch(typeof(AIObjectiveCombat), "Act", pre: nameof(CheckHumanTarget));
        Patch(typeof(Turret), "CrewAIOperate", pre: nameof(ReleaseTurretTarget), il: nameof(FilterGunnerTargets));
        Patch(typeof(Turret), "IsValidTargetForAutoOperate", post: nameof(CheckTurret));
    }

    // Keep the original stack input, then push the owning instance/argument where needed.
    // Count matches so a change in the host cannot silently drop (or double) an effect.
    private static IEnumerable<CodeInstruction> ReplaceCall(IEnumerable<CodeInstruction> body, MethodInfo original,
        string replace, OpCode? extra = null, int expected = 1)
    {
        int count = 0;
        var method = AccessTools.DeclaredMethod(typeof(Combat), replace);
        foreach (var code in body)
        {
            if (code.Calls(original))
            {
                count++;
                if (extra.HasValue)
                    yield return new CodeInstruction(extra.Value).MoveLabelsFrom(code).MoveBlocksFrom(code);
                code.opcode = OpCodes.Call;
                code.operand = method;
            }
            yield return code;
        }
        if (count != expected) throw new InvalidOperationException($"Combat: {original} x{count}, expected {expected}");
    }

    private static bool Managed(Character c) => Ptc.Active && Ptc.Is(c) && !c.Removed;
    private static bool Awake(Character c) => !c.Removed && !c.IsDead && !c.IsIncapacitated && c.Stun <= 0f;
    private static float DistanceUnits(float metres) => metres / Physics.DisplayToRealWorldRatio;
    private static bool Nearby(Character a, Character b, float metres)
    {
        float range = DistanceUnits(metres);
        return Vector2.DistanceSquared(a.WorldPosition, b.WorldPosition) <= range * range;
    }

    internal static void Tick(float dt)
    {
        if (!Ptc.Active || !float.IsFinite(dt) || dt <= 0 || GameMain.Instance.Paused) return;
        bool peace = Aura("e6");
        bool refresh = peace && !resonating;
        resonating = peace;
        foreach (var c in Ptc.All)
        {
            refresh |= TickFeign(c, dt);
            if (c.Removed || c.IsDead) continue;
            RestoreCooldowns(c);
            Advance(Ptc.Get(c), dt, Ptc.Has(c, "p4"));
            if (Ptc.Has(c, "c4")) Regenerate(c.CharacterHealth, dt);
        }
        if (refresh) ReleaseProtectedTargets();
        for (int i = waves.Count - 1; i >= 0; i--)
            if ((waves[i].Age += dt) >= Wave.Duration) waves.RemoveAt(i);
    }

    // The controller owns the action/button. No second key listener or autonomous cast.
    internal static void Gui() { }

    private sealed class Wave
    {
        internal const float Duration = .55f;
        internal Vector2 Center;
        internal float Age;
    }
    private static readonly List<Wave> waves = new();

    public static void Roar(Character c)
    {
        if (!Managed(c) || !Ptc.Crew(c) || !Awake(c) || !Ptc.Has(c, "p6") || GameMain.Instance.Paused) return;
        var p = Ptc.Get(c);
        if (p.RoarLeft > 0f || p.Feigning || c.IsRagdolled) return;
        p.RoarLeft = RoarSeconds;
        waves.Add(new Wave { Center = c.WorldPosition });
        c.PlaySound(CharacterSound.SoundType.Attack, float.MaxValue);
        Calls.Emit(c,"roar");
        foreach (var other in Character.CharacterList)
        {
            if (other == c || other.Removed || other.IsDead || other.Params.IsMachine || !Nearby(c, other, 6f)) continue;
            // Avoid Character.CanSeeTarget's one-second stale result after a door changes state.
            if (!ISpatialEntity.CheckVisibility(other, c, false, false)) continue;
            var health = other.CharacterHealth;
            // AddLimbAffliction normalizes to 100 / max and then applies the target's resistance once.
            health.ApplyAffliction(null, AfflictionPrefab.Stun.Instantiate(3f * health.MaxVitality / 100f, c));
        }
    }

    internal static void Draw(SpriteBatch batch)
    {
        if (!Ptc.Active || waves.Count == 0 || GameMain.GameScreen?.Cam is not { } cam) return;
        foreach (var wave in waves)
        {
            float time = wave.Age / Wave.Duration;
            float r = DistanceUnits(6f) * cam.Zoom * MathF.Sqrt(time);
            Vector2 center = cam.WorldToScreen(wave.Center), last = center + Vector2.UnitX * r;
            for (int i = 1; i <= 64; ++i)
            {
                float angle = i * MathF.PI / 32f;
                Vector2 next = center + new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * r;
                GUI.DrawLine(batch, last, next, Color.LightSkyBlue * (1f - time), width: 2f);
                last = next;
            }
        }
    }
}
