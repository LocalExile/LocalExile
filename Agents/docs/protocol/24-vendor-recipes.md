# Vendor sales and recipes

## Quote and settlement

`VendorRecipes` evaluates only items placed in Your Offer. Each ingredient has a remaining count; each match
consumes its own ingredients once. Matched recipe currency left over in a stack is returned. No inventory/stash
currency outside the offer is charged. Shards and scroll fragments are normalized using CurrencyItems' full-stack
conversion rows, and rewards are split at the native stack limit.

`SendSaleReward` stores the ingredient snapshot and the fully rolled output items on NpcSale. The client sees this
quote; acceptance verifies the snapshot and pays the same outputs without rerolling. Generated magic/rare outputs
hide their modifiers in the preview. An oversized reward refuses the sale rather than truncating it.
`PlayerInventories.Sell(IReadOnlyList<Item>)` stages every reward on a copy with offered cells freed, commits only
if all rewards fit, and persists once. Multiple changes to one stack produce one final inventory update. Failed
persistence invalidates the in-memory inventory; the saved ingredients remain intact. Cancel/disconnect retains
all original items. Socketed equipment cannot enter the sale until its gems have been removed.

## Implemented common recipes

- Rare equipment sets: Chance below ilvl 60, Chaos at 60-74, Regal at 75+, based on the lowest ingredient ilvl.
  Unidentified and quality bonuses are independent (+1 each). Jewellery needs no catalyst quality for this set.
  One two-handed weapon/bow, or two one-handed weapons / one-handed weapon plus shield. Quivers do not count.
  Multiple disjoint sets and unrelated sale items can share an offer.
- Noncorrupted gem plus Scouring: exactly one gem level down, resetting experience to the target level threshold
  and preserving type, variant and quality. Regret resets to level one. Vaal variants are excluded even if a malformed
  saved item lacks its corrupted flag. Level-20 support plus GCP becomes level one with 20 quality; active and awakened
  gems do not qualify. Blink/Mirror Arrow swaps preserve matching variants, experience and quality.
- Six linked sockets: 20 Fusing; six sockets: 7 Jeweller's; one linked RGB group: Chromatic. Separate RGB sockets
  do not qualify. Six-link/socket salvage takes precedence over consuming that item in a full rare set.
- Normal 20-quality weapons, armour, flasks and gems; disjoint 40-quality groups of any rarity. Each group must
  individually reach 40, so a bare sum of 80 does not necessarily pay twice. Chisel recipes remain disabled.
- Identical rare-name pairs/triples, their quality bonuses; same-base normal/magic/rare(/unique) sets; five matching
  magic/rare bases; three identical uncorrupted unique variants with matching explicit modifier identities.
- Three generic maps of one tier (T1-15, any rarity) -> one normal map a tier higher; five corrupted magic/rare maps
  of one base -> one uncorrupted (Vaal Temple; never Valdo, 3.26.0e). Three-to-one essence tiers, oils and other
  table-defined upgrades; five-to-one Kalguuran rune upgrades. No upgrade when the data has no next tier.
  Unspent units of a successfully matched currency upgrade are returned.
- Three tattoos of one tribe -> one random tattoo of that tribe (`TattooCatalogue.VendorPool`/`VendorTattoo`). The
  client tables carry `PassiveSkillTattoos.Tribe` (11 on the untagged Honoured/Journey/Ancestral/Forbidden rows) but
  not the recipe weights; they are the wiki's 60,000-tattoo vendoring sample (3:3:3:1:1 per tribe, Kitava may be
  4:2:2:2:1). Only the five tradeable tattoos of a tribe come out; Loyalty and Makanga tattoos can go in as tribe
  tattoos. Unspent units of a matched tribe group come back like the essence block's remainders; fewer than three
  units of a tribe do not match and sell normally. The input acceptance and the five-item output pool are this
  recipe's reading and are not live-checked.
- Currency downgrades for Portal/Transmutation/Alteration/armour/weapon quality currency; Fusing + Chromatic;
  Mirror -> 2 Exalted + 5 Regal + 1 Divine. These are sell recipes, not the direct-purchase currency exchange chain.
- Vaal Orb from seven Vaal gems and a Sacrifice fragment; Mortal fragments do not qualify.
- Iron Ring plus coloured gem, three distinct Two-Stone Rings, Onyx Amulet, hybrid attribute amulets.
- Movement-speed boots, physical/spell damage belt recipes, flat attack damage flask upgrades,
  +1 elemental/physical/chaos spell gem weapons from 40 tagged gem quality, chaos-resistance jewellery upgrades.
  Crafting excludes corrupted, mirrored and fractured bases; ordinary socket/link layouts are retained.
- Three flask bases -> next flask base and life + mana + Fusing -> hybrid flask.
- Loreweave from 60 unique rings, Kingmaker from Soul Taker, Heartbreaker and one Orb of Fusing, The Retch from
  Feastbind, Faminebind and one Orb of Fusing, and The Taming from Berek's Grip, Berek's Pass and Berek's Respite.
  Kingmaker, The Retch and The Taming keep a Shaper or Elder influence that all their materials share.
  Kingmaker, The Retch and the
  five-matching-bases recipe refuse corrupted inputs; Breach Rings, Thief's Trinkets, Talismans and corrupted maps stay
  allowed, as their bases are corrupted by nature.
- Combat Focus from an uncorrupted Prismatic-tagged gem (by its variant, the support gem included) at 20% quality and
  two different Ruby/Sapphire/Topaz rings of any rarity; the jewel blocks the element of the ring left out. Estimated:
  it comes before the other recipes, rare sets included; 20% is a minimum and the gem's level does not matter; a
  mirrored gem or ring does not count, any other ring does, corrupted, unidentified, split, influenced, fractured or
  Foulborn too; each gem and pair gives one jewel, as often as the offer allows; the jewel's item level is the lowest
  ring's, not below the unique's minimum; each jewel takes the least valuable gem (lowest level, then experience, then
  quality, then item id), the two ring types with the most rings left, ties going to the type with the cheapest ring,
  and the cheapest ring of each (lowest rarity, then identified, then lowest item id).
- A set of influenced rares pays one Exalted Orb (two when all are unidentified), as since 3.28.0.
- The flask upgrade chain stops at Sanctified; Divine and Eternal flasks cannot be combined.
- 60 Breach rings (any mix of Cryonic, Enthalpic, Synaptic, Organic and Fugitive, or 60 legacy Breach Rings; any rarity,
  identified or not, corrupted or split) -> a rare, unidentified Grasping Mail at the rings' average item level, with 1-3
  Breachlord modifiers (50/33/17%). Each modifier comes from the Breachlord of a random ring among the 60 (legacy rings:
  any), then by the wiki's weights: Mods.dat gives them a spawn weight of 0. 60 unique rings are still a Loreweave.
- Three ordinary scarabs yield one eligible scarab of a different type.
- Each Veiled Scarab sold yields one random scarab of the scarab drop pool (poewiki: it "became a random scarab
  when right-clicked or vendored").
- Both recipes and the Veiled Scarab right-click use the player's league drops. Leagues sharing the default
  catalog also share `DropsFor`, so each draw carries the league ID for overlays, including the quote and acceptance.
- The offer shows the outputs of both scarab recipes as "A random Scarab": `HiddenItem1x1` with the Imprint
  component's text (flag bit 1, a compact ClientStrings row + 1, `HiddenItemScarab`), one placeholder per scarab (it
  does not stack). Acceptance checks worst-case inventory room for the placeholders before drawing (preventing
  full-inventory reroll probing), then draws the scarabs (poewiki, 3.13.0: recipe outputs stay hidden until the trade
  is complete) and stacks them normally onto matching inventory stacks.
  `GameEvents.QuoteVendor` returns the placeholders, not the scarabs.
- The catalyst and tattoo recipes offer their output the same way: one "A random Catalyst" (`HiddenItemCatalyst`)
  per three catalysts, and one "A random <tribe> Tattoo" (`HiddenItemTattoo<tribe>`, rows in `TattooCatalogue` tribe
  order) per three tattoos; both are drawn on accept from the recipe's pool, after the same worst-case room check
  (one free cell per placeholder). Offer limit (retail 3.30, capture
  2026-12-09 21:57): the window shows at most 60 entries (one placeholder per exchange, leftover inputs as a real
  stack). With more, the vendor shows the first 60 and S→C 0xb8 is resent without flag 0x10 and with +0x56 = 95
  (BackendErrors NotEnoughRoomForItem, shown on the vendor's side, Accept disabled); taking items back under the
  cap sends 0x11 and 0 again. Retail resends 0xb8 on every offer change; so does the Gateway. Whether retail pays
  anything at the cap is not known (Accept is disabled); the Gateway refuses it. The Gateway does the same for any
  reward that does not fit (large items too; not retail-checked).
  Inventory room (retail 3.30, capture 2026-12-09 21:57 part 2): when the vendor's offer would not fit the inventory
  once the offered items are gone, 0xb8 is resent with 0x10 cleared and no error id (0x09; the client shows "Not
  enough space to accept this trade", Accept disabled); taking items back until it fits sends 0x19 again. The
  Gateway checks with the inventory's own placement (the same worst-case check as accepting) on every offer change
  and sends 0x01 / 0x11. Maps and uniques get no placeholder: no recipe here
  draws a random map or unique (map upgrades and three identical uniques have a fixed output).
- Ordinary single-item fallback prices: unidentified magic/rare Transmutation shards, identified affix prices,
  six-explicit rare Augmentation and two-explicit rare Scouring, then Scroll Fragment.

## Data and scope

The ModType.ModSellPriceTypesKeys join associates modifiers with native sale-price classes. Common published
family prices, maximum-roll bonuses, fractured quadrupling and sell-price doubling are modeled. This is not a
claim of audited parity for every possible affix: exact pricing of all legacy/unique/league modifiers still needs
reference verification. An item with a special price class (>= 9, other than 34) takes part in no recipe and sells
at its ordinary price. The Gilded Fossil classes (DelveFossilSellPrice1-9, rows 20-28) add their payout on top, from
poewiki "Gilded Fossil"'s outcome table (no client table holds the amounts), shown as the real currency where the
client shows a hidden item. A league's basic-sale multiplier scales the payout with the rest of the sale. Crucible and
the other classes have no payout yet; each is logged once.

A full rare set with the same single influence ([13](13-items.md) §2f) yields two Exalted Shards, or four when
every piece is unidentified. The three-for-one catalyst exchange samples a different ordinary catalyst
uniformly, never Sinistral or Dextral (poewiki: "Cannot return a Tainted Catalyst, Sinistral Catalyst, or Dextral
Catalyst"). Native output weights are unverified.

Map upgrades use the target listed in Maps.dat where available and the next regular atlas tier for eligible
generic map bases. Other named unique combinations, catalyst quality recipes, Breach blessing conversions,
and bandit reform books remain unsupported.
A 40-quality subset uses least-excess matching; global optimal partitioning for arbitrary large mixed offers is not
claimed. The tattoo recipe's weights are a wiki sample rather than a client table column, and its output pool is the
five tradeable tattoos of each tribe. Further implementation must keep these limitations explicit instead of calling
the system complete.

## Sources and version checks

The user-supplied [Russian community wiki](https://pathofexile.fandom.com/ru/wiki/Рецепты_торговцев) is not an
official GGG specification and contains obsolete recipes. The recipe catalog was cross-checked against
[PoEDB](https://poedb.tw/us/Vendor_recipe_system), local 3.29.3b tables and GGG patch notes:

- [3.19](https://www.pathofexile.com/forum/view-thread/3293287): six-link sale gives 20 Fusing, not Divine.
- [3.23](https://www.pathofexile.com/forum/view-thread/3451455): 20/20 reset is only for non-awakened supports.
- Chisel, flat spell-damage ring recipes and Book of Regression are not revived from old wiki entries.

Automated coverage exercises threshold boundaries, set bonuses and hand combinations, recipe precedence,
gem restrictions/experience, linked sockets, quality partitioning, leftover stacks, affix prices and fracture
multipliers, multiple sets, duplicate-ID rejection, full-inventory refusal and transactional save failure.
Real-client quote/acceptance verification is pending.
