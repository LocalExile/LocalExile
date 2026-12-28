using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Act9To10Encounters;
using static CampaignBossHelpers;
using static Program;

/// <summary>
/// Act 9 — The Rotting Core (<c>2_9_10_2</c>) dedicated controllers for the three Organ Souls (cooperating with
/// <see cref="DepravedTrinity"/> for portals and <c>UnholyTrio</c>):
/// <list type="bullet">
/// <item><b>Doedre, Darksoul (<c>DoedreSoul[6159]</c>)</b>: Rotating Vulnerability (<c>2981</c>), Temporal Chains
/// (<c>2982</c>), and Enfeeble (<c>2983</c>) stone pillars, telegraphed <c>DoedreScreech[8696]</c> chaos burst,
/// <c>DoedreFormWarp[6449]</c>, and <c>DoedreZombieMinionEmergeUnholy[1265]</c> zombie summons (<c>NoRewards = true</c>).</item>
/// <item><b>Maligaro, The Broken (<c>MaligaroSoul[6175]</c>)</b>: <c>MaligaroSummonClones[6683]</c> spawning
/// <c>MaligaroSoulClone1..3</c> (<c>NoRewards = true</c>), <c>MaligaroTeleportSlam[6412]</c>, and Bladefall /
/// Blade Vortex cascade (<c>UnholyTrioTriggerCascade2Maligaro[8481]</c>).</item>
/// <item><b>Shavronne, Unbound (<c>ShavronneSoul[6169]</c>)</b>: Roaming <c>ShavronneTornadoDaemon</c> lightning
/// tornado, <c>ShavronneTeleportUnholyTrio[5068]</c>, <c>ShavronneGhostBrutusSlam[8514]</c> telegraph, and
/// <c>ShavronneStormBurst[6583]</c> / <c>ShavronneBallLightning[8515]</c>.</item>
/// </list>
/// </summary>
internal sealed class RottingCoreSoulsEncounter : IEncounter
{
    public const string Area = "2_9_10_2";
    public const string DoedreSoul = "Metadata/Monsters/Doedre/DoedreSoul";                  // [6159]
    public const string MaligaroSoul = "Metadata/Monsters/Maligaro/MaligaroSoul";            // [6175]
    public const string ShavronneSoul = "Metadata/Monsters/Shavronne/ShavronneSoul";         // [6169]

    public const string DoedreZombie = "Metadata/Monsters/ZombieDismember/DoedreZombieMinionEmergeUnholy"; // [1265]
    public static readonly string[] MaligaroClones =
    [
        "Metadata/Monsters/Maligaro/MaligaroSoulClone1",  // [6181]
        "Metadata/Monsters/Maligaro/MaligaroSoulClone2_", // [6183]
        "Metadata/Monsters/Maligaro/MaligaroSoulClone3",  // [6185]
    ];

    // Verified GrantedEffects rows in client.db:
    const int DoedreWand = 6439;             // WandStrikeTrio
    const int DoedreWarp = 6449;             // DoedreFormWarp
    const int DoedrePillarVuln = 2981;       // TriggerDoedreStonePillarVulnerability
    const int DoedrePillarTemp = 2982;       // TriggerDoedreStonePillarTemporalChains
    const int DoedrePillarEnfeeble = 2983;   // TriggerDoedreStonePillarEnfeeble
    static readonly int[] DoedrePillarVarieties = [6239, 6241, 6243];
    static readonly MonsterModSet DoedrePillarMods = new([], [], new MonsterModEffects(new Dictionary<uint, int>
    {
        [Stat.ImmuneToCurses] = 1,
        [Stat.CannotBeKnockedBack] = 1,
    }));
    const int DoedreScreech = 8696;          // DoedreScreech
    const int DoedreZombies = 4965;          // DoedreUnholySummonZombiesHandCast
    static readonly int[] DoedreEffects =
        [DoedreWand, DoedreWarp, DoedrePillarVuln, DoedrePillarTemp, DoedrePillarEnfeeble, DoedreScreech, DoedreZombies];

    const int MaligaroMelee = 406;
    const int MaligaroCombo = 6417;          // MaligaroSoulComboAttack
    // Seconds from the cascade order to the client's clip contact (barrage_01, cast time 1 s) at base action speed:
    // 0.48 to 0.78 over eight traced casts, median 0.6. The clip runs on the scaled animation clock; the client places
    // the spikes after the contact, the first at one interval, and the interval stays in milliseconds.
    const double MaligaroCascadeContact = 0.6;
    internal const int MaligaroBladefall = 1488;     // MaligaroBladefallFirestorm1
    internal const int MaligaroBladefallClone = 1489; // MaligaroBladefallFirestorm1Clone
    internal const int MaligaroCascade = 8481; // UnholyTrioTriggerCascade2Maligaro
    const int MaligaroBoomerang = 6772;      // MaligaroBoomerangProjectile
    const int MaligaroTeleSlam = 6412;       // MaligaroTeleportSlam
    const int MaligaroClonesSkill = 6683;    // MaligaroSummonClones
    static readonly int[] MaligaroEffects =
        [MaligaroMelee, MaligaroCombo, MaligaroBladefall, MaligaroCascade, MaligaroBoomerang, MaligaroTeleSlam, MaligaroClonesSkill];

    const int ShavTeleport = 5068;           // ShavronneTeleportUnholyTrio
    const int ShavMinions = 4963;            // ShavronneSummonLightningMinions
    const int ShavBrutusSlam = 8514;         // ShavronneGhostBrutusSlam
    const int ShavStormBurst = 6583;         // ShavronneStormBurst
    const int ShavBallLightning = 8515;      // ShavronneBallLightning
    const int ShavronneTornadoEffect = 8446;   // ShavronneTornado
    const int ShavMelee = 406;               // Melee (bound onto the actor; not in ShavronneSoul's base list)
    static readonly int[] ShavronneEffects =
        [ShavTeleport, ShavMinions, ShavBrutusSlam, ShavStormBurst, ShavBallLightning, ShavMelee];

    static readonly (ushort Row, uint StatId, int PerStack)[] PillarDebuffs =
    [
        (908, Stat.BaseDamageTakenPlusPct, 6),
        (910, Stat.ActionSpeedMinusPct, 5),
        (909, Stat.DoedreAuraDamagePlusPctFinal, -5),
    ];
    const ushort PillarStackLimit = 5;
    // shortcut: the 7877 pillar action's 4s cooldown sets the cadence pending a live timing trace.
    const double PillarStackSeconds = 4;

    // Verified .ao visual paths in game-files.zip:
    const string DoedreScreechArt = "Metadata/Effects/Spells/monsters_effects/act9/the_trio/doedre/epic_screech/full_screech.ao";
    const string PillarVulnArt = "Metadata/Effects/Spells/monsters_effects/act9/the_trio/doedre/stone_pillar/curse_aura/vulnerability.ao";
    const string PillarTempArt = "Metadata/Effects/Spells/monsters_effects/act9/the_trio/doedre/stone_pillar/curse_aura/temporal_chains.ao";
    const string PillarEnfeebleArt = "Metadata/Effects/Spells/monsters_effects/act9/the_trio/doedre/stone_pillar/curse_aura/enfeeble.ao";

    const string MaligaroTrailArt = "Metadata/Effects/Spells/monsters_effects/act9/the_trio/maligarospectral/maligarotrail.ao";
    const string MaligaroBladePoofArt = "Metadata/Effects/Spells/monsters_effects/act9/the_trio/maligaro/blade_blossom/poof.ao";
    const string MaligaroVortexArt = "Metadata/Effects/Spells/monsters_effects/act9/the_trio/maligaro/blade_vortex/blade_vortex.ao";

    const string ShavTornadoArt = "Metadata/Effects/Spells/monsters_effects/act9/the_trio/shavronne/living_storms/lightning_cyclone.ao";
    internal const string ShavBrutusPrepArt = "Metadata/Effects/Spells/monsters_effects/act9/the_trio/shavronne/brutus_slam/brutus_slam.ao";
    internal const string ShavBrutusBigArt = "Metadata/Effects/Spells/monsters_effects/act9/the_trio/shavronne/brutus_slam/bruteslam_big.ao";
    const string ShavStormBurstArt = "Metadata/Effects/Spells/monsters_effects/act9/the_trio/shavronne/storm_burst/projectile_explode.ao";
    const string ShavBallChargeArt = "Metadata/Effects/Spells/monsters_effects/act9/the_trio/shavronne/ultimate_ball_lightning/chargeup.ao";
    const string ShavLightningBoltArt = "Metadata/Effects/Spells/monsters_effects/act9/the_trio/shavronne/ultimate_ball_lightning/lightning_bolt.ao";

    // Per-instance state: the host owns one encounter object for the area instance.
    readonly EncounterContext context;
    SoulsState? state;

    public RottingCoreSoulsEncounter(EncounterContext context) => this.context = context;

    EncounterOutput Output => context.Output;
    EncounterMath Formulas => context.Formulas;
    BossCombat Combat => context.Combat;
    EncounterRng Rng => context.Rng;

    public Task Bind(Player viewer) => Task.CompletedTask;

    public async Task Step(Player runner, double now)
    {
        if (!Current(runner)) return;
        state ??= HasBoss(runner) ? new SoulsState(this, runner) : null;
        if (state is null) return;
        await state.Step(runner, now);
    }

    public async Task Leaving(Player player)
    {
        if (player.Layout.Id != Area) return;
        if (state is not null) await state.ReleasePlayerDebuffs(player);
    }

    public void Stop()
    {
        state?.StopAndClear();
        state = null;
    }

    static bool Current(Player player) =>
        player.Layout.Id == Area && Game.CurrentGameWork && player.Connection.PlayerSent
        && !player.Closed && !player.LeavingArea && !player.Paused;

    static bool HasBoss(Player player) =>
        player.Area.Monsters.Values.Any(m => m.Variety?.Id is DoedreSoul or MaligaroSoul or ShavronneSoul);

    sealed record DelayedHit(double At, uint SourceId, SpawnedMonster Source, MonsterAttack Attack,
        (int X, int Y) Spot, double Radius, string? BurstAo)
    {
        // Circles that land together and hit a player once between them (one step of every cascade arm).
        public (int X, int Y)[] Spots { get; init; } = [Spot];
        public double MinionFactor { get; init; } = 1;
    }

    sealed class SoulsState
    {
        readonly RottingCoreSoulsEncounter encounter;
        EncounterOutput Output => encounter.Output;
        EncounterMath Formulas => encounter.Formulas;
        BossCombat Combat => encounter.Combat;
        EncounterRng Rng => encounter.Rng;
        readonly List<TimedEffect> effects = [];
        readonly List<DelayedHit> hits = [];
        // The client starts the cascade at its clip's contact, so a cast cancelled before it places no spikes.
        (double At, int Generation, DelayedHit[] Spikes)? maligaroCascade;
        // His next action would cancel that cast, so it waits out the clip's cast time; a stun or stagger ends both.
        (double Until, int Generation) maligaroCasting;
        readonly HashSet<uint> boundBosses = [];
        readonly HashSet<uint> doedreAdds = [];
        readonly HashSet<uint> maligaroClones = [];
        readonly Dictionary<Player, (ushort Stacks, double Next)> cursedPlayers = [];
        readonly object curseHolder = new();

        // Cached organ room placements (loaded ONCE per instance).
        readonly (int X, int Y)?[] pillarSpots = new (int X, int Y)?[3];
        readonly List<(int X, int Y)> shavTeleportSpots = [];

        // Doedre state
        bool doedreInit, doedreCleaned;
        int activePillar = -1;
        uint pillarId, pillarEffectId;
        (int X, int Y) activePillarPos;
        double pillarUntil;
        double nextPillarSwitch, nextScreech, nextZombies, nextDoedreWarp, nextCurseCheck;

        // Maligaro state
        bool maligaroInit, maligaroCleaned;
        double nextClones, nextTeleSlam, nextCascade, vortexUntil, nextVortexPulse;
        (int X, int Y) vortexOrigin;

        // Shavronne state
        bool shavInit, shavCleaned;
        double nextShavTeleport, nextBrutusSlam, nextStormBurst, nextBallLightning, nextTornadoTick;
        double tornadoX, tornadoY;
        bool tornadoActive;
        double nextTornadoVisual;

        bool stopped;

        public SoulsState(RottingCoreSoulsEncounter encounter, Player owner)
        {
            this.encounter = encounter;
            var placed = AreaPlacements(owner);
            pillarSpots[0] = placed.Of("Metadata/Monsters/Doedre/DoedreStonePillarSpawnerVulnerability").FirstOrDefault() is { } p0 ? (p0.X, p0.Y) : null;
            pillarSpots[1] = placed.Of("Metadata/Monsters/Doedre/DoedreStonePillarSpawnerTemporalChains").FirstOrDefault() is { } p1 ? (p1.X, p1.Y) : null;
            pillarSpots[2] = placed.Of("Metadata/Monsters/Doedre/DoedreStonePillarSpawnerEnfeeble").FirstOrDefault() is { } p2 ? (p2.X, p2.Y) : null;
            shavTeleportSpots = [.. placed.Of("Metadata/MiscellaneousObjects/TeleportMarker").Select(p => (p.X, p.Y))];
        }

        public void StopAndClear()
        {
            stopped = true;
            foreach (var p in cursedPlayers.Keys.ToArray())
                _ = Combat.ReleasePlayerDebuff(p, curseHolder);
            cursedPlayers.Clear();
        }

        public async Task ReleasePlayerDebuffs(Player p)
        {
            cursedPlayers.Remove(p);
            await Combat.ReleasePlayerDebuff(p, curseHolder);
        }

        public async Task Step(Player runner, double now)
        {
            if (stopped || !Game.CurrentGameWork || runner.Paused) return;
            await ExpireEffects(runner, effects, now);
            await StepHits(runner, now);

            await StepDoedre(runner, now);
            await StepMaligaro(runner, now);
            await StepShavronne(runner, now);
        }

        // ---- 1. Doedre, Darksoul ----

        async Task EndDoedrePillar(Player runner, bool expired)
        {
            uint id = pillarId;
            pillarId = 0;
            if (id != 0)
            {
                bool expiredAlive = false;
                if (expired)
                {
                    using (Game.ProjectileMutation(runner))
                        if (runner.Area.Monsters.GetValueOrDefault(id) is { Dead: false, Life: > 0 } pillar)
                        {
                            pillar.Life = 0;
                            pillar.Dead = true;
                            Game.StopCorpseBlocking(runner, id, pillar);
                            expiredAlive = true;
                        }
                }
                if (expiredAlive)
                    await Game.SendWorldRecord(runner, id, InstanceProtocol.LifeUpdate(id, 0), "Doedre monolith expires");
                await RetireMonsters(runner, [id]);
            }
            if (pillarEffectId != 0 && effects.RemoveAll(effect => effect.Id == pillarEffectId) > 0)
                await Game.SendWorldRemoval(runner, pillarEffectId, null);
            pillarEffectId = 0;
            foreach (var p in cursedPlayers.Keys.ToArray())
                await Combat.ReleasePlayerDebuff(p, curseHolder);
            cursedPlayers.Clear();
        }

        async Task StepDoedre(Player runner, double now)
        {
            var entry = runner.Area.Monsters.FirstOrDefault(p => p.Value.Variety?.Id == DoedreSoul);
            if (entry.Value is not { } boss || !Alive(boss))
            {
                // The body may have left the area already: the instance says whether the soul died.
                if (!doedreCleaned && (entry.Value is not null || DepravedTrinity.Died(runner, DoedreSoul)))
                {
                    doedreCleaned = true;
                    activePillar = -1;
                    await EndDoedrePillar(runner, false);
                    await RetireMonsters(runner, doedreAdds);
                    doedreAdds.Clear();
                }
                return;
            }
            uint bossId = entry.Key;

            if (pillarId != 0 && (now >= pillarUntil || !Alive(runner.Area.Monsters.GetValueOrDefault(pillarId))))
                await EndDoedrePillar(runner, now >= pillarUntil);

            if (pillarId != 0 && now >= nextCurseCheck)
            {
                nextCurseCheck = now + 0.35;
                var (row, stat, perStack) = PillarDebuffs[activePillar];
                foreach (var p in ActivePlayers(runner))
                {
                    bool inAura = p.PlayerLife > 0 && !p.Paused && !Formulas.InGracePeriod(p)
                        && Distance(p.Walk.Position(now), activePillarPos) <= 42;
                    if (!inAura)
                    {
                        if (cursedPlayers.Remove(p)) await Combat.ReleasePlayerDebuff(p, curseHolder);
                        continue;
                    }
                    var (stacks, next) = cursedPlayers.GetValueOrDefault(p);
                    if (stacks >= PillarStackLimit || now < next) continue;
                    stacks++;
                    System.Diagnostics.Debug.Assert(stacks is >= 1 and <= PillarStackLimit);
                    cursedPlayers[p] = (stacks, now + PillarStackSeconds);
                    await Game.HoldStackedPlayerDebuff(p, curseHolder, row, pillarId,
                        new Dictionary<uint, int> { [stat] = stacks * perStack }, stacks);
                }
            }

            await EnsureNativeSkills(runner, bossId, boss, DoedreEffects, boundBosses);
            await EnsureBossBar(runner, bossId, boss);
            if (!doedreInit)
            {
                doedreInit = true;
                nextPillarSwitch = now + 2.0;
                nextScreech = now + 7.5;
                nextZombies = now + 6.0;
                nextDoedreWarp = now + 10.0;
            }

            var pos = boss.Walk.Position(now);
            var target = NearestLivingTarget(runner, pos, now, maxRange: 115, awakeId: bossId);
            if (target is null) return;

            boss.Target = target;
            boss.Aggro = true;
            boss.EntranceGrace = false;

            if (now < boss.BusyUntil || now < boss.FlinchUntil || Formulas.ActionFactor(boss, now) == 0) return;

            var aim = target.Walk.Position(now);

            // Rotate Vulnerability / Temporal Chains / Enfeeble stone pillars.
            if (now >= nextPillarSwitch)
            {
                if (pillarId != 0) await EndDoedrePillar(runner, true);
                nextPillarSwitch = now + 12.5;
                activePillar = (activePillar + 1) % 3;
                int pillarEffect = activePillar == 0 ? DoedrePillarVuln : activePillar == 1 ? DoedrePillarTemp : DoedrePillarEnfeeble;
                string pillarArt = activePillar == 0 ? PillarVulnArt : activePillar == 1 ? PillarTempArt : PillarEnfeebleArt;
                activePillarPos = WalkableNear(runner,
                    pillarSpots[activePillar] ?? RingSpot(runner, pos, activePillar * (Math.Tau / 3.0), 16));
                if (await CastAction(runner, bossId, boss, DoedreEffects, pillarEffect, activePillarPos, now,
                        DamageType.Chaos, 0.7, 16, "DoedreSoul") is not null
                    && Game.Monsters.Find(DoedrePillarVarieties[activePillar].ToString()) is { Supported: true } variety)
                {
                    variety = variety with { LifeData = variety.LifeData with { CorpseUsable = false } };
                    pillarId = await Game.SpawnMonster(runner, variety, boss.Level, MonsterRarity.Normal,
                        activePillarPos.X, activePillarPos.Y, scripted: true, instanceOwned: true,
                        extraMods: DoedrePillarMods, owned: (_, pillar) => pillar.NoRewards = true,
                        ownedCurrent: () => !stopped && !doedreCleaned && Alive(boss));
                    if (pillarId != 0)
                    {
                        pillarUntil = now + 12.5;
                        pillarEffectId = await SpawnTimedEffect(runner, effects, activePillarPos, pillarArt, pillarUntil, scale: 1.4f);
                    }
                }
                return;
            }

            // DoedreScreech[8696]: telegraphed expanding chaos/phys burst.
            if (now >= nextScreech)
            {
                nextScreech = now + 11.0;
                // The native action reads the target's height when creating the caster-centred screech.
                if (await CastAction(runner, bossId, boss, DoedreEffects, DoedreScreech, pos, now, DamageType.Chaos, 1.5, 28,
                    "DoedreSoul", forceSpell: true, targetObjectId: bossId) is { } screech)
                {
                    await SpawnTimedEffect(runner, effects, pos, DoedreScreechArt, now + 2.2, scale: 1.4f);
                    hits.Add(new(now + 1.4, bossId, boss, screech.Attack, pos, 26, null));
                    return;
                }
            }

            // Summon Doedre's Loyal zombies (NoRewards = true, SummonerId = bossId).
            if (now >= nextZombies)
            {
                nextZombies = now + 11.5;
                int living = doedreAdds.Count(aid => runner.Area.Monsters.TryGetValue(aid, out var m) && Alive(m));
                if (living < 5)
                {
                    await CastAction(runner, bossId, boss, DoedreEffects, DoedreZombies, aim, now, DamageType.Chaos, 0.5, 10, "DoedreSoul");
                    var rng = Rng;
                    for (int i = 0; i < 3 && living + i < 5; i++)
                    {
                        var zSpot = RingSpot(runner, aim, rng.NextDouble() * Math.Tau, 14);
                        await SpawnAdd(runner, DoedreZombie, boss.Level, zSpot, bossId, doedreAdds, ownedCurrent: () => !stopped && !doedreCleaned);
                    }
                    return;
                }
            }

            if (now >= nextDoedreWarp && Distance(pos, aim) < 18)
            {
                nextDoedreWarp = now + 12.0;
                var warpTo = RingSpot(runner, aim, Rng.NextDouble() * Math.Tau, 24);
                await CastAction(runner, bossId, boss, DoedreEffects, DoedreWarp, warpTo, now, DamageType.Chaos, 0.9, 12, "DoedreSoul");
                await TeleportBoss(runner, bossId, boss, warpTo, now);
                return;
            }

            if (Distance(pos, aim) <= 44)
            {
                if (await CastAction(runner, bossId, boss, DoedreEffects, DoedreWand, aim, now, DamageType.Chaos, 1.0, 12, "DoedreSoul", forceSpell: true) is { } wand)
                    hits.Add(new(now + 0.55, bossId, boss, wand.Attack, aim, 9, null));
            }
            else
            {
                await Chase(runner, bossId, boss, aim, now, "DoedreSoul");
            }
        }

        // ---- 2. Maligaro, The Broken ----

        async Task StepMaligaro(Player runner, double now)
        {
            var entry = runner.Area.Monsters.FirstOrDefault(p => p.Value.Variety?.Id == MaligaroSoul);
            if (entry.Value is not { } boss || !Alive(boss))
            {
                // The body may have left the area already: the instance says whether the soul died.
                if (!maligaroCleaned && (entry.Value is not null || DepravedTrinity.Died(runner, MaligaroSoul)))
                {
                    maligaroCleaned = true;
                    vortexUntil = 0;
                    await RetireMonsters(runner, maligaroClones);
                    maligaroClones.Clear();
                }
                return;
            }
            uint bossId = entry.Key;

            await EnsureNativeSkills(runner, bossId, boss, MaligaroEffects, boundBosses);
            SyncSavedPhases(runner.Instance, boss, "MaligaroSoul", [66, 33]);
            var phases = boss.LifePhases!;
            var pos = boss.Walk.Position(now);
            await EnsureBossBar(runner, bossId, boss);
            if (!maligaroInit)
            {
                maligaroInit = true;
                nextClones = now + 7.5;
                nextTeleSlam = now + 5.0;
                nextCascade = now + 3.5;
            }

            // Orbiting Blade Vortex pulses following MaligaroCascade[8481].
            if (now < vortexUntil && now >= nextVortexPulse)
            {
                nextVortexPulse = now + 0.65;
                vortexOrigin = boss.Walk.Position(now);
                var bvAtk = BuildAttack(runner, boss, MaligaroEffects, MaligaroCascade, DamageType.Physical, 0.75, 16, forceSpell: true);
                await HitCircle(runner, bossId, boss, bvAtk, vortexOrigin, 16, () => !stopped && Alive(boss));
            }

            bool casting = now < maligaroCasting.Until && boss.ActionGeneration == maligaroCasting.Generation;

            // Phase threshold clone summons at 66% / 33%.
            if (!casting && phases.Completed < 2 && phases.Begin(boss.Life, boss.MaxLife))
            {
                int idx = phases.Completed;
                await SummonMaligaroClones(runner, bossId, boss, pos, now);
                MarkPhaseCompleted(runner.Instance, "MaligaroSoul", idx);
                phases.Finish();
            }

            var target = NearestLivingTarget(runner, pos, now, maxRange: 115, awakeId: bossId);
            if (target is null) return;

            boss.Target = target;
            boss.Aggro = true;
            boss.EntranceGrace = false;

            double factor = Formulas.ActionFactor(boss, now);
            if (casting || now < boss.BusyUntil || now < boss.FlinchUntil || factor == 0) return;

            var aim = target.Walk.Position(now);
            double dist = Distance(pos, aim);

            if (now >= nextClones)
            {
                nextClones = now + 15.0;
                int living = maligaroClones.Count(cid => runner.Area.Monsters.TryGetValue(cid, out var m) && Alive(m));
                if (living < 3)
                {
                    await SummonMaligaroClones(runner, bossId, boss, pos, now);
                    return;
                }
            }

            // MaligaroTeleportSlam[6412]: blink behind target + heavy Phys/Chaos slam.
            if (now >= nextTeleSlam)
            {
                nextTeleSlam = now + 9.0;
                if (await CastAction(runner, bossId, boss, MaligaroEffects, MaligaroTeleSlam, aim, now, DamageType.Chaos, 1.5, 15, "MaligaroSoul", forceSpell: false) is { } slam)
                {
                    await SpawnTimedEffect(runner, effects, pos, MaligaroTrailArt, now + 1.2, scale: 1.15f);
                    var dest = RingSpot(runner, aim, Math.Atan2(aim.Y - pos.Y, aim.X - pos.X), 5);
                    await TeleportBoss(runner, bossId, boss, dest, now);
                    hits.Add(new(now + 1.0, bossId, boss, slam.Attack, aim, 15, MaligaroBladePoofArt));
                    return;
                }
            }

            // UnholyTrioTriggerCascade2Maligaro[8481]: Bladefall cascade + Blade Vortex.
            if (now >= nextCascade)
            {
                nextCascade = now + 7.0;
                ushort sequence = 0;
                if (await CastAction(runner, bossId, boss, MaligaroEffects, MaligaroCascade, aim, now,
                        DamageType.Physical, 1.2, 13, "MaligaroSoul", forceSpell: true, sequenced: s => sequence = s,
                        areaOwned: true) is { } cascade)
                {
                    var stats = DepravedTrinity.Stats(ActionActor(runner), MaligaroCascade, 1);
                    int spikes = Math.Clamp(stats.GetValueOrDefault(Stat.TriggerCascadeNumberOfSpikes), 0, 64);
                    // The client fires 1 + number_of_arms arms, as in the other trigger cascades.
                    int arms = 1 + Math.Clamp(stats.GetValueOrDefault(Stat.TriggerCascadeNumberOfArms), 0, 63);
                    double between = stats.GetValueOrDefault(Stat.TriggerCascadeAngleBetweenArms) * Math.PI / 180;
                    double interval = stats.GetValueOrDefault(Stat.TriggerCascadeMsBetweenSpikes) / 1000d;
                    // Every spike of every arm is the shared Bladefall Firestorm (1488).
                    var bladefall = BuildAttack(runner, boss, MaligaroEffects, MaligaroBladefall,
                        DamageType.Physical, 1.2, 10, forceSpell: true);
                    double minionFactor = Math.Max(0, 1 + ArenaHazards.Stat(runner, MaligaroBladefall, boss.Level,
                        global::Stat.MonsterPenaltyAgainstMinionsDamagePlusPctFinalVsPlayerMinions) / 100d);
                    // Timed at the speed the cast began with (above 0: a frozen caster starts nothing). The client
                    // plays on through a later freeze, so that neither cancels nor delays it.
                    double contact = now + MaligaroCascadeContact / factor;
                    var queued = new DelayedHit[spikes];
                    // One step is the spike at the same place on every arm. The first ones are close enough to the
                    // caster for their circles to overlap, so a step hits a player once.
                    for (int step = 0; step < spikes; step++)
                    {
                        // The client centres the spikes on the caster (trigger_cascade_target_variation 0, its
                        // origin function 0x141c636d0), on open ground or not.
                        var spots = new (int X, int Y)[arms];
                        for (int arm = 0; arm < arms; arm++)
                            spots[arm] = Game.SentinelNovaCell(stats, 1, step, bossId, sequence,
                                pos, pos, arm * between);
                        queued[step] = new(contact + (step + 1) * interval, bossId, boss, bladefall, spots[0], 10,
                            MaligaroBladePoofArt) { Spots = spots, MinionFactor = minionFactor };
                    }
                    maligaroCascade = (contact, cascade.Generation, queued);
                    double castSeconds = Game.SkillsFor(ActionActor(runner)).CastTimeMs(MaligaroCascade) / 1000d;
                    maligaroCasting = (now + castSeconds / factor, cascade.Generation);
                    vortexOrigin = pos;
                    vortexUntil = now + 4.5;
                    nextVortexPulse = now + 0.8;
                    await SpawnTimedEffect(runner, effects, pos, MaligaroVortexArt, vortexUntil, scale: 1.2f);
                    return;
                }
            }

            if (dist <= 16)
            {
                if (await CastAction(runner, bossId, boss, MaligaroEffects, MaligaroCombo, aim, now, DamageType.Physical, 1.15, 14, "MaligaroSoul", forceSpell: false) is { } combo)
                    hits.Add(new(now + 0.6, bossId, boss, combo.Attack, aim, 13, null));
            }
            else
            {
                await Chase(runner, bossId, boss, aim, now, "MaligaroSoul");
            }
        }

        async Task SummonMaligaroClones(Player runner, uint bossId, SpawnedMonster boss, (int X, int Y) center, double now)
        {
            await CastAction(runner, bossId, boss, MaligaroEffects, MaligaroClonesSkill, center, now, DamageType.Chaos, 0.8, 12, "MaligaroSoul");
            int living = maligaroClones.Count(cid => runner.Area.Monsters.TryGetValue(cid, out var m) && Alive(m));
            for (int i = 0; i < MaligaroClones.Length && living + i < 3; i++)
            {
                var spot = RingSpot(runner, center, i * (Math.Tau / 3.0), 15);
                await SpawnTimedEffect(runner, effects, spot, MaligaroTrailArt, now + 1.5, scale: 1.0f);
                await SpawnAdd(runner, MaligaroClones[i], boss.Level, spot, bossId, maligaroClones,
                    ownedCurrent: () => !stopped && !maligaroCleaned);
            }
        }

        // ---- 3. Shavronne, Unbound ----

        async Task StepShavronne(Player runner, double now)
        {
            var entry = runner.Area.Monsters.FirstOrDefault(p => p.Value.Variety?.Id == ShavronneSoul);
            if (entry.Value is not { } boss || !Alive(boss))
            {
                // The body may have left the area already: the instance says whether the soul died.
                if (!shavCleaned && (entry.Value is not null || DepravedTrinity.Died(runner, ShavronneSoul)))
                {
                    shavCleaned = true;
                    tornadoActive = false;
                }
                return;
            }
            uint bossId = entry.Key;

            await EnsureNativeSkills(runner, bossId, boss, ShavronneEffects, boundBosses);
            await EnsureBossBar(runner, bossId, boss);
            var pos = boss.Walk.Position(now);
            if (!shavInit)
            {
                shavInit = true;
                tornadoActive = true;
                tornadoX = pos.X;
                tornadoY = pos.Y;
                nextShavTeleport = now + 8.5;
                nextBrutusSlam = now + 6.5;
                nextStormBurst = now + 3.0;
                nextBallLightning = now + 10.5;
                nextTornadoTick = now + 1.0;
            }

            var target = NearestLivingTarget(runner, pos, now, maxRange: 115, awakeId: bossId);
            if (target is null) return;

            boss.Target = target;
            boss.Aggro = true;
            boss.EntranceGrace = false;

            // Roaming ShavronneTornadoDaemon lightning cyclone tracking players.
            if (tornadoActive && now >= nextTornadoTick)
            {
                nextTornadoTick = now + 0.5;
                var goal = target.Walk.Position(now);
                double dx = goal.X - tornadoX, dy = goal.Y - tornadoY;
                double d = Math.Sqrt(dx * dx + dy * dy);
                if (d > 2.0)
                {
                    double stepDist = Math.Min(d, TornadoSpeed(runner, ShavronneTornadoEffect, boss.Level) * 0.5);
                    tornadoX += dx / d * stepDist;
                    tornadoY += dy / d * stepDist;
                }
                var tSpot = WalkableNear(runner, ((int)Math.Round(tornadoX), (int)Math.Round(tornadoY)));
                if (now >= nextTornadoVisual)
                {
                    nextTornadoVisual = now + 1.3;
                    await SpawnTimedEffect(runner, effects, tSpot, ShavTornadoArt, now + 1.6, scale: 1.2f);
                }
                var tAtk = ElementalSpellAttack(boss, DamageType.Lightning, 0.7, radius: 10);
                await HitCircle(runner, bossId, boss, tAtk, tSpot, 10, () => !stopped && Alive(boss));
            }

            if (now < boss.BusyUntil || now < boss.FlinchUntil || Formulas.ActionFactor(boss, now) == 0) return;

            var aim = target.Walk.Position(now);

            // ShavronneGhostBrutusSlam[8514]: telegraphed spectral Brutus slam at target.
            if (now >= nextBrutusSlam)
            {
                nextBrutusSlam = now + 10.5;
                if (await CastAction(runner, bossId, boss, ShavronneEffects, ShavBrutusSlam, aim, now, DamageType.Lightning, 1.55, 16, "ShavronneSoul", forceSpell: true) is { } brutus)
                {
                    await SpawnTimedEffect(runner, effects, aim, ShavBrutusPrepArt, now + 1.55, scale: 1.3f);
                    hits.Add(new(now + 1.45, bossId, boss, brutus.Attack, aim, 16, ShavBrutusBigArt));
                    return;
                }
            }

            // ShavronneTeleportUnholyTrio[5068]: blink to an arena TeleportMarker.
            if (now >= nextShavTeleport)
            {
                nextShavTeleport = now + 9.5;
                var rng = Rng;
                var dest = shavTeleportSpots.Count > 0
                    ? shavTeleportSpots[rng.Next(shavTeleportSpots.Count)]
                    : RingSpot(runner, aim, rng.NextDouble() * Math.Tau, 24);
                if (await CastAction(runner, bossId, boss, ShavronneEffects, ShavTeleport, dest, now, DamageType.Lightning, 0.9, 12, "ShavronneSoul", forceSpell: true) is not null)
                {
                    await TeleportBoss(runner, bossId, boss, dest, now);
                    return;
                }
            }

            // ShavronneBallLightning[8515]: charged lightning ring burst.
            if (now >= nextBallLightning)
            {
                nextBallLightning = now + 11.5;
                if (await CastAction(runner, bossId, boss, ShavronneEffects, ShavBallLightning, aim, now, DamageType.Lightning, 1.35, 14, "ShavronneSoul", forceSpell: true) is { } ball)
                {
                    await SpawnTimedEffect(runner, effects, pos, ShavBallChargeArt, now + 1.6, scale: 1.25f);
                    double facing = Math.Atan2(aim.Y - pos.Y, aim.X - pos.X);
                    for (int i = 1; i <= 3; i++)
                    {
                        var orbAt = RingSpot(runner, pos, facing, i * 12);
                        hits.Add(new(now + 1.0 + i * 0.45, bossId, boss, ball.Attack, orbAt, 11, ShavLightningBoltArt));
                    }
                    return;
                }
            }

            // ShavronneStormBurst[6583]: delayed orb explosions toward target.
            if (now >= nextStormBurst)
            {
                nextStormBurst = now + 4.2;
                if (await CastAction(runner, bossId, boss, ShavronneEffects, ShavStormBurst, aim, now, DamageType.Lightning, 1.05, 11, "ShavronneSoul", forceSpell: true) is { } burst)
                {
                    var rng = Rng;
                    for (int i = 0; i < 3; i++)
                    {
                        var orb = i == 0 ? aim : RingSpot(runner, aim, rng.NextDouble() * Math.Tau, 10);
                        hits.Add(new(now + 0.7 + i * 0.3, bossId, boss, burst.Attack, orb, 10, ShavStormBurstArt));
                    }
                    return;
                }
            }

            // Basic melee/chase fallback so Shavronne never stands idle at close range between specials.
            double distance = Distance(pos, aim);
            if (distance <= 16)
            {
                if (await CastAction(runner, bossId, boss, ShavronneEffects, ShavMelee, aim, now,
                        DamageType.Physical, 1.0, 14, "ShavronneSoul", forceSpell: false) is { } melee)
                    hits.Add(new(now + melee.Attack.Seconds * 0.45, bossId, boss, melee.Attack, aim, 13, null));
            }
            else
            {
                await Chase(runner, bossId, boss, aim, now, "ShavronneSoul");
            }
        }

        async Task StepHits(Player runner, double now)
        {
            if (maligaroCascade is { } cast && now >= cast.At)
            {
                maligaroCascade = null;
                foreach (var h in cast.Spikes)
                    if (h.Source.ActionGeneration == cast.Generation)
                        hits.Add(h);
            }
            for (int i = hits.Count - 1; i >= 0; i--)
            {
                var h = hits[i];
                if (now < h.At) continue;
                hits.RemoveAt(i);
                if (!Alive(h.Source)) continue;
                if (h.BurstAo is { } ao)
                    foreach (var spot in h.Spots)
                        await SpawnTimedEffect(runner, effects, spot, ao, now + 1.3, scale: 1.2f);
                foreach (var p in ActivePlayers(runner))
                    await ArenaHazards.Hit(p, h.SourceId, h.Source, h.Attack,
                        at => WithinAny(h.Spots, at, h.Radius), () => !stopped && Alive(h.Source), h.MinionFactor);
            }
        }

        static bool WithinAny((int X, int Y)[] spots, (int X, int Y) at, double radius)
        {
            foreach (var spot in spots)
                if (Distance(at, spot) <= radius) return true;
            return false;
        }
    }
}
