using System;
using Barotrauma;
using Microsoft.Xna.Framework;
using static PetraptorCrew.Ptc;

namespace PetraptorCrew;

internal static partial class Actions
{
    private static void Message(Character c, string text) => GUI.AddMessage(c.Name + " · " + text, Color.Orange, 4, false);
    private static bool LongOrder(string value) => value is "follow" or "guard" or "patrol" or "stay" or "return" or "goto" or "roam";

    private static bool OrderReceived(Character __instance, Order order, bool isNewOrder, bool force)
    {
        var c = __instance;
        if (!Managed(c)) return true;
        if (order == null || !isNewOrder || !order.IsOptionValid(order.Option) ||
            (!force && order.OrderGiver != null && !c.CanHearCharacter(order.OrderGiver))) return false;
        switch (order.Identifier.Value)
        {
            case "follow": Issue(c, "follow", order.OrderGiver); break;
            case "wait":
                if (order.TargetPosition != null) Issue(c, "goto", point: order.TargetPosition.WorldPosition);
                else Issue(c, "stay");
                break;
            case "return": Issue(c, "return"); break;
            case "dismissed": Issue(c, "roam"); break;
            case "fightintruders": SetStance(c, "aggressive"); break;
            default: Message(c, L("ptc.ui.unavailable", "This order is unavailable to raptors")); break;
        }
        return false;
    }

    private static void SetStance(Character c, string stance)
    {
        if (!Managed(c)) return;
        var p = Ptc.Get(c);
        var a = State(c);
        p.Stance = stance;
        p.Guarding = false;
        a.Scan = 0;
        ResetAnimal(c,a);
        if (!Temporary(p.Order))
        {
            p.Target = a.Enemy = null;
            if (!a.Manual) CancelStrike(a);
        }
    }

    private static void Issue(Character c, string order, Character target = null, Vector2? point = null)
    {
        if (!Managed(c) || !Alive(c)) return;
        var p = Ptc.Get(c);
        var a = State(c);
        if (order is "attack" or "eat" or "avoid")
        {
            if (!Specific(c,order,target) || !SameArea(c,target)) return;
            if (LongOrder(p.Order)) p.Previous = p.Order;
            p.Target = target;
        }
        else
        {
            if (!LongOrder(order)) return;
            if (order is "follow" or "guard")
            {
                if (!ValidLeader(c, target) || string.IsNullOrEmpty(Ptc.Id(target))) return;
                p.FollowId = Ptc.Id(target);
            }
            else p.FollowId = "";
            p.Target = null;
            p.Previous = order;
            p.Destination = point ?? c.WorldPosition;
            a.HasAnchor = false;
        }
        p.Order = order;
        BeginCommand(c, p, a);
    }

    private static void BeginCommand(Character c, Partner p, Actor a)
    {
        ClearIntent(p);
        if (!a.Manual) CancelStrike(a);
        ResetAnimal(c,a);
        a.Enemy = a.Ignore = a.Leader = null;
        a.Scan = a.Idle = a.IgnoreFor = 0;
        a.LostTarget = a.Backoff = 0;
        a.Withdrawing = false;
        a.Goal = null;
        ResetRoute(a);
        if (p.Order != "breach") a.BreachTarget = null;
        if (!LongOrder(p.Order) && !Temporary(p.Order)) p.Order = "stay";
        if (p.Stance is not ("aggressive" or "defensive" or "passive")) p.Stance = "defensive";
        a.Command = p.Order;
        if (p.Order == "avoid") a.AvoidStartDamage = c.LastDamageTime;
        if (Temporary(p.Order)) return;
        p.Target = null;
        if (p.Order is not ("follow" or "guard")) p.FollowId = "";
        // A limb entering a gap can put the body in submarine coordinates while the
        // character is still outside. Pin stay on the same side used by NeedsEscort.
        if (p.Order == "stay" && !a.HasAnchor) SetAnchor(a, c.WorldPosition, Room(c)?.Submarine);
        if ((p.Order is "goto" or "patrol") && !a.HasAnchor) SetAnchor(a, p.Destination, Hull.FindHull(p.Destination)?.Submarine);
        if (p.Order is not ("stay" or "goto" or "patrol")) a.HasAnchor = false;
    }

    private static void Resume(Character c, Partner p, Actor a)
    {
        p.Order = LongOrder(p.Previous) ? p.Previous : "stay";
        BeginCommand(c, p, a);
    }

    private static void SetAnchor(Actor a, Vector2 world, Submarine sub)
    {
        a.HasAnchor = true;
        a.AnchorSub = sub;
        a.Anchor = world - (sub?.Position ?? Vector2.Zero);
    }
    private static Vector2 AnchorWorld(Actor a) => a.Anchor + (a.AnchorSub?.Position ?? Vector2.Zero);
    private static bool ValidLeader(Character c, Character target) => target != c && Alive(target) &&
        target.TeamID == c.TeamID && Ptc.Crew(target);

}
