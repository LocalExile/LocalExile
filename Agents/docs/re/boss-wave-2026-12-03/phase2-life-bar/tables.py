#!/usr/bin/env python
# Phase 2: produce the tables the finding document quotes.
#
# Run from the RE project root:
#   python -I "F:/local exile/Agents/docs/re/boss-wave-2026-12-03/phase2-life-bar/tables.py"
import os, re, sqlite3, json

OT_ALL = r"F:\LocalExile-RE-Database\Tools\re\out\otall"
CLIENT_DB = r"F:\local exile\data\client.db"
OUT = os.path.dirname(os.path.abspath(__file__))
EXT = re.compile(r'^\s*extends\s+(.+)$', re.M)


def read_text(path):
    with open(path, "rb") as fh:
        b = fh.read()
    if b[:2] in (b"\xff\xfe", b"\xfe\xff"):
        return b.decode("utf-16")
    if len(b) > 3 and b[1] == 0 and b[3] == 0:
        return b.decode("utf-16-le")
    return b.decode("utf-8", "replace")


types = {}
for dp, _d, fs in os.walk(OT_ALL):
    for fn in fs:
        if not fn.endswith(".ot"):
            continue
        rel = os.path.relpath(os.path.join(dp, fn), OT_ALL).replace("\\", "/")
        t = read_text(os.path.join(dp, fn))
        ps, seen = [], set()
        for m in EXT.finditer(t):
            for n in re.findall(r'"([^"]+)"', m.group(1)):
                if n != "nothing" and n not in seen:
                    seen.add(n)
                    ps.append(n)
        types[rel[:-3].lower()] = {"extends": ps, "text": t, "path": rel[:-3]}


def chain(p):
    out, seen, fr = [], set(), [p.lower()]
    while fr:
        c = fr.pop(0)
        if not c or c == "nothing" or c in seen or c not in types:
            continue
        seen.add(c)
        out.append(c)
        fr.extend(x.lower() for x in types[c]["extends"])
    return out


LB, BB = "metadata/monsters/bosslifebar", "metadata/monsters/bossbase"
db = sqlite3.connect(CLIENT_DB)
cur = db.cursor()
cur.execute("select _row, Id, BossHealthBar, BaseMonsterTypeIndex from MonsterVarieties order by _row")
rows = cur.fetchall()

bar = [r for r in rows if r[2]]
has_state = [(r, chain(r[3])) for r in rows]
with_state = [(r, ch) for r, ch in has_state if LB in ch or BB in ch]
flagged_with_state = [(r, ch) for r, ch in with_state if r[2]]
flagged_without_state = [(r, ch) for r, ch in has_state if r[2] and not (LB in ch or BB in ch)]
state_without_flag = [(r, ch) for r, ch in with_state if not r[2]]

print(f"MonsterVarieties rows                    : {len(rows)}")
print(f"BossHealthBar = 1                        : {len(bar)}")
print(f"rows whose .ot chain has boss_life_bar   : {len(with_state)}")
print(f"  ... and BossHealthBar = 1              : {len(flagged_with_state)}")
print(f"  ... and BossHealthBar = 0              : {len(state_without_flag)}")
print(f"BossHealthBar = 1, no boss_life_bar state : {len(flagged_without_state)}")
for r, ch in flagged_without_state:
    print(f"    row {r[0]:>6} {r[1]}")
    print(f"           chain: {' > '.join(ch[:5])}")
print()
print("distinct types with the state            :",
      len({r[3].lower() for r, ch in with_state}))
print("distinct types with BossHealthBar=1      :",
      len({r[3].lower() for r, ch in flagged_with_state}))

# the Kalguur (Settlers) bosses the server sends global_first_aggro to
def declares(text, state):
    m = re.search(r'define_shared_state\s*=\s*"([^"]*)"', text)
    return bool(m) and state in m.group(1)


print("\n--- LeagueKalguur rows with BossHealthBar = 1")
for r, ch in with_state:
    if "kalguur" in r[1].lower():
        print(f"    row {r[0]:>6} {r[1]}")
        print(f"           BossLifeBar={'Y' if LB in ch else 'n'} BossBase={'Y' if BB in ch else 'n'} "
              f"global_first_aggro in the chain: "
              f"{'Y' if any(declares(types[c]['text'], 'global_first_aggro') for c in ch) else 'n'} "
              f"first_aggro in the chain: "
              f"{'Y' if any(declares(types[c]['text'], 'first_aggro') for c in ch) else 'n'}")

# the table for the document: every row with the two conditions
with open(os.path.join(OUT, "lifebar-varieties.tsv"), "w", encoding="utf-8", newline="\n") as fh:
    fh.write("row\tvariety\tBossHealthBar\thas_boss_life_bar_state\tbase_type\n")
    for r, ch in sorted(has_state, key=lambda x: x[0][0]):
        state = "yes" if (LB in ch or BB in ch) else "no"
        fh.write(f"{r[0]}\t{r[1]}\t{r[2]}\t{state}\t{r[3]}\n")
print(f"\nwrote {os.path.join(OUT, 'lifebar-varieties.tsv')}")
