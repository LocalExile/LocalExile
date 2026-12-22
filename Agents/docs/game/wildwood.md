# Viridian Wildwood (Core 3.29)

Core PoE 3.29 Viridian Wildwood encounter in `Modules/Core/Content/Wildwood/` and
`src/GameServer.Data/Terrain/Generation/AzmeriGeneration.cs`.

## Terrain (`AzmeriPlugin`)

- `TerrainPlugins` row `"AzmeriPlugin"` (wire code `17645` / `0x44ed`) carries a 5-byte `0x001d` plugin state:
  `[u8 room0, u8 room1, u8 room2, u8 room3, u8 hasIntroTunnel]`.
- `AzmeriGeneration` queues `AzmeriLeagueArea` (`woods_01..05.tgr`, 48x48 tiles, 1 `entrance` + 4 `clearing` nodes)
  and optionally `AzmeriLeagueIntroTunnel` (`tunnel.dgr`) when byte 4 is non-zero.
- Before `.tgr` preparation, the 4 `"clearing"` nodes are popped from the back of the collected node list and assigned
  the `AzmeriFeatureRooms` `.arm` paths for bytes `0..3` plus `"accessible"` and `__col3` extra tags.
- Core 3.29 rolls only the 46 non-NPC, non-boss `AzmeriFeatureRooms` rows (excluding 3.23 NPC rows `0..2` and King
  rooms `20..21`).

## Protocol (`AzmeriRules`, `Rulesets` row `145` / `0x91`)

- Attached via `GameEvents.AreaRuleset` in `0x001d` whenever the layout contains an `AzmeriWoods` sub-area.
- `S->C 0x02c9` modes:
  - `0`: snapshot (`i32 x, y`, `u32 remainingFuel, maxFuel`, LSB-first `featureroom` revealed bitset, `u8 burstCount`
    + bursts, `u16 compressedLen` + raw LZ4 block of `(tileW*4) x (tileH*4)` darkness bytes).
  - `1`: fuel update (`u32 remaining, max`; increasing fuel triggers the client refuel glow).
  - `2`: wisp wallet (`3 x u16 LE`: `[Wild/Voodoo, Vivid/Warden, Primal/Primalist]`).
  - `3`: tracked light entity ID (`u32 LE`).
  - `5`: light burst (`i32 x, y, radius`, `f32 duration`).
  - `6`: exit dispersal swirl VFX (`i32 x, y`, `3 x u16 LE [Wild, Vivid, Primal]`).
  - `7..9`: client darkness presentation flags.
- `S->C 0x001e` `"azmeri_register_big_threat"` registers notable clearing bosses.
- `C->S 0x02ca` sub-id `0` (`[0, u32 LE entityId, u8 dustType]`) commits `AzmeriDustConverter` selections.
- Wire vs `MapWisps` order: `AzmeriWoodsDustType` wire order is `[0=Wild/Voodoo, 1=Vivid/Warden, 2=Primal/Primalist]`,
  while `MapWisps.Kinds` is `[0=Vivid/Warden, 1=Wild/Voodoo, 2=Primal/Primalist]`. Use `AzmeriRuleset.ToMapWispsOrder`.

## Core 3.29 Rules & Mod Hooks

- Natural Twisted Burrow spawns default to T16+ maps (`areaLevel >= 83`, 8% base chance; configurable in
  `settings.json`, forced via `Game_LEAGUE_CHANCES=Azmeri=100` or `Stat.MapAzmeriLeague`).
- A natural burrow is placed in the map's starting area, about 75 cells from the arrival portal on reachable open ground
  (farther out when the start is a tunnel), avoiding area transitions and other encounter/monster cells. The entrance
  transition and the interior exit portal are created awake (`0x02bb` blob flag with `wake: true`) so the client can
  target and click them. Clearing monster pools include only `Supported` varieties, so an unsupported `.ot` type cannot
  abort the interior build on entry (for example `FallenSplit` while its commented-out `StateMachine` is misparsed).
- Sacred Wisp fuel drains only when uncovering new darkness cells (no timer); enemies in unrevealed darkness are
  immune and held; standing outside revealed light stacks `azmeri_darkness_debuff` (Ebon Affliction) and banishes at
  10 stacks.
- Exiting seals the Twisted Burrow permanently, closes any town/hideout portal opened inside the Wildwood, plays Mode
  `6`, and disperses collected wisps into `MapWisps` (stacking with Scarabs).
- Core clearings provide Funerary Altars (10 Processions, cleared on death), Nameless Shrines (5-minute buffs), Omen
  Cairns, Forest Caches/Eggs/Trophies/Tubers, Wells, Wisp Conversion Trees, and native Wildwood monsters dropping
  *The Trickster's Smile*, *The Flawed Refuge*, and *Nametaker*.
- `WildwoodEvents` (`RollOverride`, `RoomSelection`, `ClearingPopulated`, `WispsDispersed`, `GetWisps`,
  `TrySpendWisps`) and `VendorsModule`'s `"BuyAzmeriItems"` route let external mods layer 3.23 Affliction NPCs,
  shops, and campaign spawns without duplicating core code.
