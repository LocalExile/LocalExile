using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    internal static bool StrandBladeFlurry(MonsterCatalog.Variety? variety, int? effect) =>
        variety?.Row == 2497 && effect == 5885;

    internal static async Task PlayStrandBladeFlurry(Player player, uint id, SpawnedMonster boss, int action,
        MonsterAttack attack, IReadOnlyDictionary<uint, int> stats)
    {
        // The map skill omits the player-facing maximum stat. Use the ordinary six stages if it is absent.
        int stages = Math.Clamp(stats.GetValueOrDefault(Stat.DisplayMaxChargedAttackStats, 6), 1, 12);
        double end = 0, start = 0, interval = 0;
        ushort sequence = 0;
        (int X, int Y) origin = default, search = default;
        int reach = SkillArea.Radius(22, key => stats.GetValueOrDefault(key), spell: false);
        double radius = SkillArea.Radius(14, key => stats.GetValueOrDefault(key), spell: false)
            * boss.Effects.AreaScaleFactor;
        if (!await SendMonsterAction(player, id, boss, action, () =>
        {
            if (MonsterSwingOrderLocked(player, boss, attack, action, false, attack.Seconds, AreaTime(player))
                is not { } order) return null;
            (origin, start, interval, sequence) = (order.From, order.StartedAt, order.Seconds, order.Sequence);
            search = BladeFlurrySearchCentre(origin, order.Player, reach, sequence, id);
            end = start + stages * interval;
            boss.BusyUntil = Math.Max(boss.BusyUntil, end + .08 + stages * .025 + player.LockstepActionTail);
            return InstanceProtocol.ActionStarted(id, origin.X, origin.Y, order.Player.X, order.Player.Y,
                attack.SkillId, sequence, player.MonsterOrderFlags);
        })) return;

        var area = player.Area;
        for (int stage = 1; stage <= stages; stage++)
        {
            double contact = start + (stage - .5) * interval;
            if (!await WaitMonsterActionTime(player, id, boss, action, contact)) return;
            await Contact(stage, reach, contact);
        }
        if (!await WaitMonsterActionTime(player, id, boss, action, end)
            || !await SendMonsterAction(player, id, boss, action,
                () => InstanceProtocol.ChannelFinished(id, sequence))) return;

        int releaseReach = SkillArea.Radius(28, key => stats.GetValueOrDefault(key), spell: false);
        for (int hit = 0; hit < stages; hit++)
        {
            double contact = end + .08 + hit * .025;
            if (!await WaitMonsterActionTime(player, id, boss, action, contact)) return;
            await Contact(stages, releaseReach, contact);
        }

        async Task Contact(int stage, int acquisition, double at)
        {
            var target = AreaPlayers(player)
                .Where(peer => ReferenceEquals(peer.Area, area) && !peer.Closed && !peer.LeavingArea
                    && peer.Connection.PlayerSent && peer.PendingTransfer is null && !peer.Paused
                    && peer.PlayerLife > 0 && !InGracePeriod(peer))
                .Select(peer => peer.Walk.Position(at))
                .Where(cell => Dist(cell, search) <= acquisition
                    && (player.Layout.Sight is not { } sight || !ClientPathfinder.LineBelow(origin, cell, sight, 1)))
                .OrderBy(cell => Dist(cell, search))
                .Select(cell => ((int X, int Y)?)cell).FirstOrDefault();
            if (target is not { } centre) return;
            var bonus = BladeFlurryStageBonus(stats, stage, stages);
            await MonsterAreaHit(player, id, boss, attack with
            {
                Use = null, Damage = attack.Damage.Scale(bonus.Damage),
            }, action, centre, radius, sequence);
        }
    }
}
