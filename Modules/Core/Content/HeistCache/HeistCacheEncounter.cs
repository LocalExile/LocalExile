using System.Runtime.CompilerServices;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Modding;

namespace GameServer.Modules.HeistCache;

/// <summary>
/// One instance's Smuggler's Caches: where they stand, the click, and the open. The state belongs to the instance, not
/// to a player: a player who enters is shown the same caches, an opened one back open.
/// <list type="bullet">
/// <item>The create is a measured 39-byte body of one cache (level 70): no StateMachine segment, the extra 0x01 at
/// offset 16, ObjectMagicProperties 08 00 00 00. The cache's component list has no StateMachine, so the Strongbox
/// writers must not be used here.</item>
/// <item>The Chest component reads its opened bit on creation. Its update reader returns immediately, so opening
/// the cache replaces its closed presentation. An arriving player receives the same opened create.</item>
/// <item>Ordinary caches open on the click's frame. A guarded map cache opens after its nearby Heist patrol is defeated.</item>
/// </list>
/// </summary>
public sealed class HeistCacheEncounter
{
    public sealed class Box
    {
        public uint Id;
        public required (int X, int Y) Cell;
        public required int Level;
        /// <summary>closed, open.</summary>
        public string Stage = "closed";
        /// <summary>The instance's persisted monster pack. Zero means no guards have been placed.</summary>
        public int GuardPack;
        /// <summary>Chest metadata path (<see cref="HeistCacheTables.IndoorPath"/> indoors,
        /// <see cref="HeistCacheTables.Path"/> outdoors, or <see cref="HeistCacheTables.RampartsPath"/> in 2_8_1).
        /// </summary>
        public string Path = HeistCacheTables.Path;
        /// <summary>Facing angle in radians (e.g. Ramparts authored cache rotation from <c>secret_1.arm</c>).</summary>
        public float Rotation;
        /// <summary>The area this box was last created in, so a re-made area is shown it again.</summary>
        public object? Shown;
    }

    public sealed class State
    {
        public readonly List<Box> Boxes = [];
        public readonly SemaphoreSlim Gate = new(1, 1);
        public bool Placed;
        public string Why = "";
    }

    const string StateKey = "HeistCache.Boxes";
    readonly ConditionalWeakTable<InstanceState, State> _states = new();

    /// <summary>The instance's state, made (and read back from the instance's saved text) on first use.</summary>
    public State For(Player player) => _states.GetValue(player.Instance, instance =>
    {
        var state = new State();
        if (instance.ContentState.TryGetValue(StateKey, out var text))
            foreach (var part in text.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                var f = part.Split(',');
                if (f.Length is >= 5 and <= 8 && uint.TryParse(f[0], out uint id) && int.TryParse(f[1], out int x)
                    && int.TryParse(f[2], out int y) && int.TryParse(f[3], out int level))
                {
                    int guard = f.Length >= 6 && int.TryParse(f[5], out int pack) ? pack : 0;
                    string path = f.Length >= 7 && !string.IsNullOrEmpty(f[6]) ? f[6] : HeistCacheTables.Path;
                    var inv = System.Globalization.CultureInfo.InvariantCulture;
                    float rotation = f.Length >= 8 && float.TryParse(f[7], inv, out float rot) && float.IsFinite(rot)
                        ? rot : 0f;
                    state.Boxes.Add(new Box
                    {
                        Id = id, Cell = (x, y), Level = level, Stage = f[4],
                        GuardPack = guard, Path = path, Rotation = rotation,
                    });
                }
            }
        if (state.Boxes.Count > 0) state.Placed = true;
        return state;
    });

    /// <summary>The instance's state when it has caches, without making one for every area a click happens in.</summary>
    State? Existing(Player player)
    {
        if (player.Instance is not { } instance) return null;
        if (_states.TryGetValue(instance, out var state)) return state.Boxes.Count > 0 ? state : null;
        return instance.ContentState.ContainsKey(StateKey) ? For(player) : null;
    }

    public bool AllOpened(Player player) =>
        Existing(player) is { Boxes: { Count: > 0 } boxes } && boxes.All(box => box.Stage == "open");

    /// <summary>Whether this instance has any Smuggler's Cache (placed now or restored from its kept state).</summary>
    public bool Present(Player player) => Existing(player) is { Boxes.Count: > 0 };

    static string ResolvePath(Box box) => string.IsNullOrEmpty(box.Path) ? HeistCacheTables.Path : box.Path;

    void Save(Player player, State state)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        player.Instance.ContentState[StateKey] = string.Join(";", state.Boxes.Select(
            b => $"{b.Id},{b.Cell.X},{b.Cell.Y},{b.Level},{b.Stage},{b.GuardPack},"
                + $"{ResolvePath(b)},{b.Rotation.ToString("R", inv)}"));
    }

    static int GuaranteedCaches(Player player) => MapModsOf(player)?.Get(Stat.MapSpawnHeistSmugglersCache) ?? 0;
    static bool GuardedCaches(Player player) => MapModsOf(player)?.Get(Stat.MapSupporterHeistCache) > 0;


    /// <summary>Module unload: drop the in-memory states; the instance's own text restores them.</summary>
    public void Clear() => _states.Clear();

    // ---- placement ----------------------------------------------------------------------------------------------------

    /// <summary>
    /// A new instance's population: as many caches as the Heist row gives it (the client's WorldAreaLeagueChances,
    /// column 18), each on a walkable cell with room, apart from the others. Deterministic in the area and its seed.
    /// Runs in Acts 6–10 campaign areas (11–15% per WorldAreaLeagueChances; Acts 1–5 naturally roll 0%) and maps,
    /// skipping towns, hideouts, Twilight Strand, and Labyrinth.
    /// </summary>
    public async Task OnAreaPopulated(AreaPopulated area)
    {
        var player = area.Player;
        var layout = player.Layout;
        int guaranteed = GuaranteedCaches(player);
        if (layout.Walkable is null || (guaranteed <= 0 && !AllowsRandomLeagueEncounters(player))) return;
        var state = For(player);
        await state.Gate.WaitAsync();
        try
        {
            if (state.Placed) return;
            state.Placed = true;
            var stats = player.Instance.AreaStats(() => AreaLeagueStats(player));
            int S(uint name) => stats.GetValueOrDefault(name);
            // CoreLeagues[19].ForcedSpawnStat sets the base count even when Straight and Narrow blocks the roll.
            long forced = Math.Max(0, S(Stat.MapSpawnHeistSmugglersCache)) + (long)Math.Max(0, S(Stat.MapSpawnXAdditionalHeistSmugglersCaches));
            bool disabled = S(Stat.MapDisableHeistFromChance) > 0;
            if ((S(Stat.MapDisableLeagues) & (1 << LeagueChances.Heist)) != 0 || S(Stat.AtlasKeystoneNoExtraContent) > 0 || S(Stat.MapNukeEverything) > 0
                || S(Stat.MapAreaUnderlevelled) > 0 || disabled && forced == 0)
            { state.Why = "disabled by the map's stats"; return; }
            // The encounter's own draws, apart from the packs' (the same instance gets the same caches). When the map
            // zeroes the base chance, only the added chance rolls: the base is scaled to nothing, not the whole roll.
            var rng = new Random(area.Seed ^ 0x48656973);
            bool hardMode = player.LeagueModule?.HardMode == true;
            int count = disabled ? 0 : LeagueChances.Current.Count(layout.Id, LeagueChances.Heist, rng, alternate: hardMode,
                increased: S(Stat.MapExtraContentHasNoBaseChanceToSpawn) > 0 ? -100 : S(Stat.MapLeagueBaseChancePlusPctFinal),
                added: AdditionalLeagueChance(layout.Id, LeagueChances.Heist, stats, S(Stat.MapSmugglersCacheAdditionalChancePct)),
                encounterIncrease: S(Stat.MapHeistSmugglersCacheEncounterChancePlusPct));
            if (!MapDevices.IsMapArea(layout.Hash) && layout.Id == RampartsAreaId
                && !player.Character.HasQuestFlag(RampartsCacheFlag))
                count = Math.Max(count, 1);
            if (forced + count > 0)
            {
                if (RandomRolls.Chance(S(Stat.MapHeistSpawn6AdditionalSmugglersCachesChancePct), 100, rng)) count += 6;
                if (RandomRolls.Chance(S(Stat.MapHeistSpawnAdditionalSmugglersCacheChancePct), 100, rng)) count++;
                count = ActorScale.Saturate(forced + count);
            }
            state.Why = $"league roll Heist {count}";
            if (count <= 0) return;
            await PlaceBoxes(area, count, rng, state);
            Console.WriteLine($"[heist-cache] {layout.Id}: {state.Why}, {state.Boxes.Count} placed");
        }
        finally { state.Gate.Release(); }
    }

    /// <summary>Place <paramref name="count"/> caches in this instance, on the encounter's own draws.</summary>
    async Task PlaceBoxes(AreaPopulated area, int count, Random rng, State state)
    {
        var player = area.Player;
        var takenCells = area.Taken.ToList();
        int remaining = count;

        // Act 8 Sarn Ramparts (2_8_1) authors a Smuggler's Cache in secret_1.arm (Chests row 2046).
        if (remaining > 0 && player.Layout.Id == RampartsAreaId
            && player.Layout.Level?.RoomObjects.FirstOrDefault(
                o => o.Type == HeistCacheTables.RampartsPath) is { } authored)
        {
            var authoredCell = (authored.X, authored.Y);
            takenCells.Add(authoredCell);
            var box = new Box
            {
                Cell = authoredCell, Level = area.Level,
                Path = HeistCacheTables.RampartsPath, Rotation = authored.Rotation,
            };
            state.Boxes.Add(box);
            await Present(player, box);
            if (GuardedCaches(player)) await SpawnGuards(player, state, box);
            Save(player, state);
            remaining--;
        }

        string cachePath = HeistCacheTables.PathForArea(player.Layout.Id);
        for (int i = 0; i < remaining; i++)
        {
            if (AreaPopulation.EncounterSpot(area, takenCells, rng, HeistCacheTables.PlaceApart) is not { } cell) break;
            takenCells.Add(cell);
            var box = new Box { Cell = cell, Level = area.Level, Path = cachePath };
            state.Boxes.Add(box);
            await Present(player, box);
            if (GuardedCaches(player)) await SpawnGuards(player, state, box);
            Save(player, state);
        }
    }

    // The supporter modifier names no composition. Use a native basic Heist thug patrol and its fixed members.
    static readonly string[] GuardPatrols = ["heist-patrol-thug-basic1", "heist-patrol-thug-basic2", "heist-patrol-thug-basic3"];

    static async Task SpawnGuards(Player player, State state, Box box)
    {
        if (box.GuardPack != 0 || box.Stage != "closed" || player.Closed || player.LeavingArea) return;
        var rng = new Random(unchecked((int)player.Seed ^ (box.Cell.X * 397) ^ box.Cell.Y ^ 0x48477561));
        if (Packs.Find(GuardPatrols[rng.Next(GuardPatrols.Length)]) is not { FixedEntries.Count: > 0 } patrol) return;

        // Ordinary population allocates low consecutive pack IDs. Use the other end for the caches' patrols.
        int group = int.MaxValue - state.Boxes.IndexOf(box);
        int total = patrol.FixedEntries.Sum(entry => entry.Count), member = 0;
        double start = rng.NextDouble() * Math.Tau;
        foreach (var (row, count) in patrol.FixedEntries)
        {
            if (Monsters.Find(row.ToString()) is not { Supported: true } variety) continue;
            for (int i = 0; i < count; i++)
            {
                double angle = start + Math.Tau * member++ / total;
                var at = player.Layout.Near((box.Cell.X + (int)(Math.Cos(angle) * 12), box.Cell.Y + (int)(Math.Sin(angle) * 12)));
                if (await SpawnEncounterPackMonster(player, group, variety, (byte)box.Level, at.X, at.Y) != 0)
                    box.GuardPack = group;
            }
        }
    }

    static bool HasLivingGuards(Player player, int pack) => pack != 0
        && (player.Area.Monsters.Values.Concat(player.Area.DormantRoster.Values)
                .Any(monster => monster.PackId == pack && MonsterLiving(monster))
            || HeldBackLocked(player).Any(monster => monster.PackId == pack));

    /// <summary>
    /// A player entered the area: every cache of the instance is shown to the area (once; a player who enters later is
    /// given it with the area's objects) and blocks this player's own walk. A saved instance whose area was made again
    /// gets its caches created again, on new ids, an opened one open.
    /// </summary>
    public async Task OnPlayerEntered(Player player)
    {
        var state = Existing(player);
        if (state is null) return;
        await state.Gate.WaitAsync();
        try
        {
            bool guarded = GuardedCaches(player);
            foreach (var box in state.Boxes.ToArray())
            {
                if (!ReferenceEquals(box.Shown, player.Area))
                {
                    if (player.Area.Objects.Has(box.Id)) box.Shown = player.Area;
                    else { box.Id = WorldOf(player).NewObjectId(); await Present(player, box); Save(player, state); }
                }
                player.SetObjectBlocker(box.Id, box.Cell.X, box.Cell.Y, HeistCacheTables.BoxSize, true,
                    collisionRadius: null, blocks: null, phased: true);
                if (guarded && box.GuardPack == 0 && box.Stage == "closed")
                {
                    await SpawnGuards(player, state, box);
                    Save(player, state);
                }
            }
        }
        finally { state.Gate.Release(); }
    }

    /// <summary>
    /// The cache's create blob for a cache at <paramref name="cell"/> of <paramref name="level"/> (the area level),
    /// <paramref name="opened"/> when the instance has already opened it. The offsets: 0-1 flags 00 00; 2-5 x, 6-9 y
    /// (LE i32); 10-13 facing f32 0; 14-15 u16 0; 16: 0x01 (the extra byte vs a strongbox); 17: 00; 18: 00 Animated;
    /// 19: opened; 20: level; 21: 00; 22: Stats 0 pairs + the 9-byte tail (u32 0, f32 3.0, u8 1); 32-35
    /// ObjectMagicProperties 08 00 00 00; 36: 01 InteractionAction; 37: 00 MinimapIcon; 38: 00 tasks. No StateMachine
    /// segment: the cache's own component list has none, and a create that lists more would shift every later field.
    /// </summary>
    public static byte[] CreateBody((int X, int Y) cell, int level, bool opened) =>
        CreateBody(cell, level, opened, 0f);

    public static byte[] CreateBody((int X, int Y) cell, int level, bool opened, float rotation)
    {
        var w = new BlobWriter().U8(0).U8(0);
        w.I32(cell.X).I32(cell.Y).F32(rotation).U16(0).U8(0x01).U8(0x00); // Positioned: 0x01 at offset 16 [measured]
        w.U8(0x00);                                               // Animated: the type's own model
        w.U8(opened ? (byte)1 : (byte)0).U8((byte)Math.Clamp(level, 0, 255)).U8(0); // Chest: opened@19, level@20
        w.U8(0x00).U32(0).U32(0x40400000).U8(0x01);               // Stats: 0 pairs + tail [measured]
        w.U16(0x0008).U8(0x00).U8(0x00);                         // ObjectMagicProperties 08 00 00 00 [measured]
        w.U8(opened ? (byte)0x00 : (byte)0x01);                   // InteractionAction (0 once opened)
        w.U8(opened ? (byte)0x06 : (byte)0x00);                   // MinimapIcon (0x06 = hidden once opened)
        return w.U8(0x00).ToArray();                              // tasks
    }

    /// <summary>Create the box in the player's area, as the area's object: every client of the area is given it, and a
    /// client that joins later is given it with the area's objects. Called under the state's gate.</summary>
    async Task Present(Player player, Box box)
    {
        var world = WorldOf(player);
        if (box.Id == 0) box.Id = world.NewObjectId();
        player.SetObjectBlocker(box.Id, box.Cell.X, box.Cell.Y, HeistCacheTables.BoxSize, true,
            collisionRadius: null, blocks: null, phased: true);
        bool opened = box.Stage == "open";
        string path = ResolvePath(box);
        // CreateInWakeZone already appends the wake bytes, so no wake: true here or the wake goes out twice. The factory
        // builds the bytes afresh for each client.
        if (await SendWorldCreate(player, box.Id, () =>
            InstanceEntities.CreateInWakeZone(box.Id, InstanceEntities.ObjectTypeHash(path),
                CreateBody(box.Cell, box.Level, opened, box.Rotation)),
            $"Smuggler's Cache ({path.Split('/')[^1]}) 0x{box.Id:x} level {box.Level} at {box.Cell} ({box.Stage})"))
            box.Shown = player.Area;
    }

    // ---- the click ----------------------------------------------------------------------------------------------------

    /// <summary>A click on one of this instance's caches: the character walks up to it before opening it.</summary>
    public async Task<bool> OnUse(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (Existing(player) is not { } state) return false;
        Box? box;
        lock (state) box = state.Boxes.FirstOrDefault(b => b.Id == use.TargetId && b.Id != 0);
        if (box is null) return false;
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return true;
        if (box.Stage != "closed") return true;
        if (!TryBeginObjectWalk(player, requestedAt, box.Cell.X, box.Cell.Y, HeistCacheTables.BoxSize, out var walk)) return true;
        var (action, now, here, stop, arrive) = walk;
        if (!use.Started)
            await SendWorldRecord(player, player.Id, InstanceProtocol.ActionStarted(player.Id, here.X, here.Y, box.Cell.X, box.Cell.Y,
                use.SkillId, use.Sequence, use.Flags, targetObjectId: use.TargetId),
                $"0x01ab player opens Smuggler's Cache 0x{box.Id:x} from ({here.X}, {here.Y}): reached at ({stop.X}, {stop.Y}) in {arrive - now:0.00} s",
                still: () => PlayerActionCurrent(player, action));
        if (arrive > now) await AreaDelay(player, arrive - now);
        try
        {
            if (player.Closed || player.LeavingArea || player.PlayerLife == 0 || !PlayerActionCurrent(player, action)
                || !PlayerWalk.InWalkUpRange(player.Walk.Position(AreaTime(player)), box.Cell, HeistCacheTables.BoxSize)) return true;
            await Open(player, box, state);
        }
        finally
        {
            await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null,
                still: () => PlayerActionCurrent(player, action));
        }
        return true;
    }

    const string HeistCoinId = "Metadata/Items/Heist/HeistCoin";
    const string RampartsAreaId = "2_8_1";
    const string RampartsCacheFlag = "RampartsSmugglersCacheOpened";
    const string UsedHeistCoinFlag = "UsedHeistCoin";

    /// <summary>Present the opened cache once when players finish their walks together, then drop retail Heist loot.</summary>
    public async Task<bool> Open(Player player, Box box, State? state = null)
    {
        state ??= For(player);
        List<(uint Id, WorldItemObject Ground, string Log)> placed;
        bool ramparts;
        await state.Gate.WaitAsync();
        try
        {
            if (box.Stage != "closed" || HasLivingGuards(player, box.GuardPack)
                || (box.GuardPack == 0 && GuardedCaches(player))) return false;
            box.Stage = "open";
            int opened = state.Boxes.Count(b => b.Stage == "open");
            Save(player, state);
            // The Heist module's instance runner handles The Dutiful Soldier.
            // Publish the first site under the same gate, even if its opener disconnects.
            if (opened == 1 && MapRunOf(player) is { Atlas: true }
                && player.Instance.KeptAreaStats?.GetValueOrDefault(Stat.MapHeistHuckSpawnsFromSmugglersCache) > 0)
                player.Instance.ContentState.TryAdd("HeistCache.First", $"{box.Cell.X},{box.Cell.Y},{box.Level}");
            placed = PlaceLoot(player, box, opened, out ramparts);
        }
        finally { state.Gate.Release(); }

        await PresentDrops(player, placed, HeistCacheTables.DropSeconds, ChestAnimations.ChestFountainIntervalSeconds, async () =>
        {
            // The icon's index in the type's component list (6 is InteractionAction: the client crashed with a
            // Buffer Underflow on the click).
            string path = ResolvePath(box);
            string parentPath = path == HeistCacheTables.RampartsPath
                ? HeistCacheTables.RampartsParentPath
                : HeistCacheTables.ParentPath;
            int miIdx = (QuestObjectTypes.Find(path) ?? QuestObjectTypes.Find(parentPath)
                ?? QuestObjectTypes.Find(HeistCacheTables.ParentPath))
                ?.Components.ToList().IndexOf("MinimapIcon") ?? -1;
            if (miIdx >= 0)
                await SendWorldRecord(player, box.Id, InstanceEntities.HideMinimapIcon(box.Id, (byte)miIdx), null);
            await ChestAnimations.Open(player, box.Id);
            bool foundCoin;
            lock (player.Character.LeagueQuestFlags)
                foundCoin = player.Character.LeagueQuestFlags.Contains(Quests.League.HeistFoundCoin);
            if (!foundCoin)
                await SetLeagueQuestFlags(player, [Quests.League.HeistFoundCoin]);
            if (ramparts) await SetQuestFlags(player, [RampartsCacheFlag]);
        });
        return true;
    }

    // Smuggler's Cache numbers live in world.db loot_constants (heist.cache.*); the literals are the logged fallbacks.
    static readonly LootConstant MarkersHighBase = new("heist.cache.markers.high.base", 120), MarkersHighPerLevel = new("heist.cache.markers.high.per_level", 10),
        MarkersHighMin = new("heist.cache.markers.high.random_min", 40), MarkersHighMax = new("heist.cache.markers.high.random_max", 140),
        MarkersLowBase = new("heist.cache.markers.low.base", 45), MarkersLowPerLevel = new("heist.cache.markers.low.per_level", 3),
        MarkersLowMin = new("heist.cache.markers.low.random_min", 15), MarkersLowMax = new("heist.cache.markers.low.random_max", 55),
        MarkersFirstCache = new("heist.cache.markers.first_cache_min", 120),
        ContractDoubleChance = new("heist.cache.contract_double_chance_pct", 50),
        BlueprintChance = new("heist.cache.blueprint_chance_pct.with_contracts", 15),
        RareChance = new("heist.cache.item_rare_chance_pct", 10), MagicChance = new("heist.cache.item_magic_chance_pct", 25);

    static List<(uint Id, WorldItemObject Ground, string Log)> PlaceLoot(Player player, Box box, int opened, out bool ramparts)
    {
        ramparts = false;
        if (Environment.GetEnvironmentVariable("Game_DROPS") == "0" || !GameEvents.AllowsLoot(player)) return [];
        var stats = player.Instance.AreaStats(() => AreaLeagueStats(player));
        if (stats.GetValueOrDefault(Stat.MapDisableHeistCoinContractBlueprintDrops) > 0) return [];

        var catalog = ItemsFor(player);
        var rolls = RollsFor(player);
        int level = Math.Clamp(box.Level > 0 ? box.Level : ServerLevels.AreaLevel(player.Layout.Id), 1, 100);
        bool isCampaign = !MapDevices.IsMapArea(player.Layout.Hash);
        bool hardMode = player.LeagueModule?.HardMode == true;
        var rng = new Random(HashCode.Combine(player.Seed, box.Cell.X, box.Cell.Y, level, 0x48434143));
        var drops = new List<ItemDrops.Drop>();

        // 1. Rogue's Markers (Metadata/Items/Heist/HeistCoin), scaled by area level.
        if (catalog.Find(HeistCoinId) is { Supported: true } coinType)
        {
            int count = level >= 68
                ? (int)MarkersHighBase.Value + (level - 68) * (int)MarkersHighPerLevel.Value + rng.Next((int)MarkersHighMin.Value, (int)MarkersHighMax.Value + 1)
                : (int)MarkersLowBase.Value + Math.Max(0, level - 45) * (int)MarkersLowPerLevel.Value + rng.Next((int)MarkersLowMin.Value, (int)MarkersLowMax.Value + 1);
            // First Smuggler's Cache opened in Acts 6-10 guarantees enough Rogue's Markers to introduce Rogue Harbour.
            if (isCampaign && !player.Character.HasQuestFlag(UsedHeistCoinFlag))
                count = Math.Max(count, (int)MarkersFirstCache.Value);
            int doublePct = stats.GetValueOrDefault(Stat.HeistCoinsFromWorldChestsDoublePct);
            if (doublePct > 0 && rng.Next(100) < doublePct) count *= 2;
            int perCache = isCampaign ? 0 : stats.GetValueOrDefault(Stat.MapHeistSmugglersCacheRogueMarkersForEachOpenedSmugglersCachePlusPctFinalFromAtlasPassive);
            int remaining = (int)Math.Clamp(count * Math.Max(0L, 100L + (long)perCache * opened) / 100, 0, int.MaxValue);
            while (remaining > 0)
            {
                ushort stack = (ushort)Math.Min(remaining, Math.Max(1, (int)coinType.MaxStack));
                drops.Add(new(ItemCatalog.Create(coinType) with { StackSize = stack }, coinType));
                remaining -= stack;
            }
        }

        // 2. Contracts and blueprints (DropLevel <= areaLevel, contracts L48-60+, blueprints L50+; the count is scaled by
        // Atlas map_heist_contract_item_drop_chance_+% and league rules).
        // Retail (poewiki 3.13.0): a cache always drops an ordinary contract, beside the quest contract if one can drop.
        // Estimated: caches appear from Act 6 (area level 45), below the lowest contract's drop level of 48. There
        // they drop the level-48 bases (Bunker, Underbelly) at the area's own level, with the jobs open at that level.
        double leagueScale = Math.Max(0, LeagueFor(player).Rules.ItemDropMultiplier);
        var contracts = new HeistContractDrops(catalog, level, isCampaign ? null : stats, belowFloor: true);
        // A league without item drops (multiplier 0) gets none here either, despite the floor of one below.
        if (contracts.Count > 0 && leagueScale > 0)
        {
            double contractScale = Math.Max(0, 100 + stats.GetValueOrDefault(Stat.MapHeistContractItemDropChancePlusPct)) / 100.0 * leagueScale;
            double expected = (rng.Next(100) < ContractDoubleChance.Value ? 2.0 : 1.0) * contractScale;
            // No fractional draw at scale 1, so the later rolls keep the same sequence as before the scale existed.
            // The scale only adds: a league or Atlas scale below 1 still leaves the one contract or blueprint every cache drops.
            int contractCount = Math.Max(1, (int)Math.Floor(expected)
                + (contractScale != 1.0 && rng.NextDouble() < expected - Math.Floor(expected) ? 1 : 0));
            // Retail (the user's observation): each contract a cache drops has a chance to be a blueprint instead, so
            // a blueprint takes a contract's place and is not an extra item. Estimated: the chance per contract.
            // Blueprints start at level 50; the chance scales with the Atlas blueprint stats and the league rules.
            var blueprints = level >= 50
                ? catalog.All.Where(t => t.Class == "HeistBlueprint" && t.Supported && t.DropLevel <= level).ToArray() : [];
            long increasedChance = isCampaign ? 0
                : (long)stats.GetValueOrDefault(Stat.MapHeistBlueprintDropChancePlusPct)
                    + stats.GetValueOrDefault(Stat.MapSmugglersCacheBlueprintDropChancePlusPct)
                    + (long)stats.GetValueOrDefault(Stat.MapHeistSmugglersCacheBlueprintChanceForEachOpenedSmugglersCachePlusPct) * opened;
            int chancePermyriad = (int)Math.Clamp(Math.Round(BlueprintChance.Value * (100.0 + increasedChance) * leagueScale), 0, 10_000);
            for (int i = 0; i < contractCount; i++)
            {
                if (blueprints.Length > 0 && RandomRolls.Chance(chancePermyriad, 10_000, rng))
                {
                    var bpType = blueprints[rng.Next(blueprints.Length)];
                    bool fullyRevealed = !isCampaign
                        && RandomRolls.Chance(stats.GetValueOrDefault(Stat.MapBlueprintDropRevealedChancePct), 100, rng);
                    if (HeistBlueprintRolls.Drop(bpType, level, hardMode, rng, fullyRevealed) is { } bpItem)
                    {
                        bpItem = RollHeistItemRarity(bpItem, rolls, rng);
                        if (!isCampaign && RandomRolls.Chance(stats.GetValueOrDefault(
                            Stat.MapBlueprintsDropWithAdditionalSpecialImplicitPctChance), 100, rng))
                            bpItem = WithBlueprintRewardImplicit(bpItem, catalog.Mods, rng);
                        drops.Add(new(bpItem, bpType));
                        continue;
                    }
                }
                if (contracts.Roll(rng) is { } drop)
                    drops.Add(drop with { Item = RollHeistItemRarity(drop.Item, rolls, rng) });
            }
        }

        ramparts = isCampaign && player.Layout.Id == RampartsAreaId && !player.Character.HasQuestFlag(RampartsCacheFlag);

        GameEvents.RunChestDrops(player, "heist_cache", ResolvePath(box), drops);
        var placed = new List<(uint Id, WorldItemObject Ground, string Log)>();
        foreach (var drop in ItemDrops.Stacked(drops))
        {
            var at = player.Layout.Near((box.Cell.X + rng.Next(-4, 5), box.Cell.Y + rng.Next(-4, 5)));
            var ground = new WorldItemObject(at.X, at.Y, drop.Item);
            uint id = player.Instance.Ground.Add(ground, player, shared: drop.Type.Quest is null);
            string name = ItemsFor(player).ByHash(ground.Item.TypeHash)?.Name ?? drop.Type.Name;
            placed.Add((id, ground, $"Smuggler's Cache drops {name}"));
        }
        return placed;
    }

    static Item RollHeistItemRarity(Item item, ItemRolls rolls, Random rng)
    {
        int roll = rng.Next(100);
        double rare = RareChance.Value;
        if (roll < rare) return rolls.Roll(item, ItemRarity.Rare, rng) with { Identified = false };
        if (roll < rare + MagicChance.Value) return rolls.Roll(item, ItemRarity.Magic, rng) with { Identified = false };
        return item;
    }

    static readonly string[] BlueprintRewardImplicits =
    [
        "HeistBlueprintRewardAlwaysUnique", "HeistBlueprintRewardAlwaysExperimented",
        "HeistBlueprintRewardAlwaysEnchanted", "HeistBlueprintRewardAlwaysCurrencyScarab",
        "HeistBlueprintRewardAlwaysTrinket",
    ];

    static Item WithBlueprintRewardImplicit(Item item, ModCatalog mods, Random rng)
    {
        var pool = BlueprintRewardImplicits.Select(mods.ById).OfType<ModCatalog.Mod>().ToArray();
        return pool.Length == 0 ? item : item with { Mods = [.. item.Mods, pool[rng.Next(pool.Length)].Roll(ModSection.Implicit, rng)] };
    }
}
