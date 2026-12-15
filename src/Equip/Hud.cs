using System;
using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace PetraptorCrew;

internal static partial class Equip
{
    private const int Sense = 0, Home = 1, Lamp = 2, Ping = 3, Roar = 4, Drive = 5, Orders = 6, FreeCall = 7;
    private static readonly GUIButton[] bar = new GUIButton[FreeCall + 1];
    private static readonly GUIImage[] glyphs = new GUIImage[FreeCall + 1];
    private static GUITextBlock charge, cooldown, hearingStatus;
    private static bool statusWater;
    private static Item hudMotor;
    private static int hudMask, lastCharge = -2, lastCooldown = -1;
    private static Item hudLamp, hudSonar, hudCollar;
    private static Character hudOwner, panelOwner;
    private static ItemComponent panel;
    private static int iconSize;

    private static void InstallHud(Harmony h)
    {
        var inv = typeof(CharacterInventory);
        Patch(h, typeof(Inventory), nameof(Inventory.UpdateDragging), postfix: nameof(PrunePanels));
        Patch(h, typeof(Inventory), nameof(Inventory.UpdateSubInventory), postfix: nameof(UpdateNested));
        Patch(h, typeof(Inventory), nameof(Inventory.DrawSubInventory), postfix: nameof(DrawNested));
        Patch(h, typeof(Inventory), "GetSubInventoryHoverArea", postfix: nameof(ExtendHover));
        Patch(h, inv, nameof(CharacterInventory.HideSlot), prefix: nameof(VisibleSlot));
        Patch(h, inv, nameof(CharacterInventory.CreateSlots), postfix: nameof(Arrange));
        Patch(h, inv, nameof(CharacterInventory.Update), prefix: nameof(Arrange));
        Patch(h, inv, nameof(CharacterInventory.DrawOwn), postfix: nameof(SlotLabels));
    }

    private static bool VisibleSlot(CharacterInventory __instance, int i, ref bool __result)
    {
        if (i < Right || i > 9 || !Ptc.Active || __instance.Owner is not Character c || !Managed(c)) { return true; }
        int visibleMouth = __instance.GetItemAt(Right) == null && __instance.GetItemAt(Left) != null ? Left : Right;
        __result = i < FirstGear && i != visibleMouth;
        return false;
    }

    private static void Arrange(CharacterInventory __instance)
    {
        var inv = __instance;
        if (!Ptc.Active || inv.Owner is not Character c || !Managed(c) || inv.visualSlots is not { Length: 10 } slots ||
            slots[9] == null || (c != Character.Controlled && c != Character.Controlled?.SelectedCharacter)) { return; }
        int gap = Math.Max(2, GUI.IntScale(5));
        int width = slots[0].Rect.Width, height = slots[0].Rect.Height;
        int pitch = width + gap;
        if (width <= 0 || height <= 0) { return; }
        bool selected = c != Character.Controlled;
        // Preserve the game's portrait/health margins. When looting or treating a pet, the other
        // character's inventory occupies the opposite half and we keep the original left/right split.
        int right = HUDLayoutSettings.BottomRightInfoArea.Left;
        int bottom = GameMain.GraphicsHeight - height - gap * 2 - Inventory.ContainedIndicatorHeight;
        int top = bottom - height - gap * 2 - Inventory.ContainedIndicatorHeight - slots[0].EquipButtonRect.Height;
        int gearX = Math.Max(gap, right - 4 * pitch);
        bool split = selected || inv.CurrentLayout != CharacterInventory.Layout.Default || gearX < 6 * pitch;
        int start = selected ? gap * 3 : Math.Max(gap, Math.Min((GameMain.GraphicsWidth - 5 * pitch) / 2, gearX - 5 * pitch - gap));
        if (split && !selected) { start = Math.Max(gap, right - 5 * pitch); }
        if (split) { gearX = start; }
        for (int i = 0; i < slots.Length; ++i)
        {
            int x = i < FirstGear ? start + Math.Min(i, Right) * pitch : gearX + (i - FirstGear) * pitch;
            int y = i >= FirstGear && split ? top : bottom;
            var slot = slots[i];
            slot.Rect.Location = new Point(x, y);
            slot.InteractRect = slot.Rect;
            slot.InteractRect.Inflate(gap / 2, gap / 2);
            slot.SubInventoryDir = -1;
            slot.DrawOffset = Vector2.Zero;
            inv.SlotPositions[i] = new Vector2(x, y);
        }
    }

    private static void SlotLabels(CharacterInventory __instance, SpriteBatch spriteBatch)
    {
        if (!Ptc.Active || __instance.Owner is not Character c || !Managed(c) || __instance.visualSlots == null ||
            (!__instance.AccessibleWhenAlive && !c.IsDead && !__instance.AccessibleByOwner)) { return; }
        for (int i = Right; i <= 9; ++i)
        {
            if (__instance.HideSlot(i) || __instance.GetItemAt(i) != null) { continue; }
            var slot = __instance.visualSlots[i];
            var r = slot.Rect;
            r.Location += slot.DrawOffset.ToPoint();
            string text = i switch
            {
                Right or Left => Ptc.L("ptc.ui.mouth", "Mouth"),
                6 => Ptc.L("ptc.ui.armor", "Armor"),
                7 => Ptc.L("ptc.ui.pack", "Pack"),
                8 => Ptc.L("ptc.ui.collar", "Collar"),
                _ => Ptc.L("ptc.ui.tether", "Tether")
            };
            // Keep the native slot border, mouse highlight and drag feedback. Cover only the
            // text area of the human slot glyph and fit both languages to the current slot size.
            var font = GUIStyle.SmallFont;
            var size = font.MeasureString(text);
            int pad = Math.Max(1, GUI.IntScale(2));
            if (size.X <= 0 || size.Y <= 0 || Math.Min(r.Width, r.Height) <= 4 * pad) { continue; }
            float scale = Math.Min(1f, Math.Min((r.Width - 4 * pad) / size.X, (r.Height - 4 * pad) / size.Y));
            var pos = (r.Center.ToVector2() - size * (scale / 2)).ToPoint();
            var shade = new Rectangle(pos, (size * scale).ToPoint());
            shade.Inflate(pad, pad);
            GUI.DrawRectangle(spriteBatch, shade, GUIStyle.ColorInventoryBackground, isFilled: true);
            Color color = slot.MouseOn() ? GUIStyle.TextColorBright : GUIStyle.TextColorNormal;
            font.DrawString(spriteBatch, text, pos.ToVector2(), color, 0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
        }
    }

    private static bool ShowStatus(Character c) => c != null && c == HearingOwner() && Managed(c) &&
        !GUI.DisableHUD && CharacterHUD.ShouldDrawInventory(c) && c.SelectedCharacter == null &&
        c.SelectedItem == null && CharacterHealth.OpenHealthWindow == null;

    private static bool CanShow(Character c) => ShowStatus(c) && Ready(c);

    private static void AddControls()
    {
        var c = Character.Controlled;
        if (!ShowStatus(c) || c.Inventory.visualSlots is not { Length: 10 } slots || slots[9] == null || slots[0].Rect.Width < 1)
        {
            ResetControls();
            return;
        }
        var collar = Ptc.ItemAt(c, "collar") is { Condition: > 0 } equipped ? equipped : null;
        Item lamp = Device(collar, 0), sonar = Device(collar, 1), motor = Device(collar, 2);
        int mask = 1 | (Ptc.Has(c, "e2") ? 2 : 0) | (Ptc.Has(c, "p6") ? 4 : 0);
        int gap = Math.Max(2, GUI.IntScale(4));
        var first = slots[0].Rect;
        int right = slots[Right].Rect.Right;
        int width = right - first.Left;
        if (width <= 0) { ResetControls(); return; }
        int controls = 2 + (lamp != null ? 1 : 0) + (sonar != null ? 1 : 0) + (motor != null ? 1 : 0)
            + (mask & 1) + ((mask >> 1) & 1) + ((mask >> 2) & 1);
        int maxSize = Math.Min(GUI.IntScale(54), first.Height);
        // Prefer a second row to squeezing two-character labels below a native slot's width.
        int minCell = Math.Min(first.Height, Math.Max(32, GUI.IntScale(36)));
        int across = Math.Max(1, Math.Min(controls, (width + gap) / (minCell + gap)));
        int rows = (controls + across - 1) / across;
        across = (controls + rows - 1) / rows;
        int size = Math.Max(1, Math.Min(maxSize, (width + gap) / across - gap));
        if (hudOwner != c || hudCollar != collar || lamp != hudLamp || sonar != hudSonar || motor != hudMotor || hudMask != mask || iconSize != size)
        {
            if (panel != null && (panel.Item != sonar || panelOwner != c || hudCollar != collar)) { ClosePanel(); }
            RemoveButtons();
            hudOwner = c;
            hudCollar = collar;
            hudLamp = lamp;
            hudSonar = sonar;
            hudMotor = motor;
            hudMask = mask;
            iconSize = size;
            TextButton(Orders, Ptc.L("ptc.ui.orders", "Orders"), Ptc.L("ptc.ui.records", "Raptor orders · Pack and service records"),
                (_, _) => Ptc.OpenOrders(hudOwner));
            TextButton(Sense, Ptc.L("ptc.ui.sense", "Sense"), Ptc.L("ptc.ui.sense_hint", "Senses · Red thermal cues for hidden living beings within 10 m on land. Underwater, sounds and echoes appear only at screen edges"), ToggleSense);
            bar[Sense].SelectedColor = new Color(163, 75, 69);
            bar[Sense].SelectedTextColor = Color.White;
            TextButton(FreeCall, Ptc.L("ptc.ui.call", "Call"), Ptc.L("ptc.ui.call_hint", "Call · Hold to repeat. Underwater calls emit a pulse. Enable senses for bearings"), ReleaseCall);
            bar[FreeCall].PlaySoundOnSelect = false;
            bar[FreeCall].OnButtonDown = PressCall;
            statusWater = c.AnimController.InWater;
            hearingStatus = new GUITextBlock(new RectTransform(new Point(width, GUI.IntScale(20)), GUI.Canvas, Anchor.TopLeft),
                HearingText(statusWater), textAlignment: Alignment.Center, font: GUIStyle.SmallFont)
                { CanBeFocused = false, Shadow = true };
            FitLabel(hearingStatus);
            if ((mask & 2) != 0) { MakeButton(Home, "e2", null, ToggleSense, Ptc.L("ptc.ui.homing_hint", "Homing Instinct · Sense your main submarine")); }
            if (lamp != null) { MakeButton(Lamp, null, lamp, ToggleLamp, Ptc.L("ptc.ui.light_hint", "Toggle flashlight")); }
            if (sonar != null) { MakeButton(Ping, null, sonar, TogglePanel, Ptc.L("ptc.ui.sonar_hint", "Toggle handheld sonar panel")); }
            if ((mask & 4) != 0) { MakeButton(Roar, "p6", null, UseRoar, Ptc.L("ptc.ui.roar_allies", "Wild Roar · Also stuns allies")); }
            if (motor != null) { MakeButton(Drive, null, motor, null, Ptc.L("ptc.ui.scooter_hint", "Scooter · Hold Shift while swimming")); }
        }
        int firstY = Math.Min(first.Top, slots[FirstGear].Rect.Top) - slots[0].EquipButtonRect.Height - gap - rows * (size + gap);
        hearingStatus.RectTransform.AbsoluteOffset = new Point(first.Left, Math.Max(0, firstY - GUI.IntScale(22)));
        if (statusWater != c.AnimController.InWater)
        {
            statusWater = c.AnimController.InWater;
            hearingStatus.Text = HearingText(statusWater);
        }
        hearingStatus.AddToGUIUpdateList();
        int n = 0;
        var member = Ptc.Get(c);
        bool available = Ready(c) && Ptc.CanUseBar(c);
        for (int i = 0; i < bar.Length; ++i)
        {
            var button = bar[i];
            if (button == null) { continue; }
            int row = n / across, count = Math.Min(across, controls - row * across);
            int x = first.Left + (width + gap - count * (size + gap)) / 2 + (n % across) * (size + gap);
            button.RectTransform.AbsoluteOffset = new Point(x, Math.Max(0, firstY + row * (size + gap)));
            n++;
            button.Enabled = (available || i == Ping && panel != null) && (i != Roar || member.RoarLeft <= 0) &&
                (i != Lamp || Powered(lamp)) && (i != Ping || panel != null || Powered(sonar));
            button.Selected = i switch
            {
                Sense => member.Senses, Home => member.Homing, Lamp => lit.ContainsKey(lamp),
                FreeCall => Calls.Calling(c),
                Ping => panel != null, Drive => running.ContainsKey(motor), _ => false
            };
            if (glyphs[i] == null) { button.AddToGUIUpdateList(); continue; }
            glyphs[i].Color = i switch
            {
                Home when member.Homing => new Color(110, 194, 246),
                Lamp when !Powered(lamp) => Color.Gray, Ping when !Powered(sonar) => Color.Gray,
                Drive when !Powered(motor) || !c.AnimController.InWater => Color.Gray,
                Roar when member.RoarLeft > 0 => Color.Gray, _ => Color.White
            };
            if (i == Drive)
            {
                int percent = At(motor, 0) is { } cell ? Math.Clamp((int)Math.Ceiling(cell.ConditionPercentage), 0, 100) : -1;
                if (percent != lastCharge) { charge.Text = percent < 0 ? "—" : percent + "%"; lastCharge = percent; }
                charge.TextColor = Powered(motor) ? GUIStyle.TextColorBright : GUIStyle.Red;
            }
            if (i == Roar)
            {
                int seconds = (int)Math.Ceiling(member.RoarLeft);
                if (seconds != lastCooldown) { cooldown.Text = seconds > 0 ? seconds + "s" : ""; lastCooldown = seconds; }
            }
            button.AddToGUIUpdateList();
        }
        panel?.AddToGUIUpdateList();
    }

    private static string HearingText(bool water) => water ? Ptc.L("ptc.ui.hydrophone", "Hydrophone ×5") : Ptc.L("ptc.ui.eavesdrop", "Eavesdropping ×10");

    private static void TextButton(int index, string label, string tip, GUIButton.OnClickedHandler click)
    {
        var button = bar[index] = new GUIButton(new RectTransform(new Point(iconSize, iconSize), GUI.Canvas, Anchor.TopLeft), label)
            { OnClicked = click, ClickSound = GUISoundType.UISwitch, ToolTip = tip };
        // Native auto-fit only shrinks. It must see the final padding before measuring the text.
        FitLabel(button.TextBlock);
    }

    private static void FitLabel(GUITextBlock label)
    {
        label.Padding = Vector4.Zero;
        label.Font = GUIStyle.SmallFont;
        label.TextScale = 1f;
        label.AutoScaleHorizontal = label.AutoScaleVertical = true;
    }

    private static bool PressCall()
    {
        if (!CanShow(hudOwner) || !Ptc.CanUseBar(hudOwner)) { return false; }
        callPressed = true;
        pendingCaller = hudOwner;
        return true;
    }

    private static bool ReleaseCall(GUIButton button, object data)
    {
        // A full press starts on mouse-down. A click-only input (including the lab) starts here.
        if (!callPressed && !PressCall()) { return false; }
        callPressed = false;
        return true;
    }

    private static void MakeButton(int index, string talent, Item item, GUIButton.OnClickedHandler click, string tip)
    {
        var rect = new RectTransform(new Point(iconSize, iconSize), GUI.Canvas, Anchor.TopLeft);
        var button = bar[index] = new GUIButton(rect) { OnClicked = click, ClickSound = GUISoundType.UISwitch, ToolTip = tip };
        if (index == Drive) { button.OnClicked = (_, _) => false; button.PlaySoundOnSelect = false; button.HoverCursor = CursorState.Default; }
        if (index == Home) { button.SelectedColor = new Color(63, 118, 163); }
        var sprite = item == null ? TalentPrefab.TalentPrefabs[("ptc_" + talent).ToIdentifier()].Icon : item.Prefab.InventoryIcon ?? item.Sprite;
        glyphs[index] = new GUIImage(new RectTransform(new Vector2(index == Drive ? .63f : .80f), rect, index == Drive ? Anchor.TopCenter : Anchor.Center), sprite, scaleToFit: true) { CanBeFocused = false };
        if (index is Drive or Roar)
        {
            var label = new GUITextBlock(new RectTransform(new Vector2(1f, .53f), rect, Anchor.BottomCenter), index == Drive ? "100%" : "45s",
                textAlignment: Alignment.Center, font: GUIStyle.SmallFont) { CanBeFocused = false, TextColor = Color.White, Shadow = true };
            FitLabel(label);
            if (index == Drive) { charge = label; } else { cooldown = label; }
        }
    }

    private static bool ToggleSense(GUIButton button, object data)
    {
        if (!CanShow(hudOwner) || !Ptc.CanUseBar(hudOwner)) { return false; }
        var p = Ptc.Get(hudOwner);
        if (button == bar[Sense]) { p.Senses = !p.Senses; ClearReturns(); ClearEchoes(); sampleDelay = 0; }
        else if (button == bar[Home] && Ptc.Has(hudOwner, "e2")) { p.Homing = !p.Homing; }
        else { return false; }
        return true;
    }

    private static bool UseRoar(GUIButton button, object data)
    {
        if (!CanShow(hudOwner) || !Ptc.CanUseBar(hudOwner) || !Ptc.Has(hudOwner, "p6") || Ptc.Get(hudOwner).RoarLeft > 0) { return false; }
        Ptc.Roar(hudOwner);
        return true;
    }

    private static bool ToggleLamp(GUIButton button, object data)
    {
        if (!CanShow(hudOwner) || !Ptc.CanUseBar(hudOwner) || Ptc.ItemAt(hudOwner, "collar") != hudCollar || Device(hudCollar, 0) != hudLamp || hudCollar.Condition <= 0 || !Powered(hudLamp)) { return false; }
        bool on = hudCollar.HasTag(LampOn);
        SetFlag(hudCollar, LampOn, !on);
        return true;
    }

    private static bool TogglePanel(GUIButton button, object data)
    {
        if (panel != null) { ClosePanel(); return true; }
        if (!CanShow(hudOwner) || !Ptc.CanUseBar(hudOwner) || Ptc.ItemAt(hudOwner, "collar") != hudCollar ||
            Device(hudCollar, 1) != hudSonar || hudCollar.Condition <= 0 || !Powered(hudSonar)) { return false; }
        var sensor = hudSonar.GetComponentByName(SonarName);
        if (sensor?.GuiFrame == null) { return false; }
        panelOwner = hudOwner;
        panel = sensor;
        sonarMode.SetValue(sensor, hudSonar.HasTag(ActivePing) ? active : passive);
        return true;
    }

    private static void UpdatePanel(float dt)
    {
        if (panel == null) { return; }
        if (!CanShow(panelOwner) || Ptc.ItemAt(panelOwner, "collar") != hudCollar || hudCollar.Condition <= 0 ||
            panel.Item != Device(hudCollar, 1) || !Powered(panel.Item)) { ClosePanel(); return; }
        panel.UpdateHUD(panelOwner, dt, GameMain.GameScreen.Cam);
        RememberMode();
    }

    private static void RememberMode()
    {
        if (panel?.Item is { Removed: false } device) { SetFlag(device, ActivePing, active.Equals(sonarMode.GetValue(panel))); }
    }

    private static void DrawControls(SpriteBatch batch)
    {
        if (panel != null && CanShow(panelOwner)) { panel.DrawHUD(batch, panelOwner); }
    }

    private static void ClosePanel()
    {
        if (panel == null) { return; }
        RememberMode();
        if (!panel.Item.Removed) { sonarMode.SetValue(panel, passive); }
        if (panel.GuiFrame is { } frame)
        {
            if (GUI.IsMouseOn(frame)) { GUI.ForceMouseOn(null); }
            if (GUI.KeyboardDispatcher?.Subscriber is GUITextBox box && frame.IsParentOf(box)) { box.Deselect(); }
            frame.RemoveFromGUIUpdateList();
        }
        panel = null;
        panelOwner = null;
    }

    private static void RemoveButtons()
    {
        static void Remove(GUIButton button)
        {
            if (button == null) { return; }
            if (GUI.IsMouseOn(button)) { GUI.ForceMouseOn(null); }
            button.RemoveFromGUIUpdateList();
            button.RectTransform.Parent = null;
        }
        for (int i = 0; i < bar.Length; ++i) { Remove(bar[i]); bar[i] = null; glyphs[i] = null; }
        if (hearingStatus != null)
        {
            hearingStatus.RemoveFromGUIUpdateList();
            hearingStatus.RectTransform.Parent = null;
            hearingStatus = null;
        }
        callPressed = false;
        hudMask = 0;
        lastCharge = -2;
        lastCooldown = -1;
        charge = cooldown = null;
        hudLamp = hudSonar = hudCollar = hudMotor = null;
        hudOwner = null;
    }

    private static void ResetControls()
    {
        ClosePanel();
        RemoveButtons();
    }
}
