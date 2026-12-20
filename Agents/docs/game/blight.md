# Blight & Blight-ravaged (Uber-Blight)

Server implementation of Path of Exile 3.29.3c Blight (`Modules/Core/Content/Blight/`), equipment-granted passive allocation (`Modules/Core/Game/Passive/AnointPassives.cs` + `ItemAnoints.cs`), `0x1421347c0` mission-room shuffle (`DungeonLayout.cs`), and Reflective Oil routing (`StashRules.cs`).

## Architecture & data notes

- **Blighted / Blight-ravaged Map launch (`AtlasNode 144`, `DungeonLayout.cs`, `BlightEncounter.cs`):**
  - The 3.29 client activates Blighted/Blight-ravaged maps on `AtlasNode 144` (`BlightedMap`, `HASH16 = 0xf0bc`, `MapDeviceLayout = 4`) and only accepts extra fragments with `MapFragmentMods.__col8 == 1` (Sacrifice/Mortal fragments; Scarabs are rejected).
  - `ExtraTerrainFeatures.cs` emits `("BlightEncounter", 7)` for `is_blighted_map` (matching the real client); `DungeonLayout.cs` ports `0x1421347c0`'s partial forward Fisher-Yates shuffle when `share < waiting.Count` so layouts stay in sync with the client without throwing.
  - `BlightEncounter.Place` selects **one** pump closest to the walkable center (falling back to a central walkable cell when a layout places 0 `BlightPump` rooms), and `MakePlan` falls back to standard `BlightTopologies` if tight indoor geometry cannot lay `BlightedMapTree1`.
  - `BlightChests.MakeBlightedMap` populates `MapKey.Area` on `MapKeyTier1..16` Blighted/Blight-ravaged drops so the tooltip names the layout and `OnMapOpening` opens that layout with `UsesAtlas = false`, `BossOption = 0`, and `map_item_level_override = 85` for `UberInfectedMap__`. Natural map monsters are suppressed whenever `Stat.MapNukeEverything` (`10209`) is present (`Monsters.cs` / `Monsters.Population.cs`).
  - The client refuses a Blighted map without `MapKey.Area` on the Blighted Lands node ("The device requires a map": its mode-13 check `0x141d53480` takes the layout from the map key, else from the selected node, which has none). `BlightChests.GiveDeviceMapsALayout` (`InventoryChanged` on the map device row, and `MapDeviceOpened` for one already saved in the device) gives such a map (saved before drops got a layout, or given the implicit by a command) a random normal layout when it goes into the device, and resends it.
- **Client `LeagueQuestFlags` gates (`BlightTables.cs`, `BlightCassia.cs`, `BlightEncounter.cs`):**
  - `LQF 372` (`BlightEncounterComplete`): required by `NPCTalk.__col16` for Sister Cassia's `"Anoint Items"` (rows `2181`/`2197`/`2209`) and `"Invite to Hideout"` (rows `2180`/`2196`) menu entries.
  - `LQF 373` (`BlightQuestReceived`): required by `BlightPump.ot` (`Targetable.required_league_quest_flag`) so the Ichor Pump can be clicked to start the encounter.
- **Boss life formula (`BlightWaves.ComputeBossLife`):** `BlightBossLifeScalingPerLevel.MoreLife` is negative for area levels 73–84 (`-107` to `-1494`). In 3.29.3c it offsets `MonsterMapBossDifficulty.BossLifePercentIncrease`; summing both yields `+256%` at level 68 up to `+552%` at levels 81–85. Never apply `BlightBossLifeScalingPerLevel.MoreLife` standalone.
- **Build phase (`BlightEncounter.BuildFrames`):** 20 s (606 frames) from the pump's start to the first wave, as a retail 3.30.0e defence showed (20.0 s HUD timer, a 20 s countdown). ESTIMATED for 3.29.3d: no 3.29 countdown capture; an older official defence had its first monster after 758 frames (25 s). The visible countdown is a Generic mission timer (S→C 0x0163 type 1, 20 s) sent once with the start snapshot, as retail does (3.30.0e 0x016b `01 00000014`); the client counts it down. Fast-forward hides it (0 s, ESTIMATED: not captured) and a player who joins mid-build gets the seconds left.
- **Area stats (`BlightEncounter.AreaStats`):** Reads `InstanceState.KeptAreaStats` first (then `MapModsOf`) so Atlas passives are never double-counted with `AreaLeagueStats`.
- **GGG `BlightTowers` table quirks (handled in `BlightTowers.cs`):**
  - Row 9 (`LightningStormTower`): `StatsKeys[1]` (`10654`) and `StatsKeys2[1]` (`10596`) are swapped relative to ring mod `21529` (`BlightLightningstormTowerRangePlusPct = 10596`).
  - Row 19 (`TemporalTower`): `StatsKeys` has 6 entries vs 5 in `StatsKeys2` (`12355` belongs to Stone Gaze).
  - Row 14 (`BuffPlayersTower`): references `17745` rather than `17747`.
- **Tower skill pipeline (`BlightEncounter.cs`, `BlightTowers.cs`):**
  - Towers register `GrantedEffects` at `0x4100+` (disjoint from the `0x4000..0x401f` monster kits) indexed by Empowering tier `0..3` (`base` / `_buff1..3`).
  - `EmptyAction*` combo towers (`Fireball Mk I..III` `8080`, `Freezebolt` `8081`) start their parent clip via `S→C 0x01cd` and dispatch their tier-matched child projectile via `S→C 0x01ce` (`InstantAction(..., triggered: true)`). `LightningStormTower` fires its primary tiered skills (`1505..1508`) directly with no dangling `EmptyActionSkillId`.
  - Damage towers hit with their damage skill's `GrantedEffectStatSetsPerLevel` damage at the area level (`BlightTowers.DamageSkills`, scaled by `GolemData.TrySkill`): Fireball Tower Mk III explodes for 44,477–66,716 at level 68. Fireball Towers cast every 3 s (`EmptyActionBlightFireballTower` cast time).
  - `BlightTowerSummonedAirSupportRank4` sets `visible = 1`; Unique Blight Bosses set `blight_boss = 1`; failed encounters set `encounter_failed = 1`; lane monsters keep `shape = null` and `March` respects `BusyUntil`. Lane monsters have no leash anchor (`SpawnAnchor = default`), and a last-leg monster stopped short of the pump walks on to it (`NextLaneStep`).
- **Same-type lane resistance:** Cold, Lightning, Physical, and Fire lanes take `-99%` less damage and ignore control from matching tower families (`Mods 21478..21481`), bypassed by Freezebolt (`10585`), Shock Nova (`10591`), and Flamethrower (`10649`) ring anoints, and by Meteor Burning Ground (`12350`).
- **After the defence:** every foundation and tower left gets the `BlightTower.ot` shared state `encounter_done = 1`
  (a tower still rising stands built, and no raising step follows), so the client offers no build or upgrade menu once the
  pump has won or lost.
- **Tower chests vs reward chests (`BlightChests.cs`):** `BlightTowerChestRank1..4` (`Chests 1772..1775`) fall back to `Metadata/Chests/BlightTowerChest` (8 components, no `Transitionable`) and are spawned only by Atlas notable **Templar Ingenuity** (`map_blight_towers_are_chests`). Regular `"Blight"` lanes use `BlightMushrunes` / `MushrunesUber` / `MushrunesBlightRavaged` / `BlightInfectedMapsT1..T16` (`1750..1771`) with `TransitionState` clamped to `info.States`. A reward chest's rolled loot goes through `GameEvents.ChestDrops` (kind `chest`, the chest's type id) before it is placed, as other containers' does.
- **Atlas Keystone `Cassia's Pride`:** `PassiveSkills` row `4794` emits `atlas_keystone_cassias_pride = 1`; `BlightEncounter.OnOutgoingDamage` (`-75%` player damage) and `BlightTowers.StepTowers` (`+300%` more tower/minion damage) handle it directly.
- **Anointing & Oil Extractor (`BlightAnointing.cs`, `AnointPassives.cs`):**
  - Sister Cassia's `BlightCraftingWindow` opens via `S→C 0x007b` kind `0x28` (screen table `0x142fcd610`), accepts `C→S 0x00f4` Ctrl+click quick-move and `C→S 0x026b` craft (`target = 0` for Cassia window rows 36/37, or Blight stash tab inventory id for personal/guild stash tabs).
  - Supports all 576 `BlightCraftingRecipes`: Amulets & 7 `BlightCraftingUniques` (incl. 31 Prismatic Oil recipes & **Worship the Blightheart**, cap 2 on Cowls, cap 4 on Stranglegrasp), Rings (91 recipes), and Blighted (cap 3) / Blight-ravaged (cap 9, max 3 same) maps including 3.29 `MapKeyTier*` items. Corrupted items require **Tainted Oil** (`UseType = 1`); Mirrored items require **Reflective Oil** (`UseType = 2`, Blight tab cell `78`).
  - **Oil Extractor** (`CurrencyExtractOil`, `Action = "extract_oil"`, `C→S 0x0071`) works on identified non-mirrored anointed Amulets, Rings, and Blight Uniques (including corrupted targets; refuses maps, worn/locked/vestigial items, and trade/unauthorized guild stash), destroys the item, and returns one random recipe oil.
- **Blight Uniques (`BlightSpores.cs`):** **Breathstealer** spawns 10 s weighted `BlightedSporeAuras` spores joined directly to `BuffDefinitions.StatsKeys` on rare kills; **Sporeguard** creates Fungal Ground on kill (reading `IsLocal = 1` `local_display_trigger_level_x_create_fungal_ground_on_kill` from active equipment) & while stationary and triggers mitigated 10% Chaos corpse explosions (`ChaosExplosionAo`); **Worship the Blightheart** treats Consecrated Ground as Fungal Ground.

## Open client-verification items

Pending `Client/Game.exe` RE and live capture (`scripts/dev/live.ps1` + `logs\`):

1. Exact field layout of Blight HUD packets `S→C 0x0266`–`0x0269` (dispatcher cases `0xc7`–`0xca`).
2. Live confirmation of `C→S 0x0264` (2 B Fast-Forward) and `S→C 0x026c`–`0x026d`.
3. `BlightPortal` / `BlightPathway` `.ot` state names and `Beam` flags.
4. Remaining tower-family cast/buff visuals (live-verified on 3.29.3d: Hideout/wild Cassia, `0x007b kind 0x28` + `0x026b` Amulet/Map anointing, `0x0071` Oil Extractor, `AtlasNode 144` `0xf0bc` Blighted Beach/Cells `.dgr` & Blight-ravaged Beach launches, `Fireball`/`Shock Nova` towers, and regular map + `Blight Scarab` full victory + `Blight Cyst` oil drops).
