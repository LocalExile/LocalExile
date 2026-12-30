/// <summary>
/// An area instance's own world: its area (GameArea: its monsters), its clock and its object ids, the same for every
/// connection in it. No monster belongs to a player: whoever comes, goes or comes back, the area keeps them as they are.
/// </summary>
public sealed class InstanceWorld
{
    readonly Func<bool>? _isEmpty;

    public InstanceWorld(Func<bool>? isEmpty = null) => _isEmpty = isEmpty;

    /// <summary>Module-owned static scene snapshots that survive rule reloads, keyed by their owner and placement.</summary>
    public readonly Dictionary<string, (uint Id, string Type, GameServer.Core.Protocol.Instance.QuestObject Object)> SceneObjects = new(StringComparer.Ordinal);
    /// <summary>The instance's area: its monsters and everything its frame owns. Seeded by the first player who comes.</summary>
    public GameArea Area => Frames.Area ?? Frames.World();

    // Numbered boss-room points survive host handoff and a return to a kept instance.
    public readonly Dictionary<string, (int X, int Y)> LaterFormPoints = new(StringComparer.Ordinal);


    /// <summary>Monsters of the area placed far from every player: the instance's, counted and saved with it, but not
    /// created yet, so they are on no client and nothing acts on them. One is created, as a kept monster is, when a
    /// player comes near. In the area's frame.</summary>
    public readonly List<SavedMonster> HeldBackMonsters = [];


    /// <summary>The instance's game time: walks, cooldowns and timers of everyone in it. Pausing stops it, so a connection
    /// pauses only when it is alone here (Connection.SetPaused).</summary>
    public readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();

    /// <summary>The instance's frames: one driver ends every connection's frames and steps every connection's loops on the
    /// Clock's grid, while someone is here (AreaFrames).</summary>
    public AreaFrames Frames => Volatile.Read(ref frames)
        ?? LazyInitializer.EnsureInitialized(ref frames, () => new AreaFrames(() => Clock, TrimIdle));
    AreaFrames? frames;

    /// <summary>While the area steps its walkers (one pass of the area's movement, in the area's frame): what stands in
    /// each walker's way in that pass, so a walk that searches again mid-pass sees the same bodies. Null between passes.</summary>
    public Func<uint, IReadOnlyList<GameServer.Core.World.ClientPathfinder.Blocker>>? AreaBodies;

    /// <summary>The connection whose Escape menu stopped the Clock (Connection.SetPaused), until its pause ends. Under the
    /// Monsters lock.</summary>
    public Player? PausedBy;
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<InstanceWorld,
        System.Collections.Concurrent.ConcurrentDictionary<string, byte>> ModulePauses = new();

    /// <summary>Named holds on this world's clock, independent of a connection's Escape menu.</summary>
    public bool HasModulePause => ModulePauses.TryGetValue(this, out var owners) && !owners.IsEmpty;

    public void SetModulePauseHold(string owner, bool held)
    {
        if (held) ModulePauses.GetValue(this, static _ => new(1, 1, StringComparer.Ordinal))[owner] = 0;
        else if (ModulePauses.TryGetValue(this, out var owners)) owners.TryRemove(owner, out _);
    }

    /// <summary>Server objects of the instance (effects, projectiles, stashes, minions): ids unique to all its clients, from
    /// 0x04000000. A client numbers the objects it makes itself (its predicted projectiles: a wand's bolt) from 0x3000:
    /// the server's from there too met them once its monsters took ids of their own (0x08000000 on) and its count stayed
    /// low, so a server bolt or explosion came with an id the client's own bolt had, entered its wake zone a second time
    /// ("ObjectInWakeZone was called on an object 12290 (Metadata/Projectiles/WandProjectile) that was already in the
    /// wake zone"), broke its object list and crashed it (live 2026-11-05). Above the player (0x1000), the lockstep tick
    /// order (ascending ids: LivingCollision.StepFrames) is kept.</summary>
    public uint NextObjectId = 0x04000000;
    public uint TakeObjectId() => Interlocked.Increment(ref NextObjectId) - 1;


    // The instance's monsters have ids of their own, the same on every client, below 0x40000000: the client itself puts
    // an object of 0x40000000 or above in its wake zone, and the server's 0x1a9 then found it there ("ObjectInWakeZone ...
    // already in the wake zone"), which broke its object list and crashed it (live 2026-11-04).
    uint _nextMonsterId = 0x08000000;
    public uint NewMonsterId() => Interlocked.Increment(ref _nextMonsterId);
    /// <summary>The id the next <see cref="NewMonsterId"/> returns; every one taken so far is below it.</summary>
    public uint NextMonsterId => Volatile.Read(ref _nextMonsterId) + 1;

    /// <summary>How each monster was created: what a client that comes later needs to create it too.</summary>
    public readonly System.Collections.Concurrent.ConcurrentDictionary<uint, SharedMonsterOrigin> MonsterOrigins = new();

    /// <summary>The area's packs were placed (or restored): a later connection places none.</summary>
    public bool Populated;

    /// <summary>The connection placing the instance's packs right now, until it settles them (<see cref="Populated"/>).
    /// A connection that dies or is refused while it populates leaves the packs to the next one, which takes the claim
    /// over: the latch alone would keep the instance with what was placed so far and no encounters for its whole life.</summary>
    public Player? Populating;

    /// <summary>The connection the monsters' walks were last built for: the area's view (AreaFrames.View), whose loops step
    /// them in the area's frame; before the frames start, the first one in.</summary>
    public Player? Runner;

    /// <summary>Releases purely transient runtime caches while this instance has no active connections, without
    /// lazily creating <see cref="AreaFrames"/> or discarding any state needed for clean re-entry.</summary>
    internal void TrimIdle()
    {
        if (_isEmpty is { } isEmpty && !isEmpty()) return;
        if (Volatile.Read(ref frames) is { } current)
            current.TrimIdle(this, _isEmpty);
        else
            AreaBodies = null;
    }

    /// <summary>Releases heavy world state once the owning instance has been evicted and closed.</summary>
    internal void ReleaseOnClose()
    {
        if (Volatile.Read(ref frames) is { } current)
            current.ReleaseOnClose(ClearStateOnClose);
        else
            ClearStateOnClose();
    }

    void ClearStateOnClose()
    {
        Runner = null;
        PausedBy = null;
        Populating = null;
        AreaBodies = null;
        SceneObjects.Clear();
        LaterFormPoints.Clear();
        HeldBackMonsters.Clear();
        HeldBackMonsters.TrimExcess();
        MonsterOrigins.Clear();
    }
}

/// <summary>Monsters lying in wait for a player to come near, besides the buried ones (DormantMonsters), and whether a
/// connection's emerge watch looks for them. In the area's frame. The instance's, so they outlast the player who placed
/// them and a reload of the game's rules: the new rules' watch raises them.</summary>
public sealed class EmergeGround
{
    /// <summary>Lurking monsters by object id: in the instance's monsters, busy until they rise.</summary>
    public readonly HashSet<uint> Lurking = [];
    /// <summary>Whether a connection's watch runs for them.</summary>
    public bool Watching;
}
