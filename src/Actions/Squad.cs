using System;
using System.Linq;
using System.Collections.Generic;
using System.Xml.Linq;
using Barotrauma;
using Microsoft.Xna.Framework;
using static PetraptorCrew.Ptc;
namespace PetraptorCrew;
internal static partial class Actions
{
    private static GUIButton group,scope,journal;
    private static GUITextBlock detail;
    private static bool squadMode;
    private static int memorial=-1;
    private static IEnumerable<XElement> Memories()=>Ptc.Store.Element("memorial")?.Elements("lost") ?? Enumerable.Empty<XElement>();
    private static IEnumerable<Character> SelectedSquad()
    {
        int n=Get(subject)?.Squad??0;
        if(!squadMode || n==0){if(Selectable(subject))yield return subject;yield break;}
        foreach(var c in All)if(Selectable(c) && Get(c).Squad==n)yield return c;
    }
    private static void DispatchStance(string stance){foreach(var c in SelectedSquad())SetStance(c,stance);}
    private static void DispatchOrder(string order,Character target=null,Vector2? point=null)
    {
        foreach(var c in SelectedSquad())
        {
            if(order=="follow" && c==target)continue;
            if(order=="rally" || order=="retreat")
            {
                var anchor=order=="rally"?viewer:candidate;
                if(order=="retreat" && (!ValidLeader(c,anchor) || anchor==c))Issue(c,"return");
                else if(c!=anchor)Issue(c,"goto",point:Formation(c,anchor.WorldPosition,anchor.Submarine,80));
                if(order=="retreat") State(c).Withdrawing = true;
                if(Able(c))Calls.Emit(c,order);
            }
            else if(order=="goto" && point.HasValue)Issue(c,order,point:Formation(c,point.Value,Hull.FindHull(point.Value)?.Submarine,72));
            else Issue(c,order,target,point);
        }
    }
    private static Vector2 Formation(Character c,Vector2 center,Submarine sub,float spacing)
    {
        var p=Get(c);if(p.Squad==0)return center;
        int rank=0,count=0;
        foreach(var other in All)if(Alive(other) && Get(other).Squad==p.Squad)
        {if(string.CompareOrdinal(Get(other).Id,p.Id)<0)rank++;count++;}
        if(count<2)return center;
        var slot=center+new Vector2((rank%2==0?1:-1)*(1+rank/2)*spacing,c.AnimController.InWater?((rank%3)-1)*spacing*.5f:0);
        if(Hull.FindHull(slot)!=Hull.FindHull(center))return center;
        var offset=sub?.Position??Vector2.Zero;
        return Submarine.CheckVisibility(FarseerPhysics.ConvertUnits.ToSimUnits(center-offset),FarseerPhysics.ConvertUnits.ToSimUnits(slot-offset))==null?slot:center;
    }
    private static string GrowthName(int stage)=>stage switch{0=>L("ptc.ui.juvenile", "Juvenile"),1=>L("ptc.ui.subadult", "Subadult"),2=>L("ptc.ui.adult", "Adult"),3=>L("ptc.ui.prime", "Prime"),_=>L("ptc.ui.veteran", "Veteran")};
    private static void RefreshSquad(Partner current)
    {
        group.Text=current.Squad==0?L("ptc.ui.solo", "Solo"):L("ptc.ui.pack_number", "Pack ")+current.Squad;
        scope.Enabled=current.Squad>0;scope.Selected=scope.Enabled && squadMode;
        scope.Text=scope.Selected?L("ptc.ui.all", "All ×")+SelectedSquad().Count():L("ptc.ui.single", "Single");
        RefreshRecord(current);
    }
    private static void RefreshRecord(Partner current)
    {
        var entry=memorial<0?null:Memories().ElementAtOrDefault(memorial);
        if (current==null && entry==null) { memorial=0; entry=Memories().FirstOrDefault(); if(entry==null)return; }
        var p=entry==null?current:MemberSchema.Read(entry);
        string name=entry==null?subject.Name:L("ptc.ui.in_memory", "In memory · ")+(string)entry.Attribute("name");
        string stage=GrowthName(p.Stage)+(p.Stage!=p.TargetStage?" → "+GrowthName(p.TargetStage):"");
        string origin=p.Origin switch
        {
            "legacy"=>L("ptc.ui.transferred", "Transferred"),
            "UFO"=>L("ptc.ui.gift", "Gift"),
            "egg"=>L("ptc.ui.hatched", "Hatched"),
            _=>L("ptc.ui.recruited", "Recruited")
        };
        journal.Text=$"{name}  ·  Lv.{p.Level}  {stage}  ·  {p.Joined}  ·  {origin}  ›";
        detail.Text= string.Format(L("ptc.ui.service", "Service {0:0.0} h    Trips {1}    Kills {2}    Rescues {3}    Sites {4}"), p.Service/3600, p.Voyages, p.Kills, p.Rescues, p.Discoveries);
        detail.ToolTip=string.Join("\n",p.History.Split(',',StringSplitOptions.RemoveEmptyEntries).Select(item=>
        {
            var at=item.Split(':');
            if(at.Length!=2 || !int.TryParse(at[0],out var voyage) || !int.TryParse(at[1],out var value) || value<0 || value>4)return "";
            return (voyage==0?L("ptc.ui.joined", "Joined"):string.Format(L("ptc.ui.settlement", "Settlement {0}"), voyage))+" · "+GrowthName(value);
        }));
    }
}

