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

    static bool HasBoss(Player player) =>
        player.Area.Monsters.Values.Any(m => m.Hostile && m.Variety?.Id is Boss or Nest);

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

    sealed class Fight
    {
        readonly RyslathaEncounter encounter;
        readonly GameArea area;
        readonly InstanceWorld world;
        readonly List<(int X, int Y)> causticDaemonSpots;
        readonly List<ArenaMarker> causticMarkers;
        readonly (int X, int Y)? cachedMiddle;
        readonly List<TimedEffect> effects = [];
        readonly List<ScheduledHit> hits = [];
        readonly List<ChaosPool> pools = [];
        readonly List<VolatileEgg> eggs = [];
        readonly HashSet<uint> parasites = [];
        readonly HashSet<uint> causticDaemons = [];
        EncounterOutput Output => encounter.Output;
        EncounterMath Formulas => encounter.Formulas;
        EncounterRng Rng => encounter.Rng;
        uint bossId, layEggsDaemonId;
        bool initialized, emerged, cleaned, bossSeen, daemonsSpawned, causticMarkersBound;
        bool Stopped;
        int parasiteCursor, eggDaemonCastCursor;
        double nextChaseAt, nextSlideAt, nextEggAt, nextBreathAt, nextNestParasiteAt, nextCausticDaemonAt, nextDaemonEggAt;

        public Fight(RyslathaEncounter encounter, Player owner)
        {
            this.encounter = encounter;
            area = owner.Area;
            world = owner.Instance.World;
            var placed = AreaPlacements(owner);
            cachedMiddle = placed.Of("Metadata/MiscellaneousObjects/ArenaMiddle").FirstOrDefault() is { } m ? (m.X, m.Y) : null;
            causticDaemonSpots = [.. placed.Of(CausticDaemon).Select(p => (p.X, p.Y)).Distinct()];
            causticMarkers = RegisterSceneMarkers(owner.Instance, CausticMarkerPrefix, placed.Of(CausticMarkerType));
        }

        public void StopAndClear()
        {
            Stopped = true;
            if (bossId != 0 && area.Monsters.TryGetValue(bossId, out var boss))
            {
                if (!emerged) boss.EntranceGrace = false;
                ClearInvulnerableOnUnload(area, bossId, boss, CannotBeDamagedBuff);
            }
            List<uint> retiring = [.. eggs.Select(e => e.Id), .. parasites, .. causticDaemons];
            if (layEggsDaemonId != 0) retiring.Add(layEggsDaemonId);
            foreach (uint did in causticDaemons)
                if (area.Monsters.TryGetValue(did, out var dm))
                    ClearInvulnerableOnUnload(area, did, dm, CannotBeDamagedBuff);
            if (layEggsDaemonId != 0 && area.Monsters.TryGetValue(layEggsDaemonId, out var ldm))
                ClearInvulnerableOnUnload(area, layEggsDaemonId, ldm, CannotBeDamagedBuff);
            RetireMonsters(area, world, retiring);
            eggs.Clear();
            parasites.Clear();
            causticDaemons.Clear();
            layEggsDaemonId = 0;
            if (effects.Count > 0) ArenaHazards.RetireObjects(area, [.. effects.Select(f => f.Id)]);
            effects.Clear();
            hits.Clear();
            pools.Clear();
        }

        public async Task Step(Player runner, double now)
        {
            if (Stopped || !Game.CurrentGameWork || runner.Paused) return;
            await ExpireEffects(runner, effects, now);
            await ResolveHits(runner, hits, effects, now, () => !Stopped);
            pools.RemoveAll(p => now >= p.Ends);

            var bossEntry = runner.Area.Monsters.FirstOrDefault(p => p.Value.Hostile && p.Value.Variety?.Id == Boss);
            if (bossEntry.Value is null)
            {
                // The boss body can be shattered/removed before Cleanup runs.
                if (bossSeen && !cleaned) await Cleanup(runner);
                return;
            }
            bossSeen = true;
            var boss = bossEntry.Value;
            bossId = bossEntry.Key;

            if (!Alive(boss))
            {
                if (!cleaned) await Cleanup(runner);
                return;
            }

            var pos = boss.Walk.Position(now);
            bool alreadyEmerged = runner.Instance.HasState(PhaseFlag(PhaseKey, 0));
            var livingNests = runner.Area.Monsters
                .Where(p => p.Value.Hostile && p.Value.Variety?.Id == Nest && Alive(p.Value))
                .ToList();

            // Submerged phase: keep Ryslatha dormant and invulnerable until all three nests die.
            if (!emerged)
            {
                if (alreadyEmerged)
                {
                    await RestoreEmerged(runner, boss);
                }
                else if (livingNests.Count > 0)
                {
                    HoldSubmerged(runner, boss);
                    await StepChaosGround(runner, boss, now);
                    var nearArena = NearestLivingTarget(runner, cachedMiddle ?? pos, now, maxRange: 145);
                    if (nearArena is not null)
                    {
                        await EnsureCausticDaemons(runner, boss, now);
                        await StepCausticDaemons(runner, nearArena, now);
                        await StepNestParasites(runner, boss, livingNests, now);
                    }
                    return;
                }
                else
                {
                    await EmergeRyslatha(runner, boss, pos, now);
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

            await EnsureCausticDaemons(runner, boss, now);
            await StepCausticDaemons(runner, target, now);
            await StepLayEggsDaemon(runner, boss, target, now);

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
                    await SpawnEggCluster(runner, boss, aim, 3, now);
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
            if (!boss.DamageImmune || boss.Effects[Stat.BaseCannotBeDamaged] == 0)
                SetInvulnerable(runner, bossId, boss, true, CannotBeDamagedBuff);
        }

        async Task RestoreEmerged(Player runner, SpawnedMonster boss)
        {
            emerged = true;
            boss.EntranceGrace = false;
            boss.Aggro = true;
            if (boss.DamageImmune || boss.Effects[Stat.BaseCannotBeDamaged] != 0)
                SetInvulnerable(runner, bossId, boss, false, CannotBeDamagedBuff);
            if (runner.Instance.World.MonsterOrigins.TryGetValue(bossId, out var origin)
                && origin.Object.TransitionState != 2)
                await SetMonsterTransition(runner, bossId, boss, 2,
                    $"0x02bc Ryslatha 0x{bossId:x} restored emerged (Transitionable -> 2)");
        }

        async Task EmergeRyslatha(Player runner, SpawnedMonster boss, (int X, int Y) pos, double now)
        {
            emerged = true;
            MarkPhaseCompleted(runner.Instance, PhaseKey, 0);
            boss.EntranceGrace = false;
            boss.Aggro = true;
            SetInvulnerable(runner, bossId, boss, false, CannotBeDamagedBuff);
            var variety = boss.Variety;
            if (variety is not null)
            {
                int trIdx = variety.ComponentsOrBase.ToList().IndexOf("Transitionable");
                if (trIdx >= 0 && Game.Emerges.SkillId is ushort emergeSkill)
                {
                    ushort seq = boss.NextSequence();
                    byte[] transition = InstanceEntities.TransitionableUpdate(bossId, (byte)trIdx, 2);
                    byte[] emergeStart = InstanceProtocol.ActionStarted(bossId, pos.X, pos.Y, pos.X, pos.Y,
                        emergeSkill, seq, 0x0800, bossId);
                    byte[] emergeEnd = InstanceProtocol.ActionEnded(bossId);
                    double emergeSeconds = Game.Emerges.Seconds(variety);
                    boss.BusyUntil = Math.Max(boss.BusyUntil, now + emergeSeconds);
                    await Game.SendWorldRecords(runner, bossId, () => [transition, emergeStart, emergeEnd],
                        $"0x01ab Ryslatha 0x{bossId:x} emerges at ({pos.X}, {pos.Y}): Transitionable -> 2");
                    var origins = runner.Instance.World.MonsterOrigins;
                    if (origins.TryGetValue(bossId, out var origin))
                        origins[bossId] = origin with { Object = origin.Object with { TransitionState = 2 } };
                }
                else
                {
                    await SetMonsterTransition(runner, bossId, boss, 2,
                        $"0x02bc Ryslatha 0x{bossId:x} emerges (Transitionable -> 2)");
                }
            }
            await EnsureBossBar(runner, bossId, boss);
            Console.WriteLine($"[gateway] Ryslatha 0x{bossId:x}: all 3 nests destroyed; emerging from submerged state");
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

        async Task EnsureCausticDaemons(Player runner, SpawnedMonster boss, double now)
        {
            if (!causticMarkersBound && causticMarkers.Count > 0)
            {
                causticMarkersBound = true;
                await BindSceneMarkers(runner, causticMarkers, "[Ryslatha] caustic marker");
            }
            if (daemonsSpawned || causticDaemonSpots.Count == 0) return;
            daemonsSpawned = true;
            foreach (var spot in causticDaemonSpots)
            {
                if (Stopped || cleaned || !Alive(boss)) break;
                uint did = await SpawnAdd(runner, CausticDaemon, boss.Level, spot, bossId, causticDaemons,
                    friendly: false, entranceGrace: false, rarity: MonsterRarity.Normal,
                    ownedCurrent: () => !Stopped && !cleaned && Alive(boss), unrisen: null, scripted: true, onAdmitted: null);
                if (did == 0 || !area.Monsters.TryGetValue(did, out var dm)) continue;
                dm.ExcludedFromRemaining = true;
                SetInvulnerable(runner, did, dm, true, CannotBeDamagedBuff);
                await BindEffects(runner, did, dm, [CausticGroundEffect]);
            }
            nextCausticDaemonAt = now + 2.5;
        }

        async Task StepCausticDaemons(Player runner, Player target, double now)
        {
            if (now < nextCausticDaemonAt || causticDaemons.Count == 0) return;
            nextCausticDaemonAt = now + 3.6;
            var aim = target.Walk.Position(now);

            (int X, int Y) drop;
            var marker = causticMarkers
                .Where(m => !pools.Any(p => Distance((m.X, m.Y), p.At) < 9))
                .OrderBy(m => Distance((m.X, m.Y), aim))
                .FirstOrDefault();
            if (marker is not null)
                drop = (marker.X, marker.Y);
            else
                drop = RingSpot(runner, aim, Rng.NextDouble() * Math.Tau, 6);

            uint chosenId = 0;
            SpawnedMonster? chosen = null;
            double bestDist = double.PositiveInfinity;
            foreach (uint did in causticDaemons)
            {
                if (!area.Monsters.TryGetValue(did, out var dm) || !Alive(dm)) continue;
                double d = Distance(dm.Walk.Position(now), drop);
                if (d < bestDist) { bestDist = d; chosenId = did; chosen = dm; }
            }
            if (chosen is null) return;

            await CastAction(runner, chosenId, chosen, CausticGroundEffect, drop, 1.0, now,
                "[Ryslatha] Caustic Daemon pool");
            await SpawnTimedEffect(runner, effects, drop, SlideGroundArt, now + 4.5, scale: 1.0f);
            pools.Add(new(drop, now + 4.5, 8.5));
        }

        async Task StepLayEggsDaemon(Player runner, SpawnedMonster boss, Player target, double now)
        {
            if (layEggsDaemonId == 0 || !area.Monsters.TryGetValue(layEggsDaemonId, out var daemon) || !Alive(daemon))
            {
                var spot = cachedMiddle ?? boss.Walk.Position(now);
                uint did = await SpawnAdd(runner, LayEggsDaemon, boss.Level, spot, bossId, track: null,
                    friendly: false, entranceGrace: false, rarity: MonsterRarity.Normal,
                    ownedCurrent: () => !Stopped && !cleaned && Alive(boss), unrisen: null, scripted: true, onAdmitted: null);
                if (did == 0 || !area.Monsters.TryGetValue(did, out daemon)) return;
                layEggsDaemonId = did;
                daemon.ExcludedFromRemaining = true;
                SetInvulnerable(runner, did, daemon, true, CannotBeDamagedBuff);
                await BindEffects(runner, did, daemon, [LayEggsEffect1, LayEggsEffect2]);
            }

            if (now < nextDaemonEggAt || eggs.Count >= 6) return;
            nextDaemonEggAt = now + 10.5;
            var aim = target.Walk.Position(now);
            int effect = (eggDaemonCastCursor++ & 1) == 0 ? LayEggsEffect1 : LayEggsEffect2;
            if (await CastAction(runner, layEggsDaemonId, daemon, effect, aim, 1.5, now, "[Ryslatha] Lay Eggs Daemon") is not null)
                await SpawnEggCluster(runner, boss, aim, 3, now);
        }

        async Task SpawnEggCluster(Player runner, SpawnedMonster boss, (int X, int Y) aim, int count, double now)
        {
            var rng = Rng;
            for (int i = 0; i < count && eggs.Count < 6; i++)
            {
                var eSpot = RingSpot(runner, aim, rng.NextDouble() * Math.Tau, 6 + i * 5);
                uint eid = await SpawnAdd(runner, Egg, boss.Level, eSpot, bossId,
                    ownedCurrent: () => !Stopped && !cleaned && Alive(boss));
                if (eid != 0)
                    eggs.Add(new(eid, eSpot, now + 3.2 + i * 0.35));
            }
        }

        async Task StepEggs(Player runner, SpawnedMonster boss, double now)
        {
            if (eggs.Count == 0) return;
            var players = ActivePlayers(runner).Where(p => p.PlayerLife > 0 && !p.Paused && !Formulas.InGracePeriod(p)).ToArray();
            for (int i = eggs.Count - 1; i >= 0; i--)
            {
                var egg = eggs[i];
                if (!runner.Area.Monsters.TryGetValue(egg.Id, out var em) || !Alive(em))
                {
                    eggs.RemoveAt(i);
                    continue;
                }
                bool close = players.Any(p => Distance(p.Walk.Position(now), egg.At) <= 7);
                if (!close && now < egg.DetonateAt) continue;
                eggs.RemoveAt(i);
                await RetireMonsters(runner, [egg.Id]);
                await SpawnTimedEffect(runner, effects, egg.At, EggExplodeArt, now + 1.2, scale: 1.2f);
                pools.Add(new(egg.At, now + 5.5, 8.0));
                var atk = Infesting(runner, boss, 6894, ElementalSpellAttack(boss, DamageType.Chaos, 1.15, 11));
                foreach (var p in players)
                    await ArenaHazards.Hit(p, bossId, boss, atk, at => Distance(at, egg.At) <= 11, () => !Stopped && Alive(boss));
            }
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
            foreach (var p in ActivePlayers(runner).Where(p => p.PlayerLife > 0 && !p.Paused && !Formulas.InGracePeriod(p)))
            {
                var exp = encounter.ExposureFor(p);
                await ArenaHazards.Ground(p, exp, now, (at, _) =>
                    pools.Any(z => Distance(at, z.At) <= z.Radius)
                        ? DamagePacket.Of(DamageType.Chaos, chaosDps, chaosDps)
                        : DamagePacket.Empty,
                    () => !Stopped && Alive(boss));
            }
        }

        async Task Cleanup(Player runner)
        {
            cleaned = true;
            hits.Clear();
            pools.Clear();
            encounter.ResetExposures();
            List<uint> retiring = [.. eggs.Select(e => e.Id), .. parasites, .. causticDaemons];
            if (layEggsDaemonId != 0) retiring.Add(layEggsDaemonId);
            foreach (uint did in causticDaemons)
                if (area.Monsters.TryGetValue(did, out var dm))
                    SetInvulnerable(runner, did, dm, false, CannotBeDamagedBuff);
            if (layEggsDaemonId != 0 && area.Monsters.TryGetValue(layEggsDaemonId, out var ldm))
                SetInvulnerable(runner, layEggsDaemonId, ldm, false, CannotBeDamagedBuff);
            await RetireMonsters(runner, retiring);
            eggs.Clear();
            parasites.Clear();
            causticDaemons.Clear();
            layEggsDaemonId = 0;
            await ClearAllEffects(runner, effects);
            Console.WriteLine("[gateway] Ryslatha defeated; parasites, daemons, eggs, and caustic pools cleared");
        }
    }
}
