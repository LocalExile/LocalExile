using System.Text.Json;
using GameServer.Data.Terrain.Generation;
using GameServer.Core;

/// <summary>
/// The quest objects the engine creates itself (Quests.ObjectRule, ChestRule; Agents/docs/protocol/12-quests.md §5): what
/// each type is (its deserialized components from data/object-types.json, its Transitionable states, its size, its model)
/// and where an area places it, from a tile record of the Gateway's own generation (ServerLevels.Level.TileQuestObjects)
/// or a room line (AreaPopulation.LoadObjects).
/// <para>Quest chests without an .ot of their own (the Golden Hand's altar, Victario's stashes, Siosa's book stands) are
/// Chests.dat rows: the client builds them from InheritsFrom (QuestChest), with the row's AOFiles model.</para>
/// </summary>
public static class QuestObjectTypes
{
    /// <summary>Fills this type's game data at startup (the world loader, before the Gateway listens).</summary>
    public static void LoadGameData()
    {
        Catalog = Load();
    }

    /// <summary>A quest object type: its deserialized components in order, Transitionable's last state (2 when the .ot
    /// does not say), its Positioned size (object_size − 1, at least 1), whether it blocks, and the model when the type
    /// has no Animated model of its own (a Chests.dat row's AOFiles).</summary>
    public sealed record Info(string Type, IReadOnlyList<string> Components, int States, int Size, bool Blocking, string? Model)
    {
        /// <summary>Whether the .ot names its own model (Animated animated_object); one that does not takes the placing
        /// line's (the Aspirants' Plaza's LabyrinthAirlockPortal, LabyrinthAirlockPortal.ao in airlock.arm).</summary>
        public bool OwnModel { get; init; } = true;
        public bool ActorOrChest => Components.Contains("Actor") || Components.Contains("Chest");
        public string? AnimatedModel { get; init; }
        /// <summary>The .ot's Positioned <c>static</c>: unless the object is sent with no static position (flags1 0x20),
        /// the client stamps its model's Hull into the walk grid when it creates it (0x141d8bd20).</summary>
        public bool Static { get; init; }
    }

    /// <summary>Tile objects the quest engine may create: quest objects, quest chests, the Dark Altar and the quest
    /// doors, levers and gates of the areas' own objects (Metadata/Terrain/…/Objects/).</summary>
    public static bool IsTileQuestObject(string type) =>
        type.StartsWith("Metadata/QuestObjects/", StringComparison.Ordinal) || type.StartsWith("Metadata/Chests/QuestChests/", StringComparison.Ordinal)
        || type.StartsWith("Metadata/Monsters/IncaShadowBoss/", StringComparison.Ordinal)
        || type.StartsWith("Metadata/Monsters/Doedre/DoedreSewer/", StringComparison.Ordinal)
        || type.StartsWith("Metadata/Terrain/", StringComparison.Ordinal) && type.Contains("/Objects/", StringComparison.Ordinal);

    public static Info? Find(string type)
    {
        if (ObjectTypes.FindOverlay(type) is { } overlay)
            return new Info(overlay.Type, overlay.Components, Math.Max(2, overlay.TransitionStates),
                Math.Max(1, overlay.ObjectSize - 1), overlay.Blocking, overlay.Model)
            {
                AnimatedModel = overlay.Model,
                OwnModel = !overlay.Components.Contains("Animated") || overlay.Model is not null,
                Static = overlay.Static,
            };
        return Catalog?.GetValueOrDefault(type);
    }

    /// <summary>Quest doors and bridges that open in place (0x2bc Transitionable plays their .ot's on_transition,
    /// 0x1c6 lifts their TriggerableBlockage) instead of snapping via remove+recreate.</summary>
    public static bool OpensInPlace(string type) => type is
        "Metadata/Terrain/Labyrinth/Objects/LabyrinthAirlockDoor"
        or "Metadata/QuestObjects/Library/HiddenDoor"
        or "Metadata/QuestObjects/Act5/InnocenceShortcutDoor"
        or "Metadata/QuestObjects/Act5/BloodWingBlockingDoor"
        or "Metadata/Terrain/Act5/Area2/Objects/SlavePenSecurityDoor"
        or "Metadata/Terrain/Act5/Area6/Objects/Ossuary_HiddenDoor"
        or "Metadata/Terrain/Act7/Area12Level2/Objects/Arakaali_Bridge"
        or "Metadata/Monsters/IncaShadowBoss/IncaBossSpawner"
        // Belly of the Beast side doors and the wall to The Harvest: client on_transition PlayAnimationByIndex(2) / (0).
        // Not BellyArenaDoor: its oneWayDoor model looked the same after its one animation, so it would stay drawn when open.
        or "Metadata/Terrain/Mountain/Belly/Objects/BellyArseDoor"
        or "Metadata/Terrain/Mountain/Belly/Objects/BellyHarvestBlocker"
        or "Metadata/Terrain/EndGame/MapWolf/Objects/Gate_Boss1"
        or "Metadata/Terrain/EndGame/MapWolf/Objects/Gate_Boss2";

    static Dictionary<string, Info> Catalog = default!;

    public static Dictionary<string, Info> Load()
    {
        var types = new Dictionary<string, Info>(StringComparer.Ordinal);
        foreach (var (id, t) in ObjectTypes.All())
        {
            var components = ObjectTypes.Components(t);
            int states = t.IntOrNull("transitionable_num_states") ?? 2;
            int size = t.TextOrNull("positioned_object_size") is { } os && int.TryParse(os, out int s) ? Math.Max(1, s - 1) : 1;
            bool blocking = ObjectTypes.Flag(t, "positioned_blocking") == true;
            types[id] = new Info(id, components, Math.Max(2, states), size, blocking, null)
            {
                AnimatedModel = t.TextOrNull("animated_object"),
                OwnModel = !components.Contains("Animated") || t.TextOrNull("animated_object") is not null,
                Static = ObjectTypes.Flag(t, "positioned_static") == true,
            };
        }
        // Chests.dat rows without an .ot: their InheritsFrom's components, the row's model. Izaro's Treasure hard-mode
        // chests (IzaroChestHardMode1..37) and the LeagueAzmeri encounter chests (EncounterChest*) have no .ot either:
        // they take IzaroChestBase's/AzmeriChestBase's components and the row's AOFiles model.
        if (ClientTables.Has("Chests"))
        {
            foreach (var r in ClientTables.Table("Chests"))
            {
                if (r.Text("Id") is not { Length: > 0 } id) continue;
                bool quest = id.StartsWith("Metadata/Chests/QuestChests/", StringComparison.Ordinal);
                bool reliquary = id == "Metadata/Chests/Labyrinth/LabyrinthTrinketChest";
                bool leagueAzmeri = id.StartsWith("Metadata/Chests/LeagueAzmeri/", StringComparison.Ordinal);
                if (!quest && !reliquary && !leagueAzmeri && !id.StartsWith("Metadata/Chests/Labyrinth/Izaro/", StringComparison.Ordinal)
                    && !id.StartsWith("Metadata/Chests/Labyrinth/LabyrinthRewardSilver", StringComparison.Ordinal)) continue;
                string? model = r.Texts("AOFiles").FirstOrDefault();
                if (types.TryGetValue(id, out var own))
                {
                    if (quest || (reliquary && own.AnimatedModel is null) || (leagueAzmeri && own.AnimatedModel is null))
                        types[id] = own with { Model = model };
                    continue;
                }
                if (r.Text("InheritsFrom") is { } parent && types.TryGetValue(parent, out var basis))
                    types[id] = basis with { Type = id, Model = model };
            }
        }
        return types;
    }

    /// <summary>Where an area (at a seed) places quest objects: by type, its tile records (the Gateway's own generation:
    /// a placement with the record's height <c>Z</c> and virtual model), else the server's own placed rooms (with room-adjusted
    /// height <c>Z</c>, scale and mirror flag), else its captured room lines. Each source is read once, on the first question.</summary>
    public sealed class AreaPlacements(string area, uint seed, List<string> notes)
    {
        IReadOnlyList<PlacedTileObject>? tiles;
        IReadOnlyList<PlacedTileObject>? serverRooms;
        IReadOnlyList<AreaPopulation.RoomObject>? rooms;

        public List<GlyphQuest.Placement> Of(string type)
        {
            tiles ??= ServerLevels.For(area, seed)?.TileQuestObjects ?? [];
            var found = tiles.Where(o => o.Type == type)
                .Select(o => new GlyphQuest.Placement(o.Type, o.Model, o.X, o.Y, o.Rotation, float.IsNaN(o.Z) ? null : o.Z, o.Code)
                {
                    Flipped = o.Mirrored,
                    Scale = o.Scale,
                    VirtualModel = true,
                }).ToList();
            if (found.Count > 0) return found;
            serverRooms ??= ServerLevels.For(area, seed)?.RoomObjects ?? [];
            found = [.. serverRooms.Where(o => o.Type == type)
                .Select(o => new GlyphQuest.Placement(o.Type, o.Model, o.X, o.Y, o.Rotation, float.IsNaN(o.Z) ? null : o.Z, o.Code)
                {
                    Flipped = o.Mirrored,
                    Scale = o.Scale,
                })];
            if (found.Count > 0) return found;
            rooms ??= AreaPopulation.LoadObjects(area, seed, notes);
            return [.. rooms.Where(o => o.Type == type).Select(o => new GlyphQuest.Placement(o.Type, o.Model, o.X, o.Y, o.Angle, null, 0))];
        }
    }
}
