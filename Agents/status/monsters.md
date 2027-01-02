# Status: Monsters

Part of [Status](../Status.md); what to build next in this area is in
[roadmap/monsters.md](../roadmap/monsters.md).

## Works (verified with the real client)

- Hostile mercenaries resolve staged attacks, steel volleys, timed summons, ground effects and defensive triggers.
- Incursion totems heal architects, Expedition attacks land in stages and Legion archers fire spreading volleys.
- Bestiary and Breach attacks, Pit crystals, Frostwing volleys and Tacati's pipes hit players.
- Hostile mercenary ground effects, ally protection, offerings and returning blades.
- Renkarr in Silo switches stance at half life and uses his enraged melee attack.
- Winterfang and Storm Eye revive together when the party engages Solus in Caer Blaidd.
- Distant Memory guardians pause attacks until their reinforcement wave dies.
- Liantra fires separate volleys from the ground and in the air in Tower.
- Liantra empowers Bazur in Tower, enabling his stronger melee attack, hook and levitating slam.
- The Master of the Blade channels and releases Blade Flurry in Strand.
- Shavronne summons a spectral Brutus slam in Cells.
- Garukhan's and Shavronne's roaming tornadoes move at the speed the client tables give their skill
- Jeinei uses Blink Arrow, Mirror Arrow and a clone trap in Iceberg.
- Ordinary melee with resolved clip metadata follows native timing ([11](../docs/protocol/11-skills.md) §6).
- Encounter phases and landings: Vinktar staff, Silo sawblade and Matriarch mortar.
- Lioneye marks siege strikes with flares, Napuatzi's pulse contracts, and Erebix fires four orb patterns and applies
  his darkness arena debuff (light-ring shrink and post-death silence; `ErebixDarkness.cs`).
- Breaker Toruul's spectral hammers return to their caster ([11](../docs/protocol/11-skills.md)).
- Every monster's Orb of Storms stands, charges from its caster's lightning skills and strikes whoever is in range
  ([11](../docs/protocol/11-skills.md)); a cloud whose skill lacks `storm_cloud_destroy_when_caster_dies` (e.g.
  Bearded Skycaller's) keeps striking after its caster dies, until its time ends.
- A monster's landed Static Strike discharges around it when its time is over (`MonsterStaticStrike.cs`).
- Every monster's Ice Spear changes to its second form on the way, which pierces and has its own damage
  (`IceSpear.cs`).
- Infernal and Rime Sentinels place three novas around their target with each swing, at the contacts of the clip
  (`MonsterCascades.cs`).
- The Gardens map boss, the Chrome Iguana and the Undying Ravager drop Bladefall in timed volleys
  (`MercenaryBladefall.cs`).
- The Sanguine Siren sends a line of blood bursts towards her target (`MonsterCascades.cs`, as the Sewer Goliath).
- A leap slam leaves its burning ground or caustic cloud where it lands, also after a miss (`LeaveLeapSlamGround`).
- Simi, the Nature Touched, summons the Aspects of Simi (`MonsterMinions.cs`).
- The Goddess of Purity, Asphyxia and the Torrent of Fear summon Pure Water elementals, the Mother of the Hive and the
  Mutated Winterclaw sand spitters, as many as their skills say (`MonsterMinions.cs`).
- A hit that a monster lays over an area is area damage for the player's defences, whether or not its skill names a
  radius (`CommitMonsterHitLocked`).
- Monsters belong to the area instance: re-entering it finds the living ones where they were, with their damage, and
  the dead stay dead; a new instance gets fresh packs.
  Code: `InstanceStore.cs`, `PopulateArea`, Gateway.
  Docs: [14](../docs/protocol/14-monster-packs.md) §2.
- Monsters: `/spawn_mob <row, Id or name>[@level] [friendly] [rarity] [name]`, `/mobs`, `/despawn`, `/mob_walk`,
  `/ai`: any of 10 345 of the 10 691 MonsterVarieties at a level and rarity, with full life for its level, hostile
  (red) or friendly, that chases the player when near (its attack aimed at the player, 0x1ab, client pathing).
  Code: `MonsterObject`, `MonsterCatalog.cs`, Gateway.
  Docs: [10](../docs/protocol/10-chat-and-commands.md) §5.
- A client mod's appended MonsterVarieties row (a re-skin) can be spawned: a server mod reads its row and HASH16 from
  `ContentRowMap` and registers a copy of the stock variety whose `TimingFrom` borrows the stock timing (hits, emerge,
  contacts, melee clocks, stances; not boss or quest roles). Verified live 2026-12-10 with LECE's checker-corpse
  example. Code: `ContentRowMap.cs`, `MonsterCatalog.TimingId`, Gateway.
  Docs: [modding](../docs/dev/modding.md).
- Monster packs in areas: on entry the area fills with its MonsterPacks at the area level (The Coast: crab and Drowned
  packs, some magic, at least 2 with a rare; cannibal packs at the bonfires) and the unique boss at the camp's
  `mapboss` point with its boss pack (Fire Fury beside the campfire, verified live 2026-10-18);
  Fire Fury closes in for Flame Surge (13 cells) and her Firestorm draws its 30 falls, one storm at a time.
  Seeded pack plans repeat across server restarts.
  room points are found by fitting rooms to the doodads `-Walkmaps` captures.
  The Tidal Island's boat rooms are too sparse to fit and use their captured placement: Hailrake stands on the wreck.
  Rooms with a boss point take their actual placement (captured or generated); an unplaced sibling room adds none.
  `mapboss<n>[WG]` is the n-th of the area's bosses, sub-graph rooms included (Brutus, Merveil).
  `mapboss`, `force:mapboss` (Kitava) and `mapbosspack` take every boss left, once (The Den's two, both seals).
  Named packs bring their boss (Pikerivet, The Burning Man); The Quay's Tolman stands at his spawner.
  The Ashen Fields' boss is the bandit lord the character spared in Act 2, or Greust (`MapBossOverride`).
  A boss whose point is off the walk map stands on the nearest walkable cell; the boss pack stands once per area.
  A generated layout's rooms place a pack at each of their `magic`, `rare` and `normal` points (The Chamber of
  Innocence: twelve magic packs, live 2026-11-12 with a headless client: created, magic, and they attack), and those
  packs count against the area's scattered budget, so a layout that names most of its packs does not also get a full
  scattered set on top of them (#668). The scattered packs stand only on cells the arrival can walk to, so the pockets
  a generated map's walk map walls off from the entrance get none: a pack standing in one was a monster the area
  counted and nobody could reach or kill.
  A section-zero room point that names one of the area's packs by its Id stands that pack on top of the scattered set
  (it does not count against the budget; #1169): Kaom's Stronghold's 32 `kaomwarriorpack` points, four Kaom warriors
  each, in the boss room, whares, carvings and lavafall room.
  A map area adds a draw from the shared `chaos-*` pool to its Maps.dat signature packs, cut to the packs whose `Tags`
  suit the area's `AreaTypeTags`: before that Forbidden Woods had only `chaos-vendigo1` and every monster of the map was
  a Vendigo. The draw is the instance's one set of packs (`AreaPopulation.ForInstance`, asked for through
  `Game.InstancePacks`): the scattered monsters, a strongbox's guards and summons, an Essence's monster, a Harbinger's
  wave and the Torment dig pick from it where they run. The Harbinger and Torment on/off checks
  read the instance's own packs, and the Essence opening checks the signature packs and the pool alike, so on an
  ordinary map whose list is empty they start from the pool draw.
  Unique map areas (WorldAreas `IsUniqueMapArea`) get no pool. Which key the areas whose `AreaTypeTags` is not their
  terrain use (Summit, Estuary, Pier) is open; the per-instance draw size is our own number.
  Code: `MonsterPacks.cs`, Gateway (`PopulateArea`, `Game.InstancePacks`), `scripts/walkmaps`,
  `scripts/re/atlas room-points`.
  Docs: [14](../docs/protocol/14-monster-packs.md).
- The map overlay's "X monsters remain" line: S→C 0x1a0 carries living hostile monsters, including dormant enemies,
  excluding friendly summons and corpses. Shared-instance updates follow entry, kills, spawns and removals; emerging
  leaves the total unchanged. The native client accepted the capped 255 count and zero after a Beach clear; the
  1 / 0..50 / 51..255 text thresholds were verified with native `/raw` messages.
  Code: `Modules/Core/Game/Monster/MonsterRemaining.cs`, `InstanceProtocol.MonstersRemaining`.
  Docs: [14](../docs/protocol/14-monster-packs.md) §2.
- Unique map bosses get the map tables' life and damage increases: `MonsterMapBossDifficulty` plus
  `MonsterMapDifficulty`, added as percentages (level 83: ×20.73 life, ×1.15 damage). The King in the Mists' humanoid
  form therefore has 45,614,731 life at level 83, matching poedb's display.
  Code: `MonsterCatalog.MapBossScaling`, `SpawnMonster`.
  Docs: [king-in-the-mists](../docs/game/king-in-the-mists.md).
- Emerge monsters (Gravel Eaters, Dripping Dead, the Twilight Strand's Drowned …) are created buried, cannot be hit
  while buried, and rise when any living party member comes within 60 cells (capped by a shorter aggro range): the
  client plays their emerge clip (Emerge action 0x0101, then Transitionable 2), and they fight, die and give
  experience like other monsters.
  The ones the client shows targetable while they wait (Tide Striders, Blood Elementals …) can be hit and rise when
  hit; unique bosses keep their own entrance state.
  Falling bears (Plummeting Ursa, Tunnelfiend, Woods Ursa, Farric Ursa …) wait in their tree in the same way, and
  fall when a player comes within range or hits them; they land on the player only when their falling skill's
  stats carry `drop_bear_fall_on_target` (3764/3765), else where they waited (spec: Spectral Ursa, Boss minion,
  Delve).
  Their packs are placed again (The Coast's `Act1-SandspitterEmerge`, the Mud Flats' `Act1-ZombieMiredEmerge`);
  an instance keeps buried ones buried and risen ones risen.
  Verified live 2026-10-25 (`/spawn_mob` Gravel Eater, packs on The Coast, the Mud Flats, the Twilight Strand, and
  lurking Tide Striders on Tidal Island).
  Code: `MonsterEmerge.cs`, `Modules/Core/Game/Monster/Emerge.cs`, Gateway.
  Docs: [10](../docs/protocol/10-chat-and-commands.md) §5.
- Monster hit reaction: a hit that leaves a monster alive and passes the wiki's stun roll
  requests native Actor TakeHit recovery (S→C 0x1d1, animation type 5).
  Stun immunity, a unique's or a row's repeat-stun immunity (which also covers the recovery), an absent TakeHit
  profile or a running recovery that would end no earlier prevents it.
  A killing blow gets no flinch.
  [Chance and duration](../docs/game/juggernaut.md#stun) follow the wiki and `Character.ot`, not a clip's length.
  The actor's native ACT selects and fits the presented clip; the server does not force a rig index.
  Recovery stops server and client movement, holds AI and invalidates old ordinary swing echoes and contacts.
  Historical LocalExile moving-Drowned samples held one cell through recovery, then resumed a fresh AI walk.
  The port has not been checked in the native client yet.
  Rig-only 0x1b2 did not stop locomotion; it is no longer used as the enemy's recovery packet.
  The weapon impact sound and the target's blood come from S→C 0x1af "action hit", sent on melee and attack-gem hits
  and on monster hits on the player (2026-10-25; not yet checked live after the timing cap).
  GGG's server sends it too, but with the monster action's own sequence and skill index 2, where we send 0xffff and 0
  (Sand Spitters, live capture 2026-10-30; [11-skills §17](../docs/protocol/11-skills.md#17-live-reference-ranged-attacks-on-gggs-servers)).
  A level 1 Sand Spitter hits for 5–7 here and a constant 4 on live (5 on a crit); the cause is not known.
  Code: `HitReaction.cs`, `MonsterCatalog.TakeHit`, Gateway (`SendMonsterFlinch`), `scripts/re/monster_takehit.py` →
  `data/monster-takehit.json`.
  Docs: [11](../docs/protocol/11-skills.md).
- Magic and rare monsters roll their mods from Mods.dat (monster domain, spawn weights by the monster's tags, level,
  one per family): magic one affix shared by the monsters of one name in an instance, rare two to four (poewiki
  "Rarity"), with a rare name from the Words.dat monster lists.
  Magic monsters glow blue and rare ones gold: the server puts the hidden champion buff on them
  (`MonsterRarityBuffs`, BuffDefinitions 66 / 67; [14](../docs/protocol/14-monster-packs.md) §2), ended at death;
  final death clears all `CancelOnDeath` buffs (Wildwood wisps, shrines, sentinel tags, astral empowerment).
  The client shows them on hover (verified live 2026-10-25: "Gorewalker" / "Extra Life", "Quick Hungry Corpse" /
  "Hasted").
  Their life, hit, attack time, walk (sent as movement_velocity_+%, the client walks at the same speed), resistances,
  physical reduction, block, evasion, critical strikes and regeneration act on the server (each checked live); the
  instance keeps them.
  Only the 98 supported mods roll; the other 13 are listed in [14](../docs/protocol/14-monster-packs.md)
  §5. Monster species mods, base armour from GameConstants `MonsterDamageReductionImprovement` (level 84: 41,326, not
  the DefaultMonsterStats Armour column), ES/evasion/accuracy/crit/ailment thresholds, pack aggro and leash also apply.
  Code: `MonsterMods.cs`, `Modules/Core/Game/Monster/Mods/MonsterMods.cs`, `MagicProperties.cs`.
  Docs: [14](../docs/protocol/14-monster-packs.md) §5.
- Monster decisions use 50 ms of elapsed game time, with no catch-up burst after pauses or slow steps.
  A melee chase repeats every 200 ms ([07](../docs/protocol/07-latency-visibility-movement.md) §5), in legs of 12 cells
  along its walk-up while the player is farther than a leg past its reach (the attack aimed at the player from within
  that), and a Move to a surround slot is cut to its first 12 cells the same way: each order's search then fits the
  client's one path budget a frame. A monster out of the wake zone (171 cells) stands on the server as it does on the
  client, with no order until it is back ([07](../docs/protocol/07-latency-visibility-movement.md) §5). One placed far
  from the entry is in the instance but on no client until a player comes near
  ([14](../docs/protocol/14-monster-packs.md) §2). A Move chase has a
  separate 100 ms budget and requires at least three cells of Manhattan target change, except that a walk still under
  way is ordered again every 200 ms to the same cell (a lockstep client's monster that a body stopped gets going again);
  on a lockstep client a walking monster's re-order waits for a frame start right after its estimate's step, at most
  two steps past the cadence ([07](../docs/protocol/07-latency-visibility-movement.md) §6).
  A ranged chaser stands off one cell inside its reach (MonsterVarieties `MaximumAttackDistance`: the Sand Spitter's
  30), moving inward only when that ring is full, instead of taking a melee contact cell (`MonsterSurround.Asker.Ranged`;
  live 2026-10-29: Spitters came in close).
  Stand, then act: an in-place action or a summon (a shot, a cast) is ordered only once the actor's walk has ended,
  for every hostile monster, minion and Rampage weapon chase; in reach it gets no new walk (`StandsToAct`). Before, a
  Brittle Poacher shot while it walked and teleported back at each order. Checked live 2026-11-16.
  A straight projectile shooter or non-lobbed ranged spellcaster inside range approaches instead when the sight grid
  blocks its shot.
  Ordinary monster spells use level-scaled `GrantedEffectStatSets` elemental/chaos base damage, native cast-speed
  modifiers and cooldowns, and on-screen reach capped by `spell_maximum_action_distance_+%`.
  A hostile ranged monster whose attack uses no skill shape and reaches at least 6 cells past its
  `MinimumAttackDistance` may step back from a player inside that distance (from the code, not checked live).
  A monster notices at its MinAgroRange and gives up past its MaxAgroRange (twice the aggro range for a row
  without a MinAgroRange); a give-up ends the client's chase action with S→C 0x1ac before its Move (GGG's server
  does the same: 925 of 1166 live give-ups carried one, 3.29 capture; a predictive client needs it, a lockstep one
  ignores it — [07](../docs/protocol/07-latency-visibility-movement.md) §11).
  Attack busy time covers the full attack duration; pending swing and stage generations prevent duplicate work.
  Three native AI-enable controls issued one chase each after 43, 38 and 50 ms.
  Four deliberate turns produced four chase orders at 249 ms intervals without duplicate orders between turns.
  Drowned attack starts remained 2432 and 2428 ms apart for a 2.4 s attack.
  Actual Escape-menu pause held 30 samples at one cell without actions; resume continued the existing path.
  Automated cadence, pause, interruption and stage-completion checks pass; quoted native controls are historical
  LocalExile evidence, not a fresh run of this standalone port.
  Code: `MonsterAiCadence.cs`, `Modules/Core/Game/Monster/Monsters.cs`.
  Evidence: `artifacts/wand-ai-validation/ai-native-response-*.json`, `ai-native-turns.json`,
  `ai-native-attack-pacing.json` and `ai-native-menu-{paused,resumed}.json`.
  Docs: [11](../docs/protocol/11-skills.md) §6.
- Monster AI: area-owned scheduler, one executor action per body and idle LOD
  ([refactor](../docs/refactor/monster-ai.md)).
  The planner, phase order and S23 co-op handoff match base; Budgeted keeps the area-wide chase clock.
  The runtime suite pins the planner handoff (kept on `refactor/actor-runtime-tests`).
  In-process traces cover the area host path.
  Chance-on-hit knockback, an isolated Rampage cancel and the 135-cell leash held live.
  Two-client map co-op shares one instance and gets one fight start plus one viewer-scoped bar per connection.
- Scripted encounters (Gruthkul, Atlas, Act 6-10) are per-instance `IEncounter` objects on one area host:
  one step per area frame, every viewer bound, no per-player `AreaTick`, no per-fight `Gate`, no static store.
  King keeps its stored `FightHost`; Sirus keeps its home fight and `SirusFight` for the Atlas variants.
  Authored casts, phases and bars are unchanged.
  Code: `Modules/Core/Game/Monster/AreaEncounterHost.cs`, `EncounterContract.cs`.
  Docs: [actor-runtime](../docs/refactor/actor-runtime.md), [performance](../docs/dev/performance.md).
  Gruthkul's Upheaval fissures deal the physical damage of their skill's table row
  (`DespairBearUpheavalPhysicalDamageToDealPerMinute`, GE 6763, /60 per second);
  the Earthquake and BearCrack fissures keep the guessed chaos + physical mix (`(min+max)*0.42`).
- The shared Act 6–10 boss helpers use monster orders in Lockstep and a living viewer if the area runner dies.
  The encounter host logs individual controller failures and continues with the remaining encounters.
- Monsters fight back: their first granted effect as a non-pathing skill with MonsterVarieties attack time, reach and
  level damage. Leap goats use their melee swing when their first attack is the leap damage payload.
  Monsters swing when in reach and the player's life goes down after evasion, armour and block;
  level damage (a campaign boss's kit replaces that one attack with its whole list, below); they swing (animated) when
  in reach and the player's life goes down after evasion, armour and block;
  only monsters with a critical strike chance from their data or mods crit (none from their data yet; of Deadliness);
  walking away dodges; death plays and blocks moving; the death screen (S→C 0x55) shows "Resurrect in Town" /
  "Resurrect at Checkpoint" (hardcore: "Exit"), and both buttons work (C→S 0x54; in town: the last town); `/heal`.
  Code: `MonsterAttack`, `Resurrect`, Gateway.
  Docs: [11](../docs/protocol/11-skills.md) §6–7.
- The Shaper (`MapWorldsShapersRealm`, TheShaperBoss; `TheShaperBossUberElder` in the Uber Elder arena), the Elder
  (`MapWorldsElderArena`, TheElder, TheElderUber) and the Gauntlet and standalone Sirus variants use scripted kits.
  The shared Atlas controller uses 0x4000-0x400B for Shaper, 0x4010-0x4015 for Elder and 0x4200-0x4223 for Sirus.
  The Shaper uses melee (481), Celestial Beam (6093, a three-second degen whose fire/cold/lightning come from its
  per-minute stats), accelerating projectiles (6106), flicker slam (6091) and bullet hell (6111, Uber 6112-6114).
  The realm has gauntlets at 50% and 25%, Volatile Anomalies, vortex pools, a monster portal and Zana's bubble.
  The Elder uses melee (406), siphon (9058, a physical degen that heals him a quarter of what it takes), slamming
  tentacles (9062, five portals around the player), expanding nova (9066), doom projectile (9351) and three-shot
  spellcast (9330) behind `eldershield` at 75/50/25%.
  The Atlas variants of Sirus blink, cast beams, form a maze and leave burning ground.
  Damage comes from each effect’s stat set at the area level. A timed hit lands on every player
  standing in it, not only on the connection that owns the fight, and an intermission returns the boss to the arena's
  own `ArenaMiddle` marker. The Atlas variants of Sirus use a fraction of
  the variety's damage (0.8-2.4, read as a multiplier, not as the flat hit the rounded row would suggest); every `.ao`
  path is checked against the client's metadata.
  Missing mechanics include the Elder's super siphon (9061), the Uber Elder pairing's shared phases, the Atlas
  variants' death storms and the Shaper's `TheShaper.ot` phase states (its thirteen `Transitionable` states and the
  half-health NoHood stance); the client's contract for them, with the per-state timings, is in
  [shaper](../docs/game/shaper.md).
  `Modules/Core/Game/Monster/AtlasBosses.cs`, `AtlasBossFight.cs`, `ShaperFight.cs`, `ElderFight.cs`, `SirusFight.cs`.
  The client's side of Sirus (his action classes and the rows that pick his art) is in
  [game/sirus-client](../docs/game/sirus-client.md).
- Dominus (Upper Sceptre of God): full client-native controller (`DominusEncounter`) drives balcony staging
  (`Pope.ot` states 1–6, `jump_down`, `DominusDeathTeleport` into `Dominusdemon`), rooftop environments (114–118),
  `TowerSpawnerLoop`/`TowerSpawnerPortals`, visible `BeamEffectObject` Chilling Bond beams (`MiscBeams[17]`),
  `DominusLightningSlam`, `DominusLightningSouls`, `DominusDash` shocked ground, `DominusMark` + suicide adds,
  and P2 `DominusBloodRain` + `DominusBloodRainShield` (safe radius 34, Corrupted Blood cleanse/protections),
  `DominusDemonCleave`, 5-ball `DominusDemonProjectile`, `DominusDemonCharge`, and `DominusGrab`
  (live Predictive + Lockstep). Rooftop guardians also run native Ice Cyclone chilled ground, Wilhelm burning
  Leap Slam + 5-ball Dragon Fireball, Kali tentacle barrage combos, and Orcus Smoke Mine.
  Code: `DominusEncounter`, `MonsterSkills`, `MonsterCombos`, `MonsterCandidateCues`.
  Docs: [11](../docs/protocol/11-skills.md) §6.

- Yorishi raises blocking ice walls on hit, Neglect's beams track then lock, and Palace totem links slow on contact.

## Partly working

- Ralakesh's Oak and Alira archers rain arrows by trigger cascade; falling arrows unseen (`MonsterCascades.cs`).
- Inti of the Blood Moon's blood shots leave Vassals, and the corpses he eats leech him life (`BossSummons.cs`; the
  leech in `MonsterSkills.cs`).
- Monster mods leave Burning/Caustic Ground on death; not on no-reward types, nor Burning on a consumed corpse.
  Docs: [14](../docs/protocol/14-monster-packs.md).
- Species Vulnerability and Enfeeble on hit apply at the mod level; their Flammability on hit does nothing yet.
- Rare monsters can roll of Fleeing (flight behind Frost Walls), but not on essence, Legion, mine or Abyss ones
  ([14](../docs/protocol/14-monster-packs.md)).
- The Sanguine Siren's screech applies Temporal Chains on hit (its debuff icon seen on 3.29.3d).
- The map's Consuming Phantasm chases, bursts and leaves shocking lightning ground (in-game: only the ground seen).
- Monsters with `monster_ground_tar_on_death_base_area_of_effect_radius` (and its slow and duration stats) leave
  Tarred Ground on death, even when the killing blow destroys the corpse; no-reward types do not.
- Shield Charges of monsters, spectres and mercenaries lower the stun threshold by distance; a monster's can also
  deny the stun (headless checks only: the distance rule, spectre and mercenary charge hits, Lucius's queued charge,
  and an attack's reduction on hits by and on minions, its denial on hits by minions).
- Monster skills repeat, leave ground, spring traps at timeout, cast on hits and cyclone contact, and apply Enrage buffs
  (headless checks only).
  Docs: [11](../docs/protocol/11-skills.md) §6, [14](../docs/protocol/14-monster-packs.md).
- The alt gem Gemling Corpsemage's zombies land and hit but show no fall on the client. No fire golem yet.
- Brute hook hits always inflict a short, heavier bleeding (an icon after the hook seen on 3.29.3d, tooltip not read).
- Colossal Leap brings up to 30 Unstable Aberrations (our safety limit; the client names none), with no Caustic
  Ground. They are put on the usual ring of 20 cells around the landing (our choice).
- Spectral Sawblade bounces off terrain at random.
  Docs: [terrain bounces](../docs/re/projectiles/continuation-and-memory.md) §9.
- Plated Spider, Vaal lightning champion and lightning Architect spark novas fire and take monster modifiers.
- The pirate bosses' alchemist orb leaves burning ground.
- Igna, Fragment and Archaic Construct spiral novas fire as spirals and reach the whole party.
  Docs: [projectile counts](../docs/re/projectiles/count-stat-inputs.md) §2.
- The Abyss Vendigo's combo hits at its three contacts.
- Ahuatotli releases its blood meteors, with our own spread and landing size.
- Harbinger Storm Call and Upheaval repeat through their trigger cascades ([11](../docs/protocol/11-skills.md) §6).
- A `spell_only_castable_on_death` spell casts at death even on a monster giving no rewards (headless check only).
- Ordinary monsters' corpse skills cast consume-triggered summons ([11](../docs/protocol/11-skills.md) §6).
- Revenants revive undead corpses, and a revived monster's body bursts shortly after it dies.
  Docs: [11](../docs/protocol/11-skills.md) §6.
  A pending burst is lost on a module reload or saved-area restore.
- Hybrid Widows cast Covered in Spiders (3.29.3d: icon, tooltip, recast and movement speed seen; less damage and less
  attack and cast speed headless only; arena targeting not checked): [14](../docs/protocol/14-monster-packs.md) §5.
- Greust's archers rain 10 pairs of arrows through their cascade (10 spikes and one additional arrow in the client
  tables, and each spike also gets the monster's own additional projectiles); Alira's cascade needs no sight (not
  checked with the client).
- The Primal Viper's (Harvest devourer snake) spit trails chilled ground along its flight and leaves it where it
  ends, at an assumed 10% chill. On 3.29.3d the ground where a shot ended chilled the player; the trail along a
  shot's flight was not checked in the client.
- The Burning Man heals itself, else a hurt ally within 45 cells (our range, not the client's; headless checks only).
- Necromancers revive fallen monsters that they can raise (3.29.3d: four revived seen).
  Docs: [11](../docs/protocol/11-skills.md) §6.
- Monster Melee Splash hits the players and minions around the struck target (not checked in the client).
- Berserking monsters grow faster, tougher, bigger and stronger as they lose Life
  (3.29.3d: rare charge and body size seen; toughness and damage were not observed).
- Nassar is targetable on spawn and re-entry in Reef. The Act 6 Brine King still has to emerge first.
- Kaom: each wave lets one skull out of each of 10 spawners at his level 38 (the skill's rows give 13 from level 56
  and 16 from 68), the shut ones first, plus an archer and a fire add. The first wave was seen in the client
  (3.29.3d); the later waves were not run.
- Hybrid Widow webs give spiders movement speed and phasing. On 3.29.3d the web art appeared and faded;
  the speed and the phasing were checked headless only.
- Soul Eater monsters eat dying allies' souls and summon Shackled Phantasms
  (3.29.3d: grows and shrinks with souls, phantasm seen):
  [14](../docs/protocol/14-monster-packs.md).
- Ancient Sculptor (the four Bazaar areas) wakes its two large statues at half life; they stand on their spawners until
  then (3.29.3d: no stone statue left on a pedestal once its monster stands; their walk and attacks not checked).
- Mods can customize monster kits, queue actions, stagger monsters and apply timed or indefinite stats. Up to 64 mod
  stat sources can coexist per monster. Mod updates and clears preserve direct stat sources. All buff writers snapshot
  mod lists, reject inconsistent counts and respect the visual pool limit, and timed refreshes periodically discard
  stale deadlines. Presentation observers run independently on apply and removal. Invalid replacements, including
  unknown combo dispatch values, preserve the previous kit, including when Martyr's Touch needs another skill slot.
  Queued work expires when the monster changes area bindings (checked offline).
  Each hook gets a private copy of summon alternatives. A replacement cannot clear a populated kit. Nonzero debuff rows
  must resolve in the buff catalog. Replacements validate strike and ground lifetimes, radii, projectile and pulse
  counts, release fractions, summon groups, trap payloads, storm intervals and leap landings, and reserve space for
  stage and campaign boss skills. Possession and Pilfering preserve triggered skill bindings during active combos.
  Rejected remaps still allow Martyr's Touch grants when space permits and Pilfering damage increases for parent and
  combo hits without resetting cooldowns (checked offline).
- Encounter authors can set monster stance and elevation, control melee reach and attach breakable parts.
  Server tests cover elevation retries, queued recalls, melee targeting, directional hits and co-op replay.
  A live check confirmed that a Flame Sentinel rises and hovers. Custom animations and severed props still
  need live verification.

- Packs with only fixed entries now roll their extra slots from those entries when the size range is positive.
- A wall shields players from lobbed monster bursts, not Firestorm's fall; only `DominusBloodBall` checked (headless).
- Room, scattered and roaming boss packs respect required and excluded tile corners on generated layouts.
- Vorici returns after his slam. His five slashes can hit or miss independently as the target moves.
- A monster whose native stats carry stat 1255 (the hostile animated two-hand sword) deals its skill's 20% less Melee
  Splash damage (hit damage verified live). The splash onto nearby targets is not dealt.
- Bosses with Flesh or Spirit Offering and monsters with a Bone, Flesh or Spirit Offering cast it on their minions;
  several summon none yet (headless check). Xixic's offering glow on its minions was seen on 3.29.3d.
- Chayula's mass Flicker Strike strikes five times (the client tables' count), blinking beside a player for each; a
  strike with no player to strike or a blocked landing is left out (not checked). On 3.29.3d the boss changed sides of
  a walking player and the log showed five hits a series.
- Wb characters place a Rejuvenation Totem that heals monsters on its side near it, no longer the caster from
  spawn. On 3.29.3d the totem stood by the monsters with its own bar; the life regained was seen in the log only.
- Monster hits respect the player's immunity to Life leech ([20](../docs/protocol/20-damage.md) §5b).
- In Sanctuary Map, Nightmare of Lycia summons Nightmare of Beidat at half life and resumes when he dies.
  The delayed blast triggers four smaller blasts on open ground. The life threshold and spacing approximate the fight.
- Map boss scaling covers multi-phase and barless bosses without double-dipping, plus T17 and Uber tier curves.
  Hostile monsters apply Monster.ot ailment penalties, 75% PDR cap, 2000%/min ES recharge, and phys-to-ele scaling.
  Minion attacks always hit, use ailment thresholds, keep +30% crit DoT multi, and carry across combat areas.
- A web spider's web attach ropes the player with Webbed: 3 web ropes at most, 10 s, and walking away breaks them.
  On 3.29.3d the attach line and the `spider_web_tether` debuff (1, then 2, 10 s) were seen; the lasting rope beam,
  the ground decal, breaking it by walking and the slow were not seen.
- League encounters: each area rolls every CoreLeagues mechanic at its WorldAreaLeagueChances chance as the client does
  (the HardMode rows in Ruthless, flagged in 0x1d), and modules place theirs after the packs.
  Anarchy: wild Rogue Exiles (5% in campaign and map areas), unique, with their
  level's more life, weapons and archetype kits (hits, travel skills, war cries and buffs, Molten Shell's shield, auras
  standing from the spawn, curses on the player, triggers on damage taken at their level's threshold, and for any monster: the player's minions, totems, traps, Storm Call markers, shared projectiles, multi-strikes, skills
  shaped by type and client action class (rains, class radii and projectiles, grounds that burn and debuffs on the
  player: Fire Trap, Bear Trap, Desecrate, Caustic Arrow, Wither, Ensnaring Arrow, the totems' arrows and flames)); the
  map's, the Anarchy scarabs' and the Atlas wheel's stats add, pair, gigantify and make exceptional exiles, guard map
  bosses and strongboxes and change their drops (extra jewels; fully linked, fractured, corrupted, duplicated items).
  Rewards follow retained world ids across players and reentry; Anarchy scarab counts and strongbox guards seen live.
  All 71 exile varieties played headless; other map modifiers and boss guards not yet seen live.
  Baracus Phraxisanct converts 99% of life to Energy Shield (`ExileMaximumLifeConvertedToEnergyShield` in the client
  tables), which his chill, freeze and stun thresholds read (not checked with the client).
  Left out: Flameblast and Toxic Rain (no radius found), Desecrate's corpses, the tether's break by distance, the
  alternate-minion skills (Raise Zombie, Summon Raging Spirit, Ice Golem), Cremation's and Volatile Dead's flights;
  possessed exiles (Torment) and the special and exceptional rewards' contents are guesses or missing; the active Atlas
  preset is the last one changed.
  Docs: [league encounters](../docs/game/league-encounters.md).
- Bestiary: maps use their mission and Bestiary Atlas rules, including Bestial Rage on spawned beasts.
- Abyss: pit, crack arms, wave, reward chest per instance. [Docs](../docs/game/league-encounters.md)
  Pit placement checks that players can walk around the rotated blockage on narrow paths.
  3.29: Abyss is the only source of Abyss Jewels and Stygian Vises (not checked in the client).
  3.29: level 78+ final pits can open the Depths unaided (10% ESTIMATED), adding the Consort or a Crystal Spire.
  Atlas and Eagon pit stats add pits: Additional Pit Chance, Sustained Horde, Trail of Destruction
  (not checked in the client).
  The reward platform stands at the ground's height one cell behind the pit and fills it (robot-checked).
  The Trove's items appear 10 frames after its open starts, one per frame, as retail's (robot-checked).
  Abyss monsters climb out of the ground (Emerge) and wait for their clip before acting (robot-checked).
  The reward chest and item bias follow the pit's Lich (Trove kind; bias 75% ESTIMATED; robot-checked).
  3.29.2: elite Abyss monsters give 50% more experience and item quantity (amounts ESTIMATED; robot-checked).
  Pit and crack minimap icons (row names, ESTIMATE; checked in the client); a pit that opened the Depths is Inactive.
  Ulaman and Amanamu have +25% life; three Lightless chests appear in the room behind the arena (checked).
  Each Lightless chest adds its type's bonus: a unique of its category, or Divine/Annulment (ESTIMATED; checked).
  Ulaman's Depths: the Consort of the Depths drops 2-3 Abyss jewels (rarity ESTIMATED; robot-checked).
  Amanamu's three Crystal Spires beam each other every 6 s (no immunity phase; timing ESTIMATED; checked).
  Zorath: four different Eyes in the Map Device open The Lightless Hollow (checked in the client).
  Eyes drop from Ulaman and Amanamu (20%); the Eye of the Inevitable has no source until Kurgal spawns.
  Zorath is immune for 15 s at half life; drops one unique plus Crystalfall Support 10% (ESTIMATED; checked).
  The Lightless Hollow skull task lets the map owner place four distinct Eyes and consumes them once to spawn Zorath.
  After the kill the pit skull exchanges four Historic jewels for one Reclaimed Malevolence (not checked live).
  Historic Abyss jewels and Reclaimed Malevolence apply their alternate-tree substitutions to allocated passives;
  all four Abyss keystones and all four Reclaimed Malevolence ascendancy notables have consumers (not checked live).
- Mercenaries & Luminary: Act 3+ campaign and map encounters (`0xa1`/`0xa2`, `0x7b` `0x60`/`0x61`, `0x010c`),
  Take Item/Rucksack, Rematch Warrants, temporary recruits, persistent 3-slot permanent roster (`Mercenary1..3`),
  full `CanMercenaryEquipItem` validation, companion owned-skills/weapon-scaled AI/auras/taunt/recoup/death/revive,
  caster-owned projectile and area effects, shield and ally reactions, temporary fighters and death triggers,
  in-place duel body, rolled `0x8080+` skills with inline supports, owner links and full stats (offline only),
  and all Scion Luminary ascendancy passives (`Noble Blood`, `Oath of Fealty`, `Golden Glory`, `Loyal Bodyguard`,
  `Bestowed Knighthood`, `Legendary Arms` + unique-slot nodes).
  Hired companions use independent projectile contacts, timed ground effects and minion offerings.
  Hostile mercenaries use rolled weapons, staged casts, secondary strikes, projectile areas and placed spells.
  They also handle timed traps, ground contacts, typed aegis pools, armour-based guards and player-to-player chains.
  Hired companions resolve equipment triggers, warcries and timed hits in combat (`MercenaryCompanion.cs`).
  Supports roll 3.29 endgame counts from area level 68 with one tier per support by level.
  Guaranteed campaign zones ignore the level gate with no Rucksack; other encounters carry a 2x2 currency/Trarthan
  gem Rucksack, show the `MercenaryEncounter` map icon, and exclude the empty Bladereach build.
  Infamous encounters roll at 20% (1.5x to 2x in T1-T16 maps) with an Infamous modifier from level 68 and at least
  one unique item.
  Atlas Mercenary notables apply in maps: chance, Infamous, supports, Rucksack, wager, drops, scarabs, House and
  alignment class weights, unique chance, aura effect, cooldown and Onslaught on map-found Mercenaries, and Contract
  Killers on allied Mercenaries (not verified live). Civil War's block on Trarthan Scarab drops is not read.
  A lost duel (death or leaving the area) keeps the wager; the Mercenary plays its failed state (3) and leaves with
  its Scarab of Infamy escorts, none of them dropping items. Rematch is offered only in maps. Their
  `EASMercenaryPortalOut` exit (`portal_out_01`) is sent before removal; its portal is not yet confirmed visible live.
  Encounters are rolled before generation and declared with `MercenaryPlugin` (one byte, the MercenaryClasses row), so
  both sides build the class's camp room; the Mercenary stands on its spawn marker, Scarab of Infamy escorts on its two
  party markers, without map icons. Rucksack items fill from cell (0,0), the cell the client's Take Item checks.
  A duel won in the campaign recruits for that area and the next two (the map only in maps). A hired Mercenary is the
  owner's minion of kind `0x49` under the default attack, which shows its portrait and life bar top-left.
  Hired followers resolve delayed slams, channelling, temporary allied fighters and hit-triggered effects.
  Mercenary duels: Wrath adds flat lightning to attacks, Divine Ire converts physical to lightning once and reaches ten
  stages, and Conflagration arrows detonate nearby with spread scaling and rolled extra projectiles (not checked live).
  Effective hire level scales traps, accuracy and evasion; Noble Blood scales by level (temporary followers excluded);
  withdrawal guards a roster slot, wild-exile provenance filters Infamy companions, and escorts join or clear on kill.
  Mercenaries keep their build's armour art and speak during encounters, combat and roster changes.
  Party members can walk through hired followers while enemies still collide with them (not checked live).
  A temporary recruit replaces the permanent follower until dismissal or expiry. Followers can be at most
  20 levels above their owner.
  A surviving follower returns when its owner resurrects at a checkpoint in the same instance.
  In combat areas, the owner opens the follower's loadout from its portrait.
  Only permanent Mercenaries wait in town or a hideout (`hired_state` 2, with nameplates and no `Is Minion` bit so
  they stay selectable for dialogue and loadout): a Luminary's at the town's
  three `MercenaryMarker` standards with the banner art behind them, and the owner's at the hideout's MercenaryBanner
  decorations, which the editor moves and turns with their Mercenary in front. In a hideout, the alive invited
  follower walks with its owner instead of waiting at its banner; dead, withdrawn, or reserved permanent Mercenaries
  wait at their banners, while active followers are suppressed in town.
  Generated gear uses general-drop bases only (no Heist, Breach, Kalandra or Atlas), armour of its own attributes, its
  build's weapon types and items within 70% of their level. A hired Mercenary on screen gets its owner's buff shrines
  (not spell or lesser shrines) and every player aura reaching it (Defence panel included).
  It notices enemies at MinAgroRange 105, chases to 200 and moves closer when a wall blocks targeted attacks.
  It rotates attacks and uses cooldown skills when ready.
  Its strikes release their follow-ups (Frost Blades, Lightning Strike, Molten Strike, Wild Strike, Elemental Hit),
  its projectiles fly at their row's speed, Frost Bomb is a pulsing crystal and spells are cast in place; its other
  spells use the generic area and projectile shapes. Companion auras apply gear aura area, per-aura effect, pool
  bonuses (defences, resistances, speed, crit), and clear Blasphemy hexes when enemies leave range. Verified live on
  3.29.3d.
  Companion DoTs route through shield, Soul Link, ailment immunity and death cleanup; Luminary scales companion minions,
  excludes synthetic Kalandra's Touch copies from Legendary Arms, keeps item auras out of Bestowed Knighthood, restricts
  Loyal Bodyguard recoup to hits, and wires Golden Glory flask light radius and Link self-effect (not checked live).
  Shared Player/Mercenary/Animate Guardian equipment auras and uniques cover Perquil's Toe, Kingmaker, Legacy of Fury,
  Garb of the Ephemeral, Crown of the Tyrant, influenced helmets (#2447), Enmity's Embrace, Marylene's Fallacy,
  Headhunter, Lioneye's Glare, Kaom's Binding, Timeclasp, Mask of the Tribunal, The Unblinking Eye, Crystallised
  Omniscience, Squirming Terror, Zahndethus' Cassock and Wake of Destruction (not checked live).
  Gear shrine effects (Screams of the Desiccated, Blunderbore, The Gull) apply on mercenaries (no flasks).
  Docs: [league encounters](../docs/game/league-encounters.md).
- Mercenary ally-target buffs (Bastion Prismplate, Impenetrable Bastion, Steelskin Ally's guard) reach the owner and
  allies, and hostile duel Mercenaries get their gear defences (not checked live; `MercenaryCompanion.cs`).
- Abberath's goat shamans give their damage reduction and added fire buff to a nearby monster, not to themselves, and
  cast it only when one is near (headless checks only).
- Ritual: maps and Act 2 campaign altars, waves, Tribute, Favour window, Vessels, Scarabs, Atlas, and Omens.
  Empty arenas and stranded survivors no longer hold the next altar locked (offline checks, live retest pending).
  Ritual excludes managed Harbinger and Betrayal actors/structures from capture and revival.
  Waves, daemons and their summons hold drops until the ritual ends, then drop them stacked.
  Docs: [league encounters](../docs/game/league-encounters.md).
- Forbidden Sanctum: Foyer (Relic Altar Ctrl+click, Locker, slot unlocks), 4 floors with airlocks/hub handoff and the
  Sanctum Map, Lycia (two halves, transformation) and Beyond, the final reward room (Gilded Font), Resolve/Inspiration/
  Aegis, fountains, Merchant, Offer (now/floor/Sanctum)/Pact windows, every Boon/Affliction/Pact
  (`SanctumPersistentEffects`), and room hazards (server-run approximations of the `.arm` hazards). Unique Relic rules
  (Resolve = 1, no Inspiration, no Resolve recovery/defences, no Boons, hidden rooms, level restriction) apply via a
  cached catalog lookup. Not yet: retail
  numbers for Arcane Aegis, Musty Wine's duration and Lycia's phase timings, which the client data does not give.
- Population follows local gates and waits for walkability; isolated pockets stay empty and cleared saves stay cleared.

- Native variety weapons, helmets, back attachments, `MonsterArmours` slots, and deterministic non-zero `Actor`
  animation seeds (`+0x21c`) reach ordinary monster inventories/creation; explicit equipment overrides remain
  authoritative. Native appearance references resolve; rendered model parity remains unverified.
  Bandit armour requires an exact mesh match to keep player meshes off the bandit skeleton.

- Betrayal combos, Hillock's leap and Stitched Brute wheel attacks follow their clip contacts in automated checks.
- Native ranged actions receive final projectile counts, including `MonsterProjectileSpell` and `rolling_magma`
  server-published projectiles. Shaper volleys and the Bow Lieutenant’s Split Arrow hit on flight contact.
- Weapon projectile attacks with a `monster_projectile_variation` fly their `MonsterProjectileAttack` projectile through
  kit shaping (`BossKits.ArtShot`, including `ScavengerThrow` variation 0, sibling `ActionType`s, `SkillArtProjectile`
  variant-0 fallback, ahead of the shared-skill borrow); a hostile, unscripted default attack can get it too.
- `SlaveCatcherNetThrow` (the Slavers' net) leaves Tar ground (-80% movement, 2 s) where each of its three shots ends.
- Suicide chasers, low-life Incinerators and Hazarat explode on a player or targetable summon, not a decoy or ally
  ([14](../docs/protocol/14-monster-packs.md)).
- `mortar_with_ground_effects` and `decelerating_projectile` skills take their projectile from the tables in the
  client's code (by `monster_projectile_variation` and `skill_art_variation`). Only the Slavers' were seen live.
- Spell-form mortars (`monster_mortar`: Tide Striders) draw their own MonsterMortar row, not `MortarMolten`.
- Monster skill data, combos, kits & `.ot` state flags (PR #1618 S0–S6; automated coverage only, not yet verified live
  with the real client): `monster-contacts` v9 extracts profile-normalized `Animation.dat` pools, ACT modifiers, `.ao`
  views, named clip events, and `GE.Animation` priority (missing projectile clips 811 → 185/2,342; `EmptyAction*` parent
  clip coverage 896 → 1,993/2,050); `MonsterCombos` drives `EmptyAction*` child actions on `AreaTime` clip events;
  ordinary monster kits scale up to 16 skills with `MinRange`, `CooldownGroup`, cached `GrantedSkill` reuse, and
  module-agnostic `MonsterKitHooks`; `object-types` v14 adds `object_type_state_meta` for data-driven default visibility
  (`MonsterStates.DefaultVisibleStates`) and `MonsterStateMachine` runtime `0x2bc` state updates.
  Code: `MonsterCombos.cs`, `MonsterKits.cs`, `MonsterKitHooks.cs`, `MonsterStates.cs`, `MonsterStateMachine.cs`,
  `scripts/re/monster_contacts.py`, `scripts/re/ot_components.py`. Docs: [11](../docs/protocol/11-skills.md) §6.
- Normal and Uber Sirus share the laboratory, six portals, four phases and per-instance rewards.
  The home arena uses native skill IDs from 0x4000 for the body and both apparition forms.
  Corridor walls, meteor mazes, rotating beams and clone volleys run on the area clock.
  Storm radii, projection timing and AI weights remain provisional.
  Uber Sirus's Thread of Hope has the Massive ring; Sirus's rolls one of the four smaller ones (not checked live).
  See [Sirus](../docs/game/sirus.md) and [client actions](../docs/game/sirus-client.md).
- Daresso's Dream pit waves release Rotten Gladiators with their wave and count them toward gate clearance.
- Maven arena re-entry, Al-Hezmin's Citadel and Colosseum Daresso's model swaps verified live in 3.29.3d.
- Act 11 pinnacle bosses (arenas and spawns verified live in 3.29.3d; full AI/combat tuning pending): The Maven (with
  Nucleus and Ruleset 112 memory game), The Infinite Hunger (drown swamp), The Black Star (astral polarity), The Eater
  of Worlds (energising orbs), The Searing Exarch (ball phase), and the Zana Memory Incarnations of Neglect, Fear, and
  Dread run dedicated multi-phase controllers with `world.db` `drop_boss_items` tables.
  The Eater waits under the arena's boss marker until a player approaches (70 cells, provisional).
  Combat starts after a 2.8-second emergence. The Eater checks for life at or below 75% every
  30 seconds until the first Doom. Damage can pass that threshold or kill him before the check.
  Subsequent rounds come due 60 seconds after the previous round ends on normal and 32.5 seconds
  later on Uber, regardless of life. The Uber interval and counts follow the 3.30.0f capture in PR #2782.
  A due Doom waits for the current attack, including the last beam or tentacle return.
  He can still take damage until the shield and 20-second timer start together.
  Each round uses six of the arena's 29 markers on normal. Uber uses six, then seven, then nine.
  Later Uber rounds keep nine pending a longer capture. Orb centres are more than
  22 cells apart so the charging rings stay separate. Each orb floats 50 world units above the floor.
  The Eater emerges facing Maven, who loops her flying idle above ArenaMiddle. She replies once
  even if nobody attacks. The client picks one of three lines. Maven's reply starts six seconds
  after emergence to allow for the longest English line. Her exit flash finishes on her last
  syllable, 2.65 seconds into the reply. Doom waits for her to leave before she returns at the
  upper left. Small tentacles can start once she is gone or as soon as the Eater first loses
  life or energy shield. An early hit leaves the timing of the dialogue unchanged.
  Uber places 29 ConsumeBossMavenOrbMarkers once and updates their ControlZone rings each round.
  The 3.29.3d client needs the separate hovering shell to keep the orb visible. ChangeToStance3 plays
  Inescapable doom! and player death triggers 13083. Positional Uber calls use mode 2.
  After a wipe the fight pauses with the same life, stalkers, lit spheres and remaining time.
  A partially charged sphere requires another continuous half second.
  PR #2780 owns MavenBossObserver, its state transitions and its dialogue, including 12950.
  Until integration the opening and interrupt still use this branch's Maven effects and cues.
  The laser uses effect 12193 in the existing Eater kit (0x406a). The retail 0x4011 action is deferred
  until the 3.30 actor registration is available. On 3.29.3d native slot 17 is DoLiterallyNothing.
  Charged orbs lose their rings after a small burst. The white core stays about a fifth of the orb's
  diameter between glints every 3.5 seconds. On success the shield drops at once.
  Maven links to the orbs, which fire back at the Eater before the burst on his chest.
  If one connection fails, the remaining party still sees the beams. A lethal Drowning tick still
  counts once if the connection closes during the life update. Unloading the arena retires effects
  and stalkers even if a spawn is still in progress.
  The beam and its moving ring begin together 2.8 seconds into the 20-second Doom window.
  The Eater faces the ring as its radius grows from 10 to 40 cells in the remaining 17.2 seconds (provisional).
  Every third damage tick, a visual arc jumps from the point of contact to a random spot inside the ring.
  The beam, pulse and ring clear on a Maven interrupt or Ultimate Slam.
  The Eater resumes his idle loop in place between attacks.
  After a beam, Writhing Mass, a Hunger sequence or Doom recovery,
  he leaves five seconds for small tentacle attacks against targets within 50 cells.
  Writhing Mass locks the target position 2.26 seconds after the call. The normal 3:2 rectangle
  runs perpendicular to the line from the boss to that point. The first bank hits at 3.655 seconds.
  The return hit follows the retracting tip. On Uber, the twelve small arms strike together.
  Uber uses ConsumeBossTentacle and ConsumeBossTentacleObject. The boss owns the hit timing.
  Writhing Mass places up to four arms per side. At close range the near edge stays about
  10 cells in front of the Eater (provisional). Roots off the floor or on a barrier skip both hits.
  The other roots stay put even if their tips swing past the edge.
  On Uber the full band spans 110 cells (provisional). The arms land together and share
  one hit and one return per player.
  Only Uber Doom starts a six-arm star at 4, 9 and 14 seconds if the phase lasts that long.
  The roots form a regular hexagon 80 cells from the arena centre. The arms reach 12 cells
  past the centre. On both difficulties the Eater calls Consume! once, ten seconds after
  Inescapable doom! if the party is still charging spheres.
  The single beam locks its direction 0.30 seconds before firing. Its 13.5-cell half-width lets a player
  with 30% increased movement speed cross the edge from the centreline. Only the single beam stops
  tracking targets behind the opening direction. The Uber beam can turn toward targets on either side
  at 165 degrees per second during wind-up and correct its aim by up to 15 degrees on the first shot.
  Each of the two later shots can turn up to 15 degrees from the preceding shot.
  Uber uses Perish! (13028) once per beam volley and Hunger! (13041) for each slam.
  The first Hunger uses the beam's 110-cell targeting range and starts a 15-second cooldown.
  The second cast and the third on Uber pick fresh targets without checking range again.
  Each cast picks a target, calls out, locks the landing at lift-off and hits once. The native body
  effect shows the charge without a ground ring. The level-85 slam keeps its 92-cell radius even
  at point-blank range. A queued Doom allows the current Hunger to finish and skips any remaining casts.
  The post-boss Envoy loops idle_01 on spawn. His pose and dialogue menu were checked after an Uber kill.
  On normal up to two Drowning orbs pursue players for up to 30 seconds, including a harmless 625 ms fade.
  Uber spawns three ConsumeBossStalkerOrb monsters 13.5 seconds into combat (provisional),
  then adds four, five and six at 30-second intervals. All 18 can persist until the boss dies.
  Facing an orb repels it. Three seconds of continuous exposure to tangle_drowning (2043) kills the player.
  In Seething Chyme, both Infinite Hunger intermissions use the side room and its exit. A 3.29.3d client
  returned on the 14-second timer and by reaching the exit. The server applies damage and slow without
  the Drowning visual that crashed the client during submersion.
  Code: `Modules/Core/Game/Monster/PinnacleBosses/`, `ItemDrops.cs`, `sql/updates/pending_world/`.
  Docs: [21](../docs/protocol/21-hideouts.md).
- Memory Incarnations use staged attacks. Moving under Mark of the Synthete draws turret fire in Augmented Memory.
- Incarnation of Fear (verified live in 3.29.3d): Valdo's study memory (props dissolving, young Zana's and Valdo's
  lines, the boss hidden and untargetable until the transform) and its poewiki kit on the `PrisonerBoss.act` clips,
  each held for its clip's length; Crush, Scorch, Ignite and fire conversion from its skill stats; Orb Fire stops life
  and energy shield recovery (its fire and maximum-resistance values are not in the client tables); `world.db` drop
  pool (guaranteed unique by its poewiki shares, Bound By Destiny, Greater Devour, Orb of Intention, guaranteed
  Astrolabe, and Uber Traumatic Reliquary Key).
  Code: `MemoryBossFights.cs`, `MemoryBossFight.cs`, `MemoryArena.cs`, `AtlasBosses.Drops`.
- Incarnation of Dread (live solo; known problems below): the Moment of Reverence memory (Valdo's speech, the crowd and
  railings dissolving at the boss clip's `dissolve` event) and its poewiki kit on the `SpectacularDemonBoss.act` clips;
  rose phases at 75/50/25% (uber 90/60/30%) with portal volleys, both roses ending each phase, and Harness Memory after
  the first; the uber's 8 eyebeams, rose-carrying Neglect and Fear, stacking hazards, random roses with their burst and
  lasting ground; `world.db` drop pool (poewiki shares, Bound By Destiny, Congregation, Orb of Unravelling, Astrolabe,
  Reverent Reliquary Key, Memory Strand equipment; the uber's Mantle of Dreams is not in the 3.29 client).
  Known problems: the boss sometimes blinks mid-skill, and a second Double Front Slam right after the first showed no
  visuals (it now never follows itself). Co-op is untested.
  Code: `MemoryBossFights.cs` (`DreadFight`), `MemoryTears.cs`, `AtlasBosses.Drops`.

- Enemy Ancestral Protector attacks use the native parent range ([14](../docs/protocol/14-monster-packs.md)).

- Monsters using the ordinary AI can acquire an in-range fighting golem even while its owner is outside aggro range.
- Hector Titucius walks his shield charge and marks the charge, orb and combo damage areas; 3 physical orbs.
- Parasite spit and egg hits put Infested on the player; its flask charge drain and parasites are not done.
- Campaign bosses play their whole skill kit rather than one attack: a monster an act's area names as its boss
  (`WorldAreas` `Bosses_MonsterVarietiesKeys`, bar or not) or one with a bar of its own that no encounter controller
  drives acts with every granted effect the client can play as a hit — 463 varieties, 2307 actions — each with the
  damage, cast time and reach its own row gives it.
  A skill with a cooldown takes the turn the moment it is ready and in reach; between those, the skill used longest ago
  does, and kit fallbacks chase with a zero-cooldown melee attack rather than re-casting an on-cooldown ranged special.
  A kit skill that only continues another (a hired Heist rogue's job skill) is never chosen as an attack.
  Lockstep arrived swings consume kit cooldowns without switching skills mid-walk-up, dual-wielding monsters read
  off-hand weapon stats, Avarius/Innocence start in `Transitionable` state 1, Amarissa/Ambrosia start targetable in
  state 2, Fairgraves throws Spectral Throw and summons ghostflame Raging Spirits, Merveil casts Ice Spear and summons
  statues/daughters/spawn, and Piety's lightning beam sweeps 900°. The beam lands hits in both network modes.
  At level 39, the beam applies three stacks of Corrupted Blood per unblocked contact and the reverse cleave adds one.
  Each stack deals 2,800 base physical damage per minute. The ten strongest stacks deal damage and a new application
  refreshes the timer. The five-second duration follows the other three-stack monster beam since Piety's rows omit it.
  In a shared instance the same sweep reached a Predictive and a Lockstep player. Both reached ten stacks, and clearing
  or escaping the effect on one player left the other player's stacks independent.
  A skill that declares a duration and a per-stack percentage but no stack count applies one stack: the blood-projectile
  and bonespire family (Greed's essence nova, Belly Totem, Breach, Pyramid, Vendigo) rows omit the count.
  Death-triggered skills such as the Noble Dead and Rhys of Abram soul explosions stay out of living monsters’ attack choices.
  Sword-and-shield Blood Champions fire their death daemon's blood projectile nova from where they died, shattered or
  not.
  Bloodsoaked Fallen (sword-and-shield Blood Champions) burst at their "explode" death clip's contact (1.166 s)
  and leave (`DeathBursts`, ESTIMATED: no retail capture).
  Arakaali's unsafe generic laser activators and entity-targeted `ArakaaliHide` stay out of generic kits; her dedicated
  controller supplies linked native turret rails, engagement-gated combat/relocation timers, and created
  `TeleportMarkerSerialized1..4` scene objects for native `ArakaaliHide[6885]` corner travel (with server-hidden fallback).
  Campaign Yugul finishes his native entrance before generic AI, making him targetable on first entry as on reentry;
  his two mirror intervals hide the body until ten images die; pools chill, Fearful orbs chase and four native turrets
  fire piercing volleys with terminal bursts. Orbs and turrets ignore players under entry protection.
  Solaris/Lunaris hand off corporeal/celestial forms; celestial fire sweeps/flares and lunar darkness/ice cascades
  have typed contacts. Official cadence, heading distribution and some hazard radii remain calibrated.
  Effects that hit for nothing, summon nothing and fire nothing (a breath's own segments, geometry triggers,
  unbound `EmptyAction` shells), ungrounded `CastGroundEffect` rows (such as The Faun's `TheFaunCastGroundEffectLavaTemporary`),
  and secondary `GA*` `GeometryAttack` leap payloads (`GANavaliGoatmanLeapDamage`) stay out of boss kits and default
  attacks (verified live on The Faun), and the attack a boss had before is still its first, unchanged. Checked against
  the tables and in `BossKitsTests`; **not yet played against the real client**: which of the remaining list a client
  animates, and how the bosses' official AI weights compare, are unverified.
  Brutus, Lord Incarcerator, was verified live with his kit: his spiked ground draws the boss's own spike art in even
  rings (16 cells of area, a 0.15 s delay), his chain hook casts from 30 to 80 cells and drags a target that does not
  step off its line, and his ground slam casts from range.
  Boss kits also cover teleports, movement moves, family summons, barrages, geyser hazards and second-form transitions.
  Hostile uniques use ordinary caster reach for direct spells without a separate delivery mechanic.
  Grand Arena Gladiator Trio skills and monster ChargedBlast charging and explosion visuals are verified live.
  Code: `BossKits`, `BossMoves`, `BossSummons`, `BossForms`, `MonsterKitSkill`, `Monsters.PlanMonsterAi`.
- Generic boss kit fallback rejects unusable, blocked and out-of-range entries; boss-like actors chase into range and
  hold an arena leash while recently hit. Held-back population keeps campaign bosses; Malachai's active phases keep
  basic AI with spawn watchdogs (offline checks).
  Malachai rebinds preserve phase two visuals and count a just-destroyed heart once
  (covered by server fixtures; live check waived).
- The campaign Trinity has native attacks and two scorpion phases; organ portals use their native domain labels,
  room entrance pads and return pairs; Doedre's soul starts visible on creation and instance restore.
  Exact official AI weights remain unverified.
  Docs: [Act 9](../docs/game/campaign/act9.md).
- Maligaro's soul casts his Bladefall cascade in the Rotting Core ([Act 9](../docs/game/campaign/act9.md)).
  Ground-matched packs scatter in multi-room boss wings such as the Rotting Core's Unholy Trio corridors.
- Act 10 Kitava: three hearts (first two sink), finale, manual Epilogue portal; allies stay visible to later observers.
  Kitava's Act 5 and Act 10 bodies stay at the terrain's exact boss point and keep its facing during combat.
  AI provisional ([Act 10](../docs/game/campaign/act10.md)).
- Act 1–10 boss encounters have dedicated staged controllers (Hillock through Kitava, including Act 6–10 Pantheon gods,
  Ryslatha, Abberath, Tukohama, Shavronne/Brutus, Tolman, General Adus, Basilisk and Plaguewing) and multi-skill AI
  (not all verified live).
  Ruthless skips the Uber Hillock roll on the Twilight Strand (covered by server fixtures;
  live check waived).
  Controller passivity fixes keep Dominus, Innocence/Avarius, Kitava 5/10, Vaal Oversoul, Doedre, Arakaali, Brine King,
  Depraved Trinity, Solaris/Lunaris, Piety, Kaom/Daresso and Act 6–10 bosses acting through cooldown gaps and holds
  (Act 5 Kitava full fight and `SinPickup` + `altClear` dock rescue verified live on 3.29.3d;
  other Act 2–10 retests pending).
  Casticus summons five ravens, throws a shattering shield and hits with two overlapping Lacerate waves.
  The boss bar turns gold during Avarius's and Innocence's summons, Tukohama's shield and the Brine King's floods.
  Shavronne and Brutus each show their own immunity during the handoff and possession.
  Avarius and Innocence shield themselves during summons, play `NPCTextAudio` 1446/1447/1448, and spawn waves at
  `AvariusTemplarMarker*` placements. Active Guardians Maim on hit. Dormant Guardians block
  Divine Beam and Purging Orb projectiles ([Act 5](../docs/game/campaign/act5.md)).
  `StatueFingerMageSpawner` statues awaken into Twisted Effigies on approach (`1_5_3`, `1_5_3b`, `1_5_8`, `2_10_2`).
  Utula (`5770`) plays `NPCTextAudio` 1435/1436, throws `SpectralThrowUtula`, and uses `UtulaRemoteSlam` (6781).
  Risen Matriarch (`5318`) uses `MatriachFireMortarZombie` (6660); Dishonoured Queen leaves burning ground arrows.
  Tukohama activates on entry with doors, marker-driven Rage, Sunder and Slam totems, and his half-life shield phase.
  Both Abberath arena entrances land players beyond the doors that close on engagement.
  Abberath carries 49% remaining life to Phase 2 with exterior doors, retreat daemon, gauntlet and meteor AI targets.
  Ryslatha spawns submerged beside her three parasite nests with caustic and egg daemons, emerging when all nests die.
  The Beacon binds both TimerGears, MonsterTotemBeacon, campaign stone statues and up to three pirate captains.
  In the Reef, Nessa speaks while Tsoagoth is disguised. His emergence hits before the life bar opens. The
  fight includes both claw sweeps, moving warnings for cold cascades, a slowing Tidal Rush and three floods with a
  damaging tide.
  On the Act 6 rooftop, Shavronne channels over Brutus, supports him with a beam, lightning and tomes, then
  leaves her shield to cast volleys, pulses and marked teleports before possessing him. Brutus uses his
  empowered aura, melee, wall hooks, three tracking slam waves and a locked levitation landing.
  The avatars of Ralakesh only chase players inside the Fortress Encampment.
  Greust waits for both beasts and intro bandit waves, transitions via ChangeToStance1, and targets the Ralakesh actor.
  Below 75% life, his five-second Blessing reduces damage taken by 75% and enables a 12-spear barrage.
  Gruthkul selects orb waves (6774-6777) and states by life band, casts orb daemons, and clears BearCracks on death.
- Act 5 Kitava uses hand contacts for slams, swipes and debris, shows a gold bar during immunity, exposes the heart
  twice and destroys the Sign before [Sin's rescue](../docs/game/campaign/act5.md).
- In [Act 7](../docs/game/campaign/act7.md), Maligaro seals doors, vanishes at 75/50% to emerge sub-bosses and returns.
- Doedre: cauldron and effluent modes; Harvest curse zones centre on `DoedreArenaMiddle`; AI tuning provisional
  ([Act 8](../docs/game/campaign/act8.md)).
- Erythrophagia (Phantasmagoria map boss) lays out her Vulnerability, Temporal Chains and Enfeeble curse zones
  around the arena middle and curses players inside; the zones' layout follows a live-game screenshot.

- Vaal Oversoul's burrow uses the encounter duration. Its native rise completes and it can animate subsequent attacks.
  Its AI timing is uncalibrated ([Act 2](../docs/game/campaign/act2.md)).
- Act bosses' own row mods (not yet played against the real client): `ImmuneToKnockback` stops knockback;
  `MonsterNoDropsOrExperience` takes a stage's kill loot and kill experience, `MonsterNoDrops` only its kill loot;
  `StunRepeatImmunity*` sets the repeat-stun immunity (2 s for act bosses); `CannotBeSlowedBelowValueBosses` floors
  Temporal Chains at half speed. `BossHealOnPlayerDeath` can heal a nearby boss, but not every way of dying calls it.
  Code: `BossMods.cs`, `KillRewards.cs`, `CampaignBossHelpers.cs`.
- The King in the Mists' Crux of Nothingness encounter: `An Audience With The King` alone opens the area in the map
  device; the humanoid form fights with the default attack, spell projectile, Vine Slam and Vine Cascade, spawns the three
  Mystic Fetishes as visible shrines, teleports next to them and channels its `0x400e` ritual into one (the fetish is
  immune through the whole ritual animation and becomes attackable at `call_end_01`; the King is immune throughout;
  live 2026-11-07: three rituals, no crash), then returns to the centre (Portent Vapors stacks), summons Plagued Rats
  and an effigy. The fetish StateMachine `active` state is not sent yet; the central `RitualPillar2` shrine's
  `active_pillars` rises with each completed ritual (with `Game_KING_BASIC=0`; live 2026-12-24: 1, 2, 3).
  Fetish rituals are life-gated at 92/73/55% (one ritual per hit, immunity for the channel); the humanoid is
  phase-locked at 50%, slams its staff and teleports the player into the same-area hedge maze (wisps, exit portal and
  Branching Affliction). Surviving fetishes lose ritual immunity after the maze, even if a hit skipped their ritual.
  On the return the husk is set to the official 25% life and becomes the treant
  (`VoodooKingBoss3`, full 25.2M life) with a 7 s emergence grace, Treant Slam, Bug Bomb, Bugrend, effigy summons and a
  walk that follows a kiting player. The kill
  rolls the guaranteed unique (with That Which Was Taken paired with The Light of Meaning), Hextoad/Hexpass and The
  Endless Darkness.
  The 2026-10-31 official 3.29.3b capture (docs, "Official 3.29.3b capture") showed the real fight differs. The
  fetish ritual is the client's `GSVoodooKingRitual` `0x400e` channel with server-side hazards (its crash was the
  record's missing `skill_behaviour_variation`, [king-in-the-mists](../docs/game/king-in-the-mists.md)). The fetishes are hostile and destructible (no experience or loot); the
  central shrine's `active_pillars` rises with each completed ritual; the maze uses a room-graph route
  with real `GuidingLightDaemonMaze_` actors plus a werewolf and spider; the treant uses Meditation/Dance/Punishment;
  BugRend is the official `VoodooKingBugRend`/`BugRendSingle` + `BugSoulrend` with six projectiles; the emergence grace
  is 7 s and the morph waits for the full clip. Teleport and return actions move the object at departure and end before
  the next action, so the model is not left in a teleport/channel pose. The official bark pools are wired to their skills
  (Vine Cascade/Thorngrip, Vine Slam/Sprout-Invasive growth-Grow, effigy/Agrik armach-Dark effigy, the two hexes, the
  ritual line at `call_start_01`, the maze lines); the dash/strafe settle now uses a 0.1 s `0x1ba` with the
  follow-terrain marker instead of 5000 s, which the client had silently ignored (the cause of the 2026-11-01 position
  drift). The dash clips move 24 cells (not 19) and the strafe direction now follows the clip's own convention
  (`move_left` = `(dy, -dx)`, `move_right` = `(-dy, dx)` relative to the player-to-King vector), with a `0x1b9`
  facing the player before each clip so a leftover cast facing cannot skew it, and both the facing and the landing
  cell are computed at the send gate from the player cell the action carries (a fast player dash during the 120 ms
  action-end settle otherwise made the clip and settle disagree). The spell projectile's cast step (~12 cells toward
  the target) is adopted on the server too, so the next dash starts from the model's cell instead of 12+ cells behind.
  The dash/strafe action now holds 0.65 s before its settle (the client starts the 0.5 s clip late), and the previous
  action ends 220 ms earlier, so the clip is not cut at a fraction of its move. An approach blink jump is capped at 24
  cells instead of teleporting 34+ cells from a 50-cell gap.
  The `0x2909` step
  glides both sides with `0x1ba` instead of teleporting only the server. The blink-away now fires after two dashes
  instead of waiting behind a ready strafe, and the spell projectile is checked before movement, so the King keeps
  casting between the escapes. A re-entered kept instance puts the phase-1 humanoid back on the mapboss point before
  the intro (it used to start on its saved cell, e.g. 45 cells south of the centre). The generic monster collision
  estimate no longer moves either King form: it changed only the server cell without a packet, so a strafe settle near
  a melee player was reverted and the model snapped back to the ramp start. Some backward dashes still settle with
  20-41-cell corrections when the client cuts its move clip; the measured table is in PR #425.
  The maze return portal requires interaction. Rituals apply movement penalties and create blood and swamp ground
  hazards. Shadow Effigies pulse Shadow Surge and treant effigies emit Mystic Miasma.
  The exact phase triggers, monster Energy Shield, and remaining native animations need more capture evidence.
  Code: `Modules/Core/Game/Monster/KingInMists.cs`, `ItemDrops.KingInMists`, `MapDevice`.
  Docs: [king-in-the-mists](../docs/game/king-in-the-mists.md).
- Inherited Life corpse eligibility and sinking flags flow from object-types manifest v4 through `MonsterCatalog`
  into ordinary monster creation.
  The combined object-types format retains the stationary collision footprints and models alongside Life data.
  Explicit false, native defaults, missing inheritance and the Player veto have focused extraction and Core tests.
  Desecrate and itemised corpses start at zero Life in the dead pose. A boss stage at one Life stays alive.
  Six integrated native cases at source `dbfe717`, recorded by `53edc77`, cover ordinary alive/dead, Raised Zombie
  false, Hillock life 1, sinking and an owned Spectral Wolf forced false by that source's separate summon runtime.
  This branch preserves the ordinary flag math and fields; it has no independent native pass or owned-actor runtime.
  The Core helper retains an optional owned guard; corpse identity and final-death registration remain open.
  Deathrattle's warcry explosion is the first consumer: a dead zero-Life eligible monster explodes once and is marked
  `SpawnedMonster.CorpseConsumed` and removed ([11](../docs/protocol/11-skills.md) section 10i).
  Code: `MonsterLifeData.cs`, `MonsterObject`, `MonsterCatalog.cs`, `Modules/Core/Game/Monster/Monsters.cs`, `ot_components.py`.
  Docs: [04](../docs/protocol/04-player-entity.md#44-life-0x141e72890-55-bytes).
- Wild Hellions leave five seconds of burning ground on death.
  Neither the living monster nor its spectre casts the ground skill as an attack.
- A rare with Caustic Orb on Death leaves three Toxic Volatiles (`SSMArchnemesisToxicVolatile`'s count) that chase
  at a constant speed, burst and leave caustic ground (seen on 3.29.3d after a short chase; the 10 s fuse not
  checked); the Sanctum version does not roll.
- The Breach Hellion's Empowering Howl (effects 6261, and its spectre version 6262) carries
  `empowering_cry_physical_damage_added_as_fire_damage_%` per gem level on the use's own stats.
  `MonsterSkills.UseOf` adds it to the use's `PhysicalDamagePctToAddAsFire`, so the howler's hits
  gain that share of their physical damage as extra fire while the buff lives (7.5 s).
  The same warcry buff also reaches the hostile monsters allied to the howler within its radius (base 60),
  except warcries whose ActiveSkill is abyssal_cry (effects 4883/4884/4885/4887): it hinders enemies, allies get nothing
  (LD-4249, fixing LD-4240's branch on PR 2465).
  A hostile mercenary's Battlemage's Cry (effect 11985) likewise empowers its own hostile allies
  within the cry's radius.
  Code: `Modules/Core/Game/Monster/MonsterSkills.cs`, `Modules/Core/Game/Monster/MonsterTemporaryOffence.cs`.
- 6262 buffs spectre, owner and owner's minions within 60 units (7.5 s). Code: GolemCombat.cs.
- Player hits on monsters: each one records the time on the monster (`PlayerHitAt`), and the player's death clears it.
  `enemy_life_regeneration_rate_+%_for_4_seconds_on_hit` (Devout of Ryslatha) scales a monster's regeneration for 4 s
  after a hit.
  Gateway coverage only; not checked with the real client.
  Code: `Modules/Core/Game/Monster/Mods/MonsterMods.cs`, `Modules/Core/Game/Combat/Combat.cs`.
  Docs: [14](../docs/protocol/14-monster-packs.md) §5, [Polytheist](../docs/game/polytheist.md).
- Monster hits on the player: an attack that is neither evaded nor blocked records the time on the monster
  (`HitPlayerAt`), and the player's death clears it.
  For 4 s after it, the player's `enemies_that_hit_you_with_attack_recently_attack_speed_+%` (Devout of Gruthkul)
  lengthens the monster's swings, and its attack or cast speed stats are sent again on its Stats component without
  marking caster entities non-pathing (verified live on spell-attack bosses).
  Gateway coverage only; whether the client's swing animation follows those stats is not checked with the real client.
  Code: `Modules/Core/Game/Monster/Monsters.cs` (`MonsterSwingSeconds`, `SendAttackerSlows`), `MonsterMods.cs`.
  Docs: [11](../docs/protocol/11-skills.md) §6, [Polytheist](../docs/game/polytheist.md).
- Monster walk speed on the server includes the client's per-monster speed roll: Actor setup draws a uniform percent
  in the MonsterVarieties row's range (the Goatmen ±5 %, the 7.60–8.40 band measured live for a base of 8; most rows
  none) from a TinyMT32 state keyed by the object id and its type, and the walk estimate, swing range and contact
  checks use that speed; equal bounds retain their fixed percent rather than defaulting to zero.
  The range, the generator and the key order come from the decompile and pass the tests; whether the key's type word
  is the 0x2bb type hash, and so whether the exact value matches the client's, is not checked live yet
  (`scripts/re/frida/trace-movement.js` prints each monster's seed words, range and multiplier).
  Code: `MonsterSpeedRoll.cs`, `AnimationVariantSelector.cs`, `MonsterCatalog.cs`, Gateway (`SpawnMonster`).
  Docs: [07](../docs/protocol/07-latency-visibility-movement.md) §5 ("Monsters on the client").
- Monster mods' accuracy (of the Marksman, of Precision): the monster's accuracy is raised in its swing, but only the
  tests check it; live, the player was never evaded.
  Code: `MonsterMods.cs`.
  Docs: [14](../docs/protocol/14-monster-packs.md) §5.
- of Arcane Energy: a rare's emptied shield sets off its nova (damage, stun, knockback). Life loss and knockback
  were seen in the client (3.29.3d); the stun, the nova's visual and the push from the nova's centre were not.
  Code: `MonsterArcaneNova.cs`.
- Monster summoning skills: a monster whose skill brings monsters (the stat set's `alternate_minion`, a
  SummonedSpecificMonsters row; the Labyrinth's Immolator) uses it within its aggro range, at the skill's cast time and
  cooldown, while fewer than five of its monsters live (our cap); at the action's contact its
  `number_of_monsters_to_summon` appear `summon_specific_monsters_in_front_offset` ahead of it, towards the player,
  hostile, giving no experience or items when the skill says so, and not kept in the instance; the summoner plays its
  actor's `SpellAreaOfEffect` clip (0x1d1), as the skill's own action plays nothing on the client.
  Built for the Crematorium trial: its Immolators' skeletons checked live (2026-11-01), their opening being checked.
  A dead minion costs its summoner the life its `remove_parent_life_on_death_permyriad` names, which can kill it.
  A summoner that cannot be damaged pays nothing. Neither rule has been checked on the client.
  Code: `SkillCatalog.MonsterSummon`, `Modules/Core/Game/Monster/Monsters.cs` (`MonsterSummon`),
  `Modules/Core/Game/Monster/MonsterSummons.cs` (`TickMonsterLifeShares`), Gateway.
  Docs: [labyrinth-trials](../docs/game/labyrinth-trials.md) ("Monsters").
- Monster flee: a player hit with a chance to cause monsters to flee (Surfcaster's small nodes, Chance to Flee Support)
  makes a living monster walk to a floor cell 5 m away from the player and not attack until that walk ends.
  Magic monsters avoid half of the flees and rare and unique ones all, through their rarity's own mods.
  Only the Gateway tests check it; the distance and the action the real server walks it with are not verified.
  Code: `MonsterFlee.cs`, `MonsterAilments.cs`, `Modules/Core/Game/Monster/Monsters.cs`.
  Docs: [11](../docs/protocol/11-skills.md) §6, [Surfcaster](../docs/game/surfcaster.md).
- Esh's expanding Shock Nova releases one larger nova on each of five cast contacts; its base radius is assumed.

- Boss and encounter presentation: the Brine King's and Doedre's/Trinity's player-stat debuffs publish at once; a
  player who joins a Grand Arena (or an Abberath, Garukhan/Kira, Vilenta, Adus/Basilisk or early-act arena) is sent
  the doors and their state instead of being stopped by a barrier they never received; a strongbox whose guard spawn
  fails still drops; a released Essence monolith leaves no origin record; league encounters are placed only in cells
  reachable from the arrival; barrels, pots and urns break when a projectile lands or a swing reaches them.
  Code: `BrineKing.cs`, `CampaignBossHelpers.cs`, `MapStrongboxes.cs`, `EssenceEncased.cs`, `MonsterPacks.cs`,
  `CampaignChests.cs`.
- Boss/kit targeting against minions and Purity sentinels: boss/kit monsters select executable kit attacks and consume
  cooldowns when targeting a minion or companion (`GolemEnemyOrderLocked`/`CompanionEnemyOrderLocked`); `MinionTactics`
  enforces `CannotBeTauntedWhenTauntedMs`; untaunted Purity sentinels do not permanently lock aggro on unique bosses.
  Checked live on 3.29.3d (`d68d54dcdc`, 2026-12-25: Brutus kit vs skeletons, Sentinel of Purity `SentinelHolySlam`,
  clean aggro handoff back to player; taunt-cooldown expiry edge verified by code/metadata audit).
  Code: `GolemDamage.cs`, `Luminary.cs`, `MinionTactics.cs`.
- Burtok hits put on Bone Roil, Grasping Vines rares put on Thorned Vines; the client shows both icons.

- Asphyxia and the Avatar of the Tempest gain a Power charge per quarter of life lost and cast faster (headless checks;
  no charge icon seen on the client).
- Benevolent rares give allies within 50 five seconds of damage immunity every six seconds (the pulsing glow seen on
  3.29.3d; the immunity not tried there).
- A Marceus statue (The Marketplace's or a map's), the Emperor Radiant statue or a Perandus guard under Tempest Shield
  lashes back with lightning on a block (headless only).
- A shared monster shot hits a Dark Effigy or observed ally as in solo play on the launch paths that share a party's
  shot; other party launches may still hit them once per player (not checked with the client).

## Not working yet

- Area monsters: pack counts (except The Blood Aqueduct's, scaled 3.2x to an official capture's ~605 monsters; map
  density calibrated to official Dunes runs) and rare mod counts are our own numbers; magic/rare pack chances are
  calibrated from official map monster counts (maps: 12% magic, 10% rare before Atlas increases);
  Act 1 Twilight Strand caps new populations at a provisional 45 including Hillock and the tutorial zombie, with
  scattered packs kept Normal rarity only (Hillock is the sole non-normal monster).
  The reference capture misses its opening, so this is calibration rather than a verified official total;
  13 monster mods are not supported and do not roll ([14](../docs/protocol/14-monster-packs.md) §5);
  Drowned ignore their ground types; how near the player must come before an emerge monster rises is our choice;
  a layout that gives an area no boss room point stands its unique boss at the walk map's deepest cell from the
  entrance, so a new (area, seed) has its boss; the room points themselves are still what `-Walkmaps` captures
  ([14](../docs/protocol/14-monster-packs.md) §4).
  Not placed: Marceus the Defaced (a tile's statue spawner), The Solaris Temple Level 2's three Banners (a room the
  layouts never place) and Thistlesage (no room names his pack) ([14](../docs/protocol/14-monster-packs.md) §3).
