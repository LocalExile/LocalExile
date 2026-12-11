#!/usr/bin/env python3
"""Why the server drops a granted effect the client can play.

For every monster variety, list the granted effects that the client's own action registry
(the string-keyed registrar at 0x141947300) can play but that BossKits.IsUsable /
MonsterKits.IsExcludedOrdinaryEffect refuse, together with the reason.

Usage (from the server repo root):
    set Game_CLIENT_DB=F:/local exile/data/client.db
    python -I Agents/docs/re/boss-wave-2026-12-03/phase1-skills/check_kit_divergence.py --why
"""
import json
import os
import re
import sqlite3
import sys
from collections import Counter, defaultdict

REPO = r"F:/LocalExile-RE-Database"
HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(REPO, "scripts", "re"))
sys.path.insert(0, os.path.join(REPO, "scripts", "dev"))

import monster_skill_coverage as cov  # noqa: E402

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

USABLE_TOKENS = cov.USABLE_TOKENS_ALWAYS
EXCLUDED_ORDINARY = cov.EXCLUDED_ORDINARY


def as_int(v):
    try:
        return int(str(v))
    except (TypeError, ValueError):
        return None


def active_row(e):
    a = as_int(d.ge[e].get("ActiveSkill"))
    return a if a is not None and 0 <= a < len(d.active) else None


def action_type(e):
    a = active_row(e)
    if a is None:
        return None
    at = as_int(d.active[a].get("ActionType"))
    return d.action_types[at] if at is not None and 0 <= at < len(d.action_types) else None


def types(e):
    a = active_row(e)
    return d.types(e) if a is not None else set()


def client_has_action(e):
    n = action_type(e)
    return n is not None and n in REG


def why_boss_dropped(e):
    """BossKits.IsUsable, step by step, with the reason it fails."""
    if e < 0 or e >= len(d.ge):
        return "row out of range"
    if cov.castable_before(d, e):
        return "cast_on_death_% / attack_on_death_%"
    if d.stat(e, "cast_on_damage_taken_%") > 0:
        return "cast_on_damage_taken_% (a trigger on damage taken)"
    i = d.eid(e)
    t = types(e)
    if "Movement" in t:
        return "ActiveSkillTypes has Movement"
    if "Aura" in t:
        return "ActiveSkillTypes has Aura"
    if i == "EASMercenaryPortalOut":
        return "id is EASMercenaryPortalOut"
    for tok in USABLE_TOKENS:
        if tok in i:
            return "id contains %r" % tok
    if "Daemon" in i:
        return "id contains 'Daemon'"
    if i.startswith("SpiderGodActivateLaser"):
        return "id starts with SpiderGodActivateLaser"
    if i.startswith("GA") and "Leap" in i and i.endswith("Damage") and d.action_type(e) == "GeometryAttack":
        return "GA*Leap*Damage payload (GeometryAttack)"
    if not ({"Attack", "Spell", "Projectile"} & t):
        return "ActiveSkillTypes has none of Attack/Spell/Projectile (types: %s)" % ("/".join(sorted(t)) or "-")
    if d.ge[e].get("ActiveSkill") not in d.corpse_active:
        return None
    return "ActiveSkills target type 6 (a corpse)"


varieties = d.varieties
per_effect = defaultdict(list)
reason_of = {}
for v in varieties:
    vid = v.get("Id") or ""
    if not vid:
        continue
    effects = []
    for e in (v.get("GrantedEffectsKeys") or []):
        e = as_int(e)
        if e is not None and 0 <= e < len(d.ge):
            effects.append(e)
    for e in dict.fromkeys(effects):
        if not client_has_action(e):
            continue
        if cov.is_usable(d, e):
            continue
        r = why_boss_dropped(e)
        reason_of.setdefault((d.eid(e), action_type(e)), r)
        per_effect[(d.eid(e), action_type(e))].append((vid, bool(v.get("BossHealthBar"))))

print("== dropped-but-client-can-play effects, by the reason the server drops them ==")
by_reason = defaultdict(list)
for key, r in reason_of.items():
    by_reason[r].append(key)
for r in sorted(by_reason, key=lambda x: -len(by_reason[x])):
    tot = sum(len(per_effect[k]) for k in by_reason[r])
    print("\n-- %s   (%d distinct effects, %d (variety,effect) pairs)" % (r, len(by_reason[r]), tot))
    for k in sorted(by_reason[r])[:14]:
        print("     %-44s ActionType=%-28s x%d" % (str(k[0])[:44], str(k[1]), len(per_effect[k])))

# Which of them are on a boss variety?
print("\n== boss varieties (BossHealthBar) losing a client-playable effect ==")
boss_pairs = [(k, p) for k, ps in per_effect.items() for p in ps if p[1]]
seen = defaultdict(list)
for k, p in boss_pairs:
    seen[k].append(p[0])
for k in sorted(seen, key=lambda x: -len(seen[x]))[:30]:
    print("   %-44s ActionType=%-26s %d boss varieties" % (str(k[0])[:44], str(k[1]), len(seen[k])))

with open(os.path.join(HERE, "kit-divergence-reasons.json"), "w", encoding="utf-8") as f:
    json.dump({"%s|%s" % k: {"reason": reason_of[k], "varieties": per_effect[k]} for k in per_effect},
              f, indent=1, ensure_ascii=False)
print("\nwritten:", os.path.join(HERE, "kit-divergence-reasons.json"))
