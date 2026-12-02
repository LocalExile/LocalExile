/// <summary>
/// Each impale stores a share of the actual physical hit before defender mitigation. A later hit of any type
/// triggers one separate reflected physical hit from all live impales. Instances expire independently by time
/// or remaining hit count; there is no separate five-stack cap. Callers hold the target's state lock.
/// </summary>
public sealed class ImpaleState
{
    public const int DefaultHitsPerStack = 5;
    public const double DefaultBaseDuration = 8;
    public static int HitsPerStack = DefaultHitsPerStack;
    public static double BaseDuration = DefaultBaseDuration;
    public static double StoredShare = 0.10;
    public static Func<double, double, int, double, double>? StoredDamageFormula;
    public static Func<double, int, bool, double, double>? ReflectedAmountFormula;
    public static Func<int, int, int>? RemainingHitsFormula;

    public static double ComputeReflectedAmount(double stored, int hitsLeft, bool consumeAll)
    {
        double code = consumeAll ? stored * hitsLeft : stored;
        return ReflectedAmountFormula is { } f ? f(stored, hitsLeft, consumeAll, code) : code;
    }

    public static int ComputeRemainingHits(int hitsLeft)
    {
        int code = Math.Max(0, hitsLeft - 1);
        return RemainingHitsFormula is { } f ? f(hitsLeft, code) : code;
    }

    public readonly record struct ReflectedStack(double Stored, int IgnorePhysicalReductionChance = 0, int OverwhelmPhysicalReductionPct = 0);

    readonly List<(double Stored, int HitsLeft, double ExpiresAt, int IgnorePhysicalReductionChance, int OverwhelmPhysicalReductionPct)> _stacks = [];
    double _cannotBeImpaledUntil = double.NegativeInfinity;

    public int Stacks => _stacks.Count;

    /// <summary>Stored physical damage after the most recent expiry/consumption observation.</summary>
    public double Bonus => _stacks.Sum(s => s.Stored);

    public void Expire(double now) => _stacks.RemoveAll(s => s.ExpiresAt <= now);

    /// <summary>Expires stale stacks and returns the live count at <paramref name="now"/>.</summary>
    public int LiveStacks(double now) { Expire(now); return _stacks.Count; }

    /// <summary>Store the rolled physical damage including the inflicting critical multiplier, before target mitigation.
    /// Effect, hit count, expiry, and creator physical-reduction modifiers are captured at application; subsequent source changes do not rewrite an instance.</summary>
    public bool Apply(double physicalDamage, double now = 0, int effectPercent = 0,
        int? hits = null, double? duration = null)
    {
        Expire(now);
        return Store(physicalDamage, now, effectPercent, hits ?? HitsPerStack, duration ?? BaseDuration, 1, 0, 0);
    }

    bool Store(double physicalDamage, double now, int effectPercent, int hits, double duration, int count,
        int ignorePhysicalReductionChance, int overwhelmPhysicalReductionPct)
    {
        if (now < _cannotBeImpaledUntil) return false;
        double code = physicalDamage * StoredShare * Math.Max(0, 1 + effectPercent / 100.0);
        double stored = StoredDamageFormula is { } f ? f(physicalDamage, StoredShare, effectPercent, code) : code;
        if (!double.IsFinite(stored) || stored <= 0 || hits <= 0 || !double.IsFinite(duration) || duration <= 0) return false;
        for (int i = 0; i < count; i++)
            _stacks.Add((stored, hits, now + duration, ignorePhysicalReductionChance, overwhelmPhysicalReductionPct));
        return true;
    }

    /// <summary>
    /// A hit has landed, so every impale already on the target lasts one hit fewer; expired ones drop off.
    /// Call this before <see cref="Apply"/> for the same hit, or the new stack would lose one of its five hits.
    /// </summary>
    public void AfterHit(double now = 0) => AfterHit(now, skipIndex: -1);

    void AfterHit(double now, int skipIndex)
    {
        Expire(now);
        for (int i = _stacks.Count - 1; i >= 0; i--)
        {
            if (i == skipIndex) continue;
            var stack = _stacks[i];
            if (stack.HitsLeft <= 1) _stacks.RemoveAt(i);
            else _stacks[i] = (stack.Stored, ComputeRemainingHits(stack.HitsLeft), stack.ExpiresAt,
                stack.IgnorePhysicalReductionChance, stack.OverwhelmPhysicalReductionPct);
        }
    }

    /// <summary>A successful impale can also apply to a nearby enemy without registering a hit on it.</summary>
    public bool Spread(double physicalDamage, double now, ImpaleStats.Settings settings, Random random, int avoidChance)
    {
        Expire(now);
        return TryInflict(physicalDamage, now, settings, random, avoidChance);
    }

    /// <summary>Attempts to apply <paramref name="applications"/> stacks at <paramref name="now"/>, preserving the creator's physical-reduction modifiers.</summary>
    public bool TryInflict(double physicalDamage, double now, int effectPercent, int hits, double duration,
        int applications, double reapplicationDelay, Random random, int avoidChance = 0,
        int ignorePhysicalReductionChance = 0, int overwhelmPhysicalReductionPct = 0)
    {
        Expire(now);
        if (now < _cannotBeImpaledUntil
            || avoidChance > 0 && random.Next(100) < Math.Clamp(avoidChance, 0, 100)) return false;
        bool applied = Store(physicalDamage, now, effectPercent, hits, duration, Math.Max(1, applications),
            ignorePhysicalReductionChance, overwhelmPhysicalReductionPct);
        if (applied && reapplicationDelay > 0) _cannotBeImpaledUntil = now + reapplicationDelay;
        return applied;
    }

    bool TryInflict(double physicalDamage, double now, ImpaleStats.Settings settings, Random random, int avoidChance)
    {
        if (now < _cannotBeImpaledUntil
            || avoidChance > 0 && random.Next(100) < Math.Clamp(avoidChance, 0, 100)) return false;
        bool applied = Store(physicalDamage, now, settings.EffectPercent, settings.Hits, settings.Duration,
            Math.Max(1, settings.Applications), 0, 0);
        if (applied && settings.ReapplicationDelay > 0) _cannotBeImpaledUntil = now + settings.ReapplicationDelay;
        return applied;
    }

    /// <summary>Zero-allocation summary of live stacks and their longest and earliest expiries for monster buff presentation.</summary>
    public (int Stacks, double LongestUntil, double EarliestUntil) ActivePresentation(double now)
    {
        int stacks = 0;
        double longest = double.NegativeInfinity;
        double earliest = double.PositiveInfinity;
        for (int i = 0; i < _stacks.Count; i++)
        {
            double expires = _stacks[i].ExpiresAt;
            if (expires <= now) continue;
            stacks++;
            if (expires > longest) longest = expires;
            if (expires < earliest) earliest = expires;
        }
        return (stacks, longest, earliest);
    }

    /// <summary>Collects live stacks into <paramref name="into"/> before stepping or consuming remaining hits.</summary>
    public void Trigger(double now, bool consumeAll, bool consumeHit, List<ReflectedStack> into,
        bool preserveStrongest = false)
    {
        into.Clear();
        Expire(now);
        if (_stacks.Count == 0) return;
        int strongestIndex = -1;
        double strongestStored = -1;
        for (int i = 0; i < _stacks.Count; i++)
        {
            var stack = _stacks[i];
            if (preserveStrongest && stack.Stored > strongestStored)
            {
                strongestStored = stack.Stored;
                strongestIndex = i;
            }
            double amount = ComputeReflectedAmount(stack.Stored, stack.HitsLeft, consumeAll);
            into.Add(new(amount, stack.IgnorePhysicalReductionChance, stack.OverwhelmPhysicalReductionPct));
        }
        if (consumeAll) _stacks.Clear();
        else if (consumeHit) AfterHit(now, preserveStrongest ? strongestIndex : -1);
    }

    public (double Reflected, bool Applied) OnHit(double physicalDamage, double now, ImpaleStats.Settings settings, Random random,
        int avoidChance = 0)
    {
        Expire(now);
        double reflected = Bonus;
        AfterHit(now);
        bool applied = physicalDamage > 0 && settings.Chance > 0 && random.Next(100) < settings.Chance
            && TryInflict(physicalDamage, now, settings, random, avoidChance);
        return (reflected, applied);
    }

    /// <summary>Removes the live impales and returns their count and total damage remaining across all hits.</summary>
    public (int Count, double Reflected) Consume(double now)
    {
        Expire(now);
        var remaining = (Count: _stacks.Count, Reflected: 0d);
        foreach (var stack in _stacks) remaining.Reflected += stack.Stored * stack.HitsLeft;
        _stacks.Clear();
        return remaining;
    }

    public void Clear() => _stacks.Clear();
}
