using System.Collections.Concurrent;
using System.Globalization;
using GameServer.Core.Diagnostics;

/// <summary>
/// Orchestrates in-game <c>/bug</c> capture, local atomic draft storage, per-player rate limiting,
/// and off-frame async relay submission.
/// </summary>
public sealed class BugReportService
{
    static readonly Lazy<BugReportService> DefaultInstance = new(() => new BugReportService(
        BugReportOptions.FromEnvironment()));

    /// <summary>Default environment-configured bug report service used by <c>/bug</c> commands.</summary>
    public static BugReportService Default => DefaultInstance.Value;

    readonly BugReportOptions _options;
    readonly IBugReportStore _store;
    readonly IBugReportRelayClient _relay;
    readonly ICharacterPobExporter _pobExporter;
    readonly TimeProvider _time;
    readonly ConcurrentDictionary<string, long> _lastActionTick = new(StringComparer.OrdinalIgnoreCase);

    public BugReportOptions Options => _options;
    public IBugReportStore Store => _store;
    public IBugReportRelayClient Relay => _relay;

    public BugReportService(
        BugReportOptions options,
        IBugReportStore? store = null,
        IBugReportRelayClient? relay = null,
        ICharacterPobExporter? pobExporter = null,
        TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        _store = store ?? new BugReportStore(options);
        _relay = relay ?? new BugReportRelayClient(options);
        _pobExporter = pobExporter ?? new CharacterPobExporter();
        _time = time ?? TimeProvider.System;
    }

    /// <summary>Handles <c>/bug &lt;message&gt;</c>, <c>/bug confirm [id]</c>, and <c>/bug list</c>.</summary>
    public async Task HandleCommandAsync(Player player, string rawArgument, Func<string, Task> reply)
    {
        ArgumentNullException.ThrowIfNull(player);
        ArgumentNullException.ThrowIfNull(reply);

        string trimmed = rawArgument?.Trim() ?? "";
        if (trimmed.Length == 0 || trimmed.Equals("help", StringComparison.OrdinalIgnoreCase))
        {
            await reply("Usage: /bug <message> | /bug confirm [id] | /bug list");
            return;
        }

        if (trimmed.Equals("list", StringComparison.OrdinalIgnoreCase))
        {
            await reply(FormatRecentList());
            return;
        }

        if (trimmed.Equals("confirm", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("confirm ", StringComparison.OrdinalIgnoreCase))
        {
            string requestedId = trimmed.Length > 7 ? trimmed[7..].Trim() : "";
            await HandleConfirmAsync(player, requestedId, reply);
            return;
        }

        await HandleCaptureAsync(player, trimmed, reply);
    }

    /// <summary>Captures a redacted local Draft report for <paramref name="player"/> and saves atomically.</summary>
    public BugReport CaptureDraft(Player player, string message, string category = BugReportCategory.Gameplay)
    {
        ArgumentNullException.ThrowIfNull(player);
        DateTimeOffset now = _time.GetUtcNow();
        string id = BugReportStore.GenerateId(now);

        string trimmed = message.Trim();
        string summary = trimmed.Length <= _options.MaxSummaryLength
            ? trimmed
            : trimmed[.._options.MaxSummaryLength];
        string description = trimmed.Length > _options.MaxSummaryLength ? trimmed : "";

        string? pobCode = null;
        try
        {
            pobCode = _pobExporter.Export(player, _options.MaxPobLength);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[bug-report] PoB export failed for {id}: {ServerLog.Describe(ex)}");
        }

        var report = new BugReport
        {
            SchemaVersion = BugReport.CurrentSchemaVersion,
            Id = id,
            CreatedUtc = BugReport.FormatUtc(now),
            Status = BugReportStatus.Draft,
            Source = BugReportSource.InGame,
            Category = category,
            Summary = summary,
            Description = description,
            Environment = BugReportDiagnostics.CaptureEnvironment(),
            Area = BugReportDiagnostics.CaptureArea(player),
            PobCode = pobCode,
            Diagnostics = BugReportDiagnostics.CaptureDiagnostics(player, _options),
            Submission = new BugReportSubmission(),
        };

        var redacted = BugReportRedactor.RedactReport(report, _options);
        _store.Save(redacted);
        return redacted;
    }

    /// <summary>
    /// Submits an existing local report to the relay (single attempt), updates its local JSON status
    /// to <c>Reported</c> or <c>Failed</c>, and returns both the updated report and relay result.
    /// </summary>
    public async Task<(BugReport Updated, BugReportRelayResult Result)> SubmitReportAsync(
        BugReport report,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (!_relay.IsConfigured)
            return (report, BugReportRelayResult.RelayDisabled());

        DateTimeOffset attempted = _time.GetUtcNow();
        var result = await _relay.SubmitAsync(report, cancellationToken).ConfigureAwait(false);

        BugReport updated;
        if (result.Sent && !string.IsNullOrWhiteSpace(result.IssueUrl))
        {
            updated = report with
            {
                Status = BugReportStatus.Reported,
                Submission = new BugReportSubmission(
                    AttemptedUtc: BugReport.FormatUtc(attempted),
                    IssueNumber: result.IssueNumber,
                    IssueUrl: result.IssueUrl,
                    LastError: null),
            };
        }
        else
        {
            updated = report with
            {
                Status = BugReportStatus.Failed,
                Submission = new BugReportSubmission(
                    AttemptedUtc: BugReport.FormatUtc(attempted),
                    IssueNumber: null,
                    IssueUrl: null,
                    LastError: result.Error ?? "Unknown relay error."),
            };
        }

        try
        {
            _store.Save(updated);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // Keep the already-completed relay outcome even if local disk persistence fails.
            Console.WriteLine(
                $"[bug-report] failed to persist submission state for {updated.Id}: {ServerLog.Describe(ex)}");
        }
        return (updated, result);
    }

    /// <summary>Formats a short summary list of recent local bug reports.</summary>
    public string FormatRecentList(int limit = 10)
    {
        var recent = _store.ListRecent(limit);
        if (recent.Count == 0) return "No local bug reports saved.";
        return string.Join('\n', recent.Select(r =>
            $"{r.Id} [{r.Status}] {TruncateLine(r.Summary, 80)}"));
    }

    /// <summary>Returns true when <paramref name="player"/> can still receive an async chat reply.</summary>
    public static bool IsPlayerStillHere(Player player) =>
        !player.Closed && !player.LeavingArea && player.HasClient;

    async Task HandleCaptureAsync(Player player, string message, Func<string, Task> reply)
    {
        if (message.Length < 3)
        {
            await reply("Please provide a short bug description (at least 3 characters).");
            return;
        }

        if (!TryConsumeCooldown(player, out double waitSeconds))
        {
            await reply(string.Create(CultureInfo.InvariantCulture,
                $"Please wait {waitSeconds:0.#}s before capturing or submitting another bug report."));
            return;
        }

        BugReport draft;
        try
        {
            draft = CaptureDraft(player, message);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[bug-report] capture failed: {ServerLog.Describe(ex)}");
            await reply($"Failed to save bug report locally: {ex.Message}");
            return;
        }

        string areaLabel = draft.Area is { } area ? $"{area.WorldAreaId} ({area.X},{area.Y})" : "unknown area";
        int pobChars = draft.PobCode?.Length ?? 0;
        int pktChars = draft.Diagnostics?.PacketHistory.Length ?? 0;
        string captureLine = $"Captured {draft.Id} ({areaLabel}, PoB {pobChars} chars, packets {pktChars} chars).";

        if (_options.RequireConfirm)
        {
            await reply($"{captureLine} Type /bug confirm {draft.Id} to submit (or review in Waypoint).");
            return;
        }

        if (!_relay.IsConfigured)
        {
            await reply($"{captureLine} Relay disabled; saved locally at {_store.PathFor(draft.Id)}.");
            return;
        }

        await reply($"{captureLine} Submitting...");
        QueueSubmitOffFrame(player, draft, reply);
    }

    async Task HandleConfirmAsync(Player player, string requestedId, Func<string, Task> reply)
    {
        BugReport? target;
        if (requestedId.Length == 0)
        {
            target = _store.FindLatestDraft();
            if (target is null)
            {
                await reply("No draft bug report found. Use /bug <message> first.");
                return;
            }
        }
        else
        {
            if (!BugReportStore.IsValidId(requestedId))
            {
                await reply($"Invalid bug report id '{requestedId}'.");
                return;
            }
            target = _store.Load(requestedId);
            if (target is null)
            {
                await reply($"Bug report '{requestedId}' not found.");
                return;
            }
        }

        if (string.Equals(target.Status, BugReportStatus.Reported, StringComparison.OrdinalIgnoreCase))
        {
            string url = target.Submission?.IssueUrl ?? "(no URL)";
            await reply($"Report {target.Id} was already reported: {url}");
            return;
        }

        if (!TryConsumeCooldown(player, out double waitSeconds))
        {
            await reply(string.Create(CultureInfo.InvariantCulture,
                $"Please wait {waitSeconds:0.#}s before submitting another bug report."));
            return;
        }

        if (!_relay.IsConfigured)
        {
            await reply(
                $"Bug relay is disabled. " +
                $"Report {target.Id} is saved locally at {_store.PathFor(target.Id)}.");
            return;
        }

        await reply($"Submitting bug report {target.Id}...");
        QueueSubmitOffFrame(player, target, reply);
    }

    void QueueSubmitOffFrame(Player player, BugReport report, Func<string, Task> reply)
    {
        // Never block the area frame thread during HTTP upload.
        _ = Task.Run(async () =>
        {
            try
            {
                var (updated, result) = await SubmitReportAsync(report).ConfigureAwait(false);
                if (!IsPlayerStillHere(player)) return;

                string message = result.Sent && !string.IsNullOrWhiteSpace(result.IssueUrl)
                    ? $"Reported: {result.IssueUrl}"
                    : $"Failed: {result.Error ?? "relay error"} (saved locally as {updated.Id})";

                await reply(message).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
            {
                // Player disconnected while the async reply was in flight.
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[bug-report] async submit failed for {report.Id}: {ServerLog.Describe(ex)}");
            }
        });
    }

    bool TryConsumeCooldown(Player player, out double waitSeconds)
    {
        waitSeconds = 0;
        if (_options.PlayerCooldown <= TimeSpan.Zero) return true;

        string key = !string.IsNullOrWhiteSpace(player.Character.Name)
            ? player.Character.Name
            : !string.IsNullOrWhiteSpace(player.Connection.Remote)
                ? player.Connection.Remote
                : "anonymous";

        long now = _time.GetTimestamp();
        if (_lastActionTick.TryGetValue(key, out long prev))
        {
            var elapsed = _time.GetElapsedTime(prev, now);
            if (elapsed < _options.PlayerCooldown)
            {
                waitSeconds = (_options.PlayerCooldown - elapsed).TotalSeconds;
                return false;
            }
        }
        _lastActionTick[key] = now;
        return true;
    }

    static string TruncateLine(string text, int maxLength) =>
        text.Length <= maxLength ? text : text[..(maxLength - 3)] + "...";
}
