/// <summary>
/// Each impale stores a share of the actual physical hit before defender mitigation. A later hit of any type
/// triggers one separate reflected physical hit from all live impales. Instances expire independently by time
/// or remaining hit count; there is no separate five-stack cap. Callers hold the target's state lock.
/// </summary>
public sealed class ImpaleState
{
    public const int HitsPerStack = 5;
    public const double BaseDuration = 8;
    public const double StoredShare = 0.10;

    public readonly record struct ReflectedStack(double Stored, int IgnorePhysicalReductionChance = 0, int OverwhelmPhysicalReductionPct = 0);

    readonly record struct Stack(double Stored, double MatureStored, double MaturesAt, int HitsLeft, double ExpiresAt,
        int IgnorePhysicalReductionChance, int OverwhelmPhysicalReductionPct)
    {
        public double StoredAt(double now) => now >= MaturesAt ? MatureStored : Stored;
    }

    readonly List<Stack> _stacks = [];
    double _cannotBeImpaledUntil = double.NegativeInfinity;
    int _lastStoredCount, _lastStoredEffect;
    ulong _nextStoredToken, _lastStoredToken;

    public ulong LastStoredToken => _lastStoredToken;

    public int Stacks => _stacks.Count;

    /// <summary>Stored physical damage after the most recent expiry/consumption observation.</summary>
    public double Bonus
    {
        get
        {
            double total = 0;
            for (int i = 0; i < _stacks.Count; i++) total += _stacks[i].Stored;
            return total;
        }
    }

    public double BonusAt(double now)
    {
        double total = 0;
        for (int i = 0; i < _stacks.Count; i++) total += _stacks[i].StoredAt(now);
        return total;
    }

    public void Expire(double now)
    {
        for (int i = _stacks.Count - 1; i >= 0; i--)
            if (_stacks[i].ExpiresAt <= now) _stacks.RemoveAt(i);
    }

    /// <summary>Expires stale stacks and returns the live count at <paramref name="now"/>.</summary>
    public int LiveStacks(double now) { Expire(now); return _stacks.Count; }

    /// <summary>Store the rolled physical damage including the inflicting critical multiplier, before target mitigation.
    /// Effect, hit count, expiry, and creator physical-reduction modifiers are captured at application; subsequent source changes do not rewrite an instance.</summary>
    public bool Apply(double physicalDamage, double now = 0, int effectPercent = 0,
        int hits = HitsPerStack, double duration = BaseDuration)
    {
        Expire(now);
        return Store(physicalDamage, now, effectPercent, hits, duration, 1, 0, 0);
    }

    static readonly string[] StoredInputs = ["physical_damage", "stored_share", "effect_percent"];
    static readonly string[] RemainingHitsInputs = ["hits_left"];
    static readonly string[] ReflectedInputs = ["stored", "hits_left", "consume_all"];

    bool Store(double physicalDamage, double now, int effectPercent, int hits, double duration, int count,
        int ignorePhysicalReductionChance, int overwhelmPhysicalReductionPct, int matureEffectPercent = 0)
    {
        if (now < _cannotBeImpaledUntil) return false;
        bool hasOverrides = Quantities.HasOverrides;
        double storedShare = !hasOverrides ? StoredShare : Quantities.Constant("impale_stored_damage_%", StoredShare * 100.0) / 100.0;
        double stored = physicalDamage * storedShare * Math.Max(0, 1 + effectPercent / 100.0);
        if (hasOverrides)
            stored = Quantities.OfDouble("impale_stored_damage", stored, StoredInputs, [physicalDamage, storedShare, effectPercent]);
        if (!double.IsFinite(stored) || stored <= 0 || hits <= 0 || !double.IsFinite(duration) || duration <= 0) return false;
        double mature = matureEffectPercent == 0 ? stored
            : stored * Math.Max(0, 100L + effectPercent + matureEffectPercent) / (100L + effectPercent);
        for (int i = 0; i < count; i++)
            _stacks.Add(new(stored, mature, now + 1, hits, now + duration, ignorePhysicalReductionChance, overwhelmPhysicalReductionPct));
        _lastStoredCount = count;
        _lastStoredEffect = effectPercent;
        _lastStoredToken = ++_nextStoredToken;
        return true;
    }

    /// <summary>Adjusts the exact impale stacks recorded under <paramref name="token"/> when that same hit also
    /// satisfied an ailment condition (e.g. Vicious Skewering when bleeding is inflicted).</summary>
    public bool ScaleStoredByToken(ulong token, int extraEffectPercent)
    {
        if (extraEffectPercent == 0 || token == 0 || _lastStoredToken != token || _lastStoredCount <= 0) return false;
        int count = Math.Min(_lastStoredCount, _stacks.Count);
        _lastStoredCount = 0;
        _lastStoredToken = 0;
        double oldFactor = Math.Max(0, 1 + _lastStoredEffect / 100.0);
        if (count <= 0 || oldFactor <= 0) return false;
        double ratio = Math.Max(0, 1 + ((long)_lastStoredEffect + extraEffectPercent) / 100.0) / oldFactor;
        for (int i = _stacks.Count - count; i < _stacks.Count; i++)
        {
            var s = _stacks[i];
            _stacks[i] = s with { Stored = s.Stored * ratio, MatureStored = Math.Max(0, s.MatureStored + s.Stored * (ratio - 1)) };
        }
        return true;
    }

    /// <summary>
    /// A hit has landed, so every impale already on the target lasts one hit fewer; expired ones drop off.
    /// Call this before <see cref="Apply"/> for the same hit, or the new stack would lose one of its five hits.
    /// </summary>
    public void AfterHit(double now = 0)
    {
        Expire(now);
        SpendHits(-1);
    }

    void SpendHits(int preserved)
    {
        for (int i = _stacks.Count - 1; i >= 0; i--)
        {
            if (i == preserved) continue;
            var stack = _stacks[i];
            int nextHits = stack.HitsLeft - 1;
            if (Quantities.HasOverrides)
                nextHits = (int)Math.Clamp(Quantities.Of("impale_remaining_hits", nextHits, RemainingHitsInputs, [stack.HitsLeft]), 0, int.MaxValue);
            if (nextHits <= 0) _stacks.RemoveAt(i);
            else _stacks[i] = stack with { HitsLeft = nextHits };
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
        int ignorePhysicalReductionChance = 0, int overwhelmPhysicalReductionPct = 0) =>
        TryInflict(physicalDamage, now, effectPercent, hits, duration, applications, reapplicationDelay, random,
            avoidChance, ignorePhysicalReductionChance, overwhelmPhysicalReductionPct, matureEffectPercent: 0);

    public bool TryInflict(double physicalDamage, double now, int effectPercent, int hits, double duration,
        int applications, double reapplicationDelay, Random random, int avoidChance,
        int ignorePhysicalReductionChance, int overwhelmPhysicalReductionPct, int matureEffectPercent)
    {
        Expire(now);
        if (now < _cannotBeImpaledUntil
            || avoidChance > 0 && random.Next(100) < Math.Clamp(avoidChance, 0, 100)) return false;
        bool applied = Store(physicalDamage, now, effectPercent, hits, duration, Math.Max(1, applications),
            ignorePhysicalReductionChance, overwhelmPhysicalReductionPct, matureEffectPercent);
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
    public void Trigger(double now, bool consumeAll, bool consumeHit, List<ReflectedStack> into) =>
        Trigger(now, consumeAll, consumeHit, into, preserveStrongest: false);

    public void Trigger(double now, bool consumeAll, bool consumeHit, List<ReflectedStack> into, bool preserveStrongest)
    {
        into.Clear();
        Expire(now);
        if (_stacks.Count == 0) return;
        int preserved = -1;
        double strongest = double.NegativeInfinity;
        for (int i = 0; i < _stacks.Count; i++)
        {
            var stack = _stacks[i];
            double stored = stack.StoredAt(now);
            // Compare damage at contact, including any matured bonus. A tie preserves only the oldest stack.
            if (preserveStrongest && stored > strongest)
            {
                strongest = stored;
                preserved = i;
            }
            double amount = consumeAll ? stored * stack.HitsLeft : stored;
            if (Quantities.HasOverrides)
                amount = Quantities.OfDouble("impale_reflected_amount", amount, ReflectedInputs, [stored, stack.HitsLeft, consumeAll ? 1 : 0]);
            into.Add(new(amount, stack.IgnorePhysicalReductionChance, stack.OverwhelmPhysicalReductionPct));
        }
        if (consumeAll) _stacks.Clear();
        else if (consumeHit) SpendHits(preserved);
    }

    public (double Reflected, bool Applied) OnHit(double physicalDamage, double now, ImpaleStats.Settings settings, Random random,
        int avoidChance = 0)
    {
        Expire(now);
        double reflected = BonusAt(now);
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
        foreach (var stack in _stacks) remaining.Reflected += stack.StoredAt(now) * stack.HitsLeft;
        _stacks.Clear();
        return remaining;
    }

    public void Clear() => _stacks.Clear();
}
