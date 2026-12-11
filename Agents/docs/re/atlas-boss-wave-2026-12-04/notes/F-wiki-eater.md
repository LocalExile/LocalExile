# The Eater of Worlds (灭界者 / 蓝王) — public-documentation dossier

Boss metadata: `Metadata/Monsters/AtlasInvaders/ConsumeMonsters/ConsumeBoss`
(https://www.poewiki.net/index.php?title=The_Eater_of_Worlds&action=raw)

Arena: **Absence of Symmetry and Harmony** (https://www.poewiki.net/index.php?title=Absence_of_Symmetry_and_Harmony&action=raw)

Scope note: this file is the **docs-only** side. Everything below comes from poewiki wikitext, poedb.tw datamined
tables, or a community guide; nothing here was verified against the LocalExile client. Where the wiki and a
community guide disagree, both are recorded.

---

## 1. Identity & naming

- The Eater of Worlds is one of the **Eldritch Horrors**, serving the cosmic force called **the Tangle**; it was a Pinnacle boss of the Atlas of Worlds during the *Siege of the Atlas* (3.17.0) (https://www.poewiki.net/index.php?title=The_Eater_of_Worlds&action=raw)
- Exact metadata id is `Metadata/Monsters/AtlasInvaders/ConsumeMonsters/ConsumeBoss`, matching the task's stated internal path (https://www.poewiki.net/index.php?title=The_Eater_of_Worlds&action=raw)
- It is typed as a **Pinnacle Atlas Boss**, race/category **Eldritch**, monster type `AtlasInvadersConsumeBoss` / `ConsumeBoss` (https://poedb.tw/us/The_Eater_of_Worlds)
- The four Eldritch Horrors are **The Black Star**, **The Searing Exarch**, **The Infinite Hunger**, **The Eater of Worlds**; Black Star + Exarch serve the *Cleansing Fire*, Infinite Hunger + Eater serve the *Tangle* (https://www.poewiki.net/index.php?title=Eldritch_Horrors&action=raw)
- Chinese client name **灭界者** is confirmed by poedb.tw's Chinese mirror, whose page for `The_Eater_of_Worlds` is titled 灭界者 (https://poedb.tw/cn/The_Eater_of_Worlds)
- Chinese client name for the arena is **无和亦无谐** — poedb.cn renders `Absence_of_Symmetry_and_Harmony` as 无和亦无谐 (https://poedb.tw/cn/The_Eater_of_Worlds)
- The Chinese page also renders 生命转为护盾 ("life converted to shield"), 异常状态临界值 ("ailment threshold"), 行动速度不能调整至低于基础值的 50%, 无法被击退 — the same modifier set as the English page (https://poedb.tw/cn/The_Eater_of_Worlds)
- **红王 = The Searing Exarch**, and its Chinese name is **焚界者** — poedb.tw's Chinese mirror for `The_Searing_Exarch` is titled 焚界者, with arena 无耐亦无智 (Absence of Patience and Wisdom) (https://poedb.tw/cn/The_Searing_Exarch)
- Red/blue pairing is stated explicitly by name in Chinese community writing: "蓝王/灭界者 … 红王/焚界者" in a 3.29-era strategy post (https://www.caimogu.cc/post/2330859.html)
- **贤主 = The Maven** — poedb.tw's Chinese mirror for `The_Maven` is titled 贤主, arena 断情绝境 (Absence of Mercy and Empathy) (https://poedb.tw/cn/The_Maven)
- The nickname 蓝王 comes from the **teal/blue** colour coding: an item with an Eater of Worlds implicit has a teal (blue) symbol on its header, and the influence is described elsewhere as the "blue influence" (https://www.poewiki.net/index.php?title=The_Eater_of_Worlds&action=raw)
- Community guides map 蓝王 → blue influence → Eater explicitly: "The Eater of Worlds (blue influence) spawns cold imbued monsters" (https://maxroll.gg/poe/currency/influence-farming-guide)
- Note the 红/蓝 axis is influence-of-implicits, not arena colour: the Searing Exarch's own Eater-counterpart mechanic is the fire/ember implicit (Exceptional Eldritch Ember) while the Eater's is the ichor implicit (Exceptional Eldritch Ichor) (https://www.poewiki.net/index.php?title=Eldritch_Horrors&action=raw)
- First kill of both Eater and Exarch historically dropped an **Eldritch Voidstone**; since 3.28.0 you receive a Voidstone from killing *both* rather than one from each (https://www.poewiki.net/index.php?title=The_Eater_of_Worlds&action=raw)

---

## 2. Access

- Entry item is the **Screaming Invitation**, used in a personal Map Device; its help text is "Open portals to Absence of Symmetry and Harmony by using this item in a personal Map Device" (https://www.poewiki.net/index.php?title=Screaming_Invitation&action=raw)
- The tradable Screaming Invitation's metadata is `Metadata/Items/MapFragments/Primordial/CurrencyTangleBossKey`, class `MiscMapItem`, tags `primordial_map`, release 3.17.0 (https://www.poewiki.net/index.php?title=Screaming_Invitation&action=raw)
- The **quest** version is a separate item: class `QuestItem`, metadata `Metadata/Items/MapFragments/Primordial/QuestTangleBossKey`; its arena "has a lower area level, and does not have any other area mod" (https://www.poewiki.net/index.php?title=Screaming_Invitation_(quest_item)&action=raw)
- Area level tiers: **83** (quest invitation), **84** (regular/tradable invitation), **85** (Uber) (https://www.poewiki.net/index.php?title=The_Eater_of_Worlds&action=raw)
- The tradable invitation drops from map bosses in **28/28 T14+ maps influenced by the Eater of Worlds**, and this repeats every subsequent 28 maps (https://www.poewiki.net/index.php?title=Screaming_Invitation&action=raw)
- Maxroll gives the same cycle with the intermediate step made explicit: the bosses of influenced map **#14** and **#28** drop the Writhing Invitation (Infinite Hunger) and the Screaming Invitation (Eater) respectively, and the Atlas passive *Etched by Acid* can double progress (https://maxroll.gg/poe/bosses/the-eater-of-worlds-boss-guide)
- Progress is granted the first time an Eldritch Altar appears in a map, so a full clear is not needed — but you must kill the map boss on the 28th map or the cycle repeats with no drop (https://maxroll.gg/poe/bosses/the-eater-of-worlds-boss-guide)
- The Eater fight is gated behind its sub-boss: the Screaming Invitation is only obtainable after defeating **The Infinite Hunger**, who is fought with the **Writhing Invitation** in **Seething Chyme** (https://www.poewiki.net/index.php?title=The_Infinite_Hunger&action=raw)
- The Writhing Invitation (quest) drops from the **T11+ map boss** with the relevant quest state, and opens Seething Chyme at area level **79** (quest) / **83** (tradable) (https://www.poewiki.net/index.php?title=Writhing_Invitation_(quest_item)&action=raw)
- Questline (epilogue, optional, started by talking to **The Envoy** while mapping yellow T6+ maps): pick up the **Flesh Compass** → augment the Map Device with it → run Eater influence in a T9+, T10+, T11+ map → kill the T11 boss for the Writhing Invitation → kill the Infinite Hunger → run T12+, T13+, T14+, T15+, T16+ influenced maps → kill the T16 boss for the Screaming Invitation → kill the Eater of Worlds → talk to **Kirac** for the Grasping Voidstone (https://www.poewiki.net/index.php?title=The_Eater_of_Worlds_(quest)&action=raw)
- Quest rewards: **Atlas Book of Skill (Eldritch)** (1 Atlas passive point + 2 respec points, ×2 for both quests → 2 points and 4 respecs total) and the **Grasping Voidstone** (https://www.poewiki.net/index.php?title=The_Eater_of_Worlds_(quest)&action=raw)
- The quest runs in parallel with *The Maven*, *The Searing Exarch* and *Threads of the Originator* quests (https://www.poewiki.net/index.php?title=The_Eater_of_Worlds_(quest)&action=raw)
- After the quest, the repeatable loop is described on the quest page as "24 Tier 14+ maps" while the item page and wiki boss page say **28** — the two wiki pages disagree and 28 is the figure repeated in both the item page and Maxroll (https://www.poewiki.net/index.php?title=The_Eater_of_Worlds_(quest)&action=raw)
- **Uber access**: four **Devouring Fragments** in the Map Device open the harder instance, area level **85** (https://www.poewiki.net/index.php?title=Devouring_Fragment&action=raw)
- Devouring Fragment metadata is `Metadata/Items/MapFragments/CurrencyUberBossKeyEater`, class `MapFragment`, drop level **84**, release 3.24.0, description text "The Absence of Symmetry and Harmony is level 85 / The Eater of Worlds' full power is unleashed" (https://www.poewiki.net/index.php?title=Devouring_Fragment&action=raw)
- Since 3.28.0 Uber bosses require **4** fragments instead of 5, and the Devouring Fragment now only drops from **Nightmare of Catarina** in the **Ziggurat Map** (`Metadata/Monsters/LeagueBetrayal/BetrayalCatarinaMapBoss`) (https://www.poewiki.net/index.php?title=Devouring_Fragment&action=raw)
- Maxroll's Uber section still says "5 Devouring Fragments" — outdated relative to the 3.28.0 wiki note (https://maxroll.gg/poe/bosses/the-eater-of-worlds-boss-guide)
- A **Forbidden Flesh** with a random uber pinnacle fragment is a possible outcome of *The Forbidden Fruit* recipe (https://www.poewiki.net/index.php?title=Devouring_Fragment&action=raw)
- The "Eldritch" Atlas mechanics relevant to the fight are the two influence toggles on the Map Device (Eater / Exarch buttons), Eldritch Altars in influenced maps, and Eldritch Ichor currency producing Eater implicits (https://www.poewiki.net/index.php?title=The_Eater_of_Worlds&action=raw)
- Eater-influenced maps spawn **cold-imbued monsters specialising in resistance penetration**, so the guide warns to carry excess resistances while farming progress (https://maxroll.gg/poe/currency/influence-farming-guide)
- Atlas passives specific to the Eater include *Eldritch Gaze*, "Eldritch Altars Influenced by The Eater of Worlds have an additional Downside / 50% increased Effect of Upsides", ichor duplication, extra Touching Tentacle Mass packs, and "10% chance to award double progress towards encountering The Eater of Worlds" (https://poedb.tw/us/The_Eater_of_Worlds)

---

## 3. Phases

- The fight is documented as **two phases**: the ordinary arena phase and the **Doom Phase**, which repeats and is entered by the boss shouting "Inescapable doom!" (https://maxroll.gg/poe/bosses/the-eater-of-worlds-boss-guide)
- **≤ ~90% health**: the boss uses only its default attack — summoning three tentacles that slam at the player's location (https://maxroll.gg/poe/bosses/the-eater-of-worlds-boss-guide)
- Below that threshold it unlocks **Lightning Beam** ("Perish!"), **Sphere Slam** ("Hunger!"), **Tentacles Slam** ("Writhing mass!") and the wandering **Horror Orbs** (https://maxroll.gg/poe/bosses/the-eater-of-worlds-boss-guide)
- **Below 75% health** the Doom Phase enters the rotation and recurs regularly thereafter (https://maxroll.gg/poe/bosses/the-eater-of-worlds-boss-guide)
- What ends the Doom Phase: activating **all** of the Maven's spheres — Maven then interrupts the channel; if you fail, the boss finishes the cast and the arena-wide nuke resolves (https://maxroll.gg/poe/bosses/the-eater-of-worlds-boss-guide)
- The Doom Phase failsafe window is documented as **~20 seconds** (https://www.poewiki.net/index.php?title=The_Eater_of_Worlds&action=raw)
- At the end of a failed Doom Phase the boss shouts **"All will be devoured!"** and releases a massive explosion dealing lethal damage in the entire area (https://maxroll.gg/poe/bosses/the-eater-of-worlds-boss-guide)
- The wiki names that finisher **Ultimate Slam**: "extreme lightning and cold damage is dealt to everything in the arena" (https://www.poewiki.net/index.php?title=The_Eater_of_Worlds&action=raw)
- During the Doom Phase the boss **teleports to the centre of the arena** and **becomes invulnerable/untargetable** while channelling (https://www.poewiki.net/index.php?title=The_Eater_of_Worlds&action=raw)
- **No health-threshold re-heal is documented** on either source; the fight does not appear to be a multi-bar phase boss like The Maven, whose health "is fully recovered each phase, and occurs three times" (https://www.poewiki.net/index.php?title=The_Maven&action=raw)
- What *does* refill is **Energy Shield**: rolling the invitation mod "Monsters have #% maximum Life as extra maximum Energy Shield" is explicitly advised against because "the boss will recharge to full Energy Shield if not actively taking damage for some time, or during immunity phases such as the Doom Phase" (https://www.poewiki.net/index.php?title=The_Eater_of_Worlds&action=raw)
- There is an arena-transition at entry rather than mid-fight: "Once you enter the Arena, you have to walk to the other side of the platform in order to engage" (https://maxroll.gg/poe/bosses/the-eater-of-worlds-boss-guide)
- No **enrage timer**, no separate "Tangle's grip" stage and no documented berserk mechanic exist in either source; the only time-limited state is the 20 s Doom Phase window (https://www.poewiki.net/index.php?title=The_Eater_of_Worlds&action=raw)
- **Uber change to phase structure**: the Doom Phase always spawns the **maximum** number of spheres, and **Tentacle Slams now occur during the charging phase** (https://www.poewiki.net/index.php?title=The_Eater_of_Worlds&action=raw)
- Since 3.26.0 players can no longer gain or lose experience in the arena (https://www.poewiki.net/index.php?title=Absence_of_Symmetry_and_Harmony&action=raw)

---

## 4. Abilities

Damage type overall: the boss "mostly deals **lightning** damage with its skills. Few of them have partial physical to lightning conversion (tentacles)" (https://www.poewiki.net/index.php?title=The_Eater_of_Worlds&action=raw).
Every skill's damage below is the poedb skill-base row for a level-84 monster and excludes map affixes, rarity bonuses and the boss's own damage multiplier (https://poedb.tw/us/The_Eater_of_Worlds).

### 4.1 Basic attack — "tentacle spawn"

- wiki: "'''Basic attack''' - tentacles are spawned under the player" (https://www.poewiki.net/index.php?title=The_Eater_of_Worlds&action=raw)
- Shape: three tentacles that slam at the player's current location; the community summary is "side-step to dodge this ability" (https://maxroll.gg/poe/bosses/the-eater-of-worlds-boss-guide)
- It uses the summon skill `SSMAtlasInvadersConsumeBossTentacles`, which spawns **1** minion with `summon specific monsters radius +% [-90]` — i.e. the spawn spread is deliberately tight — and the minions die with the parent and give no drops or XP (https://poedb.tw/us/The_Eater_of_Worlds)
- The summoned tentacles' attack wrapper is `GAConsumeBossTentacleSlam` (135.63% attack damage, 75% phys→lightning) with `GAConsumeBossTentacleSlamEmerge` (87.5%) and `GAConsumeBossTentacleSlamRetract` (44.84%, `cannot_stun`) variants (https://poedb.tw/us/The_Eater_of_Worlds)
- `GAConsumeBossTentacleSlamSmall` exists at **43.75%** attack damage and is the small-tentacle variant (https://poedb.tw/us/The_Eater_of_Worlds)
- Since 3.22.1d, damage from the small tentacles is attributed **to The Eater of Worlds** rather than to the tentacles, so Avenging Flame targets the boss and Invitation modifiers like Unique Boss Damage apply to it (https://www.poewiki.net/index.php?title=The_Eater_of_Worlds&action=raw)
- **Uber delta**: the default tentacle attack "now attacks in a small ring, dealing overlapping damage" (https://www.poewiki.net/index.php?title=The_Eater_of_Worlds&action=raw)

### 4.2 Sphere Slam — "Hunger!"

- wiki: "glides to the player's location and channels a large sphere around itself for **~2 seconds**, before delivering a slam around itself. The boss often repeats the spell one more time. **Very high damage**" (https://www.poewiki.net/index.php?title=The_Eater_of_Worlds&action=raw)
- Community: "This ability can be repeated multiple times and one-shots most builds with ease. The animation is slow, so just run far enough away" (https://maxroll.gg/poe/bosses/the-eater-of-worlds-boss-guide)
- Internal skill is `GSConsumeBossSlam`: **cast time 4 sec**, **cooldown 10 sec**, Deals **11814–35441 Lightning**, `apply_gauntlet_ruin_on_hit`, `is_area_damage` (https://poedb.tw/us/The_Eater_of_Worlds)
- The glide component is `DTTConsumeBossDashSlam` (cast 4 sec) / `DTTConsumeBossDash` (cast 1.2 s, cooldown 8 s), both with `leap slam minimum distance [60]` and `spell maximum action distance +% [-40]` (https://poedb.tw/us/The_Eater_of_Worlds)
- **Uber delta**: "Sphere Slams have a much bigger area of effect" (https://www.poewiki.net/index.php?title=The_Eater_of_Worlds&action=raw)

### 4.3 Tentacles Slam — "Writhing mass!"

- wiki: "after a delay, summons a set of tentacles that slam in a direction. **Medium damage**" (https://www.poewiki.net/index.php?title=The_Eater_of_Worlds&action=raw)
- Community: "multiple huge Tentacles slam on the ground in one direction. This isn't a lethal ability, but should be avoided" (https://maxroll.gg/poe/bosses/the-eater-of-worlds-boss-guide)
- The **donut** and directional patterns are separate triggerable skills: `GTConsumeBossTentacleDonut`, `GTConsumeBossTentaclePattern1` … `GTConsumeBossTentaclePattern5`, each cast time **1 sec** (https://poedb.tw/us/The_Eater_of_Worlds)
- **Uber-only** pattern variants: `GTConsumeBossTentacleDonutUber`, `GTConsumeBossTentaclePatternUber`, `SOConsumeBossBigTentacleUber`, `GTConsumeBossTentacleRuckusUber` — all listed only on the Uber skill list (https://poedb.tw/us/The_Eater_of_Worlds)
- **Uber delta**: "Tentacle Slams are wider and have different patterns (**long wall, 6 sided star**)" (https://www.poewiki.net/index.php?title=The_Eater_of_Worlds&action=raw)
- The community guide repeats the same two shapes for Uber (https://farmofexile.com/poe1/article/uber-eater-of-worlds-farm)

### 4.4 Lightning Beam / Disintegrate Beam — "Perish!"

- wiki: "channels for **~1 second**, then fires a Shocking beam. Somewhat easily sidestepped. **High damage**" (https://www.poewiki.net/index.php?title=The_Eater_of_Worlds&action=raw)
- Internal name is `GSConsumeBossDisintegrateBeam`: **cast time 2.5 sec**, **cooldown 7 sec**, Deals **5815–17446 Lightning**, **Hits always Shock**, and **"Shocks from your Hits always increase Damage taken by at least 30%"** (`shock_minimum_damage_taken_increase_% = 30`) (https://poedb.tw/us/The_Eater_of_Worlds)
- It also carries `apply_gauntlet_ruin_on_hit` and `is_area_damage` (https://poedb.tw/us/The_Eater_of_Worlds)
- The triggered/repeat instance is `GSConsumeBossDisintegrateBeamTriggered`, same 2.5 s cast and same damage, but with `active skill area of effect radius +% final [50]` — a **50% wider** beam (https://poedb.tw/us/The_Eater_of_Worlds)
- Aiming behaviour (community, and the most actionable dodge note): "The Eater of Worlds turns to follow your character's movement before releasing the shot", giving three options — "Side-step in the last second (if you're close) / Teleport away as the beam fires / **Run behind the boss**" (https://maxroll.gg/poe/bosses/the-eater-of-worlds-boss-guide)
- **Uber**: replaced by `EASConsumeBossUberBeam` (cast **2.73 s**, cooldown 7 s), and the wiki states the beam "now tracks the player and repeats two additional times" (https://poedb.tw/us/The_Eater_of_Worlds) (https://www.poewiki.net/index.php?title=The_Eater_of_Worlds&action=raw)
- Block/dodge: **not** flagged `cannot_be_blocked_or_dodged_or_suppressed` in the datamined rows, unlike the Ultimate Nuke — so the beam is presumably normally mitigable, though neither source states it outright (https://poedb.tw/us/The_Eater_of_Worlds)

### 4.5 Doom Laser — the Doom Phase beam

- The wiki calls it **Doom Laser**: the boss "begins to channel, while tracking the player with Doom Laser with a steadily growing AoE from above. Doom Laser applies a debuff that increases damage taken (**Inescapable Doom**)" (https://www.poewiki.net/index.php?title=The_Eater_of_Worlds&action=raw)
- Internal skill `ConsumeBossDoomLaser`: cast time **1 sec**, Deals **244.8–734.5 Lightning**, `Your Hits cannot Stun Enemies`, **Base secondary duration 2.5 seconds**, `+1 metre to radius`, `infinite skill effect duration`, `is area damage` (https://poedb.tw/us/The_Eater_of_Worlds)
- The per-tick damage is deliberately tiny relative to the other skills — the threat is the growing AoE plus the stacking damage-taken debuff, which matches the community description "Staying in the Beam's effect increases its area and stacks up" (https://maxroll.gg/poe/bosses/the-eater-of-worlds-boss-guide)
- The `Inescapable Doom` debuff was added in **3.18.0**: "Their Doom Laser Skill now applies an Inescapable Doom debuff which causes characters to take increased damage" (https://www.poewiki.net/index.php?title=The_Eater_of_Worlds&action=raw)
- The boss object exposes a scripted function for ending the laser: `Functions { EndGroundLaser = "DispatchActionEvent( end_ground_laser );" }` (https://poedb.tw/us/The_Eater_of_Worlds)

### 4.6 The Doom Phase spheres (Maven mechanic)

- "Purple spheres are spawned around the arena by **Maven**. The player has to stand in the circle around each sphere for a few moments to activate them (the sphere begins to glow distinctly)" (https://www.poewiki.net/index.php?title=The_Eater_of_Worlds&action=raw)
- Community timing: roughly **one second** of standing per sphere, and an activated sphere "glows brightly" (https://maxroll.gg/poe/bosses/the-eater-of-worlds-boss-guide)
- Recommended mobility tech: blink skills (Dash, Flame Dash) to hop sphere-to-sphere, plus a Quicksilver Flask (https://maxroll.gg/poe/bosses/the-eater-of-worlds-boss-guide)
- Hardcore advice from the same guide: log out immediately on hearing the failure voice line if the phase will not be completed (https://maxroll.gg/poe/bosses/the-eater-of-worlds-boss-guide)

### 4.7 Ultimate Slam / Ultimate Nuke — "All will be devoured!"

- wiki: "'''Ultimate Slam''' - If the player fails to activate all spheres in ~20 seconds, extreme lightning and cold damage is dealt to everything in the arena" (https://www.poewiki.net/index.php?title=The_Eater_of_Worlds&action=raw)
- Internal skill `GSTangleUltimateNuke`: cast time **1 sec**, **Deals 72482–108723 Cold Damage** *and* **72482–108723 Lightning Damage**, `Hits always Shock`, `Always Freezes enemies`, `active skill area of effect radius +% final [40]`, and critically **`cannot be blocked or dodged or suppressed [1]`** (https://poedb.tw/us/The_Eater_of_Worlds)
- Because it is a dual-element hit of ~145k–217k pre-mitigation before the boss multiplier, it is unsurvivable by design rather than "hard" — consistent with both sources calling it lethal (https://farmofexile.com/poe1/article/uber-eater-of-worlds-farm)
- The nuke also carries `monster penalty against minions damage +% final vs player minions [-95]`, i.e. minions take 95% less (https://poedb.tw/us/The_Eater_of_Worlds)
- 3.17.1 buffed its area of effect (https://www.poewiki.net/index.php?title=The_Eater_of_Worlds&action=raw)
- 3.18.0 increased the damage of the Eater's skills and melee attacks generally (https://www.poewiki.net/index.php?title=The_Eater_of_Worlds&action=raw)

### 4.8 Drowning Orbs / Horror Orbs

- wiki: "The moving **Drowning Orbs** in the arena inflict a debuff called **'Drowning'** on contact, which causes an **action speed slow** and **automatically kills the player after 3 seconds** if they do not move away in time" (https://www.poewiki.net/index.php?title=The_Eater_of_Worlds&action=raw)
- The wiki also carries the debuff's own status box text: "You are drowning and will die soon" (https://www.poewiki.net/index.php?title=The_Eater_of_Worlds&action=raw)
- Movement rule, stated identically by both sources: while **facing away** from the orbs they slowly float **towards** you; while **facing towards** them they **back up a fixed distance** (https://www.poewiki.net/index.php?title=The_Eater_of_Worlds&action=raw)
- Community adds that they spawn at **random locations at the edge of the arena** and that the debuff also reduces vision (https://maxroll.gg/poe/bosses/the-eater-of-worlds-boss-guide)
- **Uber delta**: "Horror Orbs are more common and move much faster" (https://maxroll.gg/poe/bosses/the-eater-of-worlds-boss-guide)
- The boss object also owns `EASConsumeBossSummonStalkerOrbs` (**cast 1 sec, cooldown 20 sec**), which is the only orb-summoning skill on its list and is presumably what spawns these; poedb gives no further description (https://poedb.tw/us/The_Eater_of_Worlds)

### 4.9 Dash and Dash-Slam

- `DTTConsumeBossDash`: Spell/Movement, **cast time 1.2 sec, cooldown 8 sec**, `leap slam minimum distance [60]`, `spell maximum action distance +% [-40]` (https://poedb.tw/us/The_Eater_of_Worlds)
- `DTTConsumeBossDashSlam`: Spell/Movement, **cast time 4 sec**, same leap-slam minimum distance and distance penalty — this is the glide that precedes Sphere Slam (https://poedb.tw/us/The_Eater_of_Worlds)
- The damage half is `GSConsumeBossDashSlam`: cast 1 sec, Deals **7932–23796 Lightning**, `Hits always Shock`, `Shocks … at least 30%`, `apply_gauntlet_ruin_on_hit`, `is_area_damage`; its **level-85 row** raises this to `1.25 / 3.75 / 100 / 30` (i.e. 2.5× base and a 100% minimum shock) (https://poedb.tw/us/The_Eater_of_Worlds)
- Note both dash skills carry a **minimum leap distance of 60 units** and a **−40% maximum action distance**, which is why the boss commits to the glide rather than pivoting — relevant if we ever implement the movement (https://poedb.tw/us/The_Eater_of_Worlds)

### 4.10 "Bonk" (ground slam) and Omega Tentacles

- `EASConsumeBossBonked`: Spell, **cast time 2 sec**, `action attack or cast time uses animation length [1]`, no damage stats of its own — a pure animation/timing wrapper, most plausibly the community's "bonk" (https://poedb.tw/us/The_Eater_of_Worlds)
- `EASConsumeBossOmegaTentacles`: Spell, **cast time 4.333 sec, cooldown 10 sec** — the longest cast on the boss, and the only tentacle skill with a cooldown besides the slams (https://poedb.tw/us/The_Eater_of_Worlds)
- `SSMAtlasInvadersConsumeBossMegaTentacles` is the big-tentacle summon (`alternate minion [608]`, `summon specific monsters radius +% [-99]`), distinct from the small-tentacle summon at `[590] / [-90]` (https://poedb.tw/us/The_Eater_of_Worlds)
- `SOConsumeBossBigTentacle` and `SOConsumeBossBigTentacle2` are the big-tentacle spawn/despawn triggers (cast 1 sec each) (https://poedb.tw/us/The_Eater_of_Worlds)
- **Caveat**: neither the wiki nor Maxroll names "Omega Tentacles" or "Bonk" as player-facing abilities; those names exist only as internal skill identifiers, so any mapping to a community nickname is inference (https://www.poewiki.net/index.php?title=The_Eater_of_Worlds&action=raw)

### 4.11 Melee

- `MeleeAtAnimationSpeedUnique` — "Default Attack … Strike your foes down with a powerful blow", **Base Damage 6466**, crit 5%, **attack time 1.5 sec**, `action attack or cast time uses animation length [1]` (https://poedb.tw/us/The_Eater_of_Worlds)
- Its reach is wide: `Attack Distance 6 ~ 50` with accuracy 100% and attack time 1.5 s on the spectre entry (https://poedb.tw/us/The_Eater_of_Worlds)
- The boss's `damage` multiplier on that table is **300%**, so melee base damage is scaled substantially (https://poedb.tw/us/The_Eater_of_Worlds)
- 3.18.0 explicitly "Increased the damage of The Eater of Worlds' Skills and **melee Attacks**" (https://www.poewiki.net/index.php?title=The_Eater_of_Worlds&action=raw)

### 4.12 Aggro/behaviour-relevant flags on all skills

- Almost every damaging skill carries **`apply_gauntlet_ruin_on_hit [1]`** — the Gauntlet/"ruin" mechanic hook (https://poedb.tw/us/The_Eater_of_Worlds)
- Only the ultimate nuke and the Doom Laser carry special "cannot be X" clauses; the slams do **not** carry `cannot_be_blocked_or_dodged_or_suppressed`, so block/dodge presumably works on them (https://poedb.tw/us/The_Eater_of_Worlds)
- `is area damage [1]` appears on every damaging skill — all of it is AoE (https://poedb.tw/us/The_Eater_of_Worlds)

---

## 5. Numbers

All figures are the **level 84** row and exclude map affixes, altar buffs and Atlas bonuses (https://poedb.tw/us/The_Eater_of_Worlds).

- **Life**: 41,121,557 at level 84 (https://poedb.tw/us/The_Eater_of_Worlds)
- **Energy Shield**: 227,710, from the `Energy Shield From Life = 100%` stat (https://poedb.tw/us/The_Eater_of_Worlds)
- Life percent is **1400%** and ailment threshold **294%** on the monster-stat line (https://www.poewiki.net/index.php?title=The_Eater_of_Worlds&action=raw)
- **Total effective pool at level 84 is therefore ≈41.35 M in a single bar** — no phase-reset heals are documented (https://www.poewiki.net/index.php?title=The_Eater_of_Worlds&action=raw)
- **Damage multiplier: 300%** — higher than The Searing Exarch's 260% and double The Maven's 150% (https://www.poewiki.net/index.php?title=The_Eater_of_Worlds&action=raw)
- **Resistances**: 50% Fire, 50% Cold, 50% Lightning, 30% Chaos (https://poedb.tw/us/The_Eater_of_Worlds)
- **Armour 99,834**, **Evasion Rating 8,120** (https://poedb.tw/us/The_Eater_of_Worlds)
- **Ailment Threshold 4,058,698**, with derived breakpoints Chill 12,834 / Shock 12,834 / Brittle 72,606 / Scorch 12,834 / Sap 35,457 (https://poedb.tw/us/The_Eater_of_Worlds)
- **Base damage 3,257**, **Spell Damage 4,861**, **Accuracy 1,076** (https://poedb.tw/us/The_Eater_of_Worlds)
- **Crit**: +5% critical strike chance, +130% critical strike multiplier (https://poedb.tw/us/The_Eater_of_Worlds)
- **Attack time 1.005 s** effective at level 84 (base 1.5 s), damage spread **±0%**, attack range **6–50**, XP **145,750**, XP multiplier 200% (https://poedb.tw/us/The_Eater_of_Worlds)
- **Minion stats**: life 7,771,759 / ES 43,036 / damage 2,763 — these are the tentacles' inherited values (https://poedb.tw/us/The_Eater_of_Worlds)
- **Phys Convert Ele: 300%** on the monster row (https://poedb.tw/us/The_Eater_of_Worlds)
- **Cannot Be Fully Slowed** and **Immune To Knockback** are the headline modifiers (https://www.poewiki.net/index.php?title=The_Eater_of_Worlds&action=raw)
- Stun immunity is the standard boss pattern: "cannot be stunned while stunned" plus "cannot be stunned for 4 seconds after stun finished" (`cannot_be_stunned_for_ms_after_stun_finished [4000]`) (https://poedb.tw/us/The_Eater_of_Worlds)
- Action speed floor: "Action Speed cannot be modified to below 50% of base value" (https://poedb.tw/us/The_Eater_of_Worlds)
- Loot modifiers baked in: `monster dropped item rarity +% [10000]` and `[30000]`, `unique monster guarantee one rare [1]`, `monster slain experience +% [100]` twice (https://poedb.tw/us/The_Eater_of_Worlds)
- Since 3.20.0 pinnacle bosses no longer have 33%/66% less effect of curses (https://www.poewiki.net/index.php?title=The_Eater_of_Worlds&action=raw)

### Uber deltas

- **Uber area is level 85** and adds the area mod **"Monsters take 70% less damage"** (https://www.poewiki.net/index.php?title=The_Eater_of_Worlds&action=raw)
- The 70% less-damage area mod is restated as the single biggest delta by a farming guide: "bring real damage or you will not finish it" (https://farmofexile.com/poe1/article/uber-eater-of-worlds-farm)
- **Skill level-85 rows** in the datamine are the concrete "Uber numbers" (https://poedb.tw/us/The_Eater_of_Worlds)
  - `GSConsumeBossDashSlam` level 2 at `levelRequirement = 85`: `1.25 / 3.75 / 100 / 30` vs level 1 `0.5 / 1.5 / 30` — a **2.5×** base-damage uplift and a 100% minimum shock (https://poedb.tw/us/The_Eater_of_Worlds)
  - `GAConsumeBossTentacleSlam` level 2: `baseMultiplier = 1.6625` vs `1.3563` (https://poedb.tw/us/The_Eater_of_Worlds)
  - `GAConsumeBossTentacleSlamRetract` level 2: `0.875` vs `0.4484` (https://poedb.tw/us/The_Eater_of_Worlds)
  - `GAConsumeBossTentacleSlamEmerge` level 2: `0.875` vs `0.875` (unchanged) (https://poedb.tw/us/The_Eater_of_Worlds)
- **Uber ability deltas** (wiki, verbatim list): 70% less damage taken; default tentacles form a ring with overlapping damage; Tentacle Slams wider with new patterns and now also fire during the Doom Phase; Doom Phase always spawns maximum spheres; Lightning Beam tracks and repeats twice more; Sphere Slams much bigger AoE (https://www.poewiki.net/index.php?title=The_Eater_of_Worlds&action=raw)
- Maxroll adds two more that the wiki omits: **Horror Orbs are more common and move much faster** (https://maxroll.gg/poe/bosses/the-eater-of-worlds-boss-guide)
- Uber-only drops include **Nimis**, **Ashes of the Stars**, **Ravenous Passion**, **Visceral Reliquary Key**, **Curio of Consumption**, a hidden-notable **Forbidden Flesh**, and **Awakened**-grade support gems on the Maven side (https://www.poewiki.net/index.php?title=The_Eater_of_Worlds&action=raw)
- Wiki drop-rate sample for the Uber variant is n=695 and explicitly "actual drop rates may vary" (https://www.poewiki.net/index.php?title=The_Eater_of_Worlds&action=raw)
- The hidden-notable Forbidden Flesh list per class is: Marauder *Indomitable Resolve*, Templar *Searing Purity*, Witch *Nine Lives*, Shadow *Harness the Void*, Ranger *Fury of Nature*, Duelist *Fatal Flourish*, Scion *Unleashed Potential* (https://maxroll.gg/poe/bosses/the-eater-of-worlds-boss-guide)

---

## 6. Arena

- Area name is **Absence of Symmetry and Harmony**; area id in the wiki query is `MapWorldsPrimordialBoss4` (https://www.poewiki.net/index.php?title=Absence_of_Symmetry_and_Harmony&action=raw)
- Chinese name is **无和亦无谐** (https://poedb.tw/cn/The_Eater_of_Worlds)
- It is one of a matched set of "Absence of …" arenas: `Absence of Mercy and Empathy` (Maven), `Absence of Patience and Wisdom` (Searing Exarch), `Absence of Symmetry and Harmony` (Eater), plus `Absence of Value and Meaning` (https://www.poewiki.net/index.php?title=Absence_of_Symmetry_and_Harmony&action=raw)
- **Layout clue**: the player spawns at one end and must "walk to the other side of the platform in order to engage" — i.e. a single platform entered from an edge, not a centre spawn (https://maxroll.gg/poe/bosses/the-eater-of-worlds-boss-guide)
- The centre of the arena is a distinct trigger location: the boss teleports there for the Doom Phase (https://www.poewiki.net/index.php?title=The_Eater_of_Worlds&action=raw)
- The arena perimeter is where the grey/drowning orbs spawn (https://maxroll.gg/poe/bosses/the-eater-of-worlds-boss-guide)
- The Maven is present as an **active ally-NPC** in this arena (she spawns the Doom Phase spheres), which is the arena's non-boss actor (https://www.poewiki.net/index.php?title=The_Eater_of_Worlds&action=raw)
- A minimap icon `TangleAltar` is registered for the Eater's content, separate from the boss arena itself (https://www.poewiki.net/index.php?title=The_Eater_of_Worlds&action=raw)
- Arena-level mods: the **regular** instance has none beyond the boss; the quest instance explicitly "does not have any other area mod"; the **Uber** instance carries "Monsters take 70% less damage" (https://www.poewiki.net/index.php?title=Screaming_Invitation_(quest_item)&action=raw)
- Since 3.26.0 the arena grants no experience in either direction (https://www.poewiki.net/index.php?title=Absence_of_Symmetry_and_Harmony&action=raw)
- **Correction worth flagging**: "black star / void ground" is *not* this fight. The **Black Star** is a different Eldritch Horror fought in **Polaric Void** with the **Polaric Invitation**; the Eater's arena hazards are the grey Drowning Orbs and the Maven's purple spheres, not a black-star field (https://www.poewiki.net/index.php?title=Eldritch_Horrors&action=raw)
- The "stellar" language likewise belongs to the Exarch/Cleansing-Fire side: Astral Plate is cited only as an example of an item whose natural implicit the Eater implicit replaces (https://www.poewiki.net/index.php?title=The_Eater_of_Worlds&action=raw)
- Arena art assets referenced by the wiki are `EaterArena.png` and `EaterArt.png` (https://www.poewiki.net/index.php?title=Absence_of_Symmetry_and_Harmony&action=raw)

---

## 7. AI / behaviour notes recorded publicly

- **Voice-line telegraphs precede every special.** The wiki lists the exact callouts as the ability headers: "Hunger!" (Sphere Slam), "Writhing mass!" (Tentacles Slam), "Perish!" (Lightning Beam), "Inescapable doom!" (Doom Phase) (https://www.poewiki.net/index.php?title=The_Eater_of_Worlds&action=raw)
- The failure line is "All will be devoured!" (https://maxroll.gg/poe/bosses/the-eater-of-worlds-boss-guide)
- Maxroll's summary advice is literally to play by ear: "Play with sound on, since the Eater of Worlds always yells before using any of his special abilities" (https://maxroll.gg/poe/bosses/the-eater-of-worlds-boss-guide)
- **Why the player can understand the callouts at all** is documented lore-side: the pinnacle bosses talk to the Maven, not the exile, and "our connection to the Maven allows us to understand the eldritch language they're using … they conveniently call out what attacks they're about to use" (https://www.poewiki.net/index.php?title=The_Maven&action=raw)
- **Targeting**: the Lightning Beam "turns to follow your character's movement before releasing the shot" — it tracks *you*, not a snapshot (https://maxroll.gg/poe/bosses/the-eater-of-worlds-boss-guide)
- **Ground-targeting**: basic tentacles and Tentacles Slams place at the player's location at cast time, so the dodge is to move after the placement, not before (https://maxroll.gg/poe/bosses/the-eater-of-worlds-boss-guide)
- **The Doom Laser tracks continuously** with a steadily growing AoE, i.e. it is a follow-cast rather than a fixed ground laser (https://www.poewiki.net/index.php?title=The_Eater_of_Worlds&action=raw)
- **Rotation is health-gated, not timer-gated**: default-attack-only above ~90%, full kit below ~90%, Doom Phase added below 75% (https://maxroll.gg/poe/bosses/the-eater-of-worlds-boss-guide)
- **Repetition rules**: Sphere Slam "often repeats the spell one more time"; the Uber Lightning Beam "repeats two additional times" (https://www.poewiki.net/index.php?title=The_Eater_of_Worlds&action=raw)
- **Cooldown-gated skills in the datamine** (useful for reconstructing the rotation): Dash 8 s, DashSlam no cooldown listed, Slam 10 s, DisintegrateBeam 7 s, UberBeam 7 s, OmegaTentacles 10 s, SummonStalkerOrbs 20 s (https://poedb.tw/us/The_Eater_of_Worlds)
- **Stance/mode switching is scripted in the actor**: `Actor { basic_action = "ChangeToStance1" basic_action = "ChangeToStance3" }` — two named stances the boss swaps between, and the state machine declares shared states `define_shared_state = "emerge; beam;"` (https://poedb.tw/us/The_Eater_of_Worlds)
- The object **extends `Metadata/Monsters/AtlasInvaders/AtlasInvaderBossBase`**, i.e. it inherits from the shared Eldritch-invader boss base rather than from a generic boss (https://poedb.tw/us/The_Eater_of_Worlds)
- The only exposed script function is `EndGroundLaser = "DispatchActionEvent( end_ground_laser )"` — the Doom Laser's termination is an explicit dispatched event, so the laser has a named end rather than a plain duration (https://poedb.tw/us/The_Eater_of_Worlds)
- `DoLiterallyNothing` appears in the boss's `skillList` between `DTTConsumeBossDashSlam` and `ConsumeBossDoomLaser` — a deliberate no-op placeholder in the rotation (https://poedb.tw/us/The_Eater_of_Worlds)
- **Orb steering is player-facing, not boss-facing**: orbs advance while you face away and retreat while you face them, which is a proximity/state rule on the orb entity (https://www.poewiki.net/index.php?title=The_Eater_of_Worlds&action=raw)
- Practical consequence stated by the community: "Always keep moving! The majority of his abilities can be outrun" (https://maxroll.gg/poe/bosses/the-eater-of-worlds-boss-guide)
- No public source records **target selection logic** beyond "the player" (no documented minion/totem priority), and none records **rotation direction** for any sweep (https://www.poewiki.net/index.php?title=The_Eater_of_Worlds&action=raw)

---

## Confidence

### Verified directly on poewiki (raw wikitext, HTTP 200)

- Metadata id, arena name, area-level tiers 83/84/85, Pinnacle-Atlas-Boss typing, Eldritch race (https://www.poewiki.net/index.php?title=The_Eater_of_Worlds&action=raw)
- The seven named skills in the infobox (Dash, Dash Slam, Disintegrating Beam, Tentacle Waves, Tentacle Slam, Doom Laser, Ultimate Nuke) (https://www.poewiki.net/index.php?title=The_Eater_of_Worlds&action=raw)
- Ability descriptions, voice lines, cast timings for Sphere Slam (~2 s) and Lightning Beam (~1 s), the 20 s Doom Phase window, the sphere-activation rule, Drowning's 3-second death (https://www.poewiki.net/index.php?title=The_Eater_of_Worlds&action=raw)
- The full Uber delta list and the ES-recharge / life-as-extra-ES warning (https://www.poewiki.net/index.php?title=The_Eater_of_Worlds&action=raw)
- Screaming Invitation item data, drop rule (28/28 T14+), quest-item variant and its metadata (https://www.poewiki.net/index.php?title=Screaming_Invitation&action=raw) (https://www.poewiki.net/index.php?title=Screaming_Invitation_(quest_item)&action=raw)
- Devouring Fragment data, 4-fragment access, level-85 arena, Nightmare of Catarina drop source, 3.28.0 change (https://www.poewiki.net/index.php?title=Devouring_Fragment&action=raw)
- Full questline step list and rewards (https://www.poewiki.net/index.php?title=The_Eater_of_Worlds_(quest)&action=raw)
- Eldritch Horrors roster and Tangle/Cleansing-Fire split (https://www.poewiki.net/index.php?title=Eldritch_Horrors&action=raw)
- Version history: 3.17.0 introduced, 3.17.1 nuke AoE buff, 3.18.0 damage + Inescapable Doom, 3.20.0 curse change, 3.22.1d tentacle damage attribution, 3.24.0 uber fragments, 3.26.0 no XP, 3.28.0 Voidstone (https://www.poewiki.net/index.php?title=The_Eater_of_Worlds&action=raw)

### Datamined only (poedb.tw) — not stated by the wiki

- Every concrete number in §5: 41,121,557 life, 227,710 ES, 99,834 armour, 8,120 evasion, 4,058,698 ailment threshold, 300% damage, 3,257/4,861 damage, +130% crit multi (https://poedb.tw/us/The_Eater_of_Worlds)
- All per-skill damage ranges, cast times and cooldowns, including the 72482–108723 cold/lightning nuke and its `cannot_be_blocked_or_dodged_or_suppressed` flag (https://poedb.tw/us/The_Eater_of_Worlds)
- The internal skill names — `GSConsumeBossDisintegrateBeam`, `GTConsumeBossTentacleDonut`, `EASConsumeBossOmegaTentacles`, `EASConsumeBossSummonStalkerOrbs`, `EASConsumeBossBonked`, `GTConsumeBossTentacleRuckusUber` and the level-85 rows (https://poedb.tw/us/The_Eater_of_Worlds)
- The actor/state-machine block (`ChangeToStance1`/`ChangeToStance3`, `emerge; beam;`, `EndGroundLaser`, `DoLiterallyNothing`) (https://poedb.tw/us/The_Eater_of_Worlds)

### Community only (no wiki/datamine backing)

- Health thresholds **~90%** and **<75%** for the rotation gates; the "three tentacles" count; "~1 second" per sphere; the "walk to the other side" entry; Horror Orbs spawning at the arena edge (https://maxroll.gg/poe/bosses/the-eater-of-worlds-boss-guide)
- "All will be devoured!" as the failure line, and the Hardcore log-out advice (https://maxroll.gg/poe/bosses/the-eater-of-worlds-boss-guide)
- Uber Horror Orbs being both more common and faster (https://maxroll.gg/poe/bosses/the-eater-of-worlds-boss-guide)
- 蓝王/灭界者 and 红王/焚界者 nickname pairing (https://www.caimogu.cc/post/2330859.html)
- The "blue influence" colour reading (https://maxroll.gg/poe/currency/influence-farming-guide)
- Fight length ~3 minutes, <1 minute for a strong build (https://farmofexile.com/poe1/article/uber-eater-of-worlds-farm)

### Could not find / unresolved

- **No health-threshold phase transitions with re-healing.** Neither source describes the fight as multi-bar. Only ES recharge is documented. If the parent needs per-phase life totals, the answer from public docs is: there are none — it is one 41.35 M pool (https://www.poewiki.net/index.php?title=The_Eater_of_Worlds&action=raw)
- **No "Tangle's grip" stage, no enrage timer, no berserk.** No public source mentions either (https://www.poewiki.net/index.php?title=The_Eater_of_Worlds&action=raw)
- **"Omega Tentacles", "Stalker Orbs", "Bonk", "tentacle ruckus" have no player-facing description.** They exist only as skill identifiers; I could not confirm which visible ability each maps to (https://poedb.tw/us/The_Eater_of_Worlds)
- **No block/dodge statement for the beam or the slams.** Absence of the `cannot_be_blocked_or_dodged_or_suppressed` flag is suggestive but is not a positive statement; no source says "this is blockable" (https://poedb.tw/us/The_Eater_of_Worlds)
- **No rotation direction / sweep direction** documented for any ability, and no target-selection priority (player vs minions vs totems) (https://www.poewiki.net/index.php?title=The_Eater_of_Worlds&action=raw)
- **No Uber stat block.** poedb gives only the level-84 monster row; the level-85 life/armour/ailment values are not published, only the skill level-85 rows and the 70% less-damage area mod (https://poedb.tw/us/The_Eater_of_Worlds)
- **Wiki internal inconsistency on the repeat cycle**: 28 maps on the item page vs "24 Tier 14+ maps" on the quest page (https://www.poewiki.net/index.php?title=The_Eater_of_Worlds_(quest)&action=raw)
- **Maxroll is stale on two points**: it says 5 Devouring Fragments (now 4) and still credits the Grasping Voidstone as the Eater's sole first-kill Voidstone (post-3.28.0 it is the shared Eldritch Voidstone) (https://maxroll.gg/poe/bosses/the-eater-of-worlds-boss-guide)
- **Anubis-gated page**: `The_Searing_Exarch` wikitext returned the Anubis interstitial on two attempts, so §1's Exarch claims come from poedb.tw's Chinese mirror plus the Eldritch Horrors and Maven pages, not from Exarch's own poewiki page (https://www.poewiki.net/index.php?title=The_Searing_Exarch&action=raw)
- **`Inescapable_Doom` has no poewiki page** (HTTP 404); the debuff is documented only inline on the Eater page (https://www.poewiki.net/index.php?title=Inescapable_Doom&action=raw)
