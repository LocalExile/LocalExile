# In-game bug reporting (`/bug`)

How the Gateway captures local bug reports, scrubs private data, enforces co-op ownership, and submits to the relay.

## Commands

`Modules/Core/Player/Commands/` routes both `C->S 0x16` row 14 (`/bug`) and chat `/bug` to `BugReportService.Default`:

- `/bug <message>` — captures area, environment, character PoB export, recent packet history, and server trace into a
  local `Draft` JSON file. When `RequireConfirm` is true (default), the report stays local until confirmed.
- `/bug confirm [id]` — submits the player's latest owned `Draft` (or the specified owned report id) to the configured
  relay off-frame and updates the local JSON status to `Reported` or `Failed`.
- `/bug list` — lists up to 10 recent local reports owned by the calling player.

## Local storage and co-op ownership

`BugReportStore` writes `bug-report-schema-v1` JSON files (`br-YYYYMMDD-HHMMSS-<4hex>.json`) to `ReportsDirectory`
using atomic sibling temp-file writes (UTF-8 without BOM, LF newlines), rejecting symlinks/reparse points and files
over 256 KiB. Retention pruning removes oldest non-`Draft` files first before pruning oldest `Draft` files.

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
