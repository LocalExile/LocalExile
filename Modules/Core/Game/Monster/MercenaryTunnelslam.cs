public static partial class Game
{
    internal const int MercenaryTunnelslam = 6783;
    // shortcut: distance, radius and travel speed use local estimates until UtulaRemoteSlam geometry is measured.
    internal const int TunnelslamReach = 45, TunnelslamRadius = 14, TunnelslamTravelSpeed = 70;

    static void ReleaseMercenaryTunnelslam(Player player, uint id, SpawnedMonster source, MonsterAttack attack,
        (int X, int Y) from, (int X, int Y) aim, ushort sequence)
    {
        var area = player.Area;
        var direction = GroundSlamWave.Direction(from, aim);
        if (direction == default) return;

        var impact = from;
        for (int step = 1; step <= TunnelslamReach; step++)
        {
            var point = (from.X + (int)Math.Round(direction.X * step), from.Y + (int)Math.Round(direction.Y * step));
            if (!player.Layout.WalkableFor(point.Item1, point.Item2, 0) || player.Barrier.Contains(point)) break;
            impact = point;
        }
        if (impact == from) return;

        double radius = attack.AreaRadius * source.Effects.AreaScaleFactor;
        double travel = Dist(from, impact) / TunnelslamTravelSpeed;
        SendAfter(player, travel, async () =>
        {
            bool Current() => ReferenceEquals(player.Area, area) && MonsterPresent(player, id, source);
            if (!Current()) return;
            foreach (var peer in AreaPlayers(player).ToArray())
                await MonsterPeerAreaHit(peer, area, id, source, attack, impact, radius, sequence, current: Current);
        });
    }
}
