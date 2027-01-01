using System.Runtime.CompilerServices;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Modules.Deepwater;

/// <summary>What a run holds besides its monsters: the Dead Man's Sulphur nodes a lantern's light collects, and the chests
/// and interactables the player opens in the light (Sunken Loot, Gold Pile, Treasure Clam, Message in a Bottle, Golden
/// Lantern, Soothing Coral, and in a Voyage Allflame Kindling). Placed once per run from the instance seed; nothing is
/// used outside the light ("Cannot interact with this unless it is within Lanternlight", ClientStrings 8447). The
/// counts, size mix, weights and amounts are guesses (marked G) where the client data gives none.</summary>
internal static class DeepwaterLoot
{
    public enum Kind
    {
        Node, SunkenLoot, GoldPile, Clam, Bottle, GoldenLantern, SoothingCoral, Kindling, PiratesLocker,
        DrownedOffering, RotmothersStash, TormentCage, IzaroAltar, TreasureAnchor, Prop, WealthyBarrel, Altar,
        EldritchAltar,
    }

    /// <summary>A node, chest or interactable of the run: its type and place, its object id now (an opened chest is created
    /// again under a new id, as Chest has no update reader), a node's Sulphur, and whether it was collected or used.</summary>
    public sealed class Thing
    {
        public required Kind Kind { get; init; }
        public required string Type { get; init; }
        public required int X { get; init; }
        public required int Y { get; init; }
        public required int Cell { get; init; }
        public float Rotation { get; init; }
        /// <summary>The model when the type has none of its own (a Chests row's AOFiles).</summary>
        public string? Model { get; init; }
        public uint Id { get; set; }
        public int Sulphur { get; init; }
        /// <summary>Placed by the room itself (Level.RoomObjects), not scattered.</summary>
        public bool FromRoom { get; init; }
        /// <summary>A Sulphur corpse's pose, its <c>this.RandomNumber</c> (0..7). Kept, so a re-entry shows the same corpse.</summary>
        public int Pose { get; init; }
        public bool Done { get; set; }
    }

    const string Objects = "Metadata/Terrain/Leagues/Deepwater/Objects/";
    const string Chests = "Metadata/Chests/LeagueDeepwater/";
    const string RotmothersStashType = Chests + "DeepwaterChestHazardBoat";
    const string TormentCageType = Objects + "DeepwaterTormentedSpiritEncounter";
    const string IzaroAltarType = Objects + "DeepwaterIzaroObject";
    /// <summary>Eldritch Depths' Unspeakable Flesh (DeepwaterRooms 44/45 place one): used once, it drops Ukatoa's Ducat
    /// (the wiki). One Ducat (G: how many is not sourced).</summary>
    const string EldritchAltarType = Objects + "EldritchRoom/EldritchAltar";
    const string IzaroChestFallback = "Metadata/Chests/Labyrinth/Izaro/IzaroChest1";
    /// <summary>A room prop the server must create (BaseEvents server_only) and nothing uses: Lost Shipment's crate
    /// (LostShipmentProxy, client-side art). Placed as a plain object.</summary>
    const string LostShipment = Objects + "LostShipmentProxy";
    const string OfferingToTheGoddessId = "Metadata/Items/MapFragments/CurrencyOfferingToTheGoddess";
    const string LeagueMonsters = "Metadata/Monsters/DeepwaterLeague/";
    const string BottleItem = "Metadata/Items/Deepwater/DeepwaterBottledItem";
    const uint ResourceFound = Stat.MapDeepwaterLeagueResourceFoundPlusPct;

    /// <summary>The anchors: <c>DeepwaterAnchor*</c> objects are server-only spawn points (no model, state <c>located</c>)
    /// that MiscObjects names after the chest each holds (<c>DeepwaterAnchorChestRareBoots</c> is DeepwaterAnchorBoots,
    /// <c>DeepwaterAnchorChestUniqueMixed</c> DeepwaterAnchorUniques, <c>DeepwaterAnchorLarge</c> DeepwaterAnchorHigh...).
    /// Anchorfield's rooms (#19-20) place 17 DeepwaterAnchorHigh each (the wiki: "many Sunken Loot chests"); the Treasure
    /// Anchors a chart adds (<c>chart_contains_x_additional_treasure_anchors</c>) are the chest anchors below (G: picked
    /// uniformly; the High/Medium/Low ones are the Sunken Loot tiers).</summary>
    const string Anchor = Objects + "DeepwaterAnchor";
    static readonly string[] TreasureAnchors =
        [.. new[] { "Boots", "Helmets", "Gloves", "BodyArmour", "MeleeWeapon", "RangedWeapon", "Shield", "Jewellery", "Mixed", "Uniques", "EndgameChests" }.Select(n => Anchor + n)];
    static readonly string[] RareClasses = ["Boots", "Helmets", "Gloves", "BodyArmour", "MeleeWeapon", "RangedWeapon", "Shield", "Jewellery"];
    static readonly string[] UniqueChests = ["DeepwaterAnchorUniqueArmour", "DeepwaterAnchorUniqueWeapon", "DeepwaterAnchorUniqueJewellery"];
    static readonly string[] EndgameChests = ["DeepwaterChestMaps", "DeepwaterChestScarabs", "DeepwaterChestStackedDecks", "DeepwaterChestAllflameEmbers"];

    /// <summary>The chest an anchor spawn point holds: Low / Medium / High (Large) the Sunken Loot tiers
    /// (CurrencyTreasureChestLow / Medium / CurrencyTreasureChest), each rare-class anchor its DeepwaterChestRare row,
    /// Mixed one of those, Uniques one of the Encrusted Ancient chests, EndgameChests one of the map, scarab, deck and
    /// ember chests (the picks weighted by their Chests rows' <c>__col7</c>, G); a hard-mode league or anchor takes the
    /// row's HardMode variant where one exists. Null for anything else or a chest that is not written.</summary>
    static string? AnchorChest(string marker, bool hardMode, Random random)
    {
        if (!marker.StartsWith(Anchor, StringComparison.Ordinal)) return null;
        string name = marker[Anchor.Length..];
        if (name.EndsWith("HardMode", StringComparison.Ordinal)) (name, hardMode) = (name[..^"HardMode".Length], true);
        string? chest = name switch
        {
            "Low" => "CurrencyTreasureChestLow",
            "Medium" => "CurrencyTreasureChestMedium",
            "High" or "Large" => "CurrencyTreasureChest",
            "Mixed" => WeightedChest(RareClasses.Select(c => "DeepwaterChestRare" + c), random),
            "Uniques" => WeightedChest(UniqueChests, random),
            "EndgameChests" => WeightedChest(EndgameChests, random),
            _ when RareClasses.Contains(name) => "DeepwaterChestRare" + name,
            _ => null,
        };
        if (chest is null) return null;
        string type = Chests + chest;
        if (hardMode && ChestRows.ContainsKey(type + "HardMode")) type += "HardMode";
        return Info(type) is not null ? type : null;
    }

    static string WeightedChest(IEnumerable<string> names, Random random)
    {
        var list = names.ToList();
        return list[PickIndex([.. list.Select(n => Math.Max(1, ChestRows.TryGetValue(Chests + n, out var row) ? row.Weight : 1))], random)];
    }

    /// <summary>An anchor's chest kind: the Sunken Loot tiers are Sunken Loot (their reward and Anchorfield's Kishara's
    /// Ducat), the others Treasure Anchor chests.</summary>
    static Kind AnchorKind(string chest) =>
        chest.Contains("CurrencyTreasureChest", StringComparison.Ordinal) ? Kind.SunkenLoot : Kind.TreasureAnchor;

    /// <summary>The Sulphur nodes by size and the world.db <c>system_settings</c> key of their share (G, server policy);
    /// each type's own <c>base_resource_multiplier</c> (50/100/150/200) sets its amount.</summary>
    static readonly (string Type, string Share)[] Nodes =
    [
        (Objects + "ResourceChestSmall", "deepwater_sulphur_node_share_small"), (Objects + "ResourceChestBase", "deepwater_sulphur_node_share_base"),
        (Objects + "ResourceChestLarge", "deepwater_sulphur_node_share_large"), (Objects + "ResourceChestHuge", "deepwater_sulphur_node_share_huge"),
    ];

    /// <summary>The scattered objects of this step: their kind, type, the <c>system_settings</c> key of their weight when
    /// their Chests row has no <c>__col7</c> (G, server policy: Gold, Clam and Bottle rows have 0, the interactables no
    /// row), and whether only a Voyage has them (the wiki: Kindling).</summary>
    static readonly (Kind Kind, string Type, string Fallback, bool VoyageOnly)[] Scattered =
    [
        (Kind.SunkenLoot, Chests + "CurrencyTreasureChest", "deepwater_weight_sunken_loot", false),
        (Kind.GoldPile, Chests + "GoldTreasureChest", "deepwater_weight_gold_pile", false),
        (Kind.Clam, Chests + "ClamTreasureChest", "deepwater_weight_treasure_clam", false),
        (Kind.Bottle, Chests + "BottledItemChest", "deepwater_weight_message_in_a_bottle", false),
        (Kind.PiratesLocker, Chests + "RandomDucatChest", "deepwater_weight_pirates_locker", false),
        (Kind.DrownedOffering, DeepwaterCursedDucats.DrownedOfferingObject, "deepwater_weight_offering_of_the_drowned", false),
        (Kind.GoldenLantern, Objects + "DeepwaterGoldenLantern", "deepwater_weight_golden_lantern", false),
        (Kind.SoothingCoral, Objects + "DeepwaterFlaskRefill", "deepwater_weight_soothing_coral", false),
        (Kind.Kindling, Objects + "DeepwaterLanternReplenishEncounter", "deepwater_weight_allflame_kindling", true),
        // The Offerings to the Brine King (DeepwaterAltars); where and how often is a guess (G).
        .. DeepwaterAltars.OfferingTypes.Select(t => (Kind.Altar, t, "deepwater_weight_altar_offering", false)),
        (Kind.Altar, DeepwaterAltars.AltarOfTheDeep, "deepwater_weight_altar_of_the_deep", false),
    ];

    /// <summary>A world.db <c>system_settings</c> value (0-10000); 0 without its row.</summary>
    internal static int Setting(string key) => SystemSettings.Default.Values.TryGetValue(key, out var v) && double.IsFinite(v) ? (int)Math.Clamp(v, 0, 10_000) : 0;

    static int SettingOr(string key, int fallback) =>
        SystemSettings.Default.Values.TryGetValue(key, out var v) && double.IsFinite(v) ? (int)Math.Clamp(v, 0, 10_000) : fallback;

    // G: the spacing of the scattered objects and nodes, and the clear ring around the start Bathysphere.
    const int ThingsApart = 15, NodesApart = 12, StartClear = 20, Tries = 200;

    /// <summary>The run's chest models' <c>open</c> clip: its index in the model's rig.amd (clips in file order, which
    /// 0x1b2 selects) and its length. PirateChest01-03 (Sunken Loot, Pirate's Locker, Rotmother's Stash, the anchor chests)
    /// have only <c>open</c> (1000, 1166, 1866 ms); CorsairTreasure_01-04 (Gold Pile) <c>idle</c>, <c>open</c> (1000 ms);
    /// ClamTreasure <c>close</c>, <c>inert</c>, <c>open</c> (866 ms); MessageinaBottleHeld only <c>open</c> (2333 ms, the
    /// Chest's <c>item_drop_delay</c> 2.3).</summary>
    static readonly Dictionary<string, (uint Index, double Seconds)> OpenClips = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Metadata/Chests/PirateChests/PirateChest01.ao"] = (0, 1.0),
        ["Metadata/Chests/PirateChests/PirateChest02.ao"] = (0, 1.166),
        ["Metadata/Chests/PirateChests/PirateChest03.ao"] = (0, 1.866),
        [Objects + "CorsairTreasure_01.ao"] = (1, 1.0),
        [Objects + "CorsairTreasure_02.ao"] = (1, 1.0),
        [Objects + "CorsairTreasure_03.ao"] = (1, 1.0),
        [Objects + "CorsairTreasure_04.ao"] = (1, 1.0),
        [Objects + "ClamTreasure.ao"] = (2, 0.866),
        ["Metadata/Items/Currency/MessageinaBottleHeld.ao"] = (0, 2.333),
    };
    static readonly HashSet<string> UnknownModels = [];

    /// <summary>A chest model's open clip, or null (logged once) when its rig is not one of <see cref="OpenClips"/>: the
    /// chest then opens at once, without the clip.</summary>
    static (uint Index, double Seconds)? OpenClip(string? model, Action<string> log)
    {
        if (model is not null && OpenClips.TryGetValue(model, out var clip)) return clip;
        lock (UnknownModels)
            if (UnknownModels.Add(model ?? "")) log($"no open clip known for the chest model {model ?? "(none)"}; it opens without one");
        return null;
    }

    // Chests rows by Id: __col7 (read as a spawn weight, G), AOFiles, and InheritsFrom (for chests without their own .ot).
    static Dictionary<string, (int Weight, string[] Models, string? InheritsFrom)> ChestRows = [];
    static Dictionary<string, StateMachineData?> States = [];
    static Dictionary<int, (int Min, int Max, int Packs)> RoomRanges = [];
    static HashSet<int> SpecialRooms = [];
    static Dictionary<int, int> Balance = [];
    static List<(string Type, int Weight)> WealthyBarrels = [];
    static (int Min, int Max, int Radius) WealthyCluster;
    static Dictionary<string, (int Rarity, int QualityMin, int QualityMax)> WealthyBarrelLoot = [];

    public static void LoadGameData()
    {
        var chests = ClientTables.TableOrEmpty("Chests");
        var cluster = ClientTables.TableOrEmpty("ChestClusters").Where(r => r.Text("Id") == "WealthyBarrels")
            .Select(r => (ClientRow?)r).FirstOrDefault();
        var barrelKeys = cluster?.Ints("ChestsKeys") ?? [];
        var barrelWeights = cluster?.Ints("__col2") ?? [];
        var barrelRows = chests.Where(r => barrelKeys.Contains(r.Index)).ToDictionary(r => r.Index);
        ChestRows = chests
            .Where(r => r.Text("Id") is { } id && (id.StartsWith(Chests, StringComparison.Ordinal) || barrelRows.ContainsKey(r.Index)))
            .ToDictionary(r => r.Text("Id")!, r => (r.IntOrNull("__col7") ?? 0, r.Texts("AOFiles").ToArray(), r.TextOrNull("InheritsFrom")));

        var wanted = Nodes.Select(n => n.Type)
            .Concat(Scattered.Select(s => s.Type))
            .Append(RotmothersStashType)
            .Append(TormentCageType)
            .Append(IzaroAltarType)
            .Append(EldritchAltarType)
            .ToHashSet(StringComparer.Ordinal);
        foreach (var row in ChestRows.Values)
            if (row.InheritsFrom is { Length: > 0 } parent) wanted.Add(parent);
        var map = StatesOf(wanted);
        foreach (var (id, row) in ChestRows)
            if (!map.ContainsKey(id) && row.InheritsFrom is { Length: > 0 } parent && map.TryGetValue(parent, out var inherited))
                map[id] = inherited;
        States = map;

        WealthyBarrels = [];
        WealthyBarrelLoot = [];
        var mods = ClientTables.TableOrEmpty("Mods");
        for (int i = 0; i < barrelKeys.Length; i++)
        {
            if (!barrelRows.TryGetValue(barrelKeys[i], out var barrelRow) || barrelRow.Text("Id") is not { } type) continue;
            WealthyBarrels.Add((type, Math.Max(1, barrelWeights.ElementAtOrDefault(i))));
            int rarity = 0, qualityMin = 0, qualityMax = 0;
            foreach (int modKey in barrelRow.Ints("ModsKeys"))
            {
                if ((uint)modKey >= (uint)mods.Count) continue;
                var mod = mods[modKey];
                if (mod.IntOrNull("StatsKey1") is not int key) continue;
                if ((uint)key + 1 == Stat.ChestItemRarityPlusPct) rarity += mod.Int("Stat1Min");
                if ((uint)key + 1 == Stat.ChestDroppedItemsHaveQualityPct)
                    (qualityMin, qualityMax) = (mod.Int("Stat1Min"), mod.Int("Stat1Max"));
            }
            WealthyBarrelLoot[type] = (rarity, qualityMin, qualityMax);
        }
        WealthyCluster = (cluster?.IntOrNull("__col3") ?? 0, cluster?.IntOrNull("__col4") ?? 0, cluster?.IntOrNull("__col5") ?? 0);

        RoomRanges = ClientTables.TableOrEmpty("DeepwaterRooms")
            .ToDictionary(r => r.Index, r => (r.IntOrNull("__col10") ?? 0, r.IntOrNull("__col11") ?? 0, r.IntOrNull("__col8") ?? 0));

        SpecialRooms = ClientTables.TableOrEmpty("DeepwaterRooms")
            .Where(r => r.BoolOrNull("Special") == true).Select(r => r.Index).ToHashSet();

        Balance = ClientTables.TableOrEmpty("DeepwaterBalancePerLevel")
            .Where(r => r.IntOrNull("__col0") is not null).ToDictionary(r => r.Int("__col0"), r => r.IntOrNull("__col1") ?? 0);

        CollectionBeamRow = ClientTables.TableOrEmpty("MiscBeams").FirstOrDefault(r => r.TextOrNull("Id") == "DeepwaterCollectionBeam") is { Index: >= 0 and < ushort.MaxValue } beam
            ? (ushort)beam.Index : null;
    }

    /// <summary>These types' StateMachine defaults (their .ot's shared states), by type.</summary>
    internal static Dictionary<string, StateMachineData?> StatesOf(IReadOnlySet<string> types)
    {
        var shared = ObjectTypes.SharedStates();
        return ObjectTypes.All().Where(t => types.Contains(t.Type)).ToDictionary(t => t.Type, t => ObjectTypes.StateMachine(t.Row, shared));
    }

    /// <summary>Whether <paramref name="roomId"/> is a special <c>DeepwaterRooms</c> room (O(1) lookup).</summary>
    public static bool IsSpecialRoom(int roomId) => roomId >= 0 && SpecialRooms.Contains(roomId);

    /// <summary>DeepwaterBalancePerLevel <c>__col1</c> at a level (−66 at 1, 0 at 67, +144 from 85), clamped to the table.</summary>
    static int BalanceAt(int level)
    {
        var table = Balance;
        if (table.Count == 0) return 0;
        return table.GetValueOrDefault(Math.Clamp(level, table.Keys.Min(), table.Keys.Max()));
    }

    /// <summary>A node's Sulphur (G): <c>round(multiplier × (100 + balance(level)) / 100 × (100 + found%) / 100)</c>.</summary>
    static int Amount(int multiplier, int level, int found) =>
        Math.Max(0, (int)Math.Round(multiplier * (100 + BalanceAt(level)) / 100.0 * Math.Max(0, 100 + found) / 100.0));

    static QuestObjectTypes.Info? Info(string type)
    {
        var info = QuestObjectTypes.Find(type)
            ?? (ChestRows.TryGetValue(type, out var row) && row.InheritsFrom is { Length: > 0 } parent
                ? QuestObjectTypes.Find(parent) : null);
        return info is not null && QuestObject.CanSerialize(info.Components, States.GetValueOrDefault(type) is not null) ? info : null;
    }

    /// <summary>The players in this connection's instance (it first), as the run's messages go to each.</summary>
    public static IEnumerable<Player> Members(Player player) => player.Instance.PlayersExcept(player.Id)
        .Prepend(player)
        .Where(p => !p.Closed && !p.LeavingArea && p.Instance == player.Instance).Distinct();

    /// <summary>Sends records about object <paramref name="id"/>. One made in each member's view at entry is that
    /// member's own copy, and one area send reaches only the first framed member's, so it goes to each who holds one,
    /// under that view (one whose create is still in flight is skipped and can keep the old object or state). A shared
    /// object's records go as <see cref="Game.SendToAreaMembers"/> sends them (kept for later joiners).</summary>
    internal static async Task SendAbout(IEnumerable<Player> members, uint id, Func<Player, Task> send)
    {
        var list = members.ToArray();
        if (!list.Any(m => m.Area.Delta.ViewerOf(id, m) is not null))
        {
            await global::Game.SendToAreaMembers(list, send);
            return;
        }
        await SendOwn(list, m => m.Area.Delta.ViewerOf(id, m) is not null, $"send about 0x{id:x}",
            DeepwaterClientCalls.Log, send);
    }

    /// <summary>Sends to each live member that <paramref name="takes"/> it, under that member's view (a record about
    /// its own copy of an object); a member's disconnect does not stop the others' (any other failure is thrown).
    /// </summary>
    internal static async Task SendOwn(IEnumerable<Player> members, Func<Player, bool> takes, string what,
        Action<string> log,
        Func<Player, Task> send)
    {
        var previousView = Program.ViewOf.Value;
        try
        {
            foreach (var member in members)
            {
                if (member.Closed || member.LeavingArea || !takes(member)) continue;
                Program.ViewOf.Value = member;
                try { await send(member); }
                catch (Exception ex) when (DeepwaterExtraction.IsDisconnect(ex, member))
                { log($"{CharacterName(member)}: Allflame {what} failed: {ex.Message}"); }
            }
        }
        finally { Program.ViewOf.Value = previousView; }
    }

    // ---- the plan ----

    /// <summary>The run's nodes and objects: the rooms' own chests (Level.RoomObjects), then per cell (not Kishara's Rest,
    /// whose room places no packs either) DeepwaterRooms <c>__col10..__col11</c> Sulphur nodes, scattered objects, and any
    /// guaranteed chart/border objects (Lost Messages, Golden Lanterns, Pirate's Lockers, Treasure Anchors, Izaro Altars,
    /// Torment Cages), plus planned strongbox and Essence monolith placements returned for <c>StartRun</c> to spawn.</summary>
    public static (List<MapStrongboxes.SpawnRequest> Strongboxes, List<MapEssences.DetailedMonolithRequest> Monoliths) Plan(
        Player player, DeepwaterRun run, Action<string> log)
    {
        var layout = player.Layout;
        int seed = AreaPopulation.PopulationSeed(layout.Hash, player.Seed);
        var random = new Random(seed ^ 0x44574c54);
        var monolithTouchRandom = new Random(seed ^ 0x4d4f4e50);
        // The corpses' poses come from their own sequence, so the placement above stays the same. G: uniform over the
        // type's own set_animated brackets (PosesOf); GGG's distribution is unknown.
        var poses = new Random(seed ^ 0x504f5345);
        var start = run.Board.Cells[0].Point("bathysphere") ?? run.Board.Cells[0].Point("default") ?? (layout.SpawnX, layout.SpawnY);
        int fallbackFound = player.Instance?.KeptAreaStats?.GetValueOrDefault(ResourceFound) is int f ? f : 0;
        bool hardMode = LeagueFor(player).HardMode;
        var taken = new List<(int X, int Y)>();
        var things = new List<Thing>();
        var strongboxes = new List<MapStrongboxes.SpawnRequest>();
        var monoliths = new List<MapEssences.DetailedMonolithRequest>();
        var notes = new List<string>();
        var barrelRequests = new List<(DeepwaterBoard.Cell Cell, int Count)>();
        var vessels = new List<MapStrongboxes.SpawnRequest>();

        // Whatever a room places itself (chests, traps, shrines, totems, monoliths...) keeps the scattered ones away.
        // MiscellaneousObjects are doodads and triggers.
        taken.AddRange((layout.Level?.RoomObjects ?? [])
            .Where(o => !o.Type.StartsWith("Metadata/MiscellaneousObjects/", StringComparison.Ordinal))
            .Select(o => (o.X, o.Y)));

        foreach (var o in layout.Level?.RoomObjects ?? [])
        {
            // Lost Ruins' rooms (CoralForest_VaalRuins_01 / _02) place seven Vaal Vessels each (the wiki: "Contains
            // many Vaal Vessel strongboxes"), corrupted as a map's (their type's dropped_items_are_corrupted).
            if (o.Type == MapStrongboxes.VaalVessel)
            {
                if (run.Board.CellAt((o.X, o.Y)) is not { } ruins) continue;
                vessels.Add(new MapStrongboxes.SpawnRequest(o.X, o.Y, null, run.Level,
                    new MapMods(run.Plan?.Effective(ruins.Index) ?? []), ruins.BiomeArea)
                    { TypeId = o.Type, Corrupted = true });
                continue;
            }
            Kind kind;
            string type = o.Type;
            if (o.Type == RotmothersStashType) kind = Kind.RotmothersStash;
            else if (o.Type == EldritchAltarType) kind = Kind.EldritchAltar;
            else if (Scattered.FirstOrDefault(s => s.Type == o.Type) is { Type: not null } s && (!s.VoyageOnly || run.Voyage)) kind = s.Kind;
            // An anchor spawn point holds its chest (G: every one of the room's anchors does).
            else if (AnchorChest(o.Type, hardMode, random) is { } chest) (kind, type) = (AnchorKind(chest), chest);
            else if (o.Type == LostShipment) kind = Kind.Prop;
            else continue;
            if (run.Board.CellAt((o.X, o.Y)) is not { } cell || Info(type) is null) continue;
            things.Add(new Thing { Kind = kind, Type = type, X = o.X, Y = o.Y, Cell = cell.Index, Rotation = o.Rotation, Model = ModelOf(type, random), FromRoom = true,
                Pose = IsCorpse(type) ? poses.Next(PosesOf(type)) : 0, Id = player.TakeObjectId() });
        }
        if (things.Count > 0) notes.Add($"{things.Count} from rooms");

        var pool = Scattered.Where(s => (!s.VoyageOnly || run.Voyage) && Info(s.Type) is not null)
            .Select(s => (s.Kind, s.Type, Weight: ChestRows.TryGetValue(s.Type, out var row) && row.Weight > 0 ? row.Weight : Setting(s.Fallback)))
            .Where(s => s.Weight > 0).ToList();
        var nodes = Nodes.Where(n => Info(n.Type) is not null).Select(n => (n.Type, Share: Setting(n.Share))).Where(n => n.Share > 0).ToList();
        string? izaroType = Info(IzaroAltarType) is not null ? IzaroAltarType : Info(IzaroChestFallback) is not null ? IzaroChestFallback : null;
        string? cageType = Info(TormentCageType) is not null ? TormentCageType : null;

        int PlaceFixed(DeepwaterBoard.Cell cell, Kind kind, string? type, int count)
        {
            if (count <= 0 || type is null || Info(type) is not { } info) return 0;
            int clearance = Math.Clamp(info.Size, 1, 3);
            int placed = 0;
            for (int i = 0; i < count; i++)
            {
                if (Spot(layout, cell, start, taken, ThingsApart, clearance, random) is not { } at) continue;
                things.Add(new Thing
                {
                    Kind = kind, Type = type, X = at.X, Y = at.Y, Cell = cell.Index, Model = ModelOf(type, random),
                    Rotation = (float)(random.NextDouble() * Math.Tau), Id = player.TakeObjectId(),
                });
                taken.Add(at);
                placed++;
            }
            return placed;
        }

        foreach (var cell in run.Board.Cells)
        {
            if (!RoomRanges.TryGetValue(cell.Room, out var range) || range.Packs <= 0 || range.Max <= 0) continue;
            var cellStats = run.Plan?.Effective(cell.Index);
            int cellFound = cellStats is not null ? cellStats.GetValueOrDefault(ResourceFound) : fallbackFound;
            int nodeCount = random.Next(range.Min, range.Max + 1);
            int objectCount = random.Next(range.Min, range.Max + 1) + DeepwaterUpgrades.ExtraScatteredObjects(player, random);
            int placedNodes = 0, placedObjects = 0;
            for (int i = 0; i < nodeCount && nodes.Count > 0; i++)
            {
                if (Spot(layout, cell, start, taken, NodesApart, 1, random) is not { } at) continue;
                string type = Pick(nodes.Select(n => (n.Type, n.Share)).ToList(), random);
                int multiplier = States.GetValueOrDefault(type) is { } st && st.IndexOf("base_resource_multiplier") is int m and >= 0 ? st.SharedStates[m] : 100;
                things.Add(new Thing { Kind = Kind.Node, Type = type, X = at.X, Y = at.Y, Cell = cell.Index, Sulphur = Amount(multiplier, run.Level, cellFound),
                    Pose = poses.Next(PosesOf(type)), Id = player.TakeObjectId() });
                taken.Add(at);
                placedNodes++;
            }
            for (int i = 0; i < objectCount && pool.Count > 0; i++)
            {
                var (kind, type, _) = pool[PickIndex(pool.Select(p => p.Weight).ToList(), random)];
                int clearance = Math.Clamp(Info(type)?.Size ?? 1, 1, 3);
                if (Spot(layout, cell, start, taken, ThingsApart, clearance, random) is not { } at) continue;
                things.Add(new Thing { Kind = kind, Type = type, X = at.X, Y = at.Y, Cell = cell.Index, Model = ModelOf(type, random),
                    Rotation = (float)(random.NextDouble() * Math.Tau), Id = player.TakeObjectId() });
                taken.Add(at);
                placedObjects++;
            }
            if (cellStats is not null)
            {
                int barrels = cellStats.GetValueOrDefault(Stat.MapAreaContainsXAdditionalClustersOfWealthyBarrels);
                if (barrels > 0) barrelRequests.Add((cell, barrels));
                placedObjects += PlaceFixed(cell, Kind.Bottle, Chests + "BottledItemChest", Math.Clamp(cellStats.GetValueOrDefault(Stat.ChartExtraLostMessages), 0, 10));
                placedObjects += PlaceFixed(cell, Kind.GoldenLantern, Objects + "DeepwaterGoldenLantern", Math.Clamp(cellStats.GetValueOrDefault(Stat.ChartSpawnGoldenLanterns), 0, 10));
                placedObjects += PlaceFixed(cell, Kind.PiratesLocker, Chests + "RandomDucatChest", Math.Clamp(cellStats.GetValueOrDefault(Stat.ChartXRandomDucatChests), 0, 10));
                int anchors = Math.Clamp(hardMode
                    ? cellStats.GetValueOrDefault(Stat.ChartContainsXAdditionalTreasureAnchorsHardMode)
                    : cellStats.GetValueOrDefault(Stat.ChartContainsXAdditionalTreasureAnchors), 0, 10);
                for (int i = 0; i < anchors; i++)
                    if (AnchorChest(TreasureAnchors[random.Next(TreasureAnchors.Length)], hardMode, random) is { } chest)
                        placedObjects += PlaceFixed(cell, AnchorKind(chest), chest, 1);
                placedObjects += PlaceFixed(cell, Kind.IzaroAltar, izaroType, Math.Clamp(cellStats.GetValueOrDefault(Stat.ChartExtraIzaroObject), 0, 10));
                placedObjects += PlaceFixed(cell, Kind.TormentCage, cageType, Math.Clamp(cellStats.GetValueOrDefault(Stat.ChartExtraTormentCages), 0, 10));

                // Strongboxes & Essence Monoliths: placed through Core/Game's native MapStrongboxes & MapEssences systems.
                var cellMapMods = new MapMods(cellStats);
                void QueueBoxes(StrongboxCatalog.Contents? kind, int count)
                {
                    for (int i = 0; i < count; i++)
                    {
                        if (Spot(layout, cell, start, taken, ThingsApart, 2, random) is not { } at) continue;
                        taken.Add(at);
                        strongboxes.Add(new MapStrongboxes.SpawnRequest(at.X, at.Y, kind, run.Level, cellMapMods, cell.BiomeArea));
                    }
                }
                QueueBoxes(null, Math.Clamp(cellStats.GetValueOrDefault(Stat.ChartExtraStrongboxes), 0, 10));
                QueueBoxes(StrongboxCatalog.Contents.Currency, Math.Clamp(hardMode
                    ? cellStats.GetValueOrDefault(Stat.ChartExtraArcanistStrongboxesHardMode)
                    : cellStats.GetValueOrDefault(Stat.ChartExtraArcanistStrongboxes), 0, 10));
                QueueBoxes(StrongboxCatalog.Contents.Card, Math.Clamp(cellStats.GetValueOrDefault(Stat.ChartExtraDivinerStrongboxes), 0, 10));
                QueueBoxes(StrongboxCatalog.Contents.Scarab, Math.Clamp(hardMode
                    ? cellStats.GetValueOrDefault(Stat.ChartExtraOperativeStrongboxesHardMode)
                    : cellStats.GetValueOrDefault(Stat.ChartExtraOperativeStrongboxes), 0, 10));

                int monolithCount = Math.Clamp(cellStats.GetValueOrDefault(Stat.ChartExtraMonoliths), 0, 10);
                var cellExtraMods = run.CellMods is { } cellMods && (uint)cell.Index < (uint)cellMods.Length
                    ? cellMods[cell.Index] : run.RunMods ?? DeepwaterMonsters.ModsFor(run.Level, null);
                for (int i = 0; i < monolithCount; i++)
                {
                    if (DeepwaterMonsters.PickVariety(cell.BiomeArea, run.Level, random) is not { } varietyId) break;
                    if (Spot(layout, cell, start, taken, ThingsApart, 3, random) is not { } at) continue;
                    taken.Add(at);
                    monoliths.Add(new MapEssences.DetailedMonolithRequest(at.X, at.Y, varietyId, run.Level, cellMapMods)
                    {
                        SpawnEffects = cellExtraMods?.Effects.Ids,
                        SpawnAreaStats = cellExtraMods?.SpawnAreaStats,
                        ForcedMod = DeepwaterMonsters.PantheonTouchFor(player, run, cell.Index, monolithTouchRandom)?.Id,
                    });
                }
            }
            notes.Add($"cell {cell.Index}: {placedNodes}/{nodeCount} nodes (found +{cellFound}%), {placedObjects} objects");
        }
        var barrelRandom = new Random(seed ^ 0x42415252);
        foreach (var (cell, requested) in barrelRequests)
        {
            int placed = PlaceWealthyBarrelClusters(player, cell, start, taken, things, requested, barrelRandom);
            notes.Add($"cell {cell.Index}: {placed}/{requested} wealthy barrel clusters");
        }
        lock (run.Gate)
        {
            run.Things.AddRange(things);
            run.SulphurCap = things.Where(t => t.Kind == Kind.Node).Sum(t => t.Sulphur);
        }
        // After the chart's boxes, so those still roll their rarity and mods first. The vessels' places are taken from
        // the start and `random` is one stream for every cell: once a spot they block is drawn again, everything drawn
        // after it, later cells' too, can differ from a plan without them (node and object counts, kinds and places,
        // chart box places, the Sulphur total).
        strongboxes.AddRange(vessels);
        log($"Allflame loot: {things.Count(t => t.Kind == Kind.Node)} Sulphur nodes ({run.SulphurCap} Sulphur at level {run.Level}, balance {BalanceAt(run.Level)}), "
            + string.Join(", ", things.Where(t => t.Kind != Kind.Node).GroupBy(t => t.Kind).Select(g => $"{g.Count()} {g.Key}"))
            + (strongboxes.Count > 0 ? $", {strongboxes.Count} strongboxes" : "")
            + (monoliths.Count > 0 ? $", {monoliths.Count} monoliths" : "")
            + "; " + string.Join("; ", notes));
        DeepwaterTraps.Plan(player, run);
        DeepwaterSpawners.Plan(player, run, log);
        return (strongboxes, monoliths);
    }

    static int PlaceWealthyBarrelClusters(Player player, DeepwaterBoard.Cell cell, (int X, int Y) start,
        List<(int X, int Y)> taken, List<Thing> things, int requested, Random random)
    {
        var (min, max, radius) = WealthyCluster;
        if (min <= 0 || max < min || radius <= 0) return 0;
        var types = WealthyBarrels.Where(e => Info(e.Type) is { } info && info.Components.Contains("Chest")).ToList();
        if (types.Count == 0) return 0;

        var layout = player.Layout;
        var centres = new List<(int X, int Y)>();
        int attempts = Math.Min(requested, 100) * 4;
        for (int i = 0; i < attempts && centres.Count < requested; i++)
        {
            if (Spot(layout, cell, start, taken, 3, 1, random) is not { } centre
                || centres.Any(other => Near(centre, other, radius))) continue;

            var positions = new List<(int X, int Y)>();
            int size = random.Next(min, max + 1);
            for (int j = 0; j < Tries && positions.Count < size; j++)
            {
                var at = (X: centre.X + random.Next(-radius, radius + 1), Y: centre.Y + random.Next(-radius, radius + 1));
                if (!cell.Contains(at) || !Near(at, centre, radius + 1) || Near(at, start, StartClear)
                    || !layout.WalkableFor(at.X, at.Y, 1) || taken.Any(other => Near(at, other, 3))
                    || positions.Any(other => Near(at, other, 3))) continue;
                positions.Add(at);
            }
            if (positions.Count < min) continue;

            centres.Add(centre);
            foreach (var at in positions)
            {
                string type = Pick(types, random);
                things.Add(new Thing { Kind = Kind.WealthyBarrel, Type = type, X = at.X, Y = at.Y, Cell = cell.Index,
                    Model = ChestRows[type].Models.FirstOrDefault(), Rotation = (float)(random.NextDouble() * Math.Tau), Id = player.TakeObjectId() });
                taken.Add(at);
            }
        }
        return centres.Count;
    }

    // A Chests row's model when the type has none of its own (Gold Pile's four, Sunken Loot's two, Rotmother's Stash).
    static string? ModelOf(string type, Random random) =>
        Info(type) is { AnimatedModel: null } && ChestRows.TryGetValue(type, out var row) && row.Models.Length > 0
            ? row.Models[random.Next(row.Models.Length)] : null;

    static string Pick(List<(string Type, int Weight)> pool, Random random) => pool[PickIndex([.. pool.Select(p => p.Weight)], random)].Type;

    static int PickIndex(List<int> weights, Random random)
    {
        int roll = random.Next(Math.Max(1, weights.Sum()));
        for (int i = 0; i < weights.Count; i++) if ((roll -= weights[i]) < 0) return i;
        return weights.Count - 1;
    }

    static (int X, int Y)? Spot(AreaLayout layout, DeepwaterBoard.Cell cell, (int X, int Y) start, List<(int X, int Y)> taken, int apart,
        int clearance, Random random)
    {
        for (int t = 0; t < Tries; t++)
        {
            int x = random.Next(cell.X0, cell.X1), y = random.Next(cell.Y0, cell.Y1);
            if (!layout.WalkableFor(x, y, clearance) || Near((x, y), start, StartClear) || taken.Any(c => Near((x, y), c, apart))) continue;
            return (x, y);
        }
        return null;
    }

    static bool Near((int X, int Y) a, (int X, int Y) b, double distance)
    {
        long dx = a.X - b.X, dy = a.Y - b.Y;
        return dx * dx + dy * dy < distance * distance;
    }

    // ---- the objects ----

    /// <summary>A Sulphur corpse's poses: the <c>set_animated_N</c> brackets its .ot defines. ResourceChestSmall and Base
    /// have eight (DeadGuy01-08), Large three (SmallWhale01-03) and Huge two (LargeWhale01-02); a number with no bracket
    /// leaves the type's placeholder model (StashChest's Chests.amd, which has no <c>open_01</c>).</summary>
    static int PosesOf(string type) => type switch
    {
        Objects + "ResourceChestLarge" => 3,
        Objects + "ResourceChestHuge" => 2,
        _ => 8,
    };

    /// <summary>A Sulphur corpse (ResourceChestSmall/Base/Large/Huge), whose script reads <c>this.RandomNumber</c>.</summary>
    static bool IsCorpse(string type) => type.StartsWith(Objects + "ResourceChest", StringComparison.Ordinal);

    static byte[]? Blob(Thing thing, QuestObjectTypes.Info info, bool hardMode)
    {
        var states = States.GetValueOrDefault(thing.Type);
        if (states is not null)
            states = thing.Kind == Kind.Node
                ? states.Set("collected", thing.Done ? 1 : 0)
                // located 0 puts the object on the lantern pointer's list (globals.deepwater_poi); Soothing Coral is not
                // pointed at (3.29.0b).
                : states.Set("activated", thing.Done ? 1 : 0).Set("located", thing.Done || thing.Kind == Kind.SoothingCoral ? 1 : 0)
                    .Set("collected", thing.Done ? 1 : 0);
        var obj = new QuestObject(thing.X, thing.Y, info.Components, thing.Rotation, null, thing.Model,
            TransitionState: (byte)(thing.Done ? info.States : 1), Opened: thing.Done) { StateMachine = states };
        if (thing.Kind == Kind.Altar) obj = DeepwaterAltars.Describe(obj, thing.Type, hardMode);
        if (IsCorpse(thing.Type))
            obj = obj with { IntVariables = new Dictionary<uint, int> { [DeepwaterConstants.RandomNumberVariable] = thing.Pose } };
        return obj.Blob();
    }

    static async Task Create(Player player, Thing thing, uint id)
    {
        if (Info(thing.Type) is not { } info || Blob(thing, info, LeagueFor(player).HardMode) is not { } blob) return;
        var modPlayer = PlayerOf(player);
        if (!await global::Game.SendWorldCreate(modPlayer, id, InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(thing.Type), blob),
            $"0x02bb Allflame {thing.Kind} 0x{id:x} {thing.Type.Split('/')[^1]} at ({thing.X}, {thing.Y}){(thing.Done ? " (used)" : "")}")) return;
        await global::Game.SendWorldRecord(modPlayer, id, InstanceProtocol.EnterWakeZone(id));
        if (info.Blocking && !(thing.Kind == Kind.WealthyBarrel && thing.Done)) player.SetObjectBlocker(id, thing.X, thing.Y, Math.Max(1, info.Size), info.ActorOrChest,
            collisionRadius: null, blocks: null, phased: !StationaryCollision.StopsPhasing(thing.Type));
    }

    // The Golden Lantern buff's instance on each connection.
    static readonly ConditionalWeakTable<Player, StrongBox<ushort>> GoldenBuffs = new();

    /// <summary>Creates the run's nodes and objects on this connection (as they are now), its Sulphur gauge (0x2c9 mode 1)
    /// and the character's Golden Lantern stacks.</summary>
    public static async Task Show(Player player, DeepwaterRun run)
    {
        Thing[] things;
        int stacks;
        lock (run.Gate)
        {
            things = [.. run.Things];
            stacks = run.GoldenLanterns.GetValueOrDefault(CharacterName(player));
        }
        foreach (var thing in things)
            // A used Golden Lantern is gone: its .ot has no create state for collected (created so, it would show its
            // idle orb, untargetable); orb_finish played when it was used.
            if (!(thing.Done && thing.Kind == Kind.GoldenLantern)) await Create(player, thing, thing.Id);
        await DeepwaterSpawners.Show(player, run);
        await DeepwaterTraps.Show(player, run);
        await SendGauge(player, run);
        GoldenBuffs.Remove(player);
        if (stacks > 0) await SendGoldenBuff(player, stacks);
    }

    static async Task SendGauge(Player player, DeepwaterRun run)
    {
        int collected, cap;
        lock (run.Gate) (collected, cap) = (run.Sulphur, run.SulphurCap);
        // M: (collected, the run's possible total); the client fills its gauge a/b in five steps.
        if (DeepwaterRuleset.Sulphur((uint)collected, (uint)Math.Max(cap, collected)) is { } gauge)
            await PlayerOf(player).Send(gauge, $"0x02c9 ruleset DeepwaterRules mode 1: Sulphur {collected}/{Math.Max(cap, collected)}");
    }

    /// <summary>Awards Dead Man's Sulphur when a Rare monster dies inside a cell carrying
    /// <c>chart_rare_monsters_drop_dead_mans_sulphur</c>.</summary>
    public static async Task AwardRareSulphur(IModuleContext module, Player player, DeepwaterRun run, int cell)
    {
        int found = run.CellRules is { } rules && (uint)cell < (uint)rules.Length ? rules[cell].SulphurFoundPct : 0;
        int amount = Amount(100, run.Level, found);
        if (amount <= 0) return;
        int total;
        lock (run.Gate)
        {
            if (run.Failed || run.Phase == DeepwaterRun.RunPhase.Ended) return;
            run.Sulphur += amount;
            total = run.Sulphur;
        }
        foreach (var member in Members(player)) await SendGauge(member, run);
        module.Log($"{CharacterName(player)}: rare monster dropped +{amount} Sulphur (run {total}/{Math.Max(run.SulphurCap, total)})");
    }

    // ---- Sulphur ----

    /// <summary>A lantern's light collects every uncollected node inside its full radius: the node's <c>collected</c> = 1,
    /// the lantern's flare, the run's Sulphur and the gauge, on every connection in the run. Called on each placement
    /// (and for the first lantern), never per tick.</summary>
    public static async Task Collect(IModuleContext module, Player player, DeepwaterRun run, DeepwaterRun.Lantern lantern)
    {
        List<Thing> due;
        int total;
        lock (run.Gate)
        {
            due = [.. run.Things.Where(t => t.Kind == Kind.Node && !t.Done
                && DeepwaterRun.InFullLanternRadius((t.X, t.Y), lantern))];
            if (due.Count == 0) return;
            foreach (var t in due) t.Done = true;
            run.Flared.Add(lantern.Id);
            run.Sulphur += due.Sum(t => t.Sulphur);
            total = run.Sulphur;
        }
        var members = Members(player).ToList();
        await global::Game.SendToAreaMembers(members, member => DeepwaterLanterns.Flare(member, lantern));
        foreach (var node in due)
            await SendAbout(members, node.Id, member => SendStates(member, node));
        foreach (var member in members)
            await SendGauge(member, run);
        await CollectionBeams(player, run, lantern, due, members);
        module.Log($"{CharacterName(player)}: lantern {lantern.Order} at ({lantern.X}, {lantern.Y}) collected {due.Count} Sulphur nodes, +{due.Sum(t => t.Sulphur)} (run {total}/{run.SulphurCap})"
            + (CollectionBeamRow is null ? "; MiscBeams DeepwaterCollectionBeam is missing, no beams" : ""));
    }

    /// <summary>MiscBeams <c>DeepwaterCollectionBeam</c> (resourse_collection_beam.ao: the fwdline particles and the
    /// AllFlame_Beam_LargeGather sound in its <c>once_01</c>, a 2000 ms view), which no client script creates: per
    /// collected node a <c>ServerBeamEffect</c> from the lantern's flame bone (where lantern.ot's flare plays) to the
    /// node, removed when the view is over. Null when the row is missing (no beam, as before).</summary>
    static ushort? CollectionBeamRow;
    const string FlameBone = "flame_attachment_jntBnd";
    const double CollectionBeamSeconds = 2.0;

    static async Task CollectionBeams(Player player, DeepwaterRun run, DeepwaterRun.Lantern lantern, List<Thing> nodes, List<Player> members)
    {
        if (CollectionBeamRow is not ushort row || nodes.Count == 0) return;
        var ids = new uint[nodes.Count];
        for (int i = 0; i < nodes.Count; i++)
        {
            var node = nodes[i];
            uint id = ids[i] = player.TakeObjectId();
            var beam = new BeamEffectObject(lantern.X, lantern.Y, lantern.Id, node.X * BeamEffectObject.WorldPerCell, node.Y * BeamEffectObject.WorldPerCell,
                node.Id, row, FlameBone);
            var beamBlob = beam.Blob();
            await global::Game.SendToAreaMembers(members, async member =>
            {
                if (await global::Game.SendWorldCreate(PlayerOf(member), id, InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(BeamEffectObject.TypePath), beamBlob),
                    $"0x02bb Allflame collection beam 0x{id:x}: lantern 0x{lantern.Id:x} to Sulphur 0x{node.Id:x}"))
                    await global::Game.SendWorldRecord(PlayerOf(member), id, InstanceProtocol.EnterWakeZone(id));
            });
        }
        // Through the members here by then (a connection may have been replaced by a same-instance reload).
        run.After(AreaTime(player) + CollectionBeamSeconds, async ticking =>
        {
            await global::Game.SendToAreaMembers(Members(ticking), async member =>
            {
                foreach (uint id in ids) await global::Game.SendWorldRemoval(PlayerOf(member), id);
            });
        });
    }

    static async Task SendStates(Player player, Thing thing)
    {
        if (Info(thing.Type) is not { } info || States.GetValueOrDefault(thing.Type) is not { } states) return;
        int index = info.Components.ToList().IndexOf("StateMachine");
        if (index < 0) return;
        states = thing.Kind == Kind.Node ? states.Set("collected", thing.Done ? 1 : 0)
            : states.Set("activated", thing.Done ? 1 : 0).Set("located", 1).Set("collected", thing.Done ? 1 : 0);
        await global::Game.SendWorldRecord(PlayerOf(player), thing.Id, InstanceEntities.StateMachineUpdate(thing.Id, (byte)index, states),
            $"0x02bc Allflame {thing.Kind} 0x{thing.Id:x} {(thing.Kind == Kind.Node ? "collected" : "activated, located")}");
        if (thing.Kind != Kind.Node && QuestObject.TransitionableIndex(info.Components) is int t and >= 0 && thing.Done)
            await global::Game.SendWorldRecord(PlayerOf(player), thing.Id, InstanceEntities.TransitionableUpdate(thing.Id, (byte)t, (byte)info.States),
                $"0x02bc Allflame {thing.Kind} 0x{thing.Id:x} Transitionable → {info.States}");
    }

    // ---- use ----

    /// <summary>C→S 0x24 on a chest or interactable of the run: refused (quietly) unless it is in a lantern's light, else
    /// the player walks up, it is used once (a chest is created again opened under a new id; an interactable's
    /// <c>activated</c> and <c>located</c> = 1 and its Transitionable's last state) and gives its reward.
    /// False when the object is not one of the run's.</summary>
    public static async Task<bool> Use(IModuleContext module, Player player, DeepwaterRun run, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        Thing? thing;
        lock (run.Gate) thing = run.Things.FirstOrDefault(t => t.Id == use.TargetId && t.Kind is not (Kind.Node or Kind.Prop));
        if (thing is null) return false;
        var modPlayer = PlayerOf(player);
        // A failed run's instance is dead: nothing in it opens any more.
        if (thing.Done || run.Failed || player.PlayerLife == 0 || player.Closed || player.LeavingArea || Info(thing.Type) is not { } info)
        {
            await EndAction(player);
            return true;
        }
        double now = AreaTime(player);
        if (!run.InLight((thing.X, thing.Y), now))
        {
            // ClientStrings 8447 DeepwaterErrorCannotInteractWhileDrowning; no message that shows it is known: refused quietly.
            module.Log($"{modPlayer.Character} Allflame {thing.Kind} 0x{thing.Id:x} at ({thing.X}, {thing.Y}) refused: not within Lanternlight");
            await EndAction(player);
            return true;
        }
        int reach = Math.Max(1, info.Size);
        if (!TryBeginObjectWalk(player, requestedAt, thing.X, thing.Y, reach, out var walk)) return true;
        var (action, start, here, _, arrive) = walk;
        if (!use.Started)
            await global::Game.SendWorldRecord(modPlayer, player.Id,
                InstanceProtocol.ActionStarted(player.Id, here.X, here.Y, thing.X, thing.Y, use.SkillId, use.Sequence, use.Flags, targetObjectId: thing.Id));
        if (arrive > start) await AreaDelay(player, arrive - start);
        try
        {
            double arrivedAt = AreaTime(player);
            if (!PlayerActionCurrent(player, action) || player.PlayerLife == 0 || player.Closed || player.LeavingArea || run.Failed
                || !run.InLight((thing.X, thing.Y), arrivedAt)
                || !GameServer.Core.World.PlayerWalk.InWalkUpRange(player.Walk.Position(arrivedAt), (thing.X, thing.Y), reach)) return true;
            await Open(module, player, run, thing, info, arrivedAt);
        }
        finally { await EndAction(player, action); }
        return true;
    }

    internal static async Task OpenNear(IModuleContext module, Player player, DeepwaterRun run, (int X, int Y) at, int radius)
    {
        Thing[] nearby;
        lock (run.Gate)
            nearby = [.. run.Things.Where(t => t.Kind == Kind.SunkenLoot && t.Id != 0 && !t.Done
                && Near(at, (t.X, t.Y), radius))];
        foreach (var thing in nearby)
            if (Info(thing.Type) is { } info)
                await Open(module, player, run, thing, info, AreaTime(player));
    }

    static async Task Open(IModuleContext module, Player player, DeepwaterRun run, Thing thing, QuestObjectTypes.Info info, double arrivedAt)
    {
        lock (run.Gate)
        {
            if (thing.Done || run.Failed || run.Phase == DeepwaterRun.RunPhase.Ended
                || player.PlayerLife == 0 || player.Closed || player.LeavingArea
                || !run.InLight((thing.X, thing.Y), arrivedAt)) return;
            thing.Done = true;
        }
        module.Log($"{CharacterName(player)} Allflame {thing.Kind} 0x{thing.Id:x} {thing.Type.Split('/')[^1]} at ({thing.X}, {thing.Y}) used");
        if (!info.Components.Contains("Chest"))
        {
            // Picked by the clicker's own Blessings, before a send during which the clicker may leave.
            int blessing = thing.Kind == Kind.Altar ? DeepwaterAltars.Choose(player, thing.Type) : -1;
            await SendAbout(Members(player), thing.Id, member => SendStates(member, thing));
            // A member still here stands in for a user who left (by character: a reload replaces the connection). With
            // nobody here the departed one is passed on, for the ground and the run's counts.
            string user = CharacterName(player);
            var present = Members(player).ToList();
            await Reward(module, present.FirstOrDefault(m => CharacterName(m) == user) ?? present.FirstOrDefault()
                ?? player, run, thing, user, blessing);
            return;
        }
        // A chest plays its model's open clip on the closed object; when the clip is over it is created again opened
        // under a new id (Chest has no update reader) and drops its loot. A connection that enters during the clip
        // gets the old id already opened, which the swap replaces; one whose create is still in flight is skipped and
        // can keep the old object or state.
        // Its states first (activated and located 1): the closed object leaves the lantern pointer's list
        // (globals.deepwater_poi, which on_state_located_1 empties) before it is removed, and stops being targetable.
        var open = OpenClip(thing.Model ?? info.AnimatedModel, module.Log);
        await SendAbout(Members(player), thing.Id, async member =>
        {
            await SendStates(member, thing);
            if (open is { } clip)
                await global::Game.SendWorldRecord(PlayerOf(member), thing.Id, InstanceProtocol.AnimationUpdate(thing.Id, 0, clip.Index, 1),
                    $"0x01b2 Allflame {thing.Kind} 0x{thing.Id:x} plays its open clip {clip.Index}");
        });
        string opener = CharacterName(player);
        async Task Opened(Player ticking)
        {
            uint was;
            lock (run.Gate)
            {
                was = thing.Id;
                thing.Id = ticking.TakeObjectId();
            }
            var members = Members(ticking).ToList();
            foreach (var member in members) member.RemoveBlocker(was);
            await SendAbout(members, was, member => global::Game.SendWorldRemoval(PlayerOf(member), was));
            await global::Game.SendToAreaMembers(members, member => Create(member, thing, thing.Id));
            if (info.Blocking && thing.Kind != Kind.WealthyBarrel)
                foreach (var member in members)
                    member.SetObjectBlocker(thing.Id, thing.X, thing.Y, Math.Max(1, info.Size), info.ActorOrChest,
                        collisionRadius: null, blocks: null, phased: !StationaryCollision.StopsPhasing(thing.Type));
            // The loot is the opener's, by character (a same-instance reload replaces the connection): none when they left.
            if (Members(ticking).FirstOrDefault(m => CharacterName(m) == opener) is { } here) await Reward(module, here, run, thing);
        }
        if (open is { } played) run.After(arrivedAt + played.Seconds, Opened);
        else await Opened(player);
    }

    /// <summary>Ends the player's interaction (0x1ad), after a refusal or a use.</summary>
    public static Task EndAction(Player player, int? action = null) =>
        global::Game.SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null,
            still: action is int a ? () => PlayerActionCurrent(player, a) : null);

    /// <summary>Creates the per-player client-driven <c>Deepwater/Objects/Pointer</c> arrow (<c>ghostflame_arrow.ao</c>)
    /// under <c>Program.ViewOf.Value = player</c>. The client drives it automatically from <c>globals.deepwater_poi</c>.</summary>
    public static async Task SpawnPointer(Player player, DeepwaterRun run)
    {
        if (player.Closed || player.LeavingArea || run.Phase == DeepwaterRun.RunPhase.Ended) return;
        uint id;
        lock (run.Gate)
        {
            if (run.Pointers.ContainsKey(player.Id)) return;
            id = player.TakeObjectId();
            run.Pointers[player.Id] = id;
        }
        var at = player.Walk.Position(AreaTime(player));
        var blob = new QuestObject(at.X, at.Y, ["Positioned", "Pointer"]) { Pointer = new PointerData(player.Id, ClientDriven: true) }.Blob();
        var previousView = Program.ViewOf.Value;
        Program.ViewOf.Value = player;
        try
        {
            var modPlayer = PlayerOf(player);
            if (await global::Game.SendWorldCreate(modPlayer, id, InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(DeepwaterConstants.Pointer), blob),
                $"0x02bb Allflame Pointer 0x{id:x} for 0x{player.Id:x}"))
                await global::Game.SendWorldRecord(modPlayer, id, InstanceProtocol.EnterWakeZone(id));
        }
        finally { Program.ViewOf.Value = previousView; }
    }

    /// <summary>Removes <paramref name="player"/>'s per-player <c>Deepwater/Objects/Pointer</c> arrow, if spawned.</summary>
    public static async Task RemovePointer(Player player, DeepwaterRun run)
    {
        uint id;
        lock (run.Gate)
            if (!run.Pointers.Remove(player.Id, out id)) return;
        if (player.Closed) return;
        var previousView = Program.ViewOf.Value;
        Program.ViewOf.Value = player;
        try
        {
            await global::Game.SendWorldRemoval(PlayerOf(player), id, $"0x02bd remove Allflame Pointer 0x{id:x}");
        }
        finally { Program.ViewOf.Value = previousView; }
    }

    // user: who used it, when player may be another. Only the user, still connected here, gets what is their own.
    static async Task Reward(IModuleContext module, Player player, DeepwaterRun run, Thing thing, string? user = null,
        int blessing = -1)
    {
        user ??= CharacterName(player);
        bool own = !player.Closed && !player.LeavingArea && CharacterName(player) == user;
        var catalog = ItemsFor(player);
        var rng = AreaRng(player);
        int level = Math.Clamp(run.Level, 1, 100);
        switch (thing.Kind)
        {
            case Kind.WealthyBarrel:
            {
                var scale = ContainerLoot.Of(player, areaLevel: level, at: (thing.X, thing.Y));
                var league = LeagueFor(player);
                var (rarity, qualityMin, qualityMax) = WealthyBarrelLoot[thing.Type];
                var drops = DropsFor(player).Roll(level, MonsterRarity.Normal, rng,
                    increasedRarity: scale.IncreasedRarity(rarity),
                    quantityMultiplier: scale.Quantity() * Math.Max(0, league.Rules.ItemDropMultiplier),
                    rarityMultiplier: Math.Max(0, league.Rules.EquipmentRarityMultiplier), mapTier: 0, mods: null,
                    areaId: player.Layout.Id, scarabQuantity: 1, characterLevel: player.Pools.Level, areaLevel: level, weights: null,
                    context: DropContext.Container(areaId: player.Layout.Id, leagueId: league.Id, hardMode: league.HardMode),
                    equipmentLevelBonus: 0, categoryMultipliers: scale.Categories);
                var rewards = (qualityMax > 0
                    ? drops.Select(d => d.Type.Components.Contains("Quality")
                        ? d with { Item = d.Item with { Quality = (byte)Math.Max(d.Item.Quality, rng.Next(qualityMin, qualityMax + 1)) } }
                        : d)
                    : drops).ToList();
                GameEvents.RunChestDrops(player, "chest", thing.Type, rewards);
                await Drop(player, thing, ItemDrops.Stacked(rewards));
                break;
            }
            case Kind.SunkenLoot:
            {
                var drops = RollSunkenCurrency(player, level, rng);
                // G: special-room Sunken Loot Ducat drops (Anchorfield -> Kishara, Lost Ruins -> Tzamoto; other rooms small chance for Changeling/Telesia).
                int room = thing.Cell >= 0 && thing.Cell < run.Board.Cells.Count ? run.Board.Cells[thing.Cell].Room : -1;
                string? bonusDucat = room switch
                {
                    19 or 20 when rng.Next(100) < SettingOr("deepwater_room_ducat_chance", 15) => DeepwaterDucats.Kishara,
                    48 or 49 when rng.Next(100) < SettingOr("deepwater_room_ducat_chance", 15) => DeepwaterDucats.Tzamoto,
                    _ when rng.Next(100) < SettingOr("deepwater_sunken_ducat_chance", 4) =>
                        rng.Next(2) == 0 ? DeepwaterDucats.Changeling : DeepwaterDucats.Telesia,
                    _ => null,
                };
                if (bonusDucat is not null && catalog.Find(bonusDucat) is { Supported: true } ducatType)
                    drops.Add(new(ItemCatalog.Create(ducatType) with { StackSize = 1, ItemLevel = (byte)level }, ducatType));
                if (DeepwaterUpgrades.TryChestPiece1(module, player, run.Voyage, IsSpecialRoom(room), level) is { } piece1)
                    drops.Add(piece1);
                await Drop(player, thing, ItemDrops.Stacked(drops));
                break;
            }
            case Kind.PiratesLocker:
            {
                var drops = new List<ItemDrops.Drop>(2);
                string id = DeepwaterDucats.AllDucats[rng.Next(DeepwaterDucats.AllDucats.Length)];
                if (catalog.Find(id) is { Supported: true } ducatType)
                    drops.Add(new(ItemCatalog.Create(ducatType) with { StackSize = 1, ItemLevel = (byte)level }, ducatType));
                int room = thing.Cell >= 0 && thing.Cell < run.Board.Cells.Count ? run.Board.Cells[thing.Cell].Room : -1;
                if (DeepwaterUpgrades.TryChestPiece1(module, player, run.Voyage, IsSpecialRoom(room), level) is { } piece1)
                    drops.Add(piece1);
                if (drops.Count > 0) await Drop(player, thing, drops);
                break;
            }
            case Kind.DrownedOffering:
            {
                DeepwaterSpawners.CursedDucatAmbush(module, player, run, thing.X, thing.Y);
                if (own && await DeepwaterCursedDucats.DropFromOffering(module, player, level) is { } cursedDrop)
                    await Drop(player, thing, [cursedDrop]);
                else
                {
                    // Already unlocked Ducat of the Undead Sea, or the user left: 1 random crafting Ducat instead (G).
                    string id = DeepwaterDucats.AllDucats[rng.Next(DeepwaterDucats.AllDucats.Length)];
                    if (catalog.Find(id) is { Supported: true } ducatType)
                        await Drop(player, thing, [new(ItemCatalog.Create(ducatType) with { StackSize = 1, ItemLevel = (byte)level }, ducatType)]);
                }
                break;
            }
            case Kind.RotmothersStash:
            {
                var drops = RollSunkenCurrency(player, level, rng);
                if (catalog.Find(DeepwaterDucats.Rotmother) is { Supported: true } rotType)
                    drops.Add(new(ItemCatalog.Create(rotType) with { StackSize = 1, ItemLevel = (byte)level }, rotType));
                await Drop(player, thing, ItemDrops.Stacked(drops));
                break;
            }
            case Kind.GoldPile or Kind.Clam:
            {
                // G: level × 8-15 gold, halved for a Treasure Clam.
                int amount = level * rng.Next(8, 16) / (thing.Kind == Kind.Clam ? 2 : 1);
                if (catalog.Find(ItemDrops.GoldId) is { Supported: true } gold && amount > 0)
                    await Drop(player, thing, [new(ItemCatalog.Create(gold) with { StackSize = (ushort)Math.Min(amount, ushort.MaxValue) }, gold)]);
                if (thing.Kind == Kind.Clam && RollClamAmulet(player, thing, level, rng) is { } amulet)
                    await Drop(player, thing, [amulet]);
                break;
            }
            case Kind.Bottle:
                // The bottle item as plain loot; opening it is a later step. Its chest's item_drop_delay (2.3 s) is the
                // model's open clip (2333 ms), which Use waits before the reward.
                if (catalog.Find(BottleItem) is { Supported: true } bottle)
                    await Drop(player, thing, [new(ItemCatalog.Create(bottle) with { ItemLevel = (byte)level }, bottle)]);
                else module.Log($"{CharacterName(player)}: {BottleItem} is not an item the server writes; the bottle drops nothing");
                break;
            case Kind.GoldenLantern:
            {
                int stacks;
                lock (run.Gate) stacks = run.GoldenLanterns[user] = run.GoldenLanterns.GetValueOrDefault(user) + 1;
                if (own) await SendGoldenBuff(player, stacks);
                break;
            }
            case Kind.Altar:
                await DeepwaterAltars.Offer(module, player, blessing);
                break;
            case Kind.SoothingCoral when own:
                await Refill(player);
                break;
            case Kind.Kindling:
                lock (run.Gate) run.Total += 3;
                foreach (var member in Members(player)) await DeepwaterLanterns.SendCount(member, run);
                break;
            case Kind.TormentCage:
            {
                var spots = new List<(int X, int Y)>(3);
                for (int i = 0; i < 3; i++)
                {
                    double angle = Math.Tau * i / 3.0 + rng.NextDouble() * 0.5;
                    spots.Add(player.Layout.Near((thing.X + (int)Math.Round(Math.Cos(angle) * 8), thing.Y + (int)Math.Round(Math.Sin(angle) * 8))));
                }
                int released = await MapTorment.SpawnSpiritsAt(player, spots, (byte)level);
                module.Log($"{CharacterName(player)}: Torment Cage 0x{thing.Id:x} released {released} Tormented Spirits");
                break;
            }
            case Kind.EldritchAltar:
                if (catalog.Find(DeepwaterDucats.Ukatoa) is { Supported: true } ukatoa)
                    await Drop(player, thing,
                        [new(ItemCatalog.Create(ukatoa) with { StackSize = 1, ItemLevel = (byte)level }, ukatoa)]);
                break;
            case Kind.IzaroAltar:
            {
                var drops = RollSunkenCurrency(player, level, rng);
                if (catalog.Find(OfferingToTheGoddessId) is { Supported: true } offering)
                    drops.Add(new(ItemCatalog.Create(offering) with { StackSize = 1, ItemLevel = (byte)level }, offering));
                if (DeepwaterChartStats.RollSupportGem(level, rng, LeagueFor(player).Rules) is { } gem
                    && catalog.ByHash(gem.TypeHash) is { } gemType)
                    drops.Add(new(gem with { Quality = (byte)rng.Next(10, 21) }, gemType));
                await Drop(player, thing, ItemDrops.Stacked(drops));
                break;
            }
            case Kind.TreasureAnchor:
            {
                var drops = RollTreasureAnchorLoot(player, catalog, thing.Type, level);
                if (run.CellRules is { } rules && (uint)thing.Cell < (uint)rules.Length && rules[thing.Cell].HasTransforms)
                {
                    var league = LeagueFor(player);
                    var context = DropContext.Container(areaId: player.Layout.Id, leagueId: league.Id, hardMode: league.HardMode);
                    DeepwaterChartStats.ApplyDropTransforms(drops, catalog, DropsFor(player), in rules[thing.Cell],
                        level, rng, inMap: level >= 68, context: context);
                }
                if (drops.Count > 0) await Drop(player, thing, ItemDrops.Stacked(drops));
                break;
            }
        }
    }

    static ItemDrops.Drop? RollClamAmulet(Player player, Thing thing, int level, Random rng)
    {
        // ESTIMATE: the clam is a source of Rotmother's Mutiny. Use one ordinary container
        // rarity roll until the dedicated drop rate is known. Keep the guaranteed gold separate.
        var scale = ContainerLoot.Of(player, areaLevel: level, at: (thing.X, thing.Y));
        var rules = LeagueFor(player).Rules;
        var settings = SystemSettings.Default;
        double multiplier = Math.Max(0, rules.EquipmentRarityMultiplier) * scale.UniqueChanceRatio
            * settings.DropUniqueChanceMultiplier * settings.DropMultiplier("unique_rarity");
        var chance = ItemDrops.WithIncreasedRarity(ItemDrops.RarityChances(MonsterRarity.Normal),
            scale.IncreasedRarity(), multiplier).Unique;
        if (rng.NextDouble() >= chance) return null;

        var uniques = UniquesFor(player);
        if (uniques.Find("Rotmother's Mutiny") is not { } definition
            || ItemsFor(player).Find(definition.BaseTypeId) is not { Supported: true } basis
            || level < Math.Max(basis.DropLevel, definition.MinDropLevel ?? 0)
            || uniques.Create(definition with { ItemLevel = (byte)level }, rng) is not { } item) return null;
        return new(item with { Identified = false }, basis);
    }

    // loot_constants (deepwater.rare_chest.*): rolls (inclusive range) and increased rarity of the class and jewellery chests.
    static readonly LootConstant RareChestItemsMinC = new("deepwater.rare_chest.items_min", 2),
        RareChestItemsMaxC = new("deepwater.rare_chest.items_max", 3),
        RareChestRarityPct = new("deepwater.rare_chest.rarity_pct", 100);
    // loot_constants (deepwater.miniboss.unique_chance): chance for a miniboss to drop its unique.
    static readonly LootConstant MinibossUniqueChance = new("deepwater.miniboss.unique_chance", 0.10);
    static int RareChestItemsMin => (int)RareChestItemsMinC.Value;
    static int RareChestItemsMax => Math.Max((int)RareChestItemsMaxC.Value, RareChestItemsMin);

    static List<ItemDrops.Drop> RollTreasureAnchorLoot(Player player, ItemCatalog catalog, string chestType, int level)
    {
        var rng = AreaRng(player);
        var drops = new List<ItemDrops.Drop>();
        // The rare-class chests ("Waterlogged Boots Chest"...): G 2-3 rolls of their class at +100% rarity, as the
        // jewellery chest below, and the currency.
        if (RareChestClasses(chestType) is { } classes)
        {
            drops.AddRange(DropsFor(player).Container(level, rng.Next(RareChestItemsMin, RareChestItemsMax + 1), (int)RareChestRarityPct.Value, rng, t => classes.Contains(t.Class)));
            drops.AddRange(RollSunkenCurrency(player, level, rng));
            return drops;
        }
        if (chestType.Contains("DeepwaterChestMaps", StringComparison.Ordinal))
        {
            // G: 2-3 maps of the run's tier (area level 68 is tier 1), each a sure drop.
            int tier = Math.Clamp(level - 67, 1, 16);
            for (int i = rng.Next(2, 4); i > 0; i--)
                if (DropsFor(player).Map(MapModsOf(player), global::MapInfluence.MapRollFor(player), level, MonsterRarity.Unique, tier, rng, chanceFactor: 1000) is { } map) drops.Add(map);
            if (drops.Count == 0) drops.AddRange(RollSunkenCurrency(player, level, rng));
            return drops;
        }
        if (chestType.EndsWith("AllflameEmbers", StringComparison.Ordinal))
        {
            // "Glowing Allflame Chest": a random 3.29 Allflame Ember, G one. The NecropolisPacks bases are the removed
            // Necropolis embers, and the Ember of Kulemak (BetrayalAllflamePack) is the Syndicate Mastermind's.
            var embers = catalog.All.Where(t => t.Supported && t.Id.StartsWith("Metadata/Items/MapFragments/", StringComparison.Ordinal)
                && t.Id.EndsWith("AllflamePack", StringComparison.Ordinal) && !t.Id.EndsWith("/BetrayalAllflamePack", StringComparison.Ordinal)
                && t.Name.StartsWith("Allflame Ember", StringComparison.Ordinal)).ToList();
            if (embers.Count > 0)
            {
                var ember = embers[rng.Next(embers.Count)];
                drops.Add(new(ItemCatalog.Create(ember) with { ItemLevel = (byte)level }, ember));
            }
            else drops.AddRange(RollSunkenCurrency(player, level, rng));
            return drops;
        }
        if (chestType.EndsWith("StackedDecks", StringComparison.Ordinal))
        {
            if (catalog.Find(DeepwaterChartStats.StackedDeckId) is { Supported: true } deck)
                drops.Add(new(ItemCatalog.Create(deck) with { StackSize = (ushort)rng.Next(2, 5), ItemLevel = (byte)level }, deck));
            return drops;
        }
        if (chestType.Contains("Scarab", StringComparison.Ordinal))
        {
            var roller = DropsFor(player);
            var mods = MapModsOf(player);
            for (int i = rng.Next(1, 3); i > 0; i--)
                if (global::Game.MapScarab(roller, rng, level, mods) is { } scarab) drops.Add(scarab);
            return drops;
        }
        if (chestType.Contains("AnchorUnique", StringComparison.Ordinal))
        {
            bool Matches(ItemCatalog.BaseType t) => chestType.EndsWith("Armour", StringComparison.Ordinal)
                ? t.Class is "Body Armour" or "Helmet" or "Gloves" or "Boots" or "Shield"
                : chestType.EndsWith("Weapon", StringComparison.Ordinal)
                    ? t.Components.Contains("Weapon")
                    : t.Class is "Ring" or "Amulet" or "Belt";
            if (DropsFor(player).UniqueDrop(level, rng, acceptsBase: Matches, itemLevel: level, inMap: level >= 68) is { } uDrop)
                drops.Add(uDrop);
            drops.AddRange(RollSunkenCurrency(player, level, rng));
            return drops;
        }
        if (chestType.EndsWith("RareJewellery", StringComparison.Ordinal))
        {
            drops.AddRange(DropsFor(player).Container(level, rng.Next(RareChestItemsMin, RareChestItemsMax + 1), (int)RareChestRarityPct.Value, rng, t => t.Class is "Ring" or "Amulet" or "Belt"));
            drops.AddRange(RollSunkenCurrency(player, level, rng));
            return drops;
        }
        // CurrencyTreasureChestOpulent / fallback: richer currency + small Ducat chance.
        drops.AddRange(RollSunkenCurrency(player, level, rng));
        drops.AddRange(RollSunkenCurrency(player, level, rng));
        if (rng.Next(100) < SettingOr("deepwater_sunken_ducat_chance", 8))
        {
            string id = DeepwaterDucats.AllDucats[rng.Next(DeepwaterDucats.AllDucats.Length)];
            if (catalog.Find(id) is { Supported: true } ducatType)
                drops.Add(new(ItemCatalog.Create(ducatType) with { StackSize = 1, ItemLevel = (byte)level }, ducatType));
        }
        return drops;
    }

    /// <summary>The item classes of a <c>DeepwaterChestRare*</c> chest (its name: "Waterlogged Boots", "Sopping
    /// Weaponry", "Sopping Artillery", "Saturated Protection"...), or null for another chest.</summary>
    static string[]? RareChestClasses(string chestType)
    {
        const string Rare = Chests + "DeepwaterChestRare";
        if (!chestType.StartsWith(Rare, StringComparison.Ordinal)) return null;
        return chestType[Rare.Length..] switch
        {
            "Boots" => ["Boots"],
            "Helmets" => ["Helmet"],
            "Gloves" => ["Gloves"],
            "BodyArmour" => ["Body Armour"],
            "Shield" => ["Shield"],
            "MeleeWeapon" => ["One Hand Sword", "Thrusting One Hand Sword", "One Hand Axe", "One Hand Mace", "Sceptre", "Dagger", "Rune Dagger", "Claw",
                "Two Hand Sword", "Two Hand Axe", "Two Hand Mace", "Staff", "Warstaff"],
            "RangedWeapon" => ["Bow", "Wand", "Quiver"],
            "Jewellery" => null,
            _ => null,
        };
    }

    // 3-6 DropDataProvider-backed non-scroll currency items respecting drop_level.
    static List<ItemDrops.Drop> RollSunkenCurrency(Player player, int level, Random rng)
    {
        var roller = DropsFor(player);
        var drops = new List<ItemDrops.Drop>();
        for (int i = rng.Next(3, 7); i > 0; i--)
            if (roller.CurrencyDrop(level, rng, excludeScrolls: true) is { } cur)
                drops.Add(cur);
        return drops;
    }

    static Task Drop(Player player, Thing thing, IReadOnlyList<ItemDrops.Drop> drops) =>
        Drop(player, thing.X, thing.Y, Info(thing.Type)?.Size ?? 1, $"Allflame {thing.Kind} 0x{thing.Id:x}", drops);

    /// <summary>Items on the ground in a ring around an object of this size, as just dropped (nothing when the area allows
    /// no loot).</summary>
    internal static Task Drop(Player player, int x, int y, int size, string label, IReadOnlyList<ItemDrops.Drop> drops) =>
        Drop(player, x, y, size, label, drops, delaySeconds: 0, staggerSeconds: 0);

    /// <summary>Commits items into <c>instance.Ground</c> in a ring around an object of this size, then presents them
    /// through <c>Game.PresentDrops</c> with the requested open delay and fountain stagger.</summary>
    internal static async Task Drop(Player player, int x, int y, int size, string label, IReadOnlyList<ItemDrops.Drop> drops,
        double delaySeconds, double staggerSeconds)
    {
        if (!GameEvents.AllowsLoot(player) || Environment.GetEnvironmentVariable("Game_DROPS") == "0") return;
        var rng = AreaRng(player);
        int ring = Math.Max(2, size / 2 + 2);
        var placed = new List<(uint Id, WorldItemObject Item, string Log)>(drops.Count);
        for (int i = 0; i < drops.Count; i++)
        {
            double angle = i * 2.399963229728653 + rng.NextDouble();
            var at = player.Layout.Near((x + (int)Math.Round(Math.Cos(angle) * ring), y + (int)Math.Round(Math.Sin(angle) * ring)));
            var ground = new WorldItemObject(at.X, at.Y, drops[i].Item);
            uint id = player.Instance.Ground.Add(ground, player);
            if (id == 0) continue;
            // The add may have turned a currency drop into another (GroundItemPreparing).
            string name = ItemsFor(player).ByHash(ground.Item.TypeHash)?.Name ?? drops[i].Type.Name;
            placed.Add((id, ground, $"{label} drops {name} ×{ground.Item.StackSize}"));
        }
        await global::Game.PresentDrops(player, placed, delaySeconds, staggerSeconds);
    }

    /// <summary>Golden Lantern's Glow (BuffDefinitions 2798) with its stacks, one per Golden Lantern used, for the rest of
    /// the run: the same instance again with the new count.</summary>
    static async Task SendGoldenBuff(Player player, int stacks)
    {
        var box = GoldenBuffs.GetValue(player, p =>
        {
            ushort id = p.NextBuff++;
            return new StrongBox<ushort>(id == 0 ? p.NextBuff++ : id);
        });
        await global::Game.SendWorldRecord(PlayerOf(player), player.Id,
            InstanceEntities.AddBuff(player.Id, box.Value, DeepwaterConstants.GoldenLanternBuff, stacks: (ushort)Math.Clamp(stacks, 1, ushort.MaxValue)),
            $"0x01c1 Golden Lantern's Glow × {stacks}");
    }

    // Soothing Coral: life, mana and energy shield full, and the flasks' charges.
    static async Task Refill(Player player)
    {
        if (player.PlayerLife == 0) return;
        player.PlayerLife = Math.Max(player.PlayerLife, LifeCap(player));
        global::Game.RefillPlayerEnergyShield(player);
        player.PlayerMana = Math.Max(player.PlayerMana, (uint)UnreservedMana(player));
        await global::Game.SendWorldRecord(player, player.Id, PlayerLifeUpdate(player), $"0x01b1 Soothing Coral: life {player.PlayerLife}");
        await SendPlayerMana(player, $"0x01b1 Soothing Coral: mana {player.PlayerMana}");
        await global::Game.SendWorldRecord(player, player.Id, InstanceProtocol.LifeUpdate(player.Id, player.EnergyShield.Current, pool: 2),
            $"0x01b1 Soothing Coral: energy shield {player.EnergyShield.Current}");
        await GainFlaskCharges(player, int.MaxValue, "Soothing Coral");
    }

    /// <summary>Precomputes the special-room rare-monster Ducat target and drop chance (%) per board cell (built once at
    /// <c>StartRun</c>, O(1) lookup and 0 allocations on the per-kill hot path).</summary>
    public static (string?[]? Ducats, int[]? Chances) RoomRareDucats(DeepwaterBoard board)
    {
        int n = board.Cells.Count;
        string?[]? ducats = null;
        int[]? chances = null;
        int roomChance = SettingOr("deepwater_room_ducat_chance", 15);
        for (int i = 0; i < n; i++)
        {
            var (ducat, chance) = board.Cells[i].Room switch
            {
                61 or 62 => (DeepwaterDucats.Brinehook, 15),          // Brine King's Domain (room stat 23289 = 15%)
                42 or 43 => (DeepwaterDucats.Merrick, roomChance),    // Pelagic Abyss (G)
                21 or 22 or 46 or 47 => (DeepwaterDucats.Genteel, roomChance), // Infested Bathyspheres / Sea Pillars (G)
                63 or 64 => (DeepwaterDucats.Cyaxan, roomChance),     // Diving Shoals (G)
                65 or 66 => (DeepwaterDucats.Katakohi, roomChance),   // Sunken Totems (G)
                _ => ((string?)null, 0),
            };
            if (ducat is null || chance <= 0) continue;
            ducats ??= new string?[n];
            chances ??= new int[n];
            ducats[i] = ducat;
            chances[i] = chance;
        }
        return (ducats, chances);
    }

    // ---- drops ----

    /// <summary>GameEvents.Drops in a run: the league's monsters drop map-related items at −50 %
    /// (<c>map_related_item_drop_chance_+%_final_from_league</c> −50, DeepwaterBase.ot), Cursed Ducat IIQ/IIR multipliers
    /// apply to all kills, a Voyage cell multiplies by its own quantity and rarity, special-room rare monsters roll their
    /// targeted Ducat, and the killer's Golden Lantern stacks add +10 % quantity and +30 % rarity each (Ruthless +3 % / +10 %;
    /// the wiki), applied as multipliers (G).</summary>
    public static void Drops(DropRoll roll, DeepwaterRun run)
    {
        if (roll.Monster.VarietyId.StartsWith(LeagueMonsters, StringComparison.Ordinal)) roll.MapRelated *= 0.5;
        DeepwaterCursedDucats.ApplyDropFactors(roll, run.CursedQuantityFactor, run.CursedRarityFactor);
        bool isRare = roll.Monster.Rarity >= MonsterRarity.Rare;
        var rng = AreaRng(roll.Player);
        // Compute cell index once for Voyage cell multipliers, special-room rare Ducats, and per-cell chart/border rules (0 allocs per kill).
        int cell = (run.CellQuantity is not null || run.HasAnyCellDrops || (isRare && run.CellRareDucat is not null))
            ? run.CellIndex(roll.Monster.X, roll.Monster.Y) : -1;
        if (run.CellQuantity is { } cellQuantity && run.CellRarity is { } cellRarity && (uint)cell < (uint)cellQuantity.Length)
        {
            roll.Quantity *= cellQuantity[cell];
            roll.Rarity *= cellRarity[cell];
        }
        if (isRare && run.CellRareDucat is { } cellDucats && run.CellRareDucatChance is { } cellChances
            && (uint)cell < (uint)cellDucats.Length && cellDucats[cell] is { } ducatId && cellChances[cell] > 0
            && rng.Next(100) < cellChances[cell])
        {
            roll.Items.Add(ducatId);
        }
        if (run.HasAnyCellDrops && run.CellRules is { } rules && (uint)cell < (uint)rules.Length)
        {
            ref readonly var cr = ref rules[cell];
            if (cr.ExtraScarabFactor > 1.0)
            {
                double scarabChance = Math.Clamp(SystemSettings.Default.Get("drop_scarab_chance_pct"), 0, 100) / 100.0 * (cr.ExtraScarabFactor - 1.0);
                if (rng.NextDouble() < scarabChance
                    && global::Game.MapScarab(DropsFor(roll.Player), rng, roll.Monster.Level, MapModsOf(roll.Player)) is { } extraScarab)
                    roll.Made.Add(extraScarab.Item);
            }
            if (cr.ExtraCurrencyFactor > 1.0)
            {
                double expected = global::Game.CurrencyDropExpected(roll.Monster.Rarity) * (cr.ExtraCurrencyFactor - 1.0);
                int whole = (int)expected + (rng.NextDouble() < expected - (int)expected ? 1 : 0);
                var roller = DropsFor(roll.Player);
                for (int i = 0; i < whole; i++)
                    if (roller.CurrencyDrop(roll.Monster.Level, rng) is { } extraCur)
                        roll.Made.Add(extraCur.Item);
            }
            if (isRare)
            {
                if (cr.RareCurrencyDrops is { Length: > 0 } rareDrops)
                {
                    for (int i = 0; i < rareDrops.Length; i++)
                        roll.Stacks.Add(rareDrops[i]);
                }
                if (cr.RareExtraScarab > 0 && roll.Monster.Rarity == MonsterRarity.Rare)
                {
                    var roller = DropsFor(roll.Player);
                    var mods = MapModsOf(roll.Player);
                    for (int i = 0; i < cr.RareExtraScarab; i++)
                        if (global::Game.MapScarab(roller, rng, roll.Monster.Level, mods) is { } rareScarab)
                            roll.Made.Add(rareScarab.Item);
                }
                if (cr.RareSupportGemChance > 0 && rng.Next(100) < cr.RareSupportGemChance
                    && DeepwaterChartStats.RollSupportGem(roll.Monster.Level, rng, LeagueFor(roll.Player).Rules) is { } supportGem)
                {
                    roll.Made.Add(supportGem);
                }
            }
            if (cr.HasTransforms)
            {
                var capturedRules = cr;
                var catalog = ItemsFor(roll.Player);
                var roller = DropsFor(roll.Player);
                int monsterLevel = roll.Monster.Level;
                // Deepwater runs are non-Atlas (Area.Tier is always 0) and use the same endgame-area rule as the other
                // non-Atlas containers here and in MapBeyond/MapTorment/StrongboxLoot.
                bool inMap = monsterLevel >= 68;
                roll.AddTransform(drops => DeepwaterChartStats.ApplyDropTransforms(
                    drops, catalog, roller, in capturedRules, monsterLevel, rng, inMap, roll.Context));
            }
        }
        if (roll.Monster.Rarity == MonsterRarity.Unique)
        {
            if (roll.Monster.VarietyId.Equals(DeepwaterCursedDucats.CaptainsbaneVariety, StringComparison.Ordinal))
            {
                if (rng.NextDouble() < MinibossUniqueChance.Value) roll.Items.Add("Dread Captain's Cutlass");
            }
            else if (roll.Monster.VarietyId.Equals(DeepwaterCursedDucats.FilthscrabbleVariety, StringComparison.Ordinal))
            {
                if (rng.NextDouble() < MinibossUniqueChance.Value) roll.Items.Add("The Draugur's Lantern");
            }
        }
        int stacks;
        lock (run.Gate) stacks = run.GoldenLanterns.GetValueOrDefault(CharacterName(roll.Player));
        if (stacks == 0) return;
        var (rarity, quantity) = LeagueFor(roll.Player).HardMode ? (10, 3) : (30, 10);
        roll.Quantity *= 1 + quantity * stacks / 100.0;
        roll.Rarity *= 1 + rarity * stacks / 100.0;
    }

    /// <summary>The run's loot for /state.</summary>
    public static System.Text.Json.Nodes.JsonObject State(DeepwaterRun run)
    {
        lock (run.Gate)
            return new()
            {
                ["sulphur"] = run.Sulphur, ["sulphurCap"] = run.SulphurCap,
                ["nodes"] = run.Things.Count(t => t.Kind == Kind.Node), ["nodesCollected"] = run.Things.Count(t => t.Kind == Kind.Node && t.Done),
                ["objects"] = new System.Text.Json.Nodes.JsonArray([.. run.Things.Where(t => t.Kind != Kind.Node).Select(t => (System.Text.Json.Nodes.JsonNode)new System.Text.Json.Nodes.JsonObject
                {
                    ["id"] = t.Id, ["kind"] = t.Kind.ToString(), ["x"] = t.X, ["y"] = t.Y, ["cell"] = t.Cell, ["used"] = t.Done, ["fromRoom"] = t.FromRoom,
                })]),
                ["goldenLanterns"] = new System.Text.Json.Nodes.JsonObject([.. run.GoldenLanterns.Select(g => KeyValuePair.Create(g.Key, (System.Text.Json.Nodes.JsonNode?)g.Value))]),
            };
    }
}
