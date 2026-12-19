/// <summary>Native <c>Cart</c> component (<c>ComponentId.Cart = 0</c>, <c>0x141e15b70</c>).</summary>
public sealed class CartComponent : Component
{
    public override ComponentId TypeId => ComponentId.Cart;
    public bool Moving { get; set; }
    public float Speed { get; set; }
}

/// <summary>Native <c>Sector</c> component (<c>ComponentId.Sector = 1</c>, <c>0x141e3c810</c>, <c>0x141e3cec0</c>).</summary>
public sealed class SectorComponent(string sectorId = "", ushort sectorHash = 0) : Component
{
    public override ComponentId TypeId => ComponentId.Sector;
    public string SectorId { get; set; } = sectorId;
    public ushort SectorHash { get; set; } = sectorHash;
}

/// <summary>Native <c>SectorEvents</c> component (<c>ComponentId.SectorEvents = 2</c>, <c>0x141e3d320</c>).</summary>
public sealed class SectorEventsComponent : Component
{
    public override ComponentId TypeId => ComponentId.SectorEvents;
    public Action<Entity, Entity>? OnEntityEntered;
    public Action<Entity, Entity>? OnEntityLeft;
}

/// <summary>Native <c>BeamController</c> component (<c>ComponentId.BeamController = 3</c>, <c>0x141e106d0</c>).</summary>
public sealed class BeamControllerComponent : Component
{
    public override ComponentId TypeId => ComponentId.BeamController;
    public List<uint> BeamEntityIds { get; } = [];
}

/// <summary>Native <c>Magnetic</c> component (<c>ComponentId.Magnetic = 4</c>, <c>0x141e73910</c>).</summary>
public sealed class MagneticComponent(float radius = 0f, float force = 0f) : Component
{
    public override ComponentId TypeId => ComponentId.Magnetic;
    public float Radius { get; set; } = radius;
    public float Force { get; set; } = force;
}

/// <summary>Native <c>Animated</c> component (<c>ComponentId.Animated = 5</c>, <c>0x141e59070</c>, <c>0x141e5afd0</c>).</summary>
public sealed class AnimatedComponent(string? animatedObjectPath = null) : Component
{
    public override ComponentId TypeId => ComponentId.Animated;
    public string? AnimatedObjectPath { get; set; } = animatedObjectPath;
    public uint AnimationFlags { get; set; }
    public uint CurrentClipId { get; set; }
}

/// <summary>Native <c>DelveLight</c> component (<c>ComponentId.DelveLight = 6</c>, <c>0x141e1ae50</c>).</summary>
public sealed class DelveLightComponent(float radius = 0f, float duration = 0f) : Component
{
    public override ComponentId TypeId => ComponentId.DelveLight;
    public override bool TicksPerFrame => true;
    public float Radius { get; set; } = radius;
    public float TimeLeft { get; set; } = duration;

    public override void Update(float dt)
    {
        if (TimeLeft <= 0f || float.IsPositiveInfinity(TimeLeft)) return;
        TimeLeft -= dt;
        if (TimeLeft <= 0f) { TimeLeft = 0f; Owner.Destroy(); }
    }
}

/// <summary>Native <c>DelveNode</c> component (<c>ComponentId.DelveNode = 7</c>, <c>0x141e1c170</c>).</summary>
public sealed class DelveNodeComponent(uint nodeId = 0) : Component
{
    public override ComponentId TypeId => ComponentId.DelveNode;
    public uint NodeId { get; set; } = nodeId;
    public bool Active { get; set; }
}

/// <summary>Native <c>Inventories</c> component (<c>ComponentId.Inventories = 10</c>, <c>0x141e22270</c>, <c>0x141e22490</c>).</summary>
public sealed class InventoriesComponent(Player? session = null) : Component
{
    public override ComponentId TypeId => ComponentId.Inventories;
    public Player? Session { get; set; } = session;
    public PlayerInventories? PlayerInventories { get; set; }
}

/// <summary>Native <c>BaseEvents</c> component (<c>ComponentId.BaseEvents = 24</c>, <c>0x141e627c0</c>).</summary>
public sealed class BaseEventsComponent : Component
{
    public override ComponentId TypeId => ComponentId.BaseEvents;
    public uint EventMask { get; set; }
}

/// <summary>Native <c>Pointer</c> component (<c>ComponentId.Pointer = 32</c>, <c>0x141e2f5f0</c>, <c>0x141e2fa00</c>).</summary>
public sealed class PointerComponent(uint targetEntityId = 0) : Component
{
    public override ComponentId TypeId => ComponentId.Pointer;
    public uint TargetEntityId { get; set; } = targetEntityId;
}

/// <summary>Native <c>Beam</c> component (<c>ComponentId.Beam = 33</c>, <c>0x141e649e0</c>).</summary>
public sealed class BeamComponent(uint sourceEntityId = 0, uint targetEntityId = 0) : Component
{
    public override ComponentId TypeId => ComponentId.Beam;
    public uint SourceEntityId { get; set; } = sourceEntityId;
    public uint TargetEntityId { get; set; } = targetEntityId;
    public int StartX { get; set; }
    public int StartY { get; set; }
    public int EndX { get; set; }
    public int EndY { get; set; }
    public bool Active { get; set; } = true;
}

/// <summary>Native <c>LabyrinthTrigger</c> component (<c>ComponentId.LabyrinthTrigger = 36</c>, <c>0x141e6c4a0</c>).</summary>
public sealed class LabyrinthTriggerComponent(int triggerId = 0) : Component
{
    public override ComponentId TypeId => ComponentId.LabyrinthTrigger;
    public int TriggerId { get; set; } = triggerId;
    public bool Activated { get; set; }
}

/// <summary>Native <c>Monolith</c> component (<c>ComponentId.Monolith = 37</c>, <c>0x141e75d90</c>).</summary>
public sealed class MonolithComponent : Component
{
    public override ComponentId TypeId => ComponentId.Monolith;
    public byte Stage { get; set; }
    public bool Open { get; set; }
    public IReadOnlyList<string> EssenceIds { get; set; } = [];
}

/// <summary>Native <c>Preload</c> component (<c>ComponentId.Preload = 40</c>, <c>0x141e3aa00</c>).</summary>
public sealed class PreloadComponent : Component
{
    public override ComponentId TypeId => ComponentId.Preload;
    public List<string> MetadataPaths { get; } = [];
}

/// <summary>Native <c>BlightTower</c> component (<c>ComponentId.BlightTower = 41</c>, <c>0x141ea9100</c>).</summary>
public sealed class BlightTowerComponent(int towerRow = 0, byte tier = 1) : Component
{
    public override ComponentId TypeId => ComponentId.BlightTower;
    public int TowerRow { get; set; } = towerRow;
    public byte Tier { get; set; } = tier;
    public bool Active { get; set; } = true;
}

/// <summary>Native <c>PlayerClass</c> component (<c>ComponentId.PlayerClass = 42</c>, <c>0x141e2f000</c>).</summary>
public sealed class PlayerClassComponent(byte classRow = 0, AscendancyIdentity? ascendancy = null) : Component
{
    public override ComponentId TypeId => ComponentId.PlayerClass;
    public byte ClassRow { get; set; } = classRow;
    public AscendancyIdentity? Ascendancy { get; set; } = ascendancy;
}

/// <summary>Native <c>HarvestWorldObject</c> component (<c>ComponentId.HarvestWorldObject = 44</c>, <c>0x141eb0ad0</c>).</summary>
public sealed class HarvestWorldObjectComponent(string objectId = "") : Component
{
    public override ComponentId TypeId => ComponentId.HarvestWorldObject;
    public string ObjectId { get; set; } = objectId;
    public bool Ready { get; set; }
}

/// <summary>Native <c>HeistRewardDisplay</c> component (<c>ComponentId.HeistRewardDisplay = 45</c>, <c>0x141eb3ec0</c>).</summary>
public sealed class HeistRewardDisplayComponent(object? rewardItem = null) : Component
{
    public override ComponentId TypeId => ComponentId.HeistRewardDisplay;
    public object? RewardItem { get; set; } = rewardItem;
    public bool Claimed { get; set; }
}

/// <summary>Native <c>ItemDisplayCase</c> component (<c>ComponentId.ItemDisplayCase = 46</c>, <c>0x141e6bc20</c>).</summary>
public sealed class ItemDisplayCaseComponent(object? displayItem = null) : Component
{
    public override ComponentId TypeId => ComponentId.ItemDisplayCase;
    public object? DisplayItem { get; set; } = displayItem;
}

/// <summary>Native <c>Mercenary</c> component (<c>ComponentId.Mercenary = 47</c>, <c>0x141e749d0</c>, <c>0x141e74ae0</c>).</summary>
public sealed class MercenaryComponent(int buildRow = 0) : Component
{
    public override ComponentId TypeId => ComponentId.Mercenary;
    public int MercenaryBuildRow { get; set; } = buildRow;
    public bool Hired { get; set; }
}
