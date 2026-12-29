# Roadmap: NPCs, shops and chat

Part of the [Roadmap](../Roadmap.md); what already works in this area is in
[status/npcs-and-chat.md](../status/npcs-and-chat.md).
Items keep the Roadmap's priority groups, and are in rough priority order within each group.

## 2. The world

### Social follow-ups

- **Known:** friends can be added, accepted and removed through the native Social UI.
  Relations are account-level and persisted; see [28](../docs/protocol/28-player-trade.md) §6.
- **Start:** friend notes; verify ignore lists, status editing and presence across separate Gateway processes.
- **Done when:** these remaining Social-panel actions persist and update the native UI for both accounts.

### NPCs: dialogue options, shops and the other towns

- **Known:** NPC objects, every campaign town's NPCs and the dialogue window (S→C 0x84, C→S 0x85) work
  ([17](../docs/protocol/17-npcs.md)).
  The client picks the NPCTalk row itself (`0x141e7d430`).
  Dialogue quest flags and the class gem choices in reward offers 0 and 8 are implemented and live-checked.
  Live-check rapid Sell → Cancel → Sell, switching between a sale and a stash or bench, and walking away during a shop load.
  Replace Sell with /exchange and accept a player trade while Gwennen loads her stock.
  Accept a player trade during Continue, before Nessa's list returns and again after it appears.
  Cancel a trade while switching from an NPC to the bench or either stash and check that the panel stays closed.
  Check rapid Continue on Sin's three pages and Kraityn's vote, then repeat at normal speed.
  Reopen the Chart Locker during trade, cancel and check the lid, direct item moves and stash affinity.
  Interrupt an automatic talk and Nessa's Medicine Chest reward with a short step, then reopen each.
  Check that a trailing dialogue close cannot leave a hidden locker, station, stash or bench usable.
  Check the offer grids and weapon swap. With the offhand wand offered, pick up the main weapon.
  Check promotion to the empty main hand after cancellation, refused travel and reconnect.
  Repeat refused travel across a Game reload and check that ordinary vendor items also unlock.
  Reload Delve during the walk to the Voltaxic Generator, then reopen it and check equipment upgrades.
  Open a bench during a scripted screen or hand-in.
  Interrupt Valerie before her line starts and check that Velka's Allflame is consumed once.
  Reopen the speaker during lore, identification or merchant loading and check that only the new page appears.
  Switch panels while Lilly, Valerie or the Nameless Seer is opening a window and check that the new panel stays open.
  Request a player trade during sale teardown and check both offer grids through acceptance and cancellation.
  Offer a held item, then cancel or complete the trade and check the cursor and both inventories.
- **Start:** the remaining quest reward offers and offer 8's magic-armour choices.
  NPCDialogueWindow's option handler is `0x1407253a0` / `0x140720d10`.
  Ordinary shops persist stock and Kirac accepts paid refreshes.
  Special and influenced maps remain open.
  Measure generation weights and progression transitions against the documented local assumptions.
  Common vendor recipes and transactional quoted settlement are implemented.
  The cursor and offer should stay unchanged after an invalid placement on a full grid (live check pending).
  Verify quote/acceptance in the real client; complete special league/unique recipes and audit all affix sale prices.
  See [vendor recipes](../docs/protocol/24-vendor-recipes.md) for the remaining scope.
  The opt-in development Nessa catalogue retains legacy MapWorlds and unique map identities.
  Complete unique modifiers and unique-area routing remain separate follow-up work.
  Verify repeated Nightmare Map purchases from Nessa's Maps and Originator Maps tabs in the client.
  Quest-stage variants of town NPCs (Dialla withered, Innocence in Bannon's place, Lilly in town) and the league NPCs
  of the town rooms (`TownNpcs`, [17](../docs/protocol/17-npcs.md) §2).
- **Done when:** talk options play their text, Nessa and Tarkleigh trade, and town NPCs follow quest progress.
