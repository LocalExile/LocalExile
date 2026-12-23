# Status: Stash

Part of [Status](../Status.md); what to build next in this area is in
[roadmap/stash.md](../roadmap/stash.md).

## Works (verified with the real client)

- **Stash deposit audio and guild peer sync.** Unopened stash tabs exclude newly deposited items from `0x00c0` and preloaded currency tabs bind `0x00c8` before `0x00bf` so `InventoryView::OnItemAdded` plays `BaseItemTypes.SoundEffect`, and guild stash item/tab updates broadcast to open guild peers ([31](../docs/protocol/31-presentation-audio-and-polish.md) §1).
- Campaign towns, the Mine Encampment and the Menagerie place their stashes at their rooms' own Stash/GuildStash lines.
- A hideout's stash and guild stash still open after a Game module hot reload (found again among the area's objects).
- Delve stash correction: publishes the native 41 × 4 inventory bounds;
  all fossil/resonator slots retain the 5000 limit.
  Empty legacy resonators migrate to stackable types with 1–4 independent yellow/orange Delve sockets.
  Automated layout/merge/reload coverage; confirmed working by the user in the real client.
  See protocol/18-stash.md.
- Tab settings, live 2026-11-24, all kept after a relog: the public flag (C→S 0xcf), item price notes (0x1a1) on a
  public tab's items, the tab order (0xcc), and folders: Create New Folder (0xd1), renaming it (0xcd) and Delete Folder
  (0xd2). Currency in a public tab is refused for use; a price note is cleared when its item lands in a tab that
  isn't public, as in retail.
- **Currency withdrawal (#249).** Ctrl + left click takes at most one normal inventory stack from the clicked slot;
  Ctrl + right click uses the separate `0xe3` bulk boolean to take as much of that stack as fits.
  Ctrl + right click on an inventory stack moves every stack of its type into the stash, to its affinity tab or the shown tab.
  Real-client/Gateway logs confirm bulk 0 takes 40 from 218, leaving 178;
  bulk 1 takes 178 as four stacks of 40 and one of 18.
  Automated tests cover quantity limits, existing-stack top-ups, partial/full inventory, rollback and save reloads.
- Stash: the Stash in Lioneye's Watch at (313, 279) opens the stash panel (S→C 0x7b kind 1) with the account's 11 tabs
  of the character's league (normal, premium, quad, currency, essence, fragment, map, flask, gem) from the tab list in
  S→C 0x21; each tab's contents come on the client's request (C→S 0xc7 → 0xc0 row 26 + 0xc8);
  items go into and out of tabs by click (0x28 / 0x2a) and Ctrl + click (C→S 0xe0 in, 0xe3 out, stacks onto stacks);
  every change to an unopened tab (an affinity deposit or hidden Map/Unique child) registers that tab's inventory
  (0xc0 + 0xc8) first, which stopped the client aborting on
  `Got an inventory set change for an inventory that isn't in the set` (#605, #710);
  special tabs hold only their own items (the map tab on the hidden page of the map's kind), the currency, essence and fragment tabs each item
  in its own slot, from the game data's stash tables (18 §7);
  currency-tab limits come from `CurrencyItems.CurrencyTab_StackSize` (generally 10 000; lifeforce 50 000).
  Earlier real-client verification and Gateway logs show yellow lifeforce merging into one 50 000 stack in slot 99.
  Automated tests cover manual and quick merges, Harvest types, overflow and save reloads;
  dedicated fragment, Delirium and divination cells also stack items whose inventory limit is one (including
  Simulacrum, offerings, Maven's Writ, emblems, Divine Vessels, Sacred Blossoms, breachstones and one-card sets);
  withdrawals respect inventory limits. Their native inventory kinds also show the stack counters for these items,
  and the divination tab shows each held card with its count over the set. Card slots with `IsInGame` or `IsEnabled`
  clear are not drawn; their cards still keep Divination affinity and borrow the first free visible row of that tab
  rather than an undrawn coordinate. Load-time repair moves older hidden-row stacks into a free visible row too
  (live 2026-12-23: `Luck of the Vaal` and `Treasures of the Vaal` had been stored invisibly at rows 154/371 and were
  moved to free drawn rows in the Divination tab). Fragment layout rows use both FirstSlotIndex and Subtab, including
  all eight current Allflame embers.
  Ctrl + click on currency goes to its affinity tab's slot (C→S 0xe1, live 2026-10-20) and a plain click on a currency
  slot picks up the stack; direct Ctrl + click (`C→S 0x00e0`) on non-quest items into a special tab with a crafting
  slot (Currency, Essence, Blight, Delve, Ultimatum) routes them into the first free crafting slot; the tab settings'
  affinities (0xd3) are saved, close the window and route Ctrl + click
  (premium tab, live 2026-11-24; guild tabs show no affinities without real guilds);
  the stash reopens on the account's last tab after a relog (0x7b affinity on the first open per connection) and keeps
  the panel's own tab while the connection lasts; tabs and items are account-wide (the account's row in
  `data/characters.db`).
  Verified live with normal, premium and the currency lifeforce slot; other special-tab slots need further checks.
  Guild stash: a second object in every hideout opens the guild stash panel (0x7b kind 2) with its own tabs (manager
  2), one per account until there are guilds (verified live).
  Code: `AccountStash.cs`, `StashCatalog.cs`, `InstanceStash.cs`, Gateway (`OpenStash`, `SendStashTab`).
  Docs: [18](../docs/protocol/18-stash.md).
- **Stash loading and manual placement.** Area entry preloads only the tabs with shop currency (`PreloadsForPrices`); other tabs load
  lazily on first click (`C→S 0xc7`) and stay registered for the connection so revisited cached pages accept manual
  placement without showing a red overlay. The chest detaches ordinary inactive pages on reopen (their inventory ids
  stay, so Ctrl + click out of them works). With five populated
  tabs, a small tab reopened with a 14–19 ms frame gap in both network modes on the regular 3.29.3d client.
  `SendTabChange`/`EnsureTabLoaded` registers unopened tabs before `0xbf` (affinity deposits and Map/Unique children).
  Quest items (`QuestItem` class or `Quest` component) are refused from personal and guild stashes.
  Gateway tests cover lazy preloading, keeping visited tabs registered, quest-item refusal, and unopened-tab registration before `0xbf`.
  See protocol/18-stash.md §3–4.
- **Dev tab fill (`/item_tab <tab name> <count>`).** On a currency, essence, fragment, delve, blight, delirium or divination tab it
  adds up to `count` more, at most 1000 per command, of every item type that has its own slot, as far as each slot holds.
  Divination cards are filled to complete sets.
  On a gem tab it adds one of every creatable gem variant not already there, as far as its 500 cells go.
  The flask tab adds one missing standard flask or tincture base and each creatable unique flask/tincture identity.
  Ordinary flasks include 12 life, 12 mana, 6 hybrid and 18 utility bases; Royale duplicates are excluded.
  Existing normal or magic items count by base; uniques count by base, name and visual identity, independently.
  Repeat filling adds no duplicates and preserves existing items, including different uniques on the same base.
  Other tabs without a supported fill mode are refused with the reason.
  Blight, Delirium, Divination, Ultimatum and Breach tabs now publish their StashType sizes; the 12 × 12 default made the
  oils draw over the blight tab.
  The Ultimatum tab loads from `MetamorphosisStashTabLayout` (`62 × 5`, real-client verified): catalysts map by
  `StoredItem` with affinity (`14`) and stack up to 10,000, the `2 × 4` crafting slot accepts general items, and the
  `12 × 5` Inscribed Ultimatum trial grid stores up to 60 trials with save/reload persistence.
  Verified in the real client (2026-10-28): blight oils, all divination cards in both rows of the tab, and the gem tab's
  colour sub-tabs. Automated tests cover caps, in-place growth, reloads, refused tabs, tab lookup, cell fill and every
  real layout against its published size. The map tab (#477) gives every `MapKeys` base its six pages: the client's page
  keys are `(page << 37) | (base HASH32 << 5)` with the group in the low bits (read from the client, 2026-11-06), so a
  tier button shows its page strip, its badge counts the maps, and a map dropped on the tab (from the inventory or the
  cursor) is routed to the first page of its own kind with room (`AccountStash.MapPageKey`/`MapDestination`). A legendary
  map has one page of its own (group 1, keyed by its visual identity) and a conqueror's or elder guardian's map goes to
  its guardian's page (groups 2 and 3), found from the `MapConquerorContainsBossN`/`MapElderContainsBossN` modifiers first
  and the influence flags as the fallback; a page only takes maps that belong to it.
  New and existing Unique collections accept ordinary deposits through 22 hidden category inventories and the native collection cells; `/item_tab Уники 1` fills
  each available collection cell once, preserving existing items. Verified in the real client: 1309 items, including
  unique maps and inactive tinctures. Repeat filling does not duplicate occupied cells. Seven old catalogue names
  have no matching client collection cell and are reported as unavailable. The fill also places the six unique Heist
  contracts in their cells (not yet checked live).
  Legacy items can make the native collected count exceed its current-league denominator.
  Loaded collection categories remain registered across tab changes. Category switching and close/reopen were
  checked live with a populated collection on 3.29.3c.
  The Breach tab files each Wombgift group into six hidden pages (`AccountStash.Breach`; grid ESTIMATED; robot-checked);
  hidden child page inventories advertise their sub-stash key in `0x00c0` (flag bit 3) with their sub-stash inventory
  kind (`0x17` Map, `0x18` Unique, `0x42` Breach) so manual drops and deposits both keep the selected page's cells
  visible; the Genesis Tree loads a Breach-affinity tab's hidden pages and consumes their Wombgifts from there.
  The client has no group for the Growing Wombgift, which 3.27.0i removed (poewiki), so the four groups are complete.
- `AccountStash.AddTabs` appends general tabs (normal, premium, quad) for a mod; they show in the next tab list
  (0x21, on entering an area) or after a relog. Automated test: `StashAddTabsTests`.

## Partly working

- **Ctrl + left-click stash withdrawal.** Withdrawals fill the main inventory completely first (matching stacks, then
  free cells); only the remainder goes to the granted expanded backpack (row 0x54) in the same transaction. At most the
  item's normal inventory stack size moves per Ctrl + left click, and Ctrl + right click moves the whole clicked stack
  as fits. A stack can span both rows, each changed row receives its own 0xbf update, and occupied recovery-only
  expanded backpacks receive no new items. Live client (3.29.3d, build 328228): a single Currency-tab withdrawal
  filled main 18→20, put the remaining 18 in expanded, and left 23 of the 43 stack in the tab without reopening.
  A gem with full main went to expanded; after removing the grant, the occupied backpack refused another gem.
- Stash affinity results (`0x00d5` ordered before `0x00bf`, omitted on `0xffff` League Lockers), personal tab ids
  (`0x00d6`), and quick-moves (`0x00e2`, `0x002b`, `0x0114`).
- Async-trade stash (`0x7b` `0x63`, mode 2, `0x01a1`, `0x01a2`, `0x02ac`–`0x02b0`, `0x008e`): offline verified.
- Tab folders: Create New Folder, moving tabs in and out (C→S 0xd1) and Delete Folder (0xd2) are kept with the stash; a
  deleted folder stays hidden so the later tabs keep their places, and S→C 0xd3 encodes guild stash affinity updates
  (18 "C→S"). Checked offline; not yet in the real client.
- Personal stash and gold are shared only within the same account and full league, including mode combinations.
  Guild stash storage is also league-scoped; Standard retains the legacy bank and other leagues use separate banks.
  SSF refuses guild opening, tab requests and inventory moves.
  Automated checks cover SSF guild-stash exclusion and ordinary guild-stash access.
  Stash sharing, forged requests and dropped-item isolation are covered by automated checks.
  Shared SSF town player presence remains separate from private dropped items.
  See [league modes](../docs/game/league-modes.md).
- **Crafting cells.** Delve crafting cells accept equipment, support swaps and retain their contents after reload.
  Lioneye's Watch now creates a guild stash beside its personal stash.
  Persistence checks pass; the real client opened the city guild stash and loaded its guild tab.
- **Blight tab:** oils in their slots, the anoint cell, oil cells (incl. Reflective Oil `UseType 2` → cell `78`), and
  the 60-cell map row (blighted maps only) take items and persist after relog; Ctrl + click (`C→S 0xf5`) routes oils
  and blighted maps (live 2026-11-24). Anointing from the Blight tab (`C→S 0x026b`) is wired offline (live pending).
  Delve sockets (colour 6) now accept only Fossils and reject skill gems (offline verified; live client check pending).
- **Delirium map row and Eldritch page:** the delirium tab's 60 map cells (`DeliriousMapsSlots`) take maps with Delirium
  Orb layers, and the fragment tab's Eldritch page (`PrimordialBosses`, 72 cells from slot 510) takes the four
  invitations, each in the first free cell; items placed there show after relog (live 2026-12-17).
  Dropping and Ctrl + click into them are not checked live.
- Currency paid from the stash (vendors, benches) comes after the inventory, from the leftmost tab in slot order.
  Not checked live.

## Not working yet

- Stash: a switch to an already loaded tab sends nothing, so it is missed if the player logs out without reopening the
  stash or moving an item; the special tabs' slot rules, real guilds for the guild stash and stashes in other towns
  ([18](../docs/protocol/18-stash.md) "Open").
