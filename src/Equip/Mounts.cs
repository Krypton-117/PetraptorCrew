using System;
using Barotrauma;
using FarseerPhysics;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace PetraptorCrew;

internal static partial class Equip
{
    private static readonly Sprite[] layers = new Sprite[5];
    private static void ResetLayers()
    {
        for (int i = 0; i < layers.Length; i++) { layers[i]?.Remove(); layers[i] = null; }
    }
    private static bool Usable(Limb limb) => limb is { Removed: false, IsSevered: false, body.Removed: false };

    // Positions passed to SetTransform are submarine-local simulation units. Render offsets are pixels.
    private static void MoveContained(Character c, Item item, Vector2 simPosition, float rotation)
    {
        if (item is not { Removed: false, body.Removed: false } || item.ParentInventory == null) { return; }
        item.Submarine = c.Submarine;
        item.CurrentHull = c.CurrentHull;
        item.SetTransform(simPosition, rotation, findNewHull: false, setPrevTransform: true);
    }

    private static void UpdateMouth(Character c)
    {
        var item = Ptc.Mouth(c);
        if (item == null || item.ParentInventory != c.Inventory) { return; }
        var head = c.AnimController.GetLimb(LimbType.Head);
        if (!Usable(head)) { return; }
        MoveContained(c, item, c.AnimController.GetMouthPosition(head) ?? head.SimPosition, head.Rotation);
    }

    private static Vector2 Rotate(Vector2 offset, float angle)
    {
        float sin = MathF.Sin(angle), cos = MathF.Cos(angle);
        return new Vector2(offset.X * cos - offset.Y * sin, offset.X * sin + offset.Y * cos);
    }

    private static Vector2 Local(Limb limb, float x, float y) => new Vector2(x * limb.Dir, y) * limb.Scale;
    private static Vector2 AnchorPosition(Limb limb, float x, float y) =>
        limb.SimPosition + ConvertUnits.ToSimUnits(Rotate(Local(limb, x, y), limb.Rotation));

    // Postfix runs inside the native world batch while the limb still has its per-ragdoll depth offset.
    private static void DrawMounts(Limb __instance, SpriteBatch spriteBatch)
    {
        var limb = __instance;
        if (limb.type is not (LimbType.Head or LimbType.Torso) || !Ptc.Active || !Usable(limb)) { return; }
        var c = limb.character;
        if (!Managed(c) || c.InvisibleTimer > 0 || !c.Enabled || !c.IsVisible) { return; }
        var armor = Ptc.ItemAt(c, "armor");
        var collar = Ptc.ItemAt(c, "collar");
        float angle = limb.body.DrawRotation;
        float depth = limb.ActiveSprite?.Depth ?? .1f;
        if (limb.type == LimbType.Head)
        {
            Wear(armor, 0);
            Wear(collar, 3);
            Paint(Device(collar, 0), 19, 28, 54, 24);
            Paint(Device(collar, 1), -43, 22, 41, 28);
            var mouth = Ptc.Mouth(c);
            if (mouth != null && mouth.body?.Enabled != true)
            {
                // The ragdoll mirrors MouthPos.X itself. Do not mirror the anchor a second time.
                Vector2 point = limb.MouthPos * limb.body.GetSize() * .5f;
                var offset = ConvertUnits.ToDisplayUnits(point);
                float edge = mouth.HasTag(CrateTag) ? 156 : 118;
                DrawSprite(mouth, offset, edge, edge * .84f);
            }
        }
        else
        {
            var pack = Ptc.ItemAt(c, "pack");
            Wear(armor, 1);
            Paint(Crate(pack, 0), -68, 43, 101, 64);
            Wear(pack, 2);
            Paint(Crate(pack, 1), 48, -15, 101, 64);
            Paint(Device(collar, 2), -72, -29, 99, 65);
            Wear(Ptc.ItemAt(c, "tether"), 4);
        }

        void Wear(Item item, int layer)
        {
            if (item == null || item.Removed) return;
            // Sprites use rig coordinates, never a scaled inventory icon. Flip the origin about
            // the full 192 px cell, including its transparent margin, to keep the joint fixed.
            bool flipped = limb.Dir < 0;
            var pivot = limb.type == LimbType.Head ? new Vector2(81.985f,45.435f) : new Vector2(78.478f,85.698f);
            if (flipped) pivot.X = 192 - pivot.X;
            var layerSprite = layers[layer] ??= new Sprite(System.IO.Path.Combine(
                System.IO.Path.GetDirectoryName(item.Sprite.FullPath), "Wear.png"),
                new Rectangle(192 * layer, 0, 192, 192), Vector2.Zero);
            var position = limb.body.DrawPosition;
            position.Y = -position.Y;
            depth = MathF.Max(0, depth - .00005f);
            // The inventory atlas is lit for readability. World lights can saturate those
            // highlights. Preserve opacity and the straps' contrast under bright compartment lamps.
            Color paint=item.GetSpriteColor();
            float light=layer is 0 or 1 ? .57f : .76f;
            var tint=new Color((int)(paint.R*light),(int)(paint.G*light),(int)(paint.B*light),(int)paint.A);
            layerSprite.Draw(spriteBatch,position,tint,pivot,-angle,limb.Scale * limb.TextureScale,
                flipped ? SpriteEffects.FlipHorizontally : SpriteEffects.None, depth);
        }

        void Paint(Item item, float x, float y, float width, float height) =>
            DrawSprite(item, Local(limb, x, y), width, height);

        void DrawSprite(Item item, Vector2 localPixels, float width, float height)
        {
            if (item == null || item.Removed) { return; }
            var sprite = item.Sprite ?? item.Prefab.InventoryIcon;
            if (sprite == null) { return; }
            var position = limb.body.DrawPosition + Rotate(localPixels, angle);
            position.Y = -position.Y;
            float scale = limb.Scale * MathF.Min(width / Math.Max(1, sprite.SourceRect.Width),
                                                height / Math.Max(1, sprite.SourceRect.Height));
            depth = MathF.Max(0, depth - .00005f);
            sprite.Draw(spriteBatch, position, item.GetSpriteColor(), sprite.Origin, -angle, scale,
                        limb.Dir < 0 ? SpriteEffects.FlipHorizontally : SpriteEffects.None, depth);
        }
    }
}
