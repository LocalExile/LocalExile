

/// <summary>
/// Connection-owned Fortification on a supplied game clock. Explicit grants expire independently; excess stacks
/// remain stored and can become effective after an earlier grant expires. Those lifetime/overflow choices are an
/// explicit LocalExile policy, not a claim that the unavailable official server algorithm has been reproduced.
/// </summary>
public sealed class FortificationState
{
    public const int BaseMaximum = 20;
    public const double BaseDurationSeconds = 6;
    public const double HitGainIntervalSeconds = .1;
    public const uint MaximumStat = Stat.BaseMaxFortification;
    public const uint DurationStat = Stat.FortifyDurationPlusPct;
    public const uint LifeRegenPerStack = Stat.LifeRegenerationPerMinutePctPerFortification;
    public const uint AttackSpeedPerStack = Stat.AttackSpeedPlusPctPerFortification;

    readonly List<Grant> grants = [];
    public double ExpiryRate { get; private set; } = 1;
    public void SetExpiryRate(double now, double rate)
    {
        Advance(now);
        rate = Math.Max(.25, rate);
        for (int i = 0; i < grants.Count; i++)
            grants[i] = grants[i] with { ExpiresAt = RecipientEffectTime.RetimedDeadline(grants[i].ExpiresAt, now, ExpiryRate, rate) };
        ExpiryRate = rate;
    }
    double lastTime = double.NegativeInfinity, nextHitGain = double.NegativeInfinity;
    int activeMaximum = BaseMaximum;
    public double StackSeconds { get; private set; }
    int expiredStacks;
    public int TakeExpiredStacks()
    {
        int taken = expiredStacks;
        expiredStacks = 0;
        return taken;
    }
    readonly record struct Grant(int Count, double ExpiresAt);
    public readonly record struct Carried(int Count, double Remaining);
    public sealed record Transfer(IReadOnlyList<Carried> Grants, double HitDelay);

    public readonly record struct Value(int Current, long Uncapped, int Maximum, double? NextExpiry)
    {
        public double? LatestExpiry { get; init; }
        public int LifeRegenerationPerMinutePercent(int perStack) => StackBonus(Current, perStack);
        public int IncreasedAttackSpeedPercent(int perStack) => StackBonus(Current, perStack);
        public double HitDamageFactor => ComputeHitDamageFactor(Current);
    }

    static readonly string[] MaxInputs = ["added_maximum"], FactorInputs = ["stacks"],
        DurationInputs = ["base_seconds", "increased"], BonusInputs = ["stacks", "per_stack"];
    static int _formulaVersion = -1;
    static Formula? _maxFormula, _factorFormula, _durationFormula, _bonusFormula;

    static void RefreshFormulas()
    {
        int version = Quantities.Version;
        if (version == _formulaVersion) return;
        _maxFormula = Quantities.For("fortification_maximum", MaxInputs);
        _factorFormula = Quantities.For("fortification_hit_damage_factor", FactorInputs, inDoubles: true);
        _durationFormula = Quantities.For("fortification_duration_seconds", DurationInputs, inDoubles: true);
        _bonusFormula = Quantities.For("fortification_stack_bonus", BonusInputs);
        _formulaVersion = version;
    }

    public static int Maximum(int addedMaximum)
    {
        RefreshFormulas();
        int code = (int)Math.Clamp((long)BaseMaximum + addedMaximum, 0, int.MaxValue);
        return _maxFormula is { } f ? (int)Math.Clamp(decimal.Round(Quantities.Run(f, code, [addedMaximum]), MidpointRounding.AwayFromZero), int.MinValue, int.MaxValue) : code;
    }

    public static double ComputeHitDamageFactor(int stacks)
    {
        RefreshFormulas();
        double code = Math.Max(0d, 1d - stacks / 100d);
        return _factorFormula is { } f ? Quantities.RunDouble(f, code, [stacks]) : code;
    }

    public static double DurationSeconds(double baseDurationSeconds, int durationIncreasePercent)
    {
        RefreshFormulas();
        double code = baseDurationSeconds * Math.Max(0d, 1d + durationIncreasePercent / 100d);
        return _durationFormula is { } f ? Quantities.RunDouble(f, code, [baseDurationSeconds, durationIncreasePercent]) : code;
    }

    public static int StackBonus(int count, int perStack)
    {
        RefreshFormulas();
        int code = (int)Math.Clamp((long)count * perStack, int.MinValue, int.MaxValue);
        return _bonusFormula is { } f ? (int)Math.Clamp(decimal.Round(Quantities.Run(f, code, [count, perStack]), MidpointRounding.AwayFromZero), int.MinValue, int.MaxValue) : code;
    }

    public Value Read(double now, int addedMaximum = 0, int additiveFloor = 0, int minimumOverride = 0)
    {
        Advance(now);
        long grantsCount = 0;
        double? nextExpiry = null, latestExpiry = null;
        foreach (var grant in grants)
        {
            grantsCount += grant.Count;
            nextExpiry = nextExpiry is null ? grant.ExpiresAt : Math.Min(nextExpiry.Value, grant.ExpiresAt);
            latestExpiry = latestExpiry is null ? grant.ExpiresAt : Math.Max(latestExpiry.Value, grant.ExpiresAt);
        }
        int maximum = Maximum(addedMaximum);
        activeMaximum = maximum;
        long uncapped = grantsCount + Math.Max(0, additiveFloor);
        int current = (int)Math.Clamp(Math.Max(Math.Min(uncapped, maximum), minimumOverride), 0, int.MaxValue);
        return new(current, Math.Max(uncapped, minimumOverride), Math.Max(maximum, minimumOverride), nextExpiry)
        {
            LatestExpiry = latestExpiry,
        };
    }

    /// <summary>Each separately timed grant counts as one buff, regardless of its number of stacks.</summary>
    public int ActiveGrantCount(double now)
    {
        int count = 0;
        foreach (var grant in grants)
            if (grant.ExpiresAt > now) count++;
        return count;
    }

    /// <summary>No hit damage formula is hidden here. The caller has explicitly supplied the number of stacks.</summary>
    public bool GrantExplicitStacks(double now, int count, int durationIncreasePercent = 0) =>
        GrantExplicitStacks(now, count, durationIncreasePercent, BaseDurationSeconds);

    /// <summary>Grants explicit stacks using the source's base duration before duration modifiers.</summary>
    public bool GrantExplicitStacks(double now, int count, int durationIncreasePercent, double baseDurationSeconds)
    {
        Advance(now);
        if (!double.IsFinite(baseDurationSeconds) || baseDurationSeconds <= 0) return false;
        double duration = DurationSeconds(baseDurationSeconds, durationIncreasePercent);
        if (count <= 0 || duration <= 0) return false;
        grants.Add(new(count, now + duration / ExpiryRate));
        return true;
    }

    /// <summary>
    /// Applies the shared .1s hit-gain throttle to an already calculated count. A zero-stack result consumes no
    /// cooldown under the LocalExile model. Rejected/dead/stale contacts must be filtered by the caller before here.
    /// </summary>
    public bool TryGrantFromHit(double now, int calculatedCount, int durationIncreasePercent = 0) =>
        TryGrantFromHit(now, calculatedCount, durationIncreasePercent, BaseDurationSeconds);

    /// <summary>Applies the hit-gain throttle using the source's base duration.</summary>
    public bool TryGrantFromHit(double now, int calculatedCount, int durationIncreasePercent, double baseDurationSeconds)
    {
        Advance(now);
        // One ULP admits the representational .2 + .1 versus .3 boundary without a gameplay-sized tolerance.
        if (Math.BitIncrement(now) < nextHitGain
            || !GrantExplicitStacks(now, calculatedCount, durationIncreasePercent, baseDurationSeconds)) return false;
        nextHitGain = now + HitGainIntervalSeconds;
        return true;
    }

    public void Clear()
    {
        grants.Clear();
        lastTime = nextHitGain = double.NegativeInfinity;
        StackSeconds = 0;
        activeMaximum = BaseMaximum;
    }

    public Transfer Carry(double now)
    {
        Advance(now);
        return new(grants.Select(g => new Carried(g.Count, (g.ExpiresAt - now) * ExpiryRate)).ToArray(), Math.Max(0, nextHitGain - now));
    }

    public void Restore(Transfer carried, double now)
    {
        Clear();
        Advance(now);
        foreach (var grant in carried.Grants)
            if (grant.Count > 0 && double.IsFinite(grant.Remaining) && grant.Remaining > 0)
                grants.Add(new(grant.Count, now + grant.Remaining / ExpiryRate));
        nextHitGain = now + Math.Max(0, carried.HitDelay);
    }

    void Advance(double now)
    {
        if (!double.IsFinite(now) || now < 0) throw new ArgumentOutOfRangeException(nameof(now));
        // The projectile runtime's time can run a little ahead of the area's frame time: an earlier read is no time passing.
        now = Math.Max(now, lastTime);
        if (double.IsFinite(lastTime))
        {
            double from = lastTime;
            foreach (double boundary in grants.Select(g => g.ExpiresAt).Where(t => t > from && t < now)
                .Distinct().Order().Append(now))
            {
                long count = grants.Where(g => g.ExpiresAt > from).Sum(g => (long)g.Count);
                StackSeconds += Math.Min(count, activeMaximum) * (boundary - from);
                from = boundary;
            }
        }
        lastTime = now;
        int expiredNow = 0;
        for (int i = grants.Count - 1; i >= 0; i--)
        {
            if (grants[i].ExpiresAt <= now)
            {
                expiredNow += grants[i].Count;
                grants.RemoveAt(i);
            }
        }
        if (expiredNow > 0) expiredStacks += expiredNow;
    }
}
