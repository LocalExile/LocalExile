# Cluster jewels

Cluster jewels extend the passive tree: socketed into the outer jewel sockets, they create a small cluster of passive
nodes and, for the larger sizes, more jewel sockets of their own. This page records the game's rules, the mods they
carry, and exactly what the server does with them.

Game data: `PassiveTreeExpansionJewels` (indices per size), `PassiveJewelSlots` (the pane's expansion cells),
`PassiveSkills` (`IsExpansion` rows), `Mods` (domain 21, `ClusterJewel`). The full generated list of the
301 notables and 42 small-passive themes, with a works/partial/inert note for each, is
[cluster-jewel-list.md](cluster-jewel-list.md).

## Sizes

| Size | Passive skills (sockets included) | Jewel sockets | Notables | Base type |
|---|---:|---:|---:|---|
| Small | 2-3 | 1 | 1 | `Metadata/Items/Jewels/JewelPassiveTreeExpansionSmall` |
| Medium | 4-6 | 1 | 2 | `Metadata/Items/Jewels/JewelPassiveTreeExpansionMedium` |
| Large | 8-12 | 2 | 3 | `Metadata/Items/Jewels/JewelPassiveTreeExpansionLarge` |

A non-unique cluster jewel carries one enchantment for its passives, and a medium or large one a second for its
sockets (one and two respectively since 3.11.1; a legacy large one says one). The server takes the socket count from
that enchantment, and only a jewel made before it wrote the enchantment falls back to its size's count. Its affixes add
notables, more to the small passives ("also grant") or their effect.

### The theme

"Adds N Passive Skills" (`JewelExpansionPassiveNodes`) has two values. The second is the count. The first is the
theme: **a `PassiveTreeExpansionSkills` row plus one**, 0 for none. Each of the 55 rows is a small passive, its
mastery, a tag and the size it is for (rows 0-16 large, 17-37 medium, 38-54 small). The client words the value itself
(`tree_expansion_jewel_passive` in the stat descriptions): 13 reads "Added Small Passive Skills grant: 12% increased
Fire Damage". From it the client makes the small passives ("Fire Damage", with the row's stats) and puts the mastery in
the middle of the ring; the server grants those stats from the same row. The row's tag is the jewel's: the notables that
can roll with a theme have a spawn weight for that tag only, so the affix pool of a jewel includes its theme's tag.

With 0 the client draws every small passive as the empty "Nothingness" (`affliction_empty_node_`) and the item shows no
"grant" line, whatever the rarity: a rare jewel without affixes drew the same nodes as a normal one. An "also grant"
mod still shows on those empty nodes (+3 to maximum Life). The server wrote 0 until it knew the themes, with an "also
grant" mod in the enchant list in the theme's place; such a jewel keeps working as it did.

Seen on the passive tree screen with jewels of value 0, 12 and 13 in tree cell 20; a jewel with value 13, 8 passives,
two sockets, two fire notables and an "also grant" suffix drew its two notables, four "Fire Damage" passives each with
the suffix's life, two sockets and the fire mastery, and read as the game's own item does.

A new item of a cluster base gets these enchantments as it is made (`ItemCatalog.Create`): a theme of its size (not one
whose tag says `old_do_not_use`), a count in the base's range and the size's sockets. The game's own weights for the
theme and the count are not published (no weight column in `PassiveTreeExpansionSkills`, none on the
`JewelExpansionPassiveNodes` mod, none in Craft of Exile's or poedb's cluster data, 2026-12-04); each is as likely as
another.

The client builds the layout from the **cell's size** (`PassiveTreeExpansionJewels` keyed by the base type), not from the
jewel's: a large cell has 8-12 nodes of which 2 are sockets, a medium 4-6 of which 1, a small 2-3 of which 1. The
"Adds N Passive Skills" count is that total, so a large "8 passives, 2 sockets" jewel has 6 small/notable passives and
its 2 sockets are 2 of the 8. A cluster jewel of a **smaller** size also fits a larger socket (small < medium < large):
the client pads the missing positions with the empty `affliction_empty_node_` ("Nothingness") node, which the player can
allocate for nothing. The server allows that (`ClusterSize(item) <= ClusterCellSize(cell)`); only the jewel's own
passives give stats.

Voices, the unique large cluster jewel, is the exception the server uses as its pilot: it adds **three** jewel sockets
(`local_jewel_expansion_jewels_count_override`) plus 1, 3, 5 or 7 empty passives, so all its sockets cost 4/5/7/8 points.

## Sockets and nesting

- A tree's outer (large) jewel socket takes a **large** cluster jewel, or a normal jewel.
- A **large** cluster jewel's sockets take a **medium** cluster jewel, or a normal jewel.
- A **medium** cluster jewel's socket takes a **small** cluster jewel, or a normal jewel.
- A **small** cluster jewel has one socket position in its template (index 4), but no pane cell opens for it: it is a
  stat-less node in the small's layout, not a cluster-jewel socket.
- A cluster jewel of a smaller size fits a larger socket (small into medium or large, medium into large). The client pads
  the cell with empty nodes, so only the jewel's own passives count. When a **medium** cluster jewel is socketed directly
  in an outer large tree socket, the client (`FUN_141f16a00`) attaches its single socket to the middle child's grandchild
  cell (`ClusterIndex 1 -> 0`: cells `11 -> 25`, `12 -> 31`, `13 -> 37`, `15 -> 43`, `17 -> 49`, `20 -> 55`), leaving the
  intermediate medium cell empty so the opened socket carries the small size.
- Normal jewels (ordinary, magic, rare, unique) can go into any of them; abyss jewels are a separate item class.
- The client numbers the socket cells of a large jewel 51, 52 and 53 whatever its socket count (it offers 53 even for a
  two-socket large). Its two **real** sockets are attached to its first and third child slots (cells 51 and 53), not
  51 and 52; the server accepts any of a parent's expansion cells and lets the client's layout decide which one it opens.
  A legacy one-socket large has its socket in the middle (template index 6, cell 52), as Path of Building's
  `PassiveSpec:BuildSubgraph` places it; not measured live (`scripts/re/frida/trace-cluster-ids.js`).

## Other rules

- **Points**: every cluster passive costs a point like a tree passive.
- **Refund Subtree** (client 3.29.3c/d, static RE 2026-12-04): right-clicking a socketed cluster jewel calls slot +0x4a8
  of the socket's one-cell grid, `0x140305a80`. With none of the jewel's own nodes allocated, or a jewel in one of its
  own sockets, it sends the ordinary C→S 0x28 pick-up at once (the server refuses the second case). Otherwise it counts
  the cost with `0x141f034e0`: the sum of each allocated own node's PassiveSkills cost (+0xb2): **1 for a jewel socket
  or a keystone, 0 for a small or a notable** (nested jewels' nodes are another graph and do not count), so 0 to 3
  refund points (the wiki's "one point if a socket or keystone was allocated" undercounts two sockets). It shows Free,
  "1 refund point" or "{0} refund points"; with too few points "Not enough refund points!" and nothing is sent. On Yes
  it sends the same 0x28. The server then removes every own node of the jewel (each returns its passive point), spends
  the points, and sends the tree (0x33) **before** the 0xbf pair: once the jewel leaves, the client drops its graph and
  its 0x33 diff skips ids of a slot without one, so later it could not clear them
  (`PassiveAllocation::IsAllocatedLeaf`). A swap (0x4a, 0x2a) has no dialog: refused while own nodes are allocated, free
  otherwise. On the right-click pick-up a stale id in the jewel's block goes with it for free. A Ctrl+click of a
  socketed jewel into the stash (0xe0/0xe1) or into a sell or trade offer (0xb2–0xb5) is refused. Refunding one cluster
  socket or keystone through 0x36 costs what the client charges (`0x141f01860`, gold variant `0x141f018f0`): 1 refund
  point, or with the gold flag one passive's gold; a small or a notable is free; a socket that holds a jewel is refused.
  Not handled: the controller UI's quick unequip, C→S 0x2c after the same dialog (slot +0x4d0; 13 bytes: u32 inventory,
  u32 item, u8 1 = out of a non-main inventory, u8 0, u8 0). Only the controller input mode sends 0x2c (four senders,
  all gated on it; the PC Ctrl+click mover `0x14030e970` never does), the client awaits nothing, and the jewel most
  likely goes to the main inventory rather than the cursor (static RE 2026-12-05, not checked live); the server
  handles 0x2c for no inventory yet.
- **Notables**: one jewel never has the same notable twice; the same notable in two jewels stacks.
- **Radius**: cluster passives are never in the radius of a jewel, and a radius jewel socketed into a cluster jewel
  socket has no radius effect, a Passage jewel's bypass included (poewiki "Cluster jewel"); it may still be socketed
  there, and the client only warns (`PassiveNodeExpansionJewelRadiusWarning`: "Jewel Radius will not function in a
  Socket added by a Cluster Jewel"). A timeless jewel stays refused there (not checked). Path of Building precomputes
  `socket.nodesInRadius` in `PassiveTree.lua` before `PassiveSpec:BuildClusterJewelGraphs` adds the synthetic cluster
  nodes, so its radius functions do not see them either; the client also draws cluster passives in the separate
  PassiveJewels pane.
- **Refunds**: a socket that still holds a jewel cannot be refunded until the jewel is taken out (the client has no
  automatic return).
- **Taking a nested jewel out**: only the leaving jewel's own nodes are refunded with it. A nested cluster jewel (in an
  expansion cell of another cluster) leaves even while the outer jewel keeps all of its passives allocated; the outer
  jewel can only leave once its cells are empty.

## Mods

`Mods` holds 532 cluster-jewel mods (domain 21). They are the whole vocabulary of a cluster jewel:

| Kind | Mods | Stat | What it does |
|---|---:|---|---|
| Notables | 301 | `local_affliction_notable_<name>` | "1 Added Passive Skill is <notable>". Every mod has a matching `affliction_notable_<name>` row in `PassiveSkills` (300 distinct names; one duplicate row) that carries the notable's stats. |
| Small-passive grants ("also grant") | 211 | `local_affliction_jewel_small_nodes_grant_<stat>` | "Added Small Passive Skills also grant: ...", affixes, 42 distinct stats, three tiers each (`+2-3`, `+4-7`, `+8-10` life and so on). The theme itself is not one of these: it is the first value of "Adds N Passive Skills". |
| Keystones | 7 | `local_jewel_expansion_keystone_<name>` | Lone Messenger, Disciple of Kitava, Nature's Patience, Secrets of Suffering, Kineticism, Veteran's Awareness, Hollow Palm Technique. |
| Small-passive effect | 2 | `local_affliction_jewel_small_nodes_have_effect_+%` | 25% or 35% increased effect of the small passives. |
| Structure (enchantments) | 11 | `local_jewel_expansion_passive_node_count`, `local_jewel_expansion_jewels_count`, `local_jewel_expansion_passive_node_index`, `local_unique_jewel_grants_x_empty_passives` | "Adds N Passive Skills", the jewel sockets, and Voices' empty passives. |

The theme, the notables and the keystones are *inputs* to the cluster the client generates: it builds the small passives
from the theme (adding the "also grant" mods to each) and the notable/keystone nodes from those mods, and the player
allocates them like tree passives.

## What works and what does not

Rules, as a checklist:

| Rule | Status |
|---|---|
| A cluster jewel goes into a large tree socket (pane cells 11, 12, 13, 15, 17, 20) | **works** |
| A cluster jewel opens only the cluster sockets it has (Voices 3, else its socket enchantment: large 2, legacy large 1, medium 1, small 0; the small template's socket is a stat-less node) | **works**; the legacy large's middle socket follows Path of Building, not a live trace |
| Nesting by size: a cluster jewel fits only a socket of its own size (large tree socket → large, large jewel's sockets → medium, medium one's socket → small) | **works** |
| A normal jewel (ordinary/magic/rare/unique) in any open cluster socket counts like a tree jewel | **works** |
| Removing a cluster jewel needs its own sockets empty; with own nodes allocated it refunds them (Refund Subtree: 1 refund point per allocated socket or keystone) | **works** for the right-click pick-up (0x33 before the 0xbf pair); a swap is refused while own nodes are allocated; not traced live |
| The cluster's passive points are refunded when a passive is refunded (C→S 0x36, expansion flag) | **works**: the client drops the node itself and the point returns; a socket or keystone costs a refund point or its gold, a socket holding a jewel is refused (cost not traced live) |
| `/cluster_jewel` and `/voices` make a real item the client draws (enchantments, notables) | **works** (dev source only) |
| Allocating the cluster's passives costs points | **works**: a point each, counted in the tree message's unspent; the ids ride in its third list and are saved with the character (see below) |
| Cluster notables, small passives and keystones give their stats | **partly**: a tree-socket cluster gives the theme on each small passive as it is taken, nothing on a socket, and its notables' rows once all of its passives are allocated. A measured 4-passive medium in an expansion cell gives the theme on each of its smalls and nothing on its socket; other expansion-cell shapes count once all passives are allocated. A single-keystone small grants its keystone, whose effect the server models (see the [list](cluster-jewel-list.md)) |
| One copy of a notable per jewel, the same notable stacked across jewels | **no**: notables are not tracked |
| Cluster passives are never in another jewel's radius; a radius jewel may go in a cluster socket and has no radius there | **works**: Path of Building precomputes each socket's `nodesInRadius` before `BuildClusterJewelGraphs` adds the cluster nodes, and the client draws them in a separate pane; the server's radius query covers only the ordinary PSG |
| Abyss jewels in cluster sockets | **no**: abyss sockets live on items, out of scope |
| Refracting Fog (action `reroll_cluster_type_enchant_mod_action`) gives an uncorrupted, unmirrored cluster jewel a theme of its size at random, possibly the one it had (a 3.28 Fog can leave the theme unchanged); count, sockets and affixes stay | **works** where the Delirium module is loaded (`RefractingFog`); each theme of the size is as likely, the current one included, as for a new jewel's theme; unique cluster jewels (Voices and the rest) have no theme enchantment and are refused; notables that no longer match the theme stay, as in the game (poewiki: the Fog keeps all other modifiers, allowing otherwise impossible combinations); a later Exalted Orb, Orb of Augmentation or Regal Orb rolls notables of the new theme (`ItemRolls.ItemPool` reads the current theme), so a Fogged jewel can carry notables of two themes |
| Vendor recipe (5 magic or 5 rare of one size for one new unidentified jewel of that size and rarity, lowest item level, new enchantments and affixes, corruption not kept) | **works**: the general five-matching-bases recipe (`Rules.VendorRecipes.cs`) makes the output as a new item, so it gets a new theme and count |

Mods, kind by kind:

| Kind | Works | Missing |
|---|---|---|
| **Notables** (301) | Every notable's `affliction_notable_*` row is added once all of the jewel's passives are allocated (the sum does not need their positions). All 301 have a row. The generated list marks 42 with every stat read, 118 partial (condition or unread stat) and 141 with no read stat; a partly allocated cluster has no notable stats yet. | The server applies the row generically, but conditional or minion/trap/totem stats may have no consumer. |
| **Small passives** (the theme, and 211 "also grant" mods of 42 stats) | Each allocated small passive grants the theme's own stats (its `PassiveSkills` row) and the jewel's "also grant" mods (`ClusterJewelStats.ThemeStats` translates the granted stat: `..._grant_str` is `additional_strength`, `..._grant_fire_resistance_%` is `base_fire_damage_resistance_%`…; 20 of the 42 are translated). | Sockets are assumed to be taken last, so a partly allocated cluster may count one as a small passive; the other 22 "also grant" stats (per-skill-type speeds, minion and totem grants and the like) are not translated, and a theme's stat counts only where the server reads that stat. |
| **Small-passive effect** (2) | **works** for the theme: `local_affliction_jewel_small_nodes_have_effect_+%` scales it on every small passive of a fully allocated cluster. | Not applied to the notables (they are not small passives). |
| **Keystones** (7) | **works**: one node at template index zero grants its `keystone_*` stat on allocation, and all seven effects match the client's stat descriptions. | Unmapped cells grant the keystone once all non-socket passives are allocated. |
| **Structure** (11) | **works**: a new jewel has its theme, count and sockets; `/voices` writes its override and empty passives; the socket counts drive which cells open. | The theme and the count are picked evenly, not by the game's weights. |

A single-keystone small cluster in tree cell 20 constructs node 199 (block 195, start 4, template index 0). In nested cell 51 it constructs node 208 (position 3, block 207). Only allocated host sockets grant cluster stats.

How much of the notables' data the server could already use: their 301 rows carry 685 stat entries in 468 distinct
stats. The generated [list](cluster-jewel-list.md) marks each notable conservatively from the source consumers; 42
notables have every stat read, 118 are partial (a conditional stat or an unread stat) and 141 have no read stat. The
unread part is mostly conditional (`..._if_...`, `..._while_...`), minion/totem/trap stats or panel-only, so a notable
can still be partly inert even after the mapping.

## The client's cluster node ids

The client sends the allocated cluster nodes as small ids (196, 198, 202, 206 for a Voices), not `PassiveSkillGraphId`s.
The set mirrors the client's own (0x34 adds, 0x36 refunds) and is **saved with the character**, so a relog restores it:
the block base is fixed per pane cell and the layout is deterministic for the same jewel, so the ids the client builds
again are the same. On load the server only keeps as many as the socketed cluster jewels still have room for
(`ClusterNodeBudget`: the `Adds N Passive Skills` count per jewel, or Voices' empty passives plus its sockets; a jewel
in another cluster jewel's socket counts when the saved ids hold its parent's socket node) and drops
them all when no cluster jewel is socketed; every load also drops the ids no socketed jewel's layout has (a socket
given up by the trims returns its jewel first), and saves that. A cluster jewel leaves with allocated passives only
through Refund Subtree (above), whose tree goes out before the jewel leaves: a tree that lists nodes of a jewel the
client no longer has crashes it in `PassiveAllocation::IsAllocatedLeaf`.

The ids come from the client's own node-id function (`FUN_141f15060`; the generator is `FUN_141f16a00` and the
constructor `FUN_141f17de0`, all decompiled after the full analysis and traced live with
`scripts/re/frida/trace-cluster-ids.js`):

- the block base is `39 * ClusterIndex` for a jewel in a tree socket (cell 20, index 5, uses 195);
- a child of one (a large jewel's socket cell) adds `9 * its ClusterIndex + 12` (cell 51 -> 207, cell 53 -> 225);
- a grandchild (a medium jewel's socket cell) adds 6.

The node's ring position is `(StartIndices[size] + templateIndex) % TotalIndices`, where `size` is the **jewel's** own
size (not the cell's); the id is the base plus that position. A tree-socket large jewel keeps the full 12-slot ring: the
`PassiveTreeExpansionJewels` template lists give the smalls, the sockets (the first socket positions) and the notable
positions (the first free notable positions in ascending order). Cell 20's 8/2 therefore uses smalls 195, 197 and 202,
sockets 198 and 206 and notables 196, 200 and 204.

A jewel in an **expansion cell** is compressed onto half the ring (the client draws its nodes on a 16-slot orbit and the
id is the base plus `position / 2`); the full ring is kept only in a large cell (a tree socket). Its nodes are laid
evenly around it: a 4-passive medium uses template indices 0, 3, 6 and 9, its own socket on the template's socket index
(6) and the other three small. Measured: the medium in cell 51 gives 208, 209 and 211 (smalls) and 212 (socket); the
same jewel in cell 53 gives 225, 228 and 229 and the socket 226. Medium rings use the template priorities with
four/five-node remapping: small index 4 becomes 3 for both, and index 8 becomes 9 for four nodes. Four-node notable
indices 10/2 become 9/3; two notables without a socket instead use 4/8. Native constructor captures at cell 51 give
208/209/211/212 for four passives, add 207 for five, and add 210 for six. These shapes are mapped even without
notables, so an allocated route through them contributes to Split Personality.

A **smaller jewel in a larger cell** keeps its own template but uses the cell's base and the cell's start for its size.
Measured with a rare small in the large tree socket 17 (base 156, cell start for size 0 is 5): the small's 6-ring
indices 0/2/4 give **157 and 161 as theme smalls and 159 as its first notable** (Prodigious Defence); the extra notable
mods are inert.

The six tree sockets use the same formula: cells 11, 12, 13, 15, 17 and 20 have ClusterIndex 0-5, so their blocks start at
0, 39, 78, 117, 156 and 195. Verified live on the first one (cell 11, base 0): a large 8/2 jewel, a medium in its cell 21
(base `0 + 0*9 + 12 = 12`) and a blue small in the medium's cell 24 (base `12 + 6 = 18`); allocating the small's 18/19
added the theme (7 life each) and 20 was Fettle. The other four tree sockets are not allocated on the test character, so
their blocks are covered by the shared formula rather than a live check.

A **small** cluster jewel is built by the client when it has a notable (a blue or yellow one): the small template has a
single notable position (index 4), so the client shows the first notable and the other two ring positions are theme
smalls; extra notable mods are inert and the jewel's own socket is not used (the small template's socket index shares
position 4). Measured live (a rare small with Fettle, Prodigious Defence and Advance Guard in cell 54): base
`207 + 6 = 213`, the notable at **213** and the theme smalls at **214/215**; in the medium cell 53 the same jewel uses
**225/227** (smalls) and **226** (its notable); in the large tree socket 17 it uses **157/161** (smalls) and **159**
(notable). A Normal, theme-only small drew no graph in our test, so only the notable shapes are mapped.

The jewels of these measurements had no theme (value 0), so the client called their smalls "Nothingness" and showed the
"also grant" mod on them (+7 maximum Life); a theme changes the smalls' name and stats, not where a node sits. So each
small passive grants the theme and the "also grant" mods as it is allocated, a socket grants nothing, and
each notable position applies the row of the notable the layout puts there (the jewel's notables in the order of their
Stats.dat row: for Fettle, Prodigious Defence and Advance Guard, Prodigious at 204, Advance at 196 and Fettle at 200).

What the client's map shows (live dump, hooking the resolver `0x1422e02b0`): the tree's id -> node table is a flat
hash map (`[[resolver context] + 0x28] + 0x60`, FNV-1a over the two id bytes, probes of `0x100`, 16-byte entries whose
first u16 is the id) with **5706 entries keyed by the real `PassiveSkillGraphId`s**. The expansion nodes live in a second
map on the tree (`tree + 0x2b0`, keyed by the `PassiveJewelSlots` row, one graph per socketed cluster jewel), so a
cluster id can *collide* with a tree id: the client tells them apart through the `expansion` flag, and a tree message
that carries them in the wrong list makes it resolve a tree node and fail (`PassiveAllocation::IsAllocatedLeaf`). That
is why sending them for a jewel the client has no layout for crashes it.

The 0x33 handler (`0x141ef8f70`), the node apply/refund functions (`0x141efd280`, `0x141efd490`), the id function and
the generator were decompiled with Ghidra (project `Tools/ghidra-projects/poe3293`, `-noanalysis` read-only runs); the
id function is also hooked live by `scripts/re/frida/trace-cluster-ids.js`, which logs `(slot, size, position, id)` for
every expansion node and is the quickest way to check a new shape.

## Code

- `PassiveTree.cs`: `JewelNodeForSlot`, `ClusterNodeForSlot`, `ClusterSlots`, `ClusterParent`, `ClusterCellSize`,
  `IsLargeJewelSlot`.
- `Modules/Core/Game/Item/Items.cs`: `ClusterSize`, `ClusterSocketCount`, `ClusterPassiveCount`, `ClusterNodeBudget`,
  `ClusterJewelSocketed`, `JewelFitsCell`, `ClusterSlotOpen`, `PassiveJewelRefusal`, `ClusterRemovalRefusal`,
  `SpendClusterRemoval`, `CreateClusterJewel`, `CreateVoices`.
- `Modules/Core/Game/Passive/Progression.cs`: cluster jewel nodes in the passive point budget and in 0x33; `ChangeClusterPassive` (which
  also saves the set and refreshes the stats).
- `src/GameServer.Gateway/Item/ClusterJewels.cs`: the themes and bases from the client's tables, a jewel's theme
  (`ThemeOf`), the enchantments of a new one (`Base.Roll`, `Base.Enchants`) and `Create`; `ItemRolls.Pool` adds the
  theme's tag.
- `ClusterJewelLayout.cs`: the client's layout for a jewel in a tree socket. `ClusterJewelStats.cs`: each mapped
  node's stats, and the full-allocation count for an expansion cell. `CharacterSaves.ClusterPassives` keeps the client's ids across sessions.
- The Gateway logs every cluster node allocation/refund and the `passive jewel stats: life N, mana N, A/B cluster
  node(s)` line; the character's chat has no per-node debug line.
- `scripts/dev/jewel_selftest.py`: an end-to-end check on the logged-in client (insert/remove a cluster jewel with no
  node, the small/notable stats of a large cluster on the measured cell-20 layout, a medium cluster in a large one's
  socket, a normal jewel with +80 life in a cluster socket) through `scripts/dev/client_control.py`, whose
  `passive:allocate`/`passive:refund` send the same 0x34/0x36 the client does. It reads the Gateway's
  `passive jewel stats: life N, mana N, A/B cluster node(s)` line. The theme is flat life, so the panel shows more than
  the tooltip's value when the character has increased maximum life (a 7-life small passive was +21 on a +200% build).
