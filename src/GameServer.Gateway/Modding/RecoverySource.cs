using System.Buffers;
using System.Runtime.CompilerServices;

/// <summary>The ambient source of the recovery work running now, for <see cref="GameEvents.PlayerRecovered"/>. <see cref="Enter"/>
/// sets it until the returned scope is disposed (restoring the previous one); <see cref="AsyncLocal{T}"/> carries it into awaits
/// and tasks started inside. Outside any scope it reads "other".</summary>
public static class RecoverySourceScope
{
    static readonly AsyncLocal<string?> current = new();
    // While no mod listens, scopes live in a per-thread slot instead (no allocation); see DamageSourceScope.
    [ThreadStatic] static string? light;
    [ThreadStatic] static string?[]? lightStack;
    [ThreadStatic] static int lightDepth;

    /// <summary>The recovery source in effect: "regen", "leech", "recoup", "onHit" (life, mana or energy shield gained on hit: not leech),
    /// "onKill", "onBlock", "flask", "esRecharge" (energy shield recharge, apart from its regeneration), "skill", or "other" outside any scope.</summary>
    public static string Current => light ?? current.Value ?? "other";

    /// <summary>Source of a pool change whose recovery its caller reports with <see cref="RecoveryReport.Split"/>;
    /// <see cref="RecoveryReport.Pool"/> skips it.</summary>
    public const string Suppressed = "\0suppressed";

    /// <summary>Makes <paramref name="source"/> the ambient one until the scope is disposed. Allocation-free while no mod listens
    /// to <see cref="GameEvents.PlayerRecovered"/>; scopes must be disposed on the thread that entered them.</summary>
    public static IDisposable Enter(string source)
    {
        if (!GameEvents.PlayerRecovered.Any)
        {
            var stack = lightStack ??= new string?[8];
            if (lightDepth == stack.Length) Array.Resize(ref stack, lightDepth * 2);
            lightStack = stack;
            stack[lightDepth++] = light;
            light = source;
            return LightScope.Instance;
        }
        var previous = current.Value;
        var previousLight = light;
        light = null;
        current.Value = source;
        return new Restore(previous, previousLight);
    }

    /// <summary>Enters <see cref="Suppressed"/>: the nested pool changes are not reported on their own.</summary>
    public static IDisposable Suppress() => Enter(Suppressed);

    sealed class Restore(string? previous, string? previousLight) : IDisposable
    {
        public void Dispose() { current.Value = previous; light = previousLight; }
    }

    sealed class LightScope : IDisposable
    {
        public static readonly LightScope Instance = new();
        public void Dispose()
        {
            if (lightDepth == 0) { light = null; return; }
            light = lightStack![--lightDepth];
            lightStack[lightDepth] = null;
        }
    }
}

/// <summary>Reports a pool's recovery to mods. Callers pass the pool's value before and after the change and the amount the
/// recovery attempted to add; the report is skipped entirely when no mod subscribes to <see cref="GameEvents.PlayerRecovered"/>.
/// Callers publish after the pool change is committed, so a listener sees (and may change) the new value.</summary>
public static class RecoveryReport
{
    /// <summary>Whole points are reported, so the fraction a report cannot carry stays here, per player and pool, and joins the
    /// next report: the amounts reported over time add up to the pool's actual change.</summary>
    sealed class Carries
    {
        public readonly double[] Gained = new double[3], Wasted = new double[3];
    }

    static readonly ConditionalWeakTable<Player, Carries> carries = new();

    static int PoolIndex(string pool) => pool switch { "life" => 0, "mana" => 1, "energyShield" => 2, _ => -1 };

    /// <summary>The most parts <see cref="Split"/> shares on the stack; a longer list uses a pooled buffer.</summary>
    const int StackParts = 16;

    /// <summary>Reports a recovery of <paramref name="pool"/> ("life", "mana", "energyShield") from <paramref name="before"/> to
    /// <paramref name="after"/>. <paramref name="attempted"/> is the recovery asked for; the part past the maximum is wasted.</summary>
    public static void Pool(Player player, string pool, string source, uint before, uint after, double attempted, uint cap = 0)
    {
        if (GameEvents.PlayerRecovered.Snapshot.IsEmpty || source == RecoverySourceScope.Suppressed) return;
        int amount = after > before ? (int)Math.Min(int.MaxValue, after - before) : 0;
        int wasted;
        int index = PoolIndex(pool);
        if (cap > 0 && index >= 0 && double.IsFinite(attempted) && attempted > 0)
        {
            // The pool's ceiling is known: a pool that ended there wasted the rest of the attempt, fractions included, which
            // are carried to the next report like Split's; a pool below it keeps its own fraction, so nothing is wasted.
            var own = carries.GetValue(player, _ => new Carries());
            lock (own)
            {
                if (after >= cap) wasted = Take(ref own.Wasted[index], Math.Max(0, before + Math.Min(attempted, uint.MaxValue) - after));
                else { own.Wasted[index] = 0; wasted = 0; }
            }
        }
        else wasted = double.IsFinite(attempted) && attempted > 0
            ? (int)Math.Clamp(Math.Floor(before + Math.Min(attempted, uint.MaxValue)) - after, 0, int.MaxValue) : 0;
        if (amount == 0 && wasted == 0) return;
        GameEvents.RunPlayerRecovered(player, pool, source, amount, wasted, player.Frames.Now(player));
    }

    /// <summary>Reports one pool change made of several recovery sources (regeneration, leech, recoup, ...) that a tick applies
    /// together. The gain is the pool's rise plus <paramref name="spent"/> (what the same tick subtracted for costs and drains, so
    /// spending does not hide recovery), never more than a point past the total asked (the pool's own carried fraction). The pool
    /// changes by whole points, so the sub-point remainder of the gain is carried to the next report instead of being rounded away.
    /// <paramref name="cap"/> is the highest value the pool could reach this tick (its maximum, or a lower recovery ceiling): when the
    /// pool ends there, the rest of the asked is wasted. Gain and waste are shared out by each part's amount (largest part takes the
    /// remainder), and one <see cref="GameEvents.PlayerRecovered"/> is raised per part with anything gained or wasted. Parts with
    /// no finite positive amount are ignored, and a total that is not finite is rejected.</summary>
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
        // With the pool's own carried fraction before and after (RecoveryPool.Advance's carry), the change is exact: the pool
        // plus its fraction, plus what the tick spent, never more than asked. Without it, spending next to a ceiling is
        // ambiguous (the pool can absorb a spend in its carry), so the change is the whole points moved, at most a point past the ask.
        double change = double.IsNaN(carryBefore)
            ? Math.Clamp(after - (double)before + spent, 0, asked + 1)
            : Math.Clamp(after + carryAfter - (before + carryBefore) + spent, 0, asked);
        double lost = after >= cap ? Math.Max(0, asked - change) : 0;
        int gain, waste;
        int index = PoolIndex(pool);
        if (index < 0) (gain, waste) = ((int)Math.Round(change), (int)Math.Round(lost));
        else
        {
            var own = carries.GetValue(player, _ => new Carries());
            lock (own)
            {
                gain = Take(ref own.Gained[index], change);
                waste = Take(ref own.Wasted[index], lost);
            }
        }
        if (gain == 0 && waste == 0) return;
        int[]? rented = null;
        Span<int> shares = parts.Length <= StackParts ? stackalloc int[2 * StackParts] : (rented = ArrayPool<int>.Shared.Rent(2 * parts.Length));
        try
        {
            var gained = shares.Slice(0, parts.Length);
            var wasted = shares.Slice(parts.Length, parts.Length);
            Share(parts, asked, gain, largest, gained);
            Share(parts, asked, waste, largest, wasted);
            double now = player.Frames.Now(player);
            for (int i = 0; i < parts.Length; i++)
                if (gained[i] != 0 || wasted[i] != 0)
                    GameEvents.RunPlayerRecovered(player, pool, parts[i].Source, gained[i], wasted[i], now);
        }
        finally
        {
            if (rented is not null) ArrayPool<int>.Shared.Return(rented);
        }
    }

    /// <summary>Adds <paramref name="amount"/> to the carried fraction and takes the whole points out of it.</summary>
    static int Take(ref double carry, double amount)
    {
        double total = carry + amount;
        double whole = Math.Clamp(Math.Floor(total + 1e-9), 0, int.MaxValue);
        carry = Math.Max(total - whole, -4);   // a debt is a floor's fraction; a larger one is not ours (a listener's spend)
        return (int)whole;
    }

    /// <summary>Shares <paramref name="total"/> by each part's amount in whole points. Each part gets its share rounded down and
    /// the points left over go to the parts with the largest fractions (the largest part takes them all in a list too long to
    /// rank), so the shares always add up to the total.</summary>
    static void Share(ReadOnlySpan<(string Source, double Amount)> parts, double asked, int total, int largest, Span<int> shares)
    {
        long given = 0;
        for (int i = 0; i < parts.Length; i++)
        {
            double amount = parts[i].Amount;
            shares[i] = double.IsFinite(amount) && amount > 0 ? (int)Math.Clamp(Math.Floor(total * (amount / asked)), 0, total) : 0;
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
