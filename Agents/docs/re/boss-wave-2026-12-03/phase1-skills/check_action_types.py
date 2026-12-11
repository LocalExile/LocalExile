#!/usr/bin/env python3
"""Cross-check the client's registered ActionTypes against the ActionTypes rows the
monster GrantedEffects actually name.

Reads:
  F:/local exile/data/client.db          (the client's own tables)
  data/decomp.db  (the client's decompiled bodies -> the string-keyed registrar at 0x141947300)
Writes nothing; prints the findings.
"""
import json
import os
import re
import sqlite3
import sys

REPO = r"F:/LocalExile-RE-Database"
HERE = os.path.dirname(os.path.abspath(__file__))

client = sqlite3.connect(r"F:/local exile/data/client.db")
decomp = sqlite3.connect(os.path.join(REPO, "data", "decomp.db"))


def registered_actions():
    rows = decomp.execute(
        "select va, body from source_fts where source_fts match 'FUN_141947300'").fetchall()
    out = {}
    for va, body in rows:
        for m in re.finditer(r'FUN_141947300\(\s*"([A-Za-z0-9_]+)"', body):
            out.setdefault(m.group(1), set()).add(va)
    return {k: sorted(v) for k, v in out.items()}


def table(name):
    cur = client.execute("select * from %s" % name)
    cols = [d[0] for d in cur.description]
    return [dict(zip(cols, r)) for r in cur.fetchall()]


REG = registered_actions()
print("client-registered action names:", len(REG))

active = table("ActiveSkills")
atypes = table("ActionTypes")
astypes = table("ActiveSkillType")
ge = table("GrantedEffects")
var = table("MonsterVarieties")

active_type_ids = [r["Id"] for r in astypes]
atype_ids = [r["Id"] for r in atypes]
print("ActiveSkills rows: %d  ActionTypes rows: %d  GrantedEffects rows: %d  MonsterVarieties rows: %d"
      % (len(active), len(atypes), len(ge), len(var)))

# ActiveSkills.ActiveSkillTypes is a list of ActiveSkillType row indices.
ast_row_of = {r["_row"]: r["Id"] for r in astypes}


def as_int(v):
    if isinstance(v, int):
        return v
    try:
        return int(str(v))
    except (TypeError, ValueError):
        return None


def types_of(a):
    out = set()
    for t in (a.get("ActiveSkillTypes") or []):
        t = as_int(t)
        if t is not None and 0 <= t < len(active_type_ids):
            out.add(active_type_ids[t])
    return out


def action_type_name(a):
    t = as_int(a.get("ActionType"))
    if t is None or not (0 <= t < len(atype_ids)):
        return None
    return atype_ids[t]


# ---- 1. the ActionTypes rows the monster effects use, and whether the client implements them
used = {}
for e in ge:
    a = as_int(e.get("ActiveSkill"))
    if a is None or not (0 <= a < len(active)):
        continue
    name = action_type_name(active[a])
    used.setdefault(name, []).append(e["_row"])

no_impl = {n: rows for n, rows in used.items() if n is not None and n not in REG}
print("\n== ActionTypes rows named by a GrantedEffects.ActiveSkill ==")
print("distinct ActionTypes reached:", len(used))
print("reached but NOT registered in the client:", len(no_impl))
for n in sorted(no_impl):
    print("   %-46s %d effects" % (n, len(no_impl[n])))

no_type = [e for e in ge if e.get("ActiveSkill") is None]
print("GrantedEffects rows with no ActiveSkill at all:", len(no_type))

# ---- 2. which monster varieties reach an unimplemented ActionType
hit = {}
for v in var:
    for e in (v.get("GrantedEffectsKeys") or []):
        try:
            e = int(e)
        except (TypeError, ValueError):
            continue
        if not (0 <= e < len(ge)):
            continue
        a = as_int(ge[e].get("ActiveSkill"))
        if a is None or not (0 <= a < len(active)):
            continue
        n = action_type_name(active[a])
        if n in no_impl:
            hit.setdefault(n, []).append((v["Id"], ge[e].get("Id")))

print("\n== monster varieties that reach an ActionType the client does not implement ==")
total = 0
for n in sorted(hit):
    pairs = hit[n]
    total += len(pairs)
    print("   %-40s %d (variety, effect) pairs" % (n, len(pairs)))
    for vid, eid in pairs[:6]:
        print("        %s   <- %s" % (vid, eid))
print("total pairs:", total)

# ---- 3. the server's classification vs the client's: type-based vs ActionType-based
TYPE_ACTION = {"Attack", "Spell", "Projectile"}
srv_only = []
cli_only = []
both = 0
for e in ge:
    a = as_int(e.get("ActiveSkill"))
    if a is None or not (0 <= a < len(active)):
        continue
    t = types_of(active[a])
    srv = bool(t & TYPE_ACTION)
    name = action_type_name(active[a])
    cli = name is not None and name in REG
    if srv and not cli:
        srv_only.append((e["_row"], e.get("Id"), name, sorted(t)))
    elif cli and not srv:
        cli_only.append((e["_row"], e.get("Id"), name, sorted(t)))
    else:
        both += 1
print("\n== server type test vs client ActionType registration ==")
print("both agree the effect is an action:", both)
print("server says action, client has no action class:", len(srv_only))
print("client has an action class, server's type test says no:", len(cli_only))
print("\n-- first 25 'server only' --")
for r in srv_only[:25]:
    print("   row %-6d %-42s ActionType=%-24s types=%s" % (r[0], str(r[1])[:42], str(r[2]), ",".join(r[3])))
print("\n-- first 25 'client only' --")
for r in cli_only[:25]:
    print("   row %-6d %-42s ActionType=%-24s types=%s" % (r[0], str(r[1])[:42], str(r[2]), ",".join(r[3])))
