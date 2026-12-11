# Phase 4: builds the proposed-name ledger (names.jsonl) for this phase.
#
# The monster action vtables are the only handle on the monster action classes: the 16 boss action constructors are
# named in the address index, but none of the 20 monster action vtables is. Each entry's evidence is the chain that
# `scripts/re/action_animations.py` walks in the client: the action classes register by name at 0x141947300 (the name
# string in rcx, the factory in rdx), the factory allocates at 0x142c8cb50 and installs the vtable, so the vtable and the
# registered action name belong together. The anchor is the construction site that loads the vtable.
#
# The two dispute records are for addresses the index already names wrongly; the ingest tool rejects a second name for
# an address the index already carries, so they are marked as disputes for the Lead to apply by hand.
import hashlib
import json
import os
import struct
import subprocess
import sys

STATIC = r"F:\LocalExile-RE-Database\scripts\re\static"
EXE = r"F:\LocalExile-RE-Database\Client\Game.patched.exe"
OUT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "names.jsonl")

sys.path.insert(0, STATIC)
import pe as P  # noqa: E402

# action name (ActionTypes.Id) -> (vtable, what the class is)
ACTIONS = {
    "Melee": (0x1435219a8, "the native melee action; it asks the actor's .act for the Melee animation row"),
    "Frenzy": (0x14355a9d8, "the frenzy attack action; it asks for the Frenzy animation row"),
    "Puncture": (0x14353d088, "the puncture attack action; it asks for the Puncture animation row"),
    "MonsterMortarAttack": (0x143362fa0, "a monster's mortar shot at a target; the animation row comes from the skill"),
    "MonsterMortar": (0x1433512f8, "a monster's mortar shot; the animation row comes from the skill"),
    "MonsterMortarAroundCaster": (0x143351a88, "a monster's mortar shot around itself; it asks for the SpellProjectile row"),
    "MonsterProjectileSpell": (0x1434d5608, "a monster's spell projectile; the animation row comes from the skill"),
    "MonsterProjectileWeapon": (0x143526a90, "a thrown weapon; the SpectralThrow or Throw row, else the skill's"),
    "MonsterProjectileEquippedWeapon": (0x14336b388, "an equipped weapon throw; the Throw row, else the skill's"),
    "MonsterFadingProjectileSpell": (0x14334ce60, "a monster's fading spell projectile; it asks for the SpellProjectile row"),
    "MonsterSoulrend": (0x14334a808, "a monster's soulrend; it asks for the SpellProjectileChaos row"),
    "MonsterFrostFury": (0x14334e570, "a monster's frost fury; it asks for the SpellProjectileLightning row"),
    "MonsterStormBurst": (0x1433538f0, "a monster's storm burst; it asks for the SpellProjectileLightning row"),
    "MonsterAreaOfEffectSpell": (0x143546cf8, "a monster's area spell; it asks for the SpellAreaOfEffect row"),
    "MonsterTornado": (0x1433d2680, "a monster's tornado; it asks for the SpellAreaOfEffect row"),
    "MonsterDetonateDeadArea": (0x1432d4440, "a monster's dead-area detonation; it asks for the SpellAreaOfEffect row"),
    "MonsterSlam": (0x14332e590, "a monster's ground slam; it asks for the GroundSlam row"),
    "MonsterSelfSlam": (0x143331f80, "a monster's slam on itself; it asks for the GroundSlam row"),
    "MonsterSnipe": (0x143527a08, "a monster's aimed shot; it asks for the Snipe row, else the skill's"),
    "MonsterIceSpearAttack": (0x143525af0, "a monster's ice spear; it asks for the Melee row, else the skill's"),
}

def sites(vtable):
    out = subprocess.run([sys.executable, "-X", "utf8", os.path.join(STATIC, "xrefs.py"), "vtable", hex(vtable)],
                         cwd=STATIC, capture_output=True, text=True)
    found = []
    for line in out.stdout.splitlines():
        if line.startswith("0x"):
            found.append(int(line.split("<-")[1].strip(), 16))
    return found


def main():
    pe = P.load(EXE)
    names, disputes = [], []
    for action, (vtable, what) in ACTIONS.items():
        refs = sites(vtable)
        if not refs:
            print(f"no construction site for {action}", file=sys.stderr)
            continue
        anchor = refs[0]
        raw = pe.read(anchor, 16)
        names.append({
            "va": hex(vtable),
            "name": f"{action} action vtable ({what})",
            "role": "class",
            "state": "candidate",
            "evidence_class": "read-in-disassembler",
            "rationale": (
                "The action classes register by name at the client's action registrar; the registered name's factory "
                "allocates and installs this vtable, and the action's start at vtable +0xf8 asks the actor's .act for "
                "its animation row, whose clip's contact keyframe is when the attack lands or the shot leaves. The "
                "anchor is the construction site that loads the vtable."),
            "anchors": [{"va": hex(anchor), "bytes": raw.hex()}],
        })
    # Disputes: the index already names these two, and both names describe the wrong thing.
    disputes.append({
        "va": "0x141b0d420",
        "name": "Animation playback setup: sets the track rate from the actor's slow-animation flag and the clip's slow span",
        "role": "helper",
        "state": "candidate",
        "evidence_class": "read-in-disassembler",
        "rationale": (
            "DISPUTE: the address index names this 'Looks the component up by interned key', which is the job of its "
            "callee. The body reads the actor's slow_animations_go_to_idle byte, matches the clip's slow_begin/slow_end "
            "events through the slow-span matcher, caps the span at eight times its share and sets the track's rate "
            "(the rest of the clip at rate 1.0 when the actor's flag is set)."),
        "anchors": [{"va": "0x141b0d420", "bytes": "48895c2408574883ec600f29742450"}],
        "dispute": True,
        "replaces": "Looks the component up by interned key",
    })
    disputes.append({
        "va": "0x141b0d090",
        "name": "Animation metadata: matches the clip's slow_begin and slow_end events and returns the two event vectors",
        "role": "parser",
        "state": "candidate",
        "evidence_class": "read-in-disassembler",
        "rationale": (
            "DISPUTE: the address index names this after its error string only. The body matches the clip's "
            "slow_begin/slow_end events (it reports a mismatch and a second slow_end) and returns the two event "
            "vectors that bracket the span, which the playback setup then uses."),
        "anchors": [{"va": "0x141b0d090", "bytes": "48895c241848894c24085556574154"}],
        "dispute": True,
        "replaces": "'Multiple slow_end events detected. Animation was: {}' reports through the event bus",
    })
    here = os.path.dirname(os.path.abspath(__file__))
    for filename, records in (("names.jsonl", names), ("disputes.jsonl", disputes)):
        with open(os.path.join(here, filename), "w", encoding="utf-8", newline="\n") as f:
            for line in records:
                f.write(json.dumps(line, ensure_ascii=False) + "\n")
        print(f"wrote {len(records)} records to {filename}")
    # The binary's identity, as the ingest expects it: the release client's hash (the database's 3.29.3c build).
    release = os.path.join(os.path.dirname(EXE), "Game.exe")
    digest = hashlib.sha256(open(release, "rb").read()).hexdigest()
    with open(os.path.join(here, "run.json"), "w", encoding="utf-8", newline="\n") as f:
        json.dump({"binarySha256": digest, "build": "3.29.3c", "note":
                   "the addresses were read in Client/Game.patched.exe; the release Client/Game.exe carries "
                   "byte-identical code at every one of them"}, f, ensure_ascii=False, indent=2)
        f.write("\n")
    print(f"wrote run.json (binarySha256 {digest})")


if __name__ == "__main__":
    main()
