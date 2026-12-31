using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Act6To8Driver;
using static CampaignBossHelpers;
using static Program;

/// <summary>
/// Act 6 — The Wetlands (<c>2_6_11</c>) Ryslatha, the Puppet Mistress encounter:
/// <list type="bullet">
/// <item>Ryslatha (<c>InsectSpawnerParasiteBoss[1610]</c>) spawns submerged (<c>Transitionable = 1</c>,
/// <c>EntranceGrace = true</c>, invulnerable &amp; untargetable per <c>PuppetMistress.ot</c>) at <c>mapboss</c>
/// alongside her three <c>ParasiteNestRyslatha[4939]</c> nests.</item>
/// <item>While any nest lives, nests emit authored Ryslatha parasites (<c>ParasitePlatedRyslatha[5103]</c>,
/// <c>ParasiteSpittingRyslatha[5108]</c>, <c>ParasiteViscousRyslatha[5111]</c>, <c>NoRewards = true</c>) and
/// <c>RyslathaCausticGroundDaemon[3113]</c> pulses caustic pools at the room's serialized
/// <c>CausticGroundTargetCooldownSerialized</c> markers.</item>
/// <item>Once all three nests fall, Ryslatha emerges (<c>Transitionable → 2</c> + native <c>Emerge</c> action, boss
/// life bar shown) and fights alongside <c>RyslathaLayEggsDaemon[3114]</c> egg bursts and room caustic hazards.</item>
/// </list>
/// </summary>
// The area, the nest, the boss, the egg, the parasites and the daemons are in RyslathaEncounter.Table.cs.
public sealed partial class RyslathaEncounter : IEncounter
{
    const string PhaseKey = "Ryslatha";
    static readonly int[] BossEffects = [2069, 6266, 3432, 8449, 3434];
    static readonly string[] NestParasites = [PlatedParasite, SpittingParasite, ViscousParasite];
    const int CausticGroundEffect = 5681; // RyslathaMonsterCastGroundEffect
    const int LayEggsEffect1 = 3432;      // RyslathaSummonEgg
    const int LayEggsEffect2 = 3433;      // RyslathaSummonEgg2
    const int MaxLivingParasites = 6;
    const string CausticMarkerType = "Metadata/MiscellaneousObjects/CausticGroundTargetCooldownSerialized";
    const string CausticMarkerPrefix = "RyslathaCaustic/";
    const string ArenaMiddleType = "Metadata/MiscellaneousObjects/ArenaMiddle";
    const string ArenaMiddlePrefix = "RyslathaArena/";

    const string SlideArt = "Metadata/Effects/Spells/monsters_effects/act7/ryslatha/powerslide/rig.ao";
    const string SlideGroundArt = "Metadata/Effects/Spells/monsters_effects/act7/ryslatha/powerslide/ground_rig.ao";
    const string EggExplodeArt = "Metadata/Effects/Spells/monsters_effects/act7/ryslatha/spit_parasite/parasiteeggexplodenew.ao";
    const string SpitArt = "Metadata/Effects/Spells/monsters_effects/act7/ryslatha/spit_parasite/rig.ao";
    const string FlameImpactArt = "Metadata/Effects/Spells/monsters_effects/act7/ryslatha/poison_flamethrower/impact/rig.ao";

    // Per-instance fight and per-player hazard state: the host owns one encounter object for the area instance.
    readonly EncounterContext context;
    readonly Dictionary<Player, ArenaHazards.Exposure> chaosExposures = [];
    Fight? fight;

    internal RyslathaEncounter(EncounterContext context) => this.context = context;

    EncounterOutput Output => context.Output;
    EncounterMath Formulas => context.Formulas;
    EncounterRng Rng => context.Rng;

    // Places the three authored nests alongside Ryslatha (who spawns submerged at mapboss during area population).
    internal static (int X, int Y)? Place(IReadOnlyList<AreaPopulation.RoomPoint> points, Func<int, int, bool> walkable,
        List<AreaPopulation.Spawn> spawns)
    {
        if (Game.Monsters.Find(Nest) is not { Supported: true, Id: Nest } nest
            || Game.Monsters.Find(Boss) is not { Supported: true, Id: Boss }
            || points.FirstOrDefault(p => p.Name == "mapboss") is not { } bossPt
            || AreaPopulation.BossCell(bossPt, walkable) is not { } arena)
            return null;
        var positions = points.Where(p => p.Name == Nest).Select(p => (p.X, p.Y)).Distinct().ToList();
        if (positions.Count != 3 || positions.Any(p => !walkable(p.X, p.Y))) return null;
        foreach (var p in positions)
            spawns.Add(new(nest.Row, p.X, p.Y, MonsterRarity.Unique, "Ryslatha's nest"));
        return arena;
    }

    public bool NeedsBind => false;

    public Task Bind(Player viewer) => Task.CompletedTask;

    public async Task Step(Player runner, double now)
    {
        if (!Current(runner)) return;
        fight ??= HasBoss(runner) ? new Fight(this, runner) : null;
        if (fight is null) return;
        await fight.Step(runner, now);
    }

    public Task Leaving(Player player)
    {
        if (chaosExposures.TryGetValue(player, out var exposure)) exposure.Last = double.NaN;
        chaosExposures.Remove(player);
        return Task.CompletedTask;
    }

    public void Stop()
    {
        fight?.StopAndClear();
        fight = null;
        foreach (var exposure in chaosExposures.Values) exposure.Last = double.NaN;
        chaosExposures.Clear();
    }

    static bool Current(Player player) =>
        player.Layout.Id == Area && Game.CurrentGameWork && player.Connection.PlayerSent
        && !player.Closed && !player.LeavingArea && !player.Paused;

    static bool HasBoss(Player player)
    {
        foreach (var m in player.Area.Monsters.Values)
            if (m.Hostile && m.Variety?.Id is Boss or Nest)
                return true;
        return false;
    }

    ArenaHazards.Exposure ExposureFor(Player player) =>
        chaosExposures.TryGetValue(player, out var exposure) ? exposure : chaosExposures[player] = new();

    bool TryExposure(Player player, out ArenaHazards.Exposure exposure) =>
        chaosExposures.TryGetValue(player, out exposure!);

    void ResetExposures()
    {
        foreach (var exposure in chaosExposures.Values) exposure.Last = double.NaN;
    }

    sealed record ChaosPool((int X, int Y) At, double Ends, double Radius);
    sealed record VolatileEgg(uint Id, (int X, int Y) At, double DetonateAt);
    sealed class CausticDaemonState(uint id, (int X, int Y) spot, double nextCastAt)
    {
        public readonly uint Id = id;
        public readonly (int X, int Y) Spot = spot;
        public double NextCastAt = nextCastAt;
        public bool EffectsBound;
    }

    sealed class Fight
    {
        readonly RyslathaEncounter encounter;
        readonly GameArea area;
        readonly InstanceWorld world;
        readonly List<(int X, int Y)> causticDaemonSpots;
        readonly List<ArenaMarker> causticMarkers;
        readonly List<ArenaMarker> arenaMiddleMarkers;
        readonly (int X, int Y)? cachedMiddle;
        readonly List<TimedEffect> effects = [];
        readonly List<ScheduledHit> hits = [];
        readonly List<ChaosPool> pools = [];
        readonly List<VolatileEgg> eggs = [];
        readonly HashSet<uint> eggIds = [];
        readonly HashSet<uint> parasites = [];
        readonly HashSet<uint> trackedDaemons = [];
        readonly List<CausticDaemonState> causticDaemons = [];
        readonly List<KeyValuePair<uint, SpawnedMonster>> livingNests = [];
        readonly List<Player> livingPlayers = [];
        EncounterOutput Output => encounter.Output;
        EncounterMath Formulas => encounter.Formulas;
        EncounterRng Rng => encounter.Rng;
        uint bossId, layEggsDaemonId;
        bool initialized, emerged, cleaned, bossSeen, daemonsSpawned, arenaMarkersBound, layEggsEffectsBound;
        bool Stopped;
        int parasiteCursor, eggDaemonCastCursor;
        double nextChaseAt, nextSlideAt, nextEggAt, nextBreathAt, nextNestParasiteAt, nextDaemonEggAt;
        double nextEggDaemonRetryAt;

        public Fight(RyslathaEncounter encounter, Player owner)
        {
            this.encounter = encounter;
            area = owner.Area;
            world = owner.Instance.World;
            var placed = AreaPlacements(owner);
            var middlePlaced = placed.Of(ArenaMiddleType);
            cachedMiddle = middlePlaced.FirstOrDefault() is { } m ? (m.X, m.Y) : null;
            arenaMiddleMarkers = RegisterSceneMarkers(owner.Instance, ArenaMiddlePrefix, middlePlaced);
            causticDaemonSpots = [.. placed.Of(CausticDaemon).Select(p => (p.X, p.Y)).Distinct()];
            causticMarkers = RegisterSceneMarkers(owner.Instance, CausticMarkerPrefix, placed.Of(CausticMarkerType));
        }

        public void StopAndClear()
        {
            Stopped = true;
            uint savedBoss = bossId, savedEggDaemon = layEggsDaemonId;
            bool wasSubmerged = !emerged;
            HashSet<uint> invulnSet = [.. trackedDaemons];
            for (int i = 0; i < causticDaemons.Count; i++) invulnSet.Add(causticDaemons[i].Id);
            if (savedEggDaemon != 0) invulnSet.Add(savedEggDaemon);
            List<uint> invulnDaemons = [.. invulnSet];
            HashSet<uint> retireSet = [.. eggIds, .. parasites, .. invulnSet];
            for (int i = 0; i < eggs.Count; i++) retireSet.Add(eggs[i].Id);
            List<uint> retiring = [.. retireSet];
            uint[] effectIds = effects.Count > 0 ? [.. effects.Select(f => f.Id)] : [];

            eggs.Clear();
            eggIds.Clear();
            parasites.Clear();
            trackedDaemons.Clear();
            causticDaemons.Clear();
            layEggsDaemonId = 0;
            layEggsEffectsBound = false;
            effects.Clear();
            hits.Clear();
            pools.Clear();
            livingNests.Clear();
            livingPlayers.Clear();

            void Retire(GameArea current)
            {
                if (savedBoss != 0 && current.Monsters.TryGetValue(savedBoss, out var boss))
                {
                    if (wasSubmerged) boss.EntranceGrace = false;
                    boss.NonTargetable = boss.ProjectileUntargetable = false;
                    ClearInvulnerableOnUnload(current, savedBoss, boss, CannotBeDamagedBuff);
                }
                foreach (uint did in invulnDaemons)
                    if (current.Monsters.TryGetValue(did, out var dm))
                        ClearInvulnerableOnUnload(current, did, dm, CannotBeDamagedBuff);
                if (retiring.Count > 0) RetireMonsters(current, world, retiring);
                if (effectIds.Length > 0) ArenaHazards.RetireObjects(current, effectIds);
            }
            if (area.Driven && !area.Owned) area.Defer(Retire);
            else Retire(area);
        }

        public async Task Step(Player runner, double now)
        {
            if (Stopped || !Game.CurrentGameWork || runner.Paused) return;
            await ExpireEffects(runner, effects, now);
            await ResolveHits(runner, hits, effects, now, () => !Stopped);
            for (int i = pools.Count - 1; i >= 0; i--)
                if (now >= pools[i].Ends)
                    pools.RemoveAt(i);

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
                // The boss body can be shattered/removed before Cleanup runs.
                if (bossSeen && !cleaned) await Cleanup(runner);
                return;
            }
            bossSeen = true;

            if (!Alive(boss))
            {
                if (!cleaned) await Cleanup(runner);
                return;
            }

            var pos = boss.Walk.Position(now);

            // Submerged phase: keep Ryslatha dormant and invulnerable until all three nests die.
            if (!emerged)
            {
                bool alreadyEmerged = runner.Instance.HasState(PhaseFlag(PhaseKey, 0));
                if (alreadyEmerged)
                {
                    if (!await RestoreEmerged(runner, boss)) return;
                }
                else
                {
                    livingNests.Clear();
                    foreach (var pair in runner.Area.Monsters)
                        if (pair.Value.Hostile && pair.Value.Variety?.Id == Nest && Alive(pair.Value))
                            livingNests.Add(pair);

                    if (livingNests.Count > 0)
                    {
                        HoldSubmerged(runner, boss);
                        await StepChaosGround(runner, boss, now);
                        var nearArena = NearestLivingTarget(runner, cachedMiddle ?? pos, now, maxRange: 145);
                        if (nearArena is not null)
                        {
                            await EnsureArenaDaemons(runner, boss, pos, now);
                            await StepCausticDaemons(runner, nearArena, now);
                            await StepNestParasites(runner, boss, livingNests, now);
                        }
                        return;
                    }
                    if (!await EmergeRyslatha(runner, boss, pos, now)) return;
                }
            }

            if (!initialized)
            {
                initialized = true;
                boss.Aggro = true;
                MarkStarted(runner.Instance, PhaseKey);
                await BindEffects(runner, bossId, boss, BossEffects);
                await EnsureBossBar(runner, bossId, boss);
                nextSlideAt = now + 5.5;
                nextEggAt = now + 4.5;
                nextBreathAt = now + 7.5;
                nextDaemonEggAt = now + 6.5;
                Console.WriteLine($"[gateway] Ryslatha controller active for 0x{bossId:x}");
            }
            else
            {
                await EnsureBossBar(runner, bossId, boss);
            }

            await StepEggs(runner, boss, now);
            await StepChaosGround(runner, boss, now);

            var target = NearestLivingTarget(runner, pos, now, maxRange: 135, awakeId: bossId);
            if (target is null) return;
            boss.Target = target;

            await EnsureArenaDaemons(runner, boss, pos, now);
            await StepCausticDaemons(runner, target, now);
            await StepLayEggsDaemon(runner, boss, now);

            if (!CanAct(boss, now)) return;

            var aim = target.Walk.Position(now);
            double dist = Distance(pos, aim);

            // RyslathaSlide[8449] — powerslide leaving caustic chaos ground trail
            if (now >= nextSlideAt && dist is >= 10 and <= 55)
            {
                nextSlideAt = now + 9.0;
                var dest = WalkableNear(runner, aim);
                if (await CastAction(runner, bossId, boss, 8449, dest, 1.35, now, "[Ryslatha] Powerslide") is { } gen)
                {
                    await SpawnTimedEffect(runner, effects, pos, SlideArt, now + 1.4, scale: 1.15f);
                    for (int s = 0; s <= 3; s++)
                    {
                        double t = s / 3.0;
                        var pt = WalkableNear(runner, (
                            (int)Math.Round(pos.X + (dest.X - pos.X) * t),
                            (int)Math.Round(pos.Y + (dest.Y - pos.Y) * t)));
                        await SpawnTimedEffect(runner, effects, pt, SlideGroundArt, now + 7.5, scale: 1.0f);
                        pools.Add(new(pt, now + 7.5, 8.5));
                    }
                    boss.Walk.Teleport(dest.X, dest.Y, now);
                    await Output.SendWorldRecord(runner, bossId, InstanceProtocol.Teleport(bossId, dest.X, dest.Y, worldZ: InstanceProtocol.FollowTerrainZ), null);
                    hits.Add(new(now + 0.6, bossId, boss, dest, 12,
                        HybridAttack(boss, DamageType.Chaos, 0.7, 0.7, 12), gen));
                    return;
                }
            }

            // RyslathaSummonEgg[3432] — volatile brood eggs
            if (now >= nextEggAt)
            {
                nextEggAt = now + 8.5;
                if (eggs.Count < 6 && await CastAction(runner, bossId, boss, 3432, aim, 1.0, now, "[Ryslatha] Spawn Eggs") is not null)
                {
                    await SpawnEggCluster(runner, boss, aim, 3, now, bossId);
                    return;
                }
            }

            // FlamebreathParasiteBoss[6266] — caustic/fire breath cone
            if (now >= nextBreathAt && dist <= 36)
            {
                nextBreathAt = now + 6.5;
                if (await CastAction(runner, bossId, boss, 6266, aim, 1.35, now, "[Ryslatha] Caustic Breath") is { } gen)
                {
                    double angle = Math.Atan2(aim.Y - pos.Y, aim.X - pos.X);
                    var atk = HybridAttack(boss, DamageType.Chaos, 0.0, 1.15, 32, spell: true);
                    await SpawnTimedEffect(runner, effects, aim, FlameImpactArt, now + 1.2, scale: 1.2f);
                    await HitBeamLine(runner, bossId, boss, pos, angle, 34, 8.0, atk, () => !Stopped && Alive(boss));
                    pools.Add(new(WalkableNear(runner, aim), now + 6.0, 9.0));
                    await SpawnTimedEffect(runner, effects, aim, SlideGroundArt, now + 6.0, scale: 1.0f);
                    return;
                }
            }

            // InsectSpawnerSpitParasiteBoss[2069] ranged spit / chase
            if (dist <= 45)
            {
                if (await CastAction(runner, bossId, boss, 2069, aim, 1.1, now, "[Ryslatha] Parasite Spit") is { } gen)
                {
                    hits.Add(new(now + 0.65, bossId, boss, aim, 9.5,
                        Infesting(runner, boss, 2069, ElementalSpellAttack(boss, DamageType.Chaos, 0.9, 9.5)),
                        gen, SpitArt, 1.0f));
                    return;
                }
            }

            nextChaseAt = await StepChaseOrMelee(runner, bossId, boss, target, now, nextChaseAt, hits, meleeScale: 0.95, meleeEffect: 2069);
        }

        void HoldSubmerged(Player runner, SpawnedMonster boss)
        {
            boss.EntranceGrace = true;
            boss.Aggro = false;
            boss.Target = null;
            boss.NonTargetable = boss.ProjectileUntargetable = true;
            if (!boss.DamageImmune || boss.Effects[Stat.BaseCannotBeDamaged] == 0)
                SetInvulnerable(runner, bossId, boss, true, CannotBeDamagedBuff);
        }

        async Task<bool> RestoreEmerged(Player runner, SpawnedMonster boss)
        {
            var viewer = LiveViewer(runner, area);
            if (viewer is null) return false;
            if (world.MonsterOrigins.TryGetValue(bossId, out var origin)
                && origin.Object.TransitionState != 2
                && !await SetMonsterTransition(viewer, bossId, boss, 2,
                    $"0x02bc Ryslatha 0x{bossId:x} restored emerged (Transitionable -> 2)"))
                return false;
            emerged = true;
            boss.EntranceGrace = false;
            boss.Aggro = true;
            boss.NonTargetable = boss.ProjectileUntargetable = false;
            if (boss.DamageImmune || boss.Effects[Stat.BaseCannotBeDamaged] != 0)
                SetInvulnerable(viewer, bossId, boss, false, CannotBeDamagedBuff);
            return true;
        }

        async Task<bool> EmergeRyslatha(Player runner, SpawnedMonster boss, (int X, int Y) pos, double now)
        {
            var viewer = LiveViewer(runner, area);
            if (viewer is null) return false;
            var instance = viewer.Instance;
            var variety = boss.Variety;
            if (variety is not null)
            {
                int trIdx = QuestObject.TransitionableIndex(variety.ComponentsOrBase);
                if (trIdx >= 0 && Game.Emerges.SkillId is ushort emergeSkill)
                {
                    ushort seq = boss.NextSequence();
                    byte[] transition = InstanceEntities.TransitionableUpdate(bossId, (byte)trIdx, 2);
                    byte[] emergeStart = InstanceProtocol.ActionStarted(bossId, pos.X, pos.Y, pos.X, pos.Y,
                        emergeSkill, seq, 0x0800, bossId);
                    byte[] emergeEnd = InstanceProtocol.ActionEnded(bossId);
                    double emergeSeconds = Game.Emerges.Seconds(variety);
                    bool sent = await Game.SendWorldRecordsResult(viewer, bossId,
                        () => [transition, emergeStart, emergeEnd],
                        $"0x01ab Ryslatha 0x{bossId:x} emerges at ({pos.X}, {pos.Y}): Transitionable -> 2",
                        still: () => !Stopped && Alive(boss));
                    if (!sent) return false;
                    boss.BusyUntil = Math.Max(boss.BusyUntil, now + emergeSeconds);
                    if (world.MonsterOrigins.TryGetValue(bossId, out var origin))
                        world.MonsterOrigins[bossId] = origin with
                        {
                            Object = origin.Object with { TransitionState = 2 },
                        };
                }
                else if (!await SetMonsterTransition(viewer, bossId, boss, 2,
                    $"0x02bc Ryslatha 0x{bossId:x} emerges (Transitionable -> 2)"))
                {
                    return false;
                }
            }
            emerged = true;
            MarkPhaseCompleted(instance, PhaseKey, 0);
            boss.EntranceGrace = false;
            boss.Aggro = true;
            boss.NonTargetable = boss.ProjectileUntargetable = false;
            SetInvulnerable(viewer, bossId, boss, false, CannotBeDamagedBuff);
            await EnsureBossBar(viewer, bossId, boss);
            Console.WriteLine($"[gateway] Ryslatha 0x{bossId:x}: all 3 nests destroyed; emerging from submerged state");
            return true;
        }

        async Task StepNestParasites(Player runner, SpawnedMonster boss,
            List<KeyValuePair<uint, SpawnedMonster>> livingNests, double now)
        {
            if (now < nextNestParasiteAt || livingNests.Count == 0) return;
            parasites.RemoveWhere(id => !area.Monsters.TryGetValue(id, out var m) || !Alive(m));
            if (parasites.Count >= MaxLivingParasites)
            {
                nextNestParasiteAt = now + 2.5;
                return;
            }
            nextNestParasiteAt = now + 5.0;
            var nest = livingNests[parasiteCursor % livingNests.Count];
            var nestPos = nest.Value.Walk.Position(now);
            int toSpawn = Math.Min(2, MaxLivingParasites - parasites.Count);
            for (int i = 0; i < toSpawn; i++)
            {
                if (Stopped || cleaned || !Alive(boss)) break;
                string kind = NestParasites[parasiteCursor++ % NestParasites.Length];
                var spot = RingSpot(runner, nestPos, Rng.NextDouble() * Math.Tau, 7 + i * 3);
                await SpawnAdd(runner, kind, boss.Level, spot, nest.Key, parasites,
                    ownedCurrent: () => !Stopped && !cleaned && Alive(boss));
            }
        }

        async Task EnsureArenaDaemons(Player runner, SpawnedMonster boss, (int X, int Y) bossPos, double now)
        {
            if (!arenaMarkersBound)
            {
                bool middleBound = arenaMiddleMarkers.Count == 0
                    || await BindSceneMarkers(runner, arenaMiddleMarkers, "[Ryslatha] arena middle");
                bool causticBound = causticMarkers.Count == 0
                    || await BindSceneMarkers(runner, causticMarkers, "[Ryslatha] caustic marker");
                arenaMarkersBound = middleBound && causticBound;
            }
            if (!daemonsSpawned)
            {
                // Rediscover surviving daemons synchronously before any await so hot-reload/re-entry never
                // duplicates or loses track of existing daemons across awaits.
                foreach (var (id, m) in area.Monsters)
                {
                    if (!m.Hostile || !Alive(m) || trackedDaemons.Contains(id)) continue;
                    if (m.Variety?.Id == CausticDaemon)
                    {
                        trackedDaemons.Add(id);
                        causticDaemons.Add(new(id, m.Walk.Position(now), now + 1.4 + causticDaemons.Count * 0.4));
                        m.ExcludedFromRemaining = true;
                        m.NonTargetable = m.ProjectileUntargetable = true;
                        SetInvulnerable(runner, id, m, true, CannotBeDamagedBuff);
                    }
                    else if (m.Variety?.Id == LayEggsDaemon && layEggsDaemonId == 0)
                    {
                        trackedDaemons.Add(id);
                        layEggsDaemonId = id;
                        layEggsEffectsBound = false;
                        m.ExcludedFromRemaining = true;
                        m.NonTargetable = m.ProjectileUntargetable = true;
                        SetInvulnerable(runner, id, m, true, CannotBeDamagedBuff);
                    }
                }
                for (int c = 0; c < causticDaemons.Count; c++)
                {
                    var entry = causticDaemons[c];
                    if (entry.EffectsBound || !area.Monsters.TryGetValue(entry.Id, out var cm) || !Alive(cm)) continue;
                    await BindEffects(runner, entry.Id, cm, [CausticGroundEffect]);
                    if (Stopped || cleaned || !Alive(boss)) return;
                    entry.EffectsBound = true;
                }
                if (layEggsDaemonId != 0 && !layEggsEffectsBound
                    && area.Monsters.TryGetValue(layEggsDaemonId, out var existingEgg) && Alive(existingEgg))
                {
                    await BindEffects(runner, layEggsDaemonId, existingEgg, [LayEggsEffect1, LayEggsEffect2]);
                    if (Stopped || cleaned || !Alive(boss)) return;
                    layEggsEffectsBound = true;
                }
                for (int i = 0; i < causticDaemonSpots.Count && causticDaemons.Count < causticDaemonSpots.Count; i++)
                {
                    if (Stopped || cleaned || !Alive(boss)) return;
                    var spot = causticDaemonSpots[i];
                    bool spotCovered = false;
                    for (int c = 0; c < causticDaemons.Count; c++)
                        if (causticDaemons[c].Spot == spot
                            && area.Monsters.TryGetValue(causticDaemons[c].Id, out var existingC) && Alive(existingC))
                        { spotCovered = true; break; }
                    if (spotCovered) continue;

                    CausticDaemonState? spawnedState = null;
                    uint did = await SpawnAdd(runner, CausticDaemon, boss.Level, spot, bossId, track: trackedDaemons,
                        friendly: false, entranceGrace: false, rarity: MonsterRarity.Normal,
                        ownedCurrent: () => !Stopped && !cleaned && Alive(boss), unrisen: null, scripted: true,
                        onAdmitted: mid =>
                        {
                            spawnedState = new(mid, spot, now + 1.4 + i * 0.5 + Rng.NextDouble() * 0.4);
                            causticDaemons.Add(spawnedState);
                            if (area.Monsters.TryGetValue(mid, out var admitted))
                            {
                                admitted.ExcludedFromRemaining = true;
                                admitted.NonTargetable = admitted.ProjectileUntargetable = true;
                            }
                        });
                    if (Stopped || cleaned || !Alive(boss)) return;
                    if (did == 0 || !area.Monsters.TryGetValue(did, out var dm)) continue;
                    dm.ExcludedFromRemaining = true;
                    dm.NonTargetable = dm.ProjectileUntargetable = true;
                    SetInvulnerable(runner, did, dm, true, CannotBeDamagedBuff);
                    await BindEffects(runner, did, dm, [CausticGroundEffect]);
                    if (Stopped || cleaned || !Alive(boss)) return;
                    if (spawnedState is not null) spawnedState.EffectsBound = true;
                }
                if (causticDaemons.Count >= causticDaemonSpots.Count)
                    daemonsSpawned = true;
            }
            bool needEggDaemon = layEggsDaemonId == 0
                || !area.Monsters.TryGetValue(layEggsDaemonId, out var existingEggDaemon)
                || !Alive(existingEggDaemon);
            if (needEggDaemon && now >= nextEggDaemonRetryAt)
            {
                nextEggDaemonRetryAt = now + 2.0;
                var spot = cachedMiddle ?? bossPos;
                uint lid = await SpawnAdd(runner, LayEggsDaemon, boss.Level, spot, bossId, track: trackedDaemons,
                    friendly: false, entranceGrace: false, rarity: MonsterRarity.Normal,
                    ownedCurrent: () => !Stopped && !cleaned && Alive(boss), unrisen: null, scripted: true,
                    onAdmitted: mid =>
                    {
                        layEggsDaemonId = mid;
                        nextEggDaemonRetryAt = 0;
                        layEggsEffectsBound = false;
                        if (area.Monsters.TryGetValue(mid, out var admitted))
                        {
                            admitted.ExcludedFromRemaining = true;
                            admitted.NonTargetable = admitted.ProjectileUntargetable = true;
                        }
                    });
                if (Stopped || cleaned || !Alive(boss)) return;
                if (lid != 0 && area.Monsters.TryGetValue(lid, out var ldm))
                {
                    ldm.ExcludedFromRemaining = true;
                    ldm.NonTargetable = ldm.ProjectileUntargetable = true;
                    SetInvulnerable(runner, lid, ldm, true, CannotBeDamagedBuff);
                    await BindEffects(runner, lid, ldm, [LayEggsEffect1, LayEggsEffect2]);
                    if (Stopped || cleaned || !Alive(boss)) return;
                    layEggsEffectsBound = true;
                }
            }
        }

        async Task StepCausticDaemons(Player runner, Player target, double now)
        {
            if (causticDaemons.Count == 0) return;
            var aim = target.Walk.Position(now);
            var scenes = Game.Scenes(runner);

            for (int i = 0; i < causticDaemons.Count; i++)
            {
                var daemon = causticDaemons[i];
                if (now < daemon.NextCastAt) continue;
                if (!area.Monsters.TryGetValue(daemon.Id, out var dm) || !Alive(dm) || !CanAct(dm, now)) continue;
                if (!daemon.EffectsBound)
                {
                    SetInvulnerable(runner, daemon.Id, dm, true, CannotBeDamagedBuff);
                    await BindEffects(runner, daemon.Id, dm, [CausticGroundEffect]);
                    if (Stopped || cleaned) return;
                    daemon.EffectsBound = true;
                }
                daemon.NextCastAt = now + 3.2 + Rng.NextDouble() * 1.2;

                ArenaMarker? chosenMarker = null;
                double bestScore = double.PositiveInfinity;
                for (int m = 0; m < causticMarkers.Count; m++)
                {
                    var candidate = causticMarkers[m];
                    if (!scenes.Contains(candidate.Id)
                        || runner.Area.Delta.HasCreateFor(candidate.Id, runner))
                        continue;
                    bool covered = false;
                    for (int p = 0; p < pools.Count; p++)
                    {
                        if (Distance((candidate.X, candidate.Y), pools[p].At) < 9) { covered = true; break; }
                    }
                    if (covered) continue;
                    double daemonDist = Distance((candidate.X, candidate.Y), daemon.Spot);
                    double playerDist = Distance((candidate.X, candidate.Y), aim);
                    double score = daemonDist <= 85 ? playerDist + daemonDist * 0.25 : 1000 + daemonDist;
                    if (score < bestScore) { bestScore = score; chosenMarker = candidate; }
                }

                var drop = chosenMarker is not null
                    ? (chosenMarker.X, chosenMarker.Y)
                    : RingSpot(runner, daemon.Spot, Rng.NextDouble() * Math.Tau, 10);

                if (await CastAction(runner, daemon.Id, dm, CausticGroundEffect, drop, 1.0, now,
                    "[Ryslatha] Caustic Daemon pool", targetObjectId: chosenMarker?.Id) is not null)
                {
                    await SpawnTimedEffect(runner, effects, drop, SlideGroundArt, now + 4.5, scale: 1.0f);
                    pools.Add(new(drop, now + 4.5, 8.5));
                }
            }
        }

        async Task StepLayEggsDaemon(Player runner, SpawnedMonster boss, double now)
        {
            if (layEggsDaemonId == 0 || !area.Monsters.TryGetValue(layEggsDaemonId, out var daemon) || !Alive(daemon))
                return;
            if (!layEggsEffectsBound)
            {
                SetInvulnerable(runner, layEggsDaemonId, daemon, true, CannotBeDamagedBuff);
                await BindEffects(runner, layEggsDaemonId, daemon, [LayEggsEffect1, LayEggsEffect2]);
                if (Stopped || cleaned || !Alive(boss)) return;
                layEggsEffectsBound = true;
            }
            if (now < nextDaemonEggAt || eggs.Count >= 6 || !CanAct(daemon, now)) return;

            var middleMarker = arenaMiddleMarkers.FirstOrDefault(m =>
                Game.Scenes(runner).Contains(m.Id) && !runner.Area.Delta.HasCreateFor(m.Id, runner));
            var targetSpot = middleMarker is not null
                ? (middleMarker.X, middleMarker.Y)
                : cachedMiddle ?? boss.Walk.Position(now);

            nextDaemonEggAt = now + 10.5;
            int effect = (eggDaemonCastCursor++ & 1) == 0 ? LayEggsEffect1 : LayEggsEffect2;
            if (await CastAction(runner, layEggsDaemonId, daemon, effect, targetSpot, 1.5, now,
                "[Ryslatha] Lay Eggs Daemon", targetObjectId: middleMarker?.Id) is not null)
                await SpawnEggCluster(runner, boss, targetSpot, 3, now, layEggsDaemonId);
        }

        async Task SpawnEggCluster(Player runner, SpawnedMonster boss, (int X, int Y) aim,
            int count, double now, uint summonerId)
        {
            var rng = Rng;
            for (int i = 0; i < count && eggs.Count < 6; i++)
            {
                if (Stopped || cleaned || !Alive(boss)) break;
                var eSpot = RingSpot(runner, aim, rng.NextDouble() * Math.Tau, 6 + i * 5);
                double detonateAt = now + 3.2 + i * 0.35;
                await SpawnAdd(runner, Egg, boss.Level, eSpot, summonerId, track: eggIds,
                    friendly: false, entranceGrace: false, rarity: MonsterRarity.Normal,
                    ownedCurrent: () => !Stopped && !cleaned && Alive(boss), unrisen: null, scripted: false,
                    onAdmitted: mid => eggs.Add(new(mid, eSpot, detonateAt)));
                if (Stopped || cleaned || !Alive(boss)) break;
            }
        }

        async Task StepEggs(Player runner, SpawnedMonster boss, double now)
        {
            if (eggs.Count == 0) return;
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
                for (int i = eggs.Count - 1; i >= 0; i--)
                {
                    var egg = eggs[i];
                    if (!runner.Area.Monsters.TryGetValue(egg.Id, out var em) || !Alive(em))
                    {
                        eggs.RemoveAt(i);
                        eggIds.Remove(egg.Id);
                        continue;
                    }
                    bool close = false;
                    for (int pi = 0; pi < livingPlayers.Count; pi++)
                    {
                        if (Distance(livingPlayers[pi].Walk.Position(now), egg.At) <= 7)
                        {
                            close = true;
                            break;
                        }
                    }
                    if (!close && now < egg.DetonateAt) continue;
                    eggs.RemoveAt(i);
                    eggIds.Remove(egg.Id);
                    await RetireMonsters(runner, [egg.Id]);
                    await SpawnTimedEffect(runner, effects, egg.At, EggExplodeArt, now + 1.2, scale: 1.2f);
                    pools.Add(new(egg.At, now + 5.5, 8.0));
                    var atk = Infesting(runner, boss, 6894, ElementalSpellAttack(boss, DamageType.Chaos, 1.15, 11));
                    for (int pi = 0; pi < livingPlayers.Count; pi++)
                    {
                        var p = livingPlayers[pi];
                        try
                        {
                            await ArenaHazards.Hit(p, bossId, boss, atk, at => Distance(at, egg.At) <= 11,
                                () => !Stopped && Alive(boss));
                        }
                        catch (Exception ex) when (ErebixDarkness.IsOutputFailure(p, ex)) { }
                    }
                }
            }
            finally { livingPlayers.Clear(); }
        }

        // The authored spit (2069) and egg burst (SpellNovaRyslathaEgg, 6894) keep their skills' Infested debuff.
        static MonsterAttack Infesting(Player runner, SpawnedMonster boss, int effect, MonsterAttack attack)
        {
            var stats = Game.GolemData.Skill(Game.SkillsFor(runner), effect, boss.Level).Stats;
            return attack with { HitDebuffs = Game.MonsterSkillHitDebuffs(stat => stats.GetValueOrDefault(stat)) };
        }

        async Task StepChaosGround(Player runner, SpawnedMonster boss, double now)
        {
            if (pools.Count == 0)
            {
                encounter.ResetExposures();
                return;
            }
            var (min, max) = Game.Monsters.BaseDamage(boss.Variety!, boss.Level) ?? (22, 32);
            double chaosDps = (min + max) * 0.42;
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
                        for (int i = 0; i < pools.Count; i++)
                            if (Distance(at, pools[i].At) <= pools[i].Radius)
                                return DamagePacket.Of(DamageType.Chaos, chaosDps, chaosDps);
                        return DamagePacket.Empty;
                    }, () => !Stopped && Alive(boss));
                }
                catch (Exception ex) when (ErebixDarkness.IsOutputFailure(p, ex)) { }
            }
        }

        async Task Cleanup(Player runner)
        {
            cleaned = true;
            hits.Clear();
            pools.Clear();
            encounter.ResetExposures();
            HashSet<uint> invulnSet = [.. trackedDaemons];
            for (int i = 0; i < causticDaemons.Count; i++) invulnSet.Add(causticDaemons[i].Id);
            if (layEggsDaemonId != 0) invulnSet.Add(layEggsDaemonId);
            foreach (uint did in invulnSet)
                if (area.Monsters.TryGetValue(did, out var dm))
                    SetInvulnerable(runner, did, dm, false, CannotBeDamagedBuff);
            HashSet<uint> retireSet = [.. eggIds, .. parasites, .. invulnSet];
            for (int i = 0; i < eggs.Count; i++) retireSet.Add(eggs[i].Id);
            await RetireMonsters(runner, retireSet);
            eggs.Clear();
            eggIds.Clear();
            parasites.Clear();
            trackedDaemons.Clear();
            causticDaemons.Clear();
            layEggsDaemonId = 0;
            layEggsEffectsBound = false;
            await ClearAllEffects(runner, effects);
            Console.WriteLine("[gateway] Ryslatha defeated; parasites, daemons, eggs, and caustic pools cleared");
        }
    }
}
