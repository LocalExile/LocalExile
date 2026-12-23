using System.Text.Json;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Data.Terrain.Generation;
using GameServer.Modding;

namespace GameServer.Modules.Harvest;

/// <summary>
/// The Sacred Grove of a map: the sub-area the generator adds beside a map that rolled the Harvest encounter
/// (ExtraTerrainFeatures HarvestEncounter, its world area HarvestLeague as a record of the map's own level). Its room
/// (NightGarden garden.arm) holds seven plot sites: per site two crops (an Extractor and its Irrigator) and a Pole and a
/// Storage Tank between them. The grove's state belongs to the instance and is shared by the party: which sites hold
/// crops, each crop's colour and seeds, which crop runs, which withered, and the monsters each crop hatched.
/// The memory-line grove (garden_memory_line.arm: ExtraTerrainFeatures HarvestEncounterMemoryLine in a map, or the whole
/// HarvestLeagueMemoryLine area) has five sites of one crop each and no withering.
/// </summary>
public static class SacredGrove
{
    public const string Content = "SacredGrove";
    public const string ObjectRoot = "Metadata/MiscellaneousObjects/Harvest/";
    const string ExtractorType = ObjectRoot + "Extractor", IrrigatorType = ObjectRoot + "Irrigator", PoleType = ObjectRoot + "Pole",
        TankType = ObjectRoot + "StorageTank", SeedType = ObjectRoot + "MonsterSeed";
    const string SaveKey = "Harvest/grove";
    /// <summary>A module-defined monster stat for HarvestLifeScalingPerLevel's more life (handed over in HarvestModule).</summary>
    public static readonly uint LevelMoreLife = Stat.Of("harvest_level_scaling_life_+%_final");
    /// <summary>The monster stat the Doubling scarab's map_harvest_monster_life_+%_final_from_sextant gives.</summary>
    public static readonly uint SextantMoreLife = Stat.Of("harvest_monster_life_+%_final_from_sextant");
    internal static readonly string[] FeatureRows = ["HarvestEncounter", MemoryLineFeature];
    const string MemoryLineFeature = "HarvestEncounterMemoryLine";
    /// <summary>The Overgrown Grove's world area (MapDeviceRecipes RandomContentHarvestGrove): the grove is the whole level.</summary>
    const string MemoryLineArea = "HarvestLeagueMemoryLine";

    const string PortalSeenFlag = "HarvestTutorialPortalSeen",
        EnteredGroveFlag = "HarvestTutorialEnteredSacredGrove",
        OshabiIntroducedFlag = "HarvestTutorialOshabiIntroduced",
        SeedsHarvestedFlag = "HarvestTutorialSeedsHarvested",
        InGardenFlag = "InMyHarvestGarden";
    internal const string OshabiTutorialNpcType = "Metadata/NPC/League/Harvest/HarvestNPCGardenTutorial";
    const int HarvestTutorialCompleteLqf = 1027;
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<GameArea, Dictionary<uint, uint>> GroveOshabiIds = new();
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<GameArea, SemaphoreSlim> OshabiGates = new();
    public enum Phase { Idle, Running, Done, Withered }

    /// <summary>One grove object as it is created: type, place, model, the states set on top of the type's defaults and
    /// its HarvestWorldObject seed list (row, count).</summary>
    public sealed class GroveObject
    {
        public uint Id { get; set; }
        public string Type { get; set; } = "";
        public int X { get; set; }
        public int Y { get; set; }
        public float Rotation { get; set; }
        public string? Model { get; set; }
        public Dictionary<string, int> States { get; set; } = [];
        public List<GroveCrops.SeedCount> Seeds { get; set; } = [];
    }

    public sealed class CropState
    {
        public int Site { get; set; }
        public int Slot { get; set; }
        public int Colour { get; set; }
        public List<GroveCrops.SeedCount> Seeds { get; set; } = [];
        public uint Extractor { get; set; }
        public uint Irrigator { get; set; }
        /// <summary>The seed objects, one per seed; each holds its own seed row (Crop Rotation changes some).</summary>
        public List<uint> SeedObjects { get; set; } = [];
        public Phase Phase { get; set; }
        public List<uint> Monsters { get; set; } = [];
        public List<HatchWork>? PendingHatches { get; set; }
        public int NextHatch { get; set; }
    }

    public sealed record HatchWork(uint SeedObject, int Offset);

    /// <summary>What the lifeforce and experience rules (<see cref="HarvestLifeforce"/>) need of a hatched monster: its
    /// seed's colour and tier, its crop, and whether it grew from a Faridun seed.</summary>
    public sealed record MonsterTag(int Colour, int Tier, int Crop, bool Faridun = false);

    public sealed class Grove
    {
        public List<CropState> Crops { get; set; } = [];
        public Dictionary<uint, GroveObject> Objects { get; set; } = [];
        public Dictionary<uint, MonsterTag> Monsters { get; set; } = [];
        public int Activations { get; set; }
        public int Level { get; set; }
        public bool MemoryLine { get; set; }
        /// <summary>The key of the replacement (<see cref="AddReplacement"/>) that took the grove, which then has no crops;
        /// null for a grove of crops.</summary>
        public string? ReplacedBy { get; set; }
    }

    /// <summary>A replaced grove's place: the centre of the grove's sub-area (on a walkable cell) and the area level.</summary>
    public readonly record struct GroveSite((int X, int Y) Centre, int Level);

    /// <summary>A grove replacement (<see cref="AddReplacement"/>).</summary>
    /// <param name="Key">Saved with the grove, so that <paramref name="Place"/> runs again on a later entry.</param>
    /// <param name="Roll">Runs once when the grove is built, before its crops, with the grove's stats and the area's own
    /// Random; true replaces the grove.</param>
    /// <param name="Place">Puts the replacement's content in the replaced grove, on every entry to the area.</param>
    public sealed record Replacement(string Key, Func<Player, HarvestStats, Random, bool> Roll, Func<Player, GroveSite, Task> Place);

    static Replacement[] Replacements = [];
    static readonly Lock ReplacementsLock = new();

    /// <summary>Lets another module replace a map's Sacred Grove with content of its own. Disposing the result removes
    /// it.</summary>
    public static IDisposable AddReplacement(Replacement replacement)
    {
        lock (ReplacementsLock) Replacements = [.. Replacements, replacement];
        return new Removal(replacement);
    }

    sealed class Removal(Replacement replacement) : IDisposable
    {
        public void Dispose()
        {
            lock (ReplacementsLock) Replacements = [.. Replacements.Where(r => r != replacement)];
        }
    }

    static GroveSite SiteOf(Player player, Grove grove)
    {
        var r = GroveRecords(player.Layout.Level!).First();
        return new(player.Layout.Near(((r.X * 2 + r.W) * 23 / 2, (r.Y * 2 + r.H) * 23 / 2)), grove.Level);
    }

    sealed class Area
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public Grove? Grove;
        public HarvestStats Stats = HarvestStats.None;
        public Random Random = new();
        /// <summary>Whether a crop runs: the tick reads only this while nothing does.</summary>
        public volatile bool Running;
        public bool WholeArea;
        public (int X0, int Y0, int X1, int Y1)[] Rects = [];
        public (int X, int Y)[] Portals = [];

        public bool InGrove((int X, int Y) pos)
        {
            if (WholeArea) return true;
            for (int i = 0; i < Rects.Length; i++)
            {
                var r = Rects[i];
                if (pos.X >= r.X0 && pos.X < r.X1 && pos.Y >= r.Y0 && pos.Y < r.Y1) return true;
            }
            return false;
        }

        public bool NearPortal((int X, int Y) pos, double range)
        {
            double maxSq = range * range;
            for (int i = 0; i < Portals.Length; i++)
            {
                long dx = pos.X - Portals[i].X, dy = pos.Y - Portals[i].Y;
                if (dx * dx + dy * dy <= maxSq) return true;
            }
            return false;
        }
    }

    static readonly RuleTable<InstanceState, Area> Areas = new();

    public static bool IsActivePause(Player player) =>
        player.Instance is { } instance && Areas.TryGetValue(instance, out var area) && area.Running;
    static readonly RuleTable<Player, HashSet<uint>> Presented = new();
    // Rulesets "HarvestRules" (row 105): the client's Harvest ruleset, listed in the area header (0x1d).
    static byte? HarvestRules;
    static string Refusal = "You cannot perform that action while a Harvest encounter is in progress.";

    public static void LoadGameData()
    {
        HarvestRules = ClientTables.TableOrEmpty("Rulesets")
            .FirstOrDefault(r => r.Text("Id") == "HarvestRules") is { } r ? (byte)r.Index : null;
        Refusal = ClientTables.TableOrEmpty("ClientStrings")
            .FirstOrDefault(r => r.Text("Id") == "HarvestDisabledDuringCombat") is { Table: not null } row && row.Text("Text") is { } text
            ? text : "You cannot perform that action while a Harvest encounter is in progress.";
    }

    /// <summary>Whether a monster hatched from one of the instance's crops, with its tag and the grove's stats. Runs per kill:
    /// outside a grove instance it costs one table lookup.</summary>
    public static bool TryMonster(Player player, uint id, out MonsterTag tag, out HarvestStats stats)
    {
        tag = null!;
        stats = HarvestStats.None;
        if (player.Instance is not { } instance || !Areas.TryGetValue(instance, out var area) || area.Grove is not { } grove
            || grove.Monsters.Count == 0) return false;
        lock (grove.Monsters)
            if (!grove.Monsters.TryGetValue(id, out tag!)) return false;
        stats = area.Stats;
        return true;
    }

    public static void Opening(MapOpening request)
    {
        if (!request.Campaign && request.Opening is not null) request.HandledContent.Add(Content);
    }

    /// <summary>The level's grove records (the HarvestEncounter rows' sub-areas), none on any other layout.</summary>
    public static IEnumerable<DoodadRecord> GroveRecords(ServerLevels.Level level) =>
        level.Records.Where(r => r.FeatureRow is { } row && FeatureRows.Contains(row));

    /// <summary>A plot site: its crops (Extractor, Irrigator), two or in a memory-line grove one, and the Pole and Storage
    /// Tank beside them.</summary>
    public sealed record Site(IReadOnlyList<(PlacedTileObject Extractor, PlacedTileObject Irrigator)> Crops, PlacedTileObject? Pole,
        PlacedTileObject? Tank);

    static double Distance(PlacedTileObject a, PlacedTileObject b) => Math.Sqrt((double)(a.X - b.X) * (a.X - b.X) + (double)(a.Y - b.Y) * (a.Y - b.Y));
    static double Distance((double X, double Y) a, PlacedTileObject b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    // Greedy nearest matching: the closest pair first, each left item taking at most one right item, each right item at
    // most `capacity` left items.
    static List<(int Left, int Right)> Match(int left, int right, Func<int, int, double> distance, int capacity = 1)
    {
        var pairs = new List<(int, int, double)>();
        for (int l = 0; l < left; l++)
            for (int r = 0; r < right; r++) pairs.Add((l, r, distance(l, r)));
        var taken = new bool[left];
        var load = new int[right];
        var result = new List<(int, int)>();
        foreach (var (l, r, _) in pairs.OrderBy(p => p.Item3).ThenBy(p => p.Item1).ThenBy(p => p.Item2))
        {
            if (taken[l] || load[r] >= capacity) continue;
            taken[l] = true;
            load[r]++;
            result.Add((l, r));
        }
        return result;
    }

    /// <summary>The grove room's plot sites from its object lines: each Extractor with its nearest Irrigator (about 11
    /// cells apart), each Pole with the two nearest crops and the nearest Storage Tank, in Pole order. Sites without two
    /// crops are left out. With <paramref name="single"/> (the memory-line grove) each Pole takes its one nearest crop.</summary>
    public static List<Site> Sites(IEnumerable<PlacedTileObject> objects, bool single = false)
    {
        var all = objects.ToList();
        var extractors = all.Where(o => o.Type == ExtractorType).ToList();
        var irrigators = all.Where(o => o.Type == IrrigatorType).ToList();
        var poles = all.Where(o => o.Type == PoleType).ToList();
        var tanks = all.Where(o => o.Type == TankType).ToList();
        var crops = Match(extractors.Count, irrigators.Count, (e, i) => Distance(extractors[e], irrigators[i]))
            .OrderBy(p => p.Left).Select(p => (Extractor: extractors[p.Left], Irrigator: irrigators[p.Right])).ToList();
        var middles = crops.Select(c => ((c.Extractor.X + c.Irrigator.X) / 2.0, (c.Extractor.Y + c.Irrigator.Y) / 2.0)).ToList();
        var byPole = Match(crops.Count, poles.Count, (c, p) => Distance(middles[c], poles[p]), capacity: single ? 1 : 2);
        var tankOf = Match(poles.Count, tanks.Count, (p, t) => Distance(poles[p], tanks[t])).ToDictionary(p => p.Left, p => p.Right);
        var sites = new List<Site>();
        for (int p = 0; p < poles.Count; p++)
        {
            var own = byPole.Where(m => m.Right == p).Select(m => crops[m.Left]).ToList();
            if (own.Count == (single ? 1 : 2)) sites.Add(new(own, poles[p], tankOf.TryGetValue(p, out int t) ? tanks[t] : null));
        }
        return sites;
    }

    /// <summary>Where a crop's seeds lie: a grid of 4-cell steps on the Irrigator's side away from its Extractor, nearest
    /// first, on walkable cells not taken by another seed. Fewer cells than seeds put the rest on the Irrigator.</summary>
    public static List<(int X, int Y)> SeedCells(PlacedTileObject extractor, PlacedTileObject irrigator, int count,
        Func<int, int, bool> walkable, HashSet<(int X, int Y)> taken)
    {
        double dx = irrigator.X - extractor.X, dy = irrigator.Y - extractor.Y, length = Math.Max(1, Math.Sqrt(dx * dx + dy * dy));
        (double X, double Y) centre = (irrigator.X + dx / length * 10, irrigator.Y + dy / length * 10);
        var candidates = new List<(int X, int Y, double D)>();
        for (int gy = -5; gy <= 5; gy++)
            for (int gx = -5; gx <= 5; gx++)
            {
                int x = (int)Math.Round(centre.X) + gx * 4, y = (int)Math.Round(centre.Y) + gy * 4;
                double toIrrigator = Math.Sqrt((double)(x - irrigator.X) * (x - irrigator.X) + (double)(y - irrigator.Y) * (y - irrigator.Y));
                double toExtractor = Math.Sqrt((double)(x - extractor.X) * (x - extractor.X) + (double)(y - extractor.Y) * (y - extractor.Y));
                if (toIrrigator < 5 || toExtractor < 7 || taken.Contains((x, y)) || !walkable(x, y)) continue;
                candidates.Add((x, y, Math.Sqrt((x - centre.X) * (x - centre.X) + (y - centre.Y) * (y - centre.Y))));
            }
        var cells = candidates.OrderBy(c => c.D).ThenBy(c => c.Y).ThenBy(c => c.X).Take(count).Select(c => (c.X, c.Y)).ToList();
        foreach (var c in cells) taken.Add(c);
        while (cells.Count < count) cells.Add((irrigator.X, irrigator.Y));
        return cells;
    }

    static IEnumerable<int> Expand(IEnumerable<GroveCrops.SeedCount> seeds) => seeds.SelectMany(s => Enumerable.Repeat(s.Row, s.Count));

    /// <summary>Whether the layout is the whole-area Overgrown Grove (no grove sub-area of a map).</summary>
    static bool WholeArea(Player player, ServerLevels.Level level) => player.Layout.Id == MemoryLineArea && !GroveRecords(level).Any();

    static Grove Build(Player player, HarvestTables tables, HarvestStats stats, int areaLevel, Random random)
    {
        var grove = new Grove { Level = areaLevel };
        var level = player.Layout.Level!;
        bool whole = WholeArea(player, level);
        bool memoryLine = whole || stats.BigHarvest || GroveRecords(level).Any(r => r.FeatureRow == MemoryLineFeature);
        grove.MemoryLine = memoryLine;
        var rects = GroveRecords(level).Select(r => (X0: r.X * 23, Y0: r.Y * 23, X1: (r.X + r.W) * 23, Y1: (r.Y + r.H) * 23)).ToList();
        var lines = level.RoomObjects.Where(o => o.Type.StartsWith(ObjectRoot, StringComparison.Ordinal)
            && (whole || rects.Any(r => o.X >= r.X0 && o.X < r.X1 && o.Y >= r.Y0 && o.Y < r.Y1))).ToList();
        var sites = Sites(lines, memoryLine);
        if (!whole && Replacements.FirstOrDefault(r => r.Roll(player, stats, random)) is { } replacement)
        {
            grove.ReplacedBy = replacement.Key;
            Console.WriteLine($"[harvest] grove area={player.Layout.Id} level={areaLevel}: replaced by {replacement.Key}, no crops");
            return grove;
        }
        if (tables.Level(areaLevel) is not { } values || sites.Count == 0)
        {
            Console.WriteLine($"[harvest] grove area={player.Layout.Id}: {sites.Count} plot sites from {lines.Count} lines; no crops");
            return grove;
        }
        var crops = memoryLine ? GroveCrops.RollMemoryLine(random, tables, values, stats, sites.Count)
            : GroveCrops.Roll(random, tables, values, stats, sites.Count);
        var taken = new HashSet<(int X, int Y)>();
        GroveObject Add(string type, PlacedTileObject at, params (string, int)[] states)
        {
            var o = new GroveObject { Id = player.Instance.World.NewMonsterId(), Type = type, X = at.X, Y = at.Y, Rotation = at.Rotation };
            foreach (var (name, value) in states) o.States[name] = value;
            grove.Objects[o.Id] = o;
            return o;
        }
        foreach (var group in crops.GroupBy(c => c.Site))
        {
            var site = sites[group.Key];
            int first = group.First().Colour;
            if (site.Pole is { } pole) Add(PoleType, pole, ("colour", first));
            if (site.Tank is { } tank) Add(TankType, tank, ("colour", first));
            foreach (var crop in group)
            {
                var (e, i) = site.Crops[crop.Slot];
                var seeds = crop.Seeds.ToList();
                var extractor = Add(ExtractorType, e, ("colour", crop.Colour), ("active", 1));
                var irrigator = Add(IrrigatorType, i, ("colour", crop.Colour), ("plot_colour", crop.Colour));
                extractor.Seeds = irrigator.Seeds = seeds;
                var state = new CropState
                {
                    Site = crop.Site, Slot = crop.Slot, Colour = crop.Colour, Seeds = seeds,
                    Extractor = extractor.Id, Irrigator = irrigator.Id,
                };
                var rows = Expand(seeds).ToList();
                var cells = SeedCells(e, i, rows.Count, (x, y) => player.Layout.WalkableFor(x, y, 1), taken);
                for (int s = 0; s < rows.Count; s++)
                {
                    var seed = Add(SeedType, e with { X = cells[s].X, Y = cells[s].Y, Rotation = (float)(random.NextDouble() * Math.Tau) },
                        ("colour", SeedColour(tables, rows[s], crop.Colour)));
                    seed.Model = tables.Seeds[rows[s]].Model;
                    seed.Seeds = [new(rows[s], 1)];
                    state.SeedObjects.Add(seed.Id);
                }
                grove.Crops.Add(state);
            }
        }
        Console.WriteLine($"[harvest] grove area={player.Layout.Id} level={areaLevel}: {sites.Count} sites, "
            + (memoryLine ? $"{crops.Count} single crops: " : $"{crops.Count / 2} pairs: ")
            + string.Join("; ", grove.Crops.Select(c => $"site {c.Site}.{c.Slot} colour {c.Colour} "
                + string.Join(",", c.Seeds.Select(s => $"{s.Count}x{tables.Seeds[s.Row].Id}")))));
        return grove;
    }

    /// <summary>A seed's own colour (a mixed-colour crop holds seeds of every colour), else its crop's.</summary>
    static int SeedColour(HarvestTables tables, int row, int cropColour) =>
        tables.SeedRow(row) is { Colour: >= HarvestTables.Red and <= HarvestTables.Blue } seed ? seed.Colour : cropColour;

    static void Keep(InstanceState instance, Grove grove) => instance.ContentState[SaveKey] = JsonSerializer.Serialize(grove);

    /// <summary>Whether this instance has a grove: the prepared layout carries a HarvestEncounter (or memory-line)
    /// record, or the whole area is the Overgrown Grove, and the area runs on a map run. The same guard <see cref="Load"/>
    /// uses, so the header (0x1d) and Enter read the same answer.</summary>
    static bool HasGrove(Player player) =>
        player.Instance is not null
        && player.Layout.Level is { } level
        && (WholeArea(player, level) || (AllowsRandomLeagueEncounters(player) && GroveRecords(level).Any()))
        && MapRunOf(player) is not null;

    /// <summary>The header's (0x1d) answer for this player: row 105 when the instance has a grove, else no opinion.</summary>
    public static (byte Row, byte? PreloadGroup)? HeaderRuleset(Player player) =>
        HarvestRules is byte rules && HasGrove(player) ? (rules, null) : null;

    /// <summary>The instance's grove, built on first entry or restored from its saved state (after a module reload);
    /// null on a layout without one. Call under no gate.</summary>
    static async Task<Area?> Load(Player player)
    {
        // The grove plan is the header's answer too: read it instead of re-deciding, so the header and Enter
        // can never disagree. MapRunOf is still read here for the run (Build needs run.Area.Level).
        if (player.Instance is null || !HasGrove(player) || MapRunOf(player) is not { } run) return null;
        var area = Areas.GetOrCreateValue(player.Instance);
        if (area.Grove is not null) return area;
        await area.Gate.WaitAsync();
        try
        {
            if (area.Grove is not null) return area;
            area.Stats = HarvestStats.From(MapModsOf(player));
            var grove = player.Instance.ContentState.TryGetValue(SaveKey, out string? saved) ? JsonSerializer.Deserialize<Grove>(saved) : null;
            // A recreated area (a Mirage, map_is_djinn_recreated_area) has its source's seed and layout but rerolls the
            // grove: its own crops, seeds and monsters (poewiki Mirage: "The Sacred Flora's modifiers and monsters are rerolled").
            uint reroll = MapModsOf(player)?.Get(Stat.MapIsDjinnRecreatedArea) > 0 ? 0x4D495241u : 0u;
            area.Random = new Random(unchecked((int)(player.Seed ^ 0x48525654u ^ reroll) ^ (grove?.Activations ?? 0) * 7919));
            if (grove is null)
            {
                grove = Build(player, HarvestTables.Current, area.Stats, run.Area.Level, area.Random);
                Keep(player.Instance, grove);
            }
            var level = player.Layout.Level!;
            area.WholeArea = WholeArea(player, level);
            area.Rects = [.. GroveRecords(level).Select(r => (r.X * 23, r.Y * 23, (r.X + r.W) * 23, (r.Y + r.H) * 23))];
            area.Portals = [.. player.Layout.AreaTransitions
                .Where(t => t.Transition.Feature is { } f && FeatureRows.Contains(f))
                .Select(t => (t.Transition.GridX, t.Transition.GridY))
                .Where(p => !area.InGrove(p))];
            area.Running = grove.Crops.Any(c => c.Phase == Phase.Running);
            area.Grove = grove;
            return area;
        }
        finally { area.Gate.Release(); }
    }

    internal static IEnumerable<Player> Members(Player player) => Members(player, player.Instance);

    static bool Present(Player player, InstanceState instance) =>
        !player.Closed && !player.LeavingArea && ReferenceEquals(player.Instance, instance);

    static IEnumerable<Player> Members(Player player, InstanceState instance) => instance.PlayersExcept(player.Id)
        .Prepend(player)
        .Where(p => Present(p, instance)).Distinct();

    internal static (QuestObject Object, HarvestTables.ObjectType Type)? Describe(GroveObject o)
    {
        if (!HarvestTables.Current.Objects.TryGetValue(o.Type, out var type) || type.States is not { } states) return null;
        foreach (var (name, value) in o.States) states = states.Set(name, value);
        var quest = new QuestObject(o.X, o.Y, type.Components, o.Rotation, Model: o.Model)
        {
            StateMachine = states,
            HarvestSeeds = [.. o.Seeds.Select(s => ((byte)s.Row, (byte)s.Count))],
        };
        return QuestObject.CanSerialize(type.Components, true) ? (quest, type) : null;
    }

    /// <summary>The object's footprint as the client's object type gives it (positioned_blocking; the soul tree has none).</summary>
    internal static void Block(Player player, GroveObject o)
    {
        var (size, hull) = StationaryCollision.Resolve(o.Type);
        if (size >= 0) player.SetObjectBlocker(o.Id, o.X, o.Y, size, QuestObjectTypes.Find(o.Type)?.ActorOrChest == true, hull,
            blocks: null, phased: !StationaryCollision.StopsPhasing(o.Type));
        else player.RemoveBlocker(o.Id);
    }

    static bool Blocks(GroveObject o) => o.Type != SeedType || o.States.GetValueOrDefault("hatched") == 0 && o.States.GetValueOrDefault("withered") == 0;

    static async Task Present(Player player, GroveObject o)
    {
        var shown = Presented.GetOrCreateValue(player);
        if (shown.Contains(o.Id) || Describe(o) is not var (quest, _)) return;
        byte[] blob = InstanceEntities.CreateObject(o.Id, InstanceEntities.ObjectTypeHash(o.Type), quest.Blob());
        var previousView = Program.ViewOf.Value;
        Program.ViewOf.Value = player;
        try
        {
            await SendWorldCreate(player, o.Id, () => blob, $"grove {o.Type[ObjectRoot.Length..]} 0x{o.Id:x} at ({o.X}, {o.Y})",
                wake: true, awaitBirth: false);
        }
        finally { Program.ViewOf.Value = previousView; }
        if (Blocks(o)) Block(player, o);
        else player.RemoveBlocker(o.Id);
        shown.Add(o.Id);
    }

    internal static async Task MarkEnteredGrove(Player player)
    {
        if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent) return;
        bool firstEntry = !ClientHasQuestFlag(player, EnteredGroveFlag);
        List<string>? toSet = null;
        if (!ClientHasQuestFlag(player, PortalSeenFlag)) (toSet ??= []).Add(PortalSeenFlag);
        if (firstEntry) (toSet ??= []).Add(EnteredGroveFlag);
        if (!ClientHasQuestFlag(player, OshabiIntroducedFlag)) (toSet ??= []).Add(OshabiIntroducedFlag);
        if (!ClientHasQuestFlag(player, InGardenFlag)) (toSet ??= []).Add(InGardenFlag);
        if (toSet is not null) await SetQuestFlags(player, toSet);
        if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent) return;
        uint oshabiId = 0;
        if (!player.Character.HasLeagueQuestFlag(HarvestTutorialCompleteLqf)
            && Npcs.Find(OshabiTutorialNpcType) is { Supported: true } oshabiNpc)
        {
            var gate = OshabiGates.GetValue(player.Area, _ => new SemaphoreSlim(1, 1));
            await gate.WaitAsync();
            try
            {
                if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent) return;
                var ids = GroveOshabiIds.GetOrCreateValue(player.Area);
                bool haveNpc = ids.TryGetValue(player.Id, out oshabiId) && oshabiId != 0;
                if (haveNpc)
                    lock (player.Npcs) haveNpc = player.Npcs.ContainsKey(oshabiId);
                if (!haveNpc)
                {
                    var here = player.Walk.Position(AreaTime(player));
                    var pos = player.Layout.Near((here.X + 8, here.Y));
                    oshabiId = await SpawnNpc(player, oshabiNpc, pos.X, pos.Y, 0f);
                    if (oshabiId != 0) ids[player.Id] = oshabiId;
                }
            }
            finally { gate.Release(); }
        }
        else if (GroveOshabiIds.TryGetValue(player.Area, out var ids))
        {
            var gate = OshabiGates.GetValue(player.Area, _ => new SemaphoreSlim(1, 1));
            await gate.WaitAsync();
            try
            {
                if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent) return;
                ids.TryGetValue(player.Id, out oshabiId);
            }
            finally { gate.Release(); }
        }
        if (firstEntry && !player.Closed && !player.LeavingArea && player.Connection.PlayerSent
            && HarvestTables.Current.OshabiIntroAudio is var (npcRow, audioRow))
            await Send(player, InstanceNpcs.TextAudio(oshabiId, npcRow, audioRow),
                $"0x01c7 Oshabi OshabiIntroduction (NPCs {npcRow}, NPCTextAudio {audioRow})");
    }

    static async Task SyncPresence(Player player, Area area)
    {
        if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent) return;
        var pos = player.Walk.Position(AreaTime(player));
        if (area.InGrove(pos))
        {
            await MarkEnteredGrove(player);
            return;
        }
        if (ClientHasQuestFlag(player, InGardenFlag))
            await SetQuestFlags(player, [InGardenFlag], on: false);
        if (!ClientHasQuestFlag(player, PortalSeenFlag) && area.NearPortal(pos, Quests.SightRange))
            await SetQuestFlags(player, [PortalSeenFlag]);
    }

    /// <summary>GameEvents.LocalGateUsed: updates Sacred Grove entry/exit flags and intro callout immediately on portal use.</summary>
    public static async Task OnLocalGateUsed(Player player)
    {
        if (player.Instance is not { } instance || !Areas.TryGetValue(instance, out var area) || area.Grove is null) return;
        await SyncPresence(player, area);
    }

    public static bool AllPlotsCompleted(Player player)
    {
        if (player.Instance is not { } instance || !Areas.TryGetValue(instance, out var area) || !area.Gate.Wait(0))
            return false;
        try
        {
            return area.Grove is { MemoryLine: false, ReplacedBy: null, Crops.Count: > 0 } grove
                && grove.Crops.Any(crop => crop.Phase == Phase.Done)
                && grove.Crops.All(crop => crop.Phase is Phase.Done or Phase.Withered);
        }
        finally { area.Gate.Release(); }
    }

    /// <summary>Shows the grove's objects to a player entering the area (GameEvents.AreaGenerated).</summary>
    public static async Task Enter(Player player)
    {
        if (await Load(player) is not { Grove: { } grove } area) return;
        bool introduced;
        lock (player.Character.LeagueQuestFlags)
            introduced = player.Character.LeagueQuestFlags.Contains(Quests.League.HarvestOshabiIntroduced);
        if (!introduced)
            await SetLeagueQuestFlags(player, [Quests.League.HarvestOshabiIntroduced]);
        // The client's HarvestRules ruleset must exist before an Extractor turns targetable: its label looks the ruleset up
        // once and the client crashes without it (live 2026-11-18). The ruleset now comes from the header (0x1d row 105),
        // as the official does, so Enter sends only the snapshot.
        if (HarvestRules is byte rules)
        {
            await Send(player, InstanceHarvest.HarvestRulesSnapshot(area.Running, rules),
                $"0x02c9 HarvestRules snapshot (inProgress={area.Running})");
        }
        if (grove.ReplacedBy is { } key)
        {
            if (Replacements.FirstOrDefault(r => r.Key == key) is { } replacement) await replacement.Place(player, SiteOf(player, grove));
            else Console.WriteLine($"[harvest] grove area={player.Layout.Id}: replaced by {key}, which is not loaded; the grove stays empty");
            return;
        }
        GroveObject[] objects;
        await area.Gate.WaitAsync();
        // Copies with their states taken under the gate: a crop starting meanwhile adds state keys (SetStates). A seed
        // list is replaced whole, never changed in place, so the copy shares it.
        try
        {
            objects = [.. grove.Objects.Values.Select(o => new GroveObject
                { Id = o.Id, Type = o.Type, X = o.X, Y = o.Y, Rotation = o.Rotation, Model = o.Model, States = new(o.States), Seeds = o.Seeds })];
        }
        finally { area.Gate.Release(); }
        foreach (var o in objects) await Present(player, o);
        await SyncPresence(player, area);
    }

    static async Task BroadcastHarvestRules(Player player, InstanceState instance, byte rules, bool inProgress)
    {
        byte[] packet = InstanceHarvest.HarvestRulesUpdate(inProgress, rules);
        string label = $"0x02c9 HarvestRules update (inProgress={inProgress})";
        foreach (var member in Members(player, instance))
            await Send(member, packet, label, still: () => Present(member, instance));
    }

    // Sets states on grove objects, keeps the grove, and sends each changed object's StateMachine (0x2bc) to every
    // member that has it.
    static async Task SetStates(Player player, InstanceState instance, Grove grove,
        IEnumerable<(uint Id, string Name, int Value)> changes)
    {
        var changed = new List<GroveObject>();
        foreach (var (id, name, value) in changes)
            if (grove.Objects.TryGetValue(id, out var o))
            {
                o.States[name] = value;
                if (!changed.Contains(o)) changed.Add(o);
            }
        Keep(instance, grove);
        foreach (var member in Members(player, instance))
        {
            var shown = Presented.GetOrCreateValue(member);
            var previousView = Program.ViewOf.Value;
            Program.ViewOf.Value = member;
            try
            {
                foreach (var o in changed)
                {
                    if (Describe(o) is not var (quest, type)) continue;
                    if (!Blocks(o)) member.RemoveBlocker(o.Id);
                    if (!shown.Contains(o.Id)) continue;
                    int index = type.Components.ToList().IndexOf("StateMachine");
                    await SendWorldRecord(member, o.Id,
                        InstanceEntities.StateMachineUpdate(o.Id, (byte)index, quest.StateMachine!), null,
                        still: () => Present(member, instance));
                }
            }
            finally { Program.ViewOf.Value = previousView; }
        }
    }

    /// <summary>A click on a crop (its Extractor or its Irrigator): walk up, then start it, unless another crop runs.</summary>
    public static async Task<bool> Use(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (player.Instance is not { } instance || !Areas.TryGetValue(instance, out var area) || area.Grove is not { } grove) return false;
        int index = grove.Crops.FindIndex(c => c.Extractor == use.TargetId || c.Irrigator == use.TargetId);
        if (index < 0) return false;
        if (player.PlayerLife == 0 || player.Closed || player.LeavingArea) return true;
        var crop = grove.Crops[index];
        var target = grove.Objects[use.TargetId];
        Task End(int action) => SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null,
            still: () => PlayerActionCurrent(player, action));
        if (crop.Phase != Phase.Idle)
        {
            if (crop.Phase == Phase.Withered) await PlayerOf(player).Tell("This crop has withered.");
            else if (crop.Phase == Phase.Done) await PlayerOf(player).Tell("This crop has already been harvested.");
            await End(player.ActionCount);
            return true;
        }
        if (area.Running)
        {
            await PlayerOf(player).Tell(Refusal);
            await End(player.ActionCount);
            return true;
        }
        // The walk stops near the post's footprint even when adjacent seeds/structures surround it.
        int reach = Math.Max(14, StationaryCollision.Resolve(target.Type).Size);
        if (!TryBeginObjectWalk(player, requestedAt, target.X, target.Y, reach, out var walk)) return true;
        var (action, now, here, stop, arrive) = walk;
        if (!use.Started)
            await SendWorldRecord(player, player.Id,
                InstanceProtocol.ActionStarted(player.Id, here.X, here.Y, target.X, target.Y, use.SkillId, use.Sequence, use.Flags, targetObjectId: target.Id), null,
                still: () => PlayerActionCurrent(player, action));
        if (arrive > now) await AreaDelay(player, arrive - now);
        await area.Gate.WaitAsync();
        try
        {
            if (!Present(player, instance) || crop.Phase != Phase.Idle || area.Running || !PlayerActionCurrent(player, action) || player.PlayerLife == 0
                || !PlayerWalk.InWalkUpRange(stop, (target.X, target.Y), reach)) return true;
            await Start(player, instance, area, grove, index);
        }
        finally
        {
            area.Gate.Release();
            await End(action);
        }
        return true;
    }

    const int LabelActivateMaxDistance = 100;

    /// <summary>C→S 0x275: a click on a crop label's Harvest button icon (carries the crop's Irrigator or Extractor id).</summary>
    public static async Task<bool> ActivateFromLabel(Player player, uint targetId)
    {
        if (player.Instance is not { } instance || !Areas.TryGetValue(instance, out var area) || area.Grove is not { } grove) return false;
        int index = grove.Crops.FindIndex(c => c.Irrigator == targetId || c.Extractor == targetId);
        if (index < 0 || !grove.Objects.TryGetValue(targetId, out var target)) return false;
        if (player.PlayerLife == 0 || player.Closed || player.LeavingArea) return true;
        await area.Gate.WaitAsync();
        try
        {
            if (player.PlayerLife == 0 || !Present(player, instance)) return true;
            double now = AreaTime(player);
            if (PlayerActionBlocked(player, now, now)) return true;
            var pos = player.Walk.Position(now);
            long dx = pos.X - target.X, dy = pos.Y - target.Y;
            if (dx * dx + dy * dy > (long)LabelActivateMaxDistance * LabelActivateMaxDistance) return true;
            var crop = grove.Crops[index];
            if (crop.Phase != Phase.Idle)
            {
                if (crop.Phase == Phase.Withered) await PlayerOf(player).Tell("This crop has withered.");
                else if (crop.Phase == Phase.Done) await PlayerOf(player).Tell("This crop has already been harvested.");
                return true;
            }
            if (area.Running)
            {
                await PlayerOf(player).Tell(Refusal);
                return true;
            }
            await Start(player, instance, area, grove, index);
        }
        finally { area.Gate.Release(); }
        return true;
    }

    /// <summary>The monsters one seed hatches: a Tier 4 seed its one boss; any other seed one, a second at the pack size
    /// chance (always above 100%, then a third at the excess), one more at the additional monster chance, and all of
    /// them twice at the duplicated monster chance.</summary>
    public static int MonsterCount(Random random, HarvestStats stats, int tier)
    {
        if (tier >= 4) return 1;
        int count = 1;
        if (stats.PackSize >= 100) { count++; if (random.Next(100) < stats.PackSize - 100) count++; }
        else if (random.Next(100) < stats.PackSize) count++;
        if (random.Next(100) < stats.AdditionalMonsterChance) count++;
        if (random.Next(100) < stats.DuplicatedMonsterChance) count *= 2;
        return count;
    }

    // Under the area's gate.
    static async Task Start(Player player, InstanceState instance, Area area, Grove grove, int index)
    {
        var tables = HarvestTables.Current;
        var crop = grove.Crops[index];
        var random = area.Random;
        crop.Phase = Phase.Running;
        area.Running = true;
        grove.Activations++;
        var changes = new List<(uint, string, int)>
        {
            (crop.Extractor, "start_encounter", 1),
            (crop.Extractor, "active", 0),
            (crop.Irrigator, "inactive", 1),
        };
        // Do not send ("in_combat", 1) to other idle plots here: placedobject.ot schedules Delay(3.0, DisableTargetable),
        // which can fire after a fast (<3s) crop clear and permanently lock remaining idle plots. area.Running already
        // prevents activating a second crop concurrently.
        string withered = "";
        if (grove.Crops.FirstOrDefault(c => c.Site == crop.Site && c != crop) is { Phase: Phase.Idle } pair)
        {
            if (random.Next(100) >= area.Stats.NotWitherChance)
            {
                pair.Phase = Phase.Withered;
                changes.Add((pair.Extractor, "current_state", 4));
                changes.Add((pair.Extractor, "active", 0));
                changes.Add((pair.Irrigator, "inactive", 1));
                changes.AddRange(pair.SeedObjects.Select(id => (id, "withered", 1)));
                withered = $", site {pair.Site}.{pair.Slot} withered";
            }
            else withered = $", site {pair.Site}.{pair.Slot} kept (not-wither chance {area.Stats.NotWitherChance}%)";
        }
        changes.AddRange(crop.SeedObjects.Select(id => (id, "hatched", 1)));
        crop.PendingHatches = [];
        crop.NextHatch = 0;
        foreach (uint seedId in crop.SeedObjects)
        {
            var seedObject = grove.Objects[seedId];
            if (seedObject.Seeds is not [{ } seedRow, ..] || tables.SeedRow(seedRow.Row) is not { } seed
                || Monsters.Find(seed.Monster.ToString()) is not { Supported: true }) continue;
            int count = MonsterCount(random, area.Stats, seed.Tier);
            for (int k = 0; k < count; k++) crop.PendingHatches.Add(new(seedId, k));
        }
        Console.WriteLine($"[harvest] {CharacterName(player)} started site {crop.Site}.{crop.Slot} colour {crop.Colour}{withered}");
        await SetStates(player, instance, grove, changes);
        if (HarvestRules is byte rules)
            await BroadcastHarvestRules(player, instance, rules, inProgress: true);
        foreach (var member in Members(player, instance))
        {
            if (!ClientHasQuestFlag(member, SeedsHarvestedFlag))
                await SetQuestFlags(member, [SeedsHarvestedFlag]);
            if (!member.Character.HasLeagueQuestFlag(HarvestTutorialCompleteLqf))
                await SetLeagueQuestFlags(member, [HarvestTutorialCompleteLqf]);
        }
        await Hatch(player, instance, area, grove, index);
    }

    // The hatch plan belongs to the shared instance. A remaining player can resume it at the first uncommitted spawn.
    static async Task<bool> Hatch(Player player, InstanceState instance, Area area, Grove grove, int index)
    {
        var crop = grove.Crops[index];
        if (crop.PendingHatches is not { } pending) return true;
        Player? Host() => Members(player, instance).FirstOrDefault();

        var tables = HarvestTables.Current;
        byte level = (byte)Math.Clamp(grove.Level, 1, 100);
        var life = new MonsterModSet([], [], new MonsterModEffects(new Dictionary<uint, int>
        {
            [LevelMoreLife] = tables.MoreLife(grove.Level),
            [SextantMoreLife] = area.Stats.MonsterMoreLife,
            [MonsterModCatalog.EncounterLifeStat] = area.Stats.AstrolabeTier * 30,
            [Stat.DamagePlusPct] = area.Stats.AstrolabeTier * 20,
        }.Where(kv => kv.Value != 0).ToDictionary()));
        try
        {
            while (crop.NextHatch < pending.Count)
            {
                if (Host() is not { } host) return false;
                var (seedId, k) = pending[crop.NextHatch];
                var seedObject = grove.Objects[seedId];
                if (seedObject.Seeds is not [{ } seedRow, ..] || tables.SeedRow(seedRow.Row) is not { } seed
                    || Monsters.Find(seed.Monster.ToString()) is not { Supported: true } variety)
                {
                    crop.NextHatch++;
                    continue;
                }
                var tag = new MonsterTag(SeedColour(tables, seed.Row, crop.Colour), seed.Tier, index, seed.Faridun);
                uint id = await global::Game.SpawnEncounterMonster(host, variety, level,
                    seed.Tier >= 4 ? MonsterRarity.Unique : MonsterRarity.Normal, seedObject.X + k % 2 * 3, seedObject.Y + k / 2 * 3,
                    life, () => Present(host, instance), spawnId =>
                    {
                        crop.Monsters.Add(spawnId);
                        lock (grove.Monsters) grove.Monsters[spawnId] = tag;
                    });
                if (id == 0)
                {
                    if (Present(host, instance)) return false;
                    continue;
                }
                crop.NextHatch++;
            }
            if (Host() is not { } viewer) return false;
            // State 2 ends infusion and plays the hatch animation before the seed objects are removed.
            await SetStates(viewer, instance, grove, crop.SeedObjects.Select(id => (id, "hatched", 2)));
            RemoveSeedObjects(viewer, instance, grove, crop.SeedObjects);
            crop.PendingHatches = null;
            crop.NextHatch = 0;
            Console.WriteLine($"[harvest] site {crop.Site}.{crop.Slot}: {crop.Monsters.Count} monsters hatched");
            return true;
        }
        finally { Keep(instance, grove); }
    }

    static void RemoveSeedObjects(Player player, InstanceState instance, Grove grove, IEnumerable<uint> ids)
    {
        var list = ids.ToList();
        if (list.Count == 0) return;
        foreach (uint id in list) grove.Objects.Remove(id);
        foreach (var member in Members(player, instance))
        {
            var shown = Presented.GetOrCreateValue(member);
            var toRemove = new List<uint>();
            foreach (uint id in list)
            {
                member.RemoveBlocker(id);
                if (shown.Remove(id)) toRemove.Add(id);
            }
            if (toRemove.Count > 0)
            {
                var previousView = Program.ViewOf.Value;
                Program.ViewOf.Value = member;
                try
                {
                    foreach (uint id in toRemove)
                        RemoveAfterDelay(member, id, 0.6, $"0x02bd remove hatched Harvest seed 0x{id:x}");
                }
                finally { Program.ViewOf.Value = previousView; }
            }
        }
    }

    /// <summary>Completes a running crop whose monsters are all dead (GameEvents.AreaTick): its Extractor is done, the other
    /// crops can be targeted again, and under Crop Rotation idle crops of other colours roll tier upgrades.</summary>
    public static async Task Tick(Player player)
    {
        if (player.Instance is not { } instance) return;
        if (!Areas.TryGetValue(instance, out var area))
        {
            // After a module reload: the saved grove comes back, and the players already in the area have its objects.
            if (!instance.ContentState.ContainsKey(SaveKey) || await Load(player) is not { Grove: { } restored } loaded
                || !Present(player, instance)) return;
            foreach (var member in Members(player, instance)) Presented.GetOrCreateValue(member).UnionWith(restored.Objects.Keys);
            area = loaded;
        }
        if (area.Grove is not null) await SyncPresence(player, area);
        if (!area.Running || area.Grove is not { } grove || !Present(player, instance) || !area.Gate.Wait(0)) return;
        try
        {
            for (int index = 0; index < grove.Crops.Count; index++)
            {
                var crop = grove.Crops[index];
                if (crop.Phase != Phase.Running) continue;
                if (!await Hatch(player, instance, area, grove, index)) continue;
                if (!Present(player, instance)) break;
                if (crop.Monsters.Any(id => instance.World.Area.Monsters.TryGetValue(id, out var m) && !m.Dead && m.Life > 0)) continue;
                await Complete(player, instance, area, grove, crop);
            }
            area.Running = grove.Crops.Any(c => c.Phase == Phase.Running);
        }
        finally { area.Gate.Release(); }
    }

    // Under the area's gate.
    static async Task Complete(Player player, InstanceState instance, Area area, Grove grove, CropState crop)
    {
        var tables = HarvestTables.Current;
        crop.Phase = Phase.Done;
        var changes = new List<(uint, string, int)>
        {
            (crop.Extractor, "current_state", 4),
            (crop.Extractor, "active", 0),
            (crop.Irrigator, "inactive", 1),
        };
        // Crop Rotation. A changed crop's Extractor and Irrigator and its changed seed objects are created again: a seed's
        // model is part of its creation, and HarvestWorldObject's 0x2bc reader (its creation reader) sets a count per seed
        // row and never drops a row, so a row that left the crop would stay on its label as "0 x" (live 2026-11-20).
        var regrown = new List<GroveObject>();
        if (area.Stats.CropRotation && !grove.MemoryLine && tables.Level(grove.Level) is { } values)
            foreach (var other in grove.Crops.Where(c => c.Phase == Phase.Idle && c.Colour != crop.Colour))
            {
                if (GroveCrops.Upgrade(area.Random, tables, values, other.Colour, other.Seeds, area.Stats.FaridunChance) is not { } seeds) continue;
                other.Seeds = seeds;
                foreach (uint id in (uint[])[other.Extractor, other.Irrigator])
                {
                    grove.Objects[id].Seeds = seeds;
                    regrown.Add(grove.Objects[id]);
                }
                // Every seed object keeps its seed while the new list still has one of it; the others take what is left.
                var left = seeds.ToDictionary(s => s.Row, s => s.Count);
                var changed = new List<GroveObject>();
                foreach (uint id in other.SeedObjects)
                {
                    var seed = grove.Objects[id];
                    if (seed.Seeds is [{ } own] && left.GetValueOrDefault(own.Row) > 0) left[own.Row]--;
                    else changed.Add(seed);
                }
                var spare = new Queue<int>(Expand(seeds.Select(s => s with { Count = left[s.Row] })));
                foreach (var seed in changed)
                {
                    if (!spare.TryDequeue(out int row)) break;
                    seed.Seeds = [new(row, 1)];
                    seed.Model = tables.Seeds[row].Model;
                    regrown.Add(seed);
                }
            }
        Console.WriteLine($"[harvest] site {crop.Site}.{crop.Slot} complete"
            + (regrown.Count > 0 ? $"; Crop Rotation changed {regrown.Count} objects" : ""));
        await SetStates(player, instance, grove, changes);
        if (HarvestRules is byte rules)
            await BroadcastHarvestRules(player, instance, rules, inProgress: grove.Crops.Any(c => c.Phase == Phase.Running));
        if (regrown.Count == 0) return;
        foreach (var member in Members(player, instance))
        {
            var shown = Presented.GetOrCreateValue(member);
            var again = regrown.Where(o => shown.Contains(o.Id)).ToList();
            // Together: a lockstep client's removal is written at the frame end, so one after another they would hold
            // this tick for a frame per object.
            var previousView = Program.ViewOf.Value;
            Program.ViewOf.Value = member;
            try
            {
                await Task.WhenAll(again.Select(o => SendWorldRemoval(member, o.Id, null)));
                if (member.Closed || member.LeavingArea) continue;
                foreach (var o in again)
                {
                    shown.Remove(o.Id);
                    await Present(member, o);
                }
            }
            finally { Program.ViewOf.Value = previousView; }
        }
    }
}
