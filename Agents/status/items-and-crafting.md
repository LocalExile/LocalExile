# Status: Items, currency and crafting

Part of [Status](../Status.md); what to build next in this area is in
[roadmap/items-and-crafting.md](../roadmap/items-and-crafting.md).

## Works (verified with the real client)

- Eldritch pinnacle-presence implicits on player equipment apply within 80 cells of a living hostile pinnacle boss,
  and fifth-slot flask lockout blocks using a flask in slot 5 (verified live).
- The Burden of Shadows drains Life while equipped after area entry protection ends.
- Ground items survive logouts, disconnects and crashes. Nearby labels return without replaying drop sounds.
  Docs: [13](../docs/protocol/13-items.md) §5.
- Sentinel items send the [SentinelDrone component](../docs/protocol/13-items.md#2-the-item-data) (charges spent).
- Life and mana flasks: recovery over time, flask mods, queueing, full-pool refusal and the drinking sound.
  Docs: [13](../docs/protocol/13-items.md) §8.
- Flask charges from kills, crits, hits and time; towns and hideouts refill them.
  Docs: [13](../docs/protocol/13-items.md) §8b.
- Flask modifier composition (#75): charge gain, recovery rates, duration and effect.
  Docs: [13](../docs/protocol/13-items.md) §8.
- Utility flasks and the Iron Flask's Ward. Docs: [13](../docs/protocol/13-items.md) §8a,
  [Antiquarian](../docs/game/antiquarian.md).
- Items: the start kit, moving, equipping, sockets, dropping, stacks (a filled shard or fragment stack goes onto its
  orb's stack even when the grid is full) and `/item`.
  Docs: [13](../docs/protocol/13-items.md) §4a.
- Item mods: rarities, mod lists, magic and rare rolls, identification and their stats on the character.
  Battle royale mods (Id containing `Royale`) never roll.
  Docs: [13](../docs/protocol/13-items.md) §2a-§2c, [item crafter](../docs/dev/item-crafter.md).
- Empty magic and rare Assembled Eyes from old saves load as ordinary Abyss jewels of the same level and rarity.
- Item states: influences, split, synthesised, corrupted, mirrored, fractured, crafted and enchanted mods.
  The item crafter catalog also lists mods from the 3.29 crafting systems by source (Essence, Beastcrafting, Temple,
  Veiled, Delve, Synthesis, elevated influence, enchantments, map fragments …) and keeps unreferenced legacy rows
  flagged; it lists selectable uniques with modifiers, ranges, random pools and `/item_give` creates named uniques.
  A unique that draws more random rows from a higher item level (Watcher's Eye: three aura modifiers from item level 86)
  stays one entry, the item level decides; its roll pool exports `baseCount` and `highLevel`/`highLevelCount` so
  Waypoint can show the rule, and a custom definition whose roll groups cannot be drawn or total over 1000 rows at some
  item level is rejected.
  Docs: [13](../docs/protocol/13-items.md) §2f; [item crafter](../docs/dev/item-crafter.md).
- Game content in world.db (#734), republished on `/reload`.
  Docs: [editable game data](../docs/dev/editable-game-data.md),
  [saves](../docs/saves.md).
- Sacred Orb rerolls of the shared defence base. Docs: [13](../docs/protocol/13-items.md), "Sacred Orb".
- Special defence overrides and ES-to-Life conversion. Docs: [13](../docs/protocol/13-items.md) §2,
  [20](../docs/protocol/20-damage.md), "Player energy shield".
- Gold: per account and league, level/rarity-scaled monster drops picked up automatically in one saved transaction.
  Docs: [04](../docs/protocol/04-player-entity.md) §6.
- Loot: stock retail currency weights (33 enabled core orbs; Armourer's Scrap 220 and Blacksmith's Whetstone 180),
  gems, flasks, equipment, uniques, campaign and map divination cards by area tag, scarabs, stacked drops, and
  class/ilvl-bounded socket counts and one-socket implicits; owner-directed legacy drop policies (legacy boss/shipping
  assignments, Delve/Mirage substitutes, Rotting Legion on Blighted chests, half-weight quality currency) live in the
  opt-in LocalExile-Mods `legacydrops` mod, not world.db.
  Ordinary Cartographer's Chisels are retired from drops and rewards. Existing stacks still work on maps.
  The 15 scarabs no longer obtainable in 3.29 (poewiki; e.g. the Harbinger scarabs, Scarab of Hunted Traitors) are out
  of the 3.29 scarab pool, and Cameria's Cut, More is Never Enough and The Deal no longer give them.
  Drop-pool placement marks 19 drop-restricted uniques encounter-only and adds 14 card sources + Ziggurat Catarina's
  Nook's Crown pool row; Delirium mirror/Simulacrum rewards roll weighted from drop tables/pools (retired orbs off);
  Deepwater Captainsbane and Filthscrabble roll their uniques. No drop, reward or card pool gives items 3.29 retired
  (Breach and Harbinger currency, old Talismans, Quivers and Wands, Necropolis embers; checked live for Xoph and the
  King in the Mists only).
  Docs: [15](../docs/protocol/15-progression.md) §3, [drop data](../docs/dev/drop-data-schema.md).
- Stacked Decks: right-click draws one card to the cursor; Ctrl + right-click draws one into the inventory and names it
  in chat, and Shift + right-click or Ctrl + Shift + right-click drops one on the ground outside no-drop areas and
  names it in chat (C→S 0x57 flag 1 / 2, from inventory or stash). Shrinking a Stacked Deck mints a fresh item id so
  the client's native hold-to-open (`AutoRepeatApplyHandler`) repeats Ctrl + right-click and Ctrl + Shift + right-click
  holds, flashing the remaining stack via `0x0174`. The card is drawn from the character's league drops (`DropsFor`),
  as monster drops are.
- Volatile Vaal Orb: unique equipment is destroyed or corrupted with its explicits rolled past their ranges.
  Drops only from Forbidden Sanctum deferred rewards (third floor on) or Beyond bosses spawned in a Mirage.
  Docs: [13](../docs/protocol/13-items.md), "Vaal Orb and corruption".

## Partly working

- A monster variety's own positive flask charge bonus applies on its kill (Hyrri's Ambusher, `KaomArcherEmerge`:
  +200% in the client's `MonsterFlaskRecoveryIncreaseKaomSummon`; the Elder guardians' minions +100% and +150%); not
  checked with the client.
- Monster drops check pickup sight and seek floor around blocked kills such as Doedre's cauldron.
- Filled Coffins serialize the [NecropolisCorpse component](../docs/protocol/13-items.md#2-the-item-data).
- Retail 3.29 loot parity, checked live (maps, strongboxes, chests, party, Valdo, T17): separate player, area, party
  and monster quantity/rarity buckets, over-level penalty, tiered unique pools, boss pools and future league reward
  pools; party allocation modes (0x99, 0x2bb owner). Non-unique map drops are reserved for the map opener while
  they are in the map or its subareas, including in Free for All. World-item displays use the same hold as pickup.
  Docs: [drop data](../docs/dev/drop-data-schema.md).
- Voidbringer loses mana after a successful skill use, independently of the skill cost.
- Equipped jewel, weapon and flask modifiers affect qualifying hits, projectiles and recovery.
- Read-only inventories emit `0x00c2` permissions; Heist NPC equipment handles `0x00fd` and controller `0x002d` moves.
- Soul Ripper spends charges for Vaal souls when allowed, and Forbidden Taste applies its recovery and chaos damage.
- Forbidden Flame/Flesh roll a class (or Uber Eldritch) ascendancy notable, and a matching pair in tree or open cluster
  sockets grants its stats, attributes, buffs (with their icons), auras and skills, also of another ascendancy of the
  class (stats checked live), and the character's own ascendancy tree draws it allocated (checked live). Harness the
  Void's chaos goes through the hit's conversion; Fatal Flourish also repeats ranged attacks (not Barrage, rains,
  totems, traps or mines yet).
- The Wise Oak, Taste of Hate and Soul Catcher apply their qualified damage modifiers during the flask effect.
- Map flask penalties apply to utility and recovery flask effects and to awarded charges.
- Alchemist's Genius: flask use rolls grant (10% effect, 20% charges, 4 s from ReminderText 189), rescaling flasks.

- Native skin-transfer bind/reclaim preserves complete donors across character and stash saves. Optional item-stat
  sources exclude socket/skill hosts; 3.29.3c picker binding and protocol reclaim pass, with the shift-click gesture
  and 3.29.3d picker untested. Docs: [23](../docs/protocol/23-microtransactions.md).

- Unique-flask mechanics (including Coruscating Elixir, Zerphi's Last Breath, Lion's Roar, Soul Catcher/Ripper,
  Vessel of Vinktar self-shock & nearby shock aura, Witchfire Brew / flask curse auras, Wine of the Prophet
  divination buffs (incl. The Life Thief, Boon of Justice, Loyalty, 60 s The Doctor), degrading-speed flasks,
  Replica Rumi's Petrified, Starlight Chalice Exposure on use, unique flasks' own buff icons, and crit-taken /
  unusable-flask charge rules); Oriath's End and equipment kill explosions run secondary crits, ailments, ignite
  proliferation, exposure, and stun/cull while preserving Inpulsa and Foulborn Berek's prohibitions.
  Docs: [13](../docs/protocol/13-items.md) §8a.
- The Druggery: the share of the stat of a flask's life recovery goes to the allies within 7.5 metres (other players,
  and the golems, summons and raised minions of both) instead of its user, over time, instant, as energy shield, and
  for the mana-flask copy-to-life, Indigon's life on mana-flask use and utility-flask instant life. Mana stays the
  user's. Blood of the Karui's end-of-effect full-life recovery stays on the user (poewiki, The Druggery);
  `local_flask_minion_heal_%` and the share do not stack on the same minion. NPC allies, hired mercenaries and
  totems get nothing. Untested on a client: a flask used at full life, and the shared mana, Indigon and utility life.
- Classic unique mechanics: Loreweave elemental max-resistance override, Berek's Respite / Abberath's Hooves
  on-kill ignite proliferation, Dreadarc and unique `curse_on_hit_%_*` hexes, crit life leech & crit-kill IIR,
  weapon-local elemental ailments & shock-as-though, Badge of the Brotherhood travel Frenzy spend, Nomad 200-Str
  all-resistance, Bramblejack melee physical reflect, block lightning return, Matua Tupuna block tar ground,
  and The Supreme Truth's Hallowing Flame on the attack hits of its own hand.
- Ambu's Charge: a party member within 6 metres (the tables omit a radius; PoEDB/wiki gives 6 m) has the wearer's
  maximum Endurance Charges instead of their own, higher or lower. Eternal Damnation's 0 stays 0, and two wearers
  each keep their own. Hired mercenaries and minions get nothing; a wearer whose own maximum is 0 shares 0.

- NPC divination card exchange supports all 456 active 3.29.3d card definitions and keeps the 14 client-disabled
  cards, including all Grand Spectrum bases and corruption implicits; local weights are not official probabilities.
  The reward is taken out of the slot by click or drag. Docs: [17](../docs/protocol/17-npcs.md).
- Heist enchantment magnitudes and implicit-modifier magnitudes apply through Core Game, including the doubled and
  tripled implicits of The Grey Spire and String of Servitude (live check pending).
  Current native tooltip comparison is pending ([13 §2c](../docs/protocol/13-items.md)).
- Harvest quality enchantments grant their per-quality effect (attack speed, critical strike chance, range, elemental
  damage, accuracy, Area of Effect, attributes, life, mana, resistances; live check pending).
- Optional backpack mods can enable the native 20 slots; pickup stacks span both carried grids and quest rewards
  can enter the enabled backpack. Stored items remain removable after disabling the mod.

- Character-build imports validate native items, trees, tattoo targets and limits, preserving secondary ascendancy
  and module-owned progress. Runtime golem sessions are cleared.
  Docs: [modding](../docs/dev/modding.md).
- On-kill explosions (art per damage type; the killing hit's shock and ignite count) and Eater of Worlds attribute
  damage reduction.
  Docs: [13](../docs/protocol/13-items.md), "Kill explosions and attribute damage reduction".
- Conditional item operators and qualified source lifetimes (#504). Docs: [13](../docs/protocol/13-items.md).
  Doon Cuebiyari grants armour in the off hand. Wings of Entropy uses the axe's fire damage for main-hand attacks
  and chaos damage for off-hand attacks.
- Influenced item mods (Shaper, Elder, conquerors) apply, curses on hit, ground immunities and nearby-enemy helmet
  auras (Player, Mercenary and Animate Guardian) included.
  Item-local Assassin's Mark levels enter the wearer's accepted-hit trigger path.
  Not checked live: ground immunities, bleeding removal on warcry, nearby-enemy helmet auras, Assassin's Mark.
  Not read yet: reflect, Unholy Might, Conflux, damage against ailing enemies, damage over time with attacks and
  the weapon-local ailment stats.
- Item modifier effect and affix-cap implicits, plus tagged explicit-modifier magnitude scaling (live client check
  pending for tagged scalers). Docs: [13](../docs/protocol/13-items.md), "Item modifier effect".
- Eldritch unique-enemy-presence implicits on player equipment gate on a living hostile unique enemy within 80 cells;
  combat flask affixes cover shock/burning cleanse, low-life/low-mana instant recovery, life recovery on mana flask
  use, kill-charge multipliers, and Life Flask Onslaught (live client verification pending).
- Mods change area quantity and rarity, tiered drop picks, unique roll weights and Foulborn pairs (not checked live).
  Docs: [modding](../docs/dev/modding.md#hooks).
- Utility-flask orbs replace enchantments. Instilling supports automatic use on Bleed, Poison or full charges.
  Docs: [13](../docs/protocol/13-items.md), "Enkindling Orb and Instilling Orb".
- Tinctures (#564): flask-belt placement, drops, toggle activation/deactivation, Mana Burn / Weeping Wounds drain,
  live effect scaling (quality as a separate more multiplier), shared cooldown, weapon-scoped stats, unique tincture
  effects (except Grasping Vines), Nature's Concoction / Colloidal Mixture, and unequip/death/session cleanup;
  awaiting real-client verification.
- Sacred Orb rerolls: fresh checks of the merged branch, and Ward's character calculations.
  Docs: [13](../docs/protocol/13-items.md), "Sacred Orb".
- Left/right ring slot stats (#1965): all 35 ring-slot stats (Shavronne's Revelation, Anticipation, Shockwave,
  Kalandra ring implicits, spell fork/chain) apply per slot (Ring1/Ring2, not Ring3); Kalandra's Touch reflects both
  slot stats and opposite-ring item-granted skills (`WornGrantedSkills`).
  Docs: [13](../docs/protocol/13-items.md), "Left and right ring slot stats".
- Special defence rules and local requirement percentages. Docs: [13](../docs/protocol/13-items.md) §2-§2d.
- Yriel and Beacon creation variants use world-data modifier bundles; their gameplay remains partial.
- Unique items, Mageblood, Headhunter and Replica Headhunter, Bino's Kitchen Knife, The Squire, abyss jewels,
  Paradoxica's double damage (main hand only), Yoke of Suffering's damage taken per ailment type its wearer inflicted
  (including scorch, brittle and sap), Forbidden Shako's random supports, Death's Oath (Death Aura, walls block it;
  on-kill degeneration), The Sundered Will's chaos aura effect (Blasphemy hexes too) and hexes' no reservation as an
  aura (Impresence), Whispers of Infinity (Mana and Life costs paid as Energy Shield; per-minute costs still Mana),
  Pearl of Tsoatha's rolled slot supports (Helmet, Gloves, Boots, Passive Tree skills; distinct Ring3 socket offset);
  most uniques' own mechanics are missing.
  Bino's spreads the strongest poison and regenerates nearby players and allied monsters. Client checks are pending.
  Every client unique has a definition (from Path of Building, or the PoE wiki for those it lacks) but the maps and
  watchstones; `/item` creates any Heist contract with its data. Impossible Escape is built in code, not by `/item`:
  an Atlas foil reward, and Uber Maven can drop it with a random keystone.
  The four Primordial Fragments drop from Uber Exarch, Uber Eater, Uber Maven and Uber Uber Elder.
  Place Absorption, Decay, Potential and Consumption left to right in a bag or personal grid stash to form The Utmost.
  Docs: [13](../docs/protocol/13-items.md) §2e, §8a.
- Ruthless items, flasks, drops and vendors. Docs: [league modes](../docs/game/league-modes.md).
- Essence crafting. Docs: [13](../docs/protocol/13-items.md), "Essence crafting".
- Essence stash tab Upgrade (`C→S 0x01d8`): 3 essences to 1 of the next tier. Only upgrades that fit are charged
  in the same transaction (verified live 2026-12-12).
- Quiver eligibility: every hand sends its weapon type. Docs: [13](../docs/protocol/13-items.md),
  "Client weapon-type stats".
- **Jeweller's Orb** (verified live). Docs: [13](../docs/protocol/13-items.md), "Jeweller's Orb".
- **Socket colours** (3.29; verified live). Docs: [13](../docs/protocol/13-items.md), "Socket colours (3.29)".
- **Alt-click currency swap**: holding Alt (or the `swap_cursor_currency` hotkey) while applying a currency asks the
  client's `CurrencyApplyModeAlternativeCurrency` alternate (Alchemy/Chance→Scouring, Alteration→Augmentation,
  Chaos→Exalted) as a `0x72` with sentinel source cell `(0xffff, 0xffff)`; the server resolves the alternate stack by
  type in the named source inventory (then accessible stacks) and applies it through the ordinary `0x71` path.
  (Verified live 2026-12-19.)
- **Orb of Alchemy.**
  Docs: [13](../docs/protocol/13-items.md), "Orb of Alchemy", [evidence](../docs/re/alchemy-coe.md).
- **Chaos Orb** (an Originator-influenced map rolls the tier-17 affixes, verified live). Docs:
  [13](../docs/protocol/13-items.md), "Chaos Orb", [evidence](../docs/re/chaos-coe.md).
- **Divine Orb** (verified live). Docs: [13](../docs/protocol/13-items.md), "Divine Orb".
- **Orb of Scouring** (verified live). Docs: [13](../docs/protocol/13-items.md), "Orb of Scouring".
- **Orb of Transmutation.** Docs: [13](../docs/protocol/13-items.md), "Orb of Transmutation",
  [evidence](../docs/re/transmutation-coe.md).
- **Orb of Alteration.** Docs: [13](../docs/protocol/13-items.md), "Orb of Alteration",
  [evidence](../docs/re/alteration-coe.md).
- **Orb of Augmentation.** Docs: [13](../docs/protocol/13-items.md), "Orb of Augmentation",
  [evidence](../docs/re/augmentation-coe.md).
- **Regal Orb.** Docs: [13](../docs/protocol/13-items.md), "Regal Orb", [evidence](../docs/re/regal-coe.md).
- **Exalted Orb.** Docs: [13](../docs/protocol/13-items.md), "Exalted Orb", [evidence](../docs/re/exalted-coe.md).
- **Orb of Annulment.** Docs: [13](../docs/protocol/13-items.md), "Orb of Annulment",
  [evidence](../docs/re/annulment-coe.md).
- **Armourer's Scrap** (live 2026-12-10: item-level gain, uniques, refusals, worn, stash, relog, maximum quality).
  Docs: [13](../docs/protocol/13-items.md), "Armourer's Scrap".
- **Blacksmith's Whetstone** (live 2026-12-10: as Armourer's Scrap).
  Docs: [13](../docs/protocol/13-items.md), "Blacksmith's Whetstone".
- **Gemcutter's Prism** (live 2026-12-11). Docs: [13](../docs/protocol/13-items.md), "Gemcutter's Prism".
- **Gemcutters Lens** (input rule from the client's target check; output pool local, follows the league's gem limits).
  Docs: [13](../docs/protocol/13-items.md), "Gemcutters Lens".
- **Veiled Scarab** (live 2026-12-08: right-click from the inventory and a stash tab, cursor busy, last of a stack;
  Ctrl / Shift + right-click act as a plain right-click, the client sends no flag for a Veiled Scarab; kept here
  because the reveal weights are unknown). A vendor gives one random scarab for each Veiled Scarab sold (live
  2026-12-08: 5 sold to Nessa), from the character's league drops (`DropsFor`), as the three-scarab recipe; the offer
  shows one "A random Scarab" per scarab and the scarab is drawn on accept (live 2026-12-09).
  Docs: [13](../docs/protocol/13-items.md), "Veiled Scarab".
- **Orb of Chance** (estimated 3.29 model): upgrades Normal bases into chanceable Uniques using
  `chance_orb_base_unique_chance_pct` (0.4% default, scaled by `min(1, TotalWeight / cap)` at cap 0.406) and calibrated
  tier weights (T0/T1 estimates also affect world drops and rewards). Crafting Bench
  `Action 7` and Omen of Fortune share the pool. Synthesised, Fractured, Eldritch and Runesmithing bases are excluded.
  The pool excludes encounter-only, Replica and Foulborn uniques. Corrupted and mirrored targets are refused.
  Crafting Omens and their orbs are spent in the same transaction as the resulting item.
  Docs: [13](../docs/protocol/13-items.md), "Orb of Chance", [admission](../docs/re/chance-coe.md).
- **Ancient Orb** (live 2026-12-11: item level outcomes, a different unique each time, influence removed, unique
  jewels and flasks refused, quality to 0, sockets, links and the defence roll rerolled, a vestigial unique becomes a
  regular one).
  Docs: [13](../docs/protocol/13-items.md), "Ancient Orb, chisels and the Eldritch rerolls".
- **Vaal Orb and corruption** (fresh client check pending): full 3.29 retail outcomes across gems, equipment (normal
  through unique, 3.29 white-to-coloured socket corruption, `GenerationType = 5` implicits, `Can be modified while
  Corrupted` repeat corruptions and Mirror/Imprint/Lock support, `local_item_implicit_modifier_limit` up to 5 implicits
  with rare-brick trim, `{vestigial}` implicit preservation, metamod-respecting 6-affix rare bricks with 1/36 max-link,
  a bricked unique keeping its art), maps/MapKeys (map implicit, 8-mod, reroll with a 50% tier gain and T16 to a rare
  Vaal Temple ~2.25%, unique maps), jewels (standard, Abyss, Cluster, corrupted-only uniques) and flasks (-10% to +10%
  quality); unidentified items and tinctures are refused, and Hinekora's Lock previews match commits.
  Docs: [13](../docs/protocol/13-items.md), "Vaal Orb and corruption", [notes](../docs/re/vaal-coe.md).
- **Corruption Altar in The Vaal Ruins** (live 2026-12-05): once per character, an item corrupted by Vaal Orb rules
  through the altar's window; the altar turns off after. The Temple's double corruption and gem corruption have their
  rules (the Corrupt items work by right-click; not checked live); the Temple area with its altars does not exist yet.
  Docs: [13](../docs/protocol/13-items.md), "Vaal Orb and corruption".
- **Djinn-Touched Vaal Orb** (not checked live; Leo's research bench is not implemented, so only `/item` gives one):
  uniques, corrupted ones too, by poewiki's outcomes; the brick chance and the base implicit's are estimates.
  Docs: [13](../docs/protocol/13-items.md), "Vaal Orb and corruption".
- **Eldritch Ichors.** Docs: [13](../docs/protocol/13-items.md), "Eldritch Ichors and Embers",
  [evidence](../docs/re/eldritch-ichor-coe.md).
- **Eldritch Embers.** Docs: [13](../docs/protocol/13-items.md), "Eldritch Ichors and Embers",
  [evidence](../docs/re/eldritch-ember-coe.md).
- **Cartographer's Chisel and the Maven's Chisels** (live 2026-12-11: tier 1 and 16 of each rarity, unique maps,
  type swaps, corrupted refused; Avarice only).
  Docs: [13](../docs/protocol/13-items.md), "Ancient Orb, chisels and the Eldritch rerolls".
- **Eldritch Chaos, Exalted and Annulment Orbs** (live 2026-12-11, metamods included): act only on the dominant
  implicit's side (equal tiers refuse).
  Docs: [13](../docs/protocol/13-items.md), "Ancient Orb, chisels and the Eldritch rerolls".
- **Orb of Unmaking** (live 2026-12-11: the Atlas shows the points and a removal takes one): grants one Atlas respec
  point.
  Docs: [13](../docs/protocol/13-items.md), "Ancient Orb, chisels and the Eldritch rerolls".
- **Orb of Binding** (live 2026-12-11 on one base per class): up to four linked sockets (existing ones keep their
  colour, added ones White, more than four lost), capped by the base capacity plus the item's local max-sockets stat,
  also below item level 25; anything else an Orb of Alchemy takes keeps its sockets.
  Docs: [13](../docs/protocol/13-items.md), "Ancient Orb, chisels and the Eldritch rerolls".
- **The Tainted family** (local rules; live 2026-11-14).
  Docs: [13](../docs/protocol/13-items.md), "Ancient Orb, chisels and the Eldritch rerolls".
- **Orb of Conflict** (live 2026-12-11): the lower of the Eater and Exarch implicits rises more often.
  Docs: [13](../docs/protocol/13-items.md), "Eldritch Ichors and Embers".
- **Tempering and Tailoring Orbs** (Heist module; not checked live): add or replace a weapon or body armour Heist
  enchant, never a White-socket or all-one-colour one; socket enchants are honoured by the socket orbs, the
  crafting bench, Omen of the Jeweller, Omen of Trichromatism and the Vaal Orb's socket reroll. Both orbs report
  occupied sockets and remain unspent.
  Docs: [13](../docs/protocol/13-items.md), "Ancient Orb, chisels and the Eldritch rerolls".
- Cluster Jewel rolls allow up to one notable on Small, two on Medium and three on Large jewels.
- **Refracting Fog** (Delirium module; live 2026-12-10: usage can keep the current item's theme): rerolls a cluster
  jewel's small-passive theme among its size's themes, keeping its mods and passive count.
  Docs: [13](../docs/protocol/13-items.md), "Ancient Orb, chisels and the Eldritch rerolls".
- **Veiled Chaos/Exalted Orb and Jun's Unveiling** (live 2026-12-12): the orbs add a Veiled prefix or suffix to rare
  items of classes with ItemClasses `CanHaveVeiledMods` (the Exalted one refuses an item that has one), only where
  Betrayal is loaded (`VeiledOrbs`); Jun's "Unveil Items" opens her window (0x7b kind 0x21), where Unveil (C→S 0x243 →
  S→C 0x244, choice in C→S 0x245, shared with the Divine Font) offers three domain-28 mods drawn from the veiled mod's
  seed and teaches their Jun bench crafts (`Unveiling` in the Betrayal module).
  Right-clicking a veiled item also opens the window and puts the item in the slot. Offers survive module reload.
  Corrupted and mirrored items are refused.
- **Orb of Dominance** (live 2026-11-29): on influenced armour one influenced mod leaves and another goes a tier up,
  the top tier to its Elevated mod, by the client's InfluenceModUpgrades table (`OrbOfDominance` in the Core Game
  module); refusing corrupted and mirrored items is the general currency rule.
- **Orb of Remembrance** (live 2026-12-09): a normal weapon, armour piece, amulet, ring, belt or quiver gets 10-100
  Memory Strands, rerolled if it had some (`apply_zana_influence` in `CurrencyEffects`). The distribution is fitted
  to 2255 measured 3.29 uses (estimated formula, see `Remembrance`).
- **Orb of Intention** (live 2026-12-12): on a Memory Influenced Map each orb adds 20% less item quantity and +12
  Memory Strands on found strand items to one enchant, up to three; other items, a fourth orb, corrupted and mirrored
  maps are refused (`OrbOfIntention`). Equipment found in Originator maps can carry strands (estimated odds,
  `OriginatorStrandDrops`).
  Ground and kill petals collected there raise the chance (`OriginatorPetals`).
  Memory Line maps only drop in Atlas maps once the Neglect, Fear and Dread Incarnations are defeated.
- **Memory Strands and Orb of Unravelling** (live 2026-12-12): currencies listed in `ZanaInfluenceCostPerCurrency`
  rate random affixes and spend strands through `MemoryStrands.Craft`, including Awakener's Orb previews and commits.
  `MemoryStrands.Unravel` consumes all strands to attempt explicit mod upgrades. Of the crafting bench options only
  the three rerolls (Reroll the Rarity, Reroll 3 / a random modifier) rate tiers and spend 0-50 strands, as Orb of
  Chance and Chaos Orb do (`MemoryStrands.Bench`; not checked live).
  Spend maxima are poewiki's measured ones (Exalted 16-38 for 1-6 mods, Foulborn 62 at 5). Estimated: 0-mod items
  (Exalted 14, Foulborn 24), Foulborn 40 at 2 mods and √mods for its other counts, the uniform consumption, the
  bench rerolls' tier rating and the community Unravelling model (poewiki Memory strand). Scroll of Wisdom gives no
  identify bonus.
  Stranded equipment drops roll affixes at the same tier rating, and Vesper's Allflame crafts wrap every Zana action
  through the same `MemoryStrands.Craft`/`MemoryStrands.Unravel` path (not checked live).
- **Influenced Exalted Orbs** (right-click and Allflame crafting; not checked live): a rare item with no influence gets
  the orb's influence and one mod of its pool; Ichors and Embers refuse influenced items, and influenced drops get an
  influenced affix. Docs: [13](../docs/protocol/13-items.md) §2f.
- **Awakener's Orb** (live 2026-12-05: a Crusader ring into a Hunter ring kept both mods, rerolled, through a relog;
  two-influence items refused): the donor is destroyed and
  the target of the same class comes back rare with both influences, one influenced mod of each that share no family,
  and new mods. Docs: [13](../docs/protocol/13-items.md) §2f, [evidence](../docs/re/awakener-coe.md).
- **Enkindling Orb.** Docs: [13](../docs/protocol/13-items.md), "Enkindling Orb and Instilling Orb",
  [evidence](../docs/re/enkindling-coe.md).
- **Instilling Orb.** Docs: [13](../docs/protocol/13-items.md), "Enkindling Orb and Instilling Orb",
  [evidence](../docs/re/instilling-coe.md).
- **Currency results look right in the client** for every implemented currency's main use (fresh client check pending
  for the expanded 3.29 Vaal Orb targets). Currency cannot be used out of a public stash tab. Currency other than
  quality and flask enchants is refused on a worn item ("Item is currently equipped."), and on mirrored (except Scroll
  of Wisdom) or corrupted targets with the client's reason ("Item is mirrored.", "Target is corrupted.").
- **Glassblower's Bauble** (live 2026-12-10: as Armourer's Scrap, tinctures, flasks above 20% refused).
  Docs: [13](../docs/protocol/13-items.md), "Glassblower's Bauble".
- **Catalysts and Tainted Catalyst** (live 2026-12-10: item-level gain, 1% on uniques, cap, type switch, relog):
  apply jewellery quality (by item level as Armourer's Scrap, 1% on uniques, up to the maximum quality, switching
  replaces type; Tainted rolls random type and 1% to the maximum on corrupted jewellery, Ixchel's Temptation 1–200%,
  live), with Sinistral/Dextral prefix/suffix scaling.
  Three catalysts of one type vendor for "A random Catalyst", drawn on accept from the other ordinary catalysts
  (never Sinistral or Dextral; live 2026-12-09).
  Docs: [13](../docs/protocol/13-items.md), [24](../docs/protocol/24-vendor-recipes.md).
- **Fracturing Orb** (verified live). Fractured drops (one random explicit) from monster mods and from Expedition
  runic monsters and chests (verified live 2026-12-11; the monster mod with a dev-added Empowered Elements, which no
  3.29 content grants). Docs: [13](../docs/protocol/13-items.md), "Fracturing Orb",
  [the game rules](../docs/re/fracturing-mirror-mechanics.md).
- Mirror of Kalandra (live 2026-12-11; jewels 2026-12-17) copies identified non-unique equipment, jewels (regular,
  abyss, cluster), flasks, Expedition Logbooks and T1–16 maps, from non-public stash tabs and onto stash tabs too.
  The copy keeps socket colours and links; gems stay in the original. Docs: [13](../docs/protocol/13-items.md).
- Reflecting Mist (live 2026-12-09) turns a plain rare ring or amulet into two mirrored copies: explicit mods scaled
  by one 130–160% roll, each mod positive on one copy and negative (or its Inverted row) on the other, mostly an even
  split. Refusals follow the client's checks (veiled, influenced, synthesised, corrupted, mirrored, socketed, not
  rare). The second copy lands on the cursor, as on retail; only its art is flipped.
  Docs: [13](../docs/protocol/13-items.md).
- **Hinekora's Lock** (server rules verified live; the Awakener's Orb's two-item 0x29e preview and the Shift by-type
  0x29f preview live 2026-12-11).
  Docs: [13](../docs/protocol/13-items.md), "Hinekora's Lock", [evidence](../docs/re/hinekora-lock.md).
  Anointing clears the foresight; talisman bases cannot be anointed.
- Labyrinth Divine Font crafting (0x246/0x2a2/0x245/0x247/0x2a3) is wired.
  The font opens its window with S→C 0x7b kind 7 after Izaro (verified live 2026-12-04: window shown,
  +3% quality applied). Its result pick is 1-based and 0 declines, keeping the gem (verified live 2026-12-02).
  Izaro drops Treasure Keys that open Izaro's Treasure chests after the fight (verified live).
  Argus spawns in his secret room and drops one key (verified live). Docs: [21](../docs/protocol/21-hideouts.md).
- **Orb of Fusing** (verified live). Docs: [13](../docs/protocol/13-items.md), "Orb of Fusing".
- Currency metamods: prefix/suffix locks and attack/caster restrictions.
  Docs: [13](../docs/protocol/13-items.md), "Currency metamod protection".
- Repeat currency use by type on passives (`C→S 0x78`) and world objects (`C→S 0x79`) routes to Tattoo/Scouring,
  Strongbox and Essence handlers (world objects verified live 2026-12-12; passives not checked live).
- Divine Vessels drop as the one-cell base used by the fragment stash. Both empty base types capture Pantheon
  souls in matching Atlas maps (verified live 2026-12-11); right-clicking a soul unlocks its upgrade, also before An
  End to Hunger, and a repeat soul turns it off and on again (verified live). Sin's hand-in is not checked live.
  Docs: [pantheon](../docs/game/campaign/pantheon.md).
- Foulborn jewels (all 29), section-scoped unique roll groups (Ralakesh's Impatience, 3.29 Eyes of the Greatwolf,
  Cinderswallow Urn, Rotmother's Mutiny), Nebulis 3-Synthesis implicits, retail transform-only Vestigial `0x11D1` gating
  and `Can be modified while Corrupted` crafting work offline (live check pending).
- Foulborn uniques (not checked live): each Foulborn mod replaces its own original (363 pairs), Ancient Orbs give an
  ordinary unique, recipes skip them, and Grasping Coffers and the Hive Colony twins (a Breach unique) drop them.
  Docs: [13](../docs/protocol/13-items.md) §2e.

- Vendor recipes, bench, crafting and item lifecycle: Resistance Ring colours, `+1 spell gem weapon`, flat-damage
  upgrade, unique-recipe ilvl/implicits and gambling unique drop levels match retail; bench `Action 7` and link/colour
  crafts guard flasks, tinctures, `Unmodifiable` bases, unidentified items and socketed gems; weapon swap preserves
  per-set skill bars; currency refuses unidentified targets, respects Jeweller's ilvl cap and Fusing guards, and
  supports Delve Resonators; "of Warding" removes curses, "of Interference/Obstruction/Occlusion" applies Hinder, and
  town/hideout equip refills flasks; stash operations require an open panel (except backpack source roll-over);
  cluster socket placement/connectivity,
  3.29 Gold Respec (5× Ascendancy / 1× Descendancy) and Pantheon soul league flags are wired.
  Code: `Rules.VendorEquipmentRecipes.cs`, `Rules.VendorRecipes.cs`, `Gambling.cs`, `BenchCrafting.cs`,
  `CurrencyEffects.cs`, `SkillBarLayout.cs`, `Items.cs`, `Stash.cs`, `RecoveryAdmission.cs`, `PassiveTree.cs`,
  `PantheonModule.cs`.
- Retail wire parity (offline verified): `0x0018` `FailedToApplyCurrency` + `0x0263`, `0x0018` `EnteredArea`,
  ground gold `WorldPopupIcon` (`entityId = 0`), vendor sale lock flags/`0x00b8`/`0x00c1` teardown, `0x00c0`
  flags (`0x04`/`0x08`/`0x20`/`0x40`) + `0x00bf` Map Device blocked-rect, Unique `FlavourText` HASH16, `SkillGem`
  `+0x40`, `WorldItem` `InteractionAction = 1`, and Mageblood `0x0263` `0x04b3`.
- Harvest `0x0276`, `0x0072` source cell, Tainted full sockets, Runegraft refund. [13](../docs/protocol/13-items.md)
- A spent currency cell rolls over to the next stack: backpack under any stash panel, stash tab under the personal or guild one.

## Not working yet

- Most uniques and special mods (#60); currency beyond the orbs above; support gems and links.
  Docs: [13](../docs/protocol/13-items.md), "Open".
