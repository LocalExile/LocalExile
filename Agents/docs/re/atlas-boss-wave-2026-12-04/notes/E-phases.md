# E — The Maven: arena, phase structure, and summon graph

Build 3.29.3c. Client tables read from `data/client.db` (1000 decoded tables); `.ot` objects extracted with
`ggdump` from `Content.ggpk` into `F:/LocalExile-RE-Database/Tools/re/out/maven_ggpk/`; code from
`F:/LocalExile-RE-Database/data/decomp.db` (server-to-client ruleset reader) plus the project's existing
protocol findings.

**Headline.** The client has **no phase sequence for the Maven**. The Maven's own `.ot` chain declares
`StateMachine {}` — an empty block — and not one `set_state` exists anywhere in the chain. What the client
*does* have is (a) two *different* monster-variety rows for the normal and enraged Maven, (b) a nine-name
declaration of shared states on the "Nucleus of the Maven" brain, (c) three concentric, individually
blockable arena rings whose `forcefield` state the brain toggles by dispatching **ruleset events**, and
(d) a one-byte state plus four floats arriving over `S→C 0x02c9` sub-id 0. The phase sequence itself is a
server-side ruleset rule: `Rulesets` row 112 `MavenBossFightRules`.

Evidence classes used below: `read-in-build` (client table or `.ot` file), `read-in-disassembler`
(function body, VA cited), `inferred-from-caller`, `not-established`.

---

## 1. The arena

### 1.1 The fight arena row

`WorldAreas` `_row` 1797 — non-empty columns as stored (`read-in-build`, `data/client.db` table `WorldAreas`):

```
_row 1797 | Id MavenBoss | Name "Absence of Mercy and Empathy" | Act 11 | AreaLevel 84 | HASH16 32043
LoadingScreens ["Art/Textures/Interface/LoadingImages/Maven.dds"]
EndQuestFlags [59] | __col13 6 | TopologiesKeys [2530] | __col16 900
Bosses_MonsterVarietiesKeys [9018,9021] | IsMapArea 1 | ModsKeys [7490] | MaxLevel 100
__col35 10000 | __col36 5000 | Tags [697] | IsUniqueMapArea 1 | __col51 7
EnvironmentsKey 1269 | __col55 1 | __col56 1 | __col57 60 | __col62 5 | QuestState 1911
```

- **Area level 84.**
- **`Bosses_MonsterVarietiesKeys = [9018, 9021]`** — `Metadata/Monsters/MavenBoss/TheMaven` (row 9018) *and*
  `Metadata/Monsters/MavenBoss/MavenBrainBoss` (row 9021). Both are placed as area bosses; the brain is
  not summoned later (§4).
- `Tags [697]` resolves to `Tags.Id = 'no_possessed_foe'` (`read-in-build`, table `Tags`).
- Arena terrain: `TopologiesKeys [2530]` → `Topologies` `_row` 2530
  `Id MavenHub_alt`, `DGRFile "Metadata/Terrain/EndGame/MapAtlasMaven/Graphs/mapatlas_maven_alt.dgr"`.
  The project's derived `area_topologies` agrees: `area 1797, ord 0, id MavenHub_alt,
  graph .../mapatlas_maven_alt.dgr, kind fixed, master .../master_alt.tsi, roomSet .../generate.rs`.

Every `WorldAreas` row whose `Bosses_MonsterVarietiesKeys`/`Monsters_MonsterVarietiesKeys` mentions any of the
17 `Metadata/Monsters/MavenBoss/*` varieties was enumerated with a JSON-array parse; **exactly one area
matched**: row 1797, on `Bosses_MonsterVarietiesKeys`, for 9018 and 9021 only. Rows 9019, 9020, 9022–9040
appear in **no** area list.

### 1.2 The hub is a different area

`WorldAreas` `_row` 1796 — `Id MavenHub`, `Name "The Maven's Crucible"`, `AreaLevel 68`,
`TopologiesKeys [2529]` → `Topologies._row 2529 Id MavenHub`,
`DGRFile ".../Graphs/mapatlas_maven.dgr"`, and **no** `Bosses_MonsterVarietiesKeys`. This is the invitation
room, not the fight room. Same `LoadingScreens` (`Maven.dds`) and same `Tags [697]`.

### 1.3 The Uber arena

`WorldAreas` `_row` 285 — `Id UberMavenVault`, `Name "Shiny Reliquary"`, `AreaLevel 87`,
`TopologiesKeys [1904]` → `Topologies._row 1904 Id UberMavenVault`,
`DGRFile "Metadata/Terrain/Leagues/Classic/Graphs/classic_treasury_maven.dgr"`,
`Tags [61,221]` (`indoors_area`, `no_leaguestone`), `IsUniqueMapArea 1`, and **no** boss list.

It is entered by an item, not the Atlas: `ClientStrings` `_row` 5660 `Id ItemDescriptionVaultKeyMaven` =
*"Travel to the Shiny Reliquary by using this item in a personal Map Device. Can only be used once. While
viewing your Atlas, Right-click this item to pinpoint its location."*; and `ClientStrings` `_row` 6392
`Id QuestUberMavenDefeated` = *"kill The Uber Maven"* (`read-in-build`).

Because the area carries no `Bosses_MonsterVarietiesKeys`, **which monster variety spawns in the Shiny
Reliquary is not established by the client tables** (see §6).

### 1.4 `MavenFights` does not name the arena

`MavenFights` has 11 rows (`read-in-build`); its `BaseItemType` column resolves into `BaseItemTypes` to the
invitation items:

| `Id` | `WitnessesRequired` | `AreaLevel` | `MinMapTier` | `BaseItemType` → `BaseItemTypes._row` / `Name` |
|---|---|---|---|---|
| `Void1` | 4 | 83 | 0 | 4125 `Metadata/Items/MapFragments/Maven/MavenMapVoid1New` — *Maven's Invitation: The Formed* |
| `Void2` | 4 | 83 | 0 | 4126 `…MavenMapVoid2New` — *…: The Twisted* |
| `Void3` | 4 | 83 | 0 | 4127 `…MavenMapVoid3New` — *…: The Forgotten* |
| `Void4` | 3 | 83 | 0 | 4128 `…MavenMapVoid4New` — *…: The Remembered* |
| `Void5` | 5 | 83 | 0 | 4129 `…MavenMapVoid5New` — *…: The Feared* |
| `Void6` | 4 | 83 | 0 | 4130 `…MavenMapVoid6New` — *…: The Elderslayers* |
| `Atlas1` | 3 | 73 | 6 | 4131 `…MavenMapAtlas1` — *…: The Atlas* |
| `Atlas2` | 4 | 75 | 8 | 4132 `…MavenMapAtlas2` |
| `Atlas3` | 5 | 78 | 10 | 4133 `…MavenMapAtlas3` |
| `Atlas4` | 6 | 80 | 12 | 4134 `…MavenMapAtlas4` |
| `Atlas5` | 10 | 83 | 14 | 4136 `…MavenMapAtlas5New` |

`WitnessAreas` holds `WorldAreas` row keys and resolves (`read-in-build`):

- `Void1` `[1252,1254,1253,1251]` → `MapWorldsHydra`, `MapWorldsMinotaur`, `MapWorldsPhoenix`,
  `MapWorldsChimera` (the four Shaper Guardians).
- `Void2` `[1801,1800,1798,1799]` → `MavenElderGuardian4/3/1/2` (Purifier, Constrictor, Enslaver, Eradicator).
- `Void3` `[462,460,459,461]` → `Synthesis_MapGuardian4/2/1/3`.
- `Void4` `[1281,1282,1283]` → `MapWorldsCourtyardOfWasting`, `…ChambersOfImpurity`, `…TheatreOfLies`.
- `Void5` `[458,1700,1306,1255,1296]` → `Synthesis_MapBoss` (Cortex), `AtlasExilesBoss5` (Eye of the Storm),
  `MapWorldsMemoryBoss3`, `MapWorldsShapersRealm`, `MapWorldsElderArena`.
- `Void6` `[1802,1803,1804,1805]` → `MavenAtlasExile1..4` (Baran, Veritania, Al-Hezmin, Drox).
- `Atlas1..Atlas5` → `[]`: the tiered Atlas invitations witness the map's own boss.

`MavenFights` has **no column that resolves to `MavenBoss` (1797)**. Its `__col3` (974–983), `__col11`
(2297–2304, 2348–2350) and `__col8` (2333/2334) do not resolve into `WorldAreas` or `BaseItemTypes`.
`__col9` (1100–1104, 1161, 1019, 1019…) *does* land on `WorldAreas` rows (`MapWorldsPen` lvl 69,
`MapWorldsDesert` lvl 69, …) but the targets are implausible as fight arenas, so this is treated as
**not-established** rather than as a real link.

The arena level the player actually enters is therefore ambiguous: `WorldAreas.MavenBoss.AreaLevel = 84`
but `MavenFights.AreaLevel` runs 73–83 and `MinMapTier` 6–14 for the Atlas invitations. Which one becomes
the instance level is **not-established** (no client column binds them).

### 1.5 `AtlasExileBossArenas` / `AtlasExileInfluence` are the Conquerors, not the Maven

Both tables are Conqueror-only (`read-in-build`):

```
AtlasExileBossArenas:  {Conqueror 0, WorldArea 1693} {Conqueror 1, WorldArea 1695}
                       {Conqueror 2, WorldArea 1697} {Conqueror 3, WorldArea 1699}
AtlasExileInfluence:   {Conqueror 0, Sets [0,1,2,3]} {Conqueror 1, Sets [4,5,6,7]}
                       {Conqueror 2, Sets [8,9,10,11]} {Conqueror 3, Sets [12,13,14,15]}
```

There is no Maven row in either. The Maven is the Atlas **observer**, not an Atlas Exile — she is reached
through `MavenFights`/invitations, and her arena is `MavenBoss`. This is a clean negative: any statement of
the form "the Maven is one of the four Atlas Exiles" is wrong for this build.

### 1.6 Shrinking platform and void ground — **yes, both exist**

The arena's platform is **three concentric rings**, each an object with its own blockage and its own
`forcefield` shared state (`read-in-build`, `.ot` files under `metadata/terrain/endgame/mapatlasmaven/objects/`).

`mavenplatform_base.ot`:

```
version 3
extends "nothing"

Positioned { object_size = 0   blocking = false }

BaseEvents
{
	server_only = true
	on_construction_complete = { globals.rings += this; }
}

Animated {}

StateMachine
{
	define_shared_state = "forcefield;"
}

client
{
	Render {}
	StateMachine
	{
		create_state_forcefield_1 = { AddEffectPack( '…/Maven/platform_epk/epk/corrupt.epk' ); }
		on_state_forcefield_0 =
		{
			RemoveEffectPack( '…/Maven/platform_epk/epk/corrupt.epk' );
			AddEffectPack( '…/Maven/platform_epk/epk/uncorrupt.epk' );
		}
		on_state_forcefield_1 =
		{
			RemoveEffectPack( '…/Maven/platform_epk/epk/uncorrupt.epk' );
			AddEffectPack( '…/Maven/platform_epk/epk/corrupt.epk' );
		}
	}
}
```

`mavenplatform_1.ot` — the **inner** ring, and the only one that starts closed:

```
extends "Metadata/Terrain/EndGame/MapAtlasMaven/Objects/MavenPlatform_Base"
BaseEvents { on_construction_complete = { globals.inner_ring = this; } }
TriggerableBlockage { start_blocked = true   save_as_diff = true }
Animated
{
	animated_object = "Metadata/Terrain/Doodads/EndGame/Maven/MavenPlatform_01.ao"
	on_end_fadein = { PlayAnimation( idle_01_on ); }
	on_end_fadeout = { PlayAnimation( idle_01_off ); }
}
StateMachine { on_state_forcefield_1 = { PlayAnimation( fadein ); }  on_state_forcefield_0 = { PlayAnimation( fadeout ); } }
client { StateMachine { create_state_forcefield_0 = { PlayAnimation( idle_01_off ); }
                         create_state_forcefield_1 = { PlayAnimation( idle_01_on ); } } }
```

`mavenplatform_2.ot` — `globals.middle_ring`, `TriggerableBlockage { start_blocked = false }`,
`MavenPlatform_02.ao`. `mavenplatform_3.ot` — `globals.outer_ring`, no `TriggerableBlockage` block of its
own, `MavenPlatform_03.ao`.

So the client models the arena as **three nested walkable rings registered in globals**
(`globals.rings`, `globals.inner_ring`, `globals.middle_ring`, `globals.outer_ring`), where a ring can be
cut off (`TriggerableBlockage`) and shows a `corrupt`/`uncorrupt` effect pack pair. That is the
shrinking-platform mechanism, and its timing is set from outside the client (§2.3, §3.4).

The void ground is a server-side visible ground effect (`read-in-build`):

`metadata/monsters/thecollector/voidsand.ot` — entire file:

```
version 3
extends "Metadata/Effects/Spells/ground_effects/VisibleServerGroundEffect"
```

with matching monsters `Metadata/Monsters/MavenBoss/MavenBrainVoidsandDaemon` (row 9024) and a
`MavenVoidZones` dialogue trigger in `MavenDialog` (row 33, §5).

The arena's centre piece is `mavenbossrushobject.ot` (§2.2): `Positioned { object_size = 8  blocking = true
scale = 175 }`, `Animated { animated_object = "…/Maven/CentrePiece/CentrePiece.ao" }`,
`Targetable { required_quest_flag = "IsMapOwner" }`, `WorldDescription` title
`MavenBossRushObjectDescriptionTitle` / body `MavenBossRushObjectDescriptionBody`, which resolve in
`ClientStrings` to **"The Maven's Challenge"** / **"Interact to begin the challenge"**, and the passives
variant to **"The Maven's Gift"** / **"Interact to allocate Atlas passive points"** (`_row` 5557–5560).

> **Data-quality caveat.** The project's derived `area_topology_transitions` table reports 11 transitions for
> topology 2530 naming `Metadata/Terrain/EndGame/MapBarrows/Rooms/Unique/tomb_*` rooms, and for the hub
> topology 2529 names `MapCemetary/Rooms/despair_boss.arm`. Neither belongs to `master_alt.tsi` /
> `master.tsi`, and the same shapes repeat across topologies, so that table is **not usable** as evidence for
> this arena's room layout. Nothing below uses it.

---

## 2. Phases — the client has no phase state machine

### 2.1 The Maven's own state machine is empty

`TheMaven` (9018), `TheMavenEnraged_` (9019) and `TheMavenEnragedGauntlet` (9020) are **142-byte stubs**
that all extend the same abstract base (`read-in-build`):

```
metadata/monsters/thecollector/thecollector.ot                 -> version 3 / extends "Metadata/Monsters/TheCollector/TheCollectorBase"
metadata/monsters/thecollector/thecollectorenraged.ot          -> version 3 / extends "Metadata/Monsters/TheCollector/TheCollectorBase"
metadata/monsters/thecollector/thecollectorenragedgauntlet.ot  -> version 3 / extends "Metadata/Monsters/TheCollector/TheCollectorBase"
```

`metadata/monsters/thecollector/thecollectorbase.ot` (11720 bytes) — the only content in the chain —
contains, in order:

```
version 3
abstract
extends "Metadata/Monsters/Monster"
extends "Metadata/Monsters/BossLifeBar"

BaseEvents
{
	on_construction_complete =
	{
		globals.maven_boss = this;
	}
}

Stats
{
	set_monster_uses_map_boss_difficulty_scaling = 1
	set_hidden_monster_can_have_auras = 1
	set_reduce_enemy_elemental_resistance_% = 5
}

StateMachine {}
```

**`StateMachine {}` — literally an empty block.** Then, later in the same file:

```
StateMachine
{
	define_shared_state =
	"
		zoom;
		pre_emerge_fx=1;
		recreating;
		robe;
	"
}

Actor
{
	on_effect_end_TeleportMavenToCentre = { ChangeStance( default, false, false ); }
}
```

and in the `client` half:

```
	StateMachine
	{
		on_state_zoom_1 = { SetCustomCameraSpeed( 0.5 ); CreateCameraZoomNode( 0, 60, 1.5 );
		                    Delay( 10.0, { SetCustomCameraSpeed( 0.0 ); } ); }
		create_state_zoom_1 = { CreateCameraZoomNode( 0, 60, 1.5 ); }
		on_or_create_state_recreating_1 = { AddEffectPack( '…/Maven/brain/revive_maven/revive_maven.epk' ); }
		on_state_recreating_0 = { RemoveEffectPack( '…/Maven/brain/revive_maven/revive_maven.epk' ); }
		create_state_pre_emerge_fx_1 = { AddEffectPack( '…/Maven/idle_relaxed_01/fx_attachment.epk' ); }
		on_exit_state_pre_emerge_fx_1 = { RemoveEffectPack( '…/Maven/idle_relaxed_01/fx_attachment.epk' ); }
		on_state_robe_1 = { … AddAttached( '…/attachments/TheCollectorRobe.ao', hip_jntBnd ); … }
		create_state_robe_1 = { AddAttached( '…/attachments/TheCollectorRobe.ao', hip_jntBnd ); }
	}
```

A full-text scan of every extracted `.ot` in the Maven chain for `set_state` / `set_shared_state` returns
**zero hits**. There are four shared-state *names* (`zoom`, `pre_emerge_fx=1`, `recreating`, `robe`), all
cosmetic (camera, robe attachment, emerge FX) plus `recreating` = `revive_maven.epk`, and **no transition,
no condition, no ordering**. The client renders `on_state_X_N` for whatever `N` the server set.

`MonsterSegments` adds nothing: `MonsterSegmentsKey` is `None` for all five Maven body rows
(9018/9019/9020/9021/9022). And the table is not a phase table at all — it is rig-shape randomisation,
e.g. row 0 `Id Bandit` = `bandit_legs_0Shape1,bandit_legs_0Shape2,… ! bandit_head_0Shape5,… ! …`
(`read-in-build`). So "the boss has no `MonsterSegments`" here means "no alternate rig shapes", **not**
"no phases". Do not read it as phase evidence either way.

### 2.2 The arena's centre piece *does* have a documented state machine — and it proves the client is a mirror

`metadata/terrain/endgame/mapatlasmaven/objects/mavenbossrushobject.ot` (`read-in-build`) carries the only
comment-documented state machine in the whole chain:

```
StateMachine
{
	// current_state: 	0 = ready to start fight
	//			1 = hidden, fight active
	//			2 = finished
	// 			3 = finished but interaction disabled (passives already received)
	define_shared_state = "current_state;"
	on_or_create_state_current_state_1 = { RemoveCollidability(); }
	on_or_create_state_current_state_2 = { MakeCollidable(); }
	on_or_create_state_current_state_3 = { MakeCollidable(); }
	on_state_current_state_1 = { PlayAnimation( fadeout ); }
	on_state_current_state_2 = { PlayAnimation( fadein ); }
	on_state_current_state_3 = { PlayAnimation( fadein ); }
}
```

This is the closest the client comes to a phase enum: **4 named values of `current_state`**, with the
comment spelling out what each means. It is the *challenge pedestal*, not the Maven: it knows whether the
fight has started, is running, or is finished. It still contains no `set_state` — the server picks
`current_state` and the client reacts.

### 2.3 The brain declares nine states — including `life_threshold` — and dispatches ruleset events

`metadata/monsters/mavenboss/mavenbrainboss.ot` (`read-in-build`):

```
Functions
{
	StartRings = { DispatchRulesetEvent( maven_boss_start_rings ); }
	StopRings  = { DispatchRulesetEvent( maven_boss_stop_rings ); }
}

Stats
{
	set_monster_uses_map_boss_difficulty_scaling = 1
	set_cannot_die = 1
	set_reduce_enemy_elemental_resistance_% = 5
}

Pathfinding { immobile = true }
Positioned { force_placement = true  update_max_entity_size = true }

StateMachine
{
	define_shared_state =
	"
		emerged;
		life_threshold;
		bodyfx=1;
		pause_orbit;
		fast_turning;
		shield;
		despawn;
		envoy_shield;
		flappy_bird;
	"

	on_state_pause_orbit_1 = { StopMoving(); }
	on_or_create_state_fast_turning_1 = { SetAnimatedTurnDuration( 0.2 ); }
	on_or_create_state_fast_turning_0 = { SetAnimatedTurnDuration( 2.0 ); }
}
```

Again declare-only: nine state **names** (`emerged`, `life_threshold`, `bodyfx=1`, `pause_orbit`,
`fast_turning`, `shield`, `despawn`, `envoy_shield`, `flappy_bird`) and three reaction handlers. `shield`
has the richest set (values 0/1/2, with `create` and `on` variants) and its effect pack lives at
`…/Maven/brain/beam_down_phase/epk/energy_epk.epk` — **a path that spells "beam_down_phase"**, plus
`…/Maven/brain/beam_shield/BrainBeamShield.ao`. `life_threshold` never gets a handler, i.e. the client is
told "a life threshold was crossed" and does nothing with it beyond the name existing.

The two `Functions` entries are the important ones: the brain can **dispatch ruleset events named
`maven_boss_start_rings` / `maven_boss_stop_rings`**. The strings are present in the client binary
(`read-in-disassembler`): `re_db_decomp.py strings "maven_boss_start_rings"` →
`0x14348aa20  1 user(s)  'maven_boss_start_rings'`.

### 2.4 No enrage condition anywhere in the monster-condition tables

- `MonsterVarieties.MonsterConditionalEffectPacksKey` is `None` for every Maven variant (9018, 9019, 9020,
  9021, 9022, 9026, 9027, 9028, 9029) — `read-in-build`.
- The nine `MonsterConditionalEffectPacks` rows are `HeistRedBloodEPK`, `HeistRobotNoEmissive`,
  `HeistCultistNoEmissive`, `HeistRedBloodAndCultistNoEmissive`, `IceSaplingBosses`, `BeheehiveBehemothAlive`,
  `TormentedSpiritFadeIn`, `RitualAtziri`, `SupporterSkeletons` — none Maven (`read-in-build`).
- `MonsterConditions` is referenced by exactly two columns in the whole schema:
  `MonsterDeathAchievements.NearbyMonsterConditionsKeys` and
  `MonsterVarieties.MonsterConditionalEffectPacksKey`. Neither is populated for the Maven in a
  Maven-specific way.

So **there is no client-side enrage condition**. A conditional effect pack cannot be the transition trigger.

### 2.5 `Rulesets` names her three rulesets — with empty content

`read-in-build`, table `Rulesets` (columns `_row, Id, __col1, __col2`):

```
_row 111  Id MavenProvingGroundRules   __col1 []  __col2 []
_row 112  Id MavenBossFightRules       __col1 []  __col2 []
_row 113  Id MavenCaptureBossRules     __col1 []  __col2 []
```

The ruleset *names* are in the client; the ruleset *contents* are not. That is the strongest single
statement of the answer: the fight's rule set is referenced by name from the client and lives on the server.

### 2.6 Answer to "does a phase state machine exist in the client?"

**No.** Not for the Maven, not for the brain, not for the arena rings. The chain contains exactly one empty
`StateMachine {}`, two `define_shared_state` string lists, `client`-side reaction handlers, and zero
`set_state`. **The phase sequence is a server-side rule** (`MavenBossFightRules`, `Rulesets` row 112),
delivered to the client as a one-byte state plus four floats (§3.4).

---

## 3. What the client *does* know about phases

### 3.1 The two variants, side by side

`read-in-build`, `MonsterVarieties` (`data/client.db`). Identical in every column not shown.

| column | 9018 `TheMaven` | 9019 `TheMavenEnraged_` | 9020 `…EnragedGauntlet` |
|---|---|---|---|
| `Name` | The Maven | The Maven | The Maven |
| `MonsterTypesKey` | 2984 `TheMaven` | 2985 `TheMavenEnraged` | 2985 `TheMavenEnraged` |
| `LifeMultiplier` | **1755** | **3240** | **3240** |
| `BaseMonsterTypeIndex` | `…/TheCollector/TheCollector` | `…/TheCollector/TheCollectorEnraged` | `…/TheCollector/TheCollectorEnragedGauntlet` |
| `GrantedEffectsKeys` | 20 entries | 21 = base + `11734` | 22 = base + `11734` + `11735` |
| `ACTFiles` | `…/TheCollector/TheCollector.act` | same | same |
| `AOFiles` | `…/TheCollector/TheCollector.ao` | same | same |
| `TagsKeys` | `[34,767,752,804,766,71,48,791,141,807,768,30,32,118]` | same | same |
| `AISFile` | `…/TheCollector/TheCollector.ais` | same | `…/TheCollectorEnragedGauntlet.ais` |
| `ModelSizeMultiplier` | 120 | 120 | 120 |
| `ObjectSize` | 4 | 4 | 4 |
| `BossHealthBar` | 1 | 1 | 1 |
| `AilmentThreshold` | 504 | 504 | 504 |

3240 / 1755 = **1.847**. The enraged body has ~1.85× the life and one extra skill.

### 3.2 The `.ot` chain says the two variants are the *same object*

All three stubs are 142 bytes and all three `extends "Metadata/Monsters/TheCollector/TheCollectorBase"`
(§2.1). Same `.act`, same `.ao`, same tag set, same `AISFile` for the non-gauntlet pair. Nothing in the
`.ot` chain distinguishes TheMaven from TheMavenEnraged_ — the entire difference is the `MonsterVarieties`
dat row.

### 3.3 The granted-effect delta is exactly one skill, and it is a *parameterisation* of another

`read-in-build` (`GrantedEffects` → `ActiveSkills`, via `resource_entity` for the attributes):

| GE row | `Id` | `ActiveSkill` → `ActiveSkills.Id` | `ActionType` | `CastTime` |
|---|---|---|---|---|
| 11734 | `MavenRotatingBeams` | 1696 `maven_rotating_beams` | 1099 `MavenRotatingBeams` | 1000 |
| 11735 | `MavenRotatingBeamsBackwards` | **1696 `maven_rotating_beams`** | 1099 | 1000 |

`MavenRotatingBeamsBackwards` is the *same* active skill and the *same* action type as `MavenRotatingBeams`.
The client cannot tell them apart; "backwards" is entirely a server-side parameter. That is the pattern for
this whole fight: the client holds skills, the server picks direction/target/timing.

Also note `ActionTypes` `_row` 1099 `Id MavenRotatingBeams` `HASH16 54131` and `_row` 1100
`Id MavenMemoryGame` `HASH16 61822` — one action type each, shared by all instances.

The full normal skill list (GE rows → `GrantedEffects.Id`), `read-in-build`:

```
6810 TeleportMaven                 6811 TeleportMavenToCentre (CastTime 2500 vs 1500, same ActiveSkill 1113 'teleport')
11748 MavenProjectile              11739 MavenEASLaserBarrage
11742..11747 MavenLaserBarrageMoveDaemon1..6
11736 MavenMemoryGame   11737 MavenMemoryGame2   11738 MavenMemoryGame3
11740 MavenEASCannon               11741 MavenEASCircleSlam     11725 MavenCircleSlam
11749 MavenCannonColdProjectile    11750 MavenSuperFireProjectile
11751 MavenSuperFireProjectileImpact                          11761 MavenCollapseVolatiles
```

Three observations that matter:

1. **`MavenMemoryGame`, `MavenMemoryGame2`, `MavenMemoryGame3` all resolve to the same `ActiveSkill` 1697
   `maven_memory_game`** with identical attributes (`ActionType 1100`, `CastTime 7500`, `ActiveSkillTypes [1]`,
   `StatContextFlags [3,18,29,10,11,16,17,19,26,27,12,13]`). The client distinguishes them only by GE row
   id. Three instances of one skill = three separate grant slots so the server can drive them independently
   (cooldown / availability per slot). This is the client's only structural hint that the memory game recurs
   in the fight.
2. `11761 MavenCollapseVolatiles` resolves to `ActiveSkill 1357 execute_geal` — a generic "execute" skill
   reused, not a bespoke one.
3. `MavenLaserBarrageMoveDaemon1..6` matches the six invisible helpers
   `Metadata/Monsters/InvisibleFire/MavenLaserBarrageTarget1..6` (rows 9030–9035,
   `MonsterTypesKey 1232`, `Name "Invisible"`): the barrage is moved by six scripted invisible placeholders.

### 3.4 How the transition is *signalled*: a one-byte state plus four floats on ruleset 112

`read-in-disassembler` — `FUN_141731a60`, the reader for `Rulesets` row **112** `MavenBossFightRules`
(this VA is the project's existing finding, `Agents/docs/protocol/address-index.md:370`; the decoding below
is from the function body):

```c
void FUN_141731a60(longlong param_1, longlong *param_2)   // param_1 = ruleset instance, param_2 = buffer {ptr,len,cursor}
{
  ... read byte at cursor -> cVar3 (the sub-tag) ...
  if (cVar3 == 0) {
    ... read u8  -> bVar4                                 // the state
    ... read f32 -> *(param_1 + 0x5c)
    ... read f32 -> *(param_1 + 0x60)
    ... read f32 -> *(param_1 + 0x64)
    ... read f32 -> *(param_1 + 0x68)
    *(param_1 + 0x58) = bVar4;                             // state as u32
    *(param_1 + 0x6c) = *(param_1 + 0x68);                 // mirror of the 4th float
  } else if (cVar3 == 1) {
    FUN_141fcf450(param_1 + 0x40);                         // "stop rings": reset the ring structure
  } else if (cVar3 == 2) {
    *(param_1 + 0x64) = 0x3d20d97c;
    *(param_1 + 0x58) = 2;                                 // state := 2
    *(param_1 + 0x6c) = 0;
  }
  // any other sub-tag: no-op
}
```

Layout of the ruleset instance around the state:

| offset | type | meaning |
|---|---|---|
| `+0x40` | object | ring structure, reset by sub-tag 1 |
| `+0x58` | `u32` | **the state byte** (sub-tag 0) — also forced to `2` by sub-tag 2 |
| `+0x5c`, `+0x60`, `+0x64`, `+0x68` | `f32`×4 | four floats (sub-tag 0) |
| `+0x6c` | `f32` | mirror of `+0x68`, zeroed by sub-tag 2 |

The wire framing comes from the project's protocol doc (`read-in-build` for the framing,
`read-in-disassembler` behind the cited VAs), `Agents/docs/protocol/21-hideouts.md:1062`:

> `Rulesets.dat` row `112` (`MavenBossFightRules`, `0x141731a60`): `S→C 0x001e` carries
> `"maven_boss_start_rings"` / `"maven_boss_stop_rings"`, and `S→C 0x02c9` sub-id `0` (`u8 state, 4×f32 LE`),
> `1` (stop rings), and `2` (start rings) drive the Maven arena ring/memory-game visuals.

That closes the loop with §2.3: the brain's `DispatchRulesetEvent(maven_boss_start_rings)` /
`(maven_boss_stop_rings)` are the same two strings carried by `S→C 0x001e`, and the arena ring objects'
`forcefield` shared state (§1.6) is what changes as a result.

**So the phase state is a single `u8` per entity plus four floats, arriving on the ruleset channel.** The
client never increments it, never compares it, never branches on it — it only plays the effect pack matching
`on_state_<name>_<N>`.

### 3.5 Variant spawn or state on the same object? — the honest answer

Both mechanisms are present in the client, and they are used for different things:

- **The Maven body is swapped by variant row.** 9018 → 9019 is a different `MonsterVarieties` row with
  different `MonsterTypesKey` (2984 → 2985), different `BaseMonsterTypeIndex`, different `LifeMultiplier`
  and one extra granted effect. `MonsterTypes` rows 2984 `TheMaven` and 2985 `TheMavenEnraged` are separate
  rows (`read-in-build`). A single entity cannot change its `MonsterTypesKey`, so this is a **different
  monster**.
- **The daemons are switched in place.** `MonsterVarieties` row 9023 `MavenBrainOrbitDaemon` is granted
  **both** `11757 MavenBrainOrbitDaemonExplode` **and** `11758 MavenBrainOrbitDaemonExplodeEnraged` in one
  `GrantedEffectsKeys` list `[406,11757,11758,11759,11760]` (`read-in-build`; 11758's attributes are
  `ActiveSkill 284, CastTime 750` vs 11757's `1000`). The *same* entity holds the normal and the enraged
  explode and the server picks which. That is a same-entity state switch, and it is the counter-example to
  the variant-swap pattern inside the same fight.

**No client row links 9018 to 9019.** A full-table scan of `client.db` for the substring
`TheMavenEnraged` finds it only in: `MonsterTypes` (row 2985, the type row itself), `MonsterVarieties`
(row 9019 itself), and three project-derived tables (`monster_contacts`, `monster_takehit`, `object_types`).
It appears in **no** `WorldAreas` boss/monster list, **no** `MonsterPackEntries`/`MonsterPacks`,
**no** `SummonedSpecificMonsters`, and **no** `SummonedSpecificMonstersOnDeath` (that table has zero rows with
`MonsterVarietiesKey` in 9018–9022). `monster_contacts`/`monster_takehit` are derived by this project, not
client data, so they carry no spawn information.

Conclusion, evidence-graded:

- `read-in-build`: the enraged Maven is a **distinct monster variety** (distinct `MonsterTypes` row, distinct
  `BaseMonsterTypeIndex`, +1 skill, ×1.847 life), sharing the base `.ot`, the `.act`, the `.ao` and the tags.
- `read-in-build`: the client models per-entity phase state as one `u8` + four floats on ruleset 112.
- `read-in-build`: the arena rings are cut off by `TriggerableBlockage` + `forcefield`, driven by
  `maven_boss_start_rings` / `maven_boss_stop_rings` ruleset events dispatched by the brain.
- **`not-established`**: whether the server kills 9018 and spawns 9019, or respawns it in place, or swaps the
  entity's variety. Nothing in the client says. The `recreating` shared state on the Maven
  (`revive_maven.epk`) plus `set_cannot_die = 1` on the brain (§4) is consistent with
  *brain revives Maven as the enraged variety*, but that is a reading of asset names and flags, not a
  transition the client encodes. Marked `inferred-from-caller` at best.

---

## 4. The brain — "Nucleus of the Maven"

### 4.1 What it is

`read-in-build`, `MonsterVarieties` `_row` 9021 `Metadata/Monsters/MavenBoss/MavenBrainBoss`:

```
Name "Nucleus of the Maven" | MonsterTypesKey 2988 'MavenBrainBoss' | ObjectSize 12
ModelSizeMultiplier 70 | LifeMultiplier 3600 | DamageMultiplier 150 | AttackSpeed 1500
MovementSpeed 40 | MinAgroRange 135 | MaxAgroRange 135 | AilmentThreshold 504
BaseMonsterTypeIndex "Metadata/Monsters/MavenBoss/MavenBrainBoss"
ACTFiles ["Metadata/Monsters/MavenBoss/MavenBrainBoss.act"]
AOFiles  ["Metadata/Monsters/ShaperCthulhuBoss/TheCollectorBrain.ao"]
AISFile  "Metadata/Monsters/MavenBoss/MavenBrainBoss.ais"
TagsKeys [34,767,74,752,1034,804,766,806,791,141,768,30,32,118]
ModsKeys [4134,4686,23585,32441,4121]      Special_ModsKeys [7475]
SpotlightColour1 700  SpotlightColour2 500  __col64 2000
GrantedEffectsKeys [11723,11724,11726,11727,11728,11729,11730,11731,11732,11733,11752,11756,11762,11763,11753,11754]
```

**No `BossHealthBar` column value** (absent, i.e. 0) — the brain has no health bar, unlike the Maven's `1`.
`ObjectSize 12` is the largest in the family (the Maven body is 4). Its `.ao` is borrowed from
`ShaperCthulhuBoss`, so the geometry is the old Shaper brain rig.

Its `.ot` (§2.3) adds `set_cannot_die = 1`, `Pathfinding { immobile = true }`,
`Positioned { force_placement = true, update_max_entity_size = true }`, and
`BaseEvents { on_construction_complete = { globals.brain_boss = this; } }` — versus the Maven's
`globals.maven_boss = this`. Two separate globals.

The 16 granted effects, `read-in-build`:

```
11723 MavenBrainChargeBeam        11724 MavenBrainIonCannon
11726 MavenBrainBeamBlast         11727 MavenBrainProjectileBlast
11728 MavenBrainLargeProjectileBarrage   11729 MavenBrainSmallProjectileBarrage
11730 MavenBrainProjectileBlastMPS       11731 MavenBrainLargeProjectileBarrageMPS
11732 MavenBrainSmallProjectileBarrageMPS   11733 MavenBrainLargeProjectileImpactGS
11752 MavenBrainDeceleratingProjectile   11756 MavenBrainProjectileBarrageExplode
11762 MavenBrainBeamVolatileExplode      11763 MavenBrainIonCannonVolatileExplode
11753 MavenBrainDeceleratingProjectile2  11754 MavenBrainDeceleratingProjectile3
```

Zero overlap with the Maven's skill list. The `MPS` / `GS` suffixed pairs (`…Blast` vs `…BlastMPS`,
`…Barrage` vs `…BarrageMPS`, `…ImpactGS`) are second and third instances of the same underlying skills
(`effect.MavenBrainProjectileBlastMPS` → `ActiveSkill 474`, `effect.MavenBrainLargeProjectileBarrage` →
`1247`) — the same "several grant slots for one skill" pattern as the three memory games.

### 4.2 When is it used

**From area creation, in the fight arena only.** `WorldAreas` 1797 has
`Bosses_MonsterVarietiesKeys = [9018, 9021]`; the brain is also a boss of that area and appears in no other
area (§1.1). It is not summoned — see 4.3.

Its role is to own the fight's *global* switches while being indestructible:
`set_cannot_die = 1` + `immobile` + `Functions { StartRings / StopRings }` + nine shared states including
`shield`, `despawn`, `envoy_shield`, `life_threshold`. The Maven's `client` half reacts to `recreating` by
adding `…/Maven/brain/revive_maven/revive_maven.epk` — i.e. the Maven has an "I am being revived by the
brain" visual state. *(The two facts — brain cannot die, Maven has a `recreating` state whose effect pack is
named `revive_maven` — are `read-in-build`; that they constitute "the brain revives the Maven for the
enraged phase" is `inferred-from-caller`.)*

### 4.3 The summon graph — what can and cannot be established

**`SummonedSpecificMonsters` has exactly five rows naming a Maven monster** (`read-in-build`):

```
_row 527  Id 544  MonsterVarietiesKey 9036  GameObjectRegisterKey 147  __col16 1         -> TheMavenMapChillOrb
_row 528  Id 545  MonsterVarietiesKey 9037  GameObjectRegisterKey 147  __col16 1         -> TheMavenMapDegenOrb
_row 529  Id 546  MonsterVarietiesKey 9038  GameObjectRegisterKey 147  __col16 1         -> TheMavenMapVolatileOrb
_row 530  Id 547  MonsterVarietiesKey 9039  GameObjectRegisterKey 147  __col16 1         -> TheMavenMapBeamOrb
_row 532  Id 549  MonsterVarietiesKey 9040  GameObjectRegisterKey 147  __col16 1  __col13 20 -> TheMavenMapBeamOrbSmall
```

All five carry `SummonEffect` empty and the same `GameObjectRegisterKey 147`; **the table contains no
parent**. `SummonedSpecificMonstersOnDeath` has **no** row for any Maven monster. So the summon table
establishes only *that* five Maven's-Orb varieties are summonable, not *who* summons them.

The summoner is inferable from the granted-effect names instead (`inferred-from-caller`; `read-in-build` for
the names): `TheMavenMap`/`TheMavenMapSupporter` (rows 9026/9027/9028) are granted
`3574 SSMMavenMapChillOrbs`, `3575 SSMMavenMapDegenOrbs`, `3576 SSMMavenMapVolatileOrbs`,
`3577 SSMMavenMapBeamOrbs` — four `SSM`-prefixed skills matching the four orb monsters one for one.

**The daemons and the brain are in no summon table at all.** Rows 9023 `MavenBrainOrbitDaemon`,
9024 `MavenBrainVoidsandDaemon`, 9025 `…Gauntlet_`, 9022 `MavenBrainBossGauntlet_` appear in no
`SummonedSpecificMonsters` row, no `SummonedSpecificMonstersOnDeath` row, and no area boss list. That is
consistent with the brain being place-time (it is listed on the area) and the daemons being produced by the
brain's own projectile/beam skills, but the client records **no edge** for either.

Establishable graph:

```
WorldAreas 1797 "Absence of Mercy and Empathy"  (lvl 84, topology MavenHub_alt)
 +-- Bosses_MonsterVarietiesKeys 9018  TheMaven        -- globals.maven_boss -- (client visual state only)
 +-- Bosses_MonsterVarietiesKeys 9021  MavenBrainBoss  -- globals.brain_boss --
        |   Functions: maven_boss_start_rings / maven_boss_stop_rings  (DispatchRulesetEvent)
        |   set_cannot_die = 1, immobile
        +--> arena rings: mavenplatform_1/2/3
             (globals.inner_ring / middle_ring / outer_ring / rings, shared state "forcefield")

MonsterVarieties 9026 TheMavenMap / 9028 TheMavenMapSupporter   (map-support form, not the arena)
 +-- 3574 SSMMavenMapChillOrbs    --> 9036 TheMavenMapChillOrb     (SummonedSpecificMonsters 527, reg 147)
 +-- 3575 SSMMavenMapDegenOrbs    --> 9037 TheMavenMapDegenOrb     (528)
 +-- 3576 SSMMavenMapVolatileOrbs --> 9038 TheMavenMapVolatileOrb  (529)
 +-- 3577 SSMMavenMapBeamOrbs     --> 9039 TheMavenMapBeamOrb      (530)  + 9040 ...BeamOrbSmall (532)

9023 MavenBrainOrbitDaemon    -- no edge --  grants 11757 Explode + 11758 ExplodeEnraged (same entity)
9024/9025 MavenBrainVoidsandDaemon -- no edge --
9019/9020 TheMavenEnraged_ / ...Gauntlet -- no edge -- (not in any area, pack or summon table)
```

### 4.4 `effect.EASMavenBossNewMonsterWave` / `effect.EASMavenSpawnKeystoneBoss`

`read-in-build` via `re.db`.`resource_entity` (`Agents/docs/re/resource.json`):

```
effect.EASMavenBossNewMonsterWave   GrantedEffects ActiveSkill 1248  Animation 34  CastTime 2500  Attribute 4
effect.EASMavenSpawnKeystoneBoss    GrantedEffects ActiveSkill 1249  Animation 35  CastTime 2500  Attribute 4
effect.EASMavenBossHeal             GrantedEffects ActiveSkill 1130  Animation 23  CastTime 2500
effect.EASMavenMapSpawnClone        GrantedEffects ActiveSkill 1247  Animation 66  CastTime 2500
effect.EASMavenMapBossDecayBuff     GrantedEffects ActiveSkill 1246  Animation 23  CastTime 2500
effect.EGMavenMapSpaceVines         GrantedEffects ActiveSkill 1357  Animation 27  CastTime 2500
effect.MavenBrainOrbitDaemonExplodeEnraged  GrantedEffects ActiveSkill 284  CastTime 750
```

Both `EASMavenBossNewMonsterWave` and `EASMavenSpawnKeystoneBoss` are in the **`TheMavenMap` /
`TheMavenMapSupporter`** skill list (rows 9026/9027/9028), **not** the arena Maven's and **not** the
brain's. So they belong to the map-support form (§5), not to the arena fight. In `re.db` they have no
`implemented-by` code anchor (no function body found), so what they spawn is **not-established** beyond the
names.

---

## 5. The Maven's map-support role

### 5.1 The rows

`read-in-build`, `MonsterVarieties`:

| | 9026 `TheMavenMap` | 9027 `…MapSupporterGauntlet` | 9028 `TheMavenMapSupporter` | 9029 `…ProvingGrounds` |
|---|---|---|---|---|
| `MonsterTypesKey` | 2986 `TheMavenMap` | 2986 | 2987 `TheMavenMapSupporter` | 2986 |
| `MovementSpeed` | **0** (absent) | **0** (absent) | 40 | **0** (absent) |
| `ObjectSize` | 4 | 4 | 2 | 4 |
| `BossHealthBar` | **0** (absent) | 0 | 0 | 0 |
| `LifeMultiplier` | 1200 | 1200 | 1200 | 1200 |
| `BaseMonsterTypeIndex` | `…/TheCollector/TheCollectorMap` | `…/Gauntlet/TheCollectorMapSupporter` | `…/TheCollector/TheCollectorMapSupporter` | `…/TheCollector/TheCollectorMap` |
| `ACTFiles` | `…/TheCollectorMap.act` | same | `…/TheCollectorMapSupporter.act` | `…/TheCollectorMap.act` |
| `AOFiles` | `TheCollector.ao` | `TheCollector.ao` | `TheCollectorSupporter.ao` | `TheCollector.ao` |
| `ModsKeys` | `[4134,4686,23585,6883,23348]` | same | `[…,37405]` | `[4134,4686,23585]` |
| `GrantedEffectsKeys` | 12 entries | same 12 | same 12 | 11 (no `8216`) |

So the brief's "`MovementSpeed 0` and no boss bar" is right for 9026/9027/9029, but **9028
`TheMavenMapSupporter` has `MovementSpeed 40` and `ObjectSize 2`** — there are two distinct supporter
variants, `ACTFiles` differs between them, and only 9028 uses `TheCollectorSupporter.ao`.

The shared 12-skill list (`read-in-build`):

```
8215 EASMavenBossNewMonsterWave   8207 EASMavenBossHeal
10617 MavenMapQuickGuardAlly      9722 EGMavenMapSpaceVines
8214 EASMavenMapBossDecayBuff
3574 SSMMavenMapChillOrbs   3575 SSMMavenMapDegenOrbs   3576 SSMMavenMapVolatileOrbs   3577 SSMMavenMapBeamOrbs
5901 FaceLastTarget               11769 EASMavenMapSpawnClone   8216 EASMavenSpawnKeystoneBoss
```

### 5.2 What that kit does

The `.ot` for 9026 (`thecollectormap.ot`, `read-in-build`) is a stationary, non-cheatable prop-like body:

```
Stats { set_immune_to_cheats = 1 }
Actor { basic_action = "ChangeToStance2" }
Pathfinding { immobile = true }
Positioned { blocking = true }
StateMachine
{
	define_shared_state = "addepk; removeepk; collision = 1;"
	on_state_collision_0 = { RemoveCollidability(); }
}
client
{
	StateMachine
	{
		on_state_addepk_1    = { clone.AddEffectPack( '…/Maven/buffs/cosmic_double/EPKs/cosmic_double_fadein.epk' ); }
		on_state_removeepk_1 = { clone.RemoveEffectPack( '…/Maven/buffs/cosmic_double/EPKs/cosmic_double_fadein.epk' ); }
		on_state_addepk_2    = { clone.AddEffectPack( '…/Maven/buffs/cosmic_double/EPKs/cosmic_double_fadeout.epk' ); }
		create_state_collision_0 = { RemoveCollidability(); }
	}
	Preload
	{
		preload_buff_visual = "maven_clone_visual"
		preload_epk = "…/Maven/buffs/cosmic_double/EPKs/cosmic_double_fadein.epk"
		preload_epk = "…/Maven/buffs/cosmic_double/EPKs/cosmic_double_fadeout.epk"
		preload_epk = "…/Maven/buffs/infused_weapons/power_up.epk"
		preload_epk = "…/Maven/buffs/heal/beam/heal.epk"
		preload_epk = "…/Maven/buffs/infused_weapons/player_debuff.epk"
		preload_misc_beam = "MavenMapGuardBeam"
		preload_misc_beam = "MavenMapSpaceVines"
		preload_misc_beam = "MavenMapHealBeam"
		preload_misc_beam = "MavenMapInfusedWeaponBeam"
	}
	Animated { on_event_teleport_out_for_flying_exit_01 = { AddEffectPack( '…/memory_game/teleport/tele_out.epk' ); } }
	Life { on_spawned_alive = { AddEffectPack( '…/Maven/bodyfx/alive.epk' ); } }
}
```

Note `clone.AddEffectPack` — the effects are applied **to a clone**, and `preload_buff_visual =
"maven_clone_visual"`. `TheMavenMapSupporter` (9028) has the identical client block but drops the `collision`
state and `set_immune_to_cheats`, and adds `base_phasing_without_visual = 1`.

The kit reads as: **she buffs and protects the map's boss, and spawns adds/clones/orbs around it** —
`EASMavenBossHeal` (`…/buffs/heal/beam/heal.epk`), `MavenMapQuickGuardAlly` (`MavenMapGuardBeam`),
`EASMavenMapBossDecayBuff`, `MavenMapInfusedWeaponBeam` + `…/buffs/infused_weapons/power_up.epk` and
`…/player_debuff.epk`, `EGMavenMapSpaceVines` (`MavenMapSpaceVines`), `EASMavenMapSpawnClone`
(`maven_clone_visual`), `EASMavenSpawnKeystoneBoss`, `EASMavenBossNewMonsterWave`.

`MavenDialog` corroborates each of these one for one (`read-in-build`):

| `MavenDialog` `_row` / `Id` | matches |
|---|---|
| 23 `MavenHealSkill` | `EASMavenBossHeal` |
| 24 `MavenGuardSkill` | `MavenMapQuickGuardAlly` |
| 25 `MavenSpaceVines` | `EGMavenMapSpaceVines` |
| 26 `MavenSpaceInfuseWeapons` | `…/buffs/infused_weapons/*` |
| 27 `MavenDamageReductionOrbs` | `SSMMavenMap{Degen,Volatile}Orbs` |
| 29 `MavenChasingOrb` | `SSMMavenMapChillOrbs` / `…BeamOrbs` |
| 31 `MavenBossClone` | `EASMavenMapSpawnClone` |
| 32 `MavenSpaceCharges`, 33 `MavenVoidZones` | identical `TextAudio` ids `9129/9687/10023/10321/10656` — one line reused |
| 34 `MavenAoE`, 35 `MavenProjectiles` | — |
| 53 `MavenKeystoneSummonBosses` | `EASMavenSpawnKeystoneBoss` |
| 22 `MavenReleaseBossIntoArena` | — |
| 20 `MavenIntroMultiBossArena`, 21 `MavenOutroMultiBossArena` | witnessed multi-boss arenas |
| 18 **`MavenWitnessPhaseTransition`** | the phase-transition line (§2; text not resolvable — see §6) |
| 51 `MavenAllPlayersDead`, 52 `MavenAllBossesDead` | — |

### 5.3 The witnessed-map flow, as the strings state it

`read-in-build`, `ClientStrings`:

- `_row` 5596 `MapDeviceWindowMavenOptionPopup` — *"Call the Maven to witness and affect this map's boss
  encounter."*
- `_row` 5665 `MapDeviceWindowMavenOptionPopupActive` — *"The Maven will witness and affect this map's boss
  encounter. Defeating the boss encounter will allow the Maven to replicate the fight in her own realm."*
- `_row` 5606 `AtlasMapCollectedNotification` — *"{0} Completion Witnessed by the Maven"*
- `_row` 5561 `AtlasPopupMapCollected` — *"The Maven currently holds a re-creation of this map's Boss."*
- `_row` 5650 `MapStashWitnessedByMaven` — *"Witnessed by The Maven"*
- `_row` 4641 `MavenErrorMapAlreadyCollected` — *"The Maven has already witnessed this Map's boss encounter"*
- `_row` 6137 `AtlasProgressPopupMavenInfo` — *"Defeat Tier {0}+ map bosses while the Maven is present in
  order to receive her invitation"*
- `_row` 5593 `AtlasProgressPopupMaven` — *"Maven Progress: {0}/{1}"*
- `_row` 4638 `MapDeviceWarningNotEnoughCollectedMapsForMaven` — *"The Maven has not witnessed enough Map
  Boss Encounters from {0}. {1}"*
- `_row` 892 `ItemDescriptionMavenAlteration` / `_row` 906 `ItemFunctionMavenAlteration` — the Maven's Beacon
- `_row` 1993 `MavenPortalsDisabled` — *"The Maven's power prevents the use of portals."*
- `_row` 5604 `ItemDisplayMavenVoidAreas` — *"The Maven must Witness"*
- `_row` 5611 `MavenEnragedDefeated` — *"kill The Maven"*

**Correction to the brief's framing.** The supporter is not "the Maven appearing *after* the witnessed boss
dies". The pieces put her **in the map during the boss fight**: she has a heal, a guard, an infuse-weapons
buff, a debuff and a decay on the map boss — all of which only matter while the boss is alive — plus
`on_spawned_alive` body FX and a `teleport_out_for_flying_exit_01` exit. The *witness record* is what happens
when the boss dies (`AtlasMapCollectedNotification`, `AtlasPopupMapCollected`). So: supporter = present
during, kills recorded after. The "appearing after the boss dies" ordering is **not supported** by any
client row read here.

`MavenFights` is the *invitation* side of the same loop: `WitnessesRequired` (3–10) counts the witnessed
encounters, `WitnessAreas` names *which* encounters count (specific guardians for the six `Void*`
invitations, free choice for the five `Atlas*` ones), and `BaseItemType` is the invitation item the player
earns. The arena (`MavenBoss` 1797) is where the *replicated* fights happen — carried by the area's boss
list, not by `MavenFights`.

---

## 6. Not established

1. **The phase sequence itself** — count, order, and the trigger of each phase. No client artefact encodes
   it; `StateMachine` on the Maven is `{}`, and `Rulesets` row 112's content columns are `[]`.
2. **What the four `f32` in `S→C 0x02c9` sub-id 0 mean**, and what the constant `0x3d20d97c` written to
   `+0x64` by sub-tag 2 ("start rings") represents. The reader stores them at `+0x5c/+0x60/+0x64/+0x68` and
   mirrors `+0x68` into `+0x6c`; no reader of those offsets was located here.
3. **Whether 9018 → 9019 is a kill-and-spawn, an in-place variety swap, or a brain-driven revive.** No client
   row links them (§3.5). `monster_contacts` / `monster_takehit` mention 9019 but are project-derived.
4. **Which monster spawns in `UberMavenVault` (285).** The area has no `Bosses_MonsterVarietiesKeys` and no
   `MavenFights` row references it; the spawn is a ruleset action.
5. **The instance area level of an invitation fight.** `WorldAreas.MavenBoss.AreaLevel = 84` vs
   `MavenFights.AreaLevel` 73–83; nothing binds them.
6. **`MavenFights.__col3` (974–983), `__col8` (2333/2334), `__col11` (2297–2304, 2348–2350)** — none resolve
   into `WorldAreas` or `BaseItemTypes`. `__col9` resolves into `WorldAreas` but with implausible targets
   (`MapWorldsPen` lvl 69 etc.), so it is treated as unresolved. The `MavenFights` → arena link is therefore
   absent from resolvable columns.
7. **The text of `MavenDialog` row 18 `MavenWitnessPhaseTransition`** (and every other Maven line). The
   `TextAudio` ids (e.g. 9016/9515/9897/10203/10596) point at a `TextAudio` table that is **not present in
   `client.db`** (`no such table: TextAudio`). The row name is `read-in-build`; the spoken line is not.
8. **The parent of the five `SummonedSpecificMonsters` orb rows** (`GameObjectRegisterKey 147` has no table in
   `client.db`; neither `GameObjectRegister` nor `MonsterGameObjectRegister` exists).
9. **How `MavenBrainOrbitDaemon` (9023) / `MavenBrainVoidsandDaemon` (9024/9025) come into being** — no area
   list, no summon row, no on-death row.
10. **What `effect.EASMavenBossNewMonsterWave` and `effect.EASMavenSpawnKeystoneBoss` actually spawn** — named
    skills with no `implemented-by` code anchor in `re.db`, and the summon tables record no edge.
11. **The arena's room graph.** `area_topology_transitions` rows for topology 2530 name `MapBarrows/tomb_*`
    rooms and for 2529 name `MapCemetary/despair_boss.arm`; neither is consistent with `master_alt.tsi` /
    `master.tsi`. Treated as unreliable; the ring layout in §1.6 comes from the `.ot` object graph, not from
    that table.
12. **`AtlasExileBossArenas` / `AtlasExileInfluence` have no Maven row** — a deliberate negative, recorded so
    it is not re-derived: the Maven is not one of the four Atlas Exiles in this build, and those tables
    describe Conquerors only.
