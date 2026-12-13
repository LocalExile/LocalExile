using GameServer.Core.Projectiles;

public static partial class Game
{
    internal static bool IsLegionArrowRain(MonsterCatalog.Variety? variety, int? effect) =>
        (variety?.Row, effect) is (7699, 1544) or (7709, 1543);

    internal static void ScheduleLegionArrowRain(Player player, uint id, SpawnedMonster caster, MonsterAttack attack,
        (int X, int Y) aim)
    {
        if (attack.Effect is not int effect) return;
        var stats = GolemData.Skill(SkillsFor(player), effect, caster.Level).Stats;
        int count = Math.Clamp(1 + stats.GetValueOrDefault(Stat.NumberOfAdditionalArrows)
            + caster.Effects[Stat.NumberOfAdditionalProjectiles], 1, 64);
        var instance = player.Instance;
        var targets = instance.Presence.PlayersExcept(player.Id).Prepend(player)
            .Where(p => !p.Closed && !p.LeavingArea && p.PlayerLife > 0 && ReferenceEquals(p.Instance, instance))
            .Select(p => ProjectileSession.Vector(p.Walk.Position(AreaTime(p)))).ToArray();
        double scale = caster.Effects.AreaScaleFactor;
        double radius = (attack.AreaRadius > 0 ? attack.AreaRadius : 10) * scale;
        var center = ProjectileSession.Vector(aim);
        var landings = RainLandings("RainOfArrows", center, count, 24 * scale, targets, AreaRng(player))
            .OrderBy(point => (point - center).Length).ToArray();

        for (int i = 0; i < landings.Length; i++)
        {
            var at = ((int)Math.Round(landings[i].X), (int)Math.Round(landings[i].Y));
            if (!player.Layout.WalkableFor(at.Item1, at.Item2, 0) || player.Barrier.Contains(at)) continue;
            SendAfter(player, .35 + i * .04, async () =>
            {
                bool Current() => ReferenceEquals(player.Instance, instance) && MonsterPresent(player, id, caster);
                if (!Current()) return;
                foreach (var target in instance.Presence.PlayersExcept(player.Id).Prepend(player))
                    if (ReferenceEquals(target.Instance, instance))
                        await ArenaHazards.Hit(target, id, caster, attack, point => Dist(point, at) <= radius, Current);
            });
        }
    }
}
