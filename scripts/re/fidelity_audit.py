#!/usr/bin/env python3
"""
Deterministic 3.29.3d Client-Contract Fidelity Oracle for LocalExile.

Audits all 18 league modules (Modules/Core/Content/*) and all campaign/endgame
progression surfaces (QuestObjects Acts 1-11 + Labyrinth/Izaro, Atlas, NPC,
Gateway/Quest, Game/World/Quest) against:
  - data/game-files.zip (.ot/.ao inheritance chains, client blocks, .it quest items)
  - data/client.db (object_types, object_type_shared_states, object_type_state_meta,
    Quest, QuestStates, QuestFlags, LeagueProgressQuestFlags, NPCTalk, NPCTextAudio,
    NPCConversations, NPCs, WorldAreas, MonsterVarieties, Chests, MiscObjects, etc.)

Stdlib only. Supports --ref <git-ref> and --calibrate <base-ref> to verify
detection against PR #1764's pre-merge base commit (f30a3b116).

Usage:
  python3 scripts/re/fidelity_audit.py
  python3 scripts/re/fidelity_audit.py --surface Deepwater --calibrate f30a3b116
  python3 scripts/re/fidelity_audit.py --json /tmp/fidelity_report.json
"""

import os
import sys
from pathlib import Path

# scripts/re/dis.py shadows stdlib `dis` (imported by inspect/dataclasses); remove script dir from sys.path first.
_SCRIPT_DIR = os.path.dirname(os.path.abspath(__file__))
sys.path = [p for p in sys.path if os.path.abspath(p or ".") != _SCRIPT_DIR]

import argparse
import collections
import dataclasses
import difflib
import json
import re
import sqlite3
import subprocess
import time
import zipfile
from typing import Any

sys.path.append(_SCRIPT_DIR)  # last, so the stdlib `dis` still wins
from ot_components import strip_comments  # noqa: E402

REPO = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
CLIENT_DB = os.path.join(REPO, "data", "client.db")
GAME_FILES_ZIP = os.path.join(REPO, "data", "game-files.zip")

# All 23 audit surfaces (100% of progression & league scope)
CONTENT_MODULES = [
    "Abyss", "Anarchy", "Bestiary", "Betrayal", "Blight", "Breach",
    "Deepwater", "Delirium", "Delve", "Expedition", "Harvest", "Heist",
    "HeistCache", "Incursion", "Legion", "Mercenary", "Ritual", "Settlers",
    "Ultimatum",
]

EXTRA_SURFACES = [
    ("QuestObjects", ["Modules/Core/World/QuestObjects"]),
    ("Atlas", ["Modules/Core/World/Atlas"]),
    ("NPC", ["Modules/Core/NPC", "src/GameServer.Gateway/NPC"]),
    ("GatewayQuest", ["src/GameServer.Gateway/Quest"]),
    ("GameQuestEngine", [
        "Modules/Core/Game/World/Quest",
        "Modules/Core/Game/World/Quests.cs",
    ]),
]

# Client-visible reactive GEAL commands inside client { ... } blocks
REACTIVE_GEAL_RE = re.compile(
    r"\b("
    r"PlayAnimation\w*|QueueAnimation|SetAnimation|GoToAnimationEnd|PlayDefaultAnimation|"
    r"PlayEffect\w*|StopEffect\w*|AddEffectPack|RemoveEffectPack|CreateEffect|RemoveEffect|"
    r"PlaySound\w*|Play2DSound|SendTextAudio|PlayTextAudio|PlayDialogue|"
    r"AttachEffect|DetachEffect|SetCamera\w*|Camera\w*|ShakeCamera|"
    r"SetMaterial\w*|ReplaceModel|SetModel|Show\w*|Hide\w*|Fade\w*|Beam\w*|SpawnClient\w*|"
    r"StartStateTimer|SetState|DirtyStateMachine|AddBuff|RemoveBuff|"
    r"Toggle\w*|Enable\w*|Disable\w*|SetLight\w*|SetScale|SetAlpha|"
    r"PlayMusic|SetMusic|SetEnvironment|PlayParticle\w*|StopParticle\w*|SetBone\w*|PlayVoice\w*|"
    r"SetMinimapIcon|HideMinimapIcon|ShowMinimapIcon|UpdateMinimapIcon"
    r")\s*\(",
    re.I,
)

# Directives handled generically by NpcCatalog.cs + NpcScripts.cs
HANDLED_NPCTALK_SCRIPT_FUNCS = {
    "SetQuestFlag", "ClearQuestFlag", "SetSessionQuestFlag",
    "FinishNPCChat", "DoNPCChat", "AreaTransitionTo", "SendOpenScreen",
    "DropQuestItem", "SetMavenRegionFlag", "SendMavenDialog",
    "SendTextAudio", "PlayAnimation", "DispatchRulesetEvent",
    "GoToKingsmarch", "UnlockHideout", "CreateHideout",
    "DirtyTransition", "Transition", "ForEachOfType", "ForEachInRange",
    "IfType", "IfVarietyContains", "FadeToBlack", "IdentifyItems",
    "IncrementCounter", "OpenMenageriePortal",
    # Common GEAL control flow / accessors / trigger helpers
    "If", "Else", "Random", "Self", "Triggerer", "triggerer",
    "HasQuestFlag", "HasLeagueQuestFlag", "HasItem", "GetCounter",
    "IsHardMode", "IsRuthless", "InArea", "CurrentArea",
}

# Client-facing / stateful NPCTalk script calls that produce observable behavior
MEANINGFUL_NPCTALK_FUNCS = re.compile(
    r"\b("
    r"DirtyStateMachine|CallOnClient|StartStateTimer|AddBuff|RemoveBuff|"
    r"SetLeagueQuestFlag|ClearLeagueQuestFlag|GiveQuestReward|GiveItem|"
    r"RemoveItem|RemoveQuestItem|SpawnMonster|SpawnObject|SpawnNPC|"
    r"PlayEffect\w*|PlaySound\w*|PlayMusic|ChangeMusic|Delay|"
    r"CreatePortal|OpenPortal|OpenWindow|OpenTrade|OpenVendor|"
    r"SetSharedState|SetState|GrantSkill|UnlockRecipe|UnlockCrafting|"
    r"AwardPassive|ResetPassives|MoveTo|Teleport|Kill|Heal|"
    r"SetObjectState|TriggerEvent|StartEncounter|CompleteQuest|"
    r"StartTimer|StopTimer|PlayVideo|ShowTutorial|AddExperience|"
    r"EnableWaypoint|UnlockWaypoint|OpenStash|RevealMap"
    r")\s*\("
)


# ---------------------------------------------------------------------------
# File provider (working tree OR any git ref via git cat-file --batch)
# ---------------------------------------------------------------------------

class RepoFiles:
    def __init__(self, ref: str | None = None):
        self.ref = ref
        self._cache: dict[str, str] = {}
        self._paths: list[str] = []
        self._load_index()

    def _load_index(self) -> None:
        if self.ref is None:
            for root_dir in ("Modules", "src", "Leagues"):
                abs_root = os.path.join(REPO, root_dir)
                if not os.path.isdir(abs_root):
                    continue
                for dirpath, dirnames, filenames in os.walk(abs_root):
                    dirnames[:] = [
                        d for d in dirnames
                        if d not in ("bin", "obj", ".git", "Binaries")
                    ]
                    for fn in filenames:
                        if fn.endswith((".cs", ".json")):
                            rel = os.path.relpath(os.path.join(dirpath, fn), REPO).replace("\\", "/")
                            self._paths.append(rel)
            self._paths.sort()
        else:
            if self.ref.startswith("-"):
                raise ValueError(f"Invalid git ref: {self.ref!r}")
            out = subprocess.check_output(
                ["git", "ls-tree", "-r", "--name-only", self.ref, "--", "Modules", "src", "Leagues"],
                cwd=REPO,
                text=True,
            )
            self._paths = sorted(
                p for p in out.splitlines()
                if p.endswith((".cs", ".json"))
                and "/bin/" not in p and "/obj/" not in p and "/Binaries/" not in p
            )
            # Bulk load all relevant files in a single git cat-file --batch call
            spec = "".join(f"{self.ref}:{p}\n" for p in self._paths).encode("utf-8")
            proc = subprocess.run(
                ["git", "cat-file", "--batch"],
                input=spec,
                stdout=subprocess.PIPE,
                stderr=subprocess.PIPE,
                cwd=REPO,
                check=True,
            )
            buf = proc.stdout
            pos = 0
            for p in self._paths:
                nl = buf.index(b"\n", pos)
                header = buf[pos:nl].decode("utf-8", errors="replace")
                pos = nl + 1
                if header.endswith(" missing"):
                    continue
                parts = header.split()
                size = int(parts[2])
                data = buf[pos:pos + size]
                pos += size + 1  # trailing newline
                self._cache[p] = data.decode("utf-8", errors="replace")

    def paths_under(self, prefixes: list[str], ext: str = ".cs") -> list[str]:
        res = []
        for p in self._paths:
            if not p.endswith(ext):
                continue
            for pref in prefixes:
                if p == pref or p.startswith(pref.rstrip("/") + "/"):
                    res.append(p)
                    break
        return res

    def all_cs(self) -> list[str]:
        return [p for p in self._paths if p.endswith(".cs")]

    def read(self, rel_path: str) -> str:
        if rel_path in self._cache:
            return self._cache[rel_path]
        if self.ref is not None:
            return ""
        full = os.path.join(REPO, rel_path)
        if not os.path.isfile(full):
            return ""
        with open(full, "r", encoding="utf-8", errors="replace") as f:
            txt = f.read()
        self._cache[rel_path] = txt
        return txt


# ---------------------------------------------------------------------------
# .ot / .ao / .it Game-Files Zip Parser (inheritance-resolved)
# ---------------------------------------------------------------------------

def _decode_game_text(raw: bytes) -> str:
    if raw[:2] in (b"\xff\xfe", b"\xfe\xff"):
        return raw.decode("utf-16", errors="replace")
    if len(raw) > 3 and raw[1] == 0 and raw[3] == 0:
        return raw.decode("utf-16-le", errors="replace")
    return raw.decode("utf-8", errors="replace")


def _iter_named_blocks(text: str) -> list[tuple[str, str]]:
    """Extract top-level `Name { ... }` or Allman-style `Name\\n{ ... }` blocks from PoE .ot/.ao/.it text."""
    blocks: list[tuple[str, str]] = []
    text = strip_comments(text)
    n = len(text)
    i = 0

    def skip_ws_comments(pos: int) -> int:
        while pos < n:
            if text[pos].isspace():
                pos += 1
            elif text[pos:pos + 2] == "//":
                nl = text.find("\n", pos)
                pos = n if nl == -1 else nl + 1
            else:
                break
        return pos

    while i < n:
        i = skip_ws_comments(i)
        if i >= n:
            break
        start = i
        while i < n and text[i] not in "{\n}":
            if text[i] == '"':
                i += 1
                while i < n and text[i] != '"':
                    if text[i] == "\\":
                        i += 1
                    i += 1
                if i < n:
                    i += 1
            elif text[i:i + 2] == "//":
                break
            else:
                i += 1
        header = text[start:i].strip()
        if i < n and text[i:i + 2] == "//":
            nl = text.find("\n", i)
            i = n if nl == -1 else nl + 1
        peek = skip_ws_comments(i)
        if peek < n and text[peek] == "{":
            i = peek + 1
            depth = 1
            body_start = i
            in_str = False
            while i < n and depth > 0:
                c = text[i]
                if in_str:
                    if c == "\\":
                        i += 2
                        continue
                    if c == '"':
                        in_str = False
                else:
                    if c == '"':
                        in_str = True
                    elif c == "/" and i + 1 < n and text[i + 1] == "/":
                        nl = text.find("\n", i)
                        i = n if nl == -1 else nl + 1
                        continue
                    elif c == "{":
                        depth += 1
                    elif c == "}":
                        depth -= 1
                        if depth == 0:
                            blocks.append((header, text[body_start:i]))
                            i += 1
                            break
                i += 1
        else:
            if i < n and text[i] in "\n}":
                i += 1
    return blocks


def _iter_key_blocks(body: str) -> list[tuple[str, str]]:
    """Extract `key = { ... }` assignments inside a block body (e.g. StateMachine, Functions, Transitionable)."""
    out: list[tuple[str, str]] = []
    n = len(body)
    i = 0
    while i < n:
        # Skip whitespace and // comments
        while i < n:
            if body[i].isspace():
                i += 1
            elif body[i:i + 2] == "//":
                nl = body.find("\n", i)
                i = n if nl == -1 else nl + 1
            else:
                break
        if i >= n:
            break
        m = re.match(r'([A-Za-z0-9_.\-]+)\s*=\s*', body[i:])
        if not m:
            nl = body.find("\n", i)
            i = n if nl == -1 else nl + 1
            continue
        key = m.group(1)
        i += m.end()
        if i < n and body[i] == "{":
            depth = 1
            bstart = i + 1
            i += 1
            in_str = False
            while i < n and depth > 0:
                c = body[i]
                if in_str:
                    if c == "\\":
                        i += 2
                        continue
                    if c == '"':
                        in_str = False
                else:
                    if c == '"':
                        in_str = True
                    elif c == "/" and i + 1 < n and body[i + 1] == "/":
                        nl = body.find("\n", i)
                        i = n if nl == -1 else nl + 1
                        continue
                    elif c == "{":
                        depth += 1
                    elif c == "}":
                        depth -= 1
                        if depth == 0:
                            out.append((key, body[bstart:i]))
                            i += 1
                            break
                i += 1
        else:
            nl = body.find("\n", i)
            val = body[i:n if nl == -1 else nl].strip()
            out.append((key, val))
            i = n if nl == -1 else nl + 1
    return out


@dataclasses.dataclass
class EntityContract:
    metadata_path: str
    found_in_zip: bool
    found_in_db: bool
    components: list[str]
    extends_chain: list[str]
    ao_path: str | None
    shared_states: dict[str, int]  # state_name -> default
    on_state_hooks: dict[tuple[str, str], list[str]]  # (state, val) -> reactive calls
    on_or_create_hooks: dict[tuple[str, str], list[str]]
    create_state_hooks: dict[tuple[str, str], list[str]]
    shared_timers: dict[str, list[str]]  # timer_name -> reactive calls
    client_functions: dict[str, list[str]]  # fn_name -> reactive calls
    all_client_functions: dict[str, str]  # fn_name -> raw snippet
    transitionable_num_states: int
    transitionable_on_transition: list[str]
    transitionable_create_untrans: list[str]
    transitionable_create_trans: list[str]
    has_reward_display: bool
    client_text_audios: list[str]
    source_witnesses: dict[str, str]  # hook_key -> file path in zip


class ClientGroundTruth:
    def __init__(self, db_path: str, zip_path: str):
        self.conn = sqlite3.connect(Path(db_path).resolve().as_uri() + "?mode=ro", uri=True)
        self.conn.row_factory = sqlite3.Row
        self.zf = zipfile.ZipFile(zip_path, "r")
        self.zip_index: dict[str, str] = {n.lower(): n for n in self.zf.namelist()}
        self._text_cache: dict[str, str] = {}
        self._contract_cache: dict[str, EntityContract] = {}

        # Load client.db object_types & state tables
        self.object_types: dict[str, dict[str, Any]] = {}
        self.object_types_lower: dict[str, str] = {}
        self._load_object_types()
        self._load_quest_npc_tables()

    def close(self) -> None:
        self.zf.close()
        self.conn.close()

    def _load_object_types(self) -> None:
        ss_by_row: dict[int, list[tuple[str, int]]] = collections.defaultdict(list)
        for r in self.conn.execute("SELECT type, name, value FROM object_type_shared_states ORDER BY type, ord"):
            ss_by_row[r["type"]].append((r["name"], r["value"]))

        for r in self.conn.execute(
            "SELECT _row, type, components, read, animated_object, shared_timers, "
            "transitionable_num_states, client_transitionable_on_transition, "
            "client_transitionable_create_untransitioned, client_transitionable_create_transitioned "
            "FROM object_types"
        ):
            t = r["type"]
            comps = json.loads(r["components"]) if r["components"] else []
            timers = json.loads(r["shared_timers"]) if r["shared_timers"] and r["shared_timers"].startswith("[") else []
            self.object_types[t] = {
                "_row": r["_row"],
                "type": t,
                "components": comps,
                "read": r["read"],
                "animated_object": r["animated_object"],
                "shared_timers": timers,
                "shared_states": ss_by_row.get(r["_row"], []),
                "transitionable_num_states": r["transitionable_num_states"] or 0,
                "client_transitionable_on_transition": r["client_transitionable_on_transition"] or "",
                "client_transitionable_create_untransitioned": r["client_transitionable_create_untransitioned"] or "",
                "client_transitionable_create_transitioned": r["client_transitionable_create_transitioned"] or "",
            }
            self.object_types_lower[t.lower()] = t

    def _load_quest_npc_tables(self) -> None:
        self.quest_flags_by_row: dict[int, str] = {}
        self.quest_flags_by_id: dict[str, int] = {}
        for r in self.conn.execute("SELECT _row, Id FROM QuestFlags"):
            self.quest_flags_by_row[r["_row"]] = r["Id"]
            self.quest_flags_by_id[r["Id"]] = r["_row"]

        self.quests_by_row: dict[int, dict[str, Any]] = {}
        for r in self.conn.execute("SELECT _row, Id, Act, Name, QuestId, Type FROM Quest"):
            self.quests_by_row[r["_row"]] = dict(r)

        self.quest_states: list[dict[str, Any]] = []
        for r in self.conn.execute(
            'SELECT _row, Quest, "Order", FlagsPresent, FlagsMissing, Text, Message, Area FROM QuestStates'
        ):
            d = dict(r)
            d["FlagsPresent"] = [self.quest_flags_by_row[x] for x in json.loads(d["FlagsPresent"] or "[]") if x in self.quest_flags_by_row]
            d["FlagsMissing"] = [self.quest_flags_by_row[x] for x in json.loads(d["FlagsMissing"] or "[]") if x in self.quest_flags_by_row]
            self.quest_states.append(d)

        self.league_progress_flags: list[dict[str, Any]] = []
        for r in self.conn.execute("SELECT _row, QuestFlag, Boss FROM LeagueProgressQuestFlags"):
            d = dict(r)
            d["FlagId"] = self.quest_flags_by_row.get(d["QuestFlag"], f"QF#{d['QuestFlag']}")
            self.league_progress_flags.append(d)

        self.npcs_by_row: dict[int, dict[str, Any]] = {}
        self.npcs_by_id: dict[str, dict[str, Any]] = {}
        for r in self.conn.execute("SELECT _row, Id, Name, Metadata, ShortName FROM NPCs"):
            d = dict(r)
            self.npcs_by_row[d["_row"]] = d
            self.npcs_by_id[d["Id"]] = d

        self.npc_talk: list[dict[str, Any]] = []
        self.npc_talk_by_npc: dict[int, list[dict[str, Any]]] = collections.defaultdict(list)
        for r in self.conn.execute(
            "SELECT _row, NPCKey, DialogueOption, QuestFlag1, QuestFlag2, QuestFlag3, "
            "Script, QuestFlag4, Category, QuestRewardOffersKey, QuestFlag5, "
            "NPCTextAudioKeys, Script2, __col15, __col16, __col17, __col18, __col19 "
            "FROM NPCTalk"
        ):
            d = dict(r)
            d["QF1"] = [self.quest_flags_by_row[x] for x in json.loads(d["QuestFlag1"] or "[]") if x in self.quest_flags_by_row]
            d["QF2"] = [self.quest_flags_by_row[x] for x in json.loads(d["QuestFlag2"] or "[]") if x in self.quest_flags_by_row]
            d["QF3"] = [self.quest_flags_by_row[x] for x in json.loads(d["QuestFlag3"] or "[]") if x in self.quest_flags_by_row]
            d["QF4"] = self.quest_flags_by_row.get(d["QuestFlag4"]) if d["QuestFlag4"] is not None else None
            d["QF5"] = self.quest_flags_by_row.get(d["QuestFlag5"]) if d["QuestFlag5"] is not None else None
            d["AudioKeys"] = json.loads(d["NPCTextAudioKeys"] or "[]")
            d["LQFSet"] = json.loads(d["__col15"] or "[]")
            d["LQFReq"] = json.loads(d["__col16"] or "[]")
            d["LQFRef"] = json.loads(d["__col18"] or "[]")
            d["LQFStart"] = d["__col17"] if d["__col17"] is not None and d["__col17"] != 1911 else None
            d["LQFFinish"] = d["__col19"] if d["__col19"] is not None and d["__col19"] != 1911 else None
            self.npc_talk.append(d)
            if d["NPCKey"] is not None:
                self.npc_talk_by_npc[d["NPCKey"]].append(d)

        self.npc_text_audio_by_row: dict[int, dict[str, Any]] = {}
        self.npc_text_audio_by_npc: dict[int, list[dict[str, Any]]] = collections.defaultdict(list)
        for r in self.conn.execute("SELECT _row, Id, Text, NPCs FROM NPCTextAudio"):
            d = dict(r)
            d["NpcRows"] = json.loads(d["NPCs"] or "[]")
            self.npc_text_audio_by_row[d["_row"]] = d
            for nr in d["NpcRows"]:
                self.npc_text_audio_by_npc[nr].append(d)

        self.npc_conversations: list[dict[str, Any]] = []
        for r in self.conn.execute("SELECT _row, Id, DialogueEvent, NPCTextAudioKeys FROM NPCConversations"):
            d = dict(r)
            d["AudioKeys"] = json.loads(d["NPCTextAudioKeys"] or "[]")
            self.npc_conversations.append(d)

        # WorldAreas quest flags
        self.world_area_flags: set[str] = set()
        for r in self.conn.execute("SELECT StartQuestFlags, EndQuestFlags FROM WorldAreas"):
            for col in ("StartQuestFlags", "EndQuestFlags"):
                for x in json.loads(r[col] or "[]"):
                    if x in self.quest_flags_by_row:
                        self.world_area_flags.add(self.quest_flags_by_row[x])

        # QuestRewardOffers & QuestItems table flags + .it quest item flags from game-files.zip
        self.quest_item_flags: set[str] = set()
        self.quest_item_remove_flags: dict[str, list[str]] = collections.defaultdict(list)
        for r in self.conn.execute("SELECT QuestFlag FROM QuestRewardOffers WHERE QuestFlag IS NOT NULL"):
            if r[0] in self.quest_flags_by_row:
                self.quest_item_flags.add(self.quest_flags_by_row[r[0]])
        for r in self.conn.execute("SELECT TriggeredQuestFlag, __col2, __col3, __col4, Script FROM QuestItems"):
            for idx in (0, 1, 2):
                if r[idx] is not None and r[idx] in self.quest_flags_by_row:
                    self.quest_item_flags.add(self.quest_flags_by_row[r[idx]])
            for x in json.loads(r[3] or "[]"):
                if x in self.quest_flags_by_row:
                    self.quest_item_flags.add(self.quest_flags_by_row[x])
            if r[4]:
                for m in re.finditer(r'\b(?:SetQuestFlag|SetSessionQuestFlag)\(\s*([^)]+)\)', r[4]):
                    for fl in re.findall(r'"?([\w-]+)"?', m.group(1)):
                        if fl in self.quest_flags_by_id:
                            self.quest_item_flags.add(fl)
        # item_types quest_*_flag columns (client.db generated from .it files)
        try:
            for r in self.conn.execute(
                "SELECT quest_grant_flag, quest_extra_flag, quest_remove_flag, quest_use_flag FROM item_types"
            ):
                for val in r:
                    if val and val in self.quest_flags_by_id:
                        self.quest_item_flags.add(val)
        except sqlite3.OperationalError:
            pass
        for lower_name, zname in self.zip_index.items():
            if lower_name.endswith(".it"):
                txt = self.read_zip_text(zname)
                if "flag" not in txt:
                    continue
                for m in re.finditer(r'(grant_flag|extra_flag|remove_flag|use_flag)\s*=\s*"([^"]+)"', txt):
                    self.quest_item_flags.add(m.group(2))
                    if m.group(1) == "remove_flag":
                        self.quest_item_remove_flags[m.group(2)].append(zname)
    def read_zip_text(self, path: str) -> str:
        k = path.lower()
        if k in self._text_cache:
            return self._text_cache[k]
        zname = self.zip_index.get(k)
        if not zname:
            self._text_cache[k] = ""
            return ""
        txt = _decode_game_text(self.zf.read(zname))
        self._text_cache[k] = txt
        return txt

    def _extends_chain(self, path: str, ext: str) -> list[str]:
        """Return parent-first inheritance chain of paths (with ext) found in game-files.zip."""
        seen: set[str] = set()
        order: list[str] = []

        def visit(p: str) -> None:
            norm = p if p.lower().endswith(ext) else p + ext
            k = norm.lower()
            if k in seen:
                return
            seen.add(k)
            txt = self.read_zip_text(norm)
            if not txt:
                return
            for m in re.finditer(r'^\s*extends\s+(.+)$', txt, re.M):
                for parent in re.findall(r'"([^"]+)"', m.group(1)):
                    if parent != "nothing":
                        visit(parent)
            order.append(self.zip_index[k])

        visit(path)
        return order

    def entity_contract(self, metadata_path: str) -> EntityContract:
        clean = metadata_path.split("@")[0].rstrip("/")
        if clean.lower().endswith((".ot", ".ao")):
            clean = clean[:-3]
        if clean in self._contract_cache:
            return self._contract_cache[clean]

        db_key = self.object_types_lower.get(clean.lower())
        db_row = self.object_types.get(db_key) if db_key else None

        ot_chain = self._extends_chain(clean, ".ot")
        ao_path: str | None = db_row["animated_object"] if db_row else None

        shared_states: dict[str, int] = {}
        on_state_hooks: dict[tuple[str, str], list[str]] = collections.defaultdict(list)
        on_or_create_hooks: dict[tuple[str, str], list[str]] = collections.defaultdict(list)
        create_state_hooks: dict[tuple[str, str], list[str]] = collections.defaultdict(list)
        shared_timers: dict[str, list[str]] = {}
        client_functions: dict[str, list[str]] = {}
        all_client_functions: dict[str, str] = {}
        trans_num_states = db_row["transitionable_num_states"] if db_row else 0
        trans_on: list[str] = []
        trans_untrans: list[str] = []
        trans_trans: list[str] = []
        client_text_audios: list[str] = []
        witnesses: dict[str, str] = {}

        if db_row:
            for sname, sval in db_row["shared_states"]:
                shared_states[sname] = sval
            for tname in db_row["shared_timers"]:
                shared_timers.setdefault(tname, [])

        def inspect_client_blocks(file_path: str, text: str) -> None:
            nonlocal ao_path, trans_num_states
            for hdr, body in _iter_named_blocks(text):
                if hdr == "Animated":
                    m = re.search(r'animated_object\s*=\s*"([^"]+)"', body)
                    if m:
                        ao_path = m.group(1)
                elif hdr == "Transitionable":
                    m = re.search(r'num_states\s*=\s*(\d+)', body)
                    if m:
                        trans_num_states = max(trans_num_states, int(m.group(1)))
                elif hdr == "StateMachine":
                    for m in re.finditer(r'define_shared_state\s*=\s*"([^"]+)"', body):
                        for part in m.group(1).split(";"):
                            part = part.strip()
                            if not part:
                                continue
                            if "=" in part:
                                sn, sv = part.split("=", 1)
                                try:
                                    shared_states[sn.strip()] = int(sv.strip())
                                except ValueError:
                                    shared_states.setdefault(sn.strip(), 0)
                            else:
                                shared_states.setdefault(part, 0)
                    for m in re.finditer(r'define_shared_timer\s*=\s*"([^"]+)"', body):
                        for part in m.group(1).split(";"):
                            part = part.strip()
                            if part:
                                shared_timers.setdefault(part, [])
                                witnesses[f"timer:{part}"] = file_path
                elif hdr == "client":
                    for chdr, cbody in _iter_named_blocks(body):
                        if chdr == "StateMachine":
                            for k, v in _iter_key_blocks(cbody):
                                calls = sorted(set(REACTIVE_GEAL_RE.findall(v)))
                                for ta in re.findall(r'SendTextAudio\s*\(\s*"?([A-Za-z0-9_]+)"?', v):
                                    client_text_audios.append(ta)
                                if k.startswith("on_or_create_state_"):
                                    rest = k[len("on_or_create_state_"):]
                                    if "_" in rest:
                                        sn, sv = rest.rsplit("_", 1)
                                        if calls:
                                            on_or_create_hooks[(sn, sv)] = sorted(set(on_or_create_hooks[(sn, sv)] + calls))
                                            witnesses[f"sm_on_or_create:{sn}:{sv}"] = file_path
                                elif k.startswith("on_state_"):
                                    rest = k[len("on_state_"):]
                                    if "_" in rest:
                                        sn, sv = rest.rsplit("_", 1)
                                        if calls:
                                            on_state_hooks[(sn, sv)] = sorted(set(on_state_hooks[(sn, sv)] + calls))
                                            witnesses[f"sm_on:{sn}:{sv}"] = file_path
                                elif k.startswith("create_state_"):
                                    rest = k[len("create_state_"):]
                                    if "_" in rest:
                                        sn, sv = rest.rsplit("_", 1)
                                        if calls:
                                            create_state_hooks[(sn, sv)] = sorted(set(create_state_hooks[(sn, sv)] + calls))
                                            witnesses[f"sm_create:{sn}:{sv}"] = file_path
                                elif k.startswith("on_timer_"):
                                    tn = k[len("on_timer_"):]
                                    if calls:
                                        shared_timers[tn] = sorted(set(shared_timers.get(tn, []) + calls))
                                        witnesses[f"timer:{tn}"] = file_path
                        elif chdr == "Functions":
                            for fn_name, fn_body in _iter_key_blocks(cbody):
                                calls = sorted(set(REACTIVE_GEAL_RE.findall(fn_body)))
                                all_client_functions[fn_name] = fn_body.strip()[:240]
                                for ta in re.findall(r'SendTextAudio\s*\(\s*"?([A-Za-z0-9_]+)"?', fn_body):
                                    client_text_audios.append(ta)
                                if calls:
                                    client_functions[fn_name] = sorted(set(client_functions.get(fn_name, []) + calls))
                                    witnesses[f"func:{fn_name}"] = file_path
                        elif chdr == "Transitionable":
                            for k, v in _iter_key_blocks(cbody):
                                calls = sorted(set(REACTIVE_GEAL_RE.findall(v)))
                                if not calls:
                                    continue
                                if k == "on_transition":
                                    trans_on.extend(calls)
                                    witnesses["trans:on_transition"] = file_path
                                elif k == "create_untransitioned":
                                    trans_untrans.extend(calls)
                                elif k == "create_transitioned":
                                    trans_trans.extend(calls)

        for ot_file in ot_chain:
            inspect_client_blocks(ot_file, self.read_zip_text(ot_file))
        # Filter out client-local Functions invoked internally via `Call( fn )` inside the .ot chain
        if client_functions:
            chain_text = "\n".join(self.read_zip_text(f) for f in ot_chain)
            local_calls = set(re.findall(r'\bCall\s*\(\s*([A-Za-z0-9_]+)\s*[,)]', chain_text))
            for lc in local_calls:
                client_functions.pop(lc, None)

        # Also inspect referenced .ao chain for client Transitionable/StateMachine/Functions/audio
        if ao_path:
            for ao_file in self._extends_chain(ao_path, ".ao"):
                txt = self.read_zip_text(ao_file)
                for m in re.finditer(r'on_transition\s*=\s*\{([^}]*)\}', txt):
                    calls = REACTIVE_GEAL_RE.findall(m.group(1))
                    if calls:
                        trans_on.extend(calls)
                        witnesses.setdefault("trans:on_transition", ao_file)

        if db_row:
            if db_row["client_transitionable_on_transition"]:
                calls = REACTIVE_GEAL_RE.findall(db_row["client_transitionable_on_transition"])
                if calls:
                    trans_on.extend(calls)
                    witnesses.setdefault("trans:on_transition", f"client.db:object_types[{db_key}]")

        comps = db_row["components"] if db_row else []
        contract = EntityContract(
            metadata_path=db_key or clean,
            found_in_zip=bool(ot_chain),
            found_in_db=db_row is not None,
            components=comps,
            extends_chain=ot_chain,
            ao_path=ao_path,
            shared_states=shared_states,
            on_state_hooks=dict(on_state_hooks),
            on_or_create_hooks=dict(on_or_create_hooks),
            create_state_hooks=dict(create_state_hooks),
            shared_timers=shared_timers,
            client_functions=client_functions,
            all_client_functions=all_client_functions,
            transitionable_num_states=trans_num_states,
            transitionable_on_transition=sorted(set(trans_on)),
            transitionable_create_untrans=sorted(set(trans_untrans)),
            transitionable_create_trans=sorted(set(trans_trans)),
            has_reward_display="HeistRewardDisplay" in comps,
            client_text_audios=sorted(set(client_text_audios)),
            source_witnesses=witnesses,
        )
        self._contract_cache[clean] = contract
        return contract


# ---------------------------------------------------------------------------
# Dynamic Entity Discovery (C# literals + prefix constants + client.db tables)
# ---------------------------------------------------------------------------

META_LITERAL_RE = re.compile(r'"(Metadata/[A-Za-z0-9_/@.\-]+)"')
CONST_PREFIX_RE = re.compile(r'(?:const|static\s+readonly)\s+string\s+(\w+)\s*=\s*"(Metadata/[^"]+)"')
CLIENT_TABLE_RE = re.compile(r'ClientTables\.Table(?:OrEmpty)?\s*\(\s*"([^"]+)"\s*\)')

# Domain-specific client.db tables -> columns holding Metadata/ paths or NPC/Monster/Chest IDs
DYNAMIC_TABLE_METADATA_QUERIES: dict[str, list[tuple[str, str]]] = {
    "HeistNPCs": [("SELECT MonsterVarietiesKey FROM HeistNPCs", "MonsterVarieties")],
    "HeistDoodadNPCs": [("SELECT NPCsKey FROM HeistDoodadNPCs", "NPCs")],
    "ExpeditionNPCs": [("SELECT NPCsKey FROM ExpeditionNPCs", "NPCs")],
    "BlightTowers": [("SELECT Id FROM BlightTowers", "raw")],
    "DelveDynamicTerrain": [("SELECT Id FROM DelveDynamicTerrain", "raw")],
    "BetrayalTargets": [("SELECT MonsterVarietiesKey FROM BetrayalTargets", "MonsterVarieties")],
    "HarvestObjects": [("SELECT ObjectPath FROM HarvestObjects", "meta")],
    "RitualRuneTypes": [("SELECT MiscAnimatedKey FROM RitualRuneTypes", "MiscAnimated")],
    "UltimatumEncounters": [("SELECT Id FROM UltimatumEncounters", "raw")],
    "VillageTownLocations": [("SELECT Id FROM VillageTownLocations", "raw")],
}


def discover_surface_entities(
    surface_name: str,
    files: list[str],
    repo: RepoFiles,
    gt: ClientGroundTruth,
) -> tuple[dict[str, list[tuple[str, int]]], set[str]]:
    """
    Return:
      entities: metadata_path -> [(file, line), ...]
      queried_tables: set of client.db tables queried by this surface
    """
    entities: dict[str, list[tuple[str, int]]] = collections.defaultdict(list)
    queried_tables: set[str] = set()

    # Pass 1: collect Metadata/ prefix constants across surface
    surface_prefixes: dict[str, str] = {}
    for fp in files:
        txt = repo.read(fp)
        for m in CONST_PREFIX_RE.finditer(txt):
            surface_prefixes[m.group(1)] = m.group(2)

    prefix_concat_re = None
    prefix_interp_re = None
    if surface_prefixes:
        alt = "|".join(re.escape(k) for k in sorted(surface_prefixes, key=len, reverse=True))
        prefix_concat_re = re.compile(rf'\b({alt})\s*\+\s*"([^"]+)"')
        prefix_interp_re = re.compile(rf'\{{({alt})\}}([^"\}}]+)')

    # Pass 2: fast compiled-regex scan over each file
    for fp in files:
        txt = repo.read(fp)
        for m in CLIENT_TABLE_RE.finditer(txt):
            queried_tables.add(m.group(1))

        def line_of(pos: int) -> int:
            return txt.count("\n", 0, pos) + 1

        for m in META_LITERAL_RE.finditer(txt):
            path = m.group(1).split("@")[0].rstrip("/")
            if not path.endswith((".dds", ".ogg", ".wav", ".png", ".mat", ".sm", ".tgm", ".smd")):
                entities[path].append((fp, line_of(m.start())))
        if prefix_concat_re is not None:
            for m in prefix_concat_re.finditer(txt):
                full = (surface_prefixes[m.group(1)] + m.group(2)).split("@")[0].rstrip("/")
                entities[full].append((fp, line_of(m.start())))
        if prefix_interp_re is not None:
            for m in prefix_interp_re.finditer(txt):
                full = (surface_prefixes[m.group(1)] + m.group(2)).split("@")[0].rstrip("/")
                entities[full].append((fp, line_of(m.start())))
    # Pass 3: dynamic client.db resolution for queried domain tables + NPC row constants
    for fp in files:
        txt = repo.read(fp)
        # Match explicit NPC row constants like `const int ValerieRow = 789` or `NpcCatalog.ByRow(795)`
        for m in re.finditer(r'(?:NpcRow|Row\s*=\s*)(\d{2,4})\b', txt):
            row_id = int(m.group(1))
            if row_id in gt.npcs_by_row:
                # Only include if the NPC name appears in the file (avoid false positives on unrelated ints)
                npc = gt.npcs_by_row[row_id]
                short = (npc["Name"] or "").split()[0]
                if short and len(short) >= 4 and short in txt:
                    entities[npc["Id"]].append((fp, 1))

    # Pass 3b: expand explicit directory prefixes (ending with '/') referenced in C# (e.g. "Metadata/NPC/League/Heist/")
    dir_prefixes: set[str] = set()
    for fp in files:
        txt = repo.read(fp)
        for m in re.finditer(r'"(Metadata/(?:NPC|Terrain|Monsters|Chests|MiscellaneousObjects)/[^"]+?/)"', txt):
            dir_prefixes.add(m.group(1))
    for dp in sorted(dir_prefixes):
        for npc_id in gt.npcs_by_id:
            if npc_id.startswith(dp) and npc_id not in entities:
                entities[npc_id].append((f"prefix:{dp}", 0))
        for ot_type in gt.object_types:
            if ot_type.startswith(dp) and ot_type not in entities:
                entities[ot_type].append((f"prefix:{dp}", 0))

    # Pass 3c: dynamic client.db lookups ONLY for domain-specific league/feature tables (never global tables!)
    GLOBAL_TABLES = {
        "NPCs", "MonsterVarieties", "Chests", "MiscObjects", "MiscAnimated",
        "BaseItemTypes", "WorldAreas", "NPCTextAudio", "NPCTalk", "QuestFlags",
        "ItemVisualIdentity", "Environments", "MinimapIcons", "BuffDefinitions",
        "GrantedEffects", "PassiveSkills", "Stats", "Mods", "Words", "Tags",
        "Rulesets", "MonsterPacks", "MonsterPackEntries", "AtlasNode", "Maps",
        "MapKeys", "ItemClasses", "Quest", "QuestStates", "QuestRewards",
        "QuestItems", "ClientStrings", "GrantedEffectStatSets", "SkillGems",
    }
    FK_JOIN_MAP = {
        "HeistNPCs": [("SELECT m.Id FROM HeistNPCs h JOIN MonsterVarieties m ON h.MonsterVarietiesKey = m._row", "HeistNPCs")],
        "ExpeditionNPCs": [("SELECT n.Id FROM ExpeditionNPCs e JOIN NPCs n ON e.NPCsKey = n._row", "ExpeditionNPCs")],
        "BetrayalTargets": [("SELECT m.Id FROM BetrayalTargets b JOIN MonsterVarieties m ON b.MonsterVarietiesKey = m._row", "BetrayalTargets")],
        "RogueExileGiants": [("SELECT m.Id FROM RogueExileGiants r JOIN MonsterVarieties m ON r.MonsterVarietiesKey = m._row", "RogueExileGiants")],
        "BestiaryCapturableMonsters": [("SELECT m.Id FROM BestiaryCapturableMonsters b JOIN MonsterVarieties m ON b.MonsterVarietiesKey = m._row LIMIT 40", "BestiaryCapturableMonsters")],
        "LegionMonsterVarieties": [("SELECT m.Id FROM LegionMonsterVarieties l JOIN MonsterVarieties m ON l.MonsterVarietiesKey = m._row LIMIT 40", "LegionMonsterVarieties")],
    }
    for tbl in sorted(queried_tables):
        if tbl in GLOBAL_TABLES:
            continue
        if tbl in FK_JOIN_MAP:
            for qsql, tag in FK_JOIN_MAP[tbl]:
                try:
                    for r in gt.conn.execute(qsql):
                        if r[0] and r[0].startswith("Metadata/") and r[0] not in entities:
                            entities[r[0]].append((f"client.db:{tag}", 0))
                except sqlite3.OperationalError:
                    pass
        try:
            cols = [r[1] for r in gt.conn.execute(f'PRAGMA table_info("{tbl}")')]
        except sqlite3.OperationalError:
            continue
        meta_cols = [c for c in cols if any(k in c.lower() for k in ("object", "metadata", "animated", "path", "otfile"))]
        for mc in meta_cols:
            try:
                for r in gt.conn.execute(f'SELECT DISTINCT "{mc}" FROM "{tbl}" WHERE "{mc}" LIKE "Metadata/%" LIMIT 100'):
                    p = r[0].split("@")[0].rstrip("/")
                    if p.lower().endswith((".ot", ".ao")):
                        p = p[:-3]
                    if p not in entities:
                        entities[p].append((f"client.db:{tbl}.{mc}", 0))
            except sqlite3.OperationalError:
                pass
    return dict(entities), queried_tables


# ---------------------------------------------------------------------------
# Code-wide Symbol / Flag / Hook Extractors
# ---------------------------------------------------------------------------

def extract_codebase_flag_index(repo: RepoFiles, gt: ClientGroundTruth) -> dict[str, Any]:
    """Build exact server-side flag writers, readers, LQF writers/readers, and NpcUsesLeagueFlags opt-ins."""
    qf_writers: dict[str, list[str]] = collections.defaultdict(list)
    qf_readers: dict[str, list[str]] = collections.defaultdict(list)
    lqf_writers: dict[int, list[str]] = collections.defaultdict(list)
    lqf_readers: dict[int, list[str]] = collections.defaultdict(list)
    opted_league_npcs: set[str] = set()
    opted_league_npc_prefixes: set[str] = set()
    opted_league_npc_ranges: list[tuple[int, int]] = []

    all_qf_set = set(gt.quest_flags_by_id.keys())

    # 1. NPCTalk built-in flag writers
    for t in gt.npc_talk:
        if t["QF4"]:
            qf_writers[t["QF4"]].append(f"NPCTalk#{t['_row']}:QF4")
        if t["QF5"]:
            qf_writers[t["QF5"]].append(f"NPCTalk#{t['_row']}:QF5")
        scripts = (t["Script"] or "") + "\n" + (t["Script2"] or "")
        for m in re.finditer(r'\b(?:SetQuestFlag|SetSessionQuestFlag)\(\s*([^)]+)\)', scripts):
            for fl in re.findall(r'"?([\w-]+)"?', m.group(1)):
                if fl in all_qf_set:
                    qf_writers[fl].append(f"NPCTalk#{t['_row']}:Script")

    # 2. WorldAreas StartQuestFlags / EndQuestFlags
    for fl in gt.world_area_flags:
        qf_writers[fl].append("WorldAreas:Start/EndQuestFlags")

    # 3. .it Quest items grant/extra/use/remove flags
    for fl in gt.quest_item_flags:
        qf_writers[fl].append("QuestItem(.it)")

    # 4. Scan ALL C# files for QuestFlag string literals, LeagueQuestFlag ints, and NpcUsesLeagueFlags
    quoted_tok_re = re.compile(r'"([A-Za-z0-9_\-]+)"')
    lqf_line_re = re.compile(r'LeagueQuestFlag|LeagueFlag|SetLeague|Lqf')
    num_re = re.compile(r'\b(\d{1,4})\b')

    file_str_consts: dict[str, dict[str, str]] = {}
    file_int_consts: dict[str, dict[str, int]] = {}
    delegate_bodies: dict[str, tuple[str, str]] = {}

    for fp in repo.all_cs():
        txt = repo.read(fp)
        sconsts = {m.group(1): m.group(2) for m in re.finditer(r'(?:const|static\s+readonly)\s+string\s+(\w+)\s*=\s*"([^"]+)"', txt)}
        iconsts: dict[str, int] = {}
        for m in re.finditer(r'(?:const|static\s+readonly)\s+int\s+([^;]+);', txt, re.S):
            for vm in re.finditer(r'(\w+)\s*=\s*(\d+)', m.group(1)):
                iconsts[vm.group(1)] = int(vm.group(2))
        file_str_consts[fp] = sconsts
        file_int_consts[fp] = iconsts
        for m in re.finditer(r'public\s+static\s+bool\s+(Uses\w*LeagueFlags)\s*\([^)]*\)\s*=>\s*([^;]+);', txt, re.S):
            delegate_bodies[m.group(1)] = (fp, m.group(2))

    def resolve_lqf_optin(blk: str, sconsts: dict[str, str], iconsts: dict[str, int]) -> None:
        for nm in re.findall(r'"(Metadata/NPC/[^"]+)"', blk):
            opted_league_npcs.add(nm)
        for pm in re.findall(r'StartsWith\(\s*"(Metadata/NPC/[^"]+)"', blk):
            opted_league_npc_prefixes.add(pm)
        for pm in re.findall(r'StartsWith\(\s*(\w+)\s*,', blk):
            if pm in sconsts and sconsts[pm].startswith("Metadata/NPC/"):
                opted_league_npc_prefixes.add(sconsts[pm])
        for rm in re.finditer(r'>=\s*(\w+)\s+and\s+<=\s*(\w+)', blk):
            lo = int(rm.group(1)) if rm.group(1).isdigit() else iconsts.get(rm.group(1))
            hi = int(rm.group(2)) if rm.group(2).isdigit() else iconsts.get(rm.group(2))
            if lo is not None and hi is not None:
                opted_league_npc_ranges.append((lo, hi))
        for em in re.finditer(r'\bor\s+(\w+)', blk):
            val = iconsts.get(em.group(1))
            if val is not None:
                opted_league_npc_ranges.append((val, val))

    for fp in repo.all_cs():
        txt = repo.read(fp)
        sconsts = file_str_consts[fp]
        iconsts = file_int_consts[fp]
        if "NpcUsesLeagueFlags" in txt:
            for m in re.finditer(r'NpcUsesLeagueFlags\.Add\([^;]+;', txt, re.S):
                blk = m.group(0)
                resolve_lqf_optin(blk, sconsts, iconsts)
                for dm in re.finditer(r'\.(\w*Uses\w*LeagueFlags)\b', blk):
                    if dm.group(1) in delegate_bodies:
                        dfp, dbody = delegate_bodies[dm.group(1)]
                        resolve_lqf_optin(dbody, file_str_consts[dfp], file_int_consts[dfp])

        iconst_re = re.compile(r'\b(' + "|".join(re.escape(k) for k in iconsts) + r')\b') if iconsts else None
        for lineno, line in enumerate(txt.splitlines(), 1):
            if '"' in line:
                for m in quoted_tok_re.finditer(line):
                    s = m.group(1)
                    if s in all_qf_set:
                        loc = f"{fp}:{lineno}"
                        if any(k in line for k in ("ClientHasQuestFlag", "HasQuestFlag", "Needs", "Exit(", "GoneWith", "ShownBy", "OpensWith", "Until", "After", "TransitionedBy", "Blocked")):
                            qf_readers[s].append(loc)
                        else:
                            qf_writers[s].append(loc)
            if lqf_line_re.search(line):
                is_write = any(k in line for k in ("SetLeague", ".Add(", "setLqfs", "missing.Add"))
                target = lqf_writers if is_write else lqf_readers
                loc = f"{fp}:{lineno}"
                for num in num_re.findall(line):
                    v = int(num)
                    if 0 < v < 4000:
                        target[v].append(loc)
                if iconst_re is not None:
                    for cm in iconst_re.finditer(line):
                        v = iconsts[cm.group(1)]
                        if 0 < v < 4000:
                            target[v].append(loc)
    # Also collect explicit integer constants in `Quests.League`
    q_txt = repo.read("src/GameServer.Gateway/Quest/Quests.cs")
    league_consts: dict[str, int] = {}
    for m in re.finditer(r'public\s+const\s+int\s+(\w+)\s*=\s*(\d+)', q_txt):
        league_consts[m.group(1)] = int(m.group(2))
    for fp in repo.all_cs():
        txt = repo.read(fp)
        if "Quests.League." not in txt:
            continue
        for lineno, line in enumerate(txt.splitlines(), 1):
            for m in re.finditer(r'Quests\.League\.(\w+)', line):
                v = league_consts.get(m.group(1))
                if v is not None:
                    loc = f"{fp}:{lineno}"
                    if any(k in line for k in ("SetLeague", ".Add(")):
                        lqf_writers[v].append(loc)
                    else:
                        lqf_readers[v].append(loc)

    return {
        "qf_writers": dict(qf_writers),
        "qf_readers": dict(qf_readers),
        "lqf_writers": dict(lqf_writers),
        "lqf_readers": dict(lqf_readers),
        "opted_league_npcs": opted_league_npcs,
        "opted_league_npc_prefixes": opted_league_npc_prefixes,
        "opted_league_npc_ranges": opted_league_npc_ranges,
    }


def is_npc_league_flag_opted(npc_row: int, npc_id: str, flag_index: dict[str, Any]) -> bool:
    if npc_id in flag_index["opted_league_npcs"]:
        return True
    for pref in flag_index["opted_league_npc_prefixes"]:
        if npc_id.startswith(pref):
            return True
    for lo, hi in flag_index["opted_league_npc_ranges"]:
        if lo <= npc_row <= hi:
            return True
    return False


# ---------------------------------------------------------------------------
# Audit Engine across all 5 Contract Classes
# ---------------------------------------------------------------------------

def audit_surface(
    name: str,
    prefixes: list[str],
    repo: RepoFiles,
    gt: ClientGroundTruth,
    flag_index: dict[str, Any],
    module_order: dict[str, int],
) -> dict[str, Any]:
    files = repo.paths_under(prefixes, ".cs")
    combined_src = "\n".join(repo.read(f) for f in files)
    entities, queried_tables = discover_surface_entities(name, files, repo, gt)

    # Pre-scan surface usage of presentation primitives
    called_functions: set[str] = set()
    for m in re.finditer(r'(?:CallFunction|CallClientFunction|CallOnClient|CallClient)\s*\([^;]*?"([A-Za-z0-9_]+)"', combined_src):
        called_functions.add(m.group(1))
    # Also pick up helper constants passed to CallFunction (like `const string Fn = "..."` in DeepwaterClientCalls)
    uses_call_function = bool(re.search(r'\bCallFunction\b|\b0x285\b', combined_src))
    uses_set_timer = bool(re.search(r'\.SetTimer\(|WithTimer\(', combined_src))
    uses_reward_display_update = "RewardDisplayUpdate" in combined_src
    uses_sm_update = "StateMachineUpdate" in combined_src
    uses_trans_update = "TransitionableUpdate" in combined_src
    uses_npc_audio = bool(re.search(r'NpcTextAudio|NPCTextAudio|SendTextAudio|Say\w*\(', combined_src))

    # Collect all quoted identifiers and integer tokens used in surface (O(1) lookup)
    quoted_strings: set[str] = set(re.findall(r'"([A-Za-z0-9_.\-]+)"', combined_src))
    int_tokens: set[str] = set(re.findall(r'\b\d+\b', combined_src))
    findings: list[dict[str, Any]] = []
    stats = {
        "files": len(files),
        "entities_discovered": len(entities),
        "entities_in_client_data": 0,
        "c1_functions_total": 0,
        "c1_functions_uncalled": 0,
        "c1_timers_total": 0,
        "c1_timers_unwired": 0,
        "c1_sm_hooks_total": 0,
        "c1_sm_unwired": 0,
        "c1_sm_endstate_only": 0,
        "c1_trans_total": 0,
        "c1_trans_unwired": 0,
        "c1_reward_display_recreate": 0,
        "c2_lqf_unopted_npcs": 0,
        "c2_script_unhandled": 0,
        "c3_entry_order_races": 0,
        "c3_talk_timing_races": 0,
        "c4_npcs_found": 0,
        "c4_ambient_audio_total": 0,
        "c4_ambient_audio_wired": 0,
        "c4_conversations_total": 0,
        "c4_conversations_wired": 0,
        "c5_async_window_hazards": 0,
        "c5_shared_buffer_hazards": 0,
        "c5_awaitbirth_hazards": 0,
        "c5_party_view_hazards": 0,
    }

    # --- CLASS 1: Client Presentation & Animation Hooks ---
    for meta_path, refs in sorted(entities.items()):
        c = gt.entity_contract(meta_path)
        if not c.found_in_zip and not c.found_in_db:
            continue
        stats["entities_in_client_data"] += 1
        server_loc = f"{refs[0][0]}:{refs[0][1]}"

        # 1a. Client Functions (S->C 0x285)
        for fn_name, actions in sorted(c.client_functions.items()):
            stats["c1_functions_total"] += 1
            if not (uses_call_function and (fn_name in called_functions or fn_name in quoted_strings)):
                stats["c1_functions_uncalled"] += 1
                findings.append({
                    "class": "C1-FUNC",
                    "severity": "HIGH" if any(a.lower().startswith(("playanimation", "sendtextaudio", "playeffect", "beam", "setcamera")) for a in actions) else "MEDIUM",
                    "surface": name,
                    "entity": c.metadata_path,
                    "hook": f"Functions.{fn_name}",
                    "client_witness": f"{c.source_witnesses.get(f'func:{fn_name}', c.metadata_path)} -> {actions}",
                    "server_witness": f"{server_loc} (CallFunction not invoked for '{fn_name}')",
                    "layer": "Module",
                })

        # 1b. Shared Timers (StateMachineData.SetTimer)
        for timer_name, actions in sorted(c.shared_timers.items()):
            if not actions:
                continue
            stats["c1_timers_total"] += 1
            if not (uses_set_timer and timer_name in quoted_strings):
                stats["c1_timers_unwired"] += 1
                findings.append({
                    "class": "C1-TIMER",
                    "severity": "MEDIUM",
                    "surface": name,
                    "entity": c.metadata_path,
                    "hook": f"StateMachine.timer:{timer_name}",
                    "client_witness": f"{c.source_witnesses.get(f'timer:{timer_name}', c.metadata_path)} -> on_timer_{timer_name}: {actions}",
                    "server_witness": f"{server_loc} (SetTimer('{timer_name}') absent in {name})",
                    "layer": "Module",
                })

        # 1c. StateMachine on_state_* (transition-only!) and on_or_create_state_*
        checked_states: set[str] = set()
        for (sname, sval), actions in sorted(c.on_state_hooks.items()):
            stats["c1_sm_hooks_total"] += 1
            if sname in checked_states:
                continue
            checked_states.add(sname)
            state_referenced = sname in quoted_strings
            if not state_referenced:
                stats["c1_sm_unwired"] += 1
                findings.append({
                    "class": "C1-SM-UNWIRED",
                    "severity": "HIGH",
                    "surface": name,
                    "entity": c.metadata_path,
                    "hook": f"StateMachine.on_state_{sname}_{sval}",
                    "client_witness": f"{c.source_witnesses.get(f'sm_on:{sname}:{sval}', c.metadata_path)} -> {actions}",
                    "server_witness": f"{server_loc} (shared state '{sname}' never set or updated in {name})",
                    "layer": "Module",
                })
            elif not uses_sm_update:
                # Surface references state name (likely only at creation!) without ever sending StateMachineUpdate
                stats["c1_sm_endstate_only"] += 1
                findings.append({
                    "class": "C1-SM-ENDSTATE",
                    "severity": "HIGH",
                    "surface": name,
                    "entity": c.metadata_path,
                    "hook": f"StateMachine.on_state_{sname}_{sval}",
                    "client_witness": f"{c.source_witnesses.get(f'sm_on:{sname}:{sval}', c.metadata_path)} -> transition-only on_state_: {actions}",
                    "server_witness": f"{server_loc} ('{sname}' referenced but StateMachineUpdate absent in {name})",
                    "layer": "Module",
                })

        # Check also on_or_create_state_* for completely unwired shared states
        for (sname, sval), actions in sorted(c.on_or_create_hooks.items()):
            if sname in checked_states:
                continue
            stats["c1_sm_hooks_total"] += 1
            checked_states.add(sname)
            if sname not in quoted_strings:
                stats["c1_sm_unwired"] += 1
                findings.append({
                    "class": "C1-SM-UNWIRED",
                    "severity": "MEDIUM",
                    "surface": name,
                    "entity": c.metadata_path,
                    "hook": f"StateMachine.on_or_create_state_{sname}_{sval}",
                    "client_witness": f"{c.source_witnesses.get(f'sm_on_or_create:{sname}:{sval}', c.metadata_path)} -> {actions}",
                    "server_witness": f"{server_loc} (shared state '{sname}' never referenced in {name})",
                    "layer": "Module",
                })

        # 1d. Transitionable with reactive on_transition
        if ("Transitionable" in c.components or c.transitionable_num_states >= 1) and c.transitionable_on_transition:
            stats["c1_trans_total"] += 1
            # Ignore framework-driven QuestObjects (handled by GameQuestEngine / QuestEngine)
            if not uses_trans_update and name not in ("QuestObjects", "GatewayQuest", "NPC"):
                stats["c1_trans_unwired"] += 1
                findings.append({
                    "class": "C1-TRANS",
                    "severity": "MEDIUM",
                    "surface": name,
                    "entity": c.metadata_path,
                    "hook": f"Transitionable(num_states={c.transitionable_num_states}).on_transition",
                    "client_witness": f"{c.source_witnesses.get('trans:on_transition', c.metadata_path)} -> {c.transitionable_on_transition}",
                    "server_witness": f"{server_loc} (TransitionableUpdate absent in {name})",
                    "layer": "Module",
                })

        # 1e. HeistRewardDisplay recreate-vs-update
        if c.has_reward_display and not uses_reward_display_update:
            stats["c1_reward_display_recreate"] += 1
            findings.append({
                "class": "C1-REWARD-DISPLAY",
                "severity": "HIGH",
                "surface": name,
                "entity": c.metadata_path,
                "hook": "HeistRewardDisplay",
                "client_witness": f"client.db:object_types[{c.metadata_path}] has HeistRewardDisplay (0x2bc slot 20 reader 0x141eb4120)",
                "server_witness": f"{server_loc} (RewardDisplayUpdate absent in {name}; vats/cases recreated instead of updated in place)",
                "layer": "Module",
            })

    # --- CLASS 2 & CLASS 4: Surface NPCs -> LeagueFlags opt-in, NPCTalk scripts, Ambient Audio ---
    surface_npcs: dict[int, dict[str, Any]] = {}
    for meta_path in entities:
        if meta_path in gt.npcs_by_id:
            npc = gt.npcs_by_id[meta_path]
            surface_npcs[npc["_row"]] = npc

    stats["c4_npcs_found"] = len(surface_npcs)
    surface_audio_rows: set[int] = set()
    for npc_row, npc in sorted(surface_npcs.items()):
        talks = gt.npc_talk_by_npc.get(npc_row, [])
        talk_audio_rows: set[int] = set()
        uses_lqf_in_data = False
        lqf_sample_rows: list[int] = []
        for t in talks:
            for ak in t["AudioKeys"]:
                talk_audio_rows.add(ak)
            if t["LQFSet"] or t["LQFReq"] or t["LQFRef"] or t["LQFStart"] is not None or t["LQFFinish"] is not None:
                uses_lqf_in_data = True
                if len(lqf_sample_rows) < 5:
                    lqf_sample_rows.append(t["_row"])

            # Check unhandled NPCTalk Script / Script2 directives
            scripts = (t["Script"] or "") + "\n" + (t["Script2"] or "")
            if scripts.strip():
                unhandled = []
                for m in MEANINGFUL_NPCTALK_FUNCS.finditer(scripts):
                    fn = m.group(1)
                    if fn not in HANDLED_NPCTALK_SCRIPT_FUNCS:
                        unhandled.append(fn)
                if unhandled:
                    # Check if this exact talk row number is explicitly intercepted in this surface
                    row_str = str(t["_row"])
                    intercepted = row_str in int_tokens
                    if not intercepted:
                        stats["c2_script_unhandled"] += 1
                        findings.append({
                            "class": "C2-SCRIPT-UNHANDLED",
                            "severity": "HIGH",
                            "surface": name,
                            "entity": npc["Id"],
                            "hook": f"NPCTalk#{t['_row']} \"{t['DialogueOption']}\"",
                            "client_witness": f"client.db:NPCTalk[{t['_row']}] calls {sorted(set(unhandled))} | script={scripts.strip()[:160]!r}",
                            "server_witness": f"Neither NpcScripts.cs nor {name} handles row {t['_row']} ({sorted(set(unhandled))})",
                            "layer": "Framework" if any(f in ("DirtyStateMachine", "CallOnClient", "SetLeagueQuestFlag", "AddBuff", "Delay") for f in unhandled) else "Module",
                        })

        # 2b. NPC has LeagueQuestFlag-gated NPCTalk rows, but is NOT opted into GameEvents.NpcUsesLeagueFlags!
        if uses_lqf_in_data and not is_npc_league_flag_opted(npc_row, npc["Id"], flag_index):
            # Verify whether the module manually enforces those talks or leaves them completely unguarded
            stats["c2_lqf_unopted_npcs"] += 1
            findings.append({
                "class": "C2-LQF-UNOPTED",
                "severity": "HIGH",
                "surface": name,
                "entity": npc["Id"],
                "hook": f"NPC#{npc_row} ({npc['Name']}) LeagueQuestFlags",
                "client_witness": f"client.db:NPCTalk rows {lqf_sample_rows} use __col15/__col16/__col18/Start/Finish LeagueQuestFlags",
                "server_witness": f"{npc['Id']} is NOT registered in GameEvents.NpcUsesLeagueFlags (NpcCatalog.cs ignores league flag filters/sets unless opted in)",
                "layer": "Module",
            })

        # 4. Ambient / non-NPCTalk NPCTextAudio rows for this NPC
        all_npc_audios = gt.npc_text_audio_by_npc.get(npc_row, [])
        ambient_audios = [a for a in all_npc_audios if a["_row"] not in talk_audio_rows]
        for a in ambient_audios:
            surface_audio_rows.add(a["_row"])
            stats["c4_ambient_audio_total"] += 1
            wired = (
                a["Id"] in quoted_strings
                or (uses_npc_audio and str(a["_row"]) in int_tokens)
            )
            if wired:
                stats["c4_ambient_audio_wired"] += 1

    # Check NPCConversations referencing this surface's ambient audio rows
    if surface_audio_rows:
        for conv in gt.npc_conversations:
            if any(ak in surface_audio_rows for ak in conv["AudioKeys"]):
                stats["c4_conversations_total"] += 1
                if conv["Id"] in quoted_strings:
                    stats["c4_conversations_wired"] += 1

    # --- CLASS 3: Lifecycle & Event-Ordering Races ---
    # 3a. PlayerEntered in modules loaded BEFORE QuestObjects accessing player.Npcs / player.QuestObjects / player.QuestChests
    qo_order = module_order.get("Core/World/QuestObjects", 999)
    my_key = f"Core/Content/{name}" if name in CONTENT_MODULES else f"Core/World/{name}"
    my_order = module_order.get(my_key, -1)
    if 0 <= my_order < qo_order:
        for fp in files:
            txt = repo.read(fp)
            lines = txt.splitlines()
            # Find PlayerEntered handlers and their called entry methods
            entry_funcs: set[str] = set()
            for lineno, line in enumerate(lines, 1):
                if "GameEvents.PlayerEntered.Add" in line:
                    # Capture immediate lambda/method names in the next 30 lines
                    window = "\n".join(lines[lineno - 1:min(len(lines), lineno + 30)])
                    if re.search(r'\bplayer\.Npcs\b|\bplayer\.QuestObjects\b|\bplayer\.QuestChests\b', window):
                        stats["c3_entry_order_races"] += 1
                        findings.append({
                            "class": "C3-ENTRY-ORDER",
                            "severity": "HIGH",
                            "surface": name,
                            "entity": my_key,
                            "hook": "GameEvents.PlayerEntered vs QuestObjects",
                            "client_witness": f"Leagues/Allflame/modules.json order: {my_key} (#{my_order}) runs BEFORE Core/World/QuestObjects (#{qo_order})",
                            "server_witness": f"{fp}:{lineno} reads player.Npcs/QuestObjects/QuestChests inside PlayerEntered before StartQuestArea runs",
                            "layer": "Framework",
                        })
                    for cm in re.finditer(r'(?:=>|await)\s+(?:[A-Za-z0-9_]+\.)?([A-Za-z0-9_]+)\s*\(', window):
                        entry_funcs.add(cm.group(1))
            # Check called helper methods in the same surface if they scan player.Npcs without spawning
            if entry_funcs:
                for fp2 in files:
                    txt2 = repo.read(fp2)
                    for fn in entry_funcs:
                        if fn in ("Task", "PlayerOf", "AreaId", "Entered", "OnPlayerEntered", "Enter"):
                            continue
                        m = re.search(rf'\b{re.escape(fn)}\s*\([^)]*\)\s*(?:\{{|=>)', txt2)
                        if m:
                            snippet = txt2[m.start():m.start() + 1400]
                            if re.search(r'lock\s*\(\s*\w+\.Npcs\s*\)|foreach\s*\([^)]+\.Npcs\b', snippet) and "AddNpc" not in snippet and "TryAdd" not in snippet:
                                ln = txt2[:m.start()].count("\n") + 1
                                stats["c3_entry_order_races"] += 1
                                findings.append({
                                    "class": "C3-ENTRY-ORDER",
                                    "severity": "HIGH",
                                    "surface": name,
                                    "entity": my_key,
                                    "hook": f"PlayerEntered -> {fn}()",
                                    "client_witness": f"Leagues/Allflame/modules.json order: {my_key} (#{my_order}) runs BEFORE Core/World/QuestObjects (#{qo_order})",
                                    "server_witness": f"{fp2}:{ln} scans player.Npcs from PlayerEntered (quest-engine NPCs do not exist yet)",
                                    "layer": "Module",
                                })

    # 3b. Talk-open vs talk-end timing race (NpcOptionPicked / NpcOption closing talk or handing in on a row with HasText + FinishNPCChat)
    for fp in files:
        txt = repo.read(fp)
        if "OnNpcOption" not in txt and "NpcOptionPicked" not in txt and "NpcOption.Add" not in txt:
            continue
        lines = txt.splitlines()
        for lineno, line in enumerate(lines, 1):
            # Look for explicit talk.Row == N checks inside OnNpcOption
            if "talk.Row" in line:
                row_nums = [int(x) for x in re.findall(r'\b(\d{2,4})\b', line)]
                window = "\n".join(lines[lineno - 1:min(len(lines), lineno + 35)])
                # Check if inside OnNpcOption (not OnTalkEnded)
                before = "\n".join(lines[max(0, lineno - 80):lineno])
                if "OnTalkEnded" in before.split("public static")[-1] or "NpcTalkScript" in before.split("public static")[-1]:
                    continue
                if "InstanceNpcs.Talk(0)" in window or "RemoveCarriedQuestItem" in window or "ClearTalk(" in window:
                    for rn in row_nums:
                        if 0 <= rn < len(gt.npc_talk):
                            t = gt.npc_talk[rn]
                            scripts = (t["Script"] or "") + "\n" + (t["Script2"] or "")
                            if t["AudioKeys"] and "FinishNPCChat" in scripts:
                                stats["c3_talk_timing_races"] += 1
                                findings.append({
                                    "class": "C3-TALK-TIMING",
                                    "severity": "HIGH",
                                    "surface": name,
                                    "entity": gt.npcs_by_row.get(t["NPCKey"], {}).get("Id", f"NPC#{t['NPCKey']}"),
                                    "hook": f"NPCTalk#{rn} \"{t['DialogueOption']}\"",
                                    "client_witness": f"client.db:NPCTalk[{rn}] has {len(t['AudioKeys'])} audio lines + FinishNPCChat; post-chat script must run on talk-end (NpcTalkScript)",
                                    "server_witness": f"{fp}:{lineno} handles row {rn} in NpcOption/NpcOptionPicked (closes talk / consumes item on talk-open, skipping dialogue & Script2)",
                                    "layer": "Module",
                                })

    # --- CLASS 5: Multi-player & Async-Window Desyncs ---
    for fp in files:
        txt = repo.read(fp)
        lines = txt.splitlines()
        nlines = len(lines)

        for lineno, line in enumerate(lines, 1):
            # 5a. Fire-and-forget Task.Run with Delay/AreaDelay
            if "Task.Run(" in line:
                window = "\n".join(lines[lineno - 1:min(nlines, lineno + 45)])
                if re.search(r'\b(?:AreaDelay|Task\.Delay)\s*\(', window):
                    # Check post-delay guard completeness
                    delay_pos = window.find("Delay(")
                    after_delay = window[delay_pos:] if delay_pos >= 0 else window
                    missing_guards = []
                    if not re.search(r'\.Closed\b', after_delay):
                        missing_guards.append("player.Closed")
                    if not re.search(r'\.LeavingArea\b', after_delay):
                        missing_guards.append("player.LeavingArea")
                    if not re.search(r'\.Instance\b', after_delay):
                        missing_guards.append("instance-match")
                    # Check single-player world removal after delay (fails if that player left while guests remain)
                    if "SendWorldRemoval" in after_delay and not re.search(r'Players|Members|member|peer|AnyPlayer|LivePlayer', after_delay):
                        missing_guards.append("live-member-fallback-for-removal")
                    if missing_guards:
                        stats["c5_async_window_hazards"] += 1
                        findings.append({
                            "class": "C5-ASYNC-WINDOW",
                            "severity": "HIGH" if "live-member-fallback-for-removal" in missing_guards or len(missing_guards) >= 2 else "MEDIUM",
                            "surface": name,
                            "entity": fp,
                            "hook": f"Task.Run+Delay @ {os.path.basename(fp)}:{lineno}",
                            "client_witness": "Delayed clip/transition continuation runs asynchronously across disconnect/zone/death windows",
                            "server_witness": f"{fp}:{lineno} missing post-delay guards: {', '.join(missing_guards)}",
                            "layer": "Module",
                        })

            # 5b. Multi-member SendWorldCreate/SendWorldRecord/SendWorldRemoval loop without Program.ViewOf or Framed guard
            if re.search(r'\bforeach\s*\([^)]*(?:Players|Members|peers|members|Clients)\b', line, re.I):
                before_win = "\n".join(lines[max(0, lineno - 6):lineno - 1])
                loop_win = "\n".join(lines[lineno - 1:min(nlines, lineno + 20)])
                guarded = bool(re.search(r'Program\.ViewOf|ViewOf\.Value|InAreaFrame|Framed\(|LegionOutput\.ToArea|Area\.Objects\.Has', before_win + "\n" + loop_win))
                if not guarded and re.search(r'\b(?:SendWorldCreate|SendWorldRecord|SendWorldRemoval)\s*\(', loop_win):
                    stats["c5_party_view_hazards"] += 1
                    findings.append({
                        "class": "C5-PARTY-VIEW",
                        "severity": "HIGH",
                        "surface": name,
                        "entity": fp,
                        "hook": f"Unscoped multi-member world send @ {os.path.basename(fp)}:{lineno}",
                        "client_witness": "ShareInFrame broadcasts Only: null when Program.ViewOf.Value is null, multiplying creates/updates/removals by party size N",
                        "server_witness": f"{fp}:{lineno} loops members calling SendWorldCreate/Record/Removal without Program.ViewOf or InAreaFrame guard",
                        "layer": "Module",
                    })

            # 3c. NpcEndTalk() without NpcClose() leaves player.TalkingTo non-zero and omits S->C 0x0084 object 0
            if ".NpcEndTalk()" in line:
                win = "\n".join(lines[max(0, lineno - 3):min(nlines, lineno + 4)])
                if "NpcClose(" not in win and "InstanceNpcs.Talk(0)" not in win:
                    stats["c3_talk_timing_races"] += 1
                    findings.append({
                        "class": "C3-TALK-TIMING",
                        "severity": "MEDIUM",
                        "surface": name,
                        "entity": fp,
                        "hook": f"NpcEndTalk() without NpcClose @ {os.path.basename(fp)}:{lineno}",
                        "client_witness": "Client expects S->C 0x0084 object 0 to close NPC dialogue state; NpcEndTalk() only clears InNpcTalk",
                        "server_witness": f"{fp}:{lineno} calls NpcEndTalk() without NpcClose()",
                        "layer": "Module",
                    })

    return {
        "surface": name,
        "stats": stats,
        "findings": findings,
        "entities": sorted(entities.keys()),
        "queried_tables": sorted(queried_tables),
    }


def audit_global_progression(repo: RepoFiles, gt: ClientGroundTruth, flag_index: dict[str, Any]) -> dict[str, Any]:
    """Global Class 2 invariants across all 212 Quests, 2010 QuestStates, and 40 LeagueProgressQuestFlags."""
    writers = flag_index["qf_writers"]
    lqf_writers = flag_index["lqf_writers"]

    # 1. QuestStates reachability by Act / Quest
    quest_summary: dict[str, dict[str, int]] = collections.defaultdict(lambda: {"states": 0, "reachable": 0, "unwritten_flags": 0})
    unwritten_by_quest: list[dict[str, Any]] = []
    for qs in gt.quest_states:
        q = gt.quests_by_row.get(qs["Quest"])
        if not q:
            continue
        act_key = f"Act{q['Act']}" if 1 <= (q["Act"] or 0) <= 11 else f"Other(Act={q['Act']})"
        quest_summary[act_key]["states"] += 1
        missing = [f for f in qs["FlagsPresent"] if f not in writers]
        if not missing:
            quest_summary[act_key]["reachable"] += 1
        else:
            quest_summary[act_key]["unwritten_flags"] += len(missing)
            unwritten_by_quest.append({
                "act": q["Act"],
                "quest_id": q["Id"],
                "quest_name": q["Name"],
                "state_row": qs["_row"],
                "order": qs["Order"],
                "missing_flags": missing,
                "text": (qs["Text"] or "")[:100],
            })

    # 2. LeagueProgressQuestFlags (40 rows)
    lpf_wired = []
    lpf_missing = []
    for row in gt.league_progress_flags:
        fid = row["FlagId"]
        qf_row = row["QuestFlag"]
        if fid in writers or qf_row in lqf_writers:
            lpf_wired.append({"flag": fid, "qf_row": qf_row, "boss": row["Boss"], "writers": writers.get(fid, [])[:3]})
        else:
            lpf_missing.append({"flag": fid, "qf_row": qf_row, "boss": row["Boss"]})

    # 3. Act1..Act11 + Labyrinth sub-ledger
    act_ledger = []
    for act_num in range(1, 12):
        act_file = f"Modules/Core/World/QuestObjects/Acts/Act{act_num}.cs"
        txt = repo.read(act_file)
        qs_for_act = [q for q in gt.quests_by_row.values() if q["Act"] == act_num]
        states_info = quest_summary.get(f"Act{act_num}", {"states": 0, "reachable": 0, "unwritten_flags": 0})
        act_ledger.append({
            "act": f"Act{act_num}",
            "file": act_file,
            "quests_in_db": len(qs_for_act),
            "quest_states_total": states_info["states"],
            "quest_states_reachable": states_info["reachable"],
            "quest_states_missing_writer": states_info["states"] - states_info["reachable"],
            "uses_sm_update": "StateMachineUpdate" in txt,
            "uses_call_fn": "CallFunction" in txt,
        })

    return {
        "quest_summary_by_act": dict(quest_summary),
        "act_ledger": act_ledger,
        "unwritten_quest_states": unwritten_by_quest,
        "league_progress_flags_total": len(gt.league_progress_flags),
        "league_progress_flags_wired": lpf_wired,
        "league_progress_flags_missing": lpf_missing,
    }


def load_module_order(repo: RepoFiles) -> dict[str, int]:
    raw = repo.read("Leagues/Allflame/modules.json")
    if not raw:
        return {}
    try:
        data = json.loads(raw)
        return {m: i for i, m in enumerate(data.get("modules", []))}
    except json.JSONDecodeError:
        return {}


SOURCE_HOOK = re.compile(r"(.+ @ .+):(\d+)$")


def run_audit(ref: str | None, surface_filter: set[str] | None, gt: ClientGroundTruth,
              finding_sources: dict[str, str] | None = None) -> dict[str, Any]:
    t0 = time.perf_counter()
    repo = RepoFiles(ref=ref)
    module_order = load_module_order(repo)
    flag_index = extract_codebase_flag_index(repo, gt)

    all_surfaces: list[tuple[str, list[str]]] = [
        (m, [f"Modules/Core/Content/{m}"]) for m in CONTENT_MODULES
    ] + EXTRA_SURFACES

    results = []
    for sname, prefixes in all_surfaces:
        if surface_filter and sname not in surface_filter:
            continue
        surface = audit_surface(sname, prefixes, repo, gt, flag_index, module_order)
        results.append(surface)
        if finding_sources is not None:
            for finding in surface["findings"]:
                if SOURCE_HOOK.fullmatch(finding["hook"]):
                    path = finding["entity"]
                    finding_sources[path] = repo.read(path)

    global_prog = audit_global_progression(repo, gt, flag_index)
    elapsed = time.perf_counter() - t0
    return {
        "ref": ref or "WORKING_TREE",
        "elapsed_sec": round(elapsed, 2),
        "surfaces": results,
        "global_progression": global_prog,
    }


def print_summary(report: dict[str, Any], verbose: bool = False) -> None:
    print(f"=== LocalExile Fidelity Audit ({report['ref']}) — {report['elapsed_sec']}s ===\n")
    hdr = (
        f"{'Surface':16s} | {'Files':5s} | {'Ents':4s} | "
        f"{'C1:Fn':7s} | {'C1:Tm':5s} | {'C1:SM':7s} | {'C1:Tr':5s} | {'C1:RD':5s} | "
        f"{'C2:LQ':5s} | {'C2:Sc':5s} | {'C3:Or':5s} | {'C3:Tk':5s} | "
        f"{'C4:Aud':9s} | {'C5:MP':5s} | {'Total':5s}"
    )
    print(hdr)
    print("-" * len(hdr))
    tot_findings = 0
    for s in report["surfaces"]:
        st = s["stats"]
        c5 = st["c5_async_window_hazards"] + st["c5_shared_buffer_hazards"] + st["c5_awaitbirth_hazards"] + st["c5_party_view_hazards"]
        nf = len(s["findings"])
        tot_findings += nf
        print(
            f"{s['surface']:16s} | {st['files']:5d} | {st['entities_in_client_data']:4d} | "
            f"{st['c1_functions_uncalled']:3d}/{st['c1_functions_total']:<3d} | "
            f"{st['c1_timers_unwired']:2d}/{st['c1_timers_total']:<2d} | "
            f"{st['c1_sm_unwired'] + st['c1_sm_endstate_only']:3d}/{st['c1_sm_hooks_total']:<3d} | "
            f"{st['c1_trans_unwired']:2d}/{st['c1_trans_total']:<2d} | "
            f"{st['c1_reward_display_recreate']:5d} | "
            f"{st['c2_lqf_unopted_npcs']:5d} | "
            f"{st['c2_script_unhandled']:5d} | "
            f"{st['c3_entry_order_races']:5d} | "
            f"{st['c3_talk_timing_races']:5d} | "
            f"{st['c4_ambient_audio_wired']:4d}/{st['c4_ambient_audio_total']:<4d} | "
            f"{c5:5d} | {nf:5d}"
        )
    print("-" * len(hdr))
    print(f"Total flagged findings across {len(report['surfaces'])} surfaces: {tot_findings}\n")

    gp = report["global_progression"]
    print("Campaign Acts 1-11 QuestStates Reachability:")
    for row in gp["act_ledger"]:
        print(
            f"  {row['act']:6s}: {row['quests_in_db']:2d} quests, "
            f"{row['quest_states_reachable']:3d}/{row['quest_states_total']:<3d} states reachable "
            f"({row['quest_states_missing_writer']} missing writer)"
        )
    print(
        f"\nLeagueProgressQuestFlags: {len(gp['league_progress_flags_wired'])}/"
        f"{gp['league_progress_flags_total']} wired, "
        f"{len(gp['league_progress_flags_missing'])} missing"
    )

    if verbose:
        print("\n=== Detailed Findings ===")
        for s in report["surfaces"]:
            if not s["findings"]:
                continue
            print(f"\n--- {s['surface']} ({len(s['findings'])} findings) ---")
            for f in s["findings"]:
                print(f"  [{f['severity']}] {f['class']} | {f['entity']} :: {f['hook']} [{f['layer']}]")
                print(f"    client: {f['client_witness']}")
                print(f"    server: {f['server_witness']}")


def index_findings(findings, line_maps):
    indexed = {}
    occurrences = collections.Counter()
    for finding in findings:
        kind, entity, hook = finding["class"], finding["entity"], finding["hook"]
        display = kind, entity, hook
        match = SOURCE_HOOK.fullmatch(hook)
        if match and entity in line_maps:
            line = int(match[2])
            # A deleted base line cannot match a new head line at the same position.
            hook = f"{match[1]}:{line_maps[entity].get(line, -line)}"
        key = kind, entity, hook
        occurrences[key] += 1
        indexed[key, occurrences[key]] = display
    return indexed


def print_calibration(base_rep: dict[str, Any], head_rep: dict[str, Any],
                      base_sources: dict[str, str], head_sources: dict[str, str]) -> int:
    print(f"\n=== Calibration Gate: {base_rep['ref']} -> {head_rep['ref']} ===")
    base_by_s = {s["surface"]: s for s in base_rep["surfaces"]}
    head_by_s = {s["surface"]: s for s in head_rep["surfaces"]}
    # Location-based hooks keep their original line in reports. Match unchanged source
    # lines across revisions so that an insertion above an existing finding is harmless.
    line_maps = {}
    for path in base_sources.keys() & head_sources.keys():
        if base_sources[path] == head_sources[path]:
            continue
        base_lines = [line.strip() for line in base_sources[path].splitlines()]
        head_lines = [line.strip() for line in head_sources[path].splitlines()]
        blocks = difflib.SequenceMatcher(None, base_lines, head_lines).get_matching_blocks()
        line_maps[path] = {a + i + 1: b + i + 1 for a, b, size in blocks for i in range(size)}
    total_added = 0
    for sname in head_by_s:
        bf = base_by_s[sname]["findings"]
        hf = head_by_s[sname]["findings"]
        bkeys = index_findings(bf, line_maps)
        hkeys = index_findings(hf, {})
        fixed = sorted(bkeys[k] for k in bkeys.keys() - hkeys.keys())
        remaining = sorted(set(bkeys) & set(hkeys))
        added = sorted(hkeys[k] for k in hkeys.keys() - bkeys.keys())
        total_added += len(added)
        by_class_base = collections.Counter(f["class"] for f in bf)
        by_class_head = collections.Counter(f["class"] for f in hf)
        base_str = ", ".join(f"{k}={v}" for k, v in sorted(by_class_base.items()))
        head_str = ", ".join(f"{k}={v}" for k, v in sorted(by_class_head.items()))
        print(f"\nSurface: {sname}")
        print(f"  Base ({base_rep['ref']}): {len(bf)} findings [{base_str}]")
        print(f"  Head ({head_rep['ref']}): {len(hf)} findings [{head_str}]")
        print(f"  Caught on base & resolved by HEAD: {len(fixed)}")
        for k in fixed[:25]:
            print(f"    [CAUGHT->FIXED] {k[0]} | {k[1]} :: {k[2]}")
        if len(fixed) > 25:
            print(f"    ... +{len(fixed) - 25} more resolved findings")
        print(f"  Still open on HEAD: {len(remaining)}, newly introduced/expanded surface: {len(added)}")
        for k in added[:25]:
            print(f"    [NEW] {k[0]} | {k[1]} :: {k[2]}")
        if len(added) > 25:
            print(f"    ... +{len(added) - 25} more new findings")
    return total_added


def main() -> int:
    ap = argparse.ArgumentParser(description="LocalExile 3.29.3d Client-Contract Fidelity Oracle")
    ap.add_argument("--ref", help="Audit a specific git ref instead of working tree")
    ap.add_argument("--calibrate", help="Compare a base git ref (e.g. f30a3b116) against --ref/WORKING_TREE")
    ap.add_argument("--surface", action="append", choices=[*CONTENT_MODULES, *(n for n, _ in EXTRA_SURFACES)],
                    help="Limit to one or more named surfaces")
    ap.add_argument("--json", dest="json_out", help="Write full structured JSON report to path")
    ap.add_argument("--verbose", "-v", action="store_true", help="Print every individual finding")
    ap.add_argument("--fail-on-regression", action="store_true",
                    help="With --calibrate, exit with code 2 when new findings are introduced over the merge base")
    args = ap.parse_args()

    base = args.calibrate
    if base and args.fail_on_regression:
        # A finding main fixed after the branch point is not the branch's own.
        if base.startswith("-"):
            ap.error(f"Invalid git ref: {base!r}")
        base = subprocess.check_output(["git", "merge-base", base, args.ref or "HEAD"], cwd=REPO, text=True).strip()

    sfilter = set(args.surface) if args.surface else None
    gt = ClientGroundTruth(CLIENT_DB, GAME_FILES_ZIP)
    exit_code = 0
    try:
        head_sources = {}
        head_rep = run_audit(args.ref, sfilter, gt, head_sources if base else None)
        print_summary(head_rep, verbose=args.verbose)
        if base:
            base_sources = {}
            base_rep = run_audit(base, sfilter, gt, base_sources)
            added_count = print_calibration(base_rep, head_rep, base_sources, head_sources)
            if args.fail_on_regression and added_count > 0:
                exit_code = 2
        if args.json_out:
            with open(args.json_out, "w", encoding="utf-8") as f:
                json.dump(head_rep, f, indent=2)
            print(f"\nWrote JSON report to {args.json_out}")
    finally:
        gt.close()
    return exit_code


if __name__ == "__main__":
    raise SystemExit(main())
