/// <summary>Configuration for local storage, confirmation flow, rate limiting, and relay upload.</summary>
public sealed record BugReportOptions
{
    public const string ReportsDirEnvVar = "LOCALEXILE_BUG_REPORTS_DIR";
    public const string RelayUrlEnvVar = "LOCALEXILE_BUG_RELAY_URL";
    public const string RequireConfirmEnvVar = "LOCALEXILE_BUG_REQUIRE_CONFIRM";
    public const string ServerCommitEnvVar = "LOCALEXILE_SERVER_COMMIT";

    public const string DefaultRelayUrl = "https://localexile-bug-relay.localexile.workers.dev/v1/reports";

    public const int DefaultRetentionLimit = 100;
    public const int DefaultMaxBodyBytes = 61_440;
    public static readonly TimeSpan MinRelayTimeout = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan MaxRelayTimeout = TimeSpan.FromSeconds(60);
    public const int DefaultMaxSummaryLength = 200;
    public const int DefaultMaxDescriptionLength = 8_000;
    public const int DefaultMaxPobLength = 24_000;
    public const int DefaultMaxPacketHistoryLength = 12_000;
    public const int DefaultMaxServerTraceLength = 12_000;
    public const int DefaultMaxExtraLogsLength = 8_000;

    /// <summary>When true, <c>/bug &lt;msg&gt;</c> saves a Draft and waits for <c>/bug confirm</c>.</summary>
    public bool RequireConfirm { get; init; } = true;

    /// <summary>
    /// Relay endpoint (<c>POST /v1/reports</c>). Defaults to <see cref="DefaultRelayUrl"/>;
    /// null/empty or "off" keeps reporting local-only.
    /// </summary>
    public string? RelayUrl { get; init; } = DefaultRelayUrl;

    /// <summary>Directory where <c>br-*.json</c> files are stored.</summary>
    public string ReportsDirectory { get; init; } = DefaultReportsDirectory();

    public int RetentionLimit { get; init; } = DefaultRetentionLimit;
    public TimeSpan RelayTimeout { get; init; } = TimeSpan.FromSeconds(10);
    public TimeSpan PlayerCooldown { get; init; } = TimeSpan.FromSeconds(10);
    public int MaxBodyBytes { get; init; } = DefaultMaxBodyBytes;
    public int MaxSummaryLength { get; init; } = DefaultMaxSummaryLength;
    public int MaxDescriptionLength { get; init; } = DefaultMaxDescriptionLength;
    public int MaxPobLength { get; init; } = DefaultMaxPobLength;
    public int MaxPacketHistoryLength { get; init; } = DefaultMaxPacketHistoryLength;
    public int MaxServerTraceLength { get; init; } = DefaultMaxServerTraceLength;
    public int MaxExtraLogsLength { get; init; } = DefaultMaxExtraLogsLength;

    /// <summary>True when a valid non-disabled HTTP(S) relay URL is configured.</summary>
    public bool IsRelayEnabled => NormalizeRelayUrl(RelayUrl) is not null;

    /// <summary>Returns the validated relay URL, or null when unset/disabled.</summary>
    public static string? NormalizeRelayUrl(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        string trimmed = raw.Trim();
        if (trimmed.Equals("0", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("off", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("false", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("disabled", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("none", StringComparison.OrdinalIgnoreCase))
            return null;
        foreach (char c in trimmed)
            if (char.IsControl(c) || char.IsWhiteSpace(c)) return null;
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)) return null;
        if (!string.IsNullOrEmpty(uri.UserInfo)) return null;
        if (uri.Scheme == Uri.UriSchemeHttps) return uri.ToString();
        if (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback) return uri.ToString();
        return null;
    }

    /// <summary>Clamps <paramref name="timeout"/> to the safe relay range [5s, 60s].</summary>
    public static TimeSpan ClampRelayTimeout(TimeSpan timeout)
    {
        if (timeout < MinRelayTimeout) return MinRelayTimeout;
        if (timeout > MaxRelayTimeout) return MaxRelayTimeout;
        return timeout;
    }

    public static string DefaultReportsDirectory()
    {
        string? envDir = Environment.GetEnvironmentVariable(ReportsDirEnvVar);
        if (!string.IsNullOrWhiteSpace(envDir)) return envDir.Trim();
        return Path.Combine(Directory.GetCurrentDirectory(), "bug-reports");
    }

    public static BugReportOptions FromEnvironment()
    {
        bool requireConfirm = true;
        string? confirmEnv = Environment.GetEnvironmentVariable(RequireConfirmEnvVar);
        if (!string.IsNullOrWhiteSpace(confirmEnv))
        {
            string v = confirmEnv.Trim();
            requireConfirm = !(v.Equals("0", StringComparison.OrdinalIgnoreCase)
                || v.Equals("false", StringComparison.OrdinalIgnoreCase)
                || v.Equals("off", StringComparison.OrdinalIgnoreCase));
        }

        string? envRelay = Environment.GetEnvironmentVariable(RelayUrlEnvVar);
        string? relayUrl = string.IsNullOrWhiteSpace(envRelay)
            ? DefaultRelayUrl
            : NormalizeRelayUrl(envRelay);

        return new BugReportOptions
        {
            RequireConfirm = requireConfirm,
            RelayUrl = relayUrl,
            ReportsDirectory = DefaultReportsDirectory(),
        };
    }
}
