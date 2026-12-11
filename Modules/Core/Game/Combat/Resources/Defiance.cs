public static partial class Game
{
    // Defy Pain (Berserker): "Gain Defiance for 10 seconds on losing Life to an Enemy Hit, no more than once every
    // {gain_defiance_when_lose_life_to_hit_once_per_x_ms} seconds", "Gain {missing_unreserved_life_%_gained_as_life_before_hit_per_defiance}%
    // of Missing Unreserved Life before being Hit by an Enemy Per Defiance" and "Lose all Defiance when you reach
    // {lose_all_defiance_on_reaching_x_defiance} Defiance". Each Defiance keeps its own 10 seconds.
    // BuffDefinitions[1859] defiance shows the count.
    public const ushort DefianceBuffRow = 1859;
    const double DefianceSeconds = 10;

    sealed class DefianceState
    {
        public readonly Queue<double> Expiry = new();
        public double NextGainAt = double.NegativeInfinity;
        public GameArea? ShownIn;

        public void Expire(double now)
        {
            while (Expiry.TryPeek(out double until) && until <= now) Expiry.Dequeue();
        }
    }

    static readonly Store<Player, DefianceState> DefianceStates = new();

    static void ShowDefiance(Player player, DefianceState state)
    {
        int count = state.Expiry.Count;
        if (count > 0)
        {
            state.ShownIn = player.Area;
            state.ShownIn.Buffs.Set(player.Id, new(DefianceBuffRow, player.Id, Stacks: (ushort)Math.Min(count, ushort.MaxValue)));
        }
        else if (state.ShownIn is { } area)
        {
            if (area == player.Area) area.Buffs.Clear(player.Id, DefianceBuffRow, player.Id);
            state.ShownIn = null;
        }
    }

    // A hit may commit at a stack's deadline before the resource tick has removed it.
    static int CurrentDefiance(Player player, double now)
    {
        if (!DefianceStates.TryGetValue(player, out var state) || state.Expiry.Count == 0) return 0;
        int previous = state.Expiry.Count;
        state.Expire(now);
        if (previous != state.Expiry.Count || state.ShownIn != player.Area) ShowDefiance(player, state);
        return state.Expiry.Count;
    }

    public static void AdvanceDefianceLocked(Player player, double now) => CurrentDefiance(player, now);

    /// <summary>Gains a Defiance after an enemy hit took Life, at most once per the stat's interval; reaching the
    /// "lose all" count drops them all. Call in the area's frame.</summary>
    static void GainDefianceOnLifeLossLocked(Player player, double now, IReadOnlyDictionary<uint, int> stats)
    {
        int intervalMs = stats.GetValueOrDefault(Stat.GainDefianceWhenLoseLifeToHitOncePerXMs);
        if (intervalMs <= 0 || stats.GetValueOrDefault(Stat.CannotGainDefianceFromHitLifeLoss) != 0
            || player.PlayerLife == 0) return;
        if (!DefianceStates.TryGetValue(player, out var state)) state = DefianceStates.GetValue(player, static _ => new());
        if (now < state.NextGainAt) return;
        state.NextGainAt = now + intervalMs / 1000.0;
        state.Expire(now);
        state.Expiry.Enqueue(now + DefianceSeconds);
        int loseAll = stats.GetValueOrDefault(Stat.LoseAllDefianceOnReachingXDefiance);
        if (loseAll > 0 && state.Expiry.Count >= loseAll) state.Expiry.Clear();
        if (GameServer.Core.Diagnostics.ServerTrace.Combat)
            Console.WriteLine($"[gateway] {player.Character.Name} Defiance {state.Expiry.Count}");
        ShowDefiance(player, state);
    }

    public static void ClearDefiance(Player player)
    {
        if (!DefianceStates.TryGetValue(player, out var state)) return;
        state.Expiry.Clear();
        ShowDefiance(player, state);
        DefianceStates.Remove(player);
    }
}
