# Phase 4 probe: which Animation.dat row a monster action asks for.
#
# A thin wrapper over F:/LocalExile-RE-Database/scripts/re/action_animations.py, which reads the action side out of the
# client's own code (the action classes register by name at 0x141947300; the action's start, vtable +0xf8, asks for its
# animation one of four ways: proj 0x141ba58f0, attack 0x141b58830, melee 0x141c9b060, dataOr 0x141b720e0).
#
# The upstream script opens <REPO>/data/client.db, which this checkout does not carry; the client tables live in the
# server repository at F:/local exile/data/client.db. This wrapper imports the upstream module (its top level reads the
# executable named on the command line) and re-implements only main()'s database access.
#
# usage: python -I action_animations_probe.py <client.exe> <ActionType name> [...]
import os
import sqlite3
import sys

# capstone (and pefile) before the upstream directory joins sys.path: that directory carries a dis.py of its own, which
# would shadow the standard library's dis and break capstone's own import.
import capstone  # noqa: F401,E402
import pefile  # noqa: F401,E402

sys.path.insert(0, r"F:\LocalExile-RE-Database\scripts\re")
import action_animations as aa  # noqa: E402

CLIENT_DB = r"F:\local exile\data\client.db"

db = sqlite3.connect(f"file:{CLIENT_DB}?mode=ro", uri=True)
anim = {r[0]: r[1] for r in db.execute("SELECT _row, Id FROM Animation")}
reg = aa.registry()
for name in aa.NAMES:
    vt = aa.vtable(reg, name)
    if not vt:
        print(f"{name:28} no vtable")
        continue
    out = []
    aa.scan(aa.q(vt + 0xf8), vt, 2, set(), out, anim)
    parts = []
    for kind, value in sorted(set((a, str(b)) for a, b in out)):
        ids = []
        for token in value.split("|"):
            row = next((r for r, i in anim.items() if str(i) == token), None)
            ids.append(f"{token}(row {row})" if row is not None else f"{token}(row ?)")
        parts.append(f"{kind}: {'/'.join(ids)}")
    print(f"{name:28} {hex(vt)} {'; '.join(parts)}")
