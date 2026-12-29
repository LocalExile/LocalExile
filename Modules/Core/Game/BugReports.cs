public static partial class Game
{
    /// <summary>Public mod-facing facade for capturing and submitting player bug reports.</summary>
    public static class BugReports
    {
        static volatile Func<Player, BugReportRequest, CancellationToken, Task<BugReportOutcome>>? _capture;
        static volatile Func<Player, string, CancellationToken, Task<BugReportOutcome>>? _submit;

        /// <summary>Captures a redacted local draft (and optionally submits it) for the player.</summary>
        public static Task<BugReportOutcome> CaptureAsync(
            Player player,
            BugReportRequest request,
            CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(player);
            ArgumentNullException.ThrowIfNull(request);
            var handler = _capture;
            return handler is not null
                ? handler(player, request, ct)
                : Task.FromResult(new BugReportOutcome(false, Error: "Bug reporting service is unavailable."));
        }

        /// <summary>Submits an owned local draft by full ID or 4-character short code.</summary>
        public static Task<BugReportOutcome> SubmitAsync(
            Player player,
            string reportIdOrShortId,
            CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(player);
            var handler = _submit;
            return handler is not null
                ? handler(player, reportIdOrShortId, ct)
                : Task.FromResult(new BugReportOutcome(false, Error: "Bug reporting service is unavailable."));
        }

        /// <summary>Registers the gateway handlers backing <see cref="CaptureAsync"/> and SubmitAsync.</summary>
        internal static void RegisterHandlers(
            Func<Player, BugReportRequest, CancellationToken, Task<BugReportOutcome>>? capture,
            Func<Player, string, CancellationToken, Task<BugReportOutcome>>? submit)
        {
            _capture = capture;
            _submit = submit;
        }
    }
}
