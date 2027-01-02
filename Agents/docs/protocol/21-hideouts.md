# 21. Hideouts

State of 2026-10-20: every character has its hideout unlocked and owns the Lush Hideout. `/hideout` or the World
panel's Hideout button takes the player there, next to its waypoint. The hideout has its Waypoint (travel back), its
Stash, Nessa and a map device that opens the map device window. The HUD shows the hideout Edit button. Verified live
(2026-10-20): travel, arrival, the stash, Nessa, the Edit button showing, the map device hovered, clicked and its window
opened. The map device runs maps (§5, live 2026-10-20): a map goes into its slots, Activate opens the map's area and
six portals appear around the device, each taking the player into that map once. Not done yet: the decorations,
editing, logging in to the hideout, where the player arrives in a map.
`/hideout` works only from a town, a hideout or a non-combat hub (such as The Rogue Harbour), as in retail. The client
sends typed `/hideout <name>` as the same 0x16 command 45 (robot 2026-12-10), so it is refused too; inside a hub its
argument resolves the target like 0x17a (an online character in the same league that the player may visit). Elsewhere
the client shows `BackendErrors` 333 (`0x014d`, `CantChangeToHideoutFromHere`, "You can't go to this area from here.",
S→C 0x0018). The Gateway
accepts 0x17a only while the area's waypoint object (0x2f00) is in walk-up range.

```mermaid
sequenceDiagram
    participant C as Client
    participant G as Gateway
    C->>G: 0x16 command 45 (/hideout) or 0x17a (World panel Hideout button)
    G->>C: 0x2b4 change area to the hideout (0xff63), then 0x27 (its instance, seed 1)
    G->>C: 0x2bb Player (quest flags, league quest flags, Hideouts key)
    G->>C: 0x2bb Waypoint, Stash, Nessa, map device (HideoutDoodad data), 0x1a9 wake zone
    C->>G: 0x24 on the map device
    G->>C: 0x7b kind 5 (map device window)
```

## 1. Unlocking: flags and keys

**Progression gating (2026-11-29).** Fresh accounts start with zero pre-granted quest or league quest flags. Personal
hideouts unlock account-wide across leagues via Act 2 *"Safe and Sound"* (`hideout1`, clearing `HideoutForest_Claim` in
The Dread Thicket and speaking with Helena); the 29 gameplay-discoverable templates (`UnlockMtx IS NULL`) unlock
account-wide when cleared (`Rules.HideoutClaim.cs`), while the 75 `UnlockMtx` templates become selectable in `0x1f5` once
the account has unlocked a personal hideout (`AccountHideout.cs`). `HideoutUnlocked`, `CanEditHideout`,
`HideoutJukeboxEnabled`, and `ThisIsMyHideout` are projected dynamically by `Game.PlayerQuestFlags` rather than pre-granted
in `Quests.EveryCharacter`; `UnlockedMapDevice` (350) gates the Hideout Map Device and `MapDeviceActive`; guild hideout
travel (`C→S 0x185` / `/guild`) requires guild membership (`HaveGuild` 2) and an explicitly created guild hideout
(`HaveGuildHideout` 1033).

### Campaign unlock mask required by the picker (2026-10-25; updated 2026-11-29)

S→C **0x1f6** (class 0x1435cb190, writer 0x141fa4ff0) is exactly 16 raw bytes after the
message id: bit `row` unlocks that Hideouts.dat row (LSB first, zero-based). It is separate from
0x1f5's purchased-hideout list. Dispatcher case 0x95 at 0x142158697 allocates a bit vector of
the Hideouts table's size, copies the corresponding mask bits and marks it initialized.
Without this packet the picker calls `0x1421741b0` with a null vector at session +0xcdf0;
Windows recorded access violation **0x142174267** on opening Helena's selector.
SendPlayer therefore always sends `0x1f6` before the player object in every area, carrying the
account's unlocked non-MTX rows (16 zero bytes on a fresh account before Act 2 unlock).

| What | Where | Value |
|---|---|---|
| quest flag `HideoutUnlocked` | QuestFlags row 2030, Player +0x1b8 | projected dynamically when LQF `HaveHideout` (200) is set |
| quest flag HASH32 `0x2f1b9c25` | QuestFlags row 718 (`HideoutJukeboxEnabled`) | projected dynamically in the player's own hideout (`0x1421731f0` → `0x1401ff540`) |
| quest flag `CanEditHideout` | row 2593 | projected dynamically in the player's own hideout |
| quest flag `MapDeviceActive` | row 2582 | projected in hideouts only when LQF `UnlockedMapDevice` (350) is set (outside mid-`a11q1`) |
| league quest flags `UnlockedHideouts` 3, `HaveHideout` 200, `UnlockedMapDevice` 350 | Player +0x1d0 | earned via Act 2 hideout claim / Helena creation / Act 11 Kirac (`a11q1`) |
| Hideouts keys | Player, two u16 after the 9 raw bytes (→ +0x1f8, +0x208) | personal hideout HASH16 (0 when locked); guild hideout HASH16 (0 until created) |

**League quest flags** are a set of their own, not a table: the client has their names built in, sorted, with ids
(`0x142fcb390`, 0x776 entries of {UTF-16 name, length, u32 id}; binary search `0x1423f8a70`, wrapper `0x141deb5c0`,
0x777 = unknown). They live in the Player component's **second flag set** (+0x1d0; same layout as the quest flags,
04 §4.6; update bit 0x08, `PlayerLeagueQuestFlagsUpdate`). **The client tests bit id − 1** (`0x14155f120`, and the map
device's Targetable at `0x141e6bb03`, which tested bit 349 for `UnlockedMapDevice` 350): `Quests.League.Bits`. Quest
flags (QuestFlags rows) are tested by row, without the shift. `/league_flag [<id> [off]]` (dev) sets them by id.
The ones a character sets (a trial's plaque, `/league_flag`) are saved with the account's stash of its league
(`AccountStash.LeagueQuestFlags`) and given to every character of the account in that league at login.

**How these were found:** a Frida hook on the flag-set test `0x14012ae40(set, bit)` logged each (caller, bit, result)
while hovering the map device and opening the HUD; the failing tests named the missing flags. The Player component
holds both sets (+0x1b8, +0x1d0); a copy of them sits in another object (+0x3c0 further on).

**The Hideouts keys** (reader `0x141e84300`, update bit 0x10 `0x141e85520`, `PlayerHideoutsUpdate`) are looked up by
HASH16 in Hideouts.dat (a failed lookup gives null). An update calls the component's vtable +0x130. Which UI reads
which key is not known; `/hideout_keys <a> <b>` (dev) sends both.

## 2. The hideout area and its decoration

Each Hideouts.dat row names its area (`HideoutArea`, a WorldAreas row with `IsHideout`) and its default decoration
(`HideoutFile`). The Lush Hideout: Hideouts row 0, WorldAreas `HideoutForest` (HASH16 `0xff63`, the same as its
Hideouts HASH16), found in The Dread Thicket. It is a fixed layout (one room, `forest_hideout.dgr` → `hideout.arm`,
21 × 21 tiles); the client generates it at seed 1 and reports a 253 × 253 walkability texture, a third of its 759 × 759
cells (Lioneye's Watch: 230 × 138 for 690 × 414).

A `.hideout` file is JSON (UTF-8 with BOM) whose `doodads` object **repeats keys**, one per placed doodad, named after it:

```json
"Waypoint": { "hash": 1224707366, "x": 218, "y": 335, "r": 16384, "fv": 5 }
```

| Field | Meaning |
|---|---|
| `hash` | MtxTypeGameSpecific HASH32; the HideoutDoodads row whose `MtxTypeGameSpecific` is that row gives the object type (`InheritsFrom`) and its models (`Variation_AOFiles`) |
| `x`, `y` | grid cells |
| `r` | rotation, 65536 = a full turn |
| `fv` | variation: index into `Variation_AOFiles` |

`dotnet run --project scripts/re/atlas -- Client/Content.ggpk hideouts` writes every hideout's decoration to
`data/hideouts.json` (game data, git-ignored; 103 hideouts, 14 150 doodads). The Gateway's `HideoutCatalog` resolves the
hashes. The Lush Hideout's: Stash (230, 364), Waypoint (218, 335, `waypointcore_forest.ao`), Crafting Bench (251, 351),
Map Device (449, 460; moved to (257, 283), the user's pick), lockers, the masters' spot (218..223, 325), and decorations.

**The HideoutDoodad component** (`0x141e1fbb0`) reads `u32` MtxTypeGameSpecific HASH32, `u8` variation and `u8` flag
(0 seen) **only when the object's data has +0x14e set**: never in town, always in a hideout. The Waypoint has the
component, so in a hideout it needs the 6 bytes (without them: "Buffer Underflow" on entry, live 2026-10-20).
`HideoutDoodad` record, `WaypointObject.Hideout`.

**Instances:** a private instance per character like other areas (Auth re-enters the character's live one); hideouts
always use seed 1, also where other areas get random seeds (`WorldAreaHideouts`).

## 3. Going there

| Message | Bytes | Meaning |
|---|---|---|
| C→S 0x16 command 45 | `0016 2D 0000` | `/hideout`: Commands.dat row 44 `WarpToHideout` + 1 |
| C→S 0x17a | `017A 0008 446576576974636800 002F00 00` | the World panel's Hideout button: u16 n + n bytes UTF-8 character name (whose hideout), u32 BE the waypoint object the panel was opened from, u8 (0) |

Chat `/hideout [name]` shares the same handler (`SendsGenericCommandPacket`) and emits `BackendErrors 333` (`0x014d`)
outside a non-combat hub or before town.

Both change area to the character's hideout with the waypoint arrival (`PendingTransfer.AtWaypoint`): the player
appears next to the hideout's waypoint. The hideout's waypoint opens the World panel as any other (16-waypoints.md).

## 4. Objects in the hideout

| Object | Type | Blob |
|---|---|---|
| Waypoint | `Metadata/MiscellaneousObjects/Waypoint` | as in town (16 §2) plus HideoutDoodad after Animated |
| Stash | `Metadata/MiscellaneousObjects/Stash` | as in town (18 §1); no HideoutDoodad component |
| Nessa | `Metadata/NPC/Act1/Nessa` at (256, 351) | as in town (17); the real game has no town NPCs in hideouts |
| Niko | `Metadata/NPC/League/Delve/DelveMinerHideout` at (263, 344), Nessa's right on screen | its Delve options need quest flag ThisIsMyHideout (row 717) in NPCTalk QuestFlag1; rows with 717 in QuestFlag2 are the "not my hideout" variants (verified: without it only one Talk to Niko and Sell Items show). Every character has it; it is sent only in a hideout or the Mine Encampment (`PlayerQuestFlags`). Sell Items does not depend on it: the client shows Sell only in towns and hideouts (verified live: Niko in the encampment never lists it). They also need league quest flag 68 DelveEncounterComplete: NPCTalk columns 15-18 are league quest flag ids from the client's built-in table (`0x142fcb390`, 24-byte entries of name, length, id; column 16 required, 18 refused; also 18 NikoDestroyedWall, 65 NikoCongrats, 1272 NikoOnKirac), given to every character (`Quests.League.EveryCharacter`). View Subterranean Chart: S→C 0x7b kind 0x1c (`DelveMapScreen` in the client's screen table at `0x142fd89f0`: 24-byte entries of UTF-16 name, length, 0x7b kind). The chart then asks for its data with C→S 0x23f (just the id); S→C 0x240 answers (`InstanceDelve`, layout from the schema: u32, u16, u16 n × (u16, u16, u64, u8, u32)); an empty one is sent while the fields are worked out (verified live: the chart stops loading and shows its frame, the Mine Encampment entry, the resources column and the depth bar). One entry (0, 0, 0, 0, 0) makes the client draw a whole first section of the mine (passages, azurite, armour, weapon, ring and chest nodes, darkness below): it builds the section's contents itself, so an entry stands for a section the player has (verified live 2026-10-21; the other fields are still being worked out with `/delve_chart`). Visit Mine Encampment: to `Delve_Hub` as /goto (verified live: the encampment loads). There the tile's waypoint (333, 402) is created though WorldAreas gives the area no waypoint bit (`WaypointCatalog.DelveHub`), its StateMachine "active" is sent as 1 because no 0x4c bit can light it (being tested); Niko stands at (342, 410) as the hideout row (`DelveMinerHideout`): the hub's own row shows no Sell Items. The encampment also has a stash at (322, 412) and the guild stash next to it (`StashCatalog`). The mine's mechanics are not implemented |
| Kirac | `Metadata/NPC/Epilogue/KiracHideout` at (249, 358), Nessa's left on screen | has no NPCTalk rows of his own: his options and shop are the main Kirac's (row 410, `NpcCatalog.TalkSource`); Purchase Items sells maps (`NpcShops`). Being tested |
| Map device | `Metadata/Terrain/Missions/Hideouts/Objects/StrDexIntMappingDevice` | `HideoutObject`: Positioned (stash style), Animated `00`, InteractionAction `00`, HideoutDoodad, StateMachine (opening 0, active 1), MinimapIcon `00`, tasks |

The map device's `.ot`: Targetable `is_map_device = true`, `required_league_quest_flag = "UnlockedMapDevice"`;
StateMachine `define_shared_state = "opening; active;"` with `per_player_quest_flag_state_opening_1 = "MapDeviceOpening"`
and `…_active_1 = "MapDeviceActive"`. Clicking it sends C→S 0x24; the server walks there and sends **S→C 0x7b kind 0x2b** (`HideoutMapDeviceScreen` in the screen table at `0x142fd89f0`), which opens the Atlas map device with its four starting map nodes. Every hideout object (device, button, bench,
decoration) is sent with its own type's shared states and timers (`HideoutCatalog.TypeOf` / `SharedTimers`): the Djinn
devices (`Metadata/MapDevices/DjinnMapDevice/DjinnMapDevice01/DjinnMapDevice01`, `…02/…02`, `…03/…03`) have opening,
active, cooldown and one `countdown` timer, the Arcane crafting bench four timers, the Kalguuran bench and
`Hideout/DeliriumObject` one, `VaalZealotSacrificeStairs` two; a StateMachine without the type's timers ends the client with `Buffer Underflow` (#2031). Kind 5 (`MapDeviceScreen`) opens the older, non-Atlas window; it has no node selection and opens the default layout. The hideout window's slots are Inventories row 13 `Map1` (3 × 2), already registered on login.

**Atlas node selection.** A click on a node sends **C→S 0x00e7** (5 bytes: u16 BE WorldAreas HASH16, u8 0x0d). The Gateway maps the HASH16 to an `AtlasCatalog.Layout` and stores it per character; the next generic map key opens that layout. The client refuses to activate an Atlas map unless the normal quest flag **EndGameAvailable** is set ("You do not have the required Quest State to access this area"; live 2026-10-29), so every character gets it, and every map area has it in its WorldAreas EndQuestFlags. It is also the Epilogue's gate and Kitava's Act 10 penalty (QuestStaticRewards 39), so until a character earns it (Kitava) the client gets it only in a hideout and in a map area (`Quests.EndgameOnly`, Game `PlayerQuestFlags`, like ThisIsMyHideout); there, before Kitava, the character panel shows the second −30% that the server's resistances do not count yet.

**Atlas progress (completed maps).** The client keeps three sets of the instance (constructor `0x14214b4a0`, rebuilt
with every area): +0xcff0 (WorldAreas rows), +0xd030 and +0xd070 (AtlasNode rows; MSVC `unordered_set` of the row
reference, lookup `0x14077bc30`). The node state updater `0x14078c0c0` marks a node completed (+0x9cb/+0x9ce, drawn
with `AtlasMapCompletedFrame` by `0x14079a890`) when it is in +0xd070, and that opens its AtlasNode `Connections`
(live 2026-11-01: Chateau completed lit Springs and Arachnid Nest). Two messages fill them; the dispatcher's r13 is the
instance + 8, so its +0xd068 is +0xd070:

- **S→C 0x1a3** (case 0x7f `0x142157401`, read `0x1421b02e0`), the whole state: u8 → +0xc408 (Tangle / Eater of Worlds
  28-map tracker count, read by `0x1407b9ee0`), u8 → +0xc409 (Cleansing Fire / Searing Exarch 28-map tracker count),
  u8 → +0xd0f8 (Voidstone T16 quadrant mask), u8 sections, u8 count and pairs of big-endian WorldAreas HASH16 values
  (scrying connections), then by section bit: 0x1 22 bytes → +0xd030 (revealed/completed), 0x2 22 bytes → +0xd070
  (`0x14215ca00`: bit r of byte r / 8 is AtlasNode row r; rows from 170 are ignored, where Anomalies 166–181 use LQFs),
  0x4 Maven witnessed (`0x141fab1b0` → `0x14215c880`: u8 count, count × **u16 LE** `WorldAreas.HASH16` → +0xcff0),
  0x8 Memory Lines (`0x1421b03af` → +0xd0c8: u8 count, count × {u32 BE lineId, u16 BE startAtlasNodeHash16, u16 BE
  memoryLineTypeHash16, u8 stepIndex, u8 totalSteps}), 0x10 Astrolabe Shaped Regions (`0x1421c1b60` → `0x1424e58e0` →
  +0xd0e0: u8 regionCount, region × {u8 quadrant, u8 missionTypeRow, u8 nodeCount, node × {u16 BE atlasNodeHash16, u8
  modCount, mod × {u16 BE modHash16, CompactInt[]}}}). A section that is sent replaces its set.
  The quadrant renderer checks the Voidstone socket node's revealed bit before drawing the corner extension.
  Completing a connected map or socketing its Voidstone adds that socket to section 0x1.
- **S→C 0x1a4** (case 0x80 `0x1421576ac`, read `0x141f9cf90`), one node: u16 BE AtlasNode HASH16 (looked up in the
  AtlasNode table's HASH16 index), u8 → +0xc408 (Tangle count), u8 → +0xc409 (Cleansing Fire count), u8 flags.
  The node is added to +0xd030, with bit 0x2 also to +0xd070 (bonus completed), with bit 0x4 its area to +0xcff0 (Maven
  witnessed).

The Atlas Skill Points panel (`0x1409938b0`) and Kirac's shop (`0x140755a00`) count every +0xd070 node as an Atlas
Objective (size at +0xd080, out of the `AtlasNode.__col29` rows), so the server puts only `__col29` nodes (the 100
regular maps) in +0xd070; a unique or Nightmare map there showed "107/100". Unique and Nightmare Maps lines count
+0xd030 instead (`IsUniqueMap`, `__col36`), so the server's unique map points count the completed unique nodes. The
Vault Pass count (0x012a `mapCompletionCount`) sends the same `__col29` count, out of
`BattlePasses.MapCompletionCount` (100).

The Atlas module (`AtlasProgress.cs`) saves completed, bonus-completed, Maven-witnessed, Memory Line, and Shaped Region
state per character. Area entry sends one filled 0x1a3 with the 0x3d presets, before 0x21, followed by 0x1a4 replays
for saved completions past the stock masks (`row >= 170`), so the HUD is not up and does not announce them (live
2026-11-01: a filled 0x1a3 or a 0x1a4 after 0x21 listed every saved map as completed). A kill, in an AtlasNode's
Area1/Area2, of its WorldAreas `Bosses_MonsterVarietiesKeys` or of any unique monster sends 0x1a4 (flags 0x02 bonus,
0x04 witnessed) and refreshes 0x1a3 for stock nodes; for a first completion or Maven witness past the stock masks,
the server refreshes 0x1a3 (with the other past-mask 0x1a4 replays) before sending that node's 0x1a4. `/atlas_complete <one map>` sends 0x1a4 like a first completion;
`/atlas_complete all` only saves; `/atlas_reset` sends an empty 0x1a3. Method: [re/013](../re/013-atlas-progress.md).

## 5. The map device: slots, Activate, portals

```mermaid
sequenceDiagram
    participant C as Client
    participant G as Gateway
    C->>G: 0x28 / 0x2a a map into inventory 14 (row 13 Map1)
    C->>G: 0x00d8 Activate
    G->>C: 0xbf inventory 14: the slots consumed
    G->>C: 0x2bb x 6 MultiplexPortal, 0x1a9
    G->>C: 0x008f the device's portals and their area (1 s later)
    C->>G: 0x24 on a portal
    G->>C: 0x008f that portal with area 0, 0x2bd, 0x2b4 / 0x27 into the map
```

**Slots.** Inventories row 13 `Map1` (3 × 2, inventory id 14) is an ordinary grid: items go in and out with the usual
item messages (13-items.md). The server takes the ItemClasses `Map`, `MapKey` and `MapFragment` there
(`PlayerInventories.Accepts`). Area-named maps need the item **Map** component (read `0x1423fa9d0`, write
`0x1423fa920`: u8 +0x19, u8 +0x18, u8 flag, then a u32 HASH32 when the flag is set; the default is three zeros).
When the base tier is zero, send `01 tier 00` from `MapCreationInformation` if it supplies a tier. Otherwise the
client can show monster level 1 for a tier 16 legacy map.
`/item Beach Map` makes one (`MapAtlasBeach`, tier 2). Generic 3.29 maps need the **MapKey** component (read
`0x1424b5290`: u8 flags, then optional u32/u16/u8; zeros are enough because `MapKeyTierN` names the tier, and the server
sends one zero byte). `/item Map (Tier 5)` makes a tier-5 map.

**Ctrl + click into the slots** is **C→S 0x00e4** (into) or **0x00e5** (out), 12 bytes: u32 BE item id, u8 flags (bit 0
of +0x24, bit 1 of +0x26), u8 +0x28, u8 +0x29, u8 (bit 7 set: into the device; the low 7 bits are +0x27), u16 BE the open
map device object's +0x7b (0 when it has none). The writers are `0x14216e300` and `0x14216e5d0`, serializer `0x141f9eac0`;
the Ctrl + click handler `0x14030e970` picks them for any item class it finds "map-ish" (`0x140310fa6`). Both directions go
through one handler (`ItemMoves.MoveToMapDevice`), which takes the direction from where the item is.

- **A map never sends C→S 0xe8** — that is the Atlas Idol path: the handler tests the ItemClasses row 94 `AtlasRelic`
  (`cmp eax,0x5f`, `0x140310f44`) and only that class reaches it, with a u32 BE item id, then five single bytes, no byte
  swap (`0x14216e750`, serializer `0x141f9f660`); its first byte is 1 when the item is in inventory row 84
  (`ExpandedMainInventory1`), and there is no row-13 byte. (The old note read `+0x10b8` as a window check: no such field is
  used by this handler; what it tests are client UI state — a virtual at `[ui+0x10c8]`, `0x140310f63`, plus the branch
  selector `[ui+0x6c0]`/`[ui+0x658]` — which no server message sets.)
- Before these two ids were framed (`InstanceProtocol.KnownClientLength`), the click produced only an "unframed 0x00e4"
  run in the gateway log and the map had to be dragged in. Live 2026-11-15: the click now arrives as `00E4 00000295 …` and
  the map moves.

**Selection** is **C→S 0x00e6** (6 bytes, writer `0x141f9f1f0`, sender `0x14216e480`): u16 BE area HASH16 (the open
device's +0x7b), u8 slot/option (0xff when none), u8 mode (0x0d Map1). It is client-side selection only; the Gateway
accepts it only while the map device window it opened is still open in this area (within interaction range) and the area
is a known map/WorldAreas hash, logs it, and never persists or activates a run (that is 0x00e7 / 0x00d8). Note that
`HideoutMapDeviceUi` closes locally on Escape without a C→S close packet (unlike Crafting Bench `0x02b1`), so the server
clears the window on activation, walk-away, device replacement, opening another window, death, or area exit. `HideoutObject`
also accepts the zero-byte `Brackets` component (slot 17 `0x1400f1180: ret`) used by `TreeMapDevice`, `DeliriumMapDevice`,
and `VaalSerpentGodMapDevice`.

**HideoutRules** is `Rulesets.dat` row `17` (`0x11`), present in every hideout's initial 0x001d list. Its S→C 0x02c9
mode 0 payload is `u8 0, u16 LE HideoutDoodads._row, u32 LE entityId` (reader `0x1416955b0`); the 3.29 consumer
`0x1406eb330` looks the row up in `LeaderboardMapDevice.dat` for the leaderboard map device display. The
HideoutEditing module emits it on hideout entry for the placed Delirium/Ritual/Expedition map device (3.29 rows
1705/1709/1710, or the `LeaderboardMapDevice` table when present).

**Activate** is **C→S 0x00d8** (5 bytes): u16 BE target, u8 primordial boss option (`AtlasPrimordialBossOptions`: 0 none,
1 Maven, 2 Eater of Worlds, 3 Searing Exarch).
The window's button handler `0x140c284f0` sends 0x00d8 in mode 0xd (`Map1`, row 13), **C→S 0x0297** (3 bytes: u8 boss
option) in mode 0x5e (`MemoryLineMaps1`, row 94), and **C→S 0x0298** (3 bytes: u8 invitation slot 0..10) in mode 0x56
(`MavenInvitations`, row 86).
Row 94 holds the active Memory Line's next map: before UI `0x42` opens, the server puts a map of the line type's tier
(`MemoryLineType.Tier`) into its first free cell with 0xbf, and the item's map-key word names the step's WorldAreas
`HASH16`. It is crafted in place. 0x0297 checks it, its scarabs and a Divine Vessel against that area, whatever node is
selected (`GameEvents.MapItemArea`), and uses them up together. Picking the map up, displacing it, offering it in a
trade or a sale, copying it and making it unique are refused. With all four cells taken the map is not placed, and
0x0297 refuses the items without using them, also when they would open a map of their own. A refusal of 0x0297 is final
(`MapOpening.Refuse`): no other module opens something else with these items. [ESTIMATE] The map starts as a normal,
identified map without an implicit mod.
Ctrl + click sends 0x00e4 / 0x00e5 for this window as for the hideout device's, so the open window decides whether the
item moves to or from row 94 or row 13.
The server checks the slots itself (`MapDevice.Check`): only maps and map fragments, and exactly one map. Otherwise
nothing is consumed and a chat line (S→C 0x17) gives the reason. Then the slots are emptied (0xbf), the map's area
opens (Maps.dat `BaseItemTypesKey` → `Regular_WorldAreasKey`), and six portals appear around the device (where they
stand: "Map device variants" below). Fragments are consumed with the map; `An Audience With The King` (`Metadata/Items/MapFragments/RitualBossFragment`)
may also be used alone, opening the Crux of Nothingness.

Generic 3.29 maps use the **MapKey** component (read `0x1424b5290`: u8 flags, then optional u32/u16/u8; zero is enough
because `MapKeyTierN` names the tier). `/item Map (Tier 5)` makes one. `MapKeys.dat` supplies its tier and the map opens
the Atlas layout selected for the character in the native panel; `/atlas <layout id or name>` is a dev fallback. The
first starting node (Cells) is the default. The selection is saved per character and restored on login. A generic
map's area level follows its tier (`tier + 67`: tier 1 = 68, tier 16 = 83); old area-named maps keep their WorldAreas
level. The client generates the layout at the 0x1d level, so the Gateway generates it there too
(`ServerLevels.PlayableSeed` keeps the level for the seed played; re/011 §8).

**Portals** are `Metadata/MiscellaneousObjects/MultiplexPortal` (`MapPortalObject`): Positioned, BaseEvents, StateMachine,
Animated, Portal, Transitionable, MinimapIcon, InteractionAction, all read except BaseEvents (Frida
`check-components.js`: 36 bytes, nothing left). StateMachine holds PortalBase.ot's shared states (standard_portal 1,
portal, map_device_index, map_device_large). The Portal component (`0x141e30220`) reads one u8, the multiplex portal
type (`0x141e30280` stores it in the "portal" state; MultiplexPortal.ot: 1 player, 2 town, 3 map device, 4 map return).

**A portal object alone is never drawn.** **S→C 0x008f** (class `0x1435e6648`, read `0x1421a7370`; dispatcher case
0x21 → `0x14218c9e0`) lists the device's portals:

| Field | Meaning |
|---|---|
| u8 | flags: bit0 → +0x32 (a portal listed as just opened; its own render path), bit1 → +0x33 (the label's completed suffix), bit2: a u64 follows at the end |
| u8, u8 | +0x2e, +0x31 (0) |
| u32 BE | the map device object (looked up; its Functions get `on_map_portal_opened` / `on_map_portal_closed`) |
| u16 BE, u8, u8 | +0x2c, +0x2f, +0x30 (0) |
| u8 n, n × entry | `0x1421c0460`: u32 BE portal object, u16 BE area HASH16; when the area is not 0: u16 BE portal variation (MicrotransactionPortalVariations; 0 the default), u8, u8, u8 model (`0x141e30580`: 0, 1, 2 pick three built-in models), wstr (the owner's name) |

For each listed portal object the client already has, PortalClient vtable +0xb8 (`0x14161c0e0`) gives it its area, its
model and rendering, and the device runs `on_map_portal_opened` (index, object). A portal that was listed before and
is now missing or has area 0 closes (+0xc0) and runs `on_map_portal_closed`.
The header fields are populated from the active device/run: +0x2e is the device's `MapDevices._row` kind, +0x2c a
stable per-run shuffle seed (FNV over the run Guid; devices with >6 locations such as `TreeMapDevice` apply the 3.29
`TinyMt` partial Fisher-Yates shuffle at `0x14218c9e0` over that size's 12 locations), +0x2f the run's remaining uses
(`PortalsLeft`), and +0x30 the run's initial capacity (`OpenMap.MaxPortals`); uses are independent of the listed portal
count, so one-at-a-time devices list one portal with six uses. Bit 0 (just opened) is set on the first portal listing of
a new activation. Seen live:
- 0x008f in the same burst as the portals' 0x2bb reaches none of them (they are not created yet); on entering an area
  the objects also wait for the world to activate. The Gateway sends it 1 s after creating them (2 s on entry).
- The client reads its socket once per update and handles 0x008f at once, while a create waits for its world frame: a
  list that arrives in the same read as the create is handled first and lost, and the portal is never drawn, only its
  minimap icon (live 2026-11-12, a Portal Scroll's portal in a background window in the lockstep mode: 0x008f handled
  3 ms before the object was built, sent 100 ms after the create; the same list sent again later drew it). So every
  portal is listed twice: `MapPortalListMs` after its create and `MapPortalRelistMs` (600 ms) later (`Game.ListPortal`;
  the device's portals each ride on the next one's list and the last gets its own). A list sent again unchanged leaves
  the portal as it is, and one sent again with another variation restyles it, so a pick restyles a Portal Scroll's
  portal and the portal back as well as the device's.
- Type 3 (map device) gets its nametag but no model: MultiplexPortal.ot enables its rendering only `on_transition`.
  Created untransitioned and opened with S→C 0x2bc to Transitionable (component 5, u8 1), the client hung, or
  crashed with the update 2 s later; that was before 0x008f had given the portal its area. **Type 1 (player) renders**,
  so the Gateway uses it (`Game_MAP_PORTAL_TYPE` overrides).

**The label over a portal is the Portal component's own nametag** (`0x14161bb60`, vtable `0x143477000`). For the player's
own portal, slot +0xb8 (`0x14161c0e0`) calls the text getter `0x14161ca80`: `[rcx+8]` is the component, `[+0xb0]` the
WorldAreas row the entry's area HASH16 resolved to and `[+8]` its localized name; `cmp byte ptr [rax], r8b`
(`0x14161caa7`) then tests one byte of the component and, when it is set, appends `ClientStrings` row `0x1fe5`
`MapPortalsSuffixMapCompleted`, "{0} (Completed)" (`0x14161caf1`). That byte is **native message +0x33**, filled by bit 1 of this
message's flags and nothing else: the reader stores `flags & 1` at +0x32 and `(flags >> 1) & 1` at +0x33 (`0x1421a73b2`,
`0x1421a73c1`), the dispatcher's case 0x21 hands bit 1 to the handler (`0x14218ca36`, kept at world +0xb7b), and the
handler forwards it per listed portal as the 7th argument of slot +0xb8 (`0x14218cc2d`, call `0x14218cc4c`). Because it
runs +0xb8 for every listed portal on every 0x008f, a re-sent list relabels them all. **Bit 0 must stay clear** for a
plain list: it is a different byte, +0x32, and it selects the "just opened" render path. None of this is S→C
0x1a3/0x1a4, the AtlasNode masks, section 0x4 or `MapDeviceRecipes`.

So the Gateway sets bit 1 for the run whose map boss has died, and leaves it clear otherwise: before the boss dies, and
for a map its character finished on another day, the label stays plain; so do the map's own portal back and the towns.
The mark follows the exact device run and its instance, including guest kills; opening the same map again starts a
new run. Only that area’s declared terminal bosses count, including every living twin, not unrelated unique monsters. Seen live 2026-11-14 (3.29.3c): after a
map's boss died and the player returned to the hideout, the standing portals read "<area name> (已完成)" in a Chinese
client, and the logged message began `008F02 00 00` (`00` before the change).

**Portal cosmetics without the shop.** The entry's u16 is the portal's own visual, so a shop portal effect replaces the
base one rather than adding a second object: `/cosmetic portal <name or index>` (Gateway) sets a per-connection
variation — a `MicrotransactionPortalVariations` row, e.g. 6 = Black Hole Portal Effect, 291 with an AOFile of 296 —
and re-sends 0x008f for the portals already standing (and every new portal is listed with it). The choice is saved with
the character (`CharacterSaves.Save.PortalCosmetic`, null for the base effect) and loaded when the instance connects, so
it survives a relog. `/cosmetic off` puts it back to 0, the base effect, and clears the field. `CosmeticCatalog` (Cosmetics.cs) names the rows through `MtxTypeGameSpecific` → `MtxTypes`. A name need not be exact: a number (the table's Index), any piece of the
name, or the whole of it picks one, and a piece several effects share is answered with the list of them and their numbers
(`CosmeticCatalog.Matches`) instead of the first being applied — the client's chat prompt completes nothing, so the list
is the completion ([10](10-chat-and-commands.md) §4).
That the client swaps the effect on a re-sent 0x008f is what the dev command tests; a portal whose variation the client
cannot resolve is expected to fall back to the default. Seen live 2026-10-21: the swap works — variation 6 draws the
Black Hole effect on all six Beach portals, in place of the base visual and with no second object. **The orientation is
the rig's own**: Black Hole's disc lies flat by design (as in the real game), and the portal's Positioned rotation is
ignored when the client places the shop rig — 0°, 90° and 270°, and portal types 1, 2 and 4 (`/map_portal 2|4`), all
render identically. `/portal_rotation <degrees>` (dev) still rebuilds the standing portals turned by that angle
(Positioned f32, radians = degrees × π/180), which is there for a rig that does turn out misoriented. Some effects also
ship as whole portal objects (`Metadata/Effects/Microtransactions/Town_Portals/…Portal/…`, e.g. AtziriMirrorPortal:
Positioned, BaseEvents, StateMachine, Animated, Portal, Transitionable, MinimapIcon, InteractionAction, ControlZone);
the variation route above covers the ones that are effect rigs only.
A map device recipe with a `MapDeviceRecipes.MicrotransactionPortalVariation` (a `MicrotransactionPortalVariations` row; 0x8f takes that row's Index, e.g. the Domain recipes' 86 is wire 87, the Legion portal) draws its run's portals with it (live check: that the client draws it) in every entry, whoever the owner is; other runs keep the owner's cosmetic.

**The device's instance.** A hideout's instance is gone six minutes after its last player leaves
(`InstanceRegistry.Lifetime`), and the device and the portals standing at it go with it. Coming back into a new
instance of the same area, the character's open run moves to it (the old instance is no longer in Auth's list): the
portals left come up at the new device, and the map's portal back leads there rather than to an instance that is gone
(live 2026-11-18: a disconnect inside the Simulacrum after the hideout had stood empty for six minutes came back to a
device with no portals, while the map's own instance was still alive).
A click on a portal back (the map's own, or a Portal Scroll's) asks Auth's instance list first: while the instance the
portal was opened from is live the player enters it at the device, and a town's or a hideout's instance that is gone is
made again and entered at the same cell by its device (seed 1), while a map's own instance is never made again.
Before this the transfer to the gone instance was refused and the click did nothing (live 2026-11-18, the same
Simulacrum run).
The death screen's "Resurrect at Checkpoint" in a map asks that list too, for the area the map device stood in: an
instance that is gone is made again and entered by its device, instead of a refused transfer that left the dead
character in the map (live 2026-11-18, the same run).

**Taking a portal** (C→S 0x24): the player walks there, the portal is sent with area 0 in 0x008f and removed (0x2bd),
and the player changes area into the map: the first portal makes a new instance (Auth "transfer" New), the others enter
that one (`MapDevice.Entered`). The open map is kept per character in the Gateway (`MapDevice.OpenOf`; lost on a Gateway
restart), so the portals left stand at the device again when the player comes back. A new Activate replaces them.
A map's instance expires six minutes after its last player leaves (`InstanceRegistry.Lifetime`), which the run does not
see: so before a portal is spent the Gateway asks Auth's instance list, and a click on a run whose instance is gone
closes the map and its remaining portals with a chat line, instead of spending one on a transfer that cannot arrive
(live 2026-11-18: the transfer failed, the run closed, and the client kept three portals that did nothing when clicked).
`/map_portal [type] [created] [open ms] [model]` (dev) places one test portal.

**Timing and order.** The portals left come up one after another, `Game_MAP_PORTAL_GAP_MS` (150) apart; each is listed
in 0x008f `Game_MAP_PORTAL_LIST_MS` (100) after its create; on entering the hideout the first waits
`Game_MAP_PORTAL_ENTRY_MS` (1500). With a list delay of 0 each portal is drawn only by the next one's list, so the last
never is (live). The open map keeps the places left (0–5 on the ring), so the portal taken is the one missing later.

**Opening or idle.** The 0x008f handler keeps every listed entry in a world table keyed by the portal object, and stores
it even when that object does not exist yet. It calls Portal slot +0xb8 with a 4th argument "opened" (`0x14218c9e0`,
the call at `0x14218cc4c`) when the message's bit 0 is set, or the entry is new in that table, or its area, variation,
model or owner changed. With "opened" the Portal component plays its `townportalopen` clip (the Portal block key read
by `0x14161bd10` into +0x18), otherwise `townportal`, the idle loop (+0x38), unless that clip already plays. The
Transitionable state 1 we send (MultiplexPortal's `create_untransitioned`: `townportalclose` at its end) draws
nothing before the list. So a portal's first list always plays its opening, and a portal that already stands when the
player arrives is listed once **before** its create: the later lists find the same entry and leave it idle. On entry the
hideout's portals come up together this way (no gap); the portal back in a map, the portal back in a town and a
reopened town portal are listed the same way (`Game.ListStandingPortal`). An Activate and a Portal Scroll still open
theirs.

**In the map.** Every area a map opens (`MapDevice.IsMapArea`) gets a portal back next to the arrival point, listed in
0x008f with device 0 (the handler then skips the device's events but still sets the portal's area): it leads to the
hideout and is not used up. The map's monster packs are its Maps.dat `MonsterPacksKeys` (Beach: `atlas-crab1`, level
69), which no MonsterPacks row lists by area (14-monster-packs.md). Beach's boss room (`MapBeach2/Rooms/boss_1.arm`,
points `teleport1-%areaname%`, `telepad1`, `teleport2-Arena`, `telepad2`) has two `grovewall_entrance` gates that no
topology transition names: two such captured gates are paired, each teleporting the player (0x1b7) next to the other
(`AreaTransitionObject.TeleportTo`); the telepads' own cells are not in `data/room-points.json`. Nessa sells 10 Beach
Maps. Beach's walk map is a `-Walkmaps` capture (2484 × 1656; spawn the deepest cell, (459, 884)).

**Portal Scroll** (C→S 0x58, `UsePortalScroll`). Outside towns and hideouts one scroll is spent and the same portal object
opens 3 cells beside the player, listed in 0x8f with device 0. There is one per player: a new scroll closes the old portal
(0x8f with area 0, then 0x2bd) and moves it, the map's own portal back included. From a map area it leads to the hideout,
anywhere else to the character's last town (`Player.ReturnPortalTo`), at its spawn. In a town or a hideout
nothing happens and nothing is spent. Live 2026-10-21: in a map and in the acts. Not yet: the portal's other end in the
town (the way back), and the portal staying after the player leaves the area.

## Open

Helena (2026-10-25, client verification pending) is placed at (270,337), screen-right of Niko,
using `Metadata/NPC/Missions/Hideout/Helena` (NPCs row 342). Her own NPCTalk option 2,
category `SelectHideout`, requires ThisIsMyHideout and HaveHideout, already supplied in hideouts.
The handler closes dialogue with 0x84 object 0 and opens UI 0x7b kind **0x22**, argument 0
(HideoutSelectionWindow in the native screen table 0x142fd89f0; argument 1 is guild mode).
The owned-hideouts response 0x1f5 now lists the default Lush Hideout rather than an empty list.
The owned list now includes all exported personal templates, including MTX.
Selection is implemented as described below.

- The decorations (trees, tents …): `Metadata/MiscellaneousObjects/HideoutDoodad` and other types, each with its own
  component list; `HideoutObject` writes the supported ones.
- Editing: the Edit button shows; moving, placing and saving doodads (the client's messages) are not served.
- The map device: the arrival in a map without a walk map (the player can stand in the sea; `live.ps1 -Walkmaps` per
  map), the telepads' exact cells, device recipes (MapDeviceRecipes), the map's mods and area level, the map
  device type (3) portal's own model and "Map Portal" text (needs its open transition, which crashed), the window's
  u16 target and the 0x008f fields left at 0.
- Resurrect in a map → the hideout.
- Visiting other players' hideouts (0x17a names them).
- Which UI reads the second Hideouts key.

## Crafting bench placement (2026-10-25)

After spawning a hideout's guild stash, the Gateway creates the standard HideoutCraftingBench
from that hideout's existing decoration template. The original Mtx hash, variation and rotation
are preserved. Placement is relative to the guild stash: grid offset (-12,+12), with nearby
screen-left alternatives if its 5x5 footprint is blocked. It receives 0x2bb, 0x1a9 and a walk blocker.
The bench is deliberately separate from the map-device dictionary, so portal creation and map
activation still target only the map device. Towns and the Mine Encampment do not get this bench.
No generated game-data format changes are needed. Placement was confirmed in the real client.

The connection retains the bench's object id and grid position separately from map devices.
C→S 0x24 on that id walks up to the bench; movement cancelling the approach, a closed connection
or an unreachable stopping point prevents opening. Once in range, S→C 0x7b **kind 0x33, first
u32 = 0**, remaining u32s zero, opens the ordinary crafting window. The first u32 is a
CraftingBenchTypes row, **not the object's id** (row 1 selects runesmithing).

Client trace: `0x142169dd0` case 0x33 dispatches to instance +0x22f8; HUD registration
`0x140dba5d0` uses thunk `0x140dac054`, which calls virtual +0x8e0, `0x140dd8e80`.
That forwards the bench type to `0x140c3e780`, opening the window at HUD +0x880
(constructor `0x140c3b7d0`). Its item control binds to inventory row 16 in `0x140c3e340`;
the Gateway already registers this row with the other player inventories on entry.
`0x140c45a00` selects the bench's visual skin from the placed hideout decoration, falling back
to Default. UI kind 0x65 is for dynamic benches and is not the ordinary hideout bench.

The opening packet is covered by an automated test; live window opening awaits a reconnect.
Recipe unlocks and applying craft requests are implemented below.

## Ordinary bench recipes and payment (2026-10-25)

`BenchCrafting` loads all **765 active ordinary recipes** from CraftingBenchOptions, excluding
disabled and area/map-device rows. Class eligibility comes from explicit ItemClasses or the
CraftingItemClassCategories union. Exact crafted Mods.dat keys (domain 9), enchantments and
multi-currency costs come directly from the client tables. No hand-written list of craft values
is used. The recipe rows' 130 distinct RecipeIds are league quest flags: unlock tests in
0x140c4c8f0 read the local Player component +0x1d0 with flag id minus one. Every connection
publishes those flags with the player, making all active recipes available on this local server.

The craft button (0x140c408a0) sends **C→S 0x15d**, exactly four bytes. Serializer
0x141fa1d10 writes u16 message id and u16 recipe row, both big-endian. Bit 15 of the row is set
only by the window's second button (+0x308), which first shows the Tencent "Bound Currency
Crafting" confirmation (TencentBoundCurrencyCraftingConfirmationTitle); the local server ignores it. The target is the one item in Inventories row
16, StrMasterCrafting (inventory id 17). Requests are served after opening the bench in a hideout.

Ctrl + click with the bench open sends **C→S 0xe9** (7 bytes; 0x14030e970 → 0x14216e880, serializer
0x141f9f8b0): u16 id, u32 item id, then a flag byte. 0x80 is set when the clicked item is in the
player's inventory (move it onto the bench), clear when it is the bench's item (row 16, move it back);
0x40 marks an item in ExpandedMainInventory1 (row 84). The server moves the item, keeping its id, onto
the empty bench slot or into the main inventory's first free cell, and answers with two 0xbf changes;
a taken slot or a full inventory leaves it where it is. The same handler shape (0x14216e8d0,
0x14216e920, 0x14216e970) covers other crafting panels (rows 0x1b, 0x1f, 0x10 with class checks).

Supported operations: add/replace crafted prefixes and suffixes; the three-crafted-modifier
metamod and additional-crafted-mod enchantments; remove crafted mods; add/remove flask
enchantments; exact socket count and link count; non-white socket recipes; rarity reroll; and
one/three-affix rare-item rerolls. Affix slots and conflicting mod families are checked. Magic
items have one prefix/suffix slot, rare equipment three; normal items become magic when a
mod is crafted. Replacement needs no separate request: the client relabels the Craft button
"Replace" (CraftingModReplace) and sends the ordinary 0x15d (verified live: bit 15 clear). The
server removes the one crafted mod the new one conflicts with (same mod or shared family), or the
single crafted mod when the crafted-mod limit is reached, and charges only the recipe's cost. More
than one crafted mod to remove is refused (CannotReplaceMultipleModifiers); with the multimod
(limit 3) only the conflicting craft is replaced and a fourth non-conflicting craft is refused.
Fractured crafted mods are never replaced. A refused craft logs its recipe and the bench item. Unidentified,
unique, fractured and protected items are checked according to the requested operation.
Socket crafts bypass item-level socket caps but respect base capacity; occupied sockets are
never discarded. Corrupted socket crafts add the same number of Vaal Orbs as the base cost.
Mirrored items are never modified. Rare-affix rerolls preserve fractured/protected mods and
respect Cannot roll Attack/Caster via the Mods.dat TagsKeys. Random affix/rarity probabilities
use the existing server rolling model; these distributions are not reverse-engineered official odds.

`ItemMoves.CraftAtBench` validates the item and **all** currency totals before its first write,
then pays from the main inventory first and the remainder from any personal stash tabs. The
item and every payment commit in one Saves transaction. A missing currency or invalid recipe
does not spend anything; save failures roll back both sources and target. The existing stash
currency preloading on area entry feeds vendor prices, but does not suffice for the bench
affordability UI (see the balance correction below). Each payment sends inventory changes and updates the loaded stash tabs; the crafted
item is removed/re-added with the same id via 0xbf. Guild stash currency is not used.

Tests cover every recipe against supported item classes, raw-table costs/class masks/unlocks,
rolled values, confirmation and extra scouring, multiple sources/tabs/currencies, insufficient
funds, save rollback, multimod/affix caps, protected prefixes, and corrupted socket costs/gems.
After Gateway restart, client validation still requires opening the bench, crafting and checking
the wallet/item result; automated tests do not substitute for that live UI check.

### Bench affordability: personal stash balance (2026-10-25)

Live report: recipe costs stayed red despite sufficient stash currency, and no 0x15d request
was sent. The bench uses its own currency counter: 0x140c3ac00 checks cached counts at
counter +0x110; inventory filter 0x140c3b610 rejects equipment/read-only inventories and
ordinary stash kind **0x11**, while accepting currency-count kind **0x12**. Thus loading
real stash inventories for vendors did not initialize the bench's balance.

`BenchBalance` builds a client-only view of current personal stash totals for every recipe
currency, including corrupted-socket Vaal costs. It is sent before
opening the bench using 0xc0, inventory id 0xfffffe00, kind 0x12, row 26. Row 26 deliberately
does not overwrite the native manager's fixed inventory-slot lookup (0x141d65c80). The
ordinary 0x1421fb650 reader/0x1421f45a0 constructor supports this kind; no client files change.
The view includes **stash only**: the native counter already counts actual main-inventory
currency. Large totals are split into 16-bit stacks without changing their sum.

Opening again rebuilds current totals. Each successful craft and a refused request refresh
the view with 0xbf, removing old display entries before adding the new ones. Opening the
personal stash or an NPC shop clears it, avoiding duplicate counts in other windows.
Display ids are never saved, never added to real inventories, and their inventory id resolves
to neither a character row nor a stash tab; requests to move/spend those display entries
cannot touch the real wallet. Payment continues to use real stash/inventory data atomically.

Tests check the wire inventory kind/id/flags, multiple-tab totals plus main inventory without
double counting, depletion after payment, exclusion from actual inventory routing, and totals
above 65535. This is an automated/native-code verification; the corrected affordability UI
still needs a live reconnect/open/craft check.

## Selecting and retaining a personal hideout (2026-10-25)

The Choose button sends C→S **0x254**, followed by one big-endian u16: low 15 bits are the
Hideouts row index, bit 15 is guild mode. Native sender: 0x140bbbb20; serializer: 0x141fa3aa0.
Captured personal selection `0254001D` selects row 29. The Gateway frames all four bytes,
rejects unknown rows and guild requests, saves `SelectedHideout` as a stable WorldAreas Id,
updates the player's Hideouts component and uses the normal acknowledged area-transfer path.
Selecting the current template keeps the character in place.

Auth reads the shared character save on each login and enters the selected home directly;
characters without a saved choice retain last-town login. `/hideout`, world-panel travel,
map return portals and the player's hideout key all resolve the same saved choice.
Entry uses the selected template's waypoint and fixed seed 1.

`HideoutScene` recreates personal/guild stashes, crafting bench, map device, Nessa, Niko,
Helena and Kirac on the destination floor. It retains decoration appearance, translates NPC
positions relative to the new waypoint, and searches for nonoverlapping walkable footprints.
The default template supplies missing functional furniture.
Moving the installed furniture and NPCs is described below. Automated coverage checks
selection bytes, persisted choice and placement; final client verification requires selecting
a different template and reconnecting after restarting both Auth and Gateway.

### Map device variants

A map device variant (`…/MapDeviceVariants/…`, `Metadata/MapDevices/…`) placed from the panel replaces the hideout's
device and is saved per account; Delete on it goes back to the template's. Most variants are clicked through a separate
button object the server creates. `MapDevices.dat` pairs them: `MiscObject` is the button's MiscObjects row (its
`EffectVirtualPath` the type, e.g. `Metadata/MiscellaneousObjects/ScaryMapDeviceSteel`, a `MapDeviceButton` with the
bowl model), `__col4` the model socket it sits on, `__col5` its [x, y] offset from the device in cells, and
`HideoutDoodan` the device's HideoutDoodads row. A doodad's rows are its variations in `Variation_AOFiles` order
(`Hideout_Small`, CartographyDevice2.ao, has no button; `Hideout_Large` has one at [-24, 0]), unless the model names its
row: `on_attachment_chain_complete` sets `game_object.map_device_type_variation` (the Hallowed Library's four
variations are two large then two small models, rows Small then Large; generated to `hideout_device_variations`). A
doodad with one row (Sun: 4 models, Bloodlord: 6) uses it for every variation. The button moves and turns
with its device. Without the button the device has nothing to click, since its own model covers the spot (live
2026-11-22, Eldritch Reaper steel). The server's collision for a device is one circle around its model's whole hull
(`hideout_collision_radii`, also the variants'), stopped 4 cells short of the button or the nearest portal place
(the Precursors' and the small Expedition device's stand at the centre) so both stay reachable. The
Puzzle Cube (`…/MapDeviceVariants/PuzzleCubeMapDevice`, all three variants) is refused: its client script calls the
native `InteractPuzzleCube` on hover and drag, which needs grabber objects
(`Metadata/MapDevices/PuzzleCubeMapDevice/PuzzleCubeMapDeviceGrabber{,F,L,U}`) and the sub-cube state, and the client
crashes without them (live 2026-11-22).

Where a hideout device's portals stand is the device's own, turned with it. 27 device models set them in
`BaseAnimationEvents { on_game_object_set }`: `game_object.portal_spawn_locations += MakeLocation(x, y)` six times, in
grid cells from the device (Prison Hallway: two rows of three along the corridor), and optionally
`portal_spawn_orientations` in degrees in the same order ("defaults to facing away from the map device", the file's own
comment). Where the model sets none, the doodad's type .ot may, as `this.portal_spawn_locations` in
`BaseEvents { on_construction_complete }`: Zodiac Dragon (all six at (0, -25), between the model and its button), Throne
of the Ruler (Lumerius), Tor Gul, Aukuna's Agony (Djinn), World Eater and the Tree (24 places). A device that sets none
stands its portals on a ring whose radius is `MapDevices.dat` `__col2` of the variation's row: 18 for the template's
small model, 36 for its large one, up to 46 (16 without a row). Each is outside its model's hull. The generator writes
the places to `hideout_portal_spawns`. A place on unwalkable ground moves to the nearest walkable cell.

`MapDevices.dat` `__col10` set marks a device variation that opens **one portal at a time**: Atzoatl
(VaalSerpentGod), Zodiac Dragon, Champion's Podium, Relic of the Precursors, Eternal Incarceration, Disease Vector,
Archon of Rebirth, the small Expedition device, the first Divine Genesis variation and the Divine hideout's own device.
Every one of them whose model sets portal places gives all six the same place, while the variations without the flag
(the large Expedition device, the second Divine Genesis) spread theirs; Atzoatl's script turns the device to its next
gem when a portal is consumed (`on_decrease_state_open_portals_count`). So the server stands one portal at the first
place and the next one there after it is taken, `__col11` ms later (an assumption: Atzoatl 3500, Precursors 3300; at
least `Game_MAP_PORTAL_GAP_MS`). Atzoatl is the one such device that sets no place in any file. Its mesh
(VaalSnakeMapDevice/rig_5be54da3.smd, scale 2) is the tall disc behind x = -13, a round platform of radius about 16
centred near (-21, 0) at the foot of its stairs, and a small round one at (-40, 0) under the blood bowl, the button. So
its portal stands `__col2` (24) cells from the device towards its button, on the large platform (an assumption, like
the ring).

### Moving installed furniture and NPCs

The native Edit UI sends C→S **0x5b**, 15 bytes, when a selected object is dropped or rotated.
Sender `0x142166ab0` is called by editor callbacks `0x140204bf0` and `0x140204e50`.
Serializer `0x141f9a110` and reader `0x141f9a210` agree on this layout:

| Field | Encoding |
|---|---|
| Message id | u16 BE, 0x5b |
| Runtime object id | u32 BE |
| Grid x, y | two u16 BE |
| Appearance flags | u8: bit 0 mirror, bits 1-7 variation |
| Rotation in radians | raw IEEE-754 f32 bits as u32 BE |

Captured `005B0000300A010B00EA0000000000` moves object 0x300a to (267,234), rotation zero.
Previously this packet was unframed and discarded, so the editor reverted the attempted move.
It now has an explicit framing length, including when followed by another message in the same read.

The Gateway accepts registered functional objects and NPCs only in the character's selected personal hideout.
Town objects, pets, portals, unknown ids, out-of-grid/blocked terrain and nonfinite rotations are rejected.
The terrain check needs the template's captured walk map (`live.ps1 -Walkmaps`). A template without one has a
0 × 0 grid, so the server skips the cell check and relies on the native Edit UI's placement check
(`HideoutEditing.Cells`). Without that fallback every move in an uncaptured template was refused.
A move in a hideout other than the character's selected one is logged as refused, with the reason.
The Edit toggle is local client UI state; no separate server edit-mode toggle was observed.
This implementation applies translation and rotation; variation and mirroring changes are not implemented.

Save first, then update the runtime interaction coordinates, path blockers, NPC lookup and device placement.
S→C 0x1b7 moves the existing object with terrain-height marker 0x7fffffff.
S→C 0x2bc updates Positioned (component 0): LE u16 mask 8 followed by LE f32 radians.
The update reader is `0x141e33c50`; ordinary furniture/NPC edits preserve the existing object.
Map devices declare `static = true`, `object_size = 4` and `blocking = false` in CraftingBenchBase.ot;
client collision comes from their AO Hull, rather than that small Positioned footprint.
After position and rotation updates, send S→C **0x161**, followed by its unused zero object header
(u32 object id, u32, u16; all zero). World handler `0x14218ddf0` calls `0x14218be70`, which restores
the two baseline hideout walk grids saved at world +0x998, then `0x141d8bd20` reapplies all current model hulls.
A teleport, remove/recreate or HideoutDoodad component refresh alone leaves stale blocked cells in hideouts.
The object id, device state and portal list are preserved; no object recreation is needed.
The server replaces its blocker by id and restores it at the saved position on entry.
NPCs, personal/guild stashes, the crafting bench, Harvest station and Heist Locker share
`RegisterStationaryCollision` at spawn in towns and hideouts. `object-types.json` version 3 carries inherited
Positioned object_size/blocking/static/block_league_flag plus Animated's model. NPC Id aliases resolve through NPCs.dat Metadata.
When local guild storage is spawned, its block_league_flag HaveGuild (native id 2) is included in the player's
league flags through the ordinary Player component update. GuildStash's native collision predicate checks this
flag even though the local storage is per-account and no real guild membership is implemented. Disabling the
Positioned blocking flag through 0x2b2 is incorrect: it also removes the stash from blocking spatial buckets.
Blocking objects use object_size minus one (Heist Locker 2, Harvest station 7); static objects with a non-empty
default unnamed model Hull section (`Sections[0]`, matching `0x141e06e40`) also attach a rasterized distance-field
`HullMask` (`0x141d8ad70` → `0x141d8b430`, stored in `hideout_collision_hulls`) with rotation and mirroring applied.
Blocking ones keep `max(0, object_size - 1)` alongside the mask; nonblocking ones use size `-1`.
None of the 162 extracted models set `disable_rotation`; the `ServerLevels.ModelHull` fallback preserves it.
`hideout_collision_radii` likewise covers `Sections[0]` only as fallback for objects without a mask.
Interaction approaches use `max(max(0, size), StampedExtent)` (or the ceiling of the fallback circle radius).
Live 2026-12-22 (3.29.3d): moving and rotating the crafting bench re-rasterized its `HullMask` (`17x22` → `21x24` →
`23x24` → `24x25`), saved across area re-entry via `EnterAreaFixtures`, and opened stash and bench with zero snaps.
A nonblocking object has editor size -1 without a hull or fallback radius (0 with one), distinct from a blocking
object whose size is 0.
Waypoints and dropped loot remain traversable; built-in scenery remains governed by the area's terrain walk grid.
The complete stationary scene is registered before arrival collision correction, in addition to regular tick checks.
Live checks covered all nine functional hideout objects (Nessa, Niko, Helena, Kirac, both stashes, both benches
and the Heist Locker): each was moved onto the player, ejected the player, restored, and its former centre reached.
In Lioneye's Watch, native walking stopped outside Tarkleigh, Nessa, Bestel and both stashes, including the guild
stash after its normal access flag was supplied. Test placements were restored and the character returned home.
All supported NPC types also have automated metadata and collision-escape checks; other towns share this spawn path.
`hideouts.json` version 3 extracts conservative rotation-independent collision radii from native AO `walk_tri`
and `walk_circle`, including inherited AO files, for map devices, bench variants and static NPC models.
Map-device radii are about 7.236 cells for CartographyDevice2 and 30.662 for the large MTX model. The server uses
these radii plus mover clearance when routing and ejecting the player; it does not rasterize the exact triangles.
Already-open portals remain in their current positions; subsequent portals use the device's new position.

`CharacterSaves.HideoutPlacements` stores placements by WorldAreas Id and stable furniture/NPC keys.
Runtime object ids are not saved; reconnecting or restarting restores the positions for that template.
Different characters and different templates keep independent layouts.
A failed save leaves the previous placement authoritative and closes the connection through normal error handling.
Stash interaction now approaches its runtime position, including after a move in any selected hideout.

Tests cover captured framing, rotation endianness, invalid requests, persistence, save failure and scene restoration.
CollisionEscape finds the nearest clear cell against terrain, quest barriers and all stationary blockers.
It uses the player's mover clearance and ignores mobile monsters for this correction.
A successful correction invalidates the current action/channel, updates the server walk origin, sends ActionEnded
and teleports the player with terrain-height marker 0x7fffffff.
Checks run after edits and during player ticks, covering a blocked entry cell as furniture is restored.
Search is bounded to 128 cells; no teleport is sent if no safe destination exists within that search.
Regression tests cover overlapping blockers, map edges, blocked terrain, released old positions and save/reentry state.
Real-client checks moved the small map device onto the player on clear floor: the player escaped 9.434 cells,
could walk immediately, and could reach the former device centre after the device was restored.
Large-model radii, bounded path progress and save/reentry persistence have automated coverage; large-model
and wall-adjacent layouts still need separate live checks.
Real-client movement/rotation and reconnect persistence were checked for the map device, Nessa and personal stash.
The test placements were returned to their original positions afterwards.
Other registered objects share the same update path; their individual Edit UI interactions still need manual checks.

### Heist Locker

Every hideout scene includes `Metadata/MiscellaneousObjects/Heist/HeistStash_Hideout` on clear floor.
It is placed after the existing furniture/NPCs, so adding it does not change their default positions.
Its serialized components are Positioned, BaseEvents, Animated, MinimapIcon and InteractionAction.
The model is supplied by the native object type; no Stash or HideoutDoodad payload is present.
It registers a size-4 path blocker and the stable editor key `heist-locker`.
Movement/rotation updates interaction coordinates and persists with the template's other placements.

C→S 0x24 interaction approaches the locker, validates arrival, then sends S→C 0x7b kind **0x37**.
The four u32 arguments are zero; this is distinct from ordinary stash kind 1 and guild stash kind 2.
Native dispatch: `0x142169dd0` case 0x37 -> instance +0x5278 -> `LAB_140dabf28` -> HUD virtual +0xcf8.
PC handler `0x140dcc9e0` opens HUD +0x8d8 and raises HeistStashOpen.
HeistStorage1 (Inventories row 56, kind 0x24) is already included in the player's default inventories.
This change adds placement and the native window entry point; Heist storage transfers are not newly implemented.

Real-client verification sent the locker interaction and observed the native handler completing with the actual
Heist window visible (flag 0x800 at +0x1e8) and its open marker set (+0x338), while the client remained in game.
Tests cover placement across exported templates, editor restoration, native component order and the open message.

### Heist planning, rogue state, PlanningNPCs, and alert HUD

Rogue Harbour screens open via S→C `0x7b` kinds `0x34` (`HeistMission`), `0x35` (`HeistBlueprint`, arg1 = revealer row
`0` Whakano / `1` Gianna / `2` Niles or `3` Adiyah planning, arg2 = `-1`), and `0x36` (`HeistNPCInventory`, arg1 =
rogue row `0..8`). Player inventories: row `44` (`HeistContractMission`), rows `45..53` (`HeistNpcEquipment1..9`), row
`55` (`HeistBlueprintMission`), and row `56` (`HeistStorage1`). Nine `Metadata/NPC/League/Heist/PlanningNPC` entities
stand in `ops_1.arm` around the planning table with each rogue's `HeistNPCs.AOFile`. Their object type sets
`BaseEvents.client_only` and `no_serialise`. The client creates them from the room. Rogue
unlock league flags are `739..744` (`HeistNPCs.__col10`). Flag 736 records a Harbour visit.
A fresh roster starts with Karst, Tibbs and Isla. On entry to a paid regular contract, use
`HeistNPCs.HeistNPCsKey` for the sponsor and `__col11` for the minimum area level (50).
An accompanying recruit has no assigned job, fee, XP share or equipment effects.

Verified wire layouts in 3.29.3c/d `Client/Game.exe`:

- **S→C `0x027c`** (case `0xd1`, reader `0x1421b4e20`, 150 B = 2 B id + 148 B body): `u8 hasRunnableContract` (`+0x00`),
  `9 × 4 × u32 BE` rogue job XP (`+0x04..+0x93`), then trailing reveals in wire order `u8 whakano` (`+0x01`),
  `u8 niles` (`+0x03`), `u8 gianna` (`+0x02`).
- **S→C `0x023b`** (case `0xb2`, reader `0x141fa3f70`, 5 B): `u8 wingIndex`, `u8 roomTarget` (`0xff` wing, `0xfe`
  entire wing, else room index including escape routes), `u8 revealerRow`. The two wing buttons call
  `0x1404a18b0` with 0 or 1. The second uses `0x141eb1ed0` to sum each remaining reveal in order.
  `0x141eb1800` seeds the Marker price with the blueprint seed, wing and room index (255 for the wing).
- **S→C `0x0164`** (case `0x6b`, reader `0x1421aeb30`, 7 B): `u32 BE value`, `u8 kind`. Kind `2` fires instance
  `+0x4ff8` → PC HUD `+0xce8` (`0x140dcc7b0`) → `0x1404c38d0` (Heist alert bar float clamped to `[0, 1]`). Lockdown
  countdown uses S→C `0x0163` with `timerType == 8` (`0x1404c3ad0`; [30](30-hud-signals-and-timers.md) §2).
  The client counts down by itself from one packet (`0x1404c18e0`) and restarts from each new one (`0x1404c3ad0`).
  Its UI clock keeps counting during the Escape pause (checked live), so the server's deadline runs on real time.
  The deadline also passes while nobody is in the instance (Estimated; retail not checked).
- `HeistHubRules` (row 106) mode 0 lists Harbour visitors by `HeistDoodadNPCs.BetrayalTargetsKey`
  (u8 count and rows, `0x14168ff70`). Recruitment uses league flags. Mode 1 carries the signed area's u16 LE hash.
  C→S `0x00fa` (contract) and `0x00fb` (blueprint) carry a u32 BE item id, then expanded-bag and deposit bytes.
- **C→S `0x0279`** (sign contract, `3 + n` B): `u8 n`, `n × u8` rogue row (`0xff` empty).
- **C→S `0x027d`** (reveal blueprint, 5 B): `u8 wingIndex`, `u8 roomTarget`, `u8 revealerRow`.
- **C→S `0x027e`** (confirm blueprint plans, 2 B): empty payload.
- **C→S `0x027f`** (assign wing crew, `4 + n` B): `u8 wingIndex`, `u8 n`, `n × u8` rogue row (`0xff` empty).
- Heist biome `.dgr` graphs (`HeistBunker*`–`HeistMansion*`) have zero nodes and edges. Signing checks the crew
  against the contract jobs. The 3.29.3d picker accepts Karst for Lockpicking 5 before his first job level
  from XP. Use the listed rogue skill plus equipment for assignments. Adiyah collects the contract or blueprint
  and Markers on arrival after rechecking the wings, crew and slot. A partially spent Marker stack needs its
  id in both lists of `0x00bf` (remove and replace) or the old balance stays visible until the next area.
  Relist the extraction portal with `0x008f` after `0x01ef` or the client can hide it on entry.
  For revealed wings the planner charges travel per distinct rogue, hiring per job and one Ring cut.
  On Trial Run (seed 410868117), Karst’s plan cost seven Markers. The guest sees the same operation
  and pays nothing. Contraband becomes safe on extraction. Each player can earn XP once per wing.
- The `HeistPlugin` state (2373, factory `0x141d92b30`, reader `0x1424c0ff0`) starts with a little-endian seed,
  then single-byte generation format, contract row, objective row and wing count. Each wing uses the blueprint
  reader `0x1424c1bb0`. Each hired rogue and the final area have a u8 count of LE (u32 stat, i32 value) pairs.
  The third `0x001d` list (`0x142148840`, +0x138) groups compact stats by terrain record, retaining empty groups.
  A plan with zero wings fails in `0x141f44270`.
  Format 1 uses the contract or blueprint seed for room placement even when the instance seed differs.
  A failed branch retries only that wing, preserving obstacle counts and continuing its random sequence.
  Grand Heists use `0xff` for both contract and objective. Hidden wings keep their blueprint indices while
  only revealed wings get terrain records. With one revealed wing, Planned Heist matched tile hash 1278981212
  on 3.29.3d at Mansion seed 1138511438.
- `HeistContractRules` (row 107) needs S→C `0x02c9` subtype 1 with the local player's `u32 LE` entity id for
  job controls. Send the crew (subtype 0, LE ids, `0x14168e730`), clear the actor, then bind the player.
  Regular contracts use `0x015f` quest 125 with the objective's zero-based base item row as argument type 10.
  A click on a job icon or the league hotkey sends C→S `0x027a` with the target's `u32 BE` id.
  A hit on the working rogue does not stop the job: the client's `HeistLockPick` action (ctor `0x141af41c0`) adds
  2 s to its remaining time, up to the full time, in the hit callback `0x141af5d10` it puts on the rogue's Actor
  (`+0x3e8`, fired by S→C `0x1af` with hit data at `0x141e98098`), and the bar shows `lock_pick_progress` falling.
  The callback first rolls `heist_interruption_resistance_%` as the chance to lose nothing. The server makes that
  roll and sends `0x1af` only for a hit that costs time (Estimated: retail's rogue may carry the stat on the client).
  The estimated 22 s base countdown (poewiki) takes crew and contract modifiers. Further chests cost three seconds.
  Taking the target cancels the timer before the full gauge. Escape lockpicking doors take 2.5× the base
  time before job speed, unless Aplomb cancels the penalty. Five job rows expose an Aplomb stat.
- Extraction resets alert and sends `0x0277` (`0x1421b51c0`) once per committed claim. A u8 count precedes
  (rogue, job, u16 BE XP gained, level-up byte) entries. `0x01c8` lists Adiyah then the hired rogue in
  audio order (Karst row 75). The observed trailing byte is 2. The 3.29 world handler ignores it.
- **HeistContract** item component (writer `0x1424ac540`, reader `0x1424ac770`): `u32 LE` seed,
  `u8` area level, `u8` `HeistObjectives` row, `u8` job count, `u8` NPC count, `jobCount × (u8 HeistJobs row, u8 level)`,
  `npcCount × u8 HeistNPCs row`. Smuggler's Caches, Expedition and Ultimatum save one eligible job and no crew.
  `heist_contracts` in world.db weights the bases. The Atlas modifies equal starting weights for eligible jobs
  and targets [ESTIMATE]. A bare base has no playable job or objective. Adiyah's
  `EndlessHeistContracts` option (NPCTalk 2424) belongs to the separate event.

Heist finales use the arena room’s own mapboss points. The crew and arena actors are shared.
For timing, use the cast and cooldown from each granted effect and the contact events in its
`monster_contact_clips` profile. For example, Darnaw’s 5 s wave starts at 1.318 s and moves
at 2.671 s. Kurai’s execution takes 6 s. The last twin waits at 1% life only when Kurai can
perform the action. Changing stance and using its first skill in the same frame can make the
client resolve the skill against the previous weapon. Send the first action on a later frame.
Kurai's two earlier meetings use each dialogue cue's audio duration. Their clocks continue on
reload, as does the final execution. The supplied data has no server AI script. The life floor,
Nashta’s half-life charge, Tarollo’s thresholds, attack priorities, scatter and the interpretation
of Darnaw’s MoveDaemon offsets are estimates.

### Horticrafting Station (recipe browser and execution)

HideoutScene places `Metadata/MiscellaneousObjects/Harvest/CraftingSilo_Hideout` beside the ordinary bench on clear floor in every selected hideout. The object has Positioned (blocking size 8), BaseEvents, Animated, MinimapIcon and InteractionAction, with no HideoutDoodad or StateMachine payload. Its built-in Animated model is harvest_workbench.ao. The Gateway registers a blocker and handles its 0x24 interaction separately from the ordinary bench.

After walking within range, send `0x7b` kind **0x39**, four zero u32s. Native dispatcher 0x142169dd0 uses instance +0x4ef8; HUD callback LAB_140dac048 invokes virtual +0xcc0, PC 0x140dcc6d0 (window +0x8b0) / controller 0x140d8aec0 (window +0x4a8). This differs from 0x33 ordinary crafting and 0x45 Sanctum.

The native Harvest panel builds the complete recipe list from HarvestCraftOptions.dat (0x14048e2c0), with its own search/filter, current game-mode filtering and localized descriptions/costs. No ordinary bench unlock flags or server-manufactured recipe list are needed. HarvestCraftingItem (Inventories row 43, inventory id 44) is already registered with the player's defaults.

The panel's craft button sends **C→S 0x274**, exactly four bytes: u16 message id and u16 **HASH16 of the selected HarvestCraftOptions row** (for example ReforgeFire 0xa3e5). Serializer 0x141f99160 writes the two big-endian words; the PC callback is at 0x140491be2 (the second send at 0x140491ca5 is the same request). The live capture was `0274A3E5`. The target is the one item in HarvestCraftingItem; there is no item id in the request. A station craft is served only after its browser was opened in a hideout.

After a request the client sets the panel's pending flag and ignores slot/item changes until it gets **S→C 0x276**, six bytes: u16 message id, then one u32 BE whose low 16 bits (AX, stored at +10) the Harvest panel reads. `0` clears the pending craft state cleanly; a nonzero value is a 1-based `BackendErrors.dat` row that shows an error banner instead (writer `0x1421b4a50`, reader `0x1421b4acc`). The server sends this event first (0 on success), then one 0xbf replacement/consumption delta for the slot, then the payments (split between inventory and stash tabs). Without 0x276 the Craft button locks after one use (live).

`HarvestCrafting` loads all 74 rows and their exact costs: `LifeforceType` 1/2/3 is Wild/Vivid/Primal Crystallised Lifeforce (`HarvestSeedRed`/`Green`/`Blue`), plus `SacredCost` of Sacred Crystallised Lifeforce (`HarvestSeedBoss`). `ItemMoves.HarvestAtStation` validates the item and every cost before the first write, pays from the main inventory first and the rest from the personal stash, and commits the item and payments in one Saves transaction. A refusal spends nothing. Inventory/stash changes and the changed item in row 43 go out as 0xbf updates, like the ordinary bench.

Implemented recipes are `reroll_with_mod` (a rare item reforged with at least one modifier carrying the requested Tags.dat tag), `reroll_with_current_tags_affinity_multiplier` (reforge weighted by tags the current affixes share; the client's 900 / -90 is a local 10× / 0.1× weighting, not an official probability), `remove_type_and_add_type_mod` (Augment: add the tagged affix first, so an item with no open slot for one is refused, then remove one random other removable affix, never the added one), and `convert_mod` (replace a modifier's ModType group with the reversed recipe's same-tier group, for example ColdResistance → FireResistance). The last uses ModType.dat names (`ModTypeKey`), not Mods.dat ids. Corrupted, mirrored and unidentified items are refused. These four obey metamods instead of refusing them (poewiki Harvest crafting: "Harvest crafts will obey metamods"): a side locked by Prefixes/Suffixes Cannot Be Changed is kept by the reforges and Augment's removal and is never converted, and Cannot Roll Attack/Caster Modifiers filters what they add: the tag reforge and Augment read it from the item before the craft (poewiki Metamod: respected; for Augment "respected when adding, ignored when removing"), the affinity reforge only while its craft survives (poewiki: only with Suffixes Cannot Be Changed). A conversion does not apply it to the mod it makes. The influence recipes still refuse metamods, as their client validators do.

The other commands are handled too (`HarvestCrafting.Operation`): influence rerolls (`reroll_influence_types`, `reroll_with_influence_mod`), stack and set exchanges (`exchange_essences_for_other_essence_of_same_tier`, `exchange_item_in_set_for_other_item_in_set`), divination-card rerolls and gambles, corrupted-map rerolls, gem recolours and lenses, and the enchantments (`add_enchant_to_class`), including the weapon and body armour quality enchantments whose effect is in [13](13-items.md) §2. A row whose command or data the server cannot read stays unsupported and spends nothing.

Tests cover raw-row hashes/costs, a guaranteed-tag reforge, augment removal+addition, affinity shape, ModType conversion, refusal cases, split inventory/stash payment, insufficient funds, save rollback and the 0x276 result packet. Station placement, native window opening, the actual 0x274 request and repeated crafting without reopening were confirmed in the real client.

### Monster Statue (2026-11-01)

A Monster Statue is `Metadata/MiscellaneousObjects/Hideout/HideoutMonsterStatue` with the
`HideoutMonsterStatue` GameObjectTask (GameObjectTasks HASH16 42230). The task builds the actor of one
MonsterVarieties row and poses it; no living monster is created. Its 41-byte blob is:

| Component | Bytes |
|---|---|
| Positioned | x, y i32 LE, rotation f32 LE, u16, u8, u8 0x02, u8, u8 1 |
| Animated | u8 0: none, the task supplies the model |
| HideoutDoodad | u32 2905168814, variation u8, flag u8 0 |
| Inventories | u8 0, u8 0: none, no equipped items |
| tasks | u8 1, u16 42230, then the task: u16 MonsterVarieties **HASH16**, u16 scale, u8 0 (no Animated blob), u32 0 (no model override) |

The HideoutDoodad variation is the task's first u8. Its low two bits select the actor variation (0 live,
1 stone, 2 dead, 3 another stance), and a value above 3 makes the doodad take the task's model path:
**5 is the stone statue with no life bar or name label** (verified live), 6 the dead pose and 7 another
stance. The task's monster field is the row's HASH16, not its table row index (Savage Crab 40195).

`/statue <MonsterVarieties row, Id or name> [variation]` (dev, Core Commands) places that monster's statue
at the player. It defaults to variation 5 and writes the same object into the character's hideout save;
`SpawnMonsterStatues` recreates the saved statues on every area generation for the character's selected
hideout, and each gets S→C 0x1a9 and 0x1b2 (kind 0, index 0, speed 1) so the rig plays its idle.
`CharacterSaves.MonsterStatues` stores them by WorldAreas Id: x, y, rotation, HASH16, scale and variation.

The native **Monster Statue Creator** item path is DNT-gated and not used. Its confirmation panel sends
**C→S 0x0209**, 10 bytes: u16 BE 0x0209, u32 BE action 911988280, u32 BE target entity id. The native
panel only offers a dead monster (`0x1400f4bc0` checks life < 1); the server handler instead accepts a
known monster in the character's own hideout, creates its stone statue at the monster's position, removes
the monster (0x2bd) and saves the statue. Live capture: `0209 365BD638 00003040` created statue 0x3041 and
removed monster 0x3040.

### Arrival on the saved waypoint

Before serializing the player, PrepareHideoutWaypoint restores the character's saved waypoint position.
It sets the hideout spawn and movement origin to that exact cell, rather than a nearby cell or old template spawn.
This applies to login, waypoint travel and returns from other areas; moving the waypoint changes later arrivals.

### Selected encounter inputs: Simulacrum

C→S `0xd8`'s target is the selected `AtlasNode.HASH16`; Simulacrum is `0xb3a2`, node row 161.
The native encounter panel shows its recipe input independently of other items left in the device.
Live activation with a Simulacrum and three Winged Sulphite Scarabs consumed only the Simulacrum and opened six portals.
The scarabs neither modify the encounter nor need to be removed.

`MapDeviceRecipes` row 34 resolves to the abstract `AnyAfflictionEndgameArea`, which cannot be used as the actual arena.
The concrete areas are `AfflictionTown6`, `AfflictionTown4`, `AfflictionTown7`, `AfflictionTown8` and `AfflictionTown10`.
Hysteriagate loaded with native walkability and a return portal in the current client.
The initiator is the arena's `AfflictionatorActN`, inheriting
`Metadata/Terrain/Leagues/Affliction/Objects/Afflictionator.ot`, not the monster `TangmazuWild`.
Its wire components are Positioned, Animated, StateMachine, MinimapIcon, Stats, ObjectMagicProperties, InteractionAction.
The five shared states are `active`, `wave`, `hello`, `goodbye`, `play_interlude`; the local
`affliction_endgame_initiator` state selects the client's Simulacrum prompt and is not sent.
The prompt displays `wave + 1` out of 15 and reads the next wave's affixes from ObjectMagicProperties.
`active=1` hides targeting and triggers native wave speech; `goodbye=1` / `play_interlude=1` provide the farewell / resolve music.
The arena's authored initiator placement supplies the position where available.

The module now sends these native object states and a stable affix preview; shared boss skill kits supply combat.
Live Hysteriagate shows the familiar entity, native Wave 1/15 prompt and the rolled affixes.
The wave's reward types ride the initiator's ObjectMagicProperties and Stats: `AfflictionMapReward1..9`
(`AfflictionRewardMapMods`, Mods rows 23338–23346) carry `map_endgame_affliction_reward_N`, whose
`affliction_reward_type` formatter treats the stat value as 1-based (`value - 1` is the `AfflictionRewardTypes` id),
so the module sends each id incremented.

The Delirium reward HUD is driven natively by ruleset `AfflictionEndGameRules` (`Rulesets` row 103 / `0x67`, factory
`0x141764c70`, reader `0x141745400`), installed via S→C `0x1f` and updated via S→C `0x2c9` ([03](03-area-and-world.md) §8):

- **Mode `1`** (reward tiles): `u8 1`, `u8 count`, then `count` × 13-byte little-endian entries
  `{u8 type, u32 current, u32 max, u32 count}` (`0x141fbacc0` → `0x142172a00` → instance `+0xda58` → HUD listener
  `0x1403341a0`). Sending `count = 0` clears and hides the HUD when a wave ends.
- **Mode `0`** carries fog state alongside the same reward-tile stream.

Map Delirium Mirrors (`Metadata/MiscellaneousObjects/Affliction/AfflictionInitiator`, `StateMachine` `"interacted"`)
use `AfflictionEncounterRules` (`Rulesets` row 102 / `0x66`, ctor `0x141742140`, slot 8 S→C
`0x2c9` reader `0x1417442e0`) and skip/end button C→S `0x0260` (2 B, senders `0x140deb800` / `0x142172b40`):

- **Mode `0`** (snapshot): `u8 0`, `u8 active`, `u8 ended`, `f32 LE outerElapsed`, `f32 LE innerElapsed`,
  `f32 LE innerDelay` (`+inf` = `0x7f800000` from `0x14015a9b0` until dissipating), `f32 LE pauseTimer`, `u8 paused`,
  `i32 LE mirrorX`, `i32 LE mirrorY`, `u32 LE mirrorEntityId`, `u8 regionCount`, `regionCount × 28 B LE`
  (`i32 minX, minY, maxX, maxY, originX, originY, f32 distOffset`), then the `0x141fbacc0` reward-tile stream.
- **Mode `1`** (reward tiles): identical to `AfflictionEndGameRules` mode 1.
- **Mode `2`** (pause update, `0x141744680`): `u8 2`, `f32 LE pauseTimer`, `u8 paused`.
- Out-of-fog 5 s countdown uses S→C `0x0163` with `MissionTimerType.Affliction` (`7`).

In a retail 3.30 Malformation map the area header listed rulesets 102, 143, 155 and 162, and the terrain header
included the ordinary Affliction plugin (2161, state byte zero). The map also requested preload group 53 (Affliction).
A Malformation map without a Mirror omitted 53 and row 102 while retaining rulesets 143, 155 and 162.
The initial snapshot arrived before world entry with both flags clear, both elapsed times at −1.8 seconds, an infinite
inner delay, the Mirror's entity ID, and one rectangle per fog region. The Mirror's awake create followed it
before world entry. Crossing the Mirror set the first flag, followed by its interacted state update.
The finished snapshot kept that flag set, set the second flag, and cleared the reward tiles.

The client animates both normal fog edges from `AfflictionBalancePerLevel`. On a level-68 map the leading
edge slows from 150 to 44 cells per second during its first seven seconds. The trailing edge starts after
20 seconds at one cell per second and accelerates at 0.38 cells per second squared before area modifiers.
The third float remains positive infinity while both edges travel. A finite value tells the renderer to
accelerate dissipation by a factor of 2,000 after that time (`0x141fbab50`). Sending 25 at 25 seconds
made both rendered radii coincide two seconds later on Beach, while the server still considered the encounter active.

Immediately before the activation and completion snapshots, retail sent the environment update for
`LeagueAfflictionEncounter` (`Metadata/EnvironmentSettings/LeagueAfflictionEncounter.env`). Retail 3.30 uses
S→C `0xe5` and environment row 1198. In 3.29.3c/d the same environment is row 1193 and the update is
S→C `0xdf`. The writer at `0x142179c50` emits a byte count followed by a big-endian row (u16), a byte
(zero for the Mirror), and a big-endian 32-bit value. The capture contains one entry, with +2.0 on opening
and −2.0 on closing when read as floats.
This environment sets desaturation, the `Affliction12.dds` colour lookup and the `DeliriumRegular` music.
The separate `AfflictionFog` entry in `MiscAnimated` references the screen-space fog and ash attachment.
The 3.29 item table also names the Simulacrum Splinter `CurrencyAfflictionShard`. The separate Viridian
Wildwood area is `AzmeriLeagueArea` and has its own ruleset, `AzmeriRules`.

Each reward type tracks its own bar (`RewardGoal`: the wave's total progress, so a full wave pays one reward of each active type; explicit server policy) and
completed cycle count (`x`); kills advance every bar and the wave pays all counted rewards at once when it ends, at
each arena's measured `RewardSpot` (or the player's cell). The five arenas also use measured `StashSpot` and
`StarterSpot` placements. `InstanceEvents.AreaWaypoint` suppresses the arena's authored waypoint because the encounter
is entered from the map device and left through its portal. `ServerLevels.Level.TileAt` resolves the `.tdt` covering a
cell (23 × 23 cells per tile slot) so Lunacy's Watch keeps wave spawns off `AfflictionShip_v01_01.tdt`. Leftover hostile
monsters (boss summons and phased bodies, excluding friendly player minions) are cleared on wave start and completion.
`AfflictionMinionBase.ot` independently hides its models in `create_state_visible_0` / `on_state_visible_0`;
live waves were attacking and dying while their health bars floated over invisible bodies.
The `visible` shared state is 1 (server override), including the shared monster origin used for re-entry.
Updating an already-created monster from 0 to 1 also runs its native spawn effect.
Fog visual state, specialised boss behaviours and the full fifteen-wave clear remain incomplete or unverified.
GGG's [3.25 notes](https://www.pathofexile.com/forum/view-thread/3531661) establish the fifteen-wave version;
exact population, reward-tier and exclusive drop weights are server policy, not published GGG probabilities.

## Delve: sulphite and the Crawler (live 2026-10-29)

S→C `0x226` carries two BE u16 values: previous and current sulphite.
The native gauge updates its fill fraction on this event; full `0x228` state alone refreshes its values and capacity.
After a full-state capacity refresh, a `0x226` refreshes the fill; the saved balance does not change.
The HUD shows a "+N Sulphite" gain for a `0x226` whose current is not below its previous (an equal pair shows "+0"),
so a refresh sends the previous one above the balance, which shows no popup while the balance is below the u16 maximum
65,535 (the shipped capacity tops out at 65,000; at 65,535 an equal pair is still sent).
`/sulphite` sends both, so 500 with capacity 1200 targets a fill fraction of 5/12.
The paused chart does not advance the progress bar's interpolation normally.
Two identical events for an unchanged saved balance synchronize previous/target while retaining the old current value
until the next UI tick. Their two fields differ below the maximum: at 500 both carry (501, 500), at 65,535 both carry
(65,535, 65,535).
That tick raises the fill-change event and moves the numeric label to the fill edge even while paused. A third event
overwrites current too and suppresses this invalidation (0x1404304d0, 0x1418cb100). Verified with 300 -> 301 -> 300.
Area entry, chart opening and `/sulphite` synchronize this way; travelling resource changes can use single deltas.

Map deposits use `DelveMineralVein` / `DelveMineralChest`, not the ordinary Chest component. Their read order is
Positioned, InteractionAction, BaseEvents, Animated, MinimapIcon, StateMachine, Preload; the last component and
BaseEvents consume no bytes. StateMachine index 5 has `activated`, `depleted`, `attach_ring`; activated=1 hides the
native marker and disables targeting. Depleted art is a **create** callback, so later observers need that state in
the creation blob. Wild Niko's mining/rummaging clips use 0x1b2 **kind 0**, indices 2/7. Putting the clip in kind
instead leaves the speed float unread and desynchronizes the stream. `sulphite_enrage` (BuffDefinitions 2420) is
not IsRecovery: 0x1c1 carries no stat-value array despite its five GrantedStats entries.

Deposit placement, the Fumes radius (60 cells) and eight mine guards per deposit are server encounter parameters;
the exported SulphiteEnrage rows do not disclose the official daemon's radius or monster AI tuning.

- **S→C 0x228** (class `0x1435e77c0`, read `0x1421b3fe0`, dispatcher case 0xa9 at `0x1421598e8`): u8, 20 raw bytes, 14
  raw bytes. The handler builds a 34-byte record at instance `+0xd874`: the 14 bytes first, then the 20. It sets
  `+0xd896` = 0x101 and raises the event at `+0x2878`.
  - Record `+0x1e` (bytes 16..18 of the 20, little-endian) is the current Voltaxic Sulphite.
  - Raw14 `+4` is u16 chart Y and `+6` is i16 chart X (little-endian). The native recenter routine
    `0x14043ca50` reads instance `+0xd878/+0xd87a`; its initial focus comes from the preceding resource snapshot.
    Inside a mine, `0x14043eda0` instead places the current-position arrow from the terrain header's i16 X/u16 Y
    origin plus the player's native room-cell index (`0x141ea9aa0`); `0x14043ca50` uses that same path for centering.
    Resource-snapshot focus cannot correct a mine window whose cells differ from the chart route.
  - Its capacity comes from bytes 0..16 (`0x142474e60`, the upgrade levels).
  - S→C 0x226 (u16 old, u16 new) changes the current value. 0x227 (u32) changes the record's `+0xe`.
  - `InstanceDelve.DelveData` writes it.
- **The gauge** (`delve_energy_bar`, `0x14042ed20`, built with the HUD by `0x140dad910`). It is updated on area entry
  (S→C 0x21, `0x140430580`) and shown when both of these hold:
  - the area is not of kind 0x25 (`(+0xc278)+0xd0`);
  - the area's WorldAreas type (`(+0xc278)+0xb0` → `+0x1e4`, column `__col51`) is 27 (every `Delve_*` mine area), or
    the gauge's own flag `+0x2f1` is set. Only the Subterranean Chart's windows (`0x140450310`, `0x140458c80`) set it.

  Delve_Hub is type 15, so in the encampment the sulphite shows in the chart (live: 300 after `/sulphite 300`).
  Outside mines a differing-value 0x226 can show the transient HUD bar. Periodic loss-side UI hints
  (previous=balance+1, target=the real balance) retain visibility without gain popups or a server debit.
  This was verified in a Niko map across waiting and mining; ordinary equipment capacity is below u16 max.
  Wild Niko must use Positioned terrain-following height, like town NPCs; fixed world Z floats above uneven floors.
- **The Crawler**, `Metadata/Terrain/Leagues/Delve/Objects/DelveRobot`, deserializes 11 components (`read` 11; Render and
  Wheels are client-only). `DelveRobotObject` writes them:
  - Positioned, Animated (`DelveRobot.ao`) and Transitionable (state 1);
  - Stats, Buffs and Life as a monster's, with 1 life;
  - **DelveLight** (`0x1415dab80`): u32, u32 n, u8, u8; then, for a type whose `+0xa7` is set (the Crawler), a u32
    variation; then n × u32. The variation indexes `DelveRobotVariations.dat` (0 Default, 1 DelveBear) in `0x1415d9880`.
    Without it, the client read the next bytes as the index and crashed at `0x1415d9921` (live);
  - MinimapIcon, then StateMachine with the shared states `sector` and `mtx_variation`, each sent with flag 0x02.

  The roaming `DelveRobot` type has no Targetable component.
  The stationary hub Crawler instead uses the native `DelveMapViewer` interaction type with the Crawler's model:
  Positioned, BaseEvents (no bytes), Animated, Transitionable, MinimapIcon, InteractionAction, then tasks.
  Its native Targetable component uses league quest flag 68, already sent for Niko's chart access.
  Hover outlines the model and shows the localized chart label; a real mouse click sends C→S 0x24 and opens the chart
  with S→C 0x7b kind 0x1c, followed by 0x23f/0x240.
  Its MinimapIcon override is flags 1, u16 154 (`MinimapIcons.DelveRobot`); the viewer's default circle belongs to a
  stationary checkpoint, never a moving cart. Mines now use `DelveRobot` itself, whose native Wheels component
  creates and rotates the wheel meshes. Separate `DelveMapViewer` objects keep their native floor model and circle
  at the start/end; Transitionable states 2/1 distinguish completed/pending pads, and completion updates component 3 to 2.
  On successful arrival the same cart id is recreated as the stationary interactive type, with static wheel attachments:
  the real robot has no Targetable, so leaving it unchanged prevents opening the chart by clicking the parked cart.
  The account save precedes the fresh 0x240 bitmap; opening any cart/pad also resends the saved chart, then resources.
  Completion tracks the endpoint room's spawn markers inside the Crawler's 60-cell arrival light, separately from
  tunnel packs. All endpoint packs finish spawning before the alive check; a final surviving defender blocks saving,
  while tunnel stragglers do not. An already won encounter may commit while a menu pauses combat.
  A per-character instance flag retains the parked endpoint presentation across module reload or resurrection.
  C→S 0x241 includes corridor cells: native (3,2)→(4,2)→(5,2) has no checkpoint icon at (4,2).
  Treat the entire selected path as one journey to its final node; clipping it to two cells saves an invisible
  corridor checkpoint. The physical mine window runs once for that chosen destination, not once per path cell.
  Arrival parks there; a new journey needs another explicit selection.
  It is created once on each Delve_Hub entry at (408, 310), facing 90°; repeated `/delve_crawler` does not duplicate it.
  Three invisible `Metadata/NPC/Blocker` objects provide matching client/server collision along its length.
  Moving the Crawler removes the old blockers, creates the new ones and pushes the player out of collision.
  Chart opening checks the interaction action token and actual walk-up range.
  The interactive type does not inherit the robot's client-only Wheels component.
  Two PermanentServerEffect objects attach the original wheel art to `aux_L_wheel_attachment` and
  `aux_R_wheel_attachment` through Animated bit 2; an attached powered DelveLight carries the torch. Its first serialized field is an f32 radius, not an object id:
  0x1415dab80 stores it at +0x58 and 0x141e1c040 scales it for the player/depth. A zero radius leaves only the torch
  effect visible; radius 60 lights the surrounding passage (verified both stationary and moving).
  Explicit 0x1b2 clip 0 selects the rig's looping idle engine animation; the waypoint type's default clips are invalid
  for this two-clip robot rig.
  A stationary Crawler also spawns beside arrival in the initial mine section.
- **Voltaxic Generator.** `Metadata/MiscellaneousObjects/Delve/DelveCraftingBench` is the interactive console.
  Its hub.arm placement is local (337,307), rotation 0.412551, with model
  `Metadata/Terrain/Doodads/Leagues/Delve/DelveMapViewerTutorial.ao`.
  With hub room origin (69,69), size 621 and orientation 3 this becomes (376,352), rotation 5.12494.
  The large decorative machine's centre (382,370) is not the interaction point and is not walkable.
  Components: Positioned, BaseEvents, Animated, InteractionAction, MinimapIcon; object_size 5.
  The separate DelveCraftingBenchAttachment at (382,370) supplies cables and two shared equipment visual states.
  A walk-up interaction opens S→C 0x7b kind 0x1d (DelveUpgradeScreen).
  This screen is a child of the shared achievements window, not a standalone panel.
  AreaInstance's vec8 at native +0x50 supplies visible achievement set ids; Delve areas send permanent set 2.
  With an empty list, the client hides the entire TabControl, leaving a blank Challenges window even though
  league flag 68 created and selected the Delve tab.
  The real client now displays all equipment values, costs and consumable buttons; live purchases await Azurite.
  C→S 0x23e requests equipment state; 0x229 carries a BE u16 upgrade type; 0x22a carries u8 flare/dynamite and u8 count.
  Both purchase messages are four bytes including their id; the request is two bytes.
  S→C 0x228's raw20 contains Azurite at 0..3, ten upgrade levels at 6..15 and sulphite at 16..17.
  Its raw14 contains flare/dynamite counts at 8/9.
  DelveUpgrades provides costs, stat rows and limits; DelveFlares.__col6 and DelveDynamite.__col12 provide purchase prices.
  Equipment, consumables and Azurite persist in the account/league stash header, with atomic debit/update and rollback.
  Equipment stats are projected while in Delve areas; sulphite still uses the existing character save.
  Resource use, darkness damage and the machine's upgraded cable visual tiers remain future work.
- **Chart and route selection (3.29.3c).** C→S 0x241 carries u8 count followed by four BE i32 coordinates
  per point (block X/Y, cell X/Y). S→C 0x240 carries BE u32 seed, u16, u16 block count, then each block:
  BE u16 X/Y, **eight raw little-endian bitmap bytes**, u8, BE u32. The bitmap marks completed cells,
  bit `cellY*8+cellX`; marking cell (2,1) changes the first Azurite node and its connection to gold.
  Do not mark entrance (2,0): it is implicitly open, and setting its completed bit hides the native block.
  The mixed byte order is confirmed by the native writer/reader (0x1421b3c70/0x1421b3d00).
  The chart mask spreads five cells around completed cells, including across diagonal block seams. Supply all eight
  neighbours of every completed 8×8 block: missing corner blocks clip the native fade into black rectangles.
  Preview records keep a zero completed bitmap; generating their terrain must not unlock checkpoints.
  The native radius is five chart cells, not five encounter nodes; the known packet has no independent fog-radius field.
  `DelveOwner` (QuestFlags HASH32 0x52ac2d0a) is essential inside a mine: HUD handler 0x140ddc0f0
  chooses the full chart for its owner, otherwise the local terrain preview. The normal 19-byte 0x7b
  kind 0x1c opens it; 0x23f/0x240 then supplies the account's completed blocks.
  Kind 0x1c opens the chart even with its first u32 set to 0; trip entry leaves this message out.
  Only the initial entrance uses seed 1. Later journeys send fresh Mines windows with a completed origin and an
  uncompleted destination; reusing the old directional seeds 12/13/14/15 also reused the client's explored minimap.
  Keep allocated scene seeds per account, including aborted trips. The native terrain header's depth is a separate
  u16 at byte 2 after the 0x20 marker; 0x1d's area level alone does not supply it.
  Cell byte 2 holds four 2-bit portal slots (N/E/S/W), not room rotation. Opposite slots must sum to 3:
  N/E slot 1 joins S/W slot 2. Zero on both sides creates disconnected rooms despite reciprocal connection bits
  (native 0x141f2ff30). Mines generation injects the cell's DelveRooms ARM, adds boundary exits and degree-two bends,
  then stitches cell sleeves before the outer pass. Vertical seams repick the bottom tile before the top tile;
  reversing this order changes the native RNG stream. Cells with no exits use `_delve_cell_empty.dgr`, even when
  their feature byte is nonzero; ordinary-room injection there changes the RNG stream and can let the server
  accept a seed the client rejects. Other-biome passes remain unported.
  A mine without connected authored rails returns to the real hub; its copied hub subarea must never become a
  fallback Crawler spawn. Rails come from authored DelvePathNode/DelvePathEndpoint/DelveNode links in
  `data/delve-paths.json`, transformed by generated room placements; sleeves join only over walkable ground.
  S→C 0x1ba moves the body using terrain height marker 0x7fffffff, with interpolation matched to the server step.
  For facing, `0x141e35920` ignores an already locked orientation. The 0x1b9 handler calls it before changing
  the lock bit (`0x141e34313`), so send unlock first, then the new angle with lock; repeating locked angles does nothing.
  Positioned component 0's 0x2bc update (mask 8, f32) sets the departing rail segment's facing without rounded-cell jitter.
  DelveTractor/rig.ast's inverse-bind front/rear axle Y values are -50.029/+8.061: the model's nose faces +Y,
  so its angle is atan2(dx,-dy) + pi, unlike the character. Native Wheels follow actual displacement; the lamp is bone-attached.
  Powered DelveLight lamps every 30 cells carry the preceding lamp id; the native client joins and lights
  their cable. Trails belong to the current visit, not the durable checkpoint graph.
  The native `DelveRobotTrigger` uses `circles_of_virtue/aoe_circle.ao` at scale 43.
  On new-instance trips it sits about 30 cells ahead along the rail and triggers when the player steps within 10 cells
  (inside the 30-cell `delve_immunity` aura, `DelveDarkness.BaseLightRadius`; native `DelveLight.light_radius` is 60);
  in-place trips start immediately without spawning a trigger.
  The old 3.29.3c crash at `0x141df0e19` happened before `Awake = true` was set on the trigger object.
  `DelveWaypointObject_paua.ao` plays `Audio/Sound Effects/Skills/DelveLeague/RobotCart/End` at time zero
  of `Waypoint_rig` clip 0 (`activate`, 966 ms); the ordinary waypoint AO has no completion sound.
  Replacing DelveRobot with the clickable DelveMapViewer removes the robot's own light. A powered static
  DelveLight must survive that replacement; its -25% area modifier differs from the robot's +100%.
  Gradual distance-proportional sulphite payment, the custom 34→86 level curve, increasing pack/reward
  policy and whole-attempt rollback are LocalExile rules; they do not claim original-service parity.
  Biome-specific populations, encounter types, darkness and consumables remain unfinished.
  DelveMonkeyMortar adds an empty StateMachine after Projectile: its two zero counts must precede the task byte.
  Omitting them throws Buffer Underflow at 0x141e42716 (observed while Mines apes fired).
- **First mine entrance.** Delve_Hub's upper `DelveEntrance01_area_transition.ao` leads to `Delve_Main` (HASH16 64840).
  The unused lower elevator must not be paired with it as a generic local gate.
  Delve_Main receives `InstanceDelve.FirstMineTerrain()` in the area packet's extra terrain data.
  It selects a Delve terrain block: eight header bytes, with width/height in the low/high nibbles of byte 6,
  then five bytes per cell and any stat groups counted by header byte 7.
  The initial 1×2 block contains Mines biome cells: MineEntrance (feature 1) and the Azurite quest room (feature 7),
  joined north/south by bits 0x10/0x40 of each cell's biome/connections byte.
  This block was accepted by the real client's parser and generated Delve_Main seed 1 successfully.
  The native level includes a hub subarea as well as the mine rooms.
  In the Mine biome, arrival must use the mine's `delvemine_areatransition_v01_01_area_transition.ao`, not the
  copied hub gate. Outside that biome a gate the server has to add uses the hub entrance model.
  It also does so outside the start cell, or when the start cell has no node or cannot be read.
  The mine-side gate leads back to Delve_Hub; normal arrival places the character beside the matching return gate.
  Real-client checks covered hub entry, walking inside the mine and returning to the hub.
  Geometry still comes from the client's capture (`live.ps1 -Walkmaps`), not the server level generator.
  This is a fixed initial terrain block; chart-driven route selection, Crawler movement, darkness, encounters,
  Azurite rewards and persistent mine progression remain separate work.
- **Placing stationary objects (dev).** `/stash_place`, `/guild_stash_place`, `/delve_crawler` and `/wp_place`
  `<x> <y> <degrees>` move an object with S→C 0x1b7 (terrain height 0x7fffffff) and turn it with the Positioned
  rotation update, as the hideout editor does. The path blocker moves too (the waypoint has none). `/wp_place` alone
  prints the area waypoint's place. `/wp_state active <n> | bits all|none|area|<bit> | model <.ao>` recreates the
  waypoint with another StateMachine "active" or model, or sends 0x4c with the given bits (16 §4, hub waypoints).
- **League hub stashes.** The Menagerie (stash 455 480 0°, guild stash 440 480 0°, placed live 2026-10-30), the
  Forbidden Sanctum (116 160, 106 166), Kingsmarch, the Rogue Harbour and the Monastery of the Keepers (offsets from the
  arrival) get a stash and a guild stash, as the Mine Encampment does.
- **Hideout decorations, `/save_hideout`, music box and Item Display Case (3.29.3c).**
  - `C→S 0x16` command 50 (`Commands.dat` row 49 `SaveHideout` + 1) and `/save_hideout` emit `S→C 0x0213` for the
    active hideout template.
  - `S→C / C→S 0x0213` (class `0x1435ca770`, writer `0x141fa3630` → `0x141fab3f0`, reader `0x141fa36e0` → `0x141fab5f0`):
    variable length `9 + count × 11` bytes (framed up to 4096 doodads; saved custom decorations capped at 750). Layout:
    `u16 BE hideout_hash` (`Hideouts.HASH16`), `u16 BE music_hash` (`Music.HASH16`, `0` = default), `u8 environment`,
    `u16 BE count`, `count × (u32 BE MtxTypeGameSpecific.HASH32, u16 BE x, u16 BE y, u16 BE rotation, u8 fv)` where
    `fv = (variation & 0x7f) | (mirrored ? 0x80 : 0)`. Import validates owner, hideout hash match, bounds, and empty
    display cases before replacing saved decorations and repositioning functional stations.
  - `C→S 0x59` / `0x5a`, 16 bytes (writer `0x141f99e90`, both sent by the editor's placement `0x140204570`): u32 BE
    id, u16 BE x, u16 BE y, f32 BE rotation, u8 variation, u8 flags (bit 0 mirrored). **0x59** (sender `0x1421669d0`)
    names an owned record (0x1f4 flags 1: MtxTypes row + 1, [23](23-microtransactions.md) §1), **0x5a** (sender
    `0x142166a40`) the decoration's MtxTypes HASH32 itself: the panel's decorations that need no record (Bestiary's
    crates and troughs, live 2026-11-22). The MtxTypes hash is also the MtxTypeGameSpecific one, so it finds the
    HideoutDoodads row. Capped at 750 custom decorations per hideout. A pet (no HideoutDoodads row) is its Pet.dat object
    with PetAi owner 0, at its saved facing. A type the server cannot write gets a chat line instead.
  - `C→S 0x5c` (6 bytes, the generic u32 class `0x1431767e8`): the editor's Delete key (`0x140204210`, VK_DELETE) on
    the selected object, u32 BE its world object id. `C→S 0x5d` (6 bytes, `0x140916590` / `0x140915fe0`) carries the
    owned MTX **record id** (u32 BE) instead of an object id. Both reclaim a custom decoration (core stations, NPCs,
    and occupied Item Display Cases are protected); on a map device variant (or its button via `0x5c`) they bring back
    the template's device.
  - Variation updates, mirroring, and singleton stations (3.29.3c): `S→C 0x02bc` updates `HideoutDoodad` in place
    (6 bytes: `u32 LE hash`, `u8 variation`, `u8 applyModel = 1`, slot 20 `0x1415dbbe0` → `0x1415dd7a0` →
    `0x141e1fbb0`), which also applies the exported `"variation"` state without overwriting other live shared states;
    `HideoutDoodads.__col10` (`+0x5c`) overrides the variation count when positive. `Positioned` mirroring uses
    `flags0 & 1` on create (`0x141e323f0`) and in-place `S→C 0x01bf` (13 bytes, `0x141fe6e00` / `0x141e33fd0` case 7),
    sent only for objects with `HideoutDoodad`. `FixedHideoutDoodadTypes` and `HideoutNPCs` singletons placed from the
    Decorations menu reposition or replace the existing station/skin (respecting unlock flags) rather than duplicating.
  - `C→S 0x5e` (3 bytes, writer `0x140e27920`, sender `0x140213f10`): u8 mode (0 reclaims all custom decorations, 1 also
    resets saved station placements; refused while any Item Display Case holds a stored item).
  - `C→S 0x255` (4 bytes, writer `0x141f99160`, sender `0x140bb8010`): u16 BE `Music.dat` row (`0` or `0xffff` = default);
    persisted in the hideout save and reported by `/save_hideout`. Selecting a new row in `0x140bb7f10` only updates
    UI highlight and sends `0x255` (only re-clicking the already-selected `Random` row, `HASH16 0xb027`, calls
    `0x14102d540` directly). Playback is driven by `World::UpdateMusic` (`0x141658e10`, ticked from `0x141659a87`),
    which reads primary area stat `map_music_override` (`0x21e5` / `8677`, `Stat.MapMusicOverride`) from `[rdi + 0x120]`,
    indexes `Music.dat[val]` (`0` = default environment music, `1` = Silence, `2` = Random, `> 2` = track row), and calls
    `MusicManager::SetMusic` (`0x14102d230`) on change. The server broadcasts `S→C 0x019e` (`AreaStatUpdate`) for
    `Stat.MapMusicOverride` to everyone in the hideout on `0x255`, on `0x0213` import when `layout.MusicHash` resolves
    to an available hideout row (or `0` for default), and replays it on `PlayerEntered` when the saved override is
    non-zero.
  - Item Display Case (`Metadata/MiscellaneousObjects/Hideout/ItemDisplayCase`): its `ItemDisplayCase` component is
    read by `0x141e6bf30` (vtable `0x1435b39c8` slots 17 and 20 thunk to slot 22; `ClientItemDisplayCase`'s
    `0x1400ecff0` is the empty one): `u8 flags`, bit0 an unframed `Item` payload follows (reader `0x1421f2d00`), bit1 a
    WStr32, bit2 (`+0x198`) the item was placed in another league, so the window offers "Destroy Item" instead of "Take
    Item" (`0x1406e3590`; the edit check `0x141e6c1e0` is hideout ownership only). A create without the byte underflows
    and the hideout cannot load. `S→C 0x2bc` updates the component (`InstanceEntities.ItemDisplayCaseUpdate`). Clicking
    opens `S→C 0x7b` kind `0x49` (`0x140dcb9c0`); `C→S 0x67` (14 bytes, writer `0x141f973b0`, sender `0x140705a40`: u32
    object, u32 cursor inventory, u32 item) places/swaps a cursor item, `C→S 0x68` (7 bytes, writer `0x141f96e50`: u32
    object, u8 flag) takes it back with flag 0 (flag 1 not seen used), and `C→S 0x69` (6 bytes: u32 object) is "Destroy
    Item" after its typed confirmation. A case holds one item, kept in the league stash (or guild case league) it was
    placed in; a case holding another league's item refuses a placement until that item is destroyed. Quest items are
    refused, and reclaiming/resetting is blocked while a case is occupied. All three mutations require the editor
    to have opened that case and to remain within reach.
- **Horticrafting Ctrl + click, bench close, and recipe unlock notifications.**
  - `C→S 0xf8` (8 bytes, writer `0x141f993f0`, sender `0x14216eb70`): `u32 BE item id`, `u8 fromExpanded`, `u8 intoStation`
    quick-moves an item between carried inventory and `HarvestCraftingItem` (row 43).
  - `C→S 0xf9` (10 bytes, writer `0x141fa0040`, sender `0x140312da0`): u32 BE item id, u8 flags, u16 BE stash tab, u8
    intoStation moves an item into or out of `HarvestCraftingItem` (row 43) from inventory or personal stash.
  - `C→S 0x2b1` (4 bytes, writer `0x141f9a380`, sender `0x140c40b80`): `u8 flags`, `u8 uiKind` (`0x33` crafting bench);
    clears the open bench state and removes the bench balance inventory view.
  - Flipping a `RecipeUnlockDisplay.RecipeId` league quest flag bit `0 → 1` via `PlayerLeagueQuestFlagsUpdate` triggers
    the client's native recipe unlock banner (`0x140d6d030` → `0x1402a7210`). It displays `RecipeUnlockDisplay.Description`.
    A separate mod award (`0x01d6`) uses `CraftingBenchOptions.Name`. An empty name leaves `{0} Craft Received` on screen.
- **Atlas endgame deltas, Scrying, Primordial Altar HUD, Vault Pass, and Delve live sync (3.29.3c).**
  - `S→C 0x01a5` (4 bytes, read `0x1421b09f0`): `u8 regionIndex`, `u8 upgraded` toggles one Voidstone T16 quadrant bit incrementally.
  - `S→C 0x7b` kind `0x13` (`0x14216a456` → `0x140dcb750`: `a = 1`, `b = sourceObjectId`) opens the Atlas in Scrying mode; `C→S 0x01a7` (10 bytes: `u16 BE fromAreaHash`, `u16 BE toAreaHash`, `u32 BE objectId`) sets the destination map to use the source map’s divination-card pool.
  - `C→S 0x0075` (12 bytes: `u32 BE inventoryId`, `u32 BE itemId`, `u16 BE nodeHash16`) and `C→S 0x0076` (17 bytes: `u32 BE typeHash`, `u32 BE inventoryId`, `u16 BE tabIndex`, `u16 BE subIndex`, `u8 flags`, `u16 BE nodeHash16`) apply currency items to Atlas nodes.
    The 3.29.3d client sends `0x0075` for a carried Scrying Orb and for consecutive applications from a carried Orb of Scouring stack while Shift is held. The type-based form has no individual Scrying Orb origin.
    The ScryingOrb item component carries its source WorldAreas HASH16 as a little-endian u16 (reader `0x14250a320`). The destination comes from the Atlas click. An Orb of Scouring removes the connection from either endpoint.
  - `Rulesets.dat` row `99` (`AtlasPrimordialBossInfluenceRules`, `0x141750170` / `0x141e4c7e0`):
    `S→C 0x001d` header + pre-`0x0021` `S→C 0x02c9` sub-id `0` carries 6 lists of
    `(u8 count, count × (u16 LE Mods.HASH16, compact-int stat values))` for the Primordial Altar HUD tracker.
  - Eldritch Altars (`TangleAltar` / `CleansingFireAltar`): area stat `0x2a03` (`map_atlas_primordial_boss_influence`: `1` Tangle, `2` Cleansing Fire, `0x140c78279`) chooses frame art; altar choices sit in `0x02bb` `BaseData` (`0x140c78140`: 12 `int32[]` keys, `values[0] = Mods.HASH32`, `values[1..] = statValues`); clicking the altar from any distance opens its choice UI (`0x140cafac0` → `0x140c7b170`, no range test) and clicking an option sends `C→S 0x028e` (7 bytes, `0x141f96e50`: `u32 BE altarEntityId`, `u8 choice` `1|2`), which the server accepts from any distance. The Memory Altar (`Memories_of_Zana/MemoryAltar`) has its own UI (`0x140c9c500`) that reads only `0xa65b6ae2` (top, choice 1) and `0xde45464e` (bottom, choice 2), with the same values; with other keys both halves show no text.
  - `S→C 0x007b` Atlas/device screens (`0x142169dd0`): kind `0x42` (`MemoryLinesMapDeviceScreen`, `0x140dcba80`, `C→S 0x0297`), kind `0x52` (`MavenInvitationMapDeviceScreen`, `0x140dcbb20`, `u8 invSlot 0..10`, `C→S 0x0298`), and kind `0x1e` (`KiracMissionUI`, no-op in 3.29 — Kirac missions are replaced by Astrolabe Shaped Regions via `0x01a3` `0x10`, while `KiracLevels` drives Kirac's shop level/reroll at `0x140755a00`).
  - In 3.29, `S→C 0x02c9` row 112 (`MavenBossFightRules`, `0x141731a60`) sub-id 0 carries a state byte
    and four LE floats for angle, speed, zero acceleration and elapsed seconds. Sub-ids 1 and 2 stop and start
    the rings alongside `0x001e` events `maven_boss_stop_rings` and `maven_boss_start_rings`.
    On entry and return, `0x00df` uses `MavenBossFight` (row 1270 in 3.29), slot 0, with a two-second fade.
  - `AtlasCitadelRules` (row 100, `0x14174f490`) reads nine bytes directly from `0x02c9`. A completion byte
    (0 on entry, 1 on defeat) precedes two LE floats of 0.001. There is no sub-id.
    The `0x0270` model changes (`0x141fe5b60`, world reference and `WStr`) belong to Colosseum Daresso.
  - `S→C 0x012a` (read `0x1421ad220`): `u16 BE mapCompletionCount`, `WStr passId`, `u8 purchased`, `u8 active`, `u8 trackFlags`, `u64 LE unlockedMask`, `u64 LE claimedMask`, `u8 hasUnclaimedRewards` (Atlas Vault Pass).
  - Delve live updates: `S→C 0x0227` (6 bytes: `u32 BE azurite`), `S→C 0x022c` (`u16 BE count`, `count × 4×i32 BE` chart delta), `S→C 0x0242` (`u8 count`, `count × 4×i32 BE` confirmed Crawler route echo after `C→S 0x0241`). Collected DelveAzuriteShards get actor-scoped `0x01b2` kind 3 speed updates (pull speed, then 1.0 settle) before removal; the 0x0231 solo entry send is `(100, 1, 0)` after 0x0021, and Brequel Hive burning auras use native task `0x2eb4` (never `0x9ac7`/760).
  - Labyrinth Divine Font (`LabyrinthBlessingBench`): `S→C 0x007b` kind 7 (`LabyrinthCraftingWindow` in the screen table `0x142fd89f0`) opens the window; `0x0246` only fills it. `S→C 0x0246` (read `0x1421b43b0`: `u8 count`, `count × u16 BE LabyrinthCraftOptions.HASH16`, `u8 remainingUses`), `S→C 0x02a2` (read `0x141fa8860`: `u64 LE count`, `count × item.Wire()`), `C→S 0x0247` (`u16 BE optionHash16`), `C→S 0x0245` (`u8`), `C→S 0x02a3` (`u8 index`); gem slot is `StrMasterCrafting` (inventory row 16, `0x140bcbd36`).

### Expedition Logbooks, explosives, and vendors (3.29.3c/d)

- **Logbook activation (`C→S 0x00d9`) and `ExpeditionPlugin` (`0x086a`).**
  - Dannig's Expedition Map UI opens via `S→C 0x007b` kind `0x3b` (hideout-only, gated on `ThisIsMyHideout` `QuestFlags[717]`), bound to `ExpeditionMapMission` (inventory row 41, quick-moved via `C→S 0x00ff`).
  - `C→S 0x00d9` (3 bytes, class `0x14346cd80`, writer `0x140e27920`, sender `0x140486800`): `u8 areaIndex` (`0..2` into `ExpeditionSaga.Areas`). Server consumes the Logbook from row 41, opens 6 `MultiplexPortal` portals around Dannig with `PortalVariation = 169` (`S→C 0x008f`), attaches `ExpeditionPlugin` (`0x086a`) state `[(byte)((faction << 2) | 0x02), 0x00]` (bit 1 = Logbook mode, driving `0x141f3cbb0` boss + subterranean rolls and `0x141f3d4d0` subareas), attaches `Ruleset 116` (`ExpeditionRules`), and passes all chosen area implicits (including `Stat 14744` boss and `Stat 14803` extra features) plus explicit Logbook mods in `0x1d`.
- **Explosive undo (`C→S 0x02ca` action `0x02`).**
  - `ClientExpedition` has only two `C→S 0x02ca` inner actions: `0x00` Place Explosive (`10B`: `u8 0x00, i32 LE x, i32 LE y, u8 remainingBeforePlace`) and `0x02` Undo Last Explosive (`0x14169b0f0`, `2B`: `u8 0x02, u8 remainingBeforeUndo`; there is no action `0x01` or clear-all packet).
  - Both actions echo capacity minus the current chain length. A mismatch replays the server chain. The active
    snapshot reader (`0x14168a080`) reads a byte of capacity and a byte count of coordinate pairs.
  - A pole and its outgoing fuse light together. Each fuse takes six frames at base speed.
  - Server responds with `S→C 0x02c9` `case 1` (`Placed(newEnd, remaining)`) and `case 3` (`Summary`), despawning the undone explosive, poles, and fuses.
- **Native Expedition vendor windows (`S→C 0x008c`), refresh (`0x0171`), Tujen haggle (`0x0176`/`0x0177`/`0x0178`), Rog deals (`0x0172`/`0x00da`), and Dannig discounts (`0x0173`).**
  - `S→C 0x008c` resolves `windowKind` (`1` Tujen Haggle, `2` Rog Deal, `3` Gwennen Gamble, `4` Dannig Exchange) from `NPCs.ShopSet → NPCShopSets → NPCShop.__col1` (not from `0x008c`'s `u16 value`, which stays `0`). Stock tabs go beforehand via `S→C 0x00c0` under `NpcShops.Manager` with per-item `Item.Price` artifact costs.
  - `C→S 0x0171` (2 bytes, class `0x1431768d8`, writer `0x140911160`, sender `0x140756560`): refresh open Expedition vendor stock (deducts 1 `ExpeditionNPCs.RerollItem`, resends `0x028a` + `0x00c0` + `0x008c` + vendor-specific state).
  - **Tujen**: `S→C 0x0176` (11 bytes, reader `0x1421b6220`, case `0x73`: `u64 LE moodBitmask, u8 pad`) syncs 16 × 4-bit slot patience nibbles; `C→S 0x0177` (11 bytes, writer `0x141fa4610`, sender `0x14074cd10`: `u32 BE itemId, u8 (qty<<1)|confirm, u32 BE offerAmount`) submits an offer; `S→C 0x0178` (8 bytes, or 12 when `status == 2`, reader `0x1421b6390`, case `0x74`: `u8 status [0 Accepted, 1 Retry, 2 Counter, 3 Refused], u16 BE bitShift, u8 newNibble, u8 slotX, u8 slotY [, u32 BE counterPrice]`) replies (send `0x0178` `status=2` before `0x00bf` price update).
  - **Rog**: clicking a shop item sends `C→S 0x008a` (`Extra = 0`), placing it into inventory row 42 (`ExpeditionDeal1`, guarded against manual moves) and sending `S→C 0x0172` (10 bytes, reader `0x1421b6630`, case `0x6f`: `u32 BE currencyHash, u16 BE cost, u8 dealRow [0..81], u8 flags [bit 0 final, bit 1 newOffer, bit 2 freshAlt, bit 3 canSkip]`). `C→S 0x00da` (3 bytes, writer `0x141fa47f0`: `u8 (action<<1)|flag`; `0x00` Take, `0x02` Upgrade / Upgrade & Take, `0x04` Skip) advances or finishes the craft.
  - **Dannig**: `S→C 0x0173` (`3 + 8*count` bytes, reader `0x1421b67c0`, case `0x70`: `u8 count, count × {u32 LE itemId, u8 discountPct, u8[3] 0}`) supplies per-offer artifact discount percentages (`cost = qty - (qty * discountPct) / 100`, capped at 50,000 owned artifacts); stackable exchanges send `C→S 0x008a` with `Extra = chosenQty`.
