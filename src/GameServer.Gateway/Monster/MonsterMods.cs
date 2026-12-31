using System.Text.Json;
using GameServer.Core.Protocol.Instance;
using GameServer.Core;
using DamageModel = GameServer.Core.World.DamageModel;
using DamagePacket = GameServer.Core.World.DamagePacket;
using DamageConversion = GameServer.Core.World.DamageConversion;
using DamageType = GameServer.Core.World.DamageType;

/// <summary>
/// A monster's mods (Agents/docs/protocol/14-monster-packs.md §5): the rarity's own mods (Mods.dat MonsterMagic1–11,
/// MonsterRare1–12, MonsterUnique1–10), the affixes a magic or rare monster rolled, and a rare monster's name
/// (Words.dat keys). <see cref="Effects"/> are the numbers the server's calculations read. One set per monster; kept
/// with the instance (SavedMonster) so a re-entered area has the same mods.
/// </summary>
public sealed record MonsterModSet(IReadOnlyList<ItemMod> Mods, IReadOnlyList<uint> NameWords, MonsterModEffects Effects)
{
    public static readonly MonsterModSet None = new([], [], MonsterModEffects.None);

    /// <summary>True once the monster's passive species and area-tier mods have been folded into <see cref="Effects"/>,
    /// so restoring a <see cref="SavedMonster"/> on area re-entry never stacks them a second time.</summary>
    public bool SpeciesApplied { get; init; }

    /// <summary>Rule sources already evaluated for this retained roll, including evaluations that added no modifiers.</summary>
    public IReadOnlyList<string> AppliedSources { get; init; } = [];

    /// <summary>True when <see cref="Effects"/> left out a handed-over mod's stats, so its module grants them
    /// during the
    /// fight. False for a set that already holds them: MonsterModCatalog.CreateWithHeld, or a set built while
    /// the module
    /// was being replaced.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool HeldBack => Effects[MonsterModEffects.FightGrowthStat] != 0;

    /// <summary>Area stat overrides at this spawn site, including explicit zero values.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyDictionary<uint, int>? SpawnAreaStats { get; init; }

    /// <summary>The rolled affixes (the explicit list), without the rarity's own mods.</summary>
    public IEnumerable<ItemMod> Affixes => Mods.Where(m => m.Section == ModSection.Explicit);

    /// <summary>How many affixes the monster rolled (<see cref="Affixes"/>), counted without allocating: the rarity's own
    /// mods are in <see cref="Mods"/> too (12 for a rare monster), so <c>Mods.Count</c> is not the affix count.</summary>
    public int AffixCount
    {
        get
        {
            int count = 0;
            for (int i = 0; i < Mods.Count; i++)
                if (Mods[i].Section == ModSection.Explicit) count++;
            return count;
        }
    }

    /// <summary>Permanent shrine buffs whose stats have already been folded into <see cref="Effects"/>.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<ushort>? ShrineBuffRows { get; init; }

    /// <summary>The converted increased area-of-effect and critical-strike-chance stats added by a wisp roll
    /// (<c>MapWisps.ApplyAmounts</c>), recorded so re-empowering a living monster can remove the old conversion exactly.</summary>
    public int WispAddedBaseSkillAreaOfEffectPct { get; init; }
    public int WispAddedCriticalStrikeChancePct { get; init; }
}

/// <summary>
/// What a monster's mods change, summed per stat over its mods (Mods.dat stat ids): the numbers the life pool, its hits
/// on the player, its walk, the player's hit chance and the damage the player deals read. Only the stats in
/// <see cref="MonsterModCatalog.Modelled"/> act; the others are kept for the record.
/// </summary>
public sealed class MonsterModEffects : IHasComponents
{
    Components? components;
    public Components Components
    {
        get
        {
            if (components is { } existing) return existing;
            lock (this) return components ??= new Components();
        }
    }
    public static readonly MonsterModEffects None = new(new Dictionary<uint, int>());

    readonly IReadOnlyDictionary<uint, int> ids;
    readonly Dictionary<uint, int>? direct;
    readonly byte _immunityMask;
    readonly bool _cannotBeCrit;
    readonly int _resistAll;
    readonly int _resistFire, _resistCold, _resistLightning, _resistChaos;
    readonly int _maxResAllBonus, _maxResEleBonus;
    readonly int _physicalReductionFlat;
    readonly int _baseDamageTaken, _spellTakenLess, _atlasTakenMore;
    readonly double _spellTakenFactor, _atlasTakenFactor, _bodyguardTakenFactor;
    readonly int _armourFlat, _armourInc, _armourFinal;
    readonly int _evasionFlat, _evasionInc, _evasionFinal;
    readonly int _blockBase, _blockShield, _blockMax;
    readonly int _spellBlockBase, _spellBlockMax;
    readonly bool _cannotBeStunned, _noExtraCriticalDamage;
    internal readonly int AvoidAilmentsFromCritPct, BaseAvoidChillValue, AvoidChillValue, BaseAvoidFreezeValue, AvoidFreezeValue,
        BaseAvoidShockValue, AvoidShockValue, AvoidAllElementalStatusValue, AvoidShockWhileChilledValue;
    internal readonly int ChanceToBeFrozenValue, ChanceToBeShockedValue;
    internal readonly bool CritAlwaysAppliesAilments;
    internal readonly bool ImmuneChill, ImmuneFreeze, ImmuneShock;
    internal readonly int BaseSelfChillDurationMinus, BaseSelfFreezeDurationMinus, BaseSelfShockDurationMinus,
        SelfElementalStatusDurationMinus, BaseAllAilmentDurationOnSelfPlus;
    internal readonly int ChillEffectOnSelf, ColdAilmentEffectOnSelf, ShockedEffectOnSelf, LightningAilmentEffectOnSelf,
        NonDamagingAilmentEffectOnSelf;
    internal readonly int ChillPreventionMsValue, FreezePreventionMsValue, ShockPreventionMsValue;
    public readonly bool BaseCannotBeDamaged, AlternateWhenHitPossible;
    public readonly int AvoidDamagePct, UniqueGainOnslaughtWhenHitMs, ChillEnemyWhenHitMs, ChillEffectPlusPct,
        BlightTakenFromPlayerPct, BaseSpellSuppressionPct;
    public readonly int CurseWhenHitPctSilenceValue, EnemyGrantXRageOnStunValue;
    public readonly int LowLifeThresholdPctValue, GainFrenzyChargePerQuarterLifeValue,
        GainPowerChargePerQuarterLifeValue, BaseWardPct,
        CorruptBloodOnHitPower, CorruptBloodOnHitDurationMs, BaseStunRecoveryPlusPct, StunThresholdPlusPct,
        EnemyDoubleStunDurationPct, MaxFireThorns, MinFireThorns;
    public readonly bool CannotBeFrozenValue, ImmuneToExposureValue, ImmuneToWitherValue;
    public readonly bool FullLifeOverridePossibleValue, LowLifeNotFullLifeValue, LowLifeVulnerabilityValue;

    static readonly uint ScorchedWhenHitStat = Stat.Of("chance_to_be_scorched_when_hit_%"),
        SappedWhenHitStat = Stat.Of("chance_to_be_sapped_when_hit_%");

    /// <summary>By stat id (StatCatalog.Id): a monster's stat graph's values, held as they are.</summary>
    public MonsterModEffects(IReadOnlyDictionary<uint, int> ids)
    {
        this.ids = ids;
        direct = ids as Dictionary<uint, int>;
        LowLifeThresholdPctValue = LowLife.Threshold(ids.GetValueOrDefault(Stat.LowLifeThresholdPctOverride),
            ids.GetValueOrDefault(Stat.LowLifeThresholdPct));
        FullLifeOverridePossibleValue = ids.Count != 0
            && (ids.GetValueOrDefault(Stat.FullLifeThresholdPctOverride) > 0
                || ids.GetValueOrDefault(Stat.YouCountAsFullLifeWhileAffectedByVulnerability) != 0);
        LowLifeNotFullLifeValue = ids.GetValueOrDefault(Stat.YouCountAsLowLifeWhileNotOnFullLife) != 0;
        LowLifeVulnerabilityValue = ids.GetValueOrDefault(Stat.YouCountAsLowLifeWhileAffectedByVulnerability) != 0;
        if (ids.Count > 0)
        {
            byte mask = 0;
            if (ids.GetValueOrDefault(Stat.PhysicalImmunity) != 0) mask |= 1 << (int)DamageType.Physical;
            if (ids.GetValueOrDefault(Stat.BaseFireImmunity) != 0) mask |= 1 << (int)DamageType.Fire;
            if (ids.GetValueOrDefault(Stat.BaseColdImmunity) != 0) mask |= 1 << (int)DamageType.Cold;
            if (ids.GetValueOrDefault(Stat.BaseLightningImmunity) != 0) mask |= 1 << (int)DamageType.Lightning;
            if (ids.GetValueOrDefault(Stat.ChaosImmunity) != 0) mask |= 1 << (int)DamageType.Chaos;
            _immunityMask = mask;
            _cannotBeCrit = ids.GetValueOrDefault(Stat.NeverTakeCriticalStrike) != 0;
            _resistAll = ids.GetValueOrDefault(Stat.ResistAllPct);
            BaseCannotBeDamaged = ids.GetValueOrDefault(Stat.BaseCannotBeDamaged) > 0;
            AlternateWhenHitPossible = ids.GetValueOrDefault(ScorchedWhenHitStat) > 0
                || ids.GetValueOrDefault(SappedWhenHitStat) > 0;
            AvoidDamagePct = ids.GetValueOrDefault(Stat.AvoidDamagePct);
            UniqueGainOnslaughtWhenHitMs = ids.GetValueOrDefault(Stat.UniqueGainOnslaughtWhenHitDurationMs);
            ChillEnemyWhenHitMs = ids.GetValueOrDefault(Stat.ChillEnemyWhenHitDurationMs);
            ChillEffectPlusPct = ids.GetValueOrDefault(Stat.ChillEffectPlusPct);
            BlightTakenFromPlayerPct = ids.GetValueOrDefault(Stat.BlightMonstersDamageTakenFromPlayerSourcesPlusPctFinal);
            BaseSpellSuppressionPct = ids.GetValueOrDefault(Stat.BaseSpellSuppressionChancePct);
            GainFrenzyChargePerQuarterLifeValue = ids.GetValueOrDefault(Stat.GainFrenzyChargeForEachQuarterLifeRemoved);
            GainPowerChargePerQuarterLifeValue = ids.GetValueOrDefault(Stat.GainPowerChargeForEachQuarterLifeRemoved);
            BaseWardPct = ids.GetValueOrDefault(Stat.MonsterGainBaseWardEqualToTotalMaximumLifePct);
            CorruptBloodOnHitPower = ids.GetValueOrDefault(Stat.BaseCorruptBloodWhenHitPctAverageDamageToDealPerMinutePerStack);
            CorruptBloodOnHitDurationMs = ids.GetValueOrDefault(Stat.CorruptedBloodOnHitDuration);
            BaseStunRecoveryPlusPct = ids.GetValueOrDefault(Stat.BaseStunRecoveryPlusPct);
            StunThresholdPlusPct = ids.GetValueOrDefault(Stat.StunThresholdPlusPct);
            EnemyDoubleStunDurationPct = ids.GetValueOrDefault(Stat.EnemyChanceToDoubleStunDurationPctVsSelf);
            MaxFireThorns = ids.GetValueOrDefault(Stat.MaximumFireDamageToReturnWhenHit);
            MinFireThorns = ids.GetValueOrDefault(Stat.MinimumFireDamageToReturnWhenHit);
            CannotBeFrozenValue = ids.GetValueOrDefault(Stat.CannotBeFrozen) != 0
                || ids.GetValueOrDefault(Stat.BaseCannotBeFrozen) != 0;
            ImmuneToExposureValue = ids.GetValueOrDefault(Stat.ImmuneToExposure) != 0;
            ImmuneToWitherValue = ids.GetValueOrDefault(Stat.ImmuneToWither) != 0;
        }
        int resistAllElements = ids.GetValueOrDefault(Stat.BaseResistAllElementsPct);
        _resistFire = ids.GetValueOrDefault(Stat.BaseFireDamageResistancePct) + resistAllElements + _resistAll;
        _resistCold = ids.GetValueOrDefault(Stat.BaseColdDamageResistancePct) + resistAllElements + _resistAll;
        _resistLightning = ids.GetValueOrDefault(Stat.BaseLightningDamageResistancePct) + resistAllElements + _resistAll;
        _resistChaos = ids.GetValueOrDefault(Stat.BaseChaosDamageResistancePct) + _resistAll;
        _maxResAllBonus = ids.GetValueOrDefault(Stat.AdditionalMaximumAllResistancesPct);
        _maxResEleBonus = ids.GetValueOrDefault(Stat.AdditionalMaximumAllElementalResistancesPct);
        CurseWhenHitPctSilenceValue = ids.GetValueOrDefault(Stat.CurseWhenHitPctSilence);
        EnemyGrantXRageOnStunValue = ids.GetValueOrDefault(Stat.EnemyGrantXRageOnStun);
        _physicalReductionFlat = ids.GetValueOrDefault(Stat.BaseAdditionalPhysicalDamageReductionPct);
        _baseDamageTaken = ids.GetValueOrDefault(Stat.BaseDamageTakenPlusPct);
        _spellTakenLess = ids.GetValueOrDefault(Stat.RareMonsterModSpellDamageTakenPlusPctFinal);
        _atlasTakenMore = ids.GetValueOrDefault(Stat.MapMonsterDamageTakenPlusPctFinalFromAtlasKeystone);
        _spellTakenFactor = Math.Max(0, 1 + _spellTakenLess / 100.0);
        _atlasTakenFactor = Math.Max(0, 1 + _atlasTakenMore / 100.0);
        _bodyguardTakenFactor = Math.Max(0, 1 + ids.GetValueOrDefault(Stat.RogueExileBodyguardDamageTakenPlusPctFinal) / 100d);
        _armourFlat = ids.GetValueOrDefault(Stat.BasePhysicalDamageReductionRating);
        _armourInc = ids.GetValueOrDefault(Stat.PhysicalDamageReductionRatingPlusPct);
        _armourFinal = ids.GetValueOrDefault(Stat.DeterminationAuraArmourPlusPctFinal);
        _evasionFlat = ids.GetValueOrDefault(Stat.BaseEvasionRating);
        _evasionInc = ids.GetValueOrDefault(Stat.EvasionRatingPlusPct);
        _evasionFinal = ids.GetValueOrDefault(Stat.GraceAuraEvasionRatingPlusPctFinal);
        _blockBase = ids.GetValueOrDefault(Stat.MonsterBaseBlockPct);
        _blockShield = ids.GetValueOrDefault(Stat.ShieldBlockPct);
        _blockMax = ids.GetValueOrDefault(Stat.MaximumBlockPct);
        _spellBlockBase = ids.GetValueOrDefault(Stat.BaseSpellBlockPct);
        _spellBlockMax = ids.GetValueOrDefault(Stat.BaseMaximumSpellBlockPct);
        _cannotBeStunned = ids.GetValueOrDefault(Stat.BaseCannotBeStunned) > 0;
        _noExtraCriticalDamage = ids.GetValueOrDefault(Stat.SelfTakeNoExtraDamageFromCriticalStrikes) > 0
            || ids.GetValueOrDefault(Stat.VirtualSelfTakeNoExtraDamageFromCriticalStrikes) > 0 || _cannotBeCrit;
        AvoidAilmentsFromCritPct = ids.GetValueOrDefault(Stat.AvoidAilmentsPctFromCrit);
        BaseAvoidChillValue = ids.GetValueOrDefault(Stat.BaseAvoidChillPct);
        AvoidChillValue = ids.GetValueOrDefault(Stat.AvoidChillPct);
        BaseAvoidFreezeValue = ids.GetValueOrDefault(Stat.BaseAvoidFreezePct);
        AvoidFreezeValue = ids.GetValueOrDefault(Stat.AvoidFreezePct);
        BaseAvoidShockValue = ids.GetValueOrDefault(Stat.BaseAvoidShockPct);
        AvoidShockValue = ids.GetValueOrDefault(Stat.AvoidShockPct);
        AvoidAllElementalStatusValue = ids.GetValueOrDefault(Stat.AvoidAllElementalStatusPct);
        AvoidShockWhileChilledValue = ids.GetValueOrDefault(Stat.AvoidShockPctWhileChilled);
        ChanceToBeFrozenValue = ids.GetValueOrDefault(Stat.ChanceToBeFrozenPct);
        ChanceToBeShockedValue = ids.GetValueOrDefault(Stat.ChanceToBeShockedPct);
        CritAlwaysAppliesAilments = ids.GetValueOrDefault(Stat.CriticalStrikesOnYouDoNotAlwaysInflictElementalAilments) == 0;
        ImmuneChill = PlayerElementalAilments.Immune(PlayerElementalAilments.Kind.Chill, ids);
        ImmuneFreeze = PlayerElementalAilments.Immune(PlayerElementalAilments.Kind.Freeze, ids);
        ImmuneShock = PlayerElementalAilments.Immune(PlayerElementalAilments.Kind.Shock, ids);
        BaseSelfChillDurationMinus = ids.GetValueOrDefault(Stat.BaseSelfChillDurationMinusPct);
        BaseSelfFreezeDurationMinus = ids.GetValueOrDefault(Stat.BaseSelfFreezeDurationMinusPct);
        BaseSelfShockDurationMinus = ids.GetValueOrDefault(Stat.BaseSelfShockDurationMinusPct);
        SelfElementalStatusDurationMinus = ids.GetValueOrDefault(Stat.SelfElementalStatusDurationMinusPct);
        BaseAllAilmentDurationOnSelfPlus = ids.GetValueOrDefault(Stat.BaseAllAilmentDurationOnSelfPlusPct);
        ChillEffectOnSelf = ids.GetValueOrDefault(Stat.ChillEffectivenessOnSelfPlusPct);
        ColdAilmentEffectOnSelf = ids.GetValueOrDefault(Stat.ColdAilmentEffectOnSelfPlusPct);
        ShockedEffectOnSelf = ids.GetValueOrDefault(Stat.ShockedEffectOnSelfPlusPct);
        LightningAilmentEffectOnSelf = ids.GetValueOrDefault(Stat.LightningAilmentEffectOnSelfPlusPct);
        NonDamagingAilmentEffectOnSelf = ids.GetValueOrDefault(Stat.NonDamagingAilmentEffectPlusPctOnSelf);
        ChillPreventionMsValue = ids.GetValueOrDefault(Stat.ChillPreventionMsWhenChilled);
        FreezePreventionMsValue = ids.GetValueOrDefault(Stat.FreezePreventionMsWhenFrozen);
        ShockPreventionMsValue = ids.GetValueOrDefault(Stat.ShockPreventionMsWhenShocked);
    }

    /// <summary>Monster.ot's <c>base_critical_strike_multiplier</c> (130), the critical multiplier of every monster.
    /// Game.exe (0x141e77eef) gives every monster weapon a 500 permyriad (5.00%) base critical strike chance.</summary>
    public const int CriticalMultiplier = 130, DefaultBaseCriticalChance = 500;

    /// <summary>Monster.ot's <c>maximum_physical_damage_reduction_%</c> (75) for both flat PDR and total combined PDR
    /// with armour, and <c>base_maximum_all_resistances_%</c> (75).</summary>
    public const int MaxPhysicalReduction = 75, MaxTotalPhysicalReduction = 75, MaxResistance = 75;

    /// <summary>The highest block and spell block chance a monster can have: Monster.ot's <c>maximum_block_%</c> and
    /// <c>base_maximum_spell_block_%</c> (both 75).</summary>
    public const int MaxBlock = 75;

    /// <summary>Monster.ot innate damaging ailment penalties on hostile monsters:
    /// <c>monster_ignite_damage_+%_final</c> (-72), <c>monster_bleeding_damage_+%_final</c> (-86),
    /// <c>monster_poison_damage_+%_final</c> (-50).</summary>
    public const int InnateIgniteDamageFinalPct = -72, InnateBleedingDamageFinalPct = -86, InnatePoisonDamageFinalPct = -50;

    public const string HostileAilmentPenaltiesSource = "HostileAilmentPenalties";

    public static readonly IReadOnlyDictionary<uint, int> HostileInnateAilmentPenalties =
        new Dictionary<uint, int>
        {
            [Stat.MonsterIgniteDamagePlusPctFinal] = InnateIgniteDamageFinalPct,
            [Stat.MonsterBleedingDamagePlusPctFinal] = InnateBleedingDamageFinalPct,
            [Stat.MonsterPoisonDamagePlusPctFinal] = InnatePoisonDamageFinalPct,
        };

    public static readonly MonsterModEffects HostileInnateEffects = new(HostileInnateAilmentPenalties);

    static readonly string[] HostileInnateAppliedSources = [HostileAilmentPenaltiesSource];

    /// <summary>Applies Monster.ot's innate damaging ailment penalties (-72% ignite, -86% bleed, -50% poison) to a
    /// hostile monster's <see cref="MonsterModSet"/> once, stacking cleanly with any existing modifiers and avoiding
    /// per-spawn dictionary allocations on unmodified normal monsters.</summary>
    public static MonsterModSet WithHostileInnateAilmentPenalties(MonsterModSet set)
    {
        for (int i = 0; i < set.AppliedSources.Count; i++)
            if (string.Equals(set.AppliedSources[i], HostileAilmentPenaltiesSource, StringComparison.Ordinal))
                return set;
        var nextEffects = set.Effects.Ids.Count == 0
            ? HostileInnateEffects
            : set.Effects.Combine(HostileInnateAilmentPenalties);
        IReadOnlyList<string> nextSources = set.AppliedSources.Count == 0
            ? HostileInnateAppliedSources
            : [.. set.AppliedSources, HostileAilmentPenaltiesSource];
        return set with { Effects = nextEffects, AppliedSources = nextSources };
    }

    /// <summary>The stats by id.</summary>
    public IReadOnlyDictionary<uint, int> Ids => ids;

    /// <summary>The stats by id (the same as <see cref="Ids"/>).</summary>
    public IReadOnlyDictionary<uint, int> Stats => ids;

    public int this[uint stat] => direct is { } map
        ? (map.TryGetValue(stat, out int value) ? value : 0)
        : ids.GetValueOrDefault(stat);

    Func<uint, int>? _getDelegate;
    /// <summary>This effects' stat read as a delegate, cached per instance (ailment rules take one per hit).</summary>
    public Func<uint, int> GetDelegate => _getDelegate ??= Get;
    public int Get(uint stat) => this[stat];

    /// <summary>Moves "+X to Armour and Evasion Rating" (<c>base_physical_damage_reduction_and_evasion_rating</c>) into
    /// both base ratings, which the defence and hit code read. Removes the combined stat, so folding twice adds nothing.</summary>
    public static void FoldArmourAndEvasion(Dictionary<uint, int> stats)
    {
        if (!stats.Remove(Stat.BasePhysicalDamageReductionAndEvasionRating, out int both) || both == 0) return;
        stats[Stat.BasePhysicalDamageReductionRating] =
            ActorScale.Saturate((long)stats.GetValueOrDefault(Stat.BasePhysicalDamageReductionRating) + both);
        stats[Stat.BaseEvasionRating] = ActorScale.Saturate((long)stats.GetValueOrDefault(Stat.BaseEvasionRating) + both);
    }

    /// <summary>These effects with another set's stats added on top; absent stats stay absent.</summary>
    public MonsterModEffects Plus(MonsterModEffects other)
    {
        if (other.ids.Count == 0) return this;
        var sum = new Dictionary<uint, int>(ids);
        foreach (var (id, value) in other.ids) sum[id] = sum.GetValueOrDefault(id) + value;
        return new MonsterModEffects(sum);
    }

    /// <summary>These effects with one stat added.</summary>
    public MonsterModEffects Plus(uint stat, int value)
    {
        if (value == 0) return this;
        var sum = new Dictionary<uint, int>(ids) { [stat] = this[stat] + value };
        return new MonsterModEffects(sum);
    }

    /// <summary>Adds these stats (a map's monster life/damage) on top of the monster's own mods.</summary>
    public MonsterModEffects Combine(IReadOnlyDictionary<uint, int> extra)
    {
        if (extra.Count == 0) return this;
        var merged = new Dictionary<uint, int>(ids);
        foreach (var (id, value) in extra)
            if (value != 0) merged[id] = merged.GetValueOrDefault(id) + value;
        return new MonsterModEffects(merged);
    }

    /// <summary>Maximum life: the base for the level and variety × (1 + maximum_life_+%) × (1 +
    /// monster_life_+%_final_from_rarity) × (1 + monster_life_+%_final_from_rarity_table) × (1 +
    /// map_hidden_monster_life_+%_final, a map tier's) × (1 + the encounter's own more life,
    /// <see cref="MonsterModCatalog.EncounterLifeStat"/>) × level-conditional species life mods × the handed-over more
    /// life stats (<see cref="HandOverMore"/>).</summary>
    public int MaxLife(int baseLife) => MaxLife(baseLife, 0);

    public int MaxLife(int baseLife, int level)
    {
        double levelFactor = 1.0;
        if (level > 0)
        {
            if (level <= 40 && this[Stat.Level1To40LifePlusPctFinal] is int l40 and not 0)
                levelFactor *= Math.Max(0, 1 + l40 / 100.0);
            if (level is >= 41 and <= 57 && this[Stat.Level41To57LifePlusPctFinal] is int l57 and not 0)
                levelFactor *= Math.Max(0, 1 + l57 / 100.0);
            if (level <= 33 && this[Stat.Level33OrLowerLifePlusPctFinal] is int l33 and not 0)
                levelFactor *= Math.Max(0, 1 + l33 / 100.0);
        }
        return Math.Max(1, (int)Math.Floor(baseLife * (1 + this[Stat.MaximumLifePlusPct] / 100.0)
            * (1 + this[Stat.MonsterLifePlusPctFinalFromRarity] / 100.0) * (1 + this[MonsterModCatalog.RarityTableLifeStat] / 100.0)
            * (1 + this[MonsterModCatalog.MapHiddenLifeStat] / 100.0) * (1 + this[MonsterModCatalog.EncounterLifeStat] / 100.0)
            * levelFactor * More(_moreLife)));
    }

    /// <summary>Zero-allocation equivalent of <c>Combine(overlay).MaxLife(baseLife, level)</c>.</summary>
    public int MaxLifeWithOverlay(int baseLife, int level, IReadOnlyDictionary<uint, int>? overlay)
    {
        if (overlay is null || overlay.Count == 0) return MaxLife(baseLife, level);
        int StatVal(uint id) => this[id] + overlay.GetValueOrDefault(id);
        double levelFactor = 1.0;
        if (level > 0)
        {
            if (level <= 40 && StatVal(Stat.Level1To40LifePlusPctFinal) is int l40 and not 0)
                levelFactor *= Math.Max(0, 1 + l40 / 100.0);
            if (level is >= 41 and <= 57 && StatVal(Stat.Level41To57LifePlusPctFinal) is int l57 and not 0)
                levelFactor *= Math.Max(0, 1 + l57 / 100.0);
            if (level <= 33 && StatVal(Stat.Level33OrLowerLifePlusPctFinal) is int l33 and not 0)
                levelFactor *= Math.Max(0, 1 + l33 / 100.0);
        }
        double more = 1.0;
        var moreLife = _moreLife;
        for (int i = 0; i < moreLife.Length; i++)
        {
            int v = StatVal(moreLife[i]);
            if (v != 0) more *= Math.Max(0, 1 + v / 100.0);
        }
        return Math.Max(1, (int)Math.Floor(baseLife * (1 + StatVal(Stat.MaximumLifePlusPct) / 100.0)
            * (1 + StatVal(Stat.MonsterLifePlusPctFinalFromRarity) / 100.0) * (1 + StatVal(MonsterModCatalog.RarityTableLifeStat) / 100.0)
            * (1 + StatVal(MonsterModCatalog.MapHiddenLifeStat) / 100.0) * (1 + StatVal(MonsterModCatalog.EncounterLifeStat) / 100.0)
            * levelFactor * more));
    }

    // The more life and more damage stats modules handed over, in the order they were handed over.
    static volatile uint[] _moreLife = [], _moreDamage = [], _moreTaken = [];
    static readonly object MoreLock = new();

    /// <summary>A hand-over for modules: each stat in <paramref name="life"/> (<paramref name="damage"/>) that a monster
    /// has multiplies its <see cref="MaxLife"/> (<see cref="Hit"/>) by max(0, 1 + value / 100), a "more" modifier. The
    /// framework names none; with none handed over, or none on the monster, the factor is exactly 1. Disposing the result
    /// (the module's lifetime) takes back the stats it added.</summary>
    public static IDisposable HandOverMore(IReadOnlyCollection<uint> life, IReadOnlyCollection<uint> damage) =>
        HandOverMore(life, damage, []);

    /// <summary><see cref="HandOverMore(IReadOnlyCollection{uint}, IReadOnlyCollection{uint})"/> with the stats in
    /// <paramref name="taken"/> as a more or less factor on the damage the monster takes (<see cref="DamageTaken"/>).</summary>
    public static IDisposable HandOverMore(IReadOnlyCollection<uint> life, IReadOnlyCollection<uint> damage, IReadOnlyCollection<uint> taken)
    {
        uint[] addedLife, addedDamage, addedTaken;
        lock (MoreLock)
        {
            addedLife = [.. life.Distinct().Except(_moreLife)];
            addedDamage = [.. damage.Distinct().Except(_moreDamage)];
            addedTaken = [.. taken.Distinct().Except(_moreTaken)];
            _moreLife = [.. _moreLife, .. addedLife];
            _moreDamage = [.. _moreDamage, .. addedDamage];
            _moreTaken = [.. _moreTaken, .. addedTaken];
        }
        return new MoreHandOver(addedLife, addedDamage, addedTaken);
    }

    sealed class MoreHandOver(uint[] life, uint[] damage, uint[] taken) : IDisposable
    {
        int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            lock (MoreLock)
            {
                _moreLife = [.. _moreLife.Except(life)];
                _moreDamage = [.. _moreDamage.Except(damage)];
                _moreTaken = [.. _moreTaken.Except(taken)];
            }
        }
    }

    double More(uint[] stats)
    {
        double factor = 1.0;
        foreach (uint id in stats) factor *= Math.Max(0, 1 + this[id] / 100.0);
        return factor;
    }

    /// <summary>PoE's monster physical-to-elemental conversion more-damage multiplier: 0% up to level 20, +5% per level
    /// from 21, capped at 300% more (4.0×) at level 80+. Applies only to Fire/Cold/Lightning converted from Physical
    /// by the monster's own stats/skills (never unconverted physical, chaos, gain-as-extra, base elemental, or
    /// player-caused conversion).</summary>
    public static double PhysicalToElementalConversionFactor(int level) =>
        level <= 20 ? 1.0 : 1.0 + Math.Min(60, level - 20) * 0.05;

    /// <summary>The monster's hit before the player's defences: each base damage component raised by damage_+% (and
    /// physical_damage_+% on physical), by the rarity's monster_rarity_damage_+%_final (more) and lowered by
    /// monster_rarity_attack_cast_speed_+%_and_damage_-%_final and species fixup/level-conditional less-damage stats,
    /// rounded and at least 1 as the rarity's hit always was (Hillock at level 1: 6.6–12.3 → 7–12); then physical
    /// conversion / "gain as extra" stats add their types (with PoE's level-scaled conversion multiplier on
    /// physical converted to fire/cold/lightning), rounded.</summary>
    public DamagePacket Hit(DamagePacket baseHit) => Hit(baseHit, 0);

    public DamagePacket Hit(DamagePacket baseHit, int level) => Hit(baseHit, level, skillPhysicalToCold: 0);

    public DamagePacket Hit(DamagePacket baseHit, int level, int skillPhysicalToCold) =>
        Hit(baseHit, level, skillPhysicalToFire: 0, skillPhysicalToCold, skillPhysicalToLightning: 0);

    public DamagePacket Hit(DamagePacket baseHit, int level, int skillPhysicalToFire, int skillPhysicalToCold, int skillPhysicalToLightning,
        bool applyConversionScaling = true)
    {
        double more = (1 + this[Stat.MonsterRarityDamagePlusPctFinal] / 100.0)
            * (1 + this[MonsterModCatalog.MapHiddenDamageStat] / 100.0) * More(_moreDamage)
            * (1 - this[Stat.MonsterRarityAttackCastSpeedPlusPctAndDamageMinusPctFinal] / 100.0)
            * Math.Max(0, 1 - this[Stat.MonsterBaseTypeAttackCastSpeedPlusPctAndDamageMinusPctFinal] / 100.0)
            * (level is > 0 and <= 33 ? Math.Max(0, 1 + this[Stat.Level33OrLowerDamagePlusPctFinal] / 100.0) : 1.0);
        var scaled = DamagePacket.Empty;
        foreach (var (type, range) in baseHit.Components)
        {
            if (range.Max <= 0) continue;
            double factor = (1 + (this[Stat.DamagePlusPct] + (type == DamageType.Physical ? this[Stat.PhysicalDamagePlusPct] : 0)) / 100.0) * more;
            scaled = scaled.Add(type, new(Math.Max(1, Math.Round(range.Min * factor)), Math.Max(1, Math.Round(range.Max * factor))));
        }
        int convFire = this[Stat.BasePhysicalDamagePctToConvertToFire];
        int convCold = this[Stat.BasePhysicalDamagePctToConvertToCold];
        int convLightning = this[Stat.BasePhysicalDamagePctToConvertToLightning];
        int convChaos = this[Stat.BasePhysicalDamagePctToConvertToChaos];
        int gainFire = this[Stat.PhysicalDamagePctToAddAsFire];
        int gainCold = this[Stat.PhysicalDamagePctToAddAsCold];
        int gainLightning = this[Stat.PhysicalDamagePctToAddAsLightning];
        int gainChaos = this[Stat.PhysicalDamagePctToAddAsChaos];
        bool hasPhysToEleConv = skillPhysicalToFire > 0 || skillPhysicalToCold > 0 || skillPhysicalToLightning > 0
            || convFire > 0 || convCold > 0 || convLightning > 0;
        bool hasAnyConvOrGain = hasPhysToEleConv || convChaos > 0
            || gainFire > 0 || gainCold > 0 || gainLightning > 0 || gainChaos > 0;
        DamagePacket hit;
        if (!hasAnyConvOrGain)
        {
            hit = scaled.Round();
        }
        else
        {
            double convEleFactor = applyConversionScaling ? PhysicalToElementalConversionFactor(level) : 1.0;
            var physRange = scaled[DamageType.Physical];
            if (convEleFactor > 1.0 && hasPhysToEleConv && physRange.Max > 0)
            {
                var convertOnly = new DamageConversion()
                    .AddSkill(DamageType.Physical, DamageType.Fire, skillPhysicalToFire)
                    .AddSkill(DamageType.Physical, DamageType.Cold, skillPhysicalToCold)
                    .AddSkill(DamageType.Physical, DamageType.Lightning, skillPhysicalToLightning)
                    .Add(DamageType.Physical, DamageType.Fire, convFire)
                    .Add(DamageType.Physical, DamageType.Cold, convCold)
                    .Add(DamageType.Physical, DamageType.Lightning, convLightning)
                    .Add(DamageType.Physical, DamageType.Chaos, convChaos);
                var converted = DamagePacket.Of(DamageType.Physical, physRange.Min, physRange.Max).Convert(convertOnly);
                var combined = DamagePacket.Empty;
                foreach (var (type, range) in converted.Components)
                    combined = combined.Add(type, GameServer.Core.World.DamageTypes.IsElemental(type) ? range.Scale(convEleFactor) : range);
                foreach (var (type, range) in scaled.Components)
                    if (type != DamageType.Physical) combined = combined.Add(type, range);
                if (gainFire > 0) combined = combined.Add(DamageType.Fire, physRange.Scale(gainFire / 100.0));
                if (gainCold > 0) combined = combined.Add(DamageType.Cold, physRange.Scale(gainCold / 100.0));
                if (gainLightning > 0) combined = combined.Add(DamageType.Lightning, physRange.Scale(gainLightning / 100.0));
                if (gainChaos > 0) combined = combined.Add(DamageType.Chaos, physRange.Scale(gainChaos / 100.0));
                hit = combined.Round();
            }
            else
            {
                var conversion = new DamageConversion()
                    .AddSkill(DamageType.Physical, DamageType.Fire, skillPhysicalToFire)
                    .AddSkill(DamageType.Physical, DamageType.Cold, skillPhysicalToCold)
                    .AddSkill(DamageType.Physical, DamageType.Lightning, skillPhysicalToLightning)
                    .Add(DamageType.Physical, DamageType.Fire, convFire)
                    .Add(DamageType.Physical, DamageType.Cold, convCold)
                    .Add(DamageType.Physical, DamageType.Lightning, convLightning)
                    .Add(DamageType.Physical, DamageType.Chaos, convChaos)
                    .AddGain(DamageType.Physical, DamageType.Fire, gainFire)
                    .AddGain(DamageType.Physical, DamageType.Cold, gainCold)
                    .AddGain(DamageType.Physical, DamageType.Lightning, gainLightning)
                    .AddGain(DamageType.Physical, DamageType.Chaos, gainChaos);
                hit = scaled.Convert(conversion).Round();
            }
        }
        // Conversion drops which damage was physical before it, and damage gained during a fight needs that where the
        // hit lands, so a set that holds such a mod keeps it on the hit.
        var fromPhysical = default(GameServer.Core.World.DamageRange);
        if (this[FightGrowthStat] != 0) hit = MarkPhysicalOrigin(hit, scaled, out fromPhysical);
        int chaos = this[Stat.NonChaosDamageToAddAsChaosDamagePct];
        if (chaos <= 0) return hit;
        double minChaos = 0, maxChaos = 0;
        foreach (var (type, range) in hit.Components)
            if (type != DamageType.Chaos) { minChaos += range.Min * chaos / 100.0; maxChaos += range.Max * chaos / 100.0; }
        var gained = new GameServer.Core.World.DamageRange(minChaos, maxChaos).Round();
        var physicalGain = fromPhysical.Scale(chaos / 100.0).Round();
        return hit.Add(DamageType.Chaos, new GameServer.Core.World.DamageRange(gained.Min - physicalGain.Min,
            gained.Max - physicalGain.Max))
            .Add(DamageType.Chaos, physicalGain, physicalOrigin: true);
    }

    // Conversion and gain start from physical damage only, so what a type holds beyond its own base came from physical.
    static DamagePacket MarkPhysicalOrigin(DamagePacket hit, DamagePacket before,
        out GameServer.Core.World.DamageRange fromPhysical)
    {
        var marked = DamagePacket.Empty;
        fromPhysical = hit[DamageType.Physical];
        foreach (var (type, range) in hit.Components)
        {
            if (type == DamageType.Physical) { marked = marked.Add(type, range); continue; }
            var own = before[type].Round();
            var share = new GameServer.Core.World.DamageRange(range.Min - own.Min, range.Max - own.Max)
                .Normalized.NonNegative;
            marked = marked.Add(type, new GameServer.Core.World.DamageRange(range.Min - share.Min,
                range.Max - share.Max))
                .Add(type, share, physicalOrigin: true);
            // The caller takes this part of the non-chaos damage it gains as chaos, so the chaos share stays out.
            if (type != DamageType.Chaos) fromPhysical = fromPhysical.Add(share);
        }
        return marked;
    }

    /// <summary>Typed damage over time uses global damage modifiers; hit conversion and gain-as-extra do not apply.</summary>
    static readonly string[] s_monsterOverTimeBaseDpsInputs = ["per_second", "total_inc", "dot_multi", "rarity_more", "map_more", "rarity_minus", "extra_more"];
    static readonly string[] s_monsterAttackSecondsInputs = ["base_seconds", "total_inc", "skill_more", "rarity_speed", "base_type_speed"];
    static readonly string[] s_monsterAttackDebuffedSecondsInputs = ["seconds", "own_pct", "extra_pct"];
    static readonly string[] s_monsterMovementSpeedInputs = ["base_speed", "movement_pct"];
    static readonly string[] s_monsterMaxResistanceInputs = ["all_bonus", "elemental_bonus", "is_elemental"];
    static readonly string[] s_monsterPhysicalReductionCappedInputs = ["flat_pdr"];
    static readonly string[] s_monsterArmourFinalInputs = ["base_armour", "flat_armour", "increased_pct", "final_pct"];
    static readonly string[] s_monsterMaxEnergyShieldInputs = ["base_es", "max_life", "add_pct", "increased_pct"];
    static readonly string[] s_monsterAccuracyFinalInputs = ["base_val", "flat_accuracy", "increased_pct"];
    static readonly string[] s_monsterEvasionFinalInputs = ["base_val", "flat_evasion", "increased_pct", "additional_pct", "final_pct"];
    static readonly string[] s_monsterCriticalChancePermyriadInputs = ["base_permyriad", "increased_pct", "against_target_pct", "always_crit"];
    static readonly string[] s_monsterCritMultiplierOnPlayerInputs = ["self_reduction"];
    static readonly string[] s_monsterLifeRegenPerSecondInputs = ["max_life", "pct_per_min", "rate_pct", "flat_per_min"];
    static readonly string[] s_monsterDamageTakenBaseFactorInputs = ["base_taken", "increased_pct", "spell_less", "atlas_more", "is_spell"];
    static readonly string[] s_monsterBlockChanceInputs = ["base_block", "shield_block", "max_bonus"];
    static readonly string[] s_monsterSpellBlockChanceInputs = ["base_spell_block", "max_bonus"];
    static readonly string[] s_monsterAreaScaleFactorInputs = ["area_pct"];
    static readonly string[] s_monsterSpeciesExperienceBonusPctInputs = ["total_xp_pct", "innate_xp_pct"];
    static readonly string[] s_monsterExecutionerPctInputs = ["per_10_pct", "life", "max_life"];

    /// <summary>Increased damage a monster gains during a fight. <see cref="Hit"/> leaves it out, because a skill's hit
    /// may be built from these effects when the monster uses it or when it spawns; it is added to the increase of each
    /// share of the hit where it lands and by <see cref="OverTime"/>, so it counts once. A server-only stat.</summary>
    public static readonly uint FightDamagePlusPct = Stat.Of("monster_fight_damage_+%");

    /// <summary>Set on the effects of a monster with a mod whose stats a module grants during the fight. A server-only
    /// stat.</summary>
    internal static readonly uint FightGrowthStat = Stat.Of("monster_holds_fight_growth");

    public double OverTime(double perSecond, DamageType type, int extraIncreased = 0)
    {
        int Get(uint key) => this[key];
        // Decay and burning ground are not ailments. Check the final type, and keep
        // increased damage additive and the generic and typed DoT multipliers together.
        string name = type.ToString().ToLowerInvariant();
        if (DamageStats.ProhibitedOverTime(type, Get)) return 0;
        double totalInc = DamageStats.GlobalDamageIncrease(Get) + Get(Stat.Of(name + "_damage_+%"))
            + Get(Stat.DamageOverTimePlusPct) + extraIncreased + Get(FightDamagePlusPct)
            + (GameServer.Core.World.DamageTypes.IsElemental(type) ? Get(Stat.ElementalDamagePlusPct) : 0)
            + (type == DamageType.Fire ? Get(Stat.BurnDamagePlusPct) : 0)
            + (type == DamageType.Lightning ? 0 : Get(Stat.Of(name + "_damage_over_time_+%")));
        // Retain the server-only keys for custom modules alongside the client's stat ids.
        double dotMulti = (double)Get(Stat.DotMultiplierPlus) + Get(Stat.Of(name + "_dot_multiplier_+"))
            + Get(Stat.Of("damage_over_time_multiplier")) + Get(Stat.Of("non_ailment_" + name + "_damage_over_time_multiplier"));
        int rarityMore = this[Stat.MonsterRarityDamagePlusPctFinal];
        int mapMore = this[MonsterModCatalog.MapHiddenDamageStat];
        int rarityMinus = this[Stat.MonsterRarityAttackCastSpeedPlusPctAndDamageMinusPctFinal];
        double extraMore = More(_moreDamage)
            * Math.Max(0, 1 + Get(Stat.DeliriumAuraDamageOverTimePlusPctFinal) / 100d)
            * Math.Max(0, 1 + Get(Stat.TricksterDamageOverTimePlusPctFinal) / 100d)
            * Math.Max(0, 1 + Get(Stat.DamagePlusPctFinalPerEquippedItemFromSupporterMap) / 100d);
        double code = Math.Max(0, perSecond) * Math.Max(0, 1 + totalInc / 100d)
            * Math.Max(0, 1 + dotMulti / 100d)
            * Math.Max(0, 1 + rarityMore / 100d)
            * Math.Max(0, 1 + mapMore / 100d) * extraMore
            * Math.Max(0, 1 - rarityMinus / 100d);
        return !Quantities.HasOverrides ? code
            : Quantities.OfDouble("monster_over_time_base_dps", code, s_monsterOverTimeBaseDpsInputs,
                [perSecond, totalInc, dotMulti, rarityMore, mapMore, rarityMinus, extraMore]);
    }

    /// <summary>Converts a monster's hit after <see cref="Hit"/>, keeping which damage was physical before:
    /// <see cref="DamagePacket.Convert"/> drops it, and damage gained during a fight needs it where the hit
    /// lands. All of
    /// a monster's physical damage counts as from physical; the values are those of the plain conversion.</summary>
    public static DamagePacket ConvertHit(DamagePacket hit, DamageConversion conversion)
    {
        // Doubling only the marked shares shows how much each type holds of them.
        var doubled = hit.ScalePhysicalOrigin(2);
        var fromPhysical = DamagePacket.Empty;
        foreach (var (type, range) in hit.Components)
            fromPhysical = fromPhysical.Add(type, type == DamageType.Physical ? range
                : new(doubled[type].Min - range.Min, doubled[type].Max - range.Max));
        fromPhysical = fromPhysical.Convert(conversion);
        var marked = DamagePacket.Empty;
        foreach (var (type, range) in hit.Convert(conversion).Components)
        {
            if (type == DamageType.Physical) { marked = marked.Add(type, range); continue; }
            var share = fromPhysical[type];
            marked = marked.Add(type, new GameServer.Core.World.DamageRange(range.Min - share.Min,
                range.Max - share.Max))
                .Add(type, share, physicalOrigin: true);
        }
        return marked;
    }

    /// <summary>A hit with the "gain as extra" stats of <paramref name="extra"/> added and its damage_+% (an encounter's
    /// buffs, given after the monster's own hit was fixed at its spawn: <see cref="Hit"/>; the increase is applied on the
    /// fixed hit, not summed with the monster's own).</summary>
    public static DamagePacket AddedTo(DamagePacket hit, IReadOnlyDictionary<uint, int> extra)
    {
        var gains = new DamageConversion()
            .AddGain(DamageType.Physical, DamageType.Fire, extra.GetValueOrDefault(Stat.PhysicalDamagePctToAddAsFire))
            .AddGain(DamageType.Physical, DamageType.Cold, extra.GetValueOrDefault(Stat.PhysicalDamagePctToAddAsCold))
            .AddGain(DamageType.Physical, DamageType.Lightning, extra.GetValueOrDefault(Stat.PhysicalDamagePctToAddAsLightning))
            .AddGain(DamageType.Physical, DamageType.Chaos, extra.GetValueOrDefault(Stat.PhysicalDamagePctToAddAsChaos));
        var added = ConvertHit(hit, gains);
        if (extra.GetValueOrDefault(Stat.DamagePlusPct) is int increased and not 0) added = added.Scale(Math.Max(0, 1 + increased / 100.0));
        return added.Round();
    }

    /// <summary>The attack time: the base over (1 + attack_speed_+%) and the rarity/species more speed
    /// (monster_rarity_attack_cast_speed_+%_and_damage_-%_final and monster_base_type_attack_cast_speed_+%_and_damage_-%_final).
    /// Every attack-speed mod of the pool gives cast speed alike, so a casting monster's skill uses the same time.</summary>
    public double AttackSeconds(double baseSeconds, bool spell = false)
    {
        int totalInc = spell ? CastSpeedPct : this[Stat.AttackSpeedPlusPct] + this[Stat.AttackAndCastSpeedPlusPct];
        int raritySpeed = this[Stat.MonsterRarityAttackCastSpeedPlusPctAndDamageMinusPctFinal];
        int baseTypeSpeed = this[Stat.MonsterBaseTypeAttackCastSpeedPlusPctAndDamageMinusPctFinal];
        double code = baseSeconds
            / Math.Max(0.1, 1 + totalInc / 100.0)
            / (1 + raritySpeed / 100.0)
            / Math.Max(0.1, 1 + baseTypeSpeed / 100.0);
        return !Quantities.HasOverrides ? code
            : Quantities.OfDouble("monster_attack_seconds", code, s_monsterAttackSecondsInputs,
                [baseSeconds, totalInc, 0, raritySpeed, baseTypeSpeed]);
    }

    /// <summary>The attack time with a skill's own increased and more/less attack speed modifiers.</summary>
    public double AttackSeconds(double baseSeconds, int skillIncreasedPct, int skillMorePct)
    {
        int totalInc = this[Stat.AttackSpeedPlusPct] + this[Stat.AttackAndCastSpeedPlusPct] + skillIncreasedPct;
        int raritySpeed = this[Stat.MonsterRarityAttackCastSpeedPlusPctAndDamageMinusPctFinal];
        int baseTypeSpeed = this[Stat.MonsterBaseTypeAttackCastSpeedPlusPctAndDamageMinusPctFinal];
        double code = baseSeconds
            / Math.Max(0.1, 1 + totalInc / 100.0)
            / Math.Max(0.1, 1 + skillMorePct / 100.0)
            / (1 + raritySpeed / 100.0)
            / Math.Max(0.1, 1 + baseTypeSpeed / 100.0);
        return !Quantities.HasOverrides ? code
            : Quantities.OfDouble("monster_attack_seconds", code, s_monsterAttackSecondsInputs,
                [baseSeconds, totalInc, skillMorePct, raritySpeed, baseTypeSpeed]);
    }

    public int CastSpeedPct => this[Stat.BaseCastSpeedPlusPct] + this[Stat.CastSpeedPlusPct] + this[Stat.AttackAndCastSpeedPlusPct];

    /// <summary>The cast time with monster cast-speed mods and the skill's own base_cast_speed_+% /
    /// active_skill_cast_speed_+%_final modifiers (e.g. Flame Mother -66%, Inua Totem -33%).</summary>
    public double CastSeconds(double baseSeconds, int skillIncreasedPct = 0, int skillMorePct = 0)
    {
        int totalInc = CastSpeedPct + skillIncreasedPct;
        int raritySpeed = this[Stat.MonsterRarityAttackCastSpeedPlusPctAndDamageMinusPctFinal];
        int baseTypeSpeed = this[Stat.MonsterBaseTypeAttackCastSpeedPlusPctAndDamageMinusPctFinal];
        double code = baseSeconds
            / Math.Max(0.1, 1 + totalInc / 100.0)
            / Math.Max(0.1, 1 + skillMorePct / 100.0)
            / (1 + raritySpeed / 100.0)
            / Math.Max(0.1, 1 + baseTypeSpeed / 100.0);
        return !Quantities.HasOverrides ? code
            : Quantities.OfDouble("monster_attack_seconds", code, s_monsterAttackSecondsInputs,
                [baseSeconds, totalInc, skillMorePct, raritySpeed, baseTypeSpeed]);
    }

    /// <summary>An attack time of <see cref="AttackSeconds"/> with <paramref name="extraPct"/> more increased attack speed (a
    /// debuff on the monster, additive with its own attack_speed_+%).</summary>
    public double AttackSeconds(double seconds, int extraPct)
    {
        int ownPct = this[Stat.AttackSpeedPlusPct];
        double code = extraPct == 0 ? seconds
            : seconds * Math.Max(0.1, 1 + ownPct / 100.0) / Math.Max(0.1, 1 + (ownPct + extraPct) / 100.0);
        return !Quantities.HasOverrides ? code
            : Quantities.OfDouble("monster_attack_debuffed_seconds", code, s_monsterAttackDebuffedSecondsInputs,
                [seconds, ownPct, extraPct]);
    }

    /// <summary>The walk's movement_velocity_+% (base_movement_velocity_+% summed), sent to the client so both walk
    /// the monster at its base × (1 + value / 100) (0x141e827a0).</summary>
    public int MovementPct => this[Stat.BaseMovementVelocityPlusPct];

    /// <summary>Base <c>movement_velocity_cap</c> from <c>Metadata/Monsters/Monster.ot</c> (Raise Spectre adds -53 -> 75).</summary>
    public const int BaseMonsterMovementVelocityCap = 128;

    /// <summary>Resolved movement velocity cap (0 when uncapped): positive values act as explicit caps, while negative
    /// deltas (such as Raise Spectre's -53) offset <see cref="BaseMonsterMovementVelocityCap"/>.</summary>
    public int MovementVelocityCap => this[Stat.MovementVelocityCap] switch
    {
        > 0 and var cap => cap,
        < 0 and var delta => Math.Max(1, BaseMonsterMovementVelocityCap + delta),
        _ => 0,
    };

    public double UncappedMovementSpeed(double baseSpeed)
    {
        int movePct = this[Stat.MovementSpeedIsPctOfBase] is > 0 and var fixedPct ? fixedPct - 100 : MovementPct;
        double code = Math.Max(1, baseSpeed * (100 + movePct) / 100.0);
        return !Quantities.HasOverrides ? code
            : Quantities.OfDouble("monster_movement_speed", code, s_monsterMovementSpeedInputs, [baseSpeed, movePct]);
    }

    public double MovementSpeed(double baseSpeed)
    {
        double code = UncappedMovementSpeed(baseSpeed);
        return MovementVelocityCap is > 0 and var cap ? Math.Min(code, cap) : code;
    }

    /// <summary>The resistance to one damage type the mods give (before the cap; physical has none here).</summary>
    public bool PreventsPenetration(DamageType type) => type switch
    {
        DamageType.Fire => this[Stat.FireResistanceCannotBePenetrated] != 0,
        DamageType.Cold => this[Stat.ColdResistanceCannotBePenetrated] != 0,
        DamageType.Lightning => this[Stat.LightningResistanceCannotBePenetrated] != 0,
        _ => false,
    };

    public int Resistance(DamageType type) => type switch
    {
        DamageType.Fire => _resistFire,
        DamageType.Cold => _resistCold,
        DamageType.Lightning => _resistLightning,
        DamageType.Chaos => _resistChaos,
        _ => 0,
    };

    /// <summary>Whether the monster is immune to this damage type (O(1) 5-bit mask cached at construction).</summary>
    public bool IsImmuneTo(DamageType type) =>
        _immunityMask != 0 && (uint)type < 5 && (_immunityMask & (1 << (int)type)) != 0;

    public int MaximumResistance(DamageType type) => MaximumResistance(type, 0);

    public int MaximumResistance(DamageType type, long additional)
    {
        int allBonus = _maxResAllBonus;
        bool isElemental = type is DamageType.Fire or DamageType.Cold or DamageType.Lightning;
        int eleBonus = isElemental ? _maxResEleBonus : 0;
        allBonus = (int)Math.Clamp(allBonus + additional, int.MinValue, int.MaxValue);
        int code = (int)Math.Clamp(MaxResistance + (long)allBonus + eleBonus, 0, 90);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(Quantities.OfDouble("monster_max_resistance", code, s_monsterMaxResistanceInputs,
                [allBonus, eleBonus, isElemental ? 1 : 0]), 0, 90);
    }

    /// <summary>Physical damage reduction (Carapaced, the god-touched mods), capped at Monster.ot's 75%.</summary>
    public int PhysicalReduction
    {
        get
        {
            int flatPdr = _physicalReductionFlat;
            int code = Math.Clamp(flatPdr, 0, MaxPhysicalReduction);
            return !Quantities.HasOverrides ? code
                : (int)Math.Clamp(Quantities.OfDouble("monster_physical_reduction_capped", code, s_monsterPhysicalReductionCappedInputs,
                    [flatPdr]), 0, MaxPhysicalReduction);
        }
    }

    /// <summary>Final armour rating from the variety's base armour plus flat/increased armour mods.</summary>
    public int Armour(int baseArmour) => Armour(baseArmour, 0, 0);

    public int Armour(int baseArmour, long additionalFlat, long additionalIncreased)
    {
        int flatArmour = ActorScale.Saturate(additionalFlat + _armourFlat);
        int incPct = ActorScale.Saturate(additionalIncreased + _armourInc);
        int finalPct = _armourFinal;
        int code = (int)Math.Clamp(Math.Round(((long)Math.Max(0, baseArmour) + flatArmour)
            * Math.Max(0, 1 + incPct / 100.0) * Math.Max(0, 1 + finalPct / 100.0)), 0, int.MaxValue);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(Quantities.OfDouble("monster_armour_final", code, s_monsterArmourFinalInputs,
                [baseArmour, flatArmour, incPct, finalPct]), 0, int.MaxValue);
    }

    /// <summary>Maximum life left after <c>maximum_life_%_to_convert_to_maximum_energy_shield</c> (the rogue exile
    /// Baracus Phraxisanct), at least 1. <see cref="MaxEnergyShield"/> takes the converted part from the life before.
    /// </summary>
    public uint LifeAfterConversion(uint life)
    {
        int convertPct = Math.Min(100, this[Stat.MaximumLifePctToConvertToMaximumEnergyShield]);
        return convertPct <= 0 ? life : (uint)Math.Max(1, life * (long)(100 - convertPct) / 100);
    }

    /// <summary>Maximum energy shield from base ES (MonsterTypes.EnergyShield × 40% of base life) plus
    /// <c>maximum_life_%_to_add_as_maximum_energy_shield</c> (Resplendent, of Discipline, of Arcane Energy) scaled by
    /// <c>maximum_energy_shield_+%</c>.</summary>
    public uint MaxEnergyShield(int baseEnergyShield, uint maxLife) => MaxEnergyShield(baseEnergyShield, maxLife, 0);

    /// <summary>As above, with <paramref name="convertPct"/> of <paramref name="maxLife"/> converted on top.</summary>
    public uint MaxEnergyShield(int baseEnergyShield, uint maxLife, int convertPct)
    {
        int addPct = Math.Max(0, this[Stat.MaximumLifePctToAddAsMaximumEnergyShield]) + Math.Clamp(convertPct, 0, 100);
        int incPct = this[Stat.MaximumEnergyShieldPlusPct];
        double addedFromLife = maxLife * Math.Max(0, addPct) / 100.0;
        double total = (Math.Max(0, baseEnergyShield) + addedFromLife) * Math.Max(0, 1 + incPct / 100.0);
        uint code = (uint)Math.Clamp(Math.Floor(total), 0, int.MaxValue);
        return !Quantities.HasOverrides ? code
            : (uint)Math.Clamp(Quantities.OfDouble("monster_max_energy_shield", code, s_monsterMaxEnergyShieldInputs,
                [baseEnergyShield, maxLife, addPct, incPct]), 0, int.MaxValue);
    }

    public int Accuracy(int baseAccuracy)
    {
        int flat = this[Stat.AccuracyRating];
        int incPct = this[Stat.AccuracyRatingPlusPct];
        int code = (int)Math.Clamp(Math.Round(((long)Math.Max(0, baseAccuracy) + flat)
            * Math.Max(0, 1 + incPct / 100.0)), 0, int.MaxValue);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(Quantities.OfDouble("monster_accuracy_final", code, s_monsterAccuracyFinalInputs,
                [baseAccuracy, flat, incPct]), int.MinValue, int.MaxValue);
    }

    public int Evasion(int baseEvasion) => Evasion(baseEvasion, 0);

    public int Evasion(int baseEvasion, int additionalIncreasedPct)
    {
        int flat = _evasionFlat;
        int incPct = _evasionInc;
        int finalPct = _evasionFinal;
        int code = (int)Math.Clamp(Math.Round(((long)baseEvasion + flat)
            * Math.Max(0, 1 + ((long)incPct + additionalIncreasedPct) / 100.0)
            * Math.Max(0, 1 + finalPct / 100.0)), 0, int.MaxValue);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(Quantities.OfDouble("monster_evasion_final", code, s_monsterEvasionFinalInputs,
                [baseEvasion, flat, incPct, additionalIncreasedPct, finalPct]), int.MinValue, int.MaxValue);
    }

    /// <summary>The chance its hit is a critical strike, permyriad: always_crit, else none (no base chance supplied).</summary>
    public int CriticalChance => this[Stat.AlwaysCrit] > 0 ? 10_000 : 0;

    /// <summary>The chance its hit is a critical strike, permyriad, given a base critical strike chance (e.g. 500 = 5% for
    /// monster attacks, or GrantedEffectStatSetsPerLevel.SpellCritChance for spells), scaled by critical_strike_chance_+%.</summary>
    public int CriticalChanceWith(int basePermyriad) => CriticalChanceWith(basePermyriad, 0);

    /// <summary>Also applies the target's increased critical chance to the attacker's other increases.</summary>
    public int CriticalChanceWith(int basePermyriad, int increasedAgainstTarget)
    {
        int alwaysCrit = this[Stat.AlwaysCrit];
        int incPct = this[Stat.CriticalStrikeChancePlusPct];
        int uniqueFinal = this[Stat.UniqueCriticalStrikeChancePlusPctFinal];
        long scaled = basePermyriad <= 0 ? 0 : basePermyriad * Math.Max(0L, 100L + incPct + increasedAgainstTarget) / 100;
        if (uniqueFinal != 0 && scaled > 0)
            scaled = scaled * Math.Max(0L, 100L + uniqueFinal) / 100;
        int code = alwaysCrit > 0 ? 10_000 : (int)Math.Clamp(scaled, 0, 10_000);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(Quantities.OfDouble("monster_critical_chance_permyriad", code, s_monsterCriticalChancePermyriadInputs,
                [basePermyriad, incPct, increasedAgainstTarget, alwaysCrit > 0 ? 1 : 0]), 0, 10_000);
    }

    /// <summary>A monster's critical multiplier on the player: Monster.ot's 130%, less the player's
    /// base_self_critical_strike_multiplier_-% (the panel's extra_damage_taken_from_crit_+%), at least 100%.</summary>
    public static int CriticalMultiplierOnPlayer(int selfCriticalReduction)
    {
        int code = Math.Max(100, CriticalMultiplier - selfCriticalReduction);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(Quantities.OfDouble("monster_crit_multiplier_on_player", code, s_monsterCritMultiplierOnPlayerInputs,
                [selfCriticalReduction]), 0, int.MaxValue);
    }

    /// <summary>Flat and percentage life regeneration per second, scaled by the regeneration rate modifier.</summary>
    public double LifeRegenPerSecond(uint maxLife) =>
        LifeRegenPerSecond(maxLife, this[Stat.LifeRegenerationRatePerMinutePct], this[Stat.LifeRegenerationRatePlusPct],
            this[Stat.BaseLifeRegenerationRatePerMinute]);

    public static double LifeRegenPerSecond(uint maxLife, long pctPerMin, long ratePct) =>
        LifeRegenPerSecond(maxLife, pctPerMin, ratePct, 0);

    public static double LifeRegenPerSecond(uint maxLife, long pctPerMin, long ratePct, long flatPerMin)
    {
        double code = (flatPerMin / 60d + maxLife * pctPerMin / 6000d) * Math.Max(0, 1 + ratePct / 100.0);
        return !Quantities.HasOverrides ? code
            : Quantities.OfDouble("monster_life_regen_per_second", code, s_monsterLifeRegenPerSecondInputs,
                [maxLife, pctPerMin, ratePct, flatPerMin]);
    }

    /// <summary>The factor on damage the monster takes: base_damage_taken_+% with <paramref name="increasedPct"/> (its
    /// shock, Glacial Wave's chill and the player's debuffs on it, which add to it) added (increased/reduced), and for
    /// spells the rare mod's rare_monster_mod_spell_damage_taken_+%_final (less), and the handed-over more or less damage
    /// taken stats (<see cref="HandOverMore(IReadOnlyCollection{uint}, IReadOnlyCollection{uint}, IReadOnlyCollection{uint})"/>).</summary>
    public double DamageTaken(bool spell, double increasedPct = 0)
    {
        int baseTaken = _baseDamageTaken;
        int spellLess = _spellTakenLess;
        int atlasMore = _atlasTakenMore;
        double baseFactor = Math.Max(0, 1 + (baseTaken + increasedPct) / 100.0)
            * (spell ? _spellTakenFactor : 1) * _atlasTakenFactor;
        if (Quantities.HasOverrides)
            baseFactor = Quantities.OfDouble("monster_damage_taken_base_factor", baseFactor, s_monsterDamageTakenBaseFactorInputs,
                [baseTaken, increasedPct, spellLess, atlasMore, spell ? 1 : 0]);
        return baseFactor * (_moreTaken.Length == 0 ? 1 : More(_moreTaken)) * _bodyguardTakenFactor;
    }

    /// <summary>The chance to block an attack (monster_base_block_%), capped at Monster.ot's maximum_block_%.</summary>
    public int BlockChance
    {
        get
        {
            int baseBlock = _blockBase;
            int shieldBlock = _blockShield;
            int maxBonus = _blockMax;
            int code = (int)Math.Clamp((long)baseBlock + shieldBlock, 0, Math.Clamp(MaxBlock + (long)maxBonus, 0, 100));
            return !Quantities.HasOverrides ? code
                : (int)Math.Clamp(Quantities.OfDouble("monster_block_chance", code, s_monsterBlockChanceInputs,
                    [baseBlock, shieldBlock, maxBonus]), 0, 100);
        }
    }

    /// <summary>The chance to block a spell (base_spell_block_%), capped at Monster.ot's base_maximum_spell_block_%.</summary>
    public int SpellBlockChance
    {
        get
        {
            int baseSpellBlock = _spellBlockBase;
            int maxBonus = _spellBlockMax;
            int code = (int)Math.Clamp((long)baseSpellBlock, 0, Math.Clamp(MaxBlock + (long)maxBonus, 0, 100));
            return !Quantities.HasOverrides ? code
                : (int)Math.Clamp(Quantities.OfDouble("monster_spell_block_chance", code, s_monsterSpellBlockChanceInputs,
                    [baseSpellBlock, maxBonus]), 0, 100);
        }
    }

    /// <summary>Additional projectiles from species or rolled mods (number_of_additional_projectiles).</summary>
    public int AdditionalProjectiles => Math.Max(0, this[Stat.NumberOfAdditionalProjectiles]);

    /// <summary>Radius scale factor from base_skill_area_of_effect_+% (of Giants +80% → √1.8 ≈ 1.34× radius).</summary>
    public double AreaScaleFactor
    {
        get
        {
            int pct = this[Stat.BaseSkillAreaOfEffectPlusPct];
            double code = pct != 0 ? Math.Sqrt(Math.Max(0.1, 1 + pct / 100.0)) : 1.0;
            return !Quantities.HasOverrides ? code
                : Quantities.OfDouble("monster_area_scale_factor", code, s_monsterAreaScaleFactorInputs, [pct]);
        }
    }

    /// <summary>Extra monster_slain_experience_+% from species/boss mods (e.g. MonsterActBossAct1 +250%), excluding the
    /// rarity's innate XP mod (Magic 250, Rare 750, Unique 450) so Progression.RarityMultiplier never double-counts.</summary>
    public int SpeciesExperienceBonusPct(MonsterRarity rarity)
    {
        int totalXp = this[Stat.MonsterSlainExperiencePlusPct];
        int innate = this[Stat.MonsterLifePlusPctFinalFromRarity] > 0
            ? rarity switch { MonsterRarity.Magic => 250, MonsterRarity.Rare => 750, MonsterRarity.Unique => 450, _ => 0 }
            : 0;
        int code = Math.Max(0, totalXp - innate);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(Quantities.OfDouble("monster_species_experience_bonus_pct", code, s_monsterSpeciesExperienceBonusPctInputs,
                [totalXp, innate]), 0, int.MaxValue);
    }

    public bool CannotBeStunned => _cannotBeStunned;

    /// <summary>"Takes no extra damage from critical strikes": a critical hit on it deals its normal damage.</summary>
    public bool NoExtraCriticalDamage => _noExtraCriticalDamage;

    /// <summary><c>never_take_critical_strike</c>: hits against this monster can never be critical strikes.</summary>
    public bool CannotBeCrit => _cannotBeCrit;

    /// <summary>The increased damage a hit gets for the target's missing life: hit_damage_+%_per_10%_missing_enemy_life
    /// per whole 10% of the target's life it misses.</summary>
    public int ExecutionerPct(uint life, uint maxLife)
    {
        int per10 = this[Stat.HitDamagePlusPctPer10PctMissingEnemyLife];
        int code = maxLife == 0 ? 0 : per10 * (int)((maxLife - Math.Min(life, maxLife)) * 10 / maxLife);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(Quantities.OfDouble("monster_executioner_pct", code, s_monsterExecutionerPctInputs,
                [per10, life, maxLife]), int.MinValue, int.MaxValue);
    }

    /// <summary>base_actor_scale_+%: the model's size, sent as actor_scale_+%.</summary>
    public int ActorScalePct => this[Stat.BaseActorScalePlusPct];
}

/// <summary>
/// Monster mods from Mods.dat (Agents/docs/protocol/14-monster-packs.md §5). An affix can roll on a magic or rare
/// monster when its row has the monster Domain (3), GenerationType 1 (prefix) or 2 (suffix), Level at most the
/// monster's level and a spawn weight above 0 for the monster's tags (<see cref="TagsOf"/>: its MonsterVarieties
/// TagsKeys, "default", its rarity's tag and "not_part_of_pack" when it is alone); a ModFamily is taken once. Only
/// mods the server can honour roll by default (<see cref="SupportOf"/>; <c>Game_MONSTER_MODS=all</c> rolls the whole
/// pool for tests). Counts: <see cref="AffixCount"/>. A rare monster is named from Words.dat lists 3 (monster prefix)
/// and 4 (monster suffix) by the same tag weights.
/// </summary>
public sealed class MonsterModCatalog
{
    readonly ModCatalog mods;
    readonly string folder;
    readonly Lock _tablesLock = new();

    readonly record struct CompiledWord(uint Key, int List, (ushort TagId, int Weight)[] SpawnWeights);
    sealed record CachedMonsterNames(uint[] PrefixKeys, long[] PrefixCum, uint[] SuffixKeys, long[] SuffixCum);
    sealed record MonsterModTables(
        long ModRevision,
        ModCatalog.Mod[] DomainAffixesSupported,
        ModCatalog.Mod[] DomainAffixesAll,
        ModCatalog.Mod[][] InnateByRarity,
        System.Collections.Concurrent.ConcurrentDictionary<(int VarietyRow, MonsterRarity Rarity, bool Alone,
            int Level, bool Unsupported, string? SpawnTag), (ModCatalog.Mod Mod, int Weight)[]> Pools,
        System.Collections.Concurrent.ConcurrentDictionary<(int VarietyRow, MonsterRarity Rarity, bool Alone), ModTagBits> VarietyTagBits,
        System.Collections.Concurrent.ConcurrentDictionary<ModTagBits, CachedMonsterNames> RareNames);

    MonsterModTables? _tables;
    readonly CompiledWord[] _compiledWords;

    public MonsterModCatalog(ModCatalog mods, string folder = "data")
    {
        this.mods = mods;
        this.folder = folder;
        _varietyTags = LoadVarietyTags(folder);
        _words = LoadWords(folder);
        _compiledWords = CompileWords(_words);
        _lifeTables = LoadLifeTables(folder);
        _rarity = LoadRarity(folder);
    }

    static CompiledWord[] CompileWords(List<ItemRolls.Word> words)
    {
        var result = new CompiledWord[words.Count];
        for (int i = 0; i < words.Count; i++)
        {
            var w = words[i];
            var sw = new (ushort, int)[w.SpawnWeights.Count];
            for (int j = 0; j < sw.Length; j++)
                sw[j] = (ModTagRegistry.Id(w.SpawnWeights[j].Tag), w.SpawnWeights[j].Weight);
            result[i] = new(w.Key, w.List, sw);
        }
        return result;
    }

    /// <summary>Eagerly builds the Domain-3 affix and innate-mod tables (called at startup after configuring
    /// <see cref="AdditionalSupportedMods"/> so the first monster roll pays zero table-build latency).</summary>
    public void WarmUp() => _ = CurrentTables();

    MonsterModTables CurrentTables()
    {
        long rev = mods.Revision;
        var current = Volatile.Read(ref _tables);
        if (current is not null && current.ModRevision == rev) return current;
        lock (_tablesLock)
        {
            rev = mods.Revision;
            current = _tables;
            if (current is not null && current.ModRevision == rev) return current;
            var allMods = mods.All;
            var allDomain = new List<ModCatalog.Mod>(256);
            var supported = new List<ModCatalog.Mod>(128);
            for (int i = 0; i < allMods.Count; i++)
            {
                var m = allMods[i];
                if (m.Domain != Domain || m.GenerationType is not (Prefix or Suffix)) continue;
                allDomain.Add(m);
                if (PoolSupport(m) != Support.None) supported.Add(m);
            }
            var innate = new ModCatalog.Mod[4][];
            innate[0] = [];
            innate[1] = LoadInnate("MonsterMagic");
            innate[2] = LoadInnate("MonsterRare");
            innate[3] = LoadInnate("MonsterUnique");
            var built = new MonsterModTables(rev, [.. supported], [.. allDomain], innate, new(), new(), new());
            Volatile.Write(ref _tables, built);
            return built;
        }
    }

    ModCatalog.Mod[] LoadInnate(string prefix)
    {
        var list = new List<ModCatalog.Mod>(12);
        for (int i = 1; mods.ById($"{prefix}{i}") is { } m; i++) list.Add(m);
        return [.. list];
    }

    static readonly ushort TagIdDefault = ModTagRegistry.Id("default");
    static readonly ushort TagIdMagic = ModTagRegistry.Id("magic");
    static readonly ushort TagIdRare = ModTagRegistry.Id("rare");
    static readonly ushort TagIdAlone = ModTagRegistry.Id("not_part_of_pack");

    ModTagBits TagBitsOf(MonsterModTables tables, int varietyRow, MonsterRarity rarity, bool alone) =>
        tables.VarietyTagBits.GetOrAdd((varietyRow, rarity, alone), key =>
        {
            var baseSet = _varietyTags.GetValueOrDefault(key.VarietyRow);
            var bits = baseSet is { Count: > 0 } ? ModTagRegistry.Build(baseSet) : ModTagBits.Empty;
            Span<ushort> extra = stackalloc ushort[3];
            int n = 0;
            ushort max = TagIdDefault;
            extra[n++] = TagIdDefault;
            if (key.Rarity == MonsterRarity.Magic) { extra[n++] = TagIdMagic; if (TagIdMagic > max) max = TagIdMagic; }
            else if (key.Rarity == MonsterRarity.Rare) { extra[n++] = TagIdRare; if (TagIdRare > max) max = TagIdRare; }
            if (key.Alone) { extra[n++] = TagIdAlone; if (TagIdAlone > max) max = TagIdAlone; }
            return bits.WithIds(extra[..n], max);
        });

    public const int Domain = 3, Prefix = 1, Suffix = 2;
    public const int MonsterPrefixWords = 3, MonsterSuffixWords = 4;
    /// <summary>The stat the rarity's level table (MagicMonsterLifeScalingPerLevel, RareMonsterLifeScalingPerLevel)
    /// gives: Stats.dat row 9877. No Mods.dat row carries it; the server applies it.</summary>
    public const uint RarityTableLifeStat = Stat.MonsterLifePlusPctFinalFromRarityTable;
    /// <summary>An encounter's own more life by level, from a table no stat names (RogueExileLifeScalingPerLevel): the
    /// server's key, not a Stats.dat row, so it is never sent; the client sees the final maximum_life.</summary>
    public static readonly uint EncounterLifeStat = Stat.Of("server_encounter_monster_life_+%_final");
    /// <summary>A map tier's more life and damage for its monsters (the area stats' tier block, MapAreaStats).</summary>
    public const uint MapHiddenLifeStat = Stat.MapHiddenMonsterLifePlusPctFinal, MapHiddenDamageStat = Stat.MapHiddenMonsterDamagePlusPctFinal;
    /// <summary>The area level from which rare monsters have the maps' mod counts (the first map level).</summary>
    public const int MapLevel = 68;

    /// <summary>How well the server honours a mod: every stat acts (Full), its main stats act and the rest is listed in
    /// the docs (Partial), or it needs a system the server does not have (None).</summary>
    public enum Support { None, Partial, Full }

    /// <summary>Stats the server applies (MonsterModEffects).</summary>
    public static readonly IReadOnlySet<uint> Modelled = new HashSet<uint>
    {
        Stat.MaximumLifePlusPct, Stat.DamagePlusPct, Stat.PhysicalDamagePlusPct,
        Stat.PhysicalDamagePctToAddAsFire, Stat.PhysicalDamagePctToAddAsCold, Stat.PhysicalDamagePctToAddAsLightning,
        Stat.PhysicalDamagePctToAddAsChaos,
        Stat.BasePhysicalDamagePctToConvertToFire, Stat.BasePhysicalDamagePctToConvertToCold,
        Stat.BasePhysicalDamagePctToConvertToLightning, Stat.BasePhysicalDamagePctToConvertToChaos,
        Stat.DamagePlusPctWhenOnLowLife, Stat.AttackSpeedPlusPctWhenOnLowLife, Stat.CastSpeedPlusPctWhenOnLowLife,
        Stat.MovementVelocityPlusPctWhenOnLowLife, Stat.MonsterEnragesOnLowLifeText,
        Stat.DealChaosDamagePerSecondFor10SecondsOnHit,
        Stat.NonChaosDamageToAddAsChaosDamagePct, Stat.AttackSpeedPlusPct, Stat.BaseCastSpeedPlusPct, Stat.BaseMovementVelocityPlusPct,
        Stat.BaseFireDamageResistancePct, Stat.BaseColdDamageResistancePct, Stat.BaseLightningDamageResistancePct,
        Stat.BaseChaosDamageResistancePct, Stat.BaseResistAllElementsPct, Stat.ResistAllPct,
        Stat.FireResistanceCannotBePenetrated, Stat.ColdResistanceCannotBePenetrated, Stat.LightningResistanceCannotBePenetrated,
        Stat.PhysicalImmunity, Stat.BaseFireImmunity, Stat.BaseColdImmunity, Stat.BaseLightningImmunity, Stat.ChaosImmunity,
        Stat.BaseAvoidIgnitePct, Stat.NeverTakeCriticalStrike,
        Stat.ApplyXRandomCursesOnHit, Stat.ApplyPetrificationForXSecondsOnHit,
        Stat.RemovePctOfCurrentManaOnHit, Stat.RemovePctOfCurrentEnergyShieldOnHit,
        Stat.AttacksImpaleOnHitPctChance, Stat.ImpaleOnHitPctChance, Stat.ImpaleDebuffEffectPlusPct,
        Stat.CriticalStrikeChanceAgainstEnemiesOnFullLifePlusPct,
        Stat.IgniteDurationPlusPct, Stat.FreezeDurationPlusPct, Stat.ShockEffectPlusPct,
        Stat.MonsterAllDroppedItemsAreCorruptedPct, Stat.DroppedItemsAreFullyLinked,
        Stat.BaseAdditionalPhysicalDamageReductionPct,
        Stat.HitsIgnoreEnemyMonsterPhysicalDamageReductionPctChance,
        Stat.EvasionRatingPlusPct, Stat.AccuracyRatingPlusPct, Stat.AlwaysCrit,
        Stat.BaseSpellSuppressionChancePct,
        Stat.LifeRegenerationRatePerMinutePct, Stat.RareMonsterModSpellDamageTakenPlusPctFinal, Stat.BaseDamageTakenPlusPct,
        Stat.MonsterBaseBlockPct, Stat.BaseCannotBeStunned, Stat.HitDamagePlusPctPer10PctMissingEnemyLife,
        Stat.SelfTakeNoExtraDamageFromCriticalStrikes, Stat.AvoidImpalePct, Stat.AvoidPoisonPct, Stat.AvoidBleedPct,
        Stat.AvoidAllElementalStatusPct, Stat.CannotBeTaunted, Stat.CannotHaveLifeLeechedFrom,
        Stat.CannotHaveManaLeechedFrom, Stat.GlobalAlwaysHit, Stat.MonsterGrantsNoFlaskCharges,
        Stat.GlobalBleedOnHit, Stat.BleedingDamagePlusPct, Stat.BaseBleedDurationPlusPct, Stat.MonsterBleedingDamagePlusPctFinal,
        Stat.GlobalPoisonOnHit, Stat.BasePoisonDamagePlusPct, Stat.BasePoisonDurationPlusPct, Stat.MonsterPoisonDamagePlusPctFinal,
        Stat.MonsterIgniteDamagePlusPctFinal,
        Stat.BleedOnHitWithAttacksPct, Stat.BaseAttacksPoison, Stat.ChanceToPoisonOnHitWithAttacksPct,
        Stat.BaseChanceToPoisonOnHitPct, Stat.AllDamageCanPoison,
        Stat.CannotHaveEnergyShieldLeechedFrom, Stat.BaseSelfIgniteDurationMinusPct,
        Stat.ChillEffectivenessOnSelfPlusPct, Stat.BaseSelfFreezeDurationMinusPct,
        Stat.ShockedEffectOnSelfPlusPct, Stat.ActionSpeedCannotBeReducedBelowBase, Stat.MovementSpeedCannotBeReducedBelowBase,
        Stat.ReflectNonDamagingAilmentsPctChance, Stat.MonsterChanceToNotFleePct, Stat.ImmuneToCullingStrike,
        Stat.GlobalChanceToBlindOnHitPct, Stat.BlindEffectPlusPct, Stat.CriticalStrikeChancePlusPct,
        Stat.MaximumLifePctToAddAsMaximumEnergyShield, Stat.EnergyShieldDelayMinusPct,
        Stat.MaximumEnergyShieldPlusPct, Stat.EnergyShieldRechargeRatePlusPct,
        Stat.NumberOfAdditionalProjectiles, Stat.BaseSkillAreaOfEffectPlusPct,
        Stat.ChanceToCrushOnHitPct, Stat.MaimBleedingEnemiesOnHitPct, Stat.MaimOnHitPctWithAtLeast3StacksOfCorruptedBlood,
        Stat.FireExposureOnHitMagnitude, Stat.ColdExposureOnHitMagnitude, Stat.LightningExposureOnHitMagnitude,
        Stat.BaseChanceToFreezePct, Stat.AlwaysIgnite, Stat.AlwaysShock, Stat.AlwaysStun,
        Stat.BaseStunThresholdReductionPlusPct, Stat.BaseStunDurationPlusPct,
        Stat.LifeLeechFromAnyDamagePermyriad,
        Stat.GainEnduranceChargePerSecondIfHaveBeenHitRecently, Stat.AddFrenzyChargeOnSkillHitPct,
        Stat.GainXPowerChargesOnCastingASpell, Stat.AddPowerChargeOnSkillHitPct,
        Stat.CannotBeDamagedByThingsOutsideRadius, Stat.ActionSpeedMinusPct,
        Stat.DebuffTimePassedPlusPct, Stat.BaseCooldownSpeedPlusPct,
        Stat.PhysicalDamageReductionRatingPlusPct, Stat.BasePhysicalDamageReductionRating,
        Stat.BaseSpellBlockPct,
        Stat.RemoveChargesOnHitPct,
        Stat.AttackAndCastSpeedPlusPct,
        Stat.PhysicalDamagePctToAddAsRandomElement, Stat.KeystoneElementalEquilibrium,
        Stat.NumberOfChains, Stat.ProjectileChainFromTerrainChancePct,
        Stat.ProjectileDamagePlusPctMaxAsDistanceTravelledIncreases,
        Stat.CyclingDamageResistancePct, Stat.BaseActorScalePlusPct,
        Stat.SelfWitherDurationPlusPct, Stat.Hexproof, Stat.ReflectHexesChancePct,
        Stat.LifeLeechSpeedPlusPct, Stat.IgniteDamagePlusPct,
        Stat.ActorScalePlusPctGrantedToPackMembersOnDeath, Stat.MaximumLifePlusPctGrantedToPackMembersOnDeath,
        MapHiddenLifeStat, MapHiddenDamageStat,
    };

    /// <summary>Stats that only stop something the server does not do to monsters yet: currently empty because
    /// curses (<see cref="Stat.Hexproof"/>, <see cref="Stat.ReflectHexesChancePct"/>) and wither
    /// (<see cref="Stat.SelfWitherDurationPlusPct"/>) are now modelled in Curses and HitDebuffs.</summary>
    public static readonly IReadOnlySet<uint> Vacuous = new HashSet<uint>();

    /// <summary>Monster-buff aura mods whose buffs apply to the carrier and nearby allies/players (MonsterAuras.cs).</summary>
    static readonly HashSet<string> SupportedAuraMods =
    [
        "MonsterModSpeedAura", "MonsterModPhysicalDamageAura", "MonsterModAccuracyAndCritAura",
        "MonsterModEnergyShieldAura",
        "MonsterModHinderAura", "MonsterModTemporalAura",
        "MonsterModPreventRecoveryAura", "MonsterModRemoveFlaskChargeAura",
    ];

    /// <summary>Daemon/buff-backed monster mods whose mechanics are modelled on monsters and/or stolen by Headhunter
    /// (MonsterAuras.cs, MonsterCharges.cs, UniqueBeltsFeature.cs).</summary>
    static readonly HashSet<string> SupportedSpecialMods =
    [
        "MonsterModHinderAura", "MonsterModHealingAura", "MonsterModManaSiphonAura",
        "MonsterModConsecratedGround", "MonsterModGainCharges", "MonsterModFrenzied",
        "MonsterModSoulEater", "MonsterModShroudWalker", "MonsterModBerserker",
        "MonsterModPreventRecoveryAura", "MonsterModRemoveFlaskChargeAura", "MonsterModChilledGroundTrail",
        "MonsterModMagmaBarrier", "MonsterModEnergyShieldStunNova", "MonsterModBenevolentGuardian",
        "MonsterModLightningMirage", "MonsterModInfernoBolt", "MonsterModSnowBolt",
        "MonsterModExplodingCrystals", "MonsterModGraspingVines", "MonsterModCorruptedBlood",
        "MonsterModLunarisTouched", "MonsterModSolarisTouched", "MonsterModArakaaliTouched",
        "MonsterModBrineKingTouched", "MonsterModTukohamaTouched", "MonsterModAbberathTouched",
        "MonsterModShakariTouched", "MonsterModInnocenceTouched", "MonsterModKitavaTouched",
        "MonsterModBurningGroundOnDeath", "MonsterModBurningGroundOnDeathSanctum", "MonsterModBurningGroundTrail",
        "MonsterModChilledGroundOnDeath", "MonsterModShockedGroundOnDeath", "MonsterModShockedGroundTrail",
        "MonsterModApplyRandomMark",
        "MonsterModStrongerMinions",
        "MonsterModFlameBeacon", "MonsterModFrostBeacon", "MonsterModLightningBeacon",
        "MonsterModFleeing",
        "MonsterModToxicVolatiles",
    ];

    /// <summary>Whether a monster mod can be honoured (the pool's filter, and the PR's table). A mod with a buff, a
    /// granted skill, a monster on death or no stats needs a system the server lacks unless listed in
    /// <see cref="SupportedAuraMods"/> or <see cref="SupportedSpecialMods"/>. Stats the server applies (or that only stop
    /// what it never does) make it Full; with others besides, Partial; none of its stats, None.</summary>
    public static Support SupportOf(ModCatalog.Mod m)
    {
        if (SupportedSpecialMods.Contains(m.Id)) return Support.Full;
        if (m.GrantedEffects > 0 || m.MonsterOnDeath.Length > 0) return Support.None;
        if (m.Stats.Count == 0) return Support.None;
        bool aura = m.BuffTemplate is not null;
        if (aura && !SupportedAuraMods.Contains(m.Id)) return Support.None;
        int modelled = m.Stats.Count(s => Modelled.Contains(s.Id)), vacuous = m.Stats.Count(s => Vacuous.Contains(s.Id));
        if (modelled + vacuous == m.Stats.Count) return Support.Full;
        return modelled > 0 ? Support.Partial : Support.None;
    }

    /// <summary>Whether unsupported mods roll too (<c>Game_MONSTER_MODS=all</c>): for checking how the client shows them.</summary>
    public bool RollUnsupported { get; init; } = Environment.GetEnvironmentVariable("Game_MONSTER_MODS") == "all";

    private readonly Dictionary<int, IReadOnlySet<string>> _varietyTags;
    private readonly List<ItemRolls.Word> _words;
    private readonly (int[] Magic, int[] Rare) _lifeTables;
    private readonly (int MaxPrefix, int MaxSuffix)[] _rarity;

    /// <summary>Special affixes implemented by the module that built this pool.</summary>
    public IReadOnlySet<string>? AdditionalSupportedMods { get; init; }

    Support PoolSupport(ModCatalog.Mod mod) => AdditionalSupportedMods?.Contains(mod.Id) == true
        ? Support.Full : SupportOf(mod);

    public ModCatalog Mods => mods;

    public bool HasVarietyTag(int row, string tag) => _varietyTags.GetValueOrDefault(row)?.Contains(tag) == true;

    /// <summary>The monster's tags for spawn weights: its MonsterVarieties TagsKeys, "default", "magic" / "rare" for
    /// its rarity (the client adds the same tag, 0x142205d50) and "not_part_of_pack" for a monster on its own.</summary>
    public IReadOnlySet<string> TagsOf(MonsterCatalog.Variety variety, MonsterRarity rarity, bool alone)
    {
        var tags = new HashSet<string>(_varietyTags.GetValueOrDefault(variety.Row) ?? new HashSet<string>()) { "default" };
        if (rarity == MonsterRarity.Magic) tags.Add("magic");
        if (rarity == MonsterRarity.Rare) tags.Add("rare");
        if (alone) tags.Add("not_part_of_pack");
        return tags;
    }

    /// <summary>The affixes that can roll on a monster with these tags at this level, with their weights.</summary>
    public IReadOnlyList<(ModCatalog.Mod Mod, int Weight)> Pool(IReadOnlySet<string> tags, int level, bool unsupported = false) =>
        Pool(CurrentTables(), ModTagRegistry.Build(tags), level, unsupported);

    (ModCatalog.Mod Mod, int Weight)[] Pool(MonsterModTables tables, in ModTagBits tags, int level, bool unsupported)
    {
        var source = unsupported ? tables.DomainAffixesAll : tables.DomainAffixesSupported;
        var result = new List<(ModCatalog.Mod, int)>(source.Length);
        for (int i = 0; i < source.Length; i++)
        {
            var m = source[i];
            if (m.Level > level) continue;
            int w = m.WeightFor(in tags);
            if (w > 0) result.Add((m, w));
        }
        return [.. result];
    }

    // spawnTag: a tag the spawn adds, which the variety's own row may lack (essence_monster, abyss_monster, an area's
    // delve_monster); Mods.SpawnWeight_Tags weighs some affixes 0 for it.
    (ModCatalog.Mod Mod, int Weight)[] CachedPool(MonsterModTables tables, MonsterCatalog.Variety variety,
        MonsterRarity rarity, bool alone, int level, bool unsupported, string? spawnTag = null) =>
        tables.Pools.GetOrAdd((variety.Row, rarity, alone, level, unsupported, spawnTag), key =>
        {
            var tagBits = TagBitsOf(tables, key.VarietyRow, key.Rarity, key.Alone);
            if (key.SpawnTag is { } tag)
            {
                ushort id = ModTagRegistry.Id(tag);
                tagBits = tagBits.WithIds([id], id);
            }
            return Pool(tables, in tagBits, key.Level, key.Unsupported);
        });

    /// <summary>
    /// How many affixes a monster rolls; the client's data has no count (Rarity.dat's 1–2 / 4–6 are the items'). Magic:
    /// one (poewiki "Rarity": "given one monster modifier"). Rare: two to four (poewiki "Rarity": "given two to four
    /// monster modifiers"; the 3.20 FAQ balances around 2 to 4). The 3.19.0 patch notes gave campaign rares one or two,
    /// but 3.20 replaced that mod system, so the current page wins; the campaign keeps fewer (the notes' intent): below area
    /// level 68 2 at 75%, 3 at 25%; from 68 2 at 40%, 3 at 40%, 4 at 20%. These percentages are invented. Other
    /// rarities roll none.
    /// </summary>
    public static int AffixCount(MonsterRarity rarity, int level, Random rng) => rarity switch
    {
        MonsterRarity.Magic => 1,
        MonsterRarity.Rare when level < MapLevel => rng.Next(100) < 75 ? 2 : 3,
        MonsterRarity.Rare => rng.Next(100) switch { < 40 => 2, < 80 => 3, _ => 4 },
        _ => 0,
    };

    /// <summary>The rarity's own mods (Mods.dat MonsterMagic1–11, MonsterRare1–12, MonsterUnique1–10), which every
    /// monster of the rarity has: its life, damage, speed, rewards. Empty for normal monsters and without Mods.dat.</summary>
    public IReadOnlyList<ModCatalog.Mod> Innate(MonsterRarity rarity)
    {
        uint idx = (uint)rarity;
        var table = CurrentTables().InnateByRarity;
        return idx < (uint)table.Length ? table[idx] : [];
    }

    /// <summary>The rarity table's extra life at a level (MagicMonsterLifeScalingPerLevel / RareMonsterLifeScalingPerLevel
    /// "Life": magic +50% at level 1 to +75%, rare +33% to +100%), the server's monster_life_+%_final_from_rarity_table.</summary>
    public int RarityTableLifePct(MonsterRarity rarity, int level)
    {
        var table = rarity switch { MonsterRarity.Magic => _lifeTables.Magic, MonsterRarity.Rare => _lifeTables.Rare, _ => [] };
        return table.Length == 0 ? 0 : table[Math.Clamp(level, 1, table.Length) - 1];
    }

    /// <summary>
    /// Rolls <paramref name="count"/> distinct-family affixes from the rare monster affix pool for
    /// <paramref name="variety"/> at <paramref name="level"/>, without adding rare innate scaling or a rare name.
    /// Used for effects like Farrul's Will ("Raised Beast Spectres have 3 random Modifiers each Area").
    /// </summary>
    public IReadOnlyList<ItemMod> RollAffixes(MonsterCatalog.Variety variety, int level, int count, Random rng)
    {
        if (count <= 0) return [];
        var tables = CurrentTables();
        var (maxPrefix, maxSuffix) = MaxAffixes(MonsterRarity.Rare);
        int cap = Math.Min(count, Math.Max(1, maxPrefix + maxSuffix));
        int prefixCap = Math.Max(maxPrefix, cap);
        int suffixCap = Math.Max(maxSuffix, cap);
        // The carriers here are on the players' side, where of Fleeing's flight never starts.
        var pool = Array.FindAll(CachedPool(tables, variety, MonsterRarity.Rare, alone: false, level, RollUnsupported),
            c => c.Mod.Id != "MonsterModFleeing");
        var chosen = new List<ModCatalog.Mod>(cap);
        DrawAffixesCore(chosen, pool, prefixCap, suffixCap, cap, rng, existing: null);
        return RollSortedExplicit(chosen, rng);
    }

    /// <summary>
    /// A monster's mods: its rarity's own (as hidden mods: nothing to show, the client applies none of them itself)
    /// and, for magic and rare monsters, <paramref name="count"/> (default <see cref="AffixCount"/>) affixes drawn by
    /// weight from the pool, each family once, at most Rarity.dat's MaxPrefix / MaxSuffix of each kind (magic 1 / 1,
    /// rare 3 / 3), prefixes first; a rare monster also gets a name. <paramref name="forced"/> mods come first and are
    /// not checked (the /mob_mods command).
    /// </summary>
    public MonsterModSet Roll(MonsterCatalog.Variety variety, int level, MonsterRarity rarity, Random rng, bool alone = false,
        int? count = null, IReadOnlyList<ModCatalog.Mod>? forced = null) =>
        Roll(variety, level, rarity, rng, alone, count, forced, spawnTag: null);

    /// <summary><see cref="Roll(MonsterCatalog.Variety, int, MonsterRarity, Random, bool, int?,
    /// IReadOnlyList{ModCatalog.Mod}?)"/>
    /// for a spawn that adds <paramref name="spawnTag"/> to the monster's tags (essence_monster, abyss_monster,
    /// delve_monster).</summary>
    public MonsterModSet Roll(MonsterCatalog.Variety variety, int level, MonsterRarity rarity, Random rng, bool alone,
        int? count, IReadOnlyList<ModCatalog.Mod>? forced, string? spawnTag)
    {
        var tables = CurrentTables();
        var innateMods = (uint)rarity < (uint)tables.InnateByRarity.Length ? tables.InnateByRarity[(int)rarity] : [];
        List<ModCatalog.Mod>? chosen = forced is { Count: > 0 } ? new List<ModCatalog.Mod>(forced) : null;
        if (rarity is MonsterRarity.Magic or MonsterRarity.Rare)
        {
            int target = count ?? AffixCount(rarity, level, rng);
            if (target > 0)
            {
                chosen ??= new List<ModCatalog.Mod>(target);
                var (maxPrefix, maxSuffix) = MaxAffixes(rarity);
                var pool = CachedPool(tables, variety, rarity, alone, level, RollUnsupported, spawnTag);
                DrawAffixesCore(chosen, pool, maxPrefix, maxSuffix, target, rng, existing: null);
            }
        }
        int affixCount = chosen?.Count ?? 0;
        var all = new ItemMod[innateMods.Length + affixCount];
        for (int i = 0; i < innateMods.Length; i++)
            all[i] = innateMods[i].Roll(ModSection.Hidden, rng);
        if (affixCount > 0)
        {
            // Prefixes first (stable partition preserving draw order within each side, matching OrderBy).
            int pos = innateMods.Length;
            for (int i = 0; i < affixCount; i++)
                if (chosen![i].GenerationType != Suffix) all[pos++] = chosen[i].Roll(ModSection.Explicit, rng);
            for (int i = 0; i < affixCount; i++)
                if (chosen![i].GenerationType == Suffix) all[pos++] = chosen[i].Roll(ModSection.Explicit, rng);
        }
        IReadOnlyList<uint> name = rarity == MonsterRarity.Rare
            ? RareNameCached(tables, TagBitsOf(tables, variety.Row, rarity, alone), rng)
            : [];
        return Create(all, name, rarity, level);
    }

    static ItemMod[] RollSortedExplicit(List<ModCatalog.Mod> chosen, Random rng)
    {
        if (chosen.Count == 0) return [];
        var result = new ItemMod[chosen.Count];
        int pos = 0;
        for (int i = 0; i < chosen.Count; i++)
            if (chosen[i].GenerationType != Suffix) result[pos++] = chosen[i].Roll(ModSection.Explicit, rng);
        for (int i = 0; i < chosen.Count; i++)
            if (chosen[i].GenerationType == Suffix) result[pos++] = chosen[i].Roll(ModSection.Explicit, rng);
        return result;
    }

    static void DrawAffixesCore(List<ModCatalog.Mod> chosen, (ModCatalog.Mod Mod, int Weight)[] pool,
        int maxPrefix, int maxSuffix, int count, Random rng, ModCatalog.Mod[]? existing)
    {
        int prefixCount = 0, suffixCount = 0;
        for (int i = 0; i < chosen.Count; i++)
        {
            if (chosen[i].GenerationType == Prefix) prefixCount++;
            else if (chosen[i].GenerationType == Suffix) suffixCount++;
        }
        while (chosen.Count < count)
        {
            long total = 0;
            for (int i = 0; i < pool.Length; i++)
            {
                var mod = pool[i].Mod;
                if (!FitsAffix(mod, chosen, existing, prefixCount, suffixCount, maxPrefix, maxSuffix)) continue;
                total += pool[i].Weight;
            }
            if (total <= 0) break;
            long pick = rng.NextInt64(total);
            ModCatalog.Mod? picked = null;
            for (int i = 0; i < pool.Length; i++)
            {
                var mod = pool[i].Mod;
                if (!FitsAffix(mod, chosen, existing, prefixCount, suffixCount, maxPrefix, maxSuffix)) continue;
                int w = pool[i].Weight;
                picked = mod;
                if (pick < w) break;
                pick -= w;
            }
            if (picked is null) break;
            chosen.Add(picked);
            if (picked.GenerationType == Prefix) prefixCount++;
            else if (picked.GenerationType == Suffix) suffixCount++;
        }
    }

    static bool FitsAffix(ModCatalog.Mod candidate, List<ModCatalog.Mod> chosen, ModCatalog.Mod[]? existing,
        int prefixCount, int suffixCount, int maxPrefix, int maxSuffix)
    {
        if (candidate.GenerationType == Prefix ? prefixCount >= maxPrefix : suffixCount >= maxSuffix) return false;
        for (int i = 0; i < chosen.Count; i++)
            if (Conflicts(chosen[i], candidate)) return false;
        if (existing is not null)
            for (int i = 0; i < existing.Length; i++)
                if (Conflicts(existing[i], candidate)) return false;
        return true;
    }

    static bool Conflicts(ModCatalog.Mod first, ModCatalog.Mod second)
    {
        if (first.Hash == second.Hash) return true;
        var fa = first.Families;
        var fb = second.Families;
        for (int i = 0; i < fa.Count; i++)
        {
            int fam = fa[i];
            for (int j = 0; j < fb.Count; j++)
                if (fam == fb[j]) return true;
        }
        return false;
    }

    public MonsterModSet AddRareAffixes(MonsterModSet set, MonsterCatalog.Variety variety, int level, int count,
        Random rng, bool alone) => AddRareAffixes(set, variety, level, count, rng, alone, spawnTag: null);

    public MonsterModSet AddRareAffixes(MonsterModSet set, MonsterCatalog.Variety variety, int level, int count,
        Random rng, bool alone, string? spawnTag)
    {
        if (count <= 0) return set;
        var tables = CurrentTables();
        var existingList = new List<ModCatalog.Mod>(set.Mods.Count);
        for (int i = 0; i < set.Mods.Count; i++)
            if (mods.ByHash(set.Mods[i].Hash) is { } found) existingList.Add(found);
        var existing = existingList.Count == 0 ? null : existingList.ToArray();
        var pool = CachedPool(tables, variety, MonsterRarity.Rare, alone, level, RollUnsupported, spawnTag);
        var (maxPrefix, maxSuffix) = MaxAffixes(MonsterRarity.Rare);
        var chosen = new List<ModCatalog.Mod>(count);
        DrawAffixesCore(chosen, pool, maxPrefix, maxSuffix, count, rng, existing);
        var affixes = RollSortedExplicit(chosen, rng);
        return set with
        {
            Mods = [.. set.Mods, .. affixes],
            Effects = set.Effects.Plus(Create(affixes, [], MonsterRarity.Normal, level).Effects),
        };
    }

    /// <summary>
    /// The mods a magic monster of an area pack gets: the ones the magic monsters of its name already have in this
    /// instance (<paramref name="shared"/>, "all monsters in an instance that are the same or very similar will have the
    /// same magic monster modifier", 3.19.0), unless one of those affixes could not roll on it (a weight of 0 for its
    /// tags, or above its level: The Coast's small Savage Crabs can be Blurred, the large one cannot); then the ones of
    /// its name and tags, rolled once. Call under a lock on <paramref name="shared"/>.
    /// </summary>
    public MonsterModSet SharedMagic(IDictionary<string, MonsterModSet> shared, MonsterCatalog.Variety variety,
        int level, Random rng) =>
        SharedMagic(shared, variety, level, rng, spawnTag: null);

    /// <summary><see cref="SharedMagic"/> for a spawn that adds <paramref name="spawnTag"/>: the shared sets are keyed
    /// per tag, so a set rolled without the tag is never handed to a tagged monster of the same name, and the fits
    /// check weighs the tag's own zero-weight affixes out.</summary>
    public MonsterModSet SharedMagic(IDictionary<string, MonsterModSet> shared, MonsterCatalog.Variety variety,
        int level,
        Random rng, string? spawnTag)
    {
        var tables = CurrentTables();
        var tagBits = TagBitsOf(tables, variety.Row, MonsterRarity.Magic, alone: false);
        if (spawnTag is { } tag)
        {
            ushort id = ModTagRegistry.Id(tag);
            tagBits = tagBits.WithIds([id], id);
        }
        bool Fits(MonsterModSet candidate)
        {
            var list = candidate.Mods;
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].Section != ModSection.Explicit) continue;
                if (mods.ByHash(list[i].Hash) is not { } m || m.Level > level || m.WeightFor(in tagBits) <= 0)
                    return false;
            }
            return true;
        }
        string nameKey = spawnTag is null ? variety.Name : $"{variety.Name}|{spawnTag}";
        if (shared.TryGetValue(nameKey, out var set) && Fits(set)) return set;
        var tags = TagsOf(variety, MonsterRarity.Magic, alone: false).ToList();
        if (spawnTag is { } spawn) tags.Add(spawn);
        string key = nameKey + "|" + string.Join(",", tags.Order(StringComparer.Ordinal));
        if (!shared.TryGetValue(key, out set))
            shared[key] = set = Roll(variety, level, MonsterRarity.Magic, rng, alone: false,
                count: null, forced: null, spawnTag);
        shared.TryAdd(nameKey, set);
        return set;
    }

    // The mods modules handed over (HandOverHeld).
    static volatile string[] _held = [];
    static readonly object HeldLock = new();

    /// <summary>A hand-over for modules: <see cref="Create"/> puts none of the stats of the mod
    /// <paramref name="id"/> on
    /// a monster, because the module grants them itself during the fight. Disposing the result takes it back.</summary>
    public static IDisposable HandOverHeld(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        lock (HeldLock)
        {
            _held = [.. _held, id];
        }
        return new HeldHandOver(id);
    }

    sealed class HeldHandOver(string id) : IDisposable
    {
        int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            lock (HeldLock)
            {
                int at = Array.IndexOf(_held, id);
                if (at >= 0) _held = [.. _held[..at], .. _held[(at + 1)..]];
            }
        }
    }

    /// <summary>A set from known mods (a kept monster, a test): its effects from the mods' values, plus the rarity
    /// table's life. Without the rarity's own mods (no Mods.dat) the life and damage of the rarity still apply
    /// (MonsterCatalog.RarityLifePct / RarityAttack).</summary>
    public MonsterModSet Create(IReadOnlyList<ItemMod> list, IReadOnlyList<uint> nameWords, MonsterRarity rarity,
        int level) =>
        Build(list, nameWords, rarity, level, grantHeld: false);

    /// <summary><see cref="Create"/> with the handed-over mods' stats in full, for an actor that keeps a slain
    /// monster's
    /// mods (a Dominating Blow sentinel): its damage and action times are read from these effects alone.</summary>
    public MonsterModSet CreateWithHeld(IReadOnlyList<ItemMod> list, IReadOnlyList<uint> nameWords,
        MonsterRarity rarity,
        int level) => Build(list, nameWords, rarity, level, grantHeld: true);

    MonsterModSet Build(IReadOnlyList<ItemMod> list, IReadOnlyList<uint> nameWords, MonsterRarity rarity, int level,
        bool grantHeld)
    {
        var stats = new Dictionary<uint, int>();
        void Add(uint stat, int value) => stats[stat] = stats.GetValueOrDefault(stat) + value;
        foreach (var m in list)
            if (mods.ByHash(m.Hash) is { } mod)
            {
                if (!grantHeld && Array.IndexOf(_held, mod.Id) >= 0)
                {
                    stats[MonsterModEffects.FightGrowthStat] = 1;
                    continue;
                }
                bool temporal = mod.Id == "MonsterModTemporalAura";
                for (int i = 0; i < mod.Stats.Count && i < m.Values.Count; i++)
                {
                    uint id = mod.Stats[i].Id;
                    // MonsterModTemporalAura's action-speed/debuff/cooldown stats belong to its enemy player debuff
                    // aura (MonsterAuras.cs), never to the carrier itself; only its proximity shield applies to self.
                    if (temporal && id != Stat.CannotBeDamagedByThingsOutsideRadius) continue;
                    Add(id, m.Values[i]);
                }
            }
        if (rarity != MonsterRarity.Normal && !stats.ContainsKey(Stat.MonsterLifePlusPctFinalFromRarity))
        {
            Add(Stat.MonsterLifePlusPctFinalFromRarity, MonsterCatalog.RarityLifePct(rarity));
            var (more, faster, xp) = rarity switch
            {
                MonsterRarity.Magic => (30, 20, 250),
                MonsterRarity.Rare => (50, 33, 750),
                MonsterRarity.Unique => (70, 33, 450),
                _ => (0, 0, 0),
            };
            Add(Stat.MonsterRarityDamagePlusPctFinal, more);
            Add(Stat.MonsterRarityAttackCastSpeedPlusPctAndDamageMinusPctFinal, faster);
            if (!stats.ContainsKey(Stat.MonsterSlainExperiencePlusPct))
                Add(Stat.MonsterSlainExperiencePlusPct, xp);
        }
        if (RarityTableLifePct(rarity, level) is int table and > 0) Add(RarityTableLifeStat, table);
        return new MonsterModSet(list, nameWords, new MonsterModEffects(stats));
    }

    /// <summary>The fixed Mods.dat rows referenced by a MonsterVarieties row, rolled once when the monster spawns.</summary>
    public IReadOnlyList<ItemMod> Species(IReadOnlyList<int> rows, Random rng) =>
        [.. rows.Select(row => mods.Row(row)).OfType<ModCatalog.Mod>().Select(m => m.Roll(ModSection.Explicit, rng))];

    /// <summary>Sums the stat effects of a monster's passive species Mods.dat rows (excluding stance-only mods whose
    /// effects apply only while in a specific animation stance), rolled with <paramref name="rng"/>.</summary>
    public MonsterModEffects SpeciesEffects(IReadOnlyList<int> rows, Random rng)
    {
        if (rows.Count == 0) return MonsterModEffects.None;
        Dictionary<uint, int>? stats = null;
        for (int r = 0; r < rows.Count; r++)
        {
            if (mods.Row(rows[r]) is not { } mod) continue;
            if (mod.Stats.Count == 0 || mod.Id == "Nothing" || mod.Id.StartsWith("Stance", StringComparison.Ordinal)) continue;
            var rolled = mod.Roll(ModSection.Hidden, rng);
            stats ??= [];
            for (int i = 0; i < mod.Stats.Count && i < rolled.Values.Count; i++)
            {
                int val = rolled.Values[i];
                if (val == 0) continue;
                uint id = mod.Stats[i].Id;
                stats[id] = stats.GetValueOrDefault(id) + val;
            }
        }
        return stats is null ? MonsterModEffects.None : new MonsterModEffects(stats);
    }

    (int MaxPrefix, int MaxSuffix) MaxAffixes(MonsterRarity rarity)
    {
        var rows = _rarity;
        int i = (int)rarity;
        if (i < rows.Length && rows[i].MaxPrefix + rows[i].MaxSuffix > 0) return rows[i];
        return rarity == MonsterRarity.Magic ? (1, 1) : (3, 3);
    }

    /// <summary>A rare monster's name: a Words.dat MONSTER_PREFIX and a MONSTER_SUFFIX word by the monster's tags (the
    /// suffixes are lower case and join the prefix: "Ash" + "bite"); empty when a list has no word for the tags.</summary>
    public IReadOnlyList<uint> RareName(IReadOnlySet<string> tags, Random rng) =>
        RareNameCached(CurrentTables(), ModTagRegistry.Build(tags), rng);

    IReadOnlyList<uint> RareNameCached(MonsterModTables tables, ModTagBits tagBits, Random rng)
    {
        var cached = tables.RareNames.GetOrAdd(tagBits, BuildRareNames);
        if (cached.PrefixKeys.Length == 0 || cached.SuffixKeys.Length == 0) return [];
        return [DrawCached(cached.PrefixKeys, cached.PrefixCum, rng), DrawCached(cached.SuffixKeys, cached.SuffixCum, rng)];
    }

    CachedMonsterNames BuildRareNames(ModTagBits tagBits)
    {
        var pKeys = new List<uint>();
        var pCum = new List<long>();
        var sKeys = new List<uint>();
        var sCum = new List<long>();
        long pSum = 0, sSum = 0;
        var words = _compiledWords;
        for (int i = 0; i < words.Length; i++)
        {
            var w = words[i];
            int weight = 0;
            var sw = w.SpawnWeights;
            for (int j = 0; j < sw.Length; j++)
            {
                if (tagBits.Contains(sw[j].TagId)) { weight = sw[j].Weight; break; }
            }
            if (weight <= 0) continue;
            if (w.List == MonsterPrefixWords) { pSum += weight; pKeys.Add(w.Key); pCum.Add(pSum); }
            else if (w.List == MonsterSuffixWords) { sSum += weight; sKeys.Add(w.Key); sCum.Add(sSum); }
        }
        return new([.. pKeys], [.. pCum], [.. sKeys], [.. sCum]);
    }

    static uint DrawCached(uint[] keys, long[] cum, Random rng)
    {
        long pick = rng.NextInt64(cum[^1]);
        int lo = 0, hi = cum.Length - 1;
        while (lo < hi)
        {
            int mid = (lo + hi) >>> 1;
            if (pick < cum[mid]) hi = mid;
            else lo = mid + 1;
        }
        return keys[lo];
    }

    /// <summary>"Ashbite" from the keys (logs, /mob_mods).</summary>
    public string NameOf(IReadOnlyList<uint> keys) => string.Concat(keys.Select(k => _words.FirstOrDefault(w => w.Key == k)?.Text ?? $"[{k:x8}]"));

    /// <summary>"Quick (MonsterModAttackCastMovementSpeed)" per affix, for logs and /mob_mods.</summary>
    public string Describe(MonsterModSet set) => string.Join(", ", set.Affixes.Select(a => mods.ByHash(a.Hash) is { } m
        ? $"{m.Name.Trim()} ({m.Id}{(PoolSupport(m) == Support.None ? ", no effect" : "")})" : $"0x{a.Hash:x4}"));

    static List<string> LoadTagNames(string folder)
    {
        if (!ClientTables.Has("Tags")) return [];
        return [.. ClientTables.Table("Tags").Select(r => r.Text("Id") ?? "")];
    }

    static Dictionary<int, IReadOnlySet<string>> LoadVarietyTags(string folder)
    {
        var result = new Dictionary<int, IReadOnlySet<string>>();
        if (!ClientTables.Has("MonsterVarieties")) return result;
        var tags = LoadTagNames(folder);
        var d = ClientTables.Table("MonsterVarieties");
        int row = 0;
        foreach (var r in d)
            result[row++] = r.Ints("TagsKeys")
                .Where(k => k >= 0 && k < tags.Count).Select(k => tags[k]).ToHashSet();
        return result;
    }

    static List<ItemRolls.Word> LoadWords(string folder)
    {
        if (!ClientTables.Has("Words")) return [];
        var tags = LoadTagNames(folder);
        return [.. ClientTables.Table("Words")
            .Where(r => r.Int("Wordlist") is MonsterPrefixWords or MonsterSuffixWords)
            .Select(r => new ItemRolls.Word(r.UInt("HASH32"), r.Text("Text") ?? "",
                r.Int("Wordlist"),
                [.. r.Ints("SpawnWeight_Tags").Zip(r.Ints("SpawnWeight_Values"),
                    (k, v) => (k < tags.Count ? tags[k] : "", v))]))];
    }

    static (int[], int[]) LoadLifeTables(string folder)
    {
        int[] Table(string name)
        {
            if (!ClientTables.Has(name)) return [];
            return [.. ClientTables.Table(name).OrderBy(r => r.Int("Level")).Select(r => r.Int("Life"))];
        }
        return (Table("MagicMonsterLifeScalingPerLevel"), Table("RareMonsterLifeScalingPerLevel"));
    }

    static (int, int)[] LoadRarity(string folder)
    {
        if (!ClientTables.Has("Rarity")) return [];
        return [.. ClientTables.Table("Rarity").Select(r => (r.Int("MaxPrefix"), r.Int("MaxSuffix")))];
    }
}
