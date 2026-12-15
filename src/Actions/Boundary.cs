using System;
using System.Collections.Generic;
using Barotrauma;
using Microsoft.Xna.Framework;
using static PetraptorCrew.Ptc;
namespace PetraptorCrew;

internal static partial class Actions
{
    // Character.Submarine may still reference the previous coordinate system for
    // a step. Resolve the containing room in world coordinates before changing sides.
    private static Hull Room(Character c) => Hull.FindHull(c.WorldPosition,c.CurrentHull);
    private static bool Connected(Submarine a,Submarine b)=>a==b || a!=null && b!=null && a.IsConnectedTo(b);
    private static bool SameArea(Character c,Character other)=>Connected(Room(c)?.Submarine,Room(other)?.Submarine);
    private static bool Exterior(Gap gap)=>gap!=null && !gap.Removed && !gap.IsDisabled && !gap.IsRoomToRoom && gap.Submarine!=null;
    private static readonly List<Gap> exits=new();
    private static double nextExits;
    private static List<Gap> Openings()
    {
        if(Timing.TotalTimeUnpaused>=nextExits)
        {
            exits.Clear();foreach(var gap in Gap.GapList)if(Exterior(gap))exits.Add(gap);
            nextExits=Timing.TotalTimeUnpaused+.25;
        }
        return exits;
    }
    // Segment vs. opening strip; horizontal gap denotes horizontal flow (vertical wall).
    internal static bool Through(Vector2 start,Vector2 end,Vector2 center,bool horizontal,float size,float margin)
    {
        if(!float.IsFinite(size) || !float.IsFinite(margin) || size<=0 || margin<0)return false;
        if(!horizontal){start=new Vector2(start.Y,start.X);end=new Vector2(end.Y,end.X);center=new Vector2(center.Y,center.X);}
        float dx=end.X-start.X;
        if(Math.Abs(dx)<.001f)return false;
        float t=(center.X-start.X)/dx;
        if(t<0 || t>1 || !float.IsFinite(t))return false;
        return Math.Abs(start.Y+(end.Y-start.Y)*t-center.Y)<=size*.5f+margin;
    }
    private static bool Crosses(Gap g,Vector2 start,Vector2 end,float margin)=>
        Through(start,end,g.WorldPosition,g.IsHorizontal,g.Size,margin);
    private sealed class Passage
    {
        private Character leader;
        private Hull before;
        private Vector2 previous;
        private bool observed;
        private double expiresAt;
        private Submarine from,to;
        private Gap via;
        private Vector2 lastOffset;
        private double sampleAt, backUntil;
        // A turned body can keep swimming into the same lip indefinitely. Back off on
        // the original side before re-aiming. Use gap-relative displacement on a moving boat.
        internal bool BackOff(Vector2 offset)
        {
            double now=Timing.TotalTimeUnpaused;
            if(now<backUntil)return true;
            if(sampleAt<=0 || Vector2.DistanceSquared(lastOffset,offset)>12*12)
            {
                sampleAt=now;lastOffset=offset;
            }
            if(now-sampleAt<.55)return false;
            sampleAt=0;backUntil=now+.45;
            return true;
        }
        // A missed animal update (for instance while stunned) cannot extend a crossing.
        // The engine's unpaused clock also excludes time spent in the pause menu.
        internal Gap Via => Timing.TotalTimeUnpaused < expiresAt ? via : null;
        internal void Reset(){leader=null;before=null;observed=false;via=null;expiresAt=0;from=to=null;}
        internal void Observe(Character c,Character human)
        {
            if(!human.IsHuman || human.IsIncapacitated || !human.Enabled || !ValidLeader(c,human)) {Reset();return;}
            if(human!=leader){Reset();leader=human;}
            var now=Room(human);var side=Room(c)?.Submarine;
            var fromSub=before?.Submarine;var toSub=now?.Submarine;
            if(via!=null && (Via==null || !Exterior(via) || via.Open<.8f ||
                !Connected(side,from) || !Connected(toSub,to) || Vector2.DistanceSquared(human.WorldPosition,via.WorldPosition)>950*950))via=null;
            if(observed && (fromSub==null)!=(toSub==null) && Connected(side,fromSub))
            {
                var sub=fromSub??toSub;
                Vector2 pos=human.WorldPosition;
                var prior=previous+(fromSub?.Position??Vector2.Zero);
                if(Vector2.DistanceSquared(prior,pos)<130*130 && Vector2.DistanceSquared(c.WorldPosition,pos)<600*600)
                foreach(var gap in (before??now).ConnectedGaps)
                {
                    if(!Exterior(gap)||gap.Submarine!=sub || gap.Open<.8f || Vector2.DistanceSquared(pos,gap.WorldPosition)>180*180)continue;
                    var change=pos-prior;
                    if(change.LengthSquared()<.001f)continue;
                    var dir=Vector2.Normalize(change)*36;
                    if(!Crosses(gap,prior-dir,pos+dir,20))continue;
                    via=gap;from=fromSub;to=toSub;expiresAt=Timing.TotalTimeUnpaused+8;
                    sampleAt=backUntil=0;break;
                }
            }
            previous=human.WorldPosition-(toSub?.Position??Vector2.Zero);before=now;observed=true;
        }
        internal bool Allows(Character c,Actor a,Gap g) => g!=null && g==Via && Exterior(g) && g.Open>=.8f &&
            leader!=null && leader==a.Leader && leader.IsHuman && !leader.IsIncapacitated && leader.Enabled && ValidLeader(c,leader) &&
            Vector2.DistanceSquared(leader.WorldPosition,g.WorldPosition)<=950*950 &&
            (Get(c).Order is "follow" or "guard") && Connected(Room(c)?.Submarine,from) && Connected(Room(leader)?.Submarine,to) &&
            c.AIController is EnemyAIController {State:AIState.Follow or AIState.Idle or AIState.Patrol};
    }
    private static bool NeedsEscort(Character c,Partner p,Actor a)
    {
        var side=Room(c)?.Submarine;
        if(p.Order is "follow" or "guard")return a.Leader==null || !SameArea(c,a.Leader) && !a.Transit.Allows(c,a,a.Transit.Via);
        if(p.Order=="return")return !Connected(side,Submarine.MainSub);
        if(p.Order is "goto" or "patrol" or "stay")return !Connected(side,a.AnchorSub);
        return false;
    }
    private static bool GapSteering(EnemyAIController __instance)=>!Managed(__instance.Character);
    private static bool AllowOpening(EnemyAIController __instance,Gap gap)
    {
        var c=__instance.Character;
        return !Managed(c) || gap?.IsRoomToRoom==true || (actors.TryGetValue(c,out var a) && a.Transit.Allows(c,a,gap));
    }
    // Use the engine's own local flee fallback instead of choosing an exterior gap.
    private static bool LocalEscape(AIController __instance)=>!Managed(__instance.Character) || Room(__instance.Character)==null;
    private static void RestrictPath(IndoorsSteeringManager __instance,Character ___character,
        ref Func<PathNode,bool> startNodeFilter,ref Func<PathNode,bool> endNodeFilter,ref Func<PathNode,bool> nodeFilter)
    {
        var c=___character;if(c==null || !Managed(c) || c==Character.Controlled)return;
        var a=State(c);var side=Room(c)?.Submarine;var gap=a.Transit.Via;
        bool crossing=a.Transit.Allows(c,a,gap);
        bool Legal(WayPoint w)
        {
            if(w==null || w.Removed)return false;
            if(Exterior(w.ConnectedGap))return crossing && gap==w.ConnectedGap;
            if(Connected(side,w.CurrentHull?.Submarine))return true;
            return crossing && Vector2.DistanceSquared(w.WorldPosition,gap.WorldPosition)<185*185;
        }
        Func<PathNode,bool> Filter(Func<PathNode,bool> old)=>n=>Legal(n.Waypoint) && (old==null || old(n));
        startNodeFilter=Filter(startNodeFilter);endNodeFilter=Filter(endNodeFilter);nodeFilter=Filter(nodeFilter);
        __instance.CanBreakDoors=false;
        if(__instance.CurrentPath?.CurrentNode is {} current && !Legal(current))__instance.ResetPath();
    }
    private static void LimitMovement(Character c,Partner p,Actor a,EnemyAIController ai,float dt)
    {
        var movement=c.AnimController.TargetMovement;
        if(movement.LengthSquared()<.001f){p.BoostWanted=false;return;}
        var pos=c.WorldPosition;var hull=Room(c);
        var end=pos+Vector2.Normalize(movement)*Math.Max(32,Math.Min(85,movement.Length()*12));
        bool blocked=a.Holding && !Survival(ai.State);
        if(!blocked && (p.Order is "stay" or "patrol") && a.HasAnchor && !Survival(ai.State))
        {
            float radius=p.Order=="stay"?250:650;
            var dist=Vector2.DistanceSquared(pos,AnchorWorld(a));
            blocked=dist>radius*radius && Vector2.DistanceSquared(end,AnchorWorld(a))>dist;
        }
        foreach(var g in hull?.ConnectedGaps??Openings())
        {
            if(!Exterior(g) || g.Open<=0 || !Crosses(g,pos,end,30) || a.Transit.Allows(c,a,g))continue;
            blocked=true;break;
        }
        if(!blocked && !Connected(hull?.Submarine,Hull.FindHull(end,hull)?.Submarine))
        {
            // Small interior seams and dock links may have no hull at the sampled point.
            var farther=Hull.FindHull(end+(end-pos));
            if(!Connected(hull?.Submarine,farther?.Submarine))
            {
                var g=a.Transit.Via;
                blocked=!a.Transit.Allows(c,a,g) || Vector2.DistanceSquared(pos,g.WorldPosition)>175*175;
            }
        }
        if(blocked){ai.SteeringManager.Reset();Halt(c);p.BoostWanted=false;}
    }
}
