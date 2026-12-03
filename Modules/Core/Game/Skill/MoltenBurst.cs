using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    public const string TriggeredMoltenStrikeEffect = "TriggeredMoltenStrike";
    static readonly uint MoltenBurstDisplayChanceStat = Stat.Of("local_display_molten_burst_on_melee_hit_%");
    static readonly uint MoltenBurstTriggerChanceStat = Stat.Of("attack_trigger_on_melee_hit_%");

    static PlayerSkillSource? PassiveMoltenBurstSource(Player player)
    {
        if (player.Character.MainAscendancy.Selection?.Id != "Reliquarian") return null;
        if (CurrentActiveSkills(player) is not { } current) return Find();
        if (!current.PassiveMoltenBurst.Resolved) current.PassiveMoltenBurst = (true, Find());
        return current.PassiveMoltenBurst.Source;

        PlayerSkillSource? Find()
        {
            var sources = PlayerSkillSourcesLocked(player);
            for (int i = 0; i < sources.Count; i++)
                if (sources[i] is { Active: true, PassiveGrant.EffectId: TriggeredMoltenStrikeEffect } source)
                    return source;
            return null;
        }
    }

    // S-315 (TriggeredMoltenStrike / Molten Burst): Ngamahu's Flame (20% chance on melee hit, level 16)
    // and Reliquarian AscendancyReliquarian24 (100% chance on melee hit, level 20), 150 ms cooldown,
    // firing lobbed fire-converted magma balls around the struck enemy.
    internal static bool ReleaseMoltenBurstLocked(Player player, ProjectileSession session, ushort skillId,
        uint hostId, AttackHand hand, (int X, int Y) hitAt, double now)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.PendingTransfer is not null
            || player.Paused || player.PlayerLife == 0 || InTown(player) || !session.Active)
            return false;
        if (hostId < PassiveGrantedSkills.HostBase && IsInactive(player, hostId)) return false;

        var gem = SupportedSkill(player, skillId);
        if (SkillsFor(player).EffectId(gem.Effect) != TriggeredMoltenStrikeEffect) return false;
        if (gem.WornGrant is { } grant && grant.Host != hostId) return false;
        if (GemSkillInstanceDisabled(player, gem.Effect, skillId, triggered: true) is not null) return false;

        var cooldown = CooldownForSkill(player, skillId);
        if (cooldown is not null)
        {
            if (!TryBeginCooldownUseCore(player, gem.Effect, cooldown, instant: true, () => { }, out var ticket,
                    null, true, null, skillId, null, reserveAttack: false, triggered: true, advanceProjectiles: false,
                    cooldownAt: now)
                || ticket?.TryExecute(player, gem.Effect) != true)
                return false;
            ticket.CommitNativeUse(player, skillId, synchronizeProgress: true);
            session.Enqueue(() => SendNativeCooldownRefresh(player));
        }

        ushort sequence = player.Connection.LockstepClient ? NextLockstepSequence(player) : (ushort)0xffff;
        var payload = (skillId, gem.Effect, "Molten Burst", gem.Level, gem.Quality, 0u);
        if (EmitMoltenStrikeBallsLocked(player, session, skillId, payload, player.Walk.Position(now), hitAt,
                CaptureSkillCriticalRoll(player, skillId), sequence, 0, 0, 1, [ProjectileSession.Vector(hitAt)],
                AreaRng(player), false, false, 0, null, ancestralExerted: false, weaponHand: hand) == 0)
            return false;

        var action = InstanceProtocol.InstantAction(player.Id, skillId, hitAt.X, hitAt.Y, sequence: sequence,
            flags: player.Connection.LockstepClient ? (ushort)0x101 : (ushort)0, triggered: true);
        session.Enqueue(() => SendWorldRecord(player, player.Id, action, "0x01ce Molten Burst triggered on melee hit"));
        return true;
    }
}
