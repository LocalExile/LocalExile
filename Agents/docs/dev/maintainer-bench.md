# Maintainer testbench

Scheduled maintainer verification for core gameplay, protocol, sync, persistence, performance, and crash invariants
outside PR unit tests. PR CI ([tests.yml](../../../.github/workflows/tests.yml)) stays fast by checking builds,
published mod ABI compatibility, and pure framework invariants on `ubuntu-latest` without ReadyToRun precompilation
(`-p:Precompile=false`); wider full-stack and performance checks run here on a once- or twice-daily cadence.

## Architecture

| Tier | Where it runs | Cadence | What it checks |
|---|---|---|---|
| **Tier 1 (Headless Full-Stack)** | Linux or Windows (`scripts/bench/run.py --tier 1`, or `.github/workflows/maintainer-bench.yml` on `main`) | Twice daily (06:00 & 18:00 UTC) | Solution build + `Data`/`Core`/`Gateway` suites + `mod-compat`, all 7 real-TCP `TestBench` pillars, `PerfBench` regression gate, and static/data/levelgen oracles |
| **Tier 2 (Real-Client Live)** | Maintainer Windows host with `Client/Game.patched.exe` (`scripts/bench/run.py --tier 2`) | Once daily overnight | Isolated `live.ps1 -Release` stack with `Game_TRACE=sync,lag,latency`, dual Predictive & Lockstep `sync_drive` + threshold-gated `sync_report`, `nullifier-tour`, optional rotating `campaign.ps1` act slice, and crash/log sentinel |

## Pillars (`scripts/bench/TestBench/`)

`scripts/bench/TestBench/TestBench.csproj` is excluded from `GameServer.slnx` so contributor PR builds pay zero
compile time. It boots real loopback TCP Auth, Auth Control, and Gateway servers (`InProcessServerStack`) with real
Salsa20 + HNC encryption, `AreaFrames`, core modules, and isolated SQLite saves, driven by `SimulatedPoEClient`.

| Pillar | Scope |
|---|---|
| `lockstep-predictive` | Identical walk sequences over real TCP in both Lockstep (`0x018e`/`0x0192`/`0x0195` + `0x02b7` frames) and Predictive (`0x0025` + `0x01ab` echoes), verifying HNC zero-byte decode and zero unexpected `0x01b7` teleports |
| `movement-drift` | Multi-segment obstacle paths against `ClientPathfinder` (real `data/game-files.zip` Coast terrain when present, synthetic obstacle arena otherwise), chill speed scaling, `MonsterBlockers`, and movement skill landings (`Leap Slam`, `Blink Arrow`, `Flame Dash`) |
| `equips` | Full gear equip/unequip over real TCP (`0x0028`/`0x002a`), weapon swap (`0x00dd`), attribute-requirement cascade, gem unsocket/resocket (`0x002f`/`0x0030`), currency rolling, and exact stat/skill restoration |
| `interactions` | Stash tab request (`0x003c`) + deposit/withdraw, NPC dialogue close cleanup (`0x0085`), skill bar + Pantheon, and 2-client co-op party invite/accept + abrupt peer disconnect survival |
| `saves` | Full persistent-state mutation (gear, bag, passives, stash, gold, quest flags, Pantheon), zero idle-tick SQLite flush assertion, clean reconnect deep-compare, abrupt TCP drop recovery, and SQLite `PRAGMA integrity_check` + `foreign_key_check` |
| `combat` | Real non-`/kill` combat across Melee (`Cleave` + `Multistrike`), Bow/Spell Projectiles (`Split Arrow` + `Pierce` + `GMP`, `Fireball` + `Fork`), Area/DoT (`Ice Nova` + Bleed), Proxies (`Summon Skeletons`, `Holy Flame Totem`), Leech, and multi-phase bosses |
| `crashes-fuzz` | Closed-window/out-of-bounds item/stash/NPC probes + deterministic malformed encrypted TCP fuzz sessions alongside a healthy bystander client, plus unobserved task exception and fatal Gateway log scanning |
| `perf` | `scripts/bench/perf_gate.py` running `scripts/perf/PerfBench` (`charges`, `equip-churn`, `save-flush`, `coop-4p`, `stats`, plus `--scenarios full` for `sweep`/`planner`) against `scripts/bench/perf-baseline.json` |
| `oracles` | `verify_delivery.py` always; `scripts/re/exits --quests --seeds 1`, `fidelity_audit.py --calibrate`, and `polish_audit.py --fail-on-unclassified` when `data/game-files.zip` is present; `scripts/re/levelgen/gate.ps1 -NoTests` when `data/walkability/` has captures |

## Usage

Run Tier 1 locally:

```bash
python3 scripts/bench/run.py --tier 1
```

Run a single pillar (also used as the bisect target):

```bash
python3 scripts/bench/run.py --pillar combat
```

Refresh the local performance baseline JSON after an intentional change:

```bash
python3 scripts/bench/perf_gate.py --save-baseline --build
```

Run Tier 2 overnight on a Windows maintainer machine (with `Client/Game.patched.exe`):

```powershell
python scripts/bench/run.py --tier 2 --campaign-act auto
```

## Automated Regression Bisect & Rollback Triage

`scripts/bench/run.py` records each pillar's `last_green_sha` in `artifacts/bench/state.json`. When a Tier 1 pillar
regresses, run with `--auto-bisect` or invoke `scripts/bench/auto_bisect.py` directly:

```bash
python3 scripts/bench/auto_bisect.py --pillar combat --good <last_green_sha> --bad HEAD
```

`auto_bisect.py` creates a disposable detached git worktree, runs `git bisect start --first-parent` over merged PR commits
using exit codes `0` (pass), `1` (regression), and `125` (unbuildable/skip), identifies the offending PR number, and
inspects its diff:

- **Code-only PR:** classified as `safe-revert` with the exact `git revert -m 1 <sha>` command.
- **Touches merged `sql/updates/`:** classified as `fix-forward-only`, because `SqlUpdater` records applied SQL SHA-1
  hashes and refuses reverted update files on existing databases.
