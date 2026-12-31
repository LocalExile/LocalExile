# Drop data schema

2026-11-08, for the drop research in
[currency-drops.md](../game/currency-drops.md), [boss-drops.md](../game/boss-drops.md)
and [drop-research-roadmap.md](../game/drop-research-roadmap.md). The tables are
world.db content ([databases](databases.md), [editable game data](editable-game-data.md));
this page is the drop-specific slice.

## Why a table, not more code

`ItemDrops.Currency`, the boss unique pools and the card area lists are
server-side policy, not client data. They change between patches, and the exact
chances are often only community estimates. A typed table lets the data be
reviewed and changed without a rebuild, while the roll paths keep reading
one immutable in-memory snapshot. No drop roll queries SQLite.

## Tables

The base schema is `sql/base/world/` (`drop_currency_weights`, `drop_currency_sources`, `drop_bosses`,
`drop_boss_items`, `drop_card_areas`, `drop_card_sources`, `drop_item_weights`), extended by world updates in
`sql/updates/world/` (`drop_boss_pools`, `drop_reward_pools`, `unique_drop_levels`); each row keeps its
`source`, `confidence` (`verified`, `estimated`, `unknown`) and notes beside the value.

Every loot data row has `source` and `confidence` (`unique_weights`, `unique_weight_overrides`, `valdo_box_outcomes` and
`drop_bosses` got both, `drop_card_areas`, `drop_reward_pools` and `unique_drop_levels` got `confidence`, in
`*_loot_row_metadata.sql`). `verified` needs a source anyone can check; weights derived from the client's
disenchant values or calibrated by tier are `estimated`; a row with no recorded origin is `unknown`.

`drop_reward_pools.entry_kind` (`*_u_reward_pool_entry_kind.sql`) says how a pool's `entry_id` resolves:
`item` (an item id, the default), `unique` (a unique name) or `opaque`
(the reader's own key, such as a category or tier label; the start-up audit skips it).

Retired content stays as `enabled = 0` (`drop_boss_items`, `drop_card_areas`, `drop_card_sources`, `drop_boss_pools`,
`drop_reward_pools`, the currency and item-weight tables; the loaders skip those rows) and is not deleted, so the row and
its source remain. DELETE is only for duplicates and broken rows.

The penalty constants are ordinary `system_settings` rows, not a table:

```
drop_penalty_level_offset = 2        -- no penalty up to area level + 2
drop_penalty_per_level_pct = 2.5     -- 2.5% per level past it
drop_penalty_character_level_cap = 68
```

## Content

The initial rows live in `sql/updates/world/*_drop_tables.sql`, extended by the loot parity updates in
`sql/updates/world/`: `*_drop_pool_placement_fixes.sql` (drop-restricted uniques, card
sources, Ziggurat Catarina's Nook's Crown boss-pool row, retired Delirium Orbs and a loot constant),
`*_drop_pools_329_audit.sql` (switches off what 3.29 cannot give), and `*_volatile_vaal_orb_sources.sql`,
`*_heist_marker_map_drops.sql` and `*_unique_drop_source_audit.sql`. Their stock/opt-in custom-policy split
(owner-directed
legacy drops live in the opt-in LocalExile-Mods `legacydrops` mod, not world.db) are documented in the
[loot parity checklist](../game/loot-parity-checklist.md#pending-world-sql-scope-and-checks);
nothing is read from the docs.
The counts below are the rows of a world.db built from `sql/` (base, then the update files, then the pending files):

| Table | Rows |
|---|---|
| `drop_currency_weights` | 36 rows (33 enabled core orbs recalibrated to PoE 3.28/3.29 ratios; Engineer's Orb, Harbinger's Orb and Cartographer's Chisel disabled; Ruthless scaling via `ruthless_currency_weights` reward pool), each with its `BaseItemTypes.DropLevel` |
| `drop_currency_sources` | 437 rows (360 enabled; retired Atlas Scouting Reports, Essence of Desolation, the whole Harbinger source, Breach Splinters and Blessings, Maven's Invitations, Alchemical Resonators, Tainted Blessing, Scrying Orb's GlobalRare row, three Zorath's Eye league rows and Volatile Vaal Orb's ordinary Beyond row disabled; `AbyssPinnacleKeyHypnotic` stays enabled until Kurgal spawns) (the drop engine rolls only the `core`/`GlobalRare` rows today; the rest are an estimated catalogue: their drop source and level come from poewiki 3.29, their weights are server estimates) covering 4 `core`/`GlobalRare` per-kill rare drops (`Valdo's Puzzle Box`, `Voidborn Reliquary Key`, `Reflecting Mist`, `Forbidden Tome`) plus boss, league, atlas, vendor, and future currency/fragment families (Blight Oils, Incursion Vials, Maven Chisels, Uber Reliquary Keys, Betrayal Allflames, Expedition Artifacts, Ritual, Delirium, Harvest, Settlers/Runegrafts, Originator Memory Orbs, Mirage/Faridun, Abyss Pinnacle Keys, Invitations) |
| `drop_bosses` | `WorldAreas.Bosses_MonsterVarietiesKeys` (630 distinct boss ids), plus the three Tier 4 Sacred Grove bosses, which drop the Sacred Blossom, and Oshabi (635 rows, plus 24 league variants that had drop rows: 659); each row has a `pool_policy` (`per_boss`, `pinnacle`, `campaign`, `unique_map`, `global`; see [boss-drops](../game/boss-drops.md) section 1); the category comes from the area's `IsUniqueMapArea`/`IsMapArea`/`IsLabyrinthArea`/`IsLabyrinthBossArea` flags, else `campaign` (act > 0) or `other` |
| `drop_boss_items` | 337 rows (287 enabled; no-chance uniques that never roll beside a boss's pool, and Lycia's rows, which the Sanctum module owns, disabled) across 59 bosses: pinnacle/endgame boss unique pools (PoEDB/PoEwiki), Shaper/Elder/Conqueror/Memory/T17 fragments, boss-only currency, King in the Mists exact chances, Tier 4 Sacred Grove bosses (the exclusive uniques Bear's Girdle / Plume of Pursuit / The Felbog Fang rolled once through `EncounterJewels`, and the Sacred Blossom row rolled once by `HarvestLifeforce`), Oshabi (her weighted guaranteed unique and other rows roll through `OshabiEncounter.Drops`; `KillRewards` skips `EncounterJewels` for her to avoid a double roll), and Breach bosses |
| `drop_boss_pools` | 685 rows (584 enabled) across 103 endgame, pinnacle, league, and future bosses (Atziri/Uber, Shaper/Uber, Elder/Uber Elder, Sirus/Uber, Maven/Uber, Exarch/Uber, Eater/Uber, Black Star, Infinite Hunger, Conquerors, Shaper/Elder Guardians, T17 Nightmare bosses, Breachlords, Delve Aul/Kurgal/Ahuatotli, Bestiary Farrul/Craiceann/Fenumus/Saqawal, Synthesis Venarius & Synthetes, Vaal Omnitect, Kosis/Omniphobia, Expedition Vorana/Medved/Uhtred/Olroth, Abyssal Liches (Ulaman and Amanamu always drop a Stygian Vise; Zorath's Eye 20% / 20% / 50%), Zorath, Incarnation of Neglect + Uber, Harvest Oshabi (T4 bosses use `drop_boss_items` only; their legacy Blossom pool rows are deleted), King in the Mists, Catarina (+ Nightmare of Catarina), Lycia, Trialmaster, Heist contract bosses, Izaro) split into `guaranteed_unique`, `uber_unique`, `guaranteed_fragment`, `uber_fragment`, `independent`, `guaranteed_currency`, and `uber_independent` groups. The Incarnations of Fear and Dread (+ Uber) have no pool: their `drop_boss_items` rows drop through `AtlasBosses.Drops` (uniques) and `BossDrops` (the rest) |
| `drop_reward_pools` | 572 rows (432 enabled; the retired Blight Abyss, Breach, Harbinger and Legion chest categories, the Legion Abyss, Breach, fossil and Harbinger icons, 47 Ancestor and Forbidden Tattoos and the whole `abyss_pinnacle_keys`, `atlas_memories_and_idols`, `breach_hive_legacy_breachstones`, `legion_incubators` and `maven_and_eldritch_invitations` pools disabled) across 34 pools: `ruthless_currency_weights` (29), `legion_reward_icons` (16, four retired), `legion_incubators` (33), `ritual_unique_tier_price` (6), `ritual_omens` (16), `ritual_bases` (27), `ritual_favour_currency` (19), `blight_oils` (17), `blight_chest_categories` (18), `blight_chest_categories_hardmode` (8), `blight_chest_types` (52), `delve_resonators` (8), `beyond_tainted_currency` (10), `incursion_vials` (9), `betrayal_allflames` (8), `maven_chisels` (5), `uber_reliquary_keys` (10), `karui_tattoos` (100), `delirium_cluster_jewels` (3), `heist_contracts` (9), `heist_blueprints` (9), `heist_rogue_gear` (57), `sanctum_relics` (10), `expedition_artifacts` (17), `atlas_memories_and_idols` (10), `mirage_astrolabes` (11), `abyss_pinnacle_keys` (4), `maven_and_eldritch_invitations` (7), `mercenary_rucksack` (21), `settlers_admiral_uniques` (1), `settlers_bandit_lord_uniques` (2), `settlers_black_knight_uniques` (1), `settlers_shipping_special_uniques` (4, the port-quota rows Tawhoa's Felling, Kaom's Command, Ynda's Stand and Cadigan's Authority), and `breach_hive_legacy_breachstones` (15, retired and unread) |
| `retired_items` | 79 item ids the client still holds and nothing gives any more, each with its reason and version: old Quivers, Wands and Talismans, the first experimented bases, Vaal Breach, four Omens and others |
| `drop_card_areas` | 788 area/card pairs (campaign and Atlas maps, with `Maelström of Chaos` UTF-8 fixed) |
| `drop_card_sources` | 102 rows (89 enabled) covering area-restricted (`House of Mirrors` in `MapAtziri2` / `The Alluring Abyss`, The Hall of Grandmasters, Cortex, Crimson Temple/Township, `Justified Ambition` in Chambers of Impurity T13+), league-exclusive, and boss-only divination card source rows (including Monochrome, Nook's Crown, Perfection, The Strategist and Triskaidekaphobia) |
| `drop_item_weights` | 844 rows (738 enabled; retired cards, Breachstones, Breach Splinters and Blessings, Unrelenting Timeless Emblems, vendor-only and corruption-only Essences, 4 duplicate/retired Delirium Orbs, 8 Delirium Orbs retired in 3.29, and 15 scarabs no longer obtainable in 3.29 (poewiki; Harbinger, Hunted Traitors, ...) marked `enabled = 0`) across all 9 categories |
| `unique_drop_levels` | 1,379 per-unique minimum drop levels derived from `VillageUniqueDisenchantValues` (`Value = TierCoeff * 1.03^(eff_dl - 1)`), alongside 772 `encounter_only` rows (757 distinct names; `corrupted = 1` uniques excluded from global drops in `ItemDrops.BuildUniqueIndex` so Vaal Orb corrupted jewels remain craftable) and 0 Ruthless inversions across all `unique_weight_overrides` |

`chance` is `NULL` when GGG does not publish per-item probabilities. For
`item_kind = 'unique'` rows in `drop_boss_items`, `chance IS NULL` (with
`override_chance IS NULL`) is reserved specifically for bosses that **guarantee
one unique drop per kill from their boss-specific pool** on retail Path of Exile
(individual per-item shares unpublished): Atziri, The Shaper, The Elder, Uber
Elder, Sirus, Nucleus of the Maven (`MavenBrainBoss`), The Searing Exarch, The
Eater of Worlds, the Incarnations of Fear/Dread/Neglect (normal and Uber),
Olroth, and The Trialmaster (sources: PoEwiki boss drop pages for each
encounter and PoEDB boss unique tabs, e.g.
[The Shaper](https://www.poewiki.net/wiki/The_Shaper),
[The Elder](https://www.poewiki.net/wiki/The_Elder),
[Atziri](https://www.poewiki.net/wiki/Atziri,_Queen_of_the_Vaal),
[Sirus](https://www.poewiki.net/wiki/Sirus,_Awakener_of_Worlds),
[The Maven](https://www.poewiki.net/wiki/The_Maven),
[The Searing Exarch](https://www.poewiki.net/wiki/The_Searing_Exarch),
[The Eater of Worlds](https://www.poewiki.net/wiki/The_Eater_of_Worlds),
[Incarnation of Fear](https://www.poewiki.net/wiki/Incarnation_of_Fear),
[Incarnation of Dread](https://www.poewiki.net/wiki/Incarnation_of_Dread),
[Incarnation of Neglect](https://www.poewiki.net/wiki/Incarnation_of_Neglect),
[Olroth](https://www.poewiki.net/wiki/Olroth,_Origin_of_the_Fall), and
[The Trialmaster](https://www.poewiki.net/wiki/The_Trialmaster)). Any boss whose
unique drop is **not** guaranteed (such as ordinary map/campaign bosses or
independent bonus drops) must specify an explicit `chance` in `(0, 1]` rather
than `NULL`. The King in the Mists (40/35/20/5%), Oshabi (50/19/19/12%), and
Breach lords carry explicit community-sampled shares; Maven's Orb of Dominance
is an estimated 25%.
`confidence` is one of the three values above; a wiki sample is `estimated`
and the citation stays in `source`/`notes`. The poedata weights are community MLE
estimates, so they are `estimated`, and `source`/`patch`/`sampled_at` keep the
provenance. A change to the rows is a new world update file in `sql/updates/pending_world/`; merged files are
renamed into `sql/updates/world/`.

## Load rules

- Load the tables once into immutable dictionaries on
  `DropDataProvider.Snapshot`: `CurrencyWeights`, `CurrencySources`, `Bosses`,
  `BossItems`, `BossPools`, `RewardPools`, `UniqueDropLevels`, `CardAreas`,
  `CardSources`, `ItemWeights`. Swap the snapshot reference; a roll reads it,
  never SQLite.
- `ItemDrops.Build` takes the currency pool from `CurrencyWeights` when it is
  non-empty and enabled/positive, and otherwise from the compiled
  `ItemDrops.Currency` table. The client's `BaseItemTypes.DropLevel` still gates
  the roll; `ItemDrops.CurrencyDrop` exposes the same pool (with optional scroll
  exclusion and full-stack support) to league and encounter modules, while
  `drop_currency_weights.drop_level` mirrors the source for boss/league layers.
- `ItemDrops.Card` excludes disabled cards (`enabled = 0`) and boss-only cards
  (`source_kind = 'boss'`) from both map and unscoped rolls, and filters map and
  campaign pools by area, map tier and `DropLevel`. Campaign rows (`min_map_tier = 0`) are keyed by `WorldAreas.Id`;
  map rows and `area` card sources name a `WorldAreas.Id` or an area name and apply from their `min_map_tier`
  (tier 1 when absent) up.
  The base map rows of `drop_card_areas` carry PoEDB area names in `area_id`; the roll turns a map's
  `WorldAreas.Id` into its name when it looks them up.
  `ItemDrops.Scarab` and
  `ItemDrops.ScarabByFilter` pick by active MLE `ItemWeights` (115 of the 130
  3.29 scarabs, never retired tiers or retired scarabs), and `ItemDrops.RewardPoolDrop` rolls
  weighted league pools (`ritual_omens`, `beyond_tainted_currency`, `blight_oils`,
  `delve_resonators`) directly from `drop_reward_pools`.
  A map kill also rolls `drop_card_chance_pct` (0.5) and `drop_scarab_chance_pct`
  (0.2) per kill scaled by item quantity.
- Delirium mirror and Simulacrum reward pools read the drop snapshot: disabled or
  non-positive `drop_item_weights` rows are excluded; reward kinds roll weighted
  from the enabled categories `essence` and `delirium-orb` (`fossil` and `catalyst`
  only for rewards that an older save still holds);
  oils roll weighted from the enabled `blight_oils` pool (16 rows, honoring
  `min_level`); cluster jewels roll weighted from the enabled
  `delirium_cluster_jewels` pool; `DeliriumMirrorEncounter.OrbBases` rolls
  weighted from the enabled `delirium-orb` category intersected with
  `DeliriumOrbs.Obtainable`. The module catalog is only the uniform fallback when
  a table, category or pool is absent; the `OrbBases` and `ClusterBases` caches
  are keyed by `DropDataProvider.Snapshot` reference.
- Pools built from client ids instead of rows skip `ItemDrops.IsRetired`, the ids in `retired_items`;
  `ItemDrops.Droppable` includes it, and the divination card generator reads the same table. It does not filter the
  drop tables: their own rows decide. `TalismanBases.Obtainable` and `EssenceBases.Droppable` are the shared rules
  for those two families.
  Modules build some of these pools once from the item catalog, so a hand edit of `retired_items` needs a Gateway
  restart; `/reload` alone does not rebuild them.
- `DeepwaterLoot.Drops` rolls Dread Captain's Cutlass from Captainsbane and
  The Draugur's Lantern from Filthscrabble at `deepwater.miniboss.unique_chance` (fallback 0.10).
- Unique drops pick from pre-indexed category pools (`EquipmentPool`,
  `RecoveryFlaskPool`, `UtilityFlaskPool`, `TincturePool`, `JewelPool`,
  `MapPool`, `AllDroppable`) weighted directly by calibrated tier weights and
  gated by `unique_drop_levels` and `encounter_only = 0`, removing base-level
  decay distortion while preserving exact-base selection for custom overlay
  bases.
- `KillRewards` calls `ItemDrops.EncounterJewels` and `ItemDrops.BossDrops` on
  unique boss kills (skipping `EncounterJewels` for Oshabi, whose
  `OshabiEncounter.Drops` rolls her weighted uniques, and skipping `BossDrops`
  for bosses owned by dedicated module drop handlers: `KingInMists`, `Sirus`
  when active, and `LeagueHarvest` / Oshabi). `ItemDrops.BossDrops` evaluates explicit normal/uber `drop_boss_pools`
  groups when present (`areaLevel >= 85` or `MapAtziri2`), and falls back to
  `drop_boss_items` (guaranteed-1-unique pool for `chance IS NULL` rows plus
  independent/mutually-exclusive fragment rolls) for all remaining bosses.
- `LootModifiers` separates Player IIQ/IIR (including Item Quantity/Rarity
  Support folded before diminishing returns, monster kills only; the curves are
  fits of a 2,500-kill study, forum thread 1210745: quantity (1 + 4.5q)^0.25,
  rarity (1 + 3r)^(1/3)), Area IIQ/IIR
  (linear, monsters/maps/chests/strongboxes; respects `Stats.IsScalable = 0`
  and `BaseItemTypes.IgnoreQuantBonus`), Party (per extra living player in the
  same instance, within 220 cells of the kill: +23% for armour, jewellery and
  gems, +53% in Ruthless, from `GameConstants`, only for the items the client's
  party tooltip lists (`PartyModifierInfoHoverLootNoArgs`: armour, jewellery,
  currency, gold, gems, uniques; weapons, flasks, jewels, cards, scarabs and the
  rest drop at the solo rate); +100% currency and gold, 3.26.0 patch notes, never
  for `IgnoreQuantBonus` items (Orb of Horizons);
  +50% uniques per extra player in total, from the poewiki Partying table's quantity × rarity equivalents;
  a mercenary is not a party member, 3.29.0 patch notes; never maps,
  Cartographer's/Diviner's strongboxes or fixed league chests), Monster IIQ/IIR
  (a rare monster's extra affixes beyond two: `MonsterModSet.AffixCount`), and
  the over-level drop penalty (currency and divination cards only). A monster's
  own quantity (×7 magic, ×15 rare, ×29.5 unique) sets how many items it rolls;
  of those, items without rarity (currency, gems, cards, scarabs) drop at 50%
  from magic and 20% from rare and unique monsters (pre-3.30 rule,
  `ItemDrops.NoRarityDropShare`). Map drops additionally apply monster-rarity
  tier caps (+0/+1/+2) and, in Ruthless, twice the map modifiers' quantity as
  increased map chance (Announcing Ruthless); completed Atlas bonus objectives
  give +1% map item quantity per 4 (`AtlasProgress.ApplyCompletionQuantity`).
- A bad row fails the load with one message naming the table, key and value
  (`DropDataValidation`): non-finite or negative weights, a chance outside 0..1,
  a `confidence` outside the three values, a drop level outside 1..100 (0 = any
  level is allowed in `drop_card_sources`) and duplicate keys. At startup the
  server stops; on `/reload` the previous snapshot stays.
- An id the catalogues do not know is not an error: `ItemDrops` skips the row and
  logs `[drops] <table>: <n> row(s) skipped (unknown or unsupported id): ...`
  once per data revision, and a card or scarab roll no published weight covers
  (or a currency table with no usable row) logs once per level band before it
  rolls the substitute pool.
- A boss-only or league-only currency stays in `drop_currency_sources` and is not
  added to `drop_currency_weights` without a `core` source.


## loot_constants

`loot_constants` has 339 keys in world.db.

Loot numbers that were literals in module code, one row each with its `source` and `confidence`
(`verified`, `estimated`, `unknown`). Keys are `<area>.<thing>`, lowercase and dotted (for example
`boss_first_kill.act.rares`). Rows load and validate with the drop tables (finite value, known confidence, non-empty
source). Read them with `LootConstants.Get(key, fallback)`, or a `LootConstant` handle on a hot path (it re-reads only
when the drop data revision changes). A missing key returns the fallback and logs
`[drops] loot_constants: missing key <key>, using <fallback>` once per data revision.

## Future mapping work

- `drop_boss_items.item_id` uses a unique's name for uniques and a
  BaseItemTypes Id for currency/gems/cards; the loader must resolve both.
- Two of the 111 poedata scarab weights name scarabs the 3.29 client no longer
  has (Abyss Scarab of Edifice, Abyss Scarab of Profound Depth); they are skipped,
  leaving 109 poedata scarabs plus 21 remaining 3.29 scarabs calibrated onto
  the same normalized scale. Fifteen of those 21 are disabled as not in the 3.29
  pool (`scarab_drop_pool.sql`): the eight poewiki "Version 3.25.0" lists as no
  longer obtainable, the four Harbinger scarabs (poewiki: "can no longer drop" in
  3.28.0), Scarab of Hunted Traitors, and Scarab of the Commander and Scarab of
  Evolution (no fragment-tab slot, no poewiki page), leaving 115 active.
- The 430 map bosses and 140 unique-map bosses still need their own unique pools;
  the 108 rows here are the major bosses and the known extras.
- Exact per-item unique weights inside guaranteed boss pools need community
  samples; `NULL` keeps the boss in the guaranteed-1-unique weighted fallback
  until per-item shares are published or sampled (non-guaranteed bosses must
  always carry an explicit `chance`).

### Encounter jewel overrides

A server owner can set an independent per-kill probability for a named encounter jewel by boss metadata ID, including a pair with no reference row
in world.db. The reference chance stays NULL when unpublished. For example, this gives the local Elder a 10%
chance to grant a two-mod Watcher's Eye. Set the override to 0 to disable it, or delete it to use the reference
chance. Restart the Gateway or reload world data to publish the change.

```sql
INSERT INTO encounter_jewel_drop_overrides (boss_id, item_id, chance)
VALUES ('Metadata/Monsters/AtlasBosses/TheElder/TheElder', 'Watcher''s Eye', 0.10)
ON CONFLICT (boss_id, item_id) DO UPDATE SET chance = excluded.chance;
```
