using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Barotrauma;
using static PetraptorCrew.CombatRules;

namespace PetraptorCrew;

internal static partial class Combat
{
    private sealed class BodyState
    {
        internal Guid Id = Guid.NewGuid();
        internal int Bites;
        internal bool Provoked;
        // null = no death record, empty = non-hostile or conflicting records.
        // A positive record is always relative to campaign Team1.
        internal string HostileSpecies;

        internal void MergeDeath(string proof)
        {
            if (HostileSpecies == null) HostileSpecies = proof;
            else if (!string.Equals(HostileSpecies, proof, StringComparison.OrdinalIgnoreCase)) HostileSpecies = "";
        }

        internal bool Confirms(string species) => !string.IsNullOrWhiteSpace(HostileSpecies) &&
            string.Equals(HostileSpecies, species, StringComparison.OrdinalIgnoreCase);

        internal void CountBite() => Bites = Math.Min(MaxBites, Bites + 1);
    }

    private static ConditionalWeakTable<Character, BodyState> bodies = new();
    private static readonly Dictionary<Guid, BodyState> origins = new();
    private static ConditionalWeakTable<Character, XElement> pendingCooldowns = new();

    private static int BitesUsed(Character c) => bodies.TryGetValue(c, out var state) ? state.Bites : 0;
    private static bool Provoked(Character c) => bodies.TryGetValue(c, out var state) && state.Provoked;
    private static void Provoke(Character c) => bodies.GetOrCreateValue(c).Provoked = true;
    private static void ConsumeBite(Character c) => bodies.GetOrCreateValue(c).CountBite();

    // Kill invokes mission, AI and crew callbacks after switching isDead. Snapshot
    // while identity, pacification, ownership and E6 still describe a living target.
    private static void BeforeDeath(Character __instance, out string __state)
    {
        __state = null;
        if (!Ptc.Active || __instance.Removed || __instance.IsDead || __instance.GodMode ||
            __instance.CharacterHealth.Unkillable) return;
        __state = "";
        var crew = GameMain.GameSession.CrewManager;
        if (crew == null || __instance.IsMachine) return;
        foreach (var ally in crew.GetCharacters())
        {
            if (ally == null || ally.TeamID != CharacterTeamType.Team1 || !Hostile(ally, __instance)) continue;
            __state = __instance.SpeciesName.Value;
            break;
        }
    }

    private static void AfterDeath(Character __instance, string __state)
    {
        if (__state == null || !__instance.IsDead) return;
        bodies.GetOrCreateValue(__instance).MergeDeath(__state);
        if (Ptc.Get(__instance) is { } p) AdvanceFeign(p, 0f, false, false, false);
    }

    private static void AfterRevive(Character __instance)
    {
        if (!__instance.IsDead && bodies.TryGetValue(__instance, out var state)) state.HostileSpecies = null;
    }

    internal static bool HostileCorpse(Character ally, Character target) => Ptc.Active && ally != null &&
        !ally.Removed && !ally.IsDead && ally.TeamID == CharacterTeamType.Team1 && Ptc.Crew(ally) &&
        target != null && target != ally && !target.Removed && target.IsDead && !target.IsMachine &&
        !target.IsPet && !Ptc.Is(target) && !Ptc.Crew(target) && !Ptc.OwnedPet(target) &&
        target.TeamID != ally.TeamID && bodies.TryGetValue(target, out var state) &&
        state.Confirms(target.SpeciesName.Value) && !Resonates(target);

    // Native health XML travels with the actual body. Never match on entity id, name or position.
    private static void SaveBody(CharacterHealth __instance, XElement healthElement)
    {
        if (!Ptc.Active) return;
        var c = __instance.Character;
        if (Ptc.Is(c) && !c.IsDead && c.AnimController?.Limbs != null)
        {
            RestoreCooldowns(c);
            foreach (var limb in c.AnimController.Limbs)
            {
                if (limb.attack is not { Ranged: false } attack) continue;
                if (attack.CoolDownTimer > 0f) healthElement.SetAttributeValue($"ptc_cd_{limb.Params.ID}", attack.CoolDownTimer);
                if (attack.SecondaryCoolDownTimer > 0f) healthElement.SetAttributeValue($"ptc_alt_{limb.Params.ID}", attack.SecondaryCoolDownTimer);
            }
        }
        if (!bodies.TryGetValue(c, out var state)) return;
        WriteMetadata(healthElement, state);
    }

    private static void WriteMetadata(XElement healthElement, BodyState state)
    {
        origins[state.Id] = state;
        healthElement.SetAttributeValue("ptc_origin", state.Id.ToString("N"));
        healthElement.SetAttributeValue("ptc_bites", state.Bites);
        healthElement.SetAttributeValue("ptc_provoked", state.Provoked);
        healthElement.SetAttributeValue("ptc_hostile_species", state.HostileSpecies);
    }

    private static void LoadBody(CharacterHealth __instance, XElement element)
    {
        if (!Ptc.Active) return;
        var c = __instance.Character;
        if (Ptc.Get(c) is { } member) AdvanceFeign(member, 0f, false, false, false);
        // Health may load before the campaign has linked this animal to a Partner.
        // Retain only our two native cooldown attributes per limb, never the save tree.
        if (c.SpeciesName == Ptc.Species || Ptc.Is(c) || c.SpeciesName.Value.StartsWith("ptc_",StringComparison.OrdinalIgnoreCase))
        {
            pendingCooldowns.Remove(c);
            XElement timers = null;
            foreach (var attribute in element.Attributes())
            {
                var name = attribute.Name.LocalName;
                if (!name.StartsWith("ptc_cd_", StringComparison.Ordinal) && !name.StartsWith("ptc_alt_", StringComparison.Ordinal)) continue;
                (timers ??= new XElement("timers")).SetAttributeValue(name, attribute.Value);
            }
            if (timers != null)
            {
                pendingCooldowns.Add(c, timers);
                if (Ptc.Is(c)) RestoreCooldowns(c);
            }
        }
        var state = ReadMetadata(element);
        // An older or partial record can carry a shared bite counter without
        // proving allegiance. Never borrow a positive proof from a stale alias.
        if (c.IsDead && (state == null || element.Attribute("ptc_hostile_species") == null))
        {
            if (state != null) state.MergeDeath("");
            else if (bodies.TryGetValue(c, out var previous)) previous.MergeDeath("");
        }
        if (state == null) return;
        bodies.Remove(c);
        bodies.Add(c, state);
    }

    private static void RestoreCooldowns(Character c)
    {
        if (!pendingCooldowns.TryGetValue(c, out var timers) || c.AnimController?.Limbs == null) return;
        foreach (var limb in c.AnimController.Limbs)
        {
            if (limb.attack is not { Ranged: false } a) continue;
            if (timers.Attribute($"ptc_cd_{limb.Params.ID}") is { } primary)
                a.CoolDownTimer = Seconds(primary, a.CoolDown * (1f + a.CoolDownRandomFactor));
            if (timers.Attribute($"ptc_alt_{limb.Params.ID}") is { } secondary)
                a.SecondaryCoolDownTimer = Seconds(secondary, a.SecondaryCoolDown * (1f + a.CoolDownRandomFactor));
        }
        pendingCooldowns.Remove(c);
    }

    private static BodyState ReadMetadata(XElement element)
    {
        if (!Guid.TryParse((string)element.Attribute("ptc_origin"), out Guid id) || id == Guid.Empty) return null;
        if (!origins.TryGetValue(id, out var state)) origins.Add(id, state = new BodyState { Id = id });
        if (element.Attribute("ptc_hostile_species") is { } proof) state.MergeDeath(proof.Value);
        state.Bites = Math.Max(state.Bites, Math.Clamp(Number(element, "ptc_bites"), 0, MaxBites));
        state.Provoked |= bool.TryParse((string)element.Attribute("ptc_provoked"), out var v) && v;
        return state;
    }

    private static int Number(XElement x, string key) => int.TryParse((string)x.Attribute(key), NumberStyles.Integer,
        CultureInfo.InvariantCulture, out int value) ? value : 0;
    private static float Seconds(XAttribute x, float max) => float.TryParse(x.Value,
        NumberStyles.Float, CultureInfo.InvariantCulture, out float value) ? Remaining(value, max) : 0f;

    // MemberSchema owns the Partner timers. The native health callbacks carry the body metadata.
    internal static void Save() { }

    internal static void Reset()
    {
        bodies = new();
        meals = new();
        attempt = default;
        resonating = false;
        foreach (var c in Ptc.All) AdvanceFeign(Ptc.Get(c), 0f, false, false, false);
        pendingCooldowns = new();
        origins.Clear();
        waves.Clear();
        swing = null;
        source = default;
        pending = default;
    }
}
