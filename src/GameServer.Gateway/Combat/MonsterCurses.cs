/// <summary>Recipient-owned curse slots. No module callbacks or catalogue mutations survive a reload.</summary>
public sealed class MonsterCurses(Action? changed = null)
{
    public sealed record EndTrigger(ushort Skill, int Effect, GemSourceLifetimes.SourceLifetime Source)
    {
        public uint? Owner { get; init; }
    }
    public sealed record DelayedBuff(ushort Row, double StartsAt, IReadOnlyDictionary<uint, int> Stats);
    public sealed record HexTransfer(string Effect, double Radius, IReadOnlyDictionary<uint, int> SkillStats,
        IReadOnlyDictionary<uint, int> CasterStats, int AddedEffect, double EffectMultiplier);

    public sealed record Magnitude(IReadOnlyDictionary<uint, int> BaseStats, int Increased, double More, int Amplify)
    {
        static readonly string[] FactorInputs = ["increased", "received", "amplified", "amplify"],
            ScaledInputs = ["base_value", "factor", "more"];

        public IReadOnlyDictionary<uint, int> Scale(int received, bool amplified)
        {
            double factor = Math.Max(0, 1 + ((long)Increased + received + (amplified ? Amplify : 0)) / 100d);
            if (!Quantities.HasOverrides)
                return BaseStats.ToDictionary(p => p.Key, p => (int)Math.Truncate(p.Value * factor * More));
            factor = Math.Max(0, Quantities.OfDouble("curse_magnitude_factor", factor, FactorInputs, [Increased, received, amplified ? 1 : 0, Amplify]));
            return BaseStats.ToDictionary(p => p.Key, p =>
            {
                int code = (int)Math.Clamp(Math.Truncate(p.Value * factor * More), int.MinValue, int.MaxValue);
                return (int)Math.Clamp(Quantities.OfDouble("curse_magnitude_scaled_stat", code, ScaledInputs, [p.Value, factor, More]), int.MinValue, int.MaxValue);
            });
        }
        /// <summary>The effect as a percentage of the curse's base effect.</summary>
        public double Percent(int received, bool amplified) =>
            Math.Max(0, 1 + ((long)Increased + received + (amplified ? Amplify : 0)) / 100d) * More * 100;
    }

    public sealed record Curse(uint Caster, string Effect, ushort Skill, ushort Row, ushort Buff,
        double Applied, double Until, bool Aura, bool Mark, IReadOnlyDictionary<uint, int> Stats)
    {
        public bool IsActiveAt(double now) => Applied <= now && now < Until;
        public bool RemainsOnDeath { get; init; }
        public int LifeRegenerationPct { get; init; }
        public int CursedDamageTaken { get; init; }
        /// <summary>The caster's Marked Enemy damage taken and Accuracy Rating (Mark the Prey), in percent. The client
        /// keeps the accuracy in a buff of its own (marked_enemy_accuracy), so the mark's effect does not scale them.</summary>
        public int MarkedDamageTaken { get; init; }
        public int MarkedAccuracyPct { get; init; }
        /// <summary>The movement speed this curse reduces while it lasts (a hinder); 0: none.</summary>
        public int HinderPct { get; init; }
        /// <summary>What this curse's hinder adds while it lasts: the life regeneration it takes away and the chaos damage taken, in percent.</summary>
        public int HinderRegenerationReduction { get; init; }
        public int HinderChaosTaken { get; init; }
        public int TransferChance { get; init; }
        public Magnitude? TransferMarkMagnitude { get; init; }
        public HexTransfer? Transfer { get; init; }
        public bool PreventsCriticalStrikes { get; init; }
        public bool PreventsEnergyShieldRecharge { get; init; }
        public bool PreventsLifeRegeneration { get; init; }
        public bool Unnerves { get; init; }
        public double Rate { get; init; } = 1;
        public double SkillEffectSeconds { get; init; }
        public bool UsesBaseExpiryRate { get; init; }
        public bool FixedExpiryRate { get; init; }
        public DelayedBuff? Delayed { get; init; }
        public ushort VisibleRow(double now) => Delayed is { } later && now >= later.StartsAt ? later.Row : Row;
        public double AmplifiesAt { get; init; } = double.PositiveInfinity;
        public double MaledictionAt { get; init; } = double.PositiveInfinity;
        /// <summary>A hinder that starts late in the curse (The Felbog Fang: 25% of its duration expired) and when.</summary>
        public int LateHinderPct { get; init; }
        public double LateHinderAt { get; init; } = double.PositiveInfinity;
        /// <summary>When this curse starts to hinder this recipient (infinity: never). A late hinder of a transferred curse can be older than the curse.</summary>
        public double HindersFrom => HinderPct > 0 ? Applied : LateHinderPct > 0 ? Math.Max(Applied, LateHinderAt) : double.PositiveInfinity;
        /// <summary>Damage taken added late in the curse (The Felbog Fang: 75% of its duration expired) and when.</summary>
        public int LateDamageTaken { get; init; }
        public double LateDamageTakenAt { get; init; } = double.PositiveInfinity;
        /// <summary>Fated End: the increased effect gained so far, when the next 20% come (real seconds, not the curse's clock), and the
        /// percentage of base effect that ends the hex (0: none).</summary>
        public int Gained { get; init; }
        public double GainsAt { get; init; } = double.PositiveInfinity;
        public int EndsAtEffect { get; init; }
        public double SoulAt { get; init; } = double.PositiveInfinity;
        public IReadOnlyDictionary<uint, int>? AmplifiedStats { get; init; }
        public Magnitude? EffectMagnitude { get; init; }
        public bool HasAmplified { get; init; }
        public int ExpandedCapacity { get; init; }
        public bool IgnoresLimit { get; init; }
        public bool TrackMarkDamageTimeline { get; init; }
        public (int Radius, double Seconds, int FireArt, int CausticArt)? AlchemistGround { get; init; }
        public EndTrigger? TriggerOnEnd { get; init; }
        public uint BuffCaster { get; init; } = Caster;
        public uint LimitOwner { get; init; } = Caster;
        public uint OwnerPlayerId { get; init; }
        public int SkillEffect { get; init; }
        public GemSourceLifetimes.SourceLifetime? SourceLifetime { get; init; }
        /// <summary>1-based shared target curse slot (#1..#N) filled highest-slot-first; 0 for <see cref="IgnoresLimit"/>.</summary>
        public int Slot { get; internal set; }
        /// <summary>Cached hexproof-ignore roll outcome for persistent curse auras with partial chance.</summary>
        public bool? HexproofIgnored { get; init; }
    }
    public readonly Dictionary<(uint Caster, string Effect), Curse> All = [];
    public readonly Dictionary<(uint Caster, string Effect), Curse> Presented = [];
    public readonly HashSet<uint> PresentedStats = [];
    public int Version, PresentedVersion;
    public bool HexTransferResolved { get; set; }
    public int ReceivedCurseEffect { get; private set; }
    Dictionary<(uint Caster, string Effect), Curse>? parallelHexes;
    static readonly Dictionary<uint, int> EmptyStats = [];
    Dictionary<uint, int> stats = [];
    double allAppliedAt = double.NegativeInfinity, firstExpiry = double.PositiveInfinity;
    bool hasRegenerationReduction, hasHinderRegeneration, hasHinderChaosTaken;
    double nextSoulAt = double.PositiveInfinity;
    bool hasHinder, hasUnnerve, hasCursedDamageTaken, hasCriticalPrevention, hasDelayedBuff, hasMalediction;
    List<Curse>? endedTriggers;
    List<uint>? soulRecipients;
    List<(double From, double Until, int Percent)>? endedRegeneration;
    List<(double From, double Until, int Percent)>? endedHinders;
    List<(double From, double Until)>? endedRechargeBlocks;
    List<(uint Caster, double From, double Until)>? endedMarks;

    public IEnumerable<Curse> Applications => parallelHexes is { Count: > 0 } concurrent
        ? All.Values.Concat(concurrent.Values) : All.Values;

    public Curse? FindApplication(uint caster, string effect, bool ignoresLimit)
    {
        var key = (caster, effect);
        if (All.GetValueOrDefault(key) is { } primary && primary.IgnoresLimit == ignoresLimit) return primary;
        return ignoresLimit ? parallelHexes?.GetValueOrDefault(key) : null;
    }

    public Curse? ForPresentation(uint caster, string effect, bool dead, bool corpseConsumed)
    {
        var key = (caster, effect);
        var primary = All.GetValueOrDefault(key);
        var other = parallelHexes?.GetValueOrDefault(key);
        if (dead)
        {
            if (corpseConsumed) return null;
            if (primary?.RemainsOnDeath != true) primary = null;
            if (other?.RemainsOnDeath != true) other = null;
        }
        return primary is null || other is not null && Strength(other) > Strength(primary) ? other : primary;
    }

    static long Strength(Curse curse) => curse.Stats.Sum(p => Math.Abs((long)p.Value));

    public bool HasActive(double now) => HasActive(now, includeMarks: true);

    public bool HasActive(double now, bool includeMarks)
    {
        foreach (var curse in All.Values)
            if ((includeMarks || !curse.Mark) && ActiveCopy(curse, now)) return true;
        return false;
    }

    bool ActiveCopy(Curse primary, double now) => primary.IsActiveAt(now)
        || parallelHexes is not null && parallelHexes.TryGetValue((primary.Caster, primary.Effect), out var other)
            && other.IsActiveAt(now);

    public int CountActive(double now) => CountActive(now, includeMarks: true);

    public int CountActive(double now, bool includeMarks)
    {
        // Shared slots are small. Count the lowest active caster id per effect without allocating a set per hit.
        int count = 0;
        foreach (var curse in All.Values)
        {
            if (!includeMarks && curse.Mark || !ActiveCopy(curse, now)) continue;
            bool counted = false;
            if (All.Count > 1)
                foreach (var other in All.Values)
                    if (other.Caster < curse.Caster && other.Effect == curse.Effect && ActiveCopy(other, now))
                    {
                        counted = true;
                        break;
                    }
            if (!counted) count++;
        }
        return count;
    }

    public bool PreventsCritical(double now)
    {
        if (!hasCriticalPrevention) return false;
        foreach (var curse in Applications)
            if (curse.PreventsCriticalStrikes && curse.IsActiveAt(now)) return true;
        return false;
    }
    public int DelayedStat(uint stat, double now)
    {
        if (!hasDelayedBuff) return 0;
        int value = 0;
        foreach (var curse in Applications)
            if (curse.Delayed is { } later && now >= later.StartsAt && curse.IsActiveAt(now))
                value = Math.Max(value, later.Stats.GetValueOrDefault(stat));
        return value;
    }


    public bool PreventsRegeneration(double now)
    {
        foreach (var curse in Applications)
            if (curse.PreventsLifeRegeneration && curse.IsActiveAt(now)) return true;
        return false;
    }
    public int this[uint stat] => stats.GetValueOrDefault(stat);
    public IReadOnlyDictionary<uint, int> Stats => stats;

    // Hits can precede the expiry sweep. Keep the cached aggregate on the common path and
    // reselect whole applications only when the requested instant cuts across their lifetimes.
    public IReadOnlyDictionary<uint, int> StatsAt(double now)
    {
        if (double.IsNaN(now)) return EmptyStats;
        if (now >= allAppliedAt && now < firstExpiry) return stats;
        return Aggregate(ActiveAt(now));
    }

    IEnumerable<Curse> ActiveAt(double now)
    {
        foreach (var curse in Applications)
            if (curse.Applied <= now && now < curse.Until) yield return curse;
    }

    public bool HasMark(double now)
    {
        foreach (var mark in All.Values)
            if (mark.Mark && ActiveCopy(mark, now)) return true;
        return false;
    }

    public bool HasMark(uint caster, double now)
    {
        foreach (var mark in All.Values)
            if (mark.Mark && mark.Caster == caster && ActiveCopy(mark, now)) return true;
        return false;
    }

    /// <summary>Mark applications that still overlap the recipient's unsettled damage time.</summary>
    public IEnumerable<(double From, double Until)> MarkPeriods(uint caster, double from)
    {
        if (endedMarks is not null)
            foreach (var period in endedMarks)
                if (period.Caster == caster && period.Until > from) yield return (period.From, period.Until);
        foreach (var mark in All.Values)
            if (mark.Mark && mark.Caster == caster && mark.Until > from) yield return (mark.Applied, mark.Until);
    }

    public void ForgetMarkPeriods(uint caster, double through) =>
        endedMarks?.RemoveAll(period => period.Caster == caster && period.Until <= through);

    public bool Malediction(double now)
    {
        if (!hasMalediction) return false;
        foreach (var curse in Applications)
            if (curse.MaledictionAt <= now && curse.IsActiveAt(now)) return true;
        return false;
    }

    /// <summary>The strongest hinder the running curses apply and the latest end of those curses.</summary>
    public (double Until, int Pct) Hinder(double now)
    {
        if (!hasHinder) return (double.NegativeInfinity, 0);
        double until = double.NegativeInfinity;
        int pct = 0;
        foreach (var curse in Applications)
        {
            int own = curse.LateHinderAt <= now ? Math.Max(curse.HinderPct, curse.LateHinderPct) : curse.HinderPct;
            if (own <= 0 || !curse.IsActiveAt(now)) continue;
            pct = Math.Max(pct, own);
            until = Math.Max(until, curse.Until);
        }
        return (until, pct);
    }

    /// <summary>The strongest chaos damage taken the running hinders of the curses add.</summary>
    public int HinderChaosDamageTaken(double now)
    {
        if (!hasHinderChaosTaken) return 0;
        int pct = 0;
        foreach (var curse in Applications)
            if (curse.HindersFrom <= now && curse.Until > now) pct = Math.Max(pct, curse.HinderChaosTaken);
        return pct;
    }

    public bool HinderReducesRegeneration => hasHinderRegeneration || endedHinders is { Count: > 0 };

    /// <summary>When the curses' hinders, running or ended, took life regeneration away, and how much.</summary>
    public IEnumerable<(double From, double Until, int Percent)> HinderRegenerationPeriods()
    {
        if (endedHinders is not null)
            foreach (var period in endedHinders) yield return period;
        foreach (var curse in Applications)
            if (curse.HinderRegenerationReduction > 0 && curse.HindersFrom < curse.Until)
                yield return (curse.HindersFrom, curse.Until, curse.HinderRegenerationReduction);
    }

    /// <summary>The latest end among running curses that Unnerve the recipient (<see cref="double.NegativeInfinity"/> when none).</summary>
    public double UnnerveUntil(double now)
    {
        if (!hasUnnerve) return double.NegativeInfinity;
        double until = double.NegativeInfinity;
        foreach (var curse in Applications)
            if (curse.Unnerves && curse.IsActiveAt(now)) until = Math.Max(until, curse.Until);
        return until;
    }

    public int DamageTaken(double now)
    {
        if (!hasCursedDamageTaken) return 0;
        int basePct = 0, latePct = 0, markedPct = 0;
        foreach (var curse in Applications)
            if (curse.IsActiveAt(now))
            {
                basePct = Math.Max(basePct, curse.CursedDamageTaken);
                markedPct = Math.Max(markedPct, curse.MarkedDamageTaken);
                if (curse.LateDamageTakenAt <= now) latePct = Math.Max(latePct, curse.LateDamageTaken);
            }
        return (int)Math.Min(int.MaxValue, (long)basePct + latePct + markedPct);
    }

    public double LifeRegenerationTime(double from, double until, int increased, Func<double, double, double> elapsed,
        Func<long, double>? rate = null)
    {
        if (until <= from) return 0;
        double Factor(int reduction) => rate?.Invoke((long)increased + reduction) ?? Math.Max(0, 1 + ((long)increased + reduction) / 100d);
        if (!hasRegenerationReduction && endedRegeneration is not { Count: > 0 }) return elapsed(from, until) * Factor(0);

        var periods = new List<(double From, double Until, int Percent)>();
        if (endedRegeneration is not null) periods.AddRange(endedRegeneration);
        foreach (var curse in Applications)
            if (curse.PreventsLifeRegeneration || curse.LifeRegenerationPct < 0)
                periods.Add((curse.Applied, curse.Until, curse.PreventsLifeRegeneration ? int.MinValue : curse.LifeRegenerationPct));
        double result = 0;
        while (from < until)
        {
            double next = until;
            int reduction = 0;
            foreach (var period in periods)
            {
                if (period.Until <= from) continue;
                if (period.From > from) next = Math.Min(next, period.From);
                else
                {
                    next = Math.Min(next, period.Until);
                    reduction = Math.Min(reduction, period.Percent);
                }
            }
            if (reduction != int.MinValue) result += elapsed(from, next) * Factor(reduction);
            from = next;
        }
        return result;
    }

    public void ForgetRegenerationThrough(double now)
    {
        endedRegeneration?.RemoveAll(period => period.Until <= now);
        endedHinders?.RemoveAll(period => period.Until <= now);
        endedRechargeBlocks?.RemoveAll(period => period.Until <= now);
    }

    public void ForgetRechargeBlocksThrough(double now) => endedRechargeBlocks?.RemoveAll(period => period.Until <= now);

    public IEnumerable<(double From, double Until)> RechargeBlockedPeriods()
    {
        if (endedRechargeBlocks is not null)
            foreach (var period in endedRechargeBlocks) yield return period;
        foreach (var curse in Applications)
            if (curse.PreventsEnergyShieldRecharge && curse.Until > curse.Applied)
                yield return (curse.Applied, curse.Until);
    }

    void EndRegeneration(Curse curse, double now)
    {
        double until = Math.Min(curse.Until, now);
        if ((curse.PreventsLifeRegeneration || curse.LifeRegenerationPct < 0) && until > curse.Applied)
            (endedRegeneration ??= []).Add((curse.Applied, until, curse.PreventsLifeRegeneration ? int.MinValue : curse.LifeRegenerationPct));
        if (curse.HinderRegenerationReduction > 0 && until > curse.HindersFrom)
            (endedHinders ??= []).Add((curse.HindersFrom, until, curse.HinderRegenerationReduction));
    }

    void EndRechargeBlock(Curse curse, double now)
    {
        double until = Math.Min(curse.Until, now);
        if (curse.PreventsEnergyShieldRecharge && until > curse.Applied)
            (endedRechargeBlocks ??= []).Add((curse.Applied, until));
    }

    void EndMark(Curse curse, double now)
    {
        double until = Math.Min(curse.Until, now);
        if (curse.TrackMarkDamageTimeline && until > curse.Applied)
            (endedMarks ??= []).Add((curse.Caster, curse.Applied, until));
    }

    int EffectiveReceived(Curse curse) =>
        (int)Math.Clamp((long)ReceivedCurseEffect + curse.Gained, int.MinValue, int.MaxValue);

    public Curse WithReceivedEffect(Curse curse) => curse.EffectMagnitude is not { } magnitude ? curse : curse with
    {
        Stats = magnitude.Scale(EffectiveReceived(curse), curse.HasAmplified),
        AmplifiedStats = magnitude.Amplify != 0 && !curse.HasAmplified ? magnitude.Scale(EffectiveReceived(curse), true) : null,
    };

    public void SetReceivedCurseEffect(int value)
    {
        if (value == ReceivedCurseEffect) return;
        ReceivedCurseEffect = value;
        if (!Applications.Any()) return;
        foreach (var curse in Applications.ToArray()) Store(WithReceivedEffect(curse));
        Rebuild();
    }

    public void Put(Curse curse, int limit)
    {
        int cap = Math.Max(limit, curse.ExpandedCapacity);
        if (!curse.IgnoresLimit && cap < 1) return;
        var key = (curse.Caster, curse.Effect);
        Curse? previous = FindApplication(curse.Caster, curse.Effect, curse.IgnoresLimit);
        if (previous is not null)
        {
            EndRegeneration(previous, curse.Applied);
            EndRechargeBlock(previous, curse.Applied);
            EndMark(previous, curse.Applied);
            if (previous.TriggerOnEnd is not null && previous.Until <= curse.Applied)
                (endedTriggers ??= []).Add(previous);
        }
        uint owner = curse.LimitOwner;
        // Swapping marks frees any same-owner mark or any mark within this caster's accessible shared slots first,
        // so replacing a mark does not unnecessarily evict an unrelated hex.
        if (curse.Mark)
            foreach (var old in All.Values.Where(c => c.Mark
                && (c.Caster != curse.Caster || c.Effect != curse.Effect)
                && (curse.IgnoresLimit || c.LimitOwner == owner || (c.Slot >= 1 && c.Slot <= cap))).ToArray())
                End(old, now: curse.Applied);

        bool placed = false;
        if (curse.IgnoresLimit)
        {
            curse.Slot = 0;
            Store(curse);
            placed = true;
        }
        else
        {
            // If this same limit owner's ordinary curse limit shrank, prune their own ordinary curses above the new cap
            // without touching higher-limit allies/minions occupying higher shared slots.
            if (curse.ExpandedCapacity == 0)
                foreach (var old in All.Values.Where(c => !c.IgnoresLimit && c.LimitOwner == owner
                    && c.ExpandedCapacity == 0 && c.Slot > cap
                    && (c.Caster != curse.Caster || c.Effect != curse.Effect)).ToArray())
                    End(old, curse, curse.Applied);

            // Retail 3.29 shared target curse slots (#1..#N), filled highest-slot-first by each entity's limit:
            // 1. Reuse an existing slot in 1..cap already holding this same curse effect (refresh in place or share effect).
            int targetSlot = 0;
            if (previous is { IgnoresLimit: false, Slot: >= 1 } && previous.Slot <= cap)
                targetSlot = previous.Slot;
            else
            {
                foreach (var c in All.Values)
                    if (!c.IgnoresLimit && c.Effect == curse.Effect && c.Slot >= 1 && c.Slot <= cap
                        && (c.Caster != curse.Caster || c.Effect != curse.Effect))
                    {
                        targetSlot = c.Slot;
                        break;
                    }
            }

            // 2. Otherwise pick the highest free slot in cap..1.
            if (targetSlot == 0)
            {
                for (int s = cap; s >= 1; s--)
                {
                    bool used = false;
                    foreach (var c in All.Values)
                        if (!c.IgnoresLimit && c.Slot == s && (c.Caster != curse.Caster || c.Effect != curse.Effect))
                        { used = true; break; }
                    if (!used) { targetSlot = s; break; }
                }
            }

            // 3. If all slots 1..cap are occupied, evict the lowest-priority slot (non-aura before aura, oldest first).
            if (targetSlot == 0)
            {
                int victimSlot = 0;
                bool victimAura = true;
                double victimApplied = double.PositiveInfinity;
                ushort victimBuff = ushort.MaxValue;
                for (int s = 1; s <= cap; s++)
                {
                    bool hasAny = false, hasAura = false;
                    double maxApplied = double.NegativeInfinity;
                    ushort maxBuff = 0;
                    foreach (var c in All.Values)
                        if (!c.IgnoresLimit && c.Slot == s && (c.Caster != curse.Caster || c.Effect != curse.Effect))
                        {
                            hasAny = true;
                            hasAura |= c.Aura;
                            if (c.Applied > maxApplied) maxApplied = c.Applied;
                            if (c.Buff > maxBuff) maxBuff = c.Buff;
                        }
                    if (!hasAny) { victimSlot = s; victimAura = false; break; }
                    bool lower = victimSlot == 0
                        || (!hasAura && victimAura)
                        || (hasAura == victimAura && (maxApplied < victimApplied
                            || (maxApplied == victimApplied && maxBuff < victimBuff)));
                    if (lower)
                    {
                        victimSlot = s;
                        victimAura = hasAura;
                        victimApplied = maxApplied;
                        victimBuff = maxBuff;
                    }
                }
                if (victimSlot != 0 && (curse.Aura || !victimAura))
                {
                    foreach (var old in All.Values.Where(c => !c.IgnoresLimit && c.Slot == victimSlot
                        && (c.Caster != curse.Caster || c.Effect != curse.Effect)).ToArray())
                        End(old, curse, curse.Applied);
                    targetSlot = victimSlot;
                }
            }

            if (targetSlot > 0)
            {
                curse.Slot = targetSlot;
                Store(curse);
                placed = true;
            }
            else if (previous is { IgnoresLimit: false } && previous.Slot > cap && curse.ExpandedCapacity == 0)
            {
                End(key, curse, curse.Applied);
            }
        }

        // Preserve unique mark-per-target across all casters, only removing another caster's mark if this mark survived.
        if (curse.Mark && placed)
            foreach (var old in All.Values.Where(c => c.Mark && (c.Caster != curse.Caster || c.Effect != curse.Effect)).ToArray())
                End(old, now: curse.Applied);
        Rebuild();
    }

    public void Remove(uint caster, string effect)
    { if (End((caster, effect))) Rebuild(); }

    public void Remove(uint caster, string effect, double now)
    { if (End((caster, effect), now: now)) Rebuild(); }

    public bool RemoveApplication(Curse curse, double now)
    {
        var current = FindApplication(curse.Caster, curse.Effect, curse.IgnoresLimit);
        if (current is null || current.Buff != curse.Buff) return false;
        End(current, now: now);
        Rebuild();
        return true;
    }

    void Store(Curse curse)
    {
        var key = (curse.Caster, curse.Effect);
        if (All.GetValueOrDefault(key) is { } primary && primary.IgnoresLimit != curse.IgnoresLimit)
        {
            parallelHexes ??= [];
            if (curse.IgnoresLimit) { parallelHexes[key] = curse; return; }
            parallelHexes[key] = primary;
        }
        All[key] = curse;
    }

    bool End((uint Caster, string Effect) key, Curse? uncommitted = null, double? now = null) =>
        All.GetValueOrDefault(key) is { } curse && End(curse, uncommitted, now);

    bool End(Curse curse, Curse? uncommitted = null, double? now = null)
    {
        var key = (curse.Caster, curse.Effect);
        if (ReferenceEquals(All.GetValueOrDefault(key), curse))
        {
            All.Remove(key);
            if (parallelHexes is { } secondary && secondary.Remove(key, out var remaining)) All[key] = remaining;
        }
        else if (parallelHexes?.Remove(key) != true) return false;
        if (!ReferenceEquals(curse, uncommitted))
        {
            if (now is double at)
            {
                EndRegeneration(curse, at);
                EndRechargeBlock(curse, at);
                EndMark(curse, at);
            }
            if (curse.TriggerOnEnd is not null) (endedTriggers ??= []).Add(curse);
        }
        return true;
    }

    public List<Curse>? DrainEndTriggers()
    {
        var ended = endedTriggers;
        endedTriggers = null;
        return ended;
    }

    public void Clear()
    {
        endedTriggers = null;
        soulRecipients = null;
        endedRegeneration = null;
        endedHinders = null;
        endedRechargeBlocks = null;
        endedMarks = null;
        HexTransferResolved = false;
        if (All.Count > 0) { All.Clear(); parallelHexes?.Clear(); Rebuild(); }
    }

    public void SettleSoulThresholds(double now)
    {
        if (!(now >= nextSoulAt) || !double.IsFinite(nextSoulAt)) return;
        foreach (var curse in Applications.Where(c => c.SoulAt <= now).ToArray())
        {
            if (!ReachedEndBefore(curse, curse.SoulAt))
                (soulRecipients ??= []).Add(curse.Caster);
            Store(curse with { SoulAt = double.PositiveInfinity });
        }
        nextSoulAt = Applications.Min(c => c.SoulAt);
    }

    bool ReachedEndBefore(Curse curse, double at)
    {
        if (curse.EndsAtEffect <= 0 || curse.EffectMagnitude is not { } magnitude) return false;
        long extra = curse.GainsAt <= at ? 20L * (1L + (long)Math.Floor(at - curse.GainsAt)) : 0;
        int received = (int)Math.Clamp((long)ReceivedCurseEffect + curse.Gained + extra, int.MinValue, int.MaxValue);
        bool amplified = curse.HasAmplified || curse.AmplifiesAt <= at;
        return magnitude.Percent(received, amplified) >= curse.EndsAtEffect - 1e-6;
    }

    public List<uint>? DrainSoulRecipients()
    {
        var recipients = soulRecipients;
        soulRecipients = null;
        return recipients;
    }

    bool ReachedEnd(Curse curse) => curse.EndsAtEffect > 0 && curse.EffectMagnitude is { } magnitude
        && magnitude.Percent(EffectiveReceived(curse), curse.HasAmplified) >= curse.EndsAtEffect - 1e-6;

    public void Expire(double now) => Expire(now, rewardSouls: false);

    public void Expire(double now, bool rewardSouls)
    {
        if (rewardSouls) SettleSoulThresholds(now);
        bool changed = false;
        foreach (var c in Applications.Where(c => c.Until <= now || c.AmplifiesAt <= now || c.GainsAt <= now || ReachedEnd(c)).ToArray())
        {
            if (c.Until <= now)
            {
                changed |= End(c, now: now);
                continue;
            }
            var next = c;
            if (c.AmplifiesAt <= now && c.AmplifiedStats is { } amplified)
                next = c with { Stats = amplified, AmplifiesAt = double.PositiveInfinity, AmplifiedStats = null, HasAmplified = true };
            if (next.GainsAt <= now)
            {
                long steps = 1L + (long)Math.Floor(now - next.GainsAt);
                int gained = (int)Math.Clamp((long)next.Gained + 20L * steps, int.MinValue, int.MaxValue);
                next = WithReceivedEffect(next with { Gained = gained, GainsAt = next.GainsAt + steps });
            }
            bool ended = ReachedEnd(next);
            if (!ended && ReferenceEquals(next, c)) continue;
            Store(next);
            if (ended) End(next, now: now);
            changed = true;
        }
        if (changed) Rebuild();
    }

    // The recipient's other effects can change its clock after a curse has already started. Retiming its two
    // boundaries settles the elapsed portion at the old speed. The source chooses which rate a curse follows.
    public void Retime(double now, double effectRate, double baseRate)
    {
        bool any = false;
        foreach (var curse in Applications)
            if (!curse.FixedExpiryRate && double.IsFinite(curse.Until) && curse.Rate != (curse.UsesBaseExpiryRate ? baseRate : effectRate))
            {
                any = true;
                break;
            }
        if (!any) return;
        double Rate(Curse curse) => curse.UsesBaseExpiryRate ? baseRate : effectRate;
        foreach (var curse in Applications.Where(c => !c.FixedExpiryRate && double.IsFinite(c.Until) && c.Rate != Rate(c)).ToArray())
        {
            double rate = Rate(curse);
            Store(curse with
            {
                Rate = rate,
                Until = RecipientEffectTime.RetimedDeadline(curse.Until, now, curse.Rate, rate),
                AmplifiesAt = RecipientEffectTime.RetimedDeadline(curse.AmplifiesAt, now, curse.Rate, rate),
                Delayed = curse.Delayed is { } delayed ? delayed with
                { StartsAt = RecipientEffectTime.RetimedDeadline(delayed.StartsAt, now, curse.Rate, rate) } : null,
                MaledictionAt = RecipientEffectTime.RetimedDeadline(curse.MaledictionAt, now, curse.Rate, rate),
                LateHinderAt = RecipientEffectTime.RetimedDeadline(curse.LateHinderAt, now, curse.Rate, rate),
                LateDamageTakenAt = RecipientEffectTime.RetimedDeadline(curse.LateDamageTakenAt, now, curse.Rate, rate),
                SoulAt = RecipientEffectTime.RetimedDeadline(curse.SoulAt, now, curse.Rate, rate),
            });
        }
        firstExpiry = Applications.Min(c => c.Until);
        if (double.IsFinite(nextSoulAt)) nextSoulAt = Applications.Min(c => c.SoulAt);
    }

    void Rebuild()
    {
        allAppliedAt = double.NegativeInfinity;
        firstExpiry = double.PositiveInfinity;
        hasHinder = hasUnnerve = hasCursedDamageTaken = hasCriticalPrevention = hasDelayedBuff = hasMalediction = false;
        hasRegenerationReduction = hasHinderRegeneration = hasHinderChaosTaken = false;
        nextSoulAt = double.PositiveInfinity;
        foreach (var curse in Applications)
        {
            allAppliedAt = Math.Max(allAppliedAt, curse.Applied);
            firstExpiry = Math.Min(firstExpiry, curse.Until);
            nextSoulAt = Math.Min(nextSoulAt, curse.SoulAt);
            hasRegenerationReduction |= curse.PreventsLifeRegeneration || curse.LifeRegenerationPct != 0;
            hasHinder |= curse.HinderPct > 0 || curse.LateHinderPct > 0;
            bool finiteHinder = double.IsFinite(curse.HindersFrom);
            hasHinderRegeneration |= curse.HinderRegenerationReduction > 0 && finiteHinder;
            hasHinderChaosTaken |= curse.HinderChaosTaken > 0 && finiteHinder;
            hasUnnerve |= curse.Unnerves;
            hasCursedDamageTaken |= curse.CursedDamageTaken > 0 || curse.LateDamageTaken > 0 || curse.MarkedDamageTaken > 0;
            hasCriticalPrevention |= curse.PreventsCriticalStrikes;
            hasDelayedBuff |= curse.Delayed is not null;
            hasMalediction |= double.IsFinite(curse.MaledictionAt);
        }
        stats = Aggregate(Applications);
        Version++;
        changed?.Invoke();
    }

    static Dictionary<uint, int> Aggregate(IEnumerable<Curse> applications)
    {
        Dictionary<uint, int> result = [];
        int markedAccuracy = 0;
        // The same curse from several casters never stacks; take the strongest application as a whole.
        foreach (var family in applications.GroupBy(c => c.Effect))
        {
            foreach (var (key, value) in family.MaxBy(Strength)!.Stats)
                result[key] = result.GetValueOrDefault(key) + value;
            foreach (var curse in family)
                if (Math.Abs(curse.MarkedAccuracyPct) > Math.Abs(markedAccuracy)) markedAccuracy = curse.MarkedAccuracyPct;
        }
        // Several casters' marked-enemy accuracy buffs do not stack either: the strongest applies.
        if (markedAccuracy != 0)
            result[Stat.AccuracyRatingPlusPct] = result.GetValueOrDefault(Stat.AccuracyRatingPlusPct) + markedAccuracy;
        return result;
    }
}

public static class CurseCatalog
{
    public sealed record Definition(ushort Buff, bool Mark = false, string? Family = null);
    public static readonly IReadOnlyDictionary<string, Definition> All = new Dictionary<string, Definition>
    {
        ["TemporalChains"] = new(69), ["ElementalWeakness"] = new(70), ["Flammability"] = new(71),
        ["Frostbite"] = new(72), ["Conductivity"] = new(73), ["Enfeeble"] = new(76),
        ["Vulnerability"] = new(79), ["Punishment"] = new(81), ["Despair"] = new(1016), ["Pacify"] = new(2339),
        ["WarlordsMark"] = new(74, true), ["AssassinsMark"] = new(77, true), ["SnipersMark"] = new(78, true),
        ["PoachersMark"] = new(80, true), ["AlchemistsMark"] = new(2093, true), ["PenanceMark"] = new(2332, true),
        ["ElementalWeaknessRoyale"] = new(70, Family: "ElementalWeakness"),
        ["VulnerabilityRoyale"] = new(79, Family: "Vulnerability"),
        ["DespairRoyale"] = new(1016, Family: "Despair"),
        ["WarlordsMarkRoyale"] = new(74, true, "WarlordsMark"),
        ["AssassinsMarkRoyale"] = new(77, true, "AssassinsMark"),
        ["PoachersMarkRoyale"] = new(80, true, "PoachersMark"),
    };
    public static string Family(string effect) => All.GetValueOrDefault(effect)?.Family ?? effect;
    public static bool Hex(string? effect) => effect is not null && All.TryGetValue(effect, out var curse) && !curse.Mark;
    public static string? HexFamily(string? effect) =>
        effect is not null && All.TryGetValue(effect, out var curse) && !curse.Mark ? curse.Family ?? effect : null;
}
