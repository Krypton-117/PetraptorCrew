#if PTC_LAB || MODULE_TEST
using System.Linq;
using System.Xml.Linq;
using Barotrauma;
using Microsoft.Xna.Framework;

namespace PetraptorCrew;

internal static partial class Tether
{
    // Explicit snapshots only, invoked by the isolated harness after Tick. No per-frame inventory scan.
    internal static XElement Probe()
    {
        var result = new XElement("tetherProbe", new XAttribute("started", started),
            new XAttribute("pending", arrivals.Count), new XAttribute("editing", editing?.Id ?? ""),
            new XAttribute("socketVisible", pinned != null && visibleSlots?.Contains(pinned) == true));
        if (!InRound) return result;
        result.Add(new XAttribute("metresPerSimUnit", MetresPerSimUnit));
        foreach (var item in Item.ItemList.Where(i => Live(i) && (IsDevice(i) || IsControl(i))))
        {
            result.Add(new XElement(IsDevice(item) ? "gear" : "unit", new XAttribute("entity", item.ID),
                new XAttribute("gear", Tag(item, DeviceTag)), new XAttribute("unit", Tag(item, ControllerTag)),
                new XAttribute("parent", item.ParentInventory?.Owner?.ID ?? 0),
                new XAttribute("slot", item.ParentInventory?.FindIndex(item) ?? -1),
                new XAttribute("dragging", Inventory.DraggingItems.Contains(item))));
        }
        foreach (var l in lines)
        {
            var node = new XElement("line", new XAttribute("gear", l.Id), new XAttribute("unit", l.Unit),
                new XAttribute("pet", l.PetId), new XAttribute("holder", l.HolderId),
                new XAttribute("loading", l.Loading), new XAttribute("returning", l.Returning),
                new XAttribute("linked", l.Linked), new XAttribute("blocked", l.Blocked),
                new XAttribute("target", l.Target), new XAttribute("paid", l.Paid),
                new XAttribute("distance", l.Distance), new XAttribute("tension", l.Last.PullForce),
                new XAttribute("takingUp", l.Last.TakingUp),
                new XAttribute("impulseA", l.Last.ImpulseA), new XAttribute("impulseB", l.Last.ImpulseB),
                new XAttribute("radialBefore", l.Last.Before), new XAttribute("radialAfter", l.Last.After),
                new XAttribute("drag", l.Last.Drag), new XAttribute("rescue", Ptc.Has(l.Pet, "e5")));
            result.Add(node);
            if (!l.Linked) continue;
            Endpoint(node, "a", l.Pet);
            Endpoint(node, "b", l.Holder);
        }
        return result;
    }

    private static void Endpoint(XElement parent, string key, Character c)
    {
        if (c.Removed || AnchorBody(c) is not PhysicsBody body) return;
        var frame = Frame(body.Submarine);
        Vector2 pos = frame.World(body.SimPosition), velocity = frame.Speed(body.LinearVelocity);
        parent.Add(new XElement(key, new XAttribute("entity", c.ID), new XAttribute("sub", body.Submarine?.ID ?? 0),
            new XAttribute("dead", c.IsDead), new XAttribute("unconscious", c.IsUnconscious),
            new XAttribute("collider", body == c.AnimController.Collider), new XAttribute("mass", body.Mass),
            new XAttribute("localX", body.SimPosition.X), new XAttribute("localY", body.SimPosition.Y),
            new XAttribute("worldX", pos.X), new XAttribute("worldY", pos.Y),
            new XAttribute("vx", velocity.X), new XAttribute("vy", velocity.Y)));
    }
}
#endif
