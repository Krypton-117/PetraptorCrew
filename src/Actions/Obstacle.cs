using System;
using System.Linq;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Barotrauma;
using Barotrauma.Items.Components;
using FarseerPhysics;
using Microsoft.Xna.Framework;
namespace PetraptorCrew;
internal static partial class Actions
{
    private static bool AlliedHull(Character c, Submarine sub) =>
        Home(sub) || sub.Info.IsPlayer && sub.TeamID == c.TeamID;

    private static bool Breakable(MapEntity e, bool manual = false)
    {
        if (e == null || e.Removed || e.Submarine is { Removed:true } or { GodMode:true }) return false;
        // Manual attacks are independent of vessel class, team, level and docking state.
        // The narrower ownership rules belong exclusively to a commanded AI breach.
        if (!manual)
        {
            if (e.Submarine is not { Info:{} info } sub) return false;
            var level=Level.Loaded;
            bool abandoned=level!=null && info.IsOutpost && (level.StartOutpost==sub ? level.StartLocation : level.EndOutpost==sub ? level.EndLocation : null)?.Type?.Identifier=="abandoned";
            if (!info.IsPlayer && !Home(sub) && !info.IsWreck && !info.IsRuin && !abandoned) return false;
        }
        return e switch {
            Structure wall => wall.HasBody && (manual || !wall.IsPlatform) && !wall.Indestructible,
            Item it => !it.Indestructible && !it.InvulnerableToDamage && it.Condition>0 &&
                it.ParentInventory==null && !it.IsSalvageMissionItem && !it.HasTag("missionitem".ToIdentifier()) &&
                (it.GetComponent<Door>()!=null ? manual || it.Prefab.DamagedByMonsters :
                    it.HasTag("breakable".ToIdentifier()) && (manual || it.Prefab.DamagedByMonsters)),
            _ => false
        };
    }
    private static bool CanBreach(Character c,Limb limb, MapEntity target)
    {
        if (c == null || limb == null || limb.character != c || IsKick(limb) || MoveSet(limb) is not { } attack ||
            !Breakable(target, manual: c == Character.Controlled) || !attack.IsValidTarget(target)) return false;
        // Apply ownership only to AI target selection and revalidate it every swing.
        // A detached friendly shuttle is outside the navigation graph but still allied.
        var sub = target.Submarine;
        if (c != Character.Controlled && AlliedHull(c,sub)) return false;
        // Structure.AddDamage already applies GetStructureDamage to every intersected section.
        return target is Structure ? attack.GetStructureDamage(1f) > 0 : attack.GetItemDamage(1f) > 0;
    }
    private static bool ClearLine(Limb limb,MapEntity e,Vector2 pos)
    {
        Vector2 offset=e.Submarine?.Position ?? Vector2.Zero;
        var first=Submarine.CheckVisibility(ConvertUnits.ToSimUnits(limb.WorldPosition-offset),ConvertUnits.ToSimUnits(pos-offset));
        return first==null || first.UserData==e || first.UserData is ItemComponent component && component.Item==e;
    }
    // Aimed section, not the entire length of a floor. Match the rotation and flips
    // used by Structure.AddDamage, and recompute against the moving vessel at contact.
    private static float BodyAngle(MapEntity e) => e is Structure w && !MathUtils.NearlyEqual(w.BodyRotation,0f)
        ? w.BodyRotation + ((w.IsHorizontal ? w.FlippedX : w.FlippedY) ? MathF.PI : 0f) : 0f;
    private static bool ContainsPoint(MapEntity e,Vector2 point)
    {
        var r=e.WorldRect;
        float angle=BodyAngle(e);
        if(angle!=0f)point=MathUtils.RotatePointAroundTarget(point,e.WorldPosition,angle);
        return point.X>=r.X && point.X<=r.Right && point.Y<=r.Y && point.Y>=r.Y-r.Height;
    }
    private static bool ObstaclePoint(MapEntity e,Vector2 cursor,Vector2 from,out Vector2 point)
    {
        point=cursor;
        var r=e.WorldRect;
        float angle=BodyAngle(e);
        if(e is Structure wall)
        {
            int index=wall.FindSectionIndex(cursor,world:true,clamp:true);
            if(index<0 || wall.SectionBodyDisabled(index) || wall.Sections[index].NoPhysicsBody)return false;
            r=wall.Sections[index].WorldRect;
            if(angle!=0f)from=MathUtils.RotatePointAroundTarget(from,e.WorldPosition,angle);
        }
        point=Vector2.Clamp(from,new Vector2(r.X,r.Y-r.Height),new Vector2(r.Right,r.Y));
        if(angle!=0f)point=MathUtils.RotatePointAroundTarget(point,e.WorldPosition,-angle);
        return true;
    }

    private static bool ManualImpact(Character c,IDamageable target,out Actor actor)
    {
        actor=null;
        return c!=null && c==Character.Controlled && Managed(c) && actors.TryGetValue(c,out actor) &&
            actor.Manual && actor.Obstacle==target && actor.Strike!=null && target is MapEntity e && CanBreach(c,actor.Strike,e);
    }
    // Only relax the monster filter inside the current controlled limb's ExecuteAttack.
    // Alien doors without buttons often omit DamagedByMonsters. No prefab is changed.
    private static bool AcceptImpact(bool native,Limb limb,IDamageable target) => native ||
        target is Item && ManualImpact(limb.character,target,out var actor) && actor.Strike==limb;
    private static bool SkipPlatform(bool platform,Structure wall,Character attacker) =>
        platform && !ManualImpact(attacker,wall,out _);
    private static IEnumerable<CodeInstruction> ImpactGate(IEnumerable<CodeInstruction> instructions,MethodBase __originalMethod)
    {
        bool item=__originalMethod.DeclaringType==typeof(Limb);
        var getter=item ? AccessTools.PropertyGetter(typeof(ItemPrefab),nameof(ItemPrefab.DamagedByMonsters)) :
            AccessTools.PropertyGetter(typeof(StructurePrefab),nameof(StructurePrefab.Platform));
        var hook=AccessTools.DeclaredMethod(typeof(Actions),item?nameof(AcceptImpact):nameof(SkipPlatform));
        bool section=!item && __originalMethod.GetParameters()[0].ParameterType==typeof(int);
        int sites=0;
        foreach(var code in instructions)
        {
            yield return code;
            if(!code.Calls(getter))continue;
            sites++;
            yield return new CodeInstruction(OpCodes.Ldarg_0);
            yield return new CodeInstruction(section?OpCodes.Ldarg_3:OpCodes.Ldarg_1);
            yield return new CodeInstruction(OpCodes.Call,hook);
        }
        if(sites!=1)throw new MissingMethodException($"Unexpected {__originalMethod.Name} impact sites: {sites}");
    }
    // A pass-through platform is never a pressure boundary. SetDamage also runs when
    // reloading a damaged section. Keep its normal health, callbacks and body rebuild,
    // but take the native no-gap branch before it can create a spurious sea connection.
    private static float LeakThreshold(float fraction,Structure wall) => wall.IsPlatform && Ptc.Active ? float.MaxValue : fraction;
    private static IEnumerable<CodeInstruction> PlatformSeal(IEnumerable<CodeInstruction> instructions)
    {
        var health=AccessTools.PropertyGetter(typeof(Structure),nameof(Structure.MaxHealth));
        bool afterHealth=false;int sites=0;
        foreach(var code in instructions)
        {
            yield return code;
            if(afterHealth && code.opcode==OpCodes.Ldc_R4 && (float)code.operand==.1f)
            {
                sites++;
                yield return new CodeInstruction(OpCodes.Ldarg_0);
                yield return new CodeInstruction(OpCodes.Call,AccessTools.DeclaredMethod(typeof(Actions),nameof(LeakThreshold)));
            }
            afterHealth=code.Calls(health);
        }
        if(sites!=1)throw new MissingMethodException($"Unexpected wall leak threshold count {sites}");
    }
    private static void ContactOrigin(Structure __instance,Character attacker,Attack attack,ref Vector2 worldPosition)
    {
        if(!ManualImpact(attacker,__instance,out var a) || a.Strike.attack!=attack)return;
        // Limb.ExecuteAttack passes the limb centre. For an extended contact only,
        // advance the native damage circle just enough to touch the selected section.
        if(!ObstaclePoint(__instance,__instance.WorldPosition+a.ObstacleOffset,worldPosition,out var point))return;
        var delta=point-worldPosition;
        if(delta.LengthSquared()>=attack.DamageRange*attack.DamageRange && delta.LengthSquared()>0)
            worldPosition=point-Vector2.Normalize(delta)*Math.Max(0f,attack.DamageRange-1f);
    }
    private static void InstallImpacts(Harmony h)
    {
        var gate=new HarmonyMethod(typeof(Actions),nameof(ImpactGate));
        h.Patch(AccessTools.DeclaredMethod(typeof(Limb),nameof(Limb.ExecuteAttack)),transpiler:gate);
        h.Patch(AccessTools.DeclaredMethod(typeof(Structure),nameof(Structure.AddDamage),
            new[]{typeof(Character),typeof(Vector2),typeof(Attack),typeof(Vector2),typeof(float),typeof(bool)}),
            prefix:new HarmonyMethod(typeof(Actions),nameof(ContactOrigin)),transpiler:gate);
        h.Patch(AccessTools.DeclaredMethod(typeof(Structure),nameof(Structure.AddDamage),
            new[]{typeof(int),typeof(float),typeof(Character),typeof(bool),typeof(bool)}),transpiler:gate);
        h.Patch(AccessTools.DeclaredMethod(typeof(Structure),nameof(Structure.SetDamage)),
            transpiler:new HarmonyMethod(typeof(Actions),nameof(PlatformSeal)));
    }

    // A point order is the sole way an AI acquires a structure. Navigation and hostile
    // selection never call this. Do not persist an entity reference into another round.
    private static bool OrderBreach(Vector2 world)
    {
        bool Valid(MapEntity e) => ContainsPoint(e,world) && Breakable(e) && !AlliedHull(subject,e.Submarine);
        MapEntity selected = (MapEntity)Item.ItemList.FirstOrDefault(i=>Valid(i)) ??
            Structure.WallList.FirstOrDefault(s=>Valid(s));
        if (selected == null) return false;
        bool ordered = false;
        foreach (var c in SelectedSquad())
        {
            if (AlliedHull(c,selected.Submarine) || Ptc.Mouth(c)!=null) continue;
            var a=State(c);
            var p=Ptc.Get(c);
            if (LongOrder(p.Order)) p.Previous=p.Order;
            p.Target=null;
            p.Order="breach";
            a.BreachTarget=selected;
            a.BreachOffset=world-selected.WorldPosition;
            a.BreachTime=0;
            BeginCommand(c,p,a);
            ordered=true;
        }
        return ordered;
    }

    private static void ExecuteBreach(Character c, Partner p, Actor a, float dt)
    {
        var target = a.BreachTarget;
        if (!Breakable(target) || AlliedHull(c,target.Submarine) || Ptc.Mouth(c)!=null ||
            (a.BreachTime+=dt)>60f || target is Item i && i.GetComponent<Door>() is { IsOpen:true })
        {
            Resume(c,p,a);
            return;
        }
        Vector2 point = target.WorldPosition+a.BreachOffset;
        if (target is Structure wall)
        {
            int index=wall.FindSectionIndex(point,world:true);
            if (index<0 || index>=wall.SectionCount || wall.SectionBodyDisabled(index))
            {
                Resume(c,p,a);
                return;
            }
        }
        if (a.Strike!=null)
        {
            Halt(c);
            if (a.Obstacle!=target) CancelStrike(a);
            else Strike(c,a,a.Strike,null,dt);
            return;
        }
        Vector2 delta=point-c.WorldPosition;
        if (delta.X!=0) c.AnimController.TargetDir=delta.X>0?Direction.Right:Direction.Left;
        var limb=Ready(c,ram:true)??Ready(c);
        if (limb!=null && !CanBreach(c,limb,target)) { Resume(c,p,a); return; }
        if (limb!=null && !c.IsClimbing && Vector2.Distance(limb.WorldPosition,point)<MoveSet(limb).DamageRange &&
            ClearLine(limb,target,point))
        {
            Halt(c);
            ResetRoute(a);
            a.Obstacle=(IDamageable)target;
            a.ObstacleOffset=a.BreachOffset;
            Strike(c,a,limb,null,dt);
            return;
        }
        if (delta.LengthSquared()<=1 || (limb==null && delta.LengthSquared()<95*95)) { Halt(c); return; }
        Vector2 near=point-Vector2.Normalize(delta)*35;
        Move(c,p,a,"breach",near,Hull.FindHull(near)?.Submarine,20,dt);
    }

    private static float ObstacleReach(Limb limb) => ActionInput.ReachFactor(Ptc.RamLimb(limb)?BodyAction.Ram:BodyAction.Bite);
    private static bool AimObstacle(Character c,Actor a,Limb limb)
    {
        // A deliberate manual bite or ram, never AI navigation or a passing mouse during a swing.
        var point=c.CursorWorldPosition;
        bool Try(MapEntity e)
        {
            if(!ContainsPoint(e,point) || !CanBreach(c,limb,e) ||
                !ObstaclePoint(e,point,limb.WorldPosition,out var contact) ||
                Vector2.Distance(limb.WorldPosition,contact)>Math.Max(MoveSet(limb).Range+40,ObstacleReach(limb)*MoveSet(limb).DamageRange) ||
                !ClearLine(limb,e,contact))return false;
            // CursorWorldPosition and WorldRect both include the submarine offset.
            a.Obstacle=(IDamageable)e;a.ObstacleOffset=point-e.WorldPosition;return true;
        }
        if (c != Character.Controlled || IsKick(limb) || !c.IsKeyDown(InputType.Aim)) return false;
        foreach(var door in Item.ItemList)if(Try(door))return true;
        foreach(var wall in Structure.WallList)if(Try(wall))return true;
        return false;
    }
}

