using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static CampaignBossHelpers;
using static Game;
using static Program;

/// <summary>Act 5, the Chamber of Innocence. Act5's SecondForm rule owns the transformation.
/// Both forms hold the centre for timed summons. Killing a Prayer Guard does not end a phase.</summary>
public static partial class InnocenceEncounter
{
    public const string Area = "1_5_5";
    public const string Avarius = "Metadata/Monsters/AvariusCasticus/AvariusCasticus";
    public const string Innocence = "Metadata/Monsters/AvariusCasticus/AvariusCasticusDivine";
    public const string DormantStatue = "Metadata/Monsters/AvariusCasticus/AvariusCasticusStatue";
    const string PrayerGuard = "Metadata/Monsters/HolyFireElemental/HolyFireElementalAvarius1";
    public const string LightborneApostle = "Metadata/Monsters/AvariusMinion/EnlightenedDuelist_";
    const string LightborneApostleRanged = "Metadata/Monsters/AvariusMinion/EnlightenedDuelistRanged";

    const int SummonTemplars = 6320, SummonTemplars2 = 6322, SummonTemplars3 = 6324;
    const int DivineBeam = 6563;
    const ushort DivineBeamRow = 42;
    const int WaveMarkerSets = 5, BossMarkerSets = 2;
    const string IntroAudioFlag = "instance:innocence-intro-audio";
    const string TransitionAudioFlag = "instance:innocence-transition-audio";
    const string DeathAudioFlag = "instance:innocence-death-audio";
    const string WaveIndexKey = "innocence:wave-index";
    const double SummonSeconds = 24, WaveSeconds = 8; // base_skill_effect_duration on all three summon effects
    static readonly int[] AvariusPhases = [50], InnocencePhases = [66, 33];
    static readonly IReadOnlyDictionary<uint, int> BeamStats = new Dictionary<uint, int> { [Stat.FireDamageTakenPlusPct] = 10 };

    const ushort CannotBeDamagedBuff = 350;  // cannot_be_damaged
    const ushort DivineBeamDebuff = 840;     // avarius_divine_beam_debuff
    const ushort AvariusSpeakerNpc = 241;    // Metadata/NPC/Act5/Avarius
    const ushort AvariusIntroAudio = 1446, AvariusTransitionAudio = 1447, AvariusDeathAudio = 1448;

    const ushort BeamDamage = 839;
    const string Art = "Metadata/Effects/Spells/monsters_effects/act5/Avarius_Casticus/";
    static readonly int[] FirstSkills = [406, 22, 6284, 6314, 6318, 6326, 6287, 6289, SummonTemplars];
    static readonly int[] SecondSkills = [406, 6286, 6287, 6289, 6293, 2728, 1466, DivineBeam, 6568, 6569, 910,
        6326, 6328, 6329, SummonTemplars2, SummonTemplars3];

    static int[] Effects(bool divine) => divine ? SecondSkills : FirstSkills;

    static ushort Skill(SpawnedMonster boss, int effect) =>
        (ushort)(0x4000 + Array.IndexOf(Effects(boss.Variety!.Id == Innocence), effect));

    internal static IReadOnlyList<GrantedSkill>? Granted(Player player, MonsterCatalog.Variety variety, byte level)
    {
        if (variety.Id is not (Avarius or Innocence)) return null;
        var catalog = SkillsFor(player);
        var effects = Effects(variety.Id == Innocence);
        List<GrantedSkill> skills = [];
        for (int i = 0; i < effects.Length; i++)
        {
            int effect = effects[i], rank = catalog.MonsterEffectLevel(effect, level);
            ushort id = (ushort)(0x4000 + i);
            var attack = BossKits.AttackFor(player, variety, level, effect, id);
            var stats = MonsterActionSkillStats(player, effect, rank, attack).ToList();
            var seen = stats.Select(pair => pair.Item1).ToHashSet();
            foreach (var pair in catalog.EffectStats(effect, rank))
                if (seen.Add(pair.Item1)) stats.Add(pair);
            if (seen.Add(Stat.SkillEffectDuration) && stats.FirstOrDefault(x => x.Item1 == Stat.BaseSkillEffectDuration).Item2 is > 0 and var ms)
                stats.Add((Stat.SkillEffectDuration, ms));
            if (catalog.FindByRow(id, effect, rank, stats) is { } granted) skills.Add(granted);
        }
        return skills;
    }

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
        if (player.Closed) return;
        if (HasPlayerDebuff(player, BeamDamage)) await RemoveTimedPlayerDebuff(player, BeamDamage);
        if (!HasPlayerDebuff(player, DivineBeamDebuff)) return;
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

    sealed class DivineRay(int generation, double start, double duration, double angle,
        Player target, int firePerMinute, double linger, DamagePacket minionDamage)
    {
        public readonly int Generation = generation;
        public readonly double Start = start, End = start + duration, Linger = linger;
        public readonly Player Target = target;
        public readonly DamagePacket MinionDamage = minionDamage;
        public readonly Dictionary<Player, ArenaHazards.Exposure> Exposures = [];
        public readonly IReadOnlyDictionary<uint, int> Damage = new Dictionary<uint, int> { [Stat.BaseFireDamageTakenPerMinute] = firePerMinute };
        public double Last = start, NextPulse = start, Angle = angle, TerrainLength, Length;
        public uint VisualId, SourceId, ImpactId;
        public (int X, int Y) EndCell;
    }

    sealed partial class Fight
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        readonly GameArea area;
        readonly List<TimedEffect> effects = [];
        readonly uint[] dormantStatueIds = new uint[4];
        readonly (int X, int Y)?[] statuePlacements = new (int X, int Y)?[4];
        readonly List<(int X, int Y)>[] meleeMarkers = new List<(int X, int Y)>[WaveMarkerSets];
        readonly List<(int X, int Y)>[] rangedMarkers = new List<(int X, int Y)>[WaveMarkerSets];
        readonly (int X, int Y)?[] bossMarkers = new (int X, int Y)?[BossMarkerSets];
        readonly (int X, int Y)? cachedArenaMiddle;
        readonly HashSet<uint> adds = [];
        readonly HashSet<Player> barViewers = [];
        uint barBossId;

        (int X, int Y) arenaMiddle;
        SpawnedMonster? currentBoss;
        uint currentId;
        bool statuesPlaced, cleaned, stopped, introAudioSent, transitionAudioSent, deathAudioSent;
        int waveIndex;
        double summonsEnd, nextWave, entranceGraceUntil;
        DivineRay? activeBeam;
        readonly double[] statueEnds = new double[4];

        public Fight(GameArea area, uint seed)
        {
            this.area = area;
            var placements = LoadAreaPlacements(Area, seed);
            cachedArenaMiddle = placements.Of("Metadata/Monsters/AvariusCasticus/ArenaMiddle").FirstOrDefault() is { } m ? (m.X, m.Y) : null;
            var spawners = placements.Of("Metadata/Monsters/AvariusCasticus/AvariusStatueSpawner");
            if (spawners.Count < 4) spawners = placements.Of(DormantStatue);
            for (int i = 0; i < 4 && i < spawners.Count; i++)
                statuePlacements[i] = (spawners[i].X, spawners[i].Y);
            for (int w = 0; w < WaveMarkerSets; w++)
            {
                int n = w + 1;
                meleeMarkers[w] = [.. placements.Of($"Metadata/Monsters/AvariusCasticus/AvariusTemplarMarker{n}").Select(p => (p.X, p.Y))];
                rangedMarkers[w] = [.. placements.Of($"Metadata/Monsters/AvariusCasticus/AvariusTemplarMarker{n}Ranged").Select(p => (p.X, p.Y))];
            }
            for (int b = 0; b < BossMarkerSets; b++)
                bossMarkers[b] = placements.Of($"Metadata/Monsters/AvariusCasticus/AvariusTemplarMarker{b + 1}Boss").FirstOrDefault() is { } bm ? (bm.X, bm.Y) : null;
        }

        async Task EmitVoiceLine(Player runner, uint speakerId, ushort line, string label)
        {
            if (speakerId == 0) return;
            foreach (var peer in ActivePlayers(runner))
            {
                if (peer.Closed || peer.LeavingArea || !peer.Connection.PlayerSent) continue;
                try
                {
                    await Send(peer, InstanceNpcs.TextAudio(speakerId, AvariusSpeakerNpc, line),
                        $"0x01c7 {label} (NPCTextAudio {line})");
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException or SocketException) { }
            }
        }

        public void StopAndClear(InstanceState instance)
        {
            stopped = true;
            if (currentBoss is { Dead: false }) ClearBossBarProtection(area, currentId);
            CancelAttacks();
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

            // Prefer a living Innocence; a lingering dead Innocence body must not hide a live Avarius.
            var entry = area.Monsters.FirstOrDefault(p => p.Value.Variety?.Id == Innocence && Alive(p.Value));
            bool divine = entry.Value is not null;
            if (!divine)
                entry = area.Monsters.FirstOrDefault(p => p.Value.Variety?.Id == Avarius && Alive(p.Value));
            if (entry.Value is not { } boss)
            {
                if (currentBoss is not null && !cleaned)
                {
                    CancelAttacks();
                    await EndBeam(runner);
                    await ClearAllEffects(runner, effects);
                }
                if (divine || currentBoss?.Variety?.Id == Innocence)
                    await Cleanup(runner);
                return;
            }

            uint bossId = entry.Key;
            string phaseKey = divine ? "innocence" : "avarius";
            if (!ReferenceEquals(currentBoss, boss))
            {
                await EndBeam(runner);
                CancelAttacks();
                currentBoss = boss;
                currentId = bossId;
                summonsEnd = 0;
                entranceGraceUntil = 0;
                if (!divine) boss.NoRewards = true;
                SyncSavedPhases(runner.Instance, boss, phaseKey, divine ? InnocencePhases : AvariusPhases);
                PublishBossBarProtection(area, bossId, boss, boss.LifePhases!.Active);
                if (!statuesPlaced)
                    arenaMiddle = cachedArenaMiddle ?? boss.Walk.Position(now);
                ResetRotation();
            }

            // SecondForm owns immunity and the action slot until the transformation has finished.
            // Watchdog: a leaked EntranceGrace must not freeze the encounter (and its timers) forever.
            if (boss.EntranceGrace)
            {
                if (entranceGraceUntil == 0) entranceGraceUntil = now + 12.0;
                if (now < entranceGraceUntil) return;
                boss.EntranceGrace = false;
                CampaignBossHelpers.ClearInvulnerableOnUnload(area, bossId, boss, CannotBeDamagedBuff);
                boss.BusyUntil = Math.Min(boss.BusyUntil, now);
                entranceGraceUntil = 0;
                Console.WriteLine($"[gateway] {boss.Label} 0x{bossId:x}: entrance grace watchdog cleared");
            }
            else entranceGraceUntil = 0;
            var phases = boss.LifePhases!;
            if (phases.Active || phases.Begin(boss.Life, boss.MaxLife))
            {
                await StepSummons(runner, bossId, boss, phases, divine, phaseKey, now);
                return;
            }

            await StepBeam(runner, boss, now);
            await StepAttacks(runner, boss, now);
            var pos = boss.Walk.Position(now);
            var target = NearestLivingTarget(runner, pos, now, maxRange: 240, awakeId: bossId);
            if (target is null) return;
            if (!statuesPlaced) await EnsureDormantStatues(runner, bossId, boss.Level);
            if (!divine && !introAudioSent && runner.Instance.SetState(IntroAudioFlag))
            {
                introAudioSent = true;
                await EmitVoiceLine(runner, currentId, AvariusIntroAudio, "AvariusIntro");
            }
            else if (divine && !transitionAudioSent && runner.Instance.SetState(TransitionAudioFlag))
            {
                transitionAudioSent = true;
                await EmitVoiceLine(runner, currentId, AvariusTransitionAudio, "AvariusTransition");
            }
            boss.Aggro = true;
            boss.Target = target;
            if (activeBeam is null && Act6To8Driver.CanAct(boss, now))
                await ChooseAttack(runner, boss, target, divine, now);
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
                PublishBossBarProtection(area, bossId, boss, true);
                await EndBeam(runner);
                CancelAttacks();
                await ClearAllEffects(runner, effects);
                await RetireMonsters(runner, dormantStatueIds.Where(id => id != 0));
                Array.Clear(dormantStatueIds);
                Array.Clear(statueEnds);
                statuesPlaced = false;
                await SpawnTimedEffect(runner, effects, boss.Walk.Position(now), Art + "golden_templar/teleport_out.ao", now + .4);
                boss.Walk.Teleport(arenaMiddle.X, arenaMiddle.Y, now);
                await SendWorldRecord(runner, bossId, InstanceProtocol.Teleport(bossId, arenaMiddle.X, arenaMiddle.Y,
                    worldZ: InstanceProtocol.FollowTerrainZ), $"{boss.Label} {phases.NextPercent}% summons at {arenaMiddle} for {SummonSeconds}s");
                await SpawnTimedEffect(runner, effects, arenaMiddle, Art + "golden_templar/teleport_in.ao", now + 1);
                await ShowShield(runner, divine);
            }

            if (now >= summonsEnd)
            {
                await ClearAllEffects(runner, effects);
                MarkPhaseCompleted(runner.Instance, phaseKey, phases.Completed);
                phases.Finish();
                summonsEnd = 0;
                boss.ScriptHeld = false;
                boss.BusyUntil = now;
                SetInvulnerable(runner, bossId, boss, false, CannotBeDamagedBuff);
                PublishBossBarProtection(area, bossId, boss, false);
                Console.WriteLine($"[gateway] {boss.Label} summons ended, vulnerable after phase {phases.Completed}");
                ResetRotation();
                await EnsureDormantStatues(runner, bossId, boss.Level);
                return;
            }

            if (now < nextWave) return;
            nextWave = now + WaveSeconds;
            int skill = !divine ? SummonTemplars : phases.Completed == 0 ? SummonTemplars2 : SummonTemplars3;
            if (waveIndex == 0 && runner.Instance.ContentState.TryGetValue(WaveIndexKey, out var savedWave)
                && int.TryParse(savedWave, out int parsedWave) && parsedWave > 0)
                waveIndex = parsedWave;
            int wave = waveIndex++;
            runner.Instance.ContentState[WaveIndexKey] = waveIndex.ToString();
            int markerSet = wave % WaveMarkerSets;
            var meleeSpots = meleeMarkers[markerSet];
            var rangedSpots = rangedMarkers[markerSet];
            var bossSpot = divine ? bossMarkers[wave % BossMarkerSets] : null;
            var rng = AreaRng(runner);
            double angle = rng.NextDouble() * Math.Tau;
            var aim = meleeSpots.Count > 0 ? meleeSpots[0]
                : rangedSpots.Count > 0 ? rangedSpots[0]
                : RingSpot(runner, arenaMiddle, angle, 24);
            await Cast(runner, boss, skill, aim, WaveSeconds, now, $"{boss.Label} summons Templars (effect {skill})");
            boss.BusyUntil = summonsEnd;
            if (divine && bossSpot is { } guardSpot)
            {
                await SpawnTimedEffect(runner, effects, guardSpot, Art + "p2_golden_templar/summon_in/summon_in.ao", now + 1.5);
                await SpawnAdd(runner, PrayerGuard, boss.Level, guardSpot, bossId, adds,
                    rarity: MonsterRarity.Unique,
                    ownedCurrent: () => !stopped && !cleaned && phases.Active);
            }
            if (meleeSpots.Count > 0 || rangedSpots.Count > 0)
            {
                int spawned = 0;
                int rangedQuota = rangedSpots.Count > 0 ? Math.Min(rangedSpots.Count, meleeSpots.Count > 0 ? 1 : 3) : 0;
                int meleeQuota = Math.Min(meleeSpots.Count, 3 - rangedQuota);
                for (int i = 0; i < meleeQuota; i++, spawned++)
                {
                    var spot = meleeSpots[i];
                    await SpawnTimedEffect(runner, effects, spot, Art + "p2_golden_templar/summon_in/summon_in.ao", now + 1.5);
                    bool guard = divine && bossSpot is null && spawned == 0;
                    await SpawnAdd(runner, guard ? PrayerGuard : LightborneApostle, boss.Level, spot, bossId, adds,
                        rarity: guard ? MonsterRarity.Unique : MonsterRarity.Normal,
                        ownedCurrent: () => !stopped && !cleaned && phases.Active);
                }
                for (int i = 0; i < rangedQuota; i++, spawned++)
                {
                    var spot = rangedSpots[i];
                    await SpawnTimedEffect(runner, effects, spot, Art + "p2_golden_templar/summon_in/summon_in.ao", now + 1.5);
                    bool guard = divine && bossSpot is null && spawned == 0;
                    await SpawnAdd(runner, guard ? PrayerGuard : LightborneApostleRanged, boss.Level, spot, bossId, adds,
                        rarity: guard ? MonsterRarity.Unique : MonsterRarity.Normal,
                        ownedCurrent: () => !stopped && !cleaned && phases.Active);
                }
            }
            else
            {
                for (int i = 0; i < 3; i++)
                {
                    var spot = i == 0 ? aim : RingSpot(runner, arenaMiddle, angle + i * Math.Tau / 3, 24);
                    await SpawnTimedEffect(runner, effects, spot, Art + "p2_golden_templar/summon_in/summon_in.ao", now + 1.5);
                    bool guard = divine && bossSpot is null && i == 0;
                    await SpawnAdd(runner, guard ? PrayerGuard : LightborneApostle, boss.Level, spot, bossId, adds,
                        rarity: guard ? MonsterRarity.Unique : MonsterRarity.Normal,
                        ownedCurrent: () => !stopped && !cleaned && phases.Active);
                }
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
                    // Guardian of Eternity has guaranteed Maim. The shared attack handler reads a chance.
                    var effects = sm.Mods.Effects;
                    if (effects[Stat.GlobalMaimOnHit] != 0 && effects[Stat.MaimOnHitPct] < 100)
                        sm.Mods = sm.Mods with { Effects = effects.Plus(Stat.MaimOnHitPct, 100 - effects[Stat.MaimOnHitPct]) };
                    sm.ScriptHeld = true;
                    sm.BusyUntil = double.PositiveInfinity;
                    SetInvulnerable(runner, sid, sm, true, CannotBeDamagedBuff);
                    await SetMonsterTransition(runner, sid, sm, 1);
                }
            }
        }

        const string BeamHand = "jnt_R_finger01";

        async Task<uint> BeamSource(Player runner, (int X, int Y) pos, DivineRay beam)
        {
            // MiscAnimated 1206 has its own one-second charge, sustained loop and half-second release.
            var source = new EffectObject(pos.X, pos.Y, Art + "beam/beam_start.ao")
            {
                Parent = currentId, Bone = BeamHand, AnimatedFlags = 9, AnimationId = 2, Scale = .72f,
            };
            uint id = runner.TakeObjectId();
            if (!await SendWorldCreate(runner, id, () => InstanceEntities.CreateObject(id,
                InstanceEntities.ObjectTypeHash(EffectObject.TypePath), source.Blob()), null,
                () => !stopped && activeBeam == beam, wake: true, awaitBirth: false)) return 0;
            effects.Add(new(id, pos, beam.End + .5, source.AnimatedObject));
            return id;
        }

        async Task EndBeam(Player runner)
        {
            if (activeBeam is not { } beam) return;
            activeBeam = null;
            if (beam.SourceId != 0 && effects.Any(e => e.Id == beam.SourceId))
                await SendWorldRecord(runner, beam.SourceId, InstanceProtocol.AnimationUpdate(beam.SourceId, 0, 1), null);
            if (beam.VisualId != 0)
                await SendWorldRemoval(runner, beam.VisualId, null);
            if (beam.ImpactId != 0 && effects.RemoveAll(e => e.Id == beam.ImpactId) > 0)
                await SendWorldRemoval(runner, beam.ImpactId, null);
        }

        async Task ShowShield(Player runner, bool divine)
        {
            // Both golden templar rigs put the sustained channel at animation index zero.
            string path = Art + (divine ? "p2_golden_templar/channelling/channelling.ao" : "golden_templar/golden_templar.ao");
            uint id = runner.TakeObjectId();
            var obj = new EffectObject(arenaMiddle.X, arenaMiddle.Y, path) { AnimatedFlags = 9, AnimationId = 0 };
            if (await SendWorldCreate(runner, id, () => InstanceEntities.CreateObject(id,
                InstanceEntities.ObjectTypeHash(EffectObject.TypePath), obj.Blob()), null,
                () => !stopped && summonsEnd > 0, wake: true, awaitBirth: false))
                effects.Add(new(id, arenaMiddle, summonsEnd, path));
        }

        async Task StepBeam(Player runner, SpawnedMonster boss, double now)
        {
            if (activeBeam is not { } beam) return;
            bool Current() => !stopped && activeBeam == beam && Alive(boss) && beam.Generation == boss.ActionGeneration;
            if (now >= beam.End || !Current())
            {
                await EndBeam(runner);
                return;
            }
            if (now < beam.Start) return;
            var origin = boss.Walk.Position(now);
            double previous = beam.Angle;
            if (beam.Target.Instance == runner.Instance && !beam.Target.LeavingArea && beam.Target.PlayerLife > 0)
            {
                var aim = beam.Target.Walk.Position(now);
                double turn = (now - beam.Last) * Math.PI / 5;
                double delta = Math.Atan2(aim.Y - origin.Y, aim.X - origin.X) - beam.Angle;
                beam.Angle += Math.Clamp(Math.IEEERemainder(delta, Math.Tau), -turn, turn);
            }
            beam.Last = now;
            double cos = Math.Cos(beam.Angle), sin = Math.Sin(beam.Angle);
            bool turned = beam.VisualId == 0 || previous != beam.Angle;
            if (turned)
            {
                if (beam.VisualId == 0 && beam.SourceId != 0)
                    await SendWorldRecord(runner, beam.SourceId, InstanceProtocol.AnimationUpdate(beam.SourceId, 0, 0), null, still: Current);
                await SendWorldRecord(runner, currentId, InstanceProtocol.Orientation(currentId,
                    (float)(beam.Angle + Math.PI / 2)), null, still: Current);
                var wall = ProjectilesFor(runner).TraceTerrain(new(origin.X, origin.Y),
                    new(origin.X + 100 * cos, origin.Y + 100 * sin));
                beam.TerrainLength = 100 * (wall?.Fraction ?? 1);
            }
            // A Guardian can turn to stone mid-channel, even when the target stands still.
            // The ray, impact and damage pulses all stop at the same near face.
            double length = RangeToDormantStatue(origin, cos, sin, now, beam.TerrainLength);
            if (turned || length != beam.Length)
            {
                beam.Length = length;
                double x = origin.X + beam.Length * cos, y = origin.Y + beam.Length * sin;
                var ray = new BeamEffectObject(origin.X, origin.Y, currentId, (float)(x * WorldUnits.PerCell),
                    (float)(y * WorldUnits.PerCell), 0, DivineBeamRow, StartBone: BeamHand);
                beam.VisualId = await UpdateBeam(runner, beam.VisualId, ray, Current);
                var end = ((int)Math.Round(x), (int)Math.Round(y));
                if (beam.ImpactId == 0)
                    beam.ImpactId = await SpawnTimedEffect(runner, effects, end, Art + "beam/beam_hit.ao", beam.End, still: Current);
                else if (beam.EndCell != end)
                    await SendWorldRecord(runner, beam.ImpactId, InstanceProtocol.MoveTo(beam.ImpactId, end.Item1,
                        end.Item2, .033f, InstanceProtocol.FollowTerrain), null, still: Current);
                beam.EndCell = end;
            }
            if (beam.VisualId == 0 || now < beam.NextPulse || !Current()) return;
            beam.NextPulse = now + .35;
            bool InRay((int X, int Y) at)
            {
                double dx = at.X - origin.X, dy = at.Y - origin.Y;
                double along = dx * cos + dy * sin;
                return along >= 0 && along <= beam.Length && Math.Abs(-dx * sin + dy * cos) <= 6.5;
            }
            foreach (var p in ActivePlayers(runner))
            {
                if (p.Paused || InGracePeriod(p)) continue;
                // Players receive the two native timed debuffs. Only companions use the ground damage path.
                if (p.Companion is not null || p.Golems.All.Count + p.Reservations.Fighters.Count + p.Summons.Fighters.Count > 0)
                {
                    if (!beam.Exposures.TryGetValue(p, out var exposure)) beam.Exposures[p] = exposure = new();
                    await ArenaHazards.Ground(p, exposure, now,
                        (at, minion) => minion && InRay(at) ? beam.MinionDamage : DamagePacket.Empty, Current);
                }
                if (!Current() || p.PlayerLife == 0 || !InRay(p.Walk.Position(now))) continue;
                await AddPlayerDebuff(p, DivineBeamDebuff, currentId, BeamStats, beam.Linger);
                await AddPlayerDebuff(p, BeamDamage, currentId, beam.Damage, beam.Linger);
            }
        }

        async Task Cleanup(Player runner)
        {
            cleaned = true;
            uint deathSpeakerId = currentId;
            await EndBeam(runner);
            CancelAttacks();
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
            if (!stopped && !deathAudioSent && deathSpeakerId != 0 && runner.Instance.SetState(DeathAudioFlag))
            {
                deathAudioSent = true;
                await EmitVoiceLine(runner, deathSpeakerId, AvariusDeathAudio, "AvariusDeath");
            }
            Console.WriteLine("[gateway] Innocence defeated; statues, guardians, adds, and hazards cleared");
        }
    }
}
