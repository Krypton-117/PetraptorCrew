using System;
using System.Linq;
using System.Collections.Generic;
using System.Reflection.Emit;
using HarmonyLib;
using Barotrauma;
using Barotrauma.Items.Components;
using Relation = Barotrauma.RelatedItem.RelationType;

namespace PetraptorCrew;

internal static partial class Actions
{
    // Permissions belong to a verb on one component, never all components on a prefab.
    // A loose button is cargo. Only the mounted, momentary/toggle input may send a signal.
    private static bool SimpleButton(Controller b) => b.CanBePicked && !b.CanBeSelected &&
        !b.ControlCharacterPose && b.PickKey == InputType.Select && b.Item.ParentInventory == null &&
        b.Item.GetComponent<Holdable>()?.Attached != false &&
        (b.Item.HasTag("button".ToIdentifier()) || b.Item.HasTag("switch".ToIdentifier()));

    private static bool CanPickPart(ItemComponent part) => part switch
    {
        Door => false, // Pick is the crowbar/repair action, not normal door access.
        Controller button => SimpleButton(button),
        Pickable portable => !portable.IsAttached,
        _ => false
    };
    private static bool CanSelectPart(ItemComponent part) => part is Door or Ladder or ItemContainer;

    // The game's private InteractionVisibility.None is zero. Leave real access denials
    // visible, but do not advertise rewiring, detachment or a workstation's controls.
    private static bool ShowInteraction(Character character, ItemComponent itemComponent) =>
        !Managed(character) || itemComponent.CanBePicked && CanPickPart(itemComponent) ||
        itemComponent.CanBeSelected && CanSelectPart(itemComponent) || CollarDevice(character, itemComponent.Item);

    // A private, untagged vanilla card per living member. Never put it in an actual inventory:
    // slot 9 holds the tether, all others must remain usable and persisted exactly once.
    private static readonly Dictionary<Character,Item> credentials = new();
    private static void ReleaseCard(Character c)
    {
        if (credentials.Remove(c, out var card) && !card.Removed) card.Remove();
    }
    private static void IssueCard(Character c)
    {
        if (credentials.ContainsKey(c) || !Ptc.Crew(c) || c.TeamID!=CharacterTeamType.Team1) return;
        var card = new Item(ItemPrefab.Prefabs["idcard".ToIdentifier()], Microsoft.Xna.Framework.Vector2.Zero, null)
            { HiddenInGame=true, NonInteractable=true, Visible=false, ShouldBeSaved=false };
        try
        {
            card.SetDisabled(true);
            if (card.body!=null) card.body.Enabled=false;
            // No job tags, owner/name, disguise, waypoint grants, or vessel-specific number.
            card.GetComponent<IdCard>().TeamID=c.TeamID;
            credentials.Add(c,card);
        }
        catch { card.Remove(); throw; }
    }
    private static bool BasicCredential(RelatedItem r, Identifier id) =>
        r.Identifiers.Count == 1 && r.Identifiers.Contains(id) && r.ExcludedIdentifiers.Count == 0 &&
        !r.RequireEmpty && !r.MatchOnEmpty && !r.ExcludeFullCondition && r.TargetSlot == -1 &&
        r.CharacterInventorySlotType == InvSlotType.None && r.StatusEffects.Count == 0;

    private static bool PublicPanelLocation(Submarine boat)
    {
        if (boat?.Info == null || boat.Removed || boat.RequireSubmarineSpecificIdCards) return false;
        // Level.IsLoadedFriendlyOutpost uses these two teams. Inspect the actual panel's
        // submarine instead of granting access to every vessel docked to that station.
        if (boat.Info.IsOutpost) return boat.TeamID is CharacterTeamType.Team1 or CharacterTeamType.FriendlyNPC;
        return boat.Info.IsPlayer && boat.TeamID == CharacterTeamType.Team1 &&
            (boat == Submarine.MainSub || Submarine.MainSub != null && boat.IsConnectedTo(Submarine.MainSub));
    }

    private static bool CrewPanel(ItemComponent part, Character c)
    {
        if (part is not (Door or Controller) || !Managed(c)) return false;
        var item = part.Item;
        var boat = item.Submarine;
        if (!PublicPanelLocation(boat) || c.TeamID != CharacterTeamType.Team1 ||
            item.Removed || item.Condition <= 0 || !item.IsInteractable(c) || !Able(c) || c.BothHandsDisabled ||
            !Ptc.Crew(c) || (c.IsBot && item.IgnoreByAI(c))) return false;
        if (part is Door d ? !d.HasIntegratedButtons || d.IsBroken : !SimpleButton((Controller)part)) return false;
        // A normal card can be one alternative among several. Every other condition,
        // including a required tool/second tag, still runs through the native predicates.
        return part.RequiredItems.TryGetValue(Relation.Picked, out var cards) &&
            cards.Any(r=>BasicCredential(r,"idcard".ToIdentifier()) || BasicCredential(r,Tags.IdCardTag));
    }

    private static IEnumerable<Item> PresentCard(Inventory inventory, ItemComponent reader, Character c)
    {
        var original=inventory.AllItems;
        return c!=null && c.Inventory==inventory && credentials.TryGetValue(c,out var card) && !card.Removed &&
            CrewPanel(reader,c) ? original.Append(card) : original;
    }

    // Only replace the enumeration at the two base checks, not Inventory.AllItems itself.
    // Native CheckIdCardAccess, HasRequiredItems, controller/door checks and feedback stay intact.
    private static IEnumerable<CodeInstruction> CredentialReader(IEnumerable<CodeInstruction> instructions)
    {
        var getter=AccessTools.PropertyGetter(typeof(Inventory),nameof(Inventory.AllItems));
        int sites=0;
        foreach (var op in instructions)
        {
            if (op.Calls(getter))
            {
                yield return new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(op);
                yield return new CodeInstruction(OpCodes.Ldarg_1);
                op.opcode=OpCodes.Call;op.operand=AccessTools.DeclaredMethod(typeof(Actions),nameof(PresentCard));sites++;
            }
            yield return op;
        }
        if(sites!=1)throw new MissingMethodException($"Unexpected ID check count {sites}");
    }

    // A denied press must be diagnosable without logging a player's name, location or inventory.
    private static double nextPanelReport;
    private static void DeniedPanel(Item __instance, Character user, bool __result)
    {
        if (__result || user != Character.Controlled || !Managed(user) || !user.IsKeyHit(InputType.Select) ||
            Timing.TotalTime < nextPanelReport || expanded || quiet > 0) return;
        var part = (ItemComponent)__instance.GetComponent<Door>() ?? __instance.GetComponent<Controller>();
        if (part == null || part is Controller b && !SimpleButton(b)) return;
        nextPanelReport = Timing.TotalTime + 3;
        var sub = __instance.Submarine;
        string needs = string.Join(";",part.RequiredItems.SelectMany(k => k.Value.Select(r => k.Key+":"+string.Join(",",r.Identifiers))));
        string reason = !Able(user) ? "disabled" : !user.CanInteractWith(__instance,checkLinked:false) ? "reach" :
            !__instance.IsInteractable(user) ? "blocked" : sub?.RequireSubmarineSpecificIdCards == true ? "sub-id" :
            !PublicPanelLocation(sub) ? "location" : !part.HasAccess(user) ? "credential" : "interaction";
        Ptc.Notice($"Door: {__instance.Prefab.Identifier}/{__instance.ID} {sub?.Info?.Type}/{sub?.TeamID} {reason} [{needs}]");
    }
}
