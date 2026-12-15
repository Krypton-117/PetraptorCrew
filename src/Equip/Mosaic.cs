using System;
using Barotrauma;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace PetraptorCrew;

internal static partial class Equip
{
    // Two sparse, max-composited fields. Overlaps never reveal the number of targets.
    private sealed class Field
    {
        private float[] values = Array.Empty<float>();
        private int[] dirty = Array.Empty<int>();
        private int cols, rows, count, tile;
        internal void Begin(int width, int height)
        {
            tile = Math.Clamp(height / 150, 4, 16);
            cols = (width + tile - 1) / tile;
            rows = (height + tile - 1) / tile;
            if (values.Length < cols * rows)
            {
                values = new float[cols * rows]; dirty = new int[values.Length];
            }
            else { for (int i = 0; i < count; i++) { values[dirty[i]] = 0; } }
            count = 0;
        }
        internal void Stamp(Vector2 p, float radiusX, float radiusY, float weight)
        {
            if (weight < .01f || !float.IsFinite(p.X + p.Y)) { return; }
            int top = Math.Max(0, (int)((p.Y - radiusY) / tile));
            int bottom = Math.Min(rows - 1, (int)((p.Y + radiusY) / tile));
            int left = Math.Max(0, (int)((p.X - radiusX) / tile));
            int right = Math.Min(cols - 1, (int)((p.X + radiusX) / tile));
            for (int y = top; y <= bottom; y++)
            {
                float dy = ((y + .5f) * tile - p.Y) / radiusY;
                for (int x = left; x <= right; x++)
                {
                    float dx = ((x + .5f) * tile - p.X) / radiusX;
                    float density = 1f - dx * dx - dy * dy;
                    int index = y * cols + x;
                    if (density * weight <= values[index]) { continue; }
                    if (values[index] == 0) { dirty[count++] = index; }
                    values[index] = density * weight;
                }
            }
        }
#if PTC_LAB
        internal (int total,int stray) CheckBearing(int width,int height,Vector2 reference)
        {
            int stray=0;
            float scaled=Math.Clamp(height/1080f,.7f,2.5f);
            for(int i=0;i<count;i++)
            {
                var cell=new Vector2((dirty[i]%cols+.5f)*tile,(dirty[i]/cols+.5f)*tile);
                float edge=Math.Min(Math.Min(cell.X,width-cell.X),Math.Min(cell.Y,height-cell.Y));
                if(edge>42*scaled+tile || Vector2.Distance(cell,reference)>111*scaled+tile)stray++;
            }
            return (count,stray);
        }
        internal bool HasDirection(int width,int height,int octant)
        {
            float angle=octant*MathF.PI/4;
            var heading=new Vector2(MathF.Cos(angle),-MathF.Sin(angle));
            for(int i=0;i<count;i++)
            {
                int id=dirty[i];
                var offset=new Vector2((id%cols+.5f)*tile-width*.5f,(id/cols+.5f)*tile-height*.5f);
                if(values[id]>.1f && Vector2.Dot(Vector2.Normalize(offset),heading)>.9998f)return true;
            }
            return false;
        }
        // Inspect the actual stamp grid, before noise and opacity thinning.
        internal (int total,int interior) InspectEdges(int width, int height)
        {
            int margin=(int)Math.Ceiling(24*Math.Clamp(height/1080f,.7f,2.5f))+tile;
            int interior=0;
            for (int i=0;i<count;++i)
            {
                int px=dirty[i]%cols*tile,py=dirty[i]/cols*tile;
                if (px>=margin && px<width-margin && py>=margin && py<height-margin) ++interior;
            }
            return (count,interior);
        }
#endif
        internal void Paint(SpriteBatch batch, bool blue)
        {
            Color pigment = blue ? new Color(78, 162, 222) : new Color(166, 38, 47);
            float period = pulseTime * (blue ? .74f : 1.13f);
            for (int i = 0; i < count; i++)
            {
                int id = dirty[i];
                uint seed = unchecked((uint)id * 2654435761u);
                seed ^= seed >> 15;
                float grit = (seed & 255) / 255f;
                float oscillation = MathF.Sin(period + ((seed >> 8) & 255) * .025f);
                float opacity = values[id] * (.48f + grit * .52f + oscillation * .10f);
                if (opacity < .025f || grit < (blue ? .06f : .14f)) { continue; }
                int px = id % cols * tile, py = id / cols * tile;
                int size = tile - (grit < .44f ? 1 : 0);
                batch.Draw(GUI.WhiteTexture, new Rectangle(px, py, size, size), pigment * opacity);
                if (opacity > .18f) { batch.Draw(GUI.WhiteTexture, new Rectangle(px - 2, py - 2, tile + 4, tile + 4), pigment * (opacity * .12f)); }
            }
        }
    }
    private static Field redField = new(), blueField = new();
    private static void ResetMosaic() { redField = new(); blueField = new(); }
    private static float Fade(float value, bool show, float dt) => Math.Clamp(value + dt * (show ? 4.4f : -6.5f), 0, 1);

    private static Vector2 EdgePoint(Vector2 screen, out bool side)
    {
        Vector2 half = new(viewWidth * .5f, viewHeight * .5f);
        var delta = screen - half;
        float xRatio = Math.Abs(delta.X) / half.X, yRatio = Math.Abs(delta.Y) / half.Y;
        side = xRatio > yRatio;
        return half + delta / Math.Max(.0001f, Math.Max(xRatio, yRatio));
    }
    private static void Edge(Field field, Vector2 screen, float fade, bool blue)
    {
        Vector2 p = EdgePoint(screen, out bool side);
        float scale = Math.Clamp(viewHeight / 1080f, .7f, 2.5f);
        float w = (blue ? 110 : 61) * scale, h = (blue ? 42 : 24) * scale;
        field.Stamp(p, side ? h : w, side ? w : h, fade * (blue ? .69f : .52f));
    }

    private static void DrawSenses(GameScreen __instance, SpriteBatch spriteBatch, double deltaTime)
    {
        if (__instance != GameMain.GameScreen || !RefreshObserver()) { return; }
        try
        {
            float dt = GameMain.GameSession.GameMode.Paused || GameMain.Instance.Paused ? 0 : Math.Clamp((float)deltaTime, 0, .1f);
            pulseTime += dt; sampleDelay -= dt;
            Camera cam = __instance.Cam;
            redField.Begin(viewWidth, viewHeight); blueField.Begin(viewWidth, viewHeight);
            if (redOn && waterView) { DrawBearings(dt); }
            else if (redOn)
            {
                foreach (var (entity, echo) in echoes)
                {
                    if (!ThermalTarget(entity)) { continue; }
                    Vector2 p = cam.WorldToScreen(entity.DrawPosition);
                    bool inside = InView(p);
                    echo.Fade = Fade(echo.Fade, !inside || !echo.Seen, dt);
                    if (echo.Fade < .01f) { continue; }
                    if (!inside) { Edge(redField, p, echo.Fade, false); continue; }
                    // Identical blurred stamps for every living target, without limb or species geometry.
                    float scale = Math.Clamp(viewHeight / 1080f, .7f, 2.5f);
                    float r = Math.Clamp(44 * cam.Zoom, 18 * scale, 62 * scale);
                    redField.Stamp(p, r, r * 1.27f, .48f * echo.Fade);
                }
            }
            if (homeSub != null) { DrawHome(cam, dt); }
            spriteBatch.Begin(SpriteSortMode.Deferred, null, SamplerState.PointClamp, DepthStencilState.None, RasterizerState.CullNone);
            try { redField.Paint(spriteBatch, false); blueField.Paint(spriteBatch, true); }
            finally { spriteBatch.End(); }
        }
        catch (Exception ex) { SenseError(ex); }
    }

    private static void DrawHome(Camera cam, float dt)
    {
        var sub = homeSub;
        var center = cam.WorldToScreen(HomePosition(sub));
        blueFade = Fade(blueFade, !homeSeen, dt);
        // A single bearing, including when an unlit part of the hull is on screen.
        if (blueFade > .01f) { Edge(blueField, center, blueFade, true); }
    }
}
