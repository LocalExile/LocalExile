# usage: python -I scripts/re/anim_contacts.py [--json data/animation-contacts.json] [--cached-only]
#
# The "contact" keyframe of every character class's animations: for each Characters.dat AOFile, follows the .ao's
# "extends" chain to its AnimationController metadata (.amd, e.g. Art/Models/CHARACTERS/Witch/rig.amd) and reads, per
# animation, its length and the time of its "contact" event, both in ms, plus the event's position in the model's
# space ("positions": [x, y, z] world units; -y is forward, -z is up: the Ranger's attack1_bow releases 59.8 units in
# front and 127.5 up). That keyframe is when an attack lands and when a spell or arrow is released (Witch
# spell_projectile_wand: 1066 ms long, contact at 599). The Gateway reads the output to release projectiles at the right
# moment of the cast and from the right point (Agents/docs/protocol/11-skills.md §9, §10). Events an .ao of the chain
# adds (or substitutes with exclude_metadata_events) are merged as the client merges them (ot_components.rig_clips).
# Also reads each Characters.dat ACTFile's default-attack pools ("defaultAttack", per stance): the stance's Melee
# animations in ACT order for the native sequence-seeded variant selector, each resolved to a rig clip or to a view of
# one (the .ao chain's view_of/view_name/view_begin/view_end: attack_sword_01a is doublestrike_sword's first 365 ms),
# with its contact and slow span relative to the view and the ACT's attack_time budget (seconds). The client plays a
# budgeted view over the budget and stretches it to a longer attack time, so the contact is not a fraction of the attack
# (11-skills.md §4). Only plain names with attack_time and the with_main_hand / item_animation flags are accepted;
# anything else fails extraction instead of inventing a native choice.
# The "contacts" key lists every contact event of a clip in time order, not only the earliest: skills that strike more
# than once land on each of them (Double Strike's doublestrike_sword: 300 and 666 of 1000 ms), and the moment differs
# per class rig, so the Gateway reads the frame it needs instead of a constant. "animations" keeps its [length, earliest
# contact] pairs, which projectiles and default attacks rely on. "clips" retains every clip's natural length, including
# clips without a contact, and all named events as ordered millisecond lists; no skill-specific event names are selected.
# For timing any action as the client plays it (11-skills.md §4): "views" lists every view the .ao chain defines (name ->
# source clip, begin and end ms; the client plays many of them: the mace's Glacial Hammer combo starts with
# attack_maul_01a, doublestrike_maul_01's first 566 ms), "melee" the Melee block's damage windows of each rig clip in ms
# (ot_components.ao_melee_windows: an attack is not cancelled inside one), and "actStances" / "actActions" the ACT's own
# entries per stance (stance -> parent, and each action's clips in `then` order, an @alias or a delete), which the
# Gateway resolves through the stance's parents as the client does.
# --cached-only never fetches missing assets from the client.
#
# .amd text (UTF-16 without a BOM): a version line, a count line, then per animation:
#   "<name>" / once|loop / <length ms> / <event count> / per event: "<event>" / <time ms> / <x y z>, then two lines.
# The reader is ot_components.amd_animations (shared with monster_takehit.py).
# Files come from the GGPK through scripts/re/ggdump (see ot_components.py) and are cached in Tools/re/out/ot.
import json, os, re, sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from ot_components import (REPO, all_contacts, amd_of, ao_melee_windows, extends_of, fetch, first_contact,  # noqa: E402
                           read_text, rig_clips)
import clientdb  # noqa: E402  (on the path through ot_components)


def contacts(animations):
    """{animation: [length ms, contact ms]} for the rig's animations that have a contact event (the earliest one)."""
    out = {}
    for a in animations:
        if (contact := first_contact(a["events"])) is not None:
            out[a["name"]] = [a["length"], contact[0]]
    return out


def every_contact(animations):
    """{animation: [[ms, position or None], ...]}: all of a clip's contact events, not only the earliest, for skills
    that strike more than once (Double Strike's doublestrike_sword: 300 and 666 of 1000 ms)."""
    out = {}
    for a in animations:
        if hits := all_contacts(a["events"]):
            out[a["name"]] = [[ms, pos] for ms, pos in hits]
    return out


def named_clips(animations):
    """Every clip's natural length and all named events as ordered ms lists, including clips with no contact."""
    out = {}
    for a in animations:
        events = {}
        for name, ms, _ in sorted(a["events"], key=lambda e: e[1]):
            events.setdefault(name, []).append(ms)
        out[a["name"]] = {"length": a["length"], "events": events}
    return out


def positions(animations):
    """{animation: [x, y, z]} for the animations whose earliest contact event carries a position (model units: +x
    the model's left, -y forward, -z up)."""
    out = {}
    for a in animations:
        contact = first_contact(a["events"])
        if contact is not None and contact[1] is not None:
            out[a["name"]] = contact[1]
    return out


VIEW = re.compile(r'view_of\s*=\s*"([^"]+)"\s*\n\s*view_name\s*=\s*"([^"]+)"((?:\s*\n\s*view_(?:begin|end)\s*=\s*\d+)*)')


def ao_views(ao, fetch_missing=True):
    """{view name: (source animation, begin ms, end ms or None)}: the views the .ao chain defines on its rig's clips
    (DexNoWind.ao: attack_sword_01a = doublestrike_sword up to 365 ms, attack_sword_01b from 365 ms). The first
    definition along the chain wins."""
    out, seen, todo = {}, set(), [ao]
    while todo:
        path = todo.pop(0)
        if not path or path in seen:
            continue
        seen.add(path)
        if fetch_missing:
            fetch([path])
        text = read_text(path)
        if text is None:
            continue
        for view in VIEW.finditer(text.replace("\r", "")):
            source, name, bounds = view.groups()
            begin = re.search(r"view_begin\s*=\s*(\d+)", bounds)
            end = re.search(r"view_end\s*=\s*(\d+)", bounds)
            out.setdefault(name, (source, int(begin.group(1)) if begin else 0, int(end.group(1)) if end else None))
        todo.extend(p if p.endswith(".ao") else p + ".ao" for p in extends_of(text))
    return out


# Quoted strings remain whole, so comments, braces and semicolons inside them cannot alter ACT nesting.
TOKENS = re.compile(r'//[^\n]*|/\*.*?\*/|"(?:\\.|[^"\\])*"|[A-Za-z_][A-Za-z_0-9]*|[^\s]', re.S)


def act_tokens(text):
    return [m.group(0) for m in TOKENS.finditer(text)
            if not m.group(0).startswith(("//", "/*"))]


def closing_brace(tokens, start):
    depth = 1
    for i in range(start + 1, len(tokens)):
        depth += (tokens[i] == "{") - (tokens[i] == "}")
        if depth == 0:
            return i
    raise ValueError("Unclosed ACT block")


MELEE_FLAGS = {"with_main_hand", "item_animation", "OffHand"}


def direct_melee(tokens):
    """The body's own Melee expression as (names, flags), or None: a quoted list, then flags, then ";". A child's
    override must never overwrite its parent's, so nested blocks are skipped."""
    i = 0
    while i < len(tokens):
        if tokens[i] == "{":
            i = closing_brace(tokens, i) + 1
        elif tokens[i] == "Melee" and tokens[i + 1:i + 2] == ["="]:
            end = i + 2
            while end < len(tokens) and tokens[end] != ";":
                end += 1
            expression = tokens[i + 2:end]
            if end == len(tokens) or not expression or not expression[0].startswith('"') \
                    or any(t not in MELEE_FLAGS for t in expression[1:]):
                raise ValueError(f"Unsupported default attack ACT expression: {' '.join(tokens[i:end])}")
            return expression[0][1:-1], set(expression[1:])
        else:
            i += 1
    return None


def stances(tokens, inherited, out, resolve=lambda body, parent: direct_melee(body) or parent):
    """Visit nested stances with the resolved value inherited from their parent."""
    i = 0
    while i < len(tokens):
        if tokens[i:i + 1] == ["stance"] and tokens[i + 2:i + 3] == ["{"]:
            name, end = tokens[i + 1], closing_brace(tokens, i + 2)
            body = tokens[i + 3:end]
            current = resolve(body, inherited)
            out.setdefault(name, current)
            stances(body, current, out, resolve)
            i = end + 1
        elif tokens[i] == "{":
            i = closing_brace(tokens, i) + 1
        else:
            i += 1
    return out


def default_attack_pools(text, animations, views):
    """{stance: [entries]}: each stance's Melee animations in ACT order, resolved to a rig clip or a view of one, with
    the contact and slow span (ms from the entry's start), the ACT attack_time budget (seconds) and whether the clip is
    the item's (item_animation: the weapon's own rig plays it). A name ending in _01a brings its _01b view along as a
    pair: the client plays the two in an order not predicted (live 2026-11-03: 51 sword swings, no seed found)."""
    tokens = act_tokens(text)
    root_start = tokens.index("{")
    root = tokens[root_start + 1:closing_brace(tokens, root_start)]
    root_melee = direct_melee(root)
    if root_melee is None:
        raise ValueError("Character ACT has no default Melee animation")
    pools = stances(root, root_melee, {"Unarmed": root_melee})
    clips = {a["name"]: (i, a) for i, a in enumerate(animations)}

    def entry(name, budget, item, pair):
        if name in views:
            source, begin, end = views[name]
        elif name in clips:
            source, begin, end = name, 0, None
        else:
            raise ValueError(f"Default attack animation without a rig clip or view: {name}")
        if source not in clips:
            raise ValueError(f"View of an unknown rig clip: {name} of {source}")
        index, clip = clips[source]
        end = clip["length"] if end is None else end
        if not 0 <= begin < end <= clip["length"]:
            raise ValueError(f"Invalid view bounds: {name} [{begin}, {end}] of {clip['length']}")
        events = [(e, t, p) for e, t, p in clip["events"] if begin <= t < end]
        hits = [(t, p) for e, t, p in events if e == "contact"]
        if not hits:
            raise ValueError(f"Default attack animation without a contact: {name}")
        contact, position = min(hits, key=lambda h: h[0])
        slow_begin = next((t for e, t, _ in events if e == "slow_begin"), None)
        slow_end = next((t for e, t, _ in events if e == "slow_end"), None)
        # lock_cancelling: from here the client runs a Move it holds during the swing (attack1_bow: 600 of 1066 ms, after
        # the contact at 399); a clip without one lets the Move run at the contact (11-skills.md §4).
        cancel = next((t for e, t, _ in events if e == "lock_cancelling"), None)
        return {"animation": name, "source": source, "index": index, "begin": begin, "length": end - begin,
                "contact": contact - begin, "cancel": cancel - begin if cancel is not None else None,
                "slow": [slow_begin - begin, slow_end - begin] if slow_begin is not None and slow_end is not None else None,
                "budget": budget, "weight": 1, "item": item, "pair": pair, "position": position}

    result = {}
    for stance, (names, flags) in pools.items():
        if names in ("delete", "@Melee"):
            continue
        pool = []
        for part in names.split(","):
            name, *options = [p.strip() for p in part.strip().split(":")]
            budget = None
            for option in options:
                key, _, value = option.partition("=")
                if key != "attack_time":
                    raise ValueError(f"Unsupported default attack option {option!r} in {stance}")
                budget = float(value)
            if not re.fullmatch(r"[A-Za-z_][A-Za-z_0-9]*", name):
                raise ValueError(f"Unsupported default attack animation {name!r} in {stance}")
            partner = name[:-1] + "b" if name.endswith("_01a") and name[:-1] + "b" in views else None
            pool.append(entry(name, budget, "item_animation" in flags, partner is not None))
            if partner is not None:
                pool.append(entry(partner, budget, "item_animation" in flags, True))
        result[stance] = pool
    return result


def single_skill_clips(text, animations):
    """Unambiguous ACT clips with a relevant event, including the first slam of a dual-wield chain."""
    tracked = {"HeavyStrike": "contact", "ShieldBash": "wave", "SpellAreaOfEffect": "contact",
               "GroundSlam": "contact", "GroundSlamOffhand": "contact"}
    one_hand = ("Claw", "Dagger", "OneHandSword", "OneHandSwordThrusting")
    melee_stances = {"Unarmed", "Shield", "Staff", "TwoHandSword", "TwoHandMace"}
    melee_stances.update(main + off for main in one_hand for off in ("", "Shield", *one_hand))

    def resolve(body, inherited):
        current = dict(inherited)
        i = 0
        while i < len(body):
            if body[i] == "{":
                i = closing_brace(body, i) + 1
                continue
            if body[i] in tracked and body[i + 1:i + 2] == ["="]:
                end = body.index(";", i + 2)
                value = body[i + 2:end]
                skill = body[i]
                # RetaliationHandOfJustice consumes only the first contact of GroundSlam. The dual-wield
                # ACT chains its off-hand swing after that contact. Other tracked actions need a single clip.
                first_slam = skill == "GroundSlam" and value[1:] == ["with_main_hand"]
                single = len(value) == 1 and body[end + 1:end + 2] != ["then"]
                current[skill] = value[0][1:-1] if (single or first_slam) and value[0].startswith('"') else None
                i = end
            i += 1
        return current

    tokens = act_tokens(text)
    start = tokens.index("{")
    root = tokens[start + 1:closing_brace(tokens, start)]
    base = resolve(root, {})
    events = {clip["name"]: {name for name, _, _ in clip["events"]} for clip in animations}
    result = []
    for stance, actions in stances(root, base, {"Unarmed": base}, resolve).items():
        for skill, clip in actions.items():
            if skill in {"SpellAreaOfEffect", "GroundSlam", "GroundSlamOffhand"} and stance not in melee_stances:
                continue
            # The off-hand action normally aliases GroundSlam in the same stance. Store only distinct clips.
            if skill == "GroundSlamOffhand" and (clip == "@GroundSlam" or clip == actions.get("GroundSlam")):
                continue
            if tracked[skill] in events.get(clip, ()):
                result.append({"stance": stance, "skill": skill, "animation": clip})
    return result


def act_actions(text):
    """(stances, actions): every ACT stance with its parent stance (the root block is "Unarmed", parent None), and each
    stance's own action entries: {"stance", "action", "ord", "animation"} per clip of the action's `then` sequence (a
    combo: Glacial Hammer with a mace plays attack_maul_01a, attack_maul_01b and bash1_mace in turn), or one entry with
    "alias" (the value "@Melee": the stance's own resolution of that action) or with neither (the value "delete"). A
    value's first comma-separated name is the clip (the others are microtransaction alternatives); its attack_time
    option is kept as "budget" (seconds: the client plays the clip over it and stretches only the rest, as for the
    default attack). Entries a stance does not list come from its parent."""
    tokens = act_tokens(text)
    start = tokens.index("{")
    stance_parent, actions = {"Unarmed": None}, []

    def visit(body, name):
        i = 0
        while i < len(body):
            if body[i:i + 1] == ["stance"] and body[i + 2:i + 3] == ["{"]:
                child, end = body[i + 1], closing_brace(body, i + 2)
                stance_parent.setdefault(child, name)
                visit(body[i + 3:end], child)
                i = end + 1
            elif body[i] == "{":
                i = closing_brace(body, i) + 1
            elif re.fullmatch(r"[A-Za-z_][A-Za-z_0-9]*", body[i]) and body[i + 1:i + 2] == ["="] \
                    and body[i + 2:i + 3] and body[i + 2].startswith('"'):
                action, values, j = body[i], [body[i + 2][1:-1]], i + 2
                while True:
                    while j < len(body) and body[j] != ";":
                        j += 1
                    if body[j + 1:j + 2] == ["then"] and body[j + 2:j + 3] and body[j + 2].startswith('"'):
                        values.append(body[j + 2][1:-1])
                        j += 2
                        continue
                    break
                first = values[0].strip()
                if first == "delete":
                    actions.append({"stance": name, "action": action, "ord": 0, "animation": None, "alias": None,
                                    "budget": None})
                elif first.startswith("@"):
                    actions.append({"stance": name, "action": action, "ord": 0, "animation": None, "alias": first[1:],
                                    "budget": None})
                else:
                    for k, v in enumerate(values):
                        clip, *options = [o.strip() for o in v.split(",")[0].split(":")]
                        budget = next((float(o.partition("=")[2]) for o in options if o.startswith("attack_time=")), None)
                        actions.append({"stance": name, "action": action, "ord": k, "animation": clip, "alias": None,
                                        "budget": budget})
                i = j + 1
            else:
                i += 1

    visit(tokens[start + 1:closing_brace(tokens, start)], "Unarmed")
    return [{"stance": s, "parent": p} for s, p in stance_parent.items()], actions


def melee_windows(ao, animations, fetch_missing=True):
    """{clip: [[begin ms, end ms], ...]}: each rig clip's Melee damage windows (ot_components.ao_melee_windows)."""
    lengths = {a["name"]: a["length"] for a in animations}
    return {name: [[round(b * lengths[name], 3), round(e * lengths[name], 3)] for b, e in spans]
            for name, spans in ao_melee_windows(ao, fetch_missing=fetch_missing).items() if spans and name in lengths}


def main():
    dest = sys.argv[sys.argv.index("--json") + 1] if "--json" in sys.argv else os.path.join(REPO, "data", "animation-contacts.json")
    fetch_missing = "--cached-only" not in sys.argv
    chars = clientdb.table("Characters")
    result = {}
    for c in chars:
        ao = c.get("AOFile")
        if not ao or ao in result:
            continue
        amd = amd_of(ao, fetch_missing=fetch_missing)
        animations = (rig_clips(amd, ao, fetch_missing=fetch_missing) if amd else None) or []
        act = c.get("ACTFile")
        if not act or not animations:
            raise ValueError(f"Missing character ACT/rig for {c['Name']}")
        if fetch_missing:
            fetch([act])
        text = read_text(act)
        if text is None:
            raise ValueError(f"Missing character ACT asset: {act}")
        views = ao_views(ao, fetch_missing=fetch_missing)
        stance_rows, action_rows = act_actions(text)
        result[ao] = {"amd": amd, "act": act, "animations": contacts(animations), "positions": positions(animations),
                      "cancels": {a["name"]: next((t for e, t, _ in a["events"] if e == "lock_cancelling"), None)
                                  for a in animations if first_contact(a["events"]) is not None},
                      "contacts": every_contact(animations),
                      "indices": {a["name"]: i for i, a in enumerate(animations)},
                      "clips": named_clips(animations), "singleSkillClips": single_skill_clips(text, animations),
                      "defaultAttack": default_attack_pools(text, animations, views),
                      "views": {name: list(v) for name, v in views.items()},
                      "melee": melee_windows(ao, animations, fetch_missing=fetch_missing),
                      "actStances": stance_rows, "actActions": action_rows}
        print(f"{c['Name']}: {ao} -> {amd}, {len(result[ao]['animations'])} animations with a contact, "
              f"{len(result[ao]['defaultAttack'])} default attack stances", file=sys.stderr)
    with open(dest + ".tmp", "w", encoding="utf-8") as f:
        json.dump(result, f, indent=1)
    os.replace(dest + ".tmp", dest)   # never leave a truncated file for the Gateway
    print(f"wrote {dest}", file=sys.stderr)


if __name__ == "__main__":
    main()
