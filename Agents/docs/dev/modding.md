# Mods

Mods are content that each user opts into: `Mods/` is gitignored, and Waypoint installs them. A mod
changes how modules, leagues or the framework behave, or gives the user tools for development, testing and practice (GM
commands, teleports, every MTX owned), or is a league's own content. A GGG-like server needs no mod: the current game is
[modules](modules.md). Which layer a change belongs in: [AGENTS.md](../../../AGENTS.md) ("What goes where").
A mod is a C# assembly, or loose `.cs` files, the Gateway loads from `Mods/Binaries/<id>/` while it runs, and reloads when its
files change, without a rebuild or restart of the Gateway. A mod reaches what a module reaches: `GameServer.Modding`, and the
Gateway, Core and the Game module, which are public, so it can alter the game as fully as a [module](modules.md). It runs in
every league, or only in the leagues that list it ([Leagues](#leagues)).

What is built and what is planned: [status](../../status/setup-and-tooling.md) ("Mods"),
[roadmap](../../roadmap/setup-and-tooling.md) ("Mods").
Code: `src/GameServer.Modding/` (the loader contract and host services), `src/GameServer.Gateway/Modding/ModHost.cs`
(loading), `ModLoadContext.cs`, `ModScripts.cs` (scripts), `GameEvents.cs` (the hooks, and what each owner holds),
`Program.Mods.cs` (what the Gateway shows a mod).

## A mod's folder

```
Mods/Binaries/<id>/
  mod.json      { "id": "<id>", "version": "1.0.0", "kind": "feature", "depends": [], "assembly": "<id>.dll", "enabled": true }
  settings.json what can be tuned, when it has settings (Settings)
  <id>.dll      the mod (and its .pdb, for line numbers in its errors)
  ...           other assemblies it ships, its own files
```

- Every field of `mod.json` is optional. `id` must be the folder's name; `version` is free text (default `0`); `kind`
  is `feature` (default) or `script`; `depends` lists the ids that load first; `assembly` defaults to
  `<id>.dll`; `enabled: false` keeps it unloaded until `/mod_enable`; `leagues`, `conflicts` and `only` are below
  ([Leagues](#leagues)). Comments and trailing commas are allowed.
- A mod whose dependency is missing or failed does not load (`/mod` says which). It loads by itself once that
  dependency does.
- `Mods/Binaries/` is relative to the repository root, like `data/`, and gitignored. `Game_MODS_FOLDER` moves it;
  `Game_MODS=0` loads no mods.

## Leagues

A league or a game system that is not part of the current game is a mod that runs only where a league lists it, as a
module does. Any mod may bring leagues and world data, laid out as the repository's own.

```
Mods/Binaries/<id>/
  mod.json            { "id": "<id>", "leagues": "listed", "conflicts": ["<id>"], "only": ["<id>"], ... }
  Leagues/<Name>/     league.json, modules.json, Source/
  sql/updates/world/  world data: dated update files as the repository's own (databases.md, The updater)
```

- `"leagues": "listed"` (default `"all"`): the mod loads only when a league lists its id, in its `league.json`
  (`"mods"`) or the user's `data/league-modules.json` ([leagues](modules.md)), and runs only for those leagues'
  players, after their modules and before the mods of every league. One that no league lists says so in `/mod`.
- A listed mod may give league rules (`ProvideLeagueRules`), and any mod's entry class may be a module's (`IModule`):
  a module becomes a mod with its sources unchanged. Its user's settings move once, from `data/modules/<Id>.json` to
  `data/mods/<id>.json`. A mod with the id of a module, in any case, does not load (the module runs), nor does one
  named exactly as a league's folder (name a mod in lower case).
- Three optional `LeagueRules` settings support custom campaigns. `GemVendorsFollowLevel` limits progression tabs to
  gems usable at the current level on each shop open. `QuestRewardsAtAnyNpc` lets any NPC deliver a reward window
  opened by a module. `AscendancyChoiceInHideout` allows a first choice in a hideout after earning ascendancy points.
- `conflicts` and `only` are a module's [limits](modules.md), for what a league lists.
- A mod's leagues join the repository's when a server starts, and are [leagues](modules.md) in every way. A name is
  one league: the repository's own comes first, and a second is a log line.
- Leagues and world data are read at start: installing such a mod, or turning it on or off, needs a restart. Off, its
  leagues and the leagues that name it do not load: their characters are listed and cannot be entered. Such a mod
  still ships code and a `mod.json`. While a listed mod's new build does not load, its leagues run without it and
  its rules.
- A mod keeps what it saves in `data/mods/<id>/`, not in its own folder, which an update replaces.

## New areas

A mod may add areas: a copy of a game area (its tiles, rooms, topology and monsters) under its own id and name. The
client gets the area from the mod's LECE datpatch (a `WorldAreas` append cloned from the same area); the server from
`mod.json`. Both must hold the same row, or the client cannot enter it.

```
Mods/Binaries/<id>/
  mod.json            { "areas": [{ "id": "MapLeceBeach", "name": "Lece Beach", "copyOf": "MapWorldsBeach",
                                    "hash16": 61319, "overrides": { "AreaLevel": 70 } }], ... }
  files/              game files read before data/game-files.zip: the pack's path under it (files/Metadata/...)
  sql/updates/world/  server_level_areas (area_id, generated = 1): the Gateway generates the area
```

- `hash16` is the area's `HASH16`, the number the client and the server name it by: the one LECE gives the
  datpatch row (its content-row-map), 1 to 65535 and no other area's. `overrides` set `WorldAreas` columns of one
  value (numbers, strings, bools) by their names in `data/schema/schema.min.json`; `Id`, `Name` and `HASH16` come
  from the area's own fields.
- The server appends the areas, the mods in name order then each one's in its order, after the game's rows: to the
  `WorldAreas` the level generator reads (`GamePack`, `DatAppend.Areas`: each array copied; one shared with another
  row crashes the client, so the mod's datpatch row must own its arrays too) and to client.db (`ModAreaRows`, with
  the copy's rows of the atlas tables `area_transition_*` and `area_topolog*`, so `/goto` finds it). LECE appends
  the client's in its own order: the rows' indexes match when both list the same areas in the same order.
- A declaration that is not valid, an area whose id or HASH16 is another's, or one at another row in client.db than in
  the game files (a mod's own `files/Data/WorldAreas.datc64`) stops the server at start. Areas and `files/` are read at
  start only: a reload or `/mod_enable` takes effect after a restart. Turned off, a mod's areas leave client.db at the
  next start (`mod_areas` records what was applied); while client SQL updates are pending they are taken out first and
  put back after, so the game's rows keep their numbers.
- Travel to a mod area requires a matching `areaRowsDigest`. LECE 1.7.0 sends this field in the `__host`
  `ClientHandshake` on ruleset `0xA0`. A merged cache built with an older LECE lacks the field until the cache is
  rebuilt, for example by reinstalling the area mod.
  `ModAreaDigest` and LECE's `AreaRowsDigest` hash the appended `WorldAreas` rows in row order with SHA-256.
  Each row contributes its index, `Id`, `HASH16`, lower-case source area id and overrides sorted by lower-case
  column name. Display names and unrelated mod content do not count.
- When the server has mod areas, `LeceHandshake` replies with its own digest in `ServerHandshake.expectedAreaRowsDigest`.
  Mods still receive the handshake through the usual ruleset handlers. Without mod areas or a merged cache, only mods reply.
  `ChangeArea` refuses travel to a mod area if the last handshake omitted the digest or sent a different one.
  The map device checks before spending a portal so a refused guest cannot close the owner's map.
  Each area change opens a new connection. Until its handshake arrives, the player gets a retry message.
  Only a single `NMOD` frame on the host ruleset counts. Chat fallback and chunked `NMCK` messages cannot confirm
  the rows. On area-only servers a saved character can still log in there before the first handshake.
- Not copied: `area_topology_nodes` and `area_transition_connection_status` (nothing reads them yet), and no game area
  gets an exit to the new one: it is reached by `/goto` or a mod's own portal.
- A file in `files/` takes the pack's place, and a new path (a mod's own `.arm`, `.tgr`, ...) is read as well; the
  last mod in name order wins.

## Scripts

Loose `.cs` files in `Mods/Binaries/<id>/` and `Mods/Binaries/<id>/Server/` are compiled with Roslyn and cached on disk by
content and reference fingerprint (falling back to a private temporary disk copy when the cache directory is unwritable), so unchanged
scripts load without recompiling and saving one reloads it under the rules of [Reloading](#reloading) (about 0.4 s, plus a
second or two on a cache miss).

```csharp
// Mods/Binaries/ping/Server/ping.cs
public sealed class Ping : IMod
{
    public void Load(IModContext mod) => GameEvents.Command(mod.Manifest.Id, "ping", "/ping", (conn, args) => conn.Commands!.Reply("pong"));
}
```

- A script's folder needs no `mod.json`: without one its kind is `script`, its version `0`. With one, `depends` and `enabled`
  work as for any mod, and a `.dll` beside the scripts loads as well.
- Every file has the usings of `System`, `System.Collections.Generic`, `System.IO`, `System.Linq`, `System.Threading`,
  `System.Threading.Tasks` and `GameServer.Modding`, and nullable checks on. All `.cs` files in the mod root (shared) and
  `Server/` are compiled as one assembly (`Client/` is excluded).
- They compile against the framework, `GameServer.Modding`, the Gateway (whose types, `GameEvents` among them, are in the
  global namespace), `GameServer.Core`, the `.dll` files in the folder and the assemblies of the mods in `depends`.
- A compile error is the mod's reason in `/mod`, in the log and in chat (`file.cs(line,column): CS0000 text`, the first five).
  The mod stays unloaded until the file compiles. A script runs with the Gateway's rights, like any mod's assembly.

## Writing one

The official mods live in [LocalExile-Mods](https://github.com/LocalExile/LocalExile-Mods) (its `AGENTS.md` has the
layout and the rules); Waypoint's Browse panel installs them. A project mod's source goes in `Mods/Source/<id>/` (Waypoint
puts it there when the mod has no release); `src/GameServer.Modding/Mod.props`, which the root `Directory.Build.props`
imports for a project under `Mods/Source/`, builds `Server/<Name>.csproj` (or legacy `<Name>.csproj`) into `Mods/Binaries/<id>/` as `<id>.dll`, with the
`mod.json` and `settings.json` beside it, and compiles against `GameServer.Modding` without copying it. `Mods/` is
gitignored: what is in it is the user's.
To make a new one, copy a small mod of LocalExile-Mods (`itemquantity`: a `.csproj`, one class, `mod.json` and
`settings.json`), rename the folder and the `.csproj`, and set
the id in its `mod.json` to the new folder's name in lower case.

```csharp
public sealed class MyMod : IMod
{
    public void Load(IModContext mod)
    {
        string id = mod.Manifest.Id;
        GameEvents.Command(id, "hello", "/hello (says hello)", (conn, args) => conn.Commands!.Reply($"Hello, {conn.Character}"));
        GameEvents.Drops.Add(id, d => { if (d.Monster.Rarity == MonsterRarity.Unique) d.Items.Add("Exalted Orb"); });
    }
}
```

Every public class that implements `IMod` is created and its `Load` called once. One that also implements
`IDisposable` is disposed when the mod unloads.

## Settings

A mod or [module](modules.md) with something to tune declares it in `settings.json`, beside its `mod.json` or `module.json`;
one with nothing to tune has no such file. The declarations are LocalExile's and stay as shipped: what a user changes is in
their own file, `data/mods/<id>.json` (a module's `data/modules/<id>.json`), holding only the values they changed, so
`git pull` and a release update keep it. An editor such as Waypoint draws its form from the declarations and writes that
file; the mod reads both only through the host.

```json
{
  "version": 1,
  "renamed": { "multiplyBy": "multiplier" },
  "settings": {
    "multiplier": {
      "type": "number", "default": 10, "min": 1, "max": 100, "format": "multiplier",
      "label": "Item quantity", "description": "How many times as many items every kill drops."
    }
  }
}
```

```csharp
sealed record Choices(double Multiplier);

public void Load(IModContext mod)
{
    double multiplier = mod.Settings<Choices>().Multiplier;
    GameEvents.Drops.Add(mod.Manifest.Id, drops => drops.Quantity *= multiplier);
}
```

- `Settings<T>()` reads the user's values over the defaults into `T` by name (case does not matter); every declared setting
  has a value. `SaveSettings(values)` writes them as the user's (a chat command that changes one, as LocalExile-Mods' `fastcampaign`'s),
  leaving out those equal to their default, and refuses a value that does not fit.
- A change to `settings.json` or to the user's file reloads the mod (Reloading), and the new load reads them.
- A value that does not fit its declaration is logged (`[mods] <id>: setting <name> … its default … is used`) and its
  default used; a value no longer declared is logged and kept in the user's file. A declaration that is wrong, its
  default included, fails the load with `settings.json: …` as the reason.
- `version` is the declarations' own number; `renamed` moves a user's value from an old name to its new one.

| Type | Value | Its attributes |
|---|---|---|
| `bool` | `true` or `false` | |
| `integer` | a whole number | `min`, `max`, `step` |
| `number` | a number | `min`, `max`, `step` |
| `range` | `[low, high]`, low not above high | `min`, `max` (both ends), `of`: `integer` or `number` (default) |
| `choice` | one of its `options`, or of a `source` | `options` or `source` |
| `choices` | a list of those, each once | `options` or `source`, `minItems`, `maxItems` |
| `text` | text | `minLength`, `maxLength`, `pattern` (a regular expression the whole text matches) |
| `list` | a list of `item` | `item` (a declaration with no default), `minItems`, `maxItems` |
| `map` | an object of key to `value` | `value` (a declaration with no default), and `options` or `source` for its keys (any key without) |
| `group` | an object of its `settings` | `settings` (declarations, as the file's); its default is theirs, so it has none of its own |

Every setting has `type` and `default` (a group excepted), and may have:

- `label` and `description`, an editor's text; `unit` (`s`, `min`, `%`, `cells`, …); `format`: `percent` (0.15 shown as
  15%), `duration` (seconds shown as minutes and seconds) or `multiplier` (0.25 shown as ×0.25).
- `options`: values, or `{"value": …, "label": "…"}` for an editor's text.
- `source`: the game's values of a kind, checked once the game module is loaded: `area`, `monster`, `item`, `gem`,
  `stat`, `npc` or `quest_flag` (what the chat commands complete, and what `GameServer.Gateway values <kind>` lists).
- `when`: `{"<setting>": value, …}`, shown only while those settings have those values.
- `applies`: `now` (default: the reload), `nextArea` (the reload, but the player sees it in the next area) or `restart`
  (read once when the Gateway starts).
- `advanced`: `true` hides it behind an editor's advanced view.

## Hooks

There is one hook system, `GameEvents`, for modules and mods alike. A subscription names its owner, the mod's or module's
id (`mod.Manifest.Id`): `GameEvents.Tick.Add(id, (conn, seconds) => …)`. It returns a handle, but nothing has to keep it:
when the mod unloads the host releases everything its id holds, its subscriptions and its switches. A module's run only
in the leagues that list it, then a listed mod's; the other mods' run in every league, last.

| Event | When | Can change |
|---|---|---|
| `Command(id, name, usage, run)` | `/name args…` typed in chat; the Gateway's own commands win, then the first owner to take the name; `/commands` lists it | |
| `Tick` | the player tick, about 4 a second in an area (not while paused), with the game seconds since the last one | |
| `Packet(opcode)` | a C→S message with that opcode, before the Gateway's handler | `true` takes it: the Gateway's handler does not run |
| `AreaGenerated` | the area is ready: after the client's "area generated", with the monsters and objects placed | |
| `ObjectUse` | a click on an object the Gateway's own objects did not take | `true`: it was this owner's |
| `MonsterKilled` | a hostile monster died by the player's hand: before its experience and drops, right after them for a projectile's kill (a bow, a spell) | |
| `MonsterName` | a monster object is being created for a player (`variety`, `rarity`, `level`, `friendly`, current name) | return a non-empty name to override what the client shows |
| `OwnedKillCountsAsYours` | a monster dies to the player's minion, totem, trap, or mine | return `true` to credit the kill as the player's own (on-kill effects, charges, kill events) |
| `CorpseRaisable` | Raise Spectre / Raise Zombie / corpse-raising minion skills check a corpse (`player`, `corpse`, `family`) | `true` or `false` overrides eligibility; `null` keeps the game's default rules |
| `MonsterHitTaken` | a monster hit lands. `Incoming` gives damage by type before avoidance, `Taken` gives it after mitigation, and `Damage` counts life and energy shield lost | |
| `PlayerHitAvoided` | a monster attack is evaded, dodged, suppressed or blocked (under the combat lock). `How` names it; `Incoming` is the damage suppression prevented, the hit as it would have landed for a block (per type after resistances, damage taken and suppression, before the block's reduction), and empty for evade/dodge (no damage is rolled) | |
| `PlayerRecovered` | a player's life, mana or energy shield is recovered (`Pool` is `life`/`mana`/`energyShield`; `Amount` is what it gained, `Wasted` the part clamped off at the maximum; `Source` is the recovery scope: `regen`, `leech` (leeched, instant or over time), `recoup`, `onHit` (gain on hit, not leech), `onKill`, `onBlock`, `flask`, `esRecharge` (energy shield recharge only; its regeneration is `regen`), `skill`, else `other`; a tick's recovery is split by source, each source keeping its own rounding, and the amounts add up to the pool's change). Work that writes several pools (a resource tick, a flask use or tincture, an on-kill, on-block or on-hit recovery, leech) reports once its pool writes are done, so a handler may change any pool and its change is kept and sent; any other recovery (a skill's, a charge's, an energy shield gain) reports as soon as its pool is written. On every path a handler that leaves Life at 0 kills the player once, after the work that raised the report is done, whether or not it also calls `PlayerDied`. A resource tick and a flask use report after releasing their gate (the player's projectile gate, the flask-bar gate), so their handlers may also take that gate or change the flask bar. An on-kill recovery can report while its caller still holds the combat lock (the player's projectile gate, for a projectile's, minion's or party member's kill): its handlers must not wait on other work that takes that gate. Work whose scope was entered before the first subscriber reads `other`. Zero-and-zero reports are skipped | |
| `SelfHitTaken` | a hit other than a monster's own lands on the player: reflected or thorns damage, a released impale, or the player's own self-damage. `Source` is the monster that dealt it back (`null` for self-damage), `Reflected` marks reflected damage, and `Incoming`, `Taken` and `Damage` are as in `MonsterHitTaken` | |
| `PlayerDeath` | after the death screen. `Cause` identifies deaths such as an expired Death Offering, life lost on kill or drowning. Hits, damage over time and unknown causes report `Unspecified` | |
| `PlayerDamageOverTime` | a typed damage tick reaches the player's resources. Amounts include mitigation and precede energy shield and life allocation | |
| `MonsterHitDealt` | a hit is applied to a monster (under the combat lock). `Damage` is the post-mitigation hit total before life/ES clamping, `LifeLost`/`ShieldLost` are actual resources removed, `Physical`/`Fire`/`Cold`/`Lightning`/`Chaos` apportion `Damage` when typed, and `Critical`/`DirectPlayerHit`/`KillingBlow`/`Reflected` classify the hit. `Source` (a `DamageSource`: `Kind` and granting `Skill`; an init property, so the record's constructor and `Deconstruct` keep their original shape) says where it came from; a player skill's hits get the skill name, unset sources read `unknown`, a totem's, trap's, mine's or minion's hits keep that kind (inside that scope only; an indirect hit outside any scope is `unknown`), and a ground damage tick is reported once per placing skill (parts sum to the tick, the killing blow on the last) | |
| `MonsterDamageOverTime` | a typed damage-over-time tick is applied to a monster (under the combat lock), with mitigated `Damage`, actual `LifeLost`/`ShieldLost`, `Type`, `KillingBlow`, and `Source` (`ignite`, `bleed` and `poison` ticks carry the skills of the applications that dealt them, one event per skill when several did, each rounded share carried across ticks; a part goes to the `Player` who applied it while they are in the instance, else to the player credited with the tick; a tick partly taken as chaos is reported per `Type`, chaos that bypasses energy shield counted against life; other ticks, burning and other ground effects included, are `dot` named for their effect, one event per placing skill). Work whose scope was entered before the first subscriber reads `unknown` | |
| `Drops` | its drops, before they roll | `Quantity`, `Rarity`, `Gold`, `MapRelated` (multipliers, on top of the league's), `Weights` (factors on the server's own kill roll: the kinds, a map's base card and scarab chances and its extra card, scarab and currency drops, `CurrencyMore` on top of a map's more currency, and single currency, card and scarab types), `Cancel`, `Items` (extra items, named as `/item` takes them), `Stacks` (stackable items with a count, split at the item's stack size), `Made` (extra items, already made and rolled), `AddTransform` (changes rolled drops, optionally taking `(drops, rng)` to use the kill or preview's random stream), `AddPlacing` (the finished drops just before they are placed; it may take some out) |
| `ChestDrops` | a chest, strongbox, or corrupted strongbox finishes rolling drops, before stacking and ground publication; league reward chests too (Blight, Incursion's temple chests and cursed treasures, Heist, Betrayal raids, Expedition's excavated chests: kind `chest`, the chest's type id) | add, edit, or remove `ItemDrops.Drop` entries in the list |
| `RewardPool` | a module's special reward pool produced its items (e.g. Kingsmarch shipping's `settlers_shipping_special_uniques`; `PoolId`, `Details` with the source context such as `port`/`quota`, `Player`, mutable `Rewards`) | add, change or remove `Item` rewards before they are stored |
| `InstancePacks` | before the instance draws its map pool | return changed packs, including for empty combat areas |
| `Gambles` | a gamble window as it opens (an NPC whose shop is the black market, window kind 10), with `CharacterLevel` and `PriceLevel` | `Offers` (add, remove or reprice offers) |
| `ItemStackLimit`, `StashStackLimit`, `StashTabGrid` | an item type's per-cell stack limit in the player inventory or a normal grid stash tab (stackable types with a Stack component only; full-stack conversion, special tabs/lockers, card sets and reward piles keep catalogue sizes), a slotted stash tab's stack limit, or a tab type's grid, is read (every subscriber, whatever its leagues; runs outside container locks) | the most one cell holds (up to 65,535), or the grid's width and height |
| `StashDepositTabs` | an item is Ctrl + clicked into the stash | tabs to try before the one the client chose |
| `FeatureFilled` | asked with an `ExtraTerrainFeatures` row's Id when a map links that row's sub-area to it (the Sacred Grove) | `true`: this owner fills it; without one the gates into it are not shown |
| `InventorySlot` | each of the player's inventories as it is registered with the client on entering an area (S→C 0xc0) | another kind or flags for the row; the first answer wins |
| `InventoryRefusal`, `InventoryPlacementRefusal` | the held item about to go into an inventory row (C→S 0x2a, 0x4a); `InventoryPlacementRefusal` also carries `Replaced`, the single item swapped onto the cursor if any | a reason refuses it; the first one wins |
| `Experience` | its experience, after the level penalty, before the character and gems gain it | `Experience` |
| `GemLevelUpClicked` | after the server handled a click on a gem's level-up arrow (C→S 0x31), levelled or not | |
| `Stats` | whenever the server rebuilds the character's stats | stats added by `Stats.dat` id, like the `gm-commands` mod's `/god`: life and mana pools are not rebuilt from them, and the panel shows them at its next refresh |
| `CompanionStatSources`, `CompanionBuffEffects` | computing a companion's live stats (`CompanionStatContext`: `Owner`, `EntityId`, `AffectedByFlasks`, `HasExistingBuff`) and syncing a live companion's gear-driven wire buffs (`CompanionBuffSync`: `Owner`, `EntityId`, `Stats`, `AffectedByFlasks`, `HasExistingBuff`, invoked outside combat locks) | `CompanionStatSources` returns an updated stats dictionary (null return is ignored); `CompanionBuffEffects` updates or clears companion wire buffs |
| `GemLevelStats` | `SkillCatalog.EffectStats` finishes resolving a gem skill's per-level stats (`effectId`, `level`, mutable stats dictionary), filtered by the active league | add, change, or remove per-level base stats for a gem skill |
| `SpellRepeatCount` | resolving the repeat count of a player's spell cast (`player`, `skillId`, `effectId`, current repeats) | return a replacement repeat count (clamped `>= 0`), or `null` to keep it |
| `RequirementLevel` | checking the character's level against a level requirement: gems (socketing, using, levelling) and equipping and wearing items (`player`, current level) | return a replacement level, or `null` to keep the character's own; the client checks levels itself too: gems by its own tables (a client half), items by the requirement sent (`Item.LevelRequirementOf`, which a mod can wrap) |
| `PlayerVisualClassRow` | choosing the `Characters.dat` row for a player's visual presentation (`player`, current visual row): entity `ObjectType`, `PlayerClass` byte (`ClassIndex` for equipment/MTX mesh fitting, wrist FX, and character voice lines/sounds), `.ao` / `.act` rig and animations, area preloads, animation contact timing, and player clones/mirages; resolved outside locks at area entry (`BuildAreaPreloads` / `SendPlayer`) and cached on `Player.ResolvedVisualClassRow` for that area visit (pass `Game.SameInstanceReload(player)` to `Game.ChangeArea(player, Game.SameInstanceReload(player), ...)` to apply mid-area changes) | return a valid `Characters.dat` row index, or `null` to keep the previous value; gameplay class identity (server stats, passive tree `0x0033`, ascendancy, descendancy, base attributes, and gem/item requirements) stays on the character's real class |
| `RequirementAttribute` | checking a character attribute against a gem's attribute requirement (`player`, `attribute`, current value) | return a replacement attribute value, or `null` to keep the character's own |
| `OwnedCosmetics` | the cosmetics a player owns are needed (Microtransactions panel, store owned marks, Cosmetics tab picks, hideout decorations, worn checks) | return the owned records (or add duplicate records under ids from `GameEvents.ModCosmeticIds` up); nobody subscribed means every cosmetic |
| `OpenMysteryBox` | opening an owned Mystery Box record (C→S `0x0206`, `recordId`) | return `true` to handle opening the box (removing/granting reward records) before the local offline shop fallback |
| `OwnedHideouts` | personal hideout rows a player can pick are needed (hideout list, Helena's choice, home hideout) | return the owned `Hideouts` rows; an unowned selected hideout falls back to the default or first owned |
| `MapOpening` | a Map Device's input, before it is used | set `Opening`; `Refuse` is final: no later one is asked |
| `MapItemArea` | building the Map Device's slots, once per item | `Func<Player, Item, MapDevice.MapArea?>`: the area this map opens in place of the selected Atlas node, or null for the node |
| `MapDeviceOpenableLabel`, `ActivateMapDevice` | checking whether a standalone non-Atlas recipe in the Map Device can be activated, and requesting activation by slot or exact item name from a mod | `MapDeviceOpenableLabel` returns a short button label (or null); `ActivateMapDevice` runs the activation asynchronously |
| `HeistCurioRoll` | Grand Heist Blueprint curio display case offers are rolled (`Player`, `AreaLevel`, `Random`, mutable `Offers` list of `HeistCurioOffer`) | inspect or replace `Offer.Item`, `Type`, `Category`, and `Label` before persistence |
| `MtxCatalog.RegisterOverlay`, `CosmeticEffects.RegisterOverlay` | registering runtime microtransaction records and visual effects for LECE-patched cosmetics (`owner`, record / `(mtxTypeHash, Effect)`) | appends/replaces `MtxCatalog` and `CosmeticEffects` entries across reloads until `owner` unloads |
| `AtlasExtraPointsSpent`, `AtlasPresetChanged` | building Atlas passive slots / checking point budgets, and after switching or changing an Atlas preset | `AtlasExtraPointsSpent` deducts extra mod-tree spent points from the shared Atlas point pool; `AtlasPresetChanged` notifies subscribers |
| `GameHooks.SkillTypes`, `GameHooks.Supports`, `GameHooks.SkillStats`, `GameHooks.MapAtlas` | `Modules/Core/Game` hooks for socketed skill support resolution and Atlas map stat composition (same owner/league `GameEvent<T>` lifecycle) | extra active skill types, modified `GemSupports.Applied` lists, post-support skill stats, and composed Atlas map stats |
| `GameHooks.AreaPackScale`, `GameHooks.AreaPackDensity` | a new instance's packs are planned, in a map or outside one (kept instances come back as they were) | the `AreaPopulation.PackScale` to use (pack size, extra and upgraded packs) and the scattered-pack density after `InstancePacks`; invalid density changes are ignored. Subscribers chain and must tolerate a retry if the plan changes during loading |
| `GameHooks.GoldAutoLootRadius` | gold on the ground is picked up by itself | the radius in cells (from `gold_auto_loot_radius`), clamped to 0-1000 |
| `GameHooks.AreaQuantityRarity` | the area's item quantity and rarity are read for a player's loot, campaign and maps (0 in the campaign): monsters, chests, strongboxes, gold and map drops; not where a league works out its own rewards from the map's stats (Expedition artifacts, sulphite, Crescent Splinters, Harvest lifeforce, Settlers ore and dust, Abyss troves, blighted maps' chests, Heist reward chests, Deepwater charts, Hiveblood, a Beyond boss's tainted currency...) | the `(Iiq, Iir)` percents its drops use; subscribers chain, each from -100 to 100,000 |
| `ItemModsWire` | serializing an item's `Mods` component (league-scoped via the active `GameArea` / viewer / acting player; check `Item.ContentData` for fast early-out) | flag-only bits, bit-6 bytes before `RelicStyle`, and bit-7 bytes between `MagicProperties` and `MemoryStrands` (core masks its own bits and derives bits 6/7 from non-empty payloads) |
| `ItemExtraMods` | serializing `MagicProperties` or computing item stats, requirements, mod scaling and item-granted skills/supports (league-scoped via the active `GameArea` / viewer / acting player; check `Item.ContentData` for fast early-out) | derived `ItemMod`s applied without mutating `Item.Mods` or persisting synthetic rows; caches key by league and invalidate on unload |
| `GrantedPassives` | resolving active equipment stats (`EquipmentStatSources`) | extra `PassiveSkillGraphId`s granted by active items or mod state, deduplicated against allocated passives and applied with their stats, attributes (including equipment qualification) and self-buffs |
| `CurrencyUse` | applying (or Hinekora-previewing) a currency item on a modifiable (non-mirrored) target item (carries full currency `Item`, including `GemExperience` and `ContentData`) | `Result` replacement item or `Refusal` (with optional `ErrorCode`), including custom currencies on corrupted targets |
| `MirroredCurrencyUse` | applying (or Hinekora-previewing) a currency item on a mirrored target item (separate from `CurrencyUse` so subscribers assuming modifiable items never run on mirrored gear) | `Result` replacement item or `Refusal` (with optional `ErrorCode`) |
| `CurrencyCrafted` | after a currency craft transforms a target item (inventory/stash crafts, Hinekora foresight previews, and bench rolls such as Ancient Orb) | inspect `Before` and `Result` on `CurrencyCraftedContext` and replace `Result` (e.g. carry, revalidate, or strip mod `Item.ContentData` keys across base/unique/rarity changes) |
| `WorldObjectCurrencySources` | a currency item is used on a strongbox, an essence monolith or a Vaal side-area entrance and neither the carried inventories nor the usable open stash hold a matching stack (`WorldObjectCurrencySourceContext`); not asked for Ventor's Strongbox, whose validation and payment run inside a save transaction | return a `WorldObjectCurrencySource` (the requested exact stack and its `Consume`); called while the target serializes its state, with its callbacks under the subscriber's owner guard. `Consume` may spend one unit only after the target's unchanged handler has validated its change, and the returned action publishes the debit after the target's state is committed |
| `EquipmentHandRules` | checking `PlayerInventories` hand-slot eligibility (`Offhand1`/`Offhand2`) and main/off-hand placement conflicts (plus `Progression` both-hands-slot weapon deactivation) | override `TwoHandedInOffHand` and/or `IgnoreHandConflict` via `EquipmentHandRules`; auto-released on mod unload |
| `CharacterAtRest` | the character has left the game (a logout or a disconnect, not an area change) and its save is written; a login of it waits for the subscribers | the character's save, which nothing of the ended connection writes again |
| `PlayerLeaving`, `HideoutReady`, `EnterMessages`, `BeforeEnterMessages`, `AreaHeader`, `NpcOption` | the connection closing, the hideout loaded, the messages sent on entering an area (after 0x21, or before it for what the client's UI reads as it attaches to the area), the area header, a picked NPC option | |

**Showing reflected ailments.** Read these on the player's area frame using the same game time as the displayed
values. They describe effects still present at `now`. Both strongest-effect queries choose the first application
among active ties.

- `player.IncomingAilments.BleedingReflected(now)` follows `BleedPerSecond(now)`, the highest raw bleed DPS.
  Source modifiers, movement and damage conversion can change which bleed actually deals damage.
- `player.IncomingAilments.ReflectedPoisonStacks(now)` counts the reflected subset of `PoisonStacks(now)`.
- `player.ElementalAilments.Reflected(kind, now)` follows `Magnitude(kind, now)` for the specified kind.

Bleeds and poisons test `From <= now + 1e-9 < Until` in seconds. Elemental effects test `From <= now < Until`.
Without an active match the queries return `false` or zero. A final tick can reach `PlayerDamageOverTime` after
its effect expired, and death can clear the lists before `PlayerDeath`. For a recap, save live observations while
the player is alive. Passing an earlier time cannot recover removed effects or identify the source of a paid tick.

When rebuilding a mod, replace `roll.AddTransform(delegate { … })` with `roll.AddTransform(_ => { … })`.
Omitting the parameter list makes the call ambiguous between the one- and two-parameter overloads.
Use `(drops, rng) => { … }` when the transform needs the roll's random stream.
The method group in `var apply = roll.ApplyTransforms` or `roll.AddTransform(other.ApplyTransforms)` is also ambiguous.
Select the overload with an explicit delegate, then pass that delegate to `AddTransform`.

```csharp
Action<List<ItemDrops.Drop>> apply = other.ApplyTransforms;
roll.AddTransform(apply);
```

Use `Action<List<ItemDrops.Drop>, Random>` to forward the roll's stream to the other transforms.

The other `GameEvents` entries (kills, damage, skills, items, travel, …) are the game module's hand-overs to the other
modules; a mod subscribes to them the same way.

These hooks are static properties with one holder and no league scope. A mod sets its own when it loads and, when it
unloads, sets null if the property still holds it:

| Property | Can change |
|---|---|
| `PassiveTree.StatsHook`, `PassiveTree.MasteryStatsHook`, `AtlasPassives.StatsHook` | the stats of a passive, a mastery effect or an Atlas passive (kept per node until the hook changes) |
| `ClusterJewelStats.AlsoGrantHook` | the value of a cluster jewel's "Added Small Passive Skills also grant" mod |
| `StatCaps.Hook` | a cap the server's code sets itself, by name (Corpse Pact's 200%) |
| `AscendancyRules.AwardPointsHook`, `DescendancyCatalog.BonusPointsHook` | the ascendancy points a Labyrinth gives (a character that has spent more than the new total does not load), and the points a descendancy row's own layer gives (8 for the Wildwood rows, 0 for the rows sharing the main ascendancy) |
| `QuestStaticRewards.BookPointsHook`, `AtlasPointRules.PointsHook` | the passive points a Book of Skill gives, and the Atlas points each source gives |
| `UniqueCatalog.ValueRollHook`, `ItemCatalog.DefenceRollHook` | a unique's modifier value within its range, and an armour item's base defence roll (0-31), when made or rerolled |
| `BreachGenesisTree.NodeStatsHook`, `BreachGenesisTree.PointsHook` | a Genesis Tree node's stats, and each sub-tree's earned points and cap |
| `Game.UsedCurrencyBitsHook` | which currencies count as used for the Cosmetics tab's orb effects |
| `ItemDrops.TierPicksHook` | by item rarity, how many picks a currency, divination card or unique drop makes, keeping the rarest (1: the game's single pick); not asked where one is picked by itself, without item rarity: what a map's own stats add, a strongbox of one kind of item, league rewards, a party's extra container currency |
| `Progression.LevelDifferencePenaltyHook` | the experience multiplier from the level difference to the monster, before the level 95+ reduction |
| `Game.GroundItemViewCellsHook` | how far from the player, in cells, ground items stay on the client; a change shows or hides them at once |
| `MutatedUniqueCatalog.AllowRetiredHook` | whether a retired Foulborn modifier can be given again |
| `SkillCatalog.CooldownHook` | a skill's cooldown in ms (trigger supports read theirs here), from 1 to 86,400,000 (a day) |
| `UniqueCatalog.RollWeightHook` | the weight of a unique's roll group option (Voices' 1, 3, 5 or 7 passives); weights that leave too few options to draw are not used |
| `GatewayProjectileSkillProfiles.ResolvedHook` | a skill's projectile profile (count, speed, hit rules, what its areas do); a player's release scales the areas' radii and placement from the skill's stats after it, and one that cannot be fired or is outside `ProjectileLimits` (256 projectiles, 10,000 cells, an hour, no slowing down...) gives way to the game's. Mercenaries and monsters that use the skill ask too (some take just part of the answer). Skills with a launch of their own do not ask: rains of arrows, Kinetic Rain and Fusillade, Scourge Arrow, Winter Orb, Eye of Winter, Spectral Shield Throw, the ballistas, the concoctions, Wild Strike, Windburst, Somatic Shell... |
| `MonsterIgnites.ProliferatedCopiesSpread`, `MonsterElementalAilments.ProliferatedCopiesSpread` | `true`: a proliferated ignite, chill, freeze or shock spreads on in turn. The copies follow the ailment of the monster it came from: they end with it, but while that monster is afflicted again and again, a group it left behind keeps them too. Turning it off ends those kept on corpses. A plain switch: set it back to `false` when the mod unloads |

`GameEvents.PlayerModifiers` (`Action<Player, Dictionary<uint, int>>`) adds modifiers that count like an allocated
passive's, while the equipment and passive stats are summed. It cannot change attributes, attribute requirements
or equipment slots: those do not read what it adds. Worn items' conditional and per-Devotion stats do read it. The sum
is cached: when a subscriber's answer changes, call `SourceRevisionClock.Bump()` and
`Game.InvalidatePlayerStatSources(player)`.
`GameEvents.AddPlayerModifiers(player, sum)` runs the subscribers on a sum being built; one that throws is reported
and skipped.

`ItemDrops.CardIdsAllowedIn(areaId, mapTier, secondaryArea)` returns the ids of the unscoped card pool and of the cards
that area lists, without boss-only cards. It does not check drop levels; the caller does.

Switches are plain Gateway members, held under the owner's id until it unloads:

| Call | Does |
|---|---|
| `ChatRoutes.Use(id, host, port)` | global, trade and whisper chat go through this [chat server](../protocol/10-chat-and-commands.md) instead of the local one |
| `ExchangeRateStore.Use(id, options)` | the [Currency Exchange](../protocol/29-currency-exchange.md) trades by these options |
| `ExchangeRateStore.Publish(json)` | any time: new rates for the Currency Exchange, which the Gateway saves |
| `VoiceLines.Play(player, npcId, lineId)` | any time: an NPC speaks an `NPCTextAudio` line (S→C 0x1c7: text and voice), a stock one or one a client mod adds with LocalExile-ClientExtender `voiceLines` (resolved from the startup verified merged-content snapshot when active, or `Client/Mods/.merged-cache/content-row-map.json` when no snapshot was loaded); false when the NPC or line is unknown |
| `SkillCatalog.RegisterMonsterClips(id, variety, key, clips)` | the clips `SkillCatalog` times one animation key by (a clip a client mod appended to a stock rig); latest wins |
| `GameData.AddFxAliases` / `AddFxPerAttribute` / `AddFxItemLocal` / `AddFxAuraEffects` / `AddFxSkillStats` / `AddFxTableOverlay` | registers league-scoped fx supporting table rows under `owner` (`ownHandle: true` attaches to `GameEventOwners.Own`, invalidating cached rule tables cleanly on dispose or reload); data-only mods can also declare `"fx_aliases"`, `"fx_per_attribute"`, `"fx_item_local"`, `"fx_aura_effects"`, and `"fx_skill_stats"` arrays (plus `"fx_quantities"`, `"rules"`, `"disable_rules"`, `"reads_as"`, `"effect_skills"`, `"effect_buffs"`) in `fx_rules.json` or `fx_rules/*.json` |
| `MutatedUniqueCatalog.RegisterOverlay(id, unique, pairs, ranges)` | a unique's Foulborn (original, Foulborn) modifier pairs and their rolls in place of world.db's; none means no Foulborn version |
| `GameEventOwners.Own(id, disposable)` | anything else the owner wants released when it unloads |
| `GameData.AddFxModifiers(id, rows)` / `StatConditions.AddOverlay(id, rows)` / `ChargeEffects.AddOverlay(id, rows)` | league-scoped `fx_modifiers` overlays (conditional `self` rules, `counts_as` folding, `per`-charge scaling, `enemies_area`, `players_area`); auto-released on unload with atomic rollback (`ModFxData` `fx_rules.json` `"modifiers"` uses the same bridge) |
| `GameEventOwners.RegisterLeagueModOverride(modId, pred)` / `RegisterLeagueModOverride(owner, modId, pred)` | conditionally activates a listed `LeagueModRank` mod outside its own league (`(league, player, request) => bool`); with `owner`, auto-released when `owner` unloads |
| `EffectRules.RegisterTrigger(owner, name, onTrigger)` | registers a scoped custom `fx_rules` trigger name and/or attaches an owner-scoped callback to a custom or built-in trigger (`area_enter`, `interval`, `hit`, …) with league/player filtering, zero-alloc `.Any` guard, and table revision invalidation on unload |
| `EffectRules.RegisterCondition(owner, name, check)`, `RegisterValue`, `RegisterAction`, `RegisterCounter`, `RegisterCounterFamily`, `RuleCounterValue` | owner-scoped `IDisposable` rule extensibility hooks and counter accessors (`counter:<name>` / `RuleCounterValue`) for mods and `ModFxData` overlays; automatically released and invalidated on unload |
| `CharacterBuildApi.For(mod).Capture(player)` / `Prepare(player, json)` | capture the admitted record or validate a version-1 native build; the disposable plan expires after five minutes; `plan.Confirm()` accepts once, then the server drains the old connection and atomically replaces build-owned data; unload cancels unaccepted plans |
| `ModFxData.LoadJson` / `EffectRules.Register` / `RuleActions` (`Game`) | data-only `fx_rules.json` overlays (supporting `"always"` sources with optional `"key"`), custom rule kinds, and live rule actions (`summon`, `projectile` via `DamageAttackerLocked` and counter `rule_projectiles`, mercenary-safe `item` mutations, `area` modifiers, and `item_self`/`item_target`/`area` `stats` & `grant` layers) | league-scoped overlays and area/item/projectile rule state clean up on retire, leave, and mod unload |

### Monsters: stance, elevation, reach and breakable parts

Server-only monster actors expose public framework helpers on the Game module:

| API | What it does |
|---|---|
| `Game.SetMonsterStanceAsync(player, id, monster, stance, actionKey, log)` | Sets the native Actor stance byte (`0x1b5`) and updates `MonsterOrigins`/`MinionOrigins` for late joiners. `actionKey` is metadata (`CustomStanceActionKey`) and is written only when the stance changes. |
| `SpawnedMonster.CannotDie` (settable) | Life never drops below 1 from hits, DoT, ailments, reflect or culling, so the monster is never marked `Dead` by damage. Damage events still report the full damage; `LifeLost` counts the clamped loss. A protected monster's hit does not start Final Gasp, and one protected during the ghost window ends it without dying. |
| `Game.DespawnMonster(player, objectId)` | Removes a hostile, risen monster from the area without death, loot or rewards, and tells every client it is gone. Returns `false` when the area has no such monster, and for a minion, companion or other owned or friendly actor (its owner retires it) or a buried or lurking monster still waiting to emerge. |
| `Game.SetMonsterElevationAsync(player, id, monster, worldZ, log)` | Sets fixed world-Z elevation (`0x1b7`, negative is above ground; `null` follows terrain). `MonsterPositionCorrection` builds height-preserving teleports. |
| `Game.SetMonsterAirborneAsync(player, id, monster, airborne, stance, worldZ, meleeUntargetable, actionKey, log)` | Updates `IsAirborne`, `MeleeUntargetable`, stance and elevation together; use `meleeUntargetable` for low hover. |
| `Game.MonsterStateMachine.TrySet(...)` | Updates shared StateMachine states (`0x2bc`) and keeps replay origins in sync. |
| `Game.AttachMonsterParts(monster, definitions)`, `ResetMonsterParts(monster)`, `DamageMonsterPartAsync(...)` | Attach, fully reset (restores part-written state flags and retires bound visuals/props/stats), or damage breakable parts. `MonsterState.Reset()` only resets counters/broken flags. |
| `Game.SpawnSeveredPartPropAsync(...)`, `RemoveSeveredPartPropAsync(...)` | Spawn/remove a severed prop (deferred to the area frame when the area is driven). |
| `MonsterKitHooks.AddPart*Observer(...)` | Observe part damage/stagger/break events. |

Facing convention: `SpawnedMonster.FacingRadians`, `SpawnFacingRadians`, `MonsterPartZone` relative angles and severed-prop
`rotation` all use the native `Positioned`/client rotation `atan2(dx, -dy)`: 0 faces north (−Y), +π/2 faces east (+X),
positive is clockwise. `MonsterPartZone.Front` is relative angle 0, `Back` ±π, `Left` −π/2, `Right` +π/2.

Melee reach is flag-based (`MonsterFlight.IsMeleeReachable`, checking `WorldHidden` and `MeleeUntargetable`), not
height-based; setting `IsAirborne` directly does not make a monster unreachable. Breakable parts reserve the
`part_break:{slot}` temporary-stat key prefix (`MonsterPartDefinition.BreakStatPrefix`); mods must not write it.

`ResetMonsterParts` must run in the area's frame when the area is driven. Remaining scripted encounter teleports that
still call raw `InstanceProtocol.Teleport(..., FollowTerrainZ)` (Dominus, King in the Mists, Doedre, Maligaro, Sirus,
Kitava and similar) do not preserve fixed elevation; route a monster's teleport through
`Game.MonsterPositionCorrection(id, monster, at)` instead when enabling elevation on it.

### Merged client tables

Gateway reads the LECE cache under `Client.Folder/Mods/.merged-cache` at startup. A dedicated server can use
`Client.MergedCache` or `Game_MERGED_CACHE` to point at a copy. The schema is `data/schema/schema.min.json`.
Gateway verifies the declared table hashes and row counts before installing the complete snapshot in memory.
An explicit `modifiedRows` list keeps local SQL fixes on all other stock rows. Without that list, a legacy table
replaces every row and Gateway logs the replacement. The snapshot lasts until restart.

For gameplay tables, the client sends its single host handshake immediately after encryption starts, before
monster preloads and the area header. Each connection has 15 seconds to match either `gameplayContentDigest`
or the full `contentRowMapDigest`. A gameplay match permits different cosmetic packs. Mod area travel still checks
`areaRowsDigest` separately. The startup summary lists mods, row changes and digests. A missing or stale cache
on the client requires a new merge with the server's gameplay mods. A gameplay cache without either digest
cannot start Gateway.

A client mod (LocalExile-ClientExtender) can append rows to the client's tables. Its merge writes them to
`Client/Mods/.merged-cache/` with `content-row-map.json`, which says where each one went: `ContentRowMap.Load()` reads
it (null without the file) and `Find(table, key)` gives the row index and hashes for a patch entry's `key`.
`RequireUInt32Row` keeps wide skill-level indices intact. `TryGetUInt16Row` and `RequireUInt16Row` check narrower
packet fields. Buff rows load from the merged table, including their recovery fields and default visuals. A new
monster is a `MonsterVarieties` row the server must know too: register a `MonsterCatalog.Variety` with that `Row` and
`Hash16` through `MonsterCatalog.RegisterOverlay(id, variety)` (released when the mod unloads). A re-skin copies its
stock variety (`stock with { Row = …, Id = …, Name = …, Hash16 = …, TimingFrom = stock.Id }`): `TimingFrom` makes the
copy use the stock variety's extracted animation timing (hit reactions, emerge, contacts, melee clocks, stances), which
the generated tables only have under the stock Id; boss, quest and map roles are not copied. `Id` must be a new variety
Id (reusing a stock one replaces that monster), and `TimingFrom` the stock `Id` exactly as the catalog returns it (a
re-skin's Id is rejected, and so is a `TimingFrom` on an Id another re-skin already borrows from). Monsters already
spawned keep the copy but lose the borrowed timing when the mod unloads. Clips registered with
`SkillCatalog.RegisterMonsterClips` stay on the variety Id they name: register them under the re-skin's own Id for it
to use them. LECE's `examples/MonsterReskin.CheckerCorpse` (LECE after 1.6.11) has both halves.

The first player to request an instance's packs supplies the input to `InstancePacks`. Each handler receives the
previous result and can replace the `Scattered`, `Bosses` or `Pool` lists. An empty `Pool` skips the draw.
`MapRarity` selects map (`true`) or campaign (`false`) magic and rare chances. Its default (`null`) follows the area.
The population and later encounters share the draw. Changing subscriptions invalidates cached draws and pending plans.
Towns and hideouts skip the hook.

A connection (`Player`) is one player in one area; `Program.PlayerOf(conn)` is its `IPlayer` and `Program.WorldOf(conn)`
its `IPlayerWorld`, both the Gateway's (character, account,
league, level, area, position, `Tell`, `Send`). An area change is a new connection.
A subscriber that throws is logged as `[events] <owner> <event> failed (skipped)` with its stack trace; a failed command
also tells the player. A single-holder hook that throws or returns nothing usable gives way to the game's own value; those
that report through `HookFailures` log at most one line per hook every 10 seconds. Neither stops the connection or the other owners.
Subscribers run on the players' connection tasks, several at once: keep shared state thread-safe, and keep the modifiers
cheap (`Stats` runs on every stat rebuild).

## Reloading

The Gateway watches `Mods/Binaries/` and `data/mods/`. A change in a mod's folder (a build, an edited `mod.json` or
`settings.json`, a new or deleted folder) or to its user's settings reloads that mod and every mod that depends on it, about
0.4 s after the last file is written.
Players in game read `Mods: loaded <id> …`, `Mods: unloaded <id>` or `Mods: <id> not loaded: <why>` in chat, as the
Gateway's log does with `[mods]`.

- A reload starts the mod's state over: its fields and statics are new. What it saved (its settings, its own files) stays.
- The assemblies and symbols load from a private disk copy under the system temporary directory, so a build can
  overwrite the originals while the mod runs. Each version loads into a load context that is never unloaded: the runtime
  ignores precompiled code in a collectible one, so an unloaded version stays in memory, inert, until the Gateway
  restarts (its copy is removed at a later start). Before its entries' `Load` runs, non-ReadyToRun assemblies have every
  method compiled (`[mods] <id>: n methods compiled in x ms`), while matching ReadyToRun assemblies skip precompilation
  because their native code is already in the image; a mod built in `Mods/Source/` is precompiled at build time as the
  modules are (`Directory.Build.targets`). No client files are involved.
- `/mod` lists the loaded mods first, with their version, kind and hook count, then why the others did not load.
  `/mod_reload [id]` reloads one (with its dependents) or all.
- `/mod_disable <id>` unloads a mod and its dependents; `/mod_enable <id>` loads it and them again. The choice lasts across
  restarts and rebuilds, and is kept in `mod-state.txt` in `Mods/Binaries/`, over the manifest's `enabled`. A running
  Gateway also applies that file when another program (a launcher) rewrites it.
- An unloaded version gets no more calls from the server (its hooks go with it), but what it started itself keeps
  running: stop it in `Dispose`. Work per connection belongs on `GameEvents.Tick` or waits on `Lifetime.Stopping`.

Suggestions while working on a mod with the client in game: `dotnet build Mods\Source\<Name>` and watch the chat line;
`live.ps1` builds every mod in `Mods\Source\` before it starts the Gateway (one that fails to build is left out with a
warning).

## The server, and growing it

A project mod compiles against the Gateway, Core and the Game module beside `GameServer.Modding` (`Mod.props`, and
LocalExile-Mods' `mods/Directory.Build.props`), and lists `"Game"` in `depends` when it uses the game's rules: it then
reloads whenever the Game module does. It references another module's project as `$(LocalExileDir)Modules\...\<Name>.csproj`
(`Private="false"`), which both build files resolve, and lists that module in `depends`. It subscribes to `GameEvents` with its id as the owner, as a module does with its
own, and those subscriptions run for its leagues while it is loaded; the host releases them when it unloads.

A player with no client: `Program.DriveByServer(player, name, takesPartIn)` makes a `Player` one the server drives. The
rules run for it and the others' clients see it; what is sent to it is dropped. The mod builds the `Player`, gives it its
inputs (`Game.OnClientMessages`), sets its network mode, and ends it as a connection ends: the framework has no rules for
one. `Player.HasClient` is false for it; `takesPartIn` says whether its account earns progress (`EarnsProgress`:
achievements, play time, kill and death counts) and whether it is found by name (`Listed`), both off by default. The
`playerbots` mod in LocalExile-Mods is the example.

A visual effect: `Game.PlayEffect(player, "<path>.ao", (x, y), seconds, scale)` shows an effect object at a grid spot
to every player in the player's area and removes it after `seconds` of the area's time, also when that player has left
by then; a player who enters meanwhile sees it too. The `.ao` can be a game file or one a client mod ships. It plays the
effect's first clip, which also fires the clip's sounds (`playClip: false` leaves it still), and returns the object's
id. A Core module reload drops the pending removal: the effect then lasts until the area ends.

Bug reporting: `Game.BugReports.CaptureAsync(player, new BugReportRequest(summary, description, category, submitNow))`
captures a redacted local draft (and optionally submits it off-frame) under the same per-player cooldown, ownership,
and relay rules as `/bug`; `Game.BugReports.SubmitAsync(player, reportIdOrShortId)` submits an owned draft by full ID
or case-insensitive 4-character short code. See [bug-reporting.md](bug-reporting.md).

The PR tests check compiled official mods against the proposed server. From the repository root, run
`dotnet build GameServer.slnx -c Release`, then `dotnet run --project scripts/dev/mod-compat -c Release`.
The check verifies each release ZIP's SHA-256 and reports the mod and signature for each missing server reference.
For an offline run, append `-- . <zip-directory>` to the second command. The ZIPs keep their release filenames.
When adding support for another published DLL, add its mod id, version and ZIP SHA-256 to
`scripts/dev/mod-compat/releases.json`. Keep older entries for as long as their binaries are supported.
Script mods compile from source when loaded. Command behavior needs a separate runtime test.

When a mod needs the framework to hand it something it does not, its LocalExile pull request adds a **general hook or
event**, one any mod could use ("before an item is rolled", "when currency lands"), and nothing else. The feature's
logic, settings and defaults stay in the mod. The mod's pull request in LocalExile-Mods waits for it ("Requires
LocalExile Update").

## Limits

- A mod can use the framework, the server's `GameServer.*` assemblies, the assemblies of the mods and modules it depends
  on and the files in its folder. A league's rules come from what it lists, so `ProvideLeagueRules` throws for a mod of
  every league.
- What a listed mod sets outside its hooks (a chat route, exchange rates) is not held back to its leagues.
- Not built yet: a mod replacing rows of the catalogs (`Catalogs` only picks between the game files' two data sets), and the rest of
  the systems moved behind the API ([roadmap](../../roadmap/setup-and-tooling.md)).
