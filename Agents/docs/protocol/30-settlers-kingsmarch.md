# Settlers of Kalguur / Kingsmarch (3.29.3c)

Native 3.29.3c protocol and persistence reference for Kingsmarch (`KalguuranSettlersLeague`, `Rulesets` row `155` / `0x9b` `VillageRules`), map ore encounters, boss arenas, and the dual-mode Recombinator.
Code: `src/GameServer.Core/Protocol/Instance/InstanceVillage.cs`, `src/GameServer.Gateway/Saves/VillageStore.cs`, `Modules/Core/Content/Settlers/`.

## 1. Ruleset Channel & OpenScreen (`0x001f`, `0x001e`, `0x007b`)

- **S→C `0x001f` (AttachRuleset):** `u16be 0x001f, u8 0x9b, u32be 0`. Not sent: the `0x1d` header lists row `0x9b` in Kingsmarch, Karui Shores (`2_11_endgame_town`), and hideouts so town panels attach natively.
- **S→C `0x001e` (RulesetEvent, reader `0x1421a44a0`):** `u16be 0x001e, u32be entityId, u16be byteLen, utf8[byteLen]`. `ClientVillage::OnRulesetEvent` (`0x14176a8e0`) handles `village_imgui`, `reroll_recruits`, `super_reroll_recruits`, `check_reward_icon_visibility`, and `npc_notification_triggered`.
- **S→C `0x007b` (OpenScreen, screen table `0x142fcd700` / `0x14216bb74`):**

| Kind | Screen | Params |
|---|---|---|
| `0x54` | `KalguurRecombinatorWindow` | none |
| `0x55` | `KalguurRecruitmentWindow` | none |
| `0x56` | `KalguurTownMapWindow` | none |
| `0x57` | `KalguurMineWindow` | `p1` = ore/mine index |
| `0x58` | `KalguurPortWindow` | none |
| `0x59` | `KalguurFarmWindow` | `p1` = farm plot index (`0..5`) |
| `0x5a` | `KalguurBlackSmithWindow` | `p1` = bar/smelter index |
| `0x5b` | `KalguurDisenchantingWindow` | none |
| `0x5c` | `KalguurMapRunnersWindow` | `p1` = map device index (`0..2`) |
| `0x5d` | `KalguurFishingWindow` | 3.29 no-op |
| `0x5e` | `CurrencyExchangeWindow` | owned by `CurrencyExchange` module |

## 2. Ruleset Messages (`S→C 0x02c9` / `C→S 0x02ca`)

Envelope: `u16be opcode, u8 0x9b, compact_uint len, u8[len]`. All integer fields inside the payload are **little-endian**.

- **S→C `0x02c9` (`0x141767f60`, subtags `0x00..0x0d`):**
  - `0x00` `FullWorkerList`: `u8 count`, `count * HiredWorker` (`u32 firstWordHash, u32 lastWordHash, u16 wagePerHour, u8 skillCount, skillCount*(u8 jobType, u8 rank), u8 assignedJobRow`).
  - `0x01` `RecruitPool`: `u8 flag, u8 count, count * { WorkerCore, u32 hireCost }`.
  - `0x02` `ShipUpdate`: `u8 shipIdx, u8 portRow, u8 failureRow, u32[16] cargoExports`.
  - `0x03` `PortQuotas`: `u8 portIdx (0..5), 3 * u64` packed as `((exportRow & 0xF) << 56) | ((required & 0x0FFFFFFF) << 28) | (delivered & 0x0FFFFFFF)` (swapped relative to client memory at `0x1417685b0`).
  - `0x04` `FullVillageState`: `u32[21] resources`, `u32[15] productionProgress`, `u32 goldInTreasury`, `u32 goldBurnRemainder`, `u8[6] farmPlotCrops (21=empty)`, `3*(u32 elapsed, u32 total)` ship timers, `3*MapDeviceState`, `(u32, u32)` disenchant timer, `u8 nibbleLo, u8 nibbleHi`, `u64 stateTimestamp`, `u8 shipKidnapSlot, u8 shipKidnapFlag, u8 mapKidnapSlot, u8 mapKidnapFlag`, trailing `u64 serverNowSeconds`.
  - `0x05` `AddWorker`, `0x06` `RemoveWorker`, `0x07` `SetWorkerJob`, `0x08` `ActiveRewardNotice`, `0x09` `ShippingRewardItems`, `0x0a` `MappingRewardItems`, `0x0b`/`0x0c` toasts (`u8 a, u8 b, u8 c`), `0x0d` `MapDeviceCurrentMapName` (`u8 idx, u32 byteLen, utf8`).
- **C→S `0x02ca` (`0x1421a1960`, subtags `0x00..0x1d`, `0x1a` unused):** `0x00` RerollRecruits, `0x01` HireRecruit, `0x02` FireWorker, `0x03` AssignWorker, `0x04` AssignFarm, `0x05` BuyUpgrade, `0x06` SendShipment (68B), `0x07` CancelShipment, `0x08..0x0a` Rescue/Ransom/Abandon commandeered ship, `0x0b` RerollPortQuota, `0x0c..0x0e` Start/Stop/Suspend mapping, `0x0f..0x11` Rescue/Ransom/Abandon kidnapped mappers, `0x12..0x17` Open/Take/TakeAll/Discard rewards, `0x18`/`0x19` Deposit/Withdraw gold, `0x1b`/`0x1c` NPC notification acks, `0x1d` AckFailedMapRun.

Ctrl+click `0x13` sends three LE32 words (`pageIndex`, `itemId`, `extra`) at `0x14032a230` and `0x1415876a0`.
The zero-based page selects a manager-1 inventory from the open `0x09` or `0x0a` list.
On entry, `0x0d` clears each device name, idle ships use port 0 with failure `0xff` and empty cargo, and `0x08` clears the notice.
The `0x04` disenchant timer covers the items still to disenchant in work units (a finished item waiting for its dust is
left out of both counters and of the cell). Worker power contributes 100 units per point per funded second
(`0x1424c2e20`, `0x1424c5250`).
Its `nibbleLo, nibbleHi` are the x and y of the item being disenchanted: the client packs them as x | y << 4
(`0x1424c8190`).
The window times the item in that cell (`0x141769310`) as (100 + 100 for a unique, else 25 per explicit
modifier) * 240 * the dust formula's item level multiplier, minus the timer's elapsed; "Time to Disenchant all Items"
(`0x141769650`) is the timer's total minus elapsed. Both divide by the workers' rate.
`check_reward_icon_visibility` (`0x14176ad90`) re-reads the client's copy of `0x04`: each map device button
(`globals.village_map_devices`, by its int `map_device_index`) gets `rewards_available` while that device's
completed-map count is not 0, and Tujen's while a ship's timer is done; so the event must follow the `0x04` that changed
them. The map a device is running needs item header flag bit 3 (`+0x2b`) in row 88: without it the Atlas Runners window
(`0x14053d2f0`) shows no highlight, timer or "Map Completion" tooltip for that slot. Header flags are not saved.

## 3. Recombinator & Inventories

- Inventories: `87` (`KalguurDisenchanting1`, 12×10), `88` (`KalguurMapping1`, 12×3), `92` (`RecombinatorInput`, 8×4), `93` (`RecombinatorOutput`, 4×4 single-item remove-only).
- **C→S `0x028f`:** `u16be 0x028f, u8 reserved, u8 n0, u8[n0] slot0Mods, u8 n1, u8[n1] slot1Mods, u8 mode, u8 execute`. Client `0x141d6c8f0` / `0x141d6d700`: `mode == 0` is **Predictable** (selected mods required), `mode != 0` is **Unpredictable** (no selected mods).
- Recombining keeps fractured mods only from the base item (never more than it had); the other input's come out
  ordinary, and intangibility is cleared.
- **S→C `0x0293` (7B):** `u16be 0x0293, u8 mode, u32be chanceBasisPoints` (`chanceBasisPoints / 100.0`%).
- **S→C `0x0291` (5B):** `u16be 0x0291, u8 successBool, u16le errorOrStatusCode`.
- **C→S `0x010b` (9B):** `u16be 0x010b, u32be itemId, u8 sourceFlag, u8 intoRecombinator, u8 isOutputInv93`.
- **C→S `0x0109` (8B, live 2026-12-04):** Ctrl+click in Rog's disenchanting window (row 87): `u16be 0x0109, u32be itemId, u8 fromExpanded, u8 into`.
- **C→S `0x010a` (9B, live 2026-12-04):** Ctrl+click in a map device (row 88, one grid row per device): `u16be 0x010a, u32be itemId, u8 fromExpanded, u8 into, u8 device` (the open device for a move into it; `0` was seen for a move out).
- Clicking a placed `RecombinatingBench` decoration (`HideoutDoodads` row `1543`) in your own hideout opens `0x7b`
  kind `0x54` after walk-up once `VillageKingsmarchRecombinatorUnlocked` (`1578`) is set.

## 4. Hub Objects, Persistence & Waypoint Settings

Orichalcum uses the 3.29 `SoundEffects` entry `SettlersLeague_OrePickup` (674) on claim before `MiningIntro`.
`SettlersLeague_OreEncounter_Interact` (603) is the separate interaction cue.

- `kingsmarch.arm` (offset `(138, 138)`, code `0`) spawns all 349 3.29 buildings, ships, farms, map devices, noticeboards, recombinator, disenchanting stations, and workers natively via `0x02bb` with `StateMachine` updates (`0x02bc`).
- Karui Shores (`2_11_endgame_town`, `camp.arm` L1147-1148) spawns `VillageMayorTown` `(686, 759)` and `VillageFaustusTown` `(686, 746, Model: Faustus.ao)`; `NpcScripts.cs` implements `GoToKingsmarch()`.
- Persistence: 10 `STRICT` league+account tables in `characters.db` (`sql/updates/pending_characters/settlers_village.sql`, `VillageStore.cs`).
- Waypoint tunables (`Modules/Core/Content/Settlers/settings.json`): 16 settings defaulting to 3.29 retail (`1.0` multipliers and `offlineCatchupEnabled = true`).
