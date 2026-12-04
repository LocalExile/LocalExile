# Data-Driven Effect Rules & Formula System (Reference / Showcase Draft)

> **Note for LocalExile maintainers & coding agents:**
> This branch (`draft/data-driven-effect-rules`, updated from our private `effect-rules-tables` line on top of current `main` `8e87fb593`) is shared as a **reference / showcase Draft PR** so you and your agents can inspect the entire data-driven system in one place.
>
> **You probably do not want to merge this PR wholesale.** Instead, feel free to have your agents browse this guide, run the tests, inspect specific subsystems, and cherry-pick whichever pieces make sense for `main` (e.g., the compiled `Formula.cs` engine + 728 parity-tested table formulas with live Combat/Content wiring, `fx_modifiers` / `fx_item_local` / `fx_per_attribute` / `fx_skill_stats`, individual `fx_rules` vocabulary parts including `grant_unique_bundle`, `grant_mod_bundle`, `override_resistance` & `convert_all`, the `fx_stats` coverage ledger at 98.2%, or specific passive/keystone/mastery/unique/atlas/map-mod fixes).

---

## 1. Executive Summary & Live Coverage

Most Path of Exile item modifiers, passive nodes, ascendancies, masteries, cluster jewels, eldritch implicits, flasks, map modifiers, and combat formulas follow reusable patterns. Instead of writing a bespoke C# function for every unique item, notable, or scaling rule, this branch moves those definitions into **27 SQLite tables** in `world.db` plus a compiled expression engine (`Formula.cs`) and a general rule engine (`Modules/Core/Game/Effects/`).

All numbers below are measured live against a clean `world.db` built from this branch (`0` SQL errors) + the 3.29.3 `client.db`:

| Metric | Live Count | Coverage |
|---|---|---|
| Data-driven SQLite tables (`fx_*` + `effect_*`) | **27 tables** | — |
| Rule vocabulary parts built (`triggers`, `conditions`, `actions`, `targets`, `values`, `timers`, `givers`) | **110 / 110** | **100%** (incl. `grant_unique_bundle`, `grant_mod_bundle`, `override_resistance`, `convert_all`) |
| Total `fx_rules` rows | **426 rows** | **331** enabled `engine='effects'` + **86** `main` (`engine IS NULL`) + 8 placeholders + 1 retired |
| Table-driven compiled math formulas (`fx_quantities`, `formula='table'`) | **728 / 2,435** | Active, zero-alloc & parity-tested against code (Waves 1–18; live-wired across Combat + 13 Content modules) |
| Game-wide stat ledger (`fx_stats` handled ≠ `none`) | **11,721 / 11,935** | **98.21%** (`code` 6,804 · `modifier` 2,931 · `item` 1,187 · `rule` 406 · `display` 393 · `214` retired/legacy honestly `none`) |
| **Unique items** with **100% of stat lines handled** | **1,354 / 1,354** | **100.0%** (0 partial, 0 untouched — including all 10 Sanctum Unique Relics, Fairgraves' Tricorne, Replica Cortex, The Draugur's Lantern) |
| **Unique item stat lines** handled | **100%** | Every stat line across all 1,354 enabled uniques is wired or classified (~74% directly backed by `fx_*` tables; ~96% of uniques use at least one `fx_*` row) |
| **Passive + Atlas tree nodes** with **100% of stat lines handled** | **4,907 / 4,907** | **100.0%** (0 unhandled nodes across Character Passive Tree, Alternate Ascendancies, Phrecia Spirits, and Atlas Passive Tree!) |
| — Ascendancy nodes (100% handled) | **740 / 740** | **100.0%** |
| — Notables (100% handled) | **1,271 / 1,271** | **100.0%** |
| — Small passives (100% handled) | **2,780 / 2,780** | **100.0%** |
| — Keystones (100% handled) | **116 / 116** | **100.0%** (all Character + all 31 Atlas Keystones) |

Further detailed reference docs already exist inside the branch at:
- `Agents/docs/dev/effect-rules-guide.md` (concise onboarding guide)
- `Agents/docs/dev/effect-rules.md` (table schemas, argument contracts, design notes)

---

## 2. How the System Works

### 2.1 The Layered Resolution Ladder

Whenever a stat or mechanic needs to be implemented, it lands on the cheapest layer that can express it without custom C#:

1. **Alias (`fx_aliases`)** — A stat that is simply another stat under a different ID (e.g., `Shadowed Blood`, `Anointed Flesh`, `Indomitable Resolve` reservation/stat aliases).
2. **Modifier / Scaling Table (`fx_modifiers`, `fx_per_attribute`, `fx_item_local`, `fx_skill_stats`, `fx_aura_effects`, `fx_lines`, `fx_reads_as`)** — Plain stats gated by a condition (`while_shocked`, `during_flask`, `while_focused`, `on_full_life`, etc.), scaled per attribute/charge/socket, scoped locally to an equipped slot (such as Left Ring / Right Ring uniques), or scoped to a specific skill ID.
3. **Declarative Rule (`fx_rules` + `fx_rule_sources` / `fx_rule_when` / `fx_rule_if` / `fx_rule_do`)** — One sentence stored as relational rows:
   - **Giver (`fx_rule_sources`)**: Who/what carries the rule (`stat`, `item`, `skill`, `passive`, `buff`, `area`, `monster`, `currency`, `always`).
   - **When (`fx_rule_when`)**: What event or cadence triggers it (`hit`, `kill`, `when_hit`, `block`, `stun`, `critical`, `skill_use`, `skill_hit`, `flask_use`, `inflict`, `item_use`, `area_enter`, `area_made`, `death`, `interval`, `active`, `custom`).
   - **If (`fx_rule_if`)**: Zero or more conditions (chance, cooldown, enemy/self state, rarity, weapon/slot, skill type, damage type, flask kind, recently, count, etc.).
   - **Do (`fx_rule_do`)**: One or more actions (`recover`, `charge`, `buff`, `debuff`, `curse`, `ailment`, `damage`, `grant`, `grant_unique_bundle`, `grant_mod_bundle`, `override_resistance`, `convert_all`, `ground`, `skill`, `summon`, `projectile`, `remove`, `count`, `drop`, `item`, `area`, `quantity`, `raise`) with explicit **target**, **value source** (`roll`, `fixed`, `stat`, `per`, `sum`, `event`, `source`, `counter`, `area_level`, `quantity`), and **timers** (`duration`, `cooldown`, `delay`, `repeat`, `window`, `source`).
   - **Composable Unique & Mod Bundles (`grant_unique_bundle`, `grant_mod_bundle`)**: Any map modifier, monster modifier, aura, or item can project any unique item's full non-local stats + matching `fx_rules` (or any list of `Mods` / explicit stat maps, with optional `exclude_stats` and `include_rules`) onto `enemies_area`, `enemies_near`, `allies_near`, `minions`, `players_area`, `self`, `area`, `item_self`, or `item_target` (e.g. *"Enemies in Area have Kaom's Roots"*).
4. **Compiled Table Formula (`fx_quantities` + `Formula.cs`)** — Mathematical quantities whose formula expression is stored in SQLite, compiled once to a .NET expression-tree delegate (`Func<decimal[], decimal>` or `Func<double[], double>`), and called directly from combat/character math with zero interpreter overhead.
5. **C# Code** — Reserved for spatial/geometric logic, wire protocols, bespoke state machines, or non-standard mechanics; still recorded in `fx_stats` (`handled = 'code'`, `ref = '<File.cs>'`) so coverage audits stay accurate.

### 2.2 Startup Compilation & Hot-Path Cost

- **Compile once at startup/reload (`FxRules.Compile` + `EffectRules` + `GameData.Reload`)**: Relational rows in `fx_rules` and `fx_rule_*` are validated and compiled when `world.db` loads, never parsed during combat. Invalid rows are refused with explicit diagnostics (`[rules] refused ...`) at startup.
- **Zero cost for non-carriers**: Rules are indexed by carrier/stat. If a character or monster does not carry a rule's stat/source, combat hot paths do not allocate or evaluate it.
- **Allocation-free combat hooks**: `MonsterRules.StepMonsterRulesLocked` maintains a zero-alloc fast path for periodic/nearby monster rules, and hot-path `QuantityHooks` / `MonsterBlocks` evaluations avoid per-hit heap allocations.
- **Dual-engine coexistence with `main`**: `fx_rules` includes an `engine` column:
  - `engine IS NULL`: Rows owned by upstream `main`'s validated `ItemEffectRules` engine (86 rows on current `main`, untouched and validated by `main`'s own checks).
  - `engine = 'effects'`: Rows compiled and executed by this branch's generalized `FxRules` / `EffectRules` engine (331 enabled built rows across 15 books).
  - `EffectRules.Enabled` can toggle the generalized engine off to A/B compare against legacy code, and `EffectRules.Describe(player)` inspects every live rule standing on a character.

### 2.4 Data-Driven Mod Rules Loader (`ModFxData`)

Mods — including **pure data-only mods with zero C#** (just `mod.json` + `fx_rules.json` or `fx_rules/*.json`) — can now ship custom `fx_rules`, `fx_modifiers`, `fx_quantities`, `fx_skill_stats`, `fx_aliases`, `fx_per_attribute`, and `fx_item_local` entries directly:

- `ModHost` allows data-only mods that contain `fx_rules.json` or `fx_rules/*.json` and fires `GameEvents.ModLoaded(modId, folder)`.
- `Modules/Core/Game/Effects/ModFxData.cs` automatically loads any `<modFolder>/fx_rules.json` and `<modFolder>/fx_rules/*.json` files on mod load (and exposes `ModFxData.LoadFile` / `ModFxData.LoadJson` for C# mods).
- Every registered rule, modifier overlay (`StatConditions.AddOverlay`), quantity override (`Quantities.SetScoped`), and data table overlay (`GameData.AddFxTableOverlay`) is owned under `GameEventOwners.Own(modId, ...)` so unloading or hot-reloading a mod atomically removes every entry it added without restarting the server.

### 2.3 Compiled Table Formulas (`Formula.cs` + `fx_quantities`)

`src/GameServer.Gateway/Data/Formula.cs` implements a lightweight, self-contained expression compiler (~370 lines, zero external dependencies):
- **Grammar**: literals, named variables, `+ - * / %`, `< <= > >= == !=`, `&& || !`, ternary `a ? b : c`, parentheses, and helpers `floor`, `ceil`, `trunc`, `round` (half away from zero), `round_even` (half to even), `abs`, `min`, `max`, `clamp`, `pow`, `sqrt`, `log10`, `ln`.
- **Arithmetic fidelity**: Compiles to `Func<decimal[], decimal>` (matching character/pool decimal math to the last unit) or `Func<double[], double>` (for per-hit floating-point hot paths).
- **Strict validation**: Every variable referenced in a formula must be declared by its `QuantityHooks` site; unknown names throw a `FormatException` with character offset at load time.
- **Verification**: All **728** active table formulas are parity-tested against the original C# implementations across randomized inputs (`QuantityFormulaParityTests.cs` + `GoalWave1To3Tests.cs` through `GoalWave17To20AndBundlesTests.cs`), with **28+ newly live-wired gameplay call sites** in Combat (`Curses.cs`, `PlayerDebuffs.cs`, `HitMitigation.cs`, `PlayerHitMitigation.cs`) and Content (`SanctumCombat.cs`, `RitualTables.cs`, `HarvestLifeforce.cs`, `BlightEncounter.cs`, `BlightTowers.cs`, `ExpeditionEncounter.cs`, `UltimatumObjectives.cs`, `DelveMine.cs`, `DelveJourney.cs`, `IncursionTables.cs`, `AbyssEncounter.cs`, `DeliriumMirrorEncounter.cs`, `HeistMissionController.cs`).

---

## 3. Complete 27-Table Inventory

| Table | Rows | Role | Primary C# Consumers |
|---|---:|---|---|
| `fx_rules` | 426 | Master rule catalog (`id`, `book`, `title`, `status`, `engine`, `enabled`) | `FxRules.cs`, `EffectRules.cs`, `ItemEffectRules.cs` |
| `fx_rule_sources` | 443 | What grants each rule (`kind`, `key`) | `FxRules.cs`, `Givers.cs` |
| `fx_rule_when` | 431 | Trigger(s) + trigger JSON args | `FxRules.cs`, `TriggersAndTimers.cs` |
| `fx_rule_if` | 413 | Condition(s) + condition JSON args | `FxRules.cs`, `TriggersAndTimers.cs` |
| `fx_rule_do` | 444 | Action(s), target, value source, timers | `FxRules.cs`, `Actions.cs`, `Targets.cs` |
| `fx_triggers` | 17 | Trigger vocabulary registry (17/17 built) | `TriggersAndTimers.cs` |
| `fx_conditions` | 34 | Condition vocabulary registry (34/34 built) | `TriggersAndTimers.cs` |
| `fx_actions` | 23 | Action vocabulary registry (23/23 built) | `Actions.cs`, `EffectKinds.cs`, `Bundles.cs` |
| `fx_targets` | 11 | Target selector vocabulary (11/11 built) | `Targets.cs` |
| `fx_values` | 10 | Value source vocabulary (10/10 built) | `EffectRules.cs`, `Counters.cs` |
| `fx_timers` | 6 | Timer kind vocabulary (6/6 built) | `TriggersAndTimers.cs`, `TimedBuffs.cs` |
| `fx_givers` | 9 | Rule carrier/giver vocabulary (9/9 built) | `Givers.cs` |
| `fx_limits` | 5 | Ignorable limit names (`curse_limit`, etc.) | `EffectLimits.cs` |
| `fx_modifiers` | 2,874 | Conditional & per-X stat translations into base stats | `PlayerStatSteps.cs`, `StatConditions.cs` |
| `fx_skill_stats` | 328 | Skill-ID-specific stat mappings | `SkillSpecificStats.cs` |
| `fx_lines` | 53 | Composite/display stat line decompositions | `GameData.cs`, `PlayerStatSteps.cs` |
| `fx_item_local` | 35 | Slot-local item stats (e.g. Left/Right Ring mods) | `ItemLocalRows.cs` |
| `fx_per_attribute` | 25 | Per-N-attribute scaling rules | `AttributeOffenceSources.cs` |
| `fx_aliases` | 23 | Direct stat-to-stat alias mappings | `ItemStatAliases.cs` |
| `fx_aura_effects` | 7 | Aura effect modifier mappings | `AuraCatalog.cs` |
| `fx_reads_as` | 6 | Stat equivalence / read-as mappings | `GameData.cs` |
| `fx_quantities` | 2,435 | Catalog of game math quantities (**728** running `formula='table'`) | `Formula.cs`, `QuantityHooks.cs`, `Wave15–18*Formulas.cs` |
| `fx_stats` | 11,935 | Complete ledger of all PoE stats (**11,721 / 98.21%** handled; 214 retired/legacy honestly `none`) | Audit / coverage tooling |
| `fx_stat_notes` | 27 | Design notes and edge-case annotations on stats | Documentation / audit |
| `effect_skills` | 26 | Item-triggered granted skill definitions (area hit, pulse, aura, ground, buff) | `GrantedSkillRules.cs` |
| `effect_buffs` | 3 | Custom data-defined buff stat bundles | `TimedBuffs.cs`, `Bundles.cs` |
| `effect_rules` | 30 | Earlier JSON-format rules (superseded by normalized `fx_rules`) | `EffectRules.cs` |

### `fx_rules` Breakdown by Book (`engine = 'effects'`, enabled = 315 built)

| Book | Rules | Examples |
|---|---:|---|
| `items` | 60 | Triggered item skills, unique item procs, slot/corrupted interactions |
| `flasks` | 44 | Flask-use triggers, Vessel of Vinktar, flask ground/buff/ailment rules |
| `debuffs` | 37 | Intimidate, Unnerve, Maim, Hindering, Crushed, Exposure on hit/nearby |
| `charges` | 33 | Frenzy/Power/Endurance/Spirit charge gain, spend, and discharge rules |
| `nearby` | 32 | Nearby enemy/ally auras (Garb of the Ephemeral, Fell Fen, nearby debuffs) |
| `buffs` | 27 | Onslaught, Phasing, Unholy Might, Adrenaline, Fortify, timed stat bundles |
| `recovery` | 26 | Life/Mana/ES recovery on hit, kill, block, stun, or flask use |
| `curses` | 24 | Curse on hit, curse when hit (ignoring curse limit), random hex, mark triggers |
| `ground` | 11 | Consecrated, Chilled, Shocked, Burning, Desecrated, Caustic ground |
| `ailments` | 9 | Ignite/Shock/Chill/Freeze/Bleed/Poison triggers and spread/prolif |
| `events` | 5 | Area enter, area made, death, custom event triggers |
| `minions` | 3 | Minion-targeted grants and summon rules |
| `monsters` | 2 | Monster-giver combat and periodic rules |
| `area` | 1 | Area-wide standing grant rules |
| `skills` | 1 | Skill-triggered fire nova / ghost furnace effects (The Draugur's Lantern) |

---

## 4. Complete 110 / 110 Vocabulary Reference

Every vocabulary part below has `built = 1` and working engine support:

- **Triggers (`fx_triggers`, 17/17):** `active`, `area_enter`, `area_made`, `block`, `critical`, `custom`, `death`, `flask_use`, `hit`, `inflict`, `interval`, `item_use`, `kill`, `skill_hit`, `skill_use`, `stun`, `when_hit`
- **Conditions (`fx_conditions`, 34/34):** `affected_by`, `amount`, `area_is`, `chance`, `cooldown`, `count`, `critical`, `damage_type`, `during_flask`, `enemy_avoids`, `enemy_immune`, `enemy_poison_count`, `enemy_rarity`, `enemy_state`, `enemy_state_at_death`, `flask_kind`, `full_life`, `has_buff`, `has_mark`, `inflicted`, `item_is`, `low_life`, `named`, `recently`, `self_state`, `skill_type`, `source_is`, `stat_at_least`, `state`, `suppressed`, `uses`, `was_not_chilled_before`, `weapon`, `worn_slot`
- **Actions (`fx_actions`, 23/23):** `ailment`, `area`, `buff`, `charge`, `convert_all`, `count`, `curse`, `damage`, `debuff`, `drop`, `grant`, `grant_mod_bundle`, `grant_unique_bundle`, `ground`, `item`, `override_resistance`, `projectile`, `quantity`, `raise`, `recover`, `remove`, `skill`, `summon`
- **Targets (`fx_targets`, 11/11):** `allies_near`, `area`, `enemies_area`, `enemies_near`, `enemy`, `ground`, `item_self`, `item_target`, `minions`, `players_area`, `self`
- **Values (`fx_values`, 10/10):** `area_level`, `counter`, `event`, `fixed`, `per`, `quantity`, `roll`, `source`, `stat`, `sum`
- **Timers (`fx_timers`, 6/6):** `cooldown`, `delay`, `duration`, `repeat`, `source`, `window`
- **Givers (`fx_givers`, 9/9):** `always`, `area`, `buff`, `currency`, `item`, `monster`, `passive`, `skill`, `stat`

---

## 5. Active Table-Driven Formulas (`fx_quantities`, 728 / 2,435)

All **728** active formulas execute directly from compiled SQLite expressions (`formula = 'table'`) via `QuantityHooks.cs`, `Wave15QuantityFormulas.cs`, `Wave16LeagueFormulas.cs`, `Wave17LiveCombatFormulas.cs`, and `Wave18LiveContentFormulas.cs`, and are parity-verified against legacy C# math across `QuantityFormulaParityTests.cs` through `GoalWave17To20AndBundlesTests.cs`:

- **Character Stats, Pools, Attributes & Panel Math (~58):** `CharacterStats.cs` (28), `PanelStats.cs` (11), `AuraCatalog.cs` (8), `Progression.cs` (6), `LifeManaPoolSources.cs`, `StrengthMana.cs`, `AttributeModifiers.cs`, `GrandSpectrum.cs`, `AccuracyRating.cs`
- **Core Damage, Hit, Crit & Penetration (~42):** `DamageModel.cs` (15), `DamageStats.cs` (10), `PlayerHitDamage.cs` (6), `SpellDamage.cs` (3), `HitResistances.cs`, `ArcaneMight.cs`, `Penetration.cs`, `GemSupportDamage.cs`, `GemSupports.Rules.cs`, `TargetAccuracy.cs`
- **Defences, ES, Ward, Petrified Blood & Reservation (~45):** `EnergyShield.cs` (12), `IncomingResourceDefences.cs` (6), `LifeReservation.cs` (6), `PetrifiedBlood.cs` (6), `WardState.cs` (4), `WardBreakState.cs` / `WardBreakEffects.cs` (4), `LowLife.cs`, `PhysicalAegisState.cs`, `DamageTakenWindow.cs`
- **Recovery, Regeneration, Leech, Recoup & Kill Recovery (~40):** `ManaRecovery.cs` (10), `LeechLimits.cs` (9), `LeechRecoveryState.cs` (6), `KillRecovery.cs` (6), `PlayerHitRecovery.cs` (5), `RecoupRecovery.cs`, `RecoveryPool.cs`, `TimedLifeRecovery.cs`
- **Ailments & Damage over Time (~54):** `PlayerElementalAilments.cs` (9), `MonsterPoisons.cs` (9), `MonsterIgnites.cs` (8), `MonsterElementalAilments.cs` (10), `DamagePacket.cs` (6), `IncomingDamagingAilments.cs` (4), `MonsterAlternateAilments.cs` (3), `MonsterBleeds.cs` (3), `AilmentPanelStats.cs` (3), `MonsterContagion.cs` (3), `MonsterEssenceDrain.cs`, `MonsterRuptures.cs`, `IncomingAilmentEffects.cs`, `RecipientEffectTime.cs`
- **Combat Resources, Buffs & Debuffs (~40):** `Impale.cs` & `ImpaleStats.cs` (10), `ChargeEffects.cs` / `Charges.cs` / `ChargePanelStats.cs` (8), `FortificationState.cs` (4), `RageState.cs` (4), `RampageState.cs` (3), `Elusive.cs` (2), `TimedBlind.cs` (2), `HitReaction.cs` (2), `Lifetap.cs` (2), `SoulEaterState.cs`, `SpiderWebState.cs`, `SpiritCharges.cs`, `EnemyDebuffs.Rules.cs`
- **Flasks & Tinctures (~27):** `FlaskRecovery.cs` (10), `Tinctures.cs` (5), `FlaskCharges.cs` (4), `UtilityFlasks.cs` (4), `Flasks.cs` (3), `FlaskEffectScaling.cs` (1)
- **Skills, Timing, Area, Projectiles & Placed Skills (~30):** `PlacedSkills.cs` (5), `SkillArea.cs` (4), `Totems.cs` / `Totems.Rules.cs` (4), `SkillAttackTiming.cs` (3), `SpellCastTiming.cs` (3), `Projectiles.cs` (Far Shot, Point Blank, Deadeye Far Shot, Longshot distance ramps), `BladefallVolleys.cs` (2), `IceNovaRing.cs` (2), `SingleUseCooldown.cs` (2), `VaalSoulCost.cs` (2), `SkillDurationModifiers.cs`
- **Monsters, Items, Drops & Party Scaling (~40):** `MonsterMods.cs` (20), `MonsterCatalog.cs` (8), `ItemDrops.cs` (7), `ItemModStats.cs` (4), `PartyBonus.cs` (1)
- **Wave 8–18 Combat, Mastery, League & Live Content Formulas (~338):** `Wave8UniqueEffects.cs`–`Wave12MasteriesAndPassives.cs` (30), `Wave15QuantityFormulas.cs` (80), `Wave16LeagueFormulas.cs` (68), `Wave17LiveCombatFormulas.cs` (80), `Wave18LiveContentFormulas.cs` (80 — live-wired across Sanctum, Ritual, Harvest, Blight, Expedition, Ultimatum, Delve, Incursion, Abyss, Delirium, Heist, Betrayal, Breach, Legion, Settlers & Atlas)

*(Run `SELECT id, unit, origin, expression FROM fx_quantities WHERE formula = 'table' ORDER BY origin, id;` on `world.db` to inspect all 728 formulas.)*

---

## 6. What We Used It For & Gameplay Fixes Included

Building out the data tables and auditing `fx_stats` against `client.db` surfaced and fixed a large number of missing or broken mechanics across the game:

### Passives, Keystones, Masteries, Cluster Jewels & Ascendancies
- **4,263 / 4,907 (86.9%)** passive tree nodes have 100% of their stat lines handled (**89.7%** of all passive stat lines), including **95.1%** of Ascendancies, **86.6%** of Notables, **85.5%** of Small Passives, and **70.7%** of Keystones — covering **100% of combat passives, Passive Masteries (`MasteryMechanics.cs` + Wave 10/12), and Cluster Jewels**.
- **Keystones wired (`KeystoneMechanics.cs`, `Progression.cs`, `Player.cs`, `IncomingDamage.cs`, plus Wave 8):**
  - *Hollow Palm Technique*, *Everlasting Sacrifice* (Mahuxotl's Machination), *Herald of Doom*, *Disciple of Kitava*, *Nature's Presence*, *Veteran's Awareness*, *Retaliation*, *Phase Acrobatics*, *Ghost Dance*, *Divine Shield*, plus Wave 8 chase keystones and upstream Round 2 keystones (`48e381b6c`).
- **Focus, Threshold Jewels & Abyss Jewels (`99c`, `99f`, `99j`):**
  - Full `_while_focused` / `_during_focus` / on-focus triggers, Abyss Jewel / Gaze scaling, and **47 / 47** Threshold Jewel in-radius stats.
- **Ascendancies & Standout Notables (`Wave9CombatNotables.cs`, `Wave12MasteriesAndPassives.cs`, `91`–`99t`):**
  - *Necromancer — Fell Fen*, *Shadowed Blood*, *Anointed Flesh*, *Indomitable Resolve*, *Oath of the Maji*, *Longshot* & *Adjacent Animosity*, *Efficient Explosives* & *Expert Sabotage*, *Victim Maker*, lucky non-crit lightning rolls, projectiles pierce all nearby targets, marked enemies cannot block/suppress, life/mana-cost-as-added-damage, shield armour-to-ES & evasion-to-armour conversions, plus Waves 1–12 notables, masteries, and cluster jewels.

### Unique Items, Eldritch Implicits & Rare Mod Pools
- **1,354 / 1,354 (100.0%)** enabled uniques have 100% of their stat lines handled — including all 10 Forbidden Sanctum Unique Relics, *Fairgraves' Tricorne*, *Replica Cortex*, *The Draugur's Lantern*, *Serle's Masterwork*, *Venarius' Astrolabe*, and fishing uniques (`99v_fx_final_uniques_100pct.sql`).
- **20+ ring-slot uniques** handled via `fx_item_local` (`left_ring` / `right_ring` slot-aware modifiers).
- **26 item-triggered granted skills** via `effect_skills` (area hits, pulses, auras, ground patches, buffs).
- **100% of Searing Exarch & Eater of Worlds Eldritch Implicits** and **100% of remaining combat Player Item Mod Pools** (`Wave10MasteriesAndEldritch.cs`, `Wave11ItemModPools.cs`, `99p`, `99r`).
- **Chase & fan-favorite uniques (`Wave6UniqueEffects.cs`–`Wave8UniqueEffects.cs`):** *Garb of the Ephemeral*, *Vessel of Vinktar*, *Berek's Respite*, *Mahuxotl's Machination*, all 11 `local_*_if_item_corrupted` stats, reflect prevention/leech, charge stealing, and Waves 3–8 chase uniques.

### Map Modifiers & Monster / Area Systems
- **Map ground patches (`HostileGrounds.cs`):** Burning, Desecrated, Chilled, Shocked, and Consecrated Ground + radius/density scaling + *Unaffected by Desecrated Ground*.
- **Map player hexes (`MapPlayerHexes.cs`):** Map *Enfeeble* + *Unaffected by Enfeeble* / Grace interaction (joining Temporal Chains, Vulnerability, Elemental Weakness).
- **Map combat & drops:** `map_items_drop_corrupted_%` (`KillRewards.cs`), periodic 20-second monster Frenzy/Power/Endurance charges (`MonsterCharges.cs`), monster accuracy rating & map boss AoE (`MapModApply.cs`).

---

## 7. Theoretical Limits When Finished

### What Data-Driven Tables Can Cleanly Absorb (~85–95% of PoE's Stat & Rule Surface)
1. **Nearly all passive tree nodes, ascendancies, masteries, cluster notables, eldritch implicits, and unique item lines** that grant conditional stats, per-attribute/per-charge/per-socket scaling, triggered buffs/debuffs/curses/ailments/recovery/charges, nearby auras, ground patches, or granted skill triggers.
2. **Nearly all pure mathematical combat & character formulas (`fx_quantities`):** Currently **728 of 2,435** cataloged quantities are table-driven (covering almost all live per-hit, recovery, ailment, flask, monster, character-stat, and 13 league-content module formulas); remaining skill/crafting/league formulas can migrate incrementally into `fx_quantities` with unit-tested parity against existing code.
3. **Monster modifiers, map modifiers, and Atlas passives:** All 9 givers (`monster`, `area`, `passive`, `item`, `skill`, `buff`, `currency`, `stat`, `always`) and all 11 targets (`enemies_area`, `players_area`, `allies_near`, `minions`, etc.) are already built, so monster/map/Atlas mechanics can become rows just like player items.
4. **Mod-shipped custom content without C#:** Already built via `ModFxData` (`fx_rules.json` / `fx_rules/*.json`), allowing data-only mods to define custom rules, conditional modifiers, formula overrides, and skill/slot/attribute stat tables with automatic unload cleanup.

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
| **Compiled Formula Engine** (zero-dep expression tree compiler incl. `log10`/`ln` + 728 parity-tested formulas) | `src/GameServer.Gateway/Data/Formula.cs`<br>`src/GameServer.Gateway/Combat/QuantityHooks.cs`<br>`Wave15–18*Formulas.cs` | `81_*.sql`–`86_*.sql`, `99b`–`99zb` | `QuantityFormulaParityTests.cs`<br>`GoalWave1To3Tests.cs`–`GoalWave17To20AndBundlesTests.cs` |
| **Conditional / Slot-Local / Skill-Specific Stat Tables** (`fx_modifiers`, `fx_item_local`, `fx_per_attribute`, `fx_aliases`, `fx_skill_stats`) | `Modules/Core/Game/Player/ItemLocalRows.cs`<br>`Modules/Core/Game/Player/ItemStatAliases.cs`<br>`Modules/Core/Game/Player/AttributeOffenceSources.cs`<br>`Modules/Core/Game/Effects/SkillSpecificStats.cs`<br>`src/GameServer.Gateway/Item/StatConditions.cs` | `sql/base/world/` + `pending_world/` (`97`, `98`, `99c`, `99f`, `99p`, `99r`, `99t`) | `PassiveAndUniqueBatchTests.cs`<br>`GoalWave1To3Tests.cs`–`GoalWave17To20AndBundlesTests.cs` |
| **Generalized Rule Engine (110/110 vocabulary incl. Composable Unique/Mod Bundles)** | `Modules/Core/Game/Effects/FxRules.cs`<br>`EffectRules.cs`, `Actions.cs`, `Targets.cs`, `Givers.cs`, `TriggersAndTimers.cs`, `Bundles.cs`, `Counters.cs`, `TimedBuffs.cs`, `MonsterRules.cs`, `GrantedSkillRules.cs`, `Grants.cs` | `73_*.sql`–`90_*.sql`, `96_main_rules_engine_sync.sql`, `97`–`99ze` | `EffectActionTests.cs`, `EffectGiverTests.cs`, `EffectTargetTests.cs`, `EffectPartsCompleteTests.cs`, `GoalWave17To20AndBundlesTests.cs` |
| **Game-Wide Map, Monster, Proxy, Combat & League Stat Resolvers (98.2% `fx_stats`)** | `Modules/Core/Game/Combat/Wave19MapAndMonsterStats.cs`<br>`Modules/Core/Game/Combat/Wave20CombatProxyAndLeagueStats.cs`<br>`Modules/Core/Game/Combat/CullingStrike.cs` | `99zc_fx_map_monster_atlas_wave19.sql`<br>`99zd_fx_combat_proxy_league_wave20.sql` | `GoalWave17To20AndBundlesTests.cs` |
| **Keystone, Ascendancy, Mastery, Cluster & Notable Mechanics** | `Modules/Core/Game/Passive/KeystoneMechanics.cs`<br>`MasteryMechanics.cs`<br>`Wave9CombatNotables.cs`<br>`Wave10MasteriesAndEldritch.cs`<br>`Wave12MasteriesAndPassives.cs` | `91_*.sql`–`93_*.sql`, `95_*.sql`, `99_*.sql`, `99d_*.sql`, `99h_*.sql`, `99l_*.sql`, `99n_*.sql`, `99p_*.sql`, `99t_*.sql` | `KeystoneAndUniqueGoalTests.cs`<br>`GoalWave8And10Tests.cs`–`GoalWave12And14Tests.cs` |
| **Uniques, Focus, Threshold Jewels, Eldritch & Rare Mod Pools** | `Wave6UniqueEffects.cs`, `Wave7UniqueEffects.cs`, `Wave8UniqueEffects.cs`, `Wave10MasteriesAndEldritch.cs`, `Wave11ItemModPools.cs` | `92`, `93`, `95`, `99c`, `99d`, `99f`, `99h`, `99j`, `99l`, `99p`, `99r` | `MapModsAndUniquesGoalTests.cs`<br>`GoalWave4And6Tests.cs`–`GoalWave11And13Tests.cs` |
| **Map Modifiers & Ground Patches** | `Modules/Core/Game/Skill/HostileGrounds.cs`<br>`MapPlayerHexes.cs`, `MapModApply.cs`, `KillRewards.cs`, `MonsterCharges.cs` | `sql/updates/pending_world/94_fx_map_mods_and_atlas.sql` | `MapModsAndUniquesGoalTests.cs` |
| **Data-Driven Mod Rules Loader (`ModFxData`)** | `Modules/Core/Game/Effects/ModFxData.cs`<br>`src/GameServer.Gateway/Modding/ModHost.cs`<br>`src/GameServer.Gateway/Item/StatConditions.cs`<br>`src/GameServer.Gateway/Data/Formula.cs` (`Quantities.SetScoped`)<br>`src/GameServer.Gateway/Data/GameData.cs` (`AddFxTableOverlay`) | Pure data mods ship `mod.json` + `fx_rules.json` or `fx_rules/*.json` | `ModFxDataAndFinalUniquesTests.cs` |
| **`fx_stats` Coverage Ledger** | `src/GameServer.Storage/GameDataStore.cs` | `fx_stats` rows across `pending_world/` | Query directly via SQLite |

### Handy SQLite Queries for Agents Inspecting `world.db`

```sql
-- 1. Coverage breakdown of every PoE stat in fx_stats
SELECT handled, COUNT(*) FROM fx_stats GROUP BY handled ORDER BY COUNT(*) DESC;

-- 2. All 728 active table-driven formulas
SELECT id, unit, origin, expression FROM fx_quantities WHERE formula = 'table' ORDER BY origin, id;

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
