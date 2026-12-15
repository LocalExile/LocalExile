> [!CAUTION]
> Path of Exile is a registered trademark and is the intellectual property of Grinding Gear Games. LocalExile and its associated repositories are NOT affiliated with or endorsed by GGG, and we claim no rights to the game.
> Additionally, the [LocalExile team](https://github.com/LocalExile) will **never support the latest release of Path of Exile 1 or ANY RELEASE of Path of Exile 2.**
> If you enjoy using this server, we highly recommend **purchasing at least one supporter pack for the retail game**, so that they still receive the revenue they deserve.

> [!IMPORTANT]
> LocalExile does not in any case sponsor nor support illegal public servers. If you use this project to run an illegal public server and not for testing and learning it is your own personal choice.
>
> This project is for fun and education only. It is intended for local-gameplay with no internet much like MMO Solutions (TrinityCore, AzerothCore, MangOS).  

# LocalExile
[![badge](https://shieldcn.dev/badge/Join%20the%20LocalExile%20Discord-5865F2.svg?size=lg&logo=discord)](https://discord.gg/pd2Fd5M6Hd)

LocalExile is a from-scratch implementation of the Path of Exile 1 game servers, targeting specifically 3.29.3c and 3.29.3d (Curse of the Allflame). All PoE-specific data is generated from your own personal copy of the game client, and is never distributed as part of LocalExile.

## How to play?
**We highly recommend the use of [Waypoint](https://github.com/LocalExile/Waypoint) to setup the server.** Waypoint can setup a compatible version of the game, configure the latest source release of the server (with checkpointed releases available as needed), and provides a full launcher to configure mods, setup [LECE](https://github.com/LocalExile/LocalExile-ClientExtender), and run the game client completely separate to your retail Steam or Standalone installation of the game.

**Standalone Installation:** Download the zip from [Releases](https://github.com/LocalExile/LocalExile/releases), extract it, and run `LocalExile.exe`.
You need your own Path of Exile 3.29.3c or 3.29.3d client (standalone or Steam), and nothing else to install.
Always start the game with `LocalExile.exe`: any other way can update the client, which breaks the setup.

## What works
Most of the core game systems are fully implemented, with work now shifting towards content and fidelity. There's still plenty of work to do, but you can play through the vast majority (if not all) of the campaign and the endgame.

This overview focuses on gameplay. Feature coverage and remaining limitations are detailed in
[Agents/Status.md](Agents/Status.md).

The below is an overview of most (but not all) of the mechanics the LocalExile server supports:
- **Characters:** account login, character creation and selection, character classes, and saved equipment and inventory.
- **World:** movement, area transitions, waypoints, portals and separate area instances.
- **Monsters and combat:** monster packs, magic and rare enemies, attacks, spells, damage and loot drops.
- **Character stats:** Life, Mana, Energy Shield, recovery, resistances, Armour, Evasion and Block, with auras
  and buffs.
- **Progression:** experience and levels, the passive skill tree, masteries and jewels. Skill gems gain experience,
  level up and enforce character requirements.
- **Items:** picking up, equipping, moving and stacking items; rarity, modifiers and stat recalculation.
  Life, Mana and utility flasks restore resources or grant temporary effects.
- **NPCs and trading:** dialogue, buying and selling items, and vendor stock.
- **Multiplayer:** parties, friends, chat and player-to-player trading.
- **Stash and hideouts:** personal and guild stashes, specialized tabs and personal hideouts.
- **Campaign:** quest chains across Acts 1–10 and the Epilogue, scripted story events and individual multi-phase bosses.
- **Endgame:** maps and the atlas, the endgame storylines, and approximately two thirds of the league mechanics.

## Contributing

Want to help build it? See [CONTRIBUTING.md](CONTRIBUTING.md). If you're contributing to the project, we highly recommend joining the Discord, as this is the quickest and most direct way for us to discuss your PRs or issues.

## License

Licensed under [GPL-2.0](LICENSE); bundled components are in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

LocalExile was built with the extensive use of LLMs, combined with a human maintainer team to maintain code quality and minimise regressions due to the high amount of contributions we receive. Pull requests are welcome and encouraged.
