using GameServer.Core.Protocol.Instance;
using static Game;

/// <summary>The Necromancers' Revive (GrantedEffects 2189 to 2191): a corpse that they can raise stands up again.
/// The client
/// marks such a monster with undead_description (Mods MonsterNecromancerRaisable) and gives a Necromancer the rarity
/// levels above normal that it raises (necromancer_additional_rarity_levels_can_be_raised). The tables have no
/// cooldown:
/// the floor each kit gives a corpse skill (3 s; 2 s for a unique caster, built by BossKits), full life and once for
/// a body are this server's choices. Unique corpses stay down.</summary>
public static partial class MonsterSkills
{
    internal static bool IsNecromancerRevive(int? effect) => effect is 2189 or 2190 or 2191;

    static bool IsReviveSkill(int? effect) => effect == RevenantReviveUndead || IsNecromancerRevive(effect);

    static bool NecromancerRaisable(GameArea area, SpawnedMonster caster, SpawnedMonster corpse) =>
        FreshOrdinaryCorpse(area, corpse) && corpse.Effects[Stat.UndeadDescription] > 0
        // MonsterRarity counts up from Normal: one added level is Magic, two Rare.
        && (int)corpse.Rarity <= caster.Effects[Stat.NecromancerAdditionalRarityLevelsCanBeRaised];

    static async Task NecromancerRevive(Player player, uint id, SpawnedMonster caster, int action, uint corpseId)
    {
        if (!MonsterActionCurrent(player, id, caster, action) ||
            !player.Area.Monsters.TryGetValue(corpseId, out var corpse)
            || !NecromancerRaisable(player.Area, caster, corpse)) return;
        await RaiseCorpse(player, id, caster, action, corpseId, corpse);
    }
}
