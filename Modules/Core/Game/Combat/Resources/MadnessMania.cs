public static partial class Game
{
    // "You're the crazy one!" (Delirious Bloodline): while affected by Glorious Madness, every second each nearby enemy gets
    // one Mania stack. BuffDefinitions "maina" (row 1500): base_damage_taken_+%, action_speed_-%, life_recovery_rate_+% and
    // energy_shield_recovery_rate_+%, BuffLimit 15; the per-stack amounts and the 15 s are the passive's ReminderTextMania.
    const uint ManiaStat = Stat.InflictManiaOnNearbyEnemiesEverySecondWhileAffectedByGloriousMadness;
    internal static readonly EnemyStacks Mania = new("maina", "glorious_madness_mania", radius: Slayer.NearbyRadius, max: 15, seconds: 15,
        (Stat.BaseDamageTakenPlusPct, 4), (Stat.ActionSpeedMinusPct, 2), (Stat.LifeRecoveryRatePlusPct, -10), (Stat.EnergyShieldRecoveryRatePlusPct, -10));

    // Per player: only the pulse clock.
    sealed class ManiaState
    {
        public bool Enabled;
        public double NextTick;
        public object? Area;
    }

    static readonly RuleTable<Player, ManiaState> ManiaStates = new();
    // Set when any player of this load has had the stat: until then the stat build skips all of it.
    static volatile bool ManiaAny;

    // Called while the player's stats are built: whether the stat is on and Glorious Madness is up. Players without the
    // stat never get a state, so nothing runs for them.
    static void ManiaEnable(Player player, bool enabled)
    {
        if (!enabled)
        {
            if (ManiaAny && ManiaStates.TryGetValue(player, out var off)) off.Enabled = false;
            return;
        }
        ManiaAny = true;
        ManiaStates.GetValue(player, static _ => new()).Enabled = true;
    }

    static void ManiaReconcileLocked(Player player, double now, bool active)
    {
        if (!ManiaAny || !ManiaStates.TryGetValue(player, out var state)) return;
        if (!ReferenceEquals(state.Area, player.Area))
        {
            state.NextTick = 0;
            state.Area = player.Area;
        }
        if (active && state.Enabled && !player.Closed && !player.LeavingArea && player.PlayerLife > 0 && CurrentGameRules)
        {
            if (state.NextTick == 0) state.NextTick = now + 1;
            else if (now >= state.NextTick)
            {
                state.NextTick = now - state.NextTick > 1 ? now + 1 : state.NextTick + 1;
                Mania.PulseLocked(player, now);
            }
        }
        else state.NextTick = 0;
    }
}
