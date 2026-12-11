# Phase 4: re-measures the monster contact and release offsets this phase used.
#
# Reads the server's client.db (the client tables) and recomputes, for two named monsters, what the server's timing
# classes compute (the melee clock through AnimationEventClock, the release through the linear fraction) next to what the
# client's own rule says (the contact event mapped through the track's rate).
#
# The client's rule, as read in the 3.29.3c client:
#   * the action's duration is the variety's AttackSpeed (a swing) or the skill's cast time (a spell);
#   * the clip's contact event is the keyframe;
#   * the keyframe's wall-clock time is the clip's event time mapped through the track's rate, which is
#     linear when the action fits the clip's budget, and split at the clip's slow_begin/slow_end span otherwise
#     (the span at up to eight times its share, the rest at the rate that fills the remaining time, or at rate 1.0
#     when the actor's slow_animations_go_to_idle byte is set).
#
# usage: python probe_monster_clocks.py
import json
import os
import sqlite3

CLIENT_DB = r"F:\local exile\data\client.db"

MONSTERS = [
    "Metadata/Monsters/LeagueBlight/Generic/SandSpitter",
    "Metadata/Monsters/LeagueHarvest/Blue/HarvestSandspitterT1",
]


def clock(length_ms, event_ms, period_seconds, slow_go_to_idle, slow_begin_ms=None, slow_end_ms=None, budget_seconds=None):
    """The server's AnimationEventClock, transcribed from src/GameServer.Gateway/Combat/AnimationEventClock.cs."""
    if length_ms <= 0 or period_seconds <= 0:
        return None
    length = length_ms / 1000.0
    at = max(0.0, min(event_ms, length_ms)) / 1000.0
    clamped = bool(slow_go_to_idle) and period_seconds > length
    if slow_begin_ms is None and slow_end_ms is None:
        return at if clamped else at * period_seconds / length
    if slow_begin_ms is None or slow_end_ms is None:
        return None
    budget = budget_seconds if budget_seconds is not None else length
    if period_seconds <= budget:
        return at * period_seconds / length
    begin = slow_begin_ms / 1000.0
    span = (slow_end_ms - slow_begin_ms) / 1000.0
    budgeted_span = budget * span / length
    played_span = min(8 * budgeted_span, period_seconds - budget + budgeted_span)
    inside = max(0.0, min(at - begin, span))
    outside = at - inside
    tail = outside if clamped else (outside * (period_seconds - played_span) / (length - span) if length > span else 0)
    return inside * played_span / span + tail


def main():
    db = sqlite3.connect(f"file:{CLIENT_DB}?mode=ro", uri=True)
    q = lambda s, *a: db.execute(s, a).fetchall()
    out = []
    for variety in MONSTERS:
        row = q("select _row, AttackSpeed, MonsterTypesKey from MonsterVarieties where Id=?", variety)[0]
        type_flag = q("select actor_slow_animations_go_to_idle from object_types where _row=?", row[2])[0][0]
        effects = json.loads(q("select GrantedEffectsKeys from MonsterVarieties where Id=?", variety)[0][0] or "[]")
        profile = q("select profile from monster_contacts where variety=?", variety)[0][0]
        report = {
            "variety": variety,
            "attack_speed_ms": row[1],
            "actor_slow_animations_go_to_idle": type_flag,
            "skills": [],
            "melee_pool": [],
            "spell_projectile_pool": [],
        }
        for effect in effects:
            ge = q("select Id, CastTime, ActiveSkill, Animation from GrantedEffects where _row=?", effect)[0]
            report["skills"].append({"effect": effect, "id": ge[0], "cast_time_ms": ge[1], "granted_animation_row": ge[3]})
        for pool, key in (("Melee", "melee_pool"), ("SpellProjectile", "spell_projectile_pool")):
            for clip in q("select ord, animation, length, contact from monster_contact_clips where profile=? and pool=? order by ord",
                          profile, pool):
                events = {r[0]: r[1] for r in q(
                    "select e.name, e.ms from monster_contact_clip_events e join monster_contact_clips c on c._row=e.clip "
                    "where c.profile=? and c.pool=? and c.animation=? ", profile, pool, clip[1])}
                report[key].append({
                    "animation": clip[1], "length_ms": clip[2], "contact_ms": clip[3],
                    "slow_begin_ms": events.get("slow_begin"), "slow_end_ms": events.get("slow_end"),
                })
        # the melee clock corpus (the variety's own .ao chain) and the melee action's duration
        clocks = q("select m.ord, m.animation, m.length, m.contact, m.clock, m.slow_begin, m.slow_end, m.budget "
                   "from monster_melee_clocks m join monster_contacts c on c._row=m.monster where c.variety=? order by m.ord",
                   variety)
        melee_seconds = row[1] / 1000.0
        report["melee_action_seconds"] = melee_seconds
        report["melee_clock"] = [
            {"animation": c[1], "length_ms": c[2], "contact_ms": c[3], "clock": c[4],
             "slow_begin_ms": c[5], "slow_end_ms": c[6], "budget_s": c[7],
             "server_contact_s": clock(c[2], c[3], melee_seconds, type_flag, c[5], c[6], c[7]),
             "linear_contact_s": (c[3] / c[2] * melee_seconds) if c[2] else None}
            for c in clocks]
        out.append(report)
    print(json.dumps(out, indent=2, ensure_ascii=False))


if __name__ == "__main__":
    main()
