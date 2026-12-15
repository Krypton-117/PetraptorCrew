using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using Barotrauma;
using Barotrauma.Items.Components;
using Barotrauma.Networking;
using Barotrauma.Sounds;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace PetraptorCrew;

internal static class AcousticRules
{
    internal static float Range(float original, bool partner, bool water) =>
        partner && original > 0 && float.IsFinite(original) ? original * (water ? 5f : 10f) : original;

    internal static float SplashGain(float original, bool own, bool water) =>
        own && water ? original * .6f : original;

    internal static bool WorldCue(string tag, bool stream) => !stream && tag is not
        ("ambient" or "hull" or "music" or "uisound" or "flow" or "waterambiencein" or
         "waterambienceout" or "waterambiencemoving" or "fire" or "firemedium" or "firelarge");

    internal static bool Reaches(float distanceSquared, float radius) => radius > 0 && float.IsFinite(radius) &&
        float.IsFinite(distanceSquared) && distanceSquared > 1f && distanceSquared <= radius * radius;
}

internal static partial class Calls
{
    static partial void AssociateVoice(SoundChannel channel, Character c) => Equip.AssociateCue(channel, c);
}

internal static partial class Equip
{
    // Only touch positional cues. Never change a shared Sound, bus, AI hearing or global listener.
    private readonly record struct Mix(float Near, float Far, bool IgnoreMuffle, float? Gain = null, Entity Source = null);
    private static readonly Dictionary<SoundChannel, Mix> mixed = new();
    private static readonly List<SoundChannel> finished = new();
    private static Character listener, pendingCaller;
    private static bool submerged, callPressed;
    private static FieldInfo itemRoundSound;

    private static void InstallAcoustics(Harmony h)
    {
        Patch(h, typeof(Character), "set_Controlled", postfix: nameof(ListenerChanged));
        Patch(h, typeof(Character), nameof(Character.PlaySound), postfix: nameof(TrackCharacter));
        Patch(h, typeof(ChatMessage), nameof(ChatMessage.GetGarbleAmount), prefix: nameof(LocalSpeech));
        Patch(h, typeof(SoundPlayer), nameof(SoundPlayer.PlaySound), new[] { typeof(Sound), typeof(Vector2),
            typeof(float?), typeof(float?), typeof(float?), typeof(Hull), typeof(bool), typeof(bool) },
            prefix: nameof(PositionedCue), postfix: nameof(TrackCue));
        // Damage and splash bypass the five-argument Sound.Play used by SoundPlayer.
        Patch(h, typeof(Sound), nameof(Sound.Play), new[] { typeof(float), typeof(float), typeof(Vector2), typeof(bool) },
            prefix: nameof(DirectCue), postfix: nameof(TrackCue));
        var component = typeof(ItemComponent);
        var itemSound = component.Assembly.GetType("Barotrauma.Items.Components.ItemSound", true);
        itemRoundSound = AccessTools.Field(itemSound, "RoundSound") ?? throw new MissingFieldException(itemSound.FullName, "RoundSound");
        foreach (var entry in new[] {
            AccessTools.DeclaredMethod(component, "PlaySound", new[] { typeof(ActionType), typeof(Character) }),
            AccessTools.DeclaredMethod(component, "PlaySound", new[] { itemSound, typeof(Vector2) }),
            AccessTools.DeclaredMethod(component, "UpdateSounds") })
        {
            h.Patch(entry, transpiler: new HarmonyMethod(typeof(Equip), nameof(ItemRanges)),
                postfix: new HarmonyMethod(typeof(Equip), nameof(TrackLoop)));
        }
    }

    private static Character HearingOwner()
    {
        var c = Character.Controlled;
        // Character.Stun reports 1 during voluntary ragdoll, even while fully conscious.
        // Hearing belongs to the controlled animal, independent of movement and equipment.
        return Ptc.Is(c) && c is { Removed: false, Enabled: true, IsDead: false, AnimController: not null,
            CharacterHealth.Stun: <= 0, IsUnconscious: false } && Ptc.Active &&
            GameMain.GameSession.IsRunning && Screen.Selected == GameMain.GameScreen ? c : null;
    }

    private static bool WorldCue(Sound sound) => sound != null &&
        AcousticRules.WorldCue(sound.XElement?.Name.LocalName.ToLowerInvariant(), sound.Stream);

    private static float HeardRange(float range, Sound sound)
    {
        var c = HearingOwner();
        return c != null && WorldCue(sound) ? AcousticRules.Range(range, true, c.AnimController.InWater) : range;
    }

    // Character.SendSinglePlayerMessage -> ApplyDistanceEffect -> GetGarbleAmount.
    // Scale the speaker's already impaired range exactly once. Radio endpoints are items.
    private static void LocalSpeech(Entity listener, Entity sender, ref float range, float obstructionMultiplier)
    {
        if (listener is Character c && sender is Character && sender != c && obstructionMultiplier >= 1f &&
            c == HearingOwner() && !c.AnimController.InWater)
        {
            range = AcousticRules.Range(range, true, false);
        }
    }

    private static void PositionedCue(Sound sound, ref float? range, bool ignoreMuffling, out Mix __state)
    {
        __state = default;
        if (sound == null) { return; }
        float original = range ?? sound.BaseFar;
        float far = HeardRange(original, sound);
        if (far == original) { return; }
        __state = new Mix(original * .4f, original, ignoreMuffling);
        range = far;
    }

    private static void DirectCue(Sound __instance, Vector2 position, ref float gain, ref float range, out Mix __state)
    {
        __state = default;
        float far = HeardRange(range, __instance);
        if (far == range) { return; }
        float? originalGain = null;
        // Ragdoll.Splash forwards the exact limb position. Leave other swimmers and ambience alone.
        if (Character.Controlled.AnimController.InWater &&
            string.Equals(__instance.XElement?.Name.LocalName, "splash", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var limb in Character.Controlled.AnimController.Limbs)
            {
                if (!Usable(limb) || limb.WorldPosition != position) { continue; }
                originalGain = gain;
                gain = AcousticRules.SplashGain(gain, own:true, water:true);
                break;
            }
        }
        __state = new Mix(range * .4f, range, false, originalGain, originalGain.HasValue ? Character.Controlled : null);
        range = far;
    }

    private static void TrackCue(SoundChannel __result, Mix __state)
    {
        if (__state.Far > 0 && __result is { ALSourceIndex: >= 0 }) { mixed[__result] = __state; }
    }

    // ItemComponent tests ItemSound.Range before calling SoundPlayer, and writes the loop's
    // attenuation again afterwards. Read the same XML value at each independent gate.
    private static IEnumerable<CodeInstruction> ItemRanges(IEnumerable<CodeInstruction> instructions)
    {
        var getter = AccessTools.PropertyGetter(itemRoundSound.DeclaringType, "Range");
        int replaced = 0;
        foreach (var i in instructions)
        {
            if (!i.Calls(getter)) { yield return i; continue; }
            i.opcode = OpCodes.Ldfld;
            i.operand = itemRoundSound;
            yield return i;
            yield return CodeInstruction.Call(typeof(Equip), nameof(ItemRange));
            replaced++;
        }
        if (replaced == 0) { throw new MissingMemberException("ItemSound.Range"); }
    }

    private static float ItemRange(RoundSound cue) => HeardRange(cue.Range, cue.Sound);

    internal static void AssociateCue(SoundChannel channel, Entity source)
    {
        if (channel != null && mixed.TryGetValue(channel, out var cue) && cue.Source != source)
        { mixed[channel] = cue with { Source = source }; }
    }

    private static void TrackCharacter(Character __instance, SoundChannel ___soundChannel) => AssociateCue(___soundChannel, __instance);

    private static void TrackLoop(ItemComponent __instance, SoundChannel ___loopingSoundChannel, object ___loopingSound,
                                  List<SoundChannel> ___playingOneshotSoundChannels)
    {
        foreach (var shot in ___playingOneshotSoundChannels) { AssociateCue(shot, __instance.Item); }
        var loop = ___loopingSoundChannel;
        AssociateCue(loop, __instance.Item);
        if (loop == null || ___loopingSound == null || mixed.ContainsKey(loop) || HearingOwner() == null ||
            itemRoundSound.GetValue(___loopingSound) is not RoundSound cue) { return; }
        float far = ItemRange(cue);
        if (far == cue.Range) { return; }
        mixed[loop] = new Mix(cue.Range * .4f, cue.Range, cue.IgnoreMuffling, Source: __instance.Item);
        loop.Far = far;
        loop.Near = far * .4f;
    }

    // Rebase live voices and loops from the unscaled XML values, never from the previous mix.
    private static void ChangeMix(Character owner = null, bool water = false)
    {
        foreach (var (channel, original) in mixed)
        {
            if (channel.ALSourceIndex < 0 || channel.Sound.Disposed || !channel.IsPlaying) { continue; }
            channel.Near = AcousticRules.Range(original.Near, owner != null, water);
            channel.Far = AcousticRules.Range(original.Far, owner != null, water);
            if (original.Gain.HasValue && !channel.FadingOutAndDisposing)
            { channel.Gain = AcousticRules.SplashGain(original.Gain.Value, owner != null && original.Source == owner, water); }
            if (!original.IgnoreMuffle && channel.Position is Vector3 p)
            {
                channel.Muffled = SoundPlayer.ShouldMuffleSound(Character.Controlled, new Vector2(p.X, p.Y), channel.Far, null);
            }
        }
        if (owner == null) { mixed.Clear(); }
        finished.Clear();
    }

    private static void ListenerChanged()
    {
        if (listener != Character.Controlled && (listener != null || mixed.Count > 0 || pendingCaller != null))
        {
            // Preserve live positional channels when going straight from one partner to
            // another. A human (or ineligible) listener still releases every mix entry.
            ResetAcoustics(HearingOwner());
            ResetControls();
            ClearEchoes();
        }
    }

    private static void ResetAcoustics(Character next = null)
    {
        Calls.StopCall();
        pendingCaller = null;
        callPressed = false;
        ClearReturns();
        listener = next;
        submerged = next?.AnimController.InWater == true;
        ChangeMix(next, submerged);
    }

    static partial void SampleCallInput(ref bool held);

    private static void TickAcoustics(float dt)
    {
        Character c = HearingOwner();
        bool water = c?.AnimController.InWater == true;
        if (listener != c || submerged != water)
        {
            ChangeMix(c, water);
            ClearReturns();
            listener = c;
            submerged = water;
        }
        bool canCall = c != null && Ready(c) && !Ptc.Get(c).Feigning;
        Calls.AdvanceCall(canCall ? c : null, dt);
        if (!canCall || pendingCaller != null && pendingCaller != c) { pendingCaller = null; callPressed = false; }
        if (c == null) { return; }
        foreach (var channel in mixed.Keys)
        {
            if (channel.ALSourceIndex < 0 || !channel.IsPlaying) { finished.Add(channel); }
        }
        foreach (var channel in finished) { mixed.Remove(channel); }
        finished.Clear();
        UpdateReturns(dt);
        if (!canCall) { return; }
        bool held = PlayerInput.PrimaryMouseButtonHeld();
        SampleCallInput(ref held);
        if (!held && !PlayerInput.PrimaryMouseButtonClicked()) { callPressed = false; }
        held &= callPressed && bar[FreeCall] is { Enabled: true } button && Ptc.CanUseBar(c) && GUI.IsMouseOn(button);
        if ((held || pendingCaller == c) && !Calls.Calling(c) && Calls.StartCall(c))
        {
            pendingCaller = null;
            if (water) { SendPulse(c); }
        }
    }
}
