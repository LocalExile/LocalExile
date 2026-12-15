# 09 — Changing area: exits, instance details (0x27) and the instance chooser

Status (live, 2026-10-16): clicking The Coast in Lioneye's Watch shows the loading screen and loads The Coast. Ctrl+click
opens the Instance Manager. Its rows list the live instances, "New" creates one, and "Enter" joins an existing one. The
exit objects themselves are in [08-area-transitions.md](08-area-transitions.md).

## 1. Flow

```mermaid
sequenceDiagram
    participant C as Client
    participant G as Gateway (instance A)
    participant A as Auth (registry, tickets)
    C->>G: 0x24 use skill 0x0266 on exit object (flags 0x0408)
    G->>C: 0x2b4 change area (dest HASH16, override)
    Note over C: HUD "Entering The Coast" (no loading screen yet)
    C->>G: 0x2cd (870 bytes, once)
    G->>A: control "transfer" (ticket, area, instance/new)
    A-->>G: new ticket, instance, created, seed
    Note over G: Pre-generates destination seed & layout
    G->>C: 0x27 connect to instance (host, port, ip, ticket, area, key)
    Note over C: Hides banner, opens loading screen
    C->>G: new connection: opening with the new ticket (instance B)
    Note over C,G: same opening as after login: 0x11, 0x1d (cached layout), 0x7d, player, 0x21 ...
```

With Ctrl held, 0x24's flags are 0x040c. The server then answers 0xae (instance list). The client opens the chooser and
answers 0xaf with the row it picked. After that the flow is the same as a plain click, from 0x2b4 on.

## 2. Why 0x27 and not login 0x14

The first attempt pushed login 0x14 from Auth after 0x2cd. The client dispatched it (`0x142145ae0`, case 0x14), but the
listener list at login+0x298 is **empty** in game (checked with Frida). Nothing in game listens to the login connection
for instance details. Login 0x14 is only handled at character select (`0x140d0df40` → `0x140d57090`).

In game, the "instance details" path is:

- The in-game state is constructed by `0x140d53100`. Its primary vtable is `0x1431f66d0`, and slot 38 (+0x130) is
  `0x140d57090`, which logs "Got Instance Details from login server" and opens the new instance connection
  (`0x1415a7310`).
- `0x140d59480` wires the state's listeners onto the **instance** client. One of them, at instance+0xa00 (the
  dispatcher sees it as +0x9f0), is the forwarder `0x140d61494` (`mov rax,[rcx]; jmp [rax+0x130]`).
- Instance dispatcher `0x142150ae0`, case 0xe (= id 0x27, `dispatch_ids.py`), builds the same details object as login
  0x14 (`0x142179ff0` → `0x1421427a0`) and notifies that list (`0x142178850(this+0x9f0, …)`).

So the old instance server tells the client where to go next.

## 3. Messages

### C→S 0x24 — use skill on object (12 bytes)

`u32 target object id, u16 skill (0x0266 = interact), u16 sequence, u16 flags`. Flags are 0x0408, or 0x040c with Ctrl
(bit 0x0004). The client repeats it while nothing happens, so the Gateway ignores repeats while a transfer is pending.

### S→C 0x2b4 — change area

Class `0x1435ca918`, write `0x141f99270`, dispatcher case 0xe8 (`0x142152417`). Fields: `u16 destination WorldAreas.HASH16, u16
LoadingScreenOverrides row` (0 = the area's default). The handler notifies `+0x6d70` (`0x140d5acb0` → `InGameUI` `+0x570`
`0x140dc70b0`), which shows the HUD `HUDChangingAreaMessage` banner (`ClientStrings` row 695, `"Entering {0}"`) and stores
the override flag on `LoadingState+0x88a` **without** pushing the loading screen yet; it then calls `0x14214efe0`, which
sends 0x2cd once (flag `+0xcd4a`) and flushes. An unknown hash is fatal. The row is 1-based: 1 is
`LoadingScreenOverrides` row 0 (`Mirage`, titled `"Mirage of {0}"`). A transfer sets it with
`PendingTransfer.LoadingScreen`.

### S→C 0x2b5 — cancel change area

Empty message (`0x1431768d8`, 2 bytes `02 B5`), dispatcher case 0xe9 (`0x1421524d3`). Notifies `+0x6df0` (`0x140d60720` →
`InGameUI` `+0x578` `0x140dc73a0`), hiding the `"Entering <area>"` HUD banner on a refused transfer. Does not clear `+0xcd4a`
(so any later 0x2b4 on the same connection relies on the Gateway's 2 s fallback timer).

### C→S 0x2cd — leaving (870 bytes)

Sent once after 0x2b4 (writer `0x141fa6480`): u16 id, u16 BE byte count, then that many bytes (u16 6 and 0x360 bytes, so
870 in all). Their content is not decoded. The Gateway frames it by that count and takes it as the signal to transfer.
If no 0x2cd arrives, the Gateway transfers anyway after 2 s.

### S→C 0x27 — connect to instance

Class vtable `0x1435e7180` (ctor `0x1421a4700`, write `0x1421a4760`, read `0x1421a4900`), dispatcher case 0xe.
The listener `0x140d57090` hides the `"Entering <area>"` banner (`InGameUI` `+0x578`), pushes `LoadingState`
(`0x140d5cc00`, starting the loading screen), and opens the new instance connection.

| Wire order | Type | Field | Use |
|---|---|---|---|
| 1 | str (u16 len + bytes) | +0x10 | host (`127.0.0.1`) |
| 2 | u16 | +0x86 | port (6112) |
| 3 | u32 | +0x30 | IPv4, big-endian (0x7f000001) |
| 4 | u32 | +0x34 | unused: read but never passed on; official servers send 0 |
| 5 | u16 | +0x84 | area HASH16 (must exist: "Server sent area hash for area that doesn't exist") |
| 6 | u32 | +0x38 | ticket |
| 7 | u8 | +0x88 | unused, as +0x34; official servers send 0 |
| 8 | u8 | +0x89 | **transition type** (details +0x84): the listener plays `PortalEnter` for 1 and 5 (`0x140d57090`). Official servers send 0 through an exit, 1 a town portal, 2 a waypoint, 5 a map-device portal (4 seen twice, back to a hideout); the Gateway sends the same (`PendingTransfer.TransitionType`) |
| 9 | 64 bytes | +0x3c | instance key (HMAC-SHA512(secret, ticket), as for login 0x14) |
| 10 | 8 bytes | +0x7c | `Data8`: key bytes 8..15 of the C→S 0x0E digest ([02](02-instance-connection.md)); official servers send one fixed value |

The client keeps the old connection until the new one is up, then the Gateway sees it disconnect.

The old connection is retired by the successful transfer before its socket closes.
Retired, closed or temporarily leaving connections cannot publish character-global equipment qualification.
Their recovery/stat workers stop on retirement; a failed transfer can resume a temporarily leaving connection.
Queued ES publication checks lifecycle inside the send gate before reading character sources.
See [character stat lifecycle](../dev/character-stat-lifecycle.md) for the regression and native evidence.

### S→C 0xae — instance list

Class `0x1435e7900`, write `0x1421a8c70`, dispatcher case 0x2e → listeners at +0x6cf0. This opens the
InstanceChooserWindow ("Instance Manager"). Layout: `u16 area HASH16, u8 (+0x14), u8 n`, then n entries. Each entry is
`raw u64 LE, u32 BE, u8, u8 m + m × wstr`.

What the window shows (live):

| Field | Column |
|---|---|
| u64 | "Created": Unix seconds, shown in local time. Sending the instance id 2 showed "01 January 1970, 03:00:02". |
| u32 | "Time Left": seconds |
| names | "Players"; an empty list shows "None" |
| u8 | unknown (probably "Realm", which shows "-") |

The "New" row is always there. Its text ("Non-hideout instances stay open for 8-15 minutes") comes from the client.

### C→S 0xaf — chooser pick (3 bytes)

`u8 row`: 0xff = "New", otherwise the index of the row in the last 0xae. The client sends no instance id, so the Gateway
keeps the ids of the last list it sent (`ChooserList`).

## 4. Server side

- **InstanceRegistry** (`src/GameServer.Core/World/InstanceRegistry.cs`):
  - A town has one instance, with seed 1. Auth's towns are the WorldAreas rows with `IsTown` (`WorldAreaTowns`, from
    the `WorldAreas` table): the 12 act towns, Lioneye's Watch to Karui Shores. `pvpTown` is left out (PvP is not
    implemented), and without the table only Lioneye's Watch is a town. Auth logs the list at startup (`[auth] towns:`).
  - A plain click joins the character's previous live instance of the area, or creates one.
  - The chooser can join any instance or create a new one.
  - An instance with no players is kept for 6 minutes (`Lifetime`). `TimeLeft` is the full lifetime while someone is in
    it.
  - A new instance can hold the one its creator left (`transfer` with `New` and `HoldsSource`; `PendingTransfer.HoldsPrevious`
    on the Gateway, whose `InstanceStore` keeps the same rule): the held instance is not pruned before its holder, so a
    side area entered from a map keeps the map alive however long the player stays in it, and the chooser's `TimeLeft`
    for it follows the holder's. A town is never held; a transfer with an `Instance` or another character's `Owner`
    holds nothing.
  - A new instance can copy a live instance's level (`transfer` with `New` and `Seed`; `PendingTransfer.CopyOf` /
    `InstanceCopy` on the Gateway): it takes the source's composed area stats, display stats, league category, terrain
    plugin states and, without its own `Map`, its map run; `ExtraStats` are added to the area stats only (not to the
    `LevelStats` its layout is generated from), so the layout is the same. The transfer fails and the player stays when
    Auth gives no fresh non-town instance at that seed or the source has no composed area. A copy of a copy starts
    from the first source's level stats and gets only its own extras. The caller picks `Source`: a live instance of the
    transfer's `Area` in the player's league, with `Seed` its seed. Only the new instance's area and seed are checked,
    not the source's area or league, whose stats, category and map run the copy takes as they are.
- **Auth** owns the registry and issues tickets (`InstanceDirectory`, control port 127.0.0.1:20495). Control ops:
  `resolve`, `list`, `transfer` (returns the new `Ticket`), `leave`, `set_level` (`Level`: saved to the account store and
  carried by the character's next tickets). A `leave` from an older ticket of a character whose latest ticket is in the
  same instance is ignored, so re-entering the instance one is in (Instance Manager) keeps the character in it.
  `gateway_started` (no ticket) is the Gateway's first call: every player leaves every instance (`InstanceRegistry.LeaveAll`),
  so a Gateway that stopped without sending `leave` (a restart, a crash) does not keep its players' instances alive.
- **Gateway**:
  - Ctrl+click → `list` → 0xae.
  - 0xaf or a plain click → 0x2b4 (client shows `"Entering <area>"`).
  - 0x2cd → `transfer` (returns `Ticket`, `Instance`, `Created`, `Seed`) → Gateway pre-generates the destination playable
    seed and layout (`PrepareTransferArea`, cached on `InstanceState`) off the message handler and area frame while
    `"Entering <area>"` is displayed → 0x27 with the key for the new ticket (or 0x2b5 on refusal).
  - On the new connection, `resolve` gives the area and seed, and `HandleAsync` reuses the prepared instance layout so
    0x11 and 0x1d go out without regenerating during the loading screen. Layout fallback: `data/walkability/<id>_seed<seed>.bin` + `.json`.
    The player arrives next to the exit leading back to the area they left (`AreaLayout.Arrival`, `SpawnNear`'s
    nearest walkable cell 6–20 cells away). `Transfer` remembers that area per destination ticket
    (`AreaLayouts.CameFrom`, in memory); Resurrect in Town (`PendingTransfer.AtSpawn`) and logins have none and use
    the spawn: the town's fixed point, or the deepest walkable cell. One-way entries have no exit back and use a named
    entrance point (`OneWayArrivals`: Lioneye's Watch from The Twilight Strand, `entrance1`) or the spawn. Resurrect
    at Checkpoint revives next to the area's waypoint once the character has activated it (waypoints are
    checkpoints), else at the arrival point (`AreaLayout.Checkpoint`).
- **Where a login starts** (Play, login 0x0e → `InstanceDirectory.AssignStart`): next to the waypoint of the
  character's **last town**, as in the real game, which never logs a character into a combat area or at a saved
  position (a login is a connection whose ticket no move issued: `Program.TransferTickets`, `Player.LoggedIn`). This
  holds after logging out, Exit to Character Selection, a crash, a server restart, or disconnecting while dead. The
  `resolve` op records the town (`Character.LastTown`, a WorldAreas Id in `data/characters.db`) when the ticket's
  instance is a town: the Gateway resolves a ticket only once the client connects to that instance, so the town counts
  once the character is in it. `WorldAreaTowns.LoginArea` picks the area: the last town, else
  `AccountService.StartingArea`, The Twilight Strand (`1_1_1`): as in the real game, a new character washes up there,
  logs in at its start point (the `washedup` room's `default`) until it first enters a town, and reaches Lioneye's
  Watch once Hillock is dead ([12](12-quests.md) §6). `resolve` sends `LastTown` 0 until then, and the death screen
  offers only Resurrect at Checkpoint (`DeathScreenFlags` 0x04). The death screen's two buttons are separate (`Resurrect`, §7).
  Issue #4.
- Auth gives a new instance of an area the Gateway generates itself (`ServerLevelAreas`, [re/011](../re/011-level-generation.md))
  a random seed; any other area keeps seed 1, because its layout must be dumped from the client (`live.ps1 -Walkmaps`).
  `Game_RANDOM_SEEDS=0` pins every area to 1. The Coast at seed 1 is 1725×1725.
  An area the client cannot generate at seed 1 (The Crossroads, Act 6's Twilight Strand, …) gets a seed it built
  instead wherever seed 1 would be used (`ServerLevelAreas.SeedsInPlaceOfOne`, re/011 §7).
  The seed the client generates is the one the Gateway sends in 0x1d: when the port cannot generate Auth's seed, the
  Gateway sends the first of 8 replacements derived from it that it can (`ServerLevels.PlayableSeed`; the same for
  everyone in the instance, not done with `Game_SEED` or `live.ps1 -Walkmaps`).

## 5. Open

- Named entrance points for the other one-way entries ([Roadmap](../../roadmap/world.md) "One-way entries").
- The Coast's own exits (back to town, to The Mud Flats) and the exits of other areas.
- 0x2cd's layout, 0xae's u8 fields.
- After 0x153 the client's log says "Abnormal disconnect: An unexpected disconnection occurred." (nothing on screen).
  The official server probably sends a disconnect message (S→C 0x26? [10](10-chat-and-commands.md)) with a code that
  has no text before it closes; not needed for the exit to work.

## 6. Exit to character selection (C→S 0x153)

C→S 0x153 is the id alone (2 bytes). Senders: Esc → "Exit to Character Selection" (`0x140cf1a20`, then it closes the
menu with `0x140cf14e0`), the hardcore death screen's Exit (`0x140291180`), `0x14063f920`, `0x1408e4c60`,
`0x1408e4e30`; `0x1417a73a0` picks 0x153 / 0x154 / 0x155 by an index 0..2. None of them send while the instance
connection is down (instance state `+0xc3a0` = 1).

**The answer is closing the instance connection.** The Gateway logs 0x153 and leaves its read loop, which closes the
socket; the login connection stays open. What the client does then:

1. The instance disconnect (`0x1421505f0`) stores the code (`+0xc430`) and message (`+0xc438`) and sets state 1.
2. The frame update `0x140d54a00` calls `0x140d54c50` when app `+0x340` is set, else `0x140d551f0` when the instance
   (app `+0x348`, `0x1400f3740`) is. In game it is `0x140d551f0`: with state 1 it shows "Abnormal disconnect: …" only if
   the code has a message, empties the state stack and pushes stack slot `+0xb8`. It does not delete the login object
   (`0x140d54c50` does, at app `+0x358`).
3. The state stack (`0x1400f2890`) keeps the states in an array of shared pointers at `+0x48`, indexed by the state's id
   byte (`+0x209`, set by its constructor; `0x140104860` builds them all):

   | Id | Slot | Constructor | State |
   |---|---|---|---|
   | 2 | `+0x68` | `0x141529ad0` | |
   | 3 | `+0x78` | `0x140cf0b90` | |
   | 4 | `+0x88` | `0x140d53100` | in game |
   | 5 | `+0x98` | `0x14152c2b0` | |
   | 6 | `+0xa8` | `0x140cfc290` | |
   | 7 | `+0xb8` | `0x140d0c8f0` | login |
   | 8 | `+0xc8` | `0x140cf3a50` | |
   | 9 | `+0xd8` | `0x140d12170` | character select |
   | 10 | `+0xe8` | `0x140cfa2d0` | |

4. The login state's enter (`0x140d0d1c0`) creates a login object only if there is none, then pushes character select
   when the login object's state (`login+0xde8`) is 3, else the screen at `this[0xfb]` (the login form).
   `0x142145ae0` sets `+0xde8`: 2 on the handshake (0x02), 3 on a 0x04 login result of 0; `0x142144ef0` resets it to 0
   when the login connection drops.
5. Character select's enter (`0x140d13090`) sends login 0x18 and Auth answers with the character list (0x15). Play
   (login 0x0e) gets a new ticket and 0x14 as usual.

So the exit needs the login connection still logged in: if Auth has dropped it, the client lands on the login form.
Live 2026-10-18: Esc → Exit to Character Selection, then Play, twice on one login connection (0x153, close, login 0x18
→ 0x15, 0x0e → a new ticket). The closed connection runs the "Abnormal disconnect" path (§5) but the client goes
straight on to the character list.
