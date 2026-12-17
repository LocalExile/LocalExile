# Roadmap: Experience and the passive tree

Part of the [Roadmap](../Roadmap.md); what already works in this area is in
[status/progression.md](../status/progression.md).
Items keep the Roadmap's priority groups, and are in rough priority order within each group.

## 3. Gameplay

- Verify removed-node recovery across mod changes with a full inventory and multiple account Atlas presets.

### Character progression: the rest of the Passive Skill Tree

- **Known:** experience, levels, S→C 0x33 and C→S 0x34 (allocate) work ([15](../docs/protocol/15-progression.md)).
- **Known:** gold respec at Bestel (C→S 0x36 / 0x37) and masteries (0x35) work.
- **Known:** refunds with refund points (0x36 flag 0; 0x33's first u16) work;
  Orbs of Regret (right-click, 0x58) add them.
- **Known:** the ordinary tree's 21 large jewel sockets accept ordinary, magic and rare jewels (pane placement,
  save/load, global mods, refund guard); unique jewels use the same path but have no item source yet.
  See [unique-jewels.md](unique-jewels.md) for the 185-entry catalogue and the phased unique-jewel plan.
- **Next:** tattoos: all 100 items, protocol, target/limit rules and interactions are documented in
  [tattoos.md](../docs/game/tattoos.md). The client flow, the plain stats, the nine ailment and avoidance rows,
  the nine skill/minion/flask plain-stat rows, the knockback row, the eleven Honoured rows, the Herald, guard and
  Fortify rows, the corpse-consumption and Hinder rows, all ten Loyalty summons, nine Makanga gates,
  three Journey tattoos, Journey Makanui and Ancestral Bloodlines are client-verified (Hinekora/Kitava Makanga are
  inert): C->S `0x77`, `0x33`'s fifth list, item consumption, relog and Orb of Scouring removal. The
  five `PassiveSkillOverrides.Limit` groups are enforced server-side; Makanui saves its random keystone. The vendor
  recipe works (three same-tribe tattoos for one weighted random tattoo of that tribe; not live-checked). The ten
  Loyalty Leaderships all have consumers (Rage regeneration, travel-skill cooldown speed, the action-speed floor and
  the earlier block/leech/totem stats). The seven event-only Forbidden ascendancy tattoos are applied by the server
  (random class notable saved in `TattooKeystones`, ascendancy-policy stats, `0x33` HASH16) and are partial: the
  client's separate use flow is untraced (a real-client right-click sends no C->S packet). Replace, tattoo
  persistence across refund/reallocate and the 50-tattoo cap are client-verified.
- **Accuracy Mastery:** all five effects currently offered by the target client's Accuracy group are modelled
  for the existing default-attack accuracy roll ([Status](../status/skills-and-combat.md),
  [11](../docs/protocol/11-skills.md) §4–5): Accuracy = Intelligence, +3 per Dexterity instead of +2, +500 / -2 per
  level, 40% more accuracy against Unique Enemies and 50% more against Enemies in Close Range (both at the attack's
  accuracy roll; close range is the constant 20-unit radius).
  Minions' Accuracy equals yours is not offered by that target group and remains unsupported with minion accuracy.
  Gem attacks still need their own accuracy rolls before these target conditions can affect them.
- **Passive masteries:** the defence, attribute and equipment effects work ([Status](../status/progression.md)).
  **Next**, each needs its mechanic first:
  recovery on an event (Flask6, Warcry2, Recovery1, Poison5, Curse6, Staff1, Trap5, Fortify1, ArmourEnergyShield2);
  damage-taken modifiers (EnergyShield2, DamageOverTime4, Fortify6, Fortify3, Curse2, Elemental3, Lightning6);
  chaos damage against ES (EnergyShield5); a "taken damage recently" event (Evasion3); timed regeneration
  (ArmourEvasion4, EvasionEnergyShield6, Recovery3, Recovery5); stationary armour (Armour5); ES recharge timing
  (ArmourEnergyShield4, EvasionEnergyShield4); "defend with armour" (ArmourEnergyShield1, ArmourEvasion1); and the
  offence effects that read the hit's target (Bleeding4, Criticals2/6, Dagger1, Stun3, Lightning2, TwoHand2, Claw3,
  Axe5, Chaos5, Leech3, Dagger4) or a skill family (Banner, Link, Mark, Mine, Trap, Impale, Retaliation, Warcry).
  IDs are PassiveSkillMasteryEffects rows. Totem2 and the Projectile speed effects are in open PRs (#1163, #1151).
- **Known:** pinned ordinary/Phrecia topology is available as
  [read-only analysis artifacts](../docs/dev/passive-graph-data.md), without installing a client graph.
- **Known:** existing Phrecia capabilities and node sources are the mod `phreciaascendancies` in LocalExile-Mods.
  Its league composition is independent of Idols, which are their own mod ([Idols](../docs/game/idols.md)).
  Behemoth now supplies its descriptor and sources with generation-bound shared Rampage/Vaal engines.
  Whisperer supplies its exact descriptor and generic Mana/Recoup/Blind consumers after the actual Behemoth merge.
  **Next:** review and replay Whisperer's reconciled current-main candidate, then adapt the remaining class PRs.
  See [module scope and delivery](../docs/game/phrecia-modules.md).
  Review Harbinger as the dependent #339 layer and reconcile its remaining diff after Whisperer acceptance.
  Complete the remaining recipient/race and Ruthless client matrix within its documented engine boundaries.
  See [Harbinger integration and acceptance](../docs/game/harbinger.md).
- **Known:** command selection, saved identities, separate point awards, paid refunds and ordinary/ascendancy
  graph connectivity now have automated coverage; see [scope and limitations](../docs/game/ascendancies.md).
  Ordinary command selection, refunds, relog and a Gateway restart are verified with a native Duelist/Slayer smoke.
- **Known:** Antiquarian's complete supported node consumers and three legal builds have native acceptance (#98).
  Whaletooth scales actual Enduring Cry recovery; paid refunds, transient effects and durable class progress pass.
  See [Status](../status/progression.md) and the [model/evidence audit](../docs/game/antiquarian.md).
- **Known:** Gambler's complete supported graph consumers and both Block Luck choices have native acceptance.
  Ordinary incoming elemental ailments give Risk Aversion an actual avoidance consumer.
  Current-base tests and exact related-head composition pass; preserve the manual lethal-ignite Recoup resolution
  when composing Whisperer, as recorded in [Gambler](../docs/game/gambler.md).
- **Start:** quest passive/refund rewards and the rest of the native Labyrinth/Altar flow
  (#151, [The Labyrinth](world.md#the-labyrinth)).
  A league listing the Phrecia mod now gets its family in the native selector at the Altar (checked live 2026-12-16:
  Phrecia league selector and Gambler chosen after Izaro, tree/save/passive allocated); the mod's LECE client half
  supplies the combined graph read-only. Do not add automatic archive writes or require the alternate graph for
  ordinary characters.
- **Known:** Forest Tracking derives attack damage from complete groups of final evasion (#243).
  It composes with Steel Willed; allocation/refund/reload, Iron Reflexes and supported damage have automated coverage.
  Other Daughter of Oshabi mechanics remain separate work; the Phrecia mod supplies client admission.
- **Next:** Bloodline notables still without a consumer ([ascendancies](../docs/game/ascendancies.md) "Bloodlines").
  Chaos: Corruption's Embrace (keystones by corrupted count; Sacrifice of Blood is Blood Barrier) and the Priests of
  Yaomac, Kopec and Kamasa with Vaal souls per minute. Shepherd of Souls, Everlasting Sacrifice, Blood Barrier and
  passive Vaal soul gain have no consumer yet (PR #1918, which had them, closed unmerged).
  Velka: barnacles, the Brine Rot aura and the crab-arm graft. Farrul: beast-spectre presences and random modifiers.
  Saresh: Bound Flesh (Blood Phylactery). Olroth: Volatile Runes.
  Velka: the bar of the stored Brine Rot and the crab-arm graft. Farrul: beast-spectre presences and random modifiers.
  Saresh: Bound Flesh (Blood Phylactery) and Bitter Lash (Cruelty).
  Delirious: the insanity effects. Cryogenesis still misses target-state added damage and warcry global base damage.
- **Known:** family gem levels for Herald, Vaal, Link and Raise Zombie reach the common effective skill level.
  Connected allocation/refund/reload has automated coverage (#244).
  Family-specific execution engines remain separate work.
- **Known:** Aristocrat's nodes all have server consumers and Gateway coverage; available through the Phrecia mod.
  **Next:** a live check of its notables on the combined graph.
  See [Aristocrat](../docs/game/aristocrat.md).
- **Known:** Ancestral Commander's defensive, warcry, strike, enemy-aura, Spirit and totem nodes have server
  consumers (Deathrattle, Ancestral Reach and Echo, the Spirits and the totem nodes partly: the Projectile Strike gems
  have no melee hit, the chieftains use only their first skill, Kahuturoa waits for monster crits, only Rejuvenation
  Totem places a totem, and ranged/caster monsters still do not attack totems);
  available through the Phrecia mod.
  **Next:** a live check of the strikes (Ancestral Echo's client side), Born under Fire, the Spirit buffs, the fighting
  chieftains and the totems; Spirit of Rakiata once Marks exist, the chieftains' other skills once monsters use more
  than one, Kahuturoa once monsters have their own crit chance, the strike nodes once Projectile Strikes have their
  melee hit, and other totem skills; then native acceptance.
  See [Ancestral Commander](../docs/game/ancestral-commander.md).
- **Known:** Paladin's nodes all have server consumers and Gateway coverage; available through the Phrecia mod.
  **Next:** a live check of its notables and links on the combined graph. Field Medicine still
  lacks a phasing minion's walk (the client's phasing filter is not traced) and the rule for flask damage on a
  relic's explosion. The ordinary Guardian's Unwavering Crusade (19641) uses the same relic code and needs its own
  live check.
  See [Paladin](../docs/game/paladin.md).
- **Known:** every Polytheist node has a consumer or a documented engine gap; available through the Phrecia mod.
  **Next:** a live check on the combined graph (including Gruthkul's slowed swing
  animation, the point the client sends for a Nova with Lunaris, Solaris's blind on monsters, and Abberath's explosion
  art, radius and display buff).
  Yugul, Corrupted Blood immunity and Garukhan's ground immunity need curses, reflected damage, Corrupted Blood and
  hazardous ground first.
  See [Polytheist](../docs/game/polytheist.md).
- **Known:** Surfcaster's fishing-rod notables, Sea Legs, Stormy Seas, Ghost of the Deep, Changing Seasons, Brine
  Bound, Glacial Wave, Within the Tempest and the small nodes' cast speed and monster flee have server consumers;
  available through the Phrecia mod.
  **Next:** a live check on the combined graph.
  See [Surfcaster](../docs/game/surfcaster.md).
- **Done when:** quest rewards persist and the native Altar can choose an ordinary or listed optional ascendancy, with real-client checks.
  Implementing all 19 Phrecia classes' special gameplay is separate from this selection lifecycle.
