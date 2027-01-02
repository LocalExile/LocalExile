using GameServer.Core;
using GameServer.Core.World;
using GameServer.Data.Terrain.Generation;


/// <summary>Native OT footprints for NPCs and functional scenery. Loot and waypoints stay nonblocking.</summary>
public static class StationaryCollision
{
    /// <summary>Fills this type's game data at startup (the world loader, before the Gateway listens).</summary>
    public static void LoadStationaryCollisionData()
    {
        Types = LoadTypes();
        Radii = LoadRadii();
        Hulls = LoadHulls();
    }

    public sealed record Profile(int Size, bool Blocking, bool Static, string? Model)
    {
        /// <summary>The .ot's <c>block_league_flag</c>: the object is a body only for a player with this league quest flag
        /// (type +0x26, tested by 0x141e87180 in the client's searches and steps). Others walk through it.</summary>
        public string? BlockingLeagueFlag { get; init; }
        /// <summary>The .ot's <c>unblock_league_flag</c>: the object stops blocking once the player has this league quest flag.</summary>
        public string? UnblockingLeagueFlag { get; init; }
        /// <summary>The .ot's <c>block_quest_flag</c>: the object is a body only for a player with this quest flag.</summary>
        public string? BlockingQuestFlag { get; init; }
        /// <summary>The .ot's <c>unblock_quest_flag</c>: the object stops blocking once the player has this quest flag.</summary>
        public string? UnblockingQuestFlag { get; init; }
        public bool HasFlagCondition => BlockingLeagueFlag is not null || UnblockingLeagueFlag is not null
            || BlockingQuestFlag is not null || UnblockingQuestFlag is not null;
        public int BlockerSize(double? hull) => Blocking ? Math.Max(0, Size - 1) : hull > 0 ? 0 : -1;
    }

    /// <summary>The league quest flags the types' <c>block_league_flag</c> and <c>unblock_league_flag</c> name, by the
    /// client's id. League quest flags are no table: the ids are the client's built-in list's (21-hideouts.md §1).</summary>
    static readonly Dictionary<string, int> LeagueFlags = new(StringComparer.Ordinal)
    {
        ["HaveGuild"] = Quests.League.HaveGuild, ["DelveEncounterComplete"] = Quests.League.DelveEncounterComplete,
        ["EinharMissionComplete"] = Quests.League.EinharMissionComplete, ["KiracUnlocked"] = Quests.League.KiracUnlocked,
        ["LillyHideoutUnlocked"] = Quests.League.LillyHideoutUnlocked,
        ["VillageKingsmarchUnlocked"] = Quests.League.VillageKingsmarchUnlocked,
        ["ChayulaLeagueAreaUnlocked"] = Quests.League.ChayulaLeagueAreaUnlocked,
        ["BlightEncounterComplete"] = 372, ["NecropolisAreaUnlocked"] = 419, ["FirstBetrayalEncounterComplete"] = 592,
        ["FirstIncursionComplete"] = 606, ["EagonUnlocked"] = 635, ["EagonIntroductionSeen"] = 1493, ["TaneOctaviusEncountered"] = 660,
        ["ExpeditionDannigMet"] = 1092, ["ExpeditionGwennenMet"] = 1093, ["ExpeditionTujenMet"] = 1094,
        ["ExpeditionRogMet"] = 1095, ["HellscapeNPCUnlocked"] = 1155, ["VillageKingsmarchRecombinatorUnlocked"] = 1578,
        ["ChayulaTreeJuiced1"] = 1594, ["ChayulaTreeJuiced3"] = 1596, ["ChayulaTreeJuiced7"] = 1600,
        ["AtlasPassAccess1"] = 375, ["AtlasPassAccess2"] = 376, ["AtlasPassAccess3"] = 377, ["AtlasPassAccess4"] = 378,
        ["AtlasPassAccess5"] = 379, ["AtlasPassAccess6"] = 380, ["AtlasPassAccess7"] = 381, ["AtlasPassAccess8"] = 382,
        ["AtlasPassAccess9"] = 1264, ["AtlasPassAccess10"] = 1265, ["AtlasPassAccess11"] = 1266, ["AtlasPassAccess12"] = 1267,
        ["AtlasPassAccess13"] = 1276, ["AtlasPassAccess14"] = 1277, ["TurnInChayulaBodyPart9"] = 1609,
    };

    /// <summary>The league quest flag a player needs for this type to be a body to them; null for a type without one.</summary>
    public static int? BlockingFlag(Profile type) =>
        type.BlockingLeagueFlag is { } name && LeagueFlags.TryGetValue(name, out int id) ? id : null;

    /// <summary>The league quest flag that clears this type's body; null for a type without one.</summary>
    public static int? UnblockingFlag(Profile type) =>
        type.UnblockingLeagueFlag is { } name && LeagueFlags.TryGetValue(name, out int id) ? id : null;

    public static IReadOnlySet<uint> StaticPositionedTypes { get; private set; } = new HashSet<uint>();

    static Dictionary<string, Profile> Types = default!;

    internal readonly record struct ChestProfile(int Size, bool Blocking)
    {
        public void Place(Player player, uint id, int x, int y, bool actorOrChest = true)
        {
            if (Blocking)
                player.SetObjectBlocker(id, x, y, Size, actorOrChest, collisionRadius: null, blocks: null, phased: true);
            else player.RemoveBlocker(id);
        }
    }

    static Dictionary<string, ChestProfile> Chests = new(StringComparer.OrdinalIgnoreCase);

    internal static ChestProfile Chest(string type, int fallback = 1) =>
        Chests.GetValueOrDefault(type, new ChestProfile(fallback, true));

    static Dictionary<string, Profile> LoadTypes()
    {
        var types = Load();
        // NPCs.dat registers Id aliases on Metadata's OT (e.g. later-act versions of a town NPC).
        foreach (var npc in ClientTables.Table("NPCs"))
            if (npc.TextOrNull("Id") is { } id && !types.ContainsKey(id)
                && npc.TextOrNull("Metadata") is { } metadata
                && types.TryGetValue(metadata, out var shape)) types[id] = shape;
        // Chests override the inherited Positioned size. The OT still decides whether the body is solid.
        var chests = new Dictionary<string, ChestProfile>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in ClientTables.TableOrEmpty("Chests"))
        {
            if (row.TextOrNull("Id") is not { Length: > 0 } id || row.IntOrNull("__col2") is not int size) continue;
            var own = types.GetValueOrDefault(id);
            var profile = own ?? types.GetValueOrDefault(row.TextOrNull("InheritsFrom") ?? "");
            bool blocks = size > 0 && (profile?.Blocking ?? true);
            chests[id] = new(Math.Max(1, size) - 1, blocks);
            if (own is not null) types[id] = own with { Size = Math.Max(1, size), Blocking = blocks };
        }
        Chests = chests;
        return types;
    }
    static Dictionary<string, double> Radii = default!;
    static Dictionary<string, DoodadHull> Hulls = default!;

    static Dictionary<string, double> LoadRadii()
    {
        var radii = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var r in ClientTables.TableOrEmpty("hideout_collision_radii")) radii.TryAdd(r.Text("model")!, r.Real("radius"));
        return radii;
    }

    static Dictionary<string, DoodadHull> LoadHulls()
    {
        var hulls = new Dictionary<string, DoodadHull>(StringComparer.Ordinal);
        foreach (var r in ClientTables.TableOrEmpty("hideout_collision_hulls").OrderBy(r => r.Int("ord")))
        {
            if (r.TextOrNull("model") is not { Length: > 0 } model || r.TextOrNull("kind") is not { } kind) continue;
            int layer = r.Int("layer");
            if (layer is not (0 or 1)) continue;
            double[] vals = r.Reals("coords");
            if (!hulls.TryGetValue(model, out var hull)) hulls[model] = hull = new DoodadHull();
            var section = hull.Sections[0];
            if (kind == "tri" && vals.Length >= 6)
                section.Triangles[layer].Add([(float)vals[0], (float)vals[1], (float)vals[2], (float)vals[3], (float)vals[4], (float)vals[5]]);
            else if (kind == "circle" && vals.Length >= 3)
                section.Circles[layer].Add(((float)vals[0], (float)vals[1], (float)vals[2]));
        }
        return hulls;
    }

    /// <summary>Whether <paramref name="type"/> blocks a phasing walk (<c>0x141e65ae0</c>): either it carries a
    /// <c>block_*</c>/<c>unblock_*</c> Positioned flag, or it is a static object with a default-section Hull.</summary>
    public static bool StopsPhasing(string type, string? model = null)
    {
        if (Types.GetValueOrDefault(type) is not { } p) return false;
        if (p.HasFlagCondition) return true;
        if (!p.Static) return false;
        string path = model ?? p.Model ?? "";
        if (path.Length == 0) return false;
        if (Hulls.ContainsKey(path) || Radii.ContainsKey(path)) return true;
        return ServerLevels.ModelHull(path) is { Sections: [var s0, ..] }
            && (s0.Triangles[0].Count > 0 || s0.Triangles[1].Count > 0
                || s0.Circles[0].Count > 0 || s0.Circles[1].Count > 0);
    }

    public static Profile For(string type) => Types.GetValueOrDefault(type)
        ?? throw new InvalidOperationException($"Missing collision metadata for {type}; run scripts/dev/extract-data.ps1");

    public static (int Size, double? Hull) Resolve(string type, string? model = null)
    {
        var p = For(type);
        double? hull = p.Static && Radii.TryGetValue(model ?? p.Model ?? "", out double r) && r > 0 ? r : null;
        return (p.BlockerSize(hull), hull);
    }

    /// <summary>Rasterizes the exact rotated/mirrored static <see cref="HullMask"/> for <paramref name="type"/> at
    /// (<paramref name="x"/>, <paramref name="y"/>); falls back to <c>ServerLevels.ModelHull</c> when absent from
    /// <c>hideout_collision_hulls</c>.</summary>
    public static HullMask? ResolveHull(string type, int x, int y, float rotation, string? model = null,
        float scale = 1f, bool mirrored = false)
    {
        var p = For(type);
        if (!p.Static) return null;
        if (!float.IsFinite(rotation) || !float.IsFinite(scale) || scale <= 0f) return null;
        string path = model ?? p.Model ?? "";
        if (path.Length == 0) return null;
        var hull = Hulls.GetValueOrDefault(path);
        if (hull is null)
            hull = ServerLevels.ModelHull(path);
        else if (rotation != 0f && ServerLevels.ModelHull(path) is { DisableRotation: true })
            rotation = 0f;
        return hull?.ToHullMask(new PlacedDoodad(path, x, y, rotation, scale, mirrored));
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
                {
                    BlockingLeagueFlag = t.TextOrNull("positioned_block_league_flag"),
                    UnblockingLeagueFlag = t.TextOrNull("positioned_unblock_league_flag"),
                    BlockingQuestFlag = t.TextOrNull("positioned_block_quest_flag"),
                    UnblockingQuestFlag = t.TextOrNull("positioned_unblock_quest_flag"),
                };
        }
        StaticPositionedTypes = positioned;
        return result;
    }
}
