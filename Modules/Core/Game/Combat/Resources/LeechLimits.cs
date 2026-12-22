

/// <summary>
/// The character panel's leech limits, independently of active leech instances. The default percentages are
/// Character.ot's constants, also exported in pinned PoB 16de4b82's Data/Misc.lua and used by CalcSetup/CalcDefence.
/// The limits use maximum pools, including their reserved portions. This does not create or recover any leech.
/// </summary>
public static class LeechLimits
{
    public const int BaseInstancePercent = 10;
    public const int BaseLifeManaRatePercentPerMinute = 1200;
    public const int BaseEnergyShieldRatePercentPerMinute = 600;

    static readonly string[] s_leechMaxPerInstanceInputs = ["max_pool", "instance_pm"];
    static readonly string[] s_leechMaxPerSecondInputs = ["max_pool", "rate_pm"];
    static readonly string[] s_leechReservedLifeInstanceIncInputs = ["reserved_life", "max_life", "per_5_pct"];
    static readonly string[] s_leechInstancePermyriadInputs = ["base_percent", "increased"];
    static readonly string[] s_leechRatePermyriadPerMinuteInputs = ["base_rate", "increased"];
    static readonly string[] s_leechPoolWireValueInputs = ["maximum", "permyriad"];

    readonly record struct PoolStats(string Pool, uint CannotLeech, uint BaseCannotLeech,
        uint InstanceVirtual, uint RateVirtual, uint InstanceIncrease, uint BaseInstancePct,
        uint BaseRatePct, uint RateIncrease, uint MaxAmountWire, uint MaxTotalRecoveryWire);

    static readonly PoolStats[] Pools =
    [
        MakePool("life"),
        MakePool("mana"),
        MakePool("energy_shield"),
    ];

    static PoolStats MakePool(string pool) => new(
        pool,
        Stat.Of($"cannot_leech_{pool}"),
        Stat.Of($"base_cannot_leech_{pool}"),
        Stat.Of($"virtual_maximum_{pool}_leech_amount_per_leech_permyriad_max_{pool}"),
        Stat.Of($"virtual_maximum_{pool}_leech_rate_permyriad_per_minute"),
        Stat.Of($"maximum_{pool}_leech_amount_per_leech_+%"),
        Stat.Of($"maximum_{pool}_leech_amount_per_leech_%_max_{pool}"),
        Stat.Of($"maximum_{pool}_leech_rate_%_per_minute"),
        Stat.Of($"maximum_{pool}_leech_rate_+%"),
        Stat.Of($"maximum_{pool}_leech_amount_per_leech"),
        Stat.Of($"maximum_total_recovery_per_minute_from_{pool}_leech"));

    public sealed record Resource(string Pool, uint MaximumPool, bool CannotLeech, decimal InstancePermyriad,
        decimal RatePermyriadPerMinute)
    {
        public double MaximumPerInstance
        {
            get
            {
                double code = MaximumPool * (double)InstancePermyriad / 10_000;
                return !Quantities.HasOverrides ? code
                    : Quantities.OfDouble("leech_max_per_instance", code, s_leechMaxPerInstanceInputs,
                        [MaximumPool, (double)InstancePermyriad]);
            }
        }
        public double MaximumPerSecond
        {
            get
            {
                double code = MaximumPool * (double)RatePermyriadPerMinute / 600_000;
                return !Quantities.HasOverrides ? code
                    : Quantities.OfDouble("leech_max_per_second", code, s_leechMaxPerSecondInputs,
                        [MaximumPool, (double)RatePermyriadPerMinute]);
            }
        }
        public uint InstanceStat => Pool switch
        {
            "life" => Pools[0].InstanceVirtual,
            "mana" => Pools[1].InstanceVirtual,
            "energy_shield" => Pools[2].InstanceVirtual,
            _ => Stat.Of($"virtual_maximum_{Pool}_leech_amount_per_leech_permyriad_max_{Pool}"),
        };
        public uint RateStat => Pool switch
        {
            "life" => Pools[0].RateVirtual,
            "mana" => Pools[1].RateVirtual,
            "energy_shield" => Pools[2].RateVirtual,
            _ => Stat.Of($"virtual_maximum_{Pool}_leech_rate_permyriad_per_minute"),
        };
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
        var rows = new List<(uint Stat, int Value)>(16) { (Stat.CannotLeech, limits.CannotLeech ? 1 : 0) };
        for (int i = 0; i < limits.Resources.Count; i++)
        {
            var resource = limits.Resources[i];
            var meta = Pools[i];
            rows.Add((meta.CannotLeech, resource.CannotLeech ? 1 : 0));
            rows.Add((meta.InstanceVirtual, Whole(resource.InstancePermyriad)));
            rows.Add((meta.RateVirtual, Whole(resource.RatePermyriadPerMinute)));
            rows.Add((meta.MaxAmountWire, OfPool(resource.MaximumPool, resource.InstancePermyriad)));
            rows.Add((meta.MaxTotalRecoveryWire, OfPool(resource.MaximumPool, resource.RatePermyriadPerMinute)));
        }
        return rows;
    }

    // Combat retains fractions; only Compute projects whole wire values. A small pool must not lose its recovery
    // merely because its per-instance amount displays below one whole resource point.
    public static Snapshot Resolve(Func<uint, int> get, uint maximumLife, uint maximumMana,
        uint maximumEnergyShield, Func<uint, int?>? replacement = null, bool onLowLife = false, int reservedLife = 0)
    {
        decimal Input(uint name, decimal baseline = 0) => replacement?.Invoke(name) is int set ? set : baseline + get(name);
        bool Flag(uint name) => Input(name) != 0;
        bool ReplacedFlag(uint name, bool derived) => replacement?.Invoke(name) is int set ? set != 0 : derived;
        bool all = ReplacedFlag(Stat.CannotLeech, Flag(Stat.BaseCannotLeech) || Flag(Stat.CannotLeech) || Flag(Stat.MapPlayersCannotLeech));
        bool lowLifeLifeMana = onLowLife && Flag(Stat.CannotLeechWhenOnLowLife);
        bool hasOverrides = Quantities.HasOverrides;
        decimal Default(string id, int value) => !hasOverrides ? value
            : (decimal)Math.Clamp(Quantities.Constant(id, value), 0, int.MaxValue);
        decimal instanceDefault = Default("leech_instance_maximum_%", BaseInstancePercent);
        decimal rateDefault = Default("leech_rate_maximum_%_per_minute", BaseLifeManaRatePercentPerMinute);
        decimal shieldRateDefault = Default("energy_shield_leech_rate_maximum_%_per_minute", BaseEnergyShieldRatePercentPerMinute);
        decimal sharedRateInc = Input(Stat.MaximumLeechRatePlusPct) + Input(Stat.MapPlayerMaximumLeechRatePlusPct);
        var resources = new List<Resource>(3);
        for (int i = 0; i < 3; i++)
        {
            var meta = Pools[i];
            uint maximum = i == 0 ? maximumLife : i == 1 ? maximumMana : maximumEnergyShield;
            bool isLife = i == 0, isMana = i == 1, isEs = i == 2;
            bool blocked = ReplacedFlag(meta.CannotLeech, all || Flag(meta.BaseCannotLeech)
                || Flag(meta.CannotLeech) || !isEs && lowLifeLifeMana
                || isMana && Flag(Stat.CannotLeechOrRegenerateMana));
            decimal instanceIncrease = Input(meta.InstanceIncrease);
            if (isLife && reservedLife > 0 && maximumLife > 0)
            {
                decimal per5Pct = Input(Stat.MaximumLifeLeechAmountPerLeechPlusPctPer5PctLifeReserved);
                decimal reservedInc = (20L * reservedLife / maximumLife) * per5Pct;
                if (hasOverrides)
                    reservedInc = Quantities.Of("leech_reserved_life_instance_inc", reservedInc, s_leechReservedLifeInstanceIncInputs,
                        [reservedLife, maximumLife, per5Pct]);
                instanceIncrease += reservedInc;
            }
            decimal baseInstancePct = Input(meta.BaseInstancePct, instanceDefault);
            decimal instance = Math.Max(0, baseInstancePct) * Math.Max(0, 100 + instanceIncrease);
            if (hasOverrides)
                instance = Quantities.Of("leech_instance_permyriad", instance, s_leechInstancePermyriadInputs,
                    [baseInstancePct, instanceIncrease]);
            decimal baseRatePct = Input(meta.BaseRatePct, isEs ? shieldRateDefault : rateDefault);
            decimal rateIncrease = Input(meta.RateIncrease) + sharedRateInc
                // The Elder ring's "#% increased Maximum total Life Recovery per second from Leech" is a twelfth.
                + (isLife ? decimal.Truncate(Input(Stat.MaximumLifeLeechRatePlus1PctPer12StatValue) / 12) : 0);
            decimal rate = Math.Max(0, baseRatePct) * Math.Max(0, 100 + rateIncrease);
            if (hasOverrides)
                rate = Quantities.Of("leech_rate_permyriad_per_minute", rate, s_leechRatePermyriadPerMinuteInputs,
                    [baseRatePct, rateIncrease]);
            if (isEs && Flag(Stat.MaximumEnergyShieldLeechAmountPerLeechIsDoubled)) instance *= 2;
            if (isLife && Flag(Stat.MaximumLifeLeechRatePctPerMinuteIsDoubled)) rate *= 2;
            if (isLife && Flag(Stat.KeystoneEternalYouth)) rate *= .5m;
            if (isLife && Flag(Stat.IsRemoraLinkTarget))
                rate = Input(Stat.OverrideMaximumLifeLeechRatePermyriadPerMinuteFromRemoraLink);
            if (isEs && Flag(Stat.KeystoneGhostReaver)) rate *= 2;
            instance = Math.Max(0, replacement?.Invoke(meta.InstanceVirtual) ?? instance);
            rate = Math.Max(0, replacement?.Invoke(meta.RateVirtual) ?? rate);
            if (blocked) (instance, rate) = (0, 0);
            resources.Add(new(meta.Pool, maximum, blocked, instance, rate));
        }
        return new(all, resources);
    }

    static int Whole(decimal value) => (int)Math.Clamp(decimal.Truncate(value), 0, int.MaxValue);

    // Compare before multiplication: valid uint pools and extreme signed stat inputs must never overflow decimal.
    static int OfPool(uint maximum, decimal permyriad)
    {
        int code = maximum == 0 || permyriad <= 0 ? 0
            : permyriad >= (decimal)int.MaxValue * 10_000 / maximum ? int.MaxValue : Whole(maximum * permyriad / 10_000);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(Quantities.Of("leech_pool_wire_value", code, s_leechPoolWireValueInputs, [maximum, permyriad]),
                0m, int.MaxValue);
    }
}
