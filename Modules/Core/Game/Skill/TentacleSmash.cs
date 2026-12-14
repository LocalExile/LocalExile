using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    public const string TentacleSmashEffect = "TentacleSmash";

    // Mark of the Elder: "20% chance to Trigger Level 20 Tentacle Whip on Kill" (2000 ms cooldown, AoE attack).
    static void QueueTentacleSmashOnKillLocked(Player player, SpawnedMonster victim, (int X, int Y) at)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.PendingTransfer is not null
            || player.Paused || player.PlayerLife == 0 || InTown(player) || !victim.Hostile)
            return;

        var source = PlayerSkillSourcesLocked(player).FirstOrDefault(s => s.Active
            && s.WornGrant is { EffectId: TentacleSmashEffect } grant && !IsInactive(player, grant.Host));
        if (source is null) return;

        var gem = SupportedSkill(player, source.Id);
        int chance = gem.Stats.GetValueOrDefault(Stat.AttackTriggerOnKillPct);
        if (chance <= 0 || GemSkillInstanceDisabled(player, gem.Effect, source.Id, triggered: true) is not null)
            return;
        if (!RandomRolls.Chance(chance, 100, AreaRng(player))) return;

        int epoch = player.ProjectileEpoch;
        var lifetime = CombatLifetime;
        ushort skillId = source.Id;
        int effect = gem.Effect;
        player.Area.Defer(_ =>
        {
            if (!CurrentGameWork || !ReferenceEquals(lifetime, CombatLifetime) || !player.ProjectileActive(epoch)
                || player.Closed || player.LeavingArea || player.Paused || player.PlayerLife == 0 || InTown(player))
                return;

            using var mutation = ProjectileMutation(player, advance: false);
            var session = ProjectilesFor(player);
            if (!session.Active) return;

            var live = SupportedSkill(player, skillId);
            if (live.Effect != effect || live.WornGrant is not { EffectId: TentacleSmashEffect } grant
                || IsInactive(player, grant.Host)
                || GemSkillInstanceDisabled(player, live.Effect, skillId, triggered: true) is not null)
                return;

            double now = AreaTime(player);
            var cooldown = CooldownForSkill(player, skillId);
            if (cooldown is not null)
            {
                if (!TryBeginCooldownUseCore(player, live.Effect, cooldown, instant: true, () => { }, out var ticket,
                        null, true, null, skillId, null, reserveAttack: false, triggered: true, advanceProjectiles: false,
                        cooldownAt: now)
                    || ticket?.TryExecute(player, live.Effect) != true)
                    return;
                ticket.CommitNativeUse(player, skillId, synchronizeProgress: true);
                session.Enqueue(() => SendNativeCooldownRefresh(player));
            }

            var origin = player.Walk.Position(now);
            const int radius = 20;
            const int distance = radius / 2;
            const int count = 3;
            double heading = Math.Atan2(at.Y - origin.Y, at.X - origin.X);
            Span<(int X, int Y)> centres = stackalloc (int, int)[count];
            for (int i = 0; i < centres.Length; i++)
            {
                double angle = heading + i * Math.Tau / count;
                centres[i] = (origin.X + (int)Math.Round(Math.Cos(angle) * distance),
                    origin.Y + (int)Math.Round(Math.Sin(angle) * distance));
            }

            ApplyWeaponAreaTriggerHitsLocked(player, session, skillId, live, centres, radius, now,
                AttackHand.Main, "Tentacle Whip");

            var action = InstanceProtocol.InstantAction(player.Id, skillId, at.X, at.Y,
                sequence: player.Connection.LockstepClient ? NextLockstepSequence(player) : (ushort)0xffff,
                flags: player.Connection.LockstepClient ? (ushort)0x101 : (ushort)0, triggered: true);
            session.Enqueue(() => SendWorldRecord(player, player.Id, action, "0x01ce Tentacle Whip triggered on kill"));
        });
    }
}
