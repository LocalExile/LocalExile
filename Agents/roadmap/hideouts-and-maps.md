# Roadmap: Hideouts, crafting stations and maps

Part of the [Roadmap](../Roadmap.md); what already works in this area is in
[status/hideouts-and-maps.md](../status/hideouts-and-maps.md).
Items keep the Roadmap's priority groups, and are in rough priority order within each group.

## 1. Quality of life

Harvest, what is left: Refiner's Bargain's crops; the
client questions (the Extractor/Irrigator state sequence after a crop starts, where seeds sit and what clears a hatched seed's plant; the crop label's button sends C→S 0x0275 with the Irrigator's id, which has no handler), and Oshabi's soul tree and boss state sequence captured live (the order of the three colours after
Sacred, random here, and whether a Root Wall's TriggerableBlockage is sent blocked); opening
the Atlas RandomContent nodes (MapDeviceRecipes 74-89, whose RecipeItems hold the placeholder 3920) to reach the
Overgrown Grove; Oshabi's Sacred Suffering
ground and vine teleports; the recipes for influences, exchanges, divination cards, gem lenses, corrupted maps and
enchants.

Harvest attacks need live checks for party telegraphs, Brambleback's enrage duration and the Devourer's emergence radius.

### Switching hideout templates

- **Known:** Helena now stands to Niko's screen-right and opens HideoutSelectionWindow (0x7b kind 0x22).
  The owned list contains the default Lush Hideout.
  [21](../docs/protocol/21-hideouts.md).
- **Start:** map the selection request, persist the chosen template, and use it for /hideout, player keys and portals.

The ordinary crafting bench supports active recipes, plaque unlocks and payment from the inventory or personal stash.
The Catacombs and Ancient Pyramid plaques showed the named unlock banner on 3.29.3c ([bench protocol](../docs/protocol/21-hideouts.md)).
Disabled legacy recipes, map-device recipes and other specialised crafting stations are separate from the ordinary
bench.

## 2. The world

### Betrayal

Verify Jun's pre-fight marker on split terrain. Its offset can cross a wall while the convoy trigger stays reachable.
Check both players' loot labels when Game reloads between a shared chest opening and its drops appearing.
Check leader drop rates by rank and Ruthless area-level rounding against 3.29 observations.
Compare successor tie breaks, offer rates, dealer prices and stock, trap frequencies and timed
crafting budgets with retail observations. Check the per-rank supplies for Haku, Cameria and the
ten Ruthless Research gambles. Compare cart escape routes, Research loss thresholds, healing target selection,
guard wave frequency and the spread of member mortar shots against recordings.
Compare Catarina's life gates, grave groups, edge inclusion, rune charge time, pillar width and attack cadence with recordings.

### Maps and the Atlas (3.29)

- Live checks remaining for a party entering the Depths from a completed pit, a fresh Polaric Void with
  Twice Tempted and Paranormal Meeting, and Inspired Learning after a Mirage Archer kills a rare monster.
- Flask meteors passed a solo Ziggurat run with a mercenary. Party coverage for companion hits remains open.
- **Port:** both chains of a Twinned Unravelling Horror now finish independently.
  The 2 s transformation matches `monster_takehit`'s 2000 ms emerge clip (index 8); live realm timing
  remains unverified.
- **Boss placement** now follows the markers in Precinct, Whakawairua Tuahu, Olmec's Sanctum and The Coward's Trial.
  See [map encounters](../docs/game/maps.md#in-this-server-today). The Ancient Seal interaction remains to be checked.
  Olmec's four wing pairs and ordinary late arrival passed live with the route fix on production `48530ee95e`.
  The narrow arrival/guardian-kill publication race and wing resurrection checkpoints remain separate follow-ups.

- **Known:** the 3.29 rules and the 20 generic map bases (`MapKeyTier1` … `MapKeyTier16` and four special ones) are in
  [game/maps.md](../docs/game/maps.md).
  Generic `MapKeyTierN` items, `MapKeys.dat` tiers, Atlas saved progress (`0x01a3`/`0x01a4`), 4-slot Voidstones, Maven
  witnessing/Crucible, Eldritch influence/Altars/28-map trackers, Zana/Eagon Memory Tears, Astrolabes/Shaped Regions,
  Memory Vaults, 3.29 Atlas Anomalies, and all nine Atlas Books of Skill are implemented (offline verified); see Status.
- **Eater pack/altar follow-ups:** Tentacle Mass/Livewire, Thrall and Arthropod combos, Regurgitated Relics,
  general influenced item rolls, and live checks of pack counts, altar limits and HardMode pools.
- Check shared Eater progress across invitation milestones with multiple eligible accounts.
- **Atlas balance**. Compare pit odds, Natural Selection, guard sulphite, Doomed Spirits, Mortal fragments
  and improved Offering weights against recorded runs. Weapon and Hypnotic Eye Jewel troves belong to
  Kurgal's faction. His own boss room is in Delve, so the split between the two Depths bosses is an estimate.
  Check dagger Ruin stacks, guard family odds and unique side area probabilities against captures.
- **Known:** Standard catch-up was checked live with a carried Voidstone. Check the upper tier cut-off for unique
  maps against a low-tier retail completion.
- **Known:** the [Shaper Guardian arenas](../docs/game/maps.md#shaper-guardians) run their hazards and adds.
- **Atlas anomalies**. Compare discovery rates, Cadiro's stock and prices, Ventor's Lockpick odds, gift
  pools, Court of Chaos tier and quality weights, Lake reflections and safehouse invitations with recorded runs.
- **Open:** Restore God's Chosen and The Hallowed Husk in the Shaper's Nexus once the Sceptre phase change works.
- **Start:** verify the remaining Act 11 Atlas storylines in game, including Maven's Crucible and boss fight;
  the map stash tab's layout (18 A5); unique maps' own mechanics (Grandmaster build fidelity,
  Mao Kun pirate conversion and ghost damage rewards,
  The Apex Assembly's own arm skills, the Synthesis mods' ambush chests and veiled drops); official drop pools.
- **Open:** Nightmare Maven follower, rune placement and Shaper apparition timing and projectile acceleration.
- **Done when:** maps drop, are stored and run the 3.29 way, and the Atlas shows and saves progress live.

### Idols: what the side panel leaves out

- **Known:** the `idols` mod works with the map device's storage grid as the Idol inventory ([Idols](../docs/game/idols.md)).
  The client's own Idol inventories (three loadouts of up to 32 cells) have no panel in the 3.29.3 clients.
- **Start:** the slots unlocked by Atlas objectives (`MapRelicInventoryLayout`, league quest flags `AtlasIdolSlotsUnlocked1` to `6`);
  the Ruthless versions of two unique Idols;
  refusing Atlas passive allocations on the server while the tree is hidden; drop rates from recorded play.
- **Done when:** a later client build with an Idol panel shows the three loadouts, or the items above work in the side panel.

### Legion: live-client tuning and Enshrouding Crystals

- **Known:** the monolith, rewards, scarabs, Atlas passives and the Domain of Timeless Conflict are built
  ([Legion](../docs/game/legion.md)). Client checks cover scarab inputs, breakouts, drops and crystal redemption.
  Earlier logs show Lioneye's volleys and fire circle and Aukuna's thrusts. Party visuals still need verification.
  The Enshrouding Crystals drop from the Generals in maps (no Domain roll); the 3% General gem chance is ESTIMATED.
- **Start:** check crystal dismissal on controllers, calibrate power and rarity weights, then
  faction-vs-faction fighting and Domain rewards. Verify Legion sequences in parties and tune the estimated
  Imperial Banner bonuses against retail.
- **Done when:** the monoliths, scarabs, Domain and crystals match the real client.

### Hideouts: decorations, editing and the map device

- **Known:** the Lush Hideout works: travel, waypoint, stash, Nessa, the Edit button and the map device: slots,
  Activate and six portals into the map ([21](../docs/protocol/21-hideouts.md) §5).
  Its decoration (`data/hideouts.json`) lists every doodad with its type and model.
  Moving/rotating installed furniture and NPCs now saves per character/template through C→S 0x5b.
  In-place variations (`0x02bc`), mirroring (`0x01bf`), `0x5d` reclaim, and singleton station/NPC placement passed
  live in 3.29.3d; Harvest skin craft and `0x0213` base map device imports remain for targeted live checks.
  The map device, Nessa and stash were checked live, including restored positions after reconnect.
  Live checks remain for guests using moved station skins and for waypoint and bench resets during a visit.
  Kingsmarch boundaries, queued configuration changes and unchanged-state publication have regression coverage (#1754).
  A retail comparison of the Kingsmarch wharf edge and a live check of building collision for late joiners remain.
  Per-item disenchant costs and the Orichalcum pickup sound and crew timing still need live verification.
  Other installed objects use the same handler; their individual editor interactions need manual verification.
  The seed 1 floor check covers 103 generated hideouts. Verify portal access on the three capture-only layouts when available.
  Device edits rebuild native walkability through 0x161 and replace the server footprint at the saved position.
  Live-verify entry hydration order (`0x0018`/`0x01a0`/`0x0021`/`0x0231`), `HideoutRules` (row 17) replacement/reversion,
  Tree Map Device shuffled portal coordinates, Brequel `0x2eb4` late-join replay, and Delve shard flight settle timing.
  Small-device underfoot escape and walking across its former position are verified in the real client.
  NPCs and functional furniture now use inherited OT footprints and static-model hulls through one registry.
  Waypoints and loot remain passable. Check large MTX models and wall-adjacent layouts separately.
  Save/reentry persistence and collision escape for all supported NPC types have automated coverage.
  The dev `/statue` command creates a stone Monster Statue of any MonsterVarieties row at the player and
  saves it per character/template; C→S 0x0209 replaces a targeted hideout monster the same way. The
  statues play their idle and are recreated on entry. See [21](../docs/protocol/21-hideouts.md), Monster Statue.
- Buried Sentinels still need retail timing for tag beams, empowerment scaling and reward rolls.
- Check the reported permanent Trialmaster freeze with the original modifiers. Both stops ended in solo tests.
  Multiple active challengers still fight at the altar. Verify shared travel and settlement before moving parties.
- Client clips establish Trialmaster contacts. The rotation, spear pulse interval and round prize
  weights still rely on estimates. The boss pool has 203 observations across two older versions.
  Room Vial weights are known. Measuring their absolute chance needs runs with every room tier recorded.
- **Start:** live-verify custom decoration placement/reclaim/reset (`0x59`/`0x5a`/`0x5d`/`0x5e`), `/save_hideout`,
  music box visitor/guild/import playback (`0x255`/`0x0213`), Item Display Case (`0x67`/`0x68`) and Horticrafting `0xf9`, plus default non-station doodads;
  maps: retail calibration of Resplendent Tempest placement/decay and Wildwood Wisp selection/scaling;
  live checks of the Act 7 Trialmaster introduction and party re-entry at both campaign altars;
  retail calibration for Ultimatum density, hazard placement, remaining boss contacts and reward weights;
  measure frame times near the Trialmaster after a capture trial with a rendered client,
  check both architect icons on a late join and their removal on a kill or timeout,
  compare Alva’s dialogue, return portal placement and early party departures with retail,
  calibrate Alva’s one-entry fallback, cache and Vial odds, normal Sadist’s Den possession count,
  wall volleys, phantasm count and shield per sacrifice,
  Betrayal board calibration,
  and retail calibration of Essence enhancement scaling (#505);
  Bestiary follow-up: the recipes' two unlock groups (BestiaryRecipes `Achievements`), exact red-beast weights and
  party capture rules, Craiceann's path order, phase timing and minion selection. Check the burrow seal
  and the drain against a retail capture of the pool, and whether the cave's teleport3disabled ever opens.
  Check the boss's SpellAreaOfEffectFire animation and pair the croaker's leap with its landing damage.
  Torment spirits' and Grips' skills (#1129);
  Harbinger follow-up: The Beachhead unique map (`HarbingerPortal` boss encounter, Harbinger unique piece drops,
  puzzle-grid assembly and Harbinger Scroll upgrades);
  `An Audience With The King` opens the Crux; Simulacrum has arena selection and a wave controller.
  Simulacrum's native reward/fog presentation, specialised boss behaviour and full clear need verification (reward
  pacing now uses one reward per active type per full wave).
  Personal template selection and login to the selected home are implemented (see Status).
- **Done when:** the hideout looks like the real one, can be edited and saved, and maps can be run from its device.
