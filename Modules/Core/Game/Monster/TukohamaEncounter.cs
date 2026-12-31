using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Act6To8Driver;
using static CampaignBossHelpers;
using static Program;

/// <summary>
/// Act 6 — The Karui Fortress (<c>2_6_5</c>) Tukohama, Karui God of War encounter controller:
/// <list type="bullet">
/// <item>Waits for a living player to enter/wake the arena before activating: sends <c>Transitionable</c> state 2 on
/// <c>Tukohama</c> (triggering native <c>TukohamaIntro</c>), transitions both <c>AnimateReversible</c> arena doors
/// (<c>state 2</c> locked on start, <c>state 1</c> unlocked on victory), and binds all 8 authored
/// <c>BossTargetMarkerSerialized</c> markers.</item>
/// <item>Single invulnerable central <c>TukohamaPuiTotemBeam[5789]</c> rotating Scorching Ray at
/// <c>BeamTotemSpawner</c>.</item>
/// <item>Marker-driven offensive waves: <c>SummonTukohamaPuiTotemMinionMarker[5373]</c> →
/// <c>PuiTotemTukohamaMinionMarker[4254]</c> → 3× <c>PuiTotemTukohamaMinion[4255]</c> Rage totems, grouped 4×
/// <c>TukohamaSunderTotem[5792]</c>, and grouped 4× <c>TukohamaSlamTotem[5795]</c> with <c>Transitionable</c> 2 → 3
/// telegraph/slam sequences.</item>
/// <item><b>50% HP Invulnerability Phase</b>: <c>CampaignBossHelpers.SetInvulnerable</c> + <c>tukohama_shield</c> (848),
/// summoning 4× tethered <c>TukohamaShieldTotem[5793]</c> (<i>Tukohama's Protection</i>) at
/// <c>ShieldingTotemSpawner</c> markers that must be destroyed to drop Tukohama's shield and resume damage
/// (persisted via <c>SyncSavedPhases</c>).</item>
/// </list>
/// </summary>
internal sealed class TukohamaEncounter : IEncounter
{
    public const string Area = "2_6_5";
    public const string Boss = "Metadata/Monsters/Tukohama/Tukohama";                              // MV 5783
    public const string RageMarker = "Metadata/Monsters/Totems/PuiTotemTukohamaMinionMarker";      // MV 4254
    public const string RageTotem = "Metadata/Monsters/Totems/PuiTotemTukohamaMinion";             // MV 4255
    public const string BeamTotem = "Metadata/Monsters/Totems/TukohamaPuiTotemBeam";               // MV 5789
    public const string SunderTotem = "Metadata/Monsters/Tukohama/TukohamaSunderTotem";            // MV 5792
    public const string ShieldTotem = "Metadata/Monsters/Tukohama/TukohamaShieldTotem";            // MV 5793
    public const string SlamTotem = "Metadata/Monsters/Tukohama/TukohamaSlamTotem";                // MV 5795

    const string PhaseKey = "Tukohama";
    const string DoorType = "Metadata/MiscellaneousObjects/AnimateReversible";
    const string TargetMarkerType = "Metadata/MiscellaneousObjects/BossTargetMarkerSerialized";
    const string MarkerPrefix = "TukohamaMarker/";
    static readonly int[] PhaseThresholds = [50];
    const int SummonRageMarker = 5373, Sunder = 6664, Slam = 6665;
    const int RageMarkerSummon = 5374, RageTotemMortar = 5380, SunderTotemSlam = 6667;
    const ushort DefaultShavronnePossessSkill = 0x12a2; // ActionTypes ShavronnePossess HASH16 (21154) & 0x3fff
    static readonly int[] BossEffects = [406, SummonRageMarker, 5302, Sunder, Slam];

    static ushort ShavronnePossessSkill(Player runner) =>
        Game.SkillsFor(runner).ActionSkillId("ShavronnePossess") ?? DefaultShavronnePossessSkill;

    const ushort ShieldBuffRow = 848; // tukohama_shield

    const ushort ShieldBeam = 44, FireBeam = 48; // MiscBeams
    const string SunderSurgeArt = "Metadata/Effects/Spells/monsters_effects/tukohama_e/sunder_surge.ao";
    const string FireQuakeArt = "Metadata/Effects/Spells/monsters_effects/tukohama_e/totemsunder/firequake_01_slam.ao";
    const string SlamMarkerArt = "Metadata/Effects/Spells/monsters_effects/tukohama_e/totemslam/marker.ao";
    const string TotemSlamArt = "Metadata/Effects/Spells/monsters_effects/tukohama_e/totemslam/tukohama_totemslam.ao";
    const string CircleSlamArt = "Metadata/Effects/Spells/monsters_effects/tukohama_e/circleslam_surge.ao";

    // Per-instance fight: the host owns one encounter object for the area instance.
    readonly EncounterContext context;
    Fight? fight;

    public TukohamaEncounter(EncounterContext context) => this.context = context;

    EncounterRng Rng => context.Rng;

    public bool NeedsBind => fight is { HasGates: true };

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
    }

    static bool Current(Player player) =>
        player.Layout.Id == Area && Game.CurrentGameWork && player.Connection.PlayerSent
        && !player.Closed && !player.LeavingArea && !player.Paused;

    static bool HasBoss(Player player)
    {
        foreach (var m in player.Area.Monsters.Values)
            if (m.Hostile && m.Variety?.Id == Boss)
                return true;
        return false;
    }

    sealed record PendingWaveSpawn(double At, bool IsSlam, (int X, int Y) Spot);
    sealed class SunderTotemState(uint id, double nextFireAt, double expireAt)
    {
        public readonly uint Id = id;
        public double NextFireAt = nextFireAt;
        public readonly double ExpireAt = expireAt;
    }
    sealed class SlamTotemState(uint id, double slamAt, double expireAt, int stage = 0)
    {
        public readonly uint Id = id;
        public double SlamAt = slamAt;
        public readonly double ExpireAt = expireAt;
        // 0 = awaiting ShavronnePossess + state 2, 1 = awaiting melee 406 + state 3, 2 = slammed
        public int Stage = stage;
    }
    sealed record TimedRetire(uint Id, double At);

    sealed class Fight
    {
        readonly TukohamaEncounter encounter;
        readonly GameArea area;
        readonly InstanceWorld world;
        EncounterRng Rng => encounter.Rng;
        readonly List<GlyphQuest.Placement> doorPlacements;
        readonly List<ArenaMarker> targetMarkers;
        readonly List<(int X, int Y)> beamSpots;
        readonly List<(int X, int Y)> shieldSpots;
        readonly (int X, int Y)? cachedMiddle;

        readonly List<ArenaGate> doors = [];
        readonly List<TimedEffect> effects = [];
        readonly List<ScheduledHit> hits = [];
        readonly HashSet<uint> rageMarkers = [];
        readonly HashSet<uint> rageTotems = [];
        readonly HashSet<uint> sunderTotems = [];
        readonly HashSet<uint> slamTotems = [];
        readonly HashSet<uint> shieldTotems = [];
        readonly HashSet<uint> beamTotems = [];
        readonly List<PendingWaveSpawn> pendingWaves = [];
        readonly List<SunderTotemState> activeSunders = [];
        readonly List<SlamTotemState> activeSlams = [];
        readonly List<TimedRetire> pendingRetires = [];
        readonly Dictionary<uint, double> rageExpiries = [];

        public IEnumerable<ArenaGate> AllGates => doors;
        public bool HasGates => doors.Count > 0;

        uint bossId;
        (int X, int Y) center;
        bool doorsInit, initialized, cleaned, stopped, shieldPhaseActive, totemsDiscovered;
        bool targetMarkersBound, introTransitionDone, doorsUnlocked;
        double nextChaseAt, nextSunderAt, nextSlamAt, nextRageWaveAt, nextSunderWaveAt, nextSlamWaveAt, nextRagePulseAt;
        uint rayTotem, ray;
        double rayStarted, nextRayUpdate, nextRayHit;
        readonly Dictionary<uint, uint> links = [];

        public Fight(TukohamaEncounter encounter, Player owner)
        {
            this.encounter = encounter;
            area = owner.Area;
            world = owner.Instance.World;
            var placed = AreaPlacements(owner);
            doorPlacements = placed.Of(DoorType);
            targetMarkers = RegisterSceneMarkers(owner.Instance, MarkerPrefix, placed.Of(TargetMarkerType));
            cachedMiddle = placed.Of("Metadata/MiscellaneousObjects/ArenaMiddle").FirstOrDefault() is { } m ? (m.X, m.Y) : null;
            beamSpots = [.. placed.Of("Metadata/Monsters/Tukohama/BeamTotemSpawner").Select(p => (p.X, p.Y))];
            shieldSpots = [.. placed.Of("Metadata/Monsters/Tukohama/ShieldingTotemSpawner").Select(p => (p.X, p.Y))];
        }

        public void StopAndClear()
        {
            stopped = true;
            uint savedBoss = bossId, savedRay = ray, savedRayTotem = rayTotem;
            bool wasShieldPhase = shieldPhaseActive;
            uint[] retireObjects = savedRay != 0
                ? [.. links.Values, .. effects.Select(f => f.Id), savedRay]
                : [.. links.Values, .. effects.Select(f => f.Id)];
            List<uint> invulnTotems = [.. rageMarkers, .. sunderTotems, .. beamTotems];
            if (savedRayTotem != 0 && !beamTotems.Contains(savedRayTotem)) invulnTotems.Add(savedRayTotem);
            List<uint> allTotems = [.. rageMarkers, .. rageTotems, .. sunderTotems, .. slamTotems,
                .. shieldTotems, .. beamTotems];
            if (savedRayTotem != 0 && !beamTotems.Contains(savedRayTotem)) allTotems.Add(savedRayTotem);

            hits.Clear();
            effects.Clear();
            links.Clear();
            pendingWaves.Clear();
            activeSunders.Clear();
            activeSlams.Clear();
            pendingRetires.Clear();
            rageExpiries.Clear();
            rageMarkers.Clear();
            rageTotems.Clear();
            sunderTotems.Clear();
            slamTotems.Clear();
            shieldTotems.Clear();
            beamTotems.Clear();
            ray = 0;
            rayTotem = 0;

            void Retire(GameArea current)
            {
                if (retireObjects.Length > 0) ArenaHazards.RetireObjects(current, retireObjects);
                foreach (uint id in invulnTotems)
                    if (current.Monsters.TryGetValue(id, out var tm))
                        ClearInvulnerableOnUnload(current, id, tm, CannotBeDamagedBuff);
                if (allTotems.Count > 0) RetireMonsters(current, world, allTotems);
                if (savedBoss != 0 && current.Monsters.TryGetValue(savedBoss, out var b))
                {
                    if (wasShieldPhase) b.LifePhases?.Cancel();
                    ClearInvulnerableOnUnload(current, savedBoss, b, ShieldBuffRow);
                    ClearBossBarProtection(current, savedBoss);
                }
            }
            if (area.Driven && !area.Owned) area.Defer(Retire);
            else Retire(area);
        }

        public async Task Step(Player runner, double now)
        {
            if (stopped || !Game.CurrentGameWork || runner.Paused) return;
            if (!targetMarkersBound && targetMarkers.Count > 0)
                targetMarkersBound = await BindSceneMarkers(runner, targetMarkers, "[Tukohama] target marker");
            await ExpireEffects(runner, effects, now);
            await ResolveHits(runner, hits, effects, now, () => !stopped);
            await ProcessPendingRetires(runner, now);
            if (cleaned && !doorsUnlocked)
                doorsUnlocked = await UnlockDoors(runner);

            SpawnedMonster? boss = null;
            if (bossId != 0 && runner.Area.Monsters.TryGetValue(bossId, out var cached)
                && cached.Hostile && cached.Variety?.Id == Boss)
            {
                boss = cached;
            }
            else
            {
                foreach (var pair in runner.Area.Monsters)
                {
                    if (pair.Value.Hostile && pair.Value.Variety?.Id == Boss)
                    {
                        bossId = pair.Key;
                        boss = pair.Value;
                        break;
                    }
                }
            }
            if (boss is null)
            {
                if (bossId != 0 && !cleaned) await Cleanup(runner, null);
                return;
            }

            if (!doorsInit)
            {
                bool started = IsStarted(runner.Instance, PhaseKey);
                bool victory = runner.Instance.HasState(PhaseFlag(PhaseKey, 1)) || !Alive(boss);
                foreach (var dp in doorPlacements)
                {
                    if (stopped) return;
                    bool tracked = false;
                    for (int i = 0; i < doors.Count; i++)
                        if (doors[i].X == dp.X && doors[i].Y == dp.Y) { tracked = true; break; }
                    if (tracked) continue;
                    var viewer = LiveViewer(runner, area);
                    if (viewer is null) break;
                    if (await CreateOrAdoptGate(viewer, DoorType, dp,
                        startLocked: started && !victory, lockedState: 2, unlockedState: 1) is not { } g)
                        continue;
                    if (stopped) return;
                    bool exists = false;
                    for (int i = 0; i < doors.Count; i++)
                        if (doors[i].Id == g.Id || (doors[i].X == g.X && doors[i].Y == g.Y)) { exists = true; break; }
                    if (!exists) doors.Add(g);
                }
                if (doors.Count >= doorPlacements.Count)
                    doorsInit = true;
            }

            if (!Alive(boss))
            {
                if (!cleaned) await Cleanup(runner, boss);
                return;
            }

            SyncSavedPhases(runner.Instance, boss, PhaseKey, PhaseThresholds);
            var pos = boss.Walk.Position(now);
            if (!totemsDiscovered)
            {
                totemsDiscovered = true;
                RediscoverTotems(runner, now);
            }

            var target = NearestLivingTarget(runner, pos, now, maxRange: 125, awakeId: bossId);

            if (!initialized)
            {
                bool wasStarted = IsStarted(runner.Instance, PhaseKey);
                // Do not start the encounter or spawn totems while Tukohama is still asleep at area creation.
                if (!wasStarted && target is null) return;
                PublishBossBarProtection(area, bossId, boss, boss.LifePhases!.Active);
                center = cachedMiddle ?? pos;
                boss.Aggro = true;
                if (!wasStarted && !introTransitionDone)
                {
                    if (!await SetMonsterTransition(runner, bossId, boss, 2,
                        $"0x02bc Tukohama 0x{bossId:x} arena activated (Transitionable -> 2)"))
                        return;
                    if (stopped || cleaned || !Alive(boss)) return;
                    introTransitionDone = true;
                }
                foreach (var g in doors)
                {
                    if (!g.Locked && !await TrySetGateLocked(runner, g, true)) return;
                    if (stopped || cleaned || !Alive(boss)) return;
                }
                await BindEffects(runner, bossId, boss, BossEffects);
                if (stopped || cleaned || !Alive(boss)) return;
                await EnsureBossBar(runner, bossId, boss);
                if (stopped || cleaned || !Alive(boss)) return;
                if (!await SpawnBeamTotem(runner, boss)) return;
                if (stopped || cleaned || !Alive(boss)) return;
                MarkStarted(runner.Instance, PhaseKey);
                nextSunderAt = now + 4.5;
                nextSlamAt = now + 8.0;
                nextRageWaveAt = now + 5.0;
                nextSunderWaveAt = now + 9.0;
                nextSlamWaveAt = now + 13.5;
                nextRagePulseAt = now + 2.8;
                rayStarted = now;
                initialized = true;
                int phasesDone = boss.LifePhases!.Completed;
                Console.WriteLine(
                    $"[gateway] Tukohama controller active for 0x{bossId:x} (phases done {phasesDone})");
            }
            else
            {
                await EnsureBossBar(runner, bossId, boss);
            }

            var phases = boss.LifePhases!;
            // Protection prevents damage while Tukohama continues to chase and attack.
            if (shieldPhaseActive)
            {
                List<uint>? deadShields = null;
                foreach (uint id in shieldTotems)
                    if (!area.Monsters.TryGetValue(id, out var totem) || !Alive(totem))
                        (deadShields ??= []).Add(id);
                if (deadShields is not null)
                {
                    foreach (uint id in deadShields)
                    {
                        shieldTotems.Remove(id);
                        if (links.Remove(id, out uint link)) await Game.SendWorldRemoval(runner, link, null);
                    }
                }
                if (shieldTotems.Count == 0)
                {
                    shieldPhaseActive = false;
                    SetInvulnerable(runner, bossId, boss, false, ShieldBuffRow);
                    MarkPhaseCompleted(runner.Instance, PhaseKey, phases.Completed);
                    phases.Finish();
                    PublishBossBarProtection(area, bossId, boss, false);
                    nextSunderAt = now + 2.5;
                    nextSlamAt = now + 5.5;
                    Console.WriteLine($"[gateway] Tukohama 0x{bossId:x}: Tukohama's Protection destroyed; shield dropped");
                }
            }
            else if (phases.Active || phases.Begin(boss.Life, boss.MaxLife))
            {
                shieldPhaseActive = true;
                SetInvulnerable(runner, bossId, boss, true, ShieldBuffRow);
                PublishBossBarProtection(area, bossId, boss, true);
                bool anyLivingShield = false;
                foreach (uint id in shieldTotems)
                    if (area.Monsters.TryGetValue(id, out var t) && Alive(t)) { anyLivingShield = true; break; }
                if (!anyLivingShield)
                    await SpawnShieldTotems(runner, boss, now);
                else
                    await EnsureShieldLinks(runner, boss, now);
                Console.WriteLine($"[gateway] Tukohama 0x{bossId:x}: 50% HP invulnerability phase -> {shieldTotems.Count} Protection totem(s)");
                return;
            }

            await ExpireTemporaryTotems(runner, now);

            if (target is null) return;
            boss.Target = target;

            await StepPendingWaves(runner, boss, now);
            await StepBeamTotem(runner, boss, now);
            await StepRageTotems(runner, target, now);
            await StepSunderTotems(runner, now);
            await StepSlamTotems(runner, target, now);

            if (!CanAct(boss, now)) return;

            var aim = target.Walk.Position(now);
            double dist = Distance(pos, aim);

            // Rage wave: cast GE 5373 targeting a serialized BossTargetMarkerSerialized ->
            // PuiTotemTukohamaMinionMarker -> 3x PuiTotemTukohamaMinion.
            if (now >= nextRageWaveAt)
            {
                rageTotems.RemoveWhere(id => !area.Monsters.TryGetValue(id, out var m) || !Alive(m));
                if (rageTotems.Count < 3)
                {
                    nextRageWaveAt = now + (phases.Completed > 0 ? 12.0 : 15.0);
                    if (await CastRageWave(runner, boss, aim, now)) return;
                }
                else
                {
                    nextRageWaveAt = now + 3.0;
                }
            }

            // Grouped Sunder wave: 4x TukohamaSunderTotem staggered ~150ms across markers
            if (now >= nextSunderWaveAt && activeSunders.Count == 0 && !HasPendingWave(isSlam: false))
            {
                nextSunderWaveAt = now + (phases.Completed > 0 ? 12.0 : 15.0);
                QueueMarkerWave(runner, aim, isSlam: false, count: 4, now);
            }

            // Grouped Slam wave: 4x TukohamaSlamTotem staggered ~150ms across markers with Transitionable 2 -> 3
            if (now >= nextSlamWaveAt && activeSlams.Count == 0 && !HasPendingWave(isSlam: true))
            {
                nextSlamWaveAt = now + (phases.Completed > 0 ? 13.5 : 16.5);
                QueueMarkerWave(runner, aim, isSlam: true, count: 4, now);
            }

            // Telegraphed TukohamaSlam [6665]
            if (now >= nextSlamAt && dist <= 34)
            {
                nextSlamAt = now + (phases.Completed > 0 ? 7.5 : 9.5);
                if (await CastSpecial(runner, boss, Slam, aim, now, "[Tukohama] Slam") is { } gen)
                {
                    var impact = WalkableNear(runner, aim);
                    await SpawnTimedEffect(runner, effects, impact, SlamMarkerArt, now + 1.15, scale: 1.35f);
                    hits.Add(new(now + 1.1, bossId, boss, impact, 17,
                        HybridAttack(boss, DamageType.Fire, 1.0, 0.8, 17), gen, CircleSlamArt, 1.35f));
                    return;
                }
            }

            // Telegraphed TukohamaSunder [6664] — shockwave line of fire quakes
            if (now >= nextSunderAt && dist <= 55)
            {
                nextSunderAt = now + (phases.Completed > 0 ? 5.5 : 7.0);
                if (await CastSpecial(runner, boss, Sunder, aim, now, "[Tukohama] Sunder") is { } gen)
                {
                    double angle = Math.Atan2(aim.Y - pos.Y, aim.X - pos.X);
                    var atk = HybridAttack(boss, DamageType.Fire, 0.8, 0.75, 11);
                    for (int s = 1; s <= 4; s++)
                    {
                        var spot = WalkableNear(runner, (
                            (int)Math.Round(pos.X + Math.Cos(angle) * (s * 12)),
                            (int)Math.Round(pos.Y + Math.Sin(angle) * (s * 12))));
                        await SpawnTimedEffect(runner, effects, spot, SunderSurgeArt, now + 0.55 + s * 0.2, scale: 1.1f);
                        hits.Add(new(now + 0.5 + s * 0.2, bossId, boss, spot, 10.5, atk, gen, FireQuakeArt, 1.1f));
                    }
                    return;
                }
            }

            nextChaseAt = await StepChaseOrMelee(runner, bossId, boss, target, now, nextChaseAt, hits, meleeScale: 1.1);
        }

        // The damage lands before the animation ends. A chase during that recovery moves
        // only the server estimate until the client starts its next action and snaps to it.
        Task<int?> CastSpecial(Player runner, SpawnedMonster boss, int effect, (int X, int Y) aim, double now,
            string log, uint? targetObjectId = null)
        {
            double duration = Game.SkillsFor(runner).CastTimeMs(effect) / 1000d + runner.LockstepActionTail;
            return CastAction(runner, bossId, boss, effect, aim, duration, now, log,
                targetObjectId: targetObjectId, attackInPlace: true);
        }

        void RediscoverTotems(Player runner, double now)
        {
            // Re-entry / hot reload can keep the area's totems after the Fight state was recreated; adopt them
            // instead of spawning duplicates or leaving the shield phase unable to see its remaining totems.
            foreach (var (id, m) in runner.Area.Monsters)
            {
                if (!m.Hostile || !Alive(m)) continue;
                switch (m.Variety?.Id)
                {
                    case BeamTotem:
                        if (rayTotem == 0) rayTotem = id;
                        m.ExcludedFromRemaining = true;
                        m.NonTargetable = m.ProjectileUntargetable = true;
                        break;
                    case RageMarker:
                        rageMarkers.Add(id);
                        m.ExcludedFromRemaining = true;
                        m.NonTargetable = m.ProjectileUntargetable = true;
                        pendingRetires.Add(new(id, now + 1.0));
                        break;
                    case RageTotem:
                        rageTotems.Add(id);
                        rageExpiries[id] = now + 14.0;
                        break;
                    case SunderTotem:
                        sunderTotems.Add(id);
                        m.ExcludedFromRemaining = true;
                        m.NonTargetable = m.ProjectileUntargetable = true;
                        activeSunders.Add(new(id, now + 1.2, now + 4.5));
                        break;
                    case SlamTotem:
                        slamTotems.Add(id);
                        activeSlams.Add(new(id, now + 0.85, now + 3.2, stage: 1));
                        break;
                    case ShieldTotem:
                        shieldTotems.Add(id);
                        break;
                }
            }
            if (rayTotem != 0 && rayStarted == 0) rayStarted = now;
        }

        async Task<bool> SpawnBeamTotem(Player runner, SpawnedMonster boss)
        {
            if (rayTotem != 0 && area.Monsters.TryGetValue(rayTotem, out var existing) && Alive(existing))
            {
                if (!existing.DamageImmune) SetInvulnerable(runner, rayTotem, existing, true, CannotBeDamagedBuff);
                return true;
            }
            if (Game.Monsters.Find(BeamTotem) is not { Supported: true } v
                || !v.Id.Equals(BeamTotem, StringComparison.OrdinalIgnoreCase))
                return true;
            var spot = beamSpots.OrderBy(p => Distance(p, center)).FirstOrDefault();
            if (spot == default) spot = center;
            uint tid = await SpawnAdd(runner, BeamTotem, boss.Level, spot, bossId, track: beamTotems,
                friendly: false, entranceGrace: false, rarity: MonsterRarity.Normal,
                ownedCurrent: () => !stopped && !cleaned && Alive(boss), unrisen: null, scripted: true,
                onAdmitted: mid =>
                {
                    rayTotem = mid;
                    if (area.Monsters.TryGetValue(mid, out var admitted))
                    {
                        admitted.ExcludedFromRemaining = true;
                        admitted.NonTargetable = admitted.ProjectileUntargetable = true;
                    }
                });
            if (tid == 0 || !area.Monsters.TryGetValue(tid, out var tm)) return false;
            tm.ExcludedFromRemaining = true;
            tm.NonTargetable = tm.ProjectileUntargetable = true;
            SetInvulnerable(runner, tid, tm, true, CannotBeDamagedBuff);
            return true;
        }

        async Task<bool> CastRageWave(Player runner, SpawnedMonster boss, (int X, int Y) aim, double now)
        {
            var boundMarker = targetMarkers
                .Where(m => Game.Scenes(runner).Contains(m.Id) && !runner.Area.Delta.HasCreateFor(m.Id, runner))
                .OrderBy(_ => Rng.NextDouble())
                .FirstOrDefault();
            var fallbackMarker = targetMarkers.Count > 0 ? targetMarkers[Rng.Next(targetMarkers.Count)] : null;
            var spot = boundMarker is not null
                ? (boundMarker.X, boundMarker.Y)
                : fallbackMarker is not null
                    ? (fallbackMarker.X, fallbackMarker.Y)
                    : RingSpot(runner, aim, Rng.NextDouble() * Math.Tau, 18);

            if (await CastSpecial(runner, boss, SummonRageMarker, spot, now, "[Tukohama] Rage Totem Marker",
                targetObjectId: boundMarker?.Id) is null)
                return false;

            uint mid = await SpawnAdd(runner, RageMarker, boss.Level, spot, bossId, rageMarkers,
                friendly: false, entranceGrace: false, rarity: MonsterRarity.Normal,
                ownedCurrent: () => !stopped && !cleaned && Alive(boss), unrisen: null, scripted: true,
                onAdmitted: admittedId =>
                {
                    pendingRetires.Add(new(admittedId, now + 1.2));
                    if (area.Monsters.TryGetValue(admittedId, out var admitted))
                    {
                        admitted.ExcludedFromRemaining = true;
                        admitted.NonTargetable = admitted.ProjectileUntargetable = true;
                    }
                });
            if (stopped || cleaned || !Alive(boss) || mid == 0 || !area.Monsters.TryGetValue(mid, out var mm))
                return true;

            mm.ExcludedFromRemaining = true;
            mm.NonTargetable = mm.ProjectileUntargetable = true;
            SetInvulnerable(runner, mid, mm, true, CannotBeDamagedBuff);
            await BindEffects(runner, mid, mm, [RageMarkerSummon]);
            if (stopped || cleaned || !Alive(boss)) return true;
            bool markerSummoned = await CastAction(runner, mid, mm, RageMarkerSummon, spot, 0.5, now,
                "[Tukohama] Rage Marker Summon", targetObjectId: mid, attackInPlace: true) is not null;
            if (!markerSummoned || stopped || cleaned || !Alive(boss))
                return true;

            double baseAngle = Rng.NextDouble() * Math.Tau;
            for (int i = 0; i < 3; i++)
            {
                if (stopped || cleaned || !Alive(boss)) break;
                var tSpot = RingSpot(runner, spot, baseAngle + i * (Math.Tau / 3.0), 8);
                uint rid = await SpawnAdd(runner, RageTotem, boss.Level, tSpot, mid, rageTotems,
                    friendly: false, entranceGrace: false, rarity: MonsterRarity.Normal,
                    ownedCurrent: () => !stopped && !cleaned && Alive(boss), unrisen: null, scripted: true,
                    onAdmitted: admittedId => rageExpiries[admittedId] = now + 18.0);
                if (stopped || cleaned || !Alive(boss)) break;
                if (rid != 0 && area.Monsters.TryGetValue(rid, out var rm))
                    await BindEffects(runner, rid, rm, [RageTotemMortar]);
            }
            return true;
        }

        bool HasPendingWave(bool isSlam)
        {
            for (int i = 0; i < pendingWaves.Count; i++)
                if (pendingWaves[i].IsSlam == isSlam)
                    return true;
            return false;
        }

        void QueueMarkerWave(Player runner, (int X, int Y) aim, bool isSlam, int count, double now)
        {
            List<(int X, int Y)> spots = [];
            if (targetMarkers.Count > 0)
            {
                var ordered = isSlam
                    ? targetMarkers.OrderBy(m => Distance((m.X, m.Y), aim) + Rng.NextDouble() * 15).ToList()
                    : targetMarkers.OrderBy(_ => Rng.NextDouble()).ToList();
                foreach (var m in ordered.Take(count))
                    spots.Add((m.X, m.Y));
            }
            double baseAngle = Rng.NextDouble() * Math.Tau;
            while (spots.Count < count)
            {
                int idx = spots.Count;
                spots.Add(RingSpot(runner, isSlam ? aim : center,
                    baseAngle + idx * (Math.Tau / count), isSlam ? 16 : 24));
            }
            for (int i = 0; i < spots.Count; i++)
                pendingWaves.Add(new(now + i * 0.15, isSlam, spots[i]));
        }

        async Task StepPendingWaves(Player runner, SpawnedMonster boss, double now)
        {
            if (pendingWaves.Count == 0) return;
            bool anyDue = false;
            for (int i = 0; i < pendingWaves.Count; i++)
                if (pendingWaves[i].At <= now) { anyDue = true; break; }
            if (!anyDue) return;
            var due = pendingWaves.Where(w => w.At <= now).OrderBy(w => w.At).ToArray();
            pendingWaves.RemoveAll(w => w.At <= now);

            foreach (var w in due)
            {
                if (stopped || cleaned || !Alive(boss)) break;
                if (!w.IsSlam)
                {
                    uint tid = await SpawnAdd(runner, SunderTotem, boss.Level, w.Spot, bossId, sunderTotems,
                        friendly: false, entranceGrace: false, rarity: MonsterRarity.Normal,
                        ownedCurrent: () => !stopped && !cleaned && Alive(boss), unrisen: null, scripted: true,
                        onAdmitted: mid =>
                        {
                            activeSunders.Add(new(mid, now + 0.9, now + 4.8));
                            if (area.Monsters.TryGetValue(mid, out var admitted))
                            {
                                admitted.ExcludedFromRemaining = true;
                                admitted.NonTargetable = admitted.ProjectileUntargetable = true;
                            }
                        });
                    if (stopped || cleaned || !Alive(boss)) break;
                    if (tid == 0 || !area.Monsters.TryGetValue(tid, out var tm)) continue;
                    tm.ExcludedFromRemaining = true;
                    tm.NonTargetable = tm.ProjectileUntargetable = true;
                    SetInvulnerable(runner, tid, tm, true, CannotBeDamagedBuff);
                    await BindEffects(runner, tid, tm, [SunderTotemSlam]);
                    if (stopped || cleaned || !Alive(boss)) break;
                    await SpawnTimedEffect(runner, effects, w.Spot, SunderSurgeArt, now + 0.9, scale: 1.0f);
                }
                else
                {
                    await SpawnSlamTotem(runner, boss, w.Spot, now);
                }
            }
        }

        async Task<uint> SpawnSlamTotem(Player runner, SpawnedMonster boss, (int X, int Y) at, double now)
        {
            if (Game.Monsters.Find(SlamTotem) is not { Supported: true } v
                || !v.Id.Equals(SlamTotem, StringComparison.OrdinalIgnoreCase))
                return 0;
            var spot = WalkableNear(runner, at);
            // TukohamaAncestorTotem has num_states = 3; start in state 1 so states 2 -> 3 drive telegraph and slam.
            return await Game.SpawnMonster(runner, v, boss.Level, MonsterRarity.Normal, spot.X, spot.Y,
                scripted: true, instanceOwned: true,
                shape: o => o with { TransitionState = 1 },
                owned: (mid, m) =>
                {
                    m.NoRewards = true;
                    m.SummonerId = bossId;
                    m.Aggro = true;
                    m.EntranceGrace = false;
                    slamTotems.Add(mid);
                    activeSlams.Add(new(mid, now + 0.85, now + 3.2, stage: 0));
                },
                ownedCurrent: () => !stopped && !cleaned && Alive(boss));
        }

        async Task ProcessPendingRetires(Player runner, double now)
        {
            if (pendingRetires.Count == 0) return;
            List<uint>? ids = null;
            for (int i = pendingRetires.Count - 1; i >= 0; i--)
            {
                if (pendingRetires[i].At > now) continue;
                uint id = pendingRetires[i].Id;
                pendingRetires.RemoveAt(i);
                rageMarkers.Remove(id);
                if (area.Monsters.TryGetValue(id, out var m))
                {
                    SetInvulnerable(runner, id, m, false, CannotBeDamagedBuff);
                    (ids ??= []).Add(id);
                }
            }
            if (ids is { Count: > 0 }) await RetireMonsters(runner, ids);
        }

        async Task SpawnShieldTotems(Player runner, SpawnedMonster boss, double now)
        {
            // Prefer the four authored positions. Fill gaps only if the room is missing a marker.
            var fallback = Enumerable.Range(0, 4).Select(i => RingSpot(runner, center, i * Math.PI / 2, 48));
            foreach (var spot in shieldSpots.Concat(fallback).Select(p => WalkableNear(runner, p)).Distinct())
            {
                if (shieldTotems.Count >= 4 || stopped || !Alive(boss)) break;
                uint tid = await SpawnAdd(runner, ShieldTotem, boss.Level, spot, bossId, shieldTotems,
                    rarity: MonsterRarity.Unique, ownedCurrent: () => !stopped && !cleaned && Alive(boss));
                if (tid == 0 || !area.Monsters.TryGetValue(tid, out var tm)) continue;
                uint link = await UpdateBeam(runner, 0, tid, tm.Walk.Position(now), bossId, boss.Walk.Position(now), ShieldBeam,
                    () => !stopped && Alive(boss) && Alive(tm));
                if (link != 0) links.Add(tid, link);
            }
            // An empty wave completes through the same phase gate on the next step.
        }

        async Task EnsureShieldLinks(Player runner, SpawnedMonster boss, double now)
        {
            foreach (uint tid in shieldTotems)
            {
                if (stopped || !Alive(boss)) break;
                if (links.ContainsKey(tid) || !area.Monsters.TryGetValue(tid, out var tm) || !Alive(tm))
                    continue;
                uint link = await UpdateBeam(runner, 0, tid, tm.Walk.Position(now), bossId,
                    boss.Walk.Position(now), ShieldBeam, () => !stopped && Alive(boss) && Alive(tm));
                if (link != 0) links.Add(tid, link);
            }
        }

        async Task StepBeamTotem(Player runner, SpawnedMonster boss, double now)
        {
            if (now >= nextRayUpdate && rayTotem != 0
                && area.Monsters.TryGetValue(rayTotem, out var source) && Alive(source))
            {
                const int length = 90;
                nextRayUpdate = now + 0.1;
                double angle = (now - rayStarted) * Math.Tau / 12;
                var origin = source.Walk.Position(now);
                var end = (origin.X + (int)Math.Round(length * Math.Cos(angle)),
                    origin.Y + (int)Math.Round(length * Math.Sin(angle)));
                bool Current() => !stopped && Alive(boss) && Alive(source);
                ray = await UpdateBeam(runner, ray, rayTotem, origin, 0, end, FireBeam, Current);
                if (now >= nextRayHit && Current())
                {
                    nextRayHit = now + 0.25;
                    await HitBeamLine(runner, rayTotem, source, origin, angle, length, 5,
                        ElementalSpellAttack(source, DamageType.Fire, 0.25, length), Current);
                }
            }
        }

        async Task ExpireTemporaryTotems(Player runner, double now)
        {
            List<uint>? expired = null;
            if (rageTotems.Count > 0)
            {
                List<uint>? deadRage = null;
                foreach (uint tid in rageTotems)
                {
                    if (!area.Monsters.TryGetValue(tid, out var tm) || !Alive(tm))
                    {
                        (deadRage ??= []).Add(tid);
                        continue;
                    }
                    if (rageExpiries.TryGetValue(tid, out double exp) && now >= exp)
                    {
                        (deadRage ??= []).Add(tid);
                        (expired ??= []).Add(tid);
                    }
                }
                if (deadRage is not null)
                {
                    foreach (uint tid in deadRage)
                    {
                        rageTotems.Remove(tid);
                        rageExpiries.Remove(tid);
                    }
                }
            }
            for (int i = activeSunders.Count - 1; i >= 0; i--)
            {
                var st = activeSunders[i];
                if (!area.Monsters.TryGetValue(st.Id, out var tm) || !Alive(tm))
                {
                    activeSunders.RemoveAt(i);
                    sunderTotems.Remove(st.Id);
                    continue;
                }
                if (now >= st.ExpireAt)
                {
                    activeSunders.RemoveAt(i);
                    sunderTotems.Remove(st.Id);
                    SetInvulnerable(runner, st.Id, tm, false, CannotBeDamagedBuff);
                    (expired ??= []).Add(st.Id);
                }
            }
            for (int i = activeSlams.Count - 1; i >= 0; i--)
            {
                var st = activeSlams[i];
                if (!area.Monsters.TryGetValue(st.Id, out var tm) || !Alive(tm))
                {
                    activeSlams.RemoveAt(i);
                    slamTotems.Remove(st.Id);
                    continue;
                }
                if (now >= st.ExpireAt)
                {
                    activeSlams.RemoveAt(i);
                    slamTotems.Remove(st.Id);
                    (expired ??= []).Add(st.Id);
                }
            }
            if (expired is { Count: > 0 }) await RetireMonsters(runner, expired);
        }

        async Task StepRageTotems(Player runner, Player target, double now)
        {
            if (now < nextRagePulseAt || rageTotems.Count == 0) return;
            nextRagePulseAt = now + (shieldPhaseActive ? 2.6 : 3.4);
            var aim = target.Walk.Position(now);
            foreach (uint tid in rageTotems.ToArray())
            {
                if (!area.Monsters.TryGetValue(tid, out var tm) || !Alive(tm)) continue;
                var rng = Rng;
                var drop = RingSpot(runner, aim, rng.NextDouble() * Math.Tau, 4 + rng.NextDouble() * 10);
                await CastAction(runner, tid, tm, RageTotemMortar, drop, 0.85, now, "[Tukohama] Rage Totem Mortar");
                await SpawnTimedEffect(runner, effects, drop, SlamMarkerArt, now + 1.25, scale: 0.95f);
                hits.Add(new(now + 1.2, tid, tm, drop, 9,
                    ElementalSpellAttack(tm, DamageType.Fire, 0.75, 9), null, FireQuakeArt, 0.95f));
            }
        }

        async Task StepSunderTotems(Player runner, double now)
        {
            if (activeSunders.Count == 0) return;
            List<uint>? expired = null;
            for (int i = activeSunders.Count - 1; i >= 0; i--)
            {
                var st = activeSunders[i];
                if (!area.Monsters.TryGetValue(st.Id, out var tm) || !Alive(tm))
                {
                    activeSunders.RemoveAt(i);
                    sunderTotems.Remove(st.Id);
                    continue;
                }
                if (now >= st.ExpireAt)
                {
                    activeSunders.RemoveAt(i);
                    sunderTotems.Remove(st.Id);
                    SetInvulnerable(runner, st.Id, tm, false, CannotBeDamagedBuff);
                    (expired ??= []).Add(st.Id);
                    continue;
                }
                if (now >= st.NextFireAt)
                {
                    st.NextFireAt = now + 2.2;
                    var tpos = tm.Walk.Position(now);
                    if (await CastAction(runner, st.Id, tm, SunderTotemSlam, tpos, 0.95, now,
                        "[Tukohama] Sunder Totem", targetObjectId: st.Id, attackInPlace: true) is { } gen)
                    {
                        await SpawnTimedEffect(runner, effects, tpos, SunderSurgeArt, now + 0.95, scale: 1.0f);
                        hits.Add(new(now + 0.85, st.Id, tm, tpos, 11,
                            HybridAttack(tm, DamageType.Fire, 0.6, 0.6, 11), gen, FireQuakeArt, 1.0f));
                    }
                }
            }
            if (expired is { Count: > 0 }) await RetireMonsters(runner, expired);
        }

        async Task StepSlamTotems(Player runner, Player target, double now)
        {
            if (activeSlams.Count == 0) return;
            List<uint>? expired = null;
            for (int i = activeSlams.Count - 1; i >= 0; i--)
            {
                var st = activeSlams[i];
                if (!area.Monsters.TryGetValue(st.Id, out var tm) || !Alive(tm))
                {
                    activeSlams.RemoveAt(i);
                    slamTotems.Remove(st.Id);
                    continue;
                }
                if (now >= st.ExpireAt)
                {
                    activeSlams.RemoveAt(i);
                    slamTotems.Remove(st.Id);
                    (expired ??= []).Add(st.Id);
                    continue;
                }
                var tpos = tm.Walk.Position(now);
                if (st.Stage == 0)
                {
                    // Stage 1: wait for the 0x02bb create to land, then emit self-targeted ShavronnePossess + state 2.
                    if (runner.Area.Delta.HasCreateFor(st.Id, runner)) continue;
                    var viewer = LiveViewer(runner, area);
                    if (viewer is null) continue;
                    var actor = ActionActor(viewer);
                    ushort possessSkill = ShavronnePossessSkill(actor);
                    ushort seq = tm.NextSequence();
                    int prevGen = tm.ActionGeneration;
                    int nextGen = ++tm.ActionGeneration;
                    int trIdx = tm.Variety is { } v ? QuestObject.TransitionableIndex(v.ComponentsOrBase) : -1;
                    byte[]? trBytes = trIdx >= 0 ? InstanceEntities.TransitionableUpdate(st.Id, (byte)trIdx, 2) : null;
                    byte[] actStart = InstanceProtocol.ActionStarted(st.Id, tpos.X, tpos.Y, tpos.X, tpos.Y,
                        possessSkill, seq, actor.MonsterOrderFlags, targetObjectId: st.Id);
                    byte[] actEnd = InstanceProtocol.ActionEnded(st.Id);
                    bool sent = await Game.SendWorldRecordsResult(actor, st.Id, () =>
                        trBytes is not null ? [trBytes, actStart, actEnd] : [actStart, actEnd],
                        $"0x01ab Tukohama Slam Totem 0x{st.Id:x} ShavronnePossess (0x{possessSkill:x4}, state 2)",
                        still: () => !stopped && Alive(tm));
                    if (!sent)
                    {
                        if (tm.ActionGeneration == nextGen) tm.ActionGeneration = prevGen;
                        continue;
                    }
                    st.Stage = 1;
                    st.SlamAt = now + 0.85;
                    tm.BusyUntil = now + 0.75;
                    if (world.MonsterOrigins.TryGetValue(st.Id, out var origin))
                        world.MonsterOrigins[st.Id] = origin with
                        {
                            Object = origin.Object with { TransitionState = 2 },
                        };
                    await SpawnTimedEffect(viewer, effects, tpos, SlamMarkerArt, now + 0.95, scale: 1.05f);
                }
                else if (st.Stage == 1 && now >= st.SlamAt)
                {
                    // Stage 2: Transitionable -> 3 and player-targeted melee slam (406).
                    var viewer = LiveViewer(runner, area);
                    if (viewer is null) continue;
                    if (!await SetMonsterTransition(viewer, st.Id, tm, 3,
                        $"0x02bc Tukohama Slam Totem 0x{st.Id:x} slam (Transitionable -> 3)"))
                        continue;
                    st.Stage = 2;
                    var aimPos = target.Walk.Position(now);
                    if (await CastAction(viewer, st.Id, tm, 406, aimPos, 0.9, now, "[Tukohama] Slam Totem",
                        targetObjectId: target.Id, attackInPlace: true) is { } gen)
                    {
                        await SpawnTimedEffect(viewer, effects, tpos, TotemSlamArt, now + 1.0, scale: 1.05f);
                        hits.Add(new(now + 0.45, st.Id, tm, tpos, 14,
                            PhysicalAttack(tm, 1.05, 14), gen, CircleSlamArt, 1.0f));
                    }
                }
            }
            if (expired is { Count: > 0 }) await RetireMonsters(runner, expired);
        }

        async Task<bool> UnlockDoors(Player runner)
        {
            var viewer = LiveViewer(runner, area);
            if (viewer is null) return false;
            bool ok = true;
            foreach (var g in doors)
                if (!await TrySetGateLocked(viewer, g, false))
                    ok = false;
            return ok;
        }

        async Task Cleanup(Player runner, SpawnedMonster? boss)
        {
            cleaned = true;
            shieldPhaseActive = false;
            MarkPhaseCompleted(runner.Instance, PhaseKey, 1);
            doorsUnlocked = await UnlockDoors(runner);
            if (boss is null && bossId != 0) area.Monsters.TryGetValue(bossId, out boss);
            if (boss is not null)
            {
                SetInvulnerable(runner, bossId, boss, false, ShieldBuffRow);
                ClearBossBarProtection(area, bossId);
            }
            hits.Clear();
            pendingWaves.Clear();
            activeSunders.Clear();
            activeSlams.Clear();
            pendingRetires.Clear();
            rageExpiries.Clear();
            if (ray != 0) await Game.SendWorldRemoval(runner, ray, null);
            ray = 0;
            foreach (uint link in links.Values) await Game.SendWorldRemoval(runner, link, null);
            links.Clear();
            List<uint> toRetire = [.. rageMarkers, .. rageTotems, .. sunderTotems, .. slamTotems,
                .. shieldTotems, .. beamTotems];
            if (rayTotem != 0 && !beamTotems.Contains(rayTotem)) toRetire.Add(rayTotem);
            foreach (uint id in toRetire)
                if (area.Monsters.TryGetValue(id, out var m))
                    SetInvulnerable(runner, id, m, false, CannotBeDamagedBuff);
            await RetireMonsters(runner, toRetire);
            rayTotem = 0;
            rageMarkers.Clear();
            rageTotems.Clear();
            sunderTotems.Clear();
            slamTotems.Clear();
            shieldTotems.Clear();
            beamTotems.Clear();
            await ClearAllEffects(runner, effects);
            Console.WriteLine("[gateway] Tukohama defeated; arena doors unlocked, totems and hazards cleared");
        }
    }
}
