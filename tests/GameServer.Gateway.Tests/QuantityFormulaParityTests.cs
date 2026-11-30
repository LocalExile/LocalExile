using System.Diagnostics;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using Xunit.Abstractions;

namespace GameServer.Gateway.Tests;

public sealed class QuantityFormulaParityTests(ITestOutputHelper output)
{
    static readonly string[] NewQuantityIds =
    [
        "chill_duration_seconds", "shock_duration_seconds", "chill_shock_effect", "freeze_duration_seconds",
        "energy_shield_recharge_delay_seconds", "energy_shield_recharge_base_per_minute",
        "energy_shield_recharge_per_minute", "energy_shield_regeneration_per_minute",
        "stun_effective_damage", "stun_chance", "monster_stun_duration_seconds",
        "player_stun_duration_seconds", "player_block_recovery_seconds",
        "flask_recovery_amount", "flask_recovery_seconds",
        "experience_effective_monster_level", "experience_level_penalty", "monster_experience_from_rarity",
        "monster_base_damage", "monster_damage_+%_from_rarity", "monster_attack_speed_+%_from_rarity",
    ];

    static void LoadWorldFormulas()
    {
        GameData.Open(TestEnvironment.ScratchWorld);
        QuantityHooks.Install();
        Quantities.UseTable = true;
    }

    [Fact]
    public void All_new_quantity_formulas_load_and_compile()
    {
        LoadWorldFormulas();
        foreach (string id in NewQuantityIds)
        {
            Assert.True(Quantities.Active(id), $"Expected active formula for {id}");
            Assert.False(string.IsNullOrWhiteSpace(Quantities.Text(id)), $"Expected expression for {id}");
        }
        Assert.NotNull(MonsterElementalAilments.EffectivenessFormula);
        Assert.NotNull(MonsterElementalAilments.FreezeDurationFormula);
        Assert.NotNull(EnergyShield.DelayFormula);
        Assert.NotNull(EnergyShield.BaseRechargeFormula);
        Assert.NotNull(EnergyShield.RechargeFormula);
        Assert.NotNull(EnergyShield.RegenFormula);
        Assert.NotNull(PlayerHitRecovery.EffectiveDamageFormula);
        Assert.NotNull(PlayerHitRecovery.StunDurationFormula);
        Assert.NotNull(PlayerHitRecovery.BlockDurationFormula);
        Assert.NotNull(FlaskRecovery.AmountFormula);
        Assert.NotNull(FlaskRecovery.SecondsFormula);
        Assert.NotNull(Progression.EffectiveMonsterLevelFormula);
        Assert.NotNull(Progression.LevelPenaltyFormula);
        Assert.NotNull(Progression.RarityMultiplierFormula);
    }

    [Fact]
    public void Non_damaging_ailment_formulas_match_code_on_one_million_cases()
    {
        LoadWorldFormulas();
        const int cases = 1_000_000;
        var rng = new Random(101);
        var damages = new double[cases];
        var thresholds = new double[cases];
        var mods = new double[cases];
        var caps = new int[cases];
        var mins = new int[cases];
        for (int i = 0; i < cases; i++)
        {
            damages[i] = i % 25 == 0 ? 0 : rng.NextDouble() * 50_000;
            thresholds[i] = i % 40 == 0 ? 0 : 1 + rng.NextDouble() * 100_000;
            mods[i] = rng.NextDouble() * 3.5;
            caps[i] = rng.Next(0, 2) == 0 ? 30 : 50 + rng.Next(0, 56);
            mins[i] = i % 5 == 0 ? rng.Next(0, 25) : 0;
        }

        var codeEffects = new int[cases];
        var codeFreezes = new double[cases];
        Quantities.UseTable = false;
        var swCode = Stopwatch.StartNew();
        for (int i = 0; i < cases; i++)
        {
            codeEffects[i] = MonsterElementalAilments.Effectiveness(damages[i], thresholds[i], mods[i], caps[i], mins[i]);
            codeFreezes[i] = MonsterElementalAilments.FreezeBaseDuration(damages[i], thresholds[i]);
        }
        swCode.Stop();

        Quantities.UseTable = true;
        var swTable = Stopwatch.StartNew();
        for (int i = 0; i < cases; i++)
        {
            int actualEffect = MonsterElementalAilments.Effectiveness(damages[i], thresholds[i], mods[i], caps[i], mins[i]);
            double actualFreeze = MonsterElementalAilments.FreezeBaseDuration(damages[i], thresholds[i]);
            if (actualEffect != codeEffects[i])
                Assert.Fail($"chill_shock_effect mismatch at {i}: code={codeEffects[i]} table={actualEffect}");
            if (actualFreeze != codeFreezes[i])
                Assert.Fail($"freeze_duration_seconds mismatch at {i}: code={codeFreezes[i]} table={actualFreeze}");
        }
        swTable.Stop();
        output.WriteLine($"Ailments ({cases:N0} cases x2): code={swCode.ElapsedMilliseconds}ms, table={swTable.ElapsedMilliseconds}ms");
    }

    [Fact]
    public void Energy_shield_recharge_and_regen_match_code_on_200k_cases()
    {
        LoadWorldFormulas();
        const int cases = 200_000;
        var rng = new Random(202);
        var maxes = new uint[cases];
        var stats = new int[cases][];
        for (int i = 0; i < cases; i++)
        {
            maxes[i] = (uint)rng.Next(0, 30_000);
            stats[i] =
            [
                rng.Next(-120, 250), // delay-%
                rng.Next(-120, 300), // recharge rate+%
                rng.Next(-120, 200), // recovery rate+%
                rng.Next(0, 5) == 0 ? 1 : 0, // wicked ward
                rng.Next(0, 5) == 0 ? 1 : 0, // eldritch battery
                rng.Next(0, 10) == 0 ? 1 : 0, // blocked
                rng.Next(0, 6000), // flat/min
                rng.Next(0, 300), // flat/sec
                rng.Next(0, 1500), // pct/min
                rng.Next(-120, 250), // regen rate+%
            ];
        }

        double[] dCode = new double[cases], bCode = new double[cases], rCode = new double[cases], gCode = new double[cases];
        Func<uint, int> MakeGet(int[] s) => key => key switch
        {
            Stat.EnergyShieldDelayMinusPct => s[0],
            Stat.EnergyShieldRechargeRatePlusPct => s[1],
            Stat.EnergyShieldRecoveryRatePlusPct => s[2],
            Stat.KeystoneWickedWard => s[3],
            Stat.KeystoneEldritchBattery => s[4],
            Stat.KeystoneGhostReaver => s[5],
            Stat.BaseEnergyShieldRegenerationRatePerMinute => s[6],
            Stat.EnergyShieldRegenerationRatePerSecond => s[7],
            Stat.BaseEnergyShieldRegenerationRatePerMinutePct => s[8],
            Stat.EnergyShieldRegenerationRatePlusPct => s[9],
            _ => 0,
        };

        Quantities.UseTable = false;
        var swCode = Stopwatch.StartNew();
        for (int i = 0; i < cases; i++)
        {
            var get = MakeGet(stats[i]);
            dCode[i] = EnergyShield.Delay(get);
            bCode[i] = EnergyShield.BaseRechargePerMinute(maxes[i], get);
            rCode[i] = EnergyShield.RechargePerMinute(maxes[i], get);
            gCode[i] = EnergyShield.RegenPerMinute(maxes[i], get);
        }
        swCode.Stop();

        Quantities.UseTable = true;
        var swTable = Stopwatch.StartNew();
        for (int i = 0; i < cases; i++)
        {
            var get = MakeGet(stats[i]);
            Assert.Equal(dCode[i], EnergyShield.Delay(get));
            Assert.Equal(bCode[i], EnergyShield.BaseRechargePerMinute(maxes[i], get));
            Assert.Equal(rCode[i], EnergyShield.RechargePerMinute(maxes[i], get));
            Assert.Equal(gCode[i], EnergyShield.RegenPerMinute(maxes[i], get));
        }
        swTable.Stop();
        output.WriteLine($"EnergyShield ({cases:N0} cases x4): code={swCode.ElapsedMilliseconds}ms, table={swTable.ElapsedMilliseconds}ms");
    }

    [Fact]
    public void Stun_formulas_match_code_on_one_million_hit_cases_and_200k_recovery_cases()
    {
        LoadWorldFormulas();
        const int hitCases = 1_000_000;
        var rng = new Random(303);
        var damages = new double[hitCases];
        var physShares = new double[hitCases];
        var melees = new bool[hitCases];
        var thresholds = new double[hitCases];
        var reductions = new int[hitCases];
        var guaranteeds = new bool[hitCases];
        for (int i = 0; i < hitCases; i++)
        {
            damages[i] = i % 30 == 0 ? 0 : rng.NextDouble() * 50_000;
            physShares[i] = rng.NextDouble();
            melees[i] = rng.Next(0, 2) == 0;
            thresholds[i] = 1 + rng.NextDouble() * 100_000;
            reductions[i] = rng.Next(-50, 180);
            guaranteeds[i] = i % 20 == 0;
        }

        var codeDmg = new double[hitCases];
        var codeChance = new double[hitCases];
        Quantities.UseTable = false;
        var swCode = Stopwatch.StartNew();
        for (int i = 0; i < hitCases; i++)
        {
            codeDmg[i] = HitReaction.StunningDamage(damages[i], physShares[i], melees[i]);
            codeChance[i] = HitReaction.Chance(new StunHit(codeDmg[i], reductions[i], Guaranteed: guaranteeds[i]), thresholds[i]);
        }
        swCode.Stop();

        Quantities.UseTable = true;
        var swTable = Stopwatch.StartNew();
        for (int i = 0; i < hitCases; i++)
        {
            double actualDmg = HitReaction.StunningDamage(damages[i], physShares[i], melees[i]);
            double actualChance = HitReaction.Chance(new StunHit(actualDmg, reductions[i], Guaranteed: guaranteeds[i]), thresholds[i]);
            if (actualDmg != codeDmg[i])
                Assert.Fail($"stun_effective_damage mismatch at {i}: code={codeDmg[i]} table={actualDmg}");
            if (actualChance != codeChance[i])
                Assert.Fail($"stun_chance mismatch at {i}: code={codeChance[i]} table={actualChance}");
        }
        swTable.Stop();
        output.WriteLine($"Monster stun ({hitCases:N0} cases x2): code={swCode.ElapsedMilliseconds}ms, table={swTable.ElapsedMilliseconds}ms");

        // Player stun & block duration + chance (200k cases)
        const int recCases = 200_000;
        var durIncs = new int[recCases];
        var recIncs = new int[recCases];
        var speeds = new double[recCases];
        var pMelees = new bool[recCases];
        for (int i = 0; i < recCases; i++)
        {
            durIncs[i] = rng.Next(-120, 300);
            recIncs[i] = rng.Next(-120, 300);
            speeds[i] = i % 50 == 0 ? 0 : 0.25 + rng.NextDouble() * 2.5;
            pMelees[i] = rng.Next(0, 2) == 0;
        }
        var pStunCode = new float[recCases];
        var pBlockCode = new float[recCases];
        var pChanceCode = new double[recCases];
        Quantities.UseTable = false;
        for (int i = 0; i < recCases; i++)
        {
            int d = durIncs[i], r = recIncs[i];
            Func<uint, int> get = k => k switch
            {
                Stat.StunDurationOnSelfPlusPct => d,
                Stat.StunRecoveryPlusPct => r,
                Stat.VirtualBlockRecoveryPlusPct => r,
                Stat.StunThresholdPlusPct => d,
                _ => 0,
            };
            pStunCode[i] = PlayerHitRecovery.Duration(get, speeds[i], pMelees[i]);
            pBlockCode[i] = PlayerHitRecovery.BlockDuration(get, speeds[i]);
            pChanceCode[i] = PlayerHitRecovery.Chance((int)(damages[i] % 5000), 4000, get,
                new PlayerHitRecovery.HitContext(pMelees[i], physShares[i]));
        }
        Quantities.UseTable = true;
        for (int i = 0; i < recCases; i++)
        {
            int d = durIncs[i], r = recIncs[i];
            Func<uint, int> get = k => k switch
            {
                Stat.StunDurationOnSelfPlusPct => d,
                Stat.StunRecoveryPlusPct => r,
                Stat.VirtualBlockRecoveryPlusPct => r,
                Stat.StunThresholdPlusPct => d,
                _ => 0,
            };
            Assert.Equal(pStunCode[i], PlayerHitRecovery.Duration(get, speeds[i], pMelees[i]));
            Assert.Equal(pBlockCode[i], PlayerHitRecovery.BlockDuration(get, speeds[i]));
            Assert.Equal(pChanceCode[i], PlayerHitRecovery.Chance((int)(damages[i] % 5000), 4000, get,
                new PlayerHitRecovery.HitContext(pMelees[i], physShares[i])));
        }
    }

    [Fact]
    public void Flask_recovery_formulas_match_code_on_200k_cases()
    {
        LoadWorldFormulas();
        const int cases = 200_000;
        var rng = new Random(404);
        var flasks = new Flasks.Flask[cases];
        var items = new Item[cases];
        var locals = new Dictionary<uint, int>[cases];
        var charStats = new int[cases][];
        var lives = new uint[cases];
        for (int i = 0; i < cases; i++)
        {
            flasks[i] = new Flasks.Flask(rng.Next(0, 3000), rng.Next(0, 1500), 1 + rng.NextDouble() * 8, 10, 30);
            items[i] = new Item(1, [], 0) { Quality = (byte)rng.Next(0, 31) };
            locals[i] = new Dictionary<uint, int>
            {
                [Stat.LocalFlaskAmountToRecoverPlusPct] = rng.Next(-50, 120),
                [Stat.LocalFlaskLifeToRecoverPlusPct] = rng.Next(-30, 80),
                [Stat.LocalFlaskManaToRecoverPlusPct] = rng.Next(-30, 80),
                [Stat.LocalFlaskDurationPlusPct] = rng.Next(-50, 100),
                [Stat.LocalFlaskRecoverySpeedPlusPct] = rng.Next(-40, 100),
                [Stat.LocalFlaskEffectPlusPct] = rng.Next(-30, 70),
                [Stat.LocalFlaskRecoveryAmountPctToRecoverInstantly] = i % 4 == 0 ? 50 : 0,
                [Stat.LocalFlaskRecoversInstantly] = i % 15 == 0 ? 1 : 0,
                [Stat.LocalFlaskAmountToRecoverPlusPctWhenOnLowLife] = i % 3 == 0 ? 135 : 0,
            };
            charStats[i] =
            [
                rng.Next(-30, 150), rng.Next(-30, 150), rng.Next(-30, 100),
                rng.Next(-30, 150), rng.Next(-30, 150), rng.Next(-30, 150),
                rng.Next(-30, 100), rng.Next(-30, 100),
            ];
            lives[i] = (uint)rng.Next(1, 4001);
        }

        Func<uint, int> MakeChar(int[] s) => k => k switch
        {
            Stat.FlaskLifeToRecoverPlusPct => s[0],
            Stat.FlaskManaToRecoverPlusPct => s[1],
            Stat.FlaskLifeAndManaToRecoverPlusPct => s[2],
            Stat.FlaskRecoverySpeedPlusPct => s[3],
            Stat.FlaskLifeRecoveryRatePlusPct => s[4],
            Stat.FlaskManaRecoveryRatePlusPct => s[5],
            Stat.FlaskDurationPlusPct => s[6],
            Stat.FlaskEffectPlusPct => s[7],
            _ => 0,
        };

        var expected = new FlaskRecovery.Use[cases];
        Quantities.UseTable = false;
        var swCode = Stopwatch.StartNew();
        for (int i = 0; i < cases; i++)
            expected[i] = FlaskRecovery.For(flasks[i], items[i], locals[i], MakeChar(charStats[i]), lives[i], 4000);
        swCode.Stop();

        Quantities.UseTable = true;
        var swTable = Stopwatch.StartNew();
        for (int i = 0; i < cases; i++)
        {
            var actual = FlaskRecovery.For(flasks[i], items[i], locals[i], MakeChar(charStats[i]), lives[i], 4000);
            Assert.Equal(expected[i], actual);
        }
        swTable.Stop();
        output.WriteLine($"FlaskRecovery ({cases:N0} cases): code={swCode.ElapsedMilliseconds}ms, table={swTable.ElapsedMilliseconds}ms");
    }

    [Fact]
    public void Experience_and_monster_damage_formulas_match_code_across_all_levels_and_rarities()
    {
        LoadWorldFormulas();
        var rarities = new[] { MonsterRarity.Normal, MonsterRarity.Magic, MonsterRarity.Rare, MonsterRarity.Unique };

        // All 100 x 100 player/monster levels x 4 rarities
        var xpCode = new uint[100 * 100 * 4];
        var penCode = new double[100 * 100];
        var effCode = new double[100];
        Quantities.UseTable = false;
        for (int m = 1; m <= 100; m++) effCode[m - 1] = Progression.EffectiveMonsterLevel(m);
        int idx = 0;
        for (int p = 1; p <= 100; p++)
        for (int m = 1; m <= 100; m++)
        {
            penCode[(p - 1) * 100 + (m - 1)] = Progression.LevelPenalty(p, m);
            foreach (var r in rarities)
                xpCode[idx++] = Progression.MonsterExperience(1000 + m * 50, 125, r, p, m);
        }

        Quantities.UseTable = true;
        for (int m = 1; m <= 100; m++) Assert.Equal(effCode[m - 1], Progression.EffectiveMonsterLevel(m));
        idx = 0;
        for (int p = 1; p <= 100; p++)
        for (int m = 1; m <= 100; m++)
        {
            Assert.Equal(penCode[(p - 1) * 100 + (m - 1)], Progression.LevelPenalty(p, m));
            foreach (var r in rarities)
                Assert.Equal(xpCode[idx++], Progression.MonsterExperience(1000 + m * 50, 125, r, p, m));
        }

        // Monster rarity attack factors
        var rarityCode = new (double, double)[rarities.Length];
        Quantities.UseTable = false;
        for (int i = 0; i < rarities.Length; i++) rarityCode[i] = MonsterCatalog.RarityAttack(rarities[i]);
        Quantities.UseTable = true;
        for (int i = 0; i < rarities.Length; i++) Assert.Equal(rarityCode[i], MonsterCatalog.RarityAttack(rarities[i]));

        // monster_base_damage & monster_stun_duration_seconds direct parity (200k random cases each)
        var rng = new Random(505);
        var dmgFormula = Quantities.For("monster_base_damage", ["column", "multiplier", "attack_ms", "ignores_attack_speed", "level"], inDoubles: true);
        Assert.NotNull(dmgFormula);
        var stunDurFormula = Quantities.For("monster_stun_duration_seconds", ["base_seconds", "duration_increased", "final_duration_pct", "melee", "target_recovery"], inDoubles: true);
        Assert.NotNull(stunDurFormula);
        for (int i = 0; i < 200_000; i++)
        {
            double col = 1 + rng.NextDouble() * 2000;
            int mult = rng.Next(20, 400);
            int atkMs = rng.Next(500, 3000);
            bool ign = rng.Next(0, 4) == 0;
            int lvl = rng.Next(1, 101);
            double codeDmg = col * mult / 100.0 * (ign ? 1 : atkMs / 1000.0);
            Assert.Equal(codeDmg, Quantities.RunDouble(dmgFormula, codeDmg, [col, mult, atkMs, ign ? 1 : 0, lvl]));

            double baseSec = i % 3 == 0 ? 0 : 0.2 + rng.NextDouble();
            int durInc = rng.Next(-120, 300);
            int finalPct = rng.Next(-120, 200);
            bool melee = rng.Next(0, 2) == 0;
            int targetRec = rng.Next(-120, 300);
            double codeDur = (baseSec > 0 ? baseSec : 0.35)
                * Math.Max(0, 1 + durInc / 100.0)
                * Math.Max(0, 1 + finalPct / 100.0)
                * (melee ? 1.5 : 1) / Math.Max(0.01, 1 + targetRec / 100.0);
            Assert.Equal(codeDur, Quantities.RunDouble(stunDurFormula, codeDur, [baseSec, durInc, finalPct, melee ? 1 : 0, targetRec]));
        }

        // Live formula override & broken-formula fallback
        try
        {
            Quantities.Set("chill_shock_effect", "42");
            Assert.Equal(42, MonsterElementalAilments.Effectiveness(10, 1000, 1, 50));
            Quantities.Set("chill_shock_effect", "invalid + + syntax");
            Assert.Equal(37, MonsterElementalAilments.Effectiveness(500, 1000, 1, 50));
        }
        finally
        {
            Quantities.Set("chill_shock_effect", null);
        }
    }
}
