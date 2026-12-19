using PlayerWalk = GameServer.Core.World.PlayerWalk;

/// <summary>
/// Native <c>Positioned</c> flags (<c>Positioned + 0x1e5..+0x1e7</c> in <c>0x141e35a50</c>).
/// </summary>
[Flags]
public enum PositionedFlags : uint
{
    None = 0,
    /// <summary><c>+0x1e5 bit 0</c>: excluded from wake-zone group tracking.</summary>
    NoWakeZone = 1 << 0,
    /// <summary><c>+0x1e5 bit 2 (0x04)</c>: ignores terrain collision / phasing step.</summary>
    IgnoreTerrain = 1 << 2,
    /// <summary><c>+0x1e5 bit 5 (0x20)</c>: passes through living bodies / non-blocking.</summary>
    PassThrough = 1 << 5,
    /// <summary><c>+0x1e6 bit 4 (0x10)</c>: ignores terrain height differences.</summary>
    IgnoreHeight = 1 << 12,
    /// <summary><c>+0x1e6 bit 7 (0x80)</c>: single-step / teleport move.</summary>
    SingleStep = 1 << 15,
    /// <summary><c>+0x1e7 bit 1 (0x02)</c>: entity can move even if template marks stationary.</summary>
    CanMove = 1 << 17,
    /// <summary><c>+0x1e7 bit 2 (0x04)</c>: lock world Z during move.</summary>
    LockZ = 1 << 18,
    /// <summary><c>+0x1e7 bit 3 (0x08)</c>: force terrain layer 1.</summary>
    ForceLayer1 = 1 << 19,
}

/// <summary>
/// 1:1 port of Path of Exile's native <c>Positioned</c> component (<c>ComponentId.Positioned = 18</c>,
/// <c>0x141e31ad0</c>, <c>0x141e31ca0</c>, <c>0x141e320e0</c>, <c>0x141e35a50</c>, <c>0x141e38590</c>).
/// Single source of truth for grid/world coordinates, embedded walk interpolator (<c>+0x1e8</c>), body size
/// (<c>+0x1e3</c>), collision rank, reaction, and the intrusive <see cref="SpatialGrid"/> tile/slot token
/// (<c>+0x2c4</c> = <see cref="SpatialGrid.UnlinkedTile"/> when unlinked).
/// </summary>
public sealed class PositionedComponent : Component
{
    public const float WorldPerCell = 250f / 23f; // 10.869565f (exact literal in 0x141e7a870 / 0x141e7b000)

    public override ComponentId TypeId => ComponentId.Positioned;
    public override bool TicksPerFrame => true;

    /// <summary>Current discrete grid X (<c>Positioned + 0x294</c>).</summary>
    public int GridX { get; private set; }

    /// <summary>Current discrete grid Y (<c>Positioned + 0x298</c>).</summary>
    public int GridY { get; private set; }

    /// <summary>Continuous world X coordinate (cell space).</summary>
    public float FloatX { get; set; }

    /// <summary>Continuous world Y coordinate (cell space).</summary>
    public float FloatY { get; set; }

    /// <summary>Facing angle in radians (<c>Positioned + 0x2b0</c>, normalized <c>0..2π</c>).</summary>
    public float Rotation { get; set; }

    /// <summary>Collision body radius in grid cells (<c>Positioned + 0x1e3</c>).</summary>
    public int Size { get; set; }

    /// <summary>Minimum collision radius (<c>Positioned + 0x1e4</c>).</summary>
    public int MinSize { get; set; }

    /// <summary>Terrain walkability layer (<c>Positioned + 0x2c1</c>, <c>0..2</c>).</summary>
    public byte TerrainLayer { get; set; }

    /// <summary>Native flags (<c>Positioned + 0x1e5..+0x1e7</c>).</summary>
    public PositionedFlags Flags { get; set; }

    /// <summary>Spatial grid rank (<c>0</c>=BlockingActor, <c>1</c>=Barrier, <c>2</c>=NonBlocking, <c>3</c>=Static, <c>4</c>=Sector).</summary>
    public byte Rank { get; set; } = SpatialGrid.RankBlockingActor;

    /// <summary>Native reaction byte (<c>0x00</c>=friendly/neutral, <c>0x01</c>=hostile, <c>0x80</c>=friendly-allied).</summary>
    public byte Reaction { get; set; }

    /// <summary>Embedded active walk/step interpolator (single source of truth replacing separate <c>Player.Walk</c> / <c>SpawnedMonster.Walk</c>).</summary>
    public PlayerWalk? Walk { get; set; }

    /// <summary>Optional direct domain object reference cached in <see cref="SpatialGrid.SpatialEntry.Entity"/>.</summary>
    public object? SpatialPayload { get; set; }

    /// <summary>Optional listener invoked when a movement step completes (mirrors <c>Positioned + 0x18</c> listener list registered by <c>Pathfinding</c>, <c>0x141e81340</c>).</summary>
    public Action<Entity>? OnStepCompleted;

    /// <summary>Intrusive 23×23 tile X in <see cref="SpatialGrid"/> (<see cref="SpatialGrid.UnlinkedTile"/> = not in grid).</summary>
    internal int GridTileX = SpatialGrid.UnlinkedTile;

    /// <summary>Intrusive 23×23 tile Y in <see cref="SpatialGrid"/>.</summary>
    internal int GridTileY = SpatialGrid.UnlinkedTile;

    /// <summary>Intrusive slot index inside the tile bucket.</summary>
    internal int GridSlot = -1;

    /// <summary>Last <see cref="SpatialGrid.BeginPass"/> stamp when this entity was refreshed.</summary>
    internal int GridPass;

    /// <summary>True while this component is linked into <see cref="World.SpatialGrid"/>.</summary>
    public bool InGrid => GridTileX != SpatialGrid.UnlinkedTile;

    public (int X, int Y) GridPosition => (GridX, GridY);

    public bool NonBlocking
    {
        get => (Flags & PositionedFlags.PassThrough) != 0 || Rank == SpatialGrid.RankNonBlocking;
        set
        {
            if (value)
            {
                Flags |= PositionedFlags.PassThrough;
                SetSpatialProperties(Size, SpatialGrid.RankNonBlocking);
            }
            else
            {
                Flags &= ~PositionedFlags.PassThrough;
                SetSpatialProperties(Size, SpatialGrid.RankBlockingActor);
            }
        }
    }

    public PositionedComponent(int x = 0, int y = 0, int size = 0, byte rank = SpatialGrid.RankBlockingActor,
        object? spatialPayload = null, PlayerWalk? walk = null)
    {
        GridX = x;
        GridY = y;
        FloatX = x;
        FloatY = y;
        Size = size;
        Rank = rank;
        SpatialPayload = spatialPayload;
        Walk = walk;
    }

    public override void OnInit()
    {
        if (Owner?.World is { } world && !InGrid)
        {
            if (Walk is not null)
            {
                var p = Walk.Position(world.Time);
                GridX = p.X;
                GridY = p.Y;
                FloatX = p.X;
                FloatY = p.Y;
            }
            world.SpatialGrid.UpdatePositioned(this);
        }
    }

    /// <summary>Samples <see cref="Walk"/> at <paramref name="now"/> and updates <see cref="World.SpatialGrid"/> in O(1).</summary>
    public bool SyncFromWalk(double now)
    {
        if (Walk is null) return false;
        var at = Walk.Position(now);
        return MoveTo(at.X, at.Y);
    }

    /// <summary>Moves the entity to (<paramref name="x"/>, <paramref name="y"/>) and updates <see cref="World.SpatialGrid"/> in O(1).</summary>
    public bool MoveTo(int x, int y)
    {
        GridX = x;
        GridY = y;
        FloatX = x;
        FloatY = y;
        return Owner?.World is { } world && world.SpatialGrid.UpdatePositioned(this);
    }

    /// <summary>Moves the entity to continuous (<paramref name="x"/>, <paramref name="y"/>) and updates <see cref="World.SpatialGrid"/>.</summary>
    public bool MoveTo(float x, float y)
    {
        FloatX = x;
        FloatY = y;
        int gx = (int)MathF.Round(x);
        int gy = (int)MathF.Round(y);
        if (gx == GridX && gy == GridY && InGrid) return false;
        GridX = gx;
        GridY = gy;
        return Owner?.World is { } world && world.SpatialGrid.UpdatePositioned(this);
    }

    /// <summary>Updates body radius and/or spatial rank and synchronizes the grid bucket.</summary>
    public void SetSpatialProperties(int size, byte rank)
    {
        Size = size;
        Rank = rank;
        if (Owner?.World is { } world && InGrid)
            world.SpatialGrid.UpdatePositioned(this);
    }

    /// <summary>Removes this entity from <see cref="World.SpatialGrid"/> (<c>Positioned::RemoveFromGrid</c>, <c>0x141e320e0</c>).</summary>
    public void RemoveFromWorld()
    {
        if (InGrid && Owner?.World is { } world)
            world.SpatialGrid.RemovePositioned(this);
    }

    /// <summary>Native <c>Positioned::Update</c> (<c>0x141e35a50</c>): syncs active walk position into <see cref="World.SpatialGrid"/> in O(1).</summary>
    public override void Update(float dt)
    {
        if (Walk is null || Owner is null || Owner.World is not { } world) return;
        if (Owner.Life is { IsDead: true }) return;
        if (Owner.PlayerComp is { Session.Connection.PlayerSent: false }) return;
        var at = Walk.Position(world.Time);
        if (InGrid && at.X == GridX && at.Y == GridY)
        {
            GridPass = world.SpatialGrid.CurrentPass;
            return;
        }
        if (MoveTo(at.X, at.Y))
            world.AnyPositionedMoved = true;
    }

    public override void OnDestroy() => RemoveFromWorld();
}
