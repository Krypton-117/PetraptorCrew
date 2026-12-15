using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using Barotrauma;
using Barotrauma.Items.Components;
using FarseerPhysics;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using static PetraptorCrew.Ptc;

namespace PetraptorCrew;

internal static partial class Actions
{
    // Only round-local work in progress. Long-lived commands belong to Partner.
    private sealed class Actor
    {
        internal bool Manual, WasAble, HasAnchor, HeldAttack, HeldRam, Withdrawing;
        internal Character Enemy, Leader, Victim;
        internal Limb Strike;
        internal float Windup;
        internal IDamageable Obstacle;
        internal Vector2 ObstacleOffset;
        internal MapEntity BreachTarget;
        internal Vector2 BreachOffset;
        internal float BreachTime;
        internal double ImpactUntil;
        internal Submarine AnchorSub, ProgressSub, RouteSub;
        internal Vector2 Anchor, Progress;
        internal WayPoint Goal;
        internal IndoorsSteeringManager Nav;
        internal float Scan, Idle, Still, Travel, Warn, Replan, IgnoreFor;
        internal Character Ignore;
        internal readonly Passage Transit = new();
        internal readonly Dictionary<(AIState,float,float), Choice> Priorities = new();
        internal float LostTarget, Backoff;
        internal bool Holding, NativeStep;
        internal Character Avoiding;
        internal double AvoidStartDamage;
        internal int NativeUpdates;
        internal string Route, Command;
        internal float NoGain, BestDistance;
        internal readonly HashSet<WayPoint> Reached = new();
    }

    private static readonly Dictionary<Character, Actor> actors = new();
    private static readonly List<Character> obsolete = new();
    private static bool Managed(Character c) => Ptc.Active && Ptc.Is(c);
    private static bool Alive(Character c) => c != null && !c.Removed && !c.IsDead;
    private static bool Able(Character c) => Alive(c) && !c.IsIncapacitated && !c.IsUnconscious && c.Stun <= 0 && c.Enabled && c.AllowInput && !c.IsKnockedDownOrRagdolled && !c.IsForceRagdolled && !c.AnimController.Frozen;
    private static Actor State(Character c)
    {
        if (!actors.TryGetValue(c, out var a)) actors.Add(c, a = new Actor { Manual = c == Character.Controlled });
        return a;
    }

    internal static void Install(Harmony h)
    {
        void Patch(Type type, string method, string before, string after = null, string il = null)
        {
            MethodInfo original = AccessTools.DeclaredMethod(type, method) ?? throw new MissingMethodException(type.FullName, method);
            HarmonyMethod Hook(string name) => name == null ? null : new HarmonyMethod(typeof(Actions), name);
            h.Patch(original, prefix: Hook(before), postfix: Hook(after), transpiler: Hook(il));
        }
        InstallAnimal(h);
        InstallImpacts(h);
        InstallMouth(h);
        Patch(typeof(Character), "Control", nameof(Control));
        Patch(typeof(Character), "SetOrder", nameof(OrderReceived));
        Patch(typeof(Character), "get_CanInteract", null, nameof(Interaction));
        Patch(typeof(Character), "get_CanClimb", null, nameof(Interaction));
        h.Patch(AccessTools.DeclaredMethod(typeof(Character),nameof(Character.CanInteractWith),
            new[]{typeof(Item),typeof(float).MakeByRefType(),typeof(bool),typeof(bool)}),
            transpiler:new HarmonyMethod(typeof(Actions),nameof(ClimbingReach)));
        Patch(typeof(Character), "UpdateAll", null, il: nameof(CrewDistance));
        Patch(typeof(Character), "CanBeHealedBy", nameof(HealthAccess));
        Type fish = AccessTools.TypeByName("Barotrauma.FishAnimController") ?? throw new TypeLoadException("FishAnimController");
        Patch(fish, "UpdateAnim", null, il: nameof(ClimbingPose));
        Patch(typeof(Character), "get_AllowCustomInteract", null, nameof(CustomInteraction));
        Patch(typeof(PetBehavior), "Play", nameof(Play));
        Patch(typeof(Item), "TryInteract", nameof(Interact), nameof(DeniedPanel), il: nameof(Dispatch));
        Patch(typeof(Item), "GetComponentInteractionVisibility", nameof(ShowInteraction));
        Patch(typeof(ItemComponent), nameof(ItemComponent.HasRequiredItems), null, il: nameof(CredentialReader));
        Patch(typeof(ItemComponent), nameof(ItemComponent.HasAccess), null, il: nameof(CredentialReader));
        Patch(typeof(Item), "get_HasInGameEditableProperties", null, nameof(Editable));
        Patch(typeof(Item), "Use", nameof(Use));
        Patch(typeof(Item), "UseItemComponent", nameof(UseComponent));
        Patch(typeof(Item), "SecondaryUse", nameof(Use));
        Patch(typeof(Item), "ApplyTreatment", nameof(Treatment));
        Patch(typeof(ItemComponent), "ShouldDrawHUD", nameof(ComponentHud));
        Patch(typeof(ItemComponent), "UpdateHUD", nameof(SonarHud));
    }

    // Native interaction samples at +20 and -60 along the sprite axis. The fish
    // axis becomes horizontal as the capsule stands up, missing a 45-wide ladder.
    // Change only that axis on the ladder already held. Keep the native trigger,
    // line of sight, permissions, finite ladder ends and deselection checks.
    private static Vector2 GripAxis(Vector2 original,Character c,Item item) =>
        c.SelectedSecondaryItem==item && item!=null && c.IsClimbing && item.GetComponent<Ladder>()!=null && Managed(c)
            ? Vector2.UnitY : original;
    // A large fish can touch a panel with its head while its collider axis is still
    // outside human reach. Only extend the distance budget for a real nearby head.
    // Keep the native trigger, line of sight, button and card checks intact.
    private static float PanelReach(float original,Character c,Item item)
    {
        if(original<=0 || c!=Character.Controlled || !Managed(c) ||
            !(item.GetComponent<Door>() is { HasIntegratedButtons:true } || item.GetComponent<Controller>() is {} b && SimpleButton(b)) ||
            c.AnimController.GetLimb(LimbType.Head) is not { Removed:false,IsSevered:false,Disabled:false } head)return original;
        var r=item.InteractionRect;
        var near=Vector2.Clamp(head.WorldPosition,new Vector2(r.X,r.Y-r.Height),new Vector2(r.Right,r.Y));
        if(Vector2.DistanceSquared(near,head.WorldPosition)>original*original)return original;
        return original+Math.Min(100f,Vector2.Distance(c.WorldPosition,head.WorldPosition));
    }
    private static IEnumerable<CodeInstruction> ClimbingReach(IEnumerable<CodeInstruction> instructions)
    {
        var transform=AccessTools.DeclaredMethod(typeof(Vector2),nameof(Vector2.Transform),new[]{typeof(Vector2),typeof(Matrix)});
        var distance=AccessTools.PropertyGetter(typeof(Item),nameof(Item.InteractDistance));
        int sites=0,reads=0;
        foreach(var op in instructions)
        {
            yield return op;
            if(op.Calls(distance) && ++reads==2)
            {
                yield return new CodeInstruction(OpCodes.Ldarg_0);
                yield return new CodeInstruction(OpCodes.Ldarg_1);
                yield return new CodeInstruction(OpCodes.Call,AccessTools.DeclaredMethod(typeof(Actions),nameof(PanelReach)));
            }
            if(!op.Calls(transform))continue;
            sites++;
            yield return new CodeInstruction(OpCodes.Ldarg_0);
            yield return new CodeInstruction(OpCodes.Ldarg_1);
            yield return new CodeInstruction(OpCodes.Call,AccessTools.DeclaredMethod(typeof(Actions),nameof(GripAxis)));
        }
        if(sites!=1 || reads!=3)throw new MissingMethodException($"Unexpected interaction axis/reach counts {sites}/{reads}");
    }

    // Fish.UpdateAnim applies the horizontal walking angle even after UpdateClimbing.
    // Use the upright axis of the same capsule on a ladder. Leave the shared animation
    // parameters, the original angular controller and all contact filters untouched.
    private static float LadderAngle(float standing, AnimController anim) =>
        anim.IsClimbing && Managed(anim.Character) ? 0f : standing;

    private static IEnumerable<CodeInstruction> ClimbingPose(IEnumerable<CodeInstruction> instructions)
    {
        var angle = AccessTools.PropertyGetter(AccessTools.TypeByName("Barotrauma.FishGroundedParams"), "ColliderStandAngleInRadians");
        int sites = 0;
        foreach (var op in instructions)
        {
            yield return op;
            if (!op.Calls(angle)) continue;
            ++sites;
            yield return new CodeInstruction(OpCodes.Ldarg_0);
            yield return new CodeInstruction(OpCodes.Call, AccessTools.DeclaredMethod(typeof(Actions), nameof(LadderAngle)));
        }
        if (sites != 1) throw new MissingMethodException($"Unexpected fish standing angle count {sites}");
    }

    // The override is per character. Never change shared species parameters.
    private static void Interaction(Character __instance, ref bool __result)
    {
        if (Managed(__instance)) __result = Able(__instance) && !__instance.BothHandsDisabled;
    }
    private static bool CollarDevice(Character c, Item item) => item != null &&
        item.ParentInventory?.Owner is Item collar && collar == Ptc.ItemAt(c, "collar") &&
        item.Prefab.Identifier.Value is "flashlight" or "handheldsonar" or "underwaterscooter";

    // A character's first argument has a different name on Item.Use / SecondaryUse.
    private static bool Use(Item __instance, Character __1) => !Managed(__1) || (Able(__1) && CollarDevice(__1, __instance));
    private static bool UseComponent(Item __instance, Character user) => Use(__instance, user);
    private static bool Treatment(Character user) => !Managed(user);
    private static bool ComponentHud(ItemComponent __instance, Character character, ref bool __result)
    {
        if (!Managed(character) || __instance is ItemContainer || CollarDevice(character, __instance.Item)) return true;
        __result = false;
        return false;
    }

    // Restrict the acting character only. Other crew can still treat or carry an injured raptor.
    private static bool HealthAccess(Character character) => !Managed(character);
    private static bool Play(Character player) => !Managed(player);
    private static void CustomInteraction(Character __instance, ref bool __result)
    {
        if (Managed(Character.Controlled) && Character.Controlled.FocusedCharacter == __instance) __result = false;
    }
    private static void Editable(Item __instance, ref bool __result)
    {
        var c = Character.Controlled;
        if (__result && Managed(c) && (c.IsAnySelectedItem(__instance) || c.HasEquippedItem(__instance))) __result = false;
    }
    private static bool Interact(Item __instance, Character user, ref bool ignoreRequiredItems)
    {
        if (!Managed(user)) return true;
        // A release that just closed the window must not select the door or ladder behind it.
        if (user == Character.Controlled && (expanded || quiet > 0)) return false;
        ignoreRequiredItems = false;
        return Able(user) && user.CanInteractWith(__instance, checkLinked: false);
    }

    // Gate each virtual dispatch after the original key, access and required-item checks.
    // An attached switch can be pressed but not detached, and a container on a machine
    // contributes no permission to select that machine's other components.
    private static bool Pick(ItemComponent component, Character user) =>
        (!Managed(user) || CanPickPart(component) && (component is not Controller button || button.HasAccess(user))) && component.Pick(user);
    private static bool SelectPart(ItemComponent component, Character user) =>
        (!Managed(user) || CanSelectPart(component)) && component.Select(user);

    private static IEnumerable<CodeInstruction> Dispatch(IEnumerable<CodeInstruction> instructions)
    {
        var pick = AccessTools.DeclaredMethod(typeof(ItemComponent), nameof(ItemComponent.Pick));
        var select = AccessTools.DeclaredMethod(typeof(ItemComponent), nameof(ItemComponent.Select));
        int picks = 0, selects = 0;
        foreach (var code in instructions)
        {
            string hook = null;
            if (code.Calls(pick)) { hook = nameof(Pick); picks++; }
            else if (code.Calls(select)) { hook = nameof(SelectPart); selects++; }
            if (hook != null)
            {
                code.opcode = OpCodes.Call;
                code.operand = AccessTools.DeclaredMethod(typeof(Actions), hook);
            }
            yield return code;
        }
        if (picks != 1 || selects != 1) throw new InvalidOperationException($"Item.TryInteract dispatch {picks}/{selects}");
    }

    // UpdateAll otherwise disables an offscreen EnemyAIController even mid-recall. Keep
    // the exception local to the simulation-distance check: IsBot elsewhere means human AI.
    private static bool SimulatedCrew(Character c) => c.IsBot || Managed(c);
    private static IEnumerable<CodeInstruction> CrewDistance(IEnumerable<CodeInstruction> instructions)
    {
        var getter = AccessTools.PropertyGetter(typeof(Character), nameof(Character.IsBot));
        int count = 0;
        foreach (var code in instructions)
        {
            if (code.Calls(getter))
            {
                count++;
                code.opcode = OpCodes.Call;
                code.operand = AccessTools.DeclaredMethod(typeof(Actions), nameof(SimulatedCrew));
            }
            yield return code;
        }
        if (count != 1) throw new InvalidOperationException($"Character.UpdateAll IsBot {count}");
    }

    private static void ClearIntent(Partner p)
    {
        if (p != null) p.ActiveFollow = p.BoostWanted = p.Guarding = false;
    }

    internal static void Tick(float dt)
    {
        if (!Ptc.Active || dt <= 0 || !float.IsFinite(dt) || GameMain.Instance.Paused) return;
        refresh -= dt;
        UpdateInterface(dt);
        obsolete.Clear();
        foreach (var pair in actors)
            if (!Alive(pair.Key) || !Ptc.Is(pair.Key)) obsolete.Add(pair.Key);
        foreach (var c in obsolete)
        {
            ReleaseCard(c);
            Release(c, actors[c]);
            actors.Remove(c);
        }
        obsolete.Clear();
        foreach (var c in Ptc.All)
        {
            var p = Ptc.Get(c);
            if (!Alive(c)) { ClearIntent(p); continue; }
            var a = State(c);
            IssueCard(c);
            a.Warn = Math.Max(0, a.Warn - dt);
            bool manual = c == Character.Controlled;
            bool able = Able(c);
            if (manual != a.Manual || able != a.WasAble)
            {
                if (manual && !a.Manual) TakeControl(c, a);
                else ResetAnimal(c, a);
                ResetRoute(a);
                CancelStrike(a);
                a.HeldAttack = a.HeldRam = false;
                a.Enemy = null;
                a.Scan = 0;
                if (!manual)
                {
                    c.ClearInputs();
                    if (a.Manual)
                    {
                        c.SelectedItem = null;
                        if (c.SelectedCharacter != null) c.DeselectCharacter();
                        if (!c.IsClimbing) c.ReleaseSecondaryItem();
                    }
                }
                a.Manual = manual;
                a.WasAble = able;
                // The first recovered animal update may precede this lifecycle callback.
                // Re-evaluate its boundary after clearing stale input and passage state.
                if (!manual && able) a.Holding = NeedsEscort(c, p, a);
            }
            if (a.Command != p.Order) BeginCommand(c, p, a); // includes Roster recalls
            if (!able)
            {
                ClearIntent(p);
                p.Feeding=false;
                if (c.SelectedCharacter != null) c.DeselectCharacter();
                c.AnimController.TargetMovement = Vector2.Zero;
                if (c.IsClimbing) c.StopClimbing();
                continue;
            }
            if (manual)
            {
                p.ActiveFollow = p.Guarding = false;
                p.BoostWanted = c.SelectedCharacter == null && a.Strike==null && !c.IsKeyDown(InputType.Aim) && !c.IsClimbing && !InputBusy(c) && c.AnimController.InWater && c.IsKeyDown(InputType.Run) && c.AnimController.TargetMovement.LengthSquared() > 0.01f;
                continue;
            }
            // AICharacter.Update calls EnemyAIController.Update once per simulation step.
        }
    }

    private static void Release(Character c, Actor a)
    {
        ClearIntent(Ptc.Get(c));
        CancelStrike(a);
        // The navigation object belongs to the native controller. Do not detach its pathfinder.
        a.Nav = null;
        a.Transit.Reset();
    }

    internal static void Reset()
    {
        foreach (var entry in actors) Release(entry.Key, entry.Value);
        actors.Clear();exits.Clear();nextExits=0;
        foreach(var c in new List<Character>(credentials.Keys)) ReleaseCard(c);
        obsolete.Clear();
        cells.Clear();
        freeCells.Clear();
        refresh = 0;
        nextPanelReport = 0;
        ResetInterface();
    }

    // Draw only while aiming. No GUI element, so this cannot capture pointer input.
    internal static void Draw(SpriteBatch batch)
    {
        var c = Character.Controlled;
        if (batch == null || !Managed(c) || !Able(c) || !c.IsKeyDown(InputType.Aim) || c.IsClimbing || InputBusy(c)) return;
        var state = State(c);
        bool contact = state.ImpactUntil > Timing.TotalTime;
        bool disabled = Desired(c, false) == BodyAction.None;
        bool cooling = state.Strike == null && Ready(c,ram:RamKey(c)) == null;
        Color tint = contact ? GUIStyle.Green.Value : disabled ? GUIStyle.Red.Value :
            cooling ? GUIStyle.Orange.Value : GUIStyle.TextColorBright.Value;
        var center = PlayerInput.MousePosition;
        float unit = Math.Max(.75f, GUI.Scale);
        float gap = (contact ? 4 : state.Strike != null ? 7 : 11) * unit;
        for (int i = 0; i < 4; ++i)
        {
            Vector2 delta = i switch { 0 => -Vector2.UnitX, 1 => Vector2.UnitX, 2 => -Vector2.UnitY, _ => Vector2.UnitY };
            var a = center + delta * gap;
            var b = a + delta * 5 * unit;
            GUI.DrawLine(batch, a - delta, b + delta, Color.Black * .8f, width: Math.Max(3, 4 * unit));
            GUI.DrawLine(batch, a, b, tint, width: Math.Max(1, 2 * unit));
        }
    }
}
