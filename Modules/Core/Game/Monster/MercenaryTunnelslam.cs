using GameServer.Core.World;

public static partial class Game
{
    internal const int UtulaRemoteSlam = 6781, MercenaryTunnelslam = 6783;
    // shortcut: distance, radius and travel speed use local estimates until UtulaRemoteSlam geometry is measured.
    internal const int TunnelslamReach = 45, TunnelslamRadius = 14, TunnelslamTravelSpeed = 35;

    static void ReleaseMercenaryTunnelslam(Player player, uint id, SpawnedMonster source, MonsterAttack attack,
        (int X, int Y) from, (int X, int Y) aim, ushort sequence)
    {
        var area = player.Area;
        var instance = player.Instance;
        var impact = from;
        foreach (var cell in ClientPathfinder.Line(from, aim))
        {
            if (cell.X < 0 || cell.Y < 0 || cell.X >= player.Layout.GridW || cell.Y >= player.Layout.GridH
                || !player.Layout.WalkableFor(cell.X, cell.Y, 0) || player.Barrier.Contains(cell)) break;
            if (Dist(from, cell) > TunnelslamReach) break;
            impact = cell;
        }
        if (impact == from) return;

        double radius = attack.AreaRadius * source.Effects.AreaScaleFactor;
        double travel = Math.Max(.12, Dist(from, impact) / TunnelslamTravelSpeed);
        const string art = "Metadata/Effects/Spells/monsters_effects/BlacksmithGolem/Remote_slam/";
        MonsterAreaAfter(player, area, travel, async () =>
        {
            if (instance is null || AreaViewer(player, instance, area) is not { } view) return;
            bool Current(Player peer) => MonsterAreaAlive(area, id, source)
                && !MonsterDamageSuppressed(source, AreaTime(peer));
            if (!Current(view)) return;
            _ = SpawnMonsterEffectObject(view, instance, area, impact, art + "BSgolem_upheaval_impact.ao", .5);
            int Trace(int x, int y) => x < 0 || y < 0 || x >= view.Layout.GridW || y >= view.Layout.GridH
                || view.Barrier.Contains((x, y)) ? 0
                : view.Layout.Sight?.Invoke(x, y) ?? (view.Layout.WalkableFor(x, y, 0) ? 1 : 0);
            bool Coverage((int X, int Y) at) => !ClientPathfinder.LineBelow(impact, at, Trace, 1);
            foreach (var peer in AreaPlayersIn(instance, area))
                await MonsterPeerAreaHit(peer, area, id, source, attack, impact, radius, sequence,
                    coverage: Coverage, current: () => Current(peer));
        });
    }
}
