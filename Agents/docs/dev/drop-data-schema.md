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

The schema is `sql/base/world/` (`drop_currency_weights`, `drop_currency_sources`, `drop_bosses`,
`drop_boss_items`, `drop_card_areas`, `drop_card_sources`, `drop_item_weights`); each row keeps its `source`,
`confidence` (`verified`, `estimated`, `unknown`) and notes beside the value.

The penalty constants are ordinary `system_settings` rows, not a table:

```
drop_penalty_level_offset = 2        -- no penalty up to area level + 2
drop_penalty_per_level_pct = 2.5     -- 2.5% per level past it
drop_penalty_character_level_cap = 68
```

## Content

The rows are world.db's first drop update (`sql/updates/world/*_drop_tables.sql`), written once from the former code
seed; nothing is read from the docs:

| Table | Rows |
|---|---|
| `drop_currency_weights` | `ItemDrops.Currency` (24 rows) and 12 more core orbs from `currency_drop_gaps` (estimated), each with its `BaseItemTypes.DropLevel` |
| `drop_bosses` | `WorldAreas.Bosses_MonsterVarietiesKeys` (630 distinct boss ids), plus the three Tier 4 Sacred Grove bosses, which drop the Sacred Blossom, and Oshabi (634 rows); the category comes from the area's `IsUniqueMapArea`/`IsMapArea`/`IsLabyrinthArea`/`IsLabyrinthBossArea` flags, else `campaign` (act > 0) or `other` |
| `drop_boss_items` | 268 rows across 55 bosses: pinnacle/endgame boss unique pools (PoEDB/PoEwiki), Shaper/Elder/Conqueror/Memory/T17 fragments, boss-only currency, King in the Mists exact chances, Tier 4 Sacred Grove Sacred Blossom, Oshabi, and Breach bosses |
| `drop_card_areas` | 788 area/card pairs (campaign + PoEDB map areas) |
| `drop_card_sources` | the boss cards in `drop_boss_items` (currently The Endless Darkness) |
| `drop_item_weights` | 531 rows: 422 cards and 109 scarabs from the poedata.dev MLE calculations (cards 3.27.0, scarabs 3.28.0) |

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
  `BossItems`, `CardAreas`, `CardSources`, `ItemWeights`. Swap the snapshot
  reference; a roll reads it, never SQLite.
- `ItemDrops.Build` takes the currency pool from `CurrencyWeights` when it is
  non-empty and enabled/positive, and otherwise from the compiled
  `ItemDrops.Currency` table. The client's `BaseItemTypes.DropLevel` still gates
  the roll: `drop_currency_weights.drop_level` mirrors the source and is what a
  boss/league source layer will use.
- `ItemDrops.Card` and `ItemDrops.Scarab` pick by `ItemWeights` when the category
  has enabled rows covering the monster's `DropLevel`, and are uniform over the
  client's cards/scarabs otherwise. A map kill also rolls the base chances
  `drop_card_chance_pct` (0.5) and `drop_scarab_chance_pct` (0.2) per kill,
  scaled by item quantity; both are our own numbers (`system_settings`). The map
  device's card/scarab stats stay separate.
- `KillRewards` calls `ItemDrops.EncounterJewels` and `ItemDrops.BossDrops` on
  unique boss kills (skipping `BossDrops` for bosses owned by dedicated module
  drop handlers: `KingInMists`, `Sirus` when active, and `LeagueHarvest` /
  Oshabi). In `ItemDrops.BossDrops`:
  - `item_kind = 'unique'` rows with `chance IS NULL` and `override_chance IS NULL`
    form the boss's guaranteed-1-unique pool, picking one unidentified unique
    weighted by `unique_weights` (`StockUniqueWeight`, 0.05 floor). Rows with an
    explicit `chance` or `override_chance` are skipped here so `EncounterJewels`
    or dedicated handlers never double-roll them.
  - Non-unique rows (`other`, `currency`, `gem`, `card`) roll by
    `override_chance ?? chance`. Mutually-exclusive `other` fragment pools (2+
    fractional rows whose chances sum to `0.95..1.05`, e.g. Shaper/Elder Uber
    fragments and T17 Uber fragments) select exactly one fragment per kill; all
    other rows roll independently.
  - The Harvest module reads its own `drop_boss_items` rows: the Sacred Blossom
    chance and Oshabi's rows. Under Oshabi, the `unique` rows are the shares of
    one guaranteed unique and the other rows roll independently.
  - The generic monster drop roll remains alongside boss drops as the baseline
    pool for ordinary monsters and non-exclusive boss loot.
- A bad row fails the load with a line naming the table, key and value. Accept
  nothing silently: non-finite or negative weights, `chance` outside 0..1,
  duplicate keys and a confidence outside the three values are errors.
- `drop_currency_sources` is the boss/league/atlas layer and has no rows yet.
  A boss-only currency must not be added to `drop_currency_weights` without a
  `core` source; the core table is only the global monster pool.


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
