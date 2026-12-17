using System;
using System.Collections.Generic;
using Barotrauma;
using Barotrauma.Extensions;
using Barotrauma.Lights;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace PetraptorCrew;

internal static partial class Equip
{
    private const byte NightVisionFloor = 89;

    private sealed class NightVisionState
    {
        internal LightManager Manager;
        internal Color GlobalAmbient;
        internal Color GlobalDelta;
        internal readonly Dictionary<Hull, (Color Ambient, Color Delta)> HullAmbient = new();
    }

    private static NightVisionState activeNightVision;

    private static void BeginNightVision(LightManager __instance, out NightVisionState __state)
    {
        __state = null;
        Character controlled = Character.Controlled;
        if (__instance == null || !__instance.LightingEnabled || !Ptc.Active || !Ptc.Is(controlled)) { return; }

        var state = new NightVisionState
        {
            Manager = __instance,
            GlobalAmbient = __instance.AmbientLight
        };
        state.GlobalDelta = AmbientDelta(state.GlobalAmbient, RaiseAmbientFloor(state.GlobalAmbient));
        __state = state;
        activeNightVision = state;

        __instance.AmbientLight = RaiseAmbientFloor(state.GlobalAmbient);
        foreach (Hull hull in Hull.HullList)
        {
            Color original = hull.AmbientLight;
            Color effective = EffectiveHullAmbient(original);
            Color raised = RaiseAmbientFloor(effective);
            state.HullAmbient.Add(hull, (original, AmbientDelta(effective, raised)));
            hull.AmbientLight = raised;
        }
    }

    private static Exception EndNightVision(Exception __exception, NightVisionState __state)
    {
        if (__state == null) { return __exception; }
        try
        {
            __state.Manager.AmbientLight = __state.GlobalAmbient;
            foreach (var entry in __state.HullAmbient)
            {
                if (entry.Key != null) { entry.Key.AmbientLight = entry.Value.Ambient; }
            }
        }
        finally
        {
            if (activeNightVision == __state) { activeNightVision = null; }
        }
        return __exception;
    }

    private static void ResetNightVision()
    {
        if (activeNightVision != null) { EndNightVision(null, activeNightVision); }
    }

    private static Color EffectiveHullAmbient(Color ambient) => ambient == Color.TransparentBlack
        ? Color.Black
        : ambient.Multiply((float)(int)ambient.A / 255f).Opaque();

    private static Color RaiseAmbientFloor(Color ambient) => new(
        Math.Max((int)ambient.R, (int)NightVisionFloor),
        Math.Max((int)ambient.G, (int)NightVisionFloor),
        Math.Max((int)ambient.B, (int)NightVisionFloor),
        255);

    private static Color AmbientDelta(Color original, Color raised) => new(
        raised.R - original.R,
        raised.G - original.G,
        raised.B - original.B,
        255);

    private static Color RemoveNightVisionFloor(Color sample, Color delta) => new(
        Math.Max(0, sample.R - delta.R),
        Math.Max(0, sample.G - delta.G),
        Math.Max(0, sample.B - delta.B),
        sample.A);

    private static Color OriginalNightAmbient(Color ambient) => activeNightVision?.GlobalAmbient ?? ambient;

    private static Color NightVisionDelta(Vector2 screen, Camera cam)
    {
        NightVisionState state = activeNightVision;
        if (state == null) { return Color.Transparent; }
        Hull hull = Hull.FindHull(cam.ScreenToWorld(screen));
        return hull != null && state.HullAmbient.TryGetValue(hull, out var room)
            ? room.Delta
            : state.GlobalDelta;
    }
}
