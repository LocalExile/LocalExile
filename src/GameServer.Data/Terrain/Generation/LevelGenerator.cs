using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using GameServer.Data.Ggpk;

namespace GameServer.Data.Terrain.Generation;

/// <summary>A topology an area can use (Topologies.dat): the graph file, its allowed orientations (+0x1c) and its
/// variant (+0x2c; 60 = default).</summary>
public sealed record TopologyInfo(string Graph, IReadOnlyList<int> Orientations, int Variant = 60);

/// <summary>What the generator needs to know about the area, read at the client's offsets of its WorldAreas row
/// (Agents/docs/re/011-level-generation.md §1): +0x14 town, +0x2a HASH16, +0x68 topologies, +0xe4 map area, +0x14e
/// randomness off (hideouts), +0x1e4 area type, +0x22a league chances (a WorldAreaLeagueChances row, read by byte
/// offset), and the Hideouts row discoverable in it (+0x42 enabled, +0x43 chance in 10 000). <see cref="League"/> is a
/// CoreLeagues row by index: +0x8a most per area, +0x8e needs a chance, +0xa0 not rolled here. <see cref="HideoutClaim"/>
/// is that Hideouts row's claim subarea (+0x2a, a WorldAreas id), <see cref="SubArea"/> the topologies of a WorldAreas
/// row by id (a graph node's "subarea=…"), <see cref="SubAreaRow"/> by row index (an extra terrain feature's world
/// area). +0x171 marks a Labyrinth area, +0x1bb a Labyrinth boss area. +0x192 is the
/// area's TSI override (<see cref="Master"/>: the EndGame Labyrinth's master_endgame.tsi, the Delve biomes').</summary>
public sealed record AreaInfo(string Id, bool IsTown, IReadOnlyList<TopologyInfo> Topologies, bool RandomnessDisabled = false,
    ushort Hash16 = 0, bool IsMapArea = false, int AreaType = 0, int Level = 1, Func<int, int>? LeagueChance = null,
    (bool Enabled, int Chance)? DiscoverableHideout = null, Func<int, (int Max, bool NeedsChance, bool Skip)>? League = null,
    string? HideoutClaim = null, Func<string, IReadOnlyList<TopologyInfo>?>? SubArea = null, bool IsLabyrinth = false,
    bool IsLabyrinthBoss = false, string? Master = null, Func<int, IReadOnlyList<TopologyInfo>?>? SubAreaRow = null,
    IReadOnlyDictionary<int, int>? Stats = null, RawDat? CoreLeagues = null, Func<string, RawDat>? Table = null)
{
    /// <summary>The area's own terrain plugin (WorldAreas +0x1fc → TerrainPlugins): the u16 id 0x1d's extra data names it
    /// by (<c>__col1</c>), 0 for none, and the row's Id.</summary>
    public ushort TerrainPlugin { get; init; }
    public string? TerrainPluginId { get; init; }

    /// <summary>World +0xd7, the HardMode (Ruthless) flag 0x1d sets (flag 0x22.6): the league rolls read
    /// <see cref="HardModeLeagueChance"/> (WorldAreas +0x23e) instead of <see cref="LeagueChance"/> (+0x22a), the Vaal side
    /// area is not rolled and <c>map_hard_mode_leagues</c> forces its CoreLeagues rows (<see cref="ExtraTerrainFeatures"/>).</summary>
    public bool HardMode { get; init; }

    /// <summary>The area's HardMode WorldAreaLeagueChances row (WorldAreas +0x23e, <c>LeagueChance2</c>), read by byte
    /// offset as <see cref="LeagueChance"/>.</summary>
    public Func<int, int>? HardModeLeagueChance { get; init; }

    /// <summary>The league-chances row the rolls read: <see cref="HardModeLeagueChance"/> in <see cref="HardMode"/>, else
    /// <see cref="LeagueChance"/> (<c>0x142051018</c>, <c>0x141ea8820</c>).</summary>
    public Func<int, int>? RolledLeagueChance => HardMode ? HardModeLeagueChance : LeagueChance;

    /// <summary>The TerrainPlugins Id of a u16 plugin id (<c>__col1</c>), null for none: how a plugin state 0x1d lists is
    /// told apart (<see cref="LevelGenerator.LeaguePluginFeature"/>). <see cref="Load"/> reads it from the game's
    /// TerrainPlugins when the pack has it.</summary>
    public Func<ushort, string?>? PluginName { get; init; }

    /// <summary>Resolves a WorldAreas Id (used by graph <c>subarea=...</c> tags) to its WorldAreas row index, or -1.</summary>
    public Func<string, int>? SubAreaWorldAreaRow { get; init; }

    /// <summary>This area's row index in <c>WorldAreas</c>, or -1 when unknown.</summary>
    public int WorldAreaRow { get; init; } = -1;

    /// <summary>Resolves an area level to the <c>IncursionBrackets.Incursion_WorldAreasKey</c> WorldAreas row (<c>Incursion_Room1..10</c>), or -1.</summary>
    public Func<int, int>? IncursionRoomWorldArea { get; init; }

    /// <summary>Resolves an <c>IncursionRooms.HASH16</c> to its <c>PastARMFile</c> path, or null.</summary>
    public Func<ushort, string?>? IncursionPastArm { get; init; }

    public Func<ushort, (string Id, string Path)?>? IncursionPresentRoom { get; init; }

    /// <summary>Resolves an <c>AzmeriFeatureRooms</c> row index to its <c>.arm</c> path (<c>__col2</c>) and space-separated
    /// extra node descriptions (<c>__col3</c>), or null.</summary>
    public Func<byte, (string ArmPath, string ExtraTags)?>? AzmeriFeatureRoom { get; init; }

    /// <summary>An area stat the server sends in 0x1d (1-based Stats ids), 0 when absent: what the generator reads through
    /// world +0x120's lookup (<c>0x142050dc0</c> and the league rolls). Without <see cref="Stats"/> every one is 0.</summary>
    public int Stat(int id) => Stats is { } s && s.TryGetValue(id, out int v) ? v : 0;

    static readonly ConditionalWeakTable<GamePack, Catalog> PackCatalogs = new();
    static readonly ConditionalWeakTable<TerrainCache, Catalog> CacheCatalogs = new();

    sealed class Catalog
    {
        readonly ConcurrentDictionary<string, RawDat> _tables = new(StringComparer.Ordinal);
        readonly RawDat _areas, _topologies, _leagues, _hideouts;
        readonly RawDat? _plugins, _azmeriRooms;
        readonly Dictionary<string, int> _areaById;
        readonly Dictionary<int, int> _hideoutByArea;
        readonly Dictionary<ushort, string>? _pluginById;
        readonly ConcurrentDictionary<int, IReadOnlyList<TopologyInfo>> _topologiesByArea = new();
        readonly ConcurrentDictionary<int, Func<int, int>> _chancesByRow = new();

        readonly Func<int, (int Max, bool NeedsChance, bool Skip)> _leagueDelegate;
        readonly Func<string, IReadOnlyList<TopologyInfo>?> _subAreaDelegate;
        readonly Func<int, IReadOnlyList<TopologyInfo>?> _subAreaRowDelegate;
        readonly Func<ushort, string?>? _pluginNameDelegate;
        readonly Func<string, int> _subAreaWorldAreaRowDelegate;
        readonly Func<byte, (string ArmPath, string ExtraTags)?>? _azmeriFeatureRoomDelegate;

        public Catalog(Func<string, byte[]?> read)
        {
            _areas = Dat(read, "WorldAreas");
            _topologies = Dat(read, "Topologies");
            _leagues = Dat(read, "CoreLeagues");
            _hideouts = Dat(read, "Hideouts");

            _areaById = new(_areas.Count, StringComparer.Ordinal);
            for (int r = 0; r < _areas.Count; r++)
                _areaById.TryAdd(_areas.String(r, 0), r);

            _hideoutByArea = new(_hideouts.Count * 2);
            for (int h = 0; h < _hideouts.Count; h++)
                foreach (int areaRow in _hideouts.RefList(h, 0x1a))
                    _hideoutByArea.TryAdd(areaRow, h);

            _plugins = read("Data/TerrainPlugins.datc64") is { } pluginData ? new RawDat(pluginData) : null;
            if (_plugins is not null)
            {
                _tables["TerrainPlugins"] = _plugins;
                _pluginById = new(_plugins.Count);
                for (int r = 0; r < _plugins.Count; r++)
                    _pluginById.TryAdd((ushort)_plugins.I32(r, 8), _plugins.String(r, 0));
            }
            try
            {
                if (read("Data/AzmeriFeatureRooms.datc64") is { } azmeriData)
                {
                    _azmeriRooms = new RawDat(azmeriData);
                    _tables["AzmeriFeatureRooms"] = _azmeriRooms;
                }
            }
            catch (NotSupportedException) { }

            _leagueDelegate = i => (_leagues.I32(i, 0x8a), _leagues.Bool(i, 0x8e), _leagues.Bool(i, 0xa0));
            _subAreaDelegate = id => _areaById.TryGetValue(id, out int r) ? Tops(r) : null;
            _subAreaRowDelegate = r => r < _areas.Count ? Tops(r) : null;
            _pluginNameDelegate = _pluginById is null ? null : id => _pluginById.GetValueOrDefault(id);
            _subAreaWorldAreaRowDelegate = id => _areaById.TryGetValue(id, out int r) ? r : -1;
            _azmeriFeatureRoomDelegate = _azmeriRooms is null ? null
                : r => r < _azmeriRooms.Count ? (_azmeriRooms.String(r, 8), _azmeriRooms.String(r, 16)) : null;
        }

        RawDat Dat(Func<string, byte[]?> read, string name) => _tables.GetOrAdd(name, n =>
            new RawDat(read($"Data/{n}.datc64") ?? throw new FileNotFoundException($"Data/{n}.datc64")));

        IReadOnlyList<TopologyInfo> Tops(int row) => _topologiesByArea.GetOrAdd(row, r =>
        {
            int[] refs = _areas.RefList(r, 0x68);
            if (refs.Length == 0) return [];
            var list = new TopologyInfo[refs.Length];
            for (int i = 0; i < refs.Length; i++)
            {
                int t = refs[i];
                list[i] = new TopologyInfo(_topologies.String(t, 8), _topologies.I32List(t, 0x1c), _topologies.I32(t, 0x2c));
            }
            return list;
        });

        Func<int, int>? ChancesAt(Func<string, byte[]?> read, int row, int column)
        {
            int chancesRow = _areas.Ref(row, column);
            if (chancesRow < 0) return null;
            return _chancesByRow.GetOrAdd(chancesRow, cr =>
            {
                var table = Dat(read, "WorldAreaLeagueChances");
                return at => table.I32(cr, at);
            });
        }

        public AreaInfo Load(Func<string, byte[]?> read, string areaId, int level)
        {
            if (!_areaById.TryGetValue(areaId, out int row))
                throw new ArgumentException($"no WorldAreas row {areaId}");
            var tops = Tops(row);
            var chance = ChancesAt(read, row, 0x22a);
            var hardModeChance = ChancesAt(read, row, 0x23e);
            int hideout = _hideoutByArea.GetValueOrDefault(row, -1);
            int claim = hideout < 0 ? -1 : _hideouts.Ref(hideout, 0x2a);
            int plugin = _areas.Ref(row, 0x1fc);
            var plugins = plugin >= 0 ? _plugins : null;
            string tsi = _areas.String(row, 0x192);
            return new AreaInfo(areaId, _areas.Bool(row, 0x14), tops, _areas.Bool(row, 0x14e), _areas.U16(row, 0x2a), _areas.Bool(row, 0xe4),
                _areas.I32(row, 0x1e4), level, chance, hideout < 0 ? null : (_hideouts.Bool(hideout, 0x42), _hideouts.I32(hideout, 0x43)),
                _leagueDelegate, claim < 0 ? null : _areas.String(claim, 0),
                _subAreaDelegate, _areas.Bool(row, 0x171), _areas.Bool(row, 0x1bb),
                tsi.Length > 0 ? tsi : null, _subAreaRowDelegate,
                CoreLeagues: _leagues, Table: name => Dat(read, name))
            {
                TerrainPlugin = plugins is null ? (ushort)0 : (ushort)plugins.I32(plugin, 8),
                TerrainPluginId = plugins?.String(plugin, 0),
                HardModeLeagueChance = hardModeChance,
                PluginName = _pluginNameDelegate,
                SubAreaWorldAreaRow = _subAreaWorldAreaRowDelegate,
                WorldAreaRow = row,
                AzmeriFeatureRoom = _azmeriFeatureRoomDelegate,
            };
        }
    }

    /// <summary>The area's row and the rows it points to, from the game's tables.</summary>
    public static AreaInfo Load(Func<string, byte[]?> read, string areaId, int level)
    {
        if (read.Target is GamePack pack && read.Method.DeclaringType == typeof(GamePack) && read.Method.Name == nameof(GamePack.TryRead))
        {
            if (!PackCatalogs.TryGetValue(pack, out var catalog))
            {
                catalog = new Catalog(read);
                PackCatalogs.AddOrUpdate(pack, catalog);
            }
            return catalog.Load(read, areaId, level);
        }
        if (read.Target is TerrainCache cache && read.Method.DeclaringType == typeof(TerrainCache) && read.Method.Name == nameof(TerrainCache.Raw))
        {
            if (!CacheCatalogs.TryGetValue(cache, out var catalog))
            {
                catalog = new Catalog(read);
                CacheCatalogs.AddOrUpdate(cache, catalog);
            }
            return catalog.Load(read, areaId, level);
        }
        return LoadUncached(read, areaId, level);
    }

    static AreaInfo LoadUncached(Func<string, byte[]?> read, string areaId, int level)
    {
        RawDat Dat(string name) => new(read($"Data/{name}.datc64") ?? throw new FileNotFoundException($"Data/{name}.datc64"));
        var areas = Dat("WorldAreas");
        var topologies = Dat("Topologies");
        int row = areas.Find(r => areas.String(r, 0) == areaId);
        if (row < 0) throw new ArgumentException($"no WorldAreas row {areaId}");
        List<TopologyInfo> Tops(int r) => areas.RefList(r, 0x68)
            .Select(t => new TopologyInfo(topologies.String(t, 8), topologies.I32List(t, 0x1c), topologies.I32(t, 0x2c))).ToList();
        var tops = Tops(row);
        RawDat? chances = null;
        Func<int, int>? ChancesAt(int column)
        {
            int chancesRow = areas.Ref(row, column);
            if (chancesRow < 0) return null;
            var table = chances ??= Dat("WorldAreaLeagueChances");
            return at => table.I32(chancesRow, at);
        }
        var chance = ChancesAt(0x22a);
        var hardModeChance = ChancesAt(0x23e);
        var leagues = Dat("CoreLeagues");
        var hideouts = Dat("Hideouts");
        int hideout = hideouts.Find(h => hideouts.RefList(h, 0x1a).Contains(row));
        int claim = hideout < 0 ? -1 : hideouts.Ref(hideout, 0x2a);
        int plugin = areas.Ref(row, 0x1fc);
        // An older game pack has no TerrainPlugins: the area then counts as having none, which only the plugins whose
        // generation is ported (PortsPlugin) need.
        var allPlugins = read("Data/TerrainPlugins.datc64") is { } pluginData ? new RawDat(pluginData) : null;
        var plugins = plugin >= 0 ? allPlugins : null;
        RawDat? azmeriRooms = null;
        try { if (read("Data/AzmeriFeatureRooms.datc64") is { } azmeriData) azmeriRooms = new RawDat(azmeriData); }
        catch (NotSupportedException) { }
        return new AreaInfo(areaId, areas.Bool(row, 0x14), tops, areas.Bool(row, 0x14e), areas.U16(row, 0x2a), areas.Bool(row, 0xe4),
            areas.I32(row, 0x1e4), level, chance, hideout < 0 ? null : (hideouts.Bool(hideout, 0x42), hideouts.I32(hideout, 0x43)),
            i => (leagues.I32(i, 0x8a), leagues.Bool(i, 0x8e), leagues.Bool(i, 0xa0)),
            claim < 0 ? null : areas.String(claim, 0),
            id => areas.Find(r => areas.String(r, 0) == id) is var r and >= 0 ? Tops(r) : null, areas.Bool(row, 0x171), areas.Bool(row, 0x1bb),
            areas.String(row, 0x192) is { Length: > 0 } tsi ? tsi : null, r => r < areas.Count ? Tops(r) : null,
            CoreLeagues: leagues, Table: Dat)
        {
            TerrainPlugin = plugins is null ? (ushort)0 : (ushort)plugins.I32(plugin, 8),
            TerrainPluginId = plugins?.String(plugin, 0),
            HardModeLeagueChance = hardModeChance,
            PluginName = allPlugins is null ? null
                : id => allPlugins.Find(r => (ushort)allPlugins.I32(r, 8) == id) is var found and >= 0 ? allPlugins.String(found, 0) : null,
            SubAreaWorldAreaRow = id => areas.Find(r => areas.String(r, 0) == id),
            WorldAreaRow = row,
            AzmeriFeatureRoom = azmeriRooms is null ? null
                : r => r < azmeriRooms.Count ? (azmeriRooms.String(r, 8), azmeriRooms.String(r, 16)) : null,
        };
    }
}

/// <summary>The generated tile grid and the subgraph records (rectangle, master, placed rooms) the doodad stage
/// (<see cref="DoodadStage"/>) runs over.</summary>
public sealed record GenerationResult(TileGrid Grid, LevelRandom Random, TopologyInfo Topology, IReadOnlyList<string> Notes,
    IReadOnlyList<DoodadRecord> Records)
{
    /// <summary>The room a terrain plugin marks as the level's start (DeepwaterPlugin: cell 0's); null where no plugin
    /// marks one (every other area).</summary>
    public PlacedRoom? Start { get; init; }
}

/// <summary>The server's port of the client's level generator (<c>0x142054070</c>, Agents/docs/re/011-level-generation.md).
/// Ported so far: .dgr layouts (one node: towns; several: dungeons, Agents/docs/re/011-level-generation.md §3c2) and
/// .tgr tile graphs, up to the doodads. Every step names the client function it follows.</summary>
public static class LevelGenerator
{
    /// <summary>Diagnostics: called with the tile grid and the view (x, y, width, height) as a tile graph's fill starts
    /// (the trace's <c>fillVertices</c>).</summary>
    public static Action<TileGrid, int, int, int, int>? FillStarting;

    /// <summary>Diagnostics: called with the tile grid and the view (x, y, width, height) as the level painting
    /// (<c>0x142117660</c>) starts (compared with the trace's <c>paint.after</c>).</summary>
    public static Action<TileGrid, int, int, int, int>? PaintStarting;

    /// <summary>Diagnostics: called with a dungeon layout stage's name (as the trace's: "fill&lt;", "fill&gt;",
    /// "connect&lt;", …), the draws so far and its room-unit cells (0 free, 1 reserved, k ≥ 2 room k − 2; compared with the trace's
    /// <c>dungeon.stages</c>).</summary>
    public static Action<string, int, int[]>? DungeonStage;

    /// <summary>Diagnostics: called with the dungeon layout's rooms once each has its room (compared with the trace's
    /// <c>dungeon.rooms</c>).</summary>
    public static Action<List<string>>? DungeonRooms;

    /// <summary>Diagnostics: called with a stage name (as the trace's <c>heights</c>: "outer&lt;", "outer&gt;") and the
    /// tile grid.</summary>
    public static Action<string, TileGrid>? HeightStage;

    /// <summary>The terrain plugins (TerrainPlugins Id) whose generation is ported, so a state for them can be sent.</summary>
    public static bool PortsPlugin(string? pluginId) => PortsPlugin(pluginId, default, checkState: false);

    static bool PortsPlugin(string? pluginId, ReadOnlySpan<byte> state, bool checkState) => pluginId switch
    {
        SafehouseGeneration.PluginId => !checkState || SafehouseGeneration.Valid(state),
        DeepwaterGeneration.PluginId => true,
        IncursionTempleGeneration.PluginId => !checkState || IncursionTempleGeneration.Valid(state),
        "SanctumPlugin" => true,
        _ => false,
    };

    /// <summary>
    /// The <c>ExtraTerrainFeatures</c> row a listed terrain plugin that is not the area's own pushes for its state, or
    /// null when that plugin's or that state's generation is not ported. The client creates every plugin 0x1d's extra
    /// data lists with its state (<c>0x141eca930</c>), and the extra terrain feature pass asks each one for its rows
    /// before it rolls anything, with no draw (<see cref="ExtraTerrainFeatures.Roll"/>).
    /// <para>
    /// Ported: ExpeditionPlugin (<c>0x141f36940</c>), whose two-byte state carries the ExpeditionFactions row in byte 0
    /// above bit 1; with bit 0 clear and bit 1 clear it pushes <c>ExpeditionEncounter</c>, the encounter room
    /// (<c>Metadata/Terrain/Leagues/Expedition/encounter.arm</c>); with bit 0 clear and bit 1 set (Logbook mode) it
    /// rolls boss and subterranean features dynamically during <see cref="ExtraTerrainFeatures.Roll"/> (<c>0x141f3cbb0</c>)
    /// and returns null here. The official 0x1d of an Expedition map sends <c>04 00</c> (Faction2, the encounter row).
    /// </para>
    /// <para>
    /// Ported: MercenaryPlugin (3.29.3d factory <c>0x141d93140</c> → <c>0x141f51610</c>), whose state is exactly one byte,
    /// a MercenaryClasses row (a row past the table gives none); its push (<c>0x141f517b0</c>) adds that row's
    /// TerrainFeature (<c>+0x1c</c>), the class's camp room (<c>MercenaryEncounterWitch1</c> … <c>Duelist2</c>), once.
    /// Without <paramref name="table"/> the row is unknown.
    /// </para>
    /// </summary>
    public static string? LeaguePluginFeature(string? pluginId, ReadOnlySpan<byte> state, Func<string, RawDat>? table = null)
    {
        if (!PortsLeaguePlugin(pluginId, state)) return null;
        if (pluginId == "ExpeditionPlugin") return (state[0] & 0x02) == 0 ? "ExpeditionEncounter" : null;
        if (pluginId is IncursionPastGeneration.PluginId or HeistGeneration.PluginId or AzmeriGeneration.PluginId) return null;
        if (table is null) return null;
        var classes = table("MercenaryClasses");
        if (state[0] >= classes.Count || classes.Ref(state[0], 0x1c) is not (var feature and >= 0)) return null;
        var features = table("ExtraTerrainFeatures");
        return feature < features.Count ? features.String(feature, 0) : null;
    }

    /// <summary>Whether a listed terrain plugin's state is one whose extra terrain feature or sub-area generation is ported
    /// (<see cref="LeaguePluginFeature"/>, <see cref="IncursionPastGeneration"/>): the client and the server then build the same level from it.</summary>
    public static bool PortsLeaguePlugin(string? pluginId, ReadOnlySpan<byte> state) => pluginId switch
    {
        "ExpeditionPlugin" => state.Length >= 2 && (state[0] & 0x01) == 0 && state[0] >> 2 < 4,
        "MercenaryPlugin" => state.Length == 1,
        IncursionPastGeneration.PluginId => IncursionPastGeneration.IsSupportedState(state),
        HeistGeneration.PluginId => HeistGeneration.Supports(state),
        AzmeriGeneration.PluginId => AzmeriGeneration.IsSupportedState(state),
        _ => false,
    };

    /// <summary>Some areas have no standalone layout. Only a validated plugin state supplies their graphs.</summary>
    public static bool ProvidesLayout(string? name, ReadOnlySpan<byte> state) =>
        name == HeistGeneration.PluginId && HeistGeneration.Supports(state);

    // The ordinary Mirror uses the default Affliction terrain variant and leaves the underlying tiles unchanged.
    public static bool SupportsPluginState(ushort id, ReadOnlySpan<byte> state, ushort? areaPlugin, string? areaPluginName) =>
        id == 0x0871 ? state is [0] : id == areaPlugin && PortsPlugin(areaPluginName, state, checkState: true);

    /// <summary>Generates the area. Pass <paramref name="rng"/> (seeded, with the area's randomness flag) to keep its draw
    /// log when generation stops at a part that is not ported, <paramref name="notes"/> to keep its notes and
    /// <paramref name="onStage"/> to see a tile graph at the stage boundaries the client trace records.
    /// <paramref name="pluginStates"/>: the terrain plugin states 0x1d's extra data sends (TerrainPlugins <c>__col1</c> →
    /// bytes). The client creates a plugin per state, then the area's own with an empty state (<c>0x141eca930</c>): the
    /// area's own plugin, when ported, builds its part from its state, and the ordinary Mirror's default state is kept
    /// (<see cref="SupportsPluginState"/>); another listed plugin adds its extra terrain feature row
    /// (<see cref="LeaguePluginFeature"/>).</summary>
    public static GenerationResult Generate(TerrainCache files, AreaInfo area, uint seed, int topologyVariant = 60, LevelRandom? rng = null,
        List<string>? notes = null, Action<string, TileGraph>? onStage = null, LabyrinthNodeKey? labyrinthNode = null,
        byte[]? delveTerrain = null, IReadOnlyDictionary<ushort, byte[]>? pluginStates = null,
        IReadOnlyList<(ushort Plugin, byte[] State)>? pluginStateList = null)
    {
        HeistGeneration? heist = null;
        byte[]? azmeriState = null;
        var pluginRolls = new List<ExtraTerrainFeatures.PluginRoll>();
        var incursionEntries = new List<IncursionPastGeneration.Entry>();
        IReadOnlyList<(ushort Plugin, byte[] State)> listedPlugins = pluginStateList
            ?? (pluginStates is { Count: > 0 } ? [.. pluginStates.Select(p => (p.Key, p.Value))] : []);
        foreach (var (id, state) in listedPlugins)
        {
            if (SupportsPluginState(id, state, area.TerrainPlugin, area.TerrainPluginId)) continue;
            if (id != area.TerrainPlugin && area.PluginName?.Invoke(id) is var name && PortsLeaguePlugin(name, state))
            {
                if (name == HeistGeneration.PluginId)
                {
                    heist = new HeistGeneration(area, state);
                    continue;
                }
                if (name == AzmeriGeneration.PluginId)
                {
                    azmeriState = state;
                    continue;
                }
                if (name == IncursionPastGeneration.PluginId)
                {
                    var (roomHash, slot) = IncursionPastGeneration.DecodeState(state);
                    incursionEntries.Add(new(roomHash, slot));
                    continue;
                }
                if (name == "ExpeditionPlugin" && (state[0] & 0x02) != 0)
                    pluginRolls.Add(new(null, state[0] >> 2));
                else if (LeaguePluginFeature(name, state, area.Table) is { } row)
                    pluginRolls.Add(new(row));
                continue;
            }
            throw new NotSupportedException($"{area.Id}: terrain plugin {id}'s state is not ported (the area's plugin is {area.TerrainPluginId ?? "none"})");
        }
        rng ??= new LevelRandom(seed, area.RandomnessDisabled) { Log = [] };
        notes ??= [];
        var pluginSubAreas = new List<ExtraTerrainFeatures.PluginSubArea>();
        var features = ExtraTerrainFeatures.Roll(area, rng, pluginRolls, pluginSubAreas);
        if (features.Count > 0) notes.Add("extra terrain features: " + string.Join(", ", features.Select(f => $"{f.Name} x{f.Count}")));

        // 0x14204d4b0 → 0x14202e270: the area's topologies of this variant, else those of 60, else of 1.
        var choices = Choices(area.Topologies, topologyVariant, area.Id);
        // 0x14204d2c0: the index, then the orientation from the picked topology's list (same LCG seed).
        var (index, orientation) = rng.PickIndexAndOrientation(choices.Count, i => LevelRandom.OrientationMask(choices[i].Orientations));
        var topology = choices[index];
        notes.Add($"topology {topology.Graph} (#{index} of {choices.Count}), orientation {orientation}");

        // 0x142050dc0's adds: the rolled features' rows wait in the extra room pool (generator +0x40).
        var pool = ExtraRoomPool.Create(files, features);
        bool hideout = features.Any(f => f.Name == ExtraTerrainFeatures.DiscoverableHideout);
        // 0x141eca930 → 0x141ecb130: the area's own plugin, with the sent state or none; +0x20 adds its sub-area.
        byte[]? ownState = null;
        for (int k = listedPlugins.Count - 1; k >= 0; k--)
            if (listedPlugins[k].Plugin == area.TerrainPlugin)
            {
                ownState = listedPlugins[k].State;
                break;
            }
        var deepwater = area.TerrainPluginId == DeepwaterGeneration.PluginId
            ? new DeepwaterGeneration(files, topology.Graph, ownState, r => area.SubAreaRow?.Invoke(r)) : null;
        if (deepwater is not null) notes.Add($"Deepwater grid {deepwater.Size}x{deepwater.Size}: " + string.Join(", ", deepwater.Cells.Select(c => $"{c.Room}/{c.Orientation}")));
        var incursionPast = incursionEntries.Count > 0
            ? new IncursionPastGeneration(files, incursionEntries, hash => area.IncursionPastArm?.Invoke(hash)) : null;
        var azmeri = azmeriState is not null
            ? new AzmeriGeneration(files, azmeriState, row => area.AzmeriFeatureRoom?.Invoke(row)) : null;
        var delve = delveTerrain is null ? null : new DelveGeneration(files, delveTerrain);
        var secondaries = SubAreas(files, area, topology.Graph, hideout, topologyVariant, pool, rng, notes, delve, deepwater is not null, pluginSubAreas, incursionPast, heist?.BossArea, azmeri);
        if (delve is not null) delve.FirstCellRecord = 1 + secondaries.Count;
        var labyrinth = area.IsLabyrinth ? new LabyrinthPass(files.Raw, area.Id, area.IsLabyrinthBoss, labyrinthNode) : null;
        // A tile graph with sub-areas goes through the subgraph records too (0x142050560), as their primary.
        bool dgr = topology.Graph.EndsWith(".dgr", StringComparison.OrdinalIgnoreCase) || secondaries.Count != 0;
        TileGrid grid;
        IReadOnlyList<DoodadRecord> records;
        var sanctumState = area.TerrainPluginId == "SanctumPlugin" ? ownState : null;
        if (dgr)
        {
            var tiler = new DungeonTiler(files, rng, notes, pool)
            {
                Hideout = hideout, Labyrinth = labyrinth, Delve = delve, Deepwater = deepwater, SanctumState = sanctumState,
                Temple = area.TerrainPluginId == IncursionTempleGeneration.PluginId ? new IncursionTempleGeneration(area, ownState) : null,
                IncursionPast = incursionPast, Azmeri = azmeri, Secondaries = secondaries, Master = area.Master, Town = area.IsTown,
                Safehouse = area.TerrainPluginId == SafehouseGeneration.PluginId && ownState != null
                    ? new SafehouseGeneration(files, ownState) : null,
                VaalSideArea = features.Any(f => f.Name == ExtraTerrainFeatures.VaalSideArea),
            };
            tiler.Heist = heist;
            grid = tiler.Generate(topology.Graph, orientation);
            records = tiler.Records;
        }
        else
        {
            var gen = new TileGraphGenerator(files, rng, notes, features.Any(f => f.Name == ExtraTerrainFeatures.VaalSideArea), onStage)
                { Hideout = hideout, Labyrinth = labyrinth, Master = area.Master, Pool = pool, Town = area.IsTown };
            grid = gen.Generate(topology.Graph, orientation);
            records = gen.Records;
        }
        return new GenerationResult(grid, rng, topology, notes, records)
        {
            Start = heist is not null ? records[heist.IntroRecord].Rooms.FirstOrDefault(r => r.Room.Points.Any(p => p.Name == "default"))
                : deepwater is null ? null
                : records.ElementAtOrDefault(DeepwaterGeneration.StartRecord)?.Rooms.FirstOrDefault(r => r.Descriptions.Contains("default")),
        };
    }

    static List<TopologyInfo> Choices(IReadOnlyList<TopologyInfo> topologies, int variant, string areaId)
    {
        var choices = topologies.Where(t => t.Variant == variant).ToList();
        if (choices.Count == 0) choices = topologies.Where(t => t.Variant == 60).ToList();
        if (choices.Count == 0) choices = topologies.Where(t => t.Variant == 1).ToList();
        if (choices.Count == 0) throw new InvalidOperationException($"no topologies for {areaId}");
        return choices;
    }

    /// <summary>The sub-areas' subgraphs (graph, orientation). <c>0x14204c040</c> → <c>0x142055de0</c> on the primary
    /// graph, before the records are counted: a node description "subarea=X" (case-insensitive prefix) queues the world
    /// area X (generator +0x1f0; "Unknown sub world area"); "subarea=hideout" queues the hideout's claim subarea
    /// (Hideouts +0x2a) when the discoverable hideout rolled, else skips the node's remaining descriptions. Then
    /// <c>0x14204dd90</c> → <c>0x14204d8e0</c> → <c>0x14204cb90</c> for each in order: its topologies (chosen as the
    /// area's), <c>Next(count)</c>, then <c>Next(840)</c> → <c>0x1429a6db0</c> with the picked topology's orientation
    /// mask. The node filter <c>0x14203cce0</c> (league= nodes) is left to <see cref="TileGraphGenerator.Prepare"/>,
    /// which stops on them.</summary>
    static List<SubArea> SubAreas(TerrainCache files, AreaInfo area, string graphPath, bool hideout, int variant,
        ExtraRoomPool pool, LevelRandom rng, List<string> notes, DelveGeneration? delve = null, bool deepwater = false,
        IReadOnlyList<ExtraTerrainFeatures.PluginSubArea>? pluginSubAreas = null,
        IncursionPastGeneration? incursionPast = null, string? heistBoss = null, AzmeriGeneration? azmeri = null)
    {
        var graph = TileGraph.Parse(files.Text(graphPath) ?? throw new FileNotFoundException(graphPath));
        var ids = new List<(string Id, string? Tag)>();
        var delveSubs = delve is not null && area.Id == "Delve_Main" ? delve.SubAreas() : null;
        // DeepwaterPlugin's +0x20 (0x141f32870 → 0x14204d8e0): the boat, before the graph's own sub-areas.
        if (deepwater) ids.Add((DeepwaterGeneration.Hub, null));
        // 0x141f47470: a boss contract links its vault to the arena on the first secondary record.
        if (heistBoss != null) ids.Add((heistBoss, heistBoss));
        foreach (var n in graph.Nodes)
            foreach (var d in n.Descriptions)
            {
                if (d.Length < 8 || !d.StartsWith("subarea=", StringComparison.OrdinalIgnoreCase)) continue;
                string id = d[8..];
                if (id.Equals("hideout", StringComparison.OrdinalIgnoreCase))
                {
                    if (!hideout) break;
                    ids.Add((area.HideoutClaim ?? throw new InvalidOperationException("Cannot find Hideout claim subarea"), "hideout"));
                }
                else ids.Add((id, id));
            }
        var result = new List<SubArea>();
        void Add(string id, IReadOnlyList<TopologyInfo>? topologies, string? feature = null, int featureWorldArea = -1,
            string? subAreaTag = null, int subAreaWorldArea = -1)
        {
            var choices = Choices(topologies ?? throw new InvalidOperationException($"Unknown sub world area: {id}"), variant, id);
            var topology = choices[(int)rng.Next((uint)choices.Count)];
            int orientation = LevelRandom.OrientationFromMask(LevelRandom.OrientationMask(topology.Orientations), rng.Next(840u));
            notes.Add($"sub-area {id}: {topology.Graph}, orientation {orientation}");
            result.Add(new SubArea(topology.Graph, orientation, feature, featureWorldArea, subAreaTag, subAreaWorldArea));
        }
        // IncursionPastPlugin's +0x20 (0x141f4c3b0 → 0x14204da40): runs in 0x14204dde0 before the graph's own sub-areas.
        if (incursionPast is not null)
        {
            int wa = area.IncursionRoomWorldArea?.Invoke(area.Level) ?? -1;
            if (wa < 0) throw new InvalidOperationException($"Invalid Incursion past area or level ({area.Level})");
            for (int k = 0; k < incursionPast.Entries.Count; k++)
            {
                incursionPast.Entries[k].Record = 1 + result.Count;
                Add($"IncursionPast#{k} (world area #{wa})", area.SubAreaRow?.Invoke(wa),
                    feature: IncursionPastGeneration.FeatureRow, featureWorldArea: wa);
            }
        }
        // AzmeriPlugin's +0x20 (0x141f28c40 → 0x142047090): queues AzmeriLeagueArea (unless primary is 0x2f) and optionally AzmeriLeagueIntroTunnel.
        if (azmeri is not null)
        {
            if (area.AreaType != AzmeriGeneration.AreaType)
            {
                azmeri.WildwoodRecord = 1 + result.Count;
                int wa = area.SubAreaWorldAreaRow?.Invoke(AzmeriGeneration.AreaId) ?? -1;
                Add(AzmeriGeneration.AreaId, area.SubArea?.Invoke(AzmeriGeneration.AreaId),
                    feature: AzmeriGeneration.FeatureRow, featureWorldArea: wa, subAreaTag: AzmeriGeneration.AreaId, subAreaWorldArea: wa);
            }
            if (azmeri.HasIntroTunnel)
            {
                azmeri.IntroTunnelRecord = 1 + result.Count;
                int twa = area.SubAreaWorldAreaRow?.Invoke(AzmeriGeneration.IntroTunnelAreaId) ?? -1;
                Add(AzmeriGeneration.IntroTunnelAreaId, area.SubArea?.Invoke(AzmeriGeneration.IntroTunnelAreaId),
                    feature: AzmeriGeneration.FeatureRow, featureWorldArea: twa, subAreaTag: AzmeriGeneration.IntroTunnelAreaId, subAreaWorldArea: twa);
            }
        }
        // 0x14204dd90 → world +0xe0 plugins' slot[4] (ExpeditionPlugin 0x141f3d4d0): queued before graph "subarea=" and pool rows.
        foreach (var sub in pluginSubAreas ?? [])
            Add($"{sub.FeatureName}'s world area #{sub.WorldArea}", area.SubAreaRow?.Invoke(sub.WorldArea),
                feature: sub.FeatureName, featureWorldArea: sub.WorldArea);
        if (delveSubs is not null)
            foreach (var sub in delveSubs)
                if (sub.AreaId is { } areaId) Add(areaId, area.SubArea?.Invoke(areaId));
                else Add($"Delve sub-area #{sub.WorldAreaRow}", area.SubAreaRow?.Invoke(sub.WorldAreaRow), subAreaWorldArea: sub.WorldAreaRow);
        foreach (var (id, tag) in ids)
            Add(id, area.SubArea?.Invoke(id), subAreaTag: tag, subAreaWorldArea: tag is null ? -1 : area.SubAreaWorldAreaRow?.Invoke(id) ?? -1);
        // 0x14204dd90, then: each row in the extra room pool that names a world area (+0x51) adds it the same way
        // (0x14204da40; a row with rooms passes its first room as the topology, which names no Topologies row, so the
        // world area's topologies are drawn from: HarvestEncounter's HarvestLeague, MapWorldsGorge 758818886). Rows
        // after a row's first room add records of their own (not ported), as does stat 0x13ae's sub-area (not ported).
        foreach (var row in pool.Rows)
        {
            if (row.WorldArea < 0)
            {
                if (row.Oversize && graphPath.EndsWith(".dgr", StringComparison.OrdinalIgnoreCase) &&
                    TelepadInjector(files, area.Master ?? TerrainText.Resolve(graphPath, graph.MasterFile), row) is { } pad)
                    result.Add(pad);
                continue;
            }
            if (row.Rooms.Count > 1) throw new NotSupportedException($"{row.Name}: a sub-area feature row with several rooms (0x14204da40) is not ported");
            Add($"{row.Name}'s world area #{row.WorldArea}", area.SubAreaRow?.Invoke(row.WorldArea),
                feature: row.Name, featureWorldArea: row.WorldArea);
        }
        // Both arenas below are their own world area inside the map (like a feature's sub-area): FeatureWorldArea keeps the
        // map's monsters, room points and transitions out of them (ServerLevels.FeatureAreas).
        // 0x14204e21e (after stat 0x13ae's sub-area): map_elder_boss_variation (stat 0x1a13, an Elder Guardian map)
        // adds one of the guardian's arenas: the ElderBossArenas rows whose +0x10 is the variation, in row order
        // (0x14205b740 sorts by row), Next(count) picks one, then 0x14204d8e0 with the row's WorldAreas key.
        // The arena tables are read when present so an older game pack (before game-pack 11) still generates the map.
        if (area.Stat(0x1a13) is var elder and not 0 && files.Table("Data/ElderBossArenas.datc64") is { } arenas)
        {
            var rows = Enumerable.Range(0, arenas.Count).Where(r => arenas.I32(r, 0x10) == elder).ToList();
            if (rows.Count > 0)
            {
                int wa = arenas.Ref(rows[(int)rng.Next((uint)rows.Count)], 0);
                if (wa >= 0)
                    Add($"Elder Guardian arena (world area #{wa})", area.SubAreaRow?.Invoke(wa), featureWorldArea: wa);
            }
        }
        // 0x14204e41b: map_contains_citadel (stat 0x36eb, a Conqueror map) is an AtlasExiles row + 1; the
        // AtlasExileBossArenas row of that Conqueror (0x140833450) adds its WorldArea (+0x10) through 0x14204d8e0.
        if (area.Stat(0x36eb) is var conqueror and not 0 && files.Table("Data/AtlasExileBossArenas.datc64") is { } citadels)
        {
            int row = citadels.Find(r => citadels.Ref(r, 0) == conqueror - 1);
            if (row >= 0 && citadels.Ref(row, 0x10) is var wa and >= 0)
                Add($"Conqueror arena (world area #{wa})", area.SubAreaRow?.Invoke(wa), featureWorldArea: wa);
        }
        return result;
    }

    // 0x14204dd90 → 0x14204ced0: a master with telepad injector rooms queues a
    // secondary graph using that same master and no topology or orientation draw.
    // 0x142042260: first injector large enough for the feature's first arm.
    static SubArea? TelepadInjector(TerrainCache files, string masterPath, ExtraFeatureRow row)
    {
        const string prefix = "telepad_injector";
        var master = files.Master(masterPath);
        if (!master.TryGetValue("RoomSet", out var rs)) return null;
        var injectors = new List<(int Size, string Path, int Weight, int Mask)>();
        foreach (var (weight, path, mask) in files.TileListCached(TerrainText.Resolve(masterPath, rs)))
            if (files.Room(path)?.Tag is { } tag && tag.StartsWith(prefix, StringComparison.Ordinal))
                injectors.Add((int.Parse(tag.AsSpan(prefix.Length)), path, weight, mask));
        if (injectors.Count == 0) return null;
        if (row.Rooms.Count == 0) throw new InvalidDataException($"{row.Name} has no extra room");
        var room = files.Room(row.Rooms[0]) ?? throw new FileNotFoundException(row.Rooms[0]);
        var pick = injectors.OrderBy(r => r.Size).FirstOrDefault(r => r.Size >= Math.Max(room.Width, room.Height));
        if (pick.Path is null) throw new InvalidOperationException($"No matching telepad injector for {row.Name}");
        var injector = DungeonRoomSet.Parse(files, pick.Path, pick.Weight, pick.Mask) ?? throw new InvalidDataException(pick.Path);
        var topologies = files.Table("Data/Topologies.datc64") ?? throw new FileNotFoundException("Data/Topologies.datc64");
        int topology = topologies.Find(r => topologies.String(r, 0) == "TelepadInjector");
        if (topology < 0) throw new InvalidDataException("Missing TelepadInjector topology");
        return new SubArea(topologies.String(topology, 8), 0, Telepad: new TelepadRoom(masterPath, injector));
    }
}

sealed record TelepadRoom(string Master, DungeonRoom Room)
{
    // The inserted graph and the main graph both use gate/pad pairs 1 and 2.
    // Give the return trip its own numbers so AreaExits pairs each end with
    // a different side of the inserted room. The arena pair keeps 3 and 4.
    // This pairing is inferred from the door slots on all four Racecourse graphs.
    internal static void Link(TileGraph graph, bool inserted)
    {
        foreach (var n in graph.Nodes)
            for (int i = 0; i < n.Descriptions.Count; i++)
                n.Descriptions[i] = n.Descriptions[i] switch
                {
                    "teleport1" when inserted => "teleport5",
                    "teleport2" when inserted => "teleport6",
                    "telepad1" when !inserted => "telepad5",
                    "telepad2" when !inserted => "telepad6",
                    var d => d,
                };
    }
}

/// <summary>A dungeon graph (.dgr) subgraph: <c>0x142043150</c> → rooms placed (<c>0x14210a1d0</c>, one node here,
/// several in <see cref="DungeonLayout"/>), tilised (<c>0x1420f9d80</c>: <c>0x1420f5c10</c> per room, the shared
/// border slots, the fill, <c>0x14202bc90</c> seams), then the outer ground (<c>0x1420243d0</c>).</summary>
/// <summary>A sub-area's subgraph (graph, orientation); <paramref name="Feature"/> and <paramref name="WorldArea"/> name
/// the ExtraTerrainFeatures row and WorldAreas row that added it (null, -1 for a "subarea=" node's).</summary>
sealed record SubArea(string Graph, int Orientation, string? Feature = null, int WorldArea = -1,
    string? SubAreaTag = null, int SubAreaWorldArea = -1, TelepadRoom? Telepad = null);

sealed class DungeonTiler(TerrainCache files, LevelRandom rng, List<string> notes, ExtraRoomPool pool)
{
    public DelveGeneration? Delve { get; init; }
    public DeepwaterGeneration? Deepwater { get; init; }
    public HeistGeneration? Heist { get; set; }
    /// <summary>SanctumPlugin state bytes (first room row, second/reward room row in Data/SanctumRooms), when sent by the server.</summary>
    public byte[]? SanctumState { get; init; }
    public IncursionTempleGeneration? Temple { get; init; }
    public IncursionPastGeneration? IncursionPast { get; init; }
    public AzmeriGeneration? Azmeri { get; init; }
    public SafehouseGeneration? Safehouse { get; init; }
    /// <summary>The discoverable hideout rolled (generator +0xb).</summary>
    public bool Hideout { get; init; }

    /// <summary>The area is a town (WorldAreas IsTown): the walkability pass lets an area transition tile be enclosed.</summary>
    public bool Town { get; init; }

    /// <summary>The Labyrinth's graph pass, for a Labyrinth area.</summary>
    public LabyrinthPass? Labyrinth { get; init; }

    /// <summary>A Vaal side area rolled and no graph has kept its entrance yet (generator +0xa).</summary>
    public bool VaalSideArea { get; set; }

    /// <summary>The area's TSI override (WorldAreas +0x192), the primary record's master in place of its graph's.</summary>
    public string? Master { get; init; }

    /// <summary>The sub-areas' subgraphs, placed beside the primary (<c>0x14204e6a0</c>).</summary>
    public List<SubArea> Secondaries { get; init; } = [];

    TileGrid _grid = null!;
    TileStore _store = null!;
    Dictionary<string, List<(int Weight, string Path, int Orientation)>> _fills = null!;
    readonly List<(int X, int Y, string? Ground, short Height)> _pendingFills = [];
    int _overlap;
    bool _multi;

    /// <summary>A slot on a room's shared border (RoomOverlap, <c>0x1420f57c0</c>'s 0x80-byte entries at +0x90, by
    /// position): the key (merged when a second room reaches it), height (+0x58), the sides the rooms cover and the
    /// accessible bit (+0x5c), the side flags (+0x5d), the slot tags (+0x60) and descriptions (+0x78).</summary>
    sealed class BorderSlot
    {
        public TileKey Key = null!;
        public int Height;
        public byte Flags, Sides;
        public List<string> Tags = [];
        public List<string>? Descriptions;
    }

    readonly Dictionary<(int X, int Y), BorderSlot> _borders = [];
    EdgeCombiner? _combiner;

    /// <summary>The TileSet has "door" tiles (tiler context +0x38, <c>0x1420f7460</c>) and the master no DisableDoors
    /// (master +0x13f; its reader was not found, the trace of 2_8_2_2 698178759 shows no door pass): rooms mark their
    /// doorways and the shared doorways get door tiles (<c>0x1420fa910</c>, <c>0x1420fb3e0</c>).</summary>
    bool _doorTiles;
    int _unit, _ox, _oy;
    (int X0, int Y0, int X1, int Y1) _view;
    /// <summary><c>0x1420f42f0</c>'s marks (tiler +8, by position, byte +0x18): the side of its room a doorway lies on
    /// (4 top, 0x10 right, 2 bottom, 8 left).</summary>
    readonly Dictionary<(int X, int Y), byte> _doorMarks = [];
    /// <summary><c>0x1420f4880</c>: doorway positions joined into doorways (+0x48) through their doorway number per
    /// entry (+0xa8); larger door slots at +0x60.</summary>
    readonly List<List<(int X, int Y)>> _doorways = [];
    readonly List<(int X, int Y)> _bigDoors = [];
    int[] _doorwayOf = [];

    /// <summary>A subgraph (<c>0x14204c040</c>'s 0x98-byte records, generator +0x30 → +0x10): graph (+0x20), rectangle
    /// (+0x40 x, +0x44 y, +0x48 w, +0x4c h: (unit − overlap) × the graph's size + overlap, turned with the orientation,
    /// plus the margins), master (+0x50), parent (+0x92), orientation (+0x97).</summary>
    sealed record Subgraph(string Path, int X, int Y, int W, int H, string MasterPath, Dictionary<string, string> Master,
        (int Top, int Right, int Bottom, int Left) Margins, int Orientation, int Parent, HeistGeneration? Heist, DungeonRoom? Telepad);

    /// <summary>The master's OuterBufferSize (<c>0x142a0f6f0</c>): up to four numbers, top (+0x170), right (+0x171, else
    /// top), bottom (+0x172, else top), left (+0x173, else right): the subgraph's margins.</summary>
    static (int Top, int Right, int Bottom, int Left) Margins(Dictionary<string, string> master)
    {
        var n = master.GetValueOrDefault("OuterBufferSize", "0").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToList();
        int top = n.Count > 0 ? n[0] : 0, right = n.Count > 1 ? n[1] : top, bottom = n.Count > 2 ? n[2] : top, left = n.Count > 3 ? n[3] : right;
        return (top, right, bottom, left);
    }

    /// <summary><c>0x14204c040</c>: the record of the graph at (x, y): a .tgr's size is its graph's (+0x40 / +0x48), a
    /// .dgr's its graph's in room units. Anchoring by the orientation's corner is ported for orientation 0 only (no
    /// offset).</summary>
    Subgraph Record(string graphPath, int x, int y, int orientation, int parent, List<Subgraph>? records = null, TelepadRoom? telepad = null)
    {
        // The game's file lookup takes backslashes too (the Escher hideout's graph nodes name "Metadata\Terrain\...").
        graphPath = graphPath.Replace('\\', '/');
        var graph = GraphFile.Parse(files.Text(graphPath) ?? throw new FileNotFoundException(graphPath));
        // 0x1420429e0: the area's TSI override, else the graph's master. A MasterFile that is no .tsi / .tgr / .dgr names
        // a group of the first record's FileGroups (master +0x268): its masters that no record uses yet (0x1420572d0),
        // Next(count) picks one (MapWorldsShapersRealm's "BossArenas" and "Gauntlets", 2026-10-27).
        string masterPath = telepad?.Master ?? (parent < 0 && Master is not null ? Master : TerrainText.Resolve(graphPath, graph.MasterFile));
        masterPath = Delve?.Master(graphPath, records?.Count ?? 0, masterPath) ?? masterPath;
        if (parent >= 0 && records is { Count: > 0 } && !graph.MasterFile.EndsWith(".tsi", StringComparison.OrdinalIgnoreCase)
            && records[0].Master.TryGetValue("FileGroups", out var fgp)
            && files.FileGroups(TerrainText.Resolve(records[0].MasterPath, fgp)).GetValueOrDefault(graph.MasterFile) is { } group)
        {
            var left = group.Where(m => !records.Any(r => r.MasterPath == m)).ToList();
            if (left.Count == 0) throw new InvalidOperationException("No valid master files available");
            masterPath = left[(int)rng.Next((uint)left.Count)];
        }
        var master = files.Master(masterPath);
        int unit = int.Parse(master.GetValueOrDefault("RoomUnitSize", "1")), overlap = int.Parse(master.GetValueOrDefault("RoomOverlap", "1"));
        int w = (unit - overlap) * graph.Width + overlap, h = (unit - overlap) * graph.Height + overlap;
        if (Delve is not null)
        {
            var size = Delve.Size(graphPath, graph.Width, graph.Height);
            w = (unit - overlap) * size.W + overlap; h = (unit - overlap) * size.H + overlap;
        }
        if (Heist?.SizeOf(records?.Count ?? Math.Max(0, parent)) is { } heist)
        {
            w = (unit - overlap) * heist.W + overlap;
            h = (unit - overlap) * heist.H + overlap;
        }
        if (Deepwater is not null && parent < 0)
        {
            var size = Deepwater.SizeOf(graphPath, graph.Width, graph.Height);
            w = (unit - overlap) * size.W + overlap; h = (unit - overlap) * size.H + overlap;
        }
        if (telepad?.Room.Def is { } arm) (w, h) = (arm.Width, arm.Height);
        if (graphPath.EndsWith(".tgr", StringComparison.OrdinalIgnoreCase)) (w, h) = (graph.Width, graph.Height);
        if ((orientation & 1) != 0 && orientation < 8) (w, h) = (h, w);
        var m = Margins(master);
        if (parent >= 0 && orientation != 0) throw new NotSupportedException($"{graphPath}: subgraphs turned by orientation {orientation} (0x14204c040's anchor) are not ported");
        return new Subgraph(graphPath, x, y, w + m.Left + m.Right, h + m.Top + m.Bottom, masterPath, master, m, orientation, parent, Heist, telepad?.Room);
    }

    /// <summary><c>0x1420527f0</c> (each subgraph whose parent is the first, before its share of the pool rows, and the
    /// top graph with its "graph" nodes when the pool has rows): a graph's master's weight (+0x152), its master resolved as <see cref="Record"/> does
    /// (<c>0x1420429e0</c> with the first record: the area's TSI override, else a FileGroups group's pick); for a .dgr,
    /// plus the weights of its "graph" nodes' graphs (<c>0x142052d70</c>: a group name stands for the group's first file
    /// in the graph's own master's FileGroups).</summary>
    int FeatureWeight(string graphPath, List<Subgraph> records, bool recurse)
    {
        graphPath = graphPath.Replace('\\', '/');
        var graph = GraphFile.Parse(files.Text(graphPath) ?? throw new FileNotFoundException(graphPath));
        string masterPath = _areaMaster ?? TerrainText.Resolve(graphPath, graph.MasterFile);
        if (_areaMaster is null && !graph.MasterFile.EndsWith(".tsi", StringComparison.OrdinalIgnoreCase)
            && records[0].Master.TryGetValue("FileGroups", out var fgp)
            && files.FileGroups(TerrainText.Resolve(records[0].MasterPath, fgp)).GetValueOrDefault(graph.MasterFile) is { } group)
        {
            var left = group.Where(m => !records.Any(r => r.MasterPath == m)).ToList();
            if (left.Count == 0) throw new InvalidOperationException("No valid master files available");
            masterPath = left[(int)rng.Next((uint)left.Count)];
        }
        var master = files.Master(masterPath);
        if (master.ContainsKey("ExtraFeatureWeight")) throw new NotSupportedException("ExtraFeatureWeight (master +0x152, 0x1420527f0) is not ported");
        int weight = 0;
        if (!recurse || !graphPath.EndsWith(".dgr", StringComparison.OrdinalIgnoreCase)) return weight;
        Dictionary<string, IReadOnlyList<string>>? groups = null;
        foreach (var n in graph.Nodes)
        {
            if (n.Tag != "graph" || n.Names.Count == 0) continue;
            string file = n.Names[0];
            if (!file.EndsWith(".dgr", StringComparison.OrdinalIgnoreCase) && !file.EndsWith(".tgr", StringComparison.OrdinalIgnoreCase))
            {
                groups ??= master.TryGetValue("FileGroups", out var own) ? files.FileGroups(TerrainText.Resolve(masterPath, own))
                    : throw new InvalidOperationException($"No FileGroups listed in master file: {masterPath}");
                file = groups.GetValueOrDefault(file) is { Count: > 0 } g ? g[0] : throw new InvalidOperationException($"No files listed for group \"{file}\"");
            }
            weight += FeatureWeight(file, records, true);
        }
        return weight;
    }

    /// <summary>The subgraph records so far (generator +0x30), for <see cref="FeatureWeight"/>.</summary>
    List<Subgraph> _records = [];
    /// <summary>Generator +8: a dungeon record's tiling placed a tile at a height (its map view's +0x20, set by
    /// <c>0x1420020c0</c>; <c>0x142043150</c> ORs it in). The outer ground fixes heights only then (<c>0x14204b780</c> passes it
    /// to <c>0x1420243d0</c>): MapSideArea2_6, MapWorldsElder_Refinery and Menagerie_Mammals place none.</summary>
    System.Runtime.CompilerServices.StrongBox<bool> _fixHeights = new();
    /// <summary>The area's TSI override, which the walk applies to every graph (<c>0x1420429e0</c> given the first record).</summary>
    string? _areaMaster;

    /// <summary>The subgraph records with their placed rooms, once generated.</summary>
    public List<DoodadRecord> Records { get; private set; } = [];

    /// <summary>The rooms <see cref="Tilise"/> placed, in layout order.</summary>
    List<PlacedRoom> _placed = [];

    /// <summary>Every .dgr goes through the subgraph records, a single room's too: the client sizes its map as the record,
    /// (unit − overlap) × the graph's size + overlap plus the margins, and fills its outer buffer.</summary>
    public TileGrid Generate(string graphPath, int graphOrientation) => Composite(graphPath, graphOrientation);

    /// <summary><c>0x142050560</c>: the subgraph records in order, each laid out and tilised on one tile map
    /// (<c>0x14204bb30</c> → <c>0x142043150</c>; a layout's graph nodes add their subgraphs, <c>0x142055880</c>); then,
    /// last subgraph first, each one's outer ground and outer buffer (<c>0x14204b780</c>); then StoreyHeight. A .tgr
    /// subgraph is laid out on the same map at its view (<c>0x1420460e0</c>, <see cref="TileGraphGenerator.Subgraph"/>);
    /// the first record (generator +0x30 +9, taken to be 1) is the primary one.</summary>
    TileGrid Composite(string graphPath, int graphOrientation)
    {
        var records = new List<Subgraph> { Record(graphPath, 0, 0, graphOrientation, -1) };
        _records = records;
        _areaMaster = Master;
        var (gw, gh) = PlaceSecondaries(records);
        var grid = new TileGrid(gw, gh) { CheckGrounds = false, GroundFlags = g => files.Ground(g)?.Flags ?? 0, Unmirrored = files.Unmirrored };
        var outers = new List<Action>();
        var roomsOf = new List<IReadOnlyList<PlacedRoom>>();
        // 0x142050560: with rows in the pool, the weight to share them by is the sum of the subgraphs' masters' +0x152
        // (0x1420527f0); +0x152 is taken to default to 0 (no trace drew 0x141d8f230's remainder roll), and a master
        // that sets ExtraFeatureWeight (the key taken to be +0x152) is not ported. The walk resolves every master as a
        // record would, so a FileGroups master draws its pick here too.
        if (pool.Rows.Count != 0) FeatureWeight(records[0].Path, records, true);
        for (int i = 0; i < records.Count; i++)
        {
            var r = records[i];
            notes.Add($"subgraph {i}: {r.Path} at ({r.X}, {r.Y}) {r.W}x{r.H}");
            int vx = r.X + r.Margins.Left, vy = r.Y + r.Margins.Top, vw = r.W - r.Margins.Left - r.Margins.Right, vh = r.H - r.Margins.Top - r.Margins.Bottom;
            bool vaalRolled = VaalSideArea;
            bool vaalEntranceKept;
            TileStore store;
            if (r.Path.EndsWith(".tgr", StringComparison.OrdinalIgnoreCase))
            {
                // 0x1420460e0: a subgraph whose parent is the first (+0x92 = 0) takes its share of the rows after the
                // graph preparation (its walk of 0x1420527f0, then 0x141d8f230), and its area unique rooms place them
                // (0x14211bc90); the shrines (0x14211c5c0) go in for any record. The special nodes take no rows,
                // but may turn a tagged room into an injector room for an oversize row (0x142128680, any record).
                // The rolled Vaal side area goes to the first graph with side area nodes (2_9_4's oasis_foothills_4.tgr).
                var gen = new TileGraphGenerator(files, rng, notes, vaalRolled)
                {
                    Hideout = Hideout, Labyrinth = Labyrinth, Master = r.Parent < 0 ? Master : null, Town = Town, Pool = pool,
                    ParentIsFirst = r.Parent <= 0, ShareWeight = () => FeatureWeight(r.Path, records, false),
                    BeforePrepare = Azmeri is { } azmeri && i == azmeri.WildwoodRecord ? g => azmeri.Prepare(g, i) : null,
                };
                var (_, _, tgFills) = gen.Subgraph(r.Path, r.Orientation, grid, vx, vy, primary: i == 0);
                vaalEntranceKept = gen.SideAreaKept;
                var tgStore = store = gen.Store;
                roomsOf.Add(gen.Rooms);
                outers.Add(() => OuterTileGraph(r, grid, tgStore, tgFills));
            }
            else
            {
                var t = i == 0 ? this : new DungeonTiler(files, rng, notes, pool) { Hideout = Hideout, Labyrinth = Labyrinth, Delve = Delve, Deepwater = Deepwater, IncursionPast = IncursionPast, Safehouse = Safehouse, Town = Town, _records = records, _areaMaster = _areaMaster, _fixHeights = _fixHeights };
                t.VaalSideArea = vaalRolled;
                t.Tilise(r, grid, records, i);
                vaalEntranceKept = vaalRolled && !t.VaalSideArea;
                store = t._store;
                Heist?.SetTiles(i, store);
                roomsOf.Add(t._placed);
                outers.Add(() => t.Outer(r));
            }
            // After each graph, an unused fallback row leaves the pool without reducing its share (0x141d8e950).
            // The next graph can still place the entrance unless this graph kept a node or placed the fallback room.
            if (vaalRolled && !vaalEntranceKept) pool.Remove(ExtraRoomPool.VaalSideAreaRow, false);
            VaalSideArea = vaalRolled && !vaalEntranceKept && !pool.PlacedRows.Any(p => p.Name == ExtraRoomPool.VaalSideAreaRow);
            // 0x14204bb30 after the layout: the TileSet's post-unique tiles over the subgraph's view (0x142045530).
            PostUniqueTiles.Run(rng, grid, vx, vy, vw, vh, store, notes);
        }
        LevelGenerator.HeightStage?.Invoke("outer<", grid);
        Delve?.Join(grid, rng, records.Select(r => new DelveGeneration.CellRecord(r.X, r.Y, r.W, r.H, r.MasterPath, r.Master)).ToList());
        Deepwater?.Join(grid, rng, records.Select(r => new DeepwaterGeneration.CellRecord(r.X, r.Y, r.W, r.H, r.MasterPath, r.Master)).ToList());
        for (int i = records.Count - 1; i >= 0; i--) outers[i]();
        LevelGenerator.HeightStage?.Invoke("outer>", grid);
        Heist?.Join(grid, rng);
        // 0x14204b780 then: the walkability pass (0x14202f1f0) over the rectangle of each primary record (generator
        // +0x30 +9: the first and the queued sub-areas, MapWorldsGraveyard's hideout claim; not the subgraphs graph nodes
        // add during the layout, 2026-10-27) and of each later one whose master sets FillOutside (+0x164), skipping any
        // whose master sets DoNotFillOutside (+0x166), then 0x14202f0c0 flags the map's border vertices unless the first
        // record sets DoNotFillOutside. Only grounds and vertex flags change.
        for (int i = 0; i < records.Count; i++)
            if ((i <= Secondaries.Count || TileGraphGenerator.MasterFlag(records[i].Master, "FillOutside"))
                && !TileGraphGenerator.MasterFlag(records[i].Master, "DoNotFillOutside"))
                new GroundStages(grid, records[i].X, records[i].Y, records[i].W, records[i].H, files).Walkability(TileGraphGenerator.ImpassableGround, files.HasTransition, Town);
        if (!TileGraphGenerator.MasterFlag(records[0].Master, "DoNotFillOutside"))
            new GroundStages(grid, 0, 0, grid.Width, grid.Height, files).FlagBorder();
        // 0x142053420: tile heights in levels become the client's units, each tile origin by the StoreyHeight of the
        // last record whose rectangle holds it (0x141d7b120), else the first's.
        var storeys = records.Select(r => int.Parse(r.Master.GetValueOrDefault("StoreyHeight", "0"))).ToList();
        for (int y = 0; y < grid.Height; y++)
            for (int x = 0; x < grid.Width; x++)
                if (grid[x, y] is { IsOrigin: true, HeightOffset: not 0 })
                {
                    int k = records.FindLastIndex(r => x >= r.X && x < r.X + r.W && y >= r.Y && y < r.Y + r.H);
                    grid.ScaleHeight(x, y, storeys[Math.Max(k, 0)]);
                }
        // The secondaries are records 1 … Secondaries.Count; one an ExtraTerrainFeatures row added keeps the row.
        Records = [.. records.Select((r, i) => new DoodadRecord(r.X, r.Y, r.W, r.H, r.Master, r.MasterPath, roomsOf[i])
        {
            FeatureRow = i >= 1 && i <= Secondaries.Count ? Secondaries[i - 1].Feature : null,
            FeatureWorldArea = i >= 1 && i <= Secondaries.Count ? Secondaries[i - 1].WorldArea : -1,
            SubAreaTag = i >= 1 && i <= Secondaries.Count ? Secondaries[i - 1].SubAreaTag : null,
            SubAreaWorldArea = i >= 1 && i <= Secondaries.Count ? Secondaries[i - 1].SubAreaWorldArea : -1,
        })];
        return grid;
    }

    /// <summary><c>0x14204e6a0</c>: each secondary record (parent +0x92 = its index) goes to the corner, among those
    /// right of (x + w + 1, y) and below (x, y + h + 1) each earlier record, that keeps a tile clear of every placed
    /// rectangle (<c>0x14204f040</c>) and gives the smallest bounding area: max(threshold, map width, its right) ×
    /// max(threshold, map height, its bottom), the first of equals (a stable sort). The threshold is 0, or with more
    /// than 10 records 4/5 of the integer square root of their total area (<c>0x14193d050</c>). Returns the map's size
    /// (<c>gen[5]</c> vtable +8).</summary>
    (int W, int H) PlaceSecondaries(List<Subgraph> records)
    {
        for (int i = 0; i < Secondaries.Count; i++)
            records.Add(Record(Secondaries[i].Graph, 0, 0, Secondaries[i].Orientation, i + 1, telepad: Secondaries[i].Telepad));
        int threshold = records.Count > 10 ? (int)Math.Sqrt(records.Sum(r => r.W * r.H)) * 4 / 5 : 0;
        var placed = new List<(int X0, int Y0, int X1, int Y1)> { (records[0].X, records[0].Y, records[0].X + records[0].W, records[0].Y + records[0].H) };
        int mw = records[0].W, mh = records[0].H;
        for (int i = 1; i < records.Count; i++)
        {
            var r = records[i];
            var candidates = new List<(long Score, int X, int Y)>();
            void Try(int cx, int cy)
            {
                if (placed.Any(p => p.X0 < cx + r.W + 1 && cx - 1 < p.X1 && p.Y0 < cy + r.H + 1 && cy - 1 < p.Y1)) return;
                long w = Math.Max(threshold, Math.Max(mw, cx + r.W)), h = Math.Max(threshold, Math.Max(mh, cy + r.H));
                candidates.Add((w * h, cx, cy));
            }
            for (int j = 0; j < i; j++)
            {
                Try(records[j].X + records[j].W + 1, records[j].Y);
                Try(records[j].X, records[j].Y + records[j].H + 1);
            }
            var best = candidates.OrderBy(c => c.Score).First();
            records[i] = r = r with { X = best.X, Y = best.Y };
            placed.Add((r.X, r.Y, r.X + r.W, r.Y + r.H));
            mw = Math.Max(mw, r.X + r.W);
            mh = Math.Max(mh, r.Y + r.H);
        }
        return (mw, mh);
    }

    /// <summary><c>0x142043150</c> for one subgraph of several nodes on the shared map: the layout, at the record's
    /// corner inside its margins; the rooms tilised; then each room without a room but with descriptions (a graph
    /// node's, <c>0x142055880</c> → <c>0x14204d130</c>) adds the subgraph its first description names, at the room's
    /// corner (orientation 0: no offset).</summary>
    void Tilise(Subgraph r, TileGrid grid, List<Subgraph> records, int index)
    {
        Heist = r.Heist;
        var master = r.Master;
        string masterPath = r.MasterPath;
        _grid = grid;
        // A master without a TileSet (CombinedArena's, whose graph holds only subgraph nodes) has no tiles.
        if (master.TryGetValue("TileSet", out var tst))
        {
            string path = TerrainText.Resolve(masterPath, tst);
            _store = Delve?.Tiles(path) ?? files.TileStore(path);
        }
        else _store = new TileStore(files);
        _fills = master.TryGetValue("FillTiles", out var gft) ? files.FillTiles(TerrainText.Resolve(masterPath, gft)) : [];
        int unit = int.Parse(master.GetValueOrDefault("RoomUnitSize", "1"));
        int raised = grid.RaisedPlacements;
        var map = Layout(r.Path, r.Orientation, masterPath, master, unit, index == 0, r.Parent <= 0, index, r.Telepad);
        // Room k starts at the view's corner plus (unit − overlap) × its cell.
        int step = unit - map.Overlap;
        _ox = r.X + r.Margins.Left;
        _oy = r.Y + r.Margins.Top;
        // The tiler's view (0x1420f9d80 +8, which its fill keeps): the subgraph's rectangle inside its margins.
        _view = (_ox, _oy, r.X + r.W - r.Margins.Right, r.Y + r.H - r.Margins.Bottom);
        _record = Heist is null ? (r.X, r.Y, r.X + r.W, r.Y + r.H) : _view;
        if (_ox < 0 || _oy < 0 || _ox + step * map.Width + map.Overlap > grid.Width || _oy + step * map.Height + map.Overlap > grid.Height)
            throw new InvalidOperationException($"Subgraph {r.Path} extends outside the TileMap!");
        _overlap = map.Overlap;
        _multi = true;
        _unit = unit;
        _doorTiles = _store.HasTag("door") && master.GetValueOrDefault("DisableDoors", "0") == "0";
        _doorwayOf = new int[_grid.Width * _grid.Height];
        if (master.TryGetValue("EdgeCombination", out var ecf))
            _combiner = files.EdgeCombiner(TerrainText.Resolve(masterPath, ecf), masterPath);
        if (master.TryGetValue("FillTiles", out var edgeGft)) _edgePoints = files.FillEdgeTypes(TerrainText.Resolve(masterPath, edgeGft));
        // Without RoomOverlap, a master's DoorEdgeType (+0x250) gives the door tiles (0x1420f4650 / 0x1420fb690).
        string? doorEdge = _overlap == 0 && _doorTiles && master.TryGetValue("DoorEdgeType", out var det) ? TerrainText.Resolve(masterPath, det) : null;
        _doorSides.Clear();
        // 0x1420f9d80: 0x1420f5c10 per room.
        foreach (var p in map.Rooms)
        {
            if (p.Room?.Def is not { } def) continue;
            if (_doorTiles && _overlap != 0) MarkDoorways(p, _ox + step * p.X, _oy + step * p.Y);
            else if (doorEdge is not null) MarkDoorSides(p, _ox + step * p.X, _oy + step * p.Y);
            TiliseRoom(def, p.Orientation, _ox + step * p.X, _oy + step * p.Y, p.Level, (p.Flags & 1) != 0, p.Descriptions);
        }
        notes.Add($"dungeon tilising: {_borders.Count} shared border slots");
        TiliseBorders();
        // With RoomOverlap (and master +0x167 clear, taken to be so) the door tiles; without, 0x1420fb690 for a master
        // with a DoorEdgeType (+0x250, the setter after OuterEdgeType's +0x248; the dreadnought hideout and the Lake
        // masters). 0x1420fe260 (OuterEdgeType) is not ported. Then 0x1420025c0 per room: its inner vertex grounds,
        // turned like a tile's.
        if (_overlap != 0 && _doorTiles)
        {
            DoorTiles();
            BigDoorTiles();
        }
        else if (doorEdge is not null) DoorEdgeTiles(doorEdge);
        var roomVertices = new HashSet<(int X, int Y)>();
        foreach (var p in map.Rooms)
            if (p.Room?.Def is { VertexGrounds.Length: > 0 } def)
                for (int v = 1; v < def.Height; v++)
                    for (int u = 1; u < def.Width; u++)
                        if (def.VertexGrounds[(v - 1) * (def.Width - 1) + u - 1] is { } g)
                        {
                            var (dx, dy) = Orientation.MapVertex(p.Orientation, u, v, def.Width, def.Height);
                            _grid.ForceGround(_ox + step * p.X + dx, _oy + step * p.Y + dy, g);
                            roomVertices.Add((_ox + step * p.X + dx, _oy + step * p.Y + dy));
                        }
        // Map +0x10 is off while the rooms' grounds go in (0x1420f9d80).
        bool checkGrounds = _grid.CheckGrounds;
        _grid.CheckGrounds = false;
        RoomGrounds(map, step);
        _grid.CheckGrounds = checkGrounds;
        var placed = _placed = [];
        foreach (var p in map.Rooms)
            if (p.Room?.Def is { } def)
            {
                var (w, h) = Orientation.Size(p.Orientation, def.Width, def.Height);
                var room = new PlacedRoom(def, _ox + step * p.X, _oy + step * p.Y, w, h, p.Descriptions, p.Orientation);
                placed.Add(p.Feature is { } f && f.Rooms.Contains(def.Path, StringComparer.OrdinalIgnoreCase) ? Featured(room, f) : room);
            }
        var overlayRooms = FillRecords(master, masterPath, placed, r.Parent <= 0 || r.Telepad is not null);
        Wiggle();
        // The mirror seams (0x14202bc90) over the layout's view, with the placed rooms as its room list.
        new Seams(files, rng, _grid, _ox, _oy, step * map.Width + map.Overlap, step * map.Height + map.Overlap, _store, placed, roomVertices,
            _graphGrounds, notes).Run();
        // The overlays' rooms, the fill's rooms (.gft lines naming an .arm) and the rooms injected into mission tiles join
        // the record's rooms after the layout's, for the doodad stage.
        placed.AddRange(overlayRooms);
        placed.AddRange(_fillRooms);
        placed.AddRange(_injectedRooms);
        if (grid.RaisedPlacements != raised) _fixHeights.Value = true;
        foreach (var p in map.Rooms)
            if (p.Room is null && p.Descriptions.Count != 0)
                records.Add(Record(p.Descriptions[0], _ox + step * p.X, _oy + step * p.Y, r.Orientation, index, records));
    }

    /// <summary><c>0x14204b780</c> for a .tgr subgraph on the shared map: its outer ground (<c>0x1420243d0</c>, a tile
    /// graph's: no height fixing) over its view, then its outer buffer (<c>0x1420267f0</c>) in its margins, with the tile
    /// graph's TileSet and FillTiles.</summary>
    void OuterTileGraph(Subgraph r, TileGrid grid, TileStore store, Dictionary<string, List<(int Weight, string Path, int Orientation)>> fills)
    {
        var view = (r.X + r.Margins.Left, r.Y + r.Margins.Top, r.X + r.W - r.Margins.Right, r.Y + r.H - r.Margins.Bottom);
        if (r.Master.TryGetValue("OuterGroundType", out var outerGround))
        {
            var ground = files.Ground(TerrainText.Resolve(r.MasterPath, outerGround)) ?? throw new FileNotFoundException(outerGround);
            OuterGroundStart(grid, OuterTile(files, fills, ground), view, fixHeights: false);
        }
        if (r.Margins == (0, 0, 0, 0)) return;
        new OuterBuffer(files, rng, new OuterBuffer.View(grid, r.X, r.Y, r.W, r.H), view.Item1 - r.X, view.Item2 - r.Y,
            view.Item3 - r.X, view.Item4 - r.Y, store, fills, notes).Run();
    }

    /// <summary><c>0x14204b780</c> for one subgraph: its outer ground (<c>0x1420243d0</c>) over its view, then its outer
    /// buffer (<c>0x1420267f0</c>) in its margins, on the view of its record's rectangle (<c>0x142002040</c>).</summary>
    void Outer(Subgraph r)
    {
        _view = (r.X + r.Margins.Left, r.Y + r.Margins.Top, r.X + r.W - r.Margins.Right, r.Y + r.H - r.Margins.Bottom);
        OuterGround(r.Master, r.MasterPath);
        if (r.Margins == (0, 0, 0, 0)) return;
        new OuterBuffer(files, rng, new OuterBuffer.View(_grid, r.X, r.Y, r.W, r.H), _view.X0 - r.X, _view.Y0 - r.Y,
            _view.X1 - r.X, _view.Y1 - r.Y, _store, _fills, notes).Run();
    }

    /// <summary>The tags of a Sanctum floor's rooms: when <see cref="SanctumState"/> carries 1-2 room row indices
    /// (SanctumPlugin +0x20, +0x21 into Data/SanctumRooms), resolves those exact encounter and reward room tags;
    /// otherwise falls back to SanctumRooms row 0 (Cellar_Explore_1_1) as the client does without server data.
    /// Null when no SanctumRooms row lies beside <paramref name="masterPath"/> (not a Sanctum floor).</summary>
    (string First, string? Second)? SanctumRoomTags(string masterPath)
    {
        if (files.Table("Data/SanctumRooms.datc64") is not { } rooms) return null;
        string folder = masterPath[..(masterPath.LastIndexOf('/') + 1)];
        if (rooms.Find(r => rooms.String(r, 8).StartsWith(folder, StringComparison.OrdinalIgnoreCase)) < 0) return null;
        int firstRow = SanctumState is { Length: 3 } && SanctumState[0] < rooms.Count ? SanctumState[0] : 0;
        string firstArm = rooms.String(firstRow, 8);
        string firstTag = (files.Room(firstArm) ?? throw new FileNotFoundException(firstArm)).Tag;
        if (SanctumState is not { Length: 3 }) return (firstTag, firstTag);
        if (SanctumState[1] == 0xff || SanctumState[1] >= rooms.Count) return (firstTag, null);
        string secondArm = rooms.String(SanctumState[1], 8);
        string secondTag = (files.Room(secondArm) ?? throw new FileNotFoundException(secondArm)).Tag;
        return (firstTag, secondTag);
    }

    /// <summary><c>0x142043150</c> for a graph of several nodes: the exist rolls (as for tile graphs), then the rooms
    /// on a grid of the graph's size in room units (<c>0x14210a1d0</c>).</summary>
    DungeonMap Layout(string graphPath, int graphOrientation, string masterPath, Dictionary<string, string> master, int unit, bool primary,
        bool share = true, int record = -1, DungeonRoom? telepad = null)
    {
        var graph = TileGraph.Parse(files.Text(graphPath) ?? throw new FileNotFoundException(graphPath));
        // 0x142042f30: resize the single-node graph in room units and bind its tag.
        if (telepad is not null)
        {
            graph.Nodes.Single().Tag = telepad.Tag;
            (graph.Width, graph.Height) = (telepad.Width, telepad.Height);
        }
        if (telepad is not null || primary && Secondaries.Any(s => s.Telepad is not null))
            TelepadRoom.Link(graph, telepad is not null);
        Delve?.Prepare(graph, graphPath, record, rng, () => RoomSetOf(master, masterPath));
        Deepwater?.Prepare(graph, record, rng);
        Heist?.Prepare(graph, record);
        IncursionPast?.Prepare(graph, record);
        if (primary) Temple?.Prepare(files, graph);
        // A Sanctum floor's .dgr is one node tagged "land"; the client rebuilds the first graph (0x141f65080): 6 × 4
        // cells of 23 units, a node at cell (0, 0) with "default" for the server's first room and one at (4, 2) for its
        // second (0x141f65300: the room's .arm tag, any orientation). Without server data both are SanctumRooms row 0,
        // and every floor fails as the client does: the Crypt has no room of that tag ("No possible rooms found for room
        // at (0, 0)"), the others find no free cells for the second ("No suitable room found for room at (4, 2)").
        if (primary && graph.Nodes.Any(n => n.Tag == "land") && SanctumRoomTags(masterPath) is { } sanctum)
        {
            (graph.Width, graph.Height) = (6, 4);
            graph.Nodes = sanctum.Second is { } rewardTag
                ? [new GraphNode { Tag = sanctum.First, Descriptions = ["default"] }, new GraphNode { X = 4 * 23, Y = 2 * 23, Tag = rewardTag }]
                : [new GraphNode { Tag = sanctum.First, Descriptions = ["default", "sideentrancedisabled"] }];
        }
        // 0x142038560: the Vaal side area pick, as on tile graphs; the first graph that keeps an entrance clears it.
        if (TileGraphGenerator.Prepare(graph, rng, VaalSideArea, Hideout, primary, pool, Labyrinth,
            Safehouse == null ? null : slot => Safehouse.Select(record, slot))) VaalSideArea = false;
        // Then a subgraph whose parent is the first (+0x92 = 0) takes its share of the rows, the side area's included.
        if (share) pool.Spread(FeatureWeight(graphPath, _records, false), rng);
        string? Ground(string g) => g.Length == 0 ? null : TerrainText.Resolve(graphPath, g);
        _graphGrounds = (Ground(graph.TopGround), Ground(graph.BottomGround), Ground(graph.DefaultGround));
        notes.Add($"dungeon graph {graphPath}: {graph.Nodes.Count} nodes, {graph.Edges.Count} edges after exist rolls");
        var roomSet = RoomSetOf(master, masterPath);
        if (Delve is not null || Safehouse is not null || IncursionPast is not null || (primary && Temple is not null))
        {
            roomSet = roomSet.Clone();
            Delve?.Inject(roomSet, record);
            Safehouse?.Inject(roomSet, record);
            IncursionPast?.Inject(roomSet, record);
            if (primary) Temple?.Inject(roomSet);
        }
        var map = new DungeonMap(graph.Width, graph.Height, unit, int.Parse(master.GetValueOrDefault("RoomOverlap", "1")));
        var swap = (master.TryGetValue("SwapDungeonDoorsFrom", out var from) ? TerrainText.Resolve(masterPath, from) : null,
            master.TryGetValue("SwapDungeonDoorsTo", out var to) ? TerrainText.Resolve(masterPath, to) : null);
        var groups = master.TryGetValue("FileGroups", out var fgp) ? files.FileGroups(TerrainText.Resolve(masterPath, fgp)) : null;
        // Master +0x159 / +0x14d: the fill rooms' fixed level (0x14210f870), taken to be set by the key.
        sbyte? fillLevel = master.TryGetValue("DungeonFillRoomHeightOverride", out var fh) ? (sbyte)byte.Parse(fh.Trim()) : null;
        var outerGround = master.TryGetValue("OuterGroundType", out var og) ? TerrainText.Resolve(masterPath, og) : null;
        new DungeonLayout(files, rng, notes, graph, roomSet, map, graphOrientation, swap, LevelGenerator.DungeonStage,
            groups is null ? null : g => groups.GetValueOrDefault(g), outerGround, pool, fillLevel, share).Run();
        Heist?.Place(record, map, roomSet, rng);
        return map;
    }

    /// <summary>The master's RoomSet; a master without one (MapOba's top master.tsi, whose graph holds only subgraph
    /// nodes) has no rooms.</summary>
    DungeonRoomSet RoomSetOf(Dictionary<string, string> master, string masterPath) =>
        files.DungeonRoomSet(master.TryGetValue("RoomSet", out var rs) ? TerrainText.Resolve(masterPath, rs) : null);


    // 0x141d79010.
    static readonly byte[] ComposeTable =
    [
        0, 1, 2, 3, 4, 5, 6, 7, 0,  1, 2, 3, 0, 7, 4, 5, 6, 1,  2, 3, 0, 1, 6, 7, 4, 5, 2,
        3, 0, 1, 2, 5, 6, 7, 4, 3,  4, 5, 6, 7, 0, 1, 2, 3, 4,  5, 6, 7, 4, 3, 0, 1, 2, 5,
        6, 7, 4, 5, 2, 3, 0, 1, 6,  7, 4, 5, 6, 1, 2, 3, 0, 7,  8, 8, 8, 8, 8, 8, 8, 8, 8,
    ];

    internal static int Compose(int a, int b) => ComposeTable[Math.Min(a, 8) * 9 + Math.Min(b, 8)];

    /// <summary><c>0x1420f5c10</c>: every 'k' slot of the room, row by row. A slot without edges, tag or heights whose
    /// corners share one ground is left for the fill (<c>0x1420f5510</c>); any other picks a tile from the store.</summary>
    void TiliseRoom(RoomDef room, int code, int originX, int originY, int level = 0, bool accessible = false, List<string>? descriptions = null)
    {
        var (roomW, roomH) = Orientation.Size(code, room.Width, room.Height);
        for (int row = 0; row < room.Height; row++)
            for (int col = 0; col < room.Width; col++)
            {
                var slot = room.Slots[col, row];
                if (slot.Kind is not ('k' or 'f' or 's') || slot.Key is null) continue;
                var key = slot.Key;
                var (w, h) = Orientation.Size(code, key.Width, key.Height);
                var (x, y) = SlotOrigin(code, col + slot.ShiftX, row + slot.ShiftY, key.Width, key.Height, room.Width, room.Height);
                x += originX;
                y += originY;
                // Slot height (+0x72) plus the room's level (+0x12).
                short height = (short)(slot.Height + level);
                if (slot.Tag.Length == 0 && key.Edges[0] is null && key.Edges[1] is null && key.Edges[2] is null && key.Edges[3] is null &&
                    key.Heights[0] == 0 && key.Heights[1] == 0 && key.Heights[2] == 0 && key.Heights[3] == 0 &&
                    key.Grounds[1] == key.Grounds[0] && key.Grounds[2] == key.Grounds[0] && key.Grounds[3] == key.Grounds[0])
                {
                    if (_multi)
                    {
                        PendingFill(x, y, slot.RotatedKey(code)!, height, accessible);
                        continue;
                    }
                    for (int dy = 0; dy < h; dy++)
                        for (int dx = 0; dx < w; dx++)
                            _pendingFills.Add((x + dx, y + dy, key.Grounds[0], height));
                    continue;
                }
                // 0x1420f7370, after the plain test (a plain slot goes to the fill even on the room's outer row): with
                // RoomOverlap, a key of odd size centred on the room's outer row or column is shared with the neighbour
                // (not for "missiontile").
                int lx = x - originX, ly = y - originY;
                int bx = lx < 1 ? 1 : roomW <= lx + w ? 2 : 0, by = ly < 1 ? 1 : roomH <= ly + h ? 2 : 0;
                bool shared = _overlap != 0 && slot.Tag != "missiontile" &&
                    ((bx == 1 && w % 2 == 1 && lx + w / 2 == 0) || (bx == 2 && w % 2 == 1 && lx + w / 2 == roomW - 1) ||
                     (by == 1 && h % 2 == 1 && ly + h / 2 == 0) || (by == 2 && h % 2 == 1 && ly + h / 2 == roomH - 1));
                var rotatedKey = slot.RotatedKey(code)!;
                // An untagged square slot whose edges all have its size and one a wiggle of at least 2 (1 when shared)
                // is noted for 0x1420ff820.
                if (slot.Tag.Length == 0 && Wiggles(rotatedKey, shared ? 1 : 2)) NoteWiggle(x - _view.X0, y - _view.Y0);
                if (shared)
                {
                    Border(x, y, bx, by, height, rotatedKey, slot.Tag, accessible, descriptions);
                    continue;
                }
                var list = _store.Candidates(slot.Tag, rotatedKey);
                if (list.Count == 0 && slot.Tag == "missiontile")
                {
                    // 0x1420f5c10: a mission tile without a tile takes an injected room of its size (0x141d8eae0).
                    var injected = pool.Take(w, h, rng) ?? throw new NotSupportedException($"{room.Path}: a mission tile without an injected room is not ported");
                    TiliseInjected(injected.Room.Def!, injected.Orientation, x, y, height, injected.Row);
                    continue;
                }
                if (list.Count == 0)
                {
                    // 0x1420f5c10: fall back to the extra room pool's tile store (+0x90).
                    var fallback = pool.TileStore.Candidates(slot.Tag, rotatedKey);
                    if (fallback.Count == 0)
                        throw new InvalidOperationException($"{room.Path}: no tile for slot ({col}, {row}) at ({x}, {y}) {rotatedKey} tag '{slot.Tag}'");
                    var (ftile, forientation) = Weighted(fallback, (int)rng.Next((uint)TotalWeight(fallback)));
                    _grid.Place(ftile, forientation, x, y, height);
                    _grid.MarkHeights(height != 0);
                    _grid.SetHeight(x, y, height);
                    RecordEdgeTypes(key, x, y);
                    continue;
                }
                var (tile, orientation) = Weighted(list, (int)rng.Next((uint)TotalWeight(list)));
                // 0x1420f5c10 places the tile (0x1420020c0), then sets its height (0x141d86390): its vertices take the
                // slot height plus the tile's own, whatever grounds they have.
                _grid.Place(tile, orientation, x, y, height);
                _grid.SetHeight(x, y, height);
                RecordEdgeTypes(key, x, y);
            }
    }

    /// <summary><c>0x1420ff6f0</c>: a placed tile whose key has an edge type of the FillTiles object's +0x140 list on one to
    /// three sides is recorded (tiler +0x40) once per such list entry, for the edge fill (<c>0x141ff5540</c>).</summary>
    void RecordEdgeTypes(TileKey key, int x, int y)
    {
        for (int i = 0; i < _edgePoints.Count; i++)
        {
            int n = key.Edges.Count(e => string.Equals(e, _edgePoints[i].Edge, StringComparison.OrdinalIgnoreCase));
            if (n is >= 1 and <= 3) _edgeRecords.Add((x, y, i));
        }
    }

    // 0x141fef200's offset of a slot's tile by (1 − w, 1 − h) per orientation, as 0x141ff0fa0's (SpecialNodes).
    static readonly int[] SlotShift = [0, 0, 0, 0, 0, 0, 1, 0, 1, 0, 0, 1, 0, 1, 0, 0, 1, 0, 0, 0, 0, 1, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0];

    /// <summary><c>0x1420f5c10</c>'s mission tile at (x, y): its w × h vertices take the slot height (flag 2), then
    /// <c>0x141fef200</c> tilises the injected room there: every 'k' / 'f' slot column by column, whose entry is still
    /// empty, takes a tile of its tag and key (<c>Next(total)</c>, up to five tries until it fits, <c>0x142002430</c>) at
    /// the slot height plus the room's; then the room's vertex grounds, and every vertex of the room still without a
    /// ground takes the ground at the mission tile's corner. A plain slot (no tag or edges, one ground) on an empty entry
    /// first tries a fill tile of the master's FillTiles for its ground, as a fill room's (<see cref="Fill.FillSlot"/>).
    /// Ground checks (map +0x10) are off while the slots are tiled. Nested mission tiles and the pool's own tiles
    /// (+0x90) are not ported.</summary>
    void TiliseInjected(RoomDef room, int o, int x, int y, int height, ExtraFeatureRow feature)
    {
        var (w, h) = Orientation.Size(o, room.Width, room.Height);
        // 0x1420f69b9: a mission tile consumes the row when the room is tilised, after it leaves the queue.
        pool.PlacedRows.Add(feature);
        _injectedRooms.Add(Featured(new PlacedRoom(room, x, y, w, h, [], o), feature));
        for (int v = 0; v < h; v++)
            for (int u = 0; u < w; u++)
            {
                ref var c = ref _grid.Corner(x + u, y + v);
                c.Height = (sbyte)height;
                c.Flags |= 2;
            }
        _grid.MarkHeights(height != 0);
        string? ground = _grid.Corner(x, y).Ground;
        bool check = _grid.CheckGrounds;
        _grid.CheckGrounds = false;
        var fill = new Fill(files, rng, _grid, 0, 0, _grid.Width, _grid.Height, _store, _fills, [], notes) { PoolStore = pool.TileStore };
        for (int col = 0; col < room.Width; col++)
            for (int row = 0; row < room.Height; row++)
            {
                var slot = room.Slots[col, row];
                if (slot is null || slot.Kind is not ('k' or 'f' or 's') || slot.Key is null) continue;
                var (gx, gy) = Orientation.Map(o, col, row, room.Width, room.Height);
                int sw = 1 - slot.Key.Width, sh = 1 - slot.Key.Height, so = Math.Min(o, 7) * 4;
                int tx = x + gx + sw * SlotShift[so] + sh * SlotShift[so + 2];
                int ty = y + gy + sw * SlotShift[so + 1] + sh * SlotShift[so + 3];
                var key = slot.RotatedKey(o)!;
                if (Fill.IsFillSlot(slot) && _fills.Count != 0)
                {
                    if (_grid[tx, ty] is not null) continue;
                    if (fill.FillSlot(room, col, row, o, x + gx, y + gy, (short)(slot.Height + height)) is int th)
                    {
                        row += th - 1;
                        continue;
                    }
                }
                if (_grid[tx, ty] is not null) continue;
                var list = _store.Candidates(slot.Tag, key);
                if (list.Count == 0)
                {
                    if (slot.Tag == "missiontile")
                        throw new NotSupportedException($"{room.Path}: slot ({col}, {row}) {key} tag '{slot.Tag}' has no tile (nested mission tiles are not ported here)");
                    // 0x141fef200: fall back to the extra room pool's tile store (+0x90).
                    var fallback = pool.TileStore.Candidates(slot.Tag, key);
                    if (fallback.Count == 0)
                        throw new InvalidOperationException(slot.Tag.Length > 0
                            ? $"Could not find matching feature tile at ({tx}, {ty}) with feature name '{slot.Tag}', While placing fill room {room.Path} @ ({x}, {y})"
                            : $"Could not find matching tile at ({tx}, {ty}) while placing fill room {room.Path} @ ({x}, {y})");
                    var (ftile, fto) = Weighted(fallback, (int)rng.Next((uint)fallback.Sum(c => c.Weight)));
                    _grid.Place(ftile, fto, tx, ty, (short)(slot.Height + height));
                    continue;
                }
                for (int tries = 0; ; tries++)
                {
                    if (tries > 4) throw new InvalidOperationException($"No tile could fit at ({tx}, {ty}) for the fill room here");
                    var (tile, to) = Weighted(list, (int)rng.Next((uint)list.Sum(c => c.Weight)));
                    var (tw, th) = Orientation.Size(to, tile.Width, tile.Height);
                    bool fits = true;
                    for (int v = 0; v < th && fits; v++)
                        for (int u = 0; u < tw && fits; u++)
                            fits = _grid.Inside(tx + u, ty + v) && _grid[tx + u, ty + v] is null;
                    if (!fits) continue;
                    _grid.Place(tile, to, tx, ty, (short)(slot.Height + height));
                    break;
                }
            }
        if (room.VertexGrounds.Length > 0)
            for (int v = 1; v < room.Height; v++)
                for (int u = 1; u < room.Width; u++)
                    if (room.VertexGrounds[(v - 1) * (room.Width - 1) + u - 1] is { } g)
                    {
                        var (dx, dy) = Orientation.MapVertex(o, u, v, room.Width, room.Height);
                        _grid.ForceGround(x + dx, y + dy, g);
                    }
        _grid.CheckGrounds = true;
        for (int v = 0; v <= h; v++)
            for (int u = 0; u <= w; u++)
                if (_grid.Corner(x + u, y + v).Ground is null) _grid.SetGround(x + u, y + v, ground);
        _grid.CheckGrounds = check;
    }

    /// <summary><c>0x1420f57c0</c>: the first room at a shared border position stores its slot; the sides it covers
    /// (all but the one outside it) and the accessible bit go to +0x5c, the side it lies on (not at a corner) to +0x5d.
    /// A second room's slot is merged into it (<c>0x1420f4b40</c>); the key's heights then start at 0 again, the
    /// lowest going to the slot's height.</summary>
    void Border(int x, int y, int bx, int by, int height, TileKey key, string tag, bool accessible, List<string>? descriptions)
    {
        byte flags = (byte)((accessible ? 1 : 0) | (bx != 2 ? 0x10 : 0) | (bx != 1 ? 8 : 0) | (by != 2 ? 2 : 0) | (by != 1 ? 4 : 0));
        if (_borders.TryGetValue((x, y), out var b))
        {
            b.Key = Merge(b, key, height, flags, x, y);
            int low = b.Key.Heights.Min();
            for (int i = 0; i < 4; i++) b.Key.Heights[i] -= (sbyte)low;
            b.Height += low;
            b.Flags |= flags;
        }
        else _borders[(x, y)] = b = new BorderSlot { Key = key.Clone(), Height = height, Flags = flags };
        if (tag.Length != 0 && !b.Tags.Contains(tag)) b.Tags.Add(tag);
        if (descriptions is { Count: > 0 }) b.Descriptions = b.Descriptions is null ? descriptions : [];
        b.Sides |= (byte)((bx, by) switch { (1, 0) => 0x10, (2, 0) => 8, (0, 1) => 2, (0, 2) => 4, _ => 0 });
    }

    /// <summary><c>0x1420fd470</c>: the shared border slots by (x, y). A slot without tags whose key is plain
    /// (<c>0x1420f52e0</c>) is left for the fill (<c>0x1420f5510</c>). Otherwise its footprint must be all free or all
    /// taken ("partial overlap"); all taken, the tile there merges into the key; all free, unless it lies on no side
    /// (+0x5d has all of 0x1e), the sides it covers but does not lie on are merged with the key without its edges
    /// (<c>0x1420f4b40</c>): each edge there meets no edge, which the EdgeCombination may turn into another or none
    /// (the temple's walkway + "" is none: a walkway along a room's shared column ends). Its tags are tried in
    /// <c>Next(total)</c> order, each weighted by its store total (1 without tiles), until one places
    /// (<c>0x1420fc8b0</c>); else a key that is not plain must place untagged ("Could not find matching overlap tile"),
    /// a plain one goes to the fill.</summary>
    void TiliseBorders()
    {
        foreach (var ((x, y), b) in _borders.OrderBy(e => e.Key.X).ThenBy(e => e.Key.Y))
        {
            var key = b.Key;
            if (b.Tags.Count == 0 && Plain(key))
            {
                PendingFill(x, y, key, b.Height, (b.Flags & 1) != 0);
                continue;
            }
            int taken = 0;
            for (int v = 0; v < key.Height; v++)
                for (int u = 0; u < key.Width; u++)
                    if (_grid.Inside(x + u, y + v) && _grid[x + u, y + v] is not null) taken++;
            if (taken != 0 && taken != key.Width * key.Height)
                throw new InvalidOperationException($"Failed to create overlap tile at ({x}, {y}) because of partial overlap");
            if (taken != 0)
            {
                // A tile already there (an earlier layout's room): its key, turned by its orientation, merges into the
                // slot's over the sides the slot's rooms leave (0x1e less the covered ones: 0x1c and 0x1a, 0x16 and 0xe
                // swap, else all), at its height offset; the key's heights start at 0 again.
                var e = _grid[x, y]!.Value;
                byte covered = (byte)(b.Flags & 0x1e);
                byte other = covered switch { 0x1c => 0x1a, 0x1a => 0x1c, 0x16 => 0x0e, 0x0e => 0x16, _ => 0x1e };
                b.Key = Merge(b, e.Tile.RotatedKey(e.Orientation), e.HeightOffset, other, x, y);
                int low = b.Key.Heights.Min();
                for (int i = 0; i < 4; i++) b.Key.Heights[i] -= (sbyte)low;
                b.Height += low;
                b.Flags |= other;
                key = b.Key;
            }
            else if ((b.Sides & 0x1e) != 0x1e)
            {
                byte own = (byte)(~b.Sides & b.Flags & 0x1e);
                var self = key.Clone();
                Array.Clear(self.Edges);
                b.Key = Merge(b, self, b.Height, own, x, y);
                key = b.Key;
            }
            var tags = b.Tags.Select(t => (Tag: t, Weight: Math.Max(1, _store.Candidates(t, key).Sum(c => c.Weight)))).ToList();
            bool placed = false;
            while (tags.Count != 0 && !placed)
            {
                int r = (int)rng.Next((uint)tags.Sum(t => t.Weight)), i = 0;
                while (i < tags.Count - 1 && r >= tags[i].Weight) r -= tags[i++].Weight;
                placed = PlaceOverlap(key, tags[i].Tag, x, y, b.Height);
                // A 1 × 1 slot placed with the tag "door" is a doorway position.
                if (placed && key.Width == 1 && key.Height == 1 && tags[i].Tag == "door") AddDoorway(x, y, 1, 1);
                if (!placed) tags.RemoveAt(i);
            }
            if (placed) continue;
            if (Plain(key))
            {
                PendingFill(x, y, key, b.Height, (b.Flags & 1) != 0);
                continue;
            }
            if (!PlaceOverlap(key, "", x, y, b.Height)) throw new InvalidOperationException($"Could not find matching overlap tile at ({x}, {y})");
            b.Flags |= 0x20;
            UntaggedDoorway(x, y, key);
        }
    }

    /// <summary><c>0x1420fd470</c> after an untagged shared tile: a 3 × 3 key with a doorway mark across a side
    /// (6 or 0x18) in its footprint is a large door slot; any other is a doorway when its position is marked across
    /// left and right (0x18) and the key is a passage from top to bottom (the same edge at top and bottom, none at the
    /// sides, grounds and heights mirrored left to right), or across top and bottom (6) and the key is one from left
    /// to right.</summary>
    void UntaggedDoorway(int x, int y, TileKey key)
    {
        if (key.Width == 3 && key.Height == 3)
        {
            for (int u = 0; u < 3; u++)
                for (int v = 0; v < 3; v++)
                    if (_doorMarks.TryGetValue((x + u, y + v), out var m) && ((m & 6) == 6 || (m & 0x18) == 0x18))
                    {
                        AddDoorway(x, y, 3, 3);
                        return;
                    }
            return;
        }
        if (!_doorMarks.TryGetValue((x, y), out var mark)) return;
        static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        var (e, g, h) = (key.Edges, key.Grounds, key.Heights);
        bool vertical = (mark & 0x18) == 0x18 && e[0] is not null && Same(e[0], e[2]) && e[1] is null && e[3] is null &&
            Same(g[0], g[3]) && Same(g[1], g[2]) && h[0] == h[3] && h[1] == h[2];
        bool horizontal = (mark & 6) == 6 && e[1] is not null && Same(e[1], e[3]) && e[2] is null && e[0] is null &&
            Same(g[1], g[0]) && Same(g[2], g[3]) && h[1] == h[0] && h[2] == h[3];
        if (!vertical && !horizontal) return;
        for (int v = 0; v < key.Height; v++)
            for (int u = 0; u < key.Width; u++)
                AddDoorway(x + u, y + v, 1, 1);
    }

    /// <summary><c>0x1420f42f0</c> (RoomOverlap): each exit of a placed room with a door type marks its doorway on the
    /// room's outer row or column: 3 entries about the exit's middle (unit / 2 into its unit), or 1 when the room or
    /// the unit is under 5 tiles.</summary>
    void MarkDoorways(DungeonPlacement p, int x0, int y0)
    {
        int step = _unit - _overlap, w = p.Width, h = p.Height;
        int tw = step * w + _overlap, th = step * h + _overlap;
        int across = tw < 5 || _unit < 5 ? 1 : 3, down = th < 5 || _unit < 5 ? 1 : 3;
        void Mark(int x, int y, byte side) => _doorMarks[(x, y)] = (byte)(_doorMarks.GetValueOrDefault((x, y)) | side);
        for (int i = 0; i < p.Exits.Length; i++)
        {
            if (p.Exits[i].Type is null) continue;
            if (i < w)
                for (int k = 0; k < across; k++) Mark(x0 + k + step * i - across / 2 + _unit / 2, y0, 4);
            else if (i - w < h)
                for (int k = 0; k < down; k++) Mark(x0 + tw - 1, y0 + k + step * (i - w) - down / 2 + _unit / 2, 0x10);
            else if (i - h - w < w)
                for (int k = 0; k < across; k++) Mark(x0 + k + step * (2 * w - i - 1 + h) - across / 2 + _unit / 2, y0 + th - 1, 2);
            else
                for (int k = 0; k < down; k++) Mark(x0, y0 + k + step * (2 * (h + w) - i - 1) - down / 2 + _unit / 2, 8);
        }
    }

    /// <summary><c>0x1420f4650</c> (no RoomOverlap, a DoorEdgeType): each exit of a placed room with a door type marks
    /// one entry on the room's outer row or column, at the middle of its unit (unit / 2 in), with the side it faces
    /// (0 top, 1 right, 2 bottom, 3 left); a later room's mark replaces an earlier one at the same entry. A set sorted
    /// by x · 0x10000 + y (tiler +0x78).</summary>
    void MarkDoorSides(DungeonPlacement p, int x0, int y0)
    {
        int step = _unit - _overlap, w = p.Width, h = p.Height;
        int tw = step * w + _overlap, th = step * h + _overlap;
        for (int i = 0; i < p.Exits.Length; i++)
        {
            if (p.Exits[i].Type is null) continue;
            if (i < w) _doorSides[((x0 + _unit / 2 + step * i) << 16) + y0] = 0;
            else if (i - w < h) _doorSides[((x0 + tw - 1) << 16) + y0 + _unit / 2 + step * (i - w)] = 1;
            else if (i - w - h < w) _doorSides[((x0 + tw - 1 - step * (i - w - h) - _unit / 2) << 16) + y0 + th - 1] = 2;
            else _doorSides[(x0 << 16) + y0 + th - 1 - step * (i - 2 * w - h) - _unit / 2] = 3;
        }
    }

    readonly SortedDictionary<int, int> _doorSides = [];
    static readonly (int X, int Y)[] SideStep = [(0, -1), (1, 0), (0, 1), (-1, 0)];

    /// <summary><c>0x1420fb690</c>: each marked entry, in order, whose neighbour on its side is marked facing back: when
    /// both can (<see cref="DoorEdgeTile"/> checking), the door edge goes on both, the marked one first.</summary>
    void DoorEdgeTiles(string door)
    {
        foreach (var (k, side) in _doorSides.ToList())
        {
            var (x, y) = (k >> 16, k & 0xffff);
            var (nx, ny) = (x + SideStep[side].X, y + SideStep[side].Y);
            int back = (side + 2) & 3;
            if (!_doorSides.TryGetValue((nx << 16) + ny, out int other) || other != back) continue;
            if (DoorEdgeTile(door, x, y, back, true) && DoorEdgeTile(door, nx, ny, side, true))
            {
                DoorEdgeTile(door, x, y, back, false);
                DoorEdgeTile(door, nx, ny, side, false);
            }
        }
    }

    /// <summary><c>0x1420fb8d0</c>: the tile at (x, y) (its key in its orientation; an empty entry with a pending fill
    /// record: a 1 × 1 key of that ground and height, points 3, no edges) takes the door edge on the side facing away
    /// from <paramref name="side"/> (point at the entry's middle), unless it has it already. A key without the door
    /// edge yet first tries it on <paramref name="side"/> too, a door through the tile, going on into the tile
    /// beyond (which must take it as well, unless the door edge can end, .et +0x48 flag 0x10). The "door" tiles with
    /// that key: <c>Next(total)</c> picks one when not <paramref name="check"/>ing (<c>0x1420fc1a0</c>: the footprint's
    /// vertices lose their ground, then the tile goes in at the entry's height).</summary>
    bool DoorEdgeTile(string door, int x, int y, int side, bool check)
    {
        int bs = (side + 2) & 3;
        if (!_grid.Inside(x, y)) return false;
        TileKey key;
        int ox = x, oy = y;
        short height = 0;
        if (_grid[x, y] is { } e)
        {
            key = e.Tile.RotatedKey(e.Orientation);
            (ox, oy) = (x - e.OffsetX, y - e.OffsetY);
            height = e.HeightOffset;
        }
        else
        {
            int r = _fillRecords.FindLastIndex(f => f.X == x && f.Y == y);
            if (r < 0) return false;
            var f = _fillRecords[r];
            key = new TileKey { Width = 1, Height = 1 };
            for (int i = 0; i < 4; i++) (key.Grounds[i], key.Heights[i], key.PointA[i], key.PointB[i]) = (f.Ground, (sbyte)f.Height, 3, 3);
        }
        bool Is(string? edge) => edge is not null && string.Equals(edge, door, StringComparison.OrdinalIgnoreCase);
        if (Is(key.Edges[bs])) return true;
        byte Point(int s, TileKey k) => (byte)(s switch
        {
            0 => 3 * (x - ox) + 1,
            1 => 3 * (y - oy) + 1,
            2 => 3 * (ox - x + k.Width) - 2,
            _ => 3 * (oy - y + k.Height) - 2,
        });
        var one = key.Clone();
        one.Edges[bs] = door;
        one.PointA[bs] = Point(bs, one);
        bool Place(List<(TileDef Tile, int Orientation, int Weight)> list)
        {
            if (check) return true;
            var (tile, orientation) = Weighted(list, (int)rng.Next((uint)list.Sum(c => c.Weight)));
            for (int v = 0; v <= key.Height; v++)
                for (int u = 0; u <= key.Width; u++)
                    if (_grid.InsideCorners(ox + u, oy + v))
                    {
                        ref var c = ref _grid.Corner(ox + u, oy + v);
                        c.Flags &= unchecked((byte)~1);
                        c.Ground = null;
                    }
            _grid.Place(tile, orientation, ox, oy, height);
            return true;
        }
        if (!key.Edges.Any(Is))
        {
            var two = one.Clone();
            two.Edges[side] = door;
            two.PointA[side] = Point(side, two);
            var list = _store.Candidates("door", two);
            if (list.Count != 0)
            {
                var (nx, ny) = (x + SideStep[side].X, y + SideStep[side].Y);
                if (side == 0) ny -= key.Height - 1;
                else if (side == 2) ny += key.Height - 1;
                else if (side == 3) nx -= key.Width - 1;
                else nx += key.Width - 1;
                if (DoorEdgeTile(door, nx, ny, side, check) || files.Edge(door)?.CanEnd == true) return Place(list);
            }
        }
        var single = _store.Candidates("door", one);
        return single.Count != 0 && Place(single);
    }

    /// <summary><c>0x1420f4880</c>: a 1 × 1 position joins the doorway of a neighbour (above, else below, else left,
    /// else right) or starts one; anything larger goes to the large door slots.</summary>
    void AddDoorway(int x, int y, int w, int h)
    {
        if (w != 1 || h != 1)
        {
            _bigDoors.Add((x, y));
            return;
        }
        int Of(int u, int v) => _grid.Inside(u, v) ? _doorwayOf[v * _grid.Width + u] : 0;
        int g = Of(x + 1, y);
        if (Of(x - 1, y) is var l and not 0) g = l;
        if (Of(x, y + 1) is var d and not 0) g = d;
        if (Of(x, y - 1) is var t and not 0) g = t;
        if (g == 0)
        {
            _doorways.Add([(x, y)]);
            g = _doorways.Count;
        }
        else _doorways[g - 1].Add((x, y));
        _doorwayOf[y * _grid.Width + x] = g;
    }

    /// <summary><c>0x1420fa910</c>: each doorway without a "door" tile yet gets one. It runs down (its first two
    /// positions share x, or every position is marked across left and right) or across; at its first lowest
    /// position, the tile there gives the key, and the door tiles with that key's edges give the sizes that fit
    /// ("No door found that fits"). <c>Next(count)</c>, then a shuffle; each size in turn, its key with that size
    /// (edge points left at none), until one has door tiles ("No matching door tile found"). A door one entry long
    /// goes to the position at the unit's middle when the unit is odd, else <c>Next(length − size + 1)</c> picks
    /// the offset; <c>Next(total)</c> the tile, placed at the height there.</summary>
    void DoorTiles()
    {
        foreach (var door in _doorways)
        {
            if (door.Any(q => _grid[q.X, q.Y] is { } t && t.Tile.Tag == "door")) continue;
            bool down = door.Count >= 2 && door[0].X == door[1].X ||
                door.All(q => _doorMarks.TryGetValue(q, out var m) && (m & 0x18) == 0x18);
            int first = 0;
            for (int i = 1; i < door.Count; i++)
                if ((down ? door[i].Y : door[i].X) < (down ? door[first].Y : door[first].X)) first = i;
            int width = down ? 1 : door.Count, height = down ? door.Count : 1;
            var (x0, y0) = door[first];
            if (_grid[x0, y0] is not { } at) continue;
            var key = at.Tile.RotatedKey(at.Orientation);
            var all = _store.Sizes("door", key.Edges);
            if (all.Count == 0) continue;
            var sizes = all.Where(s => s.W <= width && s.H <= height).ToList();
            if (sizes.Count == 0) throw new InvalidOperationException($"No door found that fits {width}x{height} at ({x0}, {y0})");
            rng.Next((uint)sizes.Count);
            rng.Shuffle(sizes);
            List<(TileDef Tile, int Orientation, int Weight)>? list = null;
            int sw = 0, sh = 0;
            foreach (var (w, h) in sizes)
            {
                var k = key.Clone();
                k.Width = (byte)w;
                k.Height = (byte)h;
                for (int i = 0; i < 4; i++)
                {
                    byte length = (byte)(3 * (i % 2 == 0 ? w : h));
                    if (k.PointA[i] == 3) k.PointA[i] = length;
                    k.PointB[i] = length;
                }
                list = _store.Candidates("door", k);
                (sw, sh) = (w, h);
                if (list.Count != 0) break;
            }
            if (list is null || list.Count == 0) throw new InvalidOperationException($"No matching door tile found in tile list at ({x0}, {y0})");
            int size = down ? sh : sw, offset = -1;
            if (size == 1 && (_unit & 1) != 0)
                for (int i = 0; i < door.Count && offset < 0; i++)
                    if ((down ? door[i].Y - _oy : door[i].X - _ox) % (_unit - _overlap) == _unit >> 1) offset = i;
            if (offset < 0) offset = (int)rng.Next((uint)(door.Count - size + 1));
            int px = x0 + (down ? 0 : offset), py = y0 + (down ? offset : 0);
            var (tile, orientation) = Weighted(list, (int)rng.Next((uint)list.Sum(c => c.Weight)));
            _grid.Place(tile, orientation, px, py, _grid[px, py]?.HeightOffset ?? 0);
        }
    }

    /// <summary><c>0x1420fb3e0</c>: each large door slot whose entry starts an untagged tile takes a door tile of that
    /// tile's key (<c>Next(total)</c>), placed over it.</summary>
    void BigDoorTiles()
    {
        foreach (var (x, y) in _bigDoors)
        {
            if (_grid[x, y] is not { IsOrigin: true } e || e.Tile.Tag.Length != 0) continue;
            var list = _store.Candidates("door", e.Tile.RotatedKey(e.Orientation));
            if (list.Count == 0) continue;
            var (tile, orientation) = Weighted(list, (int)rng.Next((uint)list.Sum(c => c.Weight)));
            _grid.Place(tile, orientation, x, y, e.HeightOffset, force: true);
        }
    }

    /// <summary><c>0x1420f5510</c>: the footprint's vertices without flag 2 take the height (and flag 2); each of its
    /// entries is recorded for the fill with the key's first corner ground, the room's accessible bit and the height.</summary>
    void PendingFill(int x, int y, TileKey key, int height, bool accessible = false)
    {
        for (int v = 0; v <= key.Height; v++)
            for (int u = 0; u <= key.Width; u++)
            {
                if (!_grid.InsideCorners(x + u, y + v)) continue;
                ref var c = ref _grid.Corner(x + u, y + v);
                if ((c.Flags & 2) != 0) continue;
                c.Height = (sbyte)height;
                c.Flags |= 2;
            }
        for (int v = 0; v < key.Height; v++)
            for (int u = 0; u < key.Width; u++)
                if (_grid.Inside(x + u, y + v)) _fillRecords.Add((x + u, y + v, key.Grounds[0], (short)height, accessible));
    }

    readonly List<(int X, int Y, string? Ground, short Height, bool Accessible)> _fillRecords = [];
    (int X0, int Y0, int X1, int Y1) _record;
    // Tiler +0x40 (0x1420ff6f0): placed tiles with an edge type of the FillTiles object's +0x140 list.
    readonly List<(int X, int Y, int Index)> _edgeRecords = [];
    List<EdgePoint> _edgePoints = [];
    readonly List<PlacedRoom> _fillRooms = [];
    // Extra feature rooms tilised into mission tiles (0x1420f5c10): their objects are placed (1_3_15's Blight
    // encounter spore yellowOrange2.ao); where the client puts them in the room list is not known (they make no draws).
    readonly List<PlacedRoom> _injectedRooms = [];

    /// <summary>A room placed for an extra room pool row: the row's id and descriptions (+0x29) go with it, apart from
    /// the node's descriptions, which the layout reads (AreaExits pairs the "link" rooms).</summary>
    internal static PlacedRoom Featured(PlacedRoom room, ExtraFeatureRow? row) =>
        row is null ? room : room with { Feature = row.Name, FeatureDescriptions = row.Descriptions };
    // Tiler +0xb0: view cells of wiggling room slots (0x1420f5c10) and tiles the listener saw (0x1420f7b30), a set
    // sorted by x · 0x10000 + y (0x142054ea0).
    readonly SortedDictionary<int, (int X, int Y)> _wiggleCells = [];

    void NoteWiggle(int x, int y) => _wiggleCells.TryAdd(x * 0x10000 + y, (x, y));

    /// <summary><c>0x1420f7b30</c>, the listener the dungeon tiler puts on its FillTiles placer (the shrines, edge fill,
    /// overlays and fill; view coordinates): a placed tile that wiggles has its view cell noted. Then, with heights and a
    /// graph top or bottom ground, every vertex of the tile without a ground takes the top ground at or above the
    /// layout's highest level, else the bottom ground at or below its lowest (the levels of <see cref="RoomGrounds"/>,
    /// listener +0x1c / +0x20). MapWorldsCourtyardOfWasting's fill rooms take the graph's deep_snow.gt this way.</summary>
    void Listen(TileDef tile, int o, int x, int y)
    {
        if (Wiggles(tile, 1)) NoteWiggle(x, y);
        var (top, bottom, _) = _graphGrounds;
        if (!_grid.HasHeights || (top is null && bottom is null)) return;
        var (w, h) = Orientation.Size(o, tile.Width, tile.Height);
        for (int v = 0; v <= h; v++)
            for (int u = 0; u <= w; u++)
            {
                int cx = x + u + _view.X0, cy = y + v + _view.Y0;
                if (!_grid.InsideCorners(cx, cy) || _grid.Corner(cx, cy).Ground is not null) continue;
                int at = _grid.Corner(cx, cy).Height;
                if (at >= _levels.High && top is not null) _grid.SetGround(cx, cy, top);
                else if (at <= _levels.Low && bottom is not null) _grid.SetGround(cx, cy, bottom);
            }
    }

    /// <summary><c>0x1420f4200</c>'s test: an untagged (tile data +0x10) square tile whose edges all have its size
    /// (.et +0x4b), at least one of them with a wiggle (+0x4d) of at least <paramref name="least"/>.</summary>
    bool Wiggles(TileDef tile, int least = 1) => tile.Tag.Length == 0 && Wiggles(tile.Key, least);

    bool Wiggles(TileKey key, int least)
    {
        if (key.Width != key.Height) return false;
        bool any = false;
        foreach (var e in key.Edges)
        {
            if (e is null) continue;
            var et = files.Edge(e);
            if (et is null || et.Size != key.Width) return false;
            if (et.Wiggle >= least) any = true;
        }
        return any;
    }

    static readonly int[] SideX = [0, 1, 0, -1], SideY = [-1, 0, 1, 0];

    /// <summary><c>0x140df7c90</c>: the edge point a cell's side takes, from its view position (side 1 and 2 as the
    /// neighbour's side 3 and 0, mirrored).</summary>
    static byte WigglePoint(int x, int y, int side, int size)
    {
        uint u;
        switch (side)
        {
            case 1:
                u = unchecked((uint)(y * 0x7bb + 0x31e9 + (x + size) * 0x337)) % 13;
                return (byte)((2 - u % 3) * size + (size >> 1));
            case 2:
                u = unchecked((uint)((y + size) * 0x7bb + x * 0x337)) % 13;
                return (byte)((2 - u % 3) * size + (size >> 1));
            default:
                u = unchecked((uint)(y * 0x7bb + side * 0x10a3 + x * 0x337)) % 13;
                return (byte)(u % 3 * size + (size >> 1));
        }
    }

    /// <summary><c>0x1420ff820</c>: the noted cells (<c>Next(count)</c>, shuffled) whose tile still wiggles at its
    /// origin are re-tiled with moved edge points. Each side in a shuffled order (<c>Next(4)</c>, shuffle) whose edge
    /// wiggles takes the point <see cref="WigglePoint"/> gives when that differs and the neighbour across it (one
    /// edge size on) wiggles too: when the TileSet has untagged tiles for the moved key and for the neighbour's key
    /// with the mirrored point (3 · size − p − 1), the move stays. With any move, the cell and then each such neighbour
    /// (sides 0 … 3) get a tile from their lists (<c>Next(total weight)</c>, placed forced at their old height,
    /// <c>0x1420020c0</c>).</summary>
    void Wiggle()
    {
        if (_wiggleCells.Count == 0) return;
        var (vx, vy, vx1, vy1) = _view;
        var cells = _wiggleCells.Values.ToList();
        _wiggleCells.Clear();
        rng.Next((uint)cells.Count);
        rng.Shuffle(cells);
        foreach (var (x, y) in cells)
        {
            if (_grid[x + vx, y + vy] is not { IsOrigin: true } at || !Wiggles(at.Tile)) continue;
            var key = at.Tile.Key.Rotate(at.Orientation);
            int[] sides = [0, 1, 2, 3];
            rng.Next(4u);
            rng.Shuffle(sides);
            List<(TileDef Tile, int Orientation, int Weight)>? mine = null;
            var near = new (int X, int Y, short Height, List<(TileDef Tile, int Orientation, int Weight)>? List)[4];
            foreach (int s in sides)
            {
                if (key.Edges[s] is not { } e || files.Edge(e) is not { Wiggle: not 0 } et) continue;
                int size = et.Size;
                byte p = WigglePoint(x, y, s, size);
                if (p == key.PointA[s]) continue;
                int nx = x + size * SideX[s], ny = y + size * SideY[s];
                near[s] = (nx, ny, 0, null);
                if ((uint)nx >= (uint)(vx1 - vx) || (uint)ny >= (uint)(vy1 - vy)) continue;
                var nb = _grid[nx + vx, ny + vy];
                near[s].Height = nb?.HeightOffset ?? 0;
                if (nb is not { IsOrigin: true } n || !Wiggles(n.Tile)) continue;
                byte old = key.PointA[s];
                key.PointA[s] = p;
                var list = _store.Candidates("", key);
                if (list.Count != 0)
                {
                    var nk = n.Tile.Key.Rotate(n.Orientation);
                    nk.PointA[(s + 2) & 3] = (byte)(3 * size - p - 1);
                    near[s].List = _store.Candidates("", nk);
                    if (near[s].List!.Count != 0)
                    {
                        mine = list;
                        continue;
                    }
                }
                key.PointA[s] = old;
            }
            if (mine is null) continue;
            void Put(List<(TileDef Tile, int Orientation, int Weight)> list, int px, int py, short height)
            {
                int r = (int)rng.Next((uint)list.Sum(c => c.Weight));
                var pick = list[^1];
                foreach (var c in list)
                {
                    if (r < c.Weight) { pick = c; break; }
                    r -= c.Weight;
                }
                _grid.Place(pick.Tile, pick.Orientation, px + vx, py + vy, height, force: true);
            }
            Put(mine, x, y, at.HeightOffset);
            foreach (var nb in near)
                if (nb.List is { Count: > 0 } l) Put(l, nb.X, nb.Y, nb.Height);
        }
    }

    /// <summary><c>0x141ff67d0</c> for the outer ground: the first fill tile of its ground, or of the default ones when the
    /// FillTiles do not name it (<c>0x141ff66d0</c>).</summary>
    internal static TileDef OuterTile(TerrainCache files, Dictionary<string, List<(int Weight, string Path, int Orientation)>> fills, GroundType ground)
    {
        if ((!fills.TryGetValue(ground.Name, out var list) && !fills.TryGetValue("default", out list)) || list.Count == 0)
            throw new InvalidOperationException("No fill tile found for outer fill ground type");
        return files.Tile(list[0].Path) ?? throw new FileNotFoundException(list[0].Path);
    }

    // A 3 × 3 tile on a view whose origin and size are all 1 mod 3 goes on a grid of 3 that starts one entry out.
    static int OuterAlign(TileDef tile, (int X0, int Y0, int X1, int Y1) view) =>
        tile.Width == 3 && tile.Height == 3 && view.X0 % 3 == 1 && view.Y0 % 3 == 1 && (view.X1 - view.X0) % 3 == 1 && (view.Y1 - view.Y0) % 3 == 1 ? 1 : 0;

    /// <summary><c>0x142024d40</c>'s test: inside the view (one entry more on each side on the grid of 3) on free entries.</summary>
    internal static bool OuterFits(TileGrid grid, TileDef tile, (int X0, int Y0, int X1, int Y1) view, int a, int x, int y)
    {
        int rx = x - view.X0, ry = y - view.Y0, tw = tile.Width, th = tile.Height, vw = view.X1 - view.X0, vh = view.Y1 - view.Y0;
        if (a == 0 ? rx < 0 || ry < 0 || rx + tw > vw || ry + th > vh : rx < -1 || ry < -1 || rx + tw > vw + 1 || ry + th > vh + 1)
            return false;
        for (int v = 0; v < th; v++)
            for (int u = 0; u < tw; u++)
                if (!grid.Inside(x + u, y + v) || grid[x + u, y + v] is not null) return false;
        return true;
    }

    /// <summary><c>0x1420243d0</c> up to the height fixing: the view's vertices with flag 1 get flag 2. Without
    /// <paramref name="fixHeights"/> (a tile graph's call, param_3 = 0, or an outer ground with .gt flag 1) every spot on
    /// the tile's grid where it fits takes the tile at orientation 0 (<c>0x142024d40</c>: the footprint's vertices take
    /// the plain height, master +0x153 taken as 0, and flag 2), no draw, and null comes back; else the grid's start
    /// (0, or 1 for a grid of 3 one entry out).</summary>
    internal static int? OuterGroundStart(TileGrid grid, TileDef tile, (int X0, int Y0, int X1, int Y1) view, bool fixHeights, int plainHeight = 0)
    {
        var (x0, y0, x1, y1) = view;
        int a = OuterAlign(tile, view), tw = tile.Width, th = tile.Height, vw = x1 - x0, vh = y1 - y0;
        for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++)
                if ((grid.Corner(x, y).Flags & 1) != 0) grid.Corner(x, y).Flags |= 2;
        if (fixHeights) return a;
        for (int y = y0 - a; y < y1 - vh % th; y++)
            for (int x = x0 - a; x < x1 - vw % tw; x++)
                if (OuterFits(grid, tile, view, a, x, y))
                {
                    for (int v = 0; v <= th; v++)
                        for (int u = 0; u <= tw; u++)
                        {
                            ref var c = ref grid.Corner(x + u, y + v);
                            c.Height = (sbyte)plainHeight;
                            c.Flags |= 2;
                        }
                    grid.Place(tile, 0, x, y, (short)plainHeight);
                }
        return null;
    }

    /// <summary><c>0x14204b780</c> → <c>0x1420243d0</c>: with the master's OuterGroundType, the vertices with a ground
    /// get flag 2, then the empty entries take that ground's first fill tile (<c>0x141ff67d0</c>; "any" orientation
    /// becomes 0), no draw. For a dungeon whose outer ground has no flag 1 (and master +0x161 clear, taken to be so)
    /// the heights are fixed: row by row, an empty entry with a written height at a corner takes the middle of its
    /// corners' heights (<c>0x142025480</c> / <c>0x142025180</c>), the others wait for the next round ("Could not fix
    /// heights in dungeon" when a round settles none); then, up to 15 times, every outer tile (also those the fill
    /// laid) whose corners' middle differs takes it (<c>0x1420255e0</c>, <c>0x141d86390</c>), until no tile moved by
    /// more than one level. Only 1 × 1 outer tiles are ported (<c>0x142024d40</c> also lays 3 × 3 ones on a grid of
    /// 3), the subgraph margins (master +0x170..+0x173) are taken as 0 and the plain height (master +0x153) as 0.</summary>
    void OuterGround(Dictionary<string, string> master, string masterPath)
    {
        if (!master.TryGetValue("OuterGroundType", out var gt)) return;
        // A master without FillTiles has no outer ground tiles (VampireManor's master_container.tsi).
        if (_fills.Count == 0) return;
        var ground = files.Ground(TerrainText.Resolve(masterPath, gt)) ?? throw new FileNotFoundException(gt);
        // The view is the subgraph's rectangle (0x142001f10): the layout inside the outer buffer, which 0x1420267f0 fills.
        var (x0, y0, x1, y1) = _view;
        var tile = OuterTile(files, _fills, ground);
        // 0x1420243d0 lines 178-190: OuterFillHeightOverride (master +0x161 / +0x153) disables height fixing and lays
        // empty outer entries at the override height instead.
        int overrideHeight = 0;
        bool hasHeightOverride = master.TryGetValue("OuterFillHeightOverride", out var heightOverrideText)
            && int.TryParse(heightOverrideText, out overrideHeight);
        if (OuterGroundStart(_grid, tile, _view, fixHeights: _fixHeights.Value && (ground.Flags & 1) == 0 && !hasHeightOverride, overrideHeight) is not { } a) return;
        int tw = tile.Width, th = tile.Height, vw = x1 - x0, vh = y1 - y0;
        bool Fits(int x, int y) => OuterFits(_grid, tile, _view, a, x, y);
        // 0x142025180: the written heights at the four corners of the tile covering the entry (1 × 1 when empty).
        int? Middle(int x, int y)
        {
            int ox = x, oy = y, w = 1, h = 1;
            if (_grid[x, y] is { } e)
            {
                (ox, oy) = (x - e.OffsetX, y - e.OffsetY);
                (w, h) = Orientation.Size(e.Orientation, e.Tile.Width, e.Tile.Height);
            }
            int lo = int.MaxValue, hi = int.MinValue;
            void CornerH(int vx, int vy)
            {
                if ((_grid.Corner(vx, vy).Flags & 2) != 0)
                {
                    int v = _grid.HeightAt(vx, vy);
                    if (v < lo) lo = v;
                    if (v > hi) hi = v;
                }
            }
            CornerH(ox, oy); CornerH(ox + w, oy); CornerH(ox, oy + h); CornerH(ox + w, oy + h);
            return lo == int.MaxValue ? null : hi - (hi - lo) / 2;
        }
        var outer = new List<(int X, int Y)>();
        var ready = new List<(int X, int Y, int H)>();
        var waiting = new List<(int X, int Y)>();
        // 0x142025480: only an entry on the tile's grid settles.
        void Settle((int X, int Y) c)
        {
            if ((c.X - x0 + a) % tw != 0 || (c.Y - y0 + a) % th != 0) return;
            if (Middle(c.X, c.Y) is { } m) ready.Add((c.X, c.Y, m));
            else waiting.Add(c);
        }
        // 0x142024d40: where the tile fits, the footprint's (w + 1) × (h + 1) vertices take the height (and flag 2),
        // then the tile goes in at it. The entry joins the outer tiles either way.
        void Lay()
        {
            foreach (var (x, y, h) in ready)
            {
                if (Fits(x, y))
                {
                    for (int v = 0; v <= th; v++)
                        for (int u = 0; u <= tw; u++)
                        {
                            ref var c = ref _grid.Corner(x + u, y + v);
                            c.Height = (sbyte)h;
                            c.Flags |= 2;
                        }
                    _grid.Place(tile, 0, x, y, (short)h);
                }
                outer.Add((x, y));
            }
            ready.Clear();
        }
        for (int y = y0 - a; y < y1; y++)
            for (int x = x0 - a; x < x1; x++)
            {
                if (!_grid.Inside(x, y)) continue;
                if (_grid[x, y] is not { } e) Settle((x, y));
                else if (e.Tile == tile) outer.Add((x, y));
            }
        while (waiting.Count != 0)
        {
            Lay();
            var before = waiting;
            waiting = [];
            foreach (var c in before) Settle(c);
            if (waiting.Count == before.Count) throw new InvalidOperationException("Could not fix heights in dungeon");
        }
        Lay();
        for (int round = 0; round < 15; round++)
        {
            bool settled = true;
            var moves = new List<(int X, int Y, int H)>();
            foreach (var (x, y) in outer)
            {
                int m = Middle(x, y) ?? 0, now = _grid[x, y]?.HeightOffset ?? 0;
                if (m == now) continue;
                moves.Add((x, y, m));
                if (Math.Abs(m - now) > 1) settled = false;
            }
            if (moves.Count == 0) break;
            foreach (var (x, y, h) in moves)
                if (_grid[x, y] is { IsOrigin: true }) _grid.SetHeight(x, y, (short)h);
            if (settled) break;
        }
    }

    /// <summary>The graph's grounds (+0xa0 top, +0xa8 bottom, +0xb0 default), the tiler's +0x30 / +0x28 / +0x20.</summary>
    (string? Top, string? Bottom, string? Default) _graphGrounds;
    // The layout's highest and lowest vertex heights (0x142002f50 / 0x142003020), as RoomGrounds found them.
    (int High, int Low) _levels = (int.MaxValue, int.MinValue);

    /// <summary>Room data +0xa (<c>0x141ffb6c0</c>, which clears it first): a fill room (+9,
    /// <see cref="DungeonRoomSet.IsFill"/>) whose slots' four key grounds are all in the room ground's class (none or .gt
    /// flag 4, or neither). The "special" rooms of 1_3_9 (dockarm_end_special*.arm) do not have it.</summary>
    bool OwnGround(DungeonRoom room)
    {
        if (!DungeonRoomSet.IsFill(room) || room.Def is not { } def) return false;
        bool Open(string? g) => g is null || ((files.Ground(g)?.Flags ?? 0) & 4) != 0;
        bool open = Open(def.Key.Grounds[0]);
        foreach (var slot in def.Slots)
            if (slot is { Kind: not 'n', Key: { } key } && key.Grounds.Any(g => Open(g) != open)) return false;
        return true;
    }

    /// <summary><c>0x1420f7710</c> per room, after the room vertex grounds: every vertex of the room (with RoomOverlap,
    /// not its left or top column when the room is not at the map's left or top, nor its right or bottom column when
    /// its cell is not the map's last) without a ground takes the graph's default ground; the top ground instead when
    /// its height is the highest of the layout (<c>0x142002f50</c>), else the bottom ground when the lowest
    /// (<c>0x142003020</c>), unless the default is impassable_ground.gt. Written without the ground checks
    /// (<c>0x141d88cd0</c> with map +0x10 clear). A room with room data +0xa (<see cref="OwnGround"/>) gives its own
    /// ground (+0x13a) in place of the default. Not ported: the master's level overrides +0x146 / +0x144.</summary>
    void RoomGrounds(DungeonMap map, int step)
    {
        const string impassable = "Metadata/Terrain/impassable_ground.gt";
        int x1 = _ox + step * map.Width + map.Overlap, y1 = _oy + step * map.Height + map.Overlap;
        int hi = int.MinValue, lo = int.MaxValue;
        for (int y = _oy; y <= y1; y++)
            for (int x = _ox; x <= x1; x++)
            {
                int h = _grid.InsideCorners(x, y) ? _grid.Corner(x, y).Height : 0;
                hi = Math.Max(hi, h);
                lo = Math.Min(lo, h);
            }
        _levels = (hi, lo);
        bool check = _grid.CheckGrounds;
        _grid.CheckGrounds = false;
        var (top, bottom, fallback) = _graphGrounds;
        foreach (var p in map.Rooms)
        {
            if (p.Room?.Def is not { } def) continue;
            var (w, h) = Orientation.Size(p.Orientation, def.Width, def.Height);
            int x0 = 0, y0 = 0, xn = w + 1, yn = h + 1;
            if (map.Overlap != 0)
            {
                x0 = p.X != 0 ? 1 : 0;
                y0 = p.Y != 0 ? 1 : 0;
                xn -= p.X < map.Width - 1 ? 1 : 0;
                yn -= p.Y < map.Height - 1 ? 1 : 0;
            }
            int ox = _ox + step * p.X, oy = _oy + step * p.Y;
            // Room data +0xa with a ground at +0x13a (the key's first corner): the room's own ground in place of the default.
            string? own = OwnGround(p.Room) && def.Key.Grounds[0] is { } rg ? rg : fallback;
            for (int v = y0; v < yn; v++)
                for (int u = x0; u < xn; u++)
                {
                    int x = ox + u, y = oy + v;
                    if (!_grid.InsideCorners(x, y)) continue;
                    ref var c = ref _grid.Corner(x, y);
                    if ((c.Flags & 1) != 0 && c.Ground is not null) continue;
                    string? g = own;
                    if (!string.Equals(g, impassable, StringComparison.OrdinalIgnoreCase))
                    {
                        if (top is not null && c.Height == hi) g = top;
                        else if (bottom is not null && c.Height == lo) g = bottom;
                    }
                    _grid.SetGround(x, y, g);
                }
        }
        _grid.CheckGrounds = check;
    }

    /// <summary><c>0x1420f9d80</c>'s fill: after the shrines (<c>0x1420f8c40</c>), the records sorted by (x, y)
    /// (<c>0x142133e20</c>); each still-empty one is filled (<c>0x1420fa6e0</c> → <c>0x141ff2190</c>) for its ground, or,
    /// without one, its top-left vertex's ground when that vertex has flag 1. The fill's view is the tiler's, so a tile
    /// reaching more than one entry into the outer buffer does not fit. All of it only with FillTiles (master +0x218).
    /// Between the shrines and the fill the recorded edge tiles get their open sides filled (<c>0x141ff5540</c>,
    /// <see cref="GroundStages.EdgePoints"/>); then the first overlay pass (<c>0x142004a90</c> on the tiler's view with the
    /// layout's rooms and the shrines, <c>0x1420059f0</c> with bit 1), and after the fill the second (bit 2). Returns the
    /// overlays' rooms. Before the shrines the pool's unique rooms (<c>0x1420f7e90</c>); not ported after them:
    /// <c>0x1420f9a00</c> (pre-unique rooms).</summary>
    List<PlacedRoom> FillRecords(Dictionary<string, string> master, string masterPath, List<PlacedRoom> layoutRooms, bool primary)
    {
        if (!master.TryGetValue("FillTiles", out var gft)) return [];
        var (vx, vy, vx1, vy1) = _view;
        var fill = new Fill(files, rng, _grid, vx, vy, vx1 - vx, vy1 - vy, _store,
            files.FillTiles(TerrainText.Resolve(masterPath, gft)), _fillRooms, notes) { TilePlaced = Listen, PoolStore = pool.TileStore };
        UniqueRooms(master, masterPath, fill, primary);
        Shrines(master, masterPath, fill);
        if (_edgeRecords.Count != 0)
            new GroundStages(_grid, vx, vy, vx1 - vx, vy1 - vy, files).EdgePoints(
                [.. _edgeRecords.Select(r => (r.X - vx, r.Y - vy, r.Index))], _edgePoints, fill.FillSide);
        // Map +0x10 (ground checks) is off from the overlays to the second overlay pass.
        bool check = _grid.CheckGrounds;
        _grid.CheckGrounds = false;
        var passes = master.TryGetValue("Overlays", out var toy) ? files.OverlayPasses(TerrainText.Resolve(masterPath, toy)) : [];
        var tiler = new RoomTiler(rng, _grid, _record.X0, _record.Y0, _store)
        {
            TilePlaced = (tile, o, x, y) => Listen(tile, o, x + _record.X0 - vx, y + _record.Y0 - vy),
            PoolStore = pool.TileStore,
        };
        // The overlays' view is the whole record, its margins included (0x1420f9d80 +8 → 0x142004a90; ExpeditionCemetery's
        // GraveWater overlay reaches into the outer buffer's margin).
        var overlays = passes.Count == 0 ? null : new Overlays(files, rng, notes, _grid, _record.X0, _record.Y0, _record.X1 - _record.X0, _record.Y1 - _record.Y0, tiler,
            [.. layoutRooms, .. _fillRooms], int.Parse(master.GetValueOrDefault("RoomOverlap", "1")), pool.Placed, dungeon: true);
        // Both dungeon passes save the tiles under a room (0x1420059f0 param 3).
        if (overlays is not null) overlays.FillEntry = (x, y, g, open) => fill.FillEntry(x + _record.X0 - vx, y + _record.Y0 - vy, g, open);
        foreach (var pass in passes.Where(p => (p.Passes & 1) != 0)) overlays!.Run(pass, saveTiles: true);
        foreach (var (x, y, ground, height, accessible) in _fillRecords.OrderBy(r => r.X).ThenBy(r => r.Y))
        {
            if (_grid[x, y] is not null) continue;
            var g = ground ?? ((_grid.Corner(x, y).Flags & 1) != 0 ? _grid.Corner(x, y).Ground : null);
            fill.FillEntry(x - vx, y - vy, g, accessible, height);
        }
        foreach (var pass in passes.Where(p => (p.Passes & 2) != 0)) overlays!.Run(pass, saveTiles: true);
        _grid.CheckGrounds = check;
        return tiler.Rooms;
    }

    /// <summary><c>0x1420f7e90</c>: the extra room pool's rows the layout left (<c>DungeonLayout.Inject</c>). With
    /// "mission" rooms in the RoomSet (+0x130) and master +0x15a (MixedMissions, set by MapLookout and 12 other
    /// masters) clear, only the oversize rows (+0x61), and nothing at all without one. For the first subgraph
    /// (+0x92 = 0) or a telepad injector (+0x91 bit 1): the fill records shuffled in place (<c>Next(count)</c>, the shuffle), then <c>0x1420f80d0</c> twice:
    /// the second time without the distance test, and only while rows are left.</summary>
    void UniqueRooms(Dictionary<string, string> master, string masterPath, Fill fill, bool primary)
    {
        if (pool.Rows.Count == 0) return;
        bool missions = master.GetValueOrDefault("MixedMissions", "0") == "0" && RoomSetOf(master, masterPath).All.Any(r => r.Tag == "mission");
        if (missions && !pool.Rows.Any(r => r.Oversize)) return;
        if (!primary) return;
        rng.Next((uint)_fillRecords.Count);
        rng.Shuffle(_fillRecords);
        var placed = new List<(int X0, int Y0, int X1, int Y1)>();
        UniqueRound(fill, missions, false, placed);
        if (pool.Rows.Count != 0) UniqueRound(fill, missions, true, placed);
    }

    /// <summary><c>0x1420f80d0</c>: a copy of the rows, only the oversize ones when <paramref name="oversizeOnly"/>, else
    /// with the oversize ones moved to the front (an unstable partition); in order, a row that is not oversize goes only
    /// while the share (+0x144) lasts. Its only room, or its rooms shuffled (<c>Next(count)</c>, the shuffle) until one
    /// goes in (<see cref="PlaceUniqueRoom"/>).</summary>
    void UniqueRound(Fill fill, bool oversizeOnly, bool relaxed, List<(int X0, int Y0, int X1, int Y1)> placed)
    {
        var rows = oversizeOnly ? pool.Rows.Where(r => r.Oversize).ToList() : pool.Rows.ToList();
        if (!oversizeOnly)
            for (int i = 0, end = rows.Count; i != end; i++)
            {
                if (rows[i].Oversize) continue;
                do { if (--end == i) goto partitioned; } while (!rows[end].Oversize);
                (rows[i], rows[end]) = (rows[end], rows[i]);
            }
        partitioned:
        foreach (var row in rows)
        {
            if (!row.Oversize && pool.Share == 0) break;
            bool any = row.Orientations.Count == 0 || row.Orientations.Contains(8);
            if (row.Rooms.Count == 1)
            {
                PlaceUniqueRoom(fill, row, row.Rooms[0], any, relaxed, placed);
                continue;
            }
            var rooms = row.Rooms.ToList();
            rng.Next((uint)rooms.Count);
            rng.Shuffle(rooms);
            foreach (var path in rooms)
                if (PlaceUniqueRoom(fill, row, path, any, relaxed, placed)) break;
        }
    }

    /// <summary><c>0x1420f8510</c>: a room whose key has no edges and one ground on its corners turns by
    /// <c>Next(8)</c> (the row allows any) or one of the row's orientations (<c>Next(count)</c>), and goes on the first
    /// fill record that is accessible, whose ground and top-left vertex ground are none or flags 4 and 8, where it fits
    /// on empty entries inside the view and (first round) is more than 16 (squared rectangle distance,
    /// <c>0x1420f7db0</c>) from the rooms placed here. The vertices it covers with no ground or a flag-8 one take the
    /// record's ground when that is none or flag 8; tilised at the record's height with its ground (open); the row
    /// leaves the pool (counted).</summary>
    bool PlaceUniqueRoom(Fill fill, ExtraFeatureRow row, string path, bool any, bool relaxed, List<(int X0, int Y0, int X1, int Y1)> placed)
    {
        var room = files.Room(path) ?? throw new FileNotFoundException(path);
        if (room.Key.Edges.Any(e => e is not null) || room.Key.Grounds.Distinct().Count() != 1) return false;
        int o = any ? (int)rng.Next(8u) : row.Orientations[(int)rng.Next((uint)row.Orientations.Count)];
        var (w, h) = Orientation.Size(o, room.Width, room.Height);
        int Flags(string? g) => g is null ? 0 : files.Ground(g)?.Flags ?? 0;
        bool Open(string? g) => g is null || (Flags(g) & 0xc) == 0xc;
        bool Loose(string? g) => g is null || (Flags(g) & 8) != 0;
        var (vx, vy, vx1, vy1) = _view;
        static int Gap(int a0, int a1, int b0, int b1) => b1 <= a0 ? a0 - b1 : a1 <= b0 ? b0 - a1 : 0;
        foreach (var (x, y, ground, height, accessible) in _fillRecords)
        {
            if (!accessible || !Open(ground) || !Open(_grid.Corner(x, y).Ground)) continue;
            if (x >= vx1 || x + w > vx1 || y >= vy1 || y + h > vy1) continue;
            bool free = true;
            for (int v = 0; v < h && free; v++)
                for (int u = 0; u < w && free; u++)
                    if (_grid[x + u, y + v] is not null) free = false;
            if (!free) continue;
            if (!relaxed && placed.Any(p => { int dx = Gap(p.X0, p.X1, x, x + w), dy = Gap(p.Y0, p.Y1, y, y + h); return dx * dx + dy * dy <= 16; }))
                continue;
            for (int v = 0; v <= h; v++)
                for (int u = 0; u <= w; u++)
                    if (Loose(_grid.Corner(x + u, y + v).Ground) && Loose(ground)) _grid.SetGround(x + u, y + v, ground);
            notes.Add($"unique room {Path.GetFileName(room.Path)} ({row.Name}) o{o} at ({x}, {y})");
            fill.PlaceRoom(room, x - vx, y - vy, o, height, ground, true, row);
            pool.RoomPlaced(x, y, w, h, row);
            pool.Remove(row, true);
            placed.Add((x, y, x + w, y + h));
            return true;
        }
        return false;
    }

    /// <summary><c>0x1420f8c40</c>: with shrines rolled (pool +0x148), the RoomSet's "shrine" rooms (+0x118) whose unit
    /// size is not the layout's (the others are layout rooms, <c>DungeonLayout.ShrineRooms</c>): the fill records are
    /// shuffled in place (<c>Next(count)</c>, then the shuffle), then <c>0x1420f8f20</c> runs once keeping 17 entries
    /// (squared rectangle distance, <c>0x1420f7db0</c>) from the shrines placed here, and again without that while
    /// shrines are left.</summary>
    void Shrines(Dictionary<string, string> master, string masterPath, Fill fill)
    {
        int unit = int.Parse(master.GetValueOrDefault("RoomUnitSize", "1"));
        var rooms = RoomSetOf(master, masterPath).All
            .Where(r => r.Tag == "shrine" && r.Unit != unit && r.Def is not null).Select(r => r.Def!).ToList();
        if (rooms.Count == 0 || pool.Shrines == 0) return;
        rng.Next((uint)_fillRecords.Count);
        rng.Shuffle(_fillRecords);
        var placed = new List<(int X0, int Y0, int X1, int Y1)>();
        ShrineRound(rooms, placed, fill, false);
        if (pool.Shrines != 0) ShrineRound(rooms, placed, fill, true);
    }

    /// <summary><c>0x1420f8f20</c>: the records in order while shrines are left. One that is accessible, whose ground
    /// and top-left vertex ground are none or flags 4 and 8, offers every shrine room that fits there on empty entries
    /// with its corner grounds suiting the vertices (<c>0x142002260</c> / <c>0x141d88c00</c>), and in the first round not
    /// within 17 of a placed shrine: a square one any way (0xff), another as it is (0x55) and turned (0xaa, its key
    /// turned once). <c>Next(count)</c>, the orientation <c>Next(840)</c> from its mask; tilised at the record's height
    /// with its ground (open), a shrine placed (<c>0x141d8f030</c>).</summary>
    void ShrineRound(List<RoomDef> rooms, List<(int X0, int Y0, int X1, int Y1)> placed, Fill fill, bool relaxed)
    {
        int Flags(string? g) => g is null ? 0 : files.Ground(g)?.Flags ?? 0;
        bool Open(string? g) => g is null || (Flags(g) & 0xc) == 0xc;
        bool Suits(int x, int y, string? g)
        {
            ref var c = ref _grid.Corner(x, y);
            if ((c.Flags & 1) == 0 || g == c.Ground) return true;
            return (g is null || (Flags(g) & 8) != 0) && (c.Ground is null || (Flags(c.Ground) & 8) != 0);
        }
        bool Corners(int x, int y, TileKey k) => Suits(x, y, k.Grounds[0]) && Suits(x + k.Width, y, k.Grounds[1]) &&
            Suits(x + k.Width, y + k.Height, k.Grounds[2]) && Suits(x, y + k.Height, k.Grounds[3]);
        bool Free(int x, int y, int w, int h)
        {
            if (x >= _grid.Width || x + w > _grid.Width || y >= _grid.Height || y + h > _grid.Height) return false;
            for (int v = 0; v < h; v++)
                for (int u = 0; u < w; u++)
                    if (_grid[x + u, y + v] is not null) return false;
            return true;
        }
        static int Gap(int a0, int a1, int b0, int b1) => b1 <= a0 ? a0 - b1 : a1 <= b0 ? b0 - a1 : 0;
        bool Near(int x, int y, int w, int h) => !relaxed &&
            placed.Any(p => { int dx = Gap(p.X0, p.X1, x, x + w), dy = Gap(p.Y0, p.Y1, y, y + h); return dx * dx + dy * dy < 17; });
        for (int i = 0; i < _fillRecords.Count && pool.Shrines != 0; i++)
        {
            var (x, y, ground, height, accessible) = _fillRecords[i];
            if (!accessible || !Open(ground) || !Open(_grid.Corner(x, y).Ground)) continue;
            var fitting = new List<(RoomDef Room, byte Mask)>();
            foreach (var room in rooms)
            {
                int w = room.Width, h = room.Height;
                if (w == h)
                {
                    if (Free(x, y, w, h) && Corners(x, y, room.Key) && !Near(x, y, w, h)) fitting.Add((room, 0xff));
                    continue;
                }
                byte mask = 0;
                if (Free(x, y, w, h) && Corners(x, y, room.Key) && !Near(x, y, w, h)) mask = 0x55;
                var turned = room.RotatedKey(1);
                if (Free(x, y, turned.Width, turned.Height) && Corners(x, y, turned) && !Near(x, y, turned.Width, turned.Height)) mask |= 0xaa;
                if (mask != 0) fitting.Add((room, mask));
            }
            if (fitting.Count == 0) continue;
            var pick = fitting[(int)rng.Next((uint)fitting.Count)];
            int o = LevelRandom.OrientationFromMask(pick.Mask, rng.Next(840u));
            var (pw, ph) = Orientation.Size(o, pick.Room.Width, pick.Room.Height);
            placed.Add((x, y, x + pw, y + ph));
            pool.ShrinePlaced(x, y, pw, ph);
            notes.Add($"shrine {Path.GetFileName(pick.Room.Path)} o{o} at ({x}, {y})");
            fill.PlaceRoom(pick.Room, x - _view.X0, y - _view.Y0, o, height, ground, true);
        }
    }

    /// <summary><c>0x1420f52e0</c>: no edges, every corner the first corner's ground (grounds left out of keys count as
    /// none), and a height only on a corner whose ground has no flag 1.</summary>
    bool Plain(TileKey key)
    {
        string? G(int i) => key.Grounds[i] is { } g && files.Ground(g) is { IgnoredInKeys: true } ? null : key.Grounds[i];
        for (int i = 0; i < 4; i++)
        {
            if (key.Heights[i] != 0 && (key.Grounds[i] is null || ((files.Ground(key.Grounds[i])?.Flags ?? 0) & 1) != 0)) return false;
            if (key.Edges[i] is not null) return false;
            if (i != 0 && !string.Equals(G(i), G(0), StringComparison.OrdinalIgnoreCase)) return false;
        }
        return true;
    }

    /// <summary><c>0x1420fc8b0</c>: the tiles of the key and tag, <c>Next(total weight)</c>, placed at the slot's height
    /// and then set to it (<c>0x141d86390</c>, vertices included). Without a direct match, in order until one is found:
    /// the movable sides' points go to the middle one side at a time (<c>0x1420fd2c0</c>; a side is movable when its
    /// edge is not virtual (.et flag 4) nor N2 (flag 8), its point is not the middle (3 × length / 2) and the slot
    /// beyond it, at y − size, x + w, y + h or x − size (.et +0x4b), is a shared border slot (master +0x162 taken as
    /// clear)); then, when the key has a height, from the key again: one corner whose ground lacks flag 1 at a time at
    /// height 0 (<c>0x1420fd3b0</c>), the points again, both again; all those corners at 0, the points again; and when
    /// the other corners have one height, all at 0 with that height added to the tile's. A tile placed with moved
    /// points (or for a neighbour) is forced; then the neighbours across the moved sides take the middle point too
    /// (<c>0x1420fc420</c>). <paramref name="adjacent"/> is that call's flag: no point moves, no neighbours.
    /// Then the edge-type records (<c>0x1420ff6f0</c>). Not ported: the descriptions' objects (<c>0x141d875a0</c>).</summary>
    bool PlaceOverlap(TileKey key, string tag, int x, int y, int height, bool adjacent = false)
    {
        var work = key.Clone();
        var moved = new List<int>();
        var found = _store.Candidates(tag, work);
        if (found.Count == 0)
        {
            byte[] middle = [(byte)(key.Width * 3 >> 1), (byte)(key.Height * 3 >> 1)];
            var movable = new List<int>();
            for (int i = 0; i < 4; i++)
            {
                if (files.Edge(key.Edges[i]) is not { } et || et.Virtual || et.N2 || key.PointA[i] == middle[i & 1]) continue;
                var (nx, ny) = Beyond(key, i, x, y, et.Size);
                if ((nx, ny) == (x, y) || !_borders.ContainsKey((nx, ny))) continue;
                movable.Add(i);
            }
            bool canMove = movable.Count != 0 && !adjacent;
            bool Flag1(string? g) => g is null || ((files.Ground(g)?.Flags ?? 0) & 1) != 0;
            bool MovePoints()
            {
                foreach (int i in movable)
                {
                    work.PointA[i] = middle[i & 1];
                    moved.Add(i);
                    if ((found = _store.Candidates(tag, work)).Count != 0) return true;
                }
                return false;
            }
            bool FlattenOne()
            {
                for (int c = 0; c < 4; c++)
                {
                    if (Flag1(work.Grounds[c])) continue;
                    var old = work.Heights[c];
                    work.Heights[c] = 0;
                    if ((found = _store.Candidates(tag, work)).Count != 0) return true;
                    work.Heights[c] = old;
                }
                return false;
            }
            if (canMove) MovePoints();
            if (found.Count == 0 && key.Heights.Any(h => h != 0))
            {
                work = key.Clone();
                moved.Clear();
                bool ok = FlattenOne();
                if (!ok && canMove)
                {
                    ok = MovePoints() || FlattenOne();
                    if (!ok)
                    {
                        work = key.Clone();
                        moved.Clear();
                    }
                }
                if (!ok)
                {
                    var heights = new SortedSet<sbyte>();
                    for (int c = 0; c < 4; c++)
                        if (Flag1(work.Grounds[c])) heights.Add(work.Heights[c]);
                        else work.Heights[c] = 0;
                    found = _store.Candidates(tag, work);
                    if (found.Count == 0 && canMove) MovePoints();
                    if (found.Count == 0 && heights.Count == 1)
                    {
                        Array.Clear(work.Heights);
                        height += heights.Min;
                        found = _store.Candidates(tag, work);
                    }
                }
            }
            if (found.Count == 0) return false;
        }
        var (tile, orientation) = Weighted(found, (int)rng.Next((uint)found.Sum(c => c.Weight)));
        _grid.Place(tile, orientation, x, y, (short)height, force: moved.Count != 0 || adjacent);
        _grid.SetHeight(x, y, (short)height);
        if (!adjacent)
        {
            Adjacent(work, x, y, moved);
            RecordEdgeTypes(key, x, y);
        }
        return true;
    }

    /// <summary>The slot beyond side i of a key at (x, y) (<c>0x1420fc8b0</c>, <c>0x1420fc420</c>): above and to the
    /// left by the edge's size, to the right and below by the key's.</summary>
    static (int X, int Y) Beyond(TileKey key, int side, int x, int y, int size) => side switch
    {
        0 => (x, y - size),
        1 => (x + key.Width, y),
        2 => (x, y + key.Height),
        _ => (x - size, y),
    };

    /// <summary><c>0x1420fc420</c>: for each side whose point moved, the slot beyond it: a shared border slot not
    /// placed untagged (flag 0x20) takes the middle point on its facing side when that side has the same edge and
    /// length; else a placed tile there whose turned key has them and another point is placed again with the middle
    /// point (grounds left out of keys dropped, its tag, its height, forced, <see cref="PlaceOverlap"/> with the flag),
    /// or "Could not find matching adjacent tile".</summary>
    void Adjacent(TileKey key, int x, int y, List<int> moved)
    {
        foreach (int i in moved)
        {
            if (key.Edges[i] is not { } edge) continue;
            var (nx, ny) = Beyond(key, i, x, y, files.Edge(edge)?.Size ?? 0);
            if (!_grid.Inside(nx, ny)) continue;
            int facing = (i + 2) & 3, length = (i & 1) == 0 ? key.Width : key.Height;
            byte middle = (byte)(length * 3 >> 1);
            bool Same(TileKey k) => ((facing & 1) == 0 ? k.Width : k.Height) == length &&
                string.Equals(k.Edges[facing], edge, StringComparison.OrdinalIgnoreCase);
            if (_borders.TryGetValue((nx, ny), out var b) && (b.Flags & 0x20) == 0)
            {
                if (Same(b.Key)) b.Key.PointA[facing] = middle;
                continue;
            }
            if (_grid[nx, ny] is not { } e) continue;
            var turned = e.Tile.Key.Rotate(e.Orientation);
            if (!Same(turned) || turned.PointA[facing] == middle) continue;
            for (int c = 0; c < 4; c++)
                if (files.Ground(turned.Grounds[c]) is { IgnoredInKeys: true }) turned.Grounds[c] = null;
            turned.PointA[facing] = middle;
            if (!PlaceOverlap(turned, e.Tile.Tag, nx, ny, e.HeightOffset, adjacent: true))
                throw new InvalidOperationException($"Could not find matching adjacent tile at ({nx}, {ny})");
        }
    }

    /// <summary><c>0x1420f4b40</c>: the stored key with the new slot's parts where the new room covers them. A corner
    /// both of whose sides it covers (<c>0x1420f4d60</c>; masks top left 8|4, top right 0x10|4, bottom right 0x10|2,
    /// bottom left 8|2) takes its ground (none for a ground left out of keys) and its height, relative to the stored
    /// slot's. A side it covers (<c>0x1420f5200</c>; top 4, right 0x10, bottom 2, left 8) takes its edge and points, or,
    /// when the stored slot covers it too, the two edges combined (<c>0x1420f4e80</c>) and the side is marked shared.
    /// Points stay in order.</summary>
    TileKey Merge(BorderSlot b, TileKey key, int height, byte flags, int x, int y)
    {
        var old = b.Key;
        if (key.Width != old.Width || key.Height != old.Height)
            throw new InvalidOperationException($"Cannot combine tile keys of different sizes at ({x}, {y})");
        var k = old.Clone();
        ReadOnlySpan<byte> corners = [0xc, 0x14, 0x12, 0xa], sides = [4, 0x10, 2, 8];
        for (int i = 0; i < 4; i++)
        {
            if ((flags & corners[i]) != corners[i]) continue;
            var g = key.Grounds[i];
            k.Grounds[i] = g is null || files.Ground(g) is { IgnoredInKeys: true } ? null : g;
            k.Heights[i] = (sbyte)(key.Heights[i] - b.Height + height);
        }
        for (int i = 0; i < 4; i++)
        {
            if ((flags & sides[i]) == 0) continue;
            if ((b.Flags & sides[i]) == 0)
            {
                k.PointA[i] = key.PointA[i];
                k.PointB[i] = key.PointB[i];
                k.Edges[i] = key.Edges[i];
            }
            else
            {
                CombineSide(old, key, k, i);
                b.Sides |= sides[i];
            }
            if (k.PointB[i] < k.PointA[i]) (k.PointA[i], k.PointB[i]) = (k.PointB[i], k.PointA[i]);
        }
        return k;
    }

    /// <summary><c>0x1420f4e80</c>: two edges on one side become the master's EdgeCombination's (.ecf) combination for
    /// the height step along the side (<c>0x142100180</c>): one edge alone stays, two without a combination give none.
    /// No edge: points at the side's length (3 per tile); one: its points; two: each point where both agree, else the
    /// middle.</summary>
    void CombineSide(TileKey old, TileKey key, TileKey k, int i)
    {
        string? a = old.Edges[i], b = key.Edges[i];
        if (a is null && b is null) return;
        string? r;
        if (_combiner is null)
        {
            if (a is not null && b is not null) throw new InvalidOperationException("No EdgeTypeCombiner (.ecf) specified");
            r = a ?? b;
        }
        else r = _combiner.Combine(a, b, Math.Abs(k.Heights[i] - k.Heights[(i + 1) & 3]));
        byte length = (byte)(((i & 1) == 0 ? k.Width : k.Height) * 3);
        k.Edges[i] = r;
        if (r is null) k.PointA[i] = k.PointB[i] = length;
        else if (a is null) (k.PointA[i], k.PointB[i]) = (key.PointA[i], key.PointB[i]);
        else if (b is null) (k.PointA[i], k.PointB[i]) = (old.PointA[i], old.PointB[i]);
        else
        {
            k.PointA[i] = key.PointA[i] == old.PointA[i] ? key.PointA[i] : (byte)(length >> 1);
            k.PointB[i] = key.PointB[i] == old.PointB[i] ? key.PointB[i] : (byte)(length >> 1);
        }
    }

    /// <summary>The grid position of a room slot's tile: the turned footprint's top-left corner.</summary>
    static (int X, int Y) SlotOrigin(int code, int col, int row, int w, int h, int roomW, int roomH)
    {
        var (x0, y0) = Orientation.Map(code, col, row, roomW, roomH);
        if (w == 1 && h == 1) return (x0, y0);
        var (x1, y1) = Orientation.Map(code, col + w - 1, row, roomW, roomH);
        var (x2, y2) = Orientation.Map(code, col, row + h - 1, roomW, roomH);
        var (x3, y3) = Orientation.Map(code, col + w - 1, row + h - 1, roomW, roomH);
        return (Math.Min(Math.Min(x0, x1), Math.Min(x2, x3)), Math.Min(Math.Min(y0, y1), Math.Min(y2, y3)));
    }

    static int TotalWeight(List<(TileDef Tile, int Orientation, int Weight)> list)
    {
        int sum = 0;
        for (int i = 0; i < list.Count; i++) sum += list[i].Weight;
        return sum;
    }

    static (TileDef Tile, int Orientation) Weighted(List<(TileDef Tile, int Orientation, int Weight)> list, int r)
    {
        foreach (var c in list)
        {
            if (r < c.Weight) return (c.Tile, c.Orientation);
            r -= c.Weight;
        }
        return (list[^1].Tile, list[^1].Orientation);
    }

}

/// <summary>The tiles of a master's TileSet, indexed the way <c>0x141d84c20</c> files them: for each tile in list
/// order and each orientation 0..7, under (tag, key turned by the orientation).</summary>
sealed class TileStore
{
    readonly Dictionary<(string Tag, CompactTileKey Key), List<(TileDef Tile, int Orientation, int Weight)>> _byKey = [];
    readonly HashSet<string> _tags = new(StringComparer.Ordinal);
    readonly HashSet<(string Tag, string? Top, string? Right, string? Bottom, string? Left)> _edges = [];
    readonly Dictionary<(string Tag, string? Top, string? Right, string? Bottom, string? Left), List<(int W, int H)>> _sizes = [];
    readonly Dictionary<(string? Top, string? Right, string? Bottom, string? Left, int W, int H), List<(TileDef Tile, int Orientation, int Weight)>> _bySize = [];

    readonly TerrainCache _files;

    /// <summary>The TileSet's post-unique tiles (tag "postunique", +0x80): not filed, placed by <c>0x142045530</c>
    /// with their orientation mask.</summary>
    public readonly List<(TileDef Tile, int Mask)> PostUnique = [];

    public TileStore(TerrainCache files) => _files = files;

    public TileStore(TerrainCache files, IEnumerable<(int Weight, string Path, int Mask)> tiles)
    {
        _files = files;
        Add(tiles);
    }

    public void Add(IEnumerable<(int Weight, string Path, int Mask)> tiles)
    {
        foreach (var (weight, path, lineMask) in tiles) Add(weight, path, lineMask);
    }

    /// <summary><c>0x141d84c20</c>: adds one tile with its weight and line orientation mask (kept to the tile's own
    /// restriction mask, tile data +0x171), appended without deduplication.</summary>
    public void Add(int weight, string path, int lineMask)
    {
        if (_files.Tile(path) is not { } tile) return;
        // 0x141d84c20: the line's orientations, kept to the tile's own restriction mask (tile data +0x171).
        int mask = tile.AllowedOrientations(lineMask);
        if (tile.Tag == "postunique")
        {
            PostUnique.Add((tile, mask));
            return;
        }
        if ((mask & 0xff) == 0) return;
        _tags.Add(tile.Tag);
        for (int o = 0; o < 8; o++)
        {
            if ((mask & 1 << o) == 0) continue;
            var rotated = tile.RotatedKey(o);
            var key = (tile.Tag, CompactTileKey.From(rotated));
            if (!_byKey.TryGetValue(key, out var list)) _byKey[key] = list = [];
            list.Add((tile, o, weight));
            var k = rotated.Edges;
            _edges.Add((tile.Tag, k[0], k[1], k[2], k[3]));
            var sizes = _sizes.TryGetValue((tile.Tag, k[0], k[1], k[2], k[3]), out var sl) ? sl : _sizes[(tile.Tag, k[0], k[1], k[2], k[3])] = [];
            var size = ((int)rotated.Width, (int)rotated.Height);
            // 0x141d8fcb0: a set kept sorted by (w, h).
            if (!sizes.Contains(size))
            {
                int at = sizes.FindIndex(z => z.Item1 > size.Item1 || (z.Item1 == size.Item1 && z.Item2 > size.Item2));
                sizes.Insert(at < 0 ? sizes.Count : at, size);
            }
            var bySize = (k[0], k[1], k[2], k[3], size.Item1, size.Item2);
            if (!_bySize.TryGetValue(bySize, out var bl)) _bySize[bySize] = bl = [];
            bl.Add((tile, o, weight));
        }
    }

    /// <summary><c>0x141d85600</c>: the tiles (with their orientation) whose key is this one, its grounds left out of
    /// keys dropped first (<c>0x141d84a50</c>). With none, the corners whose ground has no flag 1 lose their height
    /// and the lookup repeats.</summary>
    public List<(TileDef Tile, int Orientation, int Weight)> Candidates(string tag, TileKey key)
    {
        if (!_tags.Contains(tag)) return [];
        var ck = CompactTileKey.ForLookup(key, _files);
        if (_byKey.TryGetValue((tag, ck), out var list) && list.Count != 0) return list;
        return ck.TryClearNonFlag1Heights(_files, out var cleared)
            && _byKey.TryGetValue((tag, cleared), out list) && list.Count != 0
            ? list : [];
    }

    /// <summary>Some tile has the tag (the tag map holds it).</summary>
    public bool HasTag(string tag) => _tags.Contains(tag);

    /// <summary><c>0x141d84850</c> found sizes: some tile of the tag has these edges (top, right, bottom, left) in some
    /// orientation.</summary>
    public bool HasEdges(string tag, string?[] edges) => _edges.Contains((tag, edges[0], edges[1], edges[2], edges[3]));

    /// <summary><c>0x141d84850</c>: the sizes of the tag's tiles (in any orientation) with these edges, sorted by (w, h).</summary>
    public IReadOnlyList<(int W, int H)> Sizes(string tag, string?[] edges) =>
        _sizes.TryGetValue((tag, edges[0], edges[1], edges[2], edges[3]), out var l) ? l : [];

    /// <summary><c>0x141d85910</c>: every tile of any tag, in each orientation, with these edges and this size.</summary>
    public List<(TileDef Tile, int Orientation, int Weight)>? ByEdgesAndSize(string?[] edges, int w, int h) =>
        _bySize.TryGetValue((edges[0], edges[1], edges[2], edges[3], w, h), out var l) ? l : null;
}

/// <summary>A master's EdgeCombination (.ecf, <c>0x142100180</c>'s map at master +0x208): what two edge types on one
/// side of a shared border tile become. Read as "version", then lines of three quoted paths (a, b, result; "" = none);
/// the client keys its map by the height step and a flag too, which this reader does not know yet.</summary>
sealed class EdgeCombiner
{
    sealed class KeyComparer : IEqualityComparer<(string A, string B, int? Step)>
    {
        public static readonly KeyComparer Instance = new();
        public bool Equals((string A, string B, int? Step) x, (string A, string B, int? Step) y) =>
            x.Step == y.Step && StringComparer.OrdinalIgnoreCase.Equals(x.A, y.A) && StringComparer.OrdinalIgnoreCase.Equals(x.B, y.B);
        public int GetHashCode((string A, string B, int? Step) obj) =>
            HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(obj.A), StringComparer.OrdinalIgnoreCase.GetHashCode(obj.B), obj.Step);
    }

    /// <summary>By the two edges ("" for none) and the height step, null for a line without one.</summary>
    readonly Dictionary<(string, string, int?), string?> _pairs = new(KeyComparer.Instance);

    /// <summary>Lines of two edges, the combination and an optional height step.</summary>
    public static EdgeCombiner Parse(string text, string relativeTo)
    {
        var c = new EdgeCombiner();
        foreach (var line in TerrainText.Lines(text))
        {
            var all = TerrainText.Tokenize(line);
            var t = all.Where(x => x.Quoted).ToList();
            if (t.Count < 3) continue;
            string Key(string text) => text.Length == 0 ? "" : TerrainText.Resolve(relativeTo, text);
            string? r = t[2].Text.Length == 0 ? null : TerrainText.Resolve(relativeTo, t[2].Text);
            int? step = all.LastOrDefault() is { Quoted: false, IsNumber: true } n ? n.Int : null;
            c._pairs[(Key(t[0].Text), Key(t[1].Text), step)] = r;
        }
        return c;
    }

    /// <summary><c>0x142100180</c>: the combination of a and b (either order; "" in the file is no edge, so an edge can
    /// combine with none) for this height step, else the one without a step; else b without a, a without b, none for
    /// two.</summary>
    public string? Combine(string? a, string? b, int heightStep)
    {
        string ka = a ?? "", kb = b ?? "";
        if (_pairs.TryGetValue((ka, kb, heightStep), out var r) || _pairs.TryGetValue((kb, ka, heightStep), out r)) return r;
        if (_pairs.TryGetValue((ka, kb, null), out r) || _pairs.TryGetValue((kb, ka, null), out r)) return r;
        return a is not null && b is not null ? null : a ?? b;
    }
}
