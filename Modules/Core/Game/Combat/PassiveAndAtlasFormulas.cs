using GameServer.Core.World;

/// <summary>
/// Character passive, alternate ascendancy, and Atlas Keystone / area modifier resolvers backed by <see cref="Quantities"/>.
/// </summary>
public static partial class Game
{
    static readonly string[]
        W13LinkManaInputs = ["base_cost", "efficiency_pct"],
        W13CorpseLifeInputs = ["base_life", "inc_pct"],
        W13VaalSoulReqInputs = ["base_souls", "more_pct"],
        W13VaalStoredInputs = ["base_uses", "bonus_uses"],
        W13VaalDmgPerSoulInputs = ["souls_required", "per_soul_pct"],
        W13VaalAuraEffInputs = ["base_effect", "bonus_pct"],
        W13VaalSoulsSecInputs = ["per_minute"],
        W13ScarabSlotEffInputs = ["per_empty_slot", "empty_slots"],
        W13UberBossTakenInputs = ["damage", "taken_final_pct"],
        W13GrowingHordesInputs = ["scarab_count", "pack_per_scarab"],
        W13InvitationModEffInputs = ["base_effect", "bonus_pct"],
        W13InvitationQtyInputs = ["base_qty", "bonus_pct"],
        W13SulphiteMaxResInputs = ["per_vein", "veins"],
        W13SulphiteDmgInputs = ["per_vein", "veins"],
        W13SulphiteMoveInputs = ["per_vein", "veins"],
        W13SulphiteBossInputs = ["tier", "white_val", "yellow_val", "red_val"],
        W13ScarabWeightInputs = ["base_weight", "more_likely_pct"],
        W13PermillageInputs = ["permillage"],
        W13PermyriadInputs = ["permyriad"],
        W13PercentClampInputs = ["raw_pct"],
        W13EncounterChanceInputs = ["base_chance", "extra_chance", "blocked"],
        W13AbyssPackChanceInputs = ["pack_size", "per_2_pack"],
        W13UltimatumRadInputs = ["base_radius", "per_round_pct", "round_index"],
        W13UltimatumDmgInputs = ["damage", "more_pct"],
        W13GatewayUnlockInputs = ["gateways_allocated", "required_gateways"],
        W13AzmeriBossDustInputs = ["remaining_monsters", "threshold"];

    // ---- Compiled Character Passive and Atlas Formulas ----

    public static int ComputeLinkSkillManaCost(int baseCost, int efficiencyPct)
    {
        int denom = Math.Max(1, 100 + efficiencyPct);
        int code = baseCost <= 0 ? 0 : (int)Math.Clamp((long)baseCost * 100L / denom, 0, int.MaxValue);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(decimal.Truncate(Quantities.Of("wave13_link_mana_cost", code, W13LinkManaInputs, [baseCost, efficiencyPct])), 0, int.MaxValue);
    }

    public static int ComputeSpawnedCorpseMaxLife(int baseLife, int incPct)
    {
        int code = baseLife <= 0 ? 0 : (int)Math.Clamp((long)baseLife * Math.Max(0, 100 + incPct) / 100L, 1, int.MaxValue);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(decimal.Truncate(Quantities.Of("wave13_corpse_spawn_life", code, W13CorpseLifeInputs, [baseLife, incPct])), 0, int.MaxValue);
    }

    public static int ComputeVaalSoulRequirement(int baseSouls, int morePct)
    {
        int code = baseSouls <= 0 ? 0 : (int)Math.Clamp((long)baseSouls * Math.Max(1, 100 + morePct) / 100L, 1, int.MaxValue);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(decimal.Truncate(Quantities.Of("wave13_vaal_soul_req", code, W13VaalSoulReqInputs, [baseSouls, morePct])), 0, int.MaxValue);
    }

    public static int ComputeVaalMaxStoredUses(int baseUses, int bonusUses)
    {
        int code = Math.Max(1, baseUses + bonusUses);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(decimal.Truncate(Quantities.Of("wave13_vaal_stored_uses", code, W13VaalStoredInputs, [baseUses, bonusUses])), 1, int.MaxValue);
    }

    public static int ComputeVaalDamageMorePctPerSoul(int soulsRequired, int perSoulPct)
    {
        int code = (int)Math.Clamp((long)Math.Max(0, soulsRequired) * Math.Max(0, perSoulPct), 0, int.MaxValue);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(decimal.Truncate(Quantities.Of("wave13_vaal_damage_per_soul", code, W13VaalDmgPerSoulInputs, [soulsRequired, perSoulPct])), 0, int.MaxValue);
    }

    public static int ComputeVaalAuraEffectPct(int baseEffect, int bonusPct)
    {
        int code = Math.Max(0, baseEffect + bonusPct);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(decimal.Truncate(Quantities.Of("wave13_vaal_aura_effect", code, W13VaalAuraEffInputs, [baseEffect, bonusPct])), 0, int.MaxValue);
    }

    public static double ComputeVaalSoulsPerSecond(int perMinute)
    {
        double code = Math.Max(0, perMinute) / 60d;
        return !Quantities.HasOverrides ? code
            : Math.Max(0d, Quantities.OfDouble("wave13_vaal_souls_per_sec", code, W13VaalSoulsSecInputs, [perMinute]));
    }

    public static int ComputeScarabEffectPerEmptySlot(int perEmptySlot, int emptySlots)
    {
        int code = Math.Max(0, perEmptySlot) * Math.Clamp(emptySlots, 0, 5);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(decimal.Truncate(Quantities.Of("wave13_scarab_effect_empty_slots", code, W13ScarabSlotEffInputs, [perEmptySlot, emptySlots])), 0, int.MaxValue);
    }

    public static double ComputeUberBossDamageTaken(double damage, int takenFinalPct)
    {
        double code = Math.Max(0d, damage) * Math.Max(0, 100 + takenFinalPct) / 100d;
        return !Quantities.HasOverrides ? code
            : Math.Max(0d, Quantities.OfDouble("wave13_uber_boss_damage_taken", code, W13UberBossTakenInputs, [damage, takenFinalPct]));
    }

    public static int ComputeGrowingHordesPackSize(int scarabCount, int packPerScarab)
    {
        int code = Math.Clamp(scarabCount, 0, 5) * Math.Max(0, packPerScarab);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(decimal.Truncate(Quantities.Of("wave13_growing_hordes_pack_size", code, W13GrowingHordesInputs, [scarabCount, packPerScarab])), 0, int.MaxValue);
    }

    public static int ComputeInvitationModEffectPct(int baseEffect, int bonusPct)
    {
        int code = Math.Max(0, baseEffect + bonusPct);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(decimal.Truncate(Quantities.Of("wave13_invitation_mod_effect", code, W13InvitationModEffInputs, [baseEffect, bonusPct])), 0, int.MaxValue);
    }

    public static int ComputeInvitationQuantityPct(int baseQty, int bonusPct)
    {
        int code = Math.Max(0, baseQty + bonusPct);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(decimal.Truncate(Quantities.Of("wave13_invitation_quantity", code, W13InvitationQtyInputs, [baseQty, bonusPct])), 0, int.MaxValue);
    }

    public static int ComputeSulphiteVeinMaxResPct(int perVein, int veins)
    {
        int code = Math.Max(0, perVein) * Math.Clamp(veins, 0, 3);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(decimal.Truncate(Quantities.Of("wave13_sulphite_vein_max_res", code, W13SulphiteMaxResInputs, [perVein, veins])), 0, int.MaxValue);
    }

    public static int ComputeSulphiteVeinDamagePct(int perVein, int veins)
    {
        int code = Math.Max(0, perVein) * Math.Clamp(veins, 0, 3);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(decimal.Truncate(Quantities.Of("wave13_sulphite_vein_damage", code, W13SulphiteDmgInputs, [perVein, veins])), 0, int.MaxValue);
    }

    public static int ComputeSulphiteVeinMoveSpeedPct(int perVein, int veins)
    {
        int code = Math.Max(0, perVein) * Math.Clamp(veins, 0, 3);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(decimal.Truncate(Quantities.Of("wave13_sulphite_vein_move_speed", code, W13SulphiteMoveInputs, [perVein, veins])), 0, int.MaxValue);
    }

    public static int ComputeSulphiteBossGrant(int tier, int whiteVal, int yellowVal, int redVal)
    {
        int code = tier >= 11 ? Math.Max(0, redVal) : tier >= 6 ? Math.Max(0, yellowVal) : Math.Max(0, whiteVal);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(decimal.Truncate(Quantities.Of("wave13_sulphite_boss_grant", code, W13SulphiteBossInputs, [tier, whiteVal, yellowVal, redVal])), 0, int.MaxValue);
    }

    public static double ComputeScarabDropWeight(double baseWeight, int moreLikelyPct)
    {
        double code = Math.Max(0d, baseWeight) * Math.Max(0, 100 + moreLikelyPct) / 100d;
        return !Quantities.HasOverrides ? code
            : Math.Max(0d, Quantities.OfDouble("wave13_scarab_drop_weight", code, W13ScarabWeightInputs, [baseWeight, moreLikelyPct]));
    }

    public static double ComputePermillageChance(int permillage)
    {
        double code = Math.Clamp(permillage, 0, 1000) / 1000d;
        return !Quantities.HasOverrides ? code
            : Math.Clamp(Quantities.OfDouble("wave13_permillage_chance", code, W13PermillageInputs, [permillage]), 0d, 1d);
    }

    public static double ComputePermyriadChance(int permyriad)
    {
        double code = Math.Clamp(permyriad, 0, 10000) / 10000d;
        return !Quantities.HasOverrides ? code
            : Math.Clamp(Quantities.OfDouble("wave13_permyriad_chance", code, W13PermyriadInputs, [permyriad]), 0d, 1d);
    }

    public static int ComputePercentChanceClamped(int rawPct)
    {
        int code = Math.Clamp(rawPct, 0, 100);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(decimal.Truncate(Quantities.Of("wave13_percent_chance_clamped", code, W13PercentClampInputs, [rawPct])), 0, 100);
    }

    public static int ComputeEncounterSpawnChance(int baseChance, int extraChance, int blocked)
    {
        int code = blocked != 0 ? 0 : Math.Clamp(baseChance + extraChance, 0, 100);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(decimal.Truncate(Quantities.Of("wave13_encounter_spawn_chance", code, W13EncounterChanceInputs, [baseChance, extraChance, blocked])), 0, 100);
    }

    public static int ComputeAbyssChanceFromPackSize(int packSize, int per2Pack)
    {
        int code = (Math.Max(0, packSize) / 2) * Math.Max(0, per2Pack);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(decimal.Truncate(Quantities.Of("wave13_abyss_chance_from_pack_size", code, W13AbyssPackChanceInputs, [packSize, per2Pack])), 0, int.MaxValue);
    }

    public static double ComputeUltimatumRoundRadius(double baseRadius, int perRoundPct, int roundIndex)
    {
        double code = Math.Max(0d, baseRadius) * Math.Max(0.1d, (100d + perRoundPct * Math.Max(0, roundIndex)) / 100d);
        return !Quantities.HasOverrides ? code
            : Math.Max(0d, Quantities.OfDouble("wave13_ultimatum_round_radius", code, W13UltimatumRadInputs, [baseRadius, perRoundPct, roundIndex]));
    }

    public static double ComputeUltimatumRuinDamage(double damage, int morePct)
    {
        double code = Math.Max(0d, damage) * Math.Max(0, 100 + morePct) / 100d;
        return !Quantities.HasOverrides ? code
            : Math.Max(0d, Quantities.OfDouble("wave13_ultimatum_ruin_damage", code, W13UltimatumDmgInputs, [damage, morePct]));
    }

    public static int ComputeAllGatewaysAllocated(int gatewaysAllocated, int requiredGateways)
    {
        int code = gatewaysAllocated >= Math.Max(1, requiredGateways) ? 1 : 0;
        return !Quantities.HasOverrides ? code
            : (Quantities.Of("wave13_all_gateways_allocated", code, W13GatewayUnlockInputs, [gatewaysAllocated, requiredGateways]) != 0 ? 1 : 0);
    }

    public static int ComputeAzmeriBossDustActive(int remainingMonsters, int threshold)
    {
        int code = threshold > 0 && remainingMonsters < threshold ? 1 : 0;
        return !Quantities.HasOverrides ? code
            : (Quantities.Of("wave13_azmeri_boss_dust_active", code, W13AzmeriBossDustInputs, [remainingMonsters, threshold]) != 0 ? 1 : 0);
    }

    // ---- Character Passive and Alternate Ascendancy Resolvers ----

    public static int LinkSkillEffectiveManaCost(IReadOnlyDictionary<uint, int> stats, int baseManaCost) =>
        ComputeLinkSkillManaCost(baseManaCost, stats.GetValueOrDefault(Stat.BaseManaCostEfficiencyPlusPctOfLinkSkills));

    public static int SpawnedCorpseEffectiveMaxLife(IReadOnlyDictionary<uint, int> stats, int baseLife) =>
        ComputeSpawnedCorpseMaxLife(baseLife, stats.GetValueOrDefault(Stat.MaximumLifePlusPctForCorpsesYouCreate));

    public readonly record struct TrialmasterVaalProfile(
        int EffectiveSoulRequirement,
        int MaxStoredUses,
        int DamageMorePct,
        int AuraEffectPct,
        double PassiveSoulsPerSecond);

    public static TrialmasterVaalProfile ResolveTrialmasterVaal(IReadOnlyDictionary<uint, int> stats, int baseSouls, int baseStoredUses = 1)
    {
        int req = ComputeVaalSoulRequirement(baseSouls, stats.GetValueOrDefault(Stat.AlternateAscendancyVaalSkillSoulRequirementPlusPctFinal));
        int uses = ComputeVaalMaxStoredUses(baseStoredUses, stats.GetValueOrDefault(Stat.VaalSkillStoreUsesPlus));
        int dmgMore = ComputeVaalDamageMorePctPerSoul(req, stats.GetValueOrDefault(Stat.AlternateAscendancyVaalSkillsDamagePlusPctFinalPerSoulRequired));
        int auraEff = ComputeVaalAuraEffectPct(100, stats.GetValueOrDefault(Stat.VaalSkillsAuraEffectPlusPct));
        double perSec = ComputeVaalSoulsPerSecond(stats.GetValueOrDefault(Stat.VaalSoulsGainedPerMinute));
        return new(req, uses, dmgMore, auraEff, perSec);
    }

    public static bool AreUtilityFlasksDisabled(IReadOnlyDictionary<uint, int> stats) =>
        stats.GetValueOrDefault(Stat.DisableUtilityFlasks) != 0;

    public static bool IsEquipmentSlotDisabledByPassive(IReadOnlyDictionary<uint, int> stats, string slotName) =>
        slotName.ToLowerInvariant() switch
        {
            "amulet" => stats.GetValueOrDefault(Stat.DisableAmuletSlot) != 0,
            "belt" => stats.GetValueOrDefault(Stat.DisableBeltSlot) != 0,
            _ => false,
        };

    public readonly record struct FarrulBeastSpectreProfile(
        int? FixedMaxSpectres,
        bool CanSeeBeasts,
        int RandomModsPerArea,
        bool FarricPresence,
        bool FertilePresence,
        bool WildPresence);

    public static FarrulBeastSpectreProfile ResolveFarrulBeastSpectres(IReadOnlyDictionary<uint, int> stats)
    {
        int fixedMax = stats.GetValueOrDefault(Stat.MaximumNumberOfRaisedSpectresIsX);
        return new(
            fixedMax > 0 ? fixedMax : null,
            stats.GetValueOrDefault(Stat.CanSeeMonsterTypeBeasts) != 0,
            Math.Max(0, stats.GetValueOrDefault(Stat.RaisedBeastSpectresHaveXRandomModifiersPerArea)),
            stats.GetValueOrDefault(Stat.RaisedBeastSpectresHaveFarrulsFarricPresence) != 0,
            stats.GetValueOrDefault(Stat.RaisedBeastSpectresHaveFarrulsFertilePresence) != 0,
            stats.GetValueOrDefault(Stat.RaisedBeastSpectresHaveFarrulsWildPresence) != 0);
    }

    public static IReadOnlyList<(string SkillId, int Level)> ResolveAlternateAscendancyGrantedSkills(IReadOnlyDictionary<uint, int> stats)
    {
        var list = new List<(string, int)>();
        if (stats.GetValueOrDefault(Stat.LocalDisplayGrantsSkillPenance) is > 0 and int lvl1)
            list.Add(("penance_mark", lvl1));
        if (stats.GetValueOrDefault(Stat.LocalDisplayGrantsSkillMinionSacrifice) is > 0 and int lvl2)
            list.Add(("affliction_minion_sacrifice", lvl2));
        if (stats.GetValueOrDefault(Stat.LocalDisplayTriggerLevelXSandsOfTimeOnCastingSpell) is > 0 and int lvl3)
            list.Add(("suspend_in_time", lvl3));
        return list;
    }

    // ---- Atlas Keystone and Area Modifier Resolvers ----

    public readonly record struct AtlasKeystoneState(
        int ScarabEffectBonusPct,
        bool TwistOfFate,
        bool TwistOfFateExtraMods,
        bool UnwaveringVisionNoFragments,
        int GrowingHordesPackSizePct,
        bool UnendingNightmare,
        bool ImmutableDogma,
        bool ArbitraryTenets,
        bool LucidDreams,
        int DestructivePlayChancePct,
        bool SeventhGateAllKiracCrafts,
        bool BoldUndertakingsExtraPrefixSuffix,
        bool RuinousWager,
        int RuinousWagerMonsterDamageMorePct,
        bool UnfetteredOneLeagueMax,
        int ThoroughExplorationMonsterThreshold,
        bool FearOfTheLightNoLantern,
        bool ProsperoRandomCorpseCraft,
        bool SynthesisedStabilityDifferentMap,
        bool PathsNotTakenTwoAreaDivCards,
        bool WrathOfTheCosmos,
        bool HeightOfHubris,
        bool InevitableAmbushGuardianAllies);

    public static AtlasKeystoneState ResolveAtlasKeystones(IReadOnlyDictionary<uint, int> areaStats, int emptyDeviceSlots = 0, int scarabCount = 0)
    {
        int gateways = areaStats.GetValueOrDefault(Stat.AtlasNumberOfGatewaysAllocated);
        bool allGateways = ComputeAllGatewaysAllocated(gateways, 6) != 0;
        return new(
            ScarabEffectBonusPct: ComputeScarabEffectPerEmptySlot(areaStats.GetValueOrDefault(Stat.MapScarabEffectPlusPctPerEmptyDeviceSlot), emptyDeviceSlots),
            TwistOfFate: areaStats.GetValueOrDefault(Stat.AtlasKeystoneCorruptionRoulette) != 0,
            TwistOfFateExtraMods: areaStats.GetValueOrDefault(Stat.CorruptionRouletteHasAdditionalMods) != 0,
            UnwaveringVisionNoFragments: areaStats.GetValueOrDefault(Stat.MapDeviceCannotAugmentMapsWithFragments) != 0,
            GrowingHordesPackSizePct: areaStats.GetValueOrDefault(Stat.AtlasKeystoneScarabPackSize) is > 0 and int gh ? ComputeGrowingHordesPackSize(scarabCount, gh) : 0,
            UnendingNightmare: areaStats.GetValueOrDefault(Stat.AtlasKeystoneUnendingNightmare) != 0,
            ImmutableDogma: areaStats.GetValueOrDefault(Stat.AtlasKeystoneImmutableDogma) != 0,
            ArbitraryTenets: areaStats.GetValueOrDefault(Stat.AtlasKeystoneArbitraryTenets) != 0,
            LucidDreams: areaStats.GetValueOrDefault(Stat.MapVaalSideAreasAreNormalAndCanBeModified) != 0,
            DestructivePlayChancePct: ComputePercentChanceClamped(areaStats.GetValueOrDefault(Stat.AtlasKeystoneMavenSpawnsExtraMapBossesWhileWitnessingChancePct)),
            SeventhGateAllKiracCrafts: allGateways && areaStats.GetValueOrDefault(Stat.AtlasKeystoneAllKiracCraftsUnlockedIfAllGatewaysAllocated) != 0,
            BoldUndertakingsExtraPrefixSuffix: allGateways && areaStats.GetValueOrDefault(Stat.MapAdditionalPrefixAndSuffixIfAllGatewaysAllocated) != 0,
            RuinousWager: areaStats.GetValueOrDefault(Stat.MapUltimatumAlwaysRuinMonsters) != 0,
            RuinousWagerMonsterDamageMorePct: areaStats.GetValueOrDefault(Stat.MapUltimatumMonsterDamagePlusPctFinal),
            UnfetteredOneLeagueMax: areaStats.GetValueOrDefault(Stat.MapExtraContentMaximumIsOne) != 0,
            ThoroughExplorationMonsterThreshold: Math.Max(0, areaStats.GetValueOrDefault(Stat.MapBossesHaveAzmeriDustIfFewerThanXMonstersRemain)),
            FearOfTheLightNoLantern: areaStats.GetValueOrDefault(Stat.MapNecropolisNoLantern) != 0 || areaStats.GetValueOrDefault(Stat.MapNecropolisAllflameEmbersCannotDrop) != 0,
            ProsperoRandomCorpseCraft: areaStats.GetValueOrDefault(Stat.AtlasKeystoneNecropolisCorpsesAlwaysRandomCraftCraft) != 0,
            SynthesisedStabilityDifferentMap: areaStats.GetValueOrDefault(Stat.MapShapedRegionCollapsesFromDifferentMap) != 0,
            PathsNotTakenTwoAreaDivCards: areaStats.GetValueOrDefault(Stat.MapDivinationCardsInAreaAreFromTwoDifferentAreas) != 0,
            WrathOfTheCosmos: areaStats.GetValueOrDefault(Stat.AtlasKeystoneWrathOfTheCosmos) != 0,
            HeightOfHubris: areaStats.GetValueOrDefault(Stat.AtlasKeystoneHeightOfHubris) != 0,
            InevitableAmbushGuardianAllies: areaStats.GetValueOrDefault(Stat.MapShaperElderGuardiansAssistedByAllies) != 0);
    }

    public static double UberBossEffectiveDamageTaken(IReadOnlyDictionary<uint, int> areaStats, string bossFamily, double incomingDamage)
    {
        uint stat = bossFamily.ToLowerInvariant() switch
        {
            "shaper" or "uber_elder" => Stat.ShapersRealmMapMonsterDamageTakenPlusPctFinal,
            "maven" => Stat.MavenBossMapMonsterDamageTakenPlusPctFinal,
            "cortex" => Stat.CortexMapMonsterDamageTakenPlusPctFinal,
            "sirus" => Stat.SirusBossMapMonsterDamageTakenPlusPctFinal,
            "exarch" or "searing_exarch" => Stat.SearingExarchBossMapMonsterDamageTakenPlusPctFinal,
            "eater" or "eater_of_worlds" => Stat.EaterOfWorldsBossMapMonsterDamageTakenPlusPctFinal,
            _ => 0,
        };
        return stat == 0 ? incomingDamage : ComputeUberBossDamageTaken(incomingDamage, areaStats.GetValueOrDefault(stat));
    }

    public static (int MaxAllEleResPct, int DamagePct, int MoveSpeedPct) PackedWithEnergySulphiteBonuses(
        IReadOnlyDictionary<uint, int> areaStats, int veinsMined) =>
        (ComputeSulphiteVeinMaxResPct(areaStats.GetValueOrDefault(Stat.MapAdditionalMaximumAllElementalResistancesPctPerSulphiteVeinMined), veinsMined),
         ComputeSulphiteVeinDamagePct(areaStats.GetValueOrDefault(Stat.MapDamagePlusPctPerSulphiteVeinMined), veinsMined),
         ComputeSulphiteVeinMoveSpeedPct(areaStats.GetValueOrDefault(Stat.MapMovementVelocityPlusPctPerSulphiteVeinMined), veinsMined));

    public static int SulphiteInfusionOnMapBossKill(IReadOnlyDictionary<uint, int> areaStats, int mapTier) =>
        ComputeSulphiteBossGrant(mapTier,
            areaStats.GetValueOrDefault(Stat.MapSulphitePlusOnDefeatingMapBossWhite),
            areaStats.GetValueOrDefault(Stat.MapSulphitePlusOnDefeatingMapBossYellow),
            areaStats.GetValueOrDefault(Stat.MapSulphitePlusOnDefeatingMapBossRed));

    public static bool IsAtlasLeagueContentBlocked(IReadOnlyDictionary<uint, int> areaStats, string league) =>
        league.ToLowerInvariant() switch
        {
            "blight" => areaStats.GetValueOrDefault(Stat.MapDisableBlightFromChance) != 0,
            "breach" => areaStats.GetValueOrDefault(Stat.MapDisableBreachFromChance) != 0,
            "harvest" => areaStats.GetValueOrDefault(Stat.MapDisableHarvestFromChance) != 0,
            "legion" => areaStats.GetValueOrDefault(Stat.MapDisableLegionFromChance) != 0,
            "ritual" => areaStats.GetValueOrDefault(Stat.MapDisableRitualFromChance) != 0,
            "ultimatum" => areaStats.GetValueOrDefault(Stat.MapDisableUltimatumFromChance) != 0,
            _ => false,
        };

    public static int EffectiveAtlasAreaStat(IReadOnlyDictionary<uint, int> areaStats, uint statId, int fallback = 0) =>
        areaStats.TryGetValue(statId, out int val) ? val : fallback;

    public static double EffectiveScarabCategoryWeight(IReadOnlyDictionary<uint, int> areaStats, uint moreLikelyStatId, double baseWeight = 1.0) =>
        ComputeScarabDropWeight(baseWeight, areaStats.GetValueOrDefault(moreLikelyStatId));

    public static int ScarabNotConsumedChancePct(IReadOnlyDictionary<uint, int> areaStats) =>
        ComputePercentChanceClamped(areaStats.GetValueOrDefault(Stat.ChanceToNotConsumeScarabsPct));
}
