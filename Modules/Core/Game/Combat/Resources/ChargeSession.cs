using System.Collections.Concurrent;


/// <summary>
/// One connection's charges at work (issue #237): the events that may grant charges wait in a queue (the combat code
/// only enqueues, under any lock), and <see cref="Step"/>, run by the Gateway's charge ticker every
/// <see cref="StepSeconds"/> of game time, rolls them, times the periodic gains, and expires and clamps the charges.
/// The limits (maximum, minimum, duration) and the periodic stats are not polled: <see cref="Observe"/> takes them
/// whenever the character's stats are worked out (an item, a passive, an aura, /set_stat, a level all do that).
/// <see cref="Die"/> takes every gained charge at once. <see cref="Presentation"/> says which charge buffs the client
/// must get or lose. Not thread-safe: the Gateway calls it in the area's frame.
/// </summary>
public sealed class ChargeSession(Charges.State? state = null, Action<ChargeType, double>? gained = null,
    Func<double>? clock = null, Func<double, double, double>? movingSeconds = null)
{
    /// <summary>How often the ticker steps (seconds): expiry and periodic gains are this precise.</summary>
    public static double StepSeconds => Program.FrameMs / 1000.0;

    /// <summary>PoE's "recently": the last 4 seconds.</summary>
    public const double RecentlySeconds = 4;

    public Charges.State State { get; } = state ?? new();
    internal Player? Owner { get; init; }
    public ChargeDegeneration Degeneration { get; } = new();
    internal Func<DamageTakenWindow>? DegenerationDamageTime { get; init; }
    public void SettleDegeneration(double now) => Degeneration.Advance(now, this, movingSeconds ?? ((_, _) => 0),
        Degeneration.Active && now > Degeneration.At ? DegenerationDamageTime?.Invoke() ?? default : default);
    readonly ConcurrentQueue<ChargeEvent> events = new();
    readonly ChargeGains.Timers timers = new();
    readonly Charges.Limits[] limits = [Default, Default, Default];
    readonly int[] applied = new int[3];
    Charges.Shown[] shown => State.Presented;
    Dictionary<uint, int> observed = [];
    double lastStep = double.NaN;
    // The gained charges as the session last left them (State.Held): a lower count at the next step is a loss someone
    // else made (a skill's State.Lose), which the loss triggers count too.
    readonly int[] expected = new int[3];
    readonly double[] lastLost = [double.NegativeInfinity, double.NegativeInfinity, double.NegativeInfinity];
    readonly bool[] forcePresent = new bool[3];
    readonly double[] holdPresentationUntil = [double.NegativeInfinity, double.NegativeInfinity, double.NegativeInfinity];
    int pendingLife;
    int pendingSelfColdDamage;
    bool enduranceChargeLost;
    int brineHeld;
    double brineExpiresAt = double.NegativeInfinity;
    double brineExpiryRate = 1;
    int appliedBrine;
    Charges.Shown brineShown;

    static readonly Charges.Limits Default = new(ChargePanelStats.BaseMaximumCharges, 0, Charges.BaseDurationMs);

    /// <summary>Current Brine Charges held (independent of Endurance Charges; minimum is always 0).</summary>
    public int BrineHeld => brineHeld;

    /// <summary>When held Brine Charges expire (game clock seconds); −∞ when none are held.</summary>
    public double BrineExpiresAt => brineExpiresAt;

    /// <summary>Last presented Brine Charge buff state.</summary>
    public Charges.Shown BrinePresented => brineShown;

    /// <summary>When a monster's hit last landed on the player (game clock seconds).</summary>
    public double LastHitAt { get; private set; } = double.NegativeInfinity;

    /// <summary>The type's limits as last observed.</summary>
    public Charges.Limits Limits(ChargeType type) => limits[(int)type];

    /// <summary>The charges the character has now (the minimum counts).</summary>
    public int Effective(ChargeType type) => State.Effective(type, limits[(int)type]);

    public void Enqueue(ChargeEvent e) { events.Enqueue(e); Woken?.Invoke(); }

    /// <summary>An event was queued: the ticker steps again if it had stopped.</summary>
    public Action? Woken;
    internal Action<double, double>? OnslaughtFromFrenzy;
    internal Action<ChargeType, int, double>? ShareCharges;
    readonly List<ChargeGains.Gain> rollBuffer = [];

    /// <summary>Events wait: the ticker works the character's stats out (outside the lock) before the next step.</summary>
    public bool Pending => !events.IsEmpty;

    /// <summary>
    /// Whether the ticker must give <see cref="State"/> the character's expiry rate before the next <see cref="Step"/>:
    /// a charge is held (its deadline follows the rate), an event waits (its gain is timed by it), or a periodic stat
    /// may grant one in the step. Otherwise a step can gain or expire nothing, and the rate costs a full stat build 20
    /// times a second for nothing. A gain rolled outside the ticker (a projectile hit's own <see cref="Step"/>, an
    /// accepted hit's <see cref="Admit"/>) comes with the character's stats: <see cref="TimeGains"/> takes the rate
    /// from those.
    /// </summary>
    public bool TimesCharges
    {
        get
        {
            if (Pending || Holds) return true;
            var periodics = ChargeGains.PeriodicsFor(Owner);
            for (int i = 0; i < periodics.Count; i++)
                if (Observed(periodics[i].Stat) != 0) return true;
            return false;
        }
    }

    bool Holds => State.Held(ChargeType.Endurance) > 0 || State.Held(ChargeType.Frenzy) > 0 || State.Held(ChargeType.Power) > 0 || brineHeld > 0;

    // With nothing held the ticker may have left the rate as it last was (TimesCharges): a gain rolled with these stats
    // is timed by their rate. Held charges keep the ticker's, as their deadlines always did.
    void TimeGains(double now, Func<uint, int> stats)
    {
        if (!Holds) State.SetExpiryRate(now, RecipientEffectTime.Rate(3, stats));
    }

    /// <summary>
    /// The character's stats as they are now (<paramref name="get"/>: by Stats.dat Id): the limits of each type and
    /// the stats the session reads between events (the periodic gains, the gain-to-maximum chances, the duration
    /// stats), kept until the next observation.
    /// </summary>
    public void Observe(Func<uint, int> get)
    {
        SettleDegeneration(clock?.Invoke() ?? (double.IsNaN(lastStep) ? 0 : lastStep));
        var seen = new Dictionary<uint, int>();
        int Record(uint name) => seen[name] = get(name);
        foreach (var type in Charges.Types)
        {
            limits[(int)type] = ChargeMaxima.LimitsOf(type, Record, State.Held(type));
            Record(ChargeGains.ToMaximumStat(type));
            Record(Charges.ConversionFlag(type));
            Record(Charges.MinimumConversionFlag(type));
        }
        foreach (var p in ChargeGains.PeriodicsFor(Owner)) Record(p.Stat);
        foreach (uint name in ChargeTriggers.Observed) Record(name);
        Record(Stat.KeystoneQuietMight);
        Record(Stat.KeystoneConduit);
        Record(Stat.EnduranceOnlyConduit);
        Record(Stat.ChancePctToGainBrineChargeInsteadOfEnduranceCharge);
        observed = seen;
    }

    int Observed(uint name) => observed.GetValueOrDefault(name);

    /// <summary>A stat the session observes (<see cref="ChargeTriggers.Observed"/> and the limits'), as last observed.</summary>
    public int ObservedStat(uint name) => Observed(name);

    /// <summary>Whether the type's charges are its special type's (Brutal, Affliction, Absorption) as last observed:
    /// the "gain … instead of" flag (<see cref="Charges.ConversionFlag"/>).</summary>
    public bool Converted(ChargeType type) => Observed(Charges.ConversionFlag(type)) != 0;

    /// <summary>Whether the type's minimum applies to its special type instead, as last observed
    /// (<see cref="Charges.MinimumConversionFlag"/>).</summary>
    public bool MinimumConverted(ChargeType type) => Observed(Charges.MinimumConversionFlag(type)) != 0;

    /// <summary>The character died: every gained charge goes at once (the minimum stays), with the events still
    /// waiting, the periodic timers and "hit recently". True when a charge was held.</summary>
    public bool Die()
    {
        while (events.TryDequeue(out _)) { }
        timers.Reset();
        Degeneration.Clear(clock?.Invoke() ?? (double.IsNaN(lastStep) ? 0 : lastStep));
        LastHitAt = double.NegativeInfinity;
        bool any = State.Clear();
        bool hadBrine = brineHeld > 0;
        brineHeld = 0;
        brineExpiresAt = double.NegativeInfinity;
        Array.Clear(expected);
        Array.Clear(forcePresent);
        Array.Fill(holdPresentationUntil, double.NegativeInfinity);
        pendingSelfColdDamage = 0;
        enduranceChargeLost = false;
        return any || hadBrine;
    }

    /// <summary>When a charge of the type was last lost (game clock seconds; −∞: never). Death is not a loss.</summary>
    public double LastLost(ChargeType type) => lastLost[(int)type];

    internal bool TakeEnduranceChargeLoss()
    {
        bool lost = enduranceChargeLost;
        enduranceChargeLost = false;
        return lost;
    }

    /// <summary>The Life the loss triggers granted since the last call ("Gain X Life when you lose an Endurance
    /// Charge"), for the Gateway to recover.</summary>
    public int TakeLifeGained()
    {
        int life = pendingLife;
        pendingLife = 0;
        return life;
    }

    /// <summary>The Cold damage queued on reaching maximum Power Charges (Replica Tulfall) since the last call.</summary>
    public int TakeSelfColdDamage()
    {
        int cold = pendingSelfColdDamage;
        pendingSelfColdDamage = 0;
        return cold;
    }

    /// <summary>What one step did: whether the charges the stats count changed, and lines for the log.</summary>
    public sealed record StepResult(bool CountsChanged, IReadOnlyList<string> Log);

    /// <summary>
    /// One step at <paramref name="now"/> (game clock seconds). <paramref name="stats"/>: the character's stats when
    /// events are waiting (their gain chances); without them the events wait for the next step. While dead every gained
    /// charge is lost and the events are dropped; in towns no periodic charge is gained.
    /// </summary>
    public StepResult Step(double now, Func<uint, int>? stats, Func<WeaponProfile> weapon, bool alive, bool moving,
        bool inTown, Random rng) =>
        Step(now, stats, weapon, alive, moving, inTown, rng, mineDetonatedRecently: false);

    public StepResult Step(double now, Func<uint, int>? stats, Func<WeaponProfile> weapon, bool alive, bool moving,
        bool inTown, Random rng, bool mineDetonatedRecently, bool channelling = false) =>
        StepWithActiveRules(now, stats, weapon, alive, moving, inTown, rng, mineDetonatedRecently, channelling, null);

    internal StepResult StepWithActiveRules(double now, Func<uint, int>? stats, Func<WeaponProfile> weapon, bool alive, bool moving,
        bool inTown, Random rng, bool mineDetonatedRecently, bool channelling, ItemEffectRules.ActorActiveRules? activeRules,
        bool channellingSpell = false)
    {
        var log = new List<string>();
        double elapsed = double.IsNaN(lastStep) ? 0 : Math.Max(0, now - lastStep);
        lastStep = now;
        if (!alive)
        {
            if (Die()) log.Add("charges lost on death");
        }
        else
        {
            if (stats is not null && Pending) TimeGains(now, stats);
            while (stats is not null && events.TryDequeue(out var e)) ApplyEvent(e, now, stats, weapon, rng, log, activeRules);
            if (!inTown)
                foreach (var gain in timers.Advance(elapsed, Observed, now - LastHitAt <= RecentlySeconds, moving, rng,
                             mineDetonatedRecently, type => now - lastLost[(int)type] <= RecentlySeconds, channelling,
                             ChargeGains.PeriodicsFor(Owner), channellingSpell))
                    Apply(gain, now, rng, log);
        }
        return Finish(now, log, rng);
    }

    // An admitted contact resolves only its own events at the original contact time. It never steps periodic/moving
    // timers, drains unrelated queued events, or changes lastStep. Call in the same mutation transaction as the hit.
    public StepResult Admit(double now, IEnumerable<ChargeEvent> accepted, Func<uint, int> stats,
        Func<WeaponProfile> weapon, bool alive, Random rng)
    {
        var log = new List<string>();
        if (alive)
        {
            TimeGains(now, stats);
            foreach (var e in accepted) ApplyEvent(e, now, stats, weapon, rng, log);
        }
        return Finish(now, log, rng);
    }

    // Current presentation can expire/clamp, but cannot integrate already processed time or reset a moving timer.
    public StepResult Refresh(double now) => Finish(double.IsNaN(lastStep) ? now : Math.Max(now, lastStep), []);

    /// <summary>Whether a charge of the type is held above the minimum (<c>current_removable_*_charges</c>) and not converted.</summary>
    public bool CanSpend(ChargeType type) => !Converted(type) && Effective(type) > limits[(int)type].Minimum;

    /// <summary>Defers buff/stat presentation for <paramref name="type"/> until <paramref name="until"/> (or
    /// <see cref="ReleasePresentation"/>), so a cooldown-bypass spend does not flush 0x01c2/0x01c1 ahead of 0x01ab.</summary>
    public void HoldPresentation(ChargeType type, double until)
    {
        int i = (int)type;
        if (until > holdPresentationUntil[i]) holdPresentationUntil[i] = until;
    }

    /// <summary>Releases deferred presentation for <paramref name="type"/> (or all types when null) and wakes the ticker.</summary>
    public void ReleasePresentation(ChargeType? type = null)
    {
        bool released = false;
        if (type is { } single)
        {
            int i = (int)single;
            if (double.IsFinite(holdPresentationUntil[i])) { holdPresentationUntil[i] = double.NegativeInfinity; released = true; }
        }
        else
        {
            for (int i = 0; i < holdPresentationUntil.Length; i++)
                if (double.IsFinite(holdPresentationUntil[i])) { holdPresentationUntil[i] = double.NegativeInfinity; released = true; }
        }
        if (released) Woken?.Invoke();
    }

    public bool PresentationHeld(ChargeType type, double now) => now < holdPresentationUntil[(int)type];

    public bool AnyPresentationHeld(double now) =>
        now < holdPresentationUntil[0] || now < holdPresentationUntil[1] || now < holdPresentationUntil[2];

    public bool NeedsForcedPresentation(ChargeType type) => forcePresent[(int)type];

    /// <summary>Forces the next presentation pass to re-publish <paramref name="type"/>'s buff even if the server count
    /// did not change (e.g. after a predictive client locally decremented its buff on an ignored/refused bypass).</summary>
    public void ResyncPresentation(ChargeType type)
    {
        forcePresent[(int)type] = true;
        Woken?.Invoke();
    }

    /// <summary>Spends one charge of the type above the minimum (a cooldown bypass); the next step presents the count.
    /// False when none can be spent.</summary>
    public bool Spend(ChargeType type) =>
        Spend(type, 1, clock?.Invoke() ?? (double.IsNaN(lastStep) ? 0 : lastStep)) > 0;

    internal int Spend(ChargeType type, int count, double now)
    {
        SettleDegeneration(now);
        if (State.Held(type) > 0 && now >= State.ExpiresAt(type)) State.Expire(now);
        if (count <= 0 || !CanSpend(type)) return 0;
        var (before, left) = State.Lose(type, count, limits[(int)type]);
        limits[(int)type] = ChargeMaxima.LimitsOf(type, Observed, left);
        // The loss triggers run at the next step, which finds the count lower than it left it (Settle).
        int spent = before - left;
        if (spent > 0)
        {
            forcePresent[(int)type] = true;
            Woken?.Invoke();
        }
        return spent;
    }

    void ApplyEvent(ChargeEvent e, double now, Func<uint, int> stats, Func<WeaponProfile> weapon, Random rng, List<string> log,
        ItemEffectRules.ActorActiveRules? activeRules = null)
    {
        SettleDegeneration(now);
        observed[Stat.KeystoneQuietMight] = stats(Stat.KeystoneQuietMight);
        foreach (var type in Charges.Types)
            observed[ChargeGains.ToMaximumStat(type)] = stats(ChargeGains.ToMaximumStat(type));
        observed[Stat.KeystoneConduit] = stats(Stat.KeystoneConduit);
        observed[Stat.EnduranceOnlyConduit] = stats(Stat.EnduranceOnlyConduit);
        observed[Stat.ChancePctToGainBrineChargeInsteadOfEnduranceCharge] = stats(Stat.ChancePctToGainBrineChargeInsteadOfEnduranceCharge);
        if (e is ChargeEvent.WhenHit) { LastHitAt = now; Degeneration.HitUntil = now + RecentlySeconds; }
        if (e is ChargeEvent.Hit { Critical: true }) Degeneration.CritUntil = now + RecentlySeconds;
        if (e is ChargeEvent.Set set)
        {
            foreach (var type in set.Type is { } only ? [only] : Charges.Types)
            {
                State.Set(type, set.Count, now, limits[(int)type]);
                expected[(int)type] = State.Held(type);   // the /charges command is not a loss
            }
            if (set.Type is null && set.Count == 0)
            {
                brineHeld = 0;
                brineExpiresAt = double.NegativeInfinity;
            }
            log.Add(set.Type is { } t ? $"{Charges.Name(t)} charges set to {set.Count}" : "charges cleared");
            return;
        }
        if (e is ChargeEvent.Hit { Primary: true, Skill: { } skill }
            && skill(Stat.FrenzyConsumeChargesToOnslaughtForMsPerCharge) is > 0 and var perCharge)
            FrenzyOfOnslaughtHit(now, perCharge, rng, log);
        if (e is ChargeEvent.RuleGain ruleGain)
        {
            Apply(ruleGain.Gain, now, rng, log);
            return;
        }
        IReadOnlyList<ChargeGains.Rule> rules;
        if (ItemEffectRules.Enabled && activeRules is not null
            && e is not (ChargeEvent.Hit { Skill: not null } or ChargeEvent.Kill { Skill: not null } or ChargeEvent.Stun { Skill: not null }))
        {
            var active = activeRules.For(e);
            if (active.Length == 0
                && e is not (ChargeEvent.Grant or ChargeEvent.Spend or ChargeEvent.Hit { Primary: true, SkillEffect: "Frenzy" })
                && !(e is ChargeEvent.SkillUse { Spell: true } && stats(Stat.GainXPowerChargesOnCastingASpell) > 0))
                return;
            rules = active;
        }
        else rules = ItemEffectRules.Enabled ? ItemEffectRules.For(Owner).PlayerCharges(e) : ChargeGains.LegacyRules(e);
        rollBuffer.Clear();
        ChargeGains.RollInto(e, stats, weapon(), rng, rules, rollBuffer);
        for (int i = 0; i < rollBuffer.Count; i++) Apply(rollBuffer[i], now, rng, log);
    }

    void FrenzyOfOnslaughtHit(double now, int perCharge, Random rng, List<string> log)
    {
        const ChargeType frenzy = ChargeType.Frenzy;
        if (State.Held(frenzy) > 0 && now >= State.ExpiresAt(frenzy))
        {
            ExpireCharges(now, log);
            Settle(now, rng, log);
        }
        var limit = Limits(frenzy);
        int held = Effective(frenzy);
        int removable = !Converted(frenzy) && now < State.ExpiresAt(frenzy) && held >= limit.Maximum
            ? Math.Max(0, held - limit.Minimum) : 0;
        if (removable == 0)
        {
            Apply(new(frenzy, 1, "Frenzy of Onslaught hit"), now, rng, log);
            return;
        }
        Apply(new(frenzy, -removable, "Frenzy of Onslaught"), now, rng, log);
        OnslaughtFromFrenzy?.Invoke(now, (double)perCharge * removable / 1000);
    }

    void SyncBrineExpiryRate(double now)
    {
        if (State.ExpiryRate == brineExpiryRate) return;
        if (brineHeld > 0)
            brineExpiresAt = RecipientEffectTime.RetimedDeadline(brineExpiresAt, now, brineExpiryRate, State.ExpiryRate);
        brineExpiryRate = State.ExpiryRate;
    }

    void ExpireBrine(double now, List<string> log)
    {
        if (brineHeld > 0 && now >= brineExpiresAt)
        {
            brineHeld = 0;
            brineExpiresAt = double.NegativeInfinity;
            log.Add("brine charges expired");
        }
    }

    void ClampBrine(List<string> log)
    {
        int cap = Math.Max(0, limits[(int)ChargeType.Endurance].Maximum);
        if (brineHeld <= cap) return;
        brineHeld = cap;
        if (cap == 0) brineExpiresAt = double.NegativeInfinity;
        log.Add($"brine charges down to the maximum {cap}");
    }

    void ExpireCharges(double now, List<string> log)
    {
        foreach (var type in State.Expire(now)) log.Add($"{Charges.Name(type)} charges expired");
    }

    StepResult Finish(double now, List<string> log, Random? rng = null)
    {
        SettleDegeneration(now);
        SyncBrineExpiryRate(now);
        ExpireCharges(now, log);
        ExpireBrine(now, log);
        foreach (var type in Charges.Types)
            if (State.Clamp(type, limits[(int)type])) log.Add($"{Charges.Name(type)} charges down to the maximum {limits[(int)type].Maximum}");
        ClampBrine(log);
        Settle(now, rng ?? Random.Shared, log);
        bool changed = false;
        foreach (var type in Charges.Types)
        {
            int count = Effective(type);
            if (count != applied[(int)type]) { applied[(int)type] = count; changed = true; }
        }
        if (brineHeld != appliedBrine) { appliedBrine = brineHeld; changed = true; }
        return new(changed, log);
    }

    // The charges lost since the session last left them (expiry, a lower maximum, a skill that consumed them outside the
    // session, Phase Run's or Immortal Call's State.Lose), each type's loss once, with its triggers.
    void Settle(double now, Random rng, List<string> log)
    {
        foreach (var type in Charges.Types)
        {
            int held = State.Held(type);
            if (held < expected[(int)type]) Lost(type, expected[(int)type] - held, now, rng, log);
            expected[(int)type] = State.Held(type);
        }
    }

    // Lost charges (not death): "recently" and the loss triggers (ChargeTriggers.OnLoss).
    void Lost(ChargeType type, int count, double now, Random rng, List<string> log)
    {
        if (count <= 0) return;
        expected[(int)type] = State.Held(type);
        lastLost[(int)type] = now;
        if (Converted(type)) return;   // a Brutal, Affliction or Absorption Charge is not one of the type's
        if (type == ChargeType.Endurance) enduranceChargeLost = true;
        foreach (var trigger in ChargeTriggers.OnLoss(type, count, Observed))
        {
            if (trigger.Life > 0)
            {
                pendingLife += trigger.Life;
                log.Add($"{trigger.Source}: {trigger.Life} Life for {count} {Charges.Name(type)} charge(s) lost");
            }
            if (trigger.Gain is { } gain) Apply(gain, now, rng, log);
        }
    }

    void Apply(ChargeGains.Gain gain, double now, Random rng, List<string> log)
    {
        if (gain is { Type: ChargeType.Frenzy, Count: > 0 } && Observed(Stat.KeystoneQuietMight) != 0)
            gain = gain with { Type = ChargeType.Power };
        if (gain.Count != 0 && State.Held(gain.Type) > 0 && now >= State.ExpiresAt(gain.Type))
        {
            ExpireCharges(now, log);
            Settle(now, rng, log);
        }
        var current = limits[(int)gain.Type];
        if (gain.Count < 0)
        {
            // A per-second loss (Replica Fragility, Replica Pacifism, Replica Powerlessness), a consumption (Discharge) or
            // a "lose all" stat (Gain.All: every charge above the minimum).
            var (lost, left) = State.Lose(gain.Type, gain.Count == ChargeGains.Gain.All ? int.MaxValue : -gain.Count, current);
            limits[(int)gain.Type] = ChargeMaxima.LimitsOf(gain.Type, Observed, left);
            log.Add($"{gain.Source}: {Charges.Name(gain.Type)} charges {lost} -> {left}/{limits[(int)gain.Type].Maximum}");
            Lost(gain.Type, expected[(int)gain.Type] - State.Held(gain.Type), now, rng, log);
            return;
        }
        // A loss made outside the session since it last settled counts before this gain hides it.
        if (State.Held(gain.Type) < expected[(int)gain.Type])
            Lost(gain.Type, expected[(int)gain.Type] - State.Held(gain.Type), now, rng, log);
        if (ChargeTriggers.CannotGain(gain.Type, Observed))
        {
            log.Add($"{gain.Source}: cannot gain {Charges.Name(gain.Type)} charges");
            return;
        }
        int brineChance = Observed(Stat.ChancePctToGainBrineChargeInsteadOfEnduranceCharge);
        if (gain.Type == ChargeType.Endurance && gain.Count > 0 && !Converted(ChargeType.Endurance) && brineChance > 0)
        {
            int brineGained = 0;
            if (gain.ToMaximum)
            {
                if (ChargeGains.Rolls(brineChance, rng)) brineGained = gain.Count;
            }
            else
            {
                for (int i = 0; i < gain.Count; i++)
                    if (ChargeGains.Rolls(brineChance, rng)) brineGained++;
            }
            if (brineGained > 0)
            {
                SyncBrineExpiryRate(now);
                if (brineHeld > 0 && now >= brineExpiresAt) ExpireBrine(now, log);
                var brineLimits = ChargeMaxima.LimitsOf(ChargeType.Endurance, Observed, State.Held(ChargeType.Endurance));
                limits[(int)ChargeType.Endurance] = brineLimits;
                if (brineLimits.Maximum > 0)
                {
                    int brineBefore = brineHeld;
                    bool brineToMax = gain.ToMaximum || ChargeGains.Rolls(Observed(ChargeGains.ToMaximumStat(ChargeType.Endurance)), rng);
                    brineHeld = brineToMax ? brineLimits.Maximum : Math.Min(brineLimits.Maximum, brineBefore + brineGained);
                    brineExpiresAt = now + brineLimits.DurationMs / 1000.0 / State.ExpiryRate;
                    brineExpiryRate = State.ExpiryRate;
                    log.Add($"{gain.Source}: brine charges {brineBefore} -> {brineHeld}/{brineLimits.Maximum}" +
                        (brineToMax ? " (to maximum)" : "") + $", {brineLimits.DurationMs / 1000.0:0.###} s");
                }
                int remaining = gain.ToMaximum ? 0 : gain.Count - brineGained;
                if (remaining <= 0) return;
                gain = gain with { Count = remaining };
            }
        }
        int after = Math.Min(current.Maximum, State.Effective(gain.Type, current) + gain.Count);
        // The duration of charges counted per Frenzy Charge (frenzy_charge_duration_+%_per_frenzy_charge) uses the count
        // the gain leaves.
        var l = ChargeMaxima.LimitsOf(gain.Type, Observed, after);
        limits[(int)gain.Type] = l;
        bool toMaximum = gain.ToMaximum || ChargeGains.Rolls(Observed(ChargeGains.ToMaximumStat(gain.Type)), rng);
        var (before, now2) = State.Gain(gain.Type, gain.Count, now, l, toMaximum);
        expected[(int)gain.Type] = State.Held(gain.Type);
        // A successful gain refreshes the type even at its cap. Minimums, direct sets and converted charges
        // cannot manufacture a standard-charge gain history.
        if (gain.Count > 0 && l.Maximum > 0 && !Converted(gain.Type))
        {
            gained?.Invoke(gain.Type, now);
            if (!gain.Shared && now2 > l.Minimum)
                ShareCharges?.Invoke(gain.Type, Math.Max(1, now2 - before), now);
        }
        log.Add($"{gain.Source}: {Charges.Label(gain.Type, Converted(gain.Type))} charges {before} -> {now2}/{l.Maximum}" +
            (toMaximum ? " (to maximum)" : "") + $", {l.DurationMs / 1000.0:0.###} s");
        // "On reaching maximum" (Tulfall, Malachai's Loop, The Eternal Apple): only the gain that reaches it.
        if (before < l.Maximum && now2 >= l.Maximum && !Converted(gain.Type))
        {
            if (gain.Type == ChargeType.Power && Observed(ChargeTriggers.ColdDamageOnMaximumPower) is int selfCold and > 0)
            {
                pendingSelfColdDamage = ActorScale.Saturate((long)pendingSelfColdDamage + selfCold);
                log.Add($"self_cold_damage_on_reaching_maximum_power_charges: {selfCold} Cold damage on reaching maximum Power Charges");
            }
            foreach (var trigger in ChargeTriggers.OnMaximum(gain.Type, Observed)) Apply(trigger, now, rng, log);
        }
    }

    /// <summary>A charge buff to send: the previous instance to remove (0: none) and, when <paramref name="Count"/> is
    /// above 0, the new one to add with its remaining seconds (null: no duration, the minimum charges).
    /// <paramref name="Converted"/>: the new one is the special type's buff (Brutal, Affliction, Absorption).</summary>
    public readonly record struct BuffChange(ChargeType Type, ushort Remove, ushort Add, int Count, double? Remaining, bool Converted = false);

    /// <summary>
    /// The charge buffs the client must get: for each type whose count, expiry or conversion changed since the last
    /// call, its old buff comes off and a new one goes on (<paramref name="nextBuff"/> numbers it) with the count and
    /// the duration left. Charges at the minimum do not expire, so they go without a duration. <paramref name="resend"/>:
    /// send every held type again (a new player object after an area change).
    /// </summary>
    public List<BuffChange> Presentation(double now, Func<ushort> nextBuff, bool resend = false)
    {
        var changes = new List<BuffChange>();
        foreach (var type in Charges.Types)
        {
            int i = (int)type;
            if (!resend && PresentationHeld(type, now)) continue;
            int count = Effective(type);
            bool timed = State.Held(type) > limits[i].Minimum;
            bool converted = Converted(type);
            double expires = timed ? State.ExpiresAt(type) : double.PositiveInfinity;
            var old = shown[i];
            bool forced = forcePresent[i];
            if (!resend && !forced && old.Count == count && (count == 0 || old.ExpiresAt == expires && old.Converted == converted)) continue;
            forcePresent[i] = false;
            if (count == 0 && old.Buff == 0) continue;
            ushort add = count > 0 ? nextBuff() : (ushort)0;
            changes.Add(new(type, old.Buff, add, count, timed ? Math.Max(0, expires - now) * State.ExpiryRate : null, converted));
            shown[i] = new(count, expires, add, converted);
        }
        return changes;
    }

    /// <summary>Whether the Brine Charge buff on the client is out of date.</summary>
    public bool BrinePresentationPending()
    {
        int count = brineHeld;
        double expires = count > 0 ? brineExpiresAt : double.PositiveInfinity;
        return (count != 0 || brineShown.Buff != 0)
            && !(brineShown.Count == count && (count == 0 || brineShown.ExpiresAt == expires));
    }

    /// <summary>Updates and returns the Brine Charge buff presentation when its count or deadline changed.</summary>
    public (bool Changed, int Count, double? Remaining) PresentBrine(double now, Func<ushort> nextBuff, bool resend = false)
    {
        int count = brineHeld;
        double expires = count > 0 ? brineExpiresAt : double.PositiveInfinity;
        if (!resend && brineShown.Count == count && (count == 0 || brineShown.ExpiresAt == expires))
            return (false, count, null);
        if (count == 0 && brineShown.Buff == 0)
            return (false, 0, null);
        ushort add = count > 0 ? nextBuff() : (ushort)0;
        double? remaining = count > 0 ? Math.Max(0, expires - now) * State.ExpiryRate : null;
        brineShown = new(count, expires, add);
        return (true, count, remaining);
    }

    /// <summary>Brine Charges carried across an area change, or null when none are active.</summary>
    public (int Held, double Remaining)? CarryBrine(double now)
    {
        SyncBrineExpiryRate(now);
        return brineHeld > 0 && brineExpiresAt > now ? (brineHeld, (brineExpiresAt - now) * State.ExpiryRate) : null;
    }

    /// <summary>Restores Brine Charges carried from the previous area.</summary>
    public void RestoreBrine(int held, double remaining, double now)
    {
        if (held <= 0 || remaining <= 0) return;
        brineHeld = held;
        brineExpiresAt = now + remaining / State.ExpiryRate;
        brineExpiryRate = State.ExpiryRate;
    }

    /// <summary>Forgets the buffs sent (a new player object has none).</summary>
    public void ForgetShown()
    {
        Array.Clear(shown);
        brineShown = default;
    }
}
