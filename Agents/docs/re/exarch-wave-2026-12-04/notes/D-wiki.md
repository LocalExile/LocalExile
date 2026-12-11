# D — Wiki / game-data research: The Searing Exarch (焚界者, community "红王")

Wave: 2026-12-04. Author: research subagent D (wiki/game-data arm).
Purpose: official + community-documented mechanics, to be reconciled against client-side static evidence.

## Provenance and access notes (read this before trusting anything below)

Every fact carries a **tier**:

- **[DATA]** — raw game data table (poedb.tw monster/skill pages). Highest confidence; numeric, machine-derived.
- **[WIKI]** — poewiki.net prose / version history / drop tables.
- **[COMM]** — community guide (maxroll, farmofexile, forum/reddit, aggregator sites). Lowest confidence; never allowed to override [DATA]/[WIKI].

Access caveat: **poewiki.net is behind an Anubis proof-of-work wall.** Direct fetches of `https://www.poewiki.net/wiki/Searing_Exarch` and its `?action=raw` both returned only the Anubis challenge page, and the r.jina.ai proxy failed. All poewiki content below therefore comes from **Wayback Machine snapshots** (`https://web.archive.org/web/2025id_/https://www.poewiki.net/wiki/...`), fetched 2026-12-04. The snapshot's **Skills**, **Strategy** and **Uber variant change-list** sections were rendered by tabber/collapsible widgets whose *body text did not survive extraction* — only the icon strip survived. So: the wiki's own skill-by-skill prose is a **known gap** in this note, not an absence on the wiki. What can still be read off those sections is the *icon set* (see §5.3).

Canonical page is `Searing_Exarch`, **not** `The_Searing_Exarch` (the latter is a redirect target that also serves the article).

---

## 1. Identity

| | |
|---|---|
| English name | The Searing Exarch **[DATA]** ([poedb](https://poedb.tw/us/The_Searing_Exarch)) |
| Chinese name | **焚界者** **[DATA]** ([poedb cn](https://poedb.tw/cn/The_Searing_Exarch)) — the CN page renders the boss name as 焚界者 and is the only Chinese name I can source; I did **not** find a Chinese name for any individual skill, so none is invented below |
| Metadata / id | `Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingBoss` **[DATA]** |
| Monster type | `AtlasInvadersCleansingBoss` **[DATA]** |
| Second variant | `.../CleansingBossGauntlet` — identical spectre stat block and identical 16-skill list **[DATA]**. "Gauntlet" ties to the removed `Throw the Gauntlet` Atlas keystone (removed 3.24.0) **[WIKI]** |
| Category | Eldritch Horror; Pinnacle Atlas Boss **[DATA]**/**[WIKI]** |
| Arena | **Absence of Patience and Wisdom** / **无耐亦无智** **[DATA]**, **[WIKI]** ([poedb area](https://poedb.tw/us/Absence_of_Patience_and_Wisdom)) |
| Area level | 83 (quest) / 84 (regular) / 85 (Uber) **[WIKI]** |

### Entry

- Regular: place an **Incandescent Invitation** in a personal Map Device **[WIKI]** ([poewiki](https://web.archive.org/web/2025id_/https://www.poewiki.net/wiki/Searing_Exarch); [poedb](https://poedb.tw/us/Absence_of_Patience_and_Wisdom) shows map-device recipe rows at level 83/84 for `CleansingFireOrbRank5` / `CleansingFireOrbQuest5`).
- Invitation acquisition: quest version drops after defeating **The Black Star**; after the quest, the tradeable version drops from the map boss in the **28th T14+ map influenced by the Searing Exarch**, repeatable every 28 maps **[WIKI]**. Maxroll adds the Atlas passive `Baptised by Fire` can double progress **[COMM]** ([maxroll](https://maxroll.gg/poe/bosses/the-searing-exarch-boss-guide)).
- Uber: **five Blazing Fragments** in the Map Device, area level 85 **[WIKI]**, **[COMM]**. `Blazing Fragment` drops from `Nightmare of Catarina` in the Ziggurat map **[DATA]** ([poedb](https://poedb.tw/us/Blazing_Fragment)).
- Not an Atlas mechanic in the "run a map" sense: the arena is a standalone boss zone — poedb tags it `map_not_on_atlas`, `no_echo`, `cannot_be_twinned`, `dungeon`, `temple`, `urban`, `indoors_area` **[DATA]**.

### Arena rules that matter mechanically

- Area mods, verbatim: **"Players do not gain Experience"**, **"Players do not lose Experience on Death"** **[DATA]** (poedb area page). Corroborated by the wiki: isolated arena encounters "do not cause experience loss on death, but do not grant experience on killing them either" **[WIKI]** ([Pinnacle boss](https://web.archive.org/web/2025id_/https://www.poewiki.net/wiki/Uber_pinnacle_boss)).
- Since 3.26.0 pinnacle fights apply **Temporal Interference**, an unremovable debuff that **prevents pausing** **[WIKI]**. This is a fight-level mechanic that will matter if client-side evidence includes pause handling.
- Arena hazards: **Searing Rune** ground tiles (§5.2) and the moving flame wall's residue (§5.2). I found **no** documented "ground fire residue" separate hazard — the closest documented thing is the Searing Rune tiling.

---

## 2. Stat block (the one exact block I found)

**[DATA]** — poedb `The Searing Exarch`, "The following values do not include map affix bonuses, monster buff bonuses, altar bonuses, atlas skill bonuses." Two different layers must not be confused:

**(a) Monster-type multipliers** (apply at every level):

| Field | Value |
|---|---|
| Life | **1430%** (`life = 14.3`) |
| Energy Shield from Life | **50%** (`energyShield = 0.5`) |
| Evasion | **+50%** |
| Ailment Threshold | **301%** |
| Damage | **260%** (`damage = 2.6`) |
| Accuracy | 100% |
| Critical Strike Chance | +5% |
| Critical Strike Multiplier | +130% |
| Attack Distance | 4 ~ 20 |
| Attack Time | 1.5 s |
| Damage Spread | **±0%** |
| Experience | 200% |
| Model Size | 100% |
| Phys Convert Ele | 300% |

**(b) Computed values at area level 84:**

| Field | Value |
|---|---|
| Life | **42,002,733** |
| Energy Shield | **116,295** |
| Armour | **99,834** |
| Evasion Rating | 12,180 |
| Damage | 2,823 |
| Spell Damage | 4,213 |
| Accuracy | 1,076 |
| Attack Time | **1.005 s** |
| Experience | 145,750 |
| Minion Life | **7,938,297** |
| Minion Energy Shield | 21,979 |
| Minion Damage | 2,394 |
| Ailment Threshold | 4,155,333 |
| Chill / Shock / Scorch threshold | 13,139 |
| Brittle threshold | 74,335 |
| Sap threshold | 36,301 |

**Resistances (identical in poedb data and the wiki infobox):** Fire **50%**, Cold **50%**, Lightning **50%**, Chaos **30%** **[DATA]**, **[WIKI]**.

**Hard "cannot be" flags, verbatim from the monster mod list [DATA]:**
- `Action Speed cannot be modified to below 50% of base value` — aka **Cannot Be Fully Slowed** in the wiki infobox **[WIKI]**
- `cannot be stunned for ms after stun finished [4000]`
- `cannot be stunned while stunned [1]`
- `Cannot be Knocked Back` — **Immune To Knockback** in the wiki infobox **[WIKI]**
- plus `monster dropped item rarity +% [10000]` / `[30000]`, `monster slain experience +% [100]`, `unique monster guarantee one rare [1]`

**Immunity flags:** the only *damage* immunity documented anywhere is phase-scoped, not a stat: "The Searing Exarch is now immune to damage during their **Fires of a Thousand Suns** phase." — **3.17.1 patch note [WIKI]**. It is corroborated behaviourally: "the Exarch becomes invulnerable and sends lines of meteors across the arena" **[COMM]** ([farmofexile](https://farmofexile.com/poe1/article/the-searing-exarch-farm)).

**No level-85 (Uber) stat table exists on poedb** — only the 84 table is published. See §9.

---

## 3. Phase structure — how many phases?

**Two phases, both HP-threshold-triggered; no timer, no scripted transition found.** This is **[COMM]** but two independent guides agree and it is the only concrete claim available:

- **Phase 1 — above 75% health.** Ability set: Default Attack, Flame Dash, **Flame Wall ("Disintegration!")**, **Mortar ("Annihilation!")**, **Searing Rune** **[COMM]** maxroll.
- **Phase 2a — below 75%.** Adds **Lantern Explosion ("Incineration!")** **[COMM]** maxroll.
- **Phase 2b — below 50%.** Adds **Rolling Meteor Wall ("The fires of a thousand suns!")**: "the boss teleports away and summons lines of fiery meteors that travel across the Arena from one side to the opposite" **[COMM]** maxroll.

So functionally it is **one continuous fight with two added abilities gated at 75% and 50%**, plus a repeated invulnerable meteor sub-phase. Maxroll explicitly calls it "two different phases" **[COMM]**.

**Conflict:** an aggregator claims "'The fires of a thousand suns!' will trigger when the Searing Exarch reaches around **20%** health" **[COMM]** ([poecurrency](https://www.poecurrency.com/news/path-of-exile-how-to-beat-searing-exarch-boss), via search snippet). Maxroll says **50%**. Data cannot settle it (no phase-gate stat exists in the skill rows). **I treat 50% (maxroll) as the better-supported value** and flag 20% as unreconciled — it may describe an *additional* later invocation of the same meteor phase rather than its first appearance.

**Enrage / DPS check:** **not found in any source.** No hard enrage, no soft timer, no documented "you must kill before X" mechanic. The nearest things to a DPS check are **[COMM]**: (a) farmofexile's warning that the *Buffered* invitation mod makes the fight unwinnable on a low-DPS build because "the Exarch recharges [energy shield] fully during every immunity phase"; (b) dying "several meteor phases" implies the meteor phase recurs while you fail to kill. Neither is presented by its source as a designed enrage.

---

## 4. Skill roster from raw data — the authoritative list

**[DATA]** — poedb spectre block for `CleansingBoss`. The in-game `skillList` is, **in order**:

`MeleeAtAnimationSpeedFireUnique`, `SSMUberExarchMinotaur`, `MMSCleansingBossBugBarrage`, `GACleansingBossDashSlash`, `GSCleansingBossLanternExplosion`, `GSCleansingBossLanternExplosionUber`, `EASCleansingBossBugBarrage`, `EASCleansingBossMurderLantern`, `DTTCleansingBossDashSlash`, `CleansingFireWall`, `CleansingFireWall2`, `CleansingFireWall3`, `CleansingFireWall4`, `CleansingFireWall5`, `SummonMovingFlameWall`, `PushMovingFlameWall`.

The id prefixes look like animation/gameplay-marker classes (`EAS`/`DTT`/`MMS`/`GA`/`GS`/`SSM`) — **that reading is my inference, not documented**; what *is* documented by the data is that the `EAS*` pair carries **no damage stats at all**, only `action_attack_or_cast_time_uses_animation_length`, while their `MMS`/`GS`/`GA` counterparts carry the damage. Read that pair as **pose/telegraph** and its counterpart as **payload**.

### 4.1 Full table (numbers verbatim from poedb)

| Internal id | Community name / voice line | Cast | Cooldown | Damage | Type | Notes from data |
|---|---|---|---|---|---|---|
| `MeleeAtAnimationSpeedFireUnique` | "Default Attack" | animation length | — | **5604** base; **75%** attack damage (25% less) | 75% phys→fire | “Strike your foes down with a powerful blow.” |
| `DTTCleansingBossDashSlash` | Flame Dash / leap (movement) | **1.333 s** | **3 s** | none | — | `leap slam minimum distance [60]`, `spell maximum action distance +% [-50]`, `walk emerge extra distance [10]` |
| `GACleansingBossDashSlash` | the dash's *hit* | — | — | **5604** base; **93.75%** attack damage (6.25% less) | 50% phys→fire, `is_area_damage` | triggered by the DTT skill |
| `MMSCleansingBossBugBarrage` | **"Annihilation!"** mortar/barrage | **1 s** | — | **1095–1642** physical (75% → fire), **+30% more**, 20% ignite chance, **15% fire pen** | phys+fire, area+projectile | "Generic monster mortar skill"; `number_of_projectiles_override` **1 at low level → 3 at the level-85 row**; `projectile_spread_radius` 30→**40**; `active skill area of effect radius +% final [50]` |
| `EASCleansingBossBugBarrage` | the *telegraph* for the above | **4 s** | **10 s** | none | — | animation-length cast only |
| `GSCleansingBossLanternExplosion` | **"Incineration!"** Lantern Explosion | 1 s | — | **23,191–34,786 Fire** | fire, area | `cannot be blocked or dodged or suppressed`; `voll slam damage +% final at centre [300]` → up to **4× at centre**; `monster penalty against minions damage +% final vs player minions [-75]` |
| `EASCleansingBossMurderLantern` | the *telegraph* for the above | **6 s** | **22 s** | none | — | animation-length cast only |
| `SSMUberExarchMinotaur` | Molten Minotaur summon | 1 s | — | — | — | `number_of_monsters_to_summon [1]`, `alternate_minion [610]`, `summoned monsters are minions [1]`, `minion dies when parent dies [1]`, `minion dies when parent deleted [1]`, `monster no drops or experience [1]` |
| `SummonMovingFlameWall` | **"Disintegration!"** flame wall | **2.5 s** | **15 s** | **3308–4962 Fire** | fire, area | `is area damage`; level-2 row (req. level **85**) multiplies base to **2–3×** → the Uber wall hits far harder |
| `PushMovingFlameWall` | drives the wall | 2 s | **1 s** | none | — | no stats at all — a mover, not a hit |
| `CleansingFireWall` | **meteor line** (the "Rolling Meteor Wall") | **2.2 s** | **75 s** | **7122–10683 Fire** | fire, projectile, area | repeats **8**; **20** projectiles/line; **Maven destroys 6**; spawn delay **2500 ms**; move delay **2000 ms** |
| `CleansingFireWall2` | same, later | 2.2 s | 75 s | 7122–10683 | — | repeats **12**; Maven destroys **7**; delay **1500 ms** |
| `CleansingFireWall3` | same, later | 2.2 s | 75 s | 7122–10683 | — | repeats **16**; Maven destroys **8**; delay **1000 ms** |
| `CleansingFireWall4` | same, later | 2.2 s | 75 s | 7122–10683 | — | repeats **17**; Maven destroys **9**; delay **900 ms** |
| `CleansingFireWall5` | same, later | 2.2 s | 75 s | 7122–10683 | — | repeats **18**; Maven destroys **10**; delay **800 ms** |

**All five `CleansingFireWall*` additionally carry, verbatim:** `Hits always Ignite`, `cannot be blocked or dodged or suppressed`, `base is projectile`, `apply gauntlet ruin on hit`, `trigger spawners time between min ms [500]` / `max ms [1500]`, `levelRequirement 83`.

### 4.2 The single most important naming trap here

**`CleansingFireWall` is NOT the flame wall.** Its own stats prove it is the **meteor/starfall line** from the "fires of a thousand suns" phase: 20 projectiles per line, a `cleansing_fire_maven_projectiles_to_destroy` counter (6→10) that is *exactly* the Maven-destroys-some-meteors mechanic described by every guide **[COMM]**, `always_ignite`, and per-variant repeat counts.

The actual **flame wall** is `SummonMovingFlameWall` + `PushMovingFlameWall` (a summoned wall shoved along the ground), and the Object Type block confirms the geometry: `on_effect_event_end_face_for_SummonMovingFlameWall = "SetTargetLocation( GetLocation()+RotateLocation( [0, -25] ) );"` — the wall is placed **25° off the boss's facing** **[DATA]**.

If client evidence is matched by internal name, do not map `CleansingFireWall` → "flame wall".

---

## 5. The attack roster as a fight flow, with telegraphs and dodgeability

Tier note: this section is mostly **[COMM]**; the damage numbers and flags are **[DATA]**.

### 5.1 Order of use

Community guides consistently describe a **3-ability core cycle** in phase 1 — Flame Wall, Mortar, Dash — plus ground runes; maxroll adds that the order is not fixed and that **the boss announces each special with a voice line**, and recommends enabling sound for exactly that reason **[COMM]**:
> "Enable sound in your settings, since he always yells before using any of his special abilities." — maxroll

Rock Paper Shotgun independently frames it as "cycling through three main abilities… Each of these is foreshadowed by a specific voice line" **[COMM]** ([RPS](https://www.rockpapershotgun.com/path-of-exile-searing-exarch-boss), via search snippet).

**So: the fight's sequence is not a fixed script; it is a priority cycle gated by HP thresholds.** No source gives a hard order.

### 5.2 Per-attack: telegraph, type, dodgeable?

| Attack | Telegraph | Damage type | Dodgeable by movement? | Rough damage |
|---|---|---|---|---|
| **Flame Wall — "Disintegration!"** | voice line + a wall summons and is pushed across the ground; wall sits 25° off facing **[DATA]** | Fire | **Yes** — walk out of the lane; blink over it **[COMM]** | 3308–4962 Fire per hit **[DATA]**, ×2–3 on the level-85 Uber row **[DATA]** |
| **Mortar/barrage — "Annihilation!"** | voice line, then a 4 s telegraph animation (`EAS…BugBarrage`, 10 s CD) then channelled mortar volleys that **follow your position** | Physical (75% → Fire), penetrates 15% fire res **[DATA]** | **Yes, by moving** — "you just have to walk around in circles" **[COMM]** | 1095–1642 base **[DATA]** (+30% more, 3 projectiles at lvl 85) |
| **Lantern Explosion — "Incineration!"** | 6 s telegraph animation (22 s CD), a charge-up, then a **huge warning circle** | Fire | **Yes** — leave the circle; **cannot be blocked, dodged or suppressed**, and it **one-shots** most builds **[COMM]** | **23,191–34,786 Fire**, **×4 at centre** **[DATA]** |
| **Rolling Meteor Wall — "The fires of a thousand suns!"** | voice line; boss **teleports away and is damage-immune** (3.17.1) **[WIKI]**; lines of meteors sweep across the arena | Fire, **always ignite**, cannot be blocked/dodged/suppressed **[DATA]** | **Not by side-stepping** — you must use the **Maven-made gaps**, blink through, or body-block with minions/totems/Frost Wall **[COMM]**; "Teleport skills like Flame Dash pass through them safely" **[COMM]** | **7122–10683 Fire per meteor** **[DATA]** |
| **Searing Rune** | floor **tiles that slide across the arena** **[COMM]** | Fire **damage over time** **[COMM]** | **Yes** — step off; the rune itself is the hazard, not a projectile | **DoT, amount not published** (§9) |
| **Default melee / dash-slash** | body animation (`DTTCleansingBossDashSlash`, 1.333 s cast, **3 s CD**) | 50–75% phys→fire | **Yes** — sidestep; he closes distance with a leap-slam (min distance 60) **[DATA]** | 5604 base at 75% / 93.75% attack damage **[DATA]** |
| **Molten Minotaur summon** | appears at the start of each meteor phase (**Uber only**) **[COMM]** | melee (physical) | N/A — must be killed | see §6 |

### 5.3 What the wiki's own (truncated) skill sections imply

The poewiki article's **Skills** section carries exactly **two** skill icons: **Flame Wall** and **Blazing Salvo** **[WIKI]** — i.e. the wiki documents his kit as two named player-gem analogues: the flame wall, and the mortar (a channelled Blazing Salvo). A search snippet of the wiki text confirms the latter wording: *"Mortar - 'Annihilation!' - casts a channelled version of Blazing Salvo"* **[WIKI, via search snippet only — body text not retrievable]**. This matches `MMSCleansingBossBugBarrage` being a `MMS` mortar with 3 projectiles and a spread radius.

The **Strategy** section's icon strip is **Summon Skeletons**, **Frost Wall**, **Flame Dash** **[WIKI]** — i.e. the wiki's own recommended answers are body-blocking and blinking, which corroborates the community advice without repeating it.

---

## 6. Minions / adds

**Adds are part of the fight, but only in the Uber version, and only one kind is confirmed.**

- `SSMUberExarchMinotaur` — summons **exactly 1** monster per cast, `alternate_minion [610]`, flagged `summoned monsters are minions`, `minion dies when parent dies`, `minion dies when parent deleted`, `monster no drops or experience` **[DATA]**. No cooldown or cast time is listed in its level row beyond cast 1 s and no CD field — **the data available does not state when it fires.**
- Name: **Molten Minotaur** **[WIKI]**/**[DATA]**. 3.18.1 patch note: *"Reduced the damage of Molten Minotaur's enraged slam attack by 25%"* **[WIKI]** — so it has an **enraged slam** attack.
- Timing/behaviour **[COMM]** maxroll: "Summons a Molten Minotaur at the beginning of each Rolling Meteor phase. These chase you around and deal massive damage. They don't despawn and have to be defeated in time before the next appear."
- The poedb `Molten_Minotaur` page shows its spectre source as `Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingFodder2` with packs `Daemon, Molten Minotaur`, tags incl. `beast`, `demon`, `eldritch`, `flesh_armour`, `large_model`, `melee`, `very_slow_movement`, and a modifier `stance movement speed +% final [300]`; one variant carries the tag **`uber_exarch_minotaur_augury_tag`** **[DATA]** ([poedb](https://poedb.tw/us/Molten_Minotaur)).
- Supporting stat: the boss's own table lists **Minion Life 7,938,297 / Minion ES 21,979 / Minion Damage 2,394** at area level 84 **[DATA]** — these are the add's numbers.

**Molten Imp / Molten Golem / Molten Wretch / Molten Phantasm: I could not find any of these.** They are **not** in the Exarch's 16-skill list, not in the poedb monster page, and not in any guide I read. The only non-boss Eldritch "Fodder"-family metadata visible is `CleansingFodder2` (the Minotaur's source). Treat the other names as **unverified/possibly conflated with other Eldritch content** — do not use them.

Related but distinct: the Atlas mastery text mentions "Monster Packs Influenced by The Searing Exarch in your Maps have 2% chance to contain an additional Possessing **Flame Wraith**" **[DATA]** — a *mapping* monster, nothing to do with the boss arena.

---

## 7. "Cleansing Fire" — what it actually is

**It is not a fight mechanic the player interacts with. It is the cosmic entity the Exarch serves.** **[WIKI]**

From `Cleansing_Fire` (note: the article is titled **The Cleansing Fire**):
> "**The Cleansing Fire** is a cosmic force that The Black Star and The Searing Exarch are serving. It is unknown if this entity will ever directly appear in-game, but it is referred to in in-game flavour text and dialogues."
> "Moreover, the internal use tag for The Searing Exarch Altar mod is `cleansing_fire_altar`."
— [poewiki, Cleansing Fire](https://web.archive.org/web/2025id_/https://www.poewiki.net/wiki/Cleansing_Fire)

Consequences worth carrying into the client evidence:
- `cleansing_fire_*` is used as an **internal namespace**, not a mechanic name: `cleansing_fire_altar` (Eldritch altar mods), `cleansing_fire_boss` (the Object Type block sets `on_construction_complete = "globals.cleansing_fire_boss = this;"` **[DATA]**), and the `cleansing_fire_*` stat names inside the meteor skill **[DATA]**. Searching client strings for "cleansing_fire" will hit the *meteor/flame* systems, the altar system, and the boss global — three different things.
- The Exarch's *lore* affiliation also explains item flavour text on Forbidden Flame / Archive Reliquary Key **[WIKI]**, which is irrelevant to the fight.
- The only player-facing thing named after it inside the arena is the meteor line's internal id (`CleansingFireWall`) and its `apply gauntlet ruin on hit` flag **[DATA]**. `apply_gauntlet_ruin_on_hit` is **not explained by any source I found** — see §9.

---

## 8. Uber variant

- Name: **Uber Exarch** **[WIKI]** (listed under "Uber boss variants" on the [Pinnacle boss](https://web.archive.org/web/2025id_/https://www.poewiki.net/wiki/Uber_pinnacle_boss) page, link target `Uber_Exarch`).
- Access: **5 Blazing Fragments** in a personal Map Device; **area level 85** **[WIKI]**, **[COMM]**. (`Blazing Fragment` flavour: "The Absence of Patience and Wisdom is level 85 / The Searing Exarch's full power is unleashed…") **[WIKI]**
- Historical note **[WIKI]**: Ubers were introduced in **3.18.0** via Atlas keystone passives; **3.24.0** removed those keystones (incl. `Throw the Gauntlet`) and replaced them with fragments.

**Documented changes [COMM] (maxroll — the wiki's own change list did not survive extraction):**
- "Area Mod: **Monster take 70% less Damage**"
- "**2 additional Projectiles** (this makes his 'Annihilation!' Mortars way more deadly!)"
- "Summons a **Molten Minotaur** at the beginning of each Rolling Meteor phase… They don't despawn and have to be defeated in time before the next appear."
- "Each Rolling Meteor phase spawns **16 lines of Meteors**."

**Reconciliation with data:** the +2-projectiles claim is *consistent with* the mortar skill's own level table — `number_of_projectiles_override` is **1** on the low-level row and **3** on the `levelRequirement = 85` row, with `active_skill_damage_+%_final` going **−20% → +30%** **[DATA]**. So at least part of "Uber gets +2 projectiles" is a property of the *skill at area level 85*, not necessarily a separate area mod. **The "70% less Damage" area mod is NOT present in any poedb page I retrieved** — unverified in game data. Flagged in §9.

Also Uber-only **[DATA]**: `GSCleansingBossLanternExplosionUber` — same 23,191–34,786 Fire as the normal version **plus `base_skill_effect_duration [10000]`** (10 s). That is the only *statistical* difference between a normal and Uber skill in the whole skill list.

**Drops [WIKI]** (from the wiki's own table, "Estimated drop rates from version 3.26.0… Actual drop rates may vary", n=317 regular / 650 uber kills):
- Regular guaranteed uniques: Dawnbreaker 63%, Dawnstrider 35%, Dissolution of the Flesh 2%.
- Uber guaranteed uniques: The Annihilating Light 45.5%, Annihilation's Approach 29%, Crystallised Omniscience 24%, The Celestial Brace 1.5%.
- Uber encounter-specific: Forbidden Flame (hidden Ascendancy notable variant), Archive Reliquary Key 1.5%, Curio of Absorption 5%.
- Additional (both, affected by area IIQ on regular): Omniscient Voidstone (quest, first kill), Forbidden Flame 5%, Exceptional Eldritch Ember 15%, Eldritch Orb of Annulment 5%, Eldritch Chaos Orb 5%, Eldritch Exalted Orb 5%, Auspicious Ambitions <1%.

---

## 9. Conflicts, and what I could not find

### Conflicts (recorded, not smoothed)

1. **How many Blazing Fragments for Uber — 4 or 5?** poedb's embedded "Community Wiki" blurb on the [Blazing Fragment](https://poedb.tw/us/Blazing_Fragment) page says *"Using **4** of these fragments in the Map Device opens portals to the Uber Exarch encounter."* But poewiki prose says *"Using **five** Blazing Fragments…"*, maxroll says 5, and poedb's own map-device recipe table lists **5** `UberBossKeySearingExarch` icons. **Resolution: 5.** The poedb blurb is stale.
2. **Meteor-phase HP gate — 50% or 20%?** maxroll 50% vs poecurrency ~20%. Unresolved; see §3. 50% favoured.
3. **Uber "+2 projectiles" and "70% less damage" — area mods, or just level-85 skill/area scaling?** maxroll attributes both to an "Area Mod"; the data shows the projectile count and damage multiplier *changing on the skill's own level-85 row*, and contains **no** "70% less damage" line on the pages I retrieved. Both stories can be partly true; neither is fully confirmed by data.
4. **Which ability is "the flame wall"?** Guides say "Flame Wall"; the internal `CleansingFireWall` is the **meteor line**. §4.2. This is a naming conflict between community vocabulary and internal ids, and it will bite an evidence-matching pass.
5. **Searing Rune may be conflated with a T17 map mechanic.** Guides list "Searing Rune" as one of the boss's attacks, but there is also a **T17 "Runes of the Searing Exarch"** map hazard with the same debuff text ([reddit](https://www.reddit.com/r/pathofexile/comments/1ffqxmy/how_to_deal_with_runes_of_the_searing_exarch_on), [forum](https://www.pathofexile.com/forum/view-thread/3818910)). The debuff wording quoted in the forums — *"Searing Rune: Deals Fire Damage over time and prevents recovery of Life or Energy Shield. Applies while standing on the rune."* and *"Cauterised Flesh: You have -5% maximum Fire Resistance and your Travel Skills have 50% reduced Cooldown Recovery Speed. Persists for 10 seconds after moving off"* — is **community-quoted in-game text**, and I could not confirm from data that it is the same asset used in the boss arena. Treat "Searing Rune is in the boss fight" as **[COMM], medium confidence**.

### Not found (explicit gaps)

- **No documented cooldown/interval for the meteor phase as a phase.** The five `CleansingFireWall*` skills each carry a 75 s cooldown, but that is a per-skill field, and a 75 s CD looks implausible as the phase cadence; **no source states the phase trigger, duration, or repeat cadence.** This is the biggest hole.
- **No documented hard enrage, soft timer, or DPS check.**
- **No phase-transition scripted event documented** (no "at 66% he teleports and does X" in any source). The Object Type block shows only `basic_action = "ChangeToStance1"` and a `dialogue` shared state **[DATA]** — suggestive of a stance/phase swap, but the trigger is not in the data I have.
- **No level-85 (Uber) full stat table.** Everything numeric in §2 is **area level 84**. Uber life/damage must be derived (unknown area-level scaling) — do not present 42,002,733 as the Uber life.
- **No damage number for Searing Rune's DoT**, and no radius/size for any attack (only relative area modifiers like `+50%` radius and `voll slam damage +% at centre [300]`).
- **`apply gauntlet ruin_on_hit` is undocumented.** Data shows it on all five meteor variants and on no other skill; no source explains what "gauntlet ruin" does. Likely tied to the `CleansingBossGauntlet` variant and the removed `Throw the Gauntlet` keystone — **that link is my inference, not sourced.**
- **poewiki's Skills / Strategy / Uber-change prose is not retrievable** (Anubis + tabber extraction loss). §5.3 recovers only the icon sets. If exact wiki wording is needed, a human browser session is required.
- **No Chinese names for any individual attack.** Only the boss (焚界者) and the arena (无耐亦无智) are sourced. The widely-used community short form "红王" is **not** from any source I read and I am not asserting it.
- **No YouTube transcript was read** — the video results appeared only as search snippets and were not fetched.

---

## 10. Source list

**Game data**
- https://poedb.tw/us/The_Searing_Exarch — monster block, stat table, all 16 skill rows, spectre block, Object Type block
- https://poedb.tw/cn/The_Searing_Exarch — Chinese name 焚界者, arena 无耐亦无智, Chinese skill descriptions
- https://poedb.tw/us/Absence_of_Patience_and_Wisdom — area, tags, area mods, level-84 stat row
- https://poedb.tw/us/Blazing_Fragment — Uber entry, the "4 fragments" discrepancy
- https://poedb.tw/us/Molten_Minotaur — minion metadata, packs, `uber_exarch_minotaur_augury_tag`

**Wiki (via Wayback; direct access Anubis-blocked)**
- https://web.archive.org/web/2025id_/https://www.poewiki.net/wiki/Searing_Exarch — infobox, entry, drop table, version history
- https://web.archive.org/web/2025id_/https://www.poewiki.net/wiki/Cleansing_Fire — what the Cleansing Fire is
- https://web.archive.org/web/2025id_/https://www.poewiki.net/wiki/Uber_pinnacle_boss — Uber rules, XP-on-death, Temporal Interference
- https://web.archive.org/web/2025id_/https://www.poewiki.net/wiki/Uber_Exarch — redirect to the same article

**Community**
- https://maxroll.gg/poe/bosses/the-searing-exarch-boss-guide — phases 75/50, voice lines, Uber changes
- https://farmofexile.com/poe1/article/the-searing-exarch-farm (Allflame 3.29, updated 2026-11-11) — current-patch attack notes, immunity phase ES recharge
- https://www.poecurrency.com/news/path-of-exile-how-to-beat-searing-exarch-boss — the "~20%" claim (search snippet)
- https://www.rockpapershotgun.com/path-of-exile-searing-exarch-boss — 3-ability cycle + voice lines (search snippet)
- https://www.pathofexile.com/forum/view-thread/3818910 and https://www.reddit.com/r/pathofexile/comments/1ffqxmy/ — Searing Rune debuff wording (community-quoted)
