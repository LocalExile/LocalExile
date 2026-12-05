# Awakener's Orb: CoE comparison

## Scope

Awakener's Orb (`Metadata/Items/AtlasExiles/ApplyInfluence`, CurrencyItems 1157, Action `transfer_item_influence`) is
the only CurrencyUseType 4 currency. The client sends nothing for its first two clicks and one C→S 0x73 after the
third ([13](../protocol/13-items.md) §2f). `InfluencedItems.Awaken` (Core Game module) applies it, and
`ItemMoves.UseConsuming` spends the orb, removes the donor and saves the changed target in one transaction.

## Pinned reference

Read from a local copy of the external library's game engine and data, not queried live:

| Asset | SHA256 |
|---|---|
| `package_poe1.js` | `a833a70418c78e18f360ae47178373c63b9b7da1fada787b94724c63b8b9b154` |
| `data_3.29.3.3.json` | `12ba7535fe934840af11dcb62d2187359dd4744b135dc67ea3fe4452245a836c` |

The method tree lists the handler `awaken` (item 3919) with the constraints `influence_base`, `only_1_influence` and
`minimum_1_influence_mods` on the target.
Exact correspondence to the official game is not claimed by the source.

## The handler, and what the Gateway takes from it

- Refusals, in the handler's order: no donor; a donor without exactly one influence ("Donor item must have one
  influence!"); the same influence on both ("Influences must be different!"); incompatible bases
  (`validateAwakenCompatibility`); no possible pair ("No possible modifier combination!"). A donor without an
  influenced modifier is reported separately ("Donor item missing an influence modifier!").
- Compatible bases: armour pieces of the same slot in any attribute (CoE class groups 1, 2, 6 and 9: body armours,
  boots, gloves, helmets); otherwise the same CoE class, with four groups counted as one: rings (94, 95, 96), one hand
  and thrusting one hand swords (128, 129), wands (122, 123, 149) and shields (114 to 121). With the client's
  ItemClasses each group is a single class except the swords, so the Gateway compares `ItemClasses` and adds the
  `One Hand Sword` / `Thrusting One Hand Sword` pair.
- The pair: every donor influenced modifier against every target influenced modifier, skipping the same modifier and
  any two whose modgroups share a family. One pair is drawn evenly from that list, not one modifier per item.
- The result: the donor's influence added, all affixes removed (implicits and enchantments stay), rarity rare, the
  pair added, then `generateNumberOfAffixes` for the base's maximum minus the two from the item's ordinary pool.
  The Gateway draws that count as a Chaos Orb reroll does (4-6: 2/3, 1/4, 1/12) and fills it with both influences
  open.

## Local choices

- An influenced modifier is an explicit whose spawn weights give the item's own influence tag (`InfluenceTags`) a
  positive weight.
- The pair's values are rolled again within their tiers; the handler adds them by modifier id.
- Both items must be magic or rare, modifiable (not corrupted, mirrored or unmodifiable), not synthesised or fractured
  and without an Eldritch implicit: the influenced Exalted Orbs' rules for an influenced item.
- A Hinekora's Lock on the target decides the draw by its seed and is spent with the orb; there is no preview.
- A donor with a gem or jewel socketed is refused: what the game does with them is not known.
