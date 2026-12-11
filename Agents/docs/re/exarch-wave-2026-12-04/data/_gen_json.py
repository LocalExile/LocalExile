import json, os, re, sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from _parse_ao import load_text, blocks

ROOT = r"F:/LocalExile-RE-Database/Tools/re/out/exarch_ggpk"
OUT = os.path.dirname(os.path.abspath(__file__))


def rel(p):
    return p.replace("\\", "/").replace(ROOT + "/", "")


def head_of(t):
    return [l for l in t.split("\n")[:10] if l.strip() and not l.startswith("version")]


def walk(ext):
    got = []
    for d, _, fs in os.walk(ROOT):
        for f in fs:
            if f.lower().endswith(ext):
                got.append(os.path.join(d, f))
    return sorted(got)


# ---------- .ao ----------
ao_files = walk(".ao")
ao_db = {}
for p in ao_files:
    t = load_text(p)
    rec = {"path": rel(p), "bytes": os.path.getsize(p), "header": head_of(t), "sections": {}}
    for sec, data in blocks(t):
        if isinstance(data, dict):
            rec["sections"].setdefault(sec or "?", {})["__parse_error__"] = data["__error__"]
            continue
        key = sec or "?"
        rec["sections"].setdefault(key, {})
        for a in data:
            anim = {"events": []}
            for e in a.get("events", []) or []:
                ev = {"type": e.get("type"), "time": e.get("time")}
                for k in ("name", "data", "position", "filename", "bone_group", "bone_name",
                          "fade_in", "fade_out", "attachment", "scale", "params", "attached", "start", "end"):
                    if k in e:
                        ev[k] = e[k]
                anim["events"].append(ev)
            if "melee_data" in a:
                anim["melee_data"] = a["melee_data"]
            rec["sections"][key][a.get("name")] = anim
    # sockets / bone groups / attached objects for convenience
    for name in ("ClientAnimationController", "SkinMesh", "BoneGroups", "AttachedAnimatedObject"):
        m = re.search(r"^[ \t]*" + name + r"\s*\n\s*\{", t, re.M)
        if m:
            i = t.index("{", m.start())
            depth = 0
            j = i
            while j < len(t):
                if t[j] == "{":
                    depth += 1
                elif t[j] == "}":
                    depth -= 1
                    if depth == 0:
                        break
                j += 1
            rec.setdefault("blocks", {})[name] = [l.strip() for l in t[i:j].split("\n")[1:] if l.strip()]
    ao_db[rel(p)] = rec

json.dump(ao_db, open(os.path.join(OUT, "exarch-ao.json"), "w", encoding="utf-8"),
          indent=1, ensure_ascii=False)
print("wrote exarch-ao.json  (%d .ao files, %d KB)" % (
    len(ao_db), os.path.getsize(os.path.join(OUT, "exarch-ao.json")) // 1024))

# ---------- .act ----------
act_files = walk(".act")
act_db = {}
for p in act_files:
    t = load_text(p)
    act_db[rel(p)] = {"path": rel(p), "bytes": os.path.getsize(p), "text": t}
json.dump(act_db, open(os.path.join(OUT, "exarch-act.json"), "w", encoding="utf-8"),
          indent=1, ensure_ascii=False)
print("wrote exarch-act.json  (%d .act files)" % len(act_db))

# ---------- .ot ----------
ot_files = walk(".ot")
ot_db = {}
for p in ot_files:
    t = load_text(p)
    ot_db[rel(p)] = {"path": rel(p), "bytes": os.path.getsize(p), "text": t}
json.dump(ot_db, open(os.path.join(OUT, "exarch-ot.json"), "w", encoding="utf-8"),
          indent=1, ensure_ascii=False)
print("wrote exarch-ot.json   (%d .ot files)" % len(ot_db))
