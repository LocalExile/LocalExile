using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

public sealed class GoalWave1To3Tests
{
    static void OpenWorld()
    {
        GameData.Open(TestEnvironment.ScratchWorld);
        EffectRules.Enabled = true;
        Game.EnsureEffectKinds();
    }

    static Player MakePlayer(uint id, int x = 100, int y = 100, uint maxLife = 1000, uint maxMana = 500, uint maxEs = 500)
    {
        var instance = new InstanceState();
        var layout = new AreaLayout(1, "goal-wave-test", 400, 400, x, y, null, []);
        var player = new Player(layout, id, 1)
        {
            Pools = new(1, maxLife, maxMana, 2, maxEs),
            PlayerLife = maxLife,
            PlayerMana = maxMana,
            Instance = instance,
        };
        player.EnergyShield.SetMaximum(maxEs);
        player.EnergyShield.Recover(maxEs);
        player.Connection.PlayerSent = true;
        instance.Presence.AddPlayer(player);
        return player;
    }

    [Fact]
    public void Wave1_to_Wave3_fx_rules_compile_with_zero_refusals()
    {
        OpenWorld();
        var refused = new Dictionary<string, string>(StringComparer.Ordinal);
        var compiled = FxRules.Compile(GameData.FxRules, (rule, why) => refused[rule] = why);

        string[] expectedRules =
        [
            "witchfire_brew_despair_nearby",
            "replica_witchfire_brew_vulnerability_nearby",
            "vinktar_self_shock_during_flask",
            "xophs_heart_ash_nearby",
            "singularity_hinder_nearby",
            "redeemer_nearby_blind",
            "warlord_nearby_intimidate",
            "arcane_surge_on_spell_hit_max_power",
            "onslaught_on_hit_max_frenzy",
            "intimidate_on_attack_hit_max_endurance",
            "onslaught_during_flask_effect",
            "grey_wind_fire_exposure_max_rage",
            "recover_life_pct_on_kill_with_rage",
            "cover_in_ash_on_hit_while_burning",
            "onslaught_on_stance_swap_recently",
            "malachais_loop_self_shock_max_power",
        ];

        foreach (string id in expectedRules)
        {
            Assert.False(refused.TryGetValue(id, out string? why), $"Rule '{id}' refused: {why}");
            Assert.Contains(compiled, c => c.Rule == id);
        }
    }

    [Fact]
    public void Purity_reflect_reduction_and_Zealotry_es_leech_cap_work()
    {
        OpenWorld();
        var player = MakePlayer(10);
        var reflectStats = new Dictionary<uint, int>
        {
            [Stat.MinusPctOfYourFireDamageCannotBeReflectedWhileAffectedByPurityOfFire] = -60,
            [Stat.MinusPctOfYourColdDamageCannotBeReflectedWhileAffectedByPurityOfIce] = -50,
            [Stat.MinusPctOfYourLightningDamageCannotBeReflectedWhileAffectedByPurityOfLightning] = -100,
        };
        Assert.Equal(60, Game.PlayerReflectReductionPct(player, DamageType.Fire, reflectStats, 1.0, null, critical: false));
        Assert.Equal(50, Game.PlayerReflectReductionPct(player, DamageType.Cold, reflectStats, 1.0, null, critical: false));
        Assert.Equal(100, Game.PlayerReflectReductionPct(player, DamageType.Lightning, reflectStats, 1.0, null, critical: false));

        var limits = LeechLimits.Resolve(k => k switch
        {
            Stat.MaximumEsLeechRatePlus1PctPer6StatValueWhileAffectedByZealotry => 30, // +5% max ES leech rate
            _ => 0,
        }, maximumLife: 1000, maximumMana: 500, maximumEnergyShield: 1000);
        var esLimit = limits.Resources.First(r => r.Pool == "energy_shield");
        // Base max ES leech rate = 10% of 1000 = 100/s; +5% increased = 105/s
        Assert.Equal(105.0, esLimit.MaximumPerSecond, 3);
    }

    [Fact]
    public void Instant_flasks_on_low_life_and_low_mana_work()
    {
        OpenWorld();
        var emptyItem = new Item(0, [], 1);
        var emptyLocal = new Dictionary<uint, int>();
        var lifeFlask = new Flasks.Flask(1000, 0, 4, 10, 30);
        var planLowLife = FlaskRecovery.For(lifeFlask, emptyItem, emptyLocal,
            k => k == Stat.LifeFlaskRecoveryIsInstantWhileOnLowLife ? 1 : 0, life: 200, maxLife: 1000);
        Assert.Equal(1000, planLowLife.InstantLife);
        Assert.Equal(0, planLowLife.Life);

        var planFullLife = FlaskRecovery.For(lifeFlask, emptyItem, emptyLocal,
            k => k == Stat.LifeFlaskRecoveryIsInstantWhileOnLowLife ? 1 : 0, life: 1000, maxLife: 1000);
        Assert.Equal(0, planFullLife.InstantLife);
        Assert.Equal(1000, planFullLife.Life);

        var manaFlask = new Flasks.Flask(0, 400, 4, 10, 30);
        var planLowMana = FlaskRecovery.For(manaFlask, emptyItem, emptyLocal,
            k => k == Stat.ManaFlaskRecoveryIsInstantWhileOnLowMana ? 1 : 0, life: 1000, maxLife: 1000);
        Assert.Equal(400, planLowMana.InstantMana);
        Assert.Equal(0, planLowMana.Mana);
    }

    [Fact]
    public void Voltaxic_invert_chaos_Bomb_Specialist_Harness_the_Void_and_Replica_Heatshiver_work()
    {
        OpenWorld();
        var weaponLocal = new Dictionary<uint, int>
        {
            [Stat.LocalTreatTreatEnemyChaosResistancesAsNegatedOnHit] = 1,
        };
        var baseMods = HitRollModifiers.From(k => k switch
        {
            Stat.PctChanceToDeal150PctAreaDamagePlusPctFinal => 100,
            Stat.PctChanceToGain25PctNonChaosDamageToAddAsChaosDamage => 100,
            Stat.LightningDamagePctToAddAsColdPer2PctShockEffectOnEnemy => 1,
            _ => 0,
        }).ForWeapon(weaponLocal).ForSkill(_ => 0, spell: false, area: true);

        Assert.True(baseMods.InvertChaosResistance);
        Assert.True(baseMods.AreaHit);

        var target = new SpawnedMonster("dummy", new(100, 100, 0), 0, 0, 10_000) { Hostile = true };
        target.Ailments.WithoutDamage(MonsterElementalAilments.Kind.Shock, 4, 1.0, _ => 0, _ => 0, stated: 40);
        var against = baseMods.Against(target, 1.0);
        Assert.Equal(20, against.TargetShockExtraColdPct); // 40% shock / 2 * 1% = +20% lightning as extra cold

        // 100 Lightning -> +20 Cold (Replica Heatshiver) -> +25% of 120 pending chaos = +30 Chaos (Harness the Void) -> *1.5 (Bomb Specialist)
        var basePacket = DamagePacket.Of(DamageType.Lightning, 100, 100)
            .WithPendingChaosGainFrom(DamagePacket.Of(DamageType.Lightning, 100, 100).Add(DamageType.Chaos, new(120, 120)));
        var rolled = against.RollOutgoingHit(basePacket, new Random(7));
        Assert.Equal(150, rolled[DamageType.Lightning].Min, 1);
        Assert.Equal(30, rolled[DamageType.Cold].Min, 1);
        Assert.Equal(45, rolled[DamageType.Chaos].Min, 1);
    }

    [Fact]
    public void Formless_Flame_Snowblind_Grace_and_Hungry_Abyss_work()
    {
        OpenWorld();
        // The Formless Flame: Armour is increased by Overcapped Fire Resistance
        var bonus = new CharacterStats.Bonus { FireResistance = 135 };
        var overcapSources = new Dictionary<uint, int> { [Stat.ArmourIncreasedByOvercappedFireResistance] = 1 };
        var applied = ResistanceOvercap.Applied(bonus, overcapSources, penalty: 0, Program.Stats);
        Assert.Equal(60, applied.ArmourPct);

        // The Snowblind Grace: Arctic Armour has no Reservation
        Assert.Equal(Stat.ArcticArmourNoReservation, AuraCatalog.NoManaReservationStat("ArcticArmour"));

        // Hungry Abyss: with 5 corrupted items equipped, Life Leech applies ONLY to Chaos damage using all leech sources
        var hungry = LeechSources.Coefficients("life", k => k switch
        {
            Stat.LifeLeechUsesChaosDamageWhenXCorruptedItemsEquipped => 5,
            Stat.NumberOfEquippedCorruptedItems => 5,
            Stat.BaseLifeLeechFromPhysicalDamagePermyriad => 100,
            Stat.BaseLifeLeechFromFireDamagePermyriad => 50,
            _ => 0,
        }, attack: true, local: null);
        Assert.Equal(0, hungry[DamageType.Physical].Min);
        Assert.Equal(0, hungry[DamageType.Fire].Min);
        Assert.Equal(150, hungry[DamageType.Chaos].Min);
    }

    [Fact]
    public void Eternal_Damnation_Tainted_Pact_Corrupted_Energy_Heartstopper_and_Defy_Pain_work()
    {
        OpenWorld();
        var player = MakePlayer(1, maxLife: 1000, maxEs: 500);

        // Eternal Damnation: +1% Elemental Damage Reduction per 2% Chaos Resistance (60% Chaos Res -> +30% Ele DR)
        player.Pools = player.Pools with { ChaosResistance = 60 };
        var eternalStats = new Dictionary<uint, int>
        {
            [Stat.AdditionalElementalDamageReductionAsHalfOfChaosResistance] = 1,
        };
        var dr = Game.PlayerDamageReduction(player, eternalStats);
        Assert.Equal(30, dr.Elemental);

        // Corrupted Energy: with 5 corrupted items, 50% of Chaos Damage does NOT bypass Energy Shield
        var ceStats = new Dictionary<uint, int>
        {
            [Stat.HalfPhysicalBypassesEsHalfChaosDamagesEsWhenXCorruptedItemsEquipped] = 5,
            [Stat.NumberOfEquippedCorruptedItems] = 5,
        };
        Assert.Equal(50, Game.ChaosEnergyShieldBypassPct(player, ceStats));

        // Tainted Pact: Chaos DoT heals instead of damaging while Leeching Life
        player.PlayerLife = 500;
        var leech = Game.LeechOf(player);
        leech.Configure(1.0, LeechLimits.Resolve(_ => 0, 1000, 500, 500), _ => 0, null, 0);
        leech.Hit(1.0, (200, 0, 0), false, true, true);
        var taintedStats = new Dictionary<uint, int> { [Stat.ChaosDamageOverTimeHealsWhileLeechingLife] = 1 };
        int chaosDotLifeLoss = Game.DamagePlayerChaosOverTime(player, 100, 1.5, taintedStats);
        Assert.Equal(0, chaosDotLifeLoss);
        Assert.Equal(600u, player.PlayerLife);

        // Trickster Heartstopper: even 4s windows reduce hits by 40%, odd 4s windows reduce DoT by 40%
        using (var f = new MinionUtilityTests.Fixture())
        {
            var hsPlayer = f.Player;
            hsPlayer.Pools = new(80, 1000, 500, 2, 0);
            hsPlayer.EnergyShield.SetMaximum(0);
            hsPlayer.PlayerLife = 1000;
            var hsStats = new Dictionary<uint, int> { [Stat.LocalDisplayTricksterHeartstopperRotatingBuff] = 1 };
            int hitInHitWindow = Game.DamagePlayerHitTyped(hsPlayer, 100, 0, 0, at: 2.0, hsStats, DamagePacket.Of(DamageType.Physical, 100, 100));
            int hitInDotWindow = Game.DamagePlayerHitTyped(hsPlayer, 100, 0, 0, at: 6.0, hsStats, DamagePacket.Of(DamageType.Physical, 100, 100));
            Assert.Equal(60, hitInHitWindow);
            Assert.Equal(100, hitInDotWindow);
            int dotInHitWindow = Game.DamagePlayerNonChaosOverTime(hsPlayer, DamageType.Fire, 100, 2.0, k => hsStats.GetValueOrDefault(k));
            int dotInDotWindow = Game.DamagePlayerNonChaosOverTime(hsPlayer, DamageType.Fire, 100, 6.0, k => hsStats.GetValueOrDefault(k));
            Assert.Equal(100, dotInHitWindow);
            Assert.Equal(60, dotInDotWindow);
        }

        // Berserker Defy Pain: gains Defiance on life loss, heals missing unreserved life before next hit, resets at cap
        var dpPlayer = MakePlayer(3, maxLife: 1000, maxEs: 0);
        var dpStats = new Dictionary<uint, int>
        {
            [Stat.GainDefianceWhenLoseLifeToHitOncePerXMs] = 500,
            [Stat.MissingUnreservedLifePctGainedAsLifeBeforeHitPerDefiance] = 10,
            [Stat.LoseAllDefianceOnReachingXDefiance] = 3,
        };
        Game.RecordDefyPainAfterHitLocked(dpPlayer, 1.0, dpStats);
        Assert.Equal(1, Game.DefianceStacksOf(dpPlayer));
        dpPlayer.PlayerLife = 500; // 500 missing -> 10% * 1 = +50 before hit
        Game.ApplyDefyPainBeforeHitLocked(dpPlayer, 2.0, dpStats);
        Assert.Equal(550u, dpPlayer.PlayerLife);
        Game.RecordDefyPainAfterHitLocked(dpPlayer, 2.0, dpStats);
        Assert.Equal(2, Game.DefianceStacksOf(dpPlayer));
        Game.RecordDefyPainAfterHitLocked(dpPlayer, 3.0, dpStats); // hits 3 -> resets to 0
        Assert.Equal(0, Game.DefianceStacksOf(dpPlayer));
    }

    [Fact]
    public void Auxium_Zerphis_Heart_Fury_of_Nature_Duration_and_StatConditions_work()
    {
        OpenWorld();

        // Auxium: 100 Cold damage on 1000 Life / 200 ES (100% ES threshold = 200) -> 50% of threshold -> strong chill!
        var ailments = new PlayerElementalAilments();
        var coldHit = DamagePacket.Of(DamageType.Cold, 100, 100);
        ailments.Apply(coldHit, coldHit, critical: false, maxLife: 1000, now: 1.0,
            k => k == Stat.ChillAndFreezeDurationBasedOnPctEnergyShield ? 100 : 0, new Random(1), default, maxEs: 200);
        Assert.True(ailments.Magnitude(PlayerElementalAilments.Kind.Chill, 1.0) >= 20);

        // Zerphi's Heart: Chaos damage can ignite, chill, and shock
        var ignSettings = MonsterIgnites.Settings.From([], "spell", k => k == Stat.ChaosDamageCanIgniteChillAndShock ? 1 : 0);
        Assert.True(ignSettings.ChaosCanIgnite);
        Assert.True(ignSettings.CanIgnite(DamagePacket.Of(DamageType.Chaos, 100, 100)));

        // Breath of the Council (Chaos duration) & Allelopathy (Blight secondary duration)
        double chaosDur = SkillDurationModifiers.Seconds(1000, k => k == Stat.ChaosSkillEffectDurationPlusPct ? 40 : 0, _ => 0, SkillDurationModifiers.Kinds.Chaos);
        Assert.Equal(1.4, chaosDur, 5);
        double blightDur = SkillDurationModifiers.Seconds(1000, k => k == Stat.BlightSecondarySkillEffectDurationPlusPct ? 50 : 0, _ => 0,
            SkillDurationModifiers.Kinds.Blight | SkillDurationModifiers.Kinds.Secondary);
        Assert.Equal(1.5, blightDur, 5);

        // StatConditions: new Wave 2 & Wave 3 patterns (Elder/Shaper item count, new state flags)
        var subj = new StatConditions.Subject(
            Flags: new Dictionary<string, bool>
            {
                ["_while_chilled_or_frozen"] = true,
                ["_while_at_max_frenzy_charges"] = true,
                ["_while_two_highest_attributes_equal"] = true,
            },
            Value: key => key switch
            {
                "equipped_elder" => 4,
                "equipped_shaper" => 6,
                _ => 0,
            });
        Assert.Equal(StatConditions.State.Holds, StatConditions.Of("physical_damage_reduction_rating_+%_while_chilled_or_frozen", subj));
        Assert.Equal(StatConditions.State.Holds, StatConditions.Of("attacks_poison_while_at_max_frenzy_charges", subj));
        Assert.Equal(StatConditions.State.Holds, StatConditions.Of("gain_scorching_sapping_brittle_confluxes_while_two_highest_attributes_equal", subj));
        Assert.Equal(20, StatConditions.ApplyRecentAmount("gain_%_of_phys_as_extra_chaos_per_elder_item_equipped", 5, subj));
        Assert.Equal(30, StatConditions.ApplyRecentAmount("elemental_damage_%_to_add_as_chaos_per_shaper_item_equipped", 5, subj));
    }
}
