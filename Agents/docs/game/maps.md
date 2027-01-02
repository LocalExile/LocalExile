# Maps and the Atlas (3.29 rules)

How maps work in 3.29, the version this server targets. Build maps, the map device, map drops and the map stash tab
from these rules. The rules come from the project owner (2026-10-20, from the 3.29 game and its wiki); the data names
come from the extracted tables.

## Map items: 20 generic base types

3.29 maps are not named after an area. There are 20 map base types, and any of them can be used on any layout of the
Atlas: the player picks the layout on the Atlas, the map item sets the tier.

| Base type (BaseItemTypes Id) | Name | Map tier | Area level |
|---|---|---|---|
| `Metadata/Items/Maps/MapKeyTier1` … `MapKeyTier16` | Map (Tier 1) … Map (Tier 16) | 1 … 16 | 68 … 83 (tier + 67) |
| `Metadata/Items/Maps/MapKeyNightmareBoss` | Nightmare Map | 16 | 83 |
| `Metadata/Items/Maps/MapKeyShaperGuardian` | Shaper Guardian Map | 16 | 83 |
| `Metadata/Items/Maps/MapKeyVaalTemple` | Vaal Temple Map | 16 | 83 |
| `Metadata/Items/Maps/MapKeyReliquary` | Valdo Map | 17 | 84 |

Unidentified non-unique maps give +30% item quantity (poewiki Map), only for the map slots the opening consumes; the
in-area panel hides their explicit mod lines and shows the totals.

Their item class is `MapKey` (ItemClassCategory 63, which StashtabAffinityByItemClassCategory gives the Maps affinity).

- **Nightmare Map:** modifiable only with Chaos, Vaal and Delirium Orbs, chisels and Scrolls of Wisdom (client string
  7277); corrupted ones take nothing. Tier 16 maps have a chance to drop as a Nightmare Map when Voidstones are
  socketed into the Atlas. It is the tier-17 map item.
- **Originator influence** can roll on non-unique Tier 16 and Nightmare map drops only in Atlas maps after the Neglect,
  Fear and Dread Incarnations are defeated (LQFs 704, 1488, 703); all map-drop paths share this gate. The two Atlas
  passives multiply the estimated 5% base chance. The device carries the `MapZanaInfluenced` implicit and its density
  roll into the area, including on maps from Nessa.
- **Shaper Guardian Map:** the area is influenced by the Shaper.
- **Guardian and Conqueror map drops:** a tier 14+ map's final boss drops a Shaper Guardian map at 3%, an Elder
  Guardian map at 3% and a Conqueror map at 2% (poewiki). Remnants of the Past adds its chance; Conquered Conquerors
  scales the 2%.
  Elder Guardian and Conqueror maps are tier 14-16 maps carrying a `MapElderContainsBoss` or
  `MapConquerorContainsBoss` implicit.
- **Vaal Temple Map:** the area contains 10 additional guarded Vaal Vessels. Obtained by corrupting tier 16 maps
  (~2.25%, rare) or by vendoring five corrupted magic/rare ones of one base into an uncorrupted one.
- **Valdo Map:** acquired from a Valdo's Puzzle Box. Each is a supporter-made outcome: a layout, fixed MapSupporter
  modifiers and a Celestial foil unique reward. The client data holds neither the outcomes nor their weights (3.29
  weights them by the reward's rarity and a factor per modifier, unpublished), so world.db keeps poewiki's
  trade-observed list and the server rolls the modifiers from the MapSupporter pool.

The tables also hold about 490 older map bases named after areas (`MapTier1_1` "Cursed Crypt Map", `MapAtlasBeach` and
`MapWorldsBeach` "Beach Map" …, class `Map`, and Maps.dat with each one's `Regular_WorldAreasKey`). They are left over
from earlier versions: 3.29 doesn't drop them. Don't build new features on them.

## The Atlas

- The player's progress shows on the Atlas. Completing a map on the chosen layout reveals the adjacent connected areas,
  which opens new regions to enter.
- The player starts in the centre of the Atlas, where the first maps (area level 68) are.
- 16 standard tiers, each tier one area level (table above).

### The Atlas tree's stats in a map

The client shows, and its level generator reads, only the area stats of 0x1d, so the server composes the tree's own rules
into that list (`AtlasStats`, `Game.MapAreaStats`) from the active preset:
- **Small** nodes are the ones that are not Notable, Keystone or Gateway (`IsAtlasWormhole`), the client's own
  definition (ReminderTextSmallAtlasPassives). Gateways are never scaled or dropped.
- `small_atlas_passive_effect_+%` (Wandering Path, 100) scales every Small node's values, truncated per value;
  `map_atlas_extra_content_small_node_effect_+%` (Unfettered Concentration) adds for **Extra Content** nodes: the id
  families (`atlas_<family>_`, matching the AtlasPassiveSkillTreeGroupType of their group's mastery) of the leagues
  ReminderTextAtlasExtraContent lists. `delve`, `jun`, `alva`, `bestiary` and `masters` count as the missions,
  `domination` as Shrines, `harvest` as the Sacred Grove, `heist` as Smuggler's Caches, `anarchy` as Rogue Exiles,
  `settlers` as Ore Deposits. Tempests and Wildwood Wisps have no nodes.
- `display_notable_…_grant_nothing` and `display_small_…_grant_nothing` drop those nodes' stats; they still count as
  allocated, so `map_pack_size_+%_per_atlas_notable_passive_allocated` (Grand Design) adds pack size per allocated Notable.
- The explicit mods' effect is `map_mod_effect_+%_for_non_unique_maps` (not on unique maps) + `_per_mod` × explicit mods
  + `_per_fragment_used` × fragments; only the first id names unique maps.
- `map_contains_x_additional_<r>_packs_if_<r>` (no area text) becomes the plain count on a map of that rarity and is
  dropped otherwise. Meticulous Appraiser moves the three quantity stats into `map_item_drop_rarity_+%` at 300%.
- The vital and deadly keystones' `map_monster_{life,damage}_+%_final_from_{vital,deadly}_atlas` stay in the list as
  they are; the Game module copies each to the monster stat without `map_`, a more modifier on the monster's life or hit
  (`MonsterModEffects.HandOverMore`).
- A HardMode league uses the HardMode vectors: Wandering Path keeps only its first stat, Grand Design only its first.
- `atlas_keystone_no_extra_content` (Back to Basics) needs nothing more: the level generator already rolls no league
  content with it. Its 0–80% more mod effect, Growing Hordes, Eye of the Djinn's per-empty-slot scarab effect and the
  device gates (Unwavering Vision) are not applied.

### Vaal side areas

Lucid Dreams permits the map owner to craft an unvisited entrance. The 3.29.3d client checks
AreaTransition bit 5 before sending `0x74` or `0x79`. The first transfer locks the roll for the party.
The end portal released by a Vaal Vessel uses MiscObjects 701, with a trailing Transitionable byte.
The entrance still leads back to the parent even when the end portal continues an Endless Nightmare.

Words 1484–1486 and Mods 5392–5400 identify three unique outcomes. Grand Dreams adds 20 architects
and a fractured Incursion item from the boss. Endless Nightmare adds random affixes and has an 80%
chance to continue. Bane of Chaos uses standalone Atziri. Its vessel gives The Adorned, as stat
description 9236 specifies despite the older `tower_of_ordeals` stat name. Ordinary vessel bonuses
(Mods 5380–5391) join the loot before the duplication roll.

The unique roll uses the server's Orb of Chance rate. Equal weights among the three areas, their
difficulty modifier groupings, the number of extra random affixes and the Temple base weights are estimates.

## Drops

- The lowest tier drops during the campaign; inside a map, higher tiers start dropping.
- Magic and rare monsters can drop maps one tier above the map the character is in; map bosses two tiers above.
- Moving from one group of tiers to the next is a challenge: higher tiers are harder to sustain. Mid and top tiers add
  higher values for the mods they roll, new harder mods, and mod combinations low tiers don't allow together.
- Many Atlas passive skills improve map drops.

## Voidstones

There are four Voidstones (`AtlasVoidstoneSlots` in `client.db`: Ceremonial, Decayed, Eldritch, and Originator), one
per Atlas quadrant. From `client.db` `ClientStrings` (`AtlasUpgradeFunctionTextPrimordial1`–`4`, replacing the pre-3.28
global `VoidstoneFunctionText` string *"Tier 1-15 Maps Dropped in Areas have 25% chance to become 1 tier higher"*) and
[PoEwiki Voidstone](https://www.poewiki.net/wiki/Voidstone) (3.28/3.29 rules):

- **Quadrant effects** (apply to the quadrant where the Voidstone is socketed; each stone covers 1 of the 4 Atlas
  quadrants = 25% of the Atlas, reaching 100% with all 4 stones socketed):
  - every map in that quadrant has its minimum tier raised to 16;
  - *"Tier 1-15 Maps dropped in this Quadrant are a tier higher"*;
  - *"Tier 1-15 Maps dropped in this Quadrant are converted to Gold"*;
  - *"Completing Maps in this Quadrant can manifest Atlas Anomalies"*.
- **Global effects** (apply across the Atlas for each socketed Voidstone):
  - *"Tier 16 Maps dropped in Areas have 0.4% chance to become a Nightmare Map for each Socketed Voidstone"* (0.4%–1.6%
    base before Atlas passive modifiers; in retail, each Nightmare Map dropped in an area lowers the chance for
    subsequent Nightmare Maps);
  - each Voidstone also carries its own global modifier (Ceremonial: Maven-witnessed bosses can drop Maven Chisels;
    Decayed: 25% chance for maps to have Shaper or Elder influence when opened; Eldritch: 25% chance for Eldritch
    Altars to have an extra downside and an upside from the other Eldritch influence; Originator: Atlas bosses can drop
    Astrolabes and Exceptional Support Gems, and equipment can drop with Memory Strands).
    For a Nightmare boss the opener's Originator Voidstone unlocks its specific exceptional support
    and, in Sanctuary, Pact of Lycia. The opener can leave or unsocket the stone after opening.
    Each gem uses Sanctuary's estimated 5% rate. Map-specific uniques roll independently of the stone.
    Unholy Accomplice uses a 0.5% estimate for the reported rate below 1%.
    A Chronicle or Mastermind device activation records the opener's stone before the area is generated.
    For Alva's direct portals the check runs at instance creation against the owner's stash even if a guest
    enters first. An in-map Trialmaster uses the containing map's stone bonus. The Tower has none.

## In this server today

- **Port.** The five Unravelling Horror entries in `WorldAreas` form a sequence.
  Their `MonsterVarieties` model sizes fall from 120% to 60% in steps of 15%.
  Each kill brings out the next smaller form; the client `.ot` files set `set_monster_has_second_form`
  and `set_monster_no_drops_or_experience` on the first four forms, so only the last drops items and
  grants experience. `monster_takehit` gives each transformation its 2 s emerge clip (index 8).
  With Twinned, both chains must finish for Atlas credit and the portal label.

- **Map boss positions.** Precinct uses the generated room's `mapbossexilepack` for all seven exiles.
  Whakawairua Tuahu picks one of the arena's `BossSpawner` objects for the Tormented Temptress.
  Its cliff `Teleport` portal sends players one-way to one of the upper-strand `Telepad` markers.
  In Olmec's Sanctum each exterior wing door leads to its interior telepad; its return opens after that wing boss dies.
  The fourth wing kill releases Olmec at `LegendsBossSpawner` in the central chamber.
  Native 3.29.3d verification on 2026-12-26 covered all four wing pairs and an opened return for a late arrival.
  That run used production base `48530ee95e` with this route fix; the newer main integration was checked offline.
  In The Coward's Trial the final floor's last wave brings the Infector of Dreams at `CowardsTrialBossSpawner`.
  Extra waves count. Olmec and The Coward's Trial keep their usual population path if the dedicated marker is absent.

- **Implemented first slice (2026-10-27):** generic `MapKeyTierN` items (MapKey component) carry their map tier and can
  be created with `/item Map (Tier N)`; the map device accepts them, the native Atlas panel selects a starting layout
  (C→S 0x00e7), and the device opens that layout at the map tier. The selected layout is saved with the character.
  The area level follows the tier (`tier + 67`), and the area instance/monsters use it. Every character has the epilogue
  flag `EndGameAvailable` that the client requires for Atlas activation and map areas (before Kitava only in a hideout
  and the maps: `Quests.EndgameOnly`). Basic map drops from monsters use a local
  approximation.
- **Atlas passive tree, first slice:** the three presets are saved and sent (S→C 0x3d); node allocation/refund
  (C→S 0x3e/0x3f) is saved, with a dev point budget (`/atlas_points`).   The Atlas graph, point awards from completion,
  map stash placement and the official drop pools are not implemented. Voidstones drop from the endgame bosses
  `AtlasVoidstoneSlots` names; the first kill sockets them (quest flags GrantAtlasUpgrade1–4). Because
  `MapModApply.RollMapDropForKill` passes the socketed Voidstone count (`0..4`) to `ItemDrops.Map` rather than per-drop
  quadrant coordinates, `ItemDrops.Map` models the four-quadrant rules proportionally by stone count: `+25%` (`+250`
  permillage) per stone for Tier 1–15 maps to drop one tier higher (`25%/50%/75%/100%` for 1–4 stones, stacking with
  `map_tier_bonus_permillage`), `25%/50%/75%/100%` (`stones / 4.0`) conversion to gold for maps still below tier 16,
  and `0.4%` (`40` permyriad) per stone for tier 16 drops in tier 16+ maps to become Nightmare Maps
  (`MapKeyNightmareBoss`). The Atlas panel click (C→S 0xf6) moves
  a Voidstone into or out of Inventories row 39. Each occupied socket sets that quadrant's S→C 0x1a3 `+0x70` bit
  (four stones also set bit 4) so those Atlas nodes draw as T16; put / take resends 0x1a3.
- **The map device** ([21](../protocol/21-hideouts.md) §5) opens a map's area from Maps.dat's `Regular_WorldAreasKey`,
  which only the old area-named maps have. Kirac sells generic `MapKey` tiers that open the Atlas layout. With those
  bases, the area comes from the layout picked on the Atlas instead. Generic maps now use `MapKeys.dat` for their tier
  and the selected Atlas layout for the area; their area level follows the tier rather than the layout's WorldAreas row.
  The map item's affixes and quality, and scarabs/fragments' `MapFragmentMods`, apply to that instance (drops, pack
  size, monster life/damage). A recipe with no map (`MapDeviceRecipes`: Writ, invitations, four Sacrifice fragments)
  opens that boss area (Atziri, Shaper, Elder, Maven, Sirus, Eater, Exarch and the rest of `MapDeviceRecipes`).
  Those areas place their WorldAreas bosses without a captured room point; a multi-boss recipe arena holds the last
  one back until the others die (Maven's Nucleus, Sirus, Atziri). The Vessels of the Vaal in Atziri's
  first arena awaken independently after 27 seconds. The Apex and Alluring Abyss use four- and
  three-second dives with seven and eight summons respectively. Killing one hastens the other.
  The timing and damage bonuses on enrage are estimates.
  A Maven invitation stands its `MavenFights`
  witness bosses in MavenHub. Killing the last WorldAreas boss completes the Atlas node. The first Maven / Uber
  Elder / Eater+Exarch / Incarnation of Dread kill drops that `AtlasVoidstoneSlots` Voidstone, sets the
  GrantAtlasUpgrade quest flag, and socketed stones scale found map tier upgrades (`+25%`/stone), `<T16` gold
  conversion (`stones / 4`), and T16 Nightmare Map conversion (`0.4%`/stone) as above.
  League extra content is not spawned yet.
- **Map device and Atlas tier rules:** the device refuses a generic map below the selected node's tier, and below
  tier 16 in a quadrant with a socketed Voidstone, saying *"Map Item tier is too low ... at least tier N"*
  ([PoEwiki Map Device](https://www.poewiki.net/wiki/Map_Device)); the check runs before Twist of Fate. A map below the
  node's natural tier gives no bonus objective (3.26.0). Standard catch-up (3.28.0): on permanent leagues, once the
  account has acquired a Voidstone (recorded in its Standard stash on pickup or socketing), completing a node completes every normal and unique map
  node of the same or lower tier (not the Synthesis memory nodes). A run that met its own bonus objective also
  completes the normal nodes' bonus objectives and grants their points; unique maps are only completed, which by
  itself counts toward the 10 unique map points (1 point per Unique Map completed, up to 10, since 3.28.0:
  [PoEwiki](https://www.poewiki.net/wiki/Version_3.28.0)). As in retail 3.30 (capture 204225), each node gets its own
  0x1a4, after a 0x0018 and the active preset's 0x3d when it brought a bonus point; unique maps come last, and the
  points for the caught-up ones are sent together after the nodes. That is chosen here: the capture's unique nodes
  have flags 00, so no point mark (bit 0), and whether that account was already at the 10 point cap is not known.
  Astrolabes and Memory Threads are refused on Nightmare nodes (beyond Voidstones) and unique/fragment nodes with the
  client's `ItemError` texts.
- **Vaal Temple Map:** the area places 10 additional Vaal Vessels, each with three normal guard packs (the Vaal
  side-area boss is not summoned); their contents are corrupted. The corruption implicit *"additional Exquisite Vaal
  Vessel"* places one more with rolled `ChestSupporterVaal` daemon mods, and *"Unique Monsters drop Corrupted Items"*
  corrupts unique-monster drops (a client flag on the item).
- **The map stash tab** takes nothing yet: the client lists its maps by tier, and how it places them is not known
  ([18](../protocol/18-stash.md) §7).

## Shaper Guardians

The Hydra's wall turrets on both sides aim across the room and fire independently of the boss. Her teleport leaves a
reflection at the departure cell. The Minotaur's lightning arcs use the paired room markers, and his slam
starts a rockfall at the impact. The Phoenix unlocks vents as it loses life.

The Chimera's reinforcement rounds draw one monster family for the wave sequence. A player who finds the correct
cloud reveals the same boss once the reinforcements are gone.

## Atlas anomalies

Facts from poewiki (Atlas anomaly, Nameless Seer, Ipaatiki, Ventor's Strongbox); marked items are local policy.
- Completing a T16+ map on a normal map node (also Nightmare, Guardian, Vaal Temple) in a quadrant elevated by a
  socketed Voidstone can manifest only that quadrant's anomalies. Each eligible anomaly rolls an independent
  5% (local estimate), about 23/23/10/10% for at least one per quadrant. Discovery needs a supported generator.
- An anomaly opens at level 83 without a map, Atlas tree, fragments or scarabs. The ten recipes with
  `WorldAreas.IsMapArea` use T16 tier stats. The four safehouses, Planned Heist and Logbook omit them.
- Syndicate Hideouts use the opener's division roster, even when a guest enters first. The invitation covers
  the intelligence requirement. Executing the leader unlocks the reward rooms and keeps Jun's board intact.
  Each placed Caravan route has a trigger, three carts and an exit. A departure leaves the leader fight available.
  Cart speed and trigger range use the field encounter estimates.
- **Planned Heist** (AtlasNode 178, MapDeviceRecipes 86, league flag 1850) opens Mansion through the map device.
  The invitation describes an existing plan. We infer one fully revealed wing with a qualified crew and the same
  room rolls as a dropped Blueprint. The device portals lead back to the source area. No Rogue's Markers are due.
  Adiyah's contracts can use the same area without consuming the invitation.
- The owner's first entry consumes most anomalies. River's End, Forgotten Shrine, Gambling District and
  Manor Foyer wait for a reward decision.
- The Nameless Seer (NPC 657) and Ipaatiki (807) offer the owner one free unique from a random selection of
  8-13 (retail clips; the wiki gives no number), saved per Anomaly. Existing current-version saved offers retain
  their items; old 3-item saves are re-rolled once under the version key. Ipaatiki's three nodes share an area, so
  the selected invitation determines whether new offers are twice-corrupted jewellery, weapons or armour.
  The native vendor tab needs an explicit empty price on each displayed copy (Base bit 7, count zero).
  An absent price lets the client calculate a cost from the item level and rarity. Ordinary clicks (0x88)
  name a destination cell or equipment slot. Ctrl-click (0x8a) searches the bags for a free cell.
- Gambling District stays open until Ventor's Strongbox is spent. The box uses its unique model and modifiers.
  Its label shows the owner's saved price and remaining reopens after each payment, even when a guest enters first.
  The first of five opens costs 250 Gold. Each subsequent open costs 6 to 12 times as much as the last.
  Rewards include Ventor's Gamble, a unique, a thread, 20 threads or an exceptional support gem.
  A Vaal Orb corrupts the box, so its rewards can drop corrupted. The owner can use a Divine Orb to
  break its price (`???`). Gold can no longer open it. Both effects last for the instance (estimated for the Divine Orb).
  Only the run owner can use Lockpick (local policy). It spends all remaining opens without charging Gold, even
  on failure. A success (estimated 50% chance) draws once from the paid reward pool.
- Manor Foyer offers the owner one gold purchase through Cadiro's native panel. Closing it keeps the same offer.
  A purchase or rejecting the last offer consumes the anomaly. Stock size (three; Cadiro passes it explicitly),
  the level 83 unique pool and pricing from `GoldPriceFromItemLevel` (1,228 gold) are local tuning.
- Lake Islet uses the Reflecting Mist window. The owner chooses one of two mirrored versions of the same
  rare jewellery item. Closing, leaving and returning preserves the pair until claimed. The base and
  modifier pools are estimates. Both slots need clearing before unloading the inventory.
- In the Court of Chaos the owner offers one identified unique to unlock a subset of six troves. The item
  stays in the bag until confirmation. Each trove pays once. The tier scale estimates six for T0, then
  one fewer per tier down to one at T5, with one for unnumbered items. The six standard
  families, Ruthless family and three quality levels come from Chests 2551–2571. Equal quality chances
  and one to three rolls per chest are estimates.

## Monster hit modifiers

Equalising deducts a percentage of the victim's maximum Life, Mana and Energy Shield on rare and unique monster hits.
The legacy nearby-ally modifier counts live peers and owned allies around the player at the instant of a monster hit.
The server estimates that radius at 40 cells.

Simulacrum projects the native early, middle and late flask-drain affixes into each wave's monsters.
A successful roll on a hit removes one charge from an equipped flask that has a charge.

A Mark on the player, from `MonsterModApplyRandomMark` or Nightmare Marked Ground, acts on monster hits: Assassin's
adds critical chance and multiplier, Warlord's gives the attacker leech from attack hits and may double a stun,
Poacher's gives the attacker life on an attack hit and lowers the player's physical damage reduction.

Map Thorns can be evaded, blocked, and mitigated by armour and resistances (poewiki Thorns).
The server estimates the accuracy as the monster's and the block as attack block.
A blocked packet keeps the player's "damage taken from blocked hits" share.
Map experience gain on kills in map areas multiplies with the player's own gain (estimated).
A corrupted map's `local_explicit_mod_effect_+%` implicit scales that item's own explicit values first, rounded down,
then the Atlas map mod effect applies on top (estimated order). Stats the client marks unscalable
(`Stats.IsScalable = 0`, e.g. `map_beyond_rules`) never scale.

## Nightmare map mechanics

Client tables behind the Nightmare-only mods (column meanings estimated where noted):
- `InfluenceAmbushVariations` rows 16 (sawblades), 17 (Drowning Orbs) and 20 (Marked Ground) give the interval, spawn
  distance and count per player, found by the row's Stat column; the flight, zone and life values are estimated.
- `SummonedSpecificMonstersOnDeath` row 21 (UberElderNova, daemon 6390, skill 9069) is the Elder nova; it is rolled
  only for Unstable Tentacle Fiends (estimated), radius 11, one cast.
- `MonsterPacks` 3146 lists totems 4781, 4782, 4786 and shield variants 4793, 4794, 4798. Mod 7565 links the
  variants to daemon 2950 and GE 2838, an indefinite proximity shield. The radius follows ordinary cast shields.
- Mod 33251 sets the Final Gasp ghost window (5 s, buff 1053).
- Hidden stats with no 3.29 text are left unapplied: `map_rare_monsters_have_nemesis_mod`, `map_magic_pack_mod_rules`,
  `map_ignore_rogue_exile_rarity_bias`, `map_extra_content_weighting`.
- Mod 6168 sets `map_exarch_traps`. Daemon 10308 has no attack or ambush table row. Placement, duration and damage
  follow the boss estimates. Overlapping runes share one exposure and one recovery penalty per player.
- Mod 6160 gives rares monster mod 6105. Spawner 10306 has GE 3604 for a single apparition (10307), with GE 6094,
  6107 and 6091. Order, cadence, reach and the projectile's constant travel speed are estimates.
- Applied Nightmare-only mods: Elder nova from Unstable Tentacle Fiends, player auras that also hit enemies,
  Grasping Vines, Drowning Orbs, Marked Ground, Final Gasp rares and Bloodstained Sawblades; sizes are estimated.
