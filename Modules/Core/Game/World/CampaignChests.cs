using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Data.Terrain.Generation;
using static Game;

/// <summary>
/// Ordinary campaign chests and breakable containers (Barrels, Pots, Urns, Crates, Baskets, Cairns, Boulders,
/// Sarcophagi, Copper/Silver/Golden/Large Chests, Vases, Eggs, Blooms). Every container type is verified against
/// <c>client.db</c> <c>Chests</c> + <c>object_types</c> (exact or <c>InheritsFrom</c>) and
/// <see cref="QuestObject.CanSerialize"/> at startup. Opened state is persisted per <see cref="InstanceState"/>
/// via <see cref="InstanceState.OpenChest(int, int)"/> so party members and re-entries see consistent containers.
/// </summary>
public static class CampaignChests
{
    const string DirectCoffer = "Metadata/Chests/Labyrinth/LabyrinthGenericChestNoFlag";
    const string BaseChestType = "Metadata/Chests/Chest";
    const string ChemistGrainGateType = "Metadata/Chests/StrongBoxes/ChemistGrainGate";
    const string GrainGateChemistStrongboxType = "Metadata/Chests/GrainGate/GrainGateChemistStrongbox";
    const string LabyrinthRewardPrefix = "Metadata/Terrain/Labyrinth/Objects/Rewards/";
    const string HiddenCoffer = "Metadata/Chests/Labyrinth/LabyrinthReward0Generic";
    const string LabyrinthTrove = "Metadata/Chests/Labyrinth/LabyrinthRewardDangerGeneric";
    enum ChestTier { Breakable, Standard, Rich }

    static readonly HashSet<string> SpecialStaticChests = new(StringComparer.OrdinalIgnoreCase)
    {
        ChemistGrainGateType,
        GrainGateChemistStrongboxType,
        PromenadeGarden.Chest,
    };

    sealed record ChestDef(string Id, string Name, string Model, IReadOnlyList<string> Components, int States,
        int MinLevel, int MaxLevel, ChestTier Tier, bool WoodenBarrel, int Rarity, StationaryCollision.ChestProfile Collision);

    sealed record ClusterDef(string Id, IReadOnlyList<(ChestDef Chest, int Weight)> Entries, int MinCount, int MaxCount, int Radius);

    sealed record Theme(string[] Clusters, string[] Standalones);

    sealed record PlacedChest(uint Id, int Index, string Type, int X, int Y, float Rotation, float? Z, string? Wall = null);

    sealed class Area
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public List<PlacedChest>? Chests;
        public readonly Dictionary<uint, bool> Shown = [];
        public int RemainingBreakables;
        public volatile bool AdditionalBreakables;
    }

    /// <summary>Enable the existing hit and projectile callbacks for an instance with module-owned breakables.</summary>
    public static void RegisterBreakables(InstanceState instance) => Areas.GetOrCreateValue(instance).AdditionalBreakables = true;

    internal static bool HasBreakables(Player player) =>
        (player.Instance is { } instance && Areas.TryGetValue(instance, out var area)
            && (area.AdditionalBreakables || Volatile.Read(ref area.RemainingBreakables) > 0))
        || CampaignDoors.HasRemainingSmashables(player);

    static Dictionary<string, ChestDef> Catalog = new(StringComparer.OrdinalIgnoreCase);
    static Dictionary<string, ClusterDef> Clusters = new(StringComparer.OrdinalIgnoreCase);
    static Dictionary<string, Theme> AreaThemes = new(StringComparer.Ordinal);
    static readonly RuleTable<InstanceState, Area> Areas = new();
    static readonly RuleTable<Player, HashSet<uint>> Presented = new();

    // Ordinary campaign wooden/iron chests and biome containers. Never use CopperChest1/2/3, SilverChest1/2/3,
    // GoldenChest1/2/3, CopperChestEpic3, or Chest23/24 as procedural standalones: those models are Labyrinth
    // gauntlet/key troves and Delve/Betrayal reward chests (static room placements from .arm/.tmd still resolve
    // through Catalog when authored by the map).
    static readonly Theme DefaultTheme = new(
        ["BarrelsCrates", "Baskets", "Pots", "BarrelsOld"],
        ["Metadata/Chests/Chest1v1", "Metadata/Chests/Chest1v2", "Metadata/Chests/Chest2v1", "Metadata/Chests/Chest3", "Metadata/Chests/Boulder1", "Metadata/Chests/Boulder2"]);

    static readonly Theme ShoreTheme = new(
        ["Baskets", "BasketsOld", "BarrelsOld", "CairnsSmall"],
        ["Metadata/Chests/Boulder1", "Metadata/Chests/Boulder2", "Metadata/Chests/Boulder3", "Metadata/Chests/Chest1v1", "Metadata/Chests/Chest1v2", "Metadata/Chests/Chest2v1", "Metadata/Chests/BonePile1"]);

    static readonly Theme CavernTheme = new(
        ["BarrelsCratesOld", "CairnsSmall", "BarrelsSmallOld", "InfestationEggsGreenSmall"],
        ["Metadata/Chests/Boulder1", "Metadata/Chests/Boulder2", "Metadata/Chests/Chest2v1", "Metadata/Chests/Chest2v2", "Metadata/Chests/Chest5v1", "Metadata/Chests/BonePile1"]);

    static readonly Theme PrisonTheme = new(
        ["BarrelsCrates", "Barrels", "BarrelsSmall"],
        ["Metadata/Chests/Crate1", "Metadata/Chests/Crate2", "Metadata/Chests/Chest3", "Metadata/Chests/Chest4", "Metadata/Chests/Chest19"]);

    static readonly Theme ForestTheme = new(
        ["Baskets", "CairnsSmall", "BarrelsOld"],
        ["Metadata/Chests/Boulder1", "Metadata/Chests/Boulder2", "Metadata/Chests/TribalChest1", "Metadata/Chests/TribalChest2", "Metadata/Chests/Chest1v1", "Metadata/Chests/Chest5v1"]);

    static readonly Theme CryptTheme = new(
        ["Urns", "Pots", "VaseOldCluster"],
        ["Metadata/Chests/ChurchSarcophagus1", "Metadata/Chests/ChurchSarcophagus2", "Metadata/Chests/Sarcophagus1", "Metadata/Chests/Chest6", "Metadata/Chests/Chest7", "Metadata/Chests/Chest19", "Metadata/Chests/Chest20"]);

    static readonly Theme VaalTheme = new(
        ["GoldPots", "DarkPots", "Urns", "GoldPotsBroken"],
        ["Metadata/Chests/VaalBoneChest1", "Metadata/Chests/Sarcophagus1", "Metadata/Chests/Chest9", "Metadata/Chests/Chest10", "Metadata/Chests/Chest12"]);

    static readonly Theme CityTheme = new(
        ["BarrelsCrates", "VaseCeramicCluster", "VaseNewCluster", "Pots", "VaseOrnateCluster"],
        ["Metadata/Chests/CityBoulder1", "Metadata/Chests/CityBoulder2", "Metadata/Chests/Chest19", "Metadata/Chests/Chest20", "Metadata/Chests/Chest21", "Metadata/Chests/Chest25"]);

    static readonly Theme SewerTheme = new(
        ["BarrelsOld", "InfestationEggsPurpleSmall", "FungalBloomCluster", "BarrelsSmallOld"],
        ["Metadata/Chests/BonePile1", "Metadata/Chests/Crate1", "Metadata/Chests/Chest2v2", "Metadata/Chests/Chest4", "Metadata/Chests/Boulder1"]);

    static readonly Theme TempleOrnateTheme = new(
        ["GoldPots", "SilverPots", "VaseOrnateCluster", "VaseMetalCluster"],
        ["Metadata/Chests/Chest14", "Metadata/Chests/Chest15", "Metadata/Chests/Chest26", "Metadata/Chests/Chest27", "Metadata/Chests/TemplarChest01", "Metadata/Chests/TemplarChest02"]);

    static readonly Theme DesertTheme = new(
        ["MarakethUrns", "CairnsSmall", "Urns", "BasketsOld"],
        ["Metadata/Chests/BonePile1", "Metadata/Chests/TribalChest1", "Metadata/Chests/TribalChest2", "Metadata/Chests/TribalChest3", "Metadata/Chests/Chest5v2", "Metadata/Chests/AmphoraChest1", "Metadata/Chests/AmphoraChest2"]);

    /// <summary>True when <paramref name="areaId"/> resolved to an explicit biome theme rather than <see cref="DefaultTheme"/>.</summary>
    public static bool HasSpecificTheme(string areaId) =>
        AreaThemes.TryGetValue(areaId, out var theme) && !ReferenceEquals(theme, DefaultTheme);

    /// <summary>Loads verified ordinary chests, chest clusters, and area themes from client.db at startup.</summary>
    public static void LoadGameData()
    {
        var catalog = new Dictionary<string, ChestDef>(StringComparer.OrdinalIgnoreCase);
        var byRow = new Dictionary<int, ChestDef>();
        var clusters = new Dictionary<string, ClusterDef>(StringComparer.OrdinalIgnoreCase);
        var themes = new Dictionary<string, Theme>(StringComparer.Ordinal);

        if (ClientTables.Has("Chests"))
        {
            var types = ObjectTypes.All().ToDictionary(t => t.Type, t => t.Row, StringComparer.OrdinalIgnoreCase);
            foreach (var row in ClientTables.Table("Chests"))
            {
                string id = row.Text("Id") ?? "";
                string? inheritsFrom = row.TextOrNull("InheritsFrom");
                bool isSpecial = SpecialStaticChests.Contains(id)
                    || (inheritsFrom is { Length: > 0 } && SpecialStaticChests.Contains(inheritsFrom));
                bool isOrdinary = IsOrdinaryChestRow(id, inheritsFrom);
                bool isLabyrinthReward = id is DirectCoffer or HiddenCoffer or LabyrinthTrove;
                if (!isOrdinary && !isSpecial && !isLabyrinthReward) continue;
                if (!types.TryGetValue(id, out var ot)
                    && !(inheritsFrom is { Length: > 0 } parent && types.TryGetValue(parent, out ot)))
                    continue;
                var components = ObjectTypes.Components(ot);
                if (!QuestObject.CanSerialize(components, haveStateMachine: false)) continue;
                if (!components.Contains("Chest") || !components.Contains("InteractionAction") || components.Contains("MinimapIcon")) continue;
                if (row.Texts("AOFiles").FirstOrDefault() is not { Length: > 0 } model) continue;
                int states = Math.Max(2, ot.IntOrNull("transitionable_num_states") ?? 2);
                int minLevel = row.IntOrNull("MinLevel") ?? 0;
                int maxLevel = row.IntOrNull("MaxLevel") ?? 100;
                string name = row.Text("Name") ?? id.Split('/')[^1];
                bool woodenBarrel = isOrdinary && IsWoodenBarrel(id);
                int rarity = 0;
                if (id == DirectCoffer)
                {
                    // The coffer has a fixed chest rarity roll from LabyrinthChestTier0.
                    var mods = ClientTables.TableOrEmpty("Mods");
                    foreach (int key in row.Ints("ModsKeys"))
                        if (mods.Row(key) is { } mod && mod.IntOrNull("StatsKey1") + 1 == Stat.ChestItemRarityPlusPct)
                            rarity += mod.Int("Stat1Min");
                }
                var tier = isSpecial || isLabyrinthReward ? ChestTier.Rich : woodenBarrel ? ChestTier.Breakable : ClassifyTier(id, name);
                var def = new ChestDef(id, name, model, components, states, minLevel, maxLevel, tier,
                    woodenBarrel, rarity, StationaryCollision.Chest(id));
                catalog[id] = def;
                if (isSpecial && inheritsFrom is { Length: > 0 } specialParent && SpecialStaticChests.Contains(specialParent))
                    catalog.TryAdd(specialParent, def with { Id = specialParent });
                if (isOrdinary)
                    byRow[row.Index] = def;
            }
        }

        if (ClientTables.Has("ChestClusters"))
        {
            foreach (var row in ClientTables.Table("ChestClusters"))
            {
                string id = row.Text("Id") ?? "";
                if (string.IsNullOrEmpty(id) || id.Contains("Synthesis", StringComparison.OrdinalIgnoreCase)
                    || id.Contains("Explosive", StringComparison.OrdinalIgnoreCase)
                    || id.Contains("Wealthy", StringComparison.OrdinalIgnoreCase)
                    || id.Contains("Volatile", StringComparison.OrdinalIgnoreCase)
                    || id.Contains("Bloodworm", StringComparison.OrdinalIgnoreCase)
                    || id.Contains("Parasite", StringComparison.OrdinalIgnoreCase)
                    || id.Contains("Beacon", StringComparison.OrdinalIgnoreCase))
                    continue;
                int[] keys = row.Ints("ChestsKeys");
                int[] weights = row.Ints("__col2");
                var entries = new List<(ChestDef Chest, int Weight)>();
                for (int i = 0; i < keys.Length; i++)
                {
                    if (!byRow.TryGetValue(keys[i], out var chest)) continue;
                    int weight = i < weights.Length && weights[i] > 0 ? weights[i] : 1;
                    entries.Add((chest, weight));
                }
                if (entries.Count == 0) continue;
                int minCount = Math.Clamp(row.IntOrNull("__col3") ?? 3, 2, 6);
                int maxCount = Math.Clamp(row.IntOrNull("__col4") ?? 5, minCount, 7);
                int radius = Math.Clamp(row.IntOrNull("__col5") ?? 8, 5, 12);
                clusters[id] = new ClusterDef(id, entries, minCount, maxCount, radius);
            }
        }

        if (ClientTables.Has("WorldAreas") && ClientTables.Has("Tags"))
        {
            var tagNames = ClientTables.Table("Tags").ToDictionary(r => r.Index, r => r.Text("Id") ?? "");
            foreach (var area in ClientTables.Table("WorldAreas"))
            {
                if (area.Text("Id") is not { Length: > 0 } areaId) continue;
                var tags = area.Ints("AreaTypeTags").Concat(area.Ints("Tags"))
                    .Select(k => tagNames.GetValueOrDefault(k, ""))
                    .Where(t => t.Length > 0)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                themes[areaId] = ResolveTheme(tags);
            }
        }

        Catalog = catalog;
        Clusters = clusters;
        AreaThemes = themes;
    }

    static bool IsOrdinaryChestRow(string id, string? inheritsFrom)
    {
        if (!id.StartsWith("Metadata/Chests/", StringComparison.OrdinalIgnoreCase)) return false;
        if (id.Equals(BaseChestType, StringComparison.OrdinalIgnoreCase)) return false;
        string rest = id["Metadata/Chests/".Length..];
        bool nestedOk = rest.StartsWith("FungalBloom/", StringComparison.OrdinalIgnoreCase);
        if (rest.Contains('/') && !nestedOk) return false;
        if (!string.IsNullOrEmpty(inheritsFrom) && !inheritsFrom.Equals(BaseChestType, StringComparison.OrdinalIgnoreCase))
            return false;
        foreach (string banned in BannedChestTokens)
            if (id.Contains(banned, StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }

    static readonly string[] BannedChestTokens =
    [
        "StrongBox", "Quest", "League", "Labyrinth", "Heist", "Delve", "Incursion", "Expedition", "Sanctum",
        "Blight", "Legion", "Breach", "Abyss", "Harvest", "Betrayal", "Ritual", "Ultimatum", "Settlers",
        "Synthesis", "AtlasBarrel", "AtlasPass", "RandomAtlasContent", "LakeChests", "MemoriesOfZana",
        "LostShipment", "Faridun", "Corrupted", "AlreadyOpened", "Laboratory", "VaultTreasurePile",
        "NoDrops", "Explode", "BarrelTar", "Trick", "Tutorial", "Reliquary", "Valdo", "Mission",
        "Prophecy", "Descent", "Royale", "TreasureHunter", "SideArea", "BootyChest", "SilverChestBathhouse",
        "StatueMakersTools", "ChestGroundDrop", "TidalIsland", "SouthernForest", "VastiriDesert",
    ];

    static bool IsWoodenBarrel(string id) =>
        id[(id.LastIndexOf('/') + 1)..] is "Barrel1" or "Barrel2" or "Barrel3" or "Barrel4" or "Barrel5"
            or "Barrel1old" or "Barrel2old" or "Barrel3old" or "Barrel4old" or "Barrel5old";

    static ChestTier ClassifyTier(string id, string name)
    {
        id = id[(id.LastIndexOf('/') + 1)..];
        if (id.Contains("Epic", StringComparison.OrdinalIgnoreCase)
            || id.Contains("GoldenChest", StringComparison.OrdinalIgnoreCase)
            || id.Contains("SilverChest", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Large Chest", StringComparison.OrdinalIgnoreCase))
            return ChestTier.Rich;
        if (id.Contains("Chest", StringComparison.OrdinalIgnoreCase)
            || id.Contains("Sarcophagus", StringComparison.OrdinalIgnoreCase)
            || id.Contains("Boulder", StringComparison.OrdinalIgnoreCase)
            || id.Contains("Rack", StringComparison.OrdinalIgnoreCase)
            || id.Contains("Corpse", StringComparison.OrdinalIgnoreCase)
            || id.Contains("Bundle", StringComparison.OrdinalIgnoreCase))
            return ChestTier.Standard;
        return ChestTier.Breakable;
    }

    static Theme ResolveTheme(HashSet<string> tags)
    {
        if (tags.Contains("inca") || tags.Contains("temple")
            || tags.Contains("vaal_ruin_area") || tags.Contains("vaal_pyramid_area")) return VaalTheme;
        if (tags.Contains("solaris") || tags.Contains("lunaris")) return TempleOrnateTheme;
        if (tags.Contains("desert_area")) return DesertTheme;
        if (tags.Contains("forestdark")) return ForestTheme;
        if (tags.Contains("church") || tags.Contains("crypt_area") || tags.Contains("library")
            || tags.Contains("mausoleum_area") || tags.Contains("sins")
            || tags.Contains("chamber_of_sins_area") || tags.Contains("catacombs")) return CryptTheme;
        if (tags.Contains("sewers") || tags.Contains("belly_area") || tags.Contains("sewer_area")) return SewerTheme;
        if (tags.Contains("prison") || tags.Contains("barracks") || tags.Contains("prison_area")) return PrisonTheme;
        if (tags.Contains("cavern") || tags.Contains("cave_area") || tags.Contains("mine_area")
            || tags.Contains("mountain") || tags.Contains("snow_area")) return CavernTheme;
        if (tags.Contains("city1") || tags.Contains("city2") || tags.Contains("city3")
            || tags.Contains("urban_sarn_area") || tags.Contains("gardens")
            || tags.Contains("docks") || tags.Contains("aqueduct_area")) return CityTheme;
        if (tags.Contains("shore")) return ShoreTheme;
        if (tags.Contains("southernforest") || tags.Contains("southernforest2")
            || tags.Contains("inland") || tags.Contains("fields_area")) return ForestTheme;
        return DefaultTheme;
    }

    static double DensityMultiplier() =>
        Math.Clamp(SystemSettings.Default.CampaignChestDensityMultiplier, 0, 10);

    static IEnumerable<Player> Members(Player player) => player.Instance.PlayersExcept(player.Id)
        .Prepend(player)
        .Where(p => !p.Closed && !p.LeavingArea && p.Instance == player.Instance).Distinct();

    public static Task OnAreaGenerated(Player player) => EnsureAndPresent(player);
    public static Task OnPlayerEntered(Player player) => EnsureAndPresent(player);

    public static void Leave(Player player) => Presented.Remove(player);

    const string PlanKey = "Promenade/Chests";

    internal static void RestorePromenade(Player player)
    {
        var area = Areas.GetOrCreateValue(player.Instance);
        PromenadeGarden.RestorePlan(player, PlanKey, area.Gate, ref area.Chests, area.Shown,
            static obj => obj.Id, plan => Bind(player.Instance, area, plan));
    }

    static void Bind(InstanceState instance, Area area, List<PlacedChest> plan)
    {
        int breakables = 0;
        foreach (var c in plan)
            if (Catalog.TryGetValue(c.Type, out var def) && def.Tier == ChestTier.Breakable
                && !instance.ChestOpened(c.X, c.Y))
                breakables++;
        Volatile.Write(ref area.RemainingBreakables, breakables);
        area.Chests = plan;
    }

    static async Task EnsureAndPresent(Player player)
    {
        bool labyrinth = LabyrinthTrials.InLabyrinth(player.Layout.Id);
        if (player.Instance is null || player.Layout.Walkable is null
            || (!labyrinth && player.Layout.Id != "Delve_Main" && (IsNonCombatHub(player) || !IsCampaignCombatArea(player.Layout.Id)
                || MapDevices.IsMapArea(player.Layout.Hash))))
            return;
        if (player.Layout.Id == PromenadeGarden.Area) RestorePromenade(player);
        var area = Areas.GetOrCreateValue(player.Instance);
        await area.Gate.WaitAsync();
        try
        {
            if (area.Chests is null)
            {
                var plan = labyrinth ? PlanLabyrinthRewards(player) : Plan(player);
                if (player.Layout.Id == PromenadeGarden.Area)
                    player.Instance.ContentState[PlanKey] = System.Text.Json.JsonSerializer.Serialize(plan);
                Bind(player.Instance, area, plan);
            }
            foreach (var chest in area.Chests!)
                await Present(player, area, chest);
        }
        finally { area.Gate.Release(); }
    }

    static List<(int X, int Y)> QuestChestPositions(Player player, AreaLayout layout)
    {
        var cells = new List<(int X, int Y)>();
        var questRules = QuestsOf(player).Chests(layout.Id);
        if (questRules.Count > 0)
        {
            var placed = new QuestObjectTypes.AreaPlacements(layout.Id, player.Seed, []);
            foreach (var rule in questRules)
                foreach (var p in placed.Of(rule.ChestType))
                    cells.Add((p.X, p.Y));
        }
        if (layout.Level is { } lvl)
        {
            foreach (var o in lvl.TileQuestObjects)
                if (o.Type.StartsWith("Metadata/Chests/", StringComparison.OrdinalIgnoreCase) && !SpecialStaticChests.Contains(o.Type))
                    cells.Add((o.X, o.Y));
            foreach (var o in lvl.RoomObjects)
                if (o.Type.StartsWith("Metadata/Chests/QuestChests/", StringComparison.OrdinalIgnoreCase) && !SpecialStaticChests.Contains(o.Type))
                    cells.Add((o.X, o.Y));
        }
        lock (player.QuestChests)
            foreach (var q in player.QuestChests.Values)
                cells.Add((q.At.X, q.At.Y));
        return cells;
    }

    static List<PlacedChest> PlanLabyrinthRewards(Player player)
    {
        var result = new List<PlacedChest>();
        if (ServerLevels.For(player.Layout.Id, player.Seed) is not { } level) return result;
        foreach (var marker in level.RoomObjects)
        {
            string? type = marker.Type switch
            {
                DirectCoffer => DirectCoffer,
                LabyrinthRewardPrefix + "RewardHidden" => HiddenCoffer,
                LabyrinthRewardPrefix + "RewardDanger" => LabyrinthTrove,
                _ => null,
            };
            if (type is null || !Catalog.ContainsKey(type)) continue;
            result.Add(new PlacedChest(player.Instance.World.TakeObjectId(), result.Count, type,
                marker.X, marker.Y, marker.Rotation, float.IsNaN(marker.Z) ? null : marker.Z));
        }
        return result;
    }

    static List<PlacedChest> Plan(Player player)
    {
        var result = new List<PlacedChest>();
        if (player.Layout.Id == "Delve_Main")
        {
            const string chest = "Metadata/Chests/Chest2v1";
            if (!Catalog.ContainsKey(chest) || player.Layout.Level?.RoomObjects is not { } objects) return result;
            var walls = objects.Where(o => o.Type == "Metadata/Terrain/Leagues/Delve/Objects/DelveWall").ToArray();
            if (walls.Length == 0) return result;
            const string marker = "Metadata/Terrain/Leagues/Delve/Objects/ChestLocators/WalledChest";
            foreach (var point in objects)
            {
                if (point.Type != marker && (point.Type != marker + "Chance" || AreaRng(player).Next(2) != 0)) continue;
                var wall = walls.OrderBy(w => (long)(point.X - w.X) * (point.X - w.X) + (long)(point.Y - w.Y) * (point.Y - w.Y)).First();
                result.Add(new(player.Instance.World.TakeObjectId(), result.Count, chest, point.X, point.Y, point.Rotation,
                    float.IsNaN(point.Z) ? null : point.Z, $"delve.wall.broken.{wall.X}.{wall.Y}"));
            }
            return result;
        }
        double density = DensityMultiplier();
        if (density <= 0 || Catalog.Count == 0 || player.Layout.Walkable is not { } walkable) return result;
        var layout = player.Layout;
        int level = Math.Clamp(LabyrinthDay.AreaLevel(layout.Id, player.Seed), 1, 100);
        var featureAreas = layout.Level?.FeatureAreas ?? [];
        bool InFeatureArea(int x, int y)
        {
            for (int i = 0; i < featureAreas.Count; i++)
            {
                var a = featureAreas[i];
                if (x >= a.X0 && y >= a.Y0 && x < a.X1 && y < a.Y1) return true;
            }
            return false;
        }
        var transitions = layout.AreaTransitions.Select(t => (X: t.Transition.GridX, Y: t.Transition.GridY)).ToList();
        foreach (var (_, t) in layout.AreaTransitions)
            if (t.TeleportTo is { } target)
                transitions.Add(target);
        if (layout.Waypoint is { } wp) transitions.Add((wp.GridX, wp.GridY));
        lock (player.Npcs)
            foreach (var npc in player.Npcs.Values)
                transitions.Add((npc.X, npc.Y));
        if (StashCatalog.In(layout.Hash) is { } stash)
            transitions.Add((stash.X, stash.Y));
        var doorways = DoorwayPositions(layout);
        var arrivals = ArrivalPositions(layout);
        static bool Near((int X, int Y) a, (int X, int Y) b, int d) =>
            (long)(a.X - b.X) * (a.X - b.X) + (long)(a.Y - b.Y) * (a.Y - b.Y) < (long)d * d;
        bool NearArrival((int X, int Y) at, int distance) => arrivals.Any(p => Near(at, p, distance));

        var questChestCells = QuestChestPositions(player, layout);

        // 1. Static ordinary chests authored in .tmd tiles and .arm rooms (e.g. CopperChestEpic3 in golden_chest.arm).
        if (layout.Level is { } lvl)
        {
            var staticSources = lvl.TileChests.Concat(lvl.RoomObjects.Where(o => ServerLevels.IsOrdinaryChestType(o.Type)));
            foreach (var o in staticSources)
            {
                if (!Catalog.TryGetValue(o.Type, out var def)) continue;
                if (InFeatureArea(o.X, o.Y) || NearArrival((o.X, o.Y), 20) || transitions.Any(t => Near((o.X, o.Y), t, 14))) continue;
                if (questChestCells.Any(q => Near(q, (o.X, o.Y), 8))) continue;
                if (result.Any(c => Near((c.X, c.Y), (o.X, o.Y), 3))) continue;
                result.Add(new PlacedChest(player.Instance.World.TakeObjectId(), result.Count, def.Id, o.X, o.Y, o.Rotation,
                    float.IsNaN(o.Z) ? null : o.Z));
            }
        }

        // 2. Seeded ChestClusters + standalone containers scattered over reachable walkable cells.
        var reach = AreaPopulation.Reachable(layout.GridW, layout.GridH, walkable, layout.Anchor);
        if (reach is null) return result;
        int reachableCells = 0;
        var candidates = new List<(int X, int Y)>();
        for (int y = 4; y < layout.GridH - 4; y++)
            for (int x = 4; x < layout.GridW - 4; x++)
            {
                if (!reach[y * layout.GridW + x]) continue;
                reachableCells++;
                if ((x & 7) == 0 && (y & 7) == 0 && layout.WalkableFor(x, y, 2)
                    && !InFeatureArea(x, y) && !Near((x, y), layout.Anchor, 45)
                    && !transitions.Any(t => Near((x, y), t, 30))
                    && !doorways.Any(d => Near((x, y), d, DoorwayClearance)))
                    candidates.Add((x, y));
            }
        if (candidates.Count == 0) return result;

        int seed = unchecked((int)InstanceEntities.ObjectTypeHash(
            FormattableString.Invariant($"campaign-chests:{layout.Hash:x4}:{player.Seed:x8}")));
        var rng = new Random(seed);
        for (int i = candidates.Count - 1; i > 0; i--)
        {
            int j = rng.Next(i + 1);
            (candidates[i], candidates[j]) = (candidates[j], candidates[i]);
        }

        var theme = AreaThemes.GetValueOrDefault(layout.Id, DefaultTheme);
        var themeClusters = theme.Clusters.Select(id => Clusters.GetValueOrDefault(id)).OfType<ClusterDef>().ToList();
        var themeStandalones = theme.Standalones.Select(id => Catalog.GetValueOrDefault(id))
            .OfType<ChestDef>().Where(c => level >= c.MinLevel && level <= c.MaxLevel).ToList();
        if (themeClusters.Count == 0)
            themeClusters = DefaultTheme.Clusters.Select(id => Clusters.GetValueOrDefault(id)).OfType<ClusterDef>().ToList();
        if (themeStandalones.Count == 0)
            themeStandalones = DefaultTheme.Standalones.Select(id => Catalog.GetValueOrDefault(id)).OfType<ChestDef>().ToList();
        if (themeClusters.Count == 0 && themeStandalones.Count == 0) return result;

        int targetGroups = Math.Clamp((int)Math.Round(reachableCells / 18000.0 * density), 3, 14);
        int maxScattered = Math.Clamp((int)Math.Round(48 * density), 8, 96);
        int scatteredStart = result.Count;
        var centres = new List<(int X, int Y)>(result.Select(c => (c.X, c.Y)));
        int placedGroups = 0;

        foreach (var c in candidates)
        {
            if (placedGroups >= targetGroups || result.Count - scatteredStart >= maxScattered) break;
            // Apply landing clearance after the shuffle to preserve the order of unaffected candidates.
            if (NearArrival(c, 30)) continue;
            if (centres.Any(other => Near(other, c, 24)) || questChestCells.Any(q => Near(q, c, 12))) continue;
            bool standalone = themeStandalones.Count > 0 && (themeClusters.Count == 0 || rng.Next(4) == 0);
            if (standalone)
            {
                var def = themeStandalones[rng.Next(themeStandalones.Count)];
                if (!HasPassageClearance(layout, c.X, c.Y, def.Collision, result)) continue;
                result.Add(new PlacedChest(player.Instance.World.TakeObjectId(), result.Count, def.Id, c.X, c.Y,
                    (float)(rng.NextDouble() * Math.Tau), null));
                centres.Add(c);
                placedGroups++;
                continue;
            }

            var cluster = themeClusters[rng.Next(themeClusters.Count)];
            int count = rng.Next(cluster.MinCount, cluster.MaxCount + 1);
            int totalWeight = cluster.Entries.Sum(e => e.Weight);
            int added = 0;
            for (int k = 0; k < count && result.Count - scatteredStart < maxScattered; k++)
            {
                for (int attempt = 0; attempt < 12; attempt++)
                {
                    int dx = k == 0 && attempt == 0 ? 0 : rng.Next(-cluster.Radius, cluster.Radius + 1);
                    int dy = k == 0 && attempt == 0 ? 0 : rng.Next(-cluster.Radius, cluster.Radius + 1);
                    int x = c.X + dx, y = c.Y + dy;
                    if ((uint)x >= (uint)layout.GridW || (uint)y >= (uint)layout.GridH || !reach[y * layout.GridW + x]) continue;
                    if (!layout.WalkableFor(x, y, 2) || InFeatureArea(x, y)) continue;
                    if (NearArrival((x, y), 30) || transitions.Any(t => Near((x, y), t, 20))) continue;
                    if (doorways.Any(d => Near((x, y), d, DoorwayClearance))) continue;
                    if (questChestCells.Any(q => Near(q, (x, y), 8))) continue;
                    if (result.Any(existing => Near((existing.X, existing.Y), (x, y), 3))) continue;
                    int roll = rng.Next(Math.Max(1, totalWeight));
                    var picked = cluster.Entries[^1].Chest;
                    foreach (var (chest, weight) in cluster.Entries)
                        if ((roll -= weight) < 0) { picked = chest; break; }
                    if (!HasPassageClearance(layout, x, y, picked.Collision, result)) continue;
                    result.Add(new PlacedChest(player.Instance.World.TakeObjectId(), result.Count, picked.Id, x, y,
                        (float)(rng.NextDouble() * Math.Tau), null));
                    added++;
                    break;
                }
            }
            if (added > 0)
            {
                centres.Add(c);
                placedGroups++;
            }
        }

        return result;
    }

    // SpawnX/Y belong to the first player. Reserve the layout's possible landings instead, including
    // disabled exits (Overseer's Tower into The Slave Pens) and the walkable offsets used by AreaLayout.Arrival.
    static HashSet<(int X, int Y)> ArrivalPositions(AreaLayout layout)
    {
        var cells = new HashSet<(int X, int Y)> { layout.Anchor };
        foreach (var point in layout.Level?.Entrances ?? [])
        {
            cells.Add((point.X, point.Y));
            cells.Add(layout.Near((point.X, point.Y)));
        }
        foreach (var (_, t) in layout.AreaTransitions)
            cells.Add(t.TeleportTo is null ? layout.Near((t.GridX, t.GridY)) : GateArrival(layout, t));
        if (layout.Waypoint is { } wp) cells.Add(layout.Near((wp.GridX, wp.GridY)));
        return cells;
    }

    const int DoorwayClearance = 12;

    static List<(int X, int Y)> DoorwayPositions(AreaLayout layout)
    {
        var cells = new List<(int X, int Y)>();
        if (layout.Level is not { } lvl) return cells;
        foreach (var o in lvl.TileDoors)
            cells.Add((o.X, o.Y));
        static bool IsDoorOrBlocker(string type)
        {
            if (ServerLevels.IsOrdinaryDoorType(type)) return true;
            if (QuestObjectTypes.Find(type) is { } info && info.Components.Contains("TriggerableBlockage")) return true;
            return type.Contains("Door", StringComparison.OrdinalIgnoreCase)
                || type.Contains("Gate", StringComparison.OrdinalIgnoreCase)
                || type.Contains("Blocker", StringComparison.OrdinalIgnoreCase)
                || type.Contains("Bridge", StringComparison.OrdinalIgnoreCase);
        }
        foreach (var o in lvl.RoomObjects)
            if (IsDoorOrBlocker(o.Type)) cells.Add((o.X, o.Y));
        foreach (var o in lvl.TileQuestObjects)
            if (IsDoorOrBlocker(o.Type)) cells.Add((o.X, o.Y));
        return cells;
    }

    /// <summary>Verifies that placing a container (with player pass-by clearance) at (<paramref name="cx"/>,
    /// <paramref name="cy"/>) alongside already-placed containers does not pinch off any open archway, doorway, bridge,
    /// corridor, or small alcove in a local 17x17 window.</summary>
    static bool HasPassageClearance(AreaLayout layout, int cx, int cy, StationaryCollision.ChestProfile candidate,
        IReadOnlyList<PlacedChest> placed)
    {
        const int radius = 8;
        const int size = radius * 2 + 1;
        const int total = size * size;
        if (!candidate.Blocking) return true;

        Span<byte> cell = stackalloc byte[total]; // bit 0: passable, bit 1: reachable before, bit 2: blocked by chest, bit 3: visited after
        for (int vy = 0; vy < size; vy++)
        {
            int wy = cy + vy - radius;
            for (int vx = 0; vx < size; vx++)
            {
                int wx = cx + vx - radius;
                if ((uint)wx < (uint)layout.GridW && (uint)wy < (uint)layout.GridH && layout.WalkableFor(wx, wy, 2))
                    cell[vy * size + vx] = 1;
            }
        }
        int center = radius * size + radius;
        if ((cell[center] & 1) == 0) return false;

        // 1. Flood-fill locally reachable walkable cells from the candidate before adding the blocker footprint.
        Span<int> queue = stackalloc int[total];
        int head = 0, tail = 0;
        cell[center] |= 2;
        queue[tail++] = center;
        int reachedBorder = 0;
        while (head < tail)
        {
            int idx = queue[head++];
            int x = idx % size, y = idx / size;
            if (x == 0 || y == 0 || x == size - 1 || y == size - 1) reachedBorder++;
            if (x > 0 && (cell[idx - 1] & 3) == 1) { cell[idx - 1] |= 2; queue[tail++] = idx - 1; }
            if (x + 1 < size && (cell[idx + 1] & 3) == 1) { cell[idx + 1] |= 2; queue[tail++] = idx + 1; }
            if (y > 0 && (cell[idx - size] & 3) == 1) { cell[idx - size] |= 2; queue[tail++] = idx - size; }
            if (y + 1 < size && (cell[idx + size] & 3) == 1) { cell[idx + size] |= 2; queue[tail++] = idx + size; }
        }
        if (reachedBorder < 2) return false;

        // 2. Mark candidate chest + player clearance footprint and any nearby already-placed containers.
        static void MarkBox(Span<byte> grid, int lx, int ly, int half)
        {
            int x0 = Math.Max(0, lx - half), x1 = Math.Min(size - 1, lx + half);
            int y0 = Math.Max(0, ly - half), y1 = Math.Min(size - 1, ly + half);
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                    grid[y * size + x] |= 4;
        }
        MarkBox(cell, radius, radius, candidate.Size + 1);
        for (int i = 0; i < placed.Count; i++)
        {
            var existing = placed[i];
            int dx = existing.X - cx, dy = existing.Y - cy;
            if (!Catalog.TryGetValue(existing.Type, out var def) || !def.Collision.Blocking) continue;
            int half = def.Collision.Size + 1;
            if (Math.Abs(dx) <= radius + half && Math.Abs(dy) <= radius + half)
                MarkBox(cell, radius + dx, radius + dy, half);
        }

        // 3. Every remaining locally reachable cell (interior and border) must stay in one connected component.
        int start = -1, remaining = 0;
        for (int i = 0; i < total; i++)
        {
            if ((cell[i] & 6) == 2) // reachable before (2) and not blocked (4)
            {
                if (start < 0) start = i;
                remaining++;
            }
        }
        if (start < 0) return false;

        head = 0; tail = 0;
        cell[start] |= 8;
        queue[tail++] = start;
        int visited = 0;
        while (head < tail)
        {
            int idx = queue[head++];
            visited++;
            int x = idx % size, y = idx / size;
            if (x > 0 && (cell[idx - 1] & 14) == 2) { cell[idx - 1] |= 8; queue[tail++] = idx - 1; }
            if (x + 1 < size && (cell[idx + 1] & 14) == 2) { cell[idx + 1] |= 8; queue[tail++] = idx + 1; }
            if (y > 0 && (cell[idx - size] & 14) == 2) { cell[idx - size] |= 8; queue[tail++] = idx - size; }
            if (y + 1 < size && (cell[idx + size] & 14) == 2) { cell[idx + size] |= 8; queue[tail++] = idx + size; }
        }
        return visited == remaining;
    }

    static Task Create(Player player, PlacedChest chest, ChestDef def, bool opened)
    {
        var blob = new QuestObject(chest.X, chest.Y, def.Components, chest.Rotation, chest.Z, def.Model,
            TransitionState: (byte)(opened ? def.States : 1), Opened: opened).Blob();
        return SendWorldCreate(player, chest.Id,
            () => InstanceEntities.CreateObject(chest.Id, InstanceEntities.ObjectTypeHash(chest.Type), blob),
            chest.Type == PromenadeGarden.Chest ? $"Twilight's End: chest at ({chest.X}, {chest.Y}), opened={opened}" : null,
            wake: true, awaitBirth: false);
    }

    static async Task Present(Player player, Area area, PlacedChest chest)
    {
        var shown = Presented.GetOrCreateValue(player);
        if (shown.Contains(chest.Id)) return;
        if (!Catalog.TryGetValue(chest.Type, out var def)) return;
        bool opened = player.Instance.ChestOpened(chest.X, chest.Y);
        if (chest.Type == PromenadeGarden.Chest)
        {
            opened = player.Character.HasQuestFlag(PromenadeGarden.Complete);
            await Private(player, () => Create(player, chest, def, opened));
        }
        else if (!area.Shown.ContainsKey(chest.Id))
        {
            await Create(player, chest, def, opened);
            area.Shown[chest.Id] = opened;
        }
        if (opened && def.Tier == ChestTier.Breakable) player.RemoveBlocker(chest.Id);
        // A chest is passed by what passes actors and chests (a Shield Charge's steps, 0x141a6f9b0 tests the Chest component
        // with 0x140149cd0): live 2026-12-08, a charge stopped at a cluster of crates the client went through.
        // Plain Positioned bodies also let phasing/Cyclone walks pass (0x141e65ae0).
        else def.Collision.Place(player, chest.Id, chest.X, chest.Y);
        shown.Add(chest.Id);
    }

    internal static bool Contains(Player player, uint target, bool breakableOnly = false) =>
        player.Instance is { } instance && Areas.TryGetValue(instance, out var area)
        && area.Chests?.FirstOrDefault(c => c.Id == target) is { } chest
        && (!breakableOnly || Catalog.GetValueOrDefault(chest.Type)?.Tier == ChestTier.Breakable);

    public static async Task<bool> Use(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (player.Instance is null || !Areas.TryGetValue(player.Instance, out var area)
            || area.Chests?.FirstOrDefault(c => c.Id == use.TargetId) is not { } chest)
            return false;
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return true;
        if (chest.Type == PromenadeGarden.Chest ? player.Character.HasQuestFlag(PromenadeGarden.Complete)
            : player.Instance.ChestOpened(chest.X, chest.Y))
        {
            int current = player.ActionCount;
            await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null,
                still: () => PlayerActionCurrent(player, current));
            return true;
        }
        if (!use.InitialPress && RepeatedInteraction(player, use.TargetId)) return true;
        int size = Catalog.GetValueOrDefault(chest.Type)?.Collision.Size ?? StationaryCollision.Chest(chest.Type).Size;
        if (!TryBeginObjectWalk(player, requestedAt, chest.X, chest.Y, size, out var walk)) return true;
        using var interaction = new ObjectInteraction(player, use.TargetId, walk.Action);
        var (action, now, here, _, arrive) = walk;
        if (!use.Started)
            await SendWorldRecord(player, player.Id,
                InstanceProtocol.ActionStarted(player.Id, here.X, here.Y, chest.X, chest.Y, use.SkillId, use.Sequence, use.Flags,
                    targetObjectId: chest.Id), null, still: () => PlayerActionCurrent(player, action));
        if (arrive > now) await AreaDelay(player, arrive - now);
        await area.Gate.WaitAsync();
        try
        {
            chest = area.Chests!.FirstOrDefault(c => c.Id == use.TargetId) ?? chest;
            if (!PlayerActionCurrent(player, action) || player.PlayerLife == 0 || player.Closed || player.LeavingArea
                || !GameServer.Core.World.PlayerWalk.InWalkUpRange(
                    player.Walk.Position(AreaTime(player)), (chest.X, chest.Y), size))
                return true;
            await Open(player, area, chest, action);
        }
        finally
        {
            area.Gate.Release();
            await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null,
                still: () => PlayerActionCurrent(player, action));
        }
        return true;
    }

    /// <summary>GameEvents.ChestsOpened: chest-opening warcries open nearby campaign chests and breakables.</summary>
    public static Task OpenNear(Player player, (int X, int Y) at, int radius) => OpenNear(player, at, radius, false);

    /// <summary>GameEvents.BreakablesHit: a skill hit or projectile landing at a point breaks the breakables (barrels,
    /// pots, urns) and smashable doors within its radius, as a chest-opening warcry does. Chests themselves are not opened by a hit.</summary>
    public static async Task BreakablesHit(Player player, (int X, int Y) at, int radius)
    {
        await OpenNear(player, at, radius, breakablesOnly: true);
        await CampaignDoors.BreakSmashablesNear(player, at, radius);
    }

    static (int X, int Y) ResolveSightOrigin(Player player, (int X, int Y) at)
    {
        if (player.Layout.Sight is not { } sight) return at;
        if (at.X >= 0 && at.Y >= 0 && at.X < player.Layout.GridW && at.Y < player.Layout.GridH && sight(at.X, at.Y) >= 1)
            return at;
        return player.Layout.Near(at);
    }

    internal static async Task OpenNear(Player player, (int X, int Y) at, int radius, bool breakablesOnly)
    {
        if (player.Instance is not { } instance || !Areas.TryGetValue(instance, out var area) || area.Chests is null) return;
        if (breakablesOnly && Volatile.Read(ref area.RemainingBreakables) <= 0) return;
        // A hit is a hot path (every projectile end, every attack): it never waits for the chest gate, as
        // BreakWoodenBarrels does not; what this hit misses, the next one breaks.
        if (breakablesOnly) { if (!area.Gate.Wait(0)) return; }
        else await area.Gate.WaitAsync();
        try
        {
            var sightFrom = breakablesOnly ? ResolveSightOrigin(player, at) : at;
            for (int i = 0; i < area.Chests.Count; i++)
            {
                var chest = area.Chests[i];
                if (player.Closed || player.LeavingArea || !ReferenceEquals(player.Instance, instance)) return;
                if (chest.Type is not (DirectCoffer or HiddenCoffer or LabyrinthTrove) && !instance.ChestOpened(chest.X, chest.Y)
                    && (long)(chest.X - at.X) * (chest.X - at.X) + (long)(chest.Y - at.Y) * (chest.Y - at.Y) <= (long)radius * radius
                    && (!breakablesOnly || Catalog.TryGetValue(chest.Type, out var definition) && definition.Tier == ChestTier.Breakable
                        && MeleeArcSight(player, sightFrom, (chest.X, chest.Y))))
                    await Open(player, area, chest);
            }
        }
        finally { area.Gate.Release(); }
    }

    internal static async Task BreakablesAlongSegment(Player player, (int X, int Y) from, (int X, int Y) to, int radius)
    {
        if (!HasBreakables(player)) return;
        if (player.Instance is { } instance && Areas.TryGetValue(instance, out var area)
            && Volatile.Read(ref area.RemainingBreakables) > 0 && area.Chests is { Count: > 0 }
            && area.Gate.Wait(0))
        {
            try
            {
                double segDx = to.X - from.X, segDy = to.Y - from.Y;
                double lenSq = segDx * segDx + segDy * segDy;
                double rSq = (double)radius * radius;
                for (int i = 0; i < area.Chests.Count; i++)
                {
                    var chest = area.Chests[i];
                    if (player.Closed || player.LeavingArea || !ReferenceEquals(player.Instance, instance)) return;
                    if (instance.ChestOpened(chest.X, chest.Y)) continue;
                    if (!Catalog.TryGetValue(chest.Type, out var definition) || definition.Tier != ChestTier.Breakable) continue;
                    double t = lenSq > 0 ? Math.Clamp(((chest.X - from.X) * segDx + (chest.Y - from.Y) * segDy) / lenSq, 0.0, 1.0) : 0.0;
                    double px = from.X + segDx * t, py = from.Y + segDy * t;
                    double dx = chest.X - px, dy = chest.Y - py;
                    if (dx * dx + dy * dy > rSq) continue;
                    var sightFrom = ResolveSightOrigin(player, ((int)Math.Round(px), (int)Math.Round(py)));
                    if (MeleeArcSight(player, sightFrom, (chest.X, chest.Y)))
                        await Open(player, area, chest);
                }
            }
            finally { area.Gate.Release(); }
        }
        await CampaignDoors.BreakSmashablesAlongSegment(player, from, to, radius);
    }

    internal static async Task BreakWoodenBarrels(Player player, Func<bool> active, Func<int> radius)
    {
        if (player.Instance is not { } instance || !Areas.TryGetValue(instance, out var area)
            || area.Chests is not { } chests || player.Layout.Sight is not { } sight || !area.Gate.Wait(0)) return;
        try
        {
            for (int index = 0; index < chests.Count; index++)
            {
                var candidate = chests[index];
                if (!Catalog.TryGetValue(candidate.Type, out var def) || !def.WoodenBarrel
                    || instance.ChestOpened(candidate.X, candidate.Y)) continue;
                var at = player.Walk.Position(AreaTime(player));
                var target = (candidate.X, candidate.Y);
                long dx = (long)target.X - at.X, dy = (long)target.Y - at.Y;
                int reach = radius();
                if (dx * dx + dy * dy > (long)reach * reach || ClientPathfinder.LineBelow(at, target, sight, 1)) continue;
                if (!ReferenceEquals(player.Instance, instance) || !active()) return;
                await Open(player, area, candidate);
            }
        }
        finally { area.Gate.Release(); }
    }

    static async Task Open(Player player, Area area, PlacedChest chest, int? action = null)
    {
        if (chest.Wall is { } wall && !player.Instance.ContentState.ContainsKey(wall)) return;
        if (!Catalog.TryGetValue(chest.Type, out var def)) return;
        if (chest.Type == PromenadeGarden.Chest)
        {
            await OpenGarden(player, chest, def, action);
            return;
        }
        if (!player.Instance.OpenChest(chest.X, chest.Y)) return;
        if (def.Tier == ChestTier.Breakable) Interlocked.Decrement(ref area.RemainingBreakables);
        else RecordOpenedChest(player);
        if (MapStrongboxes.BarrelBlasts(chest.Type)) _ = MapStrongboxes.BarrelBlast(player, (chest.X, chest.Y));

        // S→C 0x01bd (ChestUpdate) opens the chest in place: no entity removal/recreation flash, plays the client's
        // native directional open/break animation and SoundEvents from frame 0, and drops the nameplate.
        area.Shown[chest.Id] = true;
        if (def.Tier == ChestTier.Breakable)
            foreach (var member in Members(player)) member.RemoveBlocker(chest.Id);

        await ChestAnimations.Open(player, chest.Id);
        var placed = PlaceLoot(player, chest, def, RollLoot(player, chest, def));
        double dropDelay = def.Tier == ChestTier.Breakable
            ? ChestAnimations.BreakableDropDelaySeconds
            : ChestAnimations.ChestDropDelaySeconds;
        double stagger = def.Tier == ChestTier.Breakable
            ? ChestAnimations.BreakableFountainIntervalSeconds
            : ChestAnimations.ChestFountainIntervalSeconds;
        if (placed.Count > 0) await PresentDrops(player, placed, dropDelay, stagger);
    }

    // Clicks and area-opening skills share the area gate. Recheck after waiting for the
    // character's quest gate, then commit both the claim and loot before the first send.
    static async Task OpenGarden(Player player, PlacedChest chest, ChestDef def, int? action)
    {
        if (!PromenadeGarden.Unlocked(player))
        {
            await PromenadeGarden.Locked(player);
            return;
        }
        await player.Character.QuestGate.WaitAsync();
        try
        {
            if (player.Closed || player.LeavingArea || player.PlayerLife == 0 || HardcoreProgressBlocked(player)
                || action is int token && !PlayerActionCurrent(player, token)
                || player.Character.HasQuestFlag(PromenadeGarden.Complete) || !PromenadeGarden.Unlocked(player)) return;
            var drops = RollLoot(player, chest, def);
            if (drops.Count == 0 || CommitQuestFlags(player, [PromenadeGarden.Complete]) is not { } change) return;
            RecordOpenedChest(player);
            var placed = PlaceLoot(player, chest, def, drops);
            await PresentDrops(player, placed, ChestAnimations.ChestDropDelaySeconds,
                ChestAnimations.ChestFountainIntervalSeconds, async () =>
                {
                    await PublishQuestFlags(player, change);
                    await Private(player, () => ChestAnimations.Open(player, chest.Id));
                });
        }
        finally { player.Character.QuestGate.Release(); }
    }

    // loot_constants (campaign_chest.*): per chest tier gold multiplier and chance, and the area level from which maps can drop.
    static readonly LootConstant MapMinLevel = new("campaign_chest.map_min_level", 58),
        RichGoldMultiplier = new("campaign_chest.rich.gold_multiplier", 0.8),
        StandardGoldMultiplier = new("campaign_chest.standard.gold_multiplier", 0.6),
        StandardGoldChancePct = new("campaign_chest.standard.gold_chance_pct", 60),
        BreakableGoldMultiplier = new("campaign_chest.breakable.gold_multiplier", 0.4),
        BreakableGoldChancePct = new("campaign_chest.breakable.gold_chance_pct", 25);

    static IReadOnlyList<ItemDrops.Drop> RollLoot(Player player, PlacedChest chest, ChestDef def)
    {
        if (Environment.GetEnvironmentVariable("Game_DROPS") == "0" || !GameEvents.AllowsLoot(player)) return [];
        int level = Math.Clamp(LabyrinthDay.AreaLevel(player.Layout.Id, player.Seed), 1, 100);
        int charLevel = player.Pools.Level;
        string areaId = player.Layout.Id;
        // Area quantity/rarity and the party's bonus; never the player's own (ContainerLoot).
        var scale = ContainerLoot.Of(player, areaLevel: level, at: (chest.X, chest.Y));
        int areaIir = scale.IncreasedRarity();
        double areaIiq = scale.AreaQuantity, goldIiq = scale.GoldQuantity;
        var rules = LeagueFor(player).Rules;
        double chestQty = scale.Quantity() * Math.Max(0, rules.ItemDropMultiplier);
        double chestRar = Math.Max(0, rules.EquipmentRarityMultiplier);
        // "Chests have X% increased Item Rarity" (Vaults of Atziri: 2500-3500%).
        int chestIir = areaIir + def.Rarity + (MapModsOf(player)?.Get(Stat.MapChestItemRarityPlusPct) ?? 0);
        var rng = AreaRng(player);
        var drops = DropsFor(player);
        var league = LeagueFor(player);
        var chestContext = DropContext.Container(areaId: areaId, leagueId: league.Id, hardMode: league.HardMode);
        var rolled = new List<ItemDrops.Drop>();
        if (chest.Wall is not null)
        {
            int baseRow = rng.Next(4) == 0 ? rng.Next(306, 309) : rng.Next(269, 279);
            if (ItemsFor(player).Row(baseRow) is { Supported: true } reward)
                rolled.Add(new(ItemCatalog.Create(reward), reward));
        }
        else switch (def.Tier)
        {
            case ChestTier.Rich when def.Id == PromenadeGarden.Chest:
                if (drops.UniqueDrop(level, rng, itemLevel: level, context: chestContext) is not { } reward) return [];
                rolled.Add(reward);
                break;
            case ChestTier.Rich:
                // 2–4 Rare-rarity rolls + gold (matching Large/Silver/Golden Chests), plus Tier 1 map chance at L58+.
                rolled.AddRange(drops.Roll(level, MonsterRarity.Rare, rng, increasedRarity: chestIir, quantityMultiplier: chestQty,
                    rarityMultiplier: chestRar, mapTier: 0, mods: null, areaId: areaId, scarabQuantity: 1, characterLevel: charLevel, areaLevel: level, weights: null,
                    context: chestContext, equipmentLevelBonus: 0, categoryMultipliers: scale.Categories));
                if (SpecialStaticChests.Contains(def.Id))
                    rolled.AddRange(drops.Roll(level, MonsterRarity.Magic, rng, increasedRarity: chestIir, quantityMultiplier: chestQty,
                        rarityMultiplier: chestRar, mapTier: 0, mods: null, areaId: areaId, scarabQuantity: 1, characterLevel: charLevel, areaLevel: level, weights: null,
                    context: chestContext, equipmentLevelBonus: 0, categoryMultipliers: scale.Categories));
                if (level >= MapMinLevel.Value && drops.Map(level, MonsterRarity.Rare, mapTier: 0, rng, chanceFactor: areaIiq) is { } richMap)
                    rolled.Add(richMap);
                if (drops.Gold(level, MonsterRarity.Rare, rng, multiplier: RichGoldMultiplier.Value * rules.GoldMultiplier * SystemSettings.Default.GoldDropMultiplier, increasedRarity: areaIir, quantityFactor: goldIiq) is { } richGold) rolled.Add(richGold);
                break;
            case ChestTier.Standard:
                // 1–2 Magic-rarity rolls + moderate gold (Copper/Tribal/Sarcophagus/Boulder), plus Tier 1 map chance at L58+.
                rolled.AddRange(drops.Roll(level, MonsterRarity.Magic, rng, increasedRarity: chestIir, quantityMultiplier: chestQty,
                    rarityMultiplier: chestRar, mapTier: 0, mods: null, areaId: areaId, scarabQuantity: 1, characterLevel: charLevel, areaLevel: level, weights: null,
                    context: chestContext, equipmentLevelBonus: 0, categoryMultipliers: scale.Categories));
                if (level >= MapMinLevel.Value && drops.Map(level, MonsterRarity.Magic, mapTier: 0, rng, chanceFactor: areaIiq) is { } stdMap)
                    rolled.Add(stdMap);
                if (rng.Next(100) < StandardGoldChancePct.Value && drops.Gold(level, MonsterRarity.Magic, rng, multiplier: StandardGoldMultiplier.Value * rules.GoldMultiplier * SystemSettings.Default.GoldDropMultiplier, increasedRarity: areaIir, quantityFactor: goldIiq) is { } stdGold) rolled.Add(stdGold);
                break;
            default:
                // Breakables (Barrels/Pots/Urns/Baskets/Crates/Cairns/Vases): Normal-rarity roll (~35% for 1 item) + small gold.
                rolled.AddRange(drops.Roll(level, MonsterRarity.Normal, rng, increasedRarity: chestIir, quantityMultiplier: chestQty,
                    rarityMultiplier: chestRar, mapTier: 0, mods: null, areaId: areaId, scarabQuantity: 1, characterLevel: charLevel, areaLevel: level, weights: null,
                    context: chestContext, equipmentLevelBonus: 0, categoryMultipliers: scale.Categories));
                if (rng.Next(100) < BreakableGoldChancePct.Value && drops.Gold(level, MonsterRarity.Normal, rng, multiplier: BreakableGoldMultiplier.Value * rules.GoldMultiplier * SystemSettings.Default.GoldDropMultiplier, increasedRarity: areaIir, quantityFactor: goldIiq) is { } smallGold) rolled.Add(smallGold);
                break;
        }
        GameEvents.RunChestDrops(player, "chest", def.Id, rolled);
        if (rolled.Count == 0) return [];
        // "Found Items have X% chance to drop Corrupted in Area" counts chest finds too.
        int corrupted = PlayerStatValues(player).GetValueOrDefault(Stat.PlayerFoundItemsAreCorrupted) > 0
            ? 100 : MapModsOf(player)?.Get(Stat.MapItemsDropCorruptedPct) ?? 0;
        if (corrupted > 0) CorruptDrops(player, rolled, Math.Min(100, corrupted), rng);
        return ItemDrops.Stacked(rolled);
    }

    static List<(uint Id, WorldItemObject Item, string Log)> PlaceLoot(Player player, PlacedChest chest, ChestDef def,
        IReadOnlyList<ItemDrops.Drop> stacked)
    {
        if (stacked.Count == 0) return [];
        var rng = AreaRng(player);
        var placed = new List<(uint Id, WorldItemObject Ground, string Log)>(stacked.Count);
        foreach (var drop in stacked)
        {
            var rolled = (chest.X + rng.Next(-3, 4), chest.Y + rng.Next(-3, 4));
            var at = player.Layout.Near(rolled);
            if (chest.Type == PromenadeGarden.Chest || !player.Walk.Floor(at.X, at.Y))
                at = DropPosition(player, (chest.X, chest.Y), rolled);
            var ground = new WorldItemObject(at.X, at.Y, drop.Item);
            uint id = player.Instance.Ground.Add(ground, player);
            string name = ItemsFor(player).ByHash(ground.Item.TypeHash)?.Name ?? drop.Type.Name;
            placed.Add((id, ground, $"campaign chest {def.Name} drops {name}"));
        }
        return placed;
    }
}
