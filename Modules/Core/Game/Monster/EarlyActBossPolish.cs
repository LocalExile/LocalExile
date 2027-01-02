using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Data.Terrain.Generation;
using static CampaignBossHelpers;
using static Game;
using static Program;

/// <summary>
/// Acts 1–2 Boss &amp; Bandit Camp encounter polish:
/// <list type="bullet">
/// <item><b>Hillock (<c>1_1_1</c>)</b>: Phase 2 sword-pull zombie summons, plus Level 7+ retail-rare (~2%) Uber Hillock
/// upgrade path (<c>ZombieBossHillockSpecialEvent_</c>, fast zombie summons, <c>a1q1</c> quest flag/exit parity, and
/// guaranteed 6-linked White-socket <c>Oni-Goroshi</c> drop).</item>
/// <item><b>The Weaver (<c>1_2_10</c>)</b>: Ceiling retreat at 66% / 33% HP (untargetable/hidden) with spider add waves
/// from cached <c>CeilingSpawners</c>, returning on wave clear or safety timer.</item>
/// <item><b>Captain Fairgraves (<c>1_1_9</c>)</b>: Pirate crew add wave summons when engaged and at 68% / 35% HP.</item>
/// <item><b>Merveil (<c>1_1_11_2</c>)</b>: Augments existing P1/P2 Merveil with <c>SeaWitchSpawn</c> /
/// <c>SeaWitchSpawnExploding</c> add waves without disturbing <c>Act1.cs</c> or <c>BossMoves</c>.</item>
/// <item><b>Act 2 Bandit Camps (<c>1_2_4</c> Kraityn, <c>1_2_9</c> Alira, <c>1_2_12</c> Oak)</b>: Locks verified
/// <c>Metadata/QuestObjects/BanditDoor</c> (state 2 = closed, state 1 = open) during combat and triggers cached camp
/// tent/cauldron reinforcement spawners, unlocking cleanly on kill/wipe/leave.</item>
/// </list>
/// </summary>
public static class EarlyActBossPolish
{
    public const string Strand = "1_1_1";
    // Kept for mod compatibility: these were public before the Brutus extras moved to his kit.
    public const string UpperPrison = "1_1_7_2";
    public const string Brutus = "Metadata/Monsters/Brute/BossBrute";
    public const string ShipGraveyard = "1_1_9";
    public const string CavernOfAnger = "1_1_11_2";
    public const string BrokenBridge = "1_2_4";
    public const string WesternForest = "1_2_9";
    public const string WeaversChambers = "1_2_10";
    public const string Wetlands = "1_2_12";
    public static readonly string[] Areas =
        [Strand, ShipGraveyard, CavernOfAnger, BrokenBridge, WesternForest, WeaversChambers, Wetlands];

    public const string HillockNormal = "Metadata/Monsters/ZombieBoss/ZombieBossHillockNormal";
    public const string HillockUber = "Metadata/Monsters/ZombieBoss/ZombieBossHillockSpecialEvent_";
    // Kept for mod compatibility: unused since only Uber Hillock summons phase-two adds.
    public const string StrandZombie = "Metadata/Monsters/ZombieDismember/ZombieDrownedStrand1";
    public const string UberHillockAdd = "Metadata/Monsters/Zombies/ZombieMinionHillockSpecialFast";

    public const string Weaver = "Metadata/Monsters/Spiders/SpiderBossWeaver";
    public const string WeaverSpiderExplode = "Metadata/Monsters/Spiders/SpiderClimbDownExplodeWeaver";
    public const string WeaverSpiderSmall = "Metadata/Monsters/Spiders/SpiderSmall";

    public const string Fairgraves = "Metadata/Monsters/Skeletons/SkeletonBossFairgraves";
    public const string PirateMinion = "Metadata/Monsters/GhostPirates/GhostPirateBlackMinion";
    public const string PirateChampion = "Metadata/Monsters/GhostPirates/GhostPirateChampion";

    public const string MerveilP1 = "Metadata/Monsters/seawitchillusion/BossMerveil";
    public const string MerveilP2 = "Metadata/Monsters/Seawitch/BossMerveil2";
    public const string MerveilSpawn = "Metadata/Monsters/Seawitch/SeaWitchSpawn";
    public const string MerveilExploding = "Metadata/Monsters/Seawitch/SeaWitchSpawnExploding";

    const string ArenaGateModel = "Metadata/Terrain/Doodads/Forest/BanditCamp/arenagate.ao";
    // Verified in client.db object_types and game-files.zip (.arm + .ot: state 1 = open, state 2 = closed).
    const string BanditDoorType = "Metadata/QuestObjects/BanditDoor";
    const byte BanditDoorLockedState = 2, BanditDoorUnlockedState = 1;
    const ushort HerEmbraceBuffRow = 979; // her_embrace_unique
    const int UberHillockOneInN = 50;     // ~2% per fresh Strand instance at character level >= 7

    static readonly IReadOnlyDictionary<uint, int> UberHillockStats = new Dictionary<uint, int>
    {
        [Stat.MonsterHasOniGoroshi] = 1,
        [Stat.AttackSpeedPlusPct] = 35,
        [Stat.BaseMovementVelocityPlusPct] = 30,
    };

    static readonly RuleTable<InstanceState, AreaEncounter> Encounters = new();

    static AreaEncounter EncounterFor(Player player) =>
        Encounters.GetValue(player.Instance, _ => new AreaEncounter(player.Area, player.Layout.Id, player.Seed));

    internal static float FaceKraitynGate(Player player, int x, int y, float fallback) =>
        EncounterFor(player).FaceGate(x, y, fallback);

    // Both bridge rooms extend well down the approach road. Only the stretch between the gate
    // and the rear blocker belongs to Kraityn and the guards placed by the room itself.
    internal static void ReserveKraitynCamp(AreaLayout layout, List<AreaPopulation.Spawn> spawns)
    {
        var room = layout.Level?.RoomObjects.FirstOrDefault(o => o.Type == BanditDoorType)?.SourceRoom;
        if (room is null || Monsters.Find(BanditChoices.Kraityn.Variety) is not { } leader) return;
        var door = room.Room.Doodads.FirstOrDefault(d => d.Type == BanditDoorType);
        if (door is null) return;
        var rear = room.Room.Doodads.FirstOrDefault(d => d.X == door.X && d.Y < door.Y
            && d.Model.Equals(ArenaBarriers.PieceModel, StringComparison.OrdinalIgnoreCase));
        if (rear is null) return;

        var a = AreaObjects.Place(room, 0, rear.Y, 0);
        var b = AreaObjects.Place(room, room.Room.Width * 23 - 1, door.Y, 0);
        int x0 = Math.Min(a.X, b.X), x1 = Math.Max(a.X, b.X);
        int y0 = Math.Min(a.Y, b.Y), y1 = Math.Max(a.Y, b.Y);
        spawns.RemoveAll(s => s.Variety != leader.Row && s.X >= x0 && s.X <= x1 && s.Y >= y0 && s.Y <= y1);
    }

    public static async Task Tick(Player player)
    {
        if (!CurrentGameWork || !player.Connection.PlayerSent || player.Closed || player.LeavingArea || player.Paused)
            return;
        string area = player.Layout.Id;
        if (area is not (Strand or ShipGraveyard or CavernOfAnger
            or BrokenBridge or WesternForest or WeaversChambers or Wetlands))
            return;
        var enc = EncounterFor(player);
        await enc.Gate.WaitAsync();
        try
        {
            await PresentGatesForPlayer(player, enc.Gates);
            if (IsMonsterRunner(player))
                await enc.Step(player, AreaTime(player));
        }
        finally { enc.Gate.Release(); }
    }

    public static async Task OnMonsterKilled(MonsterKill kill)
    {
        var player = kill.Player;
        if (player.Layout.Id != Strand || kill.Monster.VarietyId is not (HillockNormal or HillockUber))
            return;
        if (!Encounters.TryGetValue(player.Instance, out var enc) || !enc.IsUberHillock || enc.OniDropped)
            return;
        enc.OniDropped = true;

        // Guarantee a 6-linked White-socket Oni-Goroshi drop when Uber Hillock falls.
        if (Uniques.Create("Oni-Goroshi", AreaRng(player)) is { } oni)
        {
            var sockets = new ItemSocket[6];
            for (int i = 0; i < 6; i++)
                sockets[i] = new ItemSocket(SocketColour.White);
            oni = oni with { Sockets = sockets, Links = [6] };
            var spot = WalkableNear(player, (kill.Monster.X, kill.Monster.Y));
            var ground = new WorldItemObject(spot.X, spot.Y, oni);
            uint gid = player.Instance.Ground.Add(ground, player, shared: true);
            await SendWorldCreate(player, gid, () => InstanceEntities.CreateObject(gid,
                InstanceEntities.ObjectTypeHash(WorldItemObject.MetadataPath), GroundBlob(player, gid, ground, justDropped: true)),
                $"0x02bb Uber Hillock drops 6W-6L Oni-Goroshi 0x{gid:x} at ({spot.X}, {spot.Y})", wake: true, awaitBirth: false);
        }

        // If Uber Hillock replaced ZombieBossHillockNormal, preserve full a1q1 quest completion (Blocker3/Doorman/exit).
        if (kill.Monster.VarietyId == HillockUber)
        {
            foreach (var p in ActivePlayers(player))
            {
                if (!ClientHasQuestFlag(p, "a1q1-KilledHillock"))
                {
                    await SetQuestFlags(p, ["a1q1-KilledHillock"]);
                    await UpdateQuestObjectStates(p, ["a1q1-KilledHillock"]);
                    await UpdateShownTransitions(p, "Uber Hillock defeated");
                }
            }
        }
    }

    // The killing blow can remove the corpse before the next area tick. Never wait on the encounter
    // from a kill callback. A busy encounter or rejected world record is reconciled by StepBanditCamp.
    internal static async Task OpenKraitynGate(Player player)
    {
        if (player.Layout.Id != BrokenBridge || !Encounters.TryGetValue(player.Instance, out var enc)
            || !enc.Gate.Wait(0)) return;
        try
        {
            foreach (var gate in enc.Gates)
                await SetGateLocked(player, gate, false);
        }
        finally { enc.Gate.Release(); }
    }

    public static Task Leaving(Player player)
    {
        if (Encounters.TryGetValue(player.Instance, out var enc))
            ReleaseGatesForPlayer(player, enc.Gates);
        return Task.CompletedTask;
    }

    public static IDisposable CleanupOnUnload() => new Cleanup();
    sealed class Cleanup : IDisposable
    {
        public void Dispose()
        {
            foreach (var pair in Encounters) pair.Value.StopAndClear();
            ReleaseAllGatesOnUnload();
        }
    }

    // poewiki Hillock: only the Uber variant summons zombies in phase two; the normal one draws his sword and heals.
    // A staged Hillock reaches phase two at 52 % life, an unstaged one at 60 %.
    internal static bool HillockPhaseTwoAdds(bool uber, bool staged, uint life, uint maxLife) =>
        uber && ((ulong)life * 100 <= (ulong)Math.Max(1u, maxLife) * (staged ? 52u : 60u));

    sealed class AreaEncounter
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public readonly List<ArenaGate> Gates = [];
        public bool IsUberHillock;
        public bool OniDropped;

        readonly GameArea gameArea;
        readonly string area;
        readonly List<TimedEffect> effects = [];
        readonly HashSet<uint> adds = [];
        readonly List<(int X, int Y)> weaverSpawners;
        readonly List<GlyphQuest.Placement> banditDoorPlacements;
        readonly List<(int X, int Y)> banditAddSpawners;

        bool cleaned, stopped;
        bool hillockCheckedUber, hillockSeenUber, hillockPhase2Adds;
        double nextUberAddAt;

        uint weaverBossId;
        bool weaverHidden;
        double weaverReturnAt;
        readonly HashSet<uint> weaverWave = [];

        int fairgravesWaves;
        double nextMerveilP1AddAt;
        int merveilP2Waves;

        bool banditGatesInit, banditEngaged;
        BrokenBridgeTents? tents;
        HashSet<(int X, int Y)>? kraitynDoorCells;
        int banditWaves;
        double nextBanditWaveAt;

        public AreaEncounter(GameArea gameArea, string area, uint seed)
        {
            this.gameArea = gameArea;
            this.area = area;
            if (area == WeaversChambers)
            {
                var placements = LoadAreaPlacements(area, seed);
                weaverSpawners = [.. placements.Of("Metadata/Monsters/Spiders/CeilingSpawners/NormalSwarm").Select(p => (p.X, p.Y))];
                banditDoorPlacements = [];
                banditAddSpawners = [];
            }
            else if (area is BrokenBridge or WesternForest or Wetlands)
            {
                var placements = LoadAreaPlacements(area, seed);
                weaverSpawners = [];
                banditDoorPlacements = placements.Of(BanditDoorType);
                string[] spawnerTypes = area switch
                {
                    BrokenBridge =>
                    [
                        "Metadata/Monsters/BanditLeaderDexInt/TentBanditSpawnerKraityn1",
                        "Metadata/Monsters/BanditLeaderDexInt/TentBanditSpawnerKraityn2",
                        "Metadata/Monsters/BanditLeaderDexInt/TentBanditSpawnerKraityn3",
                    ],
                    WesternForest => ["Metadata/Monsters/Zombies/CauldronSpawner"],
                    _ =>
                    [
                        "Metadata/Monsters/BanditLeaderStrDex/TentBanditSpawnerOak1",
                        "Metadata/Monsters/BanditLeaderStrDex/TentBanditSpawnerOak2",
                        "Metadata/Monsters/BanditLeaderStrDex/TentBanditSpawnerOak3",
                    ],
                };
                banditAddSpawners = [.. spawnerTypes.SelectMany(placements.Of).Select(p => (p.X, p.Y))];
            }
            else
            {
                weaverSpawners = [];
                banditDoorPlacements = [];
                banditAddSpawners = [];
            }
        }

        public void StopAndClear()
        {
            stopped = true;
            if (weaverBossId != 0 && gameArea.Monsters.TryGetValue(weaverBossId, out var weaver))
            {
                ClearInvulnerableOnUnload(gameArea, weaverBossId, weaver);
            }
        }

        public async Task Step(Player runner, double now)
        {
            if (stopped || !CurrentGameWork || runner.Paused) return;
            await ExpireEffects(runner, effects, now);

            switch (area)
            {
                case Strand: await StepHillock(runner, now); break;
                case WeaversChambers: await StepWeaver(runner, now); break;
                case ShipGraveyard: await StepFairgraves(runner, now); break;
                case CavernOfAnger: await StepMerveil(runner, now); break;
                case BrokenBridge or WesternForest or Wetlands: await StepBanditCamp(runner, now); break;
            }
        }

        // ---- Hillock & Uber Hillock (1_1_1) ----

        async Task StepHillock(Player runner, double now)
        {
            var entry = runner.Area.Monsters.FirstOrDefault(p => p.Value.Variety?.Id is HillockNormal or HillockUber);
            if (entry.Value is not { } boss) return;
            uint bossId = entry.Key;

            if (!Alive(boss))
            {
                if (!cleaned)
                {
                    cleaned = true;
                    await RetireMonsters(runner, adds);
                    adds.Clear();
                }
                return;
            }

            // Level 7+ Twilight Strand character rolls retail-rare (~2%) Uber Hillock before the fight starts.
            if (!hillockCheckedUber)
            {
                hillockCheckedUber = true;
                bool qualifyUber = !LeagueFor(runner).HardMode
                    && ActivePlayers(runner).Any(p => p.Pools.Level >= 7)
                    && boss.Life == boss.MaxLife
                    && AreaRng(runner).Next(UberHillockOneInN) == 0;
                if (qualifyUber)
                {
                    IsUberHillock = true;
                    var pos = boss.Walk.Position(now);
                    if (Monsters.Find(HillockUber) is { Supported: true } uberVar && uberVar.Id == HillockUber)
                    {
                        await RetireMonsters(runner, [bossId]);
                        uint uid = await SpawnMonster(runner, uberVar, Math.Max((byte)7, boss.Level), MonsterRarity.Unique, pos.X, pos.Y,
                            owned: (id, m) =>
                            {
                                m.SetTemporaryStats("uber_hillock", UberHillockStats);
                                m.RebuildStats();
                                runner.Area.Buffs.Set(id, new(HerEmbraceBuffRow, id));
                            });
                        Console.WriteLine($"[gateway] Twilight Strand (lvl >= 7): upgraded Hillock to Uber Hillock 0x{uid:x}");
                        nextUberAddAt = now + 7;
                        return;
                    }
                    boss.SetTemporaryStats("uber_hillock", UberHillockStats);
                    boss.RebuildStats();
                    runner.Area.Buffs.Set(bossId, new(HerEmbraceBuffRow, bossId));
                    nextUberAddAt = now + 7;
                    Console.WriteLine($"[gateway] Twilight Strand (lvl >= 7): empowered Uber Hillock 0x{bossId:x}");
                }
            }

            var bossPos = boss.Walk.Position(now);
            var target = NearestLivingTarget(runner, bossPos, now, maxRange: 95, awakeId: bossId);
            if (target is null) return;

            if (IsUberHillock && boss.Variety?.Id == HillockUber && !hillockSeenUber)
            {
                hillockSeenUber = true;
                foreach (var p in ActivePlayers(runner))
                    if (!ClientHasQuestFlag(p, "a1q1-SeenHillock"))
                        await SetQuestFlags(p, ["a1q1-SeenHillock"]);
            }

            if (!hillockPhase2Adds && HillockPhaseTwoAdds(IsUberHillock, boss.Stage is not null, boss.Life, boss.MaxLife))
            {
                hillockPhase2Adds = true;
                var rng = AreaRng(runner);
                for (int i = 0; i < 3; i++)
                {
                    var spot = RingSpot(runner, bossPos, rng.NextDouble() * Math.Tau, 10 + i * 3);
                    await SpawnAdd(runner, UberHillockAdd, boss.Level, spot, bossId, adds, ownedCurrent: () => !stopped && !cleaned);
                }
            }

            if (IsUberHillock && now >= nextUberAddAt)
            {
                nextUberAddAt = now + 10;
                int living = adds.Count(id => runner.Area.Monsters.TryGetValue(id, out var m) && Alive(m));
                if (living < 5)
                {
                    var rng = AreaRng(runner);
                    var spot = RingSpot(runner, bossPos, rng.NextDouble() * Math.Tau, 14);
                    await SpawnAdd(runner, UberHillockAdd, boss.Level, spot, bossId, adds, ownedCurrent: () => !stopped && !cleaned);
                }
            }
        }

        // ---- The Weaver (1_2_10) ----

        async Task StepWeaver(Player runner, double now)
        {
            var entry = runner.Area.Monsters.FirstOrDefault(p => p.Value.Hostile && p.Value.Variety?.Id == Weaver);
            if (entry.Value is not { } boss) return;
            uint bossId = entry.Key;
            weaverBossId = bossId;

            if (!Alive(boss))
            {
                if (!cleaned)
                {
                    cleaned = true;
                    SetInvulnerable(runner, bossId, boss, false);
                    await RetireMonsters(runner, weaverWave);
                    weaverWave.Clear();
                }
                return;
            }

            boss.LifePhases ??= new([66, 33]);
            var pos = boss.Walk.Position(now);
            var phases = boss.LifePhases;

            if (!weaverHidden && boss.WorldHidden)
            {
                // A reload forgets the ceiling state; re-adopt surviving spiders and let the return timer bring her back.
                weaverHidden = true;
                weaverReturnAt = now + (phases.Active ? 14 : 0);
                if (phases.Active) SetInvulnerable(runner, bossId, boss, true);
                foreach (var (mid, sm) in runner.Area.Monsters)
                    if (sm.SummonerId == bossId && Alive(sm)
                        && sm.Variety?.Id is WeaverSpiderExplode or WeaverSpiderSmall)
                        weaverWave.Add(mid);
            }
            else if (!weaverHidden && phases.Active)
            {
                // Interrupted between opening the gate and hiding: clear the gate instead of leaving her immune.
                SetInvulnerable(runner, bossId, boss, false);
                phases.Finish();
            }

            if (!weaverHidden && phases.Completed < 2 && phases.Begin(boss.Life, boss.MaxLife))
            {
                weaverHidden = true;
                weaverReturnAt = now + 14;
                SetInvulnerable(runner, bossId, boss, true);
                await SetWorldHidden(runner, bossId, boss, true);

                var rng = AreaRng(runner);
                for (int i = 0; i < 5; i++)
                {
                    var spot = weaverSpawners.Count > 0
                        ? weaverSpawners[rng.Next(weaverSpawners.Count)]
                        : RingSpot(runner, pos, i * (Math.Tau / 5.0), 16);
                    string spiderType = (i & 1) == 0 ? WeaverSpiderExplode : WeaverSpiderSmall;
                    await SpawnAdd(runner, spiderType, boss.Level, spot, bossId, weaverWave,
                        ownedCurrent: () => !stopped && !cleaned);
                }
                Console.WriteLine($"[gateway] The Weaver 0x{bossId:x}: retreated to ceiling (wave {phases.Completed + 1}/2)");
                return;
            }

            if (weaverHidden)
            {
                bool spidersAlive = weaverWave.Any(id => runner.Area.Monsters.TryGetValue(id, out var s) && Alive(s));
                if (phases.Active && spidersAlive && now < weaverReturnAt) return;
                weaverHidden = false;
                SetInvulnerable(runner, bossId, boss, false);
                await SetWorldHidden(runner, bossId, boss, false);
                phases.Finish();
                Console.WriteLine($"[gateway] The Weaver 0x{bossId:x}: descended back into the arena");
            }
        }

        // ---- Captain Fairgraves (1_1_9) ----

        async Task StepFairgraves(Player runner, double now)
        {
            var entry = runner.Area.Monsters.FirstOrDefault(p => p.Value.Hostile && p.Value.Variety?.Id == Fairgraves);
            if (entry.Value is not { } boss) return;
            uint bossId = entry.Key;

            if (!Alive(boss))
            {
                if (!cleaned)
                {
                    cleaned = true;
                    await RetireMonsters(runner, adds);
                    adds.Clear();
                }
                return;
            }

            var pos = boss.Walk.Position(now);
            var target = NearestLivingTarget(runner, pos, now, maxRange: 95, awakeId: bossId);
            if (target is null) return;

            int desiredWave = (ulong)boss.Life * 100 <= (ulong)Math.Max(1u, boss.MaxLife) * 35 ? 3
                : (ulong)boss.Life * 100 <= (ulong)Math.Max(1u, boss.MaxLife) * 68 ? 2 : 1;
            if (desiredWave > fairgravesWaves)
            {
                fairgravesWaves = desiredWave;
                int living = adds.Count(id => runner.Area.Monsters.TryGetValue(id, out var m) && Alive(m));
                var rng = AreaRng(runner);
                for (int i = 0; i < 3 && living + i < 6; i++)
                {
                    var spot = RingSpot(runner, pos, rng.NextDouble() * Math.Tau, 14);
                    string crew = i == 0 && desiredWave >= 2 ? PirateChampion : PirateMinion;
                    await SpawnAdd(runner, crew, boss.Level, spot, bossId, adds, ownedCurrent: () => !stopped && !cleaned);
                }
                Console.WriteLine($"[gateway] Fairgraves 0x{bossId:x}: summoned pirate crew wave {fairgravesWaves}/3");
            }
        }

        // ---- Merveil (1_1_11_2) ----

        async Task StepMerveil(Player runner, double now)
        {
            var p1Entry = runner.Area.Monsters.FirstOrDefault(p => p.Value.Hostile && p.Value.Variety?.Id == MerveilP1);
            if (p1Entry.Value is { } p1 && Alive(p1))
            {
                var pos = p1.Walk.Position(now);
                if (NearestLivingTarget(runner, pos, now, maxRange: 105, awakeId: p1Entry.Key) is not null)
                {
                    if (nextMerveilP1AddAt == 0) nextMerveilP1AddAt = now + 6;
                    if (now >= nextMerveilP1AddAt)
                    {
                        nextMerveilP1AddAt = now + 11;
                        int living = adds.Count(id => runner.Area.Monsters.TryGetValue(id, out var m) && Alive(m));
                        if (living < 4)
                        {
                            var rng = AreaRng(runner);
                            for (int i = 0; i < 2 && living + i < 4; i++)
                            {
                                var spot = RingSpot(runner, pos, rng.NextDouble() * Math.Tau, 14);
                                await SpawnAdd(runner, MerveilSpawn, p1.Level, spot, p1Entry.Key, adds,
                                    ownedCurrent: () => !stopped && !cleaned);
                            }
                        }
                    }
                }
                return;
            }

            var p2Entry = runner.Area.Monsters.FirstOrDefault(p => p.Value.Hostile && p.Value.Variety?.Id == MerveilP2);
            if (p2Entry.Value is not { } p2) return;
            if (!Alive(p2))
            {
                if (!cleaned)
                {
                    cleaned = true;
                    await RetireMonsters(runner, adds);
                    adds.Clear();
                }
                return;
            }

            var p2Pos = p2.Walk.Position(now);
            if (NearestLivingTarget(runner, p2Pos, now, maxRange: 115, awakeId: p2Entry.Key) is null) return;

            int desired = (ulong)p2.Life * 100 <= (ulong)Math.Max(1u, p2.MaxLife) * 35 ? 3
                : (ulong)p2.Life * 100 <= (ulong)Math.Max(1u, p2.MaxLife) * 65 ? 2 : 1;
            if (desired > merveilP2Waves)
            {
                merveilP2Waves = desired;
                int living = adds.Count(id => runner.Area.Monsters.TryGetValue(id, out var m) && Alive(m));
                var rng = AreaRng(runner);
                for (int i = 0; i < 3 && living + i < 6; i++)
                {
                    var spot = RingSpot(runner, p2Pos, rng.NextDouble() * Math.Tau, 16);
                    string kind = (i & 1) == 0 ? MerveilExploding : MerveilSpawn;
                    await SpawnAdd(runner, kind, p2.Level, spot, p2Entry.Key, adds, ownedCurrent: () => !stopped && !cleaned);
                }
            }
        }

        // ---- Act 2 Bandit Camps (1_2_4 Kraityn, 1_2_9 Alira, 1_2_12 Oak) ----

        // The room can be mirrored. Positioned measures yaw from negative grid Y.
        public float FaceGate(int x, int y, float fallback) =>
            banditDoorPlacements is [var door, ..] && (door.X != x || door.Y != y)
                ? MathF.Atan2(door.X - x, y - door.Y) : fallback;

        bool CanCloseKraitynGate(Player runner, SpawnedMonster boss, double now)
        {
            var anchor = boss.SpawnAnchor;
            if (Gates.Count == 0)
                return NearestLivingTarget(runner, anchor, now, BanditChoices.CampHoldRadius) is not null;
            var door = Gates[0];
            int dx = anchor.X - door.X, dy = anchor.Y - door.Y;
            bool Inside((int X, int Y) at) => (at.X - door.X) * dx + (at.Y - door.Y) * dy > 0;
            bool Crossing((int X, int Y) at, int size)
            {
                if (door.Locked) return false;
                kraitynDoorCells ??= GateBarrierCells(runner, door);
                for (int x = at.X - size; x <= at.X + size; x++)
                    for (int y = at.Y - size; y <= at.Y + size; y++)
                        if (kraitynDoorCells.Contains((x, y))) return true;
                return false;
            }

            // A pursuing Kraityn can follow someone out. Never shut him outside or close the
            // barrier across him or a party member while they are passing through.
            var leader = boss.Walk.Position(now);
            if (!Inside(leader) || Crossing(leader, boss.Walk.Size)) return false;
            bool inside = false;
            foreach (var player in runner.Frames.Players())
            {
                if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent
                    || !ReferenceEquals(player.Instance, runner.Instance) || player.PlayerLife == 0) continue;
                var at = player.Walk.Position(now);
                if (Dist(at, anchor) > BanditChoices.CampHoldRadius) continue;
                if (Crossing(at, player.Walk.Size)) return false;
                if (!player.Paused && !InGracePeriod(player) && Inside(at)) inside = true;
            }
            return inside;
        }

        async Task StepBanditCamp(Player runner, double now)
        {
            if (BanditChoices.In(runner) is not { } bandit) return;
            // Roadside ambushes remain available after the leader is dead or his corpse has gone.
            if (area == BrokenBridge && runner.Instance.World.Populated)
                await (tents ??= new BrokenBridgeTents(runner)).Step(runner, now);
            var entry = runner.Area.Monsters.FirstOrDefault(p => p.Value.Variety?.Id == bandit.Variety);
            var boss = entry.Value;
            if (boss is null && !banditGatesInit && !BanditChoices.FightStarted(runner.Instance)) return;
            uint bossId = entry.Key;

            if (!banditGatesInit)
            {
                banditGatesInit = true;
                foreach (var p in banditDoorPlacements)
                    if (await CreateOrAdoptGate(runner, BanditDoorType, p, startLocked: false,
                        BanditDoorLockedState, BanditDoorUnlockedState, fallbackModel: ArenaGateModel) is { } g)
                        Gates.Add(g);
            }

            if (boss is null || !Alive(boss))
            {
                foreach (var g in Gates)
                    if (g.Locked) await SetGateLocked(runner, g, false);
                if (!cleaned)
                {
                    cleaned = true;
                    await RetireMonsters(runner, adds);
                    adds.Clear();
                }
                return;
            }

            if (boss.EntranceGrace || !boss.Hostile) return;

            bool engaged;
            if (bandit == BanditChoices.Kraityn)
            {
                if (!BanditChoices.FightStarted(runner.Instance)) return;
                engaged = CanCloseKraitynGate(runner, boss, now);
            }
            else
            {
                if (BanditChoices.Held(runner, bandit)) return;
                engaged = NearestLivingTarget(runner, boss.Walk.Position(now), now,
                    maxRange: 90, awakeId: bossId) is not null;
            }
            foreach (var g in Gates)
                if (g.Locked != engaged) await SetGateLocked(runner, g, engaged);
            if (engaged && !banditEngaged) nextBanditWaveAt = now + 4;
            banditEngaged = engaged;
            if (!engaged) return;

            if (banditWaves < 2 && now >= nextBanditWaveAt)
            {
                banditWaves++;
                nextBanditWaveAt = now + 12;
                int living = adds.Count(id => runner.Area.Monsters.TryGetValue(id, out var m) && Alive(m));
                if (tents is { HasCamp: true })
                {
                    await tents.Reinforce(runner, bossId, boss.Level, Math.Min(3, 6 - living), adds,
                        () => !stopped && !cleaned && Alive(boss) && runner.Area == gameArea);
                    return;
                }
                // Use each camp's living guard varieties from its .arm room (broken_bridge.arm, intbanditfight.arm,
                // bandit_boss_dune_1a.arm) — never post-death/martyr types like BanditMeleeAlira ("Alira's Martyr")
                // or rival-camp varieties.
                string[] mobTypes = area switch
                {
                    BrokenBridge =>
                    [
                        "Metadata/Monsters/Bandits/BanditGuardMeleePuncture",
                        "Metadata/Monsters/Bandits/BanditGuardBowBurningArrow",
                    ],
                    WesternForest =>
                    [
                        "Metadata/Monsters/Bandits/BanditGuardMeleeChaos",
                        "Metadata/Monsters/Bandits/BanditGuardBowPoison",
                    ],
                    _ =>
                    [
                        "Metadata/Monsters/Bandits/BanditGuardMeleeWarlordsMark",
                        "Metadata/Monsters/Bandits/BanditGuardBow",
                    ],
                };

                var rng = AreaRng(runner);
                for (int i = 0; i < 3 && living + i < 6; i++)
                {
                    var spot = banditAddSpawners.Count > 0
                        ? banditAddSpawners[rng.Next(banditAddSpawners.Count)]
                        : RingSpot(runner, boss.Walk.Position(now), rng.NextDouble() * Math.Tau, 18);
                    await SpawnAdd(runner, mobTypes[i % mobTypes.Length], boss.Level, spot, bossId, adds,
                        ownedCurrent: () => !stopped && !cleaned);
                }
            }
        }
    }
}
