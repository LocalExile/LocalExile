using System.Globalization;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Act6To8Driver;
using static CampaignBossHelpers;
using static Program;

/// <summary>
/// Act 6 — Prisoner's Gate (<c>2_6_8</c>) Abberath, the Cloven One 2-arena encounter:
/// <list type="bullet">
/// <item><b>Phase 1 (<c>Abberath[6008]</c> in <c>bossphase1.arm</c>)</b>: Leaves <c>AbberathsFury[6744]</c> flaming
/// hoof ground burns while moving, casts <c>AbberathMeteorUpheaval[6748]</c> and <c>AbberathLeapSlam[808]</c>. At
/// 50% HP casts <c>AbberathHide[6753]</c> (retreating rather than dying), unlocks <c>DoorAbberathPhase1</c>, activates
/// the authored <c>boss_connector.arm</c> canyon gauntlet (<c>GauntletGoatSpawner</c> →
/// <c>GoatmanLeapSlamAbberathGauntlet[234]</c> and <c>AbberathCliffBomDaemon[6020]</c>, <c>NoRewards = true</c>), and
/// emerges in <c>bossphase2.arm</c> as <c>Abberath2[6012]</c> preserving Phase 1's remaining life fraction.</item>
/// <item><b>Phase 2 (<c>Abberath2[6012]</c> in <c>bossphase2.arm</c>)</b>: Sweeping
/// <c>AbberathHellfireBarrageA..E[6140..6144]</c> meteor curtains targeting authored <c>MeteorShowerAITarget1..5</c>
/// placements alongside flaming hooves, upheaval, leap slam, and arena door management
/// (<c>DoorAbberathExterior</c>/<c>DoorAbberathPhase1</c>/<c>DoorAbberathPhase2</c>).</item>
/// </list>
/// </summary>
internal sealed class AbberathEncounter : IEncounter
{
    public const string Area = "2_6_8";
    public const string Phase1 = "Metadata/Monsters/Abberath/Abberath";                       // MV 6008
    public const string Phase2 = "Metadata/Monsters/Abberath/Abberath2";                      // MV 6012
    public const string GoatGauntlet = "Metadata/Monsters/Goatman/GoatmanLeapSlamAbberathGauntlet"; // MV 234
    public const string GoatLeaper = "Metadata/Monsters/Goatman/GoatmanLeapSlamAbberath";     // MV 237
    public const string GoatShaman = "Metadata/Monsters/Goatman/GoatmanShamanAbberath";       // MV 280
    public const string HellfireDaemon = "Metadata/Monsters/Daemon/AbberathHellfireDaemon";   // MV 6019
    public const string CliffBombDaemon = "Metadata/Monsters/Daemon/AbberathCliffBomDaemon";  // MV 6020

    const string PhaseKey = "Abberath";
    const string Phase2LifePercentKey = "Abberath/Phase2LifePct";
    const string Phase2SpawnedFlag = "boss-phase:Abberath:p2-spawned";
    const int DefaultPhase2LifePercent = 49; // abberath2.ot Life.initial_life_percentage = 49
    const int CliffBombFirestorm = 1487;     // AbberathDaemonFireStorm
    const int HellfireDaemonBarrage = 6137;  // AbberathFireBombBarrage
    const int MaxLivingGauntletAdds = 12;
    const int MaxGauntletWavePerStep = 4;
    static string GauntletSpawnerFlag(int x, int y) => Quests.InstanceFlag($"AbberathGauntlet:{x}:{y}");

    internal static (int X, int Y) UpheavalPosition(Player player, (int X, int Y) from, (int X, int Y) aim, int index)
    {
        double angle = Math.Atan2(aim.Y - from.Y, aim.X - from.X);
        double distance = index * 11;
        return WalkableNear(player, ((int)Math.Round(from.X + Math.Cos(angle) * distance),
            (int)Math.Round(from.Y + Math.Sin(angle) * distance)));
    }
    static readonly int[] Phase1Thresholds = [49];
    static readonly int[] Phase1Effects = [406, 6744, 6748, 6751, 6752, 6753, 808];
    static readonly int[] Phase2Effects = [406, 6744, 6748, 6751, 808, 6140, 6141, 6142, 6143, 6144];

    // Verified from game-files.zip .ot definitions:
    // DoorAbberathExterior: start_blocked = false (state 2 = locked, state 1 = unlocked)
    // DoorAbberathPhase1: start_blocked = true (state 1 = locked, state 2 = unlocked)
    // DoorAbberathPhase2: start_blocked = false (state 2 = locked, state 1 = unlocked)
    const string DoorExteriorType = "Metadata/Terrain/Act6/Area8/Objects/DoorAbberathExterior";
    const string DoorPhase1Type = "Metadata/Terrain/Act6/Area8/Objects/DoorAbberathPhase1";
    const string DoorPhase2Type = "Metadata/Terrain/Act6/Area8/Objects/DoorAbberathPhase2";
    const string JumpOutMarkerType = "Metadata/Monsters/Abberath/AbberathJumpOut";
    const string GauntletGoatSpawnerType = "Metadata/Monsters/Abberath/GauntletGoatSpawner";
    internal const string MarkerPrefix = "AbberathMarker/";
    const string MeteorTargetPrefix = "AbberathMeteorTarget/";

    const string HoofArt = "Metadata/Effects/Spells/monsters_effects/act6/abberath/abberathenragedhoof.ao";
    const string JumpOutArt = "Metadata/Effects/Spells/monsters_effects/act6/abberath/abberathjumpout.ao";
    internal const int UpheavalBaseRadius = 10;
    internal const double UpheavalInterval = .2;
    internal const string CliffBombArt = "Metadata/Effects/Spells/monsters_effects/act6/abberath/cliffbomb_01.ao";
    const string FireballBigArt = "Metadata/Effects/Spells/monsters_effects/act6/abberath/combofireballbig.ao";
    const string FireballSmallArt = "Metadata/Effects/Spells/monsters_effects/act6/abberath/combofireballsmall.ao";

    // Per-instance fight and per-player hazard state: the host owns one encounter object for the area instance.
    readonly EncounterContext context;
    readonly Dictionary<Player, ArenaHazards.Exposure> burnExposures = [];
    Fight? fight;

    public AbberathEncounter(EncounterContext context) => this.context = context;

    EncounterOutput Output => context.Output;
    EncounterMath Formulas => context.Formulas;
    EncounterRng Rng => context.Rng;

    public bool NeedsBind => fight is { HasGates: true };

    /// <summary>Per-viewer state only: the arena gates are genuinely per-player blockers. The bar and scene markers
    /// are area broadcasts and stay in <see cref="Fight.Step"/>.</summary>
    public async Task Bind(Player viewer)
    {
        if (viewer.Paused || fight is null) return;
        try { await PresentGatesForPlayer(viewer, fight.AllGates); }
        catch (Exception ex) when (ErebixDarkness.IsOutputFailure(viewer, ex)) { }
    }

    public async Task Step(Player runner, double now)
    {
        if (!Current(runner)) return;
        fight ??= HasBoss(runner) ? new Fight(this, runner) : null;
        if (fight is null) return;
        await fight.Step(runner, now);
    }

    public Task Leaving(Player player)
    {
        if (burnExposures.TryGetValue(player, out var exposure)) exposure.Last = double.NaN;
        burnExposures.Remove(player);
        if (fight is not null) ReleaseGatesForPlayer(player, fight.AllGates);
        return Task.CompletedTask;
    }

    public void Stop()
    {
        if (fight is not null)
        {
            fight.StopAndClear();
            ReleaseGatesForArea(context.Area, fight.AllGates);
            fight = null;
        }
        foreach (var exposure in burnExposures.Values) exposure.Last = double.NaN;
        burnExposures.Clear();
    }

    static bool Current(Player player) =>
        player.Layout.Id == Area && Game.CurrentGameWork && player.Connection.PlayerSent
        && !player.Closed && !player.LeavingArea && !player.Paused;

    static bool HasBoss(Player player)
    {
        foreach (var m in player.Area.Monsters.Values)
            if (m.Hostile && m.Variety?.Id is Phase1 or Phase2)
                return true;
        return player.Instance.HasState(PhaseFlag(PhaseKey, 0))
            && !player.Instance.HasState(PhaseFlag(PhaseKey, 1));
    }

    ArenaHazards.Exposure ExposureFor(Player player) =>
        burnExposures.TryGetValue(player, out var exposure) ? exposure : burnExposures[player] = new();

    bool TryExposure(Player player, out ArenaHazards.Exposure exposure) =>
        burnExposures.TryGetValue(player, out exposure!);

    void ResetExposures()
    {
        foreach (var exposure in burnExposures.Values) exposure.Last = double.NaN;
    }

    sealed record BurnPatch((int X, int Y) At, double Ends, double Radius);
    sealed record GauntletSpawner(int X, int Y, string Flag);
    sealed class CliffDaemonState(uint id, double nextBombAt)
    {
        public uint Id = id;
        public double NextBombAt = nextBombAt;
        public bool EffectsBound;
    }

    sealed class Fight
    {
        readonly AbberathEncounter encounter;
        readonly GameArea area;
        readonly InstanceWorld world;
        EncounterOutput Output => encounter.Output;
        EncounterMath Formulas => encounter.Formulas;
        EncounterRng Rng => encounter.Rng;
        readonly List<GlyphQuest.Placement> exteriorDoors;
        readonly List<GlyphQuest.Placement> phase1Doors;
        readonly List<GlyphQuest.Placement> phase2Doors;
        readonly List<(int X, int Y)> goatSpawners;
        readonly List<(int X, int Y)> p2GoatSpawners;
        readonly List<GauntletSpawner> pendingGauntletSpawners;
        readonly bool hasAuthoredGauntlet;
        readonly List<(int X, int Y)> cliffBombSpots;
        readonly List<ArenaMarker>[] meteorAiMarkersByLane;
        readonly List<(int X, int Y)>[] meteorImpactByLane;
        readonly List<(int X, int Y)> meteorFallbackSpots;
        readonly List<(int X, int Y)> arenaMiddles;
        readonly List<ArenaMarker> jumpOutMarkers;
        readonly List<ArenaMarker> meteorAiMarkers;

        readonly List<ArenaGate> exteriorGates = [];
        readonly List<ArenaGate> p1Gates = [];
        readonly List<ArenaGate> p2Gates = [];
        readonly List<ArenaGate> allGates = [];
        readonly List<TimedEffect> effects = [];
        readonly List<ScheduledHit> hits = [];
        readonly List<BurnPatch> hoofBurns = [];
        readonly HashSet<uint> adds = [];
        readonly HashSet<uint> gauntletAdds = [];
        readonly HashSet<uint> gauntletDaemons = [];
        readonly HashSet<uint> retreatDaemons = [];
        readonly Dictionary<(int X, int Y), CliffDaemonState> cliffDaemons = [];
        readonly List<(int X, int Y)> livingPlayerPositions = [];

        public IEnumerable<ArenaGate> AllGates => allGates;
        public bool HasGates => allGates.Count > 0;

        uint p1Id, p2Id, p1RetiringId, hellfireDaemonId;
        (int X, int Y) lastBossPos, lastP1Pos;
        byte p1Level;
        bool gatesInit, p1Init, p1Retreated, p2Init, cleaned, stopped, p1Seen, p2Seen;
        bool jumpOutMarkersBound, meteorAiMarkersBound, doorsUnlocked;
        double nextChaseAt, nextHoofAt, nextUpheavalAt, nextLeapAt, nextHellfireAt, nextAddAt, nextP2SpawnAt;
        double nextGauntletWaveAt, nextGauntletScanAt;
        double p1DoorUnlockAt = double.PositiveInfinity;
        double p1RetireAt = double.PositiveInfinity;
        double hellfireDaemonRetireAt = double.PositiveInfinity;
        int hellfirePattern;

        public Fight(AbberathEncounter encounter, Player owner)
        {
            this.encounter = encounter;
            area = owner.Area;
            world = owner.Instance.World;
            var placed = AreaPlacements(owner);
            exteriorDoors = placed.Of(DoorExteriorType);
            phase1Doors = placed.Of(DoorPhase1Type);
            phase2Doors = placed.Of(DoorPhase2Type);
            goatSpawners = [.. placed.Of("Metadata/Monsters/Abberath/BossGoatSpawner")
                .Concat(placed.Of("Metadata/Monsters/Abberath/BossGoatSpawnerCaster")).Select(p => (p.X, p.Y))];
            p2GoatSpawners = [.. placed.Of("Metadata/Monsters/Abberath/BossGoatSpawnerPhase2")
                .Concat(placed.Of("Metadata/Monsters/Abberath/BossGoatSpawnerCasterPhase2")).Select(p => (p.X, p.Y))];
            var rawGauntlet = placed.Of(GauntletGoatSpawnerType).Select(p => (p.X, p.Y)).Distinct().ToList();
            hasAuthoredGauntlet = rawGauntlet.Count > 0;
            pendingGauntletSpawners = [.. rawGauntlet
                .Select(p => new GauntletSpawner(p.X, p.Y, GauntletSpawnerFlag(p.X, p.Y)))
                .Where(s => !owner.Instance.HasState(s.Flag))];
            cliffBombSpots = [.. placed.Of(CliffBombDaemon).Select(p => (p.X, p.Y)).Distinct()];
            meteorAiMarkersByLane = new List<ArenaMarker>[5];
            meteorImpactByLane = new List<(int X, int Y)>[5];
            List<ArenaMarker> allAiMarkers = [];
            for (int lane = 0; lane < 5; lane++)
            {
                var laneMarkers = RegisterSceneMarkers(owner.Instance, MeteorTargetPrefix,
                    placed.Of($"Metadata/Monsters/Abberath/MeteorShowerAITarget{lane + 1}"));
                meteorAiMarkersByLane[lane] = laneMarkers;
                allAiMarkers.AddRange(laneMarkers);
                meteorImpactByLane[lane] = [.. placed.Of($"Metadata/Monsters/Abberath/MeteorShowerMarker{lane + 1}")
                    .Select(p => (p.X, p.Y)).Distinct()];
            }
            meteorAiMarkers = allAiMarkers;
            meteorFallbackSpots = [.. meteorImpactByLane.SelectMany(list => list)];
            arenaMiddles = [.. placed.Of("Metadata/Monsters/Abberath/ArenaMiddle").Select(p => (p.X, p.Y))];
            jumpOutMarkers = RegisterSceneMarkers(owner.Instance, MarkerPrefix, placed.Of(JumpOutMarkerType));
        }

        public void StopAndClear()
        {
            stopped = true;
            p1DoorUnlockAt = double.PositiveInfinity;
            p1RetireAt = double.PositiveInfinity;
            hellfireDaemonRetireAt = double.PositiveInfinity;
            uint savedP1 = p1Id, savedP2 = p2Id, savedHellfire = hellfireDaemonId, savedRetiringP1 = p1RetiringId;
            List<uint> invulnIds = [];
            if (savedP1 != 0) invulnIds.Add(savedP1);
            if (savedP2 != 0) invulnIds.Add(savedP2);
            invulnIds.AddRange(gauntletDaemons);
            invulnIds.AddRange(retreatDaemons);
            if (savedHellfire != 0 && !retreatDaemons.Contains(savedHellfire)) invulnIds.Add(savedHellfire);
            if (savedRetiringP1 != 0 && savedRetiringP1 != savedP1) invulnIds.Add(savedRetiringP1);
            List<uint> toRetire = [.. adds, .. gauntletAdds, .. gauntletDaemons, .. retreatDaemons];
            if (savedHellfire != 0 && !retreatDaemons.Contains(savedHellfire)) toRetire.Add(savedHellfire);
            if (savedRetiringP1 != 0) toRetire.Add(savedRetiringP1);
            uint[] effectIds = effects.Count > 0 ? [.. effects.Select(f => f.Id)] : [];

            adds.Clear();
            gauntletAdds.Clear();
            gauntletDaemons.Clear();
            retreatDaemons.Clear();
            cliffDaemons.Clear();
            hellfireDaemonId = 0;
            p1RetiringId = 0;
            effects.Clear();
            hits.Clear();
            hoofBurns.Clear();

            void Retire(GameArea current)
            {
                foreach (uint id in invulnIds)
                    if (current.Monsters.TryGetValue(id, out var m))
                        ClearInvulnerableOnUnload(current, id, m, CannotBeDamagedBuff);
                if (toRetire.Count > 0) RetireMonsters(current, world, toRetire);
                if (effectIds.Length > 0) ArenaHazards.RetireObjects(current, effectIds);
            }
            if (area.Driven && !area.Owned) area.Defer(Retire);
            else Retire(area);
        }

        public async Task Step(Player runner, double now)
        {
            if (stopped || !Game.CurrentGameWork || runner.Paused) return;
            // Base order: the old per-player Tick bound the jump-out markers before Step created the gates. Keep the
            // area broadcast once per frame and ahead of gatesInit, so a first engagement sends marker creates first.
            if (!jumpOutMarkersBound && jumpOutMarkers.Count > 0)
                jumpOutMarkersBound = await BindSceneMarkers(runner, jumpOutMarkers, "[Abberath] jump-out marker");
            if (!meteorAiMarkersBound && meteorAiMarkers.Count > 0)
                meteorAiMarkersBound = await BindSceneMarkers(runner, meteorAiMarkers, "[Abberath] meteor AI target");
            await ExpireEffects(runner, effects, now);
            await ResolveHits(runner, hits, effects, now, () => !stopped);
            for (int i = hoofBurns.Count - 1; i >= 0; i--)
                if (now >= hoofBurns[i].Ends)
                    hoofBurns.RemoveAt(i);

            if (!gatesInit)
            {
                bool alreadyRetreated = runner.Instance.HasState(PhaseFlag(PhaseKey, 0));
                bool p2Defeated = runner.Instance.HasState(PhaseFlag(PhaseKey, 1));
                p1Retreated = alreadyRetreated;
                // Keep DoorAbberathExterior unlocked until a living player engages inside the arena so a player who
                // dies and respawns outside can always re-enter.
                if (!await EnsureGateGroup(runner, DoorExteriorType, exteriorDoors, exteriorGates,
                    startLocked: false, lockedState: 2, unlockedState: 1))
                    return;
                if (!await EnsureGateGroup(runner, DoorPhase1Type, phase1Doors, p1Gates,
                    startLocked: !alreadyRetreated && !p2Defeated, lockedState: 1, unlockedState: 2))
                    return;
                if (!await EnsureGateGroup(runner, DoorPhase2Type, phase2Doors, p2Gates,
                    startLocked: false, lockedState: 2, unlockedState: 1))
                    return;
                if (exteriorGates.Count >= exteriorDoors.Count
                    && p1Gates.Count >= phase1Doors.Count
                    && p2Gates.Count >= phase2Doors.Count)
                    gatesInit = true;
            }

            if (cleaned && !doorsUnlocked)
                doorsUnlocked = await UnlockAllGates(runner);

            await StepRetreatSequence(runner, now);

            // Look up Phase 1 by remembered id first; scan only when missing.
            SpawnedMonster? p1 = null;
            if (p1Id != 0 && runner.Area.Monsters.TryGetValue(p1Id, out var cachedP1)
                && cachedP1.Hostile && cachedP1.Variety?.Id == Phase1)
            {
                p1 = cachedP1;
            }
            else
            {
                foreach (var pair in runner.Area.Monsters)
                {
                    if (pair.Value.Hostile && pair.Value.Variety?.Id == Phase1)
                    {
                        p1Id = pair.Key;
                        p1 = pair.Value;
                        break;
                    }
                }
            }

            if (p1 is not null)
            {
                p1Seen = true;
                p1.NoRewards = true;
                lastP1Pos = p1.Walk.Position(now);
                p1Level = p1.Level;
                if (p1Retreated)
                {
                    // Suppress Phase 1 AI once retreated; retire immediately if no staged retreat timer is running.
                    if (p1RetireAt == double.PositiveInfinity)
                    {
                        uint stranded = p1Id;
                        p1Id = 0;
                        await RetireMonsters(runner, [stranded]);
                    }
                }
                else if (Alive(p1))
                {
                    await StepPhase1(runner, p1, now);
                }
                else
                {
                    await CompletePhase1Retreat(runner, p1, lastP1Pos, p1.Level, now, castHide: false);
                }
            }
            else if (!p1Retreated && p1Seen)
            {
                // The body was removed/shattered before the next Step; still complete the retreat so doors open
                // and Phase 2 spawns instead of leaving the encounter stuck in Phase 1.
                await CompletePhase1Retreat(runner, null, lastP1Pos, p1Level, now, castHide: false);
            }

            // Look up Phase 2 AFTER Phase 1 retreat processing so a freshly spawned Phase 2 is seen immediately
            // and never mistaken for a defeated/missing Phase 2 body.
            SpawnedMonster? p2 = null;
            if (p2Id != 0 && runner.Area.Monsters.TryGetValue(p2Id, out var cachedP2)
                && cachedP2.Hostile && cachedP2.Variety?.Id == Phase2)
            {
                p2 = cachedP2;
            }
            else
            {
                foreach (var pair in runner.Area.Monsters)
                {
                    if (pair.Value.Hostile && pair.Value.Variety?.Id == Phase2)
                    {
                        p2Id = pair.Key;
                        p2 = pair.Value;
                        break;
                    }
                }
            }

            if (p2 is not null)
            {
                p2Seen = true;
                runner.Instance.SetState(Phase2SpawnedFlag);
                if (p1Level == 0) p1Level = p2.Level;
                if (Alive(p2))
                    await StepPhase2(runner, p2, now);
                else if (!cleaned)
                    await Cleanup(runner);
            }
            else if ((p2Seen || runner.Instance.HasState(Phase2SpawnedFlag)) && !cleaned)
            {
                await Cleanup(runner);
            }
            else if (p1Retreated && !cleaned && !runner.Instance.HasState(PhaseFlag(PhaseKey, 1)))
            {
                await EnsurePhase2Spawned(runner, lastP1Pos, p1Level, now);
            }

            if (p1Retreated && !cleaned)
                await StepCanyonGauntlet(runner, ResolveLevel(p1Level), now);

            await StepBurnGround(runner, p2 ?? p1, now);
        }

        async Task StepRetreatSequence(Player runner, double now)
        {
            if (now >= p1DoorUnlockAt)
            {
                if (LiveViewer(runner, area) is { } viewer)
                {
                    bool allUnlocked = true;
                    foreach (var g in exteriorGates)
                        if (!await TrySetGateLocked(viewer, g, false))
                            allUnlocked = false;
                    foreach (var g in p1Gates)
                        if (!await TrySetGateLocked(viewer, g, false))
                            allUnlocked = false;
                    if (allUnlocked)
                        p1DoorUnlockAt = double.PositiveInfinity;
                }
            }
            if (now >= p1RetireAt)
            {
                if (LiveViewer(runner, area) is { } viewer)
                {
                    p1RetireAt = double.PositiveInfinity;
                    uint retiring = p1RetiringId;
                    p1RetiringId = 0;
                    if (retiring != 0)
                    {
                        if (p1Id == retiring) p1Id = 0;
                        if (area.Monsters.TryGetValue(retiring, out var m))
                            SetInvulnerable(viewer, retiring, m, false, CannotBeDamagedBuff);
                        await RetireMonsters(viewer, [retiring]);
                    }
                }
            }
            if (now >= hellfireDaemonRetireAt)
            {
                if (LiveViewer(runner, area) is { } viewer)
                {
                    hellfireDaemonRetireAt = double.PositiveInfinity;
                    uint hid = hellfireDaemonId;
                    hellfireDaemonId = 0;
                    if (hid != 0)
                    {
                        retreatDaemons.Remove(hid);
                        if (area.Monsters.TryGetValue(hid, out var dm))
                            SetInvulnerable(viewer, hid, dm, false, CannotBeDamagedBuff);
                        await RetireMonsters(viewer, [hid]);
                    }
                }
            }
        }

        static byte ResolveLevel(byte level) =>
            level > 0 ? level : (byte)Math.Clamp(Game.Packs.For(Area)?.AreaLevel ?? 60, 1, 100);

        async Task StepPhase1(Player runner, SpawnedMonster boss, double now)
        {
            if (p1Retreated) return;
            SyncSavedPhases(runner.Instance, boss, PhaseKey, Phase1Thresholds);
            var pos = boss.Walk.Position(now);

            // 49% HP Canyon Retreat before the target gate: retreat must progress even if no player is in range.
            if (!p1Retreated && boss.LifePhases is { Completed: 0 } ph && ph.Begin(boss.Life, boss.MaxLife))
            {
                ph.Finish();
                await CompletePhase1Retreat(runner, boss, pos, boss.Level, now, castHide: true);
                return;
            }

            // The Valley of the Fire Drinker entrance sits ~132 cells east of mapboss1WG; engage across the arena.
            var target = NearestLivingTarget(runner, pos, now, maxRange: 160, awakeId: p1Id);
            if (target is null)
            {
                foreach (var g in exteriorGates) await SetGateLocked(runner, g, false);
                return;
            }

            foreach (var g in exteriorGates) await SetGateLocked(runner, g, true);

            if (!p1Init)
            {
                p1Init = true;
                lastBossPos = pos;
                boss.Aggro = true;
                boss.NoRewards = true;
                MarkStarted(runner.Instance, PhaseKey);
                await BindEffects(runner, p1Id, boss, Phase1Effects);
                await EnsureBossBar(runner, p1Id, boss);
                nextHoofAt = now + 0.8;
                nextUpheavalAt = now + 4.5;
                nextLeapAt = now + 7.5;
                Console.WriteLine($"[gateway] Abberath Phase 1 controller active for 0x{p1Id:x}");
            }
            else
            {
                boss.Target = target;
                await EnsureBossBar(runner, p1Id, boss);
            }

            await LeaveHoofTrail(runner, p1Id, boss, pos, now);
            if (!CanAct(boss, now)) return;
            await StepCommonAbberathSkills(runner, p1Id, boss, target, phase2: false, now);
        }

        async Task EnsurePhase2Spawned(Player runner, (int X, int Y) fromPos, byte level, double now)
        {
            if (now < nextP2SpawnAt || runner.Instance.HasState(PhaseFlag(PhaseKey, 1))
                || runner.Instance.HasState(Phase2SpawnedFlag))
                return;
            foreach (var m in runner.Area.Monsters.Values)
            {
                if (m.Variety?.Id == Phase2)
                {
                    p2Seen = true;
                    runner.Instance.SetState(Phase2SpawnedFlag);
                    nextP2SpawnAt = 0;
                    return;
                }
            }
            nextP2SpawnAt = now + 2.0;
            level = ResolveLevel(level);
            var anchor = fromPos;
            if (anchor == default)
            {
                Player? chosen = null;
                foreach (var p in runner.Instance.PlayersSnapshot)
                {
                    if (!ReferenceEquals(p.Instance, runner.Instance) || p.Closed || p.LeavingArea || !p.Connection.PlayerSent) continue;
                    if (p.PlayerLife > 0 && !p.Paused) { chosen = p; break; }
                    chosen ??= p;
                }
                if (chosen is not null) anchor = chosen.Walk.Position(now);
            }
            if (anchor == default)
            {
                if (arenaMiddles.Count > 0) anchor = arenaMiddles[0];
                else return;
            }
            if (Game.Monsters.Find(Phase2) is { Supported: true, Id: Phase2 } v2)
            {
                var p2Spot = PickPhase2Spot(runner, anchor);
                int p2LifePercent = SavedPhase2LifePercent(runner.Instance);
                uint id = await Game.SpawnMonster(runner, v2, level, MonsterRarity.Unique, p2Spot.X, p2Spot.Y,
                    lifePercent: p2LifePercent, instanceOwned: true,
                    owned: (_, m) => { m.Aggro = true; m.EntranceGrace = false; },
                    ownedCurrent: () => !stopped && !cleaned && ReferenceEquals(runner.Area, area));
                if (stopped || cleaned) return;
                if (id != 0)
                {
                    p2Id = id;
                    p2Seen = true;
                    runner.Instance.SetState(Phase2SpawnedFlag);
                    nextP2SpawnAt = 0;
                    return;
                }
            }
            Console.WriteLine("[gateway] Abberath Phase 2 spawn failed; retrying");
        }

        static int SavedPhase2LifePercent(InstanceState instance) =>
            instance.ContentState.TryGetValue(Phase2LifePercentKey, out var raw)
            && int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int pct)
                ? Math.Clamp(pct, 1, 99)
                : DefaultPhase2LifePercent;

        async Task CompletePhase1Retreat(Player runner, SpawnedMonster? boss, (int X, int Y) pos, byte level,
            double now, bool castHide)
        {
            if (p1Retreated) return;
            p1Retreated = true;
            // Preserve Phase 1's remaining life fraction across the canyon handoff (persisted across reload/re-entry).
            int lifePct = boss is { MaxLife: > 0, Life: > 0 }
                ? Math.Clamp((int)Math.Round(boss.Life * 100.0 / boss.MaxLife), 1, 99)
                : DefaultPhase2LifePercent;
            runner.Instance.ContentState[Phase2LifePercentKey] = lifePct.ToString(CultureInfo.InvariantCulture);
            MarkPhaseCompleted(runner.Instance, PhaseKey, 0);

            // Arm unlock and retirement timers BEFORE any awaits so an output throw mid-retreat cannot soft-lock
            // DoorAbberathPhase1 or leave Phase 1 stranded in the canyon.
            uint retiringP1 = p1Id;
            bool stagedHide = castHide && boss is not null;
            p1DoorUnlockAt = stagedHide ? now + 0.6 : now;
            if (retiringP1 != 0)
            {
                p1RetiringId = retiringP1;
                p1RetireAt = stagedHide ? now + 0.8 : now;
                p1Id = 0;
            }

            byte resolvedLevel = ResolveLevel(level);
            if (stagedHide)
            {
                SetInvulnerable(runner, retiringP1, boss!, true, CannotBeDamagedBuff);
                await SetMonsterTransition(runner, retiringP1, boss!, 3,
                    $"0x02bc Abberath Phase 1 0x{retiringP1:x} retreats (Transitionable -> 3)");
                if (stopped || cleaned) return;
                await CastHideRetreat(runner, retiringP1, boss!, pos, now);
                if (stopped || cleaned) return;
                await SpawnTimedEffect(runner, effects, pos, JumpOutArt, now + 1.6, scale: 1.3f);
                if (stopped || cleaned) return;

                // Spawn AbberathHellfireDaemon (MV 6019) casting AbberathFireBombBarrage[6137] during retreat.
                uint hid = await SpawnAdd(runner, HellfireDaemon, resolvedLevel, pos, retiringP1,
                    track: retreatDaemons, friendly: false, entranceGrace: false, rarity: MonsterRarity.Normal,
                    ownedCurrent: () => !stopped && !cleaned, unrisen: null, scripted: true,
                    onAdmitted: mid =>
                    {
                        hellfireDaemonId = mid;
                        hellfireDaemonRetireAt = now + 2.2;
                        if (area.Monsters.TryGetValue(mid, out var admitted))
                        {
                            admitted.ExcludedFromRemaining = true;
                            admitted.NonTargetable = admitted.ProjectileUntargetable = true;
                        }
                    });
                if (stopped || cleaned) return;
                if (hid != 0 && area.Monsters.TryGetValue(hid, out var hdm))
                {
                    hdm.ExcludedFromRemaining = true;
                    hdm.NonTargetable = hdm.ProjectileUntargetable = true;
                    SetInvulnerable(runner, hid, hdm, true, CannotBeDamagedBuff);
                    await BindEffects(runner, hid, hdm, [HellfireDaemonBarrage]);
                    if (stopped || cleaned) return;
                    await CastAction(runner, hid, hdm, HellfireDaemonBarrage, pos, 1.5, now,
                        "[Abberath] Retreat Hellfire Daemon", targetObjectId: hid, attackInPlace: true);
                    if (stopped || cleaned) return;
                }

                foreach (var g in exteriorGates)
                {
                    await TrySetGateLocked(runner, g, false);
                    if (stopped || cleaned) return;
                }
            }
            else
            {
                bool allUnlocked = true;
                foreach (var g in exteriorGates)
                {
                    if (!await TrySetGateLocked(runner, g, false)) allUnlocked = false;
                    if (stopped || cleaned) return;
                }
                foreach (var g in p1Gates)
                {
                    if (!await TrySetGateLocked(runner, g, false)) allUnlocked = false;
                    if (stopped || cleaned) return;
                }
                if (allUnlocked) p1DoorUnlockAt = double.PositiveInfinity;
            }

            // Fallback ambush only when boss_connector.arm GauntletGoatSpawner placements are absent.
            if (!hasAuthoredGauntlet)
            {
                await SpawnGoatAmbush(runner, resolvedLevel, pos, goatSpawners, count: 5);
                if (stopped || cleaned) return;
            }

            // Spawn Abberath2 in bossphase2.arm if not already present.
            await EnsurePhase2Spawned(runner, pos, resolvedLevel, now);
            if (stopped || cleaned) return;

            Console.WriteLine(
                $"[gateway] Abberath Phase 1 retreated at {lifePct}% HP; retreat daemon & canyon gauntlet armed");
        }

        async Task StepCanyonGauntlet(Player runner, byte level, double now)
        {
            if (pendingGauntletSpawners.Count == 0 && cliffBombSpots.Count == 0) return;
            if (now < nextGauntletScanAt) return;

            livingPlayerPositions.Clear();
            foreach (var p in runner.Frames.Players())
            {
                if (p.Closed || p.LeavingArea || !p.Connection.PlayerSent
                    || !ReferenceEquals(p.Instance, runner.Instance))
                    continue;
                if (p.PlayerLife > 0 && !p.Paused && !Formulas.InGracePeriod(p))
                    livingPlayerPositions.Add(p.Walk.Position(now));
            }
            if (livingPlayerPositions.Count == 0)
            {
                nextGauntletScanAt = now + 0.4;
                return;
            }

            bool spawnedAny = false;
            var startInstance = runner.Instance;
            if (pendingGauntletSpawners.Count > 0 && now >= nextGauntletWaveAt)
            {
                gauntletAdds.RemoveWhere(id => !area.Monsters.TryGetValue(id, out var m) || !Alive(m));
                int budget = Math.Min(MaxGauntletWavePerStep, MaxLivingGauntletAdds - gauntletAdds.Count);
                if (budget > 0)
                {
                    for (int wave = 0; wave < budget && pendingGauntletSpawners.Count > 0; wave++)
                    {
                        int bestIdx = -1;
                        double bestDist = 82.0;
                        for (int i = 0; i < pendingGauntletSpawners.Count; i++)
                        {
                            var sp = pendingGauntletSpawners[i];
                            double minDist = double.PositiveInfinity;
                            for (int pi = 0; pi < livingPlayerPositions.Count; pi++)
                            {
                                double d = Distance(livingPlayerPositions[pi], (sp.X, sp.Y));
                                if (d < minDist) minDist = d;
                            }
                            if (minDist <= bestDist) { bestDist = minDist; bestIdx = i; }
                        }
                        if (bestIdx < 0) break;
                        var chosen = pendingGauntletSpawners[bestIdx];
                        if (startInstance.HasState(chosen.Flag))
                        {
                            pendingGauntletSpawners.RemoveAt(bestIdx);
                            continue;
                        }
                        if (stopped || cleaned) break;
                        var viewer = LiveViewer(runner, area);
                        if (viewer is null) break;
                        uint aid = await SpawnAdd(viewer, GoatGauntlet, level, (chosen.X, chosen.Y),
                            p2Id != 0 ? p2Id : p1Id, gauntletAdds,
                            ownedCurrent: () => !stopped && !cleaned && ReferenceEquals(viewer.Area, area));
                        if (stopped || cleaned) break;
                        if (aid == 0) { nextGauntletWaveAt = now + 1.5; break; }
                        startInstance.SetState(chosen.Flag);
                        pendingGauntletSpawners.RemoveAt(bestIdx);
                        spawnedAny = true;
                    }
                    if (spawnedAny) nextGauntletWaveAt = now + 1.5;
                }
            }

            bool daemonActed = false;
            for (int ci = 0; ci < cliffBombSpots.Count; ci++)
            {
                if (stopped || cleaned) break;
                var spot = cliffBombSpots[ci];
                double nearestDist = double.PositiveInfinity;
                (int X, int Y) nearestPos = default;
                for (int pi = 0; pi < livingPlayerPositions.Count; pi++)
                {
                    double d = Distance(livingPlayerPositions[pi], spot);
                    if (d < nearestDist) { nearestDist = d; nearestPos = livingPlayerPositions[pi]; }
                }
                if (nearestDist > 85) continue;

                if (!cliffDaemons.TryGetValue(spot, out var daemon)
                    || !runner.Area.Monsters.TryGetValue(daemon.Id, out var dm) || !Alive(dm))
                {
                    uint did = await SpawnAdd(runner, CliffBombDaemon, level, spot, p2Id != 0 ? p2Id : p1Id,
                        gauntletDaemons, friendly: false, entranceGrace: false, rarity: MonsterRarity.Normal,
                        ownedCurrent: () => !stopped && !cleaned, unrisen: null, scripted: true,
                        onAdmitted: mid =>
                        {
                            cliffDaemons[spot] = new CliffDaemonState(mid, now + 1.0 + Rng.NextDouble() * 0.8);
                            if (area.Monsters.TryGetValue(mid, out var admitted))
                            {
                                admitted.ExcludedFromRemaining = true;
                                admitted.NonTargetable = admitted.ProjectileUntargetable = true;
                            }
                        });
                    if (stopped || cleaned) break;
                    if (did == 0 || !runner.Area.Monsters.TryGetValue(did, out dm)) continue;
                    dm.ExcludedFromRemaining = true;
                    dm.NonTargetable = dm.ProjectileUntargetable = true;
                    SetInvulnerable(runner, did, dm, true, CannotBeDamagedBuff);
                    await BindEffects(runner, did, dm, [CliffBombFirestorm]);
                    if (stopped || cleaned) break;
                    if (cliffDaemons.TryGetValue(spot, out var spawned)) spawned.EffectsBound = true;
                    daemonActed = true;
                    continue;
                }
                if (!daemon.EffectsBound)
                {
                    SetInvulnerable(runner, daemon.Id, dm, true, CannotBeDamagedBuff);
                    await BindEffects(runner, daemon.Id, dm, [CliffBombFirestorm]);
                    if (stopped || cleaned) break;
                    daemon.EffectsBound = true;
                }

                if (nearestDist > 72 || now < daemon.NextBombAt || !CanAct(dm, now)) continue;
                daemon.NextBombAt = now + 3.8 + Rng.NextDouble() * 1.4;
                var drop = RingSpot(runner, nearestPos, Rng.NextDouble() * Math.Tau, Rng.Next(0, 9));
                if (await CastAction(runner, daemon.Id, dm, CliffBombFirestorm, drop, 1.8, now,
                    "[Abberath] Cliff Bomb") is { } gen)
                {
                    if (stopped || cleaned) break;
                    daemonActed = true;
                    var atk = ElementalSpellAttack(dm, DamageType.Fire, 0.85, 10);
                    for (int s = 0; s < 3; s++)
                    {
                        if (stopped || cleaned) break;
                        var burst = s == 0 ? drop : RingSpot(runner, drop, Rng.NextDouble() * Math.Tau, 6);
                        double impactAt = now + 0.65 + s * 0.4;
                        await SpawnTimedEffect(runner, effects, burst, FireballSmallArt, impactAt + 0.1, scale: 1.0f);
                        if (stopped || cleaned) break;
                        hits.Add(new(impactAt, daemon.Id, dm, burst, 10.0, atk, gen, CliffBombArt, 1.1f));
                    }
                }
            }

            if (!spawnedAny && !daemonActed)
                nextGauntletScanAt = now + 0.4;
        }

        // AbberathHide[6753] (ActionType 704, ActiveSkillTargetTypes=[15]): OnStart dereferences targetEntity+0x8
        // (ObjectType) unchecked to collect matching AbberathJumpOut markers. Only send 6753 with a bound marker id.
        async Task CastHideRetreat(Player runner, uint actorId, SpawnedMonster boss, (int X, int Y) pos, double now)
        {
            if (actorId == 0 || jumpOutMarkers.Count == 0) return;
            if (!jumpOutMarkersBound)
                jumpOutMarkersBound = await BindSceneMarkers(runner, jumpOutMarkers, "[Abberath] jump-out marker");
            if (stopped || cleaned) return;
            // Do not emit 0x01ab (WorldOrder.First) targeting a marker created in the same lockstep frame (0x02bb WorldOrder.Last).
            var marker = jumpOutMarkers
                .Where(m => Game.Scenes(runner).Contains(m.Id) && !runner.Area.Delta.HasCreateFor(m.Id, runner))
                .MinBy(m => Distance(pos, (m.X, m.Y)));
            if (marker is null) return;
            await CastAction(runner, actorId, boss, 6753, (marker.X, marker.Y), 1.0, now,
                "[Abberath] Hide & retreat", targetObjectId: marker.Id);
        }

        async Task StepPhase2(Player runner, SpawnedMonster boss, double now)
        {
            var pos = boss.Walk.Position(now);
            if (!p2Init)
            {
                p2Init = true;
                lastBossPos = pos;
                boss.Aggro = true;
                boss.EntranceGrace = false;
                await BindEffects(runner, p2Id, boss, Phase2Effects);
                await EnsureBossBar(runner, p2Id, boss);
                nextHoofAt = now + 0.8;
                nextUpheavalAt = now + 4.0;
                nextLeapAt = now + 7.0;
                nextHellfireAt = now + 5.5;
                nextAddAt = now + 11.0;
                Console.WriteLine($"[gateway] Abberath Phase 2 controller active for 0x{p2Id:x}");
            }
            else
            {
                await EnsureBossBar(runner, p2Id, boss);
            }

            // The Valley of the Soul Drinker entrance sits ~162 cells west of mapboss2WG; engage across the arena.
            var target = NearestLivingTarget(runner, pos, now, maxRange: 165, awakeId: p2Id);
            if (target is null)
            {
                foreach (var g in p2Gates) await SetGateLocked(runner, g, false);
                foreach (var g in exteriorGates) await SetGateLocked(runner, g, false);
                return;
            }
            boss.Target = target;

            foreach (var g in p2Gates) await SetGateLocked(runner, g, true);
            foreach (var g in exteriorGates) await SetGateLocked(runner, g, true);
            await LeaveHoofTrail(runner, p2Id, boss, pos, now);
            if (!CanAct(boss, now)) return;

            // Phase 2 sweeping AbberathHellfireBarrageA..E [6140..6144]:
            // target a bound MeteorShowerAITarget{lane+1} marker by id and drop impacts on MeteorShowerMarker{lane+1}.
            if (now >= nextHellfireAt)
            {
                nextHellfireAt = now + 9.5;
                int lane = hellfirePattern++ % 5;
                int effect = 6140 + lane;
                var aim = target.Walk.Position(now);
                var aiMarker = meteorAiMarkersByLane[lane].FirstOrDefault(m =>
                    Game.Scenes(runner).Contains(m.Id) && !runner.Area.Delta.HasCreateFor(m.Id, runner));
                var castPos = aiMarker is not null ? (aiMarker.X, aiMarker.Y) : aim;
                var laneImpacts = meteorImpactByLane[lane];
                int dropCount = laneImpacts.Count > 0 ? Math.Min(8, laneImpacts.Count) : 5;
                // Cover the last meteor so the next action cannot bump ActionGeneration and drop it.
                double castHold = Math.Max(1.8, 0.9 + dropCount * 0.18);
                if (await CastAction(runner, p2Id, boss, effect, castPos, castHold, now,
                    $"[Abberath2] Hellfire Barrage {effect}", targetObjectId: aiMarker?.Id) is { } gen)
                {
                    var atk = ElementalSpellAttack(boss, DamageType.Fire, 1.15, 11);
                    double sweepAngle = Math.Atan2(aim.Y - pos.Y, aim.X - pos.X);
                    double perpX = -Math.Sin(sweepAngle), perpY = Math.Cos(sweepAngle);
                    for (int i = 0; i < dropCount; i++)
                    {
                        var drop = laneImpacts.Count > 0
                            ? laneImpacts[(i * laneImpacts.Count) / dropCount]
                            : meteorFallbackSpots.Count > 0
                                ? meteorFallbackSpots[i % meteorFallbackSpots.Count]
                                : WalkableNear(runner, (
                                    (int)Math.Round(aim.X + perpX * ((i - 2) * 9)),
                                    (int)Math.Round(aim.Y + perpY * ((i - 2) * 9))));
                        await SpawnTimedEffect(runner, effects, drop, FireballSmallArt,
                            now + 0.9 + i * 0.18, scale: 1.15f);
                        hits.Add(new(now + 0.85 + i * 0.18, p2Id, boss, drop, 10.5, atk, gen, CliffBombArt, 1.15f));
                    }
                    return;
                }
            }

            if (now >= nextAddAt)
            {
                nextAddAt = now + 16.0;
                int living = adds.Count(id => runner.Area.Monsters.TryGetValue(id, out var m) && Alive(m));
                if (living < 4)
                    await SpawnGoatAmbush(runner, boss.Level, pos, p2GoatSpawners, count: 2);
            }

            await StepCommonAbberathSkills(runner, p2Id, boss, target, phase2: true, now);
        }

        async Task StepCommonAbberathSkills(Player runner, uint id, SpawnedMonster boss, Player target, bool phase2, double now)
        {
            var pos = boss.Walk.Position(now);
            var aim = target.Walk.Position(now);
            double dist = Distance(pos, aim);

            // AbberathLeapSlam[808]
            if (now >= nextLeapAt && dist is >= 14 and <= 54)
            {
                nextLeapAt = now + (phase2 ? 8.5 : 10.0);
                var landing = WalkableNear(runner, aim);
                if (await CastAction(runner, id, boss, 808, landing, 1.25, now, "[Abberath] Leap Slam") is { } gen)
                {
                    boss.Walk.Teleport(landing.X, landing.Y, now);
                    await Output.SendWorldRecord(runner, id, InstanceProtocol.Teleport(id, landing.X, landing.Y, worldZ: InstanceProtocol.FollowTerrainZ), null);
                    await SpawnTimedEffect(runner, effects, landing, JumpOutArt, now + 1.1, scale: 1.15f);
                    hits.Add(new(now + 0.7, id, boss, landing, 15,
                        HybridAttack(boss, DamageType.Fire, 0.9, 0.75, 15), gen, FireballBigArt, 1.25f));
                    return;
                }
            }

            // AbberathMeteorUpheaval[6748]
            if (now >= nextUpheavalAt && dist <= 52)
            {
                nextUpheavalAt = now + (phase2 ? 6.0 : 7.5);
                if (await CastAction(runner, id, boss, 6748, aim, 1.35, now, "[Abberath] Meteor Upheaval") is { } gen)
                {
                    var atk = ElementalSpellAttack(boss, DamageType.Fire, 1.05, 11);
                    for (int s = 1; s <= 4; s++)
                    {
                        var burst = UpheavalPosition(runner, pos, aim, s);
                        await SpawnTimedEffect(runner, effects, burst, FireballSmallArt, now + 0.55 + s * UpheavalInterval, scale: 1.0f);
                        hits.Add(new(now + 0.5 + s * UpheavalInterval, id, boss, burst, UpheavalBaseRadius, atk, gen, CliffBombArt, 1.05f));
                    }
                    return;
                }
            }

            nextChaseAt = await StepChaseOrMelee(runner, id, boss, target, now, nextChaseAt, hits, meleeScale: 1.05);
        }

        async Task LeaveHoofTrail(Player runner, uint id, SpawnedMonster boss, (int X, int Y) pos, double now)
        {
            if (now < nextHoofAt || Distance(pos, lastBossPos) < 4) return;
            lastBossPos = pos;
            nextHoofAt = now + 0.75;
            if (hoofBurns.Count >= 14) return;
            await SpawnTimedEffect(runner, effects, pos, HoofArt, now + 4.5, scale: 0.95f);
            hoofBurns.Add(new(pos, now + 4.5, 7.5));
            // Abberath's Fury fiery step explosion
            var atk = ElementalSpellAttack(boss, DamageType.Fire, 0.55, 8);
            foreach (var p in runner.Frames.Players())
            {
                if (p.Closed || p.LeavingArea || !p.Connection.PlayerSent
                    || !ReferenceEquals(p.Instance, runner.Instance))
                    continue;
                if (p.PlayerLife == 0 || p.Paused || Formulas.InGracePeriod(p)) continue;
                try
                {
                    await ArenaHazards.Hit(p, id, boss, atk, at => Distance(at, pos) <= 8,
                        () => !stopped && Alive(boss));
                }
                catch (Exception ex) when (ErebixDarkness.IsOutputFailure(p, ex)) { }
            }
        }

        async Task StepBurnGround(Player runner, SpawnedMonster? source, double now)
        {
            if (hoofBurns.Count == 0 || source is null)
            {
                foreach (var p in runner.Frames.Players())
                    if (!p.Closed && !p.LeavingArea && p.Connection.PlayerSent
                        && ReferenceEquals(p.Instance, runner.Instance)
                        && encounter.TryExposure(p, out var e))
                        e.Last = double.NaN;
                return;
            }
            var (min, max) = Game.Monsters.BaseDamage(source.Variety!, source.Level) ?? (25, 35);
            double burnDps = (min + max) * 0.45;
            foreach (var p in runner.Frames.Players())
            {
                if (p.Closed || p.LeavingArea || !p.Connection.PlayerSent
                    || !ReferenceEquals(p.Instance, runner.Instance))
                    continue;
                if (p.PlayerLife == 0 || p.Paused || Formulas.InGracePeriod(p)) continue;
                var exp = encounter.ExposureFor(p);
                try
                {
                    await ArenaHazards.Ground(p, exp, now, (at, _) =>
                    {
                        for (int i = 0; i < hoofBurns.Count; i++)
                            if (Distance(at, hoofBurns[i].At) <= hoofBurns[i].Radius)
                                return DamagePacket.Of(DamageType.Fire, burnDps, burnDps);
                        return DamagePacket.Empty;
                    }, () => !stopped);
                }
                catch (Exception ex) when (ErebixDarkness.IsOutputFailure(p, ex)) { }
            }
        }

        (int X, int Y) PickPhase2Spot(Player runner, (int X, int Y) p1Pos)
        {
            if (runner.LaterFormPoints.TryGetValue(Phase2, out var formPt))
                return WalkableNear(runner, formPt);
            var anchor = p1Pos == default && arenaMiddles.Count > 0 ? arenaMiddles[0] : p1Pos;
            var farthest = arenaMiddles.OrderByDescending(m => Distance(m, anchor)).FirstOrDefault();
            if (farthest != default && Distance(farthest, anchor) > 25)
                return WalkableNear(runner, farthest);
            return RingSpot(runner, anchor, 0, 20);
        }

        async Task SpawnGoatAmbush(Player runner, byte level, (int X, int Y) fallback, List<(int X, int Y)> spawners, int count)
        {
            var rng = Rng;
            for (int i = 0; i < count; i++)
            {
                var spot = spawners.Count > 0
                    ? spawners[rng.Next(spawners.Count)]
                    : RingSpot(runner, fallback, rng.NextDouble() * Math.Tau, 18);
                string kind = (i % 3) == 0 ? GoatShaman : GoatLeaper;
                await SpawnAdd(runner, kind, level, spot, p2Id != 0 ? p2Id : p1Id, adds,
                    ownedCurrent: () => !stopped && !cleaned);
            }
        }

        async Task<bool> EnsureGateGroup(Player runner, string doorType, List<GlyphQuest.Placement> placements,
            List<ArenaGate> group, bool startLocked, byte lockedState, byte unlockedState)
        {
            foreach (var gp in placements)
            {
                if (stopped) return false;
                bool tracked = false;
                for (int i = 0; i < group.Count; i++)
                    if (group[i].X == gp.X && group[i].Y == gp.Y) { tracked = true; break; }
                if (tracked) continue;
                var viewer = LiveViewer(runner, area);
                if (viewer is null) return false;
                if (await CreateOrAdoptGate(viewer, doorType, gp,
                    startLocked: startLocked, lockedState: lockedState, unlockedState: unlockedState) is not { } g)
                    continue;
                if (stopped) return false;
                bool exists = false;
                for (int i = 0; i < group.Count; i++)
                    if (group[i].Id == g.Id || (group[i].X == g.X && group[i].Y == g.Y)) { exists = true; break; }
                if (!exists)
                {
                    group.Add(g);
                    allGates.Add(g);
                }
            }
            return !stopped;
        }

        async Task<bool> UnlockAllGates(Player runner)
        {
            var viewer = LiveViewer(runner, area);
            if (viewer is null) return false;
            bool ok = true;
            foreach (var g in exteriorGates)
                if (!await TrySetGateLocked(viewer, g, false)) ok = false;
            foreach (var g in p1Gates)
                if (!await TrySetGateLocked(viewer, g, false)) ok = false;
            foreach (var g in p2Gates)
                if (!await TrySetGateLocked(viewer, g, false)) ok = false;
            return ok;
        }

        async Task Cleanup(Player runner)
        {
            cleaned = true;
            p1DoorUnlockAt = double.PositiveInfinity;
            p1RetireAt = double.PositiveInfinity;
            hellfireDaemonRetireAt = double.PositiveInfinity;
            MarkPhaseCompleted(runner.Instance, PhaseKey, 1);
            hits.Clear();
            hoofBurns.Clear();
            doorsUnlocked = await UnlockAllGates(runner);
            List<uint> toRetire = [.. adds, .. gauntletAdds, .. gauntletDaemons, .. retreatDaemons];
            foreach (uint did in gauntletDaemons)
                if (runner.Area.Monsters.TryGetValue(did, out var dm))
                    SetInvulnerable(runner, did, dm, false, CannotBeDamagedBuff);
            foreach (uint rid in retreatDaemons)
                if (runner.Area.Monsters.TryGetValue(rid, out var rdm))
                    SetInvulnerable(runner, rid, rdm, false, CannotBeDamagedBuff);
            if (hellfireDaemonId != 0)
            {
                if (!retreatDaemons.Contains(hellfireDaemonId))
                {
                    if (runner.Area.Monsters.TryGetValue(hellfireDaemonId, out var hdm))
                        SetInvulnerable(runner, hellfireDaemonId, hdm, false, CannotBeDamagedBuff);
                    toRetire.Add(hellfireDaemonId);
                }
                hellfireDaemonId = 0;
            }
            uint retiringP1 = p1RetiringId;
            if (retiringP1 != 0)
            {
                if (runner.Area.Monsters.TryGetValue(retiringP1, out var rm1))
                    SetInvulnerable(runner, retiringP1, rm1, false, CannotBeDamagedBuff);
                toRetire.Add(retiringP1);
                p1RetiringId = 0;
            }
            if (p1Id != 0 && p1Id != retiringP1)
            {
                if (runner.Area.Monsters.TryGetValue(p1Id, out var m1))
                    SetInvulnerable(runner, p1Id, m1, false, CannotBeDamagedBuff);
                toRetire.Add(p1Id);
                p1Id = 0;
            }
            else
            {
                p1Id = 0;
            }
            await RetireMonsters(runner, toRetire);
            adds.Clear();
            gauntletAdds.Clear();
            gauntletDaemons.Clear();
            retreatDaemons.Clear();
            cliffDaemons.Clear();
            await ClearAllEffects(runner, effects);
            foreach (var p in runner.Frames.Players())
                if (!p.Closed && !p.LeavingArea && p.Connection.PlayerSent
                    && ReferenceEquals(p.Instance, runner.Instance)
                    && encounter.TryExposure(p, out var e))
                    e.Last = double.NaN;
            Console.WriteLine("[gateway] Abberath defeated; canyon doors unlocked and hazards cleared");
        }
    }
}
