using System.Collections.Concurrent;
using System.Globalization;
using System.Net.Sockets;
using GameServer.Core.Diagnostics;

/// <summary>
/// Orchestrates in-game <c>/bug</c> capture, local atomic draft storage, per-player rate limiting,
/// and off-frame async relay submission.
/// </summary>
public sealed class BugReportService
{
    public const int MaxConcurrentUploads = 4;
    public const int MinSummaryLength = 3;
    const int CooldownPruneThreshold = 256;
    const int CooldownHardCap = 1024;

    static readonly Lazy<BugReportService> DefaultInstance = new(() => new BugReportService(
        BugReportOptions.FromEnvironment()));

    /// <summary>Default environment-configured bug report service used by <c>/bug</c> commands.</summary>
    public static BugReportService Default => DefaultInstance.Value;

    readonly BugReportOptions _options;
    readonly IBugReportStore _store;
    readonly IBugReportRelayClient _relay;
    readonly ICharacterPobExporter _pobExporter;
    readonly TimeProvider _time;

    readonly Lock _cooldownLock = new();
    readonly Dictionary<string, long> _lastCaptureTick = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, long> _lastSubmitTick = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, long> _lastListTick = new(StringComparer.OrdinalIgnoreCase);

    readonly ConcurrentDictionary<string, byte> _inFlightIds = new(StringComparer.Ordinal);
    readonly SemaphoreSlim _uploadSlots = new(MaxConcurrentUploads, MaxConcurrentUploads);

    public BugReportOptions Options => _options;
    public IBugReportStore Store => _store;
    public IBugReportRelayClient Relay => _relay;

    internal int CaptureCooldownCount { get { lock (_cooldownLock) return _lastCaptureTick.Count; } }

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
            await reply("Usage: /bug <message> | /bug confirm [code] | /bug list");
            return;
        }

        if (trimmed.Equals("list", StringComparison.OrdinalIgnoreCase))
        {
            await HandleListAsync(player, reply);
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
    internal BugReport CaptureDraft(Player player, string message, string category = BugReportCategory.Gameplay)
    {
        var redacted = BuildRedactedDraft(player, message, category);
        _store.Save(redacted);
        return redacted;
    }

    /// <summary>
    /// Mod-facing capture API: validates input, enforces capture cooldown, saves a redacted local draft,
    /// and optionally submits it off-frame when <see cref="BugReportRequest.SubmitNow"/> is true.
    /// </summary>
    public async Task<BugReportOutcome> CaptureAsync(
        Player player,
        BugReportRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(player);
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        string summary = request.Summary?.Trim() ?? "";
        if (summary.Length < MinSummaryLength)
        {
            return new BugReportOutcome(
                false,
                Error: $"Bug report summary must be at least {MinSummaryLength} characters.");
        }

        if (!TryConsumeCooldown(_lastCaptureTick, player, out double waitSeconds))
        {
            return new BugReportOutcome(false, Error: string.Create(CultureInfo.InvariantCulture,
                $"Please wait {waitSeconds:0.#}s before capturing another bug report."));
        }

        string category = BugReportCategory.Normalize(request.Category);
        BugReport draft;
        try
        {
            draft = BuildRedactedDraft(player, summary, category, request.Description);
            await RunOffFrame(() => _store.Save(draft), cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[bug-report] mod capture failed: {ServerLog.Describe(ex)}");
            return new BugReportOutcome(false, Error: "Failed to save bug report locally; see server log.");
        }

        string shortId = BugReportIds.ShortCode(draft.Id);
        if (!request.SubmitNow)
            return new BugReportOutcome(true, ReportId: draft.Id, ShortId: shortId);

        if (!_relay.IsConfigured)
        {
            return new BugReportOutcome(
                true,
                ReportId: draft.Id,
                ShortId: shortId,
                Error: "Saved locally (auto-upload disabled).");
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (!TryConsumeCooldown(_lastSubmitTick, player, out double submitWait))
        {
            return new BugReportOutcome(
                false,
                ReportId: draft.Id,
                ShortId: shortId,
                Error: string.Create(CultureInfo.InvariantCulture,
                    $"Please wait {submitWait:0.#}s before submitting another bug report."));
        }

        return await SubmitLockedOffFrameAsync(draft, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Mod-facing submit API: resolves an owned report by full ID or case-insensitive 4-char short code
    /// (or latest draft when blank), enforces cooldown and concurrency limits, and submits off-frame.
    /// </summary>
    public async Task<BugReportOutcome> SubmitAsync(
        Player player,
        string reportIdOrShortId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(player);
        cancellationToken.ThrowIfCancellationRequested();

        string requested = reportIdOrShortId?.Trim() ?? "";
        if (requested.Length > 0
            && !BugReportStore.IsValidId(requested)
            && !BugReportIds.IsValidShortCode(requested))
        {
            string safeId = BugReportRedactor.SanitizeSingleLine(requested, 64);
            return new BugReportOutcome(false, Error: $"Invalid bug report id '{safeId}'.");
        }

        if (!_relay.IsConfigured)
            return new BugReportOutcome(false, Error: "Bug relay is disabled.");

        string ownerKey = PlayerKey(player);
        BugReport? target = requested.Length == 0
            ? await RunOffFrame(() => FindLatestAccessibleDraft(ownerKey), cancellationToken).ConfigureAwait(false)
            : await RunOffFrame(() => ResolveAccessibleReport(requested, ownerKey), cancellationToken)
                .ConfigureAwait(false);

        if (target is null)
        {
            string err = requested.Length == 0
                ? "No draft bug report found."
                : $"Bug report '{requested}' not found.";
            return new BugReportOutcome(false, Error: err);
        }

        string shortId = BugReportIds.ShortCode(target.Id);
        if (string.Equals(target.Status, BugReportStatus.Reported, StringComparison.OrdinalIgnoreCase))
        {
            string? existingUrl = BugReportRelayClient.IsValidGitHubIssueUrl(target.Submission?.IssueUrl)
                ? target.Submission!.IssueUrl
                : null;
            return new BugReportOutcome(
                false,
                ReportId: target.Id,
                ShortId: shortId,
                IssueUrl: existingUrl,
                Error: $"Report {shortId} was already reported.");
        }

        if (_inFlightIds.ContainsKey(target.Id))
        {
            return new BugReportOutcome(
                false,
                ReportId: target.Id,
                ShortId: shortId,
                Error: $"Report {shortId} is already being submitted.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (!TryConsumeCooldown(_lastSubmitTick, player, out double waitSeconds))
        {
            return new BugReportOutcome(
                false,
                ReportId: target.Id,
                ShortId: shortId,
                Error: string.Create(CultureInfo.InvariantCulture,
                    $"Please wait {waitSeconds:0.#}s before submitting another bug report."));
        }

        return await SubmitLockedOffFrameAsync(target, cancellationToken).ConfigureAwait(false);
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
        if (string.Equals(report.Status, BugReportStatus.Reported, StringComparison.OrdinalIgnoreCase))
            return (report, BugReportRelayResult.Failure("Bug report was already reported.", attempted: false));

        if (!_relay.IsConfigured)
            return (report, BugReportRelayResult.RelayDisabled());

        DateTimeOffset attempted = _time.GetUtcNow();
        var result = await _relay.SubmitAsync(report, cancellationToken).ConfigureAwait(false);
        if (result.Disabled || !result.Attempted)
            return (report, result);

        BugReport updated;
        if (result.Sent && BugReportRelayClient.IsValidGitHubIssueUrl(result.IssueUrl))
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
            string safeError = BugReportRedactor.SanitizeSingleLine(result.Error);
            if (safeError.Length == 0) safeError = "Unknown relay error.";
            updated = report with
            {
                Status = BugReportStatus.Failed,
                Submission = new BugReportSubmission(
                    AttemptedUtc: BugReport.FormatUtc(attempted),
                    IssueNumber: null,
                    IssueUrl: null,
                    LastError: safeError),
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
    internal string FormatRecentList(int limit = 10) =>
        FormatReportLines(_store.ListRecent(limit));

    /// <summary>Returns true when <paramref name="player"/> can still receive an async chat reply.</summary>
    public static bool IsPlayerStillHere(Player player) =>
        !player.Closed && !player.LeavingArea && player.HasClient && !Program.OutputEnded(player);

    BugReport BuildRedactedDraft(
        Player player,
        string message,
        string category = BugReportCategory.Gameplay,
        string? explicitDescription = null)
    {
        ArgumentNullException.ThrowIfNull(player);
        DateTimeOffset now = _time.GetUtcNow();
        string id = BugReportStore.GenerateId(now);

        string trimmed = message.Trim();
        string description = !string.IsNullOrWhiteSpace(explicitDescription)
            ? explicitDescription.Trim()
            : (trimmed.Length > _options.MaxSummaryLength ? trimmed : "");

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
            Summary = trimmed,
            Description = description,
            Environment = BugReportDiagnostics.CaptureEnvironment(),
            Area = BugReportDiagnostics.CaptureArea(player),
            PobCode = pobCode,
            Diagnostics = BugReportDiagnostics.CaptureDiagnostics(player, _options),
            Submission = new BugReportSubmission(),
            OwnerKey = PlayerKey(player),
        };

        return BugReportRedactor.RedactReport(report, _options);
    }

    async Task HandleListAsync(Player player, Func<string, Task> reply)
    {
        if (!TryConsumeCooldown(_lastListTick, player, out double waitSeconds))
        {
            await reply(string.Create(CultureInfo.InvariantCulture,
                $"Please wait {waitSeconds:0.#}s before listing bug reports again."));
            return;
        }

        string ownerKey = PlayerKey(player);
        var recent = await RunOffFrame(() => _store.ListRecent(_options.RetentionLimit)).ConfigureAwait(false);
        var visible = new List<BugReport>(Math.Min(10, recent.Count));
        foreach (var r in recent)
        {
            if (!CanAccessReport(r, ownerKey)) continue;
            visible.Add(r);
            if (visible.Count >= 10) break;
        }

        await reply(FormatReportLines(visible));
    }

    async Task HandleCaptureAsync(Player player, string message, Func<string, Task> reply)
    {
        if (message.Length < MinSummaryLength)
        {
            await reply("Please provide a short bug description (at least 3 characters).");
            return;
        }

        if (!TryConsumeCooldown(_lastCaptureTick, player, out double waitSeconds))
        {
            await reply(string.Create(CultureInfo.InvariantCulture,
                $"Please wait {waitSeconds:0.#}s before capturing another bug report."));
            return;
        }

        BugReport draft;
        try
        {
            draft = BuildRedactedDraft(player, message);
            await RunOffFrame(() => _store.Save(draft)).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[bug-report] capture failed: {ServerLog.Describe(ex)}");
            await reply("Failed to save bug report locally; see server log.");
            return;
        }

        string shortId = BugReportIds.ShortCode(draft.Id);
        string areaLabel = draft.Area is { } area ? $"{area.WorldAreaId} ({area.X},{area.Y})" : "unknown area";
        int pobChars = draft.PobCode?.Length ?? 0;
        int pktChars = draft.Diagnostics?.PacketHistory.Length ?? 0;
        string captureLine = $"Captured {shortId} ({areaLabel}, PoB {pobChars} chars, packets {pktChars} chars).";

        if (_options.RequireConfirm)
        {
            await reply(
                $"{captureLine} Type /bug confirm (latest) or /bug confirm {shortId} " +
                "to submit (or review in Waypoint).");
            return;
        }

        if (!_relay.IsConfigured)
        {
            await reply($"{captureLine} Relay disabled; saved locally as {shortId} ({draft.Id}).");
            return;
        }

        if (!TryAcquireUploadSlot(draft.Id, out string? rejectMessage))
        {
            await reply($"{captureLine} {rejectMessage}");
            return;
        }

        bool handedOff = false;
        try
        {
            await reply($"{captureLine} Submitting...");
            QueueSubmitOffFrame(player, draft, reply);
            handedOff = true;
        }
        finally
        {
            if (!handedOff) ReleaseUploadSlot(draft.Id);
        }
    }

    async Task HandleConfirmAsync(Player player, string requestedId, Func<string, Task> reply)
    {
        if (requestedId.Length > 0
            && !BugReportStore.IsValidId(requestedId)
            && !BugReportIds.IsValidShortCode(requestedId))
        {
            string safeId = BugReportRedactor.SanitizeSingleLine(requestedId, 64);
            await reply($"Invalid bug report id '{safeId}'.");
            return;
        }

        if (!_relay.IsConfigured)
        {
            string idNote = requestedId.Length > 0 ? $"Report {requestedId} remains" : "Drafts remain";
            await reply($"Bug relay is disabled. {idNote} saved locally on the server.");
            return;
        }

        string ownerKey = PlayerKey(player);
        BugReport? target;
        if (requestedId.Length == 0)
        {
            target = await RunOffFrame(() => FindLatestAccessibleDraft(ownerKey)).ConfigureAwait(false);
            if (target is null)
            {
                await reply("No draft bug report found. Use /bug <message> first.");
                return;
            }
        }
        else
        {
            target = await RunOffFrame(() => ResolveAccessibleReport(requestedId, ownerKey)).ConfigureAwait(false);
            if (target is null)
            {
                await reply($"Bug report '{requestedId}' not found.");
                return;
            }
        }

        string shortId = BugReportIds.ShortCode(target.Id);
        if (string.Equals(target.Status, BugReportStatus.Reported, StringComparison.OrdinalIgnoreCase))
        {
            string url = BugReportRelayClient.IsValidGitHubIssueUrl(target.Submission?.IssueUrl)
                ? target.Submission!.IssueUrl!
                : "(no URL)";
            await reply($"Report {shortId} was already reported: {url}");
            return;
        }

        if (_inFlightIds.ContainsKey(target.Id))
        {
            await reply($"Report {shortId} is already being submitted.");
            return;
        }

        if (!TryConsumeCooldown(_lastSubmitTick, player, out double waitSeconds))
        {
            await reply(string.Create(CultureInfo.InvariantCulture,
                $"Please wait {waitSeconds:0.#}s before submitting another bug report."));
            return;
        }

        if (!TryAcquireUploadSlot(target.Id, out string? rejectMessage))
        {
            await reply(rejectMessage!);
            return;
        }

        bool handedOff = false;
        try
        {
            await reply($"Submitting bug report {shortId}...");
            QueueSubmitOffFrame(player, target, reply);
            handedOff = true;
        }
        finally
        {
            if (!handedOff) ReleaseUploadSlot(target.Id);
        }
    }

    BugReport? ResolveAccessibleReport(string idOrShortCode, string ownerKey)
    {
        if (BugReportStore.IsValidId(idOrShortCode))
        {
            var exact = _store.Load(idOrShortCode);
            return exact is not null && CanAccessReport(exact, ownerKey) ? exact : null;
        }

        if (!BugReportIds.IsValidShortCode(idOrShortCode))
            return null;

        var recent = _store.ListRecent(_options.RetentionLimit);
        BugReport? reportedFallback = null;
        foreach (var report in recent)
        {
            if (!CanAccessReport(report, ownerKey)) continue;
            if (!string.Equals(BugReportIds.ShortCode(report.Id), idOrShortCode, StringComparison.OrdinalIgnoreCase))
                continue;
            if (!string.Equals(report.Status, BugReportStatus.Reported, StringComparison.OrdinalIgnoreCase))
                return report;
            reportedFallback ??= report;
        }
        return reportedFallback;
    }

    async Task<BugReportOutcome> SubmitLockedOffFrameAsync(BugReport target, CancellationToken cancellationToken)
    {
        string shortId = BugReportIds.ShortCode(target.Id);
        if (!TryAcquireUploadSlot(target.Id, out string? rejectMessage))
            return new BugReportOutcome(false, ReportId: target.Id, ShortId: shortId, Error: rejectMessage);

        try
        {
            return await RunOffFrameAsync(async () =>
            {
                BugReport latest = _store.Load(target.Id) ?? target;
                if (string.Equals(latest.Status, BugReportStatus.Reported, StringComparison.OrdinalIgnoreCase))
                {
                    string? existingUrl = BugReportRelayClient.IsValidGitHubIssueUrl(latest.Submission?.IssueUrl)
                        ? latest.Submission!.IssueUrl
                        : null;
                    return new BugReportOutcome(
                        false,
                        ReportId: latest.Id,
                        ShortId: shortId,
                        IssueUrl: existingUrl,
                        Error: $"Report {shortId} was already reported.");
                }

                var (updated, result) = await SubmitReportAsync(latest, cancellationToken).ConfigureAwait(false);
                if (result.Sent && BugReportRelayClient.IsValidGitHubIssueUrl(result.IssueUrl))
                {
                    return new BugReportOutcome(
                        true,
                        ReportId: updated.Id,
                        ShortId: shortId,
                        IssueUrl: result.IssueUrl);
                }

                string safeError = BugReportRedactor.SanitizeSingleLine(result.Error, 200);
                if (safeError.Length == 0) safeError = "Relay submission failed.";
                return new BugReportOutcome(false, ReportId: updated.Id, ShortId: shortId, Error: safeError);
            }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            ReleaseUploadSlot(target.Id);
        }
    }

    BugReport? FindLatestAccessibleDraft(string ownerKey)
    {
        var recent = _store.ListRecent(_options.RetentionLimit);
        foreach (var report in recent)
        {
            if (string.Equals(report.Status, BugReportStatus.Draft, StringComparison.OrdinalIgnoreCase)
                && CanAccessReport(report, ownerKey))
                return report;
        }
        return null;
    }

    bool TryAcquireUploadSlot(string reportId, out string? rejectMessage)
    {
        if (!_inFlightIds.TryAdd(reportId, 0))
        {
            rejectMessage = $"Report {BugReportIds.ShortCode(reportId)} is already being submitted.";
            return false;
        }

        if (!_uploadSlots.Wait(0))
        {
            _inFlightIds.TryRemove(reportId, out _);
            rejectMessage = "Too many bug reports are currently uploading. Please try again shortly.";
            return false;
        }

        rejectMessage = null;
        return true;
    }

    void ReleaseUploadSlot(string reportId)
    {
        _inFlightIds.TryRemove(reportId, out _);
        _uploadSlots.Release();
    }

    void QueueSubmitOffFrame(Player player, BugReport report, Func<string, Task> reply)
    {
        // Never block the area frame thread or flow AsyncLocal frame/wire state into off-frame work.
        bool suppress = !ExecutionContext.IsFlowSuppressed();
        AsyncFlowControl flow = suppress ? ExecutionContext.SuppressFlow() : default;
        try
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    BugReport latest = _store.Load(report.Id) ?? report;
                    if (string.Equals(latest.Status, BugReportStatus.Reported, StringComparison.OrdinalIgnoreCase))
                    {
                        if (!IsPlayerStillHere(player)) return;
                        string url = BugReportRelayClient.IsValidGitHubIssueUrl(latest.Submission?.IssueUrl)
                            ? latest.Submission!.IssueUrl!
                            : "(no URL)";
                        await reply($"Report {BugReportIds.ShortCode(latest.Id)} was already reported: {url}")
                            .ConfigureAwait(false);
                        return;
                    }

                    var (updated, result) = await SubmitReportAsync(latest).ConfigureAwait(false);
                    if (!IsPlayerStillHere(player)) return;

                    string safeError = BugReportRedactor.SanitizeSingleLine(result.Error, 200);
                    if (safeError.Length == 0) safeError = "relay error";
                    string message = result.Sent && BugReportRelayClient.IsValidGitHubIssueUrl(result.IssueUrl)
                        ? $"Reported: {result.IssueUrl}"
                        : $"Failed: {safeError} (saved locally as {BugReportIds.ShortCode(updated.Id)})";

                    await reply(message).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException
                    || (ex is OperationCanceledException or InvalidOperationException && Program.OutputEnded(player)))
                {
                    // Player disconnected while the async reply was in flight.
                }
                catch (Exception ex)
                {
                    Console.WriteLine(
                        $"[bug-report] async submit failed for {report.Id}: {ServerLog.Describe(ex)}");
                }
                finally
                {
                    ReleaseUploadSlot(report.Id);
                }
            });
        }
        finally
        {
            if (suppress) flow.Undo();
        }
    }

    static Task<T> RunOffFrame<T>(Func<T> work, CancellationToken cancellationToken = default)
    {
        bool suppress = !ExecutionContext.IsFlowSuppressed();
        AsyncFlowControl flow = suppress ? ExecutionContext.SuppressFlow() : default;
        try
        {
            return Task.Run(work, cancellationToken);
        }
        finally
        {
            if (suppress) flow.Undo();
        }
    }

    static Task<T> RunOffFrameAsync<T>(Func<Task<T>> work, CancellationToken cancellationToken = default)
    {
        bool suppress = !ExecutionContext.IsFlowSuppressed();
        AsyncFlowControl flow = suppress ? ExecutionContext.SuppressFlow() : default;
        try
        {
            return Task.Run(work, cancellationToken);
        }
        finally
        {
            if (suppress) flow.Undo();
        }
    }

    bool TryConsumeCooldown(Dictionary<string, long> map, Player player, out double waitSeconds)
    {
        waitSeconds = 0;
        if (_options.PlayerCooldown <= TimeSpan.Zero) return true;

        string key = PlayerKey(player);
        long now = _time.GetTimestamp();

        lock (_cooldownLock)
        {
            if (map.TryGetValue(key, out long prev))
            {
                var elapsed = _time.GetElapsedTime(prev, now);
                if (elapsed < _options.PlayerCooldown)
                {
                    waitSeconds = (_options.PlayerCooldown - elapsed).TotalSeconds;
                    return false;
                }
            }

            if (map.Count >= CooldownPruneThreshold)
                PruneCooldownMapLocked(map, now);

            map[key] = now;
            return true;
        }
    }

    void PruneCooldownMapLocked(Dictionary<string, long> map, long now)
    {
        var expired = new List<string>();
        foreach (var kv in map)
            if (_time.GetElapsedTime(kv.Value, now) >= _options.PlayerCooldown)
                expired.Add(kv.Key);
        foreach (string k in expired) map.Remove(k);

        if (map.Count >= CooldownHardCap)
        {
            // Evict oldest entries to maintain hard cap under sustained unique-key churn.
            var oldest = map.OrderBy(kv => kv.Value)
                .Take(map.Count - CooldownHardCap + 1)
                .Select(kv => kv.Key)
                .ToList();
            foreach (string k in oldest) map.Remove(k);
        }
    }

    internal static bool CanAccessReport(BugReport report, string ownerKey) =>
        !string.IsNullOrEmpty(report.OwnerKey)
        && string.Equals(report.OwnerKey, ownerKey, StringComparison.Ordinal);

    internal static string PlayerKey(Player player)
    {
        if (!string.IsNullOrWhiteSpace(player.Character.Account))
            return "acct:" + player.Character.Account.Trim().ToLowerInvariant();
        if (player.Character.Id is { } charId && charId != Guid.Empty)
            return "char:" + charId.ToString("N");
        if (!string.IsNullOrWhiteSpace(player.Character.Name))
            return "name:" + player.Character.Name.Trim().ToLowerInvariant();
        if (!string.IsNullOrWhiteSpace(player.Connection.Remote))
            return "ip:" + StripPort(player.Connection.Remote).ToLowerInvariant();
        return "anonymous";
    }

    static string StripPort(string remote)
    {
        string trimmed = remote.Trim();
        if (trimmed.StartsWith('['))
        {
            int close = trimmed.IndexOf(']');
            return close > 0 ? trimmed[..(close + 1)] : trimmed;
        }
        int colon = trimmed.LastIndexOf(':');
        return colon > 0 ? trimmed[..colon] : trimmed;
    }

    static string FormatReportLines(IReadOnlyList<BugReport> reports)
    {
        if (reports.Count == 0) return "No local bug reports saved.";
        return string.Join('\n', reports.Select(r =>
            $"{BugReportIds.ShortCode(r.Id)} [{r.Status}] {TruncateLine(r.Summary, 80)}"));
    }

    static string TruncateLine(string text, int maxLength) =>
        BugReportRedactor.SanitizeSingleLine(text, maxLength);
}
