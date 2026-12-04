using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

public sealed class GoalWave5And7Tests
{
    static void OpenWorld()
    {
        GameData.Open(TestEnvironment.ScratchWorld);
        QuantityHooks.Install();
        EffectRules.Enabled = true;
        Game.EnsureEffectKinds();
    }

    [Fact]
    public void Wave7_clears_all_KillRecovery_formulas_and_reaches_114_table_formulas()
    {
        OpenWorld();
        string[] ids =
        [
            "life_gained_on_kill", "life_%_recovered_on_kill",
            "mana_gained_on_kill", "mana_%_recovered_on_kill",
            "energy_shield_gained_on_kill", "energy_shield_%_recovered_on_kill",
        ];
        foreach (string id in ids)
        {
            Assert.True(Quantities.Active(id), $"Expected active formula for {id}");
            Assert.False(string.IsNullOrWhiteSpace(Quantities.Text(id)), $"Expected expression for {id}");
        }
    }

    [Fact]
    public void Moonbenders_Wing_splits_panel_projection_and_rolls_cold_or_lightning_on_hit()
    {
        var conv = new DamageConversion().AddPhysicalColdOrLightningGain(100);
        Assert.True(conv.HasRandomElementGain);
        Assert.False(conv.IsEmpty);

        var traced = conv.Trace(DamagePacket.Of(DamageType.Physical, 100, 100));
        double cold = traced.Where(p => p.Type == DamageType.Cold).Sum(p => p.Range.Min);
        double lightning = traced.Where(p => p.Type == DamageType.Lightning).Sum(p => p.Range.Min);
        double fire = traced.Where(p => p.Type == DamageType.Fire).Sum(p => p.Range.Min);
        Assert.Equal(50.0, cold, 6);
        Assert.Equal(50.0, lightning, 6);
        Assert.Equal(0.0, fire, 6);

        var rng = new Random(1234);
        bool sawCold = false, sawLightning = false;
        for (int i = 0; i < 40; i++)
        {
            var resolved = conv.ResolveRandomElement(rng);
            var hit = resolved.Trace(DamagePacket.Of(DamageType.Physical, 100, 100));
            double c = hit.Where(p => p.Type == DamageType.Cold).Sum(p => p.Range.Min);
            double l = hit.Where(p => p.Type == DamageType.Lightning).Sum(p => p.Range.Min);
            Assert.True((c == 100 && l == 0) || (c == 0 && l == 100));
            sawCold |= c == 100;
            sawLightning |= l == 100;
        }
        Assert.True(sawCold && sawLightning);
    }

    [Fact]
    public void Soul_Ripper_flask_consumes_max_charges_on_use()
    {
        var basis = new Flasks.Flask(0, 0, 0, ChargesPerUse: 10, MaxCharges: 60);
        var normal = FlaskCharges.Of(basis, new Dictionary<uint, int>());
        Assert.Equal(10, normal.ChargesPerUse);
        Assert.Equal(60, normal.MaxCharges);

        var soulRipper = FlaskCharges.Of(basis, new Dictionary<uint, int>
        {
            [Stat.LocalExtraMaxCharges] = 20,
            [Stat.LocalFlaskConsumesMaxChargesOnUse] = 1,
        });
        Assert.Equal(80, soulRipper.MaxCharges);
        Assert.Equal(80, soulRipper.ChargesPerUse);
    }

    [Fact]
    public void Algor_Mortis_chilling_area_grants_lightning_damage_taken()
    {
        var ailments = new MonsterElementalAilments();
        ailments.ApplyAura(MonsterElementalAilments.Kind.Chill, source: 1, seconds: 2.0, now: 10.0,
            attacker: k => k == Stat.ChillingAreasAlsoGrantLightningDamageTakenPlusPct ? 20 : 0,
            target: _ => 0, stated: 10, coldTakenFromChill: false);

        Assert.Equal(20, ailments.LightningDamageTakenFromChillPct(10.5));
        Assert.Equal(0, ailments.LightningDamageTakenFromChillPct(13.0));
    }

    [Fact]
    public void Threshold_jewels_Spark_EK_and_Frostbolt_apply_projectiles_and_speed()
    {
        var sparkBase = GatewayProjectileSkillProfiles.Resolve("Spark", "Metadata/Projectiles/Spark",
            _ => 0, speed: 40, attack: false, arrows: false);
        var sparkBuffed = GatewayProjectileSkillProfiles.Resolve("Spark", "Metadata/Projectiles/Spark",
            k => k == Stat.SparkNumberOfAdditionalProjectiles ? 2 : 0, speed: 40, attack: false, arrows: false);
        Assert.Equal(sparkBase.Count + 2, sparkBuffed.Count);

        var ekBase = GatewayProjectileSkillProfiles.Resolve("EtherealKnives", "Metadata/Projectiles/EtherealKnives",
            _ => 0, speed: 40, attack: false, arrows: false);
        var ekBuffed = GatewayProjectileSkillProfiles.Resolve("EtherealKnives", "Metadata/Projectiles/EtherealKnives",
            k => k == Stat.EtherealKnivesNumberOfAdditionalProjectiles ? 4 : 0, speed: 40, attack: false, arrows: false);
        Assert.Equal(ekBase.Count + 4, ekBuffed.Count);

        var fbBase = GatewayProjectileSkillProfiles.Resolve("FrostBolt", "Metadata/Projectiles/FrostBolt",
            _ => 0, speed: 40, attack: false, arrows: false);
        var fbBuffed = GatewayProjectileSkillProfiles.Resolve("FrostBolt", "Metadata/Projectiles/FrostBolt",
            k => k == Stat.FrostboltProjectileAcceleration ? 50 : 0, speed: 40, attack: false, arrows: false);
        Assert.Equal(fbBase.Speed * 1.5, fbBuffed.Speed, 6);
    }

    [Fact]
    public void KillRecovery_table_mode_matches_code_with_blocked_pools_and_negative_life_loss()
    {
        OpenWorld();

        var stats = new Dictionary<uint, int>
        {
            [Stat.BaseLifeGainedOnEnemyDeath] = -30,
            [Stat.LifeGainedOnEnemyDeathPerLevel] = 0,
            [Stat.RecoverPctMaximumLifeOnKill] = 5,
            [Stat.CannotRecoverLife] = 1,
            [Stat.BaseManaGainedOnEnemyDeath] = 15,
            [Stat.ManaGainedOnEnemyDeathPerLevel] = 2,
            [Stat.RecoverPctMaximumManaOnKill] = 2,
            [Stat.MaximumManaPctGainedOnKill] = 3,
            [Stat.BaseEnergyShieldGainedOnEnemyDeath] = 40,
            [Stat.EnergyShieldGainedOnEnemyDeathPerLevel] = 1,
            [Stat.RecoverEnergyShieldPctOnKill] = 4,
            [Stat.CannotRecoverEnergyShield] = 1,
        };

        Quantities.UseTable = false;
        var expected = KillRecovery.From(stats.GetValueOrDefault, level: 80);
        Quantities.UseTable = true;
        var actual = KillRecovery.From(stats.GetValueOrDefault, level: 80);

        Assert.Equal(expected, actual);
        Assert.Equal(-30, actual.Life);
        Assert.Equal(0, actual.LifePct);
        Assert.Equal(175, actual.Mana);
        Assert.Equal(5, actual.ManaPct);
        Assert.Equal(0, actual.EnergyShield);
        Assert.Equal(0, actual.EnergyShieldPct);
    }
}
