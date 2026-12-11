#!/usr/bin/env python
# Phase 2 (boss life bar) - the general rule from the client's own metadata.
#
# The MonsterVarieties row's Id is the variety's path; the .ot file the client builds the monster from
# is the row's BaseMonsterTypeIndex (plus its AddonMonsterTypeIndex list). This script reads every .ot
# the client ships (extracted from the GGPK into F:\LocalExile-RE-Database\Tools\re\out\otall by ggdump)
# and answers:
#   1. which object types reach Metadata/Monsters/BossLifeBar / Metadata/Monsters/BossBase
#      through their extends chain;
#   2. which MonsterVarieties rows get there, and how the BossHealthBar column lines up;
#   3. which .ot files declare the boss_life_bar / disable_life_bar / global_first_aggro states
#      and the on_state_* handlers that drive the bar.
#
# The GGPK index stores every path in lower case; the tables keep the game's own case,
# so the lookup is case-insensitive.
#
# Run from the RE project root:
#   python -I "F:/local exile/Agents/docs/re/boss-wave-2026-12-03/phase2-life-bar/ot_lifebar_rule.py"
import os, re, sqlite3, json

OT_ALL = r"F:\LocalExile-RE-Database\Tools\re\out\otall"
CLIENT_DB = r"F:\local exile\data\client.db"
OUT = os.path.dirname(os.path.abspath(__file__))

TARGETS = ["Metadata/Monsters/BossLifeBar", "Metadata/Monsters/BossBase"]
EXT = re.compile(r'^\s*extends\s+(.+)$', re.M)


def read_text(path):
    with open(path, "rb") as fh:
        b = fh.read()
    if b[:2] in (b"\xff\xfe", b"\xfe\xff"):
        return b.decode("utf-16")
    if len(b) > 3 and b[1] == 0 and b[3] == 0:
        return b.decode("utf-16-le")
    return b.decode("utf-8", "replace")


def load_types():
    """-> {lower-cased object type path: {"extends": [..], "text": str, "path": original path}}"""
    types = {}
    for dirpath, _dirs, files in os.walk(OT_ALL):
        for fn in files:
            if not fn.endswith(".ot"):
                continue
            rel = os.path.relpath(os.path.join(dirpath, fn), OT_ALL).replace("\\", "/")
            text = read_text(os.path.join(dirpath, fn))
            parents, seen = [], set()
            for m in EXT.finditer(text):
                for n in re.findall(r'"([^"]+)"', m.group(1)):
                    if n != "nothing" and n not in seen:
                        seen.add(n)
                        parents.append(n)
            types[rel[:-3].lower()] = {"extends": parents, "text": text, "path": rel[:-3]}
    return types


def chain(path, types):
    """Every ancestor of a type, breadth first.

    A type may extend more than one parent ("extends Monster" + "extends BossLifeBar"), so the chain is a
    graph walk over all parents, not a single parent pointer."""
    out, seen, frontier = [], set(), [path.lower()]
    while frontier:
        cur = frontier.pop(0)
        if not cur or cur == "nothing" or cur in seen or cur not in types:
            continue
        seen.add(cur)
        out.append(cur)
        frontier.extend(p.lower() for p in types[cur]["extends"])
    return out


def main():
    types = load_types()
    print(f"{len(types)} .ot files extracted from the GGPK")

    db = sqlite3.connect(CLIENT_DB)
    cur = db.cursor()
    cur.execute("select _row, Id, BossHealthBar, BaseMonsterTypeIndex, AddonMonsterTypeIndex from MonsterVarieties")
    rows = cur.fetchall()

    def addon_list(v):
        if not v:
            return []
        try:
            return [x for x in json.loads(v) if isinstance(x, str)]
        except ValueError:
            return []

    # the .ot chain of a variety: its base type's chain, plus each addon type's chain
    def variety_chain(base, addons):
        ch = list(chain(base, types))
        for a in addons:
            for x in chain(a, types):
                if x not in ch:
                    ch.append(x)
        return ch

    chains = {}
    for row, id_, flag, base, addons in rows:
        chains[id_] = variety_chain(base or "", addon_list(addons))

    missing_base = [r[1] for r in rows if (r[3] or "").lower() not in types]
    print(f"\nMonsterVarieties rows                     : {len(rows)}")
    print(f"  BossHealthBar = 1                       : {sum(1 for r in rows if r[2])}")
    print(f"  rows whose BaseMonsterTypeIndex .ot is in the GGPK: {len(rows) - len(missing_base)}")
    if missing_base:
        print(f"  (missing .ot: {len(missing_base)}, e.g. {missing_base[:5]})")

    result = {}
    for target in TARGETS:
        tl = target.lower()
        hit = {r[1]: (r[0], r[2], chains[r[1]]) for r in rows if tl in chains[r[1]]}
        with_bar = {k: v for k, v in hit.items() if v[1]}
        without_bar = {k: v for k, v in hit.items() if not v[1]}
        bar_not = {r[1] for r in rows if r[2] and tl not in chains[r[1]]}
        print(f"\n=== {target}")
        print(f"  varieties whose .ot chain reaches it   : {len(hit)}")
        print(f"    BossHealthBar = 1                    : {len(with_bar)}")
        print(f"    BossHealthBar = 0                    : {len(without_bar)}")
        print(f"  BossHealthBar=1 rows NOT reaching it   : {len(bar_not)}")
        result[target] = {"hit": {k: {"row": v[0], "flag": v[1], "chain": v[2]} for k, v in hit.items()},
                          "bar_without": sorted(bar_not)}
        if hit:
            print("  -- the rows that reach it --")
            for k in sorted(hit, key=lambda x: hit[x][0]):
                row, flag, ch = hit[k]
                print(f"     row {row:>6} bar={flag}  {k}\n              {' > '.join(ch[:6])}")

    # ---- who declares / handles the life bar states
    print("\n=== .ot files that mention the life bar vocabulary ===")
    for key in ("boss_life_bar", "disable_life_bar", "global_first_aggro", "first_aggro",
                "dont_hide_lifebar_on_unaggro", "show_life_bar_when_in_range", "SetStaticLifeBarVisibilty",
                "hide_mini_life_bar"):
        hits = sorted(types[p]["path"] for p in types if key in types[p]["text"])
        print(f"  {key}: {len(hits)}")
        for h in hits[:30]:
            print("      ", h)
        if len(hits) > 30:
            print(f"       ... and {len(hits) - 30} more")

    print("\n=== on_state_* handlers ===")
    for pat in ("on_state_boss_life_bar_1", "on_state_disable_life_bar_0", "on_state_disable_life_bar_1",
                "on_state_global_first_aggro", "on_state_first_aggro"):
        hits = sorted(types[p]["path"] for p in types if pat in types[p]["text"])
        print(f"  {pat}: {len(hits)}")
        for h in hits[:20]:
            print("      ", h)
        if len(hits) > 20:
            print(f"       ... and {len(hits) - 20} more")

    json.dump(result, open(os.path.join(OUT, "lifebar-variety-chains.json"), "w", encoding="utf-8"), indent=1)
    print(f"\nwrote {os.path.join(OUT, 'lifebar-variety-chains.json')}")


if __name__ == "__main__":
    main()
