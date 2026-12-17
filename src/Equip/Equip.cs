using System;
using System.Collections.Generic;
using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace PetraptorCrew;

internal static partial class Equip
{
    private const int Right = 4, Left = 5, FirstGear = 6, PackSize = 20;
    private const string Armor = "ptc_armor", Pack = "ptc_pack", Collar = "ptc_collar",
        Tether = "ptc_tether", Controller = "ptc_controller";
    private static readonly string[] Gear = { Armor, Pack, Collar, Tether };
    private static readonly string[] Devices = { "flashlight", "handheldsonar", "underwaterscooter" };
    private static readonly Identifier CrateTag = "crate".ToIdentifier();

    internal static void Install(Harmony h)
    {
        InstallInventory(h);
        InstallDevices(h);
        InstallNomad(h);
        InstallSkin(h);
        InstallHud(h);
        InstallSenses(h);
        InstallAcoustics(h);
        Patch(h, typeof(AnimController), nameof(AnimController.GetCurrentSpeed), postfix: nameof(ModifySpeed));
    }

    private static void Patch(Harmony h, Type type, string method, Type[] args = null,
                              string prefix = null, string postfix = null)
    {
        var original = AccessTools.DeclaredMethod(type, method, args)
            ?? throw new MissingMethodException(type.FullName, method);
        HarmonyMethod Hook(string name) => name == null ? null : new HarmonyMethod(typeof(Equip), name);
        h.Patch(original, prefix: Hook(prefix), postfix: Hook(postfix));
    }

    private static bool Managed(Character c) => Ptc.Is(c) && c is { Removed: false, Inventory.Capacity: 10 };
    private static bool Ready(Character c) => Managed(c) && !c.IsDead && !c.IsIncapacitated &&
        c.Enabled && c.Vitality > 0 && c.AnimController is { Frozen: false } && !c.IsUnconscious && c.Stun <= 0 && !c.IsRagdolled && !c.IsForceRagdolled;
    private static string Id(Item item) => item?.Prefab.Identifier.Value;
    private static Item At(Item item, int slot) => item?.OwnInventory is { } inv && slot < inv.Capacity &&
        inv.GetItemAt(slot) is { Removed: false } child && child.ParentInventory == inv ? child : null;
    private static Item Device(Item collar, int slot)
    {
        var item = At(collar, slot);
        return Id(item) == Devices[slot] ? item : null;
    }
    private static Item Crate(Item pack, int side)
    {
        var item = At(pack, PackSize + side);
        return item?.OwnInventory != null && item.HasTag(CrateTag) ? item : null;
    }

    private static void ModifySpeed(AnimController __instance, bool useMaxSpeed, ref float __result)
    {
        var c = __instance.Character;
        if (!Ptc.Active || !Managed(c) || c.IsDead) { return; }
        __result *= GearMovement.Factor(__instance.InWater, useMaxSpeed, Ptc.Has(c, "c2"),
            Ptc.Get(c).ActiveFollow && Ptc.Has(c, "c6"), Ptc.Has(c, "e1"), Ptc.Has(c, "p5"));
    }

    internal static void Tick(float dt)
    {
        if (!Ptc.Active || dt <= 0 || !float.IsFinite(dt)) { return; }
        TickAcoustics(dt);
        ReleaseDetachedDevices();
        if (nestedGear != null && !NestedAvailable()) { ClearNested(); }
        foreach (var c in Ptc.All)
        {
            if (!Managed(c) || c.AnimController == null) { continue; }
            UpdateMouth(c);
            var collar = Ptc.ItemAt(c, "collar");
            if (collar != null) { UpdateDevices(c, collar, dt); }
        }
        UpdatePanel(dt);
    }

    internal static void Gui() => AddControls();
    internal static void Draw(SpriteBatch batch) => DrawControls(batch);

    // Toggle/mode tags live on the real collar and are serialized by the campaign's inventory owner.
    internal static void Save() => RememberMode();

    internal static void Reset()
    {
        ResetAcoustics();
        ResetNightVision();
        ResetSenses();
        ResetSkin();
        ResetLayers();
        ResetControls();
        ResetDevices();
        ClearNested();
    }
}
