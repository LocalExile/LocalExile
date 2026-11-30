using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

public sealed class PassiveAndUniqueBatchTests
{
    static readonly string[] AllNewSql91And92Rules =
    [
        // SQL 91 (38 rules)
        "unholy_might_on_crit_4s",
        "unholy_might_on_block_3s",
        "unholy_might_on_kill_3s",
        "unholy_might_on_melee_kill_4s",
        "nearby_enemies_chaotic_might_on_kill",
        "minion_unholy_might_on_kill_4s",
        "smoke_cloud_when_hit",
        "smoke_cloud_on_kill",
        "chilled_ground_on_freeze_3s",
        "chilled_ground_when_hit_by_attack",
        "enemies_drop_chilled_ground_when_hitting_you",
        "enemies_drop_shocked_ground_when_hitting_you",
        "consecrated_ground_when_hit_8s",
        "consecrated_ground_on_block",
        "consecrated_ground_on_crit",
        "consecrated_ground_on_hit_6s",
        "consecrated_ground_on_death_6s",
        "life_200_on_attack_hit",
        "recover_es_on_spell_block",
        "recover_es_on_spell_suppress",
        "recover_mana_pct_on_cursed_kill",
        "recover_es_from_evasion_on_block",
        "curse_punishment_on_melee_block",
        "curse_elemental_weakness_on_spell_block",
        "curse_temporal_chains_on_projectile_block",
        "curse_flammability_on_block",
        "magmatic_strikes_every_10s",
        "elemental_overload_every_16s",
        "prayer_of_glory_warcry_allies",
        "flask_unholy_might_during_effect",
        "flask_all_exposure_nearby_on_use",
        "flask_hinder_nearby_if_not_full_life",
        "vinktar_shock_nearby_during_flask",
        "kaoms_binding_nearby_phys_to_fire",
        "vile_imprecations_nearby_malediction",
        "local_wither_on_hit_vs_poisoned",
        "vanquisher_crush_full_life",
        "primal_spirit_mana_on_attack_hit",
        // SQL 92 (6 rules)
        "local_intimidate_on_hit",
        "vinktar_shock_effect_during_flask",
        "spell_damage_per_500_max_mana",
        "attack_damage_per_500_max_mana",
        "evasion_per_500_max_mana",
        "garb_nearby_enemies_cannot_crit",
    ];

    static void OpenWorld()
    {
        GameData.Open(TestEnvironment.ScratchWorld);
        EffectRules.Enabled = true;
        Game.EnsureEffectKinds();
    }

    static Player MakePlayer(uint id, int x, int y, uint maxLife = 1000, uint maxMana = 1000, uint maxEs = 500, bool refillEs = false)
    {
        var instance = new InstanceState();
        var layout = new AreaLayout(1, "batch-test", 400, 400, x, y, null, []);
        var player = new Player(layout, id, 1)
        {
            Pools = new(1, maxLife, maxMana, 2, 0),
            PlayerLife = maxLife,
            PlayerMana = maxMana,
            Instance = instance,
        };
        player.EnergyShield.SetMaximum(maxEs, refill: refillEs);
        player.Connection.PlayerSent = true;
        instance.Presence.AddPlayer(player);
        return player;
    }

    static SpawnedMonster AddEnemy(Player player, uint id, int x, int y, uint life = 1000)
    {
        var m = new SpawnedMonster($"enemy-{id}", new(x, y, 0), 0, 0, life) { ObjectId = id, Hostile = true };
        player.Area.Monsters[id] = m;
        return m;
    }

    [Fact]
    public void All_sql91_and_sql92_rules_compile_with_zero_refusals()
    {
        OpenWorld();

        var refused = new Dictionary<string, string>(StringComparer.Ordinal);
        var compiled = FxRules.Compile(GameData.FxRules, (rule, why) => refused[rule] = why);

        foreach (string id in AllNewSql91And92Rules)
        {
            Assert.False(refused.TryGetValue(id, out string? why), $"Rule '{id}' was refused: {why}");
            Assert.Contains(compiled, c => c.Rule == id);
        }
    }

    [Fact]
    public void Vanquisher_crushes_full_life_enemies_on_hit_and_not_damaged_enemies()
    {
        OpenWorld();
        var player = MakePlayer(10, 100, 100);
        var fullLifeEnemy = AddEnemy(player, 20, 110, 100, life: 1000);
        var damagedEnemy = AddEnemy(player, 21, 115, 100, life: 1000);
        damagedEnemy.Life = 500;

        var stats = new Dictionary<uint, int>
        {
            [Stat.Of("crush_on_hit_ms_vs_full_life_enemies")] = 4000,
        };
        EffectRules.Configure(player, stats.GetValueOrDefault);

        EffectRules.Run(player, new HitLanded(false, false, false, null) { Monster = fullLifeEnemy, MonsterId = 20, At = 10.0 });
        EffectRules.Run(player, new HitLanded(false, false, false, null) { Monster = damagedEnemy, MonsterId = 21, At = 10.0 });

        Assert.True(fullLifeEnemy.CrushedUntil >= 14.0, $"Expected full-life enemy to be Crushed until >= 14.0, got {fullLifeEnemy.CrushedUntil}");
        Assert.True(damagedEnemy.CrushedUntil <= 10.0, $"Expected damaged enemy not to be Crushed, got {damagedEnemy.CrushedUntil}");
    }

    [Fact]
    public void Recover_mana_on_cursed_kill_fires_only_when_enemy_was_cursed()
    {
        OpenWorld();
        var player = MakePlayer(11, 100, 100, maxMana: 1000);
        player.PlayerMana = 400;

        var stats = new Dictionary<uint, int>
        {
            [Stat.Of("recover_%_maximum_mana_on_killing_cursed_enemy")] = 5,
        };
        EffectRules.Configure(player, stats.GetValueOrDefault);

        EffectRules.Run(player, new ChargeEvent.Kill(MonsterRarity.Normal) { Cursed = false });
        Assert.Equal(400u, player.PlayerMana);

        EffectRules.Run(player, new ChargeEvent.Kill(MonsterRarity.Normal) { Cursed = true });
        Assert.Equal(450u, player.PlayerMana);
    }

    [Fact]
    public void Safeguard_and_instinct_recover_energy_shield_on_spell_block_and_suppress()
    {
        OpenWorld();
        var player = MakePlayer(12, 100, 100, maxEs: 500, refillEs: false);
        Assert.Equal(0u, player.EnergyShield.Current);

        var stats = new Dictionary<uint, int>
        {
            [Stat.Of("recover_x_energy_shield_on_spell_block")] = 50,
            [Stat.Of("recover_x_energy_shield_on_suppressing_spell")] = 40,
        };
        EffectRules.Configure(player, stats.GetValueOrDefault);

        // Attack block must not trigger Safeguard (spell block only)
        EffectRules.Run(player, new ChargeEvent.Block(Spell: false));
        Assert.Equal(0u, player.EnergyShield.Current);

        // Spell block triggers Safeguard (+50 ES)
        EffectRules.Run(player, new ChargeEvent.Block(Spell: true));
        Assert.Equal(50u, player.EnergyShield.Current);

        // Spell suppress triggers Instinct (+40 ES)
        EffectRules.Run(player, new ChargeEvent.WhenHit() { Spell = true, Suppressed = true });
        Assert.Equal(90u, player.EnergyShield.Current);
    }

    [Fact]
    public void Primal_spirit_recovers_mana_on_attack_hit_only_within_10s_of_mana_flask()
    {
        OpenWorld();
        var player = MakePlayer(13, 100, 100, maxMana: 1000);
        var enemy = AddEnemy(player, 22, 110, 100);
        player.PlayerMana = 500;

        var stats = new Dictionary<uint, int>
        {
            [Stat.Of("mana_gained_on_attack_hit_if_used_mana_flask_in_past_10_seconds")] = 15,
        };
        EffectRules.Configure(player, stats.GetValueOrDefault);

        // Without mana flask used: no recovery
        double now = Game.ProjectileWorldTime(player);
        EffectRules.Run(player, new HitLanded(false, false, false, null) { Monster = enemy, MonsterId = 22, At = now });
        Assert.Equal(500u, player.PlayerMana);

        // After recording mana flask use: attack hit recovers 15 mana
        player.RecentEvents.Record("used_mana_flask", now, 10);
        EffectRules.Run(player, new HitLanded(false, false, false, null) { Monster = enemy, MonsterId = 22, At = now });
        Assert.Equal(515u, player.PlayerMana);
    }

    [Fact]
    public void Per_500_maximum_mana_standing_grant_scales_with_mana_pool()
    {
        OpenWorld();
        var player = MakePlayer(14, 100, 100, maxMana: 1650);

        var stats = new Dictionary<uint, int>
        {
            [Stat.Of("spell_damage_+%_per_500_maximum_mana")] = 10,
        };
        EffectRules.Configure(player, stats.GetValueOrDefault);

        // 1650 / 500 = 3 steps * 10% = 30% spell damage
        var sources = Game.StatSourceValues(player);
        Assert.Equal(30, sources.GetValueOrDefault(Stat.SpellDamagePlusPct));
    }

    [Fact]
    public void Conditional_modifiers_wave1_and_wave2_evaluate_live_conditions()
    {
        OpenWorld();

        var activeSubject = new StatConditions.Subject(
            DualWield: true,
            Shield: true,
            Auras: new HashSet<string>(StringComparer.Ordinal) { "malevolence" },
            Recent: new HashSet<string>(StringComparer.Ordinal)
            {
                StatConditions.ChilledEnemy,
                StatConditions.SpentLife,
                StatConditions.InflictedExposure,
                StatConditions.PlacedTrapOrMine,
                StatConditions.CastMarkSpell,
            },
            KnownRecent: new HashSet<string>(StringComparer.Ordinal)
            {
                StatConditions.ChilledEnemy,
                StatConditions.SpentLife,
                StatConditions.InflictedExposure,
                StatConditions.PlacedTrapOrMine,
                StatConditions.CastMarkSpell,
            },
            Flags: new Dictionary<string, bool>(StringComparer.Ordinal)
            {
                ["_while_you_have_energy_shield"] = true,
                ["_while_at_maximum_power_charges"] = true,
                ["_while_phasing"] = true,
            });

        var inactiveSubject = new StatConditions.Subject(
            DualWield: false,
            Shield: false,
            Auras: new HashSet<string>(StringComparer.Ordinal),
            Recent: new HashSet<string>(StringComparer.Ordinal),
            KnownRecent: activeSubject.KnownRecent,
            Flags: new Dictionary<string, bool>(StringComparer.Ordinal)
            {
                ["_while_you_have_energy_shield"] = false,
                ["_while_at_maximum_power_charges"] = false,
                ["_while_phasing"] = false,
            });

        string[] statsToCheck =
        [
            "occultist_immune_to_stun_while_has_energy_shield",
            "elemental_damage_+%_if_enemy_chilled_recently",
            "spell_block_%_while_at_max_power_charges",
            "physical_dot_multiplier_+_if_spent_life_recently",
            "movement_speed_+%_if_placed_trap_or_mine_recently",
            "movement_speed_+%_if_cast_a_mark_spell_recently",
            "mana_regeneration_rate_per_minute_%_if_inflicted_exposure_recently",
            "projectiles_pierce_while_phasing",
            "your_ailments_deal_damage_faster_%_while_affected_by_malevolence",
        ];

        foreach (string stat in statsToCheck)
        {
            Assert.Equal(StatConditions.State.Holds, StatConditions.Of(stat, activeSubject));
            Assert.Equal(StatConditions.State.Fails, StatConditions.Of(stat, inactiveSubject));
        }
    }

    [Fact]
    public void Wave3_hinder_chaos_taken_and_curse_unnerve_and_flask_charge_save_work()
    {
        OpenWorld();
        var player = MakePlayer(15, 100, 100);
        var enemy = AddEnemy(player, 25, 110, 100);

        // 1. Touch of Cruelty: hinder_enemy_chaos_damage_taken_+% applies on Hindered monster
        var hinderStats = new Dictionary<uint, int>
        {
            [Stat.HinderEnemyChaosDamageTakenPlusPct] = 10,
        };
        Game.ApplyNamedDebuffLocked(player, enemy, 25, "hindered", 4.0, 0, 10.0, hinderStats.GetValueOrDefault);
        Assert.Equal(10, Game.HinderChaosDamageTaken(enemy, 11.0));
        Assert.Equal(0, Game.HinderChaosDamageTaken(enemy, 15.0));

        // 2. Master of Fear: cursed monster with EnemiesYouCurseAreUnnerved takes 10% increased spell hit damage
        enemy.Curses.Put(new MonsterCurses.Curse(player.Id, "Despair", 1, 1, 1, 10.0, 20.0, false, false,
            new Dictionary<uint, int> { [Stat.EnemiesYouCurseAreUnnerved] = 1 }), 1);
        Assert.Equal(10, Game.HitDebuffTaken(enemy, spell: true, now: 12.0));
        Assert.Equal(0, Game.HitDebuffTaken(enemy, spell: false, now: 12.0));
        Assert.Equal(0, Game.HitDebuffTaken(enemy, spell: true, now: 21.0));

        // 3. Pathfinder: flasks_%_chance_to_not_consume_charges skips charge cost when it procs
        var flask = ItemCatalog.Create(Game.ItemsFor(player).Find("Small Life Flask")!) with { Charges = 20 };
        var spec = new Flasks.Flask(LifePerUse: 100, ManaPerUse: 0, Seconds: 4.0, ChargesPerUse: 10, MaxCharges: 30);
        var kept = Game.TrySpendFlaskCharges(flask, spec, noConsumeChancePct: 100, new Random(1), out bool enough);
        Assert.True(enough);
        Assert.NotNull(kept);
        Assert.Equal(20, kept!.Charges);

        var spent = Game.TrySpendFlaskCharges(flask, spec, noConsumeChancePct: 0, new Random(1), out bool enough2);
        Assert.True(enough2);
        Assert.NotNull(spent);
        Assert.Equal(10, spent!.Charges);

        var emptyFlask = flask with { Charges = 5 };
        var refused = Game.TrySpendFlaskCharges(emptyFlask, spec, noConsumeChancePct: 100, new Random(1), out bool enough3);
        Assert.False(enough3);
        Assert.Null(refused);
    }

    [Fact]
    public void Wave3_cleansed_thoughts_and_zero_chaos_res_and_ailment_more_multipliers_work()
    {
        OpenWorld();

        // Cleansed Thoughts doubles chaos resistance (positive or negative)
        var baseChaos = new Dictionary<uint, int> { [Stat.BaseChaosDamageResistancePct] = 30 };
        var doubledChaos = new Dictionary<uint, int>
        {
            [Stat.BaseChaosDamageResistancePct] = 30,
            [Stat.ChaosDamageResistanceIsDoubled] = 1,
        };
        var zeroedChaos = new Dictionary<uint, int>
        {
            [Stat.BaseChaosDamageResistancePct] = 30,
            [Stat.ZeroChaosResistance] = 1,
        };
        Assert.Equal(30, Game.PassiveBonus(baseChaos, default, default).ChaosResistance);
        Assert.Equal(60, Game.PassiveBonus(doubledChaos, default, default).ChaosResistance);
        Assert.Equal(0, Game.PassiveBonus(zeroedChaos, default, default).ChaosResistance);

        // Necromancer: Pandemic (trickster_damage_over_time_+%_final) & Elementalist: Beacon of Ruin (elementalist_ignite_damage_+%_final)
        var ctx = new AilmentPanelStats.Context("spell", Spell: true);
        var noConversion = new DamageConversion();
        var fireHit = DamagePacket.Of(DamageType.Fire, 100, 100);
        var chaosHit = DamagePacket.Of(DamageType.Chaos, 100, 100);

        var baselineIgnite = AilmentPanelStats.Compute(ctx, fireHit, noConversion, _ => 0)
            .ToDictionary(r => r.Stat, r => r.Value);
        var boostedStats = new Dictionary<uint, int>
        {
            [Stat.TricksterDamageOverTimePlusPctFinal] = 20,
            [Stat.ElementalistIgniteDamagePlusPctFinal] = 25,
        };
        var boostedIgnite = AilmentPanelStats.Compute(ctx, fireHit, noConversion, boostedStats.GetValueOrDefault)
            .ToDictionary(r => r.Stat, r => r.Value);
        var baselinePoison = AilmentPanelStats.Compute(ctx, chaosHit, noConversion, _ => 0)
            .ToDictionary(r => r.Stat, r => r.Value);
        var boostedPoison = AilmentPanelStats.Compute(ctx, chaosHit, noConversion, boostedStats.GetValueOrDefault)
            .ToDictionary(r => r.Stat, r => r.Value);

        uint igniteMin = Stat.Of("minimum_ignite_damage_to_deal_per_minute_from_non_critical_spell_damage");
        uint poisonMin = Stat.Of("minimum_poison_damage_to_deal_per_minute_from_non_critical_spell_damage");
        // Ignite gets 1.20 * 1.25 = 1.50x; Poison gets 1.20x (Beacon of Ruin is ignite-only)
        Assert.Equal((int)Math.Round(baselineIgnite[igniteMin] * 1.50), boostedIgnite[igniteMin]);
        Assert.Equal((int)Math.Round(baselinePoison[poisonMin] * 1.20), boostedPoison[poisonMin]);
    }
}
