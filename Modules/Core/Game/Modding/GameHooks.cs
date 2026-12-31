using GameServer.Core.Protocol.Instance;
using ChargeSource = System.Func<Player, System.Collections.Generic.Dictionary<uint, int>,
    System.Collections.Generic.Dictionary<uint, int>>;

/// <summary>
/// Game-module modding hooks whose signatures reference <c>Game</c>-module types (<see cref="GemSupports.Applied"/>,
/// <see cref="AtlasPassives.Node"/>). Subscribers are scoped by owner/league just like <see cref="GameEvents"/> and
/// automatically removed when a mod unloads or reloads.
/// </summary>
public static class GameHooks
{
    /// <summary>Dynamic sources that must contribute to charge limits and per-charge effects.
    /// Ordinary PlayerStatSources subscribers still see the expanded charge stats.</summary>
    public static readonly GameEvent<ChargeSource> BeforeCharges = new();

    internal static Dictionary<uint, int> ApplyBeforeCharges(Player player, Dictionary<uint, int> sources)
    {
        if (!BeforeCharges.Any) return sources;
        // Index the cached league list without boxing an enumerator. Per-player overrides are lazy.
        var subscribers = BeforeCharges.Subscribers(player);
        if (subscribers is IReadOnlyList<(string, ChargeSource)> cached)
        {
            for (int i = 0; i < cached.Count; i++) Apply(cached[i]);
        }
        else
        {
            foreach (var subscriber in subscribers) Apply(subscriber);
        }
        return sources;

        void Apply((string Owner, ChargeSource Run) subscriber)
        {
            try { sources = subscriber.Run(player, sources) ?? sources; }
            catch (Exception ex)
            {
                Console.WriteLine($"[events] {subscriber.Owner} {nameof(BeforeCharges)} failed (skipped): {ex}");
            }
        }
    }

    /// <summary>Presentation accompanying an ActorOnKill record, including nonlethal releases.</summary>
    public static readonly GameEvent<Action<Game.KillPresentation>> ActorKill = new();

    /// <summary>Authorise a server-held crafting currency for this specific source slot. The returned callback
    /// runs only after the spend commits, including a use that destroys the target. Null keeps the slot sealed.</summary>
    public static readonly GameEvent<Func<Player, ItemMoves.Spot, InventoryItem, Func<Task>?>> HeldCurrency = new();

    internal static Func<Task>? AuthorizeHeldCurrency(Player player, ItemMoves.Spot source, InventoryItem currency)
    {
        foreach (var (owner, run) in HeldCurrency.Subscribers(player))
        {
            Func<Task>? spent = null;
            GameEventOwners.Guard(owner, nameof(HeldCurrency), () => spent = run(player, source, currency));
            if (spent is not null) return () => GameEventOwners.Guard(owner, nameof(HeldCurrency), spent);
        }
        return null;
    }

    /// <summary>A hostile monster was created awake or activated in place (including held-back/scripted spawns), after
    /// its mods, life and combat mode are ready. Modules apply spawn-time combat state (such as Eldritch altar
    /// downsides) here so later-spawned monsters receive what the map's already-selected effects apply.</summary>
    public static readonly GameEvent<Action<Player, uint, SpawnedMonster>> MonsterSpawned = new();

    internal static void RunMonsterSpawned(Player player, uint id, SpawnedMonster monster)
    {
        if (!MonsterSpawned.Any) return;
        foreach (var (owner, run) in MonsterSpawned.Subscribers(player))
            GameEventOwners.Guard(owner, nameof(MonsterSpawned), () => run(player, id, monster));
    }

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

    /// <summary>A reason to deny this entrant before a device portal is spent.
    /// Refusing the subsequent transfer would instead close the entire run.</summary>
    public static readonly GameEvent<Func<Player, MapDevice.OpenMap, string?>> MapPortalRefusal = new();

    /// <summary>Plan the Syndicate roster for an Atlas invitation before terrain selection, using
    /// the opener, the WorldAreas row and the area level. A missing roster refuses the opening.</summary>
    public static readonly GameEvent<Func<Player, int, int, Dictionary<string, string>?>> PlanSafehouseAnomaly = new();

    /// <summary>Applies league-specific decisions after the area's map and Atlas stats have been composed.</summary>
    public static readonly GameEvent<Action<AreaStatsRequest, Dictionary<uint, int>>> AreaStatsComposed = new();

    internal static void RunAreaStatsComposed(AreaStatsRequest request, Dictionary<uint, int> stats)
    {
        if (!AreaStatsComposed.Any) return;
        var runtime = ServerLeagues.Resolve(null, request.League, GameServer.Core.Accounts.LeagueCatalog.Startup);
        foreach (var (owner, run) in AreaStatsComposed.Subscribers(runtime, request))
            GameEventOwners.Guard(owner, nameof(AreaStatsComposed), () => run(request, stats));
    }

    /// <summary>A new instance's pack scale, as its packs are planned: a map's (<see cref="MapMods.Packs"/>: pack size,
    /// extra packs, increased number of magic and rare packs, with a Synthesis pack size) or, outside a map, the default
    /// (100% pack size, nothing extra). Receives the scale and returns the one to use; several subscribers chain.
    /// A kept instance's monsters come back as they were.</summary>
    public static readonly GameEvent<Func<Player, AreaPopulation.PackScale, AreaPopulation.PackScale>> AreaPackScale = new();

    /// <summary>How many scattered packs a new instance has, as a factor of the ordinary count
    /// (<see cref="PackCatalog.AreaPacks.Density"/>: 1, the Labyrinth's trials more): receives the area's factor and
    /// returns the one to use; several subscribers chain. More packs stand only where there is room for them (pack centres
    /// keep their spacing). A kept instance's monsters come back as they were.</summary>
    public static readonly GameEvent<Func<Player, double, double>> AreaPackDensity = new();

    // Gem levels and quality can change on a formula reload with identical equipment and player stats.
    internal static long SkillHooksRevision =>
        SkillTypes.Revision + Supports.Revision + SkillStats.Revision
        + GameEvents.GemLevelStats.Revision + GameEvents.SpellRepeatCount.Revision
        + GameEvents.RequirementAttribute.Revision + GameEvents.RequirementExemptions.Revision
        + GameEvents.RequirementLevel.Revision + SkillCatalog.CooldownHookRevision
        + GatewayProjectileSkillProfiles.ResolvedHookRevision
        + GameEvents.EquipmentHandRules.Revision
        + GameEvents.ItemExtraMods.Revision + GameEvents.FinalStatsBuilding.Revision
        + GameEvents.GrantedSkills.Revision + GameEvents.GrantedSkillExecutable.Revision + Quantities.Version;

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

    internal static AreaPopulation.PackScale ResolveAreaPackScale(Player player, AreaPopulation.PackScale scale) =>
        AreaPackScale.Any ? ResolveAreaPackScaleCore(player, scale) : scale;

    static AreaPopulation.PackScale ResolveAreaPackScaleCore(Player player, AreaPopulation.PackScale scale)
    {
        foreach (var (owner, run) in AreaPackScale.Subscribers(player))
            GameEventOwners.Guard(owner, nameof(AreaPackScale), () => scale = run(player, scale));
        return scale;
    }

    internal static PackCatalog.AreaPacks ResolveAreaPackDensity(Player player, PackCatalog.AreaPacks area) =>
        AreaPackDensity.Any ? ResolveAreaPackDensityCore(player, area) : area;

    static PackCatalog.AreaPacks ResolveAreaPackDensityCore(Player player, PackCatalog.AreaPacks area)
    {
        double density = area.Density;
        foreach (var (owner, run) in AreaPackDensity.Subscribers(player))
            GameEventOwners.Guard(owner, nameof(AreaPackDensity), () =>
            {
                double next = run(player, density);
                if (double.IsFinite(next) && next >= 0) density = next;
            });
        // A copy for this instance's plan: the area's own record is shared (the pack catalog's, cached per instance).
        return density != area.Density ? area with { Density = density } : area;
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

    /// <summary>The increased item quantity and rarity (percent) of the area the player loots in, campaign and maps: receives
    /// the area's own (map mods, Atlas, Eldritch altars; 0 in the campaign) and returns the ones its monsters, chests,
    /// strongboxes, gold and map drops use. A league that works out its own rewards from the map's stats
    /// keeps the area's own: Expedition's artifacts, sulphite, Crescent Splinters, Harvest's lifeforce, Settlers ore and dust,
    /// Abyss troves, blighted maps' chests, Heist's reward chests, the Deepwater charts, Hiveblood and a Beyond boss's
    /// tainted currency, for example. Each is from -100 to <see cref="MaxAreaQuantityRarity"/>; several subscribers chain.</summary>
    public static readonly GameEvent<Func<Player, (int Iiq, int Iir), (int Iiq, int Iir)>> AreaQuantityRarity = new();

    /// <summary>The most increased quantity or rarity <see cref="AreaQuantityRarity"/> may give (1,000 times), so no
    /// value makes one kill or container roll an unbounded number of items.</summary>
    public const int MaxAreaQuantityRarity = 100_000;

    internal static (int Iiq, int Iir) ResolveAreaQuantityRarity(Player player, (int Iiq, int Iir) area) =>
        AreaQuantityRarity.Any ? ResolveAreaQuantityRarityCore(player, area) : area;

    static (int Iiq, int Iir) ResolveAreaQuantityRarityCore(Player player, (int Iiq, int Iir) area)
    {
        foreach (var (owner, run) in AreaQuantityRarity.Subscribers(player))
            GameEventOwners.Guard(owner, nameof(AreaQuantityRarity), () => area = run(player, area));
        return (Math.Clamp(area.Iiq, -100, MaxAreaQuantityRarity), Math.Clamp(area.Iir, -100, MaxAreaQuantityRarity));
    }

    /// <summary>How far from the player, in cells (10 cells = 1 m), gold on the ground is picked up by itself: receives
    /// the radius (<see cref="SystemSettings.GoldAutoLootRadius"/>) and returns the one to use, 0 to 1000; several
    /// subscribers chain.</summary>
    public static readonly GameEvent<Func<Player, double, double>> GoldAutoLootRadius = new();

    internal const double MaxGoldAutoLootRadius = 1000;

    internal static double ResolveGoldAutoLootRadius(Player player) =>
        GoldAutoLootRadius.Any ? ResolveGoldAutoLootRadiusCore(player, SystemSettings.Default.GoldAutoLootRadius)
            : SystemSettings.Default.GoldAutoLootRadius;

    static double ResolveGoldAutoLootRadiusCore(Player player, double radius)
    {
        foreach (var (owner, run) in GoldAutoLootRadius.Subscribers(player))
            GameEventOwners.Guard(owner, nameof(GoldAutoLootRadius), () =>
            {
                double next = run(player, radius);
                if (double.IsFinite(next)) radius = Math.Clamp(next, 0, MaxGoldAutoLootRadius);
            });
        return Math.Clamp(radius, 0, MaxGoldAutoLootRadius);
    }
}
