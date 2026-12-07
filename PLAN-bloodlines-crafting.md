# Master Plan: Bloodline Ascendancy Classes & Crafting / Special Item States (3.29)

- **Branch:** `feat/bloodlines-and-crafting-3-29`
- **Base commit (`origin/main`):** `0efe63071` (merged 2026-12-07, merge `4a3fc3184`)
- **Scope:** PoE 3.29 parity for Bloodline Ascendancy Classes (`1/15` to `15/15`) and Crafting & Special Item States, keeping overlap out of currently open PRs.

> **Draft PR note:** This planning file stays in the draft branch for cross-machine handoff and is removed before marking the PR ready for review.

---

## Conflict Avoidance (Excluded — Covered by Merged / Open PRs)

Items already merged or actively tracked in other PRs are excluded from this branch (rechecked 2026-12-07 on `0efe63071`):
- **PR `#1843` (merged):** Influenced Exalted Orbs, Awakener's Orb, Eldritch refusal on influenced items, Harvest quality replacement, Fractured drops, Vaal 3.29 outcomes, Foulborn, gold ascendancy refunds.
- **PR `#1921` (merged):** Maps, Atlas, Kirac, anomalies, Vaal Temple.
- **PR `#1918` (open, ready):** Esh of the Storm / Tul of the Blizzard (ignore resistance, Foulborn gem levels), socketed non-cluster jewels, Conjoined Spire, Gaze of the Lich melee and ranged, Shepherd of Souls / Everlasting Sacrifice keystones, `VaalSouls.cs` (the Vaal part of W3 waits for it).
- **PR `#1955` (open, ready):** Delve resonators and fossils (`CurrencyEffects.Resonator`, `DelveCraftingModifiers`, special fossils), crafting bench sockets and towns, unique vendor recipe item level.
- **PR `#1949` (open):** Legion, Harvest, Delirium, Breach, Abyss, Strongboxes league parity (no shared files).
- **PR `#1874` (open):** Bestiary Blood Altar, imprints, beastcrafting.
- **PR `#1944` / `#1951` (open):** Orb of Chance.

---

## Work Packages

- [x] **W1: Bloodline Core Rules & Trialmaster Chaos Unlock**
  - Persist `UnlockedDescendancies` via `CharacterSaves.Save.ModuleData` (`descendancy.unlocked`) and load into `Character.UnlockedDescendancies`
  - Record party-presence eligibility at encounter completion (`Bloodline.Eligible.<row>`) so only players present when the encounter completed can use its altar
  - Enforce strict `OfferedDescendancyRow` validation across all selectors instead of only `AzmeriLeagueBoss`
  - Allow free Bloodline switch refunds (`DescendancyCatalog.IsBloodline`) while keeping Wildwood (`1..3`) requiring manual refund first
  - Parse `SendOpenDescendancySelectScreen('Name')` from `NPCTalk.Script` and wire Trialmaster `NPCTalk` row 2634 (`Chaos Bloodline`) on Trialmaster defeat in `UltimatumModule`
  - Wire party-presence eligibility into all 6 existing Bloodline altars (`Abyss`, `Oshabi`, `KingInMists`, `BreachBosses`, `DeepwaterVelka`, `Delirium`)
  - Note: Aul, Lycia, Olroth, Catarina, and Farrul have no standalone boss encounters/arenas in LocalExile yet; `UnlockedDescendancies` and `TryOpenBloodlineAltar` are ready for those encounters

- [x] **W2: Bloodline Notables Batch 1 (Nameless, Oshabi, Aul, Lycia)**
  - **Nameless:** `added_chaos_damage_%_life_cost_if_payable` (Unlight Silhouette), `disable_amulet_slot`, `disable_utility_flasks`, `disable_belt_slot`
  - **Oshabi:** `alternate_ascendancy_rapid_fire_support_use_damage_+%_final_per_reoccurance` (The Primal Owl), `elusive_has_50%_chance_to_be_removed_and_reapplied_at_%_elusive_effect` (The Vivid Cat)
  - **Aul:** `grace_aura_effect_+%_while_at_minimum_frenzy_charges`, `determination_aura_effect_+%_while_at_minimum_endurance_charges`, `discipline_aura_effect_+%_while_at_minimum_power_charges`
  - **Lycia:** `Farewell to Flesh` (`alternate_ascendancy_herald_buff_effect_+%_final_per_1%_mana_reserved`, `alternate_ascendancy_herald_minion_and_herald_damage_+%_final_per_1%_life_reserved`), `Bitter Heresy` (`profane_ground_you_create_inflicts_malediction_on_enemies`, `your_profane_ground_also_affects_allies_granting_chaotic_might`)

- [ ] **W3: Bloodline Notables Batch 2 (Chaos, Delirious, Breachlord)**
  - **Chaos:** `Corruption's Embrace` (keystones at 4/6/8 corrupted items, Sacrifice of Blood), `Priest of Yaomac`, `Priest of Kopec`, `Priest of Kamasa`, `vaal_souls_gained_per_minute` (Vaal part after `#1918`)
  - **Delirious:** `inflict_mania_on_nearby_enemies_every_second_while_affected_by_glorious_madness`
  - **Breachlord:** `Cryogenesis` (`all_added_damage_treated_as_added_lightning/cold_damage_if_*`); Esh/Tul are `#1918`

- [ ] **W4: Bloodline Notables Batch 3 (Catarina, Farrul, Abyssal)**
  - **Catarina:** `Prolonged Servitude`, `Death Offering`, `Umbral Army`
  - **Farrul:** `maximum_number_of_raised_spectres_is_x`
  - **Abyssal:** `Gaze of the Lich` caster and minion options, ranged option's cannot-crit; melee/ranged and `Conjoined Spire` are `#1918`
  - Deferred to roadmap (live capture): Velka barnacles, Brine Rot aura, crab arm graft; Farrul beast spectre presences and modifiers

- [ ] **W4b: Remaining Bloodline Stats**
  - Aul `Precursor's Release` and King's choice auras, Lycia `Sinner Saint` conversion, Oshabi mark curse / Elusive, Farrul primal roar, Saresh `Bound Flesh` and `Afarud`

- [x] **W5: Fossils & Resonators** — dropped: covered by `#1955`; full-resonator lock, metamod refusal and resonator sources go to the roadmap

- [ ] **W6: Veiled Leftovers** (unveil and Veiled Chaos/Exalted are on `main`)
  - Unveil on corrupted and mirrored items; Syndicate member mod weights

- [ ] **W7: Orb of Intention & Reflecting Mist** (memory-influenced maps deferred to roadmap)

- [ ] **W8: Enchantments & Special Item States**
  - Hinekora's Lock clear on anoint, `Synthesised` clear, talisman exclusions; Tempering and Tailoring Orbs; Refracting Fog (imprints are `#1874`)

- [ ] **W9: Eldritch & Basic Currency**
  - Eldritch dominance, Orb of Conflict odds, leftmost-tab stash payment, Orb of Binding `<=4` sockets, essence multimod blocking (bench is `#1955`/`#1918`)

- [ ] **W10: Recombinator & Vendor Recipes**
  - Recombinator: fractured, intangibility, affix from each input; vendor recipe fixes outside `#1955` (hideout placement deferred)

---

## Handoff / Resume Notes

- **Current status:** **W1 and W2** complete; `origin/main` `0efe63071` merged, W5 dropped (`#1955`). Order: W0 cleanup, W4, W4b, W3 without Vaal, W8, W9, W10, W6, W7, Vaal part of W3 after `#1918`. Tests are not committed (AGENTS.md).
- **Branch location:** `ShadowGhost31/LocalExile` (`fork`), branch `feat/bloodlines-and-crafting-3-29`.
