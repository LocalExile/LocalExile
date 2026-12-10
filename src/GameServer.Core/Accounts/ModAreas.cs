using System.Text.Json;

namespace GameServer.Core.Accounts;

/// <summary>A new area a mod declares in its <c>mod.json</c> <c>"areas"</c>: a copy of the game's area <see cref="CopyOf"/>
/// (its tiles, rooms, monsters and topology) under its own <see cref="Id"/>, <see cref="Name"/> and <see cref="Hash16"/>, with
/// <see cref="Overrides"/> for the WorldAreas columns it changes. The client gets the same row from the mod's LECE datpatch
/// (a WorldAreas append cloned from the same area): the level layout depends on HASH16, so both must use the same one.</summary>
public sealed record ModArea(string Mod, string Id, string Name, string CopyOf, ushort Hash16, IReadOnlyDictionary<string, JsonElement> Overrides)
{
    /// <summary>The declaration as one line of JSON, to tell whether it changed since it was applied.</summary>
    public string Definition => JsonSerializer.Serialize(new { Mod, Id, Name, CopyOf, Hash16, Overrides = Overrides.OrderBy(o => o.Key, StringComparer.Ordinal).ToDictionary() });
}

/// <summary>Reads the <see cref="ModArea"/>s of the mods that are on (Agents/docs/dev/modding.md, "New areas").</summary>
public static class ModAreas
{
    /// <summary>Columns an override may not set: the declaration's own fields set them.</summary>
    static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase) { "_row", "Id", "Name", "HASH16" };

    static readonly JsonDocumentOptions Json = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    /// <summary>The areas of the mods that are on (<see cref="ModFolders.On"/>), read once per process.</summary>
    public static IReadOnlyList<ModArea> On => Shared.Value;

    static readonly Lazy<IReadOnlyList<ModArea>> Shared = new(() => Read(ModFolders.On()));

    /// <summary>The areas the mods in <paramref name="modDirs"/> declare, in mod order then declaration order. A
    /// declaration that is not a valid area, or an id or HASH16 two of them share, throws <see cref="InvalidDataException"/>:
    /// a client and a server that disagree on an area cannot enter it, so a server does not start with one.</summary>
    public static IReadOnlyList<ModArea> Read(IEnumerable<string> modDirs)
    {
        var areas = new List<ModArea>();
        foreach (string dir in modDirs)
        {
            string mod = Path.GetFileName(dir);
            string file = Path.Combine(dir, "mod.json");
            if (!File.Exists(file)) continue;
            using var doc = JsonDocument.Parse(File.ReadAllText(file), Json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("areas", out var list)) continue;
            if (list.ValueKind != JsonValueKind.Array) throw Bad(mod, "\"areas\" is not a list");
            foreach (var e in list.EnumerateArray()) areas.Add(Parse(mod, e));
        }
        foreach (var dup in areas.GroupBy(a => a.Id, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
            throw Bad(dup.First().Mod, $"area {dup.Key} is declared twice");
        foreach (var dup in areas.GroupBy(a => a.Hash16).Where(g => g.Count() > 1))
            throw Bad(dup.First().Mod, $"areas {string.Join(", ", dup.Select(a => a.Id))} share HASH16 {dup.Key}");
        return areas;
    }

    static ModArea Parse(string mod, JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object) throw Bad(mod, "an area is not an object");
        string Text(string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            && v.GetString() is { } s && !string.IsNullOrWhiteSpace(s)
            ? s : throw Bad(mod, $"an area has no \"{name}\"");
        string id = Text("id");
        if (!e.TryGetProperty("hash16", out var h) || h.ValueKind != JsonValueKind.Number || !h.TryGetUInt16(out ushort hash16) || hash16 == 0)
            throw Bad(mod, $"area {id}: \"hash16\" must be a number from 1 to 65535, the HASH16 of the mod's LECE datpatch row");
        var overrides = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (e.TryGetProperty("overrides", out var o))
        {
            if (o.ValueKind != JsonValueKind.Object) throw Bad(mod, $"area {id}: \"overrides\" is not an object");
            foreach (var p in o.EnumerateObject())
            {
                if (Reserved.Contains(p.Name)) throw Bad(mod, $"area {id}: \"overrides\" may not set {p.Name}");
                if (p.Value.ValueKind is not (JsonValueKind.Number or JsonValueKind.String or JsonValueKind.True or JsonValueKind.False))
                    throw Bad(mod, $"area {id}: override {p.Name} is not a number, a string or a bool");
                overrides[p.Name] = p.Value.Clone();
            }
        }
        return new ModArea(mod, id, Text("name"), Text("copyOf"), hash16, overrides);
    }

    static InvalidDataException Bad(string mod, string why) => new($"{mod}: mod.json: {why}");
}
