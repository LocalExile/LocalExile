using GameServer.Core.Projectiles;
using GameServer.Core.World;

public static partial class Game
{
    internal const int KraitynSentryBlastRain = 5277;

    static void ReleaseKraitynSentryBlastRain(Player player, uint id, SpawnedMonster monster, MonsterAttack attack,
        (int X, int Y) aim, ushort sequence)
    {
        var session = ProjectilesFor(player);
        double radius = attack.AreaRadius * monster.Effects.AreaScaleFactor;
        if (!session.Active || radius <= 0 || attack.Damage.IsZero) return;

        var stats = GolemData.Skill(SkillsFor(player), KraitynSentryBlastRain, monster.Level).Stats;
        int count = Math.Clamp(1 + stats.GetValueOrDefault(Stat.NumberOfAdditionalArrows), 1, 16);
        double spacing = Math.Max(0, stats.GetValueOrDefault(Stat.BlastRainArrowDelayMs)) / 1000d;
        int fire = stats.GetValueOrDefault(Stat.SkillPhysicalDamagePctToConvertToFire);
        var payload = attack with
        {
            Damage = attack.Damage.Convert(new DamageConversion().AddSkill(DamageType.Physical, DamageType.Fire, fire)),
            Projectile = null,
        };

        var instance = player.Instance;
        bool Current() => session.Active && MonsterPresent(player, id, monster);
        double releasedAt = AreaTime(player);
        const double fallSeconds = .35; // Shared with ordinary Blast Rain's arrow-drop contact.
        // Leave a cell for integer landing coordinates so the aimed point remains inside each explosion.
        var points = RainLandings("BlastRain", ProjectileSession.Vector(aim), count,
            Math.Max(0, radius - 1), [], AreaRng(player));
        for (int i = 0; i < points.Count; i++)
        {
            var centre = ((int)Math.Round(points[i].X), (int)Math.Round(points[i].Y));
            long due = Math.Max(session.Runtime.Now, ProjectileRuntime.Time(releasedAt + fallSeconds + i * spacing));
            session.Runtime.Schedule(due, () =>
            {
                if (Current()) session.Enqueue(Impact);
            });

            async Task Impact()
            {
                foreach (var target in player.Frames.Players())
                {
                    bool CanHit() => Current() && !target.Closed && !target.LeavingArea
                        && ReferenceEquals(target.Instance, instance);
                    if (CanHit())
                        await MonsterDetachedAreaHit(target, id, monster, payload, centre, radius, sequence, CanHit);
                }
            }
        }
    }
}
