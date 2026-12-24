using GameServer.Core.Protocol.Instance;
using static Game;

static class DropBearAmbush
{
    internal const int Effect = 3764;
    static bool IsFall(int effect) => effect is Effect or 3765 or 3766;
    internal const double ClipSeconds = 1.266;
    const double ContactFraction = 633d / 1266;

    internal static bool IsUrsa(MonsterCatalog.Variety? variety)
    {
        if (variety?.GrantedEffects is not { } granted) return false;
        for (int i = 0; i < granted.Count; i++)
            if (IsFall(granted[i])) return true;
        return false;
    }

    internal static bool Handles(MonsterCatalog.Variety variety, int effect) =>
        IsFall(effect) && IsUrsa(variety);

    internal static async Task Fall(Player player, uint id, SpawnedMonster monster, MonsterAttack attack,
        (int X, int Y) from, double seconds)
    {
        if (monster.Variety is not { } variety) return;
        int index = variety.ComponentsOrBase.ToList().IndexOf("Transitionable");
        if (index < 0) return;
        var instance = player.Instance;
        var area = player.Area;
        var target = monster.Target ?? player;
        using var descent = new StagedAttack(area, world =>
        {
            if (ReferenceEquals(world.Monsters.GetValueOrDefault(id), monster)) monster.NonBlocking = false;
        });
        var landing = from;
        double? started = null;
        int action = monster.ActionGeneration;
        bool Present(Player peer) => !peer.Closed && !peer.LeavingArea && ReferenceEquals(peer.Instance, instance)
            && ReferenceEquals(peer.Area, area);
        bool Current() => CurrentGameWork && area.Monsters.GetValueOrDefault(id) == monster && !monster.Dead
            && monster.Hostile && monster.Life > 0 && !monster.ScriptHeld && !monster.EntranceGrace
            && monster.ActionGeneration == action;

        await SendWorldRecords(player, id, () =>
        {
            double now = AreaTime(player);
            started = now;
            bool fallOnTarget = attack.Effect is int eff
                && GolemData.Skill(SkillsFor(player), eff, monster.Level).Stats.GetValueOrDefault(Stat.DropBearFallOnTarget) != 0;
            landing = ArenaHazards.Landing(player, monster, from,
                fallOnTarget && StagedAttack.Eligible(target, instance) ? target.Walk.Position(now) : from);
            monster.BusyUntil = Math.Max(monster.BusyUntil, now + seconds);
            EmergeStartsLocked(player, monster, seconds);
            byte state = MonsterEmerge.RisenState(variety);
            if (instance.World.MonsterOrigins.TryGetValue(id, out var origin))
                instance.World.MonsterOrigins[id] = origin with { Object = origin.Object with { TransitionState = state } };
            return
            [
                InstanceEntities.TransitionableUpdate(id, (byte)index, state),
                InstanceProtocol.ActionStarted(id, from.X, from.Y, landing.X, landing.Y, attack.SkillId,
                    monster.NextSequence(), 0x0800),
                InstanceProtocol.ActionEnded(id),
            ];
        }, still: Current);
        if (started is not double start) return;

        await AreaDelay(player, Math.Max(0, start + seconds * ContactFraction - AreaTime(player)));
        var runner = Present(player) ? player : instance.PlayersExcept(player.Id).FirstOrDefault(Present);
        if (runner is null) return;
        using (ProjectileMutation(runner))
        {
            if (area.Monsters.GetValueOrDefault(id) != monster || monster.Dead) return;
            monster.NonBlocking = false;
            if (!Current()) return;
            monster.Walk.Teleport(landing.X, landing.Y, AreaTime(runner));
        }

        // The native variety's minimum attack distance bounds the otherwise unsourced contact radius.
        double radius = 6 * monster.Effects.AreaScaleFactor;
        await StagedAttack.HitPlayers(instance, id, monster, attack,
            point => ArenaHazards.Distance(point, landing) <= radius, Current);
    }
}
