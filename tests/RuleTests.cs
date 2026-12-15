using System;
using System.Linq;
using System.Collections.Generic;
using System.Xml.Linq;
using static PetraptorCrew.CombatRules;
using static PetraptorCrew.TetherRules;
using static PetraptorCrew.GearMovement;
using Barotrauma;
namespace PetraptorCrew;
public static class RuleTests
{
    static readonly List<string> log = new();
    static void Assert(bool ok,string test) {if(!ok)throw new Exception(test);log.Add("PASS "+test);}
    static void Near(float value,float expected,string test)=>Assert(Math.Abs(value-expected)<0.0001f,test+" = "+value);
    public static string[] Run(){
        log.Clear();
        Near(Threshold(100,false),-100,"ordinary min");Near(Threshold(100+MaxBonus(true,true),true),-700,"last stand");
        Near(Outgoing(Wound.Bite,true,true,true),1.65f,"additive outgoing");Near(Outgoing(Wound.Gun,true,false,true),1.15f,"no fang on gun");
        Near(Physical(true),.85f,"g3 only");Near(Physical(false),1,"no armor resistance");
        Near(ShellChance(7.5f,true,true),.75f,"unsaturated severance");
        foreach(var (lvl,stage) in new[]{(0,0),(1,0),(2,1),(3,1),(4,2),(7,2),(8,3),(11,3),(12,4),(70,4)})Assert(Ptc.StageFor(lvl)==stage,"level "+lvl);
        Near(Cooldown(1,true,5),.64f,"bite cooldown");Near(Cooldown(3,true,12),1.92f,"cap at five");
        Near(HealStrength(100,50,8.75f),17.5f,"scaled vitality budget");Near(HealStrength(3,1,4),3,"no overheal");
        Assert(Classify("radiationsickness")==Wound.Other && Classify("internaldamage")==Wound.Other,"unrelated wounds");
        Assert(!Edible(Wound.Gun)&&!Edible(Wound.Deep)&&Edible(Wound.Organ)&&Edible(Wound.Bleed)&&!Trauma(Wound.Organ)&&Trauma(Wound.Gun),"separate healing lists");
        Near(Factor(false,true,false,false,true,false),1,"E1 land unchanged");
        Near(Factor(true,false,false,false,true,false),1.2f,"E1 swim");
        Near(Factor(true,true,true,true,true,true),1.55f,"additive swim bonuses");
        Near(Target(1),2,"min length");Near(Target(10),8,"max length");Near(Target(3.26f),3.5f,"snap to half");Near(ReadLength("NaN"),8,"bad save length");
        float paid=8;for(int i=0;i<180;i++)paid=Reel(paid,2,1f/60,false,true);Near(paid,2,"three second reel");Near(Reel(8,2,.5f,true,true),8,"blocked reel");Near(Reel(4,8,.5f,true,true),5,"release blocked cable");
        Near(Pull(0,20,5,500,12,.02f),0,"slack");Near(Pull(8,9,2000,2000,9000,1),1800,"peak force");Near(Burden(1,20,50,true,true),Burden(1,20,50,true,false)*.5f,"rescue burden");
        Assert(Decide(true,false,true,false,true,false)==Transfer.Direct && Decide(true,false,true,true,true,false)==Transfer.Reject && Decide(true,false,true,false,true,true)==Transfer.Recall && Decide(false,true,true,false,true,false)==Transfer.Reject,"handoff, occupied, nested and nonhuman");
        int issues=0;for(int i=0;i<16;i++)if(CanIssue((i&1)!=0,(i&2)!=0,(i&4)!=0,(i&8)!=0))issues++; Assert(issues==1 && CanIssue(true,false,false,false),"controller mint gate: all 16 states");
        var source=new Partner{FollowId=Guid.NewGuid().ToString("N"),Order="follow",Stance="aggressive",RoarLeft=21.125f,Combo=3,ComboLeft=7.5f,ConfirmedHits=42,MigratedPet=true};
        var pair=new XElement("line",new XAttribute("pet",source.Id),new XAttribute("holder",source.FollowId),new XAttribute("gear",Guid.NewGuid().ToString("N")),new XAttribute("unit",Guid.NewGuid().ToString("N")));
        var rig=new XElement("tether",pair);var members=new[]{source.Id,source.FollowId};
        Assert(SpawnBinding.FindHolder(rig,source.Id,members)==1,"paired spawn uses the later holder waypoint");
        Assert(SpawnBinding.FindHolder(rig,source.Id,members.Reverse().ToArray())==0,"paired spawn uses the earlier holder waypoint");
        Assert(SpawnBinding.FindHolder(rig,source.Id,new[]{source.Id})<0,"missing holder retains default spawn");
        Assert(SpawnBinding.FindHolder(rig,source.Id,members.Append(source.FollowId).ToArray())<0,"ambiguous holder retains default spawn");
        Assert(SpawnBinding.FindHolder(new XElement("tether",pair,pair),source.Id,members)<0,"duplicate saved pair cannot redirect spawn");
        var brokenPair=new XElement(pair);brokenPair.SetAttributeValue("unit","invalid");
        Assert(SpawnBinding.FindHolder(new XElement("tether",brokenPair),source.Id,members)<0,"malformed unit retains default spawn");
        source.Senses=true; source.Homing=false;source.Recovery=.375f;source.RamRecovery=1.25f;
        var first=MemberSchema.Write(source,true);var reloaded=MemberSchema.Read(XElement.Parse(first.ToString()));var second=MemberSchema.Write(reloaded,true);
        Assert(XNode.DeepEquals(first,second) && source.Id==reloaded.Id && source.FollowId==reloaded.FollowId,"two save cycles retain stable ids, stance and cooldowns");
        Assert(reloaded.Recovery==.375f && reloaded.RamRecovery==1.25f,"independent bite and ram clocks survive reload");
        var oldClocks=new XElement(first);oldClocks.Attribute("ramRecovery").Remove();
        Assert(MemberSchema.Read(oldClocks).RamRecovery==.375f,"legacy shared clock cannot be reset by loading");
        oldClocks.SetAttributeValue("ramRecovery",0);
        Assert(!MemberSchema.Read(oldClocks).Recovering(true) && MemberSchema.Read(oldClocks).Recovering(false),"ready ram stays ready during bite recovery");
        Assert(reloaded.ConfirmedHits==42 && reloaded.MigratedPet,"migration marker and hit counter");
        Assert(reloaded.Senses && !reloaded.Homing && (int)second.Attribute("nomad")==2,"individual sense flags and version");
        foreach(string durable in new[]{"follow","guard","patrol","return","stay","roam","goto"})
        foreach(string order in new[]{durable,"attack","avoid","eat","breach"})
        {
            var pending=new XElement(first);pending.SetAttributeValue("previous",durable);pending.SetAttributeValue("order",order);
            var result=MemberSchema.Read(pending);
            Assert(result.Order==durable && result.Stance==source.Stance && result.FollowId==source.FollowId,
                $"restore {durable} from {order} without stance change");
        }
        foreach(string invalidLeader in new[]{"",Guid.Empty.ToString("N"),source.Id,"malformed"})
        {
            var pending=new XElement(first);pending.SetAttributeValue("order","eat");pending.SetAttributeValue("previous","guard");pending.SetAttributeValue("follow",invalidLeader);
            var result=MemberSchema.Read(pending);
            Assert(result.Order=="return" && result.FollowId=="","missing or invalid guard target cannot be rebound");
        }
        var stale=new XElement(first);stale.SetAttributeValue("listening",false);stale.SetAttributeValue("feeding",true);stale.SetAttributeValue("feigning",true);
        var clean=MemberSchema.Read(stale);var stored=MemberSchema.Write(clean,true);
        Assert(clean.Senses && !clean.Homing && !clean.Feeding && !clean.Feigning && clean.FeignSeconds==0 &&
            stored.Attribute("listening")==null && stored.Attribute("feeding")==null && stored.Attribute("feigning")==null,
            "no stale mouth, feign, or hearing switch on reload");
        var talents=Enumerable.Range(1,6).Select(i=>("ptc_e"+i).ToIdentifier()).ToHashSet();
        var oldTalents=talents.ToArray();var refundable=new HashSet<Identifier>{"ptc_e3".ToIdentifier()};
        for(int pass=0;pass<2;pass++)MemberSchema.MigrateNomad(first,talents,refundable);
        Assert(talents.SetEquals(oldTalents) && refundable.SetEquals(new[]{"ptc_e3".ToIdentifier()}),"e3 keeps its unlock and refund eligibility over two loads");
        var ids=XElement.Load("Content/Talents.xml").Elements("Talent").Select(t=>t.Attribute("identifier").Value.ToIdentifier()).ToHashSet();
        var fixedSlots=ids.Where(t=>!t.Value.StartsWith("ptc_e",StringComparison.Ordinal)).ToHashSet();
        Assert(ids.Count==24 && fixedSlots.Count==18 && talents.IsSubsetOf(ids),"24 stable unlock identifiers, 18 outside Nomad");
        // Each old slot is absent, permanent, or refundable. Preserve refund ownership when compacting gaps.
        int migrationCount=0;
        foreach(int pattern in Enumerable.Range(0,729))
        {
            int remaining=pattern, next=1;
            var owned=fixedSlots.ToHashSet();var expectedSlots=fixedSlots.ToHashSet();
            var refunds=new HashSet<Identifier>{"ptc_g2".ToIdentifier()};var expectedRefunds=refunds.ToHashSet();
            for(int tier=1;tier<=6;tier++,remaining/=3)
            {
                if(remaining%3==0)continue;
                var id=("ptc_e"+tier).ToIdentifier();var mapped=("ptc_e"+next++).ToIdentifier();
                owned.Add(id);expectedSlots.Add(mapped);
                if(remaining%3==2){refunds.Add(id);expectedRefunds.Add(mapped);}
            }
            var old=new XElement("ptcMember");
            MemberSchema.MigrateNomad(old,owned,refunds);
            MemberSchema.MigrateNomad(old,owned,refunds);
            MemberSchema.MigrateNomad(first,owned,refunds);
            if(!owned.SetEquals(expectedSlots)||!refunds.SetEquals(expectedRefunds))throw new Exception("Migration mismatch "+pattern);
            migrationCount++;
        }
        Assert(migrationCount==729,"all 729 legacy slot and refund patterns survive repeated migration");
        var invalidVersion=new XElement(first);invalidVersion.SetAttributeValue("nomad",3);
        bool futureBlocked=false;
        try{MemberSchema.MigrateNomad(invalidVersion,talents,refundable);}catch(FormatException){futureBlocked=true;}
        Assert(futureBlocked && talents.SetEquals(oldTalents) && refundable.SetEquals(new[]{"ptc_e3".ToIdentifier()}),"future talent schema refused before mutation");
        var legacy=XElement.Parse("<ptc schema_version='0'><actions roar_key='J'/></ptc>");
        var upgraded=MemberSchema.ReadCampaign(legacy);
        Assert((int)legacy.Attribute("schema_version")==0 && (int)upgraded.Attribute("schema_version")==3 && XNode.DeepEquals(upgraded,MemberSchema.ReadCampaign(upgraded)),"schema upgrade detached and idempotent");
        var bad=new XElement(upgraded);bad.SetAttributeValue("schema_version",4);bool versionBlocked=false;
        try{MemberSchema.ReadCampaign(bad);}catch(InvalidOperationException){versionBlocked=true;}Assert(versionBlocked,"unknown version refused");
        foreach(string invalidCampaign in new[]{"broken",Guid.Empty.ToString("N")})
        {
            var fault=new XElement(upgraded);fault.SetAttributeValue("campaign",invalidCampaign);
            var untouched=new XElement(fault);bool refused=false;
            try{MemberSchema.ReadCampaign(fault);}catch(FormatException){refused=true;}
            Assert(refused && XNode.DeepEquals(untouched,fault),"corrupt campaign ID rejected without mutation: "+(invalidCampaign=="broken"?"invalid":"empty"));
        }
        Assert(CheckIds(source.Id,source.FollowId,source.Id,source.FollowId,true,false)==Binding.Wait &&
            CheckIds(source.Id,source.FollowId,source.Id,source.Id,true,true)==Binding.Reject &&
            CheckIds(source.Id,source.FollowId,source.Id,source.FollowId,true,true)==Binding.Bind,"delayed and stale tether ownership are distinct");
        var invalid=new XElement(first);invalid.SetAttributeValue("follow",source.Id);invalid.SetAttributeValue("stance","bogus");var fixedOrder=MemberSchema.Read(invalid);
        Assert(fixedOrder.Order=="return" && fixedOrder.Stance=="defensive" && fixedOrder.FollowId=="","self reference and invalid stance fallback");
        first.SetAttributeValue("comboLeft",0);first.SetAttributeValue("roar","NaN");var sanitized=MemberSchema.Read(first);Assert(sanitized.Combo==0&&sanitized.RoarLeft==0,"invalid timer safety");
        first.SetAttributeValue("id","broken");bool rejected=false;try{MemberSchema.Read(first);}catch(FormatException){rejected=true;}Assert(rejected,"invalid id refuses rebind");
        int xp=Enumerable.Range(0,24).Sum(CharacterInfo.ExperienceRequiredPerLevel);Assert(xp==148800,"installed game CharacterInfo XP for 24 points: "+xp);
        Assert(!XElement.Load("Content/Acquisition.xml").Descendants("Price").Any(),"no direct egg sale");
        log.Add("TOTAL "+log.Count+" passed. No GUI, saved campaign or physics engine was run by this suite.");return log.ToArray();
    }
}
