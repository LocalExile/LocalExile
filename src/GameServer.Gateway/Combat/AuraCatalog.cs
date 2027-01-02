/// <summary>
/// The auras the server models: their BuffDefinitions rows and their effects on the player. Reservation itself is
/// data-driven (SkillCatalog.Reservation). Enemy auras, herald procs, reservation minions and persistent spell buffs
/// have separate executors; their HUD state does not turn them into ordinary player-stat auras.
/// </summary>
public static class AuraCatalog
{
    /// <summary>One active reservation skill: the skill id, its GrantedEffects row and id, its buff instance, and its gem's
    /// level and quality.</summary>
    public sealed record Aura(ushort SkillId, int Effect, string EffectId, string Name, ushort Buff, ushort BuffRow,
        int ManaFlat, int ManaPercent, int Level = 1, int Quality = 0, ushort? SourceBuff = null,
        WornGrantedSkills.Grant? WornGrant = null, IReadOnlyList<(uint Key, int Value)>? SkillStats = null,
        int SupportEffectPct = 0, bool AffectsSelf = true, string? Stance = null, int? ExternalEffectPct = null,
        bool ReservesLife = false, int ReservationEfficiencyPct = 0, bool IsHerald = false,
        int LifeFlat = 0, int LifePercent = 0,
        int ArtVariation = 0, bool HideVisual = false, ushort? SourceVisual = null, ushort? BuffVisual = null,
        int PerAuraEffectPct = 0,
        // Commander of Darkness (Necromancer): the caster's stamped values, read from its own passive stats when the
        // aura is reconciled (OwnAuras). They ride the record so the allies and minions the aura reaches can use them
        // without reading the caster's connection; 0 when the caster has not allocated the node.
        int CommanderAttackCastSpeedPct = 0, int CommanderElementalResistancePct = 0, int CommanderDamagePct = 0)
    {
        public int GrantedDamagePct { get; init; }
        public object? StanceOwner { get; init; }
        public bool SelfOnly { get; init; }
        public int MoreEffectPct { get; init; }
        public int SecondaryMoreEffectPct { get; init; }
        public bool FixedManaReservation { get; init; }
        public bool FixedLifeReservation { get; init; }
        public int AllyAuraAttackCastSpeedPct { get; init; }
    }

    // The source supplies the ground art; the received buff supplies the HUD icon and active-skill association.
    // Both are the aura's (one row, one source), told apart by the source flag; they end together.
    public static IEnumerable<Buff> Buffs(Aura aura, uint player, ushort? action, byte? receivedDisplayState = null, ushort tag = 0)
    {
        // Both source and received buffs instantiate these native behaviours, which read two words unchecked.
        uint[]? behaviourData = aura.EffectId switch
        {
            "TempestShield" => [(uint)Math.Max(0, aura.ArtVariation), aura.HideVisual ? 1u : 0u],
            "TemporalRift" => [42u, 100u],
            _ => null,
        };
        if (aura.SourceBuff is not null)
            yield return new(aura.BuffRow, player, aura.SkillId, AuraSource: true, DisplayState: 0, Visual: aura.SourceVisual, List: behaviourData, Tag: tag);
        // An enemy hex aura has a source on its caster, never a received self curse.
        if (!CurseCatalog.Hex(aura.EffectId))
            // TempestShieldBuff's native behaviour reads the art variation and hide-user-buff flag
            // from the first two list entries without checking its length (0x1417a9410).
            yield return new(aura.BuffRow, player, aura.SkillId, ActiveSkill: action is ushort hash ? (aura.SkillId, hash) : null,
                DisplayState: receivedDisplayState, Visual: aura.BuffVisual, List: behaviourData, Tag: tag);
    }

    /// <summary>Whether a buff row is one of the auras' (a player's own aura buffs are replaced as one group).</summary>
    public static bool IsAuraRow(ushort row) => (auraRows ??= [.. BuffRows.Values, FleshAndStoneSandRow]).Contains(row);
    static HashSet<ushort>? auraRows;

    /// <summary>The BuffDefinitions row that draws each aura's visual and buff icon.</summary>
    private static readonly Dictionary<string, ushort> BuffRows = new()
    {
        ["PurityOfElements"] = 144,
        ["PurityOfFire"] = 145,
        ["PurityOfIce"] = 146,
        ["PurityOfLightning"] = 147,
        ["Clarity"] = 155,
        ["Vitality"] = 153,
        ["Precision"] = 1293,
        ["Haste"] = 152,
        ["Determination"] = 142,
        ["Grace"] = 143,
        ["Discipline"] = 148,
        ["Anger"] = 149,
        ["Hatred"] = 150,
        ["Wrath"] = 151,
        ["Zealotry"] = 1272,
        ["Malevolence"] = 1274,
        ["Envy"] = 828,
        ["BloodStance"] = BloodStanceRow,
        ["SandStance"] = SandStanceRow,
        // Pride's buff is on nearby enemies; the same row also draws the player's aura icon (BuffVisuals 1098).
        ["Pride"] = PrideBuffRow,
        ["TemporalChains"] = 69,
        ["ElementalWeakness"] = 70, ["Flammability"] = 71, ["Frostbite"] = 72,
        ["Conductivity"] = 73, ["Enfeeble"] = 76, ["Vulnerability"] = 79,
        ["Punishment"] = 81, ["Despair"] = 1016,
        // The stance itself is shared, but each skill has its own buff: Blood and Sand's Blood/Sand Stance (1308/1309)
        // and Flesh and Stone's Flesh/Stone (blood_armour 1325, sand_armour 1326, Id2 BloodSandArmour). With one row
        // for both, the client drew the two skills as one Blood Stance icon with 2 stacks.
        ["FleshAndStone"] = FleshAndStoneBloodRow,
        ["BloodAndSand"] = BloodStanceRow,
        ["ArcticArmour"] = 427,
        ["TempestShield"] = 112,
        ["ManaInfusedStaff"] = 2792,
        ["Spellslinger"] = 1527,
        ["HeraldOfAsh"] = 344,
        ["HeraldOfIce"] = 345,
        ["HeraldOfThunder"] = 346,
        ["HeraldOfPurity"] = 1173,
        ["HeraldOfAgony"] = 1177,
        ["HeraldOfTheBreach"] = 348,
        ["SummonSkitterbots"] = 1390,
        ["TemporalRift"] = 1915,
        ["CatAspect"] = 1036,
        ["AspectOfTheAvian"] = 1039,
        ["AspectOfTheSpider"] = 1042,
        ["AspectOfTheCrab"] = 1046,
    };

    /// <summary>Blood and Sand's Blood Stance BuffDefinitions row (blood_stance).</summary>
    public const ushort BloodStanceRow = 1308;

    /// <summary>Blood and Sand's Sand Stance BuffDefinitions row (sand_stance).</summary>
    public const ushort SandStanceRow = 1309;

    /// <summary>Flesh and Stone's Blood Stance BuffDefinitions row (blood_armour, "Flesh"): enemies nearby take more
    /// Physical Damage.</summary>
    public const ushort FleshAndStoneBloodRow = 1325;

    /// <summary>Flesh and Stone's Sand Stance BuffDefinitions row (sand_armour, "Stone").</summary>
    public const ushort FleshAndStoneSandRow = 1326;

    /// <summary>Flesh and Stone's stances, the two the skill alternates between (its own description).</summary>
    public static string OtherStance(string? stance) => stance == "Sand" ? "Blood" : "Sand";

    /// <summary>The BuffDefinitions row that draws one activation of an aura: a stance skill's row follows its stance,
    /// each skill with its own pair.</summary>
    public static ushort BuffRow(string effectId, string? stance) =>
        Family(effectId) == StanceCatalog.FleshAndStone
            ? stance == "Sand" ? FleshAndStoneSandRow : FleshAndStoneBloodRow
            : stance is not null && StanceCatalog.SourceFamily(effectId) == StanceCatalog.BloodAndSand
                ? stance == "Sand" ? SandStanceRow : BloodStanceRow
                : BuffRow(effectId);

    public static bool IsStance(string effectId) => Family(effectId) is "BloodAndSand" or "FleshAndStone";
    public static bool IsAspect(string id) => Family(id) is "CatAspect" or "AspectOfTheAvian"
        or "AspectOfTheSpider" or "AspectOfTheCrab"
        or "AspectOfTheBrineKing" or "AspectOfLunaris" or "AspectOfSolaris" or "AspectOfArakaali";
    public static bool Shared(string id) => Family(id) is "PurityOfElements" or "PurityOfFire" or "PurityOfIce"
        or "PurityOfLightning" or "Clarity" or "Vitality" or "Precision" or "Haste" or "Determination" or "Grace"
        or "Discipline" or "Anger" or "Hatred" or "Wrath" or "Zealotry" or "Malevolence" or "Envy";

    static readonly string[] s_auraDistanceEffectInputs = ["distance", "radius"];
    static readonly string[] s_pridePhysicalMoreInputs = ["min_more", "max_more", "seconds"];
    static readonly string[] s_reservationEfficiencyFactorInputs = ["fixed", "global_efficiency", "skill_efficiency"];
    static readonly string[] s_reservationFlatAfterEfficiencyInputs = ["flat_cost", "efficiency"];
    static readonly string[] s_reservationRequiredTotalInputs = ["flat", "maximum", "percent"];
    static readonly string[] s_auraCommanderSpeedInputs = ["val", "effect_pct", "more_pct", "sec_more_pct"];
    static readonly string[] s_auraDefenceScaledStatInputs = ["val", "effect_pct", "more_pct", "sec_more_pct"];
    static readonly string[] s_auraGeneralScaledStatInputs = ["val", "effect_pct", "more_pct", "sec_more_pct"];

    public static double DistanceEffect(double distance, double radius)
    {
        double code = radius > 0 ? Math.Clamp(1 - distance / radius, 0, 1) : 0;
        return !Quantities.HasOverrides ? code
            : Quantities.OfDouble("aura_distance_effect", code, s_auraDistanceEffectInputs, [distance, radius]);
    }

    /// <summary>Pride's BuffDefinitions row: the enemy debuff, also the player's aura icon.</summary>
    public const ushort PrideBuffRow = 1331;

    /// <summary>Every aura's base radius in cells (Path of Building; the data has none).</summary>
    public const int BaseRadius = 40;
    public const string CommanderProximity = "CommanderOfDarknessProximity";
    public const string TyrantCrownAlly = "TyrantCrownAlly";
    public const string TribunalAlly = "TribunalAlly";
    public const string AmbusChargeParty = "AmbusChargeParty";

    public static string Family(string effectId) => effectId switch
    {
        "GraceHardMode" => "Grace", "DeterminationHardMode" => "Determination",
        "PrecisionRoyale" => "Precision", "VitalityRoyale" => "Vitality", "ClarityRoyale" => "Clarity",
        "BloodAndSandRoyale" => StanceCatalog.BloodAndSand,
        "ElementalWeaknessRoyale" or "VulnerabilityRoyale" or "DespairRoyale" => CurseCatalog.Family(effectId),
        "AspectOfTheCat" => "CatAspect", _ => effectId,
    };

    static string StatFamily(Aura aura) =>
        StanceCatalog.IsStance(aura.EffectId) ? StanceCatalog.BloodAndSand : Family(aura.EffectId);

    public static bool Supported(string effectId) => BuffRows.ContainsKey(Family(effectId));

    public static ushort BuffRow(string effectId) => BuffRows[Family(effectId)];

    /// <summary>The per-aura effect stat for each aura family, by the client's Stats ids (Stat.g.cs is
    /// generated from the client's Stats table). One place: the generic aura effect never reads these, and
    /// Value() adds the stamped term, so no caller reads them again. Malevolence's stat is named for
    /// Delirium, not the skill ("delirium_aura_effect_+%"); the other fourteen spell the family name in
    /// lower snake case. The three out-of-scope rows (minions_have_..., banner_aura_effect_+%,
    /// mine_aura_effect_+%) are not here: minions, banners and mines scale elsewhere.</summary>
    public static readonly IReadOnlyDictionary<string, uint> PerAuraEffectStats =
        new Dictionary<string, uint>(StringComparer.Ordinal)
        {
            ["Anger"] = Stat.AngerAuraEffectPlusPct,
            ["Malevolence"] = Stat.DeliriumAuraEffectPlusPct,
            ["Hatred"] = Stat.HatredAuraEffectPlusPct,
            ["Wrath"] = Stat.WrathAuraEffectPlusPct,
            ["Zealotry"] = Stat.ZealotryAuraEffectPlusPct,
            ["Determination"] = Stat.DeterminationAuraEffectPlusPct,
            ["Discipline"] = Stat.DisciplineAuraEffectPlusPct,
            ["Grace"] = Stat.GraceAuraEffectPlusPct,
            ["Pride"] = Stat.PrideAuraEffectPlusPct,
            ["Precision"] = Stat.PrecisionAuraEffectPlusPct,
            ["Haste"] = Stat.HasteAuraEffectPlusPct,
            ["PurityOfElements"] = Stat.PurityOfElementsAuraEffectPlusPct,
            ["PurityOfFire"] = Stat.PurityOfFireAuraEffectPlusPct,
            ["PurityOfIce"] = Stat.PurityOfIceAuraEffectPlusPct,
            ["PurityOfLightning"] = Stat.PurityOfLightningAuraEffectPlusPct,
        };

    /// <summary>One aura's own named effect term from the caster's raw sources (the reconcile stamps it, so
    /// the value rides the record to allies and minions). 0 when the family has no named stat or the caster
    /// has none.</summary>
    public static int PerAuraEffectPctFor(Aura aura, IReadOnlyDictionary<uint, int> sources) =>
        PerAuraEffectPctFor(aura.EffectId, sources);

    /// <summary>One aura's own named effect term from the caster's raw sources, by effect id.</summary>
    public static int PerAuraEffectPctFor(string effectId, IReadOnlyDictionary<uint, int> sources)
    {
        string family = Family(effectId);
        long effect = PerAuraEffectStats.TryGetValue(family, out uint key) ? sources.GetValueOrDefault(key) : 0;
        var table = GameData.HasFxOverlays ? AuraEffectTableFor(GameEvents.CurrentLeague()) : Volatile.Read(ref _tableEffectStats);
        if (table.TryGetValue(family, out var more))
            foreach (uint stat in more) effect += sources.GetValueOrDefault(stat);
        return ActorScale.Saturate(effect);
    }

    static IReadOnlyDictionary<string, uint[]> _tableEffectStats = new Dictionary<string, uint[]>(StringComparer.Ordinal);
    static IReadOnlyList<(string Family, string Stat)>? _loadedEffectRows;
    static StatCatalog? _loadedEffectStats;
    sealed record AuraOverlayCache(IReadOnlyList<(string Family, string Stat)> Rows, StatCatalog? Stats, IReadOnlyDictionary<string, uint[]> Table);
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<LeagueRuntime, AuraOverlayCache> _leagueAuraCache = new();
    static AuraOverlayCache? _globalAuraCache;

    static IReadOnlyDictionary<string, uint[]> BuildEffectTable(IReadOnlyList<(string Family, string Stat)> rows, StatCatalog? stats)
    {
        if (rows.Count == 0 || stats is null || stats.Names.Count == 0)
            return new Dictionary<string, uint[]>(StringComparer.Ordinal);
        return rows.Where(r => stats.Key(r.Stat) is not null)
            .GroupBy(r => r.Family, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Select(r => stats.Key(r.Stat)!.Value).ToArray(), StringComparer.Ordinal);
    }

    static IReadOnlyDictionary<string, uint[]> AuraEffectTableFor(LeagueRuntime? league)
    {
        var rows = GameData.FxAuraEffectsFor(league);
        var stats = Program.Stats;
        if (league is null)
        {
            var cached = Volatile.Read(ref _globalAuraCache);
            if (cached is not null && ReferenceEquals(cached.Rows, rows) && ReferenceEquals(cached.Stats, stats))
                return cached.Table;
            var built = BuildEffectTable(rows, stats);
            Volatile.Write(ref _globalAuraCache, new(rows, stats, built));
            return built;
        }
        if (_leagueAuraCache.TryGetValue(league, out var lCached)
            && ReferenceEquals(lCached.Rows, rows) && ReferenceEquals(lCached.Stats, stats))
            return lCached.Table;
        var lBuilt = BuildEffectTable(rows, stats);
        _leagueAuraCache.AddOrUpdate(league, new(rows, stats, lBuilt));
        return lBuilt;
    }

    /// <summary>Loads <c>fx_aura_effects</c> when game data opens or reloads: per aura/buff family, the character's
    /// stats that serve as its dedicated increased effect.</summary>
    public static void LoadEffectTable(IReadOnlyList<(string Family, string Stat)> rows)
    {
        var stats = Program.Stats;
        if (rows.Count > 0 && ReferenceEquals(Volatile.Read(ref _loadedEffectRows), rows)
            && ReferenceEquals(Volatile.Read(ref _loadedEffectStats), stats))
            return;
        var table = BuildEffectTable(rows, stats);
        Volatile.Write(ref _tableEffectStats, table);
        bool valid = rows.Count > 0 && stats is { Names.Count: > 0 };
        Volatile.Write(ref _loadedEffectRows, valid ? rows : null);
        Volatile.Write(ref _loadedEffectStats, valid ? stats : null);
        Volatile.Write(ref _globalAuraCache, null);
        _leagueAuraCache.Clear();
        if (table.Count > 0) Console.WriteLine($"[rules] {table.Count} aura(s) with an effect stat of their own from the fx tables");
    }

    /// <summary>The reservation exemption input by effect name. Preserve the derived key for mod-defined families.</summary>
    public static uint NoManaReservationStat(string effectId)
    {
        if (Program.Skills is { } skills && skills.ReservationExemptionInput(skills.EffectRow(effectId)) is uint input)
            return input;
        return Stat.Of(LegacyReservationName(effectId));
    }

    /// <summary>Mods can register a server-only Mana exemption under the historical family name.</summary>
    public static uint? RegisteredManaExemption(string effectId) => Program.Stats?.RegisteredServerId(LegacyReservationName(effectId));

    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> legacyReservationNames = new();

    static string LegacyReservationName(string effectId) => legacyReservationNames.GetOrAdd(Family(effectId), static family =>
    {
        if (family == "AspectOfTheCrab") return "crab_aspect_reserves_no_mana";
        var stat = new System.Text.StringBuilder(family.Length + 16);
        for (int i = 0; i < family.Length; i++)
        {
            char c = family[i];
            if (i > 0 && char.IsUpper(c)) stat.Append('_');
            stat.Append(char.ToLowerInvariant(c));
        }
        return stat.Append("_reserves_no_mana").ToString();
    });

    /// <summary>Pride's "more Physical Damage taken" at its minimum and maximum, scaled by aura effect.</summary>
    public static (int Min, int Max) PridePhysicalDamageTaken(Aura aura, int auraEffectPct, SkillCatalog skills,
        StatCatalog stats) =>
        (Value(skills, stats, aura, Stat.PhysicalDamageAuraNearbyEnemiesPhysicalDamageTakenPlusPct, auraEffectPct + aura.SupportEffectPct),
         Value(skills, stats, aura, Stat.PhysicalDamageAuraNearbyEnemiesPhysicalDamageTakenPlusPctMax, auraEffectPct + aura.SupportEffectPct));

    /// <summary>Pride's ramp: at least <paramref name="min"/> more Physical Damage, reaching
    /// <paramref name="max"/> after 4 seconds in the aura (linear).</summary>
    public static double PridePhysicalMore(int min, int max, double secondsInAura)
    {
        double code = min + Math.Max(0, max - min) * Math.Clamp(secondsInAura / 4.0, 0, 1);
        return !Quantities.HasOverrides ? code
            : Quantities.OfDouble("pride_physical_more", code, s_pridePhysicalMoreInputs, [min, max, secondsInAura]);
    }

    /// <summary>Blood Stance's more Physical Hit Damage taken at distance zero, scaled by aura effect.</summary>
    public static int FleshAndStonePhysicalTaken(Aura aura, int auraEffectPct, SkillCatalog skills, StatCatalog stats) =>
        Value(skills, stats, aura, Stat.FleshStoneBloodStanceEnemiesPhysicalDamageTakenWhenHitPlusPctFinalFromPlayerDistance,
            auraEffectPct + aura.SupportEffectPct);

    /// <summary>Flesh and Stone's Sand Stance: the share of an enemy hit's damage the player does not take at distance 0,
    /// scaled by <paramref name="auraEffectPct"/> (<c>BuffEffectOnSelfPlusPct</c>; generic aura effect does not apply).
    /// The hit executor scales it with the attacker's distance.</summary>
    public static int FleshAndStoneDamageReduction(Aura aura, int auraEffectPct, SkillCatalog skills, StatCatalog stats)
    {
        int value = EffectStats(aura, skills)
            .FirstOrDefault(kv => kv.Item1 == Stat.FleshStoneSandStanceDamageTakenPlusPctFinalFromDistanceFromEnemyHits).Item2;
        return (int)Math.Clamp((long)value * Math.Max(0L, 100L + auraEffectPct) / 100, int.MinValue, int.MaxValue);
    }

    public static IReadOnlyList<Aura> Restore(IEnumerable<string> saved, IEnumerable<Aura> available, CharacterStats.Pools pools, bool inTown = false)
    {
        if (inTown) return [];
        var gems = available.Where(a => Supported(a.EffectId)).GroupBy(RestoreFamily)
            .ToDictionary(g => g.Key, g => g.ToArray());
        var restored = new List<Aura>();
        foreach (string effect in saved.DistinctBy(RestoreFamily))
        {
            if (!gems.TryGetValue(RestoreFamily(effect), out var candidates)) continue;
            // Several Spellslingers run side by side: each one that fits comes back.
            Aura[] picks = effect == "Spellslinger" ? candidates
                : [candidates.FirstOrDefault(a => a.EffectId == effect) ?? candidates[0]];
            foreach (var aura in picks)
                if ((!IsAspect(aura.EffectId) || !restored.Any(a => IsAspect(a.EffectId)))
                    && RequiredMana(pools, restored.Append(aura)) <= pools.Mana
                    && RequiredLife(pools, restored.Append(aura)) < pools.Life) restored.Add(aura);
        }
        return restored;
    }

    static string RestoreFamily(Aura aura) => RestoreFamily(aura.EffectId);
    static string RestoreFamily(string effectId) =>
        StanceCatalog.IsStance(effectId) ? StanceCatalog.SourceFamily(effectId) : Family(effectId);

    /// <summary>
    /// The mana reserved by the active auras: flat reservations plus the percent reservations (permyriad) of the
    /// character's maximum mana, each reduced by mana reservation efficiency (PoB CalcPerform: divide by
    /// 1 + efficiency / 100; the final amount is rounded up to whole mana).
    /// </summary>
    public static int ReservedMana(CharacterStats.Pools pools, IEnumerable<Aura> auras)
        => Math.Min((int)pools.Mana, RequiredMana(pools, auras));

    public static int RequiredMana(CharacterStats.Pools pools, IEnumerable<Aura> auras)
        => RequiredCore(pools.Mana, pools.ManaReservationEfficiencyPct, auras, life: false, filter: true);

    public static int RequiredLife(CharacterStats.Pools pools, IEnumerable<Aura> auras)
        => RequiredCore(pools.Life, pools.LifeReservationEfficiencyPct, auras, life: true, filter: true);

    public static int Required(uint maximum, int efficiencyPct, IEnumerable<Aura> auras)
        => RequiredCore(maximum, efficiencyPct, auras, life: false, filter: false);

    public static int Required(uint maximum, int efficiencyPct, IEnumerable<Aura> auras, bool life)
        => RequiredCore(maximum, efficiencyPct, auras, life, filter: false);

    /// <summary>Reserved by placed skills (traps, mines, totems): the same per-skill rounding as auras, without the
    /// per-call LINQ iterators and Aura records a hit's resource check would otherwise build.</summary>
    public static int RequiredPlaced(CharacterStats.Pools pools, IEnumerable<PlacedSkills.Placed> placed, bool life)
    {
        bool hasOverrides = Quantities.HasOverrides;
        int efficiencyPct = life ? pools.LifeReservationEfficiencyPct : pools.ManaReservationEfficiencyPct;
        double flat = 0, percent = 0;
        foreach (var placement in placed)
        {
            if (placement.ReservesLife != life) continue;
            AddReservation(ref flat, ref percent, hasOverrides, efficiencyPct, placement.Efficiency, false,
                placement.Flat, placement.Percent);
        }
        return ReservationTotal(life ? pools.Life : pools.Mana, flat, percent, hasOverrides);
    }

    static int RequiredCore(uint maximum, int efficiencyPct, IEnumerable<Aura> auras, bool life, bool filter)
    {
        bool hasOverrides = Quantities.HasOverrides;
        double flat = 0, percent = 0;
        foreach (var aura in auras)
        {
            if (filter && (life ? !UsesLife(aura) : aura.ReservesLife)) continue;
            bool isFixed = life ? aura.FixedLifeReservation : aura.FixedManaReservation;
            var (flatCost, percentCost) = life
                ? ExplicitLife(aura) ? (aura.LifeFlat, aura.LifePercent) : (aura.ManaFlat, aura.ManaPercent)
                : (aura.ManaFlat, aura.ManaPercent);
            AddReservation(ref flat, ref percent, hasOverrides, efficiencyPct, aura.ReservationEfficiencyPct, isFixed,
                flatCost, percentCost);
        }
        return ReservationTotal(maximum, flat, percent, hasOverrides);
    }

    static void AddReservation(ref double flat, ref double percent, bool hasOverrides, int efficiencyPct,
        int reservationEfficiencyPct, bool isFixed, int flatCost, int percentCost)
    {
        double efficiency = isFixed ? 1 : Math.Max(-99L, (long)efficiencyPct + reservationEfficiencyPct) / 100.0 + 1;
        if (hasOverrides)
        {
            efficiency = Quantities.OfDouble("reservation_efficiency_factor", efficiency, s_reservationEfficiencyFactorInputs,
                [isFixed ? 1 : 0, efficiencyPct, reservationEfficiencyPct]);
            if (!(efficiency > 0)) efficiency = 0.01;
        }
        double flatTerm = Math.Round(flatCost / efficiency, MidpointRounding.AwayFromZero);
        if (hasOverrides)
            flatTerm = Quantities.OfDouble("reservation_flat_after_efficiency", flatTerm, s_reservationFlatAfterEfficiencyInputs,
                [flatCost, efficiency]);
        flat += flatTerm;
        // PoB rounds each skill's reserved percent to two decimals before summing it.
        percent += Math.Round(percentCost / 100.0 / efficiency, 2, MidpointRounding.AwayFromZero);
    }

    static int ReservationTotal(uint maximum, double flat, double percent, bool hasOverrides)
    {
        double reserved = flat + maximum * percent / 100.0;
        int code = (int)Math.Clamp(Math.Ceiling(reserved), 0, int.MaxValue);
        return !hasOverrides ? code
            : (int)Math.Clamp(Quantities.OfDouble("reservation_required_total", code, s_reservationRequiredTotalInputs,
                [flat, maximum, percent]), 0, int.MaxValue);
    }

    static bool ExplicitLife(Aura aura) => aura.LifeFlat != 0 || aura.LifePercent != 0;
    static bool UsesLife(Aura aura) => ExplicitLife(aura) || aura.ReservesLife;

    public static int UnreservedMana(CharacterStats.Pools pools, IEnumerable<Aura> auras) =>
        Math.Max(0, (int)pools.Mana - ReservedMana(pools, auras));

    /// <summary>The player stat bonuses from the active auras, scaled by generic aura effect.</summary>
    public static CharacterStats.Bonus Bonus(IEnumerable<Aura> auras, int auraEffectPct, SkillCatalog skills,
        StatCatalog stats)
    {
        int fire = 0, cold = 0, lightning = 0, chaos = 0;
        int fireMax = 0, coldMax = 0, lightningMax = 0, chaosMax = 0;
        int accuracy = 0, criticalChance = 0, attackSpeed = 0, movementSpeed = 0;
        int armour = 0, evasion = 0, energyShield = 0, armourMore = 0, evasionMore = 0, spellCrit = 0;
        int commanderSpeed = 0, commanderResistance = 0, allyFlatSpeed = 0;
        bool hasDet = false, hasGrace = false, hasZeal = false, hasDisc = false, hasPoE = false,
            hasPoF = false, hasPoI = false, hasPoL = false, hasPrec = false, hasHaste = false;
        int detArmour = int.MinValue, detArmourMore = int.MinValue;
        int graceEvasion = int.MinValue, graceEvasionMore = int.MinValue;
        int zealCrit = int.MinValue, discEs = int.MinValue, poeAll = int.MinValue;
        int pofRes = int.MinValue, pofMax = int.MinValue;
        int poiRes = int.MinValue, poiMax = int.MinValue;
        int polRes = int.MinValue, polMax = int.MinValue;
        int precAcc = int.MinValue, precCrit = int.MinValue;
        int hasteAtk = int.MinValue, hasteMove = int.MinValue;
        // Commander of Darkness: strongest speed per StatFamily, summed across distinct StatFamilies.
        // Track small inline list (rarely >10 auras) to avoid GroupBy/Dictionary allocations.
        List<(string Family, int Speed)>? commanderByFamily = null;
        foreach (var candidate in auras)
        {
            if (CommanderEligible(candidate, skills))
            {
                int cSpeed = CommanderSpeed(candidate, auraEffectPct);
                string statFam = StatFamily(candidate);
                commanderByFamily ??= [];
                bool found = false;
                for (int i = 0; i < commanderByFamily.Count; i++)
                {
                    if (commanderByFamily[i].Family == statFam)
                    {
                        if (cSpeed > commanderByFamily[i].Speed) commanderByFamily[i] = (statFam, cSpeed);
                        found = true;
                        break;
                    }
                }
                if (!found) commanderByFamily.Add((statFam, cSpeed));
                commanderResistance = Math.Max(commanderResistance, candidate.CommanderElementalResistancePct);
                allyFlatSpeed = Math.Max(allyFlatSpeed, candidate.AllyAuraAttackCastSpeedPct);
            }
            int eff = auraEffectPct + candidate.SupportEffectPct;
            switch (Family(candidate.EffectId))
            {
                case "Determination":
                    hasDet = true;
                    detArmour = Math.Max(detArmour,
                        Value(skills, stats, candidate, Stat.BasePhysicalDamageReductionRating, eff));
                    detArmourMore = Math.Max(detArmourMore,
                        Value(skills, stats, candidate, Stat.DeterminationAuraArmourPlusPctFinal, eff));
                    break;
                case "Grace":
                    hasGrace = true;
                    graceEvasion = Math.Max(graceEvasion, Value(skills, stats, candidate, Stat.BaseEvasionRating, eff));
                    graceEvasionMore = Math.Max(graceEvasionMore,
                        Value(skills, stats, candidate, Stat.GraceAuraEvasionRatingPlusPctFinal, eff));
                    break;
                case "Zealotry":
                    hasZeal = true;
                    zealCrit = Math.Max(zealCrit,
                        Value(skills, stats, candidate, Stat.SpellCriticalStrikeChancePlusPct, eff));
                    break;
                case "Discipline":
                    hasDisc = true;
                    discEs = Math.Max(discEs, Value(skills, stats, candidate, Stat.BaseMaximumEnergyShield, eff));
                    break;
                case "PurityOfElements":
                    hasPoE = true;
                    poeAll = Math.Max(poeAll, Value(skills, stats, candidate, Stat.BaseResistAllElementsPct, eff));
                    break;
                case "PurityOfFire":
                    hasPoF = true;
                    pofRes = Math.Max(pofRes, Value(skills, stats, candidate, Stat.BaseFireDamageResistancePct, eff));
                    pofMax = Math.Max(pofMax,
                        Value(skills, stats, candidate, Stat.BaseMaximumFireDamageResistancePct, eff));
                    break;
                case "PurityOfIce":
                    hasPoI = true;
                    poiRes = Math.Max(poiRes, Value(skills, stats, candidate, Stat.BaseColdDamageResistancePct, eff));
                    poiMax = Math.Max(poiMax,
                        Value(skills, stats, candidate, Stat.BaseMaximumColdDamageResistancePct, eff));
                    break;
                case "PurityOfLightning":
                    hasPoL = true;
                    polRes = Math.Max(polRes,
                        Value(skills, stats, candidate, Stat.BaseLightningDamageResistancePct, eff));
                    polMax = Math.Max(polMax,
                        Value(skills, stats, candidate, Stat.BaseMaximumLightningDamageResistancePct, eff));
                    break;
                case "Precision":
                    hasPrec = true;
                    precAcc = Math.Max(precAcc, Value(skills, stats, candidate, Stat.AccuracyRating, eff));
                    precCrit = Math.Max(precCrit,
                        Value(skills, stats, candidate, Stat.SkillBuffGrantsCriticalStrikeChancePlusPct, eff));
                    break;
                case "Haste":
                    hasHaste = true;
                    hasteAtk = Math.Max(hasteAtk,
                        Value(skills, stats, candidate, Stat.AttackSpeedPlusPctGrantedFromSkill, eff));
                    hasteMove = Math.Max(hasteMove,
                        Value(skills, stats, candidate, Stat.BaseMovementVelocityPlusPct, eff));
                    break;
            }
        }
        if (hasDet) { armour += detArmour; armourMore += detArmourMore; }
        if (hasGrace) { evasion += graceEvasion; evasionMore += graceEvasionMore; }
        if (hasZeal) { spellCrit += zealCrit; }
        if (hasDisc) { energyShield += discEs; }
        if (hasPoE) { fire += poeAll; cold += poeAll; lightning += poeAll; }
        if (hasPoF) { fire += pofRes; fireMax += pofMax; }
        if (hasPoI) { cold += poiRes; coldMax += poiMax; }
        if (hasPoL) { lightning += polRes; lightningMax += polMax; }
        if (hasPrec) { accuracy += precAcc; criticalChance += precCrit; }
        if (hasHaste) { attackSpeed += hasteAtk; movementSpeed += hasteMove; }
        if (commanderByFamily is not null)
            for (int i = 0; i < commanderByFamily.Count; i++)
                commanderSpeed += commanderByFamily[i].Speed;
        // Commander of Darkness: each eligible aura family grants the caster's speed (scaled by that aura's effect,
        // rounded down per aura), and the resistance once for any aura affecting the recipient.
        attackSpeed += commanderSpeed + allyFlatSpeed;
        fire += commanderResistance; cold += commanderResistance; lightning += commanderResistance;
        return new CharacterStats.Bonus(FireResistance: fire, ColdResistance: cold, LightningResistance: lightning,
            ChaosResistance: chaos, FireMaxResistance: fireMax, ColdMaxResistance: coldMax,
            LightningMaxResistance: lightningMax, ChaosMaxResistance: chaosMax,
            Accuracy: accuracy, CriticalStrikeChancePct: criticalChance, SpellCriticalStrikeChancePct: criticalChance + spellCrit,
            AttackSpeedPct: attackSpeed, MovementVelocityPct: movementSpeed, Armour: armour, Evasion: evasion,
            ArmourMorePct: armourMore, EvasionMorePct: evasionMore, EnergyShield: energyShield);
    }

    /// <summary>The raw keys behind Purity's resistance and maximum bonuses, for per-key dev replacements.
    /// Keep these separate from RawStats: resistance presentation already reads the completed pools.</summary>
    public static IEnumerable<(uint Key, int Value)> ResistanceStats(IEnumerable<Aura> auras, int auraEffectPct,
        SkillCatalog skills, StatCatalog stats)
    {
        foreach (var group in auras.GroupBy(StatFamily))
        {
            var aura = group.First();
            string? element = aura.EffectId switch
            {
                "PurityOfFire" => "fire", "PurityOfIce" => "cold", "PurityOfLightning" => "lightning", _ => null,
            };
            uint[] names = aura.EffectId == "PurityOfElements" ? [Stat.BaseResistAllElementsPct]
                : element is not null ? [Stat.Of($"base_{element}_damage_resistance_%"), Stat.Of($"base_maximum_{element}_damage_resistance_%")]
                : [];
            foreach (uint name in names)
                yield return (name, group.Max(a => Value(skills, stats, a, name, auraEffectPct + a.SupportEffectPct)));
        }
    }

    /// <summary>Watcher's Eye's "Damage Penetrates X% Lightning Resistance while affected by Wrath" and its Anger and
    /// Hatred forms, as the base penetration stat while that aura runs. The character's own stat, so aura effect does
    /// not scale it.</summary>
    public static IEnumerable<(uint Key, int Value)> WhileAffectedPenetration(IEnumerable<Aura> auras,
        IReadOnlyDictionary<uint, int> character, StatCatalog stats)
    {
        foreach (var aura in auras.DistinctBy(a => Family(a.EffectId)))
            if (aura.AffectsSelf && aura.EffectId switch { "Anger" => "fire", "Hatred" => "cold", "Wrath" => "lightning", _ => null } is { } element
                && stats.Key($"reduce_enemy_{element}_resistance_%_while_affected_by_{aura.EffectId.ToLowerInvariant()}") is uint from
                && stats.Key($"base_reduce_enemy_{element}_resistance_%") is uint to && character.GetValueOrDefault(from) is var value and not 0)
                yield return (to, value);
    }

    /// <summary>The flat stat bonuses from the active auras (regeneration and Haste's cast speed), scaled by aura
    /// effect. Heralds' buff stats are scaled by <paramref name="heraldEffectPct"/> instead ("X% increased Effect of
    /// Herald Buffs on you"); the character's own stat value is passed by the caller.</summary>
    public static IEnumerable<(uint Key, int Value)> RawStats(IEnumerable<Aura> auras, int auraEffectPct,
        SkillCatalog skills, StatCatalog stats, int heraldEffectPct = 0) =>
        RawStats(auras, auraEffectPct, skills, stats, heraldEffectPct, extraEffect: null);

    public static IEnumerable<(uint Key, int Value)> RawStats(IEnumerable<Aura> auras, int auraEffectPct,
        SkillCatalog skills, StatCatalog stats, int heraldEffectPct, Func<Aura, int>? extraEffect)
    {
        var result = new Dictionary<uint, int>();
        int commanderCastSpeed = 0, commanderDamage = 0, allyFlatSpeed = 0;
        foreach (var group in auras.GroupBy(StatFamily))
        {
            var family = new Dictionary<uint, int>();
            int groupCommanderSpeed = 0;
            foreach (var aura in group)
            {
                int addedEffect = ActorScale.Saturate((long)(aura.IsHerald ? heraldEffectPct : 0) + (extraEffect?.Invoke(aura) ?? 0));
                if (aura.AffectsSelf && aura.ExternalEffectPct is int external && aura.GrantedDamagePct != 0)
                {
                    double scale = Math.Max(0, 100d + external + aura.PerAuraEffectPct + addedEffect)
                        * (100d + aura.MoreEffectPct) / 10_000d;
                    int damage = (int)Math.Clamp(Math.Round(aura.GrantedDamagePct * scale, MidpointRounding.AwayFromZero),
                        int.MinValue, int.MaxValue);
                    family[Stat.DamagePlusPct] = family.TryGetValue(Stat.DamagePlusPct, out int previous)
                        ? Math.Max(previous, damage) : damage;
                }
                if (CommanderEligible(aura, skills))
                {
                    groupCommanderSpeed = Math.Max(groupCommanderSpeed, CommanderSpeed(aura, auraEffectPct));
                    commanderDamage = Math.Max(commanderDamage, aura.CommanderDamagePct);
                    allyFlatSpeed = Math.Max(allyFlatSpeed, aura.AllyAuraAttackCastSpeedPct);
                }
                switch (Family(aura.EffectId))
                {
                    case TyrantCrownAlly:
                    case TribunalAlly:
                        if (aura.SkillStats is { } itemStats)
                            foreach (var (key, value) in itemStats)
                                family[key] = Math.Max(value, family.GetValueOrDefault(key));
                        break;
                    case "AvianMightShared":
                        Add(Stat.ChanceToDealDoubleDamagePct); Add(Stat.MinionChanceToDealDoubleDamagePct);
                        if (Stat.HasAviansMight is var might) family[might] = 1;
                        break;
                    case "AvianFlightShared":
                        Add(Stat.BaseMovementVelocityPlusPct); Add(Stat.MinionMovementSpeedPlusPct);
                        if (Stat.HasAviansFlight is var flight) family[flight] = 1;
                        break;
                    case "PurityOfElements":
                        foreach (string ailment in new[] { "ignite", "freeze", "chill", "shock" })
                            if (stats.Key($"base_immune_to_{ailment}") is uint immune) family[immune] = 1;
                        family[Stat.ImmuneToScorch] = 1;
                        family[Stat.ImmuneToSap] = 1;
                        family[Stat.CannotGainBrittle] = 1;
                        break;
                    case "ArcticArmour":
                        Add(Stat.BaseImmuneToFreeze);
                        break;
                    case "TemporalRift":
                        Add(Stat.DebuffTimePassedPlusPct);
                        if (Stat.UnaffectedByTemporalChains is var temporal) family[temporal] = 1;
                        break;
                    case "SummonSkitterbots":
                        Add(Stat.SkitterbotsTrapMineDamagePlusPctFinal);
                        break;
                    case "TempestShield":
                        Add(Stat.ShieldSpellBlockPct);
                        if (Stat.BaseImmuneToShock is var shock) family[shock] = 1;
                        break;
                    case "HeraldOfAsh":
                        Add(Stat.PhysicalDamagePctToAddAsFire);
                        break;
                    case "HeraldOfIce":
                        Add(Stat.AttackMinimumAddedColdDamage); Add(Stat.AttackMaximumAddedColdDamage);
                        Add(Stat.SpellMinimumAddedColdDamage); Add(Stat.SpellMaximumAddedColdDamage);
                        break;
                    case "HeraldOfThunder":
                        Add(Stat.AttackMinimumAddedLightningDamage); Add(Stat.AttackMaximumAddedLightningDamage);
                        Add(Stat.SpellMinimumAddedLightningDamage); Add(Stat.SpellMaximumAddedLightningDamage);
                        break;
                    case "HeraldOfPurity":
                        Add(Stat.HeraldOfPurityPhysicalDamagePlusPctFinal);
                        break;
                    case "HeraldOfAgony":
                        Add(Stat.BaseChanceToPoisonOnHitPct, Stat.SkillBuffGrantsChanceToPoisonPct);
                        Add(Stat.HeraldOfAgonyPoisonDamagePlusPctFinal);
                        break;
                    case "HeraldOfTheBreach":
                        Add(Stat.DamagePlusPctFinalPerHeraldSkillAffectingYou, Stat.SkillBuffGrantsDamagePlusPctFinalPerHeraldSkillAffectingYou);
                        family[Stat.AffectedByHeraldOfTheBreach] = 1;
                        break;
                    case "Anger":
                        Add(Stat.AttackMinimumAddedFireDamage); Add(Stat.AttackMaximumAddedFireDamage);
                        Add(Stat.SpellMinimumAddedFireDamage); Add(Stat.SpellMaximumAddedFireDamage);
                        break;
                    case "Hatred":
                        Add(Stat.PhysicalDamagePctToAddAsCold);
                        break;
                    case "Wrath":
                        Add(Stat.AttackMinimumAddedLightningDamage); Add(Stat.AttackMaximumAddedLightningDamage);
                        Add(Stat.WrathAuraSpellLightningDamagePlusPctFinal);
                        break;
                    case "Envy":
                        Add(Stat.AttackMinimumAddedChaosDamage); Add(Stat.AttackMaximumAddedChaosDamage);
                        Add(Stat.SpellMinimumAddedChaosDamage); Add(Stat.SpellMaximumAddedChaosDamage);
                        break;
                    case "Zealotry":
                        Add(Stat.SpellDamageAuraSpellDamagePlusPctFinal);
                        Add(Stat.SpellCriticalStrikeChancePlusPct);
                        Add(Stat.CreateConsecratedGroundOnHitPctVsRareOrUniqueEnemy);
                        break;
                    case "Precision":
                        Add(Stat.CriticalStrikeChancePlusPct, Stat.SkillBuffGrantsCriticalStrikeChancePlusPct);
                        break;
                    case "Malevolence":
                        Add(Stat.DeliriumAuraDamageOverTimePlusPctFinal);
                        Add(Stat.SkillEffectDurationPlusPct, Stat.DeliriumSkillEffectDurationPlusPct);
                        break;
                    case "Discipline":
                        Add(Stat.BaseMaximumEnergyShield);
                        Add(Stat.EnergyShieldRechargeRatePlusPct);
                        break;
                    case "Clarity":
                        Add(Stat.BaseManaRegenerationRatePerMinute);
                        break;
                    case "Vitality":
                        Add(Stat.BaseLifeRegenerationRatePerMinute);
                        break;
                    case "Haste":
                        Add(Stat.CastSpeedPlusPct, Stat.CastSpeedPlusPctGrantedFromSkill);
                        break;
                    case "BloodAndSand" or "BloodStance" or "SandStance" or "FleshAndStone":
                        if ((aura.Stance == "Sand" ? Stat.InSandStance : Stat.InBloodStance) is var stanceKey)
                            result[stanceKey] = 1;
                        break;
                }

            // Only size inputs compose here; this does not activate or add any aura.
            var effectStats = EffectStats(aura, skills);
            foreach (uint key in ActorScale.Inputs)
            {
                var source = effectStats.FirstOrDefault(s => s.Item1 == key);
                if (source.Item1 != key) continue; // Preserve present zero limits as well as nonzero size sources.
                int value = Value(skills, stats, aura, key, auraEffectPct + aura.SupportEffectPct);
                result[key] = ActorScale.Add(key, result.GetValueOrDefault(key), value);
            }

                void Add(uint name, uint? source = null)
                {
                    if (!(name is var key)) return;
                    int value = Value(skills, stats, aura, source ?? name, auraEffectPct + aura.SupportEffectPct, addedEffect);
                    family[key] = family.TryGetValue(key, out int previous) ? Math.Max(previous, value) : value;
                }
            }
            foreach (var (key, value) in family) result[key] = ActorScale.Add(key, result.GetValueOrDefault(key), value);
            commanderCastSpeed += groupCommanderSpeed;
        }
        // Commander of Darkness: the speed per eligible aura family (as in Bonus) reaches cast speed here, and the
        // damage (and Loyalty flat ally speed) once for any aura affecting the recipient, unscaled by aura effect.
        int totalCastSpeed = ActorScale.Saturate((long)commanderCastSpeed + allyFlatSpeed);
        if (totalCastSpeed != 0)
            result[Stat.CastSpeedPlusPct] = ActorScale.Add(Stat.CastSpeedPlusPct, result.GetValueOrDefault(Stat.CastSpeedPlusPct), totalCastSpeed);
        if (commanderDamage != 0)
            result[Stat.DamagePlusPct] = ActorScale.Add(Stat.DamagePlusPct, result.GetValueOrDefault(Stat.DamagePlusPct), commanderDamage);
        return result.Select(kv => (kv.Key, kv.Value));
    }

    /// <summary>Whether an aura carries Commander of Darkness grants: an aura skill (<see cref="SkillCatalog.IsAura"/>)
    /// that affects you and allies, excluding enemy-affecting auras (<c>AuraAffectsEnemies</c>: Pride, Flesh and Stone,
    /// Summon Skitterbots, mines) and hexes. Heralds and Aspects are not aura skills.</summary>
    public static bool CommanderEligible(Aura aura, SkillCatalog skills) =>
        aura.EffectId == CommanderProximity
        || skills.IsAura(aura.Effect) && !skills.HasType(aura.Effect, "AuraAffectsEnemies") && !CurseCatalog.Hex(aura.EffectId);

    /// <summary>One aura's Commander of Darkness speed grant: the caster's stamped value, scaled by that aura's
    /// own effect (its ExternalEffectPct, else the caller's aura effect plus the aura's support effect, plus its
    /// per-aura effect stat, as <see cref="Value"/> reads them) and rounded down, per aura. Call only for an
    /// eligible aura.</summary>
    static int CommanderSpeed(Aura aura, int auraEffectPct)
    {
        int effect = (aura.ExternalEffectPct ?? auraEffectPct + aura.SupportEffectPct) + aura.PerAuraEffectPct;
        int value = Math.Max(0, aura.CommanderAttackCastSpeedPct);
        int code = (int)Math.Clamp((decimal)value * Math.Max(0, 100 + effect)
            * (100 + aura.MoreEffectPct) * (100 + aura.SecondaryMoreEffectPct) / 1_000_000m, 0, int.MaxValue);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(Quantities.Of("aura_commander_speed", code, s_auraCommanderSpeedInputs,
                [aura.CommanderAttackCastSpeedPct, effect, aura.MoreEffectPct, aura.SecondaryMoreEffectPct]), 0m, int.MaxValue);
    }

    private static int Value(SkillCatalog skills, StatCatalog stats, Aura aura, uint name, int auraEffectPct,
        int extraEffectPct = 0)
    {
        if (!(name is var key)) return 0;
        // Generic aura effect (ExternalEffectPct / player auraEffectPct) scales Aura skills only; dedicated
        // per-skill buff effect stats (PerAuraEffectPct from fx_aura_effects and caller extraEffectPct) always apply.
        auraEffectPct = skills.IsAura(aura.Effect) ? (aura.ExternalEffectPct ?? auraEffectPct) : 0;
        auraEffectPct += aura.PerAuraEffectPct + extraEffectPct;
        int value = EffectStats(aura, skills).FirstOrDefault(kv => kv.Item1 == key).Item2;
        // PoB ModStore.ScaleAddList truncates these integer defence-aura and herald buff stats before character-wide scaling.
        // Decimal preserves the exact hundredths from the integer aura-effect percentage.
        if (aura.IsHerald || Family(aura.EffectId) is "Discipline" or "Determination" or "Grace" or "TempestShield")
        {
            int defCode = (int)Math.Clamp(decimal.Truncate(value * Math.Max(0m, 100m + auraEffectPct)
                * (100 + aura.MoreEffectPct) * (100m + aura.SecondaryMoreEffectPct) / 1_000_000m), int.MinValue, int.MaxValue);
            return !Quantities.HasOverrides ? defCode
                : (int)Math.Clamp(Quantities.Of("aura_defence_scaled_stat", defCode, s_auraDefenceScaledStatInputs,
                    [value, auraEffectPct, aura.MoreEffectPct, aura.SecondaryMoreEffectPct]), int.MinValue, int.MaxValue);
        }
        double moreFactor = aura.SecondaryMoreEffectPct == 0
            ? (100 + aura.MoreEffectPct) / 10_000.0
            : (100 + aura.MoreEffectPct) * (100 + aura.SecondaryMoreEffectPct) / 1_000_000.0;
        int genCode = (int)Math.Clamp(Math.Round(value * (double)Math.Max(0, 100 + auraEffectPct)
            * moreFactor, MidpointRounding.AwayFromZero), int.MinValue, int.MaxValue);
        return !Quantities.HasOverrides ? genCode
            : (int)Math.Clamp(Quantities.OfDouble("aura_general_scaled_stat", genCode, s_auraGeneralScaledStatInputs,
                [value, auraEffectPct, aura.MoreEffectPct, aura.SecondaryMoreEffectPct]), int.MinValue, int.MaxValue);
    }

    /// <summary>Boolean/flag buff stats granted by auras (e.g. Purity of Elements ailment immunities) that must not
    /// be multiplied by aura effect.</summary>
    public static bool IsNonScalingBuffStat(uint stat) => stat is
        Stat.BaseImmuneToIgnite or Stat.BaseImmuneToFreeze or Stat.BaseImmuneToChill or Stat.BaseImmuneToShock
        or Stat.ImmuneToScorch or Stat.ImmuneToSap or Stat.CannotGainBrittle or Stat.UnaffectedByTemporalChains
        or Stat.InSandStance or Stat.InBloodStance;

    /// <summary>Scales an aura stat value by <paramref name="auraEffectPct"/>, matching <see cref="Value"/> rounding
    /// (truncate for defence auras and heralds, away-from-zero rounding otherwise).</summary>
    public static int ScaleAuraStat(string effectId, uint stat, int value, int auraEffectPct)
    {
        if (auraEffectPct == 0 || value == 0 || IsNonScalingBuffStat(stat)) return value;
        string family = Family(effectId);
        if (family is "Discipline" or "Determination" or "Grace" or "TempestShield"
            || family.StartsWith("Herald", StringComparison.Ordinal))
        {
            int defCode = (int)Math.Clamp(decimal.Truncate(value * Math.Max(0m, 100m + auraEffectPct) / 100m), int.MinValue, int.MaxValue);
            return !Quantities.HasOverrides ? defCode
                : (int)Math.Clamp(Quantities.Of("aura_defence_scaled_stat", defCode, s_auraDefenceScaledStatInputs,
                    [value, auraEffectPct, 0, 0]), int.MinValue, int.MaxValue);
        }
        int genCode = (int)Math.Clamp(Math.Round(value * Math.Max(0, 100 + auraEffectPct) / 100.0, MidpointRounding.AwayFromZero),
            int.MinValue, int.MaxValue);
        return !Quantities.HasOverrides ? genCode
            : (int)Math.Clamp(Quantities.OfDouble("aura_general_scaled_stat", genCode, s_auraGeneralScaledStatInputs,
                [value, auraEffectPct, 0, 0]), int.MinValue, int.MaxValue);
    }

    /// <summary>Scales a shared aura's <see cref="CharacterStats.Bonus"/> pool fields by <paramref name="auraEffectPct"/>.</summary>
    public static CharacterStats.Bonus ScaleAuraPoolBonus(string effectId, CharacterStats.Bonus bonus, int auraEffectPct)
    {
        if (auraEffectPct == 0) return bonus;
        bool truncate = Family(effectId) is "Discipline" or "Determination" or "Grace" or "TempestShield";
        int S(int v) => v == 0 ? 0 : truncate
            ? (int)Math.Clamp(decimal.Truncate(v * Math.Max(0m, 100m + auraEffectPct) / 100m), int.MinValue, int.MaxValue)
            : (int)Math.Clamp(Math.Round(v * Math.Max(0, 100 + auraEffectPct) / 100.0, MidpointRounding.AwayFromZero), int.MinValue, int.MaxValue);
        long SL(long v) => v == 0 ? 0 : truncate
            ? (long)decimal.Truncate(v * Math.Max(0m, 100m + auraEffectPct) / 100m)
            : (long)Math.Round(v * Math.Max(0, 100 + auraEffectPct) / 100.0, MidpointRounding.AwayFromZero);
        decimal SD(decimal v) => v == 0 ? 0 : truncate
            ? decimal.Truncate(v * Math.Max(0m, 100m + auraEffectPct) / 100m)
            : Math.Round(v * Math.Max(0m, 100m + auraEffectPct) / 100m, MidpointRounding.AwayFromZero);

        long crit = SL(bonus.CriticalStrikeChancePct);
        long spellOnlyCrit = SL(bonus.SpellCriticalStrikeChancePct - bonus.CriticalStrikeChancePct);
        return bonus with
        {
            FireResistance = S(bonus.FireResistance),
            ColdResistance = S(bonus.ColdResistance),
            LightningResistance = S(bonus.LightningResistance),
            ChaosResistance = S(bonus.ChaosResistance),
            FireMaxResistance = S(bonus.FireMaxResistance),
            ColdMaxResistance = S(bonus.ColdMaxResistance),
            LightningMaxResistance = S(bonus.LightningMaxResistance),
            ChaosMaxResistance = S(bonus.ChaosMaxResistance),
            Accuracy = SL(bonus.Accuracy),
            CriticalStrikeChancePct = crit,
            SpellCriticalStrikeChancePct = crit + spellOnlyCrit,
            AttackSpeedPct = S(bonus.AttackSpeedPct),
            MovementVelocityPct = S(bonus.MovementVelocityPct),
            Armour = SD(bonus.Armour),
            Evasion = SD(bonus.Evasion),
            ArmourMorePct = SD(bonus.ArmourMorePct),
            EvasionMorePct = SD(bonus.EvasionMorePct),
            EnergyShield = S(bonus.EnergyShield),
        };
    }

    /// <summary>Adds the aura-contributed fields of <paramref name="b"/> onto <paramref name="a"/>.</summary>
    public static CharacterStats.Bonus CombineAuraPoolBonuses(CharacterStats.Bonus a, CharacterStats.Bonus b) => a with
    {
        FireResistance = a.FireResistance + b.FireResistance,
        ColdResistance = a.ColdResistance + b.ColdResistance,
        LightningResistance = a.LightningResistance + b.LightningResistance,
        ChaosResistance = a.ChaosResistance + b.ChaosResistance,
        FireMaxResistance = a.FireMaxResistance + b.FireMaxResistance,
        ColdMaxResistance = a.ColdMaxResistance + b.ColdMaxResistance,
        LightningMaxResistance = a.LightningMaxResistance + b.LightningMaxResistance,
        ChaosMaxResistance = a.ChaosMaxResistance + b.ChaosMaxResistance,
        Accuracy = a.Accuracy + b.Accuracy,
        CriticalStrikeChancePct = a.CriticalStrikeChancePct + b.CriticalStrikeChancePct,
        SpellCriticalStrikeChancePct = a.SpellCriticalStrikeChancePct + b.SpellCriticalStrikeChancePct,
        AttackSpeedPct = a.AttackSpeedPct + b.AttackSpeedPct,
        MovementVelocityPct = a.MovementVelocityPct + b.MovementVelocityPct,
        Armour = a.Armour + b.Armour,
        Evasion = a.Evasion + b.Evasion,
        ArmourMorePct = a.ArmourMorePct + b.ArmourMorePct,
        EvasionMorePct = a.EvasionMorePct + b.EvasionMorePct,
        EnergyShield = (int)Math.Clamp((long)a.EnergyShield + b.EnergyShield, int.MinValue, int.MaxValue),
    };

    static IReadOnlyList<(uint Key, int Value)> EffectStats(Aura aura, SkillCatalog skills) =>
        aura.SkillStats ?? skills.EffectStats(aura.Effect, aura.Level, aura.Quality);
}
