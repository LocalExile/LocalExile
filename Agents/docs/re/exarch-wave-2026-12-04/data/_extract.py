"""Extract every animation clip + timeline for The Searing Exarch and his minions.

Source: F:\\local exile\\data\\client.db  (1000 decoded 3.29.3c tables)
Evidence class for everything written here: read-in-build (a row), except where a
field is recomputed arithmetically and is marked derived.

Usage: python _extract.py
Writes exarch-clips.json next to this script.
"""
import json
import os
import sqlite3

DB = r'F:\local exile\data\client.db'
OUT = os.path.join(os.path.dirname(os.path.abspath(__file__)), 'exarch-clips.json')

c = sqlite3.connect(DB)
c.row_factory = sqlite3.Row


def rows(sql, args=()):
    return [dict(r) for r in c.execute(sql, args)]


def ms_to_s(ms):
    """Arithmetic conversion only - the row stores integer milliseconds."""
    return None if ms is None else round(ms / 1000.0, 3)


# ---------------------------------------------------------------- targets
# The Exarch proper, plus every Cleansing* minion row in MonsterVarieties.
VARIETY_LIKE = [
    'Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingBoss',
    'Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingBossGauntlet',
    'Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingFodder1___',
    'Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingFodder1Spectre',
    'Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingFodder2',
    'Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingFodder2Spectre',
    'Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingFodder2Uber',
    'Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingFodder3',
    'Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingFodder3Spectre',
    'Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingFodder4',
    'Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingFodder4Spectre',
    'Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingPhantasm',
    'Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingPhantasmPossessionDemon',
    'Metadata/Monsters/AtlasInvaders/CleansingMonsters/ConsumePhantasmGroundDaemon',
]

# ---------------------------------------------------- Animation state table
# pool values in monster_contact_clips / monster_stance_clips are Animation.Id
anim_by_id = {}
for r in rows('select _row, Id, Mainhand_AnimationKey, Offhand_AnimationKey, Stat, __col8, __col10 from Animation'):
    if r['Id']:
        anim_by_id.setdefault(r['Id'], r)

out = {
    'source_db': DB,
    'build': '3.29.3c',
    'evidence_class': 'read-in-build (rows) unless a field is marked derived',
    'notes': {
        'directory_spelling': (
            'The real directory is Metadata/Monsters/AtlasInvaders/CleansingMonsters '
            '(CleansingMonsters). The brief said "CleaningMonsters" - that is a typo; '
            'no table contains it.'),
        'player_rigs_are_a_dead_end': (
            'animation_clips / animation_clip_events / animation_clip_contacts / '
            'animation_skill_clips / animation_default_attacks all hang off animation_rigs, '
            'which has only 7 rows - the 7 player character rigs. No monster .ao is decoded '
            'into them. The monster set is the monster_* family of tables.'),
    },
    'exarch': {},
}

# ---------------------------------------------------------------- per monster
for variety in VARIETY_LIKE:
    mv = rows('select _row, Id, Name, ACTFiles, AOFiles, Stance, MonsterTypesKey, '
              'GrantedEffectsKeys, ModelSizeMultiplier, MovementSpeed, BossHealthBar '
              'from MonsterVarieties where Id = ?', (variety,))
    if not mv:
        continue
    mv = mv[0]
    mc = rows('select _row, act, amd, ao, profile from monster_contacts where variety = ?', (variety,))

    entry = {
        'monster_variety_row': mv['_row'],
        'monster_variety': mv,
        'contacts_row': mc[0] if mc else None,
        'contact_clips': [],
        'stance_clips': [],
        'melee_clocks': [],
        'takehit': rows('select * from monster_takehit where variety = ?', (variety,)),
    }

    if mc:
        profile = mc[0]['profile']
        clips = rows('select _row, pool, ord, animation, budget, contact, "index", length, '
                     'position, weight from monster_contact_clips where profile = ? '
                     'order by pool, ord', (profile,))
        for cl in clips:
            ev = rows('select _row, ord, name, ms, position, args from '
                      'monster_contact_clip_events where clip = ? order by ord', (cl['_row'],))
            fr = rows('select _row, ord, ms, position from monster_contact_clip_frames '
                      'where clip = ? order by ord', (cl['_row'],))
            contacts = [e for e in ev if e['name'] == 'contact']
            entry['contact_clips'].append({
                '_row': cl['_row'],
                'pool': cl['pool'],
                'pool_resolves_to_animation_row': anim_by_id.get(cl['pool']),
                'animation': cl['animation'],
                'index': cl['index'],
                'length_ms': cl['length'],
                'length_s': ms_to_s(cl['length']),
                'length_s_derived': True,
                'contact_column_ms': cl['contact'],
                'contact_column_s': ms_to_s(cl['contact']),
                'budget': cl['budget'],
                'weight': cl['weight'],
                'position': cl['position'],
                'event_count': len(ev),
                'contact_event_count': len(contacts),
                'events': [{
                    '_row': e['_row'],
                    'ord': e['ord'],
                    'name': e['name'],
                    'ms': e['ms'],
                    's': ms_to_s(e['ms']),
                    'position': e['position'],
                    'args': e['args'],
                } for e in ev],
                'contact_times_s': [ms_to_s(x['ms']) for x in contacts],
                'frames': [{
                    '_row': f['_row'], 'ord': f['ord'], 'ms': f['ms'],
                    's': ms_to_s(f['ms']), 'position': f['position'],
                } for f in fr],
            })

    # stance clips (secondary stance .act)
    st = rows('select _row from monster_stances where act = ?', (mv['ACTFiles'].strip('[]"') if mv['ACTFiles'] else '',))
    if st:
        for s in st:
            for cl in rows('select _row, pool, ord, animation, contact, contacts, "index", '
                           'length from monster_stance_clips where stance_act = ? order by pool, ord',
                           (s['_row'],)):
                contacts = json.loads(cl['contacts']) if cl['contacts'] else []
                cl['contacts'] = contacts
                cl['contact_times_s'] = [ms_to_s(x) for x in contacts]
                cl['length_s'] = ms_to_s(cl['length'])
                cl['pool_resolves_to_animation_row'] = anim_by_id.get(cl['pool'])
                entry['stance_clips'].append(cl)

    entry['melee_clocks'] = rows(
        'select * from monster_melee_clocks where monster = ? order by ord',
        (mc[0]['_row'],)) if mc else []

    out['exarch' if 'CleansingBoss' in variety else 'minions_' + variety.rsplit('/', 1)[-1]] = entry

# ------------------------------------------------- granted effects -> clips
GE_IDS = [422, 8250, 8251, 10553, 12177, 12182, 12183, 4563, 7396, 7372,
          12178, 12179, 12180, 12181, 3628, 7397]
ge = []
for r in rows('select _row, Id, IsSupport, CastTime, ActiveSkill, Animation, SkillID, '
              'StatSet1, StatSet2 from GrantedEffects where _row in (%s)'
              % ','.join(map(str, GE_IDS))):
    if r['ActiveSkill']:
        s = rows('select _row, Id, DisplayedName, ActionType from ActiveSkills where _row = ?',
                 (r['ActiveSkill'],))
        if s:
            s = s[0]
            if s['ActionType']:
                at = rows('select _row, Id, HASH16 from ActionTypes where _row = ?', (s['ActionType'],))
                s['action_type'] = at[0] if at else None
            r['active_skill'] = s
    if r['Animation']:
        r['animation_state'] = rows(
            'select _row, Id from Animation where _row = ?', (r['Animation'],))
        r['animation_state'] = r['animation_state'][0] if r['animation_state'] else None
        # the clip this effect actually plays
        if r['animation_state']:
            r['clips_in_profile_2129'] = rows(
                'select _row, animation, "index", length, contact from monster_contact_clips '
                'where profile = 2129 and pool = ?', (r['animation_state']['Id'],))
    if r['CastTime'] is not None:
        r['CastTime_s_derived'] = ms_to_s(r['CastTime'])
    ge.append(r)
out['granted_effects'] = ge

# ------------------------------------- every Animation.Id vs profile 2129 pool
pools = set(x['pool'] for x in out['exarch']['contact_clips'])
out['animation_state_table'] = {
    'note': ('Animation table (179 rows) IS the animation state machine vocabulary: '
             'Animation.Id is exactly the string used as monster_contact_clips.pool. '
             'GrantedEffects.Animation is a ROW NUMBER into this table.'),
    'states_used_by_exarch': [
        {'animation_row': r['_row'], 'Id': r['Id'], 'has_clip_in_profile_2129': r['Id'] in pools}
        for r in (anim_by_id[k] for k in sorted(pools) if k in anim_by_id)
    ],
    'pools_with_no_Animation_row': sorted(p for p in pools if p not in anim_by_id),
}

os.makedirs(os.path.dirname(OUT), exist_ok=True)
with open(OUT, 'w', encoding='utf-8') as f:
    json.dump(out, f, indent=1, ensure_ascii=False)
print('wrote', OUT, os.path.getsize(OUT), 'bytes')
print('boss contact clips:', len(out['exarch']['contact_clips']))
print('boss stance clips:', len(out['exarch']['stance_clips']))
print('minion entries:', [k for k in out if k.startswith('minions_')])
