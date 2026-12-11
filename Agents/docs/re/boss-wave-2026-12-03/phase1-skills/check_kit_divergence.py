#!/usr/bin/env python3
"""Where the server's kit mirror diverges from the client's own action registry.

The client decides what a granted effect can *be* by one thing: the ActiveSkills row's
ActionType, looked up in the string-keyed registrar at 0x141947300. An effect whose
ActionType is registered has an action class the client will instantiate and play; an
effect whose ActionType is not registered has none, whatever its ActiveSkillTypes say.

The server decides it by two things: the ActiveSkillTypes (Attack/Spell/Projectile) and
the GrantedEffects.Id string. This script lists the effects the client can play and the
server drops, per monster variety.

Usage (from the server repo root):
    set Game_CLIENT_DB=F:/local exile/data/client.db
    python -I Agents/docs/re/boss-wave-2026-12-03/phase1-skills/check_kit_divergence.py
"""
import json
import os
import re
import sqlite3
import sys

REPO = r"F:/LocalExile-RE-Database"
HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(REPO, "scripts", "re"))
sys.path.insert(0, os.path.join(REPO, "scripts", "dev"))

import monster_skill_coverage as cov  # noqa: E402  (the Python mirror of the server's rules)

DECOMP = os.path.join(REPO, "data", "decomp.db")


def registered_actions():
    con = sqlite3.connect(DECOMP)
    rows = con.execute(
        "select va, body from source_fts where source_fts match 'FUN_141947300'").fetchall()
    out = {}
    for va, body in rows:
        for m in re.finditer(r'FUN_141947300\(\s*"([A-Za-z0-9_]+)"', body):
            out.setdefault(m.group(1), set()).add(va)
    con.close()
    return {k: sorted(v) for k, v in out.items()}


REG = registered_actions()
d = cov.Data()

# The client's own action-type registry, per effect.
def client_action_type(e):
    a = d.ge[e].get("ActiveSkill")
    if a is None or not (0 <= a < len(d.active)):
        return None
    at = d.active[a].get("ActionType")
    if at is None or not (0 <= at < len(d.action_types)):
        return None
    return d.action_types[at]


def client_has_action(e):
    name = client_action_type(e)
    return name is not None and name in REG


# Server-side tests, straight from the mirror in monster_skill_coverage.py.
def server_is_usable(e):
    return cov.is_usable(d, e)


def server_ordinary_excluded(e):
    return cov.ordinary_excluded(d, e)


varieties = d.varieties
rows = []
for vi, v in enumerate(varieties):
    vid = v.get("Id") or ""
    if not vid:
        continue
    effects = [int(e) for e in (v.get("GrantedEffectsKeys") or [])
               if str(e).strip().lstrip("-").isdigit() and 0 <= int(e) < len(d.ge)]
    if not effects:
        continue
    dropped_client_can_play = []
    kept = []
    for e in dict.fromkeys(effects):
        if not client_has_action(e):
            continue
        if server_is_usable(e):
            kept.append(e)
        else:
            dropped_client_can_play.append(e)
    if not dropped_client_can_play:
        continue
    rows.append(dict(
        variety=vid,
        boss_health_bar=bool(v.get("BossHealthBar")),
        granted=len(effects),
        client_actions=sum(1 for e in dict.fromkeys(effects) if client_has_action(e)),
        server_kept=len(kept),
        dropped=[(e, d.eid(e), client_action_type(e)) for e in dropped_client_can_play],
    ))

print("varieties with a granted effect the client can play and the server drops:", len(rows))
boss = [r for r in rows if r["boss_health_bar"]]
print("  of which a boss life bar:", len(boss))

# group the dropped effects by (effect id, action type)
from collections import Counter
c = Counter()
for r in rows:
    for e, eid, at in r["dropped"]:
        c[(eid, at)] += 1
print("\n== dropped effects by (GrantedEffects.Id, client ActionType) ==")
for (eid, at), n in c.most_common(60):
    print("   %-46s ActionType=%-30s %d varieties" % (str(eid)[:46], str(at), n))

out = os.path.join(HERE, "kit-divergence.json")
with open(out, "w", encoding="utf-8") as f:
    json.dump(rows, f, indent=1, ensure_ascii=False)
print("\nper-variety detail:", out)

# The boss varieties that lose a skill, with the skill they lose.
print("\n== boss varieties (BossHealthBar) that lose a skill ==")
for r in sorted(boss, key=lambda x: -len(x["dropped"]))[:40]:
    names = ", ".join("%s(%s)" % (eid, at) for _, eid, at in r["dropped"])
    print("   %-62s %s" % (r["variety"][:62], names[:120]))
