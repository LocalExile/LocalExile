using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

/// <summary>Storage abstraction for local <c>bug-report-schema-v1</c> JSON files.</summary>
public interface IBugReportStore
{
    string ReportsDirectory { get; }
    string PathFor(string id);
    string Save(BugReport report);
    BugReport? Load(string id);
    IReadOnlyList<BugReport> ListRecent(int limit = 20);
    BugReport? FindLatestDraft();
}

/// <summary>Atomic local JSON store with retention pruning, UTF-8 without BOM, and LF newlines.</summary>
public sealed partial class BugReportStore : IBugReportStore
{
    static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    readonly Lock _gate = new();
    readonly int _retentionLimit;

    [GeneratedRegex(@"^br-\d{8}-\d{6}-[0-9a-f]{4}$")]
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

    /// <summary>Generates a schema-compliant report ID: <c>br-YYYYMMDD-HHMMSS-&lt;4hex&gt;</c>.</summary>
    public static string GenerateId(DateTimeOffset? utcNow = null)
    {
        var ts = (utcNow ?? DateTimeOffset.UtcNow).ToUniversalTime();
        Span<byte> random = stackalloc byte[2];
        RandomNumberGenerator.Fill(random);
        string hex = Convert.ToHexString(random).ToLowerInvariant();
        return string.Create(CultureInfo.InvariantCulture, $"br-{ts:yyyyMMdd}-{ts:HHmmss}-{hex}");
    }

    public static bool IsValidId(string? id) => !string.IsNullOrEmpty(id) && ReportIdRegex().IsMatch(id);

    public string PathFor(string id)
    {
        if (!IsValidId(id))
            throw new ArgumentException($"Invalid bug report id '{id}'.", nameof(id));
        return Path.Combine(ReportsDirectory, id + ".json");
    }

    /// <summary>Atomically writes <paramref name="report"/> via sibling temp file and enforces retention.</summary>
    public string Save(BugReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        string finalPath = PathFor(report.Id);
        string json = JsonSerializer.Serialize(report, BugReportJson.StoreOptions);
        if (!json.EndsWith('\n')) json += "\n";

        lock (_gate)
        {
            Directory.CreateDirectory(ReportsDirectory);
            string tmpPath = $"{finalPath}.tmp.{Guid.NewGuid():N}";
            try
            {
                File.WriteAllText(tmpPath, json, Utf8NoBom);
                File.Move(tmpPath, finalPath, overwrite: true);
            }
            finally
            {
                if (File.Exists(tmpPath))
                {
                    try { File.Delete(tmpPath); }
                    catch (IOException) { }
                }
            }
            PruneLocked();
        }
        return finalPath;
    }

    public BugReport? Load(string id)
    {
        if (!IsValidId(id)) return null;
        string path = PathFor(id);
        lock (_gate) return TryReadFile(path);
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
        if (!Directory.Exists(ReportsDirectory)) return;
        var files = new DirectoryInfo(ReportsDirectory).GetFiles("br-*.json");
        if (files.Length <= _retentionLimit) return;

        int excess = files.Length - _retentionLimit;
        var candidates = new List<(FileInfo File, bool IsDraft, string SortKey)>(files.Length);
        foreach (var file in files)
        {
            string id = Path.GetFileNameWithoutExtension(file.Name);
            if (!IsValidId(id)) continue;
            var report = TryReadFile(file.FullName);
            bool isDraft = report is not null
                && string.Equals(report.Status, BugReportStatus.Draft, StringComparison.OrdinalIgnoreCase);
            string sortKey = report?.CreatedUtc ?? file.LastWriteTimeUtc.ToString("O", CultureInfo.InvariantCulture);
            candidates.Add((file, isDraft, sortKey));
        }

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

    List<(string FileName, BugReport Report)> LoadAllLocked()
    {
        var result = new List<(string, BugReport)>();
        if (!Directory.Exists(ReportsDirectory)) return result;
        foreach (string file in Directory.EnumerateFiles(ReportsDirectory, "br-*.json"))
        {
            string id = Path.GetFileNameWithoutExtension(file);
            if (!IsValidId(id)) continue;
            if (TryReadFile(file) is { } report)
                result.Add((Path.GetFileName(file), report));
        }
        return result;
    }

    static int CompareNewestFirst((string FileName, BugReport Report) a, (string FileName, BugReport Report) b)
    {
        int timeCmp = string.CompareOrdinal(b.Report.CreatedUtc, a.Report.CreatedUtc);
        return timeCmp != 0 ? timeCmp : string.CompareOrdinal(b.FileName, a.FileName);
    }

    static BugReport? TryReadFile(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            string json = File.ReadAllText(path, Utf8NoBom);
            return JsonSerializer.Deserialize<BugReport>(json, BugReportJson.StoreOptions);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }
}
