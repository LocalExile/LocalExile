# Status: Experience and the passive tree

Part of [Status](../Status.md); what to build next in this area is in
[roadmap/progression.md](../roadmap/progression.md).

## Works (verified with the real client)

- Experience and levels from kills, with the level penalty, party share (including direct and projectile shattered
  kills) and unpenalised 10% socketed gem XP carry.
  Docs: [15](../docs/protocol/15-progression.md) §1.
- Passive Skill Tree: allocation, refunds, Orbs of Regret, Books of Skill, Regrets, Books of Reform (bandit respec)
  and one-off free resets (0x33 bit 0 and C→S 0x38); paused Predictive clients receive stat/skill deltas on Apply.
  Docs: [15](../docs/protocol/15-progression.md) §2.
- Mana- and Life-as-extra Energy Shield scale from base pools with additive increased% matching client 3.29.3c.
- Passive masteries, with Block, Fire and Wand Mastery effects. Docs: [15](../docs/protocol/15-progression.md) §2.
  Attack Mastery's attack speed per enemy in close range counts living hostile enemies within 20 cells.
- Notables Mark the Prey, Concussive Force, Snowforged and Storm Weaver, Wildwood Blessing's Barkskin and Bitter
  Lash's main-hand Cruelty (#2436).
- A passive node's conditional stats (`..._while_dual_wielding`, `..._if_..._recently`) count only while their
  condition holds, on the same conditions items use, and an attack's hit and its damaging ailments take the tree's
  "with &lt;weapon type&gt;" rows (mace, axe, sword, claw, dagger, staff, wand). Resolute Technique (hits cannot be
  evaded, never crit) and Precise Technique (40% more Attack Damage above Maximum Life Accuracy, never crit) also work,
  as does the "critical strikes do not deal extra Damage" part of Elemental Overload and Perfect Agony. Unwavering
  Stance (cannot evade, cannot be stunned) and Arrow Dancing (evasion doubled against projectile attacks, 25% less
  against melee attacks) change the rating an enemy attack rolls against. Magebane removes Dexterity's inherent evasion
  bonus and grants 1% spell suppression per 15 Dexterity; Pain Attunement grants 30% more Spell Damage on low life.
  Elemental Overload's window grants 40% more Elemental Damage with hits and ailments, its critical strikes deal no
  extra Damage and its ailments are never from critical strikes; the skill-icon diamond is sent and expires with the
  window. Perfect Agony makes the ailment DoT multiplier the critical strike multiplier and only critical strikes
  inflict ailments (damaging and non-damaging); with Elemental Overload no hit inflicts one. Lethe Shade doubles the
  duration of ailments on you (reflected ones excepted) and halves DoT taken for a second after a damaging ailment
  starts. Vaal Pact makes melee life leech instant and blocks life recovery other than leech.
  Docs: [15](../docs/protocol/15-progression.md) §2.
- Passive tree jewel sockets, percentage attribute mods, The Adorned and Split Personality's allocated paths,
  including nested clusters (tree art check pending).
  Docs: [15](../docs/protocol/15-progression.md) §2a, [unique jewels](../docs/game/unique-jewels.md).
  Local mod support: the PassiveJewels1 (inventory 23) width follows appended `PassiveJewelSlots` rows (up to 255),
  and `PassiveTree` reads `PassiveJewelSlots` from `client.db`.
- Cluster jewels: a new one has its theme, passive count and sockets, its small passives grant the theme and its
  notables roll for it; the seven single-keystone smalls' keystones, nesting (including smaller clusters in larger
  sockets), unidentified/empty-jewel refusal, block bases, refund-point sync, Refund Subtree on removal (a refund
  point per allocated socket or keystone), the client's layout, the five-jewel vendor recipe and the radius rules
  (radius jewels allowed but inert in cluster sockets). A single cluster socket or keystone refund costs a refund point
  or its gold, and a socket holding a jewel is refused (not checked live).
  Small-passive stats and notable IDs with punctuation are recognized.
  A jewel nested in another cluster jewel keeps its passives on relog.
  A medium cluster jewel in an outer large socket opens its small socket for ordinary and small cluster jewels.
  Docs: [cluster jewels](../docs/game/cluster-jewels.md).
- Timeless jewel items, alternate nodes and Devotion mods, including shield defences and channelled hits.
  Divine Orbs reroll Brutal Restraint's seed and conqueror while retaining the Maraketh tree.
  See [timeless jewels](../docs/game/timeless-jewels.md).
- Radius unique jewels: 42 implemented (including Thread of Hope donut mod, Variable/Massive variants, legacy save
  migration, unallocated-node transforms for Unnatural Instinct and the scaling/conversion jewels, and jewel-allocated
  nodes in the radius pipeline) and 33 threshold rows with skill consumers; unique-jewel limits are enforced when
  socketing, loading saves and importing builds. Native tooltip and ally checks remain.
  Passives a Timeless Jewel conquered can still be allocated through Leap, Thread of Hope or Impossible Escape.
  Docs: [radius jewels](../docs/game/radius-jewels.md), [list](../docs/game/radius-jewel-list.md).
- Impossible Escape and Rational Doctrine. Docs: [radius jewels](../docs/game/radius-jewels.md),
  [13](../docs/protocol/13-items.md), "What some flasks and Rational Doctrine make".
- Watcher's Eye, Bound By Destiny, Sublime Vision, The Balance of Terror and Megalomaniac items; their drops and
  conditional consumers are partial. Replica Pure Talent's seven class rewards, Hungry Abyss's chaos life leech,
  The Anima Stone's golem limit and Lord of Steel's impale/Call of Steel rows are implemented; the remaining
  conditional jewels are listed in the unique-jewels catalogue. Docs: [unique jewels](../docs/game/unique-jewels.md).
- Ordinary ascendancy selection, point awards, allocations, paid refunds (refund points or gold) and saves; changing
  class at the Altar once no main ascendancy node is allocated.
  Classless rows from merged client data do not appear as character ascendancy choices.
  Docs: [ascendancies](../docs/game/ascendancies.md).
- Phrecia ascendancy selection through the native Labyrinth selector in a league listing the mod: its names, art and
  combined passive graph are presented before the choice, C→S 0x39 saves the Phrecia identity, and tree, points and
  saves follow it (checked live 2026-12-16: Phrecia league selector, Altar after Izaro, Gambler chosen, legal 8-point
  build allocated and stats read; LECE served the combined graph read-only).
  Docs: [Phrecia modules](../docs/game/phrecia-modules.md), [ascendancies](../docs/game/ascendancies.md).
- Descendancy (the Bloodline and Wildwood classes) and the Wildwood Primalist's nodes; the charm modifiers chain
  projectiles off terrain, add physical damage after a recent critical strike and explode bleeding kills (phasing on
  kill waits for the client to be told it phases); `azmeri_primalist_wisps_found_+%` scales Primal Wisp yields in the
  Viridian Wildwood ([wildwood](../docs/game/wildwood.md)). Docs: [15](../docs/protocol/15-progression.md) §2,
  [16](../docs/protocol/16-waypoints.md) §3, [05](../docs/protocol/05-inventories-and-ui.md).
- Elementalist (5/8 nodes: Shaper of Flames, Shaper of Winter, Shaper of Storms, Mastermind of Discord, Liege of the
  Primordial, plus Bastion of Elements / Primal Aegis). Docs: [20](../docs/protocol/20-damage.md) §3.
- Antiquarian. Docs: [Antiquarian](../docs/game/antiquarian.md).
- Juggernaut. Docs: [Juggernaut](../docs/game/juggernaut.md).
- Slayer (including Impact's melee range; Brutal Fervour scales the per-instance leech cap via
  `maximum_life_leech_amount_per_leech_+%`). Docs: [Slayer](../docs/game/slayer.md).
- Gambler. Docs: [Gambler](../docs/game/gambler.md).

## Partly working

- League unlocks sync Player +0x1e8, AwardDisplay (0x01d5), and 0x0018 book/remaining notices (live check pending).
- Atlas cluster jewel support (mod-supplied tables, themes, marker stat and also-grant mappings) is wired
  (live PoE 3.29.3d cluster ring allocation, atomic subtree refund, and relog verified; standalone mod owns content).
  Docs: [cluster jewels](../docs/game/cluster-jewels.md).

- Missing passive nodes refund on load when both graph and table agree. Incomplete Atlas presets stay protected.

- All 27 timeless keystone rows (23 Legion, 4 Abyss) and all 4 Reclaimed Malevolence notables have consumers.
  Legacy creation and unmapped cluster cells await in-game checks.

- Hidden Potential counts qualified magic gear in offline checks. [Unique jewels](../roadmap/unique-jewels.md)
- Labyrinth boot enchants (conditional 4 s kill/hit/crit windows) and belt taunt area-damage reduction enchant
  (live client verification pending).
- Achievements and League Challenges (S→C 0x124–0x127, C→S 0x123): tracks permanent set 2 and active league sets 79/80.
  Progress persists account-wide, syncs packed bitsets on entry, and emits completion and milestone notices (offline).
- Cluster Jewel notables (checked offline, not live): Overlord mace/sceptre/staff Fortify, Supercharge non-crit
  Lightning luck, Titanic Swings 2H melee global Area Damage, Unwaveringly Evil chaos stun immunity, Vicious Skewering
  bleed-impale scaling, Mob Mentality warcry charges, Holy Word / Fiery Aegis Hallowing Flame, Smoking Remains smoke
  clouds, bow AoE, attribute-scaled Cold damage, flask/burning/max-charge condition aliases, Overwhelming Malice
  Unholy Might on crit, Master of Fear / Doedre's Apathy Unnerve on cursed enemies, Touch of Cruelty Chaos spell
  Hinder, Stormrider Power Charge on shocking chilled enemies, Disease Vector poison no-regen, Arcane Pyrotechnics
  Arcane Surge on trap/mine triggers, and Cover in Ash on hit.
- Dual Wielding Mastery's different-weapon-types damage. Hollow Palm Technique satisfies dual-wielding passive
  conditions and alternates unarmed main/off hands (Ambidexterity and Smite checked live).
  Docs: [20](../docs/protocol/20-damage.md) §2b.
- Passive mastery effects on defences, attributes and equipment: slot increases (helmet ES, gloves and boots armour,
  body evasion), the all-equipment and socket conditions, per-mastery attributes, six Life masteries, the full-life
  threshold, per-dagger suppression and the shield, claw and dual-wield effects.
  Staff Mastery can recover life from blocked attacks while wielding the staff; Charge Mastery blocks nearby enemy
  charge gain (`Charges6`), and Mine/Trap Masteries make placed mines and traps invulnerable (`Mine5`, `Trap6`).
  Not checked live: the socket, ring and amulet conditions, Claw2, Leech2 and Reservation2.
- Hierophant (8/8 nodes; Brand damage, Sign of Purpose recall and activation from 75% attached duration).
  Docs: [Hierophant](../docs/game/hierophant.md).
- Ordinary ascendancy notables (checked offline, not live): Assassin Mistwalker and Toxic Delivery; Deadeye Focal Point,
  Far Shot, Endless Munitions and Occupying Force; Inquisitor Instruments of Zeal; Chieftain Ngamahu, Flame's Advance;
  Occultist Vile Bastion and Unhallowed Rite; Elementalist Liege of the Primordial; Gladiator More Than Skill; Guardian
  Marshal of Divinity; Saboteur Pyromaniac, Demolitions Specialist and Bomb Specialist.
- Ascendancy notables read through the generic stat handlers (not checked in game): Trickster Soul Drinker,
  Necromancer Bone Barrier, Reliquarian The Sacred Chalice and Fidelitas' Spike, and the Ascendant's Pathfinder,
  Slayer and Trickster options.
- A descendancy node's gold refund (1x a node's gold; statically traced in the client, not checked live).
- Scion's Reliquarian options: Elevore's Life on suppressing spell damage, Ahn's Might's accuracy, Polaric
  Devastation's Ash and Frost, Al Dhih's 4-second warcry cooldown (the client's too) and Vaal Caress's Onslaught on
  using a Vaal skill (checked live); Gloomfang's chaos after a chain (through the hit's chaos modifiers) checked
  offline, not live.
- Main-tree keystones The Agnostic, Solipsism, Runebinder (-1 maximum summoned totems), Ghost Dance and Divine Shield
  (not checked live). Docs: [15](../docs/protocol/15-progression.md) §2.
- Berserker's Defy Pain: Defiance for 10 seconds on losing Life to an enemy hit (at most once per 0.3 s),
  each gaining 3% of missing Life before an enemy hit, all lost at 10.
- Blight oil anointing (not checked live): passive allocation from equipped Amulets, Blight Uniques, Stranglegrasp
  (up to 4 distinct anoints), Cowl helmets (2), and `local_can_be_anointed` items (`mod_granted_passive_hash*`,
  deduplicated against allocated tree nodes and reflecting tattooed notables), plus oil crafting for Amulets/Blight
  Uniques, Rings, and Blighted/Blight-ravaged Maps via Cassia's window (`0x7b` kind `0x28`, `0x00f4`, `0x026b`) and
  the Blight stash tab (`0x026b`), including Tainted and Reflective Oils
  (a Mirrored item that is also Corrupted is refused).
- Behemoth through the `phreciaascendancies` mod. Docs: [Behemoth](../docs/game/behemoth.md).
- Whisperer through the same mod. Docs: [Whisperer](../docs/game/whisperer.md).
- Scavenger's Soul Taker node and the unique Soul Taker: melee attacks remain usable with insufficient Mana (paying
  what Mana is left); Tabula Rasa has no client stats and remains inert.
- Aristocrat (not checked live). Docs: [Aristocrat](../docs/game/aristocrat.md).
- Ancestral Commander (not checked live). Docs: [Ancestral Commander](../docs/game/ancestral-commander.md).
- Paladin (not checked live). Docs: [Paladin](../docs/game/paladin.md).
- Polytheist (not checked live). Docs: [Polytheist](../docs/game/polytheist.md).
- Surfcaster (not checked live). Docs: [Surfcaster](../docs/game/surfcaster.md).
- Blind Prophet, Architect of Chaos, Servant of Arakaali, Wildspeaker, Bog Shaman, Herald, Daughter of Oshabi,
  Puppeteer and Scavenger (not checked live). Docs: [notes](../docs/game/phrecia-remaining-classes.md).
- Phrecia ascendancies: the mod `phreciaascendancies` (LocalExile-Mods), Harbinger, Forest Tracking and family gem levels.
  Docs: [Phrecia modules](../docs/game/phrecia-modules.md), [Harbinger](../docs/game/harbinger.md),
  [ascendancies](../docs/game/ascendancies.md).
- Ruthless experience and passive alternatives. Docs: [league modes](../docs/game/league-modes.md).
- Standard death experience penalty by the area of death: 0% in Acts 1-5 and the Normal Labyrinth, 5% in Acts 6-10
  and the Cruel/Merciless Labyrinth, 10% in map device areas and the Eternal Labyrinth, other areas by their level,
  clamped to the current level's floor (0% in Hardcore, towns, hideouts, and PvP areas).
  Checked live in Acts 1 and 6 and a map, not yet in the Labyrinth.
  Docs: [15](../docs/protocol/15-progression.md) §1.
- Bloodline altars and notables (not checked live): an altar needs a character present at the defeat and keeps its
  unlock in the save; switching is free.
  All 13 Bloodlines' combat notables work (including Chaos, Olroth, Saresh, Velka, Farrul's Will beast-spectre
  presences/modifiers and Breachlord's Cryogenesis); Velka crab-arm/bar UI and Delirious insanity visuals remain.
  Descendancy nodes keep their stats under alternate primary ascendancy families (Chaos checked live under Phrecia).
  Docs: [ascendancies](../docs/game/ascendancies.md).

## Not working yet

- Saving quest progress, quest passive/refund rewards and native Labyrinth/Altar acquisition (#151).
- Tattoos: 93 rows work in the client (0 inert; Hinekora and Kitava Makanga consume curse effect and max leech rate)
  and 7 are partial (the seven Forbidden ascendancy tattoos, whose client use flow is untraced). Replace, tattoo
  persistence across refund/reallocate and the 50-tattoo cap are client-verified (the 51st tattoo is refused). The
  vendor recipe works (three same-tribe tattoos for one weighted random tattoo of that tribe; the weights are not
  live-checked). The offer shows "A random <tribe> Tattoo" and the tattoo is drawn on accept (live 2026-12-09).
  Docs: [tattoos](../docs/game/tattoos.md).
