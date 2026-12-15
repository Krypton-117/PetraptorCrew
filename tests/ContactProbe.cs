using System;
using System.Linq;
using System.IO;
using System.Xml.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Collections.Generic;
using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using System.Collections.Immutable;
using FarseerPhysics;
using FarseerPhysics.Dynamics;

namespace PetraptorTests;

// An isolated process. Use the release DLL plus real character keys, attack timers, body
// positions, targeting and world raycasts. Stub the campaign, window focus, mouth occupancy and the terminal damage
// receiver. A call to ApplyAttack proves contact only. It does not prove lost vitality.
public static partial class ContactProbe
{
    static Type actions;
    static Character pet, target;
    static int updates, contacts;
    static int actual;
    static Item carried;

    static object Empty(Type t) => RuntimeHelpers.GetUninitializedObject(t);
    static T Empty<T>() => (T)Empty(typeof(T));
    static FieldInfo Field(Type t, string name) => AccessTools.Field(t,name) ?? AccessTools.Field(t,"<"+name+">k__BackingField") ?? throw new MissingFieldException(t.Name,name);
    static void Set(object o,string name,object value) => Field(o.GetType(),name).SetValue(o,value);
    static void Init(object o,string name){var f=Field(o.GetType(),name);f.SetValue(o,Activator.CreateInstance(f.FieldType));}
    static void Stub(Harmony h, Type t, string orig, string prefix) => h.Patch(AccessTools.DeclaredMethod(t,orig),prefix:new HarmonyMethod(typeof(ContactProbe),prefix));
    static bool Campaign(Character c,ref bool __result){__result=c==pet;return false;}
    static bool Focus(ref bool __result){__result=true;return false;}
    static void SetupInput(Harmony h)
    {
        // Provide an in-memory frame to the real mouse bindings. No desktop input or game window.
        var host=Empty<GameMain>();GC.SuppressFinalize(host);Field(typeof(GameMain),"Instance").SetValue(null,host);
        Stub(h,typeof(GameMain),"get_WindowActive",nameof(Focus));
        Field(typeof(PlayerInput),"allowInput").SetValue(null,true);
        Field(typeof(CharacterHUD),"hideHUDUntil").SetValue(null,-1d);
        var keyboard=Field(typeof(GUI),"KeyboardDispatcher"); keyboard.SetValue(null,Empty(keyboard.FieldType));
        var cfg=new GameSettings.Config();
        cfg.KeyMap.Bindings=ImmutableDictionary<InputType,KeyOrMouse>.Empty
            .Add(InputType.Aim,Barotrauma.MouseButton.SecondaryMouse).Add(InputType.Shoot,Barotrauma.MouseButton.PrimaryMouse);
        Field(typeof(GameSettings),"currentConfig").SetValue(null,cfg);
    }
    static void ReadMouse(bool right,bool left)
    {
        var state=new MouseState(500,400,0,left?ButtonState.Pressed:ButtonState.Released,ButtonState.Released,right?ButtonState.Pressed:ButtonState.Released,ButtonState.Released,ButtonState.Released);
        Field(typeof(PlayerInput),"mouseState").SetValue(null,state);
        var keys=(Key[])Field(typeof(Character),"keys").GetValue(pet);
        keys[(int)InputType.Aim].SetState();keys[(int)InputType.Shoot].SetState();
        if(pet.IsKeyDown(InputType.Aim)!=right || pet.IsKeyDown(InputType.Shoot)!=(left && GUI.MouseOn==null))throw new InvalidOperationException("Key.SetState mismatch");
    }
    static bool Cargo(ref Item __result){__result=carried;return false;}
    static readonly Vector2 Offset = new(4000,-7800);
    static bool ShiftHull(ref Vector2 __result){__result=Offset;return false;}
    static void WallPolicy(Harmony h,List<string> results)
    {
        // No game objects are saved. Translate the submarine to ensure the pointer is in
        // world coordinates once only, then change controller without changing the attack.
        var sub=Empty<Submarine>();var info=Empty<SubmarineInfo>();Init(sub,"connectedSubs");
        sub.TeamID=CharacterTeamType.Team1;info.Type=SubmarineType.Player;Set(sub,"Info",info);
        var wall=Empty<Structure>();wall.Submarine=sub;
        var prefab=Empty<StructurePrefab>();Set(prefab,"Body",true);Set(wall,"Prefab",prefab);
        Set(wall,"rect",new Rectangle(36,15,18,30));
        wall.MaxHealth=100;
        Set(wall,"Sections",new[]{new WallSection(wall.Rect,wall)});
        var door=Empty<Item>();door.Submarine=sub;
        var ip=Empty<ItemPrefab>();Set(ip,"tags",ImmutableHashSet<Identifier>.Empty);Set(door,"Prefab",ip);
        Init(door,"tags");Set(door,"condition",100f);
        Set(door,"componentsByType",new Dictionary<Type,List<ItemComponent>>{{typeof(Door),new(){Empty<Door>()}}});
        Set(ip,"DamagedByMonsters",true);
        var jaw=pet.AnimController.GetLimb(LimbType.Jaw);
        var crown=pet.AnimController.Limbs.Single(l=>l.Name=="HeadArmor");
        var kick=pet.AnimController.GetLimb(LimbType.RightFoot);
        var control=Field(typeof(Character),"controlled");
        var breach=AccessTools.DeclaredMethod(actions,"CanBreach");
        bool Allowed(Limb limb,MapEntity t=null)=>(bool)breach.Invoke(null,new object[]{pet,limb,t??wall});
        var errors=new List<string>();
        void Check(string name,bool ok){if(!ok)errors.Add(name);else results.Add("PASS wall_"+name);}
        var original=Submarine.MainSub;
        try
        {
            Submarine.MainSub=sub;
            Stub(h,typeof(Submarine),"get_Position",nameof(ShiftHull));
            Check("manual_jaw",Allowed(jaw));
            Check("manual_ram",Allowed(crown));
            Check("no_kick",!Allowed(kick));
            wall.Indestructible=true;
            Check("protected",!Allowed(jaw)&&!Allowed(crown));
            wall.Indestructible=false;
            control.SetValue(null,target);
            Check("ai_own_jaw",!Allowed(jaw));
            Check("ai_own_ram",!Allowed(crown));
            // Even a separated friendly shuttle remains friendly.
            Submarine.MainSub=null;
            Check("ai_shuttle",!Allowed(jaw));
            info.Type=SubmarineType.Wreck;sub.TeamID=CharacterTeamType.None;
            Check("wreck_eligible",Allowed(jaw)&&Allowed(crown));
            info.Type=SubmarineType.Outpost;sub.TeamID=CharacterTeamType.FriendlyNPC;
            Check("ai_outpost",!Allowed(jaw)&&!Allowed(crown));
            control.SetValue(null,pet);
            Check("outpost_manual",Allowed(jaw)&&Allowed(crown)&&!Allowed(kick));
            Check("station_door",Allowed(jaw,door)&&Allowed(crown,door)&&!Allowed(kick,door));
            Set(prefab,"Platform",true);Check("station_platform",Allowed(crown));Set(prefab,"Platform",false);
            control.SetValue(null,target);Check("ai_station_door",!Allowed(crown,door));control.SetValue(null,pet);
            info.Type=SubmarineType.Ruin;Set(ip,"DamagedByMonsters",false);
            Check("ruin_unflagged_door",Allowed(jaw,door)&&Allowed(crown,door));
            Set(door,"IsSalvageMissionItem",true);Check("mission_door",!Allowed(crown,door));Set(door,"IsSalvageMissionItem",false);
            foreach(var kind in Enum.GetValues<SubmarineType>()){
                info.Type=kind;Check("every_location_"+kind,Allowed(jaw)&&Allowed(crown)&&Allowed(crown,door));
            }
            wall.Submarine=null;Check("world_structure",Allowed(crown));wall.Submarine=sub;
            info.Type=SubmarineType.Outpost;
            wall.Indestructible=true;
            Check("outpost_protected",!Allowed(jaw)&&!Allowed(crown));
            wall.Indestructible=false;sub.GodMode=true;
            Check("outpost_godmode",!Allowed(jaw)&&!Allowed(crown));
            sub.GodMode=false;
            control.SetValue(null,pet);
            info.Type=SubmarineType.Player;sub.TeamID=CharacterTeamType.Team1;Submarine.MainSub=sub;
            pet.Submarine=sub;foreach(var l in pet.AnimController.Limbs)l.body.Submarine=sub;
            pet.CursorPosition=new Vector2(45,0);ReadMouse(true,true);
            Structure.WallList.Add(wall);
            var actor=AccessTools.DeclaredMethod(actions,"State").Invoke(null,new object[]{pet});
            bool aim=(bool)AccessTools.DeclaredMethod(actions,"AimObstacle").Invoke(null,new object[]{pet,actor,jaw});
            var lockPoint=(Vector2)Field(actor.GetType(),"ObstacleOffset").GetValue(actor)+wall.WorldPosition;
            Check("translated_reticle",aim && Vector2.Distance(lockPoint,pet.CursorWorldPosition)<.01f);
            control.SetValue(null,target);
            Check("cancel_on_transfer",!Allowed(jaw));
        }
        finally
        {
            Structure.WallList.Remove(wall);Submarine.MainSub=original;control.SetValue(null,pet);
            h.Unpatch(AccessTools.DeclaredMethod(typeof(Submarine),"get_Position"),HarmonyPatchType.Prefix,h.Id);
            pet.Submarine=null;foreach(var l in pet.AnimController.Limbs)l.body.Submarine=null;
        }
        if(errors.Count!=0)throw new InvalidOperationException("Wall targeting: "+string.Join(", ",errors));
    }
    static void Update(Limb __instance){updates++;actual=__instance.Params.ID;}
    static Character secondary;
    static readonly HashSet<Character> receivers=new();
    static bool Terminal(Character __instance,Character attacker,Attack attack,ref AttackResult __result)
    {
        if((__instance!=target && __instance!=secondary) || !receivers.Add(__instance) || (contacts==0 && __instance!=target) || attacker!=pet || attack!=pet.AnimController.Limbs.Single(l=>l.Params.ID==actual).attack)
            throw new InvalidOperationException("Unexpected receiver or attack");
        ++contacts;__result=new AttackResult(1f);return false;
    }
    static PhysicsBody Body(Vector2 pos)
    {
        var body=new PhysicsBody(0f,0f,.03f,10f,BodyType.Dynamic,Category.Cat5,Category.None);
        body.SetTransformIgnoreContacts(pos,0f);return body;
    }
    static Character Model(bool attacking,float x,XElement rag,float scale,bool human=false)
    {
        var c=Empty<Character>();
        var a=(AnimController)Empty(typeof(Character).Assembly.GetType(human?"Barotrauma.HumanoidAnimController":"Barotrauma.FishAnimController",true));
        var fd=Field(a.GetType(),"_ragdollParams");var rp=Empty(fd.FieldType);fd.SetValue(a,rp);
        var stats=Empty<CharacterParams>();Set(stats,"SpeciesName",(attacking?"mudraptor_pet":human?"human":"crawler").ToIdentifier());
        Set(c,"Params",stats);Set(c,"enabled",true);Set(c,"AnimController",a);Set(a,"character",c);
        Set(c,"teamID",attacking?CharacterTeamType.Team1:CharacterTeamType.Team2);
        Init(c,"lastAttackers");Init(c,"visibilityCache");Init(c,"currentContexts");
        Set(c,"keys",Enum.GetValues<InputType>().Select(i=>new Key(i)).ToArray());
        var hp=Empty<CharacterHealth>();Set(c,"CharacterHealth",hp);Set(hp,"Character",c);Set(hp,"vitality",100f);Set(hp,"stunAffliction",Empty<Affliction>());
        var pos=new Vector2(x,0f);
        Set(a,"collider",new List<PhysicsBody>{Body(pos)});Set(a,"Mass",10f);
        var limbs=new List<Limb>();
        foreach(var xml in rag.Elements("limb").OrderBy(l=>(int)l.Attribute("id")))
        {
            var id=(int)xml.Attribute("id");var l=Empty<Limb>();var lp=Empty<RagdollParams.LimbParams>();
            Set(lp,"ID",Convert.ChangeType(id,Field(lp.GetType(),"ID").FieldType));Set(lp,"AttackForceMultiplier",1f);
            Set(lp,"name",(string)xml.Attribute("name")??("Limb "+id));
            Set(l,"type",Enum.Parse<LimbType>((string)xml.Attribute("type"),true));Set(l,"Params",lp);
            Set(l,"character",c);Set(l,"body",human?new PhysicsBody(xml,pos,.5f,collidesWith:Category.None):Body(pos));Set(l,"ragdoll",a);
            if (attacking && l.type==LimbType.Head) Set(l,"pullJoint",new FarseerPhysics.Dynamics.Joints.FixedMouseJoint(l.body.FarseerBody,pos));
            if(attacking && xml.Element("attack") is XElement data){
                var node=new XElement(data);node.RemoveNodes();
                var hit=new Attack(new ContentXElement(null,node),"PTC offline contact"){RangeMultiplier=scale};
                Set(l,"attack",hit);
            }
            limbs.Add(l);
        }
        Set(a,"limbs",limbs.ToArray());Set(a,"limbDictionary",limbs.GroupBy(l=>l.type).ToDictionary(g=>g.Key,g=>g.First()));
        Character.CharacterList.Add(c);return c;
    }
    // Use the real CrewManager.GetCharacters / Ptc.Crew lookup. No campaign or game save is loaded.
    static Character Captain(float x,XElement rag,List<Character> roster,bool listed)
    {
        var c=Model(false,x,rag,1,true);
        Set(c,"teamID",CharacterTeamType.Team1);
        var prefab=Empty<JobPrefab>();Set(prefab,"Identifier","captain".ToIdentifier());
        var job=Empty<Job>();Set(job,"prefab",prefab);
        var info=Empty<CharacterInfo>();info.Job=job;
        Set(info,"ragdoll",Field(c.AnimController.GetType(),"_ragdollParams").GetValue(c.AnimController));
        Set(c,"info",info);
        if(listed)roster.Add(c);
        if(!c.IsHuman || c.Info.Job.Prefab.Identifier!="captain" || GameMain.GameSession.CrewManager.GetCharacters().Contains(c)!=listed)
            throw new InvalidOperationException("Invalid captain fixture");
        return c;
    }
    public static string[] Run(Assembly release,string game,bool historical,bool crewFilter)
    {
        if(Character.Controlled!=null || Character.CharacterList.Count!=0 || GameMain.GameSession!=null)throw new InvalidOperationException("Only run offline");
        var result=new List<string>();
        var dir=Path.Combine(game,"Content","Characters");
        var variant=XElement.Load(Path.Combine(dir,"Variants","Mudraptor_pet","Mudraptor_pet.xml"));
        var parent=(string)variant.Attribute("inherit");var scale=(float)variant.Element("attack").Attribute("rangemultiplier");
        var rag=XElement.Load(Path.Combine(dir,parent,"Ragdolls",parent+"DefaultRagdoll.xml"));
        var adult=XElement.Load(Path.Combine(dir,"Mudraptor","Ragdolls","MudraptorDefaultRagdoll.xml"));
        var veteran=XElement.Load(Path.Combine(dir,"Variants","Mudraptor_veteran","Mudraptor_veteran.xml"));
        float veteranScale=(float)veteran.Element("attack").Attribute("rangemultiplier");
        var humanRag=XElement.Load(Path.Combine(dir,"Human","Ragdolls","HumanDefaultRagdoll.xml"));
        foreach(var attr in humanRag.DescendantsAndSelf().Attributes().ToList()){
            string name=attr.Name.LocalName.ToLowerInvariant();
            if(name!=attr.Name.LocalName){attr.Parent.SetAttributeValue(name,attr.Value);attr.Remove();}
        }
        var session=Empty<GameSession>();var roster=new List<Character>();
        session.CrewManager=Empty<CrewManager>();Set(session.CrewManager,"characters",roster);
        // Hostility depends on the same campaign gate as the actual crew plugin.
        // Supply its real mode type. No replacement of friendship or target selection.
        if(!historical && !crewFilter)session.GameMode=(GameMode)Empty(typeof(Character).Assembly.GetType("Barotrauma.SinglePlayerCampaign",true));
        GameMain.GameSession=session;
        actions=release.GetType("PetraptorCrew.Actions",true);var contract=release.GetType("PetraptorCrew.Ptc",true);
        var h=new Harmony("ptc.isolated.contact");
        var controlled=Field(typeof(Character),"controlled");
        try {
            Stub(h,actions,"Managed",nameof(Campaign));SetupInput(h);Stub(h,contract,"Mouth",nameof(Cargo));
            Stub(h,typeof(Limb),"UpdateAttack",nameof(Update));Stub(h,typeof(Character),"ApplyAttack",nameof(Terminal));
            void Case(string name,bool outside,bool wet,bool cargo,float dx,int limb,int expected,bool friendly=false,bool overUI=false,bool aim=true,GUIMessageBox.Type? message=null,
                      bool captain=false,bool listed=true,float aimPast=0,float aimHeight=0,float? secondCrew=null,float? secondEnemy=null,bool wall=false,
                      bool mature=false,bool ram=false,bool resident=false,float dy=0,bool vet=false){
                mature |= vet;
                Character.CharacterList.Clear();Field(actions,"refresh").SetValue(null,0f);Field(actions,"swallowShoot").SetValue(null,false);
                roster.Clear();pet=Model(true,0,mature?adult:rag,vet?veteranScale:mature?1f:scale);roster.Add(pet);controlled.SetValue(null,pet);
                Field(typeof(PlayerInput),"keyboardState").SetValue(null,ram?new KeyboardState(Keys.LeftShift):new KeyboardState());
                // Growth reads the per-member recovery clock even on a manually controlled attack.
                if(!historical && !crewFilter){
                    var records=(System.Collections.IDictionary)Field(contract,"Partners").GetValue(null);
                    records.Clear();var member=Activator.CreateInstance(release.GetType("PetraptorCrew.Partner",true),true);
                    if(mature)Set(member,"Stage",vet?4:2);
                    records.Add(pet,member);
                }
                target=captain?Captain(dx,humanRag,roster,listed):Model(false,dx,rag,scale);
                if(resident){
                    var sub=Empty<Submarine>();var info=Empty<SubmarineInfo>();info.Type=SubmarineType.Outpost;
                    Set(sub,"Info",info);Set(target,"teamID",CharacterTeamType.FriendlyNPC);
                    foreach(var who in new[]{pet,target}){
                        who.Submarine=sub;who.AnimController.Collider.Submarine=sub;
                        foreach(var part in who.AnimController.Limbs)part.body.Submarine=sub;
                    }
                }
                if(dy!=0){
                    foreach(var part in target.AnimController.Limbs)part.body.SetTransformIgnoreContacts(new Vector2(dx,dy),0f);
                    target.AnimController.Collider.SetTransformIgnoreContacts(new Vector2(dx,dy),0f);
                }
                if(!historical && !crewFilter && !captain && !friendly &&
                    !(bool)AccessTools.DeclaredMethod(actions,"Hostile").Invoke(null,new object[]{pet,target,null}))
                    throw new InvalidOperationException(name+" Team2 hostile control rejected");
                if(captain){
                    if((bool)AccessTools.DeclaredMethod(actions,"Hostile").Invoke(null,new object[]{pet,target,null}))
                        throw new InvalidOperationException(name+" classified as AI enemy");
                    if(listed && (bool)AccessTools.DeclaredMethod(release.GetType("PetraptorCrew.Combat"),"Hostile").Invoke(null,new object[]{pet,target}))
                        throw new InvalidOperationException(name+" classified as combo enemy");
                }
                if(secondCrew.HasValue)Captain(secondCrew.Value,humanRag,roster,true);
                receivers.Clear();secondary=secondEnemy.HasValue?Model(false,secondEnemy.Value,rag,scale):null;
                if(friendly)Set(target,"teamID",pet.TeamID);
                if(!outside){var hull=Empty<Hull>();pet.CurrentHull=hull;target.CurrentHull=hull;}
                Set(pet.AnimController,"onGround",!wet);Set(pet.AnimController,"inWater",wet);
                pet.CursorPosition=target.WorldPosition+new Vector2(aimPast,aimHeight);Field(actions,"viewer").SetValue(null,pet);
                GUIMessageBox.MessageBoxes.Clear();
                if(message.HasValue){var box=Empty<GUIMessageBox>();Set(box,"type",message.Value);box.Visible=true;GUIMessageBox.MessageBoxes.Add(box);}
                Field(typeof(GUI),"MouseOn").SetValue(null,overUI?Empty<GUIFrame>():null);
                ReadMouse(aim,true);
                carried=cargo?Empty<Item>():null;updates=contacts=0;actual=-1;
                // A real collision fixture between the jaw and the target. Require the engine ray to see it.
                PhysicsBody partition=null;
                if(wall){
                    partition=new PhysicsBody(.04f,1.5f,0f,1f,BodyType.Static,Category.Cat1,Category.None);
                    partition.SetTransformIgnoreContacts(new Vector2(dx*.5f,0),0f);
                    if(Submarine.CheckVisibility(pet.SimPosition,target.SimPosition)!=partition.FarseerBody)
                        throw new InvalidOperationException("Missing obstruction");
                }
                object[] inputs={pet,1f/60f,false};
                AccessTools.DeclaredMethod(actions,"Control").Invoke(null,inputs);
                if(ram){
                    // Release Shift immediately. The same primary press must finish a ram, never a bite.
                    Field(typeof(PlayerInput),"keyboardState").SetValue(null,new KeyboardState());
                    for(int i=0;updates==0 && i<18;++i)AccessTools.DeclaredMethod(actions,"Control").Invoke(null,inputs);
                }
                if(partition!=null)partition.Remove();
                if(contacts!=expected || actual!=limb || updates!=(limb==-1?0:1) || pet.IsKeyDown(InputType.Shoot))
                    throw new InvalidOperationException($"{name}: updates={updates} limb={actual} contacts={contacts} wanted={limb},{expected}");
                result.Add($"PASS {name} reach={dx:F3} updates={updates} limb={actual} applyAttack={contacts}");
            }
            if(!historical && !crewFilter){
                Case("wall_fixture",false,false,false,.30f,1,1,mature:true);
                WallPolicy(h,result);
            }
            Case("inside",false,false,false,.30f,1,1);
            Case("flooded",false,true,false,.30f,1,1);
            Case("outside",true,true,false,.30f,23,1);
            Case("kick",false,false,true,.18f,8,1);
            Case("mouth_underwater",true,true,true,.18f,-1,0);
            float far=historical || crewFilter ? .72f : 1.45f;
            Case("out_of_reach",false,false,false,far,1,0);
            if(!historical && !crewFilter){
                Case("bite_extended",false,false,false,.72f,1,1);
                Case("bite_surface_in",false,false,false,1.044f,1,1);
                Case("bite_surface_out",false,false,false,1.046f,1,0);
                Case("bite_extended_wall",false,false,false,.80f,1,0,wall:true);
                Case("bite_extended_crew_not_pointed",false,false,false,.75f,1,0,captain:true,aimPast:112);
                Case("bite_water_extended",true,true,false,.84f,23,1);
                Case("adult_bite_in",false,false,false,1.479f,1,1,mature:true);
                Case("adult_bite_out",false,false,false,1.481f,1,0,mature:true);
                Case("adult_ram_in",false,false,false,1.309f,2,1,mature:true,ram:true);
                Case("adult_ram_out",false,false,false,1.311f,2,0,mature:true,ram:true);
                Case("adult_ram_wall",false,false,false,1.03f,2,0,wall:true,mature:true,ram:true);
                Case("ram_aoe",false,false,false,.44f,2,2,mature:true,ram:true,secondEnemy:.77f,secondCrew:.57f);
                Case("ram_aoe_outside",false,false,false,.30f,2,1,mature:true,ram:true,secondEnemy:1.02f);
                Case("ram_aoe_no_primary",false,false,false,.60f,2,0,mature:true,ram:true,secondEnemy:.74f,wall:true);
                Case("bite_single",false,false,false,.44f,1,1,mature:true,secondEnemy:.69f);
                Case("adult_ram_water",true,true,false,1.04f,2,1,mature:true,ram:true);
                Case("adult_ram_crew_miss",false,false,false,1.02f,2,0,mature:true,ram:true,captain:true,aimPast:115);
                Case("veteran_bite_in",false,false,false,2.023f,1,1,vet:true);
                Case("veteran_bite_out",false,false,false,2.025f,1,0,vet:true);
                Case("veteran_ram_in",false,false,false,1.789f,2,1,ram:true,vet:true);
                Case("veteran_ram_out",false,false,false,1.791f,2,0,ram:true,vet:true);
                Case("veteran_kick_in",false,false,true,.957f,9,1,vet:true);
                Case("veteran_kick_out",false,false,true,.959f,9,0,vet:true);
                Case("veteran_bite_overlap",false,false,false,-.34f,1,1,aimPast:125,vet:true);
                Case("veteran_ram_overlap",false,false,false,-.34f,2,1,aimPast:125,ram:true,vet:true);
                Case("veteran_kick_overlap",false,false,true,-.34f,9,1,aimPast:125,vet:true);
                Case("adult_kick_in",false,false,true,.704f,9,1,mature:true);
                Case("adult_kick_out",false,false,true,.706f,9,0,mature:true);
                Case("kick_surface_in",false,false,true,.502f,8,1);
                Case("overlap_bite_behind",false,false,false,-.29f,1,1,aimPast:130);
                Case("overlap_kick_behind",false,false,true,-.29f,8,1,aimPast:130);
                Case("overlap_bite_water",true,true,false,-.29f,23,1,aimPast:130);
                Case("overlap_center_cursor",false,false,false,-.25f,1,1,aimPast:25);
                Case("overlap_diagonal",false,false,false,-.20f,1,1,aimPast:120,aimHeight:-30,dy:.30f);
                Case("overlap_blocked",false,false,false,-.29f,1,0,aimPast:130,wall:true);
                Case("overlap_surface_in",false,false,false,-.579f,1,1,aimPast:130);
                Case("behind_surface_out",false,false,false,-.581f,1,0,aimPast:130);
                Case("behind_out_of_reach",false,false,true,-.51f,8,0,aimPast:130);
                Case("overlap_friendly",false,false,false,-.29f,1,0,aimPast:130,friendly:true);
                Case("overlap_crew",false,false,false,-.29f,1,0,aimPast:130,captain:true);
                Case("direct_over_overlap",false,false,false,.65f,1,1,secondEnemy:-.18f);
                Case("outpost_manual",false,false,false,.30f,1,1,captain:true,listed:false,resident:true);
                Case("outpost_no_snap",false,false,false,.30f,1,0,captain:true,listed:false,resident:true,aimPast:140);
                Case("outpost_no_overlap",false,false,false,-.25f,1,0,captain:true,listed:false,resident:true,aimPast:120);
                Case("overlap_ram_behind",false,false,false,-.29f,2,1,mature:true,ram:true,aimPast:130);
                Case("no_juvenile_ram",false,false,false,.30f,-1,0,ram:true);
            }
            Case("friendly_creature",false,false,false,.3f,1,0,friendly:true);
            if(!historical){
                Case(crewFilter?"old_captain_excluded":"captain_bite",false,false,false,.30f,1,crewFilter?0:1,captain:true);
                if(!crewFilter){
                    Case("captain_kick",false,false,true,.18f,8,1,captain:true);
                    Case("captain_left",false,false,false,-.30f,1,1,captain:true);
                    Case("captain_overlap",false,false,false,0f,1,1,captain:true);
                    Case("captain_wall",false,false,false,.48f,1,0,captain:true,wall:true);
                    Case("captain_outside",true,true,false,.30f,23,1,captain:true);
                    Case("captain_out_of_reach",false,false,false,far,1,0,captain:true);
                    Case("captain_aim_past",false,false,false,.30f,1,0,captain:true,aimPast:115);
                    Case("captain_aim_above",false,false,false,.30f,1,0,captain:true,aimHeight:55);
                    Case("captain_over_ui",false,false,false,.30f,-1,0,captain:true,overUI:true);
                    Case("captain_not_aiming",false,false,false,.30f,-1,0,captain:true,aim:false);
                    Case("unlisted_visitor",false,false,false,.30f,1,0,captain:true,listed:false);
                    Case("enemy_behind_crew",false,false,false,.60f,1,1,secondCrew:.20f);
                    Case("tie_favors_enemy",false,false,false,.30f,1,1,secondCrew:.30f);
                    Case("crew_behind_enemy",false,false,false,.60f,1,1,captain:true,secondEnemy:.20f);
                    result.Add("PASS listed human captain not an AI or combo enemy");
                }
            }
            Case("interface",false,false,false,.3f,-1,0,overUI:true);
            Case("no_aim",false,false,false,.3f,-1,0,aim:false);
            foreach(var kind in new[]{GUIMessageBox.Type.Hint,GUIMessageBox.Type.InGame,GUIMessageBox.Type.Vote}){
                Case((historical?"old_blocked_":"side_")+kind,false,false,false,.3f,historical?-1:1,historical?0:1,message:kind);
            }
            Case("modal",false,false,false,.3f,-1,0,message:GUIMessageBox.Type.Default);
            Case("left_facing",false,false,false,-.35f,1,1);
            Case("kick_range",false,false,true,historical || crewFilter ? .36f : .503f,8,0);
            Case("drag_start",false,false,false,.32f,-1,0,overUI:true);
            Field(typeof(GUI),"MouseOn").SetValue(null,null);
            void Frame(bool shoot){ReadMouse(true,shoot);AccessTools.DeclaredMethod(actions,"Control").Invoke(null,new object[]{pet,1f/60f,false});}
            Frame(true);if(updates!=0)throw new InvalidOperationException("Drag leaked into the world");
            Frame(false);Frame(true);if(contacts!=1)throw new InvalidOperationException("Fresh press lost");
            Frame(true);if(contacts!=1 || updates!=1)throw new InvalidOperationException("Cooldown was bypassed");
            result.Add("PASS drag-out blocked, release+press hit, held cooldown suppressed");
            if(!historical){
                if(!crewFilter){
                    Case("crew_misses_on_press",false,false,false,.30f,1,0,captain:true,aimPast:120);
                    pet.CursorPosition=target.WorldPosition;Frame(false);
                    if(updates!=2 || contacts!=0)throw new InvalidOperationException("Acquired crew after release");
                    Case("crew_leaves_pointer",false,false,false,far,1,0,captain:true);
                    foreach(var part in target.AnimController.Limbs)part.body.SetTransformIgnoreContacts(new Vector2(.32f,0),0f);
                    target.AnimController.Collider.SetTransformIgnoreContacts(new Vector2(.32f,0),0f);
                    Frame(true);if(updates!=2 || contacts!=0)throw new InvalidOperationException("Kept crew after aim drift");
                    result.Add("PASS no friendly acquisition after release or hit after reticle drift");
                }
                Case("swing_start",false,false,false,crewFilter ? .76f : far,1,0);
                foreach(var part in target.AnimController.Limbs)part.body.SetTransformIgnoreContacts(new Vector2(.32f,0),0f);
                target.AnimController.Collider.SetTransformIgnoreContacts(new Vector2(.32f,0),0f);
                Frame(false);if(updates!=2 || contacts!=1)throw new InvalidOperationException("Contact during motion lost");
                result.Add("PASS crossed into reach during swing after button release");
            }
            if(!historical && !crewFilter){
                // Exercise the actual combat guards and native timer writes on one body, without ticking time.
                var combat=release.GetType("PetraptorCrew.Combat",true);
                HarmonyMethod Hook(string name)=>new HarmonyMethod(AccessTools.DeclaredMethod(combat,name));
                h.Patch(AccessTools.DeclaredMethod(typeof(Limb),"UpdateAttack"),prefix:Hook("PrepareAttack"),finalizer:Hook("EndAttempt"));
                h.Patch(AccessTools.DeclaredMethod(typeof(Limb),"ExecuteAttack"),prefix:Hook("BeginSwing"),finalizer:Hook("EndSwing"));
                h.Patch(AccessTools.DeclaredMethod(typeof(Attack),"SetCoolDown"),postfix:Hook("SetCooldown"));
                foreach(bool ramFirst in new[]{false,true}){
                    var order=ramFirst?"ram_then_bite":"bite_then_ram";
                    Case(order+"_first",false,false,false,.30f,ramFirst?2:1,1,vet:true,ram:ramFirst);
                    var first=pet.AnimController.Limbs.Single(l=>l.Params.ID==actual).attack;
                    float remaining=first.CoolDownTimer;
                    void Press(bool ram,int expected){
                        Frame(false);receivers.Clear();updates=contacts=0;actual=-1;
                        Field(typeof(PlayerInput),"keyboardState").SetValue(null,ram?new KeyboardState(Keys.LeftShift):new KeyboardState());
                        for(int i=0;i<20 && updates==0;i++)Frame(true);
                        if(actual!=expected || contacts!=(expected<0?0:1) || updates!=contacts)
                            throw new InvalidOperationException($"{order}: wanted limb {expected}, got {actual}, contacts {contacts}");
                    }
                    Press(!ramFirst,ramFirst?1:2);
                    var other=pet.AnimController.Limbs.Single(l=>l.Params.ID==actual).attack;
                    if(remaining<=0 || first.CoolDownTimer!=remaining || other.CoolDownTimer<=0)
                        throw new InvalidOperationException(order+" lost a native timer");
                    Press(ramFirst,-1);Press(!ramFirst,-1);
                    result.Add($"PASS {order} both contacts and same-move retries blocked, timers={remaining:F3}/{other.CoolDownTimer:F3}");
                }
            }
            result.Add("OFFLINE ONLY. Synthetic bodies. Campaign, window focus, mouse state and mouth occupancy simulated. ApplyAttack intercepted before HP changes.");
        } finally {h.UnpatchSelf();GameMain.GameSession=null;controlled.SetValue(null,null);Character.CharacterList.Clear();}
        return result.ToArray();
    }
}
