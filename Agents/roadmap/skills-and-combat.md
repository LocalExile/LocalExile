# Roadmap: Skills, auras, stats and combat

Part of the [Roadmap](../Roadmap.md); what already works in this area is in
[status/skills-and-combat.md](../status/skills-and-combat.md).
Items keep the Roadmap's priority groups, and are in rough priority order within each group.

## 1. Quality of life

- Compare minion spawn positions near obstacles during repeated casts and triggered summons.
- Check the rise timing of alternate zombie and skeleton models with a second player.
- Compare Kinetic Rain orb retirement on burst and expiry from a second client.
- Check Flame Wall visuals on slopes and at doors with a second player.
- Compare the first Firestorm impact against alternate skill effects at high cast speed.
- Check Orb of Storms placement at ledges and across moving terrain with a second client.
- Compare a guardian and a hired companion against the same rare monster in a party. Check reflected
  damage and who receives each debuff when a projectile lands after its attacker leaves the area.

- Check overlapping ground effects and self-damage in a party as players change areas and minions leave auras.
  Compare Fire Trap's burning radius and expiry on the caster's screen and a party member's screen.
  Check the Berserking ragestorm from a second player's view during movement and area changes.

- Verify hybrid flask queues, tincture cooldowns and charge-triggered uses in a party through pauses, belt changes
  and area transitions.

- **Aura round trips:** validate the own-aura restriction's native grey-icon prediction and broader
  town/combat/character-switch round trips.
  The suspend/restore lifecycle is LocalExile policy ([11](../docs/protocol/11-skills.md) §10c and §13).

## 3. Gameplay

- Check converted hits and overlapping damage over time in a party with hired allies, minions and totems.
  Compare delayed Mirage Warrior hits from both clients when the summoner leaves the area.
  Extend General's Cry Autoexertion checks to variants, prolonged party combat and the full lifecycle matrix.
  Trigger General's Cry with The Eternal Apple before moving in both Lockstep and Predictive. Check cost and cooldown.
  Compare Vaal counters when the killer lacks a gem or has full souls.
  Check kill credit when an ignite or poison partly bypasses energy shield or a second caster takes over a beam.
  Check the party counter when a Contagion caster leaves before the kill.
  Check Shock expiry when a Lightning Conduit totem is stunned or its target is netted or knocked out of range.
  Check Herald of Ash kill credit when a former party member stays in the area and processes the burn first.
  Compare damage and loot when proliferated Shock, a Withering pod, Malediction, poison or ignite expires mid-tick.
  Check mixed fire and physical Exsanguinate kills against immune targets.
  Compare kill credit for simultaneous poisons and chained ignites with different item rarity bonuses.
  Check Herald of Thunder and Storm Weaver when Lightning Conduit ends between damage ticks.
  Check Reap charges and loot when Bane, Fleshrend or a Toxic Rain pod expires before a delayed kill settles.
  Compare Contagion, Essence Drain and Berek's Respite spreads when a curse changes expiry after lethal damage.
  Check Yoke and Snowforged when a second player replaces a spreading Chill or pulls a target out of Conduit.
  Check spread when the strongest effect expires at death and Yoke when the player spreading Chill leaves.
  Check Withered recovery, bleed, poison and ignite kills across a change of path before a pod's first or last pulse.
  Compare Pestilent Strike and bleed flask credit when a cleanse follows lethal damage before the next tick.
  Check Toxic Rain damage during Conversion Trap and blocked steps, plus Berek's Respite on pod kills.
  Confirm that a blocked damage type leaves unrelated damage and non-damaging effects intact.
- In a party, check exposure credit and Wither stack expiry when a hired mercenary and a converted monster hit
  the same enemy. Compare attack and spell poison when the enemy already has stacks.

- Compare a bow clone with and without inherited gloves that hold an Abyss jewel. Check the guardian's
  attribute bonuses when the owner swaps shields with Necromantic Aegis active.

- In a party, compare guardian recovery at each mask threshold with full and depleted energy shield.
  Check companion and bow clone hits as the target starts bleeding and recovers.

- Compare guardian life and energy shield in a party as a blocked hit triggers recovery and a linked
  guardian takes poison or aggravated bleeding. Check charge expiry on both clients.

- Verify hired mercenary bonuses as a boss enters and leaves range while the owner stays outside.
  Swap attribute gear and compare the follower's life and energy shield before and after an area transfer.
- Compare hired mercenary attack and spell damage after weapon swaps and changes to conversion supports in game.

- In a party, switch a mercenary's charge conversion belt while a guardian and a beast share charges.
  Check hit recovery and ally bonuses as charges expire and the summons leave the area.

- Compare a mercenary's equipment before and after hiring. Check that changing areas with a party clears
  temporary leech and recent hit bonuses without losing permanent equipment effects.

- Compare guardian gear effects across area changes and simultaneous kills by different minions.

- Move a guardian and a Mirror Arrow clone across a boss's presence boundary with the owner outside range.
  Compare a hireling's reflected ring bonuses after swapping hands and changing areas.

- Check Rampage and Fortification across party area transfers. Compare each player's private quest objects
  when another party member disconnects and rejoins during a timed buff.

- Compare parallel volley firing points and extra Rain of Arrows waves in a rendered client. Check Devouring Totem
  with two corpses when only one resource is missing.

- Check life-paid links and reserved mana after gear swaps, then compare live minion bonuses before and after
  resummoning.
- Check minion path retries in crowds, shifted ground damage against shields and hits near mark expiry in party play.
- Verify shared cooldown recovery after gear swaps and compare ailment damage and leech before and after a freeze ends.
- Compare Bladefall's landing spread near walls with a mine and a second player.
- Check Blade Blast's secondary effects with alternate skill art and retained blades.
- Check Bladefall of Trarthus prop breaks and co-op cleanup when the last volley spends the remaining mana.
  Predictive rain can outlast mana exhaustion.

- Verify passive summon retirement on refund and competing spectral companion sources at the family limit.
- **Skill synergy follow-ups:** live-verify trigger release paths (Hextouch, Mark on Hit, Vixen's Entrapment, Eternal
  Apple, Snipe, announced/socketed Flame Dash 0x02c8 and Frostblink recovery), Vaal/movement proxy packets and
  temporary-aura party propagation; add dedicated Vaal projectile special-shape proxy wrappers (Vaal Fireball,
  Spark; these and other Vaal projectile skills on a totem still repeat their plain shot), Withering Step spell-totem
  Elusive/Phasing proxy state, Earthbreaker Vaal slam recipes, and checks for proxy corpse/Cremation/Dark Bargain
  behavior; record Infernal Cry wave-delay policy.
  Live-check Vaal Lightning Arrow's mine, and Vaal Power Siphon's totem and mine.
  Vaal Power Siphon's volley still drops added projectiles and can aim at untargetable or sleeping monsters, directly
  and from devices.
  Spark), Withering Step spell-totem Elusive/Phasing proxy state, Earthbreaker Vaal
  slam recipes, and checks for proxy corpse/Cremation/Dark Bargain behavior; record Infernal Cry wave-delay policy.
  Live-check both Vaal Lightning Arrow's and Vaal Power Siphon's mines. Vaal Power Siphon's volley still drops added
  projectiles and can aim at untargetable or sleeping monsters, directly and from devices.
- Compare shield skill timings and life costs after gear swaps, then verify debuff expiry on a second client
  while the recipient changes effect duration.
- **Execution-context audit:** keep `scripts/re/execution_context_audit.py` at zero unexplained gaps when new skills,
  supports, Vaal/movement proxies or refusal policies land; live-verify the new proxy/trigger packet recipes.
- **Trigger cleanup:** route trap hexes, Lioneye's Paws and Triggered Starfall through the registry and deduplicate
  capability lists across SkillExecutionContexts and PlacedSkills.
- **Fidelity queue:** rank the 55 approximation/parity caveats by support/synergy impact, then player-facing
  damage/geometry/timing, then art polish.

- Verify minion and owner damage with both transfer rates while crossing a five-Dexterity boundary.

- Check Indigon costs and Arcane Capacitor on the client as separate Mana payments expire.

- Verify map drops, proxy kill credit and timed unique effects in co-op across death, area changes and reloads.
- **Fortification extensions:** other conditional sources, permanent grants and monster ailment thresholds.
  See [Fortification](../docs/game/fortification.md).
- **Aura caster art:** confirm the received buff's top-left icon live; radius-scaled aura rings need their radius.
- Compare Hydra side arrows with the original encounter near walls and on uneven ground.
- **Raise Spectre:** compare which corpse the client selects when two itemised bodies of different sizes overlap.
- **Fallen spectres:** verify the original orb placement and cosmetic variants while several spectres await recovery.
- **Spark start cell:** the server flies each spark on the client's wander but from the server's walk position, so a
  drawn spark can still hit with no damage.
  Start: trace the client's start cell and each leg's start time per frame (`scripts/re/frida/trace-spark-legs.js`)
  next to the server's `spark seq=` lines, then start the server's legs from the same cell and frame.
  Done when: every drawn spark hit deals damage once, and no damage lands without one.
- **Spectral Throw hit timing:** hits can land before or after the drawn weapon reaches a monster, most on the return
  toward monsters walking at the thrower ([11](../docs/protocol/11-skills.md) §10).
  Compare the release from a standing throw and a throw after walking into range. Trace the client's weapon (`scripts/re/frida/trace-projectile-path.js`) next to the server's hit lines on one
  clock, with pauses and default attacks between throws; then read every class and stance's Melee views from the ACT
  and .ao in `scripts/re/anim_contacts.py` instead of `SpectralThrowRelease`'s table.
  Done when: each hit lands as the drawn weapon reaches the monster, out and back, for every class and weapon.
- Verify Ambusher traps in co-op during duels, late joins, companion death, area changes and module reloads.
- Verify Frost Bomb debuff duration independently of detonation time and Lightning Trap shock and sap in game.
- Verify Ice Nova of Deep Freeze with repeat supports.
- **Cyclone's area:** check the `/set_aoe` radius live.
- **Lockstep combat audit:** live-verify Cyclone cursor tiers, Multistrike Flicker chains and Vaal
  Cyclone pulls in the real client. Check held Flicker as a pack dies and another target enters range.
  Check Static Strike beam refresh/chain order with a second observer.
  Profile post-kill frames that still exceed the 33 ms Lockstep budget in PerfBench.
- **Cyclone of Tumult in predictive:** the client gets the stage count (stat and buff) but does not slow down per stage.
  Done when: the client slows down like the walker does, and predictive applies the per-stage movement speed again.

### The player's real stats

The issue #75 target is the 357 virtual stats behind the character panel ([11](../docs/protocol/11-skills.md) §14).
Each needs its sources, consumers and lifecycle traced; no completion follows from a historical native run or a
matching source name.
The issue #75 native matrices were run on the source LocalExile revisions, not repeated on this port.

- Check own and received Clarity on both clients during player replacement, failed transfers and Game reloads.
  Check for lingering buff observers after aborted entries and verify Soul Eater beams on co-op entry.
  Check life recovery and Reave decay across a roster gap, then overlapping Shaper's Presence on a replacement ally.
  Check Cyclone stages, Pact boons, Innervation and Smoke Mine expiry after a player returns under a reused id.
  Compare Steel Ward block, Smoke Mine speed and remaining buff durations on both clients after a refused transfer.
  Check Righteous Fire damage to the caster and nearby enemies across repeated roster gaps.
  Check Petrification Statue cooldowns and Vaal Righteous Fire marks after caster replacement or rapid reentry.
  Check timed buffs at creation and after two rules reloads, including Smoke Mine speed and Steel Ward block.
  Keep an ally still while replacing a Clarity caster and check the ally's stats and buff row.
  Check SSF town arrivals and departures during overlapping failed transfers for stale or duplicate peers and gear.
  Verify bar bindings during a held guard and skill removals after queued Rage and Vaal soul gains during Momentum.
  Compare stats CPU and area frame pauses during dense poison fights with combat tracing off and on.
- Verify Bound Flesh and Hale Negator on the same Savage Hit, Soul Harvest timing, nearby ally thresholds and
  Omniscience gear swaps on both client builds. Check combat stat CPU time with the same equipment before and after.
- Measure Explosive Toad leap timing and acquisition range. Check its native animation, Blood Barrier display and
  hit ordering for the eight-item Corruption’s Embrace threshold.
- Verify Kalisa’s Grace, damage per 500 maximum Mana and Evasion-based block recovery in the live client.
- **Accuracy and criticals:** review the remaining ordinary-bow snapshots and special repeats, complete the remaining
  accuracy conditions, correct off-hand sources and publish all chance/always-hit rows; dual-hand, multi-hit and
  integer-roll expectations are open ([20](../docs/protocol/20-damage.md) §2h).
- Check Plume of Pursuit's final repeat and The Winds of Fate's damage per use on the client in both network modes.
- **Impale:** conditional weapon/Pride chance, extra applications and consumption overrides, Impaler mechanics,
  native count/visual publication, corpse consumers and official duration rounding ([20](../docs/protocol/20-damage.md)
  §3a).
- **Cooldowns:** remaining stored-use sources, conditional recovery modifiers and official tick boundaries
  ([11](../docs/protocol/11-skills.md) §9).
- **Attack timing:** an attack longer than its clip stretches the clip's slow span, which `AttackContactDelay` does not
  model; the arrow arrives about 25 ms after the muzzle flash, with a fixed 60 ms lead tuned on localhost rather than
  one that follows the connection's latency ([11](../docs/protocol/11-skills.md) §4).
- **Spell and attack panels:** integer-roll expectation, cooldowns, DoT/beam displays, in-place link mutation,
  conditional damage and support/modifier scope; check equipment UI refresh live.
  Attack base/added coefficients are separate; negative weapon conditions, remaining weapon families,
  skill-specific added inputs and native checks stay in #368.
- **Warcries:** confirm the smaller knockback radius for Seismic Cry and Debeon's Dirge against the client.
  Remaining buffs after Arcane Surge sharing and Escalation, plus exerted attacks. Explosions still need
  global added damage, flat crit chance, on-hit effects, their native art and the wave delay ([11](../docs/protocol/11-skills.md) §10i).
- **Character panel (#75)** ([11](../docs/protocol/11-skills.md) §14):
  - Regeneration: other conversions than Zealot's Oath, named conditional/more modifiers and other recovery systems.
    Verify the mana globe live as Soul Catcher starts and ends with percentage mana loss equipped.
  - Charges: the Affliction non-damaging effect and Absorption recoup consumers.
    Executing the secondary hits
    beyond Bear Trap's hit (Herald of Ice, Bear Trap's immobilise and decaying debuff).
    The charge gains, triggers, per-charge targets and charge types [11](../docs/protocol/11-skills.md) §15 lists as
    not modelled (Divine, Crab and Celestial Charges, and stealing).
  - Deferred (owner's decision, 2026-10-29): Spirit and Siphoning Charges. Their only 3.29 player sources are unique
    mods (`maximum_spirit_charges_per_abyss_jewel_equipped`,
    `maximum_siphoning_charges_per_elder_or_shaper_item_equipped`), so they need unique definitions beyond
    Mageblood (#60), abyss sockets on the other uniques that have them and a consumer for `Item.Influences`
    ([13](../docs/protocol/13-items.md) §2f). Blitz and Challenger have no 3.29 source.
  - Penetration: remaining conditional forms include Zealotry's critical-only, recent kills or blocks,
    flasks, tinctures, chilled targets and single-skill modifiers.
  - Ailments: validate the twelve duration/effect aliases, then ailment chance/eligibility, damaging ranges,
    duration/application and stacking. Left/right ring operators are slot-local: do not sum them globally.
  - Defences: official fractional/group arithmetic, the remaining prohibitions and conversions, all-source immediate
    Life publication, other Shaper's Touch effects, Ward and the conditional/more pool operators.
  - Compare hired mercenary attacks with a socketed Abyss jewel before and after a weapon swap. Follow a
    projectile that hits a different enemy and compare mark ownership, damage and suppression in party play.
  - Check mercenary hit mitigation and regeneration through shield swaps, linked defences and area changes.
  - Attributes: check signed equipment cycles, conversions and mercenary gates after swapping attribute gear.
  - Remaining on-kill and flask parity checks include recovery prohibitions, block-animation timing, conditional flask
    sources and queued timer/predictor presentation.
  - Leech ([20](../docs/protocol/20-damage.md) §5b): other conversions, conditional and weapon-family sources,
    skill-specific recovery speeds and the speed/defence/ailment/DoT leech-state consumers.
    Check full-Life ES transfers during gear swaps and minion kill recovery in party play. Do not add overlapping displayed scopes, substitute regeneration for leech, broaden the attack-only item
    scope, infer Vaal Pact from legacy raw flag names, or multiply one boolean doubling per item copy.
  - Damage: endpoint-only modifiers and official rounding (14 Harvest alt-quality weapon/armour stats are wired).
    Hits still multiply a target's physical damage taken and Maim separately; DoT adds them ([20](../docs/protocol/20-damage.md)).
  - Dual wielding ([11](../docs/protocol/11-skills.md) §4): when the client calls the hand selector and its stage for
    Multistrike repeats and Barrage's projectiles (they keep the use's hand) and channels (Cyclone keeps the main hand);
    both-hand hits' stun threshold reduction and weapon-class stun modifiers (they use the main hand's); a wand beside
    a melee weapon (the default attack keeps the main hand); both-hand skills' on-hit locals and ailments from the off
    hand; Varunastra's hand eligibility; a live check that the server's hand matches the client's swing.
    both-hand hits' stun threshold reduction (they use the main hand's); a wand beside a melee weapon (the default
    weapon-family modifiers for the off hand; a wand beside a melee weapon (the default
    attack keeps the main hand); both-hand skills' on-hit ailments and the non-stun locals from the off hand (the
    stun locals are done on this branch); Varunastra's hand
    eligibility; a live check that the server's hand matches the client's swing.
  - Verify remaining passive and item pool formulas with overrides on and off, plus Atlas map rolls in co-op.
- **Done when:** life, mana, attributes, resistances and their derived values come from the server's own calculation
  (Characters.dat base values, level, items, passives) and are sent in the Stats component.
  Open beyond that: own-item percentage retention, cascading equipment, passive refunds and swaps natively; Power of
  Purpose's idle reservation, Iron Reflexes and MORE natively ([Power of Purpose](../docs/game/power-of-purpose.md));
  official-server fractional parity; Phrecia play compatibility.

### Auras: reservation and effects

- **Known:** [11](../docs/protocol/11-skills.md) §13 covers reservation exemptions, aura effects and the own-aura lifecycle.
  Passive enemy auras other than the implemented ones (the Occultist's) need consumers for their stats first (§10e).
- **Start:** the auras' 3D effects (BuffVisuals EPKs of the `IsSkillBuff` rows do not render, unlike Righteous Fire's);
  enemy aura executors, the other Vaal auras and unsupported conditional effects.
  Verify temporary Vaal aura sharing and flags, and the other Vaal auras.
  Verify the herald combat matrix, retail Virulence decay, trap and mine payloads beyond Frost Shield and
  Sigil of Power, and the skill-bar indicator's buff association (0x1c1 bit3) live.
- **Done when:** the standard auras reserve correctly, their effects match PoB, and the character panel and HUD show
  the same reserved and unreserved values.

### Area-entry protection verification

- **Start:** verify the Grace Period's 60-second countdown, first-step removal and damage prevention live.
- **Done when:** the timer counts down and protection ends on movement, actions or expiry.

### Damage model (foundation done, deeper defence next)

- **Client Buff descriptor consumer follow-up (#370, Known issues K1-K3):** follow one prepared descriptor
  from `ChaosDegenerationAuraPlayersUniqueBodyStr3` to an actual reader and explain its output.
  The [ownership/transfer report](../docs/re/client-buff-descriptor-consumers.md) is the bounded #466 delivery.
  Resume only with new same-object transfer or typed-reader evidence, as a separate batch under #370.
- **Known:** [20](../docs/protocol/20-damage.md) has the damage model; both sides still have flat damage ranges
  ([11](../docs/protocol/11-skills.md) §5, §6). Monster armour is not modelled.
- **Start:**
  - Special ES mechanics, skill Exposure, the remaining conditional penetration, damaging ailments on monsters beyond
    ignites and bleeds, and further added-damage/support effects.
  - Scorch, Brittle and Sap sources not read yet: Oath of Summer (Warden: ignite becomes scorch, a second scorch),
    the confluxes (Leadership's Price), Scorched/Brittle/Sapped Ground, "while affected by" auras, skill-named
    and Prismatic sources, chilling areas, proliferation and "recently" conditions. Sap on the player needs its less
    damage on the player's hits first (then Simulacrum's "Monsters inflict Sapped" can roll). Scorch and Brittle do not
    reach the hits that read a monster's resistances or roll crits without a time: Rampage weapons, boss hazards
    (Doedre, Sirus, Kitava, arenas, Vaal Oversoul) and shrine novas.
  - Monster skills beyond the first granted effect: ordinary multi-skill kits (up to 16 skills with `MinRange` and
    `CooldownGroup`), `monster-contacts` v9 clip events, `EmptyAction*` combos (`MonsterCombos`), and `.ot`
    `StateMachine` visibility/state plumbing (`MonsterStateMachine`, `object_type_state_meta`) are implemented with
    automated coverage; live real-client verification and remaining unmapped projectile/combo families stay open.
  - Check Simulacrum chill from non-cold hits and map Onslaught alongside other kill buffs in the live client.
  - Player stun: verify substituted thresholds, conditional avoidance and monster stun modifiers live.
  - Verify the missing-Energy-Shield Armour Mastery against incoming physical hits in the supported client.
  - Check overlapping Garb auras and timed Maim in a live party when one wearer leaves and rejoins.
  - Criticals: other conditional more chance, guaranteed-critical effects, off-hand chance/multiplier publication and
    execution, critical modifiers active while Focused, and curse lifecycles. The off-hand range/timing publication has no critical fields: do not infer
    completion from its other weapon fields.
  - Confirm Righteous Providence's attack and spell critical chance with the supported client.
  - Whisperer, Arcane Might, Steel Willed, Rampager and Behemoth's remaining scope is in their docs
    ([Whisperer](../docs/game/whisperer.md), [Arcane Might](../docs/game/arcane-might.md),
    [Steel Willed armour](../docs/game/steel-willed-armour.md), [Behemoth](../docs/game/behemoth.md)).
  - Verify Frostblink on moving targets and Predictive walks. In Lockstep, check a new Move press after the blink
    in the same frame and Automation near enemies. Extend terrain and movement restrictions from native evidence
    before accepting other instant movement skills.
  - Bodyswap: verify the native target search distance, overlapping hit areas and corpse explosion visuals.
  - Add support effects through `DamagePacket.Add`, `Scale`, `Convert` and `AddGain`. When owned-actor execution is
    implemented, supply the actual caster's stats to `SkillDamageContext`; do not inherit an owner's spell-damage
    restriction onto independent minions without a skill rule.
  - Recheck natively: supported-gem, modifier and bow combinations; critical ignore against a rebuilt DLL; the
    resolved bow-contact and target-modifier composition; overcapped-resistance and critical rounding on the resolved
    stack; Controlled Destruction and the unique -40% critical source; queued ES capacity changes.
- **Done when:** damage numbers match the character panel and the monsters' levels.

### Elemental ailment extensions

- Compare damage ticks across flask cleanses and summon replacement in a party, including overlapping shocks.
- Check minion ailment durations in the client as overlapping timed grants expire or their owners leave the area.

- Check the sent `virtual_action_speed_+%` and the frozen pose with the real client.
  Open items include unique/boss thresholds, each monster variety's immunities and the proliferation radius's area
  scaling
  ([20](../docs/protocol/20-damage.md#outgoing-chill-freeze-and-shock-on-monsters)).
- Compare Warden shock stacking, freeze buildup and ignite replacement with native buff timing and immunity.
  Check chill and shock on ground when a hit starts a prevention window and when it expires.
- Dedicated native buff icons and source/threshold/conditional-immunity parity before a general ailment engine;
  hostile spell adapters and alternative-ailment sources ([Gambler](../docs/game/gambler.md)).

### Rage extensions

- Native composition with supported projectiles, area sweeps, equipment sources, notification delays and slow
  destination loading; queued refreshes across expiry and decay-speed modifiers.
  Capped regeneration now refreshes activity at any advance cadence (policy v2); measure
  official capped-attempt refresh for discrete gains and area-loading timer parity before replacing policy v2.
  See [26-rage.md](../docs/protocol/26-rage.md).

### Vaal execution and remaining soul checks

- Native acceptance of duplicates, removal/readd, cooldown refresh, held death notifications, Vaal Haste/Grace aura
  costs, death/resurrection and slow destination loading ([27](../docs/protocol/27-vaal-souls.md)).
  Validate the [modular Behemoth candidate](../docs/game/behemoth.md) and the remaining Vaal executors.
  Check passive Soulwick gain across grace periods and transitions between areas.
  Compare official soul distribution and capacity across weapon swaps, area transitions and gem replacement.
  Check Vaal Sweep push reach, Vaal Lightning Warp timing and Warchief's slam coverage with the client.
  Verify Absolution's emergence radius and the official sentinel AI cadence.

### Death screen variants

- **Known:** S→C 0x55 flags bit0/2/3 are mapped ([11](../docs/protocol/11-skills.md) §7);
  bit4 and the trailing u32 / u8 / u16 are not.
- **Done when:** Sanctum and other modes show their own options.

### Skill projectiles

- **Client-contract research:** use the frozen [delivery matrix](../docs/re/projectiles/delivery-matrix.md)
  before extending the simulator or changing phase prediction ownership.
  Keep the [K1/K2/K3 followups](../docs/re/projectiles/verification-and-limitations.md) separate.
  Do not make full rendering, every stat producer or complete engine teardown prerequisites for using closed rules.
- **Known:** the [framework](../docs/game/projectile-framework.md) owns production routing and the only simulator;
  [registered skills](../docs/game/projectile-skills.md) add special behaviour.
- **Open:**
  - Verify Kinetic Rain and Kinetic Blast with two moving viewers and across transfers after solo placement checks.
    Check Kirmes geyser replacement and the Hellscape screech event in both networking modes.
  - Profile catch-up and simultaneous releases with the original character and mods if available (#2134).
    Sweeps can skip repeat checks outside the shared Flame Wall bounds.
    In double-Legion Dunes with Flame Wall and AI off, holding down Tornado Shot with Returning Projectiles
    gave a p95 server frame time of 17.26 ms and a peak of 25.13 ms across 2,249 frames.
    Scripted releases at 10/s and 20/s took 17.71 and 28.15 ms at p95, with one frame over 33.33 ms at 20/s.
    Seventy simultaneous releases reached 1,578 active projectiles and peaked at 112.34 ms.
  - Remaining intrinsic attack repeats; per-skill duration before the 150-cell cap and a
    native check of the continuation boundary; the action-speed/Tailwind contract (#246).
  - Compare circular area edges and square cell contact against live hits on moving totems and large bosses.
    Repeat at 47 and 48 monsters to check that the spatial index includes the same bodies.
  - Check BanditBow, GhostPirateGreenWand and SnakeSpit in predictive and lockstep play with a second observer.
    Verify a single visible flight per shot, a miss after a sidestep and unchanged native Sand Spitter visuals.
    Identify the art for unresolved weapon actions before moving them off the client-drawn path.
  - Compare Frenzy and Barrage panel counts with released shots after swapping between a bow and a wand.
  - Mortars: the splash radius is a development default and `projectile_spread_radius` (3) is not modelled; monster
    melee still lands at half the attack time although the pools carry `Melee` keyframes. Check live whether the
    client seeds a monster's clip choice from the 0xffff sequence (the Spitter's attack2 would spit 75 ms earlier and
    1.3 cells farther back), the handedness of a keyframe's lateral offset, `MinimumAttackDistance` and the dead zone.
- **Live reference** ([11](../docs/protocol/11-skills.md#17-live-reference-ranged-attacks-on-gggs-servers)):
  probe whether a predictive client draws its own shot from the record's count before dropping its server arrows;
  measure where the client's mortar lands against the server's hit, and trace and probe the spell mortars
  (`monster_mortar`, `monster_mortar_around_caster`) before dropping their server objects.
  Explain the hit-timing fit (the arrow releases at the table's 299.9 cells/s, close to live's 308, yet hits arrive
  2.72 ms per cell against live's 3.25), add the 300 ms stun bit on hits, find why a level 1 Sand Spitter hits for 5–7
  here and a constant 4 on live, and decode S→C `0x1b4` (player only, the attack's skill id and a point list).
- **Start:** user-run Fireball/KB checks from the skill guide, including return, terrain and overlapping explosions.
  Check the aimed-height model live, then find the client's own projectile height/terrain rule for its predicted gem
  projectiles and replace the 12-step clearance; send the wall-hit sound of a server `DefaultArrow` at terrain.
  Calibrate cluster radial distribution, sequence timing and native art against client evidence.
  Build a surface-height/world model for platforms and doodads (#182), height grids for more areas, and collision with
  doodads and objects that have their own colliders.
- **Done when:** Fireball and bow arrows look like the real ones in every area: at the caster's torso on terrain and
  platforms, stopping at walls and objects.
