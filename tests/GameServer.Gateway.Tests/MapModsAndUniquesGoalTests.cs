using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

public sealed class MapModsAndUniquesGoalTests
{
    static void OpenWorld()
    {
        GameData.Open(TestEnvironment.ScratchWorld);
        EffectRules.Enabled = true;
        Game.EnsureEffectKinds();
    }

    static Player MakePlayer(uint id, int x, int y, uint maxLife = 1000, uint maxMana = 500, uint maxEs = 0)
    {
        var instance = new InstanceState();
        var layout = new AreaLayout(1, "goal-map-unique-test", 400, 400, x, y, null, []);
        var player = new Player(layout, id, 1)
        {
            Pools = new(1, maxLife, maxMana, 2, 0),
            PlayerLife = maxLife,
            PlayerMana = maxMana,
            Instance = instance,
        };
        if (maxEs > 0)
            player.EnergyShield.SetMaximum(maxEs, refill: true);
        player.Connection.PlayerSent = true;
        instance.Presence.AddPlayer(player);
        return player;
    }

    static SpawnedMonster AddMonster(Player player, uint id, int x, int y, Dictionary<uint, int>? stats = null, uint life = 1000)
    {
        var m = new SpawnedMonster($"mob-{id}", new(x, y, 0), 0, 0, life)
        {
            ObjectId = id,
            Hostile = true,
            Mods = stats is null ? MonsterModSet.None : new([], [], new(stats)),
        };
        player.Area.Monsters[id] = m;
        return m;
    }

    [Fact]
    public void Sql94_and_Sql95_world_loads_with_zero_rule_refusals()
    {
        OpenWorld();
        var refused = new Dictionary<string, string>(StringComparer.Ordinal);
        var compiled = FxRules.Compile(GameData.FxRules, (rule, why) => refused[rule] = why);

        Assert.NotEmpty(compiled);
        Assert.Empty(refused);
    }

    [Fact]
    public void Map_mods_accuracy_boss_aoe_and_periodic_charges_apply()
    {
        OpenWorld();
        var mods = new MapMods(new Dictionary<uint, int>
        {
            [Stat.MapMonstersAccuracyRatingPlusPct] = 45,
            [Stat.MapBossAreaOfEffectPlusPct] = 70,
            [Stat.MapMonstersGainXFrenzyChargesEvery20Seconds] = 1,
            [Stat.MapMonstersGainXPowerChargesEvery20Seconds] = 1,
            [Stat.MapMonstersGainXEnduranceChargesEvery20Seconds] = 1,
        });

        var monsterEffects = Game.MapMonsterEffects(mods);
        Assert.Equal(45, monsterEffects[Stat.AccuracyRatingPlusPct]);
        Assert.Equal(1, monsterEffects[Stat.MapMonstersGainXFrenzyChargesEvery20Seconds]);
        Assert.Equal(1, monsterEffects[Stat.MapMonstersGainXPowerChargesEvery20Seconds]);
        Assert.Equal(1, monsterEffects[Stat.MapMonstersGainXEnduranceChargesEvery20Seconds]);

        var bossEffects = Game.MapBossEffects(mods);
        Assert.Equal(70, bossEffects[Stat.BaseSkillAreaOfEffectPlusPct]);

        var player = MakePlayer(1, 100, 100);
        var monster = AddMonster(player, 10, 110, 100, monsterEffects);
        var living = new List<(uint Id, SpawnedMonster Monster)> { (10, monster) };
        var rng = new Random(1);

        // First pulse grants 1 of each charge (Endurance: +15% all res, Power: +200% crit, Frenzy: +15% AS).
        Game.StepMonsterChargesLocked(player.Area, living, 10.0, rng);
        Assert.Equal(15, monster.Effects[Stat.BaseAdditionalPhysicalDamageReductionPct]);
        Assert.Equal(200, monster.Effects[Stat.CriticalStrikeChancePlusPct]);
        Assert.Equal(15, monster.Effects[Stat.AttackSpeedPlusPct]);

        // Before 20 s elapses, no second pulse fires (still 1 of each charge).
        Game.StepMonsterChargesLocked(player.Area, living, 15.0, rng);
        Assert.Equal(15, monster.Effects[Stat.BaseAdditionalPhysicalDamageReductionPct]);

        // After 20 s elapses (at t=30.0), first charges expired at t=20.0 and a fresh pulse grants 1 of each again.
        Game.StepMonsterChargesLocked(player.Area, living, 30.0, rng);
        Assert.Equal(15, monster.Effects[Stat.BaseAdditionalPhysicalDamageReductionPct]);
        Assert.Equal(200, monster.Effects[Stat.CriticalStrikeChancePlusPct]);
    }

    [Fact]
    public void Map_ground_patch_specs_cover_all_five_ground_types()
    {
        var mods = new MapMods(new Dictionary<uint, int>
        {
            [Stat.MapBaseGroundFireDamageToDealPer10Seconds] = 500,
            [Stat.MapBaseGroundDesecrationDamageToDealPerMinute] = 2400,
            [Stat.MapGroundIceBaseMagnitude] = 15,
            [Stat.MapGroundLightningBaseMagnitude] = 20,
            [Stat.MapGroundConsecratedLifeRegenerationRatePerMinutePct] = 300,
            [Stat.MapGroundEffectRadius] = 18,
            [Stat.MapGroundEffectPatchesPer100Tiles] = 32,
        });

        var specs = Game.MapGroundPatchSpecs(mods);
        Assert.Equal(5, specs.Count);

        var fire = Assert.Single(specs, s => s.Kind == "Fire");
        Assert.Equal(3000, fire.Stats[Stat.BaseFireDamageTakenPerMinute]);
        Assert.Equal(18.0, fire.Radius);
        Assert.Equal(16, fire.PatchCount);

        var desecrate = Assert.Single(specs, s => s.Kind == "Desecration");
        Assert.Equal(2400, desecrate.Stats[Stat.BaseChaosDamageTakenPerMinute]);

        var ice = Assert.Single(specs, s => s.Kind == "Ice");
        Assert.Equal(15, ice.Stats[Stat.MapGroundIceBaseMagnitude]);

        var shock = Assert.Single(specs, s => s.Kind == "Lightning");
        Assert.Equal(20, shock.Stats[Stat.MapGroundLightningBaseMagnitude]);

        var consecrated = Assert.Single(specs, s => s.Kind == "Consecration");
        Assert.Equal(300, consecrated.Stats[Stat.MapGroundConsecratedLifeRegenerationRatePerMinutePct]);
    }

    [Fact]
    public void Bereks_respite_spreads_ignite_on_killing_ignited_enemy()
    {
        OpenWorld();
        var player = MakePlayer(1, 100, 100);
        var dying = AddMonster(player, 10, 100, 100);
        var nearby = AddMonster(player, 11, 115, 100);
        var far = AddMonster(player, 12, 200, 100);

        dying.Ignites.Add(10.0, 250.0, 4.0);
        dying.Life = 0;
        dying.Dead = true;

        var stats = new Dictionary<uint, int>
        {
            [Stat.IgniteXNearbyEnemiesFor4SOnKillingIgnitedEnemy] = 1,
        };

        int spread = Game.IgniteSpreadOnKillLocked(player, dying, stats, 11.0);
        Assert.Equal(1, spread);
        Assert.True(nearby.Ignites.IgnitedAt(11.0));
        Assert.False(far.Ignites.IgnitedAt(11.0));
    }

    [Fact]
    public void Everlasting_sacrifice_consumes_full_es_and_grants_max_res_window()
    {
        OpenWorld();
        var player = MakePlayer(1, 100, 100, maxLife: 1000, maxMana: 500, maxEs: 500);
        var stats = new Dictionary<uint, int> { [Stat.KeystoneEverlastingSacrifice] = 1 };

        Assert.False(Game.EverlastingSacrificeActive(player, 10.0));
        Assert.True(Game.TriggerEverlastingSacrificeLocked(player, stats, 10.0));
        Assert.Equal(0u, player.EnergyShield.Current);
        Assert.True(Game.EverlastingSacrificeActive(player, 12.0));
        Assert.False(Game.EverlastingSacrificeActive(player, 14.5));

        // Does not re-trigger while ES is empty.
        Assert.False(Game.TriggerEverlastingSacrificeLocked(player, stats, 12.0));
    }

    [Fact]
    public void Steal_charges_on_hit_transfers_monster_charges_to_player()
    {
        OpenWorld();
        var player = MakePlayer(1, 100, 100);
        var monster = AddMonster(player, 10, 110, 100);

        Game.GrantMonsterChargeLocked(player.Area, 10, monster, ChargeType.Endurance, 10.0);
        Game.GrantMonsterChargeLocked(player.Area, 10, monster, ChargeType.Frenzy, 10.0);
        Game.GrantMonsterChargeLocked(player.Area, 10, monster, ChargeType.Power, 10.0);
        Assert.Equal(15, monster.Effects[Stat.BaseAdditionalPhysicalDamageReductionPct]);

        int stolen = Game.StealMonsterChargesOnHitLocked(player, 10, monster, 100, 11.0, new Random(1));
        Assert.Equal(3, stolen);
        Assert.Equal(0, monster.Effects[Stat.BaseAdditionalPhysicalDamageReductionPct]);
        Assert.Equal(0, monster.Effects[Stat.AttackSpeedPlusPct]);
        Assert.Equal(0, monster.Effects[Stat.CriticalStrikeChancePlusPct]);
    }

    [Fact]
    public void Movement_skill_damage_unholy_might_and_hand_damage_apply()
    {
        var raw = DamagePacket.Of(DamageType.Physical, 100, 100);

        // Movement skill damage (ActiveSkillType 32 = Movement)
        var moveStats = new Dictionary<uint, int> { [Stat.DamagePlusPctWithMovementSkills] = 50 };
        var normalHit = PlayerHitDamage.Resolve(raw, k => moveStats.GetValueOrDefault(k), new(), spell: false, skillTypes: new HashSet<int> { 0 });
        var moveHit = PlayerHitDamage.Resolve(raw, k => moveStats.GetValueOrDefault(k), new(), spell: false, skillTypes: new HashSet<int> { 0, 32 });
        Assert.Equal(100, normalHit.MinTotal);
        Assert.Equal(150, moveHit.MinTotal);

        // Physical damage while you have Unholy Might
        var noUnholy = new Dictionary<uint, int> { [Stat.PhysicalDamagePlusPctWithUnholyMight] = 40 };
        var withUnholy = new Dictionary<uint, int> { [Stat.PhysicalDamagePlusPctWithUnholyMight] = 40, [Stat.HasUnholyMight] = 1 };
        Assert.Equal(100, PlayerHitDamage.Resolve(raw, k => noUnholy.GetValueOrDefault(k), new(), spell: false).MinTotal);
        Assert.Equal(140, PlayerHitDamage.Resolve(raw, k => withUnholy.GetValueOrDefault(k), new(), spell: false).MinTotal);

        // Main-hand & off-hand attack damage
        var handStats = new Dictionary<uint, int>
        {
            [Stat.BaseMainHandDamagePlusPct] = 30,
            [Stat.BaseOffHandDamagePlusPct] = 25,
        };
        var mainHand = new SkillCatalog.Unarmed(0, 0, 0, 0) { ItemClass = "One Hand Sword", OffHand = false };
        var offHand = new SkillCatalog.Unarmed(0, 0, 0, 0) { ItemClass = "One Hand Sword", OffHand = true };
        Assert.Equal(30, WeaponTypeDamage.Any(mainHand, k => handStats.GetValueOrDefault(k)));
        Assert.Equal(25, WeaponTypeDamage.Any(offHand, k => handStats.GetValueOrDefault(k)));
    }

    [Fact]
    public void Weapon_shock_as_though_and_ignore_pdr_apply()
    {
        var baseAilments = new MonsterElementalAilments();
        var boostedAilments = new MonsterElementalAilments();
        var hit = DamagePacket.Of(DamageType.Lightning, 100, 100);

        var plainStats = new Dictionary<uint, int> { [Stat.AlwaysShock] = 1 };
        var boostedStats = new Dictionary<uint, int>
        {
            [Stat.AlwaysShock] = 1,
            [Stat.LocalHitsWithThisWeaponShockAsThoughDamagePlusPctFinal] = 300,
        };

        baseAilments.Inflict(hit, critical: false, threshold: 1000, now: 1.0,
            k => plainStats.GetValueOrDefault(k), _ => 0, new Random(1));
        boostedAilments.Inflict(hit, critical: false, threshold: 1000, now: 1.0,
            k => boostedStats.GetValueOrDefault(k), _ => 0, new Random(1));

        Assert.True(boostedAilments.Magnitude(MonsterElementalAilments.Kind.Shock, 1.0)
            > baseAilments.Magnitude(MonsterElementalAilments.Kind.Shock, 1.0));

        var skill = new Dictionary<uint, int>
        {
            [Stat.LocalHitsIgnoreEnemyMonsterPhysicalDamageReductionPctChance] = 35,
        };
        var resistMods = Game.HitResistMods(new Dictionary<uint, int>(), skill);
        Assert.Equal(35, resistMods.IgnorePhysicalReductionChance);
    }

    [Fact]
    public void Standout_notables_distance_damage_mine_twice_trap_duration_and_sword_block()
    {
        // Longshot & Adjacent Animosity
        Assert.Equal(1.4, Game.ProjectileDistanceDamageFactor(0.0, maxClosePct: 40, maxFarPct: 0), 6);
        Assert.Equal(1.2, Game.ProjectileDistanceDamageFactor(35.0, maxClosePct: 40, maxFarPct: 0), 6);
        Assert.Equal(1.0, Game.ProjectileDistanceDamageFactor(70.0, maxClosePct: 40, maxFarPct: 0), 6);
        Assert.Equal(1.0, Game.ProjectileDistanceDamageFactor(0.0, maxClosePct: 0, maxFarPct: 60), 6);
        Assert.Equal(1.6, Game.ProjectileDistanceDamageFactor(70.0, maxClosePct: 0, maxFarPct: 60), 6);

        // Efficient Explosives & Expert Sabotage
        Assert.Equal(25, Game.MineDetonateTwiceChance(
            new Dictionary<uint, int> { [Stat.MinePctChanceToDetonateTwice] = 15 },
            new Dictionary<uint, int> { [Stat.MinePctChanceToDetonateTwice] = 10 }));

        // Trap Skill Effect Duration
        var trapStats = new Dictionary<uint, int> { [Stat.TrapSkillEffectDurationPlusPct] = 50 };
        Assert.Equal(6.0, SkillDurationModifiers.Seconds(4000, k => trapStats.GetValueOrDefault(k), _ => 0, SkillDurationModifiers.Kinds.Trap), 6);
        Assert.Equal(4.0, SkillDurationModifiers.Seconds(4000, k => trapStats.GetValueOrDefault(k), _ => 0, SkillDurationModifiers.Kinds.None), 6);

        // Sword Reduce Enemy Block
        var player = MakePlayer(1, 100, 100);
        var blocker = AddMonster(player, 10, 110, 100, new Dictionary<uint, int> { [Stat.MonsterBaseBlockPct] = 100 });
        var withSword = new Dictionary<uint, int>
        {
            [Stat.WhileUsingSwordReduceEnemyBlockPct] = 100,
            [Stat.MainHandWeaponType] = 0, // One Hand Sword
        };
        var withWand = new Dictionary<uint, int>
        {
            [Stat.WhileUsingSwordReduceEnemyBlockPct] = 100,
            [Stat.MainHandWeaponType] = 6, // Wand
        };
        Assert.False(Game.MonsterBlocks(blocker, new Random(1), spell: false, now: 1.0, attacker: withSword));
        Assert.True(Game.MonsterBlocks(blocker, new Random(1), spell: false, now: 1.0, attacker: withWand));
    }

    [Fact]
    public void Victim_maker_applies_malediction_after_33_percent_curse_duration()
    {
        var player = MakePlayer(1, 100, 100);
        var monster = AddMonster(player, 10, 110, 100);
        var curse = new MonsterCurses.Curse(player.Id, "Vulnerability", 1, 79, 1, Applied: 10.0, Until: 19.0,
            Aura: false, Mark: false, new Dictionary<uint, int>())
        {
            Delayed = new MonsterCurses.DelayedBuff(1090, StartsAt: 13.0, new Dictionary<uint, int>
            {
                [Stat.WhileCurseIs33PctExpiredMalediction] = 1,
            }),
        };
        monster.Curses.Put(curse, limit: 1);

        // Before 33% of duration (t=12.0 < 13.0): Malediction has not kicked in yet.
        Assert.Equal(1.0, Game.MonsterDamageTaken(monster, spell: false, now: 12.0), 6);

        // After 33% of duration (t=14.0 >= 13.0): Malediction grants +10% increased damage taken.
        Assert.Equal(1.1, Game.MonsterDamageTaken(monster, spell: false, now: 14.0), 6);
    }
}
