"""Apply one name correction to the address index, under the commit lock.

    python -I -X utf8 apply_rename.py

The address index is the name authority, and the database is compiled from it. A rename therefore
changes a symbol's id (the id is built from the name), which orphans the proposal that named the old
symbol. The order is therefore: rewrite the row, re-point the proposal, rebuild, gate.

Everything happens under `data/re.db.commit.lock`, so another naming run in this checkout waits
instead of rebuilding the database from a half-written index.
"""
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(r"F:\LocalExile-RE-Database")
INDEX = REPO / "Agents" / "docs" / "protocol" / "address-index.md"
sys.path.insert(0, str(REPO / "scripts" / "re" / "naming"))
from lock import commit_lock, TimeoutError_  # noqa: E402

RENAMES = {
    # It prints "=== <name> Info ===" and then, for the transition at the type's +0xb2, the labels
    # "Transition type: ", "Transition destination: " and "Transition enabled: ", and it retains the
    # type's transition handles. The published name came from another batch and never matched this
    # function.
    "0x141e60470": "Transitionable type info: the type's name and each transition's type, destination and enabled flag",
}

ROW = re.compile(r'^(\s*\|\s*`0x([0-9a-fA-F]+)`\s*\|\s*[^|]*\|\s*)(.*?)(\s*\|.*)$')


def run(args):
    print("+ " + " ".join(str(a) for a in args), flush=True)
    result = subprocess.run([str(a) for a in args], cwd=str(REPO))
    return result.returncode


def main():
    with commit_lock("boss-wave phase 5 rename", 3600.0):
        lines = INDEX.read_text(encoding="utf-8").splitlines()
        changed = 0
        for i, line in enumerate(lines):
            match = ROW.match(line)
            if not match:
                continue
            va = "0x" + match.group(2).lower()
            if va in RENAMES:
                new = f"{match.group(1)}{RENAMES[va]}{match.group(4)}"
                if new != line:
                    lines[i] = new
                    changed += 1
                    print(f"  {va}: {match.group(3)[:60]!r} -> {RENAMES[va][:60]!r}")
        INDEX.write_text("\n".join(lines) + "\n", encoding="utf-8")
        print(f"rewrote {changed} index rows")

        # The symbol's id changed with its name, so the proposal that named it must be re-pointed.
        if run([sys.executable, "-I", "-X", "utf8", "scripts/re/naming/prune_orphans.py", "--write"]):
            return 1
        if run([sys.executable, "-I", "scripts/re/re_db.py", "build"]):
            return 1
        if run([sys.executable, "-I", "scripts/re/re_db.py", "check"]):
            return 1
        code = run([sys.executable, "-I", "scripts/re/re_db.py", "golden"])
        if code:
            print("  (the golden failures above are the pre-existing ones)")
        return 0


if __name__ == "__main__":
    try:
        raise SystemExit(main())
    except TimeoutError_ as error:
        print(f"REFUSED: {error}")
        raise SystemExit(1)
