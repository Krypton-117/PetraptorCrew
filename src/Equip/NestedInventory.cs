using System;
using System.Collections.Generic;
using Barotrauma;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace PetraptorCrew;

internal static partial class Equip
{
    // Vanilla CharacterInventory opens one level of sub-inventories. Adjacent to that panel,
    // update the mounted crate/device's own ItemInventory, with its real restrictions and stacks.
    private static Item nestedGear, nestedItem;
    private static Rectangle nestedBounds;

    // UpdateDragging adds a new native highlight for the immediate destination container.
    // Mounted children are already drawn by DrawNested. Never clear unrelated inventories.
    private static void PrunePanels(HashSet<Inventory.SlotReference> ___highlightedSubInventorySlots)
    {
        if (!Ptc.Active || ___highlightedSubInventorySlots.Count == 0) { return; }
        ___highlightedSubInventorySlots.RemoveWhere(static s =>
        {
            if (s.ParentInventory?.Owner is Item gear && Id(gear) is Pack or Collar &&
                gear.ParentInventory?.Owner is Character wearer && Managed(wearer))
            {
                return Id(gear) == Collar || s.SlotIndex >= PackSize;
            }
            if (s.ParentInventory?.Owner is not Character c || !Managed(c) || !IsGear(Id(s.Item))) { return false; }
            return s.SlotIndex < FirstGear || s.SlotIndex >= c.Inventory.Capacity ||
                c.Inventory.GetItemAt(s.SlotIndex) != s.Item;
        });
    }

    private static void ClearNested()
    {
        if (nestedItem is { Removed: false, OwnInventory: { } inv } && nestedGear != null &&
            nestedItem.ParentInventory == nestedGear.OwnInventory) { inv.OpenState = 0f; }
        nestedGear = nestedItem = null;
        nestedBounds = Rectangle.Empty;
    }

    private static bool NestedAvailable()
    {
        if (nestedGear is not { Removed: false } || nestedItem is not { Removed: false, OwnInventory: not null } ||
            nestedGear.ParentInventory?.Owner is not Character owner || !Managed(owner) ||
            nestedItem.ParentInventory != nestedGear.OwnInventory || nestedGear.OwnInventory.OpenState < .99f ||
            Inventory.DraggingItems.Contains(nestedItem) || Inventory.DraggingItems.Contains(nestedGear)) { return false; }
        var viewer = Character.Controlled;
        return viewer != null && (viewer == owner || viewer.SelectedCharacter == owner) &&
            (Ptc.ItemAt(owner, "pack") == nestedGear || Ptc.ItemAt(owner, "collar") == nestedGear) &&
            nestedItem.OwnInventory.Container.IsAccessible() && viewer.CanAccessInventory(nestedItem.OwnInventory);
    }

    private static void UpdateNested(Inventory __instance, float deltaTime, int slotIndex, Camera cam)
    {
        if (slotIndex is not (7 or 8) || __instance.Owner is not Character owner || !Ptc.Active || !Managed(owner)) { return; }
        var gear = Ptc.ItemAt(owner, slotIndex == 7 ? "pack" : "collar");
        if (gear?.OwnInventory is not { OpenState: >= .99f, visualSlots: { } slots } parent) { return; }
        var selected = Inventory.SelectedSlot;
        if (selected?.ParentInventory == parent && selected.Slot.MouseOn())
        {
            int n = selected.SlotIndex;
            var child = slotIndex == 7 ? (n >= PackSize ? Crate(gear, n - PackSize) : null) : Device(gear, n);
            if (child != null && child != nestedItem)
            {
                ClearNested();
                nestedGear = gear;
                nestedItem = child;
            }
        }
        if (gear != nestedGear) { return; }
        if (!NestedAvailable()) { ClearNested(); return; }
        var inv = nestedItem.OwnInventory;
        if (inv.Capacity < 1) { ClearNested(); return; }
        if (nestedBounds.IsEmpty || inv.visualSlots == null)
        {
            // Trigger native sub-inventory slot creation without dispatching input at its default position.
            inv.OpenState = .5f;
            inv.Update(deltaTime, cam, subInventory: true);
        }
        int gap = Math.Max(3, GUI.IntScale(6));
        Rectangle area = Rectangle.Empty;
        foreach (var slot in slots)
        {
            var r = slot.Rect;
            r.Location += slot.DrawOffset.ToPoint();
            area = area.IsEmpty ? r : Rectangle.Union(area, r);
        }
        int columns = Math.Clamp(inv.Container.SlotsPerRow, 1, inv.Capacity);
        int rows = (inv.Capacity + columns - 1) / columns;
        bool placeLeft = area.Left > GameMain.GraphicsWidth - area.Right;
        int room = placeLeft ? area.Left : GameMain.GraphicsWidth - area.Right;
        int rowGap = gap + Inventory.ContainedIndicatorHeight;
        int side = Math.Min(slots[0].Rect.Width, Math.Min((room - 3 * gap) / columns - gap,
            (GameMain.GraphicsHeight - 3 * gap) / rows - rowGap));
        if (side <= 0) { ClearNested(); return; }
        int width = columns * (side + gap), height = rows * (side + rowGap);
        int left = placeLeft ? area.Left - width - 2 * gap : area.Right + 2 * gap;
        int top = Math.Clamp(area.Bottom - height, gap, GameMain.GraphicsHeight - height - gap);
        nestedBounds = new Rectangle(left, top, width, height);
        for (int i = 0; i < inv.Capacity; ++i)
        {
            var s = inv.visualSlots[i];
            s.Rect = new Rectangle(left + i % columns * (side + gap), top + i / columns * (side + rowGap), side, side);
            s.DrawOffset = Vector2.Zero;
            s.InteractRect = s.Rect;
            s.InteractRect.Inflate(gap / 2, gap / 2);
        }
        inv.OpenState = 1;
        inv.Update(deltaTime, cam, subInventory: true);
    }

    private static void ExtendHover(Inventory.SlotReference subSlot, ref Rectangle __result)
    {
        if (nestedGear == null || subSlot.Item != nestedGear || nestedBounds.IsEmpty || !Ptc.Active || !NestedAvailable()) { return; }
        __result = Rectangle.Union(__result, nestedBounds);
    }

    private static void DrawNested(Inventory __instance, SpriteBatch spriteBatch, int slotIndex)
    {
        if (nestedGear != null && __instance == nestedGear.ParentInventory && __instance.GetItemAt(slotIndex) == nestedGear &&
            !nestedBounds.IsEmpty && Ptc.Active && NestedAvailable())
        { nestedItem.OwnInventory.Draw(spriteBatch, subInventory: true); }
    }
}
