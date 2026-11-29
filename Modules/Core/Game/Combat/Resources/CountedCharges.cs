using System.Runtime.CompilerServices;

public static partial class Game
{
    /// <summary>A kind of charge the fx tables name that is not an Endurance, Frenzy or Power Charge (Voidfletcher's
    /// "void"): its timed rule says how it is gained (EveryStat, the stat's value times SecondsPerUnit is the period,
    /// Count each period) and which stat holds its maximum. A "charge" action gains it, and spends one with "does":
    /// "lose_one", which stops the rest of its rule when none is held.</summary>
    public sealed record CountedCharge(string Name, uint EveryStat, double SecondsPerUnit, int Count, uint MaximumStat);

    static volatile Dictionary<string, CountedCharge> _countedCharges = new(StringComparer.Ordinal);

    public static void LoadCountedCharges(IEnumerable<CountedCharge> charges) =>
        _countedCharges = charges.ToDictionary(c => c.Name, StringComparer.Ordinal);

    public static bool IsCountedCharge(string? name) => name is not null && _countedCharges.ContainsKey(name);

    sealed class CountedState { public int Count; public double Last = double.NaN; }
    static readonly ConditionalWeakTable<Player, Dictionary<string, CountedState>> CountedOf = new();

    /// <summary>How many of the charge the actor holds now. Counted when looked at, from the time of the last gain, so
    /// nothing ticks; at the maximum nothing builds up, and the next one starts counting when one is spent.</summary>
    internal static int CountedChargesLocked(Player player, string name, double now)
    {
        if (!_countedCharges.TryGetValue(name, out var kind)) return 0;
        var stats = StatSourceValues(player);
        int maximum = stats.GetValueOrDefault(kind.MaximumStat);
        var all = CountedOf.GetOrCreateValue(player);
        if (maximum <= 0) { all.Remove(name); return 0; }
        if (!all.TryGetValue(name, out var state)) all[name] = state = new();
        double every = stats.GetValueOrDefault(kind.EveryStat) * kind.SecondsPerUnit;
        if (double.IsNaN(state.Last) || now < state.Last) state.Last = now;
        if (every > 0)
        {
            int periods = (int)Math.Min(maximum, (now - state.Last) / every);
            if (periods > 0)
            {
                state.Count = Math.Min(maximum, state.Count + periods * Math.Max(1, kind.Count));
                state.Last += periods * every;
            }
        }
        state.Count = Math.Min(state.Count, maximum);
        if (state.Count >= maximum) state.Last = now;
        return state.Count;
    }

    internal static void GainCountedChargesLocked(Player player, string name, int count, double now)
    {
        if (count <= 0 || !_countedCharges.TryGetValue(name, out var kind)) return;
        int maximum = StatSourceValues(player).GetValueOrDefault(kind.MaximumStat);
        CountedChargesLocked(player, name, now);
        if (CountedOf.TryGetValue(player, out var all) && all.TryGetValue(name, out var state))
            state.Count = Math.Min(maximum, state.Count + count);
    }

    /// <summary>Spends one of the charge; false when none is held.</summary>
    internal static bool TakeCountedChargeLocked(Player player, string name, double now)
    {
        if (CountedChargesLocked(player, name, now) <= 0 || !CountedOf.TryGetValue(player, out var all)
            || !all.TryGetValue(name, out var state)) return false;
        state.Count--;
        return true;
    }
}
