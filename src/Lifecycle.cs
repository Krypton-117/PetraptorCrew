using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Reflection;
using System.Xml.Linq;
using Barotrauma;
using Barotrauma.Plugins;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
namespace PetraptorCrew;

public sealed class CrewPlugin : IBarotraumaPlugin
{
    private Harmony harmony;

    internal static bool SupportsGameVersion(Version version) => version != null &&
        version.Major == 1 && version.Minor == 15 && version >= new Version(1, 15, 38, 1);

    public void Init()
    {
        var version = typeof(Character).Assembly.GetName().Version;
        if (!SupportsGameVersion(version)) throw new NotSupportedException("Petraptor Crew requires Barotrauma 1.15.38.1 or a later 1.15 hotfix.");
        harmony=PluginServiceProvider.GetService<IHarmonyProvider>().GetHarmony();
        var hooks=PluginServiceProvider.GetService<ISimpleHookService>();
        try
        {
            Ptc.Install(harmony);
            hooks.RegisterHook<PluginCampaignLoadDelegate>(Ptc.Load);
            hooks.RegisterHook<PluginCampaignSaveDelegate>(Ptc.Saved);
            hooks.RegisterHook<PluginOnCharacterCreated>(Ptc.Created);
            hooks.RegisterHook<PluginRoundStartedDelegate>(Ptc.Start);
            hooks.RegisterHook<PluginRoundEndedDelegate>(Ptc.End);
            hooks.RegisterHook<PluginGameModeUpdateDelegate>(Ptc.Update);
            hooks.RegisterHook<PluginGameModeAddToGUIUpdateListDelegate>(Ptc.Gui);
            hooks.RegisterHook<PluginGameModeDrawDelegate>(Ptc.Draw);
        }
        catch {harmony.UnpatchSelf();throw;}
    }
    public void OnContentLoaded(){Acquisition.Apply(); Ptc.Notice(Ptc.L("ptc.ui.loaded", "Loaded · Single player campaign"));}
    public void Dispose(){harmony?.UnpatchSelf(); Acquisition.Restore(); Ptc.Reset(true); harmony=null;}
}

internal static partial class Ptc
{
    internal const string JobId="ptc_raptor";

    internal const string Slots="Any,Any,Any,Any,RightHand,LeftHand,OuterClothes,Bag,Headset,Card";
    private static readonly Dictionary<CharacterInfo,Partner> records=new();
    private static readonly HashSet<Character> pets=new(), pending=new(), dismissed=new(), oldPets=new();
    [ThreadStatic] private static int restoringPlayerCreatures;
    private static readonly HashSet<string> reported=new();
    private static bool inRound;
    private static float sweep;
    private static readonly Action<Character,CharacterInventory> SetInventory = (Action<Character,CharacterInventory>)AccessTools.PropertySetter(typeof(Character),nameof(Character.Inventory)).CreateDelegate(typeof(Action<Character,CharacterInventory>));
    internal static bool DragonJob(CharacterInfo info)=>info?.Job?.Prefab?.Identifier==JobId;
    internal static bool DragonSpecies(Character c)=>c!=null && Bodies.Contains(c.SpeciesName.Value,StringComparer.OrdinalIgnoreCase);
    internal static string Id(Character c)=>c?.Info==null?"":Identity(c.Info).Id;
    internal static Character Find(string id)=>string.IsNullOrWhiteSpace(id)?null:GameMain.GameSession?.CrewManager?.GetCharacters().FirstOrDefault(c=>!c.Removed&&Id(c)==id);
    internal static bool OwnedPet(Character c)=>Active && c!=null && !c.Removed && !c.IsDead && !dismissed.Contains(c) && (Is(c) || pets.Contains(c)) && (c.TeamID is CharacterTeamType.Team1 or CharacterTeamType.None or CharacterTeamType.FriendlyNPC);
    internal static void Roar(Character c)=>Combat.Roar(c);
    internal static bool OpenOrders(Character c)=>Actions.OpenOrders(c);
    internal static bool CanUseBar(Character c)=>Actions.CanUseBar(c);
    internal static bool CanBefriend(Character a, Character b)=>Combat.Friendly(a,b);
    private static Partner Identity(CharacterInfo info)
    {
        if(!records.TryGetValue(info,out var p)) records.Add(info,p=new Partner());
        return p;
    }
    private static void Report(string feature,Exception ex)
    {
        if(reported.Add(feature)) Notice(feature+" · "+ex.GetBaseException().Message);
    }
    internal static void Install(Harmony h)
    {
        HarmonyMethod Patch(string name)=>new HarmonyMethod(typeof(Ptc),name);
        var loadCtor=typeof(CharacterInfo).GetConstructors().Single(x=>x.GetParameters().FirstOrDefault()?.ParameterType==typeof(ContentXElement));
        h.Patch(loadCtor,postfix:Patch(nameof(ReadRecord)));
        h.Patch(AccessTools.Method(typeof(CharacterInfo),nameof(CharacterInfo.Save)),postfix:Patch(nameof(WriteRecord)));
        var factory=typeof(Character).GetMethods().Single(x=>x.Name==nameof(Character.Create)&&x.GetParameters()[0].ParameterType==typeof(CharacterPrefab));
        h.Patch(factory,prefix:Patch(nameof(ChooseBody)));
        h.Patch(AccessTools.DeclaredMethod(typeof(CrewManager),nameof(CrewManager.InitRound)),transpiler:Patch(nameof(SpawnTogether)));
        h.Patch(AccessTools.Method(typeof(Character),nameof(Character.LoadHeadAttachments)),prefix:Patch(nameof(SkipHumanAttachments)));
        // Each Draw asks CharacterInfo for a human face tile. Creature heads already have
        // a complete native frame, shared with the crew portrait. Keep that frame intact.
        h.Patch(AccessTools.DeclaredMethod(typeof(Limb),"CalculateHeadPosition",new[]{typeof(Sprite)}),prefix:Patch(nameof(UseHumanHeadTile)));
        h.Patch(AccessTools.Method(typeof(GameSession),nameof(GameSession.GetSessionCrewCharacters)),postfix:Patch(nameof(IncludeRaptors)));
        h.Patch(AccessTools.Method(typeof(CampaignMode),nameof(CampaignMode.LoadCreatures)),prefix:Patch(nameof(BeginCreatureLoad)),finalizer:Patch(nameof(EndCreatureLoad)));
        h.Patch(AccessTools.Method(typeof(Character),nameof(Character.LoadFromElement)),postfix:Patch(nameof(LoadedCreature)));
        h.Patch(AccessTools.Method(AccessTools.TypeByName("Barotrauma.SinglePlayerCampaign"),"Save"),prefix:Patch(nameof(BeforeSave)));
        h.Patch(AccessTools.Method(typeof(CrewManager),nameof(CrewManager.FireCharacter)),prefix:Patch(nameof(Fire)));
        InstallBiology(h);
        Roster.Install(h);
        Combat.Install(h);Actions.Install(h);Equip.Install(h);Tether.Install(h);Care.Install(h);
#if PTC_LAB
        Lab.Install(h);
#endif
    }
    internal static void Load(CampaignMode mode,Option<XElement> loadElement,CampaignSettings settings)
    {
        if(!GameMain.IsSingleplayer)return;
        Reset(false);
        Store=MemberSchema.ReadCampaign(loadElement.TryUnwrap(out XElement root)?root.Element("ptc"):null);
        var active=mode.CrewManager?.GetCharacterInfos(true).ToHashSet();
        if(active!=null)foreach(var stale in records.Keys.Where(k=>!active.Contains(k)).ToArray())records.Remove(stale);
        var seen=new HashSet<string>();
        if(active!=null)foreach(var info in active)if(!seen.Add(Identity(info).Id))throw new InvalidOperationException(L("ptc.ui.duplicate_load", "Duplicate crew identity. Load stopped."));
    }
    private static void ReadRecord(CharacterInfo __instance,ContentXElement infoElement)
    {
        if(!GameMain.IsSingleplayer)return;
        var x=infoElement.Element.Element("ptcMember"); if(x==null)return;
        if(x.Attribute("species") is XAttribute species && (!string.Equals(species.Value,Species,StringComparison.OrdinalIgnoreCase) || !DragonJob(__instance)))
            throw new FormatException(L("ptc.ui.mismatch", "Raptor species/job mismatch. Check the mod and backup."));
        var p=MemberSchema.Read(x);records[__instance]=p;
        if(DragonJob(__instance))
        {
            MemberSchema.MigrateNomad(x,__instance.UnlockedTalents,__instance.ResettableExtraTalents);
            SetCareer(__instance);
            UpdateLevel(p,__instance);
        }
    }
    private static void WriteRecord(CharacterInfo __instance,XElement __result)
    {
        if(!Active || __result==null || !records.TryGetValue(__instance,out var p))return;
        __result.Element("ptcMember")?.Remove();__result.Add(MemberSchema.Write(p,DragonJob(__instance)));
    }
    private static void BeforeSave()
    {
        if(!Active)return;
        // Saving can occur in the same frame as hatching, before the next AI sweep.
        foreach(var c in pending.Where(DragonSpecies).ToArray())
            if(!c.Removed && !c.IsDead && Entity.Spawner?.IsInRemoveQueue(c)!=true && !dismissed.Contains(c))Consider(c);
        var ids=new HashSet<string>();
        foreach(var info in GameMain.GameSession.CrewManager.GetCharacterInfos(true))
            if(!ids.Add(Identity(info).Id))throw new InvalidOperationException("重复船员标识，停止保存。 / Duplicate member ID. Save stopped.");
        if(!inRound && Partners.Count==0)return;
        SnapshotBiology();
        Actions.Save();Combat.Save();Equip.Save();Tether.Save();Care.Save();
    }
    internal static void Saved(CampaignMode mode,XElement save)
    {
        if(!GameMain.IsSingleplayer)return;
        save.Element("ptc")?.Remove();save.Add(new XElement(Store));
        if(!inRound && !GameMain.GameSession.IsRunning)Reset(false);
    }
    // The vanilla Bot predicate only recognizes HumanAIController. Do not change IsBot globally.
    private static void IncludeRaptors(CharacterType type,ref ImmutableHashSet<Character> __result)
    {
        if(!Active || !type.HasFlag(CharacterType.Bot))return;
        foreach(var c in All)if(!c.Removed && !c.IsDead && !c.IsPlayer && Crew(c))__result=__result.Add(c);
    }
    private static bool UseHumanHeadTile(Limb __instance)=>SkipHumanAttachments(__instance.character);
    private static bool SkipHumanAttachments(Character __instance)=>!(DragonSpecies(__instance)&&DragonJob(__instance.Info));
    private static void ChooseBody(ref CharacterPrefab prefab,CharacterInfo characterInfo,ref bool spawnInitialItems)
    {
        if(!Active || !DragonJob(characterInfo))return;
        var data=Identity(characterInfo);
        UpdateLevel(data,characterInfo);
        var body=Bodies[data.Stage];
        prefab=CharacterPrefab.FindBySpeciesName(body.ToIdentifier())??throw new InvalidOperationException("Missing body: "+body);
        spawnInitialItems=false;
    }
    private static void SetCareer(CharacterInfo info)
    {
        info.TeamID=CharacterTeamType.Team1;info.Salary=0;info.RenamingEnabled=true;
        info.IsNewHire=false;info.StartItemsGiven=true;
    }
    private static void BeginCreatureLoad() => restoringPlayerCreatures++;
    private static void EndCreatureLoad() => restoringPlayerCreatures=Math.Max(0,restoringPlayerCreatures-1);
    private static void LoadedCreature(Character __result,XElement element)
    {
        if(!Active || __result==null || __result.AIController is not EnemyAIController {PetBehavior:not null} || __result.IsDead || element.Element("petbehavior")==null)return;
        if(restoringPlayerCreatures==0 || __result.TeamID==CharacterTeamType.Team2 || __result.ForceSaveInOutpost)return;
        pets.Add(__result); oldPets.Add(__result); pending.Add(__result);
    }
    internal static void Created(Character character)
    {
        if(!Active)return;
        if(DragonJob(character.Info) && DragonSpecies(character))
        {
            Expand(character); Register(character,Identity(character.Info));
        }
        else if(character.AIController is EnemyAIController {PetBehavior:not null}) pending.Add(character);
    }
    private static void Expand(Character c)
    {
        var original=c.Inventory;
        if(original?.Capacity==10 && original.SlotTypes[4]==InvSlotType.RightHand)return;
        var expanded=new CharacterInventory(new ContentXElement(null,new XElement("Inventory",new XAttribute("slots",Slots),new XAttribute("accessiblewhenalive",true),new XAttribute("accessiblebyowner",true))),c,false);
        var items=original?.AllItems.Distinct().Select(i=>(item:i,slot:original.FindIndex(i))).ToArray();
        if(items!=null && items.Any(t=>t.slot<0||t.slot>=4))throw new InvalidOperationException("Unexpected pet inventory layout");
        SetInventory(c,expanded);
        if(items==null)return;
        try
        {
            foreach(var t in items)
                if(!expanded.TryPutItem(t.item,t.slot,false,false,null,false,triggerOnInsertedEffects:false))throw new InvalidOperationException("Pet inventory transition rejected");
        }
        catch
        {
            SetInventory(c,original);
            foreach(var t in items)if(t.item.ParentInventory!=original && !original.TryPutItem(t.item,t.slot,false,false,null,false,triggerOnInsertedEffects:false))t.item.Drop(c);
            throw;
        }
    }
    private static void Register(Character c,Partner data)
    {
        SetCareer(c.Info);c.TeamID=CharacterTeamType.Team1;c.UseHealthWindow=true;c.DisableCreatureSaving=true;
        Partners[c]=data;pets.Add(c);UpdateLevel(data,c.Info);PrepareBody(c,data);c.CharacterHealth.RecalculateVitality();
    }
    private static void Consider(Character c)
    {
        if(c==null||c.Removed||Entity.Spawner?.IsInRemoveQueue(c)==true||c.IsDead||dismissed.Contains(c)||Is(c)||c.AIController is not EnemyAIController {PetBehavior:{} pet})return;
        if(c.TeamID==CharacterTeamType.Team2 || c.ForceSaveInOutpost)return;
        if(!pets.Contains(c) && !c.IsOnPlayerTeam && !Crew(pet.Owner))return;
        pets.Add(c);
        if(!DragonSpecies(c)||c.Info!=null)return;
        var name=c==giftPet ? "Muddy" : pet.GetTagName();
        if(string.IsNullOrWhiteSpace(name))name=L("ptc.ui.default_name", "Raptor ")+(Partners.Count+1);
        var job=JobPrefab.Prefabs[JobId.ToIdentifier()];
        var info=new CharacterInfo(CharacterPrefab.HumanSpeciesName,name,name,job);
        SetCareer(info);
        var data=Identity(info);
        if(Crew(pet.Owner)){data.Order="follow";data.FollowId=Id(pet.Owner);}
        var original=c.Inventory;
        var team=c.TeamID;var showHealth=c.UseHealthWindow;var excluded=c.DisableCreatureSaving;
        var manager=GameMain.GameSession.CrewManager;
        try
        {
            Expand(c);c.Info=info;Register(c,data);
            manager.AddCharacter(c);
            data.MigratedPet=oldPets.Remove(c);
            if(data.MigratedPet)data.Origin="legacy";
            if(c==giftPet){data.Origin="UFO";Store.SetAttributeValue("muddy",data.Id);giftPet=null;}
        }
        catch
        {
            Partners.Remove(c);records.Remove(info);
            if(manager.GetCharacterInfos(true).Contains(info))manager.RemoveCharacter(c,removeInfo:true);
            c.Info=null;c.TeamID=team;c.UseHealthWindow=showHealth;c.DisableCreatureSaving=excluded;
            if(c.Inventory!=original && original!=null)
            {
                var expanded=c.Inventory;
                SetInventory(c,original);
                foreach(var item in expanded.AllItems.Distinct().ToArray())
                    if(!original.TryPutItem(item,expanded.FindIndex(item),false,false,null,false,triggerOnInsertedEffects:false))item.Drop(c);
            }
            throw;
        }
    }
    internal static void Start(GameSession gameSession)
    {
        if(!Active)return;
        inRound=true;BeginVoyage();
        // Only clear offers originally injected into a campaign by the old version.
        if(gameSession.Campaign?.Map?.Locations is {} ports)
            foreach(var port in ports)if(port.Stores!=null)foreach(var merchant in port.Stores.Values)
                merchant.Stock.RemoveAll(i=>i.ItemPrefab?.Identifier=="petraptoregg");
        foreach(var c in gameSession.CrewManager.GetCharacters())if(c.Info!=null)Identity(c.Info);
        foreach(var c in Character.CharacterList.Where(c=>c.AIController is EnemyAIController {PetBehavior:not null}).ToArray())pending.Add(c);
        Roster.Initialize();
    }
    internal static void End(GameSession session)
    {
        if(!GameMain.IsSingleplayer)return;
        // EndRound precedes SinglePlayerCampaign.Save. Keep live bindings for the snapshot.
        inRound=false;
    }
    private static void Fire(CharacterInfo characterInfo)
    {
        if(!Active || !DragonJob(characterInfo))return;
        var c=characterInfo.Character;
        if(c==null||c.Removed)return;
        if(c==Character.Controlled)Character.Controlled=GameMain.GameSession.CrewManager.GetCharacters().FirstOrDefault(x=>x!=c && x.IsHuman && !x.IsDead);
        foreach(var item in c.Inventory.AllItems.Distinct().ToArray())item.Drop(c);
        dismissed.Add(c);pets.Remove(c); Partners.Remove(c);records.Remove(characterInfo);c.DisableCreatureSaving=true;
        GameMain.GameSession.CrewManager.RemoveCharacter(c,removeInfo:true);
        Entity.Spawner?.AddEntityToRemoveQueue(c);
    }
    internal static void Update(GameMode mode,float dt)
    {
        if(!Active || !inRound || mode.Paused || !(dt>0) || !float.IsFinite(dt))return;
        if((sweep-=dt)<=0)
        {
            sweep=0.4f;
            pets.RemoveWhere(c=>c.Removed || c.IsDead); dismissed.RemoveWhere(c=>c.Removed);
            foreach(var c in Partners.Keys.Where(c=>c.Removed).ToArray())Partners.Remove(c);
            foreach(var c in pending.ToArray())
            {
                try{Consider(c);}catch(Exception ex){Report("入队 / Recruit",ex);}
                if(c.Removed||c.IsDead||pets.Contains(c)||c.TeamID==CharacterTeamType.Team2) pending.Remove(c);
            }
        }
        BiologyTick(dt);
        Roster.Update(dt);
        try{Care.Tick(dt);}catch(Exception ex){Report("Care",ex);}
        try{Actions.Tick(dt);}catch(Exception ex){Report("Orders",ex);}
        try{Equip.Tick(dt);}catch(Exception ex){Report("Equipment",ex);}
        try{Tether.Tick(dt);}catch(Exception ex){Report("Tether",ex);}
        try{Combat.Tick(dt);}catch(Exception ex){Report("Combat",ex);}
#if PTC_LAB
        Lab.Tick(dt);
#endif
    }
    internal static void Gui(GameMode mode)
    {
        if(!Active||!inRound)return;
        try{Roster.Gui();Actions.Gui();Equip.Gui();Combat.Gui();Tether.Gui();Care.Gui();}catch(Exception ex){Report("HUD",ex);}
    }
    internal static void Draw(GameMode mode,SpriteBatch batch)
    {
        if(!Active||!inRound)return;
        try{Actions.Draw(batch);Equip.Draw(batch);Combat.Draw(batch);Tether.Draw(batch);Care.Draw(batch);}catch(Exception ex){Report("Draw",ex);}
    }
    internal static void Reset(bool all)
    {
        Calls.Reset();ResetBiology();inRound=false;sweep=0;Roster.Reset();Actions.Reset();Equip.Reset();Combat.Reset();Tether.Reset();Care.Reset();
        Partners.Clear();pets.Clear();pending.Clear();dismissed.Clear();oldPets.Clear();reported.Clear();
        if(all){records.Clear();Store=new XElement("ptc",new XAttribute("schema_version",3));}
    }
}
