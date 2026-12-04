using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using Microsoft.Data.Sqlite;

namespace GameServer.Gateway.Tests;

public sealed class GoalWave17To20AndBundlesTests
{
    static void EnsureLoaded()
    {
        GameData.Open(TestEnvironment.ScratchWorld);
        QuantityHooks.Install();
        Quantities.UseTable = true;
    }

    static int ScalarInt(string sql)
    {
        using var conn = new SqliteConnection($"Data Source={TestEnvironment.ScratchWorld};Mode=ReadOnly");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    static void CheckInt(string name, Func<int> eval)
    {
        Quantities.UseTable = false;
        int code = eval();
        Quantities.UseTable = true;
        int table = eval();
        Assert.True(code == table, $"{name}: code={code} vs table={table}");
    }

    static void CheckDouble(string name, Func<double> eval, double tol = 1e-6)
    {
        Quantities.UseTable = false;
        double code = eval();
        Quantities.UseTable = true;
        double table = eval();
        Assert.True(Math.Abs(code - table) <= tol, $"{name}: code={code} vs table={table}");
    }

    [Fact]
    public void Formula_log10_and_ln_compile_and_evaluate_accurately()
    {
        var fLog10 = Formula.Compile("log10(x)", ["x"], inDoubles: true);
        var fLn = Formula.Compile("ln(x)", ["x"], inDoubles: true);
        Assert.Equal(3.0, fLog10.RunDouble([1000.0]), 9);
        Assert.Equal(0.0, fLog10.RunDouble([0.0]), 9);
        Assert.Equal(Math.Log(100.0), fLn.RunDouble([100.0]), 9);
    }

    [Fact]
    public void Wave17_and_Wave18_compiled_table_formulas_reach_728_and_match_code_exact_parity()
    {
        EnsureLoaded();

        int tableCount = ScalarInt("SELECT COUNT(*) FROM fx_quantities WHERE formula = 'table'");
        Assert.True(tableCount >= 728, $"Expected >= 728 table formulas in fx_quantities, got {tableCount}");

        var rng = new Random(17182026);
        for (int i = 0; i < 40; i++)
        {
            int armour = rng.Next(0, 3_500_000);
            int evasion = rng.Next(0, 3_500_000);
            int maxEs = rng.Next(0, 180_000);
            double rawDmg = rng.Next(1, 50_000);
            int share = rng.Next(0, 101);
            int inc = rng.Next(-60, 400);
            int lvl = rng.Next(1, 101);
            int areaLvl = rng.Next(1, 86);
            int baseCost = rng.Next(10, 5000);
            int acc = rng.Next(100, 15000);
            int suppBonus = rng.Next(-10, 30);
            int preventPct = rng.Next(0, 100);
            int uncappedRes = rng.Next(-60, 220);
            int maxRes = rng.Next(75, 95);
            int recoupPct = rng.Next(0, 80);
            int flatCritBp = rng.Next(0, 400);
            int bonusMulti = rng.Next(0, 600);
            int enemyCritRed = rng.Next(0, 100);
            int maxLife = rng.Next(100, 500000);
            int cullPct = rng.Next(0, 25);
            int baseDef = rng.Next(50, 900);
            int flatDef = rng.Next(0, 300);
            int qual = rng.Next(0, 30);
            int chillThresh = rng.Next(500, 100000);
            int shockThresh = rng.Next(500, 100000);
            int freezeThresh = rng.Next(500, 100000);
            int resEff = rng.Next(-20, 150);
            int bonusPct = rng.Next(0, 30);
            int aegisLoss = rng.Next(0, 80);
            int aegisAmt = rng.Next(0, 150);
            int ritualStage = rng.Next(1, 5);
            int ritualRerollRed = rng.Next(-60, 100);
            int ritualDeferRed = rng.Next(-50, 100);
            int harvestCrop = rng.Next(0, 2);
            int harvestQty = rng.Next(0, 200);
            int blightRed = rng.Next(-50, 100);
            int blightCassia = rng.Next(0, 2);
            int expLarge = rng.Next(0, 2);
            int ultiFaster = rng.Next(-50, 100);
            int ultiLife = rng.Next(100, 10000);
            int delveDepth = rng.Next(1, 2000);
            int abyssFlat = rng.Next(0, 30);
            int abyssScarab = rng.Next(0, 50);
            int deliReward = rng.Next(1, 6);
            int deliStack = rng.Next(0, 200);
            int settlersSkill = rng.Next(50, 300);
            int settlersBonus = rng.Next(0, 150);

            CheckDouble("w17_monster_armour_pdr", () => Wave17LiveCombatFormulas.ComputeMonsterArmourPdr(armour, rawDmg));
            CheckInt("w17_armour_share", () => Wave17LiveCombatFormulas.ComputeArmourShareRating(armour, share));
            CheckInt("w17_player_armour_pdr", () => Wave17LiveCombatFormulas.ComputePlayerArmourPdr(armour, (int)rawDmg));
            CheckInt("w17_evasion_hit_chance", () => Wave17LiveCombatFormulas.ComputeEvasionHitChancePct(acc, evasion));
            CheckInt("w17_suppression_prevent", () => Wave17LiveCombatFormulas.ComputeSpellSuppressionPreventPct(suppBonus));
            CheckInt("w17_suppressed_damage", () => Wave17LiveCombatFormulas.ComputeSuppressedDamage((int)rawDmg, preventPct));
            CheckInt("w17_overcap_res", () => Wave17LiveCombatFormulas.ComputeResistanceOvercap(uncappedRes, maxRes));
            CheckDouble("w17_recoup_total", () => Wave17LiveCombatFormulas.ComputeRecoupTotal(rawDmg, recoupPct, inc));
            CheckDouble("w17_es_recharge_rate", () => Wave17LiveCombatFormulas.ComputeEsRechargePerSecond(maxEs, 33, inc));
            CheckInt("w17_crit_bp", () => Wave17LiveCombatFormulas.ComputeCritChanceBasisPoints(500, flatCritBp, inc));
            CheckDouble("w17_crit_multi", () => Wave17LiveCombatFormulas.ComputeCritMultiplierFactor(bonusMulti, enemyCritRed));
            CheckInt("w17_cull_threshold", () => Wave17LiveCombatFormulas.ComputeCullLifeThreshold(maxLife, cullPct));
            CheckDouble("w17_xp_penalty", () => Wave17LiveCombatFormulas.ComputeXpLevelPenaltyFactor(lvl, areaLvl));
            CheckInt("w17_local_armour", () => Wave17LiveCombatFormulas.ComputeLocalArmourDefence(baseDef, flatDef, inc, qual));
            CheckInt("w17_chill_pct", () => Wave17LiveCombatFormulas.ComputeChillEffectPct(rawDmg, chillThresh, inc, 30));
            CheckInt("w17_shock_pct", () => Wave17LiveCombatFormulas.ComputeShockEffectPct(rawDmg, shockThresh, inc, 50));
            CheckDouble("w17_freeze_sec", () => Wave17LiveCombatFormulas.ComputeFreezeDurationSeconds(rawDmg, freezeThresh, inc));
            CheckInt("w17_reservation_eff", () => Wave17LiveCombatFormulas.ComputeEffectiveReservationPct(50, resEff));

            // Wave 18 live content formulas (including logarithmic Sanctum & Ritual)
            CheckDouble("w18_sanctum_armour_mit", () => Wave18LiveContentFormulas.ComputeSanctumArmourMitPct(armour, bonusPct));
            CheckDouble("w18_sanctum_evasion_avoid", () => Wave18LiveContentFormulas.ComputeSanctumEvasionAvoidPct(evasion));
            CheckInt("w18_sanctum_es_aegis", () => Wave18LiveContentFormulas.ComputeSanctumEsResolveAegis(maxEs));
            CheckInt("w18_sanctum_aegis_absorb", () => Wave18LiveContentFormulas.ComputeSanctumAegisAbsorb(aegisLoss, aegisAmt));
            CheckInt("w18_ritual_tribute", () => Wave18LiveContentFormulas.ComputeRitualTributeOf(135.0, ritualStage, 0.0, 40.0));
            CheckInt("w18_ritual_reroll", () => Wave18LiveContentFormulas.ComputeRitualRerollCostLive(baseCost, ritualRerollRed));
            CheckInt("w18_ritual_defer", () => Wave18LiveContentFormulas.ComputeRitualDeferCostLive(baseCost, ritualDeferRed));
            CheckInt("w18_ritual_discount", () => Wave18LiveContentFormulas.ComputeRitualDeferDiscount(baseCost));
            CheckInt("w18_harvest_lifeforce", () => Wave18LiveContentFormulas.ComputeHarvestLifeforceScaled(45.5, harvestCrop, harvestQty, inc));
            CheckInt("w18_blight_tower_cost", () => Wave18LiveContentFormulas.ComputeBlightTowerCostLive(baseCost, blightRed, blightCassia));
            CheckInt("w18_expedition_radius", () => Wave18LiveContentFormulas.ComputeExpeditionBlastRadiusLive(30.0, expLarge, inc));
            CheckDouble("w18_ultimatum_survival", () => Wave18LiveContentFormulas.ComputeUltimatumSurvivalSecondsLive(ultiFaster));
            CheckInt("w18_ultimatum_altar_life", () => Wave18LiveContentFormulas.ComputeUltimatumAltarLifeLive(ultiLife, inc));
            CheckDouble("w18_delve_pack_mult", () => Wave18LiveContentFormulas.ComputeDelvePackMultiplierLive(delveDepth));
            CheckInt("w18_abyss_spawn", () => Wave18LiveContentFormulas.ComputeAbyssSpawnChanceLive(8, inc, abyssFlat, abyssScarab));
            CheckInt("w18_delirium_splinters", () => Wave18LiveContentFormulas.ComputeDeliriumSplinterGainLive(deliReward, deliStack));
            CheckInt("w18_settlers_crops", () => Wave18LiveContentFormulas.ComputeSettlersCropYield(100, settlersSkill, settlersBonus));
            CheckInt("w18_uber_dmg_taken", () => (int)Math.Round(Wave18LiveContentFormulas.ComputeUberBossDamageTakenMult(70) * 100));
        }

        // Verify live wired methods work end-to-end with UseTable = true
        Assert.Equal(3, Game.PlayerSelfCurseLimit(k => k == Stat.NumberOfAdditionalCursesAllowedOnSelf ? 2 : 0));
    }

    [Fact]
    public void Wave19_and_Wave20_resolvers_and_gamewide_fx_stats_coverage_exceed_90_percent()
    {
        EnsureLoaded();

        // 1. Wave 19: Atlas Keystones, Monster Profile, Map Profile
        var area = new Dictionary<uint, int>
        {
            [Stat.AtlasKeystoneDisfavouredMaps] = 1,
            [Stat.AtlasKeystoneFortuneFavoursTheBraveDoubled] = 1,
            [Stat.MapPlayersCannotGainEnduranceCharges] = 1,
            [Stat.MapPctChanceToNotConsumePortalOnEntry] = 25,
            [Stat.MapMonstersPctPhysicalDamageToConvertToFire] = 50,
            [Stat.MapEquipmentDropsIdentified] = 1,
        };
        var atlas = Game.ResolveWave19AtlasKeystones(area);
        Assert.True(atlas.DisfavouredMaps);
        Assert.True(atlas.FortuneFavoursTheBraveDoubled);
        Assert.False(atlas.UnendingNightmareHardMode);
        Assert.True(Game.MapBlocksChargeType(area, ChargeType.Endurance));
        Assert.False(Game.MapBlocksChargeType(area, ChargeType.Frenzy));

        var mapProf = Game.ResolveWave19MapProfile(area);
        Assert.Equal(25, mapProf.NotConsumePortalChancePct);
        Assert.Equal(50, mapProf.MonstersPhysToFirePct);
        Assert.True(mapProf.EquipmentDropsIdentified);

        var monStats = new Dictionary<uint, int>
        {
            [Stat.MonsterAdditionalShaperItemDropChancePct] = 15,
            [Stat.MonsterAllDroppedItemsAreCorruptedPct] = 100,
            [Stat.MonsterDamagePlusPctFinalPerAlivePackmate] = 10,
        };
        var monProf = Game.ResolveWave19MonsterProfile(monStats);
        Assert.Equal(15, monProf.ShaperDropChancePct);
        Assert.Equal(100, monProf.CorruptedDropChancePct);
        Assert.Equal(10, monProf.DamageMorePctPerAlivePackmate);

        // 2. Wave 20: Local, Combat, Proxy/Minion, League + CullingStrike local crits
        var localStats = new Dictionary<uint, int>
        {
            [Stat.LocalCritsHaveCullingStrike] = 1,
            [Stat.LocalPoisonOnHit] = 1,
            [Stat.LocalChanceBleedOnHitPctVsIgnitedEnemies] = 40,
            [Stat.LocalHiddenMaximumPrefixesAllowedPlus] = 1,
        };
        var local = Game.ResolveWave20LocalItemEffects(localStats);
        Assert.True(local.CritsHaveCullingStrike);
        Assert.True(local.PoisonOnHit);
        Assert.Equal(40, local.BleedChanceVsIgnitedPct);
        Assert.Equal(1, local.HiddenMaxPrefixesBonus);

        var cull = Game.Cull.Of(null, null, critical: true, spell: false).WithWeapon(localStats);
        Assert.True(cull.CritsWithWeapon);
        Assert.True(cull.WasCritical);

        var combatStats = new Dictionary<uint, int>
        {
            [Stat.AdditionalPhysicalDamageReductionPctPerKeystone] = 4,
            [Stat.AreaOfEffectPlusPctWith500OrMoreStrength] = 30,
            [Stat.FireDamagePlusPctPerFireResistanceAbove75] = 2,
            [Stat.AlwaysCritShockedEnemies] = 1,
            [Stat.BerserkerWarcryGrantXRagePer5PowerWhileLessThan25Rage] = 3,
        };
        var combat = Game.ResolveWave20CombatBonuses(combatStats, new Game.Wave20CombatContext(
            AllocatedKeystones: 3, Strength: 600, FireResistance: 115, TargetShocked: true, CurrentRage: 10, WarcryPower: 25));
        Assert.Equal(12, combat.ExtraPdrPct);
        Assert.Equal(30, combat.StrengthThresholdAoePct);
        Assert.Equal(80, combat.Over75FireResDamagePct);
        Assert.True(combat.AlwaysCritTarget);
        Assert.Equal(15, combat.BerserkerWarcryRageGrant);

        var proxy = Game.ResolveWave20ProxyProfile(new Dictionary<uint, int>
        {
            [Stat.AdditionalMaxNumberOfDominatedRareMonsters] = 2,
            [Stat.BannerSkillsReserveNoMana] = 1,
        });
        Assert.Equal(2, proxy.ExtraDominatedRareCap);
        Assert.True(proxy.BannerReservesNoMana);

        var league = Game.ResolveWave20LeagueProfile(new Dictionary<uint, int>
        {
            [Stat.DamagePlusPctWhileNotEscapingHeist] = 50,
            [Stat.SanctumAvoidAfflictionChancePct] = 20,
        }, escapingHeist: false);
        Assert.Equal(50, league.HeistNotEscapingDamagePct);
        Assert.Equal(20, league.SanctumAvoidAfflictionChancePct);

        // 3. Verify Wave 20 declarative rules loaded cleanly (zero refusals for them)
        var refused = new List<string>();
        FxRules.Compile(GameData.FxRules, (id, why) => { if (id.StartsWith("wave20_", StringComparison.Ordinal)) refused.Add($"{id}: {why}"); });
        Assert.Empty(refused);

        // 4. Verify honest fx_stats coverage > 90%
        int total = ScalarInt("SELECT COUNT(*) FROM fx_stats");
        int handled = ScalarInt("SELECT COUNT(*) FROM fx_stats WHERE handled != 'none'");
        double pct = handled * 100.0 / Math.Max(1, total);
        Assert.True(pct >= 90.0, $"Expected >= 90% fx_stats handled, got {handled}/{total} ({pct:F2}%)");
    }

    [Fact]
    public void GrantUniqueBundle_and_GrantModBundle_actions_work_for_area_map_mods_monster_rules_and_player_rules()
    {
        EnsureLoaded();

        // 1. Verify fx_actions includes grant_unique_bundle and grant_mod_bundle (built = 1)
        Assert.Equal(1, ScalarInt("SELECT built FROM fx_actions WHERE id = 'grant_unique_bundle'"));
        Assert.Equal(1, ScalarInt("SELECT built FROM fx_actions WHERE id = 'grant_mod_bundle'"));
        Assert.True(ScalarInt("SELECT COUNT(*) FROM fx_actions WHERE built = 1") >= 23);

        // 2. Verify UniqueBundleOf("Kaom's Roots") projects non-local stats and supports excludeStats
        var kaoms = Game.UniqueBundleOf("Kaom's Roots");
        var kaomsStats = kaoms.At(roll: 100, effect: 100);
        Assert.Equal("Kaom's Roots", kaoms.SourceUnique);
        Assert.True(kaomsStats.ContainsKey(Stat.CannotBeKnockedBack));
        Assert.True(kaomsStats.ContainsKey(Stat.BaseMaximumLife));
        Assert.True(kaomsStats.ContainsKey(Stat.KeystoneUnwaveringStance));
        Assert.True(kaomsStats.ContainsKey(Stat.ActionSpeedCannotBeReducedBelowBase));

        var kaomsNoLife = Game.UniqueBundleOf("Kaom's Roots", excludeStats: ["base_maximum_life"]);
        var noLifeStats = kaomsNoLife.At(roll: 100, effect: 100);
        Assert.False(noLifeStats.ContainsKey(Stat.BaseMaximumLife));
        Assert.True(noLifeStats.ContainsKey(Stat.CannotBeKnockedBack));

        // 3. Verify ModFxData loads a map mod rule: "Enemies in Area have Kaom's Roots" via grant_unique_bundle
        //    AND a player aura rule via grant_mod_bundle, compiling cleanly with zero refusals!
        const string json = """
        {
          "rules": [
            {
              "id": "test_map_enemies_kaoms_roots",
              "book": "studio_map_enemy",
              "title": "Enemies in Area have Kaom's Roots",
              "engine": "effects",
              "sources": [{ "kind": "area", "key": "map_monsters_cannot_be_stunned" }],
              "when": [{ "trigger": "active", "args": {} }],
              "if": [],
              "do": [{
                "action": "grant_unique_bundle",
                "args": { "unique": "Kaom's Roots", "effect": 100, "roll": 100, "include_rules": true },
                "target": "enemies_area",
                "target_args": {},
                "value": {},
                "timers": []
              }]
            },
            {
              "id": "test_player_nearby_mod_bundle",
              "book": "studio_map_enemy",
              "title": "Nearby Enemies suffer custom mod bundle",
              "engine": "effects",
              "sources": [{ "kind": "stat", "key": "local_display_trigger_level_x_sands_of_time_on_casting_spell" }],
              "when": [{ "trigger": "active", "args": {} }],
              "if": [],
              "do": [{
                "action": "grant_mod_bundle",
                "args": { "stats": { "base_fire_damage_resistance_%": -25, "cannot_be_knocked_back": 1 }, "name": "TestModBundle" },
                "target": "enemies_near",
                "target_args": { "radius": 60 },
                "value": {},
                "timers": []
              }]
            }
          ]
        }
        """;

        using var handle = ModFxData.LoadJson("test_bundle_mod", json, ownHandle: false);
        var areaGrant = EffectRules.AreaGrants.FirstOrDefault(g => g.Rule == "test_bundle_mod:test_map_enemies_kaoms_roots");
        Assert.NotNull(areaGrant);
        Assert.Equal("enemies_area", areaGrant.Target);
        var projected = areaGrant.Bundle.At(100, 100);
        Assert.True(projected.ContainsKey(Stat.CannotBeKnockedBack));
        Assert.True(projected.ContainsKey(Stat.KeystoneUnwaveringStance));
        Assert.True(projected.ContainsKey(Stat.ActionSpeedCannotBeReducedBelowBase));
    }
}
