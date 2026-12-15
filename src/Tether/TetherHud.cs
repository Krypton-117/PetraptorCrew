using System;
using System.Linq;
using System.Collections.Generic;
using Barotrauma;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using static PetraptorCrew.TetherRules;

namespace PetraptorCrew;

internal static partial class Tether
{
    // Pin the real subinventory in the native interaction/draw list, also when a human
    // has selected the pet. Preserve unrelated open containers and inventory layout.
    private static Inventory.SlotReference pinned;
    private static HashSet<Inventory.SlotReference> visibleSlots;
    private static void CloseSocket()
    {
        if (pinned != null) visibleSlots?.Remove(pinned);
        pinned = null;
        visibleSlots = null;
    }

    private static void ShowSocket(CharacterInventory __instance, float deltaTime, Camera cam)
    {
        if (!InRound || __instance.Owner is not Character pet || !Ptc.Is(pet)) return;
        var user = Character.Controlled;
        if (user == null || pet != user && pet != user.SelectedCharacter) return;
        var gear = MountedGear(pet);
        if (gear == null || __instance.visualSlots is not { Length: > 9 } slots || slots[9] == null ||
            Inventory.DraggingItems.Contains(gear) || !user.CanAccessInventory(gear.OwnInventory))
        {
            if (pinned?.ParentInventory == __instance) CloseSocket();
            return;
        }
        if (pinned?.Item != gear) CloseSocket();
        visibleSlots ??= (HashSet<Inventory.SlotReference>)AccessTools.Field(typeof(Inventory), "highlightedSubInventorySlots").GetValue(null);
        var home = gear.OwnInventory;
        home.HideTimer = home.OpenState = 1f;
        foreach (var slot in visibleSlots)
            if (slot.Inventory == home) { pinned = slot; return; }
        pinned = new Inventory.SlotReference(__instance, slots[9], 9, false, home);
        visibleSlots.Add(pinned);
        __instance.UpdateSubInventory(deltaTime, 9, cam);
    }

    private static Item MountedGear(Character pet)
    {
        var gear = Ptc.ItemAt(pet, "tether");
        return Live(gear) && gear.OwnInventory is { Capacity: 1 } ? gear : null;
    }

    private static GUIFrame panel;
    private static GUITextBlock readout;
    private static GUIScrollBar slider;
    private static Line editing;
    private static float scale;
    private static string text;
    private static bool Selected(Line l) => l != null && l.Linked && l.Holder == Character.Controlled && Acting(l.Holder) &&
        Live(l.Control) && l.Control.ParentInventory == l.Holder.Inventory && l.Holder.HasEquippedItem(l.Control) &&
        !Inventory.DraggingItems.Any() && !CharacterHUD.IsCampaignInterfaceOpen;

    private static void ClosePanel()
    {
        if (panel == null) return;
        if (GUIScrollBar.DraggingBar == slider)
            AccessTools.PropertySetter(typeof(GUIScrollBar), nameof(GUIScrollBar.DraggingBar)).Invoke(null, new object[] { null });
        panel.RemoveFromGUIUpdateList();
        panel.RectTransform.Parent = null;
        panel = null; slider = null; editing = null; readout = null; text = null;
    }

    private static bool SetLength(float value)
    {
        if (!Selected(editing) || GameMain.Instance.Paused) return false;
        editing.Target = Target(value);
        slider.BarScroll = (editing.Target - Min) / (Max - Min);
        return true;
    }

    private static void CreatePanel(Line l)
    {
        editing = l;
        scale = GUI.Scale;
        var box = new RectTransform(new Point(GUI.IntScale(410), GUI.IntScale(126)), GUI.Canvas, Anchor.TopCenter)
            { RelativeOffset = new Vector2(0, .12f) };
        panel = new GUIFrame(box);
        readout = new GUITextBlock(new RectTransform(new Vector2(.94f, .30f), box, Anchor.TopCenter), "",
            textAlignment: Alignment.Center) { AutoScaleHorizontal = true };
        slider = new GUIScrollBar(new RectTransform(new Vector2(.90f, .20f), box, Anchor.Center)
            { RelativeOffset = new Vector2(0, -.08f) }, .09f, isHorizontal: true)
        {
            Step = Step / (Max - Min), BarScroll = (l.Target - Min) / (Max - Min),
            ToolTip = Ptc.L("ptc.ui.length_hint", "0.5 m per step, up to 2 m/s."),
            OnMoved = (_, value) => SetLength(Min + value * (Max - Min))
        };
        void Button(Anchor anchor, string label, float value)
        {
            _ = new GUIButton(new RectTransform(new Vector2(.44f, .32f), box, anchor)
                { RelativeOffset = new Vector2(.04f, .065f) }, label) { OnClicked = (_, _) => SetLength(value) };
        }
        Button(Anchor.BottomLeft, Ptc.L("ptc.ui.reel", "Reel in"), Min);
        Button(Anchor.BottomRight, Ptc.L("ptc.ui.payout", "Pay out"), Max);
    }

    internal static void Gui()
    {
        if (pinned != null && (pinned.ParentInventory.Owner is not Character pet ||
            pet != Character.Controlled && pet != Character.Controlled?.SelectedCharacter || MountedGear(pet) != pinned.Item)) CloseSocket();
        Line selected = null;
        if (InRound && Acting(Character.Controlled))
            foreach (var item in Character.Controlled.HeldItems)
                if (byControl.TryGetValue(item, out var line) && Selected(line)) { selected = line; break; }
        if (editing != selected || scale != GUI.Scale) ClosePanel();
        if (selected == null) return;
        if (panel == null) CreatePanel(selected);
        string state = selected.Blocked ? Ptc.L("ptc.ui.blocked", "Blocked") : selected.Taut ? Ptc.L("ptc.ui.taut", "Taut") : Ptc.L("ptc.ui.slack", "Slack");
        string label = $"{state}   {Ptc.L("ptc.ui.target", "Target")} {selected.Target:0.0} m   {Ptc.L("ptc.ui.paid_out", "Paid out")} {selected.Paid:0.00} m   {Ptc.L("ptc.ui.span", "Span")} {selected.Distance:0.00} m";
        if (label != text) readout.Text = text = label;
        panel.AddToGUIUpdateList();
    }

    internal static void Draw(SpriteBatch batch)
    {
        if (!InRound || batch == null) return;
        var cam = GameMain.GameScreen.Cam;
        foreach (var l in lines)
        {
            if (!l.Linked || !Live(l.Gear) || !Live(l.Control) || l.Pet.Removed || l.Holder.Removed) continue;
            var a = AnchorBody(l.Pet);
            var b = AnchorBody(l.Holder);
            if (a == null || b == null) continue;
            Vector2 start = cam.WorldToScreen(a.DrawPosition), end = cam.WorldToScreen(b.DrawPosition);
            if (!Finite(start) || !Finite(end)) continue;
            float sag = Math.Min(55f, Math.Max(0f, l.Paid - l.Distance) * 20f) * cam.Zoom;
            var color = l.Blocked ? Color.OrangeRed : l.Taut ? Color.Gold : Color.LightSkyBlue;
            var prev = start;
            for (int j = 1; j <= 16; j++)
            {
                float t = j / 16f;
                var next = Vector2.Lerp(start, end, t) + Vector2.UnitY * (4f * sag * t * (1f - t));
                if ((!l.Blocked || j % 2 != 0) && Vector2.DistanceSquared(prev, next) > .01f)
                {
                    GUI.DrawLine(batch, prev, next, Color.Black * .72f, width: 4f * GUI.Scale);
                    GUI.DrawLine(batch, prev, next, color, width: 2f * GUI.Scale);
                }
                prev = next;
            }
        }
    }
}
