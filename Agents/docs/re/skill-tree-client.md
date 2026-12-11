# The client's passive skill tree, ascendancy and skill screen (3.29.3c)

Evidence: the decompiled bodies in `F:/LocalExile-RE-Database/data/decomp.db` (the same
`.text` as the 3.29.3c release, SHA-256 `cc8aa383…`), the database at
`data/re.db`, and the extracted client tables in `data/tables/`. Addresses are image
base `0x140000000`. Every claim below carries its evidence class; the four classes and
their meaning are in `localexile-re-database` §5.

The passive skill tree is **not one contiguous block** in the client. `0x1409c0000` is
the start of a UI translation unit that holds the skill-tree screens, their graphics and
their table loaders, and the same unit also holds shop, chat, options and an `std::regex`
engine. The tree's own **data model** (`Skills::PassiveSkillGraph`, the PSG decoder) lives
in a different translation unit near `0x140b69800`. This document maps the UI-region code
and the data it drives, and records the GGPK relationships.

## 1. The region and what is in it

`0x1409c0000..0x140a20000` holds 1,023 decompiled functions; 707 of them are already
named in the address index and 318 are still `FUN_*`. The skill-tree part is:

| address | what it is |
|---|---|
| `0x1409c0000..0x1409c2000` | generic keyed-callback registration, STL/`unordered_map` helpers, UI-asset containers — shared, not skill-specific |
| `0x1409c2000..0x1409c5000` | rectangle/UI-asset records, callback registration; the first skill reference is `PassiveJewelSlots`/`PassiveSkillTrees` cache getters at `0x1409c0ac0`, `0x1409c0b00`, `0x1409c3240` |
| `0x1409c5000..0x1409d0000` | tree-node record teardown, jewel-slot tables, `PassiveSkill*` / `AlternateTree*` / `UIArtAscendancy` table cache getters and loaders |
| `0x1409d0000..0x1409e0000` | the passive screen itself: setup, connection art, respec panel, point counters, panel state, zoom, top-menu passive icon, ascendancy deficit/requirement text, Thread-of-Hope art |
| `0x1409e0000..0x1409f6800` | tree graphics builder, node-frame/connection-art setters, stat-category and build-file logic, `Thread of Hope` effect |
| `0x1409f6800..0x140a00000` | shop / payment / chat UI — **out of scope** for the skill module |
| `0x140a00000..0x140a10000` | shop JSON, payment packages, `std::regex` internals — **out of scope** |
| `0x140a10000..0x140a13000` | the passive screen panel cluster: `PassiveSkillScreenBase`, `PassiveSkillPanelBase_Gamepad`, `PassiveSkillSearchBar`, `PassiveSkillTreeBuildOptions`, `GoldenThreadOfHopeEffect` |

The RTTI descriptors in the region name the classes that own the UI, all under
`UI::Controls::InGame::` (`read-in-build`, from `Agents/docs/re/rtti.json`):

- `PassiveSkillGraphView` — `RenderPassiveSkillNodes`, `ApplyChange`, `ApplyChanges`,
  `ApplyItemFromCursor`, `ApplyItemFromCharacterInventorySet`, `ApplyItemToPassiveInternal`,
  `CancelChanges`, `ForEachNode`, `PlayMasteryOverrideEffect`, `SetClientInstanceSession`,
  `GameCursorStateChanged`;
- `PassiveSkillScreenBase` — `RespecAllClickedHandler`, `ApplyChangesClickedHandler`,
  `ResetPassivesClickedHandler`;
- `PassiveSkillPanelBase_Gamepad` — `OnPreControllerEvent`, `PanelSwitchingFailed`,
  `DoConfirmedHide`, `ResetPassivesClickedHandler`;
- `PassiveSkillsScreenPanel`, `PassiveSkillSearchBar`, `PassiveSkillTreeBuildOptions`
  (`UpdatePassiveInfo`, `GetCurrentlyDisplayedHashes`, `ClearCurrentBuild`);
- `PassiveSkillGraphControl` / `PassiveSkillGraphControlAscendancy`,
  `PassiveSkillNodeControl`, `GoldenThreadOfHopeEffect` (`OnPassiveUpdated`).

RTTI names carry no address: they are a word list for reading pseudocode, not symbols
(`localexile-client-static-re` §4, §6.5).

## 2. Data: the graph and the tables

### 2.1 `PassiveSkillTrees.dat` selects which PSG graph

`0x141ecc000` (`read-in-disassembler`) is the graph selector. Its body is decisive:

```text
if (world + 0xd0 == 0x27)                    // Royale
    row = 1;
else {
    v = (world + 0x120)->vtable(+0x120, 0x529a)   // stat 0x529a (21146)
    row = v == 0 ? 0 : 4;                    // Default or DefaultAltAscendancies
}
getPassiveSkillTreesRow(row)
```

`PassiveSkillTrees.dat` has 7 rows (`read-in-build`); row 0 is `Default`, row 1 `Royale`,
row 4 `DefaultAltAscendancies`. The rows carry a graph path and a background colour; the
`0x529a` world stat is `league_enable_alt_ascendancies` (`Stats.dat` row 21145, so the
client key is 21146) — this is the same selector the 3.29.3b ascendancy study documents
(`ascendancy-client-3.29.3b.md`), and it is unchanged in 3.29.3c.

### 2.2 The PSG decode chain

The graph files are loaded and decoded by a chain that is **outside** this region:

| va | role | evidence |
|---|---|---|
| `0x140b69800` | `PassiveSkillGraph` constructor; loads the path `Metadata/PassiveSkillGraph` (0x1a chars) and calls the loader | read-in-disassembler |
| `0x140b82900` | cached loader (path hash, critical section) | read-in-disassembler |
| `0x140b84a40` | the named allocator `Skills::PassiveSkillGraph>(void)` cache entry | read-in-disassembler |
| `0x140b865e0` | wide-string → narrow adapter feeding the parser | read-in-disassembler |
| `0x141f10de0` | PSG parser (fills the graph object's fields, calls `PassiveSkills.dat`) | read-in-disassembler |
| `0x140b6e6a0` | the constructor's caller (builds the graph) | read-in-disassembler |

The on-disk format is the PoE1 version-3 PSG layout (`u8 version=3`, orbit sizes, root
ids, then groups of `(x, y, association, backgroundOverride, jewelPositionReference)`
and their nodes) — documented with its two round-trip hashes in
`ascendancy-client-3.29.3b.md` §"Exact PSG format and extraction". The files exist in the
GGPK index as `metadata/passiveskillgraph.psg`,
`metadata/alternateskillgraphs/royalepassiveskillgraph.psg` and
`metadata/alternateskillgraphs/customascendancypassiveskillgraph.psg` (with matching
`.json`), all read-only confirmed (`read-in-build`, ggpk index).

### 2.3 The art tables

The passive screen's appearance is driven by these client tables (schemas read from
`data/tables/*.json`, `read-in-build`):

| table | rows | what it holds |
|---|---|---|
| `PassiveSkillTreeNodeFrameArt` | 12 | node frame `Normal` / `CanAllocate` / `Active` / `Mask` / `Header` art paths, per frame size (`CharacterSmall`, `Atlas`, `Ascendancy`, …) |
| `PassiveSkillTreeConnectionArt` | 1 | `Normal` / `Intermediate` / `Active` / `Mask` / `Ornament1` / `Ornament2` curves, e.g. `Art/2DArt/PassiveTree/AbyssPassiveSkillScreenCurves…` |
| `PassiveSkillTreeUIArt` | 3 | per-screen `Ornament`, `BackgroundArt`, `PassiveFrame`, `NotableFrame`, `KeystoneFrame` |
| `PassiveSkillTreeUIArtAscendancy` | 15 | ascendancy-screen art |
| `UIArtAscendancy` | 15 | ascendancy art |
| `PassiveSkillTreeGroupBackgroundArt` | 2 | group background art |
| `PassiveSkillTreeNodeSounds` | 1 | node sound paths |
| `PassiveSkillTreeConnectionArtDescriptions` | 1 | connection art descriptions |

The loaders for these tables are named by the table they ask for: `0x1409ca350`
(`MavenJewelRadiusKeystones`), `0x1409ca550` (`PassiveSkillTattoos`), `0x1409ca950`
(`AlternateTreeArt`), `0x1409cab50` (`AlternateTreeVersions`), `0x1409cad50`
(`PassiveSkillTreeConnectionArt`), `0x1409cb150` (`UIArtAscendancy`), `0x1409cb350`
(`PassiveSkillTreeUIArtAscendancy`), `0x1409cb750` (`PassiveSkillTrees`),
`0x140a13950` (`PassiveSkillTreeConnectionArtDescriptions`), `0x140a13f50`
(`PassiveSkillStatCategories`). Each goes through the shared named-allocator cache
(`0x1400f07f0("Loaders::X>(void)", …)`, read-in-disassembler).

## 3. Mechanisms

### 3.1 The tree graphics builder

`0x1409e74c0` is the heart of the visible tree. It is 14,131 bytes, 2,191 lines, 55
callees (`read-in-disassembler`), and its string set is the whole passive-tree art
catalogue: frame masks (`NodeFrameMask.dds`, `JewelSocketFrameMask.dds`,
`AtlasKeystoneFrameMask.dds`, `KeystoneFrameMask.dds`, `AtlasWormholeFrameMask.dds`,
`ExpansionJewelSocketFrameMask.dds`), socket art (`PassiveSkillScreenJewelSocket{Normal,
CanAllocate,Active}`, the `…Alt{,Blue}…` variants), frame art per state
(`PassiveFrame{Normal,Active,CanAllocate}Blue`, `NotableFrame…`,
`AscendancyFrame…Small/Large…`, `BlightedNotableFrame…`), and the Atlas/Breach variants
(`AtlasWormholeFrameActive`, `BreachTreePassiveSkillScreenStartingPoint`,
`JewelSocketClusterAlt…`). It selects the per-state frame for every node kind, so the
tree's look is a data-driven switch over these tables plus the frame art.

### 3.2 Jewel-socket art

`0x1409eb8a0` (`read-in-disassembler`) resolves a jewel socket's art from state 0/1/2:
`0` → `PassiveSkillScreenJewelSocketNormal`, `1` → `…CanAllocate` (with an extra
`0x42` flag), `2` → `…Active`; a wide string at object `+0x50` overrides the path. The
socket toggle handlers `0x1409cc820` (mode 2: flips the sibling slot and plays
`UIClick2Down`) and `0x1409ccc30` (mode 1: flips the slot) drive it, and
`0x1409ee3b0` is the `PassiveJewelSlots` table lookup that returns an entry index or −1.

### 3.3 Allocation, refund and the passive packets

The screen edits the client's tree copy, then sends:

| va | what it sends |
|---|---|
| `0x1409db680` | if the cache state is 1, C→S `0x0040` carrying byte `+0xc2f0`; state 0, C→S `0x0037`; then flushes (`read-in-disassembler`) |
| `0x1409db727`, `0x140a11cdb` | "Refund All" → C→S `0x37` (id only) |
| `0x140a11930`, `0x140a11ab0` | C→S `0x0038` (sends `0x41` then `0x38`) |

`0x0037 RefundAllPassivesId`, `0x0038 ResetAllPassivesId`, `0x0040 AtlasRefundAllId`,
`0x0041 AtlasTreeWidgetId` are all `c2s` instance messages (`read-in-build`,
`server_message`). The **S→C** side that carries the tree back is `0x0033
CharacterPassivesId` (dispatcher case `0xf`, handler `0x141ef8f70`), documented with its
full field layout — allocated nodes, ascendancy points, descendancy layer, cluster-jewel
nodes, mastery effects and applied tattoos — in `Agents/docs/protocol/15-progression.md`
§2. The allocation/refund validation (connectivity, budget) is client code around
`0x141efc8d0`–`0x141efd970`, outside this region.

### 3.4 Ascendancy presentation

`0x1409d8d70` is the "Ascendancy zoom step": it zooms the selected ascendancy tree and
plays the `AscendancyZoom` sound (`read-in-disassembler`). `0x1409e5980` is the
ascendancy-deficit adapter (largest requirement, else subtract three cached player
attributes) and `0x1409e5ad0` builds the requirement text (`Item Requirements` header
plus unmet attribute lines). The ascendancy **identity and point-cost** logic — class
byte decode, `AscendancyKey`, `IsMultipleChoice`, the graph-selection stat — is the
3.29.3b study (`ascendancy-client-3.29.3b.md`); the client key `0x529a` it reads is the
same one `0x141ecc000` reads.

### 3.5 Thread of Hope

`0x1409f47d0` is the `GoldenThreadOfHopeEffect` constructor: it loads the knot/rope
assets and caches the passive skills between jewel radii (`read-in-disassembler`);
`0x140a10fa0` is its `OnPassiveUpdated`. This is the "golden thread" expansion feature,
driven by `PassiveTreeExpansionJewels.dat` / `PassiveTreeExpansionSkills.dat`.

### 3.6 Active skill gems (the other side of "skill")

The region also carries the skill-gem side of the UI. `0x1409e53d0` looks the
`SkillGem` component up by interned key. The `SkillGems.dat` table is read at
`0x14170a8c0`, `0x141719ed0` and `0x1421d8d30` (`read-in-build`, `client_data_reader`).
An active skill instance is built by `0x141eedc30`
("`ActiveSkillInstance` ctor: action id from GEPL → GrantedEffect → ActiveSkill →
ActionType", read-in-disassembler) and registered by `0x141ef0f00`
("`ActiveSkillManager::SkillInstanceAdded`", read-in-disassembler). The
`ActiveSkillRequirements.dat` table is read at `0x140ad0900`, `0x140ae1e80`,
`0x140ae2010`, `0x14176e3b0`, `0x141949ac0`, `0x141b0c4a0`, `0x141ef17d0`. The
`ActionTypes` `HASH16` → action-constructor chain that turns a data row into a live
object is documented in `localexile-client-static-re` §3.

### 3.7 The passive screen is a graph of per-lambda delegate records

The passive screen does not hold its event handling as plain member functions. Most of its
callbacks are **`std::function` delegates captured inside the panel methods**, and each
capture is materialised as a small record. `0x1409c8420` (`read-in-disassembler`, verified:
`48 8d 05 … 48 89 02`) is the canonical form — a two-word `{table, receiver}` record:

```text
*param_2 = &PTR_FUN_14317f868;   // the delegate's own table
param_2[1] = *(undefined8 *)(param_1 + 8);   // the captured receiver
```

Each delegate installs its own table, whose **slot 3 is a `lea rax,[rip+X]; ret`
`type_info` getter**. The descriptor it returns carries the lambda's decorated name, e.g.
`.?AV<lambda_11>@?O@??RenderPassiveSkillNodes@PassiveSkillGraphView@InGame@Controls@UI@@…`.
That makes the owning `Class::Method` a **type string, not a guess** (`read-in-build`, from
`Agents/docs/re/rtti.json`), and it is the naming oracle for the whole translation unit.

Consequences that matter for the tree:

- **`RenderPassiveSkillNodes` is not one function.** It captures `<lambda_2>` … `<lambda_11>`
  (plus `<lambda_1>` in `ForEachNode`), each its own record type and table; a per-node draw
  step that looks "missing" is likely one of these delegate records.
- **The panel methods are instantiated per lambda too.** `PassiveSkillPanel_Console::
  PanelSwitchingFailed` owns four records (`<lambda_1>..<lambda_4>`);
  `SetClientInstanceSession` two; `GameCursorStateChanged` two;
  `ApplyItemToPassiveInternal` two.
- **Jewels are applied through a `std::function`.** The `ApplyItemToPassiveInternal` lambda
  carries `…AEBUPassiveSkillKey@Skills@@IV?$function@$$A6AXXZ@std@@`, i.e. the method takes a
  `std::function<void()>`: applying an item to a passive finishes asynchronously by
  callback, not inline. `ApplyItemFromCharacterInventorySet` has no such parameter but still
  builds a delegate record.
- **Two panels share the idiom.** The `ComboBox::SetSelectedByData<…>` records sit in the same
  shape and are **not** skill code — the idiom alone is not evidence; the slot-3 type string
  is what ties a record to the passive tree.

## 4. GGPK resource relationships

The passive-tree data layer reaches the client as table rows and PSG/art files. The
relationships:

- **`PassiveSkillTrees.dat`** → a row 0/1/4 → the PSG path → `Metadata/PassiveSkillGraph`
  or the two `Metadata/AlternateSkillGraphs/*` files. Read by `0x141ecc000`
  (`read-in-disassembler`) and the cache getter `0x1409c7b10`; loaded by `0x1409cb750`.
- **`PassiveSkills.dat`** (5,706 rows) → the tree's node records; read inside the PSG
  parser `0x141f10de0` and by `0x141ef60e0` (cache getter with `Stats`),
  `0x14216bd40`, `0x1422d6df0` (`client_data_reader`, `read-in-build`).
- **`PassiveJewelSlots.dat`** (60 rows) → socket positions; `0x1409ee3b0` lookup,
  `0x1409ed520` / `0x1409ee490` / `0x1409c41f0` / `0x1409da010` users; cache getters at
  `0x1409c0ac0`, `0x1409c0b00`, `0x1409c3240`.
- **`PassiveSkillStatCategories.dat`** (20 rows) → `0x1409f0d70` (28 calls) and
  `0x1409f32a0` (4 calls); loader `0x140a13f50`, cache getter `0x140a0fdd0`.
- **frame/connection art tables** (§2.3) → the `Art/2DArt/…` paths → GGPK files under
  `art/2dart/uiimages/ingame/…` and `art/2dart/uieffects/passiveskillscreen/…`
  (confirmed in the GGPK index, `read-in-build`). The builder `0x1409e74c0` and the
  resolver `0x1409eb8a0` consume them.
- **`MavenJewelRadiusKeystones.dat`** (48 rows) → `0x1409a9b50` and the cache getter
  `0x141f09e50`; loader `0x1409ca350`.
- **`PassiveSkillTattoos.dat`** (136 rows) → loader `0x1409ca550`, cache getter
  `0x1409c66d0`; the tattoo is carried in S→C `0x33` as
  `node | PassiveSkillOverrides.dat HASH16 << 16` (15-progression.md §2).
- **`PassiveSkillTreeConnectionArtDescriptions.dat`** → `0x1409e0080` request and
  loader `0x140a13950`; the connection-art setter `0x1409dbf60` installs it.

The full table → file → function map (all tables listed in §2.3 plus the graph files) is
in `skill-wave/t4-ggpk.md`.

## 5. Naming status

The region holds 318 still-unnamed decompiled functions. The wave named the skill-related
ones; the shop/chat/options/regex functions in the same translation unit were classified
out of scope rather than given skill names. See `skill-wave/*.jsonl` and
`skill-wave/*-notes.md` for the ledger and its coverage statement.

## 6. Contradictions and next steps

- **Dispute candidate:** `0x1409dbd40` is indexed as "Tests the tree ancestry", but its
  body branches on a control-key state (`GetKeyState(0x11)`) and a `0x46` byte in a
  `char[9]`, then calls into object `+0x440` — there is no ancestry walk. The name and the
  body disagree. Per the discipline it is **not renamed** here; it is recorded as a
  dispute for a maintainer to settle.
- The passive-tree **data model** (`PassiveSkillGraph`, the PSG decoder) is outside this
  region (`0x140b69800`–`0x141f10de0`). Any further work on the graph structure should start
  there, not in `0x1409c0000`.
- The `0x1409c0000..0x140a20000` region is a UI translation unit; roughly half of it is
  not skill code (shop, chat, options, `std::regex`). Skill coverage is therefore a
  **subset** of this region, not the whole range.
- Coverage: the mechanisms above were read from the decompiled bodies and the tables. The
  exact per-node frame-state selection inside `0x1409e74c0` (14 KB, 2,191 lines) was
  confirmed by its string set and call graph, not a line-by-line walk; a full walk is the
  obvious next step if per-node behaviour is needed.
