# A — The Searing Exarch: resolved data tables

Scope: build **3.29.3c (327984)**, source `F:\local exile\data\client.db` (SQLite, 1000 tables decoded
from `Content.ggpk`). Every number below is a row value unless it says otherwise.
Raw table dumps are not committed (game data must stay out of git); every row quoted here can be re-read from `data/client.db` with the SQL shown in the note.

Evidence classes used here (RE-database §5):

| class | meaning in this note |
|---|---|
| `read-in-build` | a table row / column value, cited as `Table[_row].Column` |
| `read-in-disassembler` | an instruction with a VA — **not used**: this note is tables only |
| `inferred-from-caller` | a link inferred from a name, an id match, or a cooldown/level gate, without a code path |
| `not-established` | the decode does not name the column, or no row links the two things |

Two conventions that matter before reading further:

- Columns named `__colN` are **unnamed in the decode**. Their meaning is `not-established`, and this
  note never guesses them. Where a mechanic obviously lives in such a column, that is said out loud.
- `MonsterVarieties._row` (and every `*_row`) is the **row index**; `MonsterVarieties.Id` is the metadata
  path. `GrantedEffectsKeys` / `ModsKeys` / `TagsKeys` / `TopologyKeys` etc. are row indexes, stored as
  JSON text and parsed here.

---

## 1. The `Cleansing*` monster family

`MonsterVarieties.Id LIKE '%Monsters/AtlasInvaders/CleansingMonsters/%'` returns **11 rows**
(9546–9556, 9571) plus the boss 9588 and its gauntlet twin 9589. (Row 1296
`Metadata/Monsters/ZombieDismember/ZombieTarCleansingFire_` also matches `LIKE '%Cleansing%'` but is a
zombie with no relation to this family — `read-in-build`, excluded.)

### 1.1 The boss — `MonsterVarieties` 9588

Reproduced from the lead's brief and extended with the columns the brief did not list
(all `read-in-build`, `MonsterVarieties[9588]`):

| column | value | note |
|---|---|---|
| `Id` | `Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingBoss` | |
| `Name` | `The Searing Exarch` | |
| `MonsterTypesKey` | 3114 → `AtlasInvadersCleansingBoss` | §3 |
| `MovementSpeed` / `ObjectSize` | 37 / 4 | |
| `Min/MaximumAttackDistance` | 4 / 20 | |
| `ACTFiles` / `AOFiles` | `…/CleansingBoss.act` / `…/CleansingBoss.ao` | |
| `BaseMonsterTypeIndex` | same path as `Id` | |
| `ModsKeys` | `[4134, 4686, 23585, 32441]` | §8 |
| **`Special_ModsKeys`** | **`[7475]`** = `ImmuneToKnockback` (`cannot_be_knocked_back`) | **not in the brief** |
| `TagsKeys` | `[34,819,752,1034,766,806,791,141,803,764,29,765,118,824]` | names in §2.4 |
| `ExperienceMultiplier` / `DamageMultiplier` / `LifeMultiplier` / `AttackSpeed` | 200 / 260 / 1430 / 1500 | |
| `MinAgroRange` / `MaxAgroRange` | 200 / 200 | |
| `SpotlightColour1/2/3` | 700 / 500 / 0 | |
| `GrantedEffectsKeys` | `[422,8250,8251,10553,12177,12182,12183,4563,7396,7372,12178,12179,12180,12181,3628,7397]` | 16, §4 |
| `AISFile` | `…/CleansingBoss.ais` | |
| `ModsKeys2` / `Weapon*` / `MonsterArmoursKey` / `MonsterSegmentsKey` / `EPKFile` | empty / `None` | no weapon, no alternate armour, **no monster segments** |
| `Stance` | `stance2` | |
| `BloodType` | 1 | |
| `ModelSizeMultiplier` | 100 | |
| `AilmentThreshold` | 301 | see §3.3 |
| `BossHealthBar` | 1 | |
| `MonsterCategory` | 0 | |
| `HASH16` | 60609 | |
| `__col14 / __col15 / __col16 / __col17` | 3 / 6 / 1 / 1 | unnamed (`not-established`) |
| `__col46` / `__col48` / `__col49` / `__col52` | 0 / 6 / 100 / 100 | unnamed |
| `__col64` / `__col68` | 200 / 10 | unnamed; 200 is the value 9,012 of 10,691 monster rows carry, so it is a default, **not** a life-scaling selector (`not-established`) |

`MonsterHeights` 8817: height `319.0`, bracket 4 (`read-in-build`).

### 1.2 The boss's gauntlet twin — 9589

`MonsterVarieties` 9589 `…/CleansingBossGauntlet` differs from 9588 in **exactly two columns**
(`read-in-build`, full-row diff against 9588):

- `ModsKeys` = `[4134,4686,23585,32441,4121]` — adds **4121 `MonsterGauntletRuinEnabled`**
- `HASH16` = 24686 (vs 60609)

Everything else — all 16 GEs, `MonsterTypesKey`, multipliers, `Special_ModsKeys`, tags, AI, act/ao — is
byte-identical. **Normal and Uber therefore share one table for the fight itself**; the only per-row
lever is the Ruin-enabling mod. (`read-in-build` for the rows; the consequence "Gauntlet = the Uber
variant" is `inferred-from-caller` — the name plus `Rulesets` 121 and the level-85 entry row in §2.2.)

### 1.3 The minions — full field set

All `read-in-build`, `MonsterVarieties[_row]`. `—` = same as the boss.

| `_row` | `Id` (tail) | Name | MT | Move | Size | MinAtk/MaxAtk | `ExperienceMultiplier` | `DamageMultiplier` | `LifeMultiplier` | `AttackSpeed` | `ModsKeys` | `GrantedEffectsKeys` | `HASH16` | tags |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| 9546 | `CleansingFodder1___` | Molten Imp | 3089 | 46 | 3 | — / 11 | 125 | 113 | 150 | — | `[]` | `[407,4561]` | 32267 | 755,72,34,819,56,752,804,766,806,48,791,764,29,765,118 |
| 9547 | `…Fodder1Spectre` | Molten Imp | 3089 | 46 | 3 | — / 11 | 125 | 113 | 150 | — | `[]` | `[407,4561]` | 35117 | as 9546; `__col46`=1 |
| 9548 | `…Fodder2` | Molten Minotaur | 3090 | 18 | — | 5 / 18 | 140 | 168 | 336 | — | `[]` (`ModsKeys2 [6436,6506]`) | `[407,414,7378,7384]` | 49934 | 72,819,56,752,1084,806,791,141,764,30,31,765,118,801 |
| 9549 | `…Fodder2Spectre` | Molten Minotaur | 3090 | 18 | — | 5 / 18 | 140 | 168 | 336 | — | `[]` | `[407,414,7378,7384]` | 18669 | as 9548 minus 1084; `__col46`=1 |
| 9550 | `…Fodder2Uber` | Molten Minotaur | **3091** | 18 | — | 5 / 18 | 140 | **400** | **800** | — | `[4686,23585]` | `[420,422,7378,7385]` | 47329 | 72,819,56,752,806,791,141,764,30,31,765,118,801 |
| 9551 | `…Fodder3` | Molten Golem | 3092 | 13 | 2 | 3 / 8 | 80 | 88 | 192 | — | `[]` | `[407]` | 14619 | 752,1084,48,30,31,118,73,801 |
| 9552 | `…Fodder3Spectre` | Molten Golem | 3092 | 13 | 2 | 3 / 8 | 80 | 88 | 192 | — | `[]` | `[407]` | 25180 | 752,48,30,31,118,73,801; `__col46`=1 |
| 9553 | `…Fodder4` | Molten Wretch | 3093 | 40 | 2 | 3 / 8 | 60 | 96 | 81 | — | `[]` | `[407]` | 28148 | 56,752,1084,804,48,118 |
| 9554 | `…Fodder4Spectre` | Molten Wretch | 3093 | 40 | 2 | 3 / 8 | 60 | 96 | 81 | — | `[]` | `[407]` | 41243 | 56,752,804,48,118; `__col46`=1 |
| 9555 | `…CleansingPhantasm` | Molten Phantasm | 3094 | 32 | 2 | — / 8 | 100 | 100 | 100 | — | `[6883,9332]` | `[407]` | 40008 | 72,752,803 |
| 9556 | `…CleansingPhantasmPossessionDemon` | Daemon | 1155 | 8 | 3 | 6 / 6 | 100 | 100 | 100 | 1000 | `[6883,9332]` | `[12190,12189,12188]` | 39692 | 801 |
| 9571 | `…/ConsumePhantasmGroundDaemon` | Daemon | 1155 | 8 | 3 | 6 / 6 | 100 | 100 | 100 | 1000 | `[6883,9332]` | `[12191]` | 7988 | 801 |

Family-wide columns (`read-in-build`, same for every row above unless overridden): `MinimumAttackDistance`=4
(**5 on the three Minotaurs**),
`ModelSizeMultiplier` 100 (Golem and Wretch: **130 / 125**), `MinAgroRange`=`MaxAgroRange`=105,
`BloodType` 1 (**Phantasm and Daemons: 10**), `Special_ModsKeys` `[]` (**Phantasm + both Daemons: `[37630]`
= `CannotBeAugmented`**), `__col14`=2, `__col16`=9, `__col17`=13, `__col74`=0, `__col75`=-10, `__col76`=10,
`__col82`=0, `__col84`=1|2, `__col93`=-10, `__col94`=20, `BossHealthBar` 0, `Stance` empty,
`MonsterSegmentsKey`/`MonsterArmoursKey` `None`.
`__col46`=1 on the four `*Spectre` rows only — `inferred-from-caller`: the spectre flag (the name says
`Spectre`); the column itself is unnamed.
`__col64` (unnamed): 350 on the Minotaurs (9548/9549/9550), 0 on every other minion, 200 on the boss.

`MonsterHeights` (`read-in-build`): 9546 179.99 (bracket 2), 9548 234.17 (2), 9550 234.17 (2),
9551 179.92 (2), 9553 164.30 (2), 9555 123.15 (0), 9556 0.0 (8), 9571 50.0 (8).

### 1.4 Who spawns what — arena pool is empty

- `WorldAreas[1300].Monsters_MonsterVarietiesKeys = []` — **the arena has no monster pool at all**
  (`read-in-build`). Same for 1301 (Eater arena), 1298, 1299, 286, 1647. Every arena add must therefore
  come from a skill or a graph-side spawner, not from the area's list.
- `WorldAreas[1300].Bosses_MonsterVarietiesKeys = [9588]` — the boss alone.
- The **whole-family reference scan** (every column whose name contains `ariet`) finds exactly these
  referrers of 9546–9556/9571/9588/9589 (`read-in-build`):
  - `MonsterPackEntries` 4633–4636 → 9546, 9548, 9553, 9551 (the influence packs, below)
  - `MonsterPacks` 2844–2850 `BossMonster_MonsterVarietiesKeys = [9556]` (the possession daemon as the
    pack's "boss monster")
  - `SummonedSpecificMonsters` 593 → **9550** (see below)
  - `MonsterDeathAchievements` 276/289/290/304/320/321/322/376/574/587 → 9588 (achievements)
  - `WorldAreas` 1300 → 9588
  - `MonsterHeights` (one row per variety)
- **The Imp / Minotaur / Golem / Wretch are map-influence packs, not arena residents**
  (`read-in-build`, `MonsterPacks` / `MonsterPackEntries`):

  | pack `_row` | `Id` | `MinCount`/`MaxCount` | `BossMonster*` | `MonsterPackEntries` → variety |
  |---|---|---|---|---|
  | 2848 | `atlasprimordialinfluence-cleansingfire1` | 4 / 5 | chance 1, count 1, `[9556]` | 4633 (pack 2848, weight 100, flag 1) → **9546 Molten Imp** |
  | 2849 | `…cleansingfire2` | 3 / 5 | chance 1, count 1, `[9556]` | 4634 (pack 2849, weight 100, flag 1) → **9548 Molten Minotaur** |
  | 2850 | `…cleansingfire3` | 7 / 11 | chance 1, count 1, `[9556]` | 4635 (pack 2850, weight 100, flag 1) → **9553 Molten Wretch** |
  | 2851 | `…cleansingfire4` | 4 / 5 | — | 4636 (pack 2851, weight **2**, flag **0**) → **9551 Molten Golem** |

  All four carry `WorldAreasKeys = [0]` (i.e. "any area", `inferred-from-caller` from the value 0 and the
  `atlasprimordialinfluence-*` name), and the sibling `atlasprimordialinfluence-blackstar1..4`
  (2844–2847) follow the same shape for the Black Star. `MonsterConditions` 57
  `IsCleansingFireInfluencedMonster` (MinLevel 1, MaxLevel 100, no tags, `MapBoss` 0) is the gate for
  these monsters on influenced maps (`read-in-build` for the row; the use is `inferred-from-caller`).
- **Exactly one summon exists in the family** (`read-in-build`): `SummonedSpecificMonsters` 593
  `{Id: 610, MonsterVarietiesKey: 9550 (Fodder2Uber = Molten Minotaur Uber), GameObjectRegisterKey: 147,
  __col4: 1, __col5: 1, __col14: "minotaur", __col16: 1}`. Its only plausible caller is GE **3628
  `SSMUberExarchMinotaur`** (SSM = SummonSpecificMonsters, `ActiveSkills` 500
  `summon_specific_monsters_on_target`, `ActionTypes` 292), which the boss row grants
  (`inferred-from-caller`: the GE name, the single SSM row in the family, and that SSM has no backlink
  column to the GE — see §7.4).
- 9555 (Molten Phantasm) and 9571 (`ConsumePhantasmGroundDaemon`) have **no referrer at all** outside
  `MonsterHeights` — nothing in the decoded tables summons them (`not-established`: the spawner is in the
  `.ais`/`.dgr`/graph side or in code, neither of which is a table row).

---

## 2. The arena — `WorldAreas`

### 2.1 `MapWorldsPrimordialBoss3` — `WorldAreas` 1300 (full row)

`read-in-build`, `WorldAreas[1300]`:

| column | value |
|---|---|
| `Id` / `Name` | `MapWorldsPrimordialBoss3` / `Absence of Patience and Wisdom` |
| `Act` | 11 |
| `IsTown` / `HasWaypoint` / `IsHideout` | 0 / 0 / 0 |
| `Connections_WorldAreasKeys` | `[]` |
| `AreaLevel` / `MaxLevel` | **84** / 100 |
| `HASH16` | 21496 |
| `TopologiesKeys` | **`[1854]`** |
| **`TSIFile`** | **empty** — the arena has no `.tsi` |
| `ParentTown_WorldAreasKey` | 167 |
| `Bosses_MonsterVarietiesKeys` | **`[9588]`** |
| `Monsters_MonsterVarietiesKeys` | **`[]`** |
| `SpawnWeight_TagsKeys` / `SpawnWeight_Values` | `[]` / `[]` |
| `IsMapArea` / `IsUniqueMapArea` | **1 / 1** |
| `ModsKeys` | **`[7490]`** (`MapCannotGainOrLoseExperience`) |
| `LoadingScreens` | `["Art/Textures/Interface/LoadingImages/KaruiEndgameTown.dds"]` |
| `EnvironmentsKey` | **750** → `EndGamePrimordialBoss3`, `Base_ENVFile = Metadata/EnvironmentSettings/EndGamePrimordialBoss3.env` |
| `Tags` | `[61,57,162,160,351]` |
| `AreaTypeTags` | `[63,68,69]` |
| `StartQuestFlags` / `EndQuestFlags` | `[1901]` (`InCleansingFireArena`) / `[59]` |
| `Ruleset` | **`None`** (see §9.1) |
| `QuestState` | 1911 |
| `FirstEntry_NPCTextAudioKey` / `FirstEntry_SoundEffectsKey` / `FirstEntry_NPCsKey` | `None` / `None` / empty |
| `MusicCategory` | 0 |
| `IsVaalArea` / `IsLabyrinth*` | 0 / 0 |
| `VaalArea` / `AreaTypeTags`-adjacent lists | `[]` |
| `__col8` / `__col9` / `__col13` / `__col16` | 14 / 16 / 6 / 900 (unnamed) |
| `__col35` / `__col36` | 7000 / 2000 (unnamed) |
| `__col51` / `__col57` / `__col62` | 7 / 60 / 5 (unnamed) |
| `__col28` / `__col30` / `__col44` / `__col53` / `__col55` / `__col56` / `__col58` / `__col59` / `__col60` / `__col66` / `__col69` | 0 / 0 / `None` / 0 / 1 / 1 / 0 / 0 / `[]` / 0 / `[]` |
| `LeagueChance1` / `LeagueChance2` | 0 / 0 |
| `TerrainPlugin` | `None` |
| `Inflection` | empty |

**Topology** — `read-in-build`, `Topologies[1854]`:
`{Id: "EndGamePrimordialBoss3_1", DGRFile: "Metadata/Terrain/EndGame/MapAtlasPrimordial/PrimordialBoss3/Graphs/primordial_boss_3.dgr", __col2: 100, __col3: 50, __col4: 100, __col5: [0], __col6: 60}`.
There is **no `.tsi` and no `.rs` path for this area** — `TSIFile` is empty and `Topologies` has only
`DGRFile` plus five unnamed columns. `not-established`: what `__col2/3/4/5/6` mean (100/50/100/[0]/60);
the decode names nothing beyond `Id` and `DGRFile`.

**Tags resolved** (`read-in-build`, `Tags`): 61 `indoors_area`, 57 `map`, 162 `no_echo`,
160 `cannot_be_twinned`, 351 `map_not_on_atlas`; types 63 `dungeon`, 68 `temple`, 69 `urban`.
Boss tags: 34 `caster`, 819 `cleaving_weapon`, 752 `eldritch`, 1034 `eldritch_pinnacle_boss`,
766 `fire_affinity`, 806 `flesh_armour`, 791 `is_unarmed`, 141 `large_model`, 803 `medium_movement`,
764 `melee`, 29 `not_str`, 765 `physical_affinity`, 118 `red_blood`, 824 `unique_map_boss`.

### 2.2 How the fight is entered — and where the Uber version actually lives

**The Uber Exarch is the same area 1300 at level 85.** `MapDeviceRecipes` (`read-in-build`):

| `_row` | `Id` | `RecipeItems` (`BaseItemTypes`) | `WorldArea` | `AreaLevel` | other |
|---|---|---|---|---|---|
| 47 | `CleansingFireMiniBossQuest` | `[4677]` | 1299 (Polaric Void) | 79 | `QuestFlag` 987, `AtlasNode` 150 |
| 48 | `CleansingFireMiniBoss` | `[4678]` | 1299 | 83 | `__col7`=1, `AtlasNode` 150 |
| 49 | `CleansingFireBossQuest` | `[4679]` | **1300** | **83** | `QuestFlag` 987, `AtlasNode` 152 |
| 50 | `CleansingFireBoss` | `[4680]` | **1300** | **84** | `__col7`=1, `AtlasNode` 152 |
| **60** | **`UberBossExarch`** | **`[4185,4185,4185,4185]`** | **1300** | **85** | **`Mods: [8721]`**, `AtlasNode` 152, `__col12`=328 |
| 21 | `UberSearingExarchVault` | `[3076]` | 286 (Archive Reliquary) | — | `AtlasNode` 140, `MicrotransactionPortalVariation` 27 |

Items (`read-in-build`, `BaseItemTypes`): 4679 `…/Primordial/QuestCleansingFireBossKey`,
4680 `…/Primordial/CurrencyCleansingFireBossKey`, **4185 `Metadata/Items/MapFragments/CurrencyUberBossKeyExarch`**
(`FlavourText` 2461 `UberBossKeyExarch_`), 3076 `…/UberSearingExarchVaultKey` = **"Archive Reliquary Key"**
(`FlavourText` 1184 `UberSearingExarchKey`).

`Mods[8721]` = `UberBossKeyImplicit`, `ModTypeKey` 13114, `Domain` 14, one stat 16366 at min=max **-70**
(stat name `not-established`: check §8 for the resolved list — 16366 is not among the ids this pass
resolved).

`AtlasNode[152]` `SearingExarchBoss`: `Area2 = 1300`, `RequiresSpecificItem = 1`, `MapDeviceLayout = 8`,
`Region = 3`, `Header` 10 (`MapNodeHeader[10]` `SearingExarch`), `Connections [109,137]`,
`Node_DDSFile = Art/2DItems/Currency/CleansingFireOrbRank5.dds`, `__col32` = 10, `__col30` = 1.3,
`AtlasNodeDefinition[198]` is the identical definition row.

**`UberSearingExarchVault` (286) is a reward vault, not the arena** (`read-in-build`):
`Name` "Archive Reliquary", level 87, `Bosses_MonsterVarietiesKeys = []`,
`Monsters_MonsterVarietiesKeys = []`, `ModsKeys = [7489]` (`MapNoExiles`),
`TopologiesKeys = [1905]` (`Topologies[1905].Id = "UberSearingExarchVault"`),
`EnvironmentsKey = 766` (`ClassicLeagueTreasury`, `Metadata/EnvironmentSettings/ClassicLeagueTreasury.env`),
`Tags = [61,221]` (`indoors_area`, `no_leaguestone`), `IsMapArea` 1, `IsUniqueMapArea` 1,
same `KaruiEndgameTown.dds` loading screen, `__col35/__col36` = 6000/2000.
Its payload is `UniqueChests` 33 `ForgottenReliquarySearingExarch` → `Chests` 533
`Metadata/Chests/Legacy/ForgottenReliquarySearingExarch` ("Relic Vault"), driven by
`Mods` 13986 `ChestDropReliquaryItemsSearingExarch`. **No boss row references 286.**

Adjacent rows for orientation (`read-in-build`): 1298 `MapWorldsPrimordialBoss1` "Seething Chyme" lvl 83
boss 9598 `The Infinite Hunger`; 1299 `MapWorldsPrimordialBoss2` "Polaric Void" lvl 83 boss 9585
`The Black Star`; 1301 `MapWorldsPrimordialBoss4` "Absence of Symmetry and Harmony" lvl 84 boss 9590
`The Eater of Worlds`; 1647 `HideoutArenaSearingExarch` "Searing Hideout" lvl 60 (topology 2253,
`EnvironmentsKey` 1021 `HideoutArenaSearingExarch`, `HelenaHideout.dds`, `IsMapArea` 0).
Note both pinnacle arenas share `ModsKeys [7490]`, `AreaTypeTags [63,68,69]`, `Tags [61,57,162,160,351]`
and `QuestState` 1911 — the two fights are data twins apart from topology, environment and boss row.

---

## 3. `MonsterTypes`, resistances, base stats

### 3.1 `MonsterTypes` 3114 — `AtlasInvadersCleansingBoss` (full row)

`read-in-build`, `MonsterTypes[3114]`:

| column | value |
|---|---|
| `Accuracy` | 100 |
| `IsPlayerMinion` | 0 |
| `Armour` | 0 |
| `Evasion` | 50 |
| `EnergyShield` | 50 |
| **`DamageSpread`** | **0** |
| **`Resistances`** | **36** → `MonsterResistances[36]` |
| `AltLife1` / `AltLife2` | 0 / 0 |
| `BaseDamageIgnoresAttackSpeed` | 0 |

These are **percent affinities, not raw ratings** (`inferred-from-caller`: `Armour` 0 / `Evasion` 50 /
`EnergyShield` 50 for a boss, `DamageSpread` 0 vs 20 for the fodder; the raw values live in
`DefaultMonsterStats`).

Family for comparison (`read-in-build`): 3089 `AtlasInvadersCleansingFodder1` (Acc 100, Arm 0, Eva 50,
ES 50, `DamageSpread` 20, Res 18, `BaseDamageIgnoresAttackSpeed` **1**), 3090 `…Fodder2` (Arm 50, Eva 0,
ES 0, spread 20, res 18, ignores-AS 1), 3091 `…Fodder2Uber` (identical to 3090), 3092 `…Fodder3`
(Arm 50, res **1**, spread 20), 3093 `…Fodder4` (Arm 0, res 1, spread 20), 3094 `…CleansingPhantasm`
(Arm 0, Eva 0, ES 0, spread 20, res 1), 1155 `Daemon` (`IsPlayerMinion` **1**, everything else 0).

### 3.2 `MonsterResistances` — the resolved band row

`read-in-build`, `MonsterResistances[36]` = **`MapBossSuper`**:

| | Fire | Cold | Lightning | Chaos |
|---|---|---|---|---|
| `*Normal` | 15 | 15 | 15 | 7 |
| `*Cruel` | 30 | 30 | 30 | 20 |
| `*Merciless` | **50** | **50** | **50** | **30** |

The minions resolve to `MonsterResistances[18]` = `Fire2` (Normal 20 fire / 0 others; Cruel 45; Merciless
75) for the Imp and Minotaur, and `[1]` = `Fire1` (Normal 0 everywhere; Cruel 20 fire; Merciless 40 fire)
for Golem, Wretch and Phantasm (`read-in-build`).
Which band ("Normal/Cruel/Merciless") the client picks for an area-level-84 unique map is
`not-established` here (no table column selects it; it is code/AI-side).

### 3.3 `DefaultMonsterStats` at DisplayLevel 84

`read-in-build`, `DefaultMonsterStats[83]` (`DisplayLevel` **84**):

| column | value |
|---|---|
| `Damage` | 821.72998046875 |
| `MonsterLife` | **16265** |
| `EnergyShield` | *(no such column — ES comes from `MonsterTypes.EnergyShield` × code)* |
| `Armour` | 99834 |
| `Evasion` | 8120 (`EvasiveEvasion` 12035) |
| `Accuracy` | 538 |
| `Experience` | 13250 |
| `MinionLife` / `MinionDamage` | 3074 / 696.9500122070312 |
| `AilmentThreshold` | 16265 |
| `MonsterPhysConversionMulti` | 300 |
| `Difficulty` | 3 |
| `AltLife1` / `AltLife2` | 16675 / 17679 |
| `AltDamage1` / `AltDamage2` | 821.72998046875 / 821.72998046875 |

Note: **`DefaultMonsterStats` has no `EnergyShield` column** in this decode (18 columns including `_row`,
listed in the JSON). Neighbouring levels for interpolation: 83 → `MonsterLife` 15319 / `Damage` 782.94;
85 → 17268 / 862.36; 87 → 19457 / 949.44 (`read-in-build`).
`MonsterVarieties[9588].AilmentThreshold` = **301** is *not* the 16265 of `DefaultMonsterStats`; the other
pinnacle bosses carry the same order of magnitude (9585 → 294, 9590 → 294, 9598 → 380,
`read-in-build`), so it is a per-boss ailement scalar whose unit is `not-established` (301 vs 16265 is a
factor ≈54, not a clean 100).

### 3.4 Life scaling actually wired to this fight

`read-in-build`:

- `AdditionalLifeScaling[8]` = `{IntId: 8, ID: "PrimordialBossLifeScalingPerLevel", DatFile:
  "Data/PrimordialBossLifeScalingPerLevel.dat"}` — this is the pointer table; the values are in
  `PrimordialBossLifeScalingPerLevel`:
  **level 79 → `MoreLife` 0; level 83 → 1550; level 84 → 4500; level 85 → 4500** (4 rows total).
  `not-established`: which column of `MonsterVarieties` (or of the area) selects this scaling table — no
  named column points at `AdditionalLifeScaling`.
- `AtlasUberMonsterLifeScalingPerLevel` (100 rows) at `Level` 83–87 = **`MoreLife` 275** (140 for levels
  1–68, then +9 per level to 275 and flat from 83). Its selector is likewise unnamed.
- `PrimordialBossLifeScalingPerLevel` only has rows for 79/83/84/85, so the level-85 Uber entry (§2.2)
  reuses the level-84 value.

---

## 4. The granted-effect kit (core of this note)

### 4.1 Reference status — there are **no orphans**

Scan (`read-in-build`): for every `GrantedEffects` row whose `Id` contains `Cleansing` or `Exarch`
(20 rows) I resolved the full set of `MonsterVarieties.GrantedEffectsKeys` referrers. **All 20 have at
least one referrer.** The 16 GEs on the boss row are referenced by **both** 9588 and 9589.

| GE `_row` | `Id` | referenced by |
|---|---|---|
| 3628 | `SSMUberExarchMinotaur` | 9588, 9589 |
| 4563 | `MMSCleansingBossBugBarrage` | 9588, 9589 |
| 7372 | `GACleansingBossDashSlash` | 9588, 9589 |
| 7396 | `GSCleansingBossLanternExplosion` | 9588, 9589 |
| 7397 | `GSCleansingBossLanternExplosionUber` | 9588, 9589 |
| 8250 | `EASCleansingBossBugBarrage` | 9588, 9589 |
| 8251 | `EASCleansingBossMurderLantern` | 9588, 9589 |
| 10553 | `DTTCleansingBossDashSlash` | 9588, 9589 |
| 12177–12181 | `CleansingFireWall` 1–5 | 9588, 9589 |
| 12182 | `SummonMovingFlameWall` | 9588, 9589 |
| 12183 | `PushMovingFlameWall` | 9588, 9589 |
| 12188 | `GSCleansingPhantasmExplode` | 9556 |
| 12189 | `GSCleansingPhantasmPossessedNova` | 9556 |
| 12190 | `GTCleansingPhantasmPossessedNova` | 9556 |
| 4561 | `MMSAtlasInvadersCleansingFodder1` | 9546, 9547 |
| 7378 | `GAAtlasInvadersCleansingFodder2Slam` | 9548, 9549, 9550 |
| 7384 | `GAAtlasInvadersCleansingFodder2SlamBig` | 9548, 9549 |
| 7385 | `GAAtlasInvadersCleansingFodder2SlamBigUber` | 9550 |
| 422 | `MeleeAtAnimationSpeedFireUnique` | 13 rows incl. 9550, 9588, 9589 |

**Contrast with the Eater:** there is no pool of un-referenced `Cleansing*` GEs to recover. The `Searing`
matches that are *not* this family are the **Searing Bond** totem skills (2597–2609, 5188); of those,
2597 `SearingBond`, 2598 `SearingBondAltX`, 2599 `SearingBondAltY`, 2600 `SearingBondRoyale` and 5188
`RunicCircleSearingBond` are unreferenced by any `MonsterVarieties`, and belong to the Searing-Bond family,
**not** to the Exarch (`read-in-build` for both facts) — do not fold them in.

### 4.2 The 16 GEs on the boss row — every field the lead asked for

All `read-in-build`. `GrantedEffects[g]` columns: `CastTime` (ms), `ActiveSkill` (**row index** into
`ActiveSkills`), `Animation` (**row index** into `Animation`), `StatSet1` (row index into
`GrantedEffectStatSets`), `SkillID` (**id** in the geometry id-space, §7). `HASH32` is **0 for all 16** —
the boss skills have no gem-style hash. `IsSupport` 0, `AllowedActiveSkillTypes` `[]`,
`AddedActiveSkillTypes` `[]`, `RegularVariant` `None` for all 16.

| GE | `Id` | `CastTime` | `ActiveSkill` → Id | `ActionType` → Id | `HASH16` | `Animation` | `StatSet1` | `BaseEff.` | `SkillID` |
|---|---|---|---|---|---|---|---|---|---|
| 422 | `MeleeAtAnimationSpeedFireUnique` | 1000 | 108 `melee` | 47 `Melee` | **45448** | — | 435 | 0.0 | 0 |
| 8250 | `EASCleansingBossBugBarrage` | 4000 | 1130 `empty_action_spell` | 732 `EmptyActionSpell` | **18594** | 24 `SpellProjectileFire` | 8242 | 1.0 | 0 |
| 8251 | `EASCleansingBossMurderLantern` | 6000 | 1130 `empty_action_spell` | 732 `EmptyActionSpell` | **18594** | 32 `SpellAreaOfEffectFire` | 8243 | 1.0 | 0 |
| 10553 | `DTTCleansingBossDashSlash` | 1333 | 1477 `dash_to_target` | 975 `DashToTarget` | **9978** | 86 `DodgeForward` | 10513 | 1.0 | 0 |
| 12177 | `CleansingFireWall` | 2200 | 1788 `cleansing_fire_wall` | 1148 `CleansingFireWall` | **56418** | — | 12126 | **4.0** | 0 |
| 12178 | `CleansingFireWall2` | 2200 | 1788 | 1148 | 56418 | — | 12127 | 4.0 | 0 |
| 12179 | `CleansingFireWall3` | 2200 | 1788 | 1148 | 56418 | — | 12128 | 4.0 | 0 |
| 12180 | `CleansingFireWall4` | 2200 | 1788 | 1148 | 56418 | — | 12129 | 4.0 | 0 |
| 12181 | `CleansingFireWall5` | 2200 | 1788 | 1148 | 56418 | — | 12130 | 4.0 | 0 |
| 12182 | `SummonMovingFlameWall` | 2500 | 1789 `summon_moving_flame_wall` | 1149 `SummonMovingFlameWall` | **8899** | 28 `SpellProjectileUpwardFire` | 12131 | **2.6** | 0 |
| 12183 | `PushMovingFlameWall` | 2000 | 1790 `push_moving_flame_wall` | 1150 `PushMovingFlameWall` | **57221** | 29 `SpellProjectileUpwardCold` | 12132 | 1.0 | 0 |
| 4563 | `MMSCleansingBossBugBarrage` | 1000 | 536 `monster_mortar` | 312 `MonsterMortar` | **35572** | — | 4572 | **2.33** | **198** |
| 7396 | `GSCleansingBossLanternExplosion` | 1000 | 1242 `geometry_spell` | 807 `GeometrySpell` | **52470** | — | 7401 | **5.6** | **939** |
| 7397 | `GSCleansingBossLanternExplosionUber` | 1000 | 1242 `geometry_spell` | 807 | 52470 | — | 7402 | 5.6 | **949** |
| 7372 | `GACleansingBossDashSlash` | 1000 | 1241 `geometry_attack` | 806 `GeometryAttack` | **55741** | — | 7377 | 1.0 | **916** |
| 3628 | `SSMUberExarchMinotaur` | 1000 | 500 `summon_specific_monsters_on_target` | 292 `SummonSpecificMonsters` | **50489** | — | 3637 | 1.0 | 0 |

### 4.3 The full constant-stat list per stat set (the real mechanics)

All `read-in-build`: `GrantedEffectStatSets[s].{ImplicitStats, ConstantStats, ConstantStatsValues,
BaseEffectiveness, IncrementalEffectiveness}`, stat ids resolved through `Stats.Id`.
"IMM" = implicit, "CST" = constant (with its value at the same index in `ConstantStatsValues`).

**422 / set 435 `MeleeAtAnimationSpeedFireUnique`** — BaseEff 0.0, Incremental 0.0
- IMM `[851 skill_can_fire_arrows, 852 skill_can_fire_wand_projectiles, 12730 action_attack_or_cast_time_uses_animation_length, 4655 projectile_uses_contact_position, 7213 use_scaled_contact_offset]`
- CST `1105 skill_physical_damage_%_to_convert_to_fire` = **75**

**8250 / set 8242 `EASCleansingBossBugBarrage`** — BaseEff 1.0
- IMM `[12730 action_attack_or_cast_time_uses_animation_length]`; no constants.

**8251 / set 8243 `EASCleansingBossMurderLantern`** — BaseEff 1.0
- IMM `[12730 …]`; no constants. *(a pure "empty action" — the damage is not here, see 4563/7396)*

**10553 / set 10513 `DTTCleansingBossDashSlash`** — BaseEff 1.0
- no implicits
- CST `6625 walk_emerge_extra_distance` = **10**; `11818 leap_slam_minimum_distance` = **60**;
  `662 spell_maximum_action_distance_+%` = **-50**

**12177–12181 / sets 12126–12130 `CleansingFireWall` 1–5** — BaseEff **4.0**, Incremental 0.05175
- IMM (all five): `501 base_is_projectile`, `197 always_ignite`,
  **`18750 cannot_be_blocked_or_dodged_or_suppressed`**, **`22890 apply_gauntlet_ruin_on_hit`**
- CST (order: 15709, 2320, 6275, 15710, 15711, 6226, 6227):

  | set | `cleansing_fire_delay_between_spawns_ms` | `base_spell_repeat_count` | `number_of_projectiles_override` | `cleansing_fire_projectile_move_delay_ms` | `cleansing_fire_maven_projectiles_to_destroy` | `trigger_spawners_time_between_min_ms` | `…_max_ms` |
  |---|---|---|---|---|---|---|---|
  | 12126 `CleansingFireWall` | **2500** | **8** | 20 | 2000 | **6** | 500 | 1500 |
  | 12127 `…2` | 1500 | 12 | 20 | 2000 | 7 | 500 | 1500 |
  | 12128 `…3` | 1000 | 16 | 20 | 2000 | 8 | 500 | 1500 |
  | 12129 `…4` | 900 | 17 | 20 | 2000 | 9 | 500 | 1500 |
  | 12130 `…5` | **800** | **18** | 20 | 2000 | **10** | 500 | 1500 |

**12182 / set 12131 `SummonMovingFlameWall`** — BaseEff **2.6**, Incremental 0.0475
- IMM `[620 is_area_damage]`; no constants.

**12183 / set 12132 `PushMovingFlameWall`** — BaseEff 1.0; no implicits, no constants.

**4563 / set 4572 `MMSCleansingBossBugBarrage`** — BaseEff **2.33**, Incremental 0.035
- IMM `[620 is_area_damage, 501 base_is_projectile, 4655 projectile_uses_contact_position, 7213 use_scaled_contact_offset]`
- CST `1105 skill_physical_damage_%_to_convert_to_fire` = **75**; `613 base_chance_to_ignite_%` = **20**

**4561 / set 4571 `MMSAtlasInvadersCleansingFodder1`** — BaseEff **3.5**, Incremental 0.044
- IMM as 4572
- CST `662 spell_maximum_action_distance_+%` = **-60**; `174 number_of_chains` = **1**

**7372 / set 7377 `GACleansingBossDashSlash`** — BaseEff 1.0
- IMM `[620 is_area_damage]`; CST `1105 phys→fire` = **50**

**7378 / set 7383 `GAAtlasInvadersCleansingFodder2Slam`** — BaseEff 1.0
- IMM `[620]`; CST `1105` = **75**

**7384 / set 7389 `GA…SlamBig`** — BaseEff 1.0; IMM `[620]`; CST `1105` = **75** (identical to 7383)

**7385 / set 7390 `GA…SlamBigUber`** — BaseEff 1.0
- IMM `[620 is_area_damage, 686 global_always_hit, 18750 cannot_be_blocked_or_dodged_or_suppressed]`
- CST `1105` = **75**; `595 base_reduce_enemy_fire_resistance_%` = **15**;
  `5869 active_skill_area_of_effect_radius_+%_final` = **100**

**7396 / set 7401 `GSCleansingBossLanternExplosion`** — BaseEff **5.6**, Incremental 0.0625
- IMM `[620 is_area_damage, 18750 cannot_be_blocked_or_dodged_or_suppressed]`
- CST `3027 voll_slam_damage_+%_final_at_centre` = **300**;
  `2748 monster_penalty_against_minions_damage_+%_final_vs_player_minions` = **-75**

**7397 / set 7402 `GSCleansingBossLanternExplosionUber`** — BaseEff 5.6
- IMM as 7401
- CST `3027` = **300**; `2748` = **-75**; **`358 base_skill_effect_duration` = 10000** ← *the only stat
  difference between normal and Uber in this pair* (plus the geometry row's buff, §7.2)

**3628 / set 3637 `SSMUberExarchMinotaur`** — BaseEff 1.0
- IMM `[2510 summoned_monsters_are_minions, 889 monster_no_drops_or_experience, 2547 minion_dies_when_parent_dies, 4961 minion_dies_when_parent_deleted]`
- CST `2201 number_of_monsters_to_summon` = **1**; `885 alternate_minion` = **610** (the
  `SummonedSpecificMonsters` row Id — see §7.4)

**12188 / set 12137 `GSCleansingPhantasmExplode`** — BaseEff **3.45**, Incremental 0.045
- IMM `[620 is_area_damage, 197 always_ignite]`; CST `7945 active_skill_ignite_damage_+%_final` = **150**

**12189 / set 12138 `GSCleansingPhantasmPossessedNova`** — BaseEff **1.45**, Incremental 0.055
- IMM `[620]`; no constants.

**12190 / set 12139 `GTCleansingPhantasmPossessedNova`** — BaseEff 1.0; nothing at all
(no implicits, no constants) — a pure dispatch to the `GeometryTrigger` row.

**12191 / set 12140 `CGEConsumePhantasmShockGround`** (Eater-side neighbour, listed for completeness)
— BaseEff 1.0; CST `14134 ground_vortex_lightning_art_variation` = 2,
`5869 aoe_radius_+%_final` = **-50**, `358 base_skill_effect_duration` = **5000**.

### 4.4 `GrantedEffectsPerLevel` — cooldowns and level gates

All `read-in-build`, `GrantedEffectsPerLevel` (`CooldownBypassType` **4** and `CostMultiplier` 100
everywhere; `CostAmounts`/`CostTypes`/`StoredUses`/`VaalSouls` empty):

| GE | levels (`PlayerLevelReq`) | `Cooldown` (ms) | `CooldownGroup` | other |
|---|---|---|---|---|
| 422 | 1, 19, 20, **84** | none | 36 | `AttackSpeedMultiplier` **-25** on all four |
| 8250 | 1 (req 0) | **10000** | 2 | |
| 8251 | 1 (req 0) | **22000** | 3 | |
| 10553 | 1 (req 0) | **3000** | 36 | |
| 12177 | 1 (req **83**) | **75000** | **2** | |
| 12178 | 1 (req 83) | 75000 | **3** | |
| 12179 | 1 (req 83) | 75000 | **4** | |
| 12180 | 1 (req 83) | 75000 | **5** | |
| 12181 | 1 (req 83) | 75000 | **6** | |
| 12182 | 1 (req 1), **2 (req 85)** | 15000 | 36 | |
| 12183 | 1 (req 1) | **1000** | 36 | |
| 4563 | 1, 19, 20, **84**, **85** | none | 36 | |
| 7396 | 1 (req 1) | none | 36 | |
| 7397 | 1 (req 1) | none | 36 | |
| 7372 | 1 (req 0) | none | 36 | |
| 3628 | 1 (req 1) | none | 36 | |

Two things fall out of this table (`inferred-from-caller`, but strong):
- The five `CleansingFireWall` variants sit on **five distinct cooldown groups (2–6), each at a 75 s
  cooldown**: the boss can run five independent fire-wall patterns, not five copies of one.
- `PlayerLevelReq` **85** exists on `SummonMovingFlameWall` level 2 and on `MMSCleansingBossBugBarrage`
  level 2 and level 5 of `4563` — exactly the level the Uber recipe (§2.2) enters the area at. So the
  normal fight (84) and the Uber fight (85) pull **different rows of the same GEs**.

### 4.5 `GrantedEffectStatSetsPerLevel` — the resolved numeric values

All `read-in-build`; `BaseMultiplier`/`DamageEffectiveness` are 0 except where noted. `FloatStats` are
stat ids, `FloatStatsValues` the interpolation width, `BaseResolvedValues` the numbers:

| set | GE | `GemLevel` / req | `BaseResolvedValues` | `FloatStats` (resolved) | `FloatStatsValues` |
|---|---|---|---|---|---|
| 12126–12130 | `CleansingFireWall` 1–5 | 1 / 83 | `[6700, 10049]` | 1476 `spell_minimum_base_fire_damage`, 1477 `spell_maximum_base_fire_damage` | 0.8 / 1.2 |
| 12131 | `SummonMovingFlameWall` | 1 / 1 | `[8, 12]` | 1476, 1477 | 0.8 / 1.2 |
| 12131 | `SummonMovingFlameWall` | **2 / 85** | **`[8755, 13133]`** | 1476, 1477 | **2 / 3** |
| 12132 | `PushMovingFlameWall` | 1 / 1 | — | — | — |
| 4572 | `MMSCleansingBossBugBarrage` | 1 / 1 | `[7, 11]` | 1474 `spell_minimum_base_physical_damage`, 1475 `spell_maximum_base_physical_damage` | 0.8 / 1.2 |
| 4572 | `MMSCleansingBossBugBarrage` | **2 / 85** | **`[1145, 1717]`** | 1474, 1475 | 0.8 / 1.2 |
| 7401 / 7402 | `GS…LanternExplosion` / `…Uber` | 1 / 1 | `[17, 26]` | 1476, 1477 | 0.8 / 1.2 |
| 7377 | `GACleansingBossDashSlash` | 1 / 0 | — | — | — (`BaseMultiplier` **-625**) |
| 435 | `MeleeAtAnimationSpeedFireUnique` | 1 / 1 | — | — | — (`BaseMultiplier` **-2500**) |
| 8242, 8243, 10513, 3637 | EAS / DTT / SSM | 1 | — | — | — |
| 12137 | `GSCleansingPhantasmExplode` | 1 / 0 | — | — | — |
| 12138, 12139 | phantasm nova | 1 / 0 | — | — | — |

**Honesty flag.** Taken literally, the level-1 rows say the boss's mortar barrage deals 7–11 physical
base and its flame wall 8–12 fire base at area level 84, while the level-85 rows say 1145–1717 and
8755–13133. Those two readings cannot both be the in-game damage. Either (a) the client picks the
highest `PlayerLevelReq ≤ area level` (then normal = the tiny rows, which is implausible), or (b) for
monster skills these resolved values are scaled by the monster's own damage stat / `BaseEffectiveness`
and the small numbers are placeholders. **`not-established`** — this needs the code path that resolves
monster skill damage (the code agent's side), not more table reading. What *is* `read-in-build` and safe to
use: the row values above, `BaseEffectiveness` per set (§4.3), and the level gates.

---

## 5. Normal vs Uber — what the data actually says

- One monster row pair (9588 / 9589) that differs **only** in `ModsKeys` (+4121 `MonsterGauntletRuinEnabled`)
  and `HASH16` (`read-in-build`, §1.2).
- One arena (1300), entered at **84** for the normal fight and **85** for `UberBossExarch`
  (`MapDeviceRecipes` 50 vs 60, `read-in-build`, §2.2).
- **Both** rows carry **both** the normal and the Uber GE variants (`7396` *and* `7397`; `7378`/`7384`
  *and* `7385`; all five `CleansingFireWall` sets) — so variant selection is not encoded in the monster
  row. `inferred-from-caller`: it is chosen at cast time from the area level / gauntlet flag. There is no
  column anywhere in `MonsterVarieties` that names a variant choice (`not-established` which code decides).
- Uber-only *content* that is nonetheless present on the normal row: `7397` (`GSCleansingBossLanternExplosionUber`
  + `base_skill_effect_duration` 10000), `7385` (`…SlamBigUber`, `global_always_hit` + `-15%` enemy fire
  res + `+100%` final AoE radius), `3628` (`SSMUberExarchMinotaur`, summons the `…Fodder2Uber` Minotaur with
  `DamageMultiplier` 400 / `LifeMultiplier` 800).
- The Ruin mechanic is *data-visible* on the normal row too: `CleansingFireWall` sets 12126–12130 all carry
  the implicit **`apply_gauntlet_ruin_on_hit`**, and `Mods[4121]` only *enables* the gauntlet ruin counter.

---

## 6. `ActiveSkills` and `ActionTypes` — the bridge to code

### 6.1 `ActiveSkills` rows reached by the kit

`read-in-build`, `ActiveSkills` (only non-empty columns shown; `__col18`=1, `IsGem`=1, `SkillMine`=8,
`SkillTotemId`=22, `HideOnWebsite`=1, `IsManuallyCasted`=1, `__col28`=1 on every row):

| `_row` | `Id` | `ActionType` | `ActiveSkillTargetTypes` | `ActiveSkillTypes` | `StatContextFlags` |
|---|---|---|---|---|---|
| 108 | `melee` ("Default Attack") | 47 | `[1,2]` | `[0,40,57,2,20,23,19,56]` | `[2,18,29,10,11,16,17,19,26,28,14,15,35]` |
| 500 | `summon_specific_monsters_on_target` | 292 | `[1,2]` | `[1,21,31]` | — |
| 536 | `monster_mortar` | 312 | `[2,1]` | `[2,56,1,6,7,13,14,15,21,31,71]` | `[3,18,29,10,11,16,17,19,26,27,12,13]` |
| 815 | `monster_cast_ground_effect` | 470 | `[4]` | `[1,7,6,31,8,71]` | `[16,10,11,17]` |
| 1130 | `empty_action_spell` | 732 | `[4,2,1]` | `[1]` | — |
| 1241 | `geometry_attack` | 806 | `[2,1,4]` | `[31,0]` | `[2,18,29,10,11,16,17,19,26,28,14,15,35,4]` |
| 1242 | `geometry_spell` | 807 | `[2,1,4]` | `[1,31]` | `[3,18,29,10,11,16,17,19,26,27,12,13,4]` |
| 1449 | `geometry_trigger` | 959 | `[2,1,4]` | `[31,1]` | — |
| 1477 | `dash_to_target` | 975 | `[1,2]` | `[1,33]` | — |
| 1788 | `cleansing_fire_wall` | 1148 | *(empty)* | `[1]` | `[3,18,29,10,11,16,17,19,26,27,12,13]` |
| 1789 | `summon_moving_flame_wall` | 1149 | `[1,2]` | `[1,6,28,7]` | `[3,18,29,10,11,16,17,19,26,27,12,13]` |
| 1790 | `push_moving_flame_wall` | 1150 | `[1,2]` | `[1]` | — |

No `ActiveSkills` row has a `GrantedEffect` string equal to any of these GE ids (`read-in-build`): for
this family the link is the other way round — `GrantedEffects.ActiveSkill` is the row index, as used above.

### 6.2 `ActionTypes` — the `HASH16` the code agent needs

`read-in-build`, `ActionTypes` (`__col2` = 1 and `__col3` = 0 on all of them):

| `_row` | `Id` | **`HASH16`** | reached by |
|---|---|---|---|
| 47 | `Melee` | **45448** | GE 422 |
| 292 | `SummonSpecificMonsters` | **50489** | GE 3628 |
| 312 | `MonsterMortar` | **35572** | GE 4563, 4561 |
| 470 | `CastGroundEffect` | **19462** | `ActiveSkills` 815 — **no GE on the boss row uses 815** |
| 732 | `EmptyActionSpell` | **18594** | GE 8250, 8251 |
| 806 | `GeometryAttack` | **55741** | GE 7372, 7378, 7384, 7385 |
| 807 | `GeometrySpell` | **52470** | GE 7396, 7397, 12188, 12189 |
| 959 | `GeometryTrigger` | **10221** | GE 12190 |
| 975 | `DashToTarget` | **9978** | GE 10553 |
| 1148 | `CleansingFireWall` | **56418** | GE 12177–12181 |
| 1149 | `SummonMovingFlameWall` | **8899** | GE 12182 |
| 1150 | `PushMovingFlameWall` | **57221** | GE 12183 |

`1148/1149/1150` are **bespoke action classes invented for this boss**: `SELECT GrantedEffects._row, Id
FROM GrantedEffects WHERE ActiveSkill = 1788` returns exactly 12177–12181, `…= 1789` returns exactly 12182,
`…= 1790` returns exactly 12183 (`read-in-build`). So inside the client tables these three action classes
have **no other user at all**. Whatever the server sends for the flame wall, the client is expected to run
`CleansingFireWall`, `SummonMovingFlameWall` and `PushMovingFlameWall` — three separate classes.

---

## 7. Geometry

### 7.1 How `GrantedEffects.SkillID` resolves — and what is missing

`read-in-build` + one `inferred-from-caller` step:

- `SkillID` is **not** a `_row`; it is a value of `GeometryAttack.Id`, a dense id column with 1360 unique
  values. Verified by exact match for GE 7372 (`SkillID` 916 → `GeometryAttack._row` **893**),
  7378 (922 → 899), 7384/7385 (927 → **904**, *the same row for both*), 4563 (198 → 198),
  4561 (197 → 197), 7396 (939 → 916), 7397 (949 → 926), 12188 (937 → 914), 12189 (938 → 915).
- **There is no `GeometrySpell` table in this decode.** The `Geometry*` tables that exist are
  `GeometryAttack` (1360), `GeometryTrigger` (490), `GeometryProjectiles` (112), `GeometryChannel` (35),
  plus `SpawnObject` (151) and `SingleGroundLaser` (13). So the `GS*` (geometry_spell) skills resolve into
  `GeometryAttack` by id; whether the decode merged a `GeometrySpell` table into `GeometryAttack` is
  `not-established`.
- `GeometryTrigger` uses the **same id space**: GE 12190 (`GTCleansingPhantasmPossessedNova`,
  `ActionType` 959 `GeometryTrigger`, `SkillID` **320**) → `GeometryTrigger` `_row` **293**, whose `Id` is
  **320** and whose `GrantedEffect` column is **12189**. So one geometry row is shared by the
  `GS` cast and the `GT` trigger of the possessed nova, and `GeometryTrigger.GrantedEffect` is the only
  named backlink from geometry to a GE anywhere in this family.

### 7.2 `GeometryAttack` rows for this boss (every column, named vs unnamed)

All `read-in-build`. Named columns: `_row`, `Id`, `Animation` (list of `MiscAnimated`/animation ids),
`HitEffect`, `BuffDefinition`, `BuffValues`, `BuffVisual`, `GeometryChannel`, `ExecuteGeal`,
`GroundEffect`, `MonsterVariety`. **Everything else is `__colN`.**

| GE → GA `_row` (`Id`) | `Animation` | `HitEffect` | `BuffDefinition` / `BuffValues` | populated `__colN` |
|---|---|---|---|---|
| 7372 → **893** (916) | `[]` | `[]` | — | `__col3` 300, `__col4` 3, `__col5` 3, `__col6` 45, `__col7` 20, `__col8` 1, `__col9` 6, `__col10` 2, `__col11` 100, `__col12` 1, `__col15` 1, `__col17` 4, `__col19` 1, `__col21` 1, `__col24` 7, `__col26` 40, `__col30/31/32` 1, `__col37` 1, `__col52` 1 |
| 7378 → **899** (922) | `[6337]` (`AtlasInvadersCleansingFodder2RageSlam`) | `[]` | — | `__col4` 1, `__col5` 3, `__col6` 7, `__col8` 1, `__col9` 13, `__col10` 13, `__col12` 1, `__col15` 1, `__col17` 7, `__col19` 1, `__col21` 1, `__col24` 7, `__col30/31/32` 1, `__col37` 1, `__col52` 1 |
| 7384 **and 7385** → **904** (927) | `[6360]` (`…RageSlamBig`) | `[]` | — | as 899 but `__col6` **16** |
| 4563 → **198** (198) | `[2879]` | `[]` | — | `__col4` 4, `__col5` 3, `__col6` 20, `__col7` 10, `__col8` 1, `__col9` 6, `__col10` 2, `__col11` 100, `__col12` 1, `__col15` 1, `__col17` 4, `__col19` 1, **`__col23` 180**, `__col24` 7, `__col30/31/32` 1, `__col37` 1, `__col52` 1 |
| 4561 → **197** (197) | `[2879]` | `[]` | — | identical to 198 |
| 7396 → **916** (939) | `[6415]` | `[]` | — | `__col4` 1, `__col5` 2, `__col6` **83**, `__col8` 1, `__col9` 13, `__col10` 13, `__col12` 1, `__col15` 1, `__col17` 7, `__col19` 1, `__col21` 1, `__col24` 7, `__col30/31/32` 1, `__col37` 1, `__col52` 1 |
| **7397 → 926 (949)** | `[6415]` | `[]` | **2063 `cleansing_fire_snake_secondary_debuff`, `BuffValues` `[-50,-50]`** | same shape as 916; **`BuffDefinition`/`BuffValues` populated on the Uber row only** |
| 12188 → **914** (937) | `[6398]` (`CleansingFirePhantasmFireballExplosion`) | `[]` | — | `__col4` 1, `__col5` 2, `__col6` 18, `__col8` 1, `__col9` 13, `__col10` 13, `__col12` 1, `__col15` 1, `__col17` 7, `__col19` 1, `__col24` 7, `__col30/31/32` 1, `__col37` 1, `__col52` 1 |
| 12189 → **915** (938) | `[6399]` (`CleansingFirePhantasmFirewave`) | `[]` | — | `__col3` **1400**, `__col4` 2, `__col5` 2, `__col6` 74, `__col8` 1, `__col9` 4, `__col10` 2, `__col12` 1, `__col15` 1, `__col17` 4, `__col19` 1, **`__col23` 30**, `__col24` 7, **`__col26` 100**, `__col30/31/32` 1, `__col37` 1, `__col52` 1 |

`6973` **The honest part:** none of the geometric numbers above can be named. `__col3` (300 on the dash,
1400 on the nova), `__col6` (45/7/16/20/83/18/74), `__col7`, `__col23` (180/30), `__col26` (40/100),
`__col11` (100) are all **`not-established`**. Their *shape* is consistent with the classic
GeometryAttack layout (range / angle / hit-radius / duration group), but this decode names none of them and
I will not guess. (Update 2026-12-22: `__col6` is established as the circle radius in cells — other game modules read it as the hit radius (`AukunaLightningLine`, `ExpeditionEgg`, `HarvestLanternSporeBlast`), and `league-encounters.md` verified it live on `GeometryAttack` 425 (`__col6` 12 vs hit at 10.0/12.4 and misses from 16.0). So the lantern rows 916/926 have radius **83 cells**; 13 came from the generic `__col9/__col10` default pair.) What the decode *does* give us is: the exact row (`_row` + `Id`), the animation id list,
the hit effect list (empty), the `BuffDefinition`+`BuffValues` pair (only on the Uber lantern row), and
`GeometryChannel`/`GroundEffect`/`ExecuteGeal`/`MonsterVariety` — all of which are **empty/`None`** on
every row above (`read-in-build`).

### 7.3 `GeometryTrigger` — the possessed nova

`read-in-build`, `GeometryTrigger` `_row` 293: `{Id: 320, GrantedEffect: 12189, __col3: 6, __col5: 1,
__col6: 2, __col7: 18, __col11: 9, __col13: 2, __col14: 4, __col15: 1, __col19: 1, __col23: 1,
__col27: 1}`; `GroundMarker`, `MiscAnimated`, `Stats`, `StatValues` all empty. Geometry numbers
**`not-established`**.

### 7.4 `SummonedSpecificMonsters` — only one row in the family

`read-in-build`, `_row` 593: `{Id: 610, MonsterVarietiesKey: **9550**, GameObjectRegisterKey: 147,
SummonEffect: (empty), __col4: 1, __col5: 1, __col14: "minotaur", __col16: 1}`.
The stat set 3637 constant **`alternate_minion` = 610** matches this row's **`Id`**, so the summon is
linked *from the GE stat*, not from a column on the SSM row (`read-in-build` for the value, and the
600-vs-610 correspondence is `inferred-from-caller`: `alternate_minion` = the SSM `Id`). This is the
strongest available evidence that `3628 SSMUberExarchMinotaur` is the boss's minion-summon ability and
that its minion is the **Uber Minotaur (9550)**, not 9548.
`GameObjectRegisterKey` 147 / `__col14` `"minotaur"` are unnamed-purpose (`not-established`).

### 7.5 `SpawnObject`, `SingleGroundLaser`, `GeometryProjectiles`, `GeometryChannel` — what references what

- `SpawnObject` (151 rows): **no row references any Cleansing/Exarch id** — its `Id` column is numeric and
  `MiscObjects` is the only named link. Every one of its 15 columns except `_row`, `Id`, `MiscObjects` is
  `__colN`. `not-established` whether any of this boss's effects spawn objects (`MiscObjects` 598
  `CleansingFireArenaOriginMarker`, 612 `CleansingFireCell` exist as *objects* but no `SpawnObject` row
  in the decode points at them).
- `SingleGroundLaser` (13 rows, *all* of them): `{_row, Id (numeric), MiscBeams, MiscAnimated, __col3,
  __col4 (a bone/joint name string: `root`, `R_Weapon`, `mouth_fx_mid`, `facelaser`, `aux_lantern`,
  `aux_laser`, `death_beam`, `stone_jntBnd`, `laser_start`), __col5..__col15}`. **No row references
  `MiscBeams[505] CleansingBossMavenZap`** — that beam exists as a `MiscBeams` row
  (`{Id: "CleansingBossMavenZap", MiscAnimated: 6414, __col2: 1500.0, __col4: 4}`; `__col2` is unnamed,
  so "1500 = length" is **`not-established`**) but nothing in the decoded tables binds it to the boss's
  skills. `not-established`.
- `GeometryProjectiles` (112 rows): **no row references `Projectiles` 1190/1191/1192/1195**. The named
  columns are `Id`, `Projectile`, `GeometryChannel`; the rest are `__colN`.
- `MonsterProjectileSpell` (294) / `MonsterProjectileAttack` (197) also reference **none** of
  1190/1191/1192/1195 (`read-in-build`), so the mortar projectile of `4563`/`4561` is wired through a
  column the decode does not name. `not-established`.
- `GeometryChannel` (35 rows): none reachable from this family; `GeometryAttack.GeometryChannel` is `None`
  on all nine rows above.

### 7.6 The projectile that *is* named

`read-in-build`, `Projectiles`:

| `_row` | `Id` | `ProjectileSpeed` | `CollisionRadius` / `CollisionCandidateRadius` | notes |
|---|---|---|---|---|
| 1195 | `Metadata/Projectiles/CleansingFireWall` | **400** | 4 / 5 | `InheritsFrom` `Projectile`; `AOFiles` `…/CleansingFire/ao/maven_orb.ao`, `maven_orb_01.ao`, `maven_orb_02.ao`; `LoopAnimationIds ["idle"]`; `FizzleAnimationNames ["end"]`; `__col10` 5 |
| 1192 | `Metadata/Projectiles/CleansingBossBugBomb` | **750** | 2 / 2 | `InheritsFrom` `ProjectileMortar`; `UseTargetLocation` 1; ten `bug_proj_0N.ao` art variations; `MiscEffectPackArtVariation` 1 |
| 1190 | `Metadata/Projectiles/CleansingFodder1Mortar` | 750 | 2 / 2 | `ProjectileMortar`, `UseTargetLocation` 1, `fodder1_mortar.ao` |
| 1191 | `Metadata/Projectiles/CleansingFodder1SanctumMortar` | 750 | 2 / 2 | Sanctum-reskin of 1190 (`harpy_mortar.ao`) |

`maven_orb.ao` + the stat `cleansing_fire_maven_projectiles_to_destroy` are the same mechanic seen from
two sides: the fire wall's orbs are "Maven orbs" that projectiles can destroy.

Also `read-in-build` (`MiscAnimated`, `EffectCategory` 4 on all):
6289 `AtlasInvadersCleansingFodder1MortarImpact` (`__col4` 125), 6321 `CleansingBossBugBombImpact` (200),
6322 `CleansingBossDashSlash` (AO `League_Heist/cultist/skeleton_cleave.ao`, 200),
6325 `AtlasInvadersCleansingFodder1MortarBounce` (75), 6337 `…Fodder2RageSlam` (80),
6353 `CleansingFireMovingFlameWall` (`…/CleansingFire/ao/flame_wall.ao`, 100),
6360 `…Fodder2RageSlamBig` (250), 6397 `CleansingFirePhantasmFireball` (`League_Archnemesis/Phantasm/fireball.ao`),
6398 `…FireballExplosion` (200), 6399 `…Firewave`, 6414 (the beam's animated, referenced by `MiscBeams` 505).
`__col4` here is unnamed — do not read it as damage.

Two more environments/objects worth recording (`read-in-build`): `Environments` 1335 `CleansingBossLantern`
(the lantern's own environment) and `MiscObjects` 598 `CleansingFireArenaOriginMarker`,
612 `CleansingFireCell`, 616 `InfluenceAltarCleansingFire`.

---

## 8. The six `Mods` on the boss, plus the area mods

All `read-in-build`, `Mods[...]` with `ModType[ModTypeKey].Stats` resolved and stat ids → `Stats.Id`:

| `Mods` `_row` | `Id` | `ModTypeKey` → `ModType.Name` | stats (min/max) | what it does |
|---|---|---|---|---|
| **4134** | `MonsterMapBoss` | 930 `MonsterMapBoss` (`Stats [9,11,10]`) | `StatsKey1` 9 `monster_slain_experience_+%` **100/100** · `StatsKey2` 11 `monster_dropped_item_quantity_+%` **0/0** · `StatsKey3` 10 `monster_dropped_item_rarity_+%` **15000/15000** | **+100% experience, +0% quantity, +15000% item rarity** — the pinnacle-boss loot/XP multiplier |
| **4686** | `CannotBeSlowedBelowValueBosses` | 33 `CannotBeSlowedBelowValue` | `6601 hellscape_boots_action_speed_+%_minimum_value` **-50/-50**, `ImplicitTagsKeys [323 speed]` | action speed cannot be slowed below **-50%** |
| **23585** | `StunRepeatImmunityMapBossSuper` | 8615 `MonsterStunRepeatImmunity` | `12359 cannot_be_stunned_while_stunned` 1 · `12360 cannot_be_stunned_for_ms_after_stun_finished` **4000** | cannot be re-stunned for **4 s** after a stun ends |
| **32441** | `PinnacleAtlasBoss` | 11058 `PinnacleAtlasBoss` | no stats; `TagsKeys [966 pinnacle_boss]`, `Families [5398]` | marker mod: tags the monster as a pinnacle atlas boss |
| **4121** | `MonsterGauntletRuinEnabled` | 392 `MonsterGauntletRuinEnabled` | `22892 monster_gauntlet_ruin_enabled` 1/1 | **enables the Gauntlet Ruin counter — this is the only difference between 9588 and 9589** |
| 7475 | `ImmuneToKnockback` (`Special_ModsKeys`) | 1412 `ImmuneToKnockback` | `981 cannot_be_knocked_back` 1/1 | knockback immunity |
| 6883 | `MonsterNoDropsOrExperience` | 1071 | `889 monster_no_drops_or_experience` 1 | on the minions/daemons |
| 9332 | `CannotSpawnBeyondPortals` | 2010 | `2480 monster_no_beyond_portal` 1 | minions |
| 37630 | `CannotBeAugmented` (Phantasm/Daemons `Special_ModsKeys`) | 13231 | `19728 cannot_have_azmeri_dust`, `2612 cant_possess_this`, `2611 cant_touch_this`, `16573 cannot_be_tagged_by_sentinel`, `11690 cannot_be_afflicted`, `11691 cannot_have_affliction_mods`, `3387 monster_no_talismans` | not augmentable by any league system |
| 6436 / 6506 | (`ModsKeys2` on the Minotaurs) | — | — | 6506 = `StanceAtlasInvadersCleansingFodder2Charge_`; 6436 not resolved here |
| 7490 | area mod on 1300 (`ModsKeys`) | 13884 | `21373`, `19417` = 1 | `MapCannotGainOrLoseExperience` |
| 7489 | area mod on 286 | 1417 | `1895` = 1 | `MapNoExiles` |
| 6168 | `MapUberModExarch` | 5892 (`ModType.Name` "Searing") | `20283` 1 · `1025` 20 · `1040` 13 · `1245` 8 (hardmode: `20283` 1, `1040` **5**) | the Uber-map prefix pool entry (`Families [3801] MapUberModExarch`, `SpawnWeight_TagsKeys [1093 uber_tier_map, 0]` weight 50, `TagsKeys [1142 has_uber_map_prefix]`) |
| 8721 | `UberBossKeyImplicit` | 13114 | `16366` -70/-70, `Domain` 14 | the implicit carried by `CurrencyUberBossKeyExarch` |

Stat ids 21373, 19417, 1895, 20283, 1025, 1040, 1245, 16366 are **not resolved in this pass** —
`not-established` (they are ordinary `Stats` rows; the other ids in this table resolved cleanly).

---

## 9. Rulesets, quest state, and the fight's own tables

### 9.1 `Rulesets`

`read-in-build`, `Rulesets` **row 121 = `CleansingFireArenaRules`** exists (the Eater's sibling is 123
`TangleArenaRules`, the Black Star's 120 `BlackstarArenaRules`, 122 `InfiniteHungerArenaRules`;
`Rulesets` has 175 rows and its only other columns are `__col1`/`__col2`, both `[]` here).
**But `WorldAreas[1300].Ruleset` is `None`** — as it is for 1301, 1298, 1299, 286 and 1647
(`read-in-build`; 42 of 1935 world areas do set `Ruleset`, e.g. the Atlas-memory bosses → 160,
Sanctum → 134, Delve → 171). So the arena ruleset is **not attached through `WorldAreas`**;
`not-established` where it is attached (graph, AIS or code — none is a table column in this decode).
Related unused-by-this-area rulesets: 99 `AtlasPrimordialBossInfluenceRules`, 146 `ReliquaryMapRules`,
125 `SeethingHideoutRules`.

### 9.2 Quest / fight state

`read-in-build`:

- `Quest` 165 `{Id: "cleansing_fire", Name: "The Searing Exarch", Act: 12, Icon
  Art/2DArt/QuestIcons/CleansingFireQuest.dds, QuestId: 5, __col8: 60}`.
- `QuestFlags`: 955 `HaveCleansingFireKey1`, 956 `…Key2`, 958 `PickUpCleansingFireKey`,
  **987 `CleansingFirePortalsOpen`**, 1869 `HaveCleansingFireMapDeviceAlteration`,
  1886 `PickUpCleansingFireMapDeviceAlteration`, **1901 `InCleansingFireArena`** (the arena's
  `StartQuestFlags`), 1997 `CleansingFireDefeatMapBoss`, 2010 `HaveSkillBookCleansingFire`,
  2014 `CleansingMiniBossDefeated`, 2322/2323 Kirac lure flags.
- `LeagueProgressQuestFlags` 9 `{Boss: "SearingExarch", QuestFlag: 2611, CompletionString: 6197}` and
  13 `{Boss: "UberExarch", QuestFlag: 2619, CompletionString: 6391}` — the two league-progress
  achievements' flags.
- `MapDeviceRecipes[49].QuestFlag = 987` (the quest version of the fight only opens once the portals flag
  is set); `WorldAreas[1300].EndQuestFlags = [59]`, `.QuestState = 1911` (every primordial area carries
  1911).
- `QuestRewardOffers` 115 `cleansing_fire`, 117 `cleansing_fire_black_star`.
- `MavenDialog` 38 `MavenCleansingFireInfluenceIntro`, 39 `…Lure`, 46 `MavenSearingExarchEncounter`,
  47 `…Defeated`, 49 `MavenInteractionWithSearingExarch`.
- `MonsterDeathAchievements` on 9588: 276 `KillTheSearingExarch`, 289 `…WithoutBeingHitByRollingMeteors`,
  290 `…WithPhysicalAsFire`, 304 `KillUberSearingExarch`, 320 `…With80ItemQuantity`,
  321 `…WithoutBeingAffectedByCauterisedFlesh`, 322 `…WithoutBeingHitByAnnihilation`,
  376 `…WithSearingRune`, 574 `SearingExarchWithMercenary`, 587.
  **These names are the only in-data names for the fight's mechanics**: *Rolling Meteors*, *Annihilation*,
  *Cauterised Flesh* (= buff 2063), *Searing Rune* (= buff 2056).
- `Rulesets`/fight-state per phase: **`not-established`** — no `MonsterSegmentsKey` on the boss
  (`None`), no multipart row that lists phases beyond the achievements above.

### 9.3 The two debuffs the fight applies

`read-in-build`, `BuffDefinitions`:

| `_row` | `Id` / `Id2` | `Name` | `Description` | stats |
|---|---|---|---|---|
| 2056 | `cleansing_fire_snake_debuff` / `SearingRune` | **Searing Rune** | "You are taking Fire Damage and cannot recover Life or Energy Shield." | `2022 base_fire_damage_taken_per_minute`, `1936 cannot_recover_life`, `7958 no_energy_shield_recovery` |
| 2063 | `cleansing_fire_snake_secondary_debuff` / `CauterisedFlesh` | **Cauterised Flesh** | "You have lower maximum Fire Resistance and your Travel Skills have less Cooldown Recovery Speed" | `944 base_maximum_fire_damage_resistance_%`, `16248 travel_skill_cooldown_speed_+%_final_from_fire_rune` |
| 2062 | `cleansing_fire_altar_debuff` / `WrathOfTheCosmos` | Wrath of the Cosmos | "You take 25% increased Damage from Enemies for each stack…" | `16622 damage_taken_+%_from_enemies` |
| 2035 | `cleansing_fire_phantasm_possession` / `CleansingFirePossession` | — | — | `5022 buff_impl_stat`, `125 maximum_life_+%`, `449 physical_damage_%_to_add_as_fire`, `16135 touched_monster_%_to_drop_cleansing_fire_currency_items` |

**Cauterised Flesh is applied by the Uber lantern row** (`GeometryAttack` 926 `BuffDefinition` 2063,
`BuffValues [-50,-50]`) — the normal lantern row (916) applies no buff at all. That is the cleanest
normal-vs-Uber mechanical difference in the whole dataset (`read-in-build`).

---

## 10. What is explicitly **not established**

1. Any `__colN` meaning in `GeometryAttack` (all 50 of them), `GeometryTrigger`, `SpawnObject`,
   `SingleGroundLaser`, `GeometryProjectiles`, `TriggerSpawners` (31 rows, all unnamed),
   `MonsterVarieties` (§1.1 list), `Topologies` (`__col2..6`).
2. How the arena's **ruleset 121** is attached (§9.1).
3. How the **graph / `.dgr`** spawns anything: `Topologies` gives one path; the arena's `.tsi` is empty.
4. Which column selects `PrimordialBossLifeScalingPerLevel` / `AtlasUberMonsterLifeScalingPerLevel`.
5. Which `PlayerLevelReq` row the client actually uses for a monster at area level 84 (§4.5), and therefore
   the real damage numbers behind `BaseResolvedValues`.
6. How the five `CleansingFireWall` variants, `7396` vs `7397`, `7378`/`7384` vs `7385` get selected at
   cast time (§5) — no column encodes it.
7. Who summons **9555 Molten Phantasm** and **9571 ConsumePhantasmGroundDaemon** (§1.4).
8. The stat ids listed at the end of §8, and `Mods` 6436.
9. Spell/attack `EnergyShield` — `DefaultMonsterStats` has no such column; ES is `MonsterTypes.EnergyShield`
   × code.
10. Whether `GeometrySpell` exists as a separate table in the .dat and was folded into `GeometryAttack`
    during decode (§7.1).
