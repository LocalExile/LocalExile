using System.Text;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Storage;

namespace GameServer.Gateway.Tests;

[Collection("Gateway")]
public sealed class FxQuantitiesParityTests : IDisposable
{
    const int Trials = 10_000;
    readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"fx-parity-{Guid.NewGuid():N}");

    public FxQuantitiesParityTests()
    {
        Directory.CreateDirectory(_tempDir);
        Quantities.Reset();
    }

    public void Dispose()
    {
        Quantities.Reset();
        try { Directory.Delete(_tempDir, recursive: true); } catch (IOException) { }
    }

    sealed record QuantityRow(string Id, string FormulaMode, string Takes, string Origin, string Note, string Expression);

    Dictionary<string, QuantityRow> LoadShippedQuantities()
    {
        using var db = SqlUpdater.Open(Path.Combine(_tempDir, "world.db"));
        SqlUpdater.Update(db, "world", Path.Combine(Directory.GetCurrentDirectory(), "sql"), _ => { });
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT id, formula, takes, coalesce(origin, ''), note, coalesce(expression, '') FROM fx_quantities ORDER BY id";
        using var reader = cmd.ExecuteReader();
        var rows = new Dictionary<string, QuantityRow>(StringComparer.Ordinal);
        while (reader.Read())
        {
            string id = reader.GetString(0);
            rows[id] = new(id, reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4), reader.GetString(5));
        }
        return rows;
    }

    static string StripParentheticals(string text)
    {
        var sb = new StringBuilder(text.Length);
        int depth = 0;
        foreach (char c in text)
        {
            if (c == '(') { depth++; continue; }
            if (c == ')') { if (depth > 0) depth--; continue; }
            if (depth == 0) sb.Append(c);
        }
        return sb.ToString();
    }

    static string[] ParseTakesNames(string takes)
    {
        var names = new List<string> { "code" };
        string rest = StripParentheticals(takes).Trim();
        int semi = rest.IndexOf(';');
        if (semi >= 0) rest = rest[(semi + 1)..];
        foreach (string part in rest.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (part.Length > 0 && part != "code") names.Add(part);
        }
        return [.. names];
    }

    static IDisposable ActivateAll(Dictionary<string, QuantityRow> rows)
    {
        var map = rows.ToDictionary(kv => kv.Key, kv => kv.Value.Expression, StringComparer.Ordinal);
        Quantities.Validate(map);
        return Quantities.SetScoped(map);
    }

    static Func<uint, int> DictGetter(Dictionary<uint, int> d) => k => d.GetValueOrDefault(k);

    [Fact]
    public void All_fx_quantities_rows_keep_default_code_mode_and_compile_in_both_modes()
    {
        var rows = LoadShippedQuantities();
        Assert.True(rows.Count >= 350, $"Expected >= 350 shipped fx_quantities rows on main, got {rows.Count}");

        foreach (var row in rows.Values)
        {
            Assert.False(string.IsNullOrWhiteSpace(row.Id));
            Assert.Equal("code", row.FormulaMode);
            Assert.False(string.IsNullOrWhiteSpace(row.Note));
            Assert.False(string.IsNullOrWhiteSpace(row.Origin));
            Assert.False(string.IsNullOrWhiteSpace(row.Expression));

            Formula.ValidateSyntax(row.Expression, row.Id);
            string[] names = ParseTakesNames(row.Takes);
            Assert.Equal("code", names[0]);

            var dec = Formula.Compile(row.Expression, names, inDoubles: false);
            var dbl = Formula.Compile(row.Expression, names, inDoubles: true);
            Assert.NotNull(dec);
            Assert.NotNull(dbl);
        }
    }

    [Fact]
    public void DamageModel_formulas_match_code_over_10000_trials()
    {
        var rows = LoadShippedQuantities();
        var rng = new Random(101);

        var critInputs = new (int BasePermyriad, long Increased, int Damage, int Multiplier)[Trials];
        var suppressInputs = new (int Chance, bool Lucky, bool Unlucky, int Damage, int Effect)[Trials];
        var resInputs = new (int Res, int MaxRes, int EffectiveRes, int Damage, double DotDamage)[Trials];
        var hitInputs = new (int Evasion, int Accuracy, int Armour, int PhysDmg, int AddRed)[Trials];

        for (int i = 0; i < Trials; i++)
        {
            critInputs[i] = (rng.Next(0, 1200), rng.Next(-120, 800), rng.Next(-10, 50_000), rng.Next(-50, 600));
            suppressInputs[i] = (rng.Next(-10, 130), (i & 1) == 0, i % 5 == 0, rng.Next(-10, 50_000), rng.Next(-10, 80));
            resInputs[i] = (rng.Next(-250, 150), rng.Next(50, 95), rng.Next(-250, 95), rng.Next(-10, 50_000), (i == 0 ? -5.0 : rng.NextDouble() * 50_000));
            hitInputs[i] = (rng.Next(0, 80_000), rng.Next(0, 20_000), rng.Next(0, 100_000), rng.Next(-5, 25_000), rng.Next(-10, 95));
        }

        var expCritChance = new int[Trials];
        var expCritDamage = new int[Trials];
        var expSuppressChance = new double[Trials];
        var expSuppressDamage = new int[Trials];
        var expBlockChance = new double[Trials];
        var expCappedRes = new int[Trials];
        var expOvercapRes = new int[Trials];
        var expMitRounded = new int[Trials];
        var expMitDot = new double[Trials];
        var expMitBy = new double[Trials];
        var expHitChance = new int[Trials];
        var expEvadeChance = new int[Trials];
        var expArmourPdr = new int[Trials];
        var expMitPhys = new int[Trials];
        var expReduced = new int[Trials];

        for (int i = 0; i < Trials; i++)
        {
            var c = critInputs[i];
            expCritChance[i] = DamageModel.CriticalStrikeChancePerMyriad(c.BasePermyriad, c.Increased);
            expCritDamage[i] = DamageModel.CriticalDamage(c.Damage, c.Multiplier);

            var s = suppressInputs[i];
            expSuppressChance[i] = DamageModel.EffectiveSuppressionChance(s.Chance, s.Lucky, s.Unlucky);
            expSuppressDamage[i] = DamageModel.Suppress(s.Damage, s.Effect);
            expBlockChance[i] = DamageModel.EffectiveBlockChance(s.Chance, s.Lucky, s.Unlucky);

            var r = resInputs[i];
            expCappedRes[i] = DamageModel.Capped(r.Res, r.MaxRes);
            expOvercapRes[i] = DamageModel.Overcap(r.Res, r.MaxRes);
            expMitRounded[i] = DamageModel.Mitigate(r.Damage, r.Res, r.MaxRes);
            expMitDot[i] = DamageModel.Mitigate(r.DotDamage, r.Res, r.MaxRes);
            expMitBy[i] = DamageModel.MitigateBy(r.DotDamage, r.EffectiveRes);

            var h = hitInputs[i];
            expHitChance[i] = DamageModel.AccuracyHitChance(h.Evasion, h.Accuracy);
            expEvadeChance[i] = DamageModel.EvadeChance(h.Evasion, h.Accuracy);
            expArmourPdr[i] = DamageModel.ArmourReduction(h.Armour, h.PhysDmg);
            expMitPhys[i] = DamageModel.MitigatePhysical(h.PhysDmg, h.Armour, h.AddRed);
            expReduced[i] = DamageModel.Reduce(h.PhysDmg, h.AddRed);
        }

        using (ActivateAll(rows))
        {
            Assert.True(Quantities.HasOverrides);
            Assert.True(CoreQuantities.HasOverrides);

            for (int i = 0; i < Trials; i++)
            {
                var c = critInputs[i];
                Assert.Equal(expCritChance[i], DamageModel.CriticalStrikeChancePerMyriad(c.BasePermyriad, c.Increased));
                Assert.Equal(expCritDamage[i], DamageModel.CriticalDamage(c.Damage, c.Multiplier));

                var s = suppressInputs[i];
                Assert.Equal(expSuppressChance[i], DamageModel.EffectiveSuppressionChance(s.Chance, s.Lucky, s.Unlucky), 1e-10);
                Assert.Equal(expSuppressDamage[i], DamageModel.Suppress(s.Damage, s.Effect));
                Assert.Equal(expBlockChance[i], DamageModel.EffectiveBlockChance(s.Chance, s.Lucky, s.Unlucky), 1e-10);

                var r = resInputs[i];
                Assert.Equal(expCappedRes[i], DamageModel.Capped(r.Res, r.MaxRes));
                Assert.Equal(expOvercapRes[i], DamageModel.Overcap(r.Res, r.MaxRes));
                Assert.Equal(expMitRounded[i], DamageModel.Mitigate(r.Damage, r.Res, r.MaxRes));
                Assert.Equal(expMitDot[i], DamageModel.Mitigate(r.DotDamage, r.Res, r.MaxRes), 1e-10);
                Assert.Equal(expMitBy[i], DamageModel.MitigateBy(r.DotDamage, r.EffectiveRes), 1e-10);

                var h = hitInputs[i];
                Assert.Equal(expHitChance[i], DamageModel.AccuracyHitChance(h.Evasion, h.Accuracy));
                Assert.Equal(expEvadeChance[i], DamageModel.EvadeChance(h.Evasion, h.Accuracy));
                Assert.Equal(expArmourPdr[i], DamageModel.ArmourReduction(h.Armour, h.PhysDmg));
                Assert.Equal(expMitPhys[i], DamageModel.MitigatePhysical(h.PhysDmg, h.Armour, h.AddRed));
                Assert.Equal(expReduced[i], DamageModel.Reduce(h.PhysDmg, h.AddRed));
            }
        }
    }

    [Fact]
    public void Progression_and_ItemDrops_formulas_match_code_over_10000_trials()
    {
        var rows = LoadShippedQuantities();
        var rng = new Random(202);

        var xpInputs = new (int PlayerLvl, int MonsterLvl, MonsterRarity Rarity, int BaseXp, int MultPct, int[] PartyLvls, int PtsPerLvl)[Trials];
        var dropInputs = new (int IiqIirPct, int CharLvl, int AreaLvl)[Trials];

        for (int i = 0; i < Trials; i++)
        {
            xpInputs[i] = (
                rng.Next(1, 101),
                rng.Next(1, 86),
                (MonsterRarity)(i % 4),
                i == 0 ? 0 : rng.Next(10, 5000),
                rng.Next(50, 300),
                [rng.Next(1, 100), rng.Next(1, 100), rng.Next(1, 100)],
                rng.Next(1, 5));
            dropInputs[i] = (rng.Next(-120, 1500), rng.Next(0, 100), rng.Next(0, 86));
        }

        var expEffLvl = new double[Trials];
        var expPenalty = new double[Trials];
        var expRarity = new double[Trials];
        var expParty = new double[Trials];
        var expMonsterXp = new uint[Trials];
        var expPassivePts = new int[Trials];
        var expIiq = new double[Trials];
        var expIir = new double[Trials];
        var expDropPenalty = new double[Trials];

        for (int i = 0; i < Trials; i++)
        {
            var x = xpInputs[i];
            expEffLvl[i] = Progression.EffectiveMonsterLevel(x.MonsterLvl);
            expPenalty[i] = Progression.LevelPenalty(x.PlayerLvl, x.MonsterLvl);
            expRarity[i] = Progression.RarityMultiplier(x.Rarity);
            expParty[i] = Progression.PartyMultiplier(x.PartyLvls, 0);
            expMonsterXp[i] = Progression.MonsterExperience(x.BaseXp, x.MultPct, x.Rarity, x.PlayerLvl, x.MonsterLvl, true, expParty[i]);
            expPassivePts[i] = Progression.PassivePoints(x.PlayerLvl, x.PtsPerLvl);

            var d = dropInputs[i];
            expIiq[i] = ItemDrops.EffectivePlayerIiq(d.IiqIirPct);
            expIir[i] = ItemDrops.EffectivePlayerIir(d.IiqIirPct);
            expDropPenalty[i] = ItemDrops.DropPenaltyMultiplier(d.CharLvl, d.AreaLvl);
        }

        using (ActivateAll(rows))
        {
            for (int i = 0; i < Trials; i++)
            {
                var x = xpInputs[i];
                Assert.Equal(expEffLvl[i], Progression.EffectiveMonsterLevel(x.MonsterLvl), 1e-10);
                Assert.Equal(expPenalty[i], Progression.LevelPenalty(x.PlayerLvl, x.MonsterLvl), 1e-10);
                Assert.Equal(expRarity[i], Progression.RarityMultiplier(x.Rarity), 1e-10);
                double actParty = Progression.PartyMultiplier(x.PartyLvls, 0);
                Assert.Equal(expParty[i], actParty, 1e-10);
                Assert.Equal(expMonsterXp[i], Progression.MonsterExperience(x.BaseXp, x.MultPct, x.Rarity, x.PlayerLvl, x.MonsterLvl, true, actParty));
                Assert.Equal(expPassivePts[i], Progression.PassivePoints(x.PlayerLvl, x.PtsPerLvl));

                var d = dropInputs[i];
                Assert.Equal(expIiq[i], ItemDrops.EffectivePlayerIiq(d.IiqIirPct), 1e-10);
                Assert.Equal(expIir[i], ItemDrops.EffectivePlayerIir(d.IiqIirPct), 1e-10);
                Assert.Equal(expDropPenalty[i], ItemDrops.DropPenaltyMultiplier(d.CharLvl, d.AreaLvl), 1e-10);
            }
        }
    }

    [Fact]
    public void Gateway_combat_and_player_formulas_match_code_over_10000_trials()
    {
        var rows = LoadShippedQuantities();
        var rng = new Random(303);

        var esInputs = new (int Flat, int Inc, uint MaxEs, Dictionary<uint, int> Stats, bool Recharging)[Trials];
        var impaleInputs = new (Dictionary<uint, int> Stats, bool Attack, bool Crit, int Direct, int Reflected)[Trials];
        var dmgInputs = new (int ElePct, Dictionary<uint, int> Stats, int LifePct, int WardPct)[Trials];
        var petrifiedInputs = new (long Life, uint MaxLife, int Loss, int PreventPct, int LosePct)[Trials];
        var attrInputs = new Dictionary<uint, int>[Trials];
        var lifeResInputs = new (int Reserved, int Per100)[Trials];
        var poisonInputs = new (Dictionary<uint, int> Stats, double Seconds)[Trials];

        var poisonRows = new List<(uint Stat, int Value)>
        {
            (Stat.Of("minimum_poison_damage_to_deal_per_minute_from_non_critical_main_hand_damage"), 480),
            (Stat.Of("maximum_poison_damage_to_deal_per_minute_from_non_critical_main_hand_damage"), 960),
            (Stat.Of("minimum_poison_damage_to_deal_per_minute_from_critical_main_hand_damage"), 720),
            (Stat.Of("maximum_poison_damage_to_deal_per_minute_from_critical_main_hand_damage"), 1440),
        };
        var catalog = new StatCatalog();

        for (int i = 0; i < Trials; i++)
        {
            esInputs[i] = (rng.Next(0, 2000), rng.Next(-80, 350), (uint)rng.Next(1, 15_000), new Dictionary<uint, int>
            {
                [Stat.EnergyShieldDelayMinusPct] = rng.Next(-80, 150),
                [Stat.EnergyShieldRechargeRatePlusPct] = rng.Next(-80, 200),
                [Stat.EnergyShieldRecoveryRatePlusPct] = rng.Next(-50, 100),
                [Stat.EnergyShieldRegenerationRatePlusPct] = rng.Next(-50, 100),
                [Stat.BaseEnergyShieldRegenerationRatePerMinute] = rng.Next(0, 1200),
                [Stat.EnergyShieldRegenerationRatePerSecond] = rng.Next(0, 100),
                [Stat.BaseEnergyShieldRegenerationRatePerMinutePct] = rng.Next(0, 120),
                [Stat.KeystoneWickedWard] = i % 5 == 0 ? 1 : 0,
                [Stat.KeystoneEldritchBattery] = i % 7 == 0 ? 1 : 0,
                [Stat.CannotRechargeEnergyShield] = i % 11 == 0 ? 1 : 0,
            }, (i & 1) == 0);

            impaleInputs[i] = (new Dictionary<uint, int>
            {
                [Stat.ImpaleOnHitPctChance] = rng.Next(-10, 120),
                [Stat.AttacksImpaleOnHitPctChance] = rng.Next(0, 40),
                [Stat.ImpaledDebuffNumberOfReflectedHits] = rng.Next(0, 4),
                [Stat.ImpaledDebuffDurationPlusPct] = rng.Next(-50, 150),
            }, (i & 1) == 0, i % 3 == 0, rng.Next(0, 50_000), rng.Next(0, 50_000));

            dmgInputs[i] = (rng.Next(-120, 300), new Dictionary<uint, int>
            {
                [Stat.EssenceSupportDamageOverTimePlusPctFinal] = rng.Next(-50, 100),
                [Stat.EssenceSupportElementalDamagePlusPctFinal] = rng.Next(-50, 100),
                [Stat.EssenceHysteriaBootsDamagePlusPctFinalWhileOnLowLife] = rng.Next(0, 50),
                [Stat.OnLowLife] = (i & 1) == 0 ? 1 : 0,
                [Stat.DamagePlusPctFinalPerHeraldSkillAffectingYou] = rng.Next(0, 25),
                [Stat.NumberOfActiveHeralds] = rng.Next(0, 6),
                [Stat.UniqueQuillRainDamagePlusPctFinal] = rng.Next(-50, 0),
                [Stat.Strength] = rng.Next(0, 1200),
                [Stat.GainNoInherentBonusFromStrength] = i % 9 == 0 ? 1 : 0,
            }, rng.Next(0, 25), rng.Next(0, 25));

            uint maxL = (uint)rng.Next(200, 10_000);
            petrifiedInputs[i] = (rng.Next(1, (int)maxL + 1), maxL, rng.Next(-10, 6000), rng.Next(0, 50), rng.Next(50, 100));

            attrInputs[i] = new Dictionary<uint, int>
            {
                [Stat.BaseStrength] = rng.Next(0, 500),
                [Stat.BaseDexterity] = rng.Next(0, 500),
                [Stat.BaseIntelligence] = rng.Next(0, 500),
                [Stat.StrengthPlusPct] = rng.Next(-80, 150),
                [Stat.DexterityPlusPct] = rng.Next(-80, 150),
                [Stat.IntelligencePlusPct] = rng.Next(-80, 150),
                [Stat.AllAttributesPlusPct] = rng.Next(-30, 80),
                [Stat.IntelligenceIs0] = i % 17 == 0 ? 1 : 0,
            };

            lifeResInputs[i] = (rng.Next(0, 4000), rng.Next(0, 50));

            poisonInputs[i] = (new Dictionary<uint, int>
            {
                [Stat.BaseChanceToPoisonOnHitPct] = rng.Next(-20, 120),
                [Stat.ChaosDamageChanceToPoisonPct] = rng.Next(0, 40),
                [Stat.BasePoisonDurationPlusPct] = rng.Next(-50, 150),
                [Stat.FasterPoisonPct] = rng.Next(-80, 200),
            }, 0.5 + rng.NextDouble() * 8.0);
        }

        var expEsMax = new uint[Trials];
        var expEsDelay = new double[Trials];
        var expEsPred = new double[Trials];
        var expImpale = new (int Chance, int Hits, double Dur, int Reflected)[Trials];
        var expDmg = new (double EleMore, double DotMore, double StrBonus)[Trials];
        var expPetrified = new (int Immediate, double Deferred)[Trials];
        var expAttr = new (int Str, int Dex, int Int)[Trials];
        var expLifeResEs = new int[Trials];
        var expPoison = new MonsterPoisons.Settings[Trials];

        for (int i = 0; i < Trials; i++)
        {
            var e = esInputs[i];
            expEsMax[i] = EnergyShield.Max(e.Flat, e.Inc);
            expEsDelay[i] = EnergyShield.Delay(DictGetter(e.Stats));
            expEsPred[i] = EnergyShield.PredictionPerMinute(e.MaxEs, DictGetter(e.Stats), e.Recharging);

            var imp = impaleInputs[i];
            var iset = ImpaleStats.From(imp.Stats, catalog, imp.Attack, critical: imp.Crit);
            expImpale[i] = (iset.Chance, iset.Hits, iset.Duration, ImpaleStats.AddReflected(imp.Direct, imp.Reflected));

            var d = dmgInputs[i];
            var dg = DictGetter(d.Stats);
            expDmg[i] = (DamageStats.ElementalMore(d.ElePct), DamageStats.SkillDotMore(DamageType.Fire, dg), DamageStats.StrengthDamageBonus(dg));

            var p = petrifiedInputs[i];
            expPetrified[i] = PetrifiedBlood.SplitHitLoss(p.Life, p.MaxLife, p.Loss, p.PreventPct, p.LosePct);

            expAttr[i] = AttributeModifiers.From(DictGetter(attrInputs[i])).Apply();
            expLifeResEs[i] = LifeReservation.EnergyShield(lifeResInputs[i].Reserved, lifeResInputs[i].Per100);
            expPoison[i] = MonsterPoisons.Settings.From(poisonRows, "main_hand", DictGetter(poisonInputs[i].Stats));
        }

        using (ActivateAll(rows))
        {
            for (int i = 0; i < Trials; i++)
            {
                var e = esInputs[i];
                Assert.Equal(expEsMax[i], EnergyShield.Max(e.Flat, e.Inc));
                Assert.Equal(expEsDelay[i], EnergyShield.Delay(DictGetter(e.Stats)), 1e-10);
                Assert.Equal(expEsPred[i], EnergyShield.PredictionPerMinute(e.MaxEs, DictGetter(e.Stats), e.Recharging), 1e-8);

                var imp = impaleInputs[i];
                var iset = ImpaleStats.From(imp.Stats, catalog, imp.Attack, critical: imp.Crit);
                Assert.Equal(expImpale[i].Chance, iset.Chance);
                Assert.Equal(expImpale[i].Hits, iset.Hits);
                Assert.Equal(expImpale[i].Dur, iset.Duration, 1e-10);
                Assert.Equal(expImpale[i].Reflected, ImpaleStats.AddReflected(imp.Direct, imp.Reflected));

                var d = dmgInputs[i];
                var dg = DictGetter(d.Stats);
                Assert.Equal(expDmg[i].EleMore, DamageStats.ElementalMore(d.ElePct), 1e-10);
                Assert.Equal(expDmg[i].DotMore, DamageStats.SkillDotMore(DamageType.Fire, dg), 1e-10);
                Assert.Equal(expDmg[i].StrBonus, DamageStats.StrengthDamageBonus(dg), 1e-10);

                var p = petrifiedInputs[i];
                var actPet = PetrifiedBlood.SplitHitLoss(p.Life, p.MaxLife, p.Loss, p.PreventPct, p.LosePct);
                Assert.Equal(expPetrified[i].Immediate, actPet.Immediate);
                Assert.Equal(expPetrified[i].Deferred, actPet.Deferred, 1e-10);

                Assert.Equal(expAttr[i], AttributeModifiers.From(DictGetter(attrInputs[i])).Apply());
                Assert.Equal(expLifeResEs[i], LifeReservation.EnergyShield(lifeResInputs[i].Reserved, lifeResInputs[i].Per100));

                var actPoison = MonsterPoisons.Settings.From(poisonRows, "main_hand", DictGetter(poisonInputs[i].Stats));
                Assert.Equal(expPoison[i].Chance, actPoison.Chance);
                Assert.Equal(expPoison[i].Seconds, actPoison.Seconds, 1e-10);
                Assert.Equal(expPoison[i].Min, actPoison.Min, 1e-10);
            }
        }
    }
}
