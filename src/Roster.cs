using System;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Collections.Generic;
using HarmonyLib;
using Barotrauma;
namespace PetraptorCrew;
internal static class Roster
{
    private static MethodInfo exit;
    private static bool proceeding;
    private static GUIMessageBox warning;
    private static readonly HashSet<Character> abandoned=new();
    internal static void Install(Harmony h)
    {
        var hr=AccessTools.TypeByName("Barotrauma.HRManagerUI");
        var get=AccessTools.Method(typeof(CrewManager),nameof(CrewManager.GetCharacterInfos));
        foreach(var owner in hr.GetNestedTypes(BindingFlags.NonPublic|BindingFlags.Public).Append(hr))
        foreach(var m in AccessTools.GetDeclaredMethods(owner))
        {
            if(m.GetMethodBody()==null || m.ContainsGenericParameters)continue;
            var cil=PatchProcessor.GetOriginalInstructions(m);
            if(cil.Any(i=>i.Calls(get)) && cil.Any(i=>i.LoadsConstant(16)))h.Patch(m,transpiler:new HarmonyMethod(typeof(Roster),nameof(CountHumans)));
        }
        exit=AccessTools.Method(AccessTools.TypeByName("Barotrauma.SinglePlayerCampaign"),"TryEndRound");
        h.Patch(exit,prefix:new HarmonyMethod(typeof(Roster),nameof(Confirm)));
        h.Patch(AccessTools.Method(typeof(GameSession),nameof(GameSession.EndRound)),prefix:new HarmonyMethod(typeof(Roster),nameof(Departure)));
    }
    private static IEnumerable<CodeInstruction> CountHumans(IEnumerable<CodeInstruction> input)
    {
        var lines=input.ToArray();
        var infos=AccessTools.Method(typeof(CrewManager),nameof(CrewManager.GetCharacterInfos));
        for(int i=0;i<lines.Length;i++)
        {
            if(i>0 && lines[i-1].Calls(infos) && lines[i].operand is MethodInfo count && count.DeclaringType==typeof(Enumerable) && count.Name=="Count" && count.GetParameters().Length==1)
                lines[i].operand=AccessTools.Method(typeof(Roster),nameof(HiringCount));
            yield return lines[i];
        }
    }
    private static int HiringCount(IEnumerable<CharacterInfo> crew)=>Ptc.Active?crew.Count(i=>!Ptc.DragonJob(i)):crew.Count();
    internal static void Initialize(){abandoned.Clear();proceeding=false;}
    private static bool Aboard(Character c,Submarine home)=>c.Submarine!=null && (c.Submarine==home || home.DockedTo.Contains(c.Submarine) && c.Submarine.Info.IsPlayer);
    private static bool Confirm(CampaignMode __instance,ref bool __result)
    {
        if(!Ptc.Active||proceeding||!Ptc.All.Any())return true;
        if(__instance.GetAvailableTransition(out var next,out var sub)==CampaignMode.TransitionType.None || sub==null || next==null)return true;
        var away=Ptc.All.Where(c=>!c.Removed&&!c.IsDead&&Ptc.Crew(c)&&!Aboard(c,sub)).ToList();
        if(away.Count==0)return true;
        __result=false;
        if(warning!=null)return false;
        var message=Ptc.L("ptc.ui.leave_warning", "These companions are still outside. Leaving them behind permanently removes them and their cargo from the crew.");
        var box=warning=new GUIMessageBox(Ptc.L("ptc.ui.away", "Companions away"),message+"\n"+string.Join(", ",away.Select(c=>c.Name)),new LocalizedString[]{Ptc.L("ptc.ui.recall", "Recall"),Ptc.L("ptc.ui.wait", "Wait"),Ptc.L("ptc.ui.leave", "Leave behind")});
        bool Close(){box.Close();warning=null;return true;}
        box.Buttons[0].OnClicked=(_,_)=>{foreach(var c in away)if(Ptc.Get(c) is Partner p){p.Target=null;p.Order="return";p.ActiveFollow=false;}return Close();};
        box.Buttons[1].OnClicked=(_,_)=>Close();
        box.Buttons[2].OnClicked=(_,_)=>{Close();abandoned.Clear();abandoned.UnionWith(away);proceeding=true;try{exit.Invoke(__instance,null);}finally{proceeding=false;}return true;};
        return false;
    }
    private static void Departure()
    {
        if(!Ptc.Active || abandoned.Count==0)return;
        var cm=GameMain.GameSession.CrewManager;
        foreach(var c in abandoned.Where(c=>!c.Removed&&!c.IsDead && (Submarine.MainSub==null||!Aboard(c,Submarine.MainSub))))
        {cm.RemoveCharacter(c,removeInfo:true);c.DisableCreatureSaving=true;Ptc.Partners.Remove(c);}
        abandoned.Clear();
    }
    internal static void Reset(){warning?.Close();warning=null;abandoned.Clear();proceeding=false;}
    internal static void Update(float dt){}
    internal static void Gui(){}
}
