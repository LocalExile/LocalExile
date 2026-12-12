using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    // The current attack is the AI's most recent choice. Keep the original default separately,
    // since a spirit may arrive while a different skill is selected.
    sealed record KitSource(int Effect, MonsterAttack? Primary, DamagePacket Damage, double Swing,
        IReadOnlyDictionary<uint, int>? Native);
    static readonly RuleTable<SpawnedMonster, KitSource> KitSources = new();

    static void RememberKit(SpawnedMonster monster, bool ordinary, int effect, MonsterAttack primary,
        DamagePacket damage, double swing, IReadOnlyDictionary<uint, int>? native) =>
        KitSources.Add(monster, ordinary ? new(effect, null, DamagePacket.Empty, 0, null)
            : new(effect, primary, damage, swing, native));

    // Rebuild from the same templates as spawn/restore. Applying increased damage to a previously
    // scaled hit would multiply existing map bonuses and leave the rest of the kit unchanged.
    internal static bool RefreshTormentKit(Player player, SpawnedMonster m)
    {
        if (m.Kit is not MonsterKitSkill[] current || m.Variety is not { } variety ||
            !KitSources.TryGetValue(m, out var source)) return false;

        var mods = m.Mods.Effects;
        IReadOnlyList<MonsterKitSkill> fresh;
        if (source.Primary is { } primary)
        {
            int Native(uint key) => NativeMonsterStat(source.Native, key);
            var attack = primary with
            {
                Damage = mods.Hit(source.Damage, m.Level, Native(Stat.SkillPhysicalDamagePctToConvertToFire),
                    Native(Stat.SkillPhysicalDamagePctToConvertToCold), Native(Stat.SkillPhysicalDamagePctToConvertToLightning)),
                Seconds = primary.Summon is { CastSeconds: > 0 } summon ? summon.CastSeconds
                    : NativeActionSeconds(mods, source.Swing, primary.Spell, source.Native),
            };
            fresh = BossKits.Kit(player, variety, m.Level, source.Effect, attack,
                m.Rarity == MonsterRarity.Unique, mods, 1.0);
        }
        else
            (fresh, _, _) = MonsterKits.ForOrdinary(player, variety, m.Level, source.Effect, mods, applyAuraStats: false);

        // Keep the client's skill slots and the AI's per-slot cooldowns intact.
        if (current.Length != fresh.Count) return false;
        for (int i = 0; i < current.Length; i++)
            if (current[i].Effect != fresh[i].Effect || current[i].Attack.SkillId != fresh[i].Attack.SkillId) return false;
        for (int i = 0; i < current.Length; i++)
        {
            if (m.Attack?.SkillId == current[i].Attack.SkillId) m.Attack = fresh[i].Attack;
            current[i] = fresh[i];
        }
        return true;
    }
}
