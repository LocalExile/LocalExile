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
            if (ReadLocked(Charges.ConversionFlag(type)) != 0) return default;
            var limit = limits[(int)type];
            return (limit.Minimum, State.Effective(type, limit), State.ExpiresAt(type));
        }
    }

    readonly ConcurrentQueue<ChargeEvent> events = new();
    readonly ChargeGains.Timers timers = new();
    readonly Charges.Limits[] limits = [Default, Default, Default];
    readonly int[] applied = new int[3];
    Charges.Shown[] shown => State.Presented;
    // Peers can preserve a dropped minimum or clear a volley during observation. Commit owner
    // mutations under the same gate, never calling out to the player, rolls or other sessions inside it.
    readonly Lock observationGate = new();
    internal Lock StateGate => observationGate;
    long nextObservation, publishedObservation;
    // An owner callback may span death and revival. Carry this generation through nested triggers.
    long resets;
    internal long ResetGeneration => Volatile.Read(ref resets);
    bool Current(long generation) => generation == ResetGeneration && Owner is not { PlayerLife: 0 };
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
    // A spend can precede settlement. A new minimum plus the losses still owed can exceed Int32.
    readonly long[] expected = new long[3];
    readonly double[] lastLost = [double.NegativeInfinity, double.NegativeInfinity, double.NegativeInfinity];
    readonly bool[] forcePresent = new bool[3];
    readonly double[] holdPresentationUntil = [double.NegativeInfinity, double.NegativeInfinity, double.NegativeInfinity];
    int pendingLife;
    int pendingSelfColdDamage;
    bool pendingSelfShockOnMaximumPower;
    bool enduranceChargeLost;
    int bowArrows;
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
    /// a held charge follows the rate, or a queued event, pending loss or periodic stat can grant a timed charge.
    /// Otherwise a step can gain or expire nothing, and the rate costs a full stat build 20
    /// times a second for nothing. A gain rolled outside the ticker (a projectile hit's own <see cref="Step"/>, an
    /// accepted hit's <c>Admit</c>) comes with the character's stats: <see cref="TimeGains"/> takes the rate
    /// from those.
    /// </summary>
    public bool TimesCharges
    {
        get
        {
            lock (observationGate)
            {
                if (Pending || Holds || deferredMinimum is not null) return true;
                // With none held, any count left by the previous step is a loss still to settle.
                if (expected[0] > 0 || expected[1] > 0 || expected[2] > 0) return true;
            }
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
    void TimeGains(double now, Func<uint, int> stats, long generation)
    {
        lock (observationGate)
            if (!Current(generation) || Holds) return;
        double rate = RecipientEffectTime.Rate(3, stats);
        lock (observationGate)
            if (Current(generation) && !Holds) State.SetExpiryRate(now, rate);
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
                // Keep a loss incurred before a minimum change, without counting the change itself.
                if (previous.Minimum != next.Minimum && expected[i] > held)
                {
                    long owed = Math.Max(0, expected[i] - Math.Max(held, previous.Minimum));
                    expected[i] = owed == 0 ? held : Math.Max(held, next.Minimum) + owed;
                }
                int dropped = Math.Min(next.Maximum, Math.Max(previous.Minimum, pending?[i] ?? 0));
                if (pending is not null) pending[i] = 0;
                if (observedOnce && dropped > next.Minimum && Owner is not { PlayerLife: 0 }
                    && lifetime == Degeneration.Lifetime
                    && (ReadLocked(conversion) != 0) == (seen[conversion] != 0))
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
        int i = (int)type;
        expected[i] = State.Held(type) + Math.Max(0, expected[i] - Math.Max(held, limit.Minimum));
        return true;
    }

    // The first valid player update may arrive without another stat rebuild.
    void ResumeMinimums(double now, long generation)
    {
        if (deferredMinimum is null || generation != ResetGeneration) return;
        SettleDegeneration(now);
        lock (observationGate)
        {
            if (generation != ResetGeneration) return;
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
        lock (observationGate) return ReadLocked(name);
    }

    // The dictionaries swap on publication. Cache the getter on the session, never on one dictionary.
    Func<uint, int>? readObserved;
    int ReadLocked(uint name) => observed.GetValueOrDefault(name);
    Func<uint, int> GetterLocked => readObserved ??= ReadLocked;

    Charges.Limits RefreshLimitsLocked(ChargeType type) =>
        limits[(int)type] = ChargeMaxima.LimitsOf(type, GetterLocked, State.Held(type));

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
        bool hadBrine, hadBowArrows, any;
        lock (observationGate)
        {
            // A scan started before death must not turn the old minimum into timed charges afterwards.
            publishedObservation = ++nextObservation;
            observedOnce = false;
            deferredMinimum = null;
            lastObservedRef = null;
            Interlocked.Increment(ref resets);
            hadBrine = State.Brine.Held > 0 || appliedBrine != 0;
            any = State.Clear();
            Array.Clear(expected);
            pendingSelfColdDamage = pendingLife = 0;
            pendingSelfShockOnMaximumPower = enduranceChargeLost = false;
            hadBowArrows = BowArrows != 0;
            BowArrows = 0;
        }
        if (any && Owner is { } owner) Game.SkillDynamic.MarkChanged(owner,
            (1UL << (int)Game.SkillDynamicKey.ChargeEndurance) | (1UL << (int)Game.SkillDynamicKey.ChargeFrenzy)
            | (1UL << (int)Game.SkillDynamicKey.ChargePower));
        Array.Clear(forcePresent);
        Array.Fill(holdPresentationUntil, double.NegativeInfinity);
        if ((any || hadBrine) && Owner is { } player) Game.MarkPlayerStats(player, PlayerStatStep.Sources);
        if (any || hadBowArrows || hadBrine) Woken?.Invoke();
        return any;
    }

    /// <summary>When a charge of the type was last lost (game clock seconds; −∞: never). Death is not a loss.</summary>
    public double LastLost(ChargeType type) { lock (observationGate) return lastLost[(int)type]; }

    internal bool TakeEnduranceChargeLoss()
    {
        lock (observationGate)
        {
            bool lost = enduranceChargeLost;
            enduranceChargeLost = false;
            return lost;
        }
    }

    /// <summary>The Life the loss triggers granted since the last call ("Gain X Life when you lose an Endurance
    /// Charge"), for the Gateway to recover.</summary>
    public int TakeLifeGained()
    {
        lock (observationGate)
        {
            int life = pendingLife;
            pendingLife = 0;
            return life;
        }
    }

    /// <summary>The Cold damage queued on reaching maximum Power Charges (Replica Tulfall) since the last call.</summary>
    public int TakeSelfColdDamage()
    {
        lock (observationGate)
        {
            int cold = pendingSelfColdDamage;
            pendingSelfColdDamage = 0;
            return cold;
        }
    }

    /// <summary>Whether reaching maximum Power Charges queued a 4 s self-shock (Malachai's Loop) since the last call.</summary>
    public bool TakeSelfShockOnMaximumPower()
    {
        lock (observationGate)
        {
            bool shocked = pendingSelfShockOnMaximumPower;
            pendingSelfShockOnMaximumPower = false;
            return shocked;
        }
    }

    /// <summary>The additional arrows the next bow attack fires: the Frenzy Charges lost on reaching the maximum
    /// (<see cref="ChargeTriggers.BowArrowsOnMaximumFrenzy"/>). Reaching it again replaces them.</summary>
    public int BowArrows
    {
        get { lock (observationGate) return bowArrows; }
        private set => bowArrows = value;
    }

    /// <summary>How often <see cref="BowArrows"/> was set: a Barrage settles its volley when it starts and takes no later arrows.</summary>
    internal int BowArrowsGains
    {
        get { lock (observationGate) return bowArrowsGains; }
    }
    int bowArrowsGains;

    internal (int Arrows, int Gains) ReadBowArrows()
    {
        lock (observationGate) return (bowArrows, bowArrowsGains);
    }

    /// <summary>Whether <see cref="BowArrows"/> changed since the last step: the skill records carry the count.</summary>
    internal bool BowArrowsChanged
    {
        get { lock (observationGate) return bowArrows != appliedBowArrows; }
    }

    /// <summary>The bow attack released now fires them.</summary>
    internal int TakeBowArrows() => TakeCurrentArrows(null, 0);

    internal int TakeCurrentArrows(int? gains, int counted)
    {
        int arrows;
        lock (observationGate)
        {
            if (gains.HasValue && gains != bowArrowsGains) return counted;
            arrows = BowArrows;
            if (arrows == 0) return 0;
            BowArrows = 0;
        }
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
        long generation = ResetGeneration;
        if (!alive)
        {
            if (Die()) (log ??= []).Add("charges lost on death");
            generation = ResetGeneration;
        }
        else
        {
            ResumeMinimums(now, generation);
            long lifetime = Degeneration.Lifetime;
            if (stats is not null && Pending) TimeGains(now, stats, generation);
            while (stats is not null && Current(generation) && lifetime == Degeneration.Lifetime
                && events.TryDequeue(out var e))
                ApplyEvent(e, now, stats, weapon, rng, ref log, generation, lifetime, activeRules);
            if (!inTown && Current(generation))
                foreach (var gain in timers.Advance(elapsed, Observed, now - LastHitAt <= RecentlySeconds, moving, rng,
                             mineDetonatedRecently, type => now - LastLost(type) <= RecentlySeconds, channelling,
                             ChargeGains.PeriodicsFor(Owner), channellingSpell))
                    Apply(gain, now, rng, ref log, generation);
        }
        return Finish(now, log, generation, rng);
    }

    // An admitted contact resolves only its own events at the original contact time. It never steps periodic/moving
    // timers, drains unrelated queued events, or changes lastStep. Call in the same mutation transaction as the hit.
    public StepResult Admit(double now, IEnumerable<ChargeEvent> accepted, Func<uint, int> stats,
        Func<WeaponProfile> weapon, bool alive, Random rng) =>
        Admit(now, accepted, stats, weapon, alive, rng, ResetGeneration);

    // A caller that already captured charges must not restart its operation after death and revival.
    internal StepResult Admit(double now, IEnumerable<ChargeEvent> accepted, Func<uint, int> stats,
        Func<WeaponProfile> weapon, bool alive, Random rng, long generation)
    {
        List<string>? log = null;
        if (!double.IsFinite(now)) return new(false, []);
        if (alive)
        {
            if (!Current(generation)) return new(false, []);
            long lifetime = Degeneration.Lifetime;
            TimeGains(now, stats, generation);
            if (!Current(generation)) return new(false, []);
            ResumeMinimums(now, generation);
            if (!Current(generation)) return new(false, []);
            foreach (var e in accepted)
            {
                if (!Current(generation)) return new(false, []);
                ApplyEvent(e, now, stats, weapon, rng, ref log, generation, lifetime);
            }
        }
        return Finish(now, log, generation, rng);
    }

    // Current presentation can expire/clamp, but cannot integrate already processed time or reset a moving timer.
    public StepResult Refresh(double now) => Refresh(now, ResetGeneration);

    internal StepResult Refresh(double now, long generation) => double.IsFinite(now)
        ? Finish(double.IsNaN(lastStep) ? now : Math.Max(now, lastStep), null, generation) : new(false, []);

    /// <summary>Whether a charge of the type is held above the minimum (<c>current_removable_*_charges</c>) and not converted.</summary>
    public bool CanSpend(ChargeType type)
    {
        lock (observationGate) return CanSpendLocked(type);
    }

    // Like a skill's direct State.Lose, leave the loss triggers for the next settlement.
    internal int SkillCharges(ChargeType type, bool consume, int maximum = int.MaxValue)
    {
        lock (observationGate)
        {
            if (!CanSpendLocked(type)) return 0;
            var limit = limits[(int)type];
            int count = Math.Min(maximum, State.Effective(type, limit) - limit.Minimum);
            if (consume) State.Lose(type, count, limit);
            return count;
        }
    }

    bool CanSpendLocked(ChargeType type)
    {
        var current = limits[(int)type];
        return ReadLocked(Charges.ConversionFlag(type)) == 0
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
        long generation = ResetGeneration;
        SettleDegeneration(now);
        ResumeMinimums(now, generation);
        int spent = 0;
        bool expired;
        lock (observationGate)
        {
            if (!Current(generation)) return 0;
            expired = State.Held(type) > 0 && now >= State.ExpiresAt(type);
            if (expired) State.Expire(now);
            else if (count > 0 && CanSpendLocked(type))
            {
                var (before, left) = State.Lose(type, count, limits[(int)type]);
                RefreshLimitsLocked(type);
                spent = before - left;
            }
        }
        // Expiry can also remove other types. Settle their losses even when the spend failed.
        if (spent > 0) forcePresent[(int)type] = true;
        if (expired || spent > 0) Woken?.Invoke();
        return spent;
    }

    void ApplyEvent(ChargeEvent e, double now, Func<uint, int> stats, Func<WeaponProfile> weapon, Random rng, ref List<string>? log,
        long generation, long lifetime, ItemEffectRules.ActorActiveRules? activeRules = null)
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
            if (!Current(generation)) return;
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
            lock (observationGate)
            {
                if (!Current(generation)) return;
                foreach (var type in set.Type is { } only ? [only] : Charges.Types)
                {
                    State.Set(type, set.Count, now, limits[(int)type]);
                    expected[(int)type] = State.Held(type);   // the /charges command is not a loss
                }
                if (set is { Type: null, Count: 0 }) State.Brine.Clear();
            }
            (log ??= []).Add(set.Type is { } t ? $"{Charges.Name(t)} charges set to {set.Count}" : "charges cleared");
            return;
        }
        if (e is ChargeEvent.Hit { Primary: true, Skill: { } skill }
            && skill(Stat.FrenzyConsumeChargesToOnslaughtForMsPerCharge) is > 0 and var perCharge)
            FrenzyOfOnslaughtHit(now, perCharge, rng, ref log, generation);
        if (e is ChargeEvent.RuleGain ruleGain)
        {
            Apply(ruleGain.Gain, now, rng, ref log, generation);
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
            for (int i = 0; i < rollBuffer.Count; i++) Apply(rollBuffer[i], now, rng, ref log, generation);
        }
        finally
        {
            if (usedSkillBuffer) skillRuleBuffer.Clear();
        }
    }

    void FrenzyOfOnslaughtHit(double now, int perCharge, Random rng, ref List<string>? log, long generation)
    {
        const ChargeType frenzy = ChargeType.Frenzy;
        ExpireBeforeGain(frenzy, now, rng, ref log, generation);
        int removable, held, left, maximum;
        lock (observationGate)
        {
            if (!Current(generation)) return;
            var limit = limits[(int)frenzy];
            maximum = limit.Maximum;
            held = State.Effective(frenzy, limit);
            removable = CanSpendLocked(frenzy) && now < State.ExpiresAt(frenzy) && held >= maximum
                ? held - limit.Minimum : 0;
            left = held;
            if (removable > 0)
            {
                (_, left) = State.Lose(frenzy, removable, limit);
                maximum = FinishFrenzySpendLocked(now);
            }
        }
        if (removable == 0)
        {
            Apply(new(frenzy, 1, "Frenzy of Onslaught hit"), now, rng, ref log, generation);
            return;
        }
        (log ??= []).Add($"Frenzy of Onslaught: frenzy charges {held} -> {left}/{maximum}");
        if (Current(generation)) OnslaughtFromFrenzy?.Invoke(now, (double)perCharge * removable / 1000);
    }

    void ExpireBeforeGain(ChargeType type, double now, Random rng, ref List<string>? log, long generation)
    {
        lock (observationGate)
        {
            if (!Current(generation) || State.Held(type) == 0 || now < State.ExpiresAt(type)) return;
            ExpireCharges(now, ref log);
        }
        Settle(now, rng, ref log, generation);
    }

    void ExpireCharges(double now, ref List<string>? log)
    {
        foreach (var type in State.Expire(now)) (log ??= []).Add($"{Charges.Name(type)} charges expired");
    }

    StepResult Finish(double now, List<string>? log, long generation, Random? rng = null)
    {
        if (generation != ResetGeneration) return new(false, []);
        SettleDegeneration(now);
        ResumeMinimums(now, generation);
        lock (observationGate)
        {
            if (generation != ResetGeneration) return new(false, []);
            ExpireCharges(now, ref log);
            foreach (var type in Charges.Types)
            {
                var limit = limits[(int)type];
                if (State.Clamp(type, limit))
                    (log ??= []).Add($"{Charges.Name(type)} charges down to the maximum {limit.Maximum}");
            }
        }
        Settle(now, rng ?? Random.Shared, ref log, generation);
        bool changed, brineChanged;
        int dirty = 0;
        lock (observationGate)
        {
            if (generation != ResetGeneration) return new(false, []);
            brineChanged = log is not null ? SettleBrine(now, log) : SettleBrineIfAny(now, ref log);
            changed = brineChanged || BowArrowsChanged;
            appliedBowArrows = BowArrows;
            foreach (var type in Charges.Types)
            {
                int i = (int)type;
                int count = State.Effective(type, limits[i]);
                if (count == applied[i]) continue;
                applied[i] = count;
                dirty |= 1 << i;
            }
        }
        if (Owner is { } player)
        {
            // WithChargesInPlace folds the counts and their bonuses into the player's raw sources.
            if (brineChanged || dirty != 0) Game.MarkPlayerStats(player, PlayerStatStep.Sources);
            if (dirty != 0)
                foreach (var type in Charges.Types)
                    if ((dirty & (1 << (int)type)) != 0) Game.MarkChargeDynamicChanged(player, type);
        }
        return new(changed || dirty != 0, (IReadOnlyList<string>?)log ?? []);
    }

    bool SettleBrineIfAny(double now, ref List<string>? log)
    {
        if (State.Brine.Held == 0 && appliedBrine == 0) return false;
        log ??= [];
        return SettleBrine(now, log);
    }

    // The charges lost since the session last left them (expiry, a lower maximum, a skill that consumed them outside the
    // session, Phase Run's or Immortal Call's State.Lose), each type's loss once, with its triggers.
    void Settle(double now, Random rng, ref List<string>? log, long generation)
    {
        foreach (var type in Charges.Types)
        {
            int count;
            lock (observationGate)
            {
                if (!Current(generation)) return;
                count = ClaimLossLocked(type, now);
            }
            RunLossTriggers(type, count, now, rng, ref log, generation);
        }
    }

    // Publish the new count and loss time together. A callback can spend again, so never reset
    // expected after running it.
    int ClaimLossLocked(ChargeType type, double now)
    {
        int i = (int)type;
        int held = State.Held(type);
        // A minimum is effective even after all timed stacks have expired or been consumed.
        long count = expected[i] - Math.Max(held, limits[i].Minimum);
        expected[i] = held;
        if (count <= 0) return 0;
        lastLost[i] = now;
        if (ReadLocked(Charges.ConversionFlag(type)) != 0) return 0;
        if (type == ChargeType.Endurance) enduranceChargeLost = true;
        return (int)Math.Min(count, int.MaxValue);
    }

    void RunLossTriggers(ChargeType type, int count, double now, Random rng, ref List<string>? log, long generation)
    {
        if (count <= 0) return;
        foreach (var trigger in ChargeTriggers.OnLoss(type, count, Observed))
        {
            if (trigger.Life > 0)
            {
                lock (observationGate)
                {
                    if (!Current(generation)) return;
                    pendingLife += trigger.Life;
                }
                (log ??= []).Add($"{trigger.Source}: {trigger.Life} Life for {count} {Charges.Name(type)} charge(s) lost");
            }
            if (trigger.Gain is { } gain) Apply(gain, now, rng, ref log, generation);
        }
    }

    // Only Frenzy duration depends on the number held after the roll. Freeze its modifiers, not that count.
    sealed class FrenzyTiming(int increased, int perCharge)
    {
        public int Increased => increased;
        public int PerCharge => perCharge;
        Func<uint, int>? getter;
        public Func<uint, int> Getter => getter ??= Get;

        int Get(uint stat) => stat switch
        {
            Stat.BaseFrenzyChargeDurationPlusPct => increased,
            Stat.FrenzyChargeDurationPlusPctPerFrenzyCharge => perCharge,
            _ => 0,
        };
    }

    // Reuse immutable modifiers across rolls. An in-flight roll retains its own reference on a stat change.
    FrenzyTiming? frenzyTiming;

    readonly record struct GainInputs(Charges.Limits Limit, int MaximumChance, int BrineChance,
        bool Converted, bool Blocked, int Cold, bool Shock, FrenzyTiming? Timing,
        ChargeTriggers.MaximumEffects Effects);

    GainInputs ReadGainLocked(ChargeType type)
    {
        var get = GetterLocked;
        if (ChargeTriggers.CannotGain(type, get)) return default(GainInputs) with { Blocked = true };
        var limit = limits[(int)type];
        FrenzyTiming? timing = null;
        if (type == ChargeType.Frenzy)
        {
            int per = get(Stat.FrenzyChargeDurationPlusPctPerFrenzyCharge);
            if (per != 0)
            {
                int increased = get(Stat.ChargeDurationPlusPct) + get(Stat.BaseChargeDurationPlusPct)
                    + get(Stat.BaseFrenzyChargeDurationPlusPct);
                if (frenzyTiming?.PerCharge != per || frenzyTiming.Increased != increased)
                    frenzyTiming = new(increased, per);
                timing = frenzyTiming;
            }
        }
        return new(limit, get(ChargeGains.ToMaximumStat(type)),
            type == ChargeType.Endurance ? get(Stat.ChancePctToGainBrineChargeInsteadOfEnduranceCharge) : 0,
            get(Charges.ConversionFlag(type)) != 0, false,
            type == ChargeType.Power ? get(ChargeTriggers.ColdDamageOnMaximumPower) : 0,
            type == ChargeType.Power && get(ChargeTriggers.ShockOnMaximumPower) != 0,
            timing, ChargeTriggers.ReadMaximum(type, get));
    }

    // Expiry and loss callbacks can redirect the grant or spend the new target again.
    // Settle outside the gate, then read the destination and its modifiers together.
    bool SelectGain(ref ChargeGains.Gain gain, bool fromFrenzy, double now, Random rng,
        ref List<string>? log, long generation, out GainInputs inputs)
    {
        inputs = default;
        const int maxSettlements = 4;
        for (int pass = 0; ; pass++)
        {
            ChargeType type;
            int count = 0;
            bool expired;
            lock (observationGate)
            {
                if (!Current(generation)) return false;
                type = fromFrenzy && ReadLocked(Stat.KeystoneQuietMight) != 0
                    ? ChargeType.Power : gain.Type;
                int held = State.Held(type);
                expired = gain.Count != 0 && held > 0 && now >= State.ExpiresAt(type);
                if (!expired && expected[(int)type] <= Math.Max(held, limits[(int)type].Minimum))
                {
                    expected[(int)type] = held;
                    gain = gain with { Type = type };
                    inputs = ReadGainLocked(type);
                    return true;
                }
                // Never spin or overwrite an unsettled loss if callbacks keep changing the target.
                if (pass == maxSettlements) break;
                if (expired) ExpireCharges(now, ref log);
                else count = ClaimLossLocked(type, now);
            }
            if (expired) Settle(now, rng, ref log, generation);
            else RunLossTriggers(type, count, now, rng, ref log, generation);
        }
        (log ??= []).Add($"{gain.Source}: skipped gain after repeated charge losses or expiries during settlement");
        return false;
    }

    // Frenzy has no loss trigger beyond the recent-loss clock. Keep the count, duration and clock together.
    int FinishFrenzySpendLocked(double now)
    {
        const ChargeType type = ChargeType.Frenzy;
        expected[(int)type] = State.Held(type);
        lastLost[(int)type] = now;
        return RefreshLimitsLocked(type).Maximum;
    }

    // A roll can cross a peer observation. Enforce live bounds without combining an old successful
    // roll with a larger cap from a configuration that could not have made that roll.
    Charges.Limits CommitLimitLocked(ChargeType type, in GainInputs inputs, bool brine, bool fromFrenzy = false)
    {
        var live = limits[(int)type];
        var rolled = inputs.Limit;
        // A grant can override duration, and Frenzy duration can depend on the post-gain count.
        if (live == rolled || live.Maximum <= 0) return live;
        if (rolled.Maximum <= 0) return rolled;
        var get = GetterLocked;
        // Only a positive Frenzy grant depends on Quiet Might. Native Power gains never redirect.
        if ((!fromFrenzy || (get(Stat.KeystoneQuietMight) != 0) == (type == ChargeType.Power))
            && !ChargeTriggers.CannotGain(type, get)
            && (get(Charges.ConversionFlag(type)) != 0) == inputs.Converted
            && get(ChargeGains.ToMaximumStat(type)) == inputs.MaximumChance
            && (type != ChargeType.Endurance
                || get(Stat.ChancePctToGainBrineChargeInsteadOfEnduranceCharge) == inputs.BrineChance))
            return live;

        int held = State.Effective(type, live);
        if (brine) held = Math.Max(held, State.Brine.Held);
        int maximum = Math.Min(live.Maximum, Math.Max(rolled.Maximum, held));
        return live with { Maximum = maximum, DurationMs = rolled.DurationMs };
    }

    // Removing the bow cancels both sides. Never spend a new minimum or replace a pending volley with zero.
    void ConvertFrenzyToArrows(double now, ref List<string>? log, long generation)
    {
        const ChargeType type = ChargeType.Frenzy;
        const int i = (int)type;
        int before, left, maximum;
        lock (observationGate)
        {
            if (!Current(generation) || ReadLocked(ChargeTriggers.BowArrowsOnMaximumFrenzy) == 0
                || ReadLocked(Charges.ConversionFlag(type)) != 0) return;
            var limit = limits[i];
            if (State.Effective(type, limit) <= limit.Minimum) return;
            (before, left) = State.Lose(type, int.MaxValue, limit);
            maximum = FinishFrenzySpendLocked(now);
            BowArrows = before - left;
            bowArrowsGains++;
        }
        (log ??= []).Add($"{ChargeTriggers.LoseAll(type).Source}: frenzy charges {before} -> {left}/{maximum}");
    }

    void Apply(ChargeGains.Gain gain, double now, Random rng, ref List<string>? log, long generation)
    {
        if (gain.Count < 0)
        {
            ExpireBeforeGain(gain.Type, now, rng, ref log, generation);
            int previous, left, maximum, count;
            lock (observationGate)
            {
                if (!Current(generation)) return;
                int remove = gain.Count <= ChargeGains.Gain.All ? int.MaxValue : -gain.Count;
                (previous, left) = State.Lose(gain.Type, remove, limits[(int)gain.Type]);
                maximum = RefreshLimitsLocked(gain.Type).Maximum;
                count = ClaimLossLocked(gain.Type, now);
            }
            (log ??= []).Add($"{gain.Source}: {Charges.Name(gain.Type)} charges " +
                $"{previous} -> {left}/{maximum}");
            RunLossTriggers(gain.Type, count, now, rng, ref log, generation);
            return;
        }
        bool fromFrenzy = gain is { Type: ChargeType.Frenzy, Count: > 0 };
        if (!SelectGain(ref gain, fromFrenzy, now, rng, ref log, generation, out var inputs)) return;
        if (inputs.Blocked)
        {
            (log ??= []).Add($"{gain.Source}: cannot gain {Charges.Name(gain.Type)} charges");
            return;
        }
        bool toMaximum = gain.ToMaximum || ChargeGains.Rolls(inputs.MaximumChance, rng);
        if (gain.Type == ChargeType.Endurance
            && TakeBrine(gain, inputs, toMaximum, now, rng, ref log, generation)) return;
        Charges.Limits l;
        int before, now2, liveMaximum;
        Charges.Limits timed;
        lock (observationGate)
        {
            if (!Current(generation)) return;
            liveMaximum = limits[(int)gain.Type].Maximum;
            l = CommitLimitLocked(gain.Type, inputs, brine: false, fromFrenzy);
            if (l.Maximum <= 0) return;
            // A minimum can drop during RNG and leave timed charges. Size this gain from the actual commit count.
            timed = l;
            if (gain.DurationMs is int ms) timed = l with { DurationMs = Math.Max(0, ms) };
            else if (inputs.Timing is { } timing)
            {
                int after = toMaximum ? l.Maximum
                    : (int)Math.Min(l.Maximum, (long)State.Effective(gain.Type, l) + gain.Count);
                int duration = Charges.LimitsOf(gain.Type, timing.Getter, after, l.Maximum).DurationMs;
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
                && ReadLocked(Stat.FrenzyChargeDurationPlusPctPerFrenzyCharge) != 0)
            {
                ref var live = ref limits[(int)gain.Type];
                live = Charges.LimitsOf(gain.Type, GetterLocked, State.Held(gain.Type), live.Maximum);
            }
        }
        // A successful gain refreshes the type even at its cap. Minimums, direct sets and inputs.Converted charges
        // cannot manufacture a standard-charge gain history.
        if (gain.Count > 0 && l.Maximum > 0 && !inputs.Converted)
        {
            gained?.Invoke(gain.Type, now);
            if (!gain.Shared && now2 > l.Minimum && Current(generation))
                ShareCharges?.Invoke(gain.Type, Math.Max(1, now2 - before), now);
        }
        (log ??= []).Add($"{gain.Source}: {Charges.Label(gain.Type, inputs.Converted)} charges " +
            $"{before} -> {now2}/{liveMaximum}" +
            (toMaximum ? " (to maximum)" : "") + $", {timed.DurationMs / 1000.0:0.###} s");
        // "On reaching maximum" (Tulfall, Malachai's Loop, The Eternal Apple, The Gluttonous Tide): only the gain that reaches it.
        if (before < liveMaximum && now2 >= liveMaximum && !inputs.Converted)
        {
            if (gain.Type == ChargeType.Power)
            {
                lock (observationGate)
                {
                    if (!Current(generation)) return;
                    if (inputs.Cold is int selfCold and > 0)
                    {
                        pendingSelfColdDamage = ActorScale.Saturate((long)pendingSelfColdDamage + selfCold);
                        (log ??= []).Add("self_cold_damage_on_reaching_maximum_power_charges: " +
                            $"{selfCold} Cold damage on reaching maximum Power Charges");
                    }
                    if (inputs.Shock)
                    {
                        pendingSelfShockOnMaximumPower = true;
                        (log ??= []).Add("shocked_for_4_seconds_on_reaching_maximum_power_charges: " +
                            "Shocked for 4 s on reaching maximum Power Charges");
                    }
                }
            }
            if (inputs.Effects.GainFrenzy) Apply(ChargeTriggers.GainFrenzy(), now, rng, ref log, generation);
            if (inputs.Effects.LoseAll) Apply(ChargeTriggers.LoseAll(gain.Type), now, rng, ref log, generation);
            if (inputs.Effects.BowArrows) ConvertFrenzyToArrows(now, ref log, generation);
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
            double expires, expiryRate;
            lock (observationGate)
            {
                count = State.Effective(type, limits[i]);
                timed = State.Held(type) > limits[i].Minimum;
                converted = ReadLocked(Charges.ConversionFlag(type)) != 0;
                expiryRate = State.ExpiryRate;
                expires = timed ? State.ExpiresAt(type) : double.PositiveInfinity;
            }
            var old = shown[i];
            bool forced = forcePresent[i];
            if (!resend && !forced && old.Count == count && (count == 0 || old.ExpiresAt == expires && old.Converted == converted)) continue;
            forcePresent[i] = false;
            if (count == 0 && old.Buff == 0) continue;
            ushort add = count > 0 ? nextBuff() : (ushort)0;
            double? remaining = timed ? Math.Max(0, expires - now) * expiryRate : null;
            changes.Add(new(type, old.Buff, add, count, remaining, converted));
            shown[i] = new(count, expires, add, converted);
        }
        return changes;
    }

    /// <summary>Forgets the buffs sent (a new player object or post-reload session has none).</summary>
    public void ForgetShown() => State.ForgetPresented();
}
