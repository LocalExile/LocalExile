using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    const int CarnagePillarBlight = 5860;
    const int CarnagePillarPulses = 10;

    internal static bool IsCarnagePillarBlight(MonsterCatalog.Variety? variety, int? effect) =>
        variety?.Row == 1077 && effect == CarnagePillarBlight;

    internal static MonsterAttack CarnagePillarBlightAttack(Player player, MonsterCatalog.Variety variety, byte level)
    {
        var catalog = SkillsFor(player);
        var stats = GolemData.Skill(catalog, CarnagePillarBlight, level).Stats;
        var attack = BossKits.AttackFor(player, variety, level, CarnagePillarBlight, 0x4000);
        double radius = SkillArea.Radius(26, key => stats.GetValueOrDefault(key), spell: true);
        return attack with
        {
            Effect = CarnagePillarBlight, Spell = true, Ranged = true, Range = radius, AreaRadius = radius,
            Seconds = catalog.CastTimeMs(CarnagePillarBlight) / 1000d,
            Use = new(MonsterSkillShape.TargetDebuff, 0, 0, stats),
        };
    }

    internal static async Task PlayCarnagePillarBlight(Player player, uint id, SpawnedMonster pillar, int action,
        MonsterAttack attack, IReadOnlyDictionary<uint, int> stats)
    {
        ushort row = BuffRows.Find("blight");
        int cap = stats.GetValueOrDefault(Stat.DisplayMaxBlightStacks);
        double seconds = stats.GetValueOrDefault(Stat.BaseSkillEffectDuration) / 1000d;
        double hinderSeconds = stats.GetValueOrDefault(Stat.BaseSecondarySkillEffectDuration) / 1000d;
        int perMinute = stats.GetValueOrDefault(Stat.BaseChaosDamageToDealPerMinute);
        int slow = stats.GetValueOrDefault(Stat.BaseMovementVelocityPlusPct);
        if (row == 0 || cap <= 0 || perMinute <= 0 || seconds <= 0) return;
        var damage = new Dictionary<uint, int> { [Stat.BaseChaosDamageTakenPerMinute] = perMinute };
        var hinder = new Dictionary<uint, int> { [Stat.BaseMovementVelocityPlusPct] = slow };
        var area = player.Area;
        (int X, int Y) origin = default;
        (long X, long Y) direction = default;
        double start = 0, period = 0, end = 0;
        ushort sequence = 0;
        double radius = attack.AreaRadius * pillar.Effects.AreaScaleFactor;
        if (!await SendMonsterAction(player, id, pillar, action, () =>
        {
            if (MonsterSwingOrderLocked(player, pillar, attack, action, false, attack.Seconds, AreaTime(player))
                is not { } order) return null;
            (origin, start, period, sequence) = (order.From, order.StartedAt, order.Seconds, order.Sequence);
            direction = ((long)order.Player.X - origin.X, (long)order.Player.Y - origin.Y);
            end = start + period * CarnagePillarPulses;
            pillar.BusyUntil = Math.Max(pillar.BusyUntil, end + player.LockstepActionTail);
            return InstanceProtocol.ActionStarted(id, origin.X, origin.Y, order.Player.X, order.Player.Y,
                attack.SkillId, sequence, player.MonsterOrderFlags);
        })) return;

        for (int pulse = 0; pulse < CarnagePillarPulses; pulse++)
        {
            if (!await WaitMonsterActionTime(player, id, pillar, action, start + period * (pulse + .5))) return;
            foreach (var target in AreaPlayers(player).Where(peer => ReferenceEquals(peer.Area, area)).ToArray())
            {
                if (target.Closed || target.LeavingArea || target.PlayerLife == 0 || InGracePeriod(target)
                    || !MonsterActionCurrent(player, id, pillar, action)) continue;
                double now = AreaTime(target);
                var at = target.Walk.Position(now);
                if (Dist(origin, at) > radius || !AimedPulseChannel.InFront(origin, direction, at)) continue;
                int count = ActivePlayerDebuffs(target, now).Count(debuff => debuff.Row == row);
                if (count == 0 && slow < 0 && hinderSeconds > 0)
                    await AddPlayerDebuff(target, HinderedBuffRow, id, hinder, hinderSeconds, endsOnDeath: true);
                if (count < cap && ReferenceEquals(target.Area, area) && MonsterActionCurrent(player, id, pillar, action))
                    await AddPlayerDebuff(target, row, id, damage, seconds, endsOnDeath: true);
            }
        }
        if (await WaitMonsterActionTime(player, id, pillar, action, end))
            await SendMonsterAction(player, id, pillar, action, () => InstanceProtocol.ChannelFinished(id, sequence));
    }
}
