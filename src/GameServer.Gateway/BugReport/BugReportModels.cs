using System.Globalization;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

/// <summary>Lifecycle status values for local bug reports (<c>bug-report-schema-v1</c>).</summary>
public static class BugReportStatus
{
    public const string Draft = "Draft";
    public const string Reported = "Reported";
    public const string Failed = "Failed";
}

/// <summary>Origin source values for bug reports (<c>bug-report-schema-v1</c>).</summary>
public static class BugReportSource
{
    public const string InGame = "in-game";
    public const string Waypoint = "waypoint";
    public const string Crash = "crash";
}

/// <summary>Category values for bug reports (<c>bug-report-schema-v1</c>).</summary>
public static class BugReportCategory
{
    public const string Gameplay = "gameplay";
    public const string Combat = "combat";
    public const string Quest = "quest";
    public const string Ui = "ui";
    public const string Crash = "crash";
    public const string Other = "other";

    /// <summary>Normalizes a category string against allowed values, defaulting to <see cref="Gameplay"/>.</summary>
    public static string Normalize(string? category)
    {
        if (string.IsNullOrWhiteSpace(category)) return Gameplay;
        return category.Trim().ToLowerInvariant() switch
        {
            Gameplay => Gameplay,
            Combat => Combat,
            Quest => Quest,
            Ui => Ui,
            Crash => Crash,
            Other => Other,
            _ => Gameplay,
        };
    }
}

/// <summary>Helpers for generating and parsing bug report IDs and short 4-character codes.</summary>
public static partial class BugReportIds
{
    /// <summary>Unambiguous lowercase Crockford-style alphabet excluding <c>0/o/1/i/l/u</c>.</summary>
    public const string Alphabet = "23456789abcdefghjkmnpqrstvwxyz";
    public const int ShortCodeLength = 4;

    [GeneratedRegex(
        @"\A(?:[23456789abcdefghjkmnpqrstvwxyz]{4}|[0-9a-f]{4})\z",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        matchTimeoutMilliseconds: 250)]
    private static partial Regex ShortCodeRegex();

    /// <summary>Generates a random 4-character unambiguous code from <see cref="Alphabet"/>.</summary>
    public static string GenerateShortCode() =>
        string.Create(ShortCodeLength, 0, static (span, _) =>
        {
            for (int i = 0; i < span.Length; i++)
                span[i] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
        });

    /// <summary>Returns the trailing short code after the last <c>-</c> (e.g. <c>k4m9</c>).</summary>
    public static string ShortCode(string? fullId)
    {
        if (string.IsNullOrEmpty(fullId)) return "";
        int dash = fullId.LastIndexOf('-');
        return dash >= 0 && dash + 1 < fullId.Length ? fullId[(dash + 1)..] : fullId;
    }

    /// <summary>True when <paramref name="code"/> is a valid 4-character short code (new or legacy hex).</summary>
    public static bool IsValidShortCode(string? code) =>
        !string.IsNullOrEmpty(code) && ShortCodeRegex().IsMatch(code);
}

/// <summary>Mod-facing request payload for capturing (and optionally submitting) a bug report.</summary>
public sealed record BugReportRequest(
    string Summary,
    string? Description = null,
    string? Category = null,
    bool SubmitNow = false);

/// <summary>Mod-facing result returned by <c>Game.BugReports.CaptureAsync</c> and <c>SubmitAsync</c>.</summary>
public sealed record BugReportOutcome(
    bool Ok,
    string? ReportId = null,
    string? ShortId = null,
    string? IssueUrl = null,
    string? Error = null);

/// <summary>Runtime environment metadata captured with a bug report.</summary>
public sealed record BugReportEnvironment(
    string ServerVersion,
    string ServerCommit,
    string ClientVersion,
    string Os,
    IReadOnlyList<string> ActiveMods);

/// <summary>Current area snapshot captured with an in-game bug report.</summary>
public sealed record BugReportArea(
    string WorldAreaId,
    string WorldAreaName,
    int AreaLevel,
    uint Seed,
    int X,
    int Y);

/// <summary>Bounded, redacted diagnostic text blocks attached to a bug report.</summary>
public sealed record BugReportDiagnosticsData(
    string PacketHistory,
    string ServerTrace,
    string ExtraLogs = "");

/// <summary>Submission outcome recorded on the local report JSON after a relay attempt.</summary>
public sealed record BugReportSubmission(
    string? AttemptedUtc = null,
    int? IssueNumber = null,
    string? IssueUrl = null,
    string? LastError = null);

/// <summary>Local bug report record matching <c>bug-report-schema-v1</c> (<c>schemaVersion: 1</c>).</summary>
public sealed record BugReport
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;
    public required string Id { get; init; }
    public required string CreatedUtc { get; init; }
    public string Status { get; init; } = BugReportStatus.Draft;
    public string Source { get; init; } = BugReportSource.InGame;
    public string Category { get; init; } = BugReportCategory.Gameplay;
    public required string Summary { get; init; }
    public string Description { get; init; } = "";
    public BugReportEnvironment? Environment { get; init; }
    public BugReportArea? Area { get; init; }
    public string? PobCode { get; init; }
    public BugReportDiagnosticsData? Diagnostics { get; init; }
    public BugReportSubmission? Submission { get; init; } = new();
    /// <summary>Local-only draft owner key (never copied into <see cref="BugReportRelayPayload"/>).</summary>
    [JsonPropertyName("ownerKey")]
    public string? OwnerKey { get; init; }

    public static string FormatUtc(DateTimeOffset utc) =>
        utc.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
}

/// <summary>Wire request body sent to <c>POST /v1/reports</c> on the bug relay.</summary>
public sealed record BugReportRelayPayload(
    int SchemaVersion,
    string Id,
    string Source,
    string Category,
    string Summary,
    string Description,
    BugReportEnvironment Environment,
    BugReportArea? Area,
    string? PobCode,
    BugReportDiagnosticsData? Diagnostics)
{
    public static BugReportRelayPayload FromReport(BugReport report) => new(
        report.SchemaVersion,
        report.Id,
        report.Source,
        report.Category,
        report.Summary,
        report.Description,
        report.Environment ?? new BugReportEnvironment("unknown", "unknown", "unknown", "unknown", []),
        report.Area,
        report.PobCode,
        report.Diagnostics);
}

/// <summary>Wire response body returned by <c>POST /v1/reports</c>.</summary>
public sealed record BugReportRelayResponse(
    int? IssueNumber = null,
    string? IssueUrl = null,
    string? Error = null,
    int? RetryAfterSeconds = null);

/// <summary>Shared JSON serialization settings for local bug report storage and relay HTTP.</summary>
public static class BugReportJson
{
    public static readonly JsonSerializerOptions StoreOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        AllowDuplicateProperties = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = true,
        NewLine = "\n",
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    public static readonly JsonSerializerOptions WireOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        AllowDuplicateProperties = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
}
