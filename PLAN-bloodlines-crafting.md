# Master Plan: Bloodline Ascendancy Classes & Crafting / Special Item States (3.29)

- **Branch:** `feat/bloodlines-and-crafting-3-29`
- **Base commit (`origin/main`):** `d63695dbc`
- **Scope:** PoE 3.29 parity for Bloodline Ascendancy Classes (`1/15` to `15/15`) and Crafting & Special Item States, keeping overlap out of currently open PRs.

> **Draft PR note:** This planning file stays in the draft branch for cross-machine handoff and is removed before marking the PR ready for review.

---

## Conflict Avoidance (Excluded — Covered by Merged / Open PRs)

Items already merged or actively tracked in other PRs are excluded from this branch:
- **PR `#1843` (merged into `main`):** Influenced Exalted Orbs right-click, Awakener's Orb, Eldritch refusal on influenced items, Harvest quality replacement stats, Fractured drops (monster/area/Expedition/Exile/Deepwater/Genesis), Vaal 3.29 outcomes and Act 2 Corruption Altar, Foulborn currencies and uniques, gold ascendancy refunds.
- **PR `#1921` (open):** Maps, Atlas, Kirac, anomalies, Vaal Temple.
- **PR `#1949` (open):** Legion, Harvest, Delirium, Breach, Abyss, Strongboxes league parity.
- **PR `#1874` (open):** Bestiary Blood Altar, Bestiary book, beast itemising and beastcrafting recipes.
- **PR `#1944` (open):** Orb of Chance upgrading normal items into eligible uniques.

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

- [ ] **W2: Bloodline Notables Batch 1 (Nameless, Oshabi, Aul, Lycia)**
  - **Nameless:** `added_chaos_damage_%_life_cost_if_payable` (Unlight Silhouette), `disable_amulet_slot`, `disable_utility_flasks`, `disable_belt_slot`
  - **Oshabi:** `alternate_ascendancy_rapid_fire_support_use_damage_+%_final_per_reoccurance` (The Primal Owl), `elusive_has_50%_chance_to_be_removed_and_reapplied_at_%_elusive_effect` (The Vivid Cat)
  - **Aul:** `grace_aura_effect_+%_while_at_minimum_frenzy_charges`, `determination_aura_effect_+%_while_at_minimum_endurance_charges`, `discipline_aura_effect_+%_while_at_minimum_power_charges`
  - **Lycia:** `Farewell to Flesh` (`alternate_ascendancy_herald_buff_effect_+%_final_per_1%_mana_reserved`, `alternate_ascendancy_herald_minion_and_herald_damage_+%_final_per_1%_life_reserved`), `Bitter Heresy` (`profane_ground_you_create_inflicts_malediction_on_enemies`, `your_profane_ground_also_affects_allies_granting_chaotic_might`)

- [ ] **W3: Bloodline Notables Batch 2 (Chaos, Delirious, Breachlord)**
  - **Chaos:** `Corruption's Embrace` (4/6/8 corrupted items granting Shepherd of Souls / Everlasting Sacrifice / Sacrifice of Blood), `Priest of Yaomac` (`alternate_ascendancy_vaal_skill_soul_requirement_+%_final`), `Priest of Kopec` (`vaal_skill_store_uses_+`, `alternate_ascendancy_vaal_skills_damage_+%_final_per_soul_required`), `Priest of Kamasa` (`vaal_skills_aura_effect_+%`), minor `vaal_souls_gained_per_minute`
  - **Delirious:** `inflict_mania_on_nearby_enemies_every_second_while_affected_by_glorious_madness`, `socketed_non_cluster_jewels_have_no_effect`
  - **Breachlord:** `Cryogenesis` (`all_added_damage_treated_as_added_lightning/cold_damage_if_*`), `Esh of the Storm` and `Tul of the Blizzard` (Synaptic/Cryonic ring ignore resist and 4+ Foulborn gem levels)

- [ ] **W4: Bloodline Notables Batch 3 (Catarina, Farrul, Abyssal 3.29.1, Velka 3.29)**
  - **Catarina:** `Prolonged Servitude` (minions survive 6s at 1 life and +20% more damage on low life), `Death Offering` (`offerings_kill_affected_damagable_targets_when_offering_duration_expires`), `Umbral Army` (`global_defences_+%_per_raised_spectre`, `movement_speed_+%_per_summoned_phantasm`)
  - **Farrul:** `maximum_number_of_raised_spectres_is_x`, `Farric`/`Fertile`/`Wild Will` beast spectre mods and presences
  - **Abyssal (3.29.1):** all 4 `Gaze of the Lich` options (3 abyss jewels thresholds and effects), `Conjoined Spire` (`damage_taken_+%_final_if_you_have_an_active_totem_from_abyss_bloodline`)
  - **Velka (3.29):** `Salt and Scale` (barnacles aura), `Brine Rot` aura, `grants_a_crab_arm` graft visual

- [ ] **W5: Fossils & Resonators (`0/8` parity)**
  - Lock fossils once resonator is full
  - Chaotic and Alchemical resonator reforging on items
  - Metamod refusal on resonators
  - `DelveCraftingModifiers` tag weight multipliers and blocking (`0` beats `more`)
  - Delve-only fossil mods plus special fossils (Hollow, Gilded, 3.29 Fractured Fossil, Tangled) and Ruthless alchemical resonators

- [ ] **W6: Veiled Modifiers & Veiled Orbs (`0/7` parity)**
  - Unveil 1-of-3 flow (including corrupted and mirrored items)
  - Non-crafted `"Chosen"` / `"of the Order"` modifier pool
  - Veiled Chaos Orb and Veiled Exalted Orb
  - Syndicate member-exclusive veiled mod pool and Betrayal/Ritual drops

- [ ] **W7: Memory Strands, Orb of Intention & Reflecting Mist**
  - Memory-influenced map drops with 1–100 Memory Strands
  - Tier culling formula `floor(100/(2.5*strands+147.5)*(tiers-1))+1` and strand consumption on currency/ID
  - Orb of Intention enchantment on memory-influenced maps (stacks up to 3x)
  - Reflecting Mist splitting rare ring/amulet into two mirrored halves

- [ ] **W8: Enchantments & Special Item States**
  - Tempering Orb and Tailoring Orb (3.29 no white-socket / all-one-colour enchants, fixed-socket check)
  - Refracting Fog (cluster jewel enchant reroll keeping mods)
  - Talisman exclusions on bench Remove Enchantments and Blight Anointing
  - Clear `Synthesised` mark when synthesis implicits are removed; Hinekora's Lock clear on anoint; Imprint item/restore/restriction engine

- [ ] **W9: Eldritch Currency, Crafting Bench & Basic Currency Parity**
  - Eldritch Chaos/Exalted/Annulment Exarch/Eater dominance; Orb of Conflict ~11%/tier odds
  - Crafting Bench in Act 2+ towns and Menagerie; leftmost-tab stash payment; Scouring replacement cost; multimod blocking essences/fossils
  - Orb of Binding `<=4` sockets; remove remaining Cartographer's Chisel and Horizon/Harbinger/Engineer drop leaks

- [ ] **W10: Recombinator & Vendor Recipes Parity**
  - Recombinator hideout placement, require affix from each input, copy fractured status and clear intangibility
  - Vendor recipes: lowest ilvl/rarity, new-base keep sockets/links/quality/influence and reject fractured/corrupted, 6L > RGB > 6S priority, jewellery catalyst 40%, dual-shield full rare set, Exalted Orb influenced set, normal 5-cluster recipe, Kingmaker corrupted check

---

## Handoff / Resume Notes

- **Current status:** **W1** complete (Bloodline core rules, party-presence eligibility, free Bloodline switch refund, Trialmaster Chaos Bloodline unlock via `NPCTalk` 2634). Next package is **W2** (Bloodline Notables Batch 1: Nameless, Oshabi, Aul, Lycia).
- **Branch location:** `ShadowGhost31/LocalExile` (`fork`), branch `feat/bloodlines-and-crafting-3-29`.
