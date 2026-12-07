/// <summary>Recipient-owned curse slots. No module callbacks or catalogue mutations survive a reload.</summary>
public sealed class MonsterCurses(Action? changed = null)
{
    public sealed record EndTrigger(ushort Skill, int Effect, GemSourceLifetimes.SourceLifetime Source);
    public sealed record DelayedBuff(ushort Row, double StartsAt, IReadOnlyDictionary<uint, int> Stats);
    public sealed record HexTransfer(string Effect, double Radius, IReadOnlyDictionary<uint, int> SkillStats,
        IReadOnlyDictionary<uint, int> CasterStats, int AddedEffect, double EffectMultiplier);

    public sealed record Magnitude(IReadOnlyDictionary<uint, int> BaseStats, int Increased, double More, int Amplify)
    {
        double IncreasedFactor(int received, bool amplified, int growth) =>
            Math.Max(0, 1 + ((long)Increased + received + (amplified ? Amplify : 0) + growth) / 100d);

        public double Factor(int received, bool amplified, int growth) =>
            IncreasedFactor(received, amplified, growth) * More;

        public IReadOnlyDictionary<uint, int> Scale(int received, bool amplified) => Scale(received, amplified, 0);

        public IReadOnlyDictionary<uint, int> Scale(int received, bool amplified, int growth)
        {
            double factor = IncreasedFactor(received, amplified, growth);
            return BaseStats.ToDictionary(p => p.Key, p => (int)Math.Truncate(p.Value * factor * More));
        }
    }

    public sealed record HexGrowth(double Started, bool Grows, bool ExpiresAtDouble)
    {
        public int IncreasedAt(double now) =>
            Grows ? (int)Math.Clamp(Math.Floor(now - Started + 1e-9) * 20, 0, int.MaxValue) : 0;
    }

    public sealed record Curse(uint Caster, string Effect, ushort Skill, ushort Row, ushort Buff,
        double Applied, double Until, bool Aura, bool Mark, IReadOnlyDictionary<uint, int> Stats)
    {
        public bool RemainsOnDeath { get; init; }
        public int CursedDamageTaken { get; init; }
        public int MarkedDamageTaken { get; init; }
        public int MarkedAccuracy { get; init; }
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
        public (double At, int Pct)? LateHinder { get; init; }
        public (double At, int Pct)? LateDamageTaken { get; init; }
        public IReadOnlyDictionary<uint, int>? AmplifiedStats { get; init; }
        public Magnitude? EffectMagnitude { get; init; }
        public bool HasAmplified { get; init; }
        public HexGrowth? Growth { get; init; }
        public int GrowthApplied { get; init; }
        public int ExpandedCapacity { get; init; }
        public bool IgnoresLimit { get; init; }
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
    Dictionary<uint, int> stats = [];
    bool hasCursedDamageTaken, hasCriticalPrevention, hasExpandedCurse, hasDelayedBuff, hasMalediction;
    List<Curse>? endedTriggers;

    public bool HasActive(double now)
    {
        foreach (var curse in All.Values)
            if (curse.Until > now) return true;
        return false;
    }

    public bool PreventsCritical(double now)
    {
        if (!hasCriticalPrevention) return false;
        foreach (var curse in All.Values)
            if (curse.PreventsCriticalStrikes && curse.Until > now) return true;
        return false;
    }
    public int DelayedStat(uint stat, double now)
    {
        if (!hasDelayedBuff) return 0;
        int value = 0;
        foreach (var curse in All.Values)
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
            if (mark.Mark && mark.Caster == caster && mark.Until > now) return true;
        return false;
    }

    public bool Malediction(double now)
    {
        if (!hasMalediction) return false;
        foreach (var curse in All.Values)
            if (curse.MaledictionAt <= now && curse.Until > now) return true;
        return false;
    }

    public (int Pct, double Until) Hinder(double now)
    {
        int strongest = 0;
        double until = double.NegativeInfinity;
        foreach (var curse in All.Values)
            if (curse.LateHinder is { } hinder && hinder.At <= now && now < curse.Until)
            {
                strongest = Math.Max(strongest, hinder.Pct);
                until = Math.Max(until, curse.Until);
            }
        return (strongest, until);
    }

    public int DamageTaken(double now)
    {
        if (!hasCursedDamageTaken) return 0;
        int cursed = 0, marked = 0, lateTaken = 0;
        foreach (var curse in All.Values)
        {
            if (curse.Until <= now) continue;
            cursed = Math.Max(cursed, curse.CursedDamageTaken);
            if (curse.Mark) marked = Math.Max(marked, curse.MarkedDamageTaken);
            if (curse.LateDamageTaken is { } late && late.At <= now)
                lateTaken = Math.Max(lateTaken, late.Pct);
        }
        return (int)Math.Min(int.MaxValue, (long)cursed + marked + lateTaken);
    }

    public Curse WithReceivedEffect(Curse curse) => curse.EffectMagnitude is not { } magnitude ? curse : curse with
    {
        Stats = magnitude.Scale(ReceivedCurseEffect, curse.HasAmplified, curse.GrowthApplied),
        AmplifiedStats = magnitude.Amplify != 0 && !curse.HasAmplified
            ? magnitude.Scale(ReceivedCurseEffect, true, curse.GrowthApplied) : null,
    };

    public void SetReceivedCurseEffect(int value)
    {
        if (value == ReceivedCurseEffect) return;
        ReceivedCurseEffect = value;
        if (All.Count == 0) return;
        foreach (var key in All.Keys.ToArray()) All[key] = WithReceivedEffect(All[key]);
        Rebuild();
    }

    public void Put(Curse curse, int limit)
    {
        if (limit < 1 && curse.ExpandedCapacity < 1 && !curse.IgnoresLimit) return;
        var key = (curse.Caster, curse.Effect);
        if (All.GetValueOrDefault(key) is { } previous)
        {
            if (!curse.IgnoresLimit && previous.IgnoresLimit && previous.Until > curse.Applied) return;
            if (previous.TriggerOnEnd is not null && previous.Until <= curse.Applied)
                (endedTriggers ??= []).Add(previous);
        }
        All[key] = curse;
        if (curse.Mark)
            foreach (var old in All.Values.Where(c => c.Mark && c.Effect != curse.Effect).ToArray()) End((old.Caster, old.Effect));
        if (!curse.IgnoresLimit && All.Count > limit)
        {
            var ordinaryCurses = All.Values.Where(c => !c.IgnoresLimit && c.ExpandedCapacity == 0);
            var ordinary = curse.ExpandedCapacity == 0 ? PreferredEffects(ordinaryCurses, limit)
                : ordinaryCurses.Select(c => c.Effect).ToHashSet();
            if (curse.ExpandedCapacity == 0)
                foreach (var old in ordinaryCurses.Where(c => !ordinary.Contains(c.Effect)).ToArray())
                    End((old.Caster, old.Effect), curse);

            // The extra slots belong to the emitter that granted them. Ordinary spells still use the caster's limit.
            if (hasExpandedCurse || curse.ExpandedCapacity > 0)
                foreach (var emitter in All.Values.Where(c => !c.IgnoresLimit && c.ExpandedCapacity > 0).GroupBy(c => c.Caster).ToArray())
                {
                    int specialSlots = Math.Max(0, emitter.Max(c => c.ExpandedCapacity) - ordinary.Count);
                    var keep = PreferredEffects(emitter.Where(c => !ordinary.Contains(c.Effect)), specialSlots);
                    foreach (var old in emitter)
                        if (!ordinary.Contains(old.Effect) && !keep.Contains(old.Effect)) End((old.Caster, old.Effect), curse);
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

    bool End((uint Caster, string Effect) key, Curse? uncommitted = null)
    {
        if (!All.Remove(key, out var curse)) return false;
        if (curse.TriggerOnEnd is not null && !ReferenceEquals(curse, uncommitted))
            (endedTriggers ??= []).Add(curse);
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
        HexTransferResolved = false;
        if (All.Count > 0) { All.Clear(); Rebuild(); }
    }

    public void Expire(double now)
    {
        bool changed = false;
        foreach (var c in All.Values.Where(c => c.Until <= now || c.AmplifiesAt <= now || c.Growth is not null).ToArray())
        {
            var key = (c.Caster, c.Effect);
            int growth = c.Growth?.IncreasedAt(now) ?? 0;
            bool amplifies = c.AmplifiesAt <= now && c.AmplifiedStats is not null;
            bool doubleEffect = c.Growth is { ExpiresAtDouble: true } && c.EffectMagnitude is { } magnitude
                && magnitude.Factor(ReceivedCurseEffect, c.HasAmplified || amplifies, growth) >= 2;
            if (c.Until <= now || doubleEffect)
                changed |= End(key);
            else if (growth != c.GrowthApplied || amplifies)
            {
                var updated = amplifies
                    ? c with { Stats = c.AmplifiedStats!, AmplifiesAt = double.PositiveInfinity, AmplifiedStats = null, HasAmplified = true }
                    : c;
                All[key] = WithReceivedEffect(updated with { GrowthApplied = growth });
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
        foreach (var curse in All.Values)
            if (!curse.FixedExpiryRate && double.IsFinite(curse.Until) && curse.Rate != (curse.UsesBaseExpiryRate ? baseRate : effectRate))
            {
                any = true;
                break;
            }
        if (!any) return;
        double Rate(Curse curse) => curse.UsesBaseExpiryRate ? baseRate : effectRate;
        foreach (var curse in All.Values.Where(c => !c.FixedExpiryRate && double.IsFinite(c.Until) && c.Rate != Rate(c)).ToArray())
        {
            double rate = Rate(curse);
            All[(curse.Caster, curse.Effect)] = curse with
            {
                Rate = rate,
                Until = RecipientEffectTime.RetimedDeadline(curse.Until, now, curse.Rate, rate),
                AmplifiesAt = RecipientEffectTime.RetimedDeadline(curse.AmplifiesAt, now, curse.Rate, rate),
                Delayed = curse.Delayed is { } delayed ? delayed with
                { StartsAt = RecipientEffectTime.RetimedDeadline(delayed.StartsAt, now, curse.Rate, rate) } : null,
                MaledictionAt = RecipientEffectTime.RetimedDeadline(curse.MaledictionAt, now, curse.Rate, rate),
                LateHinder = RetimeThreshold(curse.LateHinder, now, curse.Rate, rate),
                LateDamageTaken = RetimeThreshold(curse.LateDamageTaken, now, curse.Rate, rate),
            };
        }
    }

    public static (double At, int Pct)? RetimeThreshold((double At, int Pct)? threshold, double now,
        double previousRate, double rate) => threshold is { } value
            ? (RecipientEffectTime.RetimedDeadline(value.At, now, previousRate, rate), value.Pct) : null;

    void Rebuild()
    {
        stats = [];
        hasCursedDamageTaken = hasCriticalPrevention = hasExpandedCurse = hasDelayedBuff = hasMalediction = false;
        int markedAccuracy = 0;
        foreach (var curse in All.Values)
        {
            hasCursedDamageTaken |= curse.CursedDamageTaken > 0 || curse.MarkedDamageTaken > 0 || curse.LateDamageTaken is not null;
            if (curse.Mark) markedAccuracy = Math.Min(markedAccuracy, curse.MarkedAccuracy);
            hasCriticalPrevention |= curse.PreventsCriticalStrikes;
            hasExpandedCurse |= curse.ExpandedCapacity > 0;
            hasDelayedBuff |= curse.Delayed is not null;
            hasMalediction |= double.IsFinite(curse.MaledictionAt);
        }
        // The same curse from several casters never stacks; take the strongest application as a whole.
        foreach (var family in All.Values.GroupBy(c => c.Effect))
            foreach (var (key, value) in family.MaxBy(c => c.Stats.Sum(p => Math.Abs((long)p.Value)))!.Stats)
                stats[key] = stats.GetValueOrDefault(key) + value;
        if (markedAccuracy != 0)
            stats[Stat.AccuracyRatingPlusPct] = (int)Math.Clamp(
                (long)stats.GetValueOrDefault(Stat.AccuracyRatingPlusPct) + markedAccuracy, int.MinValue, int.MaxValue);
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
