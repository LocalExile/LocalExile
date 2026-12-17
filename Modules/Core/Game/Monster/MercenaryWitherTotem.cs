using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    internal const int MercenaryWitherTotemEffect = 5504;

    static async Task RunMercenaryWitherTotem(Player player, uint id, SpawnedMonster totem, MonsterAttack attack,
        int action, ushort sequence, double startedAt, double interval, (int X, int Y) aim)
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
        int witheredPct = ActorScale.Saturate((long)Math.Round(Own(Stat.ChaosDamageTakenPlusPct)
            * Math.Max(0, 1 + Get(Stat.WitheredEffectPlusPct) / 100d)));
        var withered = new Dictionary<uint, int> { [Stat.ChaosDamageTakenPlusPct] = witheredPct };
        var slow = new Dictionary<uint, int> { [Stat.BaseMovementVelocityPlusPct] = Own(Stat.BaseMovementVelocityPlusPct),
            [Stat.IsHindered] = 1 };
        System.Diagnostics.Debug.Assert(attack.Range > 0 && duration > 0 && witheredPct > 0);
        interval = Math.Max(.02, interval);
        bool Current() => MonsterActionRunning(area, id, totem, action);
        for (double pulse = startedAt + interval; pulse < totem.ExpiresAt; pulse += interval)
        {
            if (!ContinueMonsterAction(ref player, await WaitSharedMonsterAction(player, id, totem, action, pulse))) break;
            double now = AreaTime(player);
            if (now >= totem.ExpiresAt || !Current()) break;
            var origin = totem.Walk.Position(now);
            if (Dist(origin, aim) > attack.Range
                || player.Layout.Sight is { } sight && ClientPathfinder.LineBelow(origin, aim, sight, 1)) break;

            foreach (var peer in AreaPlayers(player).ToArray())
                if (ReferenceEquals(peer.Area, area) && totem.CanFight(peer) && !peer.Paused
                    && peer.Connection.PlayerSent && peer.PlayerUpdatesState is PlayerUpdatesState updates)
                    await AsPlayer(peer, updates, () => Apply(peer));
        }

        if (Current())
            await SendMonsterAction(player, id, totem, action, () =>
            {
                totem.BusyUntil = AreaTime(player) + player.LockstepActionTail;
                return InstanceProtocol.ChannelFinished(id, sequence);
            });

        bool Eligible(Player target) => ReferenceEquals(target.Area, area) && !target.Closed && !target.LeavingArea
            && target.PendingTransfer is null && !target.Paused && target.Connection.PlayerSent
            && totem.CanFight(target) && target.PlayerLife > 0 && !InGracePeriod(target);

        async Task Apply(Player target)
        {
            double now = AreaTime(target);
            if (!Current() || !Eligible(target) || Dist(aim, target.Walk.Position(now)) > radius) return;
            await ApplyPlayerDebuff(target, WitheredBuffRow, id, withered, duration, holder: null,
                endsOnDeath: true, stackLimit: WitheredMaxStacks);
            if (Current() && Eligible(target))
                await AddPlayerDebuff(target, HinderedBuffRow, id, slow, hinder, endsOnDeath: true);
        }
    }
}
