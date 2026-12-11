# A — The Maven (灭界者?): wiki/documentation side

Scope: Path of Exile 1, Atlas endgame pinnacle boss **The Maven**, introduced 3.13.0 (Ritual / *Echoes of the Atlas*), boss fight gated behind *Siege of the Atlas* (3.17.0) fragments. This file covers only what public documentation states, with one source URL per claim. Reverse-engineered client data is the other agent's half — nothing here is derived from the client.

Source tiers used below: **[W]** = poewiki.net (primary), **[W-raw]** = poewiki.net `action=raw` wikitext (same page, used because the rendered HTML is Anubis-gated), **[P]** = poedb.tw (datamined/community mirror), **[M]** = maxroll.gg (community guide), **[C]** = Chinese community page.

---

## 1. Identity & naming

### 1.1 What the Maven is

- The Maven is an **NPC and a pinnacle boss** encountered within maps; she is the antagonist of the *Echoes of the Atlas* expansion and the entity whose questline unlocks the Maven's Beacon. ([https://www.poewiki.net/wiki/The_Maven](https://www.poewiki.net/wiki/The_Maven))
- Race/category on the wiki is **Eldritch**; wiki type string is "Pinnacle Atlas Boss". ([https://www.poewiki.net/index.php?title=The_Maven&action=raw](https://www.poewiki.net/index.php?title=The_Maven&action=raw))
- Monster metadata id is **`Metadata/Monsters/MavenBoss/TheMaven`**. ([https://www.poewiki.net/index.php?title=The_Maven&action=raw](https://www.poewiki.net/index.php?title=The_Maven&action=raw))
- She is fought alongside a second, separate monster, the **Nucleus of the Maven**; the arena lists exactly two boss monster ids: `Metadata/Monsters/MavenBoss/TheMaven` and **`Metadata/Monsters/MavenBoss/MavenBrainBoss`**. ([https://www.poewiki.net/index.php?title=Area:MavenBoss&action=raw](https://www.poewiki.net/index.php?title=Area:MavenBoss&action=raw))
- Lore framing: she is a *young* eldritch entity ("a toddler, a nymph, a hatchling that has wandered too far from the nest"), serving only her own amusement, not the Decay. ([https://www.poewiki.net/index.php?title=The_Maven&action=raw](https://www.poewiki.net/index.php?title=The_Maven&action=raw))

### 1.2 Chinese naming — the premise in the task brief is WRONG

**Verified correction: The Maven is 贤主 in the Chinese (CN) client, and 释界 / 釋界 in the Traditional-Chinese (TW) client. 灭界者 is *The Eater of Worlds*.**

- poedb's Chinese monster page for **The Maven** is headed **贤主** (`贤主 传奇 /13`, i.e. "贤主 uniques"), and the same page's invitation item is **贤主之邀：恐惧** = *Maven's Invitation: The Feared*. ([https://poedb.tw/cn/The_Maven](https://poedb.tw/cn/The_Maven))
- poedb's Chinese monster page for **The Eater of Worlds** is headed **灭界者** (`灭界者 传奇 /9`, `灭界者 异界天赋树 /6`). ([https://poedb.tw/cn/The_Eater_of_Worlds](https://poedb.tw/cn/The_Eater_of_Worlds))
- poedb's Chinese monster page for **The Searing Exarch** labels its atlas-tree section **焚界者** (`焚界者 异界天赋树 /3`). ([https://poedb.tw/cn/The_Searing_Exarch](https://poedb.tw/cn/The_Searing_Exarch))
- TW client: **釋界信標** = *The Maven's Beacon*, described as "允許你從你的地圖裝置呼喚釋界到地圖中" ("lets you call 釋界 to the map from your Map Device"). ([https://poe2db.tw/tw/The_Mavens_Beacon](https://poe2db.tw/tw/The_Mavens_Beacon))
- CN lore text for *Siege of the Atlas* uses 释界 for the Maven in quest-step names — "寻求释界的协助" (seek 释界's aid), "释界的玩具" (释界's toys), "释界的胜利" (释界's victory) — and describes 灭界者 as "从纠缠之主的心中伸手，想要操控异界" ("reaches out from the heart of the Lord of Entanglement, wanting to control the Atlas"), while 焚界者 "从古老恒星的日冕中伸手" ("reaches from the corona of an ancient star"). ([https://poedb.tw/cn/Siege_of_the_Atlas](https://poedb.tw/cn/Siege_of_the_Atlas))
- Community usage treats them as three separate bosses in one breath: a build video is titled "硬吃85贤主红王蓝王大爆炸" (tanking the level-85 贤主 / 红王 / 蓝王 explosions) — three distinct fights, so 贤主 ≠ 红王 and 贤主 ≠ 蓝王. ([https://www.bilibili.com/video/BV1mr421V76n](https://www.bilibili.com/video/BV1mr421V76n))
- A Chinese league guide pairs the nicknames with formal names explicitly: "红王/焚界者" (red king / 焚界者 = Searing Exarch) and separately "贤主/释界" (贤主 / 释界). ([https://www.caimogu.cc/post/2330859.html](https://www.caimogu.cc/post/2330859.html))

### 1.3 Nickname mapping — which boss each nickname belongs to

| Nickname | Boss | Why that colour |
|---|---|---|
| **红王** (red king) | **The Searing Exarch** (焚界者) | An item with a Searing Exarch implicit "has a **red** symbol on its header"; the boss is Fire-converting. ([https://www.poewiki.net/index.php?title=The_Searing_Exarch&action=raw](https://www.poewiki.net/index.php?title=The_Searing_Exarch&action=raw)) |
| **蓝王** (blue king) | **The Eater of Worlds** (灭界者) | An item with an Eater of Worlds implicit "has a **teal (blue)** symbol on its header". ([https://www.poewiki.net/index.php?title=The_Eater_of_Worlds&action=raw](https://www.poewiki.net/index.php?title=The_Eater_of_Worlds&action=raw)) |
| *(none standard)* | **The Maven** (贤主 / 释界) | She has no 王 nickname; she is the referee/observer, not one of the two invading Horrors. ([https://www.poewiki.net/wiki/The_Maven](https://www.poewiki.net/wiki/The_Maven)) |

- **"蓝王" is never used for The Maven.** 蓝王 = The Eater of Worlds. The Maven is 贤主 (CN) / 释界 (TW) and is a *third* entity, not one of 红王/蓝王; she is the one who empowers the player against both Horrors. ([https://poedb.tw/cn/Siege_of_the_Atlas](https://poedb.tw/cn/Siege_of_the_Atlas))
- Both Horrors serve a larger eldritch entity: the Exarch serves **the Cleansing Fire** and the Eater serves **the Tangle**; the Maven serves neither and holds the Atlas for her own amusement. ([https://www.poewiki.net/index.php?title=The_Searing_Exarch&action=raw](https://www.poewiki.net/index.php?title=The_Searing_Exarch&action=raw)) ([https://www.poewiki.net/index.php?title=The_Eater_of_Worlds&action=raw](https://www.poewiki.net/index.php?title=The_Eater_of_Worlds&action=raw))

### 1.4 The Maven's model is `TheCollector`

- The Maven's monster object type extends the asset path **`Metadata/Monsters/TheCollector/TheCollectorBase`** — i.e. her model/actor family is named *TheCollector*, not "TheMaven", even though the boss monster id is `.../MavenBoss/TheMaven`. ([https://poedb.tw/us/The_Maven](https://poedb.tw/us/The_Maven))
- Weak corroboration that "Collector" is her internal theme: one of her signature unique body armours is the datamined **`CollectorsGarb`** (Collector's Garb). ([https://poedb.tw/cn/The_Maven](https://poedb.tw/cn/The_Maven))
- ⚠️ This is the one claim in the brief that is **not** verifiable on poewiki.net — the wiki never mentions `TheCollector`. It is a datamine-level fact and should be re-confirmed against the client asset list before being treated as authoritative; see Confidence.

---

## 2. Access

### 2.1 The two-stage gate: witness, then invitation, then writ

- Progression is gated on the Maven's questline, which unlocks **the Maven's Beacon**. ([https://www.poewiki.net/wiki/The_Maven](https://www.poewiki.net/wiki/The_Maven))
- The Beacon is a quest item obtained **after defeating your first tier 6+ map boss**; right-clicking it then left-clicking the Map Device attaches it, and it unlocks the option to have the Maven witness map bosses. ([https://www.poewiki.net/index.php?title=The_Maven%27s_Beacon&action=raw](https://www.poewiki.net/index.php?title=The_Maven%27s_Beacon&action=raw))
- Defeating enough unique bosses while she witnesses earns a **Maven's Invitation** to fight them all at once. ([https://www.poewiki.net/wiki/The_Maven](https://www.poewiki.net/wiki/The_Maven))
- Invitations are now (3.24.0+) accessed by **speaking to Kirac** rather than by placing a dropped item; when all required bosses are witnessed, Kirac opens the Map Device window with the invitation already placed and ready to be modified. ([https://www.poewiki.net/index.php?title=Maven%27s_Invitation&action=raw](https://www.poewiki.net/index.php?title=Maven%27s_Invitation&action=raw))
- The invitation fights happen in **The Maven's Crucible** (`Area id MavenHub`, act 11, area level **68**), a separate arena from the Maven boss fight. ([https://www.poewiki.net/wiki/The_Maven%27s_Crucible](https://www.poewiki.net/wiki/The_Maven%27s_Crucible))
- The Crucible itself is entered by talking to Kirac once an invitation is ready; the 3/4/5/6-boss invitations are guaranteed drops and quest items. ([https://www.poewiki.net/wiki/The_Maven%27s_Crucible](https://www.poewiki.net/wiki/The_Maven%27s_Crucible))

### 2.2 Maven's Invitation: The Atlas — five tiers, area level by boss count

The Atlas invitation has 5 tiers; the first 4 are untradable quest items, the 5th is repeatable. Area level scales with the number of bosses:

| Invitation No. | Type | Area Level | Bosses | Atlas passives |
|---|---|---|---|---|
| 1 | Quest Item | **73** | 3 | 1 |
| 2 | Quest Item | **75** | 4 | 1 |
| 3 | Quest Item | **78** | 5 | 1 |
| 4 | Quest Item | **80** | 6 | 1 |
| 5 | misc map item | **83** | **10** | 1 (first completion only) |

([https://www.poewiki.net/wiki/The_Maven%27s_Crucible](https://www.poewiki.net/wiki/The_Maven%27s_Crucible))

- ⚠️ **"Level 83" in the brief refers to the tier-5 Atlas invitation, not to the Maven boss fight.** The Maven boss area is level **84** (85 uber). See §5.
- The narrative ladder is 3 → 4 → 5 → 6 → 10 bosses simultaneously, and "only then can you take on the Maven herself". ([https://www.poewiki.net/index.php?title=The_Maven&action=raw](https://www.poewiki.net/index.php?title=The_Maven&action=raw))
- The 10-boss Crucible is repeatable, "similar to spawning Eldritch Horrors". ([https://www.poewiki.net/wiki/The_Maven%27s_Crucible](https://www.poewiki.net/wiki/The_Maven%27s_Crucible))

### 2.3 The four "witnessed" endgame invitations

The brief names The Formed / The Twisted / The Elderslayers / The Feared. The wiki's current list is **six** endgame invitations — the four named in the brief **plus** The Forgotten and The Remembered:

- **The Formed** — Shaper Guardians; drops Shaper-influenced items, Shaper Guardian drop tables, Shaper-influenced maps. ([https://www.poewiki.net/wiki/The_Maven%27s_Crucible](https://www.poewiki.net/wiki/The_Maven%27s_Crucible))
- **The Twisted** — Elder Guardians; drops Elder-influenced items and Elder Guardian drop tables. ([https://www.poewiki.net/wiki/The_Maven%27s_Crucible](https://www.poewiki.net/wiki/The_Maven%27s_Crucible))
- **The Elderslayers** — the Conquerors; drops Conqueror-influenced items and Conqueror drop tables. ([https://www.poewiki.net/wiki/The_Maven%27s_Crucible](https://www.poewiki.net/wiki/The_Maven%27s_Crucible))
- **The Feared** — drops from Shaper, Elder, Venarius, Sirus or Incarnation of Dread; its witness list is Cortex, Eye of the Storm, Moment of Reverence, The Shaper's Realm, Absence of Value and Meaning. ([https://www.poewiki.net/wiki/The_Maven%27s_Crucible](https://www.poewiki.net/wiki/The_Maven%27s_Crucible))
- **The Forgotten** (Synthesis bosses; synthesised/fractured items) and **The Remembered** (memory guardians) round out the six. ([https://www.poewiki.net/wiki/The_Maven%27s_Crucible](https://www.poewiki.net/wiki/The_Maven%27s_Crucible))
- The Feared's roster changed: as of 3.27.0 it requires **Sirus** and **Incarnation of Dread** to be witnessed *instead of* Chayula and Atziri; The Hidden was replaced by The Remembered (Courtyard of Wasting, Chambers of Impurity, Theatre of Lies). ([https://www.poewiki.net/index.php?title=Maven%27s_Invitation&action=raw](https://www.poewiki.net/index.php?title=Maven%27s_Invitation&action=raw))
- Endgame invitations spawn **2 monsters at once, then the other 2 after 20 seconds** (or earlier if one is killed); **The Feared spawns 2 then the remaining 3 after 20 s**. A specific invitation modifier can bypass this and release all bosses at once. ([https://www.poewiki.net/wiki/The_Maven%27s_Crucible](https://www.poewiki.net/wiki/The_Maven%27s_Crucible))

### 2.4 What the Maven's Beacon / witness mechanic actually does to the boss

- Activating the Beacon calls the Maven to the map; **she appears when you fight the map boss, empowering it**, and once defeated the boss is marked as witnessed. ([https://www.poewiki.net/wiki/The_Maven](https://www.poewiki.net/wiki/The_Maven))
- She cannot be called for a boss she has already witnessed "until you encounter them in a Maven's Invitation"; the map's eligibility is shown by her symbol being highlighted before you activate the Map Device. ([https://www.poewiki.net/wiki/The_Maven](https://www.poewiki.net/wiki/The_Maven))
- Witness priority: for a map occupied by an **Elder Guardian or Conqueror**, the Guardian/Conqueror witness status takes priority over the base map's — the opened map area's witness status is ignored and does not count. ([https://www.poewiki.net/wiki/The_Maven](https://www.poewiki.net/wiki/The_Maven))
- The empowerment is drawn from a fixed list of boosts: **clone(s) of the boss** ("Shadow, rise and fight!"), **Guard** (a 3 s guard skill absorbing 75% of damage taken), **increased boss speed**, **Heal** (regenerates a % of life; cooldown grows each use; counterable by reduced regeneration rate), **Spatial Decay** (chaos DoT on hit), **Ethereal Tendrils** (action-speed slow, removed by moving or blinking), **Degen Orbs** (Orb Fire, fire DoT that follows the player), **Chilling Orbs** (explode into Frozen Ground, cold DoT), **Volatile Orbs** (chase and explode, lightning), and **Beam Orbs** (branching, rotating area damage). ([https://www.poewiki.net/wiki/The_Maven](https://www.poewiki.net/wiki/The_Maven))
- The same effects can appear map-wide in **memory influenced maps, Nightmare maps, and Valdo's Maps** rolling *"The Maven interferes with Players"* — and those do **not** add monster drops. ([https://www.poewiki.net/wiki/The_Maven](https://www.poewiki.net/wiki/The_Maven))
- Once the **Ceremonial Voidstone** is acquired, Maven-witnessed bosses gain a chance to drop **Maven's Chisels**. ([https://www.poewiki.net/wiki/The_Maven](https://www.poewiki.net/wiki/The_Maven))

### 2.5 Entry to the actual boss fight: The Maven's Writ

- Use **The Maven's Writ** in the Map Device to fight the Maven, after defeating the 10-way boss invitation. ([https://www.poewiki.net/index.php?title=The_Maven&action=raw](https://www.poewiki.net/index.php?title=The_Maven&action=raw))
- The Writ is formed from **10 × Crescent Splinter**, obtained from fights inside The Maven's Crucible. ([https://www.poewiki.net/index.php?title=The_Maven%27s_Writ&action=raw](https://www.poewiki.net/index.php?title=The_Maven%27s_Writ&action=raw))
- Writ metadata id `Metadata/Items/MapFragments/CurrencyMavenKey`; item class Map Fragment; **drop level 83**; it also drops directly from Maven's Invitations in place of a 10× splinter stack. ([https://www.poewiki.net/index.php?title=The_Maven%27s_Writ&action=raw](https://www.poewiki.net/index.php?title=The_Maven%27s_Writ&action=raw))
- The Writ opens portals to **Absence of Mercy and Empathy**, area id **MavenBoss**, act 11, **area level 84**, unique map area. ([https://www.poewiki.net/index.php?title=Area:MavenBoss&action=raw](https://www.poewiki.net/index.php?title=Area:MavenBoss&action=raw))
- First Maven kill rewards an **Atlas Book of Skill** and the **Ceremonial Voidstone**. ([https://www.poewiki.net/wiki/The_Maven](https://www.poewiki.net/wiki/The_Maven))
- ⚠️ Since 3.26.0 players can **neither gain nor lose experience** in Absence of Mercy and Empathy (the area carries `MapCannotGainOrLoseExperience`). ([https://www.poewiki.net/index.php?title=Absence_of_Mercy_and_Empathy&action=raw](https://www.poewiki.net/index.php?title=Absence_of_Mercy_and_Empathy&action=raw))

### 2.6 Maven's Orb → Orb of Dominance

- **"Maven's Orb" is a legacy name.** The item is now the **Orb of Dominance**; it was **renamed in 3.17.0 and no longer drops from The Maven boss encounter**. ([https://www.poewiki.net/index.php?title=Orb_of_Dominance&action=raw](https://www.poewiki.net/index.php?title=Orb_of_Dominance&action=raw))
- Its function: on a Magic/Rare Body Armour, Boots, Gloves or Helmet with **at least two Influenced modifiers**, it removes one Influenced modifier and upgrades another; upgrading a top-tier modifier yields an **Elevated modifier**. ([https://www.poewiki.net/index.php?title=Orb_of_Dominance&action=raw](https://www.poewiki.net/index.php?title=Orb_of_Dominance&action=raw))
- It applies only to Elder/Shaper/Conqueror influenced explicits — **Searing Exarch / Eater of Worlds implicits are not affected**; those need an **Orb of Conflict** instead. ([https://www.poewiki.net/index.php?title=Orb_of_Dominance&action=raw](https://www.poewiki.net/index.php?title=Orb_of_Dominance&action=raw))
- Its source is Sirus, Uber Elder, Shaper or Elder — **not** the Maven (the wiki marks the Elder source as unconfirmed). ([https://www.poewiki.net/index.php?title=Orb_of_Dominance&action=raw](https://www.poewiki.net/index.php?title=Orb_of_Dominance&action=raw))
- So the relation is historical only: "Maven's Orb" was the 3.13–3.16 name of a currency that was never dropped by the Maven *boss fight* in the modern sense, and is now called Orb of Dominance. ([https://www.poewiki.net/index.php?title=Orb_of_Dominance&action=raw](https://www.poewiki.net/index.php?title=Orb_of_Dominance&action=raw))

---

## 3. Phases

### 3.1 The fight is 7 phases: 4 × Maven, 3 × Nucleus, strictly alternating

- "The Maven Fight has **7 Phases**. **4 phases in which you fight against the Maven, 3 phases against the Nucleus.** The fight always alternates between those two." ([https://maxroll.gg/poe/bosses/the-maven-boss-guide](https://maxroll.gg/poe/bosses/the-maven-boss-guide))
- Maven phases are 1, 3, 5, 7; Nucleus phases are 2, 4, 6. ([https://maxroll.gg/poe/bosses/the-maven-boss-guide](https://maxroll.gg/poe/bosses/the-maven-boss-guide))
- The Maven is targetable and **teleports around the arena**; the Nucleus **rotates around the arena** and uses its own skills. ([https://www.poewiki.net/index.php?title=The_Maven&action=raw](https://www.poewiki.net/index.php?title=The_Maven&action=raw))
- **The Maven's health is fully recovered at each phase transition, and this occurs three times.** ([https://www.poewiki.net/index.php?title=The_Maven&action=raw](https://www.poewiki.net/index.php?title=The_Maven&action=raw))
- The fight ends when the Maven is killed in the final phase; she "will remain in this phase until killed". ([https://www.poewiki.net/index.php?title=The_Maven&action=raw](https://www.poewiki.net/index.php?title=The_Maven&action=raw))

### 3.2 HP thresholds — the "75/50/25" model in the brief is incorrect

Documented thresholds, quoted:

| Transition | Threshold that ends it | Source |
|---|---|---|
| Maven phase 1 → Nucleus phase 2 | **Maven to 0% health** | [maxroll](https://maxroll.gg/poe/bosses/the-maven-boss-guide) |
| Nucleus phase 2 → Maven phase 3 | **Nucleus to 66% health** | [maxroll](https://maxroll.gg/poe/bosses/the-maven-boss-guide) |
| Maven phase 3 → Nucleus phase 4 | **Maven to 0% health** | [maxroll](https://maxroll.gg/poe/bosses/the-maven-boss-guide) |
| Nucleus phase 4 → Maven phase 5 | **Nucleus to 33% health** | [maxroll](https://maxroll.gg/poe/bosses/the-maven-boss-guide) |
| Maven phase 5 → Nucleus phase 6 | **Maven to 0% health** | [maxroll](https://maxroll.gg/poe/bosses/the-maven-boss-guide) |
| Nucleus phase 6 → final Maven phase 7 | **Nucleus killed** | [maxroll](https://maxroll.gg/poe/bosses/the-maven-boss-guide) |
| Final phase 7 | until killed; no further transition | [poewiki](https://www.poewiki.net/index.php?title=The_Maven&action=raw) |

- The wiki states the same in its own words: "After using Brain Blast, the Nucleus uses Brain Beam and Summon Bosses **until you deal 33% of the Nucleus' health**. Then, repeat Maven Phase…" and "Once you defeated the Nucleus for the 3rd Time, it collapses". ([https://www.poewiki.net/index.php?title=The_Maven&action=raw](https://www.poewiki.net/index.php?title=The_Maven&action=raw))
- ⚠️ There is **no 75 %/50 %/25 % threshold anywhere** in either source. Maven phases are driven by damage-to-zero (the wiki phrase "health is fully recovered each phase"), and the Nucleus phases by 66 % and 33 %. A client-side threshold table that reports 75/50/25 would be describing something else (or an older build) and must not be reconciled by assumption.

### 3.3 Transition animations

- Maven → Nucleus: "When the Maven reaches **0% Health, she teleports out of the Arena and the Nucleus makes his way into the center** of the Platform." ([https://maxroll.gg/poe/bosses/the-maven-boss-guide](https://maxroll.gg/poe/bosses/the-maven-boss-guide))
- On arrival the Nucleus **channels a massive lethal blast (Brain Blast)** that the player must escape by running to one of the two outer platforms. ([https://maxroll.gg/poe/bosses/the-maven-boss-guide](https://maxroll.gg/poe/bosses/the-maven-boss-guide))
- The Brain Blast detonates on the line **"Space aligns."** and **removes all remaining Volatile Orbs**. ([https://www.poewiki.net/index.php?title=The_Maven&action=raw](https://www.poewiki.net/index.php?title=The_Maven&action=raw))
- Nucleus → Maven: as the Nucleus is damaged to threshold it "**floats to the orbit again**" and the Maven returns at **full health**. ([https://maxroll.gg/poe/bosses/the-maven-boss-guide](https://maxroll.gg/poe/bosses/the-maven-boss-guide))
- Every one of these transitions **wipes the Gravity Well puddles** ("Persists throughout the fight and resets each time you reach a new Maven phase (not removed during the final phase)"). ([https://www.poewiki.net/index.php?title=The_Maven&action=raw](https://www.poewiki.net/index.php?title=The_Maven&action=raw))
- Final transition: the Nucleus is killed and "**collapses in the middle of the arena, creating 5 rotating beams**" — Brain Beam 2. ([https://www.poewiki.net/index.php?title=The_Maven&action=raw](https://www.poewiki.net/index.php?title=The_Maven&action=raw))

### 3.4 Enrage

- ⚠️ **Neither poewiki nor maxroll documents an enrage timer, soft enrage, or stacking damage buff for The Maven.** The closest documented escalation is the **Uber variant**, where she "begins the fight fully empowered, utilizing all of her abilities from the beginning" — i.e. the phase gating is removed rather than a timer added. ([https://maxroll.gg/poe/bosses/the-maven-boss-guide](https://maxroll.gg/poe/bosses/the-maven-boss-guide))
- The final phase itself is described as the escalation: "The Maven is significantly **tankier** and will remain in this phase until killed", plus a 6-stage Memory Game and the 5-beam Brain Beam 2. ([https://www.poewiki.net/index.php?title=The_Maven&action=raw](https://www.poewiki.net/index.php?title=The_Maven&action=raw))
- The only numeric escalation on the wiki is Uber's area modifier **"Monsters take 70% less damage"** (raised from 50% in 3.24.0). ([https://www.poewiki.net/index.php?title=The_Maven&action=raw](https://www.poewiki.net/index.php?title=The_Maven&action=raw))

### 3.5 Uber variant deltas (area level 85)

- Open the harder instance with **four Reality Fragments**; area is **level 85**. ([https://www.poewiki.net/index.php?title=The_Maven&action=raw](https://www.poewiki.net/index.php?title=The_Maven&action=raw))
- Documented changes: area mod **Monsters take 70% less damage**; **Cascade of Pain fires 2 additional projectiles**; **Sun projectile fires 4 additional projectiles**; **Gravity Wells persist for the entire fight**; **Tri-Beam Claws also applies Maven's Punishment**; **the Memory Game progresses faster**. ([https://www.poewiki.net/index.php?title=The_Maven&action=raw](https://www.poewiki.net/index.php?title=The_Maven&action=raw))
- Maxroll adds that **both** Maven and Nucleus gain **+4 projectiles**, making Collapse Volatiles trigger far more often, and that Tri-Beam Claws **begins at a randomised location** on Uber. ([https://maxroll.gg/poe/bosses/the-maven-boss-guide](https://maxroll.gg/poe/bosses/the-maven-boss-guide))

---

## 4. Every ability, in the order the fight introduces them

Order below follows the phase in which each ability first appears (phase 1 Maven → phase 2 Nucleus → phase 3 additions → final phase). Quoted voice lines are the in-game telegraphs.

### 4.1 Maven phase 1 (first appearance order)

- **Autoattack / Default Projectile** — telegraph: none (single shot); shape: **single projectile**; damage: **Lightning**; dodge: strafe; repeats: yes, continuously. ([https://www.poewiki.net/index.php?title=The_Maven&action=raw](https://www.poewiki.net/index.php?title=The_Maven&action=raw))
- **Cascade of Pain / Frost Projectiles** — line: **"A cascade of pain!"**; shape: **5 sequential balls of ice that pierce all targets**; damage: **Cold** (heavy; also described as penetrating cold resistance); dodge: three documented answers — blink behind her, run a circle around her, or stay at long range and side-step with tiny movements (a Quicksilver Flask is recommended); repeats: yes. An **audio telegraph was added to this skill in 3.13.1**. ([https://www.poewiki.net/index.php?title=The_Maven&action=raw](https://www.poewiki.net/index.php?title=The_Maven&action=raw)) ([https://maxroll.gg/poe/bosses/the-maven-boss-guide](https://maxroll.gg/poe/bosses/the-maven-boss-guide))
- **Tri-Beam Claws** — line: **"Stand still!"**; shape: **two sets of three lasers that move in opposite directions across the ground**; damage: **heavy elemental**; dodge: **outrun the sweep or run away from her** — and she is *vulnerable while performing it*, so it is the main damage window; repeats: yes. On Uber it also applies Maven's Punishment. ([https://www.poewiki.net/index.php?title=The_Maven&action=raw](https://www.poewiki.net/index.php?title=The_Maven&action=raw)) ([https://maxroll.gg/poe/bosses/the-maven-boss-guide](https://maxroll.gg/poe/bosses/the-maven-boss-guide))

Explicit phase-1 ability list per maxroll: *Default Projectile Attack, Cascade of Pain, Tri-Beam Claws*. ([https://maxroll.gg/poe/bosses/the-maven-boss-guide](https://maxroll.gg/poe/bosses/the-maven-boss-guide))

### 4.2 Nucleus phase 1 abilities (first appearance order)

- **Volatile Orbs** — telegraph: none; shape: **several orbs that move in a circle around the arena**; damage: **Lightning, on a delay after contact**; dodge: avoid contact (they detonate on contact after a delay); repeats: yes. ([https://www.poewiki.net/index.php?title=The_Maven&action=raw](https://www.poewiki.net/index.php?title=The_Maven&action=raw))
- **Ball Lightning** — shape: **5 sequential slow-moving balls**; damage: **Lightning, exploding on impact**; dodge: walk out of the path; repeats: yes. ([https://www.poewiki.net/index.php?title=The_Maven&action=raw](https://www.poewiki.net/index.php?title=The_Maven&action=raw))
- **Decelerating Projectiles → Gravity Well** — shape: **three projectiles that decelerate and then chase the player**, exploding after a short delay on impact and **creating a Gravity Well**; damage: **Cold** + persistent cold DoT pool that inflicts a **50% action-speed slow**; dodge: they **accelerate over time so they cannot be outrun** — the documented counter is to *tank them deliberately in one spot* (the arena centre) so the puddles stack; persistence: through the fight, **cleared at each new Maven phase**, and **not removed in the final phase**; on Uber they persist for the whole fight. ([https://www.poewiki.net/index.php?title=The_Maven&action=raw](https://www.poewiki.net/index.php?title=The_Maven&action=raw)) ([https://maxroll.gg/poe/bosses/the-maven-boss-guide](https://maxroll.gg/poe/bosses/the-maven-boss-guide))

### 4.3 Nucleus phase additions (phase 2/4/6 body)

- **Brain Blast** — lines: **"Pain will be returned tenfold." / "Time contorts." / "Reality bends."**, detonating on **"Space aligns."**; telegraph/shape: **arena-wide charged explosion**; the **two smaller platforms on the arena edges become accessible** and you must stand on one; damage: **3 extremely high physical hits converted to each element**, **always inflicting Ignite/Shock/Freeze**, and **bypasses all Block or Dodge chance**; other effect: **removes all remaining Volatile Orbs**; repeats: once per Nucleus phase (3 times). ([https://www.poewiki.net/index.php?title=The_Maven&action=raw](https://www.poewiki.net/index.php?title=The_Maven&action=raw))
- **Brain Beam** — shape: **two beams that rotate around the arena, starting from where the two small platforms are**; damage: no direct hit damage is documented — instead **touching applies the Maven's Punishment debuff**; dodge: **do not touch**; the beams "slowly rotate… effectively creating two moving safe zones"; repeats: continuously through the Nucleus phase(s). ([https://www.poewiki.net/index.php?title=The_Maven&action=raw](https://www.poewiki.net/index.php?title=The_Maven&action=raw)) ([https://maxroll.gg/poe/bosses/the-maven-boss-guide](https://maxroll.gg/poe/bosses/the-maven-boss-guide))
- **Maven's Punishment** (the debuff, not an ability) — **−10% to all maximum elemental resistances** and **prevents all recovery of Life and Energy Shield for 10 seconds**; applied by the rotating beams, and on Uber also by Tri-Beam Claws. ([https://www.poewiki.net/index.php?title=Maven%27s_Punishment&action=raw](https://www.poewiki.net/index.php?title=Maven%27s_Punishment&action=raw))
- **Summon Bosses** — lines: **"Behold, my collection…" / "Scurry, scurry…" / "Punishment inescapable."**; effect: **summons various map bosses endlessly**; maxroll specifies **3 random map bosses** per Nucleus phase, ranging from trivial to lethal, and that killing them is optional but makes the intermission easier. ([https://www.poewiki.net/index.php?title=The_Maven&action=raw](https://www.poewiki.net/index.php?title=The_Maven&action=raw)) ([https://maxroll.gg/poe/bosses/the-maven-boss-guide](https://maxroll.gg/poe/bosses/the-maven-boss-guide))
- **Ion Cannon** — line: **"Death made real."**; telegraph: **charges up a wide beam across the arena**, and the beam **stays stationary once you see it charge, firing after a short delay**; damage: **heavy Cold and Lightning**, **always inflicting Ignite/Shock/Freeze**, and **bypasses all Block or Dodge chance**; dodge: **move out immediately**; availability: **only in Maven phases 2 and 3** (i.e. from phase 3 onward). ([https://www.poewiki.net/index.php?title=The_Maven&action=raw](https://www.poewiki.net/index.php?title=The_Maven&action=raw)) ([https://maxroll.gg/poe/bosses/the-maven-boss-guide](https://maxroll.gg/poe/bosses/the-maven-boss-guide))

### 4.4 Maven phase 3 additions

- **Memory Game** — line: **"Death will not be an escape."**; telegraph: **she teleports to the middle of the arena and becomes invincible**, waits a few seconds, then indicates between **three sections of the arena (Left, Right, Top) with a purple flash**; used in **Maven phases 2, 3 and the Final Phase** (i.e. not in phase 1); **cooldown 60 seconds**. ([https://www.poewiki.net/index.php?title=The_Maven&action=raw](https://www.poewiki.net/index.php?title=The_Maven&action=raw))
  - Pattern length grows: **3 zones in phase 3**, **6 zones in phases 6 and 7**. ([https://maxroll.gg/poe/bosses/the-maven-boss-guide](https://maxroll.gg/poe/bosses/the-maven-boss-guide))
- **Memory Game Blast** (the resolution of the Memory Game) — line: **"Scurry, scurry!"**; shape: **arena-wide blast with a slowly expanding circle**; the circle's area inflicts the **"Maven's Game"** debuff — **fire, cold and lightning DoT plus 50% less Movement Speed**; you then **repeat her pattern**, flashing **green** when correct; a **wrong section flashes red and accelerates the charge-up**; the blast fires when the memory game is completed, when the circle fills the whole arena, or when you step into the charged section; damage on detonation: **3–6 extremely high physical hits converted to each element**, **always inflicting Ignite/Shock/Freeze**, plus **Lightning damage over time**. ([https://www.poewiki.net/index.php?title=The_Maven&action=raw](https://www.poewiki.net/index.php?title=The_Maven&action=raw))
  - Two precise edge-case rules the wiki records: **starting from an incorrect section does *not* flash red and does *not* count as a mistake**, but **starting from the correct section flashes green and counts as a step**; and **the pattern never goes from the bottom-right section to the bottom-left section, though it can go the other way**. ([https://www.poewiki.net/index.php?title=The_Maven&action=raw](https://www.poewiki.net/index.php?title=The_Maven&action=raw))
  - Practical dodge note: you can move freely while she is lighting the zones, so **pre-position in the first zone** and only remember two more. ([https://maxroll.gg/poe/bosses/the-maven-boss-guide](https://maxroll.gg/poe/bosses/the-maven-boss-guide))
- **Circle Slam** — line: **"Do what I say!"**; telegraph: **charges a small area then detonates**; damage: **3–6 physical hits converted to each element**, **always inflicting Ignite/Shock/Freeze**, and **bypasses all Block or Dodge chance**; dodge: **walk out of the circle**; availability: **only in Maven phases 2 and 3**. ([https://www.poewiki.net/index.php?title=The_Maven&action=raw](https://www.poewiki.net/index.php?title=The_Maven&action=raw)) ([https://maxroll.gg/poe/bosses/the-maven-boss-guide](https://maxroll.gg/poe/bosses/the-maven-boss-guide))
- **Collapse Volatiles** — line: **"Mine!"**; effect: **causes all Volatile Orbs to become purple and chase the player before exploding**; damage: **Lightning**; dodge: outrun/avoid; repeats: whenever Volatile Orbs are alive. (The wiki changelog notes volatile-orb explosion damage was **reduced in 3.13.0b**.) ([https://www.poewiki.net/index.php?title=The_Maven&action=raw](https://www.poewiki.net/index.php?title=The_Maven&action=raw))
- **Sun Projectile / Super Fire Projectile** — telegraph: **she tracks the player while conjuring a giant sun projectile**; shape: single large projectile; damage: **Fire, always Ignites**; dodge: **side-step the flying orb** or blink; repeats: yes. (Listed in the wiki's skill field as "Super Fire Projectile"; Uber fires **4 additional projectiles**.) ([https://www.poewiki.net/index.php?title=The_Maven&action=raw](https://www.poewiki.net/index.php?title=The_Maven&action=raw)) ([https://maxroll.gg/poe/bosses/the-maven-boss-guide](https://maxroll.gg/poe/bosses/the-maven-boss-guide))
- **Teleport** — she teleports around the arena throughout; listed as a skill in the infobox. ([https://www.poewiki.net/index.php?title=The_Maven&action=raw](https://www.poewiki.net/index.php?title=The_Maven&action=raw))

### 4.5 Final phase (7) — Nucleus dead, Brain Beam 2 only

- **Brain Beam 2** — line: **"Arrogant toy!"**; the **Nucleus collapses in the middle of the arena**, creating **5 rotating beams**; each beam has **a gap that can be safely walked through, and the gap moves up and down**; damage: again no direct hit figure — **touching applies Maven's Punishment** (no recovery, −10% max ele res, 10 s); dodge: **walk through the moving gap**; **these beams cannot be jumped over with Leap Slam**; repeats: for the rest of the fight, between Memory Games. ([https://www.poewiki.net/index.php?title=The_Maven&action=raw](https://www.poewiki.net/index.php?title=The_Maven&action=raw))
- On this phase maxroll notes the beams' **gaps move in random patterns**, forcing constant repositioning, and that the **Gravity Well puddles now never disappear**. ([https://maxroll.gg/poe/bosses/the-maven-boss-guide](https://maxroll.gg/poe/bosses/the-maven-boss-guide))

### 4.6 Things in the brief that are NOT documented as Maven abilities

- **"Clone / duplicate" is not a Maven-fight ability.** Clones are a **Beacon/witness** empowerment ("Create one or more clone(s) of the boss"), and the wiki changelog only mentions clones of map bosses. ([https://www.poewiki.net/index.php?title=The_Maven&action=raw](https://www.poewiki.net/index.php?title=The_Maven&action=raw))
- **"Slam" exists only as Circle Slam** (Maven) and Brain Blast (Nucleus); there is no separate unnamed slam. ([https://www.poewiki.net/index.php?title=The_Maven&action=raw](https://www.poewiki.net/index.php?title=The_Maven&action=raw))
- **"Rotating beams (Cascade of Pain / Brain beams)" conflates two different abilities.** Cascade of Pain is **frost projectiles**; the rotating beams are **Brain Beam (2 beams)** and **Brain Beam 2 (5 beams)**. ([https://www.poewiki.net/index.php?title=The_Maven&action=raw](https://www.poewiki.net/index.php?title=The_Maven&action=raw))
- **"Volatile cores / orbs"** — the wiki calls them **Volatile Orbs** (Nucleus-summoned, Maven-collapsed); the DoT pools are **Gravity Well**. ([https://www.poewiki.net/index.php?title=The_Maven&action=raw](https://www.poewiki.net/index.php?title=The_Maven&action=raw))

---

## 5. Defensive numbers

### 5.1 What the wiki states, verbatim

| Stat | Value |
|---|---|
| Monster level | **84** (regular, via The Maven's Writ) / **85** (Uber, via 4× Reality Fragments) |
| Life | **1755% life** |
| Energy Shield | **100% of life as Energy Shield** |
| Ailment threshold | **504%** |
| Damage | **150% damage** |
| Resistances | **50% Fire / 50% Cold / 50% Lightning / 30% Chaos** |

([https://www.poewiki.net/index.php?title=The_Maven&action=raw](https://www.poewiki.net/index.php?title=The_Maven&action=raw))

- Area level for the regular fight is **84** (`area_level = 84` on area `MavenBoss`), so the boss level and area level agree at 84. ([https://www.poewiki.net/index.php?title=Area:MavenBoss&action=raw](https://www.poewiki.net/index.php?title=Area:MavenBoss&action=raw))
- **Armour is not stated anywhere on poewiki for The Maven** — there is no armour field in her monster infobox. Any armour figure must come from the client datamine, not the wiki. ([https://www.poewiki.net/index.php?title=The_Maven&action=raw](https://www.poewiki.net/index.php?title=The_Maven&action=raw))
- ⚠️ **There is no level-83 variant of this boss.** 83 is the **drop level of The Maven's Writ** and the **level of the Exarch/Eater quest invitations**; the Maven boss itself is 84/85. ([https://www.poewiki.net/index.php?title=The_Maven%27s_Writ&action=raw](https://www.poewiki.net/index.php?title=The_Maven%27s_Writ&action=raw)) ([https://www.poewiki.net/index.php?title=The_Searing_Exarch&action=raw](https://www.poewiki.net/index.php?title=The_Searing_Exarch&action=raw))

### 5.2 Absolute life — only obtainable by cross-referencing a sibling boss

- poedb publishes the absolute level-84 table for the **Eater of Worlds**: `1400%` life → **41,121,557** life, **227,710** Energy Shield, **99,834** armour, **8,120** evasion, **4,058,698** ailment threshold, damage 3,257, spell damage 4,861, accuracy 1,076. ([https://poedb.tw/cn/The_Eater_of_Worlds](https://poedb.tw/cn/The_Eater_of_Worlds))
- ⚠️ The equivalent absolute table for the **Maven** was not retrieved (her poedb page is enormous and the numeric block did not survive truncation). Do **not** scale the Eater's numbers by 1755/1400 and call it sourced — that is arithmetic, not documentation. Flagging as an explicit gap; the client datamine should settle it.

### 5.3 Immunities and ailment behaviour

- Modifiers on the monster: **Cannot Be Fully Slowed**, **Immune To Knockback**, **cannot be stunned while stunned**, **cannot be stunned for 4 seconds after stun finished**, **monster no drops or experience**. ([https://www.poewiki.net/index.php?title=The_Maven&action=raw](https://www.poewiki.net/index.php?title=The_Maven&action=raw))
- So: she **can** be slowed, but only down to a floor (**Cannot Be Fully Slowed** = action speed cannot be reduced below 50% of base, per the datamined `CannotBeSlowedBelowValue` family with `−50`). ([https://poedb.tw/cn/The_Maven](https://poedb.tw/cn/The_Maven))
- She is **not stun-immune**, but has **stun immunity for the duration of a stun** and a **4-second stun-immunity window after each stun ends** (`cannot_be_stunned_while_stunned 1`, `cannot_be_stunned_for_ms_after_stun_finished 4000`). ([https://poedb.tw/cn/The_Maven](https://poedb.tw/cn/The_Maven))
- She is **knockback-immune**, and datamine shows blanket flags **`cannot be afflicted`**, **`cannot have affliction mods`**, **`cant be possessed`**, **`monster no talismans`**, **`cannot have azmeri dust`**, **`cannot be tagged by sentinel`**. ([https://poedb.tw/cn/The_Maven](https://poedb.tw/cn/The_Maven))
- The **Nucleus** (`MavenBrainBoss`) is a separate, immobile, non-attacking actor: datamined tags include **`immobile`**, **`non_attacking`**, **`large_model`**, **`light_armour`**. ([https://poedb.tw/cn/The_Maven](https://poedb.tw/cn/The_Maven))
- Ailment threshold is **504%** of a normal monster's (the Eater's 294% and Exarch's 301% are listed for comparison, so the Maven is markedly harder to ailment). ([https://www.poewiki.net/index.php?title=The_Maven&action=raw](https://www.poewiki.net/index.php?title=The_Maven&action=raw))

---

## 6. Arena

- Arena name **Absence of Mercy and Empathy**, internal area id **`MavenBoss`**, act 11, **area level 84**, flagged `is_map_area` and `is_unique_map_area`, tagged `no_possessed_foe`, loading screen "Maven". Flavour text: *"It would be foolish to obey the Maven's demands. It would also be foolish not to."* ([https://www.poewiki.net/index.php?title=Area:MavenBoss&action=raw](https://www.poewiki.net/index.php?title=Area:MavenBoss&action=raw))
- The area contains exactly two monsters: **The Maven** and **Nucleus of the Maven**. ([https://www.poewiki.net/index.php?title=Absence_of_Mercy_and_Empathy&action=raw](https://www.poewiki.net/index.php?title=Absence_of_Mercy_and_Empathy&action=raw))
- Sibling arenas exist for the other two Horrors: **Absence of Patience and Wisdom** (Searing Exarch) and **Absence of Symmetry and Harmony** (Eater of Worlds). ([https://www.poewiki.net/index.php?title=Absence_of_Mercy_and_Empathy&action=raw](https://www.poewiki.net/index.php?title=Absence_of_Mercy_and_Empathy&action=raw))
- **Shape: one main circular platform plus two small outer platforms on the arena edges.** The outer platforms are normally inactive and only become accessible/usable during Brain Blast; you stand on one to survive, then they "become inactive again". ([https://www.poewiki.net/index.php?title=The_Maven&action=raw](https://www.poewiki.net/index.php?title=The_Maven&action=raw)) ([https://maxroll.gg/poe/bosses/the-maven-boss-guide](https://maxroll.gg/poe/bosses/the-maven-boss-guide))
- The two outer platforms double as the **origin point of the two Brain Beams**: "The beginning of the beams is always the 2 outer platforms that you used to avoid the Brain Blast ability." ([https://maxroll.gg/poe/bosses/the-maven-boss-guide](https://maxroll.gg/poe/bosses/the-maven-boss-guide))
- **Where the brain sits:** the Nucleus is not present for most of the fight — it enters, **channels Brain Blast from the centre**, then floats out; in the final phase it **collapses in the middle of the arena** and becomes the 5-beam emitter. Outside the Nucleus phases it "rotates around the arena" and uses its own skills. ([https://www.poewiki.net/index.php?title=The_Maven&action=raw](https://www.poewiki.net/index.php?title=The_Maven&action=raw))
- **Decaying ground:** the documented hazard is the **Gravity Well** — a **pool of cold DoT that inflicts a 50% action-speed slow**, created where Decelerating Projectiles detonate; it **persists through the fight, resets at each new Maven phase, and is not removed during the final phase**; on Uber it persists the entire fight. The documented play is to **stack them in the arena centre** to preserve room. ([https://www.poewiki.net/index.php?title=The_Maven&action=raw](https://www.poewiki.net/index.php?title=The_Maven&action=raw)) ([https://maxroll.gg/poe/bosses/the-maven-boss-guide](https://maxroll.gg/poe/bosses/the-maven-boss-guide))
- **"Shrinking platform":** ⚠️ the arena does **not** physically shrink. What shrinks is **usable floor**: the Memory Game Blast's charged circle expands outward from the centre, converting floor into a damaging/slowing zone until it fills the arena — "the blast expanding from the center of the arena… if the entire Arena is filled". ([https://maxroll.gg/poe/bosses/the-maven-boss-guide](https://maxroll.gg/poe/bosses/the-maven-boss-guide))
- **"Voidsand":** ⚠️ **not an attested term.** No poewiki or maxroll page uses "voidsand". The closest documented things are **Gravity Well** (cold DoT pool, Maven fight) and **Void Zones** (maxroll's name for the puddles left by Volatile Orbs on Uber, which "persist for the entire encounter"). Treat "voidsand" as a community/RE-side label that needs its own citation. ([https://maxroll.gg/poe/bosses/the-maven-boss-guide](https://maxroll.gg/poe/bosses/the-maven-boss-guide))

---

## 7. AI / behaviour notes the documentation actually records

- **The Maven teleports constantly** — "The Maven is targetable, and teleports around the arena"; she also **teleports to a random location on the platform** after becoming targetable, and **teleports to the centre** for the Memory Game. ([https://www.poewiki.net/index.php?title=The_Maven&action=raw](https://www.poewiki.net/index.php?title=The_Maven&action=raw)) ([https://maxroll.gg/poe/bosses/the-maven-boss-guide](https://maxroll.gg/poe/bosses/the-maven-boss-guide))
- **Memory Game cadence: 60-second cooldown**, and it is unavailable in Maven phase 1 — it first appears in phase 3 (maxroll calls that "Maven Phase 2" in its own alternation numbering, i.e. the second Maven phase). ([https://www.poewiki.net/index.php?title=The_Maven&action=raw](https://www.poewiki.net/index.php?title=The_Maven&action=raw))
- **Memory Game makes her invincible** for its duration — "Teleports to the middle of the arena, becoming invincible." ([https://www.poewiki.net/index.php?title=The_Maven&action=raw](https://www.poewiki.net/index.php?title=The_Maven&action=raw))
- **Brain Beam rotation is slow and continuous**, producing **two moving safe zones** between the beams; the beams always **start from the two outer platforms**. ([https://maxroll.gg/poe/bosses/the-maven-boss-guide](https://maxroll.gg/poe/bosses/the-maven-boss-guide))
- **Brain Beam 2 gaps move** — each of the 5 beams has a walkable gap that "moves up and down", and on maxroll the gaps "move in random patterns". Neither source states a fixed clockwise direction. ([https://www.poewiki.net/index.php?title=The_Maven&action=raw](https://www.poewiki.net/index.php?title=The_Maven&action=raw))
- **Tri-Beam Claws is a damage window, not just a threat** — "The Maven is vulnerable while performing the Ability, giving you a perfect opportunity to squeeze in another damage [window]." ([https://maxroll.gg/poe/bosses/the-maven-boss-guide](https://maxroll.gg/poe/bosses/the-maven-boss-guide))
- **Sun Projectile tracks the player during the cast** — "The Maven tracks the player while conjuring up a giant Sun Projectile." ([https://maxroll.gg/poe/bosses/the-maven-boss-guide](https://maxroll.gg/poe/bosses/the-maven-boss-guide))
- **Ion Cannon snapshots its aim at charge time** — "The ability stays stationary once you see it charge up and fires after a short delay." ([https://maxroll.gg/poe/bosses/the-maven-boss-guide](https://maxroll.gg/poe/bosses/the-maven-boss-guide))
- **Decelerating Projectiles accelerate** — "These Orbs accelerate over time, making it impossible to outrun them." ([https://maxroll.gg/poe/bosses/the-maven-boss-guide](https://maxroll.gg/poe/bosses/the-maven-boss-guide))
- **The whole encounter is explicitly scripted** — "The Maven is a very scripted Encounter. Once you learn the Mechanics and the order of appearance… you are going to have an easy time." ([https://maxroll.gg/poe/bosses/the-maven-boss-guide](https://maxroll.gg/poe/bosses/the-maven-boss-guide))
- **Known logout/rejoin exploit:** if you cannot do the Memory Game, log out and re-join; you get a **60-second buff making you invulnerable to all damage while standing still**, and the Memory Game resolves while you are out. This also works after dying to any of her abilities. ([https://maxroll.gg/poe/bosses/the-maven-boss-guide](https://maxroll.gg/poe/bosses/the-maven-boss-guide))
- **Memory Game state persists across a re-entry bug-fix** — 3.15.1: "Maven's Memory Game no longer restarts upon re-entering the area if you died and left the area during it." ([https://www.poewiki.net/index.php?title=The_Maven&action=raw](https://www.poewiki.net/index.php?title=The_Maven&action=raw))
- **Witness-side AI:** while witnessing The Shaper, the Maven **will not use her Heal skill during The Shaper's immunity phases** (3.13.1). ([https://www.poewiki.net/index.php?title=The_Maven&action=raw](https://www.poewiki.net/index.php?title=The_Maven&action=raw))
- **Witness-side AI:** the **Crusher of Gladiators** boss she summons during her own encounter **will no longer use its Reflect skill** (3.13.1) — relevant if the boss-summon pool is being reconstructed. ([https://www.poewiki.net/index.php?title=The_Maven&action=raw](https://www.poewiki.net/index.php?title=The_Maven&action=raw))
- ⚠️ **Not documented anywhere I could reach:** whether she targets the player's position at cast start (only Sun Projectile and Ion Cannon behaviour is described), and any exact rotation speed or tick timing for the beams. Those must come from the client datamine.

---

## Confidence

### Verified directly on poewiki.net (primary)

- All of §2 (Beacon, witness boosts, witness priority, invitation tiers and area levels 73/75/78/80/83, Kirac access, six endgame invitations and their spawn patterns, Crucible mechanics, Writ and its metadata id, area id `MavenBoss` / level 84 / `MapCannotGainOrLoseExperience`).
- All of §3 except the numeric thresholds: the 7-phase alternation, "health fully recovered each phase", transition animations, Brain Blast's "Space aligns." and Volatile-Orb wipe, Gravity Well reset per phase, Uber deltas, and 3.24.0's 70%-less-damage area mod.
- All of §4 ability mechanics, voice lines, damage types, block/dodge-bypass flags, Memory Game rules (60 s CD, invincible, 3 sections, red/green feedback, the bottom-right→bottom-left rule), Brain Beam 2's 5 beams, "cannot be jumped over with Leap Slam", and the per-ability phase availability (Circle Slam and Ion Cannon only in Maven phases 2–3).
- All of §5.1: level 84/85, 1755% life, 100% life as ES, 504% ailment threshold, 150% damage, 50/50/50/30 resistances, and the full modifier list (Cannot Be Fully Slowed, Immune To Knockback, stun windows, no drops/experience).
- All of §6 area facts: name, id, act, level, flags, tags, the two-monster roster, sibling arena names.
- Maven's Punishment exact effect (−10% max ele res, no Life/ES recovery, 10 s) and that Uber Tri-Beam also applies it — from the dedicated `Maven%27s_Punishment` page.
- Orb of Dominance history (renamed from Maven's Orb in 3.17.0, no longer drops from Maven, does not touch Exarch/Eater implicits).
- The Maven's Beacon being a quest item from your first T6+ map boss.

### Verified only from secondary sources

- **The 7-phase HP thresholds (0% / 66% / 33% / killed)** — maxroll.gg only. poewiki describes the same transitions in prose but never states 66% or 33% as numbers except the single "33% of the Nucleus' health" line. **Treat 66% as maxroll-only.**
- **3 zones → 6 zones Memory Game growth** — maxroll only; the wiki gives the section count (3) but not the 6-zone upgrade.
- **"3 random map bosses" per Nucleus phase** — maxroll says 3; the wiki says only "various map bosses endlessly".
- **Tri-Beam Claws being a damage window; Sun Projectile tracking; Ion Cannon snapshoting its aim; orbs accelerating; the 60 s logout-invulnerability trick; Uber +4 projectiles and randomised Tri-Beam start** — maxroll only.
- **"Pinnacle bosses no longer have 33%/66% less effect of curses" (3.20.0)** and other changelog-only lines are from poewiki's own version-history table, so they are primary but historical.

### Chinese naming — this is the load-bearing correction, so it is graded separately

- **灭界者 = The Eater of Worlds**, and **焚界者 = The Searing Exarch**: verified from poedb.tw's **Chinese monster page titles** (`灭界者 传奇 /9` on `/cn/The_Eater_of_Worlds`; `焚界者 异界天赋树 /3` on `/cn/The_Searing_Exarch`) plus the CN Siege lore text on `/cn/Siege_of_the_Atlas`. **poedb is a datamining mirror, not the official client**, so this is secondary-but-strong, not primary.
- **The Maven = 贤主 (CN) / 釋界 (TW)**: `贤主 传奇 /13` and the item name `贤主之邀：恐惧` (= Maven's Invitation: The Feared) on `/cn/The_Maven`; `釋界信標` (= The Maven's Beacon) on poe2db.tw/tw. Again secondary-but-strong.
- **红王 = Searing Exarch** is directly attested by a CN community guide pairing "红王/焚界者". **蓝王 = Eater of Worlds** is inferred from the pairing pattern *plus* the wiki's own colour statement that Eater implicits use a "teal (blue) symbol" while Exarch implicits use red — that inference is mine, not a quoted pairing, and should be marked as such.
- **The brief's premise "The Maven = 灭界者" is contradicted by all three of the above.** I found no source anywhere that calls the Maven 灭界者. If the parent's client-side string table says otherwise, that string is probably an **influence/entity** label (焚界者/灭界者 are also used as the *Elder-entity* names that colour items) rather than the boss display name — that ambiguity is unresolved and is the single most important thing to re-check against the client.

### Could not verify / explicitly not found

- **`TheCollector` as the Maven's model name**: only via a search-result snippet quoting `Metadata/Monsters/TheCollector/TheCollectorBase` from poedb's `/us/The_Maven` object-type block. **I did not open that page myself** (it is very large and truncates before the object-type block). Corroborated only weakly by her unique `CollectorsGarb`. **poewiki never mentions TheCollector.** Needs client confirmation.
- **The Maven's absolute life / armour / evasion / ailment-threshold numbers at level 84.** The wiki gives only percentages; the poedb numeric block for her did not survive retrieval. Absolute figures from the Eater's page are quoted *as the Eater's* and must not be scaled.
- **"Voidsand"** — no such term in any source. Use **Gravity Well** (wiki) / **Void Zones** (maxroll).
- **"Shrinking platform"** — refuted as a physical shrink; it is the Memory Game Blast circle consuming floor.
- **Enrage** — no enrage mechanic is documented for this fight at all.
- **75%/50%/25% HP thresholds** — refuted; not present in any source.
- **Level 83 Maven** — refuted; 83 is the Writ's drop level / the Exarch–Eater quest invitation level. The Maven is 84/85.
- **Beam rotation direction (clockwise?) and exact timings** — not stated in any source I could reach.
- **Boss-summon pool for Summon Bosses** — neither source enumerates which map bosses can be summoned; the wiki only names one example (Crusher of Gladiators, in a changelog note).
