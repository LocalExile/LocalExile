using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Data.Terrain.Generation;
using static Game;
using static Program;

/// <summary>
/// The two unique maps built as a chain of floors whose way on opens only once the floor is clear (poewiki):
/// <list type="bullet">
/// <item><b>The Coward's Trial</b> (<c>MapWorldsCursedCryptUnique</c>): four floors after the entrance, each fought as waves
/// of undead at the room's own spawner objects (<c>Metadata/Monsters/Skeletons/CowardsTrial/*Spawner*</c>), plus one wave of
/// each kind the map's <c>map_cowards_trial_extra_*</c> stats switch on. A wave grows by one monster each time, with a few
/// magic and rare ones, and the floor's last wave brings a rare Necromancer (our sizes). The Infector of Dreams
/// stands in the last room; its kill completes the map as before.</item>
/// <item><b>Oba's Cursed Trove</b> (<c>MapWorldsTortureChamberUnique</c>): five rooms of monsters before the treasure room;
/// "Area becomes fatal after some time" runs Oba's 9-minute timer (6 in a party) with his lines, then his countdown and
/// the kill. Clearing the fifth room stops it and completes the map (it has no boss).</item>
/// </list>
/// The floors come from the area's forward local transitions in X order: a floor ends halfway between its exit and the
/// next floor's arrival (both maps lay their floors out left to right). Spiders do not hold Oba's rooms shut (poewiki).
/// Not modelled: the stairs' and doors' own animations. The area level's +1 a floor is
/// modelled for both unique maps: the Coward's Trial's waves and its boss use FloorLevel, Oba's rooms use LevelAt.
/// </summary>
public static class UniqueMapFloors
{
    public const string CowardsTrial = "MapWorldsCursedCryptUnique", ObasTrove = "MapWorldsTortureChamberUnique";

    // BackendErrors rows + 1 (S->C 0x18 ids).
    const ushort ObaPlayerJoined = 154, ObaDoorUnlocked = 155, ObaBeginDeathCount = 156, ObaFinalCountdown = 157,
        ObaKillPlayer = 158, Oba75 = 159, Oba50 = 160, Oba25 = 161, CowardsNextWave = 162, CowardsRoomClear = 163,
        CowardsLevelClear = 164, ObaCompleted = 277;

    const ushort ObaDoomedBuffRow = 270; // BuffDefinitions: oba_death_buff, "Doomed"
    const int WavesPerFloor = 6;
    const double WaveSeconds = 40, ObaSoloSeconds = 540, ObaPartySeconds = 360;
    const string SpawnerPrefix = "Metadata/Monsters/Skeletons/CowardsTrial/", SpawnerObject = "Metadata/Terrain/EndGame/MapCowardsTrial/Objects/Spawner";
    const string Necromancer = "Metadata/Monsters/Necromancer/Necromancer";

    internal const string TrialBoss = "Metadata/Monsters/Necromancer/NecromancerUniqueMapBoss";
    const string TrialSpawner = SpawnerPrefix + "CowardsTrialBossSpawner";

    internal static PlacedTileObject? BossPoint(IReadOnlyList<PlacedTileObject>? objects) =>
        objects?.FirstOrDefault(o => o.Type == TrialSpawner);

    static string M(string name) => SpawnerPrefix + name;
    static readonly string[] Basic = [M("SkeletonMeleeCowardsTrial"), M("SkeletonBowCowardsTrial"), M("SkeletonCasterColdCowardsTrial"),
        M("SkeletonCasterFireCowardsTrial"), M("SkeletonCasterLightningCowardsTrial"), M("ZombieCowardsTrial")];
    // The floors' own themes: Oriath, the Crypt, the Vaal and the Abyss (poewiki's tilesets).
    static readonly string[][] Themes =
    [
        [M("SkeletonSoldierSwordShield"), M("SkeletonSoldierRangedBarrage"), M("SkeletonSoldierRangedTornadoShot"), M("BlackguardZombieCowardsTrial")],
        [M("SkeletonMeleeKnightElementalMaulCowardsTrial"), M("SkeletonMeleeKnightElementalSwordCowardsTrial"), "Metadata/Monsters/LeagueBetrayal/BetrayalSkeletonMeleeCowardsTrial"],
        [M("ProtoVaalWarriorCowardsTrial"), M("ProtoVaalWarriorEliteCowardsTrial"), M("ProtoVaalLithomancerCowardsTrial_"), M("VaalWraithCowardsTrial")],
        [M("BoneStalkerAbyssCowardsTrial"), M("SkeletonMeleeBlackAbyssCowardsTrial")],
    ];
    static readonly (uint Stat, string[] Varieties)[] Extras =
    [
        (Stat.MapCowardsTrialExtraGhosts, [M("GhostPirateBladeVortexCowardsTrial"), M("GhostPirateFlickerStrikeCowardsTrial"), M("GhostPirateBowCowardsTrial")]),
        (Stat.MapCowardsTrialExtraOriathCitizens, [M("OriathanCitizenZombieMaleCowardsTrial_"), M("OriathanCitizenZombieMale2CowardsTrial"),
            M("OriathanCitizenZombieFemaleCowardsTrial"), M("OriathanCitizenZombieFemale2CowardsTrial"), M("OriathanCitizenZombieMaleFastCowardsTrial")]),
        (Stat.MapCowardsTrialExtraPhantasms, [M("PhantasmCowardsTrial"), M("BetrayalPhantasmCowardsTrial")]),
        (Stat.MapCowardsTrialExtraRagingSpirits, [M("GhostflameRagingSpiritCowardsTrial")]),
        (Stat.MapCowardsTrialExtraRhoas, [M("BoneRhoaSkeletonCowardsTrial")]),
        (Stat.MapCowardsTrialExtraSkeletonCannons, [M("SkeletonCannonCowardsTrial")]),
        (Stat.MapCowardsTrialExtraZombies, [M("ZombieMoldyPoisonCowardsTrial"), M("ZombieTarCowardsTrial")]),
    ];

    sealed class Floor(int index, double from, double to, uint? exitId, AreaTransitionObject? exit)
    {
        public readonly int Index = index;
        public readonly double From = from, To = to;
        public readonly uint? ExitId = exitId;
        public readonly AreaTransitionObject? Exit = exit;
        public bool Started, Cleared;
        public List<string[]> Waves = [];
        public int NextWave;
        public double NextWaveAt;
        public readonly HashSet<uint> Spawned = [];
        public bool Contains(double x) => x >= From && x < To;
    }

    sealed class Run
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public Floor[] Floors = [];
        // The floors' bounds for LevelAt, which is asked before the first tick lays Floors out.
        public Floor[]? Bounds;
        public bool Done;
        // Oba's timer.
        public double TimerStart = -1, TimerLength;
        public int TimerStage, Countdown = 10;
        public double NextCountdownAt;
        public readonly HashSet<Player> Greeted = [];
    }

    static readonly RuleTable<InstanceState, Run> Runs = new();
    static string ClearedFlag(int floor) => Quests.InstanceFlag($"UniqueMapFloors.Cleared{floor}");
    static string CowardWaveKey(int floor) => $"UniqueMapFloors.Wave{floor}";
    const string ObaTimerKey = "UniqueMapFloors.ObaTimer";
    static readonly string DoneFlag = Quests.InstanceFlag("UniqueMapFloors.Done");

    public static bool Handles(string areaId) => areaId is CowardsTrial or ObasTrove;

    // The floors' ways on: the area's local transitions that carry a player forward, in X order.
    static List<(uint Id, AreaTransitionObject Transition)> ForwardExits(Player player) =>
        [.. player.Layout.AreaTransitions
            .Where(t => t.Transition.DestinationHash16 == player.Layout.Hash && t.Transition.TeleportTo is { } to
                && to.X - t.Transition.GridX > 100)
            .OrderBy(t => t.Transition.GridX)];

    static Floor[] FloorsOf(Player player)
    {
        var forward = ForwardExits(player);
        var floors = new List<Floor>();
        double from = 0;
        for (int i = 0; i < forward.Count; i++)
        {
            var (id, exit) = forward[i];
            double to = (exit.GridX + exit.TeleportTo!.Value.X) / 2.0;
            floors.Add(new Floor(i, from, to, id, exit));
            from = to;
        }
        floors.Add(new Floor(forward.Count, from, double.MaxValue, null, null));
        return [.. floors];
    }

    /// <summary>Whether a floor's way on stands: shown once the floor is clear; null for any other transition. Read from
    /// the layout and the instance's cleared flags, not the tick's run, so the area entry never shows a locked way on
    /// (before the first tick, or after a module reload).</summary>
    public static bool? GateShown(Player player, uint id)
    {
        if (!Handles(player.Layout.Id) || player.Instance is null) return null;
        int floor = ForwardExits(player).FindIndex(e => e.Id == id);
        // The entrance (floor 0) holds no monsters: its way on stands from the start.
        return floor < 0 ? null : floor == 0 || player.Instance.HasState(ClearedFlag(floor));
    }

    public static async Task Tick(Player player)
    {
        if (!Handles(player.Layout.Id) || !CurrentGameWork || !player.Connection.PlayerSent || player.Closed
            || player.LeavingArea || player.Paused || MapRunOf(player) is null) return;
        var run = Runs.GetValue(player.Instance, _ => new Run());
        await run.Gate.WaitAsync();
        try
        {
            // Under the gate: in a party, only the first tick lays the floors out.
            if (run.Floors.Length == 0)
            {
                run.Floors = FloorsOf(player);
                // The entrance holds no monsters: its way on stands from the start. A floor cleared before a module
                // reload stays clear (kept on the instance).
                run.Floors[0].Cleared = true;
                foreach (var floor in run.Floors) floor.Cleared |= player.Instance.HasState(ClearedFlag(floor.Index));
                run.Done = player.Instance.HasState(DoneFlag);
                RestoreObaTimer(player, run);
                Console.WriteLine($"[gateway] {player.Layout.Id}: {run.Floors.Length} floor(s) at " +
                    string.Join(", ", run.Floors.Select(f => $"{f.From:0}-{(f.To == double.MaxValue ? "end" : f.To.ToString("0"))}")));
                await RefreshGates(player);
            }
            if (player.Layout.Id == ObasTrove && IsMonsterRunner(player)) await PlaceObaTreasure(player, run);
            double now = AreaTime(player);
            if (player.Layout.Id == ObasTrove) await ObaTimer(player, run, now);
            if (!IsMonsterRunner(player)) return;
            var players = CampaignBossHelpers.ActivePlayers(player);
            bool changed = false;
            foreach (var floor in run.Floors)
            {
                // The Coward's Trial's last room is fought too (its Arena4 spawners); Oba's treasure room holds no monsters.
                if (floor.Cleared || floor.Exit is null && player.Layout.Id != CowardsTrial) continue;
                bool occupied = players.Any(p => floor.Contains(p.Walk.Position(now).X));
                if (!floor.Started)
                {
                    if (!occupied) continue;
                    floor.Started = true;
                    if (player.Layout.Id == CowardsTrial)
                    {
                        floor.Waves = CowardWaves(player, floor);
                        if (player.Instance.ContentState.TryGetValue(CowardWaveKey(floor.Index), out var savedWave)
                            && int.TryParse(savedWave, out int nextWave) && nextWave > 0)
                            floor.NextWave = Math.Min(nextWave, floor.Waves.Count);
                    }
                    floor.NextWaveAt = now;
                }
                if (floor.NextWave < floor.Waves.Count && (now >= floor.NextWaveAt || Living(player, floor, now, onlySpawned: true) <= 3))
                {
                    await SpawnWave(player, floor, now);
                    continue;
                }
                if (floor.NextWave < floor.Waves.Count) continue;
                // Also runs when resuming a saved final wave. Never clear the room before the boss is admitted.
                if (floor.Exit is null && !player.Instance.HasState(TrialBossSpawned)
                    && BossPoint(player.Layout.Level?.RoomObjects) is { } spot)
                {
                    await SpawnTrialBoss(player, floor, spot);
                    continue;
                }
                if (Living(player, floor, now, onlySpawned: false) > 0) continue;
                floor.Cleared = changed = true;
                player.Instance.SetState(ClearedFlag(floor.Index));
                Console.WriteLine($"[gateway] {player.Layout.Id}: floor {floor.Index} cleared");
                bool last = run.Floors.All(f => f.Cleared);
                if (player.Layout.Id == CowardsTrial)
                    await Tell(player, last ? CowardsLevelClear : CowardsRoomClear);
                else if (floor.Index == run.Floors.Length - 2)
                {
                    run.Done = true;
                    player.Instance.SetState(DoneFlag);
                    // Taken now: the player ticking may leave the trove during the sends below.
                    var doomed = CampaignBossHelpers.ActivePlayers(player);
                    try
                    {
                        await Tell(player, ObaCompleted);
                        await CompleteMap(player, "Oba's fifth room");
                    }
                    finally
                    {
                        foreach (var p in doomed.Union(CampaignBossHelpers.ActivePlayers(player)))
                            await Isolated("Doomed removal", () => RemoveTimedPlayerDebuff(p, ObaDoomedBuffRow));
                    }
                }
                else await Tell(player, ObaDoorUnlocked);
            }
            if (changed) await RefreshGates(player);
        }
        finally { run.Gate.Release(); }
    }

    const string ObaTreasureKey = "UniqueMapFloors.ObaTreasure";

    // Oba's treasure room (poewiki): two rare Ornate Strongboxes on the room's own spots and his three unique boxes on
    // the room's ObaChest1-3 points (falling back to between the Ornate boxes if absent). The Ornate boxes roll their
    // mods at area level +5; contents and guards are area level. Once per instance, kept in its content state.
    static async Task PlaceObaTreasure(Player player, Run run)
    {
        if (player.Instance.ContentState.ContainsKey(ObaTreasureKey) || run.Floors.Length == 0) return;
        player.Instance.ContentState[ObaTreasureKey] = "1";
        var room = run.Floors[^1];
        var ornate = (player.Layout.Level?.RoomObjects ?? [])
            .Where(o => o.Type == "Metadata/Chests/StrongBoxes/Ornate" && room.Contains(o.X)).Select(o => (o.X, o.Y)).ToList();
        var named = new Dictionary<string, (int X, int Y)>(StringComparer.OrdinalIgnoreCase);
        if (player.Layout.Level is { } levelData)
            foreach (var r in levelData.Records.SelectMany(record => record.Rooms))
                foreach (var point in r.Room.Points)
                    if (point.Name is "ObaChest1" or "ObaChest2" or "ObaChest3")
                    {
                        var (px, py, _) = AreaObjects.Place(r, point.X, point.Y, point.Angle);
                        if (room.Contains(px)) named[point.Name] = (px, py);
                    }
        if (ornate.Count == 0 && named.Count == 0) return;
        var mods = MapModsOf(player) ?? MapMods.None;
        int level = Math.Clamp((MapRunOf(player)?.Area.Level ?? 68) + 5, 1, 100);
        var requests = ornate.Select(at => new MapStrongboxes.SpawnRequest(at.X, at.Y, null, level, mods)
            { TypeId = "Metadata/Chests/StrongBoxes/Ornate", Rarity = 2 }).ToList();
        string[] uniques = ["ObaChest1", "ObaChest2", "ObaChest3"];
        ((int X, int Y) from, (int X, int Y) to) = ornate.Count > 0 ? (ornate.MinBy(o => o.X), ornate.MaxBy(o => o.X)) : ((0, 0), (0, 0));
        for (int i = 0; i < uniques.Length; i++)
        {
            (int X, int Y) at;
            if (named.TryGetValue(uniques[i], out var exact))
                at = exact;
            else if (ornate.Count > 0)
            {
                double t = (i + 1) / 4.0;
                at = player.Layout.Near(((int)Math.Round(from.X + (to.X - from.X) * t), (int)Math.Round(from.Y + (to.Y - from.Y) * t) - 25));
            }
            else continue;
            requests.Add(new MapStrongboxes.SpawnRequest(at.X, at.Y, null, level, mods) { Unique = uniques[i] });
        }
        int placed = await MapStrongboxes.SpawnAt(player, requests, new Random(unchecked((int)player.Seed)));
        Console.WriteLine($"[gateway] {ObasTrove}: treasure room: {placed} strongbox(es) at level {level}");
    }

    static async Task RefreshGates(Player runner)
    {
        foreach (var p in CampaignBossHelpers.ActivePlayers(runner))
            await Isolated("Floor gate update", () => UpdateShownTransitions(p, "unique map floor cleared"));
    }

    // The floor's hostile monsters still standing (or not yet created on a client), spiders aside in Oba's rooms.
    static int Living(Player player, Floor floor, double now, bool onlySpawned)
    {
        bool Counts(MonsterCatalog.Variety? v) => !(player.Layout.Id == ObasTrove && v?.Id.Contains("Spider", StringComparison.Ordinal) == true);
        int n = 0;
        foreach (var (id, m) in player.Area.Monsters.Concat(player.Area.DormantRoster).ToArray())
        {
            if (!m.Hostile || m.Dead || m.Life == 0 || !Counts(m.Variety)) continue;
            if (onlySpawned ? floor.Spawned.Contains(id) : floor.Contains(m.Walk.Position(now).X)) n++;
        }
        if (onlySpawned) return n;
        foreach (var h in HeldBackLocked(player).ToArray())
            if (h.Hostile && floor.Contains(h.X) && Counts(Monsters.Find(h.Variety.ToString()))) n++;
        return n;
    }

    static List<string[]> CowardWaves(Player player, Floor floor)
    {
        var theme = Themes[Math.Clamp(floor.Index - 1, 0, Themes.Length - 1)];
        var waves = new List<string[]>();
        for (int w = 0; w < WavesPerFloor; w++) waves.Add([.. Basic, .. theme]);
        var mods = MapModsOf(player);
        var rng = new Random(unchecked((int)player.Seed ^ (floor.Index * 0x45d9f3b)));
        foreach (var (stat, varieties) in Extras)
            if (mods?.Get(stat) > 0) waves.Insert(rng.Next(1, waves.Count + 1), varieties);
        return waves;
    }

    static readonly string TrialBossSpawned = Quests.InstanceFlag("cowards-trial:boss-spawned");

    static byte FloorLevel(Player player, Floor floor) =>
        (byte)Math.Clamp((MapRunOf(player)?.Area.Level ?? 68) + Math.Max(0, floor.Index - 1), 1, 100);

    /// <summary>The level a monster placed at x plays at: Oba's trove raises it one per room after the first
    /// (poewiki), every other area keeps the given level.</summary>
    public static byte LevelAt(Player player, byte level, double x)
    {
        if (player.Layout.Id != ObasTrove) return level;
        // Asked for every spawn: the bounds are worked out once an instance.
        var run = Runs.GetValue(player.Instance, _ => new Run());
        var floor = (run.Bounds ??= FloorsOf(player)).FirstOrDefault(f => f.Contains(x));
        return floor is null ? level : (byte)Math.Clamp(level + Math.Max(0, floor.Index - 1), 1, 100);
    }

    static async Task SpawnTrialBoss(Player player, Floor floor, PlacedTileObject spot)
    {
        var instance = player.Instance;
        if (Monsters.Find(TrialBoss) is not { Supported: true } boss) return;
        byte level = FloorLevel(player, floor);
        await SpawnMonster(player, boss, level, MonsterRarity.Unique, spot.X, spot.Y, rotation: spot.Rotation,
            ownedCurrent: () => ReferenceEquals(player.Instance, instance) && !player.Closed && !player.LeavingArea,
            owned: (id, _) =>
            {
                floor.Spawned.Add(id);
                instance.SetState(TrialBossSpawned);
            });
    }

    static async Task SpawnWave(Player player, Floor floor, double now)
    {
        int w = floor.NextWave++;
        player.Instance.ContentState[CowardWaveKey(floor.Index)] = floor.NextWave.ToString();
        floor.NextWaveAt = now + WaveSeconds;
        var pool = floor.Waves[w].Select(id => Monsters.Find(id)).OfType<MonsterCatalog.Variety>().Where(v => v.Supported).ToArray();
        var spots = (player.Layout.Level?.RoomObjects ?? [])
            .Where(o => o.Type != TrialSpawner && floor.Contains(o.X)
                && (o.Type.StartsWith(SpawnerPrefix, StringComparison.Ordinal) || o.Type == SpawnerObject))
            .Select(o => (o.X, o.Y)).Distinct().ToArray();
        if (spots.Length == 0 && floor.Exit is { } exit) spots = [(exit.GridX, exit.GridY)];
        if (pool.Length == 0 || spots.Length == 0) return;
        await Tell(player, CowardsNextWave);
        var rng = Random.Shared;
        byte level = FloorLevel(player, floor);
        // Our sizes (no retail count is known): 5 monsters and one more each wave, a few magic and rare ones, and the floor's
        // rare Necromancer with its last wave. Eight to 24 a wave and a Necromancer each felt far too many (live 2026-12-06).
        int count = 5 + w;
        double rareChance = Math.Min(0.10, 0.02 * w), magicChance = 0.15;
        int spawned = 0;
        for (int i = 0; i < count; i++)
        {
            var variety = pool[rng.Next(pool.Length)];
            double roll = rng.NextDouble();
            var rarity = roll < rareChance ? MonsterRarity.Rare : roll < rareChance + magicChance ? MonsterRarity.Magic : MonsterRarity.Normal;
            if (await SpawnAt(player, floor, variety, level, rarity, spots[rng.Next(spots.Length)])) spawned++;
        }
        bool last = floor.NextWave == floor.Waves.Count;
        if (last && Monsters.Find(Necromancer) is { Supported: true } necro)
            await SpawnAt(player, floor, necro, level, MonsterRarity.Rare, spots[rng.Next(spots.Length)]);
        Console.WriteLine($"[gateway] {player.Layout.Id}: floor {floor.Index} wave {w + 1}/{floor.Waves.Count}: {spawned} monster(s)"
            + (last ? " and a Necromancer" : ""));
    }

    static async Task<bool> SpawnAt(Player player, Floor floor, MonsterCatalog.Variety variety, byte level, MonsterRarity rarity, (int X, int Y) spot)
    {
        var at = (X: spot.X + Random.Shared.Next(-3, 4), Y: spot.Y + Random.Shared.Next(-3, 4));
        if (!player.Layout.WalkableFor(at.X, at.Y, 1)) at = player.Layout.Near(spot);
        var instance = player.Instance;
        uint id = await SpawnEncounterMonster(player, variety, level, rarity, at.X, at.Y, MonsterModSet.None,
            () => ReferenceEquals(player.Instance, instance) && !player.Closed && !player.LeavingArea,
            spawnId => floor.Spawned.Add(spawnId));
        if (id != 0)
        {
            floor.Spawned.Add(id);
            if (player.Area.Monsters.TryGetValue(id, out var m)) m.Aggro = true;
        }
        return id != 0;
    }

    // A 4-part save holds no next step time: a countdown already begun takes its next step at once.
    static void RestoreObaTimer(Player player, Run run)
    {
        if (player.Layout.Id != ObasTrove || !player.Instance.ContentState.TryGetValue(ObaTimerKey, out var saved)) return;
        var parts = saved.Split(',');
        if (parts.Length >= 4
            && double.TryParse(parts[0], System.Globalization.CultureInfo.InvariantCulture, out double start)
            && double.TryParse(parts[1], System.Globalization.CultureInfo.InvariantCulture, out double len)
            && int.TryParse(parts[2], out int stage)
            && int.TryParse(parts[3], out int countdown))
        {
            run.TimerStart = start;
            run.TimerLength = len;
            run.TimerStage = stage;
            run.Countdown = countdown;
        }
        if (parts.Length >= 5
            && double.TryParse(parts[4], System.Globalization.CultureInfo.InvariantCulture, out double next))
            run.NextCountdownAt = next;
    }

    static void SaveObaTimer(Player player, Run run) =>
        player.Instance.ContentState[ObaTimerKey] = string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"{run.TimerStart:R},{run.TimerLength:R},{run.TimerStage},{run.Countdown},{run.NextCountdownAt:R}");

    // Oba's "Area becomes fatal after some time": 9 minutes alone, 6 in a party, his lines at each quarter, then his count.
    static async Task ObaTimer(Player player, Run run, double now)
    {
        if (MapModsOf(player)?.Get(Stat.DisplayMapHasOxygen) is not > 0) return;
        var players = CampaignBossHelpers.ActivePlayers(player);
        foreach (var p in players)
            if (run.Greeted.Add(p) && !run.Done) await Isolated("Oba greeting", () => TellOne(p, ObaPlayerJoined));
        if (run.Done || !IsMonsterRunner(player)) return;
        bool timerChanged = false;
        if (run.TimerStart < 0)
        {
            run.TimerStart = now;
            run.TimerLength = players.Length > 1 ? ObaPartySeconds : ObaSoloSeconds;
            timerChanged = true;
        }
        else if (players.Length > 1 && run.TimerLength > ObaPartySeconds)
        {
            run.TimerLength = ObaPartySeconds;
            timerChanged = true;
        }
        double elapsed = now - run.TimerStart;
        ushort[] lines = [Oba75, Oba50, Oba25, ObaBeginDeathCount];
        while (run.TimerStage < lines.Length && elapsed >= run.TimerLength * (run.TimerStage + 1) / 4)
        {
            await Tell(player, lines[run.TimerStage++]);
            timerChanged = true;
            if (run.TimerStage == lines.Length) run.NextCountdownAt = now + 1;
        }
        if (timerChanged) SaveObaTimer(player, run);
        if (run.TimerStage < lines.Length || now < run.NextCountdownAt) return;
        run.NextCountdownAt = now + 1;
        if (--run.Countdown > 0)
        {
            // Doomed until the countdown ends: the seconds are multiplied by the player's effect-time rate, which
            // ApplyPlayerDebuff divides them by, so that rate does not shorten it. Each count waits for a tick a second
            // after the last, so the skull can still go out a fraction of a second before the kill. An immune player
            // is not killed (below) and gets none; ApplyPlayerDebuff refuses one in the Grace Period.
            foreach (var p in players)
                if (p.PlayerLife > 0 && !p.Closed && !p.LeavingArea && !p.Paused && !p.Immune
                    && !HasPlayerDebuff(p, ObaDoomedBuffRow))
                    await Isolated("Doomed apply", () => AddPlayerDebuff(p, ObaDoomedBuffRow, 0,
                        new Dictionary<uint, int>(),
                        run.Countdown * RecipientEffectTime.Rate(2, PlayerStatValues(p).GetValueOrDefault), true));
            SaveObaTimer(player, run);
            await Tell(player, ObaFinalCountdown, run.Countdown.ToString());
            return;
        }
        // Oba's kill is for whoever is still in the trove, every second until it is cleared (re-entering kills again).
        if (run.Countdown == 0)
        {
            SaveObaTimer(player, run);
            await Tell(player, ObaKillPlayer);
        }
        run.Countdown = 0;
        foreach (var p in players)
        {
            // One in the Grace Period is left until it ends, as by the areas' other hazards.
            if (p.PlayerLife == 0 || p.Closed || p.LeavingArea || p.Paused || p.Immune || InGracePeriod(p)) continue;
            p.PlayerLife = 0;
            p.EnergyShield.Empty();
            // The life is already 0, so no later tick retries this player: a failed send must not skip the death.
            await Isolated("Oba kill send",
                () => SendWorldRecord(p, p.Id, PlayerLifeUpdate(p), "player life 0 (Oba's corruption)"));
            await Isolated("Oba shield send", () => SendPlayerEnergyShield(p));
            await Isolated("Oba kill",
                () => PlayerDied(p, "consumed by Oba's corruption", cause: DeathCause.ObaCorruption));
        }
    }

    static async Task Tell(Player runner, ushort id, string? arg = null)
    {
        foreach (var p in CampaignBossHelpers.ActivePlayers(runner))
            await Isolated("Floor message", () => TellOne(p, id, arg));
    }

    // One player's failed send must not cost the other players theirs. Only the module's unload stops the loop: any
    // other cancellation is that player's failure.
    static async Task Isolated(string what, Func<Task> act)
    {
        try { await act(); }
        catch (Exception ex) when (ex is not OperationCanceledException
            || !(CombatLifetime?.Stopping ?? default).IsCancellationRequested)
            { Console.WriteLine($"[gateway] {what} failed: {ex.Message}"); }
    }

    static Task TellOne(Player player, ushort id, string? arg = null) =>
        Send(player, InstanceProtocol.GameMessage(InstanceProtocol.GameMessageSource.BackendError, id,
            stringArgs: arg is null ? null : [arg]), $"0x0018 {player.Layout.Id} message {id}{(arg is null ? "" : " " + arg)}");

    static Task CompleteMap(Player player, string objective) => GameEvents.RunMapObjectiveCompleted(player, objective);
}
