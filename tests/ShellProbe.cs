using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Xml.Linq;
using System.Collections.Generic;
using System.Collections.Immutable;
using Barotrauma;
using Microsoft.Xna.Framework;
using FarseerPhysics;
using FarseerPhysics.Dynamics;
using HarmonyLib;

namespace PetraptorTests;

public static partial class ContactProbe
{
    // Populate an isolated slot, leaving Inventory.GetItemAt, Ptc.Plated and Ptc.Has live.
    static Item EquipPlate(Character c)
    {
        var inv=Empty<CharacterInventory>();Set(c,"Inventory",inv);
        var slots=Enumerable.Range(0,10).Select(_=>new Inventory.ItemSlot(inv)).ToArray();
        Set(inv,"slots",slots);Set(inv,"capacity",slots.Length);
        var prefab=Empty<ItemPrefab>();Set(prefab,"Identifier","ptc_armor".ToIdentifier());
        var item=Empty<Item>();Set(item,"Prefab",prefab);
        ((List<Item>)slots[6].Items).Add(item);
        if(inv.GetItemAt(6)!=item)throw new InvalidOperationException("Missing armor in slot 6");
        return item;
    }

    // Minimal affliction prefab for the native AddDamage and resistance calculation.
    static AfflictionPrefab Wound(XElement node)
    {
        var prefab=Empty<AfflictionPrefab>();
        Set(prefab,"Identifier",((string)node.Attribute("identifier")).ToIdentifier());
        Set(prefab,"AfflictionType",((string)node.Attribute("type")).ToIdentifier());
        Set(prefab,"MaxStrength",(float)node.Attribute("maxstrength"));
        Set(prefab,"AffectedByAttackMultipliers",true);
        Set(prefab,"constructor",typeof(Affliction).GetConstructor(new[]{typeof(AfflictionPrefab),typeof(float)}));
        Init(prefab,"periodicEffects");Init(prefab,"effects");
        var xml=node.Element("Effect");var effect=Empty<AfflictionPrefab.Effect>();
        Set(effect,"MaxStrength",(float)xml.Attribute("maxstrength"));
        Set(effect,"MultiplyByMaxVitality",(bool?)xml.Attribute("multiplybymaxvitality")??false);
        Set(effect,"MaxVitalityDecrease",(float)xml.Attribute("maxvitalitydecrease"));
        Set(effect,"StatusEffects",ImmutableArray<StatusEffect>.Empty);
        ((List<AfflictionPrefab.Effect>)Field(typeof(AfflictionPrefab),"effects").GetValue(prefab)).Add(effect);
        return prefab;
    }

    // A controlled two-body geometry check, not an animation or a projectile simulation.
    static void CrownContact(XElement rag,float size,Limb head,LimbJoint crown,string game,List<string> log,bool archived)
    {
        var plate=crown.LimbB;
        var xml=XElement.Load(Path.Combine(game,"Content","Afflictions.xml"));
        var wound=Wound(xml.Elements().Single(e=>(string)e.Attribute("identifier")=="gunshotwound"));
        var weld=rag.Elements("joint").Single(e=>(string)e.Attribute("name")=="Joint Head - Armor");
        var origin=new Vector2(20,20);
        if(!(bool)weld.Attribute("weldjoint"))throw new InvalidDataException("Unexpected crown joint");
        var offset=ConvertUnits.ToSimUnits((weld.GetAttributeVector2("limb1anchor",Vector2.Zero)-
            weld.GetAttributeVector2("limb2anchor",Vector2.Zero))*(float)rag.Attribute("jointscale")*size);
        foreach(var part in new[]{head,plate})
        {
            var node=rag.Elements("limb").Single(e=>(int)e.Attribute("id")==part.Params.ID);
            if((bool)node.Attribute("ignorecollisions"))throw new InvalidDataException("Missing head collision");
            var body=new PhysicsBody(node,origin,(float)rag.Attribute("limbscale")*size*(float)node.Attribute("scale"),collisionCategory:Category.Cat2);
            Set(part,"body",body);
            foreach(var name in new[]{"DamageModifiers","WearingItems","tempModifiers","appliedDamageModifiers","afflictionsCopy"})Init(part,name);
            foreach(var modifier in node.Elements("damagemodifier"))
                part.DamageModifiers.Add(new DamageModifier(new ContentXElement(null,modifier),part.Name,checkErrors:false));
        }
        Init(pet,"abilityResistances");Init(pet.CharacterHealth,"afflictions");
        foreach(float degrees in new[]{0f,-30f,-60f,-90f})
        {
            float angle=MathHelper.ToRadians(degrees);
            var rotation=Matrix.CreateRotationZ(angle);
            head.body.SetTransformIgnoreContacts(origin,angle);
            plate.body.SetTransformIgnoreContacts(origin+Vector2.Transform(offset,rotation),angle);
            var start=origin+Vector2.Transform(Vector2.UnitY*2,rotation);
            float outer=1,inner=1;
            GameMain.World.RayCast((fixture,point,normal,fraction)=>{
                if(fixture.Body==plate.body.FarseerBody)outer=Math.Min(outer,fraction);
                if(fixture.Body==head.body.FarseerBody)inner=Math.Min(inner,fraction);
                return 1f;
            },start,origin,Category.Cat2);
            if(!(outer<inner && inner<1))throw new InvalidOperationException($"Crown contact angle={degrees} plate={outer} head={inner}");
            float Hit(Limb limb,float contact)
            {
                var result=limb.AddDamage(Vector2.Lerp(start,origin,contact),new[]{wound.Instantiate(10)},playSound:false);
                return pet.CharacterHealth.GetDamageAfterResistances(result,limb.type);
            }
            float protectedDamage=Hit(plate,outer),bareDamage=Hit(head,inner);
            if(Math.Abs(protectedDamage-1)>.0001f || Math.Abs(bareDamage-15)>.0001f)
                throw new InvalidOperationException($"Crown multipliers {protectedDamage} vs {bareDamage}");
            log.Add($"PASS crown: angle={degrees} center normal first=HeadArmor input=10 penetration=0 armor={protectedDamage:F2} head={bareDamage:F2}");
        }
        // Read the game's default damage components. Use only the two wound types,
        // no attacker bonuses, stun, time integration or actual health mutation.
        var items=XElement.Load(Path.Combine(game,"Content","Items","Weapons","weapons.xml"));
        XElement ItemXml(string id)=>items.Elements().Single(e=>(string)e.Attribute("identifier")==id);
        var attack=ItemXml("smground").Element("Projectile").Element("Attack");
        var raw=(float)attack.Attribute("severlimbsprobability");
        float penetration=(float)ItemXml("smg").Element("RangedWeapon").Attribute("penetration")+
            ((float?)attack.Attribute("penetration")??0);
        var bleed=Wound(xml.Elements().Single(e=>(string)e.Attribute("identifier")=="bleeding"));
        float Strength(string id)=>(float)attack.Elements("Affliction").Single(e=>(string)e.Attribute("identifier")==id).Attribute("strength");
        int Trial(Limb part,float expected,float blood)
        {
            var result=part.AddDamage(part.SimPosition+Vector2.UnitX,new[]{wound.Instantiate(Strength("gunshotwound")),
                bleed.Instantiate(Strength("bleeding"))},false,penetration:penetration);
            float gunshot=result.Afflictions.Single(a=>a.Identifier=="gunshotwound").Strength;
            float bleeding=result.Afflictions.Single(a=>a.Identifier=="bleeding").Strength;
            if(Math.Abs(gunshot-expected)>.0001f || Math.Abs(bleeding-blood)>.0001f)
                throw new InvalidOperationException($"Unexpected {part.Name} {gunshot} {bleeding}");
            Rand.SetLocalRandom(759034);rolls[crown]=0;
            for(int i=0;i<4096;i++)pet.TrySeverLimbJointsByDamage(part,raw,result,true);
            log.Add($"PASS game XML: {part.Name} penetration={penetration} gunshotwound={gunshot} bleeding={bleeding} shell rolls={rolls[crown]}/4096");
            return rolls[crown];
        }
        int direct=Trial(plate,2.9375f,1.875f),indirect=Trial(head,18.75f,18.75f);
        if(direct<16 || direct>70 || (archived ? indirect<300 || indirect>520 : indirect!=direct))
            throw new InvalidOperationException($"Joint regression direct={direct} indirect={indirect} archived={archived}");
    }

    // Only intercept the final unlink. Count native decisions on the same graph each trial.
    static readonly Dictionary<LimbJoint,int> rolls=new();
    static bool CountSever(LimbJoint limbJoint) { rolls[limbJoint]++;return false; }

    public static string[] CheckShell(Assembly release,string game,bool archived)
    {
        if(Character.CharacterList.Count!=0 || GameMain.GameSession!=null)throw new InvalidOperationException("Offline only");
        var contract=release.GetType("PetraptorCrew.Ptc",true);
        var combat=release.GetType("PetraptorCrew.Combat",true);
        var records=(System.Collections.IDictionary)Field(contract,"Partners").GetValue(null);
        var h=new Harmony("ptc.isolated.shell");
        var prev=Rand.GetRNG(Rand.RandSync.Unsynced);
        var log=new List<string>();
        try
        {
            var rag=XElement.Load(Path.Combine(game,"Content","Characters","Mudraptor","Ragdolls","MudraptorDefaultRagdoll.xml"));
            var session=Empty<GameSession>();session.CrewManager=Empty<CrewManager>();
            session.GameMode=(GameMode)Empty(typeof(Character).Assembly.GetType("Barotrauma.SinglePlayerCampaign",true));
            GameMain.GameSession=session;
            var veteran=XElement.Load(Path.Combine(game,"Content","Characters","Variants","Mudraptor_veteran","Mudraptor_veteran.xml"));
            float size=(float)veteran.Element("ragdoll").Attribute("scalemultiplier");
            pet=Model(true,0,rag,size);
            Set(pet.Params,"SpeciesName","ptc_veteran".ToIdentifier());
            Set(pet.Params,"Health",Empty<CharacterParams.HealthParams>());
            Set(session.CrewManager,"characters",new List<Character>{pet});
            Set(pet,"info",Empty<CharacterInfo>());Init(pet.Info,"UnlockedTalents");
            var partner=Activator.CreateInstance(release.GetType("PetraptorCrew.Partner",true),true);
            Set(partner,"Stage",4);records.Clear();records.Add(pet,partner);
            var anim=pet.AnimController;var parts=anim.Limbs.ToDictionary(l=>l.Params.ID);
            Set(anim.RagdollParams,"MainLimb",LimbType.Torso);
            foreach(var node in rag.Elements("limb"))
            {
                var part=parts[(int)node.Attribute("id")];Init(part,"connectedJoints");
                Set(part.Params,"CanBeSeveredAlive",(bool)node.Attribute("canbeseveredalive"));
                Set(part.Params,"MinSeveranceDamage",(float)node.Attribute("minseverancedamage"));
            }
            var all=rag.Elements("joint").Select(node=>{
                var joint=Empty<LimbJoint>();var jp=Empty<RagdollParams.JointParams>();
                Set(jp,"CanBeSevered",(bool?)node.Attribute("canbesevered")??true);
                Set(jp,"CanBeSeveredAlive",(bool?)node.Attribute("canbeseveredalive")??true);
                Set(jp,"SeveranceProbabilityModifier",(float?)node.Attribute("severanceprobabilitymodifier")??0f);
                Set(joint,"Params",jp);Set(joint,"ragdoll",anim);
                foreach(var end in new[]{("limb1","LimbA"),("limb2","LimbB")}){
                    var part=parts[(int)node.Attribute(end.Item1)];Set(joint,end.Item2,part);
                    ((List<LimbJoint>)Field(typeof(Limb),"connectedJoints").GetValue(part)).Add(joint);
                }
                return joint;
            }).ToArray();
            var crown=all.Single(j=>j.LimbB.Name=="HeadArmor");var head=crown.LimbA;
            var jaw=all.Single(j=>j.LimbB.type==LimbType.Jaw);
            var neck=all.Single(j=>j.LimbA==head && j.LimbB.Name=="Chest");
            if(all[24]!=crown || head.type!=LimbType.Head || head.Params.ID!=0 || anim.MainLimb.type!=LimbType.Torso)
                throw new InvalidDataException("Unexpected head graph");
            var armor=EquipPlate(pet);
            Stub(h,typeof(Ragdoll),"SeverLimbJoint",nameof(CountSever));
            AccessTools.DeclaredMethod(combat,"Install").Invoke(null,new object[]{h});
            const int trials=4096;
            (int shell,int jaw,int neck) Sample(Limb target,float raw,float damage,bool causedByDamage=true)
            {
                Rand.SetLocalRandom(759034);foreach(var j in all)rolls[j]=0;
                for(int i=0;i<trials;i++)pet.TrySeverLimbJoints(target,raw,damage,true,causedByDamage);
                return (rolls[crown],rolls[jaw],rolls[neck]);
            }
            var g1="ptc_g1".ToIdentifier();
            var plain=Sample(head,1,20);
            pet.Info.UnlockedTalents.Add(g1);
            var talentOnly=Sample(head,1,20);
            pet.Info.UnlockedTalents.Remove(g1);Set(armor,"condition",100f);
            var plateOnly=Sample(head,1,20);
            pet.Info.UnlockedTalents.Add(g1);
            var direct=Sample(crown.LimbB,1,2);
            var indirect=Sample(head,1,20);
            string note=$"n={trials} unprotected={plain} direct={direct.shell} indirect={indirect} (shell,jaw,neck)";
            if(plain.shell!=trials || direct.shell<300 || direct.shell>520 || indirect.shell!=(archived?plain.shell:direct.shell) ||
                indirect.jaw!=plain.jaw || indirect.neck!=plain.neck || plain.jaw==0 || plain.neck==0)
                throw new InvalidOperationException("Head joint protection failed: "+note);
            log.Add((archived?"PASS reproduced old shell bypass: ":"PASS shell: ")+note);
            CrownContact(rag,size,head,crown,game,log,archived);
            if(!archived)
            {
                if(talentOnly.shell<1800 || talentOnly.shell>2300 || plateOnly.shell<650 || plateOnly.shell>980 ||
                    talentOnly.jaw!=plain.jaw || plateOnly.jaw!=plain.jaw || talentOnly.neck!=plain.neck || plateOnly.neck!=plain.neck)
                    throw new InvalidOperationException($"Individual protection: G1={talentOnly}, plate={plateOnly}");
                log.Add($"PASS shell: armor slot 6 only={plateOnly.shell} G1 only (broken item)={talentOnly.shell}");
                if(Sample(head,1,15.9f).shell!=0 || Sample(crown.LimbB,1,.79f).shell!=0 || Sample(head,1,20,false).shell!=trials)
                    throw new InvalidOperationException("Native damage gates or scripted detachment changed");
                var high=Sample(head,7.5f,20);
                if(high.shell<2900 || high.shell>3250 || high.shell!=Sample(crown.LimbB,7.5f,2).shell)
                    throw new InvalidOperationException("Raw joint multiplier clamped");
                Set(pet,"isDead",true);
                if(Sample(crown.LimbB,1,2).shell!=trials)throw new InvalidOperationException("Dead joint changed");
                Set(pet,"isDead",false);
                records.Clear();
                if(Sample(head,1,20)!=plain)throw new InvalidOperationException("Unmanaged head graph changed");
                log.Add($"PASS shell: original damage thresholds, scripted, dead and unmanaged unchanged, raw 7.5 = {high.shell}/{trials}");
            }
            log.Add("OFFLINE ONLY. XML head and armor with fixed transforms, synthetic inventory and character, final unlink intercepted.");
        }
        finally
        {
            h.UnpatchSelf();Field(typeof(Rand),"localRandom").SetValue(null,prev);
            records.Clear();rolls.Clear();GameMain.GameSession=null;Character.CharacterList.Clear();
        }
        return log.ToArray();
    }
}
