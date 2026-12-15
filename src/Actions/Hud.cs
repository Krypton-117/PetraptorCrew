using System;
using System.Collections.Generic;
using System.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using Barotrauma.Plugins;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using static PetraptorCrew.Ptc;

namespace PetraptorCrew;

internal static partial class Actions
{
    private static Character subject, candidate, viewer, sonarUser;
    private static GUIFrame window;
    private static GUITextBlock title, hint;
    private static GUIButton next, roar, follow, leaderChoice, ordersButton, close, stance;
    private static readonly Dictionary<string, GUIButton> orders = new();
    private static bool expanded, swallowShoot, archiveOnly;
    private static ISimpleHookService escapeHooks;
    private static string picking;
    private static float quiet, rosterRefresh;
    private static int width, row;
    private static double sonarUntil;

    // Legacy action bindings stay inert, even in campaigns that saved J/K or a custom key.
    internal static void Save()
    {
        if (!Ptc.Active || Ptc.Store.Element("actions") is not { } section) return;
        section.Attribute("panel_key")?.Remove();
        section.Attribute("roar_key")?.Remove();
    }

    private static bool HasRoster() => Selectable(subject) || Memories().Any();
    private static bool OwnEscape() => expanded && Ptc.Active && viewer == Character.Controlled &&
        Alive(viewer) && HasRoster() && !OtherInterface(viewer);

    private static void RegisterEscape()
    {
        if (escapeHooks != null) return;
        var hooks = PluginServiceProvider.GetService<ISimpleHookService>();
        hooks.RegisterHook<PluginHandleEscapeKeyDelegate>(OwnEscape);
        escapeHooks = hooks;
    }

    internal static bool CanUseBar(Character c) => Ptc.Active && c == viewer && c == Character.Controlled &&
        Able(c) && !expanded && !OtherInterface(c);

    internal static bool OpenOrders(Character c)
    {
        if (!CanUseBar(c) || !HasRoster()) return false;
        if (Selectable(c)) Select(c);
        if (!Selectable(subject)) memorial = 0;
        swallowShoot = true;
        ToggleWindow();
        return true;
    }

    // Raptors share the device row. Humans get a compact command button anchored to their actual slots.
    private static void HumanOrders()
    {
        if (Ptc.Is(viewer) || !CanUseBar(viewer) || !HasRoster() || !CharacterHUD.ShouldDrawInventory(viewer) ||
            viewer.Inventory?.visualSlots is not { Length: > 0 } slots) return;
        int left = GameMain.GraphicsWidth, right = 0, top = GameMain.GraphicsHeight;
        for (int i = 0; i < slots.Length; i++)
        {
            var slot = slots[i];
            if (slot == null || viewer.Inventory.HideSlot(i) || slot.Rect.Width <= 0) continue;
            var r = slot.Rect;
            r.Location += slot.DrawOffset.ToPoint();
            if (r.Center.Y < GameMain.GraphicsHeight / 2 || r.Center.X < 0 || r.Center.X >= GameMain.GraphicsWidth) continue;
            left = Math.Min(left, r.Left); right = Math.Max(right, r.Right);
            top = Math.Min(top, r.Top - slot.EquipButtonRect.Height);
        }
        if (left >= right) return;
        var size = new Point(GUI.IntScale(102), GUI.IntScale(32));
        if (ordersButton == null)
        {
            ordersButton = new GUIButton(new RectTransform(size, GUI.Canvas, Anchor.TopLeft), "")
                { OnClicked = (_, _) => OpenOrders(viewer), ClickSound = GUISoundType.UISwitch };
            ordersButton.TextBlock.AutoScaleHorizontal = ordersButton.TextBlock.AutoScaleVertical = true;
        }
        ordersButton.Text = Selectable(subject) ? L("ptc.ui.orders_title", "Raptor orders") : L("ptc.ui.memorial", "Memorial");
        ordersButton.RectTransform.NonScaledSize = size;
        ordersButton.RectTransform.AbsoluteOffset = new Point(Math.Clamp((left+right-size.X)/2, 0, GameMain.GraphicsWidth-size.X),
            Math.Max(0, top - size.Y - GUI.IntScale(8)));
        ordersButton.AddToGUIUpdateList();
    }

    private static void SonarHud(ItemComponent __instance, Character character, float deltaTime)
    {
        if (!Managed(character) || !CollarDevice(character, __instance.Item) ||
            __instance.Item.Prefab.Identifier != "handheldsonar") return;
        sonarUser = character;
        sonarUntil = Timing.TotalTime + Math.Max(.08, 2 * deltaTime);
    }

    // A top-right hint also lives in GUIMessageBox.MessageBoxes. Blocking on VisibleBox
    // disabled both aiming and orders even when the cursor was nowhere near that hint.
    private static bool ModalOpen()
    {
        foreach (var entry in GUIMessageBox.MessageBoxes)
        {
            if (!entry.Visible) continue;
            if (entry is GUIMessageBox box && (box.Closed || !ActionInput.Blocks(box.MessageBoxType))) continue;
            return true;
        }
        return false;
    }

    private static bool OtherInterface(Character c) => GameMain.Instance.Paused || GUI.DisableHUD || CharacterHUD.HideHUD ||
        GUI.InputBlockingMenuOpen || ModalOpen() || Character.DisableControls || CrewManager.IsCommandInterfaceOpen ||
        ConversationAction.IsDialogOpen || GUI.KeyboardDispatcher.Subscriber != null || CharacterHealth.OpenHealthWindow != null ||
        Inventory.DraggingItems.Count > 0 || Inventory.DraggingInventory != null || c.SelectedCharacter != null ||
        c.SelectedItem != null || c.ShowInteractionLabels || (c == sonarUser && Timing.TotalTime <= sonarUntil);

    private static bool OverUI() => Inventory.IsMouseOnInventory || GUI.MouseOn != null;
    private static bool InputBusy(Character c) => c != viewer || expanded || quiet > 0 || OtherInterface(c) || OverUI();
    private static bool Selectable(Character c) => Alive(c) && Ptc.Is(c) && Ptc.Crew(c);

    private static Character Next(IEnumerable<Character> list, Character current, Func<Character, bool> valid)
    {
        Character first = null;
        bool found = false;
        foreach (var c in list)
        {
            if (!valid(c)) continue;
            if (found) return c;
            first ??= c;
            found = current == c;
        }
        return first;
    }
    private static Character NextLeader(Character current) => Next(GameMain.GameSession.CrewManager.GetCharacters(),
        current, c => ValidLeader(subject, c));
    private static void Select(Character c)
    {
        subject = c;
        squadMode=false;memorial=-1;
        candidate = null;
        if (subject != null)
        {
            var saved = Ptc.Find(Ptc.Get(c).FollowId);
            candidate = ValidLeader(c, saved) ? saved : ValidLeader(c, viewer) ? viewer : NextLeader(null);
        }
        CancelPicker();
    }

    private static void CancelPicker()
    {
        if (picking != null) RemoveHud();
        picking = null;
        quiet = .15f;
    }

    private static void ToggleWindow()
    {
        if (expanded) CloseWindow();
        else { expanded = true; CancelPicker(); }
    }

    private static void CloseWindow()
    {
        expanded = false;
        CancelPicker();
        RemoveHud();
    }

    private static void Cast(Character pet)
    {
        if (Selectable(pet) && Able(pet) && Ptc.Has(pet, "p6") && Ptc.Get(pet).RoarLeft <= 0 &&
            !OtherInterface(viewer)) Ptc.Roar(pet);
    }

    private static void UpdateInterface(float dt)
    {
        quiet = Math.Max(0, quiet - dt);
        var player = Character.Controlled;
        if (viewer != player || (rosterRefresh -= dt) <= 0 || subject?.Removed == true || subject?.IsDead == true)
        {
            rosterRefresh = .35f;
            if (viewer != player)
            {
                CloseWindow();
                viewer = player;
                swallowShoot = true;
                Select(Selectable(player) ? player : Selectable(subject) ? subject : Next(Ptc.All, null, Selectable));
            }
            else if (!Selectable(subject) && (subject != null || Ptc.Partners.Count > 0)) Select(Next(Ptc.All, null, Selectable));
            if (subject != null && !ValidLeader(subject, candidate)) candidate = NextLeader(null);
            if (HasRoster()) RegisterEscape();
        }
        if (!Alive(viewer) || !HasRoster() || OtherInterface(viewer) || (picking != null && !Selectable(subject)))
        {
            if (expanded) CloseWindow();
            return;
        }
        if (picking != null)
        {
            if (PlayerInput.SecondaryMouseButtonDown() || PlayerInput.KeyHit(Keys.Escape)) { CancelPicker(); return; }
            if (quiet <= 0 && !OverUI() && PlayerInput.PrimaryMouseButtonClicked()) ConfirmTarget();
            return;
        }
        if (expanded && PlayerInput.KeyHit(Keys.Escape)) { CloseWindow(); return; }
    }

    private static void ConfirmTarget()
    {
        Vector2 world = GameMain.GameScreen.Cam.ScreenToWorld(PlayerInput.MousePosition);
        if (picking is "goto" or "patrol") DispatchOrder(picking, point: world);
        else if (picking == "breach")
        {
            if (!OrderBreach(world))
            {
                Message(subject,L("ptc.ui.select_obstacle", "Choose a destructible, non-allied obstacle"));
                return;
            }
        }
        else
        {
            Character target = null;
            float nearest = 130 * 130;
            foreach (var c in Nearby(world, 130))
            {
                float d = Vector2.DistanceSquared(c.WorldPosition, world);
                if (d > nearest || !Specific(subject,picking,c) || !SameArea(subject,c) || (!viewer.CanSeeTarget(c) && !subject.CanSeeTarget(c))) continue;
                target = c;
                nearest = d;
            }
            if (target == null) { Message(subject, L("ptc.ui.select_target", "Choose a visible target in this area")); return; }
            DispatchOrder(picking, target);
        }
        CloseWindow();
    }

    private static string Label(string key) => key switch
    {
        "follow" => L("ptc.ui.follow", "Follow"), "stay" => L("ptc.ui.hold", "Hold"), "return" => L("ptc.ui.return", "Return"),
        "attack" => L("ptc.ui.attack", "Attack"), "goto" => L("ptc.ui.goto", "Go to"), "roam" => L("ptc.ui.roam", "Roam"),
        "guard" => L("ptc.ui.guard", "Guard"), "patrol" => L("ptc.ui.patrol", "Patrol"),
        "eat" => L("ptc.ui.eat", "Eat"), "avoid" => L("ptc.ui.avoid", "Avoid"),
        "breach" => L("ptc.ui.breach", "Breach"),
        "passive" => L("ptc.ui.passive", "Passive"), "aggressive" => L("ptc.ui.aggressive", "Aggressive"), _ => L("ptc.ui.defensive", "Defensive")
    };

    private static void StartPicking(string order)
    {
        // Free the whole playfield, including the area under the centre of the dialog.
        RemoveHud();
        picking = order;
    }

    private static void BuildHud(int w, int h)
    {
        RemoveHud();
        archiveOnly = !Selectable(subject);
        width = w;
        row = h;
        if (picking != null)
        {
            window = new GUIFrame(new RectTransform(new Point(w, h), GUI.Canvas, Anchor.Center)
                { AbsoluteOffset = new Point(0, GameMain.GraphicsHeight / 4) }) { CanBeFocused = false };
            hint = new GUITextBlock(new RectTransform(new Vector2(.97f, 1f), window.RectTransform, Anchor.Center), "",
                textAlignment: Alignment.Center) { AutoScaleHorizontal = true, CanBeFocused = false };
            return;
        }
        window = new GUIFrame(new RectTransform(Vector2.One, GUI.Canvas, Anchor.Center), "GUIBackgroundBlocker");
        int pad = Math.Max(4, h / 4);
        var card = new GUIFrame(new RectTransform(new Point(w + 2 * pad, (archiveOnly ? 3 : 9) * h + 2 * pad), window.RectTransform, Anchor.Center));
        RectTransform CellRect(int x, int y, int span)
        {
            int gap = Math.Max(2, h / 16);
            return new RectTransform(new Point(w * span / 12 - gap * 2, h - gap * 2), card.RectTransform)
                { AbsoluteOffset = new Point(pad + w * x / 12 + gap, pad + y * h + gap) };
        }
        GUIButton Button(int x, int y, int span, string text, Action run)
        {
            var button = new GUIButton(CellRect(x, y, span), text);
            button.TextBlock.AutoScaleHorizontal = button.TextBlock.AutoScaleVertical = true;
            button.OnClicked = (_, _) =>
            {
                if (!expanded || picking != null || !Ptc.Active || !HasRoster() || archiveOnly == Selectable(subject) || viewer != Character.Controlled ||
                    !Alive(viewer) || OtherInterface(viewer)) return false;
                CancelPicker();
                run();
                return true;
            };
            return button;
        }
        title = new GUITextBlock(CellRect(0, 0, 9), "", textAlignment: Alignment.Center, font: GUIStyle.SubHeadingFont)
            { AutoScaleHorizontal = true, AutoScaleVertical = true };
        close = Button(9, 0, 3, "", CloseWindow);
        int recordRow = archiveOnly ? 1 : 7;
        journal = Button(0, recordRow, 12, "", () => { if (++memorial >= Memories().Count()) memorial = archiveOnly ? 0 : -1; });
        journal.ToolTip = L("ptc.ui.records_hint", "Click to cycle through service and memorial records");
        detail = new GUITextBlock(CellRect(0, recordRow + 1, 12), "", textAlignment: Alignment.Center, font: GUIStyle.SmallFont)
            { AutoScaleHorizontal = true, AutoScaleVertical = true };
        if (archiveOnly) { memorial = 0; return; }
        next = Button(0, 1, 3, L("ptc.ui.next", "Next"), () => Select(Next(Ptc.All, subject, Selectable)));
        leaderChoice = Button(3, 1, 6, "", () => candidate = NextLeader(candidate));
        follow = orders["follow"] = Button(9, 1, 3, Label("follow"), () => DispatchOrder( "follow", candidate));
        int col = 0;
        foreach (string key in new[] { "stay", "return", "roam" })
        {
            orders[key] = Button(col, 2, 4, Label(key), () => DispatchOrder( key));
            col += 4;
        }
        orders["goto"] = Button(0, 3, 4, Label("goto"), () => StartPicking("goto"));
        orders["attack"] = Button(4, 3, 4, Label("attack"), () => StartPicking("attack"));
        stance = Button(8, 3, 4, "", () => DispatchStance(Ptc.Get(subject).Stance switch
            { "passive" => "defensive", "defensive" => "aggressive", _ => "passive" }));
        stance.ToolTip = L("ptc.ui.stance_hint", "Cycle engagement rules independently of orders");
        orders["breach"] = Button(0, 4, 4, Label("breach"), () => StartPicking("breach"));
        orders["breach"].ToolTip = L("ptc.ui.breach_hint", "Only the selected obstacle. Allied vessels excluded.");
        roar = Button(4, 4, 8, "", () => Cast(subject));
        roar.ToolTip = L("ptc.ui.roar_hint", "Wild roar can stun allies too");
        group=Button(0,5,3,"",()=>{var p=Get(subject);p.Squad=(p.Squad+1)%4;squadMode=p.Squad!=0;});
        scope=Button(3,5,3,"",()=>squadMode=!squadMode);
        Button(6,5,3,L("ptc.ui.rally", "Rally"),()=>DispatchOrder("rally"));
        orders["guard"] = Button(0,6,3,Label("guard"),()=>DispatchOrder("guard",candidate));
        orders["patrol"] = Button(3,6,3,Label("patrol"),()=>StartPicking("patrol"));
        orders["eat"] = Button(6,6,3,Label("eat"),()=>StartPicking("eat"));
        orders["avoid"] = Button(9,6,3,Label("avoid"),()=>StartPicking("avoid"));
        Button(9,5,3,L("ptc.ui.withdraw", "Withdraw"),()=>DispatchOrder("retreat"));
    }

    internal static void Gui()
    {
        if (!expanded) { HumanOrders(); return; }
        if (!Ptc.Active || !HasRoster() || !Alive(viewer) || viewer != Character.Controlled || OtherInterface(viewer))
        {
            CloseWindow();
            return;
        }
        int w = Math.Min(GUI.IntScale(560), GameMain.GraphicsWidth * 9 / 10);
        int h = Math.Min(GUI.IntScale(44), GameMain.GraphicsHeight / 11);
        if (window == null || width != w || row != h || archiveOnly == Selectable(subject)) BuildHud(w, h);
        var map = GameSettings.CurrentConfig.KeyMap.Bindings;
        if (picking != null)
        {
            hint.Text = subject.Name + " · " + Label(picking) +
                L("ptc.ui.pick_hint", " · LMB confirm, RMB or Esc cancel");
            window.AddToGUIUpdateList(order: 1);
            return;
        }
        close.Text = L("ptc.ui.close", "Close");
        if (archiveOnly)
        {
            title.Text = L("ptc.ui.memorial", "Memorial");
            RefreshRecord(null);
            window.AddToGUIUpdateList(order: 1);
            return;
        }
        var p = Ptc.Get(subject);
        RefreshSquad(p);
        title.Text = subject.Name + " · " + Label(p.Order) + (State(subject).Holding ? L("ptc.ui.escort_wait", " · Waiting for escort") : "");
        title.ToolTip = map[InputType.Aim].Name + " + " + map[InputType.Shoot].Name +
            L("ptc.ui.combat_hint", "   Bite, Shift to ram, kick on land while carrying");
        next.Enabled = Ptc.Partners.Count > 1;
        leaderChoice.Text = L("ptc.ui.leader", "Leader  ›  ") + (candidate?.Name ?? "—");
        orders["guard"].Enabled = follow.Enabled = ValidLeader(subject, candidate);
        foreach (var pair in orders) pair.Value.Selected = pair.Key == p.Order;
        stance.Text = L("ptc.ui.stance", "Stance · ") + Label(p.Stance);
        bool learned = Ptc.Has(subject, "p6");
        roar.Enabled = learned && Able(subject) && p.RoarLeft <= 0;
        roar.Text = !learned ? L("ptc.ui.roar_locked", "Wild roar · Not learned") : L("ptc.ui.roar", "Wild roar") +
            (p.RoarLeft > 0 ? " · " + Math.Ceiling(p.RoarLeft) + " s" : "");
        window.AddToGUIUpdateList(order: 1);
    }

    private static void RemoveHud()
    {
        if (window == null) return;
        if (GUI.IsMouseOn(window)) GUI.ForceMouseOn(null);
        window.Visible = false;
        window.RemoveFromGUIUpdateList();
        window.RectTransform.Parent = null;
        window = null;
        title = hint = null;
        next = roar = follow = leaderChoice = close = stance = null;
        orders.Clear();
    }

    private static void ResetInterface()
    {
        CloseWindow();
        escapeHooks?.DeregisterHook<PluginHandleEscapeKeyDelegate>(OwnEscape);
        escapeHooks = null;
        subject = candidate = viewer = sonarUser = null;
        swallowShoot = archiveOnly = false;
        if (ordersButton != null)
        {
            if (GUI.IsMouseOn(ordersButton)) GUI.ForceMouseOn(null);
            ordersButton.RemoveFromGUIUpdateList();
            ordersButton.RectTransform.Parent = null;
            ordersButton = null;
        }
        quiet = rosterRefresh = 0;
        sonarUntil = 0;
    }
}
