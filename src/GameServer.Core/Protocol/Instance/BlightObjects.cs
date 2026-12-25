namespace GameServer.Core.Protocol.Instance;

/// <summary>
/// Creation blobs and shared-state helpers for the two Blight encounter map objects the client draws on the minimap:
/// <list type="bullet">
/// <item><c>Metadata/Terrain/Leagues/Blight/Objects/BlightPathway</c> — a beam between two lane cells with a
/// <c>BlightPath</c>/<c>BlightPathInactive</c> minimap dot. Its .ot shared states are <c>visual</c>, <c>pending</c>,
/// <c>success</c>, <c>fail</c>: visual 1 loops inactive, 2 becomes active (BlightPath), 3 completes (BlightPathInactive),
/// 4/6 plays end and hides the minimap icon.</item>
/// <item><c>Metadata/Terrain/Leagues/Blight/Objects/BlightPortal</c> — the spawn point at a lane end. Its .ot shared
/// states are <c>visual</c>, <c>portal_type</c>, <c>infinite_spawning</c>: visual 1 opens, 3/5 closes; portal_type
/// 1..5 selects Cold/Lightning/Physical/Minion/Fire icons and effect packs (0 keeps the generic BlightSpawner icon).</item>
/// </list>
/// </summary>
public static class BlightObjectState
{
    public const int PortalOpen = 1, PortalCloseSuccess = 3, PortalCloseFailure = 5;
    public const int PathwayInactive = 1, PathwayActive = 2, PathwayComplete = 3, PathwayEnd = 4;
    /// <summary><c>BlightPathway.pending</c>: 1 waits hidden (appear paused, icon hidden), 2 appears and
    /// shows the minimap icon. The type has no create handler for pending 2, so a newly spawned root goes 1 → 2.</summary>
    public const int PathwayPendingHidden = 1, PathwayPendingShown = 2;

    /// <summary>StateMachine component indexes in each type's full .ot component order.</summary>
    public const byte PortalStateMachineIndex = 6, PortalMinimapIconIndex = 7, PathwayStateMachineIndex = 5;

    public static readonly string[] PortalStateNames = ["visual", "portal_type", "infinite_spawning"];
    public static readonly string[] PathwayStateNames = ["visual", "pending", "success", "fail"];

    public static StateMachineData PortalStates(int visual, int portalType, int infiniteSpawning = 0) =>
        new StateMachineData([0, 0, 0], 0, PortalStateNames)
            .Set("visual", visual).Set("portal_type", portalType).Set("infinite_spawning", infiniteSpawning);

    public static StateMachineData PathwayStates(int visual, int pending = 0, int success = 0, int fail = 0) =>
        new StateMachineData([0, 0, 0, 0], 0, PathwayStateNames)
            .Set("visual", visual).Set("pending", pending).Set("success", success).Set("fail", fail);
}

/// <summary>
/// <c>Metadata/Terrain/Leagues/Blight/Objects/BlightPortal</c> creation blob: Positioned, Pathfinding (no data),
/// Stats, Buffs, Life, Animated (type's BlightPortal.ao), StateMachine (visual, portal_type, infinite_spawning),
/// MinimapIcon (flags 0: the type's BlightSpawner default; portal_type's create event sets the themed icon).
/// </summary>
public sealed record BlightPortalObject(int GridX, int GridY, float Rotation, int PortalType, int Visual = BlightObjectState.PortalOpen)
{
    public const string TypePath = "Metadata/Terrain/Leagues/Blight/Objects/BlightPortal";

    public byte[] Blob()
    {
        var w = new BlobWriter();
        w.U8(0).U8(0);                                         // object flags, base-data count
        w.Positioned(GridX, GridY, Rotation);                  // .ot scale 75
        // Pathfinding reads no bytes; immobile is the type's own.
        w.Stats([]).U32(0).U32(0).U8(0);                       // Stats (empty: the type's own defaults)
        w.U16(0);                                              // Buffs
        Pool(w, 1); Pool(w, 0); Pool(w, 0); w.U8(0);           // Life: alive (life/mana/ES pools + flags)
        w.U8(0);                                               // Animated: the type's BlightPortal.ao
        BlightObjectState.PortalStates(Visual, PortalType).Write(w);
        w.U8(0);                                               // MinimapIcon: no override
        w.U8(0);                                               // tasks
        return w.ToArray();

        static void Pool(BlobWriter w, uint current) => w.U32(current).U32(0).U16(0).U32(0).U32(0);
    }
}

/// <summary>
/// <c>Metadata/Terrain/Leagues/Blight/Objects/BlightPathway</c> creation blob: Positioned, BaseEvents (no data),
/// Animated (type's path01.ao), LimitedLifespan (no data), Beam (a straight BlightPathVariationN beam between the two
/// lane cells, endpoints at the cells' world centres), StateMachine (visual, pending, success, fail), MinimapIcon
/// (flags 0: the type's BlightPathInactive default; visual 2 sets the active BlightPath icon via its .ot event).
/// </summary>
public sealed record BlightPathwayObject(int StartX, int StartY, int EndX, int EndY, ushort BeamRow,
    int Visual = BlightObjectState.PathwayInactive, int Pending = BlightObjectState.PathwayPendingShown)
{
    public const string TypePath = "Metadata/Terrain/Leagues/Blight/Objects/BlightPathway";

    /// <summary>First 0-based MiscBeams row of the BlightPathVariation1..10 art set.</summary>
    public const ushort FirstBeamRow = 208;

    /// <summary>Client world units per grid cell: a cell is 250/23 world units (same scale as Positioned and
    /// Abyss's lattice, see Agents/docs/protocol/04-player-entity.md). Beam endpoints are world coordinates.</summary>
    public const float WorldUnitsPerCell = 250f / 23f;

    public byte[] Blob()
    {
        var w = new BlobWriter();
        w.U8(0).U8(0);                                         // object flags, base-data count
        w.Positioned(StartX, StartY, 0);                       // .ot scale 115; Beam stretches to its own endpoints
        // BaseEvents reads no bytes.
        w.U8(0);                                               // Animated: the type's path01.ao
        // LimitedLifespan reads no bytes at creation.
        // Beam component (0x1416710c0): MiscBeams row + 1, the flags of ServerBeamEffect, then absolute world
        // endpoints. Cell (x, y) has world centre (x + 0.5, y + 0.5) * 250/23, like Positioned and the minimap dot.
        // Unlike ServerBeamEffect's Soul Eater lines, both object ids are 0, so the client keeps these fixed endpoints.
        w.U16((ushort)(BeamRow + 1)).U8(0x97).U8(0x0C).U8(0x00)
            .F32((StartX + 0.5f) * WorldUnitsPerCell).F32((StartY + 0.5f) * WorldUnitsPerCell).U32(0).U32(0)
            .F32((EndX + 0.5f) * WorldUnitsPerCell).F32((EndY + 0.5f) * WorldUnitsPerCell).U32(0).U32(0);
        BlightObjectState.PathwayStates(Visual, Pending).Write(w);
        w.U8(0);                                               // MinimapIcon: no override (inactive default)
        w.U8(0);                                               // tasks
        return w.ToArray();
    }
}
