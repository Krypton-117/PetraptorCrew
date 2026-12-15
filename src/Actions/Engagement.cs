using System.Linq;
using HarmonyLib;
using Microsoft.Xna.Framework.Input;
using System;
using System.Collections.Generic;
using Barotrauma;
using FarseerPhysics;
using Microsoft.Xna.Framework;
using static PetraptorCrew.Ptc;

namespace PetraptorCrew;

internal static partial class Actions
{
    // One lazy, shared neighbourhood index. Distances below are display units, except
    // where converted explicitly. A stale cell never authorizes a hit.
    private const float Cell = 1200f;
    private static readonly Dictionary<(int, int), List<Character>> cells = new();
    private static readonly Stack<List<Character>> freeCells = new();
    private static float refresh;
    private static int CellAt(float x) => (int)MathF.Floor(x / Cell);
    private static IEnumerable<Character> Nearby(Vector2 world, float radius)
    {
        if (refresh <= 0)
        {
            foreach (var list in cells.Values) { list.Clear(); freeCells.Push(list); }
            cells.Clear();
            foreach (var c in Character.CharacterList)
            {
                if (c.Removed || !c.Enabled) continue;
                var key = (CellAt(c.WorldPosition.X), CellAt(c.WorldPosition.Y));
                if (!cells.TryGetValue(key, out var list))
                    cells.Add(key, list = freeCells.Count > 0 ? freeCells.Pop() : new List<Character>());
                list.Add(c);
            }
            refresh = .22f;
        }
        for (int x = CellAt(world.X - radius) - 1; x <= CellAt(world.X + radius) + 1; x++)
        for (int y = CellAt(world.Y - radius) - 1; y <= CellAt(world.Y + radius) + 1; y++)
            if (cells.TryGetValue((x, y), out var group))
                foreach (var c in group)
                    if (!c.Removed && c.Enabled && Vector2.DistanceSquared(c.WorldPosition, world) <= radius * radius) yield return c;
    }

    private static bool Threatens(Character enemy, Character ward) => Alive(enemy) && Alive(ward) &&
        (enemy.IsTryingToAttack(ward) || (ward.LastAttacker == enemy && Timing.TotalTime - ward.LastDamageTime < 5 &&
            ward.GetDamageDoneByAttacker(enemy) > 0));

    private static bool Hostile(Character c, Character other, Character leader = null)
    {
#if MODULE_TEST
        if (!Alive(other) || c == other || !other.Enabled || Ptc.Is(other) || other.IsPet || other.TeamID == c.TeamID ||
            Ptc.OwnedPet(other) || Ptc.Crew(other) || Ptc.CanBefriend(c, other) || HumanAIController.IsFriendly(c, other)) return false;
        if (Threatens(other, c) || Threatens(other, leader)) return true;
        if (other.AIController is HumanAIController || other.IsHuman)
            return other.TeamID == CharacterTeamType.Team2 || other.IsHostileEscortee ||
                (other.AIController is HumanAIController human && human.IsInHostileTeam(c));
        return !c.IsOnFriendlyTeam(other) && (other.TeamID == CharacterTeamType.Team2 ||
            other.AIController is EnemyAIController ai && (ai.AttackHumans ||
                (ai.IsInAggressiveState && ai.SelectedAiTarget?.Entity is Character victim && Ptc.Crew(victim))));
#else
        // Threats to a leader affect priority only after Combat has checked allegiance.
        return Combat.Hostile(c, other);
#endif
    }

    private static bool IsKick(Limb limb) => limb.type is LimbType.RightFoot or LimbType.LeftFoot;
    private static bool RamKey(Character c)
    {
#if PTC_LAB
        if (LabScriptedShift(c, out bool down)) return down;
#endif
        return PlayerInput.KeyDown(Keys.LeftShift) || PlayerInput.KeyDown(Keys.RightShift);
    }
    private static BodyAction Desired(Character c, bool feeding, bool ram=false) =>
        c.SelectedCharacter != null && !feeding ? BodyAction.None : ActionInput.Choose(
            Ptc.Mouth(c) != null, c.AnimController.InWater, c.AnimController.OnGround, feeding, ram);
    private static Limb Crown(Character c) => c.AnimController.Limbs.FirstOrDefault(l=>l.Name=="HeadArmor");
    // The exposed skull uses the very same per-body Attack instance, only for the duration
    // of UpdateAttack. No extra collider, damage modifier or second cooldown clock.
    private static readonly AccessTools.FieldRef<Limb,Attack> Mount = AccessTools.FieldRefAccess<Limb,Attack>("attack");
    private static Attack MoveSet(Limb l) => l?.type==LimbType.Head ? Crown(l.character)?.attack : l?.attack;
    private static bool ValidLimb(Character c, Limb limb, BodyAction action)
    {
        if (action == BodyAction.None || limb == null || limb.Removed || limb.IsSevered || limb.IsStuck || limb.Disabled ||
            MoveSet(limb) is not { Ranged:false } attack) return false;
        if (action==BodyAction.Ram)
        {
            if (!RamLimb(limb) || Ptc.Get(c).Stage==0 || Crown(c) is not {} shell) return false;
            return shell.IsSevered ? limb.type==LimbType.Head && Ptc.Plated(c) : limb==shell;
        }
        if (action==BodyAction.Kick ? !IsKick(limb) : limb.type!=LimbType.Jaw && limb.Name!="WaterAttack") return false;
        return attack.IsValidContext(c.GetAttackContexts());
    }
    private static Limb Ready(Character c, bool feeding=false, bool ram=false)
    {
        var action=Desired(c,feeding,ram);
        if(action==BodyAction.None || Get(c).Recovering(action==BodyAction.Ram)) return null;
        foreach(var limb in c.AnimController.Limbs)
            if (MoveSet(limb) is {CoolDownTimer:<=0,IsRunning:false} && ValidLimb(c,limb,action)) return limb;
        return null;
    }
    private static void CancelStrike(Actor a)
    {
        if(MoveSet(a.Strike) is {IsRunning:true} attack) attack.ResetAttackTimer();
        a.Strike=null;a.Victim=null;a.Obstacle=null;a.Windup=0;
    }
    private static Vector2 Contact(Character c,Limb limb,Character target,out float distance) => Contact(c,limb,target,out distance,out _);
    // From the surface towards the query point, in world axes and simulation units.
    // A capsule is a line segment plus a radius. Rectangles have zero radius.
    private static Vector2 SurfaceOffset(PhysicsBody body, Vector2 displayDelta)
    {
        var local = PhysicsBody.RotateVector(ConvertUnits.ToSimUnits(displayDelta), body.Rotation);
        var half = new Vector2(body.Width, body.Height) * .5f;
        var delta = local - Vector2.Clamp(local, -half, half);
        float length = delta.Length();
        return length <= body.Radius ? Vector2.Zero :
            PhysicsBody.RotateVector(delta * (1f - body.Radius / length), -body.Rotation);
    }

    private static float SurfaceGapSquared(PhysicsBody body, Vector2 displayDelta) =>
        SurfaceOffset(body, displayDelta).LengthSquared();

    private static float ReachFactor(Limb limb, Character target) => target.IsDead ? 1f :
        ActionInput.ReachFactor(IsKick(limb) ? BodyAction.Kick : RamLimb(limb) ? BodyAction.Ram : BodyAction.Bite);

    private static Vector2 Contact(Character c,Limb limb,Character target,out float distance,out Limb hit)
    {
        Vector2 from=c.AnimController.SimplePhysicsEnabled ? c.WorldPosition : limb.WorldPosition;
        float nearest=float.MaxValue, priority=float.MinValue;hit=null;
        if(!target.AnimController.SimplePhysicsEnabled)
            foreach(var part in target.AnimController.Limbs)
            {
                if(part.IsSevered || part.Removed || part.Disabled || part.body?.Enabled!=true || part.Params.IgnoreCollisions)continue;
                float d = SurfaceGapSquared(part.body, from - part.WorldPosition);
                if (d < nearest || (d == nearest && part.AttackPriority > priority))
                { nearest = d; priority = part.AttackPriority; hit = part; }
            }
        var result=hit?.WorldPosition ?? target.WorldPosition;
        // Use the same distance in AI, pointer ranking and UpdateAttack. Raycast and forces still
        // use the real target limb centre. No change to the native attack, obstacle or world scale.
        float gap = hit == null ? Vector2.Distance(from,result) : ConvertUnits.ToDisplayUnits(MathF.Sqrt(nearest));
        // A held meal keeps its old bite reach. The extra allowance is for combat only.
        distance = gap / (!target.IsDead && c.SelectedCharacter == target && Get(c).Feeding ? 1.20f : ReachFactor(limb, target));
        return result;
    }

    // Friendly humans require explicit aim. A station resident is not a new AI enemy.
    private static bool PreciseHuman(Character c, Character target) => target != null && target != c && target.IsHuman &&
        !target.IsPet && !Ptc.Is(target) && ((target.TeamID == c.TeamID && Ptc.Crew(target)) ||
        (target.TeamID == CharacterTeamType.FriendlyNPC && target.Submarine?.Info?.IsOutpost == true));

    private static float PointerDistance(Character target, Vector2 cursor)
    {
        // In each body's local frame a capsule is a line segment plus its radius.
        // This also handles circles and rectangular bodies. Ignore detached limbs.
        float best = float.PositiveInfinity;
        if (target.AnimController.SimplePhysicsEnabled) return best;
        foreach (var part in target.AnimController.Limbs)
        {
            if (part.Removed || part.IsSevered || part.body is not { FarseerBody: not null } body) continue;
            Vector2 delta = ConvertUnits.ToSimUnits(cursor - part.WorldPosition);
            float d = delta.LengthSquared();
            float tolerance = body.Radius + ConvertUnits.ToSimUnits(5f);
            float bound = tolerance + (body.Width + body.Height) * .5f;
            if (d >= best || d > bound * bound) continue;
            Vector2 local = PhysicsBody.RotateVector(delta, body.Rotation);
            float x = Math.Max(0, Math.Abs(local.X) - body.Width * .5f);
            float y = Math.Max(0, Math.Abs(local.Y) - body.Height * .5f);
            if (x * x + y * y <= tolerance * tolerance) best = d;
        }
        return best;
    }

    private static bool ManualTarget(Character c, Character target, bool allowCrew, out float pointer)
    {
        pointer = float.PositiveInfinity;
        if (Hostile(c, target)) return true;
        if (c != Character.Controlled || !c.IsKeyDown(InputType.Aim) || !Alive(target)) return false;
        if (target.IsHuman)
        {
            if (!allowCrew || !PreciseHuman(c, target)) return false;
            pointer = PointerDistance(target, c.CursorWorldPosition);
            return float.IsFinite(pointer);
        }
        // Deliberate aim may provoke allied wild kin. Pets remain protected.
        return !target.IsPet && !Ptc.Is(target) && !Ptc.OwnedPet(target) && !Ptc.Crew(target) && Ptc.CanBefriend(c, target);
    }

    private static Character Aim(Character c, Limb limb, bool allowCrew)
    {
        Vector2 start = c.WorldPosition, aim = c.CursorWorldPosition - start;
        float reach = aim.Length();
        aim = reach < .1f ? Vector2.UnitX * c.AnimController.Dir : aim / reach;
        Character direct = null;
        float closest = float.PositiveInfinity;
        Character best = null;
        float score = float.MaxValue;
        const float closeRadius = 55f;
        float closeSim = ConvertUnits.ToSimUnits(closeRadius);
        foreach (var target in Nearby(start, 650))
        {
            float pointer = float.PositiveInfinity;
            if (target == c || (target.IsDead ? IsKick(limb) || RamLimb(limb) || target.IsMachine : !ManualTarget(c, target, allowCrew, out pointer))) continue;
            // A nearby limb can be behind our centre while the visible target is straight
            // ahead. Rank the projected body, then let the native limb test physical reach.
            if (!MoveSet(limb).IsValidTarget(target)) continue;
            float Rank(Vector2 point)
            {
                var direction = point - start;
                float along = Vector2.Dot(direction, aim);
                float offset = Math.Abs(direction.X * aim.Y - direction.Y * aim.X);
                if (!ActionInput.WithinAim(along, offset, reach, !IsKick(limb) && !target.IsDead)) return float.PositiveInfinity;
                return offset + .2f * Math.Max(0, along);
            }
            float rank = Rank(target.WorldPosition);
            // When bodies overlap, all limb centres can be behind the cursor ray.
            // Use a small surface neighbourhood, not a second all-around attack.
            bool close = Vector2.DistanceSquared(target.WorldPosition, start) <= closeRadius * closeRadius;
            if (!target.AnimController.SimplePhysicsEnabled)
                foreach (var part in target.AnimController.Limbs)
                {
                    if (part.IsSevered || part.Removed || part.Disabled || part.body?.Enabled != true || part.Params.IgnoreCollisions) continue;
                    rank = Math.Min(rank, Rank(part.WorldPosition));
                    if (!close && SurfaceGapSquared(part.body, start - part.WorldPosition) <= closeSim * closeSim) close = true;
                }
            // Prefer the selected body over a nearer character along the same ray.
            // An overlap with equal pointer distances favours the non-crew target.
            if (!float.IsFinite(pointer)) pointer = PointerDistance(target, c.CursorWorldPosition);
            bool underPointer = float.IsFinite(pointer);
            bool fallback = !underPointer && (reach < .1f || !float.IsFinite(rank));
            if (fallback && (!close || target.IsDead || !Hostile(c, target))) continue;
            if (!underPointer && !fallback && rank >= score) continue;
            Contact(c, limb, target, out float distance, out var hit);
            if (fallback)
            {
                if (distance >= MoveSet(limb).DamageRange) continue;
                // Prefer in-reach forward targets, then contact, then distant windups.
                rank = 140f + 50f * distance / MoveSet(limb).DamageRange;
            }
            if (distance > Math.Max(MoveSet(limb).Range, MoveSet(limb).DamageRange) + 85) continue;
            // At contact check the live line from the actual attacking limb, not a
            // potentially one-second-old blocked view. UpdateAttack still raycasts.
            if (!(close && !target.IsDead ? ISpatialEntity.CheckVisibility((ISpatialEntity)hit ?? target, limb, false, false) : c.CanSeeTarget(target))) continue;
            if (underPointer && distance < MoveSet(limb).DamageRange &&
                (pointer < closest || (pointer == closest && PreciseHuman(c, direct) && !PreciseHuman(c, target))))
            {
                closest = pointer;
                direct = target;
            }
            if (distance >= MoveSet(limb).DamageRange) rank += 200;
            if (rank < score) { best = target; score = rank; }
        }
        return direct ?? best;
    }

    // Only a confirmed manual ram gets secondary contacts. Use the actual surface
    // nearest the crown, not the cursor or the centre of an oversized primary body.
    // Each character occurs once in Nearby. No recursive swing, extra combo or timer.
    private static void RamContacts(Character c,Limb limb,Character primary,Vector2 impact,Attack attack)
    {
        float radius=attack.DamageRange*.75f;
        foreach(var other in Nearby(impact,650).ToArray())
        {
            if(other==primary || other==c || !Alive(other) || !other.Enabled || !Hostile(c,other) || !attack.IsValidTarget(other))continue;
            Contact(c,limb,other,out float distance,out var part);
            if(part==null || distance>=attack.DamageRange ||
                ConvertUnits.ToDisplayUnits(MathF.Sqrt(SurfaceGapSquared(part.body,impact-part.WorldPosition)))>radius ||
                !ISpatialEntity.CheckVisibility(part,limb,false,false))continue;
            attack.DoDamageToLimb(c,part,limb.WorldPosition,1f,false,limb.body,limb);
        }
    }

    // Both control sources drive the SAME physical limb until vanilla finishes the swing.
    // Limb.UpdateAttack performs its own immediate obstruction/range test and ExecuteAttack.
    private static void Strike(Character c, Actor a, Limb limb, Character target, float dt)
    {
        bool feeding = Get(c).Feeding && target != null && c.SelectedCharacter == target;
        if (!Able(c) || c.IsClimbing || (c.SelectedCharacter != null && (!feeding || a.Obstacle != null)) ||
            !ValidLimb(c, limb, Desired(c, feeding || target?.IsDead == true, RamLimb(limb))))
        {
            CancelStrike(a);
            return;
        }
        bool starting = a.Strike == null;
        if (starting)
        {
            a.Strike = limb;
            a.Victim = target;
            a.Windup = RamLimb(limb) ? MoveSet(limb).Duration * .6f : 0;
            // An explicitly pointed body takes precedence. Aim assistance must not steal a wall click.
            if (!feeding && c == Character.Controlled && (target == null || !float.IsFinite(PointerDistance(target,c.CursorWorldPosition))) &&
                AimObstacle(c,a,limb)) a.Victim = target = null;
        }
        Vector2 pos = c.CursorWorldPosition;
        float distance = -1;
        Limb hit=null;
        if(a.Obstacle is MapEntity obstacle)
        {
            pos=obstacle.WorldPosition+a.ObstacleOffset;
            bool manual=c==Character.Controlled;
            if(!CanBreach(c,limb,obstacle) || (manual && !ObstaclePoint(obstacle,pos,limb.WorldPosition,out pos)) ||
                !ClearLine(limb,obstacle,pos)) {CancelStrike(a);return;}
            distance=Vector2.Distance(limb.WorldPosition,pos)/(manual ? ObstacleReach(limb) : 1f);
        }
        else if (target != null)
        {
            if (target.Removed || !target.Enabled || !MoveSet(limb).IsValidTarget(target) ||
                (feeding ? target.IsDead :
                 target.IsDead ? IsKick(limb) || RamLimb(limb) || target.IsMachine || (c != Character.Controlled && !CanFeed(c, target)) :
                    c == Character.Controlled ? !ManualTarget(c, target, true, out _) : !Hostile(c, target, a.Leader)))
            {
                CancelStrike(a);
                return;
            }
            pos = Contact(c, limb, target, out distance,out hit);
        }
        if (a.Windup>0)
        {
            // Brace with the native animation controller, then let the original force-on-limbs
            // list deliver the entire swing. No transform write or supplemental impact.
            a.Windup-=dt;
            if (c.AnimController.GetLimb(LimbType.Head) is { IsSevered:false } head)
            {
                Vector2 aim=pos-head.WorldPosition;
                if (aim.LengthSquared()>1)head.MoveToPos(head.SimPosition-Vector2.Normalize(aim)*head.body.Radius*.45f,
                    head.Params.SteerForce);
            }
            return;
        }
        if (!MoveSet(limb).IsRunning) c.PlaySound(CharacterSound.SoundType.Attack, float.MaxValue);
        Vector2 sim = ConvertUnits.ToSimUnits(pos - (c.Submarine?.Position ?? Vector2.Zero));
        if ((sim - limb.SimPosition).LengthSquared() < .000001f) sim.X += .001f * c.AnimController.Dir;
        // Use the native result. A miss, obstruction or an invulnerable target should not
        // flash the impact mark just because an animation has started.
        var old=limb.attack;var attack=MoveSet(limb);
        try
        {
            if(old!=attack)Mount(limb)=attack;
            bool splash=c==Character.Controlled && RamLimb(limb) && !feeding && hit!=null && Alive(target);
            Vector2 impact=splash ? limb.WorldPosition-ConvertUnits.ToDisplayUnits(SurfaceOffset(hit.body,limb.WorldPosition-pos)) : pos;
            if(limb.UpdateAttack(dt,sim,a.Obstacle ?? target,out var result,distance,hit) && result.Damage>0)
            {
                if(splash && c==Character.Controlled && Alive(c))RamContacts(c,limb,target,impact,attack);
                if(c==Character.Controlled)a.ImpactUntil=Timing.TotalTime+.12;
                if(!IsKick(limb)) Calls.Emit(c,RamLimb(limb)?"ram":"bite");
            }
        }
        finally { if(old!=attack)Mount(limb)=old; }
        if (!attack.IsRunning) CancelStrike(a);
    }

    private static void Control(Character __instance, float deltaTime, ref bool ___wasFiring)
    {
        Character c = __instance;
        if (!Managed(c)) return;
        bool aim = c.IsKeyDown(InputType.Aim), shoot = c.IsKeyDown(InputType.Shoot);
        // Suppress vanilla closest-limb selection and item fire for both control sources.
        c.ClearInput(InputType.Attack);
        c.ClearInput(InputType.Shoot);
        Get(c).Feeding = false; // renewed by this simulation step's player or native AI request
        if (c != Character.Controlled) return;
        // ControlLocalPlayer uses this flag to discard a shared Shoot/Select or Shoot/Use release.
        ___wasFiring |= aim && shoot;
        var a = State(c);
        if (!a.Manual) TakeControl(c, a);
        bool blocked = !Able(c) || c.IsClimbing || MouthInputBusy(c) || c.IsKeyDown(InputType.Ragdoll);
        bool held = shoot || PlayerInput.KeyDown(InputType.Shoot);
        bool request = ActionInput.Trigger(aim, shoot, held, blocked, ref swallowShoot);
        if (!held) a.HeldAttack = false;
        if (request && !a.HeldAttack) { a.HeldRam = c.SelectedCharacter == null && Ptc.Mouth(c) == null && RamKey(c); a.HeldAttack = true; }
        if (blocked)
        {
            CancelStrike(a);
            return;
        }
        if (aim) c.AnimController.TargetDir = c.CursorWorldPosition.X < c.WorldPosition.X ? Direction.Left : Direction.Right;
        if (c.SelectedCharacter is { } selected)
        {
            if (request || a.Strike != null && a.Victim == selected && !selected.IsDead)
                FeedSelected(c, selected, deltaTime);
            else CancelStrike(a);
            return;
        }
        if (!request && a.Strike == null) return;
        var limb = a.Strike ?? Ready(c,ram:a.HeldRam);
        if (limb == null) return;
        // Resample until impact. The initial click can precede actual contact by several
        // physics frames. ExecuteAttack closes the strike and owns the cooldown.
        if (a.Strike == null) refresh = 0; // a new arrival must be visible on a short first bite
        var victim = a.Victim;
        // Never pick up a passing crew member part-way through an empty swing.
        // If the pointer leaves a selected ally, finish the swing as a miss.
        if (victim != null && !victim.Removed && !victim.IsDead && PreciseHuman(c, victim) &&
            !ManualTarget(c, victim, true, out _)) victim = null;
        if (a.Obstacle==null && (victim == null || victim.Removed || !victim.Enabled)) victim = Aim(c, limb, a.Strike == null && request);
        if (a.Strike != null) a.Victim = victim;
        Strike(c, a, limb, victim, deltaTime);
    }
}
