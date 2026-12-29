using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

/// <summary>Outcome of a single bug-report relay submission attempt.</summary>
public sealed record BugReportRelayResult(
    bool Sent,
    bool Disabled = false,
    int? IssueNumber = null,
    string? IssueUrl = null,
    string? Error = null,
    int? StatusCode = null,
    int? RetryAfterSeconds = null)
{
    public static BugReportRelayResult RelayDisabled() =>
        new(Sent: false, Disabled: true, Error: "Bug relay is disabled (LOCALEXILE_BUG_RELAY_URL disabled or invalid).");

    public static BugReportRelayResult Success(int? issueNumber, string issueUrl, int statusCode) =>
        new(Sent: true, IssueNumber: issueNumber, IssueUrl: issueUrl, StatusCode: statusCode);

    public static BugReportRelayResult Failure(string error, int? statusCode = null, int? retryAfterSeconds = null) =>
        new(Sent: false, Error: error, StatusCode: statusCode, RetryAfterSeconds: retryAfterSeconds);
}

/// <summary>HTTP client abstraction for submitting bug reports to the relay worker.</summary>
public interface IBugReportRelayClient
{
    bool IsConfigured { get; }
    Task<BugReportRelayResult> SubmitAsync(BugReport report, CancellationToken cancellationToken = default);
}

/// <summary>
/// Single-attempt HTTP client for <c>POST /v1/reports</c>. Never auto-retries, enforces a bounded
/// timeout (default 10s) and body size cap (60 KiB), and stays local-only when <see cref="BugReportOptions.RelayUrl"/>
/// is disabled or unset.
/// </summary>
public sealed class BugReportRelayClient : IBugReportRelayClient
{
    static readonly HttpClient SharedHttpClient = CreateDefaultClient();

    readonly BugReportOptions _options;
    readonly HttpClient _http;
    readonly string? _endpoint;

    public bool IsConfigured => _endpoint is not null;

    public BugReportRelayClient(BugReportOptions options, HttpClient? httpClient = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        _http = httpClient ?? SharedHttpClient;
        _endpoint = BugReportOptions.NormalizeRelayUrl(options.RelayUrl);
    }

    public async Task<BugReportRelayResult> SubmitAsync(
        BugReport report,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (_endpoint is null)
            return BugReportRelayResult.RelayDisabled();

        var redacted = BugReportRedactor.RedactReport(report, _options);
        var payload = BugReportRelayPayload.FromReport(redacted);
        byte[] bodyBytes = JsonSerializer.SerializeToUtf8Bytes(payload, BugReportJson.WireOptions);
        if (bodyBytes.Length > _options.MaxBodyBytes)
        {
            return BugReportRelayResult.Failure(
                $"Payload size ({bodyBytes.Length} bytes) exceeds relay limit ({_options.MaxBodyBytes} bytes).",
                statusCode: 413);
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(_options.RelayTimeout);

        using var request = new HttpRequestMessage(HttpMethod.Post, _endpoint);
        request.Content = new ByteArrayContent(bodyBytes);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };

        HttpResponseMessage response;
        try
        {
            // Single attempt only; no auto-retry per bug-reporter design.
            response = await _http.SendAsync(request, HttpCompletionOption.ResponseContentRead, timeoutCts.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            double secs = _options.RelayTimeout.TotalSeconds;
            string msg = string.Create(CultureInfo.InvariantCulture, $"Relay timed out after {secs:0.#}s.");
            return BugReportRelayResult.Failure(msg);
        }
        catch (HttpRequestException ex)
        {
            return BugReportRelayResult.Failure($"Relay request failed: {ex.Message}");
        }

        using (response)
        {
            int statusCode = (int)response.StatusCode;
            string responseText = "";
            try
            {
                responseText = await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return BugReportRelayResult.Failure("Relay response timed out.", statusCode);
            }

            BugReportRelayResponse? parsed = TryParseResponse(responseText);
            if (response.IsSuccessStatusCode)
            {
                string issueUrl = parsed?.IssueUrl?.Trim() ?? "";
                if (issueUrl.Length == 0)
                    return BugReportRelayResult.Failure(
                        $"Relay returned HTTP {statusCode} without an issueUrl.", statusCode);
                return BugReportRelayResult.Success(parsed?.IssueNumber, issueUrl, statusCode);
            }

            string reason = !string.IsNullOrWhiteSpace(parsed?.Error)
                ? parsed.Error.Trim()
                : $"HTTP {statusCode} ({response.ReasonPhrase ?? "error"})";

            if (statusCode == 429 && parsed?.RetryAfterSeconds is > 0 and int retryAfter)
                return BugReportRelayResult.Failure(
                    $"{reason} (retry after {retryAfter}s)", statusCode, retryAfter);

            return BugReportRelayResult.Failure(reason, statusCode, parsed?.RetryAfterSeconds);
        }
    }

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

    static HttpClient CreateDefaultClient()
    {
        var handler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            AutomaticDecompression = System.Net.DecompressionMethods.None,
        };
        return new HttpClient(handler)
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
    }
}
