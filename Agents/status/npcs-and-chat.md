# Status: NPCs, shops and chat

Part of [Status](../Status.md); what to build next in this area is in
[roadmap/npcs-and-chat.md](../roadmap/npcs-and-chat.md).

## Works (verified with the real client)

- Closing a shop or sale picked from an NPC's options returns to them; claimed rewards chain (live check pending).
- Live NPC dialogue refreshes (`S→C 0x0084`) order behind queued `0x02bc` quest/league flag updates inside `AreaDelta`
  and via `WorldOutput` framing outside owned frames for lockstep clients, despawning NPCs send `Talk(0)`, Identify All
  emits `PlaySoundEffect` (`0x01c9` row 704), and Divination MTX wells pass `NPCDivinationWindowVisuals` plus `0x015c`
  turn-in reveal ([31](../docs/protocol/31-presentation-audio-and-polish.md) §2–3).
- Ordinary vendors rotate saved stock on level-up. Kirac shares stock by account and league and restocks on tier gains.
  Hideout Lilly serves new characters. Campaign Lilly saves her account unlock after her introduction
  ([17](../docs/protocol/17-npcs.md)).
- Gold gambling at the gamble NPCs (black-market window, retail tabs, 3.29 prices and rolls): [17](../docs/protocol/17-npcs.md) §5.
- `/played` saves online character time across area changes, relog and module reload: [10](../docs/protocol/10-chat-and-commands.md).
  Retail commands `/remaining`, `/deaths`, `/kills`, `/age`, `/itemlevel`, `/whois`, `/ladder`, `/invite`, `/afk`,
  `/dnd`, `/autoreply`, `/atlaspassives` and `/oosme`, plus area-wide level-up announcements, are implemented.
  Area-entry latency probes stay out of chat presence in Predictive and Lockstep.
  The remaining commands still need live checks.

- Chat commands `/commands` (`/com`; paged, `/com <name>` for one; replies as chat lines). The development commands
  `/raw <hex>`, `/set_stat`, `/set_speed`, `/set_level <1 to 100>` (saved to the account, sent in place),
  `/add_passive_points <n>` and `/add_passive <id>` are the `gm-commands` mod (LocalExile-Mods, `GmCommands.cs`).
  Code: `Program.Commands.cs` (`Commands`), `ChatCommands.cs`.
  Docs: [10](../docs/protocol/10-chat-and-commands.md).
- Chat lines and channels (the `Chat` module): local lines go to the players of the instance, `#` global, `$` trade and
  `@Name` whispers go through a chat server, so players of separate Gateways can talk.
  Each Gateway runs a local chat server; a mod (`ChatRoutes.Use`: `globalchat` in LocalExile-Mods) moves its players to another server, and
  disabling the mod moves them back. When that server fails a player is told in chat and stays local, trying again at an area change a minute later.
  `src/GameServer.Chat` is the server to host; it stores nothing.
  An item linked with Ctrl+Alt+click from an inventory or the stash shows as a link in the line (C→S 0x12, S→C 0x17).
  Item links also cover shop/trade (`0x12` manager 1), ground items (`0x14`) and named MTX links (`0x13`).
  `0x17` flags cover auto-reply (`0x4000`), forced local (`0x8000`) and red text (`0x0004`); live check pending.
  Chat-server frame cleanup preserves original item marks in automated checks; native presentation remains unverified.
  The global and trade channel joins (C→S 0x134, after entering an area and for `/global N` and `/trade N`) are
  answered with S→C 0x135 and "You have joined global chat channel N.", so they do not time out and the Global and
  Trade tabs work.
  The client joins once per session, so every area entry sends 0x135 for the channels already joined.
  Guild (`&`) lines reach online members of the sender's guild with the tag. A `%` party line reaches every member of
  the sender's party, in whatever area each one is (S→C 0x17 with the sender prefixed `%`); a player in no party is
  sent none (tested, not yet checked with the real client).
  A name already on a chat server gets a number there (`Name_1`); nothing proves a name.
  Code: `Modules/Core/Player/Chat`, `Modules/Core/Player/Social`, `src/GameServer.Core/Chat`.
  Docs: [10](../docs/protocol/10-chat-and-commands.md) §6.
- NPCs in every campaign town (acts 1-10, Oriath, the Karui Shores): each town room's own NPC lines, placed as the
  client places the room (checked against its walk-map capture of every town), with name, minimap icon, model and
  facing.
  Estimated placements on blocked cells move to nearby walkable ground. Room placements and editable hideout furniture keep their coordinates.
  Their collision footprints now come from inherited OT metadata, including later-act NPC Id aliases.
  The shared routing and overlap correction covers spawned NPCs in towns and hideouts.
  Native walking respected the three NPCs and both stashes in Lioneye's Watch; the guild stash receives
  its native HaveGuild access flag when locally available, so its client collision matches the server.
  Act 6 Lilly's post-Tukohama move, Act 8 Tolman, Nessa at Brine King, Yeena at Arakaali and Epilogue Kirac/Helena are
  placed; other league NPCs and remaining quest-stage variants are not placed ([17](../docs/protocol/17-npcs.md) §2).
  Niko also stands in Act 4 Highgate at the player's confirmed position and facing.
  Jun stands in Highgate, Karui Shores and the Act 9 Oasis vault at her room lines; her talk uses league flags.
  NPCs accept fresh clicks and controller interactions (0x84). Talk options play (0x82 → 0x84 + index).
  Continue and Goodbye (C→S 0x85) are answered; Purchase Items opens the shop (S→C 0xc0 manager 1 + 0x8c) and buying
  (C→S 0x88) uses item-specific prices; Sell Items: the sell window (S→C 0xb8) takes drops, Ctrl + click (first free
  cell) and Shift + click, Accept pays the quoted reward and Cancel returns them, and the player can walk
  afterwards; Respecialisation opens the character's passive tree (0x7b kind 0x5f), where Apply refunds (C→S 0x36) and
  Refund All (0x37) refund passives for the client's gold price;
  the normal tree's Apply refunds (0x36 with flag 0) spend saved refund points;
  Identify Items identifies the inventory for free, prints "N Items identified" in chat (S→C 0x17) and grays the
  option; `/npc`, `/npcs`, `/pos`.
  Dialogue options now enforce their required/excluded quest flags and save their start/finish flags.
  Sequential NPC quest rewards swallow the single expected reward-close `0x0085` before opening the next offer.
  Ctrl, Alt or both held on the click open the option NPCTalk gives that shortcut at once (Nessa: sell, buy, identify).
  Code: `InstanceNpcs.cs`, `NpcCatalog.cs`, `TownNpcs.cs`, Gateway (`SpawnTownNpcs`, `TalkToNpc`).
  Docs: [17](../docs/protocol/17-npcs.md).

- **Trade between players** in one instance (two clients, 2026-10-28): the request shows the requester's waiting box
  and the other player's notification, Accept opens the window on both, offered items appear on both sides, Accept
  greys the accepting side's offer for both players, and both accepting swaps the items in one transaction for both saves.
  Cancel, decline, a disconnect or leaving the area return every offered item. See [28](../docs/protocol/28-player-trade.md).
  Ctrl+right-click moves (`C→S 0xb4`) transfer matching base types in trades and vendor sales (live check pending).
- **Party** between players (two clients, 2026-11-05): "Invite to Party", also from the Friends panel, reaches the
  player in any area; Accept puts both into the party, shown on both clients, and it survives area changes.
  A member who follows another into an area joins their instance.
  The party bonus follows the client's rules (monster life by rarity, currency items) and its icons (S→C 0x231).
  "Leave Party" removes the player, and a party left with one member is disbanded on both clients.
  Kick and cancel invitation (C→S 0x94) remove a member or drop a pending invitation: the removed player is told (S→C
  0xaa), the rest get the smaller party list (S→C 0xa9), and a party left with one member is disbanded as on Leave.
  Party rows carry each member's area; campaign travel and quest-gate refusal were checked through the native client.
  Native map travel arrives outside the owner's device, spends its shared portals on entry and returns to that source ([28](../docs/protocol/28-player-trade.md)).
  Public party descriptions (`C→S 0x98`) and disconnect cleanup on drop or stale accept are implemented.
  Declined invitations expire. A pending invitation follows a character through an area change.
  Campaign downscaling uses the lowest active member in the instance through area level 67.
  Live verification of disconnect and public party handling is pending.
  See [28](../docs/protocol/28-player-trade.md) §5.
  Mode integration refuses SSF, different leagues and terminal/departing owners at admission and settlement.
  Composed automated checks cover eligibility, item ownership and rollback when the second inventory save fails.
- **Friends:** the player context menu and Friends-panel name field add an account to the list.
  The other account receives an invitation with Accept/Decline; Unfriend removes the relation from both lists.
  Account GUIDs and invitations are saved transactionally, independently of character and league.
  Native two-client checks confirmed add, invitation display, Accept, Unfriend, offline display and restoration on login.
  Presence updates both ways when an entry finishes (a hideout's too) and at logout; an area change sends none.
  Persistence/reopen, rollback and native packet framing have automated coverage.
  Ignore lists (`0x80` list 1), status (`0xca`), hideout invites (`0x179`) and duels (`0x155`) are implemented.
  S→C ignore list tab UI synchronization, friend notes and live verification of those actions remain open.
  See [28](../docs/protocol/28-player-trade.md) §6.

## Partly working

- Local checks cover interrupted talks, rewards and stations, plus offer recovery after refused travel or reconnect.
- Mods can make an NPC speak a voice line by `NPCTextAudio` Id with `VoiceLines.Play` (S→C 0x1c7), including new lines a
  client mod adds with LocalExile-ClientExtender `voiceLines` (row from the server's
  `Client/Mods/.merged-cache/content-row-map.json`; wrong for a client with other client mods).
  See [modding](../docs/dev/modding.md#hooks).
- Public party noticeboard (`0xac`/`0xa2` → `0xad`/`0xa9`) and noticeboard joins (`0x95`) are built (not checked live).
- Guilds (`0x0140`–`0x014f`, `0x0146`–`0x014c`, `&` chat, shared stash & `0x00cc` reorder): offline verified.
- PvP queue bar (`0x118`/`0x119`, `0x11a`/`0x18d`) and duel triggers (`0x155`/`0x156`) in `Modules/Core/Player/Social`
  (not yet checked live).
- Direct vendor equipment purchases validate placement, preserve payment on failure and refresh equipped items; 3.29.3c belt purchase/swap protocol controls pass; rendered UI checks remain open.
- Kirac charges Gold for a stock refresh in the open shop and refuses it when funds fall short.
- Kirac's maps cost Gold by tier and Orbs of Chance by rarity (client costs); stock is normal, magic, rare or corrupted,
  with no influenced or special maps yet ([17](../docs/protocol/17-npcs.md)); prices checked live.

- Faustus's Currency Exchange works with built-in baseline chaos ratios when `liveeconomy` rates are absent,
  distinct `0x2f9` refusals, completion before the order update, and partial claims that keep the remaining balance.
  Spreads by volume, a market of 6 steps, fills limited per hour, orders filling while away and with time are written.
  Moving out of reach closes open NPC dialogue, shops, vendor sales (`0x00b9`/`0x0084` object 0), stashes and benches.
  See [29](../docs/protocol/29-currency-exchange.md).
- Localized chat (`0x18`), broadcasts (`0x19`), awards (`0x1d5`/`0x1d6`), notices (`0x2cc`) and trackers (`0x15f`).
  Encoders and emitters are wired (live check pending); docs: [30](../docs/protocol/30-hud-signals-and-timers.md).
- Ruthless selects its native gem/reward restrictions and purchase costs; equipment uses local generation policy.
  Ordinary vendors offer no gems or jewellery; unlocked Siosa exchanges Uncarved Gemstones for eligible active gems.
  Support gems are excluded from deterministic rewards and the opening support chest.
  Supported flask vendors, Helena and Niko refill Ruthless pools and flasks.
  Automated checks cover native Ruthless shop rows, restricted stock and vendor resource/flask refills.
  Other vendor, quest-reward and pricing cases are covered by automated checks.
  See [league modes](../docs/game/league-modes.md).
- Quest rewards open the native reward inventory for every `QuestRewardOffers` row whose items the server can build,
  and grant the class-filtered choices (level-one gems, normal flasks; unbuildable magic armour rows are skipped).
  A click plays the talk the client marks with "!" over the NPC, league NPCs included; Nessa, Bestel, Tarkleigh and
  Isla (Heist) checked live.
  The item and claimed flag are saved together, with duplicate, prerequisite, full-inventory and save-failure guards.
  Tarkleigh's Freezing Pulse and Nessa's Combustion Support claims were checked live on a disposable character, and
  Tarkleigh's a1q4 Glyph Reward on 2026-10-26.
  See [quest rewards](../docs/protocol/17-npcs.md#quest-dialogue-and-first-rewards-2026-10-25).
- NPC sale visibility: offered items are hidden from the main inventory and shown only in Your Offer.
  Sales and trades reject overlapping or out-of-bounds placements on the 12×5 offer grid
  (covered by server fixtures; live check waived).
  Their original cells/items remain reserved in the durable save;
  take-back/cancel restores the view, disconnect/crash preserves items, and acceptance exchanges items/payment in one
  save.
  Recipe quotes cover rare sets, gem transforms, Combat Focus, Books of Reform (20 Regrets + amulet), salvage, upgrades
  and gear.
  Maps: three of one tier (any rarity) give a normal one a tier up; five corrupted of one base give an uncorrupted one.
  Acceptance pays the cached outputs atomically, refuses a full inventory and preserves ingredients on save failure.
  Exact affix prices and special league/unique recipes remain partial; real-client recipe verification is pending.
  See [vendor recipes](../docs/protocol/24-vendor-recipes.md) for supported cases and explicit limitations.
  An influenced rare set pays Exalted Orbs.
  The flask chain stops at Sanctified.
  The five-matching-bases recipe refuses corrupted inputs (not checked live).
  60 Breach rings give an unidentified Grasping Mail with 1-3 Breachlord modifiers (not checked live).
  Feastbind, Faminebind and an Orb of Fusing give The Retch: in the client (3.29.3d) Nessa offered the
  unidentified sash and the trade completed; the received item was not inspected.
  Live visibility verification pending; see protocol/17-npcs.md.
- Captured gem grouping is restored; uncaptured gems follow it in the same tab (not checked live).
- Campaign lore interactables (`Metadata/NPC/Info/*` from rooms and tiles, including Letters of Exile, Weathered
  Carvings, Sailor's Skin, Damp Diary, Shavronne's Journal and Arteri's Letter) spawn with `.ot`-matched components,
  read/close via `0x84`/`0x85` and fire `CharacterAudioEvents` lore reactions (not checked live).
  Docs: [17](../docs/protocol/17-npcs.md).
- Nessa's development catalogue (awakened/exceptional gems, generic/originator/unique maps) is the mod
  `nessadevelopmenttabs` in LocalExile-Mods: after her progression tabs or replacing them; no league lists it.
  Both map tabs offer identified rare Nightmare Maps at item level 84 so Chaos Orbs can reroll them.
  Standard uses progression stock; full unique modifiers, unique-area routing and the updated development display remain partial.
  See [17](../docs/protocol/17-npcs.md#vendor-evidence-and-local-policy).
- **Player bots** are the mod `playerbots` in LocalExile-Mods (its README has what they do and what is open). Core
  keeps what they use and any tool may: players the server drives (`Program.DriveByServer`, `Player.HasClient`), and
  Social's one six-member roster for human friends and server-driven members (invites, kicks, leader handover).

- Campaign-town league NPCs (Einhar, Niko, Alva, Kurai, Jun, Cassia, Divinia, the four Expedition NPCs, Acts 6–10
  Faustus) are contributed by their owning content modules via `GameEvents.ExtraTownNpcs` and `TownNpcs.PlacementsFor`.
  `NpcCatalog.TalkSource` reads `NPCs.__col10` and explicit mappings instead of falling back by name; Faustus visitor
  async-trade shop (`0x008c` / `BuyAsyncTrade`) and `/clear_ignore_list` are wired.
  Code: `TownNpcs.cs`, `NpcCatalog.cs`, `VendorsFeature.cs`, `FriendsFeature.cs`.

## Not working yet

- Remaining NPC dialogue options, special league shops and quest-stage variants
  ([17](../docs/protocol/17-npcs.md) "Open");
  the 346 monster varieties with NPC, ControlZone, BlightTower … components.
- `data/room-points.json` gives angle 0 to the server objects (NPCs, stashes …) of version 35 and 36 rooms, every town
  room among them: `RoomFile` (`src/GameServer.Data/Terrain`) reads the third number of a line, which those versions
  fill with a 0, and `MonsterPacks.LoadObjects` passes it on.
  Town NPCs do not use it (`TownNpcs` copies the angles); the Twilight Strand's force walls are older rooms and keep
  theirs ([17](../docs/protocol/17-npcs.md) §2).
