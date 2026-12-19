using GameServer.Core.Protocol.Instance;

/// <summary>
/// Native <c>Player</c> component (<c>ComponentId.Player = 16</c>, <c>0x141e83bb0</c>): binds a session <see cref="Player"/>
/// directly to its authoritative <see cref="Entity"/> in <see cref="World"/>.
/// </summary>
public sealed class PlayerComponent(Player session) : Component
{
    public override ComponentId TypeId => ComponentId.Player;
    public Player Session { get; } = session;
}

/// <summary>
/// Native <c>Monster</c> component (<c>ComponentId.Monster = 26</c>, <c>0x141e76390</c>): binds a
/// <see cref="SpawnedMonster"/> directly to its authoritative <see cref="Entity"/> in <see cref="World"/>.
/// </summary>
public sealed class MonsterComponent(SpawnedMonster body) : Component
{
    public override ComponentId TypeId => ComponentId.Monster;
    public SpawnedMonster Body { get; } = body;
}

/// <summary>
/// Native <c>NPC</c> component (<c>ComponentId.NPC = 21</c>, <c>0x141e7b450</c>): binds a <see cref="SpawnedNpc"/>
/// directly to its authoritative <see cref="Entity"/> in <see cref="World"/>.
/// </summary>
public sealed class NpcComponent(SpawnedNpc npc) : Component
{
    public override ComponentId TypeId => ComponentId.NPC;
    public SpawnedNpc Npc { get; } = npc;
}

/// <summary>
/// Native <c>ObjectMagicProperties</c> component (<c>ComponentId.ObjectMagicProperties = 13</c>, <c>0x141e7dcb0</c>,
/// <c>0x141e7e080</c>): single source of truth for monster/object rarity, <see cref="MonsterModSet"/>, and mod stats.
/// </summary>
public sealed class ObjectMagicPropertiesComponent : Component
{
    public override ComponentId TypeId => ComponentId.ObjectMagicProperties;
    public MonsterRarity Rarity { get; set; }
    public MonsterModSet ModSet { get; set; } = MonsterModSet.None;
    public IReadOnlyList<string> ModIds { get; set; } = [];
    public StatsMap? ModStats { get; set; }
}

/// <summary>Native <c>Transitionable</c> component (<c>ComponentId.Transitionable = 23</c>, <c>0x141e45a00</c>).</summary>
public sealed class TransitionableComponent(byte initialState = 0) : Component
{
    public override ComponentId TypeId => ComponentId.Transitionable;
    public byte Flag1 { get; set; } = initialState;
}

/// <summary>Native <c>Portal</c> component (<c>ComponentId.Portal = 28</c>, <c>0x141e30000</c>).</summary>
public sealed class PortalComponent(string destinationAreaId, uint ownerPlayerId = 0) : Component
{
    public override ComponentId TypeId => ComponentId.Portal;
    public string DestinationAreaId { get; set; } = destinationAreaId;
    public uint OwnerPlayerId { get; set; } = ownerPlayerId;
}

/// <summary>Native <c>Shrine</c> component (<c>ComponentId.Shrine = 29</c>, <c>0x141e3dd80</c>).</summary>
public sealed class ShrineComponent(int shrineRow) : Component
{
    public override ComponentId TypeId => ComponentId.Shrine;
    public int ShrineRow { get; } = shrineRow;
    public bool Claimed { get; set; }
}

/// <summary>Native <c>Chest</c> component (<c>ComponentId.Chest = 9</c>, <c>0x141e16c50</c>).</summary>
public sealed class ChestComponent(string chestId) : Component
{
    public override ComponentId TypeId => ComponentId.Chest;
    public string ChestId { get; } = chestId;
    public bool Opened { get; set; }
    public bool Locked { get; set; }
}

/// <summary>Native <c>AreaTransition</c> component (<c>ComponentId.AreaTransition = 8</c>, <c>0x141e5f720</c>).</summary>
public sealed class AreaTransitionComponent(ushort destinationAreaHash, byte transitionType = 0) : Component
{
    public override ComponentId TypeId => ComponentId.AreaTransition;
    public ushort DestinationAreaHash { get; } = destinationAreaHash;
    public byte TransitionType { get; } = transitionType;
}

/// <summary>Native <c>WorldItem</c> component (<c>ComponentId.WorldItem = 20</c>, <c>0x141ea75e0</c>).</summary>
public sealed class WorldItemComponent(object item) : Component
{
    public override ComponentId TypeId => ComponentId.WorldItem;
    public object Item { get; } = item;
}

/// <summary>Native <c>TriggerableBlockage</c> component (<c>ComponentId.TriggerableBlockage = 25</c>, <c>0x141e46710</c>).</summary>
public sealed class TriggerableBlockageComponent(bool closed = true) : Component
{
    public override ComponentId TypeId => ComponentId.TriggerableBlockage;
    public bool IsClosed { get; set; } = closed;
}

/// <summary>Native <c>MinimapIcon</c> component (<c>ComponentId.MinimapIcon = 30</c>, <c>0x141e74b80</c>).</summary>
public sealed class MinimapIconComponent(string iconId, bool hidden = false) : Component
{
    public override ComponentId TypeId => ComponentId.MinimapIcon;
    public string IconId { get; set; } = iconId;
    public bool IsHidden { get; set; } = hidden;
}

/// <summary>Native <c>HideoutDoodad</c> component (<c>ComponentId.HideoutDoodad = 31</c>, <c>0x141e1eca0</c>).</summary>
public sealed class HideoutDoodadComponent(HideoutCatalog.Doodad doodad) : Component
{
    public override ComponentId TypeId => ComponentId.HideoutDoodad;
    public HideoutCatalog.Doodad Doodad { get; set; } = doodad;
}
