using System;
using System.Collections.Generic;
using Barotrauma;
using Barotrauma.Lights;
using FarseerPhysics;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace PetraptorCrew;

internal static partial class Equip
{
    private const float SenseRadiusMetres = 10f;
    private const float SamplePeriod = .125f;
    private static float SenseRadius => SenseRadiusMetres / Physics.DisplayToRealWorldRatio;
    private sealed class Echo
    {
        internal bool Seen;
        internal float Fade;
        internal int Epoch;
    }
    private static Character observer;
    private static Submarine homeSub;
    private static bool waterView, redOn, blueOn, hasMap, readFault, homeSeen;
    private static float sampleDelay, pulseTime, blueFade;
    private static int epoch, viewWidth, viewHeight;
    private static readonly Dictionary<Entity, Echo> echoes = new();
    private static readonly Stack<Echo> pool = new();
    private static readonly List<Entity> retired = new();
    private static RenderTarget2D thumbnail;
    private static Color[] samples;
    private const int LightWidth = 256, LightHeight = 144;

    private static void InstallSenses(Harmony h)
    {
        // LOS is finished here. Nothing has yet been composited onto the back buffer.
        h.Patch(AccessTools.DeclaredMethod(typeof(LightManager), nameof(LightManager.RenderLightMap)),
            prefix: new HarmonyMethod(typeof(Equip), nameof(BeginNightVision)),
            postfix: new HarmonyMethod(typeof(Equip), nameof(SampleSenses)),
            finalizer: new HarmonyMethod(typeof(Equip), nameof(EndNightVision)));
        Patch(h, typeof(GameScreen), nameof(GameScreen.DrawMap), postfix: nameof(DrawSenses));
    }

    private static void ClearEchoes()
    {
        foreach (var value in echoes.Values) { pool.Push(value); }
        echoes.Clear(); retired.Clear();
    }

    private static void ResetSenses()
    {
        ClearEchoes(); pool.Clear();
        observer = null; homeSub = null;
        waterView = redOn = blueOn = homeSeen = hasMap = readFault = false;
        sampleDelay = pulseTime = blueFade = 0;
        thumbnail?.Dispose(); thumbnail = null; samples = null;
        ResetMosaic();
    }

    private static bool RefreshObserver()
    {
        Character current = Character.Controlled;
        if (observer == null && !Ptc.Is(current)) { return false; }
        bool valid = current != null && current == HearingOwner() && !GUI.DisableHUD && !GameMain.Instance.LoadingScreenOpen;
        var partner = valid ? Ptc.Get(current) : null;
        bool red = partner?.Senses == true;
        bool wet = valid && current.AnimController.InWater;
        bool blue = partner?.Homing == true && Ptc.Has(current, "e2");
        if (observer != current || !valid || waterView != wet || redOn != red || blueOn != blue ||
            viewWidth != GameMain.GraphicsWidth || viewHeight != GameMain.GraphicsHeight)
        {
            if (observer != current || !red || waterView != wet || viewWidth != GameMain.GraphicsWidth || viewHeight != GameMain.GraphicsHeight) { ClearEchoes(); }
            if (observer != current || !blue) { blueFade = 0; homeSeen = false; homeSub = null; }
            hasMap = false; sampleDelay = 0;
            viewWidth = GameMain.GraphicsWidth; viewHeight = GameMain.GraphicsHeight;
            observer = valid ? current : null; redOn = red; blueOn = blue; waterView = wet;
        }
        // Character.Update samples the actual room at the character centre. Ragdoll.FindHull
        // can retain the old physics frame while a limb is still near an open gap.
        // A swimmer outside the airlock already needs the beacon, even in that frame.
        Submarine sub = blue ? Submarine.MainSub : null;
        if (sub != null && (sub.Removed || sub.Info?.IsPlayer != true || sub.TeamID != current.TeamID ||
            sub == current.CurrentHull?.Submarine)) { sub = null; }
        if (sub != homeSub) { homeSub = sub; blueFade = 0; homeSeen = false; sampleDelay = 0; }
        return (redOn || homeSub != null) && viewWidth > 0 && viewHeight > 0;
    }

    private static bool Near(Entity entity) => Vector2.DistanceSquared(observer.WorldPosition, entity.WorldPosition) <= SenseRadius * SenseRadius;
    // Check again at draw time: death, water entry and range changes can occur
    // between the 8 Hz samples. Vanilla robots also derive from Character.
    private static bool ThermalTarget(Entity entity) => !waterView && entity != observer &&
        entity is Character { Removed: false, Enabled: true, IsDead: false, IsMachine: false, AnimController: not null } && Near(entity);
    private static bool InView(Vector2 point) => point.X >= 0 && point.Y >= 0 && point.X < viewWidth && point.Y < viewHeight;

    private static void SampleSenses(LightManager __instance, GraphicsDevice graphics, SpriteBatch spriteBatch, Camera cam)
    {
        if (!RefreshObserver() || sampleDelay > 0 || GameMain.GameSession.GameMode.Paused || GameMain.Instance.Paused) { return; }
        sampleDelay = SamplePeriod;
        try
        {
            try { ReadLighting(__instance, graphics, spriteBatch); }
            catch (Exception ex) { hasMap = false; SenseError(ex); }
            if (redOn)
            {
                ++epoch;
                if (waterView) { SampleBearings(cam); }
                else
                {
                    foreach (Character c in Character.CharacterList)
                    {
                        if (ThermalTarget(c))
                        {
                            SenseEntity(c, cam);
                        }
                    }
                }
                retired.Clear();
                foreach (var pair in echoes) { if (pair.Value.Epoch != epoch) { retired.Add(pair.Key); } }
                foreach (var entity in retired) { pool.Push(echoes[entity]); echoes.Remove(entity); }
                retired.Clear();
            }
            if (homeSub != null) { homeSeen = SeeHome(cam, homeSub); }
        }
        catch (Exception ex) { SenseError(ex); }
    }

    private static void SenseError(Exception ex)
    {
        if (!readFault) { Ptc.Notice("感知 / Senses · " + ex.GetBaseException().Message); }
        readFault = true;
    }

    // Store light and LOS side-by-side. One small transfer per sample, no per-target GPU reads.
    private static void ReadLighting(LightManager lm, GraphicsDevice graphics, SpriteBatch batch)
    {
        hasMap = false;
        if (thumbnail == null || thumbnail.IsDisposed || thumbnail.GraphicsDevice != graphics)
        {
            thumbnail?.Dispose();
            thumbnail = new RenderTarget2D(graphics, LightWidth * 2, LightHeight, false, SurfaceFormat.Color, DepthFormat.None);
            samples = new Color[LightWidth * 2 * LightHeight];
        }
        bool los = LightManager.ViewTarget != null && (lm.LosEnabled && lm.LosMode != LosMode.None || lm.ObstructVisionAmount > 0);
        var previous = graphics.GetRenderTargets();
        try
        {
            graphics.SetRenderTarget(thumbnail);
            graphics.Clear(Color.White);
            batch.Begin(SpriteSortMode.Deferred, BlendState.Opaque, SamplerState.LinearClamp, DepthStencilState.None, RasterizerState.CullNone);
            try
            {
                if (lm.LightingEnabled) { batch.Draw(lm.LightMap, new Rectangle(0, 0, LightWidth, LightHeight), Color.White); }
                if (los) { batch.Draw(lm.LosTexture, new Rectangle(LightWidth, 0, LightWidth, LightHeight), Color.White); }
            }
            finally { batch.End(); }
        }
        finally { graphics.SetRenderTargets(previous); }
        thumbnail.GetData(samples);
        hasMap = true;
    }

    private static float Signal(Vector2 screen, Camera cam)
    {
        if (!InView(screen)) { return 0; }
        if (!hasMap)
        {
            // A device reset may temporarily invalidate a render target. Do not drop the
            // navigation channel or turn the entire view red while maps are unavailable.
            var lm = GameMain.LightManager;
            Color ambient = OriginalNightAmbient(lm.AmbientLight);
            return lm.LightingEnabled ? (ambient.R + ambient.G + ambient.B) / 3f : 255;
        }
        int x = Math.Clamp((int)(screen.X * LightWidth / viewWidth), 0, LightWidth - 1);
        int y = Math.Clamp((int)(screen.Y * LightHeight / viewHeight), 0, LightHeight - 1);
        int offset = (y * 2 * LightWidth) + x;
        Color light = RemoveNightVisionFloor(samples[offset], NightVisionDelta(screen, cam));
        Color mask = samples[offset + LightWidth];
        // A bright wall behind a black LOS mask cannot make its occupants visible.
        if (mask.R < 130) { return 0; }
        return (.26f * light.R + .60f * light.G + .14f * light.B) * (mask.R / 255f);
    }

    private static float Signal(Vector2 screen) => Signal(screen, GameMain.GameScreen?.Cam);

    private static void SenseEntity(Character entity, Camera cam)
    {
        if (!echoes.TryGetValue(entity, out Echo echo))
        {
            echo = pool.Count == 0 ? new Echo() : pool.Pop();
            echo.Fade = 0; echo.Seen = false;
            echoes.Add(entity, echo);
        }
        echo.Epoch = epoch;
        var p = cam.WorldToScreen(entity.DrawPosition);
        echo.Seen = VisibleAt(cam, p, entity, echo.Seen ? 55f : 78f);
    }

    private static bool VisibleAt(Camera cam, Vector2 screen, Entity entity, float threshold)
    {
        var eyes = observer.AnimController.GetLimb(LimbType.Head) as ISpatialEntity ?? observer;
        if (Signal(screen, cam) >= threshold && (entity == null || ISpatialEntity.CheckVisibility(entity, eyes, true))) { return true; }
        return entity is Character animal && Usable(animal.AnimController.GetLimb(LimbType.Head)) &&
            animal.AnimController.GetLimb(LimbType.Head) is { } head &&
            Signal(cam.WorldToScreen(head.body.DrawPosition), cam) >= threshold && ISpatialEntity.CheckVisibility(head, eyes, true);
    }

    // Native sonar hull vertices are simulation units relative to the sub, not world pixels.
    // Submarine.DrawPosition is the smoothed offset from the hidden physics space.
    // Its Position is not its WorldPosition. Native sonar uses WorldPosition here.
    private static Vector2 HomePosition(Submarine sub) => sub.DrawPosition + sub.HiddenSubPosition;
    private static Vector2 HullPoint(Camera cam, Submarine sub, int index) =>
        cam.WorldToScreen(ConvertUnits.ToDisplayUnits(sub.HullVertices[index]) + HomePosition(sub));

    private static bool SeeHome(Camera cam, Submarine sub)
    {
        var hull = sub.HullVertices;
        if (hull == null || hull.Count < 3) { return false; }
        int lit = 0, inside = 0;
        for (int i = 0; i < hull.Count; ++i)
        {
            var a = HullPoint(cam, sub, i); var b = HullPoint(cam, sub, (i + 1) % hull.Count);
            int n = Math.Clamp((int)(Vector2.Distance(a, b) / 36), 1, 96);
            for (int j = 0; j < n; j++)
            {
                var p = Vector2.Lerp(a, b, j / (float)n);
                if (!InView(p)) { continue; }
                inside++;
                if (Signal(p, cam) >= (homeSeen ? 55 : 78)) { lit++; }
            }
        }
        return inside > 0 && lit >= Math.Min(inside, Math.Max(2, inside / 6));
    }
}
