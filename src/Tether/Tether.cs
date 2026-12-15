using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;
using Barotrauma;
using static PetraptorCrew.TetherRules;

namespace PetraptorCrew;

internal static partial class Tether
{
    private const string Device = "ptc_tether", Controller = "ptc_controller";
    private const string DeviceTag = "ptc_line_", ControllerTag = "ptc_unit_";
    private static bool IsDevice(Item item) => item?.Prefab.Identifier.Value == Device;
    private static bool IsControl(Item item) => item?.Prefab.Identifier.Value == Controller;
    private static bool Live(Item item) => item != null && !item.Removed && !item.IsInRemoveQueue;
    private static bool Acting(Character c) => c != null && !c.Removed && c.IsHuman && !c.IsDead && c.CanInteract && !c.IsRagdolled && !c.IsForceRagdolled;
    private static bool InRound => Ptc.Active && !Submarine.Unloading && GameMain.GameSession.IsRunning;

    private sealed class Line
    {
        internal Item Gear, Control;
        internal string Id, Unit, PetId = "", HolderId = "";
        internal Character Pet, Holder;
        internal float Target = Max, Paid = Max, Distance, Warning, Missing, CheckDelay;
        internal bool Loading, Blocked, Returning, Pending;
        internal TetherConstraint.Result Last;
        internal bool Taut => Distance >= Paid || Last.ImpulseA > 0 || Last.ImpulseB > 0;
        internal bool Linked => !Loading && !Returning && Pet != null && Holder != null;

        internal void Stop()
        {
            Pet = Holder = null;
            PetId = HolderId = "";
            Last = default;
            Pending = false;
            Distance = Missing = CheckDelay = 0;
            Blocked = Loading = false;
        }
    }

    // Constructors can run during load. Do not touch an inventory or inspect its tags there.
    private static readonly ConcurrentQueue<(Item item, bool fresh)> arrivals = new();
    private static readonly HashSet<Item> gears = new(), controls = new(), fresh = new();
    private static readonly Dictionary<Item, Line> byGear = new(), byControl = new();
    private static readonly Dictionary<string, XElement> saved = new();
    private static readonly HashSet<Item> warned = new();
    private static readonly HashSet<Character> claimed = new();
    private static readonly List<Line> lines = new();
    private static bool started, dirty;
    [ThreadStatic] private static int internalMove;

    private static string NewId() => Guid.NewGuid().ToString("N");
    private static string Tag(Item item, string prefix)
    {
        if (item == null) return "";
        foreach (var tag in item.GetTags())
        {
            string text = tag.Value;
            if (text.StartsWith(prefix, StringComparison.Ordinal) && Guid.TryParseExact(text[prefix.Length..], "N", out var id))
                return id.ToString("N");
        }
        return "";
    }

    private static void SetTag(Item item, string prefix, string id)
    {
        foreach (var tag in item.GetTags().Where(t => t.Value.StartsWith(prefix, StringComparison.Ordinal)).ToArray())
            item.RemoveTag(tag);
        if (id.Length != 0) item.AddTag(prefix + id);
    }

    private static void Warn(Item item, string message)
    {
        if (warned.Add(item)) Ptc.Notice(message + " [" + item.ID + "]");
    }

    private static void Observe(Item item, bool isNew)
    {
        if (!Live(item)) return;
        if (IsDevice(item))
        {
            dirty |= gears.Add(item);
            if (isNew) fresh.Add(item);
        }
        else if (IsControl(item)) dirty |= controls.Add(item);
    }

    private static void Collect()
    {
        if (!started)
        {
            started = dirty = true;
            foreach (var row in Ptc.Section("tether").Elements("line"))
                if (Guid.TryParseExact((string)row.Attribute("gear"), "N", out var id)) saved.TryAdd(id.ToString("N"), row);
            foreach (var item in Item.ItemList) Observe(item, false);
        }
        while (arrivals.TryDequeue(out var entry)) Observe(entry.item, entry.fresh);
    }

    private static bool PutHome(Line line)
    {
        if (!Live(line.Gear) || !Live(line.Control) || line.Gear.OwnInventory is not { Capacity: 1 } home) return false;
        if (home.GetItemAt(0) == line.Control && line.Control.ParentInventory == home) return true;
        if (home.GetItemAt(0) != null) return false;
        internalMove++;
        try
        {
            return home.TryPutItem(line.Control, 0, false, false, null, createNetworkEvent: false,
                triggerOnInsertedEffects: false, ignoreStuckInHand: true) && line.Control.ParentInventory == home;
        }
        finally { internalMove--; }
    }

    private static void Recall(Line line, string notice = null)
    {
        line.Stop();
        line.Returning = !PutHome(line);
        if (line.Returning) Warn(line.Gear, Ptc.L("ptc.ui.controller_blocked", "Controller return blocked. Keeping the original until the socket clears."));
        else if (notice != null) Ptc.Notice(notice);
    }

    // The sole mint path. Only a constructor with callOnItemLoaded=true supplies this ticket.
    // A missing tag, an empty slot, or any amount of elapsed time is never a ticket.
    private static void Issue(Line l)
    {
        var prefab = ItemPrefab.Find("", Controller.ToIdentifier());
        if (prefab == null || l.Gear.OwnInventory is not { Capacity: 1 } socket || socket.GetItemAt(0) != null)
        {
            Warn(l.Gear, Ptc.L("ptc.ui.controller_missing", "Tether missing controller prefab or reserved slot."));
            return;
        }
        internalMove++;
        try
        {
            l.Unit = NewId();
            SetTag(l.Gear, ControllerTag, l.Unit);
            l.Control = new Item(prefab, l.Gear.Position, l.Gear.Submarine);
            controls.Add(l.Control);
            Pair(l);
            Recall(l);
        }
        finally { internalMove--; }
    }

    private static void Pair(Line l)
    {
        if (l.Unit.Length == 0) l.Unit = NewId();
        SetTag(l.Gear, DeviceTag, l.Id);
        SetTag(l.Gear, ControllerTag, l.Unit);
        SetTag(l.Control, DeviceTag, l.Id);
        SetTag(l.Control, ControllerTag, l.Unit);
        byControl.Add(l.Control, l);
    }

    private static Line ReadLine(Item gear, string id)
    {
        saved.TryGetValue(id, out var row);
        return new Line
        {
            Gear = gear, Id = id, Loading = true,
            Unit = Guid.TryParseExact((string)row?.Attribute("unit"), "N", out var unit)
                ? unit.ToString("N") : Tag(gear, ControllerTag),
            PetId = (string)row?.Attribute("pet") ?? "", HolderId = (string)row?.Attribute("holder") ?? "",
            Target = Target(ReadLength((string)row?.Attribute("target"))),
            Paid = ReadLength((string)row?.Attribute("paid"))
        };
    }

    private static void Reconcile()
    {
        dirty = false;
        gears.RemoveWhere(i => !Live(i));
        controls.RemoveWhere(i => !Live(i));
        fresh.RemoveWhere(i => !Live(i));
        warned.RemoveWhere(i => !Live(i));
        foreach (var l in lines)
        {
            if (Live(l.Gear) && Live(l.Control)) continue;
            if (l.Control != null)
            {
                byControl.Remove(l.Control);
                if (Live(l.Gear)) l.Stop();
            }
            if (!Live(l.Gear))
            {
                byGear.Remove(l.Gear);
                saved.Remove(l.Id);
                if (Live(l.Control)) Retire(l.Control);
            }
            l.Control = null;
        }
        lines.RemoveAll(l => !Live(l.Gear));
        var ids = new HashSet<string>(lines.Select(l => l.Id));
        foreach (var gear in gears.OrderBy(i => i.ID))
        {
            if (byGear.ContainsKey(gear)) continue;
            string id = Tag(gear, DeviceTag);
            bool existing = id != "";
            var home = gear.OwnInventory?.GetItemAt(0);
            if (id == "" && IsControl(home)) id = Tag(home, DeviceTag);
            if (id == "") id = NewId();
            if (!ids.Add(id))
            {
                Warn(gear, Ptc.L("ptc.ui.duplicate_tether", "Duplicate tether ID. Quarantining the later device without issuing another controller."));
                fresh.Remove(gear);
                continue;
            }
            var l = ReadLine(gear, id);
            SetTag(gear, DeviceTag, id);
            byGear.Add(gear, l);
            lines.Add(l);
            if (CanIssue(fresh.Remove(gear), existing || l.Unit != "", saved.ContainsKey(id), home != null)) Issue(l);
        }
        lines.Sort((a, b) => string.CompareOrdinal(a.Id, b.Id));
        var unpaired = controls.Where(c => Live(c) && !byControl.ContainsKey(c)).OrderBy(c => c.ID).ToArray();
        foreach (var l in lines)
        {
            if (l.Control != null) continue;
            var inSlot = l.Gear.OwnInventory?.GetItemAt(0);
            bool Matches(Item c)
            {
                if (byControl.ContainsKey(c)) return false;
                string gear = Tag(c, DeviceTag), unit = Tag(c, ControllerTag);
                if (gear != "" && gear != l.Id || unit != "" && l.Unit != "" && unit != l.Unit) return false;
                return gear == l.Id || unit != "" && unit == l.Unit || c == inSlot;
            }
            l.Control = unpaired.Where(Matches)
                .OrderByDescending(c => l.Unit != "" && Tag(c, ControllerTag) == l.Unit)
                .ThenByDescending(c => l.HolderId != "" && c.ParentInventory?.Owner is Character h && Ptc.Id(h) == l.HolderId)
                .ThenByDescending(c => c == inSlot).FirstOrDefault();
            if (l.Control == null) continue;
            if (l.Unit == "") l.Unit = Tag(l.Control, ControllerTag);
            Pair(l);
        }
        foreach (var c in unpaired)
        {
            if (byControl.ContainsKey(c)) continue;
            string id = Tag(c, DeviceTag), unit = Tag(c, ControllerTag);
            var canonical = lines.Find(l => l.Id == id && l.Unit == unit && Live(l.Control));
            if (canonical != null && (c.ParentInventory?.Owner is not Item container || !IsDevice(container) || container == canonical.Gear))
            {
                Warn(c, Ptc.L("ptc.ui.duplicate_controller", "Removed a duplicate controller with the same binding."));
                Retire(c);
            }
            else Warn(c, Ptc.L("ptc.ui.unpaired", "Unpaired controller waiting for its device."));
        }
    }

    private static void Retire(Item item)
    {
        if (!Live(item) || !IsControl(item) || item.OwnInventory != null) return;
        internalMove++;
        try { Entity.Spawner.AddItemToRemoveQueue(item); }
        finally { internalMove--; }
    }
    private static Character Mounted(Item gear)
    {
        if (gear.ParentInventory?.Owner is Character c && !c.Removed && Ptc.Is(c) && Ptc.ItemAt(c, "tether") == gear)
            return c;
        return null;
    }

    private static bool WaitForEndpoint(Line l, float dt)
    {
        l.Missing += dt;
        if (l.Missing > 5f) Warn(l.Gear, Ptc.L("ptc.ui.restore_pending", "Waiting for the original tether controller or crew member."));
        return false;
    }

    private static bool Resolve(Line l, float dt)
    {
        if (!Live(l.Gear) || l.Gear.OwnInventory == null) return false;
        if (!Live(l.Control)) return WaitForEndpoint(l, dt);
        if (l.Returning) { Recall(l); return false; }
        var pet = Mounted(l.Gear);
        var owner = l.Control.ParentInventory;
        if (owner == l.Gear.OwnInventory)
        {
            if (l.Loading || l.Linked) l.Stop();
            return false;
        }
        if (!l.Loading && (l.Pet?.Removed == true || l.Holder?.Removed == true))
        {
            Recall(l, Ptc.L("ptc.ui.removed", "Tether endpoint removed. Controller returned."));
            return false;
        }
        if (pet?.IsDead == true || l.Pet?.IsDead == true || l.Pet != null && l.Pet != pet) { Recall(l); return false; }
        // A crew entry can precede its ten-slot inventory and a loaded item can precede its owner.
        if (l.Loading && (owner == null && l.HolderId != "" || pet == null && l.PetId != ""))
            return WaitForEndpoint(l, dt);
        if (Inventory.DraggingItems.Contains(l.Control) && owner == null) return false;
        if (pet == null || owner is not CharacterInventory || owner.Owner is not Character h || !h.IsHuman || h.Removed)
        {
            Recall(l, owner is ItemInventory ? NestedNotice() : null);
            return false;
        }
        if (l.Loading || pet != l.Pet || h != l.Holder)
        {
            string petId = Ptc.Id(pet), humanId = Ptc.Id(h);
            var decision = CheckIds(l.Loading ? l.PetId : "", l.Loading ? l.HolderId : "", petId, humanId,
                !l.Loading || Ptc.Find(petId) == pet, !l.Loading || h.IsDead || Ptc.Find(humanId) == h);
            if (decision == Binding.Wait) return WaitForEndpoint(l, dt);
            if (decision == Binding.Reject)
            {
                Recall(l, Ptc.L("ptc.ui.mismatched_tether", "Tether identities do not match the save. Disconnected."));
                return false;
            }
            l.Stop();
            l.Pet = pet;
            l.Holder = h;
            l.PetId = petId;
            l.HolderId = humanId;
        }
        if (claimed.Add(h)) return true;
        Recall(l, Ptc.L("ptc.ui.extra_controller", "Only one tether per person. Extra controller returned."));
        return false;
    }

    private static void Commit(float dt)
    {
        if (dirty) Reconcile();
        claimed.Clear();
        foreach (var l in lines)
        {
            if (!Live(l.Gear) || l.Control != null && !Live(l.Control))
            {
                l.Stop();
                dirty = true;
                continue;
            }
            l.Warning = Math.Max(0, l.Warning - dt);
            // Do not solve here. Animation will write locomotion again before World.Step.
            bool resolved = Resolve(l, dt);
            // Saving mid-update must not issue a physics step or cancel an already scheduled one.
            if (dt > 0 || !resolved) l.Pending = resolved;
        }
    }

    internal static void Tick(float dt)
    {
        if (!InRound || !(dt > 0) || !float.IsFinite(dt) || GameMain.Instance.Paused) return;
        bool first = !started;
        Collect();
        if (first) return; // Observation only. No transfer or physics from incomplete item trees.
        Commit(dt);
    }

    internal static void Save()
    {
        if (!Ptc.Active || Submarine.Unloading) return;
        Collect();
        Commit(0);
        foreach (var l in lines)
        {
            if (!Live(l.Gear)) continue;
            // SinglePlayerCampaign.Save removes dead crew info, then deletes the serialized inventory.
            if (!GameMain.GameSession.IsRunning && l.Holder?.IsDead == true)
                Recall(l, Ptc.L("ptc.ui.body_leaving", "Body leaving the round. Controller returned."));
            saved[l.Id] = new XElement("line", new XAttribute("gear", l.Id), new XAttribute("unit", l.Unit),
                new XAttribute("pet", l.PetId), new XAttribute("holder", l.HolderId),
                new XAttribute("target", l.Target), new XAttribute("paid", l.Paid));
        }
        Ptc.Section("tether").ReplaceNodes(saved.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => new XElement(kv.Value)).ToArray());
        // A same-session port transition can start the next round without reloading the campaign.
        if (!GameMain.GameSession.IsRunning) Reset();
    }

    internal static void Reset()
    {
        ClosePanel();
        CloseSocket();
        started = dirty = false;
        arrivals.Clear();
        gears.Clear(); controls.Clear(); fresh.Clear(); warned.Clear();
        byGear.Clear(); byControl.Clear(); lines.Clear(); saved.Clear(); claimed.Clear();
    }
}
