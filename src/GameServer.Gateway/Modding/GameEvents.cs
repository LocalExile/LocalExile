using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.Net.Sockets;
using GameServer.Core.Protocol.Login;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

/// <summary>One monotonic stamp for every provider revision the player stat-source caches depend on. Providers bump it
/// when they change; caches compare one volatile read instead of summing every provider's revision.</summary>
public static class SourceRevisionClock
{
    static long _value;
    public static long Value => Volatile.Read(ref _value);
    public static void Bump() => Interlocked.Increment(ref _value);
}

/// <summary>A point where the framework hands over to the league's code, the modules and the mods, in the Gateway's own types: the one
/// hook system. The owner is the subscriber's id. A league's code runs for its own league's connections, a module's for the connections
/// whose league lists it, a mod's in every league, or only in the leagues that list it when its mod.json says so. They run in
/// that order: the league's code, the modules', the listed mods', then the other mods'. When an owner unloads, its host removes every subscription it made (<see cref="GameEventOwners.Release"/>), so nobody has to keep
/// the handles.</summary>
public sealed class GameEvent<T> : GameEventOwners.IOwned where T : Delegate
{
    internal readonly record struct Subscriber(string Owner, int Rank, T Run, long Id)
    {
        // A league's code by the league alone: its list may hold a mod of its name in another case (the mod that brings it).
        public bool AppliesTo(LeagueRuntime league, Player? player = null, AreaStatsRequest? request = null) =>
            GameEventOwners.AppliesTo(Owner, Rank, league, player, request);
    }

    sealed class LeagueCache
    {
        public readonly LeagueRuntime League;
        public readonly (string Owner, T Run)[] PairsArray;
        public readonly ReadOnlyCollection<(string Owner, T Run)> Pairs;
        public readonly ReadOnlyCollection<T> Runs;
        public readonly bool HasOutside;
        public readonly WeakReference<LeagueCache> Self;

        public LeagueCache(LeagueRuntime league, (string Owner, T Run)[] pairs, T[] runs, bool hasOutside)
        {
            League = league;
            PairsArray = pairs;
            Pairs = pairs.Length == 0 ? ReadOnlyCollection<(string Owner, T Run)>.Empty : Array.AsReadOnly(pairs);
            Runs = runs.Length == 0 ? ReadOnlyCollection<T>.Empty : Array.AsReadOnly(runs);
            HasOutside = hasOutside;
            Self = new(this);
        }
    }

    sealed class CacheGeneration(long revision)
    {
        public readonly long Revision = revision;
        public WeakReference<LeagueCache>? Last;
        public readonly System.Runtime.CompilerServices.ConditionalWeakTable<LeagueRuntime, LeagueCache> Table = new();
    }

    ImmutableArray<Subscriber> _subscribers = [];
    CacheGeneration? _cache;
    // Every reader that runs subscribers takes them here. They are in rank order, so the ends tell whether a league's
    // code or a mod is among them; taking those counts as running them (GameEventOwners.OutsideRuns).
    internal ImmutableArray<Subscriber> Snapshot
    {
        get
        {
            var subscribers = _subscribers;
            if (!subscribers.IsEmpty && (subscribers[0].Rank != GameEventOwners.ModuleRank || subscribers[^1].Rank != GameEventOwners.ModuleRank))
                GameEventOwners.Handed++;
            return subscribers;
        }
    }
    long _nextSubscriberId, _revision;
    /// <summary>Changes when a provider is added or removed, for consumers that retain derived state.</summary>
    public long Revision => Volatile.Read(ref _revision);

    public GameEvent() => GameEventOwners.Register(this);

    void InvalidateCache()
    {
        Interlocked.Increment(ref _revision);
        Volatile.Write(ref _cache, null);
        SourceRevisionClock.Bump();
    }

    public IDisposable Add(string owner, T run)
    {
        int rank = GameEventOwners.RankOf(owner);
        var subscriber = new Subscriber(owner, rank, run, Interlocked.Increment(ref _nextSubscriberId));
        ImmutableInterlocked.Update(ref _subscribers, s =>
        {
            int at = s.Length;
            while (at > 0 && s[at - 1].Rank > rank) at--;
            return s.Insert(at, subscriber);
        });
        InvalidateCache();
        return new Subscription(() =>
        {
            if (ImmutableInterlocked.Update(ref _subscribers, s => s.RemoveAll(e => e.Id == subscriber.Id)))
                InvalidateCache();
        });
    }

    public IEnumerable<T> All => Snapshot.Select(s => s.Run);

    /// <summary>Whether anything subscribes at all.</summary>
    public bool Any => !_subscribers.IsEmpty;

    LeagueCache GetLeagueCache(LeagueRuntime league)
    {
        long rev = Volatile.Read(ref _revision);
        var gen = Volatile.Read(ref _cache);
        if (gen is not null && gen.Revision == rev)
        {
            var lastRef = Volatile.Read(ref gen.Last);
            if (lastRef is not null && lastRef.TryGetTarget(out var last) && ReferenceEquals(last.League, league))
            {
                if (last.HasOutside) GameEventOwners.Handed++;
                return last;
            }
            if (gen.Table.TryGetValue(league, out var cached))
            {
                Volatile.Write(ref gen.Last, cached.Self);
                if (cached.HasOutside) GameEventOwners.Handed++;
                return cached;
            }
        }

        // Capture revision before reading _subscribers and verify it stayed unchanged before publishing to cache.
        var subscribers = _subscribers;
        bool hasOutside = !subscribers.IsEmpty
            && (subscribers[0].Rank != GameEventOwners.ModuleRank || subscribers[^1].Rank != GameEventOwners.ModuleRank);
        if (hasOutside) GameEventOwners.Handed++;

        int count = 0;
        for (int i = 0; i < subscribers.Length; i++)
        {
            var sub = subscribers[i];
            if (GameEventOwners.AppliesTo(sub.Owner, sub.Rank, league.Id, league.Modules)) count++;
        }

        (string Owner, T Run)[] pairs;
        T[] runs;
        if (count == 0)
        {
            pairs = [];
            runs = [];
        }
        else
        {
            pairs = new (string Owner, T Run)[count];
            runs = new T[count];
            int p = 0;
            for (int i = 0; i < subscribers.Length; i++)
            {
                var sub = subscribers[i];
                if (!GameEventOwners.AppliesTo(sub.Owner, sub.Rank, league.Id, league.Modules)) continue;
                pairs[p] = (sub.Owner, sub.Run);
                runs[p] = sub.Run;
                p++;
            }
        }

        var built = new LeagueCache(league, pairs, runs, hasOutside);
        if (Volatile.Read(ref _revision) == rev && _subscribers == subscribers)
        {
            if (gen is null || gen.Revision != rev)
            {
                var next = new CacheGeneration(rev);
                var prior = Interlocked.CompareExchange(ref _cache, next, gen);
                gen = prior is not null && prior.Revision == rev ? prior : next;
            }
            gen.Table.AddOrUpdate(league, built);
            Volatile.Write(ref gen.Last, built.Self);
            // If an invalidation raced after our check, clear this generation if it is still installed.
            if (Volatile.Read(ref _revision) != rev)
                Interlocked.CompareExchange(ref _cache, null, gen);
        }
        return built;
    }

    internal (string Owner, T Run)[] SubscribersArray(Player player)
    {
        if (_subscribers.IsEmpty) return [];
        if (!GameEventOwners.HasLeagueModOverrides)
            return GetLeagueCache(Program.LeagueFor(player)).PairsArray;
        var subscribers = Snapshot;
        if (subscribers.IsEmpty) return [];
        var league = Program.LeagueFor(player);
        List<(string Owner, T Run)>? list = null;
        for (int i = 0; i < subscribers.Length; i++)
        {
            var s = subscribers[i];
            if (s.AppliesTo(league, player)) (list ??= []).Add((s.Owner, s.Run));
        }
        return list is null ? [] : [.. list];
    }

    /// <summary>The subscribers for this connection's league.</summary>
    public IEnumerable<T> For(Player player)
    {
        if (_subscribers.IsEmpty) return ReadOnlyCollection<T>.Empty;
        if (!GameEventOwners.HasLeagueModOverrides)
            return GetLeagueCache(Program.LeagueFor(player)).Runs;
        return PlayerFor(player);
    }

    IEnumerable<T> PlayerFor(Player player)
    {
        foreach (var (_, run) in PlayerSubscribers(player)) yield return run;
    }

    /// <summary>The subscribers for this connection's league, with their owners (for <see cref="GameEventOwners.Guard"/>).</summary>
    public IEnumerable<(string Owner, T Run)> Subscribers(Player player)
    {
        if (_subscribers.IsEmpty) return ReadOnlyCollection<(string, T)>.Empty;
        return GameEventOwners.HasLeagueModOverrides ? PlayerSubscribers(player) : GetLeagueCache(Program.LeagueFor(player)).Pairs;
    }

    IEnumerable<(string Owner, T Run)> PlayerSubscribers(Player player)
    {
        var subscribers = Snapshot;
        if (subscribers.IsEmpty) yield break;
        var league = Program.LeagueFor(player);
        foreach (var subscriber in subscribers)
            if (subscriber.AppliesTo(league, player)) yield return (subscriber.Owner, subscriber.Run);
    }

    /// <summary>The subscribers for a league, before a connection exists (an area's inputs are decided first).</summary>
    public IEnumerable<T> For(LeagueRuntime league) =>
        _subscribers.IsEmpty ? ReadOnlyCollection<T>.Empty
        : !GameEventOwners.HasLeagueModOverrides ? GetLeagueCache(league).Runs
        : For(league, null);

    /// <summary>The subscribers for a league with optional area-request context.</summary>
    public IEnumerable<T> For(LeagueRuntime league, AreaStatsRequest? request)
    {
        if (_subscribers.IsEmpty) return ReadOnlyCollection<T>.Empty;
        if (request is null && !GameEventOwners.HasLeagueModOverrides)
            return GetLeagueCache(league).Runs;
        return SlowFor(league, request);
    }

    IEnumerable<T> SlowFor(LeagueRuntime league, AreaStatsRequest? request)
    {
        foreach (var (_, run) in Subscribers(league, request)) yield return run;
    }

    /// <summary>The subscribers for a league, with their owners, before a connection exists.</summary>
    public IEnumerable<(string Owner, T Run)> Subscribers(LeagueRuntime league) =>
        _subscribers.IsEmpty ? ReadOnlyCollection<(string, T)>.Empty
        : !GameEventOwners.HasLeagueModOverrides ? GetLeagueCache(league).Pairs
        : SlowSubscribers(league, null);

    /// <summary>The subscribers for a league with optional area-request context, with their owners.</summary>
    public IEnumerable<(string Owner, T Run)> Subscribers(LeagueRuntime league, AreaStatsRequest? request) =>
        _subscribers.IsEmpty ? ReadOnlyCollection<(string, T)>.Empty
        : request is null && !GameEventOwners.HasLeagueModOverrides ? GetLeagueCache(league).Pairs
        : SlowSubscribers(league, request);

    IEnumerable<(string Owner, T Run)> SlowSubscribers(LeagueRuntime league, AreaStatsRequest? request)
    {
        var subscribers = Snapshot;
        if (subscribers.IsEmpty) yield break;
        foreach (var subscriber in subscribers)
            if (subscriber.AppliesTo(league, request: request)) yield return (subscriber.Owner, subscriber.Run);
    }

    void GameEventOwners.IOwned.Release(string owner, int rank)
    {
        if (ImmutableInterlocked.Update(ref _subscribers, s => s.RemoveAll(e => e.Owner == owner && e.Rank == rank)))
            InvalidateCache();
    }

    int GameEventOwners.IOwned.Count(string owner) => _subscribers.Count(e => e.Owner == owner);

    sealed class Subscription(Action remove) : IDisposable
    {
        public void Dispose() => remove();
    }
}

/// <summary>Every <see cref="GameEvent{T}"/>, and what an owner (a league's code, a module or a mod, by id) holds beyond its subscriptions:
/// the server switches it set (<see cref="ChatRoutes"/>, <see cref="ExchangeRateStore"/>). The hosts release an owner when it unloads.</summary>
public static class GameEventOwners
{
    public interface IOwned
    {
        void Release(string owner, int rank);
        int Count(string owner);
    }

    static ImmutableArray<IOwned> _events = [];
    static ImmutableDictionary<(int Rank, string Owner), ImmutableList<IDisposable>> _held = ImmutableDictionary<(int, string), ImmutableList<IDisposable>>.Empty;
    static ImmutableDictionary<string, ImmutableArray<Func<LeagueRuntime, Player?, AreaStatsRequest?, bool>>> _leagueModOverrides =
        ImmutableDictionary<string, ImmutableArray<Func<LeagueRuntime, Player?, AreaStatsRequest?, bool>>>.Empty.WithComparers(StringComparer.OrdinalIgnoreCase);

    /// <summary>Allows a mod to conditionally activate a listed league mod (<see cref="LeagueModRank"/>) for players or
    /// instances outside that mod's own league.</summary>
    public static IDisposable RegisterLeagueModOverride(string modId, Func<LeagueRuntime, Player?, AreaStatsRequest?, bool> predicate)
    {
        ArgumentException.ThrowIfNullOrEmpty(modId);
        ArgumentNullException.ThrowIfNull(predicate);
        ImmutableInterlocked.AddOrUpdate(ref _leagueModOverrides, modId, [predicate], (_, list) => list.Add(predicate));
        return new OverrideHandle(() =>
        {
            ImmutableInterlocked.Update(ref _leagueModOverrides, dict =>
                dict.TryGetValue(modId, out var list)
                    ? (list.Remove(predicate) is { IsEmpty: false } next ? dict.SetItem(modId, next) : dict.Remove(modId))
                    : dict);
        });
    }

    /// <summary>Registers a <see cref="RegisterLeagueModOverride"/> owned by <paramref name="owner"/> so it is
    /// automatically released when <paramref name="owner"/> unloads.</summary>
    public static IDisposable RegisterLeagueModOverride(string owner, string modId, Func<LeagueRuntime, Player?, AreaStatsRequest?, bool> predicate) =>
        Own(owner, RegisterLeagueModOverride(modId, predicate));

    internal static bool HasLeagueModOverrides => !_leagueModOverrides.IsEmpty;

    static bool IsLeagueModAllowed(string modId, LeagueRuntime league, Player? player, AreaStatsRequest? request)
    {
        if (_leagueModOverrides.IsEmpty || !_leagueModOverrides.TryGetValue(modId, out var preds) || preds.IsEmpty) return false;
        foreach (var pred in preds)
        {
            try { if (pred(league, player, request)) return true; }
            catch (Exception ex) { Console.WriteLine($"[events] league mod override for {modId} failed: {ex.Message}"); }
        }
        return false;
    }

    sealed class OverrideHandle(Action remove) : IDisposable
    {
        int _disposed;
        public void Dispose() { if (Interlocked.Exchange(ref _disposed, 1) == 0) remove(); }
    }

    /// <summary>The ranks: a league's code, a module, a mod of the leagues that list it, a mod of every league. A host releases
    /// only its own rank, so a league and a module of the same name (Ruthless) do not release each other's.</summary>
    public const int LeagueRank = 0, ModuleRank = 1, LeagueModRank = 2, ModRank = 3;

    [ThreadStatic] internal static long Handed;
    /// <summary>Changes on this thread whenever an event hands out a league's code or a mod (not a module): what a
    /// synchronous computation compares to reuse a value only while none of that code can have run since.</summary>
    public static long OutsideRuns => Handed;

    /// <summary>Whether a registration made at this host rank runs in the given league.</summary>
    public static bool AppliesTo(string owner, int rank, LeagueRuntime league) =>
        AppliesTo(owner, rank, league, null, null);

    public static bool AppliesTo(string owner, int rank, LeagueRuntime league, Player? player, AreaStatsRequest? request) =>
        rank == LeagueRank ? league.Id.Equals(owner, StringComparison.OrdinalIgnoreCase)
        : rank == ModRank || league.Modules.Contains(owner)
            || (rank == LeagueModRank && IsLeagueModAllowed(owner, league, player, request));

    public static bool AppliesTo(string owner, int rank, string league, IReadOnlySet<string> modules) =>
        rank == LeagueRank ? league.Equals(owner, StringComparison.OrdinalIgnoreCase)
        : rank == ModRank || modules.Contains(owner);

    public static void Register(IOwned gameEvent) => ImmutableInterlocked.Update(ref _events, e => e.Add(gameEvent));

    /// <summary>Keeps <paramref name="held"/> until the owner unloads, then disposes it.</summary>
    public static T Own<T>(string owner, T held) where T : IDisposable
    {
        ImmutableInterlocked.AddOrUpdate(ref _held, (RankOf(owner), owner), [held], (_, list) => list.Add(held));
        return held;
    }

    /// <summary>Removes every subscription the owner made and disposes what it holds. Its host calls this when it unloads.</summary>
    public static void Release(string owner, int rank)
    {
        foreach (var gameEvent in _events) gameEvent.Release(owner, rank);
        if (ImmutableInterlocked.TryRemove(ref _held, (rank, owner), out var held))
            foreach (var item in held)
                try { item.Dispose(); }
                catch (Exception ex) { Console.WriteLine($"[events] {owner}: releasing {item.GetType().Name} failed: {ex.Message}"); }
    }

    /// <summary>How many subscriptions the owner has (its "hooks" in /mod and /module).</summary>
    public static int Count(string owner) => _events.Sum(e => e.Count(owner));

    // A league's code first, then the modules, then the mods (the listed ones first), by what runs the owner. An owner no host runs (a test, a
    // helper) counts as a module, and so does a name that is both a module's and a league's.
    internal static int RankOf(string owner) => ModHost.RankOf(owner) ?? ModuleRank;

    static readonly Task<bool> CompletedTrue = Task.FromResult(true);
    static readonly Task<bool> CompletedFalse = Task.FromResult(false);

    /// <summary>Runs one subscriber; one that throws is logged and skipped, and the others still run.</summary>
    public static bool Guard(string owner, string name, Action run)
    {
        try { run(); return true; }
        catch (Exception ex) { Failed(owner, name, ex); return false; }
    }

    /// <inheritdoc cref="Guard(string, string, Action)"/>
    public static Task<bool> Guard(string owner, string name, Func<Task> run) =>
        Guard(owner, name, run, static callback => callback());

    internal static Task<bool> Guard<T>(string owner, string name, T state, Func<T, Task> run)
    {
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        Task task;
        try
        {
            task = run(state) ?? throw new NullReferenceException($"{owner} {name} returned a null Task.");
        }
        catch (Exception ex) { Failed(owner, name, ex); LogIfSlow(owner, name, started); return CompletedFalse; }
        if (task.IsCompletedSuccessfully)
        {
            LogIfSlow(owner, name, started);
            return CompletedTrue;
        }
        return AwaitGuardAsync(owner, name, task, started);
    }

    static async Task<bool> AwaitGuardAsync(string owner, string name, Task task, long started)
    {
        try { await task; return true; }
        catch (Exception ex) { Failed(owner, name, ex); return false; }
        finally
        {
            // The events a message's handler awaits hold that client's next messages: a slow one names its owner.
            LogIfSlow(owner, name, started);
        }
    }

    internal const double SlowMilliseconds = 30;

    internal static void LogIfSlow(string owner, string name, long started)
    {
        double ms = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        if (ms >= SlowMilliseconds) Console.WriteLine($"[events] {owner} {name} took {ms:0} ms");
    }

    internal static void Failed(string owner, string name, Exception ex) =>
        Console.WriteLine($"[events] {owner} {name} failed (skipped): {ex}");
}

/// <summary>A hostile monster died by the player's hand, inside the kill's commit. What sends messages goes in <see cref="Later"/>: it runs
/// after the commit, in order, whichever way the kill came (a melee hit, a projectile). An atomic kill with
/// CommittedOutput instead requires handlers to commit gameplay synchronously and append primitive output there.</summary>
public sealed record KillContext(Player Player, SpawnedMonster Monster, string VarietyId, (int X, int Y) At)
{
    /// <summary>Optional party snapshot taken before kill notifications or shared credit can be deferred.</summary>
    public IReadOnlyList<Player>? RecipientsAtDeath { get; init; }
    // Attributed owned kills still dispatch league content; only owner-specific triggers filter this flag.
    public bool PlayerKill { get; init; } = true;
    public bool CreditedByGravebind { get; init; }
    /// <summary>When Gravebind credits a party member, the player whose kill/loot chain produced this death.</summary>
    public Player? Producer { get; init; }
    // An atomic kill supplies a primitive packet sink: handlers commit their drops now, rather than
    // retaining a module's deferred mutation across a network await. Ordinary async kills keep Later.
    public List<(byte[] Packet, string? Log)>? CommittedOutput { get; init; }
    public List<Func<Task>> Afterwards { get; } = [];
    public void Later(Func<Task> send) => Afterwards.Add(send);
}

/// <summary>Something that happened to a player's character in a fight: a hit it dealt, a kill, a hit that reached it, a
/// block, a stun it caused, a skill it used. The game module's records derive from this and carry the facts of each
/// (<c>HitLanded</c>, <c>ChargeEvent.Kill</c>, <c>WhenHit</c>, <c>Block</c>, <c>Stun</c>, <c>SkillUse</c>); handed over by
/// <see cref="GameEvents.Combat"/>.</summary>
public abstract record CombatEvent
{
    /// <summary>The monster on the other side (hit, killed, stunned, or the attacker), when the place that recorded the
    /// event knows it.</summary>
    public SpawnedMonster? Monster { get; init; }
    /// <summary>Who of the player's side did it: the character itself, or something it placed or commands
    /// (<see cref="CombatActors"/>). A handler that means "the player's own" checks for <see cref="CombatActors.Self"/>.</summary>
    public string Who { get; init; } = CombatActors.Self;
    /// <summary>How many triggered effects stand between the actor's own action and this event: 0 for a hit of a skill
    /// the player used, 1 for a hit of a skill that hit triggered. What a loop guard reads.</summary>
    public int Depth { get; init; }
    /// <summary>The item this event acts on, when known; null otherwise.</summary>
    public Item? TargetItem { get; init; }
    /// <summary>The inventory id of <see cref="TargetItem"/>, when known; 0 otherwise.</summary>
    public uint TargetItemId { get; init; }
}

/// <summary>The kinds of actor on a player's side that a combat event can come from.</summary>
public static class CombatActors
{
    public const string Self = "self", Totem = "totem", Trap = "trap", Mine = "mine", Minion = "minion";
}

/// <summary>A player's current chat availability (away / do-not-disturb flags and autoreply messages).</summary>
public readonly record struct ChatAvailability(bool Afk, string AfkMessage, bool Dnd, string DndMessage);

/// <summary>Where the framework hands over to the league's code, the modules and the mods.</summary>
public static class GameEvents
{
    /// <summary>Drain pending writes into the save store before the Gateway's final flush.</summary>
    public static readonly GameEvent<Action> BeforeSaveFlush = new();

    static GameEvents()
    {
        Item.ModsWireOf = ResolveItemModsWire;
        Item.ExtraModsOf = ResolveItemExtraMods;
    }

    /// <summary>Adjust an entity's walking speed (cells/second) before its movement is resolved and presented.</summary>
    public static readonly GameEvent<Func<Player, uint, double, double>> MovementSpeed = new();

    public static double ResolveMovementSpeed(Player player, uint entity, double speed)
    {
        var subs = MovementSpeed.SubscribersArray(player);
        for (int i = 0; i < subs.Length; i++)
        {
            var (owner, run) = subs[i];
            try
            {
                double next = run(player, entity, speed);
                if (double.IsFinite(next) && next > 0) speed = next;
            }
            catch (Exception ex) { GameEventOwners.Failed(owner, nameof(MovementSpeed), ex); }
        }
        return speed;
    }

    // ---- The player's connection ---------------------------------------------------------------------------------------

    /// <summary>The player's frames started in an area (each entry): return the content's work for every frame of this area
    /// (with the game seconds since the last), or null when it has none there. <see cref="InArea"/> and <see cref="Always"/> build one.</summary>
    public static readonly GameEvent<Func<Player, Func<Player, double, Task>?>> AreaTick = new();

    /// <summary>Real-time decisions while an area's simulation clock is held. Gameplay time stays unchanged.</summary>
    public static readonly GameEvent<Func<Player, Task>> PausedTick = new();

    /// <summary>An <see cref="AreaTick"/> whose work runs only in the area <paramref name="areaId"/>.</summary>
    public static Func<Player, Func<Player, double, Task>?> InArea(string areaId, Func<Player, Task> run) =>
        player => player.Layout.Id == areaId ? (c, _) => run(c) : null;

    /// <summary>An <see cref="AreaTick"/> whose work runs in every area.</summary>
    public static Func<Player, Func<Player, double, Task>?> Always(Func<Player, double, Task> run) => _ => run;

    /// <summary>An area's own world (GameArea) was made, or a module loaded while it runs: add the rules' systems, stores,
    /// events and timers to it, with the module's lifetime as their source (GameArea.Drop removes them when it unloads). The
    /// connection is the area's first player's, for its league and the area's data; keep nothing of it but the area's.</summary>
    public static readonly GameEvent<Action<GameArea, Player>> AreaStarted = new();

    public sealed record ScriptedMonsterPlan(IReadOnlyList<MonsterKitSkill> Kit, IReadOnlyList<int> LifeThresholds);

    /// <summary>Skills and life thresholds of a monster whose actions a module controls.</summary>
    public static readonly GameEvent<Func<Player, MonsterCatalog.Variety, byte, ScriptedMonsterPlan?>> ScriptedMonster = new();

    public static ScriptedMonsterPlan? ResolveScriptedMonster(Player player, MonsterCatalog.Variety variety, byte level)
    {
        if (!ScriptedMonster.Any) return null;
        foreach (var (owner, run) in ScriptedMonster.Subscribers(player))
        {
            ScriptedMonsterPlan? plan = null;
            if (GameEventOwners.Guard(owner, nameof(ScriptedMonster), () => plan = run(player, variety, level)) && plan?.Kit.Count > 0)
                return plan;
        }
        return null;
    }

    /// <summary>The area was generated: once, when its first player's client sent "area generated" and its monsters are
    /// placed. Place the area's objects here (everyone sees them; a later player is given them as they are). The player is
    /// the one whose entry generated it.</summary>
    public static readonly GameEvent<Func<Player, Task>> AreaGenerated = new();

    /// <summary>Resolves the arrival cell for a transfer whose ticket carried a non-zero
    /// <see cref="PendingTransfer.ArrivalKind"/> once the player is in the destination area. First non-null answer wins.</summary>
    public static readonly GameEvent<Func<Player, byte, (int X, int Y)?>> ArrivalSpot = new();

    public static (int X, int Y)? ResolveArrivalSpot(Player player, byte kind)
    {
        foreach (var (owner, run) in ArrivalSpot.Subscribers(player))
        {
            (int X, int Y)? spot = null;
            if (GameEventOwners.Guard(owner, nameof(ArrivalSpot), () => spot = run(player, kind)) && spot is not null)
                return spot;
        }
        return null;
    }

    /// <summary>A player entered the area (its client sent "area generated"), after the area was generated: the player's own
    /// things and their quest view (the NPCs and quest blockers their quest state shows them).</summary>
    public static readonly GameEvent<Func<Player, Task>> PlayerEntered = new();

    /// <summary>A shrine granted the player a timed buff (BuffDefinitions row, its final stats after the player's shrine
    /// effect modifiers, and its duration in seconds), for the subscribers that pass it on to the player's allies.</summary>
    public static readonly GameEvent<Func<Player, ushort, IReadOnlyList<(uint Key, int Value)>, double, Task>> ShrineBuffGranted = new();

    /// <summary>The player's client finished entering an area (after initial area population, <see cref="PlayerEntered"/>,
    /// and arrival grace setup). Fires once per area connection.</summary>
    public static readonly GameEvent<Func<Player, Task>> ClientReady = new();

    /// <summary>A chat line or slash command sent by the client (<c>C->S 0x0015</c>), before chat routing or command dispatch.
    /// True: this subscriber consumed the message and no further chat or command handling runs.</summary>
    public static readonly GameEvent<Func<ClientMessage, Task<bool>>> ClientMessage = new();

    /// <summary>The player gained one or more character levels: (player, previousLevel, newLevel).</summary>
    public static readonly GameEvent<Func<Player, int, int, Task>> LevelUp = new();

    /// <summary>The player changed a cosmetic slot or skill-gem cosmetic.</summary>
    public static readonly GameEvent<Func<CosmeticChange, Task>> CosmeticChanged = new();

    /// <summary>Tracked microtransaction statistics changed for the player's account: the owned MTX record ids whose
    /// displayed counter values should be sent again. Runs on the kill/pickup path, so subscribers only mark work.</summary>
    public static readonly GameEvent<Action<Player, IReadOnlyList<uint>>> TrackerStatsChanged = new();

    public static void RunTrackerStatsChanged(Player player, IReadOnlyList<uint> recordIds)
    {
        if (recordIds.Count == 0) return;
        var subs = TrackerStatsChanged.SubscribersArray(player);
        for (int i = 0; i < subs.Length; i++)
        {
            var (owner, run) = subs[i];
            try { run(player, recordIds); }
            catch (Exception ex) { GameEventOwners.Failed(owner, nameof(TrackerStatsChanged), ex); }
        }
    }

    /// <summary>A new character was created on Auth, before S→C 0x15 / 0x13 and first area assignment.
    /// Subscribers may override <see cref="CharacterCreatedContext.StartingAreaId"/>, <see cref="CharacterCreatedContext.StartingLevel"/>,
    /// or <see cref="CharacterCreatedContext.SuppressStartKit"/>.</summary>
    public static readonly GameEvent<Func<CharacterCreatedContext, Task>> CharacterCreated = new();

    /// <summary>Evaluates a vendor sale quote for a list of offered items (implemented by the Vendors module).</summary>
    public static readonly GameEvent<Func<Player, IReadOnlyList<InventoryItem>, VendorQuoteResult?>> VendorQuote = new();

    /// <summary>Reveals placeholder rewards (e.g. random Scarab/Catalyst/Tattoo) into concrete items (implemented by the Vendors module).</summary>
    public static readonly GameEvent<Func<Player, IReadOnlyList<Item>, IReadOnlyList<Item>?>> VendorReveal = new();

    /// <summary>Evaluates custom vendor recipes on items offered in an NPC sell window before built-in recipes and
    /// basic sale pricing run.</summary>
    public static readonly GameEvent<Action<VendorRecipeContext>> VendorRecipe = new();

    /// <summary>Fires once the offered items have been exchanged, never for a quote or cancelled trade.</summary>
    public static readonly GameEvent<Func<Player, IReadOnlyList<InventoryItem>, IReadOnlyList<Item>, Task>> VendorSaleCompleted = new();

    /// <summary>The player died in an area, carrying rich context (death kind, count, hardcore flag, XP lost), after death state, XP penalty, and death screen presentation.</summary>
    public static readonly GameEvent<Func<PlayerDiedContext, Task>> PlayerDeath = new();

    /// <summary>Whether an item (<paramref name="player"/> when known, <c>BaseItemTypes</c> hash, item class) may be
    /// placed into and activated in the map device beyond the stock accepted classes and recipes.</summary>
    public static readonly GameEvent<Func<Player?, uint, string, bool>> MapDeviceAcceptsItem = new();

    /// <summary>Quest flags the client holds in the player's current area besides the character's own (their ids): a grant
    /// that belongs to the area, so it is neither saved nor cleared by another module's clean-up of the character's flags. The
    /// client's flag set (the player's create and every quest flag update) and the server's checks
    /// (<c>Game.ClientHasQuestFlag</c>, a combat hot path) both read it, so the two agree; it is read at every check, so answer
    /// from state that is already known, and return an array that is kept (nothing is allocated per call).
    /// <see cref="RunAreaQuestFlags"/> sums the answers.</summary>
    public static readonly GameEvent<Func<Player, IReadOnlyList<string>>> AreaQuestFlags = new();

    /// <summary>The flags the subscribers grant the player in this area; null when none does.</summary>
    public static IReadOnlySet<string>? RunAreaQuestFlags(Player player)
    {
        if (!AreaQuestFlags.Any) return null;
        HashSet<string>? flags = null;
        foreach (var (owner, run) in AreaQuestFlags.Subscribers(player))
            GameEventOwners.Guard(owner, nameof(AreaQuestFlags), () =>
            {
                foreach (string flag in run(player)) (flags ??= []).Add(flag);
            });
        return flags;
    }

    /// <summary>Whether a subscriber grants the player this flag in this area. It allocates nothing (no iterator, closure or
    /// set), because the combat code asks it for every flag it reads.</summary>
    public static bool HasAreaQuestFlag(Player player, string flag)
    {
        var subscribers = AreaQuestFlags.Snapshot;
        if (subscribers.IsEmpty) return false;
        var league = Program.LeagueFor(player);
        for (int i = 0; i < subscribers.Length; i++)
        {
            var subscriber = subscribers[i];
            if (!subscriber.AppliesTo(league, player)) continue;
            try
            {
                var granted = subscriber.Run(player);
                for (int k = 0; k < granted.Count; k++)
                    if (granted[k] == flag) return true;
            }
            catch (Exception ex) { GameEventOwners.Failed(subscriber.Owner, nameof(AreaQuestFlags), ex); }
        }
        return false;
    }

    /// <summary>A new instance's monsters are placed (not a kept instance's, whose monsters come back as they were): place
    /// a league encounter's monsters and objects here (<see cref="LeagueChances"/> rolls how many).</summary>
    public static readonly GameEvent<Func<AreaPopulated, Task>> AreaPopulated = new();

    /// <summary>A new instance's packs, before its share of the shared map pool is drawn: return them changed (another
    /// Scattered list, an empty Pool, <see cref="PackCatalog.AreaPacks.MapRarity"/>) or as they came. Everything that
    /// picks from the instance's packs (the population, strongbox guards) sees the answer.</summary>
    public static readonly GameEvent<Func<Player, PackCatalog.AreaPacks, PackCatalog.AreaPacks>> InstancePacks = new();

    public static PackCatalog.AreaPacks RunInstancePacks(Player player, PackCatalog.AreaPacks area)
    {
        if (!InstancePacks.Any) return area;
        foreach (var (owner, run) in InstancePacks.Subscribers(player))
        {
            GameEventOwners.Guard(owner, nameof(InstancePacks), () =>
            {
                var next = run(player, area);
                if (next is { Scattered: not null, Named: not null, Bosses: not null, Pool: not null,
                    Absent: not null, AllWorldBosses: not null }) area = next;
            });
        }
        return area;
    }

    /// <summary>The player has used an area transition to another room of this instance.</summary>
    public static readonly GameEvent<Func<Player, Task>> LocalGateUsed = new();

    /// <summary>The player is about to leave the area or the game, with why.</summary>
    public static readonly GameEvent<Func<Player, string, Task>> PlayerLeaving = new();

    /// <summary>The character has left the game (a logout, a disconnect; not an area change) and its save is written:
    /// nothing of that connection writes it again, and a login of the character waits for the subscribers before it
    /// reads it. The place to replace a character's save. Not run when the last save failed, or for a connection that never
    /// loaded the character (a refused login).</summary>
    public static readonly GameEvent<Func<Player, Task>> CharacterAtRest = new();

    /// <summary>The player's hideout is being furnished: place stations here.</summary>
    public static readonly GameEvent<Func<Player, Task>> HideoutReady = new();

    /// <summary>The hideout editor moved or turned an object and saved its placement: the object id and where it stands now.</summary>
    public static readonly GameEvent<Func<Player, uint, HideoutPlacement, Task>> HideoutObjectMoved = new();

    /// <summary>Messages sent as the player enters an area, before its objects: a log line and the message.</summary>
    public static readonly GameEvent<Func<Player, IEnumerable<(string Log, byte[] Message)>>> EnterMessages = new();

    /// <summary>Messages sent with the player's own, before 0x21 activates the area: what the client's UI reads once as
    /// it attaches to the area (a ruleset some of its windows look up then). A log line and the message.</summary>
    public static readonly GameEvent<Func<Player, IEnumerable<(string Log, byte[] Message)>>> BeforeEnterMessages = new();

    /// <summary>Static objects created for each joining player before the world activates, alongside area transitions.</summary>
    public static readonly GameEvent<Func<Player, (uint Id, string Type, QuestObject Object)?>> BeforeEnterObject = new();

    /// <summary>What the area's first message says beyond the server's own; null for no opinion. The first answer wins.</summary>
    public static readonly GameEvent<Func<Player, AreaHeader?>> AreaHeader = new();

    /// <summary>Rulesets needed when this map's terrain and world are created. Evaluated after terrain overrides.</summary>
    public static readonly GameEvent<Func<Player, (byte Row, byte? PreloadGroup)?>> AreaRuleset = new();

    public static (List<byte> Rows, List<byte> PreloadGroups) AreaRulesets(Player player)
    {
        var rows = new List<byte>();
        var groups = new List<byte>();
        foreach (var (owner, run) in AreaRuleset.Subscribers(player))
            GameEventOwners.Guard(owner, nameof(AreaRuleset), () =>
            {
                if (run(player) is not { } entry) return;
                if (!rows.Contains(entry.Row)) rows.Add(entry.Row);
                if (entry.PreloadGroup is { } group && !groups.Contains(group)) groups.Add(group);
            });
        return (rows, groups);
    }

    /// <summary>A map device's checked input before any item is consumed.</summary>
    public static readonly GameEvent<Action<MapOpening>> MapOpening = new();

    /// <summary>A map run has closed or been replaced: its portals are gone or being retired and it can no longer be
    /// entered. MapDevice itself only removes runs; the activation/close path publishes this event right afterwards
    /// (after <see cref="MapDevice.Activate"/> or <see cref="MapDevice.TakeOpenMap"/> has removed the run), and before a
    /// replacing activation's <c>OnActivated</c> callbacks run. <c>player</c> is the observer (the character who
    /// activated the replacement, used the expired portal or closed the entrances) and may be a guest or device user;
    /// <c>map.Owner</c> is the character who opened the closed run and may differ from the observer. Every run closed
    /// by one activation is reported (including other characters' runs sharing the same entrance), and late
    /// expiry/replacement paths may report the same run again, so subscribers must be idempotent.</summary>
    public static readonly GameEvent<Func<Player, MapDevice.OpenMap, Task>> MapClosed = new();

    public static async Task NotifyMapClosed(Player player, MapDevice.OpenMap map)
    {
        foreach (var (owner, run) in MapClosed.Subscribers(player))
            await GameEventOwners.Guard(owner, nameof(MapClosed), () => run(player, map));
    }

    public static void ResolveMapOpening(MapOpening request)
    {
        foreach (var (owner, run) in MapOpening.Subscribers(request.Player))
        {
            GameEventOwners.Guard(owner, nameof(MapOpening), () => run(request));
            if (request.Refused) break;
        }
        if (request.Opening is not null)
            foreach (string message in request.UnhandledContent)
                Console.WriteLine($"[map-content] {message}");
    }

    /// <summary>A monster's name as it is created: the player it is created for, its variety's Id, rarity, level, whether it
    /// is friendly, and the name it would show (a name its spawner gave it, else null: its own, or its rare name words).
    /// Return a name to show instead, or null to keep that one.</summary>
    public static readonly GameEvent<Func<Player, string, MonsterRarity, int, bool, string?, string?>> MonsterName = new();

    public static string? NameMonster(Player player, string variety, MonsterRarity rarity, int level, bool friendly, string? name)
    {
        var subscribers = MonsterName.Snapshot;
        if (subscribers.IsEmpty) return name;
        var league = Program.LeagueFor(player);
        for (int i = 0; i < subscribers.Length; i++)
        {
            var subscriber = subscribers[i];
            if (!subscriber.AppliesTo(league, player)) continue;
            try
            {
                if (subscriber.Run(player, variety, rarity, level, friendly, name) is { Length: > 0 } given) name = given;
            }
            catch (Exception ex) { GameEventOwners.Failed(subscriber.Owner, nameof(MonsterName), ex); }
        }
        return name;
    }

    /// <summary>Extra monster stats as a hostile monster is created: the player it is created for, its variety's Id and
    /// rarity. Return stats (an encounter's more life, <c>MonsterModCatalog.EncounterLifeStat</c>) or null; the results of
    /// all subscribers are added to the monster's effects. Runs only when the monster's mods are freshly rolled (not for a kept one;
    /// a revived monster's mods are rolled anew from its affixes, so it gets them once). Values for the same stat add, as
    /// <c>MonsterModEffects.Combine</c> does for a map's stats: two subscribers' "more" for one stat add rather than multiply.</summary>
    public static readonly GameEvent<Func<Player, string, MonsterRarity, IReadOnlyDictionary<uint, int>?>> MonsterSpawnStats = new();

    public static Dictionary<uint, int>? SpawnStatsOf(Player player, string variety, MonsterRarity rarity)
    {
        var subscribers = MonsterSpawnStats.Snapshot;
        if (subscribers.IsEmpty) return null;
        var league = Program.LeagueFor(player);
        Dictionary<uint, int>? sum = null;
        for (int i = 0; i < subscribers.Length; i++)
        {
            var subscriber = subscribers[i];
            if (!subscriber.AppliesTo(league, player)) continue;
            try
            {
                if (subscriber.Run(player, variety, rarity) is not { Count: > 0 } stats) continue;
                sum ??= [];
                foreach (var (key, value) in stats) sum[key] = sum.GetValueOrDefault(key) + value;
            }
            catch (Exception ex) { GameEventOwners.Failed(subscriber.Owner, nameof(MonsterSpawnStats), ex); }
        }
        return sum;
    }

    /// <summary>Snapshot a specific encounter's recipients synchronously at death. Subscribers run while combat
    /// holds the <c>Monsters</c> / <c>ProjectileMutation</c> locks, so they must be fast, non-blocking, and lock-free.
    /// Return null for unrelated varieties. The first matching provider supplies both kill notifications.</summary>
    public static readonly GameEvent<Func<Player, string, IReadOnlyList<Player>?>> KillRecipients = new();

    // Distinguish an unrelated kill from a tracked encounter with no eligible recipients.
    static readonly IReadOnlyList<Player> UntrackedKill = new List<Player>();

    public static void FreezeKillRecipients(Player player, SpawnedMonster monster) =>
        monster.PendingKillRecipients = CaptureKillRecipients(player, monster) ?? UntrackedKill;

    public static IReadOnlyList<Player>? TakeKillRecipients(Player player, SpawnedMonster monster)
    {
        var pending = Interlocked.Exchange(ref monster.PendingKillRecipients, null);
        if (ReferenceEquals(pending, UntrackedKill)) return null;
        // Scripted kills can enter the kill pipeline directly without a lethal combat hit.
        return pending ?? CaptureKillRecipients(player, monster);
    }

    static IReadOnlyList<Player>? CaptureKillRecipients(Player player, SpawnedMonster monster)
    {
        if (monster.Variety is not { } variety) return null;
        foreach (var (owner, run) in KillRecipients.SubscribersArray(player))
        {
            try
            {
                if (run(player, variety.Id) is { } recipients)
                    return recipients.Count == 0 ? [] : [.. recipients];
            }
            catch (Exception ex)
            {
                GameEventOwners.Failed(owner, nameof(KillRecipients), ex);
                continue;
            }
        }
        return null;
    }

    /// <summary>A hostile monster died by the player's hand, after its kill was committed (<see cref="Kill"/> runs inside the commit).</summary>
    public static readonly GameEvent<Func<MonsterKill, Task>> MonsterKilled = new();

    /// <summary>An option picked in an NPC's dialogue; what an option does is a module's. True: it was this subscriber's. An option nothing
    /// answers does nothing.</summary>
    public static readonly GameEvent<Func<NpcOption, Task<bool>>> NpcOption = new();

    /// <summary>The player right-clicked a removable buff icon to cancel it (C→S 0x004b, buff instance id).
    /// True: this subscriber owned and removed that buff.</summary>
    public static readonly GameEvent<Func<Player, ushort, Task<bool>>> BuffCancel = new();

    /// <summary>A lockstep client pressed a built-in, non-gem skill (C→S 0x018e without the Move skill): its skill id
    /// and the game cell it aimed at. Modules use this for the Delve Flare and Dynamite buttons, which the client sends
    /// this way rather than through 0x0190.</summary>
    public static readonly GameEvent<Func<Player, ushort, int, int, Task>> LockstepBuiltinSkill = new();

    /// <summary>Whether this subscriber fills the sub-area of an ExtraTerrainFeatures row (by its Id). A gate the layout links
    /// to such a sub-area (<see cref="AreaTransitionObject.Feature"/>) stands only where a subscriber answers true.</summary>
    public static readonly GameEvent<Func<Player, string, bool>> FeatureFilled = new();

    /// <summary>Whether a subscriber of the connection's league fills the row's sub-area (<see cref="FeatureFilled"/>).</summary>
    public static bool FillsFeature(Player player, string row)
    {
        foreach (var (owner, run) in FeatureFilled.Subscribers(player))
        {
            bool filled = false;
            if (GameEventOwners.Guard(owner, nameof(FeatureFilled), () => filled = run(player, row)) && filled) return true;
        }
        return false;
    }

    /// <summary>A module's special reward pool produced its items (e.g. a shipping port's rewards): subscribers may add,
    /// change or remove rewards before they are stored. <see cref="RewardPoolRoll.PoolId"/> and
    /// <see cref="RewardPoolRoll.Details"/> name the pool and its source context.</summary>
    public static readonly GameEvent<Action<RewardPoolRoll>> RewardPool = new();

    public static void RunRewardPool(RewardPoolRoll roll)
    {
        foreach (var (owner, run) in RewardPool.Subscribers(roll.Player))
        {
            var before = roll.Rewards.ToArray();
            bool applied = GameEventOwners.Guard(owner, nameof(RewardPool), () => run(roll));
            // A throwing listener, or invalid edits such as a null item, must not leave partial state for the next
            // listener or break reward serialization for the caller.
            if (applied && roll.Rewards.All(reward => reward is not null)) continue;
            roll.Rewards.Clear();
            roll.Rewards.AddRange(before);
        }
    }

    /// <summary>What a chest or strongbox drops, after the server rolled it and before it lies on the ground: a
    /// subscriber may add, change or remove drops. The kind is "chest", "strongbox" or "corrupted strongbox", the id the
    /// chest's or the box type's own.</summary>
    public static readonly GameEvent<Action<Player, string, string, List<ItemDrops.Drop>>> ChestDrops = new();

    public static void RunChestDrops(Player player, string kind, string id, List<ItemDrops.Drop> drops)
    {
        var subscribers = ChestDrops.Snapshot;
        if (subscribers.IsEmpty) return;
        var league = Program.LeagueFor(player);
        for (int i = 0; i < subscribers.Length; i++)
        {
            var subscriber = subscribers[i];
            if (!subscriber.AppliesTo(league, player)) continue;
            try { subscriber.Run(player, kind, id, drops); }
            catch (Exception ex) { GameEventOwners.Failed(subscriber.Owner, nameof(ChestDrops), ex); }
        }
    }

    /// <summary>A killed monster's drops, before they are rolled: scale them, add items, or cancel them.</summary>
    public static readonly GameEvent<Action<DropRoll>> Drops = new();
    /// <summary>A newly generated ground item's final contents, before publication, for kills and containers alike.</summary>
    public static readonly GameEvent<Func<Player, Item, Item>> GroundItemPreparing = new();

    // What preparation answered: a caller that prepares before InstanceGround.Add must not roll the same drop again.
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Item, object> PreparedDrops = new();

    /// <summary>Runs <see cref="GroundItemPreparing"/> once per drop: an item it has already answered with is returned
    /// as it is (a converted currency is never converted again).</summary>
    public static Item PrepareGroundItem(Player player, Item item)
    {
        var subs = GroundItemPreparing.SubscribersArray(player);
        if (subs.Length == 0 || PreparedDrops.TryGetValue(item, out _)) return item;
        for (int i = 0; i < subs.Length; i++)
        {
            var (owner, run) = subs[i];
            try { item = run(player, item); }
            catch (Exception ex) { GameEventOwners.Failed(owner, nameof(GroundItemPreparing), ex); }
        }
        PreparedDrops.AddOrUpdate(item, PreparedDrops);
        return item;
    }

    /// <summary>A newly dropped ground item (a monster's or container's, not one a player dropped): true when a subscriber
    /// consumes it, so it never lies on the ground. The first subscriber that answers decides. Runs once per drop, so keep
    /// it cheap.</summary>
    public static readonly GameEvent<Func<Player, WorldItemObject, bool>> GroundItemClaiming = new();

    public static bool ClaimGroundItem(Player player, WorldItemObject item)
    {
        var subs = GroundItemClaiming.SubscribersArray(player);
        for (int i = 0; i < subs.Length; i++)
        {
            var (owner, run) = subs[i];
            try { if (run(player, item)) return true; }
            catch (Exception ex) { GameEventOwners.Failed(owner, nameof(GroundItemClaiming), ex); }
        }
        return false;
    }

    /// <summary>A newly dropped ground item (a monster's or container's, not one a player dropped): the player it is allocated
    /// to for a while, and for how long, or null to leave it free for all. The first subscriber that answers decides.
    /// Runs once per drop, so keep it cheap.</summary>
    public static readonly GameEvent<Func<Player, WorldItemObject, GroundAllocation?>> GroundItemAllocating = new();

    /// <summary>A ground item or gold pile was picked up: the item and how many units went into the player's inventory.
    /// Raised after the pickup commits; listeners must not block the pickup.</summary>
    public static readonly GameEvent<Func<Player, Item, int, Task>> GroundItemPicked = new();

    public static async Task RunGroundItemPicked(Player player, Item item, int quantity)
    {
        var subs = GroundItemPicked.SubscribersArray(player);
        for (int i = 0; i < subs.Length; i++)
        {
            var (owner, run) = subs[i];
            await GameEventOwners.Guard(owner, nameof(GroundItemPicked), (run, player, item, quantity),
                static s => s.run(s.player, s.item, s.quantity));
        }
    }

    public static GroundAllocation? AllocateGroundItem(Player player, WorldItemObject item)
    {
        var subs = GroundItemAllocating.SubscribersArray(player);
        for (int i = 0; i < subs.Length; i++)
        {
            var (owner, run) = subs[i];
            try { if (run(player, item) is { } answer) return answer; }
            catch (Exception ex) { GameEventOwners.Failed(owner, nameof(GroundItemAllocating), ex); }
        }
        return null;
    }

    /// <summary>An allocated ground item's create as the area recorded it is about to be written to a joining client: return
    /// the create as it stands now (the recorded one carries the allocation time as it was when the item dropped).</summary>
    public static readonly GameEvent<Func<Player, uint, byte[], byte[]?>> AllocatedGroundItemReplay = new();

    public static byte[] ReplayAllocatedGroundItem(Player joiner, uint id, byte[] recorded)
    {
        foreach (var (owner, run) in AllocatedGroundItemReplay.Subscribers(joiner))
        {
            byte[]? replaced = null;
            if (GameEventOwners.Guard(owner, nameof(AllocatedGroundItemReplay), () => replaced = run(joiner, id, recorded)) && replaced is not null)
                return replaced;
        }
        return recorded;
    }

    /// <summary>A gamble window as it opens (an NPC whose shop is the black market, window kind 10): add, remove or reprice
    /// its offers.</summary>
    public static readonly GameEvent<Action<GambleWindow>> Gambles = new();

    /// <summary>The experience of a kill, after the level penalty, before the character and its gems gain it.</summary>
    public static readonly GameEvent<Action<ExperienceGain>> Experience = new();

    /// <summary>A gem skill's own stats at a level, as the game data has them (GrantedEffects Id, gem level, stats by
    /// <c>Stats.dat</c> row + 1): change, add or remove them. Filtered by the active league (<see cref="GameArea.Current"/>
    /// / <see cref="Program.ViewOf"/> / <see cref="Program.ActingPlayer"/>; league-only subscribers are skipped when no
    /// league context is active).</summary>
    public static readonly GameEvent<Action<string, int, Dictionary<uint, int>>> GemLevelStats = new();

    public static void RunGemLevelStats(string effect, int level, Dictionary<uint, int> stats)
    {
        var subscribers = GemLevelStats.Snapshot;
        if (subscribers.IsEmpty) return;
        var league = CurrentLeague();
        for (int i = 0; i < subscribers.Length; i++)
        {
            var subscriber = subscribers[i];
            if (league is not null ? !subscriber.AppliesTo(league)
                : subscriber.Rank is GameEventOwners.LeagueRank or GameEventOwners.LeagueModRank)
                continue;
            try { subscriber.Run(effect, level, stats); }
            catch (Exception ex) { GameEventOwners.Failed(subscriber.Owner, nameof(GemLevelStats), ex); }
        }
    }

    /// <summary>How many times a player's spell cast repeats (Spell Echo and the like) for the gem skill on that slot id
    /// (GrantedEffects Id, the game's count): return another count, or null to leave it.</summary>
    public static readonly GameEvent<Func<Player, ushort, string, int, int?>> SpellRepeatCount = new();

    public static int RunSpellRepeatCount(Player player, ushort skill, string effect, int repeats)
    {
        var subscribers = SpellRepeatCount.Snapshot;
        if (subscribers.IsEmpty) return repeats;
        var league = Program.LeagueFor(player);
        int count = repeats;
        for (int i = 0; i < subscribers.Length; i++)
        {
            var subscriber = subscribers[i];
            if (!subscriber.AppliesTo(league, player)) continue;
            try { if (subscriber.Run(player, skill, effect, count) is int n) count = n; }
            catch (Exception ex) { GameEventOwners.Failed(subscriber.Owner, nameof(SpellRepeatCount), ex); }
        }
        return count;
    }

    /// <summary>Whether a kill by the player's minion, totem, trap or mine counts as the player's own as well: true runs
    /// the player's on-kill effects, charges and kill events for it.</summary>
    public static readonly GameEvent<Func<Player, SpawnedMonster, bool>> OwnedKillCountsAsYours = new();

    public static bool RunOwnedKillCountsAsYours(Player player, SpawnedMonster monster)
    {
        var subscribers = OwnedKillCountsAsYours.Snapshot;
        if (subscribers.IsEmpty) return false;
        var league = Program.LeagueFor(player);
        bool yours = false;
        for (int i = 0; i < subscribers.Length; i++)
        {
            var subscriber = subscribers[i];
            if (!subscriber.AppliesTo(league, player)) continue;
            try { if (subscriber.Run(player, monster)) yours = true; }
            catch (Exception ex) { GameEventOwners.Failed(subscriber.Owner, nameof(OwnedKillCountsAsYours), ex); }
        }
        return yours;
    }

    /// <summary>Whether a corpse may be raised by a minion skill (the skill's SummonCatalog family: "Spectre", "Zombie",
    /// ...): true or false decides, null leaves it to the game (no unique monsters, the corpse's own rules).</summary>
    public static readonly GameEvent<Func<Player, SpawnedMonster, string, bool?>> CorpseRaisable = new();

    public static bool? RunCorpseRaisable(Player player, SpawnedMonster corpse, string family)
    {
        var subscribers = CorpseRaisable.Snapshot;
        if (subscribers.IsEmpty) return null;
        var league = Program.LeagueFor(player);
        bool? said = null;
        for (int i = 0; i < subscribers.Length; i++)
        {
            var subscriber = subscribers[i];
            if (!subscriber.AppliesTo(league, player)) continue;
            try { if (subscriber.Run(player, corpse, family) is bool b) said = b; }
            catch (Exception ex) { GameEventOwners.Failed(subscriber.Owner, nameof(CorpseRaisable), ex); }
        }
        return said;
    }

    /// <summary>Overrides the attribute value checked against gem attribute requirements (<see cref="Stat.Strength"/>,
    /// <see cref="Stat.Dexterity"/>, <see cref="Stat.Intelligence"/>): return a replacement value or null to keep the
    /// character's attribute, so mods using <c>virtual_*_for_requirements</c> keep server gem checks in step.</summary>
    public static readonly GameEvent<Func<Player, uint, int, int?>> RequirementAttribute = new();

    public static int ResolveRequirementAttribute(Player player, uint attribute, int value)
    {
        var subscribers = RequirementAttribute.Snapshot;
        if (subscribers.IsEmpty) return value;
        var league = Program.LeagueFor(player);
        int resolved = value;
        for (int i = 0; i < subscribers.Length; i++)
        {
            var subscriber = subscribers[i];
            if (!subscriber.AppliesTo(league, player)) continue;
            try { if (subscriber.Run(player, attribute, resolved) is int next) resolved = next; }
            catch (Exception ex) { GameEventOwners.Failed(subscriber.Owner, nameof(RequirementAttribute), ex); }
        }
        return resolved;
    }

    /// <summary>Overrides the character level that level requirements are checked against: socketing and using gems,
    /// the requirement a socketed gem adds to its item, how far a gem's experience may level it, and equipping and
    /// wearing items (charms, jewels and tinctures too). Return a replacement level or null to keep the character's own.
    /// The client checks levels itself: gems by its own tables, so a mod raising this needs a client half for them, and an
    /// item by the requirement the server sends (<c>Item.LevelRequirementOf</c>, which the mod can wrap to lower it).</summary>
    public static readonly GameEvent<Func<Player, int, int?>> RequirementLevel = new();

    public static int ResolveRequirementLevel(Player player, int level)
    {
        var subscribers = RequirementLevel.Snapshot;
        if (subscribers.IsEmpty) return level;
        var league = Program.LeagueFor(player);
        int resolved = level;
        for (int i = 0; i < subscribers.Length; i++)
        {
            var subscriber = subscribers[i];
            if (!subscriber.AppliesTo(league, player)) continue;
            try { if (subscriber.Run(player, resolved) is int next) resolved = next; }
            catch (Exception ex) { GameEventOwners.Failed(subscriber.Owner, nameof(RequirementLevel), ex); }
        }
        return resolved;
    }

    /// <summary>Overrides the <c>Characters.dat</c> row used for player visual presentation (entity <c>ObjectType</c>,
    /// <c>PlayerClass</c> byte / <c>ClassIndex</c> for equipment and MTX mesh fitting, wrist FX, and character voice
    /// lines/sounds, <c>.ao</c> / <c>.act</c> rig and animations, area preloads, animation contact timing, and player
    /// clones/mirages) without altering gameplay class identity (server stats, passive tree <c>0x0033</c>, ascendancy,
    /// descendancy, base attributes, and gem/item requirements). Resolved outside locks via
    /// <see cref="RefreshPlayerVisualClassRow"/> at area entry and cached on
    /// <see cref="Player.ResolvedVisualClassRow"/>. Return a valid row index or null to keep the previous
    /// value.</summary>
    public static readonly GameEvent<Func<Player, int, int?>> PlayerVisualClassRow = new();

    public static int ResolvePlayerVisualClassRow(Player player)
    {
        var subscribers = PlayerVisualClassRow.Snapshot;
        if (subscribers.IsEmpty || !GameServer.Core.ClientTables.Has("Characters"))
            return player.Character.ClassRow;
        var league = Program.LeagueFor(player);
        int maxRows = GameServer.Core.ClientTables.Table("Characters").Count;
        int resolved = player.Character.ClassRow;
        for (int i = 0; i < subscribers.Length; i++)
        {
            var subscriber = subscribers[i];
            if (!subscriber.AppliesTo(league, player)) continue;
            try
            {
                if (subscriber.Run(player, resolved) is int next && next >= 0 && next < maxRows)
                    resolved = next;
            }
            catch (Exception ex) { GameEventOwners.Failed(subscriber.Owner, nameof(PlayerVisualClassRow), ex); }
        }
        return resolved;
    }

    /// <summary>Resolves <see cref="PlayerVisualClassRow"/> and caches the result on
    /// <see cref="Player.ResolvedVisualClassRow"/> so locked combat, projectile, and mirage paths read the player's
    /// active area visual class without invoking mod callbacks under a lock. Call outside locks.</summary>
    public static int RefreshPlayerVisualClassRow(Player player)
    {
        int resolved = ResolvePlayerVisualClassRow(player);
        player.SetResolvedVisualClassRow(resolved);
        return resolved;
    }

    /// <summary>Stats added to the character's own, by <c>Stats.dat</c> id, whenever the server rebuilds its stats.</summary>
    public static readonly GameEvent<Action<StatSheet>> Stats = new();

    /// <summary>Extra worn items counted as stat inputs only: their mods join the character's stat sources and conditions,
    /// their local defences the armour slots' defences. They host no gems or granted skills, and checks that look for one
    /// worn item (weapon hit stats, gem requirements, unique mechanics such as Her Embrace) still read the real inventory.
    /// Rows outside the equipment rows are dropped; ids must be stable and distinct from real items.</summary>
    public static readonly GameEvent<Func<Player, IReadOnlyList<(byte Row, InventoryItem Item)>,
        IReadOnlyList<(byte Row, InventoryItem Item)>>> ItemStatSources = new();

    static readonly System.Collections.Concurrent.ConcurrentDictionary<ushort, GameEvent<Func<Player, byte[], Task<bool>>>> Packets = new();

    /// <summary>A client message (C→S) with this opcode, the whole message with its opcode, before the Gateway handles it. True: it was
    /// taken, and the Gateway's own handler does not run.</summary>
    public static GameEvent<Func<Player, byte[], Task<bool>>> Packet(ushort opcode) => Packets.GetOrAdd(opcode, _ => new());

    /// <summary>Whether anything subscribes to client messages with this opcode.</summary>
    public static bool WantsPacket(ushort opcode) => Packets.TryGetValue(opcode, out var packet) && packet.Any;

    static readonly System.Collections.Concurrent.ConcurrentDictionary<byte, GameEvent<Func<Player, ReadOnlyMemory<byte>, Task<bool>>>> RulesetActions = new();

    /// <summary>A client ruleset action (<c>C→S 0x02ca</c>) for <paramref name="rulesetId"/> (the <c>Rulesets.dat</c> row).
    /// Subscribers receive only that ruleset's payload bytes and return true when handled, never hijacking other rulesets.</summary>
    public static GameEvent<Func<Player, ReadOnlyMemory<byte>, Task<bool>>> RulesetAction(byte rulesetId) =>
        RulesetActions.GetOrAdd(rulesetId, _ => new());

    /// <summary>Dispatches a <c>C→S 0x02ca</c> ruleset payload to subscribers registered for <paramref name="rulesetId"/>.
    /// Returns true as soon as one subscriber consumes it.</summary>
    public static async Task<bool> RunRulesetAction(Player player, byte rulesetId, ReadOnlyMemory<byte> payload)
    {
        if (!RulesetActions.TryGetValue(rulesetId, out var evt) || !evt.Any) return false;
        foreach (var (owner, run) in evt.Subscribers(player))
        {
            bool handled = false;
            if (await GameEventOwners.Guard(owner, $"RulesetAction(0x{rulesetId:x2})", async () => handled = await run(player, payload)) && handled)
                return true;
        }
        return false;
    }

    /// <summary>A chat command, <c>/name args…</c>, through <see cref="CommandsBuilding"/>. The Gateway's own commands, and those added
    /// before it, keep their name. One that throws tells the player it failed, and the error is in the Gateway's log.</summary>
    public static IDisposable Command(string owner, string name, string usage, Func<Player, string[], Task> run, params string[] arguments) =>
        CommandsBuilding.Add(owner, (commands, player) => commands.TryAdd(name, usage, async args =>
        {
            if (!await GameEventOwners.Guard(owner, $"/{name}", () => run(player, args)))
                await commands.Reply($"/{name} failed ({owner}); the error is in the Gateway's log. Usage: {usage}");
        }, arguments));

    /// <summary>The content's work for the area the player just entered (<see cref="AreaTick"/>); empty when none has any.</summary>
    public static List<(string Owner, Func<Player, double, Task> Run)> AreaTickWork(Player player)
    {
        List<(string, Func<Player, double, Task>)> work = [];
        foreach (var (owner, start) in AreaTick.Subscribers(player))
            if (start(player) is { } run) work.Add((owner, run));
        return work;
    }

    public static Task RunAreaTick(List<(string Owner, Func<Player, double, Task> Run)> work, Player player, double seconds)
    {
        int count = work.Count;
        if (count == 0) return Task.CompletedTask;
        for (int i = 0; i < count; i++)
        {
            var (owner, run) = work[i];
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            Task task;
            try { task = run(player, seconds) ?? throw new NullReferenceException($"{owner} {nameof(AreaTick)} returned a null Task."); }
            catch (Exception ex) { GameEventOwners.Failed(owner, nameof(AreaTick), ex); GameEventOwners.LogIfSlow(owner, nameof(AreaTick), started); continue; }
            if (!task.IsCompletedSuccessfully)
                return RunAreaTickSlowAsync(work, player, seconds, i, owner, task, started);
            GameEventOwners.LogIfSlow(owner, nameof(AreaTick), started);
        }
        return Task.CompletedTask;
    }

    static async Task RunAreaTickSlowAsync(List<(string Owner, Func<Player, double, Task> Run)> work, Player player, double seconds,
        int index, string firstOwner, Task firstTask, long started)
    {
        try { await firstTask; }
        catch (Exception ex) { GameEventOwners.Failed(firstOwner, nameof(AreaTick), ex); }
        finally { GameEventOwners.LogIfSlow(firstOwner, nameof(AreaTick), started); }
        for (int i = index + 1; i < work.Count; i++)
        {
            var (owner, run) = work[i];
            await GameEventOwners.Guard(owner, nameof(AreaTick), (run, player, seconds),
                static tick => tick.run(tick.player, tick.seconds));
        }
    }

    /// <summary>One player's area work, refreshed only when its subscriptions change.</summary>
    public sealed class AreaTickRunner(Player player)
    {
        long _revision = -1;
        Dictionary<long, Func<Player, double, Task>?> _bindings = [];
        List<(string Owner, Func<Player, double, Task> Run)> _work = [];

        /// <summary>Whether an area frame has callbacks to run or changed subscriptions to bind.</summary>
        public bool NeedsTick => _work.Count != 0 || AreaTick.Revision != _revision;

        public Task Run(double seconds)
        {
            long revision = AreaTick.Revision;
            if (revision != _revision) Refresh(revision);
            return _work.Count == 0 ? Task.CompletedTask : RunAreaTick(_work, player, seconds);
        }

        void Refresh(long revision)
        {
            var league = Program.LeagueFor(player);
            Dictionary<long, Func<Player, double, Task>?> bindings = [];
            List<(string Owner, Func<Player, double, Task> Run)> work = [];
            foreach (var subscriber in AreaTick.Snapshot)
            {
                if (!subscriber.AppliesTo(league, player)) continue;
                // Other subscribers keep the state they already bound, including ones that opted out of the area.
                if (!_bindings.TryGetValue(subscriber.Id, out var run))
                    GameEventOwners.Guard(subscriber.Owner, nameof(AreaTick), () => { run = subscriber.Run(player); });
                bindings.Add(subscriber.Id, run);
                if (run is not null) work.Add((subscriber.Owner, run));
            }
            _bindings = bindings;
            _work = work;
            // Record the revision read before enumeration, so a concurrent change is seen on the next frame.
            _revision = revision;
        }
    }

    public static async Task RunAreaGenerated(Player player)
    {
        foreach (var (owner, run) in AreaGenerated.Subscribers(player)) await GameEventOwners.Guard(owner, nameof(AreaGenerated), () => run(player));
    }

    public static async Task RunPlayerEntered(Player player)
    {
        foreach (var (owner, run) in PlayerEntered.Subscribers(player)) await GameEventOwners.Guard(owner, nameof(PlayerEntered), () => run(player));
    }

    public static readonly GameEvent<Func<Player, double, bool>> PreventDeferredDeath = new();

    public static bool PreventsDeferredDeath(Player player, double due)
    {
        foreach (var (owner, run) in PreventDeferredDeath.Subscribers(player))
        {
            bool protectedAtDue = false;
            if (GameEventOwners.Guard(owner, nameof(PreventDeferredDeath), () => protectedAtDue = run(player, due))
                && protectedAtDue) return true;
        }
        return false;
    }

    public static async Task RunShrineBuffGranted(Player player, ushort buffRow, IReadOnlyList<(uint Key, int Value)> stats, double seconds)
    {
        foreach (var (owner, run) in ShrineBuffGranted.Subscribers(player))
            await GameEventOwners.Guard(owner, nameof(ShrineBuffGranted), () => run(player, buffRow, stats, seconds));
    }

    public static async Task RunCharacterAtRest(Player player)
    {
        foreach (var (owner, run) in CharacterAtRest.Subscribers(player)) await GameEventOwners.Guard(owner, nameof(CharacterAtRest), () => run(player));
    }

    public static async Task RunAreaPopulated(AreaPopulated area)
    {
        foreach (var (owner, run) in AreaPopulated.Subscribers(area.Player)) await GameEventOwners.Guard(owner, nameof(AreaPopulated), () => run(area));
    }

    public static async Task RunLocalGateUsed(Player player)
    {
        foreach (var (owner, run) in LocalGateUsed.Subscribers(player)) await GameEventOwners.Guard(owner, nameof(LocalGateUsed), () => run(player));
    }

    public static async Task RunPlayerLeaving(Player player, string why)
    {
        foreach (var (owner, run) in PlayerLeaving.Subscribers(player)) await GameEventOwners.Guard(owner, nameof(PlayerLeaving), () => run(player, why));
    }

    public static async Task RunHideoutReady(Player player)
    {
        foreach (var (owner, run) in HideoutReady.Subscribers(player)) await GameEventOwners.Guard(owner, nameof(HideoutReady), () => run(player));
    }

    public static async Task RunHideoutObjectMoved(Player player, uint objectId, HideoutPlacement at)
    {
        foreach (var (owner, run) in HideoutObjectMoved.Subscribers(player))
            await GameEventOwners.Guard(owner, nameof(HideoutObjectMoved), () => run(player, objectId, at));
    }

    public static List<(string Log, byte[] Message)> RunEnterMessages(Player player)
    {
        var messages = new List<(string, byte[])>();
        foreach (var (owner, run) in EnterMessages.Subscribers(player)) GameEventOwners.Guard(owner, nameof(EnterMessages), () => messages.AddRange(run(player)));
        return messages;
    }

    public static List<(string Log, byte[] Message)> RunBeforeEnterMessages(Player player)
    {
        var messages = new List<(string, byte[])>();
        foreach (var (owner, run) in BeforeEnterMessages.Subscribers(player))
            GameEventOwners.Guard(owner, nameof(BeforeEnterMessages), () => messages.AddRange(run(player)));
        return messages;
    }

    public static AreaHeader? RunAreaHeader(Player player)
    {
        AreaHeader? header = null;
        foreach (var (owner, run) in AreaHeader.Subscribers(player))
        {
            GameEventOwners.Guard(owner, nameof(AreaHeader), () => header = run(player));
            if (header is not null) break;
        }
        return header;
    }

    public static Task RunMonsterKilled(MonsterKill kill)
    {
        var subs = MonsterKilled.SubscribersArray(kill.Player);
        if (subs.Length == 0) return Task.CompletedTask;
        for (int i = 0; i < subs.Length; i++)
        {
            var (owner, run) = subs[i];
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            Task task;
            try { task = run(kill) ?? throw new NullReferenceException($"{owner} {nameof(MonsterKilled)} returned a null Task."); }
            catch (Exception ex) { GameEventOwners.Failed(owner, nameof(MonsterKilled), ex); GameEventOwners.LogIfSlow(owner, nameof(MonsterKilled), started); continue; }
            if (!task.IsCompletedSuccessfully)
                return RunMonsterKilledSlowAsync(subs, kill, i, owner, task, started);
            GameEventOwners.LogIfSlow(owner, nameof(MonsterKilled), started);
        }
        return Task.CompletedTask;
    }

    static async Task RunMonsterKilledSlowAsync((string Owner, Func<MonsterKill, Task> Run)[] subs, MonsterKill kill,
        int index, string firstOwner, Task firstTask, long started)
    {
        try { await firstTask; }
        catch (Exception ex) { GameEventOwners.Failed(firstOwner, nameof(MonsterKilled), ex); }
        finally { GameEventOwners.LogIfSlow(firstOwner, nameof(MonsterKilled), started); }
        for (int i = index + 1; i < subs.Length; i++)
        {
            var (owner, run) = subs[i];
            await GameEventOwners.Guard(owner, nameof(MonsterKilled), (run, kill),
                static s => s.run(s.kill));
        }
    }

    // A subscriber may look up the player's world only after awaiting a save or a packet.
    // Each async dispatch has its own guard, even for concurrent options from the same player.
    static readonly AsyncLocal<(Player Player, Func<bool> Current)?> NpcOptionContext = new();

    /// <summary>Validity of the option being handled in this async flow, if any.</summary>
    public static Func<bool>? NpcOptionGuard(Player player) =>
        NpcOptionContext.Value is { } context && context.Player == player ? context.Current : null;

    /// <summary>After closing its own dialogue, a handler can still open the associated window.
    /// Other subscribers remain subject to the original dispatch guard.</summary>
    public static void ContinueNpcOption(Player player, Func<bool> current)
    {
        if (NpcOptionGuard(player) is not null) NpcOptionContext.Value = (player, current);
    }

    static Func<bool> CaptureNpcOption(Player player)
    {
        uint speaker, revision;
        lock (player.Npcs) (speaker, revision) = (player.TalkingTo, player.NpcDialogueRevision);
        return () =>
        {
            lock (player.Npcs) return player.TalkingTo == speaker && player.NpcDialogueRevision == revision;
        };
    }

    /// <summary>True when a subscriber answered the option.</summary>
    public static Task<bool> AnyNpcOption(NpcOption option) => AnyNpcOption(option, null);

    public static async Task<bool> AnyNpcOption(NpcOption option, Func<bool>? still)
    {
        still ??= CaptureNpcOption(option.Player);
        NpcOptionContext.Value = (option.Player, still);
        foreach (var (owner, run) in NpcOption.Subscribers(option.Player))
        {
            if (!still()) break;
            bool taken = false;
            if (await GameEventOwners.Guard(owner, nameof(NpcOption), async () => taken = await run(option)) && taken) return true;
        }
        return false;
    }

    /// <summary>True when a subscriber owned and removed the buff.</summary>
    public static async Task<bool> RunBuffCancel(Player player, ushort buffInstance)
    {
        if (!BuffCancel.Any) return false;
        foreach (var (owner, run) in BuffCancel.Subscribers(player))
        {
            bool taken = false;
            if (await GameEventOwners.Guard(owner, nameof(BuffCancel), async () => taken = await run(player, buffInstance)) && taken) return true;
        }
        return false;
    }

    /// <summary>True when a subscriber took the message.</summary>
    public static async Task<bool> AnyPacket(Player player, ushort opcode, byte[] bytes)
    {
        if (!Packets.TryGetValue(opcode, out var packet)) return false;
        foreach (var (owner, run) in packet.Subscribers(player))
        {
            bool taken = false;
            if (await GameEventOwners.Guard(owner, $"Packet 0x{opcode:x4}", async () => taken = await run(player, bytes)) && taken) return true;
        }
        return false;
    }

    /// <summary>Every subscriber of this league sees the window's offers in turn.</summary>
    public static void RunGambles(GambleWindow window)
    {
        foreach (var (owner, run) in Gambles.Subscribers(window.Player))
            GameEventOwners.Guard(owner, nameof(Gambles), () => run(window));
    }

    /// <summary>The subscribers' changes to a kill's drops; null when none of this league's changes drops.</summary>
    public static DropRoll? RunDrops(Player player, MonsterInfo monster) => RunDrops(player, monster, null);

    public static DropRoll? RunDrops(Player player, MonsterInfo monster, int? monsterAffixCount) =>
        RunDrops(player, monster, monsterAffixCount, null);

    public static DropRoll? RunDrops(Player player, MonsterInfo monster, int? monsterAffixCount, DropContext? context)
    {
        var subs = Drops.SubscribersArray(player);
        if (subs.Length == 0) return null;
        var roll = new DropRoll(player, monster) { MonsterAffixCount = monsterAffixCount, Context = context };
        for (int i = 0; i < subs.Length; i++)
        {
            var (owner, run) = subs[i];
            try { run(roll); }
            catch (Exception ex) { GameEventOwners.Failed(owner, nameof(Drops), ex); }
        }
        return roll;
    }

    public static uint RunExperience(Player player, MonsterInfo monster, uint experience)
    {
        var subs = Experience.SubscribersArray(player);
        if (subs.Length == 0) return experience;
        var gain = new ExperienceGain(player, monster, experience);
        for (int i = 0; i < subs.Length; i++)
        {
            var (owner, run) = subs[i];
            try { run(gain); }
            catch (Exception ex) { GameEventOwners.Failed(owner, nameof(Experience), ex); }
        }
        return gain.Experience;
    }

    public static IReadOnlyDictionary<uint, int> RunStats(Player player)
    {
        var subs = Stats.SubscribersArray(player);
        if (subs.Length == 0) return ImmutableDictionary<uint, int>.Empty;
        var sheet = new StatSheet(player);
        for (int i = 0; i < subs.Length; i++)
        {
            var (owner, run) = subs[i];
            try { run(sheet); }
            catch (Exception ex) { GameEventOwners.Failed(owner, nameof(Stats), ex); }
        }
        return sheet.Added;
    }

    // ---- The game's own hand-overs ---------------------------------------------------------------------------------------

    // Optional gameplay shares the existing minion schedule and current connection writer.
    public static readonly GameEvent<Func<Player, double, Task>> CompanionTick = new();
    public static readonly GameEvent<Func<Player, string, bool>> GrantedSkillExecutable = new();
    public static readonly GameEvent<Action<Player>> TransientClosing = new();
    public static readonly GameEvent<Action<Player, bool>> PauseChanged = new();
    public static readonly GameEvent<Func<Player, string?, ushort, (int X, int Y), Func<bool>, bool?>> SkillCastAt = new();
    public static readonly GameEvent<Action<KillContext>> Kill = new();
    /// <summary>Optional league systems' skills and transient skill-bar bindings.</summary>
    public static readonly GameEvent<Func<Player, IReadOnlyList<GrantedSkill>>> GrantedSkills = new();
    public static readonly GameEvent<Action<Player, ushort[]>> SkillBarBuilding = new();
    /// <summary>Equipment granted by a league system that waives its requirements.</summary>
    public static readonly GameEvent<Func<Player, IReadOnlyCollection<uint>>> RequirementExemptions = new();
    public static readonly GameEvent<Action<Player, Dictionary<uint, int>>> FinalStatsBuilding = new();
    public static readonly GameEvent<Func<Player, int, int>> IncomingDamage = new();
    /// <summary>An admitted monster contact, including a blocked contact; avoided attacks do not raise it.</summary>
    public static readonly GameEvent<Action<Player, SpawnedMonster, MonsterAttack, bool>> HitReceived = new();
    /// <summary>False suppresses drops, ground publication and automatic gold collection.</summary>
    public static readonly GameEvent<Func<Player, bool>> LootAllowed = new();
    /// <summary>True when an optional system handled closing the native reward dialogue.</summary>
    public static readonly GameEvent<Func<Player, Task<bool>>> RewardClosing = new();

    /// <summary>Whether an encounter satisfies the given map reward requirement stat in this instance.
    /// The encounter that owns the stat answers from its own completion state.</summary>
    public static readonly GameEvent<Func<Player, uint, bool>> MapRewardRequirement = new();

    public static bool SatisfiesMapRewardRequirement(Player player, uint stat)
    {
        foreach (var (owner, query) in MapRewardRequirement.Subscribers(player))
        {
            bool complete = false;
            GameEventOwners.Guard(owner, nameof(MapRewardRequirement), () => { complete = query(player, stat); });
            if (complete) return true;
        }
        return false;
    }
    /// <summary>A quest reward choice the server built for this QuestRewardOffers row; a module completes its league's
    /// item parts. Return the item unchanged for no opinion; the first answer that changes it wins.</summary>
    public static readonly GameEvent<Func<Player, int, Item, ItemCatalog.BaseType, Item>> RewardItem = new();
    /// <summary>A league encounter may refuse unrelated travel while its gate is closed.</summary>
    public static readonly GameEvent<Func<Player, PendingTransfer, string?>> TravelRefusal = new();
    /// <summary>Optional meeting point for a party member's instance. The destination must still pass area access checks.</summary>
    public static readonly GameEvent<Func<Player, Player, PendingTransfer?>> PartyTravelDestination = new();
    /// <summary>The Auth transfer answer, after failed-transfer recovery and before a successful ticket is sent.</summary>
    public static readonly GameEvent<Func<Player, PendingTransfer, ControlResponse, Task>> TransferResolved = new();
    /// <summary>The player came back at a checkpoint or in town: a league encounter may restart its run.</summary>
    public static readonly GameEvent<Func<Player, Task>> Resurrected = new();

    public static IReadOnlyList<GrantedSkill> ExtraSkills(Player player) =>
        [.. GrantedSkills.For(player).SelectMany(run => run(player))];

    public static HashSet<uint> ExemptItems(Player player) =>
        [.. RequirementExemptions.For(player).SelectMany(run => run(player))];

    public static int AdjustIncomingDamage(Player player, int damage)
    {
        foreach (var run in IncomingDamage.For(player)) damage = run(player, damage);
        return damage;
    }

    public static bool AllowsLoot(Player player) => LootAllowed.For(player).All(run => run(player));

    /// <summary>Which cosmetics a player owns: the Microtransactions panel's records, the store's owned marks, what the
    /// Cosmetics tab and the hideout decorations can pick and what stays worn. Each subscriber gets the list so far and returns
    /// the records the player owns; it may add copies of a record (its hash under another id, from
    /// <see cref="ModCosmeticIds"/> up) so one cosmetic can be worn in two places. No subscriber: every cosmetic.</summary>
    public static readonly GameEvent<Func<Player, IReadOnlyList<InstanceMicrotransactions.Record>, IReadOnlyList<InstanceMicrotransactions.Record>>> OwnedCosmetics = new();

    /// <summary>Which personal hideouts (Hideouts rows) a player can pick at Helena and in the hideout list: each subscriber
    /// gets the rows so far and returns the ones the player owns. No subscriber: all of them.</summary>
    public static readonly GameEvent<Func<Player, IReadOnlyList<byte>, IReadOnlyList<byte>>> OwnedHideouts = new();

    /// <summary>The first record id a mod's cosmetic copies use (the shop's local grants start at 0x100000).</summary>
    public const uint ModCosmeticIds = 0x40000000;

    /// <summary>The cosmetics this player owns out of <paramref name="all"/> (<see cref="OwnedCosmetics"/>).</summary>
    public static IReadOnlyList<InstanceMicrotransactions.Record> CosmeticsOwnedBy(Player player, IReadOnlyList<InstanceMicrotransactions.Record> all)
    {
        var subscribers = OwnedCosmetics.Snapshot;
        if (subscribers.IsEmpty) return all;
        var league = Program.LeagueFor(player);
        var owned = all;
        for (int i = 0; i < subscribers.Length; i++)
        {
            var subscriber = subscribers[i];
            if (!subscriber.AppliesTo(league, player)) continue;
            var before = owned;
            try { owned = subscriber.Run(player, before); }
            catch (Exception ex) { owned = before; GameEventOwners.Failed(subscriber.Owner, nameof(OwnedCosmetics), ex); }
        }
        return owned;
    }

    /// <summary>The hideout rows this player owns out of <paramref name="all"/> (<see cref="OwnedHideouts"/>).</summary>
    public static byte[] HideoutsOwnedBy(Player player, byte[] all)
    {
        var subscribers = OwnedHideouts.Snapshot;
        if (subscribers.IsEmpty) return all;
        var league = Program.LeagueFor(player);
        IReadOnlyList<byte> owned = all;
        for (int i = 0; i < subscribers.Length; i++)
        {
            var subscriber = subscribers[i];
            if (!subscriber.AppliesTo(league, player)) continue;
            var before = owned;
            try { owned = subscriber.Run(player, before); }
            catch (Exception ex) { owned = before; GameEventOwners.Failed(subscriber.Owner, nameof(OwnedHideouts), ex); }
        }
        return owned as byte[] ?? [.. owned];
    }

    /// <summary>True from any subscriber: the cell belongs to a league encounter's own space (a sub-area built inside the
    /// area), where other league content (altars, encounters a kill rolls) is not placed.</summary>
    public static readonly GameEvent<Func<Player, (int X, int Y), bool>> LeagueContentBlockedAt = new();

    public static bool BlocksLeagueContentAt(Player player, (int X, int Y) at)
    {
        foreach (var (owner, run) in LeagueContentBlockedAt.Subscribers(player))
        {
            bool blocked = false;
            if (GameEventOwners.Guard(owner, nameof(LeagueContentBlockedAt), () => blocked = run(player, at)) && blocked) return true;
        }
        return false;
    }

    /// <summary>Whether this area instance currently contains the named content. Subscribers use their own key;
    /// the framework knows none of them (for example a module can report that an area rolled its encounter).</summary>
    public static readonly GameEvent<Func<Player, string, bool>> AreaContentPresent = new();

    public static bool AreaHasContent(Player player, string content)
    {
        foreach (var (owner, run) in AreaContentPresent.Subscribers(player))
        {
            bool present = false;
            if (GameEventOwners.Guard(owner, nameof(AreaContentPresent), () => present = run(player, content)) && present) return true;
        }
        return false;
    }

    public static async Task<bool> AnyRewardClosing(Player player)
    {
        foreach (var run in RewardClosing.For(player)) if (await run(player)) return true;
        return false;
    }

    public static Item ResolveRewardItem(Player player, int offer, Item item, ItemCatalog.BaseType type)
    {
        foreach (var (owner, run) in RewardItem.Subscribers(player))
        {
            Item answer = item;
            GameEventOwners.Guard(owner, nameof(RewardItem), () => answer = run(player, offer, item, type));
            if (answer != item) return answer;
        }
        return item;
    }

    public static async Task RunResurrected(Player player)
    {
        foreach (var run in Resurrected.For(player)) await run(player);
    }
    /// <summary>Talking to an NPC starts; true when a module has its own dialogue for it.</summary>
    public static readonly GameEvent<Func<Player, uint, SpawnedNpc, Task<bool>>> NpcTalk = new();
    /// <summary>The automatic quest conversation on a click or Continue. Null defers to the normal lookup,
    /// true starts a conversation, and false skips the lookup so the caller can handle shortcuts or show options.</summary>
    public static readonly GameEvent<Func<Player, uint, SpawnedNpc, Task<bool?>>> NpcQuestConversation = new();
    /// <summary>A connection's chat commands are made: a module adds to them.</summary>
    public static readonly GameEvent<Func<ChatCommands, Player, ChatCommands>> CommandsBuilding = new();
    /// <summary>The campaign driver's /state is made (Agents/docs/dev/campaign-automation.md): a module adds the fields of
    /// what it runs (the Pantheon's "pantheon").</summary>
    public static readonly GameEvent<Action<Player, System.Text.Json.Nodes.JsonObject>> StateBuilding = new();
    public static readonly GameEvent<Func<Player, Dictionary<uint, int>, Dictionary<uint, int>>> PlayerStatSources = new();
    /// <summary>Modifiers a player holds that count like an allocated passive's: a subscriber adds them while the
    /// equipment and passive stats are summed (the attributes and equipment checks do not read what it adds),
    /// so conditional ids are resolved and the conditions read from stats
    /// (Elusive) see them, which <see cref="PlayerStatSources"/> is too late for. The sum is cached: when a
    /// subscriber's answer changes, it bumps <see cref="SourceRevisionClock"/> and invalidates the player's stat
    /// sources.</summary>
    public static readonly GameEvent<Action<Player, Dictionary<uint, int>>> PlayerModifiers = new();
    /// <summary>Runs <see cref="PlayerModifiers"/> on the sum being built; a subscriber that throws is
    /// skipped.</summary>
    public static void AddPlayerModifiers(Player player, Dictionary<uint, int> modifiers)
    {
        var subscribers = PlayerModifiers.SubscribersArray(player);
        for (int i = 0; i < subscribers.Length; i++)
        {
            var (owner, run) = subscribers[i];
            try { run(player, modifiers); }
            catch (Exception ex) { GameEventOwners.Failed(owner, nameof(PlayerModifiers), ex); }
        }
    }
    /// <summary>The stat sources the player's pools (life, mana, energy shield) are about to be built from, with the final
    /// attributes: a module turns its own per-attribute stats into the ordinary pool stats they are, on the sources. Only the
    /// pools take the change.</summary>
    public static readonly GameEvent<Action<Player, Dictionary<uint, int>, (int Strength, int Dexterity, int Intelligence)>> PoolSources = new();
    /// <summary>Adjust the combined defence bonuses after equipment, auras and flasks, before building the player's pools.</summary>
    public static readonly GameEvent<Func<Player, CharacterStats.Bonus, CharacterStats.Bonus>> PoolBonuses = new();
    /// <summary>The player's stats once the final attributes and the pools are in them, before the offence rows: a module derives
    /// its own stats on the map, from the map alone (a stat rule's view: the rule runs again when what was read changes).</summary>
    public static readonly GameEvent<Action<Player, StatMap>> DerivedStats = new();
    /// <summary>An attack's hit by damage type, after conversion and the increases and before the roll, with the stats it was
    /// built from: a module returns it changed. A hit is built without a connection, so this runs for every player's attacks:
    /// a subscriber acts only on a stat of its own.</summary>
    public static readonly GameEvent<Func<DamagePacket, Func<uint, int>, DamagePacket>> AttackHit = new();
    /// <summary>A spell's hit by damage type, after conversion and the increases and before the roll, with the stats and the
    /// skill types it was built from: a module returns it changed. Like <see cref="AttackHit"/>, it runs for every player's
    /// spells, so a subscriber acts only on a stat of its own.</summary>
    public static readonly GameEvent<Func<DamagePacket, Func<uint, int>, IReadOnlySet<int>, DamagePacket>> SpellHit = new();
    /// <summary>More cast speed for this cast in percent, from the stats the cast reads; 0 for none. Each answer multiplies.</summary>
    public static readonly GameEvent<Func<Player, Func<uint, int>, int>> CastSpeedMore = new();
    /// <summary>A module's own final percent on the radius within which Beyond portals merge, from the stats the area
    /// reads; the answers add to the Endless Tide keystone's.</summary>
    public static readonly GameEvent<Func<Player, Func<uint, int>, int>> BeyondMergeRadiusFinal = new();
    /// <summary>A module's own additional Rogue Exiles for the area, from the stats the area reads and with the
    /// encounter's own draws (the same instance gets the same exiles); the answers add.</summary>
    public static readonly GameEvent<Func<Player, Func<uint, int>, Random, int>> AdditionalRogueExiles = new();
    public static readonly GameEvent<Func<Player, IReadOnlyDictionary<uint, int>, SpawnedMonster, DamagePacket, DamagePacket>> OutgoingDamage = new();
    /// <summary>A click on an object; true when it was this module's.</summary>
    public static readonly GameEvent<Func<Player, InstanceTransfer.UseSkillOnObject, double, Task<bool>>> ObjectUse = new();
    /// <summary>A click on an item on the ground; true when it was this module's.</summary>
    public static readonly GameEvent<Func<Player, uint, WorldItemObject, InstanceTransfer.UseSkillOnObject, double, Task<bool>>> GroundItemUse = new();
    /// <summary>An NPC option was picked, before its action; false stops it.</summary>
    public static readonly GameEvent<Func<Player, NpcCatalog.Talk, Task<bool>>> NpcOptionPicked = new();
    /// <summary>Finish the consequences of an option's league flag changes even if the dialogue was replaced.
    /// Presentation and travel still belong to the active conversation.</summary>
    public static readonly GameEvent<Func<Player, NpcCatalog.Talk, Task>> NpcLeagueFlagsApplied = new();
    public static readonly GameEvent<Func<Player, SpawnedMonster, bool>> LethalTrinket = new();

    public static bool ConsumeLethalTrinket(Player player, SpawnedMonster monster)
    {
        var subscribers = LethalTrinket.Snapshot;
        if (subscribers.IsEmpty) return false;
        var league = Program.LeagueFor(player);
        for (int i = 0; i < subscribers.Length; i++)
        {
            var subscriber = subscribers[i];
            if (!subscriber.AppliesTo(league, player)) continue;
            try { if (subscriber.Run(player, monster)) return true; }
            catch (Exception ex) { GameEventOwners.Failed(subscriber.Owner, nameof(LethalTrinket), ex); }
        }
        return false;
    }

    /// <summary>Whether an NPC opts into NPCTalk league quest flag filtering, automatic conversation matching, and
    /// league-flag updates (<c>__col15/__col16/__col17/__col18</c>); false leaves other NPCs untouched.</summary>
    public static readonly GameEvent<Func<Player, NpcCatalog.Npc, bool>> NpcUsesLeagueFlags = new();
    /// <summary>The content data (<see cref="Item.ContentData"/>) a new item of this base starts with, for a base that is
    /// nothing without it; null when the base is not this subscriber's. <see cref="ItemCatalog.Create"/> has no
    /// connection, so every subscriber is asked and the first answer is used.</summary>
    public static readonly GameEvent<Func<ItemCatalog.BaseType, Random, IReadOnlyDictionary<string, string>?>> NewItemContent = new();
    /// <summary>A new item of a base whose typed component the client cannot read empty (a Heist Blueprint's wings),
    /// completed with that data; null when the base is not this subscriber's. Asked by <see cref="ItemCatalog.Create"/>
    /// like <see cref="NewItemContent"/>; the first answer is used.</summary>
    public static readonly GameEvent<Func<ItemCatalog.BaseType, Item, Random, Item?>> NewItemCompleted = new();
    /// <summary>A read of client messages was handled.</summary>
    public static readonly GameEvent<Func<Player, IReadOnlyList<ushort>, Task>> MessagesHandled = new();
    /// <summary>C→S 0x31: the player clicked the level-up "+" of the gem in that socket. Runs after the server handled the
    /// click, whether or not the gem levelled.</summary>
    public static readonly GameEvent<Func<Player, InstanceItems.SocketGem, Task>> GemLevelUpClicked = new();
    public static readonly GameEvent<Func<Player, InstanceItems.PickUpItem, Task<bool>>> InventoryPick = new();
    public static readonly GameEvent<Func<Player, InstanceItems.PlaceItem, Task<bool>>> InventoryPlace = new();
    /// <summary>C→S 0x00e1 with tab 0xffff: stores an inventory item directly into the league locker matching the affinity
    /// byte (22..28). The first subscriber returning a non-null result owns that affinity.</summary>
    public static readonly GameEvent<Func<Player, byte, uint, Task<LockerAffinityResult?>>> LockerAffinityStore = new();
    /// <summary>Additional Atlas Passive Points spent in mod-provided Atlas trees (such as Atlas Tree Expansion) for
    /// <c>(player, preset)</c>. Deducted from the player's shared Atlas Passive Point pool.</summary>
    public static readonly GameEvent<Func<Player, int, int>> AtlasExtraPointsSpent = new();
    /// <summary>Fired whenever the player's Atlas passive tree preset, points, or allocations change.</summary>
    public static readonly GameEvent<Action<Player, int>> AtlasPresetChanged = new();
    /// <summary>A held item clicked onto an item in an inventory (C→S 0x4a); true when handled.</summary>
    public static readonly GameEvent<Func<Player, InstanceItems.ItemAction, Task<bool>>> InventoryItemAction = new();
    /// <summary>Fired after an inventory row's items changed (pickup, place, swap, or quick-move).</summary>
    public static readonly GameEvent<Func<Player, byte, Task>> InventoryChanged = new();
    /// <summary>Fired after the player's rebuilt stats have been published (passive, equipment, or mod change).</summary>
    public static readonly GameEvent<Func<Player, Task>> PlayerStatsChanged = new();
    /// <summary>Allows modules or mods to adjust whether and at what level an optional area encounter spawns.</summary>
    public static readonly GameEvent<Action<EncounterSpawnRequest>> EncounterSpawn = new();
    /// <summary>A capturable Bestiary beast is about to be credited to a player's Menagerie. Subscribers may
    /// inspect the capture and set <see cref="BestiaryCaptureContext.SuppressMenagerie"/> to keep it out of the
    /// Menagerie store and suppress its client notices (including the Menagerie-full message).</summary>
    public static readonly GameEvent<Action<BestiaryCaptureContext>> BestiaryCapture = new();
    /// <summary>True when a league or mod disables Menagerie travel (World panel pin <c>0x017b</c>,
    /// <c>/menagerie</c>, Einhar's <c>OpenMenageriePortal</c> dialogue option, and party travel <c>0x0092</c>) and
    /// allows Einhar's intro missions (<c>bestiary1</c> and <c>bestiary2</c>) to complete in-map without visiting
    /// the Menagerie or crafting at the Blood Altar. Does not restrict <c>BestiaryItemise</c> orb restoration or
    /// hideout <c>0x0221</c> itemisation.</summary>
    public static readonly GameEvent<Func<Player, bool>> MenagerieDisabled = new();
    /// <summary>Allows modules or mods to adjust companion follower eligibility and global unique-slot rules.</summary>
    public static readonly GameEvent<Action<CompanionRuleCheck>> CompanionRules = new();
    /// <summary>Allows modules or mods to inspect, waive unique checks for, or refuse a companion item equip.</summary>
    public static readonly GameEvent<Action<CompanionEquipCheck>> CompanionEquip = new();
    /// <summary>Allows modules or mods to contribute derived stats (e.g. conditional gear effects) to a companion's
    /// stats.</summary>
    public static readonly GameEvent<
        Func<CompanionStatContext, Dictionary<uint, int>, Dictionary<uint, int>>> CompanionStatSources = new();
    /// <summary>Allows modules or mods to sync derived visual/status buffs onto a live companion entity.</summary>
    public static readonly GameEvent<Action<CompanionBuffSync>> CompanionBuffEffects = new();
    /// <summary>Inspects the active mercenary encounter in <c>player</c>'s current instance (implemented by the Mercenary module).</summary>
    public static readonly GameEvent<Func<Player, MercenaryEncounterInfo?>> MercenaryEncounterInspect = new();
    /// <summary>Requests a mercenary encounter duel choice (e.g. Hire or Custom such as Exile) with an authoritative typed result.</summary>
    public static readonly GameEvent<Func<MercenaryEncounterRequest, Task<MercenaryEncounterActionResult?>>> MercenaryEncounterAction = new();
    /// <summary>Fired when a mercenary encounter is placed in an instance.</summary>
    public static readonly GameEvent<Func<Player, MercenaryEncounterInfo, Task>> MercenaryEncounterSpawned = new();
    /// <summary>Fired when a mercenary encounter duel resolves (victory or defeat/forfeit).</summary>
    public static readonly GameEvent<Func<MercenaryDuelOutcome, Task>> MercenaryDuelResolved = new();
    /// <summary>Reads the character's persisted exiled mercenary attribute pairs (implemented by the Mercenary module).</summary>
    public static readonly GameEvent<Func<Player, IReadOnlyList<MercenaryExiledAttribute>?>> MercenaryExiledAttributesRead = new();
    /// <summary>Replaces the character's persisted exiled mercenary attribute pairs and syncs <c>0xa2</c> to the client.</summary>
    public static readonly GameEvent<Func<Player, IReadOnlyList<MercenaryExiledAttribute>, Task<bool>>> MercenaryExiledAttributesWrite = new();
    /// <summary>How one of the player's inventories is registered with the client on entering an area (S→C 0xc0): the
    /// Inventories row's own slot, or another kind or flags for it. The client's panels bind to the first registration
    /// of a row, so this is where a row's kind is chosen. The first answer wins; null for no opinion. The size the
    /// server places items by stays the row's own.</summary>
    public static readonly GameEvent<Func<Player, InstanceInventories.Slot, InstanceInventories.Slot?>> InventorySlot = new();
    public static readonly GameEvent<Func<Player, byte, IReadOnlyList<InventoryItem>?>> InventoryItems = new();
    /// <summary>Why the held item may not go into this inventory row (C→S 0x2a, 0x4a), for the log; null for no
    /// objection. The first objection wins.</summary>
    public static readonly GameEvent<Func<Player, byte, Item, string?>> InventoryRefusal = new();
    /// <summary>Why a placement (possibly swapping out an existing item) may not go into this inventory row (C→S 0x2a,
    /// 0x4a), for the log; null for no objection. The first objection wins.</summary>
    public static readonly GameEvent<Func<InventoryPlacement, string?>> InventoryPlacementRefusal = new();
    public static readonly GameEvent<Func<Player, Task>> NpcDialogueClosing = new();
    /// <summary>A gem skill's cast: its effect id, skill id, where from, the action; true when the module took it, null for not its skill.</summary>
    public static readonly GameEvent<Func<Player, string?, ushort, (int X, int Y), Func<bool>, bool?>> SkillCast = new();
    /// <summary>A currency used; true when it was this module's.</summary>
    public static readonly GameEvent<Func<Player, byte, InventoryItem, ItemCatalog.BaseType, Task<bool>>> ItemUse = new();
    /// <summary>How many of an item type one cell of the player's inventory or a normal grid stash tab holds: the item
    /// type's HASH32 and the limit so far (<see cref="ItemCatalog.BaseType.MaxStack"/>). A subscriber returns the limit it
    /// wants, at most 65,535 (the item's stack size is a u16 on the wire). Only stackable types with a Stack component
    /// use it; non-stackable items, socketed items, full-stack conversion sizes, special stash tabs/lockers, card sets and
    /// generated reward piles keep catalogue values. Subscribers run before container locks are taken (they may read
    /// another store) and every subscriber runs, whatever its leagues; keep it cheap. Stacks above a lowered limit stay as
    /// they are until split or moved.</summary>
    public static readonly GameEvent<Func<uint, ushort, ushort>> ItemStackLimit = new();
    /// <summary>How many of an item type one cell of a slotted stash tab holds (the currency, essence, fragment, delve,
    /// blight, delirium, ultimatum… tabs): the StashType row, the item type's HASH32 and the limit so far
    /// (CurrencyItems.CurrencyTab_StackSize, else <see cref="StashRules.SlotStack"/>). A subscriber returns the limit it
    /// wants, at most 65,535 (the item's stack size is a u16 on the wire). A stash belongs to an account, not a
    /// connection: every subscriber runs, whatever its leagues. Stacks saved above a lowered limit stay as they are.
    /// It may run while the stash is locked, so a subscriber only computes the limit.</summary>
    public static readonly GameEvent<Func<byte, uint, ushort, ushort>> StashStackLimit = new();
    /// <summary>Per-tab stack limit override for a grid stash tab (normal, premium, trade, quad): the stash, the tab
    /// index, the item and the limit so far. A subscriber returns the limit it wants, at most 65,535. A stash belongs
    /// to an account, not a connection: every subscriber runs, whatever its leagues. Stacks saved above a lowered limit
    /// stay as they are until split or moved. A subscriber only computes the limit without locking the stash.</summary>
    public static readonly GameEvent<Func<AccountStash, int, Item, ushort, ushort>> StashTabStackLimit = new();
    /// <summary>A stash tab type's grid: the StashType row and its size so far (<see cref="AccountStash.Types"/>). The
    /// client is sent the grid with the tab (S→C 0xc0), and an item outside it is moved to a normal tab when the stash
    /// loads. Only for tabs without a slot per item type (the Flask and Gem tabs): a slotted tab's slots are cells of its
    /// grid. Every subscriber runs, whatever its leagues; a change applies from the next time a tab's grid is read.
    /// It may run while the stash is locked, so a subscriber only computes the grid.</summary>
    public static readonly GameEvent<Func<byte, (byte Width, byte Height), (byte Width, byte Height)>> StashTabGrid = new();
    /// <summary>Tabs a Ctrl + click deposit tries first for an item, before the tab the client chose: the affinity tab it
    /// named (C→S 0xe1) or the tab shown (0xe0). The player, the stash it goes into and the item; a subscriber returns the
    /// tabs, each with the StashTabAffinityId row it matched (the client is told it in S→C 0xd5), or null for none. The
    /// tabs of every subscriber are tried in turn; one without room is passed over, and the client's choice comes last.</summary>
    public static readonly GameEvent<Func<Player, AccountStash, Item, IReadOnlyList<(int Tab, byte Affinity)>?>> StashDepositTabs = new();
    /// <summary>A warcry with open_nearby_chests_on_warcry went off: a module opens its chests within the radius (cells).</summary>
    public static readonly GameEvent<Func<Player, (int X, int Y), int, Task>> ChestsOpened = new();
    /// <summary>A player's skill hit or projectile landed at a point: the breakables (barrels, pots, urns) within the
    /// radius (cells) break, as a chest-opening warcry breaks them. Chests themselves are not opened by a hit.</summary>
    public static readonly GameEvent<Func<Player, (int X, int Y), int, Task>> BreakablesHit = new();
    /// <summary>Extra town NPC placements contributed by a league's active modules for the player's current town.</summary>
    public static readonly GameEvent<Func<Player, IReadOnlyList<NpcCatalog.Placement>>> ExtraTownNpcs = new();
    /// <summary>An area transfer failed or was abandoned and the player resumed in their current area.</summary>
    public static readonly GameEvent<Func<Player, Task>> TransferFailed = new();
    /// <summary>Allows a module to override the destination transfer for a player's resurrection (for example back to an
    /// instance-owned hub); the first non-null transfer wins.</summary>
    public static readonly GameEvent<Func<Player, bool, PendingTransfer?>> ResurrectDestination = new();
    /// <summary>Returns true when a module forbids opening a town portal (Portal Scroll / Portal skill) in the player's current area.</summary>
    public static readonly GameEvent<Func<Player, bool>> PortalBlocked = new();
    /// <summary>Returns true when a module forbids "Resurrect at Checkpoint" in the player's current area (shows Town-only).</summary>
    public static readonly GameEvent<Func<Player, bool>> CheckpointResurrectBlocked = new();
    /// <summary>A named container has opened and advanced its instance state.</summary>
    public static readonly GameEvent<Func<Player, string, Task>> ContainerOpened = new();
    /// <summary>The map's own objective is done in this player's instance where no boss kill marks it (a map whose rooms
    /// must be cleared): the string says what was done.</summary>
    public static readonly GameEvent<Func<Player, string, Task>> MapObjectiveCompleted = new();
    /// <summary>A party line ("%…"), cleaned: the party is a module's to know, the text is the Chat module's; true when
    /// the module delivered it to the party.</summary>
    public static readonly GameEvent<Func<Player, string, IReadOnlyList<ChatLineItem>?, Task<bool>>> PartyChat = new();
    /// <summary>A guild line ("&amp;…"), cleaned: true when a subscriber delivered it to the sender's guild.</summary>
    public static readonly GameEvent<Func<Player, string, IReadOnlyList<ChatLineItem>?, Task<bool>>> GuildChat = new();
    /// <summary>Shared guild storage key for the player's guild, or null when the player is not in a guild.</summary>
    public static readonly GameEvent<Func<Player, string?>> GuildStorageKey = new();
    /// <summary>Online peers in the player's guild (excluding the player or including them as decided by the provider).</summary>
    public static readonly GameEvent<Func<Player, IReadOnlyList<Player>>> GuildPeers = new();
    /// <summary>The player's party members (the Social module's roster), for a caller that must not know the module.</summary>
    public static readonly GameEvent<Func<Player, IReadOnlyList<Player>>> PartyMembers = new();
    /// <summary>Read-only, allocation-free party membership lookup owned by the roster provider.</summary>
    public interface IPartyRosterSnapshot
    {
        uint PartyOf(Player player);
    }

    /// <summary>An atomic read-only party membership lookup from the roster provider, or null without one.</summary>
    public static readonly GameEvent<Func<Player, IPartyRosterSnapshot>> PartySnapshot = new();
    /// <summary>The player selected a guild hideout template row via C→S 0x254 (bit 15 set); true when handled.</summary>
    public static readonly GameEvent<Func<Player, int, Task<bool>>> GuildHideoutSelected = new();
    /// <summary>The Hideouts.dat HASH16 of the player's guild hideout, or null when none is selected.</summary>
    public static readonly GameEvent<Func<Player, ushort?>> GuildHideoutHash = new();
    /// <summary>The player's guild tag (for chat display), or null when none.</summary>
    public static readonly GameEvent<Func<Player, string?>> GuildTagQuery = new();
    /// <summary>Whether the player is permitted to manage shared guild stash tabs (Officer/Leader, or solo fallback).</summary>
    public static readonly GameEvent<Func<Player, bool>> GuildCanManageStash = new();
    /// <summary>A party invitation requested by target character or account name (such as <c>/invite</c>); true when a
    /// subscriber handled the request.</summary>
    public static readonly GameEvent<Func<Player, string, Task<bool>>> PartyInvite = new();
    /// <summary>Whether the viewer is ignoring messages or requests from the named sender (account or character name).</summary>
    public static readonly GameEvent<Func<Player, string, bool>> PlayerIgnored = new();
    /// <summary>Whether the first player (visitor) is permitted to enter the second player's (owner's) hideout.</summary>
    public static readonly GameEvent<Func<Player, Player, bool>> HideoutVisitAllowed = new();
    /// <summary>A player's current chat availability (away / do-not-disturb flags and autoreply text); the first non-null
    /// answer wins.</summary>
    public static readonly GameEvent<Func<Player, ChatAvailability?>> ChatAvailabilityQuery = new();
    /// <summary>The player performed chat activity (such as sending a chat line); subscribers may clear away state.</summary>
    public static readonly GameEvent<Func<Player, Task>> ChatActivity = new();
    /// <summary>A currency orb is about to craft a target item: return a replacement crafted item to override the default roll,
    /// or null to leave the default crafting roll unchanged.</summary>
    public static readonly GameEvent<Func<Player, Item, uint, Random, Task<Item?>>> CurrencyCrafting = new();
    /// <summary>A replacement craft that also costs one item from a carried stack. The optional instance key
    /// limits its use to once per instance. Send notifications only after the inventory transaction commits.</summary>
    public sealed record PaidCurrencyCraft(Item Result, byte Row, InventoryItem Cost, string? InstanceKey, Func<Task> AfterCommit);
    public static readonly GameEvent<Func<Player, Item, uint, Random, PaidCurrencyCraft?>> CurrencyCraftingWithCost = new();
    /// <summary>Finds a module's item currency effect. The returned calculation must be free of side effects so preview and use agree.</summary>
    public static readonly GameEvent<Func<Player, ItemCatalog.BaseType, Func<Item, Random, Item?>?>> ItemCurrencyEffect = new();
    /// <summary>Whether an item is accepted by the Volatile Vaal Orb (the item crafter catalog's "volatile" flag): a
    /// module decides the rule; the first subscriber answers, and null means no subscriber has an answer.</summary>
    public static readonly GameEvent<Func<ItemCatalog, Item, bool>> ItemVolatileCorruptionAccepted = new();
    /// <summary>The methods of a module that can enchant an item, for the item crafter's catalog; every subscriber's are listed.</summary>
    public static readonly GameEvent<Func<ItemCatalog, Item, IEnumerable<ItemEnchanting>>> ItemEnchantingQuery = new();
    /// <summary>A currency item applied to (or previewed via Hinekora's Lock on) a target item, carrying the full
    /// currency <see cref="Item"/> (for <see cref="Item.GemExperience"/> / <see cref="Item.ContentData"/>). Runs before
    /// vanilla corrupted-target gates so mods can handle custom currencies on corrupted items; stops once a subscriber
    /// sets <see cref="CurrencyUseContext.Result"/> or <see cref="CurrencyUseContext.Refusal"/>.</summary>
    public static readonly GameEvent<Func<CurrencyUseContext, Task>> CurrencyUse = new();
    /// <summary>A currency item applied to (or previewed via Hinekora's Lock on) a mirrored target item. Separate from
    /// <see cref="CurrencyUse"/> so subscribers that assume modifiable items never run on mirrored gear; stops once a
    /// subscriber sets <see cref="CurrencyUseContext.Result"/> or <see cref="CurrencyUseContext.Refusal"/>.</summary>
    public static readonly GameEvent<Func<CurrencyUseContext, Task>> MirroredCurrencyUse = new();
    /// <summary>Mod overrides for equipment hand slot rules (two-handed off-hand or relaxing hand conflicts).</summary>
    public static readonly GameEvent<Func<EquipmentHandRules, EquipmentHandRules>> EquipmentHandRules = new();
    /// <summary>A currency craft transformed a target item (normal crafting, Hinekora's Lock foresight preview, or
    /// bench rolls such as Ancient Orb / Vaal corruption). Runs after the result is built so mods can carry,
    /// revalidate, or strip their own <see cref="Item.ContentData"/> keys across base, unique, or rarity changes.</summary>
    public static readonly GameEvent<Action<CurrencyCraftedContext>> CurrencyCrafted = new();
    /// <summary>Why this currency (its type HASH32) may not be used on the target item, for the log; null for no
    /// objection. The first objection wins, before anything is spent.</summary>
    public static readonly GameEvent<Func<Player, Item, uint, string?>> CurrencyRefusal = new();
    /// <summary>An additional source for a currency item used on a strongbox, an essence monolith or a Vaal side-area
    /// entrance: asked only when the carried inventories and the usable open stash have no matching stack, while the
    /// target serializes its state. Ventor's Strongbox is excluded because its validation and payment run inside a save
    /// transaction. The first valid non-null answer supplies the exact stack the unchanged target handler rolls, applies
    /// and debits through <see cref="WorldObjectCurrencySource.Consume"/>. The callback runs after the target's change
    /// is validated, outside persistence locks on the supported paths; it must spend one unit atomically and return the
    /// action that publishes the debit, or null when the stack has gone. Lookup, Consume and the returned action are
    /// guarded under the winning subscriber's owner; an exception is logged. The handlers keep all of their own rules,
    /// rolls and refusals.</summary>
    public static readonly GameEvent<Func<WorldObjectCurrencySourceContext, WorldObjectCurrencySource?>> WorldObjectCurrencySources = new();
    /// <summary>Opening an owned Mystery Box record (C→S 0x0206, record id). Return <c>true</c> to claim handling
    /// before the local offline-shop mystery box handler runs.</summary>
    public static readonly GameEvent<Func<Player, uint, Task<bool>>> OpenMysteryBox = new();
    /// <summary>Display label for standalone non-Atlas Map Device activation when the player has a matching invitation,
    /// boss key, Reliquary Key, or fragment set ready in Map Device slots; returns null when unavailable.</summary>
    public static readonly GameEvent<Func<Player, string?>> MapDeviceOpenableLabel = new();
    /// <summary>The area a map item opens in place of the selected Atlas node, or null for the node. The Map Device
    /// checks the map's fragments, Divine Vessel and level against it.</summary>
    public static readonly GameEvent<Func<Player, Item, MapDevice.MapArea?>> MapItemArea = new();
    /// <summary>Activates standalone non-Atlas Map Device slots (or an item by exact name).</summary>
    public static readonly GameEvent<Func<Player, string[], Task>> ActivateMapDevice = new();
    /// <summary>Offers rolled for a Grand Heist Blueprint Curio Display Case before persisting the curio item.</summary>
    public static readonly GameEvent<Action<HeistCurioRollContext>> HeistCurioRoll = new();
    /// <summary>Whether an inventory row keeps the items the server put there (a window's server-filled slot): true
    /// refuses the transfers out of it that are not a pick, which the row's own pick hook cannot see (Ctrl+click into
    /// the stash, a vendor sell offer, a trade offer). What may go into a row is <see cref="InventoryRefusal"/>.</summary>
    public static readonly GameEvent<Func<Player, byte, bool>> RowHoldsItems = new();
    /// <summary>The quest flags a currency item's use on an item sets (a once-per-character use), by the currency as it
    /// was (C→S 0x71 / 0x72): saved in the use's own transaction with the spent currency and the changed item, and sent
    /// after them. Not asked for a Mirror of Kalandra (its copy goes to the cursor) or a currency that destroys its
    /// target.</summary>
    public static readonly GameEvent<Func<Player, Item, IEnumerable<string>?>> CurrencyQuestFlags = new();
    /// <summary>Optional <c>Mods</c>-component wire extension for an item (flag-only bits, bit-6 bytes before
    /// <c>RelicStyle</c>, and bit-7 bytes between <c>MagicProperties</c> and <c>MemoryStrands</c>). Filtered by the
    /// active league (<see cref="GameArea.Current"/> / <see cref="Program.ViewOf"/> / <see cref="Program.ActingPlayer"/>;
    /// league-only subscribers are skipped when no league context is active); subscribers should still check their own
    /// <see cref="Item.ContentData"/> key for fast early-out.</summary>
    public static readonly GameEvent<Func<Item, ItemModsWireExtension>> ItemModsWire = new();
    /// <summary>Extra modifiers derived for an item (sent in <c>MagicProperties</c> and included in item stats,
    /// requirements, modifier scaling and item-granted skills/supports without mutating <see cref="Item.Mods"/> or
    /// persisting derived rows). Filtered by the active league (<see cref="GameArea.Current"/> / <see cref="Program.ViewOf"/>
    /// / <see cref="Program.ActingPlayer"/>; league-only subscribers are skipped when no league context is active);
    /// subscribers should still check their own <see cref="Item.ContentData"/> key and return a cached list when possible.</summary>
    public static readonly GameEvent<Func<Item, IReadOnlyList<ItemMod>?>> ItemExtraMods = new();
    /// <summary>Additional passive skill graph ids granted to a player from their active items or mod state,
    /// deduplicated against allocated passives and applied with their stats, attributes (including equipment
    /// qualification) and self-buffs during equipment stat resolution.</summary>
    public static readonly GameEvent<Action<Player, IReadOnlyList<Item>, ISet<ushort>>> GrantedPassives = new();
    /// <summary>Adjust the death experience penalty percentage (0..100) before XP is deducted.</summary>
    public static readonly GameEvent<Func<Player, decimal, Task<decimal>>> DeathPenaltyPct = new();
    /// <summary>Fired after player death presentation has been sent.</summary>
    public static readonly GameEvent<Func<Player, uint, Task>> PlayerDied = new();
    /// <summary>Fired after a character level-up has been published.</summary>
    public static readonly GameEvent<Func<Player, int, Task>> PlayerLevelUp = new();
    /// <summary>Request opening a town portal at (x, y) on behalf of a player (e.g., on-death or item effects); true when handled.</summary>
    public static readonly GameEvent<Func<Player, int, int, string, Task<bool>>> PortalRequested = new();
    /// <summary>An NPCTalk script dispatched a ruleset event (<c>DispatchRulesetEvent(...)</c>) or scripted world action:
    /// (player, npcObjectId, npc, talk, eventName). True when handled by this subscriber.</summary>
    public static readonly GameEvent<Func<Player, uint, SpawnedNpc, NpcCatalog.Talk, string, Task<bool>>> RulesetEvent = new();
    /// <summary>The player interacted with a Map Device (hideout or Karui Shores) right before the Map Device window opens.</summary>
    public static readonly GameEvent<Func<Player, Task>> MapDeviceOpened = new();
    /// <summary>Fired per peer when an Atlas map objective completes (boss kill or bossless map completion).</summary>
    public static readonly GameEvent<Func<Player, Task>> MapCompleted = new();

    /// <summary>An NPCTalk row's end script ran (e.g. a custom script verb or screen action); return true when handled.</summary>
    public static readonly GameEvent<Func<Player, uint, SpawnedNpc, NpcCatalog.Talk, Task<bool>>> NpcTalkScript = new();
    /// <summary>Fired under the combat lock when a player hit lands on a living monster: (player, targetId, monster, now).</summary>
    public static readonly GameEvent<Action<Player, uint, SpawnedMonster, double>> PlayerHitMonster = new();
    /// <summary>Fired under the combat lock when a monster hit lands on a player: (player, attackerId, attacker, now).</summary>
    public static readonly GameEvent<Action<Player, uint, SpawnedMonster, double>> MonsterHitPlayer = new();
    /// <summary>A survivable hit took the player's energy shield from a positive value to zero: (player, now).
    /// Runs under the combat lock once the hit's resource costs have been calculated.</summary>
    public static readonly GameEvent<Action<Player, double>> PlayerHitEnergyShieldDepleted = new();
    /// <summary>Fired under the combat lock after a monster hit is applied to a player, with its damage per type: what landed
    /// (after conversion, before avoidance and mitigation), what was taken after mitigation, and the final total.</summary>
    public static readonly GameEvent<Action<MonsterHitTaken>> MonsterHitTaken = new();
    /// <summary>Fired under the combat lock after a hit that is not a monster's own is applied to a player: reflected
    /// and thorns damage, a released impale, or self-damage. A player already dead does not raise it.</summary>
    public static readonly GameEvent<Action<SelfHitTaken>> SelfHitTaken = new();
    /// <summary>Damage over time a player takes (ailments, degens, grounds), by type, after resistances and damage taken
    /// modifiers and before energy shield and life: (player, type, amount, now). Under the combat lock. Legacy ground
    /// sources that only supply an aggregate amount can report their physical share but cannot identify the other types.</summary>
    public static readonly GameEvent<Action<Player, GameServer.Core.World.DamageType, int, double>> PlayerDamageOverTime = new();
    /// <summary>Fired under the combat lock after a hit is applied to a monster, with post-mitigation total, actual
    /// life/energy shield lost, per-type split when available, and critical/proxy/kill/reflect flags.</summary>
    public static readonly GameEvent<Action<MonsterHitDealt>> MonsterHitDealt = new();
    /// <summary>Fired under the combat lock after a typed damage-over-time tick is applied to a monster, with the
    /// mitigated amount and actual life/energy shield lost.</summary>
    public static readonly GameEvent<Action<MonsterDamageOverTime>> MonsterDamageOverTime = new();

    public static void RunPlayerDamageOverTime(Player player, GameServer.Core.World.DamageType type, int amount, double now)
    {
        var snapshot = PlayerDamageOverTime.Snapshot;
        if (snapshot.IsEmpty || amount <= 0) return;
        var league = Program.LeagueFor(player);
        foreach (var subscriber in snapshot)
        {
            if (!subscriber.AppliesTo(league, player)) continue;
            try { subscriber.Run(player, type, amount, now); }
            catch (Exception ex) { GameEventOwners.Failed(subscriber.Owner, nameof(PlayerDamageOverTime), ex); }
        }
    }

    public static void RunMonsterHitDealt(in MonsterHitDealt hit)
    {
        var snapshot = MonsterHitDealt.Snapshot;
        if (snapshot.IsEmpty || (hit.Damage <= 0 && hit.LifeLost <= 0 && hit.ShieldLost <= 0)) return;
        var league = Program.LeagueFor(hit.Player);
        for (int i = 0; i < snapshot.Length; i++)
        {
            var subscriber = snapshot[i];
            if (!subscriber.AppliesTo(league, hit.Player)) continue;
            try { subscriber.Run(hit); }
            catch (Exception ex) { GameEventOwners.Failed(subscriber.Owner, nameof(MonsterHitDealt), ex); }
        }
    }

    public static void RunMonsterDamageOverTime(in MonsterDamageOverTime tick)
    {
        var snapshot = MonsterDamageOverTime.Snapshot;
        if (snapshot.IsEmpty || (tick.Damage <= 0 && tick.LifeLost <= 0 && tick.ShieldLost <= 0)) return;
        var league = Program.LeagueFor(tick.Player);
        for (int i = 0; i < snapshot.Length; i++)
        {
            var subscriber = snapshot[i];
            if (!subscriber.AppliesTo(league, tick.Player)) continue;
            try { subscriber.Run(tick); }
            catch (Exception ex) { GameEventOwners.Failed(subscriber.Owner, nameof(MonsterDamageOverTime), ex); }
        }
    }

    public static void RunPlayerHitMonster(Player player, uint targetId, SpawnedMonster monster, double now)
    {
        var snapshot = PlayerHitMonster.Snapshot;
        if (snapshot.IsEmpty) return;
        var league = Program.LeagueFor(player);
        for (int i = 0; i < snapshot.Length; i++)
            if (snapshot[i].AppliesTo(league, player)) snapshot[i].Run(player, targetId, monster, now);
    }

    public sealed class PlayerHitMonsterCache
    {
        internal GameEvent<Action<Player, uint, SpawnedMonster, double>>.Subscriber[] Subscribers = [];
        internal LeagueRuntime? League;
        internal long Revision = -1;
    }

    public static void RunPlayerHitMonsterCached(Player player, uint targetId, SpawnedMonster monster, double now,
        ref PlayerHitMonsterCache? cache)
    {
        var snapshot = PlayerHitMonster.Snapshot;
        if (snapshot.IsEmpty) return;
        if (GameEventOwners.HasLeagueModOverrides)
        {
            RunPlayerHitMonster(player, targetId, monster, now);
            return;
        }
        var league = Program.LeagueFor(player);
        long revision = PlayerHitMonster.Revision;
        if (cache is null || cache.Revision != revision || !ReferenceEquals(cache.League, league))
        {
            var list = new List<GameEvent<Action<Player, uint, SpawnedMonster, double>>.Subscriber>(snapshot.Length);
            for (int i = 0; i < snapshot.Length; i++)
                if (snapshot[i].AppliesTo(league, player)) list.Add(snapshot[i]);
            cache = new PlayerHitMonsterCache { Subscribers = [.. list], League = league, Revision = revision };
        }
        var runs = cache.Subscribers;
        for (int i = 0; i < runs.Length; i++) runs[i].Run(player, targetId, monster, now);
    }

    public static void RunMonsterHitTaken(MonsterHitTaken hit)
    {
        var snapshot = MonsterHitTaken.Snapshot;
        if (snapshot.IsEmpty) return;
        var league = Program.LeagueFor(hit.Player);
        foreach (var subscriber in snapshot)
        {
            if (!subscriber.AppliesTo(league, hit.Player)) continue;
            try { subscriber.Run(hit); }
            catch (Exception ex) { GameEventOwners.Failed(subscriber.Owner, nameof(MonsterHitTaken), ex); }
        }
    }

    public static void RunSelfHitTaken(SelfHitTaken hit)
    {
        var snapshot = SelfHitTaken.Snapshot;
        if (snapshot.IsEmpty) return;
        var league = Program.LeagueFor(hit.Player);
        foreach (var subscriber in snapshot)
        {
            if (!subscriber.AppliesTo(league, hit.Player)) continue;
            try { subscriber.Run(hit); }
            catch (Exception ex) { GameEventOwners.Failed(subscriber.Owner, nameof(SelfHitTaken), ex); }
        }
    }

    public static void RunPlayerHitEnergyShieldDepleted(Player player, double now)
    {
        var snapshot = PlayerHitEnergyShieldDepleted.Snapshot;
        if (snapshot.IsEmpty) return;
        var league = Program.LeagueFor(player);
        foreach (var subscriber in snapshot)
        {
            if (!subscriber.AppliesTo(league, player)) continue;
            try { subscriber.Run(player, now); }
            catch (Exception ex) { GameEventOwners.Failed(subscriber.Owner, nameof(PlayerHitEnergyShieldDepleted), ex); }
        }
    }

    public static void RunMonsterHitPlayer(Player player, uint attackerId, SpawnedMonster attacker, double now)
    {
        var snapshot = MonsterHitPlayer.Snapshot;
        if (snapshot.IsEmpty) return;
        var league = Program.LeagueFor(player);
        for (int i = 0; i < snapshot.Length; i++)
            if (snapshot[i].AppliesTo(league, player)) snapshot[i].Run(player, attackerId, attacker, now);
    }

    public static Task<bool> AnyNpcTalk(Player player, uint id, SpawnedNpc npc) => AnyNpcTalk(player, id, npc, null);

    public static async Task<bool> AnyNpcTalk(Player player, uint id, SpawnedNpc npc, Func<bool>? still)
    {
        foreach (var run in NpcTalk.For(player))
        {
            if (still is not null && !still()) break;
            if (await run(player, id, npc)) return true;
        }
        return false;
    }

    public static async Task RunLockstepBuiltinSkill(Player player, ushort skill, int x, int y)
    {
        var snapshot = LockstepBuiltinSkill.Snapshot;
        if (snapshot.IsEmpty) return;
        var league = Program.LeagueFor(player);
        foreach (var subscriber in snapshot)
        {
            if (!subscriber.AppliesTo(league, player)) continue;
            try { await subscriber.Run(player, skill, x, y); }
            catch (Exception ex) { GameEventOwners.Failed(subscriber.Owner, nameof(LockstepBuiltinSkill), ex); }
        }
    }

    public static Task<bool?> ResolveNpcQuestConversation(Player player, uint id, SpawnedNpc npc) =>
        ResolveNpcQuestConversation(player, id, npc, null);

    public static async Task<bool?> ResolveNpcQuestConversation(Player player, uint id, SpawnedNpc npc, Func<bool>? still)
    {
        foreach (var run in NpcQuestConversation.For(player))
        {
            if (still is not null && !still()) break;
            if (await run(player, id, npc) is bool handled) return handled;
        }
        return null;
    }

    public static ChatCommands RunCommandsBuilding(Player player, ChatCommands commands)
    {
        // With no connection, for the list tools read: every module's commands.
        foreach (var run in player is null ? CommandsBuilding.All : CommandsBuilding.For(player)) commands = run(commands, player!);
        return commands;
    }

    public static void RunStateBuilding(Player player, System.Text.Json.Nodes.JsonObject state)
    {
        foreach (var run in StateBuilding.For(player)) run(player, state);
    }

    public static async Task RunKill(KillContext kill)
    {
        foreach (var run in Kill.For(kill.Player)) run(kill);
        foreach (var send in kill.Afterwards) await send();
    }

    public static Dictionary<uint, int> WithPlayerStatSources(Player player, Dictionary<uint, int> sources)
    {
        foreach (var run in PlayerStatSources.For(player)) sources = run(player, sources);
        return sources;
    }

    /// <summary>An item's per-cell stack limit in the player inventory and normal stash tabs after
    /// <see cref="ItemStackLimit"/>'s subscribers, at least 1.</summary>
    public static ushort WithItemStackLimit(uint itemType, ushort limit)
    {
        foreach (var subscriber in ItemStackLimit.Snapshot)
            GameEventOwners.Guard(subscriber.Owner, nameof(ItemStackLimit), () =>
                limit = Math.Max((ushort)1, subscriber.Run(itemType, limit)));
        return Math.Max((ushort)1, limit);
    }

    /// <summary>A slotted stash tab's stack limit after <see cref="StashStackLimit"/>'s subscribers, at least 1.</summary>
    public static ushort WithStashStackLimit(byte tabType, uint itemType, ushort limit)
    {
        foreach (var subscriber in StashStackLimit.Snapshot)
            GameEventOwners.Guard(subscriber.Owner, nameof(StashStackLimit), () =>
                limit = Math.Max((ushort)1, subscriber.Run(tabType, itemType, limit)));
        return Math.Max((ushort)1, limit);
    }

    /// <summary>A grid stash tab's stack limit after <see cref="StashTabStackLimit"/>'s subscribers,
    /// at least 1.</summary>
    public static ushort WithStashTabStackLimit(AccountStash stash, int tab, Item item, ushort limit)
    {
        foreach (var subscriber in StashTabStackLimit.Snapshot)
            GameEventOwners.Guard(subscriber.Owner, nameof(StashTabStackLimit), () =>
                limit = Math.Max((ushort)1, subscriber.Run(stash, tab, item, limit)));
        return Math.Max((ushort)1, limit);
    }

    /// <summary>A stash tab type's grid after <see cref="StashTabGrid"/>'s subscribers, at least 1 × 1.</summary>
    public static (byte Width, byte Height) WithStashTabGrid(byte tabType, (byte Width, byte Height) grid)
    {
        foreach (var subscriber in StashTabGrid.Snapshot)
            GameEventOwners.Guard(subscriber.Owner, nameof(StashTabGrid), () =>
            {
                var next = subscriber.Run(tabType, grid);
                grid = (Math.Max((byte)1, next.Width), Math.Max((byte)1, next.Height));
            });
        return (Math.Max((byte)1, grid.Width), Math.Max((byte)1, grid.Height));
    }

    public static DamagePacket WithAttackHit(DamagePacket hit, Func<uint, int> get)
    {
        foreach (var subscriber in AttackHit.Snapshot) hit = subscriber.Run(hit, get);
        return hit;
    }

    public static DamagePacket WithSpellHit(DamagePacket hit, Func<uint, int> get, IReadOnlySet<int> skillTypes)
    {
        foreach (var subscriber in SpellHit.Snapshot) hit = subscriber.Run(hit, get, skillTypes);
        return hit;
    }

    public static DamagePacket WithOutgoingDamage(Player player, IReadOnlyDictionary<uint, int> playerStats, SpawnedMonster monster, DamagePacket rolled)
    {
        var subscribers = OutgoingDamage.Snapshot;
        if (subscribers.IsEmpty) return rolled;
        var league = Program.LeagueFor(player);
        for (int i = 0; i < subscribers.Length; i++)
        {
            var subscriber = subscribers[i];
            if (subscriber.AppliesTo(league, player))
                rolled = subscriber.Run(player, playerStats, monster, rolled);
        }
        return rolled;
    }

    /// <summary>Applicable OutgoingDamage subscribers captured for a sweep snapshot. Rebuilt when the event's
    /// subscriptions change; league-mod overrides that depend on player state fall back to the per-hit path.</summary>
    public sealed class OutgoingDamageCache
    {
        internal GameEvent<Func<Player, IReadOnlyDictionary<uint, int>, SpawnedMonster, DamagePacket, DamagePacket>>.Subscriber[] Subscribers = [];
        internal LeagueRuntime? League;
        internal long Revision = -1;
    }

    public static DamagePacket WithOutgoingDamageCached(ref OutgoingDamageCache? cache, Player player,
        IReadOnlyDictionary<uint, int> playerStats, SpawnedMonster monster, DamagePacket rolled)
    {
        var subscribers = OutgoingDamage.Snapshot;
        if (subscribers.IsEmpty) return rolled;
        if (GameEventOwners.HasLeagueModOverrides) return WithOutgoingDamage(player, playerStats, monster, rolled);
        var league = Program.LeagueFor(player);
        long revision = OutgoingDamage.Revision;
        if (cache is null || cache.Revision != revision || !ReferenceEquals(cache.League, league))
        {
            var list = new List<GameEvent<Func<Player, IReadOnlyDictionary<uint, int>, SpawnedMonster, DamagePacket, DamagePacket>>.Subscriber>(subscribers.Length);
            for (int i = 0; i < subscribers.Length; i++)
                if (subscribers[i].AppliesTo(league, player)) list.Add(subscribers[i]);
            cache = new OutgoingDamageCache { Subscribers = [.. list], League = league, Revision = revision };
        }
        var runs = cache.Subscribers;
        for (int i = 0; i < runs.Length; i++) rolled = runs[i].Run(player, playerStats, monster, rolled);
        return rolled;
    }

    /// <summary>A combat event of this player's character, as it is recorded. A handler runs where the event
    /// happened, on the area's frame and several times per hit: it must be quick, and must not send or wait. Work that
    /// needs either is queued and done on <see cref="Tick"/>.</summary>
    public static readonly GameEvent<Action<Player, CombatEvent>> Combat = new();

    /// <summary>Hands a combat event to its subscribers. With none (the usual case) this is one check.</summary>
    public static void RaiseCombat(Player player, CombatEvent e)
    {
        var subs = Combat.SubscribersArray(player);
        for (int i = 0; i < subs.Length; i++)
        {
            var (owner, run) = subs[i];
            try { run(player, e); }
            catch (Exception ex) { Console.WriteLine($"[events] {owner}: Combat failed: {ex.Message}"); }
        }
    }

    public static async Task<bool> AnyObjectUse(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        foreach (var run in ObjectUse.For(player)) if (await run(player, use, requestedAt)) return true;
        return false;
    }

    public static async Task<bool> AnyGroundItemUse(Player player, uint id, WorldItemObject ground, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        foreach (var run in GroundItemUse.For(player)) if (await run(player, id, ground, use, requestedAt)) return true;
        return false;
    }

    public static Task<bool> AllowNpcOption(Player player, NpcCatalog.Talk talk) => AllowNpcOption(player, talk, null);

    public static async Task<bool> AllowNpcOption(Player player, NpcCatalog.Talk talk, Func<bool>? still)
    {
        still ??= CaptureNpcOption(player);
        NpcOptionContext.Value = (player, still);
        foreach (var run in NpcOptionPicked.For(player))
        {
            if (!still() || !await run(player, talk)) return false;
        }
        return true;
    }

    public static async Task<bool> DispatchRulesetEvent(Player player, uint npcId, SpawnedNpc npc, NpcCatalog.Talk talk, string eventName)
    {
        bool handled = false;
        foreach (var (owner, run) in RulesetEvent.Subscribers(player))
            await GameEventOwners.Guard(owner, nameof(RulesetEvent), async () =>
            {
                if (await run(player, npcId, npc, talk, eventName)) handled = true;
            });
        return handled;
    }

    public static async Task RunMapDeviceOpened(Player player)
    {
        foreach (var (owner, run) in MapDeviceOpened.Subscribers(player))
            await GameEventOwners.Guard(owner, nameof(MapDeviceOpened), () => run(player));
    }

    public static async Task RunMapCompleted(Player player)
    {
        foreach (var (owner, run) in MapCompleted.Subscribers(player))
            await GameEventOwners.Guard(owner, nameof(MapCompleted), () => run(player));
    }

    public static Item CompleteNewItem(ItemCatalog.BaseType type, Item item, Random random)
    {
        foreach (var subscriber in NewItemCompleted.Snapshot)
        {
            Item? answer = null;
            GameEventOwners.Guard(subscriber.Owner, nameof(NewItemCompleted), () => answer = subscriber.Run(type, item, random));
            if (answer is not null) return answer;
        }
        return item;
    }

    public static IReadOnlyDictionary<string, string>? ContentOfNewItem(ItemCatalog.BaseType type, Random random)
    {
        foreach (var subscriber in NewItemContent.Snapshot)
        {
            IReadOnlyDictionary<string, string>? answer = null;
            GameEventOwners.Guard(subscriber.Owner, nameof(NewItemContent), () => answer = subscriber.Run(type, random));
            if (answer is not null) return answer;
        }
        return null;
    }

    public static bool UsesNpcLeagueFlags(Player player, NpcCatalog.Npc npc)
    {
        foreach (var (owner, run) in NpcUsesLeagueFlags.Subscribers(player))
        {
            bool answer = false;
            GameEventOwners.Guard(owner, nameof(NpcUsesLeagueFlags), () => answer = run(player, npc));
            if (answer) return true;
        }
        return false;
    }

    public static Task RunGemLevelUpClicked(Player player, InstanceItems.SocketGem gem) =>
        !GemLevelUpClicked.Any || player.Closed || player.LeavingArea
            ? Task.CompletedTask
            : RunGemLevelUpClickedCore(player, gem);

    static async Task RunGemLevelUpClickedCore(Player player, InstanceItems.SocketGem gem)
    {
        foreach (var (owner, run) in GemLevelUpClicked.Subscribers(player))
            await GameEventOwners.Guard(owner, nameof(GemLevelUpClicked), () => run(player, gem));
    }

    public static async Task RunMessagesHandled(Player player, IReadOnlyList<ushort> ids)
    {
        foreach (var run in MessagesHandled.For(player)) await run(player, ids);
    }

    public static async Task<bool> AnyInventoryPick(Player player, InstanceItems.PickUpItem pick)
    {
        foreach (var run in InventoryPick.For(player)) if (await run(player, pick)) return true;
        return false;
    }

    public static async Task<bool> AnyInventoryPlace(Player player, InstanceItems.PlaceItem place)
    {
        foreach (var run in InventoryPlace.For(player)) if (await run(player, place)) return true;
        return false;
    }

    public static async Task<LockerAffinityResult?> TryStoreLockerAffinity(Player player, byte affinity, uint itemId)
    {
        if (!LockerAffinityStore.Any) return null;
        foreach (var (owner, run) in LockerAffinityStore.Subscribers(player))
        {
            LockerAffinityResult? result = null;
            await GameEventOwners.Guard(owner, nameof(LockerAffinityStore), async () => result = await run(player, affinity, itemId));
            if (result is not null) return result;
        }
        return null;
    }

    public static int ResolveAtlasExtraPointsSpent(Player player, int preset)
    {
        var subscribers = AtlasExtraPointsSpent.Snapshot;
        if (subscribers.IsEmpty) return 0;
        var league = Program.LeagueFor(player);
        int total = 0;
        for (int i = 0; i < subscribers.Length; i++)
        {
            var subscriber = subscribers[i];
            if (!subscriber.AppliesTo(league, player)) continue;
            try
            {
                int spent = subscriber.Run(player, preset);
                if (spent > 0) total += spent;
            }
            catch (Exception ex) { GameEventOwners.Failed(subscriber.Owner, nameof(AtlasExtraPointsSpent), ex); }
        }
        return total;
    }

    public static void RunAtlasPresetChanged(Player player, int preset)
    {
        var subscribers = AtlasPresetChanged.Snapshot;
        if (subscribers.IsEmpty) return;
        var league = Program.LeagueFor(player);
        for (int i = 0; i < subscribers.Length; i++)
        {
            var subscriber = subscribers[i];
            if (!subscriber.AppliesTo(league, player)) continue;
            try { subscriber.Run(player, preset); }
            catch (Exception ex) { GameEventOwners.Failed(subscriber.Owner, nameof(AtlasPresetChanged), ex); }
        }
    }

    public static async Task<bool> AnyInventoryItemAction(Player player, InstanceItems.ItemAction action)
    {
        if (!InventoryItemAction.Any) return false;
        foreach (var (owner, run) in InventoryItemAction.Subscribers(player))
        {
            bool taken = false;
            if (await GameEventOwners.Guard(owner, nameof(InventoryItemAction), async () => taken = await run(player, action)) && taken)
                return true;
        }
        return false;
    }

    public static async Task RunInventoryChanged(Player player, byte row)
    {
        if (!InventoryChanged.Any) return;
        foreach (var (owner, run) in InventoryChanged.Subscribers(player))
            await GameEventOwners.Guard(owner, nameof(InventoryChanged), () => run(player, row));
    }

    public static async Task RunPlayerStatsChanged(Player player)
    {
        if (!PlayerStatsChanged.Any) return;
        foreach (var (owner, run) in PlayerStatsChanged.Subscribers(player))
            await GameEventOwners.Guard(owner, nameof(PlayerStatsChanged), () => run(player));
    }

    public static void ResolveEncounterSpawn(EncounterSpawnRequest request)
    {
        if (!EncounterSpawn.Any) return;
        foreach (var (owner, run) in EncounterSpawn.Subscribers(request.Player))
            GameEventOwners.Guard(owner, nameof(EncounterSpawn), () => run(request));
    }

    public static CompanionRuleCheck ResolveCompanionRules(Player player, bool canHavePermanentFollower)
    {
        var check = new CompanionRuleCheck(player, canHavePermanentFollower);
        if (!CompanionRules.Any) return check;
        foreach (var (owner, run) in CompanionRules.Subscribers(player))
            GameEventOwners.Guard(owner, nameof(CompanionRules), () => run(check));
        return check;
    }

    public static CompanionEquipCheck ResolveCompanionEquip(Player player, byte equipmentRow, Item item,
        int companionLevel, bool isPermanent)
    {
        var check = new CompanionEquipCheck(player, equipmentRow, item, companionLevel, isPermanent);
        if (!CompanionEquip.Any) return check;
        foreach (var (owner, run) in CompanionEquip.Subscribers(player))
            GameEventOwners.Guard(owner, nameof(CompanionEquip), () => run(check));
        return check;
    }

    public static Dictionary<uint, int> ApplyCompanionStatSources(Player owner, Dictionary<uint, int> stats,
        uint entityId = 0, bool affectedByFlasks = false, Func<ushort, bool>? hasExistingBuff = null)
    {
        if (!CompanionStatSources.Any) return stats;
        var context = new CompanionStatContext(owner, entityId, affectedByFlasks, hasExistingBuff);
        foreach (var (subscriber, run) in CompanionStatSources.Subscribers(owner))
            GameEventOwners.Guard(subscriber, nameof(CompanionStatSources), () =>
            {
                if (run(context, stats) is { } next) stats = next;
            });
        return stats;
    }

    public static void SyncCompanionBuffEffects(Player owner, uint entityId, IReadOnlyDictionary<uint, int> stats,
        Func<ushort, bool>? hasExistingBuff = null, bool affectedByFlasks = false)
    {
        if (!CompanionBuffEffects.Any || entityId == 0) return;
        var sync = new CompanionBuffSync(owner, entityId, stats, affectedByFlasks, hasExistingBuff);
        foreach (var (subscriber, run) in CompanionBuffEffects.Subscribers(owner))
            GameEventOwners.Guard(subscriber, nameof(CompanionBuffEffects), () => run(sync));
    }

    public static MercenaryEncounterInfo? InspectMercenaryEncounter(Player player)
    {
        if (!MercenaryEncounterInspect.Any) return null;
        foreach (var (owner, run) in MercenaryEncounterInspect.Subscribers(player))
        {
            MercenaryEncounterInfo? result = null;
            if (GameEventOwners.Guard(owner, nameof(MercenaryEncounterInspect), () => result = run(player)) && result is not null)
                return result;
        }
        return null;
    }

    public static async Task<MercenaryEncounterActionResult> RequestMercenaryEncounterAction(MercenaryEncounterRequest request)
    {
        if (!MercenaryEncounterAction.Any) return MercenaryEncounterActionResult.Unavailable;
        foreach (var (owner, run) in MercenaryEncounterAction.Subscribers(request.Player))
        {
            MercenaryEncounterActionResult? result = null;
            if (await GameEventOwners.Guard(owner, nameof(MercenaryEncounterAction), async () => result = await run(request)) && result is { } decided)
                return decided;
        }
        return MercenaryEncounterActionResult.Unavailable;
    }

    public static async Task RunMercenaryEncounterSpawned(Player player, MercenaryEncounterInfo encounter)
    {
        if (!MercenaryEncounterSpawned.Any) return;
        foreach (var (owner, run) in MercenaryEncounterSpawned.Subscribers(player))
            await GameEventOwners.Guard(owner, nameof(MercenaryEncounterSpawned), () => run(player, encounter));
    }

    public static async Task RunMercenaryDuelResolved(MercenaryDuelOutcome outcome)
    {
        if (!MercenaryDuelResolved.Any) return;
        foreach (var (owner, run) in MercenaryDuelResolved.Subscribers(outcome.Player))
            await GameEventOwners.Guard(owner, nameof(MercenaryDuelResolved), () => run(outcome));
    }

    public static IReadOnlyList<MercenaryExiledAttribute> GetMercenaryExiledAttributes(Player player)
    {
        if (!MercenaryExiledAttributesRead.Any) return [];
        foreach (var (owner, run) in MercenaryExiledAttributesRead.Subscribers(player))
        {
            IReadOnlyList<MercenaryExiledAttribute>? result = null;
            if (GameEventOwners.Guard(owner, nameof(MercenaryExiledAttributesRead), () => result = run(player)) && result is not null)
                return result;
        }
        return [];
    }

    public static async Task<bool> SetMercenaryExiledAttributes(Player player, IReadOnlyList<MercenaryExiledAttribute> exiled)
    {
        if (!MercenaryExiledAttributesWrite.Any) return false;
        foreach (var (owner, run) in MercenaryExiledAttributesWrite.Subscribers(player))
        {
            bool saved = false;
            if (await GameEventOwners.Guard(owner, nameof(MercenaryExiledAttributesWrite), async () => saved = await run(player, exiled)) && saved)
                return true;
        }
        return false;
    }

    public static InstanceInventories.Slot ResolveInventorySlot(Player player, InstanceInventories.Slot slot)
    {
        foreach (var (owner, run) in InventorySlot.Subscribers(player))
        {
            InstanceInventories.Slot? answer = null;
            GameEventOwners.Guard(owner, nameof(InventorySlot), () => answer = run(player, slot));
            if (answer is { } changed) return changed;
        }
        return slot;
    }

    public static IReadOnlyList<InventoryItem>? ResolveInventoryItems(Player player, byte row)
    {
        foreach (var (owner, run) in InventoryItems.Subscribers(player))
        {
            IReadOnlyList<InventoryItem>? answer = null;
            GameEventOwners.Guard(owner, nameof(InventoryItems), () => answer = run(player, row));
            if (answer is not null) return answer;
        }
        return null;
    }

    public static string? FirstInventoryRefusal(Player player, byte row, Item item) =>
        FirstInventoryRefusal(player, row, item, null, 0, 0);

    public static string? FirstInventoryRefusal(Player player, byte row, Item item, InventoryItem? replaced) =>
        FirstInventoryRefusal(player, row, item, replaced, 0, 0);

    public static string? FirstInventoryRefusal(Player player, byte row, Item item, InventoryItem? replaced, byte x, byte y)
    {
        foreach (var (owner, run) in InventoryRefusal.Subscribers(player))
        {
            string? answer = null;
            GameEventOwners.Guard(owner, nameof(InventoryRefusal), () => answer = run(player, row, item));
            if (answer is not null) return answer;
        }
        if (!InventoryPlacementRefusal.Any) return null;
        var placement = new InventoryPlacement(player, row, item, replaced) { X = x, Y = y };
        foreach (var (owner, run) in InventoryPlacementRefusal.Subscribers(player))
        {
            string? answer = null;
            GameEventOwners.Guard(owner, nameof(InventoryPlacementRefusal), () => answer = run(placement));
            if (answer is not null) return answer;
        }
        return null;
    }

    public static async Task RunChestsOpened(Player player, (int X, int Y) at, int radius)
    {
        foreach (var run in ChestsOpened.For(player)) await run(player, at, radius);
    }

    public static async Task RunBreakablesHit(Player player, (int X, int Y) at, int radius)
    {
        foreach (var run in BreakablesHit.For(player)) await run(player, at, radius);
    }

    public static async Task RunContainerOpened(Player player, string id)
    {
        foreach (var run in ContainerOpened.For(player)) await run(player, id);
    }

    public static async Task RunMapObjectiveCompleted(Player player, string objective)
    {
        foreach (var run in MapObjectiveCompleted.For(player)) await run(player, objective);
    }

    public static Task RunNpcDialogueClosing(Player player) => RunNpcDialogueClosing(player, null);

    public static async Task RunNpcDialogueClosing(Player player, Func<bool>? still)
    {
        foreach (var run in NpcDialogueClosing.For(player))
        {
            if (still is not null && !still()) break;
            await run(player);
        }
    }

    public static bool? RunSkillCast(Player player, string? effect, ushort skillId, (int X, int Y) from, Func<bool> current)
    {
        foreach (var run in SkillCast.For(player)) if (run(player, effect, skillId, from, current) is { } taken) return taken;
        return null;
    }

    public static async Task<bool> AnyItemUse(Player player, byte row, InventoryItem item, ItemCatalog.BaseType type)
    {
        foreach (var run in ItemUse.For(player)) if (await run(player, row, item, type)) return true;
        return false;
    }

    /// <summary>Whether a subscriber of <see cref="RowHoldsItems"/> keeps this row's items in place.</summary>
    public static bool HoldsItems(Player player, byte row)
    {
        if (!RowHoldsItems.Any) return false;
        foreach (var (owner, run) in RowHoldsItems.Subscribers(player))
        {
            bool held = false;
            GameEventOwners.Guard(owner, nameof(RowHoldsItems), () => held = run(player, row));
            if (held) return true;
        }
        return false;
    }

    /// <summary>The quest flags the subscribers of <see cref="CurrencyQuestFlags"/> set with this currency's use.</summary>
    public static List<string> QuestFlagsOfCurrencyUse(Player player, Item currency)
    {
        var flags = new List<string>();
        if (!CurrencyQuestFlags.Any) return flags;
        foreach (var (owner, run) in CurrencyQuestFlags.Subscribers(player))
            GameEventOwners.Guard(owner, nameof(CurrencyQuestFlags), () =>
            {
                if (run(player, currency) is { } more) flags.AddRange(more);
            });
        return flags;
    }

    public static string? FirstCurrencyRefusal(Player player, Item target, uint currencyTypeHash)
    {
        if (!CurrencyRefusal.Any) return null;
        foreach (var (owner, run) in CurrencyRefusal.Subscribers(player))
        {
            string? answer = null;
            GameEventOwners.Guard(owner, nameof(CurrencyRefusal), () => answer = run(player, target, currencyTypeHash));
            if (answer is not null) return answer;
        }
        return null;
    }

    public static async Task<Item?> ResolveCurrencyCrafting(Player player, Item target, uint currencyTypeHash, Random random)
    {
        if (!CurrencyCrafting.Any) return null;
        foreach (var (owner, run) in CurrencyCrafting.Subscribers(player))
        {
            Item? answer = null;
            if (await GameEventOwners.Guard(owner, nameof(CurrencyCrafting), async () => answer = await run(player, target, currencyTypeHash, random)) && answer is not null)
                return answer;
        }
        return null;
    }

    public static Func<Item, Random, Item?>? ResolveItemCurrencyEffect(Player player, ItemCatalog.BaseType type)
    {
        if (!ItemCurrencyEffect.Any) return null;
        foreach (var (owner, run) in ItemCurrencyEffect.Subscribers(player))
        {
            Func<Item, Random, Item?>? effect = null;
            if (GameEventOwners.Guard(owner, nameof(ItemCurrencyEffect), () => effect = run(player, type)) && effect is not null)
                return effect;
        }
        return null;
    }

    /// <summary>Whether the loaded game module accepts the item for Volatile Vaal corruption; null when no module
    /// answered (for example a catalog call before the game module loaded).</summary>
    public static bool? ResolveItemVolatileCorruptionAccepted(ItemCatalog catalog, Item item)
    {
        if (!ItemVolatileCorruptionAccepted.Any) return null;
        foreach (var subscriber in ItemVolatileCorruptionAccepted.Snapshot)
        {
            bool accepted = false;
            if (GameEventOwners.Guard(subscriber.Owner, nameof(ItemVolatileCorruptionAccepted),
                () => accepted = subscriber.Run(catalog, item)))
                return accepted;
        }
        return null;
    }

    /// <summary>Every loaded module's methods that can enchant the item.</summary>
    public static IReadOnlyList<ItemEnchanting> ResolveItemEnchantings(ItemCatalog catalog, Item item)
    {
        var found = new List<ItemEnchanting>();
        foreach (var subscriber in ItemEnchantingQuery.Snapshot)
            GameEventOwners.Guard(subscriber.Owner, nameof(ItemEnchantingQuery), () => found.AddRange(subscriber.Run(catalog, item).ToList()));
        return found;
    }

    public static Task<bool> RunCurrencyUse(CurrencyUseContext context) =>
        RunCurrencyUseCore(CurrencyUse, nameof(CurrencyUse), context);

    public static Task<bool> RunMirroredCurrencyUse(CurrencyUseContext context) =>
        RunCurrencyUseCore(MirroredCurrencyUse, nameof(MirroredCurrencyUse), context);

    /// <summary>The first source a mod offers for this world-object currency use, or null when none does.</summary>
    public static WorldObjectCurrencySource? FindWorldObjectCurrencySource(WorldObjectCurrencySourceContext context)
    {
        if (context.CurrencyTypeHash == 0 && context.ItemId == 0) return null;
        if (!WorldObjectCurrencySources.Any) return null;
        foreach (var (owner, run) in WorldObjectCurrencySources.Subscribers(context.Player))
        {
            WorldObjectCurrencySource? source = null;
            if (!GameEventOwners.Guard(owner, nameof(WorldObjectCurrencySources), () => source = run(context))
                || source is null)
                continue;
            var consume = source.Consume;
            if (source.Stack is not { Item: { StackSize: > 0 } item }
                || consume is null
                || item.Stolen
                || context.CurrencyTypeHash != 0 && item.TypeHash != context.CurrencyTypeHash
                || context.InventoryId != 0 && source.InventoryId != context.InventoryId
                || context.ItemId != 0 && source.Stack.Id != context.ItemId)
            {
                GameEventOwners.Failed(owner, nameof(WorldObjectCurrencySources),
                    new InvalidOperationException("WorldObjectCurrencySource must supply the requested non-stolen stack with a positive stack size and a Consume callback."));
                continue;
            }
            return new WorldObjectCurrencySource
            {
                InventoryId = source.InventoryId,
                Stack = source.Stack,
                Consume = description =>
                {
                    Func<Task>? publish = null;
                    if (!GameEventOwners.Guard(owner, nameof(WorldObjectCurrencySources), () => publish = consume(description))
                        || publish is null)
                        return null;
                    return async () =>
                    {
                        await GameEventOwners.Guard(owner, nameof(WorldObjectCurrencySources), publish);
                    };
                },
            };
        }
        return null;
    }

    static async Task<bool> RunCurrencyUseCore(GameEvent<Func<CurrencyUseContext, Task>> ev, string name, CurrencyUseContext context)
    {
        if (!ev.Any) return false;
        foreach (var (owner, run) in ev.Subscribers(context.Player))
        {
            await GameEventOwners.Guard(owner, name, () => run(context));
            if (context.Refusal is not null || context.Result is not null) return true;
        }
        return false;
    }

    public static EquipmentHandRules ResolveEquipmentHandRules() => ResolveEquipmentHandRules(null);

    public static EquipmentHandRules ResolveEquipmentHandRules(Player? player)
    {
        if (!EquipmentHandRules.Any) return default;
        player ??= Program.ViewOf.Value ?? Program.ActingPlayer.Value;
        var league = player is null ? GameArea.Current?.League : Program.LeagueFor(player);
        var rules = new EquipmentHandRules();
        foreach (var sub in EquipmentHandRules.Snapshot)
        {
            if (league is not null ? !sub.AppliesTo(league, player)
                : sub.Rank is GameEventOwners.LeagueRank or GameEventOwners.LeagueModRank)
                continue;
            try { rules = sub.Run(rules); }
            catch (Exception ex) { GameEventOwners.Failed(sub.Owner, nameof(EquipmentHandRules), ex); }
        }
        return rules;
    }

    public static Item ResolveCurrencyCrafted(Player player, Item before, Item result, uint currencyTypeHash,
        Random random, Item? currency = null, bool preview = false)
    {
        if (!CurrencyCrafted.Any) return result;
        var context = new CurrencyCraftedContext(player, before, result, currencyTypeHash, random, currency, preview);
        foreach (var (owner, run) in CurrencyCrafted.Subscribers(player))
            GameEventOwners.Guard(owner, nameof(CurrencyCrafted), () => run(context));
        return context.Result;
    }

    public static async Task<bool> RunOpenMysteryBox(Player player, uint recordId)
    {
        if (!OpenMysteryBox.Any) return false;
        foreach (var (owner, run) in OpenMysteryBox.Subscribers(player))
        {
            bool handled = false;
            if (await GameEventOwners.Guard(owner, nameof(OpenMysteryBox), async () => handled = await run(player, recordId))
                && handled)
                return true;
        }
        return false;
    }

    public static string? ResolveMapDeviceOpenableLabel(Player player)
    {
        if (!MapDeviceOpenableLabel.Any) return null;
        foreach (var (owner, run) in MapDeviceOpenableLabel.Subscribers(player))
        {
            string? label = null;
            if (GameEventOwners.Guard(owner, nameof(MapDeviceOpenableLabel), () => label = run(player))
                && !string.IsNullOrWhiteSpace(label))
                return label;
        }
        return null;
    }

    /// <summary>The first area a subscriber of <see cref="MapItemArea"/> gives the item.</summary>
    public static MapDevice.MapArea? ResolveMapItemArea(Player player, Item item)
    {
        if (!MapItemArea.Any) return null;
        foreach (var (owner, run) in MapItemArea.Subscribers(player))
        {
            MapDevice.MapArea? area = null;
            if (GameEventOwners.Guard(owner, nameof(MapItemArea), () => area = run(player, item)) && area is not null)
                return area;
        }
        return null;
    }

    public static async Task<bool> RequestMapDeviceActivation(Player player, string[]? args = null)
    {
        if (!ActivateMapDevice.Any) return false;
        foreach (var (owner, run) in ActivateMapDevice.Subscribers(player))
        {
            if (await GameEventOwners.Guard(owner, nameof(ActivateMapDevice), () => run(player, args ?? [])))
                return true;
        }
        return false;
    }

    public static void RunHeistCurioRoll(HeistCurioRollContext context)
    {
        if (!HeistCurioRoll.Any) return;
        foreach (var (owner, run) in HeistCurioRoll.Subscribers(context.Player))
            GameEventOwners.Guard(owner, nameof(HeistCurioRoll), () => run(context));
    }

    /// <summary>The active league for ambient item/skill hooks (<see cref="ItemModsWire"/>, <see cref="ItemExtraMods"/>,
    /// <see cref="GemLevelStats"/>): checks the explicit viewer/acting player first, then the current thread's <see cref="GameArea"/>.</summary>
    internal static LeagueRuntime? CurrentLeague() =>
        (Program.ViewOf.Value ?? Program.ActingPlayer.Value) is { } player ? Program.LeagueFor(player)
        : GameArea.Current?.League;

    /// <summary>Temporarily binds <see cref="Program.ActingPlayer"/> on a synchronous path when ambient item/skill hooks are
    /// subscribed and the active league context is missing or belongs to another league (for example, direct off-frame calls).
    /// Zero-allocation fast path when no ambient hook has subscribers.</summary>
    public readonly ref struct ItemLeagueScope
    {
        readonly Player? _previous;
        readonly bool _active;

        public ItemLeagueScope(Player player)
        {
            if (ItemExtraMods.Any || ItemModsWire.Any || GemLevelStats.Any || Quantities.HasOverrides
                || GameData.HasFxOverlays || StatConditions.HasOverlays || ChargeEffects.HasOverlays)
            {
                var current = CurrentLeague();
                if (current is null || !ReferenceEquals(current, Program.LeagueFor(player)))
                {
                    _previous = Program.ActingPlayer.Value;
                    Program.ActingPlayer.Value = player;
                    _active = true;
                }
            }
        }

        public void Dispose()
        {
            if (_active) Program.ActingPlayer.Value = _previous;
        }
    }

    public static ItemModsWireExtension ResolveItemModsWire(Item item)
    {
        var subscribers = ItemModsWire.Snapshot;
        if (subscribers.IsEmpty) return default;
        var league = CurrentLeague();
        ushort extraFlags = 0;
        byte[]? beforeRelic = null;
        byte[]? afterMagic = null;
        for (int i = 0; i < subscribers.Length; i++)
        {
            var subscriber = subscribers[i];
            if (league is not null ? !subscriber.AppliesTo(league)
                : subscriber.Rank is GameEventOwners.LeagueRank or GameEventOwners.LeagueModRank)
                continue;
            ItemModsWireExtension ext;
            try { ext = subscriber.Run(item); }
            catch (Exception ex) { GameEventOwners.Failed(subscriber.Owner, nameof(ItemModsWire), ex); continue; }
            extraFlags |= ext.ExtraFlags;
            if (beforeRelic is null && ext.BeforeRelic is { Length: > 0 } br) beforeRelic = br;
            if (afterMagic is null && ext.AfterMagicProperties is { Length: > 0 } am) afterMagic = am;
        }
        return new(extraFlags, beforeRelic, afterMagic);
    }

    public static IReadOnlyList<ItemMod>? ResolveItemExtraMods(Item item)
    {
        var subscribers = ItemExtraMods.Snapshot;
        if (subscribers.IsEmpty) return null;
        var league = CurrentLeague();
        IReadOnlyList<ItemMod>? single = null;
        List<ItemMod>? combined = null;
        for (int i = 0; i < subscribers.Length; i++)
        {
            var subscriber = subscribers[i];
            if (league is not null ? !subscriber.AppliesTo(league)
                : subscriber.Rank is GameEventOwners.LeagueRank or GameEventOwners.LeagueModRank)
                continue;
            IReadOnlyList<ItemMod>? added;
            try { added = subscriber.Run(item); }
            catch (Exception ex) { GameEventOwners.Failed(subscriber.Owner, nameof(ItemExtraMods), ex); continue; }
            if (added is not { Count: > 0 }) continue;
            if (single is null) { single = added; continue; }
            if (combined is null)
            {
                combined = new List<ItemMod>(single.Count + added.Count);
                for (int k = 0; k < single.Count; k++) combined.Add(single[k]);
            }
            for (int k = 0; k < added.Count; k++) combined.Add(added[k]);
        }
        return combined ?? single;
    }

    public static HashSet<ushort>? CollectGrantedPassives(Player player, IReadOnlyList<Item> activeItems)
    {
        var subscribers = GrantedPassives.Snapshot;
        if (subscribers.IsEmpty) return null;
        var league = Program.LeagueFor(player);
        HashSet<ushort>? granted = null;
        for (int i = 0; i < subscribers.Length; i++)
        {
            var subscriber = subscribers[i];
            if (!subscriber.AppliesTo(league, player)) continue;
            granted ??= [];
            try { subscriber.Run(player, activeItems, granted); }
            catch (Exception ex) { GameEventOwners.Failed(subscriber.Owner, nameof(GrantedPassives), ex); }
        }
        return granted is { Count: > 0 } ? granted : null;
    }

    public static async Task<decimal> ResolveDeathPenaltyPct(Player player, decimal percent)
    {
        if (!DeathPenaltyPct.Any) return percent;
        foreach (var (owner, run) in DeathPenaltyPct.Subscribers(player))
        {
            decimal next = percent;
            if (await GameEventOwners.Guard(owner, nameof(DeathPenaltyPct), async () => next = await run(player, percent)))
                percent = Math.Clamp(next, 0, 100);
        }
        return percent;
    }

    public static async Task RunPlayerDied(Player player, uint experienceLost)
    {
        if (!PlayerDied.Any) return;
        foreach (var (owner, run) in PlayerDied.Subscribers(player))
            await GameEventOwners.Guard(owner, nameof(PlayerDied), () => run(player, experienceLost));
    }

    public static async Task RunPlayerLevelUp(Player player, int level)
    {
        if (!PlayerLevelUp.Any) return;
        foreach (var (owner, run) in PlayerLevelUp.Subscribers(player))
            await GameEventOwners.Guard(owner, nameof(PlayerLevelUp), () => run(player, level));
    }

    public static async Task<bool> RequestPortal(Player player, int x, int y, string reason)
    {
        if (!PortalRequested.Any) return false;
        foreach (var (owner, run) in PortalRequested.Subscribers(player))
        {
            bool opened = false;
            if (await GameEventOwners.Guard(owner, nameof(PortalRequested), async () => opened = await run(player, x, y, reason)) && opened)
                return true;
        }
        return false;
    }

    public static async Task<bool> RunPartyChat(Player player, string text, IReadOnlyList<ChatLineItem>? items)
    {
        foreach (var run in PartyChat.For(player)) if (await run(player, text, items)) return true;
        return false;
    }

    public static async Task<bool> RunGuildChat(Player player, string text, IReadOnlyList<ChatLineItem>? items)
    {
        foreach (var (owner, run) in GuildChat.Subscribers(player))
        {
            bool delivered = false;
            if (await GameEventOwners.Guard(owner, nameof(GuildChat), async () => delivered = await run(player, text, items)) && delivered)
                return true;
        }
        return false;
    }

    public static string? ResolveGuildStorageKey(Player player)
    {
        foreach (var (owner, run) in GuildStorageKey.Subscribers(player))
        {
            string? answer = null;
            if (GameEventOwners.Guard(owner, nameof(GuildStorageKey), () => answer = run(player)) && !string.IsNullOrEmpty(answer))
                return answer;
        }
        return null;
    }

    public static IReadOnlyList<Player> ResolveGuildPeers(Player player)
    {
        foreach (var (owner, run) in GuildPeers.Subscribers(player))
        {
            IReadOnlyList<Player>? answer = null;
            if (GameEventOwners.Guard(owner, nameof(GuildPeers), () => answer = run(player)) && answer is { Count: > 0 })
                return answer;
        }
        return [];
    }

    public static IReadOnlyList<Player> ResolvePartyMembers(Player player)
    {
        foreach (var (owner, run) in PartyMembers.Subscribers(player))
        {
            IReadOnlyList<Player>? answer = null;
            if (GameEventOwners.Guard(owner, nameof(PartyMembers), () => answer = run(player)) && answer is { Count: > 0 })
                return answer;
        }
        return [];
    }

    public static IPartyRosterSnapshot? ResolvePartySnapshot(Player player)
    {
        var subs = PartySnapshot.SubscribersArray(player);
        for (int i = 0; i < subs.Length; i++)
        {
            var (owner, run) = subs[i];
            try { return run(player); }
            catch (Exception ex) { GameEventOwners.Failed(owner, nameof(PartySnapshot), ex); }
        }
        return null;
    }

    public static async Task<bool> RunGuildHideoutSelected(Player player, int row)
    {
        foreach (var (owner, run) in GuildHideoutSelected.Subscribers(player))
        {
            bool handled = false;
            if (await GameEventOwners.Guard(owner, nameof(GuildHideoutSelected), async () => handled = await run(player, row)) && handled)
                return true;
        }
        return false;
    }

    public static ushort? ResolveGuildHideoutHash(Player player)
    {
        foreach (var (owner, run) in GuildHideoutHash.Subscribers(player))
        {
            ushort? answer = null;
            if (GameEventOwners.Guard(owner, nameof(GuildHideoutHash), () => answer = run(player)) && answer is { } value)
                return value;
        }
        return null;
    }

    public static string ResolveGuildTag(Player player)
    {
        foreach (var (owner, run) in GuildTagQuery.Subscribers(player))
        {
            string? answer = null;
            if (GameEventOwners.Guard(owner, nameof(GuildTagQuery), () => answer = run(player)) && !string.IsNullOrEmpty(answer))
                return answer;
        }
        return "";
    }

    /// <summary>The tabs <see cref="StashDepositTabs"/>'s subscribers put first for this deposit, in order.</summary>
    public static IReadOnlyList<(int Tab, byte Affinity)> DepositTabsFor(Player player, AccountStash stash, Item item)
    {
        if (!StashDepositTabs.Any) return [];
        List<(int Tab, byte Affinity)>? tabs = null;
        foreach (var (owner, run) in StashDepositTabs.Subscribers(player))
        {
            IReadOnlyList<(int Tab, byte Affinity)>? some = null;
            if (GameEventOwners.Guard(owner, nameof(StashDepositTabs), () => some = run(player, stash, item)) && some is { Count: > 0 })
                (tabs ??= []).AddRange(some);
        }
        return tabs ?? [];
    }

    public static bool CanManageGuildStash(Player player)
    {
        foreach (var (owner, run) in GuildCanManageStash.Subscribers(player))
        {
            bool allowed = false;
            if (GameEventOwners.Guard(owner, nameof(GuildCanManageStash), () => allowed = run(player)))
                return allowed;
            return false;
        }
        return true;
    }

    public static async Task<bool> RunPartyInvite(Player player, string target)
    {
        foreach (var (owner, run) in PartyInvite.Subscribers(player))
        {
            bool handled = false;
            if (await GameEventOwners.Guard(owner, nameof(PartyInvite), async () => handled = await run(player, target)) && handled)
                return true;
        }
        return false;
    }

    public static bool IsPlayerIgnored(Player viewer, string? sender)
    {
        if (string.IsNullOrWhiteSpace(sender) || !PlayerIgnored.Any) return false;
        foreach (var (owner, run) in PlayerIgnored.Subscribers(viewer))
        {
            bool ignored = false;
            if (GameEventOwners.Guard(owner, nameof(PlayerIgnored), () => ignored = run(viewer, sender)) && ignored)
                return true;
        }
        return false;
    }

    public static bool CanVisitHideout(Player visitor, Player owner)
    {
        foreach (var (ownerId, run) in HideoutVisitAllowed.Subscribers(visitor))
        {
            bool allowed = false;
            if (GameEventOwners.Guard(ownerId, nameof(HideoutVisitAllowed), () => allowed = run(visitor, owner)) && allowed)
                return true;
        }
        return false;
    }

    public static ChatAvailability GetChatAvailability(Player player)
    {
        foreach (var (owner, run) in ChatAvailabilityQuery.Subscribers(player))
        {
            ChatAvailability? answer = null;
            if (GameEventOwners.Guard(owner, nameof(ChatAvailabilityQuery), () => answer = run(player)) && answer is { } value)
                return value;
        }
        return default;
    }

    public static async Task RunChatActivity(Player player)
    {
        foreach (var (owner, run) in ChatActivity.Subscribers(player))
            await GameEventOwners.Guard(owner, nameof(ChatActivity), () => run(player));
    }

    public static async Task RunClientReady(Player player)
    {
        if (!ClientReady.Any) return;
        foreach (var (owner, run) in ClientReady.Subscribers(player))
            await GameEventOwners.Guard(owner, nameof(ClientReady), () => run(player));
    }

    /// <summary>True when a subscriber consumed the client message.</summary>
    public static async Task<bool> AnyClientMessage(Player player, InstanceChat.ChatInput input)
    {
        if (!ClientMessage.Any) return false;
        var message = new ClientMessage(player, input.Text, input.Links);
        foreach (var (owner, run) in ClientMessage.Subscribers(player))
        {
            bool taken = false;
            if (await GameEventOwners.Guard(owner, nameof(ClientMessage), async () => taken = await run(message)) && taken)
                return true;
        }
        return false;
    }

    public static async Task RunLevelUp(Player player, int previousLevel, int newLevel)
    {
        if (newLevel <= previousLevel || !LevelUp.Any) return;
        foreach (var (owner, run) in LevelUp.Subscribers(player))
            await GameEventOwners.Guard(owner, nameof(LevelUp), () => run(player, previousLevel, newLevel));
    }

    public static async Task RunCosmeticChanged(CosmeticChange change)
    {
        if (!CosmeticChanged.Any) return;
        foreach (var (owner, run) in CosmeticChanged.Subscribers(change.Player))
            await GameEventOwners.Guard(owner, nameof(CosmeticChanged), () => run(change));
    }

    public static async Task RunCharacterCreated(CharacterCreatedContext context, LeagueRuntime? league = null)
    {
        if (!CharacterCreated.Any) return;
        league ??= ServerLeagues.Resolve(context.LeagueForm, context.League, GameServer.Core.Accounts.LeagueCatalog.Startup);
        foreach (var (owner, run) in CharacterCreated.Subscribers(league))
            await GameEventOwners.Guard(owner, nameof(CharacterCreated), () => run(context));
    }

    public static VendorQuoteResult? QuoteVendor(Player player, IReadOnlyList<InventoryItem> offered)
    {
        if (!VendorQuote.Any) return null;
        foreach (var (owner, run) in VendorQuote.Subscribers(player))
        {
            VendorQuoteResult? result = null;
            if (GameEventOwners.Guard(owner, nameof(VendorQuote), () => result = run(player, offered)) && result is not null)
                return result;
        }
        return null;
    }

    /// <summary>Reveals placeholder rewards (e.g. random Scarab/Catalyst/Tattoo) into concrete items. Throws <see cref="InvalidOperationException"/>
    /// if a placeholder cannot be revealed cleanly; returns <paramref name="rewards"/> unchanged if no revealer is registered.</summary>
    public static IReadOnlyList<Item> RevealVendorRewards(Player player, IReadOnlyList<Item> rewards)
    {
        if (!VendorReveal.Any || rewards.Count == 0) return rewards;
        foreach (var (owner, run) in VendorReveal.Subscribers(player))
        {
            IReadOnlyList<Item>? revealed = null;
            InvalidOperationException? refusal = null;
            if (GameEventOwners.Guard(owner, nameof(VendorReveal), () =>
            {
                try { revealed = run(player, rewards); }
                catch (InvalidOperationException ex) { refusal = ex; }
            }))
            {
                if (refusal is not null) throw refusal;
                if (revealed is not null) return revealed;
            }
        }
        return rewards;
    }

    public static async Task RunVendorSaleCompleted(Player player, IReadOnlyList<InventoryItem> offered, IReadOnlyList<Item> rewards)
    {
        foreach (var (owner, run) in VendorSaleCompleted.Subscribers(player))
            await GameEventOwners.Guard(owner, nameof(VendorSaleCompleted), () => run(player, offered, rewards));
    }

    public static void RunVendorRecipes(VendorRecipeContext context)
    {
        if (!VendorRecipe.Any) return;
        foreach (var (owner, run) in VendorRecipe.Subscribers(context.Player))
            GameEventOwners.Guard(owner, nameof(VendorRecipe), () => run(context));
    }

    public static async Task RunPlayerDeath(PlayerDiedContext context)
    {
        if (!PlayerDeath.Any) return;
        foreach (var (owner, run) in PlayerDeath.Subscribers(context.Player))
            await GameEventOwners.Guard(owner, nameof(PlayerDeath), () => run(context));
    }

    public static bool AllowsMapDeviceItem(Player? player, uint typeHash, string itemClass)
    {
        if (!MapDeviceAcceptsItem.Any) return false;
        if (player is not null)
        {
            foreach (var (owner, run) in MapDeviceAcceptsItem.Subscribers(player))
            {
                bool allowed = false;
                if (GameEventOwners.Guard(owner, nameof(MapDeviceAcceptsItem), () => allowed = run(player, typeHash, itemClass)) && allowed)
                    return true;
            }
            return false;
        }
        foreach (var subscriber in MapDeviceAcceptsItem.Snapshot)
        {
            if (subscriber.Rank != GameEventOwners.ModRank) continue;
            bool allowed = false;
            if (GameEventOwners.Guard(subscriber.Owner, nameof(MapDeviceAcceptsItem), () => allowed = subscriber.Run(null, typeHash, itemClass)) && allowed)
                return true;
        }
        return false;
    }

    /// <summary>Fired right after a mod finishes loading (manifest id, folder, host rank) so modules can load
    /// data-only mod assets scoped to that mod's leagues.</summary>
    public static readonly GameEvent<Action<string, string, int>> ModLoaded = new();

    public static void RunModLoaded(string modId, string modFolder, int rank)
    {
        if (!ModLoaded.Any) return;
        foreach (var sub in ModLoaded.Snapshot)
            GameEventOwners.Guard(sub.Owner, nameof(ModLoaded), () => sub.Run(modId, modFolder, rank));
    }

    /// <summary>Fired when a mod unloads so modules can remove any data-only assets registered for it.</summary>
    public static readonly GameEvent<Action<string, int>> ModUnloaded = new();

    public static void RunModUnloaded(string modId, int rank)
    {
        if (!ModUnloaded.Any) return;
        foreach (var sub in ModUnloaded.Snapshot)
            GameEventOwners.Guard(sub.Owner, nameof(ModUnloaded), () => sub.Run(modId, rank));
    }

    public static async Task<bool> RunNpcTalkScript(Player player, uint npcId, SpawnedNpc npc, NpcCatalog.Talk talk)
    {
        if (!NpcTalkScript.Any) return false;
        foreach (var (owner, run) in NpcTalkScript.Subscribers(player))
        {
            bool handled = false;
            if (await GameEventOwners.Guard(owner, nameof(NpcTalkScript), async () => handled = await run(player, npcId, npc, talk)) && handled)
                return true;
        }
        return false;
    }

    public static List<NpcCatalog.Placement> CollectExtraTownNpcs(Player player)
    {
        var list = new List<NpcCatalog.Placement>();
        if (!ExtraTownNpcs.Any) return list;
        foreach (var (owner, run) in ExtraTownNpcs.Subscribers(player))
        {
            IReadOnlyList<NpcCatalog.Placement>? placements = null;
            if (GameEventOwners.Guard(owner, nameof(ExtraTownNpcs), () => placements = run(player)) && placements is { Count: > 0 })
                list.AddRange(placements);
        }
        return list;
    }

    public static async Task RunTransferFailed(Player player)
    {
        if (!TransferFailed.Any) return;
        foreach (var (owner, run) in TransferFailed.Subscribers(player))
            await GameEventOwners.Guard(owner, nameof(TransferFailed), () => run(player));
    }

    public static PendingTransfer? ResolveResurrectDestination(Player player, bool inTown)
    {
        if (!ResurrectDestination.Any) return null;
        foreach (var (owner, run) in ResurrectDestination.Subscribers(player))
        {
            PendingTransfer? transfer = null;
            if (GameEventOwners.Guard(owner, nameof(ResurrectDestination), () => transfer = run(player, inTown)) && transfer is not null)
                return transfer;
        }
        return null;
    }

    public static PendingTransfer? ResolvePartyTravelDestination(Player player, Player member)
    {
        if (!PartyTravelDestination.Any) return null;
        foreach (var (owner, run) in PartyTravelDestination.Subscribers(player))
        {
            PendingTransfer? transfer = null;
            if (GameEventOwners.Guard(owner, nameof(PartyTravelDestination), () => transfer = run(player, member)) && transfer is not null)
                return transfer;
        }
        return null;
    }

    public static bool IsPortalBlocked(Player player)
    {
        if (!PortalBlocked.Any) return false;
        foreach (var (owner, run) in PortalBlocked.Subscribers(player))
        {
            bool blocked = false;
            if (GameEventOwners.Guard(owner, nameof(PortalBlocked), () => blocked = run(player)) && blocked)
                return true;
        }
        return false;
    }

    public static bool IsCheckpointResurrectBlocked(Player player)
    {
        if (!CheckpointResurrectBlocked.Any) return false;
        foreach (var (owner, run) in CheckpointResurrectBlocked.Subscribers(player))
        {
            bool blocked = false;
            if (GameEventOwners.Guard(owner, nameof(CheckpointResurrectBlocked), () => blocked = run(player)) && blocked)
                return true;
        }
        return false;
    }

    public static void RunBestiaryCapture(BestiaryCaptureContext context)
    {
        if (!BestiaryCapture.Any) return;
        foreach (var (owner, run) in BestiaryCapture.Subscribers(context.Player))
            GameEventOwners.Guard(owner, nameof(BestiaryCapture), () => run(context));
    }

    public static bool IsMenagerieDisabled(Player player)
    {
        if (!MenagerieDisabled.Any) return false;
        foreach (var (owner, run) in MenagerieDisabled.Subscribers(player))
        {
            bool disabled = false;
            if (GameEventOwners.Guard(owner, nameof(MenagerieDisabled), () => disabled = run(player)) && disabled)
                return true;
        }
        return false;
    }
}
