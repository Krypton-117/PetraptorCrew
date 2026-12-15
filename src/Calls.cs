using System;
using System.IO;
using System.Collections.Generic;
using Barotrauma;
using Barotrauma.Sounds;
using Microsoft.Xna.Framework;
namespace PetraptorCrew;
internal static partial class Calls
{
    static partial void AssociateVoice(SoundChannel channel, Character c);
    private static readonly Dictionary<string,Sound> clips=new();
    private static readonly Dictionary<string,double> next=new();
    private static readonly HashSet<string> missing=new();
    private static readonly string[] cues={"alert","bite","crack","feed","help","rally","ram","retreat","roar"};
    private static readonly Dictionary<string,int> variations=new();
    private static bool prepared;
    // OggSound decodes asynchronously. Load the short clips before the first event.
    internal static void Prepare()
    {
        if(prepared || GameMain.SoundManager==null)return;
        prepared=true;
        foreach(string cue in cues)
        for(int i=0;i<2;i++)
        {
            var name=cue+i;
            try
            {
                var folder=Path.GetDirectoryName(ItemPrefab.Prefabs["ptc_armor".ToIdentifier()].InventoryIcon.FullPath);
                var sound=GameMain.SoundManager.LoadSound(Path.Combine(folder,"Calls",name+".ogg"));
                if(sound!=null)clips[name]=sound;
            }
            catch(Exception ex){missing.Add(name);Ptc.Notice(name+": "+ex.Message);}
        }
    }
    internal static bool Emit(Character c,string cue)
    {
        if(!Ptc.Active || !Ptc.Is(c) || c.Removed || GameMain.SoundManager==null || (next.TryGetValue(cue,out var until) && until>Timing.TotalTime))return false;
        bool impact=cue is "bite" or "ram" or "crack";
        Prepare();
        int variant=variations.GetValueOrDefault(cue);
        string name=cue+variant;
        if(missing.Contains(name) || !clips.TryGetValue(name,out var sound) || sound.Loading || sound.Disposed)return false;
        try
        {
            var channel=SoundPlayer.PlaySound(sound,c.WorldPosition,impact?.67f:.78f,impact?850:1400,1.09f-.054f*Ptc.Get(c).Stage,c.CurrentHull);
            if(channel==null)return false;
            AssociateVoice(channel,c);
            variations[cue]=1-variant;
            next[cue]=Timing.TotalTime+(impact?.24:cue=="help"?12:3);
            return true;
        }
        catch(Exception ex){missing.Add(name);Ptc.Notice(name+": "+ex.Message);return false;}
    }
    // Use the creature's actual XML voice, independently of combat cues and their timers.
    // The game owns CharacterSound.Sound. We only own the playback channel.
    private static SoundChannel voice;
    private static Character caller;
    private static float silentTail;
    internal static bool Calling(Character c) => caller != null && caller == c;

    internal static bool StartCall(Character c)
    {
        if (caller != null || c != Character.Controlled || !Ptc.Is(c) || !Ptc.Active) { return false; }
        var clip = c.GetSound(s => s.Type == CharacterSound.SoundType.Attack && s.Sound != null, random: true)
            ?? c.GetSound(s => (s.Type is CharacterSound.SoundType.Happy or CharacterSound.SoundType.Idle) && s.Sound != null, random: true);
        Sound sound = clip?.Sound;
        if (sound == null && GameMain.SoundManager is { Disabled: false })
        {
            Prepare();
            sound = clips.GetValueOrDefault("roar0");
        }
        if (sound?.Loading == true) { return false; }
        float range = clip?.Range ?? 1400f;
        if (GameMain.SoundManager is { Disabled: false } && sound is { Disposed: false })
        {
            voice = SoundPlayer.PlaySound(sound, c.WorldPosition, clip?.Volume ?? .78f, range, 1f,
                c.CurrentHull, clip?.IgnoreMuffling ?? false);
            AssociateVoice(voice, c);
        }
        // A disabled audio device or exhausted source pool must not block echolocation.
        silentTail = sound?.DurationSeconds > 0 ? (float)sound.DurationSeconds : 1.5f;
        caller = c;
        if (c.AiTarget is { } target) { target.SoundRange = Math.Max(target.SoundRange, range); }
        return true;
    }

    internal static void AdvanceCall(Character listener, float dt)
    {
        if (caller == null) { return; }
        silentTail -= dt;
        if (caller != listener || (voice is { ALSourceIndex: >= 0 } ? !voice.IsPlaying : silentTail <= 0))
        {
            StopCall();
            return;
        }
        if (voice is { ALSourceIndex: >= 0 }) { voice.Position = new Vector3(caller.WorldPosition, 0f); }
    }

    internal static void StopCall()
    {
        caller = null;
        silentTail = 0;
        voice?.Dispose();
        voice = null;
    }

    internal static void Reset(){StopCall();foreach(var s in clips.Values)s.Dispose();clips.Clear();next.Clear();missing.Clear();variations.Clear();prepared=false;}
}
