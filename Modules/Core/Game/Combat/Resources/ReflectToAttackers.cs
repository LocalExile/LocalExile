using GameServer.Core.World;

public static partial class Game
{
    /// <summary>Damage a character returns to the monster that hit it: what the effect rules' "damage" action deals
    /// ("Reflects # Damage to Melee Attackers", "... to Attackers on Block", "#% of Melee Physical Damage taken
    /// reflected to Attacker"). The monster mitigates it with its own resistances and armour; nothing of the
    /// character's scales it, and it is not a hit of the character's (no ailments or on-hit effects). Only reflected-damage leech applies.</summary>
    internal static void DamageAttackerLocked(Player player, uint id, SpawnedMonster m, DamagePacket packet, double now,
        IReadOnlyDictionary<uint, int>? stats = null)
    {
        if (!m.Hostile || m.Dead || m.Life == 0 || m.Invulnerable
            || m.EntranceGrace || BanditChoices.IsProtectedLeader(player, m)
            || m.Effects[Stat.BaseCannotBeDamaged] > 0 || m.Effects[Stat.ImmuneToReflectedDamage] != 0
            || packet.MinTotal <= 0) return;
        ApplyMeleeThornsDamageLocked(player, id, m, packet, now);
    }
}
