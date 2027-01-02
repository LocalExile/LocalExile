# Status: Gems

Part of [Status](../Status.md); what to build next in this area is in
[roadmap/gems.md](../roadmap/gems.md).

## Works (verified with the real client)

Nothing yet.

## Partly working

- Effective gem levels cap at 40, costs match 3.29.3c client order, and Blink/canonical cooldowns share 33 ms ticks.
- Socketed gem kills (the player's own, and minion and brand kills) emit incremental `0x00c3` XP when exact client
  math matches, falling back to `0x00bf` otherwise.
- Icicle Mine variants release their radial or aimed volleys, scale with the detonation chain, and apply their
  armed-mine enemy critical strike chance aura. Pyroclast variants apply armed mine Fire Exposure, then release a
  nova and mortars. Stormblast Mine applies its enemy damage-taken aura while armed.
- Trap and mine payloads support Arc chains, Contagion, corpse Offerings, Hexes and Marks, damage brands,
  Storm Call, Firestorm, Frost Bomb and Vortex. Offline checks exercise the paid placement and timed effects.
  Chain Reaction queues nearby armed traps from the same owner on an accepted trigger.
- The repeatable support audit (`scripts/re/support_coverage_audit.py`) includes quality stats and classifies 812
  support stat rows: 763 consumed, 48 non-behavioural, 1 behavioural gap (cut `[DNT]` fishing line strength on
  Ward/Edify/Magnetism/HarrowingThrong); 236 standard support effects, 391 item-granted effects and 116 quality
  stat rows (59 not in any base stat set) are mapped.
- Support stat consumers read item-granted shocked-kill/block triggers, General's Cry exertion count, Prismatic
  Burst's unchosen-type penalty, golem Onslaught duration, Hiveborn targeting, Living Lightning spawn count,
  Earthbreaker targeting, Rupture bleed speed and High-Impact/Locus mine duration overrides from skill stats.
- High-Impact/Locus Mine duration overrides and terrain arrow attachment chance reduction are consumed by the
  shared placed and arrow-presentation paths.
- Eye of Winter variants emit their travel and final shards. Creeping Frost and its Floes variant release
  chilling ground that follows enemies. The timings and ground motion were checked offline.
- Ruthless gems use native primary/companion effect alternatives, requirements and skill rows.
  Deterministic support rewards are disabled; eligible active gems use Siosa's Uncarved Gemstone exchange.
  Gem XP receives the configured Ruthless multiplier.
  Ruthless availability excludes the 13 original movement gems, Venom Gyre and Item Rarity Support.
  Drops, vendor stock and runtime use enforce those exclusions; Quickstep remains permitted.
  Twilight Strand Hillock drops Quickstep in Ruthless instead of the ordinary starter kit.
  An alternate Frostblink hardmode row does not make that unavailable gem playable.
  Automated mode catalog, acquisition and runtime checks pass.
  Ruthless Nessa, Siosa and unavailable-gem cases have automated coverage.
  See [league modes](../docs/game/league-modes.md).
- **Gem quest rewards (verified live 2026-10-26).** Every `QuestRewardOffers` row whose items the server can build is
  offered by the NPC's QuestReward dialogue row, with the `Characters` class filter and the offer's taken flag;
  unbuildable rows (level-8 magic armours, magic belts) are skipped instead of an allow list excluding whole offers.
  This covers the act gem offers: a1q4's six class gems (offer 3), a1q5's support gem (offer 2) and each act's later
  gem choices.
  Claiming puts the item in the main inventory and sets the flag in one save; a second claim is refused
  (`QuestRewardCatalog`; [12](../docs/protocol/12-quests.md) §1, [19](../docs/protocol/19-gems.md) §5).
  Live: Tarkleigh's "Glyph Reward" after `/quest_flag a1q4-PlacedGlyphs` — six Witch gems, claim, repeat refused.

- **Gem drops (verified live 2026-10-26).** 4% of a monster's item drops are an obtainable gem whose `DropLevel` the
  monster meets, unlevelled and without a rarity roll (`ItemDrops`, `GemSources.DropPool`,
  [15](../docs/protocol/15-progression.md) §3).
  The pool is the quest reward gems, the starting gems and the drop-only exceptional supports; the data's Graft,
  item-granted/legacy (Envy, Death Aura, Quickstep) and placeholder ("...") rows never drop from the random pool
  (Twilight Strand Hillock drops Quickstep in Ruthless).
  The rate is our own until the game's drop pools are known.
  Live: rare monsters dropped normal skill and support gems. The first attempt used the data's ShopTag gems, which
  include the item-granted/legacy rows, so the pool was narrowed to the quest/starting/exceptional sets.

- **Gem vendors (verified live 2026-10-26 on Nessa; Lilly/Siosa unit-tested).**
  In this local checkout Nessa additionally has the complete creatable gem assortment, independent of quests/class,
  with alternative variants. Awakened Gems and Exceptional Gems have their own tabs; the colour/kind tabs contain only
  ordinary gems but still include transfigured, Trarthan and creatable Vaal variants, and White Skills combines both
  white kinds. A separate Skills tab preserves quest/class-restricted ordinary stock as the future gameplay shop and
  is shown only when it has stock. Skills lists active gems before supports, grouped red/green/blue/white; supports
  begin on a new row. Colour tabs remain complete development tools regardless of progression; NpcShops.cs documents
  the distinction without adding development messages to the player's chat when the shop opens.
  Every Nessa gem is unlimited stock on every tab: paid copies get fresh IDs and the original offer remains available.
  Network purchase tests cover repeats, variant/quality persistence, insufficient funds and save rollback.
  Other vendors retain progression.
  Automated full-stock, variant persistence and pagination checks cover the override; updated native display is pending.
  See [19](../docs/protocol/19-gems.md) §5, "Local Nessa shop".
  The currency/flask/jewellery vendors that also sell gems give seven tabs of level-1 gems, priced by their level-1 requirement tier (1–7 Scroll of Wisdom,
  8–15 Orb of Transmutation, 16–27 Orb of Alteration, 28–37 Orb of Chance, 38+ Orb of Alchemy). The stock
  is the gems of every
  completed quest offer (reward shown or taken), filtered to the character's class and to the client's shop list;
  Siosa (after "A Fixture of Fate") and Lilly Roth (after `UnlockedLillyGemShop`) ignore class, and Lilly also the
  quest completion; Faster Attacks (Nessa, after a1q2) and Faster Casting (Yeena, after a2q4) are the 3.29 cross-class
  additions.
  Live: Nessa listed the Witch's a1q1 + a1q4 gems, then the a1q2 gems and Faster Attacks Support after the flag; their
  prices matched the requirement tiers (the a1q1/a1q4 gems 1 Scroll of Wisdom, the a1q2 gems and Faster Attacks 1 Orb of
  Transmutation).
  Not live-checked: Lilly (the Act 6 town is not captured and spawns the player in water) and Siosa (The Library is
  not reachable); gem drops are in (above).
  (`GemVendorStock`, `NpcShops.Tabs`; [17](../docs/protocol/17-npcs.md) §5, [19](../docs/protocol/19-gems.md) §5).

- **Linked support gems.** Native compatibility, link groups, duplicate families and skill-bar support records
  are implemented; Cyclone with Increased Area of Effect was read successfully by the real client.
  Ordinary hit, area, speed, critical, cost and reservation calculations use linked support stats.
  Scornful Herald suppresses the linked Herald's persistent buff and retains its reservation and secondary effect.
  Gluttony builds stacks on self-cast projectile spells. Disgorge adds projectiles and fires them in a circle.
  Bloodsoaked Banner applies periodic Corrupted Blood in the banner's area based on Valour spent.
  Barrage and Barrage of Volley Fire release ordered projectiles for direct attacks and Ballista Totem Support.
  Offline coverage checks the individual contacts and cancellation between shots.
  Overcharge, Bloodthirst and four more supports scale hits by their more damage ([20](../docs/protocol/20-damage.md)).
  Nightblade grants Elusive on a supported attack's critical strike. Its supported attacks gain base critical chance
  during Elusive, and Nightblade's own Elusive adds a critical multiplier that decays with the buff.
  The trap, mine and totem supports' own more or less damage scales the supported hit. Traps and mines take their
  scoped critical multiplier. Herald passives apply to their secondary AoE and damage, and skill timing reads its
  curse, mark, link and retaliation speed bonuses.
  Retaliation hits apply their damage, stun and ailment duration modifiers.
  Divine Retribution opens after a block, lights its skill button and releases four waves of terrain-limited bursts.
  Enduring Cry grants Endurance Charges to nearby allied players and regenerates the life of nearby allies.
  A throw takes the trap or mine throwing time, held throws land, and a projectile spell leaves the trap or mine.
  A rain skill (Rain of Arrows, Blast Rain, Toxic Rain) from a trap or mine comes down as the player's own does.
  Several traps or mines scatter around the aim (the supports' circle, or a radius growing with their number), Swift
  Assembly rolls its extra throws, and Charged Traps and Charged Mines grant charges, throwing speed and critical bonuses.
  Flight and arming times and the native multi-throw patterns remain open.
  Item-granted supports join the same compatibility, duplicate resolution, calculations and native badge records
  for gems in their source item, independently of links; automated tests cover their addition and removal.
  Ruthless counts released uses. Cascade waves, Arrow Nova order and support DoT conditions need native checks.
  Trinity and Unholy Trinity keep separate timed counters for eligible owner hits, scaling hits, resistance
  penetration and damaging ailments from the lowest counter ([25](../docs/protocol/25-gem-supports.md)).
  Hits read the exact counters. The Resonance ring and lowest-counter stat update in steps of five.
  Local socketed level/quality bonuses apply to physical gems, including support gems, without raising requirements.
  Cast when Damage Taken checks its level cap against an equipment-granted skill's level; Varunastra fits one-hand
  melee skill and support restrictions.
  Fissure releases radial travelling attacks on a supported Slam's ground impact. Crystalfall releases Falling Crystals
  on accepted hits, with three stored cooldown uses. Crystalfall also accepts a compatible unarmed Slam with a shield.
  Second Wind adds a stored use only to non-instant skills; ordinary cooldown charges recover sequentially on game time.
  Echoes of Creation adds a stored use to its socketed warcries.
  The Delve socketed attack/spell more-damage effects reach the ordinary hit calculation.
  Hypothermia, Behead and Damage on Full Life scale the hits they apply to ([25](../docs/protocol/25-gem-supports.md)).
  Vile Toxins scales a hit per poison on the enemy; Lethal Dose adds two poisons to an unpoisoned one; Hypothermia's
  extra freeze chance counts an enemy chilled by an earlier hit; Sadism's less duration shortens its ailments; Vicious
  Projectiles' less attack speed and Greater Chain's more chains apply. Greater Fork can add a third projectile at the
  fork; Rupture raises bleeding damage taken, dynamically speeds bleed expiry and shows its independent native buff stacks to each player; Close Combat speeds travel skills
  and is consumed by a paid travel use; Block Chance Reduction lowers the monster's block roll and applies Overpowered;
  Machinations counts allocated keystones for its chaos gain and skill-local cost increase ([25](../docs/protocol/25-gem-supports.md)).
  Awakened supports' extra stats that have a consumer now apply: per-type supported gem levels, Brutality's Crush,
  Spell Echo's double damage on the final repeat, and Generosity's aura effect with its "does not affect you" (its buff
  icon is no longer shown for a self-excluding aura, while the aura art and skill-bar association remain).
  Arrogance reserves its aura on life, Cruelty's hits grant its more damage over time buff, and Overheat consumes
  Fortification on use for more ailment damage ([25](../docs/protocol/25-gem-supports.md)).
  Multistrike repeats full swings within one paid use, cancels remaining repeats with the action, and keeps
  the native panel's per-hit damage convention.
  Melee Splash checks the radius of each strike before counting its targets, and `melee_splash` (Tribal Fury, items/enchants) plus `melee_splash_area_of_effect_+%` apply to Melee Strike skills only ([25](../docs/protocol/25-gem-supports.md)).
  A melee Strike's skill record carries `virtual_number_of_spirit_strikes` and `virtual_melee_splash`,
  from which the client draws its spirit strikes and splash.
  With `melee_strike_skill_strike_previous_location` it also carries the number of previous locations to strike.
  Maim (with quality `maim_effect_+%` scaling its slow), Bloodlust for melee physical-origin damage, Pulverise, Rage,
  Power Charge on Critical, Volatility, Combustion, Item Quantity, Item Rarity, Iron Grip and Iron Will apply their
  stats as well ([25](../docs/protocol/25-gem-supports.md)).
  Manaforged Arrows triggers off paid bow uses and channelled bow ticks and scales supported hit and ailment damage.
  Cast on Critical Strike continues its linked spell rotation in socket order across qualifying attacks in the same
  group.
  Cast when Stunned releases eligible linked spells from committed player stuns through the incoming-hit trigger queue
  ([25](../docs/protocol/25-gem-supports.md)).
  Intensify and Pinpoint gain Intensity on supported casts, lose it while moving or teleporting, and project their area
  and projectile modifiers from the cast's starting stack count ([25](../docs/protocol/25-gem-supports.md)).
  Momentum uses paid attacks or channel time, loses stacks on movement, and spends the cap on timed Swiftness. The
  stacks show as the "momentum" buff (BuffDefinitions 2220).
  Immolate, Bloodthirst, Bonechill, Coursing Current, Fist of War, Sacrifice, Spellblade, Hallow and
  Excommunicate apply too. Devour recovers life/mana and consumes the killing blow's corpse. Sacrifice adds chaos
  damage at a valid spell release, including projectile hits and poison
  ([25](../docs/protocol/25-gem-supports.md)).
  Fist of War's counter buff keeps the blow's charge, ancestor and cooldown border and scales hits and ailments.
  Mirage Archer fires linked bow skills from a native head attachment with default green art.
  Its autonomous actions keep a separate sequence, and expiry removes it.
  It turns to each target and plays its attack through a granted proxy skill, as a totem does.
  Its arrows play their skill's hit art on direct hits, Tornado Shot's burst at the primary split,
  and Caustic Arrow's burst where they land.
  The server draws its Tornado Shot and Arrow Nova arrows, which the client draws only for the player's own shot.
  Its secondary arrows and its hit, burst and split art follow the gem's skill effect cosmetic.
  Lightning Arrow's beams to extra targets are not drawn for it.
  Reported client CPU spikes remain unresolved ([25](../docs/protocol/25-gem-supports.md)).
  Owner-only damage restriction overrides still await a client check.
  Arcane Surge tracks spell mana spent; Inspiration guards mana-only cost reduction and scales elemental hits, ignite
  and elemental skill DoTs; Controlled Blaze scales ignite and hit damage by enemies ignited recently
  ([25](../docs/protocol/25-gem-supports.md)).
  A real-client Cyclone control accepted the item-support records and displayed blue s/c, red W and white d.
  The supported critical values appeared in its panel and tooltip; special execution still has the gaps below.
  Spell Echo repeats supported releases and area hits, including ordinary Ice Nova rings, a cast time apart
  (`SpellRepeats`; [11](../docs/protocol/11-skills.md) "Spell repeats"); checked with the real client (2026-11-04).
  Unleash stores seals per linked spell and spends them on extra projectile, area and summon releases.
  Greater Spell Echo scales repeated area and projectile hits. Focused Channelling scales channelled area hits and Winter Orb's projectiles by elapsed whole seconds,
  and each paid channel tick costs 20% more per whole second channelled, up to double (`FocusedChannelCostPercent`).
  Winter Orb keeps its damage bonus after release and resumes building it when the same orb is channelled again.
  Its mana cost starts fresh on each hold, including when the orb is still active.
  Infused Channelling reduces damage from hits by 12% (14% at 20% quality) while channelling (incl. self-hits and
  Labyrinth traps) and scales channelled skill DoTs (Scorching Ray, Blight).
  Predator's general damage and the Feeding Frenzy buff scale Infernal Legion's burn.
  Meat Shield reduces damage taken by supported minions and lets targetable minions taunt on hit.
  Signal Prey keeps its current mark when an explicit target ceases to be eligible.
  Elemental Army scales supported minions' elemental damage, including Infernal Legion and Minion Instability,
  and applies Exposure on hit.
  Spell Cascade places its extra areas one effective radius apart in a line, and across the aim with Greater and
  Awakened `support_spell_cascade_sideways`, so the aimed centre still lands the main hit; captured from the 3.29.3b
  client (2026-11-04): Reap's five Awakened areas were 28-29 cells apart at a 28.5 effective radius.
  Arrow Nova fires one payload arrow to the aim and then the skill's whole volley in a circle from there (18 arrows
  20 degrees apart for Split Arrow in the same capture); the official rain rig stands at the caster's cell and plays
  its up-cast there, then its landing at the target, with the skill's arrow art riding `aux_projectile_attach`,
  documented in [25](../docs/protocol/25-gem-supports.md).
  CWDT, CoC, CwC (with quality `triggered_skill_damage_+%`), Cast on Melee Kill, Cast when Stunned, Manaforged Arrows,
  Hextouch and Mark on Hit execute linked skills; Blasphemy, Blessings and Overexertion also execute, while unmodelled
  trigger payloads refuse manual use ([25](../docs/protocol/25-gem-supports.md)).
  Server-drawn gem projectiles (triggers, totems) play their impact clip, such as Fireball's explosion.
  Special execution mechanics remain incomplete; see [25](../docs/protocol/25-gem-supports.md).

- **Imbued supports.** A skill gem's imbued support (`items.support_gem_index`) is saved with the gem, shown on it by
  the client, and supports that gem, the other skills linked to it in the item and a skill the item grants, as in 3.28,
  at level 1 (estimated from Path of Building's 3.28 imbues). Rows with two support effects keep both (e.g. Hextouch).
  A host restored with multiple imbued gems uses only the one in the lowest socket. Hybrid supports that grant an
  active skill (e.g. Impending Doom or Shockwave) are ignored when imbued. 3.29 imbues come from imports or mods.

- **Culling Strike.** Melee, area and projectile hits cull at 10% Life; the target-state conditions (burning, frozen,
  cursed, marked, poacher's-marked and under 10% Life) cull too, flat Life and Mana on cull are granted, Cull the Weak
  culls normal and magic enemies at its own share, and Pacifism's hits leave 1 Life
  ([25](../docs/protocol/25-gem-supports.md)).

- **Stable gem skill ids (tested, not yet checked with the real client).** Each gem keeps its skill id while it stays
  socketed (a gem moved through the cursor keeps its own; a gem swapped in never takes the old gem's id), so skill bar
  keys retain the selected gem through socket moves and relogging.
  Explicit bindings distinguish duplicate gem effects.
  Queued bar refreshes read the latest saved binding at publication; a skill that goes away ends its aura or Righteous
  Fire; one aura of a kind runs at a time (`GemSkillIds.cs`; [19](../docs/protocol/19-gems.md) §3).
- **Gem levels (tested, level 1 → 2 checked with the real client).** A gem's level comes from its experience up to its
  experience type's cap; its skill uses that level's cost, damage, reservation and cooldown, and its quality stats;
  Transfigured and Trarthan gems grant their own skill.
  Vaal gems grant their Vaal skill and base skill.
  Effective levels include the gem's native tags, its host item's socketed bonuses and active equipment conditions.
  Vaal soul collection/native budget payloads are implemented, pending native acceptance. Vaal Clarity spends souls
  to grant a timed aura that removes mana costs for the caster and nearby allies while preserving other skill costs.
  Rejuvenation Totem regenerates life for nearby players and minions; the Vaal version also redirects part of allies'
  hit damage into the totem's life.
  Vaal Ice Shot fires Ice Shot's arrow and summons its Mirage Sharpshooters for the skill duration; each of the
  player's Ice Shot uses makes them fire Vaal Ice Shot at the target from where they stand, without projectile-count
  modifiers. They fire through the Mirage Archer's proxy skill, turning and drawing their bows in the client.
  Offline regressions cover Vaal Heavy Strike contact and knockback, Vaal Arctic Armour mitigation, Blazing Salvo
  impacts and the three Spectral Shield Throw variants.
  Unsupported Vaal casts remain refused even with souls; see [27](../docs/protocol/27-vaal-souls.md).
  The variant is sent in the SkillGem data and saved.
  Item serialization also derives the native variant flag for standalone and socketed gems, preserving level-lock
  and saved flags. Wire regressions cover the flag; transfigured item names still need a native retest;
  `/gem <name> [level] [quality]` (`ItemCatalog.cs`, `SkillCatalog.cs`; [19](../docs/protocol/19-gems.md) §1, §3).
  Not yet: corruption.
- **Gem requirements (tested, checked with the real client).** A gem's level requirement is the character level of its
  level (GrantedEffectStatSetsPerLevel `PlayerLevelReq`; Haste 24 at gem level 1 … 70 at 20, the client's tooltips),
  and its attribute requirements follow the client's own formula (`0x142476710`: `trunc((3 * level_req + 11) *
  (percent/100)^0.9 * k + 0.5)`, `k` 0.7 for a skill and 0.5 for a support, none below 14;
  fitted against 570 poedb tooltip cells with no mismatch: Haste 20 is 155 Dex, Clarity 20 119 Int, Fireball 20 155).
  Any gem fits any gem socket; a matching red, green or blue socket adds 10% quality (client tutorial and reminder text).
  Gems also go into and out of items in a stash tab while the stash is open (0x30, 0x2f; retail does it in a normal tab;
  trade and folder tabs are refused, not checked against retail), with no requirement check and no change to skills.
  Socketing a gem the character is too low or too weak for is refused (0x30, `GemRequirementsUnmet`), and a gem its
  requirements above the character's makes its item inactive (the item's requirements are the highest of its own and its
  gems', `EquipmentStatSources`; lost in PR #175, restored 2026-10-29), as a worn item the character is too low for is: the
  client reds it ("Requires level 70"), the item's mods stop counting and its skills leave the Actor list, so there is
  nothing to cast; a use that arrives anyway is refused without the action (no 0x1ab, and the mana pool again so the
  client's predicted cost comes back; `GemDisabled`).
  An inactive main-hand weapon is ignored: the default attack falls back to the class's unarmed hit, as if it were not
  worn.
  Checked live 2026-10-23 with a level 20 Fireball wand at character level 10, and its attributes with `/set_stat
  intelligence 200` and then 130 (155 needed: the client reds the gem, the wand's mods stop counting, a use is
  refused).
  In play the gem never gets there: its experience stalls at the first level the character does not meet
  (`SkillCatalog.MaxLevelAt` in `GainGemExperience`, the game's rule;
  the client derives levels from experience alone and would not stall by itself), and the level change re-sends the
  skills.
  Not yet: verify every disabled-gem aura transition
  ([19](../docs/protocol/19-gems.md) 1, 3).
- **Gem experience from kills (one gem in the first weapon set checked with the real client).** Every gem socketed in
  an equipped item, in either weapon set, gains 10% of a kill's experience **before the character's level penalty**
  (support gems included, scaled by quality `local_gem_experience_gain_+%` on Enlighten/Empower/Enhance/Eclipse;
  inactive items, gems at their last level and corrupted gems over their cap nothing; quest levels and `/add_xp` give
  the gems nothing), sent with the kill as one 0x00c3 share (0x00bf item changes, each item once, when an item would
  diverge), so the XP bars follow, and saved with the character (`GainGemExperience`,
  `PlayerInventories.ChangeSocketedGems`;
  [19](../docs/protocol/19-gems.md) §1).
  A kill's share stops one point below the next threshold, where the client shows the "+": it does not level a gem by
  itself (checked live 2026-10-23; rechecked 2026-11-09: a level-4 Fireball stopped at 8598 and levelled only when the
  click sent it to 8599).
  Several gems in one item and both weapon sets: checked live 2026-11-09.
- **Gem level-up and the lock (checked with the real client).** Clicking the "+" sends C→S 0x31 (inventory, item,
  socket; 14 bytes); the server writes the next threshold into the gem, replaces the item (0xbf) and re-sends the
  skills (0x02bc Actor), so the client derives the new level and its numbers at once, and refuses a gem at its last
  level, a locked one, or one whose next level's requirements the character does not meet (`LevelUpGem`;
  the client's "+" check does not test them, so the server answers with the missing level or attribute).
  The gem level-up panel's "Click to level up ALL" is C→S 0x32 (the id alone, 2 bytes): one explicit click levels every
  socketed gem that is ready (its experience at the stall point the client draws the "+" for) by one level, all in the
  same step, in either weapon set; not-ready, locked, maxed and requirement-blocked gems stay, and a second click finds
  nothing ready. Experience gains, logins, area changes and opening the inventory never level a gem. Sent as one item
  change per row and one skills update, so the client's prompts and XP bars follow (`LevelUpAllGems`, `LevelUpReadyGems`,
  `GemLevelUpReady`, `NextGemLevel`). Checked live 2026-11-09: one click levelled every ready gem across several
  equipment rows and both weapon sets, and a second click levelled only the newly ready gems.
  A right-click sends C→S 0xd7 (the same three u32s and a u8 lock flag;
  15 bytes), kept in the SkillGem flags bit 2 (`Item.GemFlags`) and saved, so the lock survives a login;
  the client greys the "+" while it is set (`LockGem`).
  Checked live 2026-10-23: level 1 → 2, right-click, relogin, unlock, level again;
  a level-up refused at character level 31 (Fireball level 10 needs 32) and with 70 Int (needs 75);
  `/gem_xp <amount|near>` sets the experience.
  Not checked: a gem in the inventory (not socketed), which sent nothing in the captures.

## Not working yet

Nothing yet.
