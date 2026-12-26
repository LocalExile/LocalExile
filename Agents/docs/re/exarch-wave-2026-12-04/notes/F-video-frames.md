# F — Video frames: The Searing Exarch skill visuals and version differences

Sampled 2026-12-22 from two Bilibili videos registered in `scripts/dev/boss-skill-references.json` (YouTube embeds
are not reachable directly on this machine):

> **Terminology**: **The Maven** is the purple-beam helper during the Rolling Meteor phase (`CleansingBossMavenZap`,
> `maven_projectiles_to_destroy`). She is not the boss (The Searing Exarch) and not the Eater of Worlds. Her model
> position ("off-arena" vs "above / blocking the view") is not established; it is visual only.

| key | bvid | title | published | length | download | file |
|---|---|---|---|---|---|---|
| `exarch-skill-guide` | BV1iF411J7JC | 流放之路焚界者打法攻略 | 2022-02-06 | 202 s | 480p `avc1` (852×480) | `_research/exarch-video-2026-12-22/exarch-skill-guide-480p.mp4` |
| `exarch-84-85` | BV1fo4y1F7CD | 聊一聊怎么打 84、85焚界者 | 2023-05-07 | 1624 s | 480p `avc1` (852×480) | `_research/exarch-video-2026-12-22/exarch-84-85-480p.mp4` |

Working folder `_research/exarch-video-2026-12-22/`: `keyframes/` (native-resolution key frames),
`keyframes_contact_sheet.jpg` (16-tile overview), `sheets_guide*/`, `sheets_long*/` (1 fps overview),
`frames_*` (per-second JPGs). Bilibili subtitles were fetched through MCP as full text (no time codes) and used
only for keyword lookup.

## 1. Naming conflict (important)

- At 00:20 the 2022 video labels four skills: `C-Cleansing 净化! = dash toward the target`,
  `D-Disintegration 瓦解! = a moving flame wall`, `A-Annihilation 湮灭! = tracking fire projectiles`,
  `I-Incineration 火葬! = delayed fire slam`.
- The wiki says `Flame Wall = "Disintegration!"`, `Push Flame Wall = "Cleansing!"`,
  `Mortar = "Annihilation!"`, `Lantern Explosion = "Incineration!"`.
- The client `NPCTextAudio` ids (`data/client.db`, read-in-build) support the wiki:
  - 12988–12990 `CleansingFireFirebug*` → "Annihilation!"
  - 12991–12993 `CleansingFireLantern*` → "Incineration!"
  - 12994–12996 `CleansingFirePush*` → "Cleansing!"
  - 13016–13018 `CleansingFireExtraA*` → "Disintegration!"
  - 13007–13009 `CleansingFireEpicMagic*` → "The fires of a thousand suns!"
- At frame 00:36.5 the subtitles show `Disintegration! / Annihilation! / Cleansing!` at the same moment, so the
  chapter title was cut from overlapping voice lines and cannot be used as a skill mapping.
- Conclusion: the video chapter labels are not a mapping source; `Cleansing!` is Push Flame Wall
  (`PushMovingFlameWall`), and Dash Slash has no dedicated voice line. Confidence: high (client ids + wiki agree).

## 2. Frame-level visual observations (480p recordings, read-from-video)

| time | observation | meaning for client/implementation |
|---|---|---|
| guide 00:21–00:30 | chapter card + gameplay: floor covered with orange **ring rune tiles** (each a small ring, inner glow, outer dot ring) | the rune is a circular tile decal, not a flat colour floor |
| guide 00:36.5, 00:37.0 | "Cleansing!" chapter: short fire burst/trail between boss and player, several grey smoke rings on the floor | dash/push visuals are short fire trails; hard to separate from still frames, needs 30 fps sequence |
| guide 00:40.5, 00:43, 01:06 | "Disintegration!": one continuous diagonal long wall of fire, 1–2 cells thick, half to full arena long, built of closely packed fire blobs | the wall is a long band and persists; the 85 video says up to 5 may overlap |
| guide 00:48.5, 00:51, 00:53 | "Annihilation!": orange fireball bursts at the player, leaving grey smoke rings; 01:10 text says skills except Incineration can appear twice in a row | projectiles leave an explosion + smoke ring; double cast is an old-version claim |
| guide 00:54.5, 00:56.5 | "Incineration!": large circular ground indicator, about 5 s charge then a bright orange blast | indicator radius visually ≥ 2 player widths, matching the wiki "indicator slightly larger than the real hit" |
| guide 01:13, 01:16, 02:28 | Rolling Meteor lines: red-orange fire lines/arcs sweeping across, some concentric | consistent with the client's 8-marker ring; straight lines look curved in top-down view; needs live check |
| guide 01:20, 02:28 | Maven's purple-white beams hit ground meteors from off-screen/above and destroy them | matches `CleansingBossMavenZap` and `maven_projectiles_to_destroy` |
| guide 01:45, 02:28 | rune tiles appear in rows/rings densely; some frames show fire lines overlapping the runes | runes and meteors can coexist, adding pressure |
| 85 gameplay 12:08, 12:11 | 85 has many more rune tiles (dozens on screen), fire arcs cross the tile field, purple beams appear repeatedly | consistent with "85 lengthens each rune tile / up to 80 tiles" |
| multiple frames | grey-white smoke rings linger a few seconds after explosions | visual only or damaging ground? no data field supports a damage zone; treated as pure VFX |

## 3. Video claims vs current documents (low-confidence historical reference only)

- 2022 guide (3.17 era): "3 phase transitions at 2/3, 1/3 and near death" + "skills except Incineration can appear
  twice in a row" + "memory game changed to a hydra-like fire-ring dodge". Conflicts with 3.29 wiki/client phase
  thresholds; not usable for current values.
- 2023 video (3.21 era):
  - "84 unlocks the meteor phase at 50% health, 85 at 20% health"; "the floor runes prevent Life/ES recovery while
    standing, removed on leaving, and leave 10 s of −5% max fire res + doubled travel-skill cooldown" (matches
    wiki Cauterised Flesh).
  - "runes are like a snake: head adds a tile, tail drops one, 4 tiles/s, 6 tiles long; 85 makes 16 per snake, up
    to 80 tiles, overlapping reduces the footprint".
  - "85 flame wall is very long, up to 5 at once, can stand between two or four and take damage from all" →
    overlapping wall areas stack damage.
  - "85 summons a Molten Minotaur that persists all fight; one at each meteor phase"; wiki agrees ("persists
    throughout the fight until killed"). The minotaur has a third slam with huge damage; 3.18.1 reduced it 25%.
  - "meteor explosion radius is doubled on 85, orb size unchanged"; "traps/totems/minions blocking orbs get
    exploded, very deadly on 85"; "Flame Dash passes meteor lines, Dash does not" (wiki agrees).
  - "dropping 100% to 20% chains multiple phases"; "logging out during meteor phase restarts the phase"; "the boss
    is not health-locked in phases".
  - "84→85 increases meteor count and area"; no exact numbers in the video; wiki says 8–16 → 16–18.
- All of the above are old-version (2022/2023) observations; use only for visual modelling and scheduling
  reference, not as current-version logic.

## 4. Frames not captured yet (next steps)

- Clear close-ups of the Molten Minotaur (summon moment / third slam).
- Dash Slash windup–movement–hit 30 fps sequence (0.333/0.506/0.833 s frames).
- Lantern indicator vs real hit circle size comparison (fixed camera / supersampling).
- Rolling Meteor blocked by minions → AOE explosion sequence.

---

## 5. High-frame-rate targeted capture (second round, 2026-12-22)

### 5.1 New sources

| key | bvid | title/author | published | length | resolution | local |
|---|---|---|---|---|---|---|
| `exarch-85-breakdown` | BV1Vhsm69EQw | 流放1终局攻坚：85级焚界者全技能逐帧拆解 / 流放创意小铺 | 2026-11-18 | 119 s | 480×852 vertical | `exarch-85-breakdown-480p.mp4` |
| `exarch-summoner-85` | BV1i9eg61EgA | 流放之路s30 召唤大师 85焚界者 / earth-worm | 2026-09-17 | 144 s | 852×480 | `exarch-summoner-85-480p.mp4` |

The 2026-11 breakdown is vertical black background + text bars + schematic diagrams + gameplay inset. The map
diagrams ("Exarch / you / safe path / instant-death zone / Maven purple beam / safe empty area") are the author's
**illustrations**, not measured dimensions, but the text assertions and timings are clear.

High-fps folders (time-coded JPG sequences + `sheets/`):
`hf_bd_lantern` (15–33 s @5fps), `hf_bd_wall` (33–51 s @4fps), `hf_bd_runes` (51–68 s @4fps),
`hf_bd_minotaur_sch` (68–83 s @4fps), `hf_bd_meteor` (83–114 s @3fps), `hf_minotaur85` (753–760 s @15fps, 2023
long video), `hf_dash84` (43.5–46.5 s @30fps), `hf_l84_lantern` (47.5–56.5 s @10fps), `hf_sm_meteor` (50–56 s
@10fps). 16-tile overview: `keyframes_hf/` + `hf_master_contact_sheet.jpg`.

### 5.2 Per-skill high-fps conclusions

#### 01 Annihilation
- Breakdown 00:15–00:21: after the voice line, "fires **3** fire-penetrating tracking orbs"; the top-down diagram
  shows three orbs spread out and then **turn to track**; "keep circling sideways to shake them all" (00:19–00:21).
- Consistent with client 85 row `number_of_projectiles_override 1→3`, `MMS` + `start_face` tracking. "3 per
  volley" is now corroborated by both narration and diagram; whether it is 3 per contact or 3 per cast still
  needs a live projectile count.
- Tracking turns mean standing still gets hit; the "fire penetration" wording matches the 15% fire pen stat.

#### 02 Incineration
- 00:22.0–00:26.8: the boss hovers, gathers golden light (diagram 02B).
- 00:26.8–00:29.5: after the voice line it detonates — the diagram gives an outer ring + inner centre zone; the
  text states the **centre (inner) takes 4× damage**; the legend marks the centre as an instant-death zone (02C).
- 00:30.0–00:32.8: "leaves ten seconds of fire ground"; the diagram paints the central area red and the player
  hugs the outer rim; text: "kite near the edge", "run out of the outer ring when he gathers light", "don't dirty
  the centre" (02D).
- This gives meaning to 7397 `base_skill_effect_duration = 10000`: **Uber lantern leaves 10 s of burning ground**
  (not just buff duration). Combined with the wiki "indicator slightly larger than real hit": inner deadly centre
  / outer normal hit / 10 s fire ground after the blast.

#### 03 Flame Wall / Push Flame Wall
- Breakdown 00:34–00:39: "second skill is a **half-arena-wide** pushed flame wall" — "when he shouts
  **灰飞烟灭**, a high wall rises in front of him": the wall spawns between boss and player, about half the arena
  wide (diagram 05).
- 00:39–00:43: "then he shouts **净化一切** and pushes it toward you"; "never back away along the wall into a dead
  corner" (diagram 06).
- 00:45–00:49: "while the wall just rose, dash behind him — absolutely safe and free DPS for four seconds": the
  safe zone is the wedge behind the boss (diagrams 07/08).
- **Naming settled**: Chinese lines "灰飞烟灭 → wall rise", "净化一切 → push wall", matching the client
  `NPCTextAudio` ids (`CleansingFirePush*` = Cleansing! = push) and the wiki; the 2022 video's "Cleansing = dash"
  was a mislabel.
- "Free 4 s" roughly matches `SummonMovingFlameWall 2500 ms + PushMovingFlameWall 2000 ms ≈ 4.5 s` cast
  occupancy (the remaining time / wall speed is not established).

#### 04 Searing Rune
- Breakdown 00:51–00:57: "circular fire runes lighting up all over the floor"; **standing on a lit rune disables
  life flasks completely**; even a brief touch leaves **10 s of "burned body"** (Cauterised Flesh); lowers the
  **maximum fire resistance**; **travel skill cooldown becomes half as fast** (−50% cooldown recovery).
- 00:57–01:06: "sweep the floor for empty tiles / a rune lights under your feet / step out first, then drink a
  flask"; the diagram shows **5 circular rune tiles in a cross (1 centre + 4 around) + 1 green empty safe tile**,
  with the player (cyan square) standing on the safe tile (diagrams 09/10).
- Fully consistent with Buff 2056/2063 and the wiki (−5% max fire res, travel cooldown recovery −50%, persists
  10 s after leaving). The 5-tile cross is only a schematic; real count/size still follow the client.

#### 05 Molten Minotaur
- Breakdown 01:08–01:23 subtitles: "level 85 exclusive · Molten Minotaur / normal does not have it / does not
  vanish when dodging orbs on 85 / chases you the whole fight / **heavy slam** / kill it before the phase if your
  damage is high / if not, lure it to a corner, bait the slam recovery, then run back to the open centre to dodge
  orbs".
- Gameplay inset (01:12, diagram 11) shows a large orange-red horned beast fighting the player; diagram (01:16–01:21)
  shows it chasing at melee range and corner kiting to bait recovery (diagram 12).
- Consistent with the wiki (persists until killed, 3.18.1 rage slam −25%) and client minion 9550 / `rage_01` slam
  frames.

#### 06 The fires of a thousand suns (Rolling Meteor lines)
- Breakdown 01:24–01:52: "meteor fireballs **bypass block and spell suppression** and **always ignite**".
- Three rules (diagrams):
  1. "Watch the **Maven's purple beam** from off-arena — where the purple beam breaks a fireball is a natural safe
     gap" (01:31–01:37, diagram 13).
  2. "When horizontal and vertical lines block at once, hug the **crossing** and slip diagonally through after a
     **half-second** stagger" (01:37–01:40, diagram 14).
  3. "Bring a **spell totem** or **frost wall**; if there is no gap, place it in front to **shatter a fireball and
     open a path**" (01:44–01:49, diagram 15).
- Summoner 85 gameplay 00:50–00:56 @10fps (`hf_sm_meteor`): the floor is covered with many rune tiles, skeletons
  in the middle; **multiple purple-white beams** repeatedly hit from off-screen; red-orange fireball explosions
  mostly appear near **the edge of the minion group**; no clean single-hit close-up, but enough to support
  "minions/totems blocking can detonate fireballs" (same direction as old videos and wiki).

#### 07 Dash Slash
- The second round still did not capture a clear move–hit sequence.
- `hf_dash84` (43.5–46.5 s @30fps) is actually: boss charges light in place (about 44.0–45.1) → white aiming
  line → 45.2–45.9 orange circular burst, **the boss model does not visibly move**; this matches the 2022 footage
  labelled "Cleansing!" and is more likely a push-wall hit effect, not Dash Slash evidence. Dash Slash animation
  remains for a third round or client asset inspection.

### 5.3 Second-round confidence changes

| item | old state | now | confidence |
|---|---|---|---|
| 85 Annihilation 3 orbs | client override 3 only | 2026-11 video top-down + narration "three tracking orbs, circle sideways" | high (3 per volley; per-contact count needs live check) |
| lantern 10 s ground | `duration 10000` semantics unknown | video: "ten seconds of fire ground" after blast, red central zone | high (10 s ground) |
| lantern centre ×4 | client stat +300% | video diagram "centre 4× damage", two rings | high |
| flame wall naming | video vs wiki conflict | video lines + client ids agree (灰飞烟灭=wall, 净化一切=push) | high |
| flame wall geometry | 25° offset / length unknown | spawns in front, ~half arena wide, pushed toward player; safe wedge behind for ~4 s DPS | medium (community 4 s matches 2.5+2.0 s cast occupancy) |
| runes | ownership medium-high, numbers low | video confirms flask disable / 10 s lingering / max fire res down / travel cooldown −50% | high (mechanics) / numbers still missing |
| minotaur | community behaviour only | 2026 video: 85 only, persists, chases all fight, heavy slam, can bait recovery | high (behaviour); numbers low |
| meteor layout | client 8-marker ring | diagram: horizontal/vertical cross, purple-beam gaps, totem/frost wall breaks; "half-second stagger" | medium (diagram, needs live verification) |
| dash slash | timing high | still not captured on video | incomplete |
