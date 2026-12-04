using GameServer.Core.Projectiles;

public static partial class Game
{
    internal const int ExileVaalColdSnap = 654;

    static void ReleaseExileVaalColdSnap(Player player, uint id, SpawnedMonster monster, MonsterAttack attack, ushort sequence)
    {
        var session = ProjectilesFor(player);
        if (!session.Active || attack.Ground is not { } ground) return;
        double now = AreaTime(player);
        var origin = monster.Walk.Position(now);
        double scale = monster.Effects.AreaScaleFactor;
        double reach = attack.AreaRadius * scale;
        double radius = ground.Radius * scale;
        if (radius <= 0) return;
        var hit = attack with { AreaRadius = radius, Ground = ground with { Radius = radius } };
        bool Current() => session.Active && MonsterPresent(player, id, monster);
        const int outerCrystals = 6;
        const double crystalInterval = 0.18;
        var toward = player.Walk.Position(now);
        double facing = Math.Atan2(toward.Y - origin.Y, toward.X - origin.X);
        for (int crystal = 0; crystal <= outerCrystals; crystal++)
        {
            double angle = facing + Math.Tau * (crystal - 1) / outerCrystals;
            double offset = crystal == 0 ? 0 : Math.Max(0, reach - radius);
            var at = ((int)Math.Round(origin.X + Math.Cos(angle) * offset),
                (int)Math.Round(origin.Y + Math.Sin(angle) * offset));
            if (!MeleeArcSight(player, origin, at)) continue;
            long due = Math.Max(session.Runtime.Now, ProjectileRuntime.Time(now + crystal * crystalInterval));
            session.Runtime.Schedule(due, () =>
            {
                if (Current()) session.Enqueue(() => MonsterDetachedAreaHit(player, id, monster, hit, at, radius, sequence, Current));
            });
        }
    }
}
