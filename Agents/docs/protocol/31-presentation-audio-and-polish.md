# Presentation, Audio, VFX, and UI-Refresh Protocol (3.29.3c / 3.29.3d)

Binary-verified wire contracts for client presentation cues (`Client/Game.exe` 3.29.3d build 328228; `.text` function addresses match 3.29.3c build 327984) and the client-unprovable server-trigger boundary for `data/client.db` polish tables.

Coverage across all 121 audio/VFX/animation/transition/dialogue tables and tracked S→C presentation opcodes is measurable with `python3 scripts/re/polish_audit.py --fail-on-unclassified`.

## 1. Stash & Inventory Deposit Audio Pipeline (`0x00c0`, `0x00c8`, `0x00bf`)

All inventory, stash, vendor, and trade item-placement sounds fire client-side from one path:

1. `S→C 0x00bf` (`InventoryChange`, reader `0x1421aa1f0 → 0x14250e7a0`, handler `0x141d65be0`) enters `Inventory::ApplyChange` (`0x1421fbaf0`).
2. For each added item, `0x1421fbc04..0x1421fbc55` checks whether `item.Id` is already present in `inv+0x188`. If present, `jne 0x1421fbc8e` skips `Inventory::AddItem` (`0x1421f4c30`) completely.
3. Only `Inventory::AddItem` calls `Inventory::NotifyItemAdded` (`0x1421fbde0`), which notifies registered `InventoryView` listeners (`InventoryView::OnItemAdded` at `0x1402d82f0`) and calls `PlayItemDropSound` (`0x1416e1de0`, using `BaseItemTypes.SoundEffect`).
4. Personal stash `InventoryView` subclasses (`0x143072748`, `0x14307dcb0`, `0x1430689b0`, `0x1431b30e0`) set `vtable+0x568 = 0x140125bc0` (`return true`), so Personal Stash deposits play sound even when the destination tab is not currently focused, provided both:
   - `S→C 0x00c0` (`AddInventory`) does **not** already contain the newly deposited item id (otherwise `0x1421fbc55` deduplicates `0x00bf`), and
   - `S→C 0x00c8` (`TabLoaded`) has bound a tab page (`InventoryView`) onto that `Inventory` (area-entry currency preload sends `0x00c0` without `0x00c8`, so `Connection.StashTabsPreloadedOnly` tracks preloaded tabs that still need `0x00c8` before deposit deltas).
5. Guild stash `InventoryView` subclasses set `vtable+0x568 = 0x14031c6b0 → Control::IsVisible()` to avoid off-tab guildmate deposit spam. `S→C 0x00d5` (`AffinityMoveResult`, HUD `0x140dd8890`) plays no audio itself.

## 2. NPC Dialogue Refresh Ordering (`0x02bc` vs `0x0084`)

`S→C 0x0084` (`Talk`, world handler `0x14218e573 → 0x142150700 → 0x140dc9fb0 → NPCDialogueWindow::Show 0x140720d10`) has no same-NPC guard: it unconditionally clears all three listboxes (`0x1407263b0`) and re-evaluates `NPCTalk` against the client's current `Player+0x1b8` (`QuestFlags`) and `Player+0x1d0` (`LeagueQuestFlags`) at `0x141e7d1a0`.

`NPCDialogueWindow` does not subscribe to `Player+0x18` flag-change listeners (`0x141e85520`). A dialogue refresh must reach the client after the quest or league flag update (`0x02bc`). In an active area frame the server queues the refresh for that player. A close (`Talk(0)`) goes out immediately before replacement panels or travel and cancels older dialogue pages still waiting for that player's frame.

## 3. Verified 3.29.3d S→C Presentation Message Layouts

| Opcode | Group | Handler / Reader VA | Wire Layout (after `u16 BE` opcode) | Purpose |
|---|---|---|---|---|
| `0x00cb` | Instance | `0x142154e4b` / `0x1421ab370` | `u32 BE entityId`, `i32 BE x`, `i32 BE y`, `f32 BE seconds`, `f32 BE rotation` (radians), `f32 BE f1`, `f32 BE f2`, `u8 flags` (`bit0` fade `0.8*s`, `bit1` altClear, `bit2` trailing `u8 clearStyle`: `1`=2s, `2`=3s) | Sole server-triggered entry into `FadeController::FadeToBlack` (`0x1410c3720`) |
| `0x015b` | Instance | `0x142156b2c` / `0x140e27980` | `u8 value` | Map Overlay counter (`ClientStrings` row 181, `0x1406b2400`) |
| `0x015c` | Instance | `0x142156b54` / `0x140911270` | `u32 BE cardBaseItemTypeHash` | Divination card turn-in UI reveal (`0x140bb2f90`) |
| `0x0166` | Instance | `0x142156ee8` / `0x1421b5aa0` | `u32 BE tribute`, `u8 flag`, `u8 count`, `count × (u32 BE, u16 BE, u16 BE, u8)`, `u8 totalAltars`, `u8 completedAltars` | Ritual HUD tribute and `{completedAltars}/{totalAltars}` counter (`0x140616700`) |
| `0x0174` | Instance | `0x1421550c5` / `0x141f99e10` | `u32 BE inventoryId`, `u32 BE itemId`, `u8 effectKind` (`0` = by item rarity, `1..3` = special) | Item slot shimmer flash (`0x1402dfad0 → 0x1416d92e0`) |
| `0x0175` | Instance | `0x1421550ea` / `0x141fa2c10` | `u32 LE eventId` (`0x2b` = 43) | Dannig Runesmith craft voice (`0x141628f50`, little-endian) |
| `0x019d` | Instance | `0x142157066` / `0x1421af700` | `2 × [compact_uint count, count × (compact_uint statId, compact_i32 val)]` | Replace primary (`+0x120`) and secondary (`+0x140`) area stats on Map Overlay |
| `0x019e` / `0x019f` | Instance | `0x142157110` / `0x14215715b` (`0x1421af830`) | `u16 BE statId`, `i32 BE statVal` | Update single primary (`0x019e`) or secondary (`0x019f`) area stat on Map Overlay |
| `0x01c8` | World | `0x14218df09` / `0x1421cc110` | `10B obj header`, `u16 BE count`, `count × u32 BE entityId`, `u16 BE conversationRow`, `u8 trailing` | Play `Data/NPCConversations.dat` multi-NPC scripted conversation (`0x1415a83e0`) |
| `0x0225` | Instance | `0x1421591b6` / `0x1421b3100` | `u32 BE left`, `top`, `right`, `bottom`, `currencyTypeHash`, `targetInventoryId`, `0`, `0` | Play `Data/CurrencyUseEffects.dat` sound and `.bk2` overlay on target item rect (`0x1402df2d0`) |
| `0x0263` | Instance | `0x14215a26b` / `0x1421b4840` | `u32 BE typeHash`, `u32 BE invId`, `u32 BE itemId`, `wstr soundEffectId`, `u32 BE result` | Item-use audio (`BaseItemTypes.SoundEffect`, `SoundEffects.Id` override, tattoo/runegraft apply, `UseFlaskEmpty`, `GenericFail.ogg`) and floating error (`0x140dda620`, `0x14027b040`) |
| `0x026f` / `0x0270` / `0x0271` | World | `0x141e5d687` / `4b7` / `492` (`0x141fe5a20`/`b60`/`bf0`) | `10B obj header` + `u32 BE miscAnimatedRow` (`0x026f`) / `wstr aoPath` (`0x0270`) / `f32 BE speed, u8 slot` (`0x0271`) | Runtime `Animated` model swap and animation speed without recreating the entity |
| `0x02af` | Instance | `0x14215b0b3` / `0x141f98260` | `u8 boolFlag` | `Data/NPCVendorDialogue.dat` proximity-trigger state (`instance+0xc5d0`, `0x141640831`) |
| `0x02d8` | Instance | `0x142154709` / `0x1421b9d40` | `u16 BE rowIdx` (`0xFFFF` none), `u8 intCount`, `u8 strCount`, `intCount × (u8 tag, compact_i32)`, `strCount × wstr` | `Data/CompletionNotification.dat` HUD banner/toast (`0x1402ab2c0`) |

## 4. Honest Floor — Client-Unprovable Server-Trigger Tables

Six tables in `data/client.db` cannot be statically mapped to their retail gameplay triggers from `Client/Game.exe` alone because the client either exposes only a generic server-invoked packet handler or holds zero client-side references to the table. Contributors picking these up should verify exact retail trigger conditions from live packet captures or retail gameplay recordings before wiring additional rows:

| `data/client.db` Table | Rows | Client Evidence | What Is Already Wired / Verified | What Needs Retail Capture to Pick Up |
|---|---:|---|---|---|
| `SoundEffects` | 864 | Generic `S→C 0x01c9 PlaySoundEffect` (`0x142152628`, reader `0x1421afa00`) plays any `u16 BE` row id; no static client caller table maps gameplay events to rows. | Explicitly scripted/verified rows are wired: `RitualPurchase` (`249`, 3.29 `SoundEffects` row for Ritual favour purchase), `BreachBombSucceed` (`751`), `BreachBombFail` (`752`), `IdentifyAll` (`704`), `PassiveTreeTattooRefund` (`515`), `PantheonMajor` (`346`), `PantheonMinor` (`347`), `PantheonUpgrade` (`540`). | Confirm which remaining rows GGG emits via `0x01c9` (versus rows played locally by `.ao`/`.epk` SoundEvents or `0x0263`) across encounters, crafting stations, and UI actions. |
| `ItemPickupEffect` | 2 | Zero references in `Client/Game.exe`; maps `(Item, Stat)` → `EffectPack` (`589`, `608`) for MTX pickup effects. | Table classified and tracked in `scripts/re/polish_audit.py`. | Capture retail S→C packet emitted when picking up a matching item with the MTX stat active (likely `0x01ca MiscObjectSpawn` or entity effect). |
| `ItemClassPickupEffect` | 1 | Zero references in `Client/Game.exe`; maps `(ItemClass=42, Stat=18971)` → `EffectPack 608`. | Table classified and tracked in `scripts/re/polish_audit.py`. | Capture retail S→C packet emitted on item-class pickup with stat `18971` active. |
| `MicrotransactionAfkEffects` | 8 | Zero references in `Client/Game.exe`; maps equipped AFK MTX (`MtxKnightLord`, `MtxMarbleStatue`, etc.) to `GrantedEffect`/`EffectPack`. | Table classified and tracked in `scripts/re/polish_audit.py`. | Confirm retail AFK idle threshold duration and the exact buff/effect packet (`0x01c1`/`0x01ca`/`0x01ce`) emitted when the character goes idle and clears on movement. |
| `PortalAudio` | 16 | Zero references in `Client/Game.exe`; maps `(PortalAudioEvents, PortalVariation)` → `NPCAudio` row for talking-portal MTX. | Table classified and tracked in `scripts/re/polish_audit.py`. | Capture retail `S→C 0x01c7 TextAudio` (speaker/entity id, cooldown, and event trigger timing) when entering/leaving/dying/stashing near an equipped talking portal. |
| `PortalAudioEvents` | 11 | Zero references in `Client/Game.exe`; FK enum table (`EnteringTownOrHideout`, `LeavingTownOrHideout`, `PlayerDied`, `PlayerLoggedIn`, `DefeatedBoss`, `GeneralCheers`, `TradeInHideout`, `VendonInHideout`, `StashInHideout`, `FleeFromBoss`, `Opened`) with cooldown weights. | Table classified and tracked in `scripts/re/polish_audit.py`. | Wire together with `PortalAudio` once retail portal audio packet triggers and cooldown rules are confirmed. |

A seventh broad surface is server-sequenced ambient/boss dialogue in `NPCTextAudio` (27,828 rows via `0x01c7`) and `NPCConversations` (via `0x01c8`): the client plays whatever row the server sends, so exact campaign ambient cadence and remaining boss ability callouts also rely on retail capture/footage verification.
