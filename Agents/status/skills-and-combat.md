# Status: Skills, auras, stats and combat

Part of [Status](../Status.md); what to build next in this area is in
[roadmap/skills-and-combat.md](../roadmap/skills-and-combat.md).

## Works (verified with the real client)

- Direct casts of Summon Raging Spirit and Summon Holy Relic use the caster's position.
  Targeted summons keep their aim.
- Fresh Raise Zombie and Summon Skeletons minions with a rise clip play it before taking their first action.
  Generalized to other fresh non-arrival summons with an emerge clip, excluding falling zombies, clones,
  Misty Reflection, Holy Armament, and instant/animated families.
- Summon Skeletons' cooldown modifier also applies to both transfigured Summon Skeletons gems.
  Not checked live.
- Kinetic Rain uses the orb's idle animation for each live anomaly.
- Flame Wall displays fire across its damage segment and removes the patches together.
- Direct Firestorm casts show the initial meteor and its larger impact.
- The standard self-cast Orb of Storms places its striking centre 12 cells along the cast direction on open ground.
  It checks for blocked ground at release and falls back to the starting cell.
  Leaving the area also clears the orb and its ring for party members who stay.
- Guardian gear, beast attacks and bow clones use their own hit, charge and ailment state.

- Projectile contacts, trap and mine releases, totem defences and summon bonuses follow their source and timing.

- Death clears timed charges and a volley consumes its arrows once, even during party stat updates.
- Charge spends respect raised minimums and record the loss before callbacks can grant another charge.
- Charge bonuses and displayed counts use the same stat inputs during overlapping party stat updates.

- Party members can rebuild their charge stats concurrently during a Game module reload.
- An Endurance Charge gain uses the same stat inputs for its maximum roll and Brine conversion.
- Skills and flasks consume only charges above the minimum. Expiry triggers count only charges actually lost.
  If the requested charge has expired, its loss effects still run when the spend fails.
- Dense projectile bursts reuse one player-stat snapshot per contact, coalesce charge presentation per output drain
  and queue one ordered output item per projectile step; critical-hit Profane Ground rolls enqueue only with
  Rational Doctrine's chance. Kinetic Blast crit storms no longer fill the output queue and disconnect the client.
  Conditional item-pool rebuilds clamp mana from the pools' own total inside stat steps, skip it when pools are
  unchanged, and own-aura repricing resolves each aura's supported gem once using the already-built raw sources.

- Retail combat/buff/stat parity: `0x01b4` zero-clear stat deltas, `0x01b1` change reasons and basis-point reservation,
  `0x01c1` bit-6 replace, live aura metadata and retail `List[]` values on Pride (`[min, max]`) and Molten Shell
  (`[remaining, initial, absorbPct, 0, 0]` + `Stacks`), `0x01af`/`0x01b0`/`0x0261` hit/block/stun/kill feedback,
  and solo stall auto-pause.
- Blood and Sand and Flesh and Stone show their own stance buffs, and Flesh and Stone draws its Blood or Sand ring at
  its aura radius. Docs: [11](../docs/protocol/11-skills.md).
- Vaal Earthquake spends souls for a slam and delayed aftershock, then deals footstep hits while moving.
- Vaal Cleave spends souls and grants kill buffs. Vaal Double Strike creates two doubles that strike and expire.
- Vaal Glacial Hammer raises an ice ring on hit. Vaal Volcanic Fissure releases projectiles at each of six eruptions.
- Vaal Lightning Arrow's volley draws from direct, trap and totem use. [Doc](../docs/game/projectile-skills.md)
- Vaal Power Siphon and Vaal Lightning Arrow keep their all-target and redirecting volleys through traps, mines and
  ballista totems (not checked live).
- Mods can observe monster hits and typed damage over time on players. [Combat hooks](../docs/dev/modding.md#hooks)
- Equipment-granted Fire, Cold, Lightning and Elemental Aegis shields absorb matching elemental hits and recharge
  after ten seconds; Balefire's Scorching Ray, Ruthless Arborix's Dash, Eber's Unification's Void Gaze,
  Darktongue's Kiss on curse cast, Shroud of the Lightless's Shade Form on chest skill use, and on-hit Intimidating
  Cry dispatch through their native item grants.
- The Whispering Ice grants Icestorm. Intelligence scales its cold damage and duration. Impacts create chilled ground,
  and a ninth storm replaces the oldest. Spell totems, traps and mines deliver the same storm.
- Gifts from Above and Replica Gifts from Above trigger level 10 Consecrate at the player's position on an enemy critical hit, with a shared five-second base cooldown.
- The Rippling Thoughts and The Surging Thoughts trigger Storm Cascade on attack use. The six lightning bursts
  share a 250 ms base cooldown when both swords are equipped.
- The Queen's Hunger triggers Bone, Flesh and Spirit Offering in sequence at five-second intervals. Offerings
  from the armour affect both the wearer and their minions.
- Relic of the Pact grants Blood Sacrament. It reserves Life in stages while channelled and releases a physical nova whose radius and damage scale with the Life reserved.
- Shade of Solaris, The Winds of Fate and Plume of Pursuit modify hit damage according to the strike's critical roll.
- Wrapped in Flame adds Ash chance to the burning player's own hits.
- Replica Bones of Ullr can refresh a Phantasm when it hits a rare or unique enemy.
- Sidhebreath limits minion hits to cold damage after conversion.
- Persistence reduces physical hit damage by a flat amount that scales with character level.
- Bastion of Faith shortens new bleeds, poisons and ignites on the player's own active Consecrated Ground.
- Ancient Waystones reduces the cost of aura totems such as Rejuvenation Totem. Decoy Totem keeps its normal cost.
- Ulaman's Gaze adds terrain chain chance per Searching Eye Jewel, capped at 20% separately from other sources.
- The Valdo map modifier lets monsters petrify players on hit and respects petrification immunity.
- Shattered Chains adds item rarity when Glacial Hammer shatters an enemy.
- Consecrated Ground from a player wearing the mercenary chaos resistance modifier raises the maximum chaos
  resistance of the creator and allies on the ground. Overlapping patches grant the strongest bonus.
- Hired mercenaries clear enemies overlapping their Leap Slam landing before the hit resolves.
- A hired Blade Ambusher uses registered object types for Blade Trap and Bear Trap in The High Gardens.
- Seismic Cry and warcries with Debeon's Dirge push and interrupt nearby enemies within an estimated half radius.
- Black Zenith's socketed projectile spells gain hit damage, shorter skill duration, and an added cooldown.
  Triggered spells respect it, and a direct channel starts recovery when it ends.
- Soul Splitting grants level 20 Summon Dark Effigy. Casting costs 50% of maximum Life. The effigy scales with the
  caster's level and diverts enemy hits between both Life pools while tethered.
- Black Mass and The Selfish Shepherd grant Affliction. Eligible owned minions take increasing physical damage
  over time, feed the owner's Life regeneration, and burst at one fifth Life. Foul Pact grants them Onslaught.
- Hit and kill recovery use target state. Leech respects resource caps, retention and Life-to-ES routing.
- Recovery Mastery corpse pulses, guard-skill Mana recovery and Excess Sustenance use live recovery handlers.
- Bloodthirst uses the shared Low Life condition for added physical weapon damage and its quality bonus.
- Replica Stampede's socketed travel damage modifier applies to hits, ailments and Flame Dash burning ground.
- Item Rarity and Item Quantity on degeneration deaths follow the oldest active effect among ignite, bleed, poison,
  Decay, Contagion, Essence Drain, damage auras and the ground from Caustic Arrow, Cold Snap, Creeping Frost, Vortex,
  Flame Dash and Desecrate. Damaging Toxic Rain pods, Plague Bearer infection, Corrupting Fever stacks, Bane,
  Soulrend and Pestilent Strike also participate.
- Faminebind deals nearby chaos damage while equipped, without applying a monster display buff.
- Decay applies from supported hits and deals chaos damage over time for eight seconds. Repeated hits refresh it.
- Innervate grants timed global added lightning damage when a supported hit kills a shocked enemy.
- The Sentinel's shield modifier doubles hits from compatible triggered socketed skills. Triple damage takes precedence.
- Bonechill increases cold damage taken while its chill lasts. Supported chilling areas remove that bonus on leave.
- Multistrike reselects targets for the player's repeat swings using the first aim and targets picked earlier.
  The repeat damage bonus of Lightning Strike and Molten Strike projectiles applies when their hit
  is resolved on a target.
- Tawhoa's Felling triggers Tawhoa's Chosen from the active weapon on non-Vaal Slams and Strikes near an enemy.
  The mirage approaches its target and repeats the attack under the shared trigger cooldown. Its own
  position anchors knockback and returning projectiles. Double Strike, the slam waves, the Boneshatter
  stun pulse and the secondary hits of Elemental Hit and Infernal Blow use skill-specific contacts.
- The Eternal Apple triggers one warcry from its own sockets when Endurance Charges are lost, with a shared trigger
  delay and each warcry's own cooldown.
- Mark of Submission applies its socketed Hex to the enemy hit by the wearer.
- Vixen's Entrapment triggers the socketed curses in order during a manual curse cast, with separate costs and cooldowns.
- Focus granted by equipment triggers the crafted helmet's eligible socketed spells separately. Its cooldown begins when the Focus buff ends.
- Experimental rune daggers trigger their granted Flame Dash when the player uses a skill in that dagger. The dash uses the Blink cooldown and leaves damaging burning ground.
- The Crucible modifier triggers one eligible spell socketed in its item each second while the player channels Blade Flurry or Charged Dash. Socket links are optional.
- Olroth's Volatile Runes triggers Ward Shatter from Ward available before the hit. Enervation slows hit monsters
  and stops their Life and Energy Shield recovery until it expires.
- Velka's Tide Caller triggers Surging Torrent from elemental spell casts, with a delayed cold hit and Brine Ground.
  Walking also leaves Brine Ground. Overlapping patches apply one buff or debuff per recipient.
- Velka's Salt and Scale gives each nearby enemy a Barnacle a second (at most 10, 30 s each): per stack 5% of its
  physical damage is converted to cold, and chills and freezes on it last 5% longer.
- Velka's Brine Rot triggers Drowning Domain, 5 m around the player: enemies store 30% of the damage over time
  they take inside and lose that much life when they leave. The client's grey bar is missing: it counts the
  store from the monster's total damage over time stats, which the server does not send.
- The Vertex's item-granted support halves the Mana cost of its socketed gems. Mana reservation uses its own calculation.
- The Hungry Loop consumes up to four distinct uncorrupted supports when they reach their natural maximum through
  either gem level-up action. The learned supports persist and apply to the ring's socketed skill at native level and zero quality.
- Veiled and crafted weapon modifiers trigger level 1 Blood Rage on credited kills, with its Life cost and cooldown.
  A stronger active Blood Rage keeps its effect and refreshes on a kill.
- Cast when Damage Taken can release linked Blood Rage and Righteous Fire after paying the triggered use.
- Jorrhast's Blacksteel triggers level 20 Animate Weapon on credited kills. It consumes a nearby eligible weapon or
  Lingering Blade, creates the item's extra copy and pays the skill cost when the source is consumed.
- Hand of the Lords grants Will of the Lords from both item variants. The trap gains damage from glove socket colours
  and each active curse on its target. Enemies that trigger the wearer's traps receive the glove's socketed Hexes.
- Atziri's Rule grants Queen's Demand, alternating between Flames of Judgement (caster and aim) and Storm of Judgement
  (twelve staggered markers) with each spell's own cooldown.
- BearTrapAltX and BearTrapRoyale route through Bear Trap snare and proximity checks; Mark on Hit scales its trigger
  cooldown by support cooldown and recovery speed; Overloaded Intensity activates its duration-scaled spell crit buff
  after six lost Intensity stacks (including casts at max stacks and across mixed Intensify skills).
- Frostblink validates landing before committing cooldown and cost at the send gate; Phase Run secondary melee damage
  keeps its native buff duration while scoping slow melee swing extension to the triggering action; shared-instance
  elemental and consecrated ground enemy damage-taken debuffs track per-source attribution; remaining damage grounds
  carry Item Quantity and Item Rarity support bonuses; restored saves filter `[DNT]` and out-of-range placeholder gem
  variants; equipment Focus affixes apply conditional stats and instant on-focus triggers; Volatile Dead and Stormbind
  support Spell Totem proxies.
- Gorgon's Gaze grants Summon Petrification Statue, applying a cone gaze slow and petrification after sustained ticks;
  crafted Brine King, Lunaris (hits and DoTs), Solaris, and Arakaali Aspects share 1-Aspect exclusivity and mana
  reservation checks with Beast Aspects; legacy glove enchants
  and Unyielding Flame trigger on matching hit, kill, when-hit, or critical conditions; item-granted Fire Burst,
  Ignition Blast, Bone Nova, Icicle Burst, Lightning Bolt, Shocked Ground, Feast of Flesh, Violent Pace, Death Walk,
  Arcane Wake, Unseen Strike, Shield Shatter, Starfall, Cinders, Tears of Rot, Blazing Glare, Caustic Retribution,
  Taunting Contraption, Summon Arbalists, Ceaseless Flesh, Squirming Terror worms, Ghostly Artillery, Savage
  Barnacle, The Saviour Reflections, Dancing Dervish, Martyr's Touch, Deadhand Talisman, Crucible weapon-tree
  triggers, and Ruthless effect gates run; monster death grounds, caustic/ice/smoke trap grounds, corpse-life
  Detonate Dead, Frost Blades of Katabasis chilled ground, Chain Hook of Angling pulls, Stone Golem Safeguarding
  ordering, Chaos Golem Maelstrom Wither pause, Frostblink blocker clamping, default-attack crafted triggers, linear
  Journey Tattoo stacking, projectile PlayerHitAt, Blessed Call Consecrated Ground, Hallowing Flame, Gruthkul
  per-player attack slows, Pyroclast Mine exposure debuffs, Rage Vortex storms (including the attached
  Berserking effect; dynamic hit-rate scaling verified with offline checks only), Hardcore Petrified Blood cleanup,
  overlapping banner selection, Animate Weapon Lingering Blades, tattoo source-lifetime reconciliation, banner/Divine
  Blast object tracking, conditional source_onslaught pool refreshes, solved-equipment weapon conditions (including
  Varunastra axe identity), fixed white-socket Chromatic guards, and peer/return portal arrival checks resolve.
- Once Primal Aegis is depleted, further hits cannot delay its five-second recharge.
- Item-granted triggers and active skills (`RainOfArrowsTriggered`, `ToxicRainTriggered`, `VoidShot`,
  `TentacleSmash`, `GlimpseOfEternity`, `ElementalWarding`, `StalkingPustule`, `DeathWish`,
  `FieryImpactHeistMaceImplicit`, `ThirstForBlood`) execute with native cooldowns, costs/reservations, and buffs.
- Perfect Crime's Triggerbots release triggered Fireball from their own positions through Cast on Critical Strike
  and Cast while Channelling. Each cast pays its skill cost. The trigger shares one cooldown.
- Zorath's crystal opens the Abyssal Bloodline selector. Its Bone Feeders each consume ten corpses to gain an
  eight-second aura. One applies a hex outside the curse limit. The other makes nearby enemies' hit damage unlucky.
- Arc and nova spell proxies use the supported skill and current time for enemy block and Overpowered.
- Storm Call: each landing sets a marker that strikes when the duration ends and calls down the same caster’s others.
  A normal Storm Call totem places and retires its own markers.
  Docs: [11](../docs/protocol/11-skills.md) Â§9a.
- Player skill art combines the skill's own variation with the worn effect's offset. Docs: [23](../docs/protocol/23-microtransactions.md) §3.
- Poisonous Concoction's worn effects select its own art family: the skill carries its GrantedEffects `SkillID` as
  `skill_behaviour_variation`. Docs: [23](../docs/protocol/23-microtransactions.md).
- Holy Sweep's area: its swings hit around the player. Docs: [11](../docs/protocol/11-skills.md) Â§9a.
- Flicker Strike: teleports to a reachable target with varied landing rings, randomized Multistrike repeat targeting,
  bounded obstacle detours, invulnerable target filtering, pre-bypass Frenzy speed, and exact ContactDelay; blocked or
  out-of-range uses are refused and cost nothing.
  Each swing checks the area's living monsters in object ID order.
  Vaal Flicker Strike's cuts grant Rage as they land (live-verified); they use up Impales and the release leaves one
  and removes a Hallowing Flame they used, or another eligible one if that is gone (offline checks only).
  Docs: [11](../docs/protocol/11-skills.md) §9a.
- Aspect of the Cat's phases follow every duration support and mastery, Swift Affliction included.
- Cooldown bypass: the accepted skill use spends the required charge together with its cost before the charge changes.
  A cooldown skill otherwise pays its cost when accepted. Docs: [11](../docs/protocol/11-skills.md) Â§9.
- Fortification from melee hits. Docs: [Fortification](../docs/game/fortification.md).
- Incoming damage over time follows Energy Shield and mana defences. Guard and ailment timers retain their duration
  rules, and recovery accounts for time spent moving or stationary. Equipment auras share their strongest stats,
  while worn skill grants follow weapon restrictions and corrupted gem sockets enforce their requirements.
- Vigilant Strike consumes its direct 8-second melee-hit Fortify grant and refreshes the displayed Fortification timer on a later grant through the shared path; cooldown bypass and fresh supported-client icon/timer behavior are verified live.
- Shield skills beside a one-handed weapon (`is_dual_wielding`), and Shield Charge's path hits, arrival bash and forward wave. The charge passes through Actors and Chests and stops on solid scenery or its targeted monster. Shield attacks use shield-side accuracy.
  Docs: [11](../docs/protocol/11-skills.md) Â§10a and Â§10k, [13](../docs/protocol/13-items.md).
- Antiquarian's nodes. Docs: [Antiquarian](../docs/game/antiquarian.md).
- Conditional critical policy (#242): signed clamp, luck, unarmed multiplier and one roll per gem use.
  Docs: [11](../docs/protocol/11-skills.md), conditional critical policy.
- Generic Rage (#281), including effective-Rage scaling (`rage_effect_+%`) for per-Rage attack speed (Crave the Slaughter), armour, movement speed and stun threshold. Docs: [26](../docs/protocol/26-rage.md).
- Berserk requires and drains Rage, scales its effects, and holds its cooldown until the buff ends.
- Unbound Avatar consumes 100 Unbound Fury. Its 500 ms base cooldown starts when the ten-second buff ends.
- Withering Step grants Elusive and Phasing, Withers each enemy once per use, and holds Blink recovery while active.
- Plague Bearer displays its stored value in the native buff. Infection damage and drain use the value at the start
  of infection. It returns to incubation when depleted.
- Corrupting Fever applies stacking Corrupted Blood on the caster's hits and refreshes after enough Life is spent.
- Energy Blade transforms active swords, preserves sockets, and persists across area transitions until toggled off,
  death, weapon swap, or gem removal. Its lightning damage follows maximum Energy Shield, including Life-based values.
- Ambush teleports to a reachable enemy, inflicts Blind and exclusively exerts one one-handed melee attack.
- Mana per final Strength (#287). Docs: [11](../docs/protocol/11-skills.md) Â§4.
- Player Actor scale (#299). Docs: [04](../docs/protocol/04-player-entity.md#41a-player-actor-scale-299).
- Armour against chaos hits (#288). Docs: [20](../docs/protocol/20-damage.md) Â§2e.
- Increased attributes (#285). Docs: [11](../docs/protocol/11-skills.md) Â§4, [13](../docs/protocol/13-items.md) Â§2d.
- Power of Purpose (#291). Docs: [Power of Purpose](../docs/game/power-of-purpose.md).
- The default attack, and weapons whose requirements are not met leaving the hands.
  Docs: [11](../docs/protocol/11-skills.md) Â§4 and Â§10a.
- Combat timing: stationary attacks, wand bolts, monster flinches and the monster planner.
  Docs: [11](../docs/protocol/11-skills.md) Â§4â€“6.
- Impale. Docs: [20](../docs/protocol/20-damage.md) Â§3a, [11](../docs/protocol/11-skills.md) Â§14.
- Offence panel damage rows from the hit the server swings with. Docs: [11](../docs/protocol/11-skills.md) Â§14.
- Whisperer "your mind is destroyed": spell increases also scale attacks.
  Docs: [20](../docs/protocol/20-damage.md) Â§2c.
- Behemoth Steel Willed: attack damage per 450 final armour. Docs: [20](../docs/protocol/20-damage.md) Â§2d.
- Steel Willed incoming-hit armour. Docs: [Steel Willed armour](../docs/game/steel-willed-armour.md).
- Shattering Steel erupts on impact or after a 140 ms flight. Call of Steel removes Impales and reloads Steel Shards,
  and the Shattering Steel of Ammunition ward expires on the area clock.
- Splitting Steel bursts at the aim, a target or terrain, then its shards burst at their own endpoints. The Ammunition
  variant consumes up to two Steel Shards and fires an already-split shard when empty.
- Shrapnel Ballista of Steel consumes an owner Steel Shard at each volley and fires a single native shrapnel
  projectile when empty.
- Steelworm spends an extra Steel Shard on player projectile attacks. Spending eight while equipped grants additional
  projectiles for four seconds, ending early when the quiver leaves the active set.
- Accuracy, the Accuracy Mastery's target conditions, Deadeye's Avidity and attack evasion.
  Docs: [11](../docs/protocol/11-skills.md) Â§4â€“5, [20](../docs/protocol/20-damage.md) Â§2h.
- Armour, Evasion and Energy Shield from passives and equipment, Iron Reflexes and Chaos Inoculation. A change of
  maximum Energy Shield keeps the current percentage.
  "+X to Armour and Evasion Rating" adds X to both ratings.
  Docs: [11](../docs/protocol/11-skills.md) Â§4, [13](../docs/protocol/13-items.md) Â§2.
- Gem skills, their projectiles and triggered releases, including linked summons and Desecrate's chaos ground and
  corpses (`SpectreBank` corpses spawn as `IsSpectreCorpse` only with Raise Spectre active or equipped).
  Docs: [11](../docs/protocol/11-skills.md) Â§9â€“10, [25](../docs/protocol/25-gem-supports.md).
- Resistances, with the Kitava penalties and their messages. Docs: [11](../docs/protocol/11-skills.md) Â§12.
- Spell Suppression. Docs: [11](../docs/protocol/11-skills.md) Â§12.
- Movement speed and action speed. Docs: [07](../docs/protocol/07-latency-visibility-movement.md) Â§3.
- Block and Spell Block. Docs: [11](../docs/protocol/11-skills.md) Â§12.
- Endurance, Frenzy, Power, converted, Brine and Blood Charges, including named grant durations, Reap's life cost and
  mixed-target hits. Frenzy and Power gains keep their observed modifiers across a party stat rebuild.
  Frenzy duration uses the resulting count. The Gluttonous Tide grants arrows for charges actually lost.
  Docs: [11](../docs/protocol/11-skills.md) §15.
- Exsanguinate and its Transmission variant apply up to three physical damage-over-time stacks. Reap and
  Butchery use the strongest active application and settle Blood Charges when a marked enemy dies.
  Blood tendrils start within a forward cone and follow each beam's chain limit through distinct enemies.
  Vaal Reap spends souls to hit and create boiling blood, and player casts temporarily raise and fill Blood Charges.
- Charge degeneration counts each interval once during party updates. Invalid clock samples no longer expire charges.
  A reduced minimum becomes timed charges when the clock resumes.
- Discharge and Discharge of Misery. Docs: [11](../docs/protocol/11-skills.md) Â§15.
- Character panel sums. Docs: [11](../docs/protocol/11-skills.md) Â§14.
- Character-panel leech limits and hit leech. Docs: [20](../docs/protocol/20-damage.md) Â§5b.
- Life and Mana regeneration, and Zealot's Oath; plain regeneration skips per-frame Life writes (client-predicted).
  Docs: [20](../docs/protocol/20-damage.md) Â§5.
- Determination and Grace. Docs: [11](../docs/protocol/11-skills.md) Â§13.
- Discipline. Docs: [11](../docs/protocol/11-skills.md) Â§13,
  [20](../docs/protocol/20-damage.md), "Player energy shield".
- Buffs. Docs: [11](../docs/protocol/11-skills.md) Â§12.
- Warcry admission restriction (#297). Docs: [11](../docs/protocol/11-skills.md) Â§10b.
- A lockstep player is held for a warcry's cast time over warcry speed, as long as the cry takes.
- A lockstep player's held channel starts again once a stun, freeze or position correction that ended it is over.
- Own-aura restriction (#304). Docs: [11](../docs/protocol/11-skills.md) Â§10c.
- Spell skills deal no damage (#293). Docs: [20](../docs/protocol/20-damage.md) Â§2g.
- Spells are released at the cast animation's contact keyframe. Docs: [11](../docs/protocol/11-skills.md) Â§9.
- Pride and Flesh and Stone track enemy effects per player; Sand Stance scales with self buff effect (not aura effect).
  Docs: [11](../docs/protocol/11-skills.md) §12.

- Bladestorm swings around the player and creates timed Blood or Sand storms with their respective buffs.
  A lockstep player stays in its swing for the whole attack time, as the client does (no walk-order snap after it).
- A lockstep attack or spell holds the player as long as the clip its class plays, including combos and Melee damage
  windows. Docs: [11](../docs/protocol/11-skills.md) §4.
- Chain Hook pulls and hits at beam contact at range, and uses the weapon stance's swing at close range.
- Chain Hook of Trarthus attaches, grants Rage on attack hits and deals area damage when a chain breaks.
- Bladefall of Trarthus scales with mana, has worn FX and reports Lifetap costs. [11](../docs/protocol/11-skills.md)
- Flask and leech recovery fill the globes smoothly: their rate joins `life/mana_recovery_per_minute` (seen live).
- Skill tooltips show Reservation: each gem skill sends `mana/life_reservation(_permyriad)` (seen live 2026-12-11).
- Worn skill effects count from the skill's own art variation (Arc 10, Ice Spear 3): Arc's no longer crash the client.
  Spark keeps its 20-slot ceiling when variant names are missing. Merged art links retain valid associations.
- Ordered pool transitions, flat+percent reservations, delayed hits, proxy finishers, and typed `0x01cf`/`0x01d0`
  events ([11](../docs/protocol/11-skills.md)).

## Partly working

- An off-hand ordinary strike or Molten Strike takes the off hand's local stun reduction. An off-hand mirage warrior
  hit resolved by the mirage's own per-target loop takes the off hand's local stun reduction and weapon class (the
  main hand's without an off-hand weapon); a both-hands one takes the main hand's, unless the dual strike landed
  only with the off hand, which takes the off hand's. Skills that strike through the
  shared area path take the swinging weapon's reduction (Boneshatter, Earthshatter, VolcanicFissureAltX,
  TrarthusChainHook, ShieldCharge, HolyHammers, TectonicFissures, GroundSlamWave, SunderWave, IceCrashUse,
  Perforate, Smite) -- for a dual-strike hit that lands only with the off hand, the off hand's; shield attacks take
  neither hand's. Not checked with a real client.

- Direct-cast Raging Spirits walk toward the aim point; combat and defensive follow take over (takeover not run live).
- A newly summoned Raging Spirit walks toward the cursor (not checked with a real client).
- A Raging Spirit summoned by a direct cast walks toward the cursor (not checked with a real client).
- Returning players recover stats, bar bindings and surviving timed buffs. Peers see buffs after the player appears.
- Skeleton Mage bolts aim where the target stands at release, while it is within the cast range, so a bolt can
  end behind a walking target.
- Vaal Power Siphon and Lightning Arrow totems fire once.
  Power Siphon's totem and mine shots and Lightning Arrow's mine shots are not confirmed on screen.
  [Doc](../docs/game/projectile-skills.md)
- Not checked on the client: Vaal skill duration on Vaal Cleave's buffs, Vaal Lightning Warp's delay and a
  Mercenary's Vaal Lightning Trap ground. [11](../docs/protocol/11-skills.md)
- Not checked on the client: area of effect widening Vaal Glacial Hammer's ice ring and Consecrated Path's ground,
  and Vaal Ice Shot's Mirage Sharpshooters standing in a half circle. [11](../docs/protocol/11-skills.md)
- Vaal Power Siphon draws directly; only fragments show by trap or totem. [Doc](../docs/game/projectile-skills.md)
- Vaal Power Siphon draws its beams directly and by trap or ballista totem; by mine it is unchecked. [Doc](../docs/game/projectile-skills.md)
- Vaal Power Siphon draws its beams directly, by trap and by totem; mines unchecked. [Doc](../docs/game/projectile-skills.md)
- Vaal Power Siphon beams draw directly, by trap and totem; mine unchecked. [Doc](../docs/game/projectile-skills.md)
- A totem releases its paid Vaal projectile volley once.
- Vaal Power Siphon draws by trap and totem (mine unchecked); totems release Vaal volleys once. [Doc](../docs/game/projectile-skills.md)
- Vaal Power Siphon draws by trap/totem (mine unchecked); totems fire Vaal volleys once. [Doc](../docs/game/projectile-skills.md)
- Trap/totem Vaal Power Siphon draws (mine unchecked); totems fire once. [Doc](../docs/game/projectile-skills.md)
- Vaal Power Siphon/Lightning Arrow totems fire once; Siphon mines unchecked. [Doc](../docs/game/projectile-skills.md)
- Lockstep Cyclone/Vaal Cyclone, Flicker/Vaal Flicker, Whirling Blades, Leap Slam, Flame Dash and Static Strike
  have server timing, repath and deadzone tiers, buff refresh and beam chaining.
  Held aim reaches release skills before the next frame.
  Cyclone's repath frame, path through bodies, `StopAfter` reset and end clip, Incinerate channel hold/cut, and
  Quartz Flask phasing are verified live; the remaining movement skills still need a live check.
- Server tests cover attack, spell and secondary damage limits after conversion for players, monsters and allies.
  Skill restrictions apply to damage over time from triggered bow skills, minion ground effects and several spells.
  Infernal Legion uses burning modifiers and skips hit-only penalties. Party combat still needs a client check.
- Server checks cover ally ailment and debuff conditions, mercenary poison and final-type damage over time limits.
  Exposure from allies does not count as the player's recent exposure.
  Party play and client displays remain unverified.

- Ailments use the source skill and target state. Ground damage and self-damage track damage types and elapsed time.
  Monster hits use the same defences for damage, shield bypass and ailment thresholds.

- Server tests cover attack accuracy, critical hits, suppression and damage rolls against guardians and
  hired companions. They also check reflected damage, exposure, Withered stacks and recovery after a hit.

- Server checks cover shared charges on beasts and timed item bonuses on guardians and mercenaries.
  Expired summons stop contributing to ally bonuses and damage sharing.

- Mercenary duels and hired companions use equipment conditions and attribute bonuses. Server tests cover
  charge changes on combat events, timed recovery from hits and kills, and equipment effects that expire
  when the hireling stops moving or loses an ailment. Party transitions still need a live check.
- Server checks cover minion attack range, conversion and ailment bonuses against changing targets.
  They also cover companion hits and guardian recovery from shield thresholds and overlapping ignites.

- Server checks cover Abyss jewels on guardians, animated weapons and bow clones. Mercenaries use
  their own skill events, Fortification and leech for timed item bonuses. Wild mercenaries now use
  their equipped slots and encounter level for defensive stats and item bonuses.

- Server checks cover guardian gear changes after hits, blocks and charge gains, plus leech, recoup and
  incoming ailments. Party play and client displays still need verification.

- Hired mercenaries use their own position for unique and pinnacle enemy conditions and their own final attributes
  for equipment bonuses. Guardian armour conditions and spectre skill timing were verified in game.
- Server checks cover hired mercenary hit damage from attributes, weapon families and converted damage types.

- Flask recovery, tincture burn and critical-hit rewards now use the event clock and current charge limits.
  Server checks cover delayed frames, mixed recovery and overlapping effects.
  Client timing and party play still need coverage.

- Server checks cover charge thresholds on guardians and hired mercenaries, including bonuses from
  a shield passed to a minion through Necromantic Aegis. They also cover weapon speed, damage conversion,
  critical hits and damaging ailments on minion attacks. Charge expiry during party play still needs live coverage.

- Server checks cover guardian equipment and inherited gloves as enemies enter and leave range. They also cover
  hireling ring reflections, item aliases, weapon hands and level bonuses. Party transfers still need live coverage.

- Server checks cover Fortification expiry and transfer, map Rampage duration, skill-specific modifiers,
  monster replacement and private object replay. Live checks cover a subset of combat.

- Server checks cover repeat bonuses, projectile contacts, timed recovery, conditional minion buffs and socket-specific
  Abyss jewel effects. Parallel volley launch order still needs a rendered client comparison.

- Server tests cover skill-specific reservation and costs, projectile ailments, recovery, and equipment changes on
  existing summons. Converted Reap and Exsanguinate debuffs now use fire modifiers and target fire resistance.

- Server checks cover shared cooldowns, skill modifiers, target conditions and leech (see the combat roadmap).

- Minion damage per five Dexterity uses final Dexterity before the owner receives the 100% or 150% share.
- A monster skill that carries the flask charge removal stat (FlaskChargeNova is one) removes that share of the
  player's current flask charges on an unblocked hit (not checked live).

- Recent Mana payments scale damage, costs, Surge and curses. Indigon caps its spell bonus at 2000%.

- Map charge limits, Snakepit chains and timed combat effects have offline coverage. Live checks are pending.
- Ailment prevention stops reapplication while the first chill or shock still affects speed or damage taken.
- Combat parity (offline verified): stun thresholds, ES 50% avoid, block recovery, and boss freeze action floor.
  Dex evasion ceiling, RT/PT crit bans, dual-wield crit/reach, post-hit Melee Splash, and 33 ms cooldowns apply.
  Weapon swaps guard 250 ms cooldown, keep Vaal souls/min charges, and clear curses; MoM bleed and EB align.
  Hexproof hexes use zero effect with shared curse slots; SkillDotMore, exposure, blockable reflect, and totems run.
  Blocked reflected or Thorns hits count as recent attack or spell blocks; the not-blocked chance is attack-only.
- Server checks cover incoming debuffs, timed effects, impale retention, equipment conversions and tagged skill bonuses.
  Life costs include flat changes after conversion in both admission and skill updates. Live coverage is partial.
- Opt-in compiled quantity formulas (`Formula`, `Quantities`, `CoreQuantities`, `fx_quantities`) preserve retail C#
  defaults under `formula = 'code'` and allow league-scoped runtime and `ModFxData` JSON overrides with `float32`,
  `cbrt`, IEEE-754 double division, and bounded parser depth (574 live formulas across Core, Player, Combat, Content,
  Monsters, Items, Flasks, Skills, and Game modules).
- Audited modifier tables (`fx_modifiers`, `fx_aliases`, `fx_per_attribute`, `fx_item_local`, `fx_skill_stats`,
  `fx_aura_effects`, `fx_rules`) and league-scoped `ModFxData` (`"modifiers"` incl. `counts_as` and `per`) overlays
  drive conditional stats, charge scaling, aura effects, aliases, per-attribute stats, slot-gated item local stats,
  skill-specific stats, area modifiers, projected bundle `fx_rules` (`Bundles.ResolveBundleRules`, `MonsterRules` /
  `Grants` / `AreaGrants` with `include_rules` guard), rule-source/post-trigger hooks
  (`EffectRules.RegisterSourceProvider` / `RegisterPostTrigger`), Blasphemer's Grasp (`all_equipped_elder` +
  `random_ailment`), `cast_on_gain_skill:BlindingAura` (`source_is`), and `#2086` aura radii, Domain 29 monster
  consecration, Eye of Malice, and `taunted_enemy` fixes; recipient `TemporalChainsEffecivenessPlusPct` scales Temporal
  Chains effect, `PanelStats` exposes `VirtualAvoidPhysicalDamagePct`, and `MapEssenceCatalog` rolls Remnant of
  Corruption chances.
- Effect-rule triggers (`area_enter`, `interval`), conditions (`count` min/max/eq, `during_flask` kinds/bases,
  `flask_kind`, strict modeled `self_state`, `source_is` provenance, pre-hit `was_not_chilled_before`, player-only
  `worn_slot`), and owner-scoped `EffectRules.RegisterTrigger` / `RegisterCondition` / `RuleCounterValue` hooks work.
- Supporting fx table audit (`fx_aliases`, `fx_item_local`, `fx_aura_effects`, `fx_per_attribute`, `fx_skill_stats`):
  wired live consumers for Lab skill enchants (Vortex Frostbolt AoE, Steelskin absorb, RF spell damage, Rallying Cry
  buff effect, Lancing Steel pierce, Blade Vortex crit multi, Incinerate stage damage, Shock Nova ring damage,
  Skeleton spawn chance, Bladestorm sandstorm speed, Shattering Steel close Fortify, Smite extra target, Soulrend
  variable Hinder, Arcanist Brand Unnerve, Rune Blast 0.5s/1.5s), added `unaffected_by_damaging_ailments` aliases, and
  extended `ModFxData` (`fx_rules.json`) + `GameData.AddFx*` overloads with atomic rollback and cache invalidation.
- Map stats now cover monster ailments and conversion, player fire conversion and four-second Onslaught on kill.
- Skill modifiers extend Frost Bomb debuffs and Viper Strike poisons and scale Lightning Trap shock and sap.
- Warden shocks, failed freezes and ignite replacement now use their own ailment rules. See the combat roadmap.
- Surveillance increases damage taken around each living totem. Replacing or moving a totem updates its own affected area.

- Unarmed melee attacks apply Rigwald's Curse's claw-speed increase and Seven Teachings' final multiplier. The default
  attack's skill record uses the same speed as the server. Live attack timing remains to be checked.
- Vaal Immortal Call protects the last point of Life from on-kill Life loss while active.
- The player's Vaal Burning Arrow explosion uses the player skill's own radius. [11](../docs/protocol/11-skills.md)
- Aura-dependent recovery, mana-spent charges and the wearer's Withered hit modifiers resolve on the server.
- The equipped weapon and the target's pre-hit ailments govern qualified hit recovery and debuffs.
- Recent critical strikes can grant Tailwind. Glacial Cage counts a player's applied chill intervals once, including
  cold ground, Frost Shield, Frigid Bond and nearby chills. Sadist reads accepted ailments from those same sources.
- Skill payment samples current Shock and Low Life. Kiara's Determination's immunities and Lavianga's Spirit's free
  Mana costs follow the paid effects' clocks, including linked and continuous skill costs at recovery expiry.
- Missing Energy Shield can grant 150% armour to eligible hits. Docs: [20](../docs/protocol/20-damage.md).
- Righteous Providence scales attack and spell critical chance. Docs: [11](../docs/protocol/11-skills.md).
- Random-element physical conversion, Focus modifiers and triggers, and counted-maximum charge parity with
  Maven conversion belts resolve on the server (offline verified; live client check pending).
- Frost Shield and Sigil of Power run staged areas. Docs: [11](../docs/protocol/11-skills.md).
- Supreme Ego changes the caster's aura reservation, effect and recipients. Docs: [11](../docs/protocol/11-skills.md).
- Native keystone damage shifts, charge replacement and Ward rules have server consumers.
- Hostile ground debuffs shift damage over time before the destination resistance. Elemental ground uses the ordinary
  Energy Shield and Mana-before-Life rules, including Eldritch Battery, Divine Flesh and Lightning-specific mana
  mitigation. Legacy chaos ground uses the chaos resource path.

- Limit-exempt hexes keep their own expiry and source when the same caster applies a regular hex.
- Cursed and ignited kill effects use the accepted hit and corpse state. Retained hexes support Asenath's corpse effects.
  Witchbane grants its timed immunity on player kills, and minion curse explosions use the killing minion's damage.
- Hit-kill corpse destruction (`enemies_explode_on_kill` from Axe Mastery / Kitava's Feast, Unhinged, and ignited corpse
  destruction from Pyre / Cremator) removes corpses on lethal hits before death skills or corpse consumers run.
  The destroyed corpse shows a gore burst (Deathrattle's corpse explosion art) for two seconds.
- A shattered non-unique kill leaves no corpse: the monster is removed in the kill frame and a shatter burst sized by
  the monster variety (small, normal, large, epic) plays for three seconds, with any or no Herald of Ice skin.
  Its cast-on-death skills still fire; the attack-on-death Porcupine Goliath spine nova does not.
- Hex Master and Defiled Forces govern curse duration and ailment refresh.
  A completed manual curse can remove the player's active alternative elemental ailments as well.
  Firestorm schedules timed hits.
- Ruthless melee attacks share one use counter across repeats, with separate hit, ailment and base stun bonuses.
- The elevated Conquest modifier avoids stuns during its socketed attack, including repeats and channelling.
- Eldritch Blasphemy inflicts Malignant Madness after continuous aura exposure; overlapping auras do not stack.
- Player curses (monster, strongbox, Harbinger, Doedre pillar, and map hexes) deduplicate per curse type so only the
  strongest active source applies; Temporal Chains uses its buff row, enforces the -75% action-speed cap and
  unaffected-by-Temporal-Chains protections, and updates walk speed on stat publication and removal.
- Shackles of the Wretched reflects applied socketed hexes from direct casts and triggers. Its Blasphemy hexes stay on enemies.
- Rotblood Promise applies curse auras from its socket to the wearer while they are active, including when no enemy is nearby.
- Fog of War uses compatible supports socketed in Kongming's Stratagem, including unlinked supports.
- Horror, Hysteria and Delirium apply their socketed damage multipliers to player skills. Hysteria checks Low Life.
- Linked spells resolve offline. See [linked spells](../docs/protocol/25-gem-supports.md#native-linked-spell-payloads).
- Mjölner triggers a socketed Lightning spell on a hit with that weapon. The triggered spell costs no resources.
- Null's Inclination triggers all eligible socketed minion spells on a kill with the bow. Each pays its own cost
  and has five stored uses with a 250 ms trigger cooldown.
- Kitava's Thirst triggers distinct socketed spells from a qualifying upfront Mana or Life cost, including costs
  paid by other triggers. The helmet's own spells cannot start another batch.
- Scold's Bridle and Tawhanuku's Timing use [upfront skill costs](../docs/protocol/11-skills.md#upfront-skill-cost-effects).
- Squirming Terror rolls for its socketed spell on a credited kill. The spell pays its cost and uses a 500 ms trigger cooldown.
- The Poet's Pen rotates through that hand's socketed spells at the end of its attack, with a 250 ms trigger cooldown.
- Asenath's Mark and Chant rotate through the helmet's socketed spells on the owner's bow attack, with a 300 ms trigger cooldown.
- Maloney's Mechanism rotates through its socketed bow skills on bow attacks. The Replica triggers when casting a spell
  while wielding a bow. Each triggered skill pays its cost and has at least a one-second base cooldown.
- Manaforged Arrows counts Mana spent on direct bow attacks, bow skill placements, and bow attacks triggered by
  other effects such as Maloney's Mechanism and Snipe. Its own triggers cannot charge another Manaforged link.
  Supported arrow-rain skills release through their normal landing and damage rules when triggered.
- Mark Mastery blinds around the live marked enemy in offline tests, using the server's 35-cell nearby blind reach.
- Passive tree effects that run on the server but are not checked in game yet:
  Recovery Mastery's chance to recover all Life rolls on each kill.
  Recovery Mastery pays out its Life regeneration rate every 4 seconds instead of regenerating it.
  Armour and Evasion Mastery regenerates 1% of Armour and Evasion as Life over 1 second every 4 seconds.
  Elemental Mastery stops critical strikes against you from always inflicting elemental ailments.
  Curse Mastery reduces the extra damage you take from critical strikes by cursed enemies.
  Caster Mastery opens nearby chests on spell cast and grants Power Charges while channelling a spell.
  Chaos Mastery takes its share of maximum Life and Energy Shield on Chaos skill use, keeping 1 Life.
  Reservation Mastery's increased duration applies to non-curse aura skills.
  Mace Mastery's double damage chance applies to the default attack and area attack skills that take longer than
  1 second; Molten Strike's melee hit, totem, mirage warrior and projectile attacks do not roll it yet.
  Mace Mastery crushes on hit with maces and sceptres, including attack totem, mirage, Tawhoa's and Devastation hits.
  Stun Mastery grants Adrenaline when you are stunned, for a time scaled by the stun duration.
  Stun Mastery stops hits against you from being critical strikes if you were stunned recently.
  Sword Mastery makes off hand accuracy equal to main hand accuracy while wielding a sword.
  Attack Mastery removes damaging ailments on stance change and adds its stance skill cooldown.
  Retaliation Mastery's cost efficiency, debilitate on hit and random usable retaliation skill apply.
  Arsenal of Vengeance makes damaging retaliation skills usable on every sixth enemy hit.
  Armour and Energy Shield Mastery recovers 5% of Energy Shield over 1 second on enemy physical hits.
  Leech Mastery recoups 25% of damage taken as Life after Leech was removed by filling Life recently.
  Spell Suppression Mastery changes suppression chance and prevented damage per hit suppressed recently.
  Evasion and Energy Shield Mastery grants its Evasion Rating for 2 seconds after Energy Shield recharge starts.
  Retaliation Mastery raises Armour for each different retaliation skill used in the past 10 seconds.
  Physical Mastery's increased Physical Damage applies to hits of skills that cost Life, not their damage over time.
  Cold Mastery makes enemies permanently take increased damage for each second you froze them, up to 50% per player.
  Curse Mastery hinders enemies you curse with 15% reduced Movement Speed.
  Mine Mastery makes each armed mine raise damage taken and lower damage dealt by enemies near it, up to 10%.
  Elemental Mastery's chance to deal 300% of Physical Damage as a random element rolls on each hit that picks a random
  element (attacks, skill, totem and mirage hits), not on kill explosions or warcries.
  Mace Mastery gives Culling Strike to the stunning hits of many skill paths, not all of them yet (some proxy,
  reservation and minion hits, for example).
  Trap, mine, totem, corpse explosion, placed, glove-enchant, mirage and item-triggered hits that now stun by their
  owner's rules use the player's stun chance, threshold and duration modifiers, with or without the mastery, and take
  the weapon's local stun reduction and weapon family.
  Stun Mastery has a 25% chance to stun nearby enemies when you are stunned.
- Trap, mine, Flicker cuts, mirage, Fiery Impact, Tentacle Whip and Void Shot hits keep the weapon's chill, wither,
  blind and maim.
  The projectile hits of totems, traps, mines and mirages do not inflict Hallowing Flame yet.
  Monsters can block trapped and mined attacks and the item attack novas.
- Life recovery that outpaces Righteous Fire, damaging ailments, ground degeneration or Blood Rage keeps Full Life.
  Righteous Fire and the damaging ailments are not checked in game yet.
- Weapon-local Bloodseeker instant Life leech, Elder life gained against blinded enemies and culling against bleeding
  enemies, and Nametaker critical multiplier and instant leech follow the hand that makes the hit.
- Replica Innsbury Edge supplies its local Withered chance to accepted weapon hits on the server. Live checks pending.
- Weapon-conditioned attack damage, bow bleeding, attack ignite and spell poison read their qualifying stats.
  Trap and mine damage, Battlemage, Perseverance, physical reduction bypass and elemental ailment swaps apply offline.
- Offline checks cover incoming ailment restrictions, accrued damage at cleanse, minion poison and replacement timers.
- Acrobatics, The Agnostic, Solipsism, Runebinder, Ghost Dance, Divine Shield, Imbalanced Guard, Wicked Ward,
  Corrupted Soul and Transcendence resolve their defences and drawbacks (not checked live).
  Two-handed melee and mace stun modifiers, and doubled stun duration, apply on qualifying hits.
- Everlasting Sacrifice empties full Energy Shield and raises maximum resistances for four seconds.
- Pious Path mirrors Life regeneration to Energy Shield for allies covered by the creator's Consecrated Ground.
- Ghost Dance and Divine Shield stop Energy Shield recharge, regeneration, leech and instant gains at Evasion or Armour
  (moving Armour while walking), and send the client a 0 recovery rate there so its globe stops at the ceiling.
  Shrine, daemon, essence and Breach hits feed Divine Shield and use a Ghost Shroud.
  "Cannot Recover Energy Shield", "Cannot gain Energy Shield" and the no-recharge map mod stop recharge.
  Feast of Flesh recovers through the shared Life and mana rules (Petrified Blood, Vaal Pact, no mana recovery).
- "Cannot Recover Life or Energy Shield above 50%" from Valdo's Ritual map mod (inside a Ritual) and Executioner's
  Presence (radius 30 debuff) caps every Life and Energy Shield recovery, instant flasks included (not checked live).
  The client's Life rate goes out as 0 at the cap.

- Followers return after repeated blocked steps unless rooted. Server checks cover hit timing and damage shifts.
- Spell-totem summons keep their minion identity instead of inheriting their summoning skill's totem flags.
- Summon totems select eligible corpses and blades, and offerings can target an eligible living zombie.
- Spell Totem Support applies its final damage penalty canonically across area spell totems, Earthbreaker Support
  places slam ancestral totems, channelled spell totems run Flameblast/Blight/Scorching Ray/Incinerate/Storm Burst/
  Divine Ire, Vaal Flameblast and Vaal Blight execute their staged bursts/waves, Ngamahu's Flame and Reliquarian
  trigger Molten Burst on melee hit, Abberath's Hooves runs footstep explosions, and mixed golem casts trim to cap.
- Spell totems cast Storm, Armageddon, Penance and Wintertide Brands.
- Righteous Fire follows moving Crab Totems and burns enemies within reach.
- Spell totems keep their own channel aim and stages for Flameblast, Divine Ire, Incinerate, and Lightning Tendrils.
- Eldritch Battery leaves unpaid shield-bypassing damage on Life when Mana runs out.
- Celestial Mathematics spends Ward on ordinary ground-targeted bow attacks in Lockstep.
- The Crustacean's Call applies Crab Totem Support's damage penalty to hits, damaging ailments, and skill damage over time. Crab totems
  path toward enemies before casting when the spell needs a closer or clear position.
- Held summon casts each raise their minion: the next cast or a walk does not cancel a cast whose mana was paid.
- Animated summons keep object targets, and Vaal sentinel skills accept valid owned targets.
- Ground casts of Raise Spectre account for itemised corpse size. In Lockstep, a missing monster target no longer
  redirects the cast to a corpse at the player's feet.
- Lockstep corpse raises keep the selected corpse through the cast acknowledgement and held retargeting. Animated
  summons use unique and transferred item art. Smiting Guardians publish their impact and Lockstep action end.
- DoT skills publish intermediary per-minute DPS for the skill popup (Fire: Scorching Ray, Righteous Fire, Fire Trap,
  Searing Bond, Flame Wall; Chaos: Essence Drain, Contagion, Blight, Bane, Soulrend, Toxic Rain, Caustic Arrow,
  Death Aura; Physical: Exsanguinate, Reap, Corrupting Fever; Cold: Vortex, Cold Snap, Creeping Frost, Wintertide).
  Death Aura is published in the skill list with linked supports while remaining non-manually-castable.
  The popup uses trap and Spell Totem damage rules and refreshes when timed support bonuses change.
  Fire Trap includes the Hazardous belt bonus while a mine detonation is recent.
  Righteous Fire estimates a new totem's life and shield at the caster's position.
- Unpaid channels end cleanly through the shared release path, and Scorching Ray starts its beam at cast time.
- Bow arrow skills publish and simulate projectile speed through `arrow_speed_+%` without double-counting base bonuses.
- Righteous Fire's enemy burn with linked supports, plus spell damage scaling and maximum-Mana > 0 gate for Arcane
  Devotion. Leaving the area ends the fire and removes its ring and monster marks from the kept instance.
  Docs: [11](../docs/protocol/11-skills.md) §12.
- Vaal Righteous Fire spends souls and sacrifices Energy Shield before Life, with an independent timed burn and
  spell buff.
- Increased and reduced damage over time taken on enemies combine with other damage-taken modifiers for persistent
  damage.
- Monster-hit bleeding and poison share timed damage, avoidance and paid flask cleansing; native QA pending.
- Scorch, Brittle and Sap from chance, crit (Secrets of Suffering) and block sources on monsters; Scorch and Brittle
  on the player; not checked live. Docs: [20](../docs/protocol/20-damage.md) "Scorch, Brittle and Sap".
- Selected worn skills and Cat/Avian/Spider/Crab owners (#504). Docs: [11](../docs/protocol/11-skills.md).
- Embrace Madness from Beacon of Madness and the Delirious bloodline. Losing its active source clears Glorious Madness
  and the Touched debuffs. Self Vulnerability (#504). Docs: [11](../docs/protocol/11-skills.md).
  The Delirious Bloodline's Mania pulses on nearby enemies while affected by Glorious Madness.
- Totem skills with totem_ignores_cooldown ignore their cooldown when cast manually, and
  totem_ignores_vaal_skill_cost makes that totem's Vaal use cost no souls.
- Incoming bleed/poison and qualified Elusive (#504). Docs: [20](../docs/protocol/20-damage.md).
- Divine Blessing (including March of the Legion) pays a one-time cost and grants one temporary Blessing;
  Vaal Haste has a soul-paid temporary aura. Smite/SmiteAltX/Vaal Smite apply area more damage, support strike-spirit
  double hits, and scale Vaal Smite extra targets with aura effect. Renewing the same Smite aura resets its countdown
  and sends any changed skill records and Vaal soul budgets. Smite impacts and Vaal Haste's speed buff are verified
  live; complete build and party parity remain partial.
  Temporary Vaal aura flags now reach self, party, minion and enemy recipients; live party checks remain partial.
- Elemental Hit (melee): chooses one element per swing and filters damage after conversion, then hits the area around
  a successful strike. A pre-existing ailment of the chosen element scales burst radius by `sqrt(2)`. The selected
  element agrees with the supported client's predicted action.
- Static Strike (ordinary): melee hit grants `static_strike_buff` bound to the client's `StaticStrikeNew` action and
  runs data-driven periodic chained beam hits (`Modules/Core/Game/Skill/StaticStrike.cs`, live-verified).
  Gathering Lightning gains a timed stack on melee contact and emits a beam from that contact. Its chain allowance
  and hit and ailment damage grow with the stacks already held. Docs [11](../docs/protocol/11-skills.md).
- Boneshatter (Regular, Complex Trauma, Carnage) and Trauma Support resolve stun pulses, independent Trauma stack
  lifetimes, added physical attack damage and stun duration per Trauma, and physical self-hits. Docs: [11](../docs/protocol/11-skills.md#boneshatter).
- Eternal Blessing suspends other skills' mana reservations while its aura is active and preserves life reservations.
- Guardian's Blessing needs a living minion that shares its support link. The minion takes physical damage over time,
  including when Generosity makes the aura ally-only. The aura ends when the last qualifying minion is gone.

- Leap Slam: landing hits and full-life stuns; recovery cadence awaits a client check. Docs: [11](../docs/protocol/11-skills.md) Â§9a.
  Lockstep players and observers receive the in-range Leap Slam aim, including Groundbreaking's shorter range.
  Other attacks can start at landing, and Predictive repeats use the remaining clip time after skipping startup.
  A rejected Predictive leap stops an unfinished walk at the same cell for the player and observers.
  Leap Slam and its variants (including Groundbreaking) force landing knockback through
  leap_slam_always_knockback_within_range.

- Contagion and Contagion of Subsiding spread on death. Contagion of Transference spreads on hit even while another
  application deals more damage. Death spreads keep the caster and duration left at death. Monsters show the debuff.
  All combat kill paths spread it once; Transference spreads on hit and Subsiding keeps 75% per spread.
- Bane and Bane of Condemnation: independent chaos damage over time and linked Hex application. Damage and duration
  use the Hexes applied to each target. The Bane-specific buff presentation remains open.
- Essence Drain regenerates Life from the active debuff's damage before mitigation. A surviving hit applies it.
  Its projectile bursts where it stops, applying the debuff to nearby enemies without hitting them. Affected
  monsters show the debuff. Contagion spreads it, except for Essence Drain of Wickedness. Desperation drains
  the caster's Life and Energy Shield while its debuff deals damage. Survivors support remains open.
- Mines, traps, channels, and proliferated ignites: mine detonation enforces arming and chain radius, Multiple Traps
  and Locus Mine use line/arc formations, Cold Snap ground expands over time, moving channels stop walking on silence
  retirement, Spectral Wolf/Tiger inherit claw crit mods, Energy Blade reconciles
  on weapon swap, and proliferated ignites preserve increased damage taken and source attribution.
- In shared areas, a minion's lethal ignite credits its summoner while they remain in the instance.
- Enemies whose ignite, chill, freeze or shock proliferates show the client's proliferation art (aura-source buffs).
  Docs: [20](../docs/protocol/20-damage.md#outgoing-chill-freeze-and-shock-on-monsters).
- A player's killing hit inflicts its ignite, bleed and poison on the corpse too; the corpse's ignite proliferates.
- A mine skill grants the built-in Detonate Mines (the D button, kept off the skill bar), sharing the gem's
  cooldown, and each mine is thrown as its own skill's object; a held D survives the detonation flag updates.
- Ice Shot damages enemies in a cone behind the impact. Ice Shot of Penetration applies two sideways cones.
- Lightning Arrow of Electrocution applies its timed strikes to the enemy where the arrow stops.
  Docs: [11](../docs/protocol/11-skills.md) Â§10.
- Weapon shots, body contact and arrow modifiers pass offline checks. [Skills §10](../docs/protocol/11-skills.md)
- Split Arrow and Spark gain extra projectiles from their helmet enchants. Split Arrow of Splitting gains split
  targets, including with Arrow Nova. Verified with +2 helmets in Predictive and Lockstep (3.29.3d).
- Toxic Rain gains an extra pod from its helmet enchant while the helmet is worn (5 to 6 pods, checked live with the
  Toxic Rain gem and with the Toxic Rain triggered by Replica Lioneye's Paws). Not checked: the transfigured Toxic Rain
  gems and Royale Toxic Rain (which cannot be obtained), which share the rule.
- Dual Strike applies its full-life damage and critical chance to each target at contact.
- Multi-strike skills (Double Strike): each strike is its own hit, sharing one critical roll. Either Impaling strike
  can reflect stored physical damage to nearby enemies on a kill.
  Docs: [11](../docs/protocol/11-skills.md) Â§9a.
- Dual wielding: each attack use swings the hand the client picks from its sequence (main, off, mainâ€¦), with that
  weapon's time, damage, critical chance, accuracy and local mods; a hand the skill's weapon list excludes never
  swings, and `skill_double_hits_when_dual_wielding` skills hit with both at once.
  Local stun threshold reduction, and a Mirage Warrior hit's stun and critical multiplier, follow the swinging weapon.
  Shield hits take no weapon value, and both-hand hits still use the main hand's.
  Not checked live.
  swings, and `skill_double_hits_when_dual_wielding` skills hit with both at once. Not checked live.
  The swinging weapon's local stun threshold reduction applies; both-hand hits still use the main hand's.
  swings, and `skill_double_hits_when_dual_wielding` skills hit with both at once. The swinging weapon's local
  stun threshold reduction applies, also in Dual Strike's off-hand-only splash, and a Mirage Warrior's hit takes that
  weapon's class for stun and critical multiplier. Shield hits take no weapon value, and both-hand hits still use the
  main hand's. Not checked live.
  swings, and `skill_double_hits_when_dual_wielding` skills hit with both at once. The swinging weapon's local
  stun threshold reduction applies, also in Dual Strike's off-hand-only splash, and a Mirage Warrior's hit takes that
  weapon's class for stun and critical multiplier. Shield hits take no weapon value, and both-hand hits still use the
  main hand's. Not checked live.
  Docs: [11](../docs/protocol/11-skills.md) Â§4.
- Holy Sweep's hammers hit, with the client's draws: Hammerfalls' waves fall where the client draws them and follow
  attack speed; Holy Sweep's hammers fall on the server's landed hits, all at contact, where the client uses its own
  hit roll and drops them along the swing.
  Docs: [11](../docs/protocol/11-skills.md) Â§9a.
- Combat load: incremental stat/skill caches and per-sweep hit gates cut dense-hit and stat-refresh costs, also with a
  gain-Elusive stat (not checked live);
  pathfinding and entry spikes remain under investigation. Docs: [performance](../docs/dev/performance.md).
- Survivors league, the mod `survivors` in LocalExile-Mods. Docs: [Survivors league](../docs/game/survivors-mode.md).
- Attack-speed admission and projectile speed for gem attacks. Docs: [11](../docs/protocol/11-skills.md) Â§10.
- An attack walks up as far as the client's action does, slams and sweeps by their area.
  Docs: [07](../docs/protocol/07-latency-visibility-movement.md) §5.
- Lockstep travel skills: Flame Dash and Leap Slam skip their start-up only when first used, spells and Shield Charge
  walk up as the client does, and Whirling Blades lands and refuses uses as the client does.
  Docs: [11](../docs/protocol/11-skills.md) §9a and §10k, [07](../docs/protocol/07-latency-visibility-movement.md) §5.
- Skill area and duration scaling: the player's increased area counted once at every area site, type-scoped area,
  supports' more or less area, Duration masteries and warcry and Vaal duration (not checked live).
  Docs: [11](../docs/protocol/11-skills.md) Â§12.
- Lifetap Support and Blood Magic publish converted wire `life_cost` / `life_cost_per_minute` (zeroing wire mana cost)
  so the client spends Life only; Blood Magic also removes all Mana, gives 10% more maximum Life and reserves Life
  instead of Mana. Docs: [25](../docs/protocol/25-gem-supports.md).
- Movement, travel and stance skill cooldowns read their recovery stats.
  Attack, spell, skill, life and curse costs read their efficiency.
  Support and triggered-skill cooldown timers read cooldown recovery and map and Ultimatum modifiers (not checked live).
  Not covered: minion, golem and Mercenary timers, fixed intervals, ward-based recovery on some triggers.
  Mark waivers, Cannibalistic Rite, the Covenant and Rathpith Globe use the server's resource admission.
- Vile Reinvigoration grants Energy Shield regeneration during the recent-kill window (checked offline).
- Energy Shield skill costs (Energy Blade, Wild Strike of Extremes, Replica Covenant) and Eldritch Battery: costs paid
  from Energy Shield first, hits past it to Life, its Mana share taken from it, 50% less recharge (not checked live).
  Transformer, Reciprocation and Battery Staves spend available Energy Shield before Mana for their socketed skills.
  Eternal Youth redirects recharge to Life and reduces regeneration and total Life leech. Immortal Ambition
  prevents shield recharge and regeneration and redirects retained Life leech at full Life ([15](../docs/protocol/15-progression.md)).
  Docs: [20](../docs/protocol/20-damage.md).
- Area skills include their dedicated knockback chance on accepted hits (checked offline).
- Bow arrow counts from bow and quiver modifiers. Docs: [11](../docs/protocol/11-skills.md) Â§10,
  [RE count inputs](../docs/re/projectiles/count-stat-inputs.md) Â§3.
- Explosive Arrow adds fuses on terminal contacts. Two players shared one fuse pool in the native client check.
  The first fuse sets the blast deadline, and reaching the fuse cap detonates it early.
- Forbidden Rite and Soul Sacrifice lob chaos explosions and apply their caster-specific backlash (checked offline).
- Ensnaring Arrow tethers a surviving final target until it leaves the anchor's radius. Its projectile attack
  damage taken modifier does not multiply with each additional tether.
- Tornado Shot's terminal secondary arrows and Cloudburst's landing volley.
  Docs: [11](../docs/protocol/11-skills.md) Â§10,
  [RE terminal geometry](../docs/re/projectiles/tornado-geometry.md).
- Kinetic Bolt's zig-zags (including multi-projectile volley parity). Docs: [11](../docs/protocol/11-skills.md) Â§10.
- Mirage Archer spawns non-blocking on the client (`Positioned.blocking = false`, `flags1 0x08`) so it does not trap
  player movement onto diagonals. Its attacks select the nearest eligible target within 80 cells through the area grid.
  Docs: [11](../docs/protocol/11-skills.md) Â§10.
- Ice Nova of Frostbolts expands from up to two nearby Frostbolts. Linked Spell Echo adds a wave on those same bolts
  for one mana cost. Docs: [11](../docs/protocol/11-skills.md) Â§9a.
- Beast companions apply Multistrike repeat and Melee Splash modifiers to hits and damaging ailments.
- Greater Spell Echo scales the damage and area of repeated minion spells. Awakened Spell Echo can double the final
  repeat's hit damage.
- Double Strike of Momentum gains stages per started pair of swings, including Multistrike repeats. The stage counter,
  attack cadence and skill panel follow each gain and reset on movement.
- Glacial Hammer's third strike amplifies Freeze duration from hit damage, and strikes shatter frozen non-unique
  enemies already below one third life. Shattering guarantees the critical roll of every third consecutive strike.
- Petrified Blood. Docs: [20](../docs/protocol/20-damage.md) Â§2i.
- Shared Mana/Recoup and Blind from Whisperer's nodes. Docs: [Whisperer](../docs/game/whisperer.md).
- Selected supported-spell panel. Docs: [11](../docs/protocol/11-skills.md) Â§9.
- Percentage attributes, attribute-scaled pools and defences, and inherent-bonus prohibitions.
  Docs: [11](../docs/protocol/11-skills.md) Â§4, [13](../docs/protocol/13-items.md) Â§2d,
  [20](../docs/protocol/20-damage.md#player-energy-shield-2026-10-25).
- Weapon-local damage and timing; wand/claw/dagger added ranges, Varunastra, Fan of Blades, Eclipse Solaris and the
  Ritual boots' accuracy lightning. Docs: [20](../docs/protocol/20-damage.md) Â§2a-2b.
  Hits and panels share attack coefficients, typed weapon passives and each hand's added damage per attribute.
  Attack-only ignite chances and the bow skill's ailment multiplier act at contact;
  further skill-specific inputs and native checks remain open (#368).
- Projectile framework: one 30 Hz runtime for gem and bow projectiles. Fork sends its two children at the client's
  -/+ 45 degrees.
  Frostbolt's acceleration affects its flight distance and contact timing.
  Docs: [framework](../docs/game/projectile-framework.md), [client research](../docs/re/012-projectile-execution.md).
- Wall of Force intercepts allied projectiles until expiry or depletion, supplies a same-side chain, and keeps the
  wall's damage penalty on the flight.
- Flame Wall applies its wall and lingering burns. Allied projectiles gain added fire damage and carry the lingering
  burn to targets they hit.
- Frost Wall and Encroachment expand in timed sections, damage and displace enemies under the wall, and clear their
  walk blockers on expiry.
- Voltaxic Burst uses a 26-cell base radius plus the gem's added radius.
- Arcane Might (#364). Docs: [Arcane Might](../docs/game/arcane-might.md), [20](../docs/protocol/20-damage.md) Â§2c.
- Ruthless and Hardcore rules per connection. Docs: [league modes](../docs/game/league-modes.md).
- Grace Period on area entry. Docs: [11](../docs/protocol/11-skills.md), "Grace Period on combat-area entry".
- Ice Spear uses a distance-based second form, and Splitting's children enter it at contact. Trarthus Spectral Throw
  returns to its trap site.
- Spectral Helix uses the client's stepped spiral and reverses at terrain. Trarthus starts each spiral at its
  triggering trap.
- Elemental Hit of the Spectrum bursts around a successful projectile hit and counts ailments on each victim.
  Prismatic clones burst with their own radius and rolled element.
- Venom Gyre catches returning blades, releases them with Whirling Blades and replenishes them during the Vaal buff.
- Vaal souls (#308), including passive gain from Soulwick outside soul gain prevention,
  Vaal Ground Slam's radial wave, Vaal Fireball, Vaal Spark and Vaal Discipline (allied recharge).
  Delayed kills grant nearby party souls at the killer's cap regardless of loot bonuses (client check pending).
  Vaal Ground Slam and its mercenary variant are warcry-exertable via vaal_skill_exertable.
  Vaal Fireball's launched spiral continues while walking. Pending launches end on death and stay ended after revival.
  Vaal skill duration modifiers lengthen Vaal Molten Shell and Vaal Spark. [11](../docs/protocol/11-skills.md)
  Vaal skill duration lengthens the shocked ground of the player's Vaal Lightning Trap.
  Added projectiles lengthen the spiral, one projectile per release.
  Added projectiles lengthen the spiral, one projectile per release. The client draws the spiral itself from the skill
  record's final projectile count, which includes the spiral's own projectiles (live 2026-12-24).
  Vaal skill duration also lengthens the shocked ground of Vaal Lightning Trap.
  Vaal skill duration also lengthens the life of Vaal Spark's projectiles.
  A mercenary's Vaal Lightning Trap shocked ground takes Vaal skill duration too.
  Vaal skill duration also lengthens Vaal Cleave's executioner and stolen-modifier buffs.
  Vaal skill duration also applies to Vaal Lightning Warp's delay, cast directly or by a proxy.
  Added projectiles lengthen the spiral; skill duration modifiers reach Vaal effects and delays.
  Triumvirate Authority's socketed Vaal damage modifier applies to hits, ailments and skill damage over time. Its soul
  refund modifier rolls on an affordable use and preserves the normal soul gain prevention. Its mitigation bypass
  and lucky damage rolls apply to socketed Vaal hits. Its on-use modifiers grant Elusive without refreshing an existing
  instance, and Tailwind for four seconds while the used skill's source remains equipped.
  Vaal Sacrifice leaves up to one life and energy shield per use. Vaal Temptation replaces that use's prevention with
  stacking physical damage over time.
  Docs: [27](../docs/protocol/27-vaal-souls.md),
  [Behemoth](../docs/game/behemoth.md).
- Cold Snap and Royale Cold Snap leave chilled ground with cold damage over time and grant Frenzy Charges according to
  their gem stats.
  Vaal Cold Snap casts; its ground follows the caster and grants a Frenzy Charge each second an enemy is in it.
  Both land at the last visible cell when aimed past a wall, and the ground uses the worn skin's art.
- Vortex and Royale Vortex leave a timed damage and chill area after the hit on direct or placed casts.
- Tectonic Slam uses a forward fissure with seeded branches.
  Contacts advance along each branch and one use can contact each target once.
- Sunder and its variants step their wave on the client's 250 ms clock and time victim shockwaves.
  Earthbreaking keeps overlapping uses, and Trarthus can redirect at enemies and terrain.
- Ice Crash lands in three timed circles with one contact per enemy.
  Cadence uses the swinging hand's radius and requires two compatible weapons.
- Consecrated Path and its Endurance variant select a target near the aim, land at contact, and create timed ground.
  The ground radius scales with the skill's area of effect (not checked live).
- Earthshatter and both variants resolve travelling fissures and spikes triggered by slams, warcries or the timer.
- Bonespire Support raises bone spires on supported self-used warcries.
  The player's slams detonate the spires and inflict bleeding.
- Perforate resolves repeated Blood spikes and single-hit Sand rays.
  Duality adds spikes for four seconds after a stance change.
  Bloodshed always uses its slower, wider Blood sequence.
- Ground Slam's forward wave scales with area and gains more damage near the player.
  Area attacks publish their final radius.
  Volcanic Fissure hits along its path and launches landing projectiles at the end.
  Snaking hits along each leg and erupts, seeking a reachable target outside the previous eruption's hit set.
  Gem melee swings keep their hit over a queued Move.
  Docs: [11](../docs/protocol/11-skills.md) Â§9a.
- Lacerate and its variants resolve two forward waves at their animation contacts. The overlap can take both hits,
  and stance changes update the native angle and Blood Stance bleeding modifiers.
- Cleave hits in a forward semicircle. Quality counts nearby enemies up to the radius cap, Cleave of Rage
  needs an axe and sword pair and adds reach at its Rage thresholds, and Vaal Cleave grants Executioner and
  stolen rare-monster modifiers on rare or unique kills.
- Shield Crush and Shield Crush of the Chieftain use their three ShieldBash wave events. Each enemy can be selected by
  the centre wave and one side wave. Docs: [11](../docs/protocol/11-skills.md) §9a.
- Purifying Flame variants hit along their path and at the impact, create Consecrated Ground and only hit fresh targets
  on Consecrated Ground with the shockwave. Self, triggered, totem, trap and mine casts share the same targeting rules.
- Wave of Conviction resolves a travelling cone with the strongest elemental Exposure. Trarthus contacts once on each
  leg of the ring. Each caster's new wave replaces its previous one.
- Crackling Lance resolves its beam geometry, native Intensity, proxy casts, and Disintegration Shock cap.
- Manabond resolves its mana-based cross and base Lightning Damage on direct, triggered, and placed casts.
- Heavy Strike and Trarthus confirmed-hit particles/audio, with typed and critical melee feedback. Single-clip Heavy Strike stances use their ACT contact.
  Docs: [11](../docs/protocol/11-skills.md), "Hit effects".
- The Heavy Strike helmet enchant's Double Damage chance also applies to Vaal Heavy Strike, Heavy Strike of Trarthus
  and the Heavy Strike hits of Mirage Warriors and Tawhoa's Chosen. Not checked live.
- Seismic, Ancestral, Infernal and Battlemage's Cry grant their timed buffs to the caster and nearby allies.
- Infernal Cry exerts six melee attacks and triggers Combust on the first melee hit of each attack.
- Infernal Cry marks enemies for a timed fire explosion; the shared explosion helper applies global added damage,
  flat crit chance, skill scaling and on-hit effects. Docs: [11](../docs/protocol/11-skills.md) §10i.
- Battlemage's Cry triggers one linked spell on each of five exerted attacks' first melee hits, with the spell's cost.
- Shockwave supports spend a stored use on a melee hit; Void Shockwave chains across hops up to its chain cap with
  hit-once repeat tracking.
- Pyre Support triggers successive flame pillars on supported melee hits against already ignited enemies.
- Limbsplit and The Cauteriser trigger their own Gore Shockwave on a melee hit with at least 150 Strength.
- Poison hits and spread use increased Poison Duration. Viper Strike of the Mamba applies one poison per hit
  to a target with no active poisons. Unnatural Strength grants minions conversion and Wither on hit.
- Intimidating Cry applies War Bringer's exertion count and carries the spent exertion
  to the attack's melee and projectile hits for Overexertion. Docs: [11](../docs/protocol/11-skills.md) Â§10i.
- Seismic Cry gives six melee slams more area after release, independently of the timed armour buff (predictive and lockstep).
  The client's slam records carry that more area while the slams are exerted, so their art grows with the hit.
- Ancestral Cry gives eight melee strikes two additional targets after release, independently of the resistance buff (predictive and lockstep).
- Exerted attacks publish the client's `display_num_empowered_attacks` counter per warcry and apply passive/item
  exerted-attack modifiers across slams and strikes.
  Automation and Autoexertion trigger eligible instant spells (including Arcane Cloak, Withering Step, Berserk,
  Corrupting Fever, Plague Bearer, Frostblink, Banners without auto-cancel or double cost, Signal Prey, and Bladefall
  of Trarthus) with linked counts, toggle buffs, reservations, and area carry.
  [Live Lockstep runs](../docs/dev/performance.md#post-kill-lockstep-latency) covered Frostblink, Signal Prey and Choir.
- Strike targeting: spirit strikes and the previous location. Frost Blades and Lightning Strike resolve their extra
  melee contacts and projectile volleys. Docs: [11](../docs/protocol/11-skills.md) Â§10d.
- Passive enemy auras. Docs: [11](../docs/protocol/11-skills.md) Â§10e.
- Passive-triggered skills: Ancestral Commander's Spirit chieftains.
  Docs: [11](../docs/protocol/11-skills.md) Â§10f, [20](../docs/protocol/20-damage.md) Â§2e.
- Player minions: Conviction novas, Multistrike, Ruthless and Melee Splash. Docs: [11](../docs/protocol/11-skills.md) Â§10h.
  Infernal Legion causes self-burn and burning damage nearby. The only living minion receives the linked
  Companionship reduction against self-burn. Minion Instability explodes a living minion at Low Life. Meat Shield
  scales that hit and its ignite against enemies near the player. The explosion uses flat damage,
  gained chaos, guaranteed critical strikes, Concentrated Effect and the marked prey multiplier.
  Holy Relic novas resolve on the triggering hit. Their recovery excludes the caster and uses the
  strongest active source. Reapers dash to distant enemies and resolve each part of their combos.
- Minion Instability applies linked Culling Strike to the explosion hit, with the same 10% threshold as melee hits.
- Beast companions apply Ruthless hit, ailment and stun modifiers every third supported melee use.
- Life Recoup. Docs: [20](../docs/protocol/20-damage.md) Â§5.
- Master Toxicist, Call to Arms, chaos pair resistances, chaos Energy Shield opt-out; Mana Recoup before Ward.
- Ancestral Commander defences. Docs: [Ancestral Commander](../docs/game/ancestral-commander.md),
  [20](../docs/protocol/20-damage.md) Â§4.
- Aura restoration bootstrap fix. Docs: [11](../docs/protocol/11-skills.md), "Aura restoration bootstrap correction".
- Aura lifecycle: town suppression, restoration, and auras kept through death. Docs: [11](../docs/protocol/11-skills.md), "Aura lifecycle".
- Aura presentation: distinct art, and source and received buffs together.
  Docs: [11](../docs/protocol/11-skills.md) Â§13.
- Ordinary aura expansion: Determination, Grace, Anger, Hatred, Wrath, Zealotry, Malevolence and Envy.
  Docs: [11](../docs/protocol/11-skills.md) Â§13.
- Watcher's Eye modifiers for Pride combat, elemental and critical penetration, Grace blind, Haste debuff expiry,
  and Clarity mana recovery apply while the matching aura is active. The legacy Zealotry modifiers apply to
  owned Consecrated Ground and grant Arcane Surge when creating it.
- Flesh and Stone (Sand Stance scaled by self buff effect, excluding generic aura effect) and Blood and Sand.
  Royale Precision, Vitality, Clarity and Blood and Sand use their own gem values.
  Docs: [11](../docs/protocol/11-skills.md) §12.
- Passive-granted skills and Summon Elemental Relic.
  Docs: [11](../docs/protocol/11-skills.md) §13, [Paladin](../docs/game/paladin.md).
- Critical hits summon wolves from Pack Mentality or the Cleave/Reave weapon passive, and tigers from Huntleader.
- Item and passive Raise Spiders share corpse selection and recheck the granting source on each release.
- Radiant Crusade's Sentinel of Radiance arrives when the summon cast releases in Standard and Ruthless.
- Spirit Chieftain Leadership scales with allocated tattoos of its own tribe.
- Honoured Alliance rolls one of ten Spirit Chieftain grants. Their on-kill effects share the Spirit cooldown.
- Barkskin supplies the stack visual's previous count and resumes Bark gain after four seconds without an enemy attack hit.
- The Shattered Divinity ascendancy passive summons the Greater Harbinger of Directions with its projectile buffs.
- Equipment-granted Bear Trap, Wintertide Brand, Decoy Totem, Smite, Frostblink, Summon Stone Golem, Convocation,
  Enduring Cry and Intimidating Cry use their existing skill actions. A restored golem retains its equipment source.
- Bloodbond's Blood Offering consumes up to four corpses and grants minion damage and life regeneration
  based on life sacrificed.
  Spell Totem uses its own life, and support traps and mines can apply the offering.
- A self-cast Bodyswap of Sacrifice moves to a living target at contact and resolves spell damage at both endpoints.
  A selected damageable minion is destroyed and contributes a separate secondary explosion.
  Totems, traps and mines use their own departure point, and linked triggers move the player.
- Doryani's Touch uses the gloves' unarmed lightning damage and requires both hands to have no weapon.
- Lightpoacher can earn Spirit Charges on kills with an equipped Abyss Jewel. An accepted skill use can spend a
  live charge to launch Spirit Burst.
- Approaching Flames from Annihilation's Approach toggles Flame-Touched, its Adrenaline and its fire damage.
- Summon Skeletons' cooldown modifier also applies to both transfigured Summon Skeletons gems.
  Not checked live.
- Owned minions: relics, chieftains and the 17 golems; a dead golem stays dead unless Liege of the Primordial resummons
  it (live check pending). Docs: [11](../docs/protocol/11-skills.md) §10h.
  Mindless Aggression and minion area mastery scale minions. Fresh Meat grants timed Adrenaline and Wakened Fury.
  Ice Cyclone leaves chilled ground along the minion's path; Chaos/Meteor golem hazards scale with typed DoT/duration
  modifiers, Maelström omits cascade, Scavenging empowers at full life, and socketed-golem buff/speed/ES mods apply.
  Scavenging casts a bone cascade only when a consumed corpse empowers it, one cascade each time (live check pending).
  Flame Golem of the Meteor lands on clear terrain within its summoner's skill range.
- Straight minion projectiles need a clear shot. The Wretched Defiler spectre fires its timed spiral and supports Spell Echo and Returning Projectiles.
- Hydra spectres fire Barrage in sequence ([minions](../docs/protocol/11-skills.md#10h-player-minions-that-fight)).
- Spectre roars grant native charges ([minions](../docs/protocol/11-skills.md#10h-player-minions-that-fight)).
- Blood Demon Pride ramps per enemy. Spectre proximity, low-life, construct and `movement_velocity_cap` rules apply.
- Itemised corpses can be raised as spectres; shared minion auras deduplicate buff icons and apply ally bonuses
  (including crit multiplier and lucky lightning). Arena Master, Pale Seraphim, Perfect Hulking Miscreation, Conjuror
  of Rot, Forest Tiger, Warlord, and Primal Thunderbird use their spectre abilities. Animate Guardian shows its gear
  in the read-only equipment panel.
- Chains of Command weapons can strike up to recall distance. Roster links wait for the minion's create.
- Fallen permanent spectres keep their slot and show a Dead Spectre buff and orb until they recover at full life
  in a new area.
  See [minions](../docs/protocol/11-skills.md#10h-player-minions-that-fight).
- Wraithlord counts socketed Ghastly Eyes ([minions](../docs/protocol/11-skills.md#10h-player-minions-that-fight)).
- Holy Strike summons weapon copies ([minions](../docs/protocol/11-skills.md#10h-player-minions-that-fight)).
- Holy Relic nova reaches allies ([minions](../docs/protocol/11-skills.md#10h-player-minions-that-fight)).
- Behead steals one rare modifier from a player melee weapon strike kill and refreshes it on supported hits.
- Communion adds flat physical damage to supported spell hits per living permanent minion.
- Standard and Royale Summon Phantasm Support use their own trigger chances and gem levels.
- Phantasmal Might follows active Phantasms ([minions](../docs/protocol/11-skills.md#10h-player-minions-that-fight)).
- Equipped summons use active sources ([minions](../docs/protocol/11-skills.md#10h-player-minions-that-fight)).
- Link skills affect allies in the same instance.
  Linking back replaces the original link between the two players.
  Their ongoing costs and death penalty stop at the duration or range deadline.
  Hired Mercenaries receive Destructive/Soul/Vampiric Link (with ES sync and leech-rate caps), Link5 charge sharing,
  Field Medicine flasks, and linked-only non-curse auras (not checked live).
  Live-tested in predictive and lockstep.
  Docs: [11](../docs/protocol/11-skills.md) §13, [Paladin](../docs/game/paladin.md#link-skills).
- Saved aura toggles. Docs: [11](../docs/protocol/11-skills.md), [21](../docs/protocol/21-hideouts.md).
- Spells disabled (Devout of Gruthkul). Docs: [11](../docs/protocol/11-skills.md) Â§10j.
- Passive blind aura. Docs: [11](../docs/protocol/11-skills.md) Â§12.
- Passive-granted footstep skill (Abberath's Fury). Docs: [11](../docs/protocol/11-skills.md) Â§12.
- Charge gains on stun, skill use and target state, supports' own chances, Ralakesh's Impatience counts-as-max
  Current*Charges/Elusive, Malachai's Loop max-Power self-shock, loss triggers, cannot-gain and maximum-replacing
  mods (not checked live). Docs: [11](../docs/protocol/11-skills.md) §15.
- Frost Blades of Katabasis checks its primary strike reach and selects one enemy before supported extra strikes.
- Lightning Strike resolves its melee hit and secondary projectiles.
- Infernal Blow charges detonate on expiry or the sixth charge, and marked corpses explode in a separate radius;
  Immolation charges the attacker.
- Poison contact uses the captured damage for the target's active ailments and vines, and reads recent poison at impact.
- Pestilent Strike spreads poison damage left at death as a chaos debuff even if a cleanse follows a lethal ignite.
- Lightning Strike of Arcing resolves the melee strike and the bolt's escalating chain damage.
  Docs: [11](../docs/protocol/11-skills.md).
- Molten Strike and its Zenith and Vaal versions: a melee hit that launches magma balls from the struck enemies, and
  Zenith's fifth-attack buff. Docs: [11](../docs/protocol/11-skills.md) Â§10d.
- Wild Strike and Extremes resolve contact and follow-ups. See [projectile skills](../docs/game/projectile-skills.md).
- Rain of Arrows, Blast Rain and Toxic Rain resolve individual landings, including their Royale gems.
  Toxic Rain pods slow, deal chaos damage over time and burst. Concentrated Effect scaling and owner/proxy
  damage restrictions await a client check.
  The arrows fall before they land, and Toxic Rain's pods grow and burst, for every skill effect.
  The arrow the client flies up is stood in for by the falling art; Rain of Arrows and Blast Rain shoot nothing up.
- Rain of Arrows of Artillery lands along the shot direction; Saturation lands in expanding pairs around the aim.
- Blast Rain of Trarthus applies a burn on the single arrow's landing hit and on targets its forward fire wave reaches.
- Storm Rain and its transfigured gems leave arrows that fire periodic area hits between their endpoints.
- Conflagration leaves arrows that detonate near the caster, setting off adjacent arrows and applying a burning debuff.
- Kinetic Rain variants land delayed area hits. See [projectile skills](../docs/game/projectile-skills.md).
- Explosive and Poisonous Concoction land area hits and spend charges for their attack bonuses. Bouncing chains along
  the ground.
- Thunderstorm blinds inside the storm, grows while occupied, and releases Thunderburst on a timely full-stage exit.
- Voidstorm from supported rain landings grows and blinds enemies until its owner enters and detonates it.
- Windburst triggers after the owner walks the required distance and hits with a supported attack,
  releasing piercing projectiles that burst at expiry.
- Hiveborn Support summons temporary cold-attacking minions after the player's supported offering succeeds.
- Kinetic Fusillade and Detonation track player-relative hover offsets, clamp at cap cleanly, and fire in sequence.
  See [projectile skills](../docs/game/projectile-skills.md).
- Kinetic Instability supports place Kinetic Flux on the linked wand attack's killing hit or, for Greater,
  its critical hit.
- Scourge Arrow and its Royale variant plant pods on release based on channel stages; Scourge Arrow of Menace plants
  a pod per arrow. See [projectile skills](../docs/game/projectile-skills.md).
- Somatic Shell absorbs other hits and transfers on depletion. Its own skill damage bypasses existing shells.
  See [projectile skills](../docs/game/projectile-skills.md).
- Caustic Arrow stops at the aimed point and leaves caustic ground there and on each enemy it hits: chaos damage over
  time that does not stack and takes the projectile supports' damage modifiers.
  The ground is the art's pieces laid over the radius, for the worn skill effect; the layout is the server's own.
  Only the default, Celestial and Tentacles grounds fade in and out.
- Projectile modifiers and named projectile skills. Docs: [framework](../docs/game/projectile-framework.md),
  [skills](../docs/game/projectile-skills.md), [20](../docs/protocol/20-damage.md) Â§3.
- Soulrend and its Spiral variant turn toward nearby enemies ahead and renew a non-stacking chaos debuff along each
  flight. Spiral releases each projectile on its own timed angle.
- Pact of Ghorr empowers eligible self-cast damage-over-time spells. Casting a different empowered spell raises
  Hunger's trigger rate. Fleshrend flies periodically and stacks physical damage over time and increased damage over
  time taken.
- Pact casts grant timed Afflictions. Unholy Accomplice grants Boons in their place and improves Pact casting and
  recovery speed. K'Tash empowers the next damaging Vaal spell, reducing its soul gain prevention and refunding its
  spent souls. Lycia empowers the next three hand-cast channelling spells and triggers Heaven's Scourge during the
  channel and again on release; the skill panel shows its more damage while it lasts.
- Beidat empowers eligible non-Vaal, non-Brand hand-cast spells with radial projectiles, spiral areas or additional
  beam chains and increases the corresponding hit and ailment damage. A Pact's empowered-spell count shows on its
  skill icon, and the client draws the empowered cast, e.g. Divine Retribution's spiral (Beidat verified live). A Pact
  any trigger can cast (a Trigger Socketed Spells crafted weapon, Cast when Damage Taken, Cast on Critical Strike, ...)
  is triggered, empowering the casts after the triggering one, and cannot be cast by hand (wand verified live).
- Bow and wand attack gems without a projectile row (Frenzy, Puncture, Power Siphon) fire the held weapon's
  projectile (not checked live). Docs: [skills](../docs/game/projectile-skills.md).
  Frenzy gives one Frenzy Charge per use and its more attack damage and speed per charge.
  Puncture always bleeds, for its skill duration and with its more bleeding damage.
  Power Siphon fires one projectile at each of the nearest enemies ahead, with its per-Power-Charge criticals.
- Doomfletch's weapon physical gain reaches attacks as separate fire, cold and lightning damage.
- Equipment modifiers scale from final attributes, Oskarm uses final Accuracy for attack critical chance and
  its item-local Assassin's Mark level for qualifying hits by the wearer, and
  Mask of the Stitched Demon uses full maximum Energy Shield for Life regeneration.
  Deathmarked triggers level 30 Assassin's Mark from the player's qualifying attack critical strikes.
- Unique weapon and totem skills: Crab Totems follow their owner with published movement speed and Lockstep guards,
  The Dancing Dervish populates its sword model/stance/attack actions, and Starcaller triggers Starfall rain on melee
  critical hits (live client checks partial).
- Minion stat inheritance covers Cold/Lightning-to-Chaos conversion, elemental-as-extra-chaos, blind immunity,
  tri-elemental ailment chance, Golem scale, Spectre stats, ES chaos-bypass/ignore-resistance flags, and skill-scoped
  Threshold Jewel projections (Spark, Ethereal Knives, Glacial Cascade, Glacial Hammer, Zombie Slam).
- Eldritch combat implicits: Extinguish on hit (`extinguished` row 2055, blocks all Elemental Ailments for 4 s),
  glove Rage on attack hit (shared 0.5 s on-hit cadence), Unholy Might 3 s on kill, retaliation AoE Fire on hit,
  Tempest Shield buff effect, 50% more Global Accuracy Rating, and attribute/Fortify/during-flask stat implicits.
- Blink Arrow and Mirror Arrow create their clones at arrow contact, with the native attack and projectile timing.
  Blink Arrow, including the Royale gem in an existing save, moves the player in the same update and leaves its clone
  at departure.
  Clones use arrows, arrow rain or elemental shots.
  Lightning Warp queues teleports and hits both endpoints, carrying Sacrifice from spell release.
  Eligible spell triggers skip the cast windup and use the same delayed teleport queue. Moonbender’s Wing grants
  a Warp that uses the weapon’s hit, the spell’s cost and its built-in trigger cooldown. The legacy grant casts manually.
  Bodyswap selects a corpse first on an untargeted cast and uses the explicit valid target when selected.
  Both ends deal spell damage and a consumed corpse adds a separate fire hit.
- The Runesmithing fire enchantment triggers socketed fire spells from hits by its weapon. Seven Teachings triggers
  socketed spells from unarmed melee critical strikes. Both cycle eligible sockets and pay each spell’s cost.
- Festering Resentment adds its rolled spell block chance in the active off hand.
- The triggered spell poison modifiers shared by Festering Resentment and the Reliquarian apply on projectile and area
  spell hits. They grant guaranteed poison and allow other damage types to contribute independently.
- Misty Reflection backs away from the aim and leaves a taunting copy. A hostile hit or damaging ailment that kills
  the copy applies its four-second area debuff. The copy wears the player's equipment and uses the native mist visual.
- Instant skills, shared Blink and Guard cooldowns (a guard skill cast from the bar as well as one a trigger releases),
  opt-in warcry sharing and cost admission, Bladefall of Trarthus and both Frostblink hit and chill areas, with clear
  landings across terrain gaps, walk-only door crossing (prison grates via layer-1 sight barriers) while stopping before
  solid walls and projectile-blocking doors with the 5-cell minimum displacement check, Flame Dash 25/60-cell sight-line
  and fallback clamping, pre-cooldown admission, and burning-ground segment DoT, sight-aware movement landing fallback,
  monster-blocker landing slide, and cooldown refreshes after `0x01ce`.
  In Lockstep, manual and automated Frostblink refresh after the frame when a Move follows the blink.
  Ordinary Frostblink keeps its rarity-based cooldown recovery bonus from enemies at both ends of the teleport.
  `Frostblink of Wintry Blast` (`FrostblinkAltX`) teleports at cast contact with 32/42-cell IceDash clamping, hits both
  ends at 20 base radius without chilled ground, scales hit damage per 5% target chill and removes chill on hit
  (verified live).
  Legacy Star of Wraeclast grants Illusory Warp, which leaves chilled ground at both ends of a cast and checks
  layer-1 sight before spending mana or cooldown. Newly generated amulets grant Frostblink.
  Royale Frostblink uses its own cooldown and recovery values, and Royale Dash respects attack-in-place reversal.
  Quickstep crosses terrain with clear sight, stops short of enemies and applies its Presence-based recovery on use.
  A guard's bar entry is held at the
  skill's own cooldown with a zero recovery rate while its buff runs and counts at the character's recovery after it, as
  the official client shows. The held entry is published before the instant action so the client skips its press
  prediction, and a stat-only skill refresh (a guard or self buff starting/ending) no longer rebuilds the skill bar; a
  skill-list refresh during the buff (movement, conditional item stats) re-publishes the held entry, since the client's
  skill replacement would otherwise refresh its zero-rate entry: the ring does not sweep or replay on the first press or
  while moving (#1127).
  A stat-value-only skill refresh (flask, charge, aura, Rage) sends one `0x01b4` per changed stat set, not the whole
  list. Cooldowns refresh separately and predictive bar restores follow the frame with the Actor update.
  Blink cooldown refreshes use the same gem copy as the shared debit.
  Docs: [11](../docs/protocol/11-skills.md) §9, §11.
- Vaal Immortal Call: 100 souls, its 60 s cooldown, 8 s of soul gain prevention, a duration from the Endurance Charges it
  discharges, and Life held at 1 while the buff runs. Docs: [11](../docs/protocol/11-skills.md) Â§11, Â§12.
- Vaal Molten Shell: soul-paid armour and hit absorption, fire reflection each second and on removal, and a single
  active guard buff with separate Vaal and regular cooldowns.
- Vaal Sweep repeats its attack and knocks back eligible enemies. Vaal Lightning Warp damages and moves nearby
  enemies without moving its caster. Vaal Ancestral Warchief slams, leaps and grants its owner more melee damage
  while active. Offline checks cover the server's timing, damage and movement.
- Steelskin, Immortal Call and Molten Shell cast by hand start the triggered guard buff; a running or recovering
  guard refuses the next before its cost. Immortal Call also sends its cast art, whose sound events are the
  activation sound an instant skill's own 0x1ce does not play. Docs: [11](../docs/protocol/11-skills.md) §12.
  Immortal Call reduces physical and elemental damage over time for the portion of each tick within the buff's duration.
  Steelskin clears existing bleeding and grants bleeding immunity for its duration. Molten Shell and its Vaal variant
  use a 15-cell base radius and centre reflected damage on the caster when the guard explodes or pulses. Arcane Cloak
  spends current Mana for hit absorption and added lightning damage until the guard ends.
- Phase Run: movement speed and Phasing last longer per Frenzy Charge consumed. Dash, Link casts, instant
  location skills and trap or mine placement switch to the melee damage buff after a successful use.
  See [skill protocol](../docs/protocol/11-skills.md).
- Crushing Fist, Glacial Shield Swipe, Swordstorm, Eviscerate and Shield of Light open a use window on block.
  Swordstorm deals eight timed dual-weapon hits. Glacial Shield Swipe advances a forward cone.
  Eviscerate advances two waves that can each hit a target.
  Shield of Light sends a forward cone and waves from nearby allies in tile entry order on its first contact.
  Crushing Fist fixes its ground position on the first animation contact and hits on the following slam contact.
- Bloodscent applies its Rage grant to the weapon that landed the hit (checked offline).
- Blood Rage: attack speed and Frenzy Charge chance include helmet enchantments; buff effect scales the buff stats and
  physical degeneration, which follows maximum Life and Energy Shield and applies damage-taken/DoT-taken modifiers.
  The buff grants physical attack life leech; a kill refreshes it (not checked live).
  Docs: [11](../docs/protocol/11-skills.md) §12.
- Auras, reservation, Pride, heralds (Herald of Thunder's bolts drawn in the worn skin; walls block them;
  Herald of Ash's on-kill explosion drawn at the burning's radius) and
  permanent spell buffs, including Mana-Infused Staff's fixed reservation and block wave and Spellslinger's linked
  reservations and wand triggers (several Spellslingers at once, including triggered cast-time cooldowns).
  Stasis Prison frees Temporal Rift and the Malevolence roll of Aul's Uprising frees Malevolence, even with Blood Magic.
  Lost Unity grants Herald of the Hive, with its own reservation, per-Herald damage bonus, `herald_of_the_breach` stat
  conditions, ailment-driven pulses on the retail Virulence decay curve, and shatter/exposure on hit despite
  `never_any_ailment`.
  Herald secondary hits share ignite spread, penetration, cull, leech, stun, Hextouch, Elemental Overload, HoP on-hit
  summons, and Virulence; HoP physical-more scales physical-origin ailments, HoA burn scales only DoT/burning, HoT
  picks random targets, Herald buffs truncate, and Reservation Mastery excludes enemy auras.
  Lone Messenger applies 100% more Herald hit damage to combat and panel (#2434); Tempest Shield requires a shield;
  Herald and secondary-damage crit (panel and combat) apply weapon-conditional global crit chance/multiplier (#2469).
  Purity of Elements blocks Scorch/Brittle/Sap; Temporal Rift scopes CDR locally with 20q, 250 ms cast and life sync.
  Docs: [11](../docs/protocol/11-skills.md) §13.
- Animated equipment, including Self Reflection. Docs: [11](../docs/protocol/11-skills.md) Â§10h.
  Animated Guardian keeps its equipment on death and is unavailable in that non-hideout instance.
- Skitterbots with The Arkhon's Tools (not checked live): the third bot, whose aura Scorches, and the bots' auras on
  their own player too, Profane Proxy's hex included.
- Skitterbot gem bots that are defensive (e.g. Meat Shield) seek only within 30 of the player (not checked live).
- A golem, summoned or reservation minion whose move leg is cut waits no longer than the leg (not checked live).
- Summons: quality, source recovery, spell repeats, and enemy-seeking undamageable Skitterbots; mines and traps
  Revenants consume nearby allies, Smiting Guardians use Smite, and Slamming Zombies attack between slams.
  (including Fire Trap proxy stats, detonation aim, burning-enemy bonus, throw clamping, and lockstep timing).
  Locus Mine keeps close mines armed and aims detonated volleys at the player.
  Smoke Mine detonates once per sequence, teleports to the selected mine on a clear sight line, and releases two
  blinding clouds and a timed movement-speed buff. A blocked sight line still allows the clouds and buff.
  Invention scales trap and mine area and damage for each whole second before triggering, including placed Contagion.
  High-Impact Mine applies stacking double-damage chance against enemies in range of armed mines.
  Mine throws check reservation before paying or spending a cooldown. Multi-mine throws use the available room and replace the oldest mines only as needed.
  A sequence starts at the nearest ready mine (including newly thrown mines mid-air), chains in range, and Skitterbots
  yield to mines already scheduled for player detonation. Active traps and mines report their live HUD counter.
  A trap triggered by a Skitterbot counts as triggered by an enemy for its trigger effects.
  Blastchain scales damage by the number of mines already detonated in the same sequence.
  Blastchain, High-Impact and Locus Mine Supports derive reservation from the linked skill's base mana or life cost.
  Reservation efficiency applies to those mines separately from the cost of throwing them.
  Fire Trap shows a fire patch for the burning ground's lifetime.
  Only the strongest overlapping burn applies.
  Fire Trap and Blasting have a base radius of 15 cells.
  Traps with an additional trigger chance can rearm once and stay in the placement limit while rearming.
  Explosive Trap and Shrapnel resolve their timed secondary explosions at the client's seeded positions.
  Ice Trap resolves both timed rune rings. Hollowness skips the central blast and uses its larger runes.
  Flamethrower Trap resolves repeated hits along its rotating flames. Stability holds the flame directions fixed.
  Lightning Spire Trap uses timed, seeded strikes with variant-specific frequency and beam counts.
  Seismic Trap sends timed fissures with small bursts and an endpoint explosion. Swells releases one wave.
  Siphoning Trap links to the closest eligible enemies, chilling them and applying its cold damage over time.
  The owner regenerates life and mana based on affected enemies when the gem grants regeneration.
  Docs: [11](../docs/protocol/11-skills.md) Â§10h.
- Bladefall scatters lingering blades on walkable ground within each eligible volley,
  including mine, totem and triggered casts.
- Blade Blast shows a burst at each detonation and chains through up to 50 blades
  across direct, triggered and proxy casts, honoring retention.
- Blade Blast of Unloading consumes up to ten orbiting blades in a sequence of expanding blasts.
- Blade Blast of Dagger Detonation adds eligible weapon damage to its nova, including on spell totems.
- Blade Vortex stacks individually timed blades on the caster, scales its pulse with the blade count, and supports
  repeats, triggered casts, spell totems and a held key; one blade buff draws the ring with the blade count and a
  counter icon, and its pulse reaches monster bodies and stops at walls.
  Its panel counts no final repeat critical bonus.
- Vaal Blade Vortex pursues nearby enemies and hits periodically from direct casts and paid spell totems.
- Ball Lightning of Static places a finite stationary orb for self-casts, damage triggers and mines.
- Ball Lightning applies repeated bolts with one hit interval per target and release. Orbiting steers one orb along
  a widening spiral, checks clearance at each grid step and shares the client's seeded launch speed for hand casts.
  Static places a finite orb for self-casts, damage triggers and mines and uses the same hit interval.
- Frost Bomb variants use their crystal duration and pulse or detonation behavior.
  Forthcoming scales hits and damaging ailments independently by duration, including traps, mines and totems.
- Detonate Dead variants share one 60-cell corpse walk across direct, trap/mine and spell-totem casts; Vaal's
  22-corpse chain is one-shot per spell-totem proxy; Cremation proxies use caster snapshots, Volcano needs no corpse.
- Direct, totem, trap, mine and trigger casts share execution-context capability checks and one profile; unsupported
  proxy combinations refuse before cost/cooldown. Vaal Arc, Ice Nova, Storm Call, Firestorm, Detonate Dead, Rain of
  Arrows, Flameblast, Blight, Cold Snap and Lightning Warp execute through totem/trap/mine proxy recipes; Flame Dash,
  Frostblink/Wintry Blast, Lightning Warp, Blink Arrow and Mirror Arrow execute through movement proxy recipes.
- Dark Bargain traps/mines use the one-point device life policy; placed Flame Surge applies its burning-hit and
  burning-ground mechanics; Brandsurge is refused in trap/mine/totem proxies. Execution-context audit
  (`scripts/re/execution_context_audit.py`) covers 561 active effects across nine contexts with representative
  weapon loadouts (weaponless results recorded separately) and 0 unexplained gaps.
- Cremation variants place finite geysers and resolve their corpse and impact effects.
- Unearth pierces along its flight and creates a usable Bone Archer corpse at the landing.
- Corpse Walk creates ordinary or eligible Spectral Corpses with elapsed walking while its item grant is equipped.
- Damage and stun triggers aim at the hit source when known. Arc of Surging keeps an eligible target through its
  delayed split.
- Trigger payloads share one capability registry across CWDT, CoC, CwC, Melee Kill, stunned/death/block/item,
  Automation/Autoexertion, bow triggers, Spellslinger, brand and linked sources; unsupported routes refuse explicitly.
  Cold Snap, base Frostblink, Flame Dash, Phase Run, Withering Step, Ambush, Detonate Mines, Corrupting Fever,
  Berserk, Righteous Fire variants, Blood Rage, Exsanguinate of Transmission and Dark Bargain trigger through it.
  Hextouch, Mark on Hit, Vixen's Entrapment, Eternal Apple, Snipe and socketed Flame Dash share registry releases;
  socketed Flame Dash and action-announced triggers (Focus, linked/item announcements) emit the 0x02c8 ground
  segment, while unannounced triggers skip the segment record when no matching 0x01ce action exists; triggered
  Frostblink applies cooldown recovery. Base Blink Arrow and Mirror Arrow clone attacks execute through the summon
  route when triggered by Manaforged Arrows/Maloney's Mechanism or an item support, while Channelled Snipe refuses
  clone-arrow attacks explicitly.
- Lightning Conduit protects Shock within the cast area until contact, scales its hit with the target's Shock, and
  consumes that Shock on hit. Conduit of the Heavens selects up to its own target limit.
  Server checks cover Shock ownership through pulls, equal replacements and interruption before contact.
- Shock Nova releases a ring and a larger nova, including when cast by a totem, trap or mine. The ring applies the
  skill's shock chance, and the maximum shock modifier applies to both contacts. Triggered, it draws both in the
  worn skin.
- Flame Surge hits forward and uses an existing ignite for burning ground. Combusting uses the ignite it inflicts,
  with its own creation interval.
- Glacial Cascade uses the same burst pattern for hand casts, spell totems, traps and mines. Its normal and Royale
  final bursts are larger and cannot knock back, and earlier bursts limit knockback against unique enemies.
- Dark Bargain of Trarthus tracks Ruin on the caster. The seventh stack consumes it, sacrifices life and adds base
  chaos damage to that release.
- Arc cannot chain straight back. Arc of Oscillating can, while Arc of Surging turns chain modifiers into more split
  targets. Spell totems, traps and mines use their linked Arc variant. Vaal Arc branches twice without reusing targets
  and grants a timed Lucky Arc buff.
- Hexblast and its variants keep their primary target, hex-gated splash and hex consumption when cast by spell totems.
- Summon Reaper of Eviscerating follows its owner, consumes allies and attacks on recast.
- Predator targeting, Feeding Frenzy buffs, aggressive Skeleton Warrior dashes, defensive targeting and Meat Shield proximity damage.
  Target selection and committed minion hits check visibility and untargetable encounter phases.
  Active Herald of Agony crawlers (with `herald_of_agony_buff_drop_off_speed_+%`) and Herald of Purity sentinels follow
  the current Congregation-scaled limit.
  Herald of Agony grants 2 Virulence for a poison while at 0 stacks and 1 for each poison after that.
  Docs: [11](../docs/protocol/11-skills.md) Â§10h.
- Minion equipment rules: limits, restrictions, Triad Grip, Speaker's Wreath, Alberon's Warpath, and on-hit ailments.
- Absolution and Dominating sentinels, Phantasms, direct Vaal Skeletons and Vaal Absolution/Domination ascensions
  (including Congregation limits and Vaal Absolution's `-70%` less DoT/ground damage taken).
  HUD minion counter icons (`PlayerMinionsChange`) now publish for all active player minion types, and a placed totem
  is listed under `TotemMinion` until it dies (not checked live). The active and permanent minion counts
  (`number_of_active_minions`, `number_of_active_permanent_minions`) count the same minion roster, with a permanent
  minion being one without a duration.
  Owned minions are created as the official servers send them; a raise removes its corpse, and a raise with no corpse
  in reach is refused before its cost is paid (not checked live).
  A summon that ends in play dies where it stands, and its body is removed 21 frames later (not checked live).
  Docs: [11](../docs/protocol/11-skills.md) Â§10h.
  Vaal minion casts linked to a totem, trap or mine support are refused before spending souls or starting an action.
- Ascended Absolution plays Emerge and hits nearby enemies at the slam event once per ascension.
- Ascended Dominance Sunder advances a widening wave and emits weaker shockwaves from enemies hit by that wave.
- Removable player buffs can be right-click cancelled via C→S `0x4b` (Grace Period, Shrines, guards, auras, Arcane
  Surge, phasing; non-removable debuffs rejected; not checked live). Docs: [11](../docs/protocol/11-skills.md) §12.
- Native knockback hit presentation (`0x1af` bit 11 + `u3c`/`u3e`), totem directional `HitAngle`/`HitCode`, `0x1b0`
  `ActionResultFlag` encoder, and chance-based instant cooldown reset sync (`0x50cd`/`0x52e2`; not checked live).
  Docs: [11](../docs/protocol/11-skills.md) §5, §9, §10g.
- Predictive/monster `0x1ae` channel end, Divine Ire `0x233f` stages, Flame Dash `0x2c8` segment (not checked live).
- Paid stationary Predictive channels continue with an unchanged aim; moving channels retain the aim timeout.
- Blood of Corruption grants Gluttony of Elements. Its timed Vaal aura converts elemental damage into Life recovery,
  grants curse immunity and prevents soul gain while active.
- Incremental `0x00c6` flask charges, `0x0174` item-use results and 0x00bb/0x00bc/0x01c9/0x01ca/0x02d9 encoders.
- Vaal Animate Weapon transforms eligible melee drops and landed Bladefall of Trarthus blades into temporary unique weapons.
- Conversion Trap temporarily changes the triggering enemy's allegiance. Converted enemies can attack hostiles,
  and unique enemies are immune.
- Bear Trap's single secondary hit immobilises the target, then applies a decaying slow and trap/mine hit vulnerability.
  Skewers impales with its secondary hit and shares the killing-blow reflection.
- Blade Trap and its variants sweep with two blades, with their own rotation count or duration and a shared
  per-target hit interval.
- Hexes and marks: Punishment Debilitate on cursed enemy hits, elemental hex 20q duration, unique-boss hex effect
  stat (Pinnacle innate penalty removed in 3.20), Marks, Mark on Hit, Impending Doom, Cursed Ground, Hex Bloom,
  Hextoad Bursting Toad and Royale hexes/marks. Docs: [11](../docs/protocol/11-skills.md) §12.
- Doedre's Skin lowers the wearer's curse effect. The legacy socketed support lowers only the effigy's Hex effect.
- Penance Mark spawns hostile, level-matched Shackled Phantasms on hit, with a shared one-second interval per target.
- Pacify uses a fixed expiry rate and prevents the cursed enemy's outgoing damage during the last 40% of its duration.
- Totems: Rejuvenation, Arc, projectile spells, supported summons, ballistas, Shockwave, Devouring and Decoy Totem
  (ordinary monster AI, honouring `totems_cannot_evade`), with totem limit, range, duration and Lockstep placement
  timing. Eligible placements can summon two totems. Skill bars without a saved attack-in-place mask use each skill's
  default.
- Devouring Totem gives the owner Life and Mana leech instances at its gem values for each corpse consumed.
- Transfusion grants the closest nearby non-capped minion a Soul Eater stack per 200 Life spent on supported spells.
- Retained Royale Rejuvenation Totem gems grant the regeneration aura at their own per-level rate.
- Retained Royale Artillery Ballista gems place a bow totem whose mortar volley uses the gem's own arrow count and
  range.
- Siege Ballista of Trarthus places a formation within the active totem limit. Each totem fires once at the placement
  aim and then expires.
- Shockwave Totem of Authority centres each nova on its owner's position when the cast releases.
  A lockstep non-spell totem placement's hold takes the client's own Move, as GGG's servers do.
  A Focused Ballista totem fires only when due with an owner attack it has not spent.
- With `nova_spells_cast_at_target_location` (Astral Projector), Shockwave Totem's nova goes off on the nearest
  targetable monster in its range instead of around the totem.
- Searing Bond totems burn enemies along their links, and Searing Bond of Detonation leaves a timed area burn at cap.
- Artillery Ballista's mortar volleys, including Cross Strafe and Focus Fire (checked offline).
  Docs: [11](../docs/protocol/11-skills.md) §10g.
- Ballista and Spell Totem Support totems take the client's model for the skill, Rain of Arrows places as a ballista,
  and players walk through their own totems and minions, which still block enemies.
- Minions inherit spell suppression chance and the minion damage over time multiplier from their owner.
- Server checks cover temporary ailment defences on minions, reserved monster life, charge transfers,
  zone membership and the expiry of grants from overlapping sources.
- Holy Flame Totem and its Ire variant use their native projectiles. Leaving the area retires totem objects and their
  ground effects.
  Docs: [11](../docs/protocol/11-skills.md) Â§10g.
- Passive self buffs. Docs: [11](../docs/protocol/11-skills.md) Â§12.
- [World effect rules](../docs/dev/combat-effect-rules.md) drive flat, per-level and percentage recovery of Life, Mana
  and Energy Shield when the player kills an enemy, Onslaught and basic percentage-based charge gains on kill and their
  shield, dual-wield, frozen-enemy and poison-count variants, item-granted marks on hit and Svalinn's socketed spell on
  block.
  Recovery rules also cover ignited, chilled, shocked, frozen, poisoned, cursed and Withered deaths, pool losses on
  kill, and on-block recovery, buffs and debuffs with per-actor active rule sets.
  Player and hostile monster skill hits share the Frenzy and Power charge rules.
  The separate Power-on-hit roll is player-only.
  Ice Bite uses the same frozen-kill rule for a player and a supported minion; the killer gains the Frenzy Charge.
  The unified effect-rules engine adds general triggers, actions (`summon`, `projectile`, mercenary-safe `item`,
  `area`, and data-driven `curse` `"effect"` for `curse_flammability_on_block`), `item_self`/`item_target`/`area`
  grants, `fx_reads_as`, `effect_skills`, `effect_buffs`, `587` audited `fx_quantities` formulas, and league-scoped
  `ModFxData` (`fx_rules.json`) overlays (verified by unit tests; not checked live).
- Skill casts and AoE sweeps run through the decomposed `SkillCastContext` pipeline reusing scoped gem/player stats.
  Fourteen Harvest alt-quality weapon and armour enchants are wired with per-hand local weapon crit and range.
- Onslaught on kill and from a Silver Flask. Docs: [13](../docs/protocol/13-items.md) Â§8a.
- Rampage and Soul Eater from item stats, with Soul Ascension's souls from hits on rare and unique enemies.
  Rampage's own stun keeps the repeat stun immunity of bosses and uniques.
  Docs: [11](../docs/protocol/11-skills.md) Â§12.
- Stats: the client's stat keys and the player's base pools, plus item-requirement stats (`main_hand_weapon_type`,
  `virtual_*_for_requirements`), dual-wield snapshot sync, and light radius virtual stats (`virtual_light_radius_+%`,
  `virtual_blind_does_not_affect_light_radius`; new virtuals not checked live).
  Docs: [11](../docs/protocol/11-skills.md) Â§4, Â§8, Â§14.
- Ground and monster targeting use Spectral Throw’s projectile reach in both network modes. Bow and wand attacks,
  steel skills, Cobra Lash and Venom Gyre use their action’s reach. Attack in place suppresses the approach.
- Attack speed passives and attack timing.
  Lockstep: an action during a strike's walk-up or swing starts from the client's cell; cost pays before the 0x1ab.
  Docs: [11](../docs/protocol/11-skills.md) Â§4.
- Spell cast timing (#192). Docs: [11](../docs/protocol/11-skills.md) Â§9.
- Selected spell hit damage panel (#188). Docs: [11](../docs/protocol/11-skills.md) Â§9 and Â§14.
- Critical strikes. Docs: [11](../docs/protocol/11-skills.md) Â§5.
- Overcapped-resistance modifiers. Docs: [11](../docs/protocol/11-skills.md) Â§4, Â§5 and Â§12.
- [Projectiles](../docs/game/projectile-framework.md) support lockstep shots, returns (including lobbed landings after
  ground chains and transfigured Eye of Winter), geometry and monster mortars.
  All 103 geometry effects matched the client projectile, speed and radius. See [skills](../docs/protocol/11-skills.md).
  Held Tornado Shot stayed under 33.33 ms across 2,249 server frames in double-Legion Dunes (#2134).
- Combat: server-side damage, monster AI and player hit recovery. Real and synthetic enemy hits share recent-hit,
  attack/spell block, suppression, charge and automatic-flask event bookkeeping.
  Blocked monster hits retain flask charge gain from being hit.
  Real and synthetic blocks recover Life, Mana and Energy Shield before damage, with shared recovery caps
  (Safeguard's flat Energy Shield on spell block included; live check pending).
  Incoming player stuns and block recovery cover melee, ranged, spell and non-physical hits with 50% ES stun avoidance.
  Melee thorns return damage to melee attackers, and Ring 3 equipping and stats require `enable_ring_slot_3`.
  Docs: [11](../docs/protocol/11-skills.md) Â§5â€“6.
- Critical-strike elemental resistance rules (Inevitable Judgement). Docs: [20](../docs/protocol/20-damage.md) Â§4.
- Client Buff descriptor research (#370, #466, offline only).
  Docs: [report](../docs/re/client-buff-descriptor-consumers.md).
- Damage model: packets, conversion, ailments, penetration and player ES. Player ailments from ordinary hits,
  boss skills, ground and reflection share recent-freeze, automatic-flask and movement notifications.
  Native boss ailment chances and modifiers feed the ordinary hit application, with one avoidance roll per kind.
  Shield ailment avoidance also applies to boss-rule and self-inflicted ailments.
  Docs: [20](../docs/protocol/20-damage.md),
  [Gambler](../docs/game/gambler.md), [Polytheist](../docs/game/polytheist.md).
- Continuous life and mana recovery.
  The mana globe still predicts equipment loss when Soul Catcher or a Mana Siphoner blocks recovery (offline tested).
  Docs: [20](../docs/protocol/20-damage.md), "Continuous resource updates".
- Consecrated ground while stationary. Docs: [13](../docs/protocol/13-items.md) Â§8a,
  [Paladin](../docs/game/paladin.md).
- Taunt can restore life. Intimidate and Maim retain the inflicter's modifiers until each effect expires.
- Enemy auras, Unnerve and Wither apply to monsters. Garb of the Ephemeral prevents nearby enemies’ crits from players,
  Mercenaries and Animate Guardians.
  Docs: [11](../docs/protocol/11-skills.md) Â§12, [Paladin](../docs/game/paladin.md).
- Cyclone and Cyclone of Tumult convert extra melee strike range into increased area.
  Tumult gains and loses stages on the area clock, with per-stage radius and attack speed; the per-stage movement
  speed applies in lockstep only, as a predictive client does not slow down.
  Docs: [11](../docs/protocol/11-skills.md), "Cyclone area updates".
- Player-cast Blade Flurry and Blade Flurry of Incision with aimed acquisition, paid stages, and release strikes.
  Docs: [11](../docs/protocol/11-skills.md#blade-flurry).
- Both Charged Dash gems channel in place, hit along the steered path and release a final wave. Only the base gem teleports.
  The normal gem moves to a legal landing; the Projection variant stays in place.
  Docs: [11](../docs/protocol/11-skills.md#charged-dash-projection-and-release).
- Void Sphere and Rending pulse while active, pull non-unique enemies, apply distance-scaled Hinder, and consume
  corpses on death in their area.
- Hydrosphere recasts move one sphere per player.
  It drenches enemies along its path, applies cold and lightning Exposure, and pulses using its current ailments.
  A projectile hitting the sphere takes its per-hit damage rolls and exerted damage into the ailment check.
  Rampage daemons' and animated weapons' shots pass through it, as minions' hits cannot reach the sphere.
  Not checked live.
- Tornado absorbs projectiles while travelling, then chases enemies and reflects part of the absorbed damage.
  Elemental Turbulence chases from release and can keep three tornadoes active.
  An absorbed hit takes the projectile's per-hit damage rolls and exerted damage.
  An absorbed Rampage daemon shot rolls as its enemy hit does, with no player damage roll, and not after its streak.
- Galvanic Field grants a buff that the player's next Shock consumes.
  Its attached field fires timed beams with per-enemy cooldowns.
  The base gem scales from the triggering Shock.
- Player-cast Divine Ire zaps a limited number of nearby enemies while building stages. Release uses the current aim
  and the gem’s beam or burst, with independent hit and damaging ailment multipliers.
- Player-cast Stormbind paints runes that Hinder until they expire or explode. Rune Blast spends mana to improve
  them and detonates a connected field on release. The Teleportation variant can land on the targeted rune.
- Orb of Storms splits periodic and lightning-use bolts. Squalls strikes on placement and moves to a struck enemy.
- Player-cast Flameblast gains paid stages and explodes at its aimed location on release. Celerity also explodes at
  maximum stages, and Contraction loses radius as it stages.
- Player-cast Lightning Tendrils follows the channel aim, with gem-specific strong pulses and Escalation radius growth.
- Player-cast Blight applies independently expiring damage layers and Hinder, scaling with spell/area/Infused
  Channelling/ascendancy DoT multipliers; Contagion carries Blight of Contagion layers.
- Player-cast Scorching Ray steers while held, scaling with spell/Infused Channelling/Inspiration multipliers,
  monster size beam width, and Fire Exposure at its stage limit.
- Player-cast Incinerate builds paid stages, widens and lengthens while held, and releases an igniting wave.
  Expanse releases a wider-ranging, slower wave. Venting sustains a longer cone without a release wave.
- Player-cast Storm Burst emits independently timed orbs that jump with the aim while held. Repulsion jumps away.
  Releasing the channel detonates active orbs with `1 + per_jump * remaining_jumps` scaling.
- Wither pulses follow the channel aim. Players and spell totems apply Hinder and separately expiring Withered stacks.
  An applicable resistance penalty follows its Withered application, with only the strongest active penalty in effect.
- Channel-dependent item modifiers follow the player's active channel through release, interruption and skill removal.
- Self-targeted spells, including Convocation and corpse offerings. Docs: [11](../docs/protocol/11-skills.md) §9a.
- Winter Orb and its spell totems build independent stages, use additive-only cast speed for projectile frequency and
  a 16-cell base radius, and fire mortars stopped by terrain. A totem's stages decay when it loses its target. Black
  Zenith starts its cooldown on placement. Docs: [11](../docs/protocol/11-skills.md) §9a.
- Dark Bargain runs its skeleton-chain path in all cast contexts; placed devices cannot sacrifice their last life point.
  Docs: [11](../docs/protocol/11-skills.md) §9a.
- War, Dread and Defiance Banner (including `defiance_banner_aura_effect_+%`) spend melee Valour to plant a local aura
  for players, minions and mercenaries. Newly spawned enemies in radius receive banner masteries on the next update.
- Brand system: Storm Brand (+ Indecision), Armageddon Brand (+ Volatility, Recall), Penance Brand (+ Dissipation,
  Conduction), Wintertide Brand, Arcanist Brand, Brand Recall and Brandsurge with attachment, limits, Swiftbrand
  cadence, `ActiveSigil`/`magma_pustule`/`immolation_brand_burn` buffs and `SigilDisplay` counters.
  A delayed frame settles activations and Wintertide damage through each brand's actual expiration.
  Conduction removes its spread energy on teardown and keeps the shared monster stacks visible to area observers.
  Storm Brand beams retain live endpoints; Wintertide intensity tracks stages. Indecision switches every 0.3 seconds.
  A brand whose enemy dies returns to its cast or recall position.
  Base Penance Brand and Brand Recall were exercised against Amarissa in Predictive and Lockstep on the
  3.29.3d DX12 client. Conduction spreads energy from each energised enemy to a nearby one via its data-driven radius.
  Arcanist Brand requires a supported trigger executor for each linked spell.
  Recalling a brand supported by Foulgrasp creates hands that detonate once when an enemy enters range.
  Docs: [11](../docs/protocol/11-skills.md).
- Prismatic Burst triggers on a supported player attack hit and rolls one element using squared attributes and Combat Focus.
- Enemy hits trigger Avenging Flame on supported totems, scaling fire damage with the totem's maximum life.
- Sacred Wisps take their lifetime from the linked summon skill and preserve their shared limit when switching attacks.
- Snipe (`channelled_snipe` gem and Assailum) charges stages and fires on release. Interrupting the channel clears the
  stages.
- General's Cry (`generals_cry` + variants) uses `WarcryPowerAt` (1 power per corpse, minimum-10 and monster power
  scaling) to summon non-blocking Mirage Warriors. Solo checks covered summon and attack positions, delayed contacts and
  debuff ownership. Full co-op ownership and visibility checks remain pending. Docs: [11](../docs/protocol/11-skills.md).
  Autoexertion runs base General's Cry without extra native actions in both modes.
- Mirage Warriors give transfigured Cleave, Reave, Molten Strike, Shield Crush, Earthshatter and Consecrated Path
  the same area shape, projectile pattern or teleport as the player's use.
  Tawhoa's Chosen does the same for transfigured Earthshatter and Ground Slam.
  Mirage Warriors and Tawhoa's Chosen launch the magma balls of Molten Strike and Zenith from their struck target only:
  none if it evades or blocks, even when other enemies are hit. If the sweep does not reach that target,
  they launch from the enemy hit nearest the aim.
  The player's extra Strike targets also launch balls; the mirages pick no extra ones.
  Mirage Warriors and Tawhoa's Chosen do not apply Molten Strike's fifth attack.
  Mirage Warriors do not apply Reave stages.
  Each Mirage Warrior strike with Reave of Refraction converts to a random element, like the player's use.
  the same area or projectiles as the player's use.
  Tawhoa's Chosen does so for Earthshatter.
  Not checked live.
- Mirage Warriors use transfigured Cleave, Reave, Molten Strike, Shield Crush, Earthshatter and Consecrated Path,
  and Tawhoa's Chosen transfigured Earthshatter and Ground Slam, with the player's shape, projectiles or teleport.
  Reave of Refraction converts to a random element on each Mirage Warrior strike.
  Both launch Molten Strike and Zenith balls from their target, or the hit nearest the aim if not swept.
  Both mirages' area-tagged Strikes also hit the approached target beyond the sweep radius
  but within the approach's start reach.
  Not applied: Molten Strike's fifth attack and extra Strike targets (both), Reave stages (Mirage Warriors).
  Not checked live. Docs: [11](../docs/protocol/11-skills.md), "Brands, Snipe and General's Cry".

- Frozen Legion and Rallying spend stored uses per placed statue; each statue steps inward and attacks once with
  Frozen Sweep.
- Whirling Blades selects targets along its resolved slide and hits them in travel order.
  Targeted Predictive uses preserve the landing for observers near walls, pending a live check in moving packs.
- Suspend in Time records up to three manual non-channelled spell casts and replays them from sand mirages.
- Flame Dash deals direct spell hits along its departure, travel segment, and landing.
- Hexblast prioritizes hexed enemies when untargeted/triggered and removes a hex only from the primary target.
- Hexblast and Hexblast of Contradiction (`all_damage_can_ignite_freeze_shock`) can ignite, freeze and shock with
  their chaos damage; the chaos damage counts toward the ignite's burning damage.
- Spell Cascade applies flanking curse waves in staggered steps (0.10 s / 0.20 s) for overlap and Vixen's timing.
- Leech per-minute display truncates integer rates and shares fractional carry between instant and periodic recovery.
- Triumvirate Authority rolls three distinct modifiers from its 13-modifier Vaal support pool.
- `CastSocketedSpellsOnShockedEnemyKillUnique__1` triggers socketed spells when killing shocked enemies.
- Alchemist's Mark resets its per-player timers on area change; Blight replaces weakest stacks at cap; Galvanic Field
  triggers from non-hit player shock sources as well as hit shocks.
- Server checks cover hired mercenary gear conditions, socket bonuses and Abyss jewels. Hit checks cover the
  attacking hand, per-skill bonuses, enemy conditions, critical hits, damage rolls, penetration and suppression.
- Server checks cover mercenary avoidance, block, armour, damage taken and recovery limits.
- Mercenary companions spawn temporary bow clones on Blink Arrow / Mirror Arrow (`BlinkArrowMercenary`,
  `MirrorArrowMercenary`) with hidden minimap icons across creation, replay, cap replacement and expiry.
- Mercenary duels: Wrath adds flat lightning to attacks; Divine Ire converts once, channels ten stages and releases;
  Conflagration arrows detonate nearby with spread scaling and supported extra arrows (not checked live).
- Garb of the Ephemeral's ally action-speed floor reaches players, minions, Mercenaries and Animate Guardians.
- Sign of the Sin Eater moves the elemental ailments of hits on allies within 6 metres to its wearer, a player,
  Mercenary or Animate Guardian (`AilmentRedirectAura.cs`).
  Checked live 2026-12-23 for chill: a player takes it for their minions, and an Animate Guardian keeps it off them.
  The chill on the Guardian itself, Mercenary wearers, party members and the other ailments are not checked live.
- Player ailment and debuff icons (ignite, chill, freeze, shock, scorch, brittle, sap, impale, blind) show with their
  durations (not checked live; `PlayerElementalAilments.cs`, `RuleAilments.cs`).
- Delirium `AfflictionSplit*` monster grants resolve their native `AfflictionSplitDemons` varieties via
  `alternate_minion`, and `GeometryTrigger` monster skills resolve child `GrantedEffect` subskills generically.
- Mana-Infused Staff resets its block wave cooldown across area changes and catches inward-moving enemies; Cursed Ground
  triggers Doom Blast on hex removal and marks Bursting Toad costs as triggered; Bodyswap uses native radius and emits
  corpse explosion art; Exsanguinate chain range uses floating-point scaling; Divine Ire beam includes caster origin,
  Void Sphere skips knockback-immune/untargetable targets, Hydrosphere syncs ailment visuals on hit, and Tornado skips
  untargetable chase targets.
- Item Impending Doom (Scorn, weapon trees, Hungry Loop): Doom Blast on cast, totem, cursed-ground hexes; Scorn seen.
- Co-op-broadcast map ground patches (burning, desecrated, chilled, shocked, and Consecrated Ground monster
  regeneration with `CannotRecoverLife` checks and `0x01b1` life updates), Doomsower and socketed-gem elemental
  resistances, Mageblood left+right union with `WithFlaskSlotEffect` and map flask Onslaught through
  `ChargeOnslaught`, and Sanctum Unique Relic constraints apply through their audited subsystems.
- Gaze of the Lich offers Hypnotic (scaled by Arcane Surge effect) and Ghastly (not checked live).
- Bloodline minion and damage notables (not checked live): Catarina's Umbral Army, Death Offering and Prolonged
  Servitude, Farrul's one-spectre cap and Farrul's Will beast-spectre presences/modifiers, Saresh's Afarud Ritual
  and Breachlord's Cryogenesis (including target-state and warcry global added damage).
  Runegraft of Stability (Unexciting) also covers Spell Suppression and Critical Strike rolls.
  Docs: [ascendancies](../docs/game/ascendancies.md) "Bloodlines".

- Grace Period starts before area population and suppresses minion, mercenary and Automation actions until the player
  acts or it expires; Automation/Autoexertion and Crafted Aspects persist across town, zone changes, death and relog;
  Leap Slam checks both walk and sight barriers.
  Code: `Messages.cs`, `GolemCombat.cs`, `MercenaryCompanion.cs`, `CooldownTriggers.cs`, `CraftedAspects.cs`,
  `LeapSlam.cs`.
- Cyclone LoS, Echoing Shrine, Flameblast stage-1 tap, Orb of Storms suppression, totem MTX, and Skeletal Mages:
  Cyclone/Tumult/Vaal Cyclone check `MeleeArcSight`; Echoing Shrine repeats Dash and eligible attacks (including
  default attacks) and multiplies `EchoingShrineAttackSpeedPlusPctFinal`; Flameblast starts at stage 1 so early
  release detonates; self-cast Orb of Storms suppresses duplicate caster orb/ring and sends peer/late-joiner objects
  with isolated destroy/teleport; totem MTX slots expose non-primary support gem slots and resolve `TotemArtVariation`
  from active and linked totem support gems; Skeletal Mages map `SkeletonMinionProjectile*` to `PlayerSkill`
  projectiles. Checked live on 3.29.3d (`d68d54dcdc`, 2026-12-25: Cyclone open hits + Lower Prison wall-LoS block,
  Echoing Shrine Dash double landing + attack-speed/repeat stats, Flameblast quick-tap stage-1 hit, Orb of Storms zero
  self-cast `0x02bb` with 10 strikes, Summon Skeletons emergence, Skeletal Mages `SkeletonMinionProjectileCold`/`Fire`,
  `0x01f3` `Spell Totem Support` `type 1` slot + `Fireball` totem; co-op peer orb replay and paid totem skin record
  verified by code/metadata audit).
  Code: `AreaHitPipeline.cs`, `Combat.cs`, `Resync.cs`, `Lockstep.cs`, `GemSupports.Rules.cs`, `AttackHands.cs`,
  `ProjectileRanged.cs`, `Flameblast.cs`, `OrbOfStorms.cs`, `TimedAreaSpells.cs`, `SharedMonsters.cs`,
  `Totems.Rules.cs`, `Cosmetics.Rules.cs`, `PlacedSkills.cs`, `Skills.cs`, `SkillCatalog.cs`.
- Lockstep Frostblink defers same-frame Move by 1 frame so `0x01ce` executes from the pre-blink cell.
  Single-use lockstep item triggers enforce a 1-frame client cooldown margin.
  Monster summon animations validate `Animation` pools via `ResolveMonsterSummonAnimation`.
  Shatter kills and encased Essence previews emit `0x01a8` destroy before removal (not checked live).

## Not working yet

- Projectile spawn height on platforms and doodads: the server has no surface-height model (#182).
  Docs: [11](../docs/protocol/11-skills.md) Â§10.
- Spirit of Utula's Leadership and Rakiata's Mark trigger need their own chieftain executors.
  Docs: [11](../docs/protocol/11-skills.md) Â§10f.
- Where Flicker Strike lands beside the monster is the server's own rule (a random reachable cell around it, clear of
  stationary objects, in sight and strike reach; unpublished, not checked live).
  Docs: [11](../docs/protocol/11-skills.md) Â§9a.
- Effects attached to bones (Righteous Fire's orbs) are not sent.
  Docs: [11](../docs/protocol/11-skills.md) Â§12.
