using System;
using System.Linq;
using System.Xml.Linq;
using Barotrauma;
using HarmonyLib;
namespace PetraptorCrew;
internal static class Acquisition
{
    private static readonly Action<StatusEffect.CharacterSpawnInfo,int> SetLimit=AccessTools.PropertySetter(
        typeof(StatusEffect.CharacterSpawnInfo),nameof(StatusEffect.CharacterSpawnInfo.TotalMaxCount))
        .CreateDelegate<Action<StatusEffect.CharacterSpawnInfo,int>>();
    private static XAttribute limit;
    private static string originalLimit;
    // Also handle an egg that was instantiated before the content-loaded callback.
    internal static void AllowCompanions(StatusEffect effect)
    {
        foreach(var spawn in effect.SpawnCharacters)
            if(spawn.SpeciesName==Ptc.Species && spawn.TotalMaxCount==2)SetLimit(spawn,0);
    }
    internal static void Apply()
    {
        if(limit!=null || !GameMain.IsSingleplayer)return;
        using var resource=typeof(Acquisition).Assembly.GetManifestResourceStream("PetraptorCrew.Acquisition.xml") ?? throw new InvalidOperationException("Missing acquisition table");
        var spec=XElement.Load(resource);
        var prefab=ItemPrefab.Prefabs[((string)spec.Attribute("egg")).ToIdentifier()];
        var root=prefab.ConfigElement.Element;
        var spawn=root.Descendants().Single(x=>x.Name.LocalName.Equals("spawncharacter",StringComparison.OrdinalIgnoreCase)&&string.Equals((string)x.Attribute("speciesname"),(string)spec.Attribute("species"),StringComparison.OrdinalIgnoreCase));
        if(!root.Descendants().Any(x=>x.Name.LocalName.Equals("containable",StringComparison.OrdinalIgnoreCase) && (string)x.Attribute("items")== (string)spec.Attribute("hatchItem")))throw new InvalidOperationException("Pet egg recipe differs from the expected vanilla content.");
        limit=spawn.Attributes().FirstOrDefault(a=>a.Name.LocalName.Equals("totalmaxcount",StringComparison.OrdinalIgnoreCase));
        originalLimit=limit?.Value;
        if(limit!=null && originalLimit=="2")limit.Value="0";
    }
    internal static void Restore()
    {
        if(limit?.Value=="0")limit.Value=originalLimit;
        limit=null;
    }
}
