using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    public const string FieryImpactEffect = "FieryImpactHeistMaceImplicit";

    // Heist mace implicit ("Trigger Level 10/15/20 Fiery Impact on Melee Hit with this Weapon"):
    // triggers only when a melee attack hits with the specific weapon carrying the implicit (checked per hand in
    // CaptureWeaponHitTriggers), converting 60% of physical damage to fire in an area around the struck enemy.
    internal static bool ReleaseFieryImpactLocked(Player player, ProjectileSession session, ushort skillId,
        uint hostId, AttackHand hand, (int X, int Y) hitAt, double now)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.PendingTransfer is not null
            || player.Paused || player.PlayerLife == 0 || InTown(player) || !session.Active)
            return false;
        if (IsInactive(player, hostId)) return false;

        var gem = SupportedSkill(player, skillId);
        if (gem.WornGrant is not { EffectId: FieryImpactEffect } grant || grant.Host != hostId) return false;
        if (GemSkillInstanceDisabled(player, gem.Effect, skillId, triggered: true) is not null) return false;

        if (!TryItemTriggerCooldown(player, skillId, gem, now)) return false;

        ApplyWeaponAreaTriggerHitLocked(player, session, skillId, gem, hitAt, baseRadius: 22, now, hand, "Fiery Impact");

        var action = InstanceProtocol.InstantAction(player.Id, skillId, hitAt.X, hitAt.Y,
            sequence: player.Connection.LockstepClient ? NextLockstepSequence(player) : (ushort)0xffff,
            flags: player.Connection.LockstepClient ? (ushort)0x101 : (ushort)0, triggered: true);
        PublishItemTrigger(player, session, action, "0x01ce Fiery Impact triggered on melee hit");
        return true;
    }
}
