using System.Text.RegularExpressions;

/// <summary>Strict privacy redactor scrubbing tokens, passwords, IPs, and absolute user paths.</summary>
public static partial class BugReportRedactor
{
    public const string RedactedToken = "[REDACTED_TOKEN]";
    public const string RedactedSecret = "[REDACTED_SECRET]";
    public const string RedactedIp = "[REDACTED_IP]";
    public const string RedactedPath = "[REDACTED_PATH]";

    // Bearer / Basic authorization headers.
    [GeneratedRegex(@"(?i)\b(Bearer|Basic)\s+[A-Za-z0-9\-._~+/]+=*")]
    private static partial Regex AuthSchemeRegex();

    // Common provider tokens (GitHub PATs, OpenAI/Anthropic keys, JWTs, Slack/Google keys).
    [GeneratedRegex(
        @"\b(?:gh[pousr]_[A-Za-z0-9_]{20,}|github_pat_[A-Za-z0-9_]{20,}" +
        @"|sk-[A-Za-z0-9\-_]{16,}|AIza[0-9A-Za-z\-_]{20,}" +
        @"|eyJ[A-Za-z0-9\-_]{10,}\.[A-Za-z0-9\-_]{10,}\.[A-Za-z0-9\-_]{10,})\b")]
    private static partial Regex KnownTokenRegex();

    // JSON or key=value secret fields (password, passwd, pwd, secret, token, api_key, apikey, cookie, authorization).
    [GeneratedRegex(
        @"(?i)([""']?(?:password|passwd|pwd|secret|token|api[_-]?key|access[_-]?token|refresh[_-]?token" +
        @"|authorization|cookie|session[_-]?key|client[_-]?secret)[""']?\s*[:=]\s*)" +
        @"(?:""[^""\r\n]*""|'[^'\r\n]*'|[^\s,;}\]]+)")]
    private static partial Regex SecretKeyValueRegex();

    // Windows drive paths (e.g. C:\Users\Alice\..., H:\AI\..., D:/foo/bar) and UNC shares (\\host\share\...).
    [GeneratedRegex(@"(?i)(?:[A-Z]:[\\/][^\s""'<>|,;)\]]+|\\\\[A-Za-z0-9._-]+\\[^\s""'<>|,;)\]]+)")]
    private static partial Regex WindowsPathRegex();

    // Unix absolute user/system paths (/home/..., /Users/..., /root/..., /var/..., /tmp/..., /etc/...).
    [GeneratedRegex(@"(?<![A-Za-z0-9._-])/(?:home|Users|root|var|tmp|etc|opt|mnt)/[^\s""'<>|,;)\]]+")]
    private static partial Regex UnixPathRegex();

    // IPv4 addresses (optionally with :port).
    [GeneratedRegex(
        @"\b(?:(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)\.){3}" +
        @"(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)(?::\d{1,5})?\b")]
    private static partial Regex Ipv4Regex();

    // IPv6 addresses (bracketed, full 8-group, and RFC 5952 compressed :: forms; excludes HH:MM:SS timestamps).
    [GeneratedRegex(
        @"(?:\[(?:(?:[0-9a-fA-F]{1,4}:){7}[0-9a-fA-F]{1,4}" +
        @"|(?:[0-9a-fA-F]{1,4}:){1,6}:(?:[0-9a-fA-F]{1,4}(?::[0-9a-fA-F]{1,4}){0,5})?" +
        @"|::(?:[0-9a-fA-F]{1,4}:){0,6}[0-9a-fA-F]{1,4}|::)\](?::\d{1,5})?" +
        @"|(?<![A-Za-z0-9_:])(?:[0-9a-fA-F]{1,4}:){7}[0-9a-fA-F]{1,4}(?![A-Za-z0-9_:])" +
        @"|(?<![A-Za-z0-9_:])(?:[0-9a-fA-F]{1,4}:){1,6}:" +
        @"(?:[0-9a-fA-F]{1,4}(?::[0-9a-fA-F]{1,4}){0,5})?(?![A-Za-z0-9_:])" +
        @"|(?<![A-Za-z0-9_:])::(?:[0-9a-fA-F]{1,4}:){0,6}[0-9a-fA-F]{1,4}(?![A-Za-z0-9_:]))")]
    private static partial Regex Ipv6Regex();

    /// <summary>Redacts sensitive tokens, secrets, paths, and IPs from <paramref name="input"/>.</summary>
    public static string Redact(string? input)
    {
        if (string.IsNullOrEmpty(input)) return "";
        string text = input.Replace("\r\n", "\n").Replace('\r', '\n');
        text = AuthSchemeRegex().Replace(text, "$1 " + RedactedToken);
        text = KnownTokenRegex().Replace(text, RedactedToken);
        text = SecretKeyValueRegex().Replace(text, "$1" + RedactedSecret);
        text = WindowsPathRegex().Replace(text, RedactedPath);
        text = UnixPathRegex().Replace(text, RedactedPath);
        text = Ipv4Regex().Replace(text, RedactedIp);
        text = Ipv6Regex().Replace(text, RedactedIp);
        return text;
    }

    /// <summary>Redacts and bounds <paramref name="input"/> to at most <paramref name="maxLength"/> chars.</summary>
    public static string Redact(string? input, int maxLength, bool keepTail = false)
    {
        string clean = Redact(input);
        if (maxLength <= 0 || clean.Length <= maxLength) return clean;
        return keepTail ? TruncateTail(clean, maxLength) : TruncateHead(clean, maxLength);
    }

    /// <summary>Returns a redacted copy of <paramref name="report"/> respecting configured field limits.</summary>
    public static BugReport RedactReport(BugReport report, BugReportOptions? options = null)
    {
        var opts = options ?? new BugReportOptions();
        string summary = Redact(report.Summary, opts.MaxSummaryLength);
        string description = Redact(report.Description, opts.MaxDescriptionLength);

        var env = report.Environment with
        {
            Os = Redact(report.Environment.Os, 128),
            ServerVersion = Redact(report.Environment.ServerVersion, 64),
            ServerCommit = Redact(report.Environment.ServerCommit, 64),
            ClientVersion = Redact(report.Environment.ClientVersion, 64),
        };

        BugReportDiagnosticsData? diag = report.Diagnostics is null
            ? null
            : new BugReportDiagnosticsData(
                PacketHistory: Redact(report.Diagnostics.PacketHistory, opts.MaxPacketHistoryLength, keepTail: true),
                ServerTrace: Redact(report.Diagnostics.ServerTrace, opts.MaxServerTraceLength, keepTail: true),
                ExtraLogs: Redact(report.Diagnostics.ExtraLogs, opts.MaxExtraLogsLength, keepTail: true));

        return report with
        {
            Summary = summary,
            Description = description,
            Environment = env,
            Diagnostics = diag,
        };
    }

    static string TruncateHead(string text, int maxLength)
    {
        const string marker = "...";
        if (maxLength <= marker.Length) return text[..maxLength];
        return text[..(maxLength - marker.Length)] + marker;
    }

    static string TruncateTail(string text, int maxLength)
    {
        const string marker = "...\n";
        if (maxLength <= marker.Length) return text[^maxLength..];
        int keep = maxLength - marker.Length;
        string tail = text[^keep..];
        int nl = tail.IndexOf('\n');
        if (nl >= 0 && nl + 1 < tail.Length) tail = tail[(nl + 1)..];
        return marker + tail;
    }
}
