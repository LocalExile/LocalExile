# Roadmap: Monsters

Part of the [Roadmap](../Roadmap.md); what already works in this area is in
[status/monsters.md](../status/monsters.md).
Items keep the Roadmap's priority groups, and are in rough priority order within each group.

## 2. The world

### Monsters: beyond `/spawn_mob`

- Check Arc and Herald of Thunder against surviving Mystic Fetishes after the King's maze and on re-entry.
- Check armour on bandit champions and the Frostfire Mage during movement and attacks.
- Compare mercenary beacon, smoke mine and projectile explosion visuals during party play.
- Compare the Wild Hellion's burning ground radius with Harvest encounter footage.
- Check Daresso's Dream cage animations and distant wave targeting with players at opposite gates.
- The Bladefalls of Rheniot, IzaroDaemon and the Guardians of Solaris (effects 5314, 5312, 5315) still land as circles.
  They share the monster volley stats; time where their casts start the volleys on the client first.
- The Bladefall rows 5319, 5321 and 5322 carry `active_skill_area_of_effect_radius_+%_final` 50, unused by the volleys.
  The client's widths for 5319 and 5321 are without it; read 5322's on the client.
- Kraityn's archers are granted Alira's cascade (8429) too, with their own arrow (6576): their cascade does not run
  yet. Alira's arrow rain lays no chaos cloud.
- The falling arrows of Ralakesh's archers' rains were not seen on screen. A summoned archer casts its rain directly,
  and that hit does not wait for the arrows.
- Depraved Trinity's 8479 / 8480 cascades use their own arm count and shape: `trigger_cascade_number_of_arms` arms
  (not one more, as for Maligaro), stepping 5 cells whatever their A and B stats say.
- Maligaro's cascade spikes do not apply 1488's `firestorm_base_area_of_effect_+%` -40.
  His clone's Bladefall (1489) goes through the monsters' Firestorm path, which skips its -60 minion penalty.
  Check on the client that a player's freeze does not pause the cascade (only a server-injected one was tried).
- Reef still needs a visual check of Nassar on a second client joining mid-fight and after re-entry.
- Verify customized attacks after possession and shared buff visuals during co-op viewer changes in the client.
- Compare architect hazard contact widths, Expedition scatter and Legion projectile slowdown with encounter footage.
- Verify the six Chimeral landings against the clip's 41 contacts and time the Spiker channel in encounter footage.
- **Known:** spawning, levels, rarity, names, team, life, StateMachine / Transitionable types, walking, chasing and
  melee attacks all work ([10](../docs/protocol/10-chat-and-commands.md) §5, [11](../docs/protocol/11-skills.md) §6);
  areas are populated with their MonsterPacks and unique boss ([14](../docs/protocol/14-monster-packs.md));
  Twilight Strand has a provisional 45-monster calibration cap; complete official population and placement rules
  remain unresolved because the reference capture misses its opening.
  The level 7+ Ruthless Strand still needs a live check of normal Hillock and his starter drop.
  Verify the weighting of extra members in packs without flagged entries against an official spawn.
  emerge monsters rise near the player ([10](../docs/protocol/10-chat-and-commands.md) §5).
  Compare Abyss pit clearance on the Blood Aqueduct stairs with the client after a pit opens.
  Act 2's Oversoul uses its native burrow and rise during the campaign encounter. Calibrate its attack weights
  and cooldowns against an official encounter ([status](../status/monsters.md#partly-working)).
  Act 10 has three heart intervals and the allied finale; calibrate HP thresholds, AI weights and hazard geometry.
  Check Malachai’s two Act 4 cleanses, estimated heart thresholds and recovery against a reference fight.
  Check Black Core re-entry during a heart phase and immediately after the heart dies in Act 4 and maps.
  Compare Core's natural combat timing and recovery against a reference fight.
  Calibrate Act 5 Kitava's attack weights, shockwave reach, swipe hit intervals, darkness trails and X Blast radii
  against a campaign capture.
  Verify Casticus's raven release timing, lifetime and recipient of the summon skill's damage reduction against a
  campaign capture.
  Check Templar wave sizes, Divine Beam tracking speed and interaction with active Guardians, Divine Call spacing
  and Guardian uptime against a campaign capture.
  Check the boss bar for a second player joining during summons, a flood, Tukohama's shield or the rooftop handoff.
  Calibrate Tukohama's ray speed, the rooftop life thresholds, tome lifetimes and Brutus's slam reach,
  the Brine King's attack arcs and flood hazard spacing.
  Check Greust's beast timing and shared spear trajectories in a party.
  Check the Reef introduction with a mixed-class party and verify whether water orbs persist in the final quarter.
  Verify Maligaro's life bar in live co-op on late entry, after both Sanctum intermissions and after a reload.
  Arakaali has the Silk/stance transition and linked turret rails; corner travel and laser/HP calibration remain.
  Yugul still needs calibration of Fearful magnitudes, orb escalation and aura radii.
  Solaris/Lunaris have celestial fire/cold hazards; calibrate original handoff timing, target distribution and radii.
  Verify Shaper projectile acceleration, bubble coverage, portal timing and Uber ring cadence in live co-op.
  Check late joins during the Caer Blaidd revival and after Renkarr changes stance in Silo.
  Check siege flare placement and bone-spire spacing in co-op footage when the targeted player leaves.
  Check Tower and Iceberg after party handoff and Distant Memory shields after a game module reload on a live client.
  Check Vorici's slash positions for a second player, wheel state on re-entry and Malice's death spikes in both client networking modes.
  Verify normal and Uber Sirus storm radii and projection timing in co-op, then calibrate AI and reward weights.
  Act 11 pinnacle bosses (Maven, Infinite Hunger, Black Star, Eater of Worlds, Searing Exarch, and Incarnations of
  Neglect, Fear, and Dread) have dedicated multi-phase controllers and boss drop tables.
  Check Maven returns mid-memory and mid-beam, Hunter party kill credit and gate cleanup, and Colosseum swap timing.
  Check Eater's sphere selection across the 29 markers, laser growth and five-second attack spacing.
  Check normal Doom's 60-second repeat. Capture a fourth Uber Doom to verify the sphere count
  after 6, 7 and 9 and the interval after a failed round. Verify the Uber wall spacing and star angle.
  Time the first Uber stalker wave and check whether any new orbs appear after the first 18.
  Check observer re-entry after integration with #2780. Compare the 3.30 actor skill list with
  3.29.3d before changing the Doom laser slot to 0x4011.
  Check the surviving client's view during an unload at the last charge or a stalker spawn.
  Verify the death screen and boss life bar after simultaneous Drowning deaths on two clients.
  Compare Doom queued during Hunger and the Uber beam's turns after a blink behind the boss with retail.
  Verify the post-boss Envoy pose and dialogue for a party member. Check the three beam origins
  when a moving target crosses the front of the boss. Join with a second client during the opening reply
  to verify that Maven speaks once for the party, even if nobody attacks. Check small tentacles
  after a party member's first hit on the Eater's energy shield. Check the lit cores and both waves of
  links at the last charge. Check Maven's exit against her last syllable and the spacing of the
  opening lines and Consume! in other languages.
  Compare Eater's single beam width, aim lock, turn rate, tentacle spacing and return timing with retail.
  Check Writhing Mass clearance at melee range and which arms appear when only their tips cross the edge.
  Verify the entrance trigger distance and Doom pulse visuals. Check Hunger's landing timing at
  maximum beam range on both difficulties.
  Check late entrants see the current ring size and the positions of all active stalkers.
  Check the Infinite Hunger's pre-submerge visual and mire timing against retail. Verify party exits and late joins.
  Neglect's Sky Fall and dodges and Dread's tendrils and beam lanes have live coverage.
  Check the remaining encounters and tune Neglect's beam width and lock delay against a reference.
  Check Fear's Orb Fire values and late arrivals in the memory ([status](../status/monsters.md#partly-working)).
  Hits can make monsters flee ([11](../docs/protocol/11-skills.md) §6); a live check should settle the flee distance
  and whether the real server walks a fleeing monster with Monster.ot's `Flee` action instead of Move.
  Inherited Life corpse/sinking flags and the source eligibility predicate are implemented for ordinary creation
  ([status](../status/monsters.md#partly-working)); integrated native evidence is scoped in
  [04](../docs/protocol/04-player-entity.md#44-life-0x141e72890-55-bytes).
  Native TakeHit recovery stops locomotion and invalidates ordinary pending attacks for the same recovery interval.
  AI decisions now use 50 ms game-time steps with 100 ms bounded repaths and full-duration attack busy periods.
  Historical LocalExile controls verify chase response, turning, pacing and native pause; this port awaits a rerun.
  Automated cadence and lifecycle checks retain interruption and stage-completion guards.
  Ordinary Melee follows resolved native clip clocks, including slow spans and published action-speed changes.
- **Start:** the systems the 13 unsupported monster mods need ([14](../docs/protocol/14-monster-packs.md) §5), live
  calibration and passivity retest of Act 1–10 boss controllers,
- **Start:** the systems the 15 unsupported monster mods need ([14](../docs/protocol/14-monster-packs.md) §5),
  live calibration and passivity retest of
  Act 1–10 boss controllers,
  ground sampling on mixed tiles and pack draw order, the varieties with BlightTower components
  (each needs its deserializer, schema.md; NPC, InteractionAction and Timer are written), tile spawner bosses
  (Marceus), and wiring campaign Bestiary, Blight, Delirium and Vaal Side Area encounters once their league
  modules are implemented.
  Live check pending for a wounded monster hitting a player with and without Life leech immunity and on block.
  Compare Hector Titucius's warning circles with the damage areas in a rendered Bath House fight.
  Compare direct spell cast distances for unique monsters and stationary totems with official encounters.
  Mercenaries have in-place wild duels (`0x01be` team 70 -> 1), rolled `0x8080+` actor skills, allied follower
  BaseData/stats wire parity, build armour and voice cues. Verify `kitava_heart_damage_taken` damage scaling,
  voice timing, walk-off distance and cover-closing distance against a reference.
  Compare hostile mercenary channel release timing and strike visuals with reference encounters.
  Calibrate hostile mercenary landing radii, hit timing and secondary projectile visuals against client traces.
  Check mercenary attack timing on additional weapon stances when animation event data changes.
  Compare hostile Warchief leap animations and Lightning Warp trap timing with reference encounters.
  Measure the lifetime of Arctic Armour ice patches left by hired companions against a reference.
  Compare the Relic of Binding trigger radius and damage estimate with reference captures of enemy travel skills.
  Calibrate Tunnelslam travel speed against reference timings at known distances.
  Check hired follower collision in narrow passages with a late-joining party member in both movement modes.
  Compare hired follower attack timing and ground effects with rendered encounters at different attack speeds.
  Emerge monsters: the official emerge distance and whether a pack rises together are unknown (the server's `.ais`
  files); types whose Transitionable lists more states (SpiderBoss: 3) are still created risen.
  Corpse consumers still need authoritative final-death registration and identity. One-use consumption is the
  `SpawnedMonster.CorpseConsumed` flag. Revivals also share a reservation (`Game.MapRevives` / `MarkRaised`): restless
  dead, revive-once, Synthesised allies, Soul Conduit, Revive Undead and Fleshrend raises ask it before taking a body.
  The Strongbox revive does not ask (`StrongboxDaemonSpells.cs`). Eating, offerings, spectre raises, explosions and
  player skills check the flag, not the reservation. A queued revival that pays nothing (restless dead
  or a Valdo reviving pack) does not keep the body from the Synthesised ally and revive-once: they take it,
  whichever kill handler ran first.
  Preserve zero-Life, type, spectre and owned restrictions; dead snapshots also need Actor's conditional death bytes.
  Check every new component with `scripts/re/frida/check-components.js`.
  Extend contact timing to off-hand/special actions only after resolving their actual AO, animation category and
  selection rules; test fast/natural/slow/capped periods and mid-swing action-speed changes in both network modes.
  Ambiguous addon resources and unsupported animation scripts need explicit extraction before opting in
  ([11](../docs/protocol/11-skills.md) §6).
- **Done when:** monsters in areas match the official game's (mods, rarity bonuses, emerge, boss bar).

## 4. Server design

- **The client's monster controller:** monsters walk the client's own path (`PlayerWalk`, `ClientPathfinder`).
  The decision loop now uses 50 ms game time and repaths no faster than 100 ms after a three-cell target change.
  Native response, turning, attack pacing and pause controls pass; official monster controller rules remain separate.
  The estimate walks at the client's rolled speed (the status's monster walk speed entry).
  Still missing are the client's monster controller (its own re-paths, frozen far monsters) and the 5–50 ms until the
  client applies an order ([07](../docs/protocol/07-latency-visibility-movement.md) §5, "Open").
