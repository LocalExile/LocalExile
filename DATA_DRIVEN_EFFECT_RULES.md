# Data-Driven Effect Rules & Formula System (Reference / Showcase Draft)

> **Note for LocalExile maintainers & coding agents:**
> This branch (`draft/data-driven-effect-rules`, branched from our private `effect-rules-tables` line on top of current `main`) is shared as a **reference / showcase Draft PR** so you and your agents can inspect the entire data-driven system in one place.
>
> **You probably do not want to merge this PR wholesale.** Instead, feel free to have your agents browse this guide, run the tests, inspect specific subsystems, and cherry-pick whichever pieces make sense for `main` (e.g., the compiled `Formula.cs` engine, `fx_modifiers` / `fx_item_local` / `fx_per_attribute` / `fx_skill_stats`, individual `fx_rules` vocabulary parts, the `fx_stats` coverage ledger, or specific passive/keystone/unique/map-mod fixes).

---

## 1. Executive Summary & Live Coverage

Most Path of Exile item modifiers, passive nodes, ascendancies, flasks, map modifiers, and combat formulas follow reusable patterns. Instead of writing a bespoke C# function for every unique item, notable, or scaling rule, this branch moves those definitions into **27 SQLite tables** in `world.db` plus a compiled expression engine (`Formula.cs`) and a general rule engine (`Modules/Core/Game/Effects/`).

All numbers below are measured live against `world.db` built from this branch + the 3.29.3 `client.db`:

| Metric | Live Count | Coverage |
|---|---|---|
| Data-driven SQLite tables (`fx_*` + `effect_*`) | **27 tables** | — |
| Rule vocabulary parts built (`triggers`, `conditions`, `actions`, `targets`, `values`, `timers`, `givers`) | **106 / 106** | **100%** |
| Total `fx_rules` rows | **383 rows** | **288** enabled `engine='effects'` + **86** `main` (`engine IS NULL`) + 8 placeholders + 1 retired |
| Table-driven compiled math formulas (`fx_quantities`) | **72 / 1,785** | Active & parity-tested against code |
| Game-wide stat ledger (`fx_stats` handled ≠ `none`) | **5,859 / 11,703** | **50.1%** (`modifier` 2,600 · `code` 1,833 · `item` 1,053 · `rule` 365 · `display` 8) |
| **Unique items** with **100% of stat lines handled** | **829 / 1,338** | **62.0%** (471 partial, 38 untouched) |
| **Unique item stat lines** handled | **6,058 / 6,910** | **87.7%** (**71.3%** directly backed by `fx_*` tables; **95.0%** of uniques use at least one `fx_*` row) |
| **Passive tree nodes** with **100% of stat lines handled** | **3,487 / 4,907** | **71.1%** (**77.0%** of all 8,018 passive stat lines; **58.5%** of nodes use at least one `fx_*` row) |
| — Ascendancy nodes (100% handled) | **568 / 740** | **76.8%** |
| — Small passives (100% handled) | **2,051 / 2,780** | **73.8%** |
| — Notables (100% handled) | **797 / 1,271** | **62.7%** |
| — Keystones (100% handled) | **71 / 116** | **61.2%** |

Further detailed reference docs already exist inside the branch at:
- `Agents/docs/dev/effect-rules-guide.md` (concise onboarding guide)
- `Agents/docs/dev/effect-rules.md` (table schemas, argument contracts, design notes)

---

## 2. How the System Works

### 2.1 The Layered Resolution Ladder

Whenever a stat or mechanic needs to be implemented, it lands on the cheapest layer that can express it without custom C#:

1. **Alias (`fx_aliases`)** — A stat that is simply another stat under a different ID (e.g., `Shadowed Blood`, `Anointed Flesh`, `Indomitable Resolve` reservation/stat aliases).
2. **Modifier / Scaling Table (`fx_modifiers`, `fx_per_attribute`, `fx_item_local`, `fx_skill_stats`, `fx_aura_effects`, `fx_lines`, `fx_reads_as`)** — Plain stats gated by a condition (`while_shocked`, `during_flask`, `on_full_life`, etc.), scaled per attribute/charge/socket, scoped locally to an equipped slot (such as Left Ring / Right Ring uniques), or scoped to a specific skill ID.
3. **Declarative Rule (`fx_rules` + `fx_rule_sources` / `fx_rule_when` / `fx_rule_if` / `fx_rule_do`)** — One sentence stored as relational rows:
   - **Giver (`fx_rule_sources`)**: Who/what carries the rule (`stat`, `item`, `skill`, `passive`, `buff`, `area`, `monster`, `currency`, `always`).
   - **When (`fx_rule_when`)**: What event or cadence triggers it (`hit`, `kill`, `when_hit`, `block`, `stun`, `critical`, `skill_use`, `skill_hit`, `flask_use`, `inflict`, `item_use`, `area_enter`, `area_made`, `death`, `interval`, `active`, `custom`).
   - **If (`fx_rule_if`)**: Zero or more conditions (chance, cooldown, enemy/self state, rarity, weapon/slot, skill type, damage type, flask kind, recently, count, etc.).
   - **Do (`fx_rule_do`)**: One or more actions (`recover`, `charge`, `buff`, `debuff`, `curse`, `ailment`, `damage`, `grant`, `ground`, `skill`, `summon`, `projectile`, `remove`, `count`, `drop`, `item`, `area`, `quantity`, `raise`) with explicit **target**, **value source** (`roll`, `fixed`, `stat`, `per`, `sum`, `event`, `source`, `counter`, `area_level`, `quantity`), and **timers** (`duration`, `cooldown`, `delay`, `repeat`, `window`, `source`).
4. **Compiled Table Formula (`fx_quantities` + `Formula.cs`)** — Mathematical quantities whose formula expression is stored in SQLite, compiled once to a .NET expression-tree delegate (`Func<decimal[], decimal>` or `Func<double[], double>`), and called directly from combat/character math with zero interpreter overhead.
5. **C# Code** — Reserved for spatial/geometric logic, wire protocols, bespoke state machines, or non-standard mechanics; still recorded in `fx_stats` (`handled = 'code'`, `ref = '<File.cs>'`) so coverage audits stay accurate.

### 2.2 Startup Compilation & Hot-Path Cost

- **Compile once at startup/reload (`FxRules.Compile` + `EffectRules` + `GameData.Reload`)**: Relational rows in `fx_rules` and `fx_rule_*` are validated and compiled when `world.db` loads, never parsed during combat. Invalid rows are refused with explicit diagnostics (`[rules] refused ...`) at startup.
- **Zero cost for non-carriers**: Rules are indexed by carrier/stat. If a character or monster does not carry a rule's stat/source, combat hot paths do not allocate or evaluate it.
- **Monster rule fast path**: `MonsterRules.StepMonsterRulesLocked` maintains a fast path for periodic/nearby monster rules without per-tick allocations.
- **Dual-engine coexistence with `main`**: `fx_rules` includes an `engine` column:
  - `engine IS NULL`: Rows owned by upstream `main`'s validated `ItemEffectRules` engine (86 rows on current `main`, untouched and validated by `main`'s own checks).
  - `engine = 'effects'`: Rows compiled and executed by this branch's generalized `FxRules` / `EffectRules` engine (288 enabled rows across 14 books).
  - `EffectRules.Enabled` can toggle the generalized engine off to A/B compare against legacy code, and `EffectRules.Describe(player)` inspects every live rule standing on a character.

### 2.3 Compiled Table Formulas (`Formula.cs` + `fx_quantities`)

`src/GameServer.Gateway/Data/Formula.cs` implements a lightweight, self-contained expression compiler (~360 lines, zero external dependencies):
- **Grammar**: literals, named variables, `+ - * / %`, `< <= > >= == !=`, `&& || !`, ternary `a ? b : c`, parentheses, and helpers `floor`, `ceil`, `trunc`, `round` (half away from zero), `round_even` (half to even), `abs`, `min`, `max`, `clamp`, `pow`, `sqrt`.
- **Arithmetic fidelity**: Compiles to `Func<decimal[], decimal>` (matching character/pool decimal math to the last unit) or `Func<double[], double>` (for per-hit floating-point hot paths).
- **Strict validation**: Every variable referenced in a formula must be declared by its `QuantityHooks` site; unknown names throw a `FormatException` with character offset at load time.
- **Verification**: All 72 active table formulas were parity-tested against the original C# implementations across randomized inputs (`tests/GameServer.Gateway.Tests/QuantityFormulaParityTests.cs`).

---

## 3. Complete 27-Table Inventory

| Table | Rows | Role | Primary C# Consumers |
|---|---:|---|---|
| `fx_rules` | 383 | Master rule catalog (`id`, `book`, `title`, `status`, `engine`, `enabled`) | `FxRules.cs`, `EffectRules.cs`, `ItemEffectRules.cs` |
| `fx_rule_sources` | 400 | What grants each rule (`kind`, `key`) | `FxRules.cs`, `Givers.cs` |
| `fx_rule_when` | 388 | Trigger(s) + trigger JSON args | `FxRules.cs`, `TriggersAndTimers.cs` |
| `fx_rule_if` | 383 | Condition(s) + condition JSON args | `FxRules.cs`, `TriggersAndTimers.cs` |
| `fx_rule_do` | 394 | Action(s), target, value source, timers | `FxRules.cs`, `Actions.cs`, `Targets.cs` |
| `fx_triggers` | 17 | Trigger vocabulary registry (17/17 built) | `TriggersAndTimers.cs` |
| `fx_conditions` | 34 | Condition vocabulary registry (34/34 built) | `TriggersAndTimers.cs` |
| `fx_actions` | 19 | Action vocabulary registry (19/19 built) | `Actions.cs`, `EffectKinds.cs` |
| `fx_targets` | 11 | Target selector vocabulary (11/11 built) | `Targets.cs` |
| `fx_values` | 10 | Value source vocabulary (10/10 built) | `EffectRules.cs`, `Counters.cs` |
| `fx_timers` | 6 | Timer kind vocabulary (6/6 built) | `TriggersAndTimers.cs`, `TimedBuffs.cs` |
| `fx_givers` | 9 | Rule carrier/giver vocabulary (9/9 built) | `Givers.cs` |
| `fx_limits` | 5 | Ignorable limit names (`curse_limit`, etc.) | `EffectLimits.cs` |
| `fx_modifiers` | 2,773 | Conditional & per-X stat translations into base stats | `PlayerStatSteps.cs`, `StatConditions.cs` |
| `fx_skill_stats` | 328 | Skill-ID-specific stat mappings | `SkillSpecificStats.cs` |
| `fx_lines` | 53 | Composite/display stat line decompositions | `GameData.cs`, `PlayerStatSteps.cs` |
| `fx_item_local` | 34 | Slot-local item stats (e.g. Left/Right Ring mods) | `ItemLocalRows.cs` |
| `fx_per_attribute` | 24 | Per-N-attribute scaling rules | `AttributeOffenceSources.cs` |
| `fx_aliases` | 23 | Direct stat-to-stat alias mappings | `ItemStatAliases.cs` |
| `fx_aura_effects` | 7 | Aura effect modifier mappings | `AuraCatalog.cs` |
| `fx_reads_as` | 6 | Stat equivalence / read-as mappings | `GameData.cs` |
| `fx_quantities` | 1,785 | Catalog of game math quantities (**72** running `formula='table'`) | `Formula.cs`, `QuantityHooks.cs` |
| `fx_stats` | 11,703 | Complete ledger of all PoE stats (`handled`, `ref`, `why`, `fit`, `checked`) | Audit / coverage tooling |
| `fx_stat_notes` | 27 | Design notes and edge-case annotations on stats | Documentation / audit |
| `effect_skills` | 26 | Item-triggered granted skill definitions (area hit, pulse, aura, ground, buff) | `GrantedSkillRules.cs` |
| `effect_buffs` | 3 | Custom data-defined buff stat bundles | `TimedBuffs.cs`, `Bundles.cs` |
| `effect_rules` | 30 | Earlier JSON-format rules (superseded by normalized `fx_rules`) | `EffectRules.cs` |

### `fx_rules` Breakdown by Book (`engine = 'effects'`, enabled = 288)

| Book | Rules | Examples |
|---|---:|---|
| `items` | 60 | Triggered item skills, unique item procs, slot/corrupted interactions |
| `flasks` | 37 | Flask-use triggers, Vessel of Vinktar, flask ground/buff/ailment rules |
| `charges` | 33 | Frenzy/Power/Endurance/Spirit charge gain, spend, and discharge rules |
| `debuffs` | 32 | Intimidate, Unnerve, Maim, Hindering, Crushed, Exposure on hit/nearby |
| `recovery` | 27 | Life/Mana/ES recovery on hit, kill, block, stun, or flask use |
| `nearby` | 25 | Nearby enemy/ally auras (Garb of the Ephemeral, Fell Fen, nearby debuffs) |
| `curses` | 24 | Curse on hit, curse when hit (ignoring curse limit), random hex, mark triggers |
| `buffs` | 22 | Onslaught, Phasing, Unholy Might, Adrenaline, Fortify, timed stat bundles |
| `ailments` | 14 | Ignite/Shock/Chill/Freeze/Bleed/Poison triggers and spread/prolif |
| `ground` | 11 | Consecrated, Chilled, Shocked, Burning, Desecrated, Caustic ground |
| `events` | 5 | Area enter, area made, death, custom event triggers |
| `minions` | 3 | Minion-targeted grants and summon rules |
| `monsters` | 2 | Monster-giver combat and periodic rules |
| `area` | 1 | Area-wide standing grant rules |

---

## 4. Complete 106 / 106 Vocabulary Reference

Every vocabulary part below has `built = 1` and working engine support:

- **Triggers (`fx_triggers`, 17/17):** `active`, `area_enter`, `area_made`, `block`, `critical`, `custom`, `death`, `flask_use`, `hit`, `inflict`, `interval`, `item_use`, `kill`, `skill_hit`, `skill_use`, `stun`, `when_hit`
- **Conditions (`fx_conditions`, 34/34):** `affected_by`, `amount`, `area_is`, `chance`, `cooldown`, `count`, `critical`, `damage_type`, `during_flask`, `enemy_avoids`, `enemy_immune`, `enemy_poison_count`, `enemy_rarity`, `enemy_state`, `enemy_state_at_death`, `flask_kind`, `full_life`, `has_buff`, `has_mark`, `inflicted`, `item_is`, `low_life`, `named`, `recently`, `self_state`, `skill_type`, `source_is`, `stat_at_least`, `state`, `suppressed`, `uses`, `was_not_chilled_before`, `weapon`, `worn_slot`
- **Actions (`fx_actions`, 19/19):** `ailment`, `area`, `buff`, `charge`, `count`, `curse`, `damage`, `debuff`, `drop`, `grant`, `ground`, `item`, `projectile`, `quantity`, `raise`, `recover`, `remove`, `skill`, `summon`
- **Targets (`fx_targets`, 11/11):** `allies_near`, `area`, `enemies_area`, `enemies_near`, `enemy`, `ground`, `item_self`, `item_target`, `minions`, `players_area`, `self`
- **Values (`fx_values`, 10/10):** `area_level`, `counter`, `event`, `fixed`, `per`, `quantity`, `roll`, `source`, `stat`, `sum`
- **Timers (`fx_timers`, 6/6):** `cooldown`, `delay`, `duration`, `repeat`, `source`, `window`
- **Givers (`fx_givers`, 9/9):** `always`, `area`, `buff`, `currency`, `item`, `monster`, `passive`, `skill`, `stat`

---

## 5. Active Table-Driven Formulas (`fx_quantities`, 72 / 1,785)

All 72 formulas below execute directly from compiled SQLite expressions (`formula = 'table'`) and are verified against legacy code in `QuantityFormulaParityTests.cs`:

- **Core Pools & Attributes (8):** `maximum_life`, `maximum_mana`, `life_to_energy_shield`, `accuracy_rating_base`, `accuracy_rating_final`, `energy_shield_+%_from_intelligence`, `evasion_rating_+%_from_dexterity`, `melee_physical_damage_+%_from_strength`
- **Defences, Hit & Crit (11):** `armour_damage_reduction`, `evasion_rating_base`, `defence_scaled`, `hit_chance`, `critical_strike_chance`, `critical_damage`, `effective_resistance`, `maximum_resistance`, `maximum_block_chance`, `maximum_spell_block_chance`, `suppressed_damage`
- **Regeneration, ES Recharge & Leech (10):** `life_regeneration_per_minute`, `mana_regeneration_per_minute`, `energy_shield_regeneration_per_minute`, `energy_shield_recharge_base_per_minute`, `energy_shield_recharge_delay_seconds`, `energy_shield_recharge_per_minute`, `leech_instance_maximum_%`, `leech_instance_rate_%_per_second`, `leech_rate_maximum_%_per_minute`, `energy_shield_leech_rate_maximum_%_per_minute`
- **Ailments — Damaging, Non-Damaging & Alternate (13):** `ignite_damage_per_second_%`, `ignite_duration_seconds`, `bleed_damage_per_second_%`, `bleed_duration_seconds`, `poison_damage_per_second_%`, `poison_duration_seconds`, `chill_duration_seconds`, `shock_duration_seconds`, `chill_shock_effect`, `freeze_duration_seconds`, `alternate_ailment_duration_seconds`, `alternate_ailment_effect`, `alternate_ailment_non_hit_effect`
- **Impale & Ward (7):** `impale_duration_seconds`, `impale_hits_per_stack`, `impale_stored_damage`, `impale_stored_damage_%`, `maximum_ward`, `ward_bypass_damage`, `ward_restoration_delay_seconds`
- **Stun & Block Recovery (5):** `stun_chance`, `stun_effective_damage`, `player_stun_duration_seconds`, `monster_stun_duration_seconds`, `player_block_recovery_seconds`
- **Flasks (7):** `flask_max_charges`, `flask_charges_per_use`, `flask_charge_gain_multiplier`, `flask_kill_charges`, `flask_effect_multiplier`, `flask_recovery_amount`, `flask_recovery_seconds`
- **Skill Area (2):** `skill_area_radius_multiplier`, `skill_area_radius_percent`
- **Experience & Monster/Party Scaling (9):** `experience_effective_monster_level`, `experience_level_penalty`, `monster_base_life`, `monster_base_damage`, `monster_life_+%_from_rarity`, `monster_damage_+%_from_rarity`, `monster_attack_speed_+%_from_rarity`, `monster_experience_from_rarity`, `party_monster_life_+%`

---

## 6. What We Used It For & Gameplay Fixes Included

Building out the data tables and auditing `fx_stats` against `client.db` surfaced and fixed a large number of missing or broken mechanics across the game:

### Passives, Keystones, Notables & Ascendancies
- **Keystones wired (`KeystoneMechanics.cs`, `Progression.cs`, `Player.cs`, `IncomingDamage.cs`):**
  - *Hollow Palm Technique* (unencumbered dual-wield attack speed + flat physical per Dexterity)
  - *Everlasting Sacrifice* (Mahuxotl's Machination — 100% ES fill triggers +5% max all res for 4s)
  - *Herald of Doom*, *Disciple of Kitava*, *Nature's Presence*, *Veteran's Awareness*, *Retaliation*, *Phase Acrobatics*
  - *Ghost Dance* & *Divine Shield* (audited and verified in `IncomingDamage.cs`)
- **Ascendancies & Standout Notables:**
  - *Necromancer — Fell Fen* (`nearby` standing `fx_rule`: nearby enemies have 0 Chaos Resistance)
  - *Shadowed Blood*, *Anointed Flesh*, *Indomitable Resolve* (`fx_aliases`)
  - *Oath of the Maji* (boots movement speed when empty sockets), *Longshot* & *Adjacent Animosity* (projectile travel distance scaling in `Projectiles.cs`), *Efficient Explosives* & *Expert Sabotage* (mine detonate twice chance in `PlacedSkills.cs`), *Victim Maker* (Malediction at 33% curse duration in `Curses.cs`), *Trap skill effect duration*, *Sword reduce enemy block chance*
  - Lucky non-crit lightning rolls (`HitRollModifiers.cs`), projectiles pierce all nearby targets (`ProjectileRelease.cs`), hits against Marked enemies cannot be blocked/suppressed (`MonsterMods.cs`), life/mana-cost-as-added-damage spell stats (`GemSupports.Rules.cs`), shield armour-to-ES & evasion-to-armour conversions (`Progression.cs`)
  - 26+ conditional cluster/tree notables added via `fx_modifiers` and 38+ event/standing rules via `fx_rules` (`91`–`93` SQL migrations).

### Unique Items
- **829 / 1,338** enabled uniques have 100% of their stat lines handled (**87.7%** of all unique stat lines).
- **20+ ring-slot uniques** handled via `fx_item_local` (`left_ring` / `right_ring` slot-aware modifiers).
- **26 item-triggered granted skills** via `effect_skills` (area hits, pulses, auras, ground patches, buffs).
- **Fan-favorite uniques wired via rules & targeted hooks:**
  - *Garb of the Ephemeral* (nearby enemies cannot deal critical strikes — standing `nearby` `fx_rule`)
  - *Vessel of Vinktar* (shock effect rule), *Berek's Respite* (ignite spread on kill), *Mahuxotl's Machination*, *Steal Power/Frenzy/Endurance Charges on Hit*, *Prevent #% of reflected damage*, *Damage reflected to enemies leeched as Life*
  - *All 11 `local_*_if_item_corrupted` stats* (`ItemModStats.cs`), weapon shock-as-though-more-damage, weapon ignore physical DR chance, main-hand/off-hand attack damage, movement skill damage, physical damage with Unholy Might, chance to gain skill cost as Mana when paid, Self-Crushed standing rule.

### Map Modifiers & Monster / Area Systems
- **Map ground patches (`HostileGrounds.cs`):** Burning, Desecrated, Chilled, Shocked, and Consecrated Ground + radius/density scaling + *Unaffected by Desecrated Ground*.
- **Map player hexes (`MapPlayerHexes.cs`):** Map *Enfeeble* + *Unaffected by Enfeeble* / Grace interaction (joining Temporal Chains, Vulnerability, Elemental Weakness).
- **Map combat & drops:** `map_items_drop_corrupted_%` (`KillRewards.cs`), periodic 20-second monster Frenzy/Power/Endurance charges (`MonsterCharges.cs`), monster accuracy rating & map boss AoE (`MapModApply.cs`).

---

## 7. Theoretical Limits When Finished

### What Data-Driven Tables Can Cleanly Absorb (~85–95% of PoE's Stat & Rule Surface)
1. **Nearly all passive tree nodes, ascendancies, cluster notables, and unique item lines** that grant conditional stats, per-attribute/per-charge/per-socket scaling, triggered buffs/debuffs/curses/ailments/recovery/charges, nearby auras, ground patches, or granted skill triggers.
2. **Nearly all pure mathematical combat & character formulas (`fx_quantities`):** Currently 72 of 1,785 cataloged quantities are table-driven; the remaining ~1,700 (skill scaling, DoT multi/conversion, reservation, minion scaling, trap/mine/totem caps, crafting weights, etc.) can migrate incrementally into `fx_quantities` with unit-tested parity against existing code.
3. **Monster modifiers, map modifiers, and Atlas passives:** All 9 givers (`monster`, `area`, `passive`, `item`, `skill`, `buff`, `currency`, `stat`, `always`) and all 11 targets (`enemies_area`, `players_area`, `allies_near`, `minions`, etc.) are already built, so monster/map/Atlas mechanics can become rows just like player items.
4. **Mod-shipped custom content without C#:** Once mods can register SQL/data rows at load time (on top of the existing `EffectRules.Register` / `Game.RegisterTriggeredSkillExecutor` hooks), custom uniques, passives, flasks, and league mechanics can be authored purely as data with zero compilation.

### What Should Naturally Stay in C#
- **Spatial geometry, collision, pathing, and projectile trajectories** (chained arcs, wall bounces, multi-stage rain/nova visuals, custom hitboxes).
- **Multi-phase boss AI & encounter choreography** (state machines, arena transitions, custom scripted sequences).
- **Client binary wire codecs & protocol layout** (packet serialization, component payloads, sync state).
- **Transactional crafting / inventory / stash mutations** where atomicity, item regeneration, and database persistence matter.

---

## 8. Agent & Maintainer Cherry-Pick Guide

If you or your agents want to pull specific pieces into `main` without adopting the whole branch, the subsystems are cleanly separable:

| Subsystem | Key C# Files | SQL / Data Files | Tests |
|---|---|---|---|
| **Compiled Formula Engine** (zero-dep expression tree compiler + 72 parity-tested formulas) | `src/GameServer.Gateway/Data/Formula.cs`<br>`src/GameServer.Gateway/Combat/QuantityHooks.cs` | `sql/updates/pending_world/81_*.sql`, `82_*.sql`, `83_*.sql`, `85_*.sql`, `86_*.sql` | `tests/GameServer.Gateway.Tests/QuantityFormulaParityTests.cs` |
| **Conditional / Slot-Local / Skill-Specific Stat Tables** (`fx_modifiers`, `fx_item_local`, `fx_per_attribute`, `fx_aliases`, `fx_skill_stats`) | `Modules/Core/Game/Player/ItemLocalRows.cs`<br>`Modules/Core/Game/Player/ItemStatAliases.cs`<br>`Modules/Core/Game/Player/AttributeOffenceSources.cs`<br>`Modules/Core/Game/Effects/SkillSpecificStats.cs`<br>`src/GameServer.Gateway/Item/StatConditions.cs` | `sql/base/world/` + `sql/updates/pending_world/` (`fx_modifiers`, `fx_item_local`, `fx_per_attribute`, `fx_aliases`, `fx_skill_stats`) | `tests/GameServer.Gateway.Tests/PassiveAndUniqueBatchTests.cs` |
| **Generalized Rule Engine (106/106 vocabulary)** | `Modules/Core/Game/Effects/FxRules.cs`<br>`EffectRules.cs`, `Actions.cs`, `Targets.cs`, `Givers.cs`, `TriggersAndTimers.cs`, `Bundles.cs`, `Counters.cs`, `TimedBuffs.cs`, `MonsterRules.cs`, `GrantedSkillRules.cs`, `Grants.cs` | `sql/updates/pending_world/73_*.sql` through `90_*.sql`, `96_main_rules_engine_sync.sql` | `EffectActionTests.cs`, `EffectGiverTests.cs`, `EffectTargetTests.cs`, `EffectPartsCompleteTests.cs` |
| **Keystone, Ascendancy & Notable Fixes** | `Modules/Core/Game/Passive/KeystoneMechanics.cs`<br>`Progression.cs`, `HitRollModifiers.cs`, `ProjectileRelease.cs`, `Projectiles.cs`, `PlacedSkills.cs`, `Curses.cs` | `sql/updates/pending_world/91_*.sql`, `92_*.sql`, `93_*.sql`, `95_*.sql` | `KeystoneAndUniqueGoalTests.cs`, `PassiveAndUniqueBatchTests.cs` |
| **Map Modifiers & Ground Patches** | `Modules/Core/Game/Skill/HostileGrounds.cs`<br>`MapPlayerHexes.cs`, `MapModApply.cs`, `KillRewards.cs`, `MonsterCharges.cs` | `sql/updates/pending_world/94_fx_map_mods_and_atlas.sql` | `MapModsAndUniquesGoalTests.cs` |
| **Fan-Favorite Unique Fixes** (Berek's, Mahuxotl's, Garb, Corrupted local stats, Reflect, etc.) | `Modules/Core/Game/Monster/MonsterAilments.cs`<br>`IncomingDamage.cs`, `ItemModStats.cs`, `Combat.cs`, `WeaponTypeDamage.cs` | `sql/updates/pending_world/92_*.sql`, `93_*.sql`, `95_*.sql` | `KeystoneAndUniqueGoalTests.cs`, `MapModsAndUniquesGoalTests.cs` |
| **`fx_stats` Coverage Ledger** | `src/GameServer.Storage/GameDataStore.cs` | `fx_stats` rows across `pending_world/` | Query directly via SQLite |

### Handy SQLite Queries for Agents Inspecting `world.db`

```sql
-- 1. Coverage breakdown of every PoE stat in fx_stats
SELECT handled, COUNT(*) FROM fx_stats GROUP BY handled ORDER BY COUNT(*) DESC;

-- 2. All active table-driven formulas
SELECT name, unit, expression FROM fx_quantities WHERE formula = 'table' ORDER BY name;

-- 3. Rules by engine and book
SELECT COALESCE(engine, 'main') AS engine, book, COUNT(*)
FROM fx_rules WHERE enabled = 1 AND status = 'built'
GROUP BY engine, book ORDER BY engine, COUNT(*) DESC;

-- 4. Inspect any specific rule end-to-end
SELECT r.id, r.book, r.title,
       (SELECT json_group_array(kind || ':' || key) FROM fx_rule_sources s WHERE s.rule = r.id) AS sources,
       (SELECT json_group_array(trigger || ' ' || args) FROM fx_rule_when w WHERE w.rule = r.id) AS when_parts,
       (SELECT json_group_array(condition || ' ' || args) FROM fx_rule_if i WHERE i.rule = r.id) AS if_parts,
       (SELECT json_group_array(action || '->' || target || ' ' || args) FROM fx_rule_do d WHERE d.rule = r.id) AS do_parts
FROM fx_rules r WHERE r.id = 'fell_fen_nearby_zero_chaos_res';
```
