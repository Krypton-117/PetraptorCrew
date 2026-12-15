using System;
using Barotrauma;
using Barotrauma.Items.Components;
using Barotrauma.Sounds;
using FarseerPhysics;
using Microsoft.Xna.Framework;

namespace PetraptorCrew;

internal static partial class Equip
{
    // Keep one snapshotted return per angular sector. The renderer receives only the bit mask.
    private const int Sectors = 24;
    private readonly record struct Reflection(Vector2 Position, Entity Source, float DistanceSquared);
    private static readonly Reflection[] pulse = new Reflection[Sectors];
    private static readonly float[] bearings = new float[Sectors];
    private static float pulseLeft, sonarRange;
    private static int heard;

    private static int Sector(Vector2 v) => (Sectors + (int)MathF.Round(MathF.Atan2(v.Y, v.X) * (Sectors / MathF.Tau))) % Sectors;

    private static void ClearReturns()
    {
        ClearWaterSample();
        Array.Clear(pulse);
        Array.Clear(bearings);
        pulseLeft = 0;
        heard = 0;
    }

    private static void UpdateReturns(float dt)
    {
        // Every underwater call emits once. Senses gates sampling and display, never hearing or the call.
        if (pulseLeft > 0 && (pulseLeft -= dt) <= 0) { pulseLeft = 0; Array.Clear(pulse); sampleDelay = 0; }
    }

    private static void SendPulse(Character c)
    {
        Vector2 origin = c.WorldPosition;
        Array.Clear(pulse);
        pulseLeft = 2f; // Sonar.Update advances a 360° ping by .5 per simulation second.
        sampleDelay = 0;
        void Reflect(Vector2 p, Entity source = null)
        {
            Vector2 offset = p - origin;
            float d2 = offset.LengthSquared();
            if (!AcousticRules.Reaches(d2, sonarRange)) { return; }
            ref var current = ref pulse[Sector(offset)];
            if (current.DistanceSquared == 0 || d2 < current.DistanceSquared) { current = new(p, source, d2); }
        }
        void Boundary(Vector2 a, Vector2 b)
        {
            Vector2 ab = b - a;
            float t = Vector2.Dot(origin - a, ab) / Math.Max(.001f, ab.LengthSquared());
            Reflect(a + Math.Clamp(t, 0, 1) * ab);
        }
        // Like a handheld transducer behind submarine walls, a submerged caller inside a
        // compartment gets its boundaries, not the creatures or terrain outside the hull.
        if (c.CurrentHull is { } room)
        {
            var r = room.WorldRect;
            Reflect(new Vector2(r.Left, origin.Y)); Reflect(new Vector2(r.Right, origin.Y));
            Reflect(new Vector2(origin.X, r.Y)); Reflect(new Vector2(origin.X, r.Y - r.Height));
            return;
        }
        foreach (var target in Character.CharacterList)
        {
            if (target == c || target.Removed || !target.Enabled || target.InDetectable ||
                target.AnimController is not { CurrentHull: null } anim || (!target.IsUnconscious && target.Params.HideInSonar)) { continue; }
            if (anim.SimplePhysicsEnabled) { Reflect(target.WorldPosition, target); continue; }
            foreach (var limb in anim.Limbs)
            {
                if (Usable(limb) && limb.body.Enabled && limb.SimPosition != Vector2.Zero) { Reflect(limb.WorldPosition, target); }
            }
        }
        foreach (var item in Item.SonarVisibleItems)
        {
            if (item.Removed || item.CurrentHull != null || item.GetRootInventoryOwner() == c) { continue; }
            if (item.ParentInventory != null && item.GetComponent<Holdable>()?.IsActive != true &&
                item.Container?.GetComponent<ItemContainer>()?.HideItems != false) { continue; }
            Reflect(item.WorldPosition, item);
        }
        foreach (var sub in Submarine.Loaded)
        {
            if (sub.Removed || sub.HullVertices is not { Count: >= 2 } vertices) { continue; }
            for (int i = 0; i < vertices.Count; ++i)
            {
                Boundary(sub.WorldPosition + ConvertUnits.ToDisplayUnits(vertices[i]),
                    sub.WorldPosition + ConvertUnits.ToDisplayUnits(vertices[(i + 1) % vertices.Count]));
            }
        }
        if (Level.Loaded is not { } level) { return; }
        Reflect(new Vector2(origin.X, level.Size.Y));
        Reflect(new Vector2(origin.X, level.BottomPos));
        foreach (var cell in level.GetCells(origin, 7))
        foreach (var edge in cell.Edges)
        {
            if (!edge.IsSolid || Vector2.Dot(edge.Center + cell.Translation - origin, edge.GetNormal(cell)) > 0) { continue; }
            Boundary(edge.Point1 + cell.Translation, edge.Point2 + cell.Translation);
        }
    }

    // Lab observes the real candidates before angular merging, never reverse-maps a direction to cargo.
    static partial void ClearWaterSample();
    static partial void RecordPassive(Entity source, SoundChannel channel);
    static partial void CompleteWaterSample();

    private static void SampleBearings(Camera cam)
    {
        ClearWaterSample();
        heard = 0;
        Vector2 origin = observer.WorldPosition;
        void Hear(Vector2 point, Entity source = null)
        {
            Vector2 direction = point - origin;
            if (!float.IsFinite(direction.LengthSquared()) || direction.LengthSquared() <= 1f) { return; }
            int bit = 1 << Sector(direction);
            if ((heard & bit) != 0 || source?.Removed == true || VisibleAt(cam, cam.WorldToScreen(point), source, 78f)) { return; }
            heard |= bit;
        }
        foreach (var echo in pulse)
        {
            if (echo.DistanceSquared > 0) { Hear(echo.Position, echo.Source); }
        }
        // A channel is evidence even if its emitter has no AITarget (impacts, splashes, etc.).
        foreach (var (channel, cue) in mixed)
        {
            if (cue.Source == observer || cue.Source is { Removed: true } ||
                cue.Source is Item emitter && emitter.GetRootInventoryOwner() == observer) { continue; }
            if (channel.Position is not Vector3 p || channel.Gain <= .001f || channel.Category != SoundManager.SoundCategoryDefault ||
                channel.FadingOutAndDisposing || !channel.IsPlaying) { continue; }
            var point = new Vector2(p.X, p.Y);
            if (!AcousticRules.Reaches(Vector2.DistanceSquared(point, origin), channel.Far)) { continue; }
            RecordPassive(cue.Source, channel);
            Hear(point, cue.Source);
        }
        // The native acoustic target list includes movement, machinery and directional pings.
        // Never infer passive noise from mere proximity, inventory membership or visibility.
        foreach (var noise in AITarget.List)
        {
            if (noise.SoundRange <= 0 || noise.Entity is not { Removed: false } source || source == observer || noise.ShouldBeIgnored() ||
                source is Character animal && (!animal.Enabled || animal.IsDead || !animal.IsUnconscious && animal.Params.HideInSonar) ||
                source is Item item && item.GetRootInventoryOwner() == observer) { continue; }
            float far = AcousticRules.Range(noise.SoundRange, true, true);
            Vector2 p = noise.WorldPosition;
            if (!AcousticRules.Reaches(Vector2.DistanceSquared(origin, p), far) || !noise.IsWithinSector(origin)) { continue; }
            if (observer.CurrentHull is { } room && Hull.FindHull(p) is { } other &&
                room.GetApproximateDistance(origin, p, other, far) > far) { continue; }
            RecordPassive(source, null);
            Hear(p, source);
        }
        CompleteWaterSample();
    }

    private static void DrawBearings(float dt)
    {
        var centre = new Vector2(viewWidth / 2f, viewHeight / 2f);
        for (int i = 0; i < Sectors; ++i)
        {
            bearings[i] = Fade(bearings[i], (heard & (1 << i)) != 0, dt);
            if (bearings[i] < .01f) { continue; }
            float theta = i * (MathF.Tau / Sectors);
            Edge(redField, centre + new Vector2(MathF.Cos(theta), -MathF.Sin(theta)) * viewWidth, bearings[i], false);
        }
    }
}
