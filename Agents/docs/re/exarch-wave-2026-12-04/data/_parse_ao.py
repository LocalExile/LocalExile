import re, json, sys, os

sys.stdout.reconfigure(encoding="utf-8", errors="replace")


def load_text(path):
    raw = open(path, "rb").read()
    if raw[:2] == b"\xff\xfe":
        t = raw.decode("utf-16-le")
    elif raw[:2] == b"\xfe\xff":
        t = raw.decode("utf-16-be")
    else:
        try:
            t = raw.decode("utf-16-le")
            if t.count("\x00") > len(t) // 20:
                raise ValueError
        except Exception:
            t = raw.decode("utf-8", errors="replace")
    return t.replace("\r", "").lstrip("\ufeff")


def blocks(t):
    """Yield (section_name, parsed_json_or_error, raw_blob) for every `animations = '[ ... ]'`."""
    lines = t.split("\n")
    out = []
    sec = None
    i = 0
    while i < len(lines):
        L = lines[i]
        m = re.match(r"^\s*([A-Za-z_][A-Za-z0-9_]*)\s*$", L)
        if m:
            sec = m.group(1)
        if "animations" in L and "'" in L:
            buf = []
            j = i
            while j < len(lines):
                buf.append(lines[j])
                if re.match(r"^\s*\]'\s*$", lines[j]):
                    break
                j += 1
            blob = "\n".join(buf)
            s = blob.index("'") + 1
            e = blob.rindex("'")
            try:
                data = json.loads(blob[s:e])
            except Exception as ex:
                data = {"__error__": str(ex)}
            out.append((sec, data))
            i = j + 1
            continue
        i += 1
    return out


def short(v):
    if isinstance(v, str):
        return os.path.basename(v) if ("/" in v or "\\" in v) else v
    return v


if __name__ == "__main__":
    for path in sys.argv[1:]:
        t = load_text(path)
        head = [l for l in t.split("\n")[:8] if l.strip() and not l.startswith("version")]
        print("######### " + os.path.basename(path))
        print("  HDR: " + " | ".join(head))
        for sec, data in blocks(t):
            if isinstance(data, dict):
                print("  SECTION %s -> PARSE ERROR %s" % (sec, data))
                continue
            print("  SECTION %s  (%d animations)" % (sec, len(data)))
            for a in data:
                evs = a.get("events", []) or []
                by = {}
                for e in evs:
                    k = e.get("type", "?")
                    v = e.get("filename") or e.get("name") or ""
                    by.setdefault(k, []).append(v)
                tt = max([e.get("time", 0) for e in evs] or [0])
                parts = []
                for k, vs in by.items():
                    if k in ("StandardEventType", "StartFaceEventType", "EndFaceEventType"):
                        parts.append("%s[%s]" % (k.replace("EventType", ""), ",".join(str(x) for x in vs)))
                    elif k in ("TrailEffectEventType", "TrailsEffectEventType", "ParticleEffectEventType",
                               "SoundEventType", "LightEventType", "VolumetricEventType"):
                        parts.append("%s[%s]" % (k.replace("EventType", ""), ",".join(str(short(x)) for x in vs)))
                    else:
                        parts.append("%s[%s]" % (k.replace("EventType", ""), len(vs)))
                print("    %-26s t<=%5.3f  %s" % (a.get("name"), tt, " ".join(parts)))
