public static partial class Game
{
    // Salt and Scale (Velka Bloodline): "Inflict Barnacles on nearby Enemies every second". BuffDefinitions "barnicle" (row 2729):
    // base_self_chill_duration_-%, base_from_enemy_physical_damage_%_to_convert_to_cold and base_self_freeze_duration_-%,
    // BuffLimit 10; the 5% of each stack and the 30 s are the passive's reminder text.
    // The passive's BuffTemplate "CrustaceousGrowthBarnicleAura" (row 753) gives the 50-cell aura radius.
    internal static readonly EnemyStacks Barnacles = new("barnicle", "salt_and_scale_barnacles", radius: 50, max: 10, seconds: 30,
        (Stat.BaseSelfChillDurationMinusPct, -5), (Stat.BaseFromEnemyPhysicalDamagePctToConvertToCold, 5), (Stat.BaseSelfFreezeDurationMinusPct, -5));

    sealed class BarnacleClock { public double NextTick; public object? Area; }

    static readonly RuleTable<Player, BarnacleClock> BarnacleClocks = new();

    // The passive is looked up once a second, when a pulse is due.
    static void BarnaclesTickLocked(Player player, double now)
    {
        var clock = BarnacleClocks.GetValue(player, static _ => new());
        if (!ReferenceEquals(clock.Area, player.Area)) (clock.Area, clock.NextTick) = (player.Area, now + 1);
        if (now < clock.NextTick) return;
        clock.NextTick = now - clock.NextTick > 1 ? now + 1 : clock.NextTick + 1;
        if (!player.Closed && !player.LeavingArea && player.PlayerLife > 0 && CurrentGameRules
            && PlayerStat(player, Stat.LocalDisplayInflictBarnaclesOnNearbyEnemiesEverySecond) != 0)
            Barnacles.PulseLocked(player, now);
    }
}
