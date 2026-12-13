using GameServer.Core.Projectiles;
using static Game;
using static Program;

internal static class ErebixCurtain
{
    internal const int Payload = 6768;
    internal const string Projectile = "Metadata/Projectiles/DespairBearProjectile";

    internal static bool Handles(MonsterCatalog.Variety? variety, int? effect) =>
        variety?.Row == 6050 && effect is >= 6774 and <= 6777;

    internal static void Launch(Player player, uint id, SpawnedMonster monster, MonsterAttack attack,
        SkillCatalog.MonsterProjectileInfo shot, int action, ushort sequence, double startedAt, (int X, int Y) aim)
    {
        int effect = attack.Effect!.Value;
        var stats = GolemData.Skill(SkillsFor(player), effect, monster.Level).Stats;
        int count = stats.GetValueOrDefault(Stat.TriggerSpawnersMaxCount);
        int minDelay = stats.GetValueOrDefault(Stat.TriggerSpawnersTimeBetweenMinMs);
        int maxDelay = Math.Max(minDelay, stats.GetValueOrDefault(Stat.TriggerSpawnersTimeBetweenMaxMs));
        if (count <= 0 || minDelay <= 0) return;

        var area = player.Area;
        using var mutation = ProjectileMutation(player);
        var session = ProjectilesFor(player);
        if (!session.Active) return;
        session.Advance();
        double angle = (effect - 6774) * Math.PI / 2;
        double across = angle + Math.PI / 2;
        double due = startedAt;
        for (int index = 0; index < count; index++)
        {
            double lateral = (index - (count - 1) / 2d) * 14;
            var from = ((int)Math.Round(aim.X - 34 * Math.Cos(angle) + lateral * Math.Cos(across)),
                (int)Math.Round(aim.Y - 34 * Math.Sin(angle) + lateral * Math.Sin(across)));
            var to = ((int)Math.Round(from.Item1 + 68 * Math.Cos(angle)),
                (int)Math.Round(from.Item2 + 68 * Math.Sin(angle)));
            session.Schedule(Math.Max(session.Runtime.Now, ProjectileRuntime.Time(due)),
                () => ReferenceEquals(player.Area, area) && !monster.Dead && MonsterPresent(player, id, monster),
                () =>
                {
                    var use = MonsterProjectileUse(session, id, monster, attack with { Effect = Payload },
                        shot, action, orderedAim: to, sequence: sequence, releasedFrom: from);
                    return use with { Profile = use.Profile with { Range = 68 } };
                });
            due += (minDelay == maxDelay ? minDelay : AreaRng(player).Next(minDelay, maxDelay + 1)) / 1000d;
        }
    }
}
