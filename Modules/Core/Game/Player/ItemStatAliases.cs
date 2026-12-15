/// <summary>Item stats whose effect is other stats', under a second id.</summary>
public static class ItemStatAliases
{
    internal static readonly uint[] RingFinalStats =
        [Stat.LocalRingNovaSpellsAreaOfEffectPlusPctFinal, Stat.LocalRingImpaledDebuffDurationPlusPctFinal];
    /// <summary>"Left/Right ring slot: ..." stats: only a ring worn in that slot (Ring1 = left, Ring2 = right) applies
    /// them, as the stat their description names (stat_descriptions.txt, e.g. "Left ring slot: +{0} to maximum Energy
    /// Shield").</summary>
    internal static readonly (byte Row, uint Scoped, uint Output)[] RingSlotStats =
    [
        (PlayerInventories.Ring1, Stat.LocalLeftRingSlotSupportAnticipationRapidFireCount, Stat.SupportAnticipationRapidFireCount),
        // Cooldowns reads the scoped id itself.
        (PlayerInventories.Ring2, Stat.LocalRightRingSlotShockwaveSupportAddedCooldownCount,
            Stat.LocalRightRingSlotShockwaveSupportAddedCooldownCount),
        // Shavronne's Revelation (and its mutated armour/evasion variants).
        (PlayerInventories.Ring1, Stat.LocalLeftRingSlotNoEnergyShieldRechargeOrRegeneration,
            Stat.NoEnergyShieldRechargeOrRegeneration),
        (PlayerInventories.Ring1, Stat.LocalLeftRingSlotManaRegenerationRatePlusPct, Stat.ManaRegenerationRatePlusPct),
        (PlayerInventories.Ring1, Stat.LocalLeftRingSlotManaRegenerationRatePerMinute, Stat.BaseManaRegenerationRatePerMinute),
        (PlayerInventories.Ring1, Stat.LocalLeftRingSlotMaximumMana, Stat.BaseMaximumMana),
        (PlayerInventories.Ring1, Stat.LocalLeftRingSlotEnergyShield, Stat.BaseMaximumEnergyShield),
        (PlayerInventories.Ring1, Stat.LocalLeftRingSlotEvasionRating, Stat.BaseEvasionRating),
        (PlayerInventories.Ring2, Stat.LocalRightRingSlotNoManaRegeneration, Stat.NoManaRegeneration),
        (PlayerInventories.Ring2, Stat.LocalRightRingSlotBaseEnergyShieldRegenerationRatePerMinutePct,
            Stat.BaseEnergyShieldRegenerationRatePerMinutePct),
        (PlayerInventories.Ring2, Stat.LocalRightRingSlotMaximumMana, Stat.BaseMaximumMana),
        (PlayerInventories.Ring2, Stat.LocalRightRingSlotEnergyShield, Stat.BaseMaximumEnergyShield),
        (PlayerInventories.Ring2, Stat.LocalRightRingSlotPhysicalDamageReductionRating, Stat.BasePhysicalDamageReductionRating),
    ];
    static readonly (uint Input, uint[] Outputs)[] Rules =
    [
        // "Adds # to # Cold Damage to Spells and Attacks": the attack and the spell added damage, not the global one,
        // which secondary damage, heralds and Madness explosions also read.
        (Stat.SpellAndAttackMinimumAddedColdDamage, [Stat.AttackMinimumAddedColdDamage, Stat.SpellMinimumAddedColdDamage]),
        (Stat.SpellAndAttackMaximumAddedColdDamage, [Stat.AttackMaximumAddedColdDamage, Stat.SpellMaximumAddedColdDamage]),
        (Stat.SpellAndAttackMinimumAddedFireDamage, [Stat.AttackMinimumAddedFireDamage, Stat.SpellMinimumAddedFireDamage]),
        (Stat.SpellAndAttackMaximumAddedFireDamage, [Stat.AttackMaximumAddedFireDamage, Stat.SpellMaximumAddedFireDamage]),
        (Stat.SpellAndAttackMinimumAddedLightningDamage,
            [Stat.AttackMinimumAddedLightningDamage, Stat.SpellMinimumAddedLightningDamage]),
        (Stat.SpellAndAttackMaximumAddedLightningDamage,
            [Stat.AttackMaximumAddedLightningDamage, Stat.SpellMaximumAddedLightningDamage]),
        (Stat.DamagePlusPctVsBlindedEnemies, [PlayerHitDamage.VsBlindedDamageStat]),
        (Stat.ImmuneToBurningShocksAndChilledGround,
            [Stat.UnaffectedByBurningGround, Stat.UnaffectedByChilledGround, Stat.UnaffectedByShockedGround]),
        // Venarius' Astrolabe: 6 unique non-amulet influences grant Elemental Conflux.
        (Stat.GainElementalConfluxIf6UniqueInfluenceAmoungEquippedNonAmuletItems,
            [Stat.VirtualHasElementalConflux, Stat.AllDamageCanChillIgniteShock,
                Stat.AllDamageCanChill, Stat.AllDamageCanIgnite, Stat.AllDamageCanShock]),
    ];

    static readonly (uint Input, uint Resource, uint Resistance)[] ResourceResistanceRules =
    [
        (Stat.MaximumLifePlusPctAndFireResistanceMinusPct, Stat.MaximumLifePlusPct, Stat.BaseFireDamageResistancePct),
        (Stat.MaximumManaPlusPctAndColdResistanceMinusPct, Stat.MaximumManaPlusPct, Stat.BaseColdDamageResistancePct),
        (Stat.MaximumEnergyShieldPlusPctAndLightningResistanceMinusPct, Stat.MaximumEnergyShieldPlusPct,
            Stat.BaseLightningDamageResistancePct),
    ];

    sealed record Table(object Rows, StatCatalog? Stats, (uint Input, uint Output, double Scale)[] Aliases);
    static Table _table = new(new object(), null, []);
    static readonly RuleTable<LeagueRuntime, Table> _leagueTables = new();

    static (uint Input, uint Output, double Scale)[] FromTable(LeagueRuntime? league)
    {
        var rows = GameData.FxAliasesFor(league);
        var stats = Program.Stats;
        if (rows.Count == 0 || stats is null || stats.Names.Count == 0) return [];
        bool perLeague = GameData.HasFxOverlays && league is not null;
        var cached = perLeague && _leagueTables.TryGetValue(league!, out var lCached) ? lCached : Volatile.Read(ref _table);
        if (ReferenceEquals(cached.Rows, rows) && ReferenceEquals(cached.Stats, stats)) return cached.Aliases;
        var aliases = new List<(uint, uint, double)>();
        int unknown = 0;
        foreach (var row in rows)
            if (double.IsFinite(row.Scale) && stats.Key(row.Stat) is uint input && stats.Key(row.CountsAs) is uint output && input != output)
                aliases.Add((input, output, row.Scale));
            else unknown++;
        if (!perLeague && rows.Count > 0)
            Console.WriteLine($"[rules] {aliases.Count} stat alias(es) from the fx tables" +
                (unknown > 0 ? $"; {unknown} left out (a stat this build does not have)" : ""));
        var built = new Table(rows, stats, [.. aliases]);
        if (perLeague) _leagueTables.AddOrUpdate(league!, built);
        else Volatile.Write(ref _table, built);
        return built.Aliases;
    }

    // Apply once to a fresh qualified source sum, before pools, skill snapshots and panels consume it.
    public static void Apply(Dictionary<uint, int> sources) => Apply(sources, GameData.CurrentLeague());

    internal static void Apply(Dictionary<uint, int> sources, LeagueRuntime? league)
    {
        void Add(uint key, long amount) =>
            sources[key] = ActorScale.Saturate(sources.GetValueOrDefault(key) + amount);
        foreach (var (input, outputs) in Rules)
            if (sources.TryGetValue(input, out int value) && value != 0)
                foreach (uint output in outputs)
                    Add(output, value);
        foreach (var (input, resource, resistance) in ResourceResistanceRules)
            if (sources.TryGetValue(input, out int resourceValue) && resourceValue != 0)
            {
                Add(resource, resourceValue);
                Add(resistance, -(long)resourceValue);
            }
        foreach (var (input, output, scale) in FromTable(league))
            if (sources.TryGetValue(input, out int value) && value != 0)
                Add(output, scale == 1 ? value : (long)Math.Round(value * scale, MidpointRounding.AwayFromZero));
    }
}
