using GameServer.Core.Protocol.Instance;

/// <summary>
/// Life and mana flasks (Agents/docs/protocol/13-items.md §8): a use (C→S 0x70) spends ComponentCharges PerCharge and
/// recovers Flasks.dat LifePerUse / ManaPerUse evenly over RecoveryTime (with its mods: FlaskRecovery). Charges come back
/// from kills and other sources (FlaskCharges), and in full in towns and hideouts and on resurrection.
/// </summary>
public static class Flasks
{
    /// <summary>What one use recovers (life, mana) over <paramref name="Seconds"/>, and its charges: spent per use, and the
    /// most it holds.</summary>
    public sealed record Flask(int LifePerUse, int ManaPerUse, double Seconds, int ChargesPerUse, int MaxCharges);

    /// <summary>The flask after a use, or null when it has fewer charges than a use needs.</summary>
    public static Item? Spend(Item flask, Flask f) => Spend(flask, f, consumeCharges: true);

    /// <summary>The flask after a use (unchanged when <paramref name="consumeCharges"/> is false), or null when it has
    /// fewer charges than a use needs.</summary>
    public static Item? Spend(Item flask, Flask f, bool consumeCharges) =>
        flask.Charges < f.ChargesPerUse ? null
        : consumeCharges ? flask with { Charges = flask.Charges - f.ChargesPerUse } : flask;

    /// <summary>Returns a fresh snapshot of the flask bar ordered by ascending slot (<see cref="InventoryItem.X"/>),
    /// avoiding LINQ allocations.</summary>
    public static IReadOnlyList<InventoryItem> OrderedBar(PlayerInventories items)
    {
        var flasks = items.Items(PlayerInventories.Flask);
        int count = flasks.Count;
        if (count <= 1) return flasks;
        bool sorted = true;
        for (int i = 1; i < count; i++)
            if (flasks[i - 1].X > flasks[i].X) { sorted = false; break; }
        if (sorted) return flasks;
        if (flasks is IList<InventoryItem> mutable && !mutable.IsReadOnly)
        {
            InsertionSortBySlot(mutable);
            return flasks;
        }
        var copy = new InventoryItem[count];
        for (int i = 0; i < count; i++) copy[i] = flasks[i];
        InsertionSortBySlot(copy);
        return copy;
    }

    static void InsertionSortBySlot(IList<InventoryItem> flasks)
    {
        for (int i = 1; i < flasks.Count; i++)
        {
            var key = flasks[i];
            int j = i - 1;
            while (j >= 0 && flasks[j].X > key.X) { flasks[j + 1] = flasks[j]; j--; }
            flasks[j + 1] = key;
        }
    }

    /// <summary>Gives each flask in the flask bar (life, mana and utility: <see cref="ItemCatalog.FlaskChargesOf"/>) up to
    /// <paramref name="charges"/> charges, up to its maximum with its mods (<see cref="FlaskCharges.Of"/>), saved now or, with <paramref name="saveNow"/> false, with the next save
    /// (PlayerInventories.ChangeUnsaved): the flasks that changed.</summary>
    public static List<InventoryItem> Fill(PlayerInventories items, ItemCatalog catalog, int charges, bool saveNow = true,
        Func<InventoryItem, bool>? canGain = null)
    {
        List<InventoryItem> changed = [];
        var flasks = OrderedBar(items);
        for (int i = 0; i < flasks.Count; i++)
        {
            var flask = flasks[i];
            if (canGain?.Invoke(flask) != false && catalog.ByHash(flask.Item.TypeHash) is { } type
                && catalog.FlaskChargesOf(type) is { } baseUse
                && FlaskCharges.Of(baseUse, ItemModStats.Local(flask.Item, catalog.Mods)) is var use
                && flask.Item.Charges < use.MaxCharges)
            {
                var done = saveNow
                    ? items.Change(PlayerInventories.Flask, flask.Id, item => Gain(item, use, charges))
                    : items.ChangeUnsaved(PlayerInventories.Flask, flask.Id, item => Gain(item, use, charges));
                if (done is not null) changed.Add(done);
            }
        }
        return changed;
    }

    /// <summary>Recovery flasks need room in at least one pool they restore. Mana's cap excludes reservations.</summary>
    public static bool CanRecover(Flask f, uint life, uint maxLife, uint mana, uint unreservedMana) =>
        CanRecover(f, life, maxLife, mana, unreservedMana, lifeStaysAtFull: false, manaStaysAtFull: false);

    /// <summary>Recovery flasks need room in at least one pool they restore, unless that pool's flask effect stays at full. Mana's cap excludes reservations.</summary>
    public static bool CanRecover(Flask f, uint life, uint maxLife, uint mana, uint unreservedMana,
        bool lifeStaysAtFull, bool manaStaysAtFull) =>
        (f.LifePerUse > 0 && (life < maxLife || lifeStaysAtFull))
        || (f.ManaPerUse > 0 && (mana < unreservedMana || manaStaysAtFull));

    static readonly string[] s_flaskGainedChargesInputs = ["current", "max_charges", "gain"];
    static readonly string[] s_flaskRecoveryRatePerSecondInputs = ["amount", "seconds"];
    static readonly string[] s_flaskQueueRateInputs = ["queue", "life_per_sec", "mana_per_sec", "mana_at_end", "started", "ends"];

    /// <summary>The flask with <paramref name="charges"/> more, up to its maximum.</summary>
    public static Item Gain(Item flask, Flask f, int charges)
    {
        int next = (int)Math.Min(f.MaxCharges, (long)flask.Charges + charges);
        if (Quantities.HasOverrides)
            next = (int)Math.Clamp(Quantities.OfDouble("flask_gained_charges", next, s_flaskGainedChargesInputs,
                [flask.Charges, f.MaxCharges, charges]), 0, int.MaxValue);
        return flask with { Charges = next };
    }

    /// <summary>A flask's buff on the player (S→C 0x1c1): its duration in flags bit1's field, which the client reads as an
    /// f32 in seconds (+0x68, reader 0x141fe6090; without it +infinity), and the flask-bar cell as the source skill (+0x60):
    /// the client draws the effect's draining timer bar under that flask (live 2026-10-25). <paramref name="values"/>: the
    /// IsRecovery rows' one u32 per GrantedStats entry.</summary>
    /// Two effects of one row run side by side (two Life flasks): each is its own buff (<paramref name="tag"/>: its number).
    public static Buff Buff(uint player, ushort tag, ushort row, byte slot, double? seconds, IReadOnlyList<uint>? values = null) =>
        Buff(player, tag, row, slot, seconds, values, null);

    public static Buff Buff(uint player, ushort tag, ushort row, byte slot, double? seconds, IReadOnlyList<uint>? values,
        ushort? visual) =>
        new(row, player, slot, values, U68: seconds is double s ? global::Buff.Seconds(s) : null, Visual: visual, Tag: tag);

    /// <summary>A hybrid's Life and Mana recover and end independently (wiki Hybrid flask; PoB CalcPerform).
    /// Give each resource its own existing recovery queue, native buff and remaining duration. Its companion continues
    /// after one resource fills or expires. Legacy/manual Use records retain their shared Seconds fallback.</summary>
    public static List<Effect> RecoveryEffects(FlaskRecovery.Use use, byte slot, double now, Func<ushort> nextBuff,
        ushort lifeBuffRow, ushort manaBuffRow) => RecoveryEffects(use, slot, now, nextBuff, lifeBuffRow, manaBuffRow, 0);

    public static List<Effect> RecoveryEffects(FlaskRecovery.Use use, byte slot, double now, Func<ushort> nextBuff,
        ushort lifeBuffRow, ushort manaBuffRow, uint itemId)
    {
        var effects = new List<Effect>();
        bool hybrid = use.Life > 0 && use.Mana + use.ManaAtEnd > 0;
        double lifeSeconds = use.LifeSeconds ?? use.Seconds, manaSeconds = use.ManaSeconds ?? use.Seconds;
        bool hasOverrides = Quantities.HasOverrides;
        if (use.Life > 0 && lifeSeconds > 0)
        {
            double lifeRate = use.Life / lifeSeconds;
            if (hasOverrides)
                lifeRate = Quantities.OfDouble("flask_recovery_rate_per_second", lifeRate, s_flaskRecoveryRatePerSecondInputs, [use.Life, lifeSeconds]);
            effects.Add(new(slot, nextBuff(), lifeBuffRow, lifeRate, 0, now, now + lifeSeconds,
                LifeStays: use.LifeStaysAtFull, NoQueue: hybrid ? use.LifeStaysAtFull : use.NoQueue) { ItemId = itemId });
        }
        if (use.Mana + use.ManaAtEnd > 0 && manaSeconds > 0)
        {
            double manaRate = use.Mana / manaSeconds;
            if (hasOverrides)
                manaRate = Quantities.OfDouble("flask_recovery_rate_per_second", manaRate, s_flaskRecoveryRatePerSecondInputs, [use.Mana, manaSeconds]);
            effects.Add(new(slot, nextBuff(), manaBuffRow, 0, manaRate, now, now + manaSeconds,
                use.ManaAtEnd, ManaStays: use.ManaStaysAtFull, NoQueue: hybrid ? use.ManaStaysAtFull : use.NoQueue) { ItemId = itemId });
        }
        return effects;
    }

    /// <summary>A flask's recovery under way: the flask-bar cell it came from, its buff (S→C 0x1c1; 0: none, the extra life
    /// of a life flask's suffix) and how much life and mana it gives per second for <paramref name="Ends"/> −
    /// <paramref name="Started"/> seconds of recovery from <paramref name="Started"/> (connection clock seconds; a queued
    /// effect waits, so it may end later); mana that comes all at once when it runs out (<paramref name="ManaAtEnd"/>),
    /// whether it stays on a full pool, and whether it does not queue (FlaskRecovery.Use).</summary>
    public sealed record Effect(byte Slot, ushort Buff, ushort BuffRow, double LifePerSecond, double ManaPerSecond, double Started, double Ends,
        double ManaAtEnd = 0, bool LifeStays = false, bool ManaStays = false, bool NoQueue = false)
    {
        // An accepted recipient snapshot, independent of the Game assembly that admitted the paid use.
        public bool CopyManaToLife { get; set; }
        public uint ItemId { get; init; }
        public int RecoverLifeAtEndPct { get; init; }
        /// <summary>The part of this effect's life recovery its holder gets (1: all of it), including the
        /// <see cref="LifePerSecond"/> and any mana it copies to life. What the allies nearby have instead runs as
        /// effects of their own; this one keeps its time, its queue and what counts as a life flask.</summary>
        public double LifeShare { get; init; } = 1;
        public bool RestoresMana => ManaPerSecond > 0 || ManaAtEnd > 0;

        /// <summary>Whether a full pool ends it: a life effect when life is full, a mana one when mana is (a hybrid one when
        /// both are), unless it stays at full.</summary>
        public bool EndsWhenFull(bool lifeFull, bool manaFull) =>
            (LifePerSecond == 0 || lifeFull && !LifeStays) && (ManaPerSecond == 0 && ManaAtEnd == 0 || manaFull && !ManaStays);

        /// <summary>The queue it waits in (poewiki: "Recovery flasks queue up if multiple flasks are active. The effect with
        /// the highest regeneration rate is always applied first"): life (a life or hybrid flask), mana, or none (the extra
        /// life of a suffix, "Effect does not Queue").</summary>
        public int Queue => NoQueue || Buff == 0 ? 0 : LifePerSecond > 0 ? 1 : 2;

        /// <summary>Its regeneration rate in its queue.</summary>
        public double Rate
        {
            get
            {
                int queue = Queue;
                double code = queue == 1 ? LifePerSecond : ManaPerSecond + (Ends > Started ? ManaAtEnd / (Ends - Started) : 0);
                return !Quantities.HasOverrides ? code
                    : Quantities.OfDouble("flask_queue_rate", code, s_flaskQueueRateInputs,
                        [queue, LifePerSecond, ManaPerSecond, ManaAtEnd, Started, Ends]);
            }
        }
    }

    /// <summary>The flasks recovering on one connection. Life flask effects queue, the one with the highest rate recovering
    /// while the others wait with the rest of their time; mana flask effects likewise; a use of a flask whose effect still
    /// runs queues another.</summary>
    public sealed class Effects
    {
        sealed class Running(Effect effect)
        {
            public Effect Effect { get; } = effect;
            public double Remaining = Math.Max(0, effect.Ends - effect.Started);
        }

        readonly List<Running> _running = [];
        readonly List<Running> _lastEnded = [];
        readonly Lock _lock = new();
        const double Done = 1e-9;
        double advancedThrough;
        bool anchored;

        /// <summary>Whether any flask is recovering.</summary>
        public bool Any
        {
            get { lock (_lock) return _running.Count > 0; }
        }

        /// <summary>Whether a running recovery effect restores mana, including a hybrid or a queued flask.</summary>
        public bool AnyMana
        {
            get { lock (_lock) return AnyManaLocked(); }
        }

        /// <summary>Unexpired uses by category, including queued time, without consuming recovery.</summary>
        public (bool Any, bool Life, bool Mana) CategoriesAt(double now)
        {
            lock (_lock)
            {
                bool any = false, life = false, mana = false;
                foreach (var entry in _running)
                {
                    var effect = entry.Effect;
                    if (entry.Remaining <= Done || effect.Started > now) continue;
                    if (Math.Max(advancedThrough, effect.Started) + entry.Remaining <= now + Done
                        && (effect.Queue == 0 || ExpectedEnd(effect, now) <= now)) continue;
                    any = true;
                    life |= effect.LifePerSecond > 0 && effect.BuffRow != 0;
                    mana |= effect.RestoresMana;
                    if (life && mana) break;
                }
                return (any, life, mana);
            }
        }

        /// <summary>Whether this item's recovery actually applies now, rather than waiting behind another flask.</summary>
        public bool IsActive(uint itemId, double now)
        {
            lock (_lock)
            {
                Running? life = null, mana = null;
                foreach (var entry in _running)
                {
                    if (entry.Remaining <= Done || entry.Effect.Started > now) continue;
                    // Usually queried just after Advance. Only project a queue when this effect could have finished.
                    if (Math.Max(advancedThrough, entry.Effect.Started) + entry.Remaining <= now + Done
                        && (entry.Effect.Queue == 0 || ExpectedEnd(entry.Effect, now) <= now)) continue;
                    switch (entry.Effect.Queue)
                    {
                        case 0 when entry.Effect.ItemId == itemId: return true;
                        case 1 when First(entry, life): life = entry; break;
                        case 2 when First(entry, mana): mana = entry; break;
                    }
                }
                return life?.Effect.ItemId == itemId || mana?.Effect.ItemId == itemId;
            }

            static bool First(Running entry, Running? first) => first is null || entry.Effect.Rate > first.Effect.Rate
                || entry.Effect.Rate == first.Effect.Rate && entry.Effect.Started < first.Effect.Started;
        }

        bool AnyManaLocked() => _running.Any(r => r.Remaining > Done && r.Effect.RestoresMana);

        public bool AnyLife
        {
            get { lock (_lock) return AnyLifeLocked(); }
        }

        bool AnyLifeLocked() => _running.Any(r => r.Remaining > Done && r.Effect.LifePerSecond > 0 && r.Effect.BuffRow != 0);

        /// <summary>A running recovery flask category changed. Called outside the lock.</summary>
        public Action? AnyChanged;

        T Changing<T>(Func<T> change)
        {
            bool changed;
            T result;
            lock (_lock)
            {
                bool before = _running.Count > 0, hadMana = AnyManaLocked(), hadLife = AnyLifeLocked();
                result = change();
                changed = before != (_running.Count > 0) || hadMana != AnyManaLocked() || hadLife != AnyLifeLocked();
            }
            if (changed) AnyChanged?.Invoke();
            return result;
        }

        /// <summary>Starts an effect: it recovers at once, or waits in its queue. Nothing is replaced (null).</summary>
        public Effect? Start(Effect effect) => Changing<Effect?>(() =>
        {
            if (_running.Count == 0)
            {
                advancedThrough = effect.Started;
                anchored = false;
            }
            else if (!anchored) advancedThrough = Math.Min(advancedThrough, effect.Started);
            _running.Add(new Running(effect));
            return null;
        });

        /// <summary>The seconds of recovery an effect has left (0 when it is not running).</summary>
        public double Remaining(Effect effect)
        {
            lock (_lock) return _running.FirstOrDefault(r => ReferenceEquals(r.Effect, effect))?.Remaining ?? 0;
        }

        /// <summary>Reanchors the recovery queue when a new writer takes over without consuming the interval between writers.</summary>
        public void ResumeAt(double at)
        {
            lock (_lock)
            {
                advancedThrough = at;
                anchored = true;
            }
        }

        /// <summary>The effect's projected finish if it ends by the given time, infinity if it is still active then,
        /// or null if the use has not started or has already been retired. Does not advance recovery or its consumers.</summary>
        public double? ExpectedEnd(Effect effect, double at)
        {
            if (effect.Started > at) return null;
            lock (_lock)
            {
                var current = _running.FirstOrDefault(r => ReferenceEquals(r.Effect, effect));
                if (current is null || current.Remaining <= Done) return null;
                if (at <= advancedThrough) return double.PositiveInfinity;
                double earliestEnd = Math.Max(advancedThrough, effect.Started) + current.Remaining;
                if (at + Done < earliestEnd) return double.PositiveInfinity;
                if (effect.Queue == 0) return Math.Min(earliestEnd, at);
                var pending = _running.Where(r => r.Effect.Queue == effect.Queue && r.Remaining > Done)
                    .Select(r => new Running(r.Effect) { Remaining = r.Remaining }).ToList();
                double endAt = double.PositiveInfinity;
                AdvanceQueue(pending, effect.Queue, advancedThrough, at, (r, started, seconds) =>
                {
                    r.Remaining -= seconds;
                    if (r.Remaining > Done) return;
                    pending.Remove(r);
                    if (ReferenceEquals(r.Effect, effect)) endAt = Math.Min(at, started + seconds);
                });
                return endAt;
            }
        }

        /// <summary>The earliest instant at which a running recovery effect can finish, or null when none are running.</summary>
        public double? NextExpiry(double now)
        {
            lock (_lock)
            {
                double next = double.PositiveInfinity;
                int queues = 0;
                foreach (var r in _running)
                {
                    if (r.Remaining <= Done) continue;
                    if (r.Effect.Queue != 0 && _running.Count > 1)
                    {
                        queues |= 1 << r.Effect.Queue;
                        continue;
                    }
                    double end = Math.Max(advancedThrough, r.Effect.Started) + r.Remaining;
                    if (end > now) next = Math.Min(next, end);
                }
                // Waiting effects do not spend their remaining time until they win their queue.
                // Simulate on copies using the same priority and preemption rules as Advance.
                for (int queue = 1; queue <= 2; queue++)
                {
                    if ((queues & (1 << queue)) == 0) continue;
                    var pending = _running.Where(r => r.Effect.Queue == queue && r.Remaining > Done)
                        .Select(r => new Running(r.Effect) { Remaining = r.Remaining }).ToList();
                    AdvanceQueue(pending, queue, advancedThrough, next, (r, start, seconds) =>
                    {
                        r.Remaining -= seconds;
                        if (r.Remaining > Done) return;
                        pending.Remove(r);
                        double end = start + seconds;
                        if (end > now) next = Math.Min(next, end);
                    });
                }
                return double.IsFinite(next) ? next : null;
            }
        }

        /// <summary>The life and mana recovered between <paramref name="from"/> and <paramref name="to"/>, and the effects
        /// that ran out by <paramref name="to"/> (removed; one with mana at the end gives it then).</summary>
        public (double Life, double Mana, List<Effect> Ended) Advance(double from, double to,
            Action<Effect, double>? continuousStep = null) => Advance(from, to, continuousStep, null);

        /// <summary>Advances recovery and reports each consumed effect's exact end, including the time it spent queued.</summary>
        public (double Life, double Mana, List<Effect> Ended) Advance(double from, double to,
            Action<Effect, double>? continuousStep, Action<Effect, double>? completedAt) =>
            Advance(from, to, continuousStep, completedAt, null);

        public (double Life, double Mana, List<Effect> Ended) Advance(double from, double to,
            Action<Effect, double>? continuousStep, Action<Effect, double>? completedAt, UtilityFlasks.Effects? manaRestrictions) =>
            Advance(from, to, continuousStep, completedAt, manaRestrictions, null);

        public (double Life, double Mana, List<Effect> Ended) Advance(double from, double to,
            Action<Effect, double>? continuousStep, Action<Effect, double>? completedAt, UtilityFlasks.Effects? manaRestrictions,
            Action<double, double>? activeInterval)
        {
            double life = 0, mana = 0;
            List<Effect> ended = [];
            void Run(Running r, double started, double seconds)
            {
                life += r.Effect.LifePerSecond * r.Effect.LifeShare * seconds;
                double end = started + seconds;
                double manaSeconds = r.Effect.ManaPerSecond > 0
                    ? manaRestrictions?.ManaRecoverySeconds(started, end) ?? seconds : seconds;
                mana += r.Effect.ManaPerSecond * manaSeconds;
                continuousStep?.Invoke(r.Effect, seconds);
                if (seconds > 0) activeInterval?.Invoke(started, started + seconds);
                r.Remaining -= seconds;
                if (r.Remaining > Done) return;
                if (r.Effect.ManaAtEnd <= 0 || manaRestrictions?.ManaRecoveryAllowedAt(end) != false)
                    mana += r.Effect.ManaAtEnd;
                _running.Remove(r);
                ended.Add(r.Effect);
                completedAt?.Invoke(r.Effect, end);
            }
            return Changing(() =>
            {
                if (!(to > from) || to <= advancedThrough) return (life, mana, ended);
                from = Math.Max(from, advancedThrough);
                anchored = true;
                foreach (var r in _running.Where(r => r.Effect.Queue == 0).ToList())
                {
                    double started = Math.Max(from, r.Effect.Started);
                    if (started < to) Run(r, started, Math.Min(r.Remaining, to - started));
                }
                AdvanceQueue(_running, 1, from, to, Run);
                AdvanceQueue(_running, 2, from, to, Run);
                advancedThrough = to;
                return (life, mana, ended);
            });
        }

        static void AdvanceQueue(List<Running> running, int queue, double from, double to, Action<Running, double, double> run)
        {
            for (double t = from; t < to - Done;)
            {
                var waiting = running.Where(r => r.Effect.Queue == queue).ToList();
                var current = waiting.Where(r => r.Effect.Started <= t + Done).ToList();
                double nextStart = waiting.Where(r => r.Effect.Started > t + Done).Select(r => r.Effect.Started).DefaultIfEmpty(to).Min();
                if (current.Count == 0)
                {
                    if (nextStart >= to) break;
                    t = nextStart;
                    continue;
                }
                // The highest rate first; of equal ones the earlier.
                var first = current.OrderByDescending(r => r.Effect.Rate).ThenBy(r => r.Effect.Started).First();
                double seconds = Math.Min(first.Remaining, Math.Min(nextStart, to) - t);
                run(first, t, seconds);
                t += seconds;
            }
        }

        /// <summary>Of the effects a full pool ended (<paramref name="ended"/>, from <see cref="End"/>), the ones that stay at
        /// a full pool or still owe their mana at the end (<see cref="Effect.EndsWhenFull"/>) and have time left go back:
        /// the rest, which end. (<paramref name="now"/>: unused, the time left decides.)</summary>
        public List<Effect> KeepRunning(List<Effect> ended, bool lifeFull, bool manaFull, double now)
        {
            return Changing(() =>
            {
                var back = _lastEnded.Where(r => r.Remaining > Done && !r.Effect.EndsWhenFull(lifeFull, manaFull)
                    && ended.Any(e => ReferenceEquals(e, r.Effect)) && !_running.Contains(r)).ToList();
                _running.AddRange(back);
                return (List<Effect>)[.. ended.Where(e => !back.Any(r => ReferenceEquals(r.Effect, e)))];
            });
        }

        /// <summary>Ends the effects <paramref name="which"/> picks (a full pool, death): them, removed.</summary>
        public List<Effect> End(Func<Effect, bool> which)
        {
            return Changing(() =>
            {
                var ended = _running.Where(r => which(r.Effect)).ToList();
                foreach (var r in ended) _running.Remove(r);
                _lastEnded.Clear();
                _lastEnded.AddRange(ended);
                return (List<Effect>)[.. ended.Select(r => r.Effect)];
            });
        }
    }
}
