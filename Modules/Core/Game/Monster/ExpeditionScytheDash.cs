using GameServer.Core;

public static partial class Game
{
    internal const int ExpeditionScytheDash = 10529, ExpeditionScytheDashHit = 7269;

    internal static MonsterAttack BuildExpeditionScytheDash(SkillCatalog catalog, MonsterAttack attack) => attack with
    {
        Effect = ExpeditionScytheDash, Ranged = true, StationaryAttack = true, Range = 49,
        Seconds = catalog.CastTimeMs(ExpeditionScytheDash) / 1000d,
    };

    static (int X, int Y) ExpeditionScytheLanding(Player player, SpawnedMonster m, (int X, int Y) start, (int X, int Y) target)
    {
        var stats = GolemData.Skill(SkillsFor(player), ExpeditionScytheDash, m.Level).Stats;
        double distance = Dist(start, target);
        double travel = Math.Max(stats.GetValueOrDefault(Stat.LeapSlamMinimumDistance),
            distance + stats.GetValueOrDefault(Stat.Of("walk_emerge_extra_distance")));
        var (dx, dy) = target == start ? m.Walk.Facing(AreaTime(player)) : (target.X - start.X, target.Y - start.Y);
        double magnitude = Math.Max(1, Math.Sqrt(dx * dx + dy * dy));
        var intended = (start.X + (int)Math.Round(travel * dx / magnitude), start.Y + (int)Math.Round(travel * dy / magnitude));
        return ArenaHazards.Landing(player, m, start, intended);
    }

    static async Task RunExpeditionScytheDash(Player player, uint id, SpawnedMonster m, int action,
        double start, double seconds, (int X, int Y) end)
    {
        if (m.Variety is not { } variety || ClientTables.TableOrNull("GeometryAttack")?.Row(765) is not { } geometry)
            return;
        var raw = BossKits.AttackFor(player, variety, m.Level, ExpeditionScytheDashHit, 0);
        var hit = raw with { Effect = ExpeditionScytheDashHit,
            Damage = m.Effects.Hit(raw.Damage, m.Level, raw.SkillPhysicalToCold) };
        var alreadyHit = new HashSet<uint>();
        var instance = player.Instance;
        double begins = start + seconds * (.833 / 2), ends = start + seconds * (1.166 / 2);
        bool Current() => ReferenceEquals(player.Instance, instance) && MonsterActionCurrent(player, id, m, action);
        if (!await WaitMonsterActionTime(player, id, m, action, begins)) return;
        using (ProjectileMutation(player))
        {
            if (!Current()) return;
            m.ClientActionWalkStop = null;
            m.Walk.Slide(end.X, end.Y, ends - begins, AreaTime(player));
        }

        double cadence = Math.Max(1, geometry.Int("__col26")) / 1000d;
        double radius = geometry.Int("__col7") * m.Effects.AreaScaleFactor / 2;
        for (double at = begins; ; at = Math.Min(at + cadence, ends))
        {
            if (!await WaitMonsterActionTime(player, id, m, action, at)) return;
            var contact = m.Walk.Position(AreaTime(player));
            foreach (var peer in player.Frames.Players())
                if (ReferenceEquals(peer.Instance, instance))
                    await ArenaHazards.Hit(peer, id, m, hit, point => Dist(point, contact) <= radius, Current,
                        minionFactor: 1, actorSource: true, affectsMinions: true, contact: alreadyHit.Add);
            if (at >= ends) break;
        }
    }
}
