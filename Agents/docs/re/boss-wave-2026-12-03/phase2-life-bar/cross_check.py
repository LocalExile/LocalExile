#!/usr/bin/env python
# Phase 2: cross-check the client's rule against the server's own data and the boss fights the
# server hand-scripts (the Settlers league bosses, Doedre, Sirus, Kitava).
#
# Run from the RE project root:
#   python -I "F:/local exile/Agents/docs/re/boss-wave-2026-12-03/phase2-life-bar/cross_check.py"
import os, re, sqlite3, json

OT_ALL = r"F:\LocalExile-RE-Database\Tools\re\out\otall"
CLIENT_DB = r"F:\local exile\data\client.db"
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


db = sqlite3.connect(CLIENT_DB)
cur = db.cursor()
cur.execute("select _row, Id, BossHealthBar, BaseMonsterTypeIndex from MonsterVarieties")
rows = cur.fetchall()
byid = {r[1]: r for r in rows}


def report(label, ids):
    print(f"\n--- {label}")
    for i in ids:
        r = byid.get(i)
        if not r:
            # find by suffix
            cand = [x for x in rows if x[1].lower().endswith(i.lower())]
            if len(cand) == 1:
                r = cand[0]
        if not r:
            print(f"    {i}: NOT a MonsterVarieties row")
            continue
        ch = chain(r[3])
        lb = "metadata/monsters/bosslifebar" in ch
        bb = "metadata/monsters/bossbase" in ch
        print(f"    row {r[0]:>6} bar={r[2]}  BossLifeBar={'Y' if lb else 'n'} BossBase={'Y' if bb else 'n'}  {r[1]}")


report("Settlers bosses the server sends global_first_aggro to",
       ["AdmiralValerius", "BanditLord", "BlackKnight"])
report("the hand-scripted fights",
       ["DoedreSewers", "DoedreSoul", "Sirus", "Kitava", "BrineKing", "VaalOversoul", "UnholyTrio"])
report("the four BossHealthBar=1 rows with no BossLifeBar in the chain",
       ["Metadata/Monsters/Breach/WildBreachBoss",
        "Metadata/Monsters/DeepwaterLeague/EelBossRiderFake",
        "Metadata/Monsters/LeagueUltimatum/TrialMaster/TrialMasterBossProjectileApparition",
        "Metadata/Monsters/LeagueUltimatum/TrialMaster/TrialMasterBossSlamApparition_"])

# the server's own shared-state table vs the client's .ot files
print("\n--- the server's object_type_shared_states vs the .ot files")
cur.execute("select name, count(distinct type) from object_type_shared_states where name in "
            "('boss_life_bar','disable_life_bar','global_first_aggro','first_aggro') group by name")
for n, c in cur.fetchall():
    print(f"    {n}: {c} server types")
# how many .ot files declare each state in define_shared_state
for key in ("boss_life_bar", "disable_life_bar", "global_first_aggro", "first_aggro"):
    dec = [types[p]["path"] for p in types
           if re.search(r'define_shared_state\s*=\s*"[^"]*\b' + key + r'\b', types[p]["text"])]
    print(f"    {key}: {len(dec)} .ot files declare it -> {dec[:6]}")
