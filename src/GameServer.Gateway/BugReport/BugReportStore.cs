using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

/// <summary>Storage abstraction for local <c>bug-report-schema-v1</c> JSON files.</summary>
public interface IBugReportStore
{
    string ReportsDirectory { get; }
    string PathFor(string id);
    string Save(BugReport report);
    BugReport SaveNew(BugReport report)
    {
        Save(report);
        return report;
    }
    BugReport? Load(string id);
    IReadOnlyList<BugReport> ListRecent(int limit = 20);
    IReadOnlyList<BugReport> FindByShortCode(string shortCode, int limit = 20)
    {
        if (limit <= 0 || !BugReportIds.IsValidShortCode(shortCode)) return [];
        var recent = ListRecent(limit);
        var matches = new List<BugReport>();
        foreach (var report in recent)
        {
            if (string.Equals(BugReportIds.ShortCode(report.Id), shortCode, StringComparison.OrdinalIgnoreCase))
                matches.Add(report);
        }
        return matches;
    }
    BugReport? FindLatestDraft();
}

/// <summary>Atomic local JSON store with retention pruning, UTF-8 without BOM, and LF newlines.</summary>
public sealed partial class BugReportStore : IBugReportStore
{
    public const int MaxFileBytes = 256 * 1024;
    const int MaxIdCollisionRetries = 16;
    static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    const UnixFileMode PrivateDirectoryMode =
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    const UnixFileMode PrivateFileMode =
        UnixFileMode.UserRead | UnixFileMode.UserWrite;

    readonly Lock _gate = new();
    readonly int _retentionLimit;

    [GeneratedRegex(
        @"\Abr-\d{8}-\d{6}-[0-9a-f]{4}\z",
        RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: 250)]
    private static partial Regex ReportIdRegex();

    public string ReportsDirectory { get; }

    public BugReportStore(BugReportOptions options)
        : this(options.ReportsDirectory, options.RetentionLimit) { }

    public BugReportStore(string reportsDirectory, int retentionLimit = BugReportOptions.DefaultRetentionLimit)
    {
        if (string.IsNullOrWhiteSpace(reportsDirectory))
            throw new ArgumentException("Reports directory must not be empty.", nameof(reportsDirectory));
        ReportsDirectory = Path.GetFullPath(reportsDirectory);
        _retentionLimit = Math.Max(1, retentionLimit);
    }

    /// <summary>Generates a schema-compliant report ID: <c>br-YYYYMMDD-HHMMSS-&lt;4char&gt;</c>.</summary>
    public static string GenerateId(DateTimeOffset? utcNow = null)
    {
        var ts = (utcNow ?? DateTimeOffset.UtcNow).ToUniversalTime();
        string code = BugReportIds.GenerateShortCode();
        return string.Create(CultureInfo.InvariantCulture, $"br-{ts:yyyyMMdd}-{ts:HHmmss}-{code}");
    }

    public static bool IsValidId(string? id) => !string.IsNullOrEmpty(id) && ReportIdRegex().IsMatch(id);

    public string PathFor(string id)
    {
        if (!IsValidId(id))
            throw new ArgumentException($"Invalid bug report id '{id}'.", nameof(id));
        return Path.Combine(ReportsDirectory, id + ".json");
    }

    /// <summary>Atomically writes <paramref name="report"/> via sibling temp file and enforces retention.</summary>
    public string Save(BugReport report) => SaveCore(report, allowOverwrite: true, out _);

    /// <summary>
    /// Atomically saves a new draft without overwriting an existing report on same-second 4-char ID collision,
    /// regenerating the trailing short code up to <see cref="MaxIdCollisionRetries"/> times.
    /// </summary>
    public BugReport SaveNew(BugReport report)
    {
        SaveCore(report, allowOverwrite: false, out BugReport saved);
        return saved;
    }

    string SaveCore(BugReport report, bool allowOverwrite, out BugReport saved)
    {
        ArgumentNullException.ThrowIfNull(report);
        BugReport current = report;
        _ = PathFor(current.Id);

        lock (_gate)
        {
            if (!IsPhysicalPath(ReportsDirectory))
                throw new IOException("Bug reports directory cannot be a symlink or reparse point.");
            if (!OperatingSystem.IsWindows())
                Directory.CreateDirectory(ReportsDirectory, PrivateDirectoryMode);
            else
                Directory.CreateDirectory(ReportsDirectory);
            if (!IsPhysicalPath(ReportsDirectory))
                throw new IOException("Bug reports directory cannot be a symlink or reparse point.");

            int maxAttempts = allowOverwrite ? 1 : MaxIdCollisionRetries;
            for (int attempt = 0; attempt < maxAttempts; attempt++)
            {
                string finalPath = PathFor(current.Id);
                if (!allowOverwrite && File.Exists(finalPath))
                {
                    current = current with { Id = RegenerateIdSuffix(current.Id) };
                    continue;
                }

                if (!IsPhysicalPath(finalPath))
                    throw new IOException("Bug report file cannot be a symlink or reparse point.");

                byte[] bytes = SerializeBounded(current);
                string tmpPath = $"{finalPath}.tmp.{Guid.NewGuid():N}";
                try
                {
                    WritePrivateTempFile(tmpPath, bytes);
                    File.Move(tmpPath, finalPath, overwrite: allowOverwrite);
                }
                catch (IOException) when (!allowOverwrite && File.Exists(finalPath))
                {
                    current = current with { Id = RegenerateIdSuffix(current.Id) };
                    continue;
                }
                finally
                {
                    if (File.Exists(tmpPath))
                    {
                        try { File.Delete(tmpPath); }
                        catch (IOException) { }
                        catch (UnauthorizedAccessException) { }
                    }
                }

                PruneLocked();
                saved = current;
                return finalPath;
            }
        }

        throw new IOException(
            $"Failed to allocate a unique bug report ID after {MaxIdCollisionRetries} attempts.");
    }

    static byte[] SerializeBounded(BugReport report)
    {
        string json = JsonSerializer.Serialize(report, BugReportJson.StoreOptions);
        if (!json.EndsWith('\n')) json += "\n";
        byte[] bytes = Utf8NoBom.GetBytes(json);
        if (bytes.Length > MaxFileBytes)
            throw new InvalidOperationException(
                $"Bug report '{report.Id}' ({bytes.Length} bytes) exceeds maximum file size ({MaxFileBytes} bytes).");
        return bytes;
    }

    static void WritePrivateTempFile(string tmpPath, byte[] bytes)
    {
        if (!OperatingSystem.IsWindows())
        {
            var opts = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
                UnixCreateMode = PrivateFileMode,
            };
            using var fs = new FileStream(tmpPath, opts);
            fs.Write(bytes);
        }
        else
        {
            File.WriteAllBytes(tmpPath, bytes);
        }
    }

    static string RegenerateIdSuffix(string existingId)
    {
        int dash = existingId.LastIndexOf('-');
        string prefix = dash > 0 ? existingId[..(dash + 1)] : "br-00000000-000000-";
        string oldCode = dash > 0 ? existingId[(dash + 1)..] : "";
        string newCode = BugReportIds.GenerateShortCode();
        if (string.Equals(newCode, oldCode, StringComparison.OrdinalIgnoreCase))
            newCode = BugReportIds.GenerateShortCode();
        return prefix + newCode;
    }

    public BugReport? Load(string id)
    {
        if (!IsValidId(id)) return null;
        if (!Directory.Exists(ReportsDirectory)) return null;
        if (!IsPhysicalPath(ReportsDirectory))
            throw new IOException("Bug reports directory cannot be a symlink or reparse point.");
        string path = PathFor(id);
        lock (_gate) return TryReadFile(path, id, throwOnIoError: true);
    }

    public IReadOnlyList<BugReport> ListRecent(int limit = 20)
    {
        if (limit <= 0) return [];
        lock (_gate)
        {
            var entries = LoadAllLocked();
            entries.Sort(CompareNewestFirst);
            var result = new List<BugReport>(Math.Min(limit, entries.Count));
            for (int i = 0; i < entries.Count && result.Count < limit; i++)
                result.Add(entries[i].Report);
            return result;
        }
    }

    public IReadOnlyList<BugReport> FindByShortCode(string shortCode, int limit = 20)
    {
        if (limit <= 0 || !BugReportIds.IsValidShortCode(shortCode)) return [];
        string requiredSuffix = "-" + shortCode.ToLowerInvariant() + ".json";
        lock (_gate)
        {
            var entries = LoadAllLocked(requiredSuffix);
            entries.Sort(CompareNewestFirst);
            var result = new List<BugReport>(Math.Min(limit, entries.Count));
            for (int i = 0; i < entries.Count && result.Count < limit; i++)
                result.Add(entries[i].Report);
            return result;
        }
    }

    public BugReport? FindLatestDraft()
    {
        lock (_gate)
        {
            var entries = LoadAllLocked();
            entries.Sort(CompareNewestFirst);
            foreach (var entry in entries)
                if (string.Equals(entry.Report.Status, BugReportStatus.Draft, StringComparison.OrdinalIgnoreCase))
                    return entry.Report;
            return null;
        }
    }

    void PruneLocked()
    {
        if (!Directory.Exists(ReportsDirectory) || !IsPhysicalPath(ReportsDirectory)) return;
        FileInfo[] files;
        try
        {
            files = new DirectoryInfo(ReportsDirectory).GetFiles("br-*.json");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }
        if (files.Length <= _retentionLimit) return;

        var candidates = new List<(FileInfo File, bool IsDraft, string SortKey)>(files.Length);
        foreach (var file in files)
        {
            string id = Path.GetFileNameWithoutExtension(file.Name);
            if (!IsValidId(id) || !IsPhysicalPath(file.FullName)) continue;
            var report = TryReadFile(file.FullName, id);
            bool isDraft = report is not null
                && string.Equals(report.Status, BugReportStatus.Draft, StringComparison.OrdinalIgnoreCase);
            string sortKey = report?.CreatedUtc ?? file.LastWriteTimeUtc.ToString("O", CultureInfo.InvariantCulture);
            candidates.Add((file, isDraft, sortKey));
        }

        int excess = candidates.Count - _retentionLimit;
        if (excess <= 0) return;

        // Prune oldest non-Draft first, then oldest Draft.
        candidates.Sort((a, b) =>
        {
            int draftCmp = a.IsDraft.CompareTo(b.IsDraft);
            if (draftCmp != 0) return draftCmp;
            int timeCmp = string.CompareOrdinal(a.SortKey, b.SortKey);
            return timeCmp != 0 ? timeCmp : string.CompareOrdinal(a.File.Name, b.File.Name);
        });

        int deleted = 0;
        foreach (var item in candidates)
        {
            if (deleted >= excess) break;
            try
            {
                item.File.Delete();
                deleted++;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    List<(string FileName, BugReport Report)> LoadAllLocked(string? requiredSuffix = null)
    {
        var result = new List<(string, BugReport)>();
        if (!Directory.Exists(ReportsDirectory)) return result;
        if (!IsPhysicalPath(ReportsDirectory))
            throw new IOException("Bug reports directory cannot be a symlink or reparse point.");

        foreach (string file in Directory.EnumerateFiles(ReportsDirectory, "br-*.json"))
        {
            string fileName = Path.GetFileName(file);
            if (requiredSuffix is not null
                && !fileName.EndsWith(requiredSuffix, StringComparison.OrdinalIgnoreCase))
                continue;
            string id = Path.GetFileNameWithoutExtension(fileName);
            if (!IsValidId(id)) continue;
            if (TryReadFile(file, id) is { } report)
                result.Add((fileName, report));
        }
        return result;
    }

    static int CompareNewestFirst((string FileName, BugReport Report) a, (string FileName, BugReport Report) b)
    {
        int timeCmp = string.CompareOrdinal(b.Report.CreatedUtc, a.Report.CreatedUtc);
        return timeCmp != 0 ? timeCmp : string.CompareOrdinal(b.FileName, a.FileName);
    }

    static BugReport? TryReadFile(string path, string expectedId, bool throwOnIoError = false)
    {
        if (!File.Exists(path)) return null;
        if (!IsPhysicalPath(path))
        {
            if (throwOnIoError)
                throw new IOException("Bug report file cannot be a symlink or reparse point.");
            return null;
        }
        try
        {
            var info = new FileInfo(path);
            if (info.Length <= 0 || info.Length > MaxFileBytes) return null;
            byte[]? bytes = ReadBoundedBytes(path, MaxFileBytes);
            if (bytes is null) return null;
            var report = JsonSerializer.Deserialize<BugReport>(bytes, BugReportJson.StoreOptions);
            if (report is null
                || !string.Equals(report.Id, expectedId, StringComparison.Ordinal)
                || report.CreatedUtc is null
                || report.Summary is null
                || report.Status is null
                || report.Source is null
                || report.Category is null)
                return null;
            return report;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (throwOnIoError) throw;
            return null;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            return null;
        }
    }

    static byte[]? ReadBoundedBytes(string path, int maxBytes)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var buffer = new MemoryStream();
        byte[] chunk = new byte[Math.Min(8192, maxBytes)];
        int total = 0;
        while (true)
        {
            int read = stream.Read(chunk, 0, Math.Min(chunk.Length, maxBytes - total + 1));
            if (read == 0) break;
            total += read;
            if (total > maxBytes) return null;
            buffer.Write(chunk, 0, read);
        }
        return buffer.ToArray();
    }

    internal static bool IsPhysicalPath(string path)
    {
        try
        {
            string full = Path.GetFullPath(path);
            string? root = Path.GetPathRoot(full);
            if (!string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
                full = Path.TrimEndingDirectorySeparator(full);

            for (string? current = full; !string.IsNullOrEmpty(current); current = Path.GetDirectoryName(current))
            {
                if (string.Equals(current, root, StringComparison.OrdinalIgnoreCase)) break;
                if (IsSymlinkOrReparsePoint(current)) return false;
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    static bool IsSymlinkOrReparsePoint(string path)
    {
        try
        {
            if (File.ResolveLinkTarget(path, returnFinalTarget: false) is not null)
                return true;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { }

        try
        {
            if (Directory.ResolveLinkTarget(path, returnFinalTarget: false) is not null)
                return true;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { }

        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                return true;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { }

        return false;
    }
}
