using GameServer.Core.World;

public static partial class Game
{
    const int AscendedDominanceSunderDefault = 5645, AscendedDominanceSunderCelestial = 5646;
    const int DominanceSunderLength = 60;
    const float DominanceSunderStep = .033f;

    static readonly RuleTable<GolemState.Golem, List<DominanceSunderWave>> DominanceSunderWaves = new();

    static bool AscendedDominanceSunder(int effect) => effect is AscendedDominanceSunderDefault or AscendedDominanceSunderCelestial;

    static void BeginAscendedDominanceSunderLocked(Player player, GolemState.Golem sentinel, GolemState.Action action,
        (int X, int Y) origin, double now)
    {
        var direction = GroundSlamWave.Direction(origin, action.Aim);
        if (direction == default) direction = sentinel.Monster.Walk.Facing(now);
        var intended = (origin.X + SunderGridRound(direction.X * DominanceSunderLength),
            origin.Y + SunderGridRound(direction.Y * DominanceSunderLength));
        int Floor(int x, int y) => player.Layout.WalkableFor(x, y, 0) && !player.Barrier.Contains((x, y)) ? 1 : 0;
        var end = ClientPathfinder.LineBelow(origin, intended, Floor, 1, out var last) ? last : intended;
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
                steps++;
                elapsed += DominanceSunderStep;
                var centre = (origin.X + SunderGridRound((end.X - origin.X) * progress),
                    origin.Y + SunderGridRound((end.Y - origin.Y) * progress));
                int stage = (int)(elapsed / DominanceSunderStep);
                double halfWidth = (14 + stage * GolemStat(ability.Stats, Stat.OldSunderAdditionalWidthPerStage)) / 2d;
                Contact(player, sentinel, centre, halfWidth, now);
                if (progress >= 1 || length == 0) return true;
                progress = Math.Min(1, progress + DominanceSunderStep * (65f / .6f) / length);
            }
            return false;
        }

        void Contact(Player player, GolemState.Golem sentinel, (int X, int Y) centre, double halfWidth, double now)
        {
            const double contactRadius = 5;
            foreach (var (id, target) in player.Area.MonstersNear(centre, halfWidth + contactRadius + 16).ToArray())
            {
                if (!MinionMayTarget(target) || attempted.Contains(id)) continue;
                var at = target.Walk.Position(now);
                int dx = at.X - centre.X, dy = at.Y - centre.Y;
                double forward = dx * direction.X + dy * direction.Y;
                double side = Math.Max(0, Math.Abs(dy * direction.X - dx * direction.Y) - halfWidth);
                double reach = contactRadius + LivingCollision.Size(target);
                if (forward * forward + side * side > reach * reach || !MinionHasClearShot(player, centre, at, 0)) continue;
                attempted.Add(id);
                if (!GolemHitLocked(player, sentinel, ability, id, target, now)) continue;
                double more = Math.Max(0, 1 + GolemStat(ability.Stats, Stat.ShockwaveSlamExplosionDamagePlusPctFinal) / 100d);
                foreach (var (otherId, enemy) in player.Area.MonstersNear(at, ability.Radius + 16).ToArray())
                {
                    if (otherId == id || !MinionMayTarget(enemy)) continue;
                    var there = enemy.Walk.Position(now);
                    if (Dist(at, there) <= ability.Radius + LivingCollision.Size(enemy) && MinionHasClearShot(player, at, there, 0))
                        ResolveGolemHitLocked(player, sentinel, ability, otherId, enemy, now, more, false, skipEvasion: true);
                }
            }
        }
    }
}
