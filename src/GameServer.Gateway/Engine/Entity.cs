using System.Runtime.CompilerServices;

/// <summary>
/// An object of a <see cref="World"/>: the wire ID the client knows it by
/// (players <c>0x20000000</c>+, monsters <c>0x08000000</c>+, server objects <c>0x04000000</c>+).
/// </summary>
public readonly record struct EntityId(uint Value) : IComparable<EntityId>
{
    public int CompareTo(EntityId other) => Value.CompareTo(other.Value);
    public override string ToString() => $"0x{Value:x}";
}

/// <summary>
/// Native Path of Exile <c>Entity</c> flags (<c>Entity + 0x8c</c>, <c>0x141ec4a40</c>, <c>0x141ec4f30</c>,
/// <c>0x141ec6a70</c>, <c>0x141ec7350</c>, <c>0x14218af20</c>).
/// </summary>
[Flags]
public enum EntityFlags : uint
{
    None = 0,
    /// <summary><c>Entity+0x8c bit 0</c>: queued for deferred removal in <see cref="EntityManager.FlushPendingDestroy"/>.</summary>
    PendingDestroy = 1 << 0,
    /// <summary><c>Entity+0x8c bit 1</c>: currently inside <see cref="EntityManager.RemoveEntity"/>.</summary>
    Destructing = 1 << 1,
    /// <summary><c>Entity+0x8c bit 2</c>: inside active wake zone (ticked in <see cref="World.Update"/>).</summary>
    InWakeZone = 1 << 2,
    /// <summary><c>Entity+0x8c bit 4</c>: protected from destruction (mirrors <c>0x141ec4f30</c> bit 0x10 guard).</summary>
    CannotDestroy = 1 << 4,
    /// <summary><c>Entity+0x8c bit 5</c>: continues ticking when <see cref="World.IsPaused"/> is true.</summary>
    TickWhenPaused = 1 << 5,
    /// <summary><c>Entity+0x8c bit 6</c>: continues ticking when <see cref="World.IsTimeFrozen"/> is true.</summary>
    TickWhenFrozen = 1 << 6,
    /// <summary><c>Entity+0x8c bit 7</c>: entity represents a player character.</summary>
    IsPlayer = 1 << 7,
    IsMonster = 1 << 8,
    IsNpc = 1 << 9,
    IsProjectile = 1 << 10,
    IsGroundEffect = 1 << 11,
    IsMinion = 1 << 12,
    IsStaticObject = 1 << 13,
    /// <summary>Buried/unemerged monster sitting dormant in <see cref="EntityManager"/> until triggered to rise.</summary>
    Buried = 1 << 14,
}

/// <summary>
/// 1:1 port of Path of Exile's native <c>Entity</c> (<c>0x141ec4a40</c>, <c>0x141ec4cd0</c>, <c>0x141ec4f30</c>,
/// <c>0x14218af20</c>). Every Player, Monster, Minion, NPC, Projectile, GroundEffect, Portal, Shrine, Chest, and
/// WorldItem in a <see cref="World"/> is an <see cref="Entity"/> composed of typed <see cref="Component"/>s with
/// direct O(1) pointers to core components and a per-entity <see cref="EffectManager"/>.
/// </summary>
public sealed class Entity : IHasComponents
{
    /// <summary>Wire object ID (<c>Entity + 0x88</c>).</summary>
    public uint Id { get; }

    /// <summary>O(1) extension component table shared with the owning actor/monster/player.</summary>
    public Components ExtensionComponents { get; internal set; } = new();
    Components IHasComponents.Components => ExtensionComponents;

    /// <summary>Typed wrapper over <see cref="Id"/>.</summary>
    public EntityId EntityId => new(Id);

    /// <summary>Owning <see cref="World"/> (<c>Entity + 0x78</c>).</summary>
    public World World { get; }

    /// <summary>Optional metadata path (e.g. <c>Metadata/Monsters/...</c>, <c>Metadata/Characters/...</c>).</summary>
    public string? MetadataPath { get; set; }

    /// <summary>Lifecycle, wake-zone, pause, and kind flags (<c>Entity + 0x8c</c>).</summary>
    public EntityFlags Flags { get; set; }

    /// <summary>Per-entity timed effect queue (<c>Entity + 0x58</c>, ticked right after components in <c>0x14218af20</c>).</summary>
    public readonly EffectManager Effects = new();

    // Fixed component slot table indexed by (byte)ComponentId for O(1) lookup, plus dense iteration lists.
    readonly Component?[] byId = new Component?[(int)ComponentId.Count];
    readonly List<Component> all = [];
    readonly List<Component> ticking = [];
    bool initialized;

    // Direct O(1) cached pointers for hot core components (mirrors Entity + 0x98 Positioned* etc.).
    public PositionedComponent? Positioned { get; private set; }
    public StatsComponent? Stats { get; private set; }
    public LifeComponent? Life { get; private set; }
    public BuffsComponent? Buffs { get; private set; }
    public ActorComponent? Actor { get; private set; }
    public PathfindingComponent? Pathfinding { get; private set; }
    public MovementComponent? Movement { get; private set; }
    public GroundEffectComponent? GroundEffect { get; private set; }
    public ProjectileComponent? Projectile { get; private set; }
    public DiesAfterTimeComponent? DiesAfterTime { get; private set; }
    public LimitedLifespanComponent? LimitedLifespan { get; private set; }
    public ObjectMagicPropertiesComponent? MagicProperties { get; private set; }
    public PlayerComponent? PlayerComp { get; private set; }
    public MonsterComponent? MonsterComp { get; private set; }
    public NpcComponent? NpcComp { get; private set; }
    public MonsterAiComponent? MonsterAi { get; private set; }
    public PetAiComponent? PetAi { get; private set; }

    public Entity(World world, uint id, EntityFlags flags = EntityFlags.None, string? metadataPath = null)
    {
        World = world;
        Id = id;
        Flags = flags;
        MetadataPath = metadataPath;
    }

    public bool IsPendingDestroy => (Flags & EntityFlags.PendingDestroy) != 0;
    public bool IsDestructing => (Flags & EntityFlags.Destructing) != 0;
    public bool IsAliveInWorld => (Flags & (EntityFlags.PendingDestroy | EntityFlags.Destructing)) == 0;
    public bool InWakeZone => (Flags & EntityFlags.InWakeZone) != 0;

    public IReadOnlyList<Component> Components => all;

    /// <summary>Attaches <paramref name="component"/> to this entity and updates its direct hot pointer.</summary>
    public T AddComponent<T>(T component) where T : Component
    {
        int slot = (int)component.TypeId;
        if (byId[slot] is { } existing)
            RemoveComponentInternal(existing, slot);

        component.Owner = this;
        byId[slot] = component;
        all.Add(component);
        if (component.TicksPerFrame) ticking.Add(component);
        BindDirectPointer(component, attach: true);

        if (initialized)
        {
            component.OnPreInit();
            component.OnInit();
            component.OnPostInit();
        }
        return component;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Component? GetComponent(ComponentId id) => byId[(int)id];

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public T? GetComponent<T>(ComponentId id) where T : Component => byId[(int)id] as T;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool HasComponent(ComponentId id) => byId[(int)id] is not null;

    public bool RemoveComponent(ComponentId id)
    {
        int slot = (int)id;
        if (byId[slot] is not { } existing) return false;
        RemoveComponentInternal(existing, slot);
        return true;
    }

    void RemoveComponentInternal(Component component, int slot)
    {
        component.OnDestroy();
        byId[slot] = null;
        all.Remove(component);
        if (component.TicksPerFrame) ticking.Remove(component);
        BindDirectPointer(component, attach: false);
    }

    /// <summary>
    /// Runs native two-pass initialization across all attached components
    /// (<c>Entity::PostCreate</c>, <c>0x141ec4cd0</c>: <c>OnPreInit</c> → <c>OnInit</c> → <c>OnPostInit</c>).
    /// </summary>
    internal void PostCreate()
    {
        if (initialized) return;
        initialized = true;
        for (int i = 0; i < all.Count; i++) all[i].OnPreInit();
        for (int i = 0; i < all.Count; i++) all[i].OnInit();
        for (int i = 0; i < all.Count; i++) all[i].OnPostInit();
    }

    /// <summary>
    /// Native <c>World::UpdateEntity</c> (<c>0x14218af20</c>): steps every ticking component's <c>Update(dt)</c>
    /// (vtable slot 8) followed by this entity's <see cref="Effects"/> (<c>0x141ee61a0</c>).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void Update(float dt)
    {
        for (int i = 0; i < ticking.Count; i++)
        {
            if (IsPendingDestroy) return;
            ticking[i].Update(dt);
        }
        if (!IsPendingDestroy && Effects.Count > 0)
            Effects.Update(dt);
    }

    /// <summary>
    /// Marks this entity for deferred destruction at the next <see cref="EntityManager.FlushPendingDestroy"/>
    /// (<c>Entity::Destroy</c>, <c>0x141ec4f30</c>). Safe to call from inside component updates.
    /// </summary>
    public void Destroy()
    {
        if ((Flags & EntityFlags.CannotDestroy) != 0) return;
        if ((Flags & EntityFlags.PendingDestroy) != 0) return;
        Flags |= EntityFlags.PendingDestroy;
        World.EntityManager.QueueDestroy(this);
    }

    /// <summary>Internal teardown called by <see cref="EntityManager.RemoveEntity"/> (<c>0x141ec6a70</c>).</summary>
    internal void Teardown()
    {
        Flags |= EntityFlags.Destructing;
        for (int i = 0; i < all.Count; i++)
        {
            all[i].OnDestroy();
            if (ReferenceEquals(all[i].Owner, this))
                all[i].Owner = null!;
        }
        Effects.Clear();
        Positioned?.RemoveFromWorld();
    }

    void BindDirectPointer(Component c, bool attach)
    {
        switch (c.TypeId)
        {
            case ComponentId.Positioned: Positioned = attach ? (PositionedComponent)c : null; break;
            case ComponentId.Stats: Stats = attach ? (StatsComponent)c : null; break;
            case ComponentId.Life: Life = attach ? (LifeComponent)c : null; break;
            case ComponentId.Buffs: Buffs = attach ? (BuffsComponent)c : null; break;
            case ComponentId.Actor: Actor = attach ? (ActorComponent)c : null; break;
            case ComponentId.Pathfinding: Pathfinding = attach ? (PathfindingComponent)c : null; break;
            case ComponentId.Movement: Movement = attach ? (MovementComponent)c : null; break;
            case ComponentId.GroundEffect: GroundEffect = attach ? (GroundEffectComponent)c : null; break;
            case ComponentId.Projectile: Projectile = attach ? (ProjectileComponent)c : null; break;
            case ComponentId.DiesAfterTime: DiesAfterTime = attach ? (DiesAfterTimeComponent)c : null; break;
            case ComponentId.LimitedLifespan: LimitedLifespan = attach ? (LimitedLifespanComponent)c : null; break;
            case ComponentId.ObjectMagicProperties: MagicProperties = attach ? (ObjectMagicPropertiesComponent)c : null; break;
            case ComponentId.Player: PlayerComp = attach ? (PlayerComponent)c : null; break;
            case ComponentId.Monster: MonsterComp = attach ? (MonsterComponent)c : null; break;
            case ComponentId.NPC: NpcComp = attach ? (NpcComponent)c : null; break;
            case ComponentId.MonsterAi: MonsterAi = attach ? (MonsterAiComponent)c : null; break;
            case ComponentId.PetAi: PetAi = attach ? (PetAiComponent)c : null; break;
        }
    }

    public override string ToString() => $"Entity(0x{Id:x}, {Flags})";
}
