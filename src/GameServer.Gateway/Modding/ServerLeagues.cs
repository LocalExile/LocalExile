global using LeagueRules = GameServer.Modding.LeagueRules;
using System.Collections.Immutable;
using GameServer.Core.Accounts;
using LeagueCode = GameServer.Modding.League;

/// <summary>A connection's league (<c>Program.LeagueFor</c>), fixed until its next area. It holds no object of a module, so a
/// connection does not keep a reloaded assembly in memory.</summary>
public sealed class LeagueRuntime(League definition, IReadOnlySet<string> modules)
{
    /// <summary>The rules' defaults, with no modules: a league that is not loaded, for what still reaches the Gateway.</summary>
    public static readonly LeagueRuntime Standard = new(new League(LeagueCatalog.Standard, LeagueCatalog.Standard, false, false), ImmutableHashSet<string>.Empty);

    public string Id => definition.Name;
    public string Name => definition.Name;
    public IReadOnlySet<string> Modules => modules;

    /// <summary>Uses the game files' HardMode data; fixed for the connection, as its items and skills are.</summary>
    public bool HardMode { get; } = definition.DataSet == "HardMode";

    /// <summary>The league's rules now: its tunables hot-reload.</summary>
    public LeagueRules Rules => ServerLeagues.RulesOf(definition, modules);
}

/// <summary>Which modules and mods each league has, and the rules they give. Set when the Gateway starts: leagues are not loaded, unloaded,
/// added or removed while it runs. One copy of each module serves every league that lists it; its hooks run per player's league.</summary>
public static class ServerLeagues
{
    static ImmutableDictionary<string, Func<LeagueRules>> _rules = ImmutableDictionary.Create<string, Func<LeagueRules>>(StringComparer.OrdinalIgnoreCase);
    static ImmutableDictionary<string, LeagueCode> _code = ImmutableDictionary.Create<string, LeagueCode>(StringComparer.OrdinalIgnoreCase);

    // A mod's rules are its code: reading them counts as running it (GameEventOwners.OutsideRuns), as a league's own do below.
    internal static void AddOutsideRules(string mod, Func<LeagueRules> rules) => AddRules(mod, () => { GameEventOwners.Handed++; return rules(); });
    public static void AddRules(string module, Func<LeagueRules> rules) => ImmutableInterlocked.AddOrUpdate(ref _rules, module, rules, (_, _) => rules);
    public static void RemoveRules(string module) => ImmutableInterlocked.TryRemove(ref _rules, module, out _);
    public static void SetCode(string league, LeagueCode code) => ImmutableInterlocked.AddOrUpdate(ref _code, league, code, (_, _) => code);
    public static void RemoveCode(string league) => ImmutableInterlocked.TryRemove(ref _code, league, out _);

    /// <summary>The rules a module gives now.</summary>
    public static LeagueRules? Live(string module) => _rules.GetValueOrDefault(module)?.Invoke();

    public static LeagueRules RulesOf(League league, IReadOnlySet<string> modules)
    {
        if (_code.GetValueOrDefault(league.Name)?.Rules is { } own)
        {
            GameEventOwners.Handed++;
            return own;
        }
        foreach (string module in ModulesOf(league))
            if (modules.Contains(module) && _rules.GetValueOrDefault(module) is { } rules) return rules();
        foreach (var (module, rules) in _rules)
            if (modules.Contains(module)) return rules();
        return LeagueRules.Standard;
    }

    /// <summary>What a league lists, by id: its modules.json lists paths under Modules/, and a module's id is its folder's name; a
    /// mod is listed by its id.</summary>
    /// A league's list is fixed once it is loaded (init-only), so its ids are built once: every LeagueRuntime.Rules read
    /// built this set again, under the area's lock in the skill checks (CPU profile 2026-11-18: ~300 ms of other threads'
    /// lock waits in 25 s of Caustic Arrow).
    public static IReadOnlySet<string> ModulesOf(League league)
    {
        // Made on first use, not by an initializer: a hot reload that adds the field runs none.
        var ids = moduleIds ?? Interlocked.CompareExchange(ref moduleIds, new(), null) ?? moduleIds!;
        return ids.GetValue(league, l => l.Modules.Select(path => Path.GetFileName(path)).ToHashSet(StringComparer.OrdinalIgnoreCase));
    }
    static System.Runtime.CompilerServices.ConditionalWeakTable<League, IReadOnlySet<string>>? moduleIds;

    /// <summary>Every module and mod any loaded league lists, and the game itself: the other modules do not load, nor do the
    /// other mods that run only where they are listed.</summary>
    public static IReadOnlySet<string> Wanted(LeagueCatalog leagues) =>
        leagues.Loaded.SelectMany(ModulesOf).Append(GameModule).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>The module that gives the framework its <see cref="IGameLogic"/>.</summary>
    public const string GameModule = "Game";

    static System.Runtime.CompilerServices.ConditionalWeakTable<League, LeagueRuntime>? runtimes;

    /// <summary>A character's league, by name; a form's first league for a connection made without one. A league that is not
    /// loaded cannot be entered, so this is only for what still reaches the Gateway.</summary>
    public static LeagueRuntime Resolve(string? form, string? name, LeagueCatalog leagues)
    {
        var league = leagues.FindLoaded(name ?? (form is null ? LeagueCatalog.Standard : null))
            ?? (form is null ? null : leagues.Loaded.FirstOrDefault(l => l.Form == form && !l.Hardcore && !l.Ssf));
        if (league is null) return LeagueRuntime.Standard;
        var cache = runtimes ?? Interlocked.CompareExchange(ref runtimes, new(), null) ?? runtimes!;
        return cache.GetValue(league, static l => new LeagueRuntime(l, ModulesOf(l)));
    }
}
