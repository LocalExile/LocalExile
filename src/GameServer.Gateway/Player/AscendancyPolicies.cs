using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using GameServer.Modding;

/// <summary>An optional family's source and admission rules. Durable identities remain readable without its module.</summary>
public interface IAscendancyFamilyPolicy
{
    AscendancyFamily Family { get; }
    /// <summary>The family's choices and passive graph, built once: read on every lookup of a choice.</summary>
    AscendancyTree Tree { get; }
    bool Supports(AscendancyIdentity identity);
    void RequirePlayable(AscendancyIdentity identity);
    IReadOnlyDictionary<uint, int>? AreaStats { get; }
    IReadOnlyList<(uint Key, int Value)> NodeStats(AscendancyCatalog.Definition definition, ushort node,
        IReadOnlyList<(uint Key, int Value)> modeStats);
}

/// <summary>Normal ascendancies are built in. Optional families require a live provider listed by this connection's league.</summary>
public static class AscendancyPolicies
{
    static ImmutableDictionary<AscendancyFamily, Registration> _providers = ImmutableDictionary<AscendancyFamily, Registration>.Empty;
    static readonly ConditionalWeakTable<Player, Registration> Attachments = new();
    static AscendancyTree[] _trees = [];

    /// <summary>The loaded families' trees. The array is replaced when a provider comes or goes.</summary>
    public static AscendancyTree[] Trees => Volatile.Read(ref _trees);

    /// <summary>A loaded family's tree; null for the ordinary family (the catalog's own) and a family with no provider.</summary>
    public static AscendancyTree? Tree(AscendancyFamily family) =>
        _providers.TryGetValue(family, out var entry) ? Volatile.Read(ref entry.Policy)?.Tree : null;

    static void TreesChanged() =>
        Volatile.Write(ref _trees, [.. _providers.Values.Select(e => Volatile.Read(ref e.Policy)?.Tree).OfType<AscendancyTree>()]);

    public static IDisposable Register(IModuleLifetime owner, IAscendancyFamilyPolicy policy)
    {
        if (!owner.IsActive) throw new InvalidOperationException("The module is stopping");
        if (policy.Family == AscendancyFamily.Normal) throw new InvalidOperationException("Normal ascendancies are built in");
        var entry = new Registration(owner, policy);
        if (!ImmutableInterlocked.TryAdd(ref _providers, policy.Family, entry))
            throw new InvalidOperationException($"An ascendancy provider already owns {policy.Family.Name()}");
        TreesChanged();
        // Own also disposes immediately if Stop raced registration.
        return owner.Own(entry);
    }

    public static bool Available(Player player, AscendancyIdentity selection)
    {
        if (selection.Family == AscendancyFamily.Normal) return true;
        return ReadPolicy(player, selection) is not null;
    }

    /// <summary>Pure source provenance for transient jobs. Never verifies a graph or acquires the provider gate.</summary>
    public static IModuleLifetime? SourceOwner(Player player)
    {
        var selection = player.Character.MainAscendancy.Selection;
        if (selection is null || selection.Family == AscendancyFamily.Normal
            || !_providers.TryGetValue(selection.Family, out var entry)) return null;
        var policy = Volatile.Read(ref entry.Policy);
        return policy is not null && entry.Live(player) && policy.Supports(selection) ? entry.Owner : null;
    }

    /// <summary>Holds a synchronous admission/commit boundary. Never keep it across an await or acquire the host lock.</summary>
    public static IDisposable Enter(Player player, AscendancyIdentity? selection, bool verifyGraph = false)
    {
        if (selection is null || selection.Family == AscendancyFamily.Normal)
            return Empty.Instance;
        if (!_providers.TryGetValue(selection.Family, out var entry)) throw Unavailable(selection);
        bool admitted = Monitor.IsEntered(entry.Gate);
        Monitor.Enter(entry.Gate);
        try
        {
            // A synchronous commit admitted before Stop finishes under the same gate; retirement waits for it.
            if (entry.Policy is null || !admitted && !entry.Live(player) || !entry.Policy.Supports(selection))
                throw Unavailable(selection);
            if (verifyGraph) entry.Policy.RequirePlayable(selection);
            return new Exit(entry.Gate);
        }
        catch { Monitor.Exit(entry.Gate); throw; }
    }

    public static void RequirePlayable(Player player, AscendancyIdentity? selection)
    {
        if (selection is not null && selection.Family != AscendancyFamily.Normal)
            (ReadPolicy(player, selection) ?? throw Unavailable(selection)).RequirePlayable(selection);
    }

    public static void RequireAvailable(Player player, AscendancyIdentity? selection)
    {
        if (selection is not null && selection.Family != AscendancyFamily.Normal
            && ReadPolicy(player, selection) is null) throw Unavailable(selection);
    }

    /// <summary>Inside a transaction, reject another connection's family/class switch before writing or publishing.</summary>
    public static void RequireCurrentSelection(AscendancyIdentity? expected, AscendancyIdentity? durable)
    {
        if (expected is null && durable is null) return;
        if (AscendancyCatalog.SameChoice(expected, durable)) return;
        throw new PassiveProgressConflictException();
    }

    public static void SelectionChanged(Player player)
    {
        SourceRevisionClock.Bump();
        // Bind only after a successful durable/runtime change, never while validating a prospective choice.
        // Failed optional choices leave ordinary characters outside optional-module retirement.
        if (player.Character.MainAscendancy.Selection is null || player.Character.MainAscendancy.Selection.Family == AscendancyFamily.Normal)
        {
            Attachments.Remove(player);
            return;
        }
        using var admission = Enter(player, player.Character.MainAscendancy.Selection);
        var entry = _providers[player.Character.MainAscendancy.Selection.Family];
        Attachments.AddOrUpdate(player, entry);
        entry.Connections.GetValue(player, _ => new object());
    }

    /// <summary>The family whose native class selector this connection is shown: the selected family when one is
    /// chosen, otherwise the optional family this league lists, else Normal.</summary>
    public static AscendancyFamily SelectorFamily(Player player) =>
        player.Character.MainAscendancy.Selection is { } selection ? selection.Family
        : LiveLeagueProvider(player) is { } league ? league.Family
        : AscendancyFamily.Normal;

    /// <summary>The Ascendancy.dat row the native class selector chose in <see cref="SelectorFamily"/>.</summary>
    public static AscendancyCatalog.Definition? NativeChoice(Player player, AscendancyCatalog catalog, byte baseClass, byte row) =>
        catalog.FindByTableRow(baseClass, SelectorFamily(player), row);

    public static IReadOnlyDictionary<uint, int>? AreaStats(Player player, AscendancyIdentity? selection)
    {
        if (selection is not null)
            return selection.Family == AscendancyFamily.Normal ? null
                : (ReadPolicy(player, selection) ?? throw Unavailable(selection)).AreaStats;
        // An unascended character in a league listing an optional family gets its native selector/graph before a
        // class is chosen; the choice itself is still checked through RequirePlayable and Enter.
        return LiveLeagueProvider(player)?.Policy.AreaStats;
    }

    // A live optional provider with world selector stats owns the native selector for this connection's league.
    // Two such families in one league are ambiguous because the client has only one alternate graph/name selector.
    static (AscendancyFamily Family, IAscendancyFamilyPolicy Policy)? LiveLeagueProvider(Player player)
    {
        (AscendancyFamily Family, IAscendancyFamilyPolicy Policy)? found = null;
        foreach (var (family, entry) in _providers)
        {
            if (family == AscendancyFamily.Normal) continue;
            var policy = Volatile.Read(ref entry.Policy);
            if (policy is null || !entry.Live(player) || policy.AreaStats is not { Count: > 0 }) continue;
            if (found is not null)
            {
                Console.WriteLine("[gateway] ascendancy selector: more than one optional family is live for this league; using Normal");
                return null;
            }
            found = (family, policy);
        }
        return found;
    }

    public static IReadOnlyList<(uint Key, int Value)> NodeStats(Player player,
        AscendancyCatalog.Definition definition, ushort node, IReadOnlyList<(uint Key, int Value)> modeStats)
    {
        return definition.Identity.Family == AscendancyFamily.Normal ? modeStats
            : (ReadPolicy(player, definition.Identity) ?? throw Unavailable(definition.Identity))
                .NodeStats(definition, node, modeStats);
    }

    // Source/availability queries also run inside saved-progress transactions. They must never acquire the
    // provider commit gate there: mutating paths use connection -> provider -> database ordering.
    // Policies are pure readers; a local snapshot may finish reading while its owner is retiring.
    static IAscendancyFamilyPolicy? ReadPolicy(Player player, AscendancyIdentity selection)
    {
        if (!_providers.TryGetValue(selection.Family, out var entry)) return null;
        var policy = Volatile.Read(ref entry.Policy);
        return policy is not null && (Monitor.IsEntered(entry.Gate) || entry.Live(player)) && policy.Supports(selection)
            ? policy : null;
    }

    static AscendancyRuleException Unavailable(AscendancyIdentity selection) => new(
        $"{selection.Family.Name()}/{selection.Id} is unavailable: this league needs its loaded ascendancy module, " +
        "implemented class and explicit compatibility opt-in. Saved progress is retained.");

    sealed class Registration(IModuleLifetime owner, IAscendancyFamilyPolicy policy) : IDisposable
    {
        public IModuleLifetime Owner => owner;
        public readonly object Gate = new();
        public readonly ConditionalWeakTable<Player, object> Connections = new();
        public IAscendancyFamilyPolicy? Policy = policy;
        readonly AscendancyFamily _family = policy.Family;
        public bool Live(Player player) => Policy is not null && owner.IsActive && !player.Closed
            && Program.ModulesFor(player).Contains(owner.Id);

        public void Dispose()
        {
            Player[] affected;
            lock (Gate)
            {
                if (Policy is null) return;
                Volatile.Write(ref Policy, null);
                ImmutableInterlocked.Update(ref _providers, entries =>
                    entries.TryGetValue(_family, out var current) && ReferenceEquals(current, this)
                        ? entries.Remove(_family) : entries);
                affected = Connections.Select(pair => pair.Key).ToArray();
                Connections.Clear();
            }
            TreesChanged();
            // Do not acquire a connection lock while holding the provider lock: mutations take them in the reverse order.
            // A reload conservatively ends affected areas. Re-entry binds current code without a missing-drawback interval.
            foreach (var player in affected)
            {
                if (!Attachments.TryGetValue(player, out var current) || !ReferenceEquals(current, this)) continue;
                Attachments.Remove(player);
                player.Closed = true;
                player.Rampage.Clear();
                player.RetireOwnedCombat();
                player.InvalidateIncomingHits();
                Console.WriteLine($"[gateway] {Program.CharacterName(player)}: {_family.Name()} module reloaded; reconnect to retain current rules");
                player.Connection.Session.Stream?.Close();
            }
        }
    }

    sealed class Exit(object gate) : IDisposable
    {
        object? _gate = gate;
        public void Dispose() { if (Interlocked.Exchange(ref _gate, null) is { } current) Monitor.Exit(current); }
    }
    sealed class Empty : IDisposable
    {
        public static readonly Empty Instance = new();
        public void Dispose() { }
    }
}
