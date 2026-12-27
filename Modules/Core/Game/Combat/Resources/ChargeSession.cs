using System.Collections.Concurrent;
using GameServer.Core.World;


/// <summary>
/// One connection's charges at work (issue #237): the events that may grant charges wait in a queue (the combat code
/// only enqueues, under any lock), and <see cref="Step"/>, run by the Gateway's charge ticker every
/// <see cref="StepSeconds"/> of game time, rolls them, times the periodic gains, and expires and clamps the charges.
/// The limits (maximum, minimum, duration) and the periodic stats are not polled: <see cref="Observe"/> takes them
/// whenever the character's stats are worked out (an item, a passive, an aura, /set_stat, a level all do that).
/// <see cref="Die"/> takes every gained charge at once. <see cref="Presentation"/> says which charge buffs the client
/// must get or lose. Combat still runs in the area's frame. A peer's stat build can
/// also observe this session during startup or reload.
/// </summary>
public sealed partial class ChargeSession(Charges.State? state = null, Action<ChargeType, double>? gained = null,
    Func<double>? clock = null, Func<double, double, double>? movingSeconds = null)
{
    /// <summary>How often the ticker steps (seconds): expiry and periodic gains are this precise.</summary>
    public static double StepSeconds => Program.FrameMs / 1000.0;

    /// <summary>PoE's "recently": the last 4 seconds.</summary>
    public const double RecentlySeconds = 4;

    public Charges.State State { get; } = state ?? new();
    internal Player? Owner { get; init; }
    public ChargeDegeneration Degeneration { get; } = new();
    internal Func<DamageType, DamageTakenWindow>? DegenerationDamageTime { get; init; }
    public void SettleDegeneration(double now) =>
        Degeneration.Advance(now, this, movingSeconds ?? ((_, _) => 0), DegenerationDamageTime);

    internal (int Minimum, int Count, double Expiry) DegenerationSource(ChargeType type)
    {
        lock (observationGate)
        {
            if (observed.GetValueOrDefault(Charges.ConversionFlag(type)) != 0) return default;
            var limit = limits[(int)type];
            return (limit.Minimum, State.Effective(type, limit), State.ExpiresAt(type));
        }
    }

    readonly ConcurrentQueue<ChargeEvent> events = new();
    readonly ChargeGains.Timers timers = new();
    readonly Charges.Limits[] limits = [Default, Default, Default];
    readonly int[] applied = new int[3];
    Charges.Shown[] shown => State.Presented;
    readonly Lock observationGate = new();
    long nextObservation, publishedObservation;
    Dictionary<uint, int> observed = [];
    Dictionary<uint, int>? spare;
    bool observedOnce;
    // A minimum can fall while no valid expiry can be stamped. Only allocated until the clock recovers.
    volatile int[]? deferredMinimum;
    IReadOnlyDictionary<uint, int>? lastObservedRef;
    long lastObservedVersion = -1;
    long lastQuantitiesVersion = -1;
    uint lastOwnerLife = uint.MaxValue;
    int lastObservedHeld0 = -1, lastObservedHeld1 = -1, lastObservedHeld2 = -1;
    IReadOnlyList<ChargeGains.Periodic>? lastObservedPeriodics;
    double lastStep = double.NaN;
    // The gained charges as the session last left them (State.Held): a lower count at the next step is a loss someone
    // else made (a skill's State.Lose), which the loss triggers count too.
    readonly int[] expected = new int[3];
    readonly double[] lastLost = [double.NegativeInfinity, double.NegativeInfinity, double.NegativeInfinity];
    readonly bool[] forcePresent = new bool[3];
    readonly double[] holdPresentationUntil = [double.NegativeInfinity, double.NegativeInfinity, double.NegativeInfinity];
    int pendingLife;
    int pendingSelfColdDamage;
    bool pendingSelfShockOnMaximumPower;
    bool enduranceChargeLost;
    int appliedBowArrows;

    static readonly Charges.Limits Default = new(ChargePanelStats.BaseMaximumCharges, 0, Charges.BaseDurationMs);

    /// <summary>When a monster's hit last landed on the player (game clock seconds).</summary>
    public double LastHitAt { get; private set; } = double.NegativeInfinity;

    /// <summary>The type's limits as last observed.</summary>
    public Charges.Limits Limits(ChargeType type)
    {
        lock (observationGate) return limits[(int)type];
    }

    /// <summary>The charges the character has now (the minimum counts).</summary>
    public int Effective(ChargeType type)
    {
        lock (observationGate) return State.Effective(type, limits[(int)type]);
    }

    public void Enqueue(ChargeEvent e) { events.Enqueue(e); Woken?.Invoke(); }

    /// <summary>An event was queued: the ticker steps again if it had stopped.</summary>
    public Action? Woken;
    internal Action<double, double>? OnslaughtFromFrenzy;
    internal Action<ChargeType, int, double>? ShareCharges;
    readonly List<ChargeGains.Gain> rollBuffer = [];
    readonly List<ChargeGains.Rule> skillRuleBuffer = [];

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
            if (Pending || Holds || deferredMinimum is not null) return true;
            var periodics = ChargeGains.PeriodicsFor(Owner);
            for (int i = 0; i < periodics.Count; i++)
                if (Observed(periodics[i].Stat) != 0) return true;
            return false;
        }
    }

    bool Holds => State.Held(ChargeType.Endurance) > 0 || State.Held(ChargeType.Frenzy) > 0 || State.Held(ChargeType.Power) > 0
        || State.Brine.Held > 0;

    // With nothing held the ticker may have left the rate as it last was (TimesCharges): a gain rolled with these stats
    // is timed by their rate. Held charges keep the ticker's, as their deadlines always did.
    void TimeGains(double now, Func<uint, int> stats)
    {
        if (!Holds) State.SetExpiryRate(now, RecipientEffectTime.Rate(3, stats));
    }

    /// <summary>
    /// The character's stats as they are now (<paramref name="stats"/>: by Stats.dat Id): the limits of each type and
    /// the stats the session reads between events (the periodic gains, the gain-to-maximum chances, the duration
    /// stats), kept until the next observation.
    /// </summary>
    public void Observe(IReadOnlyDictionary<uint, int> stats) => Observe(stats, statsVersion: -1);

    public void Observe(IReadOnlyDictionary<uint, int> stats, long statsVersion)
    {
        long qVer = Quantities.Version;
        uint ownerLife = Owner?.PlayerLife ?? 0;
        var periodics = ChargeGains.PeriodicsFor(Owner);
        long ticket;
        lock (observationGate)
        {
            ticket = ++nextObservation;
            if (statsVersion >= 0 && observedOnce && deferredMinimum is null && !Degeneration.Active
                && ReferenceEquals(lastObservedRef, stats)
                && statsVersion == lastObservedVersion && lastQuantitiesVersion == qVer
                && lastOwnerLife == ownerLife && ReferenceEquals(lastObservedPeriodics, periodics)
                && State.Held(ChargeType.Endurance) == lastObservedHeld0
                && State.Held(ChargeType.Frenzy) == lastObservedHeld1
                && State.Held(ChargeType.Power) == lastObservedHeld2)
            {
                // Even a cache hit confirms the current snapshot over an older, unfinished scan.
                publishedObservation = ticket;
                return;
            }
        }
        ObserveCore(stats.GetValueOrDefault, periodics, statsVersion < 0 ? null : stats, statsVersion,
            qVer, ownerLife, ticket);
    }

    public void Observe(Func<uint, int> get) => ObserveProjection(get);

    internal readonly record struct Projection(Charges.Limits Endurance, Charges.Limits Frenzy, Charges.Limits Power,
        int HeldEndurance, int HeldFrenzy, int HeldPower, int Brine);

    // Capture the counts under observationGate before Woken can change them, even for a superseded scan.
    Projection CaptureProjectionLocked(ReadOnlySpan<Charges.Limits> scanned) =>
        new(scanned[0], scanned[1], scanned[2],
            State.Effective(ChargeType.Endurance, scanned[0]),
            State.Effective(ChargeType.Frenzy, scanned[1]),
            State.Effective(ChargeType.Power, scanned[2]),
            Math.Min(State.Brine.Held, Math.Max(0, scanned[0].Maximum)));

    internal Projection ObserveProjection(Func<uint, int> get)
    {
        long ticket;
        lock (observationGate) ticket = ++nextObservation;
        return ObserveCore(get, ChargeGains.PeriodicsFor(Owner), null, -1, 0, 0, ticket);
    }

    Projection ObserveCore(Func<uint, int> get,
        IReadOnlyList<ChargeGains.Periodic> periodics,
        IReadOnlyDictionary<uint, int>? source, long version, long qVer, uint ownerLife, long ticket)
    {
        long lifetime = Degeneration.Lifetime;
        double now = clock?.Invoke() ?? (double.IsNaN(lastStep) ? 0 : lastStep);
        SettleDegeneration(now);
        // A getter can itself observe this session. Each scan owns its scratch buffer until publication.
        Dictionary<uint, int> seen;
        lock (observationGate)
        {
            seen = spare ?? new Dictionary<uint, int>(observed.Count);
            spare = null;
        }
        seen.Clear();
        int Record(uint name) => seen[name] = get(name);
        Span<Charges.Limits> scanned = stackalloc Charges.Limits[3];
        int frenzy = State.Held(ChargeType.Frenzy);
        foreach (var type in Charges.Types)
        {
            Record(Charges.ConversionFlag(type));
            scanned[(int)type] = ChargeMaxima.LimitsOf(type, Record,
                type == ChargeType.Frenzy ? frenzy : State.Held(type));
            Record(ChargeGains.ToMaximumStat(type));
            Record(Charges.MinimumConversionFlag(type));
        }
        if (Degeneration.Active)
            foreach (uint key in PlayerDamageTaken.OverTimeShiftStats) Record(key);
        foreach (var p in periodics) Record(p.Stat);
        foreach (uint name in ChargeTriggers.Observed) Record(name);
        Record(Stat.ChancePctToGainBrineChargeInsteadOfEnduranceCharge);
        Record(Stat.KeystoneQuietMight);
        Record(Stat.KeystoneConduit);
        Record(Stat.EnduranceOnlyConduit);

        bool wake = false;
        Projection projection;
        lock (observationGate)
        {
            // A nested scan or event may have published while a getter ran. Never restore an older
            // snapshot or its cache key. A later scan still in progress can publish when it finishes.
            if (ticket < publishedObservation)
            {
                spare ??= seen;
                return CaptureProjectionLocked(scanned);
            }
            publishedObservation = ticket;
            bool defer = false;
            var pending = deferredMinimum;
            foreach (var type in Charges.Types)
            {
                int i = (int)type;
                var previous = limits[i];
                var next = scanned[i];
                int held = State.Held(type);
                if (type == ChargeType.Frenzy && held != frenzy)
                    next = Charges.LimitsOf(type, seen.GetValueOrDefault, held, next.Maximum);
                uint conversion = Charges.ConversionFlag(type);
                int dropped = Math.Min(next.Maximum, Math.Max(previous.Minimum, pending?[i] ?? 0));
                if (pending is not null) pending[i] = 0;
                if (observedOnce && dropped > next.Minimum && Owner is not { PlayerLife: 0 }
                    && lifetime == Degeneration.Lifetime
                    && (observed.GetValueOrDefault(conversion) != 0) == (seen[conversion] != 0))
                {
                    if (double.IsFinite(now))
                        wake |= PreserveMinimumLocked(type, dropped, ref next, seen, now);
                    else
                    {
                        pending ??= new int[3];
                        pending[i] = dropped;
                        defer = true;
                    }
                }
                scanned[i] = limits[i] = next;
            }
            if (defer && deferredMinimum is null) wake = true;
            deferredMinimum = defer ? pending : null;
            observedOnce = true;
            spare = observed;
            observed = seen;
            lastObservedRef = source;
            lastObservedVersion = version;
            if (source is not null)
            {
                lastQuantitiesVersion = qVer;
                lastOwnerLife = ownerLife;
                lastObservedHeld0 = State.Held(ChargeType.Endurance);
                lastObservedHeld1 = State.Held(ChargeType.Frenzy);
                lastObservedHeld2 = State.Held(ChargeType.Power);
                lastObservedPeriodics = periodics;
            }
            if (BowArrows != 0 && seen.GetValueOrDefault(ChargeTriggers.BowArrowsOnMaximumFrenzy) == 0)
            {
                BowArrows = 0;
                wake = true;
            }
            projection = CaptureProjectionLocked(scanned);
        }
        if (wake) Woken?.Invoke();
        return projection;
    }

    bool PreserveMinimumLocked(ChargeType type, int dropped, ref Charges.Limits limit,
        Dictionary<uint, int> stats, double now)
    {
        int held = State.Held(type);
        if (type == ChargeType.Frenzy && (dropped > held || now >= State.ExpiresAt(type)))
            limit = Charges.LimitsOf(type, stats.GetValueOrDefault, dropped, limit.Maximum);
        if (!State.PreserveDroppedMinimum(type, limit with { Minimum = dropped }, limit, now)) return false;
        // A spend can still be awaiting its loss triggers when the minimum turns into timed charges.
        expected[(int)type] = State.Held(type) + Math.Max(0, expected[(int)type] - held);
        return true;
    }

    // The first valid player update may arrive without another stat rebuild.
    void ResumeMinimums(double now)
    {
        if (deferredMinimum is null) return;
        SettleDegeneration(now);
        lock (observationGate)
        {
            var pending = deferredMinimum;
            deferredMinimum = null;
            if (pending is null || Owner is { PlayerLife: 0 }) return;
            foreach (var type in Charges.Types)
            {
                int i = (int)type;
                if (pending[i] > limits[i].Minimum)
                    PreserveMinimumLocked(type, pending[i], ref limits[i], observed, now);
            }
        }
    }

    int Observed(uint name)
    {
        lock (observationGate) return observed.GetValueOrDefault(name);
    }

    Charges.Limits RefreshLimits(ChargeType type, int held)
    {
        lock (observationGate)
            return limits[(int)type] = ChargeMaxima.LimitsOf(type, observed.GetValueOrDefault, held);
    }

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
        lock (observationGate) deferredMinimum = null;
        LastHitAt = double.NegativeInfinity;
        bool hadHeldBrine = State.Brine.Held > 0;
        bool any = State.Clear();
        if (any && Owner is { } owner) Game.SkillDynamic.MarkChanged(owner,
            (1UL << (int)Game.SkillDynamicKey.ChargeEndurance) | (1UL << (int)Game.SkillDynamicKey.ChargeFrenzy)
            | (1UL << (int)Game.SkillDynamicKey.ChargePower));
        Array.Clear(expected);
        Array.Clear(forcePresent);
        Array.Fill(holdPresentationUntil, double.NegativeInfinity);
        pendingSelfColdDamage = 0;
        pendingSelfShockOnMaximumPower = false;
        enduranceChargeLost = false;
        bool hadBowArrows = BowArrows != 0;
        BowArrows = 0;
        if ((hadHeldBrine || appliedBrine != 0) && Owner is { } player) Game.MarkPlayerStats(player, PlayerStatStep.Sources);
        if (any || hadBowArrows || hadHeldBrine || appliedBrine != 0) Woken?.Invoke();
        return any;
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

    /// <summary>Whether reaching maximum Power Charges queued a 4 s self-shock (Malachai's Loop) since the last call.</summary>
    public bool TakeSelfShockOnMaximumPower()
    {
        bool shocked = pendingSelfShockOnMaximumPower;
        pendingSelfShockOnMaximumPower = false;
        return shocked;
    }

    /// <summary>The additional arrows the next bow attack fires: the Frenzy Charges lost on reaching the maximum
    /// (<see cref="ChargeTriggers.BowArrowsOnMaximumFrenzy"/>). Reaching it again replaces them.</summary>
    public int BowArrows { get; private set; }

    /// <summary>How often <see cref="BowArrows"/> was set: a Barrage settles its volley when it starts and takes no later arrows.</summary>
    internal int BowArrowsGains { get; private set; }

    /// <summary>Whether <see cref="BowArrows"/> changed since the last step: the skill records carry the count.</summary>
    internal bool BowArrowsChanged => BowArrows != appliedBowArrows;

    /// <summary>The bow attack released now fires them.</summary>
    internal int TakeBowArrows()
    {
        int arrows = BowArrows;
        if (arrows == 0) return 0;
        BowArrows = 0;
        Woken?.Invoke();
        return arrows;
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
        List<string>? log = null;
        // A bad clock must not consume queued events, poison the next interval or defer death.
        if (!double.IsFinite(now))
        {
            if (alive) return new(false, []);
            lastStep = double.NaN;
            return new(Die(), []);
        }
        double elapsed = double.IsNaN(lastStep) ? 0 : Math.Max(0, now - lastStep);
        if (double.IsNaN(lastStep) || now > lastStep) lastStep = now;
        if (!alive)
        {
            if (Die()) (log ??= []).Add("charges lost on death");
        }
        else
        {
            ResumeMinimums(now);
            long lifetime = Degeneration.Lifetime;
            if (stats is not null && Pending) TimeGains(now, stats);
            while (stats is not null && lifetime == Degeneration.Lifetime && events.TryDequeue(out var e))
                ApplyEvent(e, now, stats, weapon, rng, ref log, lifetime, activeRules);
            if (!inTown)
                foreach (var gain in timers.Advance(elapsed, Observed, now - LastHitAt <= RecentlySeconds, moving, rng,
                             mineDetonatedRecently, type => now - lastLost[(int)type] <= RecentlySeconds, channelling,
                             ChargeGains.PeriodicsFor(Owner), channellingSpell))
                    Apply(gain, now, rng, ref log);
        }
        return Finish(now, log, rng);
    }

    // An admitted contact resolves only its own events at the original contact time. It never steps periodic/moving
    // timers, drains unrelated queued events, or changes lastStep. Call in the same mutation transaction as the hit.
    public StepResult Admit(double now, IEnumerable<ChargeEvent> accepted, Func<uint, int> stats,
        Func<WeaponProfile> weapon, bool alive, Random rng)
    {
        List<string>? log = null;
        if (!double.IsFinite(now)) return new(false, []);
        if (alive)
        {
            long lifetime = Degeneration.Lifetime;
            TimeGains(now, stats);
            ResumeMinimums(now);
            foreach (var e in accepted) ApplyEvent(e, now, stats, weapon, rng, ref log, lifetime);
        }
        return Finish(now, log, rng);
    }

    // Current presentation can expire/clamp, but cannot integrate already processed time or reset a moving timer.
    public StepResult Refresh(double now) => double.IsFinite(now)
        ? Finish(double.IsNaN(lastStep) ? now : Math.Max(now, lastStep), null)
        : new(false, []);

    /// <summary>Whether a charge of the type is held above the minimum (<c>current_removable_*_charges</c>) and not converted.</summary>
    public bool CanSpend(ChargeType type)
    {
        lock (observationGate) return CanSpendLocked(type);
    }

    bool CanSpendLocked(ChargeType type)
    {
        var current = limits[(int)type];
        return observed.GetValueOrDefault(Charges.ConversionFlag(type)) == 0
            && State.Effective(type, current) > current.Minimum;
    }

    /// <summary>Defers buff/stat presentation for <paramref name="type"/> until <paramref name="until"/> (or
    /// <see cref="ReleasePresentation"/>), so a cooldown-bypass spend does not flush 0x01c2/0x01c1 ahead of 0x01ab.</summary>
    public void HoldPresentation(ChargeType type, double until)
    {
        int i = (int)type;
        if (double.IsFinite(until) && until > holdPresentationUntil[i]) holdPresentationUntil[i] = until;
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
        if (!double.IsFinite(now)) return 0;
        SettleDegeneration(now);
        ResumeMinimums(now);
        int spent;
        lock (observationGate)
        {
            if (State.Held(type) > 0 && now >= State.ExpiresAt(type)) State.Expire(now);
            if (count <= 0 || !CanSpendLocked(type)) return 0;
            var (before, left) = State.Lose(type, count, limits[(int)type]);
            RefreshLimits(type, left);
            spent = before - left;
        }
        // The loss triggers run at the next step, which finds the count lower than it left it (Settle).
        if (spent > 0)
        {
            forcePresent[(int)type] = true;
            Woken?.Invoke();
        }
        return spent;
    }

    void ApplyEvent(ChargeEvent e, double now, Func<uint, int> stats, Func<WeaponProfile> weapon, Random rng, ref List<string>? log,
        long lifetime, ItemEffectRules.ActorActiveRules? activeRules = null)
    {
        if (!double.IsFinite(now) || lifetime != Degeneration.Lifetime) return;
        SettleDegeneration(now);
        // Read event inputs outside the gate too. A partial refresh invalidates the full snapshot's cache key.
        int quiet = stats(Stat.KeystoneQuietMight);
        Span<int> maxima = stackalloc int[3];
        foreach (var type in Charges.Types) maxima[(int)type] = stats(ChargeGains.ToMaximumStat(type));
        int conduit = stats(Stat.KeystoneConduit);
        int enduranceOnly = stats(Stat.EnduranceOnlyConduit);
        int brine = stats(Stat.ChancePctToGainBrineChargeInsteadOfEnduranceCharge);
        uint conversion = Charges.ConversionFlag(ChargeType.Endurance);
        int converted = stats(conversion);
        lock (observationGate)
        {
            publishedObservation = ++nextObservation;
            lastObservedRef = null;
            lastObservedVersion = -1;
            observed[Stat.KeystoneQuietMight] = quiet;
            foreach (var type in Charges.Types) observed[ChargeGains.ToMaximumStat(type)] = maxima[(int)type];
            observed[Stat.KeystoneConduit] = conduit;
            observed[Stat.EnduranceOnlyConduit] = enduranceOnly;
            observed[Stat.ChancePctToGainBrineChargeInsteadOfEnduranceCharge] = brine;
            observed[conversion] = converted;
        }
        if (e is ChargeEvent.WhenHit or ChargeEvent.Hit { Critical: true } or ChargeEvent.TotemCritical)
        {
            lock (Degeneration.Gate)
            {
                if (lifetime != Degeneration.Lifetime) return;
                double until = now + RecentlySeconds;
                if (e is ChargeEvent.WhenHit)
                {
                    LastHitAt = now;
                    Degeneration.HitUntil = Math.Max(ChargeDegeneration.FiniteOrZero(Degeneration.HitUntil), until);
                }
                else Degeneration.CritUntil = Math.Max(ChargeDegeneration.FiniteOrZero(Degeneration.CritUntil), until);
            }
        }
        if (e is ChargeEvent.TotemCritical) return;
        if (e is ChargeEvent.Set set)
        {
            foreach (var type in set.Type is { } only ? [only] : Charges.Types)
            {
                State.Set(type, set.Count, now, Limits(type));
                expected[(int)type] = State.Held(type);   // the /charges command is not a loss
            }
            if (set is { Type: null, Count: 0 }) State.Brine.Clear();
            (log ??= []).Add(set.Type is { } t ? $"{Charges.Name(t)} charges set to {set.Count}" : "charges cleared");
            return;
        }
        if (e is ChargeEvent.Hit { Primary: true, Skill: { } skill }
            && skill(Stat.FrenzyConsumeChargesToOnslaughtForMsPerCharge) is > 0 and var perCharge)
            FrenzyOfOnslaughtHit(now, perCharge, rng, ref log);
        if (e is ChargeEvent.RuleGain ruleGain)
        {
            Apply(ruleGain.Gain, now, rng, ref log);
            return;
        }
        IReadOnlyList<ChargeGains.Rule> rules;
        bool usedSkillBuffer = false;
        try
        {
            if (ItemEffectRules.Enabled && activeRules is not null)
            {
                var eventSkill = e switch
                {
                    ChargeEvent.Hit h => h.Skill,
                    ChargeEvent.Kill k => k.Skill,
                    ChargeEvent.Stun s => s.Skill,
                    _ => null,
                };
                if (eventSkill is null)
                {
                    rules = activeRules.For(e);
                }
                else
                {
                    usedSkillBuffer = true;
                    rules = activeRules.ForWithSkill(e, eventSkill, skillRuleBuffer);
                }
                if (rules.Count == 0
                    && e is not (ChargeEvent.Grant or ChargeEvent.Spend or ChargeEvent.Hit { Primary: true, SkillEffect: "Frenzy" })
                    && !(e is ChargeEvent.SkillUse { Spell: true } && stats(Stat.GainXPowerChargesOnCastingASpell) > 0))
                    return;
            }
            else rules = ItemEffectRules.Enabled ? ItemEffectRules.For(Owner).PlayerCharges(e) : ChargeGains.LegacyRules(e);
            rollBuffer.Clear();
            ChargeGains.RollInto(e, stats, weapon(), rng, rules, rollBuffer);
            for (int i = 0; i < rollBuffer.Count; i++) Apply(rollBuffer[i], now, rng, ref log);
        }
        finally
        {
            if (usedSkillBuffer) skillRuleBuffer.Clear();
        }
    }

    void FrenzyOfOnslaughtHit(double now, int perCharge, Random rng, ref List<string>? log)
    {
        const ChargeType frenzy = ChargeType.Frenzy;
        if (State.Held(frenzy) > 0 && now >= State.ExpiresAt(frenzy))
        {
            ExpireCharges(now, ref log);
            Settle(now, rng, ref log);
        }
        var limit = Limits(frenzy);
        int held = Effective(frenzy);
        int removable = !Converted(frenzy) && now < State.ExpiresAt(frenzy) && held >= limit.Maximum
            ? Math.Max(0, held - limit.Minimum) : 0;
        if (removable == 0)
        {
            Apply(new(frenzy, 1, "Frenzy of Onslaught hit"), now, rng, ref log);
            return;
        }
        Apply(new(frenzy, -removable, "Frenzy of Onslaught"), now, rng, ref log);
        OnslaughtFromFrenzy?.Invoke(now, (double)perCharge * removable / 1000);
    }

    void ExpireCharges(double now, ref List<string>? log)
    {
        foreach (var type in State.Expire(now)) (log ??= []).Add($"{Charges.Name(type)} charges expired");
    }

    StepResult Finish(double now, List<string>? log, Random? rng = null)
    {
        SettleDegeneration(now);
        ResumeMinimums(now);
        ExpireCharges(now, ref log);
        foreach (var type in Charges.Types)
        {
            var limit = Limits(type);
            if (State.Clamp(type, limit))
                (log ??= []).Add($"{Charges.Name(type)} charges down to the maximum {limit.Maximum}");
        }
        Settle(now, rng ?? Random.Shared, ref log);
        bool changed = (log is not null ? SettleBrine(now, log) : SettleBrineIfAny(now, ref log)) | BowArrowsChanged;
        appliedBowArrows = BowArrows;
        foreach (var type in Charges.Types)
        {
            int count = Effective(type);
            if (count != applied[(int)type])
            {
                applied[(int)type] = count;
                changed = true;
                if (Owner is { } owner) Game.MarkChargeDynamicChanged(owner, type);
            }
        }
        return new(changed, (IReadOnlyList<string>?)log ?? []);
    }

    bool SettleBrineIfAny(double now, ref List<string>? log)
    {
        if (State.Brine.Held == 0 && appliedBrine == 0) return false;
        log ??= [];
        return SettleBrine(now, log);
    }

    // The charges lost since the session last left them (expiry, a lower maximum, a skill that consumed them outside the
    // session, Phase Run's or Immortal Call's State.Lose), each type's loss once, with its triggers.
    void Settle(double now, Random rng, ref List<string>? log)
    {
        foreach (var type in Charges.Types)
        {
            int held = State.Held(type);
            if (held < expected[(int)type]) Lost(type, expected[(int)type] - held, now, rng, ref log);
            expected[(int)type] = State.Held(type);
        }
    }

    // Lost charges (not death): "recently" and the loss triggers (ChargeTriggers.OnLoss).
    void Lost(ChargeType type, int count, double now, Random rng, ref List<string>? log)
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
                (log ??= []).Add($"{trigger.Source}: {trigger.Life} Life for {count} {Charges.Name(type)} charge(s) lost");
            }
            if (trigger.Gain is { } gain) Apply(gain, now, rng, ref log);
        }
    }

    // Only Frenzy duration depends on the number held after the roll. Freeze its modifiers, not that count.
    readonly record struct FrenzyTiming(int Increased, int PerCharge)
    {
        public int Get(uint stat) => stat switch
        {
            Stat.BaseFrenzyChargeDurationPlusPct => Increased,
            Stat.FrenzyChargeDurationPlusPctPerFrenzyCharge => PerCharge,
            _ => 0,
        };
    }

    readonly record struct GainInputs(Charges.Limits Limit, int Held, int MaximumChance, int BrineChance,
        bool Converted, bool Blocked, int Cold, bool Shock, FrenzyTiming Timing, ChargeTriggers.MaximumEffects Effects);

    GainInputs ReadGain(ChargeType type)
    {
        lock (observationGate)
        {
            Func<uint, int> get = observed.GetValueOrDefault;
            if (ChargeTriggers.CannotGain(type, get)) return default(GainInputs) with { Blocked = true };
            var limit = limits[(int)type];
            FrenzyTiming timing = default;
            if (type == ChargeType.Frenzy)
            {
                int per = get(Stat.FrenzyChargeDurationPlusPctPerFrenzyCharge);
                if (per != 0)
                    timing = new(get(Stat.ChargeDurationPlusPct) + get(Stat.BaseChargeDurationPlusPct)
                        + get(Stat.BaseFrenzyChargeDurationPlusPct), per);
            }
            return new(limit, State.Effective(type, limit), get(ChargeGains.ToMaximumStat(type)),
                type == ChargeType.Endurance ? get(Stat.ChancePctToGainBrineChargeInsteadOfEnduranceCharge) : 0,
                get(Charges.ConversionFlag(type)) != 0, false,
                type == ChargeType.Power ? get(ChargeTriggers.ColdDamageOnMaximumPower) : 0,
                type == ChargeType.Power && get(ChargeTriggers.ShockOnMaximumPower) != 0,
                timing, ChargeTriggers.ReadMaximum(type, get));
        }
    }

    // Removing the bow cancels both sides. Never spend a new minimum or replace a pending volley with zero.
    void ConvertFrenzyToArrows(double now, ref List<string>? log)
    {
        const ChargeType type = ChargeType.Frenzy;
        const int i = (int)type;
        int before, left;
        lock (observationGate)
        {
            if (observed.GetValueOrDefault(ChargeTriggers.BowArrowsOnMaximumFrenzy) == 0
                || observed.GetValueOrDefault(Charges.ConversionFlag(type)) != 0) return;
            var limit = limits[i];
            if (State.Effective(type, limit) <= limit.Minimum) return;
            (before, left) = State.Lose(type, int.MaxValue, limit);
            expected[i] = State.Held(type);
            lastLost[i] = now;
            RefreshLimits(type, left);
            BowArrows = before - left;
            BowArrowsGains++;
        }
        (log ??= []).Add($"{ChargeTriggers.LoseAll(type).Source}: frenzy charges {before} -> {left}");
    }

    void Apply(ChargeGains.Gain gain, double now, Random rng, ref List<string>? log)
    {
        if (gain is { Type: ChargeType.Frenzy, Count: > 0 } && Observed(Stat.KeystoneQuietMight) != 0)
            gain = gain with { Type = ChargeType.Power };
        if (gain.Count != 0 && State.Held(gain.Type) > 0 && now >= State.ExpiresAt(gain.Type))
        {
            ExpireCharges(now, ref log);
            Settle(now, rng, ref log);
        }
        if (gain.Count < 0)
        {
            // A per-second loss (Replica Fragility, Replica Pacifism, Replica Powerlessness), a consumption (Discharge) or
            // a "lose all" stat (Gain.All: every charge above the minimum).
            var current = Limits(gain.Type);
            var (lost, left) = State.Lose(gain.Type, gain.Count == ChargeGains.Gain.All ? int.MaxValue : -gain.Count, current);
            var remaining = RefreshLimits(gain.Type, left);
            (log ??= []).Add($"{gain.Source}: {Charges.Name(gain.Type)} charges {lost} -> {left}/{remaining.Maximum}");
            Lost(gain.Type, expected[(int)gain.Type] - State.Held(gain.Type), now, rng, ref log);
            return;
        }
        // A loss made outside the session since it last settled counts before this gain hides it.
        if (State.Held(gain.Type) < expected[(int)gain.Type])
            Lost(gain.Type, expected[(int)gain.Type] - State.Held(gain.Type), now, rng, ref log);
        // Expiry and loss can re-enter Observe. Read the gain only after those callbacks have settled.
        var inputs = ReadGain(gain.Type);
        if (inputs.Blocked)
        {
            (log ??= []).Add($"{gain.Source}: cannot gain {Charges.Name(gain.Type)} charges");
            return;
        }
        bool toMaximum = gain.ToMaximum || ChargeGains.Rolls(inputs.MaximumChance, rng);
        if (gain.Type == ChargeType.Endurance && TakeBrine(gain, inputs, toMaximum, now, rng, ref log)) return;
        var l = inputs.Limit;
        int before, now2;
        Charges.Limits timed;
        lock (observationGate)
        {
            // A minimum can drop during RNG and leave timed charges. Size this gain from the actual commit count.
            timed = l;
            if (gain.DurationMs is int ms) timed = l with { DurationMs = Math.Max(0, ms) };
            else if (inputs.Timing.PerCharge != 0)
            {
                int after = toMaximum ? l.Maximum
                    : (int)Math.Min(l.Maximum, (long)State.Effective(gain.Type, l) + gain.Count);
                int duration = Charges.LimitsOf(gain.Type, inputs.Timing.Get, after, l.Maximum).DurationMs;
                timed = l with { DurationMs = duration };
            }
            if (timed.DurationMs <= 0)
            {
                (log ??= []).Add($"{gain.Source}: {Charges.Label(gain.Type, inputs.Converted)} charges last 0 s");
                return;
            }
            (before, now2) = State.Gain(gain.Type, gain.Count, now, timed, toMaximum);
            expected[(int)gain.Type] = State.Held(gain.Type);
            if (gain.Type == ChargeType.Frenzy
                && observed.GetValueOrDefault(Stat.FrenzyChargeDurationPlusPctPerFrenzyCharge) != 0)
            {
                ref var live = ref limits[(int)gain.Type];
                live = Charges.LimitsOf(gain.Type, observed.GetValueOrDefault, State.Held(gain.Type), live.Maximum);
            }
        }
        // A successful gain refreshes the type even at its cap. Minimums, direct sets and converted charges
        // cannot manufacture a standard-charge gain history.
        if (gain.Count > 0 && l.Maximum > 0 && !inputs.Converted)
        {
            gained?.Invoke(gain.Type, now);
            if (!gain.Shared && now2 > l.Minimum)
                ShareCharges?.Invoke(gain.Type, Math.Max(1, now2 - before), now);
        }
        (log ??= []).Add($"{gain.Source}: {Charges.Label(gain.Type, inputs.Converted)} charges " +
            $"{before} -> {now2}/{l.Maximum}" +
            (toMaximum ? " (to maximum)" : "") + $", {timed.DurationMs / 1000.0:0.###} s");
        // "On reaching maximum" (Tulfall, Malachai's Loop, The Eternal Apple, The Gluttonous Tide): only the gain that reaches it.
        if (before < l.Maximum && now2 >= l.Maximum && !inputs.Converted)
        {
            if (inputs.Cold is int selfCold and > 0)
            {
                pendingSelfColdDamage = ActorScale.Saturate((long)pendingSelfColdDamage + selfCold);
                (log ??= []).Add($"self_cold_damage_on_reaching_maximum_power_charges: {selfCold} Cold damage on reaching maximum Power Charges");
            }
            if (inputs.Shock)
            {
                pendingSelfShockOnMaximumPower = true;
                (log ??= []).Add("shocked_for_4_seconds_on_reaching_maximum_power_charges: Shocked for 4 s on reaching maximum Power Charges");
            }
            if (inputs.Effects.GainFrenzy) Apply(ChargeTriggers.GainFrenzy(), now, rng, ref log);
            if (inputs.Effects.LoseAll) Apply(ChargeTriggers.LoseAll(gain.Type), now, rng, ref log);
            if (inputs.Effects.BowArrows) ConvertFrenzyToArrows(now, ref log);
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
        if (!double.IsFinite(now)) return changes;
        foreach (var type in Charges.Types)
        {
            int i = (int)type;
            if (!resend && PresentationHeld(type, now)) continue;
            int count;
            bool timed, converted;
            double expires;
            lock (observationGate)
            {
                count = State.Effective(type, limits[i]);
                timed = State.Held(type) > limits[i].Minimum;
                converted = observed.GetValueOrDefault(Charges.ConversionFlag(type)) != 0;
                expires = timed ? State.ExpiresAt(type) : double.PositiveInfinity;
            }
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

    /// <summary>Forgets the buffs sent (a new player object or post-reload session has none).</summary>
    public void ForgetShown() => State.ForgetPresented();
}
