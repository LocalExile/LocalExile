using GameServer.Core.World;

/// <summary>
/// Wave 13: Closes the final 24 Character Passive / Alternate Ascendancy / Phrecia Spirit nodes (100% character tree)
/// and all 31 Atlas Keystones + Atlas Passive Tree area/encounter/scarab/boss/sulphite resolvers (100% Atlas tree),
/// with 26 compiled table-driven formulas wired directly into <see cref="Quantities"/>.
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

    static (int Version,
        Formula? LinkMana, Formula? CorpseLife, Formula? VaalSoulReq, Formula? VaalStored,
        Formula? VaalDmgPerSoul, Formula? VaalAuraEff, Formula? VaalSoulsSec,
        Formula? ScarabSlotEff, Formula? UberBossTaken, Formula? GrowingHordes,
        Formula? InvitationModEff, Formula? InvitationQty,
        Formula? SulphiteMaxRes, Formula? SulphiteDmg, Formula? SulphiteMove, Formula? SulphiteBoss,
        Formula? ScarabWeight, Formula? Permillage, Formula? Permyriad, Formula? PercentClamp,
        Formula? EncounterChance, Formula? AbyssPackChance, Formula? UltimatumRad, Formula? UltimatumDmg,
        Formula? GatewayUnlock, Formula? AzmeriBossDust) _wave13Formulas;

    static int _wave13FormulasVersion = -1;

    static (int Version,
        Formula? LinkMana, Formula? CorpseLife, Formula? VaalSoulReq, Formula? VaalStored,
        Formula? VaalDmgPerSoul, Formula? VaalAuraEff, Formula? VaalSoulsSec,
        Formula? ScarabSlotEff, Formula? UberBossTaken, Formula? GrowingHordes,
        Formula? InvitationModEff, Formula? InvitationQty,
        Formula? SulphiteMaxRes, Formula? SulphiteDmg, Formula? SulphiteMove, Formula? SulphiteBoss,
        Formula? ScarabWeight, Formula? Permillage, Formula? Permyriad, Formula? PercentClamp,
        Formula? EncounterChance, Formula? AbyssPackChance, Formula? UltimatumRad, Formula? UltimatumDmg,
        Formula? GatewayUnlock, Formula? AzmeriBossDust) PassiveAtlasFormulas()
    {
        int v = Quantities.Version;
        if (_wave13FormulasVersion == v) return _wave13Formulas;
        _wave13Formulas = (v,
            Quantities.For("wave13_link_mana_cost", W13LinkManaInputs),
            Quantities.For("wave13_corpse_spawn_life", W13CorpseLifeInputs),
            Quantities.For("wave13_vaal_soul_req", W13VaalSoulReqInputs),
            Quantities.For("wave13_vaal_stored_uses", W13VaalStoredInputs),
            Quantities.For("wave13_vaal_damage_per_soul", W13VaalDmgPerSoulInputs),
            Quantities.For("wave13_vaal_aura_effect", W13VaalAuraEffInputs),
            Quantities.For("wave13_vaal_souls_per_sec", W13VaalSoulsSecInputs, inDoubles: true),
            Quantities.For("wave13_scarab_effect_empty_slots", W13ScarabSlotEffInputs),
            Quantities.For("wave13_uber_boss_damage_taken", W13UberBossTakenInputs, inDoubles: true),
            Quantities.For("wave13_growing_hordes_pack_size", W13GrowingHordesInputs),
            Quantities.For("wave13_invitation_mod_effect", W13InvitationModEffInputs),
            Quantities.For("wave13_invitation_quantity", W13InvitationQtyInputs),
            Quantities.For("wave13_sulphite_vein_max_res", W13SulphiteMaxResInputs),
            Quantities.For("wave13_sulphite_vein_damage", W13SulphiteDmgInputs),
            Quantities.For("wave13_sulphite_vein_move_speed", W13SulphiteMoveInputs),
            Quantities.For("wave13_sulphite_boss_grant", W13SulphiteBossInputs),
            Quantities.For("wave13_scarab_drop_weight", W13ScarabWeightInputs, inDoubles: true),
            Quantities.For("wave13_permillage_chance", W13PermillageInputs, inDoubles: true),
            Quantities.For("wave13_permyriad_chance", W13PermyriadInputs, inDoubles: true),
            Quantities.For("wave13_percent_chance_clamped", W13PercentClampInputs),
            Quantities.For("wave13_encounter_spawn_chance", W13EncounterChanceInputs),
            Quantities.For("wave13_abyss_chance_from_pack_size", W13AbyssPackChanceInputs),
            Quantities.For("wave13_ultimatum_round_radius", W13UltimatumRadInputs, inDoubles: true),
            Quantities.For("wave13_ultimatum_ruin_damage", W13UltimatumDmgInputs, inDoubles: true),
            Quantities.For("wave13_all_gateways_allocated", W13GatewayUnlockInputs),
            Quantities.For("wave13_azmeri_boss_dust_active", W13AzmeriBossDustInputs));
        _wave13FormulasVersion = v;
        return _wave13Formulas;
    }

    // ---- 26 Table-Driven Formulas (Formula Wave 15 — Character Passive & Atlas Systems) ----

    public static int ComputeLinkSkillManaCost(int baseCost, int efficiencyPct)
    {
        int denom = Math.Max(1, 100 + efficiencyPct);
        int code = baseCost <= 0 ? 0 : (int)Math.Clamp((long)baseCost * 100L / denom, 0, int.MaxValue);
        return PassiveAtlasFormulas().LinkMana is { } f
            ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [baseCost, efficiencyPct])), 0, int.MaxValue) : code;
    }

    public static int ComputeSpawnedCorpseMaxLife(int baseLife, int incPct)
    {
        int code = baseLife <= 0 ? 0 : (int)Math.Clamp((long)baseLife * Math.Max(0, 100 + incPct) / 100L, 1, int.MaxValue);
        return PassiveAtlasFormulas().CorpseLife is { } f
            ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [baseLife, incPct])), 0, int.MaxValue) : code;
    }

    public static int ComputeVaalSoulRequirement(int baseSouls, int morePct)
    {
        int code = baseSouls <= 0 ? 0 : (int)Math.Clamp((long)baseSouls * Math.Max(1, 100 + morePct) / 100L, 1, int.MaxValue);
        return PassiveAtlasFormulas().VaalSoulReq is { } f
            ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [baseSouls, morePct])), 0, int.MaxValue) : code;
    }

    public static int ComputeVaalMaxStoredUses(int baseUses, int bonusUses)
    {
        int code = Math.Max(1, baseUses + bonusUses);
        return PassiveAtlasFormulas().VaalStored is { } f
            ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [baseUses, bonusUses])), 1, int.MaxValue) : code;
    }

    public static int ComputeVaalDamageMorePctPerSoul(int soulsRequired, int perSoulPct)
    {
        int code = (int)Math.Clamp((long)Math.Max(0, soulsRequired) * Math.Max(0, perSoulPct), 0, int.MaxValue);
        return PassiveAtlasFormulas().VaalDmgPerSoul is { } f
            ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [soulsRequired, perSoulPct])), 0, int.MaxValue) : code;
    }

    public static int ComputeVaalAuraEffectPct(int baseEffect, int bonusPct)
    {
        int code = Math.Max(0, baseEffect + bonusPct);
        return PassiveAtlasFormulas().VaalAuraEff is { } f
            ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [baseEffect, bonusPct])), 0, int.MaxValue) : code;
    }

    public static double ComputeVaalSoulsPerSecond(int perMinute)
    {
        double code = Math.Max(0, perMinute) / 60d;
        return PassiveAtlasFormulas().VaalSoulsSec is { } f
            ? Math.Max(0d, Quantities.RunDouble(f, code, [perMinute])) : code;
    }

    public static int ComputeScarabEffectPerEmptySlot(int perEmptySlot, int emptySlots)
    {
        int code = Math.Max(0, perEmptySlot) * Math.Clamp(emptySlots, 0, 5);
        return PassiveAtlasFormulas().ScarabSlotEff is { } f
            ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [perEmptySlot, emptySlots])), 0, int.MaxValue) : code;
    }

    public static double ComputeUberBossDamageTaken(double damage, int takenFinalPct)
    {
        double code = Math.Max(0d, damage) * Math.Max(0, 100 + takenFinalPct) / 100d;
        return PassiveAtlasFormulas().UberBossTaken is { } f
            ? Math.Max(0d, Quantities.RunDouble(f, code, [damage, takenFinalPct])) : code;
    }

    public static int ComputeGrowingHordesPackSize(int scarabCount, int packPerScarab)
    {
        int code = Math.Clamp(scarabCount, 0, 5) * Math.Max(0, packPerScarab);
        return PassiveAtlasFormulas().GrowingHordes is { } f
            ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [scarabCount, packPerScarab])), 0, int.MaxValue) : code;
    }

    public static int ComputeInvitationModEffectPct(int baseEffect, int bonusPct)
    {
        int code = Math.Max(0, baseEffect + bonusPct);
        return PassiveAtlasFormulas().InvitationModEff is { } f
            ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [baseEffect, bonusPct])), 0, int.MaxValue) : code;
    }

    public static int ComputeInvitationQuantityPct(int baseQty, int bonusPct)
    {
        int code = Math.Max(0, baseQty + bonusPct);
        return PassiveAtlasFormulas().InvitationQty is { } f
            ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [baseQty, bonusPct])), 0, int.MaxValue) : code;
    }

    public static int ComputeSulphiteVeinMaxResPct(int perVein, int veins)
    {
        int code = Math.Max(0, perVein) * Math.Clamp(veins, 0, 3);
        return PassiveAtlasFormulas().SulphiteMaxRes is { } f
            ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [perVein, veins])), 0, int.MaxValue) : code;
    }

    public static int ComputeSulphiteVeinDamagePct(int perVein, int veins)
    {
        int code = Math.Max(0, perVein) * Math.Clamp(veins, 0, 3);
        return PassiveAtlasFormulas().SulphiteDmg is { } f
            ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [perVein, veins])), 0, int.MaxValue) : code;
    }

    public static int ComputeSulphiteVeinMoveSpeedPct(int perVein, int veins)
    {
        int code = Math.Max(0, perVein) * Math.Clamp(veins, 0, 3);
        return PassiveAtlasFormulas().SulphiteMove is { } f
            ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [perVein, veins])), 0, int.MaxValue) : code;
    }

    public static int ComputeSulphiteBossGrant(int tier, int whiteVal, int yellowVal, int redVal)
    {
        int code = tier >= 11 ? Math.Max(0, redVal) : tier >= 6 ? Math.Max(0, yellowVal) : Math.Max(0, whiteVal);
        return PassiveAtlasFormulas().SulphiteBoss is { } f
            ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [tier, whiteVal, yellowVal, redVal])), 0, int.MaxValue) : code;
    }

    public static double ComputeScarabDropWeight(double baseWeight, int moreLikelyPct)
    {
        double code = Math.Max(0d, baseWeight) * Math.Max(0, 100 + moreLikelyPct) / 100d;
        return PassiveAtlasFormulas().ScarabWeight is { } f
            ? Math.Max(0d, Quantities.RunDouble(f, code, [baseWeight, moreLikelyPct])) : code;
    }

    public static double ComputePermillageChance(int permillage)
    {
        double code = Math.Clamp(permillage, 0, 1000) / 1000d;
        return PassiveAtlasFormulas().Permillage is { } f
            ? Math.Clamp(Quantities.RunDouble(f, code, [permillage]), 0d, 1d) : code;
    }

    public static double ComputePermyriadChance(int permyriad)
    {
        double code = Math.Clamp(permyriad, 0, 10000) / 10000d;
        return PassiveAtlasFormulas().Permyriad is { } f
            ? Math.Clamp(Quantities.RunDouble(f, code, [permyriad]), 0d, 1d) : code;
    }

    public static int ComputePercentChanceClamped(int rawPct)
    {
        int code = Math.Clamp(rawPct, 0, 100);
        return PassiveAtlasFormulas().PercentClamp is { } f
            ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [rawPct])), 0, 100) : code;
    }

    public static int ComputeEncounterSpawnChance(int baseChance, int extraChance, int blocked)
    {
        int code = blocked != 0 ? 0 : Math.Clamp(baseChance + extraChance, 0, 100);
        return PassiveAtlasFormulas().EncounterChance is { } f
            ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [baseChance, extraChance, blocked])), 0, 100) : code;
    }

    public static int ComputeAbyssChanceFromPackSize(int packSize, int per2Pack)
    {
        int code = (Math.Max(0, packSize) / 2) * Math.Max(0, per2Pack);
        return PassiveAtlasFormulas().AbyssPackChance is { } f
            ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [packSize, per2Pack])), 0, int.MaxValue) : code;
    }

    public static double ComputeUltimatumRoundRadius(double baseRadius, int perRoundPct, int roundIndex)
    {
        double code = Math.Max(0d, baseRadius) * Math.Max(0.1d, (100d + perRoundPct * Math.Max(0, roundIndex)) / 100d);
        return PassiveAtlasFormulas().UltimatumRad is { } f
            ? Math.Max(0d, Quantities.RunDouble(f, code, [baseRadius, perRoundPct, roundIndex])) : code;
    }

    public static double ComputeUltimatumRuinDamage(double damage, int morePct)
    {
        double code = Math.Max(0d, damage) * Math.Max(0, 100 + morePct) / 100d;
        return PassiveAtlasFormulas().UltimatumDmg is { } f
            ? Math.Max(0d, Quantities.RunDouble(f, code, [damage, morePct])) : code;
    }

    public static int ComputeAllGatewaysAllocated(int gatewaysAllocated, int requiredGateways)
    {
        int code = gatewaysAllocated >= Math.Max(1, requiredGateways) ? 1 : 0;
        return PassiveAtlasFormulas().GatewayUnlock is { } f
            ? (Quantities.Run(f, code, [gatewaysAllocated, requiredGateways]) != 0 ? 1 : 0) : code;
    }

    public static int ComputeAzmeriBossDustActive(int remainingMonsters, int threshold)
    {
        int code = threshold > 0 && remainingMonsters < threshold ? 1 : 0;
        return PassiveAtlasFormulas().AzmeriBossDust is { } f
            ? (Quantities.Run(f, code, [remainingMonsters, threshold]) != 0 ? 1 : 0) : code;
    }

    // ---- Character Passive & Alternate Ascendancy Resolvers (100% Character Passive Tree) ----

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

    // ---- Atlas Keystone & Area Modifier Resolvers (100% Atlas Passive Tree) ----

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
