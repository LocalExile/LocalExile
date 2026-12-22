using GameServer.Core;


/// <summary>Native OT footprints for NPCs and functional scenery. Loot and waypoints stay nonblocking.</summary>
public static class StationaryCollision
{
    /// <summary>Fills this type's game data at startup (the world loader, before the Gateway listens).</summary>
    public static void LoadStationaryCollisionData()
    {
        Types = LoadTypes();
        Radii = LoadRadii();
    }

    public sealed record Profile(int Size, bool Blocking, bool Static, string? Model)
    {
        /// <summary>The .ot's <c>block_league_flag</c>: the object is a body only for a player with this league quest flag
        /// (type +0x26, tested by 0x141e87180 in the client's searches and steps). Others walk through it.</summary>
        public string? BlockingLeagueFlag { get; init; }
        public int BlockerSize(double? hull) => Blocking ? Math.Max(0, Size - 1) : hull > 0 ? 0 : -1;
    }

    /// <summary>The league quest flags the types' <c>block_league_flag</c> names, by the client's id. League quest flags are
    /// no table: the ids are the client's built-in list's (21-hideouts.md §1).</summary>
    static readonly Dictionary<string, int> LeagueFlags = new(StringComparer.Ordinal)
    {
        ["HaveGuild"] = Quests.League.HaveGuild, ["DelveEncounterComplete"] = Quests.League.DelveEncounterComplete,
        ["EinharMissionComplete"] = Quests.League.EinharMissionComplete, ["KiracUnlocked"] = Quests.League.KiracUnlocked,
        ["LillyHideoutUnlocked"] = Quests.League.LillyHideoutUnlocked,
        ["VillageKingsmarchUnlocked"] = Quests.League.VillageKingsmarchUnlocked,
        ["ChayulaLeagueAreaUnlocked"] = Quests.League.ChayulaLeagueAreaUnlocked,
        ["BlightEncounterComplete"] = 372, ["NecropolisAreaUnlocked"] = 419, ["FirstBetrayalEncounterComplete"] = 592,
        ["FirstIncursionComplete"] = 606, ["EagonUnlocked"] = 635, ["TaneOctaviusEncountered"] = 660,
        ["ExpeditionDannigMet"] = 1092, ["ExpeditionGwennenMet"] = 1093, ["ExpeditionTujenMet"] = 1094,
        ["ExpeditionRogMet"] = 1095, ["HellscapeNPCUnlocked"] = 1155, ["VillageKingsmarchRecombinatorUnlocked"] = 1578,
        ["ChayulaTreeJuiced1"] = 1594, ["ChayulaTreeJuiced3"] = 1596, ["ChayulaTreeJuiced7"] = 1600,
        ["AtlasPassAccess1"] = 375, ["AtlasPassAccess2"] = 376, ["AtlasPassAccess3"] = 377, ["AtlasPassAccess4"] = 378,
        ["AtlasPassAccess5"] = 379, ["AtlasPassAccess6"] = 380, ["AtlasPassAccess7"] = 381, ["AtlasPassAccess8"] = 382,
    };

    /// <summary>The league quest flag a player needs for this type to be a body to them; null for a type without one.</summary>
    public static int? BlockingFlag(Profile type) =>
        type.BlockingLeagueFlag is { } name && LeagueFlags.TryGetValue(name, out int id) ? id : null;

    public static IReadOnlySet<uint> StaticPositionedTypes { get; private set; } = new HashSet<uint>();

    static Dictionary<string, Profile> Types = default!;

    static Dictionary<string, Profile> LoadTypes()
    {
        var types = Load();
        // NPCs.dat registers Id aliases on Metadata's OT (e.g. later-act versions of a town NPC).
        foreach (var npc in ClientTables.Table("NPCs"))
            if (npc.TextOrNull("Id") is { } id && !types.ContainsKey(id)
                && npc.TextOrNull("Metadata") is { } metadata
                && types.TryGetValue(metadata, out var shape)) types[id] = shape;
        return types;
    }
    static Dictionary<string, double> Radii = default!;

    static Dictionary<string, double> LoadRadii()
    {
        var radii = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var r in ClientTables.TableOrEmpty("hideout_collision_radii")) radii.TryAdd(r.Text("model")!, r.Real("radius"));
        return radii;
    }

    public static Profile For(string type) => Types.GetValueOrDefault(type)
        ?? throw new InvalidOperationException($"Missing collision metadata for {type}; run scripts/dev/extract-data.ps1");

    public static (int Size, double? Hull) Resolve(string type, string? model = null)
    {
        var p = For(type);
        double? hull = p.Static && Radii.TryGetValue(model ?? p.Model ?? "", out double r) && r > 0 ? r : null;
        return (p.BlockerSize(hull), hull);
    }

    // The object_types rows with Positioned (positioned: the type has the component, whether or not it sets a field).
    public static Dictionary<string, Profile> Load()
    {
        var result = new Dictionary<string, Profile>(StringComparer.Ordinal);
        var positioned = new HashSet<uint>();
        foreach (var (type, t) in ObjectTypes.All())
        {
            if (t.BoolOrNull("positioned") != true) continue;
            int size = int.TryParse(t.TextOrNull("positioned_object_size"), out int n) ? n : 1;
            bool isStatic = ObjectTypes.Flag(t, "positioned_static") == true;
            if (isStatic && ObjectTypes.Components(t) is ["Positioned", ..] && !t.Texts("components").Contains("Sector"))
                positioned.Add(GameServer.Core.Protocol.Instance.InstanceEntities.ObjectTypeHash(type));
            result[type] = new(Math.Max(1, size), ObjectTypes.Flag(t, "positioned_blocking") == true,
                isStatic, t.TextOrNull("animated_object"))
                { BlockingLeagueFlag = t.TextOrNull("positioned_block_league_flag") };
        }
        StaticPositionedTypes = positioned;
        return result;
    }
}
