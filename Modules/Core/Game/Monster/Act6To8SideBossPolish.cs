using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Act6To8Driver;
using static CampaignBossHelpers;
using static Program;

/// <summary>
/// Act 6 &amp; Act 8 side-boss polish encounters (augmenting ordinary <c>BossKits</c> AI cleanly):
/// <list type="bullet">
/// <item><b>Hector Titucius (<c>2_8_5</c> Bath House)</b>: Projectile-blocking shield while charging
/// with telegraphed fire-orb bursts on arrival and a native combo windup.</item>
/// <item><b>Toxic Conduits (<c>2_8_2_1</c>)</b>: Spawns <b>Towering Aberration</b> (<c>ZombieGiantBoss[1175]</c>)
/// when all 5 <c>ZombieGiantSummoningPackMember[1176]</c> (<i>Lingering Aberration</i>) die.</item>
/// <item><b>Defiled Proclamation (<c>2_6_9</c> Western Forest)</b>: Cascading <c>RockGolemSlamTriggered1..6[138..143]</c>
/// multi-slams.</item>
/// <item><b>Brinecrack (<c>2_6_13</c> Cavern of Anger)</b>: <c>NessaCrabWhirlingBlades[354]</c> dash-slash +
/// <c>NessaCrabTriggeredEarthquake[5494]</c> delayed aftershock.</item>
/// <item><b>Nightbringer Lucius (<c>2_8_6</c> Lunaris Concourse)</b>: Sweeping ion-cannon beams +
/// <c>AxisShieldCharge[234]</c> &amp; <c>AxisBossIceCrash[4814]</c>.</item>
/// <item><b>Regulus, Sun's Herald (<c>2_8_11</c> Solaris Concourse)</b>: <c>AxisBossSummonMagmaDaemon[4218]</c>
/// magma orbs + burning ground + <c>AxisLeapSlam[814]</c>.</item>
/// </list>
/// </summary>
internal sealed class Act6To8SideBossPolish : IEncounter
{
    public const string WesternForest = "2_6_9";
    public const string CavernOfAnger = "2_6_13";
    public const string ToxicConduits = "2_8_2_1";
    public const string BathHouse = "2_8_5";
    public const string LunarisConcourse = "2_8_6";
    public const string SolarisConcourse = "2_8_11";

    public static readonly string[] Areas =
        [WesternForest, CavernOfAnger, ToxicConduits, BathHouse, LunarisConcourse, SolarisConcourse];

    public const string DefiledProclamation = "Metadata/Monsters/RockGolem/RockGolemProclamationBoss";      // MV 4754
    public const string Brinecrack = "Metadata/Monsters/NessaCrab/NessaCrab";                               // MV 6004
    public const string LingeringAberration = "Metadata/Monsters/Zombies/ZombieGiantSummoningPackMember";   // MV 1176
    public const string ToweringAberration = "Metadata/Monsters/Zombies/ZombieGiantBoss";                   // MV 1175
    public const string HectorTitucius = "Metadata/Monsters/Exiles/Titucius";                               // MV 6092
    public const string NightbringerLucius = "Metadata/Monsters/Axis/AxisEliteLunarisBoss_";                // MV 1410
    public const string Regulus = "Metadata/Monsters/Axis/AxisEliteSolarisBoss";                            // MV 1405

    const ushort FrontalShieldBuffRow = 1885; // frontal_proximity_shield

    const int TituciusFirstChargeEffect = 7845;
    const int TituciusFireOrbsEffect = 7848;
    const int TituciusComboEffect = 8466;
    const double TituciusChargeReach = 65;
    const string TituciusWarningArt = "Metadata/Effects/Spells/monsters_effects/League_Affliction/affliction_mods/telegraph_general_aoe.ao";
    const string TituciusImpactArt = "Metadata/Effects/Spells/monsters_effects/act8/Titucius/shield_charge/impact.ao";
    const string TituciusSlamArt = "Metadata/Effects/Spells/monsters_effects/act8/Titucius/slam/slam.ao";
    const string FireOrbArt = "Metadata/Effects/Spells/monsters_effects/act6/Abberath/ComboFireballBig.ao";
    const string CrabLeapArt = "Metadata/Effects/Spells/monsters_effects/act6/nessacrab/leap.ao";
    const string IonCannonArt = "Metadata/Effects/Spells/monsters_effects/blackguard_cleric/ioncannon/ioncannonbc.ao";
    const string MagmaImpactArt = "Metadata/Effects/Spells/monsters_effects/act4/kaom/volcano/volcanicimpact.ao";
    const string MagmaPoolArt = "Metadata/Effects/Spells/monsters_effects/act4/kaom/volcano/loop_lavapool.ao";

    // The Fire Orbs row is Triggerable (not Triggered) and has no cooldown. The charge owns its release.
    internal static bool AllowKitEffect(MonsterCatalog.Variety variety, int effect, string? _) =>
        variety.Id != HectorTitucius || effect is not (>= TituciusFirstChargeEffect and <= TituciusFireOrbsEffect or TituciusComboEffect);

    // Per-instance state and per-player hazard state: the host owns one encounter object for the area instance.
    readonly EncounterContext context;
    readonly string area;
    readonly Dictionary<Player, ArenaHazards.Exposure> magmaExposures = [];
    // The kill hook only reports; the encounter owns the inbox, so a death reported before the first Step (and before
    // AreaPolish exists) is not lost and the hook never writes authored state.
    readonly System.Collections.Concurrent.ConcurrentQueue<PendingGiantDeath> pendingGiantDeaths = new();
    AreaPolish? state;

    public Act6To8SideBossPolish(EncounterContext context, string area)
    {
        this.context = context;
        this.area = area;
    }

    EncounterOutput Output => context.Output;
    EncounterMath Formulas => context.Formulas;
    BossCombat Combat => context.Combat;
    EncounterRng Rng => context.Rng;

    public Task Bind(Player viewer) => Task.CompletedTask;

    public async Task Step(Player runner, double now)
    {
        if (!Current(runner)) return;
        state ??= new AreaPolish(this, runner, area);
        await state.Step(runner, now);
    }

    public Task Leaving(Player player)
    {
        if (magmaExposures.TryGetValue(player, out var exposure)) exposure.Last = double.NaN;
        // The area instance outlives the player: drop the key too, or a re-entry keeps the old exposure alive.
        magmaExposures.Remove(player);
        if (area == BathHouse && !HasLivingPlayer(player, except: player)) state?.CancelTitucius();
        return Task.CompletedTask;
    }

    static bool HasLivingPlayer(Player runner, Player? except = null) =>
        runner.Frames.Players().Any(p => p != except && p.Connection.PlayerSent && p.PlayerLife > 0
            && ReferenceEquals(p.Instance, runner.Instance));

    public void Stop()
    {
        state?.StopAndClear();
        state = null;
        pendingGiantDeaths.Clear();
        foreach (var exposure in magmaExposures.Values) exposure.Last = double.NaN;
        magmaExposures.Clear();
    }

    bool Current(Player player) =>
        player.Layout.Id == area && Game.CurrentGameWork && player.Connection.PlayerSent
        && !player.Closed && !player.LeavingArea && !player.Paused;

    internal ArenaHazards.Exposure ExposureFor(Player player) =>
        magmaExposures.TryGetValue(player, out var exposure) ? exposure : magmaExposures[player] = new();

    internal bool TryExposure(Player player, out ArenaHazards.Exposure exposure) =>
        magmaExposures.TryGetValue(player, out exposure!);

    void ResetExposures()
    {
        foreach (var exposure in magmaExposures.Values) exposure.Last = double.NaN;
    }

    /// <summary>The kill hook only reports the death; the host pass applies it on the next step. The trigger is chosen
    /// by the event that saw every aberration already dead at report time, not by the first record drained later.</summary>
    public static Task OnMonsterKilled(MonsterKill kill)
    {
        var player = kill.Player;
        if (player.Layout.Id != ToxicConduits || kill.Monster.VarietyId != LingeringAberration) return Task.CompletedTask;
        if (Game.TryGetLiveEncounter(player.Area, nameof(Act6To8SideBossPolish), out var live)
            && live is Act6To8SideBossPolish encounter)
        {
            bool allDead = !player.Area.Monsters.Values.Any(m => m.Variety?.Id == LingeringAberration && Alive(m));
            encounter.ReportLingeringAberrationDeath((kill.Monster.X, kill.Monster.Y),
                (byte)Math.Clamp(kill.Monster.Level, 1, 100), allDead);
        }
        return Task.CompletedTask;
    }

    internal void ReportLingeringAberrationDeath((int X, int Y) at, byte level, bool allDeadAtReport) =>
        pendingGiantDeaths.Enqueue(new(at, level, allDeadAtReport));

    /// <summary>Drains the one inbox and returns the first event that saw all aberrations dead, the one base used to
    /// spawn the giant. Records after it are still consumed; an earlier non-trigger record never spawns.</summary>
    internal bool TryTakeGiantDeathTrigger(out (int X, int Y) at, out byte level)
    {
        bool found = false;
        at = default;
        level = 0;
        while (pendingGiantDeaths.TryDequeue(out var death))
        {
            if (found || !death.AllDeadAtReport) continue;
            found = true;
            at = death.At;
            level = death.Level;
        }
        return found;
    }

    sealed record PendingGiantDeath((int X, int Y) At, byte Level, bool AllDeadAtReport);

    sealed record TituciusCharge(SpawnedMonster Source, int Generation, (int X, int Y) Destination, int Tier,
        double Arrival);

    sealed record MagmaPatch((int X, int Y) At, double Ends, double Radius);

    sealed class AreaPolish
    {
        readonly Act6To8SideBossPolish encounter;
        readonly GameArea gameArea;
        readonly string area;
        EncounterOutput Output => encounter.Output;
        EncounterMath Formulas => encounter.Formulas;
        BossCombat Combat => encounter.Combat;
        EncounterRng Rng => encounter.Rng;
        public AreaPolish(Act6To8SideBossPolish encounter, Player owner, string area)
        {
            this.encounter = encounter;
            gameArea = owner.Area;
            this.area = area;
        }
        readonly List<TimedEffect> effects = [];
        readonly List<ScheduledHit> hits = [];
        readonly List<MagmaPatch> magma = [];

        uint tituciusId;
        TituciusCharge? tituciusCharge;
        bool giantSpawned, stopped;
        double nextSpecialAt, nextSecondaryAt;
        int chargeTier;

        public void StopAndClear()
        {
            stopped = true;
            if (area == BathHouse) CancelTitucius();
        }

        public async Task Step(Player runner, double now)
        {
            if (stopped || !Game.CurrentGameWork || runner.Paused) return;
            if (area == BathHouse && (tituciusCharge is not null || hits.Count != 0))
            {
                // Hector owns the whole Bath House queue. Cancel the entire burst before any due hit can resolve,
                // including a short freeze that would otherwise wear off before the first impact.
                var source = tituciusCharge?.Source ?? hits[0].Source;
                var generation = tituciusCharge?.Generation ?? hits[0].Generation;
                if (!TituciusCurrent(source, generation, now) || runner.PlayerLife == 0 && !HasLivingPlayer(runner))
                {
                    ClearTituciusShield();
                    hits.Clear();
                    await ClearAllEffects(runner, effects);
                    return;
                }
            }
            await ExpireEffects(runner, effects, now);
            await ResolveHits(runner, hits, effects, now, () => !stopped);
            magma.RemoveAll(m => now >= m.Ends);

            // Reported deaths are drained here, as the area runner. Only the event that already saw all aberrations dead
            // spawns the giant, in its own position; the scan below still covers deaths the hook did not report.
            bool giantTrigger = encounter.TryTakeGiantDeathTrigger(out var deathAt, out byte deathLevel);
            if (giantTrigger && !giantSpawned)
                await CheckToxicConduitsGiant(runner, deathAt, deathLevel);

            switch (area)
            {
                case BathHouse: await StepTitucius(runner, now); break;
                case ToxicConduits: await StepToxicConduits(runner, now); break;
                case WesternForest: await StepProclamation(runner, now); break;
                case CavernOfAnger: await StepBrinecrack(runner, now); break;
                case LunarisConcourse: await StepLucius(runner, now); break;
                case SolarisConcourse: await StepRegulus(runner, now); break;
            }
        }

        // ---- Hector Titucius (2_8_5) ----

        bool TituciusCurrent(SpawnedMonster boss, int? generation, double now) =>
            !stopped && Game.CurrentGameWork && Alive(boss) && boss.Hostile && !boss.Asleep && !boss.WorldHidden
            && ReferenceEquals(gameArea.Monsters.GetValueOrDefault(tituciusId), boss)
            && boss.ActionGeneration == generation && now >= boss.FlinchUntil && Game.MonsterActionFactor(boss, now) > 0;

        public void CancelTitucius()
        {
            ClearTituciusShield();
            hits.Clear();
            // Stop and the last player's departure have no live sender. Retire shared creates from join replay too.
            if (effects.Count == 0) return;
            var ids = effects.Select(fx => fx.Id).ToArray();
            effects.Clear();
            void Remove(GameArea area)
            {
                foreach (uint id in ids) area.Delta.RemoveSharedObject(id, InstanceProtocol.RemoveObject(id));
            }
            if (gameArea.Driven && !gameArea.Owned) gameArea.Defer(Remove);
            else Remove(gameArea);
        }

        async Task StepTitucius(Player runner, double now)
        {
            if (tituciusCharge is { } charge)
            {
                var walk = charge.Source.Walk;
                if (!walk.ReachedGoal || walk.Destination != charge.Destination || walk.MovementBlocked(now))
                {
                    ClearTituciusShield();
                    return;
                }
                if (now < walk.ArrivesAt)
                {
                    if (walk.ArrivesAt != charge.Arrival)
                        SetTituciusArrival(charge with { Arrival = walk.ArrivesAt }, now);
                    return;
                }
                ClearTituciusShield();
                var landing = walk.Position(now);
                if (Distance(landing, charge.Destination) <= 2)
                    await FinishTituciusCharge(runner, charge, landing, now);
                return;
            }

            var entry = gameArea.Monsters.FirstOrDefault(p => p.Value.Hostile && p.Value.Variety?.Id == HectorTitucius);
            if (entry.Value is not { } boss || !Alive(boss))
            {
                if (effects.Count != 0) await ClearAllEffects(runner, effects);
                return;
            }
            tituciusId = entry.Key;
            var pos = boss.Walk.Position(now);
            if (!CanAct(boss, now)) return;
            var target = NearestLivingTarget(runner, pos, now, maxRange: TituciusChargeReach, awakeId: tituciusId);
            if (target is null) return;
            if (nextSpecialAt == 0) { nextSpecialAt = now + 4.5; nextSecondaryAt = now + 8.0; }

            // The area runner can be dead while a party member is fighting. SendMonsterAction needs a living player.
            var sender = runner.PlayerLife == 0 ? target : runner;
            var aim = target.Walk.Position(now);
            double distance = Distance(pos, aim);
            bool charged = false;
            if (now >= nextSpecialAt && distance >= 18)
            {
                nextSpecialAt = now + 1;
                charged = await MoveToward(sender, tituciusId, boss, aim, now, stopRange: 7,
                    log: "[Titucius] Shield Charge run", requireArrival: true);
                if (stopped || !Game.CurrentGameWork) return;
            }
            if (charged)
            {
                nextSpecialAt = now + 7.5;
                Combat.SetEncounterProximityShield(gameArea, boss, 16);
                SetTituciusArrival(new(boss, boss.ActionGeneration, boss.Walk.Destination, chargeTier++ % 3 + 1,
                    boss.Walk.ArrivesAt), now);
            }
            else if (now >= nextSecondaryAt && distance <= 28)
            {
                await BindEffects(runner, tituciusId, boss, [TituciusComboEffect]);
                if (await CastAction(sender, tituciusId, boss, TituciusComboEffect, aim, 3, now, "[Titucius] Combo windup",
                    useMonsterOrder: true) is not int gen)
                    return;
                nextSecondaryAt = now + 9.0;
                await WarnTituciusHit(runner,
                    new(now + 1.15, tituciusId, boss, aim, 14, PhysicalAttack(boss, 1.2, 14), gen, TituciusSlamArt, 1.2f));
            }
        }

        void SetTituciusArrival(TituciusCharge charge, double now)
        {
            tituciusCharge = charge;
            charge.Source.BusyUntil = Math.Max(charge.Source.BusyUntil, charge.Arrival + 1.8);
            Combat.SetChargeProjectileBlock(charge.Source, charge.Arrival);
            gameArea.Buffs.Set(tituciusId, new(FrontalShieldBuffRow, tituciusId, U68: Buff.Seconds(charge.Arrival - now)));
        }

        void ClearTituciusShield()
        {
            if (tituciusCharge is not { } charge) return;
            tituciusCharge = null;
            Combat.SetEncounterProximityShield(gameArea, charge.Source, 0);
            Combat.SetChargeProjectileBlock(charge.Source, 0);
            gameArea.Buffs.Clear(tituciusId, FrontalShieldBuffRow, tituciusId);
        }

        async Task FinishTituciusCharge(Player runner, TituciusCharge charge, (int X, int Y) landing, double now)
        {
            var boss = charge.Source;
            boss.BusyUntil = Math.Max(boss.BusyUntil, now + 1.6);
            await WarnTituciusHit(runner, new(now + 0.5, tituciusId, boss, landing, 13,
                PhysicalAttack(boss, 1.0 + charge.Tier * 0.15, 13), charge.Generation, TituciusImpactArt, 1.15f));

            // TriggeredFireOrbs is cast on the charge's event: its own projectile count and physical damage.
            var orbStats = Game.GolemData.Skill(Game.SkillsFor(runner), TituciusFireOrbsEffect, boss.Level).Stats;
            if (orbStats.GetValueOrDefault(Stat.CastOnTriggerChargeEventPct) < 100) return;
            int orbCount = Math.Clamp(1 + orbStats.GetValueOrDefault(Stat.NumberOfAdditionalProjectiles), 1, 8);
            var orbDamage = BossKits.AttackFor(runner, boss.Variety!, boss.Level,
                TituciusFireOrbsEffect, 0x4000).Damage;
            var orbAttack = new MonsterAttack(0x4000, 1.0, 9.5, orbDamage) { Spell = true, Scripted = true };
            HashSet<(int X, int Y)> marked = [];
            for (int i = 0; i < orbCount; i++)
            {
                var spot = RingSpot(runner, landing, i * (Math.Tau / orbCount), 12);
                if (marked.Add(spot))
                    await WarnTituciusHit(runner, new(now + 0.85 + i * 0.12, tituciusId, boss, spot, 9.5,
                        orbAttack, charge.Generation, FireOrbArt, 0.95f));
            }
        }

        async Task WarnTituciusHit(Player runner, ScheduledHit hit)
        {
            var (x, y) = hit.Spot;
            var layout = runner.Layout;
            if (x < 0 || y < 0 || layout.GridW > 0 && x >= layout.GridW || layout.GridH > 0 && y >= layout.GridH
                || layout.Walkable?.Invoke(x, y) == false) return;
            bool Current() => TituciusCurrent(hit.Source, hit.Generation, Game.AreaTime(runner));
            if (await SpawnTimedEffect(runner, effects, hit.Spot, TituciusWarningArt, hit.At,
                scale: (float)(hit.Radius / 14), still: Current) != 0)
                hits.Add(hit);
        }

        // ---- Toxic Conduits Giant Zombie (2_8_2_1) ----

        public async Task CheckToxicConduitsGiant(Player runner, (int X, int Y) lastDeathPos, byte level)
        {
            if (giantSpawned || runner.Instance.HasState(Quests.InstanceFlag("ToxicConduits-GiantSpawned")))
                return;
            bool anyRemaining = runner.Area.Monsters.Values.Any(m => m.Variety?.Id == LingeringAberration && Alive(m));
            if (anyRemaining) return;
            if (runner.Area.Monsters.Values.Any(m => m.Variety?.Id == ToweringAberration))
            {
                giantSpawned = true;
                return;
            }
            giantSpawned = true;
            runner.Instance.SetState(Quests.InstanceFlag("ToxicConduits-GiantSpawned"));
            if (Game.Monsters.Find(ToweringAberration) is { Supported: true, Id: ToweringAberration } giantVar)
            {
                var spot = WalkableNear(runner, lastDeathPos);
                uint gid = await Game.SpawnMonster(runner, giantVar, level, MonsterRarity.Unique, spot.X, spot.Y,
                    instanceOwned: true, owned: (_, m) => { m.Aggro = true; m.NoRewards = false; },
                    ownedCurrent: () => !stopped);
                await SpawnTimedEffect(runner, effects, spot, TituciusSlamArt, Game.AreaTime(runner) + 1.4, scale: 1.35f);
                Console.WriteLine($"[gateway] Toxic Conduits: all 5 Lingering Aberrations defeated -> Towering Aberration 0x{gid:x} spawned");
            }
        }

        async Task StepToxicConduits(Player runner, double now)
        {
            if (!giantSpawned)
            {
                var aberrations = runner.Area.Monsters.Values.Where(m => m.Variety?.Id == LingeringAberration).ToArray();
                if (aberrations.Length > 0 && aberrations.All(m => !Alive(m)))
                {
                    var last = aberrations[0];
                    await CheckToxicConduitsGiant(runner, last.Walk.Position(now), last.Level);
                }
                return;
            }

            // QuakeSlamSewerZombieBoss[5485] slam cadence for Towering Aberration
            var gEntry = runner.Area.Monsters.FirstOrDefault(p => p.Value.Hostile && p.Value.Variety?.Id == ToweringAberration);
            if (gEntry.Value is not { } giant || !Alive(giant)) return;
            var pos = giant.Walk.Position(now);
            var target = NearestLivingTarget(runner, pos, now, maxRange: 95, awakeId: gEntry.Key);
            if (target is null) return;
            if (nextSpecialAt == 0) nextSpecialAt = now + 4.5;
            if (now >= nextSpecialAt && Distance(pos, target.Walk.Position(now)) <= 30)
            {
                nextSpecialAt = now + 7.5;
                var aim = target.Walk.Position(now);
                hits.Add(new(now + 0.7, gEntry.Key, giant, aim, 15, PhysicalAttack(giant, 1.35, 15), null, TituciusSlamArt, 1.3f));
                hits.Add(new(now + 1.7, gEntry.Key, giant, aim, 19, PhysicalAttack(giant, 1.25, 19), null, TituciusImpactArt, 1.35f));
            }
        }

        // ---- Defiled Proclamation (2_6_9) ----

        async Task StepProclamation(Player runner, double now)
        {
            var entry = runner.Area.Monsters.FirstOrDefault(p => p.Value.Hostile && p.Value.Variety?.Id == DefiledProclamation);
            if (entry.Value is not { } boss || !Alive(boss)) return;
            var pos = boss.Walk.Position(now);
            var target = NearestLivingTarget(runner, pos, now, maxRange: 100, awakeId: entry.Key);
            if (target is null) return;
            if (nextSpecialAt == 0) nextSpecialAt = now + 4.0;

            // Triggered multi-slams (RockGolemSlamTriggered1..6 [138..143])
            if (now >= nextSpecialAt && Distance(pos, target.Walk.Position(now)) <= 45)
            {
                nextSpecialAt = now + 7.0;
                var aim = target.Walk.Position(now);
                double angle = Math.Atan2(aim.Y - pos.Y, aim.X - pos.X);
                var atk = PhysicalAttack(boss, 1.15, 12);
                for (int s = 1; s <= 4; s++)
                {
                    var spot = WalkableNear(runner, (
                        (int)Math.Round(pos.X + Math.Cos(angle) * (s * 10)),
                        (int)Math.Round(pos.Y + Math.Sin(angle) * (s * 10))));
                    hits.Add(new(now + 0.45 + s * 0.25, entry.Key, boss, spot, 11.5, atk, null, TituciusSlamArt, 1.15f));
                }
            }
        }

        // ---- Brinecrack (2_6_13) ----

        async Task StepBrinecrack(Player runner, double now)
        {
            var entry = runner.Area.Monsters.FirstOrDefault(p => p.Value.Hostile && p.Value.Variety?.Id == Brinecrack);
            if (entry.Value is not { } boss || !Alive(boss)) return;
            var pos = boss.Walk.Position(now);
            var target = NearestLivingTarget(runner, pos, now, maxRange: 100, awakeId: entry.Key);
            if (target is null) return;
            if (nextSpecialAt == 0) { nextSpecialAt = now + 4.5; nextSecondaryAt = now + 7.5; }
            var aim = target.Walk.Position(now);

            // NessaCrabWhirlingBlades[354]
            if (now >= nextSpecialAt && Distance(pos, aim) is >= 10 and <= 48)
            {
                nextSpecialAt = now + 7.0;
                var dest = WalkableNear(runner, aim);
                boss.Walk.Teleport(dest.X, dest.Y, now);
                await Output.SendWorldRecord(runner, entry.Key, InstanceProtocol.Teleport(entry.Key, dest.X, dest.Y, worldZ: InstanceProtocol.FollowTerrainZ), "[Brinecrack] Whirling Blades");
                await SpawnTimedEffect(runner, effects, dest, CrabLeapArt, now + 1.0, scale: 1.1f);
                hits.Add(new(now + 0.45, entry.Key, boss, dest, 12,
                    HybridAttack(boss, DamageType.Cold, 0.85, 0.55, 12), null));
            }
            // NessaCrabTriggeredEarthquake[5494]
            else if (now >= nextSecondaryAt && Distance(pos, aim) <= 32)
            {
                nextSecondaryAt = now + 8.5;
                hits.Add(new(now + 0.55, entry.Key, boss, aim, 13, PhysicalAttack(boss, 1.05, 13), null, TituciusSlamArt, 1.1f));
                hits.Add(new(now + 1.65, entry.Key, boss, aim, 18,
                    HybridAttack(boss, DamageType.Cold, 0.85, 0.75, 18), null, TituciusImpactArt, 1.25f));
            }
        }

        // ---- Nightbringer Lucius (2_8_6) ----

        async Task StepLucius(Player runner, double now)
        {
            var entry = runner.Area.Monsters.FirstOrDefault(p => p.Value.Hostile && p.Value.Variety?.Id == NightbringerLucius);
            if (entry.Value is not { } boss || !Alive(boss)) return;
            var pos = boss.Walk.Position(now);
            var target = NearestLivingTarget(runner, pos, now, maxRange: 110, awakeId: entry.Key);
            if (target is null) return;
            if (nextSpecialAt == 0) { nextSpecialAt = now + 4.5; nextSecondaryAt = now + 8.0; }
            var aim = target.Walk.Position(now);

            // Sweeping Ion Cannon beam
            if (now >= nextSpecialAt && Distance(pos, aim) <= 65)
            {
                nextSpecialAt = now + 8.0;
                double angle = Math.Atan2(aim.Y - pos.Y, aim.X - pos.X);
                await SpawnTimedEffect(runner, effects, aim, IonCannonArt, now + 1.5, scale: 1.2f);
                await HitBeamLine(runner, entry.Key, boss, pos, angle, 56, 6.0,
                    HybridAttack(boss, DamageType.Cold, 0.35, 0.9, 56, spell: true), () => !stopped && Alive(boss));
            }
            // AxisShieldCharge[234] + Ice Crash burst
            else if (now >= nextSecondaryAt && Distance(pos, aim) is >= 12 and <= 52)
            {
                nextSecondaryAt = now + 9.0;
                var dest = WalkableNear(runner, aim);
                boss.Walk.Teleport(dest.X, dest.Y, now);
                await Output.SendWorldRecord(runner, entry.Key, InstanceProtocol.Teleport(entry.Key, dest.X, dest.Y, worldZ: InstanceProtocol.FollowTerrainZ), "[Lucius] Shield Charge");
                var chargeStats = Game.NativeMonsterSkillStats(Game.SkillsFor(runner), 234, boss.Level);
                var charge = HybridAttack(boss, DamageType.Cold, 0.75, 0.8, 14) with
                {
                    StunThresholdReductionPct = MonsterSkills.ChargeStunReduction(chargeStats, pos, dest),
                    CannotStun = (chargeStats?.GetValueOrDefault(Stat.ShieldChargeRemoveStunAndKnockback) ?? 0) != 0,
                };
                hits.Add(new(now + 0.55, entry.Key, boss, dest, 14, charge, null, IonCannonArt, 1.15f));
            }
        }

        // ---- Regulus, Sun's Herald (2_8_11) ----

        async Task StepRegulus(Player runner, double now)
        {
            var entry = runner.Area.Monsters.FirstOrDefault(p => p.Value.Hostile && p.Value.Variety?.Id == Regulus);
            if (entry.Value is not { } boss || !Alive(boss))
            {
                if (magma.Count > 0)
                {
                    magma.Clear();
                    foreach (var p in ActivePlayers(runner))
                        if (encounter.TryExposure(p, out var e)) e.Last = double.NaN;
                }
                return;
            }
            var pos = boss.Walk.Position(now);
            var target = NearestLivingTarget(runner, pos, now, maxRange: 110, awakeId: entry.Key);
            if (target is null)
            {
                foreach (var p in ActivePlayers(runner))
                    if (encounter.TryExposure(p, out var e)) e.Last = double.NaN;
                return;
            }
            if (nextSpecialAt == 0) { nextSpecialAt = now + 4.5; nextSecondaryAt = now + 8.0; }
            var aim = target.Walk.Position(now);

            // AxisBossSummonMagmaDaemon[4218] magma bursts + lava pools
            if (now >= nextSpecialAt)
            {
                nextSpecialAt = now + 8.5;
                var rng = Rng;
                var atk = ElementalSpellAttack(boss, DamageType.Fire, 1.1, 10.5);
                for (int i = 0; i < 3; i++)
                {
                    var drop = RingSpot(runner, aim, rng.NextDouble() * Math.Tau, i == 0 ? 0 : 7 + i * 3);
                    hits.Add(new(now + 1.0 + i * 0.25, entry.Key, boss, drop, 10.5, atk, null, MagmaImpactArt, 1.1f));
                    await SpawnTimedEffect(runner, effects, drop, MagmaPoolArt, now + 7.0, scale: 1.0f);
                    magma.Add(new(drop, now + 7.0, 9.0));
                }
            }
            // AxisLeapSlam[814]
            else if (now >= nextSecondaryAt && Distance(pos, aim) is >= 12 and <= 50)
            {
                nextSecondaryAt = now + 9.0;
                var dest = WalkableNear(runner, aim);
                boss.Walk.Teleport(dest.X, dest.Y, now);
                await Output.SendWorldRecord(runner, entry.Key, InstanceProtocol.Teleport(entry.Key, dest.X, dest.Y, worldZ: InstanceProtocol.FollowTerrainZ), "[Regulus] Leap Slam");
                hits.Add(new(now + 0.6, entry.Key, boss, dest, 14,
                    HybridAttack(boss, DamageType.Fire, 0.85, 0.75, 14), null, MagmaImpactArt, 1.2f));
            }

            if (magma.Count > 0)
            {
                var (min, max) = Game.Monsters.BaseDamage(boss.Variety!, boss.Level) ?? (28, 38);
                double burnDps = (min + max) * 0.42;
                foreach (var p in ActivePlayers(runner).Where(p => p.PlayerLife > 0 && !p.Paused && !Formulas.InGracePeriod(p)))
                {
                    var exp = encounter.ExposureFor(p);
                    await ArenaHazards.Ground(p, exp, now, (at, _) =>
                        magma.Any(m => Distance(at, m.At) <= m.Radius)
                            ? DamagePacket.Of(DamageType.Fire, burnDps, burnDps)
                            : DamagePacket.Empty,
                        () => !stopped && Alive(boss));
                }
            }
        }
    }
}
