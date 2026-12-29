# Item crafter hook

What a tool needs to let a player compose an item and get it in game: the desktop launcher's item crafter is one. The
server gives the data and makes the item; the tool owns the window, the choices and what it saves.

Code: `src/GameServer.Gateway/Item/ItemCrafter.cs` (catalog and build), `StatDescriptions.cs` (mod wording),
`GemCrafting.cs` (gems), `Program.cs` (`crafter` mode), `/item_give` in the `gm-commands` mod (LocalExile-Mods).
Tests: `tests/GameServer.Gateway.Tests/ItemCrafterTests.cs`.

## The catalog: `GameServer.Gateway crafter`

`dotnet src\GameServer.Gateway\bin\Debug\net10.0\GameServer.Gateway.dll crafter` prints one JSON object per line and
exits; nothing starts. Lines that do not start with `{` are not part of it. About 35,000 lines, 13 MB, 20 s (including
loading the game module that answers the uniques' `volatile` flag).

| `type` | Fields |
|---|---|
| `class` | `id` (ItemClasses Id, what a base's `class` names), `name` |
| `pool` | `id`, `mods` (Mods.dat Ids) |
| `mod` | `id`, `name` (the affix name: "Virile"), `generation` (Mods.dat GenerationType: 1 prefix, 2 suffix, 3 implicit, 5 corruption, 28/29 Eldritch …), `domain`, `level` (the item level it needs), `families`, `tags`, `unscalable` (Mods.dat IsUnscalable: Volatile Vaal Orb does not scale it), `sources` (the crafting systems that reference it: normal, bench, essence, beastcraft, incursion, veiled, delve, synthesis, elevated, recombinator, enchantment, map, special, area, necropolis, legacy …), `legacy` (a zero-weight prefix/suffix no 3.29 system references, a modifier of a source with verified per-base pools that no base's pool lists, or an Inverted row of a pooled source (the bench's EinharMaster*Inverted rows are not legacy); `incursion` modifiers are never legacy for missing from its partly inferred pool), `stats` (`id`, `min`, `max`: the roll range; `scalable`: Stats.dat IsScalable), `inverted` (the Id of its Mods.dat "Inverted" row, what Reflecting Mist makes of it on the negative half; only when it has one; that row has a `mod` line too, in no pool) |
| `source` | `id`, `name`: an extra crafting-source category whose mods are in the `mod` lines' `sources` lists. The existing base pools keep their own categories. `area` holds the modifiers of maps, Heist contracts and trinkets, watchstones, Expedition and map relics, Sentinels, Crucible maps and Deepwater charts that no base's pool rolls; `necropolis` the Necropolis crafting modifiers; `special` also the Graft modifiers (corruption ones too) and any other prefix or suffix of an item domain that no pool reaches. |
| `base` | `id` (BaseItemTypes Id), `name`, `class`, `width`, `height`, `dropLevel`, `requirements` (str, dex, int), `sockets` (the most it can have, 0 for none), `quality` (has the Quality component), `qualityTypes` (on jewellery and maps: the `quality` ids it can have), `implicits` (mod Ids), `enchanting` (what can enchant it, below), on a cluster jewel `enchants` and `cluster` (below), and pool ids: `pool` (prefixes and suffixes), `influence` (`shaper` … `warlord`: what each influence adds), `crafted` (the bench's mods for its class), `corrupted`, `eldritch`, `essence` (the essence modifiers its class can get, from the class columns of Essences.dat; a Gateway without it lists them all, under the `essence` source), `veiled` (the veiled modifiers its tags give a spawn weight, which are also the Aisling's), `delve` (the Delve modifiers, domain 16, its tags give a spawn weight), `recombinator` (the Recombinator-only modifiers its tags allow, by the Recombinator's own rule: no spawn weights exist), `beastcraft` (by the Blood Altar's own rules, `BestiaryCrafts`, which the altar refuses by: each flask recipe's suffix on the flasks its BestiaryRecipes category names, AddModToLifeOrManaFlask on Life, Mana and Hybrid flasks and AddModToUtilityFlask on utility flasks; the Aspect skills on the classes of `ItemDrops.EquipmentClasses`, so not on a fishing rod but on jewels (not abyss jewels), a known server quirk the crafter mirrors (the altar's refusal says "weapon, armour or jewellery"); the domain-42 Deepwater and Pantheon aspects are no base's and keep source `beastcraft`, not `legacy`), `incursion` (the Temple's enhanced modifiers: what the server's Temple drops, `IncursionItems`, on every droppable base of its class, and by an INFERRED rule, not verified against a game source, each other one whose domain is the base's and that shares a family and a stat with one modifier of the base's own pool; Reflecting Mist's Inverted rows are no pool's; the TwoHand, Body and Ranged variants only on two-handed weapons, body armour and bows and wands (the `ranged` tag); the plain sibling of such a variant is kept off those bases, so body armour does not get `IncreasedLifeEnhancedMod`; a fishing rod gets its 30 veiled, 7 delve and 6 inferred incursion modifiers by the spawn weights of its `twohand` tag), `elevated` (the elevated modifiers that replace one it can have, from InfluenceModUpgrades; a Gateway without these lists them all, under the `veiled`, `delve`, `recombinator`, `beastcraft`, `incursion` and `elevated` sources), `synthesis` (the synthesis implicits its class can have, from the table in `SynthesisImplicitClasses`; a Gateway without it lists them all, under the `synthesis` source), and `reflect` (true when Reflecting Mist takes the base: a modifiable ring or amulet that can be mirrored and has no sockets) |
| `unique` | one line per definition: `name` (what `UniqueCatalog.Find` accepts, including `Name (Variant)` and Forbidden jewel class/Uber variants), `base` (that definition's BaseItemTypes Id), `class`, `itemLevel`, `states` (inherent `corrupted`, `mirrored`, `split`, `synthesised` and influence names), `fractured`, `volatile` (whether a Volatile Vaal Orb accepts the item), `maxQuality` (only when it is not 20), `mods`: `id`, `section`, `values` (a representative roll), `ranges` (`[min, max]` per stat, the unique's own override or the mod's range; a value outside its range prints as that single value), and on an explicit mod with Foulborn counterparts `foulborn`: Foulborn replacement options `id`, `values` (the maximum), `ranges`; a mod drawn at random carries `roll` (index into `rolls`). `rolls` (only when the unique draws modifiers at random): the pools in draw order, each with `section`, `count` (how many options are drawn, without replacement unless `repeats`), `options` (`id`, `values` (the maximum), `ranges`, `weight` when not 1, `label` only for a passive/keystone choice), `distinct` (`family` or `stats`) when drawn entries also avoid sharing one, and `exclude_existing` when options already on the item (fixed mods and earlier pool draws) cannot be drawn again. A pool with `repeats` can draw one option several times, also one an earlier pool drew; an option's `excludes` then lists the mods it cannot be on the item with (its own id: at most once). A pool's options are chosen in proportion to `weight` (a real number: a Forbidden jewel without a class gives each class equal total weight, divided among its notables). A unique with several bases gets a line per base; no two lines share a `name` and `base`. A unique with variants has no unnamed line, only its `Name (Variant)` lines. A roll pool also carries `highLevel` and `highLevelCount` when it draws more rows from a higher item level: from item level `highLevel` it draws `highLevelCount` rows, below it `baseCount` (`count` stays what the line's own item level draws, so readers that only know `count` keep working); only a rise is exported, and a unique with variants lists it per `Name (Variant)` line from that variant's pools. Watcher's Eye: `baseCount` 2, `highLevel` 86, `highLevelCount` 3, the Uber Elder's three aura modifiers (`count` is 3 on a line of item level 86 or more); the crafter's item level decides, there is one entry. |
| `quality` | a quality type of a catalyst or a map chisel: `id` (AlternateQualityTypes Id), `name` (as the item shows it), `item` (the currency); for a jewellery type also what it raises by its percentage: `raises` (implicit, prefix, suffix, enchant; `explicit` for a modifier that is neither prefix nor suffix) of the modifiers with any of `tags` (empty for all) |
| `passive` | a passive an anointment can allocate: `value` (its PassiveSkillGraphId), `name`, `oils` (the three that give it), `stats` (`id`, `value`) |
| `gem` | a gem or one of its variants: `id` (BaseItemTypes Id), `variant`, `name`, `kind` (ordinary, transfigured, trarthan, vaal, awakened, exceptional), `support`, `colour` (red, green, blue, white), `maxLevel`, `corruptedLevel` (what corruption can raise it to), `requirements` (per level from 1: `[level, str, dex, int]`), `imbues` (true on a donor support gem that can be imbued onto a skill gem via `gem.imbued`) |
| `desc` | `stats`, `variants`: `when` (one condition per stat), `text`, `handlers` (`[name, stat]`, stat 1-based); `wrap` (only on the Eldritch Presence flag stats, with no `variants`): the ClientStrings text that conditions the mod's other lines, "While a Pinnacle Atlas Boss is in your Presence, {0}" or "While a Unique Enemy is in your Presence, {0}" (each line of the mod goes in place of `{0}`) |
| `word` | `list` (1 prefix, 2 suffix), `key` (Words.dat HASH32, what `/item_give` takes), `text` |

Bases are the modifiable ones with mods: equipment, flasks, jewels, maps; no stackables or placeholder rows. Gems have
lines of their own.
`pool` is `ItemRolls.Pool` at item level 100, the rule drops and currency use (domain, prefix or suffix, a spawn weight
above 0 for the base's tags, not essence-only); a tool compares each mod's `level` with the item level it shows. Bases
with the same domain, class and tags share their pools.

The catalog additionally emits every modifier reachable from a 3.29 crafting system (Essence, Beastcrafting, Incursion
Temple, Veiled, Delve, Synthesis, elevated influence, Recombinator, enchantments, map fragments, and the other client
tables that name mod rows), tagged with the source(s) that reference it. Zero-weight prefix/suffix rows no system
references, and the modifiers of a source with verified per-base pools (essence, veiled, delve, recombinator, elevated,
synthesis, beastcraft) that no base's pool lists (a master's veiled modifiers, Delve sell-price
modifiers, essence-only modifiers no essence lists), are emitted with `legacy: true` and source `legacy`; tools hide
them unless asked. The `elevated` pool follows InfluenceModUpgrades; ten elevated modifiers replace a modifier no
base lists, so they stay in the influence pools only.
The `beastcraft` pool follows the Blood Altar's own rules (`BestiaryCrafts`, shared with `BestiaryOutcomes`), and the
`incursion` pool the Temple's own drops (`IncursionItems`, shared with `IncursionRares`) plus a rule inferred from
domain, family and stat; no game source or poedb page lists the item classes of the rest, so an incursion modifier that
no base pool lists keeps its source and is not legacy.
Everything is still applied through the same `mods` list of `/item_give`.

The `synthesis` pool is by item class: Mods.dat gives the SynthesisImplicit rows no spawn weights and
`ItemSynthesisMods` is not in the client tables, so `SynthesisImplicitClasses` holds poedb's list
(https://poedb.tw/us/Synthesis_league, "Synthesis Implicit" tab, matched to the mods by text and values; a row poedb
lists for no class is on none).
Timeless and cluster jewels get the Jewel list; whether the game lets them be synthesised is not verified. The server
uses the same rule (`UniqueCatalog.SynthesisImplicitsFor`) when it rolls Rational Doctrine and Nebulis and for the
Blood Altar's Synthesis implicit reroll, so a Synthesised unique of any class in the table rerolls to the implicits the
catalog lists for it; an ordinary jewel no longer gets the abyss-jewel rows, and a class the table lacks gets none. The
reroll replaces one random implicit of the item with a row of its class that shares no stat with the implicits left
(a fixed unique implicit too; Jewels and Sceptres already did that before the table, a ring, helmet or belt used to be
refused), and still refuses an item that is not an identified, uncorrupted, unmirrored Synthesised unique.

Known conflicts and gaps in that data:

- The old Sceptre rule came from the poewiki synthesis_mods page ("verified in 3.29 Mods.dat"). The table follows poedb
  instead and so drops 11 of those rows (`Explosion1_`, `WeaponAccuracyHigh1`, the global `LifeLeech1-3` and
  `ManaLeech1-3`, `LifeOnHit1-3`) and adds 36 (`LocalLifeLeech*`, `LocalManaLeech*`, `SupportGemLevel1` and others).
  poedb was followed because it has a class for every row of every class and it fits the client's stats (weapons get
  the local leech stats, accessories the global ones); the two sources were not reconciled. Nebulis with the same seed
  now draws from a different pool.
- poedb gives no mod level or id. Pairs with the same text and values are settled by the id's own word (`...Jewel`,
  `PercentLifeTrinket`, `ShieldSpellBlock`) or by poedb's row order, which follows the mod ids: the helmet-only
  "+1 to Level of Socketed Gems" row sits between the Lightning and Melee gem rows (`LocalIncreaseSocketedGemLevel1_`),
  the weapon row between Fire and Intelligence (`GemLevel1_`); the four "Suppress" rows sit between the AoE and Aura gem
  rows (`AttackDodge1`, `AttackDodge2`, `AttackDodgeMinor1`, `AttackDodgeMinor2`). poedb has no SpellDodge rows, so
  `SpellDodge1` and `SpellDodge2` get none; in the client data they equal `AttackDodge1`/`AttackDodge2` in every
  gameplay column (`_row`, `Id`, `HASH16` and `HASH32` differ), so nothing depends on which id is used.
- The Reduced Mana Cost and Total Mana Cost rows follow poedb; whether 3.29 still rolls them on synthesis uniques is not
  verified.
- Divination card rewards roll their own Synthesised implicits (`DivinationEquipmentRewards`, from the card's mod list
  in `divination_reward_implicit_mods`, distinct by mod family). The only card using it, Winter's Embrace (a ring), has
  241 rows there, the same rows as the table's Ring list, an independent match with poedb. The lists differ only in
  draw order and in how draws are kept apart (by mod family on the card, by stats in the table). The card keeps its own
  draw because changing it would change which rows follow a given seed: a known separate rule.

### Enchanting methods

`enchanting` lists what can enchant a base, such as a flask's Instilling Orb, oils, a Tempering Orb or Harvest: `name`,
the `pool` of outcomes and `max`, how many of them the item can have at once (1 when absent). The enchantments of one
method replace those of another. The Gateway lists its own methods (`ItemEnchantings`) and each loaded module adds its
own through `GameEvents.ItemEnchantingQuery`, from the pool its crafting uses. A `unique` line has an `enchanting` of its
own when it differs from its base's: the Blight uniques take oils, a Cowl two and Stranglegasp four.

With `passives` true the outcomes are the `passive` lines: the first enchantment is the pool's first mod, the second its
second, with the passive's `value` as the only value. Its game text is "Allocates" and the passive's name.

The client's data gives the Runesmithing enchantments no weight and no weapon class, so every weapon lists all of them.

### Cluster jewels

A cluster jewel is its enchantments ([cluster jewels](../game/cluster-jewels.md), "The theme"), which no implicit list
or pool names, so its three bases carry two more fields.

`enchants` are the enchantments of the jewel a tool starts with: `id`, `values` and `ranges` (`[min, max]` per value).
A tool puts them on the item and sends them back with `"section": "enchant"`. They are the first theme of the size, its
fewest passives and its sockets.

`cluster` is what they can be changed to:

- `passives`: the `mod` whose two values are the theme and the passive count, with the count's `min` and `max`.
- `sockets`: the `mod` for each socket `count` (one or two on a large jewel, one on a medium one, none on a small one).
  Swapping the mod changes the count.
- `themes`: each theme a new jewel of the size can have. `value` is what the first value of the passives mod must be;
  `name` and `stats` (`id`, `value`) say what each small passive grants, which the game words from the value alone as
  "Added Small Passive Skills grant: …" (the `desc` lines cover these stats too); `tag` is the spawn tag it gives the
  jewel; `pool` is the affix pool of a jewel with that theme, with its notables. The base's own `pool` is a jewel's
  without a theme.

### Stat descriptions

`data/stat-descriptions.txt` is the client's `Metadata/StatDescriptions/stat_descriptions.txt` with only its English
lines (`extract-data.ps1` entry `stat-descriptions`, `game-pack stat-descriptions`). A `desc` covers one or more stats;
a mod's lines are the descriptions of its stats, each used once, a stat no description covers shows nothing. The first
variant whose every condition holds is the line:

- `#` any value, `5` exactly 5, `1|#` at least 1, `#|-1` at most -1, `1|5` 1 to 5, `!0` anything but 0.
- In the text, `{0}` (or `{}`, the next one) is the value of stat 1, `{1}` of stat 2; `:+d` adds a plus sign to a
  positive value. The client's link markup is already gone (`[Physical|Physical Damage]` is `Physical Damage`).
- Handlers change a value before it is shown: `negate`, `divide_by_one_hundred` (and `_2dp`), `per_minute_to_per_second`
  (/60), `milliseconds_to_seconds` (/1000), `divide_by_ten_1dp_if_required`, `locations_to_metres` (/10), `double` …
  Conditions test the value before its handlers.

A range is shown as the client's bench does: each value as `(min-max)` when they differ.

## Giving it: `/item_give <JSON>`

The item as one JSON object, on one line, after the command (a chat command: the player must be in game; the
launcher sends it through the [client control](client-control.md) bridge). It goes into the main inventory.

```json
{"base": "Metadata/Items/Rings/Ring1", "rarity": "rare", "itemLevel": 84, "quality": 0, "identified": true,
 "states": ["corrupted", "shaper"], "fractured": 1, "name": [4053401100, 1222507149],
 "mods": [{"id": "AddedPhysicalDamageImplicitRing1", "section": "implicit", "values": [1, 4]},
          {"id": "IncreasedLife7", "values": [114]}]}
```

- `base`: a BaseItemTypes Id or name (as `/item`). Required for normal, magic and rare items; when `unique` is also given it selects that unique's definition on this base, and is otherwise optional. Pass the BaseItemTypes Id when a base display name matches several rows (for example the three Two-Stone Rings); with a base the unique does not have, or an ambiguous base name, it is refused.
- `unique`: a unique name as `UniqueCatalog.Find` accepts it (for example `Mageblood`, `Forbidden Flame (Witch)` or `Doryani's Delusion (Fire)`). When present, `ItemCrafter.Build` creates the authentic unique (name word, artwork, hidden mods and special creation data) at the given item level and quality, then applies states, sockets and `mods`; `itemLevel` defaults to the definition's level and `quality` to 0. With `base` it creates the definition with that base (a multi-base unique such as Precursor's Emblem names one base this way); without `base` a multi-base unique uses its first catalogued definition. Without `mods`, the created unique's mods stay; with `mods`, missing values roll in the unique's own ranges and out-of-range given values remain accepted, so Volatile Vaal Orb results can be sent directly. Existing specs without `unique` behave as before. Uniques whose modifiers are random on creation (Watcher's Eye, Megalomaniac, Militant Faith, Precursor's Emblem, Forbidden Flame/Flesh, Impossible Escape, That Which Was Taken, Rational Doctrine, Skin of the Lords, Voices, …) list their `rolls` pools in the catalog and mark the drawn `mods` entries with `roll`; the values shown are one representative roll.
- `qualityType`: what kind `quality` is, as a `quality` line's `id`; refused on a base whose `qualityTypes` does not list it. Without it the quality is ordinary, which jewellery does not show.
- `gem`: on a gem base, its `level` (1 when absent), `variant` (0) and `imbued` (the Id of a donor support whose line
  has `imbues`; skill gems only), as in `{"base": "Metadata/Items/Gems/SkillGemFireball", "quality": 23, "gem": {"level": 21}}`.
  Levels above `maxLevel` and quality above 20% (up to 23%) make the gem corrupted. Of the other fields a gem takes
  `quality` (0–23) and `states`; unsupported fields (such as `qualityType`, `mods`, `sockets`, `rarity`) are refused.
- `foulborn`: `true` marks a unique item Foulborn; without `unique`, or on a unique with no Foulborn version, it is refused. It only sets the flag (send the Foulborn mods with `mods` to change modifiers). Omitted or false behaves as before.
- `rarity`: normal (default), magic, rare, unique. With `unique`, omitted or `unique` is accepted and other rarities are refused. `itemLevel` defaults to the character's level (or the unique definition's level with `unique`).
- `states`: the names `/item_state` takes, each switched on: corrupted, mirrored, split, synthesised, shaper, elder,
  crusader, redeemer, hunter, warlord.
- `fractured`: how many of the first explicit mods are fractured.
- `name`: a rare's two Words.dat keys (here "Dire Abyss"); without it a rare gets a random name.
- `sockets`: as `/sockets` takes them; `""` for none; without it, the sockets `/item` gives. A normal item's
  "Has # Abyssal Sockets" mod adds its abyssal sockets after these (the last ordinary ones go if they would not fit,
  all of them with "Cannot have non-abyssal sockets"), unlinked.
- `mods`: every mod of the item, implicits included, in order. `section` (implicit, explicit, enchant, scourge, hidden)
  defaults to the mod's own list; missing `values` are rolled. Any mod goes on any base, values outside the roll range
  too, as with `/item_mod`. A cluster jewel whose mods do not name its passives mod keeps the enchantments of a new
  jewel (a theme of its size, a passive count and its sockets), since it adds no passive without them. With `reflect`,
  `negative: true` on an explicit mod makes it the negative one of the Mist's two (below).
- `reflect`: Reflecting Mist's multiplier in percent, 130 to 160. The item is the half the Mist keeps (mirrored, with
  the visuals flag, so it is not drawn flipped), the other options as given: every explicit mod with a scalable stat
  is scaled by the multiplier (`sign × floor(|value| × multiplier / 100)`) and is positive unless `negative: true`
  marks it; a negative mod is its `inverted` row where it has one, else its scalable values negated. The mods and
  values given are the item before the Mist. Refused with the Mist's own rules (`ItemRolls.ReflectRefusal`: an
  identified, modifiable rare ring or amulet that is not mirrored, synthesised or influenced, not corrupted unless
  it can still be modified while corrupted, with no veiled mod and no sockets), for a multiplier outside 130-160,
  and for `negative` on a mod the Mist does not scale or without `reflect`.

An unknown base, mod, rarity or state is refused with the reason in chat, and nothing is given.
