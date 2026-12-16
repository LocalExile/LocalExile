using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    static SkillBuildScope? CurrentGrantScope(Player player)
    {
        var scope = BuildScopeOf(player);
        if (scope is not null && scope.HooksRevision != GameHooks.SkillHooksRevision)
        {
            scope.HooksRevision = GameHooks.SkillHooksRevision;
            scope.Supported.Clear();
            scope.Gems = null;
            scope.ModGrants = null;
            scope.LegacySkills = [];
            scope.SkillSources = null;
        }
        return scope;
    }

    static IReadOnlyList<ModSkillGrant> ModGrantsFor(Player player)
    {
        player.GemSourceLifetimes.PruneRevoked();
        if (!GameEvents.SkillGrants.Any && !GameEvents.GrantedSkills.Any) return [];
        using var stats = new PlayerStatScope(player);
        var scope = CurrentGrantScope(player)!;
        if (scope.ModGrants is not null) return scope.ModGrants;
        scope.ModGrants = []; // A provider can read the player's native skills.
        var resolved = GameEvents.ResolveSkillGrants(player, SkillsFor(player), out scope.LegacySkills);
        scope.ModGrants = resolved;
        // Clear any native-only caches populated re-entrantly while resolving providers.
        if (resolved.Count > 0)
        {
            scope.SkillSources = null;
            scope.Gems = null;
            scope.Supported.Clear();
        }
        return resolved;
    }

    public static bool IsExecutableSkillId(Player player, ushort id) =>
        SkillsFor(player).IsGemSkill(id) && GemSkillEffects(player).Any(g => g.Id == id);

    static SupportedGem ModSupportedSkill(Player player, PlayerSkillSource source, ModSkillGrant mod,
        IReadOnlyList<(byte Row, InventoryItem Item)> equipment, IReadOnlySet<uint>? inactive, GemRequirementSnapshot? requirements)
    {
        var skills = SkillsFor(player);
        var candidates = new List<GemSupports.Candidate>();
        foreach (string id in mod.LinkedSupportEffectIds ?? [])
            if (LeagueFor(player).Rules.AllowsGemEffect(id) && skills.EffectRow(id) is int row and >= 0)
                candidates.Add(new(row, 1, 0, candidates.Count));
        if (mod.Legacy is { } legacy)
            foreach (var support in legacy.Supports)
                if (skills.EffectsPerLevel((int)support.EffectsPerLevelRow) is { } row)
                    candidates.Add(new(row.Effect, row.Level, 0, candidates.Count));
        if (mod.AllowItemSupports)
            foreach (var (_, item) in equipment)
                if (inactive?.Contains(item.Id) != true)
                    candidates.AddRange(Supports.ItemCandidates(item.Item, ItemsFor(player).Mods));
        var matching = ItemsFor(player).GemForEffect(source.Effect);
        var gem = matching is { } rowGem ? ItemCatalog.Create(rowGem.Type) with
        {
            GemVariant = rowGem.Variant.Index, GemExperience = rowGem.Gem.ExperienceFor(source.Level),
            Quality = (byte)Math.Min(source.Quality, byte.MaxValue),
        } : new Item(0, [], 0);
        // A virtual source has no equipped host. Supply a synthetic host to the item-based hooks.
        var host = new Item(0, [], 0) { Sockets = [new(SocketColour.White, gem)] };
        var extraTypes = GameHooks.ResolveSkillTypes(player, gem);
        var supports = ResolveEquippedSupports(player, source.Effect, source.Level, candidates, equipment, inactive,
            sourceIsGem: false, extraTypes);
        supports = GameHooks.ResolveSupports(player, host, supports);
        var own = skills.EffectStats(source.Effect, source.Level, source.Quality, mod.Legacy?.StatSetsPerLevelRow).ToDictionary();
        if (mod.ExtraStats is not null)
            foreach (var (key, value) in mod.ExtraStats) own[key] = value;
        if (mod.ManaCostOverride is int mana)
        {
            own.Remove(Stat.BaseManaCostPct);
            own[Stat.BaseManaCost] = own[Stat.ManaCost] = mana;
        }
        ApplySupportStats(player, own, supports);
        if (mod.Legacy?.Stats is { } stats)
            foreach (var (key, value) in stats) own[key] = value;
        ApplySkillSpecificStats(player, source.Effect, own);
        GameHooks.RunSkillStats(player, source.Id, source.Effect, source.Level, source.Quality, gem, host, own);
        AddIntensityBaseStats(player, source.Effect, own);
        MasteryMechanics.ApplyTaggedSkillStats(player, source.Effect, own, supports);
        if (skills.IsAura(source.Effect, supports.Select(s => s.Effect.Row))) own[OwnAuraRestriction.BaseAura] = 1;
        own[OwnAuraRestriction.Aura] = OwnAuraRestriction.IsAura(own) ? 1 : 0;
        MasteryMechanics.ApplyNonCurseAuraDuration(player, source.Effect, own);
        bool met = mod.IgnoreRequirements ||
            (requirements?.Level ?? player.Pools.Level) >= skills.PlayerLevelReq(source.Effect, source.Level)
            && (matching is null || GemRequirementsUnmetAt(player, gem, requirements) is null);
        return new(source.Effect, source.Level, source.Quality, supports, own, RequirementsMet: met, Granted: true)
            { ModGrant = mod };
    }
}
