# Pre-PR review checklist

Short verification pass for both contributors and maintainers before marking a PR ready.
It covers the recurring runtime and parity blind spots that static compilation and single-player smoke tests miss.

## 1. PoE 3.29 parity and evidence

- Cite `data/client.db`, `ClientStrings`, `.dat` / `.ot` files, or a live client observation for mechanic rules—do not
  guess from memory (applies to reviewers as well before changing or reversing a PR's mechanic).
- Check proxy/summon ownership (totem, trap, mine, minion), off-hand / dual-wield separation, and double-counting
  between base stats, items, and buffs.

## 2. Lifecycle, cleanup, and hot reload

- Verify state cleanup across all six exits: **death**, **town/hideout entry**, **area exit/re-entry**, **disconnect**,
  **action cancel**, and **module hot-reload**.
- In `Modules/Core/Game/`, use `RuleTable` for state keyed by long-lived objects such as catalogs and connections.
  `Store` also supports players and areas. Both clear their state on module unload.

## 3. Co-op, party, and isolation matrix

Check four scenarios for every new encounter, station, boss, reward, or portal:

1. **Newcomer / re-entrant:** Does a player entering mid-encounter or re-entering after death/portal receive area
   headers, restored object states, and per-player `ViewOf` scoping?
2. **Owner vs. killer vs. visitor:** If another party member lands the kill or interacts, does quest/duel/loot credit
   go to the intended player?
3. **Owner disconnects or leaves armed:** Does an open UI, portal, or encounter clean up cleanly for remaining party
   members without leaking or crashing?
4. **Broadcast and scope:** Does each viewer receive each update once, and is persistent state isolated to the right
   scope (`Character` vs. `Account + League` vs. `Account`)?

## 4. Security, persistence, and zero tick-thrashing saves

- **Window-open and sibling-opcode sweep:** For any new or changed inventory, stash, trade, locker, or module-window
  packet handler, grep every sibling opcode touching the same storage and verify open-window, ownership, bounds, and
  offered-item guards hold on all of them.
- **Relational persistence:** When adding a property to `SavedItem`, `Save`, `AccountStash.Save`, or `SavedTab`, wire
  it into `SaveRows.cs` and SQL schema (`SaveRowsRoundTripTests` enforces round-trip coverage).
- **No periodic SQLite rewrites:** Never write to SQLite on a timer tick or area entry unless a dirty flag was flipped
  by a real state change; verify in-memory cache rollback on transaction failure and never invoke external callbacks
  while holding internal locks.

## 5. Post-wave dead-code and duplicate-helper sweep

- After multi-commit or multi-wave edits, review `git diff main...HEAD` for orphaned encoders, unreachable flows, or
  duplicate helpers/rules (for example a second `0x285` builder or duplicate window close handler) and delete them.

## 6. Performance and published-mod compatibility

- Hot paths (per hit, per kill, per stat lookup, per-tick loop): follow [performance.md](performance.md#hot-paths) and
  compare allocations and timings against `main` (`PerfBench`).
- For public signature changes, build the Release solution before checking published mod binaries. From the repo root,
  run `dotnet build GameServer.slnx -c Release`, then `dotnet run --project scripts/dev/mod-compat -c Release`.
  The [modding guide](modding.md) covers the offline check.

## 7. Tests, wire fidelity, and PR sizing

- Keep net new tests to `<= 2` in `tests/GameServer.Gateway.Tests/` (deterministic RNG, no sleeps/real-time waits,
  `[GameFilesFact]` when extracted game files are required). Use the maintainer `extra-tests` label only when justified.
- For a covered content or quest surface, run the [fidelity audit](pr-checks.md#fidelity-audit-local) to compare its
  client-contract findings with main. Verify affected area headers, `0x285` indices and asset preloads separately
  using wire evidence or the live client.
- For large league systems (`> 1,000` code lines), split into two PRs when practical: **PR 1** (data, `SaveRows`, core
  rules) and **PR 2** (wire presentation, co-op, live-client polish).
