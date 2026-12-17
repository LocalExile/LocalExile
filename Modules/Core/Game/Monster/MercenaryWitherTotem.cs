using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    internal const int MercenaryWitherTotemEffect = 5504;

    static async Task RunMercenaryWitherTotem(Player player, uint id, SpawnedMonster totem, MonsterAttack attack,
        int action, ushort sequence, double startedAt, double interval)
    {
        var area = player.Area;
        var stats = GolemData.Skill(SkillsFor(player), MercenaryWitherTotemEffect, totem.Level).Stats;
        var effects = totem.Effects;
        int Own(uint key) => stats.GetValueOrDefault(key);
        int Get(uint key) => ActorScale.Saturate((long)Own(key) + effects[key]);
        double duration = WitherDurationSeconds(SkillDurationModifiers.Seconds(Own(Stat.ActiveSkillWitheredBaseDurationMs),
            key => effects[key], Own), Get);
        double hinder = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), key => effects[key], Own);
        int radius = SkillArea.Radius(SkillArea.BaseRadius(WitherEffect, Own), Get, spell: true);
        var withered = new Dictionary<uint, int> { [Stat.ChaosDamageTakenPlusPct] = Own(Stat.ChaosDamageTakenPlusPct) };
        var slow = new Dictionary<uint, int> { [Stat.BaseMovementVelocityPlusPct] = Own(Stat.BaseMovementVelocityPlusPct),
            [Stat.IsHindered] = 1 };
        System.Diagnostics.Debug.Assert(attack.Range > 0 && duration > 0 && withered[Stat.ChaosDamageTakenPlusPct] > 0);
        interval = Math.Max(.02, interval);
        for (double pulse = startedAt + interval; pulse < totem.ExpiresAt; pulse += interval)
        {
            if (!await WaitMonsterActionTime(player, id, totem, action, pulse)) return;
            double now = AreaTime(player);
            if (!Current(now)) break;
            var origin = totem.Walk.Position(now);
            var centre = player.Walk.Position(now);
            if (!Eligible(player) || Dist(origin, centre) > attack.Range
                || player.Layout.Sight is { } sight && ClientPathfinder.LineBelow(origin, centre, sight, 1)) break;

            foreach (var target in AreaPlayers(player).ToArray())
                if (Eligible(target) && target.PlayerUpdatesState is PlayerUpdatesState updates)
                    await AsPlayer(target, updates, () => Apply(target, centre));
        }

        await SendMonsterAction(player, id, totem, action, () =>
        {
            totem.BusyUntil = AreaTime(player) + player.LockstepActionTail;
            return InstanceProtocol.ChannelFinished(id, sequence);
        });

        bool Eligible(Player target) => ReferenceEquals(target.Area, area) && !target.Closed && !target.LeavingArea
            && !target.Paused && target.Connection.PlayerSent && totem.CanFight(target) && target.PlayerLife > 0
            && !InGracePeriod(target);

        bool Current(double now) => ReferenceEquals(player.Area, area) && now < totem.ExpiresAt
            && MonsterActionCurrent(player, id, totem, action);

        async Task Apply(Player target, (int X, int Y) centre)
        {
            double now = AreaTime(player);
            if (!Current(now) || !Eligible(target) || Dist(centre, target.Walk.Position(now)) > radius) return;
            await ApplyPlayerDebuff(target, WitheredBuffRow, id, withered, duration, holder: null,
                endsOnDeath: true, stackLimit: WitheredMaxStacks);
            if (Current(AreaTime(player)) && Eligible(target))
                await AddPlayerDebuff(target, HinderedBuffRow, id, slow, hinder, endsOnDeath: true);
        }
    }
}
