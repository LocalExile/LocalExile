# Status: Quests

Part of [Status](../Status.md); what to build next in this area is in
[roadmap/quests.md](../roadmap/quests.md).

## Works (verified with the real client)

- Quests: a1q1: new characters
  start on The Twilight Strand's beach and log in there until they reach a town;
  coming within 60 cells of Hillock sets `a1q1-SeenHillock` ("Kill Hillock");
  Hillock has the boss life bar at the top of the screen once he aggroes (StateMachine `boss_life_bar`, 0x2bc), unique
  life (311 at level 1) and a second stage: at half life he pulls out his sword (ZombieBossExtract, Transitionable → 2)
  and heals at its extracted contact (~750 ms), with separate 3 s recovery (only the Uber variant also summons
  zombies then, poewiki Hillock); the force wall stands across the
  way to the gate until he dies, and the server closes the way on its own walk map too (`QuestBarriers`), so its
  position estimate stops where the client stops; his death levels the character to 2, removes the wall, transitions
  the Doorman (`Metadata/NPC/Act1/Doorman`, state 1 → 3) and creates the gate
  into Lioneye's Watch (the Gateway checks the flag too); Portal Scrolls do nothing on the Strand (its area mod
  MapNoPortals); no Resurrect in Town before a town.
  Code: `Act1.cs`, `BossFights.cs`, `QuestBarriers` (QuestObjects module), `Rules.AreaModCatalog.cs` (Portals module).
  Docs: [12](../docs/protocol/12-quests.md) §5–6.
- a1q4 "Breaking Some Eggs" in The Mud Flats (played through live, seed 1): the three Rhoa Nests stand at the captured
  tile records and each drops its glyph once per character in the instance while the character still needs it.
  Picking a glyph up sets `a1q4-KnowsAboutGlyphs` and `a1q4-HaveGlyphN`; coming near the Glyph Wall sets
  `a1q4-SeenGlyphWall`.
  Using the wall with all three glyphs takes them, sets `a1q4-PlacedGlyphs` and plays the wall's transition (0x2bc to
  Transitionable).
  The client's invisible wall then opens, and the exit into The Submerged Passage appears; until then the server's
  walk estimate stops at the same invisible wall as the client.
  Progress is in the save: after a server restart the wall stays done and the passage open.
  Tarkleigh's "Glyph Reward" offers the six skill gems and sets `a1q4-QuestRewardTaken`.
  Needs the area's `-Walkmaps` capture (`1_1_3_seed<seed>.objects.json`).
  Code: `GlyphQuest.cs`, the QuestObjects module, `Act1.cs`.
  Docs: [12](../docs/protocol/12-quests.md) §1–4.
- a1q5 "Mercy Mission" (played through live, The Tidal Island seed 1): Nessa gives the quest and Bestel his clue
  through their own NPCTalk rows, and the quest tracker follows the flags.
  Hailrake stands at the shipwreck's `mapboss` (the medicine_boat room's captured placement) and drops the Medicine
  Chest, unless Nessa has it, the character carries one or one lies on the instance's ground.
  `a1q5-HaveMedicineChest` follows the carried chest; Nessa's "The Medicine Chest" takes it with
  `a1q5-NessaCongratulated` in one save, and a chest found after that is taken away.
  Needs the area's `-Walkmaps` captures (seed 1 has them): without them Hailrake is not placed.
  Her two rewards give a normal flask (item level 4) and a support gem of the class, once each.
  Progress survives relogs and server restarts.
  Hailrake's drop is a rule of the engine's table, the chest's flags and hand-in its `.it` Quest component's.
  Code: `MercyMission.cs`, `Act1.cs`, `QuestItems.cs`, `QuestRewardCatalog.cs`.
  Docs: [12](../docs/protocol/12-quests.md) §7.
- The Dweller's death brings the boat in his arena; it leads to The Submerged Passage's end, by the way to The Ledge.
- Surviving Cruel Labyrinth essences return in the next [trial](../docs/game/labyrinth-trials.md).

## Partly working

- The quest engine and all of Act 1 on it, checked by the Act 1 oracle and not yet played with the client on the
  modules (a1q1, a1q4 and a1q5 under "Works" were played before they moved onto it; the other Act 1 quests below were
  played on the engine before the game moved into modules): flags per character in the save, one declarative table per
  quest, one file per act (`Modules/Core/World/QuestObjects/Acts/Act1.cs` …, registered by the QuestObjects module and
  run only for the leagues that list it; [campaign quests](../docs/game/campaign-quests.md) "Adding a quest"),
  `/quest_flag`.
  Kills, sightings, room objects come near, exits, cleared areas, quest chests, room NPCs, NPCs that turn into
  monsters, second forms and mirrored blockers are rules; quest items (their `.it` Quest flags: held, picked up,
  handed in, removed, used), dialogue flags and scripts (including `NPCTalk` league quest flags for `hideout1`,
  `delve2`, and `bestiary2`), session flags and the rewards come from the client's data.
  Quest chest and Rhoa Nest markers disappear for the character once their item is collected or handed in.
  Quest passive points (QuestStaticRewards) are counted from the flags into the tree's `extra_skill_points` and stay
  after a relog; refund points are credited once (the Book of Regrets: 54 → 56); QuestStaticRewards' stats are stat
  sources. `QuestSimulator` plays an act's events through the engine; no test runs it since the Gateway tests were wiped.
  What existing saves see: a character with `a10q3-SeenBoss` but without `EndGameAvailable` earned no longer has the
  Act 10 −30% resistance penalty (it follows `EndGameAvailable`, QuestStaticRewards 39); a second copy of a quest book
  (from `/item`) is used up without its points once the first was used; a quest item lying on the ground after its
  quest is done with it (a Medicine Chest after Nessa has one) goes when clicked instead of being picked up.
  Code: Gateway `Quest/` (`Quests.cs`, `QuestItems.cs`, `QuestStaticRewards.cs`, `QuestStates.cs`, `QuestSimulator.cs`),
  Game `World/Quest/`, the QuestObjects module.
  Docs: [12](../docs/protocol/12-quests.md) §5, [campaign quests](../docs/game/campaign-quests.md).
- a1q8 "A Dirty Job" and a1q7 "The Dweller of the Deep":
  Kadavrus and the Dweller spawn at `mapboss`; seeing and killing them set their flags; the last of The Fetid Pool's 96
  monsters sets `a1q8-Cleared`. Tarkleigh's rows, then his book rewards (offers 5, 6, which opened nothing before) are
  claimed; using the Book of Regrets gives two refund points, the Book of Skill a passive point (`extra_skill_points` 1).
  Docs: [12](../docs/protocol/12-quests.md) §8.
- a1q2 "The Caged Brute": Brutus spawns in the Warden's
  section (`mapboss2`) with intro and chain-hook dialogue; Piety spawns in her room (`PietyPrison`) and plays her
  monologue on `SeenPietyPrison`; his death creates the exit to Prisoner's Gate, entered; Tarkleigh's reward is claimed.
  The Warden's Chambers door beside him stays sealed until he dies (verified live).
  Docs: [12](../docs/protocol/12-quests.md) §9.
- a1q6 "The Marooned Mariner": Fairgraves stands on his
  ship; "Marooned" gives the quest; the slave girl's chest in The Ship Graveyard Cave drops the Allflame; "Thank You"
  hands it in, plays his combat line (`FairgravesAttacks`) and turns him into the boss, who fights; his death,
  Bestel's book and its passive point follow.
  Docs: [12](../docs/protocol/12-quests.md) §10.
- a1q3 "The Siren's Cadence" and Act 2: Merveil plays her Cavern of Wrath/Anger entry and fight-start dialogue, Merveil,
  the Siren spawns in her arena, her death brings Merveil, the Twisted, whose death sets `a1q3-KilledSeaWitch` and
  creates the exit; the character entered The Southern Forest. Nessa's help and reward are claimed.
  Docs: [12](../docs/protocol/12-quests.md) §9.
- a1q9 "The Way Forward", Act 1: Piety (`PietyBlockage`) and the visual spike walls (`SpikeBlockage`/`SpikeBlockage2`)
  spawn at Prisoner's Gate, seal the pass with her class dialogue on `a1q9-SeenBlockage`/`a1q9-RoadBlocked`, and reopen
  when Act 2 sets `a1q9-RoadOpened`.
  After all of Act 1 the save had every `Act1Complete` flag.
  Docs: [12](../docs/protocol/12-quests.md) §9.
- Acts 2 and 3 (live 2026-10-30, seed 1, on the engine before the modules: the campaign runner on a character started
  with `/quest_preset Act1Complete`; on the modules checked by the oracle and the offline exit audit, not yet with the
  client): a2q11 (Arteri, his emblem, the Thaumetic Seal, Bestel's book), a2q10, a2q6 (Helena climbing up after
  Piety in the Chamber of Sins, Fidelitas, the Strange Device), a2q1–a2q3 (the bandit lords killed, their amulets), a2q4, a2q5 (the crypt's altar,
  Yeena's book), a2q7 (Eramir takes the amulets: a passive point; The Apex), a2q9 (the tree poisoned with the spike and
  the gem), a2q8 (the Ancient Seal, the Dark Altar, the Vaal Oversoul, the pyramid's exit), a3q1–a3q5, a3q8, a3q9,
  a3q11–a3q13 and a3q10 (the Epic Door, Dominus' two forms, Lady Dialla on the tower, the exit to The Aqueduct) ran
  unattended in one pass and ended in Highgate with every flag of `Act2CompleteEramir` and `Act3Complete` and every
  Act 2/3 quest log at "Quest Complete".
  In the Crematorium, Piety retreats at half life through a `PermanentServerEffect` portal (`close.ao`, clip 2, live
  2026-11-27) with `AudioEventDrivenOffPiety`.
  Once the room guards are gone each character can take Tolman's Bracelet.
  Greust unlocks via `a2b-StartNewQuests` (quest items also read `extra_flag2`), `ClarissaTown` gates on
  `a3q1-RescuedGirl` with legacy save recovery, and Docks Fairgraves runs his `Script2` timer/counter death transition.
  The tower legionnaires now precede the miscreations, then Dominus appears at the roof's boss point.
  Multi-item hand-ins take every item in one click (Eramir's amulets, Hargan's busts, Siosa's pages, Fairgraves' plum
  and decanter).
  The Library's candle opens the hidden door for the instance only.
  The two exits the layout disables and a quest gates (The Upper Sceptre of God → The Aqueduct, The Library → The
  Archives) are created (`scripts/re/exits --quests`: `gated` at seed 1 and three other seeds).
  Every quest object, chest and NPC the rules name is placed at seed 1.
  Helena's rescue uses her visible state 2 on the kill and on re-entry; Act 2 town Helena is gated on
  `a2q6-HelenaInTown` (with town-entry recovery for older saves) so Greust offers his reward.
  Sin's first appearance after Innocence advances the paused entrance to state 2, restores at `ArenaMiddle` in fresh
  instances until `a5q6-QuestReceived`, and `SinOssuary` spawns transitioned/visible.
  Driver step files: `scripts/dev/campaign/quests/a2q*.py`, `a3q*.py`.
  Code: `Acts/Act2.cs`, `Acts/Act3.cs` (QuestObjects module).
  Docs: [12](../docs/protocol/12-quests.md) §11–12; [act 2](../docs/game/campaign/act2.md),
  [act 3](../docs/game/campaign/act3.md).
- Acts 4, 5 and 6 (live 2026-10-30, seed 1, on the engine before the modules: a fresh Witch from `/quest_preset
  Act3Complete`, the campaign runner unattended; on the modules checked by the oracle, not yet with the client): a4q2
  (Voll, Deshret's Banner, the seal opens the Mines), a4q6 (Deshret's spirit, the book), a4q3 and a4q4 (Dialla at the
  Rapture, Kaom, Daresso, both Eyes handed in), a4q5 (the Rapture Device, Piety in the Belly (the Abomination's body
  leaves as she turns back) and her talk, the three
  guardians' organs in one click to open the Black Core), a4q1 (Malachai's second form at the second arena's boss point, the withered Dialla opening the Ascent,
  her reward), a5q1a (the Resonator, lever and exit effect follow the summit terrain),
  a5q1b, a5q3, a5q2, a5q4 (the Templar Courts door, Avarius → Innocence, Sin's talk,
  the arena shortcut after Innocence falls in that instance, burnt Oriath's exits to their own versions of the areas), a5q5 (Bannon, Utula), a5q7 (the relic cases, one click) and
  a5q6 (the Ossuary tomb, the Sign in its socket wakes Kitava again on an unfinished return to a fresh rooftop, `/kill` reaches his threshold: `a5q6-CompletedBoss`,
  −30 %; Lilly sails to Lioneye's Watch), then a6q4 (The Twilight Strand cleared), a6q5, a6q3 (Tukohama and the two bridges to his keep), a6q2
  (Shavronne), a6q7 (Abberath, both phases), a6q6 (Ryslatha) and a6q1 (the three Nessas, the Beacon lit, the Black
  Flag, the Brine King; Weylam sails to The Bridge Encampment). It ended in 2_7_town with every flag of `Act4Complete`
  and the act 5/6 completion flags; every area change through an exit, a waypoint or an NPC-script transport. The god
  Sins follow this instance's god kills and restore after re-entry without replaying their entrances.
  `a4q1-KillGuardians` is not set. The Beacon now has both proximity-escorted fuel
  carts, route encounters, staged refuelling and separate ignition/flag use (live 2026-11-06); the escort uses the payload's displayed ring and current rail leg. Encounter counts still need comparison with the original server. The Brine King now has a separate staged controller
   (75/50/25% life gates, flood, tide, storm, defensive stance, minions and boss life bar): all three floods,
   tide buff entry/exit, combat and the post-kill Act 7 transition were verified live 2026-11-06.
   The arena locks its exit until the king dies; Weylam's ship follows each kill, Sin only a character's first.
   A party member can finish while the instance host stays at the entrance or dies; late joins retain valid packets.
  The Belly side doors and the wall to The Harvest open in place with their animation and stay open (when used, after
  Piety's talk); the four arena doors go when their guardian dies. Malachai's
  first form retreats after Piety is cleansed at 75% and 50% life. His second form starts at 92% in the next arena.
  Campaign hearts open at 75%, 50% and 25% life, healing him to 100%, 75% and 50%; his portal returns to Highgate.
  Core's second form uses bounded visual states while logical heart progression continues.
  The Ossuary `PurityBox` triggers a skeleton ambush (with a Rare Bone Husk) and its lever opens the passage.
  `BloodWingBlockingDoor` opens on `a5q2-KilledBoss`; `SlavePenSecurityDoor` opens as an ordinary door.
  `OriathSquareToCourts` `On.Exists` is scoped to `1_5_3`, and `On.Exists` despawns tracked objects live.
  `SinOssuary` replays its entrance animation when `shownBy == transitionedBy` flips live.
  Cato transforms into `BlackguardClericPureBossXed` (MV 1449); `KilledCatoTorchedCourts` fires on phase 2.
  Kitava's Sin rescue activates `1_5_8` waypoint bit 47; `a5ApproachLilly` triggers by proximity.
  `NPCTalk` league-flag NPCs auto-opt in; Lilly unlocks LQF 1163 after `NPCTalk` 950 instead of `a6q4-AreaCleared`.
  `WatchesClear` areas emit live `0x0018` countdown messages at `5..0` monsters remaining.
  `MudFlatsKaruiDoor` and `FortressKaruiDoor` blockers use radius `3` (`object_size - 1`).
  Control Blocks spawns `DestroyedOriathObstructions` after `a5q4-KilledBoss`.
  The Grand Arena reverse arena exits are created at state 2 and usable from area entry.
  Original-game parity is not verified.
  Original-server timing and damage comparison remain pending. Driver: `scripts/dev/campaign/quests/a[456]q*.py`.
  Code: `Acts/Act4.cs`, `Acts/Act5.cs`, `Acts/Act6.cs` (QuestObjects module), Highgate's two Diallas in `NPC/TownNpcs.cs`.
  Docs: [12](../docs/protocol/12-quests.md) §13–15; [act 4](../docs/game/campaign/act4.md),
  [act 5](../docs/game/campaign/act5.md), [act 6](../docs/game/campaign/act6.md).
- The Pantheon: all 12 gods unlock from their boss kills, C→S 0x1ee saves and publishes major/minor choices, every god
  power and upgrade stat evaluates in combat/recovery/flasks, Divine Vessels capture souls into the Map Device when the
  owner is in the map at the boss kill, and Sin's `UnlockPantheonPowerFromItem()` consumes filled vessels and opens the
  panel (not checked live).
  Code: `Modules/Core/Player/Pantheon`, Gateway `Player/PantheonCatalog.cs`, `World/MapDevice.cs`, Core
  `InstancePantheon.cs`.
  Docs: [pantheon](../docs/game/campaign/pantheon.md).
- Acts 7–10 and the Epilogue (live 2026-10-31, seed 1, on the engine before the modules: one Witch from
  `/quest_preset E3StartOfAct7`, the runner unattended per act, no `/goto`; on the modules checked by the oracle and
  the offline exit audit; the Reverie device and Arakaali entry checked in the client): a7q5, a7q2
  (Maligaro's Map, the Reverie Device's native inventory and six consumable portals into one Sanctum instance with
  return to the same device; Maligaro's venom), a7q3 (Silk's Obsidian Key, the Sins barrier, the passage into
  The Den), a7q1 (Greust), a7q8, a7q9, a7q7 (seven scattered Fireflies, unopened chests remain targetable; native
  pickup checked; Yeena burns the webs), a7q6, a7q4 (Arakaali's entrance lands inside the arena, the bridge into
  Act 8); a8q1, a8q5, a8q4, a8q6, a8q7 (the legion's multi-kill), a8q3 and a8q2 (both orbs at the fight starter,
  Sin arrives after both Solaris and Lunaris fall, the bridge exit into Act 9); a9q3 (the mummy event),
  a9q5 (the Bottled Storm carried to the
  barrier, Shakari retreats at 65% life and resumes in her second arena, and the last Oasis gate is the checkpoint),
  a9q4, a9q2 (the feather to Irasha), a9q1
  (both ingredients in one click, the membrane, the three spirit gauntlets, the Trinity, Lilly's voyage); a10q1 (Plaguewing comes near Bannon), a10q6, a10q4, a10q5, a10q2
  (Bannon becomes Innocence: Oriath Docks' two stages; the Chambers shortcut waits for the instance's kill), a10q3 (the horns, Kitava's scripted end: `EndGameAvailable`
  earned, −60% with Act 5's, before him −30%; Sin's portal) and A11q0 (Lilly sails). Both routes arrive at
  Karui Shores' shore entrance. Every act
  7–10 quest done with every act 7–10 flag of `EpilogueAtlasDemo`, 24 quest passive points and 20 refund points.
  The exits the layouts disable and a quest gates (The Ashen Fields' way north, The Harbour Bridge's into Act 9, Sin's
  portal home) are created (`scripts/re/exits --quests`: `gated` at seed 1 and three other seeds); burnt Oriath's
  exits keep Act 10's destinations where Act 5's rules name Act 5's (`AreaTransitionCatalog.SameAct`). Before Kitava
  the Epilogue stays shut (`EndGameAvailable` is sent only in a hideout and the maps until earned:
  `Quests.EndgameOnly`). Every quest object, chest and NPC the rules name is placed at seed 1 but The Crossroads'
  BanditBlock (its sight is optional).
  Driver step files `scripts/dev/campaign/quests/a7q*.py` … `a10q*.py`, `A11q0.py`, `a10q3a11.py`.
  Code: `Acts/Act7.cs` … `Acts/Act11.cs` (QuestObjects module), `NPC/TownNpcs.cs`, `CharacterVoiceLines.cs`.
  Act 6–10 quest/NPC fixes cover dual Shavronne/Brutus kill, Karui blockers, prerequisite-free Strand clear, all four
  Ralakesh avatars, Nessa/Yeena post-kill NPCs, Tolman/Kira kills, and Bannon town gating (not checked live).
  Act 6–9 boss scenes stage Sin arrivals, spectral deaths, Shavronne/Arakaali intros and bridges, and gated exits.
  Docs: [12](../docs/protocol/12-quests.md) §16–19; [act 7](../docs/game/campaign/act7.md) …
  [act 10](../docs/game/campaign/act10.md).
- Act 11 endgame storylines (verified live in 3.29.3d): `a11q1` ("A Call to Arms") Karui Shores Helena/Kirac dialogue
  and War Room Map Device progression without bypassing flags, `kirac_atlas` / Envoy encounters, `maven_atlas` and
  `maven_boss` real witnessing and Crucible flow, `tangle` and `cleansing_fire` Eldritch influence, Altars, and 28-map
  trackers, `ThreadsOfTheOriginator` and `Colourful Roses` Zana/Eagon Memory Tears, Astrolabes, Memory Vaults, 3.29
  Atlas Anomalies, all nine Atlas Books of Skill, and Merciless/Eternal Labyrinth (`labyrinth_a11`).
  Map Labyrinth trials drop an Offering at the end plaque. Both exits return to the original map instance.
  Code: `Modules/Core/World/Atlas/`, `Modules/Core/World/QuestObjects/Acts/Act11.cs`, `NpcScripts.cs`.
  Docs: [21](../docs/protocol/21-hideouts.md).

- New characters pick up their class weapon, talk to the dying exile and kill the biting zombie for their skill gem.
  Their first arrival starts lying down, facing the room's fitted start direction, and the first click plays getup
  in place. The introduction is saved once and does not reset progressed characters.
  Other players in the instance see the character standing throughout.
  Logging back in to the same Strand instance finds the class weapon where it lay; it is not put down a second time.
  A first click on an object gets the character up the same way, instead of walking to it.
  That follows the client's own server code and has not been checked in the client yet.
  A Gateway regression covers the get-up echo and retry, both room-angle formulas and the wake-up bytes alongside
  Vaal soul budgets, including soul-only Actor payloads and progressed characters.
  The support gem comes from its chest, which requires the player to walk into range.
  Placements use captured room data and gem claims are saved once; existing characters keep their items and progress.
  The complete Witch weapon, zombie/gem and chest/support-gem sequence was checked live.
  The exile remembers his weapon prompt and uses the matching short or long dialogue before the bite.
  Combat starts when the 3.1-second bite finishes, without the former frozen wait.
  Closing the armed dialogue starts the bite immediately and retains only its 3.1-second animation before combat.
  Closing the unarmed weapon prompt does not trigger it.
  The corrected sequence was checked with an already-equipped Duelist and a Witch who equipped after the prompt.
  Fresh Duelist and Witch client checks confirmed the corrected lying direction and getup action.
  Skipped long and short speech started the bite within 0.07 seconds of closing, then combat after about 3.1 seconds.
  The combat zombie moved and animated its attacks, and the Duelist claimed Double Strike.
  Ground pickups now honour the client's `auto_equip` flag (`0x0008`), `TalkToWoundedExile` checks the active weapon
  set, `C→S 0x020a` handles tutorial completion, "Skip All Tutorials", Options → "Disable Tutorials" (row 17 sets all
  tutorial completion flags + `TutorialPanelHideArticlePopups`), and "Hide Popups" (row 77), and `Tutorial_Blocker_1`/`2`
  block the beach and support-chest segments while tutorials are active (with `force_wall.ao` hull server barriers).
  Each Strand wall dissolves and releases its client collision when its quest flag is set.
  See [opening encounter](../docs/protocol/12-quests.md#opening-encounter-2026-10-25).
- Quest exits with a Transitionable (Merveil's exit, the arena doors) open without their animation (plain
  AreaTransition), and the arena doors are not created at all.
- In Act 2, solo and party players talk to a bandit leader to open the native Help or Kill vote (S→C 0xbe / C→S 0xbd),
  tracking in-area voters and out-of-area party members (`WaitingToEnterArea`) until all eligible voters answer.
  Direct and area hits leave the dialogue leader available until the instance starts a fight.
  Kraityn's camp waits for dialogue before combat and roadside tents release one to three bandits in sequence.
  An allied leader accepts both rivals' amulets for the reward, then offers the Apex; killing all three leads to Eramir.
  Bandit respec uses the Book of Reform recipe (20 Regrets + amulet) and right-click flag, stat and passive swap.
  `/passives` names the current bandit choice.
- Characters whose activated waypoints carry a quest flag as an access flag (a1q1's Hillock for the Coast) skip that
  flag's world changes: with OfflineWitch, The Twilight Strand's wall was not created and its gate stood open.
- Merveil's Caverns Trick Chests (`AmarissaTrickChest` in `1_1_11_1`, `AmbrosiaTrickChest` in `1_1_11_2`) spawn in
  their chambers, open with loot and ambush with risen targetable Amarissa/Ambrosia plus Slimy Bloodsuckers
  (not checked live). Code: `Rules.TrickChests.cs`, `Act1.cs`.
- Player character voice lines (`CharacterAudioEvents`): area entry (`Visited-*`, `FirstEntry_NPCTextAudioKey`,
  `WashedUp`, Act 4 mines, Atlas), boss kills (including `ZombieBite`), lore reactions and NPC meets (not checked live).
  Docs: [12](../docs/protocol/12-quests.md).

- Co-op kills: `KilledAll`, `Cleared`, `FreedBy` and the Voidstone are granted to every player in the instance, not
  only to the one that landed the last hit, so a teammate standing on the Harbour Bridge can enter the Blood
  Aqueduct; a room NPC a death frees stays freed after a relog (`KilledVarieties` is saved with the character); a
  quest item's ground drop is private to the character it dropped for and cannot be picked up by another.
  Code: `SharedKills.cs`, `QuestEngine.cs`, `CharacterSaves`.
- Act 5's Cathedral Rooftop: the flame wall is created from an `ObjectRule` (it has no `Transitionable`, so it goes
  when `a5q6-SeenItem` arrives) and the rooftop exit stands only with that flag. Code: `Act5.cs`.

- Acts 1, 4 and 5 have personal scripted exits, including the Strand gate. Vaal Vessels keep their ID on reload.
  See [Act 4 bosses](../docs/game/campaign/act4.md).
- Campaign league intros and trackers: Expedition (`2_6_2`, `LQF 1096`, Gwennen voices), Delve/Incursion/Betrayal
  `0x015f` trackers and flag cleanup, and Mercenary (`1575`), Sanctum (`416`), Harvest (`1027`), Blight (`2062`).
  Betrayal maps send the full `0x015f` entry set (overall line plus per-division lines 1..4) on zone enter and
  `BetrayalMissionReceivedN` (`done`/`total`) progress updates across all scheduled divisions, deferring
  `JunMission-FinishedAllEncounters` until every division completes (live pending).
  Code: `MissionTrackers.cs`, `ExpeditionEncounter.cs`, `DelveSulphite.cs`, `IncursionEncounter.cs`,
  `BetrayalEncounter.cs`.

## Not working yet

Nothing yet.
