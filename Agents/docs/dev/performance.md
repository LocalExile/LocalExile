# Server performance: how to measure, and what was measured

Several server stacks (Auth, Patch, Gateway) often run side by side on one machine, one per worktree or agent, so a
stack's startup time, its resident memory and its CPU per busy instance all count. This note gives the repeatable
measurements and the results of the 2026-10-30 pass (branch `contrib/server-perf`).

## Hot paths

Some code runs hundreds of times a second for each player in a fight, most of it under `lock (conn.Monsters)`. A small
cost there is a large one: at 450 calls a second, 10 µs more is half a percent of a core per player, and everything
else that needs the lock waits behind it.

- **The item-stat lookup** (`CharacterStatSources`: about 450 a second in a fight, eight for one player stat snapshot)
  finds nothing changed 99.8 % of the time. Its inputs are gathered before its cache is compared, so what a feature adds
  to that gathering (`ItemConditionFlags`, the `Requalify…` steps, the `With…` chain) is paid on every call, hit or not.
  A check there remembers its answer for the inputs it was worked out from (`Game.PlainItemSum`, `WornItemSum`,
  `WornGrantsFor`, `SelfCurseConditionInputs`). A check that also updates state still runs every time: do not throttle it.
- **A new condition or stat source on that path**: (1) to learn what the worn items carry, read `Game.PlainItemSum`
  (one item) or `WornItemSum` (a set), never `ItemModStats.Sum`; (2) remember any other answer that is a pure function
  of its inputs, compared by what it was worked out from (items by reference: they are immutable records), in a
  `RuleTable` so it empties with the module; (3) take the equipment and the active items the caller already has
  instead of reading them again; (4) do not call `CharacterStatSources` to find out whether the character has the
  feature's item when the lookup that is running can hand that over.
- **Stat rules** read their inputs through the rule's `StatMap` so the graph can rerun them when an input changes.
  A `StatSourceValues` call inside a rule or outside frame updates rebuilds `CharacterStatSources` (about 38 KB in
  `PerfBench`). Between rules the frame's raw sources can be reused while the inventory and its revision match.
  An in-flight projectile can hit after a shield swap and before the next stats phase. Nearby charge grants use the
  current equipment and skip rebuilding its sources when there is nobody to receive a charge.
- **Regression checks.** `A_stat_sources_lookup_with_nothing_changed_sums_no_item_mods` verifies that an unchanged
  item lookup calls `ItemModStats.Sum` zero times and stays within its allocation budget. `CombatCacheTests` also
  covers stat-rule rebuild counts, solo hit allocations, and charge grants across a weapon swap. Changes to an
  allocation budget need before/after `PerfBench` measurements (`stats`, `sweep`, `statflips`).
- **Measure a change to player stat building before and after**: compare deterministic allocations with
  `PerfBench` (`stats`, `sweep`, `statflips` in Release), and for live CPU run `live.ps1 -Release` with
  `Game_TRACE=lag,latency`, a minute of fighting on each build, and the Gateway log's `stat-builds=N/s=P%cpu`
  (2026-11-17: 2-7 % of a core) and `[latency-lookup]` (a hit's cost; the lag probe's lines are in
  [debugging](debugging.md)). For where the time goes, sample the Gateway during the fight:
  `dotnet-trace collect -p <pid> --profile dotnet-sampled-thread-time --format Speedscope`.

## Measuring

**Startup and idle memory**: `scripts/perf/startup.ps1` (after `dotnet build`). It starts the built Auth, then the built
Gateway, on a private port block (`-PortBase`, default 23000: login +1, Auth control +2, Gateway +3, dev +4) with a copy
of `data\validation-characters.db`, times each to its "listening" line, waits `-SettleSeconds`, records private bytes,
working set and the GC heap and committed size (through `dotnet-counters`, when `artifacts\tools` has it:
`dotnet tool install dotnet-counters --tool-path artifacts/tools`), and stops only the processes it started. Run 1 is a
stack's first start (the Gateway seeds the game-data reference tables into the database); the medians use the
restarts. `-Env @{ NAME = 'value' }` tries runtime settings (`DOTNET_GCConserveMemory`, â€¦). It never binds the default
ports and never starts a client.

**A whole idle stack**: `scripts/perf/stack.ps1 [-Configuration Release]` starts the built Auth, Patch and Gateway on
PortBase+1 â€¦ +6, and after they are ready records each one's private bytes (its commit), working set and CPU time over
an idle minute (`-IdleSeconds`).
It does not bind the default ports or start a client.
Each perf script takes `-PortBase`, a block of 10 ports of the worktree's own (defaults: stack.ps1 23000,
startup.ps1 23020, which do not overlap), and leaves the shell's location and environment as they were.

**In-process scenarios**: `scripts/perf/PerfBench`, a console tool (not a test: it waits on real time) that reaches the
Gateway's and the game module's internals:

```
$env:Game_PERF_LABEL = 'my-change'
dotnet run -c Release --project scripts/perf/PerfBench -- area
```

One scenario per process (catalogues load once per process). Results go to stdout and, as JSON lines, to
`artifacts/perf/bench.jsonl`.

| Scenario | What it measures |
|---|---|
| `catalogue` | the first-player loads in a fixed order (Program's statics, stats, items, skills, the skill-type sets, monsters, packs, area transitions, waypoints, the passive tree): time, allocation and what each retains |
| `area` | six supported areas at seeds nobody asked for before: the layout (server level generation, `AreaLayouts.For`) and the monster population over a loopback connection; the GGPK caches and the heap afterwards. `Game_PERF_MORE_AREAS=N` adds N more layouts, as a long session visits them |
| `busy` | The Coast with 60 monsters of its pack kinds (and a Sand Spitter, for projectiles) around a walking player and 140 idle ones farther away; the real `StartMonsterAi` loop with swings, contacts and projectiles, every packet encrypted and sent. Process CPU per game second, measured after a 5 s warm-up (a fresh process first spends seconds in tier-1 JIT) |
| `boss` | A deterministic pinnacle-boss scene: The Shaper in `MapWorldsShapersRealm` (seed 1) with a fixed ring of 12 adds, the area host pass, the boss controller and the executor. The first life threshold warms the intermission; the measured window opens the second (50%) and runs 10 s after an 8 s warm-up. Reports process CPU and allocation per game second, gen0/gen2, GC pause, bytes sent, the slowest area systems, the executor's started/completed/cancelled/active counts, and the host pass's average/peak |
| `planner` | `PlanMonsterAi` alone over the same crowd, 2000 steps: time, process CPU and allocation per step |
| `single` | one player's Gateway: the startup loads (`GameData.Open`), then the town, a combat area (The Coast, its packs) and a boss area (The Twilight Strand, Hillock), each entered and held as a connection does; after each, the heap, its large-object part and private bytes. The runtime files come from the extracted game pack |
| `idle` | one player standing in town with the per-connection loops a connection starts (recovery, player tick, charges, rage, server frames, monster AI â€¦): process CPU, allocation and bytes sent per second |
| `sweep` | one level 20 Ice Nova (`AreaSkillHit`, every packet encrypted and sent) on 100, 300 and 500 monsters inside its radius, with huge life (hits only, no deaths); then the per-call cost of each input the sweep's loop reads (player stats, hit, crit chance and multiplier, the roll and mitigation, charges, leech, the hit's sends) |
| `stats` | tight loop of `CharacterPlayerStats` for `Game_PERF_SECONDS` seconds: time and exact allocation per call |
| `skills` | one player's skill list (`PlayerSkills`) in two stages of `Game_PERF_SECONDS` (default 10): `rebuild` drops the list before each call (a full build), `life` moves the current life by one between calls (a degeneration or regeneration tick); time, allocation and the share of calls that built the list again. Meant for a saved build (`Game_PERF_SAVES` + `Game_PERF_CHARACTER`): 2026-12-05, a level 100 Slayer with 25+ gems: a build 18 ms and 9.9 MB; a life tick built it every time (15.6 ms, 9.9 MB), after the life-state key 1.3 ms and 0.8 MB with 0.02% builds |
| `fight` | a character the scenario builds itself, with over 20 skills (a six-linked Smite with Unholy Trinity, auras, Vaal and movement gems), in 400 frames of a fight on a fixed clock where a stat changes in most frames: the Stats phase's time and allocation per frame, how often the skill list was built again, the whole skill lists and stat updates sent and their size, then the list's own build. Every count repeats exactly between runs. Needs no saved character |
| `killburst` | [Post-kill Lockstep latency](#post-kill-lockstep-latency) across hits and shatters. |
| `juiced` | [T16 Dunes](#juiced-t16-lockstep) with two Lightning Strike volleys and Legion activation. |
| `lockstep` | a real lockstep player under the area-frame driver in two phases: (a) an idle player in a Simple Robe with a level 20 Incinerate channel and (b) the many-skill, frequent-stat-change character of `fight` (gear, Smite/Unholy Trinity, a stat source flipping every 37 frames). Fixed 60-frame request script on the 33 ms grid: `0x18e` move click, a fresh `0x18e` click one frame after a held Move start, and ground skill; `0x18f` interaction use and an in-place default attack on a far target; `0x192` held Move updates at the client's ~72 ms cadence and channel aim; `0x195` releases; a queued Move (`extra=3`) during the attack swing; and `0x1b` ticks every 3 frames. Reports per-class request→`0x1ab`/`0x1ad`/`0x1ae` and tick→`0x1c` p50/p90/p95/p99/max, `0x1c` serverDelay and same-frame fraction, held-Move echo cadence, frame interval (including p99.9), every measured frame's input/step/write/total budget (kept outside the 256-frame ring while recording), per-frame messages/bytes, echo record-to-frame-end, input-queue/handler maxima, allocations/CPU over the active request window (drain recorded separately), and entry/first-frame peaks separately. `Game_PERF_SECONDS` (default 8, rounded to 60-frame periods) sets each phase's frames, `Game_PERF_WARMUP` (default 2) the warm-up, `Game_PERF_LOCKSTEP_PROBE=1` prints the slowest area systems to stderr. Loopback wire, no mods; timings use `Program.Outgoing` from `Written` before encryption/socket write, so they are server-side read-to-record-assembly, excluding client transport and socket write completion. Per-frame messages/bytes include the occasional `0x194` probe now that it rides the frame write |
| `statflips` | one player's stat builds (`CharacterPlayerStats`) in two stages that flip one input at a time: poison stacks on and off while standing still, then moving on and off while never poisoned. Each stage reports the sources sum's cache misses per build, the miss reasons, and the time and allocation per build on a flip build against a steady one. `Game_PERF_CYCLES=N` sets the flip cycles per stage (default 10); `Game_PERF_CHARACTER` runs it on a saved character's gear (which must carry no conditional stats); `Game_PERF_STATFLIPS_STAGE=poison|moving|both` picks the stages (default both) |
| `poolflips` | one player's stat builds (`CharacterPlayerStats`) in a Simple Robe for `Game_PERF_SECONDS` (default 10) per stage: `steady`, `pools` (maximum life, mana and energy shield ±1 between calls) and `attributes` (strength, dexterity and intelligence ±1), as a buff applied after the sources cache moves them; time per call and the share of calls that rebuilt the sources sum. 2026-12-07 (#1959): 100 % rebuilt on every flip, 0 % after the key compared only the maximum pools a condition read |
| `charges` | one charge roll (`ChargeGains.Roll`) per event kind, for a character with no, a few and every charge stat: time and allocation per roll; then compiling the world's effect rules for a snapshot. Before the rules moved to rows (2026-11-27): 250–880 ns a roll, after: 60–500 ns, the same allocation |

The busy instance is the same in every run (fixed placement, no buried monsters, which rise on a wall-clock watch);
`PopulateArea` is not, because it seeds placement with the process's randomized `HashCode`. Timings on a shared
machine vary by Â±20 %: compare several runs, and prefer allocation, which is exact.

**Profiles**: set `DOTNET_EnableEventPipe=1`, `DOTNET_EventPipeOutputPath=â€¦\trace-{pid}.nettrace` and
`DOTNET_EventPipeConfig=Microsoft-DotNETCore-SampleProfiler:0:5,Microsoft-Windows-DotNETRuntime:0x4c14fccbd:5` for a
run: CPU samples and allocation ticks with stacks (read them with TraceEvent or `dotnet-trace report`).
`Game_PERF_HOLD=1` keeps the area and single-player scenarios' state alive for `dotnet-gcdump collect`; a heap dump's
largest objects and what holds them show where the memory is (the pass below found most of it that way).

## Results (2026-10-30, this branch against origin/main 89b7aa90, same machine)

| Measure | Before | After |
|---|---|---|
| Gateway private bytes after startup (Debug, as `live.ps1` runs it) | 818 MB | 413-433 MB |
| Gateway GC committed after startup | 702 MB | 387-408 MB |
| Gateway ready (to "listening") | 2.4 s | 2.4-2.5 s |
| Auth ready / private bytes | 0.3 s / 36 MB | unchanged |
| First area layout (opens the GGPK) | 3.3 s, 13.2 GB allocated | 1.2 s, 0.49 GB |
| Area layout 1_1_3 / 1_1_4_1 / 1_1_5 / 1_1_7_1 / 1_2_1 | 0.80 / 1.83 / 1.27 / 1.39 / 1.73 s | 0.41 / 0.57 / 0.54 / 0.35 / 0.22 s |
| â€¦ allocated per layout | 4.4-8.0 GB | 84-166 MB |
| First area population (the monster catalogues load) | 0.95-0.97 s, 414-477 MB | 0.83-0.87 s, 357-431 MB |
| Catalogue loads, Program statics | 1.37 s, 816 MB allocated | 1.17-1.27 s, 572 MB |
| Skill-type sets of a skill catalogue | 0.30 s, 105 MB allocated | 0.11 s, 13 MB |
| `IsRangedAttack` (three type sets) | 200 ns, 133 B per call | 33 ns, 0 B |
| GGPK bundle cache ceiling (per Gateway) | 1 GiB | 128 MB (+ 64 MB decompressed chunks) |
| Generated levels kept (46-area session) | 24, 265 MB of grids | 8 most recently used (103-116 MB), plus any level a connection still plays |
| Levelgen gate, 122 checks, 2 workers | 30 s | 9 s (same results) |
| `PlanMonsterAi`, 200 monsters, 60 chasing (Release) | 1.34-1.37 ms per step | 1.04 ms (`MonsterSurround.Assign` 0.96 -> 0.48 ms) |
| Busy instance CPU (Release; Debug ~1.6Ã—) | 78-160 ms per game second | within that noise |

What changed: `BundleFile.DecompressSlice` copied every chunk of a bundle for each file read (88 % of a level
generation's CPU); `GameFileSystem` keeps the last 64 MB of decompressed chunks and serves a file whose chunks are all
cached without its bundle, so neighbouring terrain files do not go through the Node Oodle worker again; the Gateway asks
for a 128 MB bundle cache and keeps 8 generated levels for re-entries (a layout in use holds its level, so the
projectile and height lookups never regenerate it, and they take no lock); one aggressive full collection after the startup loads returns
the memory their parsing left committed; `AreaLayouts.DeepestCell` no longer allocates an array per cell;
`SkillCatalog` parses the skill-type tables once and resolves each set once; `GameTables` shares the parse of
Stats.json, Mods.json, MonsterVarieties.json and GrantedEffects.json among the catalogues that load them in one burst;
`MonsterSurround.Assign` checks a refused cell once per assignment.

The GGPK rows of these numbers predate `data/game-files.zip`: the Gateway now generates levels from that pack, with no
bundle cache or Node worker (`GamePack`), and its layout timings have not been measured again. The chunk and bundle
caches still serve the tools that read the GGPK.

**Hit path (2026-11-01, `sweep`, Release, on main d377bd25).** One player stat build (`CharacterPlayerStats`) costs
~120-155 µs and 151 KB; `SupportedHit` and `SupportedCriticalChance` ~225 µs and ~250 KB each (they build the stats
again). The damage itself (roll, resistances, penetration) is 0.3-0.5 µs per victim and the 0x1b1 packet 0.1 µs.
The sweep reads its hit once and Rage takes the sweep's player stats.
The critical chance is still read for each victim (`CriticalChanceOn`, because a source can change between targets),
which is most of what is left:

| Ice Nova sweep | Time (median) | Allocated |
|---|---|---|
| 100 monsters | 123 ms | 28 MB |
| 300 monsters | 375 ms | 81 MB |
| 500 monsters | 215 ms | 130 MB |

On main 33ea0151 the sweep with the crit chance read once took 18, 46 and 68 ms (2.3, 4.2 and 5.8 MB), against 168,
548 and 340 ms (57, 163 and 272 MB) for three stat builds per victim.
A projectile contact (`ProjectileSession.Hit`) built the stats five times; it builds them once now (same values:
nothing changes them within one contact, under the Monsters lock), about 0.5 ms less per contact inside the 30/s
projectile tick. What remains per victim besides the crit chance is mostly its sends, ~30 µs (flinch and life
packets, each its own gated write and log line).

Tried and dropped (no measurable effect): `DOTNET_GCConserveMemory` (5, 7), `DOTNET_GCgen0size`,
`DOTNET_ThreadPool_UnfairSemaphoreSpinLimit=0`, shift-based bucket math and span loops in `BlockerSet.Query`, skipping
the pathfinder for a swing's stay-in-place order (they are a few per step and the search ends at once), skipping
duplicate ring cells and caching ground checks in the surround search, the managed Oodle decoder (it cannot decode
Selkie, which the terrain bundles use). Moving the startup collection before the Auth notification (and so before the
mods load) left the Gateway at 494 MB instead of 413 MB.

Measuring memory in-process: `ArrayPool<byte>.Shared` keeps the buffers `JsonDocument` rents, so the live heap after a
full collection varies by a few hundred MB between identical runs; compare sizes the benchmarks read directly (caches,
kept levels) or the server's own counters.

## Current integration

The parse-buffer isolation, lighter extraction-tool GGPK index and `live.ps1 -Release` remain applicable.
The Gateway now reads `data/game-files.zip` and `data/client-constants.json`, without opening the client archive or
starting an Oodle worker. The old runtime decoder timer, bundle release and HNC executable read have been removed.
The measurements below predate that migration; they are historical comparisons, not measurements of current main.
The `single` and `area` scenarios use the extracted pack and no longer measure runtime decoder caches.

Combat caches: message/frame and per-release projectile snapshots; skill and equipment caches checked against their
inputs, which ignore gem XP within a level and extended recent windows; reused item-local stats, condition parsers and
projectile recipes. Aura reconciliation compares live sources, restrictions, equipment and reservation; support
resolution shares raw gem sources, and projectile motion is reused only until the next contact
(`PlayerStatsCache.cs`, `OwnAuras.cs`, `GemLevels.cs`, `ProjectileRuntime.cs`, `StatConditions.cs`).

## One player per stack (2026-10-31, before the extracted-pack migration)

The target is one server stack and one client per worktree, eight of them on one PC, so a stack's idle and
single-player cost counts eight times. Measured against `contrib/server-perf` (cb9a6de6) on the same machine:

| Measure | Before | After |
|---|---|---|
| Idle stack, private (stack.ps1: Auth / Patch / Gateway) | 483 MB (33 / 19 / 431) | 113-115 MB (11 / 18 / 84-86) |
| Idle stack, working set | 507 MB | 203-205 MB |
| Idle stack, CPU | 47-78 ms per minute | 47-78 ms per minute (timer noise) |
| `dotnet watch` beside the Gateway (watch.ps1, before any edit) | +223 MB private, +444 MB working set, +235 ms CPU per minute | none: `live.ps1` no longer runs it (the servers restart, modules hot reload) |
| Oodle worker (Node, ooz-wasm) after a generation | 78 MB private, for the Gateway's life | stops a minute after the last generation (+55 ms on the next one) |
| One player (test host): startup / town / combat area / boss area, GC heap | 527 / 718 / 809 / 830 MB | 187 / 273 / 361 / 379 MB |
| â€¦ the same, private bytes | 568 / 761 / 855 / 877 MB | 223 / 311 / 401 / 412 MB |
| â€¦ in the boss area once generation has gone idle | (as above) | 347 MB heap, 372 MB private |
| One player, after merging main (the `single` scenario in its own process): GC heap | | 46 / 148 / 242 / 264 MB; 231 MB once generation is idle |
| â€¦ the same, private bytes | | 75 / 180 / 276 / 291 MB; 255 MB once generation is idle |
| One idle player in town: CPU, allocation (`idle` scenario, Release) | not measured before | 52-59 ms per second, 12-14 MB per second |

The first single-player rows were measured in the Gateway test host, which added ~115 MB of its own; after main moved
the benchmarks into `scripts/perf/PerfBench` they run in a process of their own, close to a Gateway's figures. A
one-player stack therefore takes roughly 115 MB idle and ~300 MB with its player in a combat or boss area (~380 MB for
the minute the Oodle worker runs after a generation), against ~0.7 GB idle and ~1.1 GB before (Debug with
`dotnet watch`, the worker kept): eight stacks ~2.4 GB instead of ~8.8 GB.

What changed:
- **Parse buffers.** `JsonDocument` rents its buffers from `ArrayPool<byte>.Shared`, which keeps a returned buffer in the
  returning thread's slot and per-core stacks and trims only during a later full collection, at least 30-60 s after the
  buffer's last use; a lightly loaded server rarely runs one. The startup loads left ~240 MB in the main thread
  (Mods.json's alone is 128 MB), a player's first loads another ~250 MB in connection threads. `GameTables.Isolated`
  runs a load on a thread of its own, whose pool slots go with it; the Gateway's startup (`GameData.Open`) and Auth's
  WorldAreas loads use it. A periodic background collection to let the pool trim was tried first: it freed the buffers,
  but the memory stayed committed as free space between the catalogues' large objects.
- **Debug temporaries.** A Debug build keeps a temporary alive until its method returns, and `Main` runs for the
  Gateway's life: the 76 MB client executable read for the HNC mask stayed. It is now read on its own thread.
- **The GGPK index** is searched in its records sorted by hash instead of a 39 MB dictionary beside them.
- **Level generation's files** come from `data/game-files.zip` (`GamePack`), extracted once, not from the GGPK: no
  bundle decoder or decompressed chunks stay in memory. Nothing is shared between stacks, whose code and tables may
  differ.
- **`live.ps1 -Release`** runs the Release builds; the monster AI is 1.6-2.3x faster there, the
  memory the same (the `single` scenario within 1 MB).

Tried and dropped: `DOTNET_gcConcurrent=0`, `DOTNET_TieredPGO=0`, `DOTNET_GCConserveMemory=9`, `DOTNET_GCHighMemPercent`,
the `DOTNET_SYSTEM_BUFFERS_SHAREDARRAYPOOL_*` limits and `DOTNET_GCName=clrgc.dll` (worse) on the idle stack (all within a
few MB); releasing the decompressed chunks after every generation (+8 % layout time); the managed Oodle decoder (no
Selkie). Release builds do not lower an idle player's CPU (Debug 51, Release 58 ms per second: the loops' timers and
allocation, not JIT code quality).

## Recommendations (tooling decisions, not made here)

- **One Oodle decoder per machine** was not done: worktrees may run different code and tables, so a shared decoder would
  have to be stateless and version-agnostic. The per-stack worker now runs only around generations instead.

## Game data in memory (2026-11-16)

Measured before the change, with a fresh Gateway and the profiler on: entering The Coast took about 15 s, and 86 % of
that was summon lookups that opened client.db for each call (`ClientTables.Has`: open, PRAGMA, query, close, 11 ms a
call). Putting the first item in the sell window took 3.6 s, because the vendor recipes were built lazily. Nessa's first
purchase tab took 0.9 s. The first cast, hit and loot paid the same kind of cost. Each first time was a catalog built
lazily, under a lock, on the connection's thread.

Now the Gateway keeps its data the way a game server does (TrinityCore loads its stores, then calls
`World::SetInitialWorldSettings`):

- **Client tables.** `ClientTables.LoadAll` reads all 992 tables (1.02 M rows) into a columnar store, then closes the
  database. Each table is read through raw SQLite statements on 8 threads, largest first, and each list column is
  parsed once. It takes 1.5 s and uses 177 MB of heap; the old row reader took 4.2 s and 444 MB. A cell costs 72 ns
  against 5.1 µs over an open connection, `Has` costs 20 ns, and `By(column)` is an index kept with the table.
  Processes that do not load everything (Auth, tools, tests) read each table on its first use, over one connection
  they keep open.
- **Catalogs.** `WorldLoader.Load` builds every Gateway catalog in a fixed order, one log line per step, before the
  modules load. Each module's `LoadData` builds its own catalogs in its module load, so the whole world is built before
  `listening`. The fields are plain fields, with no `Lazy`, no `??=` and no static constructors. If a catalog reads
  another one before that one is built, it throws a null reference at startup. `GameDataLoadingTests` fails when a
  `Lazy` comes back outside its allow-list.
- **Cost.** A Debug Gateway listens about 10 s after it starts: tables 1.5 s, world 1.8 s, the Game module's data
  2.1 s. Its private memory after startup is about 550 MB.
- **The HardMode data set** (Ruthless leagues) is built by `Game.LoadHardModeData` when the first character of such a
  league logs in, in the Game module's admission and before that character loads. The same step builds that league's
  drops. That login waits a few seconds once; a server whose players never play Ruthless never builds it.

## Kill path, movement, and save latency (2026-11-21)

- **Kill path & catalogs**: `IncreasedItemRarity`, `ItemQuantityFactor`, `ExplodeOnKill`, `SoulEaterRecords`,
  `GainFlaskCharges`, `CommitProjectileFlaskGain`, and `CommitProjectileCritFlasks` read `PlayerStatValues` without
  copying the stat graph; `CommitProjectileKill` skips queuing `MonsterKilled` and `ExplodeOnKill` when inactive and
  coalesces flask bar updates in `ProjectileSession`; `CommitGemExperience` scans socketed gems in a single pass;
  `StepCursesLocked` skips uncursed/unmodified monsters without allocating `MonsterCurses` or `StatGraph`;
  `SetQuestFlags`/`CommitQuestFlags` fast-return on empty flag sets; `LesserShrines` caches the equipped Gull grant per
  active equipment snapshot; `WardBreakPresentation` skips the first-tick empty baseline; `PassiveBuffAuras.For` uses
  a zero-allocation loop; `BossMods.Parse` reads only the `Mods` rows referenced by `MonsterVarieties`; `ItemRolls`
  indexes affixes by `ModDomain` at construction; `VendorRecipes` precomputes `ModType` tables and indexes essences and
  base types once.
- **Movement & pathing**: `Player.Blockers` caches an immutable `BlockerSet` until stationary, monster, or peer bodies
  move (avoiding a 512 KB flat-grid allocation and rebuild on every Move tick); `BlockerSet` allocates its 2D grid on
  first in-range blocker and prunes queries against its bounding box; `ClientPathfinder` skips invariant `ellipse`,
  `walkable`, `InObjectAt`, and unguided `Heuristic` work on already-opened nodes and adds `LineRest` for `PlayerWalk`;
  `InstancePresence.PlayersExcept` fast-returns `[]` in solo instances; `0x0025` skips `SkillAcknowledgementAllowed`,
  ranged-weapon lookup, and `SingleUseCooldowns` LINQ scans on `Move`.
- **Saves & stash**: `SaveRows` caches `stash_tab_headers` and `stash_module_data` fingerprints per `SaveDatabase`
  (synced to SQLite `data_version` via `SaveDatabase.ExternalVersion` and cleared on rollback), partitions character
  items by inventory row, updates inventories without reloading the whole character save (`WriteCharacterInventories`),
  and flushes experience with a single-row `UPDATE` (`WriteCharacterExperience`), integrating with `Saves` pinned-session
  caching.

## Stats refresh and dense area hits (2026-12-17)

`dotnet run -c Release --project scripts/perf/PerfBench -- fight` and `-- sweep` (Release, defaults) on the shared
machine; before is `c33ae8e015`, after is this branch (median/ranges of two runs where the host was quiet enough;
allocation is exact). The skill refresh keeps the granted-skill list reference stable across stat-only updates and
recomputes only gems whose tracked stat or dynamic inputs changed (`SkillStatMap.cs`, `SkillListCache.cs`, `Skills.cs`);
`fight` sent the same 4,434 records / 104,842 bytes on the wire (SHA-256 `999942AA52A6528D2A67DC81CD87AB4688EDA9B723208EF205D58265B88E493E`).
The full `PlayerSkills` rebuild remains rare (~8.1-8.8 ms / 4.9 MB in `fight`), so it stays a follow-up.

| Measure | Before | After |
|---|---:|---:|
| `fight`: Stats phase per frame | 5.82 ms / 3.45 MB | 1.20-1.36 ms / 252-283 KB |
| `fight`: skill list builds in 390 frames | 166 | 0 |
| `stats`: `CharacterPlayerStats` per call | 223 µs / 152.7 KB | 230-260 µs / 128 KB |
| `sweep` 100 monsters: median sweep | 22.4 ms / 2.27 MB | 4.8-5.1 ms / 0.47 MB |
| `sweep` 300 monsters: median sweep | 59.2 ms / 5.05 MB | 11.1-12.7 ms / 0.67-0.77 MB |
| `sweep` 500 monsters: median sweep | 87.5 ms / 7.88 MB | 15.9-17.3 ms / 0.86 MB |

The dense area-hit path (`AreaHitPipeline.cs`, `AreaHitResolution.cs`, `HitAilmentContext.cs`, `Combat.cs`, and the
combat/monster response writers) computes per-sweep hit inputs and optional-effect gates once, replaces per-victim
LINQ/iterator/closure allocations with direct loops and pooled state, caches per-monster/player lookups, batches
unframed world-record sends (`WireBatch`), and moves the three per-victim verbose hit feedback, stun-recovery and life
lines behind `Game_TRACE=hits` (skill summaries and kill lines stay on; see [debugging](debugging.md)). Deterministic
500-victim critical and non-critical runs kept identical monster life/order and concatenated TCP bytes; the
`Game_TRACE=hits` log multiset matched after timestamp/clock normalization (2,563 lines). `statflips` keeps 0 cache
misses in both stages; `skills` life ticks rebuild ~0.002 % of calls (228 µs / 129 KB per call).

## PR #2524 review measurements (2026-12-22, final rebased tree)

### Live client CPU pair (earlier round, kept separate)

The matched live-client pair from round 1 (`0d4099c5d` vs `f51508729`, `artifacts/perf-review-2026-12-20/`) remains
separate from the final-tree measurements below: 65 s fights reported 4.50 -> 4.40 `stat-builds`/s and 0.15% -> 0.12%
CPU. It predates the later follow-up commits and is not presented as final-tree evidence.

### In-process Release benchmark pair (six alternating runs per side)

Release builds of `upstream/main` `36df93568` (before) and the final PR code tree `2b1ce2eb6` (after; the following
commit is documentation only) on the same host. `fight` and `juiced` are six alternating runs per side; `stats`,
`statflips` and `sweep` are one run per side (`artifacts/perf-review-2026-12-22/`). Run-to-run noise is visible in both
sides; the `juiced` CPU median is lower on the head, while the six-run `fight` Stats median is within the run spread.

| Measure | Before (`36df93568`) | After (`2b1ce2eb6`) |
|---|---:|---:|
| `juiced` 37-module T16 combat: stat builds (240 frames, ~7.91 s, six runs) | 131 / 130 / 132 / 130 / 128 / 135, median 130.5 | 129 / 130 / 128 / 128 / 125 / 129, median 128.5 |
| `juiced`: stat-builds CPU (six runs) | 3.018% / 3.170% / 3.014% / 3.131% / 2.993% / 3.399%, median 3.075% | 2.509% / 2.478% / 2.467% / 2.721% / 2.548% / 2.556%, median 2.529% |
| `juiced`: allocated MB (six runs, range; median) | 314.9–347.1 MB, median 321.9 MB | 289.1–325.9 MB, median 296.2 MB |
| `juiced`: frames > 33 ms (six runs) | 6 / 8 / 7 / 7 / 6 / 11, median 7 | 5 / 6 / 7 / 7 / 5 / 8, median 6.5 |
| `stats`: `CharacterPlayerStats` | 224.7 µs, 110.828 KB | 226.9 µs, 110.825 KB |
| `statflips`: poison / moving (cache misses 0 both) | 262.5 / 216.6 µs | 300.3 / 226.4 µs |
| `sweep` median 100 / 300 / 500 monsters | 5.52 / 14.30 / 21.41 ms | 5.91 / 13.78 / 34.88 ms |
| `sweep` allocated MB 100 / 300 / 500 | 0.450 / 0.682 / 0.910 MB | 0.448 / 0.726 / 0.912 MB |
| `fight`: Stats phase per frame (six runs) | 1386.0 / 1487.6 / 1379.7 / 1457.9 / 1313.6 / 1327.7 µs, median 1382.9 µs; 219.946 KB | 1470.4 / 1423.0 / 1392.5 / 1505.2 / 1339.3 / 1316.5 µs, median 1407.8 µs; 219.211 KB |
| `fight`: full skill-list builds / skill updates | 1 / 3960 | 1 / 3960 |

### Legion shell final-code DoT and re-arm evidence

The temporary harness on the final code (`artifacts/pr2524-review6-harness-2026-12-22.log`) seeds a pre-existing DoT
on both a production-marked broken shell and a 1,000,000,000-life control, runs `Game.BurnIgnited`, and checks the
shell remains at life 1 / not dead while the control loses life, then clears/re-marks the shell twice
(`PASS round6 Legion broken shell DoT guard with high-life control and re-arm on final code`). The historical live
16/16 probe (`artifacts/legion-stasis-broken-target-live-2026-12-18.log`) predates the final DoT guards and is kept as
earlier-round evidence only.

Dense-crit output batching: a temporary in-process `ProjectileSession` probe scheduled 4000 critical contacts (12001
output intents, including the coalesced charge presentation) in one `AdvanceTo` step. Before batching (8192-slot
channel of per-intent entries) this volume closed the connection; with one ordered batch per step the step took
6.7 ms, the connection stayed open, `queuedOutputIntents` held 11997 while the consumer processed the batch (the
channel itself held one batch), and it drained to 0 with the connection still open. The original live failure log is
in `artifacts/projectile-output-backlog-2026-12-18.log`.

## Lockstep responsiveness (2026-12-17)

`dotnet run -c Release --project scripts/perf/PerfBench -- lockstep` (default 8 s / 2 s warm-up per phase, 4 x 60-frame
periods; active window 7.91-7.94 s, 239 active frames; drain 2.1-9.3 ms, probe/log drain 0 ms). Figures are the
ranges of three final Release runs on the shared machine against baseline `c33ae8e015` (production code at that
commit with the same scenario, telemetry phase slot/`Reset`, and budget-recording hook only). Retail 3.30.0f capture
aggregates: frame cadence p50 33 / p90 38 / p95 39 / p99 42 / p99.9 55 ms; non-queued click/object request→echo p50 31 /
p90 44-45 / p95 48 ms including ~13 ms RTT; tick `0x1b`→`0x1c` `serverDelay` p50 17 / p90 30 / p99 33 ms. In last
night's LocalExile gateway log steady combat was clean (input-queue quantization 30-33 ms, handler max 8.55 ms); every
>50 ms stall was area-entry `0x7d`/levelgen (51-474 ms; 386 ms levelgen) or the mod packet `0x0071` (120 ms), with one
10 ms `[stats] Sources` rebuild. Local held-Move echo cadence p90 was 99 ms vs retail 71 ms. Timings are server-side
request read-to-record assembly (`Written`, before encryption/socket write), excluding client transport, socket write
completion and client frame scheduling.

| Measure | Before fix | After fix | Retail / local target |
|---|---:|---:|---|
| Held Move `0x192` → `0x1ab`, idle p50 / p90 / p99 | 17.1 / 32.1 / 32.1 ms | 17.2 / 65.1 / 65.1 ms | retail fresh p50 30 / p90 60 / p99 68 incl. ~13 ms RTT; **protocol ceiling is the 2-frame (~66 ms) player tick**, so the p90 ≤50 / p99 ≤60 parts of the earlier local budget are below that ceiling |
| Held Move `0x192` → `0x1ab`, fight p50 / p90 / p99 | 17.2 / 32.1 / 33.6 ms | 17.2-17.3 / 65.1 / 65.1 ms | same; p90 is one 66 ms tick plus input wait |
| Held Move echo interval p50 / p90 / p95 / p99 / max, idle | 66.0 / 98.6 / 99.0 / 99.0 / 99.0 ms | 66.0-66.1 / 66.0-67.1 / 66.1-67.2 / 66.1-67.5 / 66.1-67.5 ms | retail p50 66 / p90 71 / p95 74; p99 299 (client stalls) |
| Held Move echo interval p50 / p90 / p95 / p99 / max, fight | 66.1 / 98.7 / 99.0 / 100.5 / 100.5 ms | 66.0 / 66.1-67.1 / 66.1-67.2 / 66.1-67.8 / 66.1-67.8 ms | same |
| Held Move continuation echoes (`held move reissues`) | 0 | 4 per phase (one per hold) | retail 1,008 extra echoes per 10,872 updates (~9 %) |
| Move click `0x18e` → `0x1ab`, idle p50 / p90 / p99 | 10.2 / 26.1 / 30.6 ms | 10.1-12.3 / 26.1-29.0 / 30.6-30.8 ms | p50 ≤20 / p90 ≤35 / p99 ≤50 |
| Fresh click during a held walk → `0x1ab`, idle p50 / p90 / p99 | 5.1 / 30.6 / 30.6 ms | 2.2-5.1 / 26.2-30.6 / 26.2-30.6 ms | next frame start (p50 ≤20 / p90 ≤35 / p99 ≤50); restored after the intermediate tick-gate regression dropped it |
| Fresh click during a held walk → `0x1ab`, fight p50 / p90 | 5.2 / 30.6 ms | 5.1-5.4 / 30.6-30.8 ms | same |
| Object interaction `0x18f` → `0x1ab`, idle p50 / p90 / p99 | 15.6 / 30.6 / 30.6 ms | 15.7-16.8 / 30.6-30.8 / 30.6-32.2 ms | p50 ≤20 / p90 ≤35 / p99 ≤50 |
| Attack use `0x18f` default attack → `0x1ab`, idle p90 | 30.6 ms | 30.7 ms | same as object use |
| Held skill/aim `0x192` → `0x1ad`, idle p50 / p90 / p99 | 5.1 / 30.6 / 30.6 ms | 5.1-6.8 / 30.6-31.1 / 30.6-31.1 ms | held skill p50 ≤20 / p90 ≤34 / p99 ≤42 |
| Queued Move `0x18e` (`extra=3`) → `0x1ab`, idle p50 / p90 | 71.1 / 81.6 ms | 71.1 / 81.6 ms | action-busy bound; idle attack cut-in 427 ms |
| Queued Move `0x18e` (`extra=3`) → `0x1ab`, fight p50 / p90 | 203.3 / 214.6 ms | 203.1-204.1 / 213.6-213.7 ms | fight attack cut-in 540 ms; queued read ~345 ms into the swing |
| Tick `0x1b` → `0x1c`, idle p50 / p90 / p99 | 15.5 / 30.5 / 32.1 ms | 15.5-15.9 / 30.5-30.6 / 31.8-34.6 ms | p50 ≤20 / p90 ≤34 / p99 ≤42 (retail 30/43/54 incl. RTT) |
| Tick `0x1b` → `0x1c`, fight p50 / p90 / p99 | 15.6 / 30.6 / 41.8 ms | 15.6-15.6 / 30.5-30.6 / 30.6-31.8 ms | same |
| `0x1c` serverDelay p50 / p90 / p99 (idle and fight) | 16 / 31 / 32-33 ms | 16 / 31 / 31-33 ms | retail 17 / 30 / 33 ms (uniform 0..33) |
| `0x1c` with `0x2b7` ≤1 ms / echo recorded with frame end ≤1 ms | 99.4-100 % / 99.3-100 % | 100 % / 100 % | retail 97.8 % / 97.4-99.8 % |
| Frame interval p50 / p90 / p95 / p99 / p99.9, idle | 33.0 / 33.3 / 33.7 / 34.4 / 35.4 ms | 33.0-33.01 / 33.1-34.3 / 33.1-35.2 / 34.2-36.6 / 37.5-39.4 ms | p50 33 / p90 ≤38 / p95 ≤39 / p99 ≤42 / p99.9 ≤55 |
| Frame interval p50 / p90 / p95 / p99 / p99.9, fight | 33.0 / 34.4 / 37.4 / 50.2 / 84.6 ms | 33.0 / 33.1-33.7 / 33.2-34.4 / 34.0-35.1 / 34.2-35.3 ms | same; shared-machine noise |
| Frame total p50 / p90 / p99 / max, idle | 0.25 / 1.54 / 7.16 / 9.78 ms | 0.25-0.51 / 1.67-3.60 / 3.07-6.89 / 4.83-9.87 ms | p99 ≤15 / max ≤25 |
| Frame total p50 / p90 / p99 / max, fight | 0.93 / 24.0 / 49.0 / 84.2 ms | 0.76-0.78 / 2.9-3.7 / 8.7-13.1 / 9.4-25.1 ms | p99 ≤15 / max ≤25; one run had a 25 ms pulse on the shared host |
| Frame input p99 / max, fight | 0.11 / 0.29 ms | 0.05-0.07 / 0.07-0.44 ms | p99 ≤10 / max ≤15 |
| Frame step p99 / max, fight | 49.0 / 84.1 ms | 8.7-13.0 / 9.3-25.0 ms | p99 ≤5 / max ≤10; stats refresh now in this PR |
| Frame step p99 / max, idle | 6.8 / 8.9 ms | 2.8-6.8 / 4.7-9.8 ms | p99 ≤5 / max ≤10 |
| Frame write p99 / max, idle / fight | 0.51/1.24 and 0.89/1.89 ms | 0.26-0.49/0.91-1.15 and 0.08-0.25/0.31-1.05 ms | p99 ≤3 |
| Frame msgs mean / p90 / p99 / max, fight | 9.92 / 28-29 / 31 / 32 | 9.98 / 29 / 31 / 32 | retail combat mean 14.1 / p90 36 / p99 144 / max 1,521; guard p99 ≤200 |
| Frame bytes mean / p90 / p99 / max, fight | 221 / 637 / 741 / 819 B | 221 / 638 / 741 / 809 B | retail combat mean 595 / p90 1,907 / p99 5,574 B; guard p99 ≤8 KB |
| Frame msgs/bytes mean, idle | 0.91 / 17.5 B | 0.94-0.95 / 17.7-17.9 B | includes the probe `0x194` every ~2 s now riding the frame write |
| Echo record → frame end p50 / p99 / max, idle / fight | 0.002/0.22-0.26/0.22-0.26 and 0.002/0.003-0.006/0.003-0.87 ms | 0.002-0.003/0.24-0.46/0.24-0.46 and 0.001/0.004-0.008/0.004-0.008 ms | record assembly only, before encryption/socket write |
| Entry ready / first-frame peak step, idle (cold) | 231-253 / 212-217 ms | 263-337 / 223-311 ms | separate gate; variance from cold start; live `0x7d` 51-474 ms remains a follow-up (`Messages.cs` not in this lane) |
| Entry ready / first-frame peak step, fight (warm) | 44-46 / 31-37 ms | 40.6-45.4 / 24.8-31.1 ms | separate from steady p99 |
| Allocated KB/frame, idle / fight | 88.3-94.3 / 2,999-3,001 | 78.4-96.7 / 375.8-376.9 | active request window excludes drain; stats refresh included |
| Process CPU ms/s, idle / fight | 261-278 / 320-378 | 283-401 / 119-147 | shared machine; allocation per frame did not regress |
| Frame-budget frames kept (default / 12 s) | 239 (ring-limited beyond 256) | 239 / 359, matching frames ended and active-window frames | `BeginBudgetRecording`/`EndBudgetRecording`; trace and budget spans aligned |

What changed:
- **Held Move cadence and fresh clicks.** `Game.LockstepMoveDue` starts a held walking Move on GGG's 2-frame player tick
  (~66 ms) whether or not a fresh `0x192` arrived; a fresh `0x192` waits for that tick, while a fresh `0x18e` click is
  tracked separately and bypasses the tick wait to answer at the next frame start (even while a held walk is active).
  Blocked held walks still retry every frame, releases stop the continuation cleanly, and a hold emits one continuation
  echo per hold (4 per phase; retail ~9 % extra echoes). Echo p90 falls 99 → 66 ms; update→echo p90 rises 32 → 65 ms,
  which is the protocol's 2-frame tick ceiling (retail fresh p90 60 incl. RTT), documented honestly above.
- **Probe and pong path.** The lockstep `0x194` probe is queued for the connection's next frame write instead of a
  background socket write: it rides `WritePackets` in frame order (and paused frames drain a pending probe), cannot hold
  the wire gate across a blocked socket ahead of frame writes, only the latest queued probe is kept, and the answer is
  armed when the frame write begins. Pong `serverDelay` is sampled after the frame's records are built.
- **Telemetry.** `LatencyPhase.LockstepResponse` records accepted requests only (no-op updates, non-channel stops and
  unresolved ground aims are rejected by the handler), keeps pending entries for one second, collapses newer
  overlapping requests and consumes older compatible waits on response, and matches response kinds (`0x1ab` ←
  `0x18e`/`0x18f`/`0x192`; `0x1ad` ← `0x18e`/`0x192`; `0x1ae` ← `0x195`/`0x196`; `0x1b7` ← `0x18e`/`0x18f`/`0x192`)
  at the actual record-write notification (`Written` and `SendBatched`, covering every action-record admission path).
  Active only under `Game_TRACE=lag`/`latency`; one static check when off. Verified under `Game_TRACE=lag` in a 1-period
  run: 18 matched responses per phase, matching the scenario trace's matched classes (including the fresh click and
  queued Move; 0x1b7 does not occur in this scene), with no pending leftovers.
- **Scenario validity.** Frame budgets are recorded off the 256-frame ring during the measured window and filtered to
  the exact trace frame span, so frames ended, active-window frames and budget frames agree (239 each; 359 each at 12 s);
  CPU/allocation/GC rates freeze before the drain, while `drain ms` and `drain probe/log ms` are reported separately;
  echo-to-frame-end metrics are named and documented as record assembly (`Written`), not socket write completion; a
  fresh click while walking is part of the script; per-frame messages/bytes include the frame-carried `0x194` probe.
- **Follow-ups.** Area-entry `0x7d` population/join handlers and `levelgen` (51-474 ms and 386 ms in the live log) are in
  files outside this change; the lockstep scenario records them separately so their cost does not hide steady-state
  request latency. The stats refresh pulses are covered by the section above (fight frame p99 8.7-13.1 ms).

## Post-kill Lockstep latency

`killburst` measures 24 frames with five auras, Automation, Choir of the Storm and an empty Standard Delve grant.
Lightning Strike pierces 120 survivors or shatters 40 frozen targets and Herald of Ice kills another 16.
On 18–19 December 2026 the same host alternated `70c9b309e0` and `5b2b8fff1a` with the same PerfBench harness.
The second build also contains monster combat changes from main through `0ee334643e`. Killburst cells show
survivors / shatters. CPU divides stat-build time by elapsed scenario time.

| Killburst | Before 1 | After 1 | Before 2 | After 2 |
|---|---:|---:|---:|---:|
| Mid-frame `CharacterStatSources` calls | 2,040 / 911 | 3 / 3 | 2,040 / 911 | 3 / 7 |
| Total source calls | 2,743 / 1,616 | 89 / 96 | 2,743 / 1,616 | 89 / 100 |
| Timers max (ms) | 347.093 / 173.63 | 29.6 / 23.539 | 364.061 / 165.638 | 27.784 / 22.94 |
| Stats max (ms) | 21.94 / 32.002 | 12.942 / 15.818 | 21.639 / 26.741 | 20.682 / 15.198 |
| Frame max (ms) | 356.873 / 186.781 | 40.654 / 34.505 | 373.477 / 176.295 | 38.318 / 34.37 |
| Allocated (MB) | 288.63 / 195.01 | 48.37 / 55.55 | 288.63 / 195.03 | 48.38 / 55.67 |
| Stat-build CPU (%) | 3.756 / 4.591 | 2.091 / 1.988 | 3.734 / 4.844 | 1.992 / 2.082 |

| Debug killburst | Before | After |
|---|---:|---:|
| Frame max (ms) | 660.077 / 317.801 | 49.103 / 50.958 |
| Stat-build CPU (%) | 5.158 / 6.957 | 3.149 / 3.343 |

Both packs went from ten full skill builds to six full and four incremental. Peak frames still exceeded 33 ms.
A thread change can add four source calls for shatters when Vaal souls refresh. Within-level gem XP resends
invalidate queued XP delivery while leaving the combat caches intact.

PerfBench observes outbound Actor `0x02bc` records on the server. It cannot confirm client consumption.
Before, the server sent two Automation `0x01ce` actions and one cooldown. After, it sent both cooldowns
(frozen Withering Step and recovering Phase Run) without those actions. `Game_PERF_STRICT=1` also checks
that a frame delimiter separates each Choir Lightning Bolt action from its spent cooldown, including a
second proc outside the timed window. The default accepts the old output for baseline runs.
The extra strict run peaked at 50.925 / 39.525 ms with 1.902% / 2.031% stat-build CPU.

In live Lockstep on client build 328228, four Choir Lightning Bolts each preceded their spent cooldown in
the Gateway log. The client logged no action creation or execution errors. Earlier live checks covered four
Frostblinks, 27 Signal Prey casts, two Intimidating Cries and the buff visuals of Bladefall of Trarthus.

The live Release comparison used a copied level-90 character and the same 66-second Cyclone route on
Riverways seed 749008290. Both runs made 432 attacks, with 17 contacts before and 18 after.
Across Gateway intervals 2–6, excluding area entry, `stat-builds` averaged 15.17/s at 0.426% CPU before
and 15.11/s at 0.452% after, up 0.026 percentage points. Including entry gives 0.420% and 0.443%.
This route ran fewer builds than the earlier 25/s sample.

| Release | Before 1 | After 1 | Before 2 | After 2 |
|---|---:|---:|---:|---:|
| Stats per call (µs) | 219.559 | 216.658 | 222.544 | 214.874 |
| Statflips poison (µs) | 258.839 | 257.659 | 259.815 | 254.801 |
| Statflips moving (µs) | 232.889 | 238.843 | 236.026 | 229.889 |
| Fight Stats per frame (µs) | 1218.662 | 1196.996 | 1195.199 | 1188.366 |
| Fight forced full skill list (µs) | 8304.744 | 8943.829 | 8351.363 | 8500.9 |

| Release, one pair | Before | After |
|---|---:|---:|
| Sweep median for 100 / 300 / 500 monsters (ms) | 5.663 / 13.597 / 20.71 | 5.615 / 12.092 / 19.982 |
| Lockstep frame interval p99, idle / fight (ms) | 34.138 / 33.97 | 33.901 / 33.538 |
| Lockstep move to action p99, idle / fight (ms) | 30.579 / 30.56 | 30.568 / 30.563 |

## Juiced T16 Lockstep

On 19 December 2026, Release runs alternated on one host with a fresh process per scenario and no concurrent builds.
Before was `c2e0993c4b` plus only PerfBench `ea607ae318`. After was `0ec3860dce` with the same harness.
`juiced` loads the 37 Standard modules and measures 240 server frames on Dunes seed 4981 after entry and warm-up.
Stat verification ran separately. Stat-build CPU divides time in stat builds by elapsed time.

| Juiced | Before 1 | After 1 | Before 2 | After 2 |
|---|---:|---:|---:|---:|
| Frame p50 (ms) | 11.248 | 7.433 | 10.752 | 7.408 |
| Frame p95 (ms) | 32.659 | 23.75 | 32.357 | 22.275 |
| Frame p99 (ms) | 102.825 | 71.964 | 104.394 | 64.989 |
| Frame max (ms) | 208.658 | 175.125 | 211.176 | 173.5 |
| Frames over 33 ms | 12 | 4 | 11 | 6 |
| Walking p95 (ms) | 27.607 | 17.625 | 30.93 | 16.855 |
| First burst peak (ms) | 208.658 | 175.125 | 211.176 | 173.5 |
| Repeat burst peak (ms) | 102.825 | 71.964 | 104.394 | 64.989 |
| Legion peak (ms) | 201.909 | 78.618 | 155.784 | 66.765 |
| Allocated (MB) | 710.264 | 318.674 | 697.721 | 319.043 |
| GC pause (ms) | 50.121 | 52.065 | 59.785 | 49.705 |
| Stat-build CPU (%) | 2.741 | 2.788 | 2.771 | 2.69 |
| CharacterStatSources calls | 697 | 726 | 698 | 718 |
| Full / incremental skill builds | 39 / 33 | 4 / 66 | 38 / 33 | 4 / 67 |

All four runs had 190 hits, including 72 projectile and 24 Herald hits, and 96 shatters.
First-burst drops numbered 14, 14, 14 and 15 in table order. The repeat burst dropped 17 items in each run.
The two volleys killed 48 each. Legion spawned 209 members, Breach 16, Abyss 3, Harbinger 12 and the strongbox 23.
Beyond spawned 24 packs and Delirium credited 96 kills.

Both bursts and Legion activation still exceeded 33 ms. These are in-process timings. Live client checks remain open.
Stat verification found no discrepancies in fight, strict killburst or juiced.

Breach, Ultimatum and Delirium publish detached snapshots for shutdown and module reload. Strongboxes record
guard admission with the pending spawn cursor and flush outstanding waves on reload. These checkpoints update
the in-memory instance `ContentState`. Periodic SQLite checkpoints do not run `BeforeSaveFlush`, and a hard
process crash can lose encounter progress.

Killburst cells show survivors / shatters. Both packs went from six full and four incremental skill builds to
one full and nine incremental builds.

| Killburst | Before 1 | After 1 | Before 2 | After 2 | Strict after |
|---|---:|---:|---:|---:|---:|
| Peak (ms) | 39.628 / 30.39 | 36.611 / 27.107 | 38.013 / 33.587 | 37.201 / 26.841 | 33.61 / 27.439 |
| Stat-build CPU (%) | 1.672 / 1.715 | 1.643 / 1.68 | 1.808 / 1.771 | 2.69 / 1.679 | 2.738 / 1.722 |
| Allocated (MB) | 48.37 / 55.55 | 25.09 / 27.03 | 48.37 / 55.56 | 25.13 / 27.02 | 25.13 / 27.10 |

| Release, one pair | Before | After |
|---|---:|---:|
| Stats per call (µs) | 202.338 | 206.795 |
| Stats per call (KB) | 128.104 | 110.823 |
| Statflips poison (µs) | 237.554 | 265.819 |
| Statflips moving (µs) | 210.653 | 211.742 |
| Fight Stats per frame (µs) | 1131.917 | 1143.113 |
| Fight Stats per frame (KB) | 240.055 | 219.933 |
| Lockstep frame interval p99, idle / fight (ms) | 33.477 / 33.438 | 33.964 / 34.133 |
| Lockstep move to action p99, idle / fight (ms) | 30.568 / 30.552 | 30.598 / 30.553 |

| Sweep | Before 1 | After 1 | Before 2 | After 2 | Before 3 | After 3 |
|---|---:|---:|---:|---:|---:|---:|
| 100 monsters, median (ms) | 5.084 | 5.103 | 5.311 | 4.981 | 5.562 | 4.967 |
| 100 monsters, allocation (MB) | 0.478 | 0.45 | 0.509 | 0.452 | 0.51 | 0.451 |
| 300 monsters, median (ms) | 12.118 | 12.185 | 12.054 | 11.951 | 12.308 | 11.85 |
| 300 monsters, allocation (MB) | 0.709 | 0.683 | 0.71 | 0.682 | 0.709 | 0.682 |
| 500 monsters, median (ms) | 18.581 | 18.429 | 18.966 | 17.636 | 19.38 | 18.246 |
| 500 monsters, allocation (MB) | 1.007 | 0.91 | 0.935 | 0.982 | 1.01 | 0.912 |

The median of three Sweep medians fell 6.2%, 1.4% and 3.8% at 100, 300 and 500 monsters. In the first pair,
the 100 and 300 cases took 0.019 and 0.067 ms longer. Stats and fight allocated less but took slightly longer.
Poison stat flips took 11.9% longer in the single pair. Both builds reported zero misses for both flip scenarios.

## Where the remaining cost is

- **Memoized lookups.** A few per-key memos stay: cast-on-death, blood charges and the item roll pools. Each one is a
  hash of a small computation, not a load.
- **Monster AI.** `PlanMonsterAi` is still ~1 ms per step for a crowd of 60: half in `MonsterSurround.Assign` (the
  free cells' reservation queries), the rest mostly `PlayerWalk.Order`'s client-pathfinder searches.
- **An idle player's loops** (58 ms CPU and 13 MB allocated per second in town): the player stat snapshot
  (`CharacterPlayerStatsSnapshot`, the whole character panel) is ~44 % of it. The energy-shield publication builds it on
  every 16 ms recovery step (~25 % of the CPU and half the allocation, measured by leaving it out); the recovery loop
  builds it three times every 250 ms (life rate, mana rate, recovery stats). The snapshot configures leech and
  fortification as it goes, so reusing one needs an invalidation scheme for every stat source, not a cache.
- **The Gateway's memory** is now mostly game data ("Game data in memory" above); Patch is a bare ASP.NET host (18 MB).

## Combat, stats, AI, and content hot paths (2026-12-22)

Release `PerfBench` runs on the same host (one scenario per process) comparing `origin/main` (`36df93568d`) against
`perf/combat-stats-ai-content-hotpaths` (`b3b236833c`, all 12 scenarios measured on this commit):

| Scenario / metric | Before (`36df93568d`) | After (`b3b236833c`) |
|---|---:|---:|
| `stats`: `CharacterPlayerStats` per call | 297.235 µs / 110.829 KB | 143.953 µs / 74.714 KB |
| `statflips`: poison / moving per call (0 misses both) | 274.969 / 220.527 µs (114.25 / 114.15 KB) | 184.612 / 150.775 µs (76.74 / 76.65 KB) |
| `poolflips`: steady / pools / attributes (0 % rebuilds) | 224.976 / 216.007 / 207.428 µs | 156.847 / 146.314 / 146.854 µs |
| `fight`: Stats phase per frame | 1,149.437 µs / 220.051 KB | 800.601 µs / 105.818 KB |
| `fight`: full `PlayerSkills` per call | 8,425.738 µs / 4,801.387 KB | 7,608.211 µs / 3,874.750 KB |
| `sweep`: 100 / 300 / 500 monsters (median) | 4.817 / 11.619 / 18.013 ms | 5.044 / 12.033 / 18.278 ms |
| `sweep`: 100 / 300 / 500 monsters allocated | 0.452 / 0.682 / 0.909 MB | 0.427 / 0.635 / 0.935 MB |
| `sweep`: `SupportedHit` / `CritChance` / `CritMult` | 949.5 / 829.5 / 732.9 µs | 774.2 / 654.4 / 566.5 µs |
| `planner`: `PlanMonsterAi` per step | 475.650 µs / 25.563 KB | 409.294 µs / 11.013 KB |
| `planner`: blocker frame per step | 51.155 µs | 46.930 µs |
| `idle`: CPU / allocated per second | 35.443 ms/s / 605.227 KB/s | 35.498 ms/s / 506.120 KB/s |
| `busy`: CPU / allocated per game second (0 Gen0/Gen2 GCs) | 124.051 ms/s / 1.342 MB/s | 81.860 ms/s / 1.144 MB/s |
| `boss`: CPU / allocated / frame step avg / peak | 174.06 ms/s / 1.404 MB/s / 0.61 / 46.93 ms | 144.843 ms/s / 1.236 MB/s / 0.356 / 34.791 ms |
| `killburst` (`STRICT=1`): survive / shatter frame max | 39.395 / 37.100 ms | 26.808 / 27.313 ms |
| `killburst` (`STRICT=1`): survive / shatter allocated | 25.15 / 27.14 MB | 19.14 / 22.40 MB |
| `killburst` (`STRICT=1`): survive / shatter stat-builds CPU | 2.262 % / 2.184 % | 0.676 % / 1.310 % |
| `juiced`: frame p50 / p95 / p99 / max | 11.773 / 29.194 / 90.223 / 213.321 ms | 6.501 / 20.269 / 32.514 / 170.363 ms |
| `juiced`: frames > 33 ms / allocated / Gen2 GCs | 9 / 329.529 MB / 1 | 2 / 270.283 MB / 0 |
| `juiced`: walking p50 / p95 / AI max | 9.954 / 22.058 / 24.643 ms | 5.722 / 15.637 / 11.692 ms |
| `juiced`: repeat burst / Legion activation max | 105.355 / 90.223 ms | 55.436 / 28.824 ms |
| `juiced`: stat-builds time (CPU) / `CharacterStatSources` calls | 265.793 ms (3.359 %) / 723 | 169.525 ms (2.141 %) / 601 |
| `lockstep`: idle alloc/frame / CPU / frame total p50 / p99 | 71.262 KB / 335.364 ms/s / 0.440 / 3.634 ms | 73.115 KB / 310.692 ms/s / 0.217 / 2.434 ms |
| `lockstep`: fight alloc/frame / CPU / frame total p50 / p99 | 316.850 KB / 124.890 ms/s / 0.784 / 6.711 ms | 185.983 KB / 97.353 ms/s / 0.409 / 4.881 ms |

Parity checks: `fight` produced identical `0x02bc`/`0x01b4` wire bytes (`lists=1 deltas=3960 bytes=92401`, SHA-256
`0F94A6B52AB15389F55937CB672A74134FAB44BBD57EA8E0AC3CB6D7D930DFA2`), and `Game_STATS_FRAME_VERIFY=1` reported 0 stat
discrepancies across `stats`, `statflips`, `poolflips`, `fight`, `busy`, `boss`, `killburst`, and `juiced`. All `juiced`
encounter counts remained unchanged (190 hits, 96 kills/shatters, 209 Legion army, 16 Breach, 3 Abyss, 12 Harbinger, 23
strongbox guards, 24 Beyond packs, 96 Delirium kills).

What changed:
- **Stats & skills**: lazy condition-flag/amount validation on `EquipmentStatSources` cache hits, single-pass
  `PlayerTailInputs`, per-item weapon stat caching, static `uint[]` stat ID tables, dense reader masks, compact write
  slots, and monotonic `Version` tracking in `StatGraph`, shared-base overlays in `GrantedSkill.Stats`, incremental
  `ActiveSkillSet` updates, cached/indexed `GemSupports` lookups, memoized fast-path ID/aura-bit lookup caches in
  `StatConditions`, and sleep-when-idle gates on 30 Hz player loops.
- **Combat & loot**: framed `AreaDelta.Add` fast path in `SendWorldRecord`, cached `HitAilmentContext` on projectile
  volleys and Herald bursts, lazily allocated effects list with inline spread/shown slots in `MonsterElementalAilments`,
  version-guarded projectile/Herald offense caches and `ChargeSession` fast guards, indexed `EffectRules` and
  passive/curse caching, dense tag bitsets in `ModCatalog`, tag-signature-keyed `ItemRolls` pools, cumulative
  `ItemDrops` weight tables, hash-indexed `UniqueCatalog` lookups, and pre-filtered Domain-3 `MonsterModCatalog`
  affixes.
- **Spatial, AI & content**: flat open-addressed `BlockerSet`, incremental blocker frame reuse, devirtualized
  `ClientPathfinder` with coarse-edge caching, generation-stamped `MonsterSurround` grids, O(1)-backed `MonsterTable` /
  `ProjectileRuntime`, spatial sweep retention for Chain/Split/Repeat, chunked `HostileGrounds` / `CorpseGrid`,
  time-sliced Legion stasis spawns, cached `SimulacrumRewards` pools, dirty-flagged `DeliriumMirrorEncounter`
  checkpoints, `bulk: true` wave spawns (including `Expedition` and `Abyss`), eager `PlayerEntered` state init in
  `MtxStatisticTracking`, and O(1)/spatial guards across Beyond, Strongboxes, Harbinger, Breach, Blight, Mercenary,
  Deepwater, Shrines, Valdo, Maven, Essence, and Elusive.

## Stat sources with a gain-Elusive stat (2026-12-22)

A character with any chance to gain Elusive (on critical strike, on kill or on reaching low life) never took the
`EquipmentStatSources` fast match: its Elusive flag always asked for the full key comparison. The cached result now
keeps the qualification (source, grant, low life threshold) it matched with, and the fast match uses the flag while the
live state still has it. `PerfBench`, Release, three interleaved runs per build on a saved level 100 character with 9 %
chance to gain Elusive on critical strike, medians:

| Scenario / metric | Before (`5b4d919c59`) | After |
|---|---:|---:|
| `stats`: `CharacterPlayerStats` per call | 1,790.9 µs / 1,049.7 KB | 257.3 µs / 131.0 KB |
| `statflips`: poison / moving per call | 1,740.5 / 1,546.0 µs | 267.3 / 212.6 µs |
| `skills`: full `PlayerSkills` per call | 26,151.5 µs / 12,456.9 KB | 9,722.4 µs / 4,035.6 KB |
| `sweep`: `SupportedHit` allocated per call | 1,348.1 KB | 276.7 KB |
| `fight` (no Elusive): Stats phase per frame | 964.2 µs / 99.1 KB | 932.1 µs / 99.1 KB |

`sweep` times vary too much between runs to compare on this character. Live `stat-builds` was not measured.

## Flask uses and kept skills (2026-12-22)

A flask use saved its spent charges at once, which raised `PlayerInventories.Changes` and dropped every answer kept for
that count: the active skills, the supported skills and the frame stats. Flasks that use themselves did that several
times a second in a fight. Charges are now spent through `ChangeUnsaved`, like the ones kills refill, and
`EquipmentSnapshot` returns the same array while no worn item changed. No kept answer may read a flask's current
charges. Same character, 300 flask uses, one in-process run per build (Before `9f34a82777`, After `2244e6dc39`), so
treat the numbers as rough:

| Per flask use | Before | After |
|---|---:|---:|
| The use itself (median) | 6.4 ms | 1.4 ms |
| The Stats phase after it (median) | 4.4 ms | 0.9 ms |
| Allocated | 3,570 KB | 418 KB |

## Summoner hot paths, predictive movement, and projectile slicing (2026-12-22)

Release `PerfBench` runs on the same host (one scenario per process) comparing `origin/main` (`52c6abe682`, single
baseline run) against `fix/summoner-perf-predictive-movement-latency` (`069b594a53`, after Round 5 review fixes and
removal of `GolemRefreshFastCache`; median and range over 3 runs per scenario; `stats`/`statflips` retained from
`667bdc4e04` as unchanged). Subsequent hardening commits in Round 6 (`82623c04ad`), Round 7 (`9e74c65af8`), and Round 8
(`b2d6b8d48c`) updated `Messages.cs`, `Projectiles.cs`, `AreaFrames.cs`, `GolemCombat.cs`, `MinionOutcomes.cs`,
`PlayerMinions.cs`, `GolemSkills.cs`, `SummonMechanics.cs`, `SpectreChildren.cs`, `Summons.cs`, and `Combat.cs` without
re-running `PerfBench`. PR #2565 review fixes (`8d3049453b`, `72d877804a`, `2bd283e150`) also updated `Messages.cs`, `ShieldCharge.cs`, `Combat.cs`,
`SkillCastPipeline.cs`, `AreaBuffs.cs`, `OwnAuras.cs`, `ReceivedAuras.cs`, `GolemCombat.cs`, `GolemDamage.cs`,
`SpectreChargeRoars.cs`, and `MinionLifetap.cs` without re-running `PerfBench`. Follow-up fixes (`e54e36f693` through
`06ab03fe3f`, plus style-wrap cleanup `2b9659197a`) also updated `Combat.cs`, `Connection.cs`, `Messages.cs`,
`ShieldCharge.cs`, `GolemCombat.cs`, `GolemDamage.cs`, `GolemSkills.cs`, `Golems.cs`, `MinionChargeClocks.cs`,
`MinionUtility.cs`, `Monsters.cs`, and `SpectreReactions.cs` (preserving pause `ChannelEndId` / solo stall
`ResumeHoldGraceChannelEnds`, deferring `PlayerSkillsChange` via `PendingMinionSkillRefreshes`, flushing Convocation
recall teardowns, and tracking `PublishedFlinchGenerations` / `PendingFlinchTeardowns`) without re-running `PerfBench`. Units: `juiced` `MB` (and `killburst` prose `MB` rounded from raw `B`) are decimal (`10^6` B),
while `PerfBench` `KB` figures (`stats`, `statflips`, `fight`, `lockstep`) are binary `1024`-based KiB (printed as `KB`
by `PerfBench`):

| Scenario / metric | Before (`52c6abe682`) | After (`069b594a53`, 3-run median) |
|---|---:|---:|
| `stats`: `CharacterPlayerStats` per call (`667bdc4e04`) | 153.82 µs / 73.526 KB | 162.174 (158.406–163.386) µs / 73.53 (73.53–73.532) KB |
| `statflips`: poison per call (`667bdc4e04`, 0 misses) | 204.454 µs / 75.544 KB | 212.859 (211.409–218.738) µs / 75.544 (75.542–75.544) KB |
| `statflips`: moving per call (`667bdc4e04`, 0 misses) | 160.852 µs / 75.466 KB | 169.903 (164.606–171.673) µs / 75.466 (75.466–75.467) KB |
| `fight`: Stats phase per frame | 761.179 µs / 98.957 KB | 734.922 (719.307–744.574) µs / 94.965 (94.964–95.079) KB |
| `fight`: full `PlayerSkills` per call | 8,454.913 µs / 3,868.215 KB | 8,660.61 (8,515.56–8,685.2) µs / 3,868.07 (3,867.86–3,868.15) KB |
| `fight`: wire (`lists=1`, `deltas=3960`, `90.235 KB`) | identical counts/bytes | identical counts/bytes |
| `killburst` (`STRICT=1`): survive frame max | 28.466 ms | 31.356 (29.447–31.586) ms |
| `killburst` (`STRICT=1`): shatter frame max | 32.757 ms | 31.809 (29.726–32.731) ms |
| `killburst` (`STRICT=1`): survive allocated | 17,799,392 B | 17,520,960 (17,520,192–17,532,696) B |
| `killburst` (`STRICT=1`): shatter allocated | 21,517,376 B | 21,266,048 (21,263,384–21,266,752) B |
| `killburst` (`STRICT=1`): survive / shatter stat-builds CPU | 0.772 % / 1.218 % | 0.908 (0.83–0.939) % / 1.37 (1.275–1.387) % |
| `juiced`: frame p50 / p95 | 7.884 / 19.844 ms | 8.529 (8.4–9.289) / 20.242 (18.956–21.202) ms |
| `juiced`: frame p99 / max | 33.824 / 189.773 ms | 41.876 (33.138–53.793) / 192.621 (184.938–199.2) ms |
| `juiced`: frames > 33 ms / allocated | 4 / 224.942 MB | 3 (3–4) / 224.518 (222.009–225.275) MB |
| `juiced`: repeat burst / Legion activation max | 73.883 / 33.824 ms | 78.062 (77.695–78.847) / 41.876 (33.138–53.793) ms |
| `juiced`: stat-builds time (CPU) / `CharacterStatSources` | 138.029 ms (1.743 %) / 408 | 147.804 ms (1.867 %, 1.844–1.874 %) / 412 (409–413) |
| `lockstep`: idle alloc/frame / CPU | 57.104 KB / 356.711 ms/s | 56.979 (50.925–57.008) KB / 343.377 (335.354–354.138) ms/s |
| `lockstep`: idle frame total p50 / p99 | 0.259 / 2.988 ms | 0.344 (0.316–0.379) / 3.303 (3.108–3.383) ms |
| `lockstep`: fight alloc/frame / CPU | 210.506 KB / 91.75 ms/s | 171.886 (168.265–199.183) KB / 94.019 (93.553–97.62) ms/s |
| `lockstep`: fight frame total p50 / p99 | 0.525 / 5.126 ms | 0.562 (0.546–0.623) / 5.457 (4.835–5.672) ms |

Parity checks: `juiced` encounter counts matched the `52c6abe682` baseline on all 3 runs (`190` hits, `96`
kills/shatters, `209` Legion, `16` Breach, `3` Abyss, `12` Harbinger, `23` Strongbox guards, `24` Beyond packs, `96`
Delirium kills, `33` ground drops: `16` first, `17` repeat). A clean-process baseline `PlayerSkillsChange` wire SHA-256
(`841` bytes) matched identically between `52c6abe682` and `667bdc4e04`
(`6F1F31786D63E0D936323CEDED03C56A04C631D5FB6528D96ED8C51A3BB71BE7`). Every `069b594a53` median allocation metric
matched or improved vs baseline (unchanged `stats` retained from `667bdc4e04` was `73.526` → `73.53` KB): `fight` Stats
(`98.957` → `94.965 KB/frame`), `lockstep` idle (`57.104` → `56.979 KB/frame`), `lockstep` fight (`210.506` →
`171.886 KB/frame`, −18.3 %), `killburst` survive/shatter (`17.80` → `17.52 MB` / `21.52` → `21.27 MB`), and `juiced`
(`224.942` → `224.518 MB`). `stat-builds` CPU moved slightly higher (`juiced`:
`1.743 %` → `1.867 %` median; `killburst`: `0.772 % / 1.218 %` → `0.908 % / 1.37 %` median), down from Round 3
(`2.116 %` and `1.066 % / 1.549 %`).

30-minion summoner combat micro-benchmark (temporary Release harness, 30 allied minions + 10 hostile targets, 200 steps;
binary `1024`-based MiB / KiB):

| Metric | Before (`52c6abe682`) | After (`069b594a53`, 3-run median) |
|---|---:|---:|
| Elapsed (ms/step) | 747.75 ms (3.739 ms/step) | 683.41 (678.73–687.87) ms (3.417 ms/step) |
| Allocated (KiB/step) | 67.54 MiB (345.8 KiB/step) | 47.03 MiB (240.8 KiB/step) |
| `MonsterMotionRevision` delta | 1,204 | 70 |
| `0x02bc` skill updates (unchanged idle kit) | 0 | 0 |

Removing `GolemRefreshFastCache` in `069b594a53` improved the 30-minion micro-bench further versus `667bdc4e04`
(`704.47 ms / 47.63 MiB` → `683.41 ms / 47.03 MiB`) while deleting 213 lines (`+1 / -213` net `-212` for the cache;
`+2 / -215` total in `GolemSkills.cs` including `MinionStatIndex.Table` removal and comment) and reverting `AreaBuffs.cs`
(`+1 / -7` net `-6`).

The unchanged idle-kit micro-benchmark emits `0` skill updates in both runs and does not exercise active-cast `0x02bc`
deduplication; a separate temporary end-to-end test through `GolemActionRecords` across 20 identical active casts (with
deferred signature commit) emitted `1/20` skill updates alongside `20/20` `0x01ab` action starts.

Note: `GolemMoveLocked` / `GolemMoveAtGate` enforce a server-side cap of 8 issued minion move orders per area frame
(bypassed off-frame when `!InAreaFrame || !Frames.Running`, with Lockstep budget-deferred moves resetting `NextMove` to
retry next frame) as a heuristic to prevent client 1024-node pathfinder budget starvation; it is not a retail protocol
constant. Live-client verification against PoE 3.29.3c/d remains pending (benchmarks measured on headless Linux);
the Windows 11 `WindowsTimerResolution` EcoQoS opt-out was confirmed on Windows 11 during PR review.

## Trinity and stat diagnostics (2026-12-27)

In the Release PerfBench `fight` scenario (24 skills, 400 frames), skill stat updates fell from 3,960 on
`2fe21cc490` to 936 on `052869493c`. Each sent one full skill list. Total skill messages fell from 90.235 to
18.798 KB. The benchmark checks the ring's buff stacks without a client.

`Game_TRACE=combat` includes enemy debuffs, Rage, Soul Eater, Onslaught, Ward, Aspect of the Cat charge changes,
Cyclone radius, timed buffs, automatic flask triggers, utility flask effects and flask charges from consumed corpses.
These traces and stat diagnostics share a bounded queue.
The worker reports dropped lines if the log writer falls behind.
Its timestamps reflect when it writes the batch, so use the event's game time to compare it with an area frame.
