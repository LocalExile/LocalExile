# Leagues and modules

The Gateway is the framework: connections, packets, the message loop, the hosts of mods, modules and leagues, game data, saves and the connection's state, with no game rules. **Modules** do everything else, **leagues** are sets
of modules and of the mods they list, and [mods](modding.md) are content each user opts into, for every league or for the leagues that list them. A GGG-like server needs no mod.
Which layer a change belongs in: [AGENTS.md](../../../AGENTS.md) ("What goes where").

| | Mod | Module | League |
|---|---|---|---|
| Is | the user's opt-in change or tool | a game system: NPC dialogue, Delve, Pantheons | what a character lives in, shown in game |
| Folder | `Mods/` (gitignored as a whole; installed by the user) | `Modules/Core/`, then `<any folders>/<id>/` | `Leagues/<Name>/` |
| Entry point | `IMod` | `IModule` | a class deriving `League` in `Source/`, `league.json` and `modules.json` |
| Loads | any time (a listed one: when a league lists it) | when the Gateway starts, if a league enables it | when the Gateway starts, if its folder exists |
| Hot reload | yes | yes | its code, yes |

Built output is gitignored everywhere. `live.ps1` builds every project in `Modules\` and `Mods\Source\`. The Gateway compiles each league's `Source/*.cs` into its `Binaries/` when it starts; a league with only `Binaries/` runs from those.

## Leagues

`Leagues/` decides what exists. Leagues and their module lists are read once when a server starts: nothing is loaded, unloaded, added or
removed while it runs. A connection is in one league, and only that league's modules run for it.

```json
{
  "name": "Ruthless Allflame",
  "base": "Allflame",
  "parent": "Ruthless",
  "entryOf": "Allflame", "entryKind": "form",
  "form": "ruthless",
  "description": "The text on its card.",
  "dataSet": "HardMode"
}
```

| Field | Means |
|---|---|
| `parent` | where its characters, stash and gold go if it ends. Not inheritance: nothing else passes on. Must lead to `Standard` or `Void`, else it does not load |
| `entryOf`, `entryKind` | a check box (`hardcore`, `ssf`, `form`: the client's Ruthless box) on that league's card. With none, it has its own card, as `Hardcore Allflame` does |
| `hardcore`, `ssf`, `form` | its modes. A Hardcore league's parent is the non-hardcore one |
| `ended` | no new characters, and the migration list offers it |
| `creatable: false` | not on the create screen (Void) |
| `dataSet` | `HardMode`: the game files' HardMode tables |
| `mods` | the ids of the [mods](modding.md) it is made of (those with `"leagues": "listed"`), which run after its modules. Without one, not installed or off, the league does not load |

Beside `league.json`, `modules.json` lists the modules the league loads, Core ones too, as paths under `Modules/`. Nothing is implied: what is not listed does not run for its players.

```json
{
  "modules": ["Core/Game", "Core/Player/Commands", "Core/NPC/Vendors", "Core/Ruthless"]
}
```

A league with no `modules.json`, or a module listed twice, does not load. Every league that can be played lists `Core/Game`. The Gateway logs a listed path with no module.
A league lists a mod only in `mods`. A league that replicates one of GGG's lists only modules.

A user's own changes to the lists are in `data/league-modules.json` (`Game_LEAGUE_MODULES` moves it), so the leagues' files stay as
LocalExile ships them; Auth and the Gateway read both when they start. `add` and `remove` take a listed mod's id too. An added module goes last, so a module before it that
gives rules keeps them; `remove` takes a path or an id; `Core/Game` cannot be removed. A wrong entry is a `[leagues] not loaded:`
line and changes nothing.

```json
{ "Standard": { "add": ["playerbots"], "remove": ["Core/Item/Tattoos"] } }
```

A user can also turn leagues and modes off in `data/disabled-leagues.json` (`Game_DISABLED_LEAGUES` moves it); Auth and the
Gateway read it when they start. A mode is `hardcore`, `ssf` or a `form` (`ruthless`): it turns off every league of it.
A league turned off takes the check boxes on its card with it (`entryOf`), and a card of its own (Hardcore Allflame)
stays. It is not offered, it is not a way to migrate, and its characters are listed, marked and cannot be entered; nothing
of it is changed, so all of it comes back when it is on again. A file that would leave no card to create a character in
turns nothing off, and a league that does not exist is a `[leagues] not loaded:` line.

```json
{ "leagues": ["Allflame"], "modes": ["ruthless", "ssf"] }
```

- **Standard** is required: the Gateway refuses to start without it. Its modules change like any league's.
- **Void** has no modules and cannot be created in. Its characters are listed and cannot be entered. A custom event league can have it as parent,
  so that nothing it drops reaches Standard.
- **A deleted league's** characters (no `Source/` or `Binaries/`) are listed, marked, and cannot be entered. Nothing is converted, and they return with the folder.
- **An ended league's** characters cannot be entered until they migrate (not built: see the roadmap).
- **A Hardcore death:** the death screen appears, and the character stays where it is until the player leaves by its Exit (or any other way). The connection closes first; then the character alone, with what it carries, moves to the parent league. Stashes and gold stay. A saved mark covers a crash in between.
- **A league's code** is a public class deriving `League` in its `Source/`, with the hooks of a module for its own players, and `Rules`. Saving it hot-reloads.

## What stays in the Gateway

The framework, and what the game's rules read and write: connections and packets, framing and the message loop (`Connection/Program.Connection.cs`), the hosts (`Modding/`), game data and its catalogs, saves and inventories, and the
connection's state (`Player`), with the types its fields have. State stays so that a reload of the rules leaves a player in game.
Its files are in folders by subject: `Connection/`, `Modding/`, `Data/`, `Saves/`, `Combat/`, `Flask/`, `Item/`, `Monster/`, `NPC/`, `Passive/`, `Player/`, `Quest/`, `Skill/`, `World/`.

The framework reaches the rules through `IGameLogic` (`Modding/GameLogic.cs`), which the `Game` module gives when it loads, and `GameEvents`, whose subscribers run per league. Without `Game`, connections are refused.
A catalog type holding some rules stays when `Player` has a field of it (`ChargeEffects`, `AuraCatalog`, `UniqueItemSeed`): cutting that field is what lets it move.

## Modules

A module has no knowledge of leagues, and is not changed by one. A league needing even a small difference uses a module of its own, which may share code.
One copy of a module runs for every league listing it, since one connection is in one league; its hooks run per player. A module no league lists does not load.

Modules sit in `Modules/Core/`: the current game as GGG runs it, shared by many leagues (the systems below, `Ruthless`).
GGG's past leagues and content GGG never had are mods in LocalExile-Mods ([modding](modding.md), "Leagues").

A module is not a development or testing tool: those are [mods](modding.md). The dev chat commands are the `gm-commands`
mod in LocalExile-Mods; `Core/Player/Commands` has only `/oos` and `/passives`.

- **Core** (`Modules/Core/`) is ordinary modules, in folders by subject: `Game`; `Ruthless`; `NPC/` `NpcDialogue`, `Vendors`; `World/` `Portals`, `QuestObjects` (the campaign's quests: the act tables of the quest engine, [campaign quests](../game/campaign-quests.md)), `HideoutEditing`, `Atlas`; `Content/` `Harvest`, `Heist`, `Delve`, `Deepwater`; `Item/` `Bench`, `Tattoos`, `UniqueBelts`, `Cosmetics`; `Player/` `Chat`, `Social`, `Commands`, `Pantheon` (the god choice and its powers, [pantheon](../game/campaign/pantheon.md)). A folder holding a `module.json` is a module, at any depth; its id is the folder's name, and ids are unique.
- **`Game`** is the rules: casting, hits, monsters, items, passives, travel, in subfolders by subject (`Combat/`, `Monster/`, `Skill/`, `Item/`, `Passive/`, `Projectile/`, `Flask/`, `World/`, `NPC/`, `Player/`). Its parts call one another, so they are one assembly, and a league cannot turn one part off. Every other module depends on it; rebuilding it reloads them all, and its in-memory per-connection sessions (leech, charges, fortification, projectiles) start over.
- Binary modules with a measured method-warmup cost can set `"preload": true` in `module.json`. On a multicore startup the host may bind the binary early and prepare its methods while the preceding module loads, once its dependencies are active. Entry points still run in order. Loose scripts, module initializers and hot reload use the ordinary warmup.
- **Hot reload:** a new build in `bin/`, an edited `module.json` or `settings.json`, a change to its user's settings, a saved loose `.cs` file, or `/module_reload [id]` reloads a module and those that depend on it; their state starts over.
- **Settings:** what a module lets the user tune is declared in its `settings.json`, read with `Settings<T>()`, and the user's values are in `data/modules/<id>.json`, as for a mod ([modding](modding.md), "Settings"). A module's settings are the same in every league that lists it.
  Bad new files leave the running one as it is; a build that throws while loading goes back to the assemblies it had. Saving a project's source does nothing until it is built.
- **Limits:** `module.json` (and a mod's `mod.json`) may say which modules and listed mods it cannot share a league with (`"conflicts": ["<id>"]`), and the only ones it may share one with (`"only": ["<id>"]`; the game itself always may).
  A league whose list breaks one does not load, and a user's change that would is an error line. Everything else may be combined.
- **Without a module:** its hooks do not run, so a hideout has no Horticrafting Station (its reserved spot stays free), its messages reach no handler, and an NPC option nothing answers does nothing. Saved data stays.
- **To make one:** copy `Modules/Core/Content/Heist/` to its folder under `Modules/Core/`, rename the folder and `.csproj`, set the id and `assembly`, add the id to `Modules/Directory.Build.props` if another module uses its internals, and list it in the `modules.json` of the leagues that want it.

## What a module sees

`IModuleContext` includes a host-issued `Lifetime` for each load. Stopping cancels its token and releases
resources registered through `Own`; it does not drain arbitrary tasks already running. Work a module does per connection
runs on `GameEvents.Tick`, or waits on `Lifetime.Stopping`: a loop of its own that runs until the connection closes goes on
running the old code after a reload, and holds the unloaded module in memory, until the player changes area. For the same
reason the Game module's weak tables keyed by connections, instances or catalogs are `RuleTable`s, emptied last when it unloads (its clean-ups read them first),
and the protocol records the servers keep (objects, skills, items) copy a list whose class is a module's: a collection
expression written in a module for an `IReadOnlyList` is an object of a class the compiler puts in that module (`Owned`).
The optional [Phrecia Ascendancies](../game/phrecia-modules.md) family uses this ownership for admission and reload.
`IModuleContext` is a mod's `IModContext`: manifest, lifetime, settings, log, folder and `ProvideLeagueRules`.
The player and its world are the Gateway's: `PlayerOf(conn)` (an `IPlayer`) and `WorldOf(conn)` or `WorldOf(player)` (an `IPlayerWorld`).
`IPlayerWorld` is objects, blockers, walking up, hideout stations, windows, stats, travel, NPC actions, crafting in a slot (with payment), item rules
(`IItemCrafting`), and saved text per account and league or per character (`ISavedData`).
A module can alter the game fully: it compiles against the Gateway and the Game module, both public, with `using static Program`, `using static Game` (both global in a module) and `ConnOf(player)`. A mod reaches the same ([modding](modding.md)). Per-player state in a module's own
`ConditionalWeakTable<IPlayer, …>` starts over with a hot reload, and objects it placed stop answering until the player's next area; state in `Player` survives.
In the area's frame, where messages, ticks and timers run, a world record sent through one player goes to every client in the area (`Program.SendRecords`, `AreaDelta`); outside the frame it reaches that player alone.
So a loop over the area's players sends each client one copy per player there: send an area object's record once (Legion's `LegionOutput.ToArea`), and a record for one player alone under `Program.ViewOf`.
A client that joins later is given each object's create and latest world records (`AreaObjectRecords.Join`), but not its AddBuff, RemoveBuff, Stats or Life records, and for a monster only the create from `MonsterOrigins`: a monster's raw buff and 0x1b2 records are not given again. Buffs set with `Area.Buffs.Set` are (`AreaBuffs.Join`).
Another module's internal extension members (an `extension(...)` block, such as `ClientStateRules` in Game) are out of reach:
the 10.0.1xx SDKs, the ones Linux distributions ship, reject them with CS0570, though newer SDKs build them. Read what
they wrap instead, or call a static method.

A module reaches the framework through `GameEvents` (`Modding/GameEvents.cs`), the one hook system for modules and mods ([modding](modding.md), "Hooks"). It subscribes with its id as the owner, `GameEvent.For(conn)` runs only the modules of that connection's league, and the host releases everything the id holds when the module unloads. Add a new hand-over there, in general terms, instead of naming a module in the framework.

Code: `GameEvents.cs`, `ModHost.cs` (one class, three instances in `Program.Mods.cs`), `ServerLeagues.cs`, `Modules/Core/Game/Player/ModuleWorld.cs`, `LeagueCatalog.cs`.
