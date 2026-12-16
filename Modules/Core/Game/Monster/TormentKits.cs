using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    // Rebuild from the same templates as spawn/restore. Applying increased damage to a previously
    // scaled hit would multiply existing map bonuses and leave the rest of the kit unchanged.
    static IReadOnlyList<MonsterKitSkill>? BuildTormentKit(Player player, SpawnedMonster m, out MonsterAttack? active)
    {
        active = m.Attack;
        if (m.Kit is not MonsterKitSkill[] current || m.Variety is not { } variety ||
            m.KitSource is not { } source) return null;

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
                active = attack;
                return current;
            }
            fresh = BossKits.Kit(player, variety, m.Level, source.Effect, attack,
                m.Rarity == MonsterRarity.Unique, mods, 1.0);
            if (fresh.Count == 0 && source.SeedPrimary)
                fresh = [new(source.Effect, attack with { SkillId = 0x4000 }, 0)];
            if (source.Extra is { Count: > 0 } extra)
                fresh = BossKits.WithExtra(fresh, MonsterKits.ApplyMods(extra, mods, m.Level, 1));
        }
        else
            (fresh, _, _) = MonsterKits.ForOrdinary(player, variety, m.Level, source.Effect, mods, applyAuraStats: false);

        if (fresh.Count > 0 && (MonsterKitHooks.HasAttackOverrides || MonsterKitHooks.HasKitCustomizers))
            fresh = MonsterKitHooks.CustomizeKit(new(player, variety, m.Level, m.Rarity, !m.Hostile, mods), fresh);

        // Keep the client's skill slots and the AI's per-slot cooldowns intact.
        if (current.Length != fresh.Count) return null;
        for (int i = 0; i < current.Length; i++)
            if (current[i].Effect != fresh[i].Effect || current[i].Attack.SkillId != fresh[i].Attack.SkillId) return null;
        for (int i = 0; i < current.Length; i++)
            if (m.Attack?.SkillId == current[i].Attack.SkillId) active = fresh[i].Attack;
        return fresh;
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

    internal static IReadOnlyList<GrantedSkill>? TormentSkills(Player player, SpawnedMonster m,
        IReadOnlyList<GrantedSkill>? previous, bool refresh = false, Action? fallback = null)
    {
        var attack = m.Attack;
        var fresh = refresh ? BuildTormentKit(player, m, out attack) : null;
        if (fresh is null && fallback is not null)
        {
            fallback();
            attack = m.Attack;
        }
        if (m.Variety is not { } variety) return previous;
        var catalog = SkillsFor(player);
        var skills = previous;
        var kit = fresh ?? m.Kit;
        if (m.KitSource is { } source && (kit.Count > 0 || attack is not null))
        {
            IReadOnlyList<GrantedSkill> updated = kit.Count > 0
                ? BossKits.SkillsOf(player, variety, m.Level, kit, m.Mods.Effects)
                : catalog.FindByRow(attack!.SkillId, source.Effect, m.Level,
                    MonsterActionSkillStats(player, source.Effect, m.Level, attack, m.Mods.Effects)) is { } single ? [single] : [];
            updated = MonsterCombos.WithChildSkills(player, variety, m.Level, kit, updated, m.Mods.Effects);
            // Retire the old rotation's children, but never overwrite an independent encounter grant.
            var owned = KitIds(m.Kit);
            if (m.Kit.Count == 0) owned.Add(attack!.SkillId);
            var extras = (previous ?? []).Where(old => !owned.Contains(old.Id)).ToArray();
            var granted = updated.Select(s => s.Id).ToHashSet();
            if (extras.Any(old => granted.Contains(old.Id)) || !KitIds(kit).IsSubsetOf(granted)) return previous;
            skills = [.. updated, .. extras];
        }
        skills = WithTormentGrants(player, m.Mods, skills);
        if (skills is { Count: > byte.MaxValue }) return previous;
        if (skills is not null)
            m.SkillIds = [.. skills.Select(s => (catalog.EffectsPerLevel((int)s.EffectsPerLevelRow)?.Effect ?? -1, s.Id))
                .Where(s => s.Item1 >= 0)];
        if (fresh is not null && m.Kit is MonsterKitSkill[] current)
        {
            for (int i = 0; i < current.Length; i++) current[i] = fresh[i];
            m.Attack = attack;
        }
        return skills;

        static HashSet<ushort> KitIds(IReadOnlyList<MonsterKitSkill> slots)
        {
            var ids = new HashSet<ushort>();
            foreach (var slot in slots)
            {
                ids.Add(slot.Attack.SkillId);
                foreach (var step in slot.Attack.ComboSteps ?? [])
                    if (step.Dispatch == MonsterComboDispatch.TriggeredAction) ids.Add(step.ChildAttack.SkillId);
            }
            return ids;
        }
    }
}
