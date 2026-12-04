using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

public sealed class GoalWave4And6Tests
{
    static void OpenWorld()
    {
        GameData.Open(TestEnvironment.ScratchWorld);
        EffectRules.Enabled = true;
        Game.EnsureEffectKinds();
    }

    [Fact]
    public void Wave4_fx_rules_compile_with_zero_refusals()
    {
        OpenWorld();
        var refused = new Dictionary<string, string>(StringComparer.Ordinal);
        var compiled = FxRules.Compile(GameData.FxRules, (rule, why) => refused[rule] = why);

        string[] expectedRules =
        [
            "command_of_the_pit_arcane_surge",
            "tombfist_intimidate_melee_abyss",
            "tombfist_maim_ranged_abyss",
            "abyss_ranged_blind_on_attack_hit",
            "abyss_ranged_onslaught_on_kill",
            "belt_of_the_deceiver_nearby_intimidate",
            "blasphemers_grasp_cleanse_ailment_flask",
            "flask_use_dispel_elemental_ailments",
            "flask_use_onslaught_chance",
            "eye_of_malice_fire_cold_res_debuff",
        ];

        foreach (string id in expectedRules)
        {
            Assert.False(refused.TryGetValue(id, out string? why), $"Rule '{id}' refused: {why}");
            Assert.Contains(compiled, c => c.Rule == id);
        }
    }

    [Fact]
    public void Focus_while_focused_and_during_focus_conditions_gate_stats()
    {
        OpenWorld();
        var focusedSubject = new StatConditions.Subject
        {
            Flags = new Dictionary<string, bool>
            {
                ["_while_focused"] = true,
                ["_during_focus"] = true,
            },
        };
        var unfocusedSubject = new StatConditions.Subject
        {
            Flags = new Dictionary<string, bool>
            {
                ["_while_focused"] = false,
                ["_during_focus"] = false,
            },
        };

        Assert.Equal(StatConditions.State.Holds, StatConditions.Of("attack_and_cast_speed_+%_while_focused", focusedSubject));
        Assert.Equal(StatConditions.State.Fails, StatConditions.Of("attack_and_cast_speed_+%_while_focused", unfocusedSubject));
        Assert.Equal(StatConditions.State.Holds, StatConditions.Of("evasion_rating_+%_during_focus", focusedSubject));
        Assert.Equal(StatConditions.State.Fails, StatConditions.Of("evasion_rating_+%_during_focus", unfocusedSubject));
        Assert.Equal(StatConditions.State.Holds, StatConditions.Of("gain_vaal_pact_while_focused", focusedSubject));
        Assert.Equal(StatConditions.State.Fails, StatConditions.Of("gain_vaal_pact_while_focused", unfocusedSubject));
    }

    [Fact]
    public void Cowls_override_elemental_resistance_and_Gluttony_zeroes_armour_and_es()
    {
        var cls = new SkillCatalog.ClassInfo(0, 32, 14, 14, "Metadata/Characters/Str/Str", "Metadata/Characters/Str/Str.ao", 50, 40);
        var basePools = CharacterStats.For(cls, 50, new CharacterStats.Bonus(
            Armour: 1500, EnergyShield: 400, Evasion: 600,
            FireResistance: -30, ColdResistance: -30, LightningResistance: -30));
        Assert.True(basePools.Armour > 0);
        Assert.True(basePools.EnergyShield > 0);
        Assert.Equal(-30, basePools.FireResistance);

        var cowlAndGluttony = CharacterStats.For(cls, 50, new CharacterStats.Bonus(
            Armour: 1500, EnergyShield: 400, Evasion: 600,
            FireResistance: -30, ColdResistance: -30, LightningResistance: -30)
        {
            FireResistanceOverride = 75,
            ColdResistanceOverride = 75,
            LightningResistanceOverride = 75,
            NoArmourOrEnergyShield = true,
        });
        Assert.Equal(75, cowlAndGluttony.FireResistance);
        Assert.Equal(75, cowlAndGluttony.ColdResistance);
        Assert.Equal(75, cowlAndGluttony.LightningResistance);
        Assert.Equal(0, cowlAndGluttony.Armour);
        Assert.Equal(0u, cowlAndGluttony.EnergyShield);
        Assert.True(cowlAndGluttony.Evasion > 0);
    }

    [Fact]
    public void Apeps_poison_time_passed_scales_self_poison_duration()
    {
        double normal = IncomingDamagingAilments.SelfDuration(_ => 0, bleed: false);
        double slower = IncomingDamagingAilments.SelfDuration(s => s == Stat.PoisonTimePassedPlusPct ? -50 : 0, bleed: false);
        double bleedUnchanged = IncomingDamagingAilments.SelfDuration(s => s == Stat.PoisonTimePassedPlusPct ? -50 : 0, bleed: true);

        Assert.Equal(1.0, normal, 6);
        Assert.Equal(2.0, slower, 6);
        Assert.Equal(1.0, bleedUnchanged, 6);
    }

    [Fact]
    public void Ravenous_Passion_moves_rage_more_damage_from_attacks_to_spells()
    {
        var hit = DamagePacket.Of(DamageType.Physical, 100, 100);
        Func<uint, int> normalRage = s => s == Stat.AttackDamagePlusPctFinalFromRage ? 30 : 0;
        Func<uint, int> ravenousRage = s => s switch
        {
            Stat.AttackDamagePlusPctFinalFromRage => 30,
            Stat.RageGrantsSpellDamageInstead => 1,
            _ => 0,
        };

        Assert.Equal(130.0, RageStats.ApplyAttack(hit, normalRage).MinTotal, 6);
        Assert.Equal(100.0, RageStats.ApplyAttack(hit, ravenousRage).MinTotal, 6);
        Assert.Equal(1.0, PlayerHitDamage.SpellDamageMore(normalRage, DamageTypeHistory.Fire), 6);
        Assert.Equal(1.3, PlayerHitDamage.SpellDamageMore(ravenousRage, DamageTypeHistory.Fire), 6);
    }

    [Fact]
    public void Azadi_Crest_extreme_luck_doubles_extra_rolls_and_effective_chance()
    {
        Assert.Equal(1, CriticalStrikePolicy.ExtraRolls(1, 0, false, extremeLuck: false));
        Assert.Equal(2, CriticalStrikePolicy.ExtraRolls(1, 0, false, extremeLuck: true));
        Assert.Equal(-2, CriticalStrikePolicy.ExtraRolls(-1, 0, false, extremeLuck: true));

        // 50% base chance: normal lucky = 1 - 0.5^2 = 75%, extreme lucky = 1 - 0.5^3 = 87.5%
        Assert.Equal(7500, CriticalStrikePolicy.EffectiveChance(5000, extraRolls: 1));
        Assert.Equal(8750, CriticalStrikePolicy.EffectiveChance(5000, extraRolls: 2));
        Assert.Equal(1250, CriticalStrikePolicy.EffectiveChance(5000, extraRolls: -2));
    }

    [Fact]
    public void Manabond_low_mana_lightning_penetration_and_Shaper_of_Desolation_cycle_work()
    {
        var skillStats = new Dictionary<uint, int>
        {
            [Stat.DisplayManabondLength] = 1,
            [Stat.ManabondLightningPenetrationPctWhileOnLowMana] = 25,
        };
        var pen = Penetration.Of(new Dictionary<uint, int>(), Program.Stats, attack: false, skill: skillStats);
        Assert.Equal(25, pen.Lightning);
        Assert.Equal(0, pen.Fire);

        var stats0 = new PlainStatMap(new Dictionary<uint, int> { [Stat.ElementalistGainShaperOfDesolationEvery10Seconds] = 1 });
        DynamicScalingStats.ApplyElementalConflux(stats0, now: 1.0);
        Assert.Equal(100, stats0.GetValueOrDefault(Stat.ChanceToFreezePct));
        Assert.Equal(0, stats0.GetValueOrDefault(Stat.ChanceToShockPct));

        var stats5 = new PlainStatMap(new Dictionary<uint, int> { [Stat.ElementalistGainShaperOfDesolationEvery10Seconds] = 1 });
        DynamicScalingStats.ApplyElementalConflux(stats5, now: 5.0);
        Assert.Equal(100, stats5.GetValueOrDefault(Stat.ChanceToShockPct));

        var stats9 = new PlainStatMap(new Dictionary<uint, int> { [Stat.ElementalistGainShaperOfDesolationEvery10Seconds] = 1 });
        DynamicScalingStats.ApplyElementalConflux(stats9, now: 9.0);
        Assert.Equal(100, stats9.GetValueOrDefault(Stat.BaseChanceToIgnitePct));

        var stats13 = new PlainStatMap(new Dictionary<uint, int> { [Stat.ElementalistGainShaperOfDesolationEvery10Seconds] = 1 });
        DynamicScalingStats.ApplyElementalConflux(stats13, now: 13.0);
        Assert.Equal(100, stats13.GetValueOrDefault(Stat.ChanceToFreezePct));
        Assert.Equal(100, stats13.GetValueOrDefault(Stat.ChanceToShockPct));
        Assert.Equal(100, stats13.GetValueOrDefault(Stat.BaseChanceToIgnitePct));
    }

    [Fact]
    public void TargetStateModifiers_applies_Abyssal_Gaze_melee_intimidate_attack_damage_taken()
    {
        var ctx = new TargetStateContext(Spell: false, Secondary: false, Melee: true);
        var state = new TargetStateSnapshot(
            Ignited: false, Burning: false, Chilled: false, Frozen: false, Shocked: false,
            Bleeding: false, PoisonStacks: 0, Scorched: false, Brittle: false, Sapped: false,
            Blinded: false, Cursed: false, Marked: false, Hindered: false, Maimed: false,
            Intimidated: true, Unnerved: false, Taunted: false, Impaled: false, CoveredInAsh: false,
            Withered: false, Stunned: false, Excommunicated: false, HasLightningExposure: false,
            HasEnergyShield: false, LowLife: false, FullLife: true, Rare: false, Unique: false,
            NoEvasion: false, OnConsecratedGround: false, Nearby: true, PresenceSeconds: 0);
        var attacker = new Dictionary<uint, int>
        {
            [Stat.AbyssalGazeMeleeAbyssJewelsNeeded] = 4,
            [Stat.NumberOfMeleeAbyssJewels] = 4,
            [Stat.AbyssalGazeIntimidateYouApplyCausesAttackDamageTakenPlusPctIfEnoughMeleeAbyssJewels] = 10,
        };

        Assert.True(TargetStateModifiers.HasAnyHitModifier(attacker.GetValueOrDefault));
        var eval = TargetStateModifiers.Evaluate(in state, ctx, attacker);
        Assert.Equal(10, eval.GeneralMorePct);
    }
}
