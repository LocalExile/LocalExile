public static partial class Game
{
    sealed record BoundFateRoll(EquipmentRotation Rotation, long Period, int Choice);
    static readonly RuleTable<Player, EquipmentRotation> BoundFateRotations = new();
    static readonly RuleTable<Player, BoundFateRoll> BoundFateRolls = new();

    // BuffDefinitions 2260–2265, one phase at a time.
    static readonly uint[] BoundFateStats =
    [
        Stat.AlwaysCrit, Stat.AlwaysTakeCriticalStrikes,
        Stat.AttacksNeverHitYou, Stat.AttacksAlwaysHitYou,
        Stat.BaseExtraDamageRolls, Stat.BaseEnemyExtraDamageRolls,
    ];

    static void AddBoundFateStats(Player player, Dictionary<uint, int> sources)
    {
        if (ReconcileEquipmentRotation(player, sources, Stat.HinekoraBeltEvery5SecondsRotatingBuff, BoundFateRotations) is not { } rotation)
        {
            BoundFateRolls.Remove(player);
            return;
        }
        const double seconds = 5;
        double now = ResourceEffectsTime(player), elapsed = rotation.Elapsed(now);
        long period = (long)(elapsed / seconds);
        if (!BoundFateRolls.TryGetValue(player, out var roll) || !ReferenceEquals(roll.Rotation, rotation) || roll.Period != period)
        {
            roll = new(rotation, period, AreaRng(player).Next(BoundFateStats.Length));
            BoundFateRolls.AddOrUpdate(player, roll);
        }
        uint stat = BoundFateStats[roll.Choice];
        sources[stat] = ActorScale.Saturate((long)sources.GetValueOrDefault(stat) + 1);
        StatsChangeAt(now + seconds - elapsed % seconds, () => ResourceEffectsTime(player));
    }
}
