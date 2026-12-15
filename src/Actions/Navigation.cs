using System;
using Barotrauma;
using FarseerPhysics;
using Microsoft.Xna.Framework;
using static PetraptorCrew.Ptc;

namespace PetraptorCrew;

internal static partial class Actions
{
    private static bool Home(Submarine sub) => sub != null && !sub.Removed && sub.TeamID == CharacterTeamType.Team1 &&
        (sub == Submarine.MainSub || (sub.Info?.IsPlayer == true && sub.IsConnectedTo(Submarine.MainSub)));
    private static bool OnBoard(Character c) => c.CurrentHull != null && Home(c.CurrentHull.Submarine);
    private static bool Indoor(PathNode node) => node.Waypoint.CurrentHull != null;
    private static bool Outside(PathNode node) => node.Waypoint.CurrentHull == null;

    private static void ResetRoute(Actor a)
    {
        a.Nav?.ResetPath();
        a.Nav?.Reset();
        a.Route = null;
        a.RouteSub = null;
        a.Still = a.Travel = a.Replan = a.NoGain = 0;
        a.BestDistance = float.MaxValue;
        a.Reached.Clear();
    }
    private static void Halt(Character c)
    {
        c.AIController?.SteeringManager?.Reset();
        c.AnimController.TargetMovement = Vector2.Zero;
        c.AnimController.IgnorePlatforms = c.IsClimbing;
    }

    // Use actual navigable interior waypoints, never the submarine's geometric centre.
    private static WayPoint Destination(Character c, Actor a, bool patrol)
    {
        WayPoint choice = null;
        float score = float.MaxValue;
        int count = 0;
        foreach (var point in WayPoint.WayPointList)
        {
            if (point.Removed || point.SpawnType != SpawnType.Path || point.CurrentHull == null ||
                (!patrol && !Home(point.Submarine)) || !Connected(Room(c)?.Submarine,point.Submarine) || !point.IsTraversable || point.ConnectedDoor != null || point.Ladders != null) continue;
            float distance = Vector2.DistanceSquared(c.WorldPosition, point.WorldPosition);
            if (patrol)
            {
                if (Vector2.DistanceSquared(AnchorWorld(a),point.WorldPosition)>500*500)continue;
                if (distance > 160 * 160 && Random.Shared.Next(++count) == 0) choice = point;
            }
            else if (distance < score) { score = distance; choice = point; }
        }
        return choice;
    }

    // Only a native idle/patrol branch consumes a point order. Attack, escape,
    // eating and observation are not dispatched by this adapter. The engine calls
    // steering.Update and ApplyMovementLimits exactly once, after its state switch.
    // Aim at the outside of the opening first. A diagonal seek to the other
    // side can run into the hull well above the gap and slide away from it.
    internal static Vector2 EscortPoint(Vector2 pos,Vector2 opening,Vector2 inward,float size,bool entering)
    {
        float lateral=Math.Abs(Vector2.Dot(pos-opening,new Vector2(-inward.Y,inward.X)));
        float width=Math.Clamp(size*.23f,12,46);
        if(entering && lateral>width)return opening-inward*125f;
        return opening+inward*(entering?90f:-90f);
    }
    // The normal open-water Follow branch applies a large avoidance force
    // near a hull. Keep the waiting point OUTSIDE while the leader is outside.
    // This only changes the steering target. It cannot mint a passage.
    private static bool AwaitEntry(Character c,Character human,Partner p,Actor a,float dt)
    {
        if(!human.IsHuman || !c.InWater || Room(c)!=null || Room(human)!=null)return false;
        Gap opening=null;float closest=350*350;
        foreach(var g in Openings())
        {
            if(!Exterior(g) || g.Open<.8f || g.FlowTargetHull==null)continue;
            float distance=Vector2.DistanceSquared(g.WorldPosition,human.WorldPosition);
            if(distance>=closest || Vector2.DistanceSquared(g.WorldPosition,c.WorldPosition)>650*650)continue;
            closest=distance;opening=g;
        }
        if(opening==null)return false;
        Vector2 axis=opening.IsHorizontal?Vector2.UnitX:Vector2.UnitY;
        if(Vector2.Dot(opening.FlowTargetHull.WorldPosition-opening.WorldPosition,axis)>0)axis=-axis;
        if(Vector2.Dot(human.WorldPosition-opening.WorldPosition,axis)<0)return false;
        var waiting=opening.WorldPosition+axis*175;
        if(Hull.FindHull(waiting)!=null)return false;
        Move(c,p,a,"queue",waiting,null,40,dt);
        return true;
    }
    private static bool OrderSteering(EnemyAIController __instance,float deltaTime)
    {
        var ai=__instance;var c=ai.Character;
        if(!Managed(c) || ai.State is not (AIState.Idle or AIState.Patrol or AIState.Follow))return true;
        var a=State(c);var p=Get(c);
        if(a.Holding || a.Backoff>0 || !Able(c)) {Halt(c);return false;}
        if(p.Order=="roam")return true;
        if(p.Order=="breach"){ExecuteBreach(c,p,a,deltaTime);return false;}
        if(p.Order is "follow" or "guard" && a.Leader!=null)
        {
            var leader=a.Leader;
            if(!SameArea(c,leader))
            {
                var via=a.Transit.Via;
                if(!a.Transit.Allows(c,a,via)){Halt(c);return false;}
                var inside=Room(leader);
                var inward=inside??Room(c);
                if(inward==null){Halt(c);return false;}
                Vector2 axis=via.IsHorizontal?Vector2.UnitX:Vector2.UnitY;
                float sign=Vector2.Dot(inward.WorldPosition-via.WorldPosition,axis)<0?-1:1;
                var dest=EscortPoint(c.WorldPosition,via.WorldPosition,axis*sign,via.Size,inside!=null);
                // On exit vanilla releases caught limbs and reorients the fish.
                // Outside it can steer away from a tight gap while turning. Keep
                // the aligned seek instead of oscillating at the handoff radius.
                if(inside==null && c.InWater && Vector2.DistanceSquared(c.WorldPosition,via.WorldPosition)<=170*170)
                {
                    ai.SteeringManager.Reset();
                    if(a.Transit.BackOff(c.WorldPosition-via.WorldPosition))
                    {
                        // Retreat only to a point in the approach hull. Neither phase changes
                        // collisions, extends the deadline or bypasses the current opening check.
                        var approach=via.WorldPosition+axis*sign*105;
                        if(Hull.FindHull(approach,inward)!=inward)approach=inward.WorldPosition;
                        Move(c,p,a,"queue",approach,inward.Submarine,12,deltaTime);
                        return false;
                    }
                    if(ai.SteerThroughGap(via,dest,deltaTime,170,true))return false;
                }
                Move(c,p,a,"escort",dest,inside?.Submarine,15,deltaTime);
            }
            else if(AwaitEntry(c,leader,p,a,deltaTime))return false;
            else if(ai.State==AIState.Follow && p.Squad==0)return true;
            else Move(c,p,a,"follow",Formation(c,leader.WorldPosition,leader.Submarine,95),leader.Submarine,p.Squad==0?120:70,deltaTime);
            return false;
        }
        if(p.Order=="return")
        {
            if(OnBoard(c)){Issue(c,"stay");Halt(c);return false;}
            if(a.Goal==null || a.Goal.Removed)a.Goal=Destination(c,a,false);
            if(a.Goal==null){Blocked(c,p,a);return false;}
            Move(c,p,a,"return",a.Goal.WorldPosition,a.Goal.Submarine,30,deltaTime);return false;
        }
        if(p.Order=="patrol" && a.HasAnchor && a.AnchorSub!=null)
        {
            if((a.Idle-=deltaTime)>0)return true;
            if(a.Goal==null || a.Goal.Removed)a.Goal=Destination(c,a,true);
            if(a.Goal!=null)
            {
                if(Move(c,p,a,"patrol",a.Goal.WorldPosition,a.Goal.Submarine,80,deltaTime)){a.Goal=null;a.Idle=3;}
                return false;
            }
        }
        if(a.HasAnchor && p.Order is "goto" or "stay" or "patrol")
        {
            if(p.Order!="goto" && Vector2.DistanceSquared(AnchorWorld(a),c.WorldPosition)<(p.Order=="stay"?80*80:450*450))
            {if(p.Order=="patrol")return true;Halt(c);return false;}
            if(Move(c,p,a,p.Order,AnchorWorld(a),a.AnchorSub,55,deltaTime) && p.Order=="goto") Issue(c,"stay");
            return false;
        }
        return true;
    }

    private static void Blocked(Character c, Partner p, Actor a)
    {
        Halt(c);
        a.Transit.Reset();
        if (c.IsClimbing) c.StopClimbing();
        if (a.Warn <= 0)
        {
            Message(c, p.Order == "return" ? L("ptc.ui.return_blocked", "Return blocked. Holding here.") :
                L("ptc.ui.path_blocked", "Path blocked. Movement stopped."));
            a.Warn = 12;
        }
        var blocked = a.Enemy ?? p.Target;
        if (Temporary(p.Order)) Resume(c,p,a);
        else { a.Enemy = p.Target = null; CancelStrike(a); ResetRoute(a); a.Backoff=6; }
        a.Ignore = blocked;
        a.IgnoreFor = 12;
        ClearIntent(p);
    }

    private static bool Move(Character c, Partner p, Actor a, string route, Vector2 world, Submarine sub, float stop, float dt)
    {
        var ai = c.AIController;
        if (ai == null || !float.IsFinite(world.X) || !float.IsFinite(world.Y)) { Blocked(c, p, a); return false; }
        var anim = c.AnimController;
        Vector2 delta = world - c.WorldPosition;
        bool onFoot = !anim.InWater && !c.IsClimbing;
        bool level = !onFoot || Math.Abs(delta.Y) < 85;
        bool same = c.Submarine == sub;
        float distance = delta.Length();
        Vector2 sim = Submarine.GetRelativeSimPositionFromWorldPosition(world, c.Submarine, sub);
        bool close = distance <= stop || (onFoot && Math.Abs(delta.X) < stop && level);
        bool clear = same && level && (close || (sub == null && anim.InWater) || distance < 350) &&
            (distance < 1 || Submarine.CheckVisibility(c.SimPosition, sim) == null);
        if (close && clear && (route != "return" || OnBoard(c)))
        {
            Halt(c);
            if (a.Route != null) ResetRoute(a);
            return true;
        }
        if (a.Route != route || a.RouteSub != sub)
        {
            ResetRoute(a);
            a.Route = route;
            a.RouteSub = sub;
            a.Progress = c.Position;
            a.ProgressSub = c.Submarine;
        }
        // Ragdoll movement alone is not evidence of progress. Re-crossing the same two
        // door nodes must not reset the watchdog. A real detour can pass new waypoints.
        a.NoGain += dt;
        if (distance < a.BestDistance - 30 || a.ProgressSub != c.Submarine)
        {
            a.BestDistance = distance;
            a.NoGain = 0;
        }
        if (a.Nav?.CurrentPath?.PrevNode is WayPoint passed && a.Reached.Add(passed)) a.NoGain = 0;
        a.Travel += dt;
        a.Still += dt;
        if (a.ProgressSub != c.Submarine || Vector2.DistanceSquared(c.Position, a.Progress) > 22 * 22)
        {
            a.ProgressSub = c.Submarine;
            a.Progress = c.Position;
            a.Still = 0;
        }
        if (a.Still > 5f || a.NoGain > 14f || (route is "fight" or "feed" && a.Travel > (p.Order == "attack" ? 45f : 9f)))
        {
            Blocked(c, p, a);
            return false;
        }

        var manager=ai.SteeringManager;
        var nav=a.Nav=manager as IndoorsSteeringManager;
        manager.Reset();
        if(nav==null)
        {
            manager.SteeringSeek(sim,2f);
            if(route is not ("escort" or "queue"))manager.SteeringAvoid(dt,ai.AvoidLookAheadDistance,2f);
            return false;
        }
        bool direct = !c.IsClimbing && (clear && (anim.InWater || Math.Abs(delta.Y) < 45) ||
            route=="escort" && anim.InWater && distance<245 && a.Transit.Allows(c,a,a.Transit.Via));
        if (direct)
        {
            nav.ResetPath();
            nav.SteeringSeekSimple(sim);
        }
        else
        {
            // The engine advances nodes, selects usable ladder segments and presses only
            // accessible controllers. No door state, collision mask or transform is forced.
            nav.SteeringSeek(sim, 1f, ai.MinGapSize, nav.IsStartNodeOnCharactersSide,
                sub == null ? Outside : Indoor, checkVisiblity: true);
            if (nav.CurrentPath?.Unreachable == true)
            {
                if (c.Submarine == null && sub == null && anim.InWater)
                {
                    nav.SteeringSeekSimple(sim);
                    nav.SteeringAvoid(dt, ai.AvoidLookAheadDistance, 2f);
                }
                else if ((a.Replan += dt) > 1.6f) { Blocked(c, p, a); return false; }
            }
            else a.Replan = 0;
        }
        return false;
    }

    private static void SquadSpacing(Character c,Partner p,Actor a)
    {
        var anim=c.AnimController;var steer=anim.TargetMovement;
        if(p.Squad>0 && !c.IsClimbing && a.Still<.8f)
        {
            foreach(var peer in Nearby(c.WorldPosition,130))
            {
                if(peer==c || !Alive(peer) || Get(peer)?.Squad!=p.Squad || peer.Submarine!=c.Submarine)continue;
                var gap=peer.WorldPosition-c.WorldPosition;
                if(gap.LengthSquared()>110*110 || Vector2.Dot(gap,steer)<=0)continue;
                // A bounded yield at shared path nodes. Never pull or teleport either actor.
                if(actors.TryGetValue(peer,out var other) && a.Nav?.CurrentPath?.CurrentNode is {} node &&
                    node==other.Nav?.CurrentPath?.CurrentNode && string.CompareOrdinal(Get(peer).Id,p.Id)<0)steer*=.36f;
                else if(anim.InWater && gap.LengthSquared()>1)steer-=Vector2.Normalize(gap)*Math.Min(.45f,steer.Length()*.35f);
                else steer*=.78f;
                break;
            }
        }
        if (c.IsClimbing && Math.Abs(steer.Y) > .05f) steer = new Vector2(0, Math.Sign(steer.Y));
        anim.TargetMovement=steer;
        if(p.ActiveFollow && a.Leader!=null && anim.InWater && !c.IsClimbing && !a.Holding && a.Backoff<=0 && c.SelectedCharacter==null)
        {
            var delta=a.Leader.WorldPosition-c.WorldPosition;
            p.BoostWanted=delta.LengthSquared()>600*600 && a.Still<.55f && a.NoGain<2f && steer.LengthSquared()>.2f &&
                Vector2.Dot(steer,delta)>delta.Length()*.55f &&
                Submarine.CheckVisibility(c.SimPosition,c.SimPosition+Vector2.Normalize(steer)*2.5f)==null;
        }
    }
}
