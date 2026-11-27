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
(`1_loot_system_parity_tables.sql`, `2_unique_tiers_and_exclusives.sql`, `3_currency_sources_cards_bosses_pools.sql`);
nothing is read from the docs:

| Table | Rows |
|---|---|
| `drop_currency_weights` | `ItemDrops.Currency` (24 rows) and 12 more core orbs from `currency_drop_gaps` (estimated), each with its `BaseItemTypes.DropLevel` |
| `drop_currency_sources` | 309 rows covering boss, league, atlas, vendor, and future currency families (Eldritch, Conqueror, Harbinger, Beyond Tainted, Breach, Legion, Delve, Essence, Blight, Ultimatum, Delirium, Harvest, Heist, Expedition, Ritual, Betrayal, Scouting Reports, Reflecting Mist, Runegrafts) |
| `drop_bosses` | `WorldAreas.Bosses_MonsterVarietiesKeys` (630 distinct boss ids), plus the three Tier 4 Sacred Grove bosses and Oshabi (634 rows) |
| `drop_boss_items` | 120 rows: major boss unique pools (PoEDB), boss-only currency, the King in the Mists exact chances (109); the Tier 4 Sacred Grove bosses' Sacred Blossom (3); Oshabi's rewards (8) |
| `drop_boss_pools` | 121 rows across 24 endgame and pinnacle bosses (Atziri/Uber Atziri, Shaper/Uber, Elder/Uber Elder, Sirus/Uber, Maven/Uber, Exarch/Uber, Eater/Uber, Black Star, Conquerors, Elder Guardians, Olroth, Breachlords, Catarina, Lycia, Trialmaster) split into `guaranteed_unique`, `uber_unique`, `independent`, and `uber_independent` groups |
| `drop_reward_pools` | 22 rows for weighted league reward icons (`legion_reward_icons`) and tier-scaled Ritual unique tribute pricing (`ritual_unique_tier_price`) |
| `drop_card_areas` | 788 area/card pairs (campaign and Atlas maps) |
| `drop_card_sources` | 18 boss-only and area-restricted divination card source rows |
| `drop_item_weights` | 531 rows: 422 cards (8 retired cards marked `enabled = 0`) and 109 active scarabs from poedata.dev MLE estimates |
| `unique_drop_levels` | 1,379 per-unique minimum drop levels derived from `VillageUniqueDisenchantValues` (`Value = TierCoeff * 1.03^(eff_dl - 1)`), alongside 152 locked `encounter_only` exclusives and 348 calibrated `unique_weight_overrides` (T0-T5) |

`chance` is `NULL` when the source does not publish it. That is deliberate: it
means unknown, not zero. The King in the Mists uniques are the only exact boss
distribution in the tables (40/35/20/5%); Maven's Orb is an estimated 25%.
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
  exclusion and full-stack support) to league and encounter modules.
- `ItemDrops.Card` excludes disabled cards (`enabled = 0`) and boss-only cards
  (`source_kind = 'boss'`) from both map and unscoped rolls, and filters map and
  campaign pools by area, map tier and `DropLevel`. `ItemDrops.Scarab` and
  `ItemDrops.ScarabByFilter` pick by active MLE `ItemWeights` (never retired tiers).
- Unique drops pick from pre-indexed category pools (`EquipmentPool`, `FlaskPool`,
  `JewelPool`, `MapPool`, `AllDroppable`) weighted directly by calibrated tier
  weights and gated by `unique_drop_levels` and `encounter_only = 0`, removing
  base-level decay distortion.
- `ItemDrops.BossDrops` reads `drop_boss_pools` for endgame and pinnacle bosses
  (normal vs uber pools separated by `areaLevel >= 85` or `MapAtziri2`), while
  King in the Mists, Oshabi and Sirus in `AtlasExilesBoss5` keep their dedicated
  handlers.
- `LootModifiers` separates Player IIQ/IIR (diminishing returns, monster kills
  only), Area IIQ/IIR (linear, monsters/maps/chests/strongboxes), Party quantity
  (+23% Normal / +53% Ruthless per extra player from `GameConstants`; never maps,
  Cartographer's/Diviner's strongboxes or fixed league chests), Monster IIQ/IIR,
  and the over-level drop penalty (currency and divination cards only).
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
  leaving 109.
- The 430 map bosses and 140 unique-map bosses still need their own unique pools;
  the 108 rows here are the major bosses and the known extras.
- Exact boss chances need community samples; the table's `NULL` is the honest
  state until then.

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
