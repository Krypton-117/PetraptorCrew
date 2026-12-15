using System;
using System.Linq;
using System.Collections.Generic;
using Barotrauma;
using HarmonyLib;
using Microsoft.Xna.Framework;
using static PetraptorCrew.Ptc;
using Target = Barotrauma.CharacterParams.TargetParams;
namespace PetraptorCrew;

// All autonomous decisions still run inside AICharacter -> EnemyAIController.
// Only the candidate returned to this one animal changes; no edit to a prefab,
// global target list or species-wide reputation, and no second controller tick.
internal static partial class Actions
{
    private static readonly AccessTools.FieldRef<EnemyAIController,float> RefreshTarget =
        AccessTools.FieldRefAccess<EnemyAIController,float>("updateTargetsTimer");
    private static readonly AccessTools.FieldRef<EnemyAIController,float> AvoidDelay =
        AccessTools.FieldRefAccess<EnemyAIController,float>("avoidTimer");
    private static readonly AccessTools.FieldRef<EnemyAIController,Dictionary<AITarget,AITargetMemory>> MemoriesOf =
        AccessTools.FieldRefAccess<EnemyAIController,Dictionary<AITarget,AITargetMemory>>("targetMemories");
    private static void InstallAnimal(Harmony h)
    {
        void Hook(string name,string before=null,string after=null,Type[] args=null, Type type=null)
        {
            var entry=AccessTools.DeclaredMethod(type??typeof(EnemyAIController),name,args) ?? throw new MissingMethodException(name);
            HarmonyMethod Patch(string m)=>m==null?null:new HarmonyMethod(typeof(Actions),m);
            h.Patch(entry,prefix:Patch(before),postfix:Patch(after));
        }
        Hook("Update",nameof(AnimalStep),nameof(AfterAnimal));
        Hook("GetTargetingTags",after:nameof(AnimalTags));
        Hook("GetTargetParams",nameof(CandidateParameters),args:new[]{typeof(IEnumerable<Identifier>)});
        Hook("UpdateIdle",nameof(OrderSteering));
        Hook("UpdatePatrol",nameof(OrderSteering));
        Hook("UpdateFollow",nameof(OrderSteering));
        Hook("SelectTarget",nameof(ValidateShared),args:new[]{typeof(AITarget),typeof(float)});
        Hook("UpdateEating",nameof(BeforeMeal),nameof(AfterMeal));
        Hook("UpdateAttack",nameof(AttackAllowed));
        Hook("UpdateLimbAttack",nameof(StrikeAllowed));
        Hook("TryBreakDoorsInPath",nameof(NoAutomaticBreach));
        Hook("UpdateWallTarget",nameof(NoAutomaticBreach));
        Hook("TrySteerThroughGaps",nameof(GapSteering));
        Hook("SteerThroughGap",nameof(AllowOpening),args:new[]{typeof(Gap),typeof(Vector2),typeof(float),typeof(float),typeof(bool)});
        Hook("UpdateEscape",nameof(LocalEscape),type:typeof(AIController));
        Hook("CalculateSteeringSeek",nameof(RestrictPath),type:typeof(IndoorsSteeringManager));
    }
    private static bool Temporary(string order)=>order is "attack" or "breach" or "avoid" or "eat";
    private static bool Survival(AIState state)=>state is AIState.Flee or AIState.Escape or AIState.Avoid or AIState.Freeze or AIState.PlayDead or AIState.FleeTo or AIState.HideTo or AIState.Hiding;
    private static bool Specific(Character c,string order,Character target) => target!=null && target!=c && !target.Removed && target.Enabled && order switch
    {
        "eat"=>!target.IsMachine && (target.IsDead?CanFeed(c,target):Hostile(c,target)),
        "avoid"=>!target.IsDead,
        "attack"=>Hostile(c,target),
        _=>false
    };
    private static bool CanFeed(Character c,Character target)
    {
#if MODULE_TEST
        return false;
#else
        return Combat.HostileCorpse(c,target);
#endif
    }
    // A temporary request never overrides danger, crew protection or the permitted region.
    internal static bool MayPursue(string order,string stance,bool specific,bool threatened,bool hostile,bool feeding,bool inArea)
    {
        if(!inArea || !hostile)return false;
        if(Temporary(order))return specific && order==(feeding?"eat":"attack");
        if(stance=="passive" || order=="return" || (feeding && order=="goto"))return false;
        return stance=="aggressive" || (threatened && !feeding);
    }
    private static bool LegalPrey(Character c, Character other, bool eating)
    {
        if(!Able(c) || c==Character.Controlled || other==null || other.Removed || !other.Enabled || c==other ||
           Ptc.Mouth(c)!=null || c.SelectedCharacter!=null && (!eating || c.SelectedCharacter!=other) || !SameArea(c,other))return false;
        var a=State(c);var p=Get(c);
        if(other==a.Ignore || a.Withdrawing || a.Holding)return false;
        if(a.Leader!=null && Vector2.DistanceSquared(a.Leader.WorldPosition,other.WorldPosition)>650*650)return false;
        if(a.HasAnchor && (p.Order is "stay" or "patrol") && Vector2.DistanceSquared(AnchorWorld(a),other.WorldPosition)>
           (p.Order=="stay"?250*250:650*650))return false;
        bool enemy=other.IsDead?eating && CanFeed(c,other):Hostile(c,other,a.Leader);
        if(!eating && other.IsDead || eating && !other.IsDead && p.Order!="eat")return false;
        return MayPursue(p.Order,p.Stance,p.Target==other,Threatens(other,c)||Threatens(other,a.Leader),enemy,eating,true);
    }
    // The controller scores priority * memory / sqrt(distance) and boosts its
    // existing selection. Leave room for a perceived, eligible local threat to
    // beat the leader. Steering still follows the leader when no prey is legal.
    internal static float LeaderPriority(string stance)=>stance=="passive"?65f:22f;
    internal static bool ExplicitRetreat(AIState state,bool tagged,bool same,bool hurt)=>
        tagged && same && !hurt && state is AIState.Avoid or AIState.Escape;
    private static void ResetAnimal(Character c,Actor a)
    {
        a.Holding=false;a.Transit.Reset();a.LostTarget=0;
        var p=Get(c);if(p!=null){ClearIntent(p);p.Feeding=false;}
        if(c.AIController is not EnemyAIController ai)return;
        // Native Avoid can become Escape in the very same Update. Cancel only
        // that exact command's delay. Preserve spontaneous or damage-driven flight.
        bool commandedAvoid=ExplicitRetreat(ai.State,ai.CurrentTargetingParams?.Tag=="ptc_avoid",
            a.Avoiding!=null && (ai.SelectedAiTarget?.Entity==a.Avoiding || a.Avoiding.Removed && ai.SelectedAiTarget?.Entity==null),
            c.LastDamageTime>a.AvoidStartDamage);
        if(commandedAvoid)AvoidDelay(ai)=0;
        a.Avoiding=null;
        // Genuine fear and flight outrank new orders. Only an expired explicit
        // avoid request loses its artificial bias when the order changes.
        if(Survival(ai.State) && !commandedAvoid && ai.SelectedAiTarget?.Entity?.Removed!=true)return;
        ForgetSelection(ai);
        ai.SteeringManager?.Reset();
        if(ai.SteeringManager is IndoorsSteeringManager nav)nav.ResetPath();
    }
    private static void ForgetSelection(EnemyAIController ai)
    {
        if(ai.SelectedAiTarget is {} old)MemoriesOf(ai).Remove(old);
        if(ai.AttackLimb?.attack is {IsRunning:true} running)running.ResetAttackTimer();
        if(ai.State==AIState.Eat && ai.Character.SelectedCharacter!=null && ai.Character!=Character.Controlled)
            ai.Character.DeselectCharacter();
        ai.State=AIState.Idle;ai.Reset();RefreshTarget(ai)=0;
    }
    // Shared target notifications bypass UpdateTargets. Do not give an invalid
    // attack a high-priority memory, even if it arrived mid-tick from a swarm.
    private static bool ValidateShared(EnemyAIController __instance,AITarget target)
    {
        var c=__instance.Character;
        if(!Managed(c) || target==null)return true;
        if(!Able(c) || c==Character.Controlled || target.Entity is not Character other || !SameArea(c,other))return false;
        if(Survival(__instance.State))return Alive(other);
        if(__instance.State==AIState.Follow && State(c).Leader==other)return ValidLeader(c,other);
        return LegalPrey(c,other,__instance.State==AIState.Eat);
    }
    private static void TakeControl(Character c,Actor a)
    {
        var p=Get(c);
        if(Temporary(p.Order))Resume(c,p,a);
        if(c.SelectedCharacter!=null)c.DeselectCharacter();
        CancelStrike(a);ResetAnimal(c,a);ResetRoute(a);a.Manual=true;a.Enemy=null;
        a.HeldAttack=a.HeldRam=false;
    }
    private static bool AnimalStep(EnemyAIController __instance,float deltaTime)
    {
        var ai=__instance;var c=ai.Character;
        if(!Managed(c))return true;
        var p=Get(c);var a=State(c);a.NativeStep=false;ClearIntent(p);
        if(!Able(c)||c==Character.Controlled||p.Feigning||deltaTime<=0)return false;
        if(a.Manual)
        {
            CancelStrike(a);ResetAnimal(c,a);ResetRoute(a);a.Manual=false;
            if(c.SelectedCharacter!=null)c.DeselectCharacter();
            c.ClearInputs();
        }
        if(a.Command!=p.Order)BeginCommand(c,p,a);
        if(a.Ignore!=null && (a.IgnoreFor-=deltaTime)<=0)a.Ignore=null;
        if(a.HasAnchor)p.Destination=AnchorWorld(a);
        if(a.AnchorSub?.Removed==true)Issue(c,"stay");
        if(p.Order is "guard" or "follow")
        {
            if(a.Leader==null || (a.Scan-=deltaTime)<=0){a.Leader=Ptc.Find(p.FollowId);a.Scan=.3f;}
            if(!ValidLeader(c,a.Leader))Issue(c,"stay");
            else a.Transit.Observe(c,a.Leader);
        }
        if(p.Order is "attack" or "eat" or "avoid")
        {
            if(!Specific(c,p.Order,p.Target)||!SameArea(c,p.Target)||p.Target==a.Ignore)Resume(c,p,a);
            else if(ai.SelectedAiTarget?.Entity==p.Target && ai.SteeringManager is not IndoorsSteeringManager {CurrentPath.Unreachable:true})a.LostTarget=0;
            else if((a.LostTarget+=deltaTime)>6f)Blocked(c,p,a);
        }
        a.Backoff=Math.Max(0,a.Backoff-deltaTime);
        a.Holding=NeedsEscort(c,p,a);
        if(ai.SelectedAiTarget is {} current && !Survival(ai.State))
        {
            var other=current.Entity as Character;
            bool allowed=ai.State==AIState.Follow?other!=null && (other==a.Leader || p.Order=="roam" && Alive(other) && !Hostile(c,other)) && SameArea(c,other):
                ai.State==AIState.Observe?current.Entity!=null && !current.Entity.Removed && (other==null || SameArea(c,other)):LegalPrey(c,other,ai.State==AIState.Eat);
            if(!allowed)ForgetSelection(ai);
        }
        a.NativeStep=true;a.NativeUpdates++;
        return true;
    }
    private static void AfterAnimal(EnemyAIController __instance,float deltaTime)
    {
        var ai=__instance;var c=ai.Character;
        if(!Managed(c) || !actors.TryGetValue(c,out var a) || !a.NativeStep)return;
        a.NativeStep=false;var p=Get(c);
        var victim=ai.SelectedAiTarget?.Entity as Character;
        a.Enemy=ai.IsInAggressiveState?victim:null;
        if(!Temporary(p.Order))p.Target=a.Enemy;
        p.Guarding=a.Enemy!=null && a.Leader!=null && Threatens(a.Enemy,a.Leader);
        p.ActiveFollow=a.Leader!=null && !a.Holding && ai.State is AIState.Idle or AIState.Follow or AIState.Patrol;
        a.Avoiding=p.Order=="avoid" && victim==p.Target && (ai.State is AIState.Avoid or AIState.Escape) &&
            ai.CurrentTargetingParams?.Tag=="ptc_avoid" ? victim:null;
        if(ai.State!=AIState.Eat)p.Feeding=false;
        SquadSpacing(c,p,a);
        LimitMovement(c,p,a,ai,deltaTime);
    }
    // Native GetTargetingTags maps any non-friendly animal to "hostile" when
    // PetBehavior exists. Supply per-candidate parameters without registering a
    // shared species tag. UpdateTargets still applies perception, memory and range.
    private sealed class Choice : List<Identifier>
    {
        internal readonly Target[] Options;
        internal Choice(Target option):base(1){Add(option.Tag);Options=new[]{option};}
    }
    private static bool CandidateParameters(IEnumerable<Identifier> targetingTags, ref IEnumerable<Target> __result)
    {
        if(targetingTags is not Choice choice)return true;
        __result=choice.Options;return false;
    }
    private static Choice Bias(Character c,AIState state,float weight,float range=0)
    {
        var map=State(c).Priorities;
        var key=(state,weight,range);
        if(!map.TryGetValue(key,out var value))
            map[key]=value=new Choice(new Target("ptc_"+state.ToString().ToLowerInvariant(),state,weight,c.Params){ReactDistance=range});
        return value;
    }
    private static void AnimalTags(EnemyAIController __instance,AITarget aiTarget,ref IEnumerable<Identifier> __result)
    {
        var ai=__instance;var c=ai.Character;
        if(!Managed(c))return;
        if(aiTarget?.Entity is not Character other)
        {
            // Keep peaceful native observations and refuges. Objects must never
            // substitute for a living enemy or a known hostile corpse.
            if(__result!=null && __result.Any())__result=__result.Where(tag=>ai.AIParams.GetHighestPriorityTarget(tag) is {} t &&
                (Survival(t.State) || t.State==AIState.Observe)).ToArray();
            return;
        }
        __result=Array.Empty<Identifier>();
        if(!Able(c)||c==Character.Controlled || other==c || other.Removed || !other.Enabled)return;
        var p=Get(c);var a=State(c);
        if(!SameArea(c,other))return;
        if(other==a.Leader && ValidLeader(c,other))
        {
            __result=Bias(c,AIState.Follow,LeaderPriority(p.Stance),120);return;
        }
        if(p.Order=="avoid" && p.Target==other && Alive(other))
        {
            __result=Bias(c,AIState.Avoid,100,1000);return;
        }
        if(other.IsDead)
        {
            if(LegalPrey(c,other,true))__result=Bias(c,AIState.Eat,p.Order=="eat"?90:10);
            return;
        }
        Target natural=ai.AIParams.GetHighestPriorityTarget(other);
        if(natural!=null && (Survival(natural.State) || natural.State==AIState.Observe))
        {__result=new Choice(natural);return;}
        if(p.Order=="roam" && natural?.State==AIState.Follow && !Hostile(c,other))
        {__result=new Choice(natural);return;}
        if(!Hostile(c,other,a.Leader))return;
        string tag=other.IsHuman?"human":other.AIController is EnemyAIController animal?
            animal.CombatStrength>ai.CombatStrength?"stronger":animal.CombatStrength<ai.CombatStrength?"weaker":"equal":"weaker";
        natural??=ai.AIParams.GetHighestPriorityTarget(tag.ToIdentifier());
        if(natural!=null && (Survival(natural.State)||natural.State==AIState.Observe))
        {__result=new Choice(natural);return;}
        if(natural==null && tag=="stronger")
        {__result=Bias(c,AIState.Avoid,100,2000);return;}
        if(p.Order=="eat" && LegalPrey(c,other,true))
        {__result=Bias(c,AIState.Eat,90);return;}
        if(!LegalPrey(c,other,false))return;
        if(p.Order=="attack" || (p.Order is "guard" or "follow") && (Threatens(other,a.Leader) || Threatens(other,c)))
            __result=Bias(c,AIState.Attack,100);
        else if(natural?.State is AIState.Attack or AIState.Aggressive or AIState.PassiveAggressive)
            __result=new Choice(natural);
        else __result=Bias(c,AIState.Aggressive,60);
    }
    private static bool NoAutomaticBreach(EnemyAIController __instance)=>!Managed(__instance.Character);
    private static bool AttackAllowed(EnemyAIController __instance)=>!Managed(__instance.Character) ||
        LegalPrey(__instance.Character,__instance.SelectedAiTarget?.Entity as Character,false);
    private static bool StrikeAllowed(EnemyAIController __instance,IDamageable damageTarget)=> !Managed(__instance.Character) ||
        damageTarget is Character target && target==__instance.SelectedAiTarget?.Entity && LegalPrey(__instance.Character,target,false);
    private static bool BeforeMeal(EnemyAIController __instance)=>!Managed(__instance.Character) ||
        LegalPrey(__instance.Character,__instance.SelectedAiTarget?.Entity as Character,true);
    private static void AfterMeal(EnemyAIController __instance,float deltaTime)
    {
        var c=__instance.Character;
        if(Managed(c) && c.SelectedCharacter is {} other && other==__instance.SelectedAiTarget?.Entity && LegalPrey(c,other,true))
            FeedSelected(c,other,deltaTime);
    }
}
