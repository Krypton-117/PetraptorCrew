using System;
using System.Xml.Linq;
using System.Collections.Generic;
using Barotrauma;
using Microsoft.Xna.Framework;
namespace PetraptorCrew;
internal static class MemberSchema
{
    // Validate a detached copy. An unsupported or corrupt file must never be silently upgraded.
    internal static XElement ReadCampaign(XElement source)
    {
        var copy=source==null?new XElement("ptc"):new XElement(source);
        int schema=(int?)copy.Attribute("schema_version")??0;
        if(schema<0 || schema>3)throw new InvalidOperationException("存档格式不匹配，请恢复对应版本。 / Unsupported campaign schema.");
        if(copy.Attribute("campaign")==null)copy.SetAttributeValue("campaign",Guid.NewGuid().ToString("N"));
        if(!Guid.TryParse((string)copy.Attribute("campaign"),out var id) || id==Guid.Empty)
            throw new FormatException("战役标识损坏，请使用备份。 / Invalid campaign ID.");
        copy.SetAttributeValue("campaign",id.ToString("N"));
        copy.SetAttributeValue("schema_version",3);
        return copy;
    }
    // The old linear tree used the same six slot identifiers. Only non-prefix legacy
    // records need a rewrite. Never grant points or replay a talent's unlock effects.
    internal static void MigrateNomad(XElement x, HashSet<Identifier> known, HashSet<Identifier> resettable)
    {
        int version=(int?)x.Attribute("nomad")??1;
        if(version<1 || version>2)throw new FormatException("Unsupported Nomad record");
        if(version==2)return;
        int next=1;
        for(int tier=1;tier<=6;tier++)
        {
            var old=("ptc_e"+tier).ToIdentifier();
            if(!known.Contains(old))continue;
            var id=("ptc_e"+next++).ToIdentifier();
            if(id==old)continue;
            known.Remove(old); known.Add(id);
            if(resettable.Remove(old))resettable.Add(id);
        }
    }
    static string Durable(string order)=>order is "stay" or "return" or "roam" or "goto" or "follow" or "guard" or "patrol"?order:"stay";
    internal static Partner Read(XElement x)
    {
        if(!Guid.TryParse((string)x.Attribute("id"),out var id) || id==Guid.Empty)throw new FormatException("Invalid ptcMember.id");
        float Number(string attr,float max){float value=(float?)x.Attribute(attr)??0;return float.IsFinite(value)?Math.Clamp(value,0,max):0;}
        float Coord(string attr){float v=(float?)x.Attribute(attr)??0;return float.IsFinite(v)?v:0;}
        string follow=(string)x.Attribute("follow")??"";
        var p=new Partner{Id=id.ToString("N"),FollowId=Guid.TryParse(follow,out var target)?target.ToString("N"):"",Order=(string)x.Attribute("order")??"stay",Stance=(string)x.Attribute("stance")??"defensive",Previous=(string)x.Attribute("previous")??"stay",Destination=new Vector2(Coord("x"),Coord("y")),RoarLeft=Number("roar",45),Combo=(int)Number("combo",5),ComboLeft=Number("comboLeft",15)};
        if(p.ComboLeft==0)p.Combo=0;
        p.ConfirmedHits=Math.Max(0,(int?)x.Attribute("confirmed_hits")??0);
        p.MigratedPet=(bool?)x.Attribute("migrated_pet")??false;
        p.Senses=(bool?)x.Attribute("senses")??false;
        p.Homing=(bool?)x.Attribute("homing")??false;
        if(x.Element("biology") is XElement b)
        {
            int N(string k,int max=int.MaxValue)=>Math.Clamp((int?)b.Attribute(k)??0,0,max);
            p.Stage=N("stage",4);p.TargetStage=N("target",4);p.Level=N("level");p.LastSettlement=N("settled");
            p.Gene=N("gene");p.Molt=N("molt",4);p.Squad=N("squad",3);
            p.Origin=(string)b.Attribute("origin")??"legacy";p.Joined=(string)b.Attribute("joined")??"";
            p.History=(string)b.Attribute("history")??"";p.Locations=(string)b.Attribute("locations")??"";
            p.Voyages=N("voyages");p.Kills=N("kills");p.Rescues=N("rescues");p.Discoveries=N("explored");
            p.Service=Number("service",1e9f);p.Recovery=Number("recovery",60);
            // Pre-1.2.4 saves had one clock. Honor its remaining time once for both actions.
            p.RamRecovery=x.Attribute("ramRecovery")==null?p.Recovery:Number("ramRecovery",60);
        }
        else p.Origin="legacy";
        p.Previous=Durable(p.Previous);
        p.Order=p.Order is "attack" or "breach" or "eat" or "avoid"?p.Previous:Durable(p.Order);
        if((p.Order is "follow" or "guard") && (p.FollowId=="" || p.FollowId==p.Id || p.FollowId==Guid.Empty.ToString("N"))) {p.Order="return";p.FollowId="";}
        if(p.Stance is not ("aggressive" or "defensive" or "passive"))p.Stance="defensive";
        return p;
    }
    internal static XElement Write(Partner p,bool dragon)
    {
        var x=new XElement("ptcMember",new XAttribute("id",p.Id));
        if(dragon)x.Add(new XAttribute("nomad",2),new XAttribute("senses",p.Senses),new XAttribute("homing",p.Homing),new XAttribute("species",Ptc.Species),new XAttribute("migrated_pet",p.MigratedPet),new XAttribute("confirmed_hits",p.ConfirmedHits),new XAttribute("order",p.Order),new XAttribute("stance",p.Stance),new XAttribute("previous",p.Previous),new XAttribute("follow",p.FollowId??""),new XAttribute("roar",p.RoarLeft),new XAttribute("combo",p.Combo),new XAttribute("comboLeft",p.ComboLeft),new XAttribute("x",p.Destination.X),new XAttribute("y",p.Destination.Y));
        if(dragon)
        {
            x.SetAttributeValue("service",p.Service);x.SetAttributeValue("recovery",p.Recovery);
            x.SetAttributeValue("ramRecovery",p.RamRecovery);
            x.Add(new XElement("biology",new XAttribute("stage",p.Stage),new XAttribute("target",p.TargetStage),
                new XAttribute("level",p.Level),new XAttribute("settled",p.LastSettlement),new XAttribute("gene",p.Gene),
                new XAttribute("molt",p.Molt),new XAttribute("squad",p.Squad),new XAttribute("origin",p.Origin),
                new XAttribute("joined",p.Joined),new XAttribute("history",p.History),new XAttribute("locations",p.Locations),
                new XAttribute("voyages",p.Voyages),new XAttribute("kills",p.Kills),new XAttribute("rescues",p.Rescues),new XAttribute("explored",p.Discoveries)));
        }
        return x;
    }
}
