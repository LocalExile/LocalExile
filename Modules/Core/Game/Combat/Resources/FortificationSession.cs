

using GameServer.Core.Protocol.Instance;

/// <summary>Serialized by the owner's combat lock. All deadlines and recovery use that owner's game clock.</summary>
public sealed class FortificationSession
{
    public const uint OnMeleeHit = Stat.FortifyOnHit;
    public const uint ChanceOnMeleeHit = Stat.ChanceToFortifyOnMeleeHitPlusPct;
    public const uint DirectMeleeHitDurationMilliseconds = Stat.GainFortifyOnMeleeHitMs;
    public const uint ChanceOnStun = Stat.ChanceToFortifyOnMeleeStunPct;
    public const uint CannotGain = Stat.CannotGainFortificationFromHits;
    public const uint Current = Stat.CurrentFortification, Uncapped = Stat.UncappedCurrentFortification;
    public const uint Maximum = Stat.VirtualMaxFortification;
    public const uint Regeneration = Stat.LifeRegenerationRatePerMinutePct;
    public const uint AttackSpeed = Stat.AttackSpeedPlusPct;
    public readonly FortificationState State = new();
    public FortificationState.Value Value { get; private set; } = new(0, 0, 20, null);
    public int AddedMaximum { get; private set; }
    public int RegenPerStack { get; private set; }
    public int SpeedPerStack { get; private set; }
    public long Revision { get; private set; }
    public long PresentedRevision = -1;
    /// <summary>The stacks, their maximum or their effects changed (the stat steps that read them run again).</summary>
    public Action? Changed;
    void Bump() { Revision++; Changed?.Invoke(); }
    public ushort Buff;
    double accountedStackSeconds, regenerationPerStack, recovery;
    // Recovery can advance before the resource tick. Keep the exact rates until that tick settles its pulses.
    List<(double From, double Until, double Rate)>? recoveryIntervals;
    double recoveryTimelineStart = double.NegativeInfinity, recoveryTimelineTime = double.NegativeInfinity;
    double? snapshotTime;
    public void SetExpiryRate(double now, double rate)
    {
        now = snapshotTime ?? now;
        Read(now);
        if (State.ExpiryRate != rate) Bump();
        State.SetExpiryRate(now, rate);
        Read(now);
    }

    public IDisposable Capture(double now)
    {
        double? previous = snapshotTime;
        Read(now);
        snapshotTime ??= now;
        return new Snapshot(() => snapshotTime = previous);
    }

    sealed class Snapshot(Action release) : IDisposable
    {
        public void Dispose() => release();
    }

    public FortificationState.Value Read(double now)
    {
        now = snapshotTime ?? now;
        var before = Value;
        Value = State.Read(now, AddedMaximum);
        recovery += (State.StackSeconds - accountedStackSeconds) * regenerationPerStack;
        accountedStackSeconds = State.StackSeconds;
        if (before != Value) Bump();
        return Value;
    }

    public FortificationState.Value Read(double now, int addedMaximum, int additiveFloor, int minimumOverride) =>
        State.Read(snapshotTime ?? now, addedMaximum, additiveFloor, minimumOverride);

    public FortificationState.Value Observe(double now, Func<uint, int> get)
    {
        Read(now); // Settle the previous cap and recovery inputs before adopting new sources.
        int speed = get(FortificationState.AttackSpeedPerStack), regen = get(FortificationState.LifeRegenPerStack);
        // "+1 to maximum Fortification per 5" (the Crusader helmet suffix) counts whole fives, plus Focused suffix.
        int added = get(FortificationState.MaximumStat) + get(Stat.MaxFortificationPlus1Per5) / 5
            + (get(Stat.HasFocus) != 0 ? get(Stat.MaxFortificationWhileFocusedPlus1Per5) / 5 : 0);
        if (speed != SpeedPerStack || regen != RegenPerStack || added != AddedMaximum) Bump();
        (SpeedPerStack, RegenPerStack, AddedMaximum) = (speed, regen, added);
        return Read(now);
    }

    public void ConfigureRecovery(double now, uint maximumLife, bool finalRegenerationOverride,
        double regenerationMultiplier = 1) =>
        ConfigureRecovery(now, maximumLife, finalRegenerationOverride, regenerationMultiplier, samplePulses: false);

    internal void ConfigureRecovery(double now, uint maximumLife, bool finalRegenerationOverride,
        double regenerationMultiplier, bool samplePulses)
    {
        Read(now);
        regenerationPerStack = finalRegenerationOverride ? 0
            : maximumLife * (double)RegenPerStack / 6000 * regenerationMultiplier;
        if (samplePulses)
            State.RecoveryInterval ??= RecordRecoveryInterval;
        else
        {
            State.RecoveryInterval = null;
            recoveryIntervals?.Clear();
            recoveryTimelineStart = recoveryTimelineTime = double.NegativeInfinity;
        }
    }

    void RecordRecoveryInterval(double from, double until, long stacks)
    {
        if (double.IsNegativeInfinity(recoveryTimelineStart)) recoveryTimelineStart = from;
        recoveryTimelineTime = until;
        double rate = stacks * regenerationPerStack;
        if (rate == 0) return;
        var intervals = recoveryIntervals ??= [];
        if (intervals.Count > 0 && intervals[^1] is var previous && previous.Until == from && previous.Rate == rate)
            intervals[^1] = (previous.From, until, rate);
        else
            intervals.Add((from, until, rate));
    }

    internal double RecoveryRateAt(double at)
    {
        // Before anything was recorded (the state advanced from its start, e.g. by SetRecoveryFloors) the stacks now hold.
        if (at >= recoveryTimelineTime && at >= State.Time || at < recoveryTimelineStart || double.IsNegativeInfinity(recoveryTimelineStart))
            return State.RecoveryStacksAt(at) * regenerationPerStack;
        if (recoveryIntervals is not null)
            foreach (var interval in recoveryIntervals)
                if (interval.From <= at && at < interval.Until) return interval.Rate;
        return 0;
    }

    public double TakeRecovery(double now) => TakeRecovery(now, now);

    internal double TakeRecovery(double now, double settledThrough)
    {
        Read(now);
        recoveryIntervals?.RemoveAll(interval => interval.Until <= settledThrough);
        double result = recovery;
        recovery = 0;
        return result;
    }

    public int TakeExpiredStacks(double now)
    {
        Read(now);
        return State.TakeExpiredStacks();
    }

    internal bool GrantFromAlly(double now, double duration, Func<uint, int> get)
    {
        Observe(now, get);
        if (get(CannotGain) != 0 || !State.GrantExplicitStacks(now, FortificationState.BaseMaximum,
            get(FortificationState.DurationStat), duration)) return false;
        Bump();
        Read(now);
        return true;
    }

    public bool Hit(double now, decimal rawDamage, decimal maximumLife,
        GameServer.Core.Protocol.Instance.MonsterRarity rarity, Func<uint, int> get, Random random)
    {
        Observe(now, get);
        if (get(CannotGain) != 0 || get(Stat.YouHaveYourMaximumFortification) != 0) return false;
        double directDuration = get(DirectMeleeHitDurationMilliseconds) / 1000.0;
        bool always = get(OnMeleeHit) != 0 || directDuration > 0;
        int chance = Math.Clamp(get(ChanceOnMeleeHit), 0, 100);
        if (!always && (chance == 0 || random.Next(100) >= chance)) return false;
        int count = FortificationGainModel.Calculate(rawDamage, maximumLife, rarity, Value.Maximum,
            FortificationGainModel.Modifiers.From(get));
        if (!State.TryGrantFromHit(now, count, get(FortificationState.DurationStat),
            directDuration > 0 ? directDuration : FortificationState.BaseDurationSeconds)) return false;
        Bump();
        Read(now);
        return true;
    }

    /// <summary>"Melee Hits which Stun have X% chance to Fortify" (wiki Fortification): one roll on a successful melee
    /// stun; the stacks use <see cref="FortificationGainModel"/> with the hit's raw damage and the target's life and
    /// rarity, as <see cref="Hit"/> does.</summary>
    public bool FortifyFromStun(double now, decimal rawDamage, decimal maximumLife, MonsterRarity rarity,
        Func<uint, int> get, Random random)
    {
        Observe(now, get);
        if (get(CannotGain) != 0 || get(Stat.YouHaveYourMaximumFortification) != 0) return false;
        int chance = Math.Clamp(get(ChanceOnStun), 0, 100);
        if (chance == 0 || random.Next(100) >= chance) return false;
        int count = FortificationGainModel.Calculate(rawDamage, maximumLife, rarity, Value.Maximum,
            FortificationGainModel.Modifiers.From(get));
        if (count <= 0 || !State.TryGrantFromHit(now, count, get(FortificationState.DurationStat))) return false;
        Bump();
        Read(now);
        return true;
    }

    public void Clear()
    {
        bool changed = Value.Uncapped != 0;
        State.Clear();
        Value = new(0, 0, FortificationState.Maximum(AddedMaximum), null);
        accountedStackSeconds = regenerationPerStack = recovery = 0;
        recoveryIntervals?.Clear();
        recoveryTimelineStart = recoveryTimelineTime = double.NegativeInfinity;
        if (changed) Bump();
    }

    /// <summary>Overheat Support: removes every effective stack and returns how many there were (the capped current
    /// value). The stacks' accumulated regeneration is settled first, so the life recovery already earned is kept.</summary>
    public int ConsumeAll(double now)
    {
        Read(now);
        int consumed = Value.Current;
        if (consumed == 0) return 0;
        State.Clear();
        Value = new(0, 0, FortificationState.Maximum(AddedMaximum), null);
        accountedStackSeconds = 0;
        Bump();
        return consumed;
    }

    public void Restore(FortificationState.Transfer transfer, double now)
    {
        Clear();
        State.Restore(transfer, now);
        Read(now);
    }
}
