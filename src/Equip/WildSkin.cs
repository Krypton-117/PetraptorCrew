using System;
using System.Linq;
using System.Xml.Linq;
using Barotrauma;
using Barotrauma.Extensions;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace PetraptorCrew;

internal static partial class Equip
{
    private static void InstallSkin(Harmony h)
    {
        h.Patch(AccessTools.DeclaredMethod(typeof(Limb),nameof(Limb.Draw)),
            prefix:new HarmonyMethod(typeof(Equip),nameof(BeginSkin)),postfix:new HarmonyMethod(typeof(Equip),nameof(DrawMounts)));
        h.Patch(AccessTools.DeclaredMethod(typeof(CharacterInfo),nameof(CharacterInfo.DrawIcon)),
            prefix:new HarmonyMethod(typeof(Equip),nameof(CrewPortrait)));
    }
    private static void ResetSkin() { }
    // Stable, subtle pigment variations; never replace a sprite, deformation or health highlight.
    private static void BeginSkin(Limb __instance,ref Color? overrideColor)
    {
        if (overrideColor.HasValue || !Managed(__instance.character) || !Ptc.Active) return;
        overrideColor=Pigment(__instance,WildTint(__instance));
    }
    private static Color Pigment(Limb limb,Color baseColor)
    {
        int gene=Ptc.Get(limb.character).Gene;
        int spread=Ptc.Shell(limb)?44:32;
        int pigment(int shift)=>255-((gene>>shift)&255)*spread/255;
        return new Color(baseColor.R*pigment(0)/255,baseColor.G*pigment(8)/255,baseColor.B*pigment(16)/255,(int)baseColor.A);
    }
    // CharacterInfo remains a career record. Its default portrait would show a random
    // human head. Reference the active rig sprites in place, without altering their source
    // rectangles or exporting any textures. Offsets are the native resting joint anchors.
    private static bool CrewPortrait(CharacterInfo __instance,SpriteBatch spriteBatch,Vector2 screenPos,Vector2 targetAreaSize,bool flip)
    {
        if(!Ptc.Active || __instance.Job?.Prefab?.Identifier!="ptc_raptor")return true;
        var c=__instance.Character;
        if(!Managed(c) || c.AnimController?.GetLimb(LimbType.Head)?.ActiveSprite==null)
        {
            if(__instance.Job.Prefab.Icon is Sprite icon)
            {
                float fit=Math.Min(targetAreaSize.X/icon.SourceRect.Width,targetAreaSize.Y/icon.SourceRect.Height);
                icon.Draw(spriteBatch,screenPos,__instance.Job.Prefab.UIColor,icon.Origin,0,fit);
            }
            return false;
        }
        float scale=Math.Min(targetAreaSize.X/225f,targetAreaSize.Y/144f);
        // CharacterHUD shares the left of this square with the job insignia.
        if(flip){scale*=.88f;screenPos.X-=targetAreaSize.X*.10f;}
        void Part(Limb limb,float x,float y)
        {
            if(limb==null || limb.IsSevered || limb.Removed || limb.ActiveSprite is not Sprite spr)return;
            var pivot=spr.Origin;
            if(flip)pivot.X=spr.SourceRect.Width-pivot.X;
            var pos=screenPos+new Vector2((x-13f)*(flip?-1:1),y)*scale;
            spr.Draw(spriteBatch,pos,Pigment(limb,Color.White),pivot,0,scale,flip?SpriteEffects.FlipHorizontally:SpriteEffects.None);
        }
        Part(c.AnimController.GetLimb(LimbType.Jaw),6.867f,28.586f);
        Part(c.AnimController.GetLimb(LimbType.Head),0,0);
        Part(c.AnimController.Limbs.FirstOrDefault(l=>l.Name=="HeadArmor"),13.03f,-23.74f);
        return false;
    }
    private static Color WildTint(Limb limb)
    {
        var health = limb.character.CharacterHealth;
        var color = limb.ragdoll.RagdollParams.Color;
        if (limb.type == LimbType.Head && health.FaceTint.A > 0)
        {
            color = Color.Lerp(color, health.FaceTint.Opaque(), health.FaceTint.A / 255f);
        }
        if (health.BodyTint.A > 0) { color = Color.Lerp(color, health.BodyTint.Opaque(), health.BodyTint.A / 255f); }
        return new Color(color.Multiply(MathF.Max(.2f, 1 - limb.BurnOverlayStrength)), color.A);
    }

}
