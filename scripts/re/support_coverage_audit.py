#!/usr/bin/env python3
"""Support coverage audit for LocalExile (Workstream 1, maintainer-side, stdlib only).

Reads data/client.db and the C# source tree to produce:
  1. the standard active and support gem pools (same filter as the plan audit baseline),
  2. every GrantedEffectStatSets stat on the standard support pool plus meta and
     item-granted supports,
  3. a server-consumer classification for each stat (source file/symbol, explicit
     display/compatibility/PvP reason, or grouped behavioural gap),
  4. the active-skill x compatible-support matrix using a Python mirror of
     GemSupports.Matches/Compatible/WeaponIdentity.Allows.

Run from the repository root:
    python3 scripts/re/support_coverage_audit.py
    python3 scripts/re/support_coverage_audit.py --json /tmp/support-audit.json
    python3 scripts/re/support_coverage_audit.py --matrix-out /tmp/support-matrix.json

The script is read-only and deterministic (rows and files are sorted; no timestamps).
"""
import os
import sys

# scripts/re/dis.py shadows stdlib `dis` (imported by inspect/dataclasses); remove script dir before stdlib imports.
_SCRIPT_DIR = os.path.dirname(os.path.abspath(__file__))
sys.path = [p for p in sys.path if os.path.abspath(p or ".") != _SCRIPT_DIR]

import argparse
import bisect
import json
import re
import sqlite3
from collections import Counter, defaultdict
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
DB = ROOT / "data" / "client.db"


def require(condition, message):
    """Baseline/data-change check that still fails under python -O (bare asserts vanish there)."""
    if not condition:
        raise SystemExit(f"support coverage audit: {message}")

# Explicit reasons for stats with no C# reader.  These are NOT behavioural gaps:
# display/client presentation or compatibility/tag/PvP metadata.
NON_BEHAVIOURAL = {
    # display / client presentation
    "display_minion_monster_type": ("display", "client minion actor display type"),
    "display_what_elemental_proliferation_does": ("display", "client tooltip/description flag"),
    "display_base_intensity_loss": ("display", "client tooltip/description flag"),
    "quality_display_melee_splash_is_gem": ("display", "quality display metadata"),
    "quality_display_swiftbrand_is_gem": ("display", "quality display metadata"),
    "quality_display_lifetap_is_gem": ("display", "quality display metadata"),
    "quality_display_base_number_of_projectiles_is_gem": ("display", "quality display metadata"),
    "quality_display_spell_damage_to_attack_damage_is_gem": ("display", "quality display metadata"),
    "quality_display_wand_damage_as_added_spell_damage_is_gem": ("display", "quality display metadata"),
    "quality_display_trap_duration_is_gem": ("display", "quality display metadata"),
    "quality_display_active_skill_area_damage_is_gem": ("display", "quality display metadata"),
    "quality_display_living_lightning_is_gem": ("display", "quality display metadata"),
    "shockwave_support_art_variation": ("display", "client art/effect variation"),
    "leap_slam_no_epk": ("display", "client effect-pack suppression"),
    "mirage_archer_projectile_additional_height_offset": ("display", "client projectile presentation offset"),
    "force_lite_skill_effects": ("compatibility", "client effect-dispatch hint"),
    # PvP-only / scaling metadata (no PvP damage-scaling consumer)
    "mine_override_pvp_scaling_time_ms": ("pvp_metadata", "PvP scaling time override"),
    "support_remote_mine_2_mine_override_pvp_scaling_time_ms": ("pvp_metadata", "PvP scaling time override"),
    "support_makes_skill_mine_pvp_damage_+%_final": ("pvp_metadata", "PvP damage multiplier"),
    "support_makes_skill_trap_pvp_damage_+%_final": ("pvp_metadata", "PvP damage multiplier"),
    "socketed_triggered_skills_use_weapon_attack_time_for_pvp_scaling": ("pvp_metadata", "PvP scaling metadata"),
    "triggered_skill_uses_main_hand_or_averaged_attack_time_for_pvp_scaling": ("pvp_metadata", "PvP scaling metadata"),
    # compatibility / trigger / ownership metadata; mechanic is dispatched by EffectId
    "spell_only_castable_on_death": ("compatibility", "Cast-on-Death eligibility metadata"),
    "do_not_predict_totem_life": ("compatibility", "client prediction flag"),
    "support_damaging_links_base_duration_is_gem": ("compatibility", "gem-duration display/classification flag"),
    "triggered_by_brand_support": ("compatibility", "Arcanist Brand trigger metadata; Brands.cs dispatches by EffectId"),
    "triggered_by_spiritual_cry": ("compatibility", "General's Cry trigger metadata; MirageWarriors/Charges dispatch by EffectId"),
    "triggered_vicious_hex_explosion": ("compatibility", "Impending Doom/DoomBlast dispatch by EffectId"),
    "triggered_by_manaforged_arrows_support_%_chance": ("compatibility", "ManaforgedArrows.cs dispatches by EffectId"),
    "triggered_hextoad": ("compatibility", "CursedGround.cs dispatches by EffectId"),
    "triggered_by_kinetic_instability_support": ("compatibility", "Kinetic Instability companion dispatch by EffectId"),
    "triggered_by_bonespire_support": ("compatibility", "Bonespire companion dispatch by EffectId"),
    "triggered_by_hiveborn_support": ("compatibility", "Hiveborn companion dispatch by EffectId"),
    "triggered_by_foulgrasp_support": ("compatibility", "Foulgrasp companion dispatch by EffectId"),
    "triggered_by_voidstorm_support": ("compatibility", "Voidstorm companion dispatch by EffectId"),
    "triggered_by_support_movement": ("compatibility", "Windburst companion dispatch by EffectId"),
    "living_lightning_triggered_on_lightning_hit": ("compatibility", "LivingLightning.cs uses SummonLivingLightningOnLightningHit and EffectId"),
    "infernal_bolt_cannot_be_triggered": ("compatibility", "Flamewood.cs dispatches by EffectId"),
    "infernal_bolt_triggered_when_totem_with_this_skill_hit_by_enemy": ("compatibility", "Flamewood.cs dispatches by EffectId"),
    "apply_linked_curses_with_dark_ritual": ("compatibility", "Bane.cs dispatches by EffectId"),
    "support_guardians_blessing_summoned_minions_are_guardians_blessing_minions": ("compatibility", "GuardiansBlessing.cs dispatches by EffectId"),
    "skill_can_own_support_ghosts": ("compatibility", "Phantasms.cs dispatches by EffectId"),
    "summon_mirage_archer_on_hit": ("compatibility", "MirageArchers.cs dispatches by EffectId"),
    "skill_can_own_mirage_archers": ("compatibility", "MirageArchers.cs dispatches by EffectId"),
    "support_autocast_instant_spells": ("compatibility", "CooldownTriggers.cs dispatches by EffectId"),
    "support_autocast_warcries": ("compatibility", "CooldownTriggers.cs dispatches by EffectId"),
    "socketed_trap_skills_create_smoke_cloud": ("compatibility", "PlacedSkills.cs uses the item-mod display trigger stat"),
    "base_damage_not_from_skill_user": ("compatibility", "General's Cry damage-owner attribution handled in MirageWarriors effect-id path"),
}

# Regression detectors: these stats had no reader before Workstream 2. If a future change removes
# their consumer the audit reports them again; name -> (subsystem, note).
BEHAVIOURAL_GAPS = {
    "support_remote_mine_2_base_mine_duration": ("area", "High-Impact Mine base mine duration override"),
    "support_locus_mine_base_mine_duration": ("area", "Locus Mine base mine duration override"),
    "terrain_arrow_attachment_chance_reduction_+%": ("traversal", "Arrow terrain attachment chance reduction"),
    "prismatic_burst_unchosen_type_damage_-100%_final": ("damage", "Prismatic Burst unchosen-type penalty"),
    "totem_targets_ignoring_action_distance": ("minion", "Earthbreaker totem target distance rule"),
    "living_lightning_number_of_minions_to_spawn": ("minion", "Living Lightning spawn count"),
    "minion_targeting_use_parent_location": ("minion", "Hiveborn companion minion targeting location"),
    "number_of_warcries_exerting_this_action": ("trigger", "General's Cry exerting-warcry count"),
    "trigger_effect_group_on_block": ("trigger", "Item-granted block-trigger support stat"),
    "unique_spells_triggered_on_shocked_kill": ("trigger", "Item-granted shocked-kill trigger stat"),
    "gain_onslaught_ms_on_skill_use": ("aura/buff", "Item-granted golem support onslaught duration"),
    "support_rupture_bleeding_time_passed_+%_final": ("ailments/DoT", "Rupture bleed-speed time-passed stat"),
    "local_gem_experience_gain_+%": ("gems", "quality-granted gem experience gain (Empower/Enhance/Enlighten/Eclipse) has no consumer"),
    "triggered_skill_damage_+%": ("trigger", "quality-granted Cast while Channelling Triggered skill damage has no consumer"),
    "fishing_line_strength_+%": ("gems", "quality-granted Ward/Edify/Magnetism/HarrowingThrong fishing line strength has no consumer"),
}

# Dynamic readers: stats built by interpolation (Stat.Of($\"...\")) not caught by literal scan.
DYNAMIC_CONSUMERS = {
    "energy_shield_leech_from_any_damage_permyriad": (
        "Modules/Core/Game/Combat/Resources/LeechSources.cs",
        "PoolStats.Any",
    ),
    "minion_critical_strike_chance_+%": (
        "Modules/Core/Game/Monster/GolemSkills.cs",
        "GolemModifiers",
    ),
    "minion_elemental_resistance_%": (
        "Modules/Core/Game/Monster/GolemSkills.cs",
        "MinionSourceStat",
    ),
    "minion_maximum_all_elemental_resistances_%": (
        "Modules/Core/Game/Monster/GolemSkills.cs",
        "MinionSourceStat",
    ),
}

# A C# method/local-function/constructor declaration at the start of a line. Keyword filters keep
# statements (`return Foo(`, `await Foo(`, `new Foo(`) and field declarations (`static readonly (...)[] X =`)
# from being mistaken for methods. Return types may contain spaces (generic arguments, tuples).
_CS_KEYWORDS = (
    "if", "else", "for", "foreach", "while", "do", "switch", "case", "default", "break", "continue",
    "return", "yield", "await", "throw", "try", "catch", "finally", "using", "lock", "fixed", "checked",
    "unchecked", "new", "base", "this", "typeof", "sizeof", "nameof", "is", "as", "in", "out", "ref",
    "params", "when", "where", "select", "from", "let", "orderby", "group", "into", "join", "on", "equals",
    "by", "public", "private", "internal", "protected", "static", "readonly", "sealed", "abstract",
    "virtual", "override", "partial", "async", "unsafe", "extern", "const", "volatile", "event",
    "delegate", "operator", "implicit", "explicit", "class", "struct", "interface", "enum", "record",
    "namespace", "get", "set", "init", "add", "remove", "value", "var",
)
_CS_MODIFIERS = (
    r"(?:(?:public|private|internal|protected|static|sealed|abstract|virtual|override|partial|async|"
    r"unsafe|extern|readonly|new|ref)\s+)*"
)
_KEYWORD_ALTERNATION = "|".join(sorted(map(re.escape, _CS_KEYWORDS), key=len, reverse=True))
_METHOD_RETURN_TYPE = (
    r"(?!(?:" + _KEYWORD_ALTERNATION + r")\b)"
    r"(?:[A-Za-z_][\w.:]*|\([^()]*\))"
    r"(?:<(?:[^<>]|<[^<>]*>)*>)?(?:\[\s*\])*\??"
)
METHOD_RE = re.compile(
    r"^\s*(?:\[[^\]]*\]\s*)*" + _CS_MODIFIERS +
    r"(?:"
    r"(?P<ret>" + _METHOD_RETURN_TYPE + r")\s+(?P<name>(?!(?:" + _KEYWORD_ALTERNATION + r")\b)[A-Za-z_]\w*)\s*\("
    r"|"
    r"(?:(?:public|private|internal|protected|static)\s+)(?P<ctor>(?!(?:" + _KEYWORD_ALTERNATION + r")\b)[A-Za-z_]\w*)\s*\("
    r")")


def read_tables(conn):
    def rows(name):
        return [dict(r) for r in conn.execute(f'SELECT * FROM "{name}" ORDER BY _row')]
    return {name: rows(name) for name in (
        "SkillGems", "GemEffects", "BaseItemTypes", "ItemExperienceTypes", "GrantedEffects",
        "Stats", "GrantedEffectStatSets", "GrantedEffectsPerLevel",
        "GrantedEffectQualityStats", "Mods", "QuestRewards", "QuestRewardOffers",
        "QuestFlags", "vendor_gems", "Characters", "IndexableSkillGems",
        "IndexableSupportGems", "ActiveSkills", "ActiveSkillType", "ItemClasses",
    )}


def jl(value):
    return json.loads(value or "[]")


def build_catalog(t):
    """Mirror ItemCatalog.LoadGems creatability/names."""
    skill_gems = t["SkillGems"]; effects = t["GemEffects"]; base = t["BaseItemTypes"]
    exp_types = t["ItemExperienceTypes"]
    regular = {}
    for r in skill_gems:
        base_row = r["BaseItemTypesKey"]
        if base_row is None or base_row < 0:
            continue
        base_name = base[base_row]["Name"] or ""
        if r["IsVaalVariant"] or base_name.startswith("["):
            continue
        for i, v in enumerate(jl(r["GemVariants"])):
            ge = effects[v]["GrantedEffect"]
            if ge is not None and ge >= 0 and not (effects[v]["Name"] or "").startswith("[DNT]"):
                regular.setdefault(ge, base_name if i == 0 else (effects[v]["Name"] or ""))
    gems = {}
    for r in skill_gems:
        base_row = r["BaseItemTypesKey"]
        if base_row is None or base_row < 0:
            continue
        base_name = base[base_row]["Name"] or ""
        vaal = bool(r["IsVaalVariant"])
        exp_id = exp_types[r["ItemExperienceType"]]["Id"] if r["ItemExperienceType"] is not None and 0 <= r["ItemExperienceType"] < len(exp_types) else ""
        upgrade = (r["RegularVariant"] if r["RegularVariant"] is not None else -1) >= 0
        awakened = upgrade and exp_id.startswith("GemProgressionPlus")
        row_creatable = not base_name.startswith("[") and not base_name.startswith("WIP") and not awakened
        variants = []
        for i, v in enumerate(jl(r["GemVariants"])):
            eff = effects[v]["GrantedEffect"]; eff2 = effects[v]["GrantedEffect2"]
            effect = eff if eff is not None else -1
            effect2 = eff2 if eff2 is not None else -1
            name = base_name if i == 0 else (effects[v]["Name"] or "")
            creatable = row_creatable and not name.startswith("[DNT]")
            if vaal and effect2 >= 0:
                creatable = creatable and (effect2 in regular)
                if i > 0 and effect2 in regular:
                    name = "Vaal " + regular[effect2]
            variants.append({"index": i, "name": name, "effect": effect, "effect2": effect2,
                             "creatable": creatable, "gem_effect_row": v,
                             "gem_tags": jl(effects[v]["GemTags"])})
        if base_row not in gems:
            gems[base_row] = {
                "sg_row": r["_row"], "base_row": base_row, "base_id": base[base_row]["Id"],
                "base_name": base_name, "is_support": bool(r["IsSupport"]), "variants": variants,
                "is_vaal": vaal, "exp_id": exp_id, "regular_variant": r["RegularVariant"],
                "vaal_base": r["VaalVariant_BaseItemTypesKey"],
            }
    return gems


def is_rgp(g, v):
    text = (g["base_id"] + " " + g["base_name"] + " " + v["name"]).lower()
    return any(x in text for x in ("royale", "graft", "playtest"))


def standard_sources(t, gems):
    """The source-union used by the baseline audit (quest rewards, vendor_gems,
    character starting gems, drop-only exceptionals, Indexable* and linked Vaal)."""
    base = t["BaseItemTypes"]
    qf = [x["Id"] for x in t["QuestFlags"]]
    valid_offers = {r["_row"] for r in t["QuestRewardOffers"]
                    if r["QuestFlag"] is None or (0 <= r["QuestFlag"] < len(qf) and qf[r["QuestFlag"]] != "NEVER_SET")}
    reward_base = {r["Reward"] for r in t["QuestRewards"]
                   if r["RewardOffer"] in valid_offers and r["__col16"] in (None, 0, 1) and r["Reward"] is not None}
    base_by_id = {b["Id"]: b for b in base}
    vendor_bases = set()
    for r in t["vendor_gems"]:
        bid = r["Base"]
        if bid and "royale" not in bid.lower():
            b = base_by_id.get(bid)
            if b and not (b["Name"] or "").startswith(("Vaal ", "Awakened ")) and b["_row"] in gems:
                vendor_bases.add(b["_row"])
    start_bases = set()
    for c in t["Characters"]:
        for col in ("StartSkillGem", "StartSupportGem"):
            row = c[col]
            if row is not None and 0 <= row < len(t["SkillGems"]):
                start_bases.add(t["SkillGems"][row]["BaseItemTypesKey"])
    idx_bases = set()
    for r in t["IndexableSkillGems"]:
        for col in ("SkillGem1", "SkillGem2"):
            for sgr in jl(r[col]):
                if 0 <= sgr < len(t["SkillGems"]):
                    idx_bases.add(t["SkillGems"][sgr]["BaseItemTypesKey"])
    isg_bases = set()
    for r in t["IndexableSupportGems"]:
        sgr = r["SupportGem"]
        if sgr is not None and 0 <= sgr < len(t["SkillGems"]):
            isg_bases.add(t["SkillGems"][sgr]["BaseItemTypesKey"])
    drop_only = {b["_row"] for b in base if b["Name"] in ("Empower Support", "Enhance Support", "Enlighten Support", "Portal")}
    pool = reward_base | vendor_bases | start_bases | idx_bases | isg_bases | drop_only
    vaal_linked = set()
    for r in t["SkillGems"]:
        if (not r["IsVaalVariant"] and r["VaalVariant_BaseItemTypesKey"] is not None
                and r["BaseItemTypesKey"] in pool):
            vaal_linked.add(r["VaalVariant_BaseItemTypesKey"])
    return pool | vaal_linked, {
        "reward": reward_base, "vendor": vendor_bases, "start": start_bases,
        "indexable_skill": idx_bases, "indexable_support": isg_bases,
        "drop_only": drop_only, "vaal_linked": vaal_linked,
    }


def statset_stats(t, pl_by_set, sid):
    if sid is None:
        return set()
    ss = t["GrantedEffectStatSets"][sid]
    out = set(jl(ss["ImplicitStats"])) | set(jl(ss["ConstantStats"]))
    for lvl in pl_by_set.get(sid, []):
        out.update(jl(lvl["AdditionalStats"]))
        out.update(jl(lvl["FloatStats"]))
    return out


def effect_stats(t, pl_by_set, effect, quality_by_effect=None):
    if effect is None or effect < 0:
        return set()
    r = t["GrantedEffects"][effect]
    out = statset_stats(t, pl_by_set, r["StatSet1"])
    for extra in jl(r["StatSet2"]):
        if isinstance(extra, int):
            out |= statset_stats(t, pl_by_set, extra)
    if quality_by_effect is not None:
        out |= quality_by_effect.get(effect, set())
    return out


def sanitize_lines(lines):
    """Return per-line source text with comments and SetStats(...) write arguments blanked.

    Handles block comments, regular/verbatim/raw multiline strings and char literals so a
    quoted stat name or Stat.* inside a comment or SetStats write payload is not counted as a
    reader. Non-comment string content is kept so Stat.Of("name") lookups still match.
    """
    result = []
    in_block = False
    verbatim = False
    raw_delim = 0
    regular = False
    set_stats_depth = 0
    for line in lines:
        out = []
        i = 0
        n = len(line)
        while i < n:
            c = line[i]
            suppress = set_stats_depth > 0
            if in_block:
                if c == '*' and i + 1 < n and line[i + 1] == '/':
                    out.extend('  '); i += 2; in_block = False
                else:
                    out.append(' '); i += 1
                continue
            if raw_delim:
                if c == '"':
                    j = i
                    while j < n and line[j] == '"':
                        j += 1
                    run = j - i
                    out.extend((' ' * run) if suppress else line[i:j])
                    if run >= raw_delim:
                        raw_delim = 0
                    i = j
                    continue
                out.append(' ' if suppress else c); i += 1
                continue
            if verbatim:
                if c == '"':
                    if i + 1 < n and line[i + 1] == '"':
                        out.extend('  ' if suppress else '""'); i += 2; continue
                    out.append(' ' if suppress else c); i += 1; verbatim = False; continue
                out.append(' ' if suppress else c); i += 1
                continue
            if regular:
                if c == '\\' and i + 1 < n:
                    out.extend('  ' if suppress else line[i:i + 2]); i += 2; continue
                if c == '"':
                    out.append(' ' if suppress else c); i += 1; regular = False; continue
                out.append(' ' if suppress else c); i += 1
                continue
            if c == '/' and i + 1 < n and line[i + 1] == '/':
                out.extend(' ' * (n - i)); i = n
                break
            if c == '/' and i + 1 < n and line[i + 1] == '*':
                out.extend('  '); i += 2; in_block = True; continue
            if c == '"':
                j = i
                while j < n and line[j] == '"':
                    j += 1
                run = j - i
                if run >= 3:
                    out.extend((' ' * run) if suppress else line[i:j])
                    raw_delim = run; i = j; continue
                if run == 2:
                    out.extend(('  ') if suppress else '""')
                    i = j; continue
                prev = line[i - 1] if i > 0 else ''
                prev2 = line[i - 2] if i > 1 else ''
                is_verbatim = prev == '@' or (prev == '$' and prev2 == '@')
                out.append(' ' if suppress else c); i += 1
                if is_verbatim:
                    verbatim = True
                else:
                    regular = True
                continue
            if c == "'":
                out.append(' ' if suppress else c); i += 1
                while i < n:
                    ch = line[i]
                    if ch == '\\' and i + 1 < n:
                        out.extend('  ' if suppress else line[i:i + 2]); i += 2; continue
                    out.append(' ' if suppress else ch); i += 1
                    if ch == "'":
                        break
                continue
            if not suppress and c == 'S' and line.startswith("SetStats", i):
                before_ok = i == 0 or not (line[i - 1].isalnum() or line[i - 1] == '_')
                end = i + len("SetStats")
                after_ok = end >= n or not (line[end].isalnum() or line[end] == '_')
                if before_ok and after_ok:
                    j = end
                    while j < n and line[j] in " \t":
                        j += 1
                    if j < n and line[j] == '(':
                        out.extend(' ' * (j + 1 - i))
                        i = j + 1
                        set_stats_depth = 1
                        continue
            if suppress:
                if c == '(':
                    set_stats_depth += 1
                elif c == ')':
                    set_stats_depth -= 1
                out.append(' ')
                i += 1
                continue
            out.append(c); i += 1
        if regular:
            regular = False
        if len(out) < n:
            out.extend(' ' * (n - len(out)))
        result.append(''.join(out[:n]))
    return result


def scan_consumers(t):
    stat_g = (ROOT / "src/GameServer.Gateway/Data/Stat.g.cs").read_text(encoding="utf-8-sig")
    name_to_const = {}
    const_to_name = {}
    for m in re.finditer(r"public const uint (\w+)\s*=\s*\d+; // (.+)", stat_g):
        const, name = m.group(1), m.group(2).strip()
        name_to_const[name] = const
        const_to_name[const] = name
    stat_names = set(name_to_const)
    const_re = re.compile(r"\bStat\.([A-Za-z_][A-Za-z0-9_]*)")
    quoted_re = re.compile(r'"([a-zA-Z0-9_%+\-]+)"')
    files = []
    for d in ("Modules", "src"):
        for p in (ROOT / d).rglob("*.cs"):
            if any(part in ("bin", "obj") for part in p.parts) or p.name == "Stat.g.cs":
                continue
            files.append(p)
    files.sort()
    const_hits = defaultdict(list)
    raw_hits = defaultdict(list)
    file_lines = {}
    method_decls = {}

    def symbol(rel, line_no):
        if rel not in method_decls:
            decls = []
            for idx, text in enumerate(file_lines[rel], 1):
                m = METHOD_RE.match(text)
                if m:
                    decls.append((idx, m.group("name") or m.group("ctor")))
            method_decls[rel] = decls
        decls = method_decls[rel]
        pos = bisect.bisect_right(decls, (line_no, "\uffff")) - 1
        return decls[pos][1] if pos >= 0 else ""

    def write_target(code, start, end):
        """True when this occurrence is an assignment target rather than a value read."""
        before = code[:start].rstrip()
        after = code[end:]
        if before.endswith("[") and re.match(r"\s*\]\s*=(?![=>])", after):
            return True
        return re.match(r"\s*=(?![=>])", after) is not None

    for p in files:
        rel = str(p.relative_to(ROOT)).replace("\\", "/")
        lines = p.read_text(encoding="utf-8", errors="ignore").splitlines()
        file_lines[rel] = lines
        code_lines = sanitize_lines(lines)
        # StatConditions is a name-alias lookup table, not a reader of the stats it maps.
        name_table = rel.endswith("Item/StatConditions.cs")
        for ln, code in enumerate(code_lines, 1):
            if not code.strip():
                continue
            sym = symbol(rel, ln)
            for m in const_re.finditer(code):
                c = m.group(1)
                if c not in const_to_name or name_table:
                    continue
                if write_target(code, m.start(), m.end()):
                    continue
                const_hits[c].append((rel, ln, sym))
            for m in quoted_re.finditer(code):
                name = m.group(1)
                if name not in stat_names or name_table:
                    continue
                if write_target(code, m.start(), m.end()):
                    continue
                raw_hits[name].append((rel, ln, sym))
    return name_to_const, const_hits, raw_hits


# --- GemSupports.Mathes / CompatibleTypes / WeaponIdentity.Allows mirror ---
def matches(expression, types, empty):
    if not expression:
        return empty
    stack = []
    for token in expression:
        if token == 74:  # NOT
            if len(stack) < 1:
                return False
            stack.append(not stack.pop())
        elif token in (72, 73):  # OR / AND
            if len(stack) < 2:
                return False
            right = stack.pop(); left = stack.pop()
            stack.append((left or right) if token == 72 else (left and right))
        else:
            stack.append(token in types)
    return any(stack)


def weapon_allows(allowed, actual_class):
    return not allowed or (actual_class is not None and actual_class in allowed)


def compatible(support, types, minion_types, weapon=None):
    allowed = support["allowed"]; excluded = support["excluded"]
    ok = (matches(allowed, types, True)
          or (not support["ignore_minions"] and len(minion_types) > 0 and matches(allowed, minion_types, False)))
    ok = ok and not matches(excluded, types, False)
    return ok and weapon_allows(support["weapons"], weapon)


def main():
    parser = argparse.ArgumentParser(description="Support coverage audit (LocalExile Workstream 1)")
    parser.add_argument("--json", help="write full stat ledger and summary JSON here")
    parser.add_argument("--matrix-out", help="write active-effect -> compatible-support matrix JSON here")
    args = parser.parse_args()

    if not DB.exists():
        sys.exit(f"missing {DB}; start the servers once with scripts/dev/live.ps1 (which builds it)")
    conn = sqlite3.connect(DB.as_uri() + "?mode=ro", uri=True)
    conn.row_factory = sqlite3.Row
    t = read_tables(conn)
    pl_by_set = defaultdict(list)
    for r in conn.execute("SELECT * FROM GrantedEffectStatSetsPerLevel ORDER BY StatSet, GemLevel"):
        d = dict(r); pl_by_set[d["StatSet"]].append(d)
    quality_by_effect = defaultdict(set)
    for r in t["GrantedEffectQualityStats"]:
        ge = r["GrantedEffectsKey"]
        require(ge is not None and 0 <= ge < len(t["GrantedEffects"]),
            f"quality stats reference GrantedEffects {ge} out of range")
        for s in jl(r["StatsKeys"]):
            require(0 <= s < len(t["Stats"]), f"quality stat row {s} on effect {ge} out of range")
            quality_by_effect[ge].add(s)
    gems = build_catalog(t)
    active_rows = {k: v for k, v in gems.items() if not v["is_support"]}
    support_rows = {k: v for k, v in gems.items() if v["is_support"]}

    std_bases, sources = standard_sources(t, gems)

    # Active standard pool + baseline assertions
    all_active_creatable = [(g, v) for g in active_rows.values() for v in g["variants"] if v["creatable"]]
    std_active = [(g, v) for g in active_rows.values() for v in g["variants"]
                  if v["creatable"] and not is_rgp(g, v) and g["base_row"] in std_bases]
    active_effect_ids = set()
    for g, v in std_active:
        for x in (v["effect"], v["effect2"]):
            if x is not None and x >= 0 and not t["GrantedEffects"][x]["IsSupport"]:
                active_effect_ids.add(x)
    require(len(all_active_creatable) == 789,
        f"standard active creatable variants changed: expected 789, got {len(all_active_creatable)}")
    active_rows_count = len({g["sg_row"] for g, v in std_active})
    require(len(std_active) == 607 and active_rows_count == 342,
        f"standard active pool changed: expected 607 variants / 342 SkillGems rows, got {len(std_active)} / {active_rows_count}")
    require(len(active_effect_ids) == 561,
        f"standard active GrantedEffects changed: expected 561, got {len(active_effect_ids)}")

    # Support standard pool
    all_support_creatable = [(g, v) for g in support_rows.values() for v in g["variants"] if v["creatable"]]
    support_nrgp = [(g, v) for g, v in all_support_creatable if not is_rgp(g, v)]
    EXCLUDED_SUPPORT_IDS = {
        "Metadata/Items/Gems/SupportGemItemQuantity": "legacy removed gem (absent from obtainability sources)",
        "Metadata/Items/Gems/SupportGemSplit": "legacy removed gem (absent from obtainability sources)",
        "Metadata/Items/Gems/SupportGemVaalSoulHarvesting": "legacy/unobtainable row (absent from obtainability sources and code)",
        "Metadata/Items/Gems/SupportGemTemporaryForTutorial": "tutorial placeholder support",
    }
    std_support = [(g, v) for g, v in support_nrgp if g["base_id"] not in EXCLUDED_SUPPORT_IDS]
    require(len(all_support_creatable) == 275,
        f"standard support creatable variants changed: expected 275, got {len(all_support_creatable)}")
    require(len(support_nrgp) == 235,
        f"non-Royale/Playtest/Graft supports changed: expected 235, got {len(support_nrgp)}")
    require(len(std_support) == 231,
        f"standard support pool changed: expected 231, got {len(std_support)}")

    # Effect tiers
    effect_roles = defaultdict(set)
    standard_effects = set()
    standard_support_effects = set()
    for g, v in std_support:
        for e, role in ((v["effect"], "support_gem"), (v["effect2"], "support_gem_secondary")):
            if e is not None and e >= 0:
                effect_roles[e].add(role)
                if t["GrantedEffects"][e]["IsSupport"]:
                    effect_roles[e].add("support")
                    standard_support_effects.add(e)
                else:
                    effect_roles[e].add("companion_active")
                standard_effects.add(e)
    meta_effects = set()
    for g, v in std_active:
        e2 = v["effect2"]
        if e2 is not None and e2 >= 0 and t["GrantedEffects"][e2]["IsSupport"]:
            meta_effects.add(e2)
    for e in meta_effects:
        effect_roles[e].add("meta_support")
    gepl_support = {}
    for r in t["GrantedEffectsPerLevel"]:
        ge = r["GrantedEffect"]
        if ge is not None and 0 <= ge < len(t["GrantedEffects"]) and t["GrantedEffects"][ge]["IsSupport"]:
            gepl_support[r["_row"]] = ge
    item_support_effects = set()
    for m in t["Mods"]:
        for k in jl(m["GrantedEffectsPerLevelKeys"]):
            if k in gepl_support:
                item_support_effects.add(gepl_support[k])
    for e in item_support_effects:
        effect_roles[e].add("item_granted_support")

    # Stats and consumer scan
    name_to_const, const_hits, raw_hits = scan_consumers(t)
    base_stats_by_effect = {e: effect_stats(t, pl_by_set, e) for e in effect_roles}
    base_stat_rows = set().union(*base_stats_by_effect.values()) if base_stats_by_effect else set()
    quality_stat_rows = set().union(*(quality_by_effect.get(e, set()) for e in effect_roles)) if effect_roles else set()
    quality_only_stat_rows = quality_stat_rows - base_stat_rows
    stat_to_effects = defaultdict(set)
    for e, roles in effect_roles.items():
        for s in effect_stats(t, pl_by_set, e, quality_by_effect):
            stat_to_effects[s].add(e)
    all_stats = sorted(stat_to_effects)
    for e in effect_roles:
        for s in quality_by_effect.get(e, ()):
            require(e in stat_to_effects[s], f"quality stat {s} omitted from ledger for {t['GrantedEffects'][e]['Id']}")
    require(len(base_stat_rows) == 753, f"base support stat ledger changed: expected 753, got {len(base_stat_rows)}")
    require(len(all_stats) == 812, f"support stat ledger changed: expected 812, got {len(all_stats)}")
    ledger = []
    group_counts = Counter()
    status_counts = Counter()
    tier_counts = Counter()
    for s in all_stats:
        name = t["Stats"][s]["Id"] if s < len(t["Stats"]) else ""
        const = name_to_const.get(name)
        hits = list(const_hits.get(const, []) if const else []) + list(raw_hits.get(name, []))
        # dedupe preserving deterministic order
        seen = set(); uniq_hits = []
        for h in hits:
            key = (h[0], h[1])
            if key not in seen:
                seen.add(key); uniq_hits.append(h)
        uniq_hits.sort()
        dynamic = DYNAMIC_CONSUMERS.get(name)
        if dynamic:
            uniq_hits.insert(0, (dynamic[0], 0, dynamic[1]))
        roles = sorted({r for e in stat_to_effects[s] for r in effect_roles[e]})
        record = {
            "stat_row": s, "stat_id": name, "constant": const,
            "effect_ids": sorted(t["GrantedEffects"][e]["Id"] for e in stat_to_effects[s]),
            "roles": roles,
            "quality_only": s in quality_only_stat_rows,
        }
        if uniq_hits:
            files = sorted({h[0] for h in uniq_hits})
            symbols = sorted({h[2] for h in uniq_hits if h[2]})
            record.update(status="consumed", consumer_files=files[:8], consumer_symbols=symbols[:8],
                          consumer_hits=[f"{f}:{ln}:{sym}" for f, ln, sym in uniq_hits[:8]])
            status_counts["consumed"] += 1
        elif name in NON_BEHAVIOURAL:
            kind, reason = NON_BEHAVIOURAL[name]
            record.update(status=kind, reason=reason)
            status_counts[kind] += 1
        else:
            subsystem, note = BEHAVIOURAL_GAPS.get(name, ("unclassified", "no consumer found"))
            record.update(status="gap", subsystem=subsystem, reason=note)
            status_counts["gap"] += 1
            group_counts[subsystem] += 1
        for role in roles:
            tier_counts[role] += 1
        ledger.append(record)
    require(status_counts["gap"] == sum(group_counts.values()),
        f"gap count mismatch: status_counts={status_counts['gap']} groups={sum(group_counts.values())}")
    require(sum(status_counts.values()) == len(ledger),
        f"ledger classification mismatch: classified={sum(status_counts.values())} ledger={len(ledger)}")
    tier_stats = {}
    for tier_name, tier_effects in (
        ("standard_support_gems", standard_effects),
        ("standard_support_effects", standard_support_effects),
        ("meta_support_effects", meta_effects),
        ("item_granted_support_effects", item_support_effects),
    ):
        ids = set()
        for e in tier_effects:
            ids |= effect_stats(t, pl_by_set, e, quality_by_effect)
        tier_stats[tier_name] = len(ids)

    # Compatibility matrix (standard active GrantedEffects x support effects)
    active_skills = t["ActiveSkills"]
    active_types = {}
    for e in active_effect_ids:
        ge = t["GrantedEffects"][e]
        ask = active_skills[ge["ActiveSkill"]] if ge["ActiveSkill"] is not None and ge["ActiveSkill"] < len(active_skills) else None
        active_types[e] = (
            set(jl(ask["ActiveSkillTypes"])) if ask else set(),
            set(jl(ask["MinionActiveSkillTypes"])) if ask else set(),
            ask["Id"] if ask else "",
        )
    def support_record(e):
        ge = t["GrantedEffects"][e]
        return {
            "allowed": jl(ge["AllowedActiveSkillTypes"]),
            "excluded": jl(ge["ExcludedActiveSkillTypes"]),
            "added": jl(ge["AddedActiveSkillTypes"]),
            "ignore_minions": bool(ge["IgnoreMinionTypes"]),
            "weapons": jl(ge["SupportWeaponRestrictions"]),
        }
    def compatibility_summary(effects, label):
        records = {e: support_record(e) for e in effects}
        pairs = 0
        per_support = {}
        per_active = {}
        for e in sorted(effects):
            sup = records[e]; count = 0
            for a in sorted(active_effect_ids):
                types, minion_types, _ = active_types[a]
                if compatible(sup, types, minion_types, None):
                    count += 1
            per_support[t["GrantedEffects"][e]["Id"]] = count
            pairs += count
        for a in sorted(active_effect_ids):
            types, minion_types, _ = active_types[a]
            per_active[t["GrantedEffects"][a]["Id"]] = sum(
                1 for e in effects if compatible(records[e], types, minion_types, None))
        return {
            "category": label,
            "supports": len(effects),
            "active_effects": len(active_effect_ids),
            "compatible_pairs": pairs,
            "supports_with_zero_actives": sorted(k for k, v in per_support.items() if v == 0),
            "active_effects_with_zero_supports": sorted(k for k, v in per_active.items() if v == 0),
            "per_support": per_support,
            "per_active": per_active,
        }
    matrix_standard = compatibility_summary(standard_support_effects, "standard_support_effects")
    matrix_meta = compatibility_summary(meta_effects, "meta_support_effects")
    matrix_item = compatibility_summary(item_support_effects, "item_granted_support_effects")
    weapon_restricted = sorted(
        (t["GrantedEffects"][e]["Id"], jl(t["GrantedEffects"][e]["SupportWeaponRestrictions"]))
        for e in standard_support_effects if jl(t["GrantedEffects"][e]["SupportWeaponRestrictions"])
    )

    # Output
    print("Support coverage audit (LocalExile Workstream 1)")
    print(f"client.db: {DB}")
    print(f"Standard active pool: {len(std_active)} variants / {len({g['sg_row'] for g, v in std_active})} SkillGems rows / {len(active_effect_ids)} unique active GrantedEffects (from {len(all_active_creatable)} creatable active variants)")
    print(f"Standard support pool: {len(std_support)} variants / {len(standard_effects)} GrantedEffects (from {len(all_support_creatable)} creatable support variants; {len(support_nrgp)} non-Royale/Playtest/Graft; excluded {len(EXCLUDED_SUPPORT_IDS)} legacy/tutorial/placeholder rows)")
    print(f"  Meta support effects: {len(meta_effects)}; item-granted support effects: {len(item_support_effects)}")
    print(f"  Standard support effects: {len(standard_support_effects)}; companion active effects: {len([e for e, r in effect_roles.items() if 'companion_active' in r])}")
    audited_effects = {e for s in stat_to_effects for e in stat_to_effects[s]}
    quality_effects = sum(1 for e in effect_roles if quality_by_effect.get(e))
    print(f"Stats audited: {len(ledger)} unique stat rows across {len(audited_effects)} effects")
    print(f"Quality stats: {len(quality_stat_rows)} unique rows on {quality_effects} audited effects; "
          f"{len(quality_only_stat_rows)} not in any base stat set")
    print("Unique stat rows by tier: " + ", ".join(f"{k}={v}" for k, v in sorted(tier_stats.items())))
    print("Stat classification: " + ", ".join(f"{k}={v}" for k, v in sorted(status_counts.items())))
    print("Unconsumed behavioural gaps by subsystem: " + ", ".join(f"{k}={v}" for k, v in sorted(group_counts.items())))
    print("\nBehavioural gaps:")
    for rec in ledger:
        if rec["status"] == "gap":
            print(f"  [{rec['stat_row']}] {rec['stat_id']} ({rec['subsystem']}): {rec['reason']} | effects={','.join(rec['effect_ids'][:4])}")
    print("\nCompatibility matrix (weapon restriction checked with weapon=None; restricted supports listed separately):")
    for m in (matrix_standard, matrix_meta, matrix_item):
        print(f"  {m['category']}: {m['supports']} supports x {m['active_effects']} active effects = {m['compatible_pairs']} pairs; "
              f"zero-active supports={len(m['supports_with_zero_actives'])}; zero-support actives={len(m['active_effects_with_zero_supports'])}")
    print(f"  Weapon-restricted standard supports: {len(weapon_restricted)}")
    for eid, w in weapon_restricted:
        print(f"    {eid}: classes={w}")

    if args.json:
        out = {
            "counts": {
                "active_creatable_variants": len(all_active_creatable),
                "standard_active_variants": len(std_active),
                "standard_active_rows": len({g["sg_row"] for g, v in std_active}),
                "standard_active_effects": len(active_effect_ids),
                "support_creatable_variants": len(all_support_creatable),
                "standard_support_variants": len(std_support),
                "standard_support_effects": len(standard_support_effects),
                "meta_support_effects": len(meta_effects),
                "item_granted_support_effects": len(item_support_effects),
                "unique_support_stats": len(ledger),
                "quality_stat_rows": len(quality_stat_rows),
                "quality_only_stat_rows": len(quality_only_stat_rows),
                "audited_effects": len(audited_effects),
                "effects_with_quality_stats": quality_effects,
                "tier_unique_stats": tier_stats,
                "status_counts": dict(sorted(status_counts.items())),
                "gap_groups": dict(sorted(group_counts.items())),
            },
            "standard_support_sources": {
                "indexable_support_rows": len({g["base_row"] for g, v in std_support if g["base_row"] in sources["indexable_support"]}),
                "excluded_legacy_placeholder": EXCLUDED_SUPPORT_IDS,
            },
            "behavioural_gaps": [r for r in ledger if r["status"] == "gap"],
            "non_behavioural": [r for r in ledger if r["status"] in ("display", "compatibility", "pvp_metadata")],
            "stats": ledger,
            "compatibility_summary": [matrix_standard, matrix_meta, matrix_item],
            "weapon_restricted_supports": weapon_restricted,
        }
        Path(args.json).write_text(json.dumps(out, indent=1, sort_keys=True), encoding="utf-8")
        print(f"\nWrote JSON ledger: {args.json}")
    if args.matrix_out:
        # full per-active-effect compatible support EffectIds for each support tier
        out_map = {}
        for label, effects in (
            ("standard_support_effects", standard_support_effects),
            ("meta_support_effects", meta_effects),
            ("item_granted_support_effects", item_support_effects),
        ):
            records = {e: support_record(e) for e in effects}
            mapping = defaultdict(list)
            for a in sorted(active_effect_ids):
                types, minion_types, _ = active_types[a]
                aid = t["GrantedEffects"][a]["Id"]
                for e in sorted(effects):
                    if compatible(records[e], types, minion_types, None):
                        mapping[aid].append(t["GrantedEffects"][e]["Id"])
            out_map[label] = dict(sorted(mapping.items()))
        Path(args.matrix_out).write_text(json.dumps(out_map, indent=1, sort_keys=True), encoding="utf-8")
        print(f"Wrote compatibility matrix: {args.matrix_out}")


if __name__ == "__main__":
    main()
