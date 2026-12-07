#!/usr/bin/env python3
"""Automated --first-parent git bisect and SQL-safe rollback triage for LocalExile maintainer testbench regressions.

Creates a disposable git worktree so the caller's checkout is never mutated, runs `git bisect start --first-parent`
between <bad> and <good> using `scripts/bench/run.py --pillar <pillar> --bisect`, identifies the exact culprit merge
commit / PR number, and classifies whether plain `git revert -m 1` is safe or whether merged `sql/updates/` files
require a fix-forward commit instead.
"""
from __future__ import annotations

import argparse
import json
import re
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
PR_NUM_RE = re.compile(r"(?:Merge pull request #|(?:\(#))(\d+)")
SQL_IMMUTABLE_PREFIXES = ("sql/updates/world/", "sql/updates/client/", "sql/updates/characters/", "sql/updates/auth/", "sql/updates/ruthless/", "sql/updates/client_fixes/")


def run_git(args: list[str], cwd: Path = ROOT, check: bool = True) -> subprocess.CompletedProcess[str]:
    return subprocess.run(
        ["git", *args],
        cwd=cwd,
        check=check,
        capture_output=True,
        text=True,
        encoding="utf-8",
        errors="replace",
    )


def parse_pr_number(subject: str) -> int | None:
    m = PR_NUM_RE.search(subject)
    return int(m.group(1)) if m else None


def classify_rollback_safety(changed_files: list[str], commit_sha: str, is_merge: bool) -> dict:
    """Merged sql/updates/<db> files are recorded by SHA-1 in SqlUpdater and must never be removed or edited."""
    sql_updates = [p for p in changed_files if p.startswith(SQL_IMMUTABLE_PREFIXES)]
    if sql_updates:
        return {
            "policy": "fix-forward-only",
            "reason": (
                "Commit adds or touches merged sql/updates/ files recorded by SqlUpdater SHA-1; "
                "reverting them breaks existing databases. Write a corrective pending SQL update or code fix forward."
            ),
            "sql_files": sql_updates,
            "suggested_command": None,
        }
    cmd = f"git revert -m 1 {commit_sha}" if is_merge else f"git revert {commit_sha}"
    return {
        "policy": "safe-revert",
        "reason": "Code/config-only commit (no merged sql/updates/ files); safe rollback candidate.",
        "sql_files": [],
        "suggested_command": cmd,
    }


def inspect_culprit(sha: str, cwd: Path = ROOT) -> dict:
    meta = run_git(["show", "-s", "--format=%H%n%P%n%an%n%ae%n%ai%n%s", sha], cwd=cwd).stdout.splitlines()
    full_sha = meta[0].strip()
    parents = meta[1].strip().split()
    author = meta[2].strip()
    email = meta[3].strip()
    authored_at = meta[4].strip()
    subject = meta[5].strip() if len(meta) > 5 else ""
    is_merge = len(parents) > 1

    if parents:
        diff_files = run_git(["diff", "--name-only", parents[0], full_sha], cwd=cwd).stdout.splitlines()
    else:
        diff_files = run_git(["show", "--pretty=", "--name-only", full_sha], cwd=cwd).stdout.splitlines()
    changed_files = [f.strip() for f in diff_files if f.strip()]

    return {
        "sha": full_sha,
        "short_sha": full_sha[:9],
        "is_merge": is_merge,
        "pr_number": parse_pr_number(subject),
        "author": author,
        "email": email,
        "date": authored_at,
        "subject": subject,
        "changed_files": changed_files,
        "rollback": classify_rollback_safety(changed_files, full_sha[:9], is_merge),
    }


def format_triage_markdown(pillar: str, bad: str, good: str, culprit: dict) -> str:
    pr_tag = f"PR #{culprit['pr_number']}" if culprit.get("pr_number") else culprit["short_sha"]
    rb = culprit["rollback"]
    lines = [
        f"### Bisect Triage: `{pillar}`",
        "",
        f"- **Range:** `{good[:9]}..{bad[:9]}` (`--first-parent`)",
        f"- **Culprit:** `{culprit['short_sha']}` ({pr_tag}) by `{culprit['author']}` — {culprit['subject']}",
        f"- **Rollback Policy:** `{rb['policy']}` — {rb['reason']}",
    ]
    if rb.get("suggested_command"):
        lines.append(f"- **Rollback Command:** `{rb['suggested_command']}`")
    if rb.get("sql_files"):
        lines.append(f"- **SQL Updates:** {', '.join(f'`{f}`' for f in rb['sql_files'][:10])}")
    lines.append(f"- **Reproduce Locally:** `python3 scripts/bench/run.py --pillar {pillar}`")
    if culprit["changed_files"]:
        sample = ", ".join(f"`{f}`" for f in culprit["changed_files"][:10])
        more = f" (+{len(culprit['changed_files']) - 10} more)" if len(culprit["changed_files"]) > 10 else ""
        lines.append(f"- **Touched Files:** {sample}{more}")
    return "\n".join(lines) + "\n"


def run_bisect(
    pillar: str,
    good_ref: str,
    bad_ref: str = "HEAD",
    baseline_path: Path | None = None,
    alloc_only: bool = False,
    seed: int = 32901,
) -> dict:
    good_sha = run_git(["rev-parse", good_ref]).stdout.strip()
    bad_sha = run_git(["rev-parse", bad_ref]).stdout.strip()
    if good_sha == bad_sha:
        raise ValueError(f"good and bad resolve to the same commit ({good_sha[:9]})")

    tmp_dir = Path(tempfile.mkdtemp(prefix="localexile-bisect-"))
    worktree = tmp_dir / "wt"
    try:
        run_git(["worktree", "add", "--detach", str(worktree), bad_sha])
        # Symlink extracted local data/game-files.zip and data/client.db read-only if present to speed bisect steps.
        src_data = ROOT / "data"
        wt_data = worktree / "data"
        wt_data.mkdir(exist_ok=True)
        for name in ("game-files.zip", "client.db", "world.db"):
            src = src_data / name
            dst = wt_data / name
            if src.is_file() and not dst.exists():
                try:
                    dst.symlink_to(src)
                except OSError:
                    shutil.copy2(src, dst)

        run_script = (ROOT / "scripts" / "bench" / "run.py").resolve()
        cmd = [
            sys.executable, str(run_script),
            "--repo", str(worktree),
            "--pillar", pillar,
            "--seed", str(seed),
            "--bisect",
        ]
        if baseline_path is not None:
            cmd.extend(["--perf-baseline", str(baseline_path.resolve())])
        if alloc_only:
            cmd.append("--alloc-only")

        run_git(["bisect", "start", "--first-parent", bad_sha, good_sha], cwd=worktree)
        proc = run_git(["bisect", "run", *cmd], cwd=worktree, check=False)

        culprit_match = re.search(r"^([0-9a-f]{40}) is the first bad commit", proc.stdout, re.MULTILINE)
        if not culprit_match:
            return {
                "ok": False,
                "pillar": pillar,
                "good": good_sha,
                "bad": bad_sha,
                "error": "git bisect did not isolate a single bad commit",
                "stdout_tail": proc.stdout[-2000:],
                "stderr_tail": proc.stderr[-2000:],
            }

        culprit_sha = culprit_match.group(1)
        culprit = inspect_culprit(culprit_sha, cwd=ROOT)
        return {
            "ok": True,
            "pillar": pillar,
            "good": good_sha,
            "bad": bad_sha,
            "culprit": culprit,
            "markdown": format_triage_markdown(pillar, bad_sha, good_sha, culprit),
        }
    finally:
        run_git(["bisect", "reset"], cwd=worktree, check=False)
        run_git(["worktree", "remove", "--force", str(worktree)], cwd=ROOT, check=False)
        shutil.rmtree(tmp_dir, ignore_errors=True)


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--pillar", required=True, help="failed pillar name to bisect (e.g. combat, perf, lockstep-predictive)")
    parser.add_argument("--good", required=True, help="last known green commit/ref")
    parser.add_argument("--bad", default="HEAD", help="failing commit/ref (default HEAD)")
    parser.add_argument("--perf-baseline", type=Path, default=None)
    parser.add_argument("--alloc-only", action="store_true")
    parser.add_argument("--seed", type=int, default=32901)
    parser.add_argument("--json-out", type=Path, default=None)
    args = parser.parse_args(argv)

    result = run_bisect(
        pillar=args.pillar,
        good_ref=args.good,
        bad_ref=args.bad,
        baseline_path=args.perf_baseline,
        alloc_only=args.alloc_only,
        seed=args.seed,
    )
    if args.json_out:
        args.json_out.parent.mkdir(parents=True, exist_ok=True)
        args.json_out.write_text(json.dumps(result, indent=2) + "\n", encoding="utf-8")

    if result["ok"]:
        print(result["markdown"])
        return 0
    print(f"[bisect] FAILED: {result.get('error')}", file=sys.stderr)
    print(result.get("stderr_tail", ""), file=sys.stderr)
    return 1


if __name__ == "__main__":
    raise SystemExit(main())
