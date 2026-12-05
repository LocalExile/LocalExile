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
        public IReadOnlyDictionary<uint, int> Scale(int received, bool amplified)
        {
            double factor = Math.Max(0, 1 + ((long)Increased + received + (amplified ? Amplify : 0)) / 100d);
            return BaseStats.ToDictionary(p => p.Key, p => (int)Math.Truncate(p.Value * factor * More));
        }
    }

    public sealed record Curse(uint Caster, string Effect, ushort Skill, ushort Row, ushort Buff,
        double Applied, double Until, bool Aura, bool Mark, IReadOnlyDictionary<uint, int> Stats)
    {
        public bool RemainsOnDeath { get; init; }
        public int CursedDamageTaken { get; init; }
        public int LifeRegenerationPct { get; init; }
        public bool Hinders { get; init; }
        public int TransferChance { get; init; }
        public HexTransfer? Transfer { get; init; }
        public bool PreventsCriticalStrikes { get; init; }
        public bool PreventsLifeRegeneration { get; init; }
        public double Rate { get; init; } = 1;
        public double SkillEffectSeconds { get; init; }
        public bool UsesBaseExpiryRate { get; init; }
        public bool FixedExpiryRate { get; init; }
        public DelayedBuff? Delayed { get; init; }
        public ushort VisibleRow(double now) => Delayed is { } later && now >= later.StartsAt ? later.Row : Row;
        public double AmplifiesAt { get; init; } = double.PositiveInfinity;
        public double MaledictionAt { get; init; } = double.PositiveInfinity;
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
    }
    public readonly Dictionary<(uint Caster, string Effect), Curse> All = [];
    public readonly Dictionary<(uint Caster, string Effect), Curse> Presented = [];
    public readonly HashSet<uint> PresentedStats = [];
    public int Version, PresentedVersion;
    public bool HexTransferResolved { get; set; }
    public int ReceivedCurseEffect { get; private set; }
    Dictionary<(uint Caster, string Effect), Curse>? parallelHexes;
    Dictionary<uint, int> stats = [];
    bool hasCursedDamageTaken, hasCriticalPrevention, hasExpandedCurse, hasDelayedBuff, hasMalediction;
    bool hasRegenerationReduction, hasHinder;
    double nextSoulAt = double.PositiveInfinity;
    List<Curse>? endedTriggers;
    List<uint>? soulRecipients;
    List<(double From, double Until, int Percent)>? endedRegeneration;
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

    public bool HasActive(double now)
    {
        foreach (var curse in Applications)
            if (curse.Until > now) return true;
        return false;
    }

    public int CountActive(double now)
    {
        int count = 0;
        foreach (var (key, curse) in All)
            if (curse.Until > now || (parallelHexes?.GetValueOrDefault(key) is { } parallel && parallel.Until > now))
                count++;
        return count;
    }

    public bool PreventsCritical(double now)
    {
        if (!hasCriticalPrevention) return false;
        foreach (var curse in Applications)
            if (curse.PreventsCriticalStrikes && curse.Until > now) return true;
        return false;
    }
    public int DelayedStat(uint stat, double now)
    {
        if (!hasDelayedBuff) return 0;
        int value = 0;
        foreach (var curse in Applications)
            if (curse.Delayed is { } later && now >= later.StartsAt && now < curse.Until)
                value = Math.Max(value, later.Stats.GetValueOrDefault(stat));
        return value;
    }


    public bool PreventsRegeneration(double now)
    {
        foreach (var curse in All.Values)
            if (curse.PreventsLifeRegeneration && curse.Until > now) return true;
        return false;
    }
    public int this[uint stat] => stats.GetValueOrDefault(stat);
    public IReadOnlyDictionary<uint, int> Stats => stats;

    public bool HasMark(uint caster, double now)
    {
        foreach (var mark in All.Values)
            if (mark.Mark && mark.Caster == caster && mark.Applied <= now && now < mark.Until) return true;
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
            if (curse.MaledictionAt <= now && curse.Until > now) return true;
        return false;
    }

    public double HinderUntil(double now)
    {
        double until = double.NegativeInfinity;
        if (!hasHinder) return until;
        foreach (var curse in Applications)
            if (curse.Hinders && curse.Applied <= now && curse.Until > now)
                until = Math.Max(until, curse.Until);
        return until;
    }

    public double LifeRegenerationFactor(double now)
    {
        if (!hasRegenerationReduction) return 1;
        int reduction = 0;
        foreach (var curse in Applications)
            if (curse.Applied <= now && now < curse.Until)
                reduction = Math.Min(reduction, curse.LifeRegenerationPct);
        return Math.Max(0, 1 + reduction / 100d);
    }

    public int DamageTaken(double now)
    {
        if (!hasCursedDamageTaken) return 0;
        int pct = 0;
        foreach (var curse in Applications)
            if (curse.Until > now) pct = Math.Max(pct, curse.CursedDamageTaken);
        return pct;
    }

    public double LifeRegenerationTime(double from, double until, int increased, Func<double, double, double> elapsed)
    {
        if (until <= from) return 0;
        double Factor(int reduction) => Math.Max(0, 1 + ((long)increased + reduction) / 100d);
        if (!hasRegenerationReduction && endedRegeneration is not { Count: > 0 }) return elapsed(from, until) * Factor(0);

        var periods = new List<(double From, double Until, int Percent)>();
        if (endedRegeneration is not null) periods.AddRange(endedRegeneration);
        foreach (var curse in Applications)
            if (curse.LifeRegenerationPct < 0) periods.Add((curse.Applied, curse.Until, curse.LifeRegenerationPct));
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
            result += elapsed(from, next) * Factor(reduction);
            from = next;
        }
        return result;
    }

    public void ForgetRegenerationThrough(double now) => endedRegeneration?.RemoveAll(period => period.Until <= now);

    void EndRegeneration(Curse curse, double now)
    {
        double until = Math.Min(curse.Until, now);
        if (curse.LifeRegenerationPct < 0 && until > curse.Applied)
            (endedRegeneration ??= []).Add((curse.Applied, until, curse.LifeRegenerationPct));
    }

    void EndMark(Curse curse, double now)
    {
        double until = Math.Min(curse.Until, now);
        if (curse.TrackMarkDamageTimeline && until > curse.Applied)
            (endedMarks ??= []).Add((curse.Caster, curse.Applied, until));
    }

    public Curse WithReceivedEffect(Curse curse) => curse.EffectMagnitude is not { } magnitude ? curse : curse with
    {
        Stats = magnitude.Scale(ReceivedCurseEffect, curse.HasAmplified),
        AmplifiedStats = magnitude.Amplify != 0 && !curse.HasAmplified ? magnitude.Scale(ReceivedCurseEffect, true) : null,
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
        if (limit < 1 && curse.ExpandedCapacity < 1 && !curse.IgnoresLimit) return;
        var key = (curse.Caster, curse.Effect);
        if (FindApplication(key.Caster, key.Effect, curse.IgnoresLimit) is { } previous)
        {
            EndRegeneration(previous, curse.Applied);
            EndMark(previous, curse.Applied);
            if (previous.TriggerOnEnd is not null && previous.Until <= curse.Applied)
                (endedTriggers ??= []).Add(previous);
        }
        Store(curse);
        if (curse.Mark)
            foreach (var old in All.Values.Where(c => c.Mark && c.Effect != curse.Effect).ToArray()) End((old.Caster, old.Effect), now: curse.Applied);
        if (!curse.IgnoresLimit && All.Count > limit)
        {
            var ordinaryCurses = All.Values.Where(c => !c.IgnoresLimit && c.ExpandedCapacity == 0);
            var ordinary = curse.ExpandedCapacity == 0 ? PreferredEffects(ordinaryCurses, limit)
                : ordinaryCurses.Select(c => c.Effect).ToHashSet();
            if (curse.ExpandedCapacity == 0)
                foreach (var old in ordinaryCurses.Where(c => !ordinary.Contains(c.Effect)).ToArray())
                    End((old.Caster, old.Effect), curse, curse.Applied);

            // The extra slots belong to the emitter that granted them. Ordinary spells still use the caster's limit.
            if (hasExpandedCurse || curse.ExpandedCapacity > 0)
                foreach (var emitter in All.Values.Where(c => !c.IgnoresLimit && c.ExpandedCapacity > 0).GroupBy(c => c.Caster).ToArray())
                {
                    int specialSlots = Math.Max(0, emitter.Max(c => c.ExpandedCapacity) - ordinary.Count);
                    var keep = PreferredEffects(emitter.Where(c => !ordinary.Contains(c.Effect)), specialSlots);
                    foreach (var old in emitter)
                        if (!ordinary.Contains(old.Effect) && !keep.Contains(old.Effect)) End((old.Caster, old.Effect), curse, curse.Applied);
                }
        }
        Rebuild();
    }

    static HashSet<string> PreferredEffects(IEnumerable<Curse> curses, int capacity) =>
        curses.GroupBy(c => c.Effect).OrderByDescending(g => g.Any(c => c.Aura))
            .ThenByDescending(g => g.Max(c => c.Applied)).ThenByDescending(g => g.Max(c => c.Buff))
            .Take(capacity).Select(g => g.Key).ToHashSet();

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
        endedMarks = null;
        HexTransferResolved = false;
        if (All.Count > 0) { All.Clear(); parallelHexes?.Clear(); Rebuild(); }
    }

    public void SettleSoulThresholds(double now)
    {
        if (!(now >= nextSoulAt) || !double.IsFinite(nextSoulAt)) return;
        foreach (var curse in Applications.Where(c => c.SoulAt <= now).ToArray())
        {
            (soulRecipients ??= []).Add(curse.Caster);
            Store(curse with { SoulAt = double.PositiveInfinity });
        }
        nextSoulAt = Applications.Min(c => c.SoulAt);
    }

    public List<uint>? DrainSoulRecipients()
    {
        var recipients = soulRecipients;
        soulRecipients = null;
        return recipients;
    }

    public void Expire(double now) => Expire(now, rewardSouls: false);

    public void Expire(double now, bool rewardSouls)
    {
        if (rewardSouls) SettleSoulThresholds(now);
        bool changed = false;
        foreach (var c in Applications.Where(c => c.Until <= now || c.AmplifiesAt <= now).ToArray())
        {
            if (c.Until <= now) changed |= End(c, now: now);
            else if (c.AmplifiedStats is { } amplified)
            {
                Store(c with { Stats = amplified, AmplifiesAt = double.PositiveInfinity, AmplifiedStats = null, HasAmplified = true });
                changed = true;
            }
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
                SoulAt = RecipientEffectTime.RetimedDeadline(curse.SoulAt, now, curse.Rate, rate),
            });
        }
        if (double.IsFinite(nextSoulAt)) nextSoulAt = Applications.Min(c => c.SoulAt);
    }

    void Rebuild()
    {
        stats = [];
        hasCursedDamageTaken = hasCriticalPrevention = hasExpandedCurse = hasDelayedBuff = hasMalediction = false;
        hasRegenerationReduction = hasHinder = false;
        nextSoulAt = double.PositiveInfinity;
        foreach (var curse in Applications)
        {
            nextSoulAt = Math.Min(nextSoulAt, curse.SoulAt);
            hasRegenerationReduction |= curse.LifeRegenerationPct < 0;
            hasHinder |= curse.Hinders;
            hasCursedDamageTaken |= curse.CursedDamageTaken > 0;
            hasCriticalPrevention |= curse.PreventsCriticalStrikes;
            hasExpandedCurse |= curse.ExpandedCapacity > 0;
            hasDelayedBuff |= curse.Delayed is not null;
            hasMalediction |= double.IsFinite(curse.MaledictionAt);
        }
        // The same curse from several casters never stacks; take the strongest application as a whole.
        foreach (var family in Applications.GroupBy(c => c.Effect))
            foreach (var (key, value) in family.MaxBy(Strength)!.Stats)
                stats[key] = stats.GetValueOrDefault(key) + value;
        Version++;
        changed?.Invoke();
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
