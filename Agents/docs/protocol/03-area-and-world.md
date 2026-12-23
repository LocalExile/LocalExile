# 03 — Area and world: 0x1d, 0x7d, 0x22, 0x21, world activation

Code: `AreaInstance`, `InstanceProtocol.EnterArea` (`Protocol/Instance/InstanceProtocol.cs`),
`InstanceEntities.SetLocalPlayer` (`Protocol/Instance/InstanceEntities.cs`). Tests: `InstanceProtocolTests`,
`InstanceEntitiesTests`.

## 1. S→C 0x1d: the instance's area

Dispatcher case 6. Class `0x1435e4c20` (0x168 bytes, ctor `0x1421a42b0`), write `0x142147f10`, read `0x142148840`.

### Wire layout (write order)

| # | Field | Object offset | Notes |
|---|---|---|---|
| 1 | u32 | +0x10 | instance id ("Client-Safe Instance ID = N", stored at instance `+0xc280`) |
| 2 | u16 | +0x14 | **area hash** (WorldAreas.HASH16). Unknown → "Instance sent world area that does not exist with hash: N" (fatal) |
| 3 | wstr | +0x30 | → `0x141fecc10` → `+0xc3b0` |
| 4 | u32 | +0x18 | **seed** |
| 5 | u8 | +0x1e | ctor default 3 → `+0xc408` |
| 6 | u8 | +0x20 | default 0 → `+0xcf30` |
| 7 | u8 | +0x1f | default 2 → `+0xc409` |
| 8 | u8 | +0x24 | default 0x23 → `+0xcf44` |
| 9 | 3 raw bytes | +0x21..+0x23 | flag bits (see below) |
| 10 | u8 | +0x1c | **level**. 0 = the area's own level (`0x140a9f850`), clamped to 1..100 |
| 11 | u8 | +0x1d | |
| 12 | u8 | +0x28 | default 0x3c → `0x142149550` |
| 13 | u16 | +0x16 | **only if** flag 0x21 bit 3: second area hash |
| 14 | vec16⟨u32⟩ | +0x68 | `0x141faa4a0` |
| 15 | vec16⟨u8⟩ | +0x80 | `PreloadGroups` row + 1 on the wire (Town 25, Hideout 21, Affliction 53); stored as 4-byte elements |
| 16 | vec8⟨u8⟩ | +0x50 | visible AchievementSetsDisplay ids → instance +0xc418 (dispatcher r13 +0xc410); Delve sends permanent set 2 to enable the shared upgrade window |
| 17 | vec16⟨u16⟩ | +0xe0 | |
| 18 | vec8⟨u8⟩ | +0x98 | only if flag 0x21 bit 7 |
| 19 | vec8⟨u8⟩ | +0xb0 | initial ruleset rows, only if flag 0x22 bit 0 |
| 20 | `0x142179c50` | +0xc8 | only if flag 0x22 bit 1 |
| 21 | varint pair lists | +0x100/+0x120/+0x138 | only if flag 0x21 bit 6 |
| 22 | vec16⟨u8⟩ | +0x150 | only if flag 0x22 bit 2 |

Flag bits read by the handler (from the 3 bytes at +0x21): 0, 1, 2, 4, 5 (inverted) → `+0xc3e5..` bytes; 0xc, 0xd, 0xe →
world setters; 3 = second area hash (`AreaState +0xc0` via `0x142149620`, Delve return area); 2 → `0x142149680`;
0xa → `0x1421495e0(+0x150)`; 0xf (byte 1 bit `0x80`) → `AreaState +0xda` via `0x142149670`: the hideout is the guild's
(`0x1421719c0`). The Decorations panel (`0x1408dc5e2`) and the editor (`0x140204fc6`) then read the guild's owned list
(0x1f4 flags 3) instead of the account's (flags 1), so a personal hideout leaves it clear. With it set in the owner's
hideout the panel showed only the decorations that need no record (live 2026-11-23).
0xe (byte 1 bit `0x40`, `0x142151044`) → world `+0xd7` via `0x142149600`: **HardMode** (Ruthless), sent for a league
whose `dataSet` is `HardMode` (`AreaInstance.HardMode`). Its readers: the level generator's league rolls take the
WorldAreaLeagueChances row at WorldAreas `+0x23e` instead of `+0x22a`, skip the Vaal side area and force the rows of
`map_hard_mode_leagues` ([re/011](../re/011-level-generation.md) §3b, so the Gateway generates with it too); the party
panel (`0x14023bbc0`) shows `PartyQuantityBonusPerAdditionalPlayerHardMode` (53, the label reads +52%) instead of
`PartyQuantityBonusPerAdditionalPlayer` (23); NPCs take NPCShopSets `ShopRuthless` (`ShopRuthlessGold` with
`map_gold_coins_enabled`, `0x141ecc150`); the Incursion room generator applies IncursionRooms' HardMode mods
(`0x141f4cfa0`); Heist generation passes it on (`0x141f45580`).

`AreaInstance.Encode()` defaults to the minimal form, with optional league stat lists, guild hideout and HardMode flags,
return area hash and extra terrain data.
`TerrainData` sets flag 0x22 bit 2 and appends a big-endian u16 byte count followed by the extra-data bytes.
The extra-data decoder (`0x141ecdad0`) has its own two-byte flags and little-endian nested records.
Its first flag byte's bit 5 selects the Delve terrain block (`0x141ecc7d0`).
Bit 3 is the Labyrinth node: u32 seed, u16 LabyrinthSectionLayout row, u8 difficulty, from which `0x1424ec930` builds
the day's layout and finds the room ([re/011](../re/011-level-generation.md), "Labyrinth pass").
Bit 1 is Ultimatum's (`0x141eccca0`). In the second flag byte, bit 0 is the terrain plugin states: u8 count, then per
plugin its TerrainPlugins `__col1` (u16), a u16 length and that many bytes (world +0x70). At generation start
`0x141eca930` creates each listed plugin with its bytes (`0x141ecab90`; "Failed to create TerrainPlugin: unknown
PluginID"), then the area's own WorldAreas `TerrainPlugin` with none unless listed (`0x141ecb130`); the Allflame
encounter's grid is the DeepwaterPlugin's (re/011 §3c4). Bit 3 is Mercenary data (`0x141ecd3a0`).
See [Delve](21-hideouts.md#delve-sulphite-and-the-crawler-live-2026-10-29) for the initial mine control.

### What the client does

Sets the area and seed, logs, and queues area generation (`0x14215bc60` → job `0x140e33630`). Live log:
```
Client-Safe Instance ID = 1
Generating level 13 area "1_1_town" with seed 1
Tile hash: 1139181677
Doodad hash: 2393431363
[SCENE] Set Source [Lioneye's Watch]
[SCENE] Static Walkability Texture: 230 x 138      (one third of the 690 x 414 grid, see §7)
```
An old real-server session in `Client/logs/Client.txt` (2026-02-13, Highgate) has the same order, followed by
"Joined guild …" and ": You have entered Highgate.".

## 2. C→S 0x7d: area generated

When generation finishes, the tick (`0x14214f1d0`, flag `+0xe1f9`) sends **0x7d** with two u32 BE hashes from world `+0x114`:
the **tile hash** (`0x142054070`) and the **doodad hash** (`0x142048e20`) that were just logged. Live: `007D 43E6886D 8EA8DD43`
(0x43E6886D = 1139181677, 0x8EA8DD43 = 2393431363). `InstanceProtocol.ReadAreaGenerated` parses both hashes; the Gateway logs
them, stores them on `Player`, and when `ServerLevels` generated the area compares `TileHash` against
`ServerLevels.Level.TileHash` (flagging `Player.LevelDesynced`, logging a warning, and notifying the player in chat on a
non-zero mismatch) before entering the area.

## 3. S→C 0x22: local player id

Dispatcher case 0xb. Class `0x1431767e8` (u32). `0x14218d910(world, id)` stores it at **`world+0x980`** and the
dispatcher copies it to instance `+0xc804`. We send `0x22 0x00001000`.

## 4. World messages are queued until the world is active

The world group's handler `0x14218ddf0` returns at once unless `world+0xb7a` is set. While the world is inactive,
world messages (0x2bb among them) go into a list at `world+0x9e0`. `0x142189fe0` (world vtable +0x1c8) is the
activation:

1. `world+0x968` = the caller (the instance client), then `0x14218fa90` and `0x141ec5900`
2. **sets `+0xb7a`, replays every queued message through `0x14218ddf0`, frees them, clears `+0xb7a`**
   and sets `+0xa00=1`, admitting later nonzero-mode frame delimiters; see
   [World message inputs](../re/projectiles/world-message-inputs.md)
3. takes the local player `world+0x970` (set while replaying 0x2bb, see [04](04-player-entity.md)) and looks up its
   **"Player" component without a null check**, then registers listeners on it

So 0x22 + 0x2bb without 0x21 is harmless: the client only queues them, which was verified live (no reaction). **0x21 is
what triggers parsing the player.** Sending 0x21 without a valid player object crashes the client.

Other writers of `+0xb7a`: `0x14218a650` (sets it, at `0x14218a690`) and a clear at `0x14218aee9`.

## 5. S→C 0x21: enter area

Dispatcher case 10. Class `0x1435e65c8` (0x80 bytes, ctor `0x1421a96b0`), write `0x1421a9710`, read `0x1421a9950`.

Targets after "→" are relative to the dispatcher's `this` (= instance client + 8).

| # | Field | Object offset |
|---|---|---|
| 1 | vec16⟨Record68⟩ | +0x10 → instance `+0xc490` |
| 2 | vec16⟨Record68⟩ | +0x28 → instance `+0xc4c0` |
| 3 | vec16⟨(u32, u32)⟩ | +0x40 → `0x140df7fc0(+0xc5b0)` |
| 4 | wstr | +0x58 → `+0xcd08` |
| 5 | 3 raw bytes | +0x78: 24 flag bits (0, 1, 2, 3, 4, 5, 9, 0xa, 0xb, 0x12, 0x14, 0x16 and more are read individually) |
| 6 | u8 | +0x7e → world vtable +0x150 |
| 7 | u8 bits | bit0 → +0x7b, bit1 → +0x7c, bit2 → +0x7d |

**Record68** (0x68 bytes, write `0x141d506b0`, probably a player/party entry): u32 +0x28, u32 +0x2c, wstr +0x08,
blob16 +0x48, u16 +0x38, 2 raw bytes +0x3d/+0x3e (flags), u16 +0x3a, u8 +0x30, u8 +0x31, u8 +0x32, u8 +0x34; then if
flags(+0x3d) & 0x20 raw u64 +0x00, & 0x10 u8 +0x3c, & 0x40 4 raw bytes +0x3f.

We send the minimal form: `0021 0000 0000 0000 0000 000000 00 00` (`InstanceProtocol.EnterArea`).

Flag bits are `byte[n >> 3] & (1 << (n & 7))` (`0x14012c1b0`). Bit 0 → session `+0xcd31` (the weapon set), bit 1 →
`+0xcd32`, **bit 2 → `+0xcd36`, "this is my own hideout"**, bit 3 → `+0xcd37`, bit 4 → `+0xcd38`. Hideout UI accepts a
personal hideout only with bit 2 (guild hideouts use world `+0xda` instead, §1): the Decorations panel's list-loaded
handler `0x1408df510` and the HUD's `0x1401ffcc0` check it, and without it the panel stays on "Loading…" after the
store's owned list (0x1f4 flags 1, [23](23-microtransactions.md) §1) arrives (live 2026-11-22). The Gateway sets it in
the character's own hideout.

### The 0x21 handler

Sets many instance flags from the 24 bits, copies the vectors, then calls **`0x14215d6d0`**:

1. world vtable +0x1c8 → **world activation** (section 4)
2. `0x1400f2740(world)` = the first local entity; `0x14013f510` = its "Player" component → instance `+0xc810`
3. class/ascendancy from the player's byte `+0x158`: `bVar2 & 0x1f` = Characters.dat row, `(bVar2>>5&1)<<2 | bVar2>>6`
   = ascendancy, 7 = none
4. binds the player to the instance, sets **state 3**, notifies listeners (`+0x978`), which builds the in-game UI (the
   UI needs inventories and passive slots: [05](05-inventories-and-ui.md))

### Entering batch order and gating

- **0x0018** BackendErrors EnteredArea comes in the entering batch before the local 0x02bb create; the post-create
  Visited-* quest flag update and first-entry NPC audio stay after it.
- **0x01a0** MonstersRemaining is sent only in combat/map areas, never towns, hideouts or non-combat hubs; counts above
  50 clamp to the **51** "More than 50 monsters remain" sentinel (`InstanceProtocol.MonstersRemainingMoreThan50`).
- **0x0021** personal merchant tab descriptors are supplied only on the character's own hideout; towns, combat maps
  and visited hideouts send none (their shop tabs stay on manager 1).
- **0x0231** PartyModifiers is published on every initial area entry, solo included as `(100, 1, 0)`, without a
  party-change chat line.
- **v4** preload lists carry the eligible Archnemesis mod hashes for the area level (retaining the eligible Pantheon
  touched superset so preloads stay aligned with `MapPantheonMods`).
- **Rulesets row 17** (`HideoutRules`) is in every hideout's initial 0x001d ruleset list; see [21](21-hideouts.md).
- **S→C 0x008f** map device portal header carries kind, per-run seed, remaining uses and capacity; see
  [21](21-hideouts.md).

## 6. Spatial index (where a bad position crashes)

Positioned objects are bucketed by 23×23-grid-unit tiles: `0x141d87640` computes `(x/23, y/23)` and inserts into
`buckets[ty * width + tx]` (0x38-byte buckets at `+0x28`, width at `+0x18`) with `0x141d7fb50`, with **no bounds
check**. A garbage or out-of-area position becomes a wild write. This was the first crash in
[06](06-debugging-log.md).

## 7. Area size, walkability and the spawn position

Positions are in grid units of the area's terrain grid. The log line "Static Walkability Texture: 230 x 138" is a
**one-third** downsample: `0x1410dff50` builds it as `(w+2)/3 × (h+2)/3` from a terrain provider (`param_2`, vtable
`+0x50` returns `{i32 w, i32 h, vector a, vector b}`). For Lioneye's Watch (1_1_town, seed 1) the grid is **690 × 414**
(30 × 18 tiles of 23).

`scripts/re/frida/dump-walkability.js` hooks `0x1410e00bd` (right after that call) and writes both vectors (1 byte per
cell) to `Tools/re/out/walk-{a,b}.bin`. Layer **a** is a distance-from-edge field: 5 inside (13 039 cells, bbox x 124–387,
y 121–309), falling to 1 at the boundary, 0 = blocked. The client walks on 2 and 3; the movement estimator treats ≥ 2 as
walkable ([07](07-latency-visibility-movement.md) §5). Layer b is mostly 5 outside the town (probably a different mask, unused).
Picture: [../re/evidence/1_1_town-walkability.png](../re/evidence/1_1_town-walkability.png).

The Gateway spawns at **(197, 261)**, the walkable cell farthest from any edge (clearance 32). The old (115, 69) was sea.
Result: [../re/evidence/2026-10-16-spawn-on-land.jpg](../re/evidence/2026-10-16-spawn-on-land.jpg) (beach, pier,
minimap marker inside the town outline). The character model is not visible yet.

## 8. S→C 0x1f: add a ruleset

`u16 0x001f, u8 Rulesets.dat row, u32` (big-endian; the factories ignore it). Instance dispatcher 0x142150ae0 case 8 calls
the instance's slot 8 (0x1415a6800), which builds the row's ruleset from the factory table and appends it to the
instance's ruleset list, unless one of that row is already there; a row without a factory logs "Failed to create
ruleset". The initial ruleset list in 0x1d is built after the level is generated and before 0x7d; retail lists its league encounters there. The WorldAreas `Ruleset` column is not read. Client code finds
a ruleset in that list by its row: a Sacred Grove Extractor's label (0x140c87de0) looks up HarvestRules (row 105) once,
when it turns targetable, and the client crashes later without it (live 2026-11-18). The
HarvestRules constructor (0x14168d750) looks for the layout's `harvest_grid_anchor` point, which exists by then.

S→C 0x2c9 (the ruleset's data) and C→S 0x2ca (its actions; The Sovereign's opcodes 0-9
come from `0x14041b5d0` and its neighbours) share the layout `u16 id, u8 Rulesets row, compact-uint n, n bytes`
(Core `InstanceRulesets`; the Gateway frames 0x2ca by that length). The payload's first byte is an opcode or mode, the
rest little-endian. The sender `0x1421a1960` takes a lambda whose slot 2 writes the payload; the action `i32, i32, u8`
with `0x141689da0` is ExpeditionRules' (row 116), not row 171's.

Row 171 (ClientDeepwater, the Allflame run; `Modules/Core/Content/Deepwater/DeepwaterRuleset.cs`):

| C→S 0x2ca op | payload | sent by |
|---|---|---|
| 0 PlaceLantern | i32 x, i32 y: the cursor cell, not the snapped spot | releasing the held key (V, league action 55, `0x140d5b970`) or a left click in mode 2 (`0x14011bd20`), when the last preview was valid |
| 2 SendItemsToSurface | – | the capsule window's "Send to Surface" (`0x140427bf0`), which then closes the window |
| 3 RequestExtraction | – | the capsule window's "Call Bathysphere" (`0x140427c50`) and the HUD's leave button (`0x14044c280`) |

The Bathysphere (`ExtractionObject.ot`) is targetable only with QuestFlags 3562 DeepwaterCanExtract and `landed` 1 or 2;
`landed` 0 disables it. As 3562 goes on when a called Bathysphere lands, the server sends a Voyage's start one
(`landed` 2) `landed` 0 at the call, or it would turn usable and labelled again.

| S→C 0x2c9 mode (reader `0x141683c40`) | after the mode | client effect |
|---|---|---|
| 0 | i32 x, i32 y, u32 | appends a lantern anchor for placement; nothing found reads the u32 (the Gateway sends the lantern's id) |
| 1 | u32 a, u32 b | the Sulphur gauge, a/b in five steps (`0x1403fbe20`; the Gateway sends collected, the run's total) |
| 2 | u8 placed, u8 total | the lantern counter (`0x1403fbf10`) and the client's placement gate (placed < total, QuestFlags 3550); placed + 1 == total with total > 2 shows the final-lantern banner once |
| 3 | u8 state | 3 hides the HUD; 0 → 1 or 2 plays DeepwaterCollapseStart, 1 and 2 keep the collapse audio (`0x1403fbdb0`). The Gateway: 1 collapse, 2 first lantern out, 3 over |
| 4 | u32 count | the CollectionChest's `amount_looted` model (≤ 8/16/32/64/more) |
| 5 | – | the completion popup once (`0x1403fc330`), Valerie's ChartSuccess, VoyageSuccess or Tut_PlayerReturns line |
| 6 | – | Valerie's ChartFail line |
| 7 | – | closes the capsule window |

The preview (`0x141683660`, each frame while the key is held) snaps the cursor with `0x141fc5800`: for each mode-0
anchor (lit or not; none is ever removed) the spot exactly BaseLanternPlacementRange (115) from it towards the cursor
(float32, rounded), kept if under 60 cells from the cursor, under 100 from the player, not behind the player when 30 or
more away, and over 110 from every anchor; the nearest to the cursor wins and no other is tried. It must be walkable
(layer 0 ≥ 4, else the first walkable cell on rings 1..9, rows outer) with a clear layer-1 line from the player.
Without an anchor nothing can be placed. The module runs the same snap on the cursor cell; as its estimate of the
player trails the client's, it retries the player tests 10 cells looser when none fits and only logs the line test.

Row 172 (ClientDeepwaterHub, the deck's windows; `DeepwaterHubRuleset.cs`; op names from the lambdas' type names). There
is no op 3. Adding a chart to the Voyage board sends nothing (`0x14041c610`): the board reaches the server only in op 0.

| C→S 0x2ca op | payload | sent by |
|---|---|---|
| 0 OpenMission | u8 n, n × u8: per board slot the chart's x in inventory 104, 0xff empty; n 4 (2 × 2, slot i = cell i) or 9 | the Voyage window's "Set Forth!" (`0x14041b5d0`), only when its validator `0x141fbeda0` passes |
| 1 Open1x1Mission | – | the Chart window's "Descend" (`0x14040cea0`): needs an identified chart in 103 and room in 104 (ClientStrings 8466, 8426) |
| 2 DoCraft | u32 LE currencyInvId, u32 LE currencyItemId | Vesper's Allflame Crafting (`0x140412df0`): target item is read from inventory 105 (omitted for Changeling's Ducat); outputs go into inventory 106 and the four `GhostflameCraftingOutput` `HeistRewardDisplay` vats (`0x141eb4120`: u8 hasPrimary, u8 hasSecondary, raw Item.Payload() × present, i32 LE openAttempts; the same reader is the component's 0x2bc reader, so `InstanceEntities.RewardDisplayUpdate` changes the item or the crack in place: the crack effect shows while 0 < openAttempts < `required_open_attempts`) |
| 4 MoveStoredChart | u8 from, u8 to | a drag inside 104 (`0x140414530`) |
| 5 RotateStoredChart | u8 x in 104 | a right click on a stored chart or a board slot (`0x140413f10`, `0x14041c3b0`); the client leaves the item alone, so the server turns the chart's rotation ([13](13-items.md) §2) and resends it |
| 6 DeleteStoredChart | u8 x in 104 | `0x140419390` from a callback (a confirm, M) |
| 7 RerollBorderModifiers | – | the reroll button (`0x140419720`): shown only on a 3 × 3 board |
| 8 ConfirmEnterMission | – | Yes on mode 2's popup (`0x140dea550`) |
| 9 TakeAllLoot | – | the Loot window's Take All |

| S→C 0x2c9 mode (reader `0x141683030`) | after the mode | client effect |
|---|---|---|
| 0 | – | nothing |
| 1 | u32 cost, u8 k, k × (u16 Mods HASH16, a compact int per stat) | the next reroll's Dead Man's Sulphur cost (ClientStrings 8470, `<unmet>` when short; **0xFFFFFFFF disables the button**) and the 12 border mods, used only when k = 12, in segment order: cell x + 3y, y = 0 → mod[x], x = 2 → mod[3 + y], y = 2 → mod[8 − x], x = 0 → mod[11 − y] (`0x141fbe2d0`) |
| 2 | – | the HUD's ClientStrings 8445 popup ("will remove all items from the capsule collection inventory"); Yes sends op 8 |

The Voyage window's board side is 2 + a league quest flag test, `0x764` (`0x140417e89` → `0x14012ae40`): 1893
`Deepwater3x3VoyagesEnabled` (0-based bit `1892`, matching `NPCTalk` `dec rdx` at `0x141e7bd78`). The `Pointer` component
(`0x1435aa878`, slot 17 `0x1415daf60` → slot 20 `0x141e2fa00`) reads `u32 LE ownerObjectId` and, when `client_driven = false`,
`u8 active`, `u32 LE count`, and `count × (i32 LE x, i32 LE y)`. `DeepwaterActiveVoyageWindow` (`0x7b` kind `0x72`,
`0x140d8a8a0` → `0x141685030`) requires a loaded multi-cell `DeepwaterPlugin` (`cell_count > 1`) and crashes at `0x140d8a900`
if opened on `DeepwaterHub`. Its area level text and the validator
use (sum of chart levels / count) + 10, capped at the highest chart, 1..100; a boss room needs level ≥ 83, at most one.

S→C 0x1e is a ruleset event by name: `u16 0x001e, u32 entity BE, u16 length BE, ASCII` (reader `0x1421a44a0`); the
client passes it to every ruleset's slot 3. Row 171 acts only on `update_collection_chest` and
`trigger_npc_completion_textaudio`, which its own scripts raise, so the run sends none.

A row belongs to the areas whose client-side content uses it. Row 171 DeepwaterRules (ClientDeepwater) looks up the
`DeepwaterPlugin` terrain plugin every frame (`0x1416851b0` → `0x141685030`, which returns 0x28 when it is missing, with
no null check). Sent on The Sovereign or The Twilight Strand, the client closed about 2 s later with no log line. The
encounter areas (WorldAreas `TerrainPlugin` DeepwaterPlugin: DeepwaterEncounter, DeepwaterEncounterVoyage) always have
the plugin at world `+0xe0`, with or without the server's state (§1, extra data), so the Allflame module sends row 171
there only, after 0x7d; the client keeps it there (3.29.3d, 2026-11-18). Whether the real server did is unknown. The Sovereign takes row 172
DeepwaterHubRules alone (no per-frame code). The encounter areas take it too, and both get it before 0x21: the in-game
UI attaches its windows to the area once (`0x140dba5d0`), and the deck's Loot window (0x7b kind 0x6f, shown by
`0x140dac350` without attaching again) builds its grid over inventory 114 only if row 172 was there then
(`0x1404244b0`). Sent after 0x21 the window stayed empty (3.29.3d, 2026-11-19). The Chart, Crafting and Voyage windows (0x7b
kinds 0x67, 0x69, 0x6a) attach the same way (`0x1403feb40`, `0x14040f940`, `0x1404179e0`) and build nothing without row 172.
The capsule window attaches again when
shown (`0x140425400`), so row 171 after 0x21 is enough for it. Row 171's area type 53 checks are for the Sovereign that the plugin adds
inside an encounter as a secondary area (`0x141f32870`).

## Open

- The real player start position for each town (area data, or a real capture).
- What the 0x21 record lists and flag bits mean (party, league, PvP …).
- The remaining 0x1d fields and flags.

## Shrine objects (`Metadata/Shrines/Shrine`)

The nova daemons can play their own granted actions on an Actor. `ShrineShockNova` (1067) and
`ShrineShockNovaPlayer` (1068) both use **ShockNova** (`0xc563`), not the gem's **NewShockNova** (`0x368c`).
Its contact `0x141404c60` visits one circle: `floor(26 × radiusPercent / 100)`, reading the derived
`total_skill_area_of_effect_radius_+%_including_final` (`0x1591`) through `0x14193efd0`. No second annulus
contact is present. The standing/claimed stat sets give radii 52/19 and five/one ground patches. Sending raw
area modifiers alone leaves the native radius at 26. Ice Nova uses its ordinary expanding-ring action
([11-skills](11-skills.md)); the native daemon needs cast-time and non-pathing skill stats too.

`LesserShrine` reads the same components followed by Transitionable (one byte, live state 1) and
DiesAfterTime (no bytes). Its object size is 2 and its own `.ao` supplies the model. Its base 10-second object
lifetime comes from `TriggeredSummonLesserShrine`; the claimed row's 20-second buff is a different timer.
State 0 crashes its post-create event at `0x141df0e19`, as with the other Transitionable types
([10](10-chat-and-commands.md)); state 1 is untransitioned, not the disabled state.

Object type 9293 reads ten components, in order: Positioned, BaseEvents, Stats, Animated, Buffs, Life, ObjectMagicProperties,
Shrine, MinimapIcon, InteractionAction (Render and Targetable are in the type but not serialised). Live findings, 2026-11-12:

- **The Shrine component's key byte** is the Shrines row the client copies for the icon it draws over the object; `0xff`
  means no shrine, and the statue then keeps its model but loses the icon and the interaction. The component's next byte
  (stored at `+0x50`) changed nothing visible when written as 1.
- **`ObjectMagicProperties` bit 3 (`u16` flags `0x08`) is the identified flag.** Without it the client's target nameplate
  prints its unidentified line ("Undefined") under the shrine's name; with it the line disappears. Rarity is bits 0–2
  (0 = normal).
- **A life pool of 0 removes the target nameplate but also hover and click**: a live `Life` component is what makes the
  object targetable at all. The top-centre nameplate and its bar are that lifecycle HUD, so a clickable shrine cannot
  avoid them. Chests and strongboxes are not affected because their object types carry no `Life` component.

See also: the shrine buff is a normal `0x01c1` on a BuffDefinitions row (the Shrines row's `Player_ShrineBuffsKey` template),
and the click that claims it is C→S 0x24, answered with 0x01ab `ActionStarted`/`ActionEnded` like any walked-up object.

## Strongbox objects (`Metadata/Chests/StrongBoxes/*`)

Ventor's box has a separate quick action in 3.29.3d. The chest label (0x140cb6f60) reads
`Chests.ObjectQuickAction` from the base box. The button handler (0x140c93610) sends C→S `0x02d6`
via 0x141f99580, followed by the zero-based `WorldObjectQuickActions` row (u8, LockPick = 0) and
the chest object id (u32 BE). Normal paid opens still use the object interaction.

A strongbox reads the Rhoa Nest's chest components plus StateMachine: Positioned, BaseEvents, Animated, Chest, Stats,
ObjectMagicProperties, InteractionAction, MinimapIcon, StateMachine (`read` 9; Render and Targetable are client-only).
`Strongbox.ot` defines the shared states `opened; started;` and, in its client block,
`on_or_create_state_opened_1 = { HideMinimapIcon(); }`: a box created with `opened` = 1 has no minimap marker.
Its `.ot` names no model (Animated `animated_object` is empty); the Chests row's `AOFiles` does, and the server
writes it in Animated. The HardMode rows (`…HardMode`) have no `.ot`: their Chests `InheritsFrom` is `Strongbox`.
`CoreLeagues` row 3 "Ambush" has no ExtraTerrainFeatures row, so the client's level generator never rolls it.
Live (2026-11-17): a box created with ObjectMagicProperties flags `0x08` (identified) shows its name alone; without
it the nameplate adds a red "Unidentified" line. A box's rarity and mods are written as a monster's (flags: rarity
bits 0–2, `0x08`, `0x20` for the explicit list; then the list; live: a rare box shows its mod lines in yellow).
Removed and created again with `opened` = 1 it shows opened with no minimap marker.
A unique box (live 2026-11-18, Strange Barrel and Redblade Cache) is its base strongbox's object with rarity 3, the
UniqueChests row's `AOFile` as the Animated model, its Words row's HASH32 as the name (flags bit 8, as a unique item),
and its UniqueChests mods in the explicit list: the nameplate shows the name in unique colour and the mod lines. A currency used on it is C→S 0x74 ([13](13-items.md)).
Its opening is the model's one clip: `Art/Models/Chests/Strongboxes/<box>.amd` declares `1 "open" once 1166`, and the
`.ao`'s client `SoundEvents` bind the model's lid sounds to it (`Small_Open`/`Small_Stop_01`, `Large_Open`/`Large_Stop`,
`Armoury_Open`/`Armoury_Stop`, `Ornate_Open`/`Ornate_Close`, `SB_Open`/`SB_Stop`, or a unique box's `Kaoms`,
`Malachais`, `Pendarus`, `Vase`+`VaseMagic`, `BaroqueVase_01`+`_02`+`BaroqueVaseMagic`, `ChestMetal`+`ChestMetalMagic`).
Live (2026-11-22): the client's own opened-flag path (Chest vtable +0xc0, `0x141e17130`) looks the clip up by name and
resolves nothing for these objects, so the server plays clip 0 with S→C 0x1b2; the Chest component has **no 0x2bc
reader** (slot 20 is `ret`), so `opened` = 1 reaches the client only in a created object, and the box is created again
opened once the clip is over (nameplate and marker gone). `Chests.ChestEffectsKey` names the `ChestEffects` row that
gives the per-rarity `…_Closed_AOFile` looping glow (no SoundEvents) and the `…_Open_AOFile` open effect, whose
`openfx` clip carries `Chests/Strongbox/Effect_$(#)`; the boxes' monster-spawn art is `MiscAnimated
SummonedMonsterEffect` (`chestsummon.ao`: `Chests/TrapTrigger/MonsterSpawn/Spawn_$(#)` and `Layer_$(#)`) and
`StrongboxCorpseExplode`'s is `MiscAnimated StrongboxExplosion` (`strongbox_explode/rig.ao`: `NewStrongBoxExplode`).
What `started` does is not verified.
The Chest flag byte's **bit 1** is the box's activated flag: the client's warning routine (`0x1415d6470`) reads it and
plays `Audio/…/Chests/TrapTrigger/Trigger_$(#).ogg` for a mod with `chest_play_warning_sound`. A closed box created
with the bit set showed no nameplate at all (live 2026-11-22), so the server sets it only on the opened object. The
`ObjectMagicProperties` component has a real 0x2bc reader (slot 17 forwards to slot 20 `0x141e7e080`), so a currency
change is sent in place and the client's nameplate and selection stay. A daemon skill's record must carry the area
level's `active_skill_area_of_effect_radius` and `total_skill_area_of_effect_radius_+%_including_final`, and its
`skill_behaviour_variation` (`GrantedEffects.SkillID`, e.g. ChestExplode's 30), or the client draws the wrong effect or
none. The daemon's action is held open for the skill's own cast time (GrantedEffects `CastTime`: Ice Nova 800 ms,
storms 900 ms, Explode 1000 ms) and ended together with the effect: ending it at once made every spell appear the
moment the box opened (live 2026-11-23). Firestorm and Lightning Storm strike while the cast still runs: the client
starts the storm 0.43 s after the action is sent (measured on 3.29.3d) and a strike falls for 0.34 s (Firestorm) or
0.27 s (Lightning Storm) by its table, so the server's first hit is 0.77 s or 0.70 s after the send, and the action ends
at its cast time beside the strikes. The Vaalsmithed Thrown Weapon and Volcanic Fissure are the exceptions: the
weapons and the first leg leave from the action's contact, half way through the cast, and the action ends when the
cast time is up, while the weapons are still flying or the legs still running. Firestorm's and Lightning Storm's
strikes are picked by the client alone (3.29.3c): one generator per cast,
seeded with the action's sequence, 2 and the daemon's object id; each strike draws its distance (square root of a
uniform draw up to radius²) and angle; the radius goes by the skill's behaviour variation (25 for these two skills;
22 for variations 1, 2 and 4, 20 for 3), scaled by the area
percents (`firestorm_base_area_of_effect_+%`, `skill_area_of_effect_+%` and not `base_skill_area_of_effect_+%`,
`skill_area_of_effect_+%_final`, `active_skill_area_of_effect_radius_+%_final`); one strike per delay up to the duration
inclusive, none behind a blocked line (`ClientStorm`; the server cuts the radius at 1000 cells). The strikes hit only
those sent the daemon's action who have not started an area move since (one that then failed drops them too, as it drops
their projectiles); the ground they leave hits everyone. Not solved (issue "Strongbox daemon spells"):
Putrifying's corpse detonation (one delayed cast, 21 cells).

The client draws the Vaalsmithed Thrown Weapon's spectral weapons and the Vaalsmithed Firestorm's meteors itself
from the daemon's action. For the weapons, the action's skill record carries one spiral's projectile count, and the
client mirrors the spiral.
One hit window on each target for all weapons of a cast is our reading of the skill's override stat.

The client draws no first leg for the Volcanic Fissure daemon by itself (3.29.3c): its path search starts at
the daemon's
cell, inside the box, and finds nothing, so at the contact it erupts there. The server sends every leg as `S→C 0x2c8`,
the first 0.1 s after the contact and the later ones also after the action has ended. The daemon's skill record carries
the number of legs sent, one `vaal_volcanic_fissure_crack_repeat_count` more than the skill's: with 6 there, the client
started all 6 legs. With no walkable way for a leg, the server sends a count of zero, which finishes the action; for the
first leg it still hits, erupts and throws the molten projectiles at the box. The legs are sent only to those sent the
daemon's action who have not started an area move since. A leg and its eruption hit, and the next leg seeks, only those
that leg was sent to (for a first leg with no way, all sent the action who have started no area move since). The molten
projectiles go to every member in the area: the server draws them.

The Allflame Lost Ruins rooms (`CoralForest_VaalRuins_01` and `_02`) each name seven `VaalTempleChest` points,
which are created as corrupted Vaal Vessels.

No client table links the Maelström Cell's wave skills to monsters.
The elemental Void Constructs stand in, chosen by name.

The Grandmaster's Trove and Corrupted Cache take their counts from `Mods`.
The equipment base of the Trove's rares is our own choice.

The Maelström Cell's `display_strongbox_drops_additional_shaper_or_elder_cards` is not applied:
the client tables give it no count, weight or card list.
