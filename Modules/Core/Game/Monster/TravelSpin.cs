using GameServer.Core;
public static partial class Game
{
    internal static bool IsTravelSpin(MonsterCatalog.Variety? variety, int? effect) =>
        (variety?.Row, effect) is (4307, 2573) or (3148, 2559);

    internal static async Task TravelSpin(Player player, uint id, SpawnedMonster m, int action,
        MonsterAttack a, double start, double seconds, ushort sequence, (int X, int Y) aim)
    {
        var origin = m.Walk.Position(start);
        var direction = GroundSlamWave.Direction(origin, aim);
        int extra = GolemData.Skill(SkillsFor(player), a.Effect!.Value, m.Level).Stats.GetValueOrDefault(Stat.CycloneExtraDistance);
        var end = ArenaHazards.Landing(player, m, origin,
            (aim.X + (int)Math.Round(extra * direction.X), aim.Y + (int)Math.Round(extra * direction.Y)));
        m.Walk.Slide(end.X, end.Y, seconds, start);
        var trail = CycloneTrailOf(player, id, m, a.Effect.Value, origin);
        for (double t = .2; t < seconds; t += .4)
        {
            if (!await WaitMonsterActionTime(player, id, m, action, start + t)) return;
            if (trail is not null) await trail.Follow(m.Walk.Position(start + t));
            await MonsterAreaHit(player, id, m, a, action, m.Walk.Position(start + t), a.AreaRadius, sequence);
        }
        if (trail is not null && await WaitMonsterActionTime(player, id, m, action, start + seconds))
            await trail.Follow(m.Walk.Position(start + seconds));
    }
}
