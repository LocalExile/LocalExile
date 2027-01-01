using GameServer.Core.Accounts;

namespace GameServer.Core.World;

/// <summary>
/// The live area instances of the official-client servers (Auth hands out tickets for them, Gateway serves them).
/// Rules (as on the official servers):
/// <list type="bullet">
/// <item>A town has at most one live instance per full league; entering a town joins that league's instance.</item>
/// <item>Other areas can have any number of instances. A plain area transition click joins the character's previous live instance of
/// that area, else creates one; the instance chooser (Ctrl+click on an area transition) lists them and can create a new one.</item>
/// <item>An instance is kept for <see cref="Lifetime"/> (default 6 minutes, within the observed 5–7) after its last player
/// leaves, then it is gone; a town is recreated on the next entry. An instance another one holds
/// (<see cref="AreaInstanceState.Holds"/>) is kept at least as long as that one.</item>
/// </list>
/// Thread-safe. Time comes from <see cref="TimeProvider"/> so tests can move it.
/// </summary>
public sealed class InstanceRegistry(TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly object _lock = new();
    private readonly Dictionary<ulong, AreaInstanceState> _instances = [];
    private readonly Dictionary<(string Character, string League, ushort Area), ulong> _last = new(
        EqualityComparer<(string Character, string League, ushort Area)>.Create(
            (a, b) => a.Area == b.Area && a.League == b.League && SaveNameComparer.Instance.Equals(a.Character, b.Character),
            k => HashCode.Combine(SaveNameComparer.Instance.GetHashCode(k.Character), k.League, k.Area)));
    private ulong _nextId = 1;
    private int _holderCount;

    public TimeSpan Lifetime { get; init; } = TimeSpan.FromMinutes(6);

    /// <summary>Areas that are towns (WorldAreas.IsTown), by HASH16. Defaults to the towns known so far.</summary>
    public IReadOnlySet<ushort> Towns { get; init; } = new HashSet<ushort> { 0x235c /* 1_1_town Lioneye's Watch */ };

    public bool IsTown(ushort area) => Towns.Contains(area);

    /// <summary>Areas whose default destination belongs to the character, independently of visits to another owner's instance.</summary>
    public IReadOnlySet<ushort> PersonalAreas { get; init; } = new HashSet<ushort>();

    /// <summary>Seed for a new non-town instance. Default: random. The server cannot generate layouts itself yet, so the
    /// dev servers pin it (one dumped layout per area); towns always use 1.</summary>
    public Func<ushort, uint>? SeedFor { get; init; }

    /// <summary>The instance a character enters for <paramref name="area"/> without choosing: the town's single instance,
    /// else the character's previous live instance of that area, else a new one.</summary>
    public AreaInstanceState Enter(ushort area, string character, string? league = null, bool solo = false, string? soloIdentity = null)
    {
        lock (_lock)
        {
            Prune();
            if (IsTown(area)) return Join(TownLocked(area, league), character);
            if (PersonalAreas.Contains(area))
            {
                var home = _instances.Values.FirstOrDefault(i => i.AreaHash == area && i.League == LeagueKey(league)
                    && SaveNameComparer.Instance.Equals(i.Owner, character)
                    && CanEnter(i, soloIdentity ?? character, league, solo));
                return Join(home ?? CreateLocked(area, league, solo ? soloIdentity ?? character : null, owner: character, creator: character), character);
            }
            if (_last.TryGetValue((character, LeagueKey(league), area), out ulong id)
                && _instances.TryGetValue(id, out var previous) && CanEnter(previous, soloIdentity ?? character, league, solo)
                && !AtCapacity(previous, character))
                return Join(previous, character);
            return Join(CreateLocked(area, league, solo ? soloIdentity ?? character : null, creator: character), character);
        }
    }

    /// <summary>Joins another character's personal area (such as a hideout), creating it under <paramref name="owner"/>
    /// if no live instance exists yet. Refused for solo (SSF) leagues or non-personal areas.</summary>
    public AreaInstanceState? EnterPersonal(ushort area, string visitor, string owner, string? league = null, bool solo = false,
        string? soloIdentity = null)
    {
        if (solo || string.IsNullOrWhiteSpace(owner)) return null;
        lock (_lock)
        {
            Prune();
            if (!PersonalAreas.Contains(area)) return null;
            var existing = _instances.Values.FirstOrDefault(i => i.AreaHash == area && i.League == LeagueKey(league)
                && SaveNameComparer.Instance.Equals(i.Owner, owner)
                && CanEnter(i, soloIdentity ?? visitor, league, solo: false));
            return Join(existing ?? CreateLocked(area, league, soloOwner: null, owner: owner, creator: visitor), visitor);
        }
    }

    /// <summary>Joins a specific live instance (chooser, portal, party travel), or null if it expired. Towns ignore the id (there is only one).</summary>
    public AreaInstanceState? EnterExisting(ulong id, string character, string? league = null, bool solo = false,
        ushort? expectedArea = null, string? soloIdentity = null) =>
        EnterExisting(id, character, league, solo, expectedArea, soloIdentity, party: null, checkVisibility: false);

    /// <summary>Joins a specific live instance, optionally enforcing <see cref="VisibleTo"/> privacy (for chooser joins,
    /// where the character must own/have created the instance, occupy it, or share a party with its owner or an occupant).</summary>
    public AreaInstanceState? EnterExisting(ulong id, string character, string? league, bool solo,
        ushort? expectedArea, string? soloIdentity, IReadOnlyCollection<string>? party, bool checkVisibility = true) =>
        EnterExisting(id, character, league, solo, expectedArea, soloIdentity, party, checkVisibility, out _);

    public AreaInstanceState? EnterExisting(ulong id, string character, string? league, bool solo,
        ushort? expectedArea, string? soloIdentity, IReadOnlyCollection<string>? party, bool checkVisibility, out bool atCapacity)
    {
        lock (_lock)
        {
            Prune();
            atCapacity = false;
            if (!_instances.TryGetValue(id, out var inst) || (expectedArea is { } area && inst.AreaHash != area)
                || !CanEnter(inst, soloIdentity ?? character, league, solo)) return null;
            if (checkVisibility && !VisibleTo(inst, character, party)) return null;
            atCapacity = AtCapacity(inst, character);
            return atCapacity ? null : Join(inst, character);
        }
    }

    /// <summary>Whether <paramref name="id"/> is a live instance enterable in <paramref name="league"/> (matching
    /// <paramref name="expectedArea"/> when non-zero, and respecting SSF ownership), independently of chooser visibility.</summary>
    public bool Exists(ulong id, ushort expectedArea = 0, string? character = null, string? league = null, bool solo = false,
        string? soloIdentity = null)
    {
        if (id == 0) return false;
        lock (_lock)
        {
            Prune();
            return _instances.TryGetValue(id, out var inst)
                && (expectedArea == 0 || inst.AreaHash == expectedArea)
                && CanEnter(inst, soloIdentity ?? character, league, solo);
        }
    }

    /// <summary>Creates and joins a new instance (chooser "new instance"). For a town this joins the existing one.
    /// <paramref name="seed"/> ≠ 0 is the new instance's seed instead of <see cref="SeedFor"/>'s (dev: capture tours).</summary>
    // Keep the original callable signature for compiled consumers.
    public AreaInstanceState EnterNew(ushort area, string character, string? league = null, bool solo = false, string? soloIdentity = null,
        uint seed = 0) =>
        EnterNew(area, character, league, solo, soloIdentity, seed, false, 0);

    public AreaInstanceState EnterNew(ushort area, string character, string? league, bool solo, string? soloIdentity,
        uint seed, bool singlePlayer) =>
        EnterNew(area, character, league, solo, soloIdentity, seed, singlePlayer, 0);

    /// <summary><see cref="EnterNew(ushort, string, string?, bool, string?, uint)"/>; <paramref name="holds"/> ≠ 0: the
    /// new instance holds that live non-town instance of the same league (<see cref="AreaInstanceState.Holds"/>);
    /// otherwise nothing is held.</summary>
    public AreaInstanceState EnterNew(ushort area, string character, string? league, bool solo, string? soloIdentity,
        uint seed, ulong holds) =>
        EnterNew(area, character, league, solo, soloIdentity, seed, false, holds);

    public AreaInstanceState EnterNew(ushort area, string character, string? league, bool solo, string? soloIdentity,
        uint seed, bool singlePlayer, ulong holds)
    {
        lock (_lock)
        {
            Prune();
            if (IsTown(area)) return Join(TownLocked(area, league), character);
            ulong held = holds != 0 && _instances.TryGetValue(holds, out var h) && !h.IsTown && h.League == LeagueKey(league) ? holds : 0;
            return Join(CreateLocked(area, league, solo ? soloIdentity ?? character : null, seed,
                PersonalAreas.Contains(area) ? character : null, creator: character, singlePlayer: singlePlayer, holds: held), character);
        }
    }

    public void Leave(ulong id, string character)
    {
        lock (_lock)
        {
            if (!_instances.TryGetValue(id, out var inst)) return;
            inst.Players.Remove(character);
            if (inst.Players.Count == 0) inst.EmptySince = _clock.GetUtcNow();
        }
    }

    /// <summary>Every player leaves every instance, which starts the expiry of the ones they were in: a Gateway that
    /// restarted lost its connections without sending "leave". Returns how many players were removed.</summary>
    public int LeaveAll()
    {
        lock (_lock)
        {
            var now = _clock.GetUtcNow();
            int removed = 0;
            foreach (var inst in _instances.Values.Where(i => i.Players.Count > 0))
            {
                removed += inst.Players.Count;
                inst.Players.Clear();
                inst.EmptySince = now;
            }
            return removed;
        }
    }

    /// <summary>Live instances of an area, newest first.</summary>
    public IReadOnlyList<AreaInstanceState> List(ushort area, string? character = null, string? league = null, bool solo = false,
        string? soloIdentity = null) =>
        List(area, character, league, solo, soloIdentity, party: null);

    /// <summary>Live instances of an area visible to <paramref name="character"/> and <paramref name="party"/>, newest first.</summary>
    public IReadOnlyList<AreaInstanceState> List(ushort area, string? character, string? league, bool solo,
        string? soloIdentity, IReadOnlyCollection<string>? party)
    {
        lock (_lock)
        {
            Prune();
            return [.. _instances.Values.Where(i => i.AreaHash == area && CanEnter(i, soloIdentity ?? character, league, solo)
                    && VisibleTo(i, character, party))
                .OrderByDescending(i => i.Created)];
        }
    }

    /// <summary>The instance chooser shows a character its own instances, its party's instances, and instances occupied
    /// by the character or its party, as the official servers' instance manager does: another character's instance
    /// (a hideout, a campaign area someone else opened) is never listed, so a stranger cannot pick it. An instance made
    /// before the creator was recorded stays visible.</summary>
    private static bool VisibleTo(AreaInstanceState inst, string? character, IReadOnlyCollection<string>? party)
    {
        // Without an identity (an internal listing) nothing is filtered.
        if (inst.IsTown || character is null) return true;
        string? owner = inst.Owner ?? inst.Creator;
        if (owner is null) return true;
        if (SaveNameComparer.Instance.Equals(owner, character)) return true;
        if (inst.Players.Contains(character)) return true;
        if (party is not null)
        {
            foreach (var member in party)
            {
                if (SaveNameComparer.Instance.Equals(member, owner) || inst.Players.Contains(member))
                    return true;
            }
        }
        return false;
    }

    /// <summary>How long until an instance expires: the full <see cref="Lifetime"/> while someone is in it, and no less
    /// than the instances that hold it.</summary>
    public TimeSpan TimeLeft(AreaInstanceState inst)
    {
        lock (_lock)
        {
            var left = TimeLeftLocked(inst, _clock.GetUtcNow());
            return left > TimeSpan.Zero ? left : TimeSpan.Zero;
        }
    }

    private TimeSpan TimeLeftLocked(AreaInstanceState inst, DateTimeOffset now)
    {
        if (inst.EmptySince is not { } t) return Lifetime;
        var left = Lifetime - (now - t);
        if (_holderCount == 0 || left >= Lifetime) return left;
        // A holder is always newer than what it holds, so this ends.
        foreach (var holder in _instances.Values)
            if (holder.Holds == inst.Id && holder.Id > inst.Id && TimeLeftLocked(holder, now) is var h && h > left) left = h;
        return left;
    }

    public AreaInstanceState? Get(ulong id)
    {
        lock (_lock) return _instances.GetValueOrDefault(id);
    }

    private static string LeagueKey(string? league) => string.IsNullOrWhiteSpace(league) ? "STANDARD" : league.Trim().ToUpperInvariant();

    private static bool CanEnter(AreaInstanceState inst, string? character, string? league, bool solo) =>
        inst.League == LeagueKey(league) && (inst.IsTown
            || (solo ? string.Equals(inst.SoloOwner, character, StringComparison.OrdinalIgnoreCase)
                : inst.SoloOwner is null));

    private static bool AtCapacity(AreaInstanceState inst, string character) =>
        inst.SinglePlayer && inst.Players.Count > 0 && !inst.Players.Contains(character);

    private AreaInstanceState TownLocked(ushort area, string? league) =>
        _instances.Values.FirstOrDefault(i => i.AreaHash == area && i.League == LeagueKey(league)) ?? CreateLocked(area, league);

    private AreaInstanceState CreateLocked(ushort area, string? league, string? soloOwner = null, uint requested = 0, string? owner = null,
        string? creator = null, bool singlePlayer = false, ulong holds = 0)
    {
        bool town = IsTown(area);
        // Towns use seed 1 (their layout is fixed anyway); other areas the requested seed, else SeedFor's, else random.
        uint seed = town ? 1u : requested != 0 ? requested : SeedFor?.Invoke(area) ?? (uint)Random.Shared.Next(1, int.MaxValue);
        ulong effectiveHolds = town ? 0 : holds;
        var inst = new AreaInstanceState(_nextId++, area, town, seed, _clock.GetUtcNow(), LeagueKey(league), soloOwner)
        { Owner = owner, Creator = creator, SinglePlayer = singlePlayer, Holds = effectiveHolds };
        _instances[inst.Id] = inst;
        if (effectiveHolds != 0) _holderCount++;
        return inst;
    }

    private AreaInstanceState Join(AreaInstanceState inst, string character)
    {
        // A character is in one instance at a time.
        foreach (var other in _instances.Values)
            if (other != inst && other.Players.Remove(character) && other.Players.Count == 0) other.EmptySince = _clock.GetUtcNow();
        inst.Players.Add(character);
        inst.EmptySince = null;
        _last[(character, inst.League, inst.AreaHash)] = inst.Id;
        return inst;
    }

    private void Prune()
    {
        if (_instances.Count == 0) return;
        var now = _clock.GetUtcNow();
        HashSet<ulong>? gone = null;
        foreach (var inst in _instances.Values)
            if (inst.EmptySince is { } t && now - t >= Lifetime)
                (gone ??= []).Add(inst.Id);
        if (gone is null) return;
        // An instance held by one that stays, stays too (and then keeps what it holds).
        if (_holderCount > 0)
        {
            for (bool kept = true; kept && gone.Count > 0;)
            {
                kept = false;
                foreach (var holder in _instances.Values)
                    if (holder.Holds != 0 && !gone.Contains(holder.Id) && gone.Remove(holder.Holds)) kept = true;
            }
        }
        foreach (var id in gone)
        {
            if (_instances.Remove(id, out var removed) && removed.Holds != 0) _holderCount--;
            foreach (var key in _last.Where(kv => kv.Value == id).Select(kv => kv.Key).ToList()) _last.Remove(key);
        }
    }
}

public sealed class AreaInstanceState(ulong id, ushort areaHash, bool isTown, uint seed, DateTimeOffset created,
    string league = "STANDARD", string? soloOwner = null)
{
    public ulong Id { get; } = id;
    public ushort AreaHash { get; } = areaHash;
    public bool IsTown { get; } = isTown;
    public uint Seed { get; } = seed;
    public DateTimeOffset Created { get; } = created;
    /// <summary>Canonical full league identity: Hardcore, SSF and form variants are separate economies.</summary>
    public string League { get; } = league;
    /// <summary>SSF non-town instances are private to this character, including after leaving and re-entering.</summary>
    public string? SoloOwner { get; } = soloOwner;
    public string? Owner { get; init; }
    /// <summary>Allows only one character in this map at a time, independent of its league's SSF settings.</summary>
    public bool SinglePlayer { get; init; }
    /// <summary>The character that created the instance (the chooser lists an instance to its creator and party only).</summary>
    public string? Creator { get; init; }
    /// <summary>When the last player left (expiry starts), or null while someone is in it.</summary>
    public DateTimeOffset? EmptySince { get; internal set; }
    /// <summary>The instance this one holds, 0 for none: it does not expire while this one is live, so a player who
    /// left it for this one can come back to it. Set when this one is created (<see cref="InstanceRegistry.EnterNew"/>).</summary>
    public ulong Holds { get; init; }
    public HashSet<string> Players { get; } = new(SaveNameComparer.Instance);
}
