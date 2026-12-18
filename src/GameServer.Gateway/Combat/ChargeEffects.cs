/// <summary>
/// What the charges a character holds do to its stats (issue #237). The server works these out and sends final values:
/// the client derives none of them (11-skills.md §4).
/// <list type="bullet">
/// <item>Every character has the per-charge bonuses of Metadata/Characters/Character.ot (<see cref="Inherent"/>): 4%
/// increased attack and cast speed and 4% more damage per Frenzy Charge, 4% physical and 4% elemental damage reduction
/// per Endurance Charge, 50% increased critical strike chance per Power Charge. Path of Building's CalcSetup reads the
/// same constants.</item>
/// <item>Each "per charge" stat of passives, items and gems (Character.ot's included) becomes, × the charges held, the
/// stat the server already calculates with (<see cref="PerCharge"/>): the pools (<c>attack_speed_+%</c>,
/// <c>critical_strike_chance_+%</c>, resistances, armour, evasion, block, suppression, movement speed …), the hit
/// damage (increased damage, added damage, gain as extra chaos), regeneration, area, projectile speed, or a panel
/// sum.</item>
/// <item>The "more damage" and damage reduction ones have no plain stat to become: <see cref="DamageMore"/> scales hits
/// and burning, <see cref="Reduction"/> mitigates hits taken.</item>
/// </list>
/// The rows of the Charges tab read the per-charge stats themselves, and <c>current_*_charges</c> /
/// <c>virtual_maximum_*_charges</c> (<see cref="Display"/>). Under a "gain … instead of" flag
/// (<see cref="Charges.ConversionFlag"/>) a type's charges are Brutal, Affliction or Absorption Charges: the
/// standard effects stop, the special per-charge stats (<see cref="Rule.Special"/>) and <see cref="DamageMore"/>'s
/// ailment multiplier take the count, and the special rows show it.
/// </summary>
using System.Runtime.CompilerServices;

public static class ChargeEffects
{
    /// <summary>Metadata/Characters/Character.ot's per-charge stats (the Brine Charge ones belong to another charge
    /// type: <c>PanelStatDefaults</c>). They are the base forms the panel rows sum and <see cref="PerCharge"/> reads.</summary>
    public static readonly IReadOnlyList<(uint Stat, int Value)> Inherent =
    [
        (Stat.BaseAttackSpeedPlusPctPerFrenzyCharge, 4),
        (Stat.BaseCastSpeedPlusPctPerFrenzyCharge, 4),
        (Stat.ObjectInherentDamagePlusPctFinalPerFrenzyCharge, 4),
        (Stat.PhysicalDamageReductionPctPerEnduranceCharge, 4),
        (Stat.ElementalDamageReductionPctPerEnduranceCharge, 4),
        (Stat.CriticalStrikeChancePlusPctPerPowerCharge, 50),
    ];

    public static double NonDamagingAilmentEffect(Func<uint, int> get) =>
        Math.Max(0, 1 + (long)get(Stat.NonDamagingAilmentEffectPlusPctFinalPerAfflictionCharge)
            * get(Stat.CurrentAfflictionCharges) / 100d);

    /// <summary>One per-charge stat: × the charges of <paramref name="Type"/> held (null: all three types together), it
    /// adds to each of <paramref name="Targets"/>. <paramref name="Cap"/> limits the total ("up to 50%").
    /// <paramref name="Special"/>: a stat per the type's special charge (Brutal, Affliction, Absorption), which counts
    /// the type's charges only while they are converted (<see cref="Charges.ConversionFlag"/>). <paramref name="PerMaximum"/>:
    /// × the type's maximum instead of the charges held ("per maximum Power Charge").</summary>
    public sealed record Rule(uint Stat, ChargeType? Type, uint[] Targets, int? Cap = null, bool Special = false,
        bool PerMaximum = false)
    {
        public double Scale { get; init; } = 1;
    }

    // The physical one goes into the passives' base form, which the virtual total and the hits read; the elemental one has
    // no base form.
    const uint PhysicalReduction = Stat.BaseAdditionalPhysicalDamageReductionPct;
    const uint AdditionalPhysicalReduction = Stat.AdditionalPhysicalDamageReductionPct;
    const uint AdditionalElementalReduction = Stat.AdditionalElementalDamageReductionPct;

    static Rule E(uint stat, params uint[] targets) => new(stat, ChargeType.Endurance, targets);
    static Rule F(uint stat, params uint[] targets) => new(stat, ChargeType.Frenzy, targets);
    static Rule P(uint stat, params uint[] targets) => new(stat, ChargeType.Power, targets);

    /// <summary>
    /// The per-charge stats the server applies, and the stats they add to. "Adds X to Y damage per charge" without "to
    /// attacks/spells" is global added damage: it adds to both (Path of Building maps it without a skill flag).
    /// Added damage has a minimum and a maximum stat, each its own rule. Targets the server does not calculate with
    /// (wand-only or attack-only damage, mana cost, buff duration) are left out and listed in 11-skills.md §15.
    /// </summary>
    public static readonly IReadOnlyList<Rule> PerCharge =
    [
        // Endurance
        E(Stat.PhysicalDamageReductionPctPerEnduranceCharge, PhysicalReduction),
        E(Stat.ElementalDamageReductionPctPerEnduranceCharge, AdditionalElementalReduction),
        E(Stat.ResistAllElementsPctPerEnduranceCharge, Stat.BaseResistAllElementsPct),
        E(Stat.ChaosDamageResistancePctPerEnduranceCharge, Stat.BaseChaosDamageResistancePct),
        E(Stat.LifeRegenerationRatePerMinutePctPerEnduranceCharge, Stat.LifeRegenerationRatePerMinutePct),
        E(Stat.LifeRegenPerMinutePerEnduranceCharge, Stat.BaseLifeRegenerationRatePerMinute),
        E(Stat.MeleeDamagePlusPctPerEnduranceCharge, Stat.MeleeDamagePlusPct),
        E(Stat.PhysicalDamagePerEnduranceChargePlusPct, Stat.PhysicalDamagePlusPct),
        E(Stat.DamagePlusPctPerEnduranceCharge, Stat.DamagePlusPct),
        E(Stat.AdditionalBlockPctPerEnduranceCharge, Stat.AdditionalBlockPct),
        E(Stat.AdditionalAttackBlockPctPerEnduranceCharge, Stat.AdditionalBlockPct),
        E(Stat.BaseMaxFortificationPerEnduranceCharge, Stat.BaseMaxFortification),
        E(Stat.PhysicalDamageReductionRatingPlusPctPerEnduranceCharge, Stat.PhysicalDamageReductionRatingPlusPct),
        E(Stat.PhysicalDamageReductionRatingPerEnduranceCharge, Stat.BasePhysicalDamageReductionRating),
        E(Stat.SpellSuppressionChancePctPerEnduranceCharge, Stat.BaseSpellSuppressionChancePct),
        E(Stat.MovementSpeedPlusPctPerEnduranceCharge, Stat.BaseMovementVelocityPlusPct),
        E(Stat.AttackAndCastSpeedPlusPctPerEnduranceCharge, Stat.AttackAndCastSpeedPlusPct),
        E(Stat.CriticalStrikeChancePlusPctPerEnduranceCharge, Stat.CriticalStrikeChancePlusPct),
        E(Stat.AreaOfEffectPlusPctPerEnduranceCharge, Stat.BaseSkillAreaOfEffectPlusPct),
        E(Stat.StunDurationPlusPctPerEnduranceCharge, Stat.BaseStunDurationPlusPct),
        E(Stat.MinimumAddedFireDamagePerEnduranceCharge, Stat.AttackMinimumAddedFireDamage, Stat.SpellMinimumAddedFireDamage),
        E(Stat.MaximumAddedFireDamagePerEnduranceCharge, Stat.AttackMaximumAddedFireDamage, Stat.SpellMaximumAddedFireDamage),
        E(Stat.MinimumAddedPhysicalDamagePerEnduranceCharge, Stat.AttackMinimumAddedPhysicalDamage, Stat.SpellMinimumAddedPhysicalDamage),
        E(Stat.MaximumAddedPhysicalDamagePerEnduranceCharge, Stat.AttackMaximumAddedPhysicalDamage, Stat.SpellMaximumAddedPhysicalDamage),
        E(Stat.FireDamagePctToAddAsChaosPerEnduranceCharge, Stat.FireDamagePctToAddAsChaos),
        E(Stat.BleedingDotMultiplierPlusPerEnduranceCharge, Stat.BleedingDotMultiplierPlus),
        // Frenzy
        F(Stat.BaseAttackSpeedPlusPctPerFrenzyCharge, Stat.AttackSpeedPlusPct),
        F(Stat.BaseCastSpeedPlusPctPerFrenzyCharge, Stat.BaseCastSpeedPlusPct),
        F(Stat.AttackAndCastSpeedPlusPctPerFrenzyCharge, Stat.AttackAndCastSpeedPlusPct),
        F(Stat.MovementVelocityPlusPctPerFrenzyCharge, Stat.BaseMovementVelocityPlusPct),
        F(Stat.StunRecoveryPlusPctPerFrenzyCharge, Stat.BaseStunRecoveryPlusPct),
        F(Stat.PhysicalDamagePlusPctPerFrenzyCharge, Stat.PhysicalDamagePlusPct),
        F(Stat.DamagePlusPctPerFrenzyCharge, Stat.DamagePlusPct),
        F(Stat.LightningDamagePlusPctPerFrenzyCharge, Stat.LightningDamagePlusPct),
        F(Stat.ColdDamagePlusPctPerFrenzyCharge, Stat.ColdDamagePlusPct),
        F(Stat.ElementalDamagePlusPctPerFrenzyCharge, Stat.ElementalDamagePlusPct),
        F(Stat.EvasionRatingPlusPctPerFrenzyCharge, Stat.EvasionRatingPlusPct),
        F(Stat.GlobalDefencesPlusPctPerFrenzyCharge, Stat.GlobalDefencesPlusPct),
        F(Stat.SpellSuppressionChancePctPerFrenzyCharge, Stat.BaseSpellSuppressionChancePct),
        F(Stat.ProjectileSpeedPlusPctPerFrenzyCharge, Stat.BaseProjectileSpeedPlusPct),
        F(Stat.LifeRegenerationRatePerMinutePctPerFrenzyCharge, Stat.LifeRegenerationRatePerMinutePct),
        F(Stat.AccuracyRatingPlusPctPerFrenzyCharge, Stat.AccuracyRatingPlusPct),
        F(Stat.AccuracyRatingPlusPerFrenzyCharge, Stat.AccuracyRating),
        F(Stat.CriticalStrikeChancePlusPctPerFrenzyCharge, Stat.CriticalStrikeChancePlusPct),
        F(Stat.BleedingDotMultiplierPerFrenzyChargePlus, Stat.BleedingDotMultiplierPlus),
        F(Stat.FasterBleedPerFrenzyChargePct, Stat.FasterBleedPct),
        F(Stat.PoisonDamagePlusPctPerFrenzyCharge, Stat.BasePoisonDamagePlusPct),
        F(Stat.PoisonDotMultiplierPlusPerFrenzyCharge, Stat.PoisonDotMultiplierPlus),
        F(Stat.LifeLeechFromAttackDamagePermyriadPerFrenzyCharge, Stat.BaseLifeLeechFromAttackDamagePermyriad),
        F(Stat.AdditionalAttackBlockPctPerFrenzyCharge, Stat.AdditionalBlockPct),
        F(Stat.PhysicalDamageReductionPercentPerFrenzyCharge, PhysicalReduction),
        F(Stat.LifeGainedOnEnemyDeathPerFrenzyCharge, Stat.BaseLifeGainedOnEnemyDeath),
        F(Stat.MinimumAddedColdDamagePerFrenzyCharge, Stat.AttackMinimumAddedColdDamage, Stat.SpellMinimumAddedColdDamage),
        F(Stat.MaximumAddedColdDamagePerFrenzyCharge, Stat.AttackMaximumAddedColdDamage, Stat.SpellMaximumAddedColdDamage),
        F(Stat.ColdDamagePctToAddAsChaosPerFrenzyCharge, Stat.ColdDamagePctToAddAsChaos),
        // Power
        P(Stat.CriticalStrikeChancePlusPctPerPowerCharge, Stat.CriticalStrikeChancePlusPct),
        P(Stat.AdditionalCriticalStrikeChancePerPowerChargePermyriad, Stat.AdditionalBaseCriticalStrikeChance),
        P(Stat.CriticalStrikeMultiplierPlusPerPowerCharge, Stat.BaseCriticalStrikeMultiplierPlus),
        P(Stat.CastSpeedPlusPctPerPowerCharge, Stat.BaseCastSpeedPlusPct),
        P(Stat.AttackAndCastSpeedPlusPctPerPowerCharge, Stat.AttackAndCastSpeedPlusPct),
        P(Stat.SkillAreaOfEffectPlusPctPerPowerCharge, Stat.BaseSkillAreaOfEffectPlusPct),
        new(Stat.SkillAreaOfEffectPlusPctPerPowerChargeUpTo50Pct, ChargeType.Power, [Stat.BaseSkillAreaOfEffectPlusPct], Cap: 50),
        P(Stat.SpellDamagePlusPctPerPowerCharge, Stat.SpellDamagePlusPct),
        P(Stat.WandDamagePlusPctPerPowerCharge, Stat.WandDamagePlusPct),
        P(Stat.ProjectileDamagePlusPctPerPowerCharge, Stat.ProjectileDamagePlusPct),
        P(Stat.DamagePlusPctPerPowerCharge, Stat.DamagePlusPct),
        P(Stat.ElementalDamagePlusPctPerPowerCharge, Stat.ElementalDamagePlusPct),
        P(Stat.ManaRegenerationRatePerMinutePctPerPowerCharge, Stat.ManaRegenerationRatePerMinutePct),
        P(Stat.ManaRegenerationRatePlusPctPerPowerCharge, Stat.ManaRegenerationRatePlusPct),
        P(Stat.ManaRegenerationRatePerMinutePerPowerCharge, Stat.BaseManaRegenerationRatePerMinute),
        P(Stat.LifeRegenerationRatePerMinutePctPerPowerCharge, Stat.LifeRegenerationRatePerMinutePct),
        P(Stat.AdditionalSpellBlockPctPerPowerCharge, Stat.BaseSpellBlockPct),
        P(Stat.AdditionalAttackBlockPctPerPowerCharge, Stat.AdditionalBlockPct),
        P(Stat.SpellSuppressionChancePctPerPowerCharge, Stat.BaseSpellSuppressionChancePct),
        P(Stat.ChanceToPoisonOnHitPctPerPowerCharge, Stat.BaseChanceToPoisonOnHitPct),
        P(Stat.PoisonDamagePlusPctPerPowerCharge, Stat.BasePoisonDamagePlusPct),
        P(Stat.PoisonDurationPlusPctPerPowerCharge, Stat.PoisonDurationPlusPct),
        P(Stat.ManaLeechFromAttackDamagePermyriadPerPowerCharge, Stat.BaseManaLeechFromAttackDamagePermyriad),
        P(Stat.LifeAndEnergyShieldRecoveryRatePlusPctPerPowerCharge,
            Stat.LifeRecoveryRatePlusPct, Stat.EnergyShieldRecoveryRatePlusPct),
        P(Stat.DamageTakenGoesToManaPctPerPowerCharge, Stat.BaseDamageRemovedFromManaBeforeLifePct),
        P(Stat.EnergyShieldPlusPctPerPowerCharge, Stat.MaximumEnergyShieldPlusPct),
        P(Stat.MovementSpeedPlusPctPerPowerCharge, Stat.BaseMovementVelocityPlusPct),
        P(Stat.PhysicalDamageReductionPercentPerPowerCharge, PhysicalReduction),
        P(Stat.CooldownRecoveryPlusPctPerPowerCharge, Stat.BaseCooldownSpeedPlusPct),
        P(Stat.MinimumAddedLightningDamagePerPowerCharge, Stat.AttackMinimumAddedLightningDamage, Stat.SpellMinimumAddedLightningDamage),
        P(Stat.MaximumAddedLightningDamagePerPowerCharge, Stat.AttackMaximumAddedLightningDamage, Stat.SpellMaximumAddedLightningDamage),
        P(Stat.MinimumAddedLightningDamageToSpellsPerPowerCharge, Stat.SpellMinimumAddedLightningDamage),
        P(Stat.MaximumAddedLightningDamageToSpellsPerPowerCharge, Stat.SpellMaximumAddedLightningDamage),
        P(Stat.SpellMinimumAddedColdDamagePerPowerCharge, Stat.SpellMinimumAddedColdDamage),
        P(Stat.SpellMaximumAddedColdDamagePerPowerCharge, Stat.SpellMaximumAddedColdDamage),
        P(Stat.LightningDamagePctToAddAsChaosPerPowerCharge, Stat.LightningDamagePctToAddAsChaos),
        // All three
        new(Stat.DamagePlusPctPerFrenzyPowerOrEnduranceCharge, null, [Stat.DamagePlusPct]),
        // Brutal (Endurance Charges converted): Character.ot's 3% chance to deal triple damage (the hits' hitRolls roll)
        // and 10% increased stun threshold per charge (PanelStatDefaults). Affliction's more ailment damage is
        // DamageMore(ailment); its more effect of non-damaging ailments and Absorption's recoup of elemental damage
        // taken as energy shield have no server consumer yet (11-skills.md §15).
        new(Stat.ChanceToDealTripleDamagePctPerBrutalCharge, ChargeType.Endurance, [Stat.BaseChanceToDealTripleDamagePct], Special: true),
        new(Stat.StunThresholdPlusPctPerBrutalCharge, ChargeType.Endurance, [Stat.StunThresholdPlusPct], Special: true),
    ];

    static readonly HashSet<uint> Expanded = [.. PerCharge.Select(r => r.Stat)];

    internal sealed record Table(IReadOnlyList<GameServer.Storage.GameDataStore.FxPerRow> Rows,
        Rule[] PerCharge, Condition[] Conditional, HashSet<uint> AllStats);
    sealed record OverlayEntry(string? Owner, IReadOnlyList<GameServer.Storage.GameDataStore.FxPerRow> Rows);
    sealed record CachedTable(long Revision, Table? Table);

    static readonly object TableGate = new();
    static IReadOnlyList<GameServer.Storage.GameDataStore.FxPerRow> _baseRows = [];
    static Table? _table;
    static readonly List<OverlayEntry> _overlays = [];
    static int _hasOverlays;
    static long _tableRevision;
    static CachedTable? _globalMerged;
    static readonly ConditionalWeakTable<LeagueRuntime, CachedTable> _leagueTables = new();

    /// <summary>Whether any mod-provided per-charge overlays are registered.</summary>
    public static bool HasOverlays => Volatile.Read(ref _hasOverlays) != 0;

    /// <summary>Monotonically incremented whenever the base per-charge table or overlays change.</summary>
    public static long TableRevision => Volatile.Read(ref _tableRevision);

    static Table? ActiveTable()
    {
        if (Volatile.Read(ref _hasOverlays) == 0) return Volatile.Read(ref _table);
        var league = GameEvents.CurrentLeague();
        long rev = Volatile.Read(ref _tableRevision);
        if (league is null)
        {
            var cached = Volatile.Read(ref _globalMerged);
            if (cached is not null && cached.Revision == rev) return cached.Table;
        }
        else if (_leagueTables.TryGetValue(league, out var cached) && cached.Revision == rev)
        {
            return cached.Table;
        }
        lock (TableGate)
        {
            rev = _tableRevision;
            if (_overlays.Count == 0) return _table;
            var stats = Program.Stats;
            bool statsReady = stats is not null && stats.Names.Count > 0;
            if (league is null)
            {
                if (_globalMerged is { } existing && existing.Revision == rev) return existing.Table;
                var built = statsReady ? ValidateAndCompileLayers(MatchingLayersLocked(null), null, strict: false).Table : null;
                if (statsReady) Volatile.Write(ref _globalMerged, new(rev, built));
                return built;
            }
            if (_leagueTables.TryGetValue(league, out var lExisting) && lExisting.Revision == rev)
                return lExisting.Table;
            var lBuilt = statsReady ? ValidateAndCompileLayers(MatchingLayersLocked(league), null, strict: false).Table : null;
            if (statsReady) _leagueTables.AddOrUpdate(league, new(rev, lBuilt));
            return lBuilt;
        }
    }

    static IEnumerable<IReadOnlyList<GameServer.Storage.GameDataStore.FxPerRow>> MatchingLayersLocked(LeagueRuntime? league)
    {
        if (_baseRows.Count > 0) yield return _baseRows;
        foreach (var entry in _overlays)
            if (string.IsNullOrEmpty(entry.Owner) || GameData.AppliesToOwner(entry.Owner, league))
                yield return entry.Rows;
    }

    /// <summary>The active per-charge rules (base <see cref="PerCharge"/> overlaid with loaded <c>fx_modifiers</c> rows).</summary>
    public static IReadOnlyList<Rule> ActivePerCharge => ActiveTable() is { } table ? table.PerCharge : PerCharge;

    /// <summary>The active conditional charge rules (base <see cref="Conditional"/> overlaid with loaded <c>fx_modifiers</c> rows).</summary>
    public static IReadOnlyList<Condition> ActiveConditional => ActiveTable() is { } table ? table.Conditional : Conditional;

    internal sealed record CompiledTable(IReadOnlyList<GameServer.Storage.GameDataStore.FxPerRow> BaseRows, Table? Table, int LoadedRules, int LoadedConditions);

    /// <summary>Loads the per-charge rows from <c>fx_modifiers</c>, merging on top of built-in rules.</summary>
    public static void LoadTable(IReadOnlyList<GameServer.Storage.GameDataStore.FxPerRow> rows)
    {
        if (rows.Count > 0 && Volatile.Read(ref _table) is { } existing && ReferenceEquals(existing.Rows, rows))
            return;
        ApplyCompiledTable(ValidateAndCompile(rows, strict: false));
    }

    internal static CompiledTable ValidateAndCompile(IReadOnlyList<GameServer.Storage.GameDataStore.FxPerRow> rows, bool strict = true) =>
        ValidateAndCompileLayers(rows.Count == 0 ? [] : [rows], rows, strict);

    static CompiledTable ValidateAndCompileLayers(IEnumerable<IReadOnlyList<GameServer.Storage.GameDataStore.FxPerRow>> layers,
        IReadOnlyList<GameServer.Storage.GameDataStore.FxPerRow>? baseRows, bool strict)
    {
        var stats = Program.Stats;
        if (stats is null || stats.Names.Count == 0)
            return new(baseRows ?? [], null, 0, 0);
        var ruleMap = PerCharge.ToDictionary(r => r.Stat);
        var condMap = Conditional.ToDictionary(c => c.Stat);
        var ruleOrder = PerCharge.Select(r => r.Stat).ToList();
        var condOrder = Conditional.Select(c => c.Stat).ToList();
        int loadedRules = 0, loadedConditions = 0;
        foreach (var layer in layers)
        {
            if (layer.Count == 0) continue;
            foreach (var group in layer.GroupBy(r => r.Stat, StringComparer.Ordinal))
            {
                try
                {
                    uint stat = stats.Key(group.Key) ?? throw new FormatException($"fx_modifiers {group.Key}: unknown stat");
                    var first = group.First();
                    var targetList = new List<uint>();
                    foreach (var row in group)
                    {
                        if (!double.IsFinite(row.Scale))
                            throw new FormatException($"fx_modifiers {group.Key}: non-finite scale");
                        if (row.Scale != first.Scale)
                            throw new FormatException($"fx_modifiers {group.Key}: inconsistent scale across ord rows");
                        if (!string.Equals(row.Per, first.Per, StringComparison.Ordinal))
                            throw new FormatException($"fx_modifiers {group.Key}: inconsistent \"per\" across ord rows");
                        targetList.Add(stats.Key(row.Target) ?? throw new FormatException($"fx_modifiers {group.Key}: unknown stat \"{row.Target}\""));
                    }
                    uint[] targets = [.. targetList];
                    using var document = System.Text.Json.JsonDocument.Parse(first.Per);
                    var per = document.RootElement;
                    string of = per.GetProperty("of").GetString() ?? "";
                    ChargeType? type = of switch
                    {
                        "endurance_charge" => ChargeType.Endurance, "frenzy_charge" => ChargeType.Frenzy, "power_charge" => ChargeType.Power,
                        "charge" => null, _ => throw new FormatException($"fx_modifiers {group.Key}: \"per\" of \"{of}\" has no code yet"),
                    };
                    bool Flag(string name) => per.TryGetProperty(name, out var flag) && flag.GetBoolean();
                    if (per.TryGetProperty("when", out var when))
                    {
                        if (type is not { } counted) throw new FormatException($"fx_modifiers {group.Key}: \"when\" needs one charge type");
                        bool none = when.GetString() switch { "none" => true, "any" => false, var other => throw new FormatException($"fx_modifiers {group.Key}: unknown \"when\": {other}") };
                        if (ruleMap.Remove(stat)) ruleOrder.Remove(stat);
                        if (!condMap.ContainsKey(stat)) condOrder.Add(stat);
                        condMap[stat] = new(stat, counted, none, targets) { Scale = first.Scale };
                        loadedConditions++;
                    }
                    else
                    {
                        if (condMap.Remove(stat)) condOrder.Remove(stat);
                        if (!ruleMap.ContainsKey(stat)) ruleOrder.Add(stat);
                        int? capVal = per.TryGetProperty("cap", out var cap) && cap.ValueKind != System.Text.Json.JsonValueKind.Null
                            ? cap.GetInt32() : null;
                        ruleMap[stat] = new(stat, type, targets, capVal, Flag("special"), Flag("maximum"))
                        {
                            Scale = first.Scale,
                        };
                        loadedRules++;
                    }
                }
                catch (Exception e) when (!strict && e is FormatException or System.Text.Json.JsonException or InvalidOperationException or KeyNotFoundException)
                {
                    Console.WriteLine($"[rules] fx_modifiers {group.Key}: {e.Message}; its \"per\" is left out");
                }
            }
        }
        if (loadedRules + loadedConditions == 0)
            return new(baseRows ?? [], null, 0, 0);
        var mergedRules = ruleOrder.Select(s => ruleMap[s]).ToArray();
        var mergedConds = condOrder.Select(s => condMap[s]).ToArray();
        var allStats = new HashSet<uint>(mergedRules.Select(r => r.Stat).Concat(mergedConds.Select(c => c.Stat)));
        return new(baseRows ?? [], new(baseRows ?? [], mergedRules, mergedConds, allStats), loadedRules, loadedConditions);
    }

    internal static void ApplyCompiledTable(CompiledTable compiled)
    {
        lock (TableGate)
        {
            _baseRows = compiled.BaseRows.Count == 0 ? [] : compiled.BaseRows.ToArray();
            Volatile.Write(ref _table, compiled.Table);
            Volatile.Write(ref _globalMerged, null);
            _leagueTables.Clear();
            Interlocked.Increment(ref _tableRevision);
            SourceRevisionClock.Bump();
        }
        if (compiled.LoadedRules + compiled.LoadedConditions > 0)
            Console.WriteLine($"[rules] {compiled.LoadedRules} per-charge stat(s) and {compiled.LoadedConditions} charge condition(s) from the fx tables");
    }

    /// <summary>Adds mod-provided <c>fx_modifiers</c> per-charge rows scoped to <paramref name="owner"/> via <see cref="GameEventOwners.Own"/>.</summary>
    public static IDisposable AddOverlay(IReadOnlyList<GameServer.Storage.GameDataStore.FxPerRow> rows) =>
        AddOverlay(null, rows, ownHandle: true);

    /// <summary>Adds mod-provided <c>fx_modifiers</c> per-charge rows scoped to <paramref name="owner"/> via <see cref="GameEventOwners.Own"/>.</summary>
    public static IDisposable AddOverlay(string? owner, IReadOnlyList<GameServer.Storage.GameDataStore.FxPerRow> rows) =>
        AddOverlay(owner, rows, ownHandle: true);

    /// <summary>Adds mod-provided <c>fx_modifiers</c> per-charge rows with explicit lifetime ownership control.</summary>
    public static IDisposable AddOverlay(string? owner, IReadOnlyList<GameServer.Storage.GameDataStore.FxPerRow> rows, bool ownHandle)
    {
        if (rows.Count == 0) return EmptyDisposable.Instance;
        var snapshot = rows.ToArray();
        if (Program.Stats is not null && Program.Stats.Names.Count > 0)
            _ = ValidateAndCompileLayers([snapshot], null, strict: true);
        var entry = new OverlayEntry(string.IsNullOrWhiteSpace(owner) ? null : owner, snapshot);
        lock (TableGate)
        {
            _overlays.Add(entry);
            Volatile.Write(ref _globalMerged, null);
            _leagueTables.Clear();
            Interlocked.Increment(ref _tableRevision);
            SourceRevisionClock.Bump();
            Volatile.Write(ref _hasOverlays, 1);
        }
        var handle = new OverlayHandle(entry);
        if (ownHandle && !string.IsNullOrWhiteSpace(owner)) GameEventOwners.Own(owner, handle);
        return handle;
    }

    internal static void ResetOverlays()
    {
        lock (TableGate)
        {
            _baseRows = [];
            _overlays.Clear();
            Volatile.Write(ref _table, null);
            Volatile.Write(ref _globalMerged, null);
            _leagueTables.Clear();
            Volatile.Write(ref _hasOverlays, 0);
            Interlocked.Increment(ref _tableRevision);
            SourceRevisionClock.Bump();
        }
    }

    sealed class EmptyDisposable : IDisposable
    {
        public static readonly EmptyDisposable Instance = new();
        public void Dispose() { }
    }

    sealed class OverlayHandle(OverlayEntry entry) : IDisposable
    {
        int _disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            lock (TableGate)
            {
                if (_overlays.Remove(entry))
                {
                    Volatile.Write(ref _globalMerged, null);
                    _leagueTables.Clear();
                    Interlocked.Increment(ref _tableRevision);
            SourceRevisionClock.Bump();
                    Volatile.Write(ref _hasOverlays, _overlays.Count > 0 ? 1 : 0);
                }
            }
        }
    }

    /// <summary>Whether a per-charge stat is one <see cref="Expand"/> turns into a stat the server calculates with (so a
    /// consumer gating on unsupported stats must not refuse it: PlayerHitRecovery's stun threshold and recovery).</summary>
    public static bool Expands(uint stat) => Expanded.Contains(stat) || (ActiveTable() is { } table && table.AllStats.Contains(stat));

    /// <summary>Stats that apply while the character has none of a type, or at least one.</summary>
    public sealed record Condition(uint Stat, ChargeType Type, bool WhenNone, uint[] Targets)
    {
        public double Scale { get; init; } = 1.0;
    }

    /// <summary>The "with no … charges" / "while you have any … charges" stats whose effect the server models.</summary>
    public static readonly IReadOnlyList<Condition> Conditional =
    [
        new(Stat.DamageWhileNoFrenzyChargesPlusPct, ChargeType.Frenzy, true, [Stat.DamagePlusPct]),
        new(Stat.GlobalCriticalStrikeMultiplierPlusWhileYouHaveNoFrenzyCharges, ChargeType.Frenzy, true, [Stat.BaseCriticalStrikeMultiplierPlus]),
        new(Stat.SkillAreaOfEffectPlusPctWhileNoFrenzyCharges, ChargeType.Frenzy, true, [Stat.BaseSkillAreaOfEffectPlusPct]),
        new(Stat.CriticalStrikeMultiplierPlusWhileHaveAnyFrenzyCharges, ChargeType.Frenzy, false, [Stat.BaseCriticalStrikeMultiplierPlus]),
        new(Stat.AdditionalMaximumAllResistancesPctWithNoEnduranceCharges, ChargeType.Endurance, true, [Stat.AdditionalMaximumAllResistancesPct]),
    ];

    static readonly HashSet<uint> ConditionalStats = [.. Conditional.Select(c => c.Stat)];

    /// <summary>True if <paramref name="stats"/> contains any expandable per-charge or conditional charge stat.</summary>
    public static bool HasAny(IReadOnlyDictionary<uint, int> stats, IReadOnlySet<uint>? extra = null)
    {
        if (stats.Count == 0) return false;
        var tableStats = ActiveTable()?.AllStats;
        if (stats is Dictionary<uint, int> dict)
        {
            foreach (uint key in dict.Keys)
                if (Expanded.Contains(key) || ConditionalStats.Contains(key)
                    || (tableStats?.Contains(key) ?? false) || (extra?.Contains(key) ?? false))
                    return true;
            return false;
        }
        foreach (uint key in stats.Keys)
            if (Expanded.Contains(key) || ConditionalStats.Contains(key)
                || (tableStats?.Contains(key) ?? false) || (extra?.Contains(key) ?? false))
                return true;
        return false;
    }

    /// <summary>
    /// What the charges held add to the character's stats (<paramref name="get"/>: passives, items and auras with
    /// <see cref="Inherent"/>; <paramref name="held"/>: the effective count per type, Charges.State.Effective), by
    /// Stats.dat Id: <see cref="PerCharge"/>, <see cref="Conditional"/> and the virtual reductions
    /// <c>additional_physical_damage_reduction_%</c> (the passives' <c>base_additional_physical_damage_reduction_%</c>,
    /// which the charges add to) and <c>additional_elemental_damage_reduction_%</c>.
    /// <paramref name="converted"/>: the types whose charges are their special type's now (<see cref="Charges.Converted"/>;
    /// null: none). A converted type's charges count for its special rules only: the standard per-charge and "no
    /// charges" stats see none of them (pinned PoB CalcPerform zeroes the standard count). <paramref name="rules"/>: a
    /// caller's own rules after these; <paramref name="maximum"/>: the maxima its <see cref="Rule.PerMaximum"/> rules
    /// count (none without it).
    /// </summary>
    public static Dictionary<uint, int> Expand(Func<uint, int> get, Func<ChargeType, int> held, Func<ChargeType, bool>? converted = null,
        IEnumerable<Rule>? rules = null, Func<ChargeType, int>? maximum = null, bool includePhysicalReduction = true) =>
        Expand(get, held, converted, rules, maximum, includePhysicalReduction, countsAsMax: null);

    /// <summary>Expands charge effects while keeping counted-maximum standard charges (<paramref name="countsAsMax"/>)
    /// separate from converted special charges (Brutal, Affliction, Absorption), which always use actual held stacks.</summary>
    public static Dictionary<uint, int> Expand(Func<uint, int> get, Func<ChargeType, int> held, Func<ChargeType, bool>? converted,
        IEnumerable<Rule>? rules, Func<ChargeType, int>? maximum, bool includePhysicalReduction, Func<ChargeType, bool>? countsAsMax)
    {
        var added = new Dictionary<uint, int>();
        void Add(uint stat, long value)
        {
            if (value != 0) added[stat] = (int)Math.Clamp(added.GetValueOrDefault(stat) + value, int.MinValue, int.MaxValue);
        }
        int Standard(ChargeType type) =>
            countsAsMax?.Invoke(type) == true && maximum is not null ? Math.Max(0, maximum(type))
                : (converted?.Invoke(type) == true ? 0 : held(type));
        int Special(ChargeType type) => converted?.Invoke(type) == true ? held(type) : 0;
        int total = Charges.Types.Sum(Standard);
        var activeTable = ActiveTable();
        var active = activeTable is not null ? (IReadOnlyList<Rule>)activeTable.PerCharge : PerCharge;
        var activeCond = activeTable is not null ? (IReadOnlyList<Condition>)activeTable.Conditional : Conditional;
        foreach (var rule in rules is null ? active : active.Concat(rules))
        {
            int perCharge = get(rule.Stat);
            if (perCharge == 0) continue;
            int count = rule.PerMaximum ? rule.Type is { } m ? maximum?.Invoke(m) ?? 0 : 0
                : rule.Type is { } t ? rule.Special ? Special(t) : Standard(t) : total;
            long value = rule.Scale == 1
                ? (long)perCharge * count
                : (long)Math.Round(perCharge * rule.Scale * count, MidpointRounding.AwayFromZero);
            if (rule.Cap is int cap) value = Math.Min(value, cap);
            foreach (uint target in rule.Targets) Add(target, value);
        }
        foreach (var c in activeCond)
            if (get(c.Stat) is int value and not 0 && (Standard(c.Type) == 0) == c.WhenNone)
            {
                long scaled = c.Scale == 1 ? value : (long)Math.Round(value * c.Scale, MidpointRounding.AwayFromZero);
                foreach (uint target in c.Targets) Add(target, scaled);
            }
        if (includePhysicalReduction && get(Stat.NoPhysicalDamageReduction) == 0)
            Add(AdditionalPhysicalReduction, (long)get(PhysicalReduction) + added.GetValueOrDefault(PhysicalReduction));
        return added;
    }

    /// <summary>The panel stats of the counts (<paramref name="held"/>: effective, <paramref name="limits"/>: per type):
    /// <c>current_*_charges</c> (the Charges tab's "x / y" rows and counted standard charge count, respecting
    /// <paramref name="countsAsMax"/>), <c>actual_current_*_charges</c> (BuffDefinitions <c>Current_StatsKey</c> of the
    /// charge buffs, always actual non-converted held charges), <c>minimum_*_charges</c> and
    /// <c>current_removable_*_charges</c> (actual held charges above the minimum, which charge-consuming skills may spend).
    /// A converted type (<paramref name="converted"/>, <see cref="Charges.Converted"/>) shows its count on the special
    /// type's rows instead: <c>current_brutal_charges</c> (the Charges tab's row and the buff's <c>Current_StatsKey</c>)
    /// and <c>minimum_brutal_charges</c> (when <paramref name="minimumConverted"/>, the "modifiers to minimum … instead
    /// apply" flag), and zero on its own actual/removable rows (while <c>current_*_charges</c> still reflects the maximum
    /// when <paramref name="countsAsMax"/> holds). The special rows are always sent, so a removed flag clears them.</summary>
    static readonly string[] RemovableInputs = ["count", "minimum"];
    static readonly string[] DamageMoreInputs = ["per_charge", "charges"];
    static readonly string[] PhysReductionInputs = ["no_pdr", "flat_pdr"];
    static readonly string[] EleReductionInputs = ["flat_ele"];

    public static IEnumerable<(uint Stat, int Value)> Display(Func<ChargeType, int> held, Func<ChargeType, Charges.Limits> limits,
        Func<ChargeType, bool>? converted = null, Func<ChargeType, bool>? minimumConverted = null) =>
        Display(held, limits, converted, minimumConverted, countsAsMax: null);

    public static IEnumerable<(uint Stat, int Value)> Display(Func<ChargeType, int> held, Func<ChargeType, Charges.Limits> limits,
        Func<ChargeType, bool>? converted, Func<ChargeType, bool>? minimumConverted, Func<ChargeType, bool>? countsAsMax)
    {
        foreach (var type in Charges.Types)
        {
            var names = DisplayNames[(int)type];
            bool isConverted = converted?.Invoke(type) == true;
            var limit = limits(type);
            int actual = isConverted ? 0 : held(type), minimum = limit.Minimum;
            int current = countsAsMax?.Invoke(type) == true && limit.Maximum >= 0 ? limit.Maximum : actual;
            int removable = Math.Max(0, actual - minimum);
            if (Quantities.HasOverrides)
                removable = (int)Math.Clamp(Quantities.Of("charge_removable_count", removable, RemovableInputs, [actual, minimum]), 0, int.MaxValue);
            yield return (names.Current, current);
            yield return (names.ActualCurrent, actual);
            yield return (names.Minimum, minimum);
            yield return (names.CurrentRemovable, removable);
            yield return (names.CurrentSpecial, isConverted ? held(type) : 0);
            yield return (names.MinimumSpecial, isConverted && minimumConverted?.Invoke(type) == true ? minimum : 0);
        }
    }

    // Display's stat names per type (Charges.Types order), built once: every stat snapshot lists them.
    static readonly (uint Current, uint ActualCurrent, uint Minimum, uint CurrentRemovable, uint CurrentSpecial,
        uint MinimumSpecial)[] DisplayNames = [.. Charges.Types.Select(type =>
        {
            string name = Charges.Name(type), special = Charges.SpecialName(type);
            return (Stat.Of($"current_{name}_charges"), Stat.Of($"actual_current_{name}_charges"), Stat.Of($"minimum_{name}_charges"),
                Stat.Of($"current_removable_{name}_charges"), Stat.Of($"current_{special}_charges"), Stat.Of($"minimum_{special}_charges"));
        })];

    /// <summary>
    /// The more multiplier of the charges on a hit or on damage over time: Character.ot's 4% more damage per Frenzy
    /// Charge (<c>object_inherent_damage_+%_final_per_frenzy_charge</c> × <c>current_frenzy_charges</c>) and, for
    /// spells, <c>object_inherent_spell_damage_+%_final_per_power_charge</c> and the Quiet Might keystone's
    /// <c>quiet_might_keystone_spell_damage_+%_final_per_power_charge</c> × <c>current_power_charges</c> (the two Charges
    /// tab rows "Spell damage modifier per Power Charge"; each its own multiplier). A more modifier per charge is one
    /// multiplier of value × charges (Path of Building's Multiplier tag), not compounded. Damage with ailments
    /// (<paramref name="ailment"/>) takes Affliction Charges' <c>ailment_damage_+%_final_per_affliction_charge</c> ×
    /// <c>current_affliction_charges</c> too (the Charges tab's "Ailment damage per Affliction Charge" row; PoB
    /// CalcPerform's Damage MORE with KeywordFlag.Ailment).
    /// <paramref name="get"/> reads the character's final stats, which hold both the per-charge values and the counts.
    /// </summary>
    public static double DamageMore(Func<uint, int> get, bool spell = false, bool ailment = false)
    {
        static double More(long perCharge, int charges)
        {
            double code = Math.Max(0, 100 + perCharge * charges) / 100.0;
            return !Quantities.HasOverrides ? code : Quantities.OfDouble("charge_damage_more_factor", code, DamageMoreInputs, [perCharge, charges]);
        }
        double more = More(get(Stat.ObjectInherentDamagePlusPctFinalPerFrenzyCharge), get(Stat.CurrentFrenzyCharges));
        if (spell)
        {
            int power = get(Stat.CurrentPowerCharges);
            more *= More(get(Stat.ObjectInherentSpellDamagePlusPctFinalPerPowerCharge), power)
                * More(get(Stat.QuietMightKeystoneSpellDamagePlusPctFinalPerPowerCharge), power);
        }
        if (ailment)
            more *= More(get(Stat.AilmentDamagePlusPctFinalPerAfflictionCharge), get(Stat.CurrentAfflictionCharges));
        return more;
    }

    /// <summary>
    /// The additional damage reduction of a character against hits and damage over time, capped at
    /// <c>maximum_physical_damage_reduction_%</c> (Character.ot: 90, Path of Building's DamageReductionCap): physical
    /// from Endurance Charges and the passives' base stat, elemental (fire, cold, lightning) from Endurance Charges.
    /// Path of Building's CalcDefence adds the physical one to armour's reduction and applies the elemental one after
    /// resistance (DamageModel.MitigatePhysical, DamageModel.Reduce).
    /// </summary>
    public static (int Physical, int Elemental) Reduction(Func<uint, int> get)
    {
        int noPdr = get(Stat.NoPhysicalDamageReduction), flatPdr = get(PhysicalReduction), flatEle = get(AdditionalElementalReduction);
        // Additional physical damage reduction may be negative (Eldritch Altar downside): negative PDR increases hit damage taken.
        int phys = noPdr != 0 ? 0 : Math.Min(flatPdr, GameServer.Core.World.DamageModel.DamageReductionCap);
        int ele = Math.Clamp(flatEle, 0, GameServer.Core.World.DamageModel.DamageReductionCap);
        if (Quantities.HasOverrides)
        {
            phys = (int)Math.Clamp(Quantities.Of("charge_physical_reduction_capped", phys, PhysReductionInputs, [noPdr, flatPdr]), int.MinValue, GameServer.Core.World.DamageModel.DamageReductionCap);
            ele = (int)Math.Clamp(Quantities.Of("charge_elemental_reduction_capped", ele, EleReductionInputs, [flatEle]), 0, 90);
        }
        return (phys, ele);
    }
}
