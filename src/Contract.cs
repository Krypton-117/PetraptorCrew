using System;
using System.Linq;
using System.Collections.Generic;
using System.Xml.Linq;
using Barotrauma;
using Microsoft.Xna.Framework;
namespace PetraptorCrew;
internal sealed class Partner
{
    internal string Id = Guid.NewGuid().ToString("N"), FollowId = "", Order = "stay", Stance = "defensive", Previous = "stay";
    internal Vector2 Destination;
    internal Character Target;
    internal float RoarLeft, ComboLeft;
    internal int Combo, ConfirmedHits;
    internal int Stage, TargetStage, Level, LastSettlement, Voyages, Kills, Rescues, Discoveries, Squad, Gene, Molt;
    internal string Origin="egg", Joined="", History="", Locations="";
    internal float Service, Recovery, RamRecovery;
    // Feeding and switching between indoor and outdoor bites must never reset the bite clock.
    internal bool Recovering(bool ram) => (ram ? RamRecovery : Recovery) > 0f;
    internal bool MigratedPet, Senses, Homing;
    // Transient controls are never restored with the durable order.
    internal bool Feeding, Feigning;
    internal float FeignSeconds;
    internal bool Guarding, ActiveFollow, BoostWanted, NeedsHelp;
}
internal static partial class Ptc
{
    internal static readonly string[] Bodies = { "mudraptor_pet", "ptc_subadult", "ptc_adult", "ptc_prime", "ptc_veteran" };
    internal static int StageFor(int level)=>level switch { >=12=>4, >=8=>3, >=4=>2, >=2=>1, _=>0 };
    internal static bool RamLimb(Limb limb) => limb != null && (limb.Name == "HeadArmor" || limb.type == LimbType.Head);
    internal static bool Shell(Limb limb)=>limb?.Name is "HeadArmor" or "ChestArmor" or "TailArmor" or "RightLegArmor" or "LeftLegArmor";
    internal static bool Plated(Character c)=>ItemAt(c,"armor") is { Condition: >0 };
    internal const string Species="mudraptor_pet";
    internal static bool Active => GameMain.IsSingleplayer && GameMain.GameSession?.GameMode is CampaignMode;
    internal static readonly Dictionary<Character,Partner> Partners = new();
    internal static IEnumerable<Character> All => Partners.Keys;
    internal static Partner Get(Character c) => c != null && Partners.TryGetValue(c, out var data) ? data : null;
    internal static bool Is(Character c) => c != null && Partners.ContainsKey(c);
    internal static bool Has(Character c,string key) => Is(c) && c.Info?.UnlockedTalents.Contains(("ptc_"+key).ToIdentifier()) == true;
    internal static bool Crew(Character c) => c != null && !c.Removed && GameMain.GameSession?.CrewManager?.GetCharacters().Contains(c)==true;
    internal static Item ItemAt(Character c,string key)
    {
        var i=key switch {"armor"=>6,"pack"=>7,"collar"=>8,"tether"=>9,_=>-1};
        var inv=c?.Inventory;
        var it=i>=0 && inv!=null && i<inv.Capacity ? inv.GetItemAt(i) : null;
        return it?.Prefab.Identifier.Value=="ptc_"+key ? it : null;
    }
    internal static Item Mouth(Character c) => c?.Inventory is {Capacity:>=6} inv ? inv.GetItemAt(4) ?? inv.GetItemAt(5) : null;
    // Let the host invalidate its localized-string cache on language changes.
    internal static string L(string key, string english)
        => TextManager.Get(key).Fallback(english).Value;
    internal static XElement Store = new XElement("ptc",new XAttribute("schema_version",3));
    internal static XElement Section(string name){var node=Store.Element(name); if(node==null)Store.Add(node=new XElement(name));return node;}
    internal static void Notice(string text)
    {
        Barotrauma.Plugins.PluginServiceProvider.GetService<Barotrauma.Plugins.IDebugConsole>().NewMessage("[Petraptor Crew] "+text);
#if PTC_LAB
        // The plugin service identifies its caller by assembly. Observe only a
        // successful dispatch, without interposing a generated dynamic method.
        Lab.ObserveIdleNotice();
#endif
    }
#if MODULE_TEST
    internal static string Id(Character c)=>Get(c)?.Id;
    internal static Character Find(string id)=>null;
    internal static bool OwnedPet(Character c)=>Is(c);
    internal static void Roar(Character c){}
    internal static bool OpenOrders(Character c)=>false;
    internal static bool CanUseBar(Character c)=>false;
    internal static bool CanBefriend(Character a,Character b)=>false;
#endif
}
