using GameServer.Core.Protocol.Instance;

/// <summary>
/// Game-module modding hooks whose signatures reference <c>Game</c>-module types (<see cref="GemSupports.Applied"/>,
/// <see cref="AtlasPassives.Node"/>). Subscribers are scoped by owner/league just like <see cref="GameEvents"/> and
/// automatically removed when a mod unloads or reloads.
/// </summary>
public static class GameHooks
{
    /// <summary>Extra <c>ActiveSkillType</c> rows granted to a socketed active gem beyond its skill's own, used when
    /// deciding which linked support gems apply to it. Return null or empty for none.</summary>
    public static readonly GameEvent<Func<Player, Item, IEnumerable<int>?>> SkillTypes = new();

    /// <summary>The resolved supports applied to a socketed skill, before their stats are laid over the skill: receives
    /// the host item and the resolved support list, and returns the replacement list.</summary>
    public static readonly GameEvent<Func<Player, Item, IReadOnlyList<GemSupports.Applied>, IReadOnlyList<GemSupports.Applied>>> Supports = new();

    /// <summary>A socketed skill's resolved stats after supports are applied: receives the skill id, GrantedEffects
    /// row, level, quality, gem item, host item, and mutable stats dictionary.</summary>
    public static readonly GameEvent<Action<Player, ushort, int, int, int, Item, Item, Dictionary<uint, int>>> SkillStats = new();

    /// <summary>An Atlas map's composed passive-tree stats before area stats are built: receives the league name, the
    /// map run, the opener's allocated Atlas nodes, and the mutable composed Atlas stats dictionary.</summary>
    public static readonly GameEvent<Action<string?, MapDevice.Run, IReadOnlyList<AtlasPassives.Node>, Dictionary<uint, int>>> MapAtlas = new();

    /// <summary>Applies league-specific decisions after the area's map and Atlas stats have been composed.</summary>
    public static readonly GameEvent<Action<AreaStatsRequest, Dictionary<uint, int>>> AreaStatsComposed = new();

    internal static void RunAreaStatsComposed(AreaStatsRequest request, Dictionary<uint, int> stats)
    {
        if (!AreaStatsComposed.Any) return;
        var runtime = ServerLeagues.Resolve(null, request.League, GameServer.Core.Accounts.LeagueCatalog.Startup);
        foreach (var (owner, run) in AreaStatsComposed.Subscribers(runtime))
            GameEventOwners.Guard(owner, nameof(AreaStatsComposed), () => run(request, stats));
    }

    internal static long SkillHooksRevision =>
        SkillTypes.Revision + Supports.Revision + SkillStats.Revision
        + GameEvents.GemLevelStats.Revision + GameEvents.SpellRepeatCount.Revision
        + GameEvents.RequirementAttribute.Revision + GameEvents.RequirementExemptions.Revision
        + GameEvents.ItemExtraMods.Revision + GameEvents.FinalStatsBuilding.Revision
        + GameEvents.GrantedSkills.Revision + GameEvents.GrantedSkillExecutable.Revision;

    internal static IReadOnlyList<int>? ResolveSkillTypes(Player player, Item gem) =>
        SkillTypes.Any ? ResolveSkillTypesCore(player, gem) : null;

    static IReadOnlyList<int>? ResolveSkillTypesCore(Player player, Item gem)
    {
        List<int>? all = null;
        foreach (var (owner, run) in SkillTypes.Subscribers(player))
            GameEventOwners.Guard(owner, nameof(SkillTypes), () =>
            {
                if (run(player, gem) is { } more)
                    (all ??= []).AddRange(more);
            });
        return all is { Count: > 0 } ? all : null;
    }

    internal static IReadOnlyList<GemSupports.Applied> ResolveSupports(Player player, Item host,
        IReadOnlyList<GemSupports.Applied> supports) =>
        Supports.Any ? ResolveSupportsCore(player, host, supports) : supports;

    static IReadOnlyList<GemSupports.Applied> ResolveSupportsCore(Player player, Item host,
        IReadOnlyList<GemSupports.Applied> supports)
    {
        foreach (var (owner, run) in Supports.Subscribers(player))
            GameEventOwners.Guard(owner, nameof(Supports), () => supports = run(player, host, supports));
        return supports;
    }

    internal static void RunSkillStats(Player player, ushort skill, int effect, int level, int quality,
        Item gem, Item host, Dictionary<uint, int> own)
    {
        if (SkillStats.Any) RunSkillStatsCore(player, skill, effect, level, quality, gem, host, own);
    }

    static void RunSkillStatsCore(Player player, ushort skill, int effect, int level, int quality,
        Item gem, Item host, Dictionary<uint, int> own)
    {
        foreach (var (owner, run) in SkillStats.Subscribers(player))
            GameEventOwners.Guard(owner, nameof(SkillStats), () => run(player, skill, effect, level, quality, gem, host, own));
    }

    internal static void RunMapAtlas(string? league, MapDevice.Run map, IReadOnlyList<AtlasPassives.Node> nodes,
        Dictionary<uint, int> atlas)
    {
        if (MapAtlas.Any) RunMapAtlasCore(league, map, nodes, atlas);
    }

    static void RunMapAtlasCore(string? league, MapDevice.Run map, IReadOnlyList<AtlasPassives.Node> nodes,
        Dictionary<uint, int> atlas)
    {
        var runtime = ServerLeagues.Resolve(null, league, GameServer.Core.Accounts.LeagueCatalog.Startup);
        foreach (var (owner, run) in MapAtlas.Subscribers(runtime))
            GameEventOwners.Guard(owner, nameof(MapAtlas), () => run(league, map, nodes, atlas));
    }
}
