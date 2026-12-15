using System;
using System.Linq;
using System.Xml.Linq;
namespace PetraptorCrew;

internal static class SpawnBinding
{
    internal static int FindHolder(XElement lines, string pet, string[] members)
    {
        bool Valid(string s) => Guid.TryParseExact(s, "N", out var value) && value != Guid.Empty;
        if (!Valid(pet) || members.Count(id => id == pet) != 1) return -1;
        var matches = lines.Elements("line").Where(x => (string)x.Attribute("pet") == pet).Take(2).ToArray();
        if (matches.Length != 1) return -1;
        var entry = matches[0];
        var holder = (string)entry.Attribute("holder");
        if (!Valid(holder) || holder == pet || members.Count(id => id == holder) != 1) return -1;
        foreach (string field in new[] {"gear", "unit", "holder"})
        {
            var id = (string)entry.Attribute(field);
            if (!Valid(id) || lines.Elements("line").Count(x => (string)x.Attribute(field) == id) != 1) return -1;
        }
        return Array.IndexOf(members, holder);
    }
}
