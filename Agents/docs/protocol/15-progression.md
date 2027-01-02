# 15. Progression: experience, levels, the Passive Skill Tree, loot

Code: `GameServer.Core/World/Progression.cs` (rules, tested in `ProgressionTests`), `InstanceEntities.CharacterPassives`
/ `ReadAllocatePassive` (messages), Gateway `GainExperience`, `ApplyLevel`, `ChangePassives`, `MonsterKilled`,
`DropLoot`, `PassiveTree.cs`, `ItemDrops.cs`, `CharacterSaves.cs`. Live 2026-10-18 with a Witch: kills on The Coast gave
experience (Gateway log), nodes allocated in the Passive Skill Tree, and dying monsters created their drops (log; not
yet confirmed on screen).

## 1. Experience and levels

- **The client derives the level from the experience** in the Player component ([04](04-player-entity.md) §4.6):
  S→C 0x2bc to component 6 with flag bit0 + u32 experience (`InstanceEntities.PlayerExperienceUpdate`). Crossing a
  level start (ExperienceLevels.dat) changes the level on the client.
  Its ClientPlayer callback `0x1415e2e60` publishes the level change but does not itself create the flash.
  The default flash is MiscAnimated `LevelUp`, HASH32 `0xff248759`,
  `Metadata/Effects/misc/levelup_new/rig.ao`; its default animation is `levelup`.
- **A kill** (`MonsterKilled`): the player gains experience when alive and within `Game_XP_RANGE` cells (default 150)
  of the monster when it dies (melee, Fireball or Righteous Fire). Amount (`Progression.MonsterExperience`):
  DefaultMonsterStats `Experience` at the monster's level × MonsterVarieties `ExperienceMultiplier` / 100 × rarity ×
  the level penalty × the party share, rounded. The rarity multipliers are the hidden rarity mods in the Mods table
  (`monster_slain_experience_+%`): magic +250% (×3.5), rare +750% (×8.5), unique +450% (×5.5).
- **Level penalty** (`Progression.LevelPenalty`, the wiki's Experience page): safe zone 3 + level / 16; beyond it, with d
  the levels past it, ((L + 5) / (L + 5 + d^2.5))^1.5, at least 0.01 (L = the player's level). At level 95 and above
  another 1 / (1 + 0.1 * (L − 94)) applies. A monster above level 70 counts as a lower level for d only
  (`EffectiveMonsterLevel`: −0.03 * level² + 5.17 * level − 144.9; 75 → 74.10, 82 → 77.32), not for its stats, loot or
  base experience.
- **Party play** (`ShareKill`, `Progression.PartyMultiplier`): every living player within the experience range (150
  cells) of the kill takes a share of any party member's kill, min{1, N * (level + 10)^2.71 / Σ (level + 10)^2.71},
  capped at their solo experience; the killer is one of the N. The gems' 10% takes the same share (they are the
  character's pre-penalty experience). A private area is entered as the party's instance, so its presence is the party.
- **A new level** (`ApplyLevel`): the level's stats (0x1b3) and skills (0x2bc Actor), full life and mana (0x1b1), the
  Passive Skill Tree with the new level (0x33, §2), and the account's level through Auth's `set_level` control op (the
  character list and the next tickets carry it). Experience stops at the start of level 100.
- **Saved** in the character's save (`data/characters.db`, `Experience`): added to the character's total in memory and
  saved at the next save checkpoint, at once at a level-up ([saves](../saves.md)); the saved
  experience decides the level, and a stale account level is corrected at login ([saves](../saves.md)).
- **Concurrent events:** each receiving connection reconciles its level from current character experience.
  An old-area gain cannot suppress a live connection's pending level gain or explicit reset.
  Level changes reconcile the latest saved tree and refund balance before publishing, including another area's trim.
  Runtime application derives the target from current experience before publishing stats, independently of Auth latency.
  Queued Player XP updates also sample current experience at the cipher gate.
  Gateway Auth requests serialize per character, recheck XP after replies and correct obsolete in-flight requests.
  A delayed Auth answer cannot apply its captured level or undo an intentional downward control.

## 2. The Passive Skill Tree

- **S→C 0x33** (dispatcher case 0xf, class `0x1435e7940`, read `0x1421a4d60`, handler `0x141ef8f70` on the tree at
  instance `+0xc2d8`):

  | Field | Goes to | Meaning |
  |---|---|---|
  | u16 | tree +0x270 | refund points (Orbs of Regret) |
  | u16 | +0x274 | `extra_skill_points` (quest points; dev extra points for now) |
  | u16 | +0x27c | ascendancy points; the three Wildwood Descendancy rows add their own eight points here, while the main ascendancy stays capped by its earned points |
  | u8 | +0x26c | **the level**: the client's `points_from_level` = (level − 1) × points per level |
  | u8 | +0x268 | class byte: base IntegerId + packed ClassNo (`CharacterClassByte`), the tree's start |
  | u8 | +0x269 | the second ascendancy layer's **Descendancy.dat row** (0 none): nodes whose `PassiveSkills.DescendancyKey` equals it are that layer's tree and spend the same earned points as the main ascendancy. The panel's own copy is the Player component's +0x1b0 ([04](04-player-entity.md) §4) |
  | u8 flags | | bit0 → +0x91, bit1 → no lists (then `0x141efdcb0` sets only the numbers) |
  | vec16 u16 | +0x180 | **allocated nodes**: PassiveSkills.dat `PassiveSkillGraphId`, raw (little-endian), **sorted** (§2 Gold respec) |
  | vec16 u16 | | **nodes drawn allocated without a path**: a Forbidden Flame/Flesh pair's notable, raw (little-endian), sorted; the unspent points stay (live 2026-12-05) |
  | vec16 u16 | +0x1b0 | **the cluster jewel nodes** of the tree's expansion cells: the client's own small layout ids (202, 206 live for a Voices), not PassiveSkillGraphIds; sorted |
  | vec16 u32 | | mastery effects: node \| effect << 16, raw little-endian; effect is the `PassiveSkillMasteryEffects.dat` HASH16 |
  | vec16 u32 | +0x1f8 | **applied tattoos**: node \| `PassiveSkillOverrides.dat` HASH16 << 16, raw little-endian; empty when no tattoo |

  The client's check `0x141efa6c0` logs "character passive skills allocated but only allowed {}.
  points_from_level={}, skill_points_from_passives={}, extra_skill_points={}" and drops unconnected nodes itself.
  The Gateway sends it after the player on entry and after every level or passive change.
- **C→S 0x34** (7 bytes): `u32 node (big-endian), u8 expansion`. The high half of the node is not a mastery effect.
  Captured normal: `00340000DFB000` = 57264,
  Spell Damage and Mana, next to the Witch's start. The client waits for the tree back; without 0x33 the click is
  undone. The Gateway
  checks the node exists in the active graph and fits its ordinary or ascendancy budget. Ascendancy allocations
  additionally require the selected class/family and exclusive-choice rules.
  Both ordinary and ascendancy allocations require graph connectivity.
  It saves the change
  and answers with 0x33; a refused click gets the old tree back. With `expansion` 1 the node is a cluster jewel node
  (its own small layout id, e.g. 202 and 206 for a Voices): the Gateway keeps it in the character's cluster list, saves
  it and sends it back in 0x33's third list, and 0x36 with the flag refunds it. 32-bit ids are still refused intact.
- **C->S 0x77** (12 bytes): an item used on a passive. u32 inventory id, u32 item id, u16 `PassiveSkillGraphId`,
  all big-endian. The item type decides: `apply_passive_tattoo` applies a tattoo, `CurrencyConvertToNormal`
  (Orb of Scouring) removes it. Captured `0077000000010000049C5335` = inventory 1, item 1180, node 21301.
  The Gateway answers with 0xbf, 0x1b3 and 0x33; the tattoo is carried in 0x33's fifth list as
  `node | PassiveSkillOverrides.dat HASH16 << 16`. It validates the target set, the 50-tattoo cap and the
  `PassiveSkillOverrides.Limit` group (one per character; same-node replacement is allowed). Journey Tattoo of
  Makanui sends the HASH16 of the keystone it saved in `TattooKeystones`, not the tattoo's own override row.
  A paid Runegraft refund sends S→C 0x0263 with sound key `PassiveTreeRunegraftRefund` (no separate 0x01c9 sound).
- **C→S 0x123** (3 bytes, u8 1 / 0): a panel opened or closed (sent when the tree opens and closes).
- **C->S 0x35** (6 bytes): u16 node (big-endian, PassiveSkillGraphId), u16 effect (big-endian,
  PassiveSkillMasteryEffects.dat HASH16). Captured `003598091194` = node 38921 (Block Mastery), effect 4500
  (+1% spell block per 5% attack block). The Gateway allocates the mastery node and records the effect, then answers
  with 0x33 and the updated stats.
- **S→C 0x3d is the Atlas tree**, not the character's: its three presets (layout in [05](05-inventories-and-ui.md) §4).
  - u16 +0x28 is the Atlas **respec points** (each slot's +0x468): the refund check `0x141ef3710` needs them to cover
    the cost (1, or the node's +0xb2 when +0xb6 is set) and subtracts it. u16 +0x2a is the points before the node
    grants: the client's budget is u2a + the allocated nodes' SkillPointsGranted (`0x141ef4840`; only Unwavering
    Vision grants, 20, 10 in HardMode, where two more keystones grant 20).
  - Each flagged preset is created or updated with the one list. The handler (`0x142150ae0` case 0x11) makes a preset
    the **active** one (instance +0xc2f0, what the tree draws and what 0x3e/0x3f send) only when the message flags
    exactly that one; nothing else in the client writes it. The server sends one message per preset with the active
    one last.
  - The list must be sorted: `0x141ef3040` diffs it as a sorted set and CanAllocate binary-searches it.
  - With bit1 the reader (`0x1421a55a0`) reads no count and no list, and the slot keeps its own; the server does not
    use that form.
- **C→S 0x2a8** (3 bytes, u8): a tab of the Atlas tree picked (`0x1407cacf0`, also `0x1407c7500`). The byte is the
  tab's AtlasTrees row (the tabs are built from AtlasTrees.dat's rows, `0x1407c6520`), taken as the preset. The server
  saves it and answers with that preset's 0x3d alone, unless the tree is locked (the server refuses it).
  - **Unlocking** is by league quest flags, not by a message: AtlasTrees has two flag columns (row +0x10 Unlocked, +0x14
    Active). Tree I has none (always unlocked); tree II is 329 `AtlasPassiveAllocationSet1Unlocked` / 330
    `...Set1Active`, tree III 331 `...Set2Unlocked` / 332 `...Set2Active`. The client tests bit (id - 1) of the
    Player's league flag set (the unlock test `0x1407c7c90`, like `UnlockedMapDevice` 350) and builds the tree selector
    (`0x1407c6520`) only when more than one tree is unlocked; a 0x2bc league-flag update shows it at once. The selector
    starts on the last tree whose Unlocked and Active flags are both set (`0x1407c7370`, `0x1407ca980`), so the Active
    flags must mirror the active preset. The real rule is "Unlocked at 50 / 100 bonus Atlas objectives"
    (AtlasTrees.UnlockObjective); the server counts the bonus-completed nodes with `AtlasNode.__col29` (the 100
    regular maps, the panel's Atlas Objectives line), a tree holding nodes counting as unlocked so an old save keeps
    its tree. An active preset whose tree is locked falls back to tree I. The flags live on the connection (re-sent
    with 0x2bc when they change), never in the account's saved league flags.
- **C→S 0x3e/0x3f** allocate or refund one Atlas node (u8 the active preset, u32 BE node; 0x3f adds u8 the gold
  respec flag).
  Flag 0 spends one respec point (Orb of Unmaking); flag 1 spends `GameConstants.AtlasPassiveRespecCost` (2000 gold,
  `0x141ef5ad0`) and sends 0x2aa; stale nodes refund free.
  Kirac's `RespecAtlasPassivePointsForGold` opens the Atlas tree in gold-respec mode (S→C 0x7b kind 0x11 arg 1).
- **C→S 0x40** (3 bytes, u8 preset) refunds all allocated nodes in that Atlas preset for gold.
- **One-off free resets:** S→C 0x33 / 0x3d flags bit 0 sets `instance+0xcd34` / `instance+0xcd35` to enable the Reset
  button (`0x1409d9446` / `0x1409d941a`).
  C→S 0x38 (2 bytes) and C→S 0x41 (3 bytes, u8 preset) refund all ordinary or preset Atlas nodes free and clear the
  saved `ModuleData` flag (`passives.free_reset` / `atlas.free_reset`).
- **Atlas tree names:** C→S 0x2a7 (u8 preset, WStr name) renames a preset, persisted in `ModuleData` (`atlas.name.0..2`).
  S→C 0x3c (vtable `0x1435e72b0`, write `0x1421a52c0`, read `0x1421a53e0`, dispatcher case 0x10) carries three narrow
  UTF-8 length-prefixed strings (`u16 BE` byte length + bytes), sent at login and on rename.
- **C→S 0x129 / S→C 0x91:** `AtlasWindow::Show` (`0x1407b2ea0`) sends 2-byte 0x129; S→C 0x91 (read `0x1421a77b0`,
  dispatcher case 0x23) encodes `CompactUInt` count followed by `(WStr, 8 raw bytes)` entries (`009100` when empty).
  The Gateway answers with the active map run's kills as one row per killer of four little-endian u16 counters
  (Normal, Magic, Rare, Unique), split across rows above 65535, or one zero row. The counters are scoped per map run
  instance; the Gateway pushes 0x91 on area entry and (throttled) while map kills change so the tracker HUD updates
  for all party members. The map's `map_device_type` stat (16287) is the `MapDevices.dat` row of the placed map device
  doodad, which selects the HUD. Opening a new map resets the counters, and a device with no open map/portals reports
  zeros.
  Completed maps: [21](21-hideouts.md) §4.
- **Masteries**: `PassiveSkillMasteryGroups.dat` maps a mastery node's `MasteryGroup` to its effects and
  `PassiveSkillMasteryEffects.dat` holds their stats. The selected effect is stored per node and its stats are summed
  with the node's (`Passives.Stats`). Block Mastery's four effects are max attack block +2, max spell block +2, 20
  life and 20 mana gained on block, and +1% spell block per 5% attack block (the last uses the final capped attack
  block, floored per 5, and joins the spell block base before the "more chance to block" multipliers and the cap).
  Fire Mastery's "1 Life regenerated per second per 1% uncapped fire resistance" counts in life regeneration, for
  positive resistance only. Wand Mastery's wand-only effects (an extra attack projectile, accuracy equal to
  Intelligence) count only while a wand is held; its 0.5% attack life and mana leech is a generic effect that applies
  with any weapon. Spellslinger's reservation efficiency has no consumer while Spellslinger is unimplemented.
- **Stats** (`PassiveBonus`, `BaseStats`): the nodes' stats summed; attributes (`base_*`, `additional_*`, all and
  pairs), flat and increased life and mana, increased evasion, energy shield and melee physical damage go into the
  pools ([11](11-skills.md) §4); the other stats are sent as they are (the character panel shows them; nothing uses
  them yet).
- **C→S 0x36** (8 bytes, class `0x1435ca028`, write `0x141f993f0`, built in `0x1403cc9a0` like 0x34): refund one
  node. u32 the node (big-endian: PassiveSkillGraphId, or a cluster jewel's expansion id), u8 1 for an expansion node,
  u8 1 when the tree was opened as a gold respec (the tree state's +0x17b8 == 2: Bestel's Respecialisation), else 0
  (refund points). "Apply refunds" sends one per picked node; captured `003600001FC70001` and `003600002B780001`
  (8135, 11128, gold). **C→S 0x37** (id only, `0x140a11cdb` / `0x1409db727`) is "Refund All", sent after its Yes.
  Apply refunds (lambda `0x140a118c0` → ApplyChanges `0x140990bb0`, which sends the 0x36s and clears the picks) and
  Refund All (`0x1409db680`, drops the picks and sends 0x37) both keep the Respecialisation screen open. The screen
  leaves its mode (graph view +0x17b8: 2 → 0, `0x14098bec0`) when the tree reports a newly allocated node, so 0x33's
  lists must be **sorted**: the handler diffs them against its own sorted list (set difference `0x141f1aea0`), and an
  unsorted list made kept nodes look newly allocated (`0x141efd280` → event → `0x1409dea10` → `0x1409df890` with 0;
  traced with `scripts/re/frida/trace-tree-mode.js`).
  0x34 has the same u32 node + u8 expansion layout (its "u16 0" is the node's high half).
- **Gold respec**: the client's per-node cost `0x141f019b0` is `VillageBalancePerLevelShared.dat` GoldRespecCost at
  the character's level (4 gold at level 1, 29119 at 100) times the node's multiplier (`0x141f01950`): 1, 0 for an
  `IsMultipleChoice` node, an `IsExpansion` node's own value (unnamed i32 at +0xb2), and for an ascendancy node that
  is no descendancy node `GameConstants.AscendancyRespecCost` (5; the same multiplier prices refund points). The full
  cost (`GetFullGoldRespecCost`, lambda `0x141f21df0`) skips ascendancy and descendancy nodes. The Gateway (`PassiveTree.GoldRespecCost`, `ChangePassives` with
  `goldRespec`) refunds only allocated nodes, refuses when the gold is short, removes the nodes' mastery effects,
  saves the passives, takes the gold from the account (`AccountStash.TrySpendGold`, nothing when refused), and answers with the gold (0x2aa), the stats and the tree (0x33). Refund All
  refunds every non-ascendancy node.
- **Refund points** (0x36 flag 0): the Gateway refunds one allocated, non-ascendancy node per message, spends one
  point from 0x33's first u16, removes the node's mastery effect, saves the tree and the points, and answers with the
  stats and the tree. An unallocated node or too few points is refused (the old tree is sent back). Refund points are
  saved per character. Using an Orb of Regret (right-click, C→S 0x58) takes one item and adds one point; the stack's
  0xbf and the tree's 0x33 are sent back. `/add_refund_points <n>` remains a dev shortcut. Expansion (cluster jewel)
  nodes go through `ChangeClusterPassive`, priced per node ([cluster jewels](../game/cluster-jewels.md)).
- `/passives` lists the ordinary passive and refund points; `/reset_passives` refunds ordinary nodes (free).
- **Keystone indication (3.29.3c client tables).** Most keystones have no `BuffDefinitions` row (Resolute Technique,
  Precise Technique, Pain Attunement, Magebane, Unwavering Stance, Arrow Dancing, Vaal Pact, Lethe Shade, Perfect
  Agony): nothing to show. Elemental Overload's diamond below a skill's icon is the Invisible `elemental_overload` buff
  (row 606, no buff-bar icon) bound to that skill (AddBuff bit3, `activeSkill`): the server sends it on the skill's
  critical strike and removes it in the player tick when the eight-second window ends, as the client does not expire
  it. The damage rides on the non-public `keystone_elemental_overload_damage_+%_final`;
  `elemental_overload_rotation_active` is the unique's "every 16 seconds" variant. The window is per skill, as the 3.29
  tree text says ("Skills that have dealt a Critical Strike in the past 8 seconds"); PoB's global flag is a calculator
  limitation.

### Passive tree jewel sockets

The ordinary tree's 21 large jewel sockets are the client's `PassiveJewels1` inventory (Inventories.dat row 23,
inventory id 24; stock 60x1, widened up to 255 when a mod appends `PassiveJewelSlots` rows). Pane cell `x` is the
`PassiveJewelSlots.dat` row; that row's first column (`Slot`) is the
`PassiveSkills.dat` row of the socket node. Rows 21-56 are cluster-jewel expansion slots and rows 57-59 are
ascendancy charm sockets, so only slots 0-20 are ordinary jewel sockets. `PassiveTree.JewelNodeForSlot` and
`JewelSlotForNode` expose this mapping from `PassiveJewelSlots` and `PassiveSkills`.

A jewel is moved in like any inventory item: C->S 0x2a places the held item at (slot, 0), 0x4a swaps it onto an
occupied cell, and 0x28 picks it up. The server checks that the slot is an ordinary socket, its node is allocated in
`conn.Passives`, the item is ItemClasses `Jewel` and not a `Metadata/Items/Jewels/JewelPassiveTreeExpansion*` cluster
jewel, and its level requirement is met. The jewel stays in `PassiveJewels1` (saved with the other inventories), and
`CharacterStatSources` includes the jewels of allocated sockets in the worn-item stat pass, so their global mods reach
the pools and the panel like equipment. `SendPassiveJewelStats` recomputes the pools and sends 0x1b3 after a move.

Refunding a jewel socket that still holds a jewel is refused until the jewel is taken out; a level trim prefers
non-jewel leaves and returns a jewel to the main inventory if the socket must be removed. Not modelled: unique-item
generation, conditional mods, radius/area jewels other than timeless, cluster jewels and abyss sockets. Timeless jewels
are implemented for the item, radius tree and node stats; `/timeless` creates them, and the conqueror keystones'
special mechanics remain separate work. See [timeless-jewels.md](../game/timeless-jewels.md). The complete unique-jewel
catalogue and the phased plan are in [unique-jewels.md](../game/unique-jewels.md).

The Adorned is the pilot unique jewel: `/adorned [0-1000]` creates the corrupted unique Crimson Jewel with
`CorruptedMagicJewelModEffectUnique__1` (HASH16 11126). While it is in an allocated ordinary socket, every corrupted
magic jewel in the ordinary passive sockets has each mod value multiplied by `(100 + percent) / 100` before the global
stat sum. Cluster sockets and the pre-3.25 50-150% variant are not covered.

### Ordinary-tree connectivity

`OrdinaryPassiveRules` checks the complete candidate against the selected normal or generated Phrecia graph before
`ChangePassives` saves or charges anything.
The character's implicit root comes from `PassiveSkills.Characters`, translated through `Characters.IntegerId`.
Other class starts are not paid allocations or traversal bridges.
An allocated Ascendant Path node can supply another implicit root through `display_can_take_character_start_point`.
Its value is the target's `IntegerId` directly, not its table row or `IntegerId + 1`.
For example, Path of the Marauder `24755` grants class `1`; its root is resolved from the extracted tables.

Traversal follows undirected graph links through allocated ordinary nodes.
Masteries may be reached from an allocated notable but cannot connect other branches.
Proxy passives and expansion nodes are refused until actual cluster-jewel topology is implemented.
Ordinary large jewel sockets remain allocatable.
Allocation batches may arrive in any order; only their final connected set matters.
The same check covers mastery selection, regret/gold refunds, development commands and family changes.
It runs after the proposed ascendancy change, so refunding a Path grant cannot orphan ordinary nodes.

On loading, validation precedes normalization and legacy gold migration.
An invalid saved tree is refused with its original save retained.
If a valid tree exceeds a lower level's budget, trimming removes the latest safely removable leaf rather than
blindly deleting the last listed node.
Mastery effects belonging to removed nodes are removed with them.
Identity, ordinary/ascendancy allocations and refund payment still share the existing save transaction and stale-save
comparison.

### Main ascendancies

`AscendancyCatalog` joins the exact target's Ascendancy/Characters/PassiveSkills tables with the generated PSG
topology (`data/passive-skill-graphs.json`, extraction manifest entry `passive-graphs`). It retains the 21 ordinary
choices, including all ordinary Scion alternatives; a loaded family module adds its own through
`IAscendancyFamilyPolicy.Tree`. The durable identity is family + stable table Id +
revision, not a packed class byte or a table row. See [the feature and limitations](../game/ascendancies.md).

`MainAscendancy` stores that identity, its own allocated nodes and the four idempotent Labyrinth-tier awards (two
points each). Start nodes are implicit/free and are not sent as allocated nodes. 0x33 sends total earned ascendancy
points and the union of both allocated lists; the client derives spending. Nodes' `SkillPointsGranted` explicitly
add to the ordinary budget, independently of their ascendancy cost. Level trimming affects only ordinary nodes.

Refund currency has a different rule from allocation cost: a multiple-choice parent consumes one ascendancy point
and its effect consumes zero; refunding the parent costs zero regrets, the effect five. Other ascendancy nodes cost
five, ordinary and descendancy nodes one; a single-node gold respec charges the same multiples of a node's gold (Refund
All stays ordinary-only). Removing point grants or prerequisites cannot leave
overspending or orphaned ascendancy nodes. Changing the selected class/family requires an empty ascendancy allocation.

Identity, allocations, choices and refund payment commit in one save before runtime/stat publication. A passive
snapshot comparison inside the transaction prevents an old connection from overwriting newer progress. Unknown
saved revisions, nodes and graph mismatches refuse loading and preserve the original save. Real refund-currency use
refreshes the snapshot before the next allocation.

The native class byte is `baseIntegerId | ((ClassNo & 3) << 6) | ((ClassNo & 4) << 3)`; zero ClassNo is unascended.
Phrecia uses world stat 21146 in **the first** optional compact pair list of 0x1d, not 0x33's secondary-ascendancy byte.
The character's actual league and account stash are unchanged.
`/ascendancy normal <name>` chooses an ordinary class and reloads the area.
`/ascendancy_points` is a dev award shortcut.
Phrecia selection and game connections are explicitly gated pending an agreed client-compatible graph.
The installed alternate graph has older ordinary topology; this slice never installs or recovers a graph in the client.
Ordinary/unascended connections do not run an alternate-graph compatibility check.
The Ascendancy Chamber's font chooses it natively ([scope and checks](../game/ascendancies.md)).
[Native addresses, wire layout and live traces](../re/ascendancy-client-3.29.3b.md).

**Book of Skill** (`UseSkillBook`). Right-clicking one (C→S 0x58, as an Orb of Regret) uses it up and adds one extra
passive skill point (`ExtraPassivePoints`, as `/add_passive_points 1`); the book and the point are saved in one
transaction (`ItemMoves.UseForPassivePoint`), then S→C 0xbf removes the book and 0x33 shows the new point. Every
BaseItemTypes row named "Book of Skill" counts (`Metadata/Items/QuestItems/SkillBooks/Book-a1q6` … one per quest); they
are `Usable` quest items, so the client sends 0x58 for them. A **Book of Regrets** (Acts 1, 6, 9, 10) goes the Orb of
Regret's way but gives two refund points (ClientStrings `ItemFunction2RespecPoints`, "Grants two Passive Respec Points").

## 3. Loot

`ItemDrops.Roll` (our own table): normal monsters drop 1 item at 35%, magic 1–2, rare 2–4, unique 4–6, times the item
quantity. Each item is currency (35%: Scroll of Wisdom most, down to the Mirror), a gem (4%: an obtainable gem
whose DropLevel is at most the monster's level, from `GemSources`, at gem level 1 like a vendor's), a life or mana flask (8%)
or equipment (53%: a weighted slot, then any of its bases with DropLevel ≤ the monster's level, minus unique-only, event
and league bases), item level = the monster's level, +1 magic, +2 rare or unique (gems keep 1), with the type's default sockets. Equipment then rolls
unique, rare or magic, raised by item rarity. A unique is chosen among its base's by the inverse of its
`VillageUniqueDisenchantValues` value (the client's measure of a unique's rarity; `RuthlessValue` in Ruthless); where a
base's weights add up to less than 1 the rest gives a rare, and a unique outside that table does not drop.
So a Mageblood is about 840 times as rare as a Wanderlust. The 1,527 weights are world.db's `unique_weights` (a CHECK
keeps each in 0..1), with `unique_weight_overrides` on top; the client table is the fallback only while world.db is
not open. The core currency weights come from `drop_currency_weights` (the compiled table is the fallback), still
gated by each base's DropLevel. Affix spawn and generation weights (`SpawnWeight_*`, `GenerationWeight_*`, families
and tags) still load from JSON; moving them also needs the affix-pool cache cleared on reload.
One drop event's stackable items of one type become stacks up to the `CurrencyItems` StackSize (twenty-one Divine
Orbs lie as 10, 10 and 1; `ItemDrops.Stacked`).
`DropLoot` puts each as a WorldItem
([13](13-items.md) §5) 3–6 cells around the corpse, on a walkable cell when the walk map is known. `Game_DROPS=0` turns
it off. In a map, the kill also rolls the base card and scarab chances (`drop_card_chance_pct`, `drop_scarab_chance_pct`,
our own numbers, scaled by item quantity); a card or scarab pick follows the published community weights when
`drop_item_weights` covers the monster's level, and is uniform otherwise.
The client DropLevels, the current hardcoded weights, the recent patch changes and the (unimplemented) currency drop
penalty are collected in [game/currency-drops.md](../game/currency-drops.md).

## Open

- Phrecia client compatibility and special ascendancy gameplay.
  Selection/points/saves have automated coverage; this slice makes no claim that all 19 classes' gameplay works.
  See [scope and checks](../game/ascendancies.md).
- The boss areas where no experience is gained or lost.
- Quest passive-point rewards and cluster/expansion topology; ordinary and ascendancy connectivity are checked.
- Real drop pools (MonsterVarieties / area drop tables), item rarity and mods, quantity and rarity bonuses; ground
  items only exist on the connection that saw them drop.
