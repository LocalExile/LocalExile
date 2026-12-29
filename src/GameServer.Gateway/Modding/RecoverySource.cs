using System.Buffers;
using System.Runtime.CompilerServices;

/// <summary>The ambient source of the recovery work running now, for <see cref="GameEvents.PlayerRecovered"/>.
/// <see cref="Enter"/> sets it until the returned scope is disposed (restoring the previous one);
/// <see cref="AsyncLocal{T}"/> carries it into awaits and tasks started inside, and a scope held across an await never
/// shows on the thread the work left. Outside any scope it reads "other". While no mod listens nothing is recorded (no
/// allocation); see <see cref="DamageSourceScope"/>.</summary>
public static class RecoverySourceScope
{
    static readonly AsyncLocal<string?> current = new();

    /// <summary>The recovery source in effect: "regen", "leech", "recoup", "onHit" (life, mana or energy shield gained
    /// on hit: not leech), "onKill", "onBlock", "flask", "esRecharge" (energy shield recharge, apart from its
    /// regeneration), "skill", or "other" outside any scope.</summary>
    public static string Current => current.Value ?? "other";

    /// <summary>Source of a pool change whose recovery its caller reports with <see cref="RecoveryReport.Split"/>;
    /// <see cref="RecoveryReport.Pool"/> skips it.</summary>
    public const string Suppressed = "\0suppressed";

    /// <summary>Makes <paramref name="source"/> the ambient one until the scope is disposed. Allocation-free while no
    /// mod listens to <see cref="GameEvents.PlayerRecovered"/> and no observed scope is open.</summary>
    public static IDisposable Enter(string source)
    {
        var previous = current.Value;
        if (previous is null && !GameEvents.PlayerRecovered.Any) return NoScope.Instance;
        current.Value = source;
        return new Restore(previous);
    }
    /// <summary>Clears the ambient source for the work running now (a posted check that must not report under the
    /// source of the work that raised it); a scope still open in the caller restores it on the caller's own flow.
    /// </summary>
    /// of the work that raised it); a scope still open in the caller restores it on the caller's own flow.</summary>
    public static void Clear() => current.Value = null;

    /// <summary>Enters <see cref="Suppressed"/>: the nested pool changes are not reported on their own.</summary>
    public static IDisposable Suppress() => Enter(Suppressed);

    sealed class Restore(string? previous) : IDisposable
    {
        public void Dispose() => current.Value = previous;
    }

    sealed class NoScope : IDisposable
    {
        public static readonly NoScope Instance = new();
        public void Dispose() { }
    }
}

/// <summary>Reports a pool's recovery to mods. Callers pass the pool's value before and after the change and the amount
/// the recovery attempted to add; the report is skipped entirely when no mod subscribes to
/// <see cref="GameEvents.PlayerRecovered"/>. Callers publish after the pool change is committed, so a listener sees
/// (and may change) the new value. Work that goes on writing pools after a recovery (a player's resource step, an
/// on-kill, on-block or on-hit recovery, leech, a flask use under the flask-bar gate) holds a <see cref="Defer"/>
/// scope: its reports are raised once its pool writes are done, so a listener's change is never overwritten by a
/// later write from an earlier snapshot. A listener that leaves a living player no Life is handed to
/// <see cref="ListenerLeftNoLife"/>, on every path. The resource step and a flask use also release their gate first,
/// so their listeners may take it; an on-kill recovery publishes inside its caller, which may still hold the combat
/// lock (the player's projectile gate, for a projectile's, minion's or party member's kill).</summary>
public static class RecoveryReport
{
    /// <summary>Whole points are reported, so the fraction a report cannot carry stays here, per player and pool, and
    /// joins the next report: the amounts reported over time add up to the pool's actual change. Each source also keeps
    /// its own balance of what it was credited against its exact share, so a source never loses its share to
    /// rounding.</summary>
    sealed class Carries
    {
        public readonly double[] Gained = new double[3], Wasted = new double[3];
        public readonly Dictionary<string, double>[] GainBalance = [new(), new(), new()], WasteBalance = [new(), new(),
            new()];
        public readonly Dictionary<string, double>[] PoolWaste = [new(), new(), new()];
    }

    internal readonly record struct Pending(Player Player, string Pool, string Source, int Amount, int Wasted,
        double Now);

    // Reports held by the Defer scopes open on this thread. The scopes cover synchronous work only (they are entered
    // after any await and left before the next), so the queue never crosses threads.
    [ThreadStatic] static List<Pending>? deferred;
    [ThreadStatic] static int deferDepth;

    /// <summary>Holds this thread's recovery reports until the returned scope is disposed (then raises them), or until
    /// <see cref="Deferral.Detach"/> hands them over to be raised later (after a gate is released). Nothing is
    /// allocated while no mod listens. Enter and leave it on one thread, with no await in between.</summary>
    public static Deferral Defer()
    {
        deferDepth++;
        return new Deferral(deferred?.Count ?? 0);
    }

    /// <summary>An open <see cref="Defer"/> scope.</summary>
    public struct Deferral : IDisposable
    {
        readonly int mark;
        bool closed;
        internal Deferral(int mark) { this.mark = mark; closed = false; }

        /// <summary>Closes the scope and returns the reports it held, to be raised with <see
        /// cref="PendingRecoveries.Publish"/>.</summary>
        public PendingRecoveries Detach()
        {
            if (closed) return default;
            closed = true;
            deferDepth = Math.Max(0, deferDepth - 1);
            if (deferred is not { } queue || queue.Count <= mark) return default;
            var taken = queue.GetRange(mark, queue.Count - mark);
            queue.RemoveRange(mark, queue.Count - mark);
            return new PendingRecoveries(taken);
        }

        public void Dispose() => Detach().Publish();
    }

    /// <summary>Recovery reports held by a closed <see cref="Defer"/> scope.</summary>
    public readonly struct PendingRecoveries
    {
        readonly List<Pending>? items;
        internal PendingRecoveries(List<Pending> items) => this.items = items;

        /// <summary>Raises the held reports in order (into an enclosing open scope, if any).</summary>
        public void Publish()
        {
            if (items is null) return;
            foreach (var p in items) Raise(p.Player, p.Pool, p.Source, p.Amount, p.Wasted, p.Now);
        }
    }

    /// <summary>Called when a <see cref="GameEvents.PlayerRecovered"/> listener left a living player with no Life. The
    /// game sets it: it checks the player once the work that raised the report is done, and kills them if their Life is
    /// still 0 and their death was not processed yet. Without it nothing happens.</summary>
    public static Action<Player>? ListenerLeftNoLife;

    static void Raise(Player player, string pool, string source, int amount, int wasted, double now)
    {
        if (deferDepth > 0) { (deferred ??= []).Add(new(player, pool, source, amount, wasted, now)); return; }
        uint life = player.PlayerLife;
        GameEvents.RunPlayerRecovered(player, pool, source, amount, wasted, now);
        if (life != 0 && player.PlayerLife == 0) Volatile.Read(ref ListenerLeftNoLife)?.Invoke(player);
    }

    static readonly ConditionalWeakTable<Player, Carries> carries = new();

    static int PoolIndex(string pool) => pool switch { "life" => 0, "mana" => 1, "energyShield" => 2, _ => -1 };

    /// <summary>The most parts <see cref="Split"/> shares on the stack; a longer list uses a pooled buffer.</summary>
    const int StackParts = 16;

    /// <summary>Reports a recovery of <paramref name="pool"/> ("life", "mana", "energyShield") from <paramref
    /// name="before"/> to
    /// <paramref name="after"/>. <paramref name="attempted"/> is the recovery asked for; the part past the maximum is
    /// wasted.</summary>
    public static void Pool(Player player, string pool, string source, uint before, uint after, double attempted,
        uint cap = 0)
    {
        if (GameEvents.PlayerRecovered.Snapshot.IsEmpty || source == RecoverySourceScope.Suppressed) return;
        int amount = after > before ? (int)Math.Min(int.MaxValue, after - before) : 0;
        int wasted;
        int index = PoolIndex(pool);
        if (cap > 0 && index >= 0 && double.IsFinite(attempted) && attempted > 0)
        {
            // The pool's ceiling is known: a pool that ended there wasted the rest of the attempt, fractions included,
            // which are carried to the next report like Split's; a pool below it keeps its own fraction, so nothing is
            // wasted. Each source keeps its own fraction, so a flask's waste never joins a regeneration's.
            var own = carries.GetValue(player, _ => new Carries());
            lock (own)
            {
                var balances = own.PoolWaste[index];
                double carry = balances.GetValueOrDefault(source);
                if (after >= cap) wasted = Take(ref carry, Math.Max(0, before + Math.Min(attempted,
                    uint.MaxValue) - after));
                else { carry = 0; wasted = 0; }
                balances[source] = carry;
            }
        }
        else wasted = double.IsFinite(attempted) && attempted > 0
            ? (int)Math.Clamp(Math.Floor(before + Math.Min(attempted, uint.MaxValue)) - after, 0, int.MaxValue) : 0;
        if (amount == 0 && wasted == 0) return;
        Raise(player, pool, source, amount, wasted, player.Frames.Now(player));
    }

    /// <summary>Reports one pool change made of several recovery sources (regeneration, leech, recoup, ...) that a tick
    /// applies together. The gain is the pool's rise plus <paramref name="spent"/> (what the same tick subtracted for
    /// costs and drains, so spending does not hide recovery), never more than a point past the total asked (the pool's
    /// own carried fraction). The pool changes by whole points, so the sub-point remainder of the gain is carried to
    /// the next report instead of being rounded away.
    /// <paramref name="cap"/> is the highest value the pool could reach this tick (its maximum, or a lower recovery
    /// ceiling): when the pool ends there, the rest of the asked is wasted. Gain and waste are shared out by each
    /// part's amount (largest part takes the remainder), and one <see cref="GameEvents.PlayerRecovered"/> is raised per
    /// part with anything gained or wasted. Parts with no finite positive amount are ignored, and a total that is not
    /// finite is rejected.</summary>
    public static void Split(Player player, string pool, uint before, uint after, uint cap, double spent,
        ReadOnlySpan<(string Source, double Amount)> parts, double carryBefore = double.NaN, double carryAfter = 0)
    {
        if (GameEvents.PlayerRecovered.Snapshot.IsEmpty) return;
        double asked = 0;
        int largest = -1;
        for (int i = 0; i < parts.Length; i++)
        {
            double amount = parts[i].Amount;
            if (!double.IsFinite(amount) || amount <= 0) continue;
            asked += amount;
            if (largest < 0 || amount > parts[largest].Amount) largest = i;
        }
        if (largest < 0 || !double.IsFinite(asked) || asked > int.MaxValue) return;
        if (!double.IsFinite(spent)) spent = 0;
        // With the pool's own carried fraction before and after (RecoveryPool.Advance's carry), the change is exact:
        // the pool plus its fraction, plus what the tick spent, never more than asked. Without it, spending next to a
        // ceiling is ambiguous (the pool can absorb a spend in its carry), so the change is the whole points moved, at
        // most a point past the ask.
        double change = double.IsNaN(carryBefore)
            ? Math.Clamp(after - (double)before + spent, 0, asked + 1)
            : Math.Clamp(after + carryAfter - (before + carryBefore) + spent, 0, asked);
        double lost = after >= cap ? Math.Max(0, asked - change) : 0;
        int gain, waste;
        int index = PoolIndex(pool);
        int[]? rented = null;
        Span<int> shares = parts.Length <= StackParts
            ? stackalloc int[2 * StackParts]
            : (rented = ArrayPool<int>.Shared.Rent(2 * parts.Length));
        try
        {
            var gained = shares.Slice(0, parts.Length);
            var wasted = shares.Slice(parts.Length, parts.Length);
            if (index < 0)
            {
                (gain, waste) = ((int)Math.Round(change), (int)Math.Round(lost));
                Share(parts, asked, gain, largest, gained);
                Share(parts, asked, waste, largest, wasted);
            }
            else
            {
                var own = carries.GetValue(player, _ => new Carries());
                lock (own)
                {
                    gain = Take(ref own.Gained[index], change);
                    waste = Take(ref own.Wasted[index], lost);
                    // Each source is credited its exact share of this change and keeps the fraction it was not given,
                    // so over many ticks every source gets its part (half a point of regeneration and half of leech a
                    // tick report half the points each, not all to one).
                    if (parts.Length <= StackParts)
                    {
                        ShareByBalance(parts, asked, change, gain, own.GainBalance[index], gained);
                        ShareByBalance(parts, asked, lost, waste, own.WasteBalance[index], wasted);
                    }
                    else
                    {
                        // A list too long to rank: shared by amount, the largest part taking the remainder.
                        Share(parts, asked, gain, largest, gained);
                        Share(parts, asked, waste, largest, wasted);
                    }
                }
            }
            if (gain == 0 && waste == 0) return;
            double now = player.Frames.Now(player);
            for (int i = 0; i < parts.Length; i++)
                if (gained[i] != 0 || wasted[i] != 0)
                    Raise(player, pool, parts[i].Source, gained[i], wasted[i], now);
        }
        finally
        {
            if (rented is not null) ArrayPool<int>.Shared.Return(rented);
        }
    }

    /// <summary>Shares <paramref name="total"/> whole points among the parts: each part's balance gains its exact share
    /// of
    /// <paramref name="exact"/> (by its amount), takes its whole points, and the points left go to the largest balances
    /// (a point too many is taken back from the smallest), so the shares add up to the total and every balance stays
    /// within about a point of what its source is owed.</summary>
    static void ShareByBalance(ReadOnlySpan<(string Source, double Amount)> parts, double asked, double exact,
        int total,
        Dictionary<string, double> balances, Span<int> shares)
    {
        shares.Clear();
        if (!(exact > 0) && total == 0) return;
        long given = 0;
        for (int i = 0; i < parts.Length; i++)
        {
            if (!Valid(parts[i].Amount)) continue;
            double balance = balances.GetValueOrDefault(parts[i].Source) + exact * (parts[i].Amount / asked);
            int whole = balance > 0 ? (int)Math.Min(int.MaxValue, Math.Floor(balance + 1e-9)) : 0;
            shares[i] = whole;
            given += whole;
            balances[parts[i].Source] = balance - whole;   // taken at once: a source named twice is not counted twice
        }
        // Too many (a listener's spend or a carry debt made the pool's total smaller): take back from the smallest
        // balances.
        while (given > total)
        {
            int worst = -1;
            for (int i = 0; i < parts.Length; i++)
                if (shares[i] > 0
                    && (worst < 0 || balances[parts[i].Source] < balances[parts[worst].Source])) worst = i;
            if (worst < 0) break;
            shares[worst]--;
            balances[parts[worst].Source] += 1;
            given--;
        }
        // Too few: the points the floors left go to the largest balances.
        while (given < total)
        {
            int best = -1;
            for (int i = 0; i < parts.Length; i++)
                if (Valid(parts[i].Amount)
                    && (best < 0 || balances[parts[i].Source] > balances[parts[best].Source])) best = i;
            if (best < 0) break;
            shares[best]++;
            balances[parts[best].Source] -= 1;
            given++;
        }
        // A balance further than a few points from zero is not rounding (a listener's spend): it is not carried.
        for (int i = 0; i < parts.Length; i++)
            if (Valid(parts[i].Amount)) balances[parts[i].Source] = Math.Clamp(balances[parts[i].Source], -4, 4);
        static bool Valid(double amount) => double.IsFinite(amount) && amount > 0;
    }

    /// <summary>Adds <paramref name="amount"/> to the carried fraction and takes the whole points out of it.</summary>
    static int Take(ref double carry, double amount)
    {
        double total = carry + amount;
        double whole = Math.Clamp(Math.Floor(total + 1e-9), 0, int.MaxValue);
        carry = Math.Max(total - whole,
            -4);   // a debt is a floor's fraction; a larger one is not ours (a listener's spend)
        return (int)whole;
    }

    /// <summary>Shares <paramref name="total"/> by each part's amount in whole points. Each part gets its share rounded
    /// down and the points left over go to the parts with the largest fractions (the largest part takes them all in a
    /// list too long to rank), so the shares always add up to the total.</summary>
    static void Share(ReadOnlySpan<(string Source, double Amount)> parts, double asked, int total, int largest,
        Span<int> shares)
    {
        long given = 0;
        for (int i = 0; i < parts.Length; i++)
        {
            double amount = parts[i].Amount;
            shares[i] = double.IsFinite(amount) && amount > 0 ? (int)Math.Clamp(Math.Floor(total * (amount / asked)), 0,
                total) : 0;
            given += shares[i];
        }
        long left = total - given;
        if (parts.Length <= StackParts)
        {
            Span<bool> bumped = stackalloc bool[StackParts];
            for (; left > 0 && left < parts.Length; left--)
            {
                int best = -1;
                double bestFraction = -1;
                for (int i = 0; i < parts.Length; i++)
                {
                    double amount = parts[i].Amount;
                    if (bumped[i] || !double.IsFinite(amount) || amount <= 0) continue;
                    double fraction = total * (amount / asked) - shares[i];
                    if (fraction > bestFraction) (best, bestFraction) = (i, fraction);
                }
                if (best < 0) break;
                bumped[best] = true;
                shares[best]++;
            }
        }
        shares[largest] = (int)Math.Clamp(shares[largest] + left, 0, int.MaxValue);
    }
}
