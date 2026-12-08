using GameServer.Core.World;
using static Game;

internal static class TituciusCharge
{
    internal const int MapVariety = 6094, FirstEffect = 7845, TriggeredOrbs = 7848;
    internal const double ImpactRadius = 13;

    internal static bool IsCharge(int? effect) => effect is >= FirstEffect and <= FirstEffect + 2;
    internal static bool IsOrbFollowup(MonsterCatalog.Variety variety, int effect) =>
        variety.Row == MapVariety && effect == TriggeredOrbs;

    internal static async Task ReleaseOrbs(Player player, uint id, SpawnedMonster boss, int action,
        (int X, int Y) from, (int X, int Y) at)
    {
        if (!MonsterActionCurrent(player, id, boss, action)
            || boss.Kit.FirstOrDefault(skill => skill.Effect == TriggeredOrbs)?.Attack is not { } payload) return;
        var stats = GolemData.Skill(SkillsFor(player), TriggeredOrbs, boss.Level).Stats;
        if (!RandomRolls.Chance(stats.GetValueOrDefault(Stat.CastOnTriggerChargeEventPct), 100, AreaRng(player))) return;
        int count = Math.Clamp(1 + stats.GetValueOrDefault(Stat.NumberOfAdditionalProjectiles), 1, 32);
        double forward = Math.Atan2(at.Y - from.Y, at.X - from.X);
        const string orb = "Metadata/Effects/Spells/monsters_effects/essence/necrobolt/heightoffset/firenecrobolt.ao";
        const string impact = "Metadata/Effects/Spells/monsters_effects/act8/titucius/shield_charge/impact.ao";
        var spots = new HashSet<(int X, int Y)>();
        for (int index = 0; index < count; index++)
        {
            if (!MonsterPresent(player, id, boss)) return;
            var spot = CampaignBossHelpers.RingSpot(player, at, forward + index * Math.Tau / count, 12);
            if (!spots.Add(spot)) continue;
            await PlaceMonsterMarker(player, id, boss, payload,
                new(.35 + index * .12, orb, impact, .3, false), spot);
        }
    }

    internal readonly record struct Route((int X, int Y) At, double Seconds, double Speed);

    internal static Route? Plan(Player player, SpawnedMonster monster, (int X, int Y) from, (int X, int Y) aim,
        IReadOnlyDictionary<uint, int> stats)
    {
        double duration = stats.GetValueOrDefault(Stat.BaseSkillEffectDuration) / 1000d;
        double speed = monster.Walk.Speed * (1 + stats.GetValueOrDefault(Stat.BaseMovementVelocityPlusPct) / 100d);
        double direction = Dist(from, aim);
        if (duration <= 0 || speed <= 0 || direction == 0) return null;
        double reach = speed * duration;
        var end = (from.X + (int)((aim.X - from.X) * reach / direction),
            from.Y + (int)((aim.Y - from.Y) * reach / direction));
        var at = from;
        foreach (var cell in ClientPathfinder.Line(from, end))
        {
            if (cell == from) continue;
            if (player.Barrier.Contains(cell) || !monster.Walk.Floor(cell.X, cell.Y)) break;
            at = cell;
        }
        if (at == from) return null;
        double seconds = at == end ? duration : Dist(from, at) / speed;
        return new(at, seconds, Dist(from, at) / seconds);
    }
}
