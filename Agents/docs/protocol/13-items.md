# 13 — Items: serialization, inventories, moving, sockets, stacks, the ground

Code: `src/GameServer.Core/Protocol/Instance/InstanceItems.cs` (`Item`, `VisibleItem`, `WorldItemObject`,
`InstanceItems`), `InstanceInventories.AddInventory` (`InstanceEntities.cs`); in the Gateway `ItemCatalog.cs`,
`PlayerInventories.cs` and the item handlers in `Modules/Core/Game/Item/Items.cs`. Tests: `InstanceItemsTests`. Live trace:
`scripts/re/frida/common.js` + `scripts/re/frida/trace-items.js`. Verified with the real client on 2026-10-18.

## 1. Item types

An item's type is a **BaseItemTypes row**. LE sends the row's `HASH32`. Across all 5,461 stock rows this equals
MurmurHash2 of the Id (seed 0), the same hash as `InstanceEntities.ObjectTypeHash`. For example,
`Metadata/Items/Weapons/OneHandWeapons/Wands/Wand1` hashes to 3652280879. The client looks up the wire value in
`Metadata/ItemTypeRegister` (`0x1421f2d00` → `0x141fabcc0`, a sorted array of 0x30-byte entries keyed by the u32).
In a modified 3.29.3c client, a test currency with a mismatched hash closed the client on drop. Giving the row and
the item on the wire the hash of the new Id let it drop and stack (2026-11-20).

Components come from the `.it` files, merged like `.ot` files ([04](04-player-entity.md), `scripts/re/ot_components.py`)
with two differences: nothing is prepended (no Positioned), and most leaf rows have no `.it` of their own, so their
chain is the row's `InheritsFrom`. For `QuestItems.dat` rows with a non-empty `Script` (the nine `AtlasSkillBook*`
items and `Sentinel/Controller`), the client overrides `InheritsFrom` to `Metadata/Items/QuestItems/AbstractUsableQuestItem`
(`Base, Quest, Usable, Stack`), adding the 2-byte `Stack` count on the wire (`ItemCatalog.cs`, `ot_components.py`).
`client { }` blocks (RenderItem) are never read. Generate every row's list with:

```bash
python -I scripts/re/ot_components.py --items --json data/item-types.json
```

`scripts/dev/extract-data.ps1` runs it (entry `item-types`; a change to the output bumps the entry's version).

| Type | Components the reader reaches |
|---|---|
| Wand1 (any weapon) | Base, LocalStats, Mods, AttributeRequirements, Weapon, Quality, Sockets |
| FlaskLife1 / FlaskMana1 | Base, Quality, LocalStats, Charges, Mods, Usable, Flask |
| Fireball / Arcane Surge (gems) | Base, SkillGem, Quality |
| Glyph1 (quest item) | Base, Quest |
| CurrencyIdentification | Base, Usable, Stack |

## 2. The item data

**Issue #75 evidence scope:** the defence, requirement and flask native captures and earlier test counts below
belong to the original LocalExile revisions. Standard/Ruthless comparisons describe that source checkout, not
game-mode support or a fresh client run on this branch; source `artifacts/issue75-completion/` evidence remains in
LocalExile.

Write `0x1421f2b40` → `0x1421f2980`, read `0x1421f2c30` → `0x1421f2d00`. Wrapped in a **u16 big-endian length**; inside,
everything is little-endian (memcpy):

```
u32  type hash (BaseItemTypes HASH32)
u16  flags            bit 0 → +0x28, 1 → +0x29, 2 → +0x2a, 3 → +0x2b, 4 the ctor 0x1421f2880, 5 → +0x2d, 6 → +0x2c,
                      7 → +0x2e, 8 → +0x2f; bit 9 → u64 follows (Item.HeaderFlags)
...  each component's data, in the type's order: vtable slot 5 (+0x28) reads, slot 4 (+0x20) writes
u16  only for the four type hashes in 0x1421f2800 (0x192c7aab, 0x365f206a, 0x503da850, 0x9aff2df6)
```

The header flags the client acts on: bit 1 (`+0x29`) keeps the item out of every inventory but InventoryIdKey 0 and
0x41 (main and the Allflame capsule's), and 0x41 takes only items with it (`0x141d65f80`); with bit 1, bit 2 (`+0x2a`)
shows the tooltip's second marker, the Deepwater contraband symbol (`0x140c998a0`); bit 3 (`+0x2b`) is refused in every
inventory. The Allflame's Dredge items carry 0x0006.

Item component vtables (slot 4 write / slot 5 read). The ones with a bare `ret` (`0x1400f1180`) carry nothing:

| Component | Vtable | Read | Data |
|---|---|---|---|
| Base | `0x1435eabe0` | `0x1421ed330` | u16 ItemVisualIdentity **HASH16** (unknown → "Attempt to set visual identity to NULL"), u8 +0xc0, u8 +0xc7 flags, u16 flags (low bit0 → u8, bit1 flavour text u16, bit2 wide string, bit3 u32, bit4 wide string, bit5 u8 n × (u32, i32), bit6 nested item, bit7 u8 n × (u32 item type, compact); high bits 0-2 → +0xc4, bit4 → 2 × u32), u8 +0xc6 the influences (§2f) |
| Mods | `0x1435ea350` | `0x1421e6050` | u8 +0x2b8 (item level), u8 +0x2bc (the level requirement, kept as sent: §2d), u16 flags (§2f: bit1 mirrored, bit2 split, bit4 relic, bit5 synthesised, bit6 incubator u16 u16 u8 and then bit4's u8, bit7 → 0x1c8 record `0x1424bdb90`), base magic properties `0x142208700` (rarity, identified, mod lists: §2a), u8, u8 |
| Quality | `0x143645898` | `0x1424b5720` | u8 |
| NecropolisCorpse | `0x143647a60` | `0x1424fed20` | u16 MonsterVarieties HASH16, u8 level, u8 crafting mod key |
| SentinelDrone | `0x143645350` | `0x1424ae640` | Sentinel items (component 163). u8 +0x20, the charges spent: the tooltip shows the Sentinel's charges minus it, and at its maximum the deploy button refuses with "Sentinel has no Charge" (seen live 2026-12-15). Write `0x1424ae600`. The server sends it from the item's ContentData `SentinelDrone` (hex) |
| CocoonedItem | `0x143645e80` | `0x1424c9ce0` | Enshrouded items (3.29 Legion), component type 0xae. u8 +0x18, u8 +0x19, u32 +0x1c, u32 +0x20, u32 a Words key (looked up in Words.dat's u32 map at +0x78; the row kept at +0x28 is the "Original Unique" name, ClientStrings `CocoonedItemOriginalUnique`), u32 +0x24, u16 an ItemVisualIdentity key (map at +0x60; kept at +0x38). Write `0x1424c9bd0` sends the same order. Read off the tooltip with probe values (robot, 2026-12-08): u8 +0x19 the Variant Rarity ("{0}/3 Variant Rarity"), u32 +0x1c the Variants Tested needed, u32 +0x20 the Variants Tested in hundredths (100000000 shows "1,000,000/9" and a full bar); u8 +0x18 and u32 +0x24 change nothing shown. The server sends it from the item's ContentData `CocoonedItem` |
| DeepwaterChart | | `0x1424bbe90` | u8 +0x30 the Area Level (tooltip, icon "L"), u8 +0x31 the rotation (quarter turns of the room's connection mask, the DeepwaterPlugin cell orientation `0x141fbeda0`; the component copy does not copy it), u8 +0x20 a DeepwaterRooms row, the chart's room (its name in the tooltip); a row past the end (`0xff`) crashes the client when it draws the chart |
| Charges | `0x1436445f8` | `0x1424a3f80` | signed compact (`0x141e4c7e0`) |
| Stack | `0x14363f6e8` | `0x1423fb5f0` | u16 stack size (§4a) |
| SkillGem | `0x143641ec0` | `0x1424755d0` | i32 experience (-1: one level over the cap), u32 +0x3c the variant, u8 +0x10 flags (bit 2: level locked), u16 +0x40 |
| Sockets | `0x1435ea420` | `0x1421e9790` | u8 = bit0/bit1 (special: nothing more) \| socket count << 2 \| link group count << 5; per socket u8 colour << 1 \| has gem, then the gem's item data **without** the length prefix; then a u8 per link group (its socket count). Colours: 1 red, 2 green, 3 blue, 4 white (all seen live 2026-10-26) |
| Transformed | — | — | original item's unframed payload; u32 hash 0 represents an omitted original |
| Armour | `0x143645930` | `0x1424b6a90` | u8 shared roll 0..31 (stored at +0x28); 32 (0x20) is a special minimum-base flag, which also sets +0x2a |
| MapKey | `0x1436457f8` | `0x1424b5290` | u8 flags: bit0 → u32, bit1 → u16, bit2 → u8; zeros carry no override, so a generic `MapKeyTierN` base supplies its tier |
| HeistBlueprint | — | `0x1424afe90` | u32 seed, u8 area level (+0x1c), u8 format (native constructor default 1), u8 wing count << 1 / confirmed bit0; wing records below |
| LocalStats, AttributeRequirements, Weapon, Usable, Flask, Quest, Shield, RenderItem | `0x143645740`, `0x1435ea600` … | `ret` | nothing |

The blueprint wing reader `0x1424c1bb0` takes a u8 job count << 1 / revealed bit0, then (u8 HeistJobs row, u8 level)
per job, u8 crew count and one HeistNPCs row per crew slot (0xff: unassigned), then u8 room count and one packed
u8 HeistChestRewardTypes row << 1 / revealed bit0 per room.
Escape routes are room row 0 and carry the same reveal bit.
For ordinary contracts, `0x141f430c0` skips reward rows whose mode at +0x50 (`__col11`) is 2 in Standard or
1 in Ruthless before rolling by weight. Blueprints carry explicit rooms. The server applies that filter when
rolling new rooms and retains the supplied rows on reveal and reload. Reward models can require a different
job from the room door. Prefer an exact model on an eligible signed
job, testing the door job first and then the remaining jobs in wing order. Use a generic model only as fallback.
The native writer `0x1424c2140` reproduces this layout. Each in-memory wing is 0x50 bytes.

The first click on a Grand Heist target sets `HeistRewardDisplay.OpenAttempts` to 1. A rebuilt case
needs that count and the original item. The second click reserves the target for the leader and starts
lockdown unless a crew bonus prevents the alarm. Each player's chest items become secure separately
at the ladder. Claiming the target and collecting it on escape are separate steps.

Minimal item the server sends: flags 0, Base with only the visual identity, Mods identified and normal with no mods.

**Base defences:** an `ArmourTypes.dat` row is keyed by `BaseItemTypesKey` (the BaseItemTypes row) and gives
`ArmourMin`/`ArmourMax`, `EvasionMin`/`EvasionMax` and `EnergyShieldMin`/`EnergyShieldMax`.
`Item.DefenceBaseRoll` stores the Armour component's raw byte, shared by all three defences.
Ordinary values 0 through 31 select `round(minimum + (maximum - minimum) * roll / 31)`.
The interpolated base rounds halfway up before local modifiers, separately from the final item rounding.
Raw wire value 32 sets the native special flag and uses minimum bases; it is not a maximum roll.
The flag hides tooltip defences (`0x1416da9e7`, `ItemViewDefencesNotShown`) but does not prevent Sacred Orb use.
It survives wire/save round trips but is never generated for ordinary new items.
Values above 32 are refused by the server model instead of silently aliasing another roll.
The native derived byte at Armour `+0x29` is a display percentile, not an independent saved roll.
Reader/writer: `0x1424b6a90` / `0x1424b6a30`; base getters: `0x1424b6360`, `0x1424b63e0`, `0x1424b6460`.

Fresh armour items from `ItemCatalog.Create` sample a uniform ordinary roll once.
This is the local server's generation policy; the official server's distribution has not been measured.
Drops, rewards, vendor stock and development items share that factory.
Saving, loading, moving, socketing and affix changes preserve the existing roll.
Sacred Orbs deliberately reroll it through the normal currency path described below.
Legacy saved items missing the field keep their original zero/minimum base; loading never draws a fresh base roll.
`/base_defence [0 to 31]` shows or sets the held armour item's roll for development checks.
`EquippedBaseDefences` counts active body armour, helmets, gloves, boots and the active offhand shield.
An item disabled by requirements contributes nothing; the inactive weapon set and backpack contribute nothing.

For armour, evasion and ES, each item contributes
`round((rolled base + local flat) * (1 + local increases / 100) * (1 + effective quality / 100))`.
The native final getter multiplies single-precision increase and quality factors first, then the integer base plus
flat values, adds `0.5f` and truncates (`0x1424b6051` through `0x1424b6085` for ES). Binary32 boundaries matter:
`150 * (1f + 137 * 0.01f)` produces a displayed 355; decimal halfway-up rounding produces 356. The result is
resolved per item before equipment sums or character-wide increases.
The reference is Path of Building commit `16de4b82d57f1c0de6eb40f37143c32d4da36a02`,
[Item.lua](https://github.com/PathOfBuildingCommunity/PathOfBuilding/blob/16de4b8/src/Classes/Item.lua#L2345)
and [Common.lua](https://github.com/PathOfBuildingCommunity/PathOfBuilding/blob/16de4b8/src/Modules/Common.lua#L709).
Flat local stats are `local_base_physical_damage_reduction_rating` and `local_base_evasion_rating`.
Evasion also counts `local_evasion_rating_and_energy_shield`.
Typed local increases add to the applicable armour/evasion, armour/ES, evasion/ES and triple-defence increases once.
Effective quality is the saved Quality byte plus `local_item_quality_+`.
`local_quality_does_not_increase_defences` suppresses this multiplier; maximum-quality modifiers do not add quality.
The Harvest quality enchantments that do so (and `local_quality_does_not_increase_physical_damage` on weapons) grant
their `local_*_per_N%_quality` stat instead, in whole steps of effective quality, rounded down; quality above 20%
counts (local rule: unpublished). The client's wording decides where each goes: the weapon "has" attack speed, critical
strike chance and range (local to it); it "Grants" accuracy, elemental damage and Area of Effect, and body armour
attributes, life, mana and resistances, to the character (`QualityReplacement`, through `IGameLogic.ItemDerivedValues`).
Global item/passive/aura modifiers and Iron Reflexes continue through the shared character-pool calculation afterward.
Equipment changes and quality currency on worn items refresh those pools and send the resulting panel stats.
ES uses that same final half-up rounding instead of truncating between local increases and quality.
`ItemDefences.Calculate` supplies the shared local item values to equipment.
`local_no_energy_shield` and `local_unique_tabula_rasa_no_requirement_or_energy_shield` force this item's ES to zero,
overriding its base, flat/increased mods and quality without removing armour, evasion or another item's ES.
The native ES getter `0x1424b5f00` tests these flags before the base, flat modifiers, increases or quality.
Supported equipment ES-to-Life conversion and conditional ES increases are described in §2c.
Sacred Orbs reroll the saved shared base roll through the currency handler (see "Sacred Orb" in §4).

**Body armour only:** body-only ES increases add only to the body's own global increase bucket. The Body Armour
doubling also covers Iron Reflexes' converted body evasion, and the no-body-Armour flag removes those sources while
keeping ordinary evasion and ES.

**Shield-specific character increases:** retain the active shield's final local AR/EV/ES as separate inputs.
`shield_armour_+%` (24) increases all three shield defences despite its name.
Typed shield increases are `shield_physical_damage_reduction_rating_+%` (495),
`shield_evasion_rating_+%` (496) and `shield_maximum_energy_shield_+%` (492).
These add to the applicable global increase bucket on the shield contribution only, before global more multipliers.
They do not change item tooltips, other equipment, independent flat defences or ES converted into Life.
`combined_shield_defences_+%` (9865) is a derived stat, not a second additive source for stat 24.
The native combined calculators are `0x14272b800`, `0x142736230`, `0x14272e980` and `0x142536250`.
Iron Reflexes applies both typed shield armour/evasion increases to converted shield evasion, counting stat 24 once.
`minions_get_shield_stats_instead_of_you` and `gain_no_defences_from_equipped_shield` remove the shield's local
contribution from player pools as well as ES-to-Life conversion.
Full minion redirection of other shield modifiers and Devotion-dependent shield scaling remain separate mechanics.
Fractional contributions survive slot scaling and Iron Reflexes until one final half-up round for each rating.
Native final rounding is at `0x142739a97` (AR), `0x14273114b` (EV) and `0x142533297` (ES).
The ES path calls signed rounding helper `0x14251a3c0`; it no longer truncates an ordinary final pool.

Variable-base native checks verified Plate Vest rolls 0, 8, 16 and 31 as 19, 21, 23 and 27 armour.
Raw 32 arrived as stored roll zero with special flag one and minimum armour 19, including after relog.
Changing back to an ordinary roll cleared that native flag; ordinary roll 31 also survived relog unchanged.
With roll 16, 50% local increase and 20 quality, native tooltips showed Plate Vest armour 41,
Rawhide Gloves evasion 29 and Simple Robe ES 31.
The character received those contributions through the same pools, including after quality crafting and relog.
Newly created items had different ordinary rolls, while moving and crafting retained their saved rolls.

Native checks used an isolated level-20 Duelist with 23 Dexterity and no other equipment or passives.
A Scale Vest with +10 local armour/evasion and 26% local increased armour/evasion showed 47/47 before quality.
Twenty Armourer's Scraps on the worn vest raised its saved quality to 20 and its native tooltip to 56/56.
The Defence panel and server pools updated to 56 armour and 73 evasion, including the character's base and Dexterity.
Adding `local_item_quality_+` 10 kept the saved byte at 20 and showed 30% quality and 61/61 in the native tooltip.
The alternate-quality prohibition removed only quality's defence multiplier; removing mods and unequipping cleared
their respective contributions.
A modified shield contributed 18 armour only in the active set; the native weapon-swap key restored it from zero.
With 56 armour, a 100-point physical test hit dealt 90 damage after the existing 10% armour reduction.
Automated tests also cover global modifiers, disabled equipment, Iron Reflexes, per-item rounding and large totals.

The Mods reader `0x1421e6050` ends with two unconditional bytes: Memory Strands
(item Mods `+0x2db`, tooltip `0x14241a4c0`, ClientStrings key 7785) and Intangibility
(`+0x2dc`; currency eligibility `0x141f92070` returns ClientStrings key 8421 when it is zero).
These are item properties, not Stats.dat modifiers; save and replay them separately.
ObjectMagicProperties bit 9 carries both the AlternateQualityTypes row and its quality amount
(`0x142208798` / `0x1422087ae`, stored at `+0x1c0` / `+0x1d0`), including catalysts.

## 2a. Mods: rarity and mod lists

The Mods component's base magic properties are ObjectMagicProperties, read by `0x142208700` (decompiled:
`Tools/re/out/omp.c`). Code: `MagicProperties.cs` (also a monster's, [14](14-monster-packs.md) §5), Mods.dat in the
Gateway's `ModCatalog.cs`.

```
u16  flags   bits 0-2 rarity (0 normal, 1 magic, 2 rare, 3 unique), bit 3 identified,
             one bit per mod list (below), bit 7 custom name, bit 8 Words.dat name, bit 9 alternate quality
u8           (+0x7a, the fractured explicit count; 0 on monsters)
bit 9:  u8 AlternateQualityTypes row, u8
bit 4:  implicit list      bit 6: enchant list      bit 10: scourge list      bit 11: hidden list
identified only:
  bit 7: u32 length + UTF-16 name, else bit 8: u8 n × u32 Words.dat HASH32 (a rare name: prefix, suffix)
  bit 5: explicit list
```

A list is u8 count + mods. A mod (`0x142436e50`): **u16 Mods.dat HASH16**, then one signed compact value
(`0x141e4c7e0`) per stat of the row. The client counts the stats itself (`0x1424371e0`, StatsKey1..8 up to the first
empty one; no Mods.dat row has a gap), so the count must match. An unknown hash throws "Deserialised a mod that we don't
recognise". After reading, `0x142205d50` adds the "magic" / "rare" tag and gives each list to `0x142206280` with its
kind (implicit 1, explicit 2, enchant 3, scourge and hidden without one).

Indexed descriptions, cases `0x27`, `0x28`, `0x3a`, look up the stat value by
`Index` in `IndexableSupportGems`, `IndexableNonActiveSupportGems`, `IndexableSkillGems`, respectively.
These are not row offsets: `RandomSkillUnique__1` carries `[level, skill index]`,
`RandomSupportUnique__1`/`__2` carry `[support index, level]`, and `UniquePearlSupportOne`/`Two` carry
`[slot, non-active support index, level]` (slots 1 helmet, 2 gloves, 3 boots, 4 passive-tree skills).
The skill description selects `Name1` normally, `Name2` when its format flags include bit 3.
PoB aggregates the socket penalties of Domain 42 Deepwater tattoos; each native mod retains its own `-1` and
companion stat, so a combined `-2` line must not become one arbitrary socket-penalty mod.
Energy Blade's `StormBladeOneHand`/`StormBladeTwoHand` bases include `Transformed`.
The original uses an unframed ordinary item payload. An unknown type hash is null after four bytes;
live Energy Blade imports accepted hash 0 here.
Downloaded ninja snapshots retain its computed `StormBladeImplicitLocalLightningDamage_1` values and socket indexes;
PoB's generated weapon text omits that damage and the original sword.
Restore the transformed snapshot from matching native data; an absent original cannot reconstruct the pre-buff sword.

What the tooltip shows (live, 2026-10-20, an Iron Ring with `/item_mod <list> IncreasedLife1`): implicit under the
properties, enchant above the implicits, explicit below a separator, scourge as orange lines among the explicits
(Hellscape), hidden not at all. Magic items get their name from the affixes (Healthy Iron Ring); a rare item shows its
two Words.dat words above the base name (Corruption Gyre / Iron Ring; verified 2026-10-20 that the key is HASH32), or the
base name without them. Unidentified items show "Unidentified" and their implicits. The enchant list also reaches
the client before identification (§2f).

New items roll their BaseItemTypes `Implicit_ModsKeys` (Driftwood Wand: `SpellDamageOnWeaponImplicitWand1`, 8-12%).
Saves keep rarity, identified and each mod by Mods.dat Id, list and values; an item saved before mods gets its type's
implicits again. Dev commands on the held item: `/item_mod [implicit|explicit|enchant|scourge|hidden] <Mods row, Id or part>
[values…]` (missing values rolled, the list defaults from GenerationType), `/item_mod set [list] <mod> [values…]` (replaces
an existing mod's roll and keeps the item's other mods), `/item_mod clear [list]`, `/item_mods`,
`/rarity <normal|magic|rare|unique> [unid]`.

## 2b. Rolling magic and rare items

### Essence crafting (2026-10-25)

`EssenceCrafting.cs` reads the existing the `Essences` table: BaseItemTypesKey identifies
the consumed currency, and each equipment-class ModsKey resolves the exact guaranteed
Mods.dat row. Quivers use Display_Quiver_ModsKey (there is no separate Quiver_ModsKey in
this schema); Rune Daggers use Dagger, Warstaves use Staff, and thrusting swords use
OneHandThrustingSword. All 105 craftable essences are included, including the four tier-8
essences and tier-0 Essence of Desolation. Remnant of Corruption has no equipment mods
and is deliberately not handled as item crafting currency.

Normal equipment becomes identified rare. Tiers 5–8 and Desolation can also reforge rare
equipment; magic, unique, corrupted, mirrored, incompatible classes/domains and the four
standard metamods are refused without consuming currency. The guaranteed mod bypasses
ordinary spawn weights and item-level requirements. Random affixes retain their normal
base/tag weights and use min(item level, ItemLevelRestriction), when a restriction is set;
the item's actual level stays unchanged. This is a cap on random properties, not a maximum
target item level. Desolation's cap is 15 in this client's table.

`ItemRolls.Roll` inserts the guaranteed affix before filling remaining prefix/suffix slots.
Family conflicts are excluded, the usual three-prefix/three-suffix limits apply, fractured
mods keep their values and positions, and a conflicting fracture refuses the craft. Existing
implicit/enchant mods, sockets, gems, links and quality remain. The random affix-count
distribution is the existing server distribution documented below, not a newly verified
official distribution. Conditional combat effects still depend on the server's implementation
of the corresponding stats; this change supplies their exact item modifiers.

UseItemOn dispatches essences through the existing 0x71 / Shift 0x72 currency path,
including currency in the Essence stash tab, item targets in stash/inventory, atomic saves,
one-unit consumption and 0xbf item replacement. Failures never consume a stack unit.
`GameDataFiles.Tables` lists the Essences table and warns when client.db lacks it.

Tests exercise every essence across supported equipment classes at item levels 1 and 100,
raw-table class mappings, value ranges, random-mod caps, rarity/protection restrictions,
fractures/metamods and repeated use directly from the Essence tab. Real-client application
awaits the user's test after Gateway restart.

References: [PoEDB essences](https://poedb.tw/us/Essence),
[Desolation](https://poedb.tw/us/Essence_of_Desolation),
[PoE Wiki mechanics](https://www.poewiki.net/wiki/Essence). Prefer this client's extracted
rows over later website data when modifier values differ by game version.

### Ordinary random affixes

`ItemRolls.cs`. An affix can roll when its Mods.dat row has the base's BaseItemTypes **ModDomain** (1 items, flasks
their own), GenerationType 1 (prefix) or 2 (suffix), Level at most the item level, is not essence-only, is not a
battle royale row (Id containing `Royale`: `ModCatalog` gives those no spawn weights), and has a
weight above 0 for the item's **tags**: the first of its SpawnWeight tags the item has gives the weight, the first
matching GenerationWeight tag multiplies it by weight / 100. An item's tags are the `tag = "…"` lines of the Base
sections along its `.it` chain (`ot_components.py --items` writes them to `data/item-types.json` as `tags`)
plus the row's own TagsKeys: Driftwood Wand → default, weapon, onehand, wand, ranged, one_hand_weapon,
wand_can_roll_caster_modifiers.

Each affix is drawn by weight from all allowed mods (prefixes and suffixes compete), skipping mods that share a
ModFamily with one already chosen. Magic: 1-2 affixes, at most one prefix and one suffix. Rare: 4 (7/12), 5 (4/12) or
6 (1/12) affixes, at most three of each, and a name: one word from Words.dat list 1 (prefixes) and one from list 2
(suffixes, with a leading space), drawn by the same tag weights. Values are rolled uniformly in each stat's range.
The rare caps are `system_settings` (`rare_max_prefixes`/`rare_max_suffixes`, and the jewel pair): lowering a cap
reduces the count to the caps' sum, and raising the sum above six adds the excess to the count (4/4 gives 6-8).
These counts and chances are our own; the game's are not known.

Drops: equipment from a normal / magic / rare / unique monster is magic 25 / 35 / 40 / 30% and rare 5 / 10 / 25 / 50%
of the time, at the monster's level as item level, and drops **unidentified**. Dev: `/item <type> [count] magic|rare`
(at the character's level), `/roll <magic|rare> [item level]` on the held item.

**Identifying** (C→S 0x71, §4): right-click a Scroll of Wisdom, then click an unidentified item. The server marks it
identified, sends it again (its explicit list and name) and takes one scroll from the stack; an identified target
changes nothing. Nessa's **Identify Items** identifies the whole main inventory for free ([17](17-npcs.md) §3).

## 2c. Mods on the character

`ItemModStats.cs`. The items in the worn equipment rows (Inventories.dat rows 1-10: body armour, the first weapon set,
helmet, amulet, rings, gloves, boots and belt, and row 102 Ring3, the third ring slot the client shows while The Unseen
Hand's `enable_ring_slot_3` stat is set; not the second weapon set or the flasks) count, with every mod list. The
client does not let the player equip an unidentified item, so only identified items reach these rows. A stat that
Stats.dat marks **IsLocal** belongs to its item; every other stat is the character's: it is added to the allocated
passives' stats (`CharacterStatSources`), so it reaches the pools (`PassiveBonus` → `CharacterStats.For`: life, mana,
attributes, resistances, block, suppression, speeds, crit, accuracy …) and the stats the client shows (0x1b3), the same
way a passive's would. They are sent again when equipment changes (`SendEquipment`).

Two historical stat names are misleading: Malachai's Vision's collection-gated ES and Mana `recharge_rate_per_minute`
rows describe flat regeneration, not recharge speed. Replica Mistwall's `spell_block_is_maximum` row retains the
unscalable value 75, but means the current maximum spell-block chance, including changes to that maximum.

Heist magnitude enchantments travel in the enchant list alongside the original explicit rolls.
The native item tooltip scales eligible explicit values from those rolls.
[#565](https://github.com/LocalExile/LocalExile/issues/565)

Local mods on the active main hand (row 2 after weapon-set swapping) change the weapon profile through the shared
`ItemWeaponStats` calculator (also used by `ItemWeapons`): `local_physical_damage_+%`,
`local_minimum/maximum_added_physical_damage` and item quality on the weapon's physical damage (quality is a separate
× (1 + quality/100) multiplier after the local increases, the post-3.25 rule; it does not touch the elemental/chaos
added damage), `local_attack_speed_+%` on the attack rate (like a more, before the global increases),
`local_critical_strike_chance_+%` on the WeaponTypes base critical chance, `local_accuracy_rating` as flat accuracy,
and the local added elemental/chaos damage (`local_minimum/maximum_added_fire/cold/lightning/chaos_damage`, the
elemental ones raised by `local_elemental_damage_+%` and `local_attacks_with_this_weapon_elemental_damage_+%`) in every
hit the weapon makes. The armour, evasion and energy shield side is in "Base defences" above. Verified live 2026-10-20:
+20 maximum Life, +30% fire resistance and +25 strength on a ring, a local attack speed mod on the wand, and spell
damage on the wand raising Fireball's damage (11-skills.md §9).

**Supported special defence rules:** `Program.Equipment.ConvertEquipmentEnergyShield` converts active armour items'
final local ES into base Life before character-wide Life increases.
`gain_maximum_life_instead_of_maximum_es_from_armour` selects 100% and takes precedence over
`gain_maximum_life_instead_of_maximum_es_from_armour_at_x%_of_the_value`.
Each item's percentage contribution truncates separately before summing (native consumer `0x14252a660`).
Conversion removes all equipment ES even when the Life gained is only a percentage of its value.
Independent global and aura ES remains ES; global ES increases do not scale the converted Life.
Shields excluded from the player's defences also contribute no converted Life.
Inactive equipment and backpack items contribute neither ES nor converted Life.

`local_maximum_energy_shield_+%_if_item_corrupted` adds to the character-wide ES increase bucket only while its active
source item is corrupted (`ItemModStats.Global`, matching PoB's item-condition modifier handling).
It does not change the local tooltip value or increase converted Life.
The hidden zero-ES modifier above also removes attribute requirements during equipment activation, as does
`local_no_attribute_requirements`; both retain the level requirement (§2d).
Automated tests cover these rules, source clearing, active shields and inactive equipment.
Historical native controls recorded at `0bae37a` verified 49 + 13 + 7 local ES becoming 69 base Life at 100% and 33
at 50%, together with independent ES, global Life scaling and shield swaps.
Controls recorded at `c9060e4` kept the corrupted robe's tooltip at 49 ES and converted Life at 1,314 while independent
ES increased from 206 to 216.
These are historical feature checks; the merged branch still needs fresh real-client validation.
Other unique and conditional defence mechanics remain separate work (#60).

### Item modifier effect

The item-local increased-effect stats scale the item's own explicit modifiers: every explicit one
(`local_explicit_mod_effect_+%`: Simplex and Focused Amulets 100%, Subsume the Source 120–240%) or one side only
(`local_prefix_mod_effect_+%` / `local_suffix_mod_effect_+%`: the Cogwork, Geodesic, Composite, Manifold, Ratcheting
and Helical Rings, 25% or 50%). Implicits, enchants and the effect stats themselves stay raw, and values round down
like The Adorned's jewel effect. The same implicits' `local_maximum_prefixes_allowed_+` and
`local_maximum_suffixes_allowed_+` move the rare affix caps for currency and bench crafting (Composite 6/0, Manifold
4/1, Simplex 1/2, Helical 1/4 …) (`ItemModStats.cs`, `ItemRolls.cs`, `BenchCrafting.cs`, `ItemWeaponStats.cs`).
Not modelled: the weapon-tree damage-category effect stats (Mods.dat has no damage-type tags), unveiled and tincture
effect, and the per-socketed-abyss-jewel variant.

## 2d. Requirements and inactive items

**Attribute requirements are computed by the client from the item type and the mods; the level requirement is sent.**

- **Attributes** (`0x1424ad860`, per attribute, read by the equip check `0x1402ceb80`): the type's
  AttributeRequirements value plus the item's flat requirement stats (`local_strength_and_intelligence_requirement_+` …),
  × (100 + `local_attribute_requirements_+%` + the attribute's own %) / 100, at least 0;
  `local_no_attribute_requirements` and `local_unique_tabula_rasa_no_requirement_or_energy_shield` make it 0. The check
  compares it × (100 + the player's `global_item_attribute_requirements_+%`) / 100 with
  `virtual_*_for_requirements`, and the client refuses the move itself.
- **Level** (Mods component +0x2bc). **This one is sent:** the Mods reader `0x1421e6050` stores the byte it receives,
  and the client only recomputes it (`0x1421e6d40`) when an item's mods change on its side (crafting paths
  `0x1421e6f70`, `0x1421e6a40` …). The tooltip shows that byte, and the client's use check `0x1421f33c0` refuses an
  item when it is above the player's level (Player +0x1ac, derived from the experience). With 0 (as we used to send)
  nothing shows and nothing is checked. The client's formula, which the Gateway uses (`ItemModStats.LevelRequirement`,
  sent through `Item.LevelRequirementOf`): 0 for types with the flag at type data +0xcb; else
  `local_level_requirement_override` if non-zero; else max(the type's level, Mods.dat Level × 4 / 5 for every mod in all
  five lists) + `local_level_requirement_+`, at least 0. Gems send 0: their requirement comes from the SkillGem
  component (`0x142476ac0` for the level, `0x142476710` per attribute; [19](19-gems.md) §2). The server also refuses
  0x2a / 0x4a into equipment rows below it (`LevelTooLow`).

**Inactive items** (`ItemModStats.Inactive`): a worn item whose requirements stop being met (an attribute item taken
off, a lower level) stays on but does nothing: no mod stats, no local weapon mods, no gem skills (their skill ids are
kept). After each change, items that fall short are switched off one at a time, counting the attributes of every
active item including their own, until all active items are satisfied; an inactive item comes back when the character
and the other active items meet its requirement without its own attributes.
Requirements use the complete class/passive/active-equipment flat bucket scaled by the generic attribute increases.
An inactive item's own flat and increased attributes are excluded when testing whether it can return.
An active item may retain its own flat and increased attributes under the existing staged client policy.
Each activation/removal step recomputes final attributes through `AttributeModifiers`;
no final value becomes a raw source.
Weapon swaps count only the hands' current rows, and raw attribute development overrides replace their own source key.
Calculated zero attributes remain zero in the panel and requirement stats, including after pool record clones.
Automated activation, retention, cascading removal, source clearing and swap checks pass.
Historical controls at `60044ad` reduce and restore a Marauder's attributes while a Plate Vest remains equipped.
Its 19 Armour disappears below the raw 12-Strength requirement and returns when the requirement is met again.
Native all-zero requirement values, source clearing and relog are also verified.
Own-item percentage retention, cascading equipment and weapon-set combinations retain automated coverage.
See [attribute calculation and rounding model](11-skills.md#4-the-default-attack).

Each recount resolves the whole class/passive/active-item flat bucket with the matching typed and all-attribute
percentage increases. Pools and equipment qualification call the same `CharacterStats.ResolveAttributes`; rounding
an individual item's contribution first would change activation thresholds. The old tuple-based solver overload
remains available, while production uses a pure whole-active-set callback. The existing bounded reactivation then
one-at-a-time deactivation phases are retained. Signed circular dependencies can oscillate between evaluations;
their official policy remains unverified, and no fixed-point or stabilization rule is invented here.

A socketed gem's unmet requirement raises its item's requirements (`EquipmentStatSources`, `SocketedGemRequirements`,
[19](19-gems.md)): the item goes inactive with every gem in it, as a worn item the character is too low for does, and
a use that still arrives is refused (`GemRequirementsUnmet`/`GemDisabled`). Gem admission reads the completed pool
attributes and explicit `virtual_*_for_requirements` overrides. An inactive host contributes no mods or usable gem skills.
An inactive main-hand weapon is absent for attacks and weapon-shape conditions: the default attack uses the class's
unarmed hit (`WeaponFor`) and the shape passives read as unarmed (`WeaponProfileFor`).

Open: the client still draws an inactive item on the character (a red wand stays in hand), and the server leaves it
where it is. Historical gem-requirement checks also disabled the host; that behavior is superseded by the individual
gem gate. Seventeen isolated controls in each of Standard and Ruthless verify percentage-driven item activation,
deactivation/recovery and active weapon-set persistence after relog. Normal Fireball input succeeds at Intelligence
68, is refused at 62 against its 67 requirement, and succeeds after recovery, while the qualified Plate Vest retains
19 Armour. These controls use actual native mod identities on isolated supplied items; unique acquisition and
signed circular-dependency policy remain unverified. See [19](19-gems.md), Requirements.

**Stale stats:** S→C 0x1b3 only sets the stats it lists, so every full player stats send also sends 0 for each stat
sent before that is gone now (`PlayerStatsWithCleared`).

## 2e. Unique items and Mageblood

The client data has a unique's name (`Words` wordlist 6) and its artwork (`ItemVisualIdentity`, linked to the word by
`UniqueStashLayout`), but **no table maps a unique name to its mods**: unique mods are ordinary Mods.dat rows with
GenerationType 3 and an empty Name. The server therefore keeps each unique's mod list (`UniqueCatalog`): base type,
the mod rows and their value ranges. Mageblood and Crown of Eyes are curated from poedb for 3.29; the others are
generated by `python scripts/re/unique_items.py --pob <Path of Building folder>` from `src/Export/Uniques/*.lua`.
The generator takes the variants PoB shows by default: `Selected Variant` and each alternate slot's `Selected Alt
Variant`, else the last variant, the current one when the variants are eras (Tombfist is Current plus one choice per
slot). The base is that variant's line, else the newest line, as a unique's base can differ per variant (Tulfall's is
an Opal Wand now). Same-name bases (Two-Stone Ring, the quivers) are told apart by their implicits, then by DropLevel.
The export ties an implicit to any row with that text, often an old base's, so a unique keeps its base's implicits
unless a line names a unique's own row, the base has none, or the implicit is Eldritch; `Definition.Implicits` replaces
them on 9 uniques. `Definition.Ranges` holds a roll that differs from the Mods.dat row, per list since a mod can be in
both, and the generator's `STALE_ROLLS` drops the export's rolls where the row and poedb agree against it.
Divine and Blessed Orbs reroll in these ranges (`UniqueCatalog.RollsOf`), and a range in world.db's `mod_stat_overrides` wins
over them. `Definition.Fractured` counts the fractured explicits, which come first (6 uniques).
It writes no item level: a definition uses 86, and drops use their own. Item text the export has instead of a mod id
resolves through `ModTextMap.lua` when a unique mod's roll fits; the rest is left out and listed by the run (the
timeless jewels and Pure Talent, which have their own code, and about 25 lines of other uniques).
The seed was compared with poedb's item cards on 2026-10-31. What is left is on the roadmap.
Uniques without a `Words` wordlist 6 row are left out, since nothing could name them on the client, and so is
Disintegrator, whose Maelstrom Staff the client does not have.
The name match goes through `UniqueCatalog.NameKey`: Words writes some apostrophes otherwise and spells three names its
own way, and drop weights use the same key.
`/item <unique name>` creates it with the
name words and artwork, unique rarity and the fixed mods; a base type's implicits are rolled as usual unless the
unique has its own (for Mageblood the Heavy Belt's +25-35 Strength). A unique's alternate-art row in `UniqueStashLayout` is not its art. Checked live 2026-10-26: the client shows the Mageblood name, unique art
and full tooltip. Chancing and most uniques' own mechanics remain open (#60).
The six unique Heist contracts are each rogue's last quest contract on that rogue's repeatable contract base; the
base's `HeistQuestContracts` row fixes the target, job, job level and crew (`ItemCatalog.WithQuestContract`, a
`HeistContracts` AreaLevel of 0 taking the item level, or the drop level when higher). `ItemCatalog.Create` gives every
contract its data, so `/item` creates any contract: a quest base its fixed contract, a regular base (its `HeistAreas`
`Contract_BaseItemTypesKey`) an unsigned one at its drop level with an equally likely job, tier and target (cache drops
roll their own with the Atlas's weights).

**Utility flask orb enchantments** (`FlaskEnchantments`, Game's flask handlers): Enkindling and Instilling
use native generation types 21/22, first-match tag weights and effective mod ranges from Mods.dat.
There are 5 Enkindling and 15 enabled Instilling choices; the guard-expired row has zero spawn weight.
They apply to uncorrupted, unmirrored utility flasks, including uniques; life/mana/hybrid flasks and tinctures refuse.
The ordinary 0x71 transaction consumes one sphere only after a valid result, preserving item identity and affixes.
The enchant list and matching old Harvest enchant family are replaced, so the two orb kinds do not stack.

Enkindling's local effect, duration, charges used, maximum charges and charge recovery feed the existing calculations.
Its cannot-gain flag is checked before Standard/Ruthless charge-gain rules, across all existing gain paths.
Instilling queues authoritative events and uses the ordinary paid utility-flask path, including Mageblood/death checks.
Events cover charges reaching full, natural effect expiry, neighbouring flask use, life-flask use, rare/unique hits,
blocks, savage hits losing at least 15% maximum Life, paid Guard/Travel skills and new elemental ailments.
Bleed/Poison condition matching is present, but incoming Bleed/Poison source mechanics do not yet exist.
Guard-expired is excluded from the random pool. There is no fabricated ailment or guard effect implementation.
The existing 250 ms pause-aware flask ticker drains coalesced events outside combat locks; each flask can use once per
event chain, so adjacent-flask loops terminate. Refresh replaces that flask's previous timed effect and buffs.
Natural expiry can reuse the same flask; removing it, death, towns and grace-period suppression cannot start a chain.
Automated checks cover all 20 choices, admission, replacement, roll ranges, charge lock/coefficient inputs and triggers.
Native verification (2026-10-31): both orbs consumed one currency and replaced the enchantment on a Quicksilver Flask.
Removing increased maximum charges clamps stored charges to the new maximum. Enkindling blocked periodic charge gain
throughout the active effect and allowed it after expiry. Hitting a spawned rare monster automatically used the
Instilling-enchanted flask through the normal charge/buff path. Other trigger conditions have automated coverage.
Official mechanic reference: https://www.pathofexile.com/forum/view-thread/3147479 (Major New Content).

**Mageblood's mechanic** (`Game.Mageblood`): while the belt is worn (and its requirements met), the leftmost N (2-4,
from `num_magic_utility_flasks_always_apply`; the Foulborn belt's mutated mod counts from the right instead,
`num_magic_utility_flasks_always_apply_rightmost`) magic utility flasks in the flask bar constantly apply their effects;
life, mana, normal and unique flasks between them are skipped. The
stats are added where a running utility flask's stats are added (pools, the client's stats, phasing), scaled like a use
(the flask's own mods and the character's flask effect/duration), with no charges or timer. Each such flask keeps its
buff on the client with no duration (0x1c1 with the flask-bar cell and without bit 1), put on and taken off by a ticker
(`StepUniqueBeltEffects`, every player tick) when the belt or the bar changes, on entering an area and on death. Magic utility
flasks cannot be used while it is worn: the client enforces the item mod and the server refuses the use as a backstop.
The character's stats are re-sent when the flask bar changes while it is worn (`PlaceItem`, `HeldOntoItem`, `PickUpItem`)
and on equipment changes. Live 2026-10-26: placed flasks applied at once, and a flask key did nothing.
The running effects and the permanent ones are combined before the strongest-per-(effect, stat) pass: a flask that was
already used when the belt went on counts once, not twice, while different effects still stack; the running effects keep
their own duration and stay after the belt is removed.

"Magic Utility Flask Effects cannot be removed" needs no code yet: the server ends a flask effect only at expiry, on
death and when the flask leaves the bar, as the game does, and has no remover (`remove_flask_effects_on_hit_%`,
Nullifier-like monsters) for it to stop. Enkindling/Instilling server logic is described above. How the client draws a
flask buff without a duration has not been seen live.

**Headhunter's mechanic** (`StolenMods`, the UniqueBelts module): killing a rare monster with
`gain_rare_monster_mods_on_kill_ms` on the character adds the stats of the rare's rolled affixes (not its rarity's
`MonsterRare` mods) to the character's stat sources, so pools, speed, damage and the panel read them as they read gear.
By the project's rule, not the mod's 20 s: each different modifier is one stack lasting 60 s, and getting it again resets its
time without counting twice. One `stolen_mods_buff` (BuffDefinitions 269) shows them, with the stack count and the longest
time left, replaced at each change by the same ticker. Death and an area change end them. A stat with no consumer on the
character does nothing. `damage_+%_vs_rare_monsters` scales the rolled hit of melee, area and projectile contacts
(`WithDamageVsRarity`): (100 + global increased + the belt's roll) / (100 + global increased), so the hit's other increases are not in
the sum (slightly above the game's). The loss on an area change is a limit: the game keeps them. Replica Headhunter's
`gain_magic_monster_mods_on_kill_%_chance` (20) steals a magic monster's affixes on that chance into 60 s stacks of their
own, shown with `stolen_mods_buff_experimented` (BuffDefinitions 1653, "Replica Headhunter"), and its
`damage_+%_vs_magic_monsters` scales hits on magic monsters as the rare one does. Both steal on the wearer's own kills
and on their minions', totems', traps' and mines' (`Game.KilledByPlayerOrOwned`), never on a party member's: the wiki's
Headhunter mechanics count those as an exception to "you"; Replica Headhunter is taken to follow it. Such kills reach
`GameEvents.Kill` with `PlayerKill` false, so their kill sites (minion hits, traps and mines, Fire Trap's ground, Arc
totems, totem projectiles) mark the monster first; a Mirage Archer's kills and an ownerless damage-over-time death are
not marked.

**Paradoxica** (`HitRollModifiers.ForWeapon`): `local_double_damage_with_attacks` is weapon-local (Stats `IsWeaponLocal`;
its hand aliases are `base_main_hand_number_of_times_damage_is_doubled` and the off-hand one). Every hit of an attack
made with that weapon doubles, before the triple-damage roll can override it. The server's attack hits are the main
hand's (a shield skill's are the shield's), so a Paradoxica in the off hand doubles nothing: dual-wield swings do not
alternate hands on the server yet.

**Yoke of Suffering** (`ailment_types_apply_damage_taken_+%`, "for each type of Ailment you have inflicted on them"): the
result is a debuff on the enemy, so every source of damage to it gains it (hits and damage over time, a party member's,
minions', unowned). A party shares its monsters, so each wearer's enemy-debuff step keeps the wearer's own value on each
living hostile monster, keyed by its PeerId (`SpawnedMonster.SetSourceValue`); a non-wearer, unequipping or death clears
only that wearer's entry, and leaving the instance (`Left`) removes the leaver's. Each player's ignite, chill, freeze,
shock, bleed and poison applications (their hits, their totems', traps' and mines', Arctic Armour, Brine Bound,
Within the Tempest, Berek's Respite, Bino's spread) mark the type as theirs on the monster until that ailment of theirs
would end (`InflictedLocked`, `SpawnedMonster.MarkSource`), and proliferation passes the marks on; minions' ailments are
not their owner's. A wearer counts the types they marked that are still on the monster (`AilmentTypesInflicted`), and
the enemy takes the sum over the wearers. A mark lasts the ailment's duration when applied, so a later change of its expiry rate is not followed. Scorch, brittle
and sap are tracked on monsters alongside the classic ailments (`MonsterAilments.cs`).

**Forbidden Shako and its Replica** (`GemSupports.ItemCandidates`): each RandomSupportUnique mod rolls
`local_random_support_gem_index[_1]` (1-172) and `local_random_support_gem_level[_1]`; the description shows the index
through `display_indexable_support`, which is IndexableSupportGems' `Index` column (row + 1), whose `SupportGem` is a
SkillGems row. Its first GemVariants entry's GrantedEffect supports every gem socketed in the helmet, as other "Socketed
Gems are Supported by" mods do, at the rolled level (every listed support has GrantedEffectsPerLevel rows to 40). The table
is the pool: Empower, Enhance, Enlighten and the other gems that cannot roll are not in it. Two rolls of one gem keep the
higher level (`GemSupports.Resolve`, one per family).

**Kalandra's Touch** (`RingReflections`, Progression's equipment sum, `WornGrantedSkills`): a ring with
`local_ring_duplicate_other_ring` ("Reflects opposite Ring") in the left or right ring slot (rows 6/7) adds a copy of the
other slot's ring to the active items, so every modifier of it (implicits, explicits, crafted, enchantments and
anointments, corruption and influence implicits, at the other ring's quality) counts twice, requirements included, and
item-granted skills on the opposite ring are reflected under the Touch's own host identity. The copy keeps the other
ring's corrupted and influence flags (Path of Building's CalcSetup counts the Touch as such an item). Nothing is
reflected from another Kalandra's Touch, an empty or inactive slot, sockets or socketed gems, or in the third ring slot
(row 102, no opposite slot). The item and its tooltip are unchanged on the wire; whether the client draws the reflected
lines itself is not checked.

**Left and right ring slot stats** (`ItemStatAliases.RingSlotStats`, `fx_item_local`, Progression's equipment sum): a
`local_left_ring_slot_*` stat counts only on a ring in Ring1 and a `local_right_ring_slot_*` stat only in Ring2, as
the stat its description names ("Left ring slot: +{0} to maximum Energy Shield" adds `base_maximum_energy_shield`).
Shavronne's Revelation: left no Energy Shield recharge or regeneration, flat and increased mana regeneration,
maximum mana, Energy Shield and (mutated) Evasion; right no mana regeneration, Energy Shield regeneration per
minute %, maximum mana, Energy Shield and (mutated) Armour. Anticipation's rapid fire count, Shockwave's added cooldown,
the Kalandra `Reflected*ImplicitK1`-`K5` ring implicits and the spell projectile fork/chain ring-slot stats map through
the ring-slot tables (`ItemStatAliases.RingSlotStats`, `fx_item_local`) alongside the Polaric/reflect slot readers (all
35 ring-slot stats). The third ring slot gets neither side. A Kalandra's Touch in
Ring1 or Ring2 gives its own slot's stats of the ring it reflects, as the Polaric Devastation and reflect readers do
(retail not checked). The stat sources cache keys which item is in each ring slot, so moving a ring between the slots
rebuilds the sum.

Skin of the Loyal gets six linked random-colour sockets, and the 3.29 hidden no-white-socket property is on it and on
Dialla's Malefaction. Fixed "Has X Sockets" counts (Loreweave, Voidfletcher, The Squire, crests and hats) and Malachai's
all-white Unset Ring socket are generated from the unique rows too; their link groups use the Jeweller's approximation.
Tincture unique definitions are writable alongside the other equipment and flask bases.

### Foulborn uniques

A Foulborn unique has one or more of its explicit mods replaced by their own Foulborn (`MutatedUnique*`)
counterparts: world.db's `unique_item_foulborn_mods` holds the 363 pairs of poewiki's "Foulborn unique item" table
(its 3.29 revision) on 248 uniques, and an original with two counterparts (The Red Dream, Inspired Learning, Might of
the Meek …) takes one of them (`MutatedUniqueCatalog.Mutate`). An original goes to the explicit with its exact Id,
else to one with the same stats (a definition can name another row of the same mod); where the generated unique carries
another row of the line (Alpha's Howl, Asenath's Gentle Touch, Midnight Bargain, Rive) the pair names that row, and The
Squire's definition has its "All Sockets are White". Utula's Hunger and Victario's Flight resolve through
`UniqueCatalog.NameKey` to their canonical `Words.Text` definitions (`Kitava's Hunger` and `Ondar's Flight`), and the
14 client `MutatedUnique*` rows that the table does not list are never rolled.
Sources: Ancient Wombgifts (about 20%, scaled by the Genesis Tree's mutation chance), Grasping Coffers (the same base
chance, our rule, as theirs is not published) and the Hive Colony twins, who drop a guaranteed Foulborn Breach unique
(It That Was Esh's; none of the Breachlord uniques has a Foulborn version, so it is one of the Breach uniques by drop
weight).
An Ancient Orb turns a Foulborn unique into an ordinary unique. The three-identical-uniques recipe skips Foulborn ones,
and no named recipe takes one for its regular version.

## 2f. Item states

What an item is besides its mods, and where each state travels.
Fields come from the client's readers and its debug dumps of the two components, Base `0x1421edee0` and Mods
`0x1421e7b00`, which print each field's name.
A refusal code near a check names it too: the code is a ClientStrings row + 1 (`0x1762` is
`ItemErrorFailedRerollVariableDefence`, row `0x1761`).
About 60 of the client's currency validators (`0x141f86f70`, `0x141f89920` among them) return `0x4b8`
(`ItemErrorItemEquipped`, "Item is currently equipped.") when the target's inventory has the character-slot flag
(+0x149: equipment and the flask bar) or is row 23 (passive tree jewels); about 30 others lack the test.
In the official game (live 2026-11-23) quality currency (armour, weapon, flask, catalysts) and Enkindling/Instilling
work on worn items, and transmutation through scouring, Divine, Blessed and Eldritch currency are refused.
The client still sends 0x71 for a refused target, so the Gateway refuses it before anything is spent
(`Game.RefusedOnWorn`, by the CurrencyItems action), and the Hinekora preview answers with a failure.
Sockets, Vaal, Fracturing, Hinekora's Lock and Mirror were not checked live and are refused. The official game prints "Failed to apply item: Item is currently equipped." (BackendErrors
`FailedToApplyCurrency`); the message that carries it is not found, so the Gateway sends that line as chat (0x17).
A mirrored target (`0x4c8` `ItemErrorItemMirrored`, "Item is mirrored.", except a Scroll of Wisdom) and a corrupted one (`0x4b4`
`ItemErrorTargetCorrupted`, "Target is corrupted.", except a Scroll of Wisdom and Tainted currency) are refused the
same way, after the worn check (`Game.RefusedByState`); the client's order of the three checks, and the text for a
Mirror or Hinekora's Lock on a corrupted item, are not checked.

| State | Where | Server |
|---|---|---|
| Corrupted | Base `+0xc7` bit 0 | `Item.Corrupted` |
| Influences | Base `+0xc6`, one bit per influence | `Item.Influences` |
| Mirrored | Mods flags bit 1, `+0x2df` (`duplicated`) | `Item.Mirrored` |
| Split | Mods flags bit 2, `+0x2e0` (`split`) | `Item.Split` |
| Synthesised | Mods flags bit 5, `+0x2e5` (`synthetic`) | `Item.Synthesised` |
| Fractured | magic properties u8 `+0x7a` (`+0xb2` of Mods): the count of fractured explicits, which come first | `Item.FracturedCount` |
| Eater / Exarch | the implicit list: mods of GenerationType 29 / 28, no state of their own | an ordinary implicit |
| Crafted | the explicit list: mods of Mods.dat Domain 9 (`BenchCrafting.IsCrafted`) | an ordinary explicit |
| Enchanted | the enchant list (§2a): GenerationType 10 and other enchantment rows | `ModSection.Enchant` |

**Influence bits.** Bit n is Influence n of `InfluenceTags.dat` and `InfluenceExalts.dat`: 0 Shaper, 1 Elder, 2 Crusader,
3 Redeemer, 4 Hunter, 5 Warlord.
Each bit was sent alone and the client's Ctrl+C text named that influence (live 2026-10-30; below).
The client tests `+0xc6` for zero in its crafting checks (`0x141d5b530` "Item has influence", `0x141f8c130` "Item has no
influence") and reads each bit when it draws the item (`0x1415726d0`).

**Influence mods** are ordinary prefixes and suffixes behind a tag per item class: `InfluenceTags.dat` gives 24 classes a
tag per influence (boots_shaper, ring_eyrie, body_armour_adjudicator …), and 1,446 Mods.dat rows spawn only with one.
`ItemRolls.Pool` adds those tags for an influenced item, so every roll, bench reroll and affix currency can reach them.
`shaper_item` and `elder_item` exist in Tags.dat, but no mod's spawn weights use them.

**Other Mods flags.** Bit 3 `disable_mirrored_visuals` (`+0x2e1`), bit 4 relic (`+0x2e3`, a foil look) with a
RelicItemEffectVariations row as a u8 after the incubator data, bit 6 incubator, bit 7 the 0x1c8 record `0x1424bdb90`, bit 10
vestigial (`+0x2e7`, `ItemErrorCannotApplyToVestigialItem`).
Bits 0, 8 and 9 are unnamed.
`+0x2e2` is no wire field: it marks the client's lazily built caches (`0x1421e82a0`).

**Other Base `+0xc7` bits.** Bit 2 locked to character, bit 3 locked to account (`0x1421edee0`); bit 5 changes what the
writer `0x1421ece10` sends.

Display kinds of a mod line (`0x1424e6250`): 2 crafted, 3 fractured, 4 mutated (Foulborn), 7 divergent.

**The symbol beside the name** comes from the item description built by `0x142401e00`. The two displays use different
priorities. In the tooltip, selection at `0x140c99de7` checks item kind 0x4c (Archnemesis), then `+0xf3d` (Heist
Stolen, or Contraband if `+0xf3e` is set), `+0xf36` (Synthesised), `+0xf35` (Fractured), `+0xf37` (Breach), and
`+0xf38` (VestigialUniqueItemsIcons). Further checks begin at `0x140c99e6b`.
In the item header, the chain at `0x1416d10d8` checks Stolen/Contraband, Synthesised and Fractured, then
`+0xf42` (Experimented Unique), veiled mods, Breach, and finally `+0xf38` or `+0x1128` (VestigialUniqueItemsIcons).
Both displays resolve sprite names through `0x1400f2c70` ([tooling](../re/tooling.md) §3).

The description copy at `0x1416edcb0` copies the flag bytes at `+0xf2d`..`+0xf51` and skips the padding at
`+0x1021`..`+0x1027`. In the contributor's modified client (2026-11-20), a test enchantment selected a custom
sprite beside the name in both the tooltip and the ground label.

**The Mods component's lists** (dump `0x1421e7b00`): vectors of 0x38-byte mods at `+0xc0` implicit, `+0xd8` explicit,
`+0xf0` enchant, `+0x108` hellscape; a mod's `+0x28` points at its Mods.dat row, whose first field is the Id
(UTF-16). The entity accessor `0x14013fb60` looks up the Mods component.

**Loot filters and enchantments.** In the modified-client test (2026-11-20), `HasEnchantment "<Name>"` matched the
Mods.dat `Name` of an enchantment on an unidentified item. The test enchantment (GenerationType 10, no stats) drew
no tooltip line. LE sends the enchant list before identification and withholds the explicit list (§2a), so filters
can match that enchantment while the item's explicit affixes are still hidden.

`/item_state [state …]` switches corrupted, mirrored, split, synthesised and each influence on the held item, and `clear`
removes them all (`ItemStates`).
They are saved with the item in characters and stash tabs; a save from before reads as none of them.
Uniques that PoB marks Shaper or Elder Item carry it in their definition (25 of them).
`ItemRolls.Fracture` refuses influenced and synthesised items (`ItemErrorCannotFractureSpecialItems`, "Cannot Fracture
Influenced or Fractured Items", and poewiki for synthesised); a split item stays eligible.
Tests pin the bytes, the saves, the tags and the refusals.

Live 2026-10-30, on a rare Iron Ring with `/item_state`, read from the client's Ctrl+C text and tooltip:

- Influences show as icons in the tooltip header and an overlay on the item's art; the tooltip has no line for them, and
  the copied text says "Shaper Item", "Elder Item", "Crusader Item", "Redeemer Item", "Hunter Item", "Warlord Item".
- Split and Corrupted are tooltip lines (Corrupted in red), and Mirrored too.
- Synthesised renames the base ("Synthesised Iron Ring") and copies as "Synthesised Item".
- A Domain 9 mod copies as `Master Crafted Prefix Modifier` with its own tooltip colour, and an enchant as `(enchant)`.
- A Fracturing Orb on a Shaper ring was refused, leaving 3 orbs; the same ring without the influence fractured, leaving 2.
- The ring's copied text was the same after a relog and after a Gateway restart, and a fractured ring kept its mod.

Tooltips only show while the client has focus, and Alt pins one; a check by screenshot has to keep both in mind.

The influenced Exalted Orbs (`add_influence_mod_to_rare`: Shaper's, Elder's, Crusader's, Redeemer's, Hunter's,
Warlord's) are used by right-click and in Vesper's Allflame crafting (`InfluencedItems.Exalt` in the Core Game module).
The target is a rare item with no influence (the same influence is refused too), not synthesised or fractured,
without an Eldritch implicit and with a free affix slot.
The added mod is drawn by weight from the base's mods whose spawn weights name the influence's `InfluenceTags` tag,
at the item's level and within its metamods, so an item below the pool's lowest level is refused (the client's
"high-level"; Craft of Exile's `conqueror` handler adds the influence and then exalts the same way).
Eldritch Ichors and Embers refuse influenced items.
A dropped influenced magic or rare item gets an affix of each of its influences when its roll has none (Shaper and
Elder map drops, apparition shrines, Expedition chests); on a full item it replaces an unfractured explicit of no other
influence whose side the pool at that level has (only prefixes, for some bases). Later crafting keeps no such guarantee.
An Awakener's Orb (`transfer_item_influence`, the only CurrencyUseType 4) sends nothing for its right-click and its
first left click: after the second, C→S 0x73 (26 bytes, live 2026-12-05) names the orb, the item clicked first (the
donor) and the second (the target), each as u32 inventory id and u32 item id, big-endian. The donor is destroyed and the
target comes back rare with both influences, one influenced mod of each and new mods (`InfluencedItems.Awaken`, after
[Craft of Exile's handler](../re/awakener-coe.md)); the orb, the donor and the target are saved together.
Beastcrafting and synthesis are follow-ups, and so are the mechanics that read influence (Spirit Charges,
Elder/Shaper conditions, `PanelStats`), influenced vendor sets, foil and vestigial items.

## 3. Inventories with items (S→C 0xc0) and changes (S→C 0xbf)

0xc0 ([05](05-inventories-and-ui.md) §2) carries the items after the inventory header: compact count, then per item
(`0x1421fc010`) **u32 id, u8 x, u8 y, item**. Ids identify items within an inventory (the client keeps a map and drops
duplicates); the Gateway gives every item a character-wide id and keeps it when the item moves.

The 0xc0 **flags** byte: bit 0 (+0x148) = Inventories.dat column 3, a single-item slot drawn as one box (equipment, the
cursor; without it an equipment slot is a grid of cells); bit 1 (+0x149) = column 4, the character's own slots
(equipment, flask bar). With bit 1 the client checks what may go in: the slot's item classes (a wand is red over the body
armour slot) and the attribute requirements (§6).

**S→C 0xbf** changes one inventory (dispatcher case 0x34, class `0x1435e6c28`, write `0x1421aa160` → `0x14250e550`,
handler `0x141d65be0` → `0x1421fbaf0`):

```
u8   manager (0 = the player's)
u32  inventory id (unknown → fatal "Got an inventory set change for an inventory that isn't in the set")
u32  revision (→ inventory +0x1e8)
u32  removed count (0xffffffff = remove everything) + that many u32 item ids
u32  added count + (u32 id, u8 x, u8 y, item)
u8   1 → 4 × u32 follow (the 0xc0 flag-bit-4 block)
```

Removal runs before addition, so "remove id N, add id N" replaces an item in place (sockets). The other inventory
messages: 0xc1 removes an inventory ("…inventory set remove…", class `0x1435cb2d0`: u8 manager, u32 id; the Gateway unloads stash tabs with it, [18](18-stash.md) §3), 0xc2 sets
+0x160/+0x161 ("…permissions change…", class `0x1435e7560`: u8, u32, u8, u8).

## 4. Moving items (C→S)

All senders sit together at `0x142165c70`… and queue through `0x1421752b0`.

| Id | Bytes | Class / write | Meaning | Server answer |
|---|---|---|---|---|
| 0x28 | 13 | `0x1435ca008` / `0x141fa7730` | click on an item: pick it up. u32 inventory id **with HNC side-channel bits 21-29** (mask `0xc01fffff`, reader `0x141fa78d0`), u32 item id, u8 (3), u8, u8 | 0xbf remove from the inventory, 0xbf add to the cursor (row 12) at (0, 0) |
| 0x2a | 18 | `0x1435ca128` / `0x141f967a0` | put the held item down: u32 inventory id, u32 x, u32 y (0, 0 for equipment), u8 Shift (1: one of a held stack, §4a), u8 (3), u8, u8. Sent for a click while holding on a cell; a click on an item sends 0x4a | 0xbf target (remove the displaced item, add the held one), 0xbf cursor (remove the held one, add the displaced one) |
| 0x30 | 16 | `0x1435cb270` / `0x141f96f40` | put the held gem into a socket: u32 inventory id, u32 item id, u32 socket index, u8, u8 (the inventory can be a stash tab's while the stash is open) | 0xbf cursor, 0xbf replacing the item |
| 0x2f | 17 | — | take a socketed gem onto the empty cursor: u32 inventory id, u32 item id, u32 socket index, 3 bytes (a stash tab's inventory too) | 0xbf replacing the item, 0xbf cursor (for a stash tab the cursor first, as retail) |
| 0x31 | 14 | not traced | the **"+"** on a socketed gem ([19](19-gems.md) §4): u32 inventory id, u32 item id, u32 socket index | 0xbf replacing the item with the experience at the next level's threshold (the client derives the level), the 0x20 Actor update |
| 0xd7 | 15 | not traced | a right-click on a socketed gem toggles its **level lock** ([19](19-gems.md) §4): u32 inventory id, u32 item id, u32 socket index, u8 locked | 0xbf replacing the item with SkillGem +0x10 bit 2 set or cleared |
| 0x29 | 2 | `0x1431768d8` (id only), sender `0x140117ee0` | drop the held item into the world | 0xbf cursor, then a WorldItem (§5) |
| 0x16 | 5 + n | `0x1435ca938` / `0x141f97d70` | a Commands.dat command: u8 command (row + 1), u16 byte count + UTF-8 argument. The town popup's Destroy sends **9** (row 8 DestroyCursorItem, `/destroy`) | 0xbf cursor (the item is gone) |
| 0x2d | 8 | `0x1435cacf0` / `0x141f96c30`, senders `0x142165e90` / `0x142165ee0` | inventory request, not mapped: u8, u32, u8 flag (0 / 1 by sender) | not handled |
| 0x58 | 10 | `0x1435ca2c0` / `0x141f98f90` | use an item that needs no target (right-click): u32 inventory id, u32 item id, both big-endian | an Orb of Regret loses one item and adds one refund point (0xbf the stack, 0x33 the tree) |
| 0x71 | 18 | not traced | use an item on an item (right-click it, then click the target): u32 inventory id, u32 item id of the used item, then of the target, all big-endian (live 2026-10-20); the first inventory id is a stash tab (e.g. 2053) when the currency is right-clicked in the open stash (live 2026-10-23): one is taken off that tab's stack; the target inventory id can be a stash tab too, e.g. the currency tab's crafting slot (live 2026-10-23: currency in its slot used on the item in the crafting slot, both inventory ids 2053). `ItemMoves.Use`: the currency and the target saved together, one 0xbf per place changed (one for both when they share it) | a Scroll of Wisdom identifies the target (§2b); a Chromatic Orb uses the 3.29 rule (`CurrencyEffects.Chromatic`, below): one socket is forced non-white, the rest roll normally, gems and links stay: 0xbf with the stack and the target |
| 0x72 | 23 | not traced | a currency used by type: the held currency used again with **Shift** (the client keeps it on the cursor while the inventory has more, live 2026-10-21), or an Alt-swapped currency (e.g. Alchemy→Scouring, Alt-click; the client sends the alternate type, the original stack's inventory id and sentinel cell `0xffff, 0xffff`): u32 its BaseItemTypes HASH32 (the type, not an item), u32 inventory id and u32 item id of the target, all big-endian, then u8 0, u32 BE source inventory and u16 BE cell x, y of the stack the client picked up (trailing 9 bytes; 3.30 capture matched 39/39 to 0x0263) | as 0x71; resolves the validated source cell or sentinel-cell source inventory by type, falls back by type for an unspecified source, and sends `0x0263` result `ItemErrorNoItemsOfTypeAreFound` when none remains; an emptied main or granted expanded backpack cell (stash closed, or any stash panel open) rolls over to the next stack, and so does an emptied cell of a shown, sent stash tab (not public, Trade or Folder) with the personal panel open, or the guild panel for a member who may use that stash (live 2027-01-01, 3.29.3d: backpack and a normal personal tab) |
| 0x74 | 14 | `0x1435cac10` / `0x141f9ad60` | use an item on a **world object** (right-click it, then click the object, live 2026-11-17: a currency on a strongbox): u32 inventory id, u32 item id of the used item, u32 the object's id, all big-endian (`0074 00000001 0000000E 04000000`). No reply of its own, as for 0x71 | `MapStrongboxes`: on its box, the currency's change, 0xbf with the stack, the box removed and created again (same id) |
| 0x4a | 14 | `0x1435ca0e8` / `0x141fa7300`, sender `0x142165f30` | the held item clicked **on an item** (§4a): u32 inventory id with HNC bits from bit 20 (mask `0xc00fffff`), u32 the clicked item's id, u8 flags (bit 2 = Shift; HNC bits 3-7), u8 (3), u16 (low byte first, differs every click, unknown) | a merge (0xbf the stack, 0xbf cursor), else a swap as 0x2a |
| 0x7c | 17 | `0x1435ca810` / `0x141f97160`, sender `0x14216bff0` | split a stack (§4a): u32 inventory id, u32 item id, u32 amount, u8 (3), u16 (unknown); no HNC bits | 0xbf the stack (same id, smaller), 0xbf cursor (a new item with the amount) |

Dropping: `0x140117ee0` sends 0x29 at once outside town. In town (and for quest items) it opens the Keep / Destroy popup
instead and sends nothing unless Destroy is chosen (0x16 command 9).

Rules the Gateway applies (`PlayerInventories.Place`): grids need the item inside the grid. When exactly one item is in
the way it is swapped onto the cursor; two or more refuse. Single-item slots take the item at (0, 0) when its class fits
(`Accepts`: the ItemClasses Id per equipment row; flasks only in the flask bar). A one-handed weapon put into an empty
main hand's off hand goes to the main hand. Taking the main hand off moves the off hand's one-hander there. The two
hands of a weapon set must fit together (`PlayerInventories.HandConflict`, 2026-10-23): a bow goes with an empty off hand
or a quiver, another two-handed weapon only with an empty off hand; a quiver goes with a bow or an empty main hand, never
with a one-handed weapon; a shield or a one-handed weapon not with a two-handed weapon. A drop that breaks this is
refused (the item stays held). Before, only the class per row was checked, so a bow could go next to a shield or a
sword and a one-handed weapon next to a quiver.

### Client weapon-type stats

Player stats 3 `main_hand_weapon_type` and 4 `off_hand_weapon_type` (Stats rows 2 and 3) hold a native weapon enum,
neither the ItemClasses row + 1 of the equipment record (Bow 14) nor the model stance (Bow 8). Network stats run no
calculators ([04](04-player-entity.md) §4.1a), so the client derives neither, nor `is_dual_wielding` (stat 0xf6, row
245) from them: the server sends all three. A stat never sent reads 0, a One Hand Sword, so before 2026-11-01 every
character held `is_dual_wielding` 1 and skills only the off hand fits were greyed out
([11](11-skills.md) §10a: Shield Charge with a sceptre and a shield).

The values, decoded from the 3.29.3c stat calculators that test them (`is_wielding_sword` 0x1428b2680, `_mace`
0x1428b2e00, `_axe` 0x1428b2a40, `_dagger`, `_claw`, `attack_damage_is_wand_damage`, `virtual_total_quality_from_shield`
and the off-hand "while holding a shield" calculators, `is_dual_wielding` 0x142527d40):

| Value | Weapon | Value | Weapon |
|---|---|---|---|
| 0 | One Hand Sword | 9 | Bow |
| 1 | Thrusting One Hand Sword | 10 | Dagger |
| 2 | Two Hand Sword | 11 | Staff |
| 3 | One Hand Mace (inferred) | 12 | Claw |
| 4 | Two Hand Mace | 13 | Shield |
| 5 | Sceptre (inferred) | 14 | empty hand (unarmed) |
| 6 | Wand | 15 | Fishing Rod |
| 7 | One Hand Axe | 16 | Rune Dagger |
| 8 | Two Hand Axe | 17 | Warstaff |

`is_wielding_mace` takes 3 and 5 in either hand and 4 in the main hand only; no calculator tells 3 from 5, so which is
the sceptre is inferred from the swords' order. A quiver's value is not decoded: the Gateway sends it as an empty hand.

`is_dual_wielding` (calculator 0x142527d40, inputs 3, 4, `unarmed_counts_as_dual_wielding` 0x2b33 and 1): 1 when the
main hand is 14, the off hand is 14 and `unarmed_counts_as_dual_wielding` is set; otherwise 1 when the byte table
0x142fe77c0 is set for both hands' values and the off hand is not 14. The table is set for every weapon above and clear
for 13 and 14.

`FinalPlayerStats` sends all three from the active hands (`WeaponTypeStats`; an item whose requirements are not met is an
empty hand; a value /set_stat set wins). The quiver check `FUN_1421f33c0` reads stat 3 directly: a quiver (ItemClasses
row + 1 = 21) needs **9**, a bow, in the main hand, or inventory quivers stay red and placement requests are never sent.
Weapon swaps physically exchange rows 2/3 with 14/15. Verified live 2026-11-01 (Shield Charge, sceptre and shield):
`is_dual_wielding` 0 reached the client and the skill became usable.

### Bow model records

A bow is not held in the main hand. The live server (Frida 2026-10-25) sends the bow's art in model slot 1 (left
hand; type `0x68`, stance `0xff`), an arrow in slot 0 (right hand; type 14 `Bows`, stance 5 `Bow`, art
`DefaultArrow` `0xB2F6`), and the quiver on the back in slot 7 (type `0x68`, stance `0xff`, art `DefaultQuiver`
`0x328B`). `BowSetup` reproduces these entries; `ItemCatalog.Visual` maps the ItemVisualIdentity ids to their
HASH16. Without them the bow appeared in the wrong hand and the arrow/quiver were missing or misplaced.

## 4a. Stacks

Stackable types have a Stack component (its u16 is the stack size) and a CurrencyItems.dat **StackSize** above 1
(`ItemCatalog.BaseType.MaxStack`: Orb of Transmutation 40, Scroll of Wisdom 40 …; `CurrencyTab_StackSize` is the
currency stash tab's limit). The client draws the size and the tooltip's "Stack Size: n/max" from the item and its own
tables; it changes nothing itself, the server's 0xbf does.

- **Merge** (C→S 0x4a, the held stack clicked on a stack; live 2026-10-19 the client sends 0x4a, not 0x2a, for a
  click on an item): a stack of the same type with room fills up to the max and the rest stays held. The answer is a
  0xbf on the target (remove and add the stack's id, larger) and one on the cursor (remove the held id, add it again
  smaller, or not at all when all of it went). A full stack, or another type, is swapped as 0x2a on that item's cell
  (`PlayerInventories.MergeOnto` → `Place`). Stash tabs do the same (`AccountStash.Merge`, [18](18-stash.md)).
- **One of the held stack** (Shift + click while holding): 0x2a with its first flag byte 1 puts one into an empty cell
  as a new item; 0x4a with flag bit 2 adds one to a stack of its type (refused on anything else). The rest stays held.
- **Split** (Shift + click on a stack, then the split window's amount): C→S 0x7c. The stack shrinks in place and the
  split-off part is held as a new item (`PlayerInventories.Split`). Refused with something held or an amount of 0. On a
  stash tab the tab's stack shrinks (`AccountStash.Shrink`, written first) and the held part gets a character item id.
  Some panels' plain click on a stack also sends 0x7c, with amount = min(stack size, max stack) (the item-click handlers
  `0x1402efca0`, `0x1402f02f0`, `0x140302c40`, `0x140308b30`, `0x140309050`; the divination card trade slot, live
  2026-12-09): an amount of the whole stack or more on an item with a Stack component is the pick-up (the client
  sends 0x7c only for those; anything else is refused as a split). Character rows go through the 0x28 path and its
  guards; a stash tab's whole stack is taken by `ItemMoves.SplitFromStash` ([18](18-stash.md)).
- **Full stacks become their item:** CurrencyItems `FullStack_BaseItemTypesKey` (28 types: 5 Scroll Fragments → a
  Scroll of Wisdom, 20 shards → their orb, 100 splinters → their Breachstone or Emblem …). A stack that reaches its max
  by a merge or an add turns into one of that item in the same cell, with the same id (`PlayerInventories.Completed`).
  When items go in (`StackInto`: pickup, `/item`, sell and trade rewards, Ctrl+click out of the stash, Stacked Deck and
  Ritual/Bestiary/Blight returns), that one goes onto the fullest stack of its item with room instead and the filled
  stack's id is removed (`Stacking.Gone`, `FoldFull`); with no such stack it stays in the cell. A manual cursor merge
  still completes in place.
- **Adding** (`PlayerInventories.AddStacked`): items picked up from the ground into the main inventory, `/item <type>
  <count>` (count = how many, up to a full main inventory: 60 stacks; the rest is reported as no room) and the sell window's reward go onto the stacks of their type first
  (fullest first), then as new stacks of at most the max in free cells. A ground stack is picked up only when all of it
  fits (`Fits`).

The 0x4a writer `0x141fa7300` packs the HNC side-channel bits into the inventory id from bit 20 and into the flags byte
from bit 3, like 0x28. The framing table had 0x4a at 12 bytes (it is 14) and did not know 0x7c; both would have split
the next message. Verified live on 2026-10-19: merge, split (10 off 35), Shift one into a cell and onto a stack, 5
Scroll Fragments → a Scroll of Wisdom.

## 5. Items on the ground

`Metadata/MiscellaneousObjects/WorldItem` (`WorldItemObject`): Positioned, BaseEvents (nothing), Animated (u8 0),
WorldItem, InteractionAction (u8 0). WorldItem `0x141ea7950`: u32 a, the allocation owner (the allocated player's Player +0x188, [04](04-player-entity.md) §4.6; 0 = anyone; non-zero → one more u32, the allocation time in ms, `0x141ea7e50`), u8 (+0x50), u32
ItemVisualIdentity HASH16 override (0 = the item's), then the item data without its length prefix. Created with 0x2bb +
wake zone 0x1a9 at the player's estimated cell, removed with 0x2bd.
**Party loot allocation.** The owner at byte 0x25 of the 0x2bb is the player's object id (`Player.Id`). The ground label
compares it with the local Player component's allocation key, populated with that same id at player creation.
The time is the milliseconds *left* when the client receives it (it adds
`GetTickCount`), so a late joiner is written the current remainder. Others' labels are dimmed until it runs out, and the
client never blocks the click: it sends 0x24 skill 0x0266 and re-sends it while the button is held, so the server refuses
silently. S→C 0x2bc on component 3 with `u32 0, u8 0` frees the item at once (a non-zero owner does not re-arm the timer).
Until the area frame releases a departing owner's hold, item creates and pickup use the same allocation.
Modes, durations and which drops are held: `Modules/Core/Game/Item/PartyAllocation.cs`, `loot_constants` `party.allocation.*`.
The WorldItem u8 at +0x50 marks a fresh drop: `0x141ea7e50` dispatches it through the client override
`0x1415e5c50`, which permits drop audio only when non-zero. Fresh drops send 1; area replay and partial-stack
replacement send 0 so already-grounded items do not replay their sound. Filter rules still decide alert/suppression.
Filter playback is `0x140c9b550` → `0x14010a2b0`; native NeverSink traces requested `AlertSound_06.ogg` for
Divine/Mirror and `AlertSound_03.ogg` for the Medicine Chest, without server-selected sound IDs.

Clicking it sends C→S 0x24 on the object (skill 0x0266, Interaction). **Flag 0x0002 = the inventory panel is open**
(0x040a vs 0x0408): the item goes to the cursor instead of the first free cell. The Gateway echoes the interaction at
once (0x1ab aimed at the object, from the player's current cell) and picks the item up when its walk estimate is in
reach: WorldItem.ot `InteractionAction interaction_distance_override = 20` is in grid cells, and the client's walk adds
the item's size on the ground (BaseItemTypes `SizeOnGround`, 1 to 3) as its tolerance, so it stops on the first cell
within 21, 22 or 23 ([07](07-latency-visibility-movement.md) Pickups).
When the inventory has no room, S→C **0x0117** (2 bytes, id only; dispatcher case `0x44` at `0x142155509` →
`0x140d60680`) plays the character's `InvFull` voice event (`CharacterAudioEvents` row 247), and re-creating the item
under a fresh object id with `WorldItem +0x50 = 1` (`justDropped: true`) replays its ground bounce and drop/filter sound.

Dying monsters drop items as WorldItems around the corpse (`DropLoot`, [15](15-progression.md) §3).
Gold can be auto-picked before a committed kill's presentation queue drains.
Sending that queue's old create/wake after `0x2bd` leaves a visible but unpickable pile, despite its gold being credited.
Queue ground ids, resolve the current item at the cipher gate and send create+wake together; omit a taken id.
Gold removal and `0x2aa` balance publication share that gate.
A click on an issued-but-taken ground id resends removal without awarding gold again.


**Ground items belong to the instance** (`InstanceStore`, `InstanceGround`), as in the real game. Dropped items and
loot are kept per area instance, by Auth's instance id and its creation time (`Created` in the `resolve` answer: Auth's
ids start at 1 again after a restart, so an old instance's items never reach a new one). Re-entering the instance sends
them where they lay (`SendGroundItems`), after a logout, a disconnect or a client crash. Their object ids come from
their own range, **0x100000** up, the same for every connection; the client accepts them (live 2026-10-18). A pickup
takes the item out of the store first, so two connections can never both get it. The store is in the Gateway's memory:
it is wiped like Auth's instance, once no connection has been in it for `InstanceRegistry.Lifetime` (6 minutes), and
lost when the Gateway restarts.

### Jeweller's Orb (initial local implementation, 2026-10-21)

`CurrencyRerollSocketNumbers` uses the existing 0x71 handler and the shared Shift 0x72 path. One successful use
spends one orb and replaces the target through 0xbf, rerolling socket count and link groups. 3.29: sockets the reroll
keeps retain their colours and only the added sockets are white (`SocketColours`, below). Equipped
targets also refresh equipment. The existing character save stores the result. Verified live with the 3.29.3b client: repeated rolls on gloves, boots, a helmet, weapons and body armour; inventory updates and currency consumption are visible in the Gateway log.

Requested local counts are **1, 2, 3, 4, 6** (five excluded). Class caps: body armour, bows and two-handed melee
weapons 6; helmets/gloves/boots 4; one-handed weapons/shields 3. Item-level caps: below 2 -> 2, 2-24 -> 3,
25-49 -> 4, 50+ -> 6; inventory dimensions also cap the count. Other classes and missing Sockets components are
refused. Items already at the base's capacity (class and dimensions, not the item-level roll cap) or containing gems
are refused without consuming currency; remove gems first. Live failure 2026-10-21: level-1 BootsStr1/GlovesStr1
with two empty sockets were incorrectly refused at the level cap. They can now reroll between one and two sockets;
the level cap limits the result, not eligibility. A regression test covers repeated use on both bases.
The new count differs from the old count. Link groups are independently rerolled and may repeat.

This is deliberately an initial local rule set, not exact 3.29 socket crafting: weights for counts 1/2/3/4/6 are
50/120/100/30/1 (filtered by eligibility and old count), each adjacent link has a 50% chance, and new sockets are
white. Special unique/mod socket overrides and corruption are not modelled. No new extracted data is needed.

C→S 0x72 is 23 bytes: u16 id, u32 currency BaseItemTypes HASH32, u32 target inventory, u32 target item,
then u8 0, u32 BE source inventory and u16 BE source cell x, y. All integer fields above are big-endian. The Gateway
takes the matching stack at that validated source cell (type, ownership, accessibility, reservation and target; with the
Alt-swap sentinel `(0xffff, 0xffff)`, any matching stack of the named source inventory). Failing that, when the source
is unspecified, the cell is the sentinel or the named cell has emptied (the 0x72 row above), it searches by type:
the target's stash tab, then the backpack, then other shown tabs. It then reuses the 0x71 handler. A request with no
source stack left gets S→C 0x0263 with item `0xffffffff` and the `ItemErrorNoItemsOfTypeAreFound` ClientStrings row + 1
(resolved by Id).

### Socket colours (3.29 rules, 2026-10-26)

The 3.29.0 patch notes ("Gem Socket Changes"):

- Item sockets are white by default, and a gem goes into any equipment socket whatever its colour (the client's own
  check, §2d, only compares requirements and changed in 3.29 to allow this).
- Each socket generated on an item has a small chance to be red, green or blue instead, in proportion to the item's
  attribute requirements; the chance rises with item level.
- A gem in a red, green or blue socket of its own colour gets +10% quality ([25](25-gem-supports.md), the support and
  skill stats read it).
- Chromatic Orbs and Tainted Chromatic Orbs force one of the item's sockets non-white and roll the rest normally;
  higher item quality raises the chance of non-white sockets. The tainted one ignores the attribute requirements.
- Currency that adds sockets (Jeweller's, Tainted Jeweller's, Orb of Binding) adds them white.
- Vaal Orb corruption turns a white socket coloured; the Locus of Corruption turns all white sockets coloured.
- The old single-colour bench crafts are gone. `CraftingBenchOptions` now has **At Least Two / Three / Four Non-White
  Sockets** (`SocketColours` `NN`/`NNN`/`NNNN`), 5 / 20 / 75 Chromatic Orbs.

The notes give no numeric probabilities. This server approximates them in `SocketColours`: 5% non-white at item level 1
plus 0.25 points per item level (30% at 100), and +0.25 points per 1% item quality for Chromatic Orbs and the non-white
bench crafts. A rolled colour weighs its attribute requirement + 12, so a strength base rolls mostly red. The curve is
a placeholder to be fitted from live captures; the caps (2 sockets per generated item, socket counts, link rules) and
the class capacities are unchanged (`CurrencyEffects.MaximumSockets`, `SocketCapacity`).

Where it applies: `ItemCatalog.DefaultSockets` (used by `/item`, drops and NPC shops) rolls each of an item's two linked
sockets; the start weapon gets two white linked sockets; `CurrencyEffects.Chromatic` forces one socket and rolls the
rest; `Jewellers` and the bench's socket-count crafts add white sockets and keep the retained ones; `BenchCrafting`
handles the `NN` crafts (rerolls the colours until the item has at least N non-white sockets, with the item's chance,
then forces any missing ones); `CurrencyEffects.Vaal` colours one white socket.

Not modelled: the Locus of Corruption and the
bench's milestone reward (25 reforges keeping the most non-white sockets). Verified live 2026-10-26: white sockets are
drawn and accepted, Chromatic leaves one socket non-white and the rest white, Jeweller's keeps retained colours and
adds white ones, and the matching-colour +10% quality changes the gem's stats; the stat path is in
`Modules/Core/Game/Skill/Gem/GemSupports.cs` (`Quality`). The probabilities remain an approximation.

### Orb of Alchemy (2026-10-21, verified live; CoE-checked 2026-10-30)

`CurrencyUpgradeToRare` goes through the same 0x71/0x72 handler. `CurrencyEffects.Alchemy` delegates to
`ItemRolls.Alchemy`: a modifiable normal item becomes rare and identified, implicits kept, with 4-6 explicit affixes
from the ordinary pool (`ItemRolls.Roll`, weighted by Mods.dat spawn weights, values within each tier) and a Words.dat
rare name.
The shared rare count table is now CoE's: 4 affixes 2/3, 5 affixes 1/4, 6 affixes 1/12; jewel classes get 3 or 4 with
at most two per side.
Flasks are magic-only and refused. Unknown/unmodifiable bases, non-normal items, corrupted/mirrored items and empty
pools are refused before spending.
The 300-apply sample and jewel caps are in [the source comparison](../re/alchemy-coe.md).

### Chaos Orb (2026-10-21, verified live; CoE-checked 2026-10-30)

`CurrencyRerollRare`, same handler (0x71, and 0x72 with Shift for repeated use). `CurrencyEffects.Chaos` delegates to
`ItemRolls.Chaos`: a modifiable rare item's unprotected explicit affixes are replaced by a fresh `ItemRolls.Roll`
(4-6 affixes, new tiers and values; jewel classes 3-4 with two per side), a new rare name is drawn, implicits stay and
the item ends identified. Prefix/suffix metamod locks keep their side.
Flasks are magic-only and a rare flask is refused.
The base must be known and serializable, with Mods and not `Unmodifiable`; non-rare, corrupted/mirrored and empty-pool
targets are refused before spending.
CoE's 300-applies counts, jewel limits and prefix-lock result are in [the source comparison](../re/chaos-coe.md).

### Divine Orb (2026-10-21, verified live)

`CurrencyModValues`, same handler (0x71, 0x72 with Shift; one orb spent per use). `ItemRolls.Reforge` rerolls only
the values of each explicit mod within its own tier; the mods, their order, implicits, rarity and name stay. A new tier
would be a different mod, and the client reorders the tooltip by mod, so the lines would jump. An item without explicit
mods is refused.

### Blessed Orb (2026-10-23, not verified live yet)

`CurrencyRerollImplicit`, same handler (0x71, 0x72 with Shift; one orb spent per use). Before, the Gateway logged it as
"not handled" (live 2026-10-23, item 221). `ItemRolls.Bless` rerolls only the values of each implicit mod within its own
tier, as the Divine Orb does for explicits; explicit, enchant and other mods, rarity and name stay. An item without an
implicit mod is refused (nothing spent), and like every currency here but the Scroll of Wisdom it does nothing to a
corrupted or mirrored item.

### Sacred Orb

`CurrencyRerollDefences` uses the ordinary 0x71 and repeat 0x72 currency routes (`CurrencyEffects.Sacred`).
The target must have Armour and Mods components, a known variable native defence range, and be neither corrupted
nor mirrored; rarity does not prevent an otherwise eligible reroll.
One orb selects a shared ordinary base roll from 0 through 31, replacing raw special state 32 when present.
This uses the local uniform roll policy; the official server's distribution has not been measured.
A successful reroll may repeat the old value and still spends one orb; it need not improve the defences.
Affixes, fractures, quality, sockets, gems and other item properties stay unchanged.
Inventory/stash saves and currency consumption commit together; a failed save rolls both back.
Worn-item changes feed the shared pools and the next character-panel update.
Native range eligibility includes Ward, but Ward character calculations and recovery remain unimplemented.
Fourteen historical native captures recorded at `63c1039` cover ordinary/repeat use, defence updates, refusals,
raw-32 replacement, Ward-only targets and inventory/stash pairings.
A native 9-to-9 reroll consumed one orb, and a Gateway restart preserved the rolls and currency counts.
Fresh real-client checks of the merged branch remain open.

### Orb of Scouring (2026-10-21, verified live)

`CurrencyConvertToNormal`, same handler (0x71, 0x72 with Shift). `CurrencyEffects.Scouring` makes a magic, rare or
unique item normal: explicit mods and the rare name are removed, implicits and enchants stay. A normal item is refused
and nothing is spent.

### Orb of Transmutation (2026-10-21, verified live)

`CurrencyUpgradeToMagic`, same handler (0x71, 0x72 with Shift). `CurrencyEffects.Transmutation` makes a normal item with
a Mods component magic and identified through `ItemRolls.Transmute`: 1-2 target affixes, 50/50, at most one prefix
and one suffix, each tier drawn by weight; implicits, enchants, quality, sockets, gems and charges stay.
An unavailable second side or conflicting family can leave only one affix, as on a level-1 Small Life Flask.
The base must be known and serializable, with Mods and neither its base nor its class marked `Unmodifiable`.
Corrupted, mirrored, non-normal and empty-pool targets are refused before spending.
The empty-pool refusal is LocalExile safety policy; other currencies are unchanged.
The pinned CoE beta count model and two native pools agree with the existing ordinary generator.
Framed real-client 0x71 upgrade/refusal and relog checks passed on 2026-10-29; Shift/stash combinations have automated
production-dispatch coverage, not fresh native acceptance.
See [the source comparison and evidence limits](../re/transmutation-coe.md).

### Orb of Alteration (2026-10-21, verified live; CoE-checked 2026-10-30)

`CurrencyRerollMagic`, same handler (0x71, 0x72 with Shift). `CurrencyEffects.Alteration` delegates to
`ItemRolls.Alter`: a modifiable magic item rerolls its explicit affixes as the official orb, 1-2 with at most one
prefix and one suffix, each tier drawn by weight (`ItemRolls.Roll`, metamod locks respected).
The base must be known, serializable, with Mods and not `Unmodifiable`; corrupted/mirrored, non-magic and empty-pool
targets are refused before spending.
The empty-pool refusal is LocalExile safety policy: otherwise a missing-data target would lose all affixes for an orb.
CoE beta's 300-applies count distribution and flask pool agree; see
[the source comparison](../re/alteration-coe.md).

### Orb of Augmentation (2026-10-21, verified live; CoE-checked 2026-10-30)

`CurrencyAddModToMagic`, same handler (0x71, 0x72 with Shift). `CurrencyEffects.Augmentation` delegates to
`ItemRolls.Augment`: a magic item with a free prefix or suffix gets one affix drawn by weight from the ordinary pool
(`ItemRolls.AffixesToAdd`: no family already on it, at most one prefix and one suffix, as the Orb of Alteration).
Old affixes, rarity, implicits, quality, sockets, gems and charges stay.
The base must be known and serializable, with Mods and neither its base nor its class marked `Unmodifiable`;
corrupted and mirrored items are refused too.
A full item, a non-magic item, or a base whose open side has no ordinary affix is refused before spending.
That last refusal is LocalExile policy: CoE's engine still spends the orb and adds nothing on such an item.
The level-1 Driftwood Wand pools and simulated probabilities agree with CoE beta; see
[the source comparison](../re/augmentation-coe.md).

### Regal Orb (2026-10-21, verified live; CoE-checked 2026-10-30)

`CurrencyUpgradeMagicToRare`, same handler (0x71, 0x72 with Shift). `CurrencyEffects.Regal` delegates to
`ItemRolls.Regal`: a modifiable magic item becomes rare, keeps its affixes, gets one more from the rare pool
(`ItemRolls.AddAffix`, at most three prefixes and three suffixes) and a rare name.
Flasks are magic-only and cannot become rare, so they are refused.
The base must be known and serializable, with Mods and neither its base nor its class marked `Unmodifiable`;
corrupted/mirrored, non-magic and no-fit targets are refused before spending.
CoE's rare-pool applies open both sides after the upgrade (12 candidates, total 6983, for a level-1 wand with one
prefix), unlike its `pool` operation, which still evaluates the magic item. See
[the source comparison](../re/regal-coe.md).

### Exalted Orb (2026-10-21, verified live; CoE-checked 2026-10-30)

`CurrencyAddModToRare`, same handler (0x71, 0x72 with Shift). `CurrencyEffects.Exalted` delegates to
`ItemRolls.Exalted`: a modifiable rare item keeps its affixes and name and gets one more weighted affix within its
rare limits (three prefixes and three suffixes, two of each for jewels).
Flasks are magic-only and a rare flask is refused.
The base must be known and serializable, with Mods and not `Unmodifiable`; corrupted/mirrored, non-rare and full
targets are refused before spending.
The four-mod wand pool (nine candidates, weight 5150) and the jewel 2+2 refusal are in
[the source comparison](../re/exalted-coe.md).

### Orb of Annulment (2026-10-21, verified live; CoE-checked 2026-10-30)

`CurrencyRemoveMod`, same handler (0x71, 0x72 with Shift). `CurrencyEffects.Annulment` delegates to `ItemRolls.Annul`:
one random unprotected explicit affix leaves a magic or rare item; implicits, the other affixes, rarity and name stay.
Prefix/suffix locks and cannot-roll attack/caster crafts filter the candidates, and fractured affixes are never
removed.
Corrupted/mirrored items, unsupported/unknown or `Unmodifiable` bases, and items without an eligible explicit are
refused before spending.
CoE confirms the magic/rare rarity stays and the metamod candidate rule; see
[the source comparison](../re/annulment-coe.md).

### Armourer's Scrap

`CurrencyArmourQuality`, same handler (0x71, 0x72 with Shift). `CurrencyEffects.ArmourerScrap` adds quality based on
item level, or 1% for unique items (poewiki's Quality "Amount" formula), up to the item's maximum quality; the client
shows the raised defences from the quality. Other items, or an item at its maximum, are refused and nothing is spent.

The maximum quality (`CurrencyEffects.MaximumQualityOf`) is 20%, or the item's `local_maximum_quality_is_%` ("Maximum
Quality is #%": Ixchel's Temptation, 200), plus every `local_maximum_quality_+` ("+#% to Maximum Quality": the Foulborn
Emperor's Vigilance, 20; `LocalMaximumQualityImplicitE1`-`E3`, 25, are on no base). The Scrap, Whetstone, Bauble and
Catalysts stop there, and the Tainted Catalyst rolls 1% to it (live 2026-12-10). The Tainted Scrap and Whetstone still
roll 0-20%.

### Sacred Orb

`CurrencyRerollDefences` (`reroll_variable_defences` in CurrencyItems.dat) uses the same 0x71 / Shift 0x72 handler.
`CurrencyEffects.Sacred` changes only the saved shared `DefenceBaseRoll` to an ordinary value from 0 through 31.
The local server samples uniformly, as it does for newly created armour; the official distribution is unmeasured.
One orb is spent even when the new roll equals the old roll.
Mods, quality, rarity, identification, sockets, gems, links, names and fractured state stay unchanged.
The existing atomic inventory/stash mutation saves the stack and target together and sends their 0xbf replacements.

The native target validator `0x141f89920` requires Armour and Mods components and rejects mirrored items.
The ordinary crafting protection also refuses corrupted targets.
At least one native base-defence range must vary; otherwise it returns `0x1762`,
`ItemErrorFailedRerollVariableDefence`: "Target item has no modifiable base defence."
The comparisons include armour, evasion, ES, Ward and the fifth unnamed native range.
`ItemCatalog.BaseDefences.HasAdditionalVariableRange` records the Ward/fifth-range eligibility without adding their
mechanics to the server's character pools.
The current extracted fifth range (`__col10` / `__col11`) is zero in every row.
Fixed bases such as Kaom's Plate and Kaom's Greaves, and all-zero bases such as Golden Wreath, are refused.
Ward-only Runic equipment has a variable range and remains eligible.
The validator has no rarity, identification or current-roll restriction.
Raw 32 is eligible: a successful reroll replaces it with an ordinary roll and clears the native hidden-defences flag.

Native application verified raw 32 to 26 and a worn Plate Vest from 16 to 12, with tooltip and panel armour both 40.
Shift 0x72 rerolled worn gloves from 16 to 23.
A worn robe changed from 16 to 20, then 20 to 28 using currency from the stash.
Every inventory/stash source/target pairing passed, including a same-value stash reroll from 9 to 9 consuming one orb.
Corrupted, mirrored, ring and fixed-base boots targets were refused without spending an orb.
The native validator refused fixed Kaom's Plate and zero-defence Golden Wreath, while accepting Ward-only Runic Helm.
UI application changed the helm's roll from 16 to 25 and its Ward tooltip from 44 to 46.
Shield and unique-rarity targets also rerolled successfully.
After a Gateway restart, both characters' inventories and the stash retained every roll and currency count.
The reloaded stash vest kept roll 9, quality 20 and its 50% local increase, displaying 54 armour and 54 evasion.

### Blacksmith's Whetstone

`CurrencyWeaponQuality`, the same as Armourer's Scrap for items with a Weapon component (`CurrencyEffects.Whetstone`):
quality based on item level, or 1% for uniques, up to the maximum quality, Shift included.

### Orb of Chance (2026-10-21, verified live; CoE boundary 2026-10-30; unique model 2026-12-11)

`CurrencyUpgradeRandomly`, same handler (0x71, 0x72 with Shift). `OrbOfChanceUnique.Apply` first rolls against the
base's chanceable unique pool using `chance_orb_base_unique_chance_pct * min(1, TotalWeight / poolWeightCap)` (estimated
3.29 default `0.4%`, cap `0.406` from `loot_constants.drop_engine.unique_pool_weight_cap`, ~0.967x T5 = 0.42), selecting by
`ItemDrops.UniqueWeight` (with T0 weights tweakable via `system_settings.unique_t0_weight_multiplier`) and ignoring
item level and drop level. Synthesised, Fractured and Runesmithing-enchanted bases cannot roll unique.
Crafting Bench `Action 7` ("Reroll the Rarity of a non-Unique item") and Ritual's Omen of Fortune share
`OrbOfChanceUnique.TryRollUnique`. It preserves influences, base implicits, enchants, quality, defence roll and
sockets, subject to fixed-socket rules. The Omen guarantees a unique on eligible bases. The bench keeps its
Normal, Magic and Rare fallback. Other Orb outcomes use `ItemRolls.Chance`, turning a normal modifiable item
Rare with a 30% chance (4-6 affixes, rare name) and Magic otherwise (1-2 affixes, at most one prefix and one suffix).
The item ends identified. Corrupted, mirrored, Eldritch-implicit, unsupported, unknown and `Unmodifiable` targets
and empty mod pools are refused before spending.
See [the admission check and boundary](../re/chance-coe.md).

### Glassblower's Bauble

`CurrencyFlaskQuality`, same handler (0x71, 0x72 with Shift). `CurrencyEffects.Glassblower` adds quality based on item
level, or 1% for uniques, up to the maximum quality. The Orb of Scouring keeps a flask's quality, as for armour and
weapons.

### Gemcutter's Prism (2026-10-22, being tested)

`CurrencyGemQuality`, same handler (0x71, 0x72 with Shift). `CurrencyEffects.Gemcutter`: +1% quality on an item with a
SkillGem component (active or support) that is not corrupted, up to 20%. Anything else is refused and nothing is spent.

### Gemcutters Lens (2026-12-07)

`CurrencyRerollGem`, CurrencyItems action `reroll_basic_gem`, same handler (0x71). The client text is "Changes a
Support or Skill Gem into another of the same type / Retains Gem Level, Quality and Experience"; no drop table or
vendor lists it. The client's target check for the action (Game.exe `sub_141F90320`) refuses an item that is not a
gem, corrupted (error 6402) or otherwise unmodifiable, and a gem whose GemEffects tags contain GemTags row 48
`exceptional` or row 51 `awakened` (error 0x4F2); it checks no colour and not row 29 `low_max_level`.
`CurrencyEffects.GemcuttersLens`: an uncorrupted, unmirrored gem becomes a random other gem of the same kind (support
or skill) and the same colour (SkillGems `GemColour`; the wiki page "Gemcutters Lens": "a Strength Skill Gem stays
both a strength gem and a skill gem"; white gems such as Portal become another white gem) as its normal variant, from
the gems a player can obtain (`GemSources.DropPool`: quest rewards, vendors, drops; no Graft skills such as Falling
Crystals, item-granted, legacy or placeholder rows) minus Vaal (always corrupted), Awakened and exceptional ones, one
per name (of same-name twins the row the vendor sells, `ItemCatalog.IsLegacyGemTwin`). A gem outside that pool (a
Graft, Vaal, Awakened or exceptional gem) is refused. Quality is kept and so is the level, capped at the new gem's
maximum (a level 7 Fireball can become Brand Recall level 6); the experience is kept when it gives that level in the
new gem, otherwise it becomes that level's threshold. Anything else is refused and nothing is spent. A Transfigured
gem is taken as its base gem (the result is a normal variant). The result follows the character's league like its gem
drops: a gem `LeagueRules.AllowsGemBase` refuses (Ruthless: the movement gems such as Dash and Phase Run, Venom Gyre,
Item Rarity Support) is never rolled, and the Lens is refused when no gem is left. In the real game Ruthless has no
Lens source (poewiki: the Lens only comes from Tora's Research crafting bench; Ruthless disables the bench and Tora's
Research reward there is a chest of Domination Scarabs), so this keeps a Lens brought in another way from making a gem
the league does not allow. Unknown: the server's real output pool (the client only checks the input); what the next
Lens does after a cap (here the capped level is kept: that Brand Recall turned into another blue gem stays level 6);
the Lens has no natural source yet.

### Veiled Scarab (2026-12-07)

`Metadata/Items/Currency/CurrencyStackedScarab`, CurrencyItems action `create_random_scarab`, text "Right Click to
reveal a random Scarab". Its CurrencyUseType is 1, the Stacked Deck's, so it opens on the deck's path (inventory and
stash use): one item per click, the result onto the cursor (or the inventory when the cursor is busy). The client
(`0x140312a40`) sends the Ctrl / Shift flag (C→S 0x57) only for the Stacked Deck
(`Metadata/Items/DivinationCards/DivinationCardDeck`); a Veiled Scarab right-click goes out as the generic use (C→S
0x58, no flag), so Ctrl or Shift + right-click opens it like a plain right-click. The scarab is one draw from the
player's league scarab drop pool (`ItemDrops.Scarab`, see [drop data](../dev/drop-data-schema.md)), stack size 1. The
"drew a card" chat line (ClientString 8009) names divination cards, so a revealed scarab sends none. Sold to a vendor,
each Veiled Scarab is one random scarab too (poewiki; [vendor recipes](24-vendor-recipes.md)), drawn from the same
league pool, as the three-scarab recipe is; the offer shows "A random Scarab" and the scarab is drawn on accept.
Unknown: the real reveal weights (the scarab drop weights stand in).

### Fracturing Orb (2026-10-21, verified live; rules rechecked 2026-10-30)

`CurrencyFractureRare`, same handler (0x71, 0x72 with Shift). As the official orb: an identified rare item with at
least four explicit mods, not corrupted, mirrored, vestigial or already fractured, on a supported non-`Unmodifiable`
base whose `ItemClasses.CanBeFractured` is set, has one random explicit mod fractured (`ItemRolls.Fracture`).
Metamod-protected
mods are eligible: the orb does not respect metamods. The mod moves to the front of the explicits and
`Item.FracturedCount` (saved) counts it. Every other currency keeps fractured mods: Chaos, Vaal and the other rerolls
roll around them (they count towards the affix limits), Annulment and Divine skip them, Augmentation / Exalted insert
after them, and Scouring removes everything else (the item stays magic so the mod still shows).

The client is told through the magic properties' u8 `+0x7a` (the byte right after their u16 flags, sent 0 before):
the fractured explicit count, the first explicits being the fractured ones. Verified live: those mods show fractured.
Tried first and wrong: the Mods component's flag bit 4 with a u8 after the flags shifted the item (it showed magic).

Influenced and synthesised items are refused (§2f). Veiled modifiers are not modelled. Refused uses send
S→C 0x0018 + 0x0263 with the matching ClientStrings error (`0x04D4` not rare, `0x1457` fewer than four explicits,
`0x11D5` influenced or fractured, `0x11D0` synthesised, `0x04F2`/`0x1902` base, plus general currency checks
`0x04B8` equipped, `0x04BC` unidentified, `0x04C8` mirrored, `0x11D1` vestigial and `0x04B4` corrupted;
`UseItemOn`'s `RefusesUnidentifiedTarget` pre-check emits `0x04BC` before state checks, while `FractureRefusalError`
and `TimedRewards` follow `AffixCurrencyRefusalError`'s state-first order).
See [the game rules](../re/fracturing-mirror-mechanics.md).

### Mirror of Kalandra (2026-10-21, verified live; rules rechecked 2026-12-17)

`CurrencyDuplicate`, same 0x71 / 0x72 messages (`UseItemOn`). Identified non-unique equipment, jewels (regular, cluster
and abyss), flasks, Expedition Logbooks and maps of tiers 1–16 are eligible. Flask, logbook, jewel and map admission
extends the native equipment-class rule; map tiers come from `MapKeys` or `Maps`. The target must be identified,
neither corrupted nor mirrored, on a supported non-`Unmodifiable` base with `Mods` (the 3.29.3c client validator
`0x1421f3080` checks `Mods`, `!Mirrored`, `Identified` and `Rarity < Unique`; the use path refuses corrupted targets
with `0x4b4`). The copy keeps the item's mods and values, fractured mods, quality, socket colours and links, rarity,
identification and name. Its sockets are empty; socketed gems stay in the original. The **mirrored** copy goes onto the
cursor (S→C 0xbf on the cursor inventory) for the player to place. A held item, a corrupted or mirrored target, a
unique item, an unidentified item (`0x4bc` `ItemErrorTargetNotIdentified`), a class other than equipment, jewels,
flasks, logbooks or maps, a map outside tiers 1–16, an unmodifiable base or an item without mods is refused and nothing
is spent. A mirrored item takes no currency at all, including a Scroll of Wisdom; Reflective Oil is not modelled. The
Mirror and the target can each be in a stash tab (`ItemMoves.Use`, the copy as its held item): 0xbf on the Mirror's tab
or inventory, then on the cursor; the target's place gets none. Live 2026-12-17: non-unique regular and abyss jewels
copied; mirrored and corrupted jewels were refused without spending.

`Item.Mirrored` (saved) is sent as the Mods component's u16 flags bit 1 (`+0x2df`, a plain bool with no data after
it): the client's crafting check refuses an item with it (`0x141d6c62b`); the tooltip shows
"Mirrored". See [the game rules](../re/fracturing-mirror-mechanics.md).

### Reflecting Mist (2026-12-09)

`Metadata/Items/Currency/ReflectiveMist` (`reflect_jewelry`), same 0x71 / 0x72 messages. After the generic checks
(worn, unidentified, mirrored/corrupted state), `ReflectRefusal` follows the client's own check order (3.29.3d
`0x141f8f850` then `0x141fcf210`), each with its `ItemError`: veiled mod,
not a ring/amulet or no mods, unidentified, unmodifiable, vestigial (0x11D1, server-side: the client's Mist check
does not test it), corrupted, mirrored, synthesised, influenced, not rare,
has sockets, base cannot be mirrored. Fractured items are allowed (poewiki). The target becomes two **mirrored**
copies: one multiplier per use, 130–160% in 1% steps, applied to every explicit mod with a scalable stat as
`sign × floor(|value| × multiplier)`; each scaled mod is positive on one copy and negative on the other, where a
mod with an `...Inverted` row in `Mods` uses that row (same values) instead of negated values. Unscalable mods stay
on both copies unchanged. How many mods each copy gets positive is estimated from players' samples (the wiki only
says "heavily skewed against a fully negative/positive result"): an even split ~92.5%, then 4.5 / 2.5 / 0.5% further
from even. The target stays in place as one copy; the other goes onto the cursor, and the use is refused while
something is held (as with the Mirror of Kalandra). Order, as a current retail client sends it (ids there 0x232 /
0x270 / 0xc5): 0x225 effect, 0x263 used, 0xbf on the target's inventory (target and Mist replaced), then one server
frame later 0xbf on the cursor (inventory 0x0d) adding the copy at 0,0; ours sends it a frame of real time later
on the area's frame context (not an area timer, which a pause stops while the use's handling blocks the resume). The
3.29.3d client holds the
copy: clicking an empty cell places it (robot 2026-12-09).
Retail's 0x225 seventh u32 is the target's ItemVisualIdentity HASH16 (0xf71f `Amulet8`, 0xfbe2 `Ring5` in the
capture); ours sends 0. With the target in a stash tab the order is the same (robot 2026-12-11). A Hinekora's Lock on
the target
previews the kept copy, and both copies lose the Lock state. Only the copy is drawn flipped: the kept half also has
Mods flag bit 3 `disable_mirrored_visuals` (retail: kept half flags `0x000a`, cursor copy `0x0002`; the client
flips the art only for mirrored and not bit 3, `0x141572510`), saved in the item's content data
(`MirroredVisualsDisabled`). The Base component's u8 +0xc0 also differs on retail (0x35 on the original and kept
half, 0x01 on the copy); ours sends 0 on every item, meaning unknown.
The item crafter's `reflect` option builds the kept half through the same code (`ItemRolls.ReflectHalf`), with the
multiplier and each mod's sign chosen instead of rolled ([item-crafter](../dev/item-crafter.md)).

### Hinekora's Lock (2026-10-31, server rules verified live)

`CurrencyHinekorasLock`. Applying the Lock through the normal 0x71 currency path to an item of any rarity (uniques included) sets its
foreseeing state: the Mods component's u16 flags **bit 8 (`0x0100`)** and a non-zero `Item.ForeseeSeed`. The client
reads the flag at item `+0x2c0` and shows the purple glow and the Lock tooltip text
(`ItemPopupHinekorasLockFunctionText`, ClientStrings 6976). A second Lock is refused
(`ItemErrorAlreadyHasHinekorasLock`, 6984); gem, corrupted, mirrored, unmodifiable and
already-foreseeing items are refused before spending. `Item.Foreseeing`/`ForeseeSeed` are saved with the item.

When a currency is used on a foreseeing item the client sends **C→S 0x029d** (20 bytes, framed in
`ClientPackets` as `InstanceItems.CurrencyApplicationForesightRequestId`):

```
u16 0x029d, u16 key (BE, the client's +0xe1fa counter), u32 currency inventory, u32 currency item,
u32 target inventory, u32 target item (all BE)
```

Captured: `029D 0001 00000001 0000054D 00000001 0000054F` = key 1, Orb of Alchemy 1357 on wand 1359. Sender
`0x142173fa0`, reader `0x141fa52d0`. The currency can be in a stash tab: `029D 0002 00000807 4000002B 00000001
40000051` came from an orb in stash inventory 0x807 (live 2026-12-11).
The client sends 0x71 immediately after the 0x29d on the same use: 0x29d asks for the preview, 0x71 is the commit.
The currency and the target are looked up as for 0x71 (`Game.Locate`), so either can be in a stash tab.

The answer is **S→C 0x02a0 CurrencyApplicationForesightResult**: `u16 0x02a0`, `u16 BE keyA` (the 0x29d key),
`u16 raw status` (0: preview, non-zero: failure; 0x04FA is the client's own fail code), `u64 raw count`, then
`count × item` (u16 BE length + `Item.Payload`). Handler `0x14215ae11`, reader `0x141fa8680`, writer
`0x141fa8580`. The handler builds `{keyA, status, vector<Item>}` and dispatches it to the item popup's listener
`0x1402d06b0`; the client logs `CurrencyApplicationForesightResult recieved` (`0x1435e3b30`). The key must match
the request: a response with the target id in keyA is logged but not matched. Status 0 shows the preview and loads
`HinekorasLockFutureSight`/`HinekorasLockLoop`; any non-zero status plays `HinekorasLockFail`.

The 0x71 commit uses the preview stored for the matching key/currency/target/seed (or recomputes the same
`seed ^ currencyTypeHash` result), clears the flag and seed, consumes the currency and sends the normal 0xbf. The
preview item and the committed item are byte-for-byte the same payload. Bench, Harvest, essence and every successful
currency clear the state; a refused modification keeps it.

An Awakener's Orb asks with **C→S 0x029e** (28 bytes: key, the currency, then the donor and the target, each an
inventory and an item id; live 2026-12-11). The preview is the awakened target from its Lock seed, and the 0x73 use
commits that item only while the orb, donor and target are unchanged in their original inventories. This preview
is separate from a single-item use (`AwakenersOrb.cs`). A Shift-held currency whose stack is
used up asks with **C→S 0x029f** by type (25 bytes, live 2026-12-11, [Hinekora's Lock](../re/hinekora-lock.md));
the server previews from a stack of that type.

The client's preview popup is the item popup's foresight element (`HinekoraForesightPopupIcon`,
`HinekorasLockFutureSight`). The item popup's controller sends 0x29d when a currency is used in use mode on a
foreseeing item; 0x2a0 status 0 shows the preview, any non-zero status plays `HinekorasLockFail`. The server-side
preview/commit identity and all refusal/persistence rules are covered by the Gateway tests. See
[the evidence](../re/hinekora-lock.md).

### Vaal Orb and corruption (2026-10-21, verified live; 3.29 retail parity updated 2026-11-24)

**Corrupted** is bit 0 of the Base component's u8 `+0xc7` (the second u8 after the visual identity): the client's
crafting checks read it ("input_is_corrupted" at `0x141d6c4f4`, `test byte ptr [base+0xc7], 1`). `Item.Corrupted` writes it and is saved with the item. An ordinary corrupted item takes only a Scroll of Wisdom, Tainted
currency, Djinn-Touched Vaal Orb, or socket crafting bench recipes (at an added Vaal Orb cost); nothing removes
corruption. An item that "Can be modified while Corrupted" (`local_item_allow_modification_while_corrupted`) takes
ordinary crafting, repeated Vaal Orbs, Temple double corruptions, Mirror of Kalandra, Hinekora's Lock and Bestiary
imprints even while corrupted (`ItemModStats.IsLockedByCorruption`). `local_item_implicit_modifier_limit` (Hands of the
High Templar, limit 5) appends distinct-family corrupted implicits up to the limit before replacing one at random, and
trims excess implicits down to 1 if a rare brick removes the modifier; a `{vestigial}` `Can be modified while Corrupted`
implicit survives rare bricks intact, is protected from random multi-implicit replacement, and caps Gilded Fossil
implicit addition at 5 total implicits.

`CurrencyCorrupt` (`VaalCorruption.Apply` in `Modules/Core/Game/Item/VaalCorruption.cs`), same handler (`0x71`, `0x72`
with Shift, and Hinekora's Lock `0x29d`/`0x2a0` foresight via `CurrencyResult`). Locked-corrupted, mirrored,
unmodifiable, unidentified (non-gem) and non-corruptible bases (including Tinctures, whose `ItemClasses.CanBeCorrupted`
is 0) are refused before spending. Vestigial items accept ordinary crafting and corruption, refusing only retail's
`ItemErrorCannotApplyToVestigialItem` (`0x11D1`) transforms (Tainted Mythic Orb, Orb of Chance, bench Action 7,
Conqueror/Shaper/Elder Exalted Orbs, Eldritch Ichors/Embers, Ukatoa's Ducat, Fracturing Orb, Fractured Fossil,
Harvest influence reroll, Enshrouding Crystals and Flesh of Xesht). The Corruption Altar's `CurrencyIncursionCorrupt1` (the same Action `corrupt_item`)
takes the same rules. The Djinn-Touched Vaal Orb (`CurrencyMoreCorrupt`, `special_corrupt_item`, Leo's bench since 3.26)
is `VaalCorruption.DjinnCorrupt`, after poewiki: uniques only, corrupted ones too; no change, one random empty socket (a
socketed gem keeps its socket's colour) to a random non-white colour, a corrupted implicit (two implicits and two
corrupted ones at most, one of two replaced at random, a base's own sometimes kept) or a brick to a full rare (six
affixes, a jewel's four) with the unique's art, its implicits and a corrupted one, rerolled sockets and links. The
brick's "much lower" chance and the chance to keep the base's implicit have no published number: the weights 4/4/4/1 and
50% are estimates. Its 3.30 Twice Corrupted state is not 3.29's.

- **Gems** (active and support): four equal outcomes — no change, one level up or down (`-1` experience represents one
  level over the cap), 1–10 quality up or down (clamped 0–23), or conversion to the matching Vaal variant via
  `SkillGems.VaalVariant_BaseItemTypesKey` (keeping a transfigured base skill, level, quality and flags; no-change when
  none exists).
- **Equipment** (weapons, armour, shields, quivers, rings, amulets, belts, fishing rods — normal, magic, rare and
  unique): four equal outcomes — no change; 3.29 socket colour corruption (one random white socket turns coloured;
  fizzles to no-change when none exist, giving socketless gear an effective 50% no-change rate); a weighted
  `GenerationType = 5` (`Domain = 1`, `Level <= ilvl <= MaxLevel`) corrupted implicit (replacing one random existing
  implicit when Eldritch implicits are present, otherwise replacing implicits); or bricking into a 6-affix corrupted
  rare (respecting base affix caps, preserving fractured mods, keeping a unique's artwork (saved: `CharacterSaves.ToSaved` keeps the art of corrupted items) and clearing its hidden mods,
  with freshly rolled sockets/links and a 1/36 chance for maximum sockets fully linked when no gems are socketed).
- **Maps and MapKeys** (normal, magic, rare and unique): non-unique maps roll four equal outcomes (poewiki Vaal Orb) —
  corrupted only; one added map corruption implicit (domain 5, `GenerationType = 5`, weighted by the map's own implicit
  tags); an 8-mod corrupted rare (4 prefixes, 4 suffixes; awards `CorruptMap8Mods`); or a rerolled 4–6 mod corrupted
  rare where `MapKeyTier1..15` gains a tier 50% of the time and `MapKeyTier16` becomes a rare `MapKeyVaalTemple`
  ~2.25% (estimate of the wiki's 2–2.5%). Special keys keep their base. The old unidentify outcome is gone (removed in
  3.24). Implicits with no effect yet: Atlas passive effect, extra scarab effects. Unique
  maps roll no change (50%), unidentified preserving unique mods (25%), or brick to a 4–6 mod rare on the same base
  (25%).
- **Jewels** (standard Crimson/Viridian/Cobalt, Prismatic, Timeless, Abyss, Cluster and unique): four equal outcomes —
  no change; a weighted `GenerationType = 5` corrupted implicit (`Domain = 10` for `Jewel` including Cluster Jewels,
  `Domain = 13` for `AbyssJewel`, preserving Cluster enchantments); brick to a 3–4 affix corrupted rare (preserving
  fractured mods and Cluster enchantments, rolling base Cluster enchantments if bricked from a unique Cluster Jewel);
  or transformation into a weighted corruption-exclusive unique jewel of the same base (Crimson/Viridian/Cobalt only,
  excluding pinnacle boss, Simulacrum, Heist and recipe uniques, awarding `CorruptToCorruptUniqueJewel`; Abyss,
  Cluster, Prismatic and Timeless jewels fall back to no-change).
- **Flasks** (life, mana, hybrid, utility — normal, magic and unique): corrupts the flask and shifts quality by -10% to
  +10% (clamped 0–40%, allowing 20% flasks to reach up to 30%).

See [the admission check and CoE notes](../re/vaal-coe.md).

The Corruption Altar in The Vaal Ruins (`CorruptionDevice`, room `corruption_altar_1.arm`, every layout; live
2026-12-05) corrupts one item per character with Vaal Orb rules. Its window is `IncursionCorruptionWindow` (S→C 0x7b
kind 0x1a; first u32 0 picks its text, 1 the Temple's): it has no slot, only a button that shows while the inventory
named by the second u32 holds exactly one item and uses that item as currency, so the server keeps one
`CurrencyIncursionCorrupt1` (Action `corrupt_item`) in row 71 and the client sends an ordinary 0x71 from it. The use
sets `VaalRuinsCorruptionDeviceUsed`, which turns the altar's Targetable off; the flag is saved in the use's own
transaction, with the item and the spent Corrupt (`GameEvents.CurrencyQuestFlags`). The Corrupt never leaves row 71
(no pick, place, Ctrl+click, sell or trade offer: `GameEvents.RowHoldsItems`) and nothing else goes in; any Corrupt used
sets the flag, so a character gets one corruption, and a Corrupt is refused once it is set
(`GameEvents.CurrencyRefusal`). The
Temple's Altar of Corruption is the same window with 1 and one `CurrencyIncursionCorrupt2` (`incursion_corrupt`), its
gem altar `IncursionGemWindow` (kind 0x1b, the second u32 the inventory) with `CurrencyIncursionCorruptGem`; their rules
are `VaalCorruption.DoubleCorrupt` (Craft of Exile's `locus` and GGG's Corruption Chamber announcement, 2018: two
corrupted implicits, an influenced rare with random sockets, colours and links, or destroyed, one in four each,
uncorrupted items only; the fourth, all sockets white, became all white sockets coloured in 3.29.0) and
`TempleCorruptGem`. What 3.30 changed (Twice Corrupted, the altars on corrupted items, the influenced outcome gone) is
not 3.29's. The Temple area that holds them is not implemented, so they are reached only by the items themselves. A
destroyed target leaves with the currency in one save (`ItemMoves.UseAndDestroy`); Hinekora's Lock refuses to foresee a
destruction.

The Volatile Vaal Orb (`CurrencyHellscapeModValues`, `reroll_mod_values_outside_ranges_hellscape`) is
`VaalCorruption.VolatileCorrupt`, after poewiki and the 3.28.0 to 3.29.0 patch notes.
It drops only as a Forbidden Sanctum deferred reward from the third floor on (`SanctumDeferredRewardCategories` row 36,
`SanctumDeferredRewards` rows 240-242) or from Beyond bosses spawned in a Mirage (a recreated area,
`map_is_djinn_recreated_area`); ordinary Beyond monsters and bosses and the Court of Chaos troves exclude it.
An uncorrupted unique weapon, armour, jewellery or quiver is destroyed 50% of the time.
Otherwise its explicit values are rerolled as a Divine Orb rerolls them, and each explicit mod is then multiplied by its
own 0.78-1.22 (0.01 steps), rounded to the nearest integer.
Only stats with `Stats.IsScalable` on mods without `Mods.IsUnscalable` change, so flags and counts such as Loreweave's
maximum resistance stay in range.
Since 3.29 an item with no such mod is still taken.
A corrupted unique that can be modified while corrupted (Hands of the High Templar) takes it like other currency
(poewiki "Corrupted"); afterwards a Divine Orb on it rerolls the values back into their normal ranges.
Catalyst quality and Heist enchantments scale the stored values afterwards, rounded down, as poewiki describes.
Its `CurrencyUseEffects` burst (the Temple's `CurrencyEffect_IncursionSuperCorruption.bk2`) plays only on a destruction
(a player's retail observation); a kept item changes without it.
A non-unique target gets ItemErrorTargetNotUnique; the other refusals are the Vaal Orb's.
[ESTIMATE: halves round away from zero, and unique jewels and flasks are refused; no source names either.]
Live (2026-12-08): 29 uses gave 14 destructions, and every refusal spent nothing.
A server-side sweep of all 1,386 uniques, 40 uses each, accepted every equipment class and found no value outside the
scaled ranges.

### Eldritch Ichors and Embers (2026-10-30)

`CurrencyEldritchIchor1..4` (Lesser, Greater, Grand, Exceptional), same 0x71/0x72 handler.
`CurrencyEffects.EldritchIchor` delegates to `ItemRolls.EldritchIchor`: a normal, magic or rare body armour, boots,
gloves or helmet gains one Eater of Worlds implicit of the ichor's tier (1-4), replacing every other implicit modifier
except Searing Exarch ones; explicit affixes, quality, sockets, links, rarity and name stay.
The tier selects the `...EldritchImplicitN` row, including the Unique/Pinnacle Presence variants where the base allows.
Uniques, corrupted/mirrored items, influenced items, non-armour classes and unsupported/unmodifiable bases are refused
before spending.
The item stores the implicit in its normal implicit list; no separate dominance state is stored.
The dominant influence is the implicit of the higher tier;
the Eldritch orbs below and the **Orb of Conflict** read it from the tiers.
Conflict raises one implicit a tier and lowers the other; equal tiers are 50/50 and each tier of difference adds 11%
to the lower one rising (at most 94% at 5 against 1), as the wiki says; a 6/6 pair is refused.
The four `CurrencyEldritchEmber1..4` are the Searing Exarch mirror: `CurrencyEffects.EldritchEmber` adds the tier's
Exarch implicit and replaces every other implicit except Eater of Worlds ones, with the same classes, rarity and
admission.
See [the Ichor comparison](../re/eldritch-ichor-coe.md) and [the Ember comparison](../re/eldritch-ember-coe.md).

### Enkindling Orb and Instilling Orb (2026-10-30, verified live)

`CurrencyEnkindlingOrb` and `CurrencyInstillingOrb`, same 0x71/0x72 handler. `FlaskEnchantments.Apply` handles both.

Both are utility-flask currencies: the base's class is `UtilityFlask` and supported, and the item has the `Flask` and
`Mods` components; corrupted and mirrored items are refused. Life and mana flasks, hybrid flasks, tinctures,
non-flasks and unsupported targets are refused before spending.

The chosen enchantment is a normal `ModSection.Enchant` entry. The item's explicit affixes, other implicits, quality,
rarity and name stay; charges are clamped to the enchantment's maximum.

Enkindling uses the five GenerationType 21 rows (Domain 1) with the game's spawn weights 250/100/100/100/100:

- `FlaskEnchantmentSealIncreasedEffect_`: 60-70% increased effect
- `FlaskEnchantmentSealIncreasedDuration`: 80-100% increased Duration
- `FlaskEnchantmentSealIncreasedChargesGained`: 60-80% increased Charge Recovery
- `FlaskEnchantmentSealReducedChargesUsed`: 25-35% reduced Charges per use
- `FlaskEnchantmentSealMaximumCharges____`: +40-60 to Maximum Charges

Every one also carries `Gains no Charges during Effect` (stat value 1). While the enchanted flask's effect runs,
`Game.CanGainFlaskCharges` refuses every charge source (kills, hits, critical strikes, the every-3-seconds
recovery, refills and projectiles); an expired effect no longer blocks, and the paused clock keeps the effect active.
This is absolute and separate from the Ruthless active-flask rule.

Instilling uses the fifteen spawnable GenerationType 22 rows (Domain 1), equal weight: adjacent flask used, reused at
the end of the flask's effect, charges reach full, guard skill used, travel skill used, hit a rare/unique enemy,
frozen, chilled, shocked, ignited, bleeding, poisoned, block, savage hit, life flask used. The sixteenth row,
`FlaskEnchantmentInjectorOnGuardSkillExpired` (`Used when you lose a Guard Skill Buff`), has spawn weight 0 in
3.29.3b and is excluded; the bench has fifteen matching recipes and excludes it too.

Either orb replaces all existing entries in the enchant section before adding one new enchantment. This follows
the replacement instruction on both `CurrencyItems` rows (1164 and 1165). Legacy Harvest/bench flask enchantments
are replaced as well. Unrelated implicits stay. The 3.29.3b client check recorded in the
[Enkindling comparison](../re/enkindling-coe.md) and [Instilling comparison](../re/instilling-coe.md) describes the
previous LocalExile implementation, in which both lines could appear on the same flask.

### Orb of Fusing (2026-10-21, verified live)

`CurrencyRerollSocketLinks`, HASH32 `0xC71BF58D`, uses the same 0x71/0x72 currency handler and 0xbf inventory update.
Captured normal use on item 229: `0071000000010000005B00000001000000E5` (currency stack 91).
Captured Shift use on that item: `0072C71BF58D00000001000000E5000000000100060000`.
The trailing nine bytes of 0x72 name the source inventory (u32 BE) and cell x, y (u16 BE each) of the stack picked up;
the Fusing and Chromatic captures simply name different cells. Tests parse both, split consecutive messages and keep a
partial 0x72 until all 23 bytes arrive.

`CurrencyEffects.Fusing` replaces only link groups. Socket count, colours (including white), gems and their experience,
quality, rarity and mods stay unchanged. At least two sockets and a supported equipment class are required; the
item-level roll cap does not apply to existing sockets. Fully linked 5/6-socket items are protected; 2-4 sockets
may be unlinked. A refused use spends nothing. Normal and Shift uses consume one orb, update the target, refresh
equipped items and persist through the existing inventory path. The new link layout differs from the old one;
the number of links may repeat with different positions. This does not implement support-gem effects.

Initial **approximate** probability model: enumerate all partitions of the socket chain, assign total weights
500/3500/4500/1400/90/10 to largest groups 1/2/3/4/5/6, divide each weight among that group's layouts, then exclude
the current layout. Quality multiplies a layout's weight by `(1 + quality / 100)^(largestGroup - 1)` and is not
consumed. This is a local approximation, not an official probability table; exact chances, corruption and special
item overrides remain open. No extracted-data changes are required.

### Ancient Orb, chisels and the Eldritch rerolls (2026-11-05; local rules)

- **Ancient Orb** reforges an uncorrupted unique piece of equipment (not a jewel, flask or map, poewiki: since 3.20) as
  another unique of its item class and inventory size, never one of the same name (3.29), by the uniques' drop weights
  (estimates); no corrupted or Replica results (`UniqueCatalog.Reforge`). A unique is a result only up to the item's
  level, counted as at least 40 (poewiki: an item level 2 tower shield rolls only Lycosidae, Trolltimber Spire and
  Titucius' Span). Only the item level is kept: quality becomes 0, and sockets, links and the defence roll are rolled
  as on a drop of that level (poewiki; a player's retail report, 2026-12-11: quality 0, new sockets can come linked).
  An item with a socketed gem is refused, our own rule so no gem is lost. A vestigial unique becomes a regular unique
  without the vestigial flag (poewiki).
- **Cartographer's Chisel** and Maven's Chisel reach the map-quality effect through their `CurrencyItems.Action`
  (`add_map_alt_quality`): 20% of the map's AlternateQualityTypes row (`CurrencyEffects.Chisel`/`TryAction`), on any
  tier and rarity since 3.28 (poewiki), unique maps included (live 2026-12-11).
- **Eldritch Chaos and Eldritch Exalted Orbs** reroll or add to a rare's explicits as Chaos/Exalted do, only on an
  item carrying an Eater of Worlds or Searing Exarch implicit, which stays. The **Eldritch Orb of Annulment** is an
  Annulment under the same condition.
  All three act only on the dominant side (Exarch: prefixes, Eater: suffixes, per the `CurrencyItems` text): Chaos keeps
  the other side's explicits and, unlike the other two, ignores "Prefixes/Suffixes Cannot Be Changed" (poewiki.net,
  Metamod); equal tiers are refused before spending.
- **Orb of Unmaking**, used from the bag (C→S 0x58), grants one Atlas passive respec point and is consumed
  (CurrencyItems "Grants an atlas passive skill refund point"; [15](15-progression.md) §2).
- **Orb of Binding** checks the item (normal, not corrupted or mirrored, no socketed gem), rolls it rare as an Orb of
  Alchemy (so no flask), then gives a weapon or armour piece up to four linked sockets: existing sockets keep their
  colour and added ones are White. Anything else the Alchemy takes (maps, logbooks, rings, amulets, belts, jewels,
  cluster jewels) keeps its sockets as they are (an Unset Ring keeps its one). The White sockets, the items taken and
  the refusals follow a player's retail report (2026-12-11).
  The cap is the base's socket capacity plus the item's local maximum-sockets stat; the item-level socket limit does
  not apply (it works below item level 25).
- **Tempering and Tailoring Orbs** (Heist module) add or replace a weapon or body armour Heist enchant: an equally
  likely row of `WeaponEnchantmentHeist*`/`ArmourEnchantmentHeist*` (no weights) up to the item level, never the
  White-socket or all-sockets-one-colour ones (3.29).
  The socket enchants act on the sockets (-3 maximum sockets drops the sockets above the limit, all linked, no colour)
  and the socket orbs, the crafting bench, the Ritual omens (Jeweller, Trichromatism) and Vaal rerolls honour them.
- **Refracting Fog** (Delirium module) rerolls a cluster jewel's small-passive theme among those of its size, the
  current one included (a 3.28 Fog can leave the theme unchanged); the passive count, sockets and every affix stay.
  A later Exalted Orb, Orb of Augmentation or Regal Orb rolls notables of the new theme, so a Fogged jewel can carry
  notables of two themes.
- **Tainted currency** (Chaos, Exalted, Chromatic, Fusing, Jeweller's, Armourer's Scrap, Blacksmith's Whetstone)
  applies only to a corrupted item, which stays corrupted (the client's `CurrencyItems` descriptions): Chaos rerolls
  or strips every non-fractured explicit (rarity drops as far as the fractured mods allow), Exalted adds or removes
  one mod, Jeweller's adds a white socket or removes one (refused with `ItemErrorItemAlreadyFullSockets` at maximum
  sockets), Fusing adds or removes one link of the largest group, the Scrap and Whetstone set a random 0-20% quality.
  Each either-or is 50/50 (the wiki's tested odds for Jeweller's and Fusing; none published for Chaos and Exalted).
  Anything else is refused before spending (`CurrencyEffects.Tainted`). Tainted Mythic Orb, Tainted Divine Teardrop,
  Tainted Catalyst and Tainted Oil are implemented; Tainted Blessing is not implemented yet.

## 6. Equipment on the character: visuals, attributes, gem skills

**What the model wears** is the player's Inventories component (index 8, reader `0x141e22490`, also as a 0x2bc update):
u8 n × (u8 slot, record `0x1424fb090`), then u8 m × u16. The slot is Inventories.dat column 7 (Weapon1 0, Offhand1 1,
BodyArmour1 2, Helm1 4, Gloves1 5, Boots1 6, Ring1 8, Ring2 9, Belt1 10, Amulet1 11). The record: u8 type (**0 = empty**,
nothing more; else the item's ItemClasses row + 1, the weapon type skills check, 11-skills.md §10a), two (u16 ItemVisualIdentity HASH16, u32 TieredMicrotransactions key, u8) references (`0x1424fab70`,
`0x1424fae00`), u8 ItemStances row (`0x1424fb6c0`; the row's ItemStance, else its class's: Wand = 2), u16
ItemVisualIdentity HASH16 (`0x1424fb2e0`; the item's own, not its base type's: a unique has its own model), u8. The Gateway sends every visible slot, empty ones with tag 0: a slot left
out keeps what the model showed before (the unequipped wand stayed in the hand).
The player object's own list does not set how a two-handed weapon is held: after every area load it was held one-handed
(live 2026-10-22). The Gateway sends the same list again as a 0x2bc update right after the player and the skill bar, as
after an equip (verified live 2026-10-22).

**Weapon swap (verified with a live trace, 2026-10-22).** The client sends C→S 0xdd (3 bytes, `0x14216faa0`): u8 the
set it wants (1 the second, sent as "the current set is the first"), then waits (session +0xcfa4 = 1): no other 0xdd
and no skill input (`FUN_14011d9c0`, `FUN_1421660b0`) until the server answers. **S→C 0xde** (u8 flags, dispatcher case
0x42 at `0x1421554b5`) answers: bit 0 is the active set (session +0xcd31, which the inventory panel shows,
`FUN_1408f3520`; a change tells the listeners), bit 1 keeps the wait (+0xcfa4 = 2), else it ends (0). S→C 0x21 carries
the set on entry as its flag bit 0. Watch out: in the dispatcher `0x142150ae0` r13 is the session object + 8, so its
"[r13+0xcd29]" is the session's +0xcd31 and "[r13+0xcf9c]" is +0xcfa4 (a Frida trace of both places showed it; reading
the offsets as they stand had suggested only a reconnect could swap). The panel always shows the hands' rows (Weapon1 /
Offhand1, rows 2 and 3) as the active set and rows 14 / 15 as the other one, under the I / II tab the flag selects
(live 2026-10-22: with only the flag switched, the second tab showed the first set's weapons). So the Gateway answers
0xdd by trading the items of rows 2 ↔ 14 and 3 ↔ 15 (`PlayerInventories.SwapWeaponSets`, saved, ids and cells kept), a
0xbf with the new contents of each of the four, then 0xde with the set and the equipment update.

**Attribute requirements** are checked (`0x1402ceb80`) against `virtual_strength_for_requirements`,
`virtual_dexterity_for_requirements` and `virtual_intelligence_for_requirements` (keys 0x3d1b-0x3d1d), cached on the Player
component by `0x141e86a30`; `global_no_attribute_requirements` (0x2ee3) skips the check and
`global_item_attribute_requirements_+%` (0x51a) scales it. The character panel shows `strength` / `dexterity` /
`intelligence` (575 / 581 / 578), which a UI cache (`0x141e869c0`) reads when it is built. With only those three the
panel said 32 Int while "Requires 14 Int" stayed red. The Gateway sends all six from Characters.dat (BaseStrength …), in
the creation blob and again as 0x1b3 after entering. A gem's attribute requirement is not the item curve: it is the
client's own formula from the SkillGem component (`0x142476710`, [19](19-gems.md) §2), checked against the same three
stats (the socket check at `0x1402cecc8`).

**The class byte** of the Player component is Characters.dat **IntegerId** (Marauder 1, Witch 3), not the row: with row
1 the panel showed Marauder.

**Gem skills:** each active gem socketed in an equipped item grants its skill (SkillGems → the gem's GemEffects variant →
GrantedEffect at the gem's level, `ItemCatalog.GemEffects`; [19](19-gems.md) §3), sent in the Actor skill list after the
default attack. **Support
gems must not be granted:** a support's effect in the list crashed the client in the skill reader (`0x141eee1ba`, via
`0x14219e4c9` → `0x141ef11b5`). Supports and links do nothing yet. Gem skills carry their level's stats and can be cast
([11](11-skills.md) §9–10).

## 7. Start kit, saves and dev command

A new character gets Characters.dat StartSkillGem and StartSupportGem in the main inventory, and in the flask bar two
Small Life Flasks (cells 0 and 1: flask keys 1 and 2) and a Small Mana Flask (cell 4: key 5), and a stack of three
Scrolls of Wisdom in the main inventory's first cell. Its StartWeapons[0], with
two linked white sockets (3.29: a gem fits any colour), is worn
in Weapon1. With `Game_START_WEAPON=ground` it lies on the ground instead, as on the real game's Twilight Strand: `PlayerInventories.StartWeapon` keeps it (in the save as
`StartWeapon`) until it is picked up, and on entering an instance outside towns the Gateway puts it once per character, weapon
and instance (`InstanceState.PlaceStartWeapon`) on the first walkable cell 6 to 20 cells from the spawn
(`AreaLayout.Near`), as a WorldItem like loot. Picking it up (C→S 0x24) clears it in the same save as the item's new cell,
so a crash never keeps it both waiting and in the inventory. A new instance or a Gateway restart before the pickup puts
it there again; so does a new character with a deleted one's name in the same instance (its weapon is another item).
`Game_START_ITEMS=0` starts empty.

The kit is built once, when the character has no save, and saved at once: admission sets the class
(`PlayerInventories.SetClass`) and passes its read-only progress preflight first, because a kit built without the class
would be the Witch's. Without the client tables (`Characters`,
`SkillGems`) and `data/item-types.json` it is empty, the Gateway logs `start kit is empty`, and the character keeps
the empty kit: remove its row from the `characters` table of `data/characters.db` (with the Gateway stopped) to give it the kit
again.

**Saves.** Every inventory change writes the character's items to its row in `data/characters.db` (`CharacterSaves`,
git-ignored): per Inventories.dat row the item ids, cells and items by BaseItemTypes HASH32 with level, quality, charges,
stack size, sockets (with their gems), links and gem experience. A saved character loads from it instead of the start
kit, so items and equipment survive Gateway restarts and logins (live 2026-10-18). The save also holds the skill bar
([11](11-skills.md) §11). How a change is written (SQLite transactions, moves between the character and the stash in
one transaction, what happens when a save fails, saves that can't be read or hold unknown items) is in
[saves](../saves.md).

Each move is one change and one save, so a crash at any moment leaves an item in exactly one inventory: picking up
(`PlayerInventories.PickUp`, C→S 0x28: off its row and onto the cursor), placing or swapping (`Place`, 0x2a), socketing
and unsocketing (0x30, 0x2f) each change everything under one lock and then write the file once. Items on the ground are
not in the save ("Open"), so dropping one takes it out of the save, and a disconnect loses it (#5). Tests:
`tests/GameServer.Gateway.Tests`.

`/item <BaseItemTypes row, Id or name> [count]` adds items to the main inventory; types with a Sockets component get two
linked sockets, mostly white with the item-level colour chance of "Socket colours (3.29)" above, in the colour
proportional to their attribute requirements (ComponentAttributeRequirements).
`/sockets [colours]` (`SocketLayout.cs`, verified live 2026-10-25) sets the held item's sockets and links.
Letters R, G, B, W are linked within a word and unlinked between words: `/sockets RRGBBB` is a 6-link, `/sockets RRG B`
a 3-link and a single (dashes are ignored, so `R-R-G-B` works too); without colours it shows the layout.
It allows up to the base's `CurrencyEffects.SocketCapacity`, whatever the item level; rings, amulets and other classes
without one are refused.
`Game_SOCKET_CAPACITY=1..6` (dev, read by `/sockets`) replaces that capacity for socketable bases, ignoring class and
dimensions: a 6-link wand (a wand's own capacity is 3) is possible with the flag, and a base without a Sockets
component is still refused.
Socketed gems stay in their sockets and take the new colour; a layout that would remove a socket holding a gem is
refused.
The cursor item is replaced through 0xbf like `/mod`.

## 8. Life and mana flasks

**C→S 0x70** (6 bytes, live 2026-10-20): a flask key. u32 big-endian, the flask-bar cell (0 for key 1 … 4 for key 5).
Inferred from presses of the start kit's flasks (cells 0 and 1 sent 0 and 1), not read from the client's serializer. The
client changes nothing by itself: no charges, no recovery until the server answers.

The Gateway (`UseFlask`, `Flasks.cs`, `FlaskRecovery.cs`) takes the flask in that cell of the flask bar (Inventories row
11). Its base use comes from the tables (`ItemCatalog.FlaskOf`): Flasks.dat LifePerUse / ManaPerUse over RecoveryTime
(tenths of a second) and ComponentCharges PerCharge of MaxCharges. Small Life Flask: 70 life over 3 s, 7 of 21 charges;
Small Mana Flask: 50 mana over 3 s, 6 of 24. A use with fewer charges than it needs (§8b), or while dead, does nothing.
Before spending charges, recovery flasks also need room in a pool they restore: life below maximum for life flasks,
mana below the **unreserved** cap for mana flasks; a hybrid needs either of its pools below its cap.
When those pools are full, the Gateway sends `0x263` result `0x4e2`, without spending/saving charges, adding a buff,
restarting an existing recovery effect, or playing the drinking sound; the refusal carries the authoritative pool.
The refusal result was captured from the official 3.29.3b client; the native UI suppresses its failure sound for `0x4e2`.
Otherwise:

1. The charges are spent (saved with the next inventory save or checkpoint, [saves](../saves.md)), and the flask goes
   to the client again (S→C 0xbf: the item removed and added with its new Charges, same id). S→C `0x263` then confirms successful use and triggers the native drinking
   sound (details below).
2. Its recovery (`FlaskRecovery.For`, as the pinned Path of Building `Item.lua` and `CalcPerform` do) starts with
   base amount times quality, local amount modifiers, the matching character amount modifiers and flask effect.
   The low-life more factor is separate from flask effect: their contribution is the effect factor plus the low-life
   factor minus one, at half life or less. The instant fraction is applied to that amount before global duration.
   Only the remaining over-time amount receives the character duration factor described below; longer global
   duration recovers for longer at the same rate and does not increase the instant part.
   Life and Mana periods are calculated independently: base seconds times the local duration factor times the
   global duration factor, divided by the local recovery-speed factor, generic character
   `flask_recovery_speed_+%` factor and matching `flask_life_recovery_rate_+%` / `flask_mana_recovery_rate_+%` factor.
   Those rate factors multiply. A hybrid retains both amounts and separate durations; accelerating Mana does not
   accelerate Life. Recovery quality affects amount; utility quality affects duration (§8a).
   The partial-instant mods (50%), "Instant Recovery" and "Instant Recovery when on Low Life" give that part
   at once. Mods that remove a percentage of recovery from the other pool apply on use, never reducing Life below 1.
   "Mana Recovery occurs instantly at the end of Effect" gives the Mana when its effect ends; effects not removed at
   a full pool stay out of the queue. The extra-Life suffix adds its own ten-second effect based on the flask's total
   Life recovery. A flask whose asynchronous charge send ends with the player dead recovers nothing
   (`FlaskRecovery.Instant`); it must not restore the player to 1 Life.
3. Each recovery component's buff goes on the player (S→C 0x1c1): BuffDefinitions row 5 `flask_effect_life` ("Healing")
   and/or row 9 `flask_effect_mana` ("Regenerating Mana"). A hybrid installs both with their independent rates,
   durations, queues and end/full-pool lifetimes. Both are invisible, cancelled on death and removed once their pool is full.
   Both rows are `IsRecovery` (+0x7c), so 0x1c1 carries one u32 per GrantedStats entry: the recovery per minute
   (`base_life_recovery_per_minute_from_flask`, 70 × 60 / 3 = 1400 for the Small Life Flask). Live 2026-10-20: without
   that value the client misread the message and showed no life change from then on, although the server sent every
   0x1b1. `Game_FLASK_BUFFS=0` recovers without the buffs. The buff carries the duration in flags bit1's field, which
   the reader `0x141fe6090` keeps as an **f32 in seconds** (+0x68; without the bit it is +infinity, `0x14015a9b0`), and
   the flask-bar cell as its source skill (u16 +0x60) (`Flasks.Buff`). Until 2026-10-25 a u32 3000 (milliseconds) went
   there, which the client read as a float of almost 0 s. `Game_FLASK_BUFF_DURATION=0` sends no duration. The life orb
   rose as before with the f32 duration (live 2026-10-25); the life and mana buffs are invisible and draw no timer bar.
4. `StartResourceRecovery` adds the recovery evenly by the clock, every 16 ms while a flask recovers, and sends each whole
   point at once (S→C 0x1b1): the orb rises by +1 about every 43 ms for a Small Life Flask, not in the player tick's 250
   ms steps of 6 (live 2026-10-20: those looked jerky). Recovery flasks queue (poewiki: "Recovery flasks queue up if
   multiple flasks are active. The effect with the highest regeneration rate is always applied first"): of the life (and
   hybrid) effects only the fastest recovers while the others wait with the rest of their time, the mana ones likewise
   (`Flasks.Effects`); a second use of the same flask queues another effect. Enduring ("Effect does not Queue"), the
   character's "… Flask Effects do not Queue" for its kind of flask, and the suffix's extra life run on their own. The
   buff comes off (S→C 0x1c2) when the time is up, the pool is full (unless it stays), or the player dies.

Character duration is resolved once from raw inputs by `PanelStats.FlaskDurationIncrease`:
`G = flask_duration_+% + flask_duration_+%_per_level * actual player level`, with global factor `1 + G / 100`.
Both actual use handlers capture the character stats and level together before the asynchronous charge-spend send.
They use the actual character level, not a gem level or an arbitrary `level` stat. The displayed
`virtual_flask_duration_+%` seed or developer replacement does not feed back into recovery or utility duration.
The panel's signed coefficient uses the same raw sum; its source rules are in
[11-skills.md](11-skills.md#14-character-panel-sums). Existing nonpositive-duration policy is unchanged and unproved;
the earlier controls cover positive runtime factors.

Actual recovery and utility uses now resolve global effect separately through `FlaskEffectScaling`:
`E = flask_effect_+% + actual player level * flask_effect_+%_per_level`. Captured level is clamped to 1–100; the two
raw inputs are read once with wide intermediates. Local effect and applicable magic-utility effect join this additive
bucket. The existing multiplier is `max(0, 100 + E + local + applicable magic) / 100`; no upper balance cap is added.
Recovery flasks ignore the magic-utility-only source, and normal utility flasks ignore it too. The raw character
keys 1784/20244 remain raw; the resolved amount is not written back into publication or mistaken for a new panel row.

Native Nevalius source rows 4969/36939 provide -60 plus +1 per player level, without Hardmode overrides: the global
coefficient is -50/-40/+40 at levels 10/20/100. The next use consumes the new level/source snapshot; an active utility
keeps its captured stats. Recovery quality, amount, rate, instant fraction and low-life more stages keep their
existing order. Duration remains separate. Utility flags and independent Onslaught values are not effect-scaled.
Individual utility stat projection keeps round-to-two-decimals then truncate and saturates only the native integer
representation; strongest-effect magnitude comparison uses a wide signed value. This does not harden every
later stat/pool sum against arbitrary extreme developer inputs. Existing fractional-duration conventions, including
unrounded local-duration intermediates, are not an official rounding claim.

All 39 new pure/real-handler cases pass, including native source removal, raw zero overrides, instant/partial/
low-life recovery and local/magic composition in both modes. Combined with self-duration tests, the focused batch
passes 53/53 and full Gateway 3710/3710 with no skips. Prior unchanged Core 648/Data 37 runs remain applicable
(4395 applicable cases, not all newly rerun). Full-run diagnostics retain five actual unobserved disposed-stream
task faults: four `MonsterKilled` and one `NotifyMonsterHit` → `AreaSkillHit` → `LaunchProjectile`; none mentions the
new calculation paths. Test passes are not a fault-free background-execution claim. That automated checkpoint did not
establish native coverage, legal named-unique acquisition or native item-tooltip treatment of per-level effect.

Subsequent live controls (2026-10-27, source `6bbae87`) verify eight positive per-level-effect uses at actual levels
10/100 in Standard/Ruthless. Fresh owned Default Attack records and natural DPS getter frames bind raw keys
1784 = -60 and 20244 = 1, attributes 114/114/132, and Life/Mana maxima 215/160 or 1295/700 before each use.
The native modifier vectors use controlled carriers; the new qualifier is an in-range +100 all-attributes vector.
This does not establish legal acquisition of the named uniques or validate the preserved historical +200 qualifier.

| Mode | Level | Small Life: rate per minute / seconds | Observed Life gain / fixed amount | White utility: final stat / seconds |
|---|---|---|---|---|
| Standard | 10 | 700 / 3 | 34 / 35 | movement speed +20% / 6 |
| Standard | 100 | 1960 / 3 | 97 / 98 | armour +2100 / 6 |
| Ruthless | 10 | 700 / 3 | 34 / 35 | movement speed +20% / 2 |
| Ruthless | 100 | 1960 / 3 | 97 / 98 | armour +2100 / 4 |

Each Life use spends 7 of 21 charges; each utility use spends 30 of 60. Life endpoints remain uncapped and satisfy
the original one-integer publication boundary; they do not establish official fractional rounding. Recovery strength
is present in the installed recovery-buff vector. Non-recovery utilities instead publish strength through final
character stats: movement key 245 or armour key 243. Their decoded buff vector `[0]` accompanies the timer and is
not strength evidence. Same-owned, explicit-present character samples show 0 -> the fixed strength -> 0, with no
contradictory value or positive recurrence. Native install/removal, row, slot and exact float32 duration are checked
separately; relative clocks from different observer scripts are not compared.

The first launch incorrectly used `Game_PLAYER_ATTACK=0`, which selects an invalid default effect rather than
disabling attacks; it was restored and retained as unproved. The fresh run selects `PlayerMelee`. Original verifier
failures are also retained: the stage acknowledgment has two documented advisory fields absent from its captured
identity, and the original utility expectation used the recovery-value channel. Separately reviewed verifier
revisions bind every canonical stage field/journal acknowledgment and check the proper final-stat channel without
changing the fixed strengths. The utility channel correction was declared after the Standard captures and before
the Ruthless uses; verifier code/review was completed after capture. Earlier 18 whole-zero controls remain UNPROVED.
All test stock, cells and charges were restored, representative level100 relogs passed in both modes, and the
post-run audit preserved all eight identities, both original probes, both stash banks/40 tabs and untouched level20
saves. Only normal participant last-played timestamps changed. Source/build/input hashes held, observers detached,
the client closed, and the normal `data/characters.db` services were restored. Source removal/zero next-use controls,
active-use source changes, local/magic composition, named-unique acquisition and tooltip parity remain separate.
Local receipts are under `artifacts/issue75-completion/flask-effect2-native/` (captures, operation journal, verdicts
and cleanup), `flask-effect2-native-assessment/` (frozen policy and reviewed verifier revisions), and
`flask-effect2-native-preservation/post-run-audit.json` (the independent preservation audit). These are separate
from the earlier native panel/duration batch below.

The preceding integrated panel/duration batch passed 55 new and 80 existing focused cases and full Gateway 3657/3657.
Prior Core 648/Data 37 runs remain applicable because those sources are unchanged (4342 applicable cases).
The combined native assessment has 40 completed controls: 22 complete PASS (12 positive source cases, six utility
uses and four Life uses), while 18 complete zero controls remain UNPROVED. The six panel fields total 138 VERIFIED
and 42 UNPROVED verdicts, including retained observations and clearing/restoration/relog transitions. Missing or
contradictory zero witnesses remain failures of proof; they are not counted as hidden-zero rendering.

Six actual utility uses match their fixed duration fields, including the native +30% local-duration modifier at 100:

| Mode | Level 10 white Quicksilver | Level 100 white Granite | Level 100 local-duration Granite |
|---|---|---|---|
| Standard | 13.8 seconds | 3 seconds | 3.9 seconds |
| Ruthless | 4.6 seconds | 2 seconds | 2.6 seconds |

Four actual Life uses also match their original prospective observation bounds. At level 10 the fixed amount is
161 over 6.9 seconds: Standard observed +160 and Ruthless +161. At level 100 it is 35 over 1.5 seconds: both modes
observed +34. These satisfy the original one-integer publication boundary; the discrepancy is retained and is not
an official rounding claim. The separate ordinary heal/hit/use bootstrap was captured once per control.

The final recovery3 session logged out/detached cleanly with 769 frozen inputs unchanged, preserved original saves
and all six canonical full inventories, and was followed by parent-verified client closure and normal
`data/characters.db` restoration. Earlier recovery1 binding failures, recovery2 Life-readiness failure and its vendor
response failure remain recorded separately. These results do not prove every zero row, legal acquisition of the
controlled modifier carriers, a complete on-kill engine or the full native matrix.

Raw `charges_gained_+%` sources resolve into `flask_charges_gained_+%` once before charge awards.
An explicit developer virtual replacement, including zero, keeps precedence. The resolved character factor then
multiplies the flask's local charge-recovery factor, preserving fractional carry and saturating extreme whole awards.
The source LocalExile revision also tested Ruthless active-utility prevention and its exception; those private
game-mode mechanics are not part of this branch. Current ordinary-mode charge awards keep the same source formula.
Formula evidence comes from the reference library's pinned PoB `16de4b82` `CalcPerform`/`Item.lua` and the saved Flask
page, with native Stats/Mods/BuffDefinitions identities checked locally. Automated real-handler controls cover both
modes, hybrid queues, full/end/death, instant and delayed Mana recovery. All 24 native controls pass across Standard
and Ruthless: actual installed Life/Mana buff components, rates/durations, independent expiry, resource curves and
charge awards. The native handler exposes its bounded installed-pointer vector at +0x160/+0x168; read-only
observation checks instance +0x9c and inactive flag +0xd0 bit 0x10 after natural add/remove handling.
The hybrid control installed 1200 Life/minute for 5 seconds and 1680 Mana/minute for 2.5 seconds; Mana ended first.
Ruthless preserved spent charges in town and the ordinary Nessa interaction refilled them before further controls.
Source/runtime hashes, original saves and inventory contents held, allowing flask charges and native move IDs.
Evidence: `artifacts/issue75-completion/flask-native/verified-matrix.json`, including preserved setup failures.
Queued native timer/predictor presentation and exact official-server arithmetic/rounding remain unmeasured.

## 8a. Utility flasks

A flask key (0x70) on a utility flask goes to `UseUtilityFlask` (`Modules/Core/Game/Flask/UtilityFlasks.cs`, `UtilityFlasks.cs`).
Everything comes from the tables (`ItemCatalog.UtilityFlaskOf`): the Flasks.dat row names the flask's BuffDefinitions
row, its BuffStatValues (one value per StatsKeys entry of that row) and its duration (RecoveryTime, tenths of a second);
ComponentCharges gives its charges. This branch uses RecoveryTime, matching the pinned ordinary-mode bases:
Quicksilver and Granite both last 6 seconds. The historical LocalExile Ruthless checks used RecoveryTime2 (2 and 4
seconds respectively); mode-specific catalog selection is outside this port. Duration modifiers apply to the ordinary
bases listed below.

| Flask | Buff (row) | What it does here | Duration, charges |
|---|---|---|---|
| Quicksilver | flask_utility_sprint (121) | base_movement_velocity_+% 40 | 6 s, 30 of 60 |
| Granite | flask_utility_ironskin (120) | base_physical_damage_reduction_rating 1500 | 6 s, 30 of 60 |
| Jade | flask_utility_evasion (124) | base_evasion_rating 1500 | 6 s, 30 of 60 |
| Ruby / Sapphire / Topaz | flask_utility_resist_fire / _cold / _lightning (117-119) | resistance 40, maximum resistance 5 | 8 s, 20 of 50 |
| Amethyst | flask_utility_resist_chaos (122) | base_chaos_damage_resistance_% 35 | 6.5 s, 35 of 65 |
| Bismuth | flask_utility_prismatic (127) | base_resist_all_elements_% 35 | 8.5 s, 15 of 40 |
| Basalt | flask_utility_stone (125) | basalt_flask_armour_+%_final 20 (more armour); taunts monsters within 30 cells for 3 s | 8 s, 40 of 60 |
| Stibnite | flask_utility_smoke (128) | stibnite_flask_evasion_rating_+%_final 20 (more evasion); a smoke cloud of 16 cells that blinds | 8 s, 40 of 60 |
| Diamond | flask_utility_critical_strike_chance (116) | critical_strike_chance_+% 100 | 6 s, 20 of 40 |
| Quartz | flask_utility_phase (123) | base_spell_suppression_chance_% 10, phasing | 6 s, 30 of 60 |
| Sulphur | flask_utility_consecrate (129) | damage_+% 40; consecrated ground of 18 cells | 8 s, 40 of 60 |
| Silver | flask_utility_haste (130), invisible | Onslaught (row 215): attack, cast and movement speed 20 each | 6 s, 40 of 60 |
| Gold | flask_utility_rarity (131) | base_item_found_rarity_+% 30: rarer drops | 5 s, 60 of 80 |
| Aquamarine | flask_utility_aquamarine (126) | base_frozen_effect_on_self_+% −60: character panel only | 8 s, 20 of 50 |
| Corundum | flask_utility_stun_protection (1888) | stun_threshold_+% 30: character panel only | 7.5 s, 20 of 50 |
| Iron | flask_utility_ward (132) | base_ward 200; paid use restores Ward immediately | 4 s, 40 of 60 |

The Silver Flask's buff has no stats, only the flag `silver_flask_display_onslaught`; the Gateway also puts `onslaught`
(row 215) on the player with the values of BuffTemplates `MapModPlayerOnslaught` (20, 20, 20). How each buff stat counts
is `UtilityFlasks.SupportOf`: modelled (the pools, the walk, drops, damage), only the character panel (ailments, stun
and unsupported curse/ailment effects), or Ward.
The same buff comes from a kill (`OnslaughtOnKill.cs`): `chance_to_gain_onslaught_on_kill_%` for
`onslaught_time_granted_on_kill_ms` (4 s when 0, as its stat description reads), the `_for_4_seconds_%` and
`_for_10_seconds_%` chances, and `onslaught_buff_duration_on_kill_ms` always. Each rolls on its own and a gain never
shortens one running. Its stats are this buff's (Ruthless' template has no movement speed) at the character's
`onslaught_effect_+%`, as more sources of `buff 215` in `UtilityStats`, so with a Silver Flask's the stronger counts once.
They apply only once the client has been sent the buff (0x1c1, the countdown at +0x68), then the pools, walk, stats and
skills go out; a running flask's Onslaught hides the kill's icon, and expiry or death takes it off (0x1c2).
Ward flat/increased bonuses feed the authoritative pool through `UtilityFlasks.Apply`.
After a successful charge payment and effect start, `local_flask_restore_ward` restores broken Ward immediately.
Stat projection, refused uses and ordinary effect refresh never restore Ward.
Native selected Antiquarian spent 40 charges and restored 502 Ward, returning to 22 after the four-second effect.
See [the Ward model and native evidence](../game/antiquarian.md).
Every utility flask spends its charges and shows its buff and bar.

A use:

1. is refused while dead, with fewer charges than a use needs, or while **this flask's** effect still runs (as in the
   game; the log says how long is left). Another flask of the same kind keeps its own timer: poewiki ("Effects of
   flasks"): "When creating multiple of the same (non-recovery) flask effect, each effect has an independent duration,
   and only the strongest applies"; different effects stack. So per effect (a buff row, or a "during effect" mod's stat)
   and stat the largest value applies (`UtilityFlasks.Strongest`, as Path of Building's mergeBuff), and when it ends the
   other one's rest applies again;
2. spends the charges (S→C 0xbf, as for life flasks);
3. puts the buff on the player (S→C 0x1c1, `Flasks.Buff`): f32 duration in seconds at +0x68 and the flask-bar cell as
   the source skill (+0x60). The client draws a bar under that flask that drains over the duration (live 2026-10-25;
   with source skill 0 the bar ran under the first flask whatever flask was used; flags bit0's fields, the stacks and
   the source object do not move it). Flask buffs (BuffCategory 4) do not show in the buff row; Onslaught does, with its
   countdown;
4. adds the stats to the pools: `PoolsFor` calls `UtilityFlasks.Apply` (resistances and their maxima, flat armour and
   evasion raised by their increases, increased armour and evasion, the Basalt / Stibnite more multipliers on top of
   Determination's and Grace's, movement and attack speed, critical strike chance, spell suppression) and
   `CharacterPlayerStats` adds `UtilityFlasks.RawStats` (the maximum resistances, which the client adds to its own 75;
   increased critical strike chance; increased damage; cast speed; item rarity; phasing; the panel-only stats).
   `ApplyMovementSpeed` changes the walk estimate (Quicksilver: 37 × 1.4 = 51.8 cells/s) and the stats go to the client
   (S→C 0x1b3: `movement_velocity_+%` 40 reached the client's stat setter `0x1424d65c0`, live 2026-10-25). So
   `/defences`, `/resistances`, `/hit` and the character panel see them. The effect starts and ends under the
   connection's Monsters lock with the pools recomputed in the same block (`UtilityFlasks.Start` / `EndDue`), as every
   pools writer takes it (`SendEquipment` too, which now also applies the walk speed);
5. makes what the flask's implicit makes (`FlaskGrounds`, §8a below);
6. ends when its time is up, by the connection clock (`RunUtilityFlasks`, every 16 ms while any runs; a pause stops the
   clock, so it holds), when its flask leaves its cell of the flask bar, or at death: the buffs come off (S→C 0x1c2) and
   the stats and movement speed go back. An area change starts a new connection without the effect. The ticker starts
   before anything is sent and a failed step is logged and retried; however it exits, the next use starts one again
   (`Effects.TickerExited`). That the effect ends when the flask leaves its cell is **not confirmed by any source**
   (poewiki, the Fandom mirror, Path of Building and the forum don't say): `UtilityFlasks.EndsWhenFlaskLeavesItsCell`;
   flip it if the real game keeps the effect running.

Duration and effect follow the pinned Path of Building `Item.lua`/`CalcPerform` model. Utility duration is base
seconds times the item-local duration factor, the character global duration factor from §8, quality, and the
`local_flask_duration_+%_final` factor. Item-local and global increases multiply; they are not one additive bucket.
For example, a 6-second base with 30% local and 20% global duration lasts `6 * 1.3 * 1.2 = 9.36` seconds before
quality or local more modifiers. Quicksilver with only 20% quality remains 7.2 seconds in ordinary mode.
The raw global sum includes the per-player-level source once and ignores the virtual display seed.
Effect uses §8's raw flat-plus-player-level resolver, adding local effect and `magic_utility_flask_effect_+%` only
on a magic utility flask. A flask's Onslaught takes that effect too, added to the character's `onslaught_effect_+%`
(wiki Silver Flask and Onslaught: flask effect applies to Onslaught a flask grants since 3.20). Values use the existing PoB `ScaleAddMod`
rounding projection with final integer saturation; that representational guard is not an upper balance cap.
Global duration, local duration and effect are distinct operations. The new per-level effect source does not establish
all unique acquisition/conditional mechanics, native tooltip behavior or official fractional duration rounding.

The "during effect" suffixes (`UtilityFlasks.DuringEffect`) count while the flask runs, scaled by its effect: increased
armour (`local_flask_armour_+%_while_healing` → `physical_damage_reduction_rating_+%`), increased evasion, movement
speed, additional elemental resistances, increased critical strike chance, increased Ward, and Dying Sun's increased
area of effect (`base_skill_area_of_effect_+%`) and additional projectiles (`number_of_additional_projectiles`), and
Oriath's End's kill explosion chance; on life, mana and hybrid flasks the same list counts while that use's own recovery
runs, ending early when the pools fill (`UtilityFlasks.RecoveryDuringEffects`: Divination Distillate's rarity, quantity,
light radius and resistances). Unique flask mechanics on top: Bottled Faith's ground has tripled radius, and ground
created during its effect keeps its increased damage taken for enemies on it, with its crit chance against them read
per target at the hit (`Game.GroundCritical`, computed with Rational Doctrine's profane increase); Cinderswallow Urn's
ignites during the effect retain damage taken individually until they end, and a corpse the player consumes while still
ignited recharges it (paid by the flask-charge loop); Rumi's block adds before increased block; Stormblood lets a critical strike's every damage
type count for shock, chill, freeze, sap and brittle; Replica Rumi's Petrified sets action speed to 0 during the
effect (an action-speed floor lifts it) with the flask_petrification buff; Starlight Chalice inflicts Fire, Cold and
Lightning Exposure on nearby enemies on use; the
ailment, stun and curse ones (avoid, reduced effect or duration on you, immunities, "chance to Freeze, Shock and
Ignite", stun recovery) reach the character panel only; life and energy shield leech are not applied (leech is not
modelled).
Oriath's End scales through the secondary-damage path; its explosions use the shared kill-explosion radius and art
and apply no elemental ailments, as in the official client (checked live).
A unique flask also shows its own BuffDefinitions rows beside the base flask's buff (`Game.UniqueFlaskBuffRows`): the
visible row named after the unique (Words wordlist 6, "The " dropped for Overflowing Chalice), and for Vessel of Vinktar's
per-mod rows, Lavianga's Cup (Lavianga's Spirit), Zealot's Oath, Eldritch Battery and Rumi's Concoction on Replica Rumi's
Concoction, the row of its local stat. No client table links them; no capture shows what retail sends.
Cinderswallow's damage-taken qualifier through ignite proliferation remains unverified.

With `flasks_apply_to_your_linked_targets` (Paladin's Field Medicine), a non-unique utility flask also puts its buff
and the Silver Flask's Onslaught (0x1c1, the player as source, the flask's duration) on each of the player's linked
targets, and takes them off (0x1c2) when the effect ends or the target goes (`FlaskToLinkedTargets`,
`LinkSkillsTick`). There its stats are scaled by the flask's own increased effect only, not by the player's "applied
to you" `flask_effect_+%` and `magic_utility_flask_effect_+%` (Path of Building's `effectIncNonPlayer`). A minion
target's walk takes their `base_movement_velocity_+%`: the server's speed and the client's `movement_velocity_+%`
(0x1b3 on the minion) change together (`MinionFlaskSpeedLocked`). Their other stats have nothing to act on or are
not applied ([Paladin](../game/paladin.md#link-skills)).

**What some flasks and Rational Doctrine make** (`FlaskGrounds.cs`, `Modules/Core/Game/Flask/FlaskGrounds.cs`), from their implicit
mods or the jewel's stats, where the player or the struck monster stands (radii in cells):
- Stibnite (`local_smoke_ground_on_flask_use_radius` 16): a smoke cloud. Hostile monsters standing in it (not the
  player's minions) are blinded (buff 179 `blinded`): 20% less accuracy against the player (`MonsterSwing`) and 20% less evasion against the player's attacks
  (Path of Building's Blind; the tables have no default value for it). Live: Hillock's accuracy 14 → 11.
  The same Blind as a passive's blind aura (`Game.Blinded`, [11](11-skills.md) §12); each keeps its own buff.
- Sulphur (`local_consecrate_ground_on_flask_use_radius` 18): consecrated ground. Standing on it the player regenerates
  5% of maximum life per second (`life_regeneration_rate_per_minute_%` 300) and curses are 50% less effective (Path of
  Building; the stat's reminder text), with the `ground_consecration` buff (208) and the stats sent again.
  `consecrated_ground_effect_+%` raises both (PoB CalcPerform: 50% gives 450 and -75), and
  `your_consecrated_ground_effect_lingers_for_ms_after_leaving_the_area` keeps the buff and stats for that long after
  the last moment any of the player's grounds covered him (left, or the ground ended); a death ends it.
- A stationary player with `consecrated_ground_while_stationary_radius` (or its Strength or Crusader variant, the
  largest as the client's 0x1428db1d0) has one consecrated ground of that radius where he stands: made when his walk
  ends, removed (0x2bd) when he walks, dies or is in a town. `RunPlayerTick` starts the ticker while the radius is set.
  Rational Doctrine's `consecrated_ground_while_stationary_radius_if_highest_attribute_is_strength` is that Strength
  variant; `your_consecrated_ground_effect_lingers_for_ms_after_leaving_the_area` keeps its effect on the player for
  the listed time after he leaves the ground.
- Rational Doctrine's `profane_ground_on_crit_chance_%_if_highest_attribute_is_intelligence` (25%) creates profane
  ground where the critically struck monster stands, when Intelligence is the highest attribute (ties count). The ground
  lasts 4 s, and `your_profane_ground_effect_lingers_for_ms_after_leaving_the_area` keeps its effect on monsters for
  the listed time after they leave it. Monsters on it get the `ground_profane_enemy` buff (1569): hits against them
  have 100% increased critical strike chance (`ProfaneCritIncrease`) and curses have 10% increased effect on them.
  The ground's art is GroundEffects' `Profane` row; `RunFlaskGrounds` adds and removes the buff with the same ticker.
- Basalt (`local_flask_taunt_enemies_on_use_radius` 30): taunts the hostile monsters around for 3 s (the reminder
  text), through the player's shared taunt (`TauntLocked`, [11](11-skills.md) §12), which shows `taunted` (408).
  Row 408 is IsRecovery, so its 0x1c1 carries `taunt_target_id` and `is_taunted`; the flask used to send it without
  them, which the 0x1c1 reader (0x141fe6090) reads past the end of the message.
  With one player, the taunt matters only for `taunted_enemies_damage_taken_+%` (Paladin's Bring the Battle).
- Aquamarine's chilled ground (`local_flask_chilled_ground_on_flask_use_radius` 28) is not made: chilling monsters needs
  their slower walks and attacks to match on the client, which is not done. The ground shows the GroundEffects art
  (`ground_effects_v2/consecrated/consecrated_01.ao`, `smoke_blind/smoke_blind.ao`) as an effect object (`EffectObject`)
  scaled from GroundEffects __col4 (taken as the art's radius in world units) to the radius; live, the consecrated
  ground's ring and light show, the smoke cloud's art does not show. Flask grounds last as long as the flask's effect
  (the tables give no duration for them); Rational Doctrine's profane ground lasts 4 s. `RunFlaskGrounds` looks every
  100 ms of game time.

**Quartz Flask's phasing.** The client's Pathfinding keeps "Phase Through Objects" (+0x52e) from the player's
`virtual_phase_through_objects` (`0x141ea3618`) and picks its blocker filter with it (`0x141e81e6c`). The Gateway sends
`virtual_phase_through_objects` 1 while a Quartz Flask runs (live: the client's stat setter got 1), and its walk
estimate then does not count monsters as blockers (`Player.Phasing`), nor plain stationary bodies such as stashes. Which
stationary bodies still block is in [07](07-latency-visibility-movement.md) §5 ("Phasing removes").

**Gold Flask's rarity.** The player's increased rarity of items found (`base_item_found_rarity_+%` 30 from the buff,
`item_found_rarity_+%` from gear and passives) multiplies the magic and rare chances of dropped equipment
(`ItemDrops.WithIncreasedRarity`); the drop table's own chances stay ours (§5, [15](15-progression.md) §3).

Live 2026-10-25 (OfflineWitch; a key press, then the control bridge's `flask:use`, with Frida on the client's stat
setter): Quicksilver spent 30 of 60 charges, the client's `movement_velocity_+%` went 0 → 40 → 0 after 5.94 s, and a
second use 2.5 s in was refused; two Quicksilvers, a plain one and one with Alchemist's (25% increased effect, 25%
reduced duration) and the 14% movement suffix: 40 → 67 (max(40, 50) + 17) → 40 when the stronger ended at 4.5 s → 0 at 6
s, both bars draining; Ruby: Fire 13% → 53% (maximum 75% → 80%), `/hit fire 1000` took 470 instead of 870; Sapphire and
Topaz: cold and lightning 53%, maxima +5; Granite and Jade: armour 0 → 2145, evasion 16 → 1636, then Basalt on top:
2574; Amethyst and Bismuth: all elements 48%, chaos 43%; Diamond: the client's main-hand critical chance 16.60%;
Quartz: spell suppression 10%, `virtual_phase_through_objects` 1; Sulphur: the ground's art, the client's life
regeneration 15090 → 24840 per minute on it; Stibnite: monsters blinded in the cloud, accuracy 14 → 11, the player's
evasion 46 → 55; Basalt: two monsters taunted; Silver: the Onslaught icon with its countdown, attack and cast speed 5% →
25%; Gold, Corundum, Aquamarine: rarity 30%, stun threshold 30%, frozen effect −60% on the client; Iron: its buff and
bar for 4 s; a pause of 9 s during Quicksilver: it ended only after the resume, 6 s of game time in all; death ended
Quicksilver at once and a use while dead was refused; `/goto 1_1_town` during Ruby: 13% again in town; picking Basalt up
off the bar ended its effect at once. Not seen live: the client actually walking faster or phasing through monsters (the
bridge cannot make it walk), the tooltip's duration with quality.

**Mageblood:** while the unique belt is worn, the leftmost (Foulborn: rightmost) magic utility flasks apply their
effects permanently without charges or a duration (`Game.Mageblood`, §2e); using them is refused, and the character's
stats are re-sent when the bar changes.

## 8b. Flask charges

`FlaskCharges.cs`, `Modules/Core/Game/Flask/FlaskCharges.cs`; poewiki (Flask, "Flask charges").
- **Per use and maximum**: charges used = floor(base × (1 + the flask's `local_charges_used_+%`)), then × (1 + the
  character's `flask_charges_used_+%`), floored; maximum = base + `local_extra_max_charges` (Path of Building Item.lua).
- **Kills** give every flask 1 charge × (1 + the monster rarity mod's `monster_slain_flask_charges_granted_+%`: Mods.dat
  MonsterMagic6 +250, MonsterRare6 +500, MonsterUnique6 +1000), that is 1 / 3.5 / 6 / 11 as poewiki gives them. Acts 6
  to 10 and maps give fewer (poewiki) by an amount the tables don't give; that is not applied. A variety's own
  positive `monster_slain_flask_charges_granted_+%` (its Mods.dat rows) adds to the rarity's and gives charges even
  without experience and items (`KaomArcherEmerge`). Negative rows and values in monsters' .ot files are not applied.
- **Every gain** is × (1 + the character's `flask_charges_gained_+%`) × (1 + the flask's `local_charges_added_+%`,
  "increased Charge Recovery"), which "stack multiplicatively"; partial charges are kept to two decimals per flask
  (`FlaskCharges.Carry`, for the connection: they are not saved).
- **Critical strikes the player deals** (a hit that landed on a living monster): a flask's own "#% chance to gain a
  Flask Charge when you deal a Critical Strike" (`local_recharge_on_crit_%`) gives it one; the character's
  `gain_flask_chance_on_crit_%` (a chance of one) and `recharge_flasks_on_crit` ("Gain # Flask Charges when you deal a
  Critical Strike", and `recharge_flasks_on_crit_while_affected_by_precision` while Precision runs) give the first
  flask that is not full (`FlaskCharges.CritSources`); one cooldown for all of them, 0.1 s, which the game's 0.033 s
  server frames make 0.132 s (poewiki), not affected by cooldown recovery, looked at before anything else
  (`FlaskCharges.OnCrit`). The hooks are one line after each of the player's crit rolls in `Modules/Core/Game/Combat/Combat.cs`. Not
  applied: `gain_flask_charge_when_crit_%` / `_amount` (charges when the player *takes* a critical strike: monsters
  deal none here) and `gain_flask_charge_on_crit_chance_%_while_at_maximum_frenzy_charges` (no frenzy charges here).
- **Hits**: "Gain # Charges when you are Hit by an Enemy" when a monster's hit lands (not evaded or blocked).
- **Every 3 seconds**: the character's `flask_charges_recovered_per_3_seconds` (every flask),
  `utility_flask_charges_recovered_per_3_seconds`, `life_flask_charges_recovered_per_3_seconds` (and
  `life_flask_charges_recovered_per_3_seconds_on_low_life` on low life) and
  `mana_flasks_gain_X_charges_every_3_seconds`, by game time (`FlaskCharges.PerThreeSeconds`).
- **One change at a time**: every change of the flask bar (a use's charges, any gain) and its S→C 0xbf go out under the
  connection's flask-bar gate (`ChangeFlaskBar`), so the client gets the revisions in order with the latest charges; a
  use checks its charges again under it.
- **Towns and hideouts** fill every flask on entering, and so does resurrection; a flask put on the flask bar in a
  hostile area has no charges (poewiki: "If a player equips a flask within a hostile area, the flask has zero active
  charges by default").
- `Game_FLASK_CHARGES=full` brings back the shortcut for local play: every kill fills every flask, and a flask put on
  the bar keeps its charges.

Live 2026-10-25 (The Twilight Strand): a normal Drowned's kill gave every flask that was not full 1 charge (30 → 31);
two magic ones 3 and 4 (31 → 34 → 38, the half kept); a Jade Flask put on the bar there had 0 of 60 charges and its use
was refused. Then (after the review fixes): with a Diamond Flask carrying Surgeon's 35% and `recharge_flasks_on_crit`
1, of 25 hits on a rare Drowned two were critical; the first gave the first flask that was not full 1 (14 → 15) and the
Diamond its roll (20 → 21), the second only the sure charge (15 → 16); a Small Life Flask with "40% of Flask's Life
Recovery Amount" used below full life added 28 more life over 10 s (a 3250-life character). Not seen live: charges when
hit and every 3 seconds (tests only).

### Use confirmation and drinking sound (S→C 0x263)

Updating charges and adding the recovery buff do not play the drinking sound.
The server must also send the item-use result, only after a successful use:

| Wire field | Meaning |
|---|---|
| u16 BE `0x263` | Message id |
| u32 BE | Used item's BaseItemTypes HASH32 |
| u32 BE | Inventory id (`12` for the flask bar, not its row `11`) |
| u32 BE | Item id, not its flask-bar cell |
| u16 BE `0` | Empty string (no sound override) |
| u32 BE | Result: `0` success, `0x4e2` full recovery pools |

Evidence: official 3.28 captures in the older project's `out/capture_stream.jsonl` contain
`0263403b9b3b0000000c00000002000000000000` (life) and
`026393c8c37f0000000c00000004000000000000` (mana).
The current 3.29.3c reader `0x1421b4840` confirms the same layout, including the **four-byte** wire result
which it truncates into the message's u16 field at `+0x40`.
Dispatcher case `0xc6` at `0x14215a26b` fires the instance's `+0x3c78` listeners through `0x142178200`.
UI callbacks `0x140d931e0` / `0x140dda620` use the type hash to look up BaseItemTypes and its use sound.
With an empty override and result zero, the sound comes from the base row's `+0x58` reference, then its `+0x10` path.
A nonzero result takes the failure branch instead; `0x4e2` is used for full-pool refusals without a drinking sound.

Live verification on 3.29.3b: normal C→S `0x70` requests for Small Life and Small Mana Flasks reached
`0x140dda620`, selected `Audio/Sound Effects/ItemSounds/flaskdrink.ogg`, and submitted it to audio `0x140ff86e0`.
The read-only probe is `scripts/re/frida/trace-flask-use.js` (load after `common.js`).
Tests compare `InstanceItems.ItemUsed` against both official capture payloads.

Listening checks initially raised doubt about `flaskdrink.ogg`.
A fresh read-only capture from the user's official 3.29.3b Steam client confirmed the same path on successful
Small Life Flask use: `0x263`, hash `0x403b9b3b`, inventory `12`, item `8`, empty override, result `0`.
The native callback selected `Audio/Sound Effects/ItemSounds/flaskdrink.ogg`; the user also reported it sounded alike.
Other captured uses returned `0x4e2`; no successful mana use was captured in this official session.
`SoundEffects` row `Flask` is not a substitute: its UI path `flask.ogg2d` was identified by the user as inventory
placement; substituting its other path `flask.ogg` into the UI callback was silent.
All temporary substitutions and the official-client capture were detached; native default selection remains unchanged.

Full-pool gate verified live locally: life `85/85` and mana `63/63` produce `0x263` result `0x4e2` plus the
authoritative `0x1b1` of that pool (so the orb matches the server), with no inventory charge update, no recovery buff
and no drinking audio submission.
After `/hit chaos 20`, life-flask use spends charges, adds its buff, recovers life and plays `flaskdrink.ogg`;
after `/heal`, another use is refused again.

### The client pays for attack-moves the server only walks

A read-only probe of a real input session (2026-10-26) showed the **client** spending the attack skill's mana on every
attack-move use (Holy Strike: 6 mana per attack time), while the Gateway's attack-move branch only walks the player:
the client's orb fell to 20/63 while the server still held 63, so every mana-flask press came back `0x4e2`.
The Gateway now answers each attack-move with the authoritative mana (S→C `0x1b1`, at most four a second because the
client repeats the use every frame while the button is held), giving the predicted cost back.
A point within the weapon's reach is a swing at the ground instead of an attack-move, so standing and swinging costs
the skill's mana as on the client (live 2026-10-26: it used to cost nothing).
A full-pool refusal carries the authoritative pool too, so the orb and the next press agree.
Probe: `scripts/re/frida/trace-flask-mana.js` (load alone, no `common.js`).

### Kill explosions and attribute damage reduction

"Enemies you Kill Explode, dealing X% of their Life as Physical Damage" (the Crusader body-armour prefix and the
synthesis implicit) deals X% of the killed monster's maximum life as physical damage to every hostile monster in the
radius, mitigated by each target's resistances; a kill by the explosion can trigger another (`KillExplosions.cs`).
Measured with the official 3.29.3b client (2026-11-05), the radius is a fixed 25 cells (one explosion killed at 22.85
and 24.35 cells) and increased area of effect does not extend it; an earlier version used 20 cells scaled by area.
The explosion consumes the corpse (0x2bd at once; on the official client the corpse went 0-6 ms after the death) and
plays the native `HolyExplosion` art (MiscAnimated 2877, `Metadata/Effects/Spells/holy_explode/holy_explode.ao`) for two
seconds. Hinekora, Death's Fury's explosion deals 250% of the monster's maximum life as fire damage and plays
`DetonateDead2Blast` (MiscAnimated 1759, `Metadata/Effects/Spells/detonate_dead_v2/blast.ao`) instead, with the ring of
`DetonateDead2BlastScalable` (1761, `blast_scalable.ao`) at the explosion's radius; a recording of the official game
(2026-11-23) shows both. Its radius is larger than the others' (poewiki gives no number): 35 cells, chosen by eye. Not
modelled: the chance-based and conditional (ignited, shocked, bleeding) variants and secondary damage's scaling by
global physical or area damage.
The Eater of Worlds body-armour implicits "1% less Damage Taken per X Strength/Dexterity/Intelligence" reduce hits,
ignite and other damage over time taken as a final multiplier (`IncomingResourceDefences.cs`, `IncomingDamage.cs`).

## Open

- Flasks: fewer kill charges in acts 6 to 10 and maps (the amount is not in the tables), single monsters' own flask
  charge stats, partial charges across connections (not saved), queued native timer/predictor presentation,
  the effects across an area change (they end), the "during any flask effect" passives, remaining conditional effect
  operators and nonpositive-duration policy. Flat/per-level global effect has eight positive runtime controls (§8);
  source-removal/zero next-use behavior and whole-unique native acquisition/tooltip parity remain unproved.
  Hybrid Life/Mana buffs are implemented; see §8.
  Utility flasks: unsupported ailments, stun modifiers and curses on the player
  (Aquamarine's freeze effect, Corundum, the ailment suffixes: panel only); Aquamarine's chilled ground; the smoke
  cloud's art; which objects phasing lets the player through besides monsters; how long the grounds last; whether taking
  a flask off the bar ends its effect (it does here, `UtilityFlasks.EndsWhenFlaskLeavesItsCell`); leech suffixes.
- Gem levels and experience, support gems and links.
- The game's own affix counts, rarity chances and drop rates; unsupported currency and individual local/unique /
  corrupted / crafted / influenced item mechanics (#60), beyond the implemented weapon and defence rules in §2;
  unexplained ObjectMagicProperties bit 9, unsupported quality effects and remaining meanings of
  Base +0xc0, Base +0xc7 bits 1, 4, 6, 7 and Mods flags bits 0, 8, 9 (§2f).
- C→S 0x2d and 0x12 (5 bytes, seen once); 0x4a's flag bit 1, its u16 and its other callers (`0x140b33690`,
  `0x14031c630`: probably currency use on an item).
- Unsupported currencies beyond those implemented in §4.
  Ctrl + click of a stack between inventories; a ground stack that only partly fits stays
  on the ground whole (the real game takes what fits).
- Another connection in the same instance sees items dropped meanwhile only when it re-enters (no broadcast; the
  Gateway shows each client only its own player).

### Currency metamod protection

Currency mutations snapshot positive explicit metamod stats before changing the item. Scouring, Annulment, Divine and Chaos preserve existing prefixes/suffixes protected by their respective locks, as well as fractured affixes. Scouring removes the opposite-side protecting craft, retains quality, sockets, links and non-explicit mods, refuses uniques, and derives rarity from retained explicit count (0 normal, 1 magic, 2+ rare). Annulment retains rarity and also excludes attack/caster-tagged affixes when their cannot-roll craft is present. Exalt, Regal and Augment allow additions to a locked side, but filter cannot-roll attack/caster tags. Reforges use cannot-roll restrictions from retained crafts; an unprotected craft removed by Chaos does not restrict the new pool. Bench selective replacement uses the same protection and generation rules. Essence rejects the four outcome-changing metamods (multimod remains allowed). Socket/quality/implicit currencies do not alter explicit affixes.

These fixes do not implement currencies absent from UseItemOn, or replace the documented local Chance/Vaal outcome distributions with official probabilities. References: https://www.poewiki.net/wiki/Metamod and https://www.poewiki.net/wiki/Orb_of_Scouring.
