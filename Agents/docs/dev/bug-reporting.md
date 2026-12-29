# In-game bug reporting (`/bug`)

How the Gateway captures local bug reports, scrubs private data, enforces co-op ownership, and submits to the relay.

## Commands

`Modules/Core/Player/Commands/` routes both `C->S 0x16` row 14 (`/bug`) and chat `/bug` to `BugReportService.Default`:

- `/bug <message>` — captures area, environment, character PoB export, recent packet history, and server trace into a
  local `Draft` JSON file and displays its 4-character short code (e.g. `a4f9`). When `RequireConfirm` is true
  (default), the report stays local until confirmed via `/bug confirm` (latest) or `/bug confirm <code|id>`.
- `/bug confirm [code]` — submits the player's latest owned `Draft` (or the specified owned report by exact full ID
  or case-insensitive 4-character short code) to the configured relay off-frame and updates the local JSON status to
  `Reported` or `Failed`.
- `/bug list` — lists up to 10 recent local reports owned by the calling player with their 4-character short codes.

## Local storage and co-op ownership

`BugReportStore` writes `bug-report-schema-v1` JSON files (`br-YYYYMMDD-HHMMSS-<4char>.json`) to `ReportsDirectory`
using atomic sibling temp-file writes (UTF-8 without BOM, LF newlines), rejecting symlinks/reparse points and files
over 256 KiB. Newly generated trailing 4-character codes use an unambiguous lowercase hex alphabet (`23456789abcdef`,
excluding `0` and `1` to avoid `0/o/1/i/l` confusion), while legacy `[0-9a-f]{4}` drafts on disk remain readable and
confirmable (100% compatible with Waypoint and `bug-relay`). `BugReportIds.ShortCode(fullId)` extracts the trailing
4-character code. Retention pruning removes oldest non-`Draft` files first before pruning oldest `Draft` files.

Each in-game draft persists a local-only `ownerKey` derived from `Character.Account` (falling back to `Character.Id`,
`Character.Name`, or remote IP). `CanAccessReport` fails closed: `/bug list` and `/bug confirm` only access reports
whose `ownerKey` matches the caller. Unowned drafts on disk remain readable by Waypoint or the host operator.
`BugReportRelayPayload.FromReport` omits `ownerKey`, so it never leaves the machine.

## Redaction

`BugReportRedactor` scrubs reports before saving and again before building the wire body:

- URL embedded credentials, email addresses, and `Authorization` / `Cookie` / `Set-Cookie` headers to end-of-line.
- Known provider keys (GitHub PATs, `sk-` keys, Google keys, AWS `AKIA`/`ASIA` keys, JWTs) and key/value fields
  (`password`, `secret`, `token`, `api_key`, `private_key`, etc.).
- Windows drive/UNC paths, Unix system/home paths (`/home/`, `/Users/`, `/media/`, `~/`), IPv4, and IPv6 addresses
  (including IPv4-mapped IPv6 with trailing `:port`).
- `RedactOs` skips IPv4 redaction on `Environment.Os` so kernel versions such as `Unix 6.12.57.1` stay readable.

## Relay upload and configuration

`BugReportRelayClient` performs a single `POST /v1/reports` attempt with no auto-retry, a clamped 5–60 s timeout, and
a 60 KiB UTF-8 wire limit (progressively trimming `extraLogs`, `serverTrace`, `packetHistory`, `pobCode`, then
`description`). Uploads run off-frame with `ExecutionContext.SuppressFlow()`, bounded by `MaxConcurrentUploads` (4)
and per-player cooldowns.

| Environment variable | Purpose |
|---|---|
| `LOCALEXILE_BUG_REPORTS_DIR` | Override local `br-*.json` directory (default: `<cwd>/bug-reports`) |
| `LOCALEXILE_BUG_RELAY_URL` | Relay endpoint (`off`/`0`/`false`/`disabled`/`none` keeps reporting local-only) |
| `LOCALEXILE_BUG_REQUIRE_CONFIRM` | Set `0`/`false`/`off` to submit immediately on `/bug <message>` |
| `LOCALEXILE_SERVER_COMMIT` | Override commit SHA recorded in `environment.serverCommit` |

## Mod-facing API (`Game.BugReports`)

Mods can capture and submit reports for a player through `Game.BugReports` (`Modules/Core/Game/BugReports.cs`), backed
by `BugReportService.Default` and wired on `GameModule.Load`:

- `Game.BugReports.CaptureAsync(player, new BugReportRequest(summary, description, category, submitNow), ct)` —
  validates `player` and `Summary` (at least 3 characters), normalizes `Category` against `BugReportCategory`
  (defaulting to `gameplay`), enforces the per-player capture cooldown, redacts all fields (including `Description`),
  and saves atomically. When `SubmitNow` is true, submits via the same cooldown, concurrency slot, and off-frame relay
  pipeline (if the relay is disabled, keeps the saved draft and returns `Ok: true` with `ReportId`, `ShortId`, and a
  local-save note in `Error`).
- `Game.BugReports.SubmitAsync(player, reportIdOrShortId, ct)` — resolves an owned report by exact full ID,
  case-insensitive 4-character short code, or latest owned draft when empty, enforces cooldown and concurrency limits,
  and submits off-frame, returning `BugReportOutcome`.
