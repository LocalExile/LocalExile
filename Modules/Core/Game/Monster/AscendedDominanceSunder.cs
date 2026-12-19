using GameServer.Core.World;

public static partial class Game
{
    const int AscendedDominanceSunderDefault = 5645, AscendedDominanceSunderCelestial = 5646;
    const int DominanceSunderLength = 60;
    const float DominanceSunderStep = .033f;
    const double DominanceSunderHalfThickness = 2.5;

    static readonly RuleTable<GolemState.Golem, List<DominanceSunderWave>> DominanceSunderWaves = new();

    static bool AscendedDominanceSunder(int effect) => effect is AscendedDominanceSunderDefault or AscendedDominanceSunderCelestial;

    static void ClearAscendedDominanceSunderLocked(GolemState.Golem sentinel) => DominanceSunderWaves.Remove(sentinel);

    static bool DominanceSunderAlive(Player player, GolemState.Golem sentinel) =>
        CurrentGameWork && player.PlayerLife > 0 && GolemCurrent(player, sentinel)
        && !sentinel.Monster.Dead && sentinel.Monster.Life > 0;

    static int DominanceSunderSightCell(Player player, int x, int y)
    {
        var layout = player.Layout;
        if (layout.GridW > 0 && (uint)x >= (uint)layout.GridW
            || layout.GridH > 0 && (uint)y >= (uint)layout.GridH
            || player.SightBarrier.Contains((x, y))
            || player.ProjectileWalls.Contains((x, y)))
            return 0;
        return layout.Sight is { } sight ? sight(x, y) : (layout.WalkableFor(x, y, 0) ? 1 : 0);
    }

    static bool DominanceSunderClearLine(Player player, (int X, int Y) from, (int X, int Y) to)
    {
        if (!MinionHasClearShot(player, from, to, 0)) return false;
        if (from == to || player.SightBarrier.Count == 0 && player.ProjectileWalls.Count == 0) return true;
        return !ClientPathfinder.LineBelow(from, to, (x, y) =>
            player.SightBarrier.Contains((x, y)) || player.ProjectileWalls.Contains((x, y)) ? 0 : 1, 1);
    }

    static void BeginAscendedDominanceSunderLocked(Player player, GolemState.Golem sentinel, GolemState.Action action,
        (int X, int Y) origin, double now)
    {
        var direction = GroundSlamWave.Direction(origin, action.Aim);
        if (direction == default) direction = GroundSlamWave.Direction((0, 0), sentinel.Monster.Walk.Facing(now));
        if (direction == default) direction = (0, -1);
        var intended = (origin.X + SunderGridRound(direction.X * DominanceSunderLength),
            origin.Y + SunderGridRound(direction.Y * DominanceSunderLength));
        var end = ClientPathfinder.LineBelow(origin, intended, (x, y) => DominanceSunderSightCell(player, x, y), 1, out var last)
            ? last : intended;
        DominanceSunderWaves.GetOrCreateValue(sentinel).Add(new(action.Ability, origin, end, direction, now));
    }

    static int SunderGridRound(double distance) => (int)Math.Floor(distance + .5);

    static void TickAscendedDominanceSunderLocked(Player player, GolemState.Golem sentinel, double now)
    {
        if (!DominanceSunderWaves.TryGetValue(sentinel, out var waves)) return;
        for (int i = 0; i < waves.Count;)
        {
            if (waves[i].Advance(player, sentinel, now)) waves.RemoveAt(i);
            else i++;
            if (!DominanceSunderAlive(player, sentinel))
            {
                DominanceSunderWaves.Remove(sentinel);
                return;
            }
        }
        if (waves.Count == 0) DominanceSunderWaves.Remove(sentinel);
    }

    sealed class DominanceSunderWave(GolemState.Ability ability, (int X, int Y) origin, (int X, int Y) end,
        (double X, double Y) direction, double launched)
    {
        readonly HashSet<uint> attempted = [];
        readonly float length = (float)Dist(origin, end);
        float elapsed, progress;
        int steps;

        internal bool Advance(Player player, GolemState.Golem sentinel, double now)
        {
            // ShockwaveSlam advances a transverse line at 65 cells per 600 ms. The first contact uses the
            // caster's origin; the endpoint gets its own contact even when terrain shortened the wave.
            while (now >= launched + (steps + 1) * (double)DominanceSunderStep - 1e-6)
            {
                if (!DominanceSunderAlive(player, sentinel)) return true;
                steps++;
                elapsed += DominanceSunderStep;
                double stepTime = Math.Min(now, launched + steps * (double)DominanceSunderStep);
                var centre = (origin.X + SunderGridRound((end.X - origin.X) * progress),
                    origin.Y + SunderGridRound((end.Y - origin.Y) * progress));
                int stage = (int)(elapsed / DominanceSunderStep);
                double halfWidth = (14 + stage * GolemStat(ability.Stats, Stat.OldSunderAdditionalWidthPerStage)) / 2d;
                Contact(player, sentinel, centre, halfWidth, stepTime, now);
                if (!DominanceSunderAlive(player, sentinel) || progress >= 1 || length == 0) return true;
                progress = Math.Min(1, progress + DominanceSunderStep * (65f / .6f) / length);
            }
            return false;
        }

        void Contact(Player player, GolemState.Golem sentinel, (int X, int Y) centre, double halfWidth, double stepTime, double now)
        {
            double absX = Math.Abs(direction.X), absY = Math.Abs(direction.Y);
            double boxExtentX = DominanceSunderHalfThickness * absX + halfWidth * absY;
            double boxExtentY = DominanceSunderHalfThickness * absY + halfWidth * absX;
            double searchRadius = Math.Sqrt(halfWidth * halfWidth + DominanceSunderHalfThickness * DominanceSunderHalfThickness)
                + Math.Max(0, player.Area.SpatialGrid.MaxBody) * 0.42;
            foreach (var (id, target) in player.Area.MonstersNear(centre, searchRadius))
            {
                if (!DominanceSunderAlive(player, sentinel)) return;
                if (!MinionMayTarget(target) || target.WorldHidden || attempted.Contains(id)) continue;
                var at = target.Walk.Position(stepTime);
                int dx = at.X - centre.X, dy = at.Y - centre.Y;
                int size = Math.Max(0, LivingCollision.Size(target));
                double targetProj = size * (absX + absY);
                double forward = dx * direction.X + dy * direction.Y;
                double lateral = dy * direction.X - dx * direction.Y;
                if (Math.Abs(forward) > DominanceSunderHalfThickness + targetProj
                    || Math.Abs(lateral) > halfWidth + targetProj
                    || Math.Abs(dx) > boxExtentX + size
                    || Math.Abs(dy) > boxExtentY + size
                    || !DominanceSunderClearLine(player, origin, at)) continue;
                attempted.Add(id);
                if (!GolemHitLocked(player, sentinel, ability, id, target, now)) continue;
                if (!DominanceSunderAlive(player, sentinel)) return;
                int shockwaveRadius = (int)ability.Radius;
                if (shockwaveRadius <= 0) continue;
                double more = Math.Max(0, 1 + GolemStat(ability.Stats, Stat.ShockwaveSlamExplosionDamagePlusPctFinal) / 100d);
                foreach (var (otherId, enemy) in player.Area.MonstersNear(at, shockwaveRadius))
                {
                    if (!DominanceSunderAlive(player, sentinel)) return;
                    if (otherId == id || !MinionMayTarget(enemy) || enemy.WorldHidden) continue;
                    var there = enemy.Walk.Position(stepTime);
                    if (Dist(at, there) <= shockwaveRadius + Math.Max(0, LivingCollision.Size(enemy))
                        && DominanceSunderClearLine(player, at, there))
                        ResolveGolemHitLocked(player, sentinel, ability, otherId, enemy, now, more, false);
                }
            }
        }
    }
}
