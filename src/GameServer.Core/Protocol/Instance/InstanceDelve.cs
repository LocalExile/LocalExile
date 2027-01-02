using GameServer.Core.Protocol.Login;

namespace GameServer.Core.Protocol.Instance;

/// <summary>
/// The native Subterranean Chart requests 0x23f and receives 0x240. See 21-hideouts.md: block coordinates use
/// network byte order, while the eight completed-cell bitmap bytes are copied in little-endian order.
/// </summary>
public static class InstanceDelve
{
    public const ushort ChartRequestId = 0x023f, ChartId = 0x0240, DelveDataId = 0x228,
        AzuriteChangedId = 0x0227, ChartDeltaId = 0x022c, TripSulphiteCostId = 0x022d,
        EncounterCompleteId = 0x022e, EquipmentCountId = 0x022f, RouteConfirmedId = 0x0242;
    /// <summary>S→C 0x022b: Voltaxic Generator purchase/upgrade result (<c>[0x02,0x2b, ok]</c>, read 0x1421b3f10).</summary>
    public const ushort PurchaseResultId = 0x022b;

    public static byte[] PurchaseResult(bool ok) => [0x02, 0x2b, (byte)(ok ? 1 : 0)];
    public const ushort MineArea = 64840;
    public const ushort UpgradesRequestId = 0x23e, UpgradeId = 0x229, PurchaseId = 0x22a;
    public const byte UpgradesUi = 0x1d;
    public const ushort RouteId = 0x241, ReturnToWorldId = 0x186;
    /// <summary>Built-in Delve instant skill IDs sent in C→S 0x0190 (verified from retail 3.30 capture).</summary>
    public const ushort ThrowFlareSkillId = 0x8300, ThrowDynamiteSkillId = 0x8b00;

    /// <summary>S→C 0x226: previous and current sulphite, both u16 BE. Unlike the full state packet,
    /// this event refreshes the native gauge's fill fraction, including an unchanged-value refresh.</summary>
    public static byte[] SulphiteChanged(ushort previous, ushort current) =>
        new LoginWriter().U16(0x226).U16(previous).U16(current).ToArray();

    /// <summary>S→C 0x0227 (6 bytes, read 0x140911270, dispatcher case 0xa8 at 0x142159863):
    /// live Azurite balance update (<c>u32 BE azurite</c>). Notifies <c>instance+0x2978</c> with (previous, current)
    /// and updates <c>instance+0xd882</c>.</summary>
    public static byte[] AzuriteChanged(uint azurite) =>
        new LoginWriter().U16(AzuriteChangedId).U32(azurite).ToArray();

    /// <summary>S→C 0x022c (read 0x1421bab40 / write 0x1421ba9f0, dispatcher case 0xab at
    /// 0x142159a1d): incremental Subterranean Chart node delta (<c>u16 BE count</c>, then <c>count</c> × four big-endian
    /// coordinates <c>blockX, blockY, cellX, cellY</c> via <c>0x141fac7f0</c>).</summary>
    public static byte[] ChartDelta(IReadOnlyList<RoutePoint> points)
    {
        int count = Math.Min(points.Count, ushort.MaxValue);
        var w = new LoginWriter().U16(ChartDeltaId).U16((ushort)count);
        for (int i = 0; i < count; i++)
        {
            var p = points[i];
            w.U32((uint)p.BlockX).U32((uint)p.BlockY).U32((uint)p.CellX).U32((uint)p.CellY);
        }
        return w.ToArray();
    }

    /// <summary>S→C 0x022d (6 bytes, read 0x140911270, dispatcher case 0xac): Delve route departure sulphite cost
    /// (<c>u32 BE sulphiteCost</c>).</summary>
    public static byte[] TripSulphiteCost(uint sulphiteCost) =>
        new LoginWriter().U16(TripSulphiteCostId).U32(sulphiteCost).ToArray();

    /// <summary>S→C 0x022e (2 bytes, read 0x1400f1180, dispatcher case 0xad): Delve encounter completion ack.</summary>
    public static byte[] EncounterComplete() => [0x02, 0x2e];

    /// <summary>S→C 0x022f (13 bytes, world group, read 0x141fe44d0, handler FUN_1415e18c0): lockstep Delve Flare
    /// remaining count (standard 12-byte WorldRecord header + <c>u8 flaresRemaining</c>). In 3.29 this unconditionally
    /// writes <c>session + 0xd87c</c> (<c>raw14[8]</c> = Flares), so emit it only for Flare throws (not Dynamite).</summary>
    public static byte[] EquipmentCount(uint playerObjectId, byte remainingCount, uint orderKey = 0, ushort checkpoint = 0) =>
        new LoginWriter().U16(EquipmentCountId).U32(playerObjectId).U32(orderKey).U16(checkpoint).U8(remainingCount).ToArray();

    /// <summary>S→C 0x0242 (read 0x141fa6a10 / write 0x141fa69c0 -> 0x141fabb30, dispatcher case
    /// 0xb6 at 0x142159a87): confirmed Crawler route echo after C→S 0x0241 (<c>u8 count</c>, then <c>count</c> × four
    /// big-endian coordinates <c>blockX, blockY, cellX, cellY</c>). Sets <c>instance+0xe169 = 1</c> and stores route
    /// endpoints when at least two points are present.</summary>
    public static byte[] RouteConfirmed(IReadOnlyList<RoutePoint> points)
    {
        int count = Math.Min(points.Count, byte.MaxValue);
        var w = new LoginWriter().U16(RouteConfirmedId).U8((byte)count);
        for (int i = 0; i < count; i++)
        {
            var p = points[i];
            w.U32((uint)p.BlockX).U32((uint)p.BlockY).U32((uint)p.CellX).U32((uint)p.CellY);
        }
        return w.ToArray();
    }

    public readonly record struct RoutePoint(int BlockX, int BlockY, int CellX, int CellY);

    /// <summary>C→S 0x241: byte count, then four big-endian coordinates per selected path point.</summary>
    public static int? RouteLength(ReadOnlySpan<byte> bytes) => bytes.Length < 3 ? null : 3 + bytes[2] * 16;

    public static IReadOnlyList<RoutePoint> ReadRoute(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 3 || bytes[0] != 2 || bytes[1] != 0x41 || RouteLength(bytes) != bytes.Length)
            throw new ArgumentException("Incomplete Delve route", nameof(bytes));
        var points = new RoutePoint[bytes[2]];
        for (int i = 0; i < points.Length; i++)
        {
            var p = bytes.Slice(3 + i * 16, 16);
            points[i] = new(System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(p),
                System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(p[4..]),
                System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(p[8..]),
                System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(p[12..]));
        }
        return points;
    }

    /// <summary>Area-instance extra terrain data: a Delve block with a Mine Entrance and its first northward
    /// Mines/Azurite quest cell. The nested block uses little-endian fields, unlike the enclosing packet.</summary>
    public static byte[] FirstMineTerrain() =>
        [0x20, 0, // extra-world-data flags: Delve terrain block
         0, 0, 0, 0, 0xff, 0xff, 0x21, 0, // block origin, no pending route, width 1 / height 2, no extra stat groups
         1, 0x10, 0x01, 0, 1, // Mine Entrance, Mines biome, south connection (slot 1), IS_NODE
         7, 0x40, 0x20, 0, 1]; // first Azurite quest encounter, reciprocal north connection (slot 2), IS_NODE

    public readonly record struct TerrainChartBlock(short BlockX, short BlockY, ulong Mask);

    /// <summary>Builds the 0x30 extra terrain block: optional 0x10 chart preview (seed, size, completed block masks,
    /// pending route bytes, packed bitfield) followed by the 0x20 mine window (origin, packed relative endpoints,
    /// cells). <paramref name="routeFrom"/>/<paramref name="routeTo"/> are absolute chart cells when a route is pending.</summary>
    public static byte[] DelveTerrainData(short minX, ushort minY, int width, int height, ReadOnlySpan<byte> cells,
        uint chartSeed = 0, IReadOnlyList<TerrainChartBlock>? completedBlocks = null,
        (int X, int Y)? routeFrom = null, (int X, int Y)? routeTo = null)
    {
        if (width is <= 0 or > 15 || height is <= 0 or > 15 || cells.Length != width * height * 5)
            throw new ArgumentException("Invalid Delve terrain dimensions");
        bool route = routeFrom is { } && routeTo is { };
        byte size = (byte)((width & 0x0f) | ((height & 0x0f) << 4));
        byte PackRel(int x, int y) => (byte)((((y - minY) & 0x0f) << 4) | ((x - minX) & 0x0f));
        byte PackAbs(int x, int y) => (byte)(((y & 0x0f) << 4) | (x & 0x0f));
        var blocks = completedBlocks ?? [];
        int low = Math.Min(blocks.Count, 15);
        var body = new List<byte> { 0x30, 0x00 };
        // 0x10: chart preview and pending route.
        body.AddRange(BitConverter.GetBytes(chartSeed));
        body.Add((byte)(((minY & 0x0f) << 4) | (minX & 0x0f)));
        body.Add(size);
        body.Add(0x02);
        body.Add(0x00);
        body.Add((byte)(((route ? 2 : 0) << 4) | low));
        for (int i = 0; i < low; i++)
        {
            var b = blocks[i];
            body.AddRange(BitConverter.GetBytes(b.BlockX));
            body.AddRange(BitConverter.GetBytes(b.BlockY));
            body.Add(0x01);
            body.AddRange(BitConverter.GetBytes(b.Mask));
            body.AddRange([0, 0, 0]);
            body.AddRange(BitConverter.GetBytes(chartSeed));
        }
        if (route)
        {
            body.Add(PackAbs(routeFrom!.Value.X, routeFrom.Value.Y));
            body.Add(PackAbs(routeTo!.Value.X, routeTo.Value.Y));
        }
        int bitBytes = (((width & 0x0f) + (height & 0x0f)) * 2 + 7) / 8;
        body.AddRange(new byte[bitBytes]);
        // 0x20: mine window header and cells.
        body.AddRange(BitConverter.GetBytes(minX));
        body.AddRange(BitConverter.GetBytes(minY));
        body.Add(route ? PackRel(routeFrom!.Value.X, routeFrom.Value.Y) : (byte)0xff);
        body.Add(route ? PackRel(routeTo!.Value.X, routeTo.Value.Y) : (byte)0xff);
        body.Add(size);
        body.Add(0x00);
        body.AddRange(cells.ToArray());
        return [.. body];
    }

    /// <summary>Animated local light radius update for the DelveRobot's DelveLight component (index 7).</summary>
    public static byte[] DelveRobotLightUpdate(uint entityId, float radius) =>
        InstanceEntities.ComponentUpdate(entityId, 7,
            new BlobWriter().F32(radius).U32(0).U8(1).U8(0).U32(0).ToArray());

    /// <summary>
    /// S→C 0x228 (class 0x1435e77c0, read 0x1421b3fe0; dispatcher case 0xa9 at 0x1421598e8): the player's Delve data:
    /// u8, 20 raw bytes, 14 raw bytes. The handler builds a 34-byte record at instance +0xd874 (raw14 first, then
    /// raw20) and sets +0xd896 = 0x101; the record's +0x1e (raw20 bytes 16..18, little-endian) is the current Voltaxic
    /// Sulphite the Delve gauge shows, and its capacity comes from raw20 bytes 0..16 (0x142474e60: the upgrade levels).
    /// Live 2026-10-29: the sulphite reached the client (instance +0xd892 = 100). The gauge shows outside the mine
    /// (WorldAreas type 27) only in the Subterranean Chart window (0x7b kind 0x1c), which sets its flag +0x2f1.
    /// </summary>
    public static byte[] DelveData(ushort sulphite, uint azurite = 0, byte flares = 0, byte dynamite = 0,
        IReadOnlyList<byte>? upgrades = null) => DelveData(sulphite, azurite, flares, dynamite, upgrades, 0, 0);

    /// <summary>Binary-compatible 7-parameter overload with the account's saved chart focus (native i16 X / u16 Y).</summary>
    public static byte[] DelveData(ushort sulphite, uint azurite, byte flares, byte dynamite,
        IReadOnlyList<byte>? upgrades, short chartX, ushort chartY) =>
        DelveData(sulphite, azurite, flares, dynamite, upgrades, chartX, chartY, deepestDepth: 0);

    /// <summary>The resource snapshot with the account's saved chart focus (native i16 X / u16 Y), depth records
    /// (<c>raw20[4:6]</c> deepest depth, <c>raw20[18:20]</c> mineshaft depth, <c>raw14[2:4]</c> solo depth,
    /// <c>raw14[10] = 0x0a</c> Delve Solo Streak 0..10 per 3.29 FUN_140443130 / ClientStrings DelveSoloStreak),
    /// and sync <paramref name="flag"/> (0 on entry/chart, 2 on mid-instance resync).</summary>
    public static byte[] DelveData(ushort sulphite, uint azurite, byte flares, byte dynamite,
        IReadOnlyList<byte>? upgrades, short chartX, ushort chartY,
        ushort deepestDepth, ushort mineshaftDepth = 0, ushort soloDepth = 0, byte flag = 0)
    {
        var raw20 = new byte[20];
        var raw14 = new byte[14];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(raw20, azurite);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(raw20.AsSpan(4), deepestDepth);
        if (upgrades is { Count: > 10 }) throw new ArgumentOutOfRangeException(nameof(upgrades));
        for (int i = 0; i < (upgrades?.Count ?? 0); i++) raw20[6 + i] = upgrades![i];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(raw20.AsSpan(16), sulphite);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(raw20.AsSpan(18), mineshaftDepth);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(raw14.AsSpan(2), soloDepth);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(raw14.AsSpan(4), chartY);
        System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(raw14.AsSpan(6), chartX);
        raw14[8] = flares; raw14[9] = dynamite; raw14[10] = 0x0a; // DelveSoloStreak (0..10)
        return new LoginWriter().U16(DelveDataId).U8(flag).Bytes(raw20).Bytes(raw14).ToArray();
    }

    /// <summary>Block X/Y, completed-cell bitmap, byte and u32 auxiliary fields.</summary>
    public readonly record struct Cell(ushort A, ushort B, ulong C, byte D, uint E);

    public static byte[] Chart(uint a = 0, ushort b = 0, IReadOnlyList<Cell>? cells = null)
    {
        var w = new LoginWriter().U16(ChartId).U32(a).U16(b).U16((ushort)(cells?.Count ?? 0));
        foreach (var c in cells ?? [])
        {
            var mask = new byte[8];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(mask, c.C);
            w.U16(c.A).U16(c.B).Bytes(mask).U8(c.D).U32(c.E);
        }
        return w.ToArray();
    }
}

/// <summary>The native Voltaxic Generator's interactive part. The hub tile already supplies the large machine.</summary>
public sealed record DelveGeneratorObject(int GridX, int GridY, float Rotation)
{
    public const string MetadataPath = "Metadata/MiscellaneousObjects/Delve/DelveCraftingBench";
    public const string Model = "Metadata/Terrain/Doodads/Leagues/Delve/DelveMapViewerTutorial.ao";
    public byte[] Blob() => new BlobWriter().U8(0).U8(0)
        .I32(GridX).I32(GridY).F32(Rotation).U16(0).U8(0).U8(0)
        .U8(1).WStr32(Model) // the hub room's console model, rather than the type's old fallback machine
        .U8(0) // InteractionAction
        .U8(0) // MinimapIcon
        .U8(0).ToArray();
}

public sealed record DelveGeneratorCablesObject(int GridX, int GridY, float Rotation)
{
    public const string MetadataPath = "Metadata/MiscellaneousObjects/Delve/DelveCraftingBenchAttachment";
    public byte[] Blob() => new BlobWriter().U8(0).U8(0)
        .I32(GridX).I32(GridY).F32(Rotation).U16(0).U8(0).U8(0)
        .U8(0) // native cable model
        .U8(2).U8(0).CompactI(0).U8(2).CompactI(0).U8(2) // capacity and radius shared states
        .U8(0).ToArray();
}

/// <summary>The parked Crawler uses the native Delve map viewer's targeting and interaction components,
/// with the Crawler's model. The roaming DelveRobot type itself has no Targetable component.</summary>
public sealed record DelveMapViewerObject(int GridX, int GridY, float Rotation)
{
    public const string MetadataPath = "Metadata/Terrain/Leagues/Delve/Objects/DelveMapViewer";

    public byte[] Blob() => new BlobWriter().U8(0).U8(0)
        .I32(GridX).I32(GridY).F32(Rotation).U16(0).U8(EffectObject.FixedRotation).U8(0)
        .U8(1).WStr32(DelveRobotObject.Model)
        .U8(1) // Transitionable
        .U8(1).U16(154) // MinimapIcons.DelveRobot, rather than the map viewer's waypoint circle
        .U8(0) // InteractionAction
        .U8(0).ToArray(); // tasks
}

/// <summary>A stationary mine checkpoint, with the native floor model, circular marker and chart interaction.</summary>
public sealed record DelveCheckpointObject(int GridX, int GridY, bool Completed)
{
    public byte[] Blob() => new BlobWriter().U8(0).U8(0)
        .I32(GridX).I32(GridY).F32(0).U16(0).U8(0).U8(0)
        .U8(0) // native DelveWaypointObject model
        .U8(Completed ? (byte)2 : (byte)1) // Transitionable
        .U8(0) // native DelveWaypoint circle
        .U8(0).U8(0).ToArray(); // InteractionAction, tasks
}

/// <summary>A stationary Crawler's wheel or powered lamp, attached to a bone of its interactive body.
/// Animated bit 2 is the native object/bone attachment record, so idle motion and rotation carry the parts along.</summary>
public sealed record DelveCrawlerAttachmentObject(int GridX, int GridY, uint ParentId, string Model, string Bone,
    bool PoweredLight = false)
{
    public const string LightType = "Metadata/Terrain/Leagues/Delve/Objects/DelveLight";
    public const string LeftWheel = "Metadata/Terrain/Leagues/Delve/Objects/DelveRobotWheel_L.ao";
    public const string RightWheel = "Metadata/Terrain/Leagues/Delve/Objects/DelveRobotWheel_R.ao";
    public const string Torch = "Metadata/Effects/Environment/League_Delve/torch/DelveTorch.ao";

    public byte[] Blob()
    {
        var w = new BlobWriter().U8(0).U8(0)
            .I32(GridX).I32(GridY).F32(0).U16(0).U8(PoweredLight ? (byte)0x20 : (byte)0).U8(0);
        // DelveLight's native Positioned scale is 35%; keep the attached torch at normal effect scale.
        if (PoweredLight) w.F32(100f / 35).F32(1).F32(1);
        w.U8(5).WStr32(Model).U32(ParentId).F32(0).F32(0)
            .U32((uint)Bone.Length).Bytes(System.Text.Encoding.ASCII.GetBytes(Bone))
            .U8(0).U8(0).F32(0).F32(0).F32(0);
        if (PoweredLight)
        {
            w.U8(1).Stats([]).U32(0).U32(0).U8(0).U16(0); // Transitionable, Stats, Buffs
            Pool(w, 1); Pool(w, 0); Pool(w, 0); w.U8(0);
            // 0x1415dab80 reads the first four bytes as the float radius (+0x58),
            // which 0x141e1c040 scales for the player/depth. Zero suppresses area illumination.
            w.F32(60).U32(0).U8(1).U8(0); // Crawler radius, no links, powered; not a robot variation.
        }
        return w.U8(0).ToArray();
    }

    static void Pool(BlobWriter w, uint value) => w.U32(value).U32(0).U16(0).U32(0).U32(0);
}

/// <summary>
/// The Delve Crawler, <c>Metadata/Terrain/Leagues/Delve/Objects/DelveRobot</c> (the cart by the mine entrance). Its .ot
/// deserializes 11 components (Positioned, BaseEvents, Animated, Transitionable, Stats, Buffs, Life, DelveLight,
/// MinimapIcon, SectorEvents, StateMachine; Render and Wheels are client-only). DelveLight (0x1415dab80) reads f32 radius, u32 n,
/// u8, u8, the Crawler's u32 variation, n × u32; SectorEvents reads nothing; StateMachine has the shared states sector and mtx_variation.
/// </summary>
    public sealed record DelveRobotObject(int GridX, int GridY, float Rotation)
    {
    public float LightRadius { get; init; } = 60;
    public const string MetadataPath = "Metadata/Terrain/Leagues/Delve/Objects/DelveRobot";
    public const string Model = "Metadata/Terrain/Leagues/Delve/Objects/DelveRobot.ao";

    public byte[] Blob()
    {
        var w = new BlobWriter();
        w.U8(0).U8(0);                                                                    // object flags, base data entries
        w.Positioned(GridX, GridY, Rotation);                                            // Positioned
        w.U8(1).WStr32(Model);                                                            // Animated
        w.U8(1);                                                                          // Transitionable: state 1
        w.Stats([]).U32(0).U32(0).U8(0);                                                  // Stats
        w.U16(0);                                                                         // Buffs
        Pool(w, 1); Pool(w, 0); Pool(w, 0); w.U8(0);                                      // Life, mana, energy shield, flags
        // DelveLight (0x1415dab80): u32, u32 n, u8, u8; for a type with flag +0xa7 (the Crawler) a u32 variation, an index
        // into DelveRobotVariations.dat (0 Default, 1 DelveBear) read by 0x1415d9880; then n × u32. Without the variation
        // the client read the next bytes as it and crashed out of range (live 2026-10-29).
        w.F32(LightRadius).U32(0).U8(1).U8(0).U32(0);
        w.U8(0);                                                                          // MinimapIcon
        w.U8(2).U8(0).CompactI(0).U8(0x02).CompactI(0).U8(0x02);                          // StateMachine: sector, mtx_variation
        w.U8(0);                                                                          // tasks
        return w.ToArray();
    }

    static void Pool(BlobWriter w, uint current) => w.U32(current).U32(0).U16(0).U32(0).U32(0);
}

/// <summary>A DelveNode/DelveNodeNoEncounter (delvenodebase.ot): Positioned, BaseEvents, Animated, Transitionable,
/// Stats, Buffs, Life, DelveLight, StateMachine (encounter_complete/encounter_active), InteractionAction, DelveNode,
/// MinimapIcon. NoEncounter uses light radius 25; DelveNode uses 60.</summary>
public sealed record DelveNodeObject(int GridX, int GridY, float Rotation, bool NoEncounter = false,
    byte TransitionState = 1, byte EncounterComplete = 0, byte EncounterActive = 0)
{
    public const string NodePath = "Metadata/Terrain/Leagues/Delve/Objects/DelveNode";
    public const string NoEncounterPath = "Metadata/Terrain/Leagues/Delve/Objects/DelveNodeNoEncounter";
    public string TypePath => NoEncounter ? NoEncounterPath : NodePath;

    public byte[] Blob()
    {
        var w = new BlobWriter().U8(0x02).U8(0);
        w.Positioned(GridX, GridY, Rotation);
        w.U8(0); // Animated: own DelveWaypointObject model.
        w.U8((byte)Math.Max((byte)1, TransitionState));
        w.Stats([]).U32(0).U32(0).U8(0);
        w.U16(0);
        Pool(w, 1); Pool(w, 0); Pool(w, 0); w.U8(0);
        w.F32(NoEncounter ? 25 : 60).U32(0).U8(1).U8(0);
        new StateMachineData([EncounterComplete, EncounterActive], 0, ["encounter_complete", "encounter_active"]).Write(w);
        w.U8(1); // InteractionAction: clickable once Targetable enables it.
        // ClientDelveNode (0x1415daf70, via 0x1415daf60): two 8-byte fields, three bytes, u32 (23 bytes).
        w.U32(0).U32(0).U32(0).U32(0).U8(0).U8(0).U8(0).U32(0);
        w.U8(0); // MinimapIcon: native DelveWaypoint icon.
        w.U8(0);
        return w.ToArray();
    }

    static void Pool(BlobWriter w, uint current) => w.U32(current).U32(0).U16(0).U32(0).U32(0);
}

/// <summary>DelveRobotTrigger: the native start circle (Positioned, BaseEvents, Animated, Transitionable).</summary>
public sealed record DelveRobotTriggerObject(int GridX, int GridY)
{
    public const string MetadataPath = "Metadata/Terrain/Leagues/Delve/Objects/DelveRobotTrigger";
    public static readonly string[] Components = ["Positioned", "BaseEvents", "Animated", "Transitionable"];

    public byte[] Blob() => new QuestObject(GridX, GridY, Components, TransitionState: 1) { Awake = true }.Blob();
}

/// <summary>
/// An invisible walk blocker, <c>Metadata/NPC/Blocker</c> (Positioned object_size 5, blocking; BaseEvents, server only):
/// the client's walk goes around its square (07 §4, objects). The Crawler's own type does not block, so a few of these
/// stand along it.
/// </summary>
public sealed record WalkBlockerObject(int GridX, int GridY)
{
    public const string MetadataPath = "Metadata/NPC/Blocker";

    /// <summary>The square it blocks around its cell (object_size 5).</summary>
    public const int Size = 5;

    public byte[] Blob()
    {
        var w = new BlobWriter();
        w.U8(0).U8(0);                                              // object flags, base data entry count
        w.I32(GridX).I32(GridY).F32(0).U16(0).U8(0).U8(0);          // Positioned
        w.U8(0);                                                    // tasks
        return w.ToArray();
    }
}

/// <summary>Physical Azurite shard (<c>Metadata/Terrain/Leagues/Delve/Objects/DelveAzuriteShard</c>, 33B retail blob:
/// Positioned, Transitionable, Animated with flag <c>0x08</c> 12-byte payload <c>(animId=2, animTime=0, animParam=0)</c>;
/// ClientMagnetic reads 0 bytes at creation; awake on create so callers must not emit a separate <c>0x01a9</c>).</summary>
public sealed record DelveAzuriteShardObject(int GridX, int GridY, float Rotation = 0)
{
    public const string MetadataPath = "Metadata/Terrain/Leagues/Delve/Objects/DelveAzuriteShard";

    public byte[] Blob() => new BlobWriter()
        .U8(0x02).U8(0)                                             // awake flag, 0 base data entries
        .I32(GridX).I32(GridY).F32(Rotation).U16(0).U8(0).U8(0)     // Positioned
        .U8(1)                                                      // Transitionable: state 1
        .U8(0x08).U32(2).F32(0).U32(0)                              // Animated (flag 0x08: u32 animId, f32 animTime, u32 animParam)
        .U8(0)                                                      // tasks (ClientMagnetic reads 0 bytes)
        .ToArray();
}

/// <summary>Thrown Delve Dynamite (<c>Metadata/Terrain/Leagues/Delve/Objects/Dynamite/DelveDynamiteBase</c>, 40B retail blob:
/// 1 base property, Positioned, Animated with flag <c>0x08</c> 12-byte payload <c>(animId=0, animTime=0, animParam)</c>;
/// LimitedLifespan reads 0 bytes at creation; awake on create so callers must not emit a separate <c>0x01a9</c>).</summary>
public sealed record DelveDynamiteObject(int GridX, int GridY, float Rotation = 0, float AnimParam = 1f)
{
    public const string MetadataPath = "Metadata/Terrain/Leagues/Delve/Objects/Dynamite/DelveDynamiteBase";

    public byte[] Blob() => new BlobWriter()
        .U8(0x02).U8(1)                                             // awake flag, 1 base data entry
        .U32(0x4ac375a4u).U8(0).U8(1).U8(0x0a).U8(1)                // base property (3.29 vtype 0x0a; FUN_141dfe5a0)
        .I32(GridX).I32(GridY).F32(Rotation).U16(0).U8(0).U8(0)     // Positioned
        .U8(0x08).U32(0).F32(0).F32(AnimParam)                      // Animated (flag 0x08: u32 animId, f32 animTime, f32 animParam)
        .U8(0)                                                      // tasks (LimitedLifespan reads 0 bytes)
        .ToArray();
}
