# Live testing against the real client

How to run the patched client (an allowed build, `ClientBuilds.cs`) against our servers safely and repeatably.

## Rules

1. **Never let the client update.** An update replaces the patched client and data. Start it only through
   `scripts/dev/live.ps1`, which passes `--patching-server 127.0.0.1:12995`. The patch server advertises only
   `http://127.0.0.1:8080/` and answers 404 for everything except `gateway_list.txt`. Check
   `logs\live-patch.log` for `cdn passthrough off`.
2. **Never start a second client other than through `live.ps1`** (that includes computer-use
   `open_application("Game.patched")`). A second instance started without the patching-server argument tried to
   download `PathOfExile.exe` from the real CDN on 2026-10-16. Several clients at once are named sessions
   ([below](#several-stacks-and-clients)). To bring the running client to the front, restore its window:
   ```powershell
   Add-Type -Namespace W -Name U -MemberDefinition '[DllImport("user32.dll")] public static extern bool ShowWindow(System.IntPtr h, int c); [DllImport("user32.dll")] public static extern bool SetForegroundWindow(System.IntPtr h);'
   $h = (Get-Process -Name Game.patched).MainWindowHandle; [W.U]::ShowWindow($h, 9); [W.U]::SetForegroundWindow($h)
   ```
   If the window stays minimized (`ShowWindow` from a background process is ignored), post a restore command instead:
   ```powershell
   Add-Type -Namespace W3 -Name U -MemberDefinition '[DllImport("user32.dll")] public static extern bool PostMessage(System.IntPtr h, uint m, System.IntPtr w, System.IntPtr l);'
   [W3.U]::PostMessage((Get-Process -Name Game.patched).MainWindowHandle, 0x0112, [IntPtr]0xF120, [IntPtr]0)
   ```
3. With "Save Login Details" ticked the client auto-submits the saved login at startup. If it fails, Auth now closes
   the connection and Log In works again. In the client the password field needs a click before typing; Enter does not
   submit, click Log In.
4. Accounts are made with `GameServer.Auth register` ([GettingStarted](../../GettingStarted.md) step 8); characters live in
   `data/characters.db` ([saves](../saves.md)).

## One-time setup

```bash
dotnet run --project src/GameServer.Auth -- keygen Client/Game.exe
dotnet run --project src/GameServer.Auth -- patch Client/Game.exe Client/Game.patched.exe
```

Also point the GGPK gateway list at the local login server (`GameServer.Patch gateway --login 127.0.0.1:20493`; the
original is backed up to `data/gateway_list.original.txt`), and register an account with `GameServer.Auth register`.

`live.ps1` checks that the patched copy's signing and static login keys match this checkout's
`data/login-keys.json` before launching it. A mismatch can leave Auth logging only the key exchange, with no encrypted
login from the client. `GameServer.Auth verify-patch Client/Game.patched.exe` checks this without changing either file.
Stop clients using that copy, keep the existing keys, and explicitly repeat `patch` above to repair it.
Do not regenerate server keys or run the official launcher to fix a mismatched local copy.

## A run

```powershell
& .\scripts\dev\live.ps1           # -NoClient keeps a running client, -NoBuild skips the builds
```

Gateway env: `Game_MOVE_MODE` = `echo` (default: only the 0x1ab echo), `move` (also 0x1ba, `Game_MOVE_SPEED`) or
`teleport` (0x1b7); `Game_PLAYER_AO` overrides the Animated path; `Game_HIT_OFFSET_MS` (default 150) delays the
default attack's hit past its contact keyframe ([11](../protocol/11-skills.md) §5).

`live.ps1` stops this checkout's servers and clients (anything else on its ports is reported, not stopped), builds
Auth, Patch and Gateway, starts all three (logs in `logs\live-*.log`), waits for the patch server and launches the
client. Then:

1. wait for "Loading in" in `Client/logs/Client.txt` (startup takes about a minute; the file check is local)
2. log in and select a character
3. Play

To restart only the Gateway: `.\scripts\dev\live.ps1 -Only Gateway`. The client drops to the login screen and you
log in again; the login server keeps running.

## Several stacks and clients

Many people or agents can each run their own servers and clients on one PC, one checkout (git worktree) each, without
touching each other's.

```powershell
.\scripts\dev\live.ps1 -PortBase 21000 -NoClient           # this checkout's servers on 21000-21004
.\scripts\dev\control.ps1 game:open -Session a1             # a client of this stack, session a1
.\scripts\dev\control.ps1 login:offline -Session a1 -PasswordStdin
.\scripts\dev\control.ps1 game:open -Session a2             # a second one beside it
.\scripts\dev\live.ps1 -ClientOnly -Session bot1 -Nullifier  # a GPU-less one (the engine's Null renderer)
.\scripts\dev\live.ps1 -Stop                                # this checkout's servers and clients, nothing else
```

One agent per checkout in one command: `.\scripts\dev\live.ps1 -Agent` starts this checkout's servers and one
`-Nullifier` session client named `agent` (another with `-Session`); drive it with `-Session agent`. Its port base is
`-PortBase`, else `Game_PORT_BASE`, else the one `data\stack.json` recorded, else the first block of 100 from 21000 to
29900 whose five ports nothing listens on and that no other checkout's `data\stack.json` names (siblings of this
checkout and worktrees nested in their `.claude\worktrees`); that base is recorded like `-PortBase`. The search and the
record happen under one machine-wide mutex (`Global\LocalExile-port-base`), so two checkouts starting at once never pick
the same block; a `stack.json` whose base cannot be read stops the search (give `-PortBase`). `-Agent -ClientOnly` and
`-Agent -Stop` never record a new block. `-Agent -Stop` stops them again.

- **Ports.** `-PortBase N` (or `Game_PORT_BASE`) puts the stack on N (Patch), N+1 (Patch web), N+2 (Auth login), N+3
  (Auth control) and N+4 (Gateway). `live.ps1` remembers the base in `data\stack.json`, so later runs, `-ClientOnly` and
  the bridge in the same checkout use it without being told again; `-PortBase 0` goes back to the default ports
  (`Config\localexile.conf`'s, else 12995, 8080, 20493, 20495, 6112), which are also what a checkout without the file uses.
  On the default ports a server's own variable (`Game_LOGIN_PORT`, `Game_PATCH_URL`, ...) still wins over the conf; with
  a base neither is used.
  `data\stack.json` holds every port the servers got, and the bridge reads it. Auth sends the client to its own Gateway (`Game_GATEWAY_PORT` in login 0x14, as
  the Gateway does in 0x27). The levelgen server (`lg.ps1`) needs no port: its named pipe is per checkout.
- **What is stopped.** `live.ps1` stops only this checkout's processes: servers whose command line, executable or cmd
  wrapper names a path inside the checkout (it starts them with absolute paths; a worktree nested in it under
  `.claude\worktrees\` is another checkout), with everything they started (an older run's `dotnet watch` tree, but
  not the MSBuild nodes and compiler server its builds start, which every build shares); clients started from this
  checkout's `Client\` path (each checkout reaches the shared client through its own junction, so the path it was
  started by tells checkouts apart; Windows' image name resolves the junction) and, among those, the session's by the
  PID and start time recorded in `data\clients\<session>.json` (written with pid 0 just before the start, so no one
  takes a client being started for another session's); a session client's launcher (`nullifier.py`), by the PID, start
  time and command line it adds to that record, stopped first so its job object ends its client; and its own walk-map
  recorder. Another program or checkout on its ports is reported, not stopped: give one of them other ports.
- **Client sessions.** `-Session NAME` (also `Game_CLIENT_SESSION`; `client_control.py --session`, `control.ps1
  -Session`) starts a client in its own folder, `data\clients\NAME\`. The client opens `Content.ggpk`, `config.json`,
  its asset folders (`FMOD` sound banks, `Streamline`, `D3D12`) and `CachedHLSLShaders`, and writes `logs\Client.txt`,
  in its working folder; only the executable and its DLLs come from the executable's folder. So the session folder holds
  a hard link to the shared `Content.ggpk` (the same file: nothing is copied or written), junctions to the shared asset
  folders, its own shader cache and `logs\Client.txt`, and a `config.json` naming the session's own settings file and
  saved login, `localexile-<checkout>-NAME_Config.ini` and `..._login.credentials` in `Documents\My Games\Path of Exile`.
  A new settings file starts as a copy of the default client's `poeoffline_Config.ini` without its `[LOGIN]` section, so
  the session sends no saved login anywhere. The client reads `GGG_CONFIG_FILE_NAME`, `GGG_CREDENTIAL_FILE_NAME` and the
  other `GGG_*` keys from that `config.json` (the key table at `0x140e2f027` looks them up in the parsed file; nothing
  reads them from the environment). Live (2026-10-30, a session on ports 21000-21004 beside another checkout's client):
  its `Client.txt` in the session folder logged `Current directory: …\data\clients\a1`, the stack's web root and "No
  patching required" (the linked GGPK); without the junctions it logged `CRIT SoundBank Global Index File does not exist`
  and `[STREAMLINE] Failed to load: DLL not found`, with them neither. The memory guard stopped both runs while the client
  was still loading, so the settings file it uses and a login through the bridge are not confirmed live yet. Remove a
  session folder with `cmd /c rmdir /s /q`, not Windows PowerShell's `Remove-Item -Recurse`, which can follow the
  junctions into the shared `Client\`. The bridge attaches to the session's recorded PID and reads only the chat replies sent
  to that client's connection (the Gateway log names each connection by the client's port). Without a session the
  client starts in `Client\` with the shared settings, as before (a plain start, unchanged).
- **Session clients start through `scripts\dev\nullifier.py`** ([headless client](headless-client.md)). `live.ps1`
  prepares the folder and the pending record, then starts the launcher detached and waits (60 s at most) until it has
  merged the client's PID and start time, and its own (`launcher`, `launcherStarted`), into the record; when it fails
  the launcher is stopped, the record removed and `live.ps1` throws (the launcher's output is in
  `logs\nullifier-<session>.log` / `.err`). The launcher spawns the client suspended, puts it in a job object that ends
  it with the launcher, loads a Frida agent (session-local two-copies mutexes, below; a window that is shown but never
  activated), sets below-normal priority and EcoQoS through the one process handle it opened, resumes it, and waits
  for it. The client lives as long as its launcher; `-Stop -ClientOnly -Session S` stops both (the launcher only when
  its PID, start time and command line match the record). `-Nullifier` (`Game_CLIENT_NULLIFIER=1`) adds the engine's
  Null renderer (no GPU device or memory) and working-set trimming; without it the session's settings decide the
  renderer.
- **Logging in.** The bridge (`login:offline`, `login:saved`) connects to this stack's Auth by port. The client's own
  Log In button and a saved login use the login server in the GGPK's cached gateway list, which only the default stack
  writes (and only when it does not already name its Auth; reading the list works while clients run): the GGPK is
  shared and cannot be written while any client runs, and then `live.ps1` warns and goes on. A client of a stack on its
  own ports therefore logs in through the bridge.
- **Shared by everyone:** `Client\` (the executable and `Content.ggpk`, which every client opens read-only), the shader,
  pipeline and minimap caches in `%LOCALAPPDATA%\Path of Exile`, crash dumps in `Documents\My Games\Path of
  Exile\release`, and, in worktrees made by linking, whatever they link (`data\tables`, `data\walkability`). **Per
  checkout:** the ports, `logs\`, the save database (`Game_CHARACTERS_DB`), `data\stack.json`. **Per session:** the working
  folder, `Client.txt`, settings, saved login and PID record.
- **Walk maps** (`-Walkmaps`) only on the default ports and client session (elsewhere `live.ps1` warns and starts
  without the recorder): the recorder meets the Gateway in the shared `data\walkability\current.json`. It attaches to
  the default client by the PID `live.ps1` records (`walkmaps.py --record data\clients\default.json`), and only when
  that process's start time and launch path (this checkout's `Client\`) match the record, as the bridge checks it: a
  stale record names no client. Other checkouts' clients may run.
- **Frida's agent stays in the client.** Two tools attached at once crash it (`frida-agent.dll`, 0xc0000409) as the
  agent comes and goes under them, so every tool leaves it loaded (`keep_agent` in `client_control.py`).
- **Only next to checkouts that have this.** A checkout whose `client_control.py`, `walkmaps.py` and `live.ps1`
  predate these sessions finds its client by process name: any other `Game.patched.exe` beside its client stops its
  bridge ("Multiple patched clients") or attaches it to the wrong client, and its `live.ps1` stops every client and every
  GameServer process on the PC. Start an extra client only when every checkout with a running client has these scripts.
- **Two clients per PC, unless renamed.** The client takes one of two machine-wide mutexes, `Global\PoERunMutexA` and
  `Global\PoERunMutexB` (`0x1401020d5`), and with both taken it waits on a dialog, "You may only run up to two copies
  of Path of Exile at a time." (seen live 2026-10-31). Nothing else uses those mutexes ([headless
  client](headless-client.md), "The two-copies limit"). Session clients get session-local names instead
  (`Local\LocalExile-<checkout>-<session>-PoERunMutexA`/`B`), so they never take one of the two slots the user's and
  other checkouts' default clients need, and any number of them can run. The default client still needs a slot:
  `live.ps1` refuses to start it when two clients hold Global slots, and checks that before it stops or starts
  anything (a full run would otherwise leave servers up for a client that cannot start). Session clients of any
  checkout do not count: they are known by their launcher parent, the `--nologo` only the launcher passes, or the
  records. Live 2026-10-31: two session clients held only their Local names, and both Global names stayed free.
- **Cheap session settings.** A session's new settings file starts from `scripts\dev\nullifier_Config.ini` when the
  checkout has that preset (DirectX 11, 800x600, low textures, 10 fps, no sound), else from the default client's;
  `-SeedConfig <file>` (`Game_CLIENT_SEED_CONFIG`) starts it over from another file. Session clients run at below-normal
  priority with EcoQoS. Their windows never take the focus (`WS_EX_NOACTIVATE`), and minimizing one does not stop it
  (the engine is not told). The default for a new
  session is that preset with its DirectX 11 renderer: the broadest-tested cheap setting (login, play, waypoint travel,
  `/goto`, chat, `/tp` live; 4.3 GB commit, 1.7 GB VRAM, ~11 % of a core at 9 fps). `-Nullifier` is the choice for many
  agent clients or a machine without a spare GPU: 1.9 GB commit, no GPU memory, ~15 % of a core, 50-230 MB resident with
  its trimming, verified the same way but only in Lioneye's Watch and The Coast; if an area breaks under it, drop
  `-Nullifier` for that session.
- **Memory.** Each in-game client commits about 7 GB with the default settings (6.75 to 7.43 GB measured for three
  campaign clients on 2026-10-30), a session client with the cheap preset about 4.3 GB and with `-Nullifier` about
  1.9 GB ([headless client](headless-client.md) §3); while it starts a client takes several GB within seconds;
  a Gateway about 0.75 GB right after start, Auth and Patch under 0.05 GB. Check the free commit
  (`(Get-CimInstance Win32_OperatingSystem).FreeVirtualMemory`) before opening another client.

## Changing code while the stack runs (hot reload)

The servers (Gateway, Auth, Patch) have no hot reload: an edit to `src/` is a rebuild and restart,
`live.ps1 -Only Gateway` (the client drops to the login screen; Auth keeps the session). Modules and mods do hot reload.
These are suggestions that have worked well, for people and agents alike; use your judgment.

- **A module's edit needs only its own build.** `dotnet build <Module>.csproj -p:BuildProjectReferences=false` reloads
  that module (and those that depend on it) and leaves the Gateway running; the player stays in game. Chat and
  `live-gateway.log` say `[modules] loaded <id> …`, or why the new build did not load (the old one keeps running).
- **Everything is compiled before it runs.** Every build precompiles the servers, the modules and mods to machine code
  (crossgen2, `Directory.Build.targets`); what is left to compile on a first use in game is the framework's generic code
  used with framework types only (`Dictionary<byte, uint>`, LINQ over tuples), which the runtime looks for only in the
  framework's own images. A loaded module or mod also has
  every method prepared before its `Load` runs (`[modules] <id>: n methods compiled in x ms`). A cold build of
  everything takes about two minutes; a module's own build seconds.
- **Reloaded versions stay in memory.** The runtime only uses precompiled code in a load context that is never
  unloaded, so each version of a module stays loaded, inert, until the Gateway restarts. A long session of reloads of
  the game module grows the Gateway's memory; a restart frees it.
- **State starts over.** A reload starts the module's state over; static fields and catalogs of the Gateway keep theirs.
  While the game module reloads its old rules keep running until the new ones replace them; the other modules' hooks
  are absent between their unload and load.
- **Boss-skill iteration.** For changes confined to `Modules/Core/Game`, run
  `scripts/dev/boss_iterate.ps1 -Boss shaper` (or `elder`, `uber-elder`, `sirus`). It builds only `Game.csproj`, waits for
  a fresh `[modules] loaded Game` line, and then invokes `boss_test.py` to capture a real-client run and report. It does
  not restart Gateway; if the build/reload fails or times out, it stops before the fight. Use `-Stay` to observe the
  current area instead of moving to the boss arena, and `-Out` to choose the report folder. Add `-ReloadOnly` to verify
  the new module without controlling the client. A module reload resets its state and retains old code versions in
  memory, so use a Gateway restart after a long batch if memory matters. Changes to `src/` still require
  `live.ps1 -Only Gateway`; this helper is not for them.
- **Continuous boss iteration.** `scripts/dev/boss_watch.ps1 -Boss shaper` watches `Modules/Core/Game` source and
  metadata files, debounces save bursts, then builds and verifies the reload without controlling the client. It keeps
  watching after build/reload errors and retries on the next source edit. Add `-RunTest` to opt in to controlling the
  client and running a full `boss_test.py` capture after each successful reload; only use that mode with a client
  dedicated to the loop. It also watches `Config/boss-tuning.json`: profile-only changes need no build. With
  `-RunTest -CaptureOnTune` and a new explicit `test.id` request, a Shaper profile edit captures a forced test cast
  without rebuilding. Source plus profile edits still build/reload first. `-DebounceSeconds` changes the quiet period;
  Ctrl+C stops the watcher. It never restarts Gateway.
- **Boss visual calibration.** Copy `Config/boss-tuning.example.json` to the ignored local file
  `Config/boss-tuning.json`. Shaper's beam and Flicker Slam read validated parameters on each cast, so profile-only edits
  take effect without rebuilding. For example, `python scripts/dev/boss_tune.py --skill beam --sweep aimAngleOffsetDegrees=-10,0,10 --capture`
  runs separate captures at each angle. Offline profile generation is the default. Capture mode drives the selected
  client, returns it to the Shaper arena between variants, and stores each
  `profile.json`, `report.md`, frame sequence, and contact sheet under a unique `logs/boss-tuning/<run>/` folder.
  The tool writes a unique one-shot `test.id`/`test.skill`, waits for the Shaper fight to consume it, then restores the
  original tuning file. Use a dedicated test client. Add `--stay` only if that client is already in the Shaper arena.
  Keep `boss_watch.ps1 -RunTest` off while the sweep is running to avoid duplicate captures. `-CaptureOnTune` for the
  watcher also requires an explicit new `test.id` request. The sweep exposes action/effect duration, contact fraction,
  beam angle/distance and endpoint offsets, slam landing angle/distance and impact offsets, and registered animation
  effect selection. Offsets use area grid cells. Angle is in the X/Y grid plane relative to the beam-to-target or
  player-to-boss vector. The animation override must already be registered on the spawned actor. These are calibration
  controls and candidate values, not verified canonical values. The running Gateway and a dedicated client must be
  prepared before capture mode.
- **Calibration status.** `dotnet build Modules/Core/Game/Game.csproj` succeeds and the offline tuner tests pass. Gateway passes 1354 tests, with
  one unrelated fixture mismatch in `ProjectileAnimationDataTests` (`AbyssPinnacleSoulercoaster` expected flight index 0,
  loaded data reports index 1). Core passes 568/568 and Data passes 47/47. Real-client visual captures remain unverified.
  Do not treat the config sweep output alone as visual acceptance.
- **Tests while it runs.** The running Gateway holds its `bin\\` folder; build and test elsewhere, for example
  `dotnet test tests/GameServer.Gateway.Tests --artifacts-path C:\\Temp\\lx` (Troubleshooting in GettingStarted).

## What a good run looks like

`live-gateway.log`:
```
[gateway] CONNECT 127.0.0.1:…
[gateway] … opening: ticket=0x… digest=… address=0x7f000001 u32=0 realm=0x40 flag=1
[gateway] … => 0x0011 (start encryption)
[gateway] … => 0x001d AreaInstance { InstanceId = 1, AreaHash = 9052, Seed = 1, … }
[gateway] … <= 10 bytes: 007D43E6886D8EA8DD43
[gateway] … => 0x0022 local player 0x1000: 002200001000
[gateway] … => 0x02bb create PlayerObject { Name = DevWitch, … } type=0x9c41993e: 02B9…
[gateway] … => 0x00c0 inventory 1 row 0: …            (× 117)
[gateway] … => 0x003d passive slots 0-2: 003D00000000 1C0000
[gateway] … => 0x0021 enter area: 0021…
[gateway] … <= 7 bytes: 001B00…                       (repeating: in game)
```

`Client.txt`: "Got Instance Details from login server" → "Connecting to instance server at 127.0.0.1:6112" →
"Client-Safe Instance ID = 1" → "Generating level 13 area "1_1_town" with seed 1" → tile/doodad hash → "[SCENE] Set
Source [Lioneye's Watch]". Then the HUD appears.

## Troubleshooting

| Symptom | Meaning |
|---|---|
| "Checking resources..." for a long time, with "Queue file to download" in `Client.txt` | a client not started by `live.ps1`, or a patch server advertising a real CDN. **Stop the client** |
| "Buffer Underflow" dialog | the 0x2bb blob is shorter than what the client reads. Closing the dialog ends the client. Trace with `trace-player-blob.js` |
| `WerFault.exe` appears / window masked in screenshots | client crash. Event log id 1000 has the fault offset (VA − 0x140000000). Attach Frida before Play next time |
| "Area reported by instance does not exist" | the 0x14 area hash is not a WorldAreas.HASH16 |
| client back at the login screen, "An unexpected disconnection occurred" | the instance connection closed (Gateway restarted or crashed) |
| nothing after 0x7d | 0x21 not sent (`Game_GATEWAY_ENTER` set to something other than `1`). The world queues 0x2bb and waits |
| extra map icons with no label (e.g. three area transition icons at the town gate) | the client's **minimap cache** remembers icons of objects it has seen, per area, in `%LOCALAPPDATA%\Path of Exile\Minimap\` (hash-named, encrypted files). Moving an object around (dev commands, changed defaults) leaves its old icons there, across restarts. Close the client and move the files away; seen 2026-10-17 |

Window position and size change between launches; take a screenshot before clicking. At half scale, the password
field, character row and Play button were near (245, 217), (375, 61) and (455, 263) in one layout and moved in others.

## Dev commands that lie

Four things that made a live boss check read as broken when it was not (all seen 2026-11-11, checking the Pantheon):

| What you do | What actually happens |
|---|---|
| `/tp <x> <y>` onto the monster's own cell (`/mobs` prints it) | it neither moves nor attacks: stand 8–10 cells off. A boss that reads as idle, or as never swinging, is usually this |
| `/mob_life <id> 0` on a boss with life phases | one smite, so the life stops at the next threshold (the Brine King's 75, 50, 25) and the phase runs; smite again once the log says that phase is over. The phase only begins with the player inside the arena, so smiting from the entrance leaves the boss clamped and looking unkillable |
| `/quest_flag <flag>-HaveItem` | it is set and the quest-item sync takes it back within the millisecond — the log shows `set` and then `cleared`. A gate that needs an item only opens with the real item in the bag |
| `rawpacket` | the fields are big-endian: C→S 0x24 (use an object or a ground item) wants the entity id as `04 00 00 00` for `0x4000000`. Little-endian is accepted silently and the server reads `TargetId = 4` |

Counting a boss's actions from the log has the same shape: `attacks the player` is not every swing — the Brine King's
only ever show as `player hit by monster 0x…`. Count `player hit by monster <id>` and `uses area skill` instead, or a boss
that deals damage every second reads as idle.

## Env vars

| Var | Default | Used by |
|---|---|---|
| `Game_PORT_BASE` | unset | `live.ps1` (like `-PortBase`): every port below from one base |
| `Game_CLIENT_SESSION` | unset | `live.ps1 -ClientOnly`, `client_control.py` (like `-Session` / `--session`) |
| `Game_CONF` | `Config\localexile.conf` | every server, `live.ps1`: addresses, ports and the client folder (written with the defaults on the first start); each variable below wins over its key |
| `Game_LOGIN_PORT` | 20493 | Auth |
| `Game_GATEWAY_PORT` | 6112 | Gateway, and Auth (where Play sends the client) |
| `Game_AUTH_CONTROL_PORT` | 20495 | Auth and Gateway |
| `Game_GATEWAY_ENTER` | `1` (set by `live.ps1` and `LocalExile.exe`) | Gateway: `1` sends 0x21; unset, it stops after the player object |
| `Game_INSTANCE_SECRET` | `data/instance-secret.bin` | Auth and Gateway (must match) |
| `Game_CHARACTERS_DB` | `data/characters.db` | Gateway, Auth, Host |
| `Game_AUTH_DB` | `data/auth.db` (beside another characters database: `<name>-auth.db`) | Gateway, Auth, Host |
| `Game_SQL_DIR` | `sql` | Gateway, Auth, Host |
| `Game_PATCH_TCP_PORT`, `Game_PATCH_URL`, `Game_PATCH_WEB_ROOT` | 12995, http://127.0.0.1:8080, the listen URL as 127.0.0.1 | Patch |
| `Game_CDN_PASSTHROUGH` | unset | Patch: `1` proxies to the real CDN (only to repair data on purpose, with a backup of `Client/`) |
