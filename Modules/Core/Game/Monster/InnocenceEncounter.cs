using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static CampaignBossHelpers;
using static Game;
using static Program;

/// <summary>Act 5, the Chamber of Innocence. Act5's SecondForm rule owns the transformation.
/// Both forms hold the centre for timed summons. Killing a Prayer Guard does not end a phase.</summary>
public static class InnocenceEncounter
{
    public const string Area = "1_5_5";
    public const string Avarius = "Metadata/Monsters/AvariusCasticus/AvariusCasticus";
    public const string Innocence = "Metadata/Monsters/AvariusCasticus/AvariusCasticusDivine";
    public const string DormantStatue = "Metadata/Monsters/AvariusCasticus/AvariusCasticusStatue";
    const string PrayerGuard = "Metadata/Monsters/HolyFireElemental/HolyFireElementalAvarius1";
    public const string LightborneApostle = "Metadata/Monsters/AvariusMinion/EnlightenedDuelist_";

    const int SummonTemplars = 6320, SummonTemplars2 = 6322, SummonTemplars3 = 6324;
    const int DivineBeam = 6563;
    const ushort DivineBeamRow = 42;
    const double SummonSeconds = 24, WaveSeconds = 8; // base_skill_effect_duration on all three summon effects
    static readonly int[] AvariusPhases = [50], InnocencePhases = [66, 33];
    static readonly IReadOnlyDictionary<uint, int> BeamStats = new Dictionary<uint, int> { [Stat.FireDamageTakenPlusPct] = 10 };

    const ushort CannotBeDamagedBuff = 350;  // cannot_be_damaged
    const ushort DivineBeamDebuff = 840;     // avarius_divine_beam_debuff

    const string ActivateStatuesArt = "Metadata/Effects/Spells/monsters_effects/act5/avarius_casticus/avariuscasticusdivine/activate_statues/activate_statues.ao";
    const string BeamChargeArt = "Metadata/Effects/Spells/monsters_effects/act5/avarius_casticus/avariuscasticusdivine/beam_charge/rig.ao";
    const string DashEndSlamArt = "Metadata/Effects/Spells/monsters_effects/act5/avarius_casticus/avariuscasticusdivine/dash_endslam/dash_endslam.ao";

    static readonly RuleTable<InstanceState, Fight> Fights = new();

    // The generic name-based summon would turn "Templars" into mission relics between phases.
    internal static bool HandlesSummon(string varietyId, int effect) =>
        (effect, varietyId) is (SummonTemplars, Avarius) or (SummonTemplars2 or SummonTemplars3, Innocence);

    public static async Task Tick(Player player)
    {
        if (player.Layout.Id != Area || !CurrentGameWork || !player.Connection.PlayerSent || player.Closed || player.LeavingArea || player.Paused)
            return;
        if (!Fights.TryGetValue(player.Instance, out var fight))
        {
            bool present = player.Area.Monsters.Values.Any(m => m.Variety?.Id is Avarius or Innocence);
            if (!present) return;
            fight = Fights.GetValue(player.Instance, _ => new Fight(player.Area, player.Seed));
        }
        await fight.Gate.WaitAsync();
        try
        {
            await fight.SyncViewerBossBar(player);
            if (IsMonsterRunner(player))
                await fight.Step(player, AreaTime(player));
        }
        finally { fight.Gate.Release(); }
    }

    public static Task Leaving(Player player)
    {
        if (player.Layout.Id != Area) return Task.CompletedTask;
        if (Fights.TryGetValue(player.Instance, out var fight))
            fight.DropViewer(player);
        return ClearBeamDebuffs(player);
    }

    static async Task ClearBeamDebuffs(Player player)
    {
        if (player.Closed || !HasPlayerDebuff(player, DivineBeamDebuff)) return;
        foreach (var debuff in ActivePlayerDebuffs(player, AreaTime(player)))
            if (debuff.Row == DivineBeamDebuff && debuff.Holder is null)
                await RemoveTimedPlayerDebuff(player, DivineBeamDebuff);
    }

    public static IDisposable CleanupOnUnload() => new Cleanup();
    sealed class Cleanup : IDisposable
    {
        public void Dispose()
        {
            foreach (var pair in Fights) pair.Value.StopAndClear(pair.Key);
        }
    }

    sealed class SweepingBeam(uint sourceId, SpawnedMonster source, (int X, int Y) origin, double startAngle, double sweepRad, double started, double ends)
    {
        public readonly uint SourceId = sourceId;
        public readonly SpawnedMonster Source = source;
        public readonly (int X, int Y) Origin = origin;
        public readonly double StartAngle = startAngle;
        public readonly double SweepRad = sweepRad;
        public readonly double Started = started;
        public readonly double Ends = ends;
        public double NextPulse = started;
        public uint VisualId;
        public int Generation;
    }

    sealed class BulletHellNova(uint sourceId, SpawnedMonster source, (int X, int Y) origin, double started, double ends)
    {
        public readonly uint SourceId = sourceId;
        public readonly SpawnedMonster Source = source;
        public readonly (int X, int Y) Origin = origin;
        public readonly double Started = started;
        public readonly double Ends = ends;
        public int WaveIndex;
        public double NextWaveAt = started;
    }

    sealed class Fight
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        readonly GameArea area;
        readonly List<TimedEffect> effects = [];
        readonly uint[] dormantStatueIds = new uint[4];
        readonly (int X, int Y)?[] statuePlacements = new (int X, int Y)?[4];
        readonly (int X, int Y)? cachedArenaMiddle;
        readonly HashSet<uint> adds = [];
        readonly HashSet<Player> barViewers = [];
        uint barBossId;

        (int X, int Y) arenaMiddle;
        SpawnedMonster? currentBoss;
        uint currentId;
        bool statuesPlaced, cleaned, stopped;
        double summonsEnd, nextWave;
        double nextBeamAt, nextBulletHellAt;
        SweepingBeam? activeBeam;
        BulletHellNova? activeNova;

        public Fight(GameArea area, uint seed)
        {
            this.area = area;
            var placements = LoadAreaPlacements(Area, seed);
            cachedArenaMiddle = placements.Of("Metadata/Monsters/AvariusCasticus/ArenaMiddle").FirstOrDefault() is { } m ? (m.X, m.Y) : null;
            var spawners = placements.Of("Metadata/Monsters/AvariusCasticus/AvariusStatueSpawner");
            if (spawners.Count < 4) spawners = placements.Of(DormantStatue);
            for (int i = 0; i < 4 && i < spawners.Count; i++)
                statuePlacements[i] = (spawners[i].X, spawners[i].Y);
        }

        public void StopAndClear(InstanceState instance)
        {
            stopped = true;
            if (currentBoss is { LifePhases.Active: true } boss)
            {
                boss.LifePhases.Cancel();
                boss.ScriptHeld = false;
                boss.BusyUntil = 0;
                ClearInvulnerableOnUnload(area, currentId, boss, CannotBeDamagedBuff);
            }
            if (activeBeam is { VisualId: > 0 } beam)
                area.Delta.RemoveSharedObject(beam.VisualId, InstanceProtocol.RemoveObject(beam.VisualId));
            foreach (var effect in effects)
                area.Delta.RemoveSharedObject(effect.Id, InstanceProtocol.RemoveObject(effect.Id));
            RetireMonsters(area, instance.World, dormantStatueIds.Concat(adds));
        }

        public void DropViewer(Player player)
        {
            lock (barViewers) barViewers.Remove(player);
        }

        public async Task SyncViewerBossBar(Player viewer)
        {
            if (stopped || !CurrentGameWork || viewer.Closed || viewer.LeavingArea) return;
            var entry = viewer.Area.Monsters.FirstOrDefault(p => Alive(p.Value) && p.Value.Variety?.Id == Innocence);
            if (entry.Value is null)
                entry = viewer.Area.Monsters.FirstOrDefault(p => Alive(p.Value) && p.Value.Variety?.Id == Avarius);
            if (entry.Value is not { } boss) return;
            uint bossId = entry.Key;
            bool engaged = boss.BossBarShown || boss.Aggro || boss.Life < boss.MaxLife || boss.LifePhases?.Active == true;
            if (!engaged || !MonsterShown(viewer, bossId) || MonsterAsleep(viewer, bossId)) return;
            await EnsureBossLifeBarVisible(viewer, bossId, boss);
        }

        async Task EnsureBossLifeBarVisible(Player viewer, uint bossId, SpawnedMonster boss)
        {
            if (boss.Variety is not { BossHealthBar: true } v || boss.States is not { } states) return;
            if (states.IndexOf("boss_life_bar") < 0) return;
            int smIdx = v.StateMachineComponentIndex;
            if (smIdx < 0) return;
            var next = states.Set("boss_life_bar", 1).Set("aggro", 1);
            boss.States = next;
            boss.BossBarShown = true;
            BossBars(viewer).Add(bossId);
            if (viewer.Instance.World.MonsterOrigins.TryGetValue(bossId, out var origin)
                && !Equals(origin.Object.StateMachine, next))
                viewer.Instance.World.MonsterOrigins[bossId] = origin with { Object = origin.Object with { StateMachine = next } };
            bool send;
            lock (barViewers)
            {
                if (barBossId != bossId)
                {
                    barBossId = bossId;
                    barViewers.Clear();
                }
                barViewers.RemoveWhere(p => p.Closed || p.LeavingArea || p.Layout.Id != Area);
                send = barViewers.Add(viewer);
            }
            if (!send) return;
            await Private(viewer, () => SendWorldRecord(viewer, bossId,
                InstanceEntities.StateMachineUpdate(bossId, (byte)smIdx, next),
                $"0x02bc {boss.Label} 0x{bossId:x} StateMachine: boss_life_bar 1, aggro 1"));
        }

        public async Task Step(Player runner, double now)
        {
            if (stopped || cleaned || !CurrentGameWork || runner.Paused) return;
            await ExpireEffects(runner, effects, now);

            var entry = area.Monsters.FirstOrDefault(p => p.Value.Variety?.Id == Innocence);
            bool divine = entry.Value is not null;
            if (!divine)
                entry = area.Monsters.FirstOrDefault(p => p.Value.Variety?.Id == Avarius);
            if (entry.Value is not { } boss || !Alive(boss))
            {
                if (divine || currentBoss?.Variety?.Id == Innocence)
                    await Cleanup(runner);
                return;
            }

            uint bossId = entry.Key;
            string phaseKey = divine ? "innocence" : "avarius";
            if (!ReferenceEquals(currentBoss, boss))
            {
                await EndBeam(runner);
                activeNova = null;
                currentBoss = boss;
                currentId = bossId;
                summonsEnd = 0;
                if (!divine) boss.NoRewards = true;
                SyncSavedPhases(runner.Instance, boss, phaseKey, divine ? InnocencePhases : AvariusPhases);
                if (!statuesPlaced)
                    arenaMiddle = cachedArenaMiddle ?? boss.Walk.Position(now);
                nextBeamAt = now + 7;
                nextBulletHellAt = now + 13;
            }

            // SecondForm owns immunity and the action slot until the transformation has finished.
            if (boss.EntranceGrace) return;
            var phases = boss.LifePhases!;
            if (phases.Active || phases.Begin(boss.Life, boss.MaxLife))
            {
                await StepSummons(runner, bossId, boss, phases, divine, phaseKey, now);
                return;
            }

            await StepBeam(runner, now);
            await StepBulletHell(runner, now);
            var pos = boss.Walk.Position(now);
            var target = NearestLivingTarget(runner, pos, now, maxRange: divine ? 135 : 120, awakeId: bossId);
            if (target is null) return;
            if (!statuesPlaced) await EnsureDormantStatues(runner, bossId, boss.Level);
            if (!divine || activeBeam is not null || activeNova is not null || !Act6To8Driver.CanAct(boss, now)) return;

            if (now >= nextBeamAt)
            {
                var aim = target.Walk.Position(now);
                double angle = Math.Atan2(aim.Y - pos.Y, aim.X - pos.X) - Math.PI / 4.0;
                await Act6To8Driver.BindEffects(runner, bossId, boss, [SummonTemplars2, SummonTemplars3, DivineBeam]);
                if (await Act6To8Driver.CastAction(runner, bossId, boss, DivineBeam, aim, 3.6, now,
                    $"Innocence 0x{bossId:x} casts AvariusDivineBeam", useMonsterOrder: true) is not int generation) return;
                nextBeamAt = now + 14;
                activeBeam = new(bossId, boss, pos, angle, Math.PI / 2.0, now + 1.1, now + 3.6) { Generation = generation };
                await SpawnTimedEffect(runner, effects, pos, BeamChargeArt, now + 1.1, scale: 1.1f);
            }
            else if (now >= nextBulletHellAt)
            {
                nextBulletHellAt = now + 18;
                await SpawnTimedEffect(runner, effects, pos, DashEndSlamArt, now + 3.2, scale: 1.3f);
                activeNova = new(bossId, boss, pos, now + 0.8, now + 3.8);
            }
        }

        async Task StepSummons(Player runner, uint bossId, SpawnedMonster boss, LifePhaseGate phases,
            bool divine, string phaseKey, double now)
        {
            if (summonsEnd == 0)
            {
                summonsEnd = now + SummonSeconds;
                nextWave = now;
                boss.ActionGeneration++;
                CancelMonsterAction(area, boss);
                boss.StunSerial++;
                boss.FlinchUntil = 0;
                boss.Leg = null;
                boss.ClientChase = null;
                boss.ClientChaseAttack = null;
                boss.ClientSwingAt = null;
                boss.ScriptHeld = true;
                // ChangeTarget clears infinite waits when a different player takes aggro.
                boss.BusyUntil = summonsEnd;
                SetInvulnerable(runner, bossId, boss, true, CannotBeDamagedBuff);
                await EndBeam(runner);
                activeNova = null;
                await ClearAllEffects(runner, effects);
                await RetireMonsters(runner, dormantStatueIds.Where(id => id != 0));
                Array.Clear(dormantStatueIds);
                statuesPlaced = false;
                boss.Walk.Teleport(arenaMiddle.X, arenaMiddle.Y, now);
                await SendWorldRecord(runner, bossId, InstanceProtocol.Teleport(bossId, arenaMiddle.X, arenaMiddle.Y,
                    worldZ: InstanceProtocol.FollowTerrainZ), $"{boss.Label} {phases.NextPercent}% summons at {arenaMiddle} for {SummonSeconds}s");
                await Act6To8Driver.BindEffects(runner, bossId, boss,
                    divine ? [SummonTemplars2, SummonTemplars3, DivineBeam] : [SummonTemplars]);
                await SpawnTimedEffect(runner, effects, arenaMiddle, ActivateStatuesArt, now + 2.2, scale: 1.2f);
            }

            if (now >= summonsEnd)
            {
                MarkPhaseCompleted(runner.Instance, phaseKey, phases.Completed);
                phases.Finish();
                summonsEnd = 0;
                boss.ScriptHeld = false;
                boss.BusyUntil = now;
                SetInvulnerable(runner, bossId, boss, false, CannotBeDamagedBuff);
                Console.WriteLine($"[gateway] {boss.Label} summons ended, vulnerable after phase {phases.Completed}");
                nextBeamAt = now + 7;
                nextBulletHellAt = now + 13;
                await EnsureDormantStatues(runner, bossId, boss.Level);
                return;
            }

            if (now < nextWave) return;
            nextWave = now + WaveSeconds;
            int skill = !divine ? SummonTemplars : phases.Completed == 0 ? SummonTemplars2 : SummonTemplars3;
            var rng = AreaRng(runner);
            double angle = rng.NextDouble() * Math.Tau;
            var aim = RingSpot(runner, arenaMiddle, angle, 24);
            await Act6To8Driver.CastAction(runner, bossId, boss, skill, aim, WaveSeconds, now,
                $"{boss.Label} summons Templars (effect {skill})", useMonsterOrder: true);
            boss.BusyUntil = summonsEnd;
            for (int i = 0; i < 3; i++)
            {
                var spot = i == 0 ? aim : RingSpot(runner, arenaMiddle, angle + i * Math.Tau / 3, 24);
                bool guard = divine && i == 0;
                await SpawnAdd(runner, guard ? PrayerGuard : LightborneApostle, boss.Level, spot, bossId, adds,
                    rarity: guard ? MonsterRarity.Unique : MonsterRarity.Normal,
                    ownedCurrent: () => !stopped && !cleaned && phases.Active);
            }
        }

        async Task EnsureDormantStatues(Player runner, uint ownerId, byte level)
        {
            statuesPlaced = true;
            for (int i = 0; i < dormantStatueIds.Length; i++)
            {
                if (dormantStatueIds[i] != 0 && area.Monsters.TryGetValue(dormantStatueIds[i], out var existing) && Alive(existing))
                    continue;
                var spot = statuePlacements[i] ?? RingSpot(runner, arenaMiddle, (Math.PI / 4.0) + i * (Math.PI / 2.0), 34);
                uint sid = await SpawnAdd(runner, DormantStatue, level, spot, ownerId,
                    entranceGrace: true, rarity: MonsterRarity.Normal, ownedCurrent: () => !stopped && !cleaned);
                dormantStatueIds[i] = sid;
                if (sid != 0 && area.Monsters.TryGetValue(sid, out var sm))
                {
                    sm.ScriptHeld = true;
                    sm.BusyUntil = double.PositiveInfinity;
                    SetInvulnerable(runner, sid, sm, true, CannotBeDamagedBuff);
                    await SetMonsterTransition(runner, sid, sm, 1);
                }
            }
        }

        async Task EndBeam(Player runner)
        {
            if (activeBeam is { VisualId: > 0 } beam)
                await SendWorldRemoval(runner, beam.VisualId, null);
            activeBeam = null;
        }

        async Task StepBeam(Player runner, double now)
        {
            if (activeBeam is not { } beam) return;
            bool Current() => !stopped && activeBeam == beam && Alive(beam.Source)
                && beam.Generation == beam.Source.ActionGeneration;
            if (now >= beam.Ends || !Current())
            {
                await EndBeam(runner);
                return;
            }
            if (now < beam.Started) return;
            double t = Math.Clamp((now - beam.Started) / (beam.Ends - beam.Started), 0, 1);
            double angle = beam.StartAngle + beam.SweepRad * t;
            double cos = Math.Cos(angle), sin = Math.Sin(angle);
            var end = (beam.Origin.X + (int)Math.Round(70 * cos), beam.Origin.Y + (int)Math.Round(70 * sin));
            beam.VisualId = await UpdateBeam(runner, beam.VisualId, beam.SourceId, beam.Origin, 0, end, DivineBeamRow, Current);
            if (beam.VisualId == 0 || now < beam.NextPulse || !Current()) return;
            beam.NextPulse = now + 0.35;
            var atk = ElementalSpellAttack(beam.Source, DamageType.Fire, 0.85, radius: 70);
            var players = ActivePlayers(runner).Where(p => p.PlayerLife > 0 && !p.Paused && !InGracePeriod(p)).ToArray();

            foreach (var p in players)
            {
                bool HitLine((int X, int Y) at)
                {
                    double dx = at.X - beam.Origin.X, dy = at.Y - beam.Origin.Y;
                    double along = dx * cos + dy * sin;
                    if (along < 4 || along > 70) return false;
                    double perp = Math.Abs(-dx * sin + dy * cos);
                    return perp <= 6.5;
                }
                if (HitLine(p.Walk.Position(now)))
                    await AddPlayerDebuff(p, DivineBeamDebuff, beam.SourceId, BeamStats, 2);
                await ArenaHazards.Hit(p, beam.SourceId, beam.Source, atk, HitLine, Current);
            }
        }

        async Task StepBulletHell(Player runner, double now)
        {
            if (activeNova is not { } nova) return;
            if (now >= nova.Ends || !Alive(nova.Source))
            {
                activeNova = null;
                return;
            }
            if (now < nova.NextWaveAt) return;
            nova.NextWaveAt = now + 0.9;
            int wave = nova.WaveIndex++;

            double ringRadius = 14 + wave * 16;
            double angleOffset = wave * (Math.PI / 10.0);
            var orbPositions = new (int X, int Y)[10];
            for (int i = 0; i < 10; i++)
            {
                double a = angleOffset + i * (Math.Tau / 10.0);
                orbPositions[i] = (
                    (int)Math.Round(nova.Origin.X + Math.Cos(a) * ringRadius),
                    (int)Math.Round(nova.Origin.Y + Math.Sin(a) * ringRadius));
            }
            var atk = ElementalSpellAttack(nova.Source, DamageType.Lightning, 1.1, radius: 8);
            var players = ActivePlayers(runner).Where(p => p.PlayerLife > 0 && !p.Paused && !InGracePeriod(p)).ToArray();
            foreach (var p in players)
                await ArenaHazards.Hit(p, nova.SourceId, nova.Source, atk,
                    at => orbPositions.Any(o => Distance(at, o) <= 6.5),
                    () => !stopped && Alive(nova.Source));
        }

        async Task Cleanup(Player runner)
        {
            cleaned = true;
            await EndBeam(runner);
            activeNova = null;
            if (currentBoss is { LifePhases.Active: true } boss)
            {
                boss.LifePhases.Cancel();
                boss.ScriptHeld = false;
                boss.BusyUntil = 0;
                SetInvulnerable(runner, currentId, boss, false, CannotBeDamagedBuff);
            }
            await RetireMonsters(runner, dormantStatueIds.Where(id => id != 0));
            Array.Clear(dormantStatueIds);
            await RetireMonsters(runner, adds);
            adds.Clear();
            foreach (var p in ActivePlayers(runner))
                await ClearBeamDebuffs(p);
            await ClearAllEffects(runner, effects);
            Console.WriteLine("[gateway] Innocence defeated; statues, guardians, adds, and hazards cleared");
        }
    }
}
