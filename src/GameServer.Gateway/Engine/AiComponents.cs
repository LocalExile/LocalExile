/// <summary>
/// 1:1 port of Path of Exile's native <c>PetAi</c> component (<c>ComponentId.PetAi = 39</c>,
/// <c>0x141e82e90</c>, <c>0x141e83310</c>): resolves its owner via <see cref="EntityManager.FindById(uint)"/>
/// and follows/leashes to the owner on world ticks.
/// </summary>
public sealed class PetAiComponent : Component
{
    public override ComponentId TypeId => ComponentId.PetAi;
    public override bool TicksPerFrame => true;

    public uint OwnerEntityId { get; set; }
    public Entity? ResolvedOwner { get; private set; }
    public Action<Entity, Entity, float>? OnFollowTick { get; set; }

    public PetAiComponent(uint ownerEntityId) => OwnerEntityId = ownerEntityId;

    public override void Update(float dt)
    {
        if (OwnerEntityId == 0) return;
        if (ResolvedOwner is null || !ResolvedOwner.IsAliveInWorld)
            ResolvedOwner = World.EntityManager.FindById(OwnerEntityId);
        if (ResolvedOwner is { IsAliveInWorld: true } owner)
            OnFollowTick?.Invoke(Owner, owner, dt);
    }
}

/// <summary>
/// Native-style server-authoritative monster AI component (<c>ComponentId.MonsterAi = 48</c>).
/// Lives directly on every monster <see cref="Entity"/> and ticks directly inside <see cref="World.Update"/> when
/// the entity is in the wake zone — eliminating legacy <c>AreaAiScheduler</c> dictionary/priority-queue churn and
/// per-connection AI loops.
/// </summary>
public sealed class MonsterAiComponent : Component
{
    public override ComponentId TypeId => ComponentId.MonsterAi;
    public override bool TicksPerFrame => true;

    /// <summary>Next world time (seconds) when this monster's AI brain is due to think (LOD cadence).</summary>
    public double NextThinkAt { get; set; }

    /// <summary>Monotonic stamp recording the last world frame on which this AI thought.</summary>
    public long LastThoughtFrame { get; set; }

    /// <summary>Core monster AI targeting/aggro/leash/wake state owned directly by this MonsterAi component.</summary>
    public bool Aggro;
    public bool Asleep;
    public Player? Target;
    public Player? LastHitBy;
    public bool Fleeing;
    public (int X, int Y)? FleeTo;
    public (int X, int Y) SpawnAnchor;
    public bool ReturningHome;
    public double NextBackoffAt = double.NegativeInfinity;
    public double ScheduledEmergeAt = double.NaN;

    /// <summary>Opaque brain payload attached by the game AI rules (<c>MonsterBrain</c>).</summary>
    public object? Brain { get; set; }

    /// <summary>Optional think callback invoked when <see cref="World.Time"/> reaches <see cref="NextThinkAt"/>.</summary>
    public Action<Entity, double>? ThinkHandler { get; set; }

    public bool IsDue(double now) => NextThinkAt <= now;

    public void Defer(double now) => NextThinkAt = now;

    public override void Update(float dt)
    {
        if (ThinkHandler is null) return;
        if (Owner.MonsterComp is { Body: { Dead: true } or { Life: 0 } }) return;
        double now = World.Time;
        if (NextThinkAt > now) return;
        LastThoughtFrame = World.Frame;
        ThinkHandler(Owner, now);
    }

    public override void OnDestroy()
    {
        ThinkHandler = null;
        Brain = null;
    }
}
