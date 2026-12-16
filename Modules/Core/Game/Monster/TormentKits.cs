using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    // Rebuild from the same templates as spawn/restore. Applying increased damage to a previously
    // scaled hit would multiply existing map bonuses and leave the rest of the kit unchanged.
    internal static bool RefreshTormentKit(Player player, SpawnedMonster m)
    {
        if (m.Kit is not MonsterKitSkill[] current || m.Variety is not { } variety ||
            m.KitSource is not { } source) return false;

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
            if (current.Length == 0)
            {
                m.Attack = attack;
                return true;
            }
            fresh = BossKits.Kit(player, variety, m.Level, source.Effect, attack,
                m.Rarity == MonsterRarity.Unique, mods, 1.0);
            if (source.Extra is { Count: > 0 } extra)
            {
                if (fresh.Count == 0 && current[0].Effect == source.Effect)
                    fresh = [new(source.Effect, attack with { SkillId = 0x4000 }, 0)];
                fresh = BossKits.WithExtra(fresh, MonsterKits.ApplyMods(extra, mods, m.Level, 1));
            }
            else if (fresh.Count == 0 && (MonsterKitHooks.HasAttackOverride(variety.Id, source.Effect) || MonsterKitHooks.HasKitCustomizers))
            {
                fresh = [new(source.Effect, attack with { SkillId = 0x4000 }, 0)];
            }
        }
        else
            (fresh, _, _) = MonsterKits.ForOrdinary(player, variety, m.Level, source.Effect, mods, applyAuraStats: false);

        if (fresh.Count > 0 && (MonsterKitHooks.HasAttackOverrides || MonsterKitHooks.HasKitCustomizers))
            fresh = MonsterKitHooks.CustomizeKit(new(player, variety, m.Level, m.Rarity, !m.Hostile, mods), fresh);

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

    // The Martyr's Touch grants an on-death skill. It belongs on the Actor, outside the AI rotation.
    static IReadOnlyList<GrantedSkill>? WithTormentGrants(Player player, MonsterModSet mods, IReadOnlyList<GrantedSkill>? skills)
    {
        if (Items.Mods.ById(MartyrTouchModId) is not { } martyr || !mods.Mods.Any(mod => mod.Hash == martyr.Hash))
            return skills;
        var catalog = SkillsFor(player);
        foreach (int row in martyr.GrantedEffectLevels)
        {
            if (catalog.EffectsPerLevel(row) is not { } grant || skills?.Any(s => s.EffectsPerLevelRow == row) == true) continue;
            ushort id = 0x4000;
            while (skills?.Any(s => s.Id == id) == true) id++;
            if (catalog.FindByRow(id, grant.Effect, grant.Level, catalog.EffectStats(grant.Effect, grant.Level)) is { } skill)
                skills = [.. skills ?? [], skill];
        }
        return skills;
    }

    internal static IReadOnlyList<GrantedSkill>? TormentSkills(Player player, SpawnedMonster m, IReadOnlyList<GrantedSkill>? previous)
    {
        if (m.Variety is not { } variety) return previous;
        var catalog = SkillsFor(player);
        var skills = previous;
        if (m.KitSource is { } source && m.Attack is { } attack)
        {
            IReadOnlyList<GrantedSkill> updated = m.Kit.Count > 0
                ? BossKits.SkillsOf(player, variety, m.Level, m.Kit, m.Mods.Effects)
                : catalog.FindByRow(attack.SkillId, source.Effect, m.Level,
                    MonsterActionSkillStats(player, source.Effect, m.Level, attack, m.Mods.Effects)) is { } single ? [single] : [];
            // Preserve separate stage and encounter skills while replacing the AI's own slots.
            updated = MonsterCombos.WithChildSkills(player, variety, m.Level, m.Kit, updated, m.Mods.Effects);
            skills = [.. updated, .. (previous ?? []).Where(old => !updated.Any(s => s.Id == old.Id))];
        }
        skills = WithTormentGrants(player, m.Mods, skills);
        if (skills is not null)
            m.SkillIds = [.. skills.Select(s => (catalog.EffectsPerLevel((int)s.EffectsPerLevelRow)?.Effect ?? -1, s.Id))
                .Where(s => s.Item1 >= 0)];
        return skills;
    }
}
