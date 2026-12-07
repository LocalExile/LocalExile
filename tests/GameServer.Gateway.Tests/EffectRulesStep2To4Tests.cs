namespace GameServer.Gateway.Tests;

public sealed class EffectRulesStep2To4Tests
{
    [Fact]
    public void Compiled_effect_rules_and_active_actor_sets_match_legacy_and_preserve_spell_power_charges()
    {
        var rules = ItemEffectRules.Current;
        Assert.True(rules.HasConditionalKillRecovery);
        Assert.True(rules.HasBlockRecoveryRules);
        Assert.NotEmpty(rules.BlockRecoveryRules);
        Assert.NotEmpty(rules.BlockBuffRules);
        Assert.NotEmpty(rules.BlockDebuffRules);
        Assert.NotEmpty(rules.NearbyEnemyKillBuffRules);

        // Regression: unholy_might_on_block fallback duration matches retail 3.29 (3 seconds, not 4).
        var unholyOnBlock = Assert.Single(rules.BlockBuffRules,
            r => r.Stat == Stat.ChanceToGainUnholyMightOnBlockPct && r.Buff == ItemEffectRules.BlockBuffKind.UnholyMight);
        Assert.Equal(3.0, unholyOnBlock.Seconds);

        // Per-actor active-rule compilation caches empty actors and tracks player stat changes.
        var empty = new PlainStatMap([]);
        var inactive = rules.CompileActor(ItemEffectRules.Actor.Player, empty);
        Assert.False(inactive.AnyCharge);
        Assert.Same(inactive, rules.CompileActor(ItemEffectRules.Actor.Player, empty));

        var withKillCharge = new PlainStatMap(new Dictionary<uint, int> { [Stat.AddFrenzyChargeOnKillPctChance] = 100 });
        var active = rules.CompileActor(ItemEffectRules.Actor.Player, withKillCharge);
        Assert.True(active.AnyCharge);
        Assert.Single(active.Kill, r => r.Stat == Stat.AddFrenzyChargeOnKillPctChance);
        Assert.True(rules.MatchesPlayer(active, withKillCharge));
        Assert.False(rules.MatchesPlayer(active, empty));

        // Regression: ChargeSession active-rule early return must still grant GainXPowerChargesOnCastingASpell.
        var spellStats = new Dictionary<uint, int> { [Stat.GainXPowerChargesOnCastingASpell] = 1 };
        var spellActive = rules.CompileActor(ItemEffectRules.Actor.Player, new PlainStatMap(spellStats));
        var spellCast = new ChargeEvent.SkillUse(Vaal: false, Curse: false, Trap: false, Spell: true);
        Assert.Empty(spellActive.For(spellCast));
        var chargeSession = new ChargeSession();
        chargeSession.Observe(spellStats.GetValueOrDefault);
        chargeSession.Enqueue(spellCast);
        var step = chargeSession.StepWithActiveRules(
            now: 1.0,
            stats: spellStats.GetValueOrDefault,
            weapon: () => default,
            alive: true,
            moving: false,
            inTown: false,
            rng: new Random(7),
            mineDetonatedRecently: false,
            channelling: false,
            activeRules: spellActive);
        Assert.True(step.CountsChanged);
        Assert.Equal(1, chargeSession.Effective(ChargeType.Power));

        // Conditional kill recovery + loss-on-kill parity between compiled world rules and legacy fallback.
        var killStats = new Dictionary<uint, int>
        {
            [Stat.LifeGainedOnKillingIgnitedEnemies] = 15,
            [Stat.RecoverPctMaximumLifeOnKillingChilledEnemy] = 3,
            [Stat.GainXEnergyShieldOnKillingShockedEnemy] = 25,
            [Stat.RecoverXManaOnKillingFrozenEnemy] = 12,
            [Stat.RecoverPctMaximumLifeOnKillingPoisonedEnemy] = 4,
            [Stat.RecoverPermyriadMaximumLifePerPoisonOnEnemyOnKill] = 50,
            [Stat.RecoverPctMaximumLifeOnKillingCursedEnemy] = 5,
            [Stat.RecoverPctMaximumEnergyShieldOnKillingCursedEnemy] = 6,
            [Stat.LifeGainedOnKillPerWitherStackOnSlainEnemyPct] = 2,
            [Stat.MaximumLifePctLostOnKill] = 7,
            [Stat.MaximumEnergyShieldPctLostOnKill] = 8,
        };
        var viaRules = KillRecovery.From(killStats.GetValueOrDefault, 50, rules);
        var viaFallback = KillRecovery.From(killStats.GetValueOrDefault, 50, null);
        Assert.Equal(viaFallback, viaRules);
        Assert.Equal(4, viaRules.When.PoisonedLifePct);
        Assert.Equal(50, viaRules.When.LifePermyriadPerPoison);
        Assert.Equal(5, viaRules.When.CursedLifePct);
        Assert.Equal(6, viaRules.When.CursedEnergyShieldPct);
        Assert.Equal(2, viaRules.When.LifePctPerWither);
        Assert.Equal(7, viaRules.LifeLossPct);
        Assert.Equal(8, viaRules.EnergyShieldLossPct);
    }
}
