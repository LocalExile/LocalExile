using GameServer.Core.World;


/// <summary>
/// The Offence tab's damaging-ailment rows (issue #75): Bleeding, Ignite and Poison damage per second from a hit of
/// one context (main hand, off hand, spell, secondary), from hits and from critical strikes, as the per-minute
/// minimum and maximum the client divides by 60. The client derives none of them (11-skills.md §4).
/// <para>
/// An ailment's base is the hit's damage of the ailment's type(s) after conversion, before the hit-only modifiers:
/// bleed the physical damage (70% per second, <see cref="Ailments"/>), ignite the fire damage (90%), poison the
/// physical and chaos damage (30%). Each converted portion keeps the increases of every type it visited, as the hit
/// itself does (<see cref="PlayerHitDamage"/>), plus the ailment's own buckets: generic damage, damage over time
/// (generic and the ailment type's), "Damage with Ailments", "Bleeding / Burning / Ignite / Poison Damage", the
/// elemental increase for ignite, then the damage-over-time multipliers (generic, the ailment type's, for ailments, the
/// ailment's own, and for critical strikes <c>critical_ailment_dot_multiplier_+</c> and the ailment's: ailments inflicted
/// by critical strikes gain nothing else from the critical multiplier), the Frenzy Charges' more multiplier, the
/// supports' (<see cref="SupportMore"/>) and Crimson Dance's 50% less bleeding.
/// Modifiers to hits (attack, spell, melee, area and projectile damage) never reach an ailment (wiki Ignite and
/// Bleeding); pinned PoB CalcOffence (16de4b82) builds the bleed, poison and ignite configs without those flags.
/// Conditional sources, "as though dealing more" and the moving bleed bonus (a monster's, MonsterBleeds) are not here.
/// </para>
/// The "from only Chaos Damage" poison rows (<c>_to_always_deal_</c>) show the poison the chaos portion alone deals,
/// when a "Chaos Damage has a chance to Poison" source is present.
/// </summary>
public static class AilmentPanelStats
{
    static readonly string[] BaseDpsInputs = ["raw_damage", "share_percent", "more_factor"],
        DotMultiplierInputs = ["perfect_agony", "crit_multi_plus", "dot_multi_sum"],
        PerMinuteInputs = ["per_second"];
    /// <summary>The hit's context: which rows it fills (<paramref name="Hand"/>: main_hand, off_hand, spell,
    /// secondary), whether it is a spell and whether it is a melee hit. <paramref name="Skill"/> is the hit
    /// ActiveSkills Id (<c>artillery_ballista</c>) for the stats a Crucible tree names after one skill
    /// (<see cref="SkillPoisonStats"/>); null leaves them out, as they name no skill then.</summary>
    public readonly record struct Context(string Hand, bool Spell, bool Melee = false, string? Skill = null)
    {
        public long PoisonOnlyIncrease { get; init; }
        internal DamageType? AilmentSourceType { get; init; }
        internal int PoisonDotMultiplierPlus { get; init; }
        public bool Attack => Hand is "main_hand" or "off_hand";
        public IReadOnlyDictionary<uint, int>? WeaponStats { get; init; }
        public bool Dead { get; init; }
        internal bool TargetBleeding { get; init; }
        internal bool AllDamageWithTriggeredSpell { get; init; }
        public bool CapturePoisonAgainstVines { get; init; }
        internal bool PoisonTargetConditionsKnown { get; init; }
        internal bool TriggeredSpell { get; init; }
        public HitIncreases TargetIncreases { get; init; }
        public int BleedIncreased { get; init; }
        public int BleedMorePct { get; init; }
        public int BleedDotMultiplierPlus { get; init; }
        public int IgniteIncreased { get; init; }
        public bool Prismatic { get; init; }
    }

    public const int BleedPercent = 70, IgnitePercent = 90, PoisonPercent = 30;
    static readonly DamageType[][] ElementalIgniteSources =
    [
        [DamageType.Fire], [DamageType.Fire, DamageType.Cold],
        [DamageType.Fire, DamageType.Lightning], [DamageType.Fire, DamageType.Cold, DamageType.Lightning],
    ];
    static readonly DamageType[] DefaultPoisonSources = [DamageType.Physical, DamageType.Chaos];

    static readonly uint[] TypeDamageStats =
    [
        Stat.Of("physical_damage_+%"), Stat.Of("lightning_damage_+%"), Stat.Of("cold_damage_+%"),
        Stat.Of("fire_damage_+%"), Stat.Of("chaos_damage_+%"),
    ];
    static readonly uint[] TypeDamageOverTimeStats =
    [
        Stat.Of("physical_damage_over_time_+%"), Stat.Of("lightning_damage_over_time_+%"), Stat.Of("cold_damage_over_time_+%"),
        Stat.Of("fire_damage_over_time_+%"), Stat.Of("chaos_damage_over_time_+%"),
    ];
    static readonly uint[] TypeDotMultiplierStats =
    [
        Stat.Of("physical_dot_multiplier_+"), Stat.Of("lightning_dot_multiplier_+"), Stat.Of("cold_dot_multiplier_+"),
        Stat.Of("fire_dot_multiplier_+"), Stat.Of("chaos_dot_multiplier_+"),
    ];
    static readonly uint BleedingDotMultiplierStat = Stat.Of("bleeding_dot_multiplier_+"),
        IgniteDotMultiplierStat = Stat.Of("ignite_dot_multiplier_+"),
        PoisonDotMultiplierStat = Stat.Of("poison_dot_multiplier_+"),
        CriticalBleedingDotMultiplierStat = Stat.Of("critical_bleeding_dot_multiplier_+"),
        CriticalIgniteDotMultiplierStat = Stat.Of("critical_ignite_dot_multiplier_+"),
        CriticalPoisonDotMultiplierStat = Stat.Of("critical_poison_dot_multiplier_+");
    static readonly System.Collections.Concurrent.ConcurrentDictionary<(string Hand, string Ailment, bool Critical, bool Maximum, bool ChaosOnly), uint> RowStatIds = new();
    static readonly uint[] PrecomputedRowStats = BuildPrecomputedRowStats();
    static readonly uint[] MainHandRows = BuildHandRows("main_hand"),
        OffHandRows = BuildHandRows("off_hand"),
        SpellRows = BuildHandRows("spell"),
        SecondaryRows = BuildHandRows("secondary");

    static uint[] BuildPrecomputedRowStats()
    {
        string[] hands = ["main_hand", "off_hand", "spell", "secondary"];
        string[] ailments = ["bleeding", "ignite", "poison"];
        var arr = new uint[4 * 3 * 8];
        for (int h = 0; h < 4; h++)
            for (int a = 0; a < 3; a++)
            {
                if (a == 0 && h >= 2) continue;
                for (int c = 0; c < 2; c++)
                    for (int m = 0; m < 2; m++)
                        for (int ch = 0; ch < 2; ch++)
                        {
                            if (ch != 0 && a != 2) continue;
                            arr[(h * 3 + a) * 8 + (c << 2) + (m << 1) + ch] =
                                Stat.Of($"{(m != 0 ? "maximum" : "minimum")}_{ailments[a]}_damage_to_{(ch != 0 ? "always_" : "")}deal_per_minute_from_{(c != 0 ? "critical" : "non_critical")}_{hands[h]}_damage");
                        }
            }
        return arr;
    }

    static uint[] BuildHandRows(string hand)
    {
        var list = new List<uint>(16);
        foreach (string ailment in new[] { "bleeding", "ignite", "poison" })
        {
            if (ailment == "bleeding" && hand is not ("main_hand" or "off_hand")) continue;
            foreach (string kind in new[] { "non_critical", "critical" })
                foreach (string bound in new[] { "minimum", "maximum" })
                {
                    list.Add(Stat.Of($"{bound}_{ailment}_damage_to_deal_per_minute_from_{kind}_{hand}_damage"));
                    if (ailment == "poison") list.Add(Stat.Of($"{bound}_poison_damage_to_always_deal_per_minute_from_{kind}_{hand}_damage"));
                }
        }
        return [.. list];
    }

    static uint RowStat(string hand, string ailment, bool critical, bool maximum, bool chaosOnly = false)
    {
        int h = hand switch { "main_hand" => 0, "off_hand" => 1, "spell" => 2, "secondary" => 3, _ => -1 };
        int a = ailment switch { "bleeding" => 0, "ignite" => 1, "poison" => 2, _ => -1 };
        if (h >= 0 && a >= 0)
        {
            uint id = PrecomputedRowStats[(h * 3 + a) * 8 + (critical ? 4 : 0) + (maximum ? 2 : 0) + (chaosOnly ? 1 : 0)];
            if (id != 0) return id;
        }
        var key = (hand, ailment, critical, maximum, chaosOnly);
        if (RowStatIds.TryGetValue(key, out uint found)) return found;
        string name = $"{(maximum ? "maximum" : "minimum")}_{ailment}_damage_to_{(chaosOnly ? "always_" : "")}deal_per_minute_from_{(critical ? "critical" : "non_critical")}_{hand}_damage";
        return RowStatIds.GetOrAdd(key, _ => Stat.Of(name));
    }

    static uint AilmentDotMultiplierStat(string ailment, bool critical) => (ailment, critical) switch
    {
        ("bleeding", false) => BleedingDotMultiplierStat,
        ("ignite", false) => IgniteDotMultiplierStat,
        ("poison", false) => PoisonDotMultiplierStat,
        ("bleeding", true) => CriticalBleedingDotMultiplierStat,
        ("ignite", true) => CriticalIgniteDotMultiplierStat,
        _ => CriticalPoisonDotMultiplierStat,
    };

    /// <summary>A support's more multiplier that reaches ailments: the damage type the portion or the ailment needs
    /// (<see cref="DamageTypeHistory.None"/>: any), the ailments it is limited to, and whether only ailments from melee
    /// hits or attacks get it.</summary>
    readonly record struct More(uint Stat, DamageTypeHistory Type = DamageTypeHistory.None, string[]? Only = null,
        bool MeleeHit = false, bool Attack = false);

    // PoB 16de4b82 sup_*.lua: the support more multipliers with no Hit, Attack, Spell, Melee, Area or Projectile flag
    // (GemSupportDamage applies those to the hit, with the generic and typed ones here).
    static readonly More[] SupportMore =
    [
        new(Stat.UniqueReplicaTheStampedeTravelSocketedSkillDamagePlusPctFinal),
        new(Stat.ActiveSkillAilmentDamagePlusPctFinal), new(Stat.UniqueRingSupportEffectDamagePlusPctFinal),
        new(Stat.DoedreAuraDamagePlusPctFinal), new(Stat.CastOnDamageTakenDamagePlusPctFinal),
        new(Stat.CoveredInSpidersDamagePlusPctFinal),
        new(Stat.SupportCastWhileChannellingTriggeredSkillDamagePlusPctFinal),
        new(Stat.SupportDivineCryDamagePlusPctFinal),
        new(Stat.SupportManaforgedArrowsDamagePlusPctFinal),
        new(Stat.SupportEchoDamagePlusPctFinal), new(Stat.SupportReducedDurationDamagePlusPctFinal),
        new(Stat.SupportSpiritStrikeDamagePlusPctFinal), new(Stat.SupportStormBarrierDamagePlusPctFinal),
        new(Stat.SupportPureShockDamagePlusPctFinal), new(Stat.SupportBloodThirstDamagePlusPctFinal),
        new(Stat.SupportSpellCascadeDamagePlusPctFinal), new(Stat.SupportBarrageDamagePlusPctFinal),
        new(Stat.SupportRainProjectileDamagePlusPctFinal),
        new(Stat.SupportTrapDamagePlusPctFinal), new(Stat.SupportTrapAndMineDamagePlusPctFinal),
        new(Stat.SupportClustertrapDamagePlusPctFinal), new(Stat.SupportMultithrowDamagePlusPctFinal),
        new(Stat.SupportGemMineDamagePlusPctFinal), new(Stat.SupportRemoteMine2DamagePlusPctFinal),
        new(Stat.SupportLocusMineDamagePlusPctFinal), new(Stat.SupportAdditionalTotemDamagePlusPctFinal),
        new(Stat.SupportFocusedBallistaTotemDamagePlusPctFinal), new(Stat.SupportCrabTotemDamagePlusPctFinal),
        new(Stat.SupportBetterAilmentsAilmentDamagePlusPctFinal), new(Stat.SupportUnboundAilmentsAilmentDamagePlusPctFinal),
        new(Stat.SupportEfficacyDamageOverTimePlusPctFinal), new(Stat.SupportRapidDecayDamageOverTimePlusPctFinal),
        new(Stat.EssenceSupportDamageOverTimePlusPctFinal),
        new(Stat.TricksterDamageOverTimePlusPctFinal),
        new(Stat.DebilitateDamagePlusPctFinal), new(Stat.SappedDamagePlusPctFinal),
        new(Stat.SupportBrutalityPhysicalDamagePlusPctFinal, DamageTypeHistory.Physical),
        new(Stat.SupportMaimChancePhysicalDamagePlusPctFinal, DamageTypeHistory.Physical),
        new(Stat.SupportVoidManipulationChaosDamagePlusPctFinal, DamageTypeHistory.Chaos),
        new(Stat.SupportBonechillColdDamagePlusPctFinal, DamageTypeHistory.Cold),
        new(Stat.SupportChanceToIgniteFireDamagePlusPctFinal, DamageTypeHistory.Fire),
        new(Stat.SupportGemElementalDamagePlusPctFinal, DamageTypeHistory.Elemental),
        new(Stat.EssenceSupportElementalDamagePlusPctFinal, DamageTypeHistory.Elemental),
        new(Stat.SupportAttackSkillsElementalDamagePlusPctFinal, DamageTypeHistory.Elemental, Attack: true),
        new(Stat.WarBannerPhysicalDamagePlusPctFinalWithMeleeSkills, DamageTypeHistory.Physical, Only: ["bleeding"],
            MeleeHit: true, Attack: true),
        new(Stat.SupportChanceToBleedBleedingDamagePlusPctFinal, Only: ["bleeding"]),
        new(Stat.SupportPhysChaosProjectilePhysicalDamageOverTimePlusPctFinal, Only: ["bleeding"]),
        new(Stat.SupportDebilitatePoisonDamagePlusPctFinal, Only: ["poison"]),
        new(Stat.SupportLethalDosePoisonDamagePlusPctFinal, Only: ["poison"]),
        new(Stat.SupportPhysChaosProjectileChaosDamageOverTimePlusPctFinal, Only: ["poison"]),
        new(Stat.CrueltyDamageOverTimePlusPctFinal),
        new(Stat.SupportIgniteProlifIgniteDamagePlusPctFinal, Only: ["ignite"]),
        new(Stat.SupportBurningDamagePlusPctFinal, Only: ["ignite"]),
        new(Stat.SupportMeleePhysicalDamagePoisonAndBleedingDamagePlusPctFinalFromMeleeHits, Only: ["bleeding", "poison"],
            MeleeHit: true),
        new(Stat.SupportFortifyAilmentDamagePlusPctFinalFromMeleeHits, MeleeHit: true),
    ];

    public static List<(uint Stat, int Value)> Compute(Context context, DamagePacket raw, DamageConversion conversion,
        Func<uint, int> get, long additionalIncreased = 0) =>
        Compute(context, raw, conversion, get, additionalIncreased, igniteOnly: false);

    public static List<(uint Stat, int Value)> Ignite(Context context, DamagePacket raw, DamageConversion conversion,
        Func<uint, int> get, long additionalIncreased) =>
        Compute(context, raw, conversion, get, additionalIncreased, igniteOnly: true);

    static List<(uint Stat, int Value)> Compute(Context context, DamagePacket raw, DamageConversion conversion,
        Func<uint, int> get, long additionalIncreased, bool igniteOnly)
    {
        get = WeaponAttributeDamage.Read(context.Attack && !context.Spell && WeaponAttributeDamage.Armed(
            get(context.Hand == "off_hand" ? Stat.OffHandWeaponType : Stat.MainHandWeaponType)), get);
        var rows = new List<(uint, int)>(16);
        var moreBuffer = new List<More>(16);
        var paths = conversion.Trace(raw);
        double more = Game.DotSupportMore(get) * ChargeEffects.DamageMore(get, context.Spell, ailment: true)
            * DamageStats.ElementalMore(get(Stat.EnfeebleDamagePlusPctFinal));
        int DamageRow(double damage, int percent)
        {
            double dps = damage * percent / 100d * more;
            if (Quantities.HasOverrides)
                dps = Quantities.OfDouble("ailment_panel_base_dps", dps, BaseDpsInputs, [damage, percent, more]);
            return PerMinute(dps);
        }

        if (context.TriggeredSpell) more *= Game.TriggerbotsDamageFactor(get);
        void Add(string ailment, DamageType ailmentType, DamageType[] sources, int percent, bool chaosOnly = false)
        {
            for (int ic = 0; ic < 2; ic++)
            {
                bool critical = ic != 0;
                long increased = additionalIncreased + (ailment == "poison" ? context.PoisonOnlyIncrease : 0);
                var (min, max) = Range(paths, ailment, sources, ailmentType, context, get, critical, increased, moreBuffer);
                rows.Add((RowStat(context.Hand, ailment, critical, false, chaosOnly), DamageRow(min, percent)));
                rows.Add((RowStat(context.Hand, ailment, critical, true, chaosOnly), DamageRow(max, percent)));
            }
        }
        bool tinctureWeapon = context.Attack && !context.Spell && get(Stat.TinctureApplied) != 0;
        if (context.Attack && !igniteOnly) Add("bleeding", DamageType.Physical, [DamageType.Physical], BleedPercent);
        DamageType[] ignite = MonsterElementalAilments.AllDamageCan("ignite", get)
            || tinctureWeapon && get(Stat.AllDamageWithTincturedWeaponsCanIgnite) != 0
            ? DamageTypes.ConversionOrder
            : ElementalIgniteSources[(MonsterIgnites.ColdIgniteAllowed(get) ? 1 : 0)
                | (MonsterIgnites.LightningIgniteAllowed(get) ? 2 : 0)];
        if (!MonsterIgnites.FireIgniteAllowed(get)) ignite = [.. ignite.Where(type => type != DamageType.Fire)];
        if (get(Stat.BasePhysicalDamageCanIgnite) != 0 && Array.IndexOf(ignite, DamageType.Physical) < 0)
            ignite = [.. ignite, DamageType.Physical];
        if ((get(Stat.ChaosDamageCanIgniteChillAndShock) != 0 || get(Stat.BaseChaosDamageCanIgnite) != 0)
            && Array.IndexOf(ignite, DamageType.Chaos) < 0)
            ignite = [.. ignite, DamageType.Chaos];
        Add("ignite", DamageType.Fire, ignite, IgnitePercent);
        if (igniteOnly) return rows;
        DamageType[] poison;
        if (get(Stat.AllDamageCanPoison) != 0
            || context.AllDamageWithTriggeredSpell
            || context.Skill is not null && SkillPoisonStats.Of(context.Skill, get).AllDamage
            || context.Attack && (context.WeaponStats?.GetValueOrDefault(Stat.LocalAllDamageCanPoison) ?? 0) != 0
            || tinctureWeapon && get(Stat.AllDamageWithTincturedWeaponsCanPoison) != 0)
            poison = DamageTypes.ConversionOrder;
        else
        {
            bool fireCanPoison = get(Stat.BaseFireDamageCanPoison) != 0;
            bool coldCanPoison = get(Stat.BaseColdDamageCanPoison) != 0;
            bool lightningCanPoison = get(Stat.BaseLightningDamageCanPoison) != 0;
            if (!fireCanPoison && !coldCanPoison && !lightningCanPoison) poison = DefaultPoisonSources;
            else
            {
                var poisonTypes = new List<DamageType>(5) { DamageType.Physical };
                if (fireCanPoison) poisonTypes.Add(DamageType.Fire);
                if (coldCanPoison) poisonTypes.Add(DamageType.Cold);
                if (lightningCanPoison) poisonTypes.Add(DamageType.Lightning);
                poisonTypes.Add(DamageType.Chaos);
                poison = [.. poisonTypes];
            }
        }
        var limits = MonsterPoisons.SourceLimits.Read(get);
        poison = limits.Filter(poison);
        Add("poison", DamageType.Chaos, poison, PoisonPercent);
        if (context.CapturePoisonAgainstVines)
        {
            bool vines = get(Stat.UniqueBootsAllDamageInflictsPoisonAgainstEnemiesWithAtLeastXGraspingVines) > 0;
            var vineSources = vines ? limits.Filter(DamageTypes.ConversionOrder) : null;
            if (vineSources is not null) AddContactPoison(vineSources, context, 0, vines: true);
            if (!context.PoisonTargetConditionsKnown)
            {
                int fresh = get(Stat.PoisonOnNonPoisonedEnemiesDamagePlusPct);
                int bleedingIncrease = get(Stat.PoisonDamagePlusPctVsBleedingEnemies);
                int bleeding = get(Stat.KeystoneAilmentCrit) == 0 ? get(Stat.PoisonDotMultiplierPlusVsBleedingEnemies) : 0;
                int active = (fresh != 0 ? MonsterPoisons.FreshTarget : 0)
                    | (bleeding != 0 || bleedingIncrease != 0 ? MonsterPoisons.BleedingTarget : 0);
                for (int conditions = 1; active != 0 && conditions <= (MonsterPoisons.FreshTarget | MonsterPoisons.BleedingTarget); conditions++)
                {
                    if ((conditions & active) != conditions) continue;
                    var conditioned = context with
                    {
                        PoisonOnlyIncrease = context.PoisonOnlyIncrease + ((conditions & MonsterPoisons.FreshTarget) != 0 ? fresh : 0)
                            + ((conditions & MonsterPoisons.BleedingTarget) != 0 ? bleedingIncrease : 0),
                        PoisonDotMultiplierPlus = (conditions & MonsterPoisons.BleedingTarget) != 0 ? bleeding : 0,
                    };
                    AddContactPoison(poison, conditioned, conditions, vines: false);
                    if (vineSources is not null) AddContactPoison(vineSources, conditioned, conditions, vines: true);
                }
            }
        }

        void AddContactPoison(DamageType[] sources, Context variant, int conditions, bool vines)
        {
            for (int ic = 0; ic < 2; ic++)
            {
                bool critical = ic != 0;
                var (min, max) = Range(paths, "poison", sources, DamageType.Chaos, variant, get, critical,
                    additionalIncreased + variant.PoisonOnlyIncrease, moreBuffer);
                uint Row(bool maximum) => conditions == 0
                    ? MonsterPoisons.VinePoisonDamageRow(variant.Hand, maximum, critical)
                    : MonsterPoisons.ContactPoisonDamageRow(variant.Hand, conditions, vines, maximum, critical);
                rows.Add((Row(false), DamageRow(min, PoisonPercent)));
                rows.Add((Row(true), DamageRow(max, PoisonPercent)));
            }
        }
        if (!limits.ChaosBlocked && get(Stat.ChaosDamageChanceToPoisonPct) != 0)
            Add("poison", DamageType.Chaos, [DamageType.Chaos], PoisonPercent, chaosOnly: true);
        return rows;
    }

    static int PerMinute(double perSecond)
    {
        int code = double.IsNaN(perSecond) || perSecond <= 0 ? 0 : (int)Math.Min(int.MaxValue, Math.Round(perSecond * 60));
        return !Quantities.HasOverrides || double.IsNaN(perSecond) ? code
            : (int)Math.Clamp(Quantities.OfDouble("ailment_panel_per_minute", code, PerMinuteInputs, [perSecond]), 0, int.MaxValue);
    }

    static (double Min, double Max) Range(IReadOnlyList<DamageConversionPath> paths, string ailment, DamageType[] sources,
        DamageType ailmentType, Context context, Func<uint, int> get, bool critical, long additionalIncreased, List<More> moreBuffer)
    {
        // The ailment deals its own type: a prohibition of that type stops it whatever its base (PoB CalcOffence gates
        // bleed on canDeal.Physical, poison on canDeal.Chaos and ignite on canDeal.Fire).
        if (get(Stat.NeverAnyAilment) != 0 || get(Stat.NeverDamagingAilments) != 0
            || DamageStats.ProhibitedOverTime(ailmentType, get, context.Attack)
            || ailment switch
            {
                "bleeding" => get(Stat.DealNoBleedDamageOverTime) != 0,
                "ignite" => get(Stat.DealNoIgniteDamageOverTime) != 0,
                "poison" => get(Stat.DealNoPoisonDamageOverTime) != 0,
                _ => false,
            })
            return (0, 0);
        bool tinctureWeapon = context.Attack && !context.Spell && get(Stat.TinctureApplied) != 0;
        double common = DamageStats.GlobalDamageIncrease(get) + get(Stat.DamageOverTimePlusPct) + get(Stat.BaseAilmentDamagePlusPct)
            + get(TypeDamageStats[(int)ailmentType]) + get(TypeDamageOverTimeStats[(int)ailmentType])
            + additionalIncreased
            + ailmentType switch
            {
                DamageType.Physical => get(Stat.BleedingDamagePlusPct) + context.BleedIncreased,
                DamageType.Fire => get(Stat.BurnDamagePlusPct) + get(Stat.IgniteDamagePlusPct) + get(Stat.ElementalDamagePlusPct)
                    + context.IgniteIncreased
                    + (tinctureWeapon ? get(Stat.IgniteDamagePlusPctWithTincturedWeapons) : 0),
                _ => get(Stat.BasePoisonDamagePlusPct)
                    + (get(Stat.Dexterity) >= 300 ? get(Stat.PoisonDamagePlusPctWithOver300Dexterity) : 0)
                    + (tinctureWeapon ? get(Stat.PoisonDamagePlusPctWithTincturedWeapons) : 0),
            };
        bool attack = context.Attack && !context.Spell;
        bool bowAttack = attack
            && get(context.Hand == "off_hand" ? Stat.OffHandWeaponType : Stat.MainHandWeaponType) == WeaponTypeStats.Bow;
        if (context.Spell)
        {
            common += get(Stat.DamageOverTimePlusPctWithSpells);
            if (get(Stat.StrongCasting) != 0) common += DamageStats.StrengthDamageBonus(get);
        }
        if (attack) common += get(Stat.AttackAilmentDamagePlusPct);
        if (bowAttack) common += (double)get(Stat.BowDamagePlusPct) + get(Stat.BowAilmentDamagePlusPct)
            + get(Stat.BowHitAndAilmentDamagePlusPct) + get(Stat.DamageOverTimePlusPctWithBowSkills)
            + get(Stat.DamagePlusPctWithBowSkills);
        // The tree's "with <weapon type>" rows reach an ailment as they reach the hit (issue #1102): the plain and
        // hit-and-ailment rows, the family's own ailment row, and the two families' shared ailment rows.
        bool offHand = context.Hand == "off_hand";
        (int weaponAny, HitIncreases weaponExtra) = context.Attack && !context.Spell
            ? WeaponTypeDamage.Ailment(get(offHand ? Stat.OffHandWeaponType : Stat.MainHandWeaponType), get, offHand)
            : (0, default);
        if (attack && context.WeaponStats?.GetValueOrDefault(Stat.LocalAttacksWithThisWeaponElementalDamagePlusPct) is not (null or 0) and int localElemental)
            weaponExtra = weaponExtra with { Elemental = ActorScale.Saturate((long)weaponExtra.Elemental + localElemental) };
        common += weaponAny;
        moreBuffer.Clear();
        for (int i = 0; i < SupportMore.Length; i++)
        {
            var entry = SupportMore[i];
            if ((entry.Only is null || Array.IndexOf(entry.Only, ailment) >= 0)
                && (!entry.MeleeHit || context.Melee) && (!entry.Attack || context.Attack) && get(entry.Stat) != 0)
                moreBuffer.Add(entry);
        }
        if (context.Dead) moreBuffer.Add(new(Stat.CastOnDeathDamagePlusPctFinalWhileDead));
        moreBuffer.Add(new(Stat.DeliriumAuraDamageOverTimePlusPctFinal));
        if (ailment == "poison")
        {
            moreBuffer.Add(new(Stat.HeraldOfAgonyPoisonDamagePlusPctFinal));
            moreBuffer.Add(new(Stat.CorrosiveShroudPoisonDamagePlusPctFinalWhileAccumulatingPoison));
        }
        if (get(Stat.HeraldOfPurityPhysicalDamagePlusPctFinal) != 0)
            moreBuffer.Add(new(Stat.HeraldOfPurityPhysicalDamagePlusPctFinal, DamageTypeHistory.Physical));
        if (get(Stat.OccultistColdDamagePlusPctFinal) != 0)
            moreBuffer.Add(new(Stat.OccultistColdDamagePlusPctFinal, DamageTypeHistory.Cold));
        if (get(Stat.OccultistChaosDamagePlusPctFinal) != 0)
            moreBuffer.Add(new(Stat.OccultistChaosDamagePlusPctFinal, DamageTypeHistory.Chaos));
        // Elemental Overload: "Ailments never count as being from Critical Strikes" for as long as the keystone is
        // allocated, so the critical rows lose the critical ailment multipliers (the application side rolls the hit's
        // chance instead of a critical strike's guaranteed one, MonsterIgnites.Settings.NeverFromCrit).
        bool neverFromCrit = get(Stat.KeystoneElementalOverload) != 0;
        // Perfect Agony: "Damage over Time Multiplier for Ailments is equal to Critical Strike Multiplier" — the hit's
        // critical strike multiplier replaces the whole damage-over-time multiplier bucket (generic, typed, ailment and
        // critical bonuses are ignored); the more/less damage factors below still apply. The base critical strike
        // multiplier is 150% plus base_critical_strike_multiplier_+ (the generic bonuses; a weapon's local critical
        // multiplier is not in this merged view).
        bool perfectAgony = get(Stat.KeystoneAilmentCrit) != 0;
        int localDotMultiplier = context.Attack && context.WeaponStats is { } local ? ailment switch
        {
            "bleeding" => local.GetValueOrDefault(Stat.LocalBleedingAilmentDotMultiplierPlus),
            "poison" => local.GetValueOrDefault(Stat.LocalPoisonDotMultiplierPlus),
            _ => 0,
        } : 0;
        int attackDotMultiplier = attack ? ailmentType switch
        {
            DamageType.Physical => get(Stat.PhysicalDamageOverTimeMultiplierPlusWithAttacks),
            DamageType.Fire => get(Stat.FireDamageOverTimeMultiplierPlusWithAttacks),
            DamageType.Chaos => get(Stat.ChaosDamageOverTimeMultiplierPlusWithAttacks),
            _ => 0,
        } : 0;
        double dotMultiplier;
        if (perfectAgony)
        {
            double critMultiPlus = get(Stat.BaseCriticalStrikeMultiplierPlus)
                + (tinctureWeapon ? get(Stat.CriticalStrikeMultiplierPlusWithTincturedWeapons) : 0);
            dotMultiplier = Math.Max(0, (150 + critMultiPlus) / 100.0);
            if (Quantities.HasOverrides)
                dotMultiplier = Quantities.OfDouble("ailment_panel_dot_multiplier", dotMultiplier, DotMultiplierInputs, [1, critMultiPlus, 0]);
        }
        else
        {
            double dotMultiSum = (double)get(Stat.DotMultiplierPlus) + get(TypeDotMultiplierStats[(int)ailmentType])
                + get(Stat.AilmentDotMultiplierPlus) + get(AilmentDotMultiplierStat(ailment, false)) + localDotMultiplier
                + (ailment == "poison" ? context.PoisonDotMultiplierPlus : 0)
                + (ailment == "bleeding" ? context.BleedDotMultiplierPlus : 0)
                + attackDotMultiplier + (attack ? get(Stat.DamageOverTimeMultiplierPlusWithAttacks) : 0)
                + (context.Spell ? get(Stat.DamageOverTimeMultiplierPlusWithSpells) : 0)
                + (context.Spell && ailment == "poison" ? get(Stat.PoisonDotMultiplierPlusWithSpells) : 0)
                + (bowAttack ? get(Stat.DotMultiplierPlusWithBowSkills) : 0)
                + (tinctureWeapon ? get(Stat.DamageOverTimeMultiplierPlusWithTincturedWeapons) : 0)
                + (critical && !neverFromCrit ? get(Stat.CriticalAilmentDotMultiplierPlus) + get(AilmentDotMultiplierStat(ailment, true)) : 0);
            dotMultiplier = Math.Max(0, 1 + dotMultiSum / 100);
            if (Quantities.HasOverrides)
                dotMultiplier = Quantities.OfDouble("ailment_panel_dot_multiplier", dotMultiplier, DotMultiplierInputs, [0, 0, dotMultiSum]);
        }
        int localIgniteMore = attack && ailment == "ignite"
            ? context.WeaponStats?.GetValueOrDefault(Stat.LocalIgniteDamagePlusPctFinalWithThisWeapon) ?? 0 : 0;
        double multiplier = dotMultiplier * Math.Max(0, 1 + localIgniteMore / 100d) * DamageStats.EssenceLowLifeMore(get)
            * (ailment == "poison" && critical && !neverFromCrit
                ? Math.Max(0, 1 + get(Stat.PoisonFromCriticalStrikesDamagePlusPctFinal) / 100d) : 1)
            // Burning Arrow's quality: 1% more ignite damage per quality (GrantedEffectQualityStats).
            * (ailmentType == DamageType.Fire ? Math.Max(0, 1 + get(Stat.ActiveSkillIgniteDamagePlusPctFinal) / 100.0)
                * Game.RingBurningDamageFactor(get(Game.RingBurningDamageFactorDelta)) : 1)
            * (ailment == "poison" ? Math.Max(0, 1 + get(Stat.ActiveSkillPoisonDamagePlusPctFinal) / 100.0) : 1)
            // Puncture's "49% more Damage with Bleeding".
            * (ailment == "bleeding" ? Math.Max(0, 1 + get(Stat.ActiveSkillBleedingDamagePlusPctFinal) / 100.0)
                * Math.Max(0, 1 + get(Stat.PunctureBleedingDamagePlusPctFinal) / 100.0)
                * Math.Max(0, 1 + get(Stat.VampiricIconBleedingDamagePlusPctFinal) / 100.0)
                * (context.BleedMorePct != 0 ? Math.Max(0, 1 + context.BleedMorePct / 100.0) : 1) : 1)
            // Crimson Dance: "50% less Damage with Bleeding" (ReminderTextKeystoneCrimsonDance).
            * (ailment == "bleeding" && get(Stat.KeystoneCrimsonDance) != 0 ? .5 : 1)
            // Aspect of Carnage (Berserker 40% / Ascendant 15%): "X% more Damage".
            * DamageStats.HeraldOfTheHiveMore(get)
            * (get(Stat.BerserkerDamagePlusPctFinal) is var berserkerMore and not 0
                ? Math.Max(0, 1 + berserkerMore / 100.0) : 1)
            * (get(Stat.DamagePlusPctFinalPerEquippedItemFromSupporterMap) is var equipmentMore and not 0
                ? Math.Max(0, 1 + equipmentMore / 100.0) : 1)
            * DamageStats.QuillRainMore(get)
            * DamageStats.WeaponTreeDamageMore(get)
            * DamageStats.ReflectedChillDamageFactor(get)
            // Trickster Polymath: "X% more Damage for each different type of Mastery you have Allocated".
            * (get(Stat.TricksterDamagePlusPctFinalPerDifferentMastery) is var perMastery and not 0
                ? Math.Max(0, 1 + (double)perMastery * get(Stat.NumberOfDifferentMasteries) / 100) : 1)
            // Hierophant Ritual of Awakening: "X% more Damage per Summoned Totem".
            * (get(Stat.HierophantPassiveDamagePlusPctFinalPerTotem) is var perTotem and not 0
                ? Math.Max(0, 1 + (double)perTotem * get(Stat.NumberOfActiveTotems) / 100) : 1);
        ReadOnlySpan<(DamageTypeHistory History, int Increased)> typed =
        [
            (DamageTypeHistory.Physical, get(Stat.PhysicalDamagePlusPct)),
            (DamageTypeHistory.Lightning, get(Stat.LightningDamagePlusPct)),
            (DamageTypeHistory.Cold, get(Stat.ColdDamagePlusPct)),
            (DamageTypeHistory.Fire, get(Stat.FireDamagePlusPct)),
            (DamageTypeHistory.Chaos, get(Stat.ChaosDamagePlusPct)),
        ];
        int elemental = get(Stat.ElementalDamagePlusPct);
        int attackElemental = attack ? get(Stat.ElementalDamageWithAttackSkillsPlusPct) : 0;
        int attackFire = attack ? get(Stat.FireDamageWithAttackSkillsPlusPct) : 0,
            attackCold = attack ? get(Stat.ColdDamageWithAttackSkillsPlusPct) : 0,
            attackLightning = attack ? get(Stat.LightningDamageWithAttackSkillsPlusPct) : 0;
        int ryslathaMin = context.Attack ? get(Stat.UniqueRyuslathasClutchesMinimumPhysicalAttackDamagePlusPctFinal) : 0;
        int ryslathaMax = context.Attack ? get(Stat.UniqueRyuslathasClutchesMaximumPhysicalAttackDamagePlusPctFinal) : 0;
        double min = 0, max = 0;
        for (int i = 0; i < paths.Count; i++)
        {
            var path = paths[i];
            if (context.AilmentSourceType is { } sourceType && path.Type != sourceType) continue;
            if (!sources.Contains(path.Type)) continue;
            // The hit's prohibitions (PlayerHitDamage): a portion the hit cannot deal contributes no ailment base.
            if (DamageStats.Prohibited(path.Type, get, context.Attack)) continue;
            double increased = common;
            if (bowAttack && (path.History & DamageTypeHistory.Physical) != 0) increased += get(Stat.PhysicalBowDamagePlusPct);
            if (bowAttack && ((path.History | DamageTypes.HistoryOf(ailmentType)) & DamageTypeHistory.Elemental) != 0)
                increased += get(Stat.BowElementalDamagePlusPct);
            if ((path.History & DamageTypeHistory.Physical) != 0)
                increased += weaponExtra.Physical + context.TargetIncreases.Physical;
            if (((path.History | DamageTypes.HistoryOf(ailmentType)) & DamageTypeHistory.Elemental) != 0)
                increased += weaponExtra.Elemental + context.TargetIncreases.Elemental;
            if (weaponExtra.Typed is { } weaponTyped)
                foreach (var source in weaponTyped)
                    if ((path.History & source.History) != 0) increased += source.Increased;
            // The types the portion visited count once each; the ailment's own type is already in the common bucket.
            foreach (var source in typed)
                if ((path.History & source.History) != 0 && source.History != DamageTypes.HistoryOf(ailmentType)) increased += source.Increased;
            if ((path.History & DamageTypeHistory.Elemental) != 0 && ailmentType != DamageType.Fire) increased += elemental;
            // A typed support counts the portion's visited types and the ailment's own (PoB's typeFlags).
            var types = path.History | DamageTypes.HistoryOf(ailmentType);
            if (attackElemental != 0 && (types & DamageTypeHistory.Elemental) != 0) increased += attackElemental;
            if (attackFire != 0 && (types & DamageTypeHistory.Fire) != 0) increased += attackFire;
            if (attackCold != 0 && (types & DamageTypeHistory.Cold) != 0) increased += attackCold;
            if (attackLightning != 0 && (types & DamageTypeHistory.Lightning) != 0) increased += attackLightning;
            double moreProduct = 1.0;
            for (int mi = 0; mi < moreBuffer.Count; mi++)
            {
                var entry = moreBuffer[mi];
                if (entry.Type == DamageTypeHistory.None || (types & entry.Type) != 0)
                    moreProduct *= Math.Max(0, 1 + get(entry.Stat) / 100.0);
            }
            double factor = Math.Max(0, 1 + increased / 100) * multiplier * moreProduct;
            if (context.TargetBleeding && context.Melee && attack && (path.History & DamageTypeHistory.Physical) != 0)
                factor *= Math.Max(0, 1 + get(Stat.SupportBloodlustMeleePhysicalDamagePlusPctFinalVsBleedingEnemies) / 100d);
            if (context.Prismatic) factor *= Game.CombatFocusMore(types, get);
            // Elemental Overload's window reaches an elemental ailment (ignite) as it reaches the hit; bleed and poison
            // deal physical and chaos damage, whatever their portion converted from.
            if ((DamageTypes.HistoryOf(ailmentType) & DamageTypeHistory.Elemental) != 0)
                factor *= DamageStats.ElementalMore(get(Stat.CombinedElementalDamagePlusPctFinal))
                    * Math.Max(0, 1 + get(Stat.KeystoneElementalOverloadDamagePlusPctFinal) / 100.0);
            if ((types & DamageTypeHistory.Elemental) != 0
                && get(Stat.ElementalDamagePlusPctFinalPerRighteousCharge) is > 0 and var perInspiration
                && get(Stat.CurrentRighteousCharges) is > 0 and var inspirationCharges)
                factor *= 1 + (double)perInspiration * inspirationCharges / 100.0;
            if ((types & DamageTypeHistory.Chaos) != 0 && context.TargetIncreases.ChaosMorePct != 0)
                factor *= Math.Max(0, 1 + context.TargetIncreases.ChaosMorePct / 100.0);
            double pathMin = path.Range.Min, pathMax = path.Range.Max;
            if ((ryslathaMin != 0 || ryslathaMax != 0) && (path.History & DamageTypeHistory.Physical) != 0)
            {
                pathMin *= Math.Max(0, 100d + ryslathaMin) / 100d;
                pathMax *= Math.Max(0, 100d + ryslathaMax) / 100d;
                pathMax = Math.Max(pathMin, pathMax);
            }
            min += pathMin * factor;
            max += pathMax * factor;
        }
        return (min, max);
    }

    /// <summary>Every row name of a context, for callers that clear the rows of a hand that is no longer swung.</summary>
    public static IEnumerable<uint> Rows(string hand) => hand switch
    {
        "main_hand" => MainHandRows,
        "off_hand" => OffHandRows,
        "spell" => SpellRows,
        "secondary" => SecondaryRows,
        _ => BuildHandRows(hand),
    };
}

public static partial class Game
{
    internal static double CombatFocusMore(DamageTypeHistory types, Func<uint, int> get)
    {
        double more = 1;
        if ((types & DamageTypeHistory.Fire) != 0 && get(Stat.ElementalHitDeals50PctLessFireDamage) != 0) more *= .5;
        if ((types & DamageTypeHistory.Cold) != 0 && get(Stat.ElementalHitDeals50PctLessColdDamage) != 0) more *= .5;
        if ((types & DamageTypeHistory.Lightning) != 0 && get(Stat.ElementalHitDeals50PctLessLightningDamage) != 0) more *= .5;
        return more;
    }
}
