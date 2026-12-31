using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Act6To8Driver;
using static CampaignBossHelpers;
using static Program;

/// <summary>
/// Act 7 — The Dread Thicket (<c>2_7_9</c>) Gruthkul, Mother of Despair (<c>DespairBear[6047]</c>) encounter:
/// <list type="bullet">
/// <item>All 4 <c>TriggerSpawnersDespairBearProjectiles1..4[6774..6777]</c> <b>Despair Shadow-Orb Wave</b> curtains
/// sweeping across the arena with exploding despair orbs and lingering dark ground fissures.</item>
/// <item>Telegraphed <c>DespairBearUpheaval[6763]</c> multi-crack shockwaves and <c>DespairBearEarthquake[6765]</c>
/// slam + delayed aftershock.</item>
/// <item>Sub-50% HP enrage (<c>despair_bear_buff</c> 868) accelerating attack speed, movement speed, and wave cadence.</item>
/// </list>
/// </summary>
internal sealed class GruthkulEncounter : IEncounter
{
    public const string Area = "2_7_9";
    public const string Boss = "Metadata/Monsters/DespairBear/DespairBear"; // MV 6047
    const string ProjectileDaemon = "Metadata/Monsters/DespairBear/DespairBearProjectileDaemon"; // MV 6053
    const int DaemonOrbSpell = 6767; // DespairBearProjectileSpell

    const string PhaseKey = "Gruthkul";
    const string BearCrackType = "Metadata/Monsters/DespairBear/BearCrack";
    const string BearCrackInertType = "Metadata/Monsters/DespairBear/BearCrackInert";
    const string CrackScenePrefix = "GruthkulCrack/";
    static readonly int[] PhaseThresholds = [50];
    static readonly int[] BossEffects = [420, 6763, 6765, 6774, 6775, 6776, 6777];

    const ushort EnrageBuffRow = 868;  // despair_bear_buff
    const ushort SlowDebuffRow = 880;  // despair_bear_slow
    const string EnrageStatsKey = "gruthkul_enrage";

    static readonly IReadOnlyDictionary<uint, int> EnrageStats = new Dictionary<uint, int>
    {
        [Stat.AttackSpeedPlusPct] = 35,
        [Stat.BaseMovementVelocityPlusPct] = 25,
        [Stat.PhysicalDamagePlusPct] = 20,
    };

    static readonly IReadOnlyDictionary<uint, int> DespairSlowStats = new Dictionary<uint, int>
    {
        [Stat.MovementVelocityPlusPct] = -30,
    };

    const string OrbProjArt = "Metadata/Effects/Spells/monsters_effects/act7/gruthkul/ground_projectile/projectile.ao";
    const string OrbSurgeArt = "Metadata/Effects/Spells/monsters_effects/act7/gruthkul/ground_projectile/surge.ao";
    const string CrackArt = "Metadata/Effects/Spells/monsters_effects/act7/gruthkul/ground_crack/groundcrack1.ao";
    const string UpheavalArt = "Metadata/Effects/Spells/monsters_effects/act7/gruthkul/remote_slam/upheaval/crack1.ao";
    const string GroundSlamArt = "Metadata/Effects/Spells/monsters_effects/act7/gruthkul/ground_slam/groundslam.ao";
    const string RoomPulseArt = "Metadata/Effects/Spells/monsters_effects/act7/gruthkul/room_pulse/roompulse.ao";
    const string RoarArt = "Metadata/Effects/Spells/monsters_effects/act7/gruthkul/roar/roar.ao";

    // Per-instance fight and per-player hazard state: the host owns one encounter object for the area instance.
    readonly EncounterContext context;
    readonly Dictionary<Player, ArenaHazards.Exposure> fissureExposures = [];
    readonly Dictionary<Player, object> fissureSlows = [];
    Fight? fight;
    const ushort FissureBuffRow = 883;

    public GruthkulEncounter(EncounterContext context) => this.context = context;

    EncounterOutput Output => context.Output;
    EncounterMath Formulas => context.Formulas;
    EncounterRng Rng => context.Rng;
    BossCombat Combat => context.Combat;

    public bool NeedsBind => false;

    public Task Bind(Player viewer) => Task.CompletedTask;

    public async Task Step(Player runner, double now)
    {
        if (!Current(runner)) return;
        fight ??= HasBoss(runner) ? new Fight(this, runner) : null;
        if (fight is null) return;
        await fight.Step(runner, now);
    }

    public async Task Leaving(Player player)
    {
        if (player.Layout.Id != Area) return;
        await ClearPlayerHazards(player);
        // The area instance outlives the player: do not pin their Player in the per-player dictionaries.
        fissureExposures.Remove(player);
        fissureSlows.Remove(player);
        fight?.OnPlayerLeaving(player);
    }

    // A reset on the area frame, or a tick over a dead/paused/in-grace player, keeps the player tracked (and the
    // exposure's carry); only the real exit drops the key.
    async Task ClearPlayerHazards(Player player)
    {
        if (fissureExposures.TryGetValue(player, out var exposure)) exposure.Last = double.NaN;
        if (!player.Closed) player.Area.Buffs.Clear(player.Id, SlowDebuffRow, player.Id);
        if (fissureSlows.TryGetValue(player, out var holder)) await Combat.ReleasePlayerDebuff(player, holder);
    }

    public void Stop()
    {
        fight?.StopAndClear();
        fight = null;
        foreach (var exposure in fissureExposures.Values) exposure.Last = double.NaN;
        fissureExposures.Clear();
        fissureSlows.Clear();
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

    ArenaHazards.Exposure FissureExposureFor(Player player) =>
        fissureExposures.TryGetValue(player, out var exposure) ? exposure : fissureExposures[player] = new();

    object FissureSlowFor(Player player) =>
        fissureSlows.TryGetValue(player, out var holder) ? holder : fissureSlows[player] = new();

    bool TryFissureSlow(Player player, out object holder) => fissureSlows.TryGetValue(player, out holder!);

    async Task ResetExposures(Player runner)
    {
        if (fissureExposures.Count == 0 && fissureSlows.Count == 0) return;
        foreach (var player in runner.Frames.Players())
        {
            if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent
                || !ReferenceEquals(player.Instance, runner.Instance))
                continue;
            try { await ClearPlayerHazards(player); }
            catch (Exception ex) when (ErebixDarkness.IsOutputFailure(player, ex)) { }
        }
    }

    sealed record DarkFissure((int X, int Y) At, double Ends, double Radius,
        double Starts = double.NegativeInfinity, int MovementPct = 0, bool Upheaval = false);
    sealed record PendingOrb(double At, (int X, int Y) From, (int X, int Y) To, double TravelSeconds);
    sealed class ShadowOrb(uint effectId, (int X, int Y) from, (int X, int Y) to, double started, double ends)
    {
        public readonly uint EffectId = effectId;
        public readonly (int X, int Y) From = from, To = to;
        public readonly double Started = started, Ends = ends;
        public readonly HashSet<Player> Hit = [];
        public (int X, int Y) Position(double now)
        {
            double t = Math.Clamp((now - Started) / Math.Max(0.1, Ends - Started), 0, 1);
            return ((int)Math.Round(From.X + (To.X - From.X) * t), (int)Math.Round(From.Y + (To.Y - From.Y) * t));
        }
    }

    sealed record CrackObject(uint Id, string Key, string Type, bool Active, int TransitionableIndex,
        (int X, int Y) At);
    sealed record TimedDaemonRetire(uint Id, double At);

    sealed class Fight
    {
        readonly GruthkulEncounter encounter;
        readonly GameArea area;
        readonly InstanceWorld world;
        readonly List<GlyphQuest.Placement> crackPlacements;
        readonly List<GlyphQuest.Placement> inertCrackPlacements;
        readonly List<(int X, int Y)> crackSpots;
        readonly List<CrackObject> crackObjects = [];
        EncounterOutput Output => encounter.Output;
        EncounterMath Formulas => encounter.Formulas;
        EncounterRng Rng => encounter.Rng;
        BossCombat Combat => encounter.Combat;

        readonly List<TimedEffect> effects = [];
        readonly List<ScheduledHit> hits = [];
        readonly List<DarkFissure> fissures = [];
        readonly List<ShadowOrb> orbs = [];
        readonly List<PendingOrb> pendingOrbs = [];
        readonly HashSet<uint> orbDaemons = [];
        readonly List<TimedDaemonRetire> pendingDaemonRetires = [];
        readonly List<Player> livingPlayers = [];

        uint bossId;
        bool initialized, enraged, cleaned, stopped, bossSeen, cracksBound, preFightStateSet, cracksCleared;
        byte currentTransitionState;
        double nextChaseAt, nextWaveAt, nextUpheavalAt, nextQuakeAt;
        int curtainAngleCursor;

        public Fight(GruthkulEncounter encounter, Player owner)
        {
            this.encounter = encounter;
            area = owner.Area;
            world = owner.Instance.World;
            var placed = AreaPlacements(owner);
            crackPlacements = placed.Of(BearCrackType);
            inertCrackPlacements = placed.Of(BearCrackInertType);
            crackSpots = [.. crackPlacements.Concat(inertCrackPlacements).Select(p => (p.X, p.Y))];
        }

        public void OnPlayerLeaving(Player leaving)
        {
            if (!cleaned || cracksCleared) return;
            foreach (var p in leaving.Instance.PlayersSnapshot)
                if (!ReferenceEquals(p, leaving) && ReferenceEquals(p.Instance, leaving.Instance)
                    && !p.Closed && !p.LeavingArea)
                    return;
            // Last viewer leaving with pending BearCrack clears: update retained creates for re-entrants.
            foreach (var crack in crackObjects)
            {
                if (crack.TransitionableIndex < 0) continue;
                if (!world.SceneObjects.TryGetValue(crack.Key, out var entry)
                    || entry.Object.TransitionState == 2)
                    continue;
                var updated = entry.Object with { TransitionState = 2 };
                world.SceneObjects[crack.Key] = (entry.Id, entry.Type, updated);
                area.Objects.ReplaceCreate(crack.Id,
                    InstanceEntities.CreateObject(crack.Id,
                        InstanceEntities.ObjectTypeHash(entry.Type), updated.Blob()),
                    $"0x02bb Gruthkul {crack.Type} 0x{crack.Id:x} replaced create (TransitionState=2)");
            }
            cracksCleared = true;
        }

        public void StopAndClear()
        {
            stopped = true;
            uint savedBoss = bossId;
            uint[] daemonIds = orbDaemons.Count > 0 ? [.. orbDaemons] : [];
            uint[] effectIds = effects.Count > 0 ? [.. effects.Select(f => f.Id)] : [];

            hits.Clear();
            orbs.Clear();
            pendingOrbs.Clear();
            fissures.Clear();
            orbDaemons.Clear();
            pendingDaemonRetires.Clear();
            effects.Clear();
            livingPlayers.Clear();

            void Retire(GameArea current)
            {
                if (savedBoss != 0 && current.Monsters.TryGetValue(savedBoss, out var b))
                {
                    b.RemoveTemporaryStats(EnrageStatsKey);
                    b.RebuildStats();
                    current.Buffs.Clear(savedBoss, EnrageBuffRow, savedBoss);
                }
                if (daemonIds.Length > 0)
                {
                    foreach (uint id in daemonIds)
                        if (current.Monsters.TryGetValue(id, out var dm))
                            ClearInvulnerableOnUnload(current, id, dm, CannotBeDamagedBuff);
                    RetireMonsters(current, world, daemonIds);
                }
                if (effectIds.Length > 0) ArenaHazards.RetireObjects(current, effectIds);
            }
            if (area.Driven && !area.Owned) area.Defer(Retire);
            else Retire(area);
        }

        public async Task Step(Player runner, double now)
        {
            if (stopped || !Game.CurrentGameWork || runner.Paused) return;
            await ExpireEffects(runner, effects, now);
            await ResolveHits(runner, hits, effects, now, () => !stopped);
            for (int i = fissures.Count - 1; i >= 0; i--)
                if (now >= fissures[i].Ends)
                    fissures.RemoveAt(i);
            if (cleaned && !cracksCleared)
            {
                await EnsureBearCracks(runner);
                cracksCleared = cracksBound && await ClearBearCracks(runner);
            }

            // Read the boss by its remembered id first; scan the area only when that lookup is gone.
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
                if (bossSeen && !cleaned) await Cleanup(runner, null);
                return;
            }
            bossSeen = true;

            if (!Alive(boss))
            {
                if (!cleaned) await Cleanup(runner, boss);
                return;
            }

            SyncSavedPhases(runner.Instance, boss, PhaseKey, PhaseThresholds);
            var phases = boss.LifePhases!;
            var pos = boss.Walk.Position(now);

            await EnsureBearCracks(runner);

            // Sub-50% HP enrage before the target gate
            if (!enraged && phases.Completed < 1 && phases.Begin(boss.Life, boss.MaxLife))
            {
                ApplyEnrage(runner, boss);
                MarkPhaseCompleted(runner.Instance, PhaseKey, 0);
                phases.Finish();
                await SpawnTimedEffect(runner, effects, pos, RoarArt, now + 1.8, scale: 1.35f);
                Console.WriteLine($"[gateway] Gruthkul 0x{bossId:x}: sub-50% HP enraged!");
            }

            await StepShadowOrbs(runner, boss, now);
            await StepFissures(runner, boss, now);

            var target = NearestLivingTarget(runner, pos, now, maxRange: 135, awakeId: bossId);
            if (target is null)
            {
                if (!initialized && !IsStarted(runner.Instance, PhaseKey) && !preFightStateSet)
                {
                    if (await SetMonsterTransition(runner, bossId, boss, 1,
                        $"0x02bc Gruthkul 0x{bossId:x} untriggered (Transitionable -> 1)"))
                    {
                        preFightStateSet = true;
                        currentTransitionState = 1;
                    }
                }
                return;
            }

            if (!initialized)
            {
                initialized = true;
                boss.Aggro = true;
                MarkStarted(runner.Instance, PhaseKey);
                await BindEffects(runner, bossId, boss, BossEffects);
                await EnsureBossBar(runner, bossId, boss);
                if (boss.LifePhases!.Completed > 0) ApplyEnrage(runner, boss);
                await SyncLifePhaseTransition(runner, boss);
                nextWaveAt = now + 4.5;
                nextUpheavalAt = now + 3.5;
                nextQuakeAt = now + 7.5;
                Console.WriteLine($"[gateway] Gruthkul controller active for 0x{bossId:x} (enraged={enraged})");
            }
            else
            {
                boss.Target = target;
                await EnsureBossBar(runner, bossId, boss);
                await SyncLifePhaseTransition(runner, boss);
            }

            if (!CanAct(boss, now)) return;

            var aim = target.Walk.Position(now);
            double dist = Distance(pos, aim);

            // Despair Shadow-Orb Wave Curtain — self-targets TriggerSpawnersDespairBearProjectiles1..4 [6774..6777]
            // by DespairBear.ot's 4 health bands (>75%, 50..75%, 25..50%, <=25%).
            if (now >= nextWaveAt)
            {
                nextWaveAt = now + (enraged ? 6.5 : 9.5);
                int band = LifePhaseBand(boss);
                int effect = 6774 + band;
                int angleSlot = curtainAngleCursor++ % 4;
                if (await CastAction(runner, bossId, boss, effect, pos, 1.35, now,
                    $"[Gruthkul] Despair Wave {band + 1}", targetObjectId: bossId, attackInPlace: true) is not null)
                {
                    await SpawnTimedEffect(runner, effects, pos, RoomPulseArt, now + 1.4, scale: 1.3f);
                    await LaunchShadowOrbCurtain(runner, boss, aim, angleSlot, effect, now);
                    return;
                }
            }

            // DespairBearEarthquake[6765] — slam + delayed aftershock + dark fissure
            if (now >= nextQuakeAt && dist <= 34)
            {
                nextQuakeAt = now + (enraged ? 6.0 : 8.5);
                if (await CastAction(runner, bossId, boss, 6765, aim, 1.4, now, "[Gruthkul] Earthquake") is { } gen)
                {
                    var slamAt = WalkableNear(runner, aim);
                    await SpawnTimedEffect(runner, effects, slamAt, GroundSlamArt, now + 1.6, scale: 1.3f);
                    await SpawnTimedEffect(runner, effects, slamAt, CrackArt, now + 8.5, scale: 1.15f);
                    fissures.Add(new(slamAt, now + 8.5, 11.0));
                    hits.Add(new(now + 0.6, bossId, boss, slamAt, 14, PhysicalAttack(boss, 1.1, 14), gen));
                    hits.Add(new(now + 1.85, bossId, boss, slamAt, 20,
                        HybridAttack(boss, DamageType.Chaos, 1.0, 0.7, 20), null, RoomPulseArt, 1.35f));
                    return;
                }
            }

            // DespairBearUpheaval[6763] — line of dark fissures + spikes
            if (now >= nextUpheavalAt && dist <= 56)
            {
                nextUpheavalAt = now + (enraged ? 4.8 : 6.8);
                // Last spike lands at 1.35s; cover it so the next action cannot invalidate its generation.
                if (await CastAction(runner, bossId, boss, 6763, aim, 1.45, now, "[Gruthkul] Upheaval") is { } gen)
                {
                    double angle = Math.Atan2(aim.Y - pos.Y, aim.X - pos.X);
                    var atk = HybridAttack(boss, DamageType.Chaos, 0.85, 0.65, 11);
                    var native = Game.GolemData.Skill(Game.SkillsFor(runner), 6763, boss.Level).Stats;
                    int movePct = native.GetValueOrDefault(Stat.DepairBearUpheavalMovementSpeedPlusPct);
                    double duration = native.GetValueOrDefault(Stat.BaseSkillEffectDuration) / 1000d;
                    for (int s = 1; s <= 4; s++)
                    {
                        var spot = WalkableNear(runner, (
                            (int)Math.Round(pos.X + Math.Cos(angle) * (s * 12)),
                            (int)Math.Round(pos.Y + Math.Sin(angle) * (s * 12))));
                        await SpawnTimedEffect(runner, effects, spot, UpheavalArt, now + 0.6 + s * 0.2, scale: 1.05f);
                        double contact = now + 0.55 + s * 0.2;
                        hits.Add(new(contact, bossId, boss, spot, 10, atk, gen, CrackArt, 1.0f));
                        fissures.Add(new(spot, contact + (duration > 0 ? duration : 7), 8.0, contact, movePct, Upheaval: true));
                    }
                    return;
                }
            }

            nextChaseAt = await StepChaseOrMelee(runner, bossId, boss, target, now, nextChaseAt, hits, meleeScale: enraged ? 1.2 : 1.05, meleeEffect: 420);
        }

        // DespairBear.ot phases: >75% -> 0 (6774, state 2), 50..75% -> 1 (6775, state 3),
        // 25..50% -> 2 (6776, state 4), <=25% -> 3 (6777, state 5).
        static int LifePhaseBand(SpawnedMonster boss)
        {
            if (boss.MaxLife == 0) return 0;
            ulong life = boss.Life, max = boss.MaxLife;
            if (life * 4 > max * 3) return 0;
            if (life * 2 > max) return 1;
            if (life * 4 > max) return 2;
            return 3;
        }

        async Task SyncLifePhaseTransition(Player runner, SpawnedMonster boss)
        {
            byte desired = (byte)(2 + LifePhaseBand(boss));
            if (currentTransitionState == desired) return;
            if (await SetMonsterTransition(runner, bossId, boss, desired,
                $"0x02bc Gruthkul 0x{bossId:x} phase {desired - 1} (Transitionable -> {desired})"))
                currentTransitionState = desired;
        }

        async Task EnsureBearCracks(Player runner)
        {
            if (cracksBound) return;
            bool activeOk = await BindCrackPlacements(runner, BearCrackType, crackPlacements, active: true);
            bool inertOk = await BindCrackPlacements(runner, BearCrackInertType, inertCrackPlacements, active: false);
            if (activeOk && inertOk) cracksBound = true;
        }

        bool HasCrackKey(string key)
        {
            for (int i = 0; i < crackObjects.Count; i++)
                if (string.Equals(crackObjects[i].Key, key, StringComparison.Ordinal))
                    return true;
            return false;
        }

        async Task<bool> BindCrackPlacements(Player runner, string objectType,
            List<GlyphQuest.Placement> placements, bool active)
        {
            if (placements.Count == 0
                || QuestObjectTypes.Find(objectType) is not { } info
                || !QuestObject.CanSerialize(info.Components))
                return true;
            int trIdx = QuestObject.TransitionableIndex(info.Components);
            bool allBound = true;
            var prevView = Program.ViewOf.Value;
            Program.ViewOf.Value = null;
            try
            {
                foreach (var p in placements)
                {
                    string key = $"{CrackScenePrefix}{objectType}:{p.X},{p.Y}";
                    if (world.SceneObjects.TryGetValue(key, out var existing))
                    {
                        if (!HasCrackKey(key))
                            crackObjects.Add(new(existing.Id, key, existing.Type, active, trIdx,
                                (existing.Object.GridX, existing.Object.GridY)));
                        if (!Game.Scenes(runner).Contains(existing.Id) && !area.Objects.Has(existing.Id))
                        {
                            if (await Game.SendWorldCreate(runner, existing.Id,
                                () => InstanceEntities.CreateObject(existing.Id,
                                    InstanceEntities.ObjectTypeHash(existing.Type), existing.Object.Blob()),
                                "[Gruthkul] BearCrack", wake: true, awaitBirth: false))
                                Game.Scenes(runner).Add(existing.Id);
                            else
                                allBound = false;
                        }
                        else
                        {
                            Game.Scenes(runner).Add(existing.Id);
                        }
                        continue;
                    }
                    string? model = info.OwnModel ? null : (string.IsNullOrEmpty(p.Model) ? info.Model : p.Model);
                    uint id = world.TakeObjectId();
                    var sceneObj = new QuestObject(p.X, p.Y, info.Components, p.Rotation, p.Z, model,
                        TransitionState: 1)
                    {
                        Flipped = p.Flipped,
                        Scale = p.Scale > 0 && float.IsFinite(p.Scale) ? p.Scale : 1f,
                    };
                    if (!await Game.SendWorldCreate(runner, id,
                        () => InstanceEntities.CreateObject(id,
                            InstanceEntities.ObjectTypeHash(objectType), sceneObj.Blob()),
                        "[Gruthkul] BearCrack", wake: true, awaitBirth: false))
                    {
                        allBound = false;
                        continue;
                    }
                    world.SceneObjects[key] = (id, objectType, sceneObj);
                    if (!HasCrackKey(key))
                        crackObjects.Add(new(id, key, objectType, active, trIdx, (p.X, p.Y)));
                    Game.Scenes(runner).Add(id);
                }
            }
            finally { Program.ViewOf.Value = prevView; }
            return allBound;
        }

        void ApplyEnrage(Player runner, SpawnedMonster boss)
        {
            enraged = true;
            boss.SetTemporaryStats(EnrageStatsKey, EnrageStats);
            boss.RebuildStats();
            runner.Area.Buffs.Set(bossId, new(EnrageBuffRow, bossId));
        }

        async Task LaunchShadowOrbCurtain(Player runner, SpawnedMonster boss, (int X, int Y) aim, int pattern, int effect, double now)
        {
            // 4 cardinal/diagonal curtain directions matching TriggerSpawnersDespairBearProjectiles1..4
            double dirAngle = pattern * (Math.PI / 2.0) + (enraged ? Math.PI / 4.0 : 0.0);
            double perpAngle = dirAngle + Math.PI / 2.0;
            var native = Game.GolemData.Skill(Game.SkillsFor(runner), effect, boss.Level).Stats;
            int count = Math.Clamp(native.GetValueOrDefault(Stat.TriggerSpawnersMaxCount), 1, 32);
            int minDelay = Math.Max(1, native.GetValueOrDefault(Stat.TriggerSpawnersTimeBetweenMinMs));
            int maxDelay = Math.Max(minDelay, native.GetValueOrDefault(Stat.TriggerSpawnersTimeBetweenMaxMs));
            double launch = now;
            double travelDist = 68;
            double speed = enraged ? 22.0 : 18.0;
            double duration = travelDist / speed;

            for (int i = 0; i < count; i++)
            {
                double lateral = (i - (count - 1) / 2.0) * 14.0;
                (int X, int Y) from = (
                    (int)Math.Round(aim.X - Math.Cos(dirAngle) * 34 + Math.Cos(perpAngle) * lateral),
                    (int)Math.Round(aim.Y - Math.Sin(dirAngle) * 34 + Math.Sin(perpAngle) * lateral));
                (int X, int Y) to = (
                    (int)Math.Round(from.X + Math.Cos(dirAngle) * travelDist),
                    (int)Math.Round(from.Y + Math.Sin(dirAngle) * travelDist));
                pendingOrbs.Add(new(launch, from, to, duration));
                launch += (maxDelay == minDelay ? minDelay
                    : Rng.Next(minDelay, maxDelay + 1)) / 1000d;
            }

            // Spawn a lingering dark fissure at an authored BearCrack (BearCracks transition to state 2 on death).
            if (crackObjects.Count > 0)
            {
                CrackObject? chosen = null;
                int activeCount = 0;
                for (int i = 0; i < crackObjects.Count; i++)
                {
                    var candidate = crackObjects[i];
                    if (!candidate.Active) continue;
                    if (Rng.Next(++activeCount) == 0) chosen = candidate;
                }
                chosen ??= crackObjects[Rng.Next(crackObjects.Count)];
                await SpawnTimedEffect(runner, effects, chosen.At, CrackArt, now + 7.5, scale: 1.15f);
                fissures.Add(new(chosen.At, now + 7.5, 10.0));
            }
            else if (crackSpots.Count > 0)
            {
                var crack = crackSpots[Rng.Next(crackSpots.Count)];
                await SpawnTimedEffect(runner, effects, crack, CrackArt, now + 7.5, scale: 1.15f);
                fissures.Add(new(crack, now + 7.5, 10.0));
            }
        }

        async Task StepShadowOrbs(Player runner, SpawnedMonster boss, double now)
        {
            if (pendingDaemonRetires.Count > 0)
            {
                List<uint>? retired = null;
                for (int i = pendingDaemonRetires.Count - 1; i >= 0; i--)
                {
                    if (pendingDaemonRetires[i].At > now) continue;
                    uint did = pendingDaemonRetires[i].Id;
                    pendingDaemonRetires.RemoveAt(i);
                    orbDaemons.Remove(did);
                    if (area.Monsters.TryGetValue(did, out var dm))
                    {
                        SetInvulnerable(runner, did, dm, false, CannotBeDamagedBuff);
                        (retired ??= []).Add(did);
                    }
                }
                if (retired is { Count: > 0 }) await RetireMonsters(runner, retired);
            }
            if (pendingOrbs.Count > 0)
            {
                bool anyDue = false;
                for (int i = 0; i < pendingOrbs.Count; i++)
                    if (pendingOrbs[i].At <= now) { anyDue = true; break; }
                if (anyDue)
                {
                    var due = pendingOrbs.Where(orb => orb.At <= now).OrderBy(orb => orb.At).ToArray();
                    pendingOrbs.RemoveAll(orb => orb.At <= now);
                    foreach (var release in due)
                    {
                        if (stopped || cleaned || !Alive(boss)) break;
                        // Spawn native DespairBearProjectileDaemon[6053] casting DespairBearProjectileSpell[6767];
                        // hit resolution stays solely on the tracked ShadowOrb below so damage is never duplicated.
                        uint did = await SpawnAdd(runner, ProjectileDaemon, boss.Level, release.From, bossId,
                            orbDaemons, friendly: false, entranceGrace: false, rarity: MonsterRarity.Normal,
                            ownedCurrent: () => !stopped && !cleaned && Alive(boss), unrisen: null, scripted: true,
                            onAdmitted: mid =>
                            {
                                if (area.Monsters.TryGetValue(mid, out var admitted))
                                {
                                    admitted.ExcludedFromRemaining = true;
                                    admitted.NonTargetable = admitted.ProjectileUntargetable = true;
                                }
                            });
                        if (did != 0 && area.Monsters.TryGetValue(did, out var dm))
                        {
                            // Enqueue retirement immediately upon spawn so an output throw during BindEffects or
                            // CastAction cannot leak an invulnerable daemon.
                            pendingDaemonRetires.Add(new(did, now + 0.9));
                            dm.ExcludedFromRemaining = true;
                            dm.NonTargetable = dm.ProjectileUntargetable = true;
                            SetInvulnerable(runner, did, dm, true, CannotBeDamagedBuff);
                            await BindEffects(runner, did, dm, [DaemonOrbSpell]);
                            if (stopped || cleaned || !Alive(boss)) break;
                            await CastAction(runner, did, dm, DaemonOrbSpell, release.To, 0.65, now,
                                "[Gruthkul] Projectile Daemon Spell", attackInPlace: true);
                            if (stopped || cleaned || !Alive(boss)) break;
                        }
                        uint fx = await SpawnTimedEffect(runner, effects, release.From, OrbProjArt,
                            now + release.TravelSeconds, scale: 1.05f,
                            still: () => !stopped && !cleaned && Alive(boss));
                        if (stopped || cleaned || !Alive(boss)) break;
                        if (fx != 0)
                        {
                            bool moved = await Game.SendWorldRecord(runner, fx,
                                () => InstanceProtocol.MoveTo(fx, release.To.X, release.To.Y,
                                    (float)release.TravelSeconds, InstanceProtocol.FollowTerrain),
                                null, still: () => !stopped && !cleaned && Alive(boss));
                            if (!moved || stopped || cleaned || !Alive(boss))
                            {
                                effects.RemoveAll(e => e.Id == fx);
                                ArenaHazards.RetireObjects(area, [fx]);
                                if (stopped || cleaned || !Alive(boss)) break;
                                continue;
                            }
                            orbs.Add(new(fx, release.From, release.To, now, now + release.TravelSeconds));
                        }
                    }
                }
            }
            if (orbs.Count == 0) return;
            livingPlayers.Clear();
            try
            {
                foreach (var p in runner.Frames.Players())
                {
                    if (p.Closed || p.LeavingArea || !p.Connection.PlayerSent
                        || !ReferenceEquals(p.Instance, runner.Instance))
                        continue;
                    if (p.PlayerLife > 0 && !p.Paused && !Formulas.InGracePeriod(p))
                        livingPlayers.Add(p);
                }
                var orbAtk = HybridAttack(boss, DamageType.Chaos, 0.45, 0.85, 8, spell: true);
                for (int i = orbs.Count - 1; i >= 0; i--)
                {
                    var orb = orbs[i];
                    var cur = orb.Position(now);
                    bool hitAny = false;
                    for (int pi = 0; pi < livingPlayers.Count; pi++)
                    {
                        var p = livingPlayers[pi];
                        if (orb.Hit.Contains(p)) continue;
                        if (Distance(p.Walk.Position(now), cur) <= 7.5)
                        {
                            orb.Hit.Add(p);
                            hitAny = true;
                            try
                            {
                                await Combat.AddPlayerDebuff(p, SlowDebuffRow, bossId, DespairSlowStats, 2.5);
                                await ArenaHazards.Hit(p, bossId, boss, orbAtk, at => Distance(at, cur) <= 9,
                                    () => !stopped && Alive(boss));
                            }
                            catch (Exception ex) when (ErebixDarkness.IsOutputFailure(p, ex)) { }
                        }
                    }
                    if (now >= orb.Ends || hitAny)
                    {
                        orbs.RemoveAt(i);
                        await SpawnTimedEffect(runner, effects, cur, OrbSurgeArt, now + 0.9, scale: 1.0f);
                    }
                }
            }
            finally { livingPlayers.Clear(); }
        }

        async Task StepFissures(Player runner, SpawnedMonster boss, double now)
        {
            if (fissures.Count == 0)
            {
                await encounter.ResetExposures(runner);
                return;
            }
            var (min, max) = Game.Monsters.BaseDamage(boss.Variety!, boss.Level) ?? (25, 35);
            double dps = (min + max) * 0.42;
            double upheaval = boss.Effects.OverTime(Game.NativeMonsterStat(
                Game.NativeMonsterSkillStats(Game.SkillsFor(runner), 6763, boss.Level),
                Stat.DespairBearUpheavalPhysicalDamageToDealPerMinute), DamageType.Physical) / 60d;
            foreach (var p in runner.Frames.Players())
            {
                if (p.Closed || p.LeavingArea || !p.Connection.PlayerSent
                    || !ReferenceEquals(p.Instance, runner.Instance))
                    continue;
                try
                {
                    if (p.PlayerLife == 0 || p.Paused || Formulas.InGracePeriod(p))
                    {
                        // Base parity: temporary inactivity only clears the exposure's clock and the slow; the entry
                        // (and its carry) survives, unlike the real exit path in Leaving.
                        await encounter.ClearPlayerHazards(p);
                        continue;
                    }
                    var position = p.Walk.Position(now);
                    int slow = 0;
                    for (int i = 0; i < fissures.Count; i++)
                    {
                        var f = fissures[i];
                        if (now >= f.Starts && Distance(position, f.At) <= f.Radius && f.MovementPct < slow)
                            slow = f.MovementPct;
                    }
                    if (slow < 0)
                        await Combat.HoldPlayerDebuff(p, encounter.FissureSlowFor(p), FissureBuffRow, bossId,
                            new Dictionary<uint, int> { [Stat.BaseMovementVelocityPlusPct] = slow });
                    else if (encounter.TryFissureSlow(p, out var holder))
                        await Combat.ReleasePlayerDebuff(p, holder);
                    var exp = encounter.FissureExposureFor(p);
                    await ArenaHazards.Ground(p, exp, now, (at, _) =>
                    {
                        bool regular = false, onUpheaval = false;
                        for (int i = 0; i < fissures.Count; i++)
                        {
                            var f = fissures[i];
                            if (now < f.Starts || Distance(at, f.At) > f.Radius) continue;
                            if (f.Upheaval) onUpheaval = true;
                            else regular = true;
                            if (regular && onUpheaval) break;
                        }
                        var packet = DamagePacket.Empty;
                        if (regular)
                            packet = packet.Add(DamageType.Chaos, new(dps * 0.6, dps * 0.6))
                                .Add(DamageType.Physical, new(dps * 0.4, dps * 0.4));
                        if (upheaval > 0 && onUpheaval)
                            packet = packet.Add(DamageType.Physical, new(upheaval, upheaval));
                        return packet;
                    }, () => !stopped && Alive(boss));
                }
                catch (Exception ex) when (ErebixDarkness.IsOutputFailure(p, ex)) { }
            }
        }

        async Task<bool> ClearBearCracks(Player runner)
        {
            var viewer = LiveViewer(runner, area);
            if (viewer is null) return false;
            bool allCleared = true;
            var prevView = Program.ViewOf.Value;
            Program.ViewOf.Value = null;
            try
            {
                // Retail B41:1622723-1622757: transition every BearCrack and BearCrackInert to state 2 on Gruthkul's
                // death and replace their retained Area.Objects create only after the send succeeds.
                foreach (var crack in crackObjects)
                {
                    if (crack.TransitionableIndex < 0) continue;
                    if (world.SceneObjects.TryGetValue(crack.Key, out var cur) && cur.Object.TransitionState == 2)
                        continue;
                    var bytes = InstanceEntities.TransitionableUpdate(crack.Id, (byte)crack.TransitionableIndex, 2);
                    bool sent = await Game.SendWorldRecord(viewer, crack.Id, () => bytes,
                        $"0x02bc Gruthkul {crack.Type} 0x{crack.Id:x} cleared on death (Transitionable -> 2)",
                        still: () => !stopped);
                    if (!sent)
                    {
                        allCleared = false;
                        continue;
                    }
                    if (world.SceneObjects.TryGetValue(crack.Key, out var entry))
                    {
                        var updated = entry.Object.TransitionState == 2
                            ? entry.Object
                            : entry.Object with { TransitionState = 2 };
                        world.SceneObjects[crack.Key] = (entry.Id, entry.Type, updated);
                        area.Objects.ReplaceCreate(crack.Id,
                            InstanceEntities.CreateObject(crack.Id,
                                InstanceEntities.ObjectTypeHash(entry.Type), updated.Blob()),
                            $"0x02bb Gruthkul {crack.Type} 0x{crack.Id:x} replaced create (TransitionState=2)");
                    }
                }
            }
            finally { Program.ViewOf.Value = prevView; }
            return allCleared;
        }

        async Task Cleanup(Player runner, SpawnedMonster? boss)
        {
            cleaned = true;
            await EnsureBearCracks(runner);
            if (boss is null && bossId != 0) area.Monsters.TryGetValue(bossId, out boss);
            if (boss is not null)
            {
                boss.RemoveTemporaryStats(EnrageStatsKey);
                boss.RebuildStats();
            }
            runner.Area.Buffs.Clear(bossId, EnrageBuffRow, bossId);
            cracksCleared = cracksBound && await ClearBearCracks(runner);
            if (orbDaemons.Count > 0)
            {
                foreach (uint id in orbDaemons)
                    if (area.Monsters.TryGetValue(id, out var dm))
                        SetInvulnerable(runner, id, dm, false, CannotBeDamagedBuff);
                await RetireMonsters(runner, orbDaemons);
                orbDaemons.Clear();
            }
            pendingDaemonRetires.Clear();
            hits.Clear();
            orbs.Clear();
            pendingOrbs.Clear();
            fissures.Clear();
            await encounter.ResetExposures(runner);
            await ClearAllEffects(runner, effects);
            Console.WriteLine(
                "[gateway] Gruthkul defeated; BearCracks transitioned, daemons, orbs and fissures cleared");
        }
    }
}
