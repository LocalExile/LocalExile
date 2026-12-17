using System.IO.Compression;
using GameServer.Core.Accounts;
using GameServer.Data.Dat;

namespace GameServer.Data.Ggpk;

/// <summary>
/// The game files the servers read as they run, copied out of <c>Content.ggpk</c> by scripts/re/game-pack
/// (scripts/dev/extract-data.ps1): every file of the types the level generator reads, whichever rooms and tiles a seed
/// picks, its tables, and the passive graphs the Phrecia classes verify. A path of a packed type that is not in the pack
/// does not exist in the game either (the generator asks for such files). Any other path throws: it was never copied, so
/// the pack cannot say. Thread-safe: reads are serialized by one lock (a zip archive shares its stream).
/// </summary>
public sealed class GamePack : IDisposable
{
    public const string DefaultFile = "data/game-files.zip";

    /// <summary>The file types packed whole. .ot, .ao and .tmd are probed for files that may not exist.</summary>
    static readonly HashSet<string> Types = new(StringComparer.OrdinalIgnoreCase)
    {
        ".amd", ".ao", ".arm", ".ddt", ".dgr", ".ecf", ".et", ".fgp", ".gft", ".gm", ".gt", ".ot", ".rs", ".tdt", ".tgr", ".tmd", ".toy", ".tsi", ".tst",
    };

    /// <summary>The single files packed beside them.</summary>
    static readonly HashSet<string> Files = new(StringComparer.OrdinalIgnoreCase)
    {
        "Data/AtlasExileBossArenas.datc64", "Data/AzmeriFeatureRooms.datc64", "Data/BetrayalForts.datc64", "Data/BetrayalJobs.datc64", "Data/CoreLeagues.datc64", "Data/DeepwaterBiomes.datc64", "Data/DeepwaterRooms.datc64",
        "Data/DelveBiomes.datc64", "Data/DelveFeatures.datc64", "Data/DelveLevelScaling.datc64", "Data/DelveRooms.datc64", "Data/ElderBossArenas.datc64", "Data/ExtraTerrainFeatures.datc64",
        "Data/Hideouts.datc64", "Data/LabyrinthAreas.datc64",
        "Data/LabyrinthNodeOverrides.datc64", "Data/MercenaryClasses.datc64",
        "Data/Labyrinths.datc64", "Data/LabyrinthSecrets.datc64", "Data/LabyrinthSection.datc64", "Data/LabyrinthSectionLayout.datc64",
        "Data/SanctumRooms.datc64", "Data/SpecialRooms.datc64", "Data/TerrainPlugins.datc64", "Data/Topologies.datc64", "Data/WorldAreaLeagueChances.datc64", "Data/WorldAreas.datc64",
        "metadata/passiveskillgraph.psg", "metadata/alternateskillgraphs/customascendancypassiveskillgraph.psg",
    };

    /// <summary>Whether the pack holds this path when the game has it.</summary>
    public static bool Covers(string path) => Files.Contains(path) || Types.Contains(Path.GetExtension(path));

    /// <summary>Named files absent from the base archive, regardless of any mod overrides.</summary>
    public string[] MissingFiles() =>
        [.. Files.Where(path => !_entries.TryGetValue(path, out var entry) || entry.Length == 0)];

    /// <summary>The schema the mods' areas are appended to WorldAreas with.</summary>
    public const string SchemaFile = "data/schema/schema.min.json";

    const string WorldAreas = "Data/WorldAreas.datc64";

    static readonly Lazy<GamePack> Shared = new(() => Open(DefaultFile, ModFolders.On(), ModAreas.On));

    /// <summary>The pack in data/ with the mods that are on (<see cref="Open(string, IReadOnlyList{string}, IReadOnlyList{ModArea})"/>),
    /// opened on first use and kept open. Game_MODS=0: the pack alone (<see cref="ModFolders.On"/>).</summary>
    public static GamePack Default => Shared.Value;

    readonly ZipArchive _zip;
    readonly Dictionary<string, ZipArchiveEntry> _entries;
    readonly Lock _gate = new();
    readonly Dictionary<string, string> _modFiles;
    readonly Lazy<byte[]?>? _worldAreas;

    GamePack(ZipArchive zip, IReadOnlyList<string> modDirs, IReadOnlyList<ModArea> areas)
    {
        _zip = zip;
        _entries = new(zip.Entries.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var entry in zip.Entries) _entries[entry.FullName] = entry;
        // Listed once, keyed like the pack (callers pass lowercased paths); the last mod's file wins, as its rows are applied last.
        _modFiles = new(StringComparer.OrdinalIgnoreCase);
        foreach (string files in modDirs.Select(dir => Path.Combine(dir, "files")).Where(Directory.Exists))
            foreach (string file in Directory.EnumerateFiles(files, "*", SearchOption.AllDirectories))
                _modFiles[Path.GetRelativePath(files, file).Replace('\\', '/')] = file;
        if (areas.Count > 0)
            _worldAreas = new(() => ReadLayers(WorldAreas) is { } stock
                ? DatAppend.Areas(stock, DatSchema.LoadFile(SchemaFile).GetValueOrDefault("WorldAreas") ?? throw new InvalidDataException($"{SchemaFile} has no WorldAreas"), areas)
                : null);
    }

    public static GamePack Open(string file) => Open(file, [], []);

    /// <summary>The pack with the mods' files and areas over it: a file in a mod's <c>files/</c> folder (the path in the pack
    /// under it, <c>Mods/Binaries/&lt;id&gt;/files/Data/WorldAreas.datc64</c>) is read in place of the pack's, a new path
    /// (a mod's own .arm, .tgr, ...) as well; and the mods' <paramref name="areas"/> are appended to WorldAreas.</summary>
    public static GamePack Open(string file, IReadOnlyList<string> modDirs, IReadOnlyList<ModArea> areas) =>
        new(ZipFile.OpenRead(file), modDirs, areas);

    /// <summary>The file's bytes, or null when the game has no such file.</summary>
    public byte[]? TryRead(string path)
    {
        if (!Covers(path)) throw new NotSupportedException($"{path} is not of a type in {DefaultFile}: add it to GamePack and bump game-pack in extract-data.ps1");
        if (_worldAreas is not null && path.Equals(WorldAreas, StringComparison.OrdinalIgnoreCase))
            return _worldAreas.Value is { } patched ? (byte[])patched.Clone() : null;
        return ReadLayers(path);
    }

    byte[]? ReadLayers(string path)
    {
        if (_modFiles.Count > 0 && _modFiles.TryGetValue(path.Replace('\\', '/'), out string? file)) return File.ReadAllBytes(file);
        if (!_entries.TryGetValue(path, out var entry)) return null;
        lock (_gate)
        {
            using var stream = entry.Open();
            byte[] data = new byte[entry.Length];
            stream.ReadExactly(data);
            return data;
        }
    }

    public byte[] Read(string path) => TryRead(path) ?? throw new FileNotFoundException($"file not in {DefaultFile}: {path}", path);

    public void Dispose() => _zip.Dispose();
}
