using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Xml.Linq;
using Barotrauma;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
namespace PetraptorTests;

// Exercise the actual patched CharacterInfo.DrawIcon. Stop at the graphics boundary.
public static partial class ContactProbe
{
    static readonly List<(Rectangle rect,Vector2 pos,Vector2 origin,SpriteEffects effects)> portrait = new();
    static bool RecordSprite(Sprite __instance,Vector2 pos,Vector2 origin,SpriteEffects spriteEffect)
    {
        portrait.Add((__instance.SourceRect,pos,origin,spriteEffect));
        return false;
    }
    public static string[] Portraits(Assembly release,string game,string root)
    {
        if(GameMain.GameSession!=null)throw new InvalidOperationException("Offline process required");
        var h=new Harmony("ptc.offline.portraits");
        var contract=release.GetType("PetraptorCrew.Ptc",true);
        var records=(System.Collections.IDictionary)Field(contract,"Partners").GetValue(null);
        var log=new List<string>();
        try
        {
            var session=Empty<GameSession>();
            session.GameMode=(GameMode)Empty(typeof(Character).Assembly.GetType("Barotrauma.SinglePlayerCampaign",true));
            GameMain.GameSession=session;
            AccessTools.DeclaredMethod(contract,"Install").Invoke(null,new object[]{h});
            var draw=typeof(Sprite).GetMethods().Single(m=>m.Name=="Draw" && m.GetParameters().Length==8 && m.GetParameters()[5].ParameterType==typeof(Vector2));
            h.Patch(draw,prefix:new HarmonyMethod(typeof(ContactProbe),nameof(RecordSprite)));
            foreach(string phase in new[]{"juvenile","subadult","adult","prime","veteran"})
            {
                var def=XElement.Load(phase=="juvenile"?Path.Combine(game,"Content/Characters/Variants/Mudraptor_pet/Mudraptor_pet.xml"):Path.Combine(root,"Content/ptc_"+phase+".xml"));
                var parent=(string)def.Attribute("inherit");
                var rig=XElement.Load(Path.Combine(game,$"Content/Characters/{parent}/Ragdolls/{parent}DefaultRagdoll.xml"));
                var c=Empty<Character>();var cp=Empty<CharacterParams>();Set(cp,"SpeciesName",((string)def.Attribute("speciesname")).ToIdentifier());Set(c,"Params",cp);
                var a=(AnimController)Empty(typeof(Character).Assembly.GetType("Barotrauma.FishAnimController",true));Set(c,"AnimController",a);Set(a,"character",c);
                var inv=Empty<CharacterInventory>();Set(c,"Inventory",inv);Set(inv,"capacity",10);
                var job=Empty<Job>();var pf=Empty<JobPrefab>();Set(pf,"Identifier","ptc_raptor".ToIdentifier());Set(job,"prefab",pf);
                var info=Empty<CharacterInfo>();info.Job=job;Set(info,"character",c);Set(c,"info",info);
                records[c]=Activator.CreateInstance(release.GetType("PetraptorCrew.Partner",true),true);
                var limbs=new List<Limb>();
                foreach(var n in rig.Elements("limb").Where(n=>(string)n.Attribute("name") is "Head" or "Jaw" or "HeadArmor"))
                {
                    var limb=Empty<Limb>();var lp=Empty<RagdollParams.LimbParams>();Set(lp,"name",(string)n.Attribute("name"));Set(limb,"Params",lp);
                    Set(limb,"type",Enum.Parse<LimbType>((string)n.Attribute("type"),true));Set(limb,"character",c);Init(limb,"ConditionalSprites");
                    var xml=n.Element("deformablesprite");var rect=((string)xml.Attribute("sourcerect")).Split(',').Select(int.Parse).ToArray();
                    var s=Empty<Sprite>();s.SourceRect=new Rectangle(rect[0],rect[1],rect[2],rect[3]);
                    var p=((string)xml.Attribute("origin")).Split(',').Select(v=>float.Parse(v,System.Globalization.CultureInfo.InvariantCulture)).ToArray();
                    Set(s,"origin",new Vector2(p[0]*rect[2],p[1]*rect[3]));Set(limb,"Sprite",s);limbs.Add(limb);
                }
                Set(a,"limbs",limbs.ToArray());Set(a,"limbDictionary",limbs.GroupBy(x=>x.type).ToDictionary(x=>x.Key,x=>x.First()));
                var plate=limbs.SingleOrDefault(x=>x.Name=="HeadArmor");
                if((phase=="juvenile")!=(plate==null))throw new Exception("Unexpected head armor for "+phase);
                foreach(bool bare in plate==null?new[]{true}:new[]{false,true})
                {
                    if(plate!=null)Set(plate,"isSevered",bare);
                    foreach(bool flip in new[]{false,true})
                    {
                        var head=a.GetLimb(LimbType.Head);AccessTools.DeclaredMethod(typeof(Limb),"CalculateHeadPosition").Invoke(head,new object[]{head.ActiveSprite});
                        portrait.Clear();info.DrawIcon(null,new Vector2(300,200),new Vector2(225,144),flip);
                        if(portrait.Count!=(bare?2:3) || portrait[0].rect!=new Rectangle(401,353,159,60) || portrait[1].rect!=new Rectangle(196,384,184,96) ||
                           (!bare && portrait[2].rect!=new Rectangle(356,260,217,84)) || portrait.Any(x=>x.effects!=(flip?SpriteEffects.FlipHorizontally:SpriteEffects.None)) ||
                           (portrait[0].pos.X>portrait[1].pos.X)==flip || portrait[0].pos.Y<=portrait[1].pos.Y)throw new Exception($"Portrait composition {phase} {bare} {flip} {string.Join(' ',portrait)}");
                    }
                    log.Add($"PASS {phase} bare={bare} portrait layers={portrait.Count}, normal and flipped");
                }
                records.Remove(c);
            }
            return log.ToArray();
        }
        finally{h.UnpatchSelf();GameMain.GameSession=null;}
    }
}
