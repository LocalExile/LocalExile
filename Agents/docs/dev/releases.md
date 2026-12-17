# Releases

A release is a zip for each system: unzip, run `LocalExile.exe` (`./LocalExile` on Linux), and with their own 3.29.3c
client Windows players need nothing else; Linux players also need umu-launcher. A release ships no Python.
Contributors keep working from a checkout with `live.ps1` ([GettingStarted](../../GettingStarted.md)).

## Making one

Before starting the Release workflow, open PowerShell in the checkout of the exact commit to release and run
`pwsh -File scripts/release/check-gm-commands.ps1`. The check builds the Release Gateway tests, downloads each pinned
GM Commands ZIP, verifies its hash, and loads it with the Game module. A disposable player sends `/pos` and
`/death_screen 02`. The test reads both replies from a loopback connection and builds its temporary databases from
the checkout's SQL. It can run on a machine without a game client or extracted game data. Continue when each version prints
`PASS GM Commands` and the command exits successfully. To use downloaded ZIPs, append `-ZipDirectory <folder>`.

1. Actions > **Release** > Run workflow, on `main`, with the version (`0.2.0`, or `0.2.0-beta.1` for a pre-release).
2. The workflow (`.github/workflows/release.yml`) builds each package on a hosted runner of its own system, Windows and
   Ubuntu, runs no tests, attests each zip and creates one **draft** release with the notes, both zips and their
   `.sha256`. If either build fails there is no draft. It cannot check the real client: the runners have neither the
   client nor `data/`.
3. Download the draft's zips, extract each into a new folder and play through it with the real client: the `-win-x64`
   one on Windows, the `-linux-x64` one on Linux. Use a separate folder from any checkout, and close every other client
   first.
4. Write the Highlights in the notes, then publish. Publishing creates the tag `v<version>` on the built commit.

To build it again, delete the draft and start the workflow again.
The same package builds by hand in a clean checkout: `.\scripts\release\build-release.ps1 -Version 0.2.0`
(in `artifacts\release\`; it needs the .NET SDK and npm).
Under pwsh on Linux the same script builds `LocalExile-v<version>-linux-x64.zip`: native servers, the client under Proton
through umu-run.

## Versions

SemVer, `0.x` for now: the minor for a release with features or anything that breaks, the patch for fixes.
The workflow prints the bump the commits suggest; the version used is always the one typed.
The client it supports (3.29.3c) is in the notes and `release.json`.
Dev builds keep the default version and no commit, so a commit does not restart a watched Gateway.
Every LocalExile assembly keeps assembly version 1.0.0.0 in every build (`Directory.Build.props`): mods are built against
main and reference the Gateway, Core and the modules as well as `GameServer.Modding`, and a release-numbered copy would
refuse them.

## Commits and notes

Commit subjects on `main` follow [Conventional Commits](https://www.conventionalcommits.org): `feat:`, `fix:`, `perf:`,
`docs:`, `refactor:` become the notes' sections; `chore:`, `ci:`, `build:`, `test:`, `style:` are left out; `!` or a
`BREAKING CHANGE:` line marks a breaking one.
`scripts/release/release-notes.ps1` reads the non-merge commits since the last tag, and other subjects go under Other,
so an unconventional one breaks nothing and nothing is checked before a merge.
Contributors are named by GitHub login, or by commit name when GitHub has no account for it; never by email.
Merge commits stay; no history is rewritten.

## What is in the package

| Path | What |
|---|---|
| `LocalExile.exe` | the launcher (`src/LocalExile`), one self-contained file |
| `app/` | self-contained win-x64, English only: the Auth, Patch and Gateway servers and GamePack (the extraction), sharing one runtime |
| `sql/` | the SQL the servers build the `data/*.db` databases from ([databases](databases.md)) |
| `data/schema/` | the community DAT schema (`schema.min.json` and its MIT `LICENSE`) the Gateway reads for merged mod tables and mod areas |
| `Modules/`, `Mods/Binaries/`, `Leagues/` | built modules and mods; leagues as source, which the Gateway compiles when it starts |
| `Tools/node/`, `Tools/ooz/` | Node (pinned by hash in `build-release.ps1`) and ooz-wasm: GamePack's Oodle decoder |
| `Tools/extract-manifest.json` | `extract-data.ps1`'s `-Servers` entries, each with its published program (never Python) |
| `app/licenses/` | the licenses and the commit it was built from |
| `README.txt`, `release.json` | the player's guide, the version |

The Linux zip is the same without `.exe`: `LocalExile` and `app/` are self-contained linux-x64, `Tools/node/` holds Linux
Node.
`release.json` names its `runtime`.

It keeps a checkout's relative paths, so the servers and tools run unchanged, with the install as working directory.
The zip's one folder is always `LocalExile/`, so an update extracts the new zip over the old; `Client/` and `data/` other than the shipped `data/schema/` (saves, keys, extracted data) are not in it, so they stay.
Folders a release no longer ships stay too; `LocalExile.exe run` and `setup` move those of `RetiredFolders.Paths` (old modules and leagues, most of them mods now) to `backups/retired-<time>/` before anything else.
`build-release.ps1` refuses a package with game files, keys or a save database, or whose client command differs from below.

A tracked file outside `sql/`, `Modules/`, `Leagues/` and `data/schema/` that a server or generator reads from the working tree must be added to `build-release.ps1`, or a release lacks it.
A new `dotnet` tool in the extraction manifest must be published there too; the build fails if it is not.

## The launcher

`LocalExile.exe` always works from its own folder. In order: it checks the client (`Client\`, or asks for a folder and
copies it), runs the extraction with the same manifest and stamps as `extract-data.ps1`, makes the keys and
`Game.patched.exe`, creates an account if there is none, points the client's login list at the local server, starts the
servers, and starts the client. It stays running until the client closes, and the servers end with it (a job object:
also on a crash or a closed window).

**The client starts only one way:** `Client\Game.patched.exe --patching-server 127.0.0.1:<patch port>`, in `ClientLaunch.cs`.
Any other start can update it. The client must be an allowed build (`ClientBuilds.cs`: the SHA-256 of its unpatched
executable), and a Steam install's game files must be that build's too. At `check`, at setup and at
every start the launcher says which build the client is and which versions are supported.

The login list is the one client archive write, the same as `live.ps1`'s: only when it does not already name the local
server, with the original kept in `data/gateway_list.original.txt`. That is why the launcher always copies: a linked
`Client\` writes to the player's only copy of 3.29.3c, and shares its game data, so an update of the player's game can
break the install. `--client-mode link` stays for developers and is never offered; when the link leads to anything but
another LocalExile's `Client\`, every start warns (`ClientInstall.WarnIfLinked`).

`LocalExile.exe --help` lists the commands. `setup` does everything before the servers, `stop` ends this install's
processes, `builds` lists the client builds it runs (for a GUI: what to recognize, and what to fetch from Steam), `--no-client --port-base <n>` runs just the servers on other ports. It asks GitHub once per run whether a newer
release exists and only says so (`--no-update-check` turns it off); it never downloads anything.

### For a GUI: `--json`

With `--json`, standard output is one JSON object per line and nothing asks a question.
Every event has `schema` (1), `event` and `time`; a change that breaks a reader raises `schema`.

| `event` | Other fields |
|---|---|
| `started` | `version` |
| `step` | `id`, `message`: a new part of the work |
| `progress` | `id`, `message`, optional `current`, `total`: at least every 10 s during long work |
| `info`, `warning`, `done` | `message` |
| `value` | `name`, `value`: the answer of `version`, `client-command`, `check` |
| `build` | `version`, `name`, `executableSha256`, optional `steamIndexSha256`, `steamApp`, `steamManifests` (`depot`, `manifest`): one per allowed client build, the answer of `builds`. Steam's ids are text |
| `needs-input` | `option`, `message`, optional `suggestion`: run again with that option |
| `ready` | `patch`, `login`, `gateway`, optional `clientPid` (none with `--no-client`) |
| `error` | `code`, `kind`, `message` |

Exit codes: 0 done, 1 unexpected, 2 usage, 3 client not usable, 4 extraction failed, 5 a server failed, 6 a port in use or
already running, 7 input needed, 8 the client failed to start.
A GUI keeps the process running while the game runs: ending it ends the servers and the client.
`--password-stdin` takes the new account's password as the first line of standard input.

## Limits

- Not code-signed: SmartScreen and antivirus may warn, and `Game.patched.exe` is a modified executable.
- Walk-map capture and hot reload are for checkouts: a release has neither Frida nor the SDK.
  Modules cannot be rebuilt in a release, and mods from elsewhere go in `Mods/Binaries/` built.
- The extraction keeps its file cache in `Tools\re\out\ot`, so it needs space beside the install.
