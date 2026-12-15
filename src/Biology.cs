using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;
using Barotrauma;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Transition=Barotrauma.CampaignMode.TransitionType;
namespace PetraptorCrew;

internal static partial class Ptc
{
    private static Character giftPet;
    private static readonly HashSet<Character> countedKills=new();
    private static readonly Dictionary<Character,Character> evac=new();
    private static readonly HashSet<Character> rescued=new();
    private static bool settled, sea;
    private static float careerTimer;
    private static void InstallBiology(Harmony h)
    {
        HarmonyMethod Hook(string name)=>new(typeof(Ptc),name);
        h.Patch(AccessTools.DeclaredMethod(typeof(GameSession),nameof(GameSession.EndRound)),postfix:Hook(nameof(Settle)));
        h.Patch(AccessTools.DeclaredMethod(typeof(Character),nameof(Character.Kill)),postfix:Hook(nameof(Lost)));
        h.Patch(AccessTools.DeclaredMethod(typeof(Ragdoll),nameof(Ragdoll.SeverLimbJoint)),postfix:Hook(nameof(ShellLost)));
        h.Patch(AccessTools.DeclaredMethod(typeof(Character),nameof(Character.RecordKill)),postfix:Hook(nameof(RecordedKill)));
        h.Patch(AccessTools.DeclaredMethod(typeof(ScriptedEvent),nameof(ScriptedEvent.AddTarget)),postfix:Hook(nameof(Reward)));
        h.Patch(AccessTools.DeclaredMethod(typeof(SpawnAction),nameof(SpawnAction.IsFinished)),prefix:Hook(nameof(RewardAlreadyGiven)));
        h.Patch(AccessTools.DeclaredMethod(typeof(SpawnAction),nameof(SpawnAction.Update)),prefix:Hook(nameof(SpawnReward)));
        h.Patch(AccessTools.DeclaredMethod(typeof(CharacterHealth),nameof(CharacterHealth.Save)),postfix:Hook(nameof(SaveInjuries)));
        h.Patch(AccessTools.DeclaredMethod(typeof(CharacterHealth),nameof(CharacterHealth.Load)),prefix:Hook(nameof(LoadInjuries)));
    }
    private static bool RewardSpawn(SpawnAction a)=>Active && a.ParentEvent?.Prefab?.Identifier=="UFO_GALLIMUX_spawn" &&
        a.SpeciesName==Species && a.TargetTag=="Muddy" && Store.Attribute("muddy")!=null;
    private static bool RewardAlreadyGiven(SpawnAction __instance,ref bool __result,Entity ___spawnedEntity)
    {
        if(___spawnedEntity!=null || !RewardSpawn(__instance))return true;
        __result=true;return false;
    }
    private static bool SpawnReward(SpawnAction __instance)=>!RewardSpawn(__instance);
    private static void Reward(ScriptedEvent __instance,Identifier tag,Entity target)
    {
        // The actual campaign's event uses a species spawn (not the human NPC branch).
        if(!Active || tag!="Muddy" || __instance.Prefab?.Identifier!="UFO_GALLIMUX_spawn" ||
           target is not Character c || c.SpeciesName!=Species || c.Removed || c.IsDead || Is(c))return;
        if(giftPet==c)return;
        if(Store.Attribute("muddy")!=null || giftPet!=null){dismissed.Add(c);Entity.Spawner?.AddEntityToRemoveQueue(c);return;}
        giftPet=c;c.SetOriginalTeamAndChangeTeam(CharacterTeamType.Team1,processImmediately:true);pending.Add(c);
    }
    private static void UpdateLevel(Partner p,CharacterInfo info)
    {
        p.Level=info.GetCurrentLevel();p.TargetStage=Math.Max(p.Stage,StageFor(p.Level));
        if(p.Gene==0)p.Gene=1+(int)(BitConverter.ToUInt32(Guid.Parse(p.Id).ToByteArray(),0)%0xffffff);
        if(p.Joined.Length==0)p.Joined=DateTime.UtcNow.ToString("yyyy-MM-dd");
        if(p.History.Length==0)p.History=$"0:{p.Stage}";
    }
    private static void PrepareBody(Character c,Partner data)
    {
        // Subadults retain the two original anterior plates. Keep the original skeleton
        // and joint indexing. These three undeveloped plates never provide collision or loot.
        if(data.Stage==1)foreach(var j in c.AnimController.LimbJoints)
            if(j.LimbB.Name is "TailArmor" or "RightLegArmor" or "LeftLegArmor")
            {
                j.IsSevered=true;j.LimbB.IsSevered=true;j.LimbB.SkipSeveredFadeOutTimer();j.LimbB.body.Enabled=false;
            }
    }
    private static void BeginVoyage()
    {
        settled=false;sea=Level.Loaded?.Type==LevelData.LevelType.LocationConnection;
        foreach(var c in All.Where(c=>!c.IsDead && !c.Removed))
        {
            var p=Get(c);UpdateLevel(p,c.Info);
            if(p.Molt>0)
            {
                // Pay at most one mineral for crossing any number of thresholds in a settlement.
                if(ItemPrefab.Prefabs.TryGet("hydroxyapatite".ToIdentifier(),out var mineral))
                {
                    var product=new Item(mineral,c.Position,c.Submarine);
                    for(int slot=0;slot<4;slot++)if(c.Inventory.TryPutItem(product,slot,false,false,null,false))break;
                    p.Molt=0;
                }
            }
        }
    }
    private static void Settle(GameSession __instance,Transition transitionType)
    {
        if(!Active || __instance!=GameMain.GameSession || __instance.IsRunning || settled || !sea ||
            transitionType is not (Transition.ProgressToNextLocation or Transition.ReturnToPreviousLocation or
                Transition.ReturnToPreviousEmptyLocation or Transition.ProgressToNextEmptyLocation or Transition.End))return;
        settled=true;
        int id=checked(((int?)Store.Attribute("settlements")??0)+1);
        Store.SetAttributeValue("settlements",id);
        foreach(var c in All)
        {
            if(c.IsDead || c.Removed || c.Info==null || c.Info.PermanentlyDead || !Crew(c))continue;
            var p=Get(c);if(p.LastSettlement>=id)continue;
            UpdateLevel(p,c.Info);p.LastSettlement=id;p.Voyages++;
            if(p.TargetStage<=p.Stage)continue;
            if(p.Stage>0)p.Molt=p.TargetStage;
            p.Stage=p.TargetStage;p.History+=$",{id}:{p.Stage}";
        }
    }
    // CharacterHealth already persists native joint indices. Never store a second plate mask.
    // Raptor and unarmored layouts share indices 0..13. The mature rig adds two appendages
    // ahead of the tail, and five leaf armor joints before its water attack proxy.
    private static void SaveInjuries(CharacterHealth __instance,XElement healthElement)
    {
        var c=__instance.Character;if(!Active || !Is(c) || c.IsDead)return;
        var joints=c.AnimController.LimbJoints;
        bool mature=c.SpeciesName!=Species;
        bool cleared=settled && Get(c).LastSettlement==(int?)Store.Attribute("settlements");
        var indices=new List<int>();
        foreach(string s in ((string)healthElement.Attribute("severedjoints")??"").Split(',',StringSplitOptions.RemoveEmptyEntries))
        {
            if(!int.TryParse(s,out int n) || (uint)n>=joints.Length)throw new FormatException("Unknown joint");
            if(!cleared || !Shell(joints[n].LimbB))indices.Add(n);
        }
        healthElement.SetAttributeValue("severedjoints",string.Join(',',indices));
        healthElement.SetAttributeValue("ptc_rig",mature?1:0);
    }
    private static void LoadInjuries(CharacterHealth __instance,ref XElement element)
    {
        var c=__instance.Character;if(!Active || !Is(c) || element==null)return;
        bool crossing=(int?)element.Attribute("ptc_rig")!=1 && c.SpeciesName!=Species;
        var missing=new HashSet<int>();
        foreach(string s in ((string)element.Attribute("severedjoints")??"").Split(',',StringSplitOptions.RemoveEmptyEntries))
        {
            if(!int.TryParse(s,out int n))throw new FormatException("Invalid joint");
            if(crossing && n>=14)n+=n>=22?7:2;
            if((uint)n>=c.AnimController.LimbJoints.Length)throw new FormatException("Rig mismatch");
            if(!c.AnimController.LimbJoints[n].IsSevered)missing.Add(n);
        }
        element=new XElement(element);element.SetAttributeValue("severedjoints",string.Join(',',missing));
        if(crossing)foreach(string key in new[]{"ptc_cd_","ptc_alt_"})foreach(var pair in new[]{(23,30),(8,9)})
            if(element.Attribute(key+pair.Item1) is XAttribute source){element.SetAttributeValue(key+pair.Item2,source.Value);source.Remove();}
    }
    private static void ShellLost(LimbJoint limbJoint,bool disableSeverEffects,bool __result)
    {
        if(__result && inRound && !disableSeverEffects && Shell(limbJoint.LimbB))Calls.Emit(limbJoint.LimbB.character,"crack");
    }
    private static void Lost(Character __instance)
    {
        if(Active && inRound && Is(__instance) && __instance.IsDead)SnapshotBiology();
    }
    private static void RecordedKill(Character __instance,Character target)
    {
        if(!Active || !Is(__instance) || target==null || Is(target) || Crew(target) || target.IsPet ||
            target.IsOnFriendlyTeam(__instance) || target.Params.IsMachine || !countedKills.Add(target))return;
        Get(__instance).Kills++;
    }
    private static void BiologyTick(float dt)
    {
        if(Partners.Count!=0)Calls.Prepare();
        bool sample=(careerTimer-=dt)<=0;if(sample)careerTimer=.4f;
        foreach(var c in All)
        {
            if(c.Removed || c.IsDead)continue;
            var p=Get(c);p.Service+=dt;p.Recovery=Math.Max(0,p.Recovery-dt);
            p.RamRecovery=Math.Max(0,p.RamRecovery-dt);
            if(!sample)continue;
            UpdateLevel(p,c.Info);
            bool needsHelp = c.IsUnconscious || c.Vitality <= 0;
            if (needsHelp && !p.NeedsHelp) Calls.Emit(c,"help");
            p.NeedsHelp = needsHelp;
            if(c.IsIncapacitated || c.IsUnconscious || c.Stun>0)continue;
            if(c.SelectedCharacter is { IsDead:false, IsUnconscious:true } patient && Crew(patient) &&
                patient.CurrentHull==null && patient.SelectedBy==c && !rescued.Contains(patient))
                evac.TryAdd(patient,c);
            if(!sea || c.CurrentHull==null || c.Submarine?.Info==null)continue;
            var sub=c.Submarine;
            if(!sub.Info.IsWreck && !sub.Info.IsRuin && !sub.Info.IsBeacon)continue;
            string place=$"{Level.Loaded.LevelData.Seed}:{sub.Info.Type}:{sub.Info.Name}";
            string id=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(place)))[..16];
            if(p.Locations.Split(',').Contains(id))continue;
            p.Locations=(p.Locations+","+id).TrimStart(',');p.Discoveries++;
        }
        if(!sample)return;
        rescued.RemoveWhere(c=>c.Removed || c.IsDead || !c.IsUnconscious);
        foreach(var (patient,carrier) in evac.ToArray())
        {
            bool attached=Is(carrier) && !carrier.Removed && !carrier.IsIncapacitated && !patient.Removed &&
                !patient.IsDead && patient.IsUnconscious && carrier.SelectedCharacter==patient && patient.SelectedBy==carrier;
            if(attached && patient.Submarine==Submarine.MainSub && patient.CurrentHull!=null && rescued.Add(patient))Get(carrier).Rescues++;
            else if(attached)continue;
            evac.Remove(patient);
        }
    }
    private static void SnapshotBiology()
    {
        foreach(var c in All)
        {
            var p=Get(c);if(c.Info!=null)UpdateLevel(p,c.Info);
            if(!c.IsDead)continue;
            var ledger=Section("memorial");if(ledger.Elements().Any(x=>(string)x.Attribute("id")==p.Id))continue;
            var entry=MemberSchema.Write(p,true);entry.Name="lost";entry.SetAttributeValue("name",c.Name);
            ledger.Add(entry);
        }
    }
    private static void ResetBiology(){countedKills.Clear();evac.Clear();rescued.Clear();giftPet=null;settled=sea=false;careerTimer=0;}
}
