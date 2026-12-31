using GameServer.Core.Protocol.Instance;

/// <summary>An aura a player shares with the allies in its radius, at the caster's effect.</summary>
public sealed record SharedAura(AuraCatalog.Aura Aura, int Radius, int Effect);

public sealed record FortificationShare(int ChampionFortification, int ChampionRadius,
    int KingmakerFortify, bool KingmakerCulling, int KingmakerCritMulti, int KingmakerIir, int KingmakerRadius,
    (int X, int Y)? AnimatedGuardianAt)
{
    public (int Fortify, bool Culling, int CritMulti, int Iir, int Radius) GuardianKingmaker { get; init; }
    public (int X, int Y)? CompanionAt { get; init; }
    public (int Fortify, bool Culling, int CritMulti, int Iir, int Radius) CompanionKingmaker { get; init; }
}

public sealed record ActionSpeedFloorShare(bool OwnAura, int Radius, (int X, int Y)? AnimatedGuardianAt,
    (int X, int Y)? WearerAt = null, (int X, int Y)? CompanionAt = null);

/// <summary>The players of one Auth instance: the area's, and in an SSF town the other solo worlds' sharing it (chat,
/// party and friends see them; their world state stays apart). A player is in it from entering until leaving.</summary>
public sealed class InstancePresence
{
    readonly System.Collections.Concurrent.ConcurrentDictionary<uint, Player> _players = new();
    readonly System.Collections.Concurrent.ConcurrentDictionary<uint, Player> _transferring = new();
    readonly System.Threading.Lock _snapshotGate = new();
    Player[] _playerSnapshot = [];
    // Only an explicit AddPlayer may replace an existing registration. Entry and transfer callbacks
    // can finish after another connection has already taken the id.
    public void AddPlayer(Player player) => Register(player, replace: true);
    public bool TryJoin(Player player) => Register(player, replace: false);

    bool Register(Player player, bool replace)
    {
        Action? displaced;
        lock (_snapshotGate)
        {
            _players.TryGetValue(player.Id, out var previous);
            if (!replace)
            {
                if (player.Closed || player.LeavingArea) return false;
                if (previous is not null) return ReferenceEquals(previous, player);
                // A late entry callback or failed transfer cannot reclaim an id that has since
                // changed hands, even if the successor has also started leaving.
                if (player.HasJoinedInstance || _transferring.ContainsKey(player.Id)) return false;
            }
            if (_transferring.TryRemove(player.Id, out var abandoned) && abandoned.Frames.Area is { } oldArea
                && !ReferenceEquals(oldArea, player.Frames.Area))
                oldArea.ReleaseEntity(abandoned, transferEnded: true);
            if (ReferenceEquals(previous, player)) return true;
            displaced = player.Frames.Area?.AdmitEntity(player);
            _players[player.Id] = player;
            player.HasJoinedInstance = true;
            RegistrationChanged(previous);
            // A creation snapshot can publish rows without ever joining this roster.
            player.Frames.Area?.Life.AdmitPlayer(player);
            player.Frames.Area?.Buffs.AdmitPlayer(player);
        }
        displaced?.Invoke();
        return true;
    }

    /// <summary>Only the later of two entrants in separate worlds introduces the pair, in both
    /// directions. The roster may already include either one before its first frame.</summary>
    public Player[]? BeginWorldEntry(Player player)
    {
        if (!TryJoin(player)) return null;
        lock (_snapshotGate)
        {
            var registration = player.Registration;
            if (!CanPublish(player.Id, player) || registration.WorldEntered) return null;
            registration.WorldEntered = true;
            return [.. PlayersExcept(player.Id).Where(peer =>
                ReferenceEquals(peer.Instance, player.Instance) || peer.Registration.WorldEntered)];
        }
    }

    internal void Resume(Player player)
    {
        lock (_snapshotGate)
        {
            // Consume our transfer before exposing LeavingArea=false to TransferInFlight's cleanup.
            bool resume = _transferring.TryRemove(new KeyValuePair<uint, Player>(player.Id, player));
            player.LeavingArea = false;
            if (!resume) return;
            if (player.Closed) player.Frames.Area?.ReleaseEntity(player);
            else Register(player, replace: true);
        }
    }

    public void RemovePlayer(uint id) => Remove(id, null);
    public void RemovePlayerIfCurrent(Player player) => Remove(player.Id, player);

    void Remove(uint id, Player? owner)
    {
        lock (_snapshotGate)
        {
            if (owner is not null && IsReplaced(owner)) return;
            if (_players.TryRemove(id, out var removed) && !removed.Closed && removed.LeavingArea)
                _transferring[id] = removed;
            else if (_transferring.TryGetValue(id, out var existing) && (owner is null || ReferenceEquals(existing, owner))
                && (existing.Closed || !existing.LeavingArea))
                DiscardTransfer(existing);
            if (removed is not null) RegistrationChanged(removed);
        }
    }

    void DiscardTransfer(Player player)
    {
        if (_transferring.TryRemove(new KeyValuePair<uint, Player>(player.Id, player)))
            player.Frames.Area?.ReleaseEntity(player, transferEnded: true);
    }

    // Teardown may run after removal. It can still clean up the old id until a new owner takes it.
    public bool IsReplaced(Player player, GameArea? area = null) =>
        (_players.TryGetValue(player.Id, out var current) || _transferring.TryGetValue(player.Id, out current))
        && !ReferenceEquals(current, player)
        && (area is null || ReferenceEquals(current.Frames.Area, area));

    // An entry snapshot can subscribe before the first area step. Detach only the displaced owner, in its own
    // world, while registration changes are serialized so a rejoin cannot lose its new subscription.
    void RegistrationChanged(Player? departed)
    {
        Volatile.Write(ref _playerSnapshot, _players.IsEmpty ? [] : [.. _players.Values]);
        if (departed?.Frames.Area is { } area)
        {
            area.ReleaseEntity(departed);
            area.Buffs.ReleasePlayer(departed);
        }
    }
    // Registration takes the buff lock to detach. Readers under that lock must not acquire _snapshotGate.
    /// <summary>Initial snapshots can precede registration. Once the player joins, even before PlayerSent,
    /// only the current owner of the id can publish for it.</summary>
    public bool CanPublish(uint id, object? owner)
    {
        if (owner is not Player player || player.Id != id || player.Closed || player.LeavingArea) return false;
        return _players.TryGetValue(id, out var current) ? ReferenceEquals(current, player)
            : !player.HasJoinedInstance && ReferenceEquals(player.Instance?.Presence, this) && !_transferring.ContainsKey(id);
    }
    /// <summary>Zero-allocation snapshot of all players currently registered in this instance (caller filters by
    /// <see cref="IsInGame"/> and <c>Id</c>).</summary>
    public Player[] PlayersSnapshot => Volatile.Read(ref _playerSnapshot);
    /// <summary>Whether <paramref name="player"/> is currently active in game in this instance.</summary>
    public static bool IsInGame(Player player) => InGame(player);
    /// <summary>The players in game here now, but <paramref name="id"/>.</summary>
    public Player[] PlayersExcept(uint id)
    {
        // The common solo instance (or an empty one): read the maintained snapshot instead of ConcurrentDictionary.Count,
        // which acquires every bucket lock and shows up on every on-hit allied-recipient check.
        var snapshot = Volatile.Read(ref _playerSnapshot);
        if (snapshot.Length == 0 || snapshot.Length == 1 && snapshot[0].Id == id) return [];
        // The roster is immutable, but entry, transfer and close can change eligibility
        // during this read. Decide once per peer so the result is always filled exactly.
        Span<int> indices = snapshot.Length <= 128 ? stackalloc int[snapshot.Length] : new int[snapshot.Length];
        int count = 0;
        for (int i = 0; i < snapshot.Length; i++)
        {
            var p = snapshot[i];
            if (p.Id != id && InGame(p)) indices[count++] = i;
        }
        if (count == 0) return [];
        var players = new Player[count];
        for (int i = 0; i < count; i++) players[i] = snapshot[indices[i]];
        return players;
    }
    public Player? Player(uint id) => _players.TryGetValue(id, out var p) && InGame(p) ? p : null;
    /// <summary>Whether another player of this instance is in the middle of an area change: it is leaving, so the players
    /// in game do not list it, but the instance's shared clock must not be stopped under it (its transfer's timers and
    /// frame work run on that clock).</summary>
    public bool TransferInFlight(uint exceptId)
    {
        foreach (var (_, p) in _players)
            if (p.Id != exceptId && !p.Closed && p.LeavingArea) return true;
        foreach (var kv in _transferring)
        {
            if (kv.Value.Closed || !kv.Value.LeavingArea)
            {
                lock (_snapshotGate)
                    if (kv.Value.Closed || !kv.Value.LeavingArea) DiscardTransfer(kv.Value);
                continue;
            }
            if (kv.Key != exceptId) return true;
        }
        return false;
    }
    /// <summary>The players in game here now, one by one (no array built; for per-drop loops).</summary>
    public IEnumerable<Player> InGamePlayers()
    {
        foreach (var (_, p) in _players) if (InGame(p)) yield return p;
    }
    static bool InGame(Player p) => !p.Closed && !p.LeavingArea && p.Connection.PlayerSent;
}

/// <summary>The instance's events (InstanceWorld): what a module can add to the shared instance.</summary>
public static class InstanceEvents
{
    /// <summary>An instance to join for a transfer without a chosen one (a party member's), 0 for the default choice.</summary>
    public static readonly GameEvent<Func<Player, PendingTransfer, ulong>> TransferInstance = new();

    /// <summary>The waypoint an area shows, before it is sent: a subscriber may move it, replace it, or return null for
    /// none at all. Each subscriber sees what the ones before it left.</summary>
    public static readonly GameEvent<Func<Player, WaypointObject?, WaypointObject?>> AreaWaypoint = new();

    public static WaypointObject? RunAreaWaypoint(Player player, WaypointObject? waypoint)
    {
        foreach (var (owner, run) in AreaWaypoint.Subscribers(player))
            GameEventOwners.Guard(owner, nameof(AreaWaypoint), () => waypoint = run(player, waypoint));
        return waypoint;
    }

    /// <summary>The area stats a new instance is played with (0x1d's first stat list, 1-based Stats ids): the client's
    /// level generator reads them, so the Gateway generates the level with the same list. Asked once per instance, by
    /// its first connection, before that connection's state exists; the answers are summed.</summary>
    public static readonly GameEvent<Func<AreaStatsRequest, IReadOnlyDictionary<uint, int>?>> AreaStats = new();

    /// <summary>The stats displayed under the map overlay header (S→C 0x1d's second stat list): map mods (scaled by Atlas
    /// modifier effect) and fragments/scarabs, without raw Atlas passive tree stats.</summary>
    public static readonly GameEvent<Func<AreaStatsRequest, IReadOnlyDictionary<uint, int>?>> AreaDisplayStats = new();

    /// <summary>The league's answers to <see cref="AreaStats"/>, summed; a failing answer counts as none.</summary>
    public static IReadOnlyDictionary<uint, int> ComposeAreaStats(LeagueRuntime league, AreaStatsRequest request) =>
        ComposeAreaStatEvent(AreaStats, league, request);

    /// <summary>The league's answers to <see cref="AreaDisplayStats"/>, summed; a failing answer counts as none.</summary>
    public static IReadOnlyDictionary<uint, int> ComposeAreaDisplayStats(LeagueRuntime league, AreaStatsRequest request) =>
        ComposeAreaStatEvent(AreaDisplayStats, league, request);

    static IReadOnlyDictionary<uint, int> ComposeAreaStatEvent(GameEvent<Func<AreaStatsRequest, IReadOnlyDictionary<uint, int>?>> ev,
        LeagueRuntime league, AreaStatsRequest request)
    {
        var sum = new Dictionary<uint, int>();
        foreach (var compose in ev.For(league, request))
        {
            IReadOnlyDictionary<uint, int>? part;
            try { part = compose(request); }
            catch (Exception ex)
            {
                Console.WriteLine($"[gateway] area stats of 0x{request.Area:x4} for {request.Character}: {ex.GetType().Name}: {ex.Message}");
                continue;
            }
            foreach (var (key, value) in part ?? new Dictionary<uint, int>()) sum[key] = sum.GetValueOrDefault(key) + value;
        }
        return sum;
    }

    /// <summary>The league content category the instance is played in (S→C 0x1d +0x28, client world +0xd0;
    /// <see cref="GameServer.Core.World.LeagueCategory"/>): the client's topology pick, SpecialMapPins <c>__col5</c> and the
    /// object types' <c>league_category</c> read it, so the Gateway generates the level with it too. An instance has one:
    /// the last answer wins (a mod after the modules), each asked with the answer so far
    /// (<see cref="AreaStatsRequest.LeagueCategory"/>) and returning null to keep it; none is 60.</summary>
    public static readonly GameEvent<Func<AreaStatsRequest, int?>> LeagueCategory = new();

    /// <summary>The league's last answer to <see cref="LeagueCategory"/>, or 60; a failing answer keeps the one before it.</summary>
    public static int ComposeLeagueCategory(LeagueRuntime league, AreaStatsRequest request)
    {
        request = request with { LeagueCategory = null };
        foreach (var compose in LeagueCategory.For(league, request))
        {
            int? value;
            try { value = compose(request); }
            catch (Exception ex)
            {
                Console.WriteLine($"[gateway] league category of 0x{request.Area:x4} for {request.Character}: {ex.GetType().Name}: {ex.Message}");
                continue;
            }
            if (value is not null) request = request with { LeagueCategory = GameServer.Core.World.LeagueCategory.Clamp(value) };
        }
        return request.LeagueCategory ?? GameServer.Core.World.LeagueCategory.None;
    }

    /// <summary>The terrain plugin states a new instance is played with (S→C 0x1d extra data, second flag byte bit 0: per
    /// plugin its TerrainPlugins <c>__col1</c> id and the plugin's bytes). The client's plugin builds its part of the level
    /// from them, so the Gateway generates the level with the same. Asked once per instance
    /// by its first connection, with the area stats; per plugin the last answer wins (a mod after the modules).</summary>
    public static readonly GameEvent<Func<AreaStatsRequest, IReadOnlyList<(ushort Plugin, byte[] State)>?>> TerrainPluginStates = new();

    /// <summary>The league's answers to <see cref="TerrainPluginStates"/>, the last per plugin, a failing answer counting as
    /// none. Only a state the server's generator supports is kept: the area's own plugin when its generation is ported
    /// and the ordinary Mirror's default state (LevelGenerator.SupportsPluginState), or another plugin whose extra
    /// terrain feature row is ported (LevelGenerator.LeaguePluginFeature). The client would build any other plugin's
    /// part of the level and the server could not.</summary>
    public static IReadOnlyList<(ushort Plugin, byte[] State)> ComposeTerrainPluginStates(LeagueRuntime league, AreaStatsRequest request)
    {
        var states = new List<(ushort Plugin, byte[] State)>();
        foreach (var compose in TerrainPluginStates.For(league, request))
        {
            IReadOnlyList<(ushort Plugin, byte[] State)>? part;
            try { part = compose(request); }
            catch (Exception ex)
            {
                Console.WriteLine($"[gateway] terrain plugin states of 0x{request.Area:x4} for {request.Character}: {ex.GetType().Name}: {ex.Message}");
                continue;
            }
            if (part is not { Count: > 0 }) continue;
            // A later subscriber's entries for a plugin replace any earlier subscriber's entries for that same plugin,
            // while preserving multiple entries returned by one subscriber (e.g. IncursionPastPlugin's per-spot rooms).
            var replacing = new HashSet<ushort>();
            foreach (var (plugin, _) in part) replacing.Add(plugin);
            if (states.RemoveAll(s => replacing.Contains(s.Plugin)) > 0)
                Console.WriteLine($"[gateway] terrain plugin state of 0x{request.Area:x4} replaced by a later answer");
            states.AddRange(part);
        }
        var own = AreaTerrainPlugins.Of(request.Area);
        for (int i = states.Count - 1; i >= 0; i--)
        {
            var (plugin, state) = states[i];
            if (GameServer.Data.Terrain.Generation.LevelGenerator.SupportsPluginState(plugin, state, own?.Id, own?.Name)) continue;
            if ((own is not { } o || o.Id != plugin)
                && GameServer.Data.Terrain.Generation.LevelGenerator.PortsLeaguePlugin(AreaTerrainPlugins.NameOf(plugin), state)) continue;
            Console.WriteLine($"[gateway] unsupported terrain plugin {plugin} state of 0x{request.Area:x4} dropped");
            states.RemoveAt(i);
        }
        return states;
    }

    /// <summary>An area instance expired or was removed from <see cref="InstanceStore"/>. Invoked outside the store lock
    /// so subscribers may safely release per-instance encounter state and timers.</summary>
    public static readonly GameEvent<Action<InstanceState>> InstanceClosing = new();

    /// <summary>Notifies all <see cref="InstanceClosing"/> subscribers outside any store lock.</summary>
    public static void RunInstanceClosing(InstanceState instance)
    {
        if (!InstanceClosing.Any) return;
        foreach (var subscriber in InstanceClosing.Snapshot)
            GameEventOwners.Guard(subscriber.Owner, nameof(InstanceClosing), () => subscriber.Run(instance));
    }

    /// <summary>Two stat lists summed (the area stats and the league's own, both sent in 0x1d's first list).</summary>
    public static IReadOnlyDictionary<uint, int>? Merge(IReadOnlyDictionary<uint, int>? a, IReadOnlyDictionary<uint, int>? b)
    {
        if (a is not { Count: > 0 }) return b;
        if (b is not { Count: > 0 }) return a;
        var merged = new Dictionary<uint, int>(a);
        foreach (var (key, value) in b) merged[key] = merged.GetValueOrDefault(key) + value;
        return merged;
    }
}

/// <summary>What an instance's area stats are composed from: the character whose connection opens it, its league, the
/// area (WorldAreas HASH16) and the map it was opened with (<see cref="InstanceState.Map"/>), null outside a map.</summary>
public sealed record AreaStatsRequest(string Character, string? League, ushort Area, MapDevice.Run? Map)
{
    public uint Seed { get; init; }
    public bool HardMode { get; init; }
    public IReadOnlyDictionary<uint, int>? AreaStats { get; init; }

    /// <summary>In <see cref="InstanceEvents.LeagueCategory"/>, the category the subscribers before this one answered,
    /// null while none did.</summary>
    public int? LeagueCategory { get; init; }
}

public sealed record MonsterView((int X, int Y) At, (int X, int Y) To, uint Life)
{
    public byte ActorStance { get; init; }
    public bool CreatedAsCorpse { get; init; }
}
public sealed record SharedMonsterOrigin(uint Type, GameServer.Core.Protocol.Instance.MonsterObject Object, ushort Row, byte Level, MonsterRarity Rarity);
public sealed record SharedMonster(uint Id, SharedMonsterOrigin Origin, SpawnedMonster Source, int X, int Y, (int X, int Y) Destination,
    uint Life, uint EnergyShield = 0, uint MaximumEnergyShield = 0);

public partial class Program
{
    /// <summary>The connections in game now (entered an area, not yet gone), for what plays beside them without one of its
    /// own: whoever drives a player with no client looks up the towns players are in.</summary>
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<Player, byte> InGame = new();

    /// <summary>Sets the player's party size; a change tells the client the players in the area (S→C 0x231: the party
    /// panel's bonus icons, which compute their percentages from the client's own constants, Game.PartyBonus) and the
    /// player the bonus in chat.</summary>
    public static async Task SetPartySize(Player player, int size)
    {
        size = Math.Max(1, size);
        if (player.PartySize == size) return;
        player.PartySize = size;
        player.AuraStatsDirtied?.Invoke();   // what only the party receives nearby
        int more = size - 1;
        string text = more == 0 ? "Party bonus: none"
            : $"Party bonus ({size} players): monster life +{50 * more}% normal, +{60 * more}% magic, +{80 * more}% rare, +{100 * more}% unique; currency and gold +{100 * more}%, armour, jewellery and gems +{23 * more}% (+{53 * more}% in Ruthless), unique items +{50 * more}%";
        if (player.Connection.Outbox is { } outbox)
        {
            await outbox(GameServer.Core.Protocol.Instance.InstanceChat.ChatLine(text), $"0x0017 chat line \"{text}\"");
            await SendPartyModifiers(player, player.PartyLevelDownscaling ? player.PartyDownscaledLevelSent : (byte)0);
        }
    }

    public static async Task SendPartyModifiers(Player player, byte level)
    {
        if (player.Connection.Outbox is not { } outbox) return;
        int size = Math.Max(1, player.PartySize);
        // 100 per player is the value the client applies its life constants to; solo initial entry is (100, 1, 0).
        await outbox(InstanceSocial.PartyModifiers((ushort)(100 * size), (byte)size, level),
            $"0x0231 party modifiers: {size} player(s), downscaled level {level}");
        player.PartyDownscaledLevelSent = level;
    }
}

public sealed partial class InstanceState : IHasComponents
{
    /// <summary>What modules keep on this area (their stores).</summary>
    public Components Components { get; } = new();

    public InstanceState() : this(null) { }
    public InstanceState(InstancePresence? presence)
    {
        Presence = presence ?? new();
        World = new InstanceWorld(() => Volatile.Read(ref Connections) == 0);
    }

    public InstancePresence Presence { get; }
    public void AddPlayer(Player player) => Presence.AddPlayer(player);
    public void RemovePlayer(uint id) => Presence.RemovePlayer(id);
    public Player[] PlayersSnapshot => Presence.PlayersSnapshot;
    public Player[] PlayersExcept(uint id) => Presence.PlayersExcept(id);
    public Player? Player(uint id) => Presence.Player(id);
    public IEnumerable<Player> InGamePlayers() => Presence.InGamePlayers();
}

public sealed partial class Player
{
    static int _nextPeerId = 0x20000000;
    // Settable when the state is built, so a test of a rule seeded by it does not depend on how many states came before.
    public uint Id { get; init; } = unchecked((uint)Interlocked.Increment(ref _nextPeerId));
    /// <summary>Remains true after removal, distinguishing a departed player from one still entering.</summary>
    public bool HasJoinedInstance { get => Volatile.Read(ref field); internal set => Volatile.Write(ref field, value); }
    public bool CanPublishToArea => Instance?.Presence.CanPublish(Id, this) ?? (!Closed && !LeavingArea);
    /// <summary>Identifies one stay in the area, including its initial creation snapshot.
    /// A retained player gets a fresh identity after leaving, even if it returns under the same id.</summary>
    public sealed class AreaRegistration
    {
        readonly WeakReference<Player> owner;
        internal bool WorldEntered;
        internal bool AwaitingBuffCreate;
        internal int PendingEffects;
        internal Dictionary<object, IReadOnlyDictionary<uint, int>>? EntryStats;
        // Only the viewer's frame changes which cross-world objects it has been shown.
        // The weak reference is shared across stays of exactly one entity.
        internal WeakReference<Player> PeerIdentity => owner;
        internal Dictionary<uint, WeakReference<Player>>? VisiblePeers;

        // A failed transfer ends the stay but keeps the entity, its gameplay effects and
        // any pool transitions not yet written. Actual displacement ends both lifetimes.
        public AreaRegistration Entity { get; }
        internal AreaRegistration(Player player, AreaRegistration? previous = null)
        {
            owner = previous?.owner ?? new(player);
            Entity = previous?.Entity ?? this;
        }

        internal void RetireEntity()
        {
            if (owner.TryGetTarget(out var player) && player.registration is { } current && current.Entity == Entity)
                Interlocked.CompareExchange(ref player.registration, null, current);
        }

        internal AreaRegistration CurrentStay => owner.TryGetTarget(out var player)
            && player.registration is { } current && current.Entity == Entity ? current : this;

        /// <summary>The player while this entity still exists, including a temporary roster absence.</summary>
        public Player? EntityOwner => owner.TryGetTarget(out var player) && player.registration?.Entity == Entity
            ? player : null;
        internal bool CurrentEntity(GameArea area) => EntityOwner is { } player
            && ReferenceEquals(player.Frames.Area, area) && player.CanPublishToArea;
        internal bool BelongsTo(Player player) => owner.TryGetTarget(out var target) && ReferenceEquals(target, player);
        internal bool Current(GameArea area) => owner.TryGetTarget(out var player)
            && ReferenceEquals(player.Frames.Area, area) && player.CanPublishToArea
            && ReferenceEquals(this, player.registration);
    }
    volatile AreaRegistration? registration;
    public AreaRegistration Registration => registration ?? StartRegistration();
    AreaRegistration StartRegistration()
    {
        var next = new AreaRegistration(this);
        return Interlocked.CompareExchange(ref registration, next, null) ?? next;
    }
    internal void EndRegistration()
    {
        if (registration is { } previous)
            Interlocked.CompareExchange(ref registration, new(this, previous), previous);
    }

    public PlayerObject? PeerTemplate;
    /// <summary>The auras this player shares with its allies, set when its stats change (RefreshPeerScale).</summary>
    public IReadOnlyList<SharedAura> SharedAuras = [];
    public FortificationShare? Fortification;
    public ActionSpeedFloorShare? ActionSpeedFloor;
    public uint PeerType;
    int resolvedVisualClassRow = -1;
    /// <summary>The <c>Characters.dat</c> row last resolved via <see cref="GameEvents.RefreshPlayerVisualClassRow"/>
    /// for this player's area presentation (<c>-1</c> until resolved).</summary>
    public int ResolvedVisualClassRow => Volatile.Read(ref resolvedVisualClassRow);
    internal void SetResolvedVisualClassRow(int row) => Volatile.Write(ref resolvedVisualClassRow, row);
    /// <summary>This player's minions as created (SharedMonsters.cs), and as of its last frame, for the other clients.</summary>
    public readonly System.Collections.Concurrent.ConcurrentDictionary<uint, SharedMonsterOrigin> MinionOrigins = new();
    sealed record TransferTarget(ushort Area, ulong Instance);
    TransferTarget? _transferredTo;

    /// <summary>Where Auth sent this connection's player (area, instance), from the transfer until the next connection:
    /// a party member who follows at once joins them there (Social's PartyInstance).</summary>
    public (ushort Area, ulong Instance)? TransferredTo
    {
        get => Volatile.Read(ref _transferredTo) is { } target ? (target.Area, target.Instance) : null;
        set => Volatile.Write(ref _transferredTo, value is { } target ? new TransferTarget(target.Area, target.Instance) : null);
    }
    /// <summary>This player's shares of the instance host's kills, for its own loop to apply (SharedKills.cs).</summary>
    public readonly System.Collections.Concurrent.ConcurrentQueue<Func<Player, Task>> KillShares = new();
    /// <summary>The party this player is in, counting the player (1: none): Social's parties, and what else sets it (SetPartySize).
    /// Each member beyond the first gives Game.PartyBonus.</summary>
    public int PartySize = 1;
    /// <summary>The id of the party counted in <see cref="PartySize"/> (0: none, or a size set without a party roster), so
    /// the party bonus can tell which peers in an area are party members.</summary>
    public volatile uint PartyId;
    /// <summary>The party's item allocation mode (0 free for all, 1 short, 2 permanent), as the roster last published it
    /// to this member (C→S 0x99 sets it); read by the loot rules that allocate drops.</summary>
    public volatile byte PartyAllocationMode;
    public volatile bool PartyLevelDownscaling;
    public byte PartyDownscaledLevelSent;
    public readonly Dictionary<(uint Peer, ushort Skill), AuraCatalog.Aura> ReceivedAuras = [];
    /// <summary>The maximum Endurance Charges of a party member nearby who wears Ambu's Charge, which is this player's too
    /// (-1: none; 0: the wearer's maximum is 0).</summary>
    public volatile int PartyMaximumEnduranceCharges = -1;
    /// <summary>The open player trade (Program.Social), and the player this one asked to trade with (its PeerId).</summary>
    public PlayerTrade? Trade;
    // Both participants reserve their offer inventories as soon as the request is shown.
    public PlayerTrade? PendingTrade { get => Volatile.Read(ref field); set => Volatile.Write(ref field, value); }
    public uint TradeRequestTo;
}
