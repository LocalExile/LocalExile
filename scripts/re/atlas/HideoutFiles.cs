using System.Text;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Text.Json;
using GameServer.Core;
using GameServer.Data.Terrain.Generation;

namespace Atlas;

/// <summary>
/// data/hideouts.json: every Hideouts.dat row with its area and the doodads of its default decoration (the row's
/// HideoutFile, e.g. Metadata/Terrain/Missions/Hideouts/Forest/decoration.hideout). A .hideout file is JSON whose
/// "doodads" object repeats keys (one per placed doodad, named after the doodad), so it is read as a token stream.
/// Each doodad: hash (MtxTypeGameSpecific HASH32), grid x / y, r (rotation, 65536 = a full turn), fv (variation: index
/// into HideoutDoodads Variation_AOFiles). The Gateway resolves the hashes (HideoutCatalog).
/// Agents/docs/protocol/21-hideouts.md §2.
/// </summary>
static class HideoutFiles
{
    public static void Run(GameFiles files, List<AreaRow> areas, string root, string output)
    {
        var table = ClientTable.Load(Path.Combine(root, "data", "client.db"), "Hideouts");
        var list = new List<object>();
        int doodads = 0;
        foreach (var h in table)
        {
            int row = h.Index;
            string file = h.Text("HideoutFile") ?? "";
            int areaRow = h.IntOrNull("HideoutArea") ?? -1;
            if (areaRow < 0 || areaRow >= areas.Count) continue;
            var area = areas[areaRow];
            var placed = files.Bytes(file) is { } bytes ? Parse(bytes) : null;
            if (placed is null) Console.WriteLine($"hideout {row} {area.Id}: {file} missing or unreadable");
            doodads += placed?.Count ?? 0;
            int hash = h.Int("HASH16");
            list.Add(new { row, hash16 = hash, area = area.Id, areaHash16 = area.Hash16, name = area.Name, file, doodads = placed ?? [] });
        }
        var models = StationaryModels(root);
        File.WriteAllText(output, JsonSerializer.Serialize(new
        {
            note = "Hideouts.dat rows with their area and default decoration (HideoutFile): doodads with MtxTypeGameSpecific hash, grid x/y, rotation r (65536 = a turn), variation fv. scripts/re/atlas hideouts.",
            hideouts = list,
            collisionRadii = StationaryCollisionRadii(files, models),
            collisionHulls = StationaryCollisionHulls(files, models),
            portalSpawns = PortalSpawns(files, root),
            deviceVariations = DeviceVariations(files, root),
        }, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
        Console.WriteLine($"{output}: {list.Count} hideouts, {doodads} doodads");
        if (files.Missing.Count > 0) Console.WriteLine($"missing: {string.Join(", ", files.Missing.Keys)}");
    }

    static HashSet<string> StationaryModels(string root)
    {
        var models = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in ClientTable.Load(Path.Combine(root, "data", "client.db"), "HideoutDoodads"))
        {
            string type = row.Text("InheritsFrom") ?? "";
            // Map devices: the templates' (…MappingDevice) and the Decorations panel's variants, which replace them.
            if (!type.EndsWith("MappingDevice", StringComparison.Ordinal) && !type.Contains("/MapDeviceVariants/", StringComparison.Ordinal)
                && !type.StartsWith("Metadata/MapDevices/", StringComparison.Ordinal)
                && !type.EndsWith("HideoutCraftingBench", StringComparison.Ordinal)) continue;
            foreach (var model in row.Texts("Variation_AOFiles")) models.Add(model);
        }
        // object-types.json: the generator's fresh output when extract-data just wrote it, else client.db's object_types.
        string objectTypes = Path.Combine(root, "data", "object-types.json");
        if (File.Exists(objectTypes))
        {
            using var types = JsonDocument.Parse(File.ReadAllBytes(objectTypes));
            foreach (var type in types.RootElement.GetProperty("types").EnumerateArray())
                if (type.TryGetProperty("positioned", out var p) && p.TryGetProperty("static", out var isStatic)
                    && isStatic.GetString() == "true" && type.TryGetProperty("animated_object", out var model)
                    && model.GetString() is { Length: > 0 } path) models.Add(path);
        }
        else
            foreach (var type in ClientTable.Load(Path.Combine(root, "data", "client.db"), "object_types"))
                if (type.TextOrNull("positioned_static") == "true"
                    && type.TextOrNull("animated_object") is { Length: > 0 } path) models.Add(path);
        return models;
    }

    static Dictionary<string, List<object>> StationaryCollisionHulls(GameFiles files, HashSet<string> models)
    {
        var result = new Dictionary<string, List<object>>(StringComparer.Ordinal);
        string? ReadModelText(string path) => ModelText(files, path);
        foreach (string path in models.Order(StringComparer.Ordinal))
        {
            if (DoodadHull.Load(ReadModelText, path) is not { IsEmpty: false } hull) continue;
            // FUN_141e06e40 enables only the default unnamed section (Sections[0]); named sections start disabled.
            var section = hull.Sections[0];
            var shapes = new List<object>();
            for (int layer = 0; layer <= 1; layer++)
            {
                foreach (var tri in section.Triangles[layer])
                    shapes.Add(new { layer, kind = "tri", coords = tri });
                foreach (var (cx, cy, r) in section.Circles[layer])
                    shapes.Add(new { layer, kind = "circle", coords = new[] { cx, cy, r } });
            }
            if (shapes.Count > 0) result[path] = shapes;
        }
        return result;
    }

    static Dictionary<string, double> StationaryCollisionRadii(GameFiles files, HashSet<string> models)
    {
        var result = new Dictionary<string, double>(StringComparer.Ordinal);
        string? ReadModelText(string path) => ModelText(files, path);
        foreach (string path in models)
        {
            if (DoodadHull.Load(ReadModelText, path) is not { IsEmpty: false } hull) continue;
            // Derive fallback radius from the default unnamed section (Sections[0]) only, matching FUN_141e06e40.
            var section = hull.Sections[0];
            double radius = 0;
            for (int layer = 0; layer <= 1; layer++)
            {
                foreach (var tri in section.Triangles[layer])
                    for (int i = 0; i + 1 < tri.Length; i += 2)
                        radius = Math.Max(radius, Math.Sqrt(tri[i] * tri[i] + tri[i + 1] * tri[i + 1]));
                foreach (var (cx, cy, r) in section.Circles[layer])
                    radius = Math.Max(radius, Math.Sqrt(cx * cx + cy * cy) + Math.Max(0, r));
            }
            if (radius > 0 && double.IsFinite(radius)) result[path] = radius;
        }
        return result;
    }

    public sealed record PortalSpawn(double X, double Y, double? Orientation);

    /// <summary>A map device model's own portal places: its BaseAnimationEvents on_game_object_set sets
    /// game_object.portal_spawn_locations (MakeLocation(x, y), grid cells from the device) and optionally
    /// portal_spawn_orientations (degrees, in the same order). A model that sets none takes its doodad type's: Zodiac Dragon
    /// and Throne of the Ruler set this.portal_spawn_locations in their .ot (BaseEvents on_construction_complete). A model
    /// that only clears them (PrisonHallwayMapDeviceCircle) or where neither sets them has none: the server's ring stands
    /// instead. The nearest file of the extends chain that sets them decides.</summary>
    static Dictionary<string, List<PortalSpawn>> PortalSpawns(GameFiles files, string root)
    {
        var result = new Dictionary<string, List<PortalSpawn>>(StringComparer.Ordinal);
        List<PortalSpawn>? Of(string path, HashSet<string> chain, string extension)
        {
            if (!chain.Add(path) || ModelText(files, path) is not { } text) return null;
            if (text.Contains("portal_spawn_locations", StringComparison.Ordinal))
            {
                static double Number(string v) => double.Parse(v, CultureInfo.InvariantCulture);
                var orientations = Regex.Matches(text, @"portal_spawn_orientations\s*\+=\s*(-?[\d.]+)").Select(m => Number(m.Groups[1].Value)).ToList();
                return [.. Regex.Matches(text, @"portal_spawn_locations\s*\+=\s*MakeLocation\(\s*(-?[\d.]+)\s*,\s*(-?[\d.]+)\s*\)")
                    .Select((m, i) => new PortalSpawn(Number(m.Groups[1].Value), Number(m.Groups[2].Value),
                        i < orientations.Count ? orientations[i] : null))];
            }
            foreach (Match parent in Regex.Matches(text, "extends\\s*\"([^\"]+)\""))
                if (parent.Groups[1].Value is var name && name != "nothing"
                    && Of(name.EndsWith(extension) ? name : name + extension, chain, extension) is { } inherited) return inherited;
            return null;
        }
        var unset = new List<(string Model, string Type)>();
        foreach (var row in ClientTable.Load(Path.Combine(root, "data", "client.db"), "HideoutDoodads"))
        {
            string type = row.Text("InheritsFrom") ?? "";
            if (!type.EndsWith("MappingDevice", StringComparison.Ordinal) && !type.Contains("/MapDeviceVariants/", StringComparison.Ordinal)
                && !type.StartsWith("Metadata/MapDevices/", StringComparison.Ordinal)) continue;
            foreach (var model in row.Texts("Variation_AOFiles"))
            {
                if (result.ContainsKey(model)) continue;
                var spawns = Of(model, new(StringComparer.Ordinal), ".ao");
                if (spawns is null) unset.Add((model, type));
                else if (spawns.Count > 0) result[model] = spawns;
            }
        }
        // The types' places come after the models', so the models' rows keep their numbers.
        foreach (var (model, type) in unset)
            if (!result.ContainsKey(model) && Of(type + ".ot", new(StringComparer.Ordinal), ".ot") is { Count: > 0 } spawns)
                result[model] = spawns;
        return result;
    }

    /// <summary>Which of its doodad's MapDevices.dat rows a map device model is: the model's BaseAnimationEvents
    /// on_attachment_chain_complete sets game_object.map_device_type_variation (the Hallowed Library's large model 1, its
    /// small one 0). Only the models that set it.</summary>
    static Dictionary<string, int> DeviceVariations(GameFiles files, string root)
    {
        var result = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var row in ClientTable.Load(Path.Combine(root, "data", "client.db"), "HideoutDoodads"))
        {
            string type = row.Text("InheritsFrom") ?? "";
            if (!type.EndsWith("MappingDevice", StringComparison.Ordinal) && !type.Contains("/MapDeviceVariants/", StringComparison.Ordinal)
                && !type.StartsWith("Metadata/MapDevices/", StringComparison.Ordinal)) continue;
            foreach (var model in row.Texts("Variation_AOFiles"))
                if (ModelText(files, model) is { } text
                    && Regex.Match(text, @"map_device_type_variation\s*=\s*(\d+)") is { Success: true } set)
                    result[model] = int.Parse(set.Groups[1].Value, CultureInfo.InvariantCulture);
        }
        return result;
    }

    static string? ModelText(GameFiles files, string path) => files.Bytes(path) is not { } bytes ? null
        : bytes.AsSpan().StartsWith(Encoding.Unicode.Preamble) ? Encoding.Unicode.GetString(bytes) : Encoding.UTF8.GetString(bytes);

    public sealed record Doodad(string Name, uint Hash, int X, int Y, int R, int Fv);

    /// <summary>The "doodads" of a .hideout file, in file order (repeated keys kept).</summary>
    public static List<Doodad>? Parse(byte[] bytes)
    {
        try
        {
            var span = bytes.AsSpan();
            if (span.StartsWith(Encoding.UTF8.Preamble)) span = span[3..];
            var reader = new Utf8JsonReader(span, new JsonReaderOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            var result = new List<Doodad>();
            // Find "doodads" at depth 1, then each property (name) → object of numbers.
            while (reader.Read())
            {
                if (reader.TokenType != JsonTokenType.PropertyName || reader.CurrentDepth != 1 || reader.GetString() != "doodads") continue;
                reader.Read();   // StartObject
                while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
                {
                    string name = reader.GetString() ?? "";
                    reader.Read();   // StartObject
                    var values = new Dictionary<string, long>();
                    while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
                    {
                        string key = reader.GetString() ?? "";
                        reader.Read();
                        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt64(out long v)) values[key] = v;
                        else reader.Skip();
                    }
                    result.Add(new Doodad(name, (uint)values.GetValueOrDefault("hash"), (int)values.GetValueOrDefault("x"),
                        (int)values.GetValueOrDefault("y"), (int)values.GetValueOrDefault("r"), (int)values.GetValueOrDefault("fv")));
                }
                break;
            }
            return result;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
