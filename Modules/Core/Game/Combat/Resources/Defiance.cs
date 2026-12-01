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
        public readonly List<double> Expiry = [];
        public double NextGainAt = double.NegativeInfinity;
    }

    static readonly Store<Player, DefianceState> DefianceStates = new();

    /// <summary>The player's current Defiance.</summary>
    public static int DefianceCount(Player player) =>
        DefianceStates.TryGetValue(player, out var state) ? state.Expiry.Count : 0;

    // Compared with the area's buff, not a sent count, so a new area gets it again.
    static void SyncDefianceBuff(Player player, DefianceState state)
    {
        int count = state.Expiry.Count;
        if (count > 0)
        {
            var stacks = (ushort)Math.Min(count, ushort.MaxValue);
            if (player.Area.Buffs.Get(player.Id, DefianceBuffRow, player.Id)?.Stacks != stacks)
                player.Area.Buffs.Set(player.Id, new(DefianceBuffRow, player.Id, Stacks: stacks));
        }
        else if (player.Area.Buffs.Has(player.Id, DefianceBuffRow, player.Id))
            player.Area.Buffs.Clear(player.Id, DefianceBuffRow, player.Id);
    }

    /// <summary>Drops the Defiance whose 10 seconds are over. Call in the area's frame.</summary>
    public static void AdvanceDefianceLocked(Player player, double now)
    {
        if (!DefianceStates.TryGetValue(player, out var state)) return;
        state.Expiry.RemoveAll(until => until <= now);
        SyncDefianceBuff(player, state);
    }

    /// <summary>Gains a Defiance after an enemy hit took Life, at most once per the stat's interval; reaching the
    /// "lose all" count drops them all. Call in the area's frame.</summary>
    static void GainDefianceOnLifeLossLocked(Player player, double now)
    {
        var stats = CharacterPlayerStats(player);
        int intervalMs = stats.GetValueOrDefault(Stat.GainDefianceWhenLoseLifeToHitOncePerXMs);
        if (intervalMs <= 0 || stats.GetValueOrDefault(Stat.CannotGainDefianceFromHitLifeLoss) != 0
            || player.PlayerLife == 0) return;
        var state = DefianceStates.GetValue(player, static _ => new());
        if (now < state.NextGainAt) return;
        state.NextGainAt = now + intervalMs / 1000.0;
        state.Expiry.RemoveAll(until => until <= now);
        state.Expiry.Add(now + DefianceSeconds);
        int loseAll = stats.GetValueOrDefault(Stat.LoseAllDefianceOnReachingXDefiance);
        if (loseAll > 0 && state.Expiry.Count >= loseAll) state.Expiry.Clear();
        Console.WriteLine($"[gateway] {player.Character.Name} Defiance {state.Expiry.Count}");
        SyncDefianceBuff(player, state);
    }

    /// <summary>The missing unreserved Life percentage the current Defiance gains before an enemy hit.</summary>
    static long DefianceLifeBeforeHitPct(Player player, IReadOnlyDictionary<uint, int> stats) =>
        (long)stats.GetValueOrDefault(Stat.MissingUnreservedLifePctGainedAsLifeBeforeHitPerDefiance) * DefianceCount(player);

    public static void ClearDefiance(Player player)
    {
        if (!DefianceStates.TryGetValue(player, out var state)) return;
        state.Expiry.Clear();
        state.NextGainAt = double.NegativeInfinity;
        SyncDefianceBuff(player, state);
    }
}
