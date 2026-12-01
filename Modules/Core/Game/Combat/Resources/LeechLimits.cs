

/// <summary>
/// The character panel's leech limits, independently of active leech instances. The default percentages are
/// Character.ot's constants, also exported in pinned PoB 16de4b82's Data/Misc.lua and used by CalcSetup/CalcDefence.
/// The limits use maximum pools, including their reserved portions. This does not create or recover any leech.
/// </summary>
public static class LeechLimits
{
    // The base limits (fx_quantities leech_*: 10% of the pool per instance, 1200% / 600% per minute) and the rate one
    // instance recovers (2% of the pool per second), kept while the formulas in force stay the same.
    public static int BaseInstancePercent => Bases().Instance;
    public static int BaseLifeManaRatePercentPerMinute => Bases().LifeMana;
    public static int BaseEnergyShieldRatePercentPerMinute => Bases().EnergyShield;
    public static double InstanceRateShare => Bases().PerSecond;

    static readonly string[] LeechInstanceInputs = ["base_percent", "increased"],
        LeechRateInputs = ["base_rate", "increased"];
    static (int Version, int Instance, int LifeMana, int EnergyShield, double PerSecond, Formula? InstanceFormula, Formula? RateFormula) _bases = (-1, 10, 1200, 600, 0.02, null, null);

    static (int Version, int Instance, int LifeMana, int EnergyShield, double PerSecond, Formula? InstanceFormula, Formula? RateFormula) Bases()
    {
        var bases = _bases;
        int version = Quantities.Version;
        if (bases.Version == version) return bases;
        bases = (version, (int)Quantities.Constant("leech_instance_maximum_%", 10), (int)Quantities.Constant("leech_rate_maximum_%_per_minute", 1200),
            (int)Quantities.Constant("energy_shield_leech_rate_maximum_%_per_minute", 600), Quantities.Constant("leech_instance_rate_%_per_second", 2) / 100,
            Quantities.For("leech_instance_permyriad", LeechInstanceInputs),
            Quantities.For("leech_rate_permyriad_per_minute", LeechRateInputs));
        _bases = bases;
        return bases;
    }

    public static decimal ComputeInstancePermyriad(decimal basePercent, decimal increased)
    {
        decimal code = Math.Max(0, basePercent) * Math.Max(0, 100 + increased);
        return Bases().InstanceFormula is { } f ? Quantities.Run(f, code, [basePercent, increased]) : code;
    }

    public static decimal ComputeRatePermyriadPerMinute(decimal baseRate, decimal increased)
    {
        decimal code = Math.Max(0, baseRate) * Math.Max(0, 100 + increased);
        return Bases().RateFormula is { } f ? Quantities.Run(f, code, [baseRate, increased]) : code;
    }

    public sealed record Resource(string Pool, uint MaximumPool, bool CannotLeech, decimal InstancePermyriad,
        decimal RatePermyriadPerMinute)
    {
        public double MaximumPerInstance => MaximumPool * (double)InstancePermyriad / 10_000;
        public double MaximumPerSecond => MaximumPool * (double)RatePermyriadPerMinute / 600_000;
        public uint InstanceStat => Stat.Of($"virtual_maximum_{Pool}_leech_amount_per_leech_permyriad_max_{Pool}");
        public uint RateStat => Stat.Of($"virtual_maximum_{Pool}_leech_rate_permyriad_per_minute");
    }

    public sealed record Snapshot(bool CannotLeech, IReadOnlyList<Resource> Resources);

    /// <summary>
    /// Six absolute limits and their native permyriad companions, plus the shared cannot-leech flags that gate them.
    /// <paramref name="get"/> reads resolved sources without Character.ot's defaults.
    /// Increased maximum rate is distinct from leech recovery speed. Integer wire endpoints truncate nonnegative
    /// fractions; PoB retains fractional values, so this projection is not a measured official-server rounding rule.
    /// Conditional modifiers requiring other systems (recent savage hits, Defiance and party links),
    /// including the derived Wicked Ward virtual, are outside this calculation. Explicit raw Life maximum-rate
    /// doubling is supported independently of the keystone or item that might supply it.
    /// <paramref name="onLowLife"/> supplies the condition that prevents Life and Mana leech; pinned PoB's ModParser
    /// leaves ES leech available.
    /// </summary>
    public static List<(uint Stat, int Value)> Compute(Func<uint, int> get, uint maximumLife, uint maximumMana,
        uint maximumEnergyShield, bool onLowLife = false, int reservedLife = 0)
    {
        var limits = Resolve(get, maximumLife, maximumMana, maximumEnergyShield,
            onLowLife: onLowLife, reservedLife: reservedLife);
        var rows = new List<(uint Stat, int Value)> { (Stat.CannotLeech, limits.CannotLeech ? 1 : 0) };
        foreach (var resource in limits.Resources)
        {
            rows.Add((Stat.Of($"cannot_leech_{resource.Pool}"), resource.CannotLeech ? 1 : 0));
            rows.Add((resource.InstanceStat, Whole(resource.InstancePermyriad)));
            rows.Add((resource.RateStat, Whole(resource.RatePermyriadPerMinute)));
            rows.Add((Stat.Of($"maximum_{resource.Pool}_leech_amount_per_leech"), OfPool(resource.MaximumPool, resource.InstancePermyriad)));
            rows.Add((Stat.Of($"maximum_total_recovery_per_minute_from_{resource.Pool}_leech"), OfPool(resource.MaximumPool, resource.RatePermyriadPerMinute)));
        }
        return rows;
    }

    // Combat retains fractions; only Compute projects whole wire values. A small pool must not lose its recovery
    // merely because its per-instance amount displays below one whole resource point.
    public static Snapshot Resolve(Func<uint, int> get, uint maximumLife, uint maximumMana,
        uint maximumEnergyShield, Func<uint, int?>? replacement = null, bool onLowLife = false, int reservedLife = 0)
    {
        decimal Input(uint name, int baseline = 0) => replacement?.Invoke(name) is int set ? set : (decimal)baseline + get(name);
        bool Flag(uint name) => Input(name) != 0;
        bool ReplacedFlag(uint name, bool derived) => replacement?.Invoke(name) is int set ? set != 0 : derived;
        bool all = ReplacedFlag(Stat.CannotLeech, Flag(Stat.BaseCannotLeech) || Flag(Stat.CannotLeech) || Flag(Stat.MapPlayersCannotLeech));
        bool lowLifeLifeMana = onLowLife && Flag(Stat.CannotLeechWhenOnLowLife);
        var resources = new List<Resource>();
        foreach (var (pool, maximum) in new[] { ("life", maximumLife), ("mana", maximumMana), ("energy_shield", maximumEnergyShield) })
        {
            bool blocked = ReplacedFlag(Stat.Of($"cannot_leech_{pool}"), all || Flag(Stat.Of($"base_cannot_leech_{pool}"))
                || Flag(Stat.Of($"cannot_leech_{pool}")) || pool != "energy_shield" && lowLifeLifeMana
                || pool == "mana" && Flag(Stat.CannotLeechOrRegenerateMana));
            string maximumName = pool == "energy_shield" ? "energy_shield" : pool;
            uint instanceVirtual = Stat.Of($"virtual_maximum_{pool}_leech_amount_per_leech_permyriad_max_{maximumName}");
            uint rateVirtual = Stat.Of($"virtual_maximum_{pool}_leech_rate_permyriad_per_minute");
            decimal instanceIncrease = Input(Stat.Of($"maximum_{pool}_leech_amount_per_leech_+%"));
            if (pool == "life" && reservedLife > 0 && maximumLife > 0)
                instanceIncrease += (20L * reservedLife / maximumLife)
                    * Input(Stat.MaximumLifeLeechAmountPerLeechPlusPctPer5PctLifeReserved);
            decimal instance = ComputeInstancePermyriad(
                Input(Stat.Of($"maximum_{pool}_leech_amount_per_leech_%_max_{maximumName}"), BaseInstancePercent),
                instanceIncrease);
            decimal rateIncrease = Input(Stat.Of($"maximum_{pool}_leech_rate_+%")) + Input(Stat.MaximumLeechRatePlusPct)
                + Input(Stat.MapPlayerMaximumLeechRatePlusPct)
                // The Elder ring's "#% increased Maximum total Life Recovery per second from Leech" is a twelfth.
                + (pool == "life" ? decimal.Truncate(Input(Stat.MaximumLifeLeechRatePlus1PctPer12StatValue) / 12) : 0)
                // Zealotry Watcher's Eye: "+1% to Maximum total Energy Shield Recovery per second from Leech" per 6 value.
                + (pool == "energy_shield" ? decimal.Truncate(Input(Stat.MaximumEsLeechRatePlus1PctPer6StatValueWhileAffectedByZealotry) / 6) : 0);
            decimal rate = ComputeRatePermyriadPerMinute(
                Input(Stat.Of($"maximum_{pool}_leech_rate_%_per_minute"),
                    pool == "energy_shield" ? BaseEnergyShieldRatePercentPerMinute : BaseLifeManaRatePercentPerMinute),
                rateIncrease);
            if (pool == "energy_shield" && Flag(Stat.MaximumEnergyShieldLeechAmountPerLeechIsDoubled)) instance *= 2;
            if (pool == "life" && Flag(Stat.MaximumLifeLeechRatePctPerMinuteIsDoubled)) rate *= 2;
            if (pool == "life" && Flag(Stat.KeystoneEternalYouth)) rate *= .5m;
            if (pool == "energy_shield" && Flag(Stat.KeystoneGhostReaver)) rate *= 2;
            instance = Math.Max(0, replacement?.Invoke(instanceVirtual) ?? instance);
            rate = Math.Max(0, replacement?.Invoke(rateVirtual) ?? rate);
            if (blocked) (instance, rate) = (0, 0);
            resources.Add(new(pool, maximum, blocked, instance, rate));
        }
        return new(all, resources);
    }

    static int Whole(decimal value) => (int)Math.Clamp(decimal.Truncate(value), 0, int.MaxValue);

    // Compare before multiplication: valid uint pools and extreme signed stat inputs must never overflow decimal.
    static int OfPool(uint maximum, decimal permyriad) => maximum == 0 || permyriad <= 0 ? 0
        : permyriad >= (decimal)int.MaxValue * 10_000 / maximum ? int.MaxValue : Whole(maximum * permyriad / 10_000);
}
