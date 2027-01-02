using System.Text.Json;
using GameServer.Core.Protocol.Instance;
using GameServer.Core;

/// <summary>
/// Hideouts (Agents/docs/protocol/21-hideouts.md): every Hideouts.dat row with its area and default decoration, from
/// data/hideouts.json (scripts/re/atlas hideouts). A placed doodad's hash is an MtxTypeGameSpecific HASH32; the
/// HideoutDoodads row of that MtxTypeGameSpecific row gives its object type (InheritsFrom) and models
/// (Variation_AOFiles, picked by the placement's variation). Every character has the <see cref="Default"/> hideout.
/// </summary>
public static class HideoutCatalog
{
    /// <summary>Fills this type's game data at startup (the world loader, before the Gateway listens).</summary>
    public static void LoadGameData()
    {
        DoodadTypeIndex = DoodadTypes();
        LoadFixedGroupsAndNpcs();
        Devices = LoadDevices();
        Spawns = LoadPortalSpawns();
        CollisionRadii = LoadCollisionRadii();
        (HideoutMusicRows, HideoutMusicHashByRow, HideoutMusicRowByHash) = LoadHideoutMusicData();
        All = LoadAll();
        (ClaimInfos, MtxRowSet) = LoadClaimMetadata();
        ObjectTypes = LoadObjectTypes();
    }

    /// <summary>The first campaign hideout (Hideouts row 0, found in The Dread Thicket): every character's.</summary>
    public const string DefaultArea = "HideoutForest";
    public const string CraftingBenchType = "Metadata/Terrain/Missions/Hideouts/Objects/HideoutCraftingBench";
    public const string ItemDisplayCaseType = "Metadata/MiscellaneousObjects/Hideout/ItemDisplayCase";
    public const string MannequinMaleType = "Metadata/MiscellaneousObjects/Hideout/MannequinMale";

    public static bool IsMannequin(string? type) =>
        type is { Length: > 0 } && (type == MannequinMaleType || type.Contains("Mannequin", StringComparison.OrdinalIgnoreCase));

    /// <summary>The standard bench, to the screen-left of the guild stash in the isometric grid.</summary>
    public static Doodad? BenchBesideGuild(Hideout hideout, int guildX, int guildY, Func<int, int, bool>? walkable)
    {
        if (hideout.First(CraftingBenchType) is not { } bench) return null;
        foreach (var (dx, dy) in new[] { (-12, 12), (-16, 16), (-12, 8), (-8, 12) })
        {
            int x = guildX + dx, y = guildY + dy;
            bool clear = x >= 2 && y >= 2;
            for (int ox = -2; clear && ox <= 2; ox++)
                for (int oy = -2; clear && oy <= 2; oy++) clear = walkable?.Invoke(x + ox, y + oy) ?? true;
            if (clear) return bench with { X = x, Y = y };
        }
        return null;
    }

    /// <summary>A doodad of a hideout's decoration, in area grid cells; Rotation in radians (the file's r / 65536 turns).</summary>
    public sealed record Doodad(string Name, uint Hash, string? Type, string? Model, int X, int Y, float Rotation, int Variation)
    {
        public bool Mirrored { get; init; }
        public double CollisionRadius { get; init; }
    }

    /// <summary>One hideout: Hash16 is its Hideouts.dat key (the Player component's), AreaHash16 its WorldAreas row's.</summary>
    public sealed record Hideout(int Row, ushort Hash16, string AreaId, ushort AreaHash16, string Name, IReadOnlyList<Doodad> Doodads)
    {
        public Doodad? First(string type) => Doodads.FirstOrDefault(d => d.Type == type);
    }

    /// <summary>A discoverable hideout's claim metadata from Hideouts.dat (spawn areas and claim subarea).</summary>
    public sealed record ClaimInfo(int Row, string AreaId, string Name, string? ClaimAreaId, IReadOnlyList<string> SpawnAreaIds, bool IsCampaign, bool IsMtx);

    static IReadOnlyList<Hideout> All = default!;
    static IReadOnlyList<ClaimInfo> ClaimInfos = [];
    static HashSet<int> MtxRowSet = [];

    static IReadOnlyList<Hideout> LoadAll()
    {
        var list = Load();
        Console.WriteLine(list.Count == 0
            ? "[gateway] hideouts: no hideout_layouts table in client.db, hideouts are off"
            : $"[gateway] hideouts: {list.Count}, default {DefaultOf(list)?.Name ?? "none"}");
        return list;
    }

    static (IReadOnlyList<ClaimInfo> Claims, HashSet<int> MtxRows) LoadClaimMetadata()
    {
        var claims = new List<ClaimInfo>();
        var mtxRows = new HashSet<int>();
        if (!ClientTables.Has("Hideouts") || !ClientTables.Has("WorldAreas")) return (claims, mtxRows);
        var areas = ClientTables.Table("WorldAreas");
        string? AreaId(int? row) => row is >= 0 and int r && r < areas.Count ? areas[r].Text("Id") : null;
        string AreaName(int? row) => row is >= 0 and int r && r < areas.Count ? areas[r].Text("Name") ?? "" : "";
        foreach (var h in ClientTables.Table("Hideouts"))
        {
            if (!h.Bool("IsEnabled")) continue;
            bool isMtx = h.IntOrNull("UnlockMtx") is not null;
            if (isMtx) mtxRows.Add(h.Index);
            string? hideoutArea = AreaId(h.IntOrNull("HideoutArea"));
            if (string.IsNullOrEmpty(hideoutArea)) continue;
            int? claimRow = h.IntOrNull("ClaimSideArea");
            string? claimArea = claimRow is > 0 ? AreaId(claimRow) : null;
            var spawnAreas = h.Ints("SpawnAreas").Select(r => AreaId(r)).Where(id => !string.IsNullOrEmpty(id)).Cast<string>().ToList();
            if (!isMtx && (claimArea is not null || spawnAreas.Count > 0))
                claims.Add(new(h.Index, hideoutArea, AreaName(h.IntOrNull("HideoutArea")), claimArea, spawnAreas, !h.Bool("NotActsArea"), false));
        }
        return (claims, mtxRows);
    }

    public static IReadOnlyList<Hideout> Hideouts => All;
    public static IReadOnlyList<ClaimInfo> Claims => ClaimInfos;

    /// <summary>True when Hideouts.dat row <paramref name="row"/> is a shop/MTX template (<c>UnlockMtx</c> non-null).</summary>
    public static bool IsMtx(int row) => MtxRowSet.Contains(row);

    /// <summary>All exported personal template rows (campaign + map + MTX).</summary>
    public static byte[] OwnedRows => SelectableRows(Hideouts);

    /// <summary>All exported MTX hideout template rows (<c>UnlockMtx</c> non-null).</summary>
    public static byte[] MtxRows => SelectableRows(Hideouts.Where(h => MtxRowSet.Contains(h.Row)));

    public static byte[] SelectableRows(IEnumerable<Hideout> hideouts) =>
        [.. hideouts.Select(h => h.Row).Where(row => row is >= 0 and <= 255).Distinct().Order().Select(row => (byte)row)];

    /// <summary>The hideout whose area this is, or null.</summary>
    public static Hideout? ByArea(ushort areaHash16)
    {
        var hideouts = Hideouts;
        for (int i = 0; i < hideouts.Count; i++)
            if (hideouts[i].AreaHash16 == areaHash16) return hideouts[i];
        return null;
    }

    /// <summary>The hideout whose area Id this is, or null (no fallback to <see cref="Default"/>).</summary>
    public static Hideout? ByAreaId(string? areaId) =>
        string.IsNullOrWhiteSpace(areaId) ? null : Hideouts.FirstOrDefault(h => string.Equals(h.AreaId, areaId, StringComparison.OrdinalIgnoreCase));

    /// <summary>The discoverable hideout that can spawn in <paramref name="spawnAreaId"/> (e.g. <c>1_2_13</c> → Lush Hideout), or null.</summary>
    public static ClaimInfo? ClaimForSpawnArea(string spawnAreaId) =>
        ClaimInfos.FirstOrDefault(c => c.SpawnAreaIds.Any(s => string.Equals(s, spawnAreaId, StringComparison.OrdinalIgnoreCase)));

    /// <summary>The discoverable hideout whose <c>ClaimSideArea</c> is <paramref name="claimAreaId"/>, or null.</summary>
    public static ClaimInfo? ClaimForClaimArea(string claimAreaId) =>
        ClaimInfos.FirstOrDefault(c => string.Equals(c.ClaimAreaId, claimAreaId, StringComparison.OrdinalIgnoreCase));

    public static Hideout? Default => DefaultOf(Hideouts);

    public static Hideout? Selected(string? area) => Hideouts.FirstOrDefault(h => h.AreaId == area) ?? Default;

    static Hideout? DefaultOf(IReadOnlyList<Hideout> list) => list.FirstOrDefault(h => h.AreaId == DefaultArea) ?? list.FirstOrDefault();

    /// <summary>The hideout's waypoint as the waypoint object (its variation's model), or null.</summary>
    public static WaypointObject? Waypoint(Hideout h) =>
        h.First(WaypointObject.MetadataPath) is { } d
            ? new WaypointObject(d.X, d.Y, d.Model, d.Rotation, Hideout: new HideoutDoodad(d.Hash, (byte)d.Variation)) : null;

    /// <summary>The doodad of a hideout's template the server creates besides the waypoint and stash: the map device
    /// (21-hideouts.md §2), or the variant the owner placed instead.</summary>
    public static bool IsPlaced(Doodad d) => d.Type is { } type && IsMapDevice(type)
        && !d.Name.StartsWith("deco:", StringComparison.Ordinal);

    const string DivinePlinthMapDeviceType =
        "Metadata/Terrain/Hideouts/Divine/Tiles/DivineMapDevice/Divive_Plinth_Map_Device";

    /// <summary>A map device type: the templates' own (…MappingDevice), the Decorations panel's variants, and every
    /// type in <c>FixedHideoutDoodadTypes</c> <c>"MapDevice"</c> (including row 1812).</summary>
    public static bool IsMapDevice(string type) => type.EndsWith("MappingDevice", StringComparison.Ordinal)
        || type.Contains("/MapDeviceVariants/", StringComparison.Ordinal)
        || type.StartsWith("Metadata/MapDevices/", StringComparison.Ordinal)
        || type == DivinePlinthMapDeviceType
        || MapDeviceTypes.Contains(type);

    // Our own cells for some doodads, replacing the decoration's: (hideout area, doodad name) → cell. The Lush Hideout's
    // map device stands far out at (449, 460) in its decoration; the user picked (257, 283), near the waypoint (2026-10-20).
    static readonly Dictionary<(string Area, string Name), (int X, int Y)> Moved = new()
    {
        [(DefaultArea, "Map Device")] = (257, 283),
    };

    /// <summary>Looks up a decoration by MtxTypeGameSpecific HASH32 (from HideoutDoodads).</summary>
    public static (string? Type, string[]? Models)? DoodadByHash(uint hash) =>
        DoodadTypeIndex.TryGetValue(hash, out var entry) ? entry : null;

    /// <summary>Variation count for a <c>HideoutDoodads</c> hash: <c>__col10</c> override (client row <c>+0x5c</c>)
    /// when positive, otherwise <c>Variation_AOFiles.Length</c>, clamped to at least 1.</summary>
    public static int VariationCount(uint hash)
    {
        int overrideCount = DoodadVariationOverrides.GetValueOrDefault(hash);
        if (overrideCount > 0) return overrideCount;
        int models = DoodadTypeIndex.TryGetValue(hash, out var entry) ? (entry.Models?.Length ?? 0) : 0;
        return Math.Max(1, models);
    }

    /// <summary>Clamps <paramref name="variation"/> to <c>[0, VariationCount(hash) - 1]</c>, wrapping invalid values
    /// to 0.</summary>
    public static byte ClampVariation(uint hash, byte variation) =>
        variation < VariationCount(hash) ? variation : (byte)0;

    /// <summary>Returns the clamped model path from <c>Variation_AOFiles</c> for <paramref name="hash"/> and
    /// <paramref name="variation"/>, or null when the row has no models.</summary>
    public static string? ModelForVariation(uint hash, int variation)
    {
        if (!DoodadTypeIndex.TryGetValue(hash, out var entry) || entry.Models is not { Length: > 0 } models)
            return null;
        int clamped = variation >= 0 && variation <= byte.MaxValue ? ClampVariation(hash, (byte)variation) : 0;
        return models[Math.Clamp(clamped, 0, models.Length - 1)];
    }

    /// <summary>0-based index of <c>"HideoutDoodad"</c> in <see cref="TypeOf"/>'s components, or -1 if
    /// absent.</summary>
    public static int HideoutDoodadComponentIndex(string? type)
    {
        if (type is null || TypeOf(type) is not var (components, _)) return -1;
        for (int i = 0; i < components.Count; i++)
            if (components[i] == "HideoutDoodad") return i;
        return -1;
    }

    /// <summary>Returns the <c>FixedHideoutDoodadTypes</c> group and whether <paramref name="hash"/> is its base
    /// row.</summary>
    public static (string GroupId, bool IsBase)? FixedGroupByHash(uint hash) =>
        FixedGroupsByHash.TryGetValue(hash, out var info) ? info : null;

    /// <summary>Returns the <c>MtxTypeGameSpecific.HASH32</c> of a <c>FixedHideoutDoodadTypes</c> group's base
    /// row.</summary>
    public static uint? FixedBaseHash(string groupId) =>
        FixedBaseHashes.TryGetValue(groupId, out uint hash) ? hash : null;

    /// <summary>Maps an <c>InheritsFrom</c> metadata path to its <c>MtxTypeGameSpecific.HASH32</c> (preferring base
    /// rows from <c>FixedHideoutDoodadTypes</c>, then <c>HideoutDoodads</c>).</summary>
    public static uint? DoodadHashByType(string type) =>
        DoodadHashesByType.TryGetValue(type, out uint hash) ? hash : null;

    /// <summary>Returns the canonical hideout NPC ID for any <c>HideoutDoodads</c> hash referenced by
    /// <c>HideoutNPCs</c> (or matching a known hideout NPC ID / <c>CadiroHideout</c>).</summary>
    public static string? HideoutNpcIdByHash(uint hash) =>
        HideoutNpcIdsByHash.TryGetValue(hash, out var npcId) ? npcId : null;

    /// <summary>A map device's separate button (the object a click on opens the device, e.g. the Eldritch Reaper's
    /// brazier), from MapDevices.dat: the row whose HideoutDoodads row is the device's names the button's MiscObjects row
    /// and its offset from the device in grid cells (unrotated). A variation's row is the doodad's row its model names
    /// (hideout_device_variations: the Hallowed Library's), else the row of the variation's own number (the template
    /// device's Hideout_Small, without a button, is CartographyDevice2.ao); a doodad with one row (Sun, Bloodlord) uses
    /// it for every variation. Null for a variation without one.</summary>
    public static (string Type, int Dx, int Dy)? MapDeviceButton(uint hash, int variation) =>
        Devices.TryGetValue((hash, variation), out var d) && d.Button is { } type ? (type, d.Dx, d.Dy) : null;

    /// <summary>The MapDevices.dat row (the client's <c>map_device_type</c> stat) for a map device doodad and variation,
    /// or 1 (the template small device) when the model has no row.</summary>
    public static int MapDeviceType(uint hash, int variation) =>
        Devices.TryGetValue((hash, variation), out var d) ? d.Row : 1;

    /// <summary>The radius in grid cells of the ring a device variation's portals stand on when its model sets no places
    /// of its own (<see cref="PortalSpawns"/>): MapDevices.dat __col2 of the same row as the button (18 for the template
    /// device's small model, 36 for the large one, 24 to 46 for the bigger variants: outside their hulls). Null without a row.</summary>
    public static int? MapDevicePortalRadius(uint hash, int variation) =>
        Devices.TryGetValue((hash, variation), out var d) && d.Radius > 0 ? d.Radius : null;

    /// <summary>For a device variation that opens one portal at a time, the delay in ms before the next portal appears
    /// after one is taken; null for the others, which open all six at once. MapDevices.dat __col10 of the same row as the
    /// button marks them (Atzoatl, Champion's Podium, Relic of the Precursors, the small Expedition device …): the models
    /// that set portal places give all six the same place, and Atzoatl's script turns the device to its next gem when a
    /// portal is consumed. __col11 is taken as that delay (Atzoatl 3500, the small Expedition device 3500).</summary>
    public static int? MapDeviceNextPortalMs(uint hash, int variation) =>
        Devices.TryGetValue((hash, variation), out var d) && d.OneAtATime ? d.NextPortalMs : null;

    /// <summary>The device's <c>MapDevices.dat</c> row (S→C 0x008f's +0x2e kind, e.g. 56 for ChampionsPodiumMapDeviceSmall).</summary>
    public static byte? MapDeviceKind(uint hash, int variation) =>
        Devices.TryGetValue((hash, variation), out var d) && d.Row is >= 0 and <= byte.MaxValue ? (byte)d.Row : null;

    /// <summary>The <c>HideoutDoodads.dat</c> row of a placed doodad's MtxTypeGameSpecific hash (S→C 0x02c9 HideoutRules).</summary>
    public static int? DoodadRow(uint hash) => DoodadRows.TryGetValue(hash, out int row) ? row : null;

    /// <summary>The places a map device model sets for its portals (its on_game_object_set portal_spawn_locations, else its
    /// doodad type's .ot; grid cells from the device, unrotated) with their facings in degrees where it gives them; empty
    /// when neither sets them.
    /// hideout_portal_spawns (scripts/re/atlas hideouts).</summary>
    public static IReadOnlyList<(int Dx, int Dy, double? Degrees)> PortalSpawns(string? model) =>
        model is not null && Spawns.TryGetValue(model, out var s) ? s : [];

    static Dictionary<string, List<(int, int, double?)>> Spawns = default!;

    static Dictionary<string, List<(int, int, double?)>> LoadPortalSpawns()
    {
        var result = new Dictionary<string, List<(int, int, double?)>>(StringComparer.Ordinal);
        foreach (var r in ClientTables.TableOrEmpty("hideout_portal_spawns").OrderBy(r => r.Int("ord")))
        {
            if (r.TextOrNull("model") is not { } model) continue;
            if (!result.TryGetValue(model, out var list)) result[model] = list = [];
            list.Add((r.Int("x"), r.Int("y"), r.RealOrNull("orientation")));
        }
        return result;
    }

    sealed record DeviceRow(string? Button, int Dx, int Dy, int Radius, bool OneAtATime, int NextPortalMs, int Row);

    static Dictionary<(uint Hash, int Variation), DeviceRow> Devices = default!;

    static Dictionary<(uint, int), DeviceRow> LoadDevices()
    {
        var result = new Dictionary<(uint, int), DeviceRow>();
        if (!ClientTables.Has("MapDevices") || !ClientTables.Has("MiscObjects") || !ClientTables.Has("HideoutDoodads")
            || !ClientTables.Has("MtxTypeGameSpecific")) return result;
        var hashOfRow = ClientTables.Table("MtxTypeGameSpecific").Select(r => r.UInt("HASH32")).ToList();
        var doodads = ClientTables.Table("HideoutDoodads").ToList();
        var doodadHash = doodads
            .Select(r => r.IntOrNull("MtxTypeGameSpecific") is (>= 0 and int g) && g < hashOfRow.Count ? hashOfRow[g] : (uint?)null).ToList();
        var misc = ClientTables.Table("MiscObjects").Select(r => r.TextOrNull("EffectVirtualPath")).ToList();
        var rowsOf = new Dictionary<int, List<DeviceRow>>();
        foreach (var r in ClientTables.Table("MapDevices"))
        {
            if (r.IntOrNull("HideoutDoodan") is not (>= 0 and int doodad) || doodad >= doodadHash.Count) continue;
            var offset = r.Ints("__col5");
            string? button = r.IntOrNull("MiscObject") is (>= 0 and int m) && m < misc.Count && misc[m] is { Length: > 0 } type
                && offset.Length >= 2 ? type : null;
            if (!rowsOf.TryGetValue(doodad, out var rows)) rowsOf[doodad] = rows = [];
            rows.Add(new(button, button is null ? 0 : offset[0], button is null ? 0 : offset[1], r.IntOrNull("__col2") ?? 0,
                r.BoolOrNull("__col10") == true, Math.Max(0, r.IntOrNull("__col11") ?? 0), r.Index));
        }
        var rowOfModel = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var r in ClientTables.TableOrEmpty("hideout_device_variations")) rowOfModel.TryAdd(r.Text("model")!, r.Int("variation"));
        foreach (var (doodad, rows) in rowsOf)
        {
            if (doodadHash[doodad] is not uint hash) continue;
            var models = doodads[doodad].Texts("Variation_AOFiles");
            for (int variation = 0; variation < Math.Max(models.Length, rows.Count); variation++)
            {
                int row = rows.Count == 1 ? 0
                    : variation < models.Length && rowOfModel.TryGetValue(models[variation], out int named) ? named : variation;
                if (row < rows.Count) result.TryAdd((hash, variation), rows[row]);
            }
        }
        return result;
    }

    /// <summary>Collision hull radius for a hideout decoration model, or 0 when none is extracted.</summary>
    public static double CollisionRadius(string? model) =>
        model is not null && CollisionRadii.TryGetValue(model, out double r) ? r : 0;

    /// <summary>Returns the track name for a Music.dat row valid in hideouts (or 0xffff default), else null.</summary>
    public static string? HideoutMusicName(ushort row) =>
        row == InstanceHideoutEditing.DefaultMusicRow
            ? HideoutMusicRows.GetValueOrDefault((ushort)0) ?? "Default Hideout Music"
            : HideoutMusicRows.TryGetValue(row, out var name) ? name : null;

    /// <summary>Returns the Music.dat HASH16 for a hideout music row (or 0 for default/unknown).</summary>
    public static ushort HideoutMusicHash(ushort row) =>
        row != InstanceHideoutEditing.DefaultMusicRow && HideoutMusicHashByRow.TryGetValue(row, out ushort hash) ? hash : (ushort)0;

    /// <summary>Resolves a Music.dat HASH16 to its hideout music row (0 → 0xffff default), or null when unavailable.</summary>
    public static ushort? HideoutMusicRowByHash16(ushort hash16) =>
        hash16 == 0 ? InstanceHideoutEditing.DefaultMusicRow
            : HideoutMusicRowByHash.TryGetValue(hash16, out ushort row) ? row : null;

    static Dictionary<uint, (string? Type, string[]? Models)> DoodadTypeIndex = default!;
    static Dictionary<string, double> CollisionRadii = default!;
    static Dictionary<ushort, string> HideoutMusicRows = default!;
    static Dictionary<ushort, ushort> HideoutMusicHashByRow = default!;
    static Dictionary<ushort, ushort> HideoutMusicRowByHash = default!;

    static Dictionary<string, double> LoadCollisionRadii()
    {
        var radii = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var r in ClientTables.TableOrEmpty("hideout_collision_radii")) radii.TryAdd(r.Text("model")!, r.Real("radius"));
        return radii;
    }

    static (Dictionary<ushort, string> Names, Dictionary<ushort, ushort> HashByRow, Dictionary<ushort, ushort> RowByHash) LoadHideoutMusicData()
    {
        var rows = new Dictionary<ushort, string>();
        var hashByRow = new Dictionary<ushort, ushort>();
        var rowByHash = new Dictionary<ushort, ushort>();
        if (!ClientTables.Has("Music")) return (rows, hashByRow, rowByHash);
        foreach (var r in ClientTables.Table("Music"))
        {
            if (r.Index is >= 0 and <= ushort.MaxValue && r.Bool("IsAvailableInHideout"))
            {
                ushort row = (ushort)r.Index;
                rows[row] = r.Text("Name") is { Length: > 0 } name ? name : (r.Text("Id") ?? $"Track {r.Index}");
                int h = r.Int("HASH16");
                if (h is > 0 and <= ushort.MaxValue)
                {
                    ushort hash = (ushort)h;
                    hashByRow[row] = hash;
                    rowByHash.TryAdd(hash, row);
                }
            }
        }
        return (rows, hashByRow, rowByHash);
    }

    /// <summary>An object type's deserialized components and shared-state count (the object_types table), or null.</summary>
    /// <remarks>A HideoutObject built from this also needs the type's <see cref="SharedTimers"/> (#2031).</remarks>
    public static (IReadOnlyList<string> Components, IReadOnlyList<string> SharedStates)? TypeOf(string type) =>
        ObjectTypes.TryGetValue(type, out var t) ? (t.Components, t.SharedStates) : null;

    /// <summary>An object type's define_shared_timer count (the object_types table; 0 when unknown). The client's
    /// StateMachine reader refuses a blob whose timer count differs from the type's (e.g. the Djinn map devices' countdown).</summary>
    public static int SharedTimers(string type) => ObjectTypes.TryGetValue(type, out var t) ? t.SharedTimers : 0;

    static Dictionary<string, (IReadOnlyList<string> Components, IReadOnlyList<string> SharedStates, int SharedTimers)> ObjectTypes = default!;

    static Dictionary<string, (IReadOnlyList<string> Components, IReadOnlyList<string> SharedStates, int SharedTimers)> LoadObjectTypes()
    {
        var result = new Dictionary<string, (IReadOnlyList<string> Components, IReadOnlyList<string> SharedStates, int SharedTimers)>(StringComparer.Ordinal);
        var doodadTypes = DoodadTypeIndex.Values.Select(v => v.Type).OfType<string>()
            .Concat(Devices.Values.Select(d => d.Button).OfType<string>()).ToHashSet(StringComparer.Ordinal);
        var sharedStates = ClientTables.TableOrEmpty("object_type_shared_states").By("type");
        foreach (var (type, t) in global::ObjectTypes.All())
        {
            if (!type.Contains("Hideout", StringComparison.OrdinalIgnoreCase) && !doodadTypes.Contains(type)) continue;
            result[type] = (global::ObjectTypes.Components(t), [.. sharedStates[t.Index].Select(s => s.Text("name")!)],
                t.IsNull("shared_timers") ? 0 : t.Texts("shared_timers").Length);
        }
        return result;
    }

    // client.db's hideout_layouts, hideout_doodads and hideout_collision_radii (data/hideouts.json from scripts/re/atlas).
    public static List<Hideout> Load()
    {
        if (ClientTables.TableOrNull("hideout_layouts") is not { } layouts) return [];
        var doodadTypes = DoodadTypeIndex ?? DoodadTypes();
        var doodadsOf = ClientTables.TableOrEmpty("hideout_doodads").By("hideout");
        var radii = CollisionRadii ?? LoadCollisionRadii();
        var result = new List<Hideout>();
        foreach (var h in layouts)
        {
            var doodads = new List<Doodad>();
            foreach (var d in doodadsOf[h.Index])
            {
                uint hash = d.UInt("hash");
                int fv = d.Int("fv");
                var (type, models) = doodadTypes.GetValueOrDefault(hash);
                string? model = models is { Length: > 0 } ? models[Math.Clamp(fv, 0, models.Length - 1)] : null;
                doodads.Add(new Doodad(d.Text("name") ?? "", hash, type, model, d.Int("x"), d.Int("y"), d.Int("r") / 65536f * 2 * MathF.PI, fv)
                {
                    CollisionRadius = model is not null ? radii.GetValueOrDefault(model) : 0
                });
            }
            string area = h.Text("area") ?? "";
            for (int i = 0; i < doodads.Count; i++)
                if (Moved.TryGetValue((area, doodads[i].Name), out var cell)) doodads[i] = doodads[i] with { X = cell.X, Y = cell.Y };
            result.Add(new Hideout(h.Int("row"), (ushort)h.Int("hash16"), area, (ushort)h.Int("areaHash16"), h.Text("name") ?? "", doodads));
        }
        return result;
    }

    static Dictionary<uint, int> DoodadRows = new();
    static Dictionary<uint, int> DoodadVariationOverrides = new();
    static Dictionary<uint, (string GroupId, bool IsBase)> FixedGroupsByHash = new();
    static Dictionary<string, uint> FixedBaseHashes = new(StringComparer.Ordinal);
    static Dictionary<string, uint> DoodadHashesByType = new(StringComparer.Ordinal);
    static HashSet<string> MapDeviceTypes = new(StringComparer.Ordinal);
    static Dictionary<uint, string> HideoutNpcIdsByHash = new();

    // MtxTypeGameSpecific HASH32 → (HideoutDoodads InheritsFrom, Variation_AOFiles).
    static Dictionary<uint, (string? Type, string[]? Models)> DoodadTypes()
    {
        var result = new Dictionary<uint, (string?, string[]?)>();
        DoodadRows = new();
        DoodadVariationOverrides = new();
        if (!ClientTables.Has("MtxTypeGameSpecific") || !ClientTables.Has("HideoutDoodads")) return result;
        var hashOfRow = ClientTables.Table("MtxTypeGameSpecific").Select(r => r.UInt("HASH32")).ToList();
        foreach (var r in ClientTables.Table("HideoutDoodads"))
        {
            if (r.IntOrNull("MtxTypeGameSpecific") is not (>= 0 and int row) || row >= hashOfRow.Count) continue;
            uint hash = hashOfRow[row];
            result.TryAdd(hash, (r.Text("InheritsFrom"), r.Texts("Variation_AOFiles")));
            DoodadRows.TryAdd(hash, r.Index);
            if (r.IntOrNull("__col10") is > 0 and int countOverride)
                DoodadVariationOverrides.TryAdd(hash, countOverride);
        }
        return result;
    }

    static void LoadFixedGroupsAndNpcs()
    {
        FixedGroupsByHash = new();
        FixedBaseHashes = new(StringComparer.Ordinal);
        DoodadHashesByType = new(StringComparer.Ordinal);
        MapDeviceTypes = new(StringComparer.Ordinal);
        HideoutNpcIdsByHash = new();
        if (!ClientTables.Has("MtxTypeGameSpecific") || !ClientTables.Has("HideoutDoodads")) return;
        var hashOfRow = ClientTables.Table("MtxTypeGameSpecific").Select(r => r.UInt("HASH32")).ToList();
        var doodads = ClientTables.Table("HideoutDoodads").ToList();
        uint? HashOfDoodad(int row) => row >= 0 && row < doodads.Count
            && doodads[row].IntOrNull("MtxTypeGameSpecific") is (>= 0 and int mtx) && mtx < hashOfRow.Count
                ? hashOfRow[mtx] : null;

        const string genericHideoutDoodadType = "Metadata/MiscellaneousObjects/HideoutDoodad";
        if (ClientTables.Has("FixedHideoutDoodadTypes"))
        {
            foreach (var r in ClientTables.Table("FixedHideoutDoodadTypes"))
            {
                if (r.TextOrNull("Id") is not { Length: > 0 } groupId) continue;
                int baseRow = r.IntOrNull("BaseTypeHideoutDoodadsKey") ?? -1;
                if (baseRow >= 0 && HashOfDoodad(baseRow) is uint baseHash)
                {
                    FixedBaseHashes.TryAdd(groupId, baseHash);
                    FixedGroupsByHash[baseHash] = (groupId, true);
                    if (doodads[baseRow].TextOrNull("InheritsFrom") is { Length: > 0 } baseType
                        && baseType != genericHideoutDoodadType)
                        DoodadHashesByType.TryAdd(baseType, baseHash);
                    if (groupId == "MapDevice"
                        && doodads[baseRow].TextOrNull("InheritsFrom") is { Length: > 0 } baseDevType)
                        MapDeviceTypes.Add(baseDevType);
                }
                foreach (int key in r.Ints("HideoutDoodadsKeys"))
                {
                    if (key < 0 || key >= doodads.Count) continue;
                    if (groupId == "MapDevice" && doodads[key].TextOrNull("InheritsFrom") is { Length: > 0 } devType)
                        MapDeviceTypes.Add(devType);
                    if (HashOfDoodad(key) is uint hash)
                    {
                        if (key == baseRow) FixedGroupsByHash[hash] = (groupId, true);
                        else FixedGroupsByHash.TryAdd(hash, (groupId, false));
                    }
                }
            }
        }

        foreach (var r in doodads)
        {
            if (r.IntOrNull("MtxTypeGameSpecific") is not (>= 0 and int mtx) || mtx >= hashOfRow.Count) continue;
            if (r.TextOrNull("InheritsFrom") is { Length: > 0 } type && type != genericHideoutDoodadType)
                DoodadHashesByType.TryAdd(type, hashOfRow[mtx]);
        }

        var knownNpcIds = new HashSet<string>(StringComparer.Ordinal) { "Metadata/NPC/Epilogue/CadiroHideout" };
        if (ClientTables.Has("HideoutNPCs") && ClientTables.Has("NPCs"))
        {
            var npcs = ClientTables.Table("NPCs").ToList();
            foreach (var r in ClientTables.Table("HideoutNPCs"))
            {
                if (r.IntOrNull("Hideout_NPCsKey") is not (>= 0 and int npcRow) || npcRow >= npcs.Count) continue;
                if (npcs[npcRow].TextOrNull("Id") is not { Length: > 0 } rawNpcId) continue;
                string canonical = HideoutUnlockCatalog.CanonicalHideoutNpcId(rawNpcId);
                knownNpcIds.Add(canonical);
                if (r.IntOrNull("HideoutDoodadsKey") is int doodadRow && HashOfDoodad(doodadRow) is uint npcHash)
                    HideoutNpcIdsByHash.TryAdd(npcHash, canonical);
            }
        }
        foreach (var r in doodads)
        {
            if (r.TextOrNull("InheritsFrom") is not { Length: > 0 } type || !knownNpcIds.Contains(type)) continue;
            if (r.IntOrNull("MtxTypeGameSpecific") is not (>= 0 and int mtx) || mtx >= hashOfRow.Count) continue;
            HideoutNpcIdsByHash.TryAdd(hashOfRow[mtx], HideoutUnlockCatalog.CanonicalHideoutNpcId(type));
        }
    }
}
