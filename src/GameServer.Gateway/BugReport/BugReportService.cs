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
    public const int MaxRawSummaryLength = 2048;
    public const int MaxRawDescriptionLength = 16_384;
    const int MaxRawBoundaryBacktrack = 256;
    const int MaxShortCodeLookupsPerWindow = 4;
    const int CooldownPruneThreshold = 256;
    const int CooldownHardCap = 1024;

    readonly record struct ResolveReportResult(
        BugReport? Report,
        bool Ambiguous = false,
        string? Error = null);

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
    readonly Dictionary<string, (long WindowStart, int Count)> _shortCodeLookupWindows =
        new(StringComparer.OrdinalIgnoreCase);

    readonly ConcurrentDictionary<string, byte> _inFlightCaptures = new(StringComparer.OrdinalIgnoreCase);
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
        return _store.SaveNew(redacted);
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

        string boundedSummary = BoundRawInput(
            request.Summary?.Trim() ?? "", MaxRawSummaryLength, _options.MaxSummaryLength);
        string sanitizedSummary = BugReportRedactor.SanitizeSingleLine(
            boundedSummary, _options.MaxSummaryLength);
        if (sanitizedSummary.Length < MinSummaryLength)
        {
            return new BugReportOutcome(
                false,
                Error: $"Bug report summary must be at least {MinSummaryLength} characters.");
        }

        string playerKey = PlayerKey(player);
        if (!_inFlightCaptures.TryAdd(playerKey, 0))
        {
            return new BugReportOutcome(
                false,
                Error: "A bug report capture is already in progress.");
        }

        BugReport draft;
        try
        {
            if (IsOnCooldown(_lastCaptureTick, player, out double waitSeconds))
            {
                return new BugReportOutcome(false, Error: string.Create(CultureInfo.InvariantCulture,
                    $"Please wait {waitSeconds:0.#}s before capturing another bug report."));
            }

            string category = BugReportCategory.Normalize(request.Category);
            try
            {
                draft = BuildRedactedDraft(player, boundedSummary, category, request.Description);
                draft = await RunOffFrame(() => _store.SaveNew(draft), cancellationToken).ConfigureAwait(false);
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

            RecordCooldown(_lastCaptureTick, player);
        }
        finally
        {
            _inFlightCaptures.TryRemove(playerKey, out _);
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
        if (IsOnCooldown(_lastSubmitTick, player, out double submitWait))
        {
            return new BugReportOutcome(
                false,
                ReportId: draft.Id,
                ShortId: shortId,
                Error: string.Create(CultureInfo.InvariantCulture,
                    $"Please wait {submitWait:0.#}s before submitting another bug report."));
        }

        return await SubmitLockedOffFrameAsync(player, draft, cancellationToken).ConfigureAwait(false);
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

        if (IsOnCooldown(_lastSubmitTick, player, out double waitSeconds))
        {
            return new BugReportOutcome(
                false,
                Error: string.Create(CultureInfo.InvariantCulture,
                    $"Please wait {waitSeconds:0.#}s before submitting another bug report."));
        }

        if ((requested.Length == 0 || BugReportIds.IsValidShortCode(requested))
            && !TryConsumeShortCodeLookup(player, out double lookupWait))
        {
            return new BugReportOutcome(
                false,
                Error: string.Create(CultureInfo.InvariantCulture,
                    $"Please wait {lookupWait:0.#}s before looking up another bug report."));
        }

        string ownerKey = PlayerKey(player);
        ResolveReportResult resolved;
        try
        {
            resolved = requested.Length == 0
                ? new ResolveReportResult(
                    await RunOffFrame(() => FindLatestAccessibleDraft(ownerKey), cancellationToken)
                        .ConfigureAwait(false))
                : await RunOffFrame(() => ResolveAccessibleReport(requested, ownerKey), cancellationToken)
                    .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"[bug-report] store read failed: {ServerLog.Describe(ex)}");
            return new BugReportOutcome(false, Error: "Failed to read local bug reports; see server log.");
        }

        if (resolved.Ambiguous)
            return new BugReportOutcome(false, Error: resolved.Error);

        BugReport? target = resolved.Report;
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

        cancellationToken.ThrowIfCancellationRequested();
        return await SubmitLockedOffFrameAsync(player, target, cancellationToken).ConfigureAwait(false);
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

        string trimmed = BoundRawInput(message.Trim(), MaxRawSummaryLength, _options.MaxSummaryLength);
        string description = !string.IsNullOrWhiteSpace(explicitDescription)
            ? BoundRawInput(explicitDescription.Trim(), MaxRawDescriptionLength, _options.MaxDescriptionLength)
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
        IReadOnlyList<BugReport> recent;
        try
        {
            recent = await RunOffFrame(() => _store.ListRecent(_options.RetentionLimit)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"[bug-report] list failed: {ServerLog.Describe(ex)}");
            await reply("Failed to read local bug reports; see server log.");
            return;
        }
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
        string boundedMessage = BoundRawInput(message.Trim(), MaxRawSummaryLength, _options.MaxSummaryLength);
        if (BugReportRedactor.SanitizeSingleLine(boundedMessage, _options.MaxSummaryLength).Length < MinSummaryLength)
        {
            await reply("Please provide a short bug description (at least 3 characters).");
            return;
        }

        string playerKey = PlayerKey(player);
        if (!_inFlightCaptures.TryAdd(playerKey, 0))
        {
            await reply("A bug report capture is already in progress.");
            return;
        }

        BugReport? draft = null;
        string? rejectError = null;
        try
        {
            if (IsOnCooldown(_lastCaptureTick, player, out double waitSeconds))
            {
                rejectError = string.Create(CultureInfo.InvariantCulture,
                    $"Please wait {waitSeconds:0.#}s before capturing another bug report.");
            }
            else
            {
                try
                {
                    var built = BuildRedactedDraft(player, boundedMessage);
                    draft = await RunOffFrame(() => _store.SaveNew(built)).ConfigureAwait(false);
                    RecordCooldown(_lastCaptureTick, player);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[bug-report] capture failed: {ServerLog.Describe(ex)}");
                    rejectError = "Failed to save bug report locally; see server log.";
                }
            }
        }
        finally
        {
            _inFlightCaptures.TryRemove(playerKey, out _);
        }

        if (rejectError is not null || draft is null)
        {
            await reply(rejectError ?? "Failed to save bug report locally; see server log.");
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
            await reply(captureLine);
            QueueSubmitOffFrame(
                player,
                draft,
                reply,
                consumeSubmitCooldown: false,
                submittingMessage: $"Submitting bug report {shortId}...");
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

        if (IsOnCooldown(_lastSubmitTick, player, out double waitSeconds))
        {
            await reply(string.Create(CultureInfo.InvariantCulture,
                $"Please wait {waitSeconds:0.#}s before submitting another bug report."));
            return;
        }

        if ((requestedId.Length == 0 || BugReportIds.IsValidShortCode(requestedId))
            && !TryConsumeShortCodeLookup(player, out double lookupWait))
        {
            await reply(string.Create(CultureInfo.InvariantCulture,
                $"Please wait {lookupWait:0.#}s before looking up another bug report."));
            return;
        }

        string ownerKey = PlayerKey(player);
        ResolveReportResult resolved;
        try
        {
            resolved = requestedId.Length == 0
                ? new ResolveReportResult(
                    await RunOffFrame(() => FindLatestAccessibleDraft(ownerKey)).ConfigureAwait(false))
                : await RunOffFrame(() => ResolveAccessibleReport(requestedId, ownerKey)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"[bug-report] store read failed: {ServerLog.Describe(ex)}");
            await reply("Failed to read local bug reports; see server log.");
            return;
        }

        if (resolved.Ambiguous)
        {
            await reply(resolved.Error!);
            return;
        }

        BugReport? target = resolved.Report;
        if (target is null)
        {
            string msg = requestedId.Length == 0
                ? "No draft bug report found. Use /bug <message> first."
                : $"Bug report '{requestedId}' not found.";
            await reply(msg);
            return;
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

        if (!TryAcquireUploadSlot(target.Id, out string? rejectMessage))
        {
            await reply(rejectMessage!);
            return;
        }

        bool handedOff = false;
        try
        {
            QueueSubmitOffFrame(
                player,
                target,
                reply,
                consumeSubmitCooldown: true,
                submittingMessage: $"Submitting bug report {shortId}...");
            handedOff = true;
        }
        finally
        {
            if (!handedOff) ReleaseUploadSlot(target.Id);
        }
    }

    ResolveReportResult ResolveAccessibleReport(string idOrShortCode, string ownerKey)
    {
        if (BugReportStore.IsValidId(idOrShortCode))
        {
            var exact = _store.Load(idOrShortCode);
            return exact is not null && CanAccessReport(exact, ownerKey) ? new(exact) : default;
        }

        if (!BugReportIds.IsValidShortCode(idOrShortCode))
            return default;

        var matches = _store.FindByShortCode(idOrShortCode, _options.RetentionLimit);
        BugReport? singleDraft = null;
        int draftCount = 0;
        BugReport? reportedFallback = null;
        foreach (var report in matches)
        {
            if (!CanAccessReport(report, ownerKey)) continue;
            if (!string.Equals(BugReportIds.ShortCode(report.Id), idOrShortCode, StringComparison.OrdinalIgnoreCase))
                continue;
            if (!string.Equals(report.Status, BugReportStatus.Reported, StringComparison.OrdinalIgnoreCase))
            {
                draftCount++;
                singleDraft ??= report;
            }
            else
            {
                reportedFallback ??= report;
            }
        }

        if (draftCount > 1)
        {
            return new ResolveReportResult(
                null,
                Ambiguous: true,
                Error: $"Multiple drafts match short code '{idOrShortCode}'. Pass the full br-... report ID.");
        }

        if (singleDraft is not null)
            return new ResolveReportResult(singleDraft);

        return reportedFallback is not null ? new ResolveReportResult(reportedFallback) : default;
    }

    async Task<BugReportOutcome> SubmitLockedOffFrameAsync(
        Player player,
        BugReport target,
        CancellationToken cancellationToken)
    {
        string shortId = BugReportIds.ShortCode(target.Id);
        if (!TryAcquireUploadSlot(target.Id, out string? rejectMessage))
            return new BugReportOutcome(false, ReportId: target.Id, ShortId: shortId, Error: rejectMessage);

        string ownerKey = PlayerKey(player);
        try
        {
            return await RunOffFrameAsync(async () =>
            {
                BugReport? reloaded;
                try
                {
                    reloaded = _store.Load(target.Id);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Console.WriteLine($"[bug-report] store reload failed for {target.Id}: {ServerLog.Describe(ex)}");
                    return new BugReportOutcome(
                        false,
                        ReportId: target.Id,
                        ShortId: shortId,
                        Error: "Failed to read local bug report; see server log.");
                }

                if (reloaded is null)
                {
                    return new BugReportOutcome(
                        false,
                        ReportId: target.Id,
                        ShortId: shortId,
                        Error: "Bug report is no longer available.");
                }

                BugReport latest = reloaded;
                if (!CanAccessReport(latest, ownerKey))
                {
                    return new BugReportOutcome(
                        false,
                        ReportId: latest.Id,
                        ShortId: shortId,
                        Error: $"Bug report '{shortId}' is not accessible.");
                }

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

                if (!TryConsumeCooldown(_lastSubmitTick, player, out double waitSeconds))
                {
                    return new BugReportOutcome(
                        false,
                        ReportId: latest.Id,
                        ShortId: shortId,
                        Error: string.Create(CultureInfo.InvariantCulture,
                            $"Please wait {waitSeconds:0.#}s before submitting another bug report."));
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

    void QueueSubmitOffFrame(
        Player player,
        BugReport report,
        Func<string, Task> reply,
        bool consumeSubmitCooldown,
        string? submittingMessage = null)
    {
        // Never block the area frame thread or flow AsyncLocal frame/wire state into off-frame work.
        string ownerKey = PlayerKey(player);
        bool suppress = !ExecutionContext.IsFlowSuppressed();
        AsyncFlowControl flow = suppress ? ExecutionContext.SuppressFlow() : default;
        try
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    BugReport? reloaded;
                    try
                    {
                        reloaded = _store.Load(report.Id);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        Console.WriteLine(
                            $"[bug-report] store reload failed for {report.Id}: {ServerLog.Describe(ex)}");
                        if (IsPlayerStillHere(player))
                            await reply("Failed to read local bug report; see server log.").ConfigureAwait(false);
                        return;
                    }

                    if (reloaded is null)
                    {
                        if (IsPlayerStillHere(player))
                            await reply("Bug report is no longer available.").ConfigureAwait(false);
                        return;
                    }

                    BugReport latest = reloaded;
                    if (!CanAccessReport(latest, ownerKey))
                    {
                        if (IsPlayerStillHere(player))
                        {
                            await reply($"Bug report '{BugReportIds.ShortCode(latest.Id)}' is not accessible.")
                                .ConfigureAwait(false);
                        }
                        return;
                    }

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

                    if (consumeSubmitCooldown && !TryConsumeCooldown(_lastSubmitTick, player, out double waitSeconds))
                    {
                        if (IsPlayerStillHere(player))
                        {
                            await reply(string.Create(CultureInfo.InvariantCulture,
                                $"Please wait {waitSeconds:0.#}s before submitting another bug report."))
                                .ConfigureAwait(false);
                        }
                        return;
                    }

                    if (!string.IsNullOrEmpty(submittingMessage) && IsPlayerStillHere(player))
                        await reply(submittingMessage).ConfigureAwait(false);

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

    bool IsOnCooldown(Dictionary<string, long> map, Player player, out double waitSeconds)
    {
        waitSeconds = 0;
        if (_options.PlayerCooldown <= TimeSpan.Zero) return false;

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
                    return true;
                }
            }
            return false;
        }
    }

    void RecordCooldown(Dictionary<string, long> map, Player player)
    {
        if (_options.PlayerCooldown <= TimeSpan.Zero) return;

        string key = PlayerKey(player);
        long now = _time.GetTimestamp();

        lock (_cooldownLock)
        {
            if (map.Count >= CooldownPruneThreshold)
                PruneCooldownMapLocked(map, now);
            map[key] = now;
        }
    }

    bool TryConsumeShortCodeLookup(Player player, out double waitSeconds)
    {
        waitSeconds = 0;
        if (_options.PlayerCooldown <= TimeSpan.Zero) return true;

        string key = PlayerKey(player);
        long now = _time.GetTimestamp();

        lock (_cooldownLock)
        {
            if (_shortCodeLookupWindows.TryGetValue(key, out var window))
            {
                var elapsed = _time.GetElapsedTime(window.WindowStart, now);
                if (elapsed < _options.PlayerCooldown)
                {
                    if (window.Count >= MaxShortCodeLookupsPerWindow)
                    {
                        waitSeconds = (_options.PlayerCooldown - elapsed).TotalSeconds;
                        return false;
                    }
                    _shortCodeLookupWindows[key] = (window.WindowStart, window.Count + 1);
                    return true;
                }
            }

            if (_shortCodeLookupWindows.Count >= CooldownPruneThreshold)
                PruneLookupWindowsLocked(now);

            _shortCodeLookupWindows[key] = (now, 1);
            return true;
        }
    }

    void PruneLookupWindowsLocked(long now)
    {
        var expired = new List<string>();
        foreach (var kv in _shortCodeLookupWindows)
            if (_time.GetElapsedTime(kv.Value.WindowStart, now) >= _options.PlayerCooldown)
                expired.Add(kv.Key);
        foreach (string k in expired) _shortCodeLookupWindows.Remove(k);

        if (_shortCodeLookupWindows.Count >= CooldownHardCap)
        {
            var oldest = _shortCodeLookupWindows.OrderBy(kv => kv.Value.WindowStart)
                .Take(_shortCodeLookupWindows.Count - CooldownHardCap + 1)
                .Select(kv => kv.Key)
                .ToList();
            foreach (string k in oldest) _shortCodeLookupWindows.Remove(k);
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

    internal static string BoundRawInput(string text, int floorLimit, int configuredLimit)
    {
        int limit = Math.Max(floorLimit, configuredLimit);
        if (string.IsNullOrEmpty(text) || limit <= 0) return "";
        if (text.Length <= limit) return text;

        string head = BugReportRedactor.SliceHeadSafe(text, limit);
        if (head.Length == 0 || head.Length >= text.Length) return head;

        // Back up to the last whitespace within a bounded window so tokens straddling the cut are not split.
        if (!char.IsWhiteSpace(head[^1]) && !char.IsWhiteSpace(text[head.Length]))
        {
            int minIndex = Math.Max(0, head.Length - MaxRawBoundaryBacktrack);
            for (int i = head.Length - 1; i >= minIndex; i--)
            {
                if (char.IsWhiteSpace(head[i]))
                    return head[..i].TrimEnd();
            }
        }

        return head;
    }

    static string TruncateLine(string text, int maxLength) =>
        BugReportRedactor.SanitizeSingleLine(text, maxLength);
}
