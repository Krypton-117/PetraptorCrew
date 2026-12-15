using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Xml.Linq;
using Barotrauma;
using HarmonyLib;

namespace PetraptorCrew;

internal static partial class Ptc
{
    // InitRound assigns one random spawn per crew entry, independent of the saved rope.
    // Use the holder's actual waypoint only at the native Character.Create call. No live
    // movement, edits to shared spawn lists, inventory transfer or replacement controller.
    private static IEnumerable<CodeInstruction> SpawnTogether(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        var indexed = AccessTools.PropertyGetter(typeof(List<WayPoint>), "Item");
        int matches = 0;
        for (int i = 0; i < code.Count; i++)
        {
            var op = code[i];
            if (i + 1 < code.Count && op.Calls(indexed) && code[i + 1].operand is MethodInfo { Name: "get_WorldPosition" })
            {
                yield return new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(op);
                op.opcode = OpCodes.Call;
                op.operand = AccessTools.DeclaredMethod(typeof(Ptc), nameof(CrewWaypoint));
                matches++;
            }
            yield return op;
        }
        if (matches != 1) throw new MissingMethodException($"CrewManager.InitRound spawn sites: {matches}");
    }

    private static WayPoint CrewWaypoint(List<WayPoint> points, int index, CrewManager crew)
    {
        var original = points[index];
        if (!Active || crew != GameMain.GameSession.CrewManager || Store.Element("tether") is not XElement lines) return original;
        var roster = crew.GetCharacterInfos().ToArray();
        if (points.Count != roster.Length || !DragonJob(roster[index]) || !records.TryGetValue(roster[index], out var pet)) return original;
        var ids = roster.Select(x => records.TryGetValue(x, out var data) ? data.Id : "").ToArray();
        int owner = SpawnBinding.FindHolder(lines, pet.Id, ids);
        return owner >= 0 && !DragonJob(roster[owner]) && points[owner]?.CurrentHull != null ? points[owner] : original;
    }
}
