using System.Text;
using System.Text.Json;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Core;
using GameServer.Data.Ggpk;

/// <summary>
/// Waypoints (Agents/docs/protocol/16-waypoints.md): which areas have one and their bit in S→C 0x4c (WorldAreas, see
/// <see cref="WorldAreaWaypoints"/>), and where an area's waypoint stands: the tile object scripts/walkmaps captured
/// for the (area, seed), like the area transitions (08-area-transitions.md §7), or Lioneye's Watch's known place.
/// </summary>
public static class WaypointCatalog
{
    /// <summary>Fills this type's game data at startup (the world loader, before the Gateway listens).</summary>
    public static void LoadGameData()
    {
        Order = LoadOrder();
        VisitFlags = AreaVisitFlags.Load(ClientTables.TableOrNull("WorldAreas"), ClientTables.TableOrNull("MapPins"));
    }

    const string Folder = "data/walkability";

    /// <summary>The waypoint's server object id (area transitions use 0x2000…, monsters 0x3000…).</summary>
    public const uint ObjectId = 0x2f00;

    static WorldAreaWaypoints Order = default!;

    static WorldAreaWaypoints LoadOrder()
    {
        var w = WorldAreaWaypoints.Load(ClientTables.TableOrNull("WorldAreas"));
        Console.WriteLine(w.Entries.Count == 0
            ? $"[gateway] waypoints: no WorldAreas table in {ClientTables.DefaultPath}, waypoints are off"
            : $"[gateway] waypoints: {w.Entries.Count} waypoint areas");
        return w;
    }

    public static WorldAreaWaypoints Areas => Order;

    /// <summary>The Azurite Mine Encampment (WorldAreas Delve_Hub), where Niko's Visit Mine Encampment leads.</summary>
    public const string DelveHub = "Delve_Hub";

    /// <summary>The Menagerie (WorldAreas Menagerie_Hub), Einhar's, where the World panel's Menagerie pin leads.</summary>
    public const string MenagerieHub = "Menagerie_Hub";

    /// <summary>The Forbidden Sanctum (WorldAreas SanctumFoyer_Fellshrine, area type 45), where its World panel pin leads.</summary>
    public const string SanctumHub = "SanctumFoyer_Fellshrine";

    /// <summary>Kingsmarch (WorldAreas KalguuranSettlersLeague, area type 50), where its World panel pin leads.</summary>
    public const string Kingsmarch = "KalguuranSettlersLeague";

    /// <summary>The Rogue Harbour (WorldAreas HeistHub), where its World panel pin leads.</summary>
    public const string HeistHub = "HeistHub";

    /// <summary>The Monastery of the Keepers (WorldAreas ChayulaLeague, area type 51), where the Brequel pin leads.</summary>
    public const string ChayulaHub = "ChayulaLeague";

    /// <summary>The Aspirants' Plaza (WorldAreas Labyrinth_Airlock), the World panel's Labyrinth pin.</summary>
    public const string LabyrinthPlaza = "Labyrinth_Airlock";

    static AreaVisitFlags VisitFlags = default!;

    /// <summary>The quest flags entering an area sets (AreaVisitFlags), and the areas with a World panel pin.</summary>
    public static AreaVisitFlags Visits => VisitFlags;

    // Lioneye's Watch without a capture: the town tile's .tmd record beachencampment_v01_01_v2_waypoint1 as the client
    // places it (TerrainTests.Town_area_transition_and_waypoint_placement; live capture 2026-10-18).
    static readonly WaypointObject TownFallback = new(256, 169, "Metadata/Terrain/Beach/Town_v2/beachencampment_v01_01_v2_waypoint1.ao",
        Rotation: 3 * MathF.PI / 2, Height: -357.52f);

    /// <summary>The area's waypoint, or null when it has none or its place is not known yet.</summary>
    public static WaypointObject? For(ushort hash, string id, uint seed)
    {
        // League hubs (the Azurite Mine Encampment, the Menagerie, The Sovereign) have a waypoint their tile places
        // but no WorldAreas waypoint bit of their own: the object is still sent, so it can be clicked; 0x4c cannot
        // light it (0x141fe3950). Waypoint.ot's on_or_create_state_active_1 runs PlayAnimation(inert), which drives
        // inert-attached particles on animated hub models (e.g. Deepwater/Waypoint/waypoint.ao) but throws a GEAL
        // [CRIT] on static/virtual tile waypoint models without an AnimationController (e.g. Menagerie_Hub).
        if (Areas.BitOf(hash) is null)
            return LoadCapture(id, seed) is { } hub
                ? ModelHasAnimationController(hub.Model) ? hub with { Active = 1 } : hub
                : null;
        var captured = LoadCapture(id, seed);
        if (captured is not null) return captured;
        return hash == AreaLayouts.LioneyesWatch ? TownFallback : null;
    }

    static bool ModelHasAnimationController(string? model)
    {
        if (string.IsNullOrWhiteSpace(model) || !model.EndsWith(".ao", StringComparison.OrdinalIgnoreCase)) return false;
        if (!File.Exists(GamePack.DefaultFile)) return false;
        if (GamePack.Default.TryRead(model) is not { Length: > 0 } bytes) return false;
        string text = bytes.Length >= 2 && bytes[0] == 0xff && bytes[1] == 0xfe
            ? Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2)
            : Encoding.UTF8.GetString(bytes);
        return text.Contains("AnimationController", StringComparison.Ordinal);
    }

    static WaypointObject? LoadCapture(string id, uint seed)
    {
        string file = $"{Folder}/{id}_seed{seed}.transitions.json";
        if (!File.Exists(file)) return Generated(id, seed);
        try
        {
            var data = JsonSerializer.Deserialize<CaptureFileData>(File.ReadAllText(file), Json);
            return FromCapture(data) ?? Generated(id, seed);
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            return Generated(id, seed);
        }
    }

    /// <summary>The waypoint the tile objects of a capture name, or null when the capture holds none.</summary>
    internal static WaypointObject? FromCapture(CaptureFileData? data) =>
        data?.Objects?.FirstOrDefault(o => o.ObjectType == WaypointObject.MetadataPath) is { } o
            ? new WaypointObject(o.X, o.Y, o.Model, o.Rotation, o.Z) : null;

    /// <summary>The waypoint the layout the Gateway generated itself places in the area, or null when it places none. A
    /// type extending the waypoint stands in for it (the Rogue Harbour's Gondolier); the first one placed is the area's.</summary>
    internal static WaypointObject? Generated(string id, uint seed) =>
        ServerLevels.For(id, seed)?.Objects.FirstOrDefault(o => ObjectTypes.IsWaypoint(o.Type)) is { } made
            ? new WaypointObject(made.X, made.Y, made.Model, made.Rotation, float.IsNaN(made.Z) ? null : made.Z) { Type = made.Type } : null;

    static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    internal sealed record CaptureFileData(List<CapturedObject>? Objects);
    internal sealed record CapturedObject(string? ObjectType, string? Model, int X, int Y, float Rotation, float? Z);
}
