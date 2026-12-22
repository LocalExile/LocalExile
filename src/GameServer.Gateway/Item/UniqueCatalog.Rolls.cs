using System.Collections.Frozen;
using GameServer.Core.Protocol.Instance;

public sealed partial class UniqueCatalog
{
    /// <summary>One option of a random modifier pool: the mod, its draw weight (a real number: the Forbidden jewel
    /// pools share each class's weight equally among its notables) and, when the mod's wording cannot name the choice,
    /// a label (a passive's or keystone's name). <paramref name="Values"/> pins the option's values when one mod stands
    /// for many choices (Forbidden jewels, Impossible Escape).</summary>
    public sealed record RollOption(ModCatalog.Mod Mod, double Weight = 1, string? Label = null, int[]? Values = null)
    {
        /// <summary>In a pool that <see cref="RollPool.Repeats"/>: the ids of the mods this option cannot join on the item
        /// (its own for an option drawn once).</summary>
        public IReadOnlyList<string> Excludes { get; init; } = [];
    }

    /// <summary>A random modifier pool a unique draws <paramref name="Count"/> distinct entries from, optionally
    /// keeping entries apart by <paramref name="Distinct"/> ("family" or "stats"). <see cref="ExcludeExisting"/> means
    /// options already on the item (fixed mods and earlier pools' draws) cannot be drawn again.</summary>
    public sealed record RollPool(ModSection Section, int Count, IReadOnlyList<RollOption> Options, string? Distinct = null)
    {
        internal RollSource Source { get; init; }
        public bool ExcludeExisting { get; init; }

        /// <summary>The same option can be drawn again, also after an earlier pool drew it, unless an option's
        /// <see cref="RollOption.Excludes"/> forbids it.</summary>
        public bool Repeats { get; init; }

        /// <summary>From this item level the pool draws <see cref="HighLevelCount"/> rows instead of the base count;
        /// set only when that is more (Watcher's Eye: 3 from item level 86). <see cref="Count"/> is the count at the
        /// definition's own item level; the export gives <see cref="BaseCount"/> instead.</summary>
        public int? HighLevel { get; init; }

        /// <summary>The group's own count, below <see cref="HighLevel"/>, whatever the definition's item level; set with it.</summary>
        public int? BaseCount { get; init; }
        public int? HighLevelCount { get; init; }
    }

    internal enum RollSource { RollGroup, ThatWhichWasTaken, RationalDoctrine, Nebulis, MilitantFaith, CorruptedImplicit, Forbidden, Impossible }

    /// <summary>The random modifier pools of <paramref name="definition"/>, in the order <see cref="Create(Definition, Random)"/>
    /// draws them. Empty when the unique's modifiers are all fixed (named <c>Variants</c> are separate lines). Pools draw
    /// <see cref="RollPool.Count"/> distinct options without replacement; <see cref="RollPool.ExcludeExisting"/> skips
    /// options already on the item (fixed mods and earlier pools' draws).</summary>
    public IReadOnlyList<RollPool> RollPools(Definition definition)
    {
        definition = ResolveVariant(definition);
        var pools = new List<RollPool>();
        if (definition.Name == "Impossible Escape")
        {
            if (ImpossibleEscapeCatalogue.All is { Count: > 0 } keystones
                && ImpossibleEscapeCatalogue.KeystoneModRow(items) is { } mod)
            {
                var options = keystones.Select(keystone => new RollOption(mod, Label: keystone.Name,
                    Values: ImpossibleEscapeCatalogue.KeystoneValues(mod, keystone))).ToArray();
                pools.Add(new RollPool(ModSection.Explicit, 1, options) { Source = RollSource.Impossible });
            }
            return pools;
        }
        if (definition.BaseTypeId == TimelessJewelCatalog.BaseId)
        {
            if (definition.Name == "Militant Faith")
            {
                var pool = TimelessJewelCatalog.DevotionModifiers(items.Mods);
                if (pool.Length >= 2)
                    pools.Add(new RollPool(ModSection.Explicit, 2, [.. pool.Select(mod => new RollOption(mod))])
                        { Source = RollSource.MilitantFaith });
            }
            return pools;
        }
        if (definition.Name.Equals("That Which Was Taken", StringComparison.Ordinal))
        {
            var candidates = ThatWhichWasTakenPool(definition);
            if (candidates.Count > 0)
                pools.Add(new RollPool(ModSection.Explicit, 4, [.. candidates.Select(mod => new RollOption(mod))], Distinct: "family")
                    { Source = RollSource.ThatWhichWasTaken });
            return pools;
        }
        if (items.Find(definition.BaseTypeId) is not { } type) return pools;
        if (definition.RollCorruptedImplicit)
        {
            var corrupted = implicitRolls.CorruptedImplicitPool(type, definition.ItemLevel, null, null);
            if (corrupted.Count > 0)
                pools.Add(new RollPool(ModSection.Implicit, 1,
                    [.. corrupted.Select(entry => new RollOption(entry.Mod, entry.Weight))])
                    { Source = RollSource.CorruptedImplicit });
        }
        foreach (var pool in RollGroupPools(definition))
            pools.Add(pool);
        if (ForbiddenJewels.Is(definition.Name))
        {
            string? variant = definition.CreationVariant;
            if (definition.Mods.Select(id => items.Mods.ById(id)).FirstOrDefault(mod => mod is { Stats.Count: > 0 }
                    && mod.Stats[0].Id is Stat.UniqueJewelGrantsNotableHashPart1 or Stat.UniqueJewelGrantsNotableHashPart2) is { } mod)
            {
                var options = ForbiddenJewels.RollOptions(variant)
                    .Select(option => new RollOption(mod, option.Weight, Label: option.Name, Values: [option.Graph])).ToArray();
                if (options.Length > 0)
                    pools.Add(new RollPool(ModSection.Explicit, 1, options) { Source = RollSource.Forbidden });
            }
        }
        if (definition.Name is "Rational Doctrine" or "Nebulis")
        {
            var pool = SynthesisImplicitsFor(items.Mods, type.Class, definition.ItemLevel);
            if (pool.Count > 0)
                pools.Add(new RollPool(ModSection.Implicit, 3, [.. pool.Select(mod => new RollOption(mod))], Distinct: "stats")
                    { Source = definition.Name == "Nebulis" ? RollSource.Nebulis : RollSource.RationalDoctrine });
        }
        return pools;
    }

    /// <summary>What the mods of Precursor's Emblem, which can repeat, cannot join. From players' research (official forum
    /// thread 2663201): a ring can have the same mod three times, but one +1 to maximum Endurance Charges, and not with
    /// Intimidate. That the other two maximums are drawn once as well is an assumption.</summary>
    static readonly Dictionary<string, string[]> PrecursorExclusions = new(StringComparer.Ordinal)
    {
        ["ChargeBonusMaximumEnduranceCharges"] = ["ChargeBonusMaximumEnduranceCharges", "ChargeBonusIntimidateOnHitEnduranceCharges"],
        ["ChargeBonusIntimidateOnHitEnduranceCharges"] = ["ChargeBonusMaximumEnduranceCharges"],
        ["ChargeBonusMaximumFrenzyCharges"] = ["ChargeBonusMaximumFrenzyCharges"],
        ["ChargeBonusMaximumPowerCharges"] = ["ChargeBonusMaximumPowerCharges"],
    };

    /// <summary>Changes the weight of an option of a unique's roll group (unique_item_roll_options: Voices' 1, 3, 5 or 7
    /// passives): receives the unique's name, the option's mod Id and its weight, and returns the one to use (0 or less
    /// leaves the option out; when that leaves too few to draw, the game's weights count). Null is the game's.</summary>
    public static Func<string, string, int, int>? RollWeightHook { get; set; }

    /// <summary>The pools of the unique's roll groups by <see cref="RollWeightHook"/>'s weights, or by the game's when
    /// those leave a pool too few options.</summary>
    IEnumerable<RollPool> RollGroupPools(Definition definition)
    {
        if (RollWeightHook is null) return RollGroupPools(definition, stockWeights: true);
        List<RollPool> hooked = [.. RollGroupPools(definition, stockWeights: false)];
        if (hooked.TrueForAll(pool => pool.Repeats ? pool.Options.Count > 0
            : pool.Options.Count(option => !definition.Mods.Contains(option.Mod.Id)) >= pool.Count)) return hooked;
        ReportTooFewOptions(definition);
        return RollGroupPools(definition, stockWeights: true);
    }

    static void ReportTooFewOptions(Definition definition) =>
        GameServer.Core.Diagnostics.HookFailures.Report("UniqueCatalog.RollWeightHook", definition.Name, "its weights leave too few options");

    IEnumerable<RollPool> RollGroupPools(Definition definition, bool stockWeights)
    {
        bool repeats = definition.Name == "Precursor's Emblem";
        foreach (var group in definition.RollGroups ?? [])
        {
            if (group.Variant is not null && group.Variant != definition.CreationVariant) continue;
            int count = group.HighLevel is int level && definition.ItemLevel >= level
                ? group.HighLevelCount ?? group.Count : group.Count;
            var options = new List<RollOption>();
            for (int i = 0; i < group.Options.Length; i++)
            {
                int weight = group.Weights is { } weights && i < weights.Length ? weights[i] : 1;
                if (!stockWeights && RollWeightHook is { } hook)
                {
                    try { weight = hook(definition.Name, group.Options[i], weight); }
                    catch (Exception ex)
                    {
                        GameServer.Core.Diagnostics.HookFailures.Report("UniqueCatalog.RollWeightHook", $"{definition.Name} {group.Options[i]}", ex.Message);
                    }
                }
                if (weight <= 0) continue;
                if (items.Mods.ById(group.Options[i]) is { } mod)
                    options.Add(new RollOption(mod, weight) { Excludes = repeats ? PrecursorExclusions.GetValueOrDefault(mod.Id, []) : [] });
            }
            yield return new RollPool(group.Section, count, options)
                {
                    Source = RollSource.RollGroup, ExcludeExisting = !repeats, Repeats = repeats,
                    HighLevel = group.HighLevel is >= 1 and <= 100 && group.HighLevelCount > group.Count ? group.HighLevel : null,
                    HighLevelCount = group.HighLevel is >= 1 and <= 100 && group.HighLevelCount > group.Count ? group.HighLevelCount : null,
                    BaseCount = group.HighLevel is >= 1 and <= 100 && group.HighLevelCount > group.Count ? group.Count : null,
                };
        }
    }

    IReadOnlyList<ModCatalog.Mod> ThatWhichWasTakenPool(Definition definition) =>
        [.. items.Mods.All.Where(m => m.Domain == 35 && m.Level <= definition.ItemLevel && m.Stats.Count > 0)];

    // Sceptre Synthesis implicit pool (poewiki synthesis_mods for ItemClass Sceptre, verified in 3.29 Mods.dat).
    // Mods.dat ships empty SpawnWeight_TagsKeys for all SynthesisImplicit* rows, so item-class pools are keyed here.
    static readonly FrozenSet<string> SceptreSynthesisImplicits = FrozenSet.ToFrozenSet(
    [
        "SynthesisImplicitAbyssJewelEffect1", "SynthesisImplicitAddedFireDamagePerStrength1",
        "SynthesisImplicitAddedLightningDamagePerIntelligence1", "SynthesisImplicitAllAttributes3",
        "SynthesisImplicitAttackDamageCorruptedItem1", "SynthesisImplicitAttackDamagePerMana1",
        "SynthesisImplicitBaseManaRegenerationOneHand1", "SynthesisImplicitBaseManaRegenerationOneHand2_",
        "SynthesisImplicitBurnDamageOneHand1", "SynthesisImplicitBurnDamageOneHand2_",
        "SynthesisImplicitBurnDamageOneHand3", "SynthesisImplicitChanceToFreeze1", "SynthesisImplicitChanceToFreeze2",
        "SynthesisImplicitChanceToFreeze3", "SynthesisImplicitChanceToIgnite1", "SynthesisImplicitChanceToIgnite2",
        "SynthesisImplicitChanceToIgnite3", "SynthesisImplicitChanceToShock1", "SynthesisImplicitChanceToShock2",
        "SynthesisImplicitChanceToShock3", "SynthesisImplicitChaosGemLevel1", "SynthesisImplicitChaosGemQuality1",
        "SynthesisImplicitChaosGemQuality2_", "SynthesisImplicitChaosResist1_", "SynthesisImplicitChaosResist2",
        "SynthesisImplicitColdAddedAsChaos1", "SynthesisImplicitColdDamageOverTimeMultiplier1",
        "SynthesisImplicitColdDamageOverTimeMultiplier2", "SynthesisImplicitColdDamageOverTimeMultiplier3_",
        "SynthesisImplicitColdGemLevel1", "SynthesisImplicitColdGemQuality1", "SynthesisImplicitColdGemQuality2",
        "SynthesisImplicitColdResist1", "SynthesisImplicitColdResist2_", "SynthesisImplicitColdResist3",
        "SynthesisImplicitColdResist4", "SynthesisImplicitCriticalMultiplier1", "SynthesisImplicitCriticalMultiplier2",
        "SynthesisImplicitCriticalMultiplier3", "SynthesisImplicitCriticalMultiplier4",
        "SynthesisImplicitCriticalMultiplier5", "SynthesisImplicitCurseEffectConductivityOneHand1",
        "SynthesisImplicitCurseEffectFlammabilityOneHand1", "SynthesisImplicitCurseEffectFrostbiteOneHand1",
        "SynthesisImplicitDamageAffectedByAuras1", "SynthesisImplicitDamageAffectedByAuras2",
        "SynthesisImplicitDamageAffectedByAuras3_", "SynthesisImplicitDamagePerEnduranceCharge1",
        "SynthesisImplicitDamagePerEnduranceChargeMinor1", "SynthesisImplicitDamagePerFrenzyCharge1_",
        "SynthesisImplicitDamagePerFrenzyChargeMinor1_", "SynthesisImplicitDamagePerPowerCharge1_",
        "SynthesisImplicitDamagePerPowerChargeMinor1___", "SynthesisImplicitDamageVSAbyssMonsters1",
        "SynthesisImplicitDamageVSAbyssMonsters2", "SynthesisImplicitDamageWithTriggeredSpellsWeapon1_",
        "SynthesisImplicitDamageWithTriggeredSpellsWeapon2", "SynthesisImplicitDexterity1",
        "SynthesisImplicitDexterity2", "SynthesisImplicitDexterity3", "SynthesisImplicitDexterityGemLevel1",
        "SynthesisImplicitDexterityGemQuality1", "SynthesisImplicitDexterityGemQuality2",
        "SynthesisImplicitDoubleDamageChanceOneHand1", "SynthesisImplicitDoubleDamageChanceOneHand2",
        "SynthesisImplicitElementalDamageHigh1__", "SynthesisImplicitElementalDamageHigh2",
        "SynthesisImplicitElementalDamageHigh3__", "SynthesisImplicitElementalPenetration1",
        "SynthesisImplicitEnduranceChargeDuration1", "SynthesisImplicitEnduranceChargeDuration2__",
        "SynthesisImplicitEnduranceChargeOnKill1", "SynthesisImplicitEnemyStunThreshold1",
        "SynthesisImplicitEnemyStunThreshold2", "SynthesisImplicitEnemyStunThreshold3", "SynthesisImplicitExplosion1_",
        "SynthesisImplicitFasterBleedWeapon1", "SynthesisImplicitFasterIgniteWeapon1_",
        "SynthesisImplicitFasterPoisonWeapon1_", "SynthesisImplicitFireAddedAsChaos1",
        "SynthesisImplicitFireGemLevel1", "SynthesisImplicitFireGemQuality1", "SynthesisImplicitFireGemQuality2",
        "SynthesisImplicitFireResist1", "SynthesisImplicitFireResist2", "SynthesisImplicitFireResist3",
        "SynthesisImplicitFireResist4", "SynthesisImplicitFreezeDuration1", "SynthesisImplicitFrenzyChargeDuration1_",
        "SynthesisImplicitFrenzyChargeDuration2_", "SynthesisImplicitFrenzyChargeOnKill1",
        "SynthesisImplicitGemLevel1_", "SynthesisImplicitGemQuality1", "SynthesisImplicitGemQuality2_",
        "SynthesisImplicitGlobalArmour1", "SynthesisImplicitGlobalArmour2", "SynthesisImplicitGlobalArmour3",
        "SynthesisImplicitGlobalEnergyShield1", "SynthesisImplicitGlobalEnergyShield2",
        "SynthesisImplicitGlobalEnergyShield3__", "SynthesisImplicitGlobalEvasion1", "SynthesisImplicitGlobalEvasion2",
        "SynthesisImplicitGlobalEvasion3", "SynthesisImplicitIgniteDuration1", "SynthesisImplicitIntelligence1",
        "SynthesisImplicitIntelligence2_", "SynthesisImplicitIntelligence3_", "SynthesisImplicitIntelligence4",
        "SynthesisImplicitIntelligence5", "SynthesisImplicitIntelligenceGemLevel1",
        "SynthesisImplicitIntelligenceGemQuality1", "SynthesisImplicitIntelligenceGemQuality2",
        "SynthesisImplicitIntimidateOnHitWeapon1", "SynthesisImplicitIntimidateOnHitWeapon2_",
        "SynthesisImplicitIntimidateOnHitWeapon3_", "SynthesisImplicitLifeLeech1", "SynthesisImplicitLifeLeech2_",
        "SynthesisImplicitLifeLeech3", "SynthesisImplicitLifeLeechOneHanded1", "SynthesisImplicitLifeOnHit1",
        "SynthesisImplicitLifeOnHit2_", "SynthesisImplicitLifeOnHit3", "SynthesisImplicitLifeOnHitOneHanded1",
        "SynthesisImplicitLightRadius1", "SynthesisImplicitLightRadius2", "SynthesisImplicitLightRadius3",
        "SynthesisImplicitLightningAddedAsChaos1", "SynthesisImplicitLightningGemLevel1",
        "SynthesisImplicitLightningGemQuality1", "SynthesisImplicitLightningGemQuality2",
        "SynthesisImplicitLightningResist1", "SynthesisImplicitLightningResist2", "SynthesisImplicitLightningResist3",
        "SynthesisImplicitLightningResist4", "SynthesisImplicitLocalAddedPhysicalDamage1",
        "SynthesisImplicitLocalAddedPhysicalDamage2", "SynthesisImplicitLocalAddedPhysicalDamage3",
        "SynthesisImplicitLocalAddedPhysicalDamage4", "SynthesisImplicitLocalAddedPhysicalDamage5",
        "SynthesisImplicitLocalAttackSpeed1_", "SynthesisImplicitLocalAttackSpeed2",
        "SynthesisImplicitLocalAttackSpeed3", "SynthesisImplicitLocalChaosDamage1",
        "SynthesisImplicitLocalChaosDamage2_", "SynthesisImplicitLocalChaosDamage3",
        "SynthesisImplicitLocalColdDamage1", "SynthesisImplicitLocalColdDamage2", "SynthesisImplicitLocalColdDamage3",
        "SynthesisImplicitLocalColdDamage4", "SynthesisImplicitLocalColdDamage5", "SynthesisImplicitLocalCrit1",
        "SynthesisImplicitLocalCrit2", "SynthesisImplicitLocalCrit3", "SynthesisImplicitLocalCrit4_",
        "SynthesisImplicitLocalCrit5", "SynthesisImplicitLocalElementalPen1_", "SynthesisImplicitLocalElementalPen2",
        "SynthesisImplicitLocalElementalPen3", "SynthesisImplicitLocalFireDamage1", "SynthesisImplicitLocalFireDamage2",
        "SynthesisImplicitLocalFireDamage3", "SynthesisImplicitLocalFireDamage4", "SynthesisImplicitLocalFireDamage5",
        "SynthesisImplicitLocalLightningDamage1", "SynthesisImplicitLocalLightningDamage2",
        "SynthesisImplicitLocalLightningDamage3_", "SynthesisImplicitLocalLightningDamage4",
        "SynthesisImplicitLocalLightningDamage5", "SynthesisImplicitLocalWeaponRange1_",
        "SynthesisImplicitLocalWeaponRange2", "SynthesisImplicitMana1", "SynthesisImplicitMana2",
        "SynthesisImplicitMana3_", "SynthesisImplicitMana4", "SynthesisImplicitMana5", "SynthesisImplicitManaLeech1",
        "SynthesisImplicitManaLeech2", "SynthesisImplicitManaLeech3", "SynthesisImplicitManaLeechOneHanded1",
        "SynthesisImplicitManaRegeneration1", "SynthesisImplicitManaRegeneration2",
        "SynthesisImplicitManaRegeneration3_", "SynthesisImplicitManaRegeneration4_",
        "SynthesisImplicitManaRegeneration5", "SynthesisImplicitMeleeGemLevel1", "SynthesisImplicitMeleeGemQuality1",
        "SynthesisImplicitMeleeGemQuality2", "SynthesisImplicitMinionDamage3", "SynthesisImplicitMinionDamage4",
        "SynthesisImplicitMinionDamage5", "SynthesisImplicitPhysicalAddedAsChaos1",
        "SynthesisImplicitPowerChargeDuration1", "SynthesisImplicitPowerChargeDuration2",
        "SynthesisImplicitPowerChargeOnKill1", "SynthesisImplicitShockDuration1",
        "SynthesisImplicitSpellAddedColdDamage1_", "SynthesisImplicitSpellAddedColdDamage2_",
        "SynthesisImplicitSpellAddedColdDamage3", "SynthesisImplicitSpellAddedColdDamage4",
        "SynthesisImplicitSpellAddedColdDamage5", "SynthesisImplicitSpellAddedFireDamage1",
        "SynthesisImplicitSpellAddedFireDamage2", "SynthesisImplicitSpellAddedFireDamage3",
        "SynthesisImplicitSpellAddedFireDamage4", "SynthesisImplicitSpellAddedFireDamage5",
        "SynthesisImplicitSpellAddedLightningDamage1", "SynthesisImplicitSpellAddedLightningDamage2",
        "SynthesisImplicitSpellAddedLightningDamage3", "SynthesisImplicitSpellAddedLightningDamage4",
        "SynthesisImplicitSpellAddedLightningDamage5", "SynthesisImplicitSpellCriticalStrikeChance1",
        "SynthesisImplicitSpellCriticalStrikeChance2", "SynthesisImplicitSpellCriticalStrikeChance3_",
        "SynthesisImplicitSpellCriticalStrikeChance4", "SynthesisImplicitSpellCriticalStrikeChance5_",
        "SynthesisImplicitSpellDamageCorruptedItem1", "SynthesisImplicitSpellDamagePerIntelligence1",
        "SynthesisImplicitSpellDamagePerMana1", "SynthesisImplicitSpellDamagePerStrength1_",
        "SynthesisImplicitSpellsDoubleDamageChance1__", "SynthesisImplicitStrength1", "SynthesisImplicitStrength2__",
        "SynthesisImplicitStrength3", "SynthesisImplicitStrength4", "SynthesisImplicitStrength5",
        "SynthesisImplicitStrengthGemLevel1", "SynthesisImplicitStrengthGemQuality1",
        "SynthesisImplicitStrengthGemQuality2__", "SynthesisImplicitStunDuration1_", "SynthesisImplicitStunDuration3_",
        "SynthesisImplicitVaalSkillDamageWeapon1", "SynthesisImplicitVaalSkillDamageWeapon2",
        "SynthesisImplicitWeaponAccuracy1", "SynthesisImplicitWeaponAccuracy2", "SynthesisImplicitWeaponAccuracy3",
        "SynthesisImplicitWeaponAccuracyHigh1", "SynthesisImplicitWeaponAllDamage1", "SynthesisImplicitWeaponAllDamage2",
        "SynthesisImplicitWeaponAllDamage3_", "SynthesisImplicitWeaponAttackDamage1",
        "SynthesisImplicitWeaponAttackDamage2", "SynthesisImplicitWeaponAttackDamage3",
        "SynthesisImplicitWeaponBleedDamage1_", "SynthesisImplicitWeaponBleedDamage2_",
        "SynthesisImplicitWeaponBleedDamage3", "SynthesisImplicitWeaponCastSpeed1_", "SynthesisImplicitWeaponCastSpeed2",
        "SynthesisImplicitWeaponCastSpeed3", "SynthesisImplicitWeaponChaosDamage1", "SynthesisImplicitWeaponChaosDamage2",
        "SynthesisImplicitWeaponChaosDamage3", "SynthesisImplicitWeaponChaosDamage4", "SynthesisImplicitWeaponColdDamage2",
        "SynthesisImplicitWeaponColdDamage3_", "SynthesisImplicitWeaponColdDamage4", "SynthesisImplicitWeaponColdDamage5",
        "SynthesisImplicitWeaponFireDamage2", "SynthesisImplicitWeaponFireDamage3", "SynthesisImplicitWeaponFireDamage4",
        "SynthesisImplicitWeaponFireDamage5", "SynthesisImplicitWeaponLightningDamage2",
        "SynthesisImplicitWeaponLightningDamage3_", "SynthesisImplicitWeaponLightningDamage4_",
        "SynthesisImplicitWeaponLightningDamage5_", "SynthesisImplicitWeaponMinionDamage1_",
        "SynthesisImplicitWeaponMinionDamage2", "SynthesisImplicitWeaponMinionDamage3",
        "SynthesisImplicitWeaponPhysicalDamage1", "SynthesisImplicitWeaponPhysicalDamage2", "SynthesisImplicitWeaponPhysicalDamage3",
        "SynthesisImplicitWeaponPoisonDamage1", "SynthesisImplicitWeaponPoisonDamage2",
        "SynthesisImplicitWeaponPoisonDamage3", "SynthesisImplicitWeaponSpellDamage1",
        "SynthesisImplicitWeaponSpellDamage2", "SynthesisImplicitWeaponSpellDamage3",
        "SynthesisImplicitWeaponSpellDamage4", "SynthesisImplicitWeaponSpellDamage5",
    ], StringComparer.Ordinal);

    /// <summary>The Synthesis implicit modifiers eligible for <paramref name="itemClass"/> up to
    /// <paramref name="itemLevel"/>. Used when rolling Synthesised uniques (Rational Doctrine, Nebulis) and when
    /// Bestiary's Synthesis implicit reroll cannot draw from empty client spawn weights.</summary>
    public static IReadOnlyList<ModCatalog.Mod> SynthesisImplicitsFor(ModCatalog mods, string itemClass, int itemLevel) => itemClass switch
    {
        "Jewel" => [.. mods.All.Where(m => m.Id.StartsWith("SynthesisImplicit", StringComparison.Ordinal)
            && m.Id.Contains("Jewel", StringComparison.Ordinal) && !m.Id.Contains("AbyssJewel", StringComparison.Ordinal)
            && m.Level <= itemLevel && m.Stats.Count > 0)],
        "Sceptre" => [.. mods.All.Where(m => SceptreSynthesisImplicits.Contains(m.Id)
            && m.Level <= itemLevel && m.Stats.Count > 0)],
        _ => [],
    };
}
