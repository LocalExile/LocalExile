# Phrecia Ascendancies mod

The mod `phreciaascendancies` in LocalExile-Mods (once the Legacy module `PhreciaAscendancies`) owns the existing
Phrecia family's class capabilities, read-only installed-graph verification, allocated node-stat sources and
native graph selector.
It brings the Phrecia league, whose `league.json` lists it and the mod `idols` (`"mods"`) beside the standard game
modules. Any other league can list `phreciaascendancies` independently.
League lists are startup configuration; rebuilding the mod reloads its code.

## Scope

All 19 implemented class descriptors live under `Classes/<Name>` and are enabled when the mod is loaded for the
player's league. The mod builds all 19 identities (`AscendancyCatalog.Build`) from the server's combined `phrecia`
passive graph; with the mod away a saved choice is kept and the character is refused at entry.
The league that lists the mod owns the native class selector: its `GraphSelector` (stat 21146) is sent for unascended
characters and saved Phrecia selections, and C→S 0x39 resolves the chosen `Ascendancy.dat` row to the Phrecia identity
after Izaro is beaten. `gm-commands`' `/ascendancy phrecia <Class>` still selects directly for development.
Idols are their own mod, `idols`, listed by the league beside this one; neither depends on the other.
See [Idols](idols.md).

The server half verifies the installed ordinary and original/combined alternate graph bytes read-only on admission;
it never installs, repairs or writes the client archive. The mod's optional LECE client half supplies the combined
3.29.3c graph (`Metadata/AlternateSkillGraphs/CustomAscendancyPassiveSkillGraph.psg`) as a declared replaced stock
path through LECE's read-only file overlay. Without it the client uses the stock alternate graph (missing 29 current
ordinary nodes); ordinary characters and leagues without alt ascendancies never read the overlay.

## Engine boundary and progress

Ward, Adrenaline, stun recovery, luck, attributes, item requirements and other stat-driven consumers remain reusable
in `Core/Game`, including their non-Phrecia item and ordinary-class sources.
The mod supplies Phrecia node stats before the existing equipment/attribute qualification pass.
The common resolver passes the current mode vector, preserving HardMode alternates for ordinary and optional nodes.
The existing allocation, connectivity, awards, paid refund and compare-and-save rules remain shared.
Save family, stable identity, revision, nodes, awards and unknown fields keep their existing representation.

`AscendancyPolicies` admits an optional family only when its provider is loaded, its host generation is active,
the connection's league lists that provider and the class is supported; the native selector maps rows through
`SelectorFamily` for unascended characters in a league listing one optional provider.
Selection, pre-inventory admission, point awards and passive mutations use that same boundary.
The command lists available choices only.
A missing provider or unsupported saved identity refuses admission before inventory preparation and save normalization.
It never substitutes a normal class, trims optional nodes or deletes progress.
Restoring the mod allows the existing progress to be admitted again.

## Reload ownership

`IModuleContext.Lifetime` is issued by the host for each load, including rollback loads.
Stopping makes it inactive, cancels its token and releases owned resources.
The family registration is owned by that lifetime, rather than by a module-name string alone.
Synchronous progress commits admitted under the provider gate finish before registration retirement.
Read-only policy queries take no provider lock, including saved-progress validation inside database transactions.
Mutations follow connection, provider, then database lock order.
Retirement removes the old policy and closes affected Phrecia area connections; players reconnect to current rules.
This conservative reload policy prevents continued play with missing class drawbacks.
Ordinary characters and connections in leagues that do not use the family remain open.
No durable progress is removed during reload, and an old registration handle cannot remove its replacement.

The lifetime API is cooperative: it does not drain arbitrary module tasks or revoke existing world wrappers.
Behemoth's shared Rampage engine binds its connection worker to Game and optional source-provider lifetimes.
The lock-free `SourceOwner` query exposes only a host-issued lifetime, without graph checks or provider locks.
Gateway cleanup resources contain identities, not old module delegates; retirement clears opaque combat state.
Mutations and sends also recheck current source flags and effect epochs after refunds, death and transfer.
No class-specific job runs without its optional node source.
The older Game-only worker remains historical evidence.
Bounded modular native checks cover reload/re-entry and Rampage dispatch; exact-head outcomes are recorded in the PR.
See [Behemoth's ownership and validation boundaries](behemoth.md).
Whisperer's separate opaque resource lease shares those host generations without replacing Rampage state or its worker.
Its existing resource/contact ticks drive Mana and Blind; it adds no autonomous worker.

## Validation and delivery

The common prerequisite precedes Behemoth, Whisperer, Harbinger, ordinary Inquisitor and ordinary Slayer/Deadeye.
Those PRs remain separate and are updated against actual merged predecessors.
Historical tests and native checks from before the module restructuring do not establish this candidate's readiness.
The Gateway regressions exercise host lifetime cleanup and optional-family admission, source/selector ownership,
durable progress retention, ordinary controls and replacement generation isolation without real-time waits.
The bounded native migration smoke checks one legal source-producing allocation for each of the three classes,
paid resets and normal graph controls, optional-mod reload/re-entry with retained progress,
and an ordinary connection remaining playable across that reload.
It does not repeat historical whole-class combat matrices.
Current solution, Core/Data/Gateway and native acceptance receipts belong to the exact tested base/head in `logs/`.
