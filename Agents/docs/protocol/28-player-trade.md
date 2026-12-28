# 28 — Player trade, known players and the social requests

Traced live 2026-10-28 with two clients in one town (3.29.3b). The player trade reuses the NPC sale's trade window and
offer messages ([17](17-npcs.md) "Sell"); this file covers what is specific to two players.

## 1. Client requests

| C→S | Bytes | Layout | Sent by |
|---|---|---|---|
| **0xba** | 6 | u32 BE the other player's object id (as the sender sees it: its `PeerId`) | "Trade" on a player |
| **0xb0** | 6 | u32 BE the requester's object id | Accept on the trade request notification |
| 0xb1 | 7 | u32 BE the other party, u8 | Decline on the notification, Cancel on the waiting box, Cancel in the window |
| **0x93** | var | wstr the character's name | "Invite to Party" |
| **0x94** | var | wstr the target's character name, not the account | "Kick" on a member, or "Cancel" on a pending invitation (Social party tab `0x140a68080`, HUD party menu `0x140ab8ed0`); not 0x97, which promotes the leader |
| **0x95** | 6 | u32 BE the party id (from 0xa9) | Accept on the party invite notice |
| **0x96** | 6 | u32 BE the party id | "Leave Party" |
| **0x98** | var | wstr description, u8 flag | Create or rename a public party (empty description clears public state) |
| **0x80** | var | wstr name, u8 list, u8 action | list 0 = Friends (add 0, remove/decline 1, accept 2); list 1 = Ignore (add 0, remove 1) |
| **0xb4** | 12 | u32 BE item id, u32 BE inventory id, u16 LE token | Ctrl+right-click bulk move of all items matching that base type (`0x1403119d0`) |
| **0xca** | var | wstr status | Set account social status message (persisted and broadcast in `0xa7` `+0x50`) |
| **0x155** | var | wstr character name | Challenge an online player to a duel (forwarded as `S→C 0x157`) |
| **0x179** | var | wstr character name, u8 flag | Invite an online player to the sender's hideout (grants `0x17a` visit access) |

The offer, accept and cancel messages of the open window are the sale's: C→S 0xb2 (drop / Ctrl + click, x = y = 0xff),
0xb3 and 0xb5 (Shift / Ctrl + Shift + click), 0xb4 (Ctrl + right-click bulk move of matching `Item.TypeHash`),
0xb6 (Accept: u32 the revision of the other side's offer inventory), 0xb7 (Cancel Accept), 0xb1 (Cancel).

## 2. Known players: S→C 0xa7

The client keeps a table of the players it knows (instance `+0xc738`, an FNV-hashed map keyed by the first wstr;
inserted by `0x14217a4d0` → `0x14217f2b0`, dispatcher case 0x28). The trade request is looked up in it by character
name (`0x14216d4f0`, entry `+0x70`), the party list (0xa9, case 0x2a) looks its members up the same way, and an account
name lookup (`0x14216d400`, entry `+0x30`) exists. Both tables were empty with the server sending nothing, so the request
was dropped silently: S→C **0xa7** adds an entry, S→C 0xa8 (case 0x29) removes one by key.

0xa7 (class `0x1435e6cc8`, 0xd0 bytes, write `0x1421a7b10` → `0x141f95e70`):

- wstr account (the key; entry `+0x30`), wstr status (`+0x50`, updated by `C→S 0xca`), u8 flags: bit 0 a u16 pair (`+0xaa`, `+0xae`) follows, bit 1 a
  u16 pair (`+0xb0`, `+0xb2`), bit 2 (`+0xba`) the character section, bits 3–6 `+0xbb` / `+0xbc` / `+0xbd` / `+0xbe`;
- with bit 2 (or bit 5): wstr character (`+0x70`), u8 (`+0xb9`), u8 (`+0xb8`, the packed class); with bit 2 also u16 BE
  (`+0xa8`, the area the player is in), u16 BE (`+0xac`), wstr (`+0x90`), u8 (`+0xb4`), then the pairs;
- without bit 2: u64 (`+0xa0`).

The bit 1 pair is the portrait frame (`+0xb0`) and the portrait (`+0xb2`); the client's writer leaves it out when both are
0 ([23](23-microtransactions.md) §3).

The Gateway sends `InstanceSocial.KnownPlayer` (flags 0x04, with the pair 0x06) for each side before the request.

## 3. The request and the window: S→C 0xb8 flags

The in-game UI's 0xb8 listener (`0x140dca680`) reads struct `+0x50`:

| bit 0 | bit 1 | Shows |
|---|---|---|
| 0 | 1 | the notification "{name} sent you a trade request" (ClientStrings 0x441, `0x140afc570`), when the name is known and the option at `0x141918e00(…, 0x19)` allows it |
| 1 | 0 | the requester's "Waiting for player to accept trade request..." box with Cancel (ClientStrings 0x2bd) |
| 1 | 1 | the trade window (`0x140c38ef0` → `0x140c33ff0`) |
| 0 | 0 | nothing |

Bit 0 is also the active trade for Ctrl + click (`0x140d60630`), 0x10 says the other offer fits the inventory
(without it "Not enough space to accept this trade" and no 0xb6),
**0x04** greys the player's own offer grid and turns Accept into Cancel Accept (0xb7), **0x08** greys the other
player's offer grid (the window copies the struct at `0x140c32980`; `0x140c372c0` sets each grid's `+0x33b` from
`+0x378` bits 2 and 3).

- Even the waiting box and the notification build the window's two offer grids (`0x1403179d0`, manager 1 `+0xca10`):
  0xb8 with offer inventory 0 crashed both clients at `0x1402d1029`, so both offer inventories (0xc0, manager 1) exist
  before the first 0xb8.
- The window is created once per other party and found again by that id (`0x140c38ef0`, a hash of struct `+0x08`):
  the 0xb8 that opens the window and every later state update keep the request's offer inventories. Creating new ones
  on accept left the grids bound to the old ones and every offered item invisible.
- Sales and trades use the same inventory IDs (`NpcShops.FirstTabId + 0x10` and `+ 0x11`).
  The request reserves both grids on both clients until withdrawal or the end of the trade.
  A previous sale must finish both removals before either client receives the new grids.

## 4. The server (the Social module, `Modules/Core/Player/Social/SocialModule.cs`)

Trade requires living, connected players in the same instance presence and full league, with matching modes.
Either SSF flag refuses the request and acceptance, including forged packets in a shared SSF town.
Offers and final acceptance recheck eligibility.
Settlement checks the reservations against both accepted offers and saves both inventories in one transaction.
Failed settlement leaves both durable inventories unchanged.

1. **0xba:** both sides get 0xa7 about the other and the two offer inventories; the requester gets 0xb8 flags 0x01
   (waiting), the other player 0xb8 flags 0x02 with the requester's name.
2. **0xb0:** both clients keep the request's grids and get 0xb8 flags 0x13 (the window).
   Both offer grids are created by `0x00c0` with initial client `Inventory+0x1e8` revision `1` (`0x1421f4753`), so `PlayerTrade.Revisions` starts at `(1, 1)`.
3. **Offers:** an item is reserved in its owner's inventory (`PlayerInventories.Offer`), shown in the owner's offer
   (`mine`) and in the other's (`theirs`) under an id from the other player's id space.
   Taking it back or cancelling restores only items hidden from that client.
   If the main hand was emptied, a returned one-handed weapon moves there from the off hand.
   Every change clears both acceptances and starts a 3-second server-side accept lock
   (`PlayerTrade.AcceptLockUntilTicks`; `0x00b8` carries no countdown field in retail capture
   `capture-20261210-204414`).
4. **Accept:** 0xb6 is ignored during the 3-second accept lock and counts only for the other offer's current revision;
   the state goes out as 0xb8 with 0x04 / 0x08 and per-side `TradeHasRoom` (0x10, matching retail clearing 0x10 so the
   client shows `ClientStrings.TradeNoSpace` without a `0x0018`). Both accepted: `CompletePlayerTrade` rechecks the
   revisions, lock, and `PlayerInventories.CanExchange` on both sides first, then `Exchange` swaps them in one save
   transaction; 0xb9 (accepted) closes both windows. If a side lacks room at completion, both acceptances clear, the
   window stays open, each lacking side receives `S→C 0x0018` `BackendErrors.NotEnoughRoomForItem` (95), and
   `SendTradeState` clears `TradeHasRoom` for that side.
5. **Cancel:** 0xb1, a disconnect or leaving the area (`CancelPlayerTrade`) restores each view before releasing its
   reserved cells. A cancellation that races acceptance follows the same request into the open window.
   During travel, the two hand inventories update before the area change. If travel fails, the retained area
   also gets the updated equipment. A reconnect settles both weapon sets before loading stats because
   reservations live only in memory.

## 5. Party (live 2026-10-29, two clients in one town)

Invite, accept and leave work. The Social module keeps human and module-owned participants in `Modules/Core/Player/Social/PartyRoster.cs`.

- **S→C 0xa9** (class `0x1435e7740`, read `0x1421a8220`, dispatcher case 0x2a at `0x142152e8c`) has this layout:
  1. u32 party id (`+0x68`);
  2. wstr leader character (`+0x28`);
  3. wstr leader account (`+0x48`);
  4. u32 party id again;
  5. u8 `+0x6e`, the receiving player's own index in the member list (0xff none);
  6. u8 `+0x6c` (the party's item allocation mode: 0 free for all, 1 short, 2 permanent), u8 `+0x6d` (its level scaling: 0
     enabled, 1 disabled), u8 `+0x6f`; the leader's C→S 0x99 (`u8 0x80|mode, u8 scaling`) sets them, a non-leader's (bit 7 clear) only
     stores a preference;
  7. u8 count, then count × (wstr account name, u8 status).

  `0x1421506d0` maps a status byte 0 → 1, 1 → 2, 2 → 0, any other → 3 (none).
- **The invite notice.** "{account} sent you a party invite" (ClientStrings `0x43f`) is built by `0x140aeeee0` through
  `0x140dce360` on the event at `+0x7f78` (case 0x2a's slot). It shows only when all of these hold:
  - the party id is one the client doesn't know (`+0xc668`; a reused id only updates the entry);
  - the second wstr is an account name in the known players (`0x14216d350` → `0x14216d400`), so both sides get 0xa7 first;
  - `+0x6c` is 0 and `+0x6d` is non-zero (live; the bytes are the party options above, so the invite is sent as free for all with
    level scaling disabled, and a member's own record carries the real options).

  To reuse an existing party id, discard only the invitee's old known-party entry with 0xaa before the invite.
  Invitations set `+0x6d` = 1; accepted membership uses the same id with `+0x6d` = 0.
- **Accept** is C→S 0x95. Accept and Decline call `0x142169480` and `0x1421693e0` (C→S 0x80 with u16 0x200 / 0x100) only
  for a non-empty name; live, Accept sent 0x95. Decline is not answered yet.
- **The party.** Every member gets 0xa9 with its own `+0x6e`, the leader with status 2 and the others with 1, members by
  account name.
  - Every member, the player itself too, must be in the known players first.
  - Without its own entry, the joining client threw (a huge string copy in `0x14020b5a0`) from the party-changed event
    (`+0x7578`, raised by `0x14215ddc0`).
- **A member's area, and the travel button.** The panel's row draws its member's area from that member's known-player
  `+0xa8`, a `WorldAreas` HASH16: `0x140207a95` reads it and `0x140208210` resolves it through the area data, and a
  value that is no area (a level, say) is drawn as "Travelling..." with the row's button disabled.
  - The button sends **C→S 0x92** with that member's character name in a wstr (live 2026-11-14:
    `0092000F` + `CorvinRavencall`); the client only asks, and the server moves the player, as the real one does.
    The answer is the area change (0x2b4, then 0x27), or a refusal. The selected human must still own its party connection.
    Campaign travel uses that member's checkpoint or open portal in their exact instance and checks area access flags.
    Map travel goes to the source device, preserving portal consumption; missing source destinations are refused.
    These routes follow [GGG’s party travel rules](https://www.pathofexile.com/forum/view-thread/2163379).
    Labyrinth and areas that disable portals cannot be entered this way. Campaign travel and quest-gate refusal were
    checked through the native client, including guest entry through the source device and return after the sixth portal.
    LocalExile also treats a party travel request to a Karui Shores device owner as a request to see that run.
    This selection lasts for the visit. It requires party membership and town access. The visitor’s own active
    town portals take priority. Leaving the party revokes access, and travel alone spends no portal.
- **Leaving.** C→S 0x96 is answered with **S→C 0xaa** (class `0x1435c9f88`, read `0x141fa2ae0`, case 0x2b at
  `0x142153495`): u32 party id, u8 reason.
  - For the client's current party (`+0xc680`) it resets the party; for another id it drops it from `+0xc668`.
  - S→C 0xab (case 0x2c) only clears a pending invite (`+0xc730`) and did nothing for a party.
  - With fewer than two members left, every member gets 0xaa (disbanded); otherwise the others get the smaller party.
- **Public parties, noticeboard & disconnects.** `C→S 0x98` updates the party's public description (published as `0xa9`'s title;
  empty description clears public state and disbands a solo party). `C→S 0xac` (u8 filter) requests the public party noticeboard and is answered with `S→C 0xad` (reader `0x1421ab5e0` → `0x1421c0e10`: u16 count, then per entry u32 party id, wstr description, u8 member count, u8 min level, u8 max level, u8 flagsA, u8 flagsB). `C→S 0xa2` (u32 party id; 0 unsubscribes) inspects a public party, returning member `0xa7` rows (with character level in `+0xb9`) and `0xa9` details. Clicking Join on the noticeboard sends `C→S 0x95` with the public party's id directly. Accepting an invite (`0x95`) whose inviter has
  already disconnected cleans up the stale invite and sends `0xaa` instead of throwing on a disposed socket; true
  disconnects (`DisconnectHuman`) remove the member from parties and cancel pending invites while preserving area-change
  rebinds.
- **Party votes and PvP queue.** Party bandit votes (`HUD +0x4e8`, `VoteType.dat` / `VoteState.dat`, S→C `0xbe` / C→S `0xbd`) and the PvP queue bar (`HUD +0x4b0`, S→C `0x118` / `0x119`, C→S `0x11a` / `0x18d`) are documented in [30](30-hud-signals-and-timers.md) §3–§4. `C→S 0x155` (duel challenge) enqueues the challenge through `PvpQueue.Enqueue` (`S→C 0x118` / `0x157`) and `C→S 0x156` (duel response, u8 accept/decline) settles or withdraws it.

## 6. Friends, ignore list, status, hideout invites and duels

The Social module handles the ordinary context-menu and Friends-panel actions through C→S `0x80`.
The final bytes are independent list/action bytes (`0x141f9b7e0`), not a network-order ushort.
List 0 selects friends; action 0 adds, 1 removes or declines, and 2 accepts an incoming invitation.
Other lists/actions do not mutate friendships.
Names resolve to durable account identities through the account/character store; self and unknown targets are refused.
Accept requires an existing incoming invitation.

S→C `0xa7` supplies account and character metadata, followed by **`0xc9`**: u8 flags, wstr account, wstr note.
Dispatcher case `0x3c` (`0x142154d2a`) puts flag bits 0/1 into the account map, or removes its entry for bit 2.
The Friends panel (`0x140a3a8d0`, `0x140a3c300`) uses bit 0 to distinguish accepted friends from incoming invitations,
and `0xa7`'s character-present bit to split online and offline rows.
The implementation sends flags 1 for the owner's added friend, 0 for the other account's incoming invitation,
and 4 to remove the relation.
Offline metadata is `0xa7`, the account, an empty string, flags 0 and a raw u64 timestamp (currently 0).
Do not substitute `0xa3`: a native probe produced an unrelated hideout-invitation notification.

`SqliteFriendStore` stores directed invitations/acknowledgements under account GUIDs in `account_friends`.
Adding back accepts the invitation; remove/decline transactionally clears both directions of that pair.
Duplicate adds do not create duplicate rows; failed transactions leave the previous relation intact.
The list is independent of character and league and is reconstructed on area entry.
The module registers online connections on entry and discovers existing peers for first use after a module reload.
Departure sends offline metadata; re-entry republishes the current character's metadata.

Native verification with two clients confirmed context-menu add, the name-entry form, incoming invitation display,
Accept, confirmed Unfriend removing the row on both clients, offline display, acceptance while the sender is offline,
and reconstruction after a new login (including presence updates while the players occupy different areas).
Automated checks cover persistence/reopen, rollback, duplicates, self/missing identities, pair deletion,
Unicode names, action-byte framing and relation/offline packet layouts.
Ignore lists (`C→S 0x80`, list 1, action 0 add / 1 remove) and account status messages (`C→S 0xca`, max 200 chars,
broadcast in `0xa7` `+0x50`) persist in account stash module data (`social.ignore`, `social.status`).
Ignored accounts are blocked from local/party/whisper chat, party invites, trade requests, hideout invites and duel
challenges. `C→S 0x179` notifies an online player and records visit permission for `C→S 0x17a`; `C→S 0x155` forwards
`S→C 0x157` to the target. Friend notes remain separate follow-up work.

## 7. Guilds (`0x0140`–`0x014f`)

- **Member ranks** (`0x140ab95b9`, `ClientStrings` 724–727, 6329): `0 = Invited`, `1 = Member`, `2 = Officer`,
  `3 = Leader`, `4 = Initiate`.
- **`GuildDetails` wire order** (`0x140a46ea0..0x140a470e0`): `WStr Name`, `WStr Tag`, `WStr Status`, `RawU64 CreatedAt`.
- **C→S**: `0x0140` Create (`WStr`), `0x0141` Invite (`WStr`), `0x0142` Accept (`u16 BE idx`), `0x0143` Decline
  (`u16 BE idx`), `0x0144` SetMemberRank (`WStr account, u8 rank`), `0x0145` Leave/Kick (`WStr account`), `0x014d`
  SetStatus (`WStr`), `0x014e` Rename (`WStr`), `0x014f` SetTag (`WStr`).
- **S→C**: `0x0146` Invite (`u16 BE idx`, `GuildDetails`, `WStr inviter`), `0x0147` InviteExpired (`u16 BE idx`),
  `0x0148` Info (`GuildDetails`, `u16 BE count`, `count × (WStr account, RawU64 joinedAt, u8 rank)`), `0x0149` Left (2 B),
  `0x014a` MemberUpsert (`WStr account, RawU64 joinedAt, u8 rank`), `0x014b` MemberRemove (`WStr account`), `0x014c`
  DetailsChanged (`GuildDetails`).
- Guild chat (`&` channel) routes to online guild members in `ChatModule.cs`; guild hideouts use `0x7b` `0x22` arg 1,
  `C→S 0x1f2` bit `0x10` → `S→C 0x1f5` guild bit, `C→S 0x254` bit 15, and `PlayerObject.Hideout2`.

## Open

- Party: Decline and promoting members, the party panel's other fields
  (`+0x6c`, `+0x6f`, the leader's character string), and parties across instances.
- Friends: notes and cross-Gateway presence.
- The exact meaning of 0xa7's other fields (class, league, online state) and of the request option `0x19`.
- Trades across instances (the client only offers Trade on a player it sees).
