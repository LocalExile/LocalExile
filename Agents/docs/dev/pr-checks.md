# Pull request checks

Docs, comments and issues reach agents as text they may act on, so a change to them can be a prompt injection.

## Docs scan

`.github/workflows/docs-scan.yml` runs `.github/scripts/scan-docs.py` on the lines a pull request adds.
It runs as it is on `main` and only reads the diff.
Its comment names a rule and a place, never the matched text.

| Result | Rules |
|---|---|
| Blocks the merge | hidden Unicode (all text files), HTML comments and non-rendering Markdown |
| Needs the maintainer's review | links to hosts outside the allowed list, command-like phrasing, encoded text, raw HTML that can hide or load content (docs and code comments only) |

For a review finding, the maintainer reads the lines, approves that commit and re-runs the check.
A new push needs a new approval.
A clean scan does not show that a doc is true: plain false statements pass.

## SQL

`.github/workflows/sql.yml` runs `.github/scripts/check-sql.py` on a pull request that touches `sql/`: a new update only
in `sql/updates/pending_<db>/`, no change to a merged file, no rows in `base/`, LF line ends, no tabs or trailing spaces,
a final `;`. Then it builds every database from scratch in the updater's order ([databases](databases.md)); a file
that fails names itself and the error.

## Tests

`.github/workflows/tests.yml` builds the solution and runs the Data, Core and Gateway suites on every pull request, on a
machine that has only what is in git. A test that needs an extracted game file shows as skipped there
(`GameFilesFact`, `ClientArchiveFact` in `tests/GameServer.Gateway.Tests/Needs.cs`): 18 of 1076 on 2026-11-17, the
level generation and some boss rooms, which still need a local run.

## Protected files

`.github/CODEOWNERS` lists what only the maintainer can approve: agent instructions and guides, repository controls,
build files and dependencies, the reviewer warnings script, the launcher, the patch server, mod loading, the SQL schema
and the `auth` and `characters` updates, and legal files.
Gateway and module code is not on the list and still runs on the machine of whoever launches it, so review it as code.

## Reviewer warnings

`scripts/dev/pr_warnings.py` lists what a reviewer has to look at by hand in what a pull request adds: new projects
and packages, network and process calls, the user's profile and key files, risky SQL, added binaries and scripts, and
the docs scan's phrasing rules on code, data and the pull request's own text. `--help` has its modes.
It only reads and only warns: nothing it reports blocks a merge, and a quiet report does not show that a change is
safe. The rules match text, so they find the careless and the plain, not what was hidden on purpose.
Loopback sockets and deletes inside `tests/` are not reported: the tests work that way.
Use the copy on `main`, not the pull request's own.

## Labels and claiming

| Label | Means |
|---|---|
| `BLOCKED` | waits on another pull request, named in a comment |
| `protected-files` | changes a path in `.github/CODEOWNERS`, so it needs that path's owner (managed automatically by `.github/workflows/pr-hygiene.yml`) |
| `extra-tests` | maintainer override allowing a pull request to exceed the `<= 2` net new tests cap in `PR hygiene` |

A maintainer who starts on a pull request or an issue assigns themselves; one with no assignee is free.

`pr_queue.py` (`scripts/dev/pr_queue.py`, Git 2.41 or newer) reads every open pull request and lists the `BLOCKED` and
`protected-files` labels to add and the ones nothing was found for, along with conflicts with `main`, requested changes,
and failing checks, without changing anything:

- A conflict counts when the merge into `main` fails locally and is reported in the queue output. One that GitHub shows
  only in the lists ("Merging lists" below) needs no action.
- A pull request that contains another open one's head commit is stacked on it and gets `BLOCKED`.
- A person may have set `BLOCKED` for a reason Git does not show, so look before taking it off.

## PR hygiene

`.github/workflows/pr-hygiene.yml` runs `.github/scripts/check-pr.py` on pull requests (including label changes, without
checking out PR code):

- **Errors that fail the PR hygiene job**
  - PR title must follow Conventional Commits (`feat:`, `fix:`, `docs:`, ...) within 120 characters.
  - `## What changes` and `## Layer` from `.github/pull_request_template.md` must be filled in.
  - New or modified module content belongs under `Modules/Core/`. The shared `Modules/Directory.Build.props` and
    removal of misplaced content are allowed.
  - Added prose lines in `Agents/status/*.md` stay `<= 120` characters, and touched status or roadmap files cannot
    keep duplicate bullet or table entries introduced by the PR. Separate tables may repeat column headings.
  - Net added tests (attributes ending in `Fact` or `Theory`) must stay `<= 2` unless a maintainer adds the `extra-tests` label; no test attributes inside `Modules/`.
- **Advisory warnings**
  - The unused-method check flags new method names with no other match in production code. Check the callers before
    removing a method. Published mods and reflection can use methods the search misses.
  - Other advisories cover missing verification details, micro-PRs, documentation churn, changes over 1,000 lines in
    `src/` and `Modules/`, and changes to save, authentication, trade or inventory paths.
- Adds or removes the `protected-files` label automatically when a pull request touches or stops touching paths in
  `.github/CODEOWNERS`.
- Authors should resolve failing `PR hygiene` and `Tests` checks before requesting maintainer review rather than relying
  on maintainers to push hygiene fix-up commits.

The Gateway suite checks compiled Game module fields for raw `ConditionalWeakTable` storage, including catalog
caches. `RuleTableUsageTests` exempts existing fields by exact declaring type and name. Use `RuleTable` or `Store`
for new state that must clear on unload.

## Fidelity audit (local)

`scripts/re/fidelity_audit.py` checks the `Modules/Core/Content/*` modules plus the QuestObjects, Atlas, NPC,
GatewayQuest and GameQuestEngine surfaces against local `data/client.db` and `data/game-files.zip` (not present in
GitHub Actions). Before opening a PR that touches one of those surfaces, run:

```powershell
python scripts/re/fidelity_audit.py --calibrate upstream/main --surface <Surface> --fail-on-regression
```

Passing `--fail-on-regression` with `--calibrate` exits with code `2` (advisory warning) when the branch introduces new
client-contract findings over the merge base, and `0` otherwise. Editing a line that already has a finding, or renaming
its file, reports it again. Quest reachability is not compared.

## Maintainer cross-review norm

- Small, low-risk maintainer PRs follow the usual merge process, including any required code-owner approval.
- Request cross-maintainer review (avoid self-merging) on any PR that changes `> 1,000` lines of `src/` + `Modules/`
  code **or** touches saves, auth, trade, or inventory integrity (`Saves/`, `Auth/`, `PlayerInventories`, `Trade`,
  `ItemMoves`).
- Split large new league mechanics into two PRs when practical (PR 1: data, `SaveRows`, core rules; PR 2: wire
  presentation, co-op, live client) and run through [review-checklist.md](review-checklist.md).

## Stale PRs and issues

`.github/workflows/stale.yml` marks inactive threads with `stale` and closes them if there is no follow-up:

- Draft pull requests: marked `stale` after 2 days without activity, closed at day 7 if still a draft
  (`.github/scripts/stale-drafts.py`; exempt if `BLOCKED`).
- Ready pull requests: marked `stale` after 14 days without activity, closed after 7 more days (exempt if `BLOCKED`).
- Issues: marked `stale` after 5 days without activity, closed at day 14 (9 days after `stale`; exempt if `Planned`,
  `In progress`, or `BLOCKED`).

## Fast-close policy

Maintainers may close a pull request immediately with a short canned reason when it falls into one of these cases:

- **Unbatched micro-cleanup or doc wording**: "Closing as unbatched micro-cleanup/doc wording; please batch small
  changes into one pull request."
- **Missing verification evidence**: "Closing for missing verification evidence; reopen once client, log, campaign, or
  RE verification is included."
- **Author cannot explain the diff**: "Closing because the diff is not explained by the author."

## Merging lists

`.gitattributes` merges the status, roadmap and index files by keeping both sides' lines, in local Git only.
GitHub's merge API ignores it and reports a conflict, so when a pull request conflicts only in these files, run
`git merge origin/main` locally and push: no hand edits are needed.
Two edits of one entry therefore both stay without a conflict: when you see that, remove the old one.
Everything else in `Agents/` conflicts as normal.
