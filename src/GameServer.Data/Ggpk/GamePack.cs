using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using GameServer.Core.Accounts;
using GameServer.Data.Dat;
using Microsoft.Win32.SafeHandles;

namespace GameServer.Data.Ggpk;

/// <summary>
/// The game files the servers read as they run, copied out of <c>Content.ggpk</c> by scripts/re/game-pack
/// (scripts/dev/extract-data.ps1): every file of the types the level generator reads, whichever rooms and tiles a seed
/// picks, its tables, and the passive graphs the Phrecia classes verify. A path of a packed type that is not in the pack
/// does not exist in the game either (the generator asks for such files). Any other path throws: it was never copied, so
/// the pack cannot say. Thread-safe and lock-free: reads use <see cref="RandomAccess"/> over one read-only file handle
/// backed by a compact sorted Central Directory table (no per-entry managed strings or <see cref="ZipArchiveEntry"/>s).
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
        [.. Files.Where(path => !TryFindEntry(path, out var entry) || entry.UncompressedSize == 0)];

    /// <summary>The schema the mods' areas are appended to WorldAreas with.</summary>
    public const string SchemaFile = "data/schema/schema.min.json";

    const string WorldAreas = "Data/WorldAreas.datc64";

    static readonly Lazy<GamePack> Shared = new(() => Open(DefaultFile, ModFolders.On(), ModAreas.On));

    /// <summary>The pack in data/ with the mods that are on (<see cref="Open(string, IReadOnlyList{string}, IReadOnlyList{ModArea})"/>),
    /// opened on first use and kept open. Game_MODS=0: the pack alone (<see cref="ModFolders.On"/>).</summary>
    public static GamePack Default => Shared.Value;

    const uint LocalFileHeaderSig = 0x04034b50;
    const uint CentralDirHeaderSig = 0x02014b50;
    const uint EocdSig = 0x06054b50;
    const uint Zip64EocdLocatorSig = 0x07064b50;
    const uint Zip64EocdSig = 0x06064b50;
    const ushort MethodStored = 0;
    const ushort MethodDeflate = 8;
    const int MaxSingleReadPayload = 1024 * 1024;
    const ulong FnvOffsetBasis = 14695981039346656037UL;
    const ulong FnvPrime = 1099511628211UL;

    readonly struct ZipEntry(ulong pathHash, long localHeaderOffset, uint compressedSize, uint uncompressedSize, uint crc32, ushort method, ushort pathLength)
    {
        public readonly ulong PathHash = pathHash;
        public readonly long LocalHeaderOffset = localHeaderOffset;
        public readonly uint CompressedSize = compressedSize;
        public readonly uint UncompressedSize = uncompressedSize;
        public readonly uint Crc32 = crc32;
        public readonly ushort Method = method;
        public readonly ushort PathLength = pathLength;
    }

    static readonly uint[] Crc32Table = BuildCrc32Table();

    static uint[] BuildCrc32Table()
    {
        const uint Poly = 0xEDB88320u;
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint c = i;
            for (int b = 0; b < 8; b++)
                c = (c & 1) != 0 ? (Poly ^ (c >> 1)) : (c >> 1);
            table[i] = c;
        }
        return table;
    }

    static uint ComputeCrc32(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFFu;
        var table = Crc32Table;
        for (int i = 0; i < data.Length; i++)
            crc = table[(crc ^ data[i]) & 0xFF] ^ (crc >> 8);
        return ~crc;
    }

    static void VerifyCrc32(ReadOnlySpan<byte> data, uint expectedCrc32)
    {
        if (ComputeCrc32(data) != expectedCrc32)
            throw new InvalidDataException("ZIP entry CRC-32 mismatch.");
    }

    void VerifyEmptyStoredEntry(in ZipEntry entry, long payloadOffset)
    {
        if (entry.CompressedSize != 0)
            throw new InvalidDataException("Stored ZIP entry size mismatch.");
        if (payloadOffset > _fileLength)
            throw new InvalidDataException("Truncated ZIP local file header.");
        if (entry.Crc32 != 0)
            throw new InvalidDataException("ZIP entry CRC-32 mismatch.");
    }

    readonly SafeFileHandle _handle;
    readonly long _fileLength;
    readonly ZipEntry[] _entries;
    readonly Dictionary<string, string> _modFiles;
    readonly Lazy<byte[]?>? _worldAreas;

    GamePack(SafeFileHandle handle, long fileLength, ZipEntry[] entries, IReadOnlyList<string> modDirs, IReadOnlyList<ModArea> areas)
    {
        _handle = handle;
        _fileLength = fileLength;
        _entries = entries;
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
    public static GamePack Open(string file, IReadOnlyList<string> modDirs, IReadOnlyList<ModArea> areas)
    {
        var handle = File.OpenHandle(file, FileMode.Open, FileAccess.Read, FileShare.Read, FileOptions.RandomAccess);
        try
        {
            long length = RandomAccess.GetLength(handle);
            var entries = ParseCentralDirectory(handle, length);
            return new(handle, length, entries, modDirs, areas);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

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
        ulong hash = HashPath(path);
        int idx = LowerBound(_entries, hash);
        while (idx < _entries.Length && _entries[idx].PathHash == hash)
        {
            if (TryReadEntry(_entries[idx], path, out byte[]? data)) return data;
            idx++;
        }
        return null;
    }

    public byte[] Read(string path) => TryRead(path) ?? throw new FileNotFoundException($"file not in {DefaultFile}: {path}", path);

    public void Dispose() => _handle.Dispose();

    bool TryFindEntry(string path, out ZipEntry found)
    {
        ulong hash = HashPath(path);
        int idx = LowerBound(_entries, hash);
        while (idx < _entries.Length && _entries[idx].PathHash == hash)
        {
            var entry = _entries[idx];
            if (VerifyLocalHeaderName(entry, path))
            {
                found = entry;
                return true;
            }
            idx++;
        }
        found = default;
        return false;
    }

    bool VerifyLocalHeaderName(in ZipEntry entry, string expectedPath)
    {
        int headerRead = (int)Math.Min(_fileLength - entry.LocalHeaderOffset, 30 + entry.PathLength);
        if (headerRead < 30) return false;
        byte[]? rented = headerRead > 512 ? ArrayPool<byte>.Shared.Rent(headerRead) : null;
        try
        {
            Span<byte> buf = rented is not null ? rented.AsSpan(0, headerRead) : stackalloc byte[headerRead];
            ReadExactlyAt(_handle, buf, entry.LocalHeaderOffset);
            if (BinaryPrimitives.ReadUInt32LittleEndian(buf) != LocalFileHeaderSig)
                throw new InvalidDataException("Invalid ZIP local file header signature.");
            int localNameLen = BinaryPrimitives.ReadUInt16LittleEndian(buf.Slice(26, 2));
            if (30 + localNameLen <= buf.Length)
                return PathMatches(buf.Slice(30, localNameLen), expectedPath);
            if (localNameLen > _fileLength - entry.LocalHeaderOffset - 30L)
                throw new InvalidDataException("Truncated ZIP local file header.");
            byte[] nameBuf = ArrayPool<byte>.Shared.Rent(localNameLen);
            try
            {
                ReadExactlyAt(_handle, nameBuf.AsSpan(0, localNameLen), entry.LocalHeaderOffset + 30);
                return PathMatches(nameBuf.AsSpan(0, localNameLen), expectedPath);
            }
            finally { ArrayPool<byte>.Shared.Return(nameBuf); }
        }
        finally
        {
            if (rented is not null) ArrayPool<byte>.Shared.Return(rented);
        }
    }

    bool TryReadEntry(in ZipEntry entry, string expectedPath, out byte[]? data)
    {
        // Fast path: fetch local header + name + extra + compressed payload in a single pread syscall.
        if (entry.CompressedSize <= MaxSingleReadPayload)
        {
            int estimate = 30 + entry.PathLength + 64 + (int)entry.CompressedSize;
            int toRead = (int)Math.Min(_fileLength - entry.LocalHeaderOffset, estimate);
            if (toRead < 30) throw new InvalidDataException("Truncated ZIP local file header.");
            byte[] buf = ArrayPool<byte>.Shared.Rent(toRead);
            try
            {
                ReadExactlyAt(_handle, buf.AsSpan(0, toRead), entry.LocalHeaderOffset);
                if (BinaryPrimitives.ReadUInt32LittleEndian(buf) != LocalFileHeaderSig)
                    throw new InvalidDataException("Invalid ZIP local file header signature.");
                if ((BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(6, 2)) & 0x0001) != 0)
                    throw new InvalidDataException("Encrypted ZIP entries are not supported.");
                int localNameLen = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(26, 2));
                int localExtraLen = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(28, 2));
                if (30 + localNameLen <= toRead)
                {
                    if (!PathMatches(buf.AsSpan(30, localNameLen), expectedPath))
                    {
                        data = null;
                        return false;
                    }
                    int dataRel = 30 + localNameLen + localExtraLen;
                    long fastPayloadOffset = entry.LocalHeaderOffset + dataRel;
                    if (entry.Method == MethodStored && entry.UncompressedSize == 0)
                    {
                        VerifyEmptyStoredEntry(entry, fastPayloadOffset);
                        data = [];
                        return true;
                    }
                    if ((long)dataRel + entry.CompressedSize <= toRead)
                    {
                        data = Decompress(entry, buf, dataRel);
                        return true;
                    }
                }
                else if (!VerifyLocalHeaderName(entry, expectedPath))
                {
                    data = null;
                    return false;
                }
                long payloadOffset = entry.LocalHeaderOffset + 30L + localNameLen + localExtraLen;
                if (entry.Method == MethodStored && entry.UncompressedSize == 0)
                {
                    VerifyEmptyStoredEntry(entry, payloadOffset);
                    data = [];
                    return true;
                }
                data = ReadPayload(entry, payloadOffset);
                return true;
            }
            finally { ArrayPool<byte>.Shared.Return(buf); }
        }

        // Large payload (> 1 MB): read local header first, verify name, then read exact compressed slice.
        Span<byte> header = stackalloc byte[30];
        if (_fileLength - entry.LocalHeaderOffset < 30) throw new InvalidDataException("Truncated ZIP local file header.");
        ReadExactlyAt(_handle, header, entry.LocalHeaderOffset);
        if (BinaryPrimitives.ReadUInt32LittleEndian(header) != LocalFileHeaderSig)
            throw new InvalidDataException("Invalid ZIP local file header signature.");
        if ((BinaryPrimitives.ReadUInt16LittleEndian(header.Slice(6, 2)) & 0x0001) != 0)
            throw new InvalidDataException("Encrypted ZIP entries are not supported.");
        int nameLen = BinaryPrimitives.ReadUInt16LittleEndian(header.Slice(26, 2));
        int extraLen = BinaryPrimitives.ReadUInt16LittleEndian(header.Slice(28, 2));
        if (nameLen > _fileLength - entry.LocalHeaderOffset - 30L)
            throw new InvalidDataException("Truncated ZIP local file header.");
        byte[] nameBytes = ArrayPool<byte>.Shared.Rent(nameLen);
        try
        {
            ReadExactlyAt(_handle, nameBytes.AsSpan(0, nameLen), entry.LocalHeaderOffset + 30);
            if (!PathMatches(nameBytes.AsSpan(0, nameLen), expectedPath))
            {
                data = null;
                return false;
            }
        }
        finally { ArrayPool<byte>.Shared.Return(nameBytes); }
        long largePayloadOffset = entry.LocalHeaderOffset + 30L + nameLen + extraLen;
        if (entry.Method == MethodStored && entry.UncompressedSize == 0)
        {
            VerifyEmptyStoredEntry(entry, largePayloadOffset);
            data = [];
            return true;
        }
        data = ReadPayload(entry, largePayloadOffset);
        return true;
    }

    byte[] ReadPayload(in ZipEntry entry, long payloadOffset)
    {
        if (payloadOffset < 0 || payloadOffset > _fileLength || entry.CompressedSize > _fileLength - payloadOffset)
            throw new InvalidDataException("Truncated ZIP entry payload.");
        if (entry.Method == MethodStored)
        {
            if (entry.CompressedSize != entry.UncompressedSize)
                throw new InvalidDataException("Stored ZIP entry size mismatch.");
            if (entry.UncompressedSize == 0)
            {
                if (entry.Crc32 != 0) throw new InvalidDataException("ZIP entry CRC-32 mismatch.");
                return [];
            }
            byte[] result = new byte[entry.UncompressedSize];
            ReadExactlyAt(_handle, result, payloadOffset);
            VerifyCrc32(result, entry.Crc32);
            return result;
        }
        if (entry.Method != MethodDeflate)
            throw new InvalidDataException($"Unsupported ZIP compression method {entry.Method}.");
        byte[] compressed = ArrayPool<byte>.Shared.Rent((int)entry.CompressedSize);
        try
        {
            if (entry.CompressedSize > 0)
                ReadExactlyAt(_handle, compressed.AsSpan(0, (int)entry.CompressedSize), payloadOffset);
            return Decompress(entry, compressed, 0);
        }
        finally { ArrayPool<byte>.Shared.Return(compressed); }
    }

    static byte[] Decompress(in ZipEntry entry, byte[] buffer, int offset)
    {
        if (entry.Method == MethodStored)
        {
            if (entry.CompressedSize != entry.UncompressedSize)
                throw new InvalidDataException("Stored ZIP entry size mismatch.");
            if (entry.UncompressedSize == 0)
            {
                if (entry.Crc32 != 0) throw new InvalidDataException("ZIP entry CRC-32 mismatch.");
                return [];
            }
            byte[] result = new byte[entry.UncompressedSize];
            Buffer.BlockCopy(buffer, offset, result, 0, result.Length);
            VerifyCrc32(result, entry.Crc32);
            return result;
        }
        if (entry.Method != MethodDeflate)
            throw new InvalidDataException($"Unsupported ZIP compression method {entry.Method}.");
        using var input = new MemoryStream(buffer, offset, (int)entry.CompressedSize, writable: false);
        using var deflate = new DeflateStream(input, CompressionMode.Decompress);
        byte[] output = entry.UncompressedSize == 0 ? [] : new byte[entry.UncompressedSize];
        if (output.Length > 0) deflate.ReadExactly(output);
        Span<byte> probe = stackalloc byte[1];
        if (deflate.Read(probe) != 0)
            throw new InvalidDataException("Deflate ZIP entry exceeded declared uncompressed size.");
        VerifyCrc32(output, entry.Crc32);
        return output;
    }

    static ZipEntry[] ParseCentralDirectory(SafeFileHandle handle, long fileLength)
    {
        if (fileLength < 22) throw new InvalidDataException("Archive is too small to be a valid ZIP file.");

        int tailLen = (int)Math.Min(fileLength, 65557);
        long tailStart = fileLength - tailLen;
        byte[] tail = ArrayPool<byte>.Shared.Rent(tailLen);
        long cdEntryCount, cdSize, cdOffset;
        try
        {
            ReadExactlyAt(handle, tail.AsSpan(0, tailLen), tailStart);
            int eocdRel = -1;
            for (int i = tailLen - 22; i >= 0; i--)
            {
                if (BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(i, 4)) == EocdSig
                    && i + 22 + BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(i + 20, 2)) == tailLen)
                {
                    eocdRel = i;
                    break;
                }
            }
            if (eocdRel < 0) throw new InvalidDataException("End of Central Directory record could not be found.");

            long eocdFileOffset = tailStart + eocdRel;
            ushort diskNumber = BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(eocdRel + 4, 2));
            ushort cdStartDisk = BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(eocdRel + 6, 2));
            ushort diskEntryCount = BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(eocdRel + 8, 2));
            ushort count16 = BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(eocdRel + 10, 2));
            uint size32 = BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(eocdRel + 12, 4));
            uint offset32 = BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(eocdRel + 16, 4));
            cdEntryCount = count16;
            cdSize = size32;
            cdOffset = offset32;

            bool needsZip64 = diskNumber == 0xFFFF || cdStartDisk == 0xFFFF || diskEntryCount == 0xFFFF
                || count16 == 0xFFFF || size32 == 0xFFFFFFFF || offset32 == 0xFFFFFFFF;
            bool usedZip64 = false;
            if (eocdFileOffset >= 20 && (needsZip64 || (long)offset32 + size32 <= eocdFileOffset - 20))
            {
                Span<byte> locator = stackalloc byte[20];
                ReadExactlyAt(handle, locator, eocdFileOffset - 20);
                if (BinaryPrimitives.ReadUInt32LittleEndian(locator) == Zip64EocdLocatorSig)
                {
                    uint z64EocdDisk = BinaryPrimitives.ReadUInt32LittleEndian(locator.Slice(4, 4));
                    long z64Offset = BinaryPrimitives.ReadInt64LittleEndian(locator.Slice(8, 8));
                    uint totalDisks = BinaryPrimitives.ReadUInt32LittleEndian(locator.Slice(16, 4));
                    if (z64Offset >= 0 && z64Offset <= fileLength - 56)
                    {
                        Span<byte> z64 = stackalloc byte[56];
                        ReadExactlyAt(handle, z64, z64Offset);
                        if (BinaryPrimitives.ReadUInt32LittleEndian(z64) == Zip64EocdSig)
                        {
                            ulong z64Size = BinaryPrimitives.ReadUInt64LittleEndian(z64.Slice(4, 8));
                            if (z64Size < 44 || z64Size > (ulong)(fileLength - z64Offset - 12))
                                throw new InvalidDataException("Invalid ZIP64 End of Central Directory record size.");
                            uint z64DiskNumber = BinaryPrimitives.ReadUInt32LittleEndian(z64.Slice(16, 4));
                            uint z64CdStartDisk = BinaryPrimitives.ReadUInt32LittleEndian(z64.Slice(20, 4));
                            long z64DiskEntryCount = BinaryPrimitives.ReadInt64LittleEndian(z64.Slice(24, 8));
                            cdEntryCount = BinaryPrimitives.ReadInt64LittleEndian(z64.Slice(32, 8));
                            cdSize = BinaryPrimitives.ReadInt64LittleEndian(z64.Slice(40, 8));
                            cdOffset = BinaryPrimitives.ReadInt64LittleEndian(z64.Slice(48, 8));
                            if (z64EocdDisk != 0 || totalDisks > 1 || z64DiskNumber != 0 || z64CdStartDisk != 0 || z64DiskEntryCount != cdEntryCount)
                                throw new InvalidDataException("Split or spanned ZIP archives are not supported.");
                            needsZip64 = false;
                            usedZip64 = true;
                        }
                        else if (needsZip64)
                        {
                            throw new InvalidDataException("Invalid ZIP64 End of Central Directory signature.");
                        }
                    }
                    else if (needsZip64)
                    {
                        throw new InvalidDataException("Invalid ZIP64 End of Central Directory offset.");
                    }
                }
            }
            if (needsZip64)
                throw new InvalidDataException("ZIP64 End of Central Directory record is missing.");
            if (!usedZip64 && (diskNumber != 0 || cdStartDisk != 0 || diskEntryCount != count16))
                throw new InvalidDataException("Split or spanned ZIP archives are not supported.");
        }
        finally { ArrayPool<byte>.Shared.Return(tail); }

        if (cdEntryCount < 0 || cdSize < 0 || cdOffset < 0 || cdOffset > fileLength || cdSize > fileLength - cdOffset
            || cdEntryCount > cdSize / 46 || cdEntryCount > int.MaxValue)
            throw new InvalidDataException("Invalid ZIP Central Directory bounds.");
        if (cdEntryCount == 0) return [];

        var sortable = new (ZipEntry Entry, int Order)[(int)cdEntryCount];
        const int ChunkSize = 256 * 1024;
        byte[] buf = ArrayPool<byte>.Shared.Rent(ChunkSize);
        int parsed = 0;
        try
        {
            long pos = cdOffset;
            long end = cdOffset + cdSize;
            int buffered = 0;
            int offset = 0;

            void EnsureBytes(int needed)
            {
                if (buffered - offset >= needed) return;
                int remain = buffered - offset;
                if (remain > 0 && offset > 0) Buffer.BlockCopy(buf, offset, buf, 0, remain);
                offset = 0;
                buffered = remain;
                if (needed > buf.Length)
                {
                    byte[] bigger = ArrayPool<byte>.Shared.Rent(needed);
                    if (remain > 0) Buffer.BlockCopy(buf, 0, bigger, 0, remain);
                    ArrayPool<byte>.Shared.Return(buf);
                    buf = bigger;
                }
                while (buffered < needed)
                {
                    int toRead = (int)Math.Min(buf.Length - buffered, end - pos);
                    if (toRead <= 0) throw new InvalidDataException("Truncated ZIP Central Directory.");
                    int got = RandomAccess.Read(handle, buf.AsSpan(buffered, toRead), pos);
                    if (got <= 0) throw new InvalidDataException("Unexpected end of ZIP file.");
                    buffered += got;
                    pos += got;
                }
            }

            while (parsed < sortable.Length && (pos < end || offset < buffered))
            {
                EnsureBytes(46);
                if (BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(offset, 4)) != CentralDirHeaderSig)
                    throw new InvalidDataException("Invalid ZIP Central Directory entry signature.");

                ushort gpFlags = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(offset + 8, 2));
                if ((gpFlags & 0x0001) != 0)
                    throw new InvalidDataException("Encrypted ZIP entries are not supported.");
                ushort method = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(offset + 10, 2));
                uint crc32 = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(offset + 16, 4));
                uint comp32 = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(offset + 20, 4));
                uint uncomp32 = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(offset + 24, 4));
                ushort nameLen = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(offset + 28, 2));
                ushort extraLen = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(offset + 30, 2));
                ushort commentLen = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(offset + 32, 2));
                ushort diskStart16 = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(offset + 34, 2));
                uint localOff32 = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(offset + 42, 4));

                int totalEntrySize = 46 + nameLen + extraLen + commentLen;
                EnsureBytes(totalEntrySize);

                long compSize = comp32;
                long uncompSize = uncomp32;
                long localOff = localOff32;
                uint diskStart = diskStart16;
                if (uncomp32 == 0xFFFFFFFF || comp32 == 0xFFFFFFFF || localOff32 == 0xFFFFFFFF || diskStart16 == 0xFFFF)
                {
                    if (!ParseZip64Extra(buf.AsSpan(offset + 46 + nameLen, extraLen),
                        uncomp32 == 0xFFFFFFFF, comp32 == 0xFFFFFFFF, localOff32 == 0xFFFFFFFF, diskStart16 == 0xFFFF,
                        ref uncompSize, ref compSize, ref localOff, ref diskStart))
                        throw new InvalidDataException("Missing or truncated ZIP64 extra field.");
                }
                if (diskStart != 0)
                    throw new InvalidDataException("Split or spanned ZIP archives are not supported.");
                if (compSize < 0 || compSize > Array.MaxLength || uncompSize < 0 || uncompSize > Array.MaxLength
                    || localOff < 0 || localOff > fileLength - 30 || compSize > fileLength - localOff)
                    throw new InvalidDataException("ZIP entry size or offset out of range.");

                ulong hash = HashUtf8Path(buf.AsSpan(offset + 46, nameLen));
                sortable[parsed] = (new ZipEntry(hash, localOff, (uint)compSize, (uint)uncompSize, crc32, method, nameLen), parsed);
                parsed++;
                offset += totalEntrySize;
            }
        }
        finally { ArrayPool<byte>.Shared.Return(buf); }

        if (parsed != sortable.Length)
            throw new InvalidDataException("Truncated ZIP Central Directory.");

        // Sort by PathHash ascending, and Order descending so duplicate paths match the LAST entry in the archive.
        Array.Sort(sortable, static (a, b) =>
        {
            int cmp = a.Entry.PathHash.CompareTo(b.Entry.PathHash);
            return cmp != 0 ? cmp : b.Order.CompareTo(a.Order);
        });

        var entries = new ZipEntry[sortable.Length];
        for (int i = 0; i < sortable.Length; i++) entries[i] = sortable[i].Entry;
        return entries;
    }

    static bool ParseZip64Extra(ReadOnlySpan<byte> extra, bool needUncomp, bool needComp, bool needOffset, bool needDiskStart,
        ref long uncompSize, ref long compSize, ref long localOffset, ref uint diskStart)
    {
        int i = 0;
        while (i + 4 <= extra.Length)
        {
            ushort id = BinaryPrimitives.ReadUInt16LittleEndian(extra.Slice(i, 2));
            ushort len = BinaryPrimitives.ReadUInt16LittleEndian(extra.Slice(i + 2, 2));
            i += 4;
            if (i + len > extra.Length) break;
            if (id == 0x0001)
            {
                int p = i;
                int end = i + len;
                if (needUncomp)
                {
                    if (p + 8 > end) return false;
                    uncompSize = BinaryPrimitives.ReadInt64LittleEndian(extra.Slice(p, 8));
                    p += 8;
                }
                if (needComp)
                {
                    if (p + 8 > end) return false;
                    compSize = BinaryPrimitives.ReadInt64LittleEndian(extra.Slice(p, 8));
                    p += 8;
                }
                if (needOffset)
                {
                    if (p + 8 > end) return false;
                    localOffset = BinaryPrimitives.ReadInt64LittleEndian(extra.Slice(p, 8));
                    p += 8;
                }
                if (needDiskStart)
                {
                    if (p + 4 > end) return false;
                    diskStart = BinaryPrimitives.ReadUInt32LittleEndian(extra.Slice(p, 4));
                }
                return true;
            }
            i += len;
        }
        return false;
    }

    static int LowerBound(ZipEntry[] entries, ulong hash)
    {
        int lo = 0, hi = entries.Length;
        while (lo < hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            if (entries[mid].PathHash < hash) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }

    static void ReadExactlyAt(SafeFileHandle handle, Span<byte> destination, long fileOffset)
    {
        int total = 0;
        while (total < destination.Length)
        {
            int read = RandomAccess.Read(handle, destination[total..], fileOffset + total);
            if (read <= 0) throw new EndOfStreamException("Unexpected end of ZIP file.");
            total += read;
        }
    }

    static ulong HashUtf8Path(ReadOnlySpan<byte> utf8)
    {
        ulong hash = FnvOffsetBasis;
        for (int i = 0; i < utf8.Length; i++)
        {
            byte b = utf8[i];
            if (b >= 0x80)
                return HashPath(Encoding.UTF8.GetString(utf8));
            if (b == (byte)'\\') b = (byte)'/';
            else if ((uint)(b - (byte)'a') <= (byte)'z' - (byte)'a') b = (byte)(b & ~0x20);
            hash ^= b;
            hash *= FnvPrime;
        }
        return hash;
    }

    static ulong HashPath(string path)
    {
        ulong hash = FnvOffsetBasis;
        for (int i = 0; i < path.Length; i++)
        {
            char c = path[i];
            if (c >= 0x80)
            {
                byte[] normalized = Encoding.UTF8.GetBytes(path.Replace('\\', '/').ToUpperInvariant());
                hash = FnvOffsetBasis;
                for (int j = 0; j < normalized.Length; j++)
                {
                    hash ^= normalized[j];
                    hash *= FnvPrime;
                }
                return hash;
            }
            byte b = (byte)c;
            if (b == (byte)'\\') b = (byte)'/';
            else if ((uint)(b - (byte)'a') <= (byte)'z' - (byte)'a') b = (byte)(b & ~0x20);
            hash ^= b;
            hash *= FnvPrime;
        }
        return hash;
    }

    static bool PathMatches(ReadOnlySpan<byte> entryNameUtf8, string query)
    {
        if (entryNameUtf8.Length == query.Length)
        {
            bool ascii = true;
            for (int i = 0; i < entryNameUtf8.Length; i++)
            {
                byte eb = entryNameUtf8[i];
                char qc = query[i];
                if (eb >= 0x80 || qc >= 0x80) { ascii = false; break; }
                if (eb == (byte)'\\') eb = (byte)'/';
                else if ((uint)(eb - (byte)'A') <= (byte)'Z' - (byte)'A') eb = (byte)(eb | 0x20);
                byte qb = (byte)qc;
                if (qb == (byte)'\\') qb = (byte)'/';
                else if ((uint)(qb - (byte)'A') <= (byte)'Z' - (byte)'A') qb = (byte)(qb | 0x20);
                if (eb != qb) return false;
            }
            if (ascii) return true;
        }
        string entryName = Encoding.UTF8.GetString(entryNameUtf8);
        if (entryName.Length != query.Length) return false;
        for (int i = 0; i < entryName.Length; i++)
        {
            char ec = entryName[i];
            char qc = query[i];
            if (ec == '\\') ec = '/';
            else ec = char.ToUpperInvariant(ec);
            if (qc == '\\') qc = '/';
            else qc = char.ToUpperInvariant(qc);
            if (ec != qc) return false;
        }
        return true;
    }
}
