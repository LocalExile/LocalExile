using System.Text.Json;
using GameServer.Core.World;
using GameServer.Core;

/// <summary>
/// A character's level-based pools and attribute bonuses, from its class, level and allocated passives: what the server
/// sends as final stats (the client derives none, 11-skills.md §4). Path of Exile's base rules, before items and buffs,
/// with the per-level values of Metadata/Characters/Character.ot (life_per_level 12, mana_per_level 6,
/// accuracy_rating_per_level 2, base_evasion_rating 15 and no evasion per level):
/// life = (Characters.dat BaseMaxLife (38) + 12 per level + 1 per 2 strength + flat life) × (1 + increased life);
/// mana likewise with BaseMaxMana (34), 6 per level and intelligence; accuracy = (2 per level + 2 per dexterity + flat)
/// × (1 + increased accuracy / 100), with the Accuracy Mastery's per-level and per-dexterity replacements;
/// armour = flat armour × (1 + increased armour / 100); evasion = (15 + flat evasion) raised by 1% per 5 dexterity and
/// increased evasion; 1% increased maximum energy shield per 10 intelligence and 1% increased melee physical damage per 5
/// strength. Without these stats the client falls back to the base for level 1 (the Witch's 50 life and 40 mana).
/// </summary>
public static class CharacterStats
{
    /// <summary>Fills this type's game data at startup (the world loader, before the Gateway listens).</summary>
    public static void LoadGameData()
    {
        Experience = LoadExperience();
    }

    public sealed record Pools(int Level, uint Life, uint Mana, int Accuracy, uint Experience,
        int Armour = 0, int ArmourPct = 0, int Evasion = BaseEvasion, int EvasionPct = 0,
        int EnergyShieldPct = 0, int MeleePhysicalDamagePct = 0,
        int Strength = 0, int Dexterity = 0, int Intelligence = 0,
        int FireResistance = BaseResistance, int ColdResistance = BaseResistance,
        int LightningResistance = BaseResistance, int ChaosResistance = BaseResistance,
        int FireMaxResistance = DamageModel.DefaultMaxResistance, int ColdMaxResistance = DamageModel.DefaultMaxResistance,
        int LightningMaxResistance = DamageModel.DefaultMaxResistance, int ChaosMaxResistance = DamageModel.DefaultMaxResistance,
        int SpellSuppressionChance = 0, int SpellSuppressionEffect = DamageModel.SpellSuppressionEffect,
        bool SpellSuppressionLucky = false, bool SpellSuppressionUnlucky = false,
        int SpellSuppressionWhileFullLife = 0, int SpellSuppressionWhileMoving = 0, int SpellSuppressionIfHitRecently = 0,
        int MovementVelocityPct = 0, int BlockChance = 0, int SpellBlockChance = 0,
        int BlockChanceMax = DamageModel.DefaultMaxBlockChance, int SpellBlockChanceMax = DamageModel.DefaultMaxSpellBlockChance,
        int BlockChanceBase = 0, int BlockChanceUncapped = 0, int SpellBlockChanceUncapped = 0,
        int SpellBlockPer5AttackBlock = 0, int LifeGainedOnBlock = 0, int ManaGainedOnBlock = 0,
        bool VersatileCombatant = false, bool AttackBlockLucky = false, bool SpellBlockLucky = false,
        bool AttackBlockUnlucky = false, bool SpellBlockUnlucky = false,
        int AttackSpeedPct = 0,
        long CriticalStrikeChancePct = 0, long SpellCriticalStrikeChancePct = 0,
        int CriticalStrikeMultiplier = DamageModel.BaseCriticalStrikeMultiplier,
        int SpellCriticalStrikeMultiplier = DamageModel.BaseCriticalStrikeMultiplier,
        int AttackCriticalStrikeChance = 0,
        int SpellCriticalStrikeChance = DamageModel.BaseSpellCriticalStrikeChancePerMyriad,
        long AccuracyPct = 0,
        // The Accuracy Mastery's target-conditional "more" effects, kept out of Accuracy: they only apply to a hit's
        // own target (TargetAccuracy), so the panel must not show them as the character's accuracy.
        int AccuracyMoreVsUniquePct = 0, int AccuracyMoreInCloseRangePct = 0,
        int ManaReservationEfficiencyPct = 0, int LifeReservationEfficiencyPct = 0,
        int AuraEffectPct = 0, int AuraAreaPct = 0, uint EnergyShield = 0,
        int ColdOvercapEvasionPct = 0, int LightningOvercapCritPct = 0,
        int SpellSuppressionWhileFullEnergyShield = 0, int? SpellSuppressionChanceUncapped = null,
        bool ArmourAppliesToChaosDamage = false, uint Ward = 0,
        bool AttackBlockAtMaximum = false, bool SpellBlockAtMaximum = false,
        // The rating while the player moves, when a "while moving" increase exists (null: the same as Evasion).
        int? EvasionWhileMoving = null)
    {
        // Identifies the transient source snapshot used by this immutable pool calculation, including with-clones.
        public long FortificationRevision { get; init; }
        public int? ArmourWhileMoving { get; init; }
        public int SpellBlockEnergyShieldIncrease { get; init; }
        public int ArmourAt(bool moving) => moving ? ArmourWhileMoving ?? Armour : Armour;
        // Calculated zero attributes are valid; legacy partial pool records may still need class defaults.
        public bool AttributesResolved { get; init; }
        public bool IgnoreAttributeRequirements { get; init; }
        public bool FixedMovementVelocity { get; init; }
        public bool EvasionBasedOnWard { get; init; }
        public bool ImpalesNearbyEnemies { get; init; }
        public bool HalveColdAndLightningResistance { get; init; }
        public bool ZeroElementalResistance { get; init; }
        public bool ZeroFireResistance { get; init; }
        public bool ZeroColdResistance { get; init; }
        public bool ZeroLightningResistance { get; init; }
        public bool ZeroChaosResistance { get; init; }
        public bool IgnoreLightningResistance { get; init; }
        public int ChaosResistancePerLightningResistance { get; init; }
        public bool ImmuneToAllyBuffAuras { get; init; }
        public bool BuffAurasDoNotReachAllies { get; init; }
        public int? AttackSpeedIncreasedPct { get; init; }
        public int AttackSpeedMorePct { get; init; }

        public int AttackSpeedWithIncrease(long increased) => AttackSpeedIncreasedPct is { } basis
            ? ResolveAttackSpeed(basis + increased, AttackSpeedMorePct)
            : (int)Math.Clamp(AttackSpeedPct + increased, -99L, int.MaxValue);
        // Player stats that monster swings, player ticks, regeneration steps and sweeps read for every character: resolved
        // once per pool build (BuildPoolsFor), never a full stat build on those paths. 0/false: the character has none.
        public int MapTemporalChainsActionSpeedPct { get; init; }
        public int AttackerSlowPct { get; init; }
        public int EnemyRegenerationOnHitPct { get; init; }
        public int RecentlyHitEnemyEvasionPct { get; init; }
        public int ArmourPctPer50ReservedMana { get; init; }
        public int ArmourPctFromReservedMana { get; init; }
        public int VsBlindedCriticalPct { get; init; }
        public int VsPoisonedCriticalPct { get; init; }
        public bool ChillsUnchilledEnemiesOnBleed { get; init; }
        public bool WhileMovingStats { get; init; }
        public bool ConvertSuppressionToSpellDodge { get; init; }
        public int BaseSpellDodgeChance { get; init; }
        // Real pool builds retain the signed base before the one final floor; legacy partial pools use their rating.
        public long AccuracyBase { get; init; } = Accuracy;
        public int AccuracyAreaMorePct { get; init; }
        public int AccuracyWeaponMorePct { get; init; }
        // Deadeye's Avidity: "5% more Accuracy Rating per Frenzy Charge" (Stats row 20753, PassiveSkills
        // AscendancyDeadeye10) -- the per-charge value times the charges held, multiplied once per pool build by
        // PlayerAccuracyModifiers, so it reaches every attack. Kept out of AccuracyPct, which is the increased bucket.
        public int AccuracyChargeMorePct { get; init; }
    }

    /// <summary>What allocated passives and equipped base items add to the pools: attributes, flat and increased life,
    /// mana, armour and evasion, increased energy shield and melee physical damage, the base resistances, attack speed's
    /// increased and more multipliers, critical strike chance and multiplier, and the Accuracy Mastery's conversions.</summary>
    public sealed record Bonus(int Strength = 0, int Dexterity = 0, int Intelligence = 0, int Life = 0, int LifePct = 0,
        int Mana = 0, int ManaPct = 0, decimal Armour = 0, int ArmourPct = 0, decimal Evasion = 0, int EvasionPct = 0,
        int SharedDefencesPct = 0, bool IronReflexes = false, bool ChaosInoculation = false,
        int EnergyShieldPct = 0, int MeleePhysicalDamagePct = 0,
        int FireResistance = 0, int ColdResistance = 0, int LightningResistance = 0, int ChaosResistance = 0,
        int FireMaxResistance = 0, int ColdMaxResistance = 0, int LightningMaxResistance = 0, int ChaosMaxResistance = 0,
        int SpellSuppressionChance = 0, int SpellSuppressionEffect = 0,
        bool SpellSuppressionLucky = false, bool SpellSuppressionUnlucky = false,
        int SpellSuppressionWhileFullLife = 0, int SpellSuppressionWhileMoving = 0, int SpellSuppressionIfHitRecently = 0,
        int MovementVelocityPct = 0, int BlockChance = 0, int SpellBlockChance = 0,
        int BlockChanceMax = 0, int SpellBlockChanceMax = 0,
        int SpellBlockPer5AttackBlock = 0, int LifeGainedOnBlock = 0, int ManaGainedOnBlock = 0,
        int BlockChanceInc = 0, int BlockChanceMore = 0,
        bool VersatileCombatant = false, bool AttackBlockLucky = false, bool SpellBlockLucky = false,
        bool AttackBlockUnlucky = false, bool SpellBlockUnlucky = false,
        int AttackSpeedPct = 0, int AttackSpeedMorePct = 0,
        long CriticalStrikeChancePct = 0, long SpellCriticalStrikeChancePct = 0,
        int CriticalStrikeMultiplier = 0, int SpellCriticalStrikeMultiplier = 0,
        long Accuracy = 0, long AccuracyPct = 0, int AccuracyPerLevel = 0,
        bool DexterityAccuracyTriple = false, bool AccuracyEqualsIntelligence = false,
        int AccuracyFromStrengthPct = 0, int AttackSpeedPer150Accuracy = 0,
        int AccuracyMoreVsUniquePct = 0, int AccuracyMoreInCloseRangePct = 0,
        int ManaReservationEfficiencyPct = 0, int LifeReservationEfficiencyPct = 0,
        int AuraEffectPct = 0, int AuraAreaPct = 0, decimal ArmourMorePct = 0, decimal EvasionMorePct = 0, decimal ExtraDefenceMorePct = 0, int EnergyShield = 0,
        // The overcapped-resistance flags' derived increases (ResistanceOvercap), computed once in PoolsFor from the
        // final raw resistances and maxima: +1% per 1% of cold overcap on evasion, lightning overcap on crit chance.
        int ColdOvercapEvasionPct = 0, int LightningOvercapCritPct = 0,
        int ManaPerFourStrength = 0,
        // These local shield values are already included in Armour/Evasion/EnergyShield. Keep their identity so
        // shield-only increases can add to the global increase bucket without scaling other flat sources.
        decimal ShieldArmour = 0, decimal ShieldEvasion = 0, int ShieldEnergyShield = 0,
        int ShieldArmourPct = 0, int ShieldEvasionPct = 0, int ShieldEnergyShieldPct = 0,
        int SharedShieldDefencesPct = 0, bool NoShieldDefences = false,
        // Body values are likewise local subsets of the flat totals, before slot-specific global operators.
        decimal BodyArmour = 0, decimal BodyEvasion = 0, int BodyEnergyShield = 0, int BodyEnergyShieldPct = 0,
        bool DoubleBodyArmour = false, bool DoubleBodyDefences = false, bool NoBodyArmour = false, decimal BodyWard = 0,
        int BodyArmourPct = 0, int BodyEvasionPct = 0,
        // The helmet's local ES and the gloves' and boots' local armour and evasion, for the masteries' slot increases.
        int HelmetEnergyShield = 0, int HelmetEnergyShieldPct = 0,
        decimal GlovesBootsArmour = 0, decimal GlovesBootsEvasion = 0, int GlovesBootsArmourPct = 0,
        // "X% increased Armour from Equipped Helmet and Gloves" and its evasion and energy shield kin, already worked
        // out as the slots' own value times the percent: an increase of one slot is that much more of the slot's value.
        decimal SlotArmourBonus = 0, decimal SlotEvasionBonus = 0, decimal SlotEnergyShieldBonus = 0,
        // Final "more" multiplier on maximum Life (combined multiplicatively across sources, after increases).
        decimal LifeMorePct = 0,
        int SpellSuppressionWhileFullEnergyShield = 0,
        bool ArmourAppliesToChaosDamage = false, AttributeModifiers Attributes = default,
        int StrengthPct = 0, int DexterityPct = 0, int IntelligencePct = 0, int AllAttributesPct = 0,
        int LifePerLevel = 0, int ManaPerLevel = 0, int ManaPerTwoIntelligence = 0,
        int LifePerTenDexterity = 0, int LifePerTenIntelligence = 0,
        int LifePerFourDexterity = 0, int LifePerTwoIntelligence = 0,
        int EnergyShieldPctPerTenStrength = 0, int EvasionPctPerTenIntelligence = 0,
        bool NoLifeFromStrength = false, bool NoManaFromIntelligence = false,
        bool NoStrengthBonuses = false, bool NoDexterityBonuses = false, bool NoIntelligenceBonuses = false,
        bool MentalConditioning = false, decimal Ward = 0, int WardPct = 0, int EvasionWhileMovingPct = 0,
        // Dexterity's inherent evasion grant can be removed on its own, leaving its accuracy bonus alone, and a source
        // can add spell suppression chance per complete group of 15 Dexterity.
        bool NoDexterityEvasion = false, int SpellSuppressionPerFifteenDexterity = 0,
        // A source that removes the whole Mana pool (maximum 0).
        bool NoMana = false)
    {
        public bool ConvertSuppressionToSpellDodge { get; init; }
        public int BaseSpellDodgeChance { get; init; }
        public int MeleeDamageBonusAttributesFromJewels { get; init; }
        public bool NoEnergyShield { get; init; }
        public bool DefencesAreZero { get; init; }
        public int AccuracyMorePct { get; init; }
        public bool NoEnergyShieldFromIntelligence { get; init; }
        public bool EnergyShieldAdditiveModifiersInsteadApplyToWard { get; init; }
        public int GlobalDefencesPct { get; init; }
        public int LifeToEnergyShieldPct { get; init; }
        public int EvasionPerTenMaximumLife { get; init; }
        public int ArmourStrengthDivisor { get; init; }
        public int ManaStrengthDivisor { get; init; }
        public int EnergyShieldStrengthDivisor { get; init; }
        public decimal HelmetGlovesArmour { get; init; }
        public decimal GlovesArmour { get; init; }
        public decimal HelmetBootsEvasion { get; init; }
        public decimal BootsEvasion { get; init; }
        public long GlovesBootsEnergyShield { get; init; }
        public int HelmetGlovesArmourPct { get; init; }
        public int HelmetBootsEvasionPct { get; init; }
        public int GlovesBootsEnergyShieldPct { get; init; }
        public decimal EquipmentWard { get; init; }
        public decimal ShieldWard { get; init; }
        public decimal HelmetWard { get; init; }
        public decimal GlovesBootsWard { get; init; }
        public int EquipmentWardPct { get; init; }
        public decimal WardMorePct { get; init; }
        public int? FireResistanceOverride { get; init; }
        public int? ColdResistanceOverride { get; init; }
        public int? LightningResistanceOverride { get; init; }
        public bool NoArmourOrEnergyShield { get; init; }
        public static readonly Bonus None = new();
    }

    /// <summary>Character.ot base_evasion_rating.</summary>
    public const int BaseEvasion = 15;

    /// <summary>Path of Exile's resistance before the quest penalties: 0% to all four types at character level 1.
    /// Act 5 and Act 10 Kitava each take another 30% away; see <see cref="ResistancePenalty"/> in the Gateway.</summary>
    public const int BaseResistance = 0;

    /// <summary>Strength, dexterity and intelligence from attribute stats: the single ones, all attributes and the
    /// pairs, each in its base_ and additional_ form, then the percentage modifiers (individual and all-attributes)
    /// applied to the summed flat value.</summary>
    public static (int Strength, int Dexterity, int Intelligence) Attributes(Func<uint, int> get)
        => AttributeModifiers.From(get).Flat;

    static int Percent(int value, int percent) => ComputePercentFloored(value, percent);

    /// <summary>
    /// Resolve ordinary attributes from the whole class/flat bucket and additive typed/all increases. Pools and
    /// equipment qualification use this same calculation. The half-up projection is pinned PoB Common.lua round;
    /// the final native integer cannot independently establish the official server's fractional rounding.
    /// Attribute conversions, more multipliers and conditional replacements are separate operators.
    /// </summary>
    public static (int Str, int Dex, int Int) ResolveAttributes((int Str, int Dex, int Int) baseAttributes,
        (int Str, int Dex, int Int) flat, (int Str, int Dex, int Int) increases, int allIncrease = 0)
    {
        return new AttributeModifiers(flat.Str, flat.Dex, flat.Int,
            (long)increases.Str + allIncrease, (long)increases.Dex + allIncrease,
            (long)increases.Int + allIncrease).Apply(baseAttributes.Str, baseAttributes.Dex, baseAttributes.Int);
    }

    public static Func<long, bool, int, int>? SuppressionChanceFormula;
    public static Func<int, long, bool, int, int>? SpellDodgeChanceFormula;
    public static Func<int, int, int>? SuppressionEffectFormula;
    public static Func<int, int, int, int, int>? DexSuppressionFormula;
    public static Func<int, int, int, int>? AccuracyAfterMoreFormula;
    public static Func<int, bool, int, int>? VersatileMaxBlockFormula;
    public static Func<int, int, int, int, int>? AttackSpeedWithAccuracyFormula;
    public static Func<decimal, decimal, uint, uint>? WardFinalFormula;
    public static Func<decimal, decimal, decimal, decimal>? DefenceMoreFormula;
    public static Func<int, int, int, int>? PercentFlooredFormula;
    public static Func<int, bool, int, int>? StrengthLifeGrantFormula;
    public static Func<int, bool, int, int>? IntelligenceManaGrantFormula;
    public static Func<decimal, decimal, decimal>? LifeMoreFactorFormula;
    public static Func<int, int, long, long>? EvasionIntPctFormula;
    public static Func<int, int, long, long>? EnergyShieldStrPctFormula;
    public static Func<decimal, long, long, decimal, decimal>? WardTermFormula;
    public static Func<decimal, int, int>? RatingRoundedFormula;

    public static int ComputePercentFloored(int value, int percent)
    {
        int code = percent == 0 ? value : (int)Math.Floor(value * (100 + percent) / 100.0);
        return PercentFlooredFormula is { } f ? f(value, percent, code) : code;
    }

    public static int ComputeStrengthLifeGrant(int strength, bool suppressed)
    {
        int code = suppressed ? 0 : strength / 2;
        return StrengthLifeGrantFormula is { } f ? f(strength, suppressed, code) : code;
    }

    public static int ComputeIntelligenceManaGrant(int intel, bool suppressed)
    {
        int code = suppressed ? 0 : intel / 2;
        return IntelligenceManaGrantFormula is { } f ? f(intel, suppressed, code) : code;
    }

    public static decimal ComputeLifeMoreFactor(decimal morePct)
    {
        decimal code = Math.Max(0m, 100m + morePct) / 100m;
        return LifeMoreFactorFormula is { } f ? f(morePct, code) : code;
    }

    public static long ComputeEvasionIntPct(int per10Int, int intel)
    {
        long code = (long)per10Int * (intel / 10);
        return EvasionIntPctFormula is { } f ? f(per10Int, intel, code) : code;
    }

    public static long ComputeEnergyShieldStrPct(int per10Str, int str)
    {
        long code = (long)per10Str * (str / 10);
        return EnergyShieldStrPctFormula is { } f ? f(per10Str, str, code) : code;
    }

    public static decimal ComputeWardTerm(decimal basis, long wardIncreased, long addedIncrease)
    {
        decimal code = basis <= 0m ? 0m : basis * Math.Max(0m, 100m + wardIncreased + addedIncrease) / 100m;
        return WardTermFormula is { } f ? f(basis, wardIncreased, addedIncrease, code) : code;
    }

    public static int ComputeRatingRounded(decimal value)
    {
        int code = (int)Math.Clamp(Math.Round(value, MidpointRounding.AwayFromZero), 0m, int.MaxValue);
        return RatingRoundedFormula is { } f ? f(value, code) : code;
    }

    public static int ComputeSuppressionChance(long uncapped, bool converted)
    {
        int code = converted ? 0 : (int)Math.Clamp(uncapped, 0L, DamageModel.SpellSuppressionChanceCap);
        return SuppressionChanceFormula is { } f ? f(uncapped, converted, code) : code;
    }

    public static int ComputeSpellDodgeChance(int baseDodge, long uncappedSuppression, bool converted)
    {
        long chance = baseDodge + (converted ? (long)Math.Floor(uncappedSuppression / 2d) : 0);
        int code = (int)Math.Clamp(chance, 0L, DamageModel.SpellDodgeChanceCap);
        return SpellDodgeChanceFormula is { } f ? f(baseDodge, uncappedSuppression, converted, code) : code;
    }

    public static int ComputeSuppressionEffect(int bonus)
    {
        int code = Math.Max(0, DamageModel.SpellSuppressionEffect + bonus);
        return SuppressionEffectFormula is { } f ? f(bonus, code) : code;
    }

    public static int ComputeDexSuppression(int baseChance, int dex, int per15Dex)
    {
        int code = baseChance + dex / 15 * per15Dex;
        return DexSuppressionFormula is { } f ? f(baseChance, dex, per15Dex, code) : code;
    }

    public static int ComputeAccuracyAfterMore(int accuracy, int morePct)
    {
        int code = (int)Math.Clamp(Math.Floor(accuracy * Math.Max(0.0, 1.0 + morePct / 100.0)), 0, int.MaxValue);
        return AccuracyAfterMoreFormula is { } f ? f(accuracy, morePct, code) : code;
    }

    public static int ComputeVersatileMaxBlock(int maxBlock, bool versatile)
    {
        int code = versatile ? Math.Max(0, maxBlock - 10) : maxBlock;
        return VersatileMaxBlockFormula is { } f ? f(maxBlock, versatile, code) : code;
    }

    public static int ComputeAttackSpeedIncreased(int basePct, int accuracy, int per150Acc)
    {
        int code = basePct + accuracy / 150 * per150Acc;
        return AttackSpeedWithAccuracyFormula is { } f ? f(basePct, accuracy, per150Acc, code) : code;
    }

    public static uint ComputeWardFinal(decimal wardTotal, decimal morePct)
    {
        uint code = (uint)Math.Clamp(decimal.Truncate(wardTotal * Math.Max(0m, (100m + morePct) / 100m)), 0m, int.MaxValue);
        return WardFinalFormula is { } f ? f(wardTotal, morePct, code) : code;
    }

    public static decimal ComputeDefenceMore(decimal value, decimal morePct)
    {
        decimal factor = Math.Max(0m, 100m + morePct) / 100m;
        if (factor > 1m && value > decimal.MaxValue / factor) return decimal.MaxValue;
        decimal code = value * factor;
        return DefenceMoreFormula is { } f ? f(value, morePct, code) : code;
    }

    /// <summary>Spell Suppression chance with the conditional passives whose condition holds now (on full life, moving,
    /// hit an enemy recently, on full energy shield), bounded to 0..100% after every active source is added.</summary>
    public static int SuppressionChance(Pools p, bool fullLife, bool moving, bool hitRecently,
        bool fullEnergyShield = false) =>
        ComputeSuppressionChance(UncappedSuppressionChance(p, fullLife, moving, hitRecently, fullEnergyShield), p.ConvertSuppressionToSpellDodge);

    public static int SpellDodgeChance(Pools p, bool fullLife, bool moving, bool hitRecently, bool fullEnergyShield = false) =>
        ComputeSpellDodgeChance(p.BaseSpellDodgeChance,
            UncappedSuppressionChance(p, fullLife, moving, hitRecently, fullEnergyShield), p.ConvertSuppressionToSpellDodge);

    public static long UncappedSuppressionChance(Pools p, bool fullLife, bool moving, bool hitRecently, bool fullEnergyShield) =>
        (long)(p.SpellSuppressionChanceUncapped ?? p.SpellSuppressionChance)
            + (fullLife ? p.SpellSuppressionWhileFullLife : 0)
            + (moving ? p.SpellSuppressionWhileMoving : 0)
            + (hitRecently ? p.SpellSuppressionIfHitRecently : 0)
            + (fullEnergyShield ? p.SpellSuppressionWhileFullEnergyShield : 0);

    // The inputs each quantity hands its table formula (fx_quantities), after "code".
    static readonly string[] LifeInputs = ["base", "level", "strength", "no_life_from_strength", "flat", "increased", "more", "to_energy_shield", "chaos_inoculation"];
    static readonly string[] ManaInputs = ["base", "level", "intelligence", "no_mana_from_intelligence", "flat", "increased", "per_four_strength"];
    static readonly string[] AttributeShareInputs = ["attribute", "none"];
    static readonly string[] DefenceScaledInputs = ["basis", "increased"];
    static readonly string[] LifeToShieldInputs = ["flat_life", "conversion", "life_increased", "energy_shield_increased", "life_more", "chaos_inoculation"];
    static readonly string[] EvasionBaseInputs = ["flat", "per_ten_life", "life"];
    static readonly string[] BonusInputs = ["bonus"];
    static readonly string[] AccuracyInputs = ["level", "per_level_extra", "dexterity", "no_dexterity_bonuses", "dexterity_triple", "flat", "from_intelligence", "from_strength"];

    public static Pools For(SkillCatalog.ClassInfo c, int level, Bonus? bonus = null) =>
        For(c, level, bonus, null);

    public static Pools For(SkillCatalog.ClassInfo c, int level, Bonus? bonus, Func<long, long, int>? resolveAccuracy)
    {
        var b = bonus ?? Bonus.None;
        level = Math.Clamp(level, 1, Progression.MaxLevel);
        var attributes = b.Attributes with
        {
            StrengthPct = b.Attributes.StrengthPct + b.StrengthPct + (long)b.AllAttributesPct,
            DexterityPct = b.Attributes.DexterityPct + b.DexterityPct + (long)b.AllAttributesPct,
            IntelligencePct = b.Attributes.IntelligencePct + b.IntelligencePct + (long)b.AllAttributesPct,
        };
        var (str, dex, intel) = attributes.Apply((long)c.Strength + b.Strength,
            (long)c.Dexterity + b.Dexterity, (long)c.Intelligence + b.Intelligence);
        // These prohibitions remove only inherent grants. Final attributes still supply item group terms and
        // requirements; narrow and broad flags suppress their shared contribution once.
        int strengthLife = ComputeStrengthLifeGrant(str, b.NoLifeFromStrength || b.NoStrengthBonuses);
        int intelligenceMana = ComputeIntelligenceManaGrant(intel, b.NoManaFromIntelligence || b.NoIntelligenceBonuses);
        // Complete attribute groups and signed per-level additions join the flat bucket after final attributes.
        // Preserve the existing floor projection; pinned PoB's final pool round is a separate parity question.
        // Equipment ES-to-Life conversion can supply a large flat value. Keep the signed panel stat representable.
        long additionalLife = LifeManaPoolSources.AdditionalLife(level, dex, intel, b);
        long additionalMana = LifeManaPoolSources.AdditionalMana(level, intel, b);
        decimal flatLife = c.BaseMaxLife + 12m * level + strengthLife + b.Life + additionalLife;
        long flatMana = c.BaseMaxMana + 6L * level + intelligenceMana + b.Mana + additionalMana;
        int lifeConversion = Math.Clamp(b.LifeToEnergyShieldPct, 0, 100);
        decimal lifeMore = ComputeLifeMoreFactor(b.LifeMorePct);
        uint life = b.ChaosInoculation ? 1 : (uint)Math.Clamp(decimal.Floor(flatLife
            * (100m + b.LifePct) / 100m * lifeMore * (100 - lifeConversion) / 100m), 1m, int.MaxValue);
        // The table's formula (fx_quantities "maximum_life"), when it has one; the code above is its "code".
        if (Quantities.Active("maximum_life")) life = (uint)Math.Clamp(Quantities.Of("maximum_life", life, LifeInputs,
            [c.BaseMaxLife, level, str, b.NoLifeFromStrength || b.NoStrengthBonuses ? 1 : 0,
             b.Life + additionalLife, b.LifePct, b.LifeMorePct, lifeConversion,
             b.ChaosInoculation ? 1 : 0]), 0m, uint.MaxValue);
        int manaPct = ActorScale.Saturate((long)b.ManaPct + (b.ManaStrengthDivisor > 0 ? str / b.ManaStrengthDivisor : 0));
        uint mana = b.ManaPerFourStrength == 0
            ? (uint)Math.Clamp(decimal.Floor(flatMana * (100m + manaPct) / 100m), 0m, int.MaxValue)
            : StrengthMana.Maximum(flatMana, str, b.ManaPerFourStrength, manaPct);
        if (Quantities.Active("maximum_mana")) mana = (uint)Math.Clamp(Quantities.Of("maximum_mana", mana, ManaInputs,
            [c.BaseMaxMana, level, intel, b.NoManaFromIntelligence || b.NoIntelligenceBonuses ? 1 : 0,
             b.Mana + additionalMana, manaPct, b.ManaPerFourStrength]), 0m, uint.MaxValue);
        // PoB CalcOffence: accuracy = floor(base * (1 + increased / 100)) with no more multiplier modelled. The
        // Accuracy Mastery can replace the 2 per level and 2 per dexterity, and add Accuracy equal to Intelligence.
        long accuracyPerLevel = 2L + b.AccuracyPerLevel;
        int accuracyPerDex = b.NoDexterityBonuses ? 0 : b.DexterityAccuracyTriple ? 3 : 2;
        long accuracyBase = accuracyPerLevel * level + (long)accuracyPerDex * dex + b.Accuracy
            + (b.AccuracyEqualsIntelligence ? intel : 0) + (long)str * b.AccuracyFromStrengthPct / 100;
        if (Quantities.Active("accuracy_rating_base")) accuracyBase = (long)Math.Clamp(Quantities.Of("accuracy_rating_base", accuracyBase, AccuracyInputs,
            [level, b.AccuracyPerLevel, dex, b.NoDexterityBonuses ? 1 : 0, b.DexterityAccuracyTriple ? 1 : 0, b.Accuracy,
             b.AccuracyEqualsIntelligence ? intel : 0, (long)str * b.AccuracyFromStrengthPct / 100]), long.MinValue, long.MaxValue);
        int accuracy = (resolveAccuracy ?? AccuracyRating.Calculate)(accuracyBase, b.AccuracyPct);
        if (b.AccuracyMorePct != 0)
            accuracy = ComputeAccuracyAfterMore(accuracy, b.AccuracyMorePct);
        // PoB CalcDefence: armour and evasion are flat defences raised by their increased modifiers. Evasion keeps the
        // character's 15 base and gains 1% per 5 dexterity; armour has no base outside items and passives. The
        // overcapped cold resistance's increase is one of the evasion increases (it applies before the conversion, so
        // Iron Reflexes' converted evasion keeps it, as PoB's converted branch reads the same Evasion INC bucket).
        int armourPct = ActorScale.Saturate((long)b.ArmourPct + (b.ArmourStrengthDivisor > 0 ? str / b.ArmourStrengthDivisor : 0));
        // Native slot calculations add slot-specific increases to the applicable global bucket. Sum fractional
        // contributions before rounding the final rating (AR 0x142739a97, EV 0x14273114b, ES 0x142533297).
        // A further slot (the helmet, or the gloves and boots) has its own increase in the same way.
        bool scaledTable = Quantities.Active("defence_scaled");
        decimal Increased(decimal total, decimal shield, decimal body, long increase, long shieldIncrease,
            long bodyIncrease = 0, bool bodyAsArmour = false, decimal slot = 0, long slotIncrease = 0,
            decimal extraSlot = 0, long extraSlotIncrease = 0, decimal overlap = 0)
        {
            // Keep each known local source even if the aggregate was saturated while merging equipment.
            decimal fromShield = Math.Max(0m, shield), fromBody = Math.Max(0m, body), fromSlot = Math.Max(0m, slot);
            decimal bodyFactor = bodyAsArmour
                ? b.NoBodyArmour ? 0m : (b.DoubleBodyArmour || b.DoubleBodyDefences) ? 2m : 1m
                : b.DoubleBodyDefences ? 2m : 1m;
            decimal fromExtra = Math.Max(0m, extraSlot);
            decimal fromBoth = Math.Clamp(overlap, 0m, Math.Min(fromSlot, fromExtra));
            decimal Scale(decimal basis, long added = 0) => basis * Math.Max(0m, 100m + increase + added) / 100m is var byCode && scaledTable
                ? Quantities.Of("defence_scaled", byCode, DefenceScaledInputs, [basis, increase + added]) : byCode;
            return Scale(Math.Max(0m, total - fromShield - fromBody - fromSlot - fromExtra + fromBoth))
                + (b.NoShieldDefences ? 0m : Scale(fromShield, shieldIncrease))
                + Scale(fromBody, bodyIncrease) * bodyFactor
                + Scale(fromSlot - fromBoth, slotIncrease)
                + Scale(fromExtra - fromBoth, extraSlotIncrease)
                + Scale(fromBoth, slotIncrease + extraSlotIncrease);
        }
        decimal More(decimal value, decimal increase) => ComputeDefenceMore(value, increase);
        int Rating(decimal value) => ComputeRatingRounded(value);
        decimal armourValue = More(More(Increased(b.Armour, b.ShieldArmour, b.BodyArmour, armourPct,
            (long)b.ShieldArmourPct + b.SharedShieldDefencesPct, b.BodyArmourPct, bodyAsArmour: true,
            b.GlovesBootsArmour, b.GlovesBootsArmourPct,
            b.HelmetGlovesArmour, b.HelmetGlovesArmourPct, b.GlovesArmour) + b.SlotArmourBonus, b.ArmourMorePct), b.ExtraDefenceMorePct);
        // These item coefficients use complete groups of final production attributes. They join ordinary INC,
        // before slot increases/MORE; Iron Reflexes retains this item term while excluding inherent Dexterity.
        long ordinaryEvasionPct = (long)b.EvasionPct + b.ColdOvercapEvasionPct
            + ComputeEvasionIntPct(b.EvasionPctPerTenIntelligence, intel);
        long evasionFromDex = b.NoDexterityBonuses || b.NoDexterityEvasion ? 0L : dex / 5L;
        if (Quantities.Active("evasion_rating_+%_from_dexterity"))
            evasionFromDex = (long)Quantities.Of("evasion_rating_+%_from_dexterity", evasionFromDex, AttributeShareInputs,
                [dex, b.NoDexterityBonuses || b.NoDexterityEvasion ? 1 : 0]);
        long totalEvasionPct = evasionFromDex + ordinaryEvasionPct;
        int evasionPct = (int)Math.Clamp(totalEvasionPct, int.MinValue, int.MaxValue);
        decimal evasionBase = BaseEvasion + b.Evasion + (long)b.EvasionPerTenMaximumLife * (life / 10);
        if (Quantities.Active("evasion_rating_base"))
            evasionBase = Quantities.Of("evasion_rating_base", evasionBase, EvasionBaseInputs, [b.Evasion, b.EvasionPerTenMaximumLife, life]);
        decimal evasionValue = More(More(Increased(evasionBase, b.ShieldEvasion, b.BodyEvasion, totalEvasionPct,
            (long)b.ShieldEvasionPct + b.SharedShieldDefencesPct, b.BodyEvasionPct,
            slot: b.HelmetBootsEvasion, slotIncrease: b.HelmetBootsEvasionPct) + b.SlotEvasionBonus, b.EvasionMorePct), b.ExtraDefenceMorePct);
        // "Increased evasion while moving" joins the same increased bucket while the condition holds (PoB Condition Moving).
        int? armourWhileMoving = null;
        int? evasionWhileMoving = b.EvasionWhileMovingPct == 0 || b.IronReflexes ? null
            : Rating(More(More(Increased(evasionBase, b.ShieldEvasion, b.BodyEvasion, totalEvasionPct + b.EvasionWhileMovingPct,
                (long)b.ShieldEvasionPct + b.SharedShieldDefencesPct, b.BodyEvasionPct,
                slot: b.HelmetBootsEvasion, slotIncrease: b.HelmetBootsEvasionPct), b.EvasionMorePct), b.ExtraDefenceMorePct));
        if (b.IronReflexes)
        {
            // Iron Reflexes converts all evasion rating to armour and removes dexterity's evasion bonus. The converted
            // evasion keeps the armour, evasion and shared defence increases (each once), but not dexterity.
            long convertedPct = armourPct + ordinaryEvasionPct - b.SharedDefencesPct;
            // Native 0x14273862b also doubles converted body EV, or suppresses it with the no-body-AR flag.
            // Converted evasion keeps its slot's armour and evasion increases (PoB CalcDefence per slot).
            decimal WithConvertedEvasion(long pct)
            {
                decimal converted = More(More(More(Increased(evasionBase, b.ShieldEvasion, b.BodyEvasion, pct,
                    (long)b.ShieldArmourPct + b.ShieldEvasionPct + b.SharedShieldDefencesPct,
                    (long)b.BodyArmourPct + b.BodyEvasionPct, bodyAsArmour: true,
                    b.GlovesBootsEvasion, b.GlovesBootsArmourPct,
                    b.HelmetBootsEvasion, b.HelmetBootsEvasionPct, b.BootsEvasion), b.EvasionMorePct), b.ArmourMorePct), b.ExtraDefenceMorePct);
                return armourValue > decimal.MaxValue - converted ? decimal.MaxValue : armourValue + converted;
            }
            if (b.EvasionWhileMovingPct != 0)
                armourWhileMoving = Rating(WithConvertedEvasion(convertedPct + b.EvasionWhileMovingPct));
            armourValue = WithConvertedEvasion(convertedPct);
            evasionPct = (int)Math.Clamp(ordinaryEvasionPct, int.MinValue, int.MaxValue);
            evasionValue = 0;
        }
        int armour = Rating(armourValue), evasion = Rating(evasionValue);
        if (b.MentalConditioning && !b.NoMana)
        {
            long rawFlatManaTwice = (long)Math.Clamp(2m * (c.BaseMaxMana + 6L * level + b.Mana
                + LifeManaPoolSources.AdditionalMana(level, intel, b) + StrengthMana.Flat(str, b.ManaPerFourStrength))
                + (b.NoManaFromIntelligence || b.NoIntelligenceBonuses ? 0 : intel), long.MinValue, long.MaxValue);
            (mana, armour) = PowerOfPurpose.Pools(rawFlatManaTwice, b with { ManaPct = manaPct }, intel);
            armourWhileMoving = null;
        }
        if (b.NoMana) mana = 0;
        // Native ClientStrings IntelligenceDescription: 10 Intelligence grants 1% increased ES.
        // Pinned PoB CalcPerform applies complete groups after resolving final attributes.
        long energyShieldFromInt = b.NoIntelligenceBonuses || b.NoEnergyShieldFromIntelligence ? 0L : intel / 10L;
        if (Quantities.Active("energy_shield_+%_from_intelligence"))
            energyShieldFromInt = (long)Quantities.Of("energy_shield_+%_from_intelligence", energyShieldFromInt, AttributeShareInputs,
                [intel, b.NoIntelligenceBonuses || b.NoEnergyShieldFromIntelligence ? 1 : 0]);
        long totalEnergyShieldPct = energyShieldFromInt + b.EnergyShieldPct
            + ComputeEnergyShieldStrPct(b.EnergyShieldPctPerTenStrength, str)
            + (b.EnergyShieldStrengthDivisor > 0 ? str / b.EnergyShieldStrengthDivisor : 0);
        long wardIncreased = b.WardPct;
        bool faithguard = b.EnergyShieldAdditiveModifiersInsteadApplyToWard;
        if (faithguard)
        {
            // Native 3.29.3c FUN_142531880 (0x142531f1c->0x14253222c) & FUN_14273bbb0 (0x14273c7bb): Faithguard zeroes
            // combined_energy_shield_+% (including Global Defences) and all slot ES% on ES; Ward takes that bucket
            // instead of combined_global_defences_+% so Global Defences applies once on Ward and zero times on ES.
            wardIncreased += totalEnergyShieldPct - b.GlobalDefencesPct;
            totalEnergyShieldPct = 0;
        }
        int energyShieldPct = (int)Math.Clamp(totalEnergyShieldPct, int.MinValue, int.MaxValue);
        // Life-to-Shield conversion retains the source's Life increases and gains the destination's Shield increases.
        decimal convertedShield = lifeConversion == 0 ? 0m : b.ChaosInoculation ? 1m
            : Math.Max(0m, flatLife) * lifeConversion / 100m
                * Math.Max(0m, 100m + b.LifePct + totalEnergyShieldPct) / 100m * lifeMore;
        if (Quantities.Active("life_to_energy_shield"))
            convertedShield = Quantities.Of("life_to_energy_shield", convertedShield, LifeToShieldInputs,
                [flatLife, lifeConversion, b.LifePct, totalEnergyShieldPct, b.LifeMorePct, b.ChaosInoculation ? 1 : 0]);
        uint energyShield = b.NoEnergyShield ? 0u : (uint)Rating(Increased(b.EnergyShield, b.ShieldEnergyShield, b.BodyEnergyShield,
            totalEnergyShieldPct,
            faithguard ? 0 : (long)b.ShieldEnergyShieldPct + b.SharedShieldDefencesPct,
            faithguard ? 0 : b.BodyEnergyShieldPct,
            slot: b.HelmetEnergyShield, slotIncrease: faithguard ? 0 : b.HelmetEnergyShieldPct,
            extraSlot: b.GlovesBootsEnergyShield, extraSlotIncrease: faithguard ? 0 : b.GlovesBootsEnergyShieldPct) + b.SlotEnergyShieldBonus + convertedShield);
        decimal WardTerm(decimal basis, long addedIncrease) =>
            ComputeWardTerm(basis, wardIncreased, addedIncrease);
        decimal shieldWard = Math.Max(0m, b.ShieldWard), bodyWard = Math.Max(0m, b.BodyWard),
            helmetWard = Math.Max(0m, b.HelmetWard), glovesBootsWard = Math.Max(0m, b.GlovesBootsWard);
        decimal otherEquipmentWard = Math.Max(0m, b.EquipmentWard - shieldWard - bodyWard - helmetWard - glovesBootsWard);
        decimal wardTotal = WardTerm(b.Ward, 0)
            + WardTerm(otherEquipmentWard, b.EquipmentWardPct)
            + (b.NoShieldDefences ? 0m : WardTerm(shieldWard, (long)b.EquipmentWardPct + b.SharedShieldDefencesPct + (faithguard ? b.ShieldEnergyShieldPct : 0)))
            + WardTerm(bodyWard * (b.DoubleBodyDefences ? 2m : 1m), (long)b.EquipmentWardPct + (faithguard ? b.BodyEnergyShieldPct : 0))
            + WardTerm(helmetWard, (long)b.EquipmentWardPct + (faithguard ? b.HelmetEnergyShieldPct : 0))
            + WardTerm(glovesBootsWard, (long)b.EquipmentWardPct + (faithguard ? b.GlovesBootsEnergyShieldPct : 0));
        uint ward = ComputeWardFinal(wardTotal, b.WardMorePct);
        if (b.DefencesAreZero)
        {
            armour = 0;
            evasion = 0;
            evasionWhileMoving = evasionWhileMoving.HasValue ? 0 : null;
            energyShield = 0;
            ward = 0;
        }
        else if (b.NoArmourOrEnergyShield)
        {
            armour = 0;
            energyShield = 0;
        }
        bool maxResistanceTable = Quantities.Active("maximum_resistance");
        int Max(int bonus) => Math.Min(DamageModel.MaxResistCap, DamageModel.DefaultMaxResistance + bonus) is var byCode && maxResistanceTable
            ? (int)Quantities.Of("maximum_resistance", byCode, BonusInputs, [bonus]) : byCode;
        int maxBlock = Math.Min(DamageModel.BlockChanceCap, DamageModel.DefaultMaxBlockChance + b.BlockChanceMax);
        if (Quantities.Active("maximum_block_chance")) maxBlock = (int)Quantities.Of("maximum_block_chance", maxBlock, BonusInputs, [b.BlockChanceMax]);
        int maxSpellBlock = Math.Min(DamageModel.BlockChanceCap, DamageModel.DefaultMaxSpellBlockChance + b.SpellBlockChanceMax);
        if (Quantities.Active("maximum_spell_block_chance")) maxSpellBlock = (int)Quantities.Of("maximum_spell_block_chance", maxSpellBlock, BonusInputs, [b.SpellBlockChanceMax]);
        long meleeStrTotal = str + (long)b.MeleeDamageBonusAttributesFromJewels;
        long meleeFromStr = b.NoStrengthBonuses ? 0L : meleeStrTotal / 5L;
        if (Quantities.Active("melee_physical_damage_+%_from_strength"))
            meleeFromStr = (long)Quantities.Of("melee_physical_damage_+%_from_strength", meleeFromStr, AttributeShareInputs, [meleeStrTotal, b.NoStrengthBonuses ? 1 : 0]);
        // Versatile Combatant: -10% to both maxima. The overcap spell block is applied after the weapon/shield base
        // in PoolsFor (the keystone reads the final uncapped attack chance).
        if (b.VersatileCombatant)
        {
            maxBlock = ComputeVersatileMaxBlock(maxBlock, true);
            maxSpellBlock = ComputeVersatileMaxBlock(maxSpellBlock, true);
        }
        // PoB CalcOffence: rate = base rate * (1 + increased / 100) * more. The client takes one integer
        // main_hand_attack_speed_+%, so send the equivalent increased value (93 for 75% increased and 10% more).
        // attack_speed_+%_per_200_accuracy_rating is per 150 in its own text and in the client: floor(accuracy / 150) x value
        // joins increased (0x1427088d0). shortcut: the off hand uses this accuracy and a gem's own accuracy does not count,
        // until a weapon's local accuracy feeds the pools per hand.
        int attackSpeedIncreased = ComputeAttackSpeedIncreased(b.AttackSpeedPct, accuracy, b.AttackSpeedPer150Accuracy);
        int attackSpeedPct = ResolveAttackSpeed(attackSpeedIncreased, b.AttackSpeedMorePct);
        int uncappedSuppression = ComputeDexSuppression(b.SpellSuppressionChance, dex, b.SpellSuppressionPerFifteenDexterity);
        return new(level, life, mana, accuracy, ExperienceFor(level),
            Armour: armour, ArmourPct: armourPct, Evasion: evasion, EvasionPct: evasionPct,
            EnergyShieldPct: energyShieldPct, EnergyShield: energyShield,
            MeleePhysicalDamagePct: (int)Math.Clamp(meleeFromStr
                + b.MeleePhysicalDamagePct, int.MinValue, int.MaxValue),
            Strength: str, Dexterity: dex, Intelligence: intel,
            FireResistance: b.FireResistanceOverride ?? BaseResistance + b.FireResistance,
            ColdResistance: b.ColdResistanceOverride ?? BaseResistance + b.ColdResistance,
            LightningResistance: b.LightningResistanceOverride ?? BaseResistance + b.LightningResistance,
            ChaosResistance: BaseResistance + b.ChaosResistance,
            FireMaxResistance: Max(b.FireMaxResistance), ColdMaxResistance: Max(b.ColdMaxResistance),
            LightningMaxResistance: Max(b.LightningMaxResistance), ChaosMaxResistance: Max(b.ChaosMaxResistance),
            SpellSuppressionChance: ComputeSuppressionChance(uncappedSuppression, b.ConvertSuppressionToSpellDodge),
            SpellSuppressionChanceUncapped: uncappedSuppression,
            SpellSuppressionEffect: ComputeSuppressionEffect(b.SpellSuppressionEffect),
            SpellSuppressionLucky: b.SpellSuppressionLucky, SpellSuppressionUnlucky: b.SpellSuppressionUnlucky,
            SpellSuppressionWhileFullLife: b.SpellSuppressionWhileFullLife,
            SpellSuppressionWhileMoving: b.SpellSuppressionWhileMoving,
            SpellSuppressionIfHitRecently: b.SpellSuppressionIfHitRecently,
            SpellSuppressionWhileFullEnergyShield: b.SpellSuppressionWhileFullEnergyShield,
            MovementVelocityPct: b.MovementVelocityPct,
            BlockChance: b.BlockChance, SpellBlockChance: b.SpellBlockChance,
            BlockChanceMax: maxBlock, SpellBlockChanceMax: maxSpellBlock, BlockChanceUncapped: b.BlockChance,
            SpellBlockChanceUncapped: b.SpellBlockChance,
            SpellBlockPer5AttackBlock: b.SpellBlockPer5AttackBlock, LifeGainedOnBlock: b.LifeGainedOnBlock,
            ManaGainedOnBlock: b.ManaGainedOnBlock, VersatileCombatant: b.VersatileCombatant,
            AttackBlockLucky: b.AttackBlockLucky, SpellBlockLucky: b.SpellBlockLucky,
            AttackBlockUnlucky: b.AttackBlockUnlucky, SpellBlockUnlucky: b.SpellBlockUnlucky, AttackSpeedPct: attackSpeedPct,
            CriticalStrikeChancePct: b.CriticalStrikeChancePct + b.LightningOvercapCritPct,
            SpellCriticalStrikeChancePct: b.SpellCriticalStrikeChancePct + b.LightningOvercapCritPct,
            CriticalStrikeMultiplier: DamageModel.BaseCriticalStrikeMultiplier + b.CriticalStrikeMultiplier,
            SpellCriticalStrikeMultiplier: DamageModel.BaseCriticalStrikeMultiplier + b.SpellCriticalStrikeMultiplier,
            SpellCriticalStrikeChance: DamageModel.CriticalStrikeChancePerMyriad(
                DamageModel.BaseSpellCriticalStrikeChancePerMyriad,
                b.SpellCriticalStrikeChancePct + b.LightningOvercapCritPct),
            AccuracyPct: b.AccuracyPct,
            AccuracyMoreVsUniquePct: b.AccuracyMoreVsUniquePct,
            AccuracyMoreInCloseRangePct: b.AccuracyMoreInCloseRangePct,
            ManaReservationEfficiencyPct: b.ManaReservationEfficiencyPct,
            LifeReservationEfficiencyPct: b.LifeReservationEfficiencyPct,
            AuraEffectPct: b.AuraEffectPct, AuraAreaPct: b.AuraAreaPct,
            ColdOvercapEvasionPct: b.ColdOvercapEvasionPct, LightningOvercapCritPct: b.LightningOvercapCritPct,
            ArmourAppliesToChaosDamage: b.ArmourAppliesToChaosDamage,
            Ward: ward,
            EvasionWhileMoving: evasionWhileMoving)
            {
                ArmourWhileMoving = armourWhileMoving,
                AttributesResolved = true, AccuracyBase = accuracyBase,
                AttackSpeedIncreasedPct = attackSpeedIncreased, AttackSpeedMorePct = b.AttackSpeedMorePct,
                ConvertSuppressionToSpellDodge = b.ConvertSuppressionToSpellDodge, BaseSpellDodgeChance = b.BaseSpellDodgeChance,
            };
    }

    public static Func<long, int, int, int>? AttackSpeedCombinedFormula;

    public static int ResolveAttackSpeed(long increased, int more)
    {
        int code = (int)Math.Clamp(
            Math.Round(((1 + increased / 100d) * (1 + more / 100d) - 1) * 100d, MidpointRounding.AwayFromZero),
            -99, int.MaxValue);
        return AttackSpeedCombinedFormula is { } f ? f(increased, more, code) : code;
    }

    private static uint[] Experience = default!;

    /// <summary>Every level's starting experience (index = level − 1), ExperienceLevels.dat.</summary>
    public static IReadOnlyList<uint> LevelStarts => Experience;

    /// <summary>The experience at the start of a level (ExperienceLevels.dat; level 37: 12 361 842). The client derives
    /// the level from the Player component's experience (04 §4).</summary>
    public static uint ExperienceFor(int level)
    {
        var table = Experience;
        return level >= 1 && level <= table.Length ? table[level - 1] : 0;
    }

    private static uint[] LoadExperience() => ClientTables.TableOrNull("ExperienceLevels") is { } levels
        ? [.. levels.OrderBy(r => r.Int("Level")).Select(r => (uint)r.Long("Experience"))] : [0];
}
