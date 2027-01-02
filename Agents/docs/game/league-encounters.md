# League encounters in areas

How many of a league mechanic an area gets, and where the server places it. Code: `src/GameServer.Gateway/World/LeagueChances.cs`
(the roll), `GameEvents.AreaPopulated` (the hand-over), `AreaPopulation.EncounterSpot` (the spot); one module per mechanic in
`Modules/Core/Content/`.

## The roll (client `0x141ea8800` → `0x141ea8cb0`)

The area's WorldAreas row points to two WorldAreaLeagueChances rows: `LeagueChance1` (+0x22a) and `LeagueChance2` (+0x23e,
the `*HardMode` rows, used when world +0xd7 is set: 0x1d's HardMode flag, which the server sends in Ruthless leagues,
[03](../protocol/03-area-and-world.md) §1). The server's own rolls take the same row (`alternate`,
`AreaInfo.HardMode`).
`0x141ea8800` reads each CoreLeagues row's chance from that row by byte offset (a 30-entry jump table at `0x141ea8ac4`):

| CoreLeagues | Chance | Repeat | | CoreLeagues | Chance | Repeat |
|---|---|---|---|---|---|---|
| 0 Anarchy | +0x8 | | | 15 Legion | +0x2c | |
| 1 Shrine | +0x24 | +0x28 | | 16 Blight | +0x48 | |
| 2 VaalSideArea | +0x60 | | | 17 Delirium | +0x30 | |
| 3 Ambush | +0x64 | +0x68 | | 18 Harvest | +0x34 | |
| 4 Beyond, 8 Harbinger | stats only | | | 19 Heist | +0x4c | |
| 5 Torment | +0xc | +0x10 | | 20 Ritual | +0x50 | |
| 6 Essence | +0x38 | +0x3c | | 21 Expedition | +0x54 | |
| 7 Breach | +0x40 | | | 22–26 | +0x5c, +0x70, +0x74, +0x78, +0x98 | |
| 9 Abyss | +0x44 | | | 27 Settlers | +0x9c | +0xa0 |
| 11–14 (Bestiary … Betrayal) | +0x88 … +0x94 | | | 28 Mercenaries | +0xa4 | |

The chance is then `chance × (100 + stat 0x3fd5) / 100 + stat 0x3fe5` (two area stats, 0 without map mods). One roll at
the chance, then rolls at the repeat chance while they succeed, up to CoreLeagues +0x8a (most per area, `__col11`).
+0x8e (`__col12`) needs a chance; +0xa0 (`__col15`) is never rolled here: rows 4, 21, 24 and 28 compute their chance in
their modules (Beyond's row reads stats only: `map_league_content_additional_chance_%` + `map_beyond_rules_chance_%`).
Each roll is `0x14205b2a0`: at least 1, and 100 or `Next(100)` below it.

The level generator rolls only the mechanics that change the terrain (shrines, Legion, Blight, Breach, Harvest, Settlers:
[re/011](../re/011-level-generation.md) §3b). The others are the official server's, which is taken to use the same
function. Ours rolls them with its own generator after the packs (`AreaPopulated`), so a kept instance keeps what it rolled.
The Legion encounter that follows the Legion roll is in [Legion](legion.md).

Campaign and map defaults: Anarchy 5%, Torment 30% (then 12%), Essence 13% (then 10%), Ambush (strongboxes) 51% (then
18%), shrines 20% (then 10%). Maps: Torment 24/16, Essence 10/8, Ambush 43/12, shrines 16/8. The Twilight Strand and The
Coast have none of these.

## Anarchy: Rogue Exiles

RogueExiles.dat: `__col1` set on the 31 wild exiles (not the `Supporter`, Descent, Daresso, shade, map-boss and Faridun
varieties). `__col2` (5–88; none for Torr Olgosso, Jonah Unchained and the newest five) is read as their lowest area level:
it matches their known order (Orra Greengate 5, Igna Phoenix 6, Ash Lessard 7) but is unconfirmed. RogueExileLifeScalingPerLevel
gives their more life from level 68 (150%) to 87+ (1 860%). They are unique monsters. No Mods.dat row grants `is_rogue_exile`.

RogueExileGiants lists the gigantified exiles: each wild exile's "Supporter" variety of the same name, which the server
gives Mods MonsterSupporterGigantism1 (80% larger, 100% more life and area). The three "of the Afarud" varieties are
Faridun's. An exile's skills are its variety's GrantedEffectsKeys, which share their ActiveSkill rows with the players'
(Monster skills: `MonsterSkills.cs`).

The map stats the module reads (`Game.AreaLeagueStats`: the map's affixes, scarabs and fragments, and in a map the
allocated Atlas passives) come from the 3.29 sources still in the game: the Anarchy scarabs (`ScarabAnarchy1`–`4`:
5 exiles, 30% gigantified, 50% paired, 1 exceptional), the Atlas tree's `atlas_anarchy_*` wheel and Jumbled Abundance.
The leaguestone, watchstone and memory-line stats are read too, but nothing in 3.29 drops them.

Exile skills the client holds no area for: Fire Trap's ground, Bear Trap, Desecrate, Caustic Arrow's ground, Wither,
Flameblast, Rain of Arrows and the Vaal Cold Snap and Storm Call name no `active_skill_base_area_of_effect_radius`, and
their action classes add no constant to it (the ones that do: `SkillArea.ActionBaseRadius`), so their radius is server
data. Cremation's geyser (CorpseErruption, 3.29.3c 0x141adbae0) drops each projectile at a random angle and a distance
of 10 to twice the skill's radius from the geyser; it does not aim at anyone. Its projectile is a child action's
(vtable +0x540, 0x141310400), the `...Gore` row when `monster_projectile_variation` is set; the base row is unresolved.

## Ultimatum

The module places one instance-owned trial for `map_area_contains_ultimatum` in a map, or rolls one where random league
content may spawn. Row 24 is "not rolled", so the chance is Expedition's: WorldAreaLeagueChances +0x74 (8 in a map
area; the Ruthless row in a HardMode league), the map's primary content bonus, then `map_ultimatum_encounter_additional_chance_%`,
`map_ultimatum_encounter_chance_+%` and `map_disable_ultimatum_from_chance`. The trial uses the Vaal kill, survival, altar
defence or stone-circle row, picked by the four objective chance stats.
The Trialmaster, altar and runes have scoped connection views; trial progress, spawned actors and banked rewards belong to the instance.
The NPC's native `in_area` state shows choices, hides him during combat and restores him at the result.
Confirmed `0x016b` choices start a wave. Early withdrawal uses `0x016a`. The last wave pays automatically
because the client disables the decision buttons without a next reward.
Leaving or dying during a started trial forfeits that challenger's rewards; survivors continue the shared trial.
Monster loot is held during a fighting round and drops stacked around the altar when the round succeeds; a failed round forfeits it.
The client sinks a dead trial member by itself (1 s wait, then the 10 s `corpse_sink_time_ms` of
`UltimatumMonsterBase.ot`); a removal cuts the sink short, so the corpse is removed 12 s after its kill work and death
message settle. Members still alive when a round or the trial ends are disintegrated and removed; that state
does not sink (`SetPreventCorpseSinking`). Hostile monsters that came from a member (summons, on-death spawns, revived
monsters, Desecrate corpses, and theirs) are treated as the trial's (whether their often non-Ultimatum types sink is
not seen).

The client binds the HUD during area entry. Include ruleset 114 in the initial area message.
`0x016d` names two manager-1 inventories, next reward first and earned rewards second. An absent inventory
uses 0xffffffff. Both inventories are created once and updated with `0x00bf` diffs as rounds change; teardown
clears their items with diffs. In `0x016f`, a selection other than 0xff locks subsequent choices in this area. Only a forced
choice should set it. Voluntary votes use `0x0170`.
The objective bar reads the big-endian float sent in `0x0164` kind 3. The handler at `0x142156ce0`
writes to instance +0xd7d4, read at `0x14069cd3b`. Clear it for spectators and after the fight.
`UltimatumRules` (row 114) sub 0 binds the preview inventory at decision boundaries (`0xffffffff` on teardown);
sub 3 carries one signed byte (`0x141760b30`), sent as `[0x03, 0x00]` once on entry (including ongoing trials)
and once on personal or trial exit. Leaving the ring sends `0x0163` type 9 with 5 s remaining; re-entry, forfeiture,
and wave end clear it to zero. Rune arrows are sent only when
their cells change; exit sends one empty list. Survival base durations grow by round (15 to 24 s over waves
1-7, +2 s thereafter) before the map time stat. Row 12 (`TimedSurvivalWavesGolems`) uses the elemental Golem
population (excluded under Ruinous Wager until elemental Ruin Golems are supported).
Removing an inventory before its first create throws in the client's `0x141d65a40` path.
Modifier vectors carry raw little-endian zero-based `UltimatumModifiers` rows after big-endian counts.
The client's `0x14232db30` bounds-checks the index and multiplies by the `0xee` row size; HASH16 entries resolve to null
and crash the displayed modifier list at `0x1416e8d1f`. Counts alone do not verify the native list's contents.
Retained saves use hashes and project them to rows only at the wire boundary.
The numeric choices include wave life/damage rows; Lethal Rare Monsters adds two affixes.
The resistance choice projects the legacy `resist_all_%` into the monster combat model's elemental resistance stat.
Escalating Monster Speed adds five percent per second alive, capped at fifty, using each monster's retained birth time.

Waves and refills spawn anywhere in the trial's radius that can be walked to from the altar, evenly over the area.
The guards notice players from 105 cells or more (`MinAgroRange`), so one at the edge still joins the fight.

The guard types go out with S→C 0x20 as the first player enters, with a preload count that loads all of them at once.
Named at their first spawn, up to nine models loaded in the middle of the first wave. A client that enters later gets
them with the area's other types, which have preload 0: it registers them and loads the models when they appear.

Survival advances on the instance clock; clearing a wave does not complete it. Survival and circles refill below
half capacity and retire living trial monsters at completion. Circles keep separate progress while unoccupied and
through module reload. The HUD bar adds the seconds held in every circle. The native CaptureRune has
no `Render` component, so the client shows only its minimap icon, whatever clip it is told to play. The circle itself is
two effects of MiscAnimated: `UltimatumCaptureRuneRing` (`koh_altar_zone01.ao`) on the ground, drawn at 20/21 of the
capture radius (the rune arrow turns off within 20 cells and back on from 21), and `UltimatumCaptureRuneEdgePoint`
(`koh_altar01.ao`) pillars on its edge, which light up one after another (`light_up`, clip 3 of `koh_altar/rig.amd`) as
the capture advances. A captured circle plays `fade_out` (clip 1) and is removed a second later, as both `.ao` files do
on `completed`. The eight pillars are our number.
Altar defence uses native actor life and damaged states. All Vaal Guard varieties choose supported kit attacks, with
death, interruption, freeze, range, taunt and the altar-damage veto checked. Ranged contacts use the ordinary projectile
runtime; interception and terrain can end a flight before the altar. Released shots survive their caster's death,
and an earlier objective's shots cannot damage a later altar. The kill quota and an intact altar are both required.
Forfeiture is committed before disconnect cleanup sends; scene views and preview inventories rebuild independently
of the retained objective, preventing duplicate objects and stale inventory removals after reload or reentry.

The map owner's first confirmation enrolls up to six living nearby players, even if a guest entered the map first.
Each challenger has a private preview, reward bank and payout.
Late arrivals and players returning after withdrawal or disconnect spectate without a decision panel or countdown.
The choice with the most confirmed votes wins, with a seeded tie break and a 30-second party deadline.
The last remaining challenger has no deadline.
On timeout or disconnect, the paused tick releases the clock and the next shared area frame resolves the vote.
Spawning during the paused tick can leave clients receiving attacks before the attacker exists.
Players who die or reach seven Ruin stacks lose their rewards while the remaining challengers continue.
Reload restores each challenger's Ruin count. Check for seven stacks again after removing the fighters
and before banking the round. A final hit can land during cleanup.
The Ruin archer's Blast Rain (5292) times five impacts from arrow release. Each checks nearby
challengers independently, even if the original target has left the area.
Native votes use `0x0170`. Round 1 choice leaves the world unpaused; Rounds 2+ hold the instance clock and send the
client pause (`0x01d3`). The `0x016f` Trialmaster override byte is set when `live.Run.BossRound` is true;
Escape-menu unpause cannot release the module hold. Reload restores participants and their individual entitlements.
Several players can capture separate circles; standing together never multiplies one circle's progress.

Eighteen player choices resolve `BuffTemplates` into owned area stat buffs and native buff rows: recovery, area/projectile
speed, buff expiry, cooldown speed, unlucky critical strikes, flask charge prevention, maximum resistance, aura effect
and block prevention. The higher recovery tier replaces the lower one. Failed or withdrawn players lose these effects.
Stateful choices add growing vulnerability, flask Hinder, reflected curses and non-damaging ailments, paid-mana self
lightning damage, random projectile direction, auras affecting enemies, periodic damage suppression and charge loss.
The encounter's `ModTypes` exclude Stormcaller Runes from stone-circle offers. Impurity and Waning Spirit require
the Faridun modifier type. A reload retains the displayed choices because native party votes address them by index.
The four Lightning Rune tiers create native daemon actors and cast their own typed storm skill. Its duration, cadence,
damage, area and first-impact multipliers come from the granted effect; the first bolt stays at the rune's centre.
Daemon counts come from `DaemonSpawningData`. Leaving before arming cancels the charge. Placement within 25 cells,
proximity reactivation and the one-second dwell (half a second at tier four) remain server calibration.

The other ten daemon families have separate executors: physical and elemental charge totems, miasma, damage rings,
quicksand, raging dead, stalking ruin, blistering cold, skulls and sawblades. Native skill rows supply damage and
available timings. Totem buffs use `ExecuteGEAL` commands' seven-second duration and ordered stat values.
Player and minion degeneration includes maximum-life/energy-shield percentages, typed mitigation and elemental healing.
Reload retains hazard sources and deadlines. Ruin counts admitted, unblocked hits, including the shade's skill stat.
Death inside a hazard tick commits forfeiture before deferred cleanup, avoiding re-entry into the trial lock.
Blistering Cold uses the summoner for cadence and its summoned pustule for the charged state and explosion.
Ruinous Wager scales the scripted hits and ground damage separately from the wave monsters. The damage
reduction on the mana-cost lightning choice is inferred from the Atlas wording and applies only to that choice.
Ordinary hazard exposure grants no Ruin. The shade's skills and higher-tier graveyard zombies can apply it on hit.

Stormcaller Runes clear their charge effect at `chargestate=3`. The server sends that state on discharge,
then resets it when the storm expires. Dwell time and the mapping of discharge to that state are inferred.

The guaranteed Trialmaster round owns its skill rotation, three life gates, frozen sequences, delayed contacts,
physical/elemental projectiles, spear pulses, tether and hostile currency. The 75% and 25% gates stop time; the 50%
gate places the native currency objects. `MiscBeams.TrialmasterTether` supplies the chain art.
A paused-tick hook advances the frozen sequence independently of simulation time; combat contacts resume on area time.
The standalone Tower of Ordeals fight uses the same gates. Each shrine can be claimed once.
That legacy map is drop-disabled and has no Atlas node. The 3.29.3d device rejects its Map component
(`0x141d53480`, `MapDeviceErrorNotMap`). The Utzaal node below accepts Inscribed Ultimatums.
Send a new stance at least one simulation tick before the attack. Otherwise the client can select
`BarrageStart` in the preceding stance as Cyclone begins.
The tether measures from the heart and resolves the snap before removing the heart and chain.
`TrialMasterBoss.act` puts spear attacks in stance2. The caster effect alone leaves the actor in the wrong stance.
With Escalating Monster Speed, use the accepted swing duration without the lockstep tail for clip events.
Spear flight time and the grounded spear's 3666 ms retrieval animation run independently of the thrower's speed.
The ground spear starts pulsing after impact and stops when retrieval begins.
The spike mortar already launches six projectiles per trigger. Its association with the spike slam, the two melee
cone timings from the AO damage windows and the spear pulse interval from the nova duration are inferred.

Rounds give currency with Rogue's Markers, Divination Cards, Offering to the Goddess, catalysts, Inscribed
Ultimatums and corrupted maps, rares and uniques. The client's chance modifiers multiply each kind; its stats for
gems, essences, Legion, Blight and other kinds belong to earlier versions. Waves 4 and 8 always give catalysts, the
only reward scaled by map item quantity. Valuable currency and Inscribed Ultimatums start at wave 8. Rares and
uniques carry one Vaal implicit, or from wave 5 sometimes two. Uniques with one leave out tier 5 from wave 5 and
tier 4 from wave 9. Waves past 10 count as 10, and bonus reward tiers bring all of these waves forward. Map tiers 6,
10, 13 and 16 allow Inscribed Ultimatums with 30%, 70%, 120% and 200% more monster life. These rules follow poewiki.
The weights between kinds, the stack sizes and the chances of a second implicit (25%) and of valuable currency (15%)
are our estimates. Item weights come from the server drop catalog where available.
Catalysing and Inscription apply to the map owner alone. Guests keep independent offers.
Temptation Step, Gamblesprint and Relic of the Pact are round prizes. The boss pool includes
Ixchel’s Temptation. Prove Yourself Worthy duplicates the finished primary item with its catalyst
quality, leaving the independent Tainted Catalysts and Brave the Tower stack alone. The Tower
shares the boss pool and receives no trial bonuses. The primary weights use 203 recorded kills
from 3.25 and 3.26 as an estimate for 3.29.

`UltimatumTrial` component 159 (3.29.3d `0x142511d10` -> `0x1428f0110`) contains the area level, encounter/reward
hashes, modifier hashes and a conditional card hash or two unique-name hashes. Character and stash SQLite saves retain
the component in `items.ultimatum_trial`.

The Atlas node `0x49e1` opens the Inscribed Ultimatum in Utzaal. Validate the fixed challenge before the
device consumes the item. Inventory 66 in manager 0 holds the owner's sacrifice. Confirming `0x016b`
commits it to the single round. An unconfirmed stake stays recoverable even if the bag and cursor are
full on disconnect. Players already present can help complete objectives. Only the owner receives a prize,
and the trial ends if the owner leaves. Currency and card payouts use two legal stacks.

Every trial with an outside check draws the client's own ring on that radius for its whole length: MiscAnimated
`UltimatumChallengeRangeIndicator` (`arena_limit.ao`, 1090 units at scale 1), made again when Limited Arena or the
Atlas changes the radius between rounds.

The kill population (up to 24 actors), radius (70 cells), survival duration (15 seconds), circles (1–4, five seconds
each, 23-cell radius), altar life (50 times a normal guard's base life), category weights and stacks, daemon placement
and unexported reach, boss rotation/contact geometry and six-second frozen sequences remain local calibration.
The retail server's complete population, targeting and reward curves are not exported by the client.
PR evidence distinguishes retained-state fixtures from normal visible play.

## Abyss

From two official captures (a level 61 and a level 45 area, 72 crack creates). The pieces stand on a lattice of 125 world
units (11.5 cells; a cell is 250/23 units): the pit (`AbyssFinalNodeBase`) and each crack (`AbyssCrack`) carry the lattice
point in world units in Positioned (flag 0x40) and their MiscAnimated shape row in Animated (0x03 + u32). The client's
pieces were created one by one as the player walked up, at about 250 cells. An arm's first piece is two steps from the pit;
the pit's shape (`AbyssPitOne/Two/Three...`) names the directions its arms leave in. A crack is created open (Transitionable
8 with the 0x80 first-sight bit) and closes 9, 10, 11 one step every 16 frames from its far end; the pit is created closed
(1), opens (2) once the arms are closed and their 25 monsters dead, and is done (4) after the wave of 10-12. The plinth
(`AbyssCirclePlatformClosedChest_01.ao`, the platform that fills the pit under the chest) carries a fixed height: the
capture sent 0 (taken as that area's ground; not verified), so the Gateway sends the terrain height of its cell
(or 0x7fffffff, the client's own terrain, without one); at 0 in a raised area the platform stays under the ground and
the pit stays open. It stands one cell behind the pit along the pit's rotation: a 3.30 capture's final plinth is at
pit + (-1, 0) at rotation 0; other rotations turn that offset (ESTIMATED). The capture's other plinths have other
art (`_05`: -2 cells at rotation 0, -1 in y at π/2) or none (on the pit's cell at π); the level 45 capture's
pit + (0, -2) has no recorded rotation. The plinth's two
properties (`0x40f0fc9c`, `0x7700c879`) carry the pit's id; the reward chest (`LeagueAbyss/FinalChestRareJewellery`, the
pit's cell) carries the area level in its Chest component and is ready 90 frames on (component 6 = 1, Transitionable 2;
a 3.30 capture: 3.000 s; the level 45 one counted 91).
Its open starts with S->C 0x1bd: chest, player, `9002`, `01 00 00`, player, then component 5 = `08 00 00 00` and
Transitionable 3, and drops 4 items (its row's `chest_item_quantity_+%` is 300). Transitionable 3 plays the rig's `open`
clip (666 ms). A 3.30 capture (4 chests) shows the first item 10 frames after the 0x1bd and the next one per frame, all
on the chest's cell; the Gateway paces them so, but keeps spreading their cells because this client leaves items
dropped on one cell stacked there.
The captures never send `0x1f` AbyssRules.
Monsters (`AbyssTwoLeague/*`, extending `LeagueAbyssTwo/AbyssTwoBase.ot`) climb out with their `Emerge` basic action
(skill 0x0101, `abyss_emerge_*` clips, 1.0 to 2.0 s for the wave types; the Consort's is 6.1 s, not seen in a
capture) aimed at themselves at their own cell, flags 0x0800; nothing else is sent to them until the clip has
played (3.30 capture). The capture carries the action in the create; a 3.29 client froze and crashed right after
such creates, so the Gateway sends it as 0x1ab right after the create and keeps the monster busy for the clip plus
one frame. The Crystal Daemon (`Daemon/AbyssCrystalDaemon`) has no Emerge action.
The encounter belongs to the instance; the area's object records give a late joiner the pieces. Walking on a crack did not
start an arm; kills of monsters created 62 to 85 cells from a piece did, one created 91 away did not.

3.29: Abyss is the only source of Abyss Jewels and Stygian Vises (Vise from Ulaman and Amanamu, every kill, poewiki), so no other
reward pool rolls them. No Abyss spawns inside a Breach Hive (3.29.2): the Breach module answers
`GameEvents.LeagueContentBlockedAt` for the Hive's area (its wall/spawner footprint once placed, else the outer wall
ring's reach round its planned centre), and the Abyss skips spots and arm cells there; the rest of the area keeps its
Abyss. A map's
manual Hive whose centre is not known before placement keeps the whole map clear of Abyss (defensive fallback).
Without a scarab, the final pit of an area of level 78 or more can open the Abyssal Depths ("rarely" on the wiki; 10%
ESTIMATED, `abyss.natural_depths.chance_pct`), rolled once per encounter and following its monster family (Lich). Like
the scarabs, that roll also adds the family's boss to the final wave: the Consort (Ulaman's Depths) or a Crystal Spire
(Amanamu's). Not checked in the client.

3.29 parity. Pit and crack minimap icons use the MinimapIcons row names (`AbyssPitActive`/`Inactive`,
`AbyssCrackActive`/`Inactive`, the final pit `AbyssChestActive`); the mapping is an ESTIMATE (the official captures sent
none), hand-checked in the client 2026-12-09. A pit that opened the Depths shows `AbyssPitInactive` under its entrance.
Ulaman and Amanamu get +25% life (3.29.1 notes) through `GameEvents.MonsterSpawnStats`; after the kill three different
`DepthsLargeChest` rows (random, ESTIMATED) appear. The server has no Spire immunity phase to remove.
Zorath and the Hollow: four different Zorath's Eyes in the Map Device still open The Lightless Hollow through a
module-side `MapOpening` recipe, because the client's head-socket window has no server path and `MapDeviceRecipes` row 73
lists a dummy item. Inside, the skull receptacle (`AbyssPinnacle`, packet `0x02c4` and task `0x1567`) lets the map owner
place four distinct Eyes still in the inventory, validates them live, and consumes them once on resurrection to spawn
Zorath. After the kill the pit skull (`AbyssReclamation`, task `0x6830`) and both layout transitions serve the four-jewel
exchange for one Reclaimed Malevolence. Eyes and state persist in ContentState. Eyes drop from Ulaman and Amanamu (20%)
and Kurgal (50%, preliminary); Zorath's immunity (15 s at half life), unique pool and Crystalfall 10% are estimated from
poewiki/poedb. No area spawns Kurgal yet (`AbyssLich` builds Ulaman's and Amanamu's arenas only), so the Eye of the
Inevitable has no drop source in normal play; its Abyss league row in `drop_currency_sources` stays enabled.

**Testing:** `Game_LEAGUE_CHANCES=Anarchy=100` (CoreLeagues ids, comma-separated) gives that chance in every area the
Gateway populates. `Game_ENCOUNTERS_AT_ARRIVAL=1` places each encounter about 12 cells from where the player arrives.

## Bestiary and Sulphite scarab boundaries

The pinned client tables supply all twelve Bestiary scarab/lure inputs and seven Sulphite inputs, including legacy
rows. Family lures use BestiaryCapturableMonsters, BestiaryGroups and BestiaryFamilies; Shadowed Crow selects
AtlasMorriganBeast rather than a similarly named ordinary bird. Herd, Duplicating, Crow, Greed and Fumes modify an
existing master encounter; they do not independently guarantee one. The base scarabs and legacy lures carry that stat.

Two-Hearted Hunt gives a red beast an extra modifier from its family's spawn tag. The 100% roll grants
a separate BeastChanceToNotBeConsumed modifier. Its 10–40% value rolls at Blood Altar ritual start; if the ritual
aborts during spawn, reloads mid-combat, or fails final commit, reserved beasts are refunded once.
Tier odds are estimated. Natural Selection weights red kinds inversely by the number in their Bestiary group,
an estimate because BestiaryEncounters supplies no rarity weights.

The account/league capture store retains the capturable row, variety, level, rarity, modifiers and separate copy IDs.
Its source identity prevents repeated kills or reload from crediting the same capture twice. The mission snapshot
keeps each red beast's separate wave and random progression. The Menagerie sends it to the client (S→C 0x21b, ids
from `BestiaryCaptures.WireId`, with each beast's mods that the client data knows) with species-gated recipes unlocked
via 0x220; the Blood Altar
(0x7b kind 0x17, craft C→S 0x21d) takes the four beasts selected by manual override or recipe-ingredient match scoring
(named ingredients take the first matching beast, unnamed ingredients take the lowest-level match, and remaining
filler slots score `listIndex + (sameGenusAsNamed ? 1000 : 0) + level * 5` while protecting red beasts).
Itemising is the book's Ctrl + click (C→S 0x221) and is free; the client offers it only with QuestFlags
`ThisIsMyHideout`. The base mission's level/count mapping, equal red selection weights and map fallback
pool remain estimates. The full store retains 1,000 entries and replaces the oldest; the replacement order and the
party capture share chance are local approximations. The official
[3.20 party change](https://www.pathofexile.com/forum/view-thread/3323944#bestiaryparty-play) establishes per-player
chance and guaranteed instance-owner credit, but does not publish its exact constant. A missing owner falls back to
the capturer; nearby party members within 250 cells roll the party quantity bonus as their share chance. Restored
imprinted beasts also record their species.

Sulphite retains the shipped resource curve and existing party yield formula, with owner-only scarab bonuses,
map quantity, mined-sulphite modifiers and equipment capacity. The three deposits have a shared single-use claim.
Fumes adds its 50% quantity once, preserving other encounter quantity and other stats, and uses a separate retained
mark for the native enrage presentation. Its radius, guard placement and combat tuning remain local approximations.

## Ritual

CoreLeagues 20 is rolled by the module at `AreaPopulated` in maps (`ExtraTerrainFeatures.LeagueCount`; `map_area_contains_rituals`
forces it) and in the retail 3.29 campaign areas carrying `MapActsRitualSpawn` in `WorldAreas.ModsKeys` (`1_2_8` The Northern
Forest and `1_2_13` The Dread Thicket, 3 forced altars). Maps roll 3–4 altars by level (`RitualBalancePerLevel`; 4 with
`map_ritual_encounter_count_is_four`), each with a rune and its guard packs. Nothing is sent until a player comes within 250
cells of an altar; it then shows, spawns its guards, and ties hostile monsters in its 87-cell circle while inactive. Tied deaths
spawn BloodPools and credit the altar; clearing all tied monsters marks it ready (`S→C 0x165`). Clicking a ready altar starts
the waves, activates circular arena containment (`RitualBlocker` ring radius 87), sets `is_in_ritual` (enabling life/ES recovery
ceilings), spawns rune daemons/hazards, and grants Tribute (`S→C 0x167`).

**Favour window (3.29.3c/d verified):** Each page rolls 18-24 base offers, scaled by `map_ritual_reward_count_+%`
(100 per Ritual Scarab of Abundance, additive), sorts due deferred items first and all other offers by current Tribute
cost descending, and first-fits them column-major into the 12×10 grid; offers past 120 cells are dropped from the
lowest-cost tail. `S→C 0x0166` (`0x1421b5aa0` → `0x14250f110`) carries `u32 BE tribute`, `u8 rerollsUsed`,
`u8 count`, `count × (u32 BE itemId, u16 BE buyCost, u16 BE originalCost, u8 flag)` sorted ascending by `itemId` (`0x140320c60`),
`u8 totalAltars`, `u8 completedAltars` (`buyCost=0xffff` = hidden placeholder `HiddenItem*Ritual`, `originalCost=0xffff` = not
deferrable; `flag` 0 normal / 1 deferred / 2 warning / 3 final warning). `S→C 0x007b` kind `0x38` opens `RitualRewardWindow`
bound to a Manager-1 shop inventory (`0x620`, `flags=0x60`); Manager-0 row 57 (`RitualSavedRewards1`, `invId=58`) mirrors the
per-character persisted deferred items (`CharacterSaves.ModuleData` under `ritual.deferred` in `CharacterData`) for the
client's 50-item defer cap (`0x14032049e`). `QuestFlags` row 2020 (`IsMapOwner`) is granted to the instance owner via `GameEvents.AreaQuestFlags`
and flushed in `Placed` after `AreaPopulated`. Client actions: `C→S 0x0169`
(open), `0x0168` (reroll, base cost from `RitualBalancePerLevel.__col13`), `0x0283` (buy/claim, 18 B), `0x0284` (defer, 6 B,
min area level 47).

**Vessels, Scarabs, Atlas & Omens:** Using a `Ritual Vessel` (`CurrencyRitualStone`, `C→S 0x0074`/`0x0079`) on a completed altar
captures its first-kill monsters into a `Blood-filled Vessel` (`RitualFragment`, item component 157 `RitualEncounter`: `u8 count`,
`u32 LE monsterLevel`, `count × (u16 LE MonsterVarieties HASH16, u16 LE count)`, `u16 LE WorldAreas HASH16`, persisted in
`items.ritual_encounter`). Placing up to 4 Blood-filled Vessels in the Map Device injects their captured monsters and stacking
bonuses (+5% IIQ via `MapFragmentMods` row 247, +20% spawn speed/max alive/rewards). All 4 Ritual Scarabs, Ritual Atlas passives
(`Immutable Dogma`, `Arbitrary Tenets`, `Occult Devotion`, `Sacrificial Due`, `Answered Appeals`, `Flexible Dogma`, `Secular
Focus`, Wisps buff `2502`), and all 16 `AncestralOmen*` Omens (1 per combat area) are wired.

## Mercenaries (CoreLeagues row 28)

A map area rolls one mercenary of the Mercenaries of Trarthus at its WorldAreaLeagueChances chance (column +0xa4: 8% in
a map area, 0 in towns and the campaign's other areas). `LeagueChances.Count` returns 0 for the row (it is "not rolled"), so
`Mercenary` reads `ChanceOf` as the Delve sulphite does and adds the map's stats: `map_mercenary_league` forces it,
`map_disable_mercenary` and `map_disable_mercenary_from_chance` remove it, `map_mercenary_additional_chance_%` and
`map_mercenary_chance_+%` add to and scale the chance. The stat ids are the CoreLeagues columns' stored values plus one.
Of 221 official areas, 23 carry the Mercenaries rulesets; four of the five map ones hold exactly one mercenary, a unique
at the area's monster level.

The mercenary is the instance's. It waits friendly and scripted (team 70, `encounter_state` 1), a click opens the panel,
and the panel's duel choice (a 0x2ca action of ruleset 161) starts a countdown of 54 frames. The duel starts in place on
the same entity id: hostile species/map/ailment/ES/aura modifiers initialize once (honoring
`monster_no_additional_player_scaling`), `0x01be` switches Positioned team from 70 to 1 (in 3.29 `Client/Game.exe`, team
matrix `0x144494810` marks team 70 friendly to team 0, so without `0x01be` the actor stays untargetable), `0x01b3`
clears `is_encounter_mercenary`, `0x01c1` adds `kitava_heart_damage_taken` (3.29 row 919; 6 s duration estimated from
3.30 capture), `0x02bc` sets `encounter_state` 2 and clears NPC dialogue (0, 0); defeating the mercenary allows hiring
or item/currency claims. The rulesets 161 and 162 are added by 0x1f when the mercenary is placed or a player enters.
Wild and allied actors carry rolled skills at `0x8080 + 0x400 * i` (slot stride from 3.30 capture) with no support
records and their support stats inline (`EncounterGrantedEffect` wild, `GrantedEffect` allied); wild creates use
`AnimationSeed = id & 0xffff`. Allied combat creates carry BaseData owner links `0x9cfcf040` (`owner`) and `0x797100de`
(`mercenary_owner`) and the `Is Minion` team bit (`0x8000` on 3.29 player team `0`), plus full `ClientStats` (level,
weapon/damage/attribute stats, pools, ES recharge via `EnergyShield`, resistances, `cannot_die`, `is_player_minion`,
`is_hired_mercenary`) and `0x2909` Move. Waiting town/hideout roster mercenaries omit the `Is Minion` bit so the client's
`0x140166320` mouse picking and `0x1415e08f0` NPC interaction labels work; active followers keep it. `AreaStats.SetAll`
zeroes departed gear/aura keys on refresh. 3.30's `0x0292`
skill-tags packet is not ported: 3.29 `0x0285` is CallFunction and 3.29 `0x0292` reads only two bytes, while the client
derives ActiveSkillTypes from the granted effect. Hired followers fight alongside the player, share auras and update
gear/stats live. Remaining gaps: verifying the 6 s duel-buff damage curve, rolled-slot parity against a 3.29 capture,
and the header listing of the two rulesets.

## Delirium scarabs

The five current scarabs use the existing map Mirror encounter and composed instance stats. Only the base scarab
guarantees a mirror. Mania scales reward-counter points and monster depth (capped at 100%); Paranoia adds two initial
types. Neuroses places Omniphobia and Kosis through the ordinary monster path and adds a distinct reward type per
boss killed. Their ids, spawn and reward flags survive module reload and reentry; repeated boss callbacks pay once.

Ruthless Unending Nightmare (Atlas passive 44043) keeps the Mirror fog active and clears the reward
tiles on entry, including when the whole party returns. A map opened with Delirium layers keeps its own
reward types. The client reads `RandomHeightOffset` and `RandomNumber` as soon as a Faridun pod appears.
The eight variants use the actor's animation seed. The offset stays at ground level because the client
gives no distribution. Reload preserves the original pod triggers, spawn limits and volatile fuses.

Delusions prepares newly generated map drops before ground publication, including containers and encounter rewards.
The ground hook has no game rules. Player drops and restored ground objects bypass it; duplicate references to the same
generated item share its result. Unique maps and maps already carrying Delirium layers keep their original modifiers.
The enchant uses `AfflictionMapDeliriumStacks` and `AfflictionRewardMapMods`, with the reward formatter's one-based values.
It applies independently of whether the map contains a mirror.

The Mirror's fog speed, population, depth scaling and reward rates remain estimates.
Neuroses uses the existing boss kits and places both bosses in the first spawned group. Found maps draw 1–5 layers and
reward types uniformly; the client tables supply their identities and 20% layer size, not the retail distribution.
Permanent Delirium-map gameplay is a separate engine from this scarab's found-item enchant.

Touch modifiers (Mods rows 22734 to 22737) sit on a few of the map's own monsters in the fog. In five recorded areas
15 of 2045 Normal and 15 of 256 Magic monsters had one, always the same kind within an area, and no Rare, Unique or
fog-spawned monster did. Such a monster shows buff row 390 with visual 1310. Its unblocked hit adds one to the player's
debuff (BuffDefinitions 1496 to 1499, at most ten, three seconds), which goes when the encounter ends. The debuff
itself was not recorded: its time comes from the 3.10.0c notes.

Vengeful Blast (Mods row 22742, the light is visual 1306) was in two of those five areas, there on 16 of 837 Normal and
7 of 103 Magic monsters, never beside a Touch. The death creates `AfflictionFlameblastOnDeathDaemon` on the spot in the
same frame. Six frames of 33 ms later it uses `AfflictionOnDeathFlameblast` on its own cell, carries
`charged_blast_counter` from 1 to 10 (4.5 frames a stage), bursts once 49 frames after the use and is gone 12 frames
after that (18 recorded blasts, all alike). The burst hit totems and minions too. The radius is the skill's own:
Flameblast's 20 less its 20%.

Vengeful Grip (Mods row 22744, the light is visual 1305) was in four of the five areas, there on 4 of 1426 Normal and 7 of
191 Magic monsters. The death creates `AfflictionAnomalyOnDeathDaemon_` and, in the same frame on the same cell, a ground
object with GroundEffects row 163 (TemporalAnomaly, art variation 2), 4.0 seconds left and a scale of 1.449, which is 20
cells for that art. Whoever stands in it has buff row 1033 until they leave it or it ends (the player, minions and totems
in 7 recorded grounds). The slow is the stat `action_speed_-%` of `AfflictionTemporalAnomaly`, 25 at level 1 and 75 at
level 83. The daemon uses no skill.

Vengeful Bones (Mods row 22733, the light is visual 1309) was in one of the five areas, there on 7 of 331 Normal and 2 of
78 Magic monsters. The death creates `AfflictionCascadeDaemon` in the same frame. One frame later it uses its third skill
(0x4002, `EASAfflictionCascadeDaemon`) with the player as the target. 29 frames after that the first S->C 0x1ce of its first
skill (0x4000, `AfflictionCascade`, whose art is `spikes.ao`) comes on its own cell, then five more, each 10 frames and 12.5
cells on in a straight line; 11 frames after the last the daemon is gone. That is GeometryTrigger Id 158, the variation of
its second skill `AfflictionTriggerCascade`: `__col3` 6 eruptions in `__col4` 2000 ms over `__col7` 75 cells. The line points
at the player's cell at the first eruption, not at the use (within 6 degrees). The radius is `__col6` 12 of GeometryAttack
Id 425: the player was hit at 10.0 and 12.4 cells and missed from 16.0 up, totems were hit up to 14.9 cells from the cell
they were created on.

Vengeful Pack (Mods row 22745) and Vengeful Gang (22746, both with the Touch's light, visual 1310) were in all five areas, on
8 of 2045 Normal and 2 of 256 Magic monsters, Pack about four times as often as Gang. The death creates
`AfflictionSummonDemonPackOnDeathDaemon_` (Pack) or `AfflictionSummonDemonPackOnDeathDaemonMagic` (Gang) in the same frame. One
frame later the daemon uses its nova (0x4003) and one of its three summoning skills (0x4000 to 0x4002), both by 0x1ce, five
Normal (Pack) or Magic (Gang) demons are created 3 to 13 cells away, and it is gone. Which demons come is the skill's
`alternate_minion`, for the daemons and for the fog's pods alike (41 summons): 473 brought AfflictionMinion6_ and 1 (38 : 7),
482 brought 2 and 5_ (23 : 4), 483 brought 4 and 3 (37 : 5), 481 brought 6_ and 4 (42 : 36).

Vengeful Stalker (Mods row 22741, the light is visual 1307) was in two of the five areas, there on 14 of 877 Normal and
8 of 75 Magic monsters. The lethal hit leaves the carrier at 1 life and creates `AfflictionTeleportAndExplodeDaemon`,
which 2 to 8 frames later uses `AfflictionDaemonTeleportExplodeKill` on a target (a player, minion or totem, 29 to 97
cells away). 13 frames after the use a 0x1b7 puts both at the target's cell less 6 on each axis (9 of 10 within a cell,
whichever side the carrier came from), and the carrier gets `ignored_by_enemy_target_selection` and
`virtual_is_hidden_monster`. It goes on walking and attacking, and the daemon has a 0x1b7 to its cell each frame. 51
frames after the use (also 55 and 57) the blast lands, the carrier's life goes to 0 and both are removed without
a corpse. The centre is the place of arrival: from there it hit at 7 to 23 cells and missed from 26 up (one miss at 7
cells is not explained), from the carrier's own cell hits and misses overlap. The server uses 20 cells, the action
class's radius, and measures to the target's centre. The server's own choices: the daemon targets the nearest
eligible player within 100 cells (re-picked at arrival; the official daemon also takes minions and totems), explodes
at the carrier's own cell when nobody is there, and lets the carrier die without the blast when the encounter ends
first.

Spatial Distortion (Mods row 22727, the light is visual 1313) was in three of the five areas, there on 5 of 1671 Normal
and Magic monsters. `AfflictionSkillDaemonPackTeleport` is invisible beside the living carrier and uses
`AfflictionBeamMonsterGTPackTeleport` on a target (a player, minion or totem) within 120 cells, again after its cooldown
(10 to 6 s by level). 29 frames after the use a 0x1ce of its second skill goes to the spot 25 cells before the target's
cell of the use, or to its own cell when the target is nearer. 14 frames later
`AfflictionSkillDaemonMonsterPackTeleport__` ("Manifested Demon") is created there and, a frame later, casts
`AfflictionPackTeleport` at the target's cell of that moment. At 75% of the cast the area hits and each living member of
the carrier's pack gets a 0x1b7 in the same frame: the carrier to the aimed cell, the others as far from it as they
were. Other packs nearby stay, and so do the dead of the pack; a dead carrier's corpse does go. They attack in the same
frame. At the cast's end the apparition's life goes to 0, 30 frames later it is removed. The action class's radius is 30
cells, with the skill's 25% less 22.5: totems at 7 to 22 cells were hit, from 29 up none.
The server's own choices: the daemon is made for each use and targets the nearest eligible player within 120 cells (the
official daemon also takes minions and totems); a carrier's corpse that died after the beam landed stays where it is and
cannot be destroyed or consumed (the official one goes with the pack); a player who has left or died as the apparition
begins to cast is replaced by the nearest other eligible player; and the official daemon's second 0x1ce of a third skill
on a non-monster object is not sent.

Banishing Flame (Mods row 22729, the light is visual 1311) was in two of the five areas, there on 5 of 1003 Normal and
Magic monsters. `AfflictionSkillDaemonFireSnap` uses its fourth skill, 0x4003
(`EmptyActionSpellAfflictionSkillDaemonFire`, which has the cooldown). 29 frames later a 0x1cf of 0x4000 goes to the
target's cell of the use (clip 2, .95 s, "contact") and in the same frame the 0x1ce of 0x4001 to the spot: 20 to 25
cells from that cell in any direction (GeometryTrigger 160), not on the line to it. The apparition,
`AfflictionSkillDaemonMonsterFireSnap_`, was not recorded; the server gives it Spatial Distortion's times. Its
`AfflictionFireDemonBeam` has the contact of `firesnap_01` at 1.829 of 3 s, 7 cells ahead, and `fire_beam.ao` then
hits at .1, .25, .4, .5, .6, .7, .8 and .9 s in a rectangle of 60 by 15 cells. Whether one target takes all eight hits
is not known.

Crushing Terror (Mods row 22731, the light is visual 1314) was in none of the five areas; the server has it in one encounter
of five, there with Banishing Flame's share. `AfflictionSkillDaemonSlamma` has the same four kinds of skill as the daemon
of Banishing Flame, so the server gives it the same use and beam; its spot is 5 to 10 cells from the target
(GeometryTrigger 165). `AfflictionSkillDaemonMonsterSlamma_` casts its second skill (`EASAfflictionSlamma`, 2170 ms as long
as the clip `groundslam_01`, with the cast speed) and at the clip's contact (1.404 s, 4 cells ahead) a 0x1ce of the first
goes out, `AfflictionDaemonSlam`: a circle of 20 cells (GeometryAttack 432).

Cascading Storm (Mods row 22728, the light is visual 1313) was in none of the five areas either; the server has it as it has
Crushing Terror. `AfflictionSkillDaemonLightningBolt` again has the four kinds of skill, its spot 10 to 15 cells from the
target (GeometryTrigger 151). `AfflictionSkillDaemonMonsterLightningBolt` casts its third skill
(`EASAfflictionLightningModDemon`, 2500 ms as long as the clip `spellcast_lightning_01`), which turns to the target until
1.76 s. At the contact (1.964 s, 13.8 cells ahead) the line of its second skill starts there, the way it faces:
GeometryTrigger 156, 6 strikes of the first skill (`AfflictionLightningStrike`, 11 cells, EffectDrivenSkill 29) in 800
ms over 60 cells, read as the line of Vengeful Bones: 133 ms and 10 cells apart, each a 0x1ce on its cell.

Vengeful Chase (Mods row 22743, the light is visual 1309) was in one of six official recordings (map_T9_magic_01), there
on 10 of 320 Normal and 3 of 74 Magic monsters; the server has it in one encounter of six with those shares. A carrier
that dies in the fog leaves `AfflictionSummonVolatileOnDeathDaemon` at its cell, which names it as its parent. One frame
later the daemon uses its one skill (`AfflictionDaemonSummonVolatile`, a 0x1ce) and one chasing `AfflictionVolatile`
core is there with the daemon as its parent. The server tries 3 cells west and 1 south, then the closest walkable
alternative within 1 to 4 cells of the death, then the death cell itself. The daemon goes 29 frames after the use.
In the recording every daemon brought exactly one core.

Vengeful Skyfire (Mods row 22747) is in none of the official recordings; the server has it in one encounter of five,
there with the share of Banishing Flame, and its light is the client's row for the modifier (visual 1309). A carrier
that dies in the fog leaves `AfflictionFirestormOnDeathDaemon_` at its cell, which casts `AfflictionOnDeathFirestorm`
(action `FireStorm`, 2400 ms) on the spot 6 frames later, as Blast's daemon does. When the cast ends the storm lasts
its 900 ms: the skill has no `fire_storm_fireball_delay_ms`, so the server drops a fall every 100 ms (9 falls), each a
0x1ce of the skill, within 5 cells of the daemon (base radius 10, `firestorm_base_area_of_effect_+%` -75), each
burning 5 cells. The skill carries `firestorm_use_server_effects`: the server sets off each fall. The daemon goes 12
frames after the last fall.

Vengeful Soul (Mods row 22732) is in none of the official recordings either; the server has it in one encounter of
five, there with the share of Banishing Flame, and its light is the client's row for the modifier (visual 1308). A
carrier that dies in the fog leaves `AfflictionSoulMortarDaemon` at its cell, which 6 frames later lobs one
`AfflictionSoulMortar` (ActiveSkills `monster_mortar`, spread 8, 40% less area) at the nearest player through the
monsters' own mortar path, which owns the cast, the flight and the landing. The daemon goes 3 seconds after the end of
the cast; with no player in the area it lobs nothing.

## Buried Sentinels

The map roll uses the Sentinel row of CoreLeagues. The map owner's cache pickup sets `interacted` on component 2,
clears InteractionAction on 3 and records one open attempt on HeistRewardDisplay at 7.
`SentinelRandomEncounterRules` accepts deployment (mode 0) and dismissal (mode 1) through C→S `0x02ca`. Its 3.29 reader (`0x14175b630`)
takes S→C `0x02c9` mode 0 with two bytes for availability and state, or mode 1 with a little-endian u32 drone ID.
Modes 2 and 3 clear the ID and set state to spent and idle respectively.
Drone2 has shared states `tags_remaining`, `drone_total_lifetime` and one `drone_lifetime` timer.
The non-crafted base with the largest tag limit and the pulse interval are local choices.

## Wild Eagon

EagonWild's component 6 orders its fields as `siphon, activated, targetable`. The idle state is `0,1,0`.
Approach or tear use starts siphoning with `1,1,0` and a private `0x01c7` line. Dismissal hides him with `1,0,0`.
The first quest allows targeting between tear use and the Thread Coordinates dialogue (NPCTalk 3672).

## Essence Adaptation

Monolith.ot disables targeting and hides the icon when Transitionable (component 4) reaches stage 4.
The three clicks advance stages 2, 3 and 4. Component 6 carries the targetable state on creation.

The client flag `map_essence_imprisoned_monsters_enhanced_for_each_essence` enhances the released rare for every
essence it currently holds, including transfers and corruption. One additional roll of each essence's native common
damage/toughness and quantity/rarity rows supplies the extra scaling. This doubling of the common contributions is
local balance, not an exported retail coefficient. Aura/daemon and display rows stay single, and guaranteed essence
items keep their identity and count. The release snapshot retains the rolled mods through reentry and module reload;
it does not recompute the enhancement on entry. Encased previews, magic guards and Crystal Resonance's map boss do
not receive the scarab's enhancement. Crystal Resonance's pending inherited essences persist in ContentState and a map
boss drops all pending essences on death, clearing the carrier once the drop is awarded.

## Influence, Legion, Abyss and Mercenary scarabs

The twelve Shaper/Elder/current Influence inputs use the client fragment flags, pack lists and monster drop mods.
Interference places one supported standalone guardian beside a map boss. Influenced equipment retains its influence
and rarity; additional rare drops receive independent item rolls. Base influence density is calibrated at ten packs;
the retail pack total and spatial distribution are not published by the client.

The nine Legion inputs compose monolith counts, generals, war hoards, sergeants, Maraketh, repeated breakouts and
spreading Emblematic rewards. Frozen and released actors retain their encounter identity through restoration.
Life/damage increase by 50% per repeated breakout and 100% for spreading; these difficulty values are calibration.
The existing army population and chest/drop weights remain estimates.

The nine Abyss inputs retain independent pit plans and reward claims through reload and reentry. They compose
extra pits, pack size, guaranteed Spires, Depths entrances, Consorts and non-final pits' Abyssal Crystals. Depths has
a return to the parent instance and uses the existing generated Lich areas, matched to its monster family. The removed
non-Lich Depths areas cannot generate in this client. The new inputs reuse the captured crack/pit lifecycle.
An area's Abyss also takes the pit stats of the Atlas passives and Eagon's mission map (`AbyssEncounter.AdditionalPits`):
fixed extra pits, the 15% Surpassing chance per Additional Pit Chance node, the 2- and 3-pit chances (Sustained Horde)
and Trail of Destruction's lucky roll. Another Abyss in an area that has one adds two pits instead (poewiki "Abyss").
Abyss Scarab of Multitudes ("increased Monsters per fed Soul") raises an arm's batch once, on the first death, beside a
still-open part of the fissure (the pit-side piece counts only before the fissure starts), of an enemy that is not one
of the fissure monsters (200% with two scarabs: three times the batch), not again for later deaths. The added monsters
join the arm's closing steps that are still to come. The client gives no souls-per-chasm count (ESTIMATE).
Extra-pit placement, rare-monster distribution and crystal reward count are local models; the base encounter's
recorded capture evidence does not establish retail parity for them.

The four Trarthan inputs select Infamous builds, unique equipment, wild companions and their quantity/difficulty
modifiers. Wild mercenaries pay actual carried items through ordinary ground publication once. The ordinary hire
panel and duel remain the base module's route. Carried item selection is uniform without replacement; build/equipment
weights and the difficulty curve remain calibration. Following, party AI and all league gameplay beyond these scarab
effects remain separate work.

## Expedition, Incursion, Betrayal and Pandemonium scarabs

The nine legacy/current Expedition inputs compose encounter admission, explosive counts and radius, runic markers,
and remnant prefix/suffix counts. Runic increases add markers without replacing the ordinary population. Remnants
exclude duplicate modifier families. Logbooks retain each location, faction and implicit roll through inventory and
stash storage; Infusion prepares four implicits per location on newly generated ground items. The baseline runic
logbook chance is calibrated at 2%. Each detonated remnant under Infusion adds 20% life, 10% damage, 20% quantity and
20% rarity to subsequently unearthed monsters; this curve and uniform remnant selection are server calibration.

Expedition Logbooks (`WA 1810..1824`) activate from Dannig's hideout Expedition Map UI (`C→S 0x00d9`,
`PortalVariation = 169`) or the `RandomContentLogbook` Atlas anomaly (`MapDeviceRecipes[87]`, `WA 1812`), using
`ExpeditionPlugin` (`0x086a`) Logbook mode (`state[0] & 0x02`), `ExpeditionBalancePerLevel` (`__col1 == 1`: 12–20
explosives, 35–39 typed chests, 20–25 biome remnants, 135 markers), and `ExpeditionStandaloneLifeScalingPerLevel`.
Logbooks support retail rarity rolling, faction-gated boss implicits (`Stat 14744`), Faridun implicits (`Stat 22429`),
and Blessed/Vaal/Mirror/Binding currency crafting. Explosive blasts unearth buried subterranean entrances across all
10 `ExpeditionTerrainFeatures` side areas (`WA 1827..1836`, including 35 Ancient Kalguuran Text lore entries turned in
to Dannig) and Medved/Vorana surface chambers, while Uhtred (`WA 1825`) and Olroth (`WA 1826`, 9-state controller,
2-click dynamite phases, and Verisium Altar unlocking `Descendancy[10]` Olroth Bloodline) inhabit subterranean boss
arenas. All four vendors (Gwennen Ward gambles, Tujen haggling, Rog 82-deal crafting in row 42, Dannig discounted
exchanges) enforce level 35+, persist stock across restarts, and apply Runic Astrolabe, Ruthless (`HardMode`), and
3.29 reward-pool parity (excluding retired Incubators, Timeless Splinters, and Abyss Jewels).

The four Incursion inputs force eligible Alva missions, add the table's 12-16 map packs, increase room population and
roll the Champions minimum rarity once per incursion. Killing an architect in the final room with Timelines
gives one Chronicle when the room ends. It randomizes the copy’s tiers independently of the saved plan.
Treasure Hunt enables cursed treasures. Each costs eight seconds to open.
The additional rare rewards for killing architects guarantee one Temple modifier per item.
The Omnitect rolls the four room bonuses for those rares independently.
Base types and weights for these modifiers are estimates.

The Architects' `combo_01` plays right and left slashes before the stomp.
Topotante uses the shared `fire` cue for lightning (9586). Tacati's chaos hit (6914) uses the
positioned `chaos` cue before movement. These skill bindings are inferred.
Tacati's Ruckus (7943) triggers cascade 8439. Its nine arms use five distinct directions.
Overlapping upheavals (6750) share one hit per player. The mix of single and six-shot volleys is inferred.
Topotante's 7930 triggers 8438. At level 68 and above, four arms strike at 40 then 20 cells from
the original aim. Each valid strike (7812) leaves a marker (7816) that releases six Sparks (7844)
two seconds later. A party member leaving after placement does not cancel the volley.

If the low-level architect pool runs out, a former challenger can return to finish the plan.
At completion the Shrine of Empowerment and Sanctum of Unity upgrade one or two connected
neighbours. The Temple Nexus upgrades every eligible neighbour, even across closed passages.
This happens once, before saving the finished rooms or making a Chronicle.

After 12 incursions Alva offers Enter Temple and Take Temple Chronicle.
Enter Temple triggers Alva’s portal animation and voice line through `open_temple`.
It opens six portals at a free map device in the player's hideout or the Karui Shores.
Hideout portals appear for the whole party. In Karui Shores they are personal by default.
An eligible guest with no active town portals can select the owner’s party travel button to see the remaining
portals at the device. Each entrance spends a portal from the same run.
When the previous map has portals in another area, Alva and Jun can replace it after Auth confirms its
instance expired. An unopened map or pending first entry still reserves the device.
Elsewhere and when another map still reserves the device, Alva takes the player straight in once.
The return portal and checkpoint lead back to the source instance. A Portal Scroll moves this exit
without granting another entrance. Party travel cannot enter a direct run.
At the map device, select the Temple of Atzoatl node next to Cage to open a Chronicle.
The single-item recipe uses Atlas node `0x329b` and grants six portals.
It uses the same level, room mods and connections.
The panel, the Chronicle and the terrain plugin share the client's room and passage order.
The panel reads 26 open passage bits starting at byte 29 of the plan.
Character saves retain the original graph order and store closed passages.

The map owner starts the room. Anyone inside can kill an architect or open a passage for that plan.
The owner’s plan saves at timeout. Monster loot and cursed treasure fall beside Alva on return.
Stones of Passage drop inside the room and expire with it (ClientStrings 4002–4003).
If the owner leaves before timeout, party members return to Alva and the room resets without paying out.
Once the plan saves, losing a connection during the return still spends the portal and pays the room once.
On 3.29.3d, sending `0x7b` kind `0x18` with value 0 reopens the panel. Use only `0x223` to clear the active room.

Armour and weapon caches can be tile markers. Other caches and strongboxes use the room's markers.
The client supplies chest weights, Ruthless pools and implicit modifiers, including +350% quantity
on cursed treasure. Base item counts and the contents of each themed pool remain estimates.
The six architect chests roll a unique, or a magic item on a miss, plus two or three rares.
In Ruthless a miss gives a Sacrifice fragment and these chests omit the modifier gear.
The Roomba log cited in the Omnitect reward SQL records 446 uniques from 1,647 chests.
The resulting estimate combines room types and versions.
The Omnitect's primary roll awards one unique or level-eligible Vial. A room can add a second
Vial, even below level 50. The nine tier III weights total 9,932. The estimated scale of 100,000
reflects 45 bonuses from 1,623 runs with unknown room compositions. Ambition rolls independently
at area level 80 or above. Three of 149 belts in the 3.29 sample had two corrupted implicits.
Temple caches commit their items before the opening animation. If everyone leaves during the delay,
the next visitor sees the remaining shared items with any unexpired allocations.
The Breach room places one Unstable Breach per tier, with 10% and 20% faster time at tiers II and III.
Ahuana drops an additional unique at every sacrifice tier outside Ruthless.
In Ruthless the alternate room descriptions in `IncursionRooms.__col19` match the modifiers in
`__col20`. An empty alternate list removes the normal bonuses, including faster Breaches.
Both Alva and the map device apply the league’s mod values.

The Temple seed selects one of seven Tempests from the room weights. Player and monster durations
use the two millisecond fields in `ExplodingStormBuffs` in that order, an inference.
Spirits at room markers supplement the roaming count. The three Torment tiers add 5/5/5 roaming
spirits normally and 3/5/0 in Ruthless. Sadist's Den grants one possession per architect and
Omnitect in Ruthless. Its normal description says several, estimated at two. The green egg clusters use the same caustic effect as
the two linked clusters. Distant spike waves and darts keep their clocks while offscreen.

The Locus of Corruption and Doryani's Institute each give the map owner one use.
The button spends a hidden currency in inventory row 38.
Closing the window or trying an invalid target preserves the charge.
The charge also expires on a successful double corruption that destroys the item.

The Throne of Atziri needs its `ArenaCenter` marker in the client for empowered casts.
`Atziri.act` supplies the 18 spear contacts, 10 or 20 Storm Call marks and 6 or 10 Flameblast stages.
Storm Call chains at 80 ms or 125 ms. The impact radius inferred from the art, the starting action
index for marker placement and the Flameblast radius per stage are estimates.

The Omnitect's thruster (6916) hits players within 10 cells of the boss (GeometryAttack 38).
Each unblocked hit refreshes that player's one-second debuff and adds 50% more damage to
subsequent thruster hits, up to 100 stacks (BuffDefinitions 1162).

At half life the Omnitect stops attacking while Energised Phantasms approach.
Each phantasm that arrives begins a 1.5 second sacrifice (7940). Its 1,048 ms contact triggers
the explosion (6915, GeometryAttack 35, radius 20). A kill before contact prevents both the explosion
and that share of the shield refill. The wave keeps its original timeout and shield progress across reloads.
The eight starting positions come from the boss room's movement markers.
Each arrival grants the difference between successive eighths of maximum shield. Together all eight
grant a full pool, preserving damage taken between arrivals. Wave size, the one-eighth share and the
timeout for blocked phantasms are estimates.
The Forge and Lightning rooms activate attacks at the Omnitect's turret and wall positions.
Each lightning initiator starts five pairs of wall turrets. Tier III starts both banks together
(IncursionRoomBossFightEvents 8). Each turret charges for 1.5 seconds, then fires 250 ms into
the 533 ms cast. The turret resets at the end of that cast.
Forge sweeps cast for six seconds and cool down in eight. The sweep can hit from 1.497 to
4.503 seconds into the cast, the spray events in `VaalSaucerTurret9.ao`. The 39 by 20 cell
strip sweeps through 110 degrees and checks positions every 67 ms. Each player can take damage from
a given sweep at most once every 250 ms. The Hatchery activates nine spider spawners, adds two golems
at tier II and switches to Augmented Hatchlings at tier III.
Wall volley spacing, repeat damage, target selection and spawner spacing remain estimates.

The Altar of Sacrifice takes one unique equipment item. Tier II and III keep its item class.
At tier III a matching vial upgrades the unique instead. The eleven pairs come from
`IncursionUniqueUpgradeComponents`. The equipment and vial share inventory row 32.
Unused inputs return to the backpack on leaving when space permits.

Explosives rooms place one Flashpowder Cache per tier.
The Temple needs `IncursionTempleRules` on entry for Place Explosives to appear while carrying a keg.
Party members can open caches and spend one keg per wall or Sealed Coffer. Leaving drops unused kegs in the Temple.
Only the owner can spend a charge at the corruption, gem or sacrifice altars.

Jun's Investigation uses the game's board and choice windows. The 3.29.3d client reads a 187-byte block after
`0x024a` and four bytes after `0x0248` (target, partner, action, division). The board places four six-byte divisions
before 14 nine-byte members, three two-byte prisoners at offset 150 and two-bit relationships at offset 161.
Each division packs its intelligence and leader before bytes +2..+5: Total u16 LE, Count u8, Highest u8;
boards persist their 14-slot order so reserve replacements substitute in place without shifting unrelated slots.
The choice buttons reply with `0x0249` (target, first option, release). The client requests the board with `0x024c`
and a safehouse with `0x024f` (BetrayalJobs row). The board also needs `0x0252` (five little-endian u32
access results, row zero the -1 sentinel, reader `0x1421bb9a0`). A full intelligence bar alone leaves the button
disabled. `0x0253` returns the one-byte result of the request. Zero means success in both messages.
Area entry sends `0x0252` automatically after restoring ownership, quest flags and board progress; opening the
board resends `0x0252`. Research drives `0x024e` (`0x14038f8b0`/`0x140390540`: required survivor count and 0..5
`LabEvidence` icon indices), and Transportation drives `0x0250`/`0x0251` (`0x140386860`/`0x140386bb0`: caravan
progress/speed floats, `-1` failure banner, `>1` clean hide). `0x024b` (40 bytes, `0x1421bad10`) stays suppressed
pending runtime field reconstruction.
The map owner's board supplies the roster and receives Atlas equipment upgrades even if a guest
triggers the fight while the owner is in town. Only the owner decides. A member already imprisoned
or replaced in another area leaves without another choice or reward.
The turn is saved with a receipt on the owner's character when every defender is down. Each choice removes
its member from the receipt (and queues any bargain items until they are placed on the ground); failing the
mission clears its receipt. If the area is gone, after a Gateway restart or its expiry, Jun's Investigation
option in a town or hideout delivers any leftover bargain drops and offers the remaining choices, one member
per visit. Only the same character in the same league and save database can redeem a receipt.
A retained area whose mission already ran does not place the mission again for any entrant. New maps are unaffected.
The last captive bargains. A trusted final pair can offer Betray. Other groups offer Execute,
even at rank three. Bargains omit scarabs below level 68 and only end rivalries by division.
Removing a member brings in a reserve, preserving the 14 slots. The first board imports
`Betrayal.ranks.v1`. Unassigned prisoners from that save lack a division and earn no retroactive intelligence.

The 3.29.3d choice text at `0x1424b7550` uses the partner's division for Befriend and Steal Intelligence.
Stealing uses the partner's rank without a leader bonus. Free Prisoners pays the remaining turns to
each division. Interrogation lasts three subsequent encounters. A fourth prisoner displaces the oldest.
Only a term that existed when an encounter was created can earn its turn. The revision distinguishes
a second interrogation of the same member from the first one.
The initial leaders come from `BetrayalTargets`. [Leaders](https://www.poewiki.net/wiki/Immortal_Syndicate)
join field fights as reinforcements. Vacancies go to a free member of highest rank, or a
free unassigned recruit if an empty division has full intelligence. When all members are assigned,
a non-leader can move from a division with several members. Succession, the 40% reinforcement
base, relationship weights and choice frequencies are server estimates.

The first Act 9 encounter in the Vastiri Desert or Foothills requests a fort (area stat 8609 = -1).
Fort walls, healing totems and turrets occupy room points. Each living wall closes both hull layers
for everyone present, including players joining after a restore. The totems grant 225% life regeneration per
minute after a one-second cast. The nearest available totem supports one member at a time.
A party death fails an active field Intervention while any attacker still fights. Safehouses are exempt.
Research pairs the evidence and scientist markers in each room.
A surviving scientist destroys its evidence after four damage stages. Only the Syndicate Conduit has
BetrayalScientistReflectionBeam. Its short_beam_01 clip connects at 600 ms. The bounce order, two-cell
half-width and use of the secondary duration (300 ms) between reflectors are estimates, as are the
eight-second evidence pulses and one surviving cache requirement. Carts follow walkable ground from
their three positions. A straight route that clears all three rounded tracks can substitute for a
longer path. Travel speed (7 cells per second on a path, 4 in formation) and escape distance are estimates.
On a live party join eight seconds into a Dunes convoy, the client needed the remaining travel after
the create frame. Replaying a retained MoveTo sent the guest back to the original cart position.
A failed field encounter leaves no choices. Keep it ticking until every removal and the party's tracker
updates finish. A lost convoy or laboratory gets Jun's failure line (2160 or 2163). An unavailable
primary member instead fails the job silently.

The Conduit's Arc has zero chains and contacts at 366 ms. Stormcell's pulse uses the cast contact
plus GeometryAttack 101's 750 ms delay. The Fabricator's grenade carries the separate explosion
(GeometryAttack 102). Its throw animation has no contact event, so release at 600 ms is inferred.

The first entrant receives JobAssassinationRules after population and before the first payload.
The number of portals changes with MonsterSpawnerGroupsPerLevel. TableMonsterSpawners supplies
level brackets, varieties and weights. Its scripts specify the initial 90% damage reduction over
1.5 seconds for assassins and 3 seconds for fort and cart guards. Interpreting unnamed fields as
the initial delay, interval, live cap and total count is an estimate. So is the assignment of
tiers to cart and fort markers. A module reload retains occupied slots and the next spawn time.

Members kneel instead of dying. Reward them once at that transition, sharing experience with nearby players.
Another player can resume an interrupted arrival. When a member kneels, the instance records
which drops still need to appear. Play resumes there before Jun arrives, without repeating earlier grants.
The map owner still makes the board decision.
Some granted skills are child effects without standalone animations. In 3.29.3d Hillock has LeapSlam
and no GroundSlam. Aisling's BlastRain spin has 21 mortar contacts and no SpellProjectile clip.
In 3.29.3d Hillock and Vagan's leaps carry `leap_slam_cannot_die_during_action` (stat 14437, set 2627/2626): the monster is held
at 1 life and does not kneel while the leap runs, from the swing until `BusyUntil` (or until an interrupt ends the action).
Tora's flip, snipe and butterfly animations carry 8, 1 and 33 contacts. Rin and Tora use
their paired geometry spells on impact. Their slowing arrows still use straight flight.
Janus releases 16 geysers with 666 ms to dodge each one. Following the target at each
release is inferred. Riker's Arc Bomb has no standalone SpellProjectile clip despite its
release art specifying SpellProjectileLightning. The separate trap trigger is unknown.
Riker's smoke bomb hides him at 1413 ms. Thane Jorgin's enrage and return clips switch his
effect at 661 and 522 ms. His stance3 gait is 653 instead of 435. Alternating on the two skills'
13-second cooldown, combo bindings and the direction of fixed-distance shots are inferred.

In 3.29.3d a higher-priority NPCTextAudio row can discard a pending 0x01c7 even with a delay.
Field fights start immediately. Space Jun, primary and reinforcement speech by the measured
English clip lengths on the area clock. This ordering is inferred. BetrayalDialogue gates rival
lines on relationship 0 and cooperative lines on 1 or 2.

League quest flags 537–587 record member ranks. QuestStates 1129 requires flag 588, awarded only for a
desert fort in Standard or any desert encounter in Ruthless (HardMode flag 989). Flags 589–591 record
Transportation, Research and Intervention. Closing Jun's tutorial board sends 0x0082 option 7 to
the still-open NPCTalk 1915. Continue to 1916 for flag 592. Her vault dialogue sets 595.
JunFirstFortChoseInterrogate (94) selects NPCTalk 1913 in place of 1912. Gossip also checks
seeing Janus (594), full intelligence (597), leader intelligence (596) and access to the leader
(593). For the Medallion version of Betrayal, a safehouse clear grants 596 and carrying a
Medallion into Jun's hub grants 593. Entering the Mastermind area grants both. Execution sets
DefeatedCatarina (536).

A full division opens six portals through Jun and the owner's idle hideout Map Device. After a map encounter
the owner can also open them near Jun. The map keeps its own portals and the party shares the raid's six
entries. The first successful transfer fixes the instance for later entries. Executing its leader
spends the intelligence once. Each division has its own claim, so opening a second division
keeps the first raid playable. A later leadership change leaves the opening roster intact for this raid
and spares the successor on completion. In a two-member raid the sole survivor leads temporarily.
The next field encounter draws a rank-one leader from the available unassigned members.
Reopening the same division supersedes its previous claim.
QuestStates 445 supersedes “Execute the Leader” for an abandoned raid. A completed raid keeps its
unopened rewards. Atlas invitations have no claim on Jun’s investigation.
Caravan keeps an existing seed-1 override. With both world updates applied in order, seed 1
uses 980030625 (tile hash 3106971796). Seed 3 (2924078193) is used if the transportation
update finds no earlier override. Exact generation still fails at (12,69) for 1 and (12,51)
for 1549872458. Check the seed delivered to the client when replaying the Gateway retry.
The generated arena is behind a local transition. Jun waits at the entrance. The caravan and lab
have fixed escorts and scientists. Shore triggers start assassin and champion waves. Siege markers
use the corresponding numbered spawners. The 55-cell activation range and one trigger per point are estimates.
The reward rooms and loot hallway exclude random packs. A member without a room gets a hall chest.
The safehouse craft window 0x23 takes object, inventory and BYOCrafting row. The client submits
0x0259 with the object id. An invalid input needs 0x025c (object, ClientStrings row + 1) to release
the Craft button. Reopening with an item still in the slot leaves it disabled.
In 3.29.3d the timed craft window (0x007b kind 0x24 at `0x14216aa0f`) takes object id,
CraftingSpreeType row plus one, input inventory and milliseconds. The trapped stash (kind 0x25)
takes object id and milliseconds. Both start with 0x0259. The reply 0x025a binds the object
to a temporary inventory (2×4 crafting supplies or 12×5 stash). ClientStrings 4462 and a live
Vagan swap support replacing the bench item during the timer. Each new item must pass the
station's admission rules. Riker's theft allows one pickup (4461). A reload keeps the inventory,
remaining stacks and deadline. Death, departure or expiry ends the offer without removing the
owner's bench item. Shift-repeat (0x72) carries the source inventory at offset 15, distinguishing
a delayed repeat from spending an orb in the player's bag.

A Syndicate member's veil can be the only positive spawn tag for a modifier. The item classes
for these drops and options are inferred from the corresponding JunMaster2 bench recipes.
Matching the name first separates Tora's one- and two-handed rolls. Gravicius's BannerEffect
instead matches BannerAuraEffect by ModType.

CraftingSpreeType has no currency lists or link to a target. Matches to BetrayalTraitorRewards,
durations and stack sizes are inferred. Research Haku's reference to hair and Hinekora1–3 suggest
an in-place Lock. A tattoo targets the passive tree. Guff's Reflecting Mist requires an empty cursor
for the second copy. Cameria's three series apply to basic, Abyss and Cluster Jewels. In Ruthless
ten Research gambles use the HardMode craft rows' item classes and rarity masks. Those stations start
with normal equipment or a magic jewel. Their Alteration, Augmentation and Regal supplies and equipment
Transmutations are local balance choices.
Cadiro's Research offers use the three NPCShopSets tiers. NPCTalk 3754/3764/3774 use
BuyItemsFromInstanceLocalVendor, distinct from the Atlas dealer's RandomContentPerandus (3784).
The raid preserves stock and price until
a successful purchase triggers his trade-complete dialogue. The stock size and rank multiplier on
GoldPriceFromItemLevel are server tuning. Scarabs use family weights and Ruthless eligibility.
[Earlier family chests](https://www.poewiki.net/wiki/Rin_Yuushu) yielded 2, 3 or 4 scarabs by rank.
[3.29](https://poedb.tw/us/Version_3.29.0) doubled the average. Both modes use estimated counts
of 4, 6 and 8. The client lists the families but gives no quantity distribution.
Chest quantities and the split between traps and guards are estimates. A trapped cache can summon
division guards, freeze, ignite, explode, curse or cast Ice Nova, Firestorm, Lightning Storm or Caustic Cloud.
The statue's four-second gaze starts pulsing at SpellBuff's 666 ms event.
Three consecutive pulses half a second apart are an estimate. Breaking the gaze resets only that player's count.
Unholy Relics emerge for two seconds and explode once at the spell contact. Killing a relic cancels its blast.
Ruthless uses the second reward column. Jorgin's Delve bases and Guff's tier cutoff are local rolls.
In a live Fortification raid (seed 403595024) Vagan's statue petrified the player for three seconds.
His stash froze the player and dropped three Enshrouded uniques. Leo's and Guff's stashes cast Ice Nova.

Opening a safehouse through Jun and entering a safehouse portal require an Act 9 Highgate visit
(QuestFlags 1501, [3.27 changes](https://poedb.tw/us/Version_3.27.0)). Refuse the entrant before
spending a portal. A failed transfer closes the whole run.
Jun uses the division’s highest completed encounter level. Only Ruthless averages contributing areas
([3.24 changes](https://poedb.tw/us/Version_3.24.0)). Counting an area once per division, rounding down
and capping at 84 are local choices. Older saves without a level history use WorldAreas level 73.
Atlas invitations keep their recipe level and leave the investigation intact.

Executing a leader can drop a Veiled Chaos Orb. At area level 78 the leader’s +2 item levels
also meet the Medallion’s drop level of 80. Division uniques become eligible at the same threshold.
The chances by rank are estimates in both modes. Rank three uses 15% for a Medallion, 50% for a
Veiled Chaos Orb and 5% for a division unique. The first two ranks scale linearly.
[3.29](https://poedb.tw/us/Version_3.29.0) removed leader Allflames.
Riker's rank three Transportation chest is the only source of
[Cloak of Tawm'r Isley](https://www.poewiki.net/wiki/Cloak_of_Tawm%27r_Isley), as an extra unique. Its 5% is an estimate.
MapDeviceRecipes row 65 opens the Mastermind's Lair with one Medallion.
QuestStates 449–454 follow the two arena bosses through Catarina's escape and execution. The
entrance and Sculpture Garden exclude random packs. The eight named Djinn in entrance.arm must
stay dormant until revival, including when a second player arrives. Catarina's two mortar clips
release 16 and 3 shots. Unearth has 12 releases of three projectiles. Each peer resolves its own
contacts, with one visible flight per projectile. Salvo angles are inferred.
Execution records Bloodline witnesses and rolls loot. BetrayalCatarinaFinal.ot delays drops by 13 seconds.
Jun's entrance position comes from entrance.arm. Her dialogue after execution uses NPCs 365, NPCTalk
1951 and 1952 and flag 2002. The Garden has no Jun marker, so she appears beside the defeated boss.
Chest and boss drops enter the instance before their animations finish so a disconnect cannot reroll them.
Each rune locks the next life interval. ExecuteGEAL id 16 grants Blackflame Ignite (1257, 1,000 fire damage
per minute) within 200 cells of the pillar. Targeting every eligible entrant is an estimate. Marked players
in the active rune's named graveyard gain Ritual of Undeath (1260) and charge it at one shared rate.
The server uses the graveyard1–4 rectangles from boss_arena.arm, including their edges. These nearly
coincide with the bbq_zone rectangles. The exact boundary is inferred. Partial charge survives a module reload.
The staff and its ground effect enter their end clips together. The daemon event in staff_summoned.ao
releases Spark at 2.568 seconds. Both objects retire at four seconds, or immediately on defeat.
The Garden groups ground and tomb spawners by nearest rune. TableMonsterSpawners 198–201 supply the waves.
GeometryAttack IDs 165 and 167 give the volatile radius (20) and pillar delay (850 ms).
The pillar uses MiscAnimated 2724 and treats the rectangle's 50 cells as full width over 110 cells of travel.
Wave grouping, thresholds, charge duration and attack cadence are estimates.

Ziggurat's Nightmare of Catarina has a separate .ot. Its initial engage=0 hides the staff while
no_normal_staff=0 shows it. Keep the staff hidden until the first attack to avoid relying on the
order of those callbacks. The standalone variant has neither callback.

The Allflame scarab multiplies the client table's pack substitution
counts; Ember-specific reward and behaviour scripts are separate from this count effect.

Pandemonium rolls per non-unique population pack and replaces the entire selected pack with one supported standalone
Atlas boss. Existing uniques remain in their packs; ordinary instance population retains the replacements and final
map-boss modifiers apply. The selection pool is the existing supported standalone pool, not every Atlas boss script.

## Miscellaneous scarab encounters

Adversaries adds the fragment's four packs per scarab using the instance's ordinary weighted pack pool, with a pair
of rare members of the same variety and the same rolled affixes/name in each pack. The native `MonsterTagMirrored`
modifier identifies these rares. Pack size scales the original pack before its rare is copied. Shared rolls are
retained for distant members before reveal and for living members across reentry; both rares use ordinary drops.
Additional-pack provenance excludes these scarab packs from Calcification and Allflame substitution. Failed pair
placement removes the incomplete pack and tries another centre. Existing terrain/clearance limits still bound counts.

Legacy Hunted Traitors has an explicit missing-provider diagnostic with its actual item and stats. Its native pack
uses team 15, so ordinary hostile copies do not reproduce it. The scarab stopped dropping in 3.28; old item rows remain.

## Resplendent Tempests

The Radiant Storms scarab periodically creates the native yellow TempestStorm object. Contacts apply the separate
`uber_uber_rarity_storm_player` and `uber_uber_rarity_storm_monster` templates from `BuffTemplates`, using
`BuffDefinitions` 445. The player receives rarity and toughness, with zero item quantity; the monster receives
league rarity/quantity and toughness. These are the current client values rather than the pre-3.26 player quantity
bonus. Player toughness feeds the existing final damage-taken pass; monster toughness and loot use their normal paths.
Sources refresh without stacking and clear on expiration, player death/departure and module unload.

Placement near active players, a four-second cadence, two-second warning, ten-cell contact radius and twenty-second
linear decay are replica calibration. Exported buff values establish the amplitudes; they do not establish the retail
placement or decay schedule. The opening log states this boundary. Tempests pause with the world clock and share one
controller across the party; late entrants see retained objects rather than creating another storm sequence.

## Wildwood Wisp empowerment

`AzmeriWoodsDustType`, the three `AzmeriDust*` monster mods and their visual templates define the colour-specific
stats. Scarab amounts feed a deterministic per-pack roll, also used for late monsters. Both positive and unsuccessful
evaluations persist with the monster's modifier state, so movement and reentry do not roll again. Existing empowered
or dust-immune monsters retain their own state. The native visual buff overrides identify the colours to each viewer.

Each scarab rolls each colour independently and can grant 2000 of all three colours to one monster.
Toughness is 0.04 per wisp and changes damage taken. [Community observations](https://www.poewiki.net/wiki/Scarab_of_Wisps#Mechanics)

The replica uses a 25% chance per colour. Other coefficients also use replica balance. Per 1000 wisps, Vivid adds 10%
attack/cast/movement speed and 25% league quantity; Wild adds 10% more area and 50% league rarity, plus one projectile
per 2000; Primal adds 50% more critical chance, 25 critical multiplier and a 5% extra currency chance per non-gold drop.
Common damage/experience stay at the exported zero values. The client's dynamic mod rows contain stat keys and zero
runtime values, so these non-toughness coefficients are not presented as exported retail values. Opening logs say so.
Primal rewards use the existing level-aware currency pool and its weights. Colour speed and native more area/critical
chance enter existing monster-kit inputs once; ordinary drop, co-op and retained-monster paths own the results.

## Forbidden Sanctum

The Foyer hands off to the floor airlock with `SanctumHubRules` mode 0 (`u16 LE` target airlock hash), and airlocks
receive the floor map as mode 14 (presence flag 1) rather than combat modes. Combat floor maps list only visited rooms
(state flag 1), current next choices and the boss. Room Aureus stays pending until one settlement on room clear;
selection windows carry price percent, heal amounts and records and refresh after each pick; 0-Resolve defeat ends with
mode 12 reason 0 without mode 10.

Relic modifiers are read by stat, not by the modifier's Id (`SanctumRelics.ApplyRelicMods`): the client calls
Inspiration "shield" and Aureus "gold" there. They are summed when the Sanctum starts and kept in the run
(`RelicBonuses`); moving Relics later changes nothing. "At the start of each Floor" counts the first floor, and an
avoided Affliction is not gained, so nothing that reacts to gaining one runs. Melee and projectile Resolve Avoidance
relics (`_+%`) scale Resolve Avoidance while recently-hit adds flat chance, capped at 75%. "Monsters" in a modifier
means every monster of the room, so a Guard or a boss gets that modifier and its own; minibosses count as bosses.
Damage taken is a stat on the monster from its spawn; the Resolve cost of a hit is changed when it lands.

A Unique Relic's lines are read from its catalog definition while the run lasts (`SanctumRelics.UniqueRelicStat`).
"The Herald of the Scourge deals / takes % more or less Damage" are final factors on her from her spawn. The First
Crest converts the run's Aureus, with what her own room gave, when she dies: 30,000 Experience for each of the first
10,000, before the level penalty (wiki). Its Relic and Tainted Currency variants are not in the catalog.

## Allflame: Blessings of the Deep

Allflame runs scatter the five Offerings to the Brine King and the Altar of the Deep (`DeepwaterAltars`).

- A Blessing goes to every player in the area; the same one a second time empowers it.
- A right-click on its icon ends it; a same-instance reload keeps it, a new login does not.
- While held, currency a holder's drop roll makes can turn rarer (10%, 20% empowered; none in Ruthless).
  The owner of the drop roll decides, not the recipient.
- Their `BuffDefinitions` rows have `CancelOnDeath` 0: death and a checkpoint resurrection keep them.
- The Altar of the Deep picks uniformly among the Blessings the clicker does not yet hold empowered, or among all
  five when they hold them all so.
- Guesses: the free click, placement, weights, the Altar of the Deep's uniform pick and its narrowing, one roll per
  dropped stack, and that leaving the area ends the Blessings.
- Not built: the wiki's "certain combinations" that also empower, and the mercenaries' Blessing rows.
