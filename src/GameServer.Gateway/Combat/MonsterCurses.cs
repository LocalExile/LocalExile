/// <summary>Recipient-owned curse slots. No module callbacks or catalogue mutations survive a reload.</summary>
public sealed class MonsterCurses(Action? changed = null)
{
    public sealed record EndTrigger(ushort Skill, int Effect, GemSourceLifetimes.SourceLifetime Source);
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
    }

    public sealed record Curse(uint Caster, string Effect, ushort Skill, ushort Row, ushort Buff,
        double Applied, double Until, bool Aura, bool Mark, IReadOnlyDictionary<uint, int> Stats)
    {
        public bool RemainsOnDeath { get; init; }
        public int CursedDamageTaken { get; init; }
        /// <summary>The movement speed this curse reduces while it lasts (a hinder); 0: none.</summary>
        public int HinderPct { get; init; }
        public int TransferChance { get; init; }
        public HexTransfer? Transfer { get; init; }
        public bool PreventsCriticalStrikes { get; init; }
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
        public IReadOnlyDictionary<uint, int>? AmplifiedStats { get; init; }
        public Magnitude? EffectMagnitude { get; init; }
        public bool HasAmplified { get; init; }
        public int ExpandedCapacity { get; init; }
        public bool IgnoresLimit { get; init; }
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
    Dictionary<uint, int> stats = [];
    bool hasHinder, hasUnnerve, hasCursedDamageTaken, hasCriticalPrevention, hasDelayedBuff, hasMalediction;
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

    /// <summary>The strongest hinder the running curses apply and the latest end of those curses.</summary>
    public (double Until, int Pct) Hinder(double now)
    {
        if (!hasHinder) return (double.NegativeInfinity, 0);
        double until = double.NegativeInfinity;
        int pct = 0;
        foreach (var curse in All.Values)
            if (curse.HinderPct > 0 && curse.Until > now)
            {
                pct = Math.Max(pct, curse.HinderPct);
                until = Math.Max(until, curse.Until);
            }
        return (until, pct);
    }

    /// <summary>The latest end among running curses that Unnerve the recipient (<see cref="double.NegativeInfinity"/> when none).</summary>
    public double UnnerveUntil(double now)
    {
        if (!hasUnnerve) return double.NegativeInfinity;
        double until = double.NegativeInfinity;
        foreach (var curse in All.Values)
            if (curse.Unnerves && curse.Until > now) until = Math.Max(until, curse.Until);
        return until;
    }

    public int DamageTaken(double now)
    {
        if (!hasCursedDamageTaken) return 0;
        int pct = 0;
        foreach (var curse in All.Values)
            if (curse.Until > now) pct = Math.Max(pct, curse.CursedDamageTaken);
        return pct;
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
        if (All.Count == 0) return;
        foreach (var key in All.Keys.ToArray()) All[key] = WithReceivedEffect(All[key]);
        Rebuild();
    }

    public void Put(Curse curse, int limit)
    {
        int cap = Math.Max(limit, curse.ExpandedCapacity);
        if (!curse.IgnoresLimit && cap < 1) return;
        var key = (curse.Caster, curse.Effect);
        Curse? previous = All.GetValueOrDefault(key);
        if (previous is not null)
        {
            if (!curse.IgnoresLimit && previous.IgnoresLimit && previous.Until > curse.Applied) return;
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
                End((old.Caster, old.Effect));

        bool placed = false;
        if (curse.IgnoresLimit)
        {
            curse.Slot = 0;
            All[key] = curse;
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
                    End((old.Caster, old.Effect), curse);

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
                        End((old.Caster, old.Effect), curse);
                    targetSlot = victimSlot;
                }
            }

            if (targetSlot > 0)
            {
                curse.Slot = targetSlot;
                All[key] = curse;
                placed = true;
            }
            else if (previous is { IgnoresLimit: false } && previous.Slot > cap && curse.ExpandedCapacity == 0)
            {
                End(key, curse);
            }
        }

        // Preserve unique mark-per-target across all casters, only removing another caster's mark if this mark survived.
        if (curse.Mark && placed)
            foreach (var old in All.Values.Where(c => c.Mark && (c.Caster != curse.Caster || c.Effect != curse.Effect)).ToArray())
                End((old.Caster, old.Effect));
        Rebuild();
    }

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
        foreach (var c in All.Values.Where(c => c.Until <= now || c.AmplifiesAt <= now).ToArray())
        {
            var key = (c.Caster, c.Effect);
            if (c.Until <= now) changed |= End(key);
            else if (c.AmplifiedStats is { } amplified)
            {
                All[key] = c with { Stats = amplified, AmplifiesAt = double.PositiveInfinity, AmplifiedStats = null, HasAmplified = true };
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
            };
        }
    }

    void Rebuild()
    {
        stats = [];
        hasHinder = hasUnnerve = hasCursedDamageTaken = hasCriticalPrevention = hasDelayedBuff = hasMalediction = false;
        foreach (var curse in All.Values)
        {
            hasHinder |= curse.HinderPct > 0;
            hasUnnerve |= curse.Unnerves;
            hasCursedDamageTaken |= curse.CursedDamageTaken > 0;
            hasCriticalPrevention |= curse.PreventsCriticalStrikes;
            hasDelayedBuff |= curse.Delayed is not null;
            hasMalediction |= double.IsFinite(curse.MaledictionAt);
        }
        // The same curse from several casters never stacks; take the strongest application as a whole.
        foreach (var family in All.Values.GroupBy(c => c.Effect))
            foreach (var (key, value) in family.MaxBy(c => c.Stats.Sum(p => Math.Abs((long)p.Value)))!.Stats)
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
