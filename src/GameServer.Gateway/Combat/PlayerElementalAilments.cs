using GameServer.Core.World;

/// <summary>Incoming ordinary monster-hit ailments. Connection-local, owned by the area's frame, on its pauseable clock.
/// Alternative ailments require an explicit source and are not substituted for the ordinary ailments here.</summary>
public sealed class PlayerElementalAilments
{
    // Target Metadata/Monsters/Monster.ot: critical_ailment_dot_multiplier_+ = 30.
    // Character.ot's +50 belongs to player ailments, not this incoming monster consumer.
    public const double MonsterCriticalAilmentMultiplier = 1.3;
    public enum Kind { Ignite, Chill, Freeze, Shock }
    /// <summary>The source skill's native ailment stats. Critical strikes and native chances share one application
    /// per kind, so the defender's avoidance is rolled once even when both would inflict the same ailment.</summary>
    public readonly record struct HitSettings(int IgniteChance, int FreezeChance, int ShockChance,
        int ChillEffectFinalPct, int ShockDurationFinalPct, int IgniteDamageFinalPct)
    {
        public bool NeverIgnite { get; init; }
        public bool NeverChill { get; init; }
        public bool NeverFreeze { get; init; }
        public bool NeverShock { get; init; }
        public bool AllDamageCanIgnite { get; init; }
        public bool AllDamageCanFreeze { get; init; }
        public bool Attack { get; init; }
        public bool Spell { get; init; }
        public bool AllDamageCanChill { get; init; }
        public bool PhysicalDamageCanChill { get; init; }
        public double ColdThreshold { get; init; }
        public uint ColdThresholdMaxEs { get; init; }
        public int ColdThresholdEsPct { get; init; }
        public bool AllDamageCanShock { get; init; }
        public int IgniteDamageIncreasedPct { get; init; }
        public int IgniteDurationPlusPct { get; init; }
        public int FreezeDurationPlusPct { get; init; }
        public int FreezeAsThoughDamagePlusPct { get; init; }
        public int ChillEffectPlusPct { get; init; }
        public int ChillDurationPlusPct { get; init; }
        public int ShockDurationPlusPct { get; init; }
        public int ShockEffectPlusPct { get; init; }
        public int MinimumChill { get; init; }
        public int MinimumShock { get; init; }
        /// <summary>Monster-specific ignite final multiplier (<c>monster_ignite_damage_+%_final</c>, Monster.ot -72).
        /// Null defaults to <see cref="MonsterModEffects.InnateIgniteDamageFinalPct"/> (-72).</summary>
        public int? MonsterIgniteDamageFinalPct { get; init; }
        /// <summary>The source skill's own stats, for the rules that read more of them than the fields above.</summary>
        public Func<uint, int>? SourceStats { get; init; }
        public MonsterModEffects? SourceEffects { get; init; }

        public bool CanIgniteWith(DamageType type) => type switch
        {
            DamageType.Fire => MonsterIgnites.FireIgniteAllowed(SourceStat),
            DamageType.Cold => AllDamageCanIgnite || MonsterIgnites.ColdIgniteAllowed(SourceStat),
            DamageType.Lightning => AllDamageCanIgnite || MonsterIgnites.LightningIgniteAllowed(SourceStat),
            DamageType.Physical => AllDamageCanIgnite || SourceStat(Stat.BasePhysicalDamageCanIgnite) != 0,
            DamageType.Chaos => AllDamageCanIgnite || SourceStat(Stat.BaseChaosDamageCanIgnite) != 0
                || SourceStat(Stat.ChaosDamageCanIgniteChillAndShock) != 0,
            _ => false,
        };

        public bool CanAilNonElementalHit(bool critical) =>
            CanIgniteWith(DamageType.Physical) || CanIgniteWith(DamageType.Chaos) || AllDamageCanFreeze || AllDamageCanChill || AllDamageCanShock || PhysicalDamageCanChill
            || SourceStat(Stat.PhysicalDamageCanShock) != 0 || SourceStat(Stat.PhysicalDamageCanFreeze) != 0
            || SourceStat(Stat.ChaosDamageCanShock) != 0 || SourceStat(Stat.ChaosDamageCanFreeze) != 0
            || SourceStat(Stat.ChaosDamageCanChill) != 0
            || critical && (SourceStat(Stat.AllDamageFromCriticalStrikesCanShock) != 0
                || SourceStat(Stat.AllDamageFromCriticalStrikesCanFreeze) != 0 || SourceStat(Stat.AllDamageFromCriticalStrikesCanChill) != 0);

        // For stats without a pre-combined HitSettings field.
        public int SourceStat(uint stat) =>
            ActorScale.Saturate((long)(SourceStats?.Invoke(stat) ?? 0) + (SourceEffects?[stat] ?? 0));
    }
    // Source: the monster whose hit inflicted it, for damage taken from that enemy (an ignite from a Blinded one).
    sealed record Effect(Kind Kind, double From, double Until, double Magnitude, uint? Source = null)
    {
        public uint? Holder { get; init; }
        public bool ChillColdTaken { get; init; }
        public bool ChillLessDealt { get; init; }
        public int ShockSpread { get; init; }
        public bool Reflected { get; init; }
    }
    readonly List<Effect> effects = [];
    readonly double[] protectedUntil = [double.NegativeInfinity, double.NegativeInfinity, double.NegativeInfinity, double.NegativeInfinity];
    readonly long[] addedCounts = new long[4];
    double carry;
    double expiryRate = 1;
    // Lethe Shade: when an ignite was last applied, the onset of the player's damaging-ailment DoT (with the bleed and
    // poison starts in IncomingDamagingAilments). NegativeInfinity while none has landed.
    double latestIgniteStart = double.NegativeInfinity;
    double latestShockStart = double.NegativeInfinity;
    // The last shock that landed, as it landed (magnitude and base duration before the player's expiry rate), and the
    // monster whose hit put it there.
    (double Magnitude, double Duration, uint? Source) latestShock = (0, 0, null);
    public (double Magnitude, double Duration, uint? Source) LatestShock { get { lock (effects) return latestShock; } }
    public double LatestIgniteStart { get { lock (effects) return latestIgniteStart; } }
    public long AddedCount(Kind kind) { lock (effects) return addedCounts[(int)kind]; }
    public void SetExpiryRate(double now, double rate)
    {
        bool retimed;
        lock (effects)
        {
            rate = Math.Max(.25, rate);
            retimed = rate != expiryRate && effects.Count > 0;
            for (int i = 0; i < effects.Count; i++)
                if (effects[i].Holder is null)
                    effects[i] = effects[i] with { Until = RecipientEffectTime.RetimedDeadline(effects[i].Until, Math.Max(now, effects[i].From), expiryRate, rate) };
            expiryRate = rate;
        }
        if (retimed) Changed?.Invoke();
    }
    // Holds that stop every action as a freeze does without being a freeze (no immunity, no icon, no "been Frozen"),
    // by holder, until when. The action-speed floor still lifts them.
    readonly Dictionary<uint, double> actionStops = [];
    double actionFloor, actionCeiling = double.PositiveInfinity, freezeEffect = 1;
    bool chillReversed, unaffectedByChill, unaffectedByFreeze, unaffectedByShock, unaffectedByIgnite;
    readonly bool[] immune = new bool[4];
    int groundChillPct, groundShockPct;
    public int GroundChillPct
    {
        get { lock (effects) return groundChillPct; }
        set
        {
            bool changed;
            lock (effects) { changed = groundChillPct != value; groundChillPct = value; }
            if (changed) Changed?.Invoke();
        }
    }
    public int GroundShockPct
    {
        get { lock (effects) return groundShockPct; }
        set
        {
            bool changed;
            lock (effects) { changed = groundShockPct != value; groundShockPct = value; }
            if (changed) Changed?.Invoke();
        }
    }
    public void SetGroundAilments(int chill, int shock)
    {
        bool changed;
        lock (effects)
        {
            changed = groundChillPct != chill || groundShockPct != shock;
            groundChillPct = chill;
            groundShockPct = shock;
        }
        if (changed) Changed?.Invoke();
    }

    /// <summary>Zeroes ground chill and/or shock without invoking <see cref="Changed"/> (safe under unload).</summary>
    public void ClearGroundAilmentsSilent(bool chill = true, bool shock = true)
    {
        lock (effects)
        {
            if (chill) groundChillPct = 0;
            if (shock) groundShockPct = 0;
        }
    }
    /// <summary>Optional ambient admission gate (e.g. mastery 1-damaging / 1-non-damaging ailment caps) evaluated for
    /// all elemental ailment entries when set during an application scope.</summary>
    public Func<Kind, bool>? AdmissionGate { get; set; }

    public (bool Ignite, int Chill, bool Freeze, int Shock) Snapshot(double now)
    {
        lock (effects)
        {
            int groundChill = now < protectedUntil[(int)Kind.Chill] || immune[(int)Kind.Chill]
                ? 0 : Math.Clamp(groundChillPct, 0, 30);
            int groundShock = now < protectedUntil[(int)Kind.Shock] || immune[(int)Kind.Shock]
                ? 0 : Math.Max(0, groundShockPct);
            return ((StrongestActive(Kind.Ignite, now)?.Magnitude ?? 0) > 0,
                Math.Max(groundChill, (int)(StrongestActive(Kind.Chill, now)?.Magnitude ?? 0)),
                (StrongestActive(Kind.Freeze, now)?.Magnitude ?? 0) > 0,
                Math.Max(groundShock, (int)(StrongestActive(Kind.Shock, now)?.Magnitude ?? 0)));
        }
    }

    /// <summary>Non-ground elemental ailments only, for generic ailment buff icons (rows 0-3) so ground_ice_chill
    /// (168) and ground_lightning_shock (232) do not duplicate generic chilled/shocked icons.</summary>
    public (bool Ignite, int Chill, bool Freeze, int Shock) EffectSnapshot(double now)
    {
        lock (effects)
            return ((StrongestActive(Kind.Ignite, now)?.Magnitude ?? 0) > 0,
                (int)(StrongestActive(Kind.Chill, now)?.Magnitude ?? 0),
                (StrongestActive(Kind.Freeze, now)?.Magnitude ?? 0) > 0,
                (int)(StrongestActive(Kind.Shock, now)?.Magnitude ?? 0));
    }

    public void CollectPeriods(double from, double until, List<(double From, double Until)> periods)
    {
        lock (effects)
            foreach (var e in effects)
                if (e.Magnitude > 0 && e.From < until && e.Until > from) periods.Add((e.From, e.Until));
    }

    public bool HasEffects { get { lock (effects) return effects.Count > 0; } }
    public double OldestIgniteStart
    {
        get
        {
            lock (effects)
            {
                double oldest = double.PositiveInfinity;
                foreach (var effect in effects)
                    if (effect.Kind == Kind.Ignite) oldest = Math.Min(oldest, effect.From);
                return oldest;
            }
        }
    }

    public uint[] IgniteSources()
    {
        lock (effects)
            return effects.Where(e => e.Kind == Kind.Ignite && e.Source.HasValue)
                .Select(e => e.Source.GetValueOrDefault()).Distinct().ToArray();
    }

    public bool HasIgnites { get { lock (effects) return effects.Exists(effect => effect.Kind == Kind.Ignite); } }

    public int ActiveIgnites(double now)
    {
        lock (effects) return effects.Count(e => e.Kind == Kind.Ignite && e.From <= now && now < e.Until);
    }

    public void EndIgnite(double now, int index)
    {
        lock (effects)
        {
            for (int i = 0; i < effects.Count; i++)
            {
                var effect = effects[i];
                if (effect.Kind != Kind.Ignite || effect.From > now || now >= effect.Until || index-- != 0) continue;
                effects[i] = effect with { Until = now };
                Changed?.Invoke();
                return;
            }
        }
    }

    /// <summary>An ailment was added, removed or retimed (the stats and presentation that show them follow).</summary>
    public Action? Changed;

    /// <summary>When an ailment next starts or ends after <paramref name="now"/>; null without one.</summary>
    public double? NextChangeAt(double now)
    {
        lock (effects)
        {
            double next = double.PositiveInfinity;
            foreach (var e in effects)
                next = Math.Min(next, e.From > now ? e.From : e.Until > now ? e.Until : double.PositiveInfinity);
            foreach (double end in actionStops.Values)
                if (end > now) next = Math.Min(next, end);
            return double.IsFinite(next) ? next : null;
        }
    }

    public void Clear()
    {
        bool had;
        lock (effects)
        {
            had = effects.Count > 0 || groundChillPct != 0 || groundShockPct != 0;
            effects.Clear();
            groundChillPct = 0;
            groundShockPct = 0;
            Array.Fill(protectedUntil, double.NegativeInfinity);
            carry = 0;
            latestIgniteStart = double.NegativeInfinity;
            latestShockStart = double.NegativeInfinity;
            latestShock = default;
        }
        if (had) Changed?.Invoke();
    }

    /// <summary>Removes hit-inflicted elemental ailments without clearing ambient ground chill/shock or
    /// ailment protection (used by live in-area cleanses such as Time of Need, Rampage, and Adrenaline).</summary>
    public void ClearEffects()
    {
        bool had;
        lock (effects)
        {
            had = effects.Count > 0;
            effects.Clear();
            carry = 0;
            latestIgniteStart = double.NegativeInfinity;
            latestShockStart = double.NegativeInfinity;
            latestShock = default;
        }
        if (had) Changed?.Invoke();
    }

    /// <summary>Releases every <see cref="HoldActionStop"/> hold. <see cref="Clear"/> keeps them: removing ailments
    /// does not end a stop that is not one; leaving the area or dying does.</summary>
    public void ReleaseActionStops()
    {
        lock (effects)
        {
            if (actionStops.Count == 0) return;
            actionStops.Clear();
        }
        Changed?.Invoke();
    }

    public bool IsProtected(Kind kind, double now)
    {
        lock (effects) return now < protectedUntil[(int)kind];
    }

    public bool IsImmune(Kind kind) { lock (effects) return immune[(int)kind]; }

    /// <summary>Ends one elemental ailment kind without granting protection.</summary>
    public bool Remove(double now, Kind kind) => RemoveOrProtect(now, 0, kind);

    /// <summary>Conditional flask suffixes ("Grants Immunity to ... for X seconds if Used while ..."): remove the
    /// triggering ailment(s) when currently afflicted and block new applications for the rolled duration. Without an
    /// active triggering ailment, neither removes nor grants immunity.</summary>
    public bool RemoveOrProtectChillFreeze(double now, double seconds) =>
        RemoveOrProtect(now, seconds, Kind.Chill, Kind.Freeze);

    public bool RemoveOrProtectIgnite(double now, double seconds) =>
        RemoveOrProtect(now, seconds, Kind.Ignite);

    public bool RemoveOrProtectShock(double now, double seconds) =>
        RemoveOrProtect(now, seconds, Kind.Shock);

    bool RemoveOrProtect(double now, double seconds, params Kind[] kinds)
    {
        lock (effects)
        {
            // Advance still needs the portion before the cleanse, including shock's effect on ignite.
            bool active = false;
            for (int i = 0; i < effects.Count; i++)
            {
                var e = effects[i];
                if (e.From > now || e.Until <= now || Array.IndexOf(kinds, e.Kind) < 0) continue;
                effects[i] = e with { Until = now, Holder = null };
                active = true;
            }
            bool protect = double.IsFinite(seconds) && seconds > 0;
            if (protect)
            {
                if (Array.IndexOf(kinds, Kind.Chill) >= 0 && groundChillPct > 0
                    && !immune[(int)Kind.Chill] && now >= protectedUntil[(int)Kind.Chill])
                    active = true;
                if (Array.IndexOf(kinds, Kind.Shock) >= 0 && groundShockPct > 0
                    && !immune[(int)Kind.Shock] && now >= protectedUntil[(int)Kind.Shock])
                    active = true;
            }
            if (!active) return false;
            if (protect)
                foreach (var k in kinds)
                    protectedUntil[(int)k] = Math.Max(protectedUntil[(int)k], now + seconds);
        }
        Changed?.Invoke();
        return true;
    }
    public double Magnitude(Kind kind, double now)
    {
        lock (effects) return StrongestActive(kind, now)?.Magnitude ?? 0;
    }

    /// <summary>Whether the active effect shown by <see cref="Magnitude"/> was reflected. Ties use the first
    /// active application. An ignite can expire before the damage callback for its last tick.</summary>
    public bool Reflected(Kind kind, double now)
    {
        lock (effects) return StrongestActive(kind, now)?.Reflected ?? false;
    }

    Effect? StrongestActive(Kind kind, double now)
    {
        Effect? best = null;
        foreach (var effect in effects)
            if (effect.Kind == kind && effect.From <= now && now < effect.Until
                && (best is null || effect.Magnitude.CompareTo(best.Magnitude) > 0))
                best = effect;
        return best;
    }

    /// <summary>When the strongest active instance of <paramref name="kind"/> ends (<see cref="double.PositiveInfinity"/>
    /// while held indefinitely, <see cref="double.NegativeInfinity"/> when inactive).</summary>
    public double Until(Kind kind, double now)
    {
        lock (effects)
        {
            double bestMag = -1;
            double bestUntil = double.NegativeInfinity;
            foreach (var effect in effects)
            {
                if (effect.Kind != kind || effect.From > now || now >= effect.Until) continue;
                int cmp = effect.Magnitude.CompareTo(bestMag);
                if (cmp > 0 || cmp == 0 && effect.Until > bestUntil)
                {
                    bestMag = effect.Magnitude;
                    bestUntil = effect.Until;
                }
            }
            return bestUntil;
        }
    }
    /// <summary>When the freeze on the player ends; <paramref name="now"/> without one.</summary>
    public double FreezeUntil(double now)
    {
        lock (effects) return unaffectedByFreeze || Magnitude(Kind.Freeze, now) * freezeEffect < 100
            ? now : FreezeStatusUntil(now);
    }

    /// <summary>When the hold on every action ends: the freeze's, or a <see cref="HoldActionStop"/>'s if later;
    /// <paramref name="now"/> without one.</summary>
    public double ActionHeldUntil(double now)
    {
        lock (effects) return Math.Max(FreezeUntil(now), ActionStopUntilLocked(now));
    }

    double ActionStopUntilLocked(double now)
    {
        double until = now;
        foreach (double end in actionStops.Values) until = Math.Max(until, end);
        return until;
    }

    /// <summary>Stops every action until <paramref name="until"/> for <paramref name="holder"/>, as a freeze would
    /// (action speed reduced by 100%), without being a freeze. An <paramref name="until"/> at or before
    /// <paramref name="now"/> releases the holder.</summary>
    public void HoldActionStop(uint holder, double until, double now)
    {
        lock (effects)
        {
            if (until <= now) { if (!actionStops.Remove(holder)) return; }
            else if (actionStops.TryGetValue(holder, out double old) && old == until) return;
            else actionStops[holder] = until;
        }
        Changed?.Invoke();
    }

    public IReadOnlyList<MonsterElementalAilments.Effect> SpreadingShocks(double now, uint owner)
    {
        lock (effects)
            return [.. effects.Where(e => e.Kind == Kind.Shock && e.ShockSpread > 0 && e.From <= now && now < e.Until)
                .Select(e => new MonsterElementalAilments.Effect(MonsterElementalAilments.Kind.Shock, e.From, e.Until, e.Magnitude)
                    { Spread = e.ShockSpread, Source = owner })];
    }

    // Unaffected suppresses its action hold, but the retained freeze still produces "been Frozen" history.
    public double FreezeStatusUntil(double now)
    {
        lock (effects) return effects.Where(e => e.Kind == Kind.Freeze && e.From <= now && now < e.Until)
            .Select(e => e.Until).DefaultIfEmpty(now).Max();
    }

    /// <summary>Action speed is one additive bucket: chill/freeze and the character's own action_speed_-% sum, then the
    /// result multiplies attack, cast and movement pacing. A positive <paramref name="statReduction"/> is slower; a
    /// negative value (Tailwind, Acceleration Shrine) is faster. Changing Seasons (chill_effect_is_reversed): the chill on
    /// you raises action speed by its effect instead of lowering it (PoB CalcPerform: ActionSpeed INC +effect); freeze
    /// still stops you (wiki Changing Seasons).</summary>
    public double TotalActionFactor(double now, double statReduction) => TotalActionFactor(now, statReduction, 0);

    static readonly string[] s_playerAilmentActionFactorInputs = ["freeze", "chill", "reversed", "stat_reduction", "floor_val", "ceiling_val"];
    static readonly string[] s_playerAilmentDamageTakenFactorInputs = ["shock_pct", "source_taken_pct", "suppressed"];
    static readonly string[] s_playerAilmentIgniteDpsInputs = ["fire", "critical", "dmg_final_pct", "burn_pct"];
    static readonly string[] s_playerAilmentChillModInputs = ["self_pct", "final_pct"];
    static readonly string[] s_playerAilmentShockModInputs = ["self_pct", "skill_final_pct"];
    static readonly string[] s_playerAilmentReflectedMagnitudeInputs = ["magnitude", "cap", "self_pct"];
    static readonly string[] s_playerAilmentSolipsismReductionInputs = ["intel"];
    static readonly string[] s_playerAilmentSelfDurationFactorInputs = ["use_ignite", "reduction", "abberath_pct"];
    static readonly string[] s_playerAilmentColdThresholdInputs = ["max_life", "max_es", "es_pct"];

    public double TotalActionFactor(double now, double statReduction, int groundChill)
    {
        double stop, freeze, chill, floor, ceiling;
        bool reversed;
        lock (effects)
        {
            stop = ActionStopUntilLocked(now) > now ? 100 : 0;
            freeze = Math.Max(stop, unaffectedByFreeze ? 0
                : (StrongestActive(Kind.Freeze, now)?.Magnitude ?? 0) * freezeEffect);
            chill = unaffectedByChill || immune[(int)Kind.Chill]
                ? 0 : Math.Max(now < protectedUntil[(int)Kind.Chill]
                    ? 0 : Math.Clamp(Math.Max(groundChillPct, groundChill), 0, 30),
                    StrongestActive(Kind.Chill, now)?.Magnitude ?? 0);
            reversed = chillReversed;
            floor = actionFloor;
            ceiling = actionCeiling;
        }
        // A hold stops every action whatever else is in the bucket: increased action speed does not lift it, only the floor.
        double change = stop > 0 ? -stop
            : (reversed && freeze <= 0 ? chill : -Math.Max(freeze, reversed ? 0 : chill)) - statReduction;
        double code = Math.Min(ceiling, Math.Max(floor, 1 + change / 100));
        return !Quantities.HasOverrides ? code
            : Quantities.OfDouble("player_ailment_action_factor", code, s_playerAilmentActionFactorInputs,
                [freeze, chill, reversed ? 1 : 0, statReduction, floor, ceiling]);
    }

    public double ActionFactor(double now) => TotalActionFactor(now, 0);

    public (int ColdTaken, int LessDealt) ChillDamageModifiers(double now, Func<uint, int> get)
    {
        if (get(Stat.UnaffectedByChill) != 0 || get(Stat.VirtualUnaffectedByChill) != 0 || Immune(Kind.Chill, get))
            return default;

        lock (effects)
        {
            int strongest = 0, coldTaken = 0;
            bool lessDealt = false;
            foreach (var effect in effects)
            {
                if (effect.Kind != Kind.Chill || effect.From > now || now >= effect.Until) continue;
                int magnitude = (int)effect.Magnitude;
                strongest = Math.Max(strongest, magnitude);
                if (effect.ChillColdTaken) coldTaken = Math.Max(coldTaken, magnitude);
                lessDealt |= effect.ChillLessDealt;
            }
            int sign = get(Stat.ChillEffectIsReversed) != 0 ? -1 : 1;
            return (sign * coldTaken, lessDealt ? sign * strongest : 0);
        }
    }
    // Unaffected by Shock (PoB SelfShockEffect 100% less): the shock stays on the player and in is_shocked, with no effect.
    // increasedPct: the hit's other increased damage taken (from a Blinded enemy), additive with the shock's.
    public double DamageTakenFactor(double now, int increasedPct = 0) => DamageTakenFactor(now, increasedPct, false);

    public double DamageTakenFactor(double now, int increasedPct, bool suppressShock)
    {
        bool suppressed;
        double shock;
        lock (effects)
        {
            suppressed = unaffectedByShock || immune[(int)Kind.Shock] || suppressShock;
            shock = suppressed ? 0 : Math.Max(now < protectedUntil[(int)Kind.Shock]
                ? 0 : Math.Max(0, groundShockPct), StrongestActive(Kind.Shock, now)?.Magnitude ?? 0);
        }
        double code = Math.Max(0, 1 + (shock + increasedPct) / 100);
        return !Quantities.HasOverrides ? code
            : Quantities.OfDouble("player_ailment_damage_taken_factor", code, s_playerAilmentDamageTakenFactorInputs,
                [shock, increasedPct, suppressed ? 1 : 0]);
    }

    static string Name(Kind kind) => kind.ToString().ToLowerInvariant();
    // Per Kind: immune_to_*, base_immune_to_*, cannot_be_*, base_cannot_be_*, self_*_duration_-% and avoid_*_%.
    static readonly (uint Immune, uint BaseImmune, uint CannotBe, uint BaseCannotBe, uint SelfDuration, uint Avoid)[] KindStats =
    [.. Enum.GetValues<Kind>().Select(kind =>
        (Stat.Of($"immune_to_{Name(kind)}"),
            Stat.Of($"base_immune_to_{Name(kind)}"),
            Stat.Of($"cannot_be_{kind switch { Kind.Ignite => "ignited", Kind.Chill => "chilled", Kind.Freeze => "frozen", _ => "shocked" }}"),
            Stat.Of($"base_cannot_be_{kind switch { Kind.Ignite => "ignited", Kind.Chill => "chilled", Kind.Freeze => "frozen", _ => "shocked" }}"),
            Stat.Of($"self_{Name(kind)}_duration_-%"),
            Stat.Of($"avoid_{Name(kind)}_%")))];

    public static bool Immune(Kind kind, Func<uint, int> get)
    {
        var entry = KindStats[(int)kind];
        return get(entry.Immune) != 0 || get(entry.BaseImmune) != 0
            || get(entry.CannotBe) != 0 || get(entry.BaseCannotBe) != 0
            || get(Stat.ImmuneToElementalAilments) != 0
            || get(Stat.CannotReceiveElementalAilments) != 0
            || kind is Kind.Ignite or Kind.Shock && get(Stat.ImmuneToIgniteAndShock) != 0
            || kind is Kind.Chill or Kind.Freeze && get(Stat.BaseImmuneToColdAilments) != 0;
    }

    internal static bool Immune(Kind kind, IReadOnlyDictionary<uint, int> ids)
    {
        var entry = KindStats[(int)kind];
        return ids.GetValueOrDefault(entry.Immune) != 0 || ids.GetValueOrDefault(entry.BaseImmune) != 0
            || ids.GetValueOrDefault(entry.CannotBe) != 0 || ids.GetValueOrDefault(entry.BaseCannotBe) != 0
            || ids.GetValueOrDefault(Stat.ImmuneToElementalAilments) != 0
            || ids.GetValueOrDefault(Stat.CannotReceiveElementalAilments) != 0
            || kind is Kind.Ignite or Kind.Shock && ids.GetValueOrDefault(Stat.ImmuneToIgniteAndShock) != 0
            || kind is Kind.Chill or Kind.Freeze && ids.GetValueOrDefault(Stat.BaseImmuneToColdAilments) != 0;
    }

    public void Reconcile(Func<uint, int> get)
    {
        bool changed = false;
        lock (effects)
        {
            if (effects.RemoveAll(e => Immune(e.Kind, get)) > 0) changed = true;
            for (int i = 0; i < immune.Length; i++)
                immune[i] = Immune((Kind)i, get);
            freezeEffect = Math.Max(0, 1 + ((double)get(Stat.BaseFrozenEffectOnSelfPlusPct)
                + get(Stat.NonDamagingAilmentEffectPlusPctOnSelf)) / 100);
            unaffectedByChill = get(Stat.UnaffectedByChill) != 0 || get(Stat.VirtualUnaffectedByChill) != 0;
            unaffectedByFreeze = get(Stat.UnaffectedByFreeze) != 0;
            unaffectedByShock = get(Stat.UnaffectedByShock) != 0 || get(Stat.VirtualUnaffectedByShock) != 0;
            unaffectedByIgnite = get(Stat.UnaffectedByIgnite) != 0 || get(Stat.VirtualUnaffectedByIgnite) != 0
                || get(Stat.UnaffectedByDamagingAilments) != 0;
            actionFloor = get(Stat.ActionSpeedCannotBeReducedBelowBase) != 0
                || get(Stat.NotAffectedByActionSpeedModifiers) != 0 ? 1
                : get(Stat.ActionSpeedIsAtLeast90Pct) != 0 ? 0.9 : 0;
            actionCeiling = get(Stat.NotAffectedByActionSpeedModifiers) != 0 ? 1 : double.PositiveInfinity;
            chillReversed = get(Stat.ChillEffectIsReversed) != 0;
        }
        if (changed) Changed?.Invoke();
    }

    // Damaging ailments use the pre-critical base, not damage taken. Non-damaging ailments use damage dealt
    // against the ordinary player's maximum-Life threshold. No enemy chance-to-ailment modifiers are invented.
    public void Apply(DamagePacket baseHit, DamagePacket taken, bool critical, uint maxLife, double now,
        Func<uint, int> get, Random random, uint? source = null, double durationFactor = 1) =>
        Apply(baseHit, taken, critical, maxLife, now, get, random, default, source, durationFactor);

    public void Apply(DamagePacket baseHit, DamagePacket taken, bool critical, uint maxLife, double now,
        Func<uint, int> get, Random random, HitSettings settings, uint? source = null, double durationFactor = 1) =>
        Apply(baseHit, taken, critical, maxLife, now, get, random, settings, source, durationFactor, canInflict: null);

    public void Apply(DamagePacket baseHit, DamagePacket taken, bool critical, uint maxLife, double now,
        Func<uint, int> get, Random random, HitSettings settings, uint? source, double durationFactor,
        Func<Kind, bool>? canInflict, Func<double, double, bool>? redirectIgnite = null)
    {
        lock (effects)
        {
            Reconcile(get);
            // The caller's duration factor scales the ailments a hit puts on you; a reflected one (Inflict) is excluded.
            int Source(uint key) => settings.SourceStat(key);
            if (Source(Stat.NeverAnyAilment) != 0) return;
            if (Source(Stat.KeystoneElementalOverload) != 0) critical = false;
            if (!critical && Source(Stat.KeystoneAilmentCrit) != 0) return;
            int critAvoid = critical ? Math.Max(0, get(Stat.AvoidAilmentsPctFromCrit)) : 0;
            bool wasChilled = Magnitude(Kind.Chill, now) > 0;
            long durationPct = (long)Source(Stat.BaseAllAilmentDurationPlusPct) + Source(Stat.BaseElementalStatusAilmentDurationPlusPct);
            double Duration(uint stat, int modifier)
            {
                // The typed field already includes monster modifiers. Other duration stats
                // are read directly from both sources, as in the virtual duration rows.
                long elemental = stat switch
                {
                    Stat.IgniteDurationPlusPct => (long)Source(Stat.FireAilmentDurationPlusPct)
                        + Source(Stat.SkillEffectAndDamagingAilmentDurationPlusPct),
                    Stat.ShockDurationPlusPct => Source(Stat.LightningAilmentDurationPlusPct),
                    _ => (long)Source(Stat.ColdAilmentDurationPlusPct) + Source(Stat.ChillAndFreezeDurationPlusPct),
                };
                return Math.Max(0, 1 + (durationPct + elemental + (settings.SourceStats?.Invoke(stat) ?? 0) + modifier) / 100d)
                    * SourceFactor(Stat.ActiveSkillAilmentDurationPlusPctFinal);
            }
            void Add(Kind kind, double magnitude, double seconds) => AddLocked(kind, magnitude,
                seconds * durationFactor, now, get, random, source, critAvoid, canInflict,
                kind == Kind.Ignite ? redirectIgnite : null, seconds,
                kind == Kind.Freeze ? Source(Stat.FreezeMinimumDurationXMs) : 0);
            double SourceFactor(uint stat) => Math.Max(0, 1 + Source(stat) / 100d);
            // These fields already carry the skill portion. Only add the monster portion here.
            int WithMonster(int value, uint stat) => ActorScale.Saturate((long)value + (settings.SourceEffects?[stat] ?? 0));
            // Elemental Mastery: critical strikes against you no longer inherently ignite, freeze or shock;
            // the ordinary chance roll still applies.
            bool hasOverrides = Quantities.HasOverrides;
            bool forced = critical && get(Stat.CriticalStrikesOnYouDoNotAlwaysInflictElementalAilments) == 0
                && Source(Stat.CannotFreezeShockIgniteOnCritical) == 0;
            bool forcedNonDamaging = forced && Source(Stat.CriticalStrikesDoNotAlwaysApplyNonDamagingAilments) == 0;
            if (!settings.NeverIgnite && Source(Stat.NeverDamagingAilments) == 0 && Source(Stat.ApplyScorchInsteadOfIgnite) == 0
                && Source(Stat.DealNoIgniteDamageOverTime) == 0 && !DamageStats.ProhibitedOverTime(DamageType.Fire, Source)
                && (forced && Source(Stat.CriticalStrikesDoNotAlwaysIgnite) == 0 || RandomRolls.Chance(settings.IgniteChance, 100, random)))
            {
                double fire = 0;
                foreach (var (type, range) in baseHit.Components)
                    if (settings.CanIgniteWith(type)) fire += range.Min;
                bool spellHit = settings.Spell && !settings.Attack;
                double burnPct = (settings.SourceStats?.Invoke(Stat.BurnDamagePlusPct) ?? 0)
                    + (long)(settings.SourceStats?.Invoke(Stat.IgniteDamagePlusPct) ?? 0)
                    + (wasChilled ? Source(Stat.IgniteDamagePlusPctVsChilledEnemies) : 0)
                    + settings.IgniteDamageIncreasedPct + Source(Stat.DamageOverTimePlusPct)
                    + Source(Stat.BaseAilmentDamagePlusPct) + Source(Stat.FireDamageOverTimePlusPct)
                    + (settings.Attack ? Source(Stat.AttackAilmentDamagePlusPct)
                        : spellHit ? Source(Stat.DamageOverTimePlusPctWithSpells) : 0);
                int monsterIgniteFinal = (settings.MonsterIgniteDamageFinalPct ?? MonsterModEffects.InnateIgniteDamageFinalPct)
                    + (settings.SourceStats?.Invoke(Stat.MonsterIgniteDamagePlusPctFinal) ?? 0);
                long multiplier = (long)Source(Stat.DotMultiplierPlus) + Source(Stat.AilmentDotMultiplierPlus)
                    + Source(Stat.FireDotMultiplierPlus) + Source(Stat.IgniteDotMultiplierPlus)
                    + (settings.Attack ? Source(Stat.DamageOverTimeMultiplierPlusWithAttacks)
                        : spellHit ? Source(Stat.DamageOverTimeMultiplierPlusWithSpells) : 0);
                if (critical)
                    multiplier += (long)Source(Stat.CriticalAilmentDotMultiplierPlus) + Source(Stat.CriticalIgniteDotMultiplierPlus);
                double dot = Math.Max(0, (critical ? MonsterCriticalAilmentMultiplier : 1) + multiplier / 100d);
                int igniteDamageFinalPct = WithMonster(settings.IgniteDamageFinalPct, Stat.ActiveSkillIgniteDamagePlusPctFinal);
                double igniteDps = fire * .9 * dot
                    * Math.Max(0, 1 + igniteDamageFinalPct / 100.0) * Math.Max(0, 1 + burnPct / 100d);
                if (hasOverrides)
                    igniteDps = Quantities.OfDouble("player_ailment_ignite_dps", igniteDps, s_playerAilmentIgniteDpsInputs,
                        [fire, critical ? 1 : 0, igniteDamageFinalPct, burnPct]);
                double speed = MonsterIgnites.Faster(Source, settings.Attack);
                igniteDps *= speed * Math.Max(0, 1 + monsterIgniteFinal / 100.0)
                    * Math.Max(0, 1 + Source(Stat.ActiveSkillAilmentDamagePlusPctFinal) / 100d);
                if (igniteDps > 0 && RandomRolls.Chance(Source(Stat.IgniteDamagePlus100PctFinalChance), 100, random))
                    igniteDps *= 2;
                double seconds = speed <= 0 ? 0 : Ailments.IgniteDurationSeconds / speed
                    * SourceFactor(Stat.ActiveSkillIgniteDurationPlusPctFinal)
                    * MonsterIgnites.DurationMultiplier(Source)
                    * Duration(Stat.IgniteDurationPlusPct, settings.IgniteDurationPlusPct);
                Add(Kind.Ignite, igniteDps, seconds);
            }
            if (maxLife == 0) return;
            double coldThreshold = settings.ColdThreshold > 0 ? settings.ColdThreshold : maxLife;
            if (hasOverrides)
                coldThreshold = Math.Max(1.0, Quantities.OfDouble("player_ailment_cold_threshold", coldThreshold,
                    s_playerAilmentColdThresholdInputs, [maxLife, settings.ColdThresholdMaxEs, settings.ColdThresholdEsPct]));
            // Resolve type permissions and prohibitions against the mitigated packet, including
            // target-side Changing Seasons and explicit overrides on skills without a stat reader.
            bool allChill = settings.AllDamageCanChill || get(Stat.AllDamageTakenCanChill) != 0;
            int Eligible(uint stat) => stat switch
            {
                Stat.ChaosDamageCanChill or Stat.ChaosDamageCanShock
                    when Source(Stat.ChaosDamageCanIgniteChillAndShock) != 0 => 1,
                Stat.AllDamageCanFreeze when settings.AllDamageCanFreeze => 1,
                Stat.AllDamageCanShock when settings.AllDamageCanShock => 1,
                Stat.AllDamageCanChill when allChill => 1,
                Stat.PhysicalDamageCanChill when settings.PhysicalDamageCanChill => 1,
                _ => Source(stat),
            };
            double Basis(MonsterElementalAilments.Kind kind, DamageType type) =>
                MonsterElementalAilments.Inflicting(kind, type, taken, Eligible, critical);
            double freeze = Basis(MonsterElementalAilments.Kind.Freeze, DamageType.Cold) / coldThreshold;
            double lightning = Basis(MonsterElementalAilments.Kind.Shock, DamageType.Lightning) / maxLife;
            double chilling = Basis(MonsterElementalAilments.Kind.Chill, DamageType.Cold) / coldThreshold;
            double AsThough(MonsterElementalAilments.Kind kind) => MonsterElementalAilments.AsThough(kind, Source);
            long commonEffect = (long)Source(Stat.NonDamagingAilmentEffectPlusPct)
                + (critical ? Source(Stat.NonDamagingAilmentEffectPlusPctWithCriticalStrikes) : 0);
            double effectFinal = SourceFactor(Stat.VirtualNonDamagingAilmentEffectPlusPctFinal)
                * SourceFactor(Stat.ActiveSkillNonDamagingAilmentEffectPlusPctFinal);
            // Increased effect on the source and effect on the recipient scale independently.
            long chillSourcePct = commonEffect + Source(Stat.ColdAilmentEffectPlusPct)
                + (long)(settings.SourceStats?.Invoke(Stat.ChillEffectPlusPct) ?? 0)
                + settings.ChillEffectPlusPct
                + (Magnitude(Kind.Shock, now) > 0 ? Source(Stat.ColdAilmentEffectPlusPctAgainstShockedEnemies) : 0);
            int chillEffectFinalPct = WithMonster(settings.ChillEffectFinalPct, Stat.ActiveSkillChillEffectPlusPctFinal);
            int chillSelfPct = EffectOnSelfPct(Kind.Chill, get);
            double chillMod = Math.Max(0, 1 + chillSelfPct / 100d)
                * Math.Max(0, 1 + chillEffectFinalPct / 100.0);
            if (hasOverrides)
                chillMod = Quantities.OfDouble("player_ailment_chill_mod", chillMod, s_playerAilmentChillModInputs,
                    [chillSelfPct, chillEffectFinalPct]);
            chillMod *= effectFinal * Math.Max(0, 1 + chillSourcePct / 100d);
            int minimumChill = Math.Max(settings.MinimumChill, Math.Max(Source(Stat.ChillMinimumSlowPctFromMastery),
                Math.Max(Source(Stat.ChillMinimumSlowPct), Source(Stat.ChillMinimumSlowPctFromSkill))));
            double chill = MonsterElementalAilments.Effectiveness(chilling * AsThough(MonsterElementalAilments.Kind.Chill), 1, chillMod,
                MonsterElementalAilments.ChillCap(Source), minimumChill);
            double ChillSeconds() => MonsterElementalAilments.ChillBaseSeconds
                * SourceFactor(Stat.ActiveSkillChillDurationPlusPctFinal)
                * Duration(Stat.ChillDurationPlusPct, settings.ChillDurationPlusPct);
            long priorChills = addedCounts[(int)Kind.Chill];
            if (!settings.NeverChill && chill >= 5) Add(Kind.Chill, chill, ChillSeconds());
            int freezeChance = wasChilled ? ActorScale.Saturate((long)settings.FreezeChance + Source(Stat.AdditionalChanceToFreezeChilledEnemiesPct))
                : settings.FreezeChance;
            if (wasChilled) freeze *= Math.Max(0, 1 + Source(Stat.FreezeChilledEnemiesAsThoughDealtDamagePlusPct) / 100d);
            freeze *= Math.Max(0, 1 + settings.FreezeAsThoughDamagePlusPct / 100d);
            freeze *= AsThough(MonsterElementalAilments.Kind.Freeze);
            if (!settings.NeverFreeze && (forcedNonDamaging && Source(Stat.CriticalStrikesDoNotAlwaysFreeze) == 0
                || RandomRolls.Chance(freezeChance, 100, random)))
                Add(Kind.Freeze, 100, Math.Min(3, 6 * freeze) * SourceFactor(Stat.ActiveSkillFreezeDurationPlusPctFinal)
                    * Duration(Stat.FreezeDurationPlusPct, settings.FreezeDurationPlusPct));
            long shockSourcePct = commonEffect + Source(Stat.LightningAilmentEffectPlusPct)
                + (long)(settings.SourceStats?.Invoke(Stat.ShockEffectPlusPct) ?? 0)
                + settings.ShockEffectPlusPct
                + (wasChilled ? Source(Stat.LightningAilmentEffectPlusPctAgainstChilledEnemies) : 0);
            int shockSkillFinalPct = Source(Stat.ActiveSkillShockEffectPlusPctFinal);
            int shockSelfPct = EffectOnSelfPct(Kind.Shock, get);
            double shockMod = Math.Max(0, 1 + shockSelfPct / 100d) * Math.Max(0, 1 + shockSkillFinalPct / 100d);
            if (hasOverrides)
                shockMod = Quantities.OfDouble("player_ailment_shock_mod", shockMod, s_playerAilmentShockModInputs,
                    [shockSelfPct, shockSkillFinalPct]);
            shockMod *= effectFinal * Math.Max(0, 1 + shockSourcePct / 100d);
            double shock = MonsterElementalAilments.Effectiveness(lightning * AsThough(MonsterElementalAilments.Kind.Shock), 1, shockMod,
                ShockCap(get, MonsterElementalAilments.ShockCap(Source)),
                Math.Max(settings.MinimumShock, Source(Stat.ShockMinimumDamageTakenIncreasePct)));
            int shockChance = wasChilled ? ActorScale.Saturate((long)settings.ShockChance + Source(Stat.ChanceToShockChilledEnemiesPct))
                : settings.ShockChance;
            double ShockSeconds() => MonsterElementalAilments.ShockBaseSeconds
                * Math.Max(0, 1 + WithMonster(settings.ShockDurationFinalPct, Stat.ActiveSkillShockDurationPlusPctFinal) / 100.0)
                * Duration(Stat.ShockDurationPlusPct, settings.ShockDurationPlusPct);
            long priorShocks = addedCounts[(int)Kind.Shock];
            if (!settings.NeverShock && shock >= 5 && (forcedNonDamaging || RandomRolls.Chance(shockChance, 100, random)))
                Add(Kind.Shock, shock, ShockSeconds());

            // Only accepted natural applications can grant an equivalent ailment.
            // Snapshot both results first so the granted effect cannot trigger its inverse.
            bool chilled = addedCounts[(int)Kind.Chill] != priorChills;
            bool shocked = addedCounts[(int)Kind.Shock] != priorShocks;
            if (chilled && !settings.NeverShock && Source(Stat.InflictEquivalentShockOnInflictingChillWithHits) != 0)
                Add(Kind.Shock, chill, ShockSeconds());
            if (shocked && !settings.NeverChill && Source(Stat.InflictEquivalentChillOnInflictingShockWithHits) != 0)
                Add(Kind.Chill, shock, ChillSeconds());
        }
    }

    // The increased effect of a chill or shock on the player: its own stat plus the non-damaging ailments' one
    // (chill and shock are non-damaging ailments, ReminderTextNonDamagingAilments), which the two add to.
    public static int EffectOnSelfPct(Kind kind, Func<uint, int> get) =>
        ActorScale.Saturate(EffectOnSelfPctRaw(kind, get));

    public static long EffectOnSelfPctRaw(Kind kind, Func<uint, int> get) =>
        (long)get(kind == Kind.Chill ? Stat.ChillEffectivenessOnSelfPlusPct : Stat.ShockedEffectOnSelfPlusPct)
        + get(kind == Kind.Chill ? Stat.ColdAilmentEffectOnSelfPlusPct : Stat.LightningAilmentEffectOnSelfPlusPct)
        + get(Stat.NonDamagingAilmentEffectPlusPctOnSelf);

    /// <summary>Inflicts a non-hit ailment (e.g. Vessel of Vinktar self-shock or Malachai's Loop) on the player,
    /// respecting immunity, avoidance, and self-ailment duration modifiers.</summary>
    public void ApplyFixed(Kind kind, double magnitude, double seconds, double now, Func<uint, int> get, Random random)
    {
        lock (effects)
        {
            Reconcile(get);
            double scaled = magnitude;
            if (kind is Kind.Chill or Kind.Shock)
            {
                int cap = kind == Kind.Chill ? 30 : ShockCap(get);
                int selfPct = EffectOnSelfPct(kind, get);
                scaled = Math.Min(cap, Math.Floor(magnitude * Math.Max(0, 1 + selfPct / 100.0)));
                if (Quantities.HasOverrides)
                    scaled = Quantities.OfDouble("player_ailment_reflected_magnitude", scaled, s_playerAilmentReflectedMagnitudeInputs,
                        [magnitude, cap, selfPct]);
            }
            if (kind is Kind.Chill or Kind.Shock && scaled < 5) return;
            AddLocked(kind, scaled, seconds, now, get, random);
        }
    }

    bool AddLocked(Kind kind, double magnitude, double seconds, double now, Func<uint, int> get, Random random,
        uint? source = null, int extraAvoidPct = 0, Func<Kind, bool>? canInflict = null,
        Func<double, double, bool>? redirect = null, double sourceSeconds = 0, int freezeMinimumMs = 0,
        bool reflected = false, bool chillColdTaken = false, bool chillLessDealt = false, int shockSpread = 0)
    {
        if (now < protectedUntil[(int)kind]
            || kind == Kind.Shock && now < latestShockStart + RecentEvents.WindowSeconds
                && get(Stat.CannotBeShockedIfYouHaveBeenShockedRecently) != 0) return false;
        if (canInflict is not null && !canInflict(kind)) return false;
        if (AdmissionGate is { } gate && !gate(kind)) return false;
        if (!reflected)
        {
            int reducedPct = get(KindStats[(int)kind].SelfDuration);
            // Solipsism: "2% reduced Duration of Elemental Ailments on you per 15 Intelligence".
            if (get(Stat.KeystoneSolipsism) != 0)
            {
                int intel = get(Stat.Intelligence);
                int solipsism = Math.Max(0, intel) / 15 * 2;
                if (Quantities.HasOverrides)
                    solipsism = (int)Math.Clamp(Quantities.OfDouble("player_ailment_solipsism_reduction", solipsism, s_playerAilmentSolipsismReductionInputs,
                        [intel]), int.MinValue, int.MaxValue);
                reducedPct += solipsism;
            }
            seconds *= SelfDurationFactor(kind == Kind.Ignite, reducedPct, get);
        }
        if (magnitude <= 0 || seconds <= 0 || kind == Kind.Freeze && seconds < .3 || Immune(kind, get)
            || RandomRolls.Chance(ActorScale.Saturate((long)get(KindStats[(int)kind].Avoid) + extraAvoidPct), 100, random)) return false;
        // A minimum can extend a successful freeze only after the 300 ms check.
        if (kind == Kind.Freeze && freezeMinimumMs > 0) seconds = Math.Max(seconds, freezeMinimumMs / 1000d);
        if (redirect?.Invoke(magnitude, sourceSeconds) == true) return false;
        effects.Add(new(kind, now, now + seconds / expiryRate, magnitude, source)
        {
            ChillColdTaken = chillColdTaken, ChillLessDealt = chillLessDealt, ShockSpread = shockSpread,
            Reflected = reflected,
        });
        addedCounts[(int)kind]++;
        // Prevention blocks new applications. The hit that starts the window still chills or shocks.
        uint prevention = kind switch
        {
            Kind.Chill => Stat.ChillPreventionMsWhenChilled,
            Kind.Freeze => Stat.FreezePreventionMsWhenFrozen,
            Kind.Ignite => Stat.IgnitePreventionMsWhenIgnited,
            _ => Stat.ShockPreventionMsWhenShocked,
        };
        if (get(prevention) is > 0 and var milliseconds)
            protectedUntil[(int)kind] = now + milliseconds / 1000d;
        if (kind == Kind.Ignite) latestIgniteStart = now;
        else if (kind == Kind.Shock)
        {
            latestShockStart = now;
            latestShock = (magnitude, seconds, source);
        }
        Changed?.Invoke();
        return true;
    }

    public static double SelfDurationFactor(bool ignite, int reduction, Func<uint, int> get)
    {
        bool useIgniteModifiers = ignite || get(Stat.HasIgniteDurationOnSelfAsAllElementalAilmentsOnSelf) != 0;
        if (useIgniteModifiers && !ignite)
        {
            // PanelStats folds BaseSelfIgniteDurationMinusPct and shared elemental/all-ailment duration into
            // SelfIgniteDurationMinusPct, and Headhunter adds stolen ignite reduction onto it after PanelStats.
            // Subtract the shared portion when SelfIgniteDurationMinusPct is populated so neither base ignite
            // nor shared duration is counted twice; fall back to BaseSelfIgniteDurationMinusPct on raw stat maps.
            int baseIgnite = get(Stat.BaseSelfIgniteDurationMinusPct);
            int panelIgnite = get(Stat.SelfIgniteDurationMinusPct);
            int shared = get(Stat.SelfElementalStatusDurationMinusPct) - get(Stat.BaseAllAilmentDurationOnSelfPlusPct);
            reduction += panelIgnite != 0 ? panelIgnite - shared : baseIgnite;
        }
        int abberath = useIgniteModifiers ? get(Stat.PantheonAbberathIgniteDurationOnSelfPlusPctFinal) : 0;
        double factor = Math.Max(0, 1 - reduction / 100.0);
        double code = useIgniteModifiers ? factor * Math.Max(0, 1 + abberath / 100.0) : factor;
        return !Quantities.HasOverrides ? code
            : Quantities.OfDouble("player_ailment_self_duration_factor", code, s_playerAilmentSelfDurationFactorInputs,
                [useIgniteModifiers ? 1 : 0, reduction, abberath]);
    }

    public void Inflict(Kind kind, double magnitude, double seconds, double now, Func<uint, int> get, Random random) =>
        Inflict(kind, magnitude, seconds, now, get, random, canInflict: null);

    public void Inflict(Kind kind, double magnitude, double seconds, double now, Func<uint, int> get, Random random,
        Func<Kind, bool>? canInflict) =>
        Inflict(kind, magnitude, seconds, now, get, random, canInflict, source: null);

    public void Inflict(Kind kind, double magnitude, double seconds, double now, Func<uint, int> get, Random random,
        Func<Kind, bool>? canInflict, uint? source)
        => Inflict(kind, magnitude, seconds, now, get, random, reflected: false, canInflict: canInflict, source: source);

    public void Inflict(Kind kind, double magnitude, double seconds, double now, Func<uint, int> get, Random random,
        bool reflected, Func<Kind, bool>? canInflict = null, uint? source = null,
        bool chillColdTaken = false, bool chillLessDealt = false,
        MonsterElementalAilments.ShockChill? chillOnShock = null, int shockSpread = 0)
    {
        lock (effects)
        {
            Reconcile(get);
            double Scale(Kind ailment, double value, int cap) =>
                Math.Min(cap, Math.Floor(value * Math.Max(0, 1 + EffectOnSelfPct(ailment, get) / 100.0)));
            if (kind is Kind.Chill or Kind.Shock)
            {
                int cap = kind == Kind.Chill ? 30 : ShockCap(get);
                magnitude = Scale(kind, magnitude, reflected ? Math.Max(cap, (int)magnitude) : cap);
                if (magnitude < 5) return;
            }
            bool applied = AddLocked(kind, magnitude, seconds, now, get, random, source: source, canInflict: canInflict,
                reflected: reflected, chillColdTaken: chillColdTaken, chillLessDealt: chillLessDealt, shockSpread: shockSpread);
            if (applied && kind == Kind.Shock && chillOnShock is { } chill)
            {
                double equivalent = Scale(Kind.Chill, magnitude, chill.Limit);
                if (equivalent >= 5)
                    AddLocked(Kind.Chill, equivalent, seconds, now, get, random, canInflict: canInflict,
                        reflected: reflected, chillColdTaken: chill.ColdTaken, chillLessDealt: chill.LessDealt);
            }
        }
    }

    /// <summary>Holds a non-damaging ailment until its external condition ends. Other sources retain their duration.</summary>
    public void HoldChill(uint holder, double baseMagnitude, double until, double now, Func<uint, int> get) =>
        HoldChill(holder, baseMagnitude, until, now, get, allowNew: true);

    public void HoldChill(uint holder, double baseMagnitude, double until, double now, Func<uint, int> get, bool allowNew) =>
        HoldNonDamaging(Kind.Chill, holder, baseMagnitude, until, now, get, allowNew);

    public void HoldNonDamaging(Kind kind, uint holder, double baseMagnitude, double until, double now,
        Func<uint, int> get, bool allowNew = true)
    {
        if (kind is not (Kind.Chill or Kind.Shock)) throw new ArgumentOutOfRangeException(nameof(kind));
        lock (effects)
        {
            double magnitude = until <= now || Immune(kind, get) || IsProtected(kind, now) ? 0
                : Math.Min(kind == Kind.Chill ? 30 : ShockCap(get),
                    Math.Floor(baseMagnitude * Math.Max(0, 1 + EffectOnSelfPct(kind, get) / 100d)));
            if (!UpdateHoldLocked(kind, holder, magnitude, until, now, allowNew)) return;
        }
        Changed?.Invoke();
    }

    /// <summary>Holds a Shock from an external source (such as Vessel of Vinktar) until its condition ends.</summary>
    public void HoldShock(uint holder, double baseMagnitude, double until, double now, Func<uint, int> get) =>
        HoldNonDamaging(Kind.Shock, holder, baseMagnitude, until, now, get, allowNew: true);

    bool UpdateHoldLocked(Kind kind, uint holder, double magnitude, double until, double now, bool allowNew)
    {
        int index = effects.FindIndex(effect => effect.Kind == kind && effect.Holder == holder);
        bool renewing = index >= 0 && effects[index].From <= now && effects[index].Until > now;
        if (magnitude >= 5 && !renewing && (!allowNew || AdmissionGate is { } gate && !gate(kind))) return false;
        if (index >= 0)
        {
            var old = effects[index];
            if (renewing && magnitude >= 5 && old.Magnitude == magnitude)
            {
                if (old.Until == until) return false;
                effects[index] = old with { Until = until };
                // Extending a still-running hold of the same magnitude does not change the stats or presentation;
                // a shortened hold does.
                return until < old.Until;
            }
            // Keep elapsed periods for damage integration, without bridging a gap between holds.
            effects[index] = old with { Until = Math.Min(old.Until, now), Holder = null };
        }
        else if (magnitude < 5) return false;
        if (magnitude >= 5) effects.Add(new(kind, now, until, magnitude) { Holder = holder });
        return true;
    }

    // Integrate strongest ignite through every start/end boundary: a weaker, longer ignite can resume.
    // Resistance/immunity are live; hit luck, block, suppression and the 90% hit override never enter this pass.
    // Unaffected by Ignite (PoB SelfIgniteEffect 100% less): the ignite stays on the player and in is_ignited, dealing nothing.
    // takenFrom: the increased damage taken from the strongest ignite's source monster (a Blinded one), with the shock's.
    public int Advance(double from, double until, Func<uint, int> get, int fireResistance, int maxFireResistance,
        bool fireImmune, Func<uint, int>? takenFrom = null, double dotTakenFactor = 1) =>
        Advance(from, until, get, fireResistance, maxFireResistance, fireImmune, default, takenFrom, dotTakenFactor);

    public int Advance(double from, double until, Func<uint, int> get, int fireResistance, int maxFireResistance,
        bool fireImmune, Func<uint, int>? takenFrom, double dotTakenFactor, bool suppressShock) =>
        Advance(from, until, get, fireResistance, maxFireResistance, fireImmune, default, takenFrom, dotTakenFactor, suppressShock);

    public int Advance(double from, double until, Func<uint, int> get, int fireResistance, int maxFireResistance,
        bool fireImmune, DamageTakenWindow fireDamageTime, Func<uint, int>? takenFrom = null, double dotTakenFactor = 1,
        bool suppressShock = false) =>
        Advance(from, until, get, fireResistance, maxFireResistance, fireImmune, fireDamageTime, takenFrom, dotTakenFactor,
            suppressShock, null);

    public int Advance(double from, double until, Func<uint, int> get, int fireResistance, int maxFireResistance,
        bool fireImmune, DamageTakenWindow fireDamageTime, Func<uint, int>? takenFrom, double dotTakenFactor,
        bool suppressShock, Func<uint, double, double>? sourceFactor) =>
        Advance(from, until, get, fireResistance, maxFireResistance, fireImmune, fireDamageTime, takenFrom, dotTakenFactor,
            suppressShock, sourceFactor, null);

    public int Advance(double from, double until, Func<uint, int> get, int fireResistance, int maxFireResistance,
        bool fireImmune, DamageTakenWindow fireDamageTime, Func<uint, int>? takenFrom, double dotTakenFactor,
        bool suppressShock, Func<uint, double, double>? sourceFactor, IEnumerable<double>? sourceBoundaries,
        Func<uint, double, int>? extraTakenAt = null)
    {
        lock (effects)
        {
            Reconcile(get);
            if (until <= from) return 0;
            var boundaries = effects.SelectMany(e => new[] { e.From, e.Until }).Concat(sourceBoundaries ?? [])
                .Where(t => from < t && t < until)
                .Append(from).Append(until).Distinct().Order().ToArray();
            double tickDamage = 0;
            for (int i = 1; i < boundaries.Length; i++)
            {
                double at = (boundaries[i - 1] + boundaries[i]) / 2;
                if (fireImmune || unaffectedByIgnite || effects.Where(e => e.Kind == Kind.Ignite && e.From <= at && at < e.Until)
                        .MaxBy(e => e.Magnitude) is not { } ignite) continue;
                int fromSource = ignite.Source is uint source
                    ? (takenFrom?.Invoke(source) ?? 0) + (extraTakenAt?.Invoke(source, at) ?? 0) : 0;
                double moreFromSource = ignite.Source is uint attacker ? sourceFactor?.Invoke(attacker, at) ?? 1 : 1;
                tickDamage += DamageModel.Mitigate(ignite.Magnitude, fireResistance, maxFireResistance) * moreFromSource
                    * DamageTakenFactor(at, fromSource, suppressShock) * fireDamageTime.Seconds(boundaries[i - 1], boundaries[i]);
            }
            effects.RemoveAll(e => e.Until <= until);
            double damage = carry + tickDamage * Math.Max(0, dotTakenFactor);
            int whole = (int)Math.Min(int.MaxValue, Math.Floor(damage));
            carry = damage - whole;
            return whole;
        }
    }

    /// <summary>Advances active ignites over [<paramref name="from"/>, <paramref name="until"/>] and returns the raw
    /// unmitigated Fire DoT amount (with shock/source taken and <paramref name="dotTakenFactor"/> applied, before
    /// resistance/immunity/Guard), for callers that shift Fire DoT into other damage types before mitigation.</summary>
    public double AdvanceRaw(double from, double until, Func<uint, int> get,
        Func<uint, int>? takenFrom = null, double dotTakenFactor = 1, bool suppressShock = false) =>
        AdvanceRaw(from, until, get, takenFrom, dotTakenFactor, suppressShock, null);

    public double AdvanceRaw(double from, double until, Func<uint, int> get, Func<uint, int>? takenFrom,
        double dotTakenFactor, bool suppressShock, Func<uint, double, double>? sourceFactor) =>
        AdvanceRaw(from, until, get, takenFrom, dotTakenFactor, suppressShock, sourceFactor, null);

    public double AdvanceRaw(double from, double until, Func<uint, int> get, Func<uint, int>? takenFrom,
        double dotTakenFactor, bool suppressShock, Func<uint, double, double>? sourceFactor, IEnumerable<double>? sourceBoundaries,
        Func<uint, double, int>? extraTakenAt = null)
    {
        lock (effects)
        {
            Reconcile(get);
            if (until <= from) return 0;
            var boundaries = effects.SelectMany(e => new[] { e.From, e.Until }).Concat(sourceBoundaries ?? [])
                .Where(t => from < t && t < until)
                .Append(from).Append(until).Distinct().Order().ToArray();
            double damage = 0;
            for (int i = 1; i < boundaries.Length; i++)
            {
                double at = (boundaries[i - 1] + boundaries[i]) / 2;
                if (unaffectedByIgnite || effects.Where(e => e.Kind == Kind.Ignite && e.From <= at && at < e.Until)
                        .MaxBy(e => e.Magnitude) is not { } ignite) continue;
                int fromSource = ignite.Source is uint source
                    ? (takenFrom?.Invoke(source) ?? 0) + (extraTakenAt?.Invoke(source, at) ?? 0) : 0;
                double moreFromSource = ignite.Source is uint attacker ? sourceFactor?.Invoke(attacker, at) ?? 1 : 1;
                damage += ignite.Magnitude * DamageTakenFactor(at, fromSource, suppressShock) * moreFromSource
                    * (boundaries[i] - boundaries[i - 1]);
            }
            effects.RemoveAll(e => e.Until <= until);
            return damage * dotTakenFactor;
        }
    }

    static int ShockCap(Func<uint, int> get, int limit = 50) =>
        Program.GameLogicOrNull?.AilmentLimit(Kind.Shock, limit, get) ?? limit;
}
