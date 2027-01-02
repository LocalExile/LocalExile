using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Data.Ggpk;
using GameServer.Data.Terrain.Generation;
using GameServer.Modding;
using static Game;
using static Program;

/// <summary>Instance-owned strongboxes (the Ambush mechanic): the area's league roll and the Ambush scarabs place them,
/// each with a rarity and chest mods; interaction (a click or a chest-opening warcry) starts their guards; rewards follow
/// the last guard's death (<see cref="StrongboxLoot"/>); currency changes a closed box (StrongboxCurrency.cs).</summary>
public static partial class MapStrongboxes
{
    public const string Content = "Ambush";
    public const uint CountStat = Stat.MapNumExtraStrongboxes;
    public const string Reopen = "Ambush.HiddenCompartments", Discernment = "Ambush.Discernment", Containment = "Ambush.Containment",
        Potency = "Ambush.Potency";
    const string SaveKey = "Ambush/boxes";

    /// <param name="Phase">0 closed, 1 opened with its guards alive, 2 looted.</param>
    public sealed record Box(uint Id, int Index, int X, int Y, string Type, int Phase = 0, int Cycle = 0)
    {
        public List<uint> Guards { get; init; } = [];
        public List<uint>? WeylamGuards { get; init; }
        public List<AreaPopulation.Spawn> Pending { get; init; } = [];
        /// <summary>The daemons' later waves (StrongboxDaemons.cs), released into <see cref="Pending"/> when due.</summary>
        public List<Wave> Waves { get; init; } = [];
        /// <summary>Normal 0, magic 1 or rare 2 (<see cref="StrongboxMods.RollRarity"/>).</summary>
        public byte Rarity { get; init; }
        /// <summary>The rolled explicit mods; the type's own (implicit) mods are not kept here.</summary>
        public RolledMod[] Mods { get; init; } = [];
        /// <summary>No currency changes it any more (<c>map_strongboxes_are_corrupted</c>, a Vaal Orb).</summary>
        public bool Corrupted { get; init; }
        /// <summary>A magic, rare or unique box spawns unidentified until a Scroll of Wisdom is used on it (poewiki, Strongbox;
        /// wiki-only rule): the client shows the red "Unidentified" line and hides the mods. The mods still apply and the
        /// box opens and drops as usual. False for a normal box and for a box saved before this field existed.</summary>
        public bool Unidentified { get; init; }
        /// <summary>The earliest the items drop (UTC ticks): the daemons' finish (<see cref="DropFrames"/>), never
        /// before a summon wave the daemons still owe. The drop still waits for every guard to die. 0 for a box whose
        /// mods do not delay the drop (<c>chest_delay_drops_until_daemons_finish</c>).</summary>
        public long DropAtTicks { get; init; }
        /// <summary>Area time until which opening this box pauses the Delirium fog (an estimated five seconds); unlike
        /// DropAtTicks it uses the area clock, so a paused arena or disconnected player does not consume the window.</summary>
        public double PauseUntilTime { get; init; }
        /// <summary>A unique box's UniqueChests Id (<see cref="StrongboxCatalog.Uniques"/>); its mods are in <see cref="Mods"/>.</summary>
        public string? Unique { get; init; }
        /// <summary>Only the map owner can open or modify this box. Its guards and drops stay shared.</summary>
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        public bool MapOwnerOnly { get; init; }
        /// <summary>Optional pack-pool area id for guard spawns in biome-populated instances where <c>Packs.For(Layout.Id)</c> is empty.</summary>
        public string? PackArea { get; init; }
        /// <summary>True once guard/wave spawning has been initiated for this open cycle, so Tick will not deadlock if all guards fail to spawn.</summary>
        public bool SpawningStarted { get; init; }

        [System.Text.Json.Serialization.JsonIgnore]
        public IReadOnlyList<ItemMod> Explicits => [.. Mods.Select(m => new ItemMod(ModSection.Explicit, m.Hash, m.Values))];
    }

    /// <summary>A rolled mod as the box keeps it: its Mods.dat HASH16 and its values.</summary>
    public sealed record RolledMod(ushort Hash, int[] Values);

    /// <summary>The hand-over for "Guarded by N Rogue Exiles" (<c>chest_spawn_rogue_exiles</c>): a module that spawns rogue
    /// exiles (Anarchy) answers with the monster ids of the exiles it created around the point, at the area level; they
    /// guard the box. With no module answering, the mod has no guard of its own.</summary>
    public static readonly GameEvent<Func<Player, (int X, int Y), int, Task<IReadOnlyList<uint>>>> RogueExiles = new();

    /// <summary>A box's chance to be unique, in percent, before <c>map_strongboxes_chance_to_be_unique_+%</c>. From a sample:
    /// poedb's 2016 count of 2218 boxes in tier 13+ maps, 14 unique (0.6%), which poedb notes may be out of date; the
    /// client data gives no rate.</summary>
    public const double UniqueChance = 0.6;

    static RolledMod[] Kept(IEnumerable<ItemMod> mods) => [.. mods.Select(m => new RolledMod(m.Hash, [.. m.Values]))];

    sealed class Area
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public volatile List<Box>? Boxes;
        public volatile GuardWave? Spawning;
        // Each box as the area's clients were last shown it (its object is the area's, created once per change).
        public readonly Dictionary<uint, Box> Shown = [];
        /// <summary>The closed glow each box wears (box id → effect id and art): the object is the area's, created once
        /// and shown to every client (a per-viewer copy doubled the glow in a party).</summary>
        public readonly Dictionary<uint, (uint Id, string Art)> Worn = [];
        /// <summary>The daemons' ground effects (StrongboxDaemonSpells.cs).</summary>
        public readonly List<Zone> Zones = [];
        public readonly Dictionary<int, (int Cycle, CorpseExplosion Spell)> Explosions = [];
    }
    static readonly Store<InstanceState, Area> Areas = new();

    /// <summary>True while any strongbox in the instance is active (Phase 1) or has pending corpse explosions, so
    /// shared corpse cleanup leaves nearby bodies for Revive and StrongboxCorpseExplode.</summary>
    internal static bool HasActiveEncounter(Player player)
    {
        if (player.Instance is not { } instance || !Areas.TryGetValue(instance, out var area)) return false;
        if (!area.Gate.Wait(0)) return true;
        try
        {
            return area.Explosions.Count > 0 || (area.Boxes is { } boxes && boxes.Any(b => b.Phase == 1));
        }
        finally
        {
            area.Gate.Release();
        }
    }
    static readonly Store<Player, HashSet<uint>> Presented = new();

    // Must be called while holding area.Gate: deserializes saved boxes and seeds Shown from live area objects so
    // already-created strongboxes stay clickable and open in place after an in-area module hot-reload.
    static List<Box> LoadSavedLocked(Player player, Area area, string saved)
    {
        var boxes = JsonSerializer.Deserialize<List<Box>>(saved) ?? [];
        foreach (var box in boxes)
            if (player.Area.Objects.Has(box.Id)) area.Shown[box.Id] = box;
        area.Boxes = boxes;
        return boxes;
    }

    // Lock-free fast path when already populated; on an in-area hot-reload, loads saved boxes exclusively under
    // area.Gate so area.Boxes and area.Shown are never mutated outside area.Gate.
    static ValueTask<Area?> EnsureAreaAsync(Player player)
    {
        if (player.Instance is not { } instance) return ValueTask.FromResult<Area?>(null);
        if (Areas.TryGetValue(instance, out var existing) && existing.Boxes is not null)
            return ValueTask.FromResult<Area?>(existing);
        if (!instance.ContentState.ContainsKey(SaveKey)) return ValueTask.FromResult<Area?>(null);
        return LoadAreaAsync(player, instance);
    }

    static async ValueTask<Area?> LoadAreaAsync(Player player, InstanceState instance)
    {
        var area = Areas.GetOrCreateValue(instance);
        await area.Gate.WaitAsync();
        try
        {
            if (area.Boxes is null)
            {
                if (!instance.ContentState.TryGetValue(SaveKey, out string? saved)) return null;
                LoadSavedLocked(player, area, saved);
            }
            return area;
        }
        finally { area.Gate.Release(); }
    }

    public static void Opening(MapOpening request)
    {
        if (request.Campaign || request.Opening is not { } opening
            || !StrongboxCatalog.All.Any(t => StrongboxCatalog.Weight(t, opening.Area.Level, LeagueFor(request.Player).HardMode, opening.Mods) > 0)) return;
        request.HandledContent.UnionWith([Content, Reopen, Discernment, Containment, Potency]);
        MapScarabPacks.RollFragmentCount(request, CountStat, Game.AreaRng(request.Player));
    }

    /// <summary>The area level: the map's, else the campaign area's.</summary>
    static int AreaLevel(Player player) =>
        Math.Clamp(MapRunOf(player) is { Area.Level: > 0 } map ? map.Area.Level : ServerLevels.AreaLevel(player.Layout.Id), 1, 100);

    /// <summary>The area's stats by name: the map's (<see cref="MapModsOf"/>), none in the campaign.</summary>
    static MapMods AreaMods(Player player) => MapModsOf(player) ?? MapMods.None;

    /// <summary>A seed of the strongboxes' own for one purpose, from the instance seed: no generator draw moves.</summary>
    static uint Seed(uint seed, string purpose) => unchecked(seed * 0x9e3779b1u ^ InstanceEntities.ObjectTypeHash("Strongbox/" + purpose));

    /// <summary>The CoreLeagues row of strongboxes ("Ambush"), or −1.</summary>
    static int AmbushRow = -1;

    static IDisposable? flushWaves;
    static volatile bool retired;

    internal static void RetireWaves()
    {
        retired = true;
        foreach (var (_, area) in Areas)
            lock (area) area.Spawning?.Dispose();
        flushWaves?.Dispose();
        flushWaves = null;
        RetireZones();
    }

    internal static void LoadGameData()
    {
        flushWaves ??= GameEvents.BeforeSaveFlush.Add("Game", () =>
        {
            foreach (var (_, area) in Areas) area.Spawning?.Flush();
        });
        AmbushRow = -1;
        foreach (var row in ClientTables.TableOrEmpty("CoreLeagues"))
            if (row.Text("Id") == "Ambush") { AmbushRow = row.Index; break; }
    }

    /// <summary>How many boxes the area gets, and the roll for the log. Strongboxes have no room in the level generator
    /// (the Ambush row has no ExtraTerrainFeatures row): the count is the client's own league roll
    /// (<see cref="ExtraTerrainFeatures.LeagueCount"/>) over the area's WorldAreaLeagueChances row and its area stats, which
    /// add <see cref="CountStat"/> (the Ambush scarabs) and <c>map_leaguestone_override_base_num_strongboxes</c> to the
    /// base and apply the exclusions (<c>map_no_strongboxes</c>, <c>map_disable_strongboxes_from_chance</c>,
    /// <c>map_disable_leagues</c>, <c>atlas_keystone_no_extra_content</c>, …); never fewer than <see cref="CountStat"/>.</summary>
    public static (int Count, string Roll) Count(Player player, int level)
    {
        int extra = AreaMods(player).Get(CountStat);
        if (!AllowsRandomLeagueEncounters(player)) return (extra, "random league encounters disabled");
        if (AmbushRow < 0) return (extra, "no Ambush row in CoreLeagues");
        AreaInfo area;
        try
        {
            area = AreaInfo.Load(GamePack.Default.TryRead, player.Layout.Id, level)
                with
                {
                    Stats = (player.Instance?.KeptAreaStats ?? new Dictionary<uint, int>()).ToDictionary(s => (int)s.Key, s => s.Value),
                    HardMode = LeagueFor(player).HardMode,
                };
        }
        catch (Exception ex)
        {
            return (extra, $"area row not read ({ex.GetType().Name}: {ex.Message})");
        }
        var s = ExtraTerrainFeatures.LeagueStruct(area, AmbushRow);
        int count = ExtraTerrainFeatures.LeagueCount(area, new LevelRandom(Seed(player.Seed, "count")), AmbushRow);
        // Jumbled Abundance: each of its X additional contents is a strongbox, an imprisoned monster, a shrine or a rogue
        // exile. INVENTED split: one in four is a strongbox (no source says how the X are divided). Not when the area
        // excludes strongboxes.
        int jumbled = 0;
        if (s.Max > 0 && AreaMods(player).Get(Stat.MapContainsXAdditionalStrongboxesEssencesShrinesOrRogueExiles) is int x and > 0)
        {
            var rng = new Random(unchecked((int)Seed(player.Seed, "jumbled")));
            for (int i = 0; i < x; i++) if (rng.Next(4) == 0) jumbled++;
        }
        return (Math.Max(count, extra) + jumbled, $"chance {s.C0}%, follow-up {s.C1}%, bonus {s.C2}%, base {s.Base}, most {s.Max}" +
            (jumbled > 0 ? $", Jumbled Abundance +{jumbled}" : ""));
    }

    /// <summary>A box type: an Operative's Strongbox by <c>map_strongboxes_chance_to_be_operatives_%</c>, an Opalescent
    /// Strongbox by <c>map_strongboxes_chance_to_be_opalescent_%</c> (the weights of both are 0, so only these place one),
    /// else <see cref="StrongboxCatalog.Roll"/>.</summary>
    static StrongboxCatalog.Definition? Pick(int level, bool hardMode, MapMods mods, Random random)
    {
        if (mods.Get(Stat.MapStrongboxesChanceToBeOperativesPct) is int operatives and > 0 && random.Next(100) < operatives
            && StrongboxCatalog.All.FirstOrDefault(t => t.Kind == StrongboxCatalog.Contents.Scarab
                && t.Id.EndsWith("HardMode", StringComparison.Ordinal) == hardMode && level >= t.MinLevel && level <= t.MaxLevel) is { } operative)
            return operative;
        if (mods.Get(Stat.MapStrongboxesChanceToBeOpalescentPct) is int opalescent and > 0 && random.Next(100) < opalescent
            && StrongboxCatalog.Find(hardMode ? OpalescentHardMode : Opalescent) is { } jewels
            && level >= jewels.MinLevel && level <= jewels.MaxLevel)
            return jewels;
        return StrongboxCatalog.Roll(level, hardMode, mods, random);
    }

    /// <summary>Chests 288 "Opalescent Strongbox" (Strongboxes row 30, weight 0) and its hard-mode row 2454.</summary>
    const string Opalescent = "Metadata/Chests/StrongBoxes/StrongboxJewels";
    const string OpalescentHardMode = "Metadata/Chests/StrongBoxes/StrongboxJewelsHardMode";

    // Both kept with their earlier signatures for compiled mods.
    public static IReadOnlyList<(int X, int Y)> Positions(AreaLayout layout, uint seed, int count) =>
        Positions(layout, seed, count, preferAmbushPoints: true, null);

    public static IReadOnlyList<(int X, int Y)> Positions(AreaLayout layout, uint seed, int count, bool preferAmbushPoints) =>
        Positions(layout, seed, count, preferAmbushPoints, null);

    public static IReadOnlyList<(int X, int Y)> Positions(AreaLayout layout, uint seed, int count,
        IReadOnlyList<(int X, int Y)>? avoid) =>
        Positions(layout, seed, count, preferAmbushPoints: true, avoid);

    /// <param name="avoid">Cells already taken (planned boxes): a new cell keeps the same 30-cell spacing from them as from
    /// its own picks. Empty or null leaves the positions unchanged.</param>
    public static IReadOnlyList<(int X, int Y)> Positions(AreaLayout layout, uint seed, int count, bool preferAmbushPoints,
        IReadOnlyList<(int X, int Y)>? avoid)
    {
        if (count <= 0 || layout.Walkable is not { } walk) return [];
        var reach = AreaPopulation.Reachable(layout.GridW, layout.GridH, walk, (layout.SpawnX, layout.SpawnY));
        if (reach is null) return [];
        var random = new Random(unchecked((int)(seed ^ 0x414d4255)));
        var result = new List<(int X, int Y)>();
        bool Apart((int X, int Y) p) => avoid is null || avoid.All(other => MapSulphite.Distance(p, other) >= 30);
        // Prefer authored .arm AmbushPoint / AmbushPointSmall markers when present in the generated layout.
        if (preferAmbushPoints && layout.Level?.RoomObjects is { Count: > 0 } roomObjects)
        {
            var markers = new List<(int X, int Y)>();
            foreach (var o in roomObjects)
            {
                if (!o.Type.Equals("Metadata/MiscellaneousObjects/AmbushPoint", StringComparison.OrdinalIgnoreCase)
                    && !o.Type.Equals("Metadata/MiscellaneousObjects/AmbushPointSmall", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (layout.InFeatureArea(o.X, o.Y)) continue;
                var spot = (uint)o.X < (uint)layout.GridW && (uint)o.Y < (uint)layout.GridH && layout.WalkableFor(o.X, o.Y, 2)
                    ? (X: o.X, Y: o.Y) : layout.Near((o.X, o.Y));
                if ((uint)spot.X >= (uint)layout.GridW || (uint)spot.Y >= (uint)layout.GridH || !reach[spot.Y * layout.GridW + spot.X]
                    || layout.InFeatureArea(spot.X, spot.Y)) continue;
                if (MapSulphite.Distance(spot, (layout.SpawnX, layout.SpawnY)) < 45
                    || layout.AreaTransitions.Any(t => MapSulphite.Distance(spot, (t.Transition.GridX, t.Transition.GridY)) < 30))
                    continue;
                markers.Add(spot);
            }
            for (int i = markers.Count - 1; i > 0; i--)
            {
                int j = random.Next(i + 1);
                (markers[i], markers[j]) = (markers[j], markers[i]);
            }
            foreach (var p in markers)
            {
                if (result.Count >= count) break;
                if (result.All(other => MapSulphite.Distance(p, other) >= 30) && Apart(p)) result.Add(p);
            }
            if (result.Count >= count) return result;
        }
        var candidates = new List<(int X, int Y)>();
        for (int y = 3; y < layout.GridH - 3; y += 7)
            for (int x = 3; x < layout.GridW - 3; x += 7)
                if (reach[y * layout.GridW + x] && layout.WalkableFor(x, y, 3) && !layout.InFeatureArea(x, y)
                    && MapSulphite.Distance((x, y), (layout.SpawnX, layout.SpawnY)) >= 60
                    && !layout.AreaTransitions.Any(t => MapSulphite.Distance((x, y), (t.Transition.GridX, t.Transition.GridY)) < 40))
                    candidates.Add((x, y));
        for (int i = candidates.Count - 1; i > 0; i--)
        {
            int j = random.Next(i + 1);
            (candidates[i], candidates[j]) = (candidates[j], candidates[i]);
        }
        foreach (var p in candidates)
        {
            if (result.Count >= count) break;
            if (result.All(other => MapSulphite.Distance(p, other) >= 30) && Apart(p)) result.Add(p);
        }
        return result;
    }

    static void Keep(Player player, Area area)
    {
        lock (area)
            if (!retired && Areas.TryGetValue(player.Instance, out var current) && ReferenceEquals(area, current))
                player.Instance.ContentState[SaveKey] = JsonSerializer.Serialize(area.Boxes);
    }

    static IEnumerable<Player> Members(Player player) => player.Instance.PlayersExcept(player.Id)
        .Prepend(player)
        .Where(p => !p.Closed && !p.LeavingArea && p.Instance == player.Instance).Distinct();

    /// <summary>A player still in the instance who can carry a deferred presentation send: the opener, else any member.
    /// A callback keyed to the opener must not be lost when the opener leaves within the clip, and the effect objects
    /// and the opened box belong to the area, not to one client.</summary>
    static Player? Survivor(Player player) =>
        player.Instance is null ? null : Members(player).FirstOrDefault(p => p.Connection.PlayerSent);

    static Player? Survivor(InstanceState instance, Player preferred) =>
        instance.PlayersExcept(preferred.Id).Prepend(preferred)
            .FirstOrDefault(p => !p.Closed && !p.LeavingArea && ReferenceEquals(p.Instance, instance) && p.Connection.PlayerSent);

    public readonly record struct SpawnRequest(int X, int Y, StrongboxCatalog.Contents? Kind, int Level, MapMods Mods, string? PackArea = null)
    {
        /// <summary>A unique box placed by its map (UniqueChests Id: Oba's ObaChest1-3), not rolled.</summary>
        public string? Unique { get; init; }
        /// <summary>A strongbox type by its Chests Id, and the rarity it has (a map's own fixed boxes).</summary>
        public string? TypeId { get; init; }
        public byte? Rarity { get; init; }
        public bool MapOwnerOnly { get; init; }
        /// <summary>Corrupted whatever the area's mods say (a Vaal Vessel a room places).</summary>
        public bool Corrupted { get; init; }
    }

    static StrongboxCatalog.Definition? PickKind(StrongboxCatalog.Contents kind, int level, bool hardMode, MapMods mods, Random random)
    {
        static bool Exact(StrongboxCatalog.Definition t, StrongboxCatalog.Contents k, bool hm) => k switch
        {
            StrongboxCatalog.Contents.Currency => t.Id == (hm ? "Metadata/Chests/StrongBoxes/ArcanistHardMode" : "Metadata/Chests/StrongBoxes/Arcanist"),
            StrongboxCatalog.Contents.Card => t.Id == "Metadata/Chests/StrongBoxes/StrongboxDivination",
            StrongboxCatalog.Contents.Scarab => t.Id == (hm ? "Metadata/Chests/StrongBoxes/StrongboxScarabHardMode" : "Metadata/Chests/StrongBoxes/StrongboxScarab"),
            _ => t.Kind == k && t.Rollable && t.Id.EndsWith("HardMode", StringComparison.Ordinal) == hm,
        };
        return StrongboxCatalog.All.FirstOrDefault(t => Exact(t, kind, hardMode) && level >= t.MinLevel && level <= t.MaxLevel)
            ?? StrongboxCatalog.All.FirstOrDefault(t => Exact(t, kind, hardMode))
            ?? StrongboxCatalog.All.FirstOrDefault(t => Exact(t, kind, false))
            ?? Pick(level, hardMode, mods, random);
    }

    /// <summary>Places additional strongboxes in the current instance, optionally constrained to a content kind
    /// (Arcanist, Diviner, Operative, etc.), respecting each request's area level and <see cref="MapMods"/>.</summary>
    public static async Task<int> SpawnAt(Player player, IReadOnlyList<SpawnRequest> requests, Random random)
    {
        if (player.Instance is null || requests.Count == 0 || StrongboxCatalog.All.Count == 0) return 0;
        var area = Areas.GetOrCreateValue(player.Instance);
        await area.Gate.WaitAsync();
        try
        {
            if (area.Boxes is null)
            {
                area.Boxes = player.Instance.ContentState.TryGetValue(SaveKey, out string? saved)
                    ? LoadSavedLocked(player, area, saved)
                    : [];
            }
            var boxes = area.Boxes;
            bool hardMode = LeagueFor(player).HardMode;
            var modCatalog = ItemsFor(player).Mods;
            int added = 0;
            var created = new List<Box>(requests.Count);
            foreach (var req in requests)
            {
                // Enter and the last kill can both restore a hall's cache. An opened cache still owns its marker.
                if (player.Layout.Id == HallOfGrandmasters.Area
                    && StrongboxCatalog.IsUniqueMapObjectiveChest(player.Layout.Id, req.Unique)
                    && boxes.Any(b => b.X == req.X && b.Y == req.Y && StrongboxCatalog.IsUniqueMapObjectiveChest(player.Layout.Id, b.Unique)))
                    continue;
                // A Deepwater run is planned again after a module reload: a room's Vaal Vessel the instance keeps,
                // opened or not, is not made a second time.
                if (req.TypeId == VaalVessel && boxes.Any(b => b.Type == VaalVessel && b.X == req.X && b.Y == req.Y))
                    continue;
                int level = Math.Clamp(req.Level, 1, 100);
                var mods = req.Mods;
                bool corrupted = req.Corrupted || mods.Get(Stat.MapStrongboxesAreCorrupted) != 0;
                Box box;
                if (req.Unique is { } uniqueId && StrongboxCatalog.FindUnique(uniqueId) is { } fixedUnique
                    && StrongboxCatalog.All.FirstOrDefault(t => t.Row == fixedUnique.ChestRow) is { } fixedType)
                {
                    box = new(player.Instance.World.TakeObjectId(), boxes.Count, req.X, req.Y, fixedType.Id)
                    {
                        Unique = fixedUnique.Id, Rarity = 3, Corrupted = corrupted, PackArea = req.PackArea,
                        Mods = Kept(StrongboxMods.RollUnique(modCatalog, fixedUnique.ModRows, mods, random)),
                    };
                }
                else if (req.TypeId is { } typeId)
                {
                    // A named type the server cannot create is not replaced by another box.
                    if (StrongboxCatalog.All.FirstOrDefault(t => t.Id == typeId) is not { } fixedKind)
                    {
                        Console.WriteLine(
                            $"[map-content] strongboxes area={player.Layout.Id}: " +
                                $"{typeId} is not a strongbox the server can create");
                        continue;
                    }
                    byte rarity = req.Rarity ?? (fixedKind.Rollable ? StrongboxMods.RollRarity(mods, random) : (byte)0);
                    box = new(player.Instance.World.TakeObjectId(), boxes.Count, req.X, req.Y, fixedKind.Id)
                    {
                        Rarity = rarity, Mods = Kept(StrongboxMods.Roll(modCatalog, fixedKind, rarity, level, mods, random)),
                        Corrupted = corrupted, PackArea = req.PackArea,
                    };
                }
                else if (req.Kind is null
                    && random.NextDouble() * 100 < UniqueChance * Math.Max(0, 100 + mods.Get(Stat.MapStrongboxesChanceToBeUniquePlusPct)) / 100.0
                    && StrongboxCatalog.RollUnique(level, random, player.Layout.Id) is { } special)
                {
                    box = new(player.Instance.World.TakeObjectId(), boxes.Count, req.X, req.Y, special.Type.Id)
                    {
                        Unique = special.Unique.Id, Rarity = 3, Unidentified = true, Corrupted = corrupted, PackArea = req.PackArea,
                        Mods = Kept(StrongboxMods.RollUnique(modCatalog, special.Unique.ModRows, mods, random)),
                    };
                }
                else
                {
                    var type = req.Kind is { } k ? PickKind(k, level, hardMode, mods, random) : Pick(level, hardMode, mods, random);
                    if (type is null) continue;
                    byte rarity = type.Rollable ? StrongboxMods.RollRarity(mods, random) : (byte)0;
                    var rolled = StrongboxMods.Roll(modCatalog, type, rarity, level, mods, random);
                    box = new(player.Instance.World.TakeObjectId(), boxes.Count, req.X, req.Y, type.Id)
                    {
                        Rarity = rarity, Unidentified = rarity != 0, Mods = Kept(rolled), Corrupted = corrupted, PackArea = req.PackArea,
                    };
                }
                if (req.MapOwnerOnly) box = box with { MapOwnerOnly = true };
                boxes.Add(box);
                created.Add(box);
                added++;
            }
            if (added > 0)
            {
                Keep(player, area);
                foreach (var member in Members(player))
                    foreach (var box in created)
                        await Present(member, box);
            }
            return added;
        }
        finally { area.Gate.Release(); }
    }

    public static bool AllOpened(Player player)
    {
        if (player.Instance is not { } instance) return false;
        List<Box>? boxes = null;
        if (Areas.TryGetValue(instance, out var area)) boxes = area.Boxes;
        else if (instance.ContentState.TryGetValue(SaveKey, out var saved))
        {
            try { boxes = JsonSerializer.Deserialize<List<Box>>(saved); }
            catch (JsonException) { boxes = null; }
        }
        // A box may close again after releasing loot. Its prior completed cycle still counts.
        return boxes is { Count: > 0 } && boxes.All(box => box.Phase == 2 || box.Cycle > 0);
    }

    public static async Task Enter(Player player)
    {
        if (player.Instance is null || IsNonCombatHub(player) || player.Layout.Walkable is null) return;
        // Boxes the area already keeps (a map's own, placed by SpawnAt: Oba's treasure room) are shown to every
        // newcomer, re-entrant and, after a module reload, again from the instance's save, even where nothing rolls;
        // so are the unique maps' fixed objective chests and the Vaal vessels.
        // No random box in an Atlas memory (Eagon's Moment of Trauma/Reverence...). Their areas roll no league content
        // (client.db: IsUniqueMapArea=1, LeagueChance1/2=0); the box came from CountStat above, a fragment's or the
        // atlas's "additional strongbox" mod, and stood in the middle of the Incarnation of Dread's hall (live 2026-12-10).
        bool rolls = !IsAtlasMemory(player) && (AllowsRandomLeagueEncounters(player) || AreaMods(player).Get(CountStat) > 0);
        bool kept = player.Instance.ContentState.ContainsKey(SaveKey);
        if (!rolls && !kept && !StrongboxCatalog.HasFixedUniqueMapChests(player.Layout.Id) && !HasVessels(player)
            && player.Layout.Id != ChemistArea) return;
        var area = Areas.GetOrCreateValue(player.Instance);
        await area.Gate.WaitAsync();
        try
        {
            var boxes = area.Boxes;
            if (boxes is null)
            {
                if (player.Instance.ContentState.TryGetValue(SaveKey, out string? saved))
                    boxes = LoadSavedLocked(player, area, saved);
                else
                {
                    boxes = Plan(player);
                    area.Boxes = boxes;
                    Keep(player, area);
                }
            }
            if (EnsureUniqueMapChests(player, boxes))
                Keep(player, area);
            foreach (var box in boxes) await Present(player, box);
        }
        finally { area.Gate.Release(); }
    }

    /// <summary>The Atlas memories' arenas (MapWorldsMemoryBoss1-3 and their _Uber).</summary>
    static bool IsAtlasMemory(Player player) =>
        player.Layout.Id.StartsWith("MapWorldsMemoryBoss", StringComparison.Ordinal);

    static List<Box> Plan(Player player)
    {
        var boxes = new List<Box>();
        EnsureUniqueMapChests(player, boxes);
        PlanVaalVessels(player, boxes, VaalVessel, Stat.MapVaalTempleSpawnAdditionalVaalVessels, 0x5641564C);
        PlanVaalVessels(player, boxes, EmpoweredVaalVessel, Stat.MapSpawnAdditionalEmpoweredVaalChests, 0x5641454C);
        if (IsAtlasMemory(player) || !AllowsRandomLeagueEncounters(player) && AreaMods(player).Get(CountStat) <= 0)
            return boxes;
        int firstRandom = boxes.Count;
        int level = AreaLevel(player);
        var (count, roll) = Count(player, level);
        if (count <= 0)
        {
            Console.WriteLine($"[map-content] strongboxes area={player.Layout.Id} level={level}: Ambush roll {roll} → 0");
            return boxes;
        }
        var mods = AreaMods(player);
        // A Mirage has its source's seed: the boxes stand where they stood, but their types, rarities and mods reroll
        // (the wiki's Mirage page, Strongbox row).
        var random = new Random(unchecked((int)(player.Seed ^ 0x53544258 ^ (IsRecreatedArea(player) ? 0x4D495241u : 0u))));
        bool hardMode = LeagueFor(player).HardMode;
        bool corrupted = mods.Get(Stat.MapStrongboxesAreCorrupted) != 0;
        var catalog = ItemsFor(player).Mods;
        double unique = UniqueChance * Math.Max(0, 100 + mods.Get(Stat.MapStrongboxesChanceToBeUniquePlusPct)) / 100.0;
        foreach (var (x, y) in Positions(player.Layout, player.Seed, count, boxes.Select(b => (b.X, b.Y)).ToList()))
        {
            // map_area_contains_unique_strongbox: the area's first box is unique.
            bool forced = boxes.Count == firstRandom && mods.Get(Stat.MapAreaContainsUniqueStrongbox) != 0;
            if ((forced || random.NextDouble() * 100 < unique) && StrongboxCatalog.RollUnique(level, random, player.Layout.Id) is { } special)
            {
                boxes.Add(new(player.Instance.World.TakeObjectId(), boxes.Count, x, y, special.Type.Id)
                {
                    Unique = special.Unique.Id, Rarity = 3, Unidentified = true, Corrupted = corrupted,
                    Mods = Kept(StrongboxMods.RollUnique(catalog, special.Unique.ModRows, mods, random)),
                });
                continue;
            }
            if (Pick(level, hardMode, mods, random) is { } type)
            {
                byte rarity = type.Rollable ? StrongboxMods.RollRarity(mods, random) : (byte)0;
                var rolled = StrongboxMods.Roll(ItemsFor(player).Mods, type, rarity, level, mods, random);
                boxes.Add(new(player.Instance.World.TakeObjectId(), boxes.Count, x, y, type.Id)
                {
                    Rarity = rarity, Unidentified = rarity != 0, Mods = Kept(rolled), Corrupted = corrupted,
                });
            }
        }
        Console.WriteLine($"[map-content] strongboxes area={player.Layout.Id} level={level}{(hardMode ? " (HardMode weights)" : "")}: " +
            $"Ambush roll {roll} → {count}; placed {boxes.Count}" + string.Concat(boxes.Select(b => $"; {Label(player, b)} 0x{b.Id:x} at ({b.X}, {b.Y})")));
        return boxes;
    }

    /// <summary>Chests 2337 "Vaal Vessel" (Strongboxes row 31).</summary>
    internal const string VaalVessel = "Metadata/Chests/StrongBoxes/VaalTempleChest";

    /// <summary>Chests 2338 "Exquisite Vaal Vessel" (Strongboxes row 32), the map corruption implicit
    /// <c>map_spawn_additional_empowered_vaal_chests</c> (Mods 6233, value 1).</summary>
    const string EmpoweredVaalVessel = "Metadata/Chests/StrongBoxes/VaalEmpoweredChest";

    static bool HasVessels(Player player)
    {
        var mods = AreaMods(player);
        return mods.Get(Stat.MapVaalTempleSpawnAdditionalVaalVessels) > 0 || mods.Get(Stat.MapSpawnAdditionalEmpoweredVaalChests) > 0;
    }

    /// <summary>Plans the map's guarded Vaal Vessels (Chests 2337, Strongboxes row 31; the Vaal Temple's implicit 13962
    /// <c>map_vaal_temple_spawn_additional_vaal_vessels</c> = 10): one box per stat point, placed on walkable cells apart
    /// from the Ambush roll (the vessel's own SpawnWeight is 0), 30 cells clear of the boxes already planned. The box's own
    /// mods 7970 (a Vaal side-area boss and three normal guard packs) and 13163
    /// (<c>dropped_items_are_corrupted</c>) come with its type, so the box is corrupted. A Rollable type (the Exquisite
    /// vessel, Strongboxes row 32) also rolls a rarity and explicit mods (ChestSupporterVaal*, Mods 36630-36636, weight
    /// only on tag 1074 vaal_empowered); stat 19385 also comes from Valdo's supporter Mods 36637 (value 10). Positions,
    /// the additive count and using the regular strongbox rarity roll are ESTIMATED.</summary>
    static void PlanVaalVessels(Player player, List<Box> boxes, string chestId, uint stat, uint salt)
    {
        int count = AreaMods(player).Get(stat);
        if (count <= 0) return;
        if (StrongboxCatalog.Find(chestId) is null)
        {
            Console.WriteLine($"[map-content] vaal vessels area={player.Layout.Id}: {chestId} is not a strongbox the server can create");
            return;
        }
        var spots = Positions(player.Layout, player.Seed ^ salt, count, preferAmbushPoints: false, boxes.Select(b => (b.X, b.Y)).ToList());
        var type = StrongboxCatalog.Find(chestId)!;
        var random = new Random(unchecked((int)(player.Seed ^ salt)));
        var mods = AreaMods(player);
        int level = AreaLevel(player);
        foreach (var (x, y) in spots)
        {
            byte rarity = type.Rollable ? StrongboxMods.RollRarity(mods, random) : (byte)0;
            boxes.Add(new(player.Instance.World.TakeObjectId(), boxes.Count, x, y, chestId)
            {
                Corrupted = true, Rarity = rarity, Unidentified = rarity != 0,
                Mods = Kept(StrongboxMods.Roll(ItemsFor(player).Mods, type, rarity, level, mods, random)),
            });
        }
        Console.WriteLine($"[map-content] vaal vessels area={player.Layout.Id} {chestId}: stat {stat} = {count} → placed {spots.Count}");
    }

    /// <summary>The Upper Prison (WorldAreas 1_1_7_2) and its Chemist's Strongbox (Chests 2360, Strongboxes row 47,
    /// SpawnWeight 0): its strongbox_surgery room's line places it behind the secret wall the pillar's switches open
    /// (QuestObjects SpawnHiddenWalls). Rare (poewiki: "a rare Chemist's Strongbox, which drops flasks"); its mods roll as
    /// a rare strongbox's at the area's level (ESTIMATED: the data gives no fixed mods).</summary>
    const string ChemistArea = "1_1_7_2", ChemistBox = "Metadata/Chests/StrongBoxes/ChemistMedicalWard";

    static bool PlanChemistBox(Player player, List<Box> boxes)
    {
        if (boxes.Any(b => b.Type == ChemistBox) || StrongboxCatalog.Find(ChemistBox) is not { } type
            || (player.Layout.Level?.RoomObjects ?? []).FirstOrDefault(o => o.Type == ChemistBox) is not { } at) return false;
        var random = new Random(unchecked((int)(player.Seed ^ 0x4348454D)));
        boxes.Add(new(player.Instance.World.TakeObjectId(), boxes.Count, at.X, at.Y, ChemistBox)
        {
            Rarity = 2, Unidentified = true, Mods = Kept(StrongboxMods.Roll(ItemsFor(player).Mods, type, 2, AreaLevel(player), AreaMods(player), random)),
        });
        Console.WriteLine($"[map-content] Chemist's Strongbox area={player.Layout.Id} 0x{boxes[^1].Id:x} at ({at.X}, {at.Y})");
        return true;
    }

    static bool EnsureUniqueMapChests(Player player, List<Box> boxes)
    {
        string areaId = player.Layout.Id;
        if (areaId == ChemistArea) return PlanChemistBox(player, boxes);
        if (areaId == "MapWorldsVaalPyramidUnique")
        {
            if (boxes.Any(b => b.Unique == StrongboxCatalog.AtziriVessel)
                || PlanAtziriVessel(player, boxes.Count) is not { } vessel) return false;
            boxes.Add(vessel);
            return true;
        }
        IReadOnlyList<string> desiredIds = areaId switch
        {
            // Oba's Cursed Trove: UniqueMapFloors places his three boxes and the two rare Ornate ones in the treasure room.
            // Only layouts without native end markers need the old placement fallback.
            HallOfGrandmasters.Area when !HallOfGrandmasters.HasCacheMarkers(player) => PickGrandmasterCaches(player.Seed),
            _ => [],
        };
        if (desiredIds.Count == 0 || player.Layout.Walkable is not { } walk) return false;
        if (boxes.Any(b => StrongboxCatalog.IsUniqueMapObjectiveChest(areaId, b.Unique))) return false;

        var spots = FarthestReachableSpots(player.Layout, walk, desiredIds.Count);
        if (spots.Count == 0) return false;
        var modCatalog = ItemsFor(player).Mods;
        var rng = new Random(unchecked((int)(player.Seed ^ 0x554D4150)));
        int firstAdded = boxes.Count;
        for (int i = 0; i < desiredIds.Count && i < spots.Count; i++)
        {
            if (StrongboxCatalog.FindUnique(desiredIds[i]) is not { } special
                || StrongboxCatalog.All.FirstOrDefault(t => t.Row == special.ChestRow) is not { } type) continue;
            var (x, y) = spots[i];
            boxes.Add(new(player.Instance.World.TakeObjectId(), boxes.Count, x, y, type.Id)
            {
                Unique = special.Id,
                Rarity = 3,
                Mods = Kept(StrongboxMods.RollUnique(modCatalog, special.ModRows, AreaMods(player), rng)),
            });
        }
        if (boxes.Count == firstAdded) return false;
        Console.WriteLine($"[map-content] unique map chests area={areaId}: placed {boxes.Count - firstAdded}"
            + string.Concat(boxes.Skip(firstAdded).Select(b => $"; {Label(player, b)} ({b.Unique}) 0x{b.Id:x} at ({b.X}, {b.Y})")));
        return true;
    }

    static IReadOnlyList<string> PickGrandmasterCaches(uint seed)
    {
        var all = StrongboxCatalog.GrandmasterCaches;
        int first = (int)(seed % (uint)all.Length);
        int second = (int)(((seed / (uint)all.Length) + 1) % (uint)all.Length);
        if (second == first) second = (first + 1) % all.Length;
        return [all[first], all[second]];
    }

    internal static List<(int X, int Y)> FarthestReachableSpots(AreaLayout layout, Func<int, int, bool> walk, int count)
    {
        var result = new List<(int X, int Y)>(count);
        int w = layout.GridW, h = layout.GridH;
        if (count <= 0 || w <= 0 || h <= 0) return result;
        int sx = layout.SpawnX, sy = layout.SpawnY;
        if ((uint)sx >= (uint)w || (uint)sy >= (uint)h || !walk(sx, sy)) return result;

        var walkable = new bool[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++) walkable[y * w + x] = walk(x, y);

        bool Floor((int X, int Y) p) => (uint)p.X < (uint)w && (uint)p.Y < (uint)h && walkable[p.Y * w + p.X];
        var gates = layout.AreaTransitions
            .Where(t => t.Transition.DestinationHash16 == layout.Hash
                && t.Transition.TeleportTo is not null
                && t.Transition.Feature is null)
            .Select(t => (From: layout.Near((t.Transition.GridX, t.Transition.GridY)),
                To: layout.Near(t.Transition.TeleportTo!.Value)))
            .Where(t => Floor(t.From) && Floor(t.To))
            .GroupBy(t => t.From.Y * w + t.From.X)
            .ToDictionary(g => g.Key, g => g.Select(t => t.To.Y * w + t.To.X).Distinct().ToArray());

        var dist = new int[w * h];
        var hops = new int[w * h];
        Array.Fill(dist, -1);
        int start = sy * w + sx;
        dist[start] = 0;
        var q = new Queue<int>();
        q.Enqueue(start);
        while (q.Count > 0)
        {
            int i = q.Dequeue(), x = i % w, y = i / w;
            if (gates.TryGetValue(i, out var destinations))
                foreach (int dest in destinations)
                    if (dist[dest] < 0)
                    {
                        dist[dest] = dist[i] + 1;
                        hops[dest] = hops[i] + 1;
                        q.Enqueue(dest);
                    }
            for (int dy = -1; dy <= 1; dy++)
            {
                int ny = y + dy;
                if ((uint)ny >= (uint)h) continue;
                for (int dx = -1; dx <= 1; dx++)
                {
                    int nx = x + dx;
                    if ((uint)nx >= (uint)w) continue;
                    int j = ny * w + nx;
                    if (dist[j] >= 0 || !walkable[j]) continue;
                    dist[j] = dist[i] + 1;
                    hops[j] = hops[i];
                    q.Enqueue(j);
                }
            }
        }

        (int X, int Y)? PickAnchor(bool requireClearance)
        {
            (int X, int Y)? best = null;
            int bestHops = -1, bestDist = -1;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int idx = y * w + x;
                    if (dist[idx] < 0) continue;
                    if (requireClearance && !layout.WalkableFor(x, y, 2)) continue;
                    if (hops[idx] > bestHops || (hops[idx] == bestHops && dist[idx] > bestDist))
                    {
                        bestHops = hops[idx];
                        bestDist = dist[idx];
                        best = (x, y);
                    }
                }
            return best;
        }

        if ((PickAnchor(requireClearance: true) ?? PickAnchor(requireClearance: false)) is not { } end)
            return result;
        result.Add(end);

        (int Dx, int Dy)[] offsets = [(6, 0), (-6, 0), (0, 6), (0, -6), (5, 5), (-5, 5), (5, -5), (-5, -5)];
        foreach (var (dx, dy) in offsets)
        {
            if (result.Count >= count) break;
            var cand = layout.Near((end.X + dx, end.Y + dy));
            if ((uint)cand.X < (uint)w && (uint)cand.Y < (uint)h
                && dist[cand.Y * w + cand.X] >= 0
                && !result.Contains(cand)
                && result.All(p => MapSulphite.Distance(p, cand) >= 4))
                result.Add(cand);
        }

        void CollectRingCandidates(bool requireClearance, double minSpacing)
        {
            for (int r = 1; r <= 16 && result.Count < count; r++)
            {
                for (int dy = -r; dy <= r && result.Count < count; dy++)
                {
                    int y = end.Y + dy;
                    if ((uint)y >= (uint)h) continue;
                    for (int dx = -r; dx <= r && result.Count < count; dx++)
                    {
                        if (Math.Abs(dx) != r && Math.Abs(dy) != r) continue;
                        int x = end.X + dx;
                        if ((uint)x >= (uint)w || dist[y * w + x] < 0) continue;
                        if (requireClearance && !layout.WalkableFor(x, y, 1)) continue;
                        var cand = (x, y);
                        if (result.Contains(cand)) continue;
                        if (minSpacing > 0 && result.Any(p => MapSulphite.Distance(p, cand) < minSpacing)) continue;
                        result.Add(cand);
                    }
                }
            }
        }

        if (result.Count < count) CollectRingCandidates(requireClearance: true, minSpacing: 2);
        if (result.Count < count) CollectRingCandidates(requireClearance: false, minSpacing: 0);
        return result;
    }

    static Box? PlanAtziriVessel(Player player, int index)
    {
        if (player.Layout.Id != "MapWorldsVaalPyramidUnique" || player.Layout.Level is not { } level
            || StrongboxCatalog.FindUnique(StrongboxCatalog.AtziriVessel) is not { } vessel
            || StrongboxCatalog.All.FirstOrDefault(type => type.Row == vessel.ChestRow) is not { } type) return null;

        foreach (var room in level.Records.SelectMany(record => record.Rooms))
            foreach (var point in room.Room.Points)
                if (point.Name.Equals(vessel.Id, StringComparison.OrdinalIgnoreCase))
                {
                    var (x, y, _) = AreaObjects.Place(room, point.X, point.Y, point.Angle);
                    return new(player.Instance.World.TakeObjectId(), index, x, y, type.Id)
                        { Unique = vessel.Id, Rarity = 3 };
                }
        return null;
    }

    static readonly string[] RarityNames = ["Normal", "Magic", "Rare", "Unique"];

    /// <summary>The box for the log: its rarity, type and mods.</summary>
    static string Label(Player player, Box box)
    {
        var catalog = ItemsFor(player).Mods;
        string mods = string.Join(", ", box.Mods.Select(m => catalog.ByHash(m.Hash) is { } mod
            ? $"{mod.Id}[{string.Join("/", m.Values)}]" : $"0x{m.Hash:x4}"));
        string name = box.Unique is { } unique ? $"{StrongboxCatalog.FindUnique(unique)?.Name ?? unique} ({box.Type})" : box.Type;
        return $"{RarityNames[Math.Min(box.Rarity, (byte)3)]}{(box.Unidentified ? " unidentified" : "")}{(box.Corrupted ? " corrupted" : "")} {name}" + (mods.Length > 0 ? $" {{{mods}}}" : "");
    }

    static async Task Present(Player player, Box box, bool replace = false)
    {
        var shown = Presented.GetOrCreateValue(player);
        if (!replace && shown.Contains(box.Id)) return;
        if (StrongboxCatalog.Find(box.Type) is not { } type) return;
        var area = Areas.GetOrCreateValue(player.Instance);
        // After a module reload Shown is empty, but the area still holds the box it created: keep that one.
        if (!area.Shown.ContainsKey(box.Id) && player.Area.Objects.Has(box.Id)) area.Shown[box.Id] = box;
        if (!area.Shown.TryGetValue(box.Id, out var was) || !ReferenceEquals(was, box))
        {
            if (was is not null)
            {
                int miIdx = type.Components.ToList().IndexOf("MinimapIcon");
                if (miIdx >= 0)
                    await SendWorldRecord(player, box.Id, InstanceEntities.HideMinimapIcon(box.Id, (byte)miIdx), null);
                await SendWorldRemoval(player, box.Id, null);
            }
            // Chest bit 1 (0x02) is Chest.Locked (+0x169): set once activated (Phase 1+) so the nameplate hides,
            // currency is blocked, and the client does not open the lid until Phase 2 (Opened = true).
            byte chestFlags = ChestFlags(box);
            await SendWorldCreate(player, box.Id,
                InstanceEntities.CreateObject(box.Id, InstanceEntities.ObjectTypeHash(type.Id),
                    StrongboxCatalog.Blob(type, box.X, box.Y, box.Phase > 0, box.Phase >= 2, box.Rarity,
                        box.Mods.Length > 0 ? [.. type.Mods, .. box.Explicits] : null, null,
                        box.Unique is { } unique ? StrongboxCatalog.FindUnique(unique) : null, chestFlags, box.Corrupted, !box.Unidentified)),
                $"strongbox 0x{box.Id:x} {Label(player, box)} phase={box.Phase} cycle={box.Cycle} at ({box.X}, {box.Y})");
            await SendWorldRecord(player, box.Id, InstanceProtocol.EnterWakeZone(box.Id), null);
            area.Shown[box.Id] = box;
        }
        // The box blocks each player's own walk (passed while phasing/Cyclone, 0x141e65ae0).
        StationaryCollision.Chest(type.Id).Place(player, box.Id, box.X, box.Y);
        shown.Add(box.Id);
        await Wear(player, box);
    }

    /// <summary>The Chest component's extra flags for this box: bit 1 (0x02 = <c>Chest.Locked</c>, <c>+0x169</c>) once
    /// activated (Phase 1 only) so the box cannot be rolled with currency and hides its nameplate while its guards are alive;
    /// closed (Phase 0) and looted (Phase 2) boxes carry none.</summary>
    static byte ChestFlags(Box box) => box.Phase == 1 ? (byte)0x02 : (byte)0;

    /// <summary>The rarity's looping glow on a closed or locked (unopened) box, and none once opened (Phase 2): the
    /// ChestEffects row's <c>…_Closed_AOFile</c> (white/blue/gold/brown for normal/magic/rare/unique; their default
    /// animation is "loop") is an effect object at the box, replaced or removed whenever the box is presented again.
    /// Without it every box looks alike — the client never wears it by itself, and the base model is the same for all
    /// rarities.</summary>
    static async Task Wear(Player player, Box box)
    {
        if (!Areas.TryGetValue(player.Instance, out var area)) return;
        string? art = box.Phase >= 2 || StrongboxCatalog.Find(box.Type) is not { } type
            ? null : StrongboxCatalog.ClosedEffect(type, box.Rarity);
        if (area.Worn.TryGetValue(box.Id, out var worn))
        {
            if (worn.Art == art) return;
            area.Worn.Remove(box.Id);
            await SendWorldRemoval(player, worn.Id, null);
        }
        if (art is null) return;
        uint id = player.TakeObjectId();
        await SendWorldCreate(player, id, InstanceEntities.CreateObject(id,
            InstanceEntities.ObjectTypeHash(EffectObject.TypePath), new EffectObject(box.X, box.Y, art).Blob()),
            $"strongbox 0x{box.Id:x} closed glow {art}");
        await SendWorldRecord(player, id, InstanceProtocol.EnterWakeZone(id), null);
        area.Worn[box.Id] = (id, art);
    }

    /// <summary>The client's summoned-monster effect (MiscAnimated <c>SummonedMonsterEffect</c>): a dust column whose
    /// one-shot "animate" clip (4958 ms, `.amd`) starts the spawn sounds, which the client files under the chests'
    /// trap triggers (Audio/…/Chests/TrapTrigger/MonsterSpawn/Spawn_$(#).ogg and Layer_$(#).ogg) — the effect the
    /// official game plays where a chest's monsters appear. Nothing creates it for a monster the server spawns, so the
    /// guards of a strongbox appear with it.</summary>
    const string SummonEffectAo = "Metadata/Effects/Environment/chests/Strongboxes/chestsummon.ao";
    const double SummonEffectSeconds = 5;

    /// <summary>The spawn column and its sound at a cell, removed when its 5 s clip is over.</summary>
    static async Task SummonEffect(Player player, int x, int y)
    {
        var shownIn = player.Instance;
        uint id = player.TakeObjectId();
        await SendWorldCreate(player, id, InstanceEntities.CreateObject(id,
            InstanceEntities.ObjectTypeHash(EffectObject.TypePath), new EffectObject(x, y, SummonEffectAo).Blob()),
            $"summoned monster effect at ({x}, {y})");
        await SendWorldRecord(player, id, InstanceProtocol.EnterWakeZone(id), null);
        await SendWorldRecord(player, id, InstanceProtocol.AnimationUpdate(id, 0, 0, 1),
            "summoned monster effect: the spawn sounds");
        SendAfter(player, SummonEffectSeconds, async () =>
        {
            if (shownIn is null || Survivor(shownIn, player) is not { } viewer) return;
            await SendWorldRemoval(viewer, id, null);
        });
    }

    /// <summary>The box's "open" clip's length (its .amd: 1166 ms) and a margin: used for daemon warning delay and
    /// Hidden Compartments re-close timing.</summary>
    const double OpenClipSeconds = 1.2;

    /// <summary>Activates a clicked strongbox (Phase 0→1) without opening its lid: advances StateMachine
    /// <c>started=1, opened=0</c> and sends S→C 0x01bd (<c>opened=false, locked=true</c>). The lid stays closed while
    /// guards spawn and fight, the nameplate hides, currency orbs are blocked, and <c>ClientChest</c> vtable +0xf0
    /// (<c>0x1415d8720</c>) plays <c>Trigger_$(#).oggSG</c> if the box carries <c>chest_play_warning_sound</c>.</summary>
    static async Task ActivatePresentation(Player player, Box box)
    {
        if (StrongboxCatalog.Find(box.Type) is not { } type) return;
        // The trap warning sound comes from explicit mods the client does not get while the box is unidentified: opening
        // identifies it. A unique box is recreated (its name words are create-only), any other updated in place.
        if (box.Unidentified && player.Instance is not null && Areas.TryGetValue(player.Instance, out var identifying) && identifying.Boxes is { } stored)
        {
            bool stillStored = stored[box.Index].Id == box.Id;
            box = (stillStored ? stored[box.Index] : box) with { Unidentified = false };
            if (stillStored) stored[box.Index] = box;
            Keep(player, identifying);
            if (box.Unique is not null)
                foreach (var member in Members(player)) await Present(member, box, true);
            else
            {
                await UpdateBoxMods(player, type, box);
                identifying.Shown[box.Id] = box;
            }
        }
        if (type.Components.ToList().IndexOf("StateMachine") is int machine and >= 0 && type.States is { } states)
            await SendWorldRecord(player, box.Id,
                InstanceEntities.StateMachineUpdate(box.Id, (byte)machine, states.Set("started", 1).Set("opened", 0)),
                $"strongbox 0x{box.Id:x} activated (locked while guards alive)");
        await ChestAnimations.Lock(player, box.Id);
        if (player.Instance is not null && Areas.TryGetValue(player.Instance, out var area) && area.Shown.ContainsKey(box.Id))
            area.Shown[box.Id] = box;
    }

    /// <summary>Opens a strongbox in place (Phase 1→2, once all guards are defeated, or immediately for Atziri's Vessel):
    /// advances StateMachine <c>opened=1</c> (hiding the minimap marker), sends S→C 0x01bd (<c>opened=true, locked=false</c>)
    /// so <c>ClientChest::OnOpen</c> (<c>0x1415d75e0</c> → <c>0x141e17620</c>) plays the box's <c>"open"</c> clip, lid
    /// SoundEvents, and rarity <c>ChestEffects</c> <c>*_Open_AOFile</c> natively with zero entity removal/recreation flash,
    /// and removes the server-side closed glow.</summary>
    static async Task OpenPresentation(Player player, Box box)
    {
        if (StrongboxCatalog.Find(box.Type) is not { } type) return;
        if (type.Components.ToList().IndexOf("StateMachine") is int machine and >= 0 && type.States is { } states)
            await SendWorldRecord(player, box.Id,
                InstanceEntities.StateMachineUpdate(box.Id, (byte)machine, states.Set("started", 1).Set("opened", 1)),
                $"strongbox 0x{box.Id:x} opened state (the marker hides)");
        await ChestAnimations.Open(player, box.Id, locked: false);
        if (player.Instance is not null && Areas.TryGetValue(player.Instance, out var area) && area.Shown.ContainsKey(box.Id))
            area.Shown[box.Id] = box;
        await Wear(player, box);
    }

    public static async Task<bool> Use(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (await EnsureAreaAsync(player) is not { } area || area.Boxes?.FirstOrDefault(b => b.Id == use.TargetId) is not { } box) return false;
        if (player.PlayerLife == 0 || player.Closed || player.LeavingArea) return true;
        if (!CanUse(player, area, box))
        {
            await OwnerRequired(player);
            return true;
        }
        if (box.Phase != 0)
        {
            int current = player.ActionCount;
            await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null,
                still: () => PlayerActionCurrent(player, current));
            return true;
        }
        int size = StationaryCollision.Chest(box.Type).Size;
        if (!TryBeginObjectWalk(player, requestedAt, box.X, box.Y, size, out var walk)) return true;
        var (action, now, here, stop, arrive) = walk;
        if (!use.Started)
            await SendWorldRecord(player, player.Id,
                InstanceProtocol.ActionStarted(player.Id, here.X, here.Y, box.X, box.Y, use.SkillId, use.Sequence, use.Flags, targetObjectId: box.Id), null,
                still: () => PlayerActionCurrent(player, action));
        if (arrive > now) await AreaDelay(player, arrive - now);
        await area.Gate.WaitAsync();
        try
        {
            box = area.Boxes!.First(b => b.Id == use.TargetId);
            if (box.Phase != 0 || !CanUse(player, area, box) || !PlayerActionCurrent(player, action)
                || player.PlayerLife == 0 || player.Closed || player.LeavingArea
                || !PlayerWalk.InWalkUpRange(player.Walk.Position(AreaTime(player)), (box.X, box.Y), size)) return true;
            await Open(player, area, box);
        }
        finally
        {
            area.Gate.Release();
            await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null,
                still: () => PlayerActionCurrent(player, action));
        }
        return true;
    }

    /// <summary>GameEvents.ChestsOpened: a warcry that opens nearby chests opens the closed boxes in its radius.</summary>
    public static async Task OpenNear(Player player, (int X, int Y) at, int radius)
    {
        if (await EnsureAreaAsync(player) is not { Boxes: not null } area) return;
        await area.Gate.WaitAsync();
        try
        {
            foreach (var box in area.Boxes.ToArray())
                if (box.Phase == 0 && CanUse(player, area, box)
                    && (long)(box.X - at.X) * (box.X - at.X) + (long)(box.Y - at.Y) * (box.Y - at.Y) <= (long)radius * radius)
                    await Open(player, area, box);
        }
        finally { area.Gate.Release(); }
    }

    // A guest can create or restore the area's boxes before the owner enters. Resolve
    // authority against the original instance even after a walk-up or a module reload.
    static bool CanUse(Player player, Area area, Box box) => !box.MapOwnerOnly ||
        MapRunOf(player)?.Owner is { Length: > 0 } owner && Areas.TryGetValue(player.Instance, out var current)
        && current == area && Saves.SaveNames.Equals(owner, CharacterName(player));

    static Task OwnerRequired(Player player) => Send(player, InstanceChat.ChatLine("You must be the map owner to do this."),
        "0x0017 strongbox requires owner");

    /// <summary>The frames after the click at which a box's guards arrive, one third of them each time.</summary>
    static readonly int[] GuardWaveFrames = [7, 14, 22];

    const double FramesPerSecond = 30;

    /// <summary>Opens a closed box (under the area's gate): its guards spawn, and its loot drops once every guard is dead
    /// (and, when its mods delay the drop, not before its daemons are gone).</summary>
    static async Task Open(Player player, Area area, Box box)
    {
        if (StrongboxCatalog.IsFixedUniqueMapChest(box.Unique))
        {
            var vessel = box with { Phase = 2 };
            area.Boxes![box.Index] = vessel;
            var items = await PlaceRewards(player, vessel);
            Keep(player, area);
            RecordOpenedChest(player);
            await GameEvents.RunContainerOpened(player, box.Unique!);
            if (Survivor(player) is { } viewer)
            {
                try
                {
                    await PresentDrops(viewer, RewardDrops(vessel, items), ChestAnimations.ChestDropDelaySeconds,
                        ChestAnimations.ChestFountainIntervalSeconds, open: () => OpenPresentation(viewer, vessel));
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException or SocketException)
                {
                    Console.WriteLine($"[map-content] {box.Unique} 0x{vessel.Id:x}: presentation ended: {ex.Message}");
                }
            }
            return;
        }
        bool first = area.Boxes!.All(b => StrongboxCatalog.IsFixedUniqueMapChest(b.Unique) || b.Phase == 0 && b.Cycle == 0);
        var now = DateTime.UtcNow;
        var instance = player.Instance;
        double pauseNow = AreaTime(player);
        var waves = StrongboxCatalog.Find(box.Type) is { } type
            ? SummonWaves(player, type, box, now, new Random(unchecked((int)player.Seed ^ box.Index * 7349 ^ box.Cycle * 13)))
            : [];
        var guards = Guards(player, box, first, waves.Count > 0);
        if (guards.Count == 0 && waves.Count == 0)
        {
            Console.WriteLine($"[map-content] strongbox {box.Type}: no supported guards or free cells; remains closed");
            return;
        }
        // The guards come in three waves, 7, 14 and 22 frames after the click (as in every opened box of the official
        // recordings); Tick releases each and spawns it with its dust columns and spawn sounds.
        var arrivals = new List<Wave>();
        for (int i = 0; i < GuardWaveFrames.Length; i++)
        {
            int size = (guards.Count + GuardWaveFrames.Length - 1 - i) / GuardWaveFrames.Length;
            int from = Enumerable.Range(0, i).Sum(j => (guards.Count + GuardWaveFrames.Length - 1 - j) / GuardWaveFrames.Length);
            if (size > 0) arrivals.Add(new(now.AddSeconds(GuardWaveFrames[i] / FramesPerSecond).Ticks, guards.GetRange(from, size)));
        }
        long dropAt = 0;
        if (StrongboxCatalog.Find(box.Type) is { } dropType
            && StrongboxMods.Stat(ItemsFor(player).Mods, dropType, box.Explicits, "chest_delay_drops_until_daemons_finish") > 0)
        {
            // Never before a summon wave the daemons still owe.
            dropAt = Math.Max(now.AddSeconds(DropFrames(Daemons(player, dropType, box).Select(d => d.Daemon)) / FramesPerSecond).Ticks,
                waves.Select(w => w.AtTicks).DefaultIfEmpty(0).Max());
        }
        box = ReleaseWaves(box with { Phase = 1, SpawningStarted = true, PauseUntilTime = pauseNow + 5, Pending = [], DropAtTicks = dropAt, Waves = [.. arrivals.Concat(waves).OrderBy(w => w.AtTicks)] }, now);
        area.Boxes![box.Index] = box;
        Keep(player, area);
        RecordOpenedChest(player, strongbox: true);
        await AdvanceAchievementCounter(player, "DeepwaterAdditionalLeagues1_2");
        // Lock the box in place while its ambush guards spawn and fight; OpenPresentation runs in Tick once all guards
        // are defeated so the lid does not open prematurely while enemies are still spawning in.
        await ActivatePresentation(player, box);
        await SpawnPending(player, area, box);
        if (StrongboxCatalog.Find(box.Type) is { } exiled
            && StrongboxMods.Stat(ItemsFor(player).Mods, exiled, box.Explicits, "chest_spawn_rogue_exiles") is int exiles and > 0)
        {
            var ids = new List<uint>();
            foreach (var spawn in RogueExiles.For(player)) ids.AddRange(await spawn(player, (box.X, box.Y), exiles));
            lock (box.Guards) box.Guards.AddRange(ids);
            Keep(player, area);
            Console.WriteLine($"[map-content] strongbox 0x{box.Id:x}: {exiles} rogue exile(s) asked for, {ids.Count} spawned" +
                (RogueExiles.Any ? "" : " (no module spawns rogue exiles)"));
        }
        if (StrongboxCatalog.Find(box.Type) is { } opened)
        {
            // Traps without chest_play_warning_sound (Arctic freeze, Incandescent ignite, Whispering curse, Reaper's
            // revive, sandstorms) fire immediately on activation; warning-telegraphed traps wait for the warning cue.
            // The spawns above and the opening clip can outlast the opener's stay: the daemons are cast in the box's
            // instance, by the opener while still in it, else by a member.
            Player? Caster() => instance.PlayersExcept(player.Id).Prepend(player).FirstOrDefault(p => CanCarry(p)
                && ReferenceEquals(p.Instance, instance) && p.Connection.PlayerSent && !Returned(player, p));
            void Cast(Player by, bool warning) => CastDaemons(by, area, opened, box,
                new Random(unchecked((int)by.Seed ^ box.Index * 9973 ^ box.Cycle * 31)), warning,
                leftOpener: by != player ? player : null);
            // Nobody may be able to cast at this instant (the opener gone, a member still loading): the warned daemons
            // ask again after the clip, on the clock of anyone still in the box's instance.
            var caster = Caster();
            if (caster is not null) Cast(caster, false);
            var timer = caster ?? instance.PlayersExcept(player.Id).Prepend(player)
                .FirstOrDefault(p => CanCarry(p) && ReferenceEquals(p.Instance, instance));
            if (timer is null) return;
            SendAfter(timer, OpenClipSeconds, () =>
            {
                if (Caster() is { } viewer) Cast(viewer, true);
                return Task.CompletedTask;
            });
        }
    }

    public static List<AreaPopulation.Spawn> Guards(Player player, Box box) => Guards(player, box, false);

    /// <summary>The box's guards: what its mods summon (each mod with <c>summoned_monster_rarity</c>: its
    /// <c>number_of_packs_to_summon</c> packs and <c>number_of_monsters_to_summon</c> single monsters at that rarity; the
    /// implicit ChestSummonNormals is 3 normal packs), one more normal pack by <c>map_strongboxes_additional_pack_chance_%</c>,
    /// and on the instance's first opened box <c>map_first_strongbox_contains_x_additional_rare_monsters</c> rares. Packs
    /// are the instance's own scattered packs by weight (<see cref="InstancePacks(Player)"/>).</summary>
    public static List<AreaPopulation.Spawn> Guards(Player player, Box box, bool first) => Guards(player, box, first, false);

    /// <param name="summoned">The box's daemons bring guards of their own: no stand-in packs.</param>
    static List<AreaPopulation.Spawn> Guards(Player player, Box box, bool first, bool summoned)
    {
        var packs = (box.PackArea is { Length: > 0 } ? Packs.For(box.PackArea) : null) ?? InstancePacks(player);
        if (packs is null || StrongboxCatalog.Find(box.Type) is not { } type) return [];
        var pool = packs.Scattered.Where(p => p.Pack.Entries.Count > 0
            && p.Pack.Entries.All(e => Monsters.Find(e.Variety.ToString()) is { Supported: true })).ToList();
        if (pool.Count == 0) return [];
        var mods = AreaMods(player);
        var random = new Random(unchecked((int)player.Seed ^ box.Index * 397 ^ box.Cycle * 7919));
        var groups = new List<(int Packs, int Monsters, MonsterRarity Rarity)>();
        foreach (var line in StrongboxMods.Lines(ItemsFor(player).Mods, type, box.Explicits))
            if (line.Mod.Stats.Any(s => s.Id == Stat.SummonedMonsterRarity))
                groups.Add((StrongboxMods.Value(line, "number_of_packs_to_summon"), StrongboxMods.Value(line, "number_of_monsters_to_summon"),
                    (MonsterRarity)Math.Clamp(StrongboxMods.Value(line, "summoned_monster_rarity"), 0, 2)));
        // A warband cache's warband (chest_display_summons_<element>_warband).
        var warband = new List<AreaPopulation.Spawn>();
        foreach (var line in StrongboxMods.Lines(ItemsFor(player).Mods, type, box.Explicits))
            foreach (var (stat, id) in Warbands)
                if (StrongboxMods.Value(line, stat) > 0) warband.AddRange(Warband(player, id, box, random));
        // When neither the mods nor daemons provide guards, the implicit three normal packs stand in.
        if (groups.Sum(g => g.Packs + g.Monsters) == 0 && warband.Count == 0 && !summoned) groups = [(3, 0, MonsterRarity.Normal)];
        if (mods.Get(Stat.MapStrongboxesAdditionalPackChancePct) is int extra and > 0 && random.Next(100) < extra)
            groups.Add((1, 0, MonsterRarity.Normal));
        if (first && mods.Get(Stat.MapFirstStrongboxContainsXAdditionalRareMonsters) is int rares and > 0)
            groups.Add((0, rares, MonsterRarity.Rare));
        PackCatalog.Pack PickPack()
        {
            int roll = random.Next(pool.Sum(p => p.Weight));
            foreach (var p in pool) if ((roll -= p.Weight) < 0) return p.Pack;
            return pool[^1].Pack;
        }
        // map_strongboxes_contain_x_faridun_packs: "Guarded by N packs of Afarud Monsters" (ChestSummonFaridun, which a
        // magic or rare box shows): that many packs of the Afarud (the Faridun overworld packs) besides the box's other
        // guards, on every box of the area. Rolled after the others, so a box without them keeps its rolls.
        int faridun = StrongboxMods.AfarudPackCount(ItemsFor(player).Mods, mods);
        var afarud = faridun > 0 ? AfarudPacks() : [];
        if (afarud.Count == 0) faridun = 0;
        int total = groups.Sum(g => g.Packs + g.Monsters) + faridun, spot = 0;
        (int X, int Y) Around(int radius)
        {
            double angle = spot++ * Math.Tau / Math.Max(1, total);
            return (box.X + (int)Math.Round(Math.Cos(angle) * radius), box.Y + (int)Math.Round(Math.Sin(angle) * radius));
        }
        var plans = new List<(PackCatalog.Pack, int, int, MonsterRarity)>();
        var singles = new List<AreaPopulation.Spawn>();
        foreach (var (packCount, monsters, rarity) in groups)
        {
            for (int i = 0; i < packCount; i++)
            {
                var (x, y) = Around(10);
                plans.Add((PickPack(), x, y, rarity));
            }
            for (int i = 0; i < monsters; i++)
            {
                var pack = PickPack();
                var (x, y) = player.Layout.Near(Around(6));
                if (player.Layout.InFeatureArea(x, y)) (x, y) = (box.X, box.Y);
                singles.Add(new(pack.PickVariety(random), x, y, rarity, pack.Id));
            }
        }
        for (int i = 0; i < faridun; i++)
        {
            var (x, y) = Around(10);
            plans.Add((afarud[random.Next(afarud.Count)], x, y, MonsterRarity.Normal));
        }
        double now = AreaTime(player);
        List<(int X, int Y)> occupied;
        using (ProjectileMutation(player, advance: false))
        {
            if (player.Area.Driven && now >= player.Area.Grid.HistoryStart)
            {
                var nearby = new List<EntityId>();
                player.Area.Grid.NearWalkers((box.X, box.Y), 48 + GameArea.WalkSlack, nearby);
                occupied = new List<(int X, int Y)>(nearby.Count + 1) { (box.X, box.Y) };
                for (int i = 0; i < nearby.Count; i++)
                    if (player.Area.Monsters.TryGetValue(nearby[i].Value, out var m) && !m.Dead)
                        occupied.Add(m.Walk.Position(now));
            }
            else
            {
                occupied = new List<(int X, int Y)>(player.Area.Monsters.Count + 1) { (box.X, box.Y) };
                foreach (var m in player.Area.Monsters.Values)
                    if (!m.Dead) occupied.Add(m.Walk.Position(now));
            }
        }
        var spawns = AreaPopulation.AtPacks(plans,
            (x, y) => player.Layout.WalkableFor(x, y, 1) && !player.Layout.InFeatureArea(x, y),
            row => Monsters.Find(row.ToString()) is { Supported: true }, random.Next(), MapModsOf(player)?.PackSizeFactor ?? 1, occupied);
        spawns.AddRange(singles.Where(s => Monsters.Find(s.Variety.ToString()) is { Supported: true }));
        spawns.AddRange(warband);
        return spawns;
    }

    /// <summary>The Afarud's packs: MonsterPacks FaridunOverworld*Pack (rows 3138-3144; the Afarud Shrine's guards are the
    /// first three), without the miniboss pack, where every monster spawns. The client's ChestSummonFaridun daemon
    /// (ChestDaemonSummonFaridun) is not used: the server spawns the packs as it does the other guards.</summary>
    static IReadOnlyList<PackCatalog.Pack> AfarudPacks() =>
    [
        .. new[]
        {
            "FaridunOverworldWarlockPack", "FaridunOverworldHulkPack", "FaridunOverworldZombieFodderPack",
            "FaridunOverworldHumanShieldPack", "FaridunOverworldHumanDaggerPack", "FaridunOverworldBeetlesPack",
            "FaridunOverworldBeetlesZombiesPack",
        }
        .Select(Packs.Find).OfType<PackCatalog.Pack>()
        .Where(p => p.Entries.Count > 0 && p.Entries.All(e => Monsters.Find(e.Variety.ToString()) is { Supported: true })),
    ];

    static readonly (string Stat, string Warband)[] Warbands =
    [
        ("chest_display_summons_fire_warband", "WarbandsFire1"), ("chest_display_summons_cold_warband", "WarbandsCold1"),
        ("chest_display_summons_lightning_warband", "WarbandsLightning1"),
        ("chest_display_summons_chaos_warband", "Renegades"),
    ];

    /// <summary>A warband around the box: a WarbandsPackNumbers row for the area level by its SpawnChance, its count of each
    /// tier (each with its chance; the grunts always), each member a random variety of that tier's WarbandsPackMonsters
    /// list. The leader tier is rare and the elites magic: OUR choice, the tables give no rarity.</summary>
    static List<AreaPopulation.Spawn> Warband(Player player, string id, Box box, Random random)
    {
        var result = new List<AreaPopulation.Spawn>();
        int spot = 0;
        void Add(int variety, MonsterRarity rarity)
        {
            double angle = spot++ * 2.399963229728653;
            var (x, y) = player.Layout.Near((box.X + (int)Math.Round(Math.Cos(angle) * 8), box.Y + (int)Math.Round(Math.Sin(angle) * 8)));
            result.Add(new(variety, x, y, rarity, id));
        }
        if (id == "Renegades")
        {
            // The Chaos faction has no WarbandsPackMonsters row. Only its eight named leaders are original spawns.
            int[] leaders = [4621, 4624, 4633, 4635, 4638, 4640, 4642, 4644];
            var supported = leaders.Where(v => Monsters.Find(v.ToString()) is { Supported: true }).ToArray();
            random.Shuffle(supported);
            // shortcut: use the Acid Caverns pair size until the cache's own spawn count is verified.
            foreach (int leader in supported.Take(2)) Add(leader, MonsterRarity.Unique);
            return result;
        }
        if (ClientTables.TableOrEmpty("WarbandsPackMonsters").Where(r => r.Text("Id") == id).ToArray() is not [var monsters, ..]) return result;
        int level = AreaLevel(player);
        var rows = ClientTables.TableOrEmpty("WarbandsPackNumbers")
            .Where(r => level >= r.Int("MinLevel") && level <= r.Int("MaxLevel") && r.Int("SpawnChance") > 0).ToArray();
        if (rows.Length == 0) return result;
        int roll = random.Next(rows.Sum(r => r.Int("SpawnChance")));
        var numbers = rows.First(r => (roll -= r.Int("SpawnChance")) < 0);
        var tiers = new (string Count, string? Chance, string Varieties, MonsterRarity Rarity)[]
        {
            ("Tier4Number", "__col5", "Tier4_MonsterVarietiesKeys", MonsterRarity.Rare),
            ("Tier3Number", "__col7", "Tier3_MonsterVarietiesKeys", MonsterRarity.Magic),
            ("Tier2Number", "__col9", "Tier2_MonsterVarietiesKeys", MonsterRarity.Normal),
            ("Tier1Number", null, "Tier1_MonsterVarietiesKeys", MonsterRarity.Normal),
        };
        foreach (var (countColumn, chance, column, rarity) in tiers)
        {
            var varieties = monsters.Ints(column).Where(v => Monsters.Find(v.ToString()) is { Supported: true }).ToArray();
            int count = numbers.Int(countColumn);
            if (varieties.Length == 0 || count <= 0 || chance is not null && random.Next(100) >= numbers.Int(chance)) continue;
            for (int i = 0; i < count; i++) Add(varieties[random.Next(varieties.Length)], rarity);
        }
        return result;
    }

    public static bool ClosesAgain(int chance, Random random) => random.Next(100) < chance;

    // The area gate serializes waves, but a final save may run while a birth is awaiting output.
    // Commit each guard and its cursor together. Only a checkpoint compacts the queue.
    sealed class GuardWave(InstanceState owner, Area area, Box box) : IDisposable
    {
        int consumed;
        bool closed;

        public bool Current(Player player) => !retired && !closed && ReferenceEquals(player.Instance, owner);

        // The admission callback runs synchronously inside the create. Retirement cannot
        // observe the new monster without its guard id and the corresponding pending cursor.
        public bool Admit(Action add)
        {
            lock (area)
            {
                if (retired || closed) return false;
                add();
                return true;
            }
        }

        public bool Next(out AreaPopulation.Spawn spawn)
        {
            lock (area)
            {
                if (!retired && !closed && consumed < box.Pending.Count) { spawn = box.Pending[consumed]; return true; }
                spawn = default!;
                return false;
            }
        }

        public void Commit(uint id = 0, bool pirate = false)
        {
            lock (area)
            {
                if (closed) return;
                if (id != 0) box.Guards.Add(id);
                if (pirate) box.WeylamGuards?.Add(id);
                consumed++;
            }
        }

        public void Flush()
        {
            lock (area)
            {
                if (closed || consumed == 0) return;
                box.Pending.RemoveRange(0, consumed);
                consumed = 0;
                owner.ContentState[SaveKey] = JsonSerializer.Serialize(area.Boxes);
            }
        }

        public void Dispose()
        {
            lock (area)
            {
                if (closed) return;
                Flush();
                closed = true;
                if (ReferenceEquals(area.Spawning, this)) area.Spawning = null;
            }
        }
    }

    static async Task SpawnPending(Player player, Area area, Box box)
    {
        byte level = (byte)AreaLevel(player);
        // The area's strongbox monster stats (life, damage, speeds, size) and their drops' item quantity.
        var mods = AreaMods(player);
        int Both(uint mapStat, uint baseStat) => mods.Get(mapStat) + mods.Get(baseStat);
        var effects = new Dictionary<uint, int>
        {
            [Stat.MaximumLifePlusPct] = Both(Stat.MapStrongboxMonstersLifePlusPct, Stat.StrongboxMonstersLifePlusPct),
            [Stat.DamagePlusPct] = Both(Stat.MapStrongboxMonstersDamagePlusPct, Stat.StrongboxMonstersDamagePlusPct),
            [Stat.AttackSpeedPlusPct] = Both(Stat.MapStrongboxMonstersAttackSpeedPlusPct, Stat.StrongboxMonstersAttackSpeedPlusPct),
            [Stat.BaseMovementVelocityPlusPct] = Both(Stat.MapStrongboxMonstersMovementVelocityPlusPct, Stat.StrongboxMonstersMovementVelocityPlusPct),
            [Stat.BaseActorScalePlusPct] = Both(Stat.MapStrongboxMonstersActorScalePlusPct, Stat.StrongboxMonstersActorScalePlusPct),
        }.Where(e => e.Value != 0).ToDictionary(e => e.Key, e => e.Value);
        var extraMods = effects.Count == 0 ? null : new MonsterModSet([], [], new MonsterModEffects(effects));
        int quantity = Both(Stat.MapStrongboxMonstersItemQuantityPlusPct, Stat.StrongboxMonstersItemQuantityPlusPct);
        using var wave = new GuardWave(player.Instance, area, box);
        lock (area)
        {
            if (retired) return;
            area.Spawning = wave;
        }
        while (!player.Closed && !player.LeavingArea && wave.Next(out var spawn))
        {
            if (spawn.Pack == "ChestSummonTormentContinous")
            {
                // Torment can restore a saved waiting spirit even before its birth completes.
                bool consumed = false;
                await MapTorment.SpawnSpiritsAt(player, [(spawn.X, spawn.Y)], level, save => wave.Admit(() =>
                {
                    save();
                    wave.Commit();
                    consumed = true;
                }));
                if (!consumed && wave.Current(player)) wave.Commit();
                continue;
            }
            if (Monsters.Find(spawn.Variety.ToString()) is not { } variety)
            {
                // A guard the catalog does not have can never be spawned: the box must not wait for it for ever
                // (Tick holds the drop while anything is pending).
                wave.Commit();
                Console.WriteLine($"[map-content] strongbox 0x{box.Id:x}: guard variety {spawn.Variety} is not in the catalog, skipped");
                continue;
            }
            if (player.Closed || player.LeavingArea) break;
            bool pirate = box.WeylamGuards is not null && WeylamPirates(spawn);
            uint id = await SpawnPackMonster(0, player, variety, level, spawn.Rarity, spawn.X, spawn.Y,
                unrisen: false, alone: false, extraMods: GuardMods(player, spawn.Pack, extraMods), bulk: true,
                ownedCurrent: () => wave.Current(player), admit: wave.Admit, owned: (guard, monster) =>
                {
                    wave.Commit(guard, pirate);
                    monster.Aggro = true;
                    // Item quantity of the guards' own drops, as the Sulphite enrage's (UtilityFlasks.ItemQuantityFactor).
                    if (quantity != 0) monster.EncounterStats = new Dictionary<uint, int> { [MapSulphite.EnragedQuantity] = quantity * 100 };
                });
            if (id == 0)
            {
                if (!wave.Current(player)) break;
                // Transient disconnect/area-leave: preserve the current guard for the next live tick/member instead of discarding it.
                if (player.Closed || player.LeavingArea) break;
                // Permanent spawn refusal while the player is still active: skip so the box does not wait forever.
                wave.Commit();
                Console.WriteLine($"[map-content] strongbox 0x{box.Id:x}: guard {variety.Id} was not spawned, skipped");
                continue;
            }
            if (!wave.Current(player)) break;
            await SummonEffect(player, spawn.X, spawn.Y);
        }
    }

    /// <summary>The tests' way past the opening clip's real-time wait (tests never wait on real time): release every
    /// waiting wave of the opened boxes and spawn it now.</summary>
    internal static async Task SpawnWavesNow(Player player)
    {
        if (await EnsureAreaAsync(player) is not { Boxes: not null } area) return;
        await area.Gate.WaitAsync();
        try
        {
            foreach (var waiting in area.Boxes.ToArray())
            {
                if (waiting.Phase != 1 || waiting.Waves.Count == 0) continue;
                var released = waiting with
                {
                    Pending = [.. waiting.Pending, .. waiting.Waves.SelectMany(w => w.Spawns)],
                    Waves = [],
                };
                area.Boxes[waiting.Index] = released;
                if (area.Shown.ContainsKey(released.Id)) area.Shown[released.Id] = released;
                Keep(player, area);
                await SpawnPending(player, area, released);
            }
        }
        finally { area.Gate.Release(); }
    }

    /// <summary>The tests' way past the daemons' real-time wait: every open box's drop time is due now. The guard gate
    /// still applies: a box drops only once its guards are dead.</summary>
    internal static async Task DropNow(Player player)
    {
        if (await EnsureAreaAsync(player) is not { Boxes: not null } area) return;
        await area.Gate.WaitAsync();
        try
        {
            foreach (var open in area.Boxes.Where(b => b.Phase == 1 && b.DropAtTicks > 0).ToArray())
            {
                var updated = open with { DropAtTicks = 1 };
                area.Boxes[open.Index] = updated;
                if (area.Shown.ContainsKey(updated.Id)) area.Shown[updated.Id] = updated;
            }
            Keep(player, area);
        }
        finally { area.Gate.Release(); }
    }

    public static async Task Tick(Player player)
    {
        if (player.Closed || player.LeavingArea || await EnsureAreaAsync(player) is not { Boxes: { } boxes } area) return;
        if (area.Zones.Count > 0 || ZoneShare.TryGetValue(player, out var share) && share.Dps > 0
            || Game.HasGroundContact(player, Game.GroundContactSource.Strongbox)) await TickZones(player, area);
        if (retired || player.Closed || player.LeavingArea) return;
        if (!boxes.Any(b => b.Phase == 1)) return;
        await area.Gate.WaitAsync();
        try
        {
            if (retired || player.Closed || player.LeavingArea) return;
            foreach (var waiting in area.Boxes!.Where(b => b.Phase == 1).ToArray())
            {
                bool weylamCleared = waiting.WeylamGuards is { } pirates && !pirates.Any(id =>
                    (player.Area.Monsters.TryGetValue(id, out var monster) || player.Area.DormantRoster.TryGetValue(id, out monster))
                    && !monster.Dead && monster.Life > 0);
                var prior = ReleaseWaves(waiting, DateTime.UtcNow, weylamCleared);
                if (!ReferenceEquals(prior, waiting))
                {
                    area.Boxes[prior.Index] = prior;
                    if (area.Shown.ContainsKey(prior.Id)) area.Shown[prior.Id] = prior;
                    Keep(player, area);
                }
                if (prior.Pending.Count > 0) await SpawnPending(player, area, prior);
                if (retired) return;
                // The drop waits for every guard to die (chest_delay_drops_until_daemons_finish): no branch drops
                // while a wave is still unspawned, a spawn still pending, or a guard still standing. DropAtTicks is
                // only an extra minimum floor on top of that gate.
                bool fighting = prior.Pending.Count > 0 || prior.Waves.Count > 0 || (!prior.SpawningStarted && prior.Guards.Count == 0)
                    || prior.Guards.Any(id => player.Area.Monsters.TryGetValue(id, out var m) && !m.Dead && m.Life > 0);
                if (area.Explosions.Count > 0) await TickCorpseExplosion(player, area, prior, finished: !fighting);
                if (fighting) continue;
                if (prior.DropAtTicks > 0 && DateTime.UtcNow.Ticks < prior.DropAtTicks) continue;
                if (!player.Instance.SetState($"Ambush/rewards/{prior.Index}/{prior.Cycle}")) continue;
                var opened = prior with { Phase = 2 };
                area.Boxes[prior.Index] = opened;
                Keep(player, area);
                var items = await PlaceRewards(player, opened);
                // All guards are dead (and daemons finished): now play the strongbox opening animation in place and
                // fountain the already-committed rewards as the lid swings open (PresentDrops uses CommitAfter for
                // shared drops so disconnect, area exit, or hot-reload never loses rewards).
                await PresentDrops(player, RewardDrops(opened, items), ChestAnimations.ChestDropDelaySeconds,
                    ChestAnimations.ChestFountainIntervalSeconds, open: () => OpenPresentation(player, opened));
                int close = AreaMods(player).Get(Stat.MapStrongboxCloseAfterOpeningChancePct)
                    + (StrongboxCatalog.Find(opened.Type) is { } type
                        ? StrongboxMods.Stat(ItemsFor(player).Mods, type, opened.Explicits, "strongbox_close_after_opening_chance") : 0);
                if (ClosesAgain(close, AreaRng(player)))
                {
                    var closed = opened with { Phase = 0, Cycle = opened.Cycle + 1, Guards = [], WeylamGuards = null, Waves = [], SpawningStarted = false };
                    if (!player.HasClient || !player.Frames.Running)
                    {
                        area.Boxes[prior.Index] = closed;
                        Keep(player, area);
                        foreach (var member in Members(player)) await Present(member, closed, true);
                    }
                    else
                    {
                        var (batchSize, stepSeconds) = ChestAnimations.FountainStep(items.Count, ChestAnimations.ChestFountainIntervalSeconds);
                        double fountainDuration = batchSize > 0
                            ? ChestAnimations.ChestDropDelaySeconds + Math.Max(0, (items.Count - 1) / batchSize) * stepSeconds
                            : 0;
                        double recloseDelay = fountainDuration >= OpenClipSeconds ? fountainDuration + FrameMs / 1000.0 : OpenClipSeconds;
                        var instance = player.Instance;
                        SendAfter(player, recloseDelay, async () =>
                        {
                            if (instance is null) return;
                            var boxArea = Areas.GetOrCreateValue(instance);
                            await boxArea.Gate.WaitAsync();
                            try
                            {
                                if (boxArea.Boxes is null || prior.Index >= boxArea.Boxes.Count) return;
                                if (boxArea.Boxes[prior.Index].Id != opened.Id || boxArea.Boxes[prior.Index].Cycle != opened.Cycle) return;
                                boxArea.Boxes[prior.Index] = closed;
                                instance.ContentState[SaveKey] = JsonSerializer.Serialize(boxArea.Boxes);
                                if (Survivor(instance, player) is { } viewer)
                                    foreach (var member in Members(viewer)) await Present(member, closed, true);
                            }
                            finally { boxArea.Gate.Release(); }
                        });
                    }
                }
            }
        }
        finally { area.Gate.Release(); }
    }

    const double ItemDistanceMin = 3.0, ItemDistanceMax = 8.5;

    static List<(uint Id, WorldItemObject Item, string Log)> RewardDrops(Box box,
        IReadOnlyList<(uint Id, WorldItemObject Ground, string Name)> items)
    {
        var drops = new List<(uint Id, WorldItemObject Item, string Log)>(items.Count);
        foreach (var item in items)
            drops.Add((item.Id, item.Ground, $"strongbox 0x{box.Id:x} drops {item.Name}"));
        return drops;
    }

    static async Task<IReadOnlyList<(uint Id, WorldItemObject Ground, string Name)>> PlaceRewards(Player player, Box box)
    {
        if (Environment.GetEnvironmentVariable("Game_DROPS") == "0" || !GameEvents.AllowsLoot(player)
            || StrongboxCatalog.Find(box.Type) is not { } type) return [];
        var instance = player.Instance;
        var layout = player.Layout;
        var catalog = ItemsFor(player).Mods;
        var rng = AreaRng(player);
        var mods = box.Explicits;
        int BoxStat(string id) => StrongboxMods.Stat(catalog, type, mods, id) + StrongboxMods.RarityStat(catalog, box.Rarity, id);
        int level = AreaLevel(player);
        var contents = StrongboxLoot.Roll(player, type, BoxStat, level, AreaMods(player), rng, box.Corrupted, (box.X, box.Y));
        // StrongboxLoot.Roll already applies party scaling to eligible boxes (excluding Diviner's, Cartographer's, and
        // Vaults of Atziri), so do not double-apply PartyCurrency here.
        GameEvents.RunChestDrops(player, box.Corrupted ? "corrupted strongbox" : "strongbox", box.Type, contents);
        var items = ItemDrops.Stacked(contents);
        bool animate = BoxStat("weapons_drop_animated") != 0;
        List<(uint Id, WorldItemObject Ground, string Name)> groundItems = [];
        foreach (var drop in items)
        {
            // 3.0 to 8.5 cells from the box, as the recorded drops lie.
            double reach = ItemDistanceMin + rng.NextDouble() * (ItemDistanceMax - ItemDistanceMin), turn = rng.NextDouble() * Math.Tau;
            var at = layout.Near((box.X + (int)Math.Round(Math.Cos(turn) * reach), box.Y + (int)Math.Round(Math.Sin(turn) * reach)));
            if (animate && drop.Type.Components.Contains("Weapon")
                && await SpawnAnimatedReward(instance, player, drop, at, (byte)Math.Clamp(level, 1, 100))) continue;
            var ground = new WorldItemObject(at.X, at.Y, drop.Item);
            uint id = instance.Ground.Add(ground, player);
            groundItems.Add((id, ground, ItemsFor(player).ByHash(ground.Item.TypeHash)?.Name ?? drop.Type.Name));
        }
        Console.WriteLine($"[map-content] strongbox 0x{box.Id:x} {Label(player, box)} ({type.Kind}, {type.Items} base items) dropped {groundItems.Count} item(s)");
        return groundItems;
    }

    internal static async Task<bool> SpawnAnimatedReward(InstanceState instance, Player player, ItemDrops.Drop drop,
        (int X, int Y) at, byte level)
    {
        var viewer = !player.Closed && !player.LeavingArea && ReferenceEquals(player.Instance, instance)
            ? player : Survivor(instance, player);
        const string animated = "Metadata/Monsters/AnimatedItem/";
        // shortcut: use the closest existing hostile animated rig; replace it when the box's native variety mapping is available.
        string variant = drop.Type.Class switch
        {
            "Claw" => "TormentAnimatedWeaponClaw",
            "Dagger" or "Rune Dagger" => "AnimatedWeaponWest1",
            "Thrusting One Hand Sword" => "TormentAnimatedWeaponRapier",
            "One Hand Axe" => "AnimatedWeaponMonster1",
            "Two Hand Axe" => "AnimatedWeaponMonster2",
            "One Hand Mace" or "Sceptre" or "Two Hand Mace" => "AnimatedWeaponWest7",
            "Staff" or "Warstaff" => "AnimatedWeaponDescent2",
            "Two Hand Sword" => "AnimatedWeaponMonster4",
            "Bow" => "AnimatedWeaponWest8",
            "Wand" => "AnimatedWeaponWest6",
            _ => "AnimatedWeaponMonster3",
        };
        if (viewer is null || Monsters.Find(animated + variant) is not { Supported: true } variety) return false;
        VisibleItem look = new(0, drop.Type.VisualIdentity, drop.Type.Stance,
            drop.Type.ClassRow is >= 0 and < 255 ? (byte)(drop.Type.ClassRow + 1) : (byte)1);
        IReadOnlyList<VisibleItem> looks = drop.Type.Class == "Bow"
            ? [.. variety.Weapons.Where(w => w.Slot != 1), look with { Slot = 1, Stance = 0xff, Type = 0x68 }]
            : [look];
        bool admitted = false;
        try
        {
            await SpawnMonster(viewer, variety, level, MonsterRarity.Normal, at.X, at.Y,
                name: "Animated Weapon", ownedLooks: looks, bulk: true,
                ownedCurrent: () => ReferenceEquals(viewer.Instance, instance),
                owned: (_, monster) =>
                {
                    monster.NoRewards = true;
                    monster.AnimatedStrongboxWeapon = drop;
                    admitted = true;
                });
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or SocketException)
        {
            // A body already admitted to this instance keeps the item if its viewer disconnects during spawn output.
        }
        return admitted;
    }

    public static void Describe(Player player, JsonObject state)
    {
        if (player.Instance is not { } instance) return;
        if (Areas.TryGetValue(instance, out var area) && area.Boxes is { } boxes)
            state["strongboxes"] = JsonSerializer.SerializeToNode(boxes);
        else if (instance.ContentState.TryGetValue(SaveKey, out string? saved))
            state["strongboxes"] = JsonNode.Parse(saved);
    }

    public static void Leave(Player player)
    {
        if (player.Instance is { } instance && Areas.TryGetValue(instance, out var area)) area.Spawning?.Flush();
        Presented.Remove(player);
        LeaveZones(player);
    }
}
