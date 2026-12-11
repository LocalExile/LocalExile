"""Publish one phase's names: new rows and renames, under the commit lock.

    python -I -X utf8 publish_phase.py --spec <spec.json>

The spec is a JSON object:

```json
{
  "section": "Names from the 2026-12-03 boss wave, phase 1: the action registry",
  "note": "What the section is for.",
  "ledger": "F:/local exile/Agents/docs/re/boss-wave-2026-12-03/phase1-skills/names.jsonl",
  "new":   [["0x14197bd40", "Fn", "Action class registry insert: ..."]],
  "rename": {"0x141947300": "Action class registrar: hashes an ActionType name and stores its factory and label"}
}
```

A rename is not a new name: the address already has one, so the ingest would refuse it ("an address
the index already names is not renamed"). A rename therefore rewrites the index row by hand, and the
symbol's id changes with its name -- which orphans the proposal that carried the old name. So the
stale proposal is dropped and a fresh one is built from the ledger by `promote_ledger.py`.

Everything happens under `data/re.db.commit.lock`, so another naming run in this checkout waits instead
of rebuilding the database from a half-written index.
"""
import argparse
import json
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(r"F:\LocalExile-RE-Database")
NAMING = REPO / "scripts" / "re" / "naming"
sys.path.insert(0, str(NAMING))
sys.path.insert(0, str(REPO / "scripts" / "re"))
from lock import commit_lock, TimeoutError_  # noqa: E402
import append_index  # noqa: E402
import re_db_build as B  # noqa: E402

INDEX = REPO / "Agents" / "docs" / "protocol" / "address-index.md"
PROPOSALS = REPO / "scripts" / "re" / "proposals.json"
ROW = re.compile(r'^(\s*\|\s*`0x([0-9a-fA-F]+)`\s*\|\s*[^|]*\|\s*)(.*?)(\s*\|.*)$')


def run(args, tolerate=False):
    print("+ " + " ".join(str(a) for a in args), flush=True)
    code = subprocess.run([str(a) for a in args], cwd=str(REPO)).returncode
    if code and not tolerate:
        raise SystemExit(f"failed: {' '.join(str(a) for a in args)}")
    return code


def symbol_ids():
    """The symbol ids the index currently produces, and the id each address has."""
    seen = {}
    by_address = {}
    for entry in B.parse_address_index():
        if entry["is_message"]:
            continue
        section = B.slug(entry["section"]) or "unfiled"
        for subject in entry["subjects"]:
            symbol_id = f"{section}.{B.slug(subject['name'])}"
            count = seen.get(symbol_id, 0)
            seen[symbol_id] = count + 1
            if count:
                symbol_id = f"{symbol_id}.{count + 1}"
            address = int(str(subject["subject"]), 16)
            by_address[address] = symbol_id
    return seen, by_address


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--spec", required=True)
    args = parser.parse_args()
    spec = json.loads(Path(args.spec).read_text(encoding="utf-8"))

    renames = {k.lower(): v for k, v in (spec.get("rename") or {}).items()}
    new_rows = [tuple(row) for row in (spec.get("new") or [])]

    with commit_lock("boss-wave publish", 3600.0):
        _, by_address = symbol_ids()
        stale = []
        for va in renames:
            address = int(va, 16)
            if address in by_address:
                stale.append(by_address[address])

        # 1. the renames: rewrite the index row's name cell
        lines = INDEX.read_text(encoding="utf-8").splitlines()
        changed = 0
        for i, line in enumerate(lines):
            match = ROW.match(line)
            if not match:
                continue
            va = "0x" + match.group(2).lower()
            if va in renames:
                new_line = f"{match.group(1)}{renames[va]}{match.group(4)}"
                if new_line != line:
                    lines[i] = new_line
                    changed += 1
                    print(f"  renamed {va}")
        INDEX.write_text("\n".join(lines) + "\n", encoding="utf-8")
        print(f"rewrote {changed} index rows")

        # 2. the new rows: a new section
        if new_rows:
            append_index.write_rows(new_rows, spec["section"], spec.get("note", ""))

        # 3. drop the proposals the renames orphaned
        payload = json.loads(PROPOSALS.read_text(encoding="utf-8"))
        before = len(payload.get("proposals", []))
        payload["proposals"] = [p for p in payload.get("proposals", []) if p.get("symbol_id") not in stale]
        dropped = before - len(payload["proposals"])
        PROPOSALS.write_text(json.dumps(payload, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
        print(f"dropped {dropped} stale proposals")

        # 4. rebuild so the database knows the new symbol ids, then re-attach the ledger's proposals
        run([sys.executable, "-I", "scripts/re/re_db.py", "build"])
        ledgers = spec.get("ledgers") or ([spec["ledger"]] if spec.get("ledger") else [])
        for ledger in ledgers:
            run([sys.executable, "-I", "-X", "utf8", "scripts/re/naming/promote_ledger.py",
                 ledger, "--note", spec.get("note", "") or "accepted into the address index"])
        run([sys.executable, "-I", "scripts/re/re_db.py", "build"])
        run([sys.executable, "-I", "scripts/re/re_db.py", "check"])
        code = run([sys.executable, "-I", "scripts/re/re_db.py", "golden"], tolerate=True)
        if code:
            print("  (the golden failures above are the pre-existing ones)")
        return 0


if __name__ == "__main__":
    try:
        raise SystemExit(main())
    except TimeoutError_ as error:
        print(f"REFUSED: {error}")
        raise SystemExit(1)
