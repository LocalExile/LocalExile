public static partial class Game
{
    const int HarvestCrabFissures = 9806;

    internal static bool IsHarvestCrabFissures(MonsterCatalog.Variety? variety, int? effect) =>
        variety?.Row == 8627 && effect == HarvestCrabFissures;

    internal static MonsterAttack BuildHarvestCrabFissures(SkillCatalog catalog, MonsterAttack raw) => raw with
    {
        Effect = HarvestCrabFissures, Range = 50, Ranged = true, StationaryAttack = true,
        Projectile = null, Seconds = catalog.CastTimeMs(HarvestCrabFissures) / 1000d,
    };

    static async Task RunHarvestCrabFissures(Player player, uint id, SpawnedMonster caster, MonsterAttack attack,
        int action, double start, double seconds, (int X, int Y) origin, (int X, int Y) aim)
    {
        double at = start + seconds * (1.30156 / 2);
        if (!await WaitMonsterActionTime(player, id, caster, action, at)) return;
        var stats = GolemData.Skill(SkillsFor(player), HarvestCrabFissures, caster.Level).Stats;
        int count = Math.Clamp(stats.GetValueOrDefault(Stat.UpheavalNumberOfSpikes), 0, 16);
        var direction = GroundSlamWave.Direction(origin, aim);
        if (count == 0 || direction == default) return;

        var instance = player.Instance;
        double scale = caster.Effects.AreaScaleFactor;
        double radius = 8 * scale;
        double reach = stats.GetValueOrDefault(Stat.MainHandBaseMaximumAttackDistance, 50) * scale;
        for (int i = 0; i < count; i++)
        {
            var center = (origin.X + (int)Math.Round(direction.X * ((i + 1) * reach / count)),
                origin.Y + (int)Math.Round(direction.Y * ((i + 1) * reach / count)));
            if (!player.Layout.WalkableFor(center.Item1, center.Item2, 0) || player.Barrier.Contains(center)) break;
            SendAfter(player, i * .13, async () =>
            {
                bool Current() => ReferenceEquals(player.Instance, instance) && MonsterPresent(player, id, caster) && !caster.Dead;
                if (!Current()) return;
                foreach (var peer in instance.Presence.PlayersExcept(player.Id).Prepend(player))
                    if (ReferenceEquals(peer.Instance, instance))
                        await ArenaHazards.Hit(peer, id, caster, attack, point => Dist(point, center) <= radius,
                            Current, minionFactor: .5);
            });
        }
    }
}
