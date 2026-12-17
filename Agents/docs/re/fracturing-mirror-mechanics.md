# Fracturing Orb and Mirror of Kalandra: game rules

## Scope

`CurrencyFractureRare` and `CurrencyDuplicate` use the shared 0x71/0x72 currency path. `CurrencyEffects.Fracture`
and `CurrencyEffects.Mirror` delegate to `ItemRolls`, where the admission checks live. The local rules follow the
3.29.3b game data, the wiki and the external reference library's beta engine; no runtime dependency on the library
is added.

## Pinned references

External library: Craft of Exile beta, dataset `3.29.3.1.2`, combined snapshot
`20261024T171803Z-combined-3.29.3.1.2`. Exact correspondence to official 3.29.3b is explicitly unverified by the
source.

| Asset | SHA256 |
|---|---|
| `package.js` | `09f9e940bdfbb38e1edc3af84d6008cc1c3758408dbb35504eb70e0c18fccf41` |
| `data.js` | `280792696ffa6700d389012accd357d9a708f8b7adc0bcb5ca42fe544f6a8489` |
| `extended.js` | `5bb7c9ad296397a565c141f362cbbe54a9316aa56cd16018986b19234e7ffab9` |
| `calculatorProcessor.js` | `e804ac08a0a5e34ec50499bfa937fc57e12021e960e86650f7b4a5b4a980a559` |

Wiki pages (saved revisions): [Fracturing Orb](https://www.poewiki.net/wiki/Fracturing_Orb) `wiki/10177`,
revision `1681353`, 2026-07-26; [Fractured item](https://www.poewiki.net/wiki/Fractured_item) `wiki/10171`,
revision `1701034`, 2026-08-17; [Mirror of Kalandra](https://www.poewiki.net/wiki/Mirror_of_Kalandra) `wiki/16591`,
revision `1681148`, 2026-07-26; [Mirrored](https://www.poewiki.net/wiki/Mirrored) `wiki/16586`, revision `1493172`,
2024-12-21; [Equipment](https://www.poewiki.net/wiki/Equipment) `wiki/8820`, revision `1611817`, 2026-02-09.

## Fracturing Orb

The wiki's item description is `Fracture a random modifier on a rare item with at least 4 modifiers, locking it in
place`; its help text adds `Cannot be used on Influenced or Fractured items.` The mechanics section adds:

- one random explicit modifier on a rare item with 4 or more modifiers;
- the modifiers are not rerolled;
- metamods are not respected;
- Influenced, Synthesised and Fractured items are refused (the 3.29.0 note only removed the explicit Synthesised
  text from the item description; existing Synthesised items still cannot be fractured);
- items with Eldritch implicit modifiers and Split items are allowed;
- Strongboxes cannot be modified.

The beta engine's `methods` lists `fracture` with the constraints `rarity_rare`, `minimum_4_explicits`,
`can_fracture`, `can_be_rare` and `not_strongbox`. Its `canFracture` refuses an item that is already fractured,
synthesised or influenced. Its `fracture(1)` collects the explicit modifiers (veiled ones only when the engine allows
fracturing veiled mods), draws one uniformly, and marks it fractured without touching the values.

The game data adds the class gate: `ItemClasses.CanBeFractured` is true for equipment, flasks, jewels, maps,
contracts and logbooks, and false for currency, gems, fragments, tinctures and relics. The local
`ItemCatalog.BaseType.CanBeFractured` reads that column.

Local rule (`ItemRolls.Fracture`): the item must be rare, have at least four explicit mods, be neither corrupted,
mirrored nor already fractured, have a supported base with `Mods`, not be `Unmodifiable`, and its class must have
`CanBeFractured`. One explicit is drawn uniformly (metamod-protected mods included), moved to the front of the
explicits, and counted by `Item.FracturedCount`. Influenced and synthesised items are refused; veiled modifiers are not modelled by
LocalExile, so those refusals cannot be exercised locally.

## Fractured drops

The Fractured item revision above says `Most fractured items will have one fractured modifier, dropped or crafted`,
names the monster mods' item conversion among the sources, and notes flasks drop fractured through Empowered Elements
(3.19.1b). Local rule (`ItemRolls.FractureDropped`): a magic or rare item with an explicit mod, not influenced,
synthesised, corrupted, mirrored, vestigial or already fractured, on a base that is not `Unmodifiable` and of a class
with `CanBeFractured`, has one random explicit
fractured as the orb does; the orb's rare-only and four-mod limits do not apply.

The 3.29.3c `Mods` rows that carry a fractured-drop stat, and what rolls each:

| Stat | Rows | Rolled by |
|---|---|---|
| `dropped_items_are_fractured` | `MonsterArchnemesisCycleOfElements` (Empowered Elements); `ChestDroppedItemsFractured`, only on Betrayal's Safehouse Stashes (`Chests` `BetrayalChests/HardModeFractured1`–`4`) | `FracturedDrops`, every item the monster drops; the stashes are not modelled |
| `dropped_items_are_fractured_per_item_chance_%` | `NecropolisConvertToFracturedChance1`, `2` | `FracturedDrops` |
| `map_weapon_and_shields_drop_fractured_%_chance` | `CrucibleMapWeaponAndShieldDropFracturedChance`, `…Uber` | `FracturedDrops`, weapons and shields |
| `map_magic_items_chance_to_drop_with_fractured_mod_permillage` | `WatchstoneMagicItemFracturedModChance1`–`3` | `FracturedDrops`, magic items |
| `map_disallow_fractured_item_drops` | `MapSynthesisedCannotDropFractured`, `SynthesisDisallowFracturedItemsMod` | turns the `FracturedDrops` sources off |
| `map_dropped_items_are_fractured_chance_%` | `MapDeepwaterChartAdjacentFractured` | Deepwater, per chart cell |
| `expedition_elite_%_to_drop_fractured_item`, `expedition_chest_%_to_drop_fractured_item` | `ExpeditionRelicModifierExpeditionFracturedItemsElite`, `…Chest` (35) | Expedition: an additional rare equipment item, fractured |

The Necropolis, Crucible, watchstone and Synthesis rows belong to past leagues: no 3.29 content or atlas passive grants
them, but a mod can. The Deepwater stat is also in the chart run's map mods, so `FracturedDrops` leaves it to
Deepwater, which rolls it per cell. Rogue Exiles (`map_rogue_exiles_dropped_items_are_fractured_chance_%`) and the
Genesis Tree's Solid Cysts use the same rule. Not modelled: Heist chests, the Azurite Mine's drop-only mods, Grand
Dreams, the Maven's Invitations and Betrayal (its Safehouse Stashes and Pillage and Plunder).

## Mirror of Kalandra

The wiki says the Mirror creates a mirrored duplicate of `any piece of non-unique equipment, non-corrupted item that
is not itself a duplicate`. The help text is `Right click this item then left click an equipable non-unique item to
apply it. Mirrored copies cannot be modified.` The [Mirrored](https://www.poewiki.net/wiki/Mirrored) page adds that
mirrored items `cannot be altered in any way except through the use of currency items that explicitly affect mirrored
items, such as Reflective Oil`.

The [Equipment](https://www.poewiki.net/wiki/Equipment) page defines equipment as weapons, off-hands, armour and
jewellery, which matches `ItemClasses.__col21` (`ItemCatalog.BaseType.CanBeMirrored`). The 3.29.3c client registers
`CurrencyItems.Action = "duplicate"` at `0x140030480` with vtable `0x143467750`, whose first slot `0x141f88650` looks up
the target and calls the validator `0x1421f3080` (after the shared currency gate `0x141f84a30`); a refusal returns
`0x4c9` (`ItemErrorItemCannotBeMirrored`). The validator does not gate on `__col21` or `__col28`: it checks the item
header flags (bit 3 `+0x2b`, bit 6 `+0x2c`, bit 7 `+0x2e` and the bit-9 `HeaderFlags` word at `+0x30` all zero), a
`Mods` component, `!Mirrored` (`+0x2df`), `Identified` (`+0xb0`) and `Rarity < Unique` (`+0xb4 <= 2`), and rejects the
1-based `ItemClasses` ids 39 `MapFragment` (row 38), 54 `Incubator` (row 53), 86 `Breachstone` (row 85) and 60
`AtlasUpgradeItem` (row 59) unless `BaseItemTypes.ModDomain == 25` (the craftable Watchstones). The caller
`0x141d64457` tests Base `+0xc7` bit 0 and
returns `0x4b4` for corrupted targets before the gate. Jewels (row 41, id 42; cluster jewels share the class) and
Abyss Jewels (row 50, id 51) pass the client validator and are valid Mirror targets.

The beta engine has no Mirror method; it only carries a mirrored item flag.

Local rule (`ItemRolls.Mirror`): the item must be identified, non-unique, not corrupted, not already mirrored, have no
skin transfer, have a supported base with `Mods`, not be `Unmodifiable`, and its class must have `CanBeMirrored`, be
`Jewel` or `AbyssJewel`, a flask, an Expedition Logbook, or a tier 1–16 map. The copy keeps the item's properties,
including socket colours and links, and sets `Item.Mirrored`. Socketed items stay in the original.
`Game.UseItemOn` puts the copy on the cursor and spends one Mirror.
A mirrored item takes no currency at all, including a Scroll of Wisdom; Reflective Oil, Split and Sanctified items
are not modelled. The Mirror and its target can each be in a stash tab; the copy still goes onto the cursor.

## Native acceptance

2026-10-30, 3.29.3b client (`MyWitch`, account `localexile`), Gateway built from this branch. The client bridge
created the items and sent framed 0x71 messages; the Gateway log and the 0xbf updates were checked.

- Fracturing Orb on a four-mod rare Driftwood Wand: the 0xbf update changed the wand, the Gateway log listed the
  first explicit mod as the fractured one, and the client accepted the item. A second use on the same wand was refused
  and the orb stack stayed at 4.
- Mirror of Kalandra on a rare Driftwood Wand: the 0xbf cursor update carried the mirrored copy, the original stayed
  unchanged, and the Mirror stack went from 5 to 4.
- Mirror on Mageblood (unique), a Diamond Flask and a Crimson Jewel: all refused without spending under the
  2026-10-30 equipment-only rule. Flasks and Expedition Logbooks were admitted later, and a live 2026-12-17 check
  duplicated non-unique regular and abyss jewels onto the cursor while mirrored and corrupted jewels were refused
  without spending.
- Scroll of Wisdom on the mirrored copy: refused without spending.
- The client accepted every 0xbf update; the fractured/mirrored tooltip payload is unchanged from the 2026-10-21 live
  check. A rare item of a non-fracturable class is covered by the unit and gateway tests: the native `/item` command
  creates watchstones normal, so that class refusal was not exercised natively.
