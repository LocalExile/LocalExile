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
        // In-flight combos and viewers that skipped a mark still use the original child bindings.
        var children = Children(m.Kit).ToHashSet();
        bool remapped = fresh is not null && !children.SetEquals(Children(fresh));
        if (remapped)
        {
            fresh = null;
            attack = m.Attack;
        }
        if (fresh is null && fallback is not null)
        {
            fallback();
            attack = m.Attack;
        }
        if (m.Variety is not { } variety) return previous;
        var catalog = SkillsFor(player);
        var skills = previous;
        var kit = fresh ?? m.Kit;
        if ((!remapped || fallback is not null) && m.KitSource is { } source && (kit.Count > 0 || attack is not null))
        {
            // A low-life monster on its blast (SwapToLowLifeSuicideLocked) attacks with another effect than its spawn's:
            // a pass with no rebuild must keep the blast's id on the blast.
            int effect = LowLifeSuicideMarks.TryGetValue(m, out var blast) && attack is { Effect: { } own }
                && own == catalog.EffectRow(blast.Effect) ? own : source.Effect;
            IReadOnlyList<GrantedSkill> updated = kit.Count > 0
                ? BossKits.SkillsOf(player, variety, m.Level, kit, m.Mods.Effects)
                : catalog.FindByRow(attack!.SkillId, effect, m.Level,
                    MonsterActionSkillStats(player, effect, m.Level, attack, m.Mods.Effects)) is { } single ? [single] : [];
            updated = MonsterCombos.WithChildSkills(player, variety, m.Level, kit, updated, m.Mods.Effects);
            // Never overwrite an independent encounter grant.
            var owned = m.Kit.Select(slot => slot.Attack.SkillId).ToHashSet();
            foreach (var child in children) owned.Add(child.Id);
            if (m.Kit.Count == 0) owned.Add(attack!.SkillId);
            var extras = (previous ?? []).Where(old => !owned.Contains(old.Id)).ToArray();
            var granted = updated.Select(s => s.Id).ToHashSet();
            if (extras.Any(old => granted.Contains(old.Id)) || !owned.IsSubsetOf(granted)) return previous;
            skills = [.. updated, .. extras];
        }
        skills = WithTormentGrants(player, m.Mods, skills);
        if (skills is { Count: > byte.MaxValue }) return previous;
        if (skills is not null && !ReferenceEquals(skills, previous))
            m.SkillIds = [.. skills.Select(s => (catalog.EffectsPerLevel((int)s.EffectsPerLevelRow)?.Effect ?? -1, s.Id))
                .Where(s => s.Item1 >= 0)];
        if (fresh is not null && m.Kit is MonsterKitSkill[] current)
        {
            for (int i = 0; i < current.Length; i++) current[i] = fresh[i];
            m.Attack = attack;
        }
        return skills;

        static IEnumerable<(ushort Id, int Effect)> Children(IReadOnlyList<MonsterKitSkill> slots)
        {
            foreach (var slot in slots)
                foreach (var step in slot.Attack.ComboSteps ?? [])
                    if (step.Dispatch == MonsterComboDispatch.TriggeredAction)
                        yield return (step.ChildAttack.SkillId, step.ChildEffect);
        }
    }
}
