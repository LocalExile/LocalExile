# Roadmap: Items, currency and crafting

Part of the [Roadmap](../Roadmap.md); what already works in this area is in
[status/items-and-crafting.md](../status/items-and-crafting.md).
Items keep the Roadmap's priority groups, and are in rough priority order within each group.

## 1. Quality of life

Essence item crafting (105 currencies, class-specific guaranteed modifiers) and campaign/map imprisoned Essence
encounters are implemented (see Status and protocol/13-items.md). Remnant of Corruption on monsters and stash-tab
essence upgrading remain separate features.

## 3. Gameplay

### Items: mods, rarity, using flasks and currency

- Future item triggers can reuse the [world rule sources, events, conditions and actions](../docs/dev/combat-effect-rules.md) introduced for
  Onslaught, granted marks and Svalinn. Additional actions need combat support and behavior checks.

- **Jeweller's Orb:** initial local 0x71/Shift 0x72 implementation rerolls counts, colours and links with class and
  item-level caps; the live-found refusal at the item-level cap is fixed (only base capacity blocks use), verified
  live.
  See 13-items.md, "Jeweller's Orb" for the requested local rules and remaining exact-game behaviour.
- **Orb of Fusing:** normal/Shift handling and link-only rerolls are implemented and verified live.
  Exact link probabilities, quality scaling and special item overrides remain open (13-items.md, "Orb of Fusing").
- **Known:** items serialize, move, socket and drop ([13](../docs/protocol/13-items.md));
  rarity, implicits and every mod list are sent and saved (13 §2a);
  magic and rare items roll, drop unidentified and a Scroll of Wisdom identifies them (13 §2b);
  equipped items' mods count on the character (13 §2c).
  Life/mana flask charges, recovery, native drinking sound and full-pool refusal are implemented (13 §8).
  Item states are in and verified live (13 §2f); open: currency that creates them and the mechanics that read them
  (#60's follow-ups), and area and monster mods (#61).
  The Mud Flats glyphs are quest items (`Metadata/Items/QuestItems/Glyphs/Glyph1..3`,
  [12](../docs/protocol/12-quests.md)).
- **Effect rules, next** ([guide](../docs/dev/effect-rules-guide.md), [reference](../docs/dev/effect-rules.md); what
  works is in Status; the uniques with open lines, line by line, are in [unique lines open](unique-lines-open.md)): 863
  of 1,364 uniques have every item effect handled (2026-11-25). In order:
  (1) move the effects still in code onto rule parts: Void Charges as a charge type, a knockback trigger (Hegemony's
  Era), ignite and suppress triggers for their recovery lines;
  (2) go through every row for granularity: a number or name that could be an argument (a limit, a duration, a radius,
  a chance, a target) becomes one;
  (3) the 42 uniques whose hardest open line is easy;
  (4) medium lines, the largest reason first (a number nothing reads yet; a property of the item itself; an effect on
  an event; a condition on a number), since one part usually finishes many uniques;
  (5) the parts that are named but not built (`built = 0`): triggers `critical`, `death`, `area_enter`; actions
  `ground`, `projectile`, `summon`, `area`; limits `maximum_charges`, `buff_stacks`, `cooldown`, `maximum_resistance`;
  real projectiles for the item-triggered volleys (Bone Nova, Icicle Burst, Molten Burst, Starfall, Unseen Strike,
  Ghostly Artillery, Void Shot, Twister, Spirit Burst) and the remaining ground and lasting effects (Contaminate,
  Volatile Anomaly, Arcane Wake, Fog of War, fungal ground);
  (6) hard lines, then the 15 uniques that need a mechanic of their own;
  (7) beyond items: minions and monsters as actors (monster modifiers as rows: only `MonsterModCatalog.Modelled` stats
  act today and 74 modifiers do not roll), areas as carriers (map mods, fragments, atlas passives), ground patches as
  carriers. Throughout: try each batch in the real client and set `checked = 1`; most rows are offline-checked only,
  and each `effect_skills` row's art and radius is still a guess against the real game.
  Divine Vessels capture Pantheon souls from matching Atlas map bosses into the Map Device for Sin's upgrades
  ([pantheon](../docs/game/campaign/pantheon.md)).
- **Start:** special mods and the uniques' own mechanics (#60, 13 §2e: `UniqueCatalog`
  has every unique's base, mods and rolls, the mechanics behind those mods are the open part), and chancing.
  Mageblood's "effects cannot be removed" waits for a server mechanic that removes flask effects (13 §2e).
  Enkindling/Instilling transactions, charge lock and rare-hit automation have native acceptance; verify the other
  automatic triggers with their ordinary hostile sources.
  Generated uniques, what is left after the poedb comparison of 2026-10-31 (13 §2e): Abyss socket layouts still lack
  generation rules (`Sockets:` lines are dropped); ordinary default sockets, Tabula's six linked whites, Skin of the
  Loyal's six linked random colours, the 3.29 no-white property, fixed "Has X Sockets" counts and Malachai's all-white
  socket are implemented, awaiting a fresh native check. Skin of the Lords is absent from the generated seed, so it
  cannot be created until its definition is added. The five synthesis
  uniques and The Eternal Struggle lack their random implicits; uniques with a choice of variants are one fixed choice, and the variable mods of the 34 uniques the
  generator lists stay out, `{crafted}` lines too (Cinderswallow Urn's enchant-like rolls).
  Doryani's Delusion's generated variants are its corrupted ones.
  poedb differs from PoB's current variant on the base of Twyzel, Replica Twyzel, Kitava's Feast and Dissolution of the
  Flesh, and on Timetwist's roll and Night's Hold's corruption; PoB is kept, and none was seen in the client.
  Divine and Blessed Orbs find a unique by its name and base, so an item with no matching definition rerolls in Mods.dat.
  evryBuild's Send Item (`tools/LocalExile.Export/ItemSend.cs`) reads a unique's name, base and mods only: it needs
  `Implicits`, `Ranges`, `Fractured`, `Mirrored` and `Influences`, and PoB's "Split" and "Shaper Item" lines.
  Transmutation's CoE comparison and admission checks are implemented; recheck Shift/stash and manual UI use natively.
  See [the evidence limits](../docs/re/transmutation-coe.md).
  Augmentation uses the same validated entry point and CoE-checked weighted pools; recheck its admission and
  Shift/stash paths natively. See [the evidence](../docs/re/augmentation-coe.md).
  Regal uses the same entry point and opens the rare pool after the upgrade; flasks are refused. Recheck it natively.
  See [the evidence](../docs/re/regal-coe.md).
  Alteration rerolls 1-2 affixes through the same entry point and refuses empty pools; CoE's 300-apply count and
  flask checks agree. Recheck it natively. See [the evidence](../docs/re/alteration-coe.md).
  Alchemy uses the same entry point and CoE's 4/5/6 and jewel 3/4 rare counts; flasks are refused. Recheck it
  natively. See [the evidence](../docs/re/alchemy-coe.md).
  Exalted adds one rare affix within the base's cap (jewels 2 per side), keeps the name and refuses flasks. Recheck
  it natively. See [the evidence](../docs/re/exalted-coe.md).
  Chaos rerolls the same rare pool, keeps metamod locks and refuses flasks/empty pools. Recheck it natively. See
  [the evidence](../docs/re/chaos-coe.md).
  Vaal Orb implements the 3.29 retail outcome tables across gems, equipment (normal through unique), maps/MapKeys,
  jewels (standard, Abyss, Cluster) and flasks in `Modules/Core/Game/Item/VaalCorruption.cs`; fresh real-client
  verification remains pending. See [the notes](../docs/re/vaal-coe.md).
  Chance's local 30/70 rule has validated admission; CoE beta has no Chance handler, so official unique/rarity
  outcomes remain separate. See [the boundary](../docs/re/chance-coe.md).
  Annulment's removal rule has validated admission and CoE metamod/rarity checks; recheck it natively. See
  [the evidence](../docs/re/annulment-coe.md).
  The four Eldritch Ichors and Embers add tiered Eater/Exarch implicits and have CoE base/tier checks. The Orb of
  Conflict and a separate dominance/influence state remain separate. See [the Ichor evidence](../docs/re/eldritch-ichor-coe.md)
  and [the Ember evidence](../docs/re/eldritch-ember-coe.md).
  Saved variable defence bases, local mods and quality now feed the pools.
  Sacred Orb rerolls, local zero-ES rules, equipment ES-to-Life conversion and corrupted-item global ES increases
  are implemented with automated coverage and historical native controls (13 §2c, §4; Status).
  Remaining: fresh real-client checks of the merged branch, Ward calculations and unsupported unique/conditional
  defence mechanics beyond Doon Cuebiyari's off-hand armour bonus.
  Shield-specific increases and exclusions now feed ordinary defence pools with native final half-up rounding.
  Remaining special mechanics include Ward conversions, ring-slot and jewel-radius operators.
  Sacred Orb rerolls use the ordinary/Shift currency path and atomic inventory/stash saves.
  See Status and 13-items.md, "Sacred Orb" for the native checks and local roll distribution policy.
  Fracturing and Mirror have validated class/rarity admission (Fracturing uses `ItemClasses.CanBeFractured`, Mirror
  the equipment flag, non-unique targets and no currency on mirrored items); the 2026-10-30 native run covered the
  success and refusal paths. Veiled modifiers and Reflective Oil/Sanctified remain separate. See
  [the game rules](../docs/re/fracturing-mirror-mechanics.md).
  Hinekora's Lock's server rules are in (Mods flag bit 8 + seed, C→S 0x29d / S→C 0x2a0 preview with status 0,
  exact committed result, clear-on-modification); the client's preview branch is the item popup's foresight element.
  See [the evidence](../docs/re/hinekora-lock.md).
  Enkindling and Instilling use the native five/fifteen pools. Either orb replaces the existing flask enchantment,
  including Harvest/bench enchantments. The shared charge-gain path enforces Enkindling's charge lock.
  Unique flask definitions, the zero-weight Instilling row, a native legacy-Harvest check and the bench Instilling
  recipes remain. See [the Enkindling evidence](../docs/re/enkindling-coe.md) and
  [the Instilling evidence](../docs/re/instilling-coe.md).
- **Socket colours (3.29):** the 3.29 rules are in (white by default with an item-level colour chance, the
  Chromatic and non-white bench crafts, white sockets from Jeweller's/bench socket adds, Vaal colouring one white
  socket; [13](../docs/protocol/13-items.md), "Socket colours (3.29)", Status).
  Remaining: the Locus of Corruption, the milestone bench
  reward (25 reforges keeping the most non-white sockets), special item overrides, and fitting the exact colour
  probabilities from live captures (the current curve is an approximation).
- **Done when:** items' damage and defences count, and flasks and currency can be used.
- **Flask modifiers (#75):** character charge-gain source resolution and independent hybrid recovery components
  have ordinary-mode handler/lifecycle coverage here. The counts and Standard/Ruthless observations in this entry
  describe historical LocalExile validation, not a new native run on this branch. Twenty-four earlier native controls verify actual buffs,
  recovery and charge awards, including Ruthless utility prevention and ordinary vendor refill.
  Flat and per-player-level duration now share one raw resolver for the panel and actual uses; level and inputs are
  captured before the charge send. Utility local/global duration factors multiply rather than add, with quality and
  local more kept separate. Runtime global effect now shares one raw flat-plus-actual-level resolver for recovery
  and utility, with local/applicable magic effect additive and raw publication unchanged. Its 39 new pure/handler
  cases pass in the combined 53 focused cases and full Gateway 3710/3710; prior unchanged Core 648/Data 37 remain
  applicable (4395 total, not all newly rerun). Five actual disposed-stream task faults remain recorded without
  new-calculation references; native verification is outstanding. Per-use snapshots, instant/low-life/rate order,
  flags and independent Onslaught remain separate. Wide projection guards do not cover every downstream aggregate.
  The preceding panel/duration batch passed 55 new plus 80 existing focused cases,
  full Gateway 3657/3657 and applicable prior Core 648/Data 37 checks. Of 40 completed native controls, 22 complete
  controls pass (12 positive source, six utility and four Life); 18 complete zero controls remain UNPROVED, with
  138 VERIFIED/42 UNPROVED panel-field verdicts. Utility durations match Standard13.8/3/3.9 and Ruthless4.6/2/2.6
  seconds for level-10 white, level-100 white and level-100 local uses. Life observed Standard160/34 and Ruthless161/34
  against fixed161/35 at levels10/100 under the original one-integer boundary. Clean recovery3 cleanup,769 held
  hashes and preserved saves/canonical inventories do not turn the unproved zeros into passes.
  These historical native results do not validate the new effect resolver. Conditional gain/effect operators,
  whole-unique native acquisition/tooltip behavior, nonpositive-duration policy, official fractional rounding and
  queued native timer/predictor presentation remain open. See protocol 13 §8 and the items status.

## 4. Server design

- **Game content in world.db:** mod roll ranges, item limits, settings, unique weights, the catalogues and the drop
  tables are world.db content built from `sql/` (status: items-and-crafting). Next: item templates with custom names,
  then NPC shops/placements and the remaining drop/balance settings as world tables.
  What can be content, and what the client owns, is in [dev/editable-game-data.md](../docs/dev/editable-game-data.md).

## 5. Project

- Completed currency metacraft protection for supported explicit-affix currencies;
  specialized unsupported currencies and official Chance outcome distributions remain separate work.
