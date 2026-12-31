using GameServer.Core.World;

/// <summary>
/// The chill, freeze and shock the player's hits put on one monster (wiki Chill, Freeze and Shock; PoB CalcOffence's
/// non-damaging ailments). Each inflicted ailment keeps its own magnitude and duration; only the strongest of a kind
/// applies unless the shocks can stack. They stay on a corpse until they run out. Owned by the area's frame, on the connection's pauseable clock.
/// </summary>
public sealed class MonsterElementalAilments
{
    public enum Kind { Chill, Freeze, Shock }
    public sealed record Effect
    {
        Kind _kind;
        double _from, _until, _magnitude;
        bool _moreTaken, _coldTaken, _lessDealt, _startsChill, _onKill, _fixedGroundExpiry;
        int _freezeDamageTakenPct, _castSpeedPct, _movementSpeedPct, _spread, _shockStackLimit, _physicalToLightning;
        double _thawChillMagnitude, _thawChillSeconds, _duration;
        ShockChill? _chillOnShock;
        uint _source;
        ulong? _auraSource;
        internal object? Attachment { get; init; }
        /// <summary>For a proliferated copy that may spread on: whose ailment it is, the first monster's or player's, over
        /// every monster it passed.</summary>
        public object? Holder { get; init; }

        public Effect(Kind Kind, double From, double Until, double Magnitude)
        {
            _kind = Kind; _from = From; _until = Until; _magnitude = Magnitude;
        }

        public void Deconstruct(out Kind Kind, out double From, out double Until, out double Magnitude)
        {
            Kind = this.Kind; From = this.From; Until = this.Until; Magnitude = this.Magnitude;
        }

        public Kind Kind { get => _kind; init => _kind = value; }
        internal double HeldUntil { get; set; }
        public double From { get => _from; init => _from = value; }
        public double Until { get => _until; init => _until = value; }
        public double Magnitude { get => _magnitude; init => _magnitude = value; }
        // Glacial Wave: a chill from a hit of a player with enemies_chilled_by_hits_take_damage_increased_by_chill_effect
        // / ..._deal_damage_lessened_by_chill_effect, as the player had them when it landed.
        public bool MoreTaken { get => _moreTaken; init => _moreTaken = value; }
        public bool ColdTaken { get => _coldTaken; init => _coldTaken = value; }
        public int FreezeDamageTakenPct { get => _freezeDamageTakenPct; init => _freezeDamageTakenPct = value; }
        public bool LessDealt { get => _lessDealt; init => _lessDealt = value; }
        public bool StartsChill { get => _startsChill; init => _startsChill = value; }
        public ShockChill? ChillOnShock { get => _chillOnShock; init => _chillOnShock = value; }
        public int CastSpeedPct { get => _castSpeedPct; init => _castSpeedPct = value; }
        public int MovementSpeedPct { get => _movementSpeedPct; init => _movementSpeedPct = value; }
        internal double ThawChillMagnitude { get => _thawChillMagnitude; init => _thawChillMagnitude = value; }
        internal double ThawChillSeconds { get => _thawChillSeconds; init => _thawChillSeconds = value; }
        // Its proliferation radius in cells when it landed; 0 for one that does not spread, as a spread copy.
        public int Spread { get => _spread; init => _spread = value; }
        // Within the Tempest's shock on the corpse, which came after the death (a spread copy of it did not).
        public bool OnKill { get => _onKill; init => _onKill = value; }
        // The player who caused it, by their PeerId (Program.ActingPlayer when it landed); 0 when no player did. A spread
        // copy keeps its source's.
        public uint Source { get => _source; init => _source = value; }
        // Delayed and proxy applications can be credited outside that player's acting context.
        public uint? Inflicter { get; set; }
        public uint CreditedSource => Inflicter ?? Source;
        // An ally can credit a player without qualifying as that player's own application.
        public bool OwnAilment { get; set; } = true;
        internal ulong? AuraSource { get => _auraSource; init => _auraSource = value; }
        internal bool FixedGroundExpiry { get => _fixedGroundExpiry; init => _fixedGroundExpiry = value; }
        internal int ShockStackLimit { get => _shockStackLimit; init => _shockStackLimit = value; }
        internal int PhysicalToLightning { get => _physicalToLightning; init => _physicalToLightning = value; }
        public double Duration { get => _duration; init => _duration = value; }

        internal void SetChillOnShock(ShockChill? chillOnShock) => _chillOnShock = chillOnShock;
        internal void SetComputed(double magnitude, double until, double duration, uint source,
            int freezeDamageTakenPct, double thawChillMagnitude, double thawChillSeconds,
            int shockStackLimit, int physicalToLightning, int castSpeedPct, int movementSpeedPct, bool startsChill)
        {
            _magnitude = magnitude; _until = until; _duration = duration; _source = source;
            _freezeDamageTakenPct = freezeDamageTakenPct;
            _thawChillMagnitude = thawChillMagnitude; _thawChillSeconds = thawChillSeconds;
            _shockStackLimit = shockStackLimit; _physicalToLightning = physicalToLightning;
            _castSpeedPct = castSpeedPct; _movementSpeedPct = movementSpeedPct; _startsChill = startsChill;
        }
    }
    public readonly record struct ShockChill(int Limit, bool ColdTaken, bool LessDealt);

    public readonly record struct ShockRules(int MagnitudeLimit, int StackLimit)
    {
        internal double ClampMagnitude(double value) => MagnitudeLimit > 0 ? Math.Min(MagnitudeLimit, value) : value;
    }

    public readonly record struct FreezeRules(int BuildupDurationIncrease, double BuildupSeconds, int ThawChillMagnitude)
    {
        public int DamageTakenPct { get; init; }
        public bool BypassHitDurationThreshold { get; init; }
    }

    public readonly record struct HitRules(ShockRules Shock, FreezeRules Freeze);
    List<Effect>? effects;
    // Set on the first source mark. Standalone stores need no ownership notifications.
    internal SpawnedMonster? MarkedTarget;
    List<(object Owner, Kind Kind, double From, Func<double, bool> Current)>? expiryHolds;
    double expiryRate = 1;
    /// <summary>The rate its chills, freezes and shocks expire at: 1, or the monster's debuff expiry rate (a curse such
    /// as Temporal Chains), as MonsterIgnites.ExpiryRate.</summary>
    public double ExpiryRate => expiryRate;
    int freezeBuildupStacks;
    double freezeBuildupUntil, shownFreezeBuildupUntil;
    int freezeBuildupDurationIncrease;
    int shownFreezeBuildupStacks;

    public bool FreezeBuildupChanged(double now, out double remaining)
    {
        if (freezeBuildupUntil != 0 && freezeBuildupUntil <= now)
        {
            freezeBuildupStacks = 0;
            freezeBuildupUntil = 0;
        }
        remaining = freezeBuildupUntil > now ? freezeBuildupUntil - now : 0;
        if (shownFreezeBuildupUntil == freezeBuildupUntil && shownFreezeBuildupStacks == freezeBuildupStacks) return false;
        (shownFreezeBuildupUntil, shownFreezeBuildupStacks) = (freezeBuildupUntil, freezeBuildupStacks);
        return true;
    }

    internal bool HasExpiryHolds => expiryHolds is { Count: > 0 };

    public void HoldExpiry(object owner, Kind kind, double now, Func<double, bool> current)
    {
        expiryHolds ??= [];
        double from = now;
        foreach (var hold in expiryHolds)
            if (hold.Kind == kind && hold.Current(now)) from = Math.Min(from, hold.From);
        expiryHolds.Add((owner, kind, from, current));
    }

    public void ReleaseExpiry(object owner) => ReleaseExpiry(owner, double.NaN);

    public void ReleaseExpiry(object owner, double now)
    {
        if (expiryHolds is not { } holds) return;
        for (int i = holds.Count - 1; i >= 0; i--)
            if (ReferenceEquals(holds[i].Owner, owner))
            {
                if (double.IsFinite(now)) SettleHold(holds[i], now);
                holds.RemoveAt(i);
            }
    }

    public void EndExpiryHolds(Kind kind, double now)
    {
        if (expiryHolds is not { Count: > 0 } holds) return;
        for (int i = holds.Count - 1; i >= 0; i--)
            if (holds[i].Kind == kind)
            {
                SettleHold(holds[i], now);
                holds.RemoveAt(i);
            }
    }

    // A poll can run after cancellation but before disposal. Determine the first invalid
    // instant while the hold is still available, before retiring any expired effects.
    void SettleHold((object Owner, Kind Kind, double From, Func<double, bool> Current) hold, double now)
    {
        double end = now;
        if (end <= hold.From) return;
        if (!hold.Current(now))
        {
            double start = hold.From;
            if (!hold.Current(start)) return;
            for (int i = 0; i < 56; i++)
            {
                double mid = start + (end - start) * .5;
                if (mid <= start || mid >= end) break;
                if (hold.Current(mid)) start = mid;
                else end = mid;
            }
        }
        if (effects is not null)
            foreach (var effect in effects) Extend(effect);
        if (SpreadOf(hold.Kind) is { } shared) Extend(shared);

        void Extend(Effect effect)
        {
            if (effect.Kind == hold.Kind && !effect.FixedGroundExpiry && hold.From < effect.Until
                && effect.From < end && effect.Until < end)
                effect.HeldUntil = Math.Max(effect.HeldUntil, end);
        }
    }

    public void SettleEndedHolds(double now) => SettleExpiryHolds(now, includeActive: false);

    // A displacement replaces the walker's path. Record active coverage on the old path
    // before that happens, keeping valid holds eligible to continue at the destination.
    public void SettleExpiryHolds(double now, bool includeActive)
    {
        if (expiryHolds is not { Count: > 0 } holds) return;
        for (int i = holds.Count - 1; i >= 0; i--)
        {
            if (!(now >= holds[i].From)) continue;
            bool active = holds[i].Current(now);
            if (!active || includeActive) SettleHold(holds[i], now);
            if (!active) holds.RemoveAt(i);
        }
    }

    // Keep only the numeric source of a held shock, never the caster or an attachment.
    readonly record struct PastShock(double From, double Until, double Magnitude, int StackLimit, bool OnKill,
        double HeldFrom, uint HeldSource, bool Spread);
    List<PastShock>? elapsedShocks;
    double lastShockEnd = double.NegativeInfinity;

    readonly record struct PastCold(Kind Kind, double From, double Until, double Magnitude, int Taken,
        bool MoreTaken, bool ColdTaken, bool LessDealt);
    List<PastCold>? elapsedCold;
    double lastColdEnd = double.NegativeInfinity;

    void ArchiveEffect(Effect effect, double now)
    {
        if (effect.Kind is Kind.Freeze or Kind.Chill)
        {
            double until = Math.Min(now, effect.Until);
            if (until <= effect.From || until <= now - 10) return;
            elapsedCold ??= [];
            for (int i = elapsedCold.Count - 1; i >= 0; i--)
                if (elapsedCold[i].Until <= now - 10) elapsedCold.RemoveAt(i);
            bool coldOnly = ReferenceEquals(effect, coldTakenSpread) && !ReferenceEquals(effect, spreadChill);
            elapsedCold.Add(new(effect.Kind, effect.From, until, effect.Magnitude, effect.FreezeDamageTakenPct,
                !coldOnly && effect.MoreTaken, effect.ColdTaken, !coldOnly && effect.LessDealt));
            lastColdEnd = Math.Max(lastColdEnd, until);
            return;
        }
        if (effect.Kind != Kind.Shock || effect.From >= now) return;
        elapsedShocks ??= [];
        for (int i = elapsedShocks.Count - 1; i >= 0; i--)
            if (elapsedShocks[i].Until <= now - 10) elapsedShocks.RemoveAt(i);
        // A copy or aura can be replaced after interruption but before presentation
        // or disposal has recorded the hold's actual end.
        if (effect.Until <= now && !effect.FixedGroundExpiry) SettleEndedHolds(now);
        double end = Expired(effect, now) ? Math.Max(effect.Until, effect.HeldUntil) : now;
        if (end <= now - 10) return;
        lastShockEnd = Math.Max(lastShockEnd, end);
        bool extended = effect.Until < end;
        if (!extended && effect.ShockStackLimit == 0 && elapsedShocks.Count > 0
            && elapsedShocks[^1] is { StackLimit: 0, HeldFrom: double.PositiveInfinity } previous
            && previous.Until == effect.From && previous.Magnitude == effect.Magnitude && previous.OnKill == effect.OnKill)
            elapsedShocks[^1] = previous with { Until = end };
        else
            elapsedShocks.Add(new(effect.From, end, effect.Magnitude, effect.ShockStackLimit, effect.OnKill,
                extended ? effect.Until : double.PositiveInfinity, extended ? effect.CreditedSource : 0,
                    ReferenceEquals(effect, spreadShock)));
    }

    /// <summary>Whether a shock with this original deadline still applies solely because its expiry was held.</summary>
    public bool ShockHeldAt(uint source, double deadline, double at, bool spread)
    {
        if (at < deadline) return false;
        if (spread)
        {
            if (spreadShock is { } copy && Matches(copy)) return true;
        }
        else if (effects is not null)
            foreach (var effect in effects)
                if (Matches(effect)) return true;
        if (at < lastShockEnd && elapsedShocks is not null)
            foreach (var past in elapsedShocks)
                if (past.Spread == spread && past.HeldFrom == deadline && at < past.Until
                    && (past.HeldSource == 0 || past.HeldSource == source)) return true;
        return false;

        bool Matches(Effect effect) => effect.Kind == Kind.Shock && effect.Until == deadline
            && (effect.CreditedSource == 0 || effect.CreditedSource == source) && !Expired(effect, at);
    }

    bool Expired(Effect effect, double now)
    {
        if (effect.Until > now || effect.HeldUntil > now) return false;
        if (effect.FixedGroundExpiry || expiryHolds is null) return true;
        foreach (var hold in expiryHolds)
            if (hold.Kind == effect.Kind && hold.From < effect.Until && hold.Current(now))
                return false;
        return true;
    }

    public void SetExpiryRate(double now, double rate)
    {
        rate = Math.Max(.25, rate);
        if (effects is { } list)
            for (int i = 0; i < list.Count; i++)
                if (!list[i].FixedGroundExpiry)
                    list[i] = list[i] with { Until = RecipientEffectTime.RetimedDeadline(list[i].Until, Math.Max(now, list[i].From), expiryRate, rate) };
        expiryRate = rate;
    }
    // The strongest of each kind another enemy's proliferation puts on this one, set again on every AI tick.
    Dictionary<Kind, double>? preventionUntil;
    Effect? spreadChill, spreadFreeze, spreadShock;
    Effect? coldTakenSpread;
    // What the client was last sent: each kind's magnitude and proliferation radius (its buff's aura art), the action
    // speed stat and the factor its walk speed carries.
    readonly record struct Shown(int Magnitude, int Spread, uint Source, double Until, double Rate);
    Shown shownChill, shownFreeze, shownShock;
    byte shownMask;
    /// <summary>The BuffVisuals row each shown kind's buff went with (null: the row's own), kept by its sender so a
    /// change of radius alone keeps the art.</summary>
    public Dictionary<Kind, (uint Source, ushort? Visual)> ShownVisuals => shownVisuals ??= [];
    Dictionary<Kind, (uint Source, ushort? Visual)>? shownVisuals;
    public int SentActionSpeed;
    public double WalkFactor = 1;

    bool HasSpread => spreadChill is not null || spreadFreeze is not null || spreadShock is not null;

    Effect? SpreadOf(Kind kind) => kind switch
    {
        Kind.Chill => spreadChill,
        Kind.Freeze => spreadFreeze,
        _ => spreadShock,
    };

    void SetSpread(Kind kind, Effect? value)
    {
        switch (kind)
        {
            case Kind.Chill: spreadChill = value; break;
            case Kind.Freeze: spreadFreeze = value; break;
            default: spreadShock = value; break;
        }
    }

    void ClearSpread() => spreadChill = spreadFreeze = spreadShock = null;

    bool TryGetShown(Kind kind, out Shown value)
    {
        byte bit = (byte)(1 << (int)kind);
        if ((shownMask & bit) == 0) { value = default; return false; }
        value = kind switch { Kind.Chill => shownChill, Kind.Freeze => shownFreeze, _ => shownShock };
        return true;
    }

    void SetShown(Kind kind, Shown value)
    {
        shownMask |= (byte)(1 << (int)kind);
        switch (kind)
        {
            case Kind.Chill: shownChill = value; break;
            case Kind.Freeze: shownFreeze = value; break;
            default: shownShock = value; break;
        }
    }

    void ClearShown(Kind kind) => shownMask &= (byte)~(1 << (int)kind);

    /// <summary>The next start or scheduled expiry of a timed elemental ailment after this time.</summary>
    public double NextChangeAt(double now)
    {
        double next = double.PositiveInfinity;
        if (effects is { } list)
            for (int i = 0; i < list.Count; i++) Check(list[i]);
        if (spreadChill is not null) Check(spreadChill);
        if (coldTakenSpread is not null && !ReferenceEquals(coldTakenSpread, spreadChill)) Check(coldTakenSpread);
        if (spreadFreeze is not null) Check(spreadFreeze);
        if (spreadShock is not null) Check(spreadShock);
        if (now < lastShockEnd && elapsedShocks is not null)
            foreach (var past in elapsedShocks)
                if (past.From > now) next = Math.Min(next, past.From);
                else if (past.Until > now) next = Math.Min(next, past.Until);
        if (now < lastColdEnd && elapsedCold is not null)
            foreach (var past in elapsedCold)
                if (past.From > now) next = Math.Min(next, past.From);
                else if (past.Until > now) next = Math.Min(next, past.Until);
        return next;

        void Check(Effect effect)
        {
            if (effect.From > now) next = Math.Min(next, effect.From);
            else if (Math.Max(effect.Until, effect.HeldUntil) > now) next = Math.Min(next, Math.Max(effect.Until, effect.HeldUntil));
        }
    }

    /// <summary>Moves the active elemental ailments without carrying their old presentation identities.</summary>
    public void MoveTo(MonsterElementalAilments target)
    {
        if (ReferenceEquals(this, target)) return;
        if (effects is { Count: > 0 } list) (target.effects ??= new(list.Count)).AddRange(list);
        target.preventionUntil = preventionUntil;
        preventionUntil = null;
        target.spreadChill = spreadChill;
        target.spreadFreeze = spreadFreeze;
        target.spreadShock = spreadShock;
        target.coldTakenSpread = coldTakenSpread;
        target.expiryRate = expiryRate;
        (target.freezeBuildupStacks, target.freezeBuildupUntil) = (freezeBuildupStacks, freezeBuildupUntil);
        target.freezeBuildupDurationIncrease = freezeBuildupDurationIncrease;
        (target.shownFreezeBuildupStacks, target.shownFreezeBuildupUntil) = (0, 0);
        target.Shattered = Shattered;
        target.shownMask = 0;
        target.shownVisuals?.Clear();
        target.SentActionSpeed = 0;
        target.WalkFactor = 1;

        effects?.Clear();
        ClearSpread();
        coldTakenSpread = null;
        expiryRate = 1;
        (freezeBuildupStacks, freezeBuildupUntil) = (0, 0);
        (shownFreezeBuildupStacks, shownFreezeBuildupUntil) = (0, 0);
        Shattered = false;
        shownMask = 0;
        shownVisuals?.Clear();
        SentActionSpeed = 0;
        WalkFactor = 1;
    }

    public bool Idle => (effects is null || effects.Count == 0) && !HasSpread && shownMask == 0 && SentActionSpeed == 0 && WalkFactor == 1;

    uint StrongestSource(Kind kind, double now)
    {
        double bestMag = -1;
        uint bestSource = 0;
        if (effects is { } list)
            for (int i = 0; i < list.Count; i++)
            {
                var e = list[i];
                if (e.Kind == kind && e.From <= now && !Expired(e, now) && e.Magnitude > bestMag)
                {
                    bestMag = e.Magnitude;
                    bestSource = e.Source;
                }
            }
        if (SpreadOf(kind) is { } shared && shared.From <= now && !Expired(shared, now) && shared.Magnitude > bestMag)
            bestSource = shared.Source;
        return bestSource;
    }

    // The AI asks every living monster each tick; keep zero-allocation even when ailments are active.
    public double Magnitude(Kind kind, double now)
    {
        var list = effects;
        var shared = SpreadOf(kind);
        if (kind == Kind.Shock) return ShockMagnitude(now);
        double max = 0;
        if (now < lastColdEnd && elapsedCold is not null)
            foreach (var past in elapsedCold)
                if (past.Kind == kind && past.From <= now && now < past.Until) max = Math.Max(max, past.Magnitude);
        if (list is not null)
            for (int i = 0; i < list.Count; i++)
            {
                var effect = list[i];
                if (effect.Kind == kind && effect.From <= now && !Expired(effect, now) && effect.Magnitude > max)
                    max = effect.Magnitude;
            }
        if (shared is not null && shared.From <= now && !Expired(shared, now) && shared.Magnitude > max)
            max = shared.Magnitude;
        return max;
    }

    public int ShockPhysicalConversion(double now)
    {
        int percent = 0;
        if (effects is { } list)
            for (int i = 0; i < list.Count; i++)
            {
                var shock = list[i];
                if (shock.Kind == Kind.Shock && shock.PhysicalToLightning > percent
                    && shock.From <= now && !Expired(shock, now))
                    percent = shock.PhysicalToLightning;
            }
        if (spreadShock is { } shared && shared.From <= now && !Expired(shared, now) && shared.PhysicalToLightning > percent)
            percent = shared.PhysicalToLightning;
        return percent;
    }

    double ShockMagnitude(double now)
    {
        var list = effects;
        if ((list is null || list.Count == 0) && spreadShock is null && elapsedShocks is null) return 0;
        double strongest = 0, stacked = 0, weakestStack = double.PositiveInfinity;
        int stacks = 0, limit = 0;
        if (list is not null)
            for (int i = 0; i < list.Count; i++) Accumulate(list[i]);
        if (spreadShock is { } shared) Accumulate(shared);
        if (now < lastShockEnd && elapsedShocks is not null)
            foreach (var past in elapsedShocks)
                if (past.From <= now && now < past.Until) Add(past.Magnitude, past.StackLimit);
        if (strongest > 0 && limit > 0 && stacks >= limit) stacked -= weakestStack;
        return strongest + stacked;

        void Accumulate(Effect effect)
        {
            if (effect.Kind != Kind.Shock || effect.From > now || Expired(effect, now)) return;
            Add(effect.Magnitude, effect.ShockStackLimit);
        }

        void Add(double magnitude, int stackLimit)
        {
            if (stackLimit == 0)
            {
                strongest = Math.Max(strongest, magnitude);
                return;
            }
            stacked += magnitude;
            weakestStack = Math.Min(weakestStack, magnitude);
            limit = Math.Max(limit, stackLimit);
            stacks++;
        }
    }

    public (int Cast, int Movement) ShockSpeedModifiers(double now)
    {
        var list = effects;
        if ((list is null || list.Count == 0) && spreadShock is null) return default;
        int cast = 0, move = 0;
        if (list is not null)
            for (int i = 0; i < list.Count; i++) Accumulate(list[i]);
        if (spreadShock is { } shared) Accumulate(shared);
        return (cast, move);

        void Accumulate(Effect effect)
        {
            if (effect.Kind != Kind.Shock || effect.From > now || Expired(effect, now)) return;
            cast = Math.Min(cast, effect.CastSpeedPct);
            move = Math.Min(move, effect.MovementSpeedPct);
        }
    }

    /// <summary>Removes the selected active ailment, including weaker sources under the strongest one.</summary>
    public bool RemoveActive(Kind kind, double now)
    {
        if (Magnitude(kind, now) <= 0) return false;
        if (kind == Kind.Shock && expiryHolds is { Count: > 0 })
            foreach (var hold in expiryHolds)
                if (hold.Kind == kind) SettleHold(hold, now);
        if (effects is { } list)
            for (int i = list.Count - 1; i >= 0; i--)
                if (list[i].Kind == kind && list[i].From <= now)
                {
                    ArchiveEffect(list[i], now);
                    list.RemoveAt(i);
                }
        if (SpreadOf(kind) is { } shared) ArchiveEffect(shared, now);
        if (kind == Kind.Chill)
        {
            if (coldTakenSpread is not null && !ReferenceEquals(coldTakenSpread, spreadChill)) ArchiveEffect(coldTakenSpread, now);
            coldTakenSpread = null;
        }
        SetSpread(kind, null);
        if (MarkedTarget is { } target) Program.GameLogicOrNull?.MonsterAilmentChanged(target, kind, now, null);
        return true;
    }

    /// <summary>Whether it was frozen when it died: a shattered one was, though its freeze is gone.</summary>
    public bool FrozenAtDeath(double now) => Shattered || Magnitude(Kind.Freeze, now) > 0;

    /// <summary>Whether it was shocked when it died: Within the Tempest's shock on its corpse does not count.</summary>
    public bool ShockedAtDeath(double now)
    {
        if (ShockAtDeath(now) is not null) return true;
        if (now < lastShockEnd && elapsedShocks is not null)
            foreach (var past in elapsedShocks)
                if (!past.OnKill && past.Magnitude > 0 && past.From <= now && now < past.Until) return true;
        return false;
    }

    /// <summary>The strongest shock it had when it died, or null: Within the Tempest's on its corpse does not count.</summary>
    public Effect? ShockAtDeath(double now)
    {
        Effect? strongest = null;
        if (effects is { } list)
            for (int i = 0; i < list.Count; i++)
            {
                var effect = list[i];
                if (effect.Kind == Kind.Shock && !effect.OnKill && effect.Magnitude > 0
                    && effect.From <= now && !Expired(effect, now)
                    && (strongest is null || effect.Magnitude > strongest.Magnitude))
                    strongest = effect;
            }
        if (spreadShock is { } shared && !shared.OnKill && shared.Magnitude > 0
            && shared.From <= now && !Expired(shared, now)
            && (strongest is null || shared.Magnitude > strongest.Magnitude))
            strongest = shared;
        return strongest;
    }

    /// <summary>Berek's Respite: a new shock equivalent to a killed monster's, its effect and remaining duration (wiki
    /// Berek's Respite), so no modifier changes it; only this monster's immunity counts. The remaining duration moves from
    /// <paramref name="source"/>'s expiry rate to this monster's. It does not spread.</summary>
    public void Equivalent(MonsterElementalAilments source, Effect shock, double now, Func<uint, int> target)
    {
        if (!Immune(shock.Kind, target))
        {
            double duration = Math.Max(0, shock.Until - now) * source.expiryRate;
            (effects ??= new(2)).Add(shock with { From = now, Until = now + duration / expiryRate, Duration = duration, Spread = 0, OnKill = false,
                ShockStackLimit = 0 });
            if (Volatile.Read(ref anyAdded) == 0) Interlocked.Exchange(ref anyAdded, 1);
        }
    }

    /// <summary>Seconds until the last active effect of <paramref name="kind"/> ends (0 when none).</summary>
    public double Remaining(Kind kind, double now)
    {
        double remaining = 0;
        if (effects is { } list)
            for (int i = 0; i < list.Count; i++)
            {
                var effect = list[i];
                if (effect.Kind == kind && effect.From <= now && !Expired(effect, now))
                    remaining = Math.Max(remaining, Math.Max(0, effect.Until - now) * expiryRate);
            }
        if (SpreadOf(kind) is { } shared && shared.From <= now && !Expired(shared, now))
            remaining = Math.Max(remaining, Math.Max(0, shared.Until - now) * expiryRate);
        return remaining;
    }

    public double AppliedUntil(Kind kind, uint source, double now)
    {
        double until = now;
        if (effects is { } list)
            for (int i = 0; i < list.Count; i++)
            {
                var effect = list[i];
                if (effect.Kind == kind && effect.AuraSource is null && effect.CreditedSource == source
                    && effect.From <= now && now < effect.Until)
                    until = Math.Max(until, effect.Until);
            }
        return until;
    }

    public void RefreshChillAndShock(double now)
    {
        if (effects is not { } list) return;
        for (int i = 0; i < list.Count; i++)
        {
            var effect = list[i];
            if (!effect.FixedGroundExpiry && (effect.Kind is Kind.Chill or Kind.Shock)
                && effect.From <= now && now < effect.Until && effect.Duration > 0)
            {
                ArchiveEffect(effect, now);
                list[i] = effect with { From = now, Until = now + effect.Duration / expiryRate };
                if (MarkedTarget is { } target)
                    Program.GameLogicOrNull?.MonsterAilmentChanged(target, effect.Kind, now, list[i]);
            }
        }
    }

    /// <summary>Action speed: 0 while frozen, else less by the chill's effect.</summary>
    public double ActionFactor(double now) => Magnitude(Kind.Freeze, now) > 0 ? 0 : 1 - Magnitude(Kind.Chill, now) / 100;

    /// <summary>Glacial Wave: while a chill from such a hit lasts, the monster takes increased damage by its strongest
    /// chill's effect (from any source, wiki Glacial Wave; PoB CalcPerform DamageTaken INC).</summary>
    /// <summary>One pass for the per-hit damage-taken terms: shock magnitude, increased taken from a
    /// MoreTaken chill, the frozen damage taken percentage, and cold taken from a ColdTaken chill.</summary>
    public void DamageTakenParts(double now, out double shock, out double chillTaken, out int frozenTaken,
        out double coldFromChill)
    {
        shock = chillTaken = 0;
        var list = effects;
        if ((list is null || list.Count == 0) && !HasSpread && coldTakenSpread is null && now >= lastShockEnd && now >= lastColdEnd)
        {
            frozenTaken = 0;
            coldFromChill = 0;
            return;
        }
        var (chillMax, chillMore, _, cold, frozen) = EarlierCold(now);
        coldFromChill = cold;
        frozenTaken = frozen;
        bool anyShock = false;
        if (list is not null)
            for (int i = 0; i < list.Count; i++)
            {
                var e = list[i];
                if (e.From > now) continue;
                if (e.Kind == Kind.Chill)
                {
                    if (!Expired(e, now))
                    {
                        if (e.Magnitude > chillMax) chillMax = e.Magnitude;
                        if (e.MoreTaken) chillMore = true;
                    }
                    if (e.ColdTaken && now < e.Until && e.Magnitude > coldFromChill) coldFromChill = e.Magnitude;
                }
                else if (e.Kind == Kind.Freeze)
                {
                    if (e.FreezeDamageTakenPct > frozenTaken && !Expired(e, now)) frozenTaken = e.FreezeDamageTakenPct;
                }
                else if (e.Kind == Kind.Shock && !Expired(e, now)) anyShock = true;
            }
        if (spreadChill is { } ch && ch.From <= now && !Expired(ch, now))
        {
            if (ch.Magnitude > chillMax) chillMax = ch.Magnitude;
            if (ch.MoreTaken) chillMore = true;
        }
        if (spreadFreeze is { } fr && fr.From <= now && !Expired(fr, now)
            && fr.FreezeDamageTakenPct > frozenTaken) frozenTaken = fr.FreezeDamageTakenPct;
        if (spreadShock is { } sh && sh.From <= now && !Expired(sh, now)) anyShock = true;
        if (chillMore) chillTaken = chillMax;
        if (anyShock || now < lastShockEnd) shock = ShockMagnitude(now);
        if (coldTakenSpread is { } copy && copy.From <= now && now < copy.Until && copy.Magnitude > coldFromChill)
            coldFromChill = copy.Magnitude;
    }

    public double ChillDamageTakenPct(double now)
    {
        var list = effects;
        bool more = EarlierCold(now).More;
        if (list is not null)
            for (int i = 0; i < list.Count; i++)
            {
                var effect = list[i];
                if (effect.Kind == Kind.Chill && effect.MoreTaken && effect.From <= now && !Expired(effect, now)) { more = true; break; }
            }
        if (!more && spreadChill is { } shared)
            more = shared.MoreTaken && shared.From <= now && !Expired(shared, now);
        return more ? Magnitude(Kind.Chill, now) : 0;
    }

    (double Chill, bool More, bool Less, double Cold, int Frozen) EarlierCold(double now)
    {
        if (!(now < lastColdEnd) || elapsedCold is null) return default;
        double chill = 0, cold = 0;
        bool more = false, less = false;
        int frozen = 0;
        foreach (var past in elapsedCold)
        {
            if (past.From > now || now >= past.Until) continue;
            if (past.Kind == Kind.Freeze) frozen = Math.Max(frozen, past.Taken);
            else
            {
                chill = Math.Max(chill, past.Magnitude);
                more |= past.MoreTaken;
                less |= past.LessDealt;
                if (past.ColdTaken) cold = Math.Max(cold, past.Magnitude);
            }
        }
        return (chill, more, less, cold, frozen);
    }

    public int FrozenDamageTakenPct(double now)
    {
        var list = effects;
        int strongest = EarlierCold(now).Frozen;
        if (list is not null)
            for (int i = 0; i < list.Count; i++)
            {
                var effect = list[i];
                if (effect.Kind == Kind.Freeze && effect.FreezeDamageTakenPct > strongest
                    && effect.From <= now && !Expired(effect, now))
                    strongest = effect.FreezeDamageTakenPct;
            }
        if (spreadFreeze is { } copy && copy.From <= now && !Expired(copy, now) && copy.FreezeDamageTakenPct > strongest)
            strongest = copy.FreezeDamageTakenPct;
        return strongest;
    }

    public double ColdDamageTakenFromChillPct(double now)
    {
        var list = effects;
        double strongest = EarlierCold(now).Cold;
        if (list is not null)
            for (int i = 0; i < list.Count; i++)
            {
                var effect = list[i];
                if (effect.Kind == Kind.Chill && effect.ColdTaken && effect.From <= now && now < effect.Until
                    && effect.Magnitude > strongest)
                    strongest = effect.Magnitude;
            }
        if (coldTakenSpread is { } copy && copy.From <= now && now < copy.Until && copy.Magnitude > strongest)
            strongest = copy.Magnitude;
        return strongest;
    }

    /// <summary>Glacial Wave: and deals less damage by half that effect (PoB CalcPerform Damage MORE −effect / 2).</summary>
    public double ChillDamageDealtFactor(double now)
    {
        bool less = EarlierCold(now).Less;
        if (effects is { } list)
            for (int i = 0; i < list.Count; i++)
            {
                var effect = list[i];
                if (effect.Kind == Kind.Chill && effect.LessDealt && effect.From <= now && !Expired(effect, now)) { less = true; break; }
            }
        if (!less && spreadChill is { } shared)
            less = shared.LessDealt && shared.From <= now && !Expired(shared, now);
        return less ? 1 - Magnitude(Kind.Chill, now) / 200 : 1;
    }

    /// <summary>
    /// virtual_{kind}_proliferation_radius as the client's calculators build it, the largest of its sources. Shock
    /// (0x14282eef0): the gloves', Elemental Proliferation's (virtual_elemental_status_effect_aura_radius, itself the larger
    /// of its two sources), Vinktar's flask's, the ascendancy's and the mastery's radius, and 15 with
    /// shock_proliferation_radius_is_at_least_15 (Within the Tempest). Freeze (0x14282f3c0): Elemental Proliferation's, 12
    /// with spread_freeze_to_nearby_enemies, the gloves', the ascendancy's and the amulet's. Chill (0x14282f7b0): Elemental
    /// Proliferation's and the ascendancy's. The calculators scale none of them by area of effect; <see cref="SpreadRadius"/>
    /// does.
    /// </summary>
    public static int ProliferationRadius(Kind kind, Func<uint, int> get)
    {
        int elemental = Math.Max(get(Stat.ElementalStatusEffectAuraRadius), get(Stat.ElementalistElementalStatusEffectAuraRadius));
        int ascendancy = get(Stat.AscendancyNonDamagingElementalAilmentProliferationRadius);
        int radius = kind switch
        {
            Kind.Chill => Math.Max(elemental, ascendancy),
            Kind.Freeze => Math.Max(Math.Max(elemental, get(Stat.SpreadFreezeToNearbyEnemies) != 0 ? 12 : 0),
                Math.Max(get(Stat.GlovesFreezeProliferationRadius),
                    Math.Max(ascendancy, get(Stat.AmuletFreezeProliferationRadius)))),
            _ => Math.Max(Math.Max(get(Stat.GlovesShockProliferationRadius), elemental),
                Math.Max(get(Stat.UniqueVinktarsFlaskShockProliferationRadius),
                    Math.Max(ascendancy, Math.Max(get(Stat.PassiveMasteryShockProliferationRadius),
                        get(Stat.ShockProliferationRadiusIsAtLeast15) != 0 ? 15 : 0)))),
        };
        return Math.Max(0, radius);
    }

    /// <summary>The cells an ailment spreads: that radius grown by the area of effect modifier <paramref name="area"/>
    /// (SkillArea.Modifier) like a skill's area, × its square root truncated to two places (wiki Elemental proliferation:
    /// the area of proliferation is affected by modifiers to area of effect).</summary>
    public static int SpreadRadius(Kind kind, Func<uint, int> attacker, double area) =>
        (int)Math.Floor(ProliferationRadius(kind, attacker) * Math.Floor(100 * Math.Sqrt(Math.Max(0, area))) / 100);

    /// <summary>This monster's own chills, freezes and shocks that spread, alive or a corpse. Each is an aura of its own
    /// radius (wiki Elemental proliferation), so a weaker one with a wider radius still reaches the enemies beyond a
    /// stronger one's. Read lazily: the caller collects every choice before <see cref="Proliferated"/> changes a copy.</summary>
    public IEnumerable<Effect> Spreading(double now) =>
        effects is null || effects.Count == 0 ? [] : effects.Where(e => Spreads(e, now));

    bool Spreads(Effect effect, double now) => effect.Spread > 0 && effect.From <= now && !Expired(effect, now);

    /// <summary>The copy of the kind that spreads on from here, alive or a corpse
    /// (<see cref="ProliferatedCopiesSpread"/>); null when none does. The caller spreads the ailment of its
    /// <see cref="Effect.Holder"/>, not the copy: copies next to each other would keep themselves alive otherwise.</summary>
    public Effect? SpreadingCopy(Kind kind, double now) => ProliferatedCopiesSpread
        && SpreadOf(kind) is { Spread: > 0, Holder: not null } copy && copy.From <= now ? copy : null;

    /// <summary>The same for the strongest chill copy that increases cold damage taken, which a stronger ordinary one can
    /// cover.</summary>
    public Effect? SpreadingColdTakenCopy(double now) => ProliferatedCopiesSpread
        && coldTakenSpread is { Spread: > 0, Holder: not null } copy && copy.From <= now ? copy : null;

    /// <summary>When true, a proliferated chill, freeze or shock keeps its source's radius and spreads on in turn (enemy 1
    /// to 2, then 2 to 3...); it still ends with the first one. False is the game's: a copy does not spread again.</summary>
    public static bool ProliferatedCopiesSpread { get; set; }

    /// <summary>Proliferation (wiki Elemental proliferation): the strongest spreading ailment of a kind whose radius
    /// reaches this monster affects it at the same effect until that one ends, like an aura; the copy does not spread
    /// again and is not a new ailment. Null, or a monster immune to the kind, takes it off.</summary>
    public void Proliferated(Kind kind, Effect? source, Func<uint, int> target) =>
        Proliferated(kind, source, target, source is { ColdTaken: true } ? source : null);

    public void Proliferated(Kind kind, Effect? source, Func<uint, int> target, Effect? coldTaken) =>
        Proliferated(kind, source, target, coldTaken, holder: null, coldHolder: null);

    /// <param name="holder">Whose ailment <paramref name="source"/> is (<see cref="Effect.Holder"/>).</param>
    /// <param name="coldHolder">Whose <paramref name="coldTaken"/> is.</param>
    public void Proliferated(Kind kind, Effect? source, Func<uint, int> target, Effect? coldTaken, object? holder, object? coldHolder) =>
        Proliferated(kind, source, target, coldTaken, holder, coldHolder, double.NaN);

    public void Proliferated(Kind kind, Effect? source, Func<uint, int> target, Effect? coldTaken, object? holder, object? coldHolder,
        double now)
    {
        bool applies = source is not null && !Immune(kind, target);
        var previous = SpreadOf(kind);
        var copy = Copy(previous, applies ? source : null, holder);
        if (kind == Kind.Chill)
        {
            // A weaker Bonechill can have different coverage from the strongest chill.
            bool shared = ReferenceEquals(source, coldTaken);
            var oldCold = ReferenceEquals(previous, coldTakenSpread) ? null : coldTakenSpread;
            coldTakenSpread = Copy(oldCold, applies && !shared ? coldTaken : null, coldHolder);
            if (shared) coldTakenSpread = copy;
        }
        SetSpread(kind, copy);

        Effect? Copy(Effect? old, Effect? next, object? origin)
        {
            double from = next?.From ?? 0;
            if (double.IsFinite(now))
            {
                // Coverage starts on entry. Even at equal magnitude a held shock belongs
                // to the source and original deadline that qualified for the extension.
                from = Math.Max(from, now);
                if (old is not null)
                {
                    if (next is not null && old.Magnitude == next.Magnitude && old.FreezeDamageTakenPct == next.FreezeDamageTakenPct
                        && (old.MoreTaken, old.ColdTaken, old.LessDealt) == (next.MoreTaken, next.ColdTaken, next.LessDealt)
                        && (kind != Kind.Shock || old.CreditedSource == next.CreditedSource && old.Until == next.Until)
                        && !Expired(old, now))
                        from = old.From;
                    else
                        ArchiveEffect(old, now);
                }
            }
            return next is null ? null : next with { From = from, Spread = ProliferatedCopiesSpread ? next.Spread : 0,
                OnKill = false, ShockStackLimit = 0, Holder = origin };
        }
    }

    internal static double ChillBaseSeconds => !Quantities.HasOverrides ? 2 : Math.Max(0, Quantities.Constant("chill_duration_seconds", 2));
    internal static double ShockBaseSeconds => !Quantities.HasOverrides ? 2 : Math.Max(0, Quantities.Constant("shock_duration_seconds", 2));

    static readonly string[] ChillShockEffectInputs = ["damage", "threshold", "modifiers", "cap", "minimum"];
    static readonly string[] FreezeDurationInputs = ["damage", "as_though", "multiplier", "threshold"];

    /// <summary>When positive, chill effect and freeze duration read the hit's ailment threshold times this; the
    /// threshold itself where the product is not finite and above 0.</summary>
    public double ColdThresholdScale { get; set; }

    double ColdThreshold(double threshold)
    {
        double scaled = threshold * ColdThresholdScale;
        return ColdThresholdScale > 0 && double.IsFinite(scaled) && scaled > 0 ? scaled : threshold;
    }

    /// <summary>Chill and shock effect: floor(50 × (damage / threshold)^0.4 × effect modifiers), up to the cap, and none
    /// below 5% (the modifiers count before both limits). A <paramref name="minimum"/> ("Shocks from your Hits always
    /// increase Damage taken by at least X%") raises the base before the modifiers (wiki Shock), so a hit that deals the
    /// ailment's damage gets at least it.</summary>
    public static int Effectiveness(double damage, double threshold, double modifiers, int cap, int minimum = 0)
    {
        if (damage <= 0 || threshold <= 0) return 0;
        int effect = (int)Math.Min(cap, Math.Floor(Math.Max(50 * Math.Pow(damage / threshold, .4), minimum) * modifiers));
        int code = effect >= 5 ? effect : 0;
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(Quantities.OfDouble("chill_shock_effect", code, ChillShockEffectInputs,
                [damage, threshold, modifiers, cap, minimum]), 0, Math.Max(0, cap));
    }

    // Cache only the ids. Server-only names acquire an id on first use, so avoid
    // registering every possible damage/ailment pair when a monster is created.
    sealed class AilmentStats(string name)
    {
        static Lazy<uint> Key(string id) => new(() => Stat.Of(id));

        public readonly string Name = name;
        public readonly Lazy<uint> Effect = Key($"virtual_{name}_effect_+%");
        public readonly Lazy<uint> Duration = Key($"virtual_{name}_duration_+%");
        public readonly Lazy<uint> SelfDuration = Key($"base_self_{name}_duration_-%");
        public readonly Lazy<uint> Critical = Key($"all_damage_from_critical_strikes_can_{name}");
        public readonly (Lazy<uint> Can, Lazy<uint> Cannot)[] Damage = Enum.GetValues<DamageType>().Select(type =>
        {
            string element = type.ToString().ToLowerInvariant();
            return (Key($"{element}_damage_can_{name}"), Key($"{element}_damage_cannot_{name}"));
        }).ToArray();
    }

    static readonly AilmentStats[] Stats = [new("chill"), new("freeze"), new("shock")];

    static bool Immune(Kind kind, Func<uint, int> get) =>
        PlayerElementalAilments.Immune(kind switch
        {
            Kind.Chill => PlayerElementalAilments.Kind.Chill,
            Kind.Freeze => PlayerElementalAilments.Kind.Freeze,
            _ => PlayerElementalAilments.Kind.Shock,
        }, get);

    /// <summary>
    /// One hit's ailments from the damage the monster took per type (<paramref name="damage"/>, critical multiplier
    /// included) against its ailment threshold. Chill: every hit with chilling damage, 2 s. Freeze: a critical strike or
    /// chance_to_freeze_% with freezing damage, 0.06 s per 1% of the threshold up to 3 s, then duration modifiers,
    /// discarded under 0.3 s. Shock: a critical strike, chance_to_shock_% or always_shock ("Hits always Shock") with
    /// shocking damage, 2 s. Which types chill, freeze or shock is <see cref="Inflicting"/>; the effect reads their total
    /// (wiki Shock). <paramref name="attacker"/> gives the player's and the skill's
    /// summed stats, <paramref name="target"/> the monster's own; the attacker's prohibitions (<see cref="CannotInflict"/>) stop
    /// each ailment. The damage the chill, freeze and shock read takes the attacker's as-though multipliers (Overcharge).
    /// The effects added are returned. A chill carries the
    /// attacker's Glacial Wave stats, and each its proliferation radius grown by the hit's area modifier <paramref name="area"/>.
    /// </summary>
    public List<Effect> Inflict(DamagePacket damage, bool critical, double threshold, double now,
        Func<uint, int> attacker, Func<uint, int> target, Random random, double area = 1) =>
        Inflict(damage, critical, threshold, now, attacker, target, random, area, coldTakenFromChill: false, freezeDamageMultiplier: 1);

    public List<Effect> Inflict(DamagePacket damage, bool critical, double threshold, double now,
        Func<uint, int> attacker, Func<uint, int> target, Random random, double area,
        bool coldTakenFromChill = false, double freezeDamageMultiplier = 1) =>
        Inflict(damage, critical, threshold, now, attacker, target, random, area, coldTakenFromChill,
            freezeDamageMultiplier, default);

    public List<Effect> Inflict(DamagePacket damage, bool critical, double threshold, double now,
        Func<uint, int> attacker, Func<uint, int> target, Random random, double area,
        bool coldTakenFromChill, double freezeDamageMultiplier, HitRules rules) =>
        Inflict(damage, critical, threshold, now, attacker, target, random, area, coldTakenFromChill,
            freezeDamageMultiplier, rules, null);

    public List<Effect> Inflict(DamagePacket damage, bool critical, double threshold, double now,
        Func<uint, int> attacker, Func<uint, int> target, Random random, double area,
        bool coldTakenFromChill, double freezeDamageMultiplier, HitRules rules, DamagePacket? maceChillDamage)
    {
        var added = new List<Effect>();
        InflictInto(added, damage, critical, threshold, now, attacker, target, random, area,
            coldTakenFromChill, freezeDamageMultiplier, rules, maceChillDamage);
        return added;
    }

    /// <summary>True when every attacker stat the elemental ailment calculation reads is at its baseline (no
    /// modifiers, all-damage-can, prohibitions, as-though, caps, tinctures or duration changes). The per-hit path can
    /// then apply the common default rules without walking stats, while producing the same effects and random draws.
    /// Checked once per sweep.</summary>
    public static bool PlainHitPossible(Func<uint, int> attacker)
    {
        if (Quantities.HasOverrides) return false;
        if (attacker(Stat.NeverAnyAilment) != 0 || attacker(Stat.KeystoneElementalOverload) != 0
            || attacker(Stat.KeystoneAilmentCrit) != 0
            || attacker(Stat.SupportChillsAlsoGrantColdDamageTakenPlusPctEqualToSlowAmount) != 0
            || attacker(Stat.InflictEquivalentChillOnInflictingShockWithHits) != 0
            || attacker(Stat.InflictEquivalentShockOnInflictingChillWithHits) != 0
            || attacker(Stat.EnemiesChilledByHitsDealDamageLessenedByChillEffect) != 0
            || attacker(Stat.EnemiesChilledByHitsTakeDamageIncreasedByChillEffect) != 0
            || attacker(Stat.CriticalStrikesDoNotAlwaysApplyNonDamagingAilments) != 0
            || attacker(Stat.CannotFreezeShockIgniteOnCritical) != 0
            || attacker(Stat.CriticalStrikesDoNotAlwaysFreeze) != 0
            || attacker(Stat.ElementalDamageCanShock) != 0
            || attacker(Stat.AdditionalChanceToFreezeChilledEnemiesPct) != 0
            || attacker(Stat.FreezeChilledEnemiesAsThoughDealtDamagePlusPct) != 0
            || attacker(Stat.ChanceToShockChilledEnemiesPct) != 0
            || attacker(Stat.AlwaysShock) != 0 || attacker(Stat.AlwaysShockLowLifeEnemies) != 0
            || attacker(Stat.ShockMinimumDamageTakenIncreasePct) != 0
            || attacker(Stat.ShockMaximumMagnitudePlus) != 0
            || attacker(Stat.UniqueVoltaxicRiftShockMaximumMagnitudeOverride) != 0
            || attacker(Stat.ElementalistChillMaximumMagnitudeOverride) != 0
            || attacker(Stat.ChillMinimumSlowPct) != 0 || attacker(Stat.ChillMinimumSlowPctFromMastery) != 0
            || attacker(Stat.ChillMinimumSlowPctFromSkill) != 0
            || attacker(Stat.ActiveSkillFreezeDurationPlusPctFinal) != 0
            || attacker(Stat.ActiveSkillShockDurationPlusPctFinal) != 0
            || attacker(Stat.ActiveSkillChillDurationPlusPctFinal) != 0
            || attacker(Stat.ActiveSkillAilmentDurationPlusPctFinal) != 0
            || attacker(Stat.ActiveSkillNonDamagingAilmentEffectPlusPctFinal) != 0
            || attacker(Stat.ActiveSkillChillEffectPlusPctFinal) != 0
            || attacker(Stat.ActiveSkillShockEffectPlusPctFinal) != 0
            || attacker(Stat.VirtualNonDamagingAilmentEffectPlusPctFinal) != 0
            || (attacker(Stat.NonDamagingAilmentEffectPlusPctFinalPerAfflictionCharge) != 0
                && attacker(Stat.CurrentAfflictionCharges) != 0)
            || attacker(Stat.NonDamagingAilmentEffectPlusPctWithCriticalStrikes) != 0
            || attacker(Stat.ShockEffectAgainstCursedEnemiesPlusPct) != 0
            || attacker(Stat.LightningAilmentEffectPlusPctAgainstChilledEnemies) != 0
            || attacker(Stat.ColdAilmentEffectPlusPctAgainstShockedEnemies) != 0
            || attacker(Stat.ChanceToIgniteFreezeShockAndPoisonPlusPctVsCursedEnemies) != 0
            || attacker(Stat.FreezeDurationAgainstCursedEnemiesPlusPct) != 0
            || attacker(Stat.TinctureApplied) != 0
            || attacker(Stat.BaseAllAilmentDurationPlusPctIfYouHaveNotAppliedThatAilmentRecently) != 0
            || attacker(Stat.FreezeMinimumDurationXMs) != 0
            || attacker(Stat.KeystoneColdPurist) != 0
            || attacker(Stat.UniqueColdDamageIgnites) != 0 || attacker(Stat.UniqueLightningDamageFreezes) != 0
            || attacker(Stat.UniqueFireDamageShocks) != 0
            || attacker(Stat.SpellChanceToShockFrozenEnemiesPct) != 0
            || attacker(Stat.LocalHitsAlwaysInflictElementalAilments) != 0
            || attacker(Stat.EnemiesShockedByYouHavePhysicalDamagePctConvertedToLightning) != 0
            || attacker(Stat.EnemiesYouShockCastSpeedPlusPct) != 0
            || attacker(Stat.EnemiesYouShockMovementSpeedPlusPct) != 0)
            return false;
        if (AllDamageCan("chill", attacker) || AllDamageCan("freeze", attacker) || AllDamageCan("shock", attacker))
            return false;
        for (int k = 0; k < Stats.Length; k++)
        {
            var stats = Stats[k];
            if (attacker(stats.Effect.Value) != 0 || attacker(stats.Duration.Value) != 0
                || attacker(stats.Critical.Value) != 0) return false;
            for (int t = 0; t < stats.Damage.Length; t++)
                if (attacker(stats.Damage[t].Can.Value) != 0 || attacker(stats.Damage[t].Cannot.Value) != 0)
                    return false;
        }
        foreach (var names in AsThoughStats.Values)
            for (int i = 0; i < names.Length; i++)
                if (attacker(names[i]) != 0) return false;
        if (CannotInflict("chill", attacker) || CannotInflict("freeze", attacker) || CannotInflict("shock", attacker))
            return false;
        return true;
    }

    static double EffectModifierPlain(Kind kind, MonsterModEffects target)
    {
        long targetSelf = kind == Kind.Chill
            ? (long)target.ChillEffectOnSelf + target.ColdAilmentEffectOnSelf
            : (long)target.ShockedEffectOnSelf + target.LightningAilmentEffectOnSelf;
        targetSelf += target.NonDamagingAilmentEffectOnSelf;
        return Math.Max(0, 1 + targetSelf / 100.0);
    }

    static int DurationReductionPlain(MonsterModEffects target, int selfSpecific)
    {
        return ActorScale.Saturate((long)selfSpecific + target.SelfElementalStatusDurationMinus
            - target.BaseAllAilmentDurationOnSelfPlus);
    }

    Effect? ApplyPlain(Effect effect, MonsterModEffects target, HitRules rules, bool scaleDuration = true,
        bool? wasChilled = null, uint sourceOverride = 0, bool ownAilment = true)
    {
        if (effect.Magnitude <= 0) { return null; }
        if (Grace) return null;
        var (kind, now) = (effect.Kind, effect.From);
        if (Prevented(kind, now)) return null;
        double seconds = effect.Until - now;
        int buildup = kind == Kind.Freeze && now < freezeBuildupUntil ? freezeBuildupStacks : 0;
        if (scaleDuration && !effect.FixedGroundExpiry && !double.IsPositiveInfinity(seconds))
        {
            double baseSec = seconds;
            int selfMinus = kind switch
            {
                Kind.Chill => DurationReductionPlain(target, target.BaseSelfChillDurationMinus),
                Kind.Freeze => DurationReductionPlain(target, target.BaseSelfFreezeDurationMinus),
                _ => DurationReductionPlain(target, target.BaseSelfShockDurationMinus),
            };
            seconds = baseSec * Math.Max(0, 1 + (-selfMinus + (double)freezeBuildupDurationIncrease * buildup) / 100);
        }
        if (kind switch { Kind.Chill => target.ImmuneChill, Kind.Freeze => target.ImmuneFreeze, _ => target.ImmuneShock })
            return null;
        double magnitude = effect.Magnitude;
        int freezeDamageTakenPct = effect.FreezeDamageTakenPct;
        double thawChillMagnitude = effect.ThawChillMagnitude, thawChillSeconds = effect.ThawChillSeconds;
        int shockStackLimit = effect.ShockStackLimit;
        int physicalToLightning = effect.PhysicalToLightning;
        int castSpeedPct = effect.CastSpeedPct, movementSpeedPct = effect.MovementSpeedPct;
        if (kind == Kind.Freeze)
        {
            bool canBuildUp = rules.Freeze.BuildupDurationIncrease > 0 && rules.Freeze.BuildupSeconds > 0;
            if (Math.Abs(seconds - .3) <= 1e-9) seconds = .3;
            if (!rules.Freeze.BypassHitDurationThreshold && (seconds < .3 || canBuildUp && seconds <= .3))
            {
                if (canBuildUp && seconds >= .001)
                {
                    freezeBuildupStacks = buildup < int.MaxValue ? buildup + 1 : buildup;
                    freezeBuildupUntil = now + rules.Freeze.BuildupSeconds;
                    freezeBuildupDurationIncrease = rules.Freeze.BuildupDurationIncrease;
                    if (Volatile.Read(ref anyAdded) == 0) Interlocked.Exchange(ref anyAdded, 1);
                }
                return null;
            }
            (freezeBuildupStacks, freezeBuildupUntil) = (0, 0);
            freezeDamageTakenPct = rules.Freeze.DamageTakenPct;
            if (rules.Freeze.ThawChillMagnitude > 0 && !target.ImmuneChill)
            {
                int chillSelf = DurationReductionPlain(target, target.BaseSelfChillDurationMinus);
                double thawSec = ChillBaseSeconds * Math.Max(0, 1 + (0 - (double)chillSelf) / 100);
                double effMod = EffectModifierPlain(Kind.Chill, target);
                double code = Math.Min(30, Math.Floor(rules.Freeze.ThawChillMagnitude * effMod));
                thawChillMagnitude = code;
                thawChillSeconds = thawSec;
            }
        }
        if (seconds <= 0) return null;
        if (kind == Kind.Shock)
        {
            magnitude = rules.Shock.ClampMagnitude(effect.Magnitude);
            shockStackLimit = rules.Shock.StackLimit;
            physicalToLightning = 0;
            castSpeedPct = 0;
            movementSpeedPct = 0;
        }
        double until = effect.FixedGroundExpiry ? effect.Until : now + seconds / expiryRate;
        uint source = effect.Source != 0 ? effect.Source : sourceOverride != 0 ? sourceOverride : Program.ActingPlayer.Value?.Id ?? 0;
        ExpireEffects(now);
        bool startsChill = kind == Kind.Chill ? !(wasChilled ?? Magnitude(Kind.Chill, now) > 0) : effect.StartsChill;
        effect.SetComputed(magnitude, until, seconds, source, freezeDamageTakenPct,
            thawChillMagnitude, thawChillSeconds, shockStackLimit, physicalToLightning,
            castSpeedPct, movementSpeedPct, startsChill);
        effect.OwnAilment = ownAilment;
        AddEffect(effect, now);
        int preventionMs = kind switch
        {
            Kind.Chill => target.ChillPreventionMsValue,
            Kind.Freeze => target.FreezePreventionMsValue,
            _ => target.ShockPreventionMsValue,
        };
        if (preventionMs > 0) (preventionUntil ??= [])[kind] = now + preventionMs / 1000d;
        if (Volatile.Read(ref anyAdded) == 0) Interlocked.Exchange(ref anyAdded, 1);
        if (effect.Spread > 0) if (Volatile.Read(ref spreadsAdded) == 0) Interlocked.Exchange(ref spreadsAdded, 1);
        return effect;
    }

    /// <summary>Applies one hit's elemental ailments using the precomputed default attacker rules (see
    /// <see cref="PlainHitPossible"/>). The order of applicability checks, effect creation and random draws is the
    /// same as <see cref="InflictInto"/>.</summary>
    public void InflictPlain(List<Effect> added, DamagePacket damage, bool critical, double threshold, double now,
        Random random, double freezeDamageMultiplier, HitRules rules, MonsterModEffects target,
        bool coldTakenFromChill, int chillSpread, int freezeSpread, int shockSpread,
        int freezeChanceBase, int shockChanceBase) =>
        InflictPlain(added, damage, critical, threshold, now, random, freezeDamageMultiplier, rules, target,
            coldTakenFromChill, chillSpread, freezeSpread, shockSpread, freezeChanceBase, shockChanceBase, 0, true);

    public void InflictPlain(List<Effect> added, DamagePacket damage, bool critical, double threshold, double now,
        Random random, double freezeDamageMultiplier, HitRules rules, MonsterModEffects target,
        bool coldTakenFromChill, int chillSpread, int freezeSpread, int shockSpread,
        int freezeChanceBase, int shockChanceBase, uint sourceOverride) =>
        InflictPlain(added, damage, critical, threshold, now, random, freezeDamageMultiplier, rules, target,
            coldTakenFromChill, chillSpread, freezeSpread, shockSpread, freezeChanceBase, shockChanceBase,
            sourceOverride, true);

    public void InflictPlain(List<Effect> added, DamagePacket damage, bool critical, double threshold, double now,
        Random random, double freezeDamageMultiplier, HitRules rules, MonsterModEffects target,
        bool coldTakenFromChill, int chillSpread, int freezeSpread, int shockSpread,
        int freezeChanceBase, int shockChanceBase, uint sourceOverride, bool ownAilment)
    {
        if (threshold <= 0) { return; }
        int critAvoid = critical ? Math.Max(0, target.AvoidAilmentsFromCritPct) : 0;
        bool wasChilled = Magnitude(Kind.Chill, now) > 0;
        double freezing = damage[DamageType.Cold].Min;
        double shocking = damage[DamageType.Lightning].Min;
        bool guaranteedByCritical = critical && target.CritAlwaysAppliesAilments;
        if (!RandomRolls.Chance(ActorScale.Saturate((long)critAvoid + target.BaseAvoidChillValue
                + target.AvoidChillValue + target.AvoidAllElementalStatusValue), 100, random))
        {
            double chilling = damage[DamageType.Cold].Min;
            int magnitude = Effectiveness(chilling, ColdThreshold(threshold),
                EffectModifierPlain(Kind.Chill, target), 30, 0);
            if (magnitude > 0)
            {
                double seconds = ChillBaseSeconds;
                var chilled = ApplyPlain(new(Kind.Chill, now, now + seconds, magnitude)
                {
                    ColdTaken = coldTakenFromChill,
                    Spread = chillSpread,
                }, target, rules, wasChilled: wasChilled, sourceOverride: sourceOverride, ownAilment: ownAilment);
                if (chilled is not null) added.Add(chilled);
            }
        }
        int freezeChance = (int)Math.Clamp((long)freezeChanceBase + target.ChanceToBeFrozenValue, int.MinValue, int.MaxValue);
        if (freezing > 0 && (guaranteedByCritical || RandomRolls.Chance(freezeChance, 100, random)))
        {
            double duration = Math.Min(3, 6 * freezing * freezeDamageMultiplier / ColdThreshold(threshold));
            var freeze = new Effect(Kind.Freeze, now, now + duration, 100) { Spread = freezeSpread };
            if (freeze.Magnitude > 0)
            {
                int avoidance = ActorScale.Saturate((long)critAvoid + target.BaseAvoidFreezeValue
                    + target.AvoidFreezeValue + target.AvoidAllElementalStatusValue);
                if (!RandomRolls.Chance(avoidance, 100, random)
                    && ApplyPlain(freeze, target, rules, sourceOverride: sourceOverride,
                        ownAilment: ownAilment) is { } frozen)
                    added.Add(frozen);
            }
        }
        int shockChance = (int)Math.Clamp((long)shockChanceBase + target.ChanceToBeShockedValue, int.MinValue, int.MaxValue);
        if (shocking > 0 && (guaranteedByCritical || RandomRolls.Chance(shockChance, 100, random)))
        {
            int magnitude = Effectiveness(shocking, threshold,
                EffectModifierPlain(Kind.Shock, target), rules.Shock.MagnitudeLimit > 0 ? int.MaxValue : 50, 0);
            var shock = new Effect(Kind.Shock, now, now + ShockBaseSeconds, magnitude) { Spread = shockSpread };
            if (shock.Magnitude > 0)
            {
                int avoidance = ActorScale.Saturate((long)critAvoid + target.BaseAvoidShockValue
                    + target.AvoidShockValue + target.AvoidAllElementalStatusValue
                    + (wasChilled ? target.AvoidShockWhileChilledValue : 0));
                if (!RandomRolls.Chance(avoidance, 100, random)
                    && ApplyPlain(shock, target, rules, sourceOverride: sourceOverride,
                        ownAilment: ownAilment) is { } shocked)
                    added.Add(shocked);
            }
        }
    }

    /// <summary><see cref="Inflict(DamagePacket, bool, double, double, Func{uint, int}, Func{uint, int}, Random, double, bool, double, HitRules, DamagePacket?)"/>
    /// appending to <paramref name="added"/> so a sweep can reuse its buffer.</summary>
    public void InflictInto(List<Effect> added, DamagePacket damage, bool critical, double threshold, double now,
        Func<uint, int> attacker, Func<uint, int> target, Random random, double area,
        bool coldTakenFromChill, double freezeDamageMultiplier, HitRules rules, DamagePacket? maceChillDamage,
        int? chillSpread = null, int? freezeSpread = null, int? shockSpread = null) =>
        InflictInto(added, damage, critical, threshold, now, attacker, target, random, area, coldTakenFromChill,
            freezeDamageMultiplier, rules, maceChillDamage, chillSpread, freezeSpread, shockSpread, true);

    public void InflictInto(List<Effect> added, DamagePacket damage, bool critical, double threshold, double now,
        Func<uint, int> attacker, Func<uint, int> target, Random random, double area,
        bool coldTakenFromChill, double freezeDamageMultiplier, HitRules rules, DamagePacket? maceChillDamage,
        int? chillSpread, int? freezeSpread, int? shockSpread, bool ownAilment)
    {
        if (threshold <= 0 || attacker(Stat.NeverAnyAilment) != 0) { return; }
        // Elemental Overload: ailments never count as being from critical strikes. Perfect Agony: non-critical strikes
        // cannot inflict ailments, damaging or not; with Elemental Overload every hit counts as non-critical, so the two
        // together stop hits inflicting any ailment (poewiki /wiki/Perfect_Agony).
        if (attacker(Stat.KeystoneElementalOverload) != 0) critical = false;
        if (attacker(Stat.KeystoneAilmentCrit) != 0 && !critical) return;
        bool chillIncreasesColdTaken = coldTakenFromChill || attacker(Stat.SupportChillsAlsoGrantColdDamageTakenPlusPctEqualToSlowAmount) != 0;
        ShockChill? chillOnShock = attacker(Stat.InflictEquivalentChillOnInflictingShockWithHits) != 0
            && !CannotInflict("chill", attacker)
            ? new(ChillCap(attacker), chillIncreasesColdTaken, attacker(Stat.EnemiesChilledByHitsDealDamageLessenedByChillEffect) != 0)
            : null;
        int critAvoid = critical ? Math.Max(0, target(Stat.AvoidAilmentsPctFromCrit)) : 0;
        // Condition both the attacker and recipient on the chill that existed before this hit.
        bool wasChilled = Magnitude(Kind.Chill, now) > 0;
        void Add(Effect effect)
        {
            if (effect.Kind == Kind.Shock) effect.SetChillOnShock(chillOnShock);
            int avoidance = effect.Kind switch
            {
                Kind.Chill => ActorScale.Saturate((long)critAvoid + target(Stat.BaseAvoidChillPct) + target(Stat.AvoidChillPct) + target(Stat.AvoidAllElementalStatusPct)),
                Kind.Freeze => ActorScale.Saturate((long)critAvoid + target(Stat.BaseAvoidFreezePct) + target(Stat.AvoidFreezePct) + target(Stat.AvoidAllElementalStatusPct)),
                Kind.Shock => ActorScale.Saturate((long)critAvoid + target(Stat.BaseAvoidShockPct) + target(Stat.AvoidShockPct)
                    + target(Stat.AvoidAllElementalStatusPct) + (wasChilled ? target(Stat.AvoidShockPctWhileChilled) : 0)),
                _ => 0,
            };
            if (effect.Magnitude <= 0 || RandomRolls.Chance(avoidance, 100, random)) return;
            if (Apply(effect, attacker, target, rules, ownAilment: ownAilment) is { } e) added.Add(e);
        }
        bool guaranteedByCritical = critical && attacker(Stat.CriticalStrikesDoNotAlwaysApplyNonDamagingAilments) == 0
            && attacker(Stat.CannotFreezeShockIgniteOnCritical) == 0
            && target(Stat.CriticalStrikesOnYouDoNotAlwaysInflictElementalAilments) == 0;
        double freezing = Inflicting(Kind.Freeze, DamageType.Cold, damage, attacker, critical);
        double shocking = Inflicting(Kind.Shock, DamageType.Lightning, damage, attacker, critical);
        // The chill of the hit itself is not rolled in Add, so its avoidance rolls here, before the chill is applied.
        if (!RandomRolls.Chance(ActorScale.Saturate((long)critAvoid + target(Stat.BaseAvoidChillPct) + target(Stat.AvoidChillPct)
                + target(Stat.AvoidAllElementalStatusPct)), 100, random)
            && ChillFromHit(damage, critical, threshold, now, attacker, target, area, chillIncreasesColdTaken,
                includeAllDamage: false, source: 0, maceChillDamage, chillSpread, ownAilment) is { } chilled)
            added.Add(chilled);
        // The chance rolls first, so a prohibition leaves the random sequence of the hits after it unchanged.
        int freezeChance = (int)Math.Clamp((long)attacker(Stat.ChanceToFreezePct)
            + (wasChilled ? attacker(Stat.AdditionalChanceToFreezeChilledEnemiesPct) : 0)
            + target(Stat.ChanceToBeFrozenPct), int.MinValue, int.MaxValue);
        if (freezing > 0 && (guaranteedByCritical && attacker(Stat.CriticalStrikesDoNotAlwaysFreeze) == 0
                || RandomRolls.Chance(freezeChance, 100, random))
            && !CannotInflict("freeze", attacker))
        {
            if (wasChilled)
                freezeDamageMultiplier *= Math.Max(0, 1 + attacker(Stat.FreezeChilledEnemiesAsThoughDealtDamagePlusPct) / 100d);
            double asThough = AsThough(Kind.Freeze, attacker);
            double coldThreshold = ColdThreshold(threshold);
            double duration = Math.Min(3, 6 * freezing * asThough * freezeDamageMultiplier / coldThreshold);
            if (Quantities.HasOverrides)
                duration = Quantities.OfDouble("freeze_duration_seconds", duration, FreezeDurationInputs,
                    [freezing, asThough, freezeDamageMultiplier, coldThreshold]);
            duration *= SkillFactor(attacker, Stat.ActiveSkillFreezeDurationPlusPctFinal)
                * SkillFactor(attacker, Stat.ActiveSkillAilmentDurationPlusPctFinal);
            Add(new(Kind.Freeze, now, now + duration, 100)
                { Spread = freezeSpread ?? SpreadRadius(Kind.Freeze, attacker, area) });
        }
        int shockChance = (int)Math.Clamp((long)attacker(Stat.ChanceToShockPct) + target(Stat.ChanceToBeShockedPct)
            + (wasChilled ? attacker(Stat.ChanceToShockChilledEnemiesPct) : 0),
            int.MinValue, int.MaxValue);
        if (shocking > 0 && (guaranteedByCritical || attacker(Stat.AlwaysShock) != 0
                || RandomRolls.Chance(shockChance, 100, random))
            && !CannotInflict("shock", attacker))
            Add(new(Kind.Shock, now, now + ShockBaseSeconds * SkillFactor(attacker, Stat.ActiveSkillShockDurationPlusPctFinal)
                * SkillFactor(attacker, Stat.ActiveSkillAilmentDurationPlusPctFinal),
                Effectiveness(shocking * AsThough(Kind.Shock, attacker), threshold,
                HitEffectModifier(Kind.Shock, attacker, target), rules.Shock.MagnitudeLimit > 0 ? int.MaxValue : ShockCap(attacker),
                attacker(Stat.ShockMinimumDamageTakenIncreasePct)))
                { Spread = shockSpread ?? SpreadRadius(Kind.Shock, attacker, area) });
        // Coursing Current: "inflict the equivalent Shock on inflicting Chill with Hits" and the reverse; the same
        // magnitude (clamped to each ailment's cap), on the same hit. Take both inputs before adding either derived ailment.
        var naturalShock = added.LastOrDefault(e => e.Kind == Kind.Shock);
        if (added.LastOrDefault(e => e.Kind == Kind.Chill) is { } chill
            && attacker(Stat.InflictEquivalentShockOnInflictingChillWithHits) != 0
            && !CannotInflict("shock", attacker))
        {
            double shockSeconds = ShockBaseSeconds * SkillFactor(attacker, Stat.ActiveSkillShockDurationPlusPctFinal)
                * SkillFactor(attacker, Stat.ActiveSkillAilmentDurationPlusPctFinal);
            int shockCap = rules.Shock.MagnitudeLimit > 0 ? rules.Shock.MagnitudeLimit : ShockCap(attacker);
            Add(new(Kind.Shock, now, now + shockSeconds, Math.Min(chill.Magnitude, shockCap))
                { Spread = shockSpread ?? SpreadRadius(Kind.Shock, attacker, area) });
        }
        if (naturalShock is { } shock && chillOnShock is { } derivedChill)
        {
            double chillSeconds = ChillBaseSeconds * SkillFactor(attacker, Stat.ActiveSkillChillDurationPlusPctFinal)
                * SkillFactor(attacker, Stat.ActiveSkillAilmentDurationPlusPctFinal);
            Add(new(Kind.Chill, now, now + chillSeconds, Math.Min(shock.Magnitude, derivedChill.Limit))
            {
                MoreTaken = attacker(Stat.EnemiesChilledByHitsTakeDamageIncreasedByChillEffect) != 0,
                ColdTaken = derivedChill.ColdTaken,
                LessDealt = derivedChill.LessDealt,
                Spread = chillSpread ?? SpreadRadius(Kind.Chill, attacker, area),
            });
        }
    }

    public Effect? ChillFromHit(DamagePacket damage, bool critical, double threshold, double now,
        Func<uint, int> attacker, Func<uint, int> target, double area, bool coldTakenFromChill,
        bool includeAllDamage = false, uint source = 0) =>
        ChillFromHit(damage, critical, threshold, now, attacker, target, area, coldTakenFromChill, includeAllDamage, source, null, null);

    public Effect? ChillFromHit(DamagePacket damage, bool critical, double threshold, double now,
        Func<uint, int> attacker, Func<uint, int> target, double area, bool coldTakenFromChill,
        bool includeAllDamage, uint source, DamagePacket? maceChillDamage, int? spreadRadius) =>
        ChillFromHit(damage, critical, threshold, now, attacker, target, area, coldTakenFromChill, includeAllDamage,
            source, maceChillDamage, spreadRadius, true);

    Effect? ChillFromHit(DamagePacket damage, bool critical, double threshold, double now,
        Func<uint, int> attacker, Func<uint, int> target, double area, bool coldTakenFromChill,
        bool includeAllDamage, uint source, DamagePacket? maceChillDamage, int? spreadRadius, bool ownAilment)
    {
        if (threshold <= 0 || attacker(Stat.NeverAnyAilment) != 0 || CannotInflict("chill", attacker)) { return null; }
        if (attacker(Stat.KeystoneElementalOverload) != 0) critical = false;
        if (attacker(Stat.KeystoneAilmentCrit) != 0 && !critical) { return null; }
        double chilling = Inflicting(Kind.Chill, DamageType.Cold, damage, attacker, critical, maceChillDamage);
        if (includeAllDamage)
        {
            double combined = InflictingAllDamageCanChill(damage, attacker, critical);
            if (combined <= chilling) return null; // The normal hit already evaluated the same cold share.
            chilling = combined;
        }
        int minimum = Math.Max(attacker(Stat.ChillMinimumSlowPct), attacker(Stat.ChillMinimumSlowPctFromSkill));
        int magnitude = Effectiveness(chilling * AsThough(Kind.Chill, attacker), ColdThreshold(threshold),
            HitEffectModifier(Kind.Chill, attacker, target), ChillCap(attacker), minimum);
        if (magnitude <= 0) { return null; }
        double seconds = ChillBaseSeconds * SkillFactor(attacker, Stat.ActiveSkillChillDurationPlusPctFinal)
            * SkillFactor(attacker, Stat.ActiveSkillAilmentDurationPlusPctFinal);
        var result = Apply(new(Kind.Chill, now, now + seconds, magnitude)
        {
            MoreTaken = attacker(Stat.EnemiesChilledByHitsTakeDamageIncreasedByChillEffect) != 0,
            ColdTaken = coldTakenFromChill,
            LessDealt = attacker(Stat.EnemiesChilledByHitsDealDamageLessenedByChillEffect) != 0,
            Spread = spreadRadius ?? SpreadRadius(Kind.Chill, attacker, area), Source = source,
        }, attacker, target, ownAilment: ownAilment);
        return result;
    }

    static double InflictingAllDamageCanChill(DamagePacket damage, Func<uint, int> attacker, bool critical) =>
        Inflicting(Kind.Chill, DamageType.Cold, damage,
            name => name == Stat.AllDamageCanChill ? 1 : attacker(name), critical);

    /// <summary>The damage that counts for an ailment: its own element's, and another type's with "All Damage with Hits can
    /// Shock" (all_damage_can_*), "Your Chaos Damage can Shock" (one type's, Stormy Seas' cold among them) or, for shock,
    /// "Your Elemental Damage can Shock". Each type counts once. "Your Cold Damage cannot Freeze" (Replica Tasalio's
    /// Sign) keeps a type out whatever lets it, as a cannot does. A critical strike also lets every type with "All Damage
    /// from Critical Strikes can Shock" (all_damage_from_critical_strikes_can_*: Stormblood during its effect).</summary>
    internal static double Inflicting(Kind kind, DamageType own, DamagePacket damage, Func<uint, int> attacker,
        bool critical = false, DamagePacket? additionalEligible = null)
    {
        var stats = Stats[(int)kind];
        string ailment = stats.Name;
        bool all = AllDamageCan(ailment, attacker);
        bool Counts(DamageType type, bool allowAllDamage = false)
        {
            var keys = stats.Damage[(int)type];
            bool reassigned = (type, ailment) is (DamageType.Cold, "freeze" or "chill") && attacker(Stat.UniqueColdDamageIgnites) != 0
                || (type, ailment) is (DamageType.Lightning, "shock") && attacker(Stat.UniqueLightningDamageFreezes) != 0;
            bool enabled = (type, ailment) is (DamageType.Fire, "shock") && attacker(Stat.UniqueFireDamageShocks) != 0
                || (type, ailment) is (DamageType.Lightning, "freeze") && attacker(Stat.UniqueLightningDamageFreezes) != 0;
            return !reassigned && attacker(keys.Cannot.Value) == 0 && (allowAllDamage || type == own || enabled
                || all || attacker(keys.Can.Value) != 0
                || critical && attacker(stats.Critical.Value) != 0
                || ailment == "shock" && DamageTypes.IsElemental(type) && attacker(Stat.ElementalDamageCanShock) != 0);
        }
        double total = 0;
        foreach (var type in DamageTypes.ConversionOrder)
        {
            var range = damage[type];
            if (range.IsZero) continue;
            if (Counts(type)) total += range.Min;
            else if (additionalEligible is not null && Counts(type, allowAllDamage: true))
                total += additionalEligible[type].Min;
        }
        return total;
    }

    /// <summary>"All Damage can Ignite/Freeze/Shock/Chill" (all_damage_can_*) for this ailment; Hexblast's and Hexblast of
    /// Contradiction's all_damage_can_ignite_freeze_shock counts for ignite, freeze and shock.</summary>
    public static bool AllDamageCan(string ailment, Func<uint, int> attacker) => ailment switch
    {
        "ignite" => attacker(Stat.AllDamageCanIgnite) != 0 || attacker(Stat.AllDamageCanIgniteFreezeShock) != 0,
        "freeze" => attacker(Stat.AllDamageCanFreeze) != 0 || attacker(Stat.AllDamageCanIgniteFreezeShock) != 0,
        "shock" => attacker(Stat.AllDamageCanShock) != 0 || attacker(Stat.AllDamageCanIgniteFreezeShock) != 0,
        "chill" => attacker(Stat.AllDamageCanChill) != 0,
        _ => attacker(Stat.Of($"all_damage_can_{ailment}")) != 0,
    };

    /// <summary>Whether the attacker's hits cannot inflict this elemental ailment ("ignite", "chill", "freeze" or
    /// "shock"): Elemental Focus's cannot_inflict_status_ailments ("Supported Skills cannot inflict Elemental Ailments"),
    /// never_ignite_chill_freeze_shock, and the per-ailment never_* stats; never_freeze_or_chill covers both cold
    /// ailments.</summary>
    public static bool CannotInflict(string ailment, Func<uint, int> attacker) =>
        attacker(Stat.NeverAnyAilment) != 0 || attacker(Stat.CannotInflictStatusAilments) != 0
        || attacker(Stat.NeverIgniteChillFreezeShock) != 0
        || attacker(ailment switch
        {
            "ignite" => Stat.NeverIgnite,
            "chill" => Stat.NeverChill,
            "freeze" => Stat.NeverFreeze,
            "shock" => Stat.NeverShock,
            _ => Stat.Of($"never_{ailment}"),
        }) != 0
        || ailment is "chill" or "freeze" && attacker(Stat.NeverFreezeOrChill) != 0
        || HandedProhibitions(ailment, attacker);

    // The (stat, ailment) prohibitions modules handed over, in the order they were handed over.
    static volatile (uint Stat, string Ailment)[] _prohibitions = [];
    static readonly object ProhibitionLock = new();

    static bool HandedProhibitions(string ailment, Func<uint, int> attacker)
    {
        foreach (var (stat, prohibited) in _prohibitions)
            if (prohibited == ailment && attacker(stat) != 0) return true;
        return false;
    }

    /// <summary>A hand-over for modules: an attacker with the stat of a pair cannot inflict that pair's ailment (the
    /// name <see cref="CannotInflict"/> is asked with). The framework names none; disposing the result (the module's
    /// lifetime) takes back the pairs it added.</summary>
    public static IDisposable HandOverInflictProhibitions(IReadOnlyCollection<(uint Stat, string Ailment)> pairs)
    {
        (uint, string)[] added;
        lock (ProhibitionLock)
        {
            added = [.. pairs.Distinct().Except(_prohibitions)];
            _prohibitions = [.. _prohibitions, .. added];
        }
        return new ProhibitionHandOver(added);
    }

    sealed class ProhibitionHandOver((uint, string)[] added) : IDisposable
    {
        int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            lock (ProhibitionLock) _prohibitions = [.. _prohibitions.Except(added)];
        }
    }

    /// <summary>Brine Bound (chance_to_freeze_enemies_for_1_second_when_hit_%): a freeze of a set base duration, through
    /// the same duration modifiers, threshold, minimum and immunity as a hit's, spreading by the player's area modifier
    /// <paramref name="area"/>.</summary>
    public Effect? Freeze(double seconds, double now, Func<uint, int> attacker, Func<uint, int> target, double area = 1) =>
        Freeze(seconds, now, attacker, target, area, default);

    public Effect? Freeze(double seconds, double now, Func<uint, int> attacker, Func<uint, int> target,
        double area, FreezeRules rules) =>
        Freeze(seconds, now, attacker, target, area, rules, true);

    public Effect? Freeze(double seconds, double now, Func<uint, int> attacker, Func<uint, int> target,
        double area, FreezeRules rules, bool ownAilment) =>
        Apply(new(Kind.Freeze, now, now + seconds, 100) { Spread = SpreadRadius(Kind.Freeze, attacker, area) },
            attacker, target, new(default, rules), ownAilment: ownAilment);

    /// <summary>Shatter: the monster left no corpse, so its ailments end with it (the next presentation takes their buffs
    /// off) and none spreads.</summary>
    public void Shatter()
    {
        effects?.Clear();
        ClearSpread();
        (freezeBuildupStacks, freezeBuildupUntil) = (0, 0);
        coldTakenSpread = null;
        Shattered = true;
    }

    /// <summary>A chill or shock that deals no damage ("Chill Attackers for 4 seconds on Block"), for <paramref name="seconds"/>
    /// through a hit's duration modifiers and immunity, from the <paramref name="stated"/> effect when its source gives one
    /// ("reducing their Action Speed by 30%"). It spreads by the player's area modifier <paramref name="area"/>.</summary>
    public Effect? WithoutDamage(Kind kind, double seconds, double now, Func<uint, int> attacker, Func<uint, int> target,
        double area = 1, int? stated = null) =>
        WithoutDamage(kind, seconds, now, attacker, target, area, stated, rules: default);

    public Effect? WithoutDamage(Kind kind, double seconds, double now, Func<uint, int> attacker, Func<uint, int> target,
        double area, int? stated, ShockRules rules) =>
        WithoutDamage(kind, seconds, now, attacker, target, area, stated, rules, attachment: null);

    public Effect? WithoutDamage(Kind kind, double seconds, double now, Func<uint, int> attacker, Func<uint, int> target,
        double area, int? stated, ShockRules rules, object? attachment) =>
        WithoutDamage(kind, seconds, now, attacker, target, area, stated, rules, attachment, true);

    public Effect? WithoutDamage(Kind kind, double seconds, double now, Func<uint, int> attacker,
        Func<uint, int> target, double area, int? stated, ShockRules rules, object? attachment, bool ownAilment) =>
        Apply(new(kind, now, now + seconds, BaseWithoutDamage(kind, attacker, target, stated, rules))
            {
                Attachment = attachment,
                Spread = SpreadRadius(kind, attacker, area),
                ColdTaken = kind == Kind.Chill && attacker(Stat.SupportChillsAlsoGrantColdDamageTakenPlusPctEqualToSlowAmount) != 0,
            }, attacker, target, new(rules, default), ownAilment: ownAilment);

    public void ApplyAura(Kind kind, ulong source, double seconds, double now, Func<uint, int> attacker, Func<uint, int> target,
        int? stated = null) => ApplyAura(kind, source, seconds, now, attacker, target, stated, coldTakenFromChill: false);

    public void ApplyAura(Kind kind, ulong source, double seconds, double now, Func<uint, int> attacker, Func<uint, int> target,
        int? stated, bool coldTakenFromChill) =>
        ApplyAuraEffect(kind, source, seconds, now, attacker, target, stated, coldTakenFromChill, 0);

    public void ApplyAura(Kind kind, ulong source, double seconds, double now, Func<uint, int> attacker, Func<uint, int> target,
        int? stated, bool coldTakenFromChill, ShockRules rules) =>
        ApplyAuraEffect(kind, source, seconds, now, attacker, target, stated, coldTakenFromChill, 0, rules);

    public Effect? ApplyAuraEffect(Kind kind, ulong source, double seconds, double now, Func<uint, int> attacker,
        Func<uint, int> target, int? stated, bool coldTakenFromChill, uint owner) =>
        ApplyAuraEffect(kind, source, seconds, now, attacker, target, stated, coldTakenFromChill, owner, default);

    bool Prevented(Kind kind, double now) =>
        preventionUntil is not null && now < preventionUntil.GetValueOrDefault(kind, double.NegativeInfinity);

    Effect? ApplyAuraEffect(Kind kind, ulong source, double seconds, double now, Func<uint, int> attacker,
        Func<uint, int> target, int? stated, bool coldTakenFromChill, uint owner, ShockRules rules)
    {
        var effect = Apply(new(kind, now, now + seconds, BaseWithoutDamage(kind, attacker, target, stated, rules))
            { AuraSource = source, Source = owner, ColdTaken = kind == Kind.Chill && coldTakenFromChill },
            attacker, target, new(rules, default));
        if (effect is null && (Grace || Immune(kind, target) || !Prevented(kind, now))) RemoveAura(kind, source, now);
        return effect;
    }

    /// <summary>Keep a permanent aura at its current magnitude while its source covers the target.</summary>
    public bool KeepPermanentAura(Kind kind, ulong source, double now, Func<uint, int> attacker, Func<uint, int> target) =>
        KeepPermanentAura(kind, source, now, attacker, target, stated: null, rules: default);

    public bool KeepPermanentAura(Kind kind, ulong source, double now, Func<uint, int> attacker, Func<uint, int> target,
        int? stated, ShockRules rules = default)
    {
        double magnitude = Grace || Immune(kind, target) ? 0 : BaseWithoutDamage(kind, attacker, target, stated, rules);
        if (effects is { } list)
            for (int i = 0; i < list.Count; i++)
            {
                var effect = list[i];
                if (effect.Kind != kind || effect.AuraSource != source) continue;
                if (magnitude > 0 && (Prevented(kind, now) || (effect.Magnitude == magnitude
                    && (kind != Kind.Shock || effect.PhysicalToLightning == attacker(Stat.EnemiesShockedByYouHavePhysicalDamagePctConvertedToLightning))
                    && double.IsPositiveInfinity(effect.Until)))) return true;
                RemoveAura(kind, source, now);
                break;
            }
        return magnitude > 0 && Apply(new(kind, now, double.PositiveInfinity, magnitude) { AuraSource = source },
            attacker, target, new(rules, default)) is not null;
    }

    /// <summary>The ground owns its expiry. Its ailment only applies while it still covers the target.</summary>
    public bool KeepGroundAura(Kind kind, ulong source, double until, double now, Func<uint, int> attacker,
        Func<uint, int> target, uint owner, ShockRules rules) =>
        KeepGroundAura(kind, source, until, now, attacker, target, owner, rules, stated: null);

    /// <summary>The ground owns its expiry with an optional explicit base magnitude (e.g. shocked_ground_base_magnitude_override).</summary>
    public bool KeepGroundAura(Kind kind, ulong source, double until, double now, Func<uint, int> attacker,
        Func<uint, int> target, uint owner, ShockRules rules, int? stated)
    {
        double magnitude = now >= until || Grace || Immune(kind, target) ? 0 : BaseWithoutDamage(kind, attacker, target, stated, rules);
        if (effects is { } list)
            for (int i = 0; i < list.Count; i++)
            {
                var effect = list[i];
                if (effect.Kind != kind || effect.AuraSource != source) continue;
                if (magnitude > 0 && (Prevented(kind, now) || (effect.Magnitude == magnitude
                    && (kind != Kind.Shock || effect.PhysicalToLightning == attacker(Stat.EnemiesShockedByYouHavePhysicalDamagePctConvertedToLightning))
                    && effect.Until == until))) return true;
                RemoveAura(kind, source, now);
                break;
            }
        return magnitude > 0 && Apply(new(kind, now, until, magnitude)
            { AuraSource = source, FixedGroundExpiry = true, Source = owner }, attacker, target, new(rules, default)) is not null;
    }

    public void RemoveAura(Kind kind, ulong source) => RemoveAura(kind, source, double.NaN);

    public void RemoveAura(Kind kind, ulong source, double now)
    {
        if (effects is not { } list) return;
        for (int i = list.Count - 1; i >= 0; i--)
            if (list[i].Kind == kind && list[i].AuraSource == source)
            {
                if (double.IsFinite(now)) ArchiveEffect(list[i], now);
                list.RemoveAt(i);
            }
    }

    public void RemoveAttachedChill(object? attachment)
    {
        if (attachment is null || effects is not { } list) return;
        for (int i = list.Count - 1; i >= 0; i--)
            if (list[i].Kind == Kind.Chill && ReferenceEquals(list[i].Attachment, attachment)) list.RemoveAt(i);
    }

    // Chill and shock without damage: 10% and 15% base unless the source states its own (wiki Chill and Shock), through
    // the effect modifiers, up to the cap.
    static double BaseWithoutDamage(Kind kind, Func<uint, int> attacker, Func<uint, int> target, int? stated = null,
        ShockRules shock = default)
    {
        int cap = kind == Kind.Chill ? ChillCap(attacker) : shock.MagnitudeLimit > 0 ? shock.MagnitudeLimit : ShockCap(attacker);
        int baseVal = stated ?? (kind == Kind.Chill ? 10 : 15);
        double effMod = EffectModifier(kind, attacker, target);
        double code = Math.Min(cap, Math.Floor(baseVal * effMod));
        return !Quantities.HasOverrides ? code : Quantities.OfDouble("ailment_without_damage_magnitude", code, WithoutDamageInputs, [cap, baseVal, effMod]);
    }

    /// <summary>A hit killed it while frozen and it shattered: its freeze is gone, but the kill was of a frozen enemy.</summary>
    public bool Shattered { get; private set; }

    /// <summary>Within the Tempest (enemy_shock_on_kill): the shock a killed monster's corpse gets, 15% base for 2 s
    /// through the shock effect and duration modifiers (wiki Within the Tempest; the 15% of shocks without damage, wiki
    /// Shock), up to the shock cap. It spreads like any shock the player inflicts, by the player's area modifier <paramref name="area"/>.</summary>
    public Effect? ShockOnKill(double now, Func<uint, int> attacker, Func<uint, int> target, double area = 1) =>
        ShockOnKill(now, attacker, target, area, default);

    public Effect? ShockOnKill(double now, Func<uint, int> attacker, Func<uint, int> target, double area, ShockRules rules) =>
        ShockOnKill(now, attacker, target, area, rules, true);

    public Effect? ShockOnKill(double now, Func<uint, int> attacker, Func<uint, int> target, double area,
        ShockRules rules, bool ownAilment) =>
        Apply(new(Kind.Shock, now, now + ShockBaseSeconds, BaseWithoutDamage(Kind.Shock, attacker, target, shock: rules))
            { Spread = SpreadRadius(Kind.Shock, attacker, area), OnKill = true }, attacker, target,
            new(rules, default), ownAilment: ownAilment);

    // "Shock/Chill/Freeze Enemies as though dealing X% more Damage" (PoB CalcOffence: the ailment's damage times each
    // <Ailment>AsThoughDealing more): the damage the magnitude or the freeze duration reads, not the hit's, nor the chance.
    // Weapon-local, per-hand and skill-named ones (Manabond, Stormbind, graft skills) are not read.
    static readonly Dictionary<Kind, uint[]> AsThoughStats = new()
    {
        [Kind.Chill] = [Stat.ActiveSkillChillAsThoughDamagePlusPctFinal, Stat.UniqueQuiverChillAsThoughDamagePlusPctFinal,
            Stat.NonDamagingAilmentsAsThoughDamagePlusPctFinal],
        [Kind.Freeze] = [Stat.FreezeAsThoughDealtDamagePlusPct, Stat.HelmetModFreezeAsThoughDamagePlusPctFinal,
            Stat.IceNovaFreezeAsThoughDamagePlusPctFinal, Stat.NonDamagingAilmentsAsThoughDamagePlusPctFinal,
            Stat.LocalHitsWithThisWeaponFreezeAsThoughDamagePlusPctFinal],
        [Kind.Shock] = [Stat.SupportPureShockShockAsThoughDamagePlusPctFinal, Stat.ActiveSkillShockAsThoughDamagePlusPctFinal,
            Stat.HelmetModShockAsThoughDamagePlusPctFinal, Stat.NonDamagingAilmentsAsThoughDamagePlusPctFinal,
            Stat.LocalHitsWithThisWeaponShockAsThoughDamagePlusPctFinal],
    };

    internal static double AsThough(Kind kind, Func<uint, int> attacker)
    {
        double more = 1;
        foreach (uint name in AsThoughStats[kind]) more *= Math.Max(0, 1 + attacker(name) / 100.0);
        return more;
    }

    static readonly string[] ChillCapInputs = ["override_cap"];
    static readonly string[] ShockCapInputs = ["voltaxic", "bonus"];
    static readonly string[] EffectModInputs = ["attacker_virt", "ranger_more", "target_self"];
    static readonly string[] ScaledDurationInputs = ["base_sec", "att_inc", "self_minus", "buildup_inc", "buildup_stacks"];
    static readonly string[] ThawChillInputs = ["att_inc", "self_minus"];
    static readonly string[] WithoutDamageInputs = ["cap", "base_val", "eff_mod"];

    // Shaper of Winter can override the 30% chill cap. Shock's 50% cap has additive bonuses.
    // Voltaxic Rift's +40% is carried by the legacy override stat, whose stored value is 100.
    internal static int ChillCap(Func<uint, int> attacker)
    {
        int overrideCap = attacker(Stat.ElementalistChillMaximumMagnitudeOverride);
        int code = overrideCap > 0 ? overrideCap : 30;
        return !Quantities.HasOverrides ? code : (int)Math.Clamp(Quantities.Of("ailment_chill_cap", code, ChillCapInputs, [overrideCap]), 0, int.MaxValue);
    }

    internal static int ShockCap(Func<uint, int> attacker)
    {
        int voltaxic = attacker(Stat.UniqueVoltaxicRiftShockMaximumMagnitudeOverride) != 0 ? 1 : 0;
        int bonus = attacker(Stat.ShockMaximumMagnitudePlus);
        int code = (int)Math.Clamp(50L + (voltaxic != 0 ? 40 : 0) + bonus, 0, int.MaxValue);
        return !Quantities.HasOverrides ? code : (int)Math.Clamp(Quantities.Of("ailment_shock_cap", code, ShockCapInputs, [voltaxic, bonus]), 0, int.MaxValue);
    }

    static double SkillFactor(Func<uint, int> attacker, uint stat) => Math.Max(0, 1 + attacker(stat) / 100d);

    static double HitEffectModifier(Kind kind, Func<uint, int> attacker, Func<uint, int> target) =>
        EffectModifier(kind, attacker, target)
        * ChargeEffects.NonDamagingAilmentEffect(attacker)
            * SkillFactor(attacker, Stat.ActiveSkillNonDamagingAilmentEffectPlusPctFinal)
            * SkillFactor(attacker, kind == Kind.Chill ? Stat.ActiveSkillChillEffectPlusPctFinal : Stat.ActiveSkillShockEffectPlusPctFinal);

    static double EffectModifier(Kind kind, Func<uint, int> attacker, Func<uint, int> target)
    {
        int attVirt = attacker(Stats[(int)kind].Effect.Value);
        int rangerMore = attacker(Stat.VirtualNonDamagingAilmentEffectPlusPctFinal);
        long targetSelf = kind == Kind.Chill
            ? (long)target(Stat.ChillEffectivenessOnSelfPlusPct) + target(Stat.ColdAilmentEffectOnSelfPlusPct)
            : (long)target(Stat.ShockedEffectOnSelfPlusPct) + target(Stat.LightningAilmentEffectOnSelfPlusPct);
        targetSelf += target(Stat.NonDamagingAilmentEffectPlusPctOnSelf);
        double code = Math.Max(0, 1 + attVirt / 100.0) * Math.Max(0, 1 + rangerMore / 100.0) * Math.Max(0, 1 + targetSelf / 100.0);
        return !Quantities.HasOverrides ? code : Quantities.OfDouble("ailment_effect_modifier", code, EffectModInputs, [attVirt, rangerMore, targetSelf]);
    }

    /// <summary>One inflicted ailment with its base duration: the attacker's and target's duration modifiers, a freeze
    /// under 0.3 s discarded, the target's immunity. Null when it does not apply. The attacker's increase and the
    /// target's increase on itself add up (PoB CalcOffence: Enemy…Duration INC + Self…Duration INC); a positive
    /// base_self_*_duration_-% is a reduction.</summary>
    /// <summary>No chill, freeze or shock lands while set (an encounter's grace: SpawnedMonster.EntranceGrace).</summary>
    static long spreadsAdded;
    static long anyAdded;
    /// <summary>True once any spreading elemental ailment has been applied anywhere in the process.</summary>
    public static bool AnySpreadAdded => Volatile.Read(ref spreadsAdded) > 0;
    /// <summary>True once any elemental ailment has been applied anywhere in the process.</summary>
    public static bool AnyApplied => Volatile.Read(ref anyAdded) > 0;

    public bool Grace { get; set; }

    // Monsters supply raw modifiers. Combine them with the same signs as the player duration stats.
    internal static int DurationReduction(Func<uint, int> target, uint specific) =>
        ActorScale.Saturate((long)target(specific) + target(Stat.SelfElementalStatusDurationMinusPct)
            - target(Stat.BaseAllAilmentDurationOnSelfPlusPct));

    // Bane and Contagion own this chill's duration. Both effects still follow the recipient's expiry rate.
    public Effect? ChillFromDebuff(double seconds, double now, Func<uint, int> attacker, Func<uint, int> target) =>
        CannotInflict("chill", attacker) ? null : Apply(
            new(Kind.Chill, now, now + seconds, BaseWithoutDamage(Kind.Chill, attacker, target))
            {
                ColdTaken = attacker(Stat.SupportChillsAlsoGrantColdDamageTakenPlusPctEqualToSlowAmount) != 0,
            }, attacker, target, scaleDuration: false);

    Effect? Apply(Effect effect, Func<uint, int> attacker, Func<uint, int> target, HitRules rules = default,
        bool scaleDuration = true, bool ownAilment = true)
    {
        if (effect.Magnitude <= 0) { return null; }
        if (Grace) { return null; }
        var (kind, now) = (effect.Kind, effect.From);
        if (Prevented(kind, now)) { return null; }
        double seconds = effect.Until - now;
        int buildup = kind == Kind.Freeze && now < freezeBuildupUntil ? freezeBuildupStacks : 0;
        if (scaleDuration && !effect.FixedGroundExpiry && !double.IsPositiveInfinity(seconds))
        {
            double baseSec = seconds;
            int attInc = attacker(Stats[(int)kind].Duration.Value);
            int selfMinus = DurationReduction(target, Stats[(int)kind].SelfDuration.Value);
            seconds = baseSec * Math.Max(0, 1 + (attInc - (double)selfMinus + (double)freezeBuildupDurationIncrease * buildup) / 100);
            if (Quantities.HasOverrides)
                seconds = Quantities.OfDouble("ailment_scaled_duration", seconds, ScaledDurationInputs, [baseSec, attInc, selfMinus, freezeBuildupDurationIncrease, buildup]);
        }
        if (Immune(kind, target)) return null;
        double magnitude = effect.Magnitude;
        int freezeDamageTakenPct = effect.FreezeDamageTakenPct;
        double thawChillMagnitude = effect.ThawChillMagnitude, thawChillSeconds = effect.ThawChillSeconds;
        int shockStackLimit = effect.ShockStackLimit;
        int physicalToLightning = effect.PhysicalToLightning;
        int castSpeedPct = effect.CastSpeedPct, movementSpeedPct = effect.MovementSpeedPct;
        if (kind == Kind.Freeze)
        {
            bool canBuildUp = rules.Freeze.BuildupDurationIncrease > 0 && rules.Freeze.BuildupSeconds > 0;
            // Subtracting the absolute hit time from Until can move the 300 ms
            // boundary in either direction. Keep the strict buildup rule at equality.
            if (Math.Abs(seconds - .3) <= 1e-9) seconds = .3;
            if (!rules.Freeze.BypassHitDurationThreshold && (seconds < .3 || canBuildUp && seconds <= .3))
            {
                if (canBuildUp && seconds >= .001)
                {
                    freezeBuildupStacks = buildup < int.MaxValue ? buildup + 1 : buildup;
                    freezeBuildupUntil = now + rules.Freeze.BuildupSeconds;
                    freezeBuildupDurationIncrease = rules.Freeze.BuildupDurationIncrease;
                    if (Volatile.Read(ref anyAdded) == 0) Interlocked.Exchange(ref anyAdded, 1);
                }
                return null;
            }
            // The minimum applies to the successful freeze's final duration, after consuming every stack.
            (freezeBuildupStacks, freezeBuildupUntil) = (0, 0);
            seconds = Math.Max(seconds, attacker(Stat.FreezeMinimumDurationXMs) / 1000.0);
            freezeDamageTakenPct = rules.Freeze.DamageTakenPct;
            if (rules.Freeze.ThawChillMagnitude > 0 && !CannotInflict("chill", attacker) && !Immune(Kind.Chill, target))
            {
                int chillInc = attacker(Stat.VirtualChillDurationPlusPct);
                int chillSelf = DurationReduction(target, Stat.BaseSelfChillDurationMinusPct);
                double thawSec = ChillBaseSeconds * Math.Max(0, 1 + (chillInc - (double)chillSelf) / 100);
                if (Quantities.HasOverrides) thawSec = Quantities.OfDouble("ailment_thaw_chill_duration", thawSec, ThawChillInputs, [chillInc, chillSelf]);
                thawChillMagnitude = BaseWithoutDamage(Kind.Chill, attacker, target, rules.Freeze.ThawChillMagnitude);
                thawChillSeconds = thawSec;
            }
        }
        if (seconds <= 0) return null;
        if (kind == Kind.Shock)
        {
            magnitude = rules.Shock.ClampMagnitude(effect.Magnitude);
            shockStackLimit = rules.Shock.StackLimit;
            physicalToLightning = attacker(Stat.EnemiesShockedByYouHavePhysicalDamagePctConvertedToLightning);
            castSpeedPct = attacker(Stat.EnemiesYouShockCastSpeedPlusPct);
            movementSpeedPct = attacker(Stat.EnemiesYouShockMovementSpeedPlusPct);
        }
        double until = effect.FixedGroundExpiry ? effect.Until : now + seconds / expiryRate;
        uint source = effect.Source != 0 ? effect.Source : Program.ActingPlayer.Value?.Id ?? 0;
        // Keep independent stacks and source-specific chills when removing weaker effects.
        ExpireEffects(now);
        bool startsChill = kind == Kind.Chill ? Magnitude(Kind.Chill, now) <= 0 : effect.StartsChill;
        effect.SetComputed(magnitude, until, seconds, source, freezeDamageTakenPct,
            thawChillMagnitude, thawChillSeconds, shockStackLimit, physicalToLightning,
            castSpeedPct, movementSpeedPct, startsChill);
        effect.OwnAilment = ownAilment;
        AddEffect(effect, now);
        int preventionMs = target(kind switch
        {
            Kind.Chill => Stat.ChillPreventionMsWhenChilled,
            Kind.Freeze => Stat.FreezePreventionMsWhenFrozen,
            _ => Stat.ShockPreventionMsWhenShocked,
        });
        if (preventionMs > 0) (preventionUntil ??= [])[kind] = now + preventionMs / 1000d;
        if (Volatile.Read(ref anyAdded) == 0) Interlocked.Exchange(ref anyAdded, 1);
        if (effect.Spread > 0) if (Volatile.Read(ref spreadsAdded) == 0) Interlocked.Exchange(ref spreadsAdded, 1);
        return effect;
    }

    void ExpireEffects(double now)
    {
        SettleEndedHolds(now);
        if (effects is not { Count: > 0 } list) return;
        {
            Effect? lastFreeze = null;
            for (int i = 0; i < list.Count; i++)
            {
                var effect = list[i];
                if (effect.Kind == Kind.Freeze && (lastFreeze is null || effect.Until >= lastFreeze.Until))
                    lastFreeze = effect;
            }
            for (int i = list.Count - 1; i >= 0; i--)
                if (Expired(list[i], now))
                {
                    ArchiveEffect(list[i], now);
                    list.RemoveAt(i);
                }
            if (lastFreeze is not { ThawChillMagnitude: >= 5, ThawChillSeconds: > 0 } freeze
                || !Expired(freeze, now) || spreadFreeze is { } other && (other.Until > freeze.Until || !Expired(other, now)))
                return;
            for (int i = 0; i < list.Count; i++)
                if (list[i].Kind == Kind.Freeze && list[i].From <= now) return;
            double until = freeze.Until + freeze.ThawChillSeconds / expiryRate;
            if (until > now && !Grace)
                list.Add(new(Kind.Chill, freeze.Until, until, freeze.ThawChillMagnitude)
                    { Source = freeze.Source, Duration = freeze.ThawChillSeconds });
        }
    }

    void AddEffect(Effect effect, double now)
    {
        var kind = effect.Kind;
        var list = effects ??= new(2);
        if (effect.ShockStackLimit == 0)
        {
            for (int i = list.Count - 1; i >= 0; i--)
            {
                var e = list[i];
                if (e.ShockStackLimit == 0
                    && e.FreezeDamageTakenPct == effect.FreezeDamageTakenPct
                    && e.Kind == kind && e.Magnitude <= effect.Magnitude && e.Until <= effect.Until
                    && e.ColdTaken == effect.ColdTaken && e.PhysicalToLightning == effect.PhysicalToLightning
                    && (e.MoreTaken, e.LessDealt, e.Spread) == (effect.MoreTaken, effect.LessDealt, effect.Spread)
                    && e.CastSpeedPct == effect.CastSpeedPct && e.MovementSpeedPct == effect.MovementSpeedPct
                    && e.ThawChillMagnitude == effect.ThawChillMagnitude && e.ThawChillSeconds == effect.ThawChillSeconds
                    && (kind != Kind.Chill || e.Source == effect.Source)
                    && e.OwnAilment == effect.OwnAilment
                    && e.AuraSource == effect.AuraSource && ReferenceEquals(e.Attachment, effect.Attachment))
                {
                    ArchiveEffect(e, now);
                    list.RemoveAt(i);
                }
            }
        }
        if (effect.ShockStackLimit > 0) ReplaceOldestStackingShockAtCap(effect.ShockStackLimit, now);
        list.Add(effect);
    }

    void ReplaceOldestStackingShockAtCap(int limit, double now)
    {
        if (effects is not { Count: > 0 } list) return;
        int stacks = 0, oldest = -1;
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].ShockStackLimit == 0) continue;
            if (oldest < 0 || list[i].Until < list[oldest].Until) oldest = i;
            stacks++;
        }
        if (stacks >= limit && oldest >= 0)
        {
            ArchiveEffect(list[oldest], now);
            list.RemoveAt(oldest);
        }
    }

    /// <summary>Stands for each kind's buff in what the Present methods return: whether there was one and is one. Not its
    /// wire instance, which <see cref="AreaBuffs"/> assigns; no buff is given one of these.</summary>
    public static ushort Instance(Kind kind) => (ushort)(FirstInstance + (int)kind);
    public const ushort FirstInstance = ushort.MaxValue - 2;

    /// <summary>The buffs to take off and put on so the client shows what applies at <paramref name="now"/>: a kind
    /// is sent again as <see cref="PresentWithSourceAndSpread"/> says; expired effects are dropped.</summary>
    public List<(Kind Kind, ushort? Removed, ushort? Added, int Magnitude)> Present(double now) =>
        [.. PresentWithSourceAndSpread(now).Select(c => (c.Kind, c.Removed, c.Added, c.Magnitude))];

    /// <summary>The widest proliferation radius in cells of the kind's live ailments on this monster that spread, copies that spread on included (0: none
    /// does). The client draws a spreading ailment's buff with its BuffVisuals aura art (EPKFiles2,
    /// <c>Effects/Spells/supports/aurafy</c>) when the buff is sent as an aura source with this radius.</summary>
    public int SpreadRadius(Kind kind, double now)
    {
        int radius = SpreadingCopy(kind, now)?.Spread ?? 0;
        if (kind == Kind.Chill && SpreadingColdTakenCopy(now) is { } cold) radius = Math.Max(radius, cold.Spread);
        // Asked for every active kind each AI tick: Spreading's test without its iterator.
        if (effects is not { } list) return radius;
        foreach (var e in list)
            if (e.Kind == kind && Spreads(e, now)) radius = Math.Max(radius, e.Spread);
        return radius;
    }

    /// <summary><see cref="Present"/>, with the source (<see cref="Effect.Source"/>) of each kind's strongest effect.</summary>
    public List<(Kind Kind, ushort? Removed, ushort? Added, int Magnitude, uint Source)> PresentWithSource(double now) =>
        [.. PresentWithSourceAndSpread(now).Select(c => (c.Kind, c.Removed, c.Added, c.Magnitude, c.Source))];

    /// <summary><see cref="PresentWithSource"/>, with the kind's proliferation radius (<see cref="SpreadRadius"/>). A kind
    /// is sent again when its strongest magnitude or its radius changes, or when a freeze's shown timer is off; a change
    /// of source alone is not sent. SpreadOnly: neither the magnitude nor the source changed, so the buff keeps its art.</summary>
    public IReadOnlyList<(Kind Kind, ushort? Removed, ushort? Added, int Magnitude, uint Source, int Spread, bool SpreadOnly)> PresentWithSourceAndSpread(double now)
    {
        ExpireEffects(now);
        if (coldTakenSpread is not null && Expired(coldTakenSpread, now))
        {
            if (!ReferenceEquals(coldTakenSpread, spreadChill)) ArchiveEffect(coldTakenSpread, now);
            coldTakenSpread = null;
        }
        if (spreadChill is not null && Expired(spreadChill, now))
        {
            ArchiveEffect(spreadChill, now);
            spreadChill = null;
        }
        if (spreadFreeze is not null && Expired(spreadFreeze, now))
        {
            ArchiveEffect(spreadFreeze, now);
            spreadFreeze = null;
        }
        if (spreadShock is not null && Expired(spreadShock, now))
        {
            ArchiveEffect(spreadShock, now);
            spreadShock = null;
        }
        List<(Kind, ushort?, ushort?, int, uint, int, bool)>? changes = null;
        for (var kind = Kind.Chill; kind <= Kind.Shock; kind++)
        {
            int magnitude = (int)Magnitude(kind, now);
            int radius = magnitude > 0 ? SpreadRadius(kind, now) : 0;
            bool had = TryGetShown(kind, out var old);
            // Only a freeze is sent with a timer (as MonsterIgnites.BuffUntil): a longer one of the same magnitude keeps it on.
            double until = kind == Kind.Freeze && magnitude > 0 && Remaining(kind, now) is > 0 and var left
                ? now + left / expiryRate : double.PositiveInfinity;
            if (had ? old.Magnitude == magnitude && old.Spread == radius
                    && !(kind == Kind.Freeze && (old.Rate != expiryRate || TimerOff(old.Until, until, now)))
                : magnitude == 0) continue;
            uint source = magnitude > 0 ? StrongestSource(kind, now) : 0;
            if (magnitude > 0) SetShown(kind, new(magnitude, radius, source, until, expiryRate));
            else
            {
                ClearShown(kind);
                shownVisuals?.Remove(kind);
            }
            (changes ??= []).Add((kind, had ? Instance(kind) : null, magnitude > 0 ? Instance(kind) : null, magnitude, source, radius,
                had && old.Magnitude == magnitude && old.Source == source));
        }
        if (changes is null) return [];
        return changes;
    }

    /// <summary>Whether a buff whose timer runs out at <paramref name="shown"/> is due another, its effect lasting until
    /// <paramref name="until"/>: when it is off by over a second either way, or by less near its end. A source hit again
    /// and again moves the end each time, so not for every change.</summary>
    public static bool TimerOff(double shown, double until, double now) =>
        Math.Abs(until - shown) > (Math.Min(shown, until) - now < 1 ? .25 : 1);
}
