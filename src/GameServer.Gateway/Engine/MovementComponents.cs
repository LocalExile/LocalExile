/// <summary>
/// 1:1 port of Path of Exile's native <c>Pathfinding</c> component (<c>ComponentId.Pathfinding = 14</c>,
/// <c>0x141e81340</c>, <c>0x141e826a0</c>).
/// Tracks target destination, current waypoint path, and native repath timers
/// (<c>0.7s</c> fast repath when target shifted &gt; 64 cells [<c>4096.0</c> sq], <c>2.0s</c> periodic repath in <c>0x141e826a0</c>).
/// </summary>
public sealed class PathfindingComponent : Component
{
    public override ComponentId TypeId => ComponentId.Pathfinding;
    public override bool TicksPerFrame => true;

    public const float FastRepathSeconds = 0.7f;
    public const float PeriodicRepathSeconds = 2.0f;
    public const float FastRepathDistSq = 4096.0f; // 64 cells squared (exact literal in 0x141e826a0)

    public bool IsMoving { get; private set; }
    public int DestinationX { get; private set; }
    public int DestinationY { get; private set; }
    public int LastPlannedDestX { get; private set; }
    public int LastPlannedDestY { get; private set; }
    public float TimeSinceRepath { get; private set; }

    readonly List<(int X, int Y)> waypoints = [];
    int waypointIndex;

    public IReadOnlyList<(int X, int Y)> Waypoints => waypoints;
    public bool HasRemainingWaypoints => waypointIndex < waypoints.Count;
    public (int X, int Y) CurrentWaypoint => waypoints[waypointIndex];

    /// <summary>Optional callback invoked when native repath criteria trigger (<c>0x141e82010</c>).</summary>
    public Action<Entity>? OnRepathNeeded { get; set; }

    public void SetPath(ReadOnlySpan<(int X, int Y)> path, int destX, int destY)
    {
        waypoints.Clear();
        for (int i = 0; i < path.Length; i++)
            waypoints.Add(path[i]);
        waypointIndex = 0;
        DestinationX = destX;
        DestinationY = destY;
        LastPlannedDestX = destX;
        LastPlannedDestY = destY;
        TimeSinceRepath = 0f;
        IsMoving = waypoints.Count > 0;
    }

    public void UpdateDestination(int destX, int destY)
    {
        DestinationX = destX;
        DestinationY = destY;
    }

    public bool AdvanceWaypoint()
    {
        waypointIndex++;
        if (waypointIndex >= waypoints.Count)
        {
            Stop();
            return false;
        }
        return true;
    }

    public void Stop()
    {
        IsMoving = false;
        waypoints.Clear();
        waypointIndex = 0;
        TimeSinceRepath = 0f;
    }

    public static bool NeedsRepath(float elapsed, int dx, int dy) =>
        (elapsed >= PeriodicRepathSeconds && (dx != 0 || dy != 0))
        || (elapsed >= FastRepathSeconds && (float)(dx * dx + dy * dy) >= FastRepathDistSq);

    /// <summary>Native <c>Pathfinding::Update</c> (<c>0x141e826a0</c>).</summary>
    public override void Update(float dt)
    {
        TimeSinceRepath += dt;
        if (!IsMoving) return;

        if (NeedsRepath(TimeSinceRepath, LastPlannedDestX - DestinationX, LastPlannedDestY - DestinationY))
        {
            TimeSinceRepath = 0f;
            LastPlannedDestX = DestinationX;
            LastPlannedDestY = DestinationY;
            OnRepathNeeded?.Invoke(Owner);
        }
    }
}

/// <summary>
/// 1:1 port of Path of Exile's native <c>Movement</c> component (<c>ComponentId.Movement = 15</c>,
/// <c>0x141e79c90</c>, <c>0x141e7ab90</c>).
/// Advances <see cref="PositionedComponent"/> along <see cref="PathfindingComponent"/> waypoints or direct velocity
/// and updates <see cref="World.SpatialGrid"/> in O(1) via the intrusive grid token.
/// </summary>
public sealed class MovementComponent : Component
{
    public override ComponentId TypeId => ComponentId.Movement;
    public override bool TicksPerFrame => true;

    /// <summary>True when native component movement stepping is active for this entity.</summary>
    public bool Active { get; set; }

    /// <summary>Current movement speed in world cells per second.</summary>
    public float SpeedCellsPerSecond { get; set; } = 38f;

    /// <summary>Remaining knockback/forced-movement timer (<c>Movement + 0x58</c>).</summary>
    public float ForcedMoveRemaining { get; set; }

    public float VelocityX { get; set; }
    public float VelocityY { get; set; }

    /// <summary>Native <c>Movement::Update</c> (<c>0x141e7ab90</c>).</summary>
    public override void Update(float dt)
    {
        if (!Active || dt <= 0f || Owner.Positioned is not { } pos) return;

        if (ForcedMoveRemaining > 0f)
        {
            float step = MathF.Min(dt, ForcedMoveRemaining);
            ForcedMoveRemaining -= step;
            pos.MoveTo(pos.FloatX + VelocityX * step, pos.FloatY + VelocityY * step);
            if (ForcedMoveRemaining <= 0f)
            {
                VelocityX = 0f;
                VelocityY = 0f;
            }
            return;
        }

        if (Owner.Pathfinding is not { IsMoving: true, HasRemainingWaypoints: true } path)
            return;

        float remaining = SpeedCellsPerSecond * dt;
        while (remaining > 0f && path.HasRemainingWaypoints)
        {
            var wp = path.CurrentWaypoint;
            float dx = wp.X - pos.FloatX;
            float dy = wp.Y - pos.FloatY;
            float dist = MathF.Sqrt(dx * dx + dy * dy);
            if (dist <= remaining || dist <= 0.01f)
            {
                pos.MoveTo((float)wp.X, (float)wp.Y);
                remaining -= dist;
                path.AdvanceWaypoint();
            }
            else
            {
                float inv = remaining / dist;
                pos.Rotation = MathF.Atan2(dy, dx);
                pos.MoveTo(pos.FloatX + dx * inv, pos.FloatY + dy * inv);
                break;
            }
        }
    }
}
