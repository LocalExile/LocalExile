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
`sql/updates/pending_world/` (`drop_boss_pools`, `drop_reward_pools`, `unique_drop_levels`); each row keeps its
`source`, `confidence` (`verified`, `estimated`, `unknown`) and notes beside the value.

The penalty constants are ordinary `system_settings` rows, not a table:

```
drop_penalty_level_offset = 2        -- no penalty up to area level + 2
drop_penalty_per_level_pct = 2.5     -- 2.5% per level past it
drop_penalty_character_level_cap = 68
```

## Content

The initial rows live in `sql/updates/world/*_drop_tables.sql`, extended by `sql/updates/pending_world/`
(`1_loot_system_parity_tables.sql`, `2_unique_tiers_and_exclusives.sql`, `3_currency_sources_cards_bosses_pools.sql`,
`4_ruthless_scarabs_cards_and_future_weights.sql`); nothing is read from the docs:

| Table | Rows |
|---|---|
| `drop_currency_weights` | `ItemDrops.Currency` (24 rows) and 12 more core orbs from `currency_drop_gaps` (estimated), each with its `BaseItemTypes.DropLevel` |
| `drop_currency_sources` | 309 rows covering boss, league, atlas, vendor, and future currency families (Eldritch, Conqueror, Harbinger, Beyond Tainted, Breach, Legion, Delve, Essence, Blight, Ultimatum, Delirium, Harvest, Heist, Expedition, Ritual, Betrayal, Scouting Reports, Reflecting Mist, Runegrafts) |
| `drop_bosses` | `WorldAreas.Bosses_MonsterVarietiesKeys` (630 distinct boss ids), plus the three Tier 4 Sacred Grove bosses, which drop the Sacred Blossom, and Oshabi (635 rows); the category comes from the area's `IsUniqueMapArea`/`IsMapArea`/`IsLabyrinthArea`/`IsLabyrinthBossArea` flags, else `campaign` (act > 0) or `other` |
| `drop_boss_items` | 268 rows across 55 bosses: pinnacle/endgame boss unique pools (PoEDB/PoEwiki), Shaper/Elder/Conqueror/Memory/T17 fragments, boss-only currency, King in the Mists exact chances, Tier 4 Sacred Grove Sacred Blossom, Oshabi, and Breach bosses |
| `drop_boss_pools` | 121 rows across 26 endgame and pinnacle bosses (Atziri/Uber Atziri, Shaper/Uber, Elder/Uber Elder, Sirus/Uber, Maven/Uber, Exarch/Uber, Eater/Uber, Black Star, Conquerors, Elder Guardians, Olroth, Breachlords, Catarina, Lycia, Trialmaster) split into `guaranteed_unique`, `uber_unique`, `independent`, `guaranteed_currency`, and `uber_independent` groups |
| `drop_reward_pools` | 73 rows across 6 pools: `legion_reward_icons` (16), `ritual_unique_tier_price` (6), `blight_oils` (17), `delve_resonators` (8), `ritual_omens` (16), and `beyond_tainted_currency` (10) |
| `drop_card_areas` | 788 area/card pairs (campaign and Atlas maps) |
| `drop_card_sources` | 25 boss-only and area-restricted divination card source rows |
| `drop_item_weights` | 844 rows across all 9 categories: `card` (456 active + 8 retired `enabled = 0`), `scarab` (130 active), `essence` (105), `breachstone` (36), `runegraft` (32), `fossil` (25), `delirium-orb` (24), `legion-splinter` (15), and `catalyst` (13) |
| `unique_drop_levels` | 1,379 per-unique minimum drop levels derived from `VillageUniqueDisenchantValues` (`Value = TierCoeff * 1.03^(eff_dl - 1)`), alongside 501 total locked `encounter_only` exclusives and 1,027 calibrated `unique_weight_overrides` (T0-T5, monotonic Standard vs Ruthless weights) |

`chance` is `NULL` when GGG does not publish per-item probabilities. For
`item_kind = 'unique'` rows in `drop_boss_items`, `chance IS NULL` (with
`override_chance IS NULL`) is reserved specifically for bosses that **guarantee
one unique drop per kill from their boss-specific pool** on retail Path of Exile
(individual per-item shares unpublished): Atziri, The Shaper, The Elder, Uber
Elder, Sirus, Nucleus of the Maven (`MavenBrainBoss`), The Searing Exarch, The
Eater of Worlds, the Incarnations of Fear/Dread/Neglect (normal and Uber),
Olroth, Lycia, and The Trialmaster (sources: PoEwiki boss drop pages for each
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
[Olroth](https://www.poewiki.net/wiki/Olroth,_Origin_of_the_Fall),
[Lycia](https://www.poewiki.net/wiki/Lycia,_Herald_of_the_Scourge), and
[The Trialmaster](https://www.poewiki.net/wiki/The_Trialmaster)). Any boss whose
unique drop is **not** guaranteed (such as ordinary map/campaign bosses or
independent bonus drops) must specify an explicit `chance` in `(0, 1]` rather
than `NULL`. The King in the Mists (40/35/20/5%), Oshabi (50/19/19/12%), and
Breach lords carry explicit community-sampled shares; Maven's Orb of Dominance
is an estimated 25%.
`confidence` is one of the three values above; a wiki sample is `estimated`
and the citation stays in `source`/`notes`. The poedata weights are community MLE
estimates, so they are `estimated`, and `source`/`patch`/`sampled_at` keep the
provenance. A change to the rows is a world update file (`sql/updates/pending_world/`).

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
  campaign pools by area, map tier and `DropLevel`. `ItemDrops.Scarab` and
  `ItemDrops.ScarabByFilter` pick by active MLE `ItemWeights` (all 130 active
  3.29 scarabs, never retired tiers), and `ItemDrops.RewardPoolDrop` rolls
  weighted league pools (`ritual_omens`, `beyond_tainted_currency`, `blight_oils`,
  `delve_resonators`) directly from `drop_reward_pools`.
  A map kill also rolls `drop_card_chance_pct` (0.5) and `drop_scarab_chance_pct`
  (0.2) per kill scaled by item quantity.
- Unique drops pick from pre-indexed category pools (`EquipmentPool`,
  `RecoveryFlaskPool`, `UtilityFlaskPool`, `TincturePool`, `JewelPool`,
  `MapPool`, `AllDroppable`) weighted directly by calibrated tier weights and
  gated by `unique_drop_levels` and `encounter_only = 0`, removing base-level
  decay distortion while preserving exact-base selection for custom overlay
  bases.
- `KillRewards` calls `ItemDrops.EncounterJewels` and `ItemDrops.BossDrops` on
  unique boss kills (skipping `BossDrops` for bosses owned by dedicated module
  drop handlers: `KingInMists`, `Sirus` when active, and `LeagueHarvest` /
  Oshabi). `ItemDrops.BossDrops` evaluates explicit normal/uber `drop_boss_pools`
  groups when present (`areaLevel >= 85` or `MapAtziri2`), and falls back to
  `drop_boss_items` (guaranteed-1-unique pool for `chance IS NULL` rows plus
  independent/mutually-exclusive fragment rolls) for all remaining bosses.
- `LootModifiers` separates Player IIQ/IIR (including Item Quantity/Rarity
  Support folded before diminishing returns, monster kills only), Area IIQ/IIR
  (linear, monsters/maps/chests/strongboxes; respects `Stats.IsScalable = 0`
  and `BaseItemTypes.IgnoreQuantBonus`), Party quantity (+23% Normal / +53%
  Ruthless per extra nearby same-instance player plus +0.5 per friendly
  Mercenary from `GameConstants`; never maps, Cartographer's/Diviner's
  strongboxes or fixed league chests), Monster IIQ/IIR, and the over-level drop
  penalty (currency and divination cards only). Map drops additionally apply
  Atlas completion bonus tier upgrade and monster-rarity tier caps (+0/+1/+2).
- A bad row fails the load with a line naming the table, key and value. Accept
  nothing silently: non-finite or negative weights, `chance` outside 0..1,
  duplicate keys and a confidence outside the three values are errors.
- A boss-only or league-only currency stays in `drop_currency_sources` and is not
  added to `drop_currency_weights` without a `core` source.


## Future mapping work

- `drop_card_areas.area_id` currently carries the PoEDB area name; map them to
  `WorldAreas.Id` (`Maps`/`UniqueMaps` names) before the card roll uses them.
- `drop_boss_items.item_id` uses a unique's name for uniques and a
  BaseItemTypes Id for currency/gems/cards; the loader must resolve both.
- Two of the 111 poedata scarab weights name scarabs the 3.29 client no longer
  has (Abyss Scarab of Edifice, Abyss Scarab of Profound Depth); they are skipped,
  leaving 109 poedata scarabs plus 21 remaining active 3.29 scarabs calibrated onto
  the same normalized scale (130 active total).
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
