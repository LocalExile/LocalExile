using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text.Json;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Modules.Ultimatum;

public sealed partial class UltimatumModule
{
    const string StandaloneTrialmasterArea = "MapWorldsUltimatumBossArena";
    const string StandaloneTrialmasterKey = "Ultimatum/TowerTrialmaster";
    const int StandaloneTrialmasterVariety = 9055;
    static readonly int[] BossThresholds = [75, 50, 25];
    const string ElementalMortarCast = "EASTrialMasterBossElementalMortar";
    const string SpikeMortarCast = "MMSTrialMasterBossSpikeMortar";
    const string SummonSpearCast = "EAATrialMasterSummonSpear";
    const string GroundSpearImpact = "GATrialMasterBossGroundSpearImpact";
    const string GroundSpearNova = "GSTrialMasterBossGroundSpearNova";
    const string OmegaExplosion = "GSTrialMasterBossOmegaProjectileExplode";
    static readonly string[] BossRotation = ["TrialmasterBossMeleeKnockback", "GATrialMasterBossCleave", "TrialMasterBossAbyssSlam",
        "GATrialMasterBossSlamShockwave", "TrialMasterBossThrowWeapon", ElementalMortarCast, "TrialMasterBossOmegaProjectile",
        "TrialmasterTetherSpike", SummonSpearCast, "TrialMasterCycloneBegin"];
    static readonly string[] ElementalMortarPayloads =
        ["MMSTrialMasterBossFireMortar", "MMSTrialMasterBossColdMortar", "MMSTrialMasterBossLightningMortar"];
    const string ChaosShrineCast = "TrialmasterChaosShrine";
    const string ShrinePulseArt = "Metadata/Effects/Spells/monsters_effects/League_Ultimatum/trialmaster_boss/reward_bait_nova_aoe.ao";
    const string ShrinePulse = "ShrinePulse";
    const string ClaimedShrine = "ClaimedShrine";
    string bossPause = "";
    const string BossArt = "Metadata/Effects/Spells/monsters_effects/League_Ultimatum/Trialmaster/";
    public sealed record BossCast(int Effect, double At, int X, int Y, int AimX, int AimY, double Radius,
        int Generation = 0, double Width = 0, uint Marker = 0, int? MarkerX = null, int? MarkerY = null);
    public sealed record BossZone(uint Id, string Kind, int X, int Y, double Until, uint Target = 0, uint Beam = 0, double Next = 0);
    public sealed record TrialmasterState(uint Id, int Turn = 0, int Phase = 0, double Next = 0,
        double FreezeSeconds = 0, int FreezeStep = 0, BossCast[]? Casts = null, BossZone[]? Zones = null);
    const string ProjectileMarker = "TimestopProjectileMarker";
    const string SlamMarker = "TimestopSlamMarker";
    readonly ConditionalWeakTable<Player, ConcurrentDictionary<uint, byte>> visibleTimeStopMarkers = new();

    sealed class TrialmasterFight((int X, int Y) center, byte level, TrialmasterState? state, Live? trial = null)
    {
        public int X => center.X;
        public int Y => center.Y;
        public byte Level => level;
        public Live? Trial => trial;
        public readonly SemaphoreSlim Gate = trial?.Gate ?? new(1);
        public volatile TrialmasterState? Boss = state;
        public double StanceChangedAt = double.NegativeInfinity;
        public long BossTick = System.Diagnostics.Stopwatch.GetTimestamp();
    }

    readonly ConditionalWeakTable<InstanceState, TrialmasterFight> standaloneTrialmasters = new();

    static bool BossChallenger(Player p, TrialmasterFight fight) =>
        !p.Closed && !p.LeavingArea && (fight.Trial is not { } trial || Active(p, trial));

    static IEnumerable<Player> BossChallengers(Player p, TrialmasterFight fight) =>
        Clients(p).Where(peer => BossChallenger(peer, fight));

    void KeepTrialmaster(Player p, TrialmasterFight fight)
    {
        if (stopped) return;
        if (fight.Trial is { } trial) Keep(p, trial);
        else if (fight.Boss is { } boss) p.Instance.ContentState[StandaloneTrialmasterKey] = JsonSerializer.Serialize(boss);
        else p.Instance.ContentState.TryRemove(StandaloneTrialmasterKey, out _);
    }

    static GameEvents.ScriptedMonsterPlan? StandaloneTrialmasterPlan(Player p, MonsterCatalog.Variety variety, byte level) =>
        p.Layout.Id == StandaloneTrialmasterArea && variety.Row == StandaloneTrialmasterVariety
            ? new(TrialmasterKit(p, variety, level), BossThresholds)
            : null;

    TrialmasterFight? StandaloneTrialmaster(Player p)
    {
        if (stopped || p.Layout.Id != StandaloneTrialmasterArea) return null;
        var instance = p.Instance;
        if (standaloneTrialmasters.TryGetValue(instance, out var fight)) return fight;
        var encounter = p.Area.Monsters.FirstOrDefault(entry => entry.Value is
            { Variety.Row: StandaloneTrialmasterVariety, Scripted: true, Dead: false, Life: > 0 });
        if (encounter.Value is not { } body) return null;
        return standaloneTrialmasters.GetValue(instance, _ =>
        {
            TrialmasterState? state = null;
            if (instance.ContentState.TryGetValue(StandaloneTrialmasterKey, out var json))
            {
                try { state = JsonSerializer.Deserialize<TrialmasterState>(json); }
                catch (JsonException) { }
            }
            return new(body.SpawnAnchor, body.Level, state?.Id == encounter.Key
                ? state with { FreezeSeconds = 0, FreezeStep = 0, Casts = null, Zones = null }
                : new(encounter.Key, Phase: body.LifePhases?.Completed ?? 0, Next: AreaTime(p) + 1));
        });
    }

    async Task EnterStandaloneTrialmaster(Player p)
    {
        if (StandaloneTrialmaster(p) is not { } fight) return;
        await fight.Gate.WaitAsync();
        try
        {
            await RestoreTrialmaster(p, fight);
            if (fight.Boss is { FreezeSeconds: > 0 } state)
                await PresentTimeStopMarkers(p, state.Casts ?? []);
        }
        finally { fight.Gate.Release(); }
    }

    async Task LeaveStandaloneTrialmaster(Player p)
    {
        if (stopped || p.Layout.Id != StandaloneTrialmasterArea
            || !standaloneTrialmasters.TryGetValue(p.Instance, out var fight)) return;
        var instance = p.Instance;
        if (LiveAreaPlayer(p, instance) is not null) return;
        await fight.Gate.WaitAsync();
        try
        {
            if (stopped || LiveAreaPlayer(p, instance) is not null
                || fight.Boss is not { FreezeSeconds: > 0 } state) return;
            var castsBeforeFreeze = state.Casts ?? [];
            var area = instance.World.Area;
            void CancelBody(GameArea world)
            {
                if (world.Monsters.TryGetValue(state.Id, out var boss))
                {
                    boss.DamageImmune = false;
                    boss.LifePhases?.Cancel();
                }
            }
            if (area.Driven && !area.Owned) area.Defer(CancelBody);
            else CancelBody(area);
            fight.Boss = state with
            {
                FreezeSeconds = 0,
                FreezeStep = 0,
                Casts = castsBeforeFreeze.Where(cast => cast.Marker == 0).ToArray(),
            };
            KeepTrialmaster(p, fight);
            await ReleaseBossPause(p, instance);
        }
        finally { fight.Gate.Release(); }
    }

    async Task TickStandaloneTrialmaster(Player p)
    {
        if (p.Closed || p.LeavingArea || !IsMonsterRunner(p) || StandaloneTrialmaster(p) is not { Boss: { } before } fight
            || !await fight.Gate.WaitAsync(0)) return;
        try
        {
            if (p.Area.Monsters.GetValueOrDefault(before.Id) is not { Dead: false, Life: > 0 })
                await ClearTrialmaster(p, fight);
            else await TickTrialmaster(p, fight, AreaTime(p));
            if (!ReferenceEquals(fight.Boss, before)) KeepTrialmaster(p, fight);
        }
        finally { fight.Gate.Release(); }
    }

    readonly ConcurrentDictionary<(string Id, byte Level), IReadOnlyDictionary<uint, int>> bossStats = new();

    static int BossEffect(string name) => ClientTables.Table("GrantedEffects").First("Id", name)?.Index
        ?? throw new InvalidDataException($"Unknown Trialmaster effect {name}");
    IReadOnlyDictionary<uint, int> BossStats(Player p, string name, byte level) =>
        bossStats.GetOrAdd((name, level), key => GolemData.Skill(SkillsFor(p), BossEffect(key.Id), key.Level).Stats);

    static IReadOnlyList<MonsterKitSkill> TrialmasterKit(Player p, MonsterCatalog.Variety variety, byte level)
    {
        int tetherEffect = BossEffect("TrialmasterTetherSpike");
        var nativeTether = BossKits.KitFromEffects(p, variety, level, [tetherEffect]).SingleOrDefault();
        return (variety.GrantedEffects ?? []).Select((effect, i) =>
        {
            ushort skillId = (ushort)(0x4000 + i);
            var attack = effect == tetherEffect && nativeTether is not null
                ? nativeTether.Attack with { SkillId = skillId }
                : BossKits.AttackFor(p, variety, level, effect, skillId) with { Effect = effect, NoContact = true };
            // These actions use their clip length in place of the variety's attack time.
            if (GolemData.Skill(SkillsFor(p), effect, level).Stats.GetValueOrDefault(Stat.ActionAttackOrCastTimeUsesAnimationLength) != 0)
            {
                int? length = SkillsFor(p).EffectId(effect) switch
                {
                    // TrialMasterBoss.ao uses two Melee.damage_patterns instead of a contact event.
                    // Its stance2 melee_attack_01 length is in TrialMaster/Animations/rig.amd.
                    "TrialmasterBossMeleeKnockback" => 2533,
                    "TrialMasterBossThrowWeapon" => SkillAnimations.StanceClip(variety.Id, "stance2", "Throw", 0)?.LengthMs,
                    SummonSpearCast => SkillsFor(p).MonsterContact(variety.Id, "SpellAreaOfEffectCold", 0)?.LengthMs,
                    _ => null,
                };
                if (length is > 0) attack = attack with { Seconds = length.Value / 1000d };
            }
            return new MonsterKitSkill(effect, attack, 0);
        }).ToArray();
    }

    Task RestoreTrialmaster(Player p, TrialmasterFight fight)
    {
        if (fight.Boss is not { } state || !p.Area.Monsters.TryGetValue(state.Id, out var body) || body.Dead)
            return Task.CompletedTask;
        if (body.LifePhases is null || body.LifePhases.Completed < state.Phase)
        {
            body.LifePhases = new(BossThresholds);
            for (int i = 0; i < state.Phase; i++) { body.LifePhases.Begin(0, body.MaxLife); body.LifePhases.Finish(); }
        }
        if (state.FreezeSeconds > 0) body.LifePhases.Begin(body.Life, body.MaxLife);
        body.DamageImmune = state.FreezeSeconds > 0;
        return state.FreezeSeconds > 0 ? SetModulePause(p, bossPause, true) : Task.CompletedTask;
    }

    async Task TickTrialmaster(Player p, TrialmasterFight fight, double now)
    {
        if (fight.Boss is not { } state || !p.Area.Monsters.TryGetValue(state.Id, out var boss) || boss.Dead || boss.Life == 0) return;
        await RestoreTrialmaster(p, fight);
        await TickBossZones(p, fight, boss, now);
        await TickBossCasts(p, fight, boss, now);
        if (stopped || fight.Boss is not { } current || current.FreezeSeconds > 0) return;
        state = current;
        var target = BossChallengers(p, fight).Where(peer => peer.PlayerLife > 0 && !InGracePeriod(peer))
            .MinBy(peer => Distance(boss.Walk.Position(now), peer.Walk.Position(now)));
        if (target is null || fight.Trial is null
            && (boss.Asleep || Distance(boss.Walk.Position(now), target.Walk.Position(now)) > boss.AggroRange)) return;
        if (now <= fight.StanceChangedAt) return;
        if (boss.LifePhases?.Begin(boss.Life, boss.MaxLife) == true)
        {
            bool caster = state.Phase != 1 && CasterAction(BossRotation[state.Turn % BossRotation.Length]);
            if (await ChangeTrialmasterStance(p, state.Id, boss, caster))
            {
                // Keep the life floor in place and retry this threshold on the next frame.
                boss.LifePhases.Cancel();
                fight.StanceChangedAt = now;
                return;
            }
            if (state.Phase == 1)
            {
                await CastBoss(target, fight, boss, ChaosShrineCast, now);
                boss.LifePhases.Finish();
                if (fight.Boss is { } afterShrine) fight.Boss = afterShrine with { Phase = state.Phase + 1 };
            }
            else
            {
                boss.ActionGeneration++; boss.Walk.StopAt(now); boss.DamageImmune = true;
                fight.Boss = state with { FreezeSeconds = 6, FreezeStep = 0 };
                fight.BossTick = System.Diagnostics.Stopwatch.GetTimestamp();
                KeepTrialmaster(p, fight); await SetModulePause(p, bossPause, true);
            }
            return;
        }
        if (now < state.Next || now < boss.BusyUntil || now < boss.FlinchUntil || MonsterActionFactor(boss, now) <= 0) return;
        // The order and pursuit range are estimates. Cast lengths and contacts follow the selected stance.
        string name = BossRotation[state.Turn % BossRotation.Length];
        var here = boss.Walk.Position(now); var aim = target.Walk.Position(now);
        bool melee = state.Turn % BossRotation.Length < 4;
        if (melee && Distance(here, aim) > 40)
        {
            if (now < boss.Walk.ArrivesAt) return;
            boss.Walk.Order(aim.X, aim.Y, now);
            await SendWorldRecord(p, state.Id, InstanceProtocol.ActionStarted(state.Id, here.X, here.Y, aim.X, aim.Y,
                0x2909, boss.NextSequence(), p.MonsterOrderFlags), "Ultimatum Trialmaster pursuit");
            return;
        }
        // World actions sort before stance changes. In one frame the client would
        // look for Cyclone's BarrageStart in the caster pool after spear retrieval.
        if (await ChangeTrialmasterStance(p, state.Id, boss, CasterAction(name)))
        {
            fight.StanceChangedAt = now;
            return;
        }
        await CastBoss(target, fight, boss, name, now);
        if (fight.Boss is { } afterCast) fight.Boss = afterCast with { Turn = state.Turn + 1 };
    }

    static bool CasterAction(string name) =>
        name is ElementalMortarCast or "TrialMasterBossOmegaProjectile" or "TrialmasterTetherSpike" or SummonSpearCast;

    static async Task<bool> ChangeTrialmasterStance(Player p, uint id, SpawnedMonster boss, bool caster)
    {
        await SetMonsterStateAsync(p, id, boss, "npctransform", 1);
        await SetMonsterStateAsync(p, id, boss, "castermode", caster ? 1 : 0);
        // castermode only controls an effect pack. TrialMasterBoss.act puts attacks with
        // the spear under stance2, while the caster animations are in the root pool.
        byte stance = (byte)(caster ? 0 : 1);
        var origins = p.Instance.World.MonsterOrigins;
        if (!origins.TryGetValue(id, out var origin) || origin.Object.ActorStance == stance) return false;
        origins[id] = origin with { Object = origin.Object with { ActorStance = stance } };
        await SendWorldRecord(p, id, InstanceProtocol.SetStance(id, stance, InstanceProtocol.WorldOrderKey(id), 0xa001),
            "Trialmaster combat stance");
        return true;
    }

    double GeometryRadius(Player p, SpawnedMonster boss, string name)
    {
        int radius = AttackGeometry(SkillsFor(p), BossEffect(name)).Int("__col6");
        var stats = BossStats(p, name, boss.Level);
        return SkillArea.Radius(radius, stats.GetValueOrDefault, spell: name.StartsWith("GS", StringComparison.Ordinal))
            * boss.Effects.AreaScaleFactor;
    }

    static double SpearPulseInterval(Player p) =>
        Math.Max(.1, AttackGeometry(SkillsFor(p), BossEffect(GroundSpearNova)).Int("__col3") / 1000d);

    static double MeleeContact(SpawnedMonster boss, string key) =>
        SkillAnimations.StanceClip(boss.Variety!.Id, "stance2", key, boss.Sequence)?.ContactFraction ?? .5;

    static double ClipEvent(SkillCatalog.MonsterClipContact? clip, string name) =>
        clip?.Events.FirstOrDefault(e => e.Name == name)?.Fraction(clip.LengthMs) ?? clip?.ContactFraction ?? .5;

    async Task RetrieveSpear(Player p, TrialmasterFight fight, double until)
    {
        if (fight.Boss is not { Zones: { } zones } state) return;
        // TrialMasterGroundSpear.ot plays weapon_retrieve_01 (3666 ms) on transition.
        foreach (var spear in zones.Where(z => z.Kind == "GroundSpear"))
        {
            byte component = checked((byte)QuestObject.TransitionableIndex(BossZoneComponents(spear.Kind)));
            await SendWorldRecord(p, spear.Id, InstanceEntities.TransitionableUpdate(spear.Id, component, 1),
                "Trialmaster retrieves spear");
        }
        fight.Boss = state with { Zones = [.. zones.Select(z => z.Kind == "GroundSpear" ? z with { Until = until, Next = until } : z)] };
    }

    async Task CastBoss(Player target, TrialmasterFight fight, SpawnedMonster boss, string name, double now)
    {
        if (fight.Boss is not { } state) return;
        var kit = boss.Kit.Single(k => k.Effect == BossEffect(name));
        var here = boss.Walk.Position(now); var aim = target.Walk.Position(now);
        int generation = ++boss.ActionGeneration;
        double seconds = kit.Attack.Seconds;
        boss.Walk.StopAt(now); boss.BusyUntil = now + seconds;
        ushort sequence = boss.Sequence;
        if (name == "TrialmasterTetherSpike")
            _ = MonsterSwing(target, state.Id, boss, generation, use: kit.Attack);
        else if (name != "TrialMasterBossOmegaProjectile")
        {
            // NoContact orders only send the animation. Select the named keyframes of the
            // exact clip the client accepted, including the two caster_attack variants.
            sequence = target.NextActionSequence();
            await MonsterSwing(target, state.Id, boss, generation, use: kit.Attack, sequence: sequence);
            if (target.Connection.LockstepClient) sequence = boss.Sequence;
            if (boss.SwingGeneration == generation)
            {
                // Escalating Speed can change the accepted swing duration. Clip contacts use that
                // duration, without the lockstep tail. Flight and payload delays remain independent.
                now = boss.SwingOrderedAt;
                double duration = boss.BusyUntil - target.LockstepActionTail - now;
                if (duration > 0) seconds = duration;
            }
        }
        double contact = now + seconds * (name switch
        {
            "GATrialMasterBossCleave" => MeleeContact(boss, "Cleave"),
            "TrialMasterBossAbyssSlam" => MeleeContact(boss, "Frenzy"),
            // GroundSlamOffhand is the _01_01 view of the same groundslam clip.
            "GATrialMasterBossSlamShockwave" => MeleeContact(boss, "GroundSlam"),
            "TrialMasterBossThrowWeapon" => MeleeContact(boss, "Throw"),
            ChaosShrineCast => MeleeContact(boss, "SpellAreaOfEffectChaos"),
            _ => 0,
        });
        var casts = (state.Casts ?? []).ToList();
        void Queue(string effect, double radius, double delay = 0, int x = 0, int y = 0, double width = 0, int? castGeneration = null) =>
            casts.Add(new(BossEffect(effect), contact + delay, here.X, here.Y, x == 0 ? aim.X : x, y == 0 ? aim.Y : y,
                radius, castGeneration ?? generation, width));
        switch (name)
        {
            case ChaosShrineCast:
                Queue(name, 0, castGeneration: 0);
                break;
            case ElementalMortarCast:
                var volley = SkillsFor(target).MonsterContact(boss.Variety!.Id, "Melee", sequence);
                Queue(ElementalMortarPayloads[0], 10, seconds * ClipEvent(volley, "fire"));
                Queue(ElementalMortarPayloads[1], 10, seconds * ClipEvent(volley, "cold"));
                Queue(ElementalMortarPayloads[2], 10, seconds * ClipEvent(volley, "lightning"));
                break;
            case "TrialMasterBossAbyssSlam":
                var slam = BossStats(target, name, fight.Level);
                int spikes = Math.Clamp(slam.GetValueOrDefault(Stat.UpheavalNumberOfSpikes), 1, 20);
                // The spike slam mortar is a triggered payload. Its own stat set already
                // provides the six projectiles and their 30-cell scatter.
                Queue(SpikeMortarCast, 10);
                double angle = Math.Atan2(aim.Y - here.Y, aim.X - here.X);
                for (int i = 1; i <= spikes; i++) Queue("GATrialMasterBossSlamSpikeNova", 10, i * .12,
                    here.X + (int)(i * 5 * Math.Cos(angle)), here.Y + (int)(i * 5 * Math.Sin(angle)));
                break;
            case "GATrialMasterBossSlamShockwave": Queue(name, 55, x: here.X, y: here.Y); break;
            case "GATrialMasterBossCleave": Queue(name, 37, width: 270); break;
            case "TrialmasterBossMeleeKnockback":
                // TrialMasterBoss.ao, melee_attack_01: left and right 320-unit cones.
                Queue(name, 320 / WorldUnits.PerCell, seconds * .351955, width: 179);
                Queue(name, 320 / WorldUnits.PerCell, seconds * .636872, width: 179);
                break;
            case "TrialMasterBossThrowWeapon":
                int variation = SkillsFor(target).BehaviourVariation(kit.Effect);
                int weapon = ClientTables.Table("GeometryProjectiles").By("Id")[variation].Single().Int("Projectile");
                int speed = ClientTables.Table("Projectiles")[weapon].Int("ProjectileSpeed");
                var stats = BossStats(target, name, boss.Level);
                double flight = Distance(here, aim) / Math.Max(.1,
                    ProjectileSpeed.CellsPerSecond(speed, key => boss.Effects[key], stats.GetValueOrDefault));
                Queue(GroundSpearImpact, GeometryRadius(target, boss, GroundSpearImpact), flight);
                break;
            case "TrialMasterBossOmegaProjectile":
                // The native orb has no base hit; its explosion supplies the physical payload.
                var explosion = BossAttack(target, boss, OmegaExplosion, kit.Attack.SkillId);
                var orb = kit.Attack with { NoContact = false, Damage = explosion.Damage,
                    AreaRadius = GeometryRadius(target, boss, OmegaExplosion), Ailments = explosion.Ailments };
                _ = MonsterSwing(target, state.Id, boss, generation, use: orb);
                break;
            case SummonSpearCast:
                // The grounded spear plays its own unscaled retrieval clip.
                await RetrieveSpear(target, fight, now + kit.Attack.Seconds);
                var summon = SkillsFor(target).MonsterContact(boss.Variety!.Id, "SpellAreaOfEffectCold", sequence);
                Queue("GATrialMasterBossCleave", 37, seconds * ClipEvent(summon, "cleave"), width: 270);
                break;
            case "TrialMasterCycloneBegin":
                for (int i = 0; i < 8; i++) Queue("TrialmasterCyclone", 24, seconds + i * .4);
                break;
        }
        if (stopped || fight.Boss is not { } latest) return;
        fight.Boss = latest with { Next = Math.Max(now + seconds + (name == "TrialMasterCycloneBegin" ? 4 : .3),
            casts.Where(c => c.Generation == generation).Select(c => c.At + .1).DefaultIfEmpty(0).Max()), Casts = [.. casts] };
    }

    MonsterAttack BossAttack(Player p, SpawnedMonster boss, string name, ushort skill)
    {
        int effect = BossEffect(name);
        var stats = BossStats(p, name, boss.Level);
        // Scripted impacts are built after spawn, outside the ordinary monster kit's damage scaling.
        var attack = BossKits.AttackFor(p, boss.Variety!, boss.Level, effect, skill);
        int atlasDamage = boss.Effects[Stat.UltimatumMonsterDamagePlusPctFinalFromAtlas];
        return attack with
        {
            Effect = effect, NoContact = false, Ailments = IncomingAilmentSettings(stats.GetValueOrDefault),
            Damage = atlasDamage == 0 ? attack.Damage : attack.Damage.Scale(Math.Max(0, 1 + atlasDamage / 100d)),
        };
    }

    // Scripted area hits bypass projectile resolution. ArenaHazards scales minions
    // separately so the skill's penalty never changes player damage.
    static double BossMinionFactor(MonsterAttack attack) =>
        Math.Max(0, 1 + (attack.Ailments.SourceStats?.Invoke(Stat.MonsterPenaltyAgainstMinionsDamagePlusPctFinalVsPlayerMinions) ?? 0) / 100d);

    async Task TickBossCasts(Player p, TrialmasterFight fight, SpawnedMonster boss, double now)
    {
        if (fight.Boss is not { } state) return;
        if (state.Casts is not { Length: > 0 } casts || !casts.Any(cast => cast.At <= now)) return;
        foreach (var cast in casts.Where(c => c.At <= now))
        {
            if (stopped || fight.Boss is null) return;
            if (cast.Generation != 0 && boss.ActionGeneration != cast.Generation) continue;
            if (cast.Marker != 0) await ImpactTimeStopMarker(p, fight, cast, now);
            string name = SkillsFor(p).EffectId(cast.Effect)!;
            if (name == ChaosShrineCast)
            {
                await SpawnBossShrines(p, fight, now);
                continue;
            }
            if (name == GroundSpearImpact)
            {
                var at = (cast.AimX, cast.AimY);
                await AddBossZone(p, fight, "GroundSpear", at, double.MaxValue, next: now + SpearPulseInterval(p));
                await ShowSpearContact(p, fight, name, at, cast.Radius, now);
            }
            var attack = BossAttack(p, boss, name, boss.Kit.Single(k => k.Effect == cast.Effect).Attack.SkillId);
            if (name == "TrialMasterBossOmegaProjectile" && attack.Projectile is { } orb)
            {
                var explosion = BossAttack(p, boss, OmegaExplosion, attack.SkillId);
                LaunchMonsterProjectile(p, state.Id, boss, attack with { Damage = explosion.Damage,
                    AreaRadius = GeometryRadius(p, boss, OmegaExplosion), Ailments = explosion.Ailments },
                    orb, boss.ActionGeneration, (cast.AimX, cast.AimY), sequence: boss.Sequence, releasedFrom: (cast.X, cast.Y));
                continue;
            }
            if (name.StartsWith("MMS", StringComparison.Ordinal) && attack.Projectile is { } projectile)
            {
                if (ElementalMortarPayloads.Contains(name) || name == SpikeMortarCast)
                    projectile = ElementalMortarProjectile(SkillsFor(p), cast.Effect) ?? projectile;
                LaunchMonsterProjectile(p, state.Id, boss, attack with { Projectile = projectile }, projectile, boss.ActionGeneration,
                    (cast.AimX, cast.AimY), sequence: boss.Sequence, releasedFrom: (cast.X, cast.Y));
                continue;
            }
            bool At((int X, int Y) at)
            {
                var origin = cast.Width > 0 ? (cast.X, cast.Y) : (cast.AimX, cast.AimY);
                double dx = at.X - origin.Item1, dy = at.Y - origin.Item2;
                double length = Math.Sqrt(dx * dx + dy * dy);
                if (length > cast.Radius) return false;
                if (cast.Width <= 0 || length == 0) return true;
                double direction = Math.Atan2(cast.AimY - cast.Y, cast.AimX - cast.X);
                return Math.Abs(Math.IEEERemainder(Math.Atan2(dy, dx) - direction, Math.Tau)) <= cast.Width * Math.PI / 360;
            }
            foreach (var peer in BossChallengers(p, fight))
                await ArenaHazards.Hit(peer, state.Id, boss, attack, At,
                    () => !stopped && (fight.Trial is null || fight.Trial.Run.Current == UltimatumRun.Stage.Fighting) && !boss.Dead,
                    minionFactor: BossMinionFactor(attack));
        }
        if (fight.Boss is { } latest) fight.Boss = latest with { Casts = [.. casts.Where(c => c.At > now)] };
    }

    internal static SkillCatalog.MonsterProjectileInfo? ElementalMortarProjectile(SkillCatalog catalog, int effect)
    {
        if (catalog.MonsterProjectile(effect) is not { Lobbed: true } projectile) return null;
        var row = ClientTables.Table("GrantedEffects")[effect].Int("SkillID");
        var mortar = ClientTables.Table("MonsterMortar").First(r => r.Int("Id") == row);
        string? art = mortar.IntOrNull("ImpactAnimation") is int impact
            ? ClientTables.Table("MiscAnimated")[impact].TextOrNull("AOFile") : null;
        return projectile with { LandingArt = art };
    }

    static bool IsBossShrine(string kind) => kind is "ChaosShrine" or "VaalShrine";

    static string BossZonePath(string kind) => kind == "GroundSpear"
        ? "Metadata/Monsters/LeagueUltimatum/TrialMaster/TrialMasterGroundSpear" : BossArt + kind;

    static IReadOnlyList<string> BossZoneComponents(string kind) =>
        ObjectTypes.Components(ClientTables.Table("object_types").First(r => r.Text("type") == BossZonePath(kind)));

    internal static QuestObject BossZoneObject(string kind, (int X, int Y) at) =>
        new(at.X, at.Y, BossZoneComponents(kind))
        {
            Awake = true,
            InteractionFlags = (byte)(IsBossShrine(kind) ? 1 : 0),
        };

    async Task SpawnBossShrines(Player p, TrialmasterFight fight, double now)
    {
        var stats = BossStats(p, ChaosShrineCast, fight.Level);
        int count = Math.Clamp(stats.GetValueOrDefault(Stat.OrionCircleMazeNumberOfCircles), 1, 10);
        double duration = stats.GetValueOrDefault(Stat.BaseSkillEffectDuration) / 1000d;
        double interval = Math.Max(.1, stats.GetValueOrDefault(Stat.BaseSecondarySkillEffectDuration) / 1000d);
        for (int i = 0; i < count; i++)
        {
            double angle = i * Math.Tau / count;
            var at = p.Layout.Near((fight.X + (int)(24 * Math.Cos(angle)), fight.Y + (int)(24 * Math.Sin(angle))));
            await AddBossZone(p, fight, i % 2 == 0 ? "ChaosShrine" : "VaalShrine", at, now + duration, next: now + interval);
        }
    }

    async Task AddBossZone(Player p, TrialmasterFight fight, string kind, (int X, int Y) at, double until, uint target = 0, double next = 0)
    {
        uint id = p.TakeObjectId();
        await SendWorldCreate(p, id, InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(BossZonePath(kind)),
            BossZoneObject(kind, at).Blob()), "Ultimatum Trialmaster " + kind);
        if (fight.Boss is { } state)
            fight.Boss = state with { Zones = [.. state.Zones ?? [], new BossZone(id, kind, at.X, at.Y, until, target, 0, next)] };
    }

    // The throw orders the projectile and TrialMasterGroundSpear loops the embedded weapon.
    // Its two triggered GeometryAttacks have no actor order to play their own contact art.
    static async Task ShowSpearContact(Player p, TrialmasterFight fight, string name, (int X, int Y) at, double radius, double now)
    {
        if (fight.Boss is not { } state
            || AttackGeometry(SkillsFor(p), BossEffect(name)).Ints("Animation") is not [int row]
            || ClientTables.Table("MiscAnimated")[row].TextOrNull("AOFile") is not { Length: > 0 } art) return;

        // trialmaster_boss/models/rig.amd: general_blast_01 and weapon_nova_01 play once.
        double until = now + (name == GroundSpearImpact ? .5 : 1.333);
        uint id = p.TakeObjectId();
        var effect = new EffectObject(at.X, at.Y, art) { Scale = AreaArtScale(radius, art) };
        fight.Boss = state with { Zones = [.. state.Zones ?? [], new(id, name, at.X, at.Y, until)] };
        await SendWorldCreate(p, id,
            () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(EffectObject.TypePath), effect.Blob()),
            "Trialmaster " + name, wake: true, awaitBirth: false);
    }

    async Task TickBossZones(Player p, TrialmasterFight fight, SpawnedMonster boss, double now)
    {
        if (fight.Boss is not { } initial) return;
        foreach (var zone in (initial.Zones ?? []).ToArray())
        {
            if (stopped || fight.Boss is null) return;
            if (zone.Kind == SlamMarker)
            {
                if (now < zone.Until) continue;
                await RemoveTimeStopMarker(p, zone.Id);
                if (fight.Boss is { } afterMarker)
                    fight.Boss = afterMarker with { Zones = [.. (afterMarker.Zones ?? []).Where(z => z.Id != zone.Id)] };
                continue;
            }
            if (zone.Kind == "GroundSpear" && now < zone.Until)
            {
                // Pulse admission is retained by advancing the zone's original next deadline.
                if (now >= zone.Next)
                {
                    var attack = BossAttack(p, boss, GroundSpearNova, boss.Kit.Single(k => k.Effect == BossEffect(GroundSpearNova)).Attack.SkillId);
                    double radius = GeometryRadius(p, boss, GroundSpearNova);
                    await ShowSpearContact(p, fight, GroundSpearNova, (zone.X, zone.Y), radius, now);
                    foreach (var peer in BossChallengers(p, fight)) await ArenaHazards.Hit(peer, initial.Id, boss, attack,
                        at => Distance(at, (zone.X, zone.Y)) <= radius, () => !stopped && !boss.Dead,
                        minionFactor: BossMinionFactor(attack));
                    if (fight.Boss is { } afterSpear)
                    {
                        double next = Math.Max(zone.Next + SpearPulseInterval(p), now);
                        fight.Boss = afterSpear with { Zones = [.. (afterSpear.Zones ?? []).Select(z => z.Id == zone.Id ? z with { Next = next } : z)] };
                    }
                }
            }
            if (IsBossShrine(zone.Kind) && now >= zone.Next && now < zone.Until)
                await PulseBossShrine(p, fight, boss, zone, now);
            if (now < zone.Until) continue;
            if (fight.Boss is { } afterExpire)
                fight.Boss = afterExpire with { Zones = [.. (afterExpire.Zones ?? []).Where(z => z.Id != zone.Id)] };
            var instance = p.Instance;
            if (!await TryRemoveSharedZone(p, instance, zone.Id, "Ultimatum Trialmaster effect ended"))
                RemoveSharedIdsDeferred(instance.World.Area, [zone.Id], p);
            if (zone.Beam != 0 && !await TryRemoveSharedZone(p, instance, zone.Beam, "Ultimatum Trialmaster tether ended"))
                RemoveSharedIdsDeferred(instance.World.Area, [zone.Beam], p);
        }
    }

    async Task PulseBossShrine(Player p, TrialmasterFight fight, SpawnedMonster boss, BossZone zone, double now)
    {
        if (fight.Boss is not { } state) return;
        var stats = BossStats(p, ChaosShrineCast, fight.Level);
        double interval = Math.Max(.1, stats.GetValueOrDefault(Stat.BaseSecondarySkillEffectDuration) / 1000d);
        int radius = stats.GetValueOrDefault(Stat.ActiveSkillBaseRadiusPlus);
        int effect = BossEffect(ChaosShrineCast);
        var attack = BossAttack(p, boss, ChaosShrineCast, boss.Kit.Single(k => k.Effect == effect).Attack.SkillId);
        uint visual = p.TakeObjectId();
        var at = (zone.X, zone.Y);
        var pulse = new EffectObject(at.X, at.Y, ShrinePulseArt);
        fight.Boss = state with
        {
            Zones = [.. (state.Zones ?? []).Select(z => z.Id == zone.Id ? z with { Next = now + interval } : z),
                new(visual, ShrinePulse, at.X, at.Y, now + .5)]
        };
        await SendWorldCreate(p, visual,
            () => InstanceEntities.CreateObject(visual, InstanceEntities.ObjectTypeHash(EffectObject.TypePath), pulse.Blob()),
            "Trialmaster shrine pulse", wake: true, awaitBirth: false);
        foreach (var peer in BossChallengers(p, fight))
            await ArenaHazards.Hit(peer, state.Id, boss, attack, point => Distance(point, at) <= radius, () => !stopped && !boss.Dead,
                minionFactor: BossMinionFactor(attack));
    }

    async Task<bool> TakeBossCurrency(Player p, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if ((p.Layout.Id == StandaloneTrialmasterArea ? StandaloneTrialmaster(p) : Of(p)?.Fight) is not { } fight || fight.Boss?.Zones?.FirstOrDefault(z => z.Id == use.TargetId) is not { Kind: "ChaosShrine" or "VaalShrine" } zone) return false;
        if (!BossChallenger(p, fight) || p.PlayerLife == 0 || p.Paused || Distance(p.Walk.Position(AreaTime(p)), (zone.X, zone.Y)) > 8)
            return true;
        await fight.Gate.WaitAsync();
        try
        {
            double now = AreaTime(p);
            if (fight.Trial is { } trial && trial.Run.Current != UltimatumRun.Stage.Fighting
                || fight.Boss?.Zones?.FirstOrDefault(z => z.Id == zone.Id) is not { } current
                || !IsBossShrine(current.Kind) || now >= current.Until || p.Paused
                || !BossChallenger(p, fight) || p.PlayerLife == 0 || Distance(p.Walk.Position(now), (current.X, current.Y)) > 8)
                return true;
            fight.Boss = fight.Boss with
            {
                Zones = [.. fight.Boss.Zones!.Select(z => z.Id == zone.Id ? z with { Kind = ClaimedShrine, Until = now + .6 } : z)]
            };
            KeepTrialmaster(p, fight);
            byte component = checked((byte)QuestObject.TransitionableIndex(BossZoneComponents(zone.Kind)));
            await SendWorldRecord(p, zone.Id, InstanceEntities.TransitionableUpdate(zone.Id, component, 2),
                "Ultimatum Trialmaster shrine claimed");
            var type = ItemsFor(p).Find(zone.Kind == "ChaosShrine" ? "Metadata/Items/Currency/CurrencyRerollRare" : "Metadata/Items/Currency/CurrencyCorrupt")!;
            var ground = new WorldItemObject(zone.X, zone.Y, ItemCatalog.Create(type));
            uint id = p.Instance.Ground.Add(ground, p, shared: false);
            await SendGroundItem(p, id, ground, "Ultimatum Trialmaster currency", justDropped: true);
        }
        finally { fight.Gate.Release(); }
        return true;
    }

    static string TimeStopMarkerKind(BossCast cast) => cast.Width == 0 ? ProjectileMarker : SlamMarker;

    internal static byte[] TimeStopMarkerPacket(uint id, bool projectile, int x, int y, float rotation = 0, bool lockstep = false)
    {
        string kind = projectile ? ProjectileMarker : SlamMarker;
        var marker = new QuestObject(x, y, BossZoneComponents(kind), Rotation: rotation, TransitionState: 1)
        {
            Awake = true,
            StateMachine = new StateMachineData([], 0),
        };
        return InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(BossArt + kind), marker.Blob(),
            headerU32: lockstep ? uint.MaxValue : 0);
    }

    static async Task SendTimeStopPacket(Player peer, byte[] bytes, string label)
    {
        try { await SendPausedWorldPacket(peer, bytes, label); }
        catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException) { }
    }

    async Task PresentTimeStopMarkers(Player p, IEnumerable<BossCast> casts)
    {
        foreach (var cast in casts.Where(c => c.Marker != 0))
            foreach (var peer in Clients(p))
            {
                var visible = visibleTimeStopMarkers.GetOrCreateValue(peer);
                if (!visible.TryAdd(cast.Marker, 0)) continue;
                // Telegraphs must be written in a zero-length frame while the simulated clock is stopped.
                float rotation = (float)Math.Atan2(cast.AimY - cast.Y, cast.AimX - cast.X);
                await SendTimeStopPacket(peer, TimeStopMarkerPacket(cast.Marker, cast.Width == 0,
                    cast.MarkerX ?? cast.AimX, cast.MarkerY ?? cast.AimY,
                    rotation, peer.Connection.LockstepClient), "Trialmaster time-stop telegraph");
            }
    }

    async Task ImpactTimeStopMarker(Player p, TrialmasterFight fight, BossCast cast, double now)
    {
        var kind = TimeStopMarkerKind(cast);
        byte component = checked((byte)QuestObject.TransitionableIndex(BossZoneComponents(kind)));
        foreach (var peer in Clients(p))
        {
            if (!visibleTimeStopMarkers.GetOrCreateValue(peer).ContainsKey(cast.Marker)) continue;
            await SendTimeStopPacket(peer, InstanceEntities.TransitionableUpdate(cast.Marker, component, 2),
                "Trialmaster time-stop impact");
        }
        if (kind == ProjectileMarker)
        {
            // The projectile marker's native transition deletes the marker before the projectile takes over.
            foreach (var peer in Clients(p)) visibleTimeStopMarkers.GetOrCreateValue(peer).TryRemove(cast.Marker, out _);
        }
        else if (fight.Boss is { } latest)
            fight.Boss = latest with
            {
                Zones = [.. latest.Zones ?? [], new(cast.Marker, SlamMarker, cast.MarkerX ?? cast.AimX, cast.MarkerY ?? cast.AimY, now + .5)]
            };
    }

    async Task RemoveTimeStopMarker(Player p, uint id)
    {
        foreach (var peer in Clients(p))
            if (visibleTimeStopMarkers.GetOrCreateValue(peer).TryRemove(id, out _))
                await SendTimeStopPacket(peer, InstanceProtocol.RemoveObject(id), "Trialmaster time-stop marker ends");
    }

    async Task TickFrozenBoss(Player p, TrialmasterFight fight)
    {
        if (fight.Boss is not { FreezeSeconds: > 0 } state || !p.Area.Monsters.TryGetValue(state.Id, out var boss)) return;
        long tick = System.Diagnostics.Stopwatch.GetTimestamp();
        double remaining = Math.Max(0, state.FreezeSeconds - System.Diagnostics.Stopwatch.GetElapsedTime(fight.BossTick, tick).TotalSeconds);
        fight.BossTick = tick;
        var target = BossChallengers(p, fight).FirstOrDefault(peer => peer.PlayerLife > 0 && !InGracePeriod(peer));
        if (target is null)
        {
            if (fight.Trial is null)
            {
                var castsBeforeFreeze = state.Casts ?? [];
                foreach (var cast in castsBeforeFreeze)
                    if (cast.Marker != 0) await RemoveTimeStopMarker(p, cast.Marker);
                boss.DamageImmune = false;
                boss.LifePhases?.Cancel();
                fight.Boss = state with
                {
                    FreezeSeconds = 0, FreezeStep = 0,
                    Casts = castsBeforeFreeze.Where(cast => cast.Marker == 0).ToArray(),
                };
                KeepTrialmaster(p, fight);
                await ReleaseBossPause(p, p.Instance);
            }
            else await ClearTrialmaster(p, fight, deferSharedRemovals: true);
            return;
        }
        int step = Math.Min(3, 1 + (int)((6 - remaining) / 2));
        var casts = (state.Casts ?? []).ToList();
        for (int i = state.FreezeStep; i < step; i++)
        {
            bool spell = CasterAction(BossRotation[state.Turn % BossRotation.Length]);
            string effect = spell ? "TrialmasterTimestopProjectile" : "TrialmasterTimestopSlam";
            var entry = boss.Kit.Single(k => k.Effect == BossEffect(effect));
            double angle = i * Math.Tau / 3;
            var here = p.Layout.Near((fight.X + (int)(35 * Math.Cos(angle)), fight.Y + (int)(35 * Math.Sin(angle))));
            var aim = target.Walk.Position(AreaTime(p));
            var markerAt = spell ? aim : p.Layout.Near(((here.X + aim.X) / 2, (here.Y + aim.Y) / 2));
            boss.Walk.Teleport(here.X, here.Y, AreaTime(p));
            ushort sequence = boss.NextSequence();
            foreach (var peer in Clients(p))
            {
                await SendTimeStopPacket(peer, InstanceProtocol.Teleport(state.Id, here.X, here.Y, worldZ: InstanceProtocol.FollowTerrainZ), "Trialmaster frozen teleport");
                await SendTimeStopPacket(peer, InstanceProtocol.ActionStarted(state.Id, here.X, here.Y, aim.X, aim.Y,
                    entry.Attack.SkillId, sequence, peer.MonsterOrderFlags), "Trialmaster frozen attack");
            }
            casts.Add(new(BossEffect(spell ? "TrialMasterBossOmegaProjectile" : "GATrialMasterBossSlamShockwave"),
                AreaTime(p) + 1 + i * .6, here.X, here.Y, aim.X, aim.Y, spell ? 10 : 55,
                Width: spell ? 0 : 60, Marker: p.TakeObjectId(), MarkerX: markerAt.X, MarkerY: markerAt.Y));
        }
        if (stopped) return;
        fight.Boss = state with { FreezeSeconds = remaining, FreezeStep = step, Casts = [.. casts] };
        try { await PresentTimeStopMarkers(p, casts); }
        finally
        {
            if (!stopped)
            {
                if (remaining <= 0)
                {
                    boss.DamageImmune = false;
                    boss.LifePhases?.Finish();
                    if (fight.Boss is { } latest) fight.Boss = latest with { Phase = state.Phase + 1, Next = AreaTime(p) + 3 };
                }
                KeepTrialmaster(p, fight);
                if (remaining <= 0) await ReleaseBossPause(p, p.Instance);
            }
        }
    }

    async Task ReleaseBossPause(Player p, InstanceState instance)
    {
        if (LiveAreaPlayer(p, instance) is { } live)
            await SetModulePause(live, bossPause, false);
        else if (ReferenceEquals(p.Instance, instance))
            await SetModulePause(p, bossPause, false);
        else
            instance.World.SetModulePauseHold(bossPause, false);
    }

    static void RemoveSharedZonesDeferred(GameArea area, IReadOnlyList<BossZone>? zones, Player? actor = null)
    {
        if (zones is not { Count: > 0 }) return;
        List<uint>? ids = null;
        foreach (var zone in zones)
        {
            if (zone.Kind == SlamMarker) continue;
            (ids ??= []).Add(zone.Id);
            if (zone.Beam != 0) ids.Add(zone.Beam);
        }
        if (ids is not null) RemoveSharedIdsDeferred(area, ids, actor);
    }

    static void RemoveSharedIdsDeferred(GameArea area, IReadOnlyList<uint> ids, Player? actor = null,
        string label = "Ultimatum Trialmaster ended")
    {
        if (ids.Count == 0) return;
        void Clear(GameArea world)
        {
            foreach (uint id in ids)
                world.Delta.RemoveSharedObject(id, InstanceProtocol.RemoveObject(id), label);
        }
        if (!area.Driven || area.Owned)
        {
            Clear(area);
            return;
        }
        if (actor is not null)
            foreach (uint id in ids)
                area.Objects.RecordDirect(id, InstanceProtocol.RemoveObject(id), AreaDelta.Kind.Remove, actor, label);
        area.Defer(Clear);
    }

    static async Task<bool> TryRemoveSharedZone(Player preferred, InstanceState instance, uint id, string label)
    {
        if (!instance.World.Clock.IsRunning || LiveAreaPlayer(preferred, instance) is not { } live)
            return false;
        try { await SendWorldRemoval(live, id, label); }
        catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException) { }
        return !instance.World.Area.Objects.Has(id);
    }

    void StopTrialmaster(InstanceState instance, TrialmasterFight fight)
    {
        var state = Interlocked.Exchange(ref fight.Boss, null);
        instance.World.SetModulePauseHold(bossPause, false);
        var peer = InGame.Keys.FirstOrDefault(p => !p.Closed && !p.LeavingArea && ReferenceEquals(p.Instance, instance));
        List<uint>? markers = null;
        if (state is not null)
        {
            if (instance.World.Area.Monsters.TryGetValue(state.Id, out var body))
            {
                body.DamageImmune = false;
                body.LifePhases?.Cancel();
            }
            if (peer is not null)
            {
                foreach (var cast in state.Casts ?? [])
                    if (cast.Marker != 0) (markers ??= []).Add(cast.Marker);
                foreach (var zone in state.Zones ?? [])
                    if (zone.Kind == SlamMarker) (markers ??= []).Add(zone.Id);
            }
            RemoveSharedZonesDeferred(instance.World.Area, state.Zones, peer);
        }
        if (peer is not null) _ = FinishStopTrialmaster(peer, instance, markers);
    }

    async Task FinishStopTrialmaster(Player peer, InstanceState instance, List<uint>? markers)
    {
        try
        {
            if (markers is not null)
                foreach (uint id in markers)
                    await RemoveTimeStopMarker(peer, id);
        }
        finally
        {
            await ReleaseBossPause(peer, instance);
        }
    }

    async Task ClearTrialmaster(Player p, TrialmasterFight fight, bool deferSharedRemovals = false)
    {
        var instance = p.Instance;
        var state = Interlocked.Exchange(ref fight.Boss, null);
        if (state is not null && instance.World.Area.Monsters.TryGetValue(state.Id, out var body))
        {
            body.DamageImmune = false;
            body.LifePhases?.Cancel();
        }
        bool pauseReleased = false;
        try
        {
            if (state is not null)
            {
                foreach (var cast in state.Casts ?? [])
                    if (cast.Marker != 0) await RemoveTimeStopMarker(p, cast.Marker);
                foreach (var zone in state.Zones ?? [])
                    if (zone.Kind == SlamMarker) await RemoveTimeStopMarker(p, zone.Id);
            }
            await ReleaseBossPause(p, instance);
            pauseReleased = true;
            if (state?.Zones is { Length: > 0 } zones)
            {
                if (deferSharedRemovals || !instance.World.Clock.IsRunning || p.Paused || LiveAreaPlayer(p, instance) is null)
                {
                    RemoveSharedZonesDeferred(instance.World.Area, zones, p);
                }
                else
                {
                    var area = instance.World.Area;
                    List<uint>? leftovers = null;
                    foreach (var zone in zones)
                    {
                        if (zone.Kind == SlamMarker) continue;
                        if (!await TryRemoveSharedZone(p, instance, zone.Id, "Ultimatum Trialmaster ended"))
                            (leftovers ??= []).Add(zone.Id);
                        if (zone.Beam != 0 && !await TryRemoveSharedZone(p, instance, zone.Beam, "Ultimatum Trialmaster tether ended"))
                            (leftovers ??= []).Add(zone.Beam);
                    }
                    if (leftovers is not null) RemoveSharedIdsDeferred(area, leftovers, p);
                }
            }
        }
        finally
        {
            if (!pauseReleased) await ReleaseBossPause(p, instance);
        }
    }
}
