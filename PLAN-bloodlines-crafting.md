# Master Plan: Bloodline Ascendancy Classes & Crafting / Special Item States (3.29)

- **Branch:** `feat/bloodlines-and-crafting-3-29`
- **Base commit (`origin/main`):** `2f300e3a6`
- **Target:** Complete PoE 3.29 parity for Bloodline Ascendancy Classes (`1/15` -> `15/15`) and Crafting & Special Item States, avoiding overlap with currently open PRs.

> **IMPORTANT BEFORE OPENING PR:**
> 1. **Drop `PLAN-bloodlines-crafting.md` mechanically** (or `git rm PLAN-bloodlines-crafting.md`) before marking the PR ready!
> 2. **Do not open this PR until a slot opens** under the 3-open-PR limit (currently open: `#1843`, `#1921`, `#1949`).
> 3. Before opening PR: merge latest `origin/main`, run full build + `Data`/`Core`/`Gateway` test suites + real-client verification via `scripts/dev/live.ps1`, and update `Agents/status/` + `Agents/docs/` in the PR.

---

## Conflict Avoidance (Excluded — Covered by Open PRs)

Do **not** duplicate or collide with work in these open PRs:
- **PR `#1843`:** Influenced Exalted Orbs right-click, Awakener's Orb, Eldritch refusal on influenced items, Harvest quality replacement stats, Fractured drops (monster/area/Expedition/Exile/Deepwater/Genesis), Vaal 3.29 outcomes & Act 2 Corruption Altar, Foulborn currencies & uniques.
- **PR `#1921`:** Maps / Atlas / Kirac / Anomalies / Vaal Temple.
- **PR `#1949`:** Legion, Harvest, Delirium, Breach, Abyss, Strongboxes league parity.
- **PR `#1874`:** Bestiary Blood Altar, Bestiary book, beast itemising & beastcrafting recipes.
- **PR `#1944`:** Orb of Chance upgrading normal items into eligible uniques.

---

## Work Packages

- [ ] **W1: Bloodline Core Rules & Trialmaster Chaos Unlock**
  - Persist `UnlockedDescendancies` on `CharacterSave` / `Character`
  - Record party-presence eligibility at encounter completion (`Bloodline.Eligible.<row>`) so only players present when the encounter completed can use its altar
  - Enforce strict `OfferedDescendancyRow` validation for all altars (not just `AzmeriLeagueBoss`)
  - Free Bloodline switch refund (`DescendancyCatalog.IsBloodline`) while keeping Wildwood (`1..3`) requiring manual refund first
  - Parse `SendOpenDescendancySelectScreen('Name')` from `NPCTalk.Script` and wire Trialmaster `NPCTalk` row 2634 (`Chaos Bloodline`) on Trialmaster defeat in `UltimatumModule`
  - Wire party-presence eligibility into all 6 existing Bloodline altars (`Abyss`, `Oshabi`, `KingInMists`, `BreachBosses`, `DeepwaterVelka`, `Delirium`)
  - Note: Aul, Lycia, Olroth, Catarina, and Farrul have no standalone boss encounters/arenas in LocalExile yet (keep `UnlockedDescendancies` / `TryOpenBloodlineAltar` ready for when those encounters land)

- [ ] **W2: Bloodline Notables Batch 1 (Nameless, Oshabi, Aul, Lycia)**
  - **Nameless:** `added_chaos_damage_%_life_cost_if_payable` (Unlight Silhouette), `disable_amulet_slot`, `disable_utility_flasks`, `disable_belt_slot`
  - **Oshabi:** `alternate_ascendancy_rapid_fire_support_use_damage_+%_final_per_reoccurance` (The Primal Owl), `elusive_has_50%_chance_to_be_removed_and_reapplied_at_%_elusive_effect` (The Vivid Cat)
  - **Aul:** `grace_aura_effect_+%_while_at_minimum_frenzy_charges`, `determination_aura_effect_+%_while_at_minimum_endurance_charges`, `discipline_aura_effect_+%_while_at_minimum_power_charges`
  - **Lycia:** `Farewell to Flesh` (`alternate_ascendancy_herald_buff_effect_+%_final_per_1%_mana_reserved`, `alternate_ascendancy_herald_minion_and_herald_damage_+%_final_per_1%_life_reserved`), `Bitter Heresy` (`profane_ground_you_create_inflicts_malediction_on_enemies`, `your_profane_ground_also_affects_allies_granting_chaotic_might`)

- [ ] **W3: Bloodline Notables Batch 2 (Chaos, Delirious, Breachlord)**
  - **Chaos:** `Corruption's Embrace` (4/6/8 corrupted items -> Shepherd of Souls / Everlasting Sacrifice / Sacrifice of Blood), `Priest of Yaomac` (`alternate_ascendancy_vaal_skill_soul_requirement_+%_final`), `Priest of Kopec` (`vaal_skill_store_uses_+`, `alternate_ascendancy_vaal_skills_damage_+%_final_per_soul_required`), `Priest of Kamasa` (`vaal_skills_aura_effect_+%`), minor `vaal_souls_gained_per_minute`
  - **Delirious:** `inflict_mania_on_nearby_enemies_every_second_while_affected_by_glorious_madness`, `socketed_non_cluster_jewels_have_no_effect`
  - **Breachlord:** `Cryogenesis` (`all_added_damage_treated_as_added_lightning/cold_damage_if_*`), `Esh of the Storm` & `Tul of the Blizzard` (Synaptic/Cryonic ring ignore resist & 4+ Foulborn gem levels)

- [ ] **W4: Bloodline Notables Batch 3 (Catarina, Farrul, Abyssal 3.29.1, Velka 3.29)**
  - **Catarina:** `Prolonged Servitude` (minions survive 6s at 1 life & +20% more damage on low life), `Death Offering` (`offerings_kill_affected_damagable_targets_when_offering_duration_expires`), `Umbral Army` (`global_defences_+%_per_raised_spectre`, `movement_speed_+%_per_summoned_phantasm`)
  - **Farrul:** `maximum_number_of_raised_spectres_is_x`, `Farric`/`Fertile`/`Wild Will` beast spectre mods & presences
  - **Abyssal (3.29.1):** all 4 `Gaze of the Lich` options (3 abyss jewels thresholds + effects), `Conjoined Spire` (`damage_taken_+%_final_if_you_have_an_active_totem_from_abyss_bloodline`)
  - **Velka (3.29):** `Salt and Scale` (barnacles aura), `Brine Rot` aura, `grants_a_crab_arm` graft visual

- [ ] **W5: Fossils & Resonators (`0/8` parity)**
  - Lock fossils once resonator is full
  - Chaotic & Alchemical resonator reforging on items
  - Metamod refusal on resonators
  - `DelveCraftingModifiers` tag weight multipliers & blocking (`0` beats `more`)
  - Delve-only fossil mods + special fossils (Hollow, Gilded, 3.29 Fractured Fossil, Tangled) + Ruthless alchemical resonators

- [ ] **W6: Veiled Modifiers & Veiled Orbs (`0/7` parity)**
  - Unveil 1-of-3 flow (including corrupted & mirrored items)
  - Non-crafted `"Chosen"` / `"of the Order"` modifier pool
  - Veiled Chaos Orb & Veiled Exalted Orb
  - Syndicate member-exclusive veiled mod pool & Betrayal/Ritual drops

- [ ] **W7: Memory Strands, Orb of Intention & Reflecting Mist**
  - Memory-influenced map drops with 1–100 Memory Strands
  - Tier culling formula `floor(100/(2.5*strands+147.5)*(tiers-1))+1` & strand consumption on currency/ID
  - Orb of Intention enchantment on memory-influenced maps (stacks up to 3x)
  - Reflecting Mist splitting rare ring/amulet into two mirrored halves

- [ ] **W8: Enchantments & Special Item States**
  - Tempering Orb & Tailoring Orb (3.29 no white-socket / all-one-colour enchants, fixed-socket check)
  - Refracting Fog (cluster jewel enchant reroll keeping mods)
  - Talisman exclusions on bench Remove Enchantments & Blight Anointing
  - Clear `Synthesised` mark when synthesis implicits are removed; Hinekora's Lock clear on anoint; Imprint item/restore/restriction engine

- [ ] **W9: Eldritch Currency, Crafting Bench & Basic Currency Parity**
  - Eldritch Chaos/Exalted/Annulment Exarch/Eater dominance; Orb of Conflict ~11%/tier odds
  - Crafting Bench in Act 2+ towns & Menagerie; leftmost-tab stash payment; Scouring replacement cost; multimod blocking essences/fossils
  - Orb of Binding `<=4` sockets; remove remaining Cartographer's Chisel & Horizon/Harbinger/Engineer drop leaks

- [ ] **W10: Recombinator & Vendor Recipes Parity**
  - Recombinator hideout placement, require affix from each input, copy fractured status & clear intangibility
  - Vendor recipes: lowest ilvl/rarity, new-base keep sockets/links/quality/influence & reject fractured/corrupted, 6L > RGB > 6S priority, jewellery catalyst 40%, dual-shield full rare set, Exalted Orb influenced set, normal 5-cluster recipe, Kingmaker corrupted check

---

## Handoff / Resume Notes

- **Current status:** Starting **W1** (created branch `feat/bloodlines-and-crafting-3-29` off `origin/main` `2f300e3a6`, baseline `GameServer.slnx` builds cleanly).
- **To resume at home:**
  ```powershell
  git fetch fork
  git switch feat/bloodlines-and-crafting-3-29
  ```
