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
    public readonly record struct ResistanceScaling(int Fire, int Cold, int Lightning, int Chaos, bool DoubleChaos)
    {
        public int Apply(DamageType type, int raw)
        {
            int increase = type switch
            {
                DamageType.Fire => Fire,
                DamageType.Cold => Cold,
                DamageType.Lightning => Lightning,
                DamageType.Chaos => Chaos,
                _ => 0,
            };
            int more = type == DamageType.Chaos && DoubleChaos ? 2 : 1;
            if (increase == 0 && more == 1) return raw;
            return (int)Math.Clamp((decimal)raw * Math.Max(0L, 100L + increase) * more / 100m, int.MinValue, int.MaxValue);
        }
    }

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
        public int FireOvercapArmourPct { get; init; }
        public int LightningOvercapManaPct { get; init; }
        public int SpellBlockEnergyShieldIncrease { get; init; }
        public int ArmourAt(bool moving) => moving ? ArmourWhileMoving ?? Armour : Armour;
        // Calculated zero attributes are valid; legacy partial pool records may still need class defaults.
        public bool AttributesResolved { get; init; }
        public bool IgnoreAttributeRequirements { get; init; }
        public bool FixedMovementVelocity { get; init; }
        public bool EvasionBasedOnWard { get; init; }
        public bool ImpalesNearbyEnemies { get; init; }
        public bool HalveColdAndLightningResistance { get; init; }
        public (int? Fire, int? Cold, int? Lightning) FixedElementalResistances { get; init; }
        public bool ZeroElementalResistance { get; init; }
        public bool ZeroChaosResistance { get; init; }
        public ResistanceScaling ResistanceModifiers { get; init; }
        public bool IgnoreLightningResistance { get; init; }
        public int ChaosResistancePerLightningResistance { get; init; }
        public bool ImmuneToAllyBuffAuras { get; init; }
        public bool BuffAurasDoNotReachAllies { get; init; }
        public int? AttackSpeedIncreasedPct { get; init; }
        public int AttackSpeedMorePct { get; init; }
        // Conditional attack block from the completed stat snapshot enters before these multipliers.
        public (int Base, double Factor)? AttackBlockBeforeMultipliers { get; init; }
        /// <summary>The block "increased" and "more" multiplier that also scales flat spell block gains.</summary>
        public double BlockFactor { get; init; } = 1;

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
        public int ArmourPctPer100ReservedMana { get; init; }
        public int ArmourPctFromReservedMana { get; init; }
        public int VsBlindedCriticalPct { get; init; }
        public int VsPoisonedCriticalPct { get; init; }
        public bool ChillsUnchilledEnemiesOnBleed { get; init; }
        public bool WhileMovingStats { get; init; }
        public bool ConvertSuppressionToSpellDodge { get; init; }
        public int BaseSpellDodgeChance { get; init; }
        // Real pool builds retain the signed base before the one final floor; legacy partial pools use their rating.
        public long AccuracyBase { get; init; } = Accuracy;
        public uint? LifeBeforeChaosInoculation { get; init; }
        public uint LifeBasedHitThreshold => LifeBeforeChaosInoculation ?? Life;
        public decimal BaseLife { get; init; }
        public long BaseMana { get; init; }
        public int LifePct { get; init; }
        public int ManaPct { get; init; }
        public decimal LifeMoreFactor { get; init; } = 1m;
        public decimal ManaMoreFactor { get; init; } = 1m;
        public bool NoMana { get; init; }
        public int AccuracyAreaMorePct { get; init; }
        public int AccuracyWeaponMorePct { get; init; }
        // Deadeye's Avidity: "5% more Accuracy Rating per Frenzy Charge" (Stats row 20753, PassiveSkills
        // AscendancyDeadeye10) -- the per-charge value times the charges held, multiplied once per pool build by
        // PlayerAccuracyModifiers, so it reaches every attack. Kept out of AccuracyPct, which is the increased bucket.
        public int AccuracyChargeMorePct { get; init; }
        /// <summary>Global Accuracy more multiplier from <see cref="Stat.AccuracyRatingIsDoubled"/>
        /// (PoE 3.29: 50% more Global Accuracy Rating), carried into <see cref="PlayerAccuracyModifiers"/>.</summary>
        public int AccuracyGlobalMorePct { get; init; }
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
        public bool NoArmour { get; init; }
        public int MeleeDamageBonusAttributesFromJewels { get; init; }
        public bool IronFortressStrengthBonus { get; init; }
        public bool NoEnergyShield { get; init; }
        public bool NoEnergyShieldFromIntelligence { get; init; }
        public bool EnergyShieldAdditiveModifiersInsteadApplyToWard { get; init; }
        public int GlobalDefencesPct { get; init; }
        public int LifeToEnergyShieldPct { get; init; }
        public int EvasionIncreasePer500MaximumMana { get; init; }
        public int EvasionPerTenMaximumLife { get; init; }
        public int ArmourStrengthDivisor { get; init; }
        public int ManaStrengthDivisor { get; init; }
        public decimal ManaMoreFactor { get; init; } = 1m;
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
        public int FireOvercapArmourPct { get; init; }
        public int LightningOvercapManaPct { get; init; }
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

    static readonly string[] s_charPercentFlooredInputs = ["value", "percent"];
    static readonly string[] s_characterSuppressionChanceCappedInputs = ["uncapped", "converted"];
    static readonly string[] s_characterSpellDodgeChanceInputs = ["base_dodge", "uncapped", "converted"];
    static readonly string[] s_charStrengthLifeGrantInputs = ["strength", "suppressed"];
    static readonly string[] s_charIntelligenceManaGrantInputs = ["intel", "suppressed"];
    static readonly string[] s_charLifeMoreFactorInputs = ["more_pct"];
    static readonly string[] s_maximumLifeInputs = ["base", "level", "strength", "no_life_from_strength", "flat", "increased", "more", "to_energy_shield", "chaos_inoculation"];
    static readonly string[] s_maximumManaInputs = ["base", "level", "intelligence", "no_mana_from_intelligence", "flat", "increased"];
    static readonly string[] s_accuracyRatingBaseInputs = ["level", "per_level_extra", "dexterity", "no_dexterity_bonuses", "dexterity_triple", "flat", "from_intelligence", "from_strength"];
    static readonly string[] s_defenceScaledInputs = ["basis", "increased"];
    static readonly string[] s_characterDefenceMoreScaledInputs = ["value", "more_pct"];
    static readonly string[] s_charRatingRoundedInputs = ["value"];
    static readonly string[] s_charEvasionIntPctInputs = ["per_10_int", "intel"];
    static readonly string[] s_evasionFromDexInputs = ["attribute", "none"];
    static readonly string[] s_evasionRatingBaseInputs = ["flat", "per_ten_life", "life"];
    static readonly string[] s_esFromIntInputs = ["attribute", "none"];
    static readonly string[] s_charEsStrPctInputs = ["per_10_str", "str"];
    static readonly string[] s_lifeToEnergyShieldInputs = ["flat_life", "conversion", "life_increased", "energy_shield_increased", "life_more", "chaos_inoculation"];
    static readonly string[] s_charWardTermInputs = ["basis", "ward_inc", "added_inc"];
    static readonly string[] s_characterWardFinalInputs = ["ward_total", "more_pct"];
    static readonly string[] s_maximumResistanceInputs = ["bonus"];
    static readonly string[] s_maximumBlockChanceInputs = ["bonus"];
    static readonly string[] s_maximumSpellBlockChanceInputs = ["bonus"];
    static readonly string[] s_characterVersatileMaxBlockInputs = ["max_block", "versatile"];
    static readonly string[] s_characterAttackSpeedWithAccuracyInputs = ["base_pct", "accuracy", "per_150_acc"];
    static readonly string[] s_meleePhysFromStrInputs = ["attribute", "none"];
    static readonly string[] s_characterSuppressionFromDexInputs = ["base_chance", "dex", "per_15_dex"];
    static readonly string[] s_characterSuppressionEffectInputs = ["bonus"];
    static readonly string[] s_attackSpeedCombinedPctInputs = ["increased", "more"];

    static int Percent(int value, int percent)
    {
        int code = percent == 0 ? value : (int)Math.Floor(value * (100 + percent) / 100.0);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(Math.Floor(Quantities.OfDouble("char_percent_floored", code, s_charPercentFlooredInputs, [value, percent])), int.MinValue, int.MaxValue);
    }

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

    /// <summary>Spell Suppression chance with the conditional passives whose condition holds now (on full life, moving,
    /// hit an enemy recently, on full energy shield), bounded to 0..100% after every active source is added.</summary>
    public static int SuppressionChance(Pools p, bool fullLife, bool moving, bool hitRecently,
        bool fullEnergyShield = false)
    {
        bool hasOverrides = Quantities.HasOverrides;
        long uncapped = !p.ConvertSuppressionToSpellDodge || hasOverrides
            ? UncappedSuppressionChance(p, fullLife, moving, hitRecently, fullEnergyShield) : 0;
        int code = p.ConvertSuppressionToSpellDodge ? 0 : (int)Math.Clamp(uncapped, 0L, DamageModel.SpellSuppressionChanceCap);
        return !hasOverrides ? code
            : (int)Math.Clamp(Quantities.Of("character_suppression_chance_capped", code, s_characterSuppressionChanceCappedInputs,
                [uncapped, p.ConvertSuppressionToSpellDodge ? 1m : 0m]), 0m, int.MaxValue);
    }

    public static int SpellDodgeChance(Pools p, bool fullLife, bool moving, bool hitRecently, bool fullEnergyShield = false)
    {
        bool hasOverrides = Quantities.HasOverrides;
        long uncapped = p.ConvertSuppressionToSpellDodge || hasOverrides
            ? UncappedSuppressionChance(p, fullLife, moving, hitRecently, fullEnergyShield) : 0;
        long chance = p.BaseSpellDodgeChance + (p.ConvertSuppressionToSpellDodge ? (long)Math.Floor(uncapped / 2d) : 0);
        int code = (int)Math.Clamp(chance, 0L, DamageModel.SpellDodgeChanceCap);
        return !hasOverrides ? code
            : (int)Math.Clamp(Quantities.Of("character_spell_dodge_chance", code, s_characterSpellDodgeChanceInputs,
                [p.BaseSpellDodgeChance, uncapped, p.ConvertSuppressionToSpellDodge ? 1m : 0m]), 0m, int.MaxValue);
    }

    public static long UncappedSuppressionChance(Pools p, bool fullLife, bool moving, bool hitRecently, bool fullEnergyShield) =>
        (long)(p.SpellSuppressionChanceUncapped ?? p.SpellSuppressionChance)
            + (fullLife ? p.SpellSuppressionWhileFullLife : 0)
            + (moving ? p.SpellSuppressionWhileMoving : 0)
            + (hitRecently ? p.SpellSuppressionIfHitRecently : 0)
            + (fullEnergyShield ? p.SpellSuppressionWhileFullEnergyShield : 0);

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
        bool hasOverrides = Quantities.HasOverrides;
        int strengthLife = b.NoLifeFromStrength || b.NoStrengthBonuses ? 0 : str / 2;
        if (hasOverrides)
            strengthLife = (int)Math.Clamp(Quantities.Of("char_strength_life_grant", strengthLife, s_charStrengthLifeGrantInputs,
                [str, b.NoLifeFromStrength || b.NoStrengthBonuses ? 1m : 0m]), int.MinValue, int.MaxValue);
        int intelligenceMana = b.NoManaFromIntelligence || b.NoIntelligenceBonuses ? 0 : intel / 2;
        if (hasOverrides)
            intelligenceMana = (int)Math.Clamp(Quantities.Of("char_intelligence_mana_grant", intelligenceMana, s_charIntelligenceManaGrantInputs,
                [intel, b.NoManaFromIntelligence || b.NoIntelligenceBonuses ? 1m : 0m]), int.MinValue, int.MaxValue);
        // Complete attribute groups and signed per-level additions join the flat bucket after final attributes.
        // Preserve the existing floor projection; pinned PoB's final pool round is a separate parity question.
        // Equipment ES-to-Life conversion can supply a large flat value. Keep the signed panel stat representable.
        decimal extraLife = (decimal)b.Life + LifeManaPoolSources.AdditionalLife(level, dex, intel, b);
        decimal flatLife = c.BaseMaxLife + 12m * level + strengthLife + extraLife;
        long extraMana = (long)b.Mana + LifeManaPoolSources.AdditionalMana(level, intel, b);
        long flatMana = c.BaseMaxMana + 6L * level + intelligenceMana + extraMana;
        int lifeConversion = Math.Clamp(b.LifeToEnergyShieldPct, 0, 100);
        decimal lifeMore = Math.Max(0m, 100m + b.LifeMorePct) / 100m;
        if (hasOverrides)
            lifeMore = Quantities.Of("char_life_more_factor", lifeMore, s_charLifeMoreFactorInputs, [b.LifeMorePct]);
        uint ordinaryLife = (uint)Math.Clamp(decimal.Floor(flatLife
            * (100m + b.LifePct) / 100m * lifeMore * (100 - lifeConversion) / 100m), 1m, int.MaxValue);
        uint life = b.ChaosInoculation ? 1u : ordinaryLife;
        if (hasOverrides)
            life = (uint)Math.Clamp(Quantities.Of("maximum_life", life, s_maximumLifeInputs,
                [c.BaseMaxLife, level, str, b.NoLifeFromStrength || b.NoStrengthBonuses ? 1m : 0m,
                    extraLife, b.LifePct, b.LifeMorePct, b.LifeToEnergyShieldPct, b.ChaosInoculation ? 1m : 0m]),
                1m, int.MaxValue);
        int manaPct = ActorScale.Saturate((long)b.ManaPct + (b.ManaStrengthDivisor > 0 ? str / b.ManaStrengthDivisor : 0));
        uint mana = b.ManaPerFourStrength == 0
            ? (uint)Math.Clamp(decimal.Floor(flatMana * (100m + manaPct) / 100m * b.ManaMoreFactor), 0m, int.MaxValue)
            : StrengthMana.Maximum(flatMana, str, b.ManaPerFourStrength, manaPct, b.ManaMoreFactor);
        if (hasOverrides && b.ManaPerFourStrength == 0)
            mana = (uint)Math.Clamp(Quantities.Of("maximum_mana", mana, s_maximumManaInputs,
                [c.BaseMaxMana, level, intel, b.NoManaFromIntelligence || b.NoIntelligenceBonuses ? 1m : 0m, extraMana, manaPct]),
                0m, int.MaxValue);
        // PoB CalcOffence: accuracy = floor(base * (1 + increased / 100)) with no more multiplier modelled. The
        // Accuracy Mastery can replace the 2 per level and 2 per dexterity, and add Accuracy equal to Intelligence.
        long accuracyPerLevel = 2L + b.AccuracyPerLevel;
        int accuracyPerDex = b.NoDexterityBonuses ? 0 : b.DexterityAccuracyTriple ? 3 : 2;
        long accuracyFromInt = b.AccuracyEqualsIntelligence ? intel : 0;
        long accuracyFromStr = (long)str * b.AccuracyFromStrengthPct / 100;
        long accuracyBase = accuracyPerLevel * level + (long)accuracyPerDex * dex + b.Accuracy + accuracyFromInt + accuracyFromStr;
        if (hasOverrides)
            accuracyBase = (long)Math.Clamp(Quantities.Of("accuracy_rating_base", accuracyBase, s_accuracyRatingBaseInputs,
                [level, b.AccuracyPerLevel, dex, b.NoDexterityBonuses ? 1m : 0m, b.DexterityAccuracyTriple ? 1m : 0m,
                    b.Accuracy, accuracyFromInt, accuracyFromStr]), long.MinValue, long.MaxValue);
        int accuracy = (resolveAccuracy ?? AccuracyRating.Calculate)(accuracyBase, b.AccuracyPct);
        // PoB CalcDefence: armour and evasion are flat defences raised by their increased modifiers. Evasion keeps the
        // character's 15 base and gains 1% per 5 dexterity; armour has no base outside items and passives. The
        // overcapped cold resistance's increase is one of the evasion increases (it applies before the conversion, so
        // Iron Reflexes' converted evasion keeps it, as PoB's converted branch reads the same Evasion INC bucket).
        // The overcapped fire resistance's increase is one of the armour increases, as cold's is for evasion.
        int armourPct = ActorScale.Saturate((long)b.ArmourPct + b.FireOvercapArmourPct
            + (b.ArmourStrengthDivisor > 0 ? str / b.ArmourStrengthDivisor : 0));
        // Native slot calculations add slot-specific increases to the applicable global bucket. Sum fractional
        // contributions before rounding the final rating (AR 0x142739a97, EV 0x14273114b, ES 0x142533297).
        // A further slot (the helmet, or the gloves and boots) has its own increase in the same way.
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
            decimal Scale(decimal basis, long added = 0)
            {
                decimal code = basis * Math.Max(0m, 100m + increase + added) / 100m;
                return !hasOverrides ? code
                    : Quantities.Of("defence_scaled", code, s_defenceScaledInputs, [basis, (decimal)increase + added]);
            }
            return Scale(Math.Max(0m, total - fromShield - fromBody - fromSlot - fromExtra + fromBoth))
                + (b.NoShieldDefences ? 0m : Scale(fromShield, shieldIncrease))
                + Scale(fromBody, bodyIncrease) * bodyFactor
                + Scale(fromSlot - fromBoth, slotIncrease)
                + Scale(fromExtra - fromBoth, extraSlotIncrease)
                + Scale(fromBoth, slotIncrease + extraSlotIncrease);
        }
        decimal More(decimal value, decimal increase)
        {
            decimal factor = Math.Max(0m, 100m + increase) / 100m;
            decimal code = factor > 1m && value > decimal.MaxValue / factor ? decimal.MaxValue : value * factor;
            return !hasOverrides ? code
                : Quantities.Of("character_defence_more_scaled", code, s_characterDefenceMoreScaledInputs, [value, increase]);
        }
        int Rating(decimal value)
        {
            int code = (int)Math.Clamp(Math.Round(value, MidpointRounding.AwayFromZero), 0m, int.MaxValue);
            return !hasOverrides ? code
                : (int)Math.Clamp(Quantities.Of("char_rating_rounded", code, s_charRatingRoundedInputs, [value]), 0m, int.MaxValue);
        }
        decimal armourValue = More(More(Increased(b.Armour, b.ShieldArmour, b.BodyArmour, armourPct,
            (long)b.ShieldArmourPct + b.SharedShieldDefencesPct, b.BodyArmourPct, bodyAsArmour: true,
            b.GlovesBootsArmour, b.GlovesBootsArmourPct,
            b.HelmetGlovesArmour, b.HelmetGlovesArmourPct, b.GlovesArmour), b.ArmourMorePct), b.ExtraDefenceMorePct);
        // These item coefficients use complete groups of final production attributes. They join ordinary INC,
        // before slot increases/MORE; Iron Reflexes retains this item term while excluding inherent Dexterity.
        long evasionIntPct = (long)b.EvasionPctPerTenIntelligence * (intel / 10);
        if (hasOverrides)
            evasionIntPct = (long)Math.Clamp(Quantities.Of("char_evasion_int_pct", evasionIntPct, s_charEvasionIntPctInputs,
                [b.EvasionPctPerTenIntelligence, intel]), long.MinValue, long.MaxValue);
        // Mana conversion changes how many complete 500-mana groups contribute to evasion.
        int? convertedManaArmour = null;
        if (b.MentalConditioning && !b.NoMana)
        {
            long rawFlatManaTwice = (long)Math.Clamp(2m * (c.BaseMaxMana + 6L * level + b.Mana
                + LifeManaPoolSources.AdditionalMana(level, intel, b) + StrengthMana.Flat(str, b.ManaPerFourStrength))
                + (b.NoManaFromIntelligence || b.NoIntelligenceBonuses ? 0 : intel), long.MinValue, long.MaxValue);
            (mana, convertedManaArmour) = PowerOfPurpose.Pools(rawFlatManaTwice, b with { ManaPct = manaPct }, intel);
        }
        if (b.NoMana) mana = 0;
        long ordinaryEvasionPct = (long)b.EvasionPct + b.ColdOvercapEvasionPct + evasionIntPct
            + (long)b.EvasionIncreasePer500MaximumMana * (mana / 500);
        long evasionDexPct = b.NoDexterityBonuses || b.NoDexterityEvasion || dex <= 0 ? 0L : (dex + 4L) / 5L;
        if (hasOverrides)
            evasionDexPct = (long)Math.Clamp(Quantities.Of("evasion_rating_+%_from_dexterity", evasionDexPct, s_evasionFromDexInputs,
                [dex, b.NoDexterityBonuses || b.NoDexterityEvasion ? 1m : 0m]), long.MinValue, long.MaxValue);
        long totalEvasionPct = evasionDexPct + ordinaryEvasionPct;
        int evasionPct = (int)Math.Clamp(totalEvasionPct, int.MinValue, int.MaxValue);
        decimal evasionBase = BaseEvasion + b.Evasion + (long)b.EvasionPerTenMaximumLife * (life / 10);
        if (hasOverrides)
            evasionBase = Quantities.Of("evasion_rating_base", evasionBase, s_evasionRatingBaseInputs,
                [b.Evasion, b.EvasionPerTenMaximumLife, life]);
        decimal evasionValue = More(More(Increased(evasionBase, b.ShieldEvasion, b.BodyEvasion, totalEvasionPct,
            (long)b.ShieldEvasionPct + b.SharedShieldDefencesPct, b.BodyEvasionPct,
            slot: b.HelmetBootsEvasion, slotIncrease: b.HelmetBootsEvasionPct), b.EvasionMorePct), b.ExtraDefenceMorePct);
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
        int armour = convertedManaArmour ?? Rating(armourValue), evasion = Rating(evasionValue);
        if (b.NoArmour) armour = 0;
        if (convertedManaArmour.HasValue || b.NoArmour) armourWhileMoving = null;
        // Native ClientStrings IntelligenceDescription: 10 Intelligence grants 1% increased ES.
        // Pinned PoB CalcPerform applies complete groups after resolving final attributes.
        long esIntPct = b.NoIntelligenceBonuses || b.NoEnergyShieldFromIntelligence ? 0L : intel / 10L;
        if (hasOverrides)
            esIntPct = (long)Math.Clamp(Quantities.Of("energy_shield_+%_from_intelligence", esIntPct, s_esFromIntInputs,
                [intel, b.NoIntelligenceBonuses || b.NoEnergyShieldFromIntelligence ? 1m : 0m]), long.MinValue, long.MaxValue);
        long esStrPct = (long)b.EnergyShieldPctPerTenStrength * (str / 10);
        if (hasOverrides)
            esStrPct = (long)Math.Clamp(Quantities.Of("char_es_str_pct", esStrPct, s_charEsStrPctInputs, [b.EnergyShieldPctPerTenStrength, str]), long.MinValue, long.MaxValue);
        long totalEnergyShieldPct = esIntPct + b.EnergyShieldPct + esStrPct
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
        if (hasOverrides)
            convertedShield = Quantities.Of("life_to_energy_shield", convertedShield, s_lifeToEnergyShieldInputs,
                [flatLife, lifeConversion, b.LifePct, totalEnergyShieldPct, b.LifeMorePct, b.ChaosInoculation ? 1m : 0m]);
        uint energyShield = b.NoEnergyShield ? 0u : (uint)Rating(Increased(b.EnergyShield, b.ShieldEnergyShield, b.BodyEnergyShield,
            totalEnergyShieldPct,
            faithguard ? 0 : (long)b.ShieldEnergyShieldPct + b.SharedShieldDefencesPct,
            faithguard ? 0 : b.BodyEnergyShieldPct,
            slot: b.HelmetEnergyShield, slotIncrease: faithguard ? 0 : b.HelmetEnergyShieldPct,
            extraSlot: b.GlovesBootsEnergyShield, extraSlotIncrease: faithguard ? 0 : b.GlovesBootsEnergyShieldPct) + convertedShield);
        decimal WardTerm(decimal basis, long addedIncrease)
        {
            decimal code = basis <= 0m ? 0m : basis * Math.Max(0m, 100m + wardIncreased + addedIncrease) / 100m;
            return !hasOverrides ? code : Quantities.Of("char_ward_term", code, s_charWardTermInputs, [basis, wardIncreased, addedIncrease]);
        }
        decimal shieldWard = Math.Max(0m, b.ShieldWard), bodyWard = Math.Max(0m, b.BodyWard),
            helmetWard = Math.Max(0m, b.HelmetWard), glovesBootsWard = Math.Max(0m, b.GlovesBootsWard);
        decimal otherEquipmentWard = Math.Max(0m, b.EquipmentWard - shieldWard - bodyWard - helmetWard - glovesBootsWard);
        decimal wardTotal = WardTerm(b.Ward, 0)
            + WardTerm(otherEquipmentWard, b.EquipmentWardPct)
            + (b.NoShieldDefences ? 0m : WardTerm(shieldWard, (long)b.EquipmentWardPct + b.SharedShieldDefencesPct + (faithguard ? b.ShieldEnergyShieldPct : 0)))
            + WardTerm(bodyWard * (b.DoubleBodyDefences ? 2m : 1m), (long)b.EquipmentWardPct + (faithguard ? b.BodyEnergyShieldPct : 0))
            + WardTerm(helmetWard, (long)b.EquipmentWardPct + (faithguard ? b.HelmetEnergyShieldPct : 0))
            + WardTerm(glovesBootsWard, (long)b.EquipmentWardPct + (faithguard ? b.GlovesBootsEnergyShieldPct : 0));
        uint ward = (uint)Math.Clamp(decimal.Truncate(wardTotal * Math.Max(0m, (100m + b.WardMorePct) / 100m)), 0m, int.MaxValue);
        if (hasOverrides)
            ward = (uint)Math.Clamp(Quantities.Of("character_ward_final", ward, s_characterWardFinalInputs, [wardTotal, b.WardMorePct]),
                0m, int.MaxValue);
        int Max(int bonus)
        {
            int code = Math.Min(DamageModel.MaxResistCap, DamageModel.DefaultMaxResistance + bonus);
            return !hasOverrides ? code
                : (int)Math.Clamp(Quantities.Of("maximum_resistance", code, s_maximumResistanceInputs, [bonus]), int.MinValue, int.MaxValue);
        }
        int maxBlock = Math.Min(DamageModel.BlockChanceCap, DamageModel.DefaultMaxBlockChance + b.BlockChanceMax);
        if (hasOverrides)
            maxBlock = (int)Math.Clamp(Quantities.Of("maximum_block_chance", maxBlock, s_maximumBlockChanceInputs, [b.BlockChanceMax]),
                int.MinValue, int.MaxValue);
        int maxSpellBlock = Math.Min(DamageModel.BlockChanceCap, DamageModel.DefaultMaxSpellBlockChance + b.SpellBlockChanceMax);
        if (hasOverrides)
            maxSpellBlock = (int)Math.Clamp(Quantities.Of("maximum_spell_block_chance", maxSpellBlock, s_maximumSpellBlockChanceInputs,
                [b.SpellBlockChanceMax]), int.MinValue, int.MaxValue);
        // Versatile Combatant: -10% to both maxima. The overcap spell block is applied after the weapon/shield base
        // in PoolsFor (the keystone reads the final uncapped attack chance).
        int preVersatileBlock = maxBlock, preVersatileSpellBlock = maxSpellBlock;
        if (b.VersatileCombatant)
        {
            maxBlock = Math.Max(0, maxBlock - 10);
            maxSpellBlock = Math.Max(0, maxSpellBlock - 10);
        }
        if (hasOverrides)
        {
            maxBlock = (int)Math.Clamp(Quantities.Of("character_versatile_max_block", maxBlock, s_characterVersatileMaxBlockInputs,
                [preVersatileBlock, b.VersatileCombatant ? 1m : 0m]), int.MinValue, int.MaxValue);
            maxSpellBlock = (int)Math.Clamp(Quantities.Of("character_versatile_max_block", maxSpellBlock, s_characterVersatileMaxBlockInputs,
                [preVersatileSpellBlock, b.VersatileCombatant ? 1m : 0m]), int.MinValue, int.MaxValue);
        }
        // PoB CalcOffence: rate = base rate * (1 + increased / 100) * more. The client takes one integer
        // main_hand_attack_speed_+%, so send the equivalent increased value (93 for 75% increased and 10% more).
        // attack_speed_+%_per_200_accuracy_rating is per 150 in its own text and in the client: floor(accuracy / 150) x value
        // joins increased (0x1427088d0). This is the character's accuracy; a skill's own accuracy and the off hand's local
        // accuracy add their extra complete 150s where the skill and the hand are known (the Game module).
        int attackSpeedIncreased = b.AttackSpeedPct + accuracy / 150 * b.AttackSpeedPer150Accuracy;
        if (hasOverrides)
            attackSpeedIncreased = (int)Math.Clamp(Quantities.Of("character_attack_speed_with_accuracy", attackSpeedIncreased,
                s_characterAttackSpeedWithAccuracyInputs, [b.AttackSpeedPct, accuracy, b.AttackSpeedPer150Accuracy]), int.MinValue, int.MaxValue);
        int attackSpeedPct = ResolveAttackSpeed(attackSpeedIncreased, b.AttackSpeedMorePct);
        int meleeStrBonus = b.NoStrengthBonuses ? 0 : (int)Math.Clamp(DamageStats.InherentStrengthDamage(
            str + (long)b.MeleeDamageBonusAttributesFromJewels, b.IronFortressStrengthBonus), int.MinValue, int.MaxValue);
        if (hasOverrides)
            meleeStrBonus = (int)Math.Clamp(Quantities.Of("melee_physical_damage_+%_from_strength", meleeStrBonus, s_meleePhysFromStrInputs,
                [str + (long)b.MeleeDamageBonusAttributesFromJewels, b.NoStrengthBonuses ? 1m : 0m]), int.MinValue, int.MaxValue);
        int meleePhysDamagePct = (int)Math.Clamp((long)meleeStrBonus + b.MeleePhysicalDamagePct, int.MinValue, int.MaxValue);
        int suppressUncapped = b.SpellSuppressionChance + dex / 15 * b.SpellSuppressionPerFifteenDexterity;
        if (hasOverrides)
            suppressUncapped = (int)Math.Clamp(Quantities.Of("character_suppression_from_dex", suppressUncapped, s_characterSuppressionFromDexInputs,
                [b.SpellSuppressionChance, dex, b.SpellSuppressionPerFifteenDexterity]), int.MinValue, int.MaxValue);
        int suppressCapped = b.ConvertSuppressionToSpellDodge ? 0 : Math.Clamp(suppressUncapped, 0, DamageModel.SpellSuppressionChanceCap);
        if (hasOverrides)
            suppressCapped = (int)Math.Clamp(Quantities.Of("character_suppression_chance_capped", suppressCapped, s_characterSuppressionChanceCappedInputs,
                [suppressUncapped, b.ConvertSuppressionToSpellDodge ? 1m : 0m]), 0m, int.MaxValue);
        int suppressEffect = Math.Max(0, DamageModel.SpellSuppressionEffect + b.SpellSuppressionEffect);
        if (hasOverrides)
            suppressEffect = (int)Math.Clamp(Quantities.Of("character_suppression_effect", suppressEffect, s_characterSuppressionEffectInputs,
                [b.SpellSuppressionEffect]), 0m, int.MaxValue);
        return new(level, life, mana, accuracy, ExperienceFor(level),
            Armour: armour, ArmourPct: armourPct, Evasion: evasion, EvasionPct: evasionPct,
            EnergyShieldPct: energyShieldPct, EnergyShield: energyShield,
            MeleePhysicalDamagePct: meleePhysDamagePct,
            Strength: str, Dexterity: dex, Intelligence: intel,
            FireResistance: BaseResistance + b.FireResistance, ColdResistance: BaseResistance + b.ColdResistance,
            LightningResistance: BaseResistance + b.LightningResistance, ChaosResistance: BaseResistance + b.ChaosResistance,
            FireMaxResistance: Max(b.FireMaxResistance), ColdMaxResistance: Max(b.ColdMaxResistance),
            LightningMaxResistance: Max(b.LightningMaxResistance), ChaosMaxResistance: Max(b.ChaosMaxResistance),
            SpellSuppressionChance: suppressCapped,
            SpellSuppressionChanceUncapped: suppressUncapped,
            SpellSuppressionEffect: suppressEffect,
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
                FireOvercapArmourPct = b.FireOvercapArmourPct,
                LightningOvercapManaPct = b.LightningOvercapManaPct,
                AttributesResolved = true, AccuracyBase = accuracyBase,
                LifeBeforeChaosInoculation = b.ChaosInoculation ? ordinaryLife : null,
                BaseLife = flatLife,
                BaseMana = b.NoMana ? 0 : b.ManaPerFourStrength == 0 ? flatMana
                    : Math.Max(0, flatMana + StrengthMana.Flat(str, b.ManaPerFourStrength)),
                LifePct = b.LifePct,
                ManaPct = manaPct,
                LifeMoreFactor = lifeMore,
                ManaMoreFactor = b.ManaMoreFactor,
                NoMana = b.NoMana,
                AttackSpeedIncreasedPct = attackSpeedIncreased, AttackSpeedMorePct = b.AttackSpeedMorePct,
                ConvertSuppressionToSpellDodge = b.ConvertSuppressionToSpellDodge, BaseSpellDodgeChance = b.BaseSpellDodgeChance,
            };
    }

    static int ResolveAttackSpeed(long increased, int more)
    {
        int code = (int)Math.Clamp(
            Math.Round(((1 + increased / 100d) * (1 + more / 100d) - 1) * 100d, MidpointRounding.AwayFromZero),
            -99, int.MaxValue);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(Math.Round(Quantities.OfDouble("attack_speed_combined_pct", code, s_attackSpeedCombinedPctInputs,
                [increased, more]), MidpointRounding.AwayFromZero), -99, int.MaxValue);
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
