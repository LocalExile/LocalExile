# Data-driven effect rules, stat conditions, and formula engine

The Game module reads combat effects, stat mappings and gameplay formulas from the `fx_*` tables in `world.db`. Charges and Phasing on Kill retain a C# reference path during migration. See the [framework design](effect-rules-design.md) for the rollout and parity requirements.

## Consolidated database schema (`sql/updates/pending_world/`)

The first five pending world updates introduce the schema and baseline rows.

1. `01_fx_schema_and_vocabulary.sql`: Widens `fx_rule_sources.kind` to all 9 giver kinds (`stat`, `item`, `currency`, `area`, `buff`, `skill`, `always`, `passive`, `monster`), upgrades `fx_stats` to the coverage ledger table (`11,935` stats), and populates the controlled vocabulary tables (`fx_triggers`, `fx_conditions`, `fx_actions`, `fx_targets`, `fx_values`, `fx_timers`, `fx_givers`, `fx_limits`, `effect_skills`, `effect_buffs`) and supporting mapping schemas.
2. `02_fx_rules_and_skills.sql`: Adds the built rules (`392` enabled built `fx_rules` total with `main`), `26` `effect_skills`, and `3` `effect_buffs`.
3. `03_fx_modifiers_and_mappings.sql`: Populates `fx_modifiers` (`2,879`), `fx_skill_stats` (`552`), `fx_lines` (`53`), `fx_item_local` (`35`), `fx_per_attribute` (`27`), `fx_aliases` (`29`), `fx_aura_effects` (`7`), and `fx_reads_as` (`6`).
4. `04_fx_quantities_and_formulas.sql`: Populates `fx_quantities` (`2,435` entries, including `728` rows declaring table expressions. A formula affects gameplay when a runtime caller evaluates it).
5. `05_fx_stats_ledger.sql`: Populates the `11,935`-row `fx_stats` catalog with handling status (`modifier`, `rule`, `item`, `code`, `display`, `deferred`, `none`).

## Core runtime components

- **Rule compilation & execution:** [FxRules.cs](../../../Modules/Core/Game/Effects/FxRules.cs) compiles `fx_rules` rows (plus `AreaGrants` and `MonsterRules`) into runtime rules in [EffectRules.cs](../../../Modules/Core/Game/Effects/EffectRules.cs), with specialized fast-path sets in `EffectRules.FastPaths.cs` and action implementations in `EffectKinds.cs`.
- **Stat conditions & folding:** [StatConditions.cs](../../../src/GameServer.Gateway/Item/StatConditions.cs) loads `fx_modifiers` into an immutable table and resolves conditional stats (`while_*`, `if_*`, `affected_by`, `recently`, charge/attribute/aura conditions) and preserves the original key for mechanics that consume their own stat at hit time.
- **Compiled formula engine:** [Formula.cs](../../../src/GameServer.Gateway/Data/Formula.cs) compiles `fx_quantities` string expressions (supporting arithmetic, comparisons, `clamp`, `min`, `max`, `floor`, `ceil`, `round`, `round_even`, `trunc`, `abs`, `pow`, `sqrt`, `log10`, `ln`) into typed `Func<decimal[], decimal>` / `Func<double[], double>` delegates exposed through `Quantities` (`For`, `Run`, `RunDouble`, `Of`) and bridge classes (`CombatFormulaBridge`, `ContentFormulaBridge`, `LeagueFormulaBridge`, `QuantityFormulaBridge`). A `float32:` prefix evaluates inputs, constants and intermediate results in single precision. Ritual prices use this to preserve the client’s rounding at Tribute boundaries.

## Modding hooks (JSON and C#)

All mod registrations track ownership via `GameEventOwners.Own` and are automatically cleaned up when a mod unloads or reloads.

### 1. Data-only JSON mods (`ModFxData`)

Any mod (including pure data-only mods with no C# assembly) can place `fx_rules.json` or `fx_rules/*.json` in its mod folder (`Mods/Binaries/<id>/`). [ModFxData.cs](../../../Modules/Core/Game/Effects/ModFxData.cs) automatically loads and validates:
- `rules`: array of `fx_rules` definitions (supports `disable_rules` to turn off shipped rules by ID)
- `modifiers`, `quantities`, `skill_stats`, `aliases`, `per_attribute`, `item_local`: overlays onto `StatConditions`, `Quantities`, and `GameData`. These lookups currently use process-wide values

### 2. Programmatic C# mod APIs

- **Effect rules & custom extensibility ([EffectRules.cs](../../../Modules/Core/Game/Effects/EffectRules.cs)):**
  - `EffectRules.RegisterCondition(owner, name, check)` — registers custom `if` condition predicates (accepted directly by `FxRules` and `ModFxData`).
  - `EffectRules.RegisterValue(owner, name, resolve)` — registers custom dynamic counters/values for `count`, `per`, `at_least`, and `at_most`.
  - `EffectRules.RegisterAction(owner, kind)` — registers custom `EffectRules.Kind` actions usable in `fx_rules` / `fx_rules.json`.
  - `EffectRules.Add(owner, rules)` / `EffectRules.Disable(owner, ruleIds)` — dynamically adds or disables rules at runtime.
  - `EffectRules.FireCustomTrigger(player, eventName, ...)` — raises custom trigger events for rules using the `custom` trigger.
- **Conditional modifiers ([StatConditions.cs](../../../src/GameServer.Gateway/Item/StatConditions.cs)):**
  - `StatConditions.AddOverlay(owner, rows)` — merges additional `fx_modifiers` rows cleanly.
- **Compiled formulas ([Formula.cs](../../../src/GameServer.Gateway/Data/Formula.cs)):**
  - `Quantities.Set(id, formula)` and `Quantities.SetScoped(owner, overrides)` — overrides or adds `fx_quantities` formulas dynamically.
- **Data overlays ([GameData.cs](../../../src/GameServer.Gateway/Data/GameData.cs)):**
  - `GameData.AddFxTableOverlay(...)` — scoped overlay for `fx_skill_stats`, `fx_aliases`, `fx_per_attribute`, and `fx_item_local`.
