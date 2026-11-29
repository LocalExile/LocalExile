# usage: c2s_md.py [sendsites.json]   -- every client -> server message -> Agents/docs/protocol/c2s.md (+ c2s.json)
# Regenerate the input with (about 15 s):
#   bash scripts/re/ghidra/g.sh SendSites.java 'C:\...\Tools\re\out\sendsites.json'
# Also reads Tools/re/out/decomp-all (writer lengths), Tools/re/out/readschema.json (shared S->C classes) and
# Client/Game.exe (vtable slots). Exits 1 if an exact length disagrees with the Gateway's ClientPackets.
import argparse, collections, json, os, re, struct, sys

REPO = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
OUTDIR = os.path.join(REPO, "Tools", "re", "out")
DEFAULT_SENDSITES = os.path.join(OUTDIR, "sendsites.json")
OUT = os.path.join(REPO, "Agents", "docs", "protocol", "c2s.md")
SNAPSHOT = OUT[:-3] + ".json"
EXE = os.path.join(REPO, "Client", "Game.exe")
D = os.path.join(OUTDIR, "decomp-all")

# Senders that SendSites.java does not cover: no 0x1421752b0 call, or a site it cannot resolve. Each was read in the
# decompile. (protocol, id, class vtable or None for an inline write, sender function, note)
HAND = [
    ("instance", 0x85, None, "0x1403a92c0", "inline id only, from about 21 functions (htons(0x85) to instance+0xc288)"),
    ("instance", 0xcc, "0x1435cae70", "0x14216daa0", "calls the class writer directly"),
    ("instance", 0xcf, "0x1435cacd0", "0x14216e070", "calls the class writer directly"),
    ("instance", 0x26e, "0x1435ca830", "0x1421733d0", "calls the class writer directly"),
    ("instance", 0x20a, "0x14346cd80", "0x140a92ba0", "site 0x140a92c07: rdx merges 0 with a heap message"),
    ("instance", 0x20a, "0x14346cd80", "0x140d4aba0", "site 0x140d4ae4e, in a .pdata chunk outside any Ghidra function"),
    # Login: writes to login+0xdd0. Fields: ../re/009-login-messages.md.
    ("login", 0x1, None, "0x142144b60", "keepalive, id only, every 10 s (its this is the login object's +8 base, so the stream is +0xdc8)"),
    ("login", 0x2, "0x1435caa70", "0x142144f60", ""),
    ("login", 0x3, "0x1435e3658", "0x142145360", "also 0x140d060a0"),
    ("login", 0x5, "0x1435e3568", "0x1421456f0", ""),
    ("login", 0x6, "0x1435e3540", "0x1421454f0", ""),
    ("login", 0x7, "0x1435e3540", "0x1421458e0", ""),
    ("login", 0x8, None, "0x140d5db80", "u32, raw64; through *(global+0x350)+0xdd0, not the login object *(global+0x358)"),
    ("login", 0xa, "0x1435e3630", "0x140cf30c0", ""),
    ("login", 0xc, "0x1435ca710", "0x140cfaf60", ""),
    ("login", 0xe, "0x1435cb2d0", "0x142147040", ""),
    ("login", 0x12, "0x1435e35c0", "0x142146de0", ""),
    ("login", 0x18, None, "0x140d13090", ""),
    ("login", 0x19, None, "0x140d166d0", ""),
    ("login", 0x1c, None, "0x1421473d0", "u16, u16"),
    ("login", 0x21, None, "0x140d291c0", ""),
    ("login", 0x22, "0x1435e3520", "0x142147490", ""),
    ("login", 0x23, None, "0x140d27220", ""),
    ("login", 0x2a, None, "0x140d270f0", "wstr, u8"),
    ("login", 0x2b, None, "0x140d26fc0", "wstr, u8"),
    ("login", 0x2c, "0x1435e3610", "0x140d01b40", ""),
    ("login", 0x39, None, "0x140d26e20", ""),
    ("login", 0x3a, None, "0x140d08cb0", "u8; also 0x140d08e10"),
    ("login", 0x3d, "0x1435e35a0", "0x1421471e0", ""),
    ("login", 0x3f, None, "0x1421476c0", "wstr"),
    ("login", 0x40, None, "0x1421477b0", "wstr"),
    ("login", 0x42, None, "0x142147160", "u8"),
    ("login", 0x45, None, "0x1400f5380", "blob16 string; the same function sends instance 0x2fc when in an instance"),
    ("login", 0x46, None, "0x140d146c0", "u32 (0)"),
    # Patch: u8 id at +8, stream at patch+0x60. Every flush in the three patch senders is one of these.
    ("patch", 0x1, "0x143649780", "0x1428f2390", "u8 id, u8 (7)"),
    ("patch", 0x3, "0x1436495e0", "0x1428f2e20", "u8 id, wstr; also 0x1428f3230 (ctor 0x1428f0770). The class is S→C 0x6's"),
    ("patch", 0x5, "0x143649630", "0x1428f3230", "u8 id only, sent from two places"),
    ("patch", 0x8, "0x1436496f8", "0x1428f3230", "u8 id, u16 length, bytes. The class is S→C 0xa's"),
]

def src(a):
    p = os.path.join(D, a[2:5], "FUN_%s.c" % a)
    return open(p, encoding="utf-8", errors="replace").read() if os.path.exists(p) else None

def writer(fa):
    """Bytes a writer writes: the sum of its fixed-size stream writes; exact when it has no variable write, no call
    that takes the stream and no branch or loop."""
    t = src("%09x" % fa)
    # Comments and quoted text are not executable decompiler C; spaces keep adjacent tokens separate.
    t = re.sub(r"""\/\*.*?\*/|//[^\r\n]*|"(?:\\.|[^"\\])*"|'(?:\\.|[^'\\])*'""",
               " ", t or "", flags=re.S)
    if not t or "{" not in t: return None
    body = t.split("{", 1)[1]
    writes = re.findall(r"\bFUN_140dfa000\s*\(([^,;]+,[^,;]+),\s*(0x[0-9a-f]+|\d+)\s*\)", body)
    # A comma inside a nested argument can make its literal look like the outer call's size.
    sizes = [int(n, 0) for prefix, n in writes if prefix.count("(") == prefix.count(")")]
    fixed = sum(sizes)
    all_fixed = len(sizes) == len(re.findall(r"\bFUN_140dfa000\s*\(", body))
    calls = set(re.findall(r"(FUN_1[0-9a-f]{8})\([^;]*param_2", body)) - {"FUN_140dfa000"}
    branch = re.search(r"\b(if|for|while|do|switch)\b|\?", body)
    return fixed, all_fixed and not calls and not branch

def integer_fields(text):
    """Read simple integer constant fields used by the packet catalog."""
    if not re.search(r"const\s*(?:/|(?:ushort|int|byte)\b)", text):
        return
    # Braces and declarations inside comments or C# literals do not open or close a type.
    literals = r"""(?P<raw>"{3,}).*?(?P=raw)|@\$?"(?:""|[^"])*"|"(?:\\.|[^"\\])*"|'(?:\\.|[^'\\])*'"""
    text = re.sub(r"//[^\n]*|/\*.*?\*/|" + literals, " ", text, flags=re.S)
    if text.count("{") != text.count("}"):
        raise ValueError("unbalanced braces while reading C# constants")
    # Most protocol files put their fields above long reader and writer methods.
    last_const = text.rfind("const")
    scopes = []
    tokens = (r"\b(?:record(?:\s+(?:class|struct))?|class|struct)\s+(\w+)[^;{}]*([;{])"
              r"|[{}]|\bconst\s+(?:ushort|int|byte)\s+([^;{}]+);")
    for token in re.finditer(tokens, text):
        if token.start() > last_const:
            break
        owner, terminator, fields = token.groups()
        if owner:
            if terminator == "{":
                scopes.append(owner)
        elif token[0] == "{":
            scopes.append(None)
        elif token[0] == "}":
            if not scopes:
                raise ValueError("unmatched closing brace while reading C# constants")
            scopes.pop()
        elif scopes and scopes[-1]:
            for field in fields.split(","):
                pair = re.fullmatch(r"\s*(\w+)\s*=\s*(\w+(?:\.\w+)?)\s*", field)
                if pair:
                    yield f"{scopes[-1]}.{pair[1]}", pair[2]


def gateway_framing():
    """Read the fixed table and the instance IDs with their own framing."""
    constants = {}
    for root, _, files in os.walk(os.path.join(REPO, "src")):
        for name in files:
            if not name.endswith(".cs"):
                continue
            with open(os.path.join(root, name), encoding="utf-8") as source:
                constants.update(integer_fields(source.read()))

    def resolve(token):
        owner, seen = "InstanceProtocol", set()
        while not re.fullmatch(r"0x[0-9a-fA-F]+|\d+", token):
            qualified = token if "." in token else f"{owner}.{token}"
            if qualified not in constants or qualified in seen:
                raise ValueError(f"cannot resolve Gateway constant {qualified}")
            seen.add(qualified)
            owner, token = qualified.split(".")[0], constants[qualified]
        return int(token, 0)

    catalog = os.path.join(REPO, "src", "GameServer.Core", "Protocol", "Instance", "ClientPackets.cs")
    with open(catalog, encoding="utf-8") as source:
        text = re.sub(r"//[^\n]*", "", source.read())
    _, found, rows = text.partition("static readonly ClientPacket[] Rows =")
    rows, closed, _ = rows.partition("];")
    if not (found and closed):
        raise ValueError("cannot locate the ClientPackets rows")
    # The catalog groups unnamed fixed packets of one length in a ushort array.
    def expand_group(match):
        ids, length = match.groups()
        return ",".join(f"P({packet_id.strip()}, {length})" for packet_id in ids.split(","))

    rows = re.sub(r"\.\.\s*new ushort\[\]\s*\{([^}]+)\}\.Select\(id => P\(id, (\d+), name: [^)]*\)\)",
                  expand_group, rows)
    if ".." in rows:
        raise ValueError("unsupported group in ClientPackets rows")
    fixed, excluded = {}, {resolve("TicketId"), resolve("HelloId")}
    for kind, args in re.findall(r"\b([PV])\(([^()]*)\)", rows):
        parts = [part.strip() for part in args.split(",")]
        packet_id = resolve(parts[0])
        if packet_id in fixed or packet_id in excluded:
            raise ValueError(f"duplicate ClientPackets row for {packet_id:#06x}")
        if kind == "V":
            excluded.add(packet_id)
        else:
            fixed[packet_id] = resolve(parts[1])
    return fixed, excluded


def compare_lengths(gateway, instance):
    agree, bad, missing, nolen = 0, [], [], []
    for packet_id, gateway_length in sorted(gateway.items()):
        if packet_id not in instance:
            missing.append(packet_id)
        elif instance[packet_id] is None:
            nolen.append(packet_id)
        elif instance[packet_id] == gateway_length:
            agree += 1
        else:
            bad.append((packet_id, gateway_length, instance[packet_id]))
    return agree, bad, missing, nolen


def snapshot_instance_lengths(rows):
    """Use only the instance namespace and require evidence for each exact length."""
    lengths = {}
    for row in rows:
        if row["protocol"] != "instance":
            continue
        packet_id = int(row["id"], 0)
        if not 0 <= packet_id <= 0xffff or packet_id in lengths:
            raise ValueError(f"invalid or duplicate instance ID {packet_id:#06x}")
        length = row["length"]
        if length is not None:
            writers = row["classes"]
            if row.get("inline"):
                exact = not writers and length == 2
            else:
                exact = writers and all(c.get("exact") is True and c.get("fixed") == length for c in writers)
            if type(length) is not int or length < 2 or not exact:
                raise ValueError(f"invalid exact length for instance ID {packet_id:#06x}")
        lengths[packet_id] = length
    return lengths


def emit_instance_candidates():
    with open(SNAPSHOT, encoding="utf-8") as source:
        instance = snapshot_instance_lengths(json.load(source))
    gateway, excluded = gateway_framing()
    agree, bad, missing, nolen = compare_lengths(gateway, instance)
    print(f"{len(gateway)} Gateway fixed lengths: {agree} agree, {len(bad)} disagree, "
          f"{len(missing)} missing, {len(nolen)} lack an exact snapshot length", file=sys.stderr)
    for packet_id, gateway_length, snapshot_length in bad:
        print(f"{packet_id:#06x}: Gateway {gateway_length}, snapshot {snapshot_length}", file=sys.stderr)
    for packet_id in missing:
        print(f"{packet_id:#06x}: absent from the instance snapshot", file=sys.stderr)
    if nolen:
        print("No exact snapshot length: " + ", ".join(f"{i:#06x}" for i in nolen), file=sys.stderr)
    if bad or missing:
        return 1

    candidates = {i: n for i, n in instance.items() if n is not None and i not in excluded}
    print(f"{len(candidates)} exact candidates, {len(candidates.keys() - gateway.keys())} outside the fixed table",
          file=sys.stderr)
    for packet_id, length in sorted(candidates.items()):
        print(f"{packet_id:#06x} => {length},")
    return 0


def generate(sendsites):
    import pefile

    pe = pefile.PE(EXE, fast_load=True)
    with open(EXE, "rb") as binary:
        data = binary.read()

    def slot(vt, i):
        rva = int(vt, 16) + 8 * i - pe.OPTIONAL_HEADER.ImageBase
        return struct.unpack_from("<Q", data, pe.get_offset_from_rva(rva))[0]

    with open(sendsites, encoding="utf-8") as source:
        sites = json.load(source)["sites"]
    s2c = collections.defaultdict(list)
    names = {"0x1421bc5b0": "instance", "0x1421ccac0": "world", "0x1421a2cc0": "login", "0x1428ff920": "patch"}
    for m in json.load(open(os.path.join(OUTDIR, "readschema.json"), encoding="utf-8"))["messages"]:
        if m["vtable"]: s2c[m["vtable"]].append(f"{names[m['factory']]} {m['id']}")

    msgs = collections.defaultdict(lambda: {"classes": set(), "senders": set(), "notes": []})
    unresolved = []
    for s in sites:
        good = [p for p in s["pairs"] if p["id"] and p["vtable"]]
        for p in good:
            e = msgs[("instance", int(p["id"], 16))]
            e["classes"].add(p["vtable"])
            e["senders"].add(s["func"] or s["site"])
        if s["notes"] or not good: unresolved.append(s)
    for p, i, vt, fn, note in HAND:
        e = msgs[(p, i)]
        if vt: e["classes"].add(vt)
        else: e["inline"] = True
        e["senders"].add(fn)
        if note: e["notes"].append(note)

    rows = []
    for (p, i), e in sorted(msgs.items()):
        r = {"protocol": p, "id": i, "classes": [], "senders": sorted(e["senders"]), "notes": e["notes"]}
        for vt in sorted(e["classes"]):
            w = slot(vt, 1)
            c = {"vtable": vt, "write": hex(w), "s2c": s2c.get(vt, [])}
            wl = writer(w)
            if wl: c["fixed"], c["exact"] = wl
            r["classes"].append(c)
        if e.get("inline"): r["inline"] = True
        lens = {(c.get("fixed"), c.get("exact")) for c in r["classes"]}
        if p == "instance" and r.get("inline") and not r["classes"]: lens = {(2, True)}  # 0x85: the id alone
        r["length"] = next(iter(lens))[0] if len(lens) == 1 and next(iter(lens))[1] else None
        rows.append(r)

    # Validation against the Gateway's hand table.
    gw, _ = gateway_framing()
    inst = {r["id"]: r["length"] for r in rows if r["protocol"] == "instance"}
    agree, bad, missing, nolen = compare_lengths(gw, inst)

    L = ["# Client → server messages (generated)", "",
         "Generated by `scripts/re/ghidra/SendSites.java` and `python -I scripts/re/c2s_md.py`. Do not edit by hand.",
         "The S→C side is in [schema.md](schema.md).", "",
         "## How the list is complete", "",
         "Every message the client sends goes through the stream flush `0x140dfa160` (Winsock `send`). Its callers are the",
         "senders: instance messages go through `0x1421752b0` (it calls the message's vtable slot 1, the writer, on",
         "`instance+0xc288`); a few senders write the id inline or call a writer directly. `SendSites.java` resolves every",
         "`0x1421752b0` call over the control-flow graph (Ghidra's resolved jump tables included): from the call it walks",
         "backwards path by path to the stores of the message's vtable (`[slot]`) and u16 id (`[slot+8]`), so ids set in",
         "different branches or switch cases before one shared send each keep their own path's vtable. Constructor-built",
         "messages are read from the constructor's stores. The remaining senders (no `0x1421752b0` call, or a site the",
         "script cannot resolve) were read by hand and are listed in `HAND` in `scripts/re/c2s_md.py`.", "",
         f"`0x1421752b0` call sites: {len(sites)}, resolved {len(sites) - len(unresolved)}. Unresolved, covered by `HAND` or noted:", ""]
    for s in unresolved:
        L.append(f"- `{s['site']}` in " + (f"`{s['func']}`" if s["func"] else "no Ghidra function") + ": "
                 + f"{'; '.join(s['notes']) or 'no pair'}"
                 + (f" (also resolved: {', '.join(p['id'] for p in s['pairs'] if p['id'] and p['vtable'])})" if any(p['id'] and p['vtable'] for p in s['pairs']) else ""))
    L += ["", "A class shared with an S→C message (same vtable) is named in the S→C column: the client also builds some",
          "S→C classes locally (S→C instance 0xc0 is fed to the client's own handler through `0x141d65c80`; that is not a",
          "send and is not listed here).", "",
          "**Length** is the whole message in bytes, id included, when the writer is exact (only fixed-size stream writes,",
          "no branch, no call that takes the stream). `unknown` means no exact length was established;",
          "the sum of fixed writes is not a lower bound when writes may be conditional.", "",
          "## Validation against the Gateway", "",
          f"`ClientPackets` has {len(gw)} fixed lengths: {agree} agree with an exact extracted length, "
          f"{len(bad)} disagree" + (": " + ", ".join(f"{i:#x} (Gateway {n}, extracted {x})" for i, n, x in bad) if bad else "")
          + (f"; {len(missing)} not found: " + ", ".join(f"{i:#x}" for i in missing) if missing else "")
          + (f"; {len(nolen)} have no exact extracted length (branching or variable writers): " + ", ".join(f"{i:#x}" for i in nolen) if nolen else "") + ".", ""]
    for p, title, idw in (("instance", "Instance connection (u16 id, `instance+0xc288`)", 4),
                          ("login", "Login connection (u16 id, `login+0xdd0`; fields in [../re/009-login-messages.md](../re/009-login-messages.md))", 2),
                          ("patch", "Patch connection (u8 id, `patch+0x60`)", 2)):
        rs = [r for r in rows if r["protocol"] == p]
        L += [f"## {title}", "", f"{len(rs)} ids.", "", "| Id | Class / writer | Length | S→C class | Senders | Notes |", "|---|---|---|---|---|---|"]
        for r in rs:
            cls = "<br>".join(f"`{c['vtable']}` / `{c['write']}`" for c in r["classes"]) or "inline"
            ln = str(r["length"]) if r["length"] is not None else "unknown"
            # a generic class (one u16, one u32, ...) is shared by many S→C ids: give the count only
            sc = "<br>".join(", ".join(c["s2c"]) if len(c["s2c"]) <= 3 else f"generic ({len(c['s2c'])} S→C ids)"
                             for c in r["classes"] if c["s2c"])
            snd = ", ".join(f"`{x}`" for x in r["senders"][:3]) + (f" +{len(r['senders']) - 3}" if len(r["senders"]) > 3 else "")
            L.append(f"| {r['id']:#0{idw + 2}x} | {cls} | {ln} | {sc} | {snd} | {'; '.join(r['notes'])} |")
        L.append("")
    open(OUT, "w", encoding="utf-8", newline="\n").write("\n".join(L))
    for r in rows: r["id"] = hex(r["id"])
    json.dump(rows, open(SNAPSHOT, "w", encoding="utf-8", newline="\n"), ensure_ascii=False, indent=0)
    cnt = collections.Counter(r["protocol"] for r in rows)
    print(f"{OUT}: {dict(cnt)}; Gateway lengths {agree} agree, {len(bad)} disagree, {len(missing)} missing")
    return 1 if bad or missing else 0


def main():
    parser = argparse.ArgumentParser(description="Generate the C-to-S inventory or list exact instance length candidates.")
    parser.add_argument("sendsites", nargs="?", help="Ghidra SendSites JSON input for regenerating the inventory")
    parser.add_argument("--instance-length-candidates", action="store_true",
                        help="audit the checked-in snapshot and emit C# switch arms without the client")
    args = parser.parse_args()
    if args.instance_length_candidates:
        if args.sendsites is not None:
            parser.error("sendsites is only used for regenerating the inventory")
        try:
            return emit_instance_candidates()
        except (OSError, ValueError, KeyError, TypeError) as error:
            print(f"c2s_md: {error}", file=sys.stderr)
            return 1
    return generate(args.sendsites or DEFAULT_SENDSITES)


if __name__ == "__main__":
    sys.exit(main())
