using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

/// <summary>Outcome of a single bug-report relay submission attempt.</summary>
public sealed record BugReportRelayResult(
    bool Sent,
    bool Disabled = false,
    int? IssueNumber = null,
    string? IssueUrl = null,
    string? Error = null,
    int? StatusCode = null,
    int? RetryAfterSeconds = null,
    bool Attempted = true)
{
    public static BugReportRelayResult RelayDisabled() =>
        new(
            Sent: false,
            Disabled: true,
            Error: "Bug relay is disabled (LOCALEXILE_BUG_RELAY_URL disabled or invalid).",
            Attempted: false);

    public static BugReportRelayResult Success(int? issueNumber, string issueUrl, int statusCode) =>
        new(Sent: true, IssueNumber: issueNumber, IssueUrl: issueUrl, StatusCode: statusCode, Attempted: true);

    public static BugReportRelayResult Failure(
        string error,
        int? statusCode = null,
        int? retryAfterSeconds = null,
        bool attempted = true) =>
        new(
            Sent: false,
            Error: error,
            StatusCode: statusCode,
            RetryAfterSeconds: retryAfterSeconds,
            Attempted: attempted);
}

/// <summary>HTTP client abstraction for submitting bug reports to the relay worker.</summary>
public interface IBugReportRelayClient
{
    bool IsConfigured { get; }
    Task<BugReportRelayResult> SubmitAsync(BugReport report, CancellationToken cancellationToken = default);
}

/// <summary>
/// Single-attempt HTTP client for <c>POST /v1/reports</c>. Never auto-retries, enforces a bounded
/// timeout (clamped 5–60s) and body size cap (60 KiB), and stays local-only when
/// <see cref="BugReportOptions.RelayUrl"/> is disabled or unset.
/// </summary>
public sealed partial class BugReportRelayClient : IBugReportRelayClient
{
    public const int MaxResponseBytes = 64 * 1024;
    static readonly HttpClient SharedHttpClient = CreateDefaultClient();

    [GeneratedRegex(
        @"\Ahttps://github\.com/[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+/issues/[1-9][0-9]{0,9}\z",
        RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: 250)]
    private static partial Regex GitHubIssueUrlRegex();

    readonly BugReportOptions _options;
    readonly HttpClient _http;
    readonly string? _endpoint;
    readonly TimeSpan _timeout;
    readonly int _maxBodyBytes;

    public bool IsConfigured => _endpoint is not null;

    /// <summary>Validates that <paramref name="url"/> is an HTTPS GitHub issue URL.</summary>
    public static bool IsValidGitHubIssueUrl(string? url) =>
        !string.IsNullOrEmpty(url) && url.Length <= 512 && GitHubIssueUrlRegex().IsMatch(url);

    public BugReportRelayClient(BugReportOptions options, HttpClient? httpClient = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        _http = httpClient ?? SharedHttpClient;
        _endpoint = BugReportOptions.NormalizeRelayUrl(options.RelayUrl);
        _timeout = BugReportOptions.ClampRelayTimeout(options.RelayTimeout);
        _maxBodyBytes = options.MaxBodyBytes > 0 ? options.MaxBodyBytes : BugReportOptions.DefaultMaxBodyBytes;
    }

    public async Task<BugReportRelayResult> SubmitAsync(
        BugReport report,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (_endpoint is null)
            return BugReportRelayResult.RelayDisabled();

        byte[]? bodyBytes = BuildBoundedWirePayload(report, _options, _maxBodyBytes);
        if (bodyBytes is null)
        {
            return BugReportRelayResult.Failure(
                $"Payload exceeds relay limit ({_maxBodyBytes} bytes) even after trimming diagnostics.",
                statusCode: 413,
                attempted: false);
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(_timeout);

        using var request = new HttpRequestMessage(HttpMethod.Post, _endpoint);
        request.Content = new ByteArrayContent(bodyBytes);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };

        HttpResponseMessage response;
        try
        {
            // Single attempt only; no auto-retry per bug-reporter design.
            response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            double secs = _timeout.TotalSeconds;
            string msg = string.Create(CultureInfo.InvariantCulture, $"Relay timed out after {secs:0.#}s.");
            return BugReportRelayResult.Failure(msg);
        }
        catch (HttpRequestException ex)
        {
            string safe = BugReportRedactor.SanitizeSingleLine(ex.Message);
            return BugReportRelayResult.Failure(
                safe.Length > 0 ? $"Relay request failed: {safe}" : "Relay request failed.");
        }

        using (response)
        {
            int statusCode = (int)response.StatusCode;
            string? responseText;
            try
            {
                responseText = await ReadBoundedBodyAsync(response.Content, MaxResponseBytes, timeoutCts.Token)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return BugReportRelayResult.Failure("Relay response timed out.", statusCode);
            }
            catch (Exception ex) when (ex is IOException or HttpRequestException)
            {
                string safe = BugReportRedactor.SanitizeSingleLine(ex.Message);
                return BugReportRelayResult.Failure(
                    safe.Length > 0 ? $"Relay response read failed: {safe}" : "Relay response read failed.",
                    statusCode);
            }

            if (responseText is null)
                return BugReportRelayResult.Failure(
                    $"Relay response exceeded {MaxResponseBytes} bytes.", statusCode);

            BugReportRelayResponse? parsed = TryParseResponse(responseText);
            if (response.IsSuccessStatusCode)
            {
                string issueUrl = parsed?.IssueUrl?.Trim() ?? "";
                if (!IsValidGitHubIssueUrl(issueUrl))
                    return BugReportRelayResult.Failure(
                        $"Relay returned HTTP {statusCode} with an invalid issueUrl.", statusCode);
                return BugReportRelayResult.Success(parsed?.IssueNumber, issueUrl, statusCode);
            }

            string rawReason = !string.IsNullOrWhiteSpace(parsed?.Error)
                ? parsed.Error
                : $"HTTP {statusCode} ({response.ReasonPhrase ?? "error"})";
            string reason = BugReportRedactor.SanitizeSingleLine(rawReason);
            if (reason.Length == 0) reason = $"HTTP {statusCode} error";

            if (statusCode == 429 && parsed?.RetryAfterSeconds is > 0 and int retryAfter)
                return BugReportRelayResult.Failure(
                    $"{reason} (retry after {retryAfter}s)", statusCode, retryAfter);

            return BugReportRelayResult.Failure(reason, statusCode, parsed?.RetryAfterSeconds);
        }
    }

    /// <summary>
    /// Redacts and serializes <paramref name="report"/> to UTF-8 wire JSON, progressively trimming
    /// lower-priority diagnostics so the final wire body fits within <paramref name="maxBodyBytes"/>.
    /// </summary>
    public static byte[]? BuildBoundedWirePayload(BugReport report, BugReportOptions options, int maxBodyBytes)
    {
        var current = BugReportRedactor.RedactReport(report, options);
        byte[] bytes = SerializeWire(current);
        if (bytes.Length <= maxBodyBytes) return bytes;

        // 1. Drop extraLogs first.
        if (current.Diagnostics is { ExtraLogs.Length: > 0 } diag1)
        {
            current = current with { Diagnostics = diag1 with { ExtraLogs = "" } };
            bytes = SerializeWire(current);
            if (bytes.Length <= maxBodyBytes) return bytes;
        }

        // 2. Trim or drop serverTrace.
        if (current.Diagnostics is { ServerTrace.Length: > 0 } diag2)
        {
            (current, bytes) = TrimFieldToFit(
                current, bytes, maxBodyBytes,
                diag2.ServerTrace, keepTail: true,
                static (r, v) => r with { Diagnostics = r.Diagnostics! with { ServerTrace = v } });
            if (bytes.Length <= maxBodyBytes) return bytes;
        }

        // 3. Trim or drop packetHistory.
        if (current.Diagnostics is { PacketHistory.Length: > 0 } diag3)
        {
            (current, bytes) = TrimFieldToFit(
                current, bytes, maxBodyBytes,
                diag3.PacketHistory, keepTail: true,
                static (r, v) => r with { Diagnostics = r.Diagnostics! with { PacketHistory = v } });
            if (bytes.Length <= maxBodyBytes) return bytes;
        }

        // 4. Drop pobCode (zlib+base64 cannot be partially truncated).
        if (current.PobCode is not null)
        {
            current = current with { PobCode = null };
            bytes = SerializeWire(current);
            if (bytes.Length <= maxBodyBytes) return bytes;
        }

        // 5. Trim or drop description as last resort.
        if (current.Description.Length > 0)
        {
            (current, bytes) = TrimFieldToFit(
                current, bytes, maxBodyBytes,
                current.Description, keepTail: false,
                static (r, v) => r with { Description = v });
            if (bytes.Length <= maxBodyBytes) return bytes;
        }

        return bytes.Length <= maxBodyBytes ? bytes : null;
    }

    static (BugReport Report, byte[] Bytes) TrimFieldToFit(
        BugReport report,
        byte[] currentBytes,
        int maxBodyBytes,
        string fieldValue,
        bool keepTail,
        Func<BugReport, string, BugReport> apply)
    {
        int excess = currentBytes.Length - maxBodyBytes;
        int targetLen = fieldValue.Length - excess - 64;
        if (targetLen > 16)
        {
            string trimmed = keepTail
                ? BugReportRedactor.TruncateTail(fieldValue, targetLen)
                : BugReportRedactor.TruncateHead(fieldValue, targetLen);
            var candidate = apply(report, trimmed);
            byte[] candidateBytes = SerializeWire(candidate);
            if (candidateBytes.Length <= maxBodyBytes)
                return (candidate, candidateBytes);
        }

        var cleared = apply(report, "");
        return (cleared, SerializeWire(cleared));
    }

    static byte[] SerializeWire(BugReport report) =>
        JsonSerializer.SerializeToUtf8Bytes(BugReportRelayPayload.FromReport(report), BugReportJson.WireOptions);

    static BugReportRelayResponse? TryParseResponse(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        try
        {
            return JsonSerializer.Deserialize<BugReportRelayResponse>(text, BugReportJson.WireOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    static async Task<string?> ReadBoundedBodyAsync(HttpContent content, int maxBytes, CancellationToken ct)
    {
        if (content.Headers.ContentLength is long contentLength && contentLength > maxBytes)
            return null;

        using var stream = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        byte[] chunk = new byte[Math.Min(8192, maxBytes)];
        int total = 0;
        while (true)
        {
            int read = await stream.ReadAsync(chunk.AsMemory(0, Math.Min(chunk.Length, maxBytes - total + 1)), ct)
                .ConfigureAwait(false);
            if (read == 0) break;
            total += read;
            if (total > maxBytes) return null;
            buffer.Write(chunk, 0, read);
        }
        return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    static HttpClient CreateDefaultClient()
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            AutomaticDecompression = System.Net.DecompressionMethods.None,
        };
        return new HttpClient(handler)
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
    }
}
