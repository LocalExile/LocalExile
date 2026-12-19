/// <summary>
/// Native Path of Exile 3.29.3c component type IDs matching the client's static component registry
/// (<c>0x142fe6f10</c>, <c>Agents/docs/re/components.md</c>), plus server-authoritative <see cref="MonsterAi"/>.
/// </summary>
public enum ComponentId : byte
{
    Cart = 0,
    Sector = 1,
    SectorEvents = 2,
    BeamController = 3,
    Magnetic = 4,
    Animated = 5,
    DelveLight = 6,
    DelveNode = 7,
    AreaTransition = 8,
    Chest = 9,
    Inventories = 10,
    Life = 11,
    Buffs = 12,
    ObjectMagicProperties = 13,
    Pathfinding = 14,
    Movement = 15,
    Player = 16,
    DiesAfterTime = 17,
    Positioned = 18,
    Stats = 19,
    WorldItem = 20,
    NPC = 21,
    LimitedLifespan = 22,
    Transitionable = 23,
    BaseEvents = 24,
    TriggerableBlockage = 25,
    Monster = 26,
    Projectile = 27,
    Portal = 28,
    Shrine = 29,
    MinimapIcon = 30,
    HideoutDoodad = 31,
    Pointer = 32,
    Beam = 33,
    GroundEffect = 34,
    Actor = 35,
    LabyrinthTrigger = 36,
    Monolith = 37,
    PetAi = 39,
    Preload = 40,
    BlightTower = 41,
    PlayerClass = 42,
    ProximityTrigger = 43,
    HarvestWorldObject = 44,
    HeistRewardDisplay = 45,
    ItemDisplayCase = 46,
    Mercenary = 47,

    /// <summary>Server-authoritative monster AI component (absent from retail client binary).</summary>
    MonsterAi = 48,

    /// <summary>Total fixed component slot count for O(1) per-entity array indexing.</summary>
    Count = 49,
}

/// <summary>
/// Base class for every entity component, mirroring Path of Exile's native <c>Component</c> vtable layout:
/// <list type="bullet">
/// <item><c>+0x08</c> <see cref="Owner"/> (<c>Entity*</c>)</item>
/// <item>vtable slot 2 (<c>+0x10</c>) <see cref="OnPreInit"/></item>
/// <item>vtable slot 1 (<c>+0x08</c>) <see cref="OnInit"/></item>
/// <item>vtable slot 3 (<c>+0x18</c>) <see cref="OnPostInit"/></item>
/// <item>vtable slot 8 (<c>+0x40</c>) <see cref="Update"/></item>
/// <item>vtable slot 12 (<c>+0x60</c>) <see cref="TypeId"/></item>
/// <item>vtable slot 13 (<c>+0x68</c>) <see cref="OnDestroy"/></item>
/// </list>
/// </summary>
public abstract class Component
{
    /// <summary>The <see cref="Entity"/> owning this component (<c>Component + 0x08</c>).</summary>
    public Entity Owner { get; internal set; } = null!;

    /// <summary>The <see cref="World"/> the owning entity belongs to (<c>Entity + 0x78</c>).</summary>
    public World World => Owner.World;

    /// <summary>Native PoE component type ID (<c>vtable + 0x60</c>).</summary>
    public abstract ComponentId TypeId { get; }

    /// <summary>
    /// True when this component requires per-frame <see cref="Update(float)"/> calls during
    /// <see cref="Entity.Update(float)"/>. Static/passive components return <c>false</c> to avoid virtual dispatch.
    /// </summary>
    public virtual bool TicksPerFrame => false;

    /// <summary>vtable slot 2 (<c>+0x10</c>): called before component state setup/deserialization.</summary>
    public virtual void OnPreInit() { }

    /// <summary>vtable slot 1 (<c>+0x08</c>): first pass of <see cref="Entity.PostCreate"/> (<c>0x141ec4cd0</c>).</summary>
    public virtual void OnInit() { }

    /// <summary>vtable slot 3 (<c>+0x18</c>): second pass of <see cref="Entity.PostCreate"/> after all sibling components initialized.</summary>
    public virtual void OnPostInit() { }

    /// <summary>vtable slot 8 (<c>+0x40</c>): stepped synchronously once per 30 Hz world frame.</summary>
    public virtual void Update(float dt) { }

    /// <summary>vtable slot 13 (<c>+0x68</c>): called during <see cref="EntityManager.RemoveEntity"/> (<c>0x141ec6a70</c>).</summary>
    public virtual void OnDestroy() { }

    /// <summary>Invoked when <see cref="StatsComponent"/> notifies subscribed components of changed stat IDs.</summary>
    public virtual void OnStatsChanged(ReadOnlySpan<uint> changedStats) { }
}
