using System.Text;
using System.Text.RegularExpressions;

/// <summary>Strict privacy redactor scrubbing tokens, passwords, IPs, and absolute user paths.</summary>
public static partial class BugReportRedactor
{
    public const string RedactedToken = "[REDACTED_TOKEN]";
    public const string RedactedSecret = "[REDACTED_SECRET]";
    public const string RedactedEmail = "[REDACTED_EMAIL]";
    public const string RedactedIp = "[REDACTED_IP]";
    public const string RedactedPath = "[REDACTED_PATH]";

    public const int MaxActiveMods = 100;
    public const int MaxActiveModLength = 128;
    public const int MaxAreaNameLength = 128;
    public const int MaxAreaLevel = 200;
    public const int MaxErrorLength = 256;

    const int RegexTimeoutMs = 250;

    // URL embedded credentials (scheme followed by user:pass@host).
    [GeneratedRegex(
        @"(?i)([a-z][a-z0-9+.-]*://)([^/\s@:]+:[^/\s@]+@)",
        RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: RegexTimeoutMs)]
    private static partial Regex UrlUserInfoRegex();

    // Email addresses (linear bounded pattern with NonBacktracking engine).
    static readonly Regex EmailRegex = new(
        @"\b[A-Za-z0-9._%+-]{1,64}@[A-Za-z0-9-]{1,63}(?:\.[A-Za-z0-9-]{1,63}){0,8}\.[A-Za-z]{2,24}\b",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking,
        TimeSpan.FromMilliseconds(RegexTimeoutMs));

    // HTTP Authorization headers (redact full value to EOL for any scheme).
    [GeneratedRegex(
        @"(?i)(\bauthorization\s*:\s*)[^\r\n]+",
        RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: RegexTimeoutMs)]
    private static partial Regex AuthorizationHeaderRegex();

    // Bearer / Basic authorization tokens outside full Authorization headers.
    [GeneratedRegex(
        @"(?i)\b(Bearer|Basic)\s+[A-Za-z0-9\-._~+/]+=*",
        RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: RegexTimeoutMs)]
    private static partial Regex AuthSchemeRegex();

    // Common provider tokens (GitHub PATs, OpenAI/Anthropic/AWS keys, JWTs, Google keys).
    [GeneratedRegex(
        @"\b(?:gh[pousr]_[A-Za-z0-9_]{20,}|github_pat_[A-Za-z0-9_]{20,}" +
        @"|sk-[A-Za-z0-9\-_]{16,}|AIza[0-9A-Za-z\-_]{20,}|A[KS]IA[0-9A-Z]{16}" +
        @"|eyJ[A-Za-z0-9\-_]{10,}\.[A-Za-z0-9\-_]{10,}\.[A-Za-z0-9\-_]{10,})\b",
        RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: RegexTimeoutMs)]
    private static partial Regex KnownTokenRegex();

    // HTTP Cookie / Set-Cookie headers (redact full value to EOL, including semicolon-separated pairs).
    [GeneratedRegex(
        @"(?i)(\b(?:set-)?cookie\s*:\s*)[^\r\n]+",
        RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: RegexTimeoutMs)]
    private static partial Regex CookieHeaderRegex();

    // JSON or key=value secret fields (password, secret, token, api_key, private_key, cookie, auth, aws secret).
    [GeneratedRegex(
        @"(?i)([""']?(?:password|passwd|pwd|secret|token|api[_-]?key|access[_-]?token|refresh[_-]?token" +
        @"|authorization|cookie|session[_-]?key|client[_-]?secret|private[_-]?key" +
        @"|aws[_-]?secret[_-]?access[_-]?key)[""']?\s*[:=]\s*)" +
        @"(?:""(?:\\.|[^""\\\r\n])*""|'(?:\\.|[^'\\\r\n])*'|\[REDACTED_[A-Z_]+\]|[^\s,;}\]]+)",
        RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: RegexTimeoutMs)]
    private static partial Regex SecretKeyValueRegex();

    // Windows drive paths (including spaces and \\?\ prefixes) and UNC / \\?\UNC\ shares.
    [GeneratedRegex(
        @"(?i)(?:\\\\\?\\(?:UNC\\[A-Za-z0-9._-]+|[A-Z]:)|[A-Z]:|\\\\[A-Za-z0-9._-]+)" +
        @"(?:[\\/][^\s\\/""'<>|,;)\]]+(?:[ ][^\s\\/""'<>|,;)\]]+)*(?=[\\/])" +
        @"|[\\/][^\s\\/""'<>|,;)\]]+(?:[ ][^\s\\/""'<>|,;)\]]+)*\.[A-Za-z0-9]{1,8}(?![A-Za-z0-9_])" +
        @"|[\\/][^\s\\/""'<>|,;)\]]+)+",
        RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: RegexTimeoutMs)]
    private static partial Regex WindowsPathRegex();

    // Unix absolute user/system paths (/home/..., /Users/..., /media/..., ~/...).
    [GeneratedRegex(
        @"(?<![A-Za-z0-9._-])(?:~/[^\s""'<>|,;)\]]+|/(?:home|Users|root|var|tmp|etc|opt|mnt|media)/[^\s""'<>|,;)\]]+)",
        RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: RegexTimeoutMs)]
    private static partial Regex UnixPathRegex();

    const string Ipv4CorePattern =
        @"(?:(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)\.){3}(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)";

    // IPv4 addresses (optionally with :port).
    [GeneratedRegex(
        @"\b" + Ipv4CorePattern + @"(?::\d{1,5})?\b",
        RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: RegexTimeoutMs)]
    private static partial Regex Ipv4Regex();

    // IPv6 addresses (bracketed, full 8-group, IPv4-mapped/embedded, and compressed :: including 7-group trailing ::).
    [GeneratedRegex(
        @"(?:\[(?:" +
        @"(?:[0-9a-fA-F]{1,4}:){6}" + Ipv4CorePattern +
        @"|(?:[0-9a-fA-F]{1,4}:){1,5}:(?:[0-9a-fA-F]{1,4}:){0,4}" + Ipv4CorePattern +
        @"|::(?:[0-9a-fA-F]{1,4}:){0,5}" + Ipv4CorePattern +
        @"|(?:[0-9a-fA-F]{1,4}:){7}[0-9a-fA-F]{1,4}" +
        @"|(?:[0-9a-fA-F]{1,4}:){1,7}:(?:[0-9a-fA-F]{1,4}(?::[0-9a-fA-F]{1,4}){0,5})?" +
        @"|::(?:[0-9a-fA-F]{1,4}:){0,6}[0-9a-fA-F]{1,4}|::)\](?::\d{1,5})?" +
        @"|(?<![A-Za-z0-9_:])(?:" +
        @"(?:(?:[0-9a-fA-F]{1,4}:){6}" + Ipv4CorePattern +
        @"|(?:[0-9a-fA-F]{1,4}:){1,5}:(?:[0-9a-fA-F]{1,4}:){0,4}" + Ipv4CorePattern +
        @"|::(?:[0-9a-fA-F]{1,4}:){0,5}" + Ipv4CorePattern + @")(?::\d{1,5})?" +
        @"|(?:[0-9a-fA-F]{1,4}:){7}[0-9a-fA-F]{1,4}" +
        @"|(?:[0-9a-fA-F]{1,4}:){1,7}:(?:[0-9a-fA-F]{1,4}(?::[0-9a-fA-F]{1,4}){0,5})?" +
        @"|::(?:[0-9a-fA-F]{1,4}:){0,6}[0-9a-fA-F]{1,4})(?![A-Za-z0-9_:]|\.[A-Za-z0-9]))",
        RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: RegexTimeoutMs)]
    private static partial Regex Ipv6Regex();

    /// <summary>Redacts sensitive tokens, secrets, paths, and IPs from <paramref name="input"/>.</summary>
    public static string Redact(string? input) => RedactCore(input, redactIpv4: true);

    /// <summary>Redacts and bounds <paramref name="input"/> to at most <paramref name="maxLength"/> chars.</summary>
    public static string Redact(string? input, int maxLength, bool keepTail = false)
    {
        string clean = Redact(input);
        if (maxLength <= 0 || clean.Length <= maxLength) return clean;
        return keepTail ? TruncateTail(clean, maxLength) : TruncateHead(clean, maxLength);
    }

    /// <summary>Redacts an OS description without mangling kernel versions (e.g. <c>Unix 6.12.57.1</c>).</summary>
    internal static string RedactOs(string? input, int maxLength = 128)
    {
        string clean = RedactCore(input, redactIpv4: false);
        if (maxLength <= 0 || clean.Length <= maxLength) return clean;
        return TruncateHead(clean, maxLength);
    }

    static string RedactCore(string? input, bool redactIpv4)
    {
        if (string.IsNullOrEmpty(input)) return "";
        string text = input.Replace("\r\n", "\n").Replace('\r', '\n');
        text = UrlUserInfoRegex().Replace(text, "$1" + RedactedSecret + "@");
        text = AuthorizationHeaderRegex().Replace(text, "$1" + RedactedSecret);
        text = AuthSchemeRegex().Replace(text, "$1 " + RedactedToken);
        text = KnownTokenRegex().Replace(text, RedactedToken);
        text = SecretKeyValueRegex().Replace(text, "$1" + RedactedSecret);
        text = CookieHeaderRegex().Replace(text, "$1" + RedactedSecret);
        text = EmailRegex.Replace(text, RedactedEmail);
        text = WindowsPathRegex().Replace(text, RedactedPath);
        text = UnixPathRegex().Replace(text, RedactedPath);
        // Run IPv6 before IPv4 so IPv4-mapped IPv6 addresses (e.g. ::ffff:192.0.2.1) do not leak prefixes.
        text = Ipv6Regex().Replace(text, RedactedIp);
        if (redactIpv4)
            text = Ipv4Regex().Replace(text, RedactedIp);
        return text;
    }

    /// <summary>Redacts, strips control chars/newlines, and bounds text for single-line chat/error display.</summary>
    public static string SanitizeSingleLine(string? input, int maxLength = MaxErrorLength)
    {
        string redacted = Redact(input);
        if (redacted.Length == 0) return "";

        var sb = new StringBuilder(redacted.Length);
        bool prevSpace = false;
        foreach (char c in redacted)
        {
            if (char.IsControl(c) || char.IsWhiteSpace(c))
            {
                if (!prevSpace && sb.Length > 0)
                {
                    sb.Append(' ');
                    prevSpace = true;
                }
            }
            else
            {
                sb.Append(c);
                prevSpace = false;
            }
        }
        string clean = sb.ToString().Trim();
        return maxLength > 0 && clean.Length > maxLength ? TruncateHead(clean, maxLength) : clean;
    }

    /// <summary>Returns a redacted copy of <paramref name="report"/> respecting configured field limits.</summary>
    public static BugReport RedactReport(BugReport report, BugReportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(report);
        var opts = options ?? new BugReportOptions();
        string summary = Redact(report.Summary, opts.MaxSummaryLength);
        string description = Redact(report.Description, opts.MaxDescriptionLength);

        var env = RedactEnvironment(report.Environment);
        BugReportArea? area = report.Area is null
            ? null
            : report.Area with
            {
                WorldAreaId = Redact(report.Area.WorldAreaId, MaxAreaNameLength),
                WorldAreaName = Redact(report.Area.WorldAreaName, MaxAreaNameLength),
                AreaLevel = Math.Clamp(report.Area.AreaLevel, 0, MaxAreaLevel),
            };

        string? pobCode = report.PobCode;
        if (pobCode is not null && pobCode.Length > opts.MaxPobLength)
            pobCode = null;

        BugReportDiagnosticsData? diag = report.Diagnostics is null
            ? null
            : new BugReportDiagnosticsData(
                PacketHistory: Redact(report.Diagnostics.PacketHistory, opts.MaxPacketHistoryLength, keepTail: true),
                ServerTrace: Redact(report.Diagnostics.ServerTrace, opts.MaxServerTraceLength, keepTail: true),
                ExtraLogs: Redact(report.Diagnostics.ExtraLogs, opts.MaxExtraLogsLength, keepTail: true));

        BugReportSubmission? submission = report.Submission is null
            ? null
            : report.Submission with
            {
                LastError = report.Submission.LastError is null
                    ? null
                    : SanitizeSingleLine(report.Submission.LastError, MaxErrorLength),
            };

        return report with
        {
            Summary = summary,
            Description = description,
            Environment = env,
            Area = area,
            PobCode = pobCode,
            Diagnostics = diag,
            Submission = submission,
        };
    }

    /// <summary>Truncates from the end without splitting UTF-16 surrogate pairs.</summary>
    public static string TruncateHead(string text, int maxLength, string marker = "...")
    {
        if (string.IsNullOrEmpty(text) || maxLength <= 0) return "";
        if (text.Length <= maxLength) return text;
        if (maxLength <= marker.Length) return SliceHeadSafe(text, maxLength);
        return SliceHeadSafe(text, maxLength - marker.Length) + marker;
    }

    /// <summary>Truncates from the start without splitting UTF-16 surrogate pairs.</summary>
    public static string TruncateTail(string text, int maxLength, string marker = "...\n")
    {
        if (string.IsNullOrEmpty(text) || maxLength <= 0) return "";
        if (text.Length <= maxLength) return text;
        if (maxLength <= marker.Length) return SliceTailSafe(text, maxLength);
        int keep = maxLength - marker.Length;
        string tail = SliceTailSafe(text, keep);
        int nl = tail.IndexOf('\n');
        if (nl >= 0 && nl + 1 < tail.Length) tail = tail[(nl + 1)..];
        return marker + tail;
    }

    /// <summary>Slices the first <paramref name="maxLength"/> UTF-16 units without splitting surrogates.</summary>
    public static string SliceHeadSafe(string text, int maxLength)
    {
        if (string.IsNullOrEmpty(text) || maxLength <= 0) return "";
        int cut = Math.Clamp(maxLength, 0, text.Length);
        if (cut > 0 && cut < text.Length && char.IsHighSurrogate(text[cut - 1]))
            cut--;
        return text[..cut];
    }

    static string SliceTailSafe(string text, int maxLength)
    {
        if (string.IsNullOrEmpty(text) || maxLength <= 0) return "";
        int keep = Math.Clamp(maxLength, 0, text.Length);
        int start = text.Length - keep;
        if (start > 0 && start < text.Length && char.IsLowSurrogate(text[start]))
            start++;
        return text[start..];
    }

    static BugReportEnvironment RedactEnvironment(BugReportEnvironment? env)
    {
        if (env is null)
            return new BugReportEnvironment("unknown", "unknown", "unknown", "unknown", []);

        var mods = new List<string>();
        if (env.ActiveMods is not null)
        {
            foreach (string mod in env.ActiveMods)
            {
                if (mods.Count >= MaxActiveMods) break;
                string clean = SanitizeSingleLine(mod, MaxActiveModLength);
                if (clean.Length > 0) mods.Add(clean);
            }
        }

        return new BugReportEnvironment(
            ServerVersion: Redact(env.ServerVersion, 64),
            ServerCommit: Redact(env.ServerCommit, 64),
            ClientVersion: Redact(env.ClientVersion, 64),
            Os: RedactOs(env.Os, 128),
            ActiveMods: mods);
    }
}
