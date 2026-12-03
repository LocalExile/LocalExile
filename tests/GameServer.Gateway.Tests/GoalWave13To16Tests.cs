using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

public sealed class GoalWave13To16Tests
{
    static void EnsureLoaded()
    {
        GameData.Open(TestEnvironment.ScratchWorld);
        QuantityHooks.Install();
        Quantities.UseTable = true;
    }

    [Fact]
    public void Wave13_character_passives_alternate_ascendancies_and_atlas_keystones_work_end_to_end()
    {
        EnsureLoaded();

        // 1. Link Mana Cost Efficiency & Spawned Corpse Life
        var stats = new Dictionary<uint, int>
        {
            [Stat.BaseManaCostEfficiencyPlusPctOfLinkSkills] = 25,
            [Stat.MaximumLifePlusPctForCorpsesYouCreate] = 30,
            [Stat.AlternateAscendancyVaalSkillSoulRequirementPlusPctFinal] = 50,
            [Stat.VaalSkillStoreUsesPlus] = 2,
            [Stat.AlternateAscendancyVaalSkillsDamagePlusPctFinalPerSoulRequired] = 2,
            [Stat.VaalSkillsAuraEffectPlusPct] = 40,
            [Stat.VaalSoulsGainedPerMinute] = 120,
            [Stat.DisableUtilityFlasks] = 1,
            [Stat.DisableAmuletSlot] = 1,
            [Stat.MaximumNumberOfRaisedSpectresIsX] = 4,
            [Stat.CanSeeMonsterTypeBeasts] = 1,
            [Stat.RaisedBeastSpectresHaveXRandomModifiersPerArea] = 2,
            [Stat.RaisedBeastSpectresHaveFarrulsFarricPresence] = 1,
            [Stat.LocalDisplayGrantsSkillPenance] = 20,
            [Stat.LocalDisplayGrantsSkillMinionSacrifice] = 20,
            [Stat.LocalDisplayTriggerLevelXSandsOfTimeOnCastingSpell] = 20,
        };

        Assert.Equal(80, Game.LinkSkillEffectiveManaCost(stats, 100));
        Assert.Equal(1300, Game.SpawnedCorpseEffectiveMaxLife(stats, 1000));

        var vaal = Game.ResolveTrialmasterVaal(stats, baseSouls: 40, baseStoredUses: 1);
        Assert.Equal(60, vaal.EffectiveSoulRequirement);
        Assert.Equal(3, vaal.MaxStoredUses);
        Assert.Equal(120, vaal.DamageMorePct);
        Assert.Equal(140, vaal.AuraEffectPct);
        Assert.Equal(2.0, vaal.PassiveSoulsPerSecond, 6);

        Assert.True(Game.AreUtilityFlasksDisabled(stats));
        Assert.True(Game.IsEquipmentSlotDisabledByPassive(stats, "amulet"));
        Assert.False(Game.IsEquipmentSlotDisabledByPassive(stats, "belt"));

        var farrul = Game.ResolveFarrulBeastSpectres(stats);
        Assert.Equal(4, farrul.FixedMaxSpectres);
        Assert.True(farrul.CanSeeBeasts);
        Assert.Equal(2, farrul.RandomModsPerArea);
        Assert.True(farrul.FarricPresence);

        var granted = Game.Wave13AlternateAscendancyGrantedSkills(stats);
        Assert.Equal(3, granted.Count);

        // 2. Atlas Keystones, Uber Bosses, Sulphite Veins & League Blocks
        var area = new Dictionary<uint, int>
        {
            [Stat.MapScarabEffectPlusPctPerEmptyDeviceSlot] = 20,
            [Stat.AtlasKeystoneCorruptionRoulette] = 1,
            [Stat.AtlasKeystoneScarabPackSize] = 5,
            [Stat.AtlasKeystoneUnendingNightmare] = 1,
            [Stat.AtlasNumberOfGatewaysAllocated] = 6,
            [Stat.AtlasKeystoneAllKiracCraftsUnlockedIfAllGatewaysAllocated] = 1,
            [Stat.MapAdditionalPrefixAndSuffixIfAllGatewaysAllocated] = 1,
            [Stat.ShapersRealmMapMonsterDamageTakenPlusPctFinal] = -70,
            [Stat.MapAdditionalMaximumAllElementalResistancesPctPerSulphiteVeinMined] = 1,
            [Stat.MapDamagePlusPctPerSulphiteVeinMined] = 35,
            [Stat.MapMovementVelocityPlusPctPerSulphiteVeinMined] = 15,
            [Stat.MapSulphitePlusOnDefeatingMapBossWhite] = 150,
            [Stat.MapSulphitePlusOnDefeatingMapBossYellow] = 300,
            [Stat.MapSulphitePlusOnDefeatingMapBossRed] = 500,
            [Stat.MapDisableBlightFromChance] = 1,
            [Stat.ChanceToNotConsumeScarabsPct] = 15,
        };

        var ks = Game.ResolveAtlasKeystones(area, emptyDeviceSlots: 3, scarabCount: 4);
        Assert.Equal(60, ks.ScarabEffectBonusPct);
        Assert.True(ks.TwistOfFate);
        Assert.Equal(20, ks.GrowingHordesPackSizePct);
        Assert.True(ks.UnendingNightmare);
        Assert.True(ks.SeventhGateAllKiracCrafts);
        Assert.True(ks.BoldUndertakingsExtraPrefixSuffix);

        Assert.Equal(300.0, Game.UberBossEffectiveDamageTaken(area, "shaper", 1000.0), 6);
        Assert.Equal((3, 105, 45), Game.PackedWithEnergySulphiteBonuses(area, veinsMined: 5));
        Assert.Equal(500, Game.SulphiteInfusionOnMapBossKill(area, mapTier: 16));
        Assert.Equal(300, Game.SulphiteInfusionOnMapBossKill(area, mapTier: 8));
        Assert.Equal(150, Game.SulphiteInfusionOnMapBossKill(area, mapTier: 3));
        Assert.True(Game.IsAtlasLeagueContentBlocked(area, "blight"));
        Assert.False(Game.IsAtlasLeagueContentBlocked(area, "breach"));
        Assert.Equal(15, Game.ScarabNotConsumedChancePct(area));

        // 3. New declarative fx_rules (engine = 'effects') are loaded and active
        foreach (string statName in new[]
        {
            "local_display_trigger_level_x_sands_of_time_on_casting_spell",
            "local_display_tattoo_trigger_level_x_kahuturoa",
            "local_display_tattoo_trigger_level_x_kaom",
            "local_display_tattoo_trigger_level_x_utula",
            "local_display_tattoo_trigger_level_x_kiloava",
            "local_display_tattoo_trigger_level_x_rakiata",
            "local_display_touched_by_tormented_illegal_fisherman",
            "always_shock_low_life_enemies",
            "base_%_maximum_life_inflicted_as_aoe_fire_damage_when_hit",
            "affliction_monster_debuff_action_speed_+%_on_hit",
            "affliction_monster_debuff_damage_taken_+%_on_hit",
            "apply_X_random_curses_on_hit",
            "ancestral_stun_nearby_enemies_on_respawn",
        })
        {
            uint? key = Program.Stats.Key(statName);
            Assert.NotNull(key);
            Assert.True(EffectRules.Handles(key!.Value), $"Expected EffectRules to handle {statName}");
        }
        // Interval-triggered rule loads into TimedRules (charges over time).
        Assert.Contains(GameData.FxRules, r => r.Id == "wave14_ancestral_defensive_charges");
    }

    [Fact]
    public void Waves15_and_16_148_formulas_active_zero_alloc_and_100pct_parity()
    {
        EnsureLoaded();

        // Confirm representative formulas from all 3 groups (Wave 13 + Wave 15 + Wave 16) are active in world.db.
        foreach (string id in new[]
        {
            "wave13_link_mana_cost", "wave13_vaal_soul_req", "wave13_uber_boss_damage_taken",
            "wave13_sulphite_boss_grant", "wave13_ultimatum_round_radius",
            "wave15_conversion_portion", "wave15_scorch_effect", "wave15_brittle_effect", "wave15_sap_effect",
            "wave15_bleed_base_dps", "wave15_ignite_base_dps", "wave15_poison_base_dps",
            "wave15_leech_total_cap", "wave15_minion_effective_life", "wave15_aura_effective_radius",
            "wave15_skill_mana_cost", "wave15_elusive_effect_at_age",
            "wave16_map_effective_iiq", "wave16_delirium_damage_reduction", "wave16_sanctum_resolve_hit_loss",
            "wave16_heist_alert_gain", "wave16_delve_darkness_dps", "wave16_expedition_artifact_stack",
            "wave16_blight_tower_damage", "wave16_ritual_tribute_gain", "wave16_ultimatum_max_rounds",
            "wave16_harvest_lifeforce_qty", "wave16_settlers_gold_drop", "wave16_simulacrum_wave_life",
        })
            Assert.True(Quantities.Active(id), $"Expected active formula '{id}' in world.db");

        // Zero-alloc check on hot-path compiled formulas after JIT/buffer warmup.
        for (int i = 0; i < 8; i++)
        {
            _ = Game.ComputeLinkSkillManaCost(100, 25);
            _ = Wave15QuantityFormulas.ComputeBleedBaseDps(500, 1, 0);
            _ = Wave15QuantityFormulas.ComputeScorchEffect(400, 1000, 30);
            _ = Wave15QuantityFormulas.ComputeAuraEffectiveRadius(40, 60);
            _ = Wave16LeagueFormulas.ComputeMapEffectiveIiq(85, 30, 12);
            _ = Wave16LeagueFormulas.ComputeDelveDarknessDps(5000, 12, 60);
        }
        long a0 = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 500; i++) _ = Game.ComputeLinkSkillManaCost(100, 25);
        long a1 = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 500; i++) _ = Wave15QuantityFormulas.ComputeBleedBaseDps(500, 1, 0);
        long a2 = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 500; i++) _ = Wave15QuantityFormulas.ComputeScorchEffect(400, 1000, 30);
        long a3 = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 500; i++) _ = Wave16LeagueFormulas.ComputeMapEffectiveIiq(85, 30, 12);
        long a4 = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 500; i++) _ = Wave16LeagueFormulas.ComputeDelveDarknessDps(5000, 12, 60);
        long a5 = GC.GetAllocatedBytesForCurrentThread();

        Assert.Equal((0L, 0L, 0L, 0L, 0L), (a1 - a0, a2 - a1, a3 - a2, a4 - a3, a5 - a4));

        // Randomized 100% parity sweep across Wave 13, Wave 15, and Wave 16 formulas!
        var rng = new Random(131516);
        void CheckInt(Func<int> fn, string name)
        {
            Quantities.UseTable = false;
            int expected = fn();
            Quantities.UseTable = true;
            int actual = fn();
            Assert.True(expected == actual, $"{name}: code={expected} != table={actual}");
        }
        void CheckDouble(Func<double> fn, string name)
        {
            Quantities.UseTable = false;
            double expected = fn();
            Quantities.UseTable = true;
            double actual = fn();
            Assert.True(Math.Abs(expected - actual) <= 1e-9 * Math.Max(1.0, Math.Abs(expected)),
                $"{name}: code={expected} != table={actual}");
        }

        try
        {
            for (int iter = 0; iter < 500; iter++)
            {
                int i1 = rng.Next(-50, 500), i2 = rng.Next(-50, 300), i3 = rng.Next(-20, 200), i4 = rng.Next(-20, 100);
                int b1 = rng.Next(0, 2), b2 = rng.Next(0, 2), tier = rng.Next(1, 17), rndIdx = rng.Next(0, 13), areaLvl = rng.Next(68, 85), altarIdx = rng.Next(0, 5), wave = rng.Next(1, 31);
                double d1 = rng.NextDouble() * 5000.0, d2 = rng.NextDouble() * 3000.0 + 1.0;

                // Wave 13
                CheckInt(() => Game.ComputeLinkSkillManaCost(i1, i2), "w13_link");
                CheckInt(() => Game.ComputeSpawnedCorpseMaxLife(i1, i2), "w13_corpse");
                CheckInt(() => Game.ComputeVaalSoulRequirement(i1, i2), "w13_vaal_req");
                CheckInt(() => Game.ComputeVaalMaxStoredUses(i1, i2), "w13_vaal_uses");
                CheckInt(() => Game.ComputeVaalDamageMorePctPerSoul(i1, i2), "w13_vaal_dmg");
                CheckInt(() => Game.ComputeVaalAuraEffectPct(i1, i2), "w13_vaal_aura");
                CheckDouble(() => Game.ComputeVaalSoulsPerSecond(i1), "w13_vaal_sec");
                CheckInt(() => Game.ComputeScarabEffectPerEmptySlot(i1, i2), "w13_scarab_slot");
                CheckDouble(() => Game.ComputeUberBossDamageTaken(d1, i2), "w13_uber");
                CheckInt(() => Game.ComputeGrowingHordesPackSize(i1, i2), "w13_gh");
                CheckInt(() => Game.ComputeSulphiteBossGrant(tier, i1, i2, i3), "w13_sulph_boss");
                CheckDouble(() => Game.ComputeScarabDropWeight(d1, i2), "w13_scarab_w");
                CheckDouble(() => Game.ComputePermillageChance(i1), "w13_permil");
                CheckDouble(() => Game.ComputePermyriadChance(i1), "w13_permyr");
                CheckInt(() => Game.ComputeEncounterSpawnChance(i1, i2, b1), "w13_enc");
                CheckInt(() => Game.ComputeAbyssChanceFromPackSize(i1, i2), "w13_abyss_pack");
                CheckDouble(() => Game.ComputeUltimatumRoundRadius(d1, i2, rndIdx), "w13_ult_rad");

                // Wave 15
                CheckDouble(() => Wave15QuantityFormulas.ComputeConversionPortion(d1, i2), "w15_conv");
                CheckDouble(() => Wave15QuantityFormulas.ComputeAddedAsExtraDamage(d1, i2), "w15_extra");
                CheckInt(() => Wave15QuantityFormulas.ComputePenetratedResistance(i1, i2, i3), "w15_pen");
                CheckInt(() => Wave15QuantityFormulas.ComputeInvertedResistance(i1, b1), "w15_inv");
                CheckInt(() => Wave15QuantityFormulas.ComputeScorchEffect(d1, d2, i2), "w15_scorch");
                CheckInt(() => Wave15QuantityFormulas.ComputeBrittleEffect(d1, d2, i2), "w15_brittle");
                CheckInt(() => Wave15QuantityFormulas.ComputeSapEffect(d1, d2, i2), "w15_sap");
                CheckDouble(() => Wave15QuantityFormulas.ComputeBleedBaseDps(d1, b1, b2), "w15_bleed");
                CheckDouble(() => Wave15QuantityFormulas.ComputeBleedDurationSeconds(i1, i2), "w15_bleed_dur");
                CheckDouble(() => Wave15QuantityFormulas.ComputeIgniteBaseDps(d1, i1, i2), "w15_ignite");
                CheckDouble(() => Wave15QuantityFormulas.ComputePoisonBaseDps(d1, i1, i2), "w15_poison");
                CheckDouble(() => Wave15QuantityFormulas.ComputeLeechInstanceRate(d1, i1, i2), "w15_leech_r");
                CheckDouble(() => Wave15QuantityFormulas.ComputeLeechTotalCap(d1, i1, i2), "w15_leech_c");
                CheckDouble(() => Wave15QuantityFormulas.ComputeLeechInstanceDuration(d1, i1, d2), "w15_leech_d");
                CheckInt(() => Wave15QuantityFormulas.ComputeMaxTotems(i1, i2, b1), "w15_totem");
                CheckInt(() => Wave15QuantityFormulas.ComputeMinionEffectiveLife(i1, i2, i3), "w15_min_life");
                CheckDouble(() => Wave15QuantityFormulas.ComputeAuraEffectiveRadius(d1, i2), "w15_aura_rad");
                CheckInt(() => Wave15QuantityFormulas.ComputeCurseScaledStat(i1, i2, i3), "w15_curse");
                CheckInt(() => Wave15QuantityFormulas.ComputeSkillManaCost(i1, i2, i3, i4), "w15_mana");
                CheckInt(() => Wave15QuantityFormulas.ComputeElusiveEffectAtAge(i1, d1 / 100.0, i2), "w15_elusive");

                // Wave 16
                CheckInt(() => Wave16LeagueFormulas.ComputeMapEffectiveIiq(i1, i2, i3), "w16_iiq");
                CheckInt(() => Wave16LeagueFormulas.ComputeMapEffectiveIir(i1, i2, i3), "w16_iir");
                CheckInt(() => Wave16LeagueFormulas.ComputeMapEffectivePackSize(i1, i2, i3), "w16_pack");
                CheckInt(() => Wave16LeagueFormulas.ComputeDeliriumDamageReduction(i1), "w16_deli_dr");
                CheckInt(() => Wave16LeagueFormulas.ComputeSanctumResolveHitLoss(i1, i2, b1), "w16_sanc_loss");
                CheckInt(() => Wave16LeagueFormulas.ComputeSanctumMerchantPrice(i1, i2), "w16_sanc_price");
                CheckDouble(() => Wave16LeagueFormulas.ComputeHeistAlertGain(d1, i2), "w16_heist_alert");
                CheckDouble(() => Wave16LeagueFormulas.ComputeDelveDarknessDps(d1, i1, i2), "w16_delve_dark");
                CheckInt(() => Wave16LeagueFormulas.ComputeExpeditionArtifactStack(i1, areaLvl, i2), "w16_exp_art");
                CheckDouble(() => Wave16LeagueFormulas.ComputeBlightTowerDamage(d1, i1, i2), "w16_blight_dmg");
                CheckInt(() => Wave16LeagueFormulas.ComputeRitualTributeGain(i1, i2, altarIdx), "w16_ritual");
                CheckInt(() => Wave16LeagueFormulas.ComputeUltimatumMaxRounds(i1, b1), "w16_ult_rnd");
                CheckInt(() => Wave16LeagueFormulas.ComputeHarvestLifeforceQty(i1, i2, i3), "w16_harvest");
                CheckInt(() => Wave16LeagueFormulas.ComputeSettlersGoldDrop(i1, i2, i3), "w16_gold");
                CheckDouble(() => Wave16LeagueFormulas.ComputeSimulacrumWaveLifeMult(wave), "w16_simu_life");
            }
        }
        finally
        {
            Quantities.UseTable = true;
        }
    }
}
