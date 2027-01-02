# 11 — Skills: how the client gets them, the default attack

Status (live, 2026-10-17): the player has the default attack. It shows in the skill picker, can be put on the left mouse
button, walks into range, swings at the Witch's attack speed (757 ms, or faster with `/set_stat attack_speed_+%`), and
the server lowers the monster's life 2–5 per hit at the swing's contact point until it dies. Code: `GrantedSkill`, `PlayerObject` (`InstanceEntities.cs`), `SkillCatalog.cs` and `Attack` in the
Gateway. Test: `InstanceEntitiesTests.Player_blob_with_stats_and_a_granted_skill`.

## 1. ActiveSkillManager

Every Actor has an `ActiveSkillManager` (RTTI `Skills::ActiveSkillManager`, vtable `0x1435e6400`) at **Actor +0x598**,
returned by the Actor's vtable +0x140. Its skills are a vector at **manager +0x158/+0x160** of
`shared_ptr<ActiveSkillInstance>` sorted by the instance's u16 at **+0x40**. Every add ends in the manager's slot 7
(+0x38), `SkillInstanceAdded` `0x141ef0f00` (found through its lambda's RTTI name). Lookups by id: `0x141ef0050`
(creates the action for a skill id, used by S→C 0x1ab and by the client's own skill use).

ActiveSkillInstance (base vtable `0x1435c19f0`, 400-byte `make_shared` block, vtable `0x1435e6448`):

| Offset | Meaning |
|---|---|
| +0x40 | u16 **skill id**: what C→S 0x24/0x25 and S→C 0x1ab carry |
| +0x42 | u16 **action id**: an ActionTypes `HASH16` |
| +0x48 | the GrantedEffectsPerLevel reference (row handle, then the effect, its `Id` string) |

Hybrid gems must classify each `GrantedEffects` row, not only `SkillGems.IsSupport`.
Automation's second effect is `SupportAutomation`, with `IsSupport=true` and null `ActiveSkill`.
Sending it as an Actor skill dereferences a support-only row rather than an active skill.
Keep the physical gem and its support data, but publish only effects with an actual `ActiveSkill` row.

## 2. Basic actions: from the object type

The `ClientActor` constructor (`0x1421991d0`) walks a u16 list on the Actor type (`type+0xf8..+0x100`) and calls
**AddSkill** `0x14219f6b0(manager, u16)` for each: id = value & 0x3fff, action = value. The list comes from the .ot's
`Actor { basic_action = "…" }` lines (Character.ot: Move, Interaction, InteractionChannelled, WashedUp, Dance,
AreaTransitionAnimation, SinPickup, BloodVortexGetUp, EpilogueKnockdown, AncestralTrialDestroyTotem, …; Monster.ot:
Move, Flee, StrafeLeft, StrafeRight, Advance, DoNothing, MonsterPickup), and the value is the action's
**ActionTypes.dat `HASH16`**: Move = 10505 = **0x2909**, Interaction = 49766 = 0xc266 (id 0x0266). Traced live with
`scripts/re/frida/trace-skills.js`: the player gets 12, a Hungry Corpse 9. Nothing on the wire is needed for them.
`ot_components.py` extracts each type's list (`basic_actions` in `data/object-types.json`). Monsters that rise from the
ground add `Emerge` (16641 = 0x4101, id **0x0101**), which the server starts with 0x1ab to raise them
([10](10-chat-and-commands.md) §5).

## 3. Granted skills: Actor slot 20, flag 0x40

Real skills (gems, the default attack) come from the server, inside the **Actor component's vtable +0xa0 reader
`0x142199c20`** (the part after the main body, [04](04-player-entity.md) §4.9; also what S→C 0x2bc runs). Its first flag
byte f0:

- **f0 0x40 → `0x14219e480`**: the skill list. It adds each record or replaces the one with the same id; it never
  removes a skill, so a skill missing from a later list stays on the client (and selectable on the skill bar), and it
  does not tell the UI: the character panel's skill list does not show a skill added this way after login.
- **f0 0x20 → `0x14219f170`**: the skill update (`InstanceEntities.PlayerSkillsChange`). When it has a record or an id
  it calls `0x140b37970` before (`0x14030054c`) and after (`0x1401d8630`) them, which the character panel's skill list
  follows:
  ```
  u8 a, u8 b
  a × skill record (0x14219eb40, as in the list: add or replace)
  b × u16 skill id (0x14219eed0: binary search of the manager's skills at +0x158 by id (+0x40), the manager's
                    vtable +0x40 runs for it, then it is erased; an unknown id is skipped)
  u8 c, c × (u32 ActiveSkills row, u32 capacity)                 → soul seeds, current = 0
  u8 d, d × (u32 ActiveSkills row, u32 current, u32 NEW capacity) → soul updates, OLD-capacity clamp
  ```
  After login the Gateway sends every skill change this way (`SendSkills`): all the player's skills as records and the
  ids that left. It remembers the ids the client has per connection (`ClientSkillIds`, from the player object and every
  update since). Live: a re-socketed gem's skill appears in the character panel again (with 0x40 it did not).

`0x14219e480`:
```
u8 n,  n × skill record (0x14219d650, through 0x14219eb40: insert sorted by id, replacing an equal id, then slot 7)
u8 m,  m × (u32 ActiveSkills row (0x101-byte rows), u32 capacity, u32 current) → manager +0x188
u32 k, k × (u16 skill id, u32 c, c × (f32 remaining base s, f32 total base s, f32 rate, u32 flags))
```

Both soul readers preserve existing entries when their lists are empty.
Collection, explicit removal resets, capacity seeding and the native consumers are documented in
[27-vaal-souls.md](27-vaal-souls.md).
The implementation has automated coverage; native acceptance is pending and unsupported Vaal casts remain refused.

Skill record (`0x14219d650`):
```
u16  skill id                                      → +0x40
GEPL reference (0x1424a7890):
  u8                                               → ref +0x10 (0 for us; a stat-set reference with its u8 set uses it + 1)
  u32  GrantedEffectsPerLevel row (0x78-byte rows)
  stat-set reference (0x1424a7460): u8 a, [u8 if a], u32 GrantedEffectStatSetsPerLevel row (0xb8-byte rows)
  one more stat-set reference per entry of the effect's additional stat sets (GrantedEffects row → its list count)
u8   flags: bit0 → u32 parent object id ("Skill parent object did not exist" if unknown) + u16
            bit1 (0x02) → retain native Vaal soul inputs; bit2 → constructor parameter13 bit1
u8   n supports, n × (GEPL reference, u32)
u32, u32, u32 cooldown ms, u8 bypass type          → skill +0xc0, +0xc4, +0xc8, +0xcc (0x141eedc30; §9 bypass)
compact n × (compact stat key, compact value)      the skill's own stats
per additional stat set: the same stats list
```
Trap and mine Actors serialize their proxy skills without bit0 or its parent fields.
Their records already carry the proxy's effective parameters; server ownership remains separate.
A joining client can receive a placed object before its owner, and a spent trap can outlive that owner.
The native reader resolves a nonzero parent immediately, so retaining that reference makes either case fatal.
Other Actors retain their parent links, supports, additional stat sets and Vaal resource flags.

At `0x14219df60..0x14219df80`, clear wire bit1 and nonzero raw GEPL +0x2c stored uses set `dil = 1`.
At `0x14219e058..0x14219e066`, constructor parameter13 is `(wireBit2 * 2) | dil`.
Constructor `0x141eeddd1..0x141eede1a` zeros soul inputs +0xe8/+0xec/+0xf0 when parameter13 bit0 is set.
Otherwise it retains GEPL +0x28 base souls, +0x2c stored uses and the selected soul multiplier.
`GrantedSkill.VaalResourcesEnabled` defaults false and emits only wire bit1 for catalog Vaal resource definitions.
Both catalog lookup paths derive it from raw stored uses, independently of effective cost, capacity or current souls.
Ordinary partners, attacks and supports keep their existing layout; parent bit0 and third bit2 remain clear.
The literal primary constructor regression is source evidence; native Vaal acceptance is still pending.

The additional stat sets are the GrantedEffects row's `StatSet2` list (Volcanic Fissure has one). Each needs its
reference after the first and its stat list after the skill's own: a record without them made the client misread the
rest and crash when Volcanic Fissure was socketed (live 2026-10-23). `GrantedSkill.ExtraStatSets` carries them
(`SkillCatalog.WithExtraSets`: each set's GESSPL row at the gem's level, its implicit, constant and per-level stats).
The action id (+0x42) is not sent: `0x141eedc30` takes it from the data (GEPL row → GrantedEffect → ActiveSkill →
ActionType → `HASH16`); the default attack's is `Melee` 45448 = 0xb188.

**Skill ids** are the server's choice, but they share the manager with the basic actions, whose ids are `HASH16 &
0x3fff`. 0x0101 collided with a Monster.ot basic action (monsters showed a skill 0x101 / 0x4101). The Gateway uses
**0x0102**, which no ActionType masks to in 3.29.3b or 3.29.3c (`SkillCatalog.FirstSkillId`).
Granted-skill construction `0x141eedc99`, insertion `0x14219ebf0/0x14219ec21` and action lookup
`0x141ef00b0/0x141ef00de` preserve and compare the full u16 ID, as do the checked S2C 0x1ab/0x1b4 paths.
The basic-action mask is not a general rule for network-granted skills.
The external official-server report's `0x4000/0x8002` IDs are a comparison input, not proof of an emission gate;
their high-bit allocation convention has not been reconstructed.

### 3.1 S2C 0x1b4: update one skill's stat set

Static 3.29.3c evidence: class `0x1435ccb98`, reader `0x141fe5330`, writer `0x141fe5270`.
After the common object/action header (`0x141f988f0`), the reader consumes:

```text
u16 BE skill id                      → packet +0x20
u8 stat-set selector                 → packet +0x22
unsigned compact pair count
pair count × (unsigned compact stat key, signed compact stat value)
                                     → packet +0x28/+0x30, eight bytes per decoded pair
```

Actor dispatcher case `0x14219adf2` binary-searches the full u16 skill ID against the registered skills' `+0x40`.
Selector 0 uses that skill's primary network-stat object at `+0xf8`.
Selector `n>0` uses additional stat-set entry `n-1` in the `+0x108/+0x110` vector, after a bounds check.
At `0x14219afb0..0x14219afc9`, each decoded pair calls `0x1424d65c0(stats, key, value)`:
the low DWORD is the key, the high DWORD is its value.
This is the same raw network-stat setter used elsewhere, not a position/path insertion.
The handler compares values for `0x190c/0x4806` and nonzero states for `0x2532/0x2644` before/after.
It conditionally calls `0x141ef1db0` on the skill manager, then continues its notifications.
The [selected action-stat getter](../re/projectiles/actions-and-emission.md#61-selected-stat-views-and-cached-values-have-different-lifetimes)
uses skill `+0x138` for its primary fallback, initially aliased to the updated `+0xf8` object by skill construction.
Overrides and explicit action caches prevent treating this as an unconditional update of every in-flight outcome.
Later slot replacement and complete invalidation remain unresolved.

The server sends this record for a skill refresh in which only stat values changed; the conditions that decide it are in
`SkillStatDeltasAtGate` (`Modules/Core/Game/Skill/SkillStatDeltas.cs`). Any other refresh sends the whole `0x2bc` list.

[PR 373's official-server report](../re/projectiles/external-ranged-evidence.md) observed this message carrying
skill IDs and integer pairs and tentatively called it a possible path.
The receiver establishes a skill-stat update instead; the private payload values have not been reviewed here.
Include these updates when reconstructing effective release inputs, without assuming they explain the first missing arrow.

## 4. The default attack

**Issue #75 evidence scope:** imported test counts and Standard/Ruthless native matrices in this document describe
the original LocalExile revisions. They are retained as historical evidence, including their UNPROVED boundaries.
This branch ports the completed ordinary-mode work without the source's private game-mode implementation; its native
checks are still to do. Source `artifacts/issue75-completion/` paths refer to the LocalExile checkout.

Characters.dat `StartingMeleeSkill` is the GEPL row of each class's default attack: **4474** = `PlayerMelee` level 1
for the Witch. Its stat set is GrantedEffects `StatSet1` = 476 (`PlayerMelee`), level 1 = GESSPL row **4430**.
`SkillCatalog` looks both up by GrantedEffects `Id` and level (`Game_PLAYER_ATTACK` picks another effect).

Without stats the swing is instant: no animation, and the client repeats C→S 0x24 every ~40 ms while the button is
held (live, first try). The Gateway sends the class's unarmed weapon (Characters.dat `WeaponSpeed`, `MinDamage`,
`MaxDamage`, `MaxAttackDistance`: Witch 833 ms, 2–5, 8) both in the player's Stats component and in the skill's stats:

| Key | Stat |
|---|---|
| 0x117, 0x118 | main_hand_minimum/maximum_physical_damage |
| 0x29e, 0x29f | main_hand_minimum/maximum_total_damage |
| 0x142 | main_hand_base_weapon_attack_duration_ms |
| 0x221a | main_hand_total_base_weapon_attack_duration_ms |
| 0x2a6 | hundred_times_attacks_per_second |
| 0x2a7 | hundred_times_damage_per_second |
| 0x7fc | display_hundred_times_damage_per_skill_use |
| 0x1e70 | skill_uses_main_hand (1: the panel's MH_* rows) |
| 0x126 | main_hand_attack_speed_+% |
| 0x146, 0x4d3 | main_hand_base_maximum_attack_distance, main_hand_maximum_attack_distance |

**The server sends final values; the client derives none of them.** Live 2026-10-17 (`dump-stats-object.js`): a skill
holding `attack_speed_+%` 2000 still swung every ~757 ms and the character panel kept showing 1.2. What the client
uses:

- The **swing time** follows the skill's `main_hand_attack_speed_+%` (with the base 833 ms). When it is not sent the
  getter answers **10**: unarmed attacks alternate hands, i.e. count as dual wielding, worth 10% attack speed. So the
  Witch's real unarmed swing is 833 / 1.1 ≈ 757 ms.
- The panel's **Attacks per Second** is `hundred_times_attacks_per_second / 100`. The panel caches it: it shows a new
  value only after the skill is selected again in the panel. After a passive allocation it stays stale even when the
  panel or its tab is reopened; only a relog rebuilds the character sheet (live 2026-10-19). The server's stats and
  the actual swing are already updated.
- The client walks into range by itself using `main_hand_maximum_attack_distance` (8 cells for the Witch).

**A dual-wielded attack has two hands.** When the off hand holds a weapon, a melee attack swings that one too, and the
client sets the off-hand strike's weapon up from the hand's **own** final stats — `off_hand_…` instead of `main_hand_…`,
the keys next to the main hand's in Stats.dat: `off_hand_minimum/maximum_physical_damage` (0x119/0x11a),
`off_hand_minimum/maximum_total_damage` (0x2a0/0x2a1), `off_hand_base_weapon_attack_duration_ms` (0x143),
`off_hand_total_base_weapon_attack_duration_ms` (0x221b), `off_hand_attack_speed_+%` (0x127),
`off_hand_base_maximum/maximum_attack_distance` (0x147/0x4d4). Sending only the main hand's leaves the second weapon
without attack time, damage or reach, and the off-hand animation of a ground attack then has a null animation set: the
next action crashes the client at 0x141c9b351 (issue #167). `WeaponStats()` sends both hands' sets, from the item in
Offhand1 with its own local mods, in the player's Stats component and in every granted skill's stats. Only Offhand1: the
weapon swap trades the hands' items with rows 14/15, so Offhand2 always holds the inactive set's off hand. The off-hand set
is sent only when the main hand holds a weapon too. `off_hand_attack_speed_+%` is the final main-hand value without the
main weapon's own `local_attack_speed_+%` (CharacterStats multiplies it in like a more), because the off-hand weapon's
local attack speed is already in its attack time (`SkillCatalog.Unarmed.OffHandAttackSpeedPct`). The weapon-type passives
(`axe_` / `sword_` / ... `attack_speed_+%`) apply to both hands alike, as they do to the main hand's value (any equipped
weapon of that type counts).

**Which hand swings is the client's choice, from the action's sequence; no field carries it** (static RE, 3.29.3d,
code addresses shared with 3.29.3c). The Melee action's hand selector `0x141b725a0` (vtable slot `+0x488`, the same
rule as the projectile classes' in [hand selection](../re/projectiles/hand-selection.md) §3) asks availability
`0x1419e7570` (slot `+0x480`): bit 0 when the main hand's weapon class fits the skill, bit 1 the off hand's
(`0x141eeec70`, §10a: an empty hand is class 104, and a shield or quiver fits only a skill that lists it).
Only the off hand → off hand; only the main hand or neither → main hand; both → main hand when
`~(byte action+0x120 + low byte of the sequence at +0x11a) & 1` is 1, Barrage (`projectiles_barrage`) also comparing
with the parity of `+0x448`. The sequence is the client's (C→S 0x24 / 0x190, echoed in 0x1ab), one more per new
action, so held uses alternate. The server's `AttackHands` applies the same
rule with stage 0 for a new use; skills with `skill_double_hits_when_dual_wielding` (Cleave, Dual Strike, Viper
Strike, Riposte, Whirling Blades and their variants) swing both at once.
Open: when `0x141b725a0` is called and what `+0x120` holds then (Multistrike repeats and channel stages may advance it).

Server rule for on-hit weapon values: a hit reads `local_stun_threshold_reduction_+%` from the weapon that swings,
also in Dual Strike's off-hand-only splash. A Mirage Warrior's hit takes that weapon's class for stun and critical
multiplier. Shield hits take no weapon value, and a both-hand hit's stun uses the main hand's, unless only the off
hand landed.

`CharacterStats`/`PassiveBonus` compute the final attack speed from the player's passives: generic
`attack_speed_+%`, `melee_attack_speed_+%`, one-/two-handed melee, all one-handed, `axe_` / `sword_` / `mace_` /
`claw_` / `dagger_` / `wand_` / `bow_` / `staff_attack_speed_+%`, shield and dual-wield stats. Dual wielding (and
unarmed, which counts as dual wielding for this bonus) adds PoB's `dual_wield_inherent_attack_speed_+%_final` 10% more.
The increased and more parts are combined into one integer `main_hand_attack_speed_+%` (75% increased and 10% more
become 93%), which `SkillCatalog.Unarmed.Stats(player)` sends. Attack time = base / (1 + that / 100), at least one
server tick (`Program.TickRate` = 30/s, so at most 30 attacks per second), and
`hundred_times_attacks_per_second` = 100 / attack time.
The character panel keeps its APS after a passive allocation until a relog (reopening it or switching its tab does
not refresh it). The panel's **Damage per Second** is the average hit × APS
(`hundred_times_damage_per_second`) and **Damage per Use** is the average hit
(`display_hundred_times_damage_per_skill_use`), both in hundredths. `/set_stat` records raw attack-speed inputs and adds
them on top of the passives, then sends the stats (0x1b3) and the skill again. Minion, totem and timed/conditional
attack-speed stats are not modelled.

**The character's own stats** (`CharacterStats.For`, sent by `ClassAttributes` as final values): the per-level values
come from `Metadata/Characters/Character.ot` (`life_per_level` 12, `mana_per_level` 6,
`accuracy_rating_per_level` 2, `base_evasion_rating` 15; it has no `evasion_rating_per_level`, so evasion does not grow
with level), the bases and attributes from Characters.dat:

| Stat | Base value before optional sources |
|---|---|
| `maximum_life` | BaseMaxLife (38) + 12 × level + strength / 2 |
| `maximum_mana` | BaseMaxMana (34) + 6 × level + intelligence / 2 |
| `accuracy_rating` | (2 × level + 2 × dexterity + flat) × (1 + increased / 100) |
| `physical_damage_reduction_rating` | (flat armour from passives + base body/helmet/gloves/boots) × (1 + increased armour / 100) |
| `evasion_rating` | (15 + flat evasion from passives + base body/helmet/gloves/boots) × (1 + `evasion_rating_+%` / 100) |
| `evasion_rating_+%` | dexterity / 5 + increased evasion passives |
| `physical_damage_reduction_rating_+%` | increased armour passives |
| `maximum_energy_shield_+%` | floor(intelligence / 10) |
| `melee_physical_damage_+%` | strength / 5 |

`AttributeModifiers` combines class attributes and every flat passive/active-equipment source before scaling once.
It supports the existing single, pair and all-attribute flat stats, plus `strength_+%`, `dexterity_+%`,
`intelligence_+%` and `all_attributes_+%`.
For each attribute, its own increase and the all-attribute increase add in the same increased bucket.
Raw attribute totals stay wide through per-key aggregation, overrides, bucket cancellation and scaling.
The result is `floor(flat * (100 + increased) / 100 + 0.5)`, clamped to 0 through `int.MaxValue`.
Only the final attributes and native integer views are bounded; clipped display values never feed the raw calculation.
Derived evasion, Iron Reflexes, energy shield and melee bounds also clamp before integer conversion.
Life and mana stop at `int.MaxValue`, matching their native publication and reservation consumers.
Raw attribute rebuilds clamp current resources to the new caps without refilling or resurrecting the owner.
They publish fresh mana reservation even when current mana does not change.
The shared mana sender samples both values under the combat lock after acquiring the send gate.
Idle-aura and blocked-send reservation behavior has decrypted command-wire coverage.

This rounding model follows PoB commit `16de4b82d57f1c0de6eb40f37143c32d4da36a02`:
[stats](https://github.com/PathOfBuildingCommunity/PathOfBuilding/blob/16de4b8/src/Modules/CalcPerform.lua#L401-L408),
[buckets](https://github.com/PathOfBuildingCommunity/PathOfBuilding/blob/16de4b8/src/Modules/CalcTools.lua#L14-L35) and
[rounding](https://github.com/PathOfBuildingCommunity/PathOfBuilding/blob/16de4b8/src/Modules/Common.lua#L680-L688).
Those functions do not separately floor the signed flat bucket or increased scale factor at zero.
Artificial raw input of -10 flat and -150% increased therefore gives +5; the nonnegative clamp follows rounding.
It is a pinned server model; receiving its computed fractional boundaries does not prove official-server parity.
The extracted Behemoth small nodes (4561, 9053, 22167 and the other `AscendancyCustomBerserker` small nodes)
supply 3% increased Strength and 10% increased Armour through ordinary raw stats.
That source evidence does not enable Phrecia selection or establish native class gameplay.

The final attributes feed life/melee damage, accuracy/evasion and mana/energy shield respectively.
Native `ClientStrings` row169, `IntelligenceDescription`, declares 1% increased ES per ten Intelligence.
The ES term uses complete final groups of ten, matching pinned PoB `CalcPerform.lua:541`.
This corrects the former `/5` term; static help text does not establish official fractional server arithmetic.
Historical attribute captures below precede that correction and do not validate the updated ES totals.
An explicit `AttributesResolved` pool marker distinguishes calculated zero attributes from legacy uninitialized pools.
Record clones retain the marker; three saturated attributes cannot overflow a sum-based fallback check.
`ClassAttributes` sends the same final values as both panel attributes and `virtual_*_for_requirements`.
Equipment requirements recalculate these values from active raw sources at each existing activation stage
([items](13-items.md#2d-requirements-and-inactive-items)).
Raw attribute `/set_stat` inputs replace their own passive/item key, including zero, and rebuild pools immediately.
Final `/set_stat strength`, `dexterity` or `intelligence` keeps its development display/requirement override semantics.
Those final overrides never become flat sources or change the derived pools.
Clearing a raw source, refunding a passive or swapping weapons rebuilds from raw inputs without compounding increases.
Automated boundary, production-pool, command and equipment regressions pass.
Historical evidence at `60044ad` covers thirteen native controls on an unascended Marauder with raw inputs.
They verify 32 Strength becoming 33 at 3%, 40 at 25%, and 48 when another 25% all-attribute increase is added.
The same all-attribute input sends 18 Dexterity and Intelligence from their flat 14 midpoint.
Life, mana and native requirement stats follow the final values.
A Plate Vest supplies 19 Armour when its 12-Strength requirement is met, stops contributing below it,
and resumes after the final Strength rises again.
Calculated all-zero attributes stay zero; removing the sources and relog restore the expected base pools.
These controls verify delivery and shared consumers, not the official server's fractional attribute algorithm.
Eleven native controls at rebased source `00b246f2` on main `79cc0337` verify the Strength-mana composition.
On a new level-one Marauder, eight mana per four Strength changes maximum mana from 47 to 111.
Strength 40 gives 127 mana; Strength 48 and Intelligence 18 give 145.
A temporary active-vest 100% mana modifier raises that result to 290 once; removing it restores 145.
Reduced attributes disable the ordinary vest at Strength 8 with 58 mana and restore it at Strength 16 with 75 mana.
Clearing the inputs restores Strength 32, mana 47 and Armour 19.
Every control reads the actual native final and requirement stats; Gateway/Core/Storage/Host revisions were pinned.
The check uses raw development inputs and ordinary equipment, without enabling a Phrecia class.
The ordered #290 / #294 / #296 / #300 integration at `c9cd1864` passes 28 fresh native controls.
Eight conversion controls preserve final Strength groups and the half mana from odd final Intelligence.
At final Strength 16 and Intelligence 7, conversion uses B=75.5 and publishes 15 mana and 140 Armour with the vest.
Combined regressions cross the rounded four-Strength boundary, then verify mana increases and truncation once.
Equipment, inactive/current weapon snapshots, zero/off raw replacements and idle aura reservation share that result.
Inactive-weapon, cascading-equipment, passive-refund and active-aura composition still need native coverage.
Historical LocalExile controls also cover 34 Standard/Ruthless supplied-source states, including Fireball
qualification at Intelligence 68/62/68 against its 67 requirement, source recovery and weapon-set relog.
Those controls do not enable private game modes in this branch or prove official fractional parity.
Fourteen subsequent supplied-source controls at actual level 100 verify the corrected ES and attribute-scaled Evasion
in Standard and Ruthless, including removal/return, no-refill, clamping and fresh entry. They bind completed local World
updates to the actual equipment actions; they do not certify every attribute operator or the rendered Defence rows.
See [20](20-damage.md#player-energy-shield-2026-10-25) for the exact states and remaining recovery scope.

Five native source flags now suppress only the named inherent attribute grants, after final attributes resolve:

| Native source | Removed inherent contribution |
|---|---|
| `gain_no_maximum_life_from_strength` (7964) | Strength Life |
| `gain_no_maximum_mana_from_intelligence` (7965) | Intelligence Mana |
| `gain_no_inherent_bonus_from_strength` (15532) | Strength Life and melee physical increase |
| `gain_no_inherent_bonus_from_dexterity` (18387) | Dexterity accuracy, including the mastery replacement, and Evasion increase |
| `gain_no_inherent_bonus_from_intelligence` (18388) | Intelligence Mana and ES increase |

Narrow and broad flags suppress their shared contribution once. Actual attributes and requirement fields stay intact;
independent item Life/Mana/ES/Evasion per attribute still reads those final values. The guards follow pinned PoB
`CalcPerform.lua` 516–543 after attribute resolution; `ModStore.lua` 501/525 retains the separate completed item groups.
The complete raw flag sum is replaced from one developer snapshot before boolean interpretation, including explicit
zero. Actual `/set_stat` commands rebuild the affected pools and skill stats, clamp current Life/Mana/ES as applicable,
retain Mana reservation and leave capacity increases unfilled. Ordinary equipment Life clamping still follows the
existing recovery tick; these command tests do not establish immediate Life publication for every source-change path.

All 16 native modifier vectors, including the companion +60/80/90/120 attributes on weapon-tree rows, have automated
both-mode catalogue/range/hash and saved-item round-trip checks. They are supplied-source controls, not acquisition or
weapon-tree admission. The 80 new cases (64 pure/native-source and 16 Gateway) pass; fresh full Gateway 4019, Core 648
and Data 37 all pass without skips. The diagnostic hook retains six actual disposed-stream `MonsterKilled`→`Send`
task faults separately from 386 first-chance records; no new flag path appears in those unobserved stacks, with no
diagnostic error/truncation/cap hit. Passing suites do not establish fault-free background execution.
Native-client flag publication/reload remains pending. Key18620 has no direct modifier/passive source in the checked
tables and is not an Iron Reflexes alias; global/other attribute-prohibition or conversion operators remain separate.

Life and Mana also collect six signed raw pool coefficients from passives and active equipment.
`LifeManaPoolSources` adds these terms to the flat buckets after resolving actual character level (1–100) and the
completed nonnegative attributes, before the pool's increased percentage:

| Raw coefficient | Flat contribution |
|---|---|
| `life_per_level` | coefficient × character level, added to inherent 12 per level |
| `mana_per_level` | coefficient × character level, added to inherent 6 per level |
| `maximum_life_per_10_dexterity` | coefficient × floor(final Dexterity / 10) |
| `maximum_life_per_10_intelligence` | coefficient × floor(final Intelligence / 10) |
| `X_life_per_4_dexterity` | coefficient × floor(final Dexterity / 4) |
| `x_to_maximum_life_per_2_intelligence` | coefficient × floor(final Intelligence / 2) |

Native item fixtures use +2 Life/Mana per level, +2 Life per ten Dexterity/Intelligence, +1 per four Dexterity and
+1 per two Intelligence; distinct +2 Mana-per-level modifiers also compose to +4 before multiplying by level.
Negative native `life_per_level` values -12/-6/-3 subtract from the inherent growth; they are not discarded.
Mode-specific source-vector cases read The Apostate (graph 56940), Crimson Power (20931) and Sanguine Power (24063)
through `PassiveTree.Stats`, `PassiveBonus` and the pool calculation; they do not allocate a Gateway character's tree.
Each attribute term counts complete groups once from the final whole-source attributes, after typed/all increases;
display-only final attribute overrides do not feed these pool inputs. Flat Life from existing equipment ES conversion
and the ordinary Strength/Intelligence halves remain in their existing buckets. Mana retains its Strength-based
branch below. Wide signed intermediates preserve cancellation before final pool scaling and bounds.
`PassiveBonus` uses one developer snapshot: an explicit coefficient replacement, including zero, replaces its whole
passive/item coefficient. `/set_stat` on any of these six inputs rebuilds pools and clamps current Life/Mana;
the relevant resource update is sampled at the send gate, with reservation retained for Mana.
The ordering follows pinned PoB `16de4b8` CalcSetup 597, ModParser 1354/1471 and ModStore 501; CalcPerform 517 supplies
the ordinary attribute bonuses. The existing final Life/Mana floor is retained, whereas pinned CalcPerform 88
rounds final pools. Exact official fractional parity remains unverified; this change does not adopt PoB's final round.
Native modifier and isolated conversion-passive fixtures do not establish legal acquisition, event-passive admission
or complete conversion-node behavior. The 71 new cases (45 pure/native-source and 26 Gateway) pass with 82 existing
regressions: 153/153 focused, without skips. Full Gateway passes 3874/3874 with no skips; earlier unchanged
Core 648/Data 37 from this session remain applicable, for 4559 applicable cases. Only Gateway was rerun after these
six-source changes. The current hook records seven actual unobserved disposed-NetworkStream faults: six
`MonsterKilled` → `Send`, and one `NotifyMonsterHit` → `HitMonster` → `AreaSkillHit` → `LaunchProjectile` →
`CastGemSkill` → `Send`. Its 390 first-chance records are separate from those seven faults.
There are no diagnostic errors, truncation or cap hits, and no captured new pool-source path; passing tests do not
establish fault-free background execution. New native checks remain pending; this bounded source addition does not
complete the Life or Mana panel rows, their more/conditional operators or other conversion engines.

Maximum mana also includes the ordinary flat and increased mana sources from passives and active equipment.
`X_mana_per_4_strength` (Stats row 4992, client key 4993) contributes
`floor(max(0, final Strength) / 4) * signed raw value` to that same flat mana bucket.
`CharacterStats.For` uses rounded final Strength; Intelligence `/ 2` and final mana truncation are unchanged.
Mana increases apply once to the combined flat total.
The active consumer uses wide signed arithmetic, clamps nonpositive totals or multipliers to zero, and saturates at
`int.MaxValue` for the native maximum and existing reservation/damage consumers.
A missing or zero source keeps ordinary mana rounding and signed flat-mana/multiplier behavior.
A missing or zero source uses the ordinary mana formula after resolving nonnegative final attributes.
Both routes retain complete Intelligence halves. Wide intermediates prevent a saturated final attribute from
wrapping ordinary mana or Accuracy; existing inherent ratios and Accuracy's final projection are unchanged.
`PassiveBonus` reads the generic source; `/set_stat X_mana_per_4_strength <value>` replaces it and rebuilds pools.
The rebuild clamps current mana to the new unreserved cap without filling it when maximum mana increases.
It explicitly sends the mana pool's `0x1b1`, including reservation, even when current mana is unchanged.
`SendPlayerMana` snapshots current mana and reservation together under the combat lock after acquiring the send gate.
Decrypted command-wire tests cover a 50% aura with regeneration disabled, unchanged current mana and a lowered cap.
An explicit zero suppresses the source; repeated builds cannot compound it, and fresh connections clear dev inputs.
Final native `strength` overrides remain presentation/requirement inputs and do not change this pool calculation.
Reservation, native `maximum_mana` and maximum-mana attack lightning all read the resulting pool.
Mental Conditioning (graph node 38080) supplies raw value 8 and conversion key 9548.
With conversion active, `StrengthMana.Flat` joins the unrounded flat bucket once before mana/armour increases.
Both Strength and Intelligence use final scaled attributes; odd Intelligence retains half mana until final rounding.
The ordinary decimal/`Rating` bounds and every raw-attribute `/set_stat` rebuild remain in place.
The full node gives a fresh Witch 16 mana and 128 Armour; display key 21159 alone enables neither consumer.
The consumer does not enable Phrecia selection or claim the full class.
Automated arithmetic, production-source and actual command/reload checks pass.
Thirteen native checks use a fresh unascended Witch, raw key 4993 and synthetic Plate Vest modifiers.
Fourteen and fifteen Strength grant three groups: maximum mana rises from 56 to 80 at raw value 8.
Sixteen Strength grants four groups and 88 mana; 25% increased mana scales the whole bucket to 110.
The maximum-mana attack-lightning panel follows those final values.
Signed input, explicit zero, removal/reapplication and relog are verified.
A final display-only Strength override does not become a raw input during a later rebuild.
These controls do not select Mental Conditioning or verify idle aura reservation in the native client;
that reservation path has the decrypted command-wire coverage above.

Accuracy's flat and increased passives are summed from `accuracy_rating` and `accuracy_rating_+%`, the weapon-specific
stats according to the equipped weapon shape (`sword_accuracy_rating`, `wand_accuracy_rating_+%`, ...), and the Accuracy
Mastery (`accuracy_rating_per_level`, `dexterity_accuracy_bonus_grants_accuracy_rating_+3_per_dexterity_instead`,
`gain_accuracy_rating_equal_to_intelligence`). Two other effects are target conditions applied at the roll, not in
the pools: `accuracy_rating_+%_final_vs_unique_enemies_from_mastery` (row 15547, PassiveSkillMasteryEffects Accuracy1:
40% more) multiplies the rating when the target's rarity is Unique, and
`accuracy_rating_+%_final_vs_enemies_in_close_range_from_mastery` (row 18375, Accuracy5: 50% more) when the target is in
close range (TargetAccuracy.AgainstTarget).
"Close Range" is the ReminderText row `(Close Range is up to 2 metres)`, which at the 10 units per metre of PoB's
ConfigOptions is the constant 20-unit radius; the server reads radius stat units as grid cells (SkillArea, Righteous
Fire's 18 = 1.8 m), so a target whose centre is within 20 cells of the player is close, exactly 20 inclusive, and
"Nearby" is not the same mechanic.
The target's rarity (`SpawnedMonster.Rarity`) and its tracked position at the hit's resolution time decide both; the two
"more" effects multiply (unique and close: × 2.1) and the product floors to a whole rating.
The default attack samples both actors' current tracked positions after its contact delay.
Ordinary, area and gem projectile attack contacts use these conditions.
Ten native checks allocated connected ordinary paths and selected both effects through real C→S 0x35 requests.
The unconditional native panel stayed at 711; logged rolls used 995 against Unique and 1066 against a close normal.
A close Unique used 1493, while a Unique outside close range used 995.
Moving a target back into range restored the close multiplier, relog preserved both choices, and refund restored 30.
Other conditional stats (nearby ally, marked enemy, low life, frenzy charges) are not modelled, and the panel is not
told the conditions: it keeps the unconditional `accuracy_rating` and, for the Offence
panel's Main Hand / Off Hand Accuracy rows, `main_hand_accuracy_rating` / `off_hand_accuracy_rating`. Its Chance to
Hit rows are sent directly as `main_hand_chance_to_hit_%` / `off_hand_chance_to_hit_%` (and the evasive-monster
variants), against a reference monster of the character's level; `character_sheet_reference_evasion` and
`..._high_dex_evasion` carry that monster's evasion. `/accuracy` states the mastery's per-target values.

**Accuracy source and selected-support correction (issue #75 review).** `AccuracyRating` now collects the
unconditional flat/increased generic and weapon-source buckets with wide signed sums. Pool builds replace
each complete raw source with its developer override, including zero, before deriving accuracy; Precision's
flat contribution participates once and is also removed by an explicit zero. `/set_stat ... off` restores the
underlying source and all implemented accuracy inputs trigger a pool rebuild. Per-level/mastery replacements
follow the same override rule. The exact nonnegative product floors once and saturates at `int.MaxValue`.

`CharacterStats.Pools.AccuracyBase` retains the signed, unrounded base before increased accuracy. A selected
attack's own flat/increased inputs join those original buckets, without adding weapon-local accuracy twice.
`SupportedAccuracy` supplies that profile and the selected main-hand rating, normal hit chance and evasive-target
hit chance. Actual level-one Additional Accuracy contributes 74 flat; quality contributes 1% increased per point.
Linking, unlinking, removing the support or changing the character's attributes rebuilds those three aliases.
Ordinary attack and unrelated spell records retain their own values. Explicit final alias overrides retain the
existing display policy; raw accuracy overrides affect the calculation. Target-conditional Masteries stay out
of the reference-monster estimates. Cannot-evade flags yield 100% in these selected chance estimates.

Decision: retain the original base and combine supported inputs before rounding, rather than adding 74 to an
already increased final rating or dividing that floored rating to reconstruct a lost base. Use the established
whole-source replacement policy for commands, instead of adding a second developer contribution on top of
Precision/items. Pinned PoB `16de4b82d57f1c0de6eb40f37143c32d4da36a02`, `CalcOffence.lua` accuracy section
and `Data/Skills/sup_dex.lua` `SupportAdditionalAccuracy`, supplies the formula and support values; native
catalog support/quality controls match them. This is the accepted 3.29.x reference, not exact 3.29.3b certification.
Automated source/command/Precision restoration, real support lifecycle, flooring, signed and overflow checks pass.
Area gem attacks now consume this profile for evasion and independent critical confirmation at admitted contact.
Misses do not consume impales, roll critical chance or trigger on-hit effects. Spells bypass attack accuracy.
Fourteen additional cases cover Cyclone/Heavy Strike, a real Additional Accuracy support, independent targets,
cannot-evade, spells, cancelled actions and rejected-contact side effects. Gem projectiles now consume the same
profile with forward/piercing/return continuation (see §10). Off-hand scope/execution, conditional/more
accuracy, complete always-hit publication and native checks remain open. Ordinary/selected main-hand
average/DPS estimates now include reference accuracy and critical confirmation as described in §14.

Armour and evasion are summed from the passive tree and the **base types** of the equipped body armour, helmet, gloves
and boots ([13](13-items.md) §1): `base_physical_damage_reduction_rating` / `base_evasion_rating` are flat, while
`physical_damage_reduction_rating_+%`, `evasion_rating_+%`, `evasion_and_physical_damage_reduction_rating_+%`
(Cloth and Chain and similar nodes), `global_defences_+%` and the combined armour/evasion increase are additive
increased modifiers. The overcapped cold resistance's increase is one of them (§12); it applies before the conversion,
so Iron Reflexes' converted evasion keeps it, and monster attacks roll against the boosted rating.
Power of Purpose's raw `keystone_mental_conditioning` flag converts 80% of flat mana to twice as much armour.
Mana and armour increases add on that branch, and its unrounded contribution joins ordinary armour before rounding.
The remaining maximum mana drives reservation and maximum-mana added lightning; Steel Willed reads final armour once.
See [the calculation boundaries and pending native checks](../game/power-of-purpose.md).
**Iron Reflexes**
(`keystone_iron_reflexes`) converts all evasion rating, including the base 15 and
passive/item flat evasion, to armour and removes dexterity's 1% per 5 evasion; the converted part keeps the armour,
evasion and shared defence increases once each.
Equipped armour and the active shield now include local flat and increased modifiers plus multiplicative quality,
rounded per item before the character-wide modifiers and conversion.
The saved Armour component roll selects a rounded base from the item's native minimum/maximum range before local mods.
All three defences share that roll; legacy items without it retain minimum bases.
See [13](13-items.md), Base defences, for the formula and stat sources.
`damage_reduction_rating_from_body_armour_doubled` is PoB's `Armour MORE 100` for the Body Armour slot: the body
armour's local armour after the Ward conversion counts twice, and so does its evasion under Iron Reflexes.
The client's own `physical_damage_reduction_rating` calculator (`0x142737c10`) applies the same `(1 + flag)` factor.
The final `physical_damage_reduction_rating` and `evasion_rating` (with their `_+%`) go to the client. Armour uses
PoB's `armour / (armour + damage × 5) × 100`, rounded and capped at 90% (`DamageModel.ArmourReduction`); evasion uses
the same hit-chance formula as accuracy, so the chance to evade is `100 - AccuracyHitChance(evasion, attacker accuracy)`
(`DamageModel.EvadeChance`). Monster melee rolls the same formula against `DefaultMonsterStats.Accuracy` at the
monster's level and evades before damage; physical monster hits then go through armour and block. `/defences` prints
both against a reference monster of the character's level. Life and Mana use the resolved passive/item pools (§4).
**Chaos Inoculation** (`keystone_chaos_inoculation`) applies to that life: maximum life becomes 1 after the life
modifiers (the character's energy shield stays the real pool), and the player is immune to chaos damage through the
same damage-immunity table as the panel's `chaos_damage_immunity` row. The pre-CI maximum life that the game uses for
stun and ailment thresholds is not modelled.

The default attack starts with the active item's typed local packet or the class's unarmed physical base, plus raw
added attack damage. `PlayerHitDamage` traces conversion/gain before resolving the complete visited-type increase
bucket and applicable more factors. Melee modifiers require actual melee context, so a bow does not inherit Strength's
melee physical increase. Charge more and attack Rage apply once; the final packet feeds both panel and hit rolls.
The separate conversion matrix verifies 32 numeric states across Standard/Ruthless, including inherited source/
destination increases, typed support more, final prohibitions and effective Frenzy charges. Twenty-four use explicit
fields; eight ordinary-attack states prove omitted zero endpoints with actual natural getter returns. One initial
Standard zero baseline is retrospective and seven are prospective; hidden zero-row rendering is not claimed.
Both modes restore complete item/socket contents and pass fresh-login controls. See [20](20-damage.md) §2 for the
frozen input, preservation and diagnostic boundaries. These controls establish panel publication, not native hit contact.
`/set_stat` overrides resolved inputs. The packet, conversion order and damage-over-time model are in
[20-damage.md](20-damage.md); the panel's older `Unarmed.Damage` tuple is only the physical display range.

**Changing a skill after entering:** S→C **0x2bc** on the player with component index 9 (Actor) and the slot-20 data
`f0 0x40, f1 0, skill list`: the list replaces the skill of the same id, new stats included. Live: the swing sped up at
once. The Gateway now sends the 0x20 update instead (above), which also removes skills and updates the character panel.

**Inherent attack-gem speed (#191).** `GrantedEffectsPerLevel.AttackSpeedMultiplier` multiplies weapon attack
rate separately from the player's increased/more speed: Burning Arrow -30%, Heavy Strike -15%, Flicker Strike +20%.
The level-aware catalog accessor follows the same selected-level rule as other GEPL values.
[PoB CalcOffence](https://github.com/PathOfBuildingCommunity/PathOfBuilding/blob/1afbc4cdcc4fe83273ce8e06a51c5cf986999250/src/Modules/CalcOffence.lua#L2299)
multiplies `source.AttackRate` by `1 + attackSpeedMultiplier / 100` before ordinary speed modifiers.
Native `main_hand_attack_speed_+%` registration (`0x1400b3c1d`) selects getter `0x142709e50`.
`0x14270a02b`–`0x14270a0a3` combines increased speed (0x211d) with MORE speed (0x531d) in single precision,
subtracts 100, adds signed 0.5 and truncates to an integer, flooring the result at −99. This is midpoint rounding away
from zero before converting speed to time. The server uses that final percent for supported main/off-hand timing;
it no longer retains fractional percent until after division or first rounds an inherent-adjusted base duration.
The total base fields (0x221a/0x221b) stay the weapon's base ms; the final speed and APS carry the multiplier.
Frida 2026-10-31 at the clip's speed setup (`0x141b0d420`), Witch
with a 714 ms bow: Burning Arrow with 0x221a 1020 played for 1.457 s; with 714 it plays for 1.02 s, and Tornado Shot for
0.892 s. The ordinary attack stays 0.714 s. Dual wield and melee attack gems were not traced.
Gem pacing, attack contact/projectile release and channel intervals share the server's duration.
Ordinary attacks and non-attack skills retain their previous paths.

A clip longer than its attack plays linearly. When the attack outlasts the clip, `0x141b0d420` (events found by
`0x141b0d090`) plays the outside of the clip's `slow_begin`..`slow_end` span at normal speed and stretches the span
instead, so the contact keyframe is no longer a plain fraction of the attack; the server's `AttackContactDelay` assumes it
is for attack gems. The 1.457 s attack above did this (span 223..394 ms, speed 0.305, contact at about 785 ms, measured).
A slower weapon or a negative player speed would still reach it. So does the default wand attack: the 0.667 s attack
holds the 600 ms `attack1_wand` clip's span 150..235 for 152 ms, so its contact plays about 0.367 s in, not at 0.333.
A lockstep client's own bolt leaves on the frame tick after it ([07](07-latency-visibility-movement.md) §6): frame 12
of 33 ms (live 2026-11-05, 38 of 39), which bounds the release to 0.363..0.396 s and rules out the linear 0.333 (frame
11); 0.367 is the model's value, consistent with that. The span takes up at most 8 times its length (`0x141b0d690`
passes the clip's length, or the ACT's `attack_time`).

The default attack's clip is the class ACT's stance `Melee` entry (`data/animation-contacts.json` "defaultAttack",
`scripts/re/anim_contacts.py`): a rig clip (`attack1_wand`; `attack1_bow` with `item_animation`, the bow's own rig), or
a *view* of one that the class's `<Class>NoWind.ao` defines (`view_of`/`view_name`/`view_begin`/`view_end`:
`attack_sword_01a` is `doublestrike_sword` up to 365 ms, `attack_sword_01b` from 365 ms, and the client plays the two in
an order not predicted: 51 sword swings, no sequence seed found), with an `attack_time` budget in seconds
(`"attack_sword_01a:attack_time=0.45"`; daggers and claws 0.5, unarmed 0.55, staves and two-handers 0.7; wands and bows
none). A budgeted view plays over its budget and, when the attack time is longer, is stretched to it before the contact
(live 2026-11-03, Ranger, Rusted Sword at 0.645 s: 01a at 0.81 of the clip's speed for 100 ms, 0.29 through 430 ms,
0.81 again, its contact at 299 ms playing 0.56 s into the swing; 01b at 1.62, 0.38 and 1.62, its contact at 534 ms at
0.52 s), so the hit lands late in the swing, not at the attack1 keyframe's 0.45 of it. `DefaultAttackClip.ContactSeconds`
follows this (an attack shorter than the budget is taken to compress the view: not measured); a clip without a budget
is taken to stretch to the attack (the wand's 300 of 600 ms contact played 0.333 s into a 0.667 s attack; the bow's
1066 ms clip played at 1.49 throughout a 0.714 s attack). A Move the client holds during the swing runs at the clip's
`lock_cancelling` keyframe where it has one (`attack1_bow`: 600 ms, after the contact at 399; live 2026-11-03, Moves
0.37 to 0.40 s into a 0.714 s attack ran at 0.40 to 0.43 s, later ones at once), else at the contact (the wand's and the
sword's clips carry none): `DefaultAttackClip.CutInSeconds`.
An attack gem plays the clip its class ACT gives its action's row in the weapon's stance (`SkillAnimations.Key`,
`AnimationContacts.ActionClip`): a rig clip or an .ao view, played over its `attack_time` budget.
The stance is the hands' ItemStances Ids, main hand first (`DaggerOneHandSword`, `BowQuiver`; a two-hand axe is
`TwoHandMace`, a thrusting sword `OneHandSwordThrusting`), "Town" added in town (`0x141e9da30`): `WeaponProfile.Stance`.
A pair the .act has no block for (a wand with another weapon) leaves the actor in its previous stance (`0x141e9d330`),
which the server does not track: it reads the weapon flags then.
A `then` pool is a combo the client plays in turn, starting over after a pause (a mace's Glacial Hammer:
`attack_maul_01a`, `attack_maul_01b`, `bash1_mace`).
Its Move runs at its `lock_cancelling` keyframe, else its contact (Cleave's at 633 of 1133 ms), but not while the clip
is inside a damage window of the .ao's Melee block (`damage_patterns` key frames, one 1/30 s frame added:
`0x141ca21a0` → `0x141e093c0`).
`attack_maul_01a`, contact 499 of 566 ms with a window to 530, runs it only at its end
(`ActionClip.AttackCutInSeconds`).
The actor keeps a combo's next step per Animation row and moves it on when the action ends (`0x141e9e8d0`,
`0x141e952d0`).
When another animation starts (idle, a walk, another skill) it keeps the combo aside for one second of frame time
(`0x141e9ee20` sets the countdown to 1.0, the actor's tick `0x141e957f0` runs it down): a use of the same row in that
second goes on with it, a later one starts over.
It keeps only one: another combo row starts the earlier one over; an action without a combo leaves it.
Combos (`then` pools) exist only for attacks: Glacial Hammer, Ground Slam, Heavy Strike, Holy Slam, Coiling Assault,
Slice and Dice, and `Melee` with swords, claws, daggers, staves, two-hand maces and unarmed (not bows or wands).
One-hand maces use the sword stance pool too: the Marauder's Driftwood Club plays `attack_sword_01a`,
the 0..387 ms view of `doublestrike_sword`, with a 0.5 s budget.
Falling back to `attack1_maul` releases the server's next Move while the client still queues it;
the attack completion then discards that queued walk's path (`0x141e95f10` → `0x141e9b860`).

Burning Arrow's muzzle flash is `Projectiles.MiscAnimatedFlash` (row 3657), which `DefaultArrow` does not have. The client
creates an effect object at the clip's contact, without a server message: in the same trace at about 375 ms after the
action starts (contact 399 ms at speed 1.045 is 382 ms), and the server's arrow arrived at about 450 ms. That the object
is this flash is inferred from its time and what the user saw, not read from its path.
Attack projectiles the server creates are therefore released 60 ms before the contact (`AttackReleaseDelay`,
`Game_RELEASE_LEAD_MS`). Measured on localhost after it: flash 373-375 ms, arrow 400-401 ms in the typical shots; the
default arrow 264-267 ms or 319-320 ms against a 267 ms contact. Arrival barely varied despite the 30 Hz release tick,
which suggests the client takes packets on its own cadence (not established); a larger lead may not close the rest.
This excludes support/conditional/per-charge speed, skill-specific attack-time overrides and off-hand alternation rules.
Selected supported attacks publish their completed typed packet, clearing removed damage types and sharing the
weapon-local packet with contact/release calculations. Pre-critical average/DPS remains the existing local convention;
critical weighting and special skill mechanics remain separate work. See [20](20-damage.md) §2a for local item damage.
No generator output changes are needed: the multiplier is already extracted.

## 5. Combat timing (Gateway `Attack`)

1. C→S 0x24 arrives when the player clicks, before the client walks into range. The server walks its position estimate
   toward the monster and stops at the first cell within `MaxAttackDistance` (`PlayerWalk.Approach`).
2. On arrival it starts the swing: the 0x1ab echo (from the stop cell, aimed at the monster). Echoing at the click made
   the client swing on the spot, out of range.
3. At the swing's contact point it rolls the accuracy check and, on a hit, lowers the monster's life with 0x1b1. The
   contact point is the stance clip's contact as the client plays it (§4, `DefaultAttackContactDelay`: a one-hand
   sword's 0.56 s into a 0.645 s swing), or without pool data the active weapon's `attack1_<weapon>` clip contact
   keyframe (`AnimationContacts.AttackContact`: its shield or dual-wield variant, then any attack1 of that weapon, else
   0.4) as a fraction of the attack time.
   Only an actual timed walk from the original cell to a different stop cell adds the walk-in compensation
   (`Game_HIT_OFFSET_MS`, default 150 ms); stationary attacks use the native keyframe without that extra delay.
   `DefaultAttackContactDelay` receives the original cells and departure/arrival times from the production attack.
   It never lands later than the next held attack may start (a quarter early, less 50 ms:
   `AttackTiming.ContactDelay`), because that attack cancels a hit still waiting. The chance is PoB's `calcs.hitChance`: `accuracy / (accuracy + (evasion / 5)^0.9) × 125`,
   rounded and clamped to 5..100, with the monster's `DefaultMonsterStats.Evasion` at its level. The player's accuracy
   for this roll is the pools' rating raised by the Accuracy Mastery's target conditions under
   `TargetAccuracy.AgainstTarget` at the target's own rarity and position at that moment (§4). Ordinary attacks now
   use the defender's entropy and independent critical confirmation ([20 §2h](20-damage.md#2h-ordinary-attack-evasion-and-critical-confirmation)). A miss is logged and
   sends no life update; spells do not roll accuracy and always hit.
4. Any later player action (0x25 move, another 0x24) cancels pending contact/release (`Player.ActionCount`).
   A ranged projectile already created keeps its own area lifetime and can still collide after the player moves.
5. Pacing: one swing per attack time. While the button is held the client sends one 0x24 per swing; a swing may
   arrive up to a quarter of an attack early (jitter) and the schedule stays on the client's cadence. When the server
   thought the swing took 833 ms instead of 757 ms it fell behind and dropped every third or fourth swing, which then
   animated without damage.

**Critical strikes.** The server rolls a hit's critical chance after the damage roll: `(intrinsic base + added base)
× (1 + increased critical strike chance / 100) × applicable more/less factors`, capped at 100%, then multiplies damage by the final multiplier
(150% plus
`base_critical_strike_multiplier_+`), as PoB's `CalcOffence` does. PoB's `unarmedWeaponData[class].CritChance = 0`
and `base_critical_strike_multiplier = 150` are the defaults used here. The base is the equipped main hand's
`WeaponTypes.dat` `Critical` permyriad (830 = 8.30%); unarmed is 0. Two pure base stats replace that base before the
global increases, the way PoB's `WeaponBaseCritChance` override replaces an attack pass's
[source.CritChance](https://github.com/PathOfBuildingCommunity/PathOfBuilding/blob/16de4b82d57f1c0de6eb40f37143c32d4da36a02/src/Modules/CalcOffence.lua#L2003-L2012)
only when that hand's weapon type is not "None" (ModParser gets it from "Base Critical Strike Chance for Attacks
with Weapons is X%").
`override_weapon_base_critical_strike_chance` (Stats.dat row 9892, client key 9893, permyriad) is the armed main
hand's base: Slayer Overwhelm (graph id 17315) grants 800 = 8.00%, and the Blind Prophet position's
Sightless (graph id 24698) grants 900 = 9.00%.
`base_melee_critical_strike_chance_while_unarmed_%` (Stats.dat row 3906,
client key 3907, permyriad; the Behemoth position's Final Blow, graph id 10135, grants 1000 = 10.00%) fills the unarmed
melee attack that has no weapon base. Each is a base, not a fixed final chance: the generic
`critical_strike_chance_+%` increases still apply on top. A weapon hand keeps the unarmed base out, an unarmed
context keeps the weapon override out, and `SpellCriticalStrike`'s spell route reads neither.
Righteous Providence adds the lower of the player's final Strength and Intelligence to increased critical strike chance.
The active weapon set determines the attack base and weapon-specific increases; an inactive weapon grants neither.
`global_cannot_crit`, `virtual_global_cannot_crit` and `cannot_critical_strike_with_attacks` suppress attack crits.
The pool builds the base once in `AttackBaseCriticalStrike`.
`AddedBaseCriticalStrike` adds raw `additional_base_critical_strike_chance` and the applicable
`attack_additional_critical_strike_chance_permyriad` or `spell_additional_critical_strike_chance_permyriad` after the
intrinsic base or its replacement, before increased chance. Actor and selected skill/support sources enter once;
published final chance is never an input. Weapon-local `local_critical_strike_chance` adds to the native weapon base
before `local_critical_strike_chance_+%`; that rounded permyriad becomes the intrinsic weapon input.
Signed BASE and increased sums remain wide through the completed expression, then round halfway up and cap.
`CriticalChanceFinal` now handles four unconditional native MORE/LESS inputs: Controlled Destruction's
`support_controlled_destruction_critical_strike_chance_+%_final`,
`support_multiple_projectiles_critical_strike_chance_+%_final`, `unique_critical_strike_chance_+%_final` and
`active_skill_critical_strike_chance_+%_final`. Player and own contributions to one raw stat sum before its factor;
different factors multiply after BASE/INC and before the final cap. Nonpositive base/INC/factors produce zero
instead of allowing two negative terms to create a positive chance. Final display aliases are not read back.
Exact rational intermediates avoid overflow and preserve the existing half-up permyriad boundary even when
large developer values and opposing sources compose. `/set_stat` recognizes each input for pool refresh.

Real level-one Controlled Destruction supplies -80: a skill at 10% becomes 2%, while the unrelated/default
skills retain their own chance. It affects supported attacks as well as spells, although its more-damage benefit
is spell-only. The actual `LessCriticalStrikeChanceAmulet17` modifier supplies -40, turning the ordinary test
weapon's 10% into 6%; a source override of zero and item removal restore 10%. Source, qualification and link
changes agree with selected publication and actual critical draws in parsed melee/bow/projectile/area contacts.

Evidence: local reference library `pob/skills/SupportControlledDestruction`, pinned PoB
`16de4b82d57f1c0de6eb40f37143c32d4da36a02`, maps the -80 source to `CritChance MORE` with no attack/spell
restriction. `CalcOffence.lua` lines 3102–3111 multiply BASE, INC and MORE before rounding/capping. The native
stat descriptions identify the other three inputs as more/less critical chance. This is a labelled 3.29.x fallback,
with current native verification pending. Decision: use an explicit evidenced source list and one exact final
projection; applying LESS after an already capped chance would incorrectly turn a pre-cap 200% × 20% into
20% instead of 40%. The alternative of treating every matching stat name as unconditional would incorrectly
enable target/owner conditions. Conditional more chance, guaranteed-critical effects, off-hand critical chance
publication/execution and attack critical confirmation remain separate implementation work.
Linked Increased Critical Strikes contributes its own BASE and increased chance once through the shared calculation.
Real native item modifiers, mode-specific Ascendant Assassin sources, local ordering, source removal, explicit zero
and selected supports have automated coverage; combined results are in §14.
The bounded selected-spell native controls below cover actor-plus-own BASE before increased chance.
The local-flat fixture retains its real no-extra-critical-damage flag; its chance checks do not certify multiplier
behavior. The formulas follow pinned PoB `16de4b8` as a labelled 3.29.x fallback, without exact official rounding proof.

On source `0aabeb6`, sixteen positive selected Fireball controls pass at actual level 100 in Standard and Ruthless.
Fireball and Increased Critical Strikes are genuine L1/Q0 gems in a two-white-socket linked host.
An in-range native spell BASE50 vector (Mods row 8490, HASH16 8721) supplies the actor source on a controlled carrier.
The support supplies BASE200 and 60% increased chance once, so `(500 + 50 + 200) × 1.60 = 1200` permyriad.
An in-range +100 all-attributes qualifier gives final attributes 114/114/132.
Fresh owned Actor/primary records and natural selected getters bind key554 to exact converter14/function15 text.

| Stage in each mode | Sources after the ordinary refresh | Selected permyriad / native text |
|---|---|---|
| C0 | Fireball alone | 500 / `5%` |
| C1 | Add actor BASE50 | 550 / `5.5%` |
| C2 | Link Increased Critical Strikes | 1200 / `12%` |
| C3 | Remove the support | 550 / `5.5%` |
| C4 | Reinsert the support | 1200 / `12%` |
| C5 | Remove actor BASE50, retain the support | 1120 / `11.2%` |
| C6 | Restore actor BASE50 and relog | 1200 / `12%` |
| C7 | Remove actor BASE50 and the support | 500 / `5%` |

Two further controls prove current Fireball identity disappears after removing its gem; they do not prove numeric zero.
Two D0 default sentinels observe their own current primary/DPS receiver and raw spell fallback550.
The original Standard D0 verdict remains UNPROVED: its assessor required C2's old Fireball instance pointer
to survive a source refresh, although the ordinary skill update can replace an object with the same skill ID.
Separately reviewed sentinel-v2 was authored after that capture and frozen before the Ruthless sentinel capture.
It checks the unique current Fireball ID/effect and a distinct current Default object, with C2's source-equal 1200
numeric capture explicitly historical; it makes no simultaneous current Fireball primary/receiver claim.
Original frozen inputs, scalar expectations and the failed verdict remain unchanged.

Canonical full item payloads, cells, empty host, returned gems and full flask charges were restored.
Ordinary unsocketing retained gem placement remaps 603/604 to 607/606 in both modes, without database normalization.
All eight identities, original account/probes, both stash banks, all 40 tabs/meta and four nonparticipant saves held.
Participant last-played timestamps and the saved slot2 Fireball intent changed normally; Ruthless current Life
1345 → 1245 retained the temporary qualifier-removal maximum clamp, and restoration did not heal it.
Cleanup passed with all 774 frozen hashes unchanged; the post-run audit matched 773 source hashes.
Observers/client were detached/closed, and normal `data/characters.db` services were restored.
Evidence is under `artifacts/issue75-completion/selected-crit-native/`, its sibling assessment directory and
`artifacts/issue75-completion/selected-crit-native-preservation/post-run-audit.json`.
These controls establish selected publication, not native critical hits, rendered zero, legal carrier acquisition,
attack/local-weapon/Assassin coverage, exact official rounding or a complete issue75 row.

`/set_stat` replaces its source value and rebuilds the pools for critical-chance inputs and prohibitions.
The panel's final `main_hand_critical_strike_chance` and the rolls share that result.
Generic and spell increases use the same effective raw inputs as `CharacterPlayerStats`: a development value,
including zero, replaces that stat's complete passive/equipment/aura sum.
The attack and pooled spell reference report those effective increased percentages, so `/crit` agrees with the rolls.
The attack base feeds shared `AddedBaseCriticalStrike` evaluation used by pools, selected panels and hit rolls.
Nonnegative half permyriad values round up: a 650 base with +1% increased gives 657.
Generic and applicable typed inputs are summed as signed `long` values before the final cap;
large positive and negative inputs may cancel before clamping.
The earlier native checks elsewhere in this section belong to the original PR head `8c4c62d`.
The shared half-up midpoint and remaining resolved contexts still need native checks.
Signed increases stay in 64 bits through the pool and player-plus-skill sum; only final native values are bounded.
Pool refresh uses exact supported stat names; unsupported conditional or minion stats do not rebuild pools.
Pool rebuilding runs outside the monster lock and retries if another rebuild changes the pools before assignment.

**Conditional critical policy (#242).**
The supplied 3.29.3c static evidence identifies `0x1427ec030` as the virtual critical-extra-roll getter.
It adds `extra_critical_rolls`, `extra_critical_rolls_while_on_low_life` when virtual stat 7751 holds,
`extra_critical_rolls_during_focus` while `has_focus` holds, and one for `keystone_sharp_and_brittle`.
Its final signed clamp at `0x1427ec5a9` is -1..1, after the addition; two lucky sources still mean two total rolls.
There is no Attack or Melee restriction on the low-life term, so supported spell hits qualify too.
`CriticalStrikePolicy` and `Game.CriticalStrikes` consume those raw inputs independently of any class choice.
Low life is derived from current living owner Life and maximum Life with an inclusive 50% default threshold.
`low_life_threshold_%_override` takes precedence over `low_life_threshold_%` when positive.
The not-full-Life and Vulnerability count-as-low-life flags use current Life and current curse-state stats.
The Focus skill and curse application lifecycles are not implemented by this critical policy.

The existing positive-chance `Next(10000)` stays after the damage packet's original per-type draws.
A nonzero signed extra adds exactly one following `Next(10000)` even if the first draw decides the result.
Positive luck combines with OR, negative luck with AND, and zero luck uses only the original draw.
This ordering is LocalExile's local RNG policy, not an established official-server RNG sequence.
Cannot-crit flags take precedence and consume no critical draws, including under lucky conditions.
Ordinary attacks and supported skills now retain a shared `SkillCriticalRoll`:
luck is captured when their cost/admission commits, and all area targets, volley projectiles, piercing/return hits
and existing impact-area callbacks compare the same roll against their current critical chance/prohibition.
Channelled attack cycles start separate contexts. A blocked/evaded contact does not consume a critical draw.
Ordinary melee captures luck after its approach, when the swing reserves pacing. Object-targeted bows capture
there too; ground bows capture inside their accepted input/pacing gate. Both carry the context through queued
confirmation and release. Ordinary bow arrows retain the existing released damage/chance/multiplier snapshot;
cannot-crit flags still read the live owner at impact. Broader snapshot lifetimes remain a separate review.
No additional packet, accuracy or impale draw is introduced by the policy.

[Mark_GGG's mechanics answer](https://www.pathofexile.com/forum/view-thread/1676002/filter-account-type/staff/page/1)
distinguishes the per-use random roll from each hit's critical-chance comparison (Abyssal Cry answer), and says
luck acts when that roll is made (Diamond Flask answer). This corrects the prior assumption that each accepted
gem hit should reroll luck. Native extra-roll getter evidence establishes the source formula, not its lifetime.
Decision: retain one sampled number rather than caching a critical/noncritical boolean; changed chances and
later prohibition must still affect each hit. Capture luck at admitted use rather than its first target.
Random numbers are allocated lazily on the first admitted, non-prohibited positive-chance hit; this preserves
the existing cancelled/missed-action RNG behavior without asserting an official allocation sequence.
Critical accuracy confirmation remains a separate random test for each landed attack hit.
Twenty-two new cases cover shared area/volley/pierce/return/impact-area rolls, signed luck, independent confirmation,
separate uses and chance/prohibition changes between targets. Four parsed gem controls now verify use-time
luck across a later Life change. A further 20 ordinary controls cover both directions of Life/Focus/raw-source
changes behind queued confirmation for melee/object-bow/ground-bow, and changes during a melee approach.
The first 18 reproduced contact-time resampling before correction. Existing release/prohibition and signed-source
controls now assert admission luck. Decision: capture when the swing starts rather than the initial walk-in click,
and carry that state through the released arrow rather than refreshing it at release/impact. Preserve the other
bow snapshots pending specific evidence instead of changing all offensive lifetimes together.
Native and broader repeat/skill exceptions remain open.

`unarmed_melee_attack_critical_strike_multiplier_+` adds points to the ordinary multiplier only for an active
empty-hand melee Attack context without Spell; an inactive-set weapon cannot arm that context.
A selected ranged attack and every spell exclude it, including when their owner is unarmed.
The unarmed melee base also stays out of a selected ranged attack's chance.
Final Blow's raw graph node 10135 grants 1000 base permyriad, one low-life extra roll and 50 multiplier points.
The generic consumer uses the raw stats; it adds no ascendancy choice, class or node-allocation behavior.
Default and selected supported panel multipliers use the same context and add linked support bonuses once.
The panel retains the ordinary permyriad chance; `virtual_extra_critical_rolls` carries the separate lucky policy.
`virtual_on_low_life` and the selected skill's extra-roll virtual follow current owner state.
The player tick refreshes player/skill stats when Life, Focus or the effective extra-roll condition changes.
Combat samples contact state directly and does not wait for that panel refresh cadence.
Full player-stat and Actor refreshes use the shared `SendPlayerStatSnapshot` factory inside the connection's send gate.
The factory locks `Monsters`, rejects closed/leaving connections and samples current stats at send time.
A queued character or charge refresh cannot replay old low-life virtuals or an earlier active-weapon multiplier.
Held-gate wire regressions cover both directions across the 50% boundary and active-set swaps in both packet kinds.

Automated tests parse `0x24` into the actual object-use route and check Life losses and deterministic critical draws.
Controls cover default contact, ordinary bows, linked melee/ranged attacks, spell projectiles and spell areas,
the 50% boundary, signed cancellation/clamping, live state changes, active sets and cannot-crit precedence.
The existing module initializer supplies the checkout root once; production catalogs retain relative `data/` paths.
The tests consume node 10135's raw stats without allocating an ascendancy node or selecting a Phrecia class.
An unselected ascendancy refund is refused without spending points; removing the raw inputs clears the policy.
Upstream's separate ascendancy lifecycle and `AscendancyClientCompatibility` play gate remain unchanged.
A successful paid Final Blow refund is not established by these raw-source controls or the native checks below.
Fifteen native checks used a new unascended Marauder with raw inputs.
The active empty hand dealt a 200-damage critical hit; an active wand dealt 150, and an inactive wand did not suppress
its empty alternate hand's 200 multiplier.
Removing the raw bonus restored 150.
A 66-Life owner at 34 Life was above low life, at exactly 33 was low life, and remained low at 32.
Native received virtuals confirmed signed cancellation, the one-extra-roll clamp, unlucky state and condition clearing.
Cannot-crit forced an actual noncritical 100-damage hit despite a capped base chance and positive luck.
Healing, death and relog cleared the conditional state.
The spell multiplier stayed 150 while the unarmed melee multiplier was 200.
The hit checks exercise the default attack; supported spell/projectile contacts and exact RNG draw order are covered
by deterministic automated tests, not a native statistical-distribution claim.
The fifteen controls were also repeated on the resolved `effb797` composition.
The Fortification combination below has automated coverage; the native controls do not allocate Final Blow.
The merged Fortification path uses the same resolved critical multiplier as target damage.
Its source is the direct rolled packet before target mitigation and excludes stored Impale damage.
A parsed default-attack control with raw stats deals 200 damage to a 400-Life target and grants 14 Fortification.
Removing the unarmed bonus gives 150 damage and 12 stacks; cannot-crit gives 100 damage and 10 stacks.
These are automated checks of LocalExile's explicit Fortification generation model, not new native evidence.
Once Phrecia play is compatible, allocate/refund node 10135.
Verify that base, multiplier and conditional luck clear together.

**Existing base-chance native checks (historical).**
Twelve real-client checks used a fresh synthetic character and read the client's received stat values.
A Driftwood Wand's 830 became 800 and 900; 100% increased chance raised 900 to 1800, then cannot-crit set it to zero.
Switching to an empty second set gave zero despite the inactive wand; the unarmed base gave 1000.
Switching back restored 900, clearing the weapon override restored 830, and relog cleared the development overrides.
Automated regressions also cover generic/spell development increases, aura replacement and active-hand increases.
Five follow-up native getter checks verify the corrected development inputs on a new synthetic character.
With weapon base 900, generic increase 0 gives attack 900 and the pooled spell reference 500;
generic 100 gives 1800 and 1000, then spell-specific 50 changes only the spell reference to 1250.
Generic `int.MaxValue` with that spell modifier caps both chances at 10000; `int.MinValue` clears both.
The Gateway runs from its checkout root with repository-relative catalogs during these checks.
These checks validate the generic stat consumers; ascendancy allocation remains in its separate lifecycle change.
Spells use their own level's `GrantedEffectStatSetsPerLevel.SpellCritChance`:
Fireball 500 (5.00%), Freezing Pulse and Ice Nova 750, Arc 600, Scorching Ray 0.
`SkillCatalog.SpellCritChance` returns null for missing/invalid data, distinct from a known zero.
Missing/negative intrinsic data fails closed; a known zero can receive ordinary added BASE.
The unconditional passive stats are summed into `CharacterStats.Pools`: generic `critical_strike_chance_+%` and
`base_critical_strike_multiplier_+` for both attacks and spells, the attack/melee/weapon-shape chance and multiplier
stats for attacks, and `spell_critical_strike_chance_+%` / `base_spell_critical_strike_multiplier_+` for spells. The final
`main_hand_critical_strike_chance` / `_multiplier` and `spell_critical_strike_chance` / `_multiplier` stats go to the
client, so the Offence panel shows them.
`SpellCriticalStrike` shares the raw player-plus-skill increased-chance calculation between `GemSkills` and projectile/
area spell hits; the old final Fireball-based player display chance is not added as another input.
The overcapped lightning resistance's increase reaches that calculation through `CharacterPlayerStats`, which adds the
pools' stored derived value to the raw `critical_strike_chance_+%` once (§12); the attack and panel chances fold the
same value in `PoolsFor` instead.
Precision and Zealotry expose their existing crit bonuses through `AuraCatalog.RawStats` for that calculation.
Pool construction still reads passives/items and adds `AuraCatalog.Bonus` once; it does not read `RawStats` back.
The result rounds to integer permyriad, halves away from zero, then caps at 0–10000, matching
[PoB CalcOffence](https://github.com/PathOfBuildingCommunity/PathOfBuilding/blob/16de4b82d57f1c0de6eb40f37143c32d4da36a02/src/Modules/CalcOffence.lua#L3022-L3027).
`global_cannot_crit` and `virtual_global_cannot_crit` disable the supported spell roll.
Ordinary increased chance cannot make a known zero-base spell crit.
Always-crit is separate: while `always_crit_while_holding_fishing_rod` is set (Surfcaster Baited Breath) and the
active main hand holds a usable Fishing Rod, `RollCriticalStrike` makes every attack and spell hit critical without a
draw, a 0% base included; a cannot-crit flag still wins.
The attack, pooled spell and per-skill chances then show 10000 where they were above 0 (wiki: a 0% base still shows
no chance). Native `virtual_always_crit` (0x2549, calculator `0x1427625b0`) reads the stat only for
`main_hand_weapon_type` 15; [surfcaster.md](../game/surfcaster.md) has the details.
`SkillHitPlan.CanHit` still rejects hitless or missing selected skills before added BASE is evaluated.
The selected skill's spell rows also require `casting_spell = 1` (CharacterPanelStats `Spell_CritChance`);
the main-hand rows exclude that flag.
`EffectStats` supplies it only for an actual ActiveSkillType Spell without Attack, and sends zero otherwise.
Warcries are not classified as spells merely because they are not attacks.
Area and projectile hits use the same actual Attack/Spell types, with Attack taking precedence for a mixed type.
Bow attack projectiles retain their weapon damage, damage effectiveness, attack critical chance and multiplier;
the spell-specific calculation applies only to the spell route.
`SkillHitPlan` rejects unsupported types and spells without extracted hit damage before building a weapon packet or
rolling critical chance, so Scorching Ray, Righteous Fire and warcries cannot fall through to a wand hit.
This adds no beam or damage-over-time implementation.
The copied-save baseline recorded stored spell chance 500 for both Fireball and Freezing Pulse,
and the selected Freezing Pulse panel still showed main-hand rows (main-hand crit 830).
Native getters also read the stored 500; evidence is `logs/spell-crit-baseline.json` in the validation checkout.
Copied-save native panel/getter checks now show Fireball 5%, Freezing Pulse and Ice Nova 7.5%, and Arc 6%.
With 100% increased generic crit they show Fireball 10% and Freezing Pulse 15%; adding another 100% spell crit gives
15% and 22.5%, respectively, so the inputs add once.
`global_cannot_crit = 1` makes the native skill chance zero and hides its critical row.
After clearing those modifiers and relogging, Freezing Pulse still shows 7.5%.
Scorching Ray remains explicitly zero with 100000% increased generic crit; its actual cast caused no weapon hit or
critical roll against a nearby 86-life Ash Harvester.
On the same connection, Fireball with that increased chance dealt a logged 22-damage critical hit, leaving 64 life.
The final Arc/Ice Nova and hitless-spell checks used the reviewed type-routing fix.
Evidence: validation `logs/spell-crit-{after-default,after-generic100,after-combined100,after-disabled,after-relog,
final-arc-ice,final-scorching-ray}.json`, `spell-critical-live-summary.json` and `live-gateway.log`.
Native probes reported no errors.
Catalog, raw-source, aura, flag, rounding, hit routing and roll-boundary checks are also automated.
Timed, charge, enemy-state and other conditional/more critical mechanics remain outside this slice.
`/crit` prints the attack values and the legacy pooled 5%-base spell reference, not the selected gem's chance.

**Impale (review correction).** Ordinary melee/bow and supported projectile/area contacts now share actual rolled
physical damage, including the inflicting owner's critical multiplier, before target mitigation. Each instance stores
10% times impale effect and lasts five later hits or eight game-time seconds, modified by its captured hit-count and
duration inputs. Any later accepted hit can trigger existing impales, including spells and zero-damage hits.
Their sum resolves as separate reflected physical damage, with target physical reduction and generic damage taken
once; it does not inherit the triggering hit's critical multiplier, conversion, spell-only damage taken or return
multiplier. Existing instances consume a hit before a new instance is added. There is no artificial five-stack cap.
Killing hits retain instances on the corpse until expiry/removal. See [20-damage.md](20-damage.md) §3a for source
scope, lifecycle gates, evidence, decisions and remaining conditional mechanics.
The 2026-10-20 native observations exercised the old maximum-roll, capped, clear-on-death implementation and do
not verify this corrected implementation. Current-branch native validation remains pending.

Exits use the same approach (`ExitReach` = 6 cells) before the area change or the instance list.

**Life bar on death:** when life reaches 0 the client's Life tick (`0x141e70730`) stops notifying its listeners, so the
mini life bar over the monster kept its last value. The bar entry (`0x140220e50` computes its flags; `0x140222370`
decides visibility) also listens to stats (`0x140220fd0`): `hide_mini_life_bar` (0x2a8b) or `virtual_is_hidden_monster`
(0x59d0) hide it. The Gateway sends 0x1b3 `hide_mini_life_bar = 1` on the monster with the killing 0x1b1. Live: the bar
disappears.

## 6. Monsters attack

Live 2026-10-17: Hungry Corpses walk up, swing (animated) and lower the player's life; walking away dodges a swing.

- **Skill.** A monster's Actor gets the same skill list as the player (slot 20, f0 0x40) with its MonsterVarieties
  `GrantedEffectsKeys[0]` (Hungry Corpse: 406 `Melee`). Monster effects have per-level rows only for some levels, so
  `SkillCatalog.FindByRow` takes the highest GEPL / GESSPL level at or below the monster's (Melee: level 1, GEPL 4394).
  Id 0x0102, like the player's (no ActionType masks to it).
  A bond, mark or souls effect is not an attack: the client links its action to a second entity the server never
  names. Dominus' first effect, `DominusChillingBond`, used as his swing crashed the client at `0x1401297ca` a frame
  after his first action: `0x141a2bbb0` looked up entity 0 and `0x141a2c120` linked the effect to the null result
  (live 2026-11-05). `MavenNucleus.CombatEffect` skips them; Dominus swings `DominusLightningSlam`. As his summon
  (the generic AI's first granted effect) it raised a `ChillingBondTotem` whose own bond cast crashed the client at
  the same address (#1952): `MonsterTotemOf` raises no `DominusChillingBond` totem.
  FireShield reads the action's target Life component at contact (`0x141d33500`); its monster self-cast points to
  the caster. Doedre's Screech likewise reads the target's height (`0x1414469a0`), using the caster as the target
  for the campaign's caster-centred version.
- **Stats.** The final attack stats (`MonsterAttack.Stats`): attack time = MonsterVarieties `AttackSpeed` (2400 ms),
  reach = `MaximumAttackDistance` (8), damage = DefaultMonsterStats `Damage` (`MinionDamage` for an IsPlayerMinion
  type) at the level × `DamageMultiplier` / 100
  with a ±20% spread (the spread is assumed), then the monster's mods (its rarity's, its affixes: damage, attack time,
  extra fire / cold / lightning / chaos; [14](14-monster-packs.md) §5). They go in the monster's Stats component and
  in the skill.
- **`skill_is_non_pathing` (0x4f32) on the skill.** The Melee action's begin (vtable +0x38 `0x14193df80`) is just that
  stat: when 0, the action runner (`0x141e94900`) sends the action through the client's own walk-into-range step,
  which drops a server-driven monster's queued attack in the same frame (traced: created, queued, both checks passed,
  then neither current nor queued). The server walks the monster itself, so the skill is non-pathing. Only on the
  skill: on the monster's Stats component it also stops its Move action from pathing (the monsters stood still).
- **A monster's skill art is on its record too.** GrantedEffects `__col23` is the effect's `skill_art_variation`
  (SkillArtVariations' Variants of its skill: Izaro's Upheaval 5 `Ornaments`, his Leap Slam 5 `LabyrinthBoss`); without
  it his Upheaval drew Glacial Cascade's ice (live). `SkillCatalog.ArtVariation`. A player's skill sends it plus the worn
  effect's value ([23](23-microtransactions.md) §3).
- **A skill played in place leaves the walk running** on a predictive client too. A Move ends it, but the client refuses a
  Move under 3 cells from the monster (`0x141949a20`), and then the walk goes on through the cast: measured up to 119
  cells (`trace-sync.js`), and the next order puts the monster back on the server's cell. An Upheaval or a VollCharge aimed
  at the player's object (flag 0x80) walks up to the player or dashes where the client's own player is; aimed at a cell, it
  goes where the server says. VollCharge's dash is about 60 cells at 270 cells/s, from 1.6 s after the order.
- **An `.ot`'s stats apply on the client:** LabyrinthBoss.ot's `base_movement_velocity_+%` 15 walks Izaro at 41 cells/s where
  MonsterVarieties says 36 (measured). The catalog does not read `.ot` stats, so the encounter passes it to the estimate
  (`MonsterMovement.SpeedFactor`, `IzaroFights.Movement`).
- **Reordering restarts the walk clip.** A chase ordered every 200 ms showed Izaro's walk clip reset at each order on a
  predictive client; he is ordered at most once a second while on his way (`MonsterMovement.ReorderSeconds`), the estimate
  following the player between orders.
- **A monster's spell skills carry cast-time stats, not the attack duration.** `MonsterAttack.Spell` sends
  `base_spell_cast_time_ms` (0x2a9), `virtual_base_spell_cast_time_ms` (0x24b9), `hundred_times_casts_per_second`
  (0x2aa) and `casting_spell` (0x1b6); only attacks send `main_hand_attack_duration_ms`. The client's cast-duration
  path reads the virtual base when the action starts. (The King crash first put down to this, `0xc0000005` at
  `0x19e37bf`, is `GeometryChannelBase::StartChannelling` reading a missing GeometryChannel row:
  [king-in-the-mists](../game/king-in-the-mists.md).)
- **Harbinger trigger cascades** (Storm Call, Upheaval).
  The actor's `0x1ab` aims at its target, and each spike, the first included, is a triggered `0x1ce` with its cell.
  When the `0x1ab` is not sent, the skill lands once, as without a cascade.
  The 3.29.3c client executes the repeats but draws no Upheaval line of its own (it reads a spike count of 0).
  The King casts the first skill of its list that is off cooldown, so Upheaval and flameblast seldom come up.
- **AI** (`StartMonsterAi`, `MonsterAiCadence`): decisions run at 50 ms intervals of elapsed game time.
  A late wake runs one decision and schedules the next from the current time; it never replays missed steps.
  Pause freezes game time, and disabled AI or a dead player does not accumulate work to replay afterward.
  Hostile monsters neither chase nor swing while the entry grace period still protects the player.
  Chasers take surround cells around the player (`MonsterSurround`); a negative footprint keeps its direct approach.
  A ranged chaser (its first effect a ranged attack, or a ranged weapon) stands off: its first ring lies one cell inside
  its reach (MonsterVarieties `MaximumAttackDistance`, the Sand Spitter's 30;
  a ranged spell user such as the Maven keeps the larger of that and its aggro range, as the map affixes gave it:
  between 2026-11-02 and 2026-11-03 every ranged attacker had that, and Spitters shot from 65 cells while walking)
  and a full ring sends it inward, so it stops where its attack covers the player instead of walking to the melee
  contact ring (live 2026-10-29: Spitters chasing to the contact ring came in close).
  Chase repaths have a separate 100 ms minimum interval and require at least three cells of Manhattan target change,
  except that a walk still under way is ordered again every 200 ms to the same cell: a lockstep client's monster stops
  where a body blocks a step the estimate does not see (live 2026-11-03: Sand Spitters standing 1.5 s two cells into a
  38-cell Move while the estimate walked 30), and only an order, from the estimate's cell, puts it back on its way;
  a chaser that stopped short of its cell retries it after arrival, at most every 0.5 s.
  A chase farther than 12 cells goes in legs: a melee walk-up farther than that past its reach as a Move to the cell 12
  along it, ordered again on the same cadence, with the attack aimed at the player from within that; a Move to a
  surround slot cut to its first 12 cells, ordered on from the leg's end on the chase cadence — so that each order's
  search fits the client's one path budget per frame ([07](07-latency-visibility-movement.md) §5: ordered straight at a far player,
  half of a pack's searches found nothing and the monsters stood until their next order).
  This retains the current walk when the target moves slightly instead of repeatedly restarting its path.
  A hostile monster within reach stops and swings: 0x1ab with its skill, flags 0x0408 | 0x80, target the player,
  sequence 0xffff.
  Its busy period covers the full attack duration from the actual action send:
  the hit lands if the monster lives and the player is still within reach + 2 (0x1af, then 0x1b1 on the player).
  Ordinary `Melee` contacts follow the native animation clock, not a fraction of the whole attack interval.
  Actor setup `0x141ea0c60` starts with clip length / integer attack duration. When that is below 1,
  `slow_animations_go_to_idle` (Actor resource +0x58, inherited from Monster.ot) clamps it to 1 for animation
  categories whose Animation.dat column 2 is false (`Melee` and `OffMelee`). `ZombieBite` has a 1766 ms clip,
  contact at 1099 ms and no slow span: its 2400 ms attack plays contact at 1099 ms, then recovers. The old linear
  calculation was about 0.39 s late. Its 1388 ms Quick attack plays at 1.272334, so the linear calculation happened
  to match.
  Player damage and TakeHit arrived together; the error preceded both (3.29.3c hotfix, 2026-11-16).

  Slow-span setup `0x141b0d690` / `0x141b0d420` uses length L, requested duration T, budget B (ACT `attack_time`,
  else L), span S, and budgeted span E = B*S/L. With T <= B it restores linear playback. Otherwise the span takes
  min(8*E, T-B+E); outside takes the remaining time, except a clamped Actor keeps natural outside speed and leaves
  an idle tail after the cap. Body +0x1f8 independently multiplies progress by published `virtual_action_speed_+%`
  (`0x141ea3840` / `0x141dc16b0`), including changes during a swing. The server settles elapsed action time before
  applying each new published rate, and retimes pending contact and recovery. Freeze retains its separate
  cancellation/contact-suppression path; a changed attack-duration stat does not replace an already admitted clip.

  The variety's actual AOFiles can differ from the AO named by its ACT: `ZombieMummy` uses `Mummy_no_amb.ao`
  without a slow span, while `IntMissionRaisedZombieMummy` uses `Mummy.ao` with one. The latter's 1166 ms clips have
  spans 327..502 / 387..526 ms and contacts 566 / 632 ms. New `monster_melee_clocks` rows preserve that separate
  source and leave the existing projectile/boss contact tables unchanged. Unknown AO composition, incomplete
  clocks, dual wield and other native actions retain their previous timing. ACT options other than a single
  `attack_time` (including `max_slow_time`, the explicit cap override parsed at `0x142a0a645`) are excluded from
  known pools. Another category needs its actual AO, selected clip and native event clock verified at fast,
  natural, slow and capped durations, then action-speed changes, in predictive and lockstep modes.
  A mortar skill (Sand Spitter: `monster_mortar_attack`, GrantedEffects SkillID 183 → MonsterMortar 183 →
  `Metadata/Projectiles/SandspitterMortarProjectile`, 1170 units/s) is drawn by the client, as from GGG, whose server
  creates no mortar object: the mortar action's constructor (`0x141b6c390`) takes its MonsterMortar row from the
  record's `skill_behaviour_variation` (0x1921; row 0, `MortarMolten`, without it), and its release fires nothing
  without a count ([actions and emission](../re/projectiles/actions-and-emission.md)). GGG's Spitter records carry
  row 183 and `total_number_of_projectiles_to_fire`, `virtual_total_number_of_projectiles` and
  `virtual_total_number_of_arrows` at 1. The Gateway's carry the skill's count there (`number_of_projectiles_override`,
  else `base_number_of_projectiles` plus `number_of_additional_projectiles`: 3 for the side-area Spitter), the count
  the server simulates. Only `monster_mortar_attack` is traced: the spell forms (`monster_mortar`,
  `monster_mortar_around_caster`) are another client action, and the server still creates their objects, with no row
  or total count on the record. The server simulates the flight for the hit
  (`Modules/Core/Game/Projectile/ProjectileHostile.cs`), released at the clip's contact keyframe rather than halfway: MonsterMortar's `Animation`
  (row 20, Animation.dat `SpellProjectile`) names the ACT pool (`SpellProjectile = "attack1,attack2"`), the native
  selector seeded with the action's 0xffff sequence picks `attack1` (as it picks the player's wand clip), and that
  clip's `contact` is at 374.5 of 1000 ms in the Spitter's .ao (`exclude_metadata_events = true` replaces the rig's
  416 ms) with position [1.33, 45.89, −71.56]: model units, +x the model's left, −y its front, −z up. With
  `projectile_uses_contact_position` the shot leaves there: 45.9 units (4.2 cells) behind a body that faces away from
  its target (`action_should_face_away_from_target`), so toward the player, and 71.6 units (9 marker steps) up; the
  native straight attack rotates the lateral offset too, then rounds the launch point to grid cells. The offset scales
  with the model when `use_scaled_contact_offset` says so (MonsterVarieties `ModelSizeMultiplier`), and the flight
  still runs from the monster toward the aim (`maintain_projectile_direction_when_using_contact_position`). Data:
  `data/monster-contacts.json` (`scripts/re/monster_contacts.py`, v9 profile-normalized into `monster_contacts`,
  `monster_contact_clips`, `monster_contact_clip_frames`, `monster_contact_clip_events`, and `monster_melee_clocks`:
  all `Animation.dat` pools, `.act` modifiers `effect_locked` / `effect_detached` / `item_animation using` /
  `with_main_hand` / `@alias` / `:weight=` / `:attack_time=`, `.ao` `view_of` views, every named clip event, and
  `GE.Animation` lookup priority; reduces missing projectile clips from 811/2,342 to 185/2,342 and raises
  `EmptyAction*` parent clip coverage from 896/2,050 to 1,993/2,050). Whether the client seeds a monster action's clip choice from the 0xffff
  sequence is assumed from the wand's selector and still needs a live check (the two clips differ by 75 ms and 1.3
  cells). `MonsterMortar` names the action table, not an arc: `0x141b6c630` → `0x141baf9f0` selects
  straight `0x141e37560` without a ballistic-angle stat, as for the Sand Spitter.
  It keeps the action order's target through windup, translates that target by the contact offset,
  extends it to `projectile_minimum_range` (50 **cells** from the actor), then scatters it within 3 cells.
  The random seed contains the action sequence, projectile index plus two, and owner ID;
  the animation-speed draw precedes scatter even when speed variation is zero.
  The server follows those destinations and direct square contact, with the player's body size of one cell.
  It neither reacquires the player's position at release nor applies the former 10-cell splash to these shots.
  In lockstep the release is scheduled at the frame end that crosses contact, as for the player's own projectile;
  a fractional-time release can contact a dodging player before the client has advanced its visible flight.
  Spell mortar arcs retain their existing landing model and radius fallback; they are not covered by this trace.
  The earlier no-client-projectile observations used records without the required count. Such a skill also carries its stat
  set's own entries beside the attack's numbers (`MonsterProjectileSkillStats`: `action_should_face_away_from_target`,
  `projectile_uses_contact_position`, `use_scaled_contact_offset`, the 3-cell spread and 50-cell minimum range;
  not the effect's cast-time or mana entries), because the client derives none and without the face-away flag the
  Spitter faced the player like a melee swing instead of turning its back to spit, as it does on the live game. The
  object itself plays nothing: the client's Projectile component is inert for a server object, and unlike the wand
  bolt's .ao (`default_animation = projectile_01`) the mortar's declares no default, so it was invisible until the
  Gateway started its rig's flight clip (live 2026-10-29). `data/projectile-clips.json`
  (`scripts/re/projectile_clips.py`, every Projectiles row's first .ao → its rig's animation list) gives each
  projectile type its flight clip (LoopAnimationIds: the mortar's `proj`, index 1, 1 s once, played at spawn by 0x1b2
  at the speed that stretches it over the flight, as `mortar_projectile_scale_animation_speed_instead_of_projectile_speed`
  says) and its impact clip (ImpactAnimationIds: `end`, index 0, 666 ms, played where it lands, the object staying
  that long), and the .ao's default animation when it has one, in which case no flight clip is sent
  (`MonsterProjectilePresentation`). The wand entry agrees with the constants the ordinary wand attack already used.
  The hit lands at the later of the shot's simulated contact and the connection clock: the fortification and recent-hit
  trackers refuse an earlier time than their last read, and the pump once closed a connection over it (live
  2026-10-29). A melee contact commits at the same rule: the runtime's time, read at the send gate without advancing
  it, lagged the life tick's clock read, and the tracker's refusal faulted the swing's task unobserved (review
  2026-10-30; such faults are logged now). Weapon projectile skills (`monster_projectile_weapon`,
  `monster_projectile_weapon_cast_triggerable`, and sibling `MonsterProjectileSpell` / fading-projectile `ActionType`s)
  take their projectile from `monster_projectile_variation`: its `MonsterProjectileAttack` / `MonsterProjectileSpell` row
  names the `Projectiles` row (including variation 0 `ScavengerThrow`; Roc Sentinel 76 `LegionMarakethRangedDash`,
  Lioneye 78 `LegionLioneyeSnipeMedium`); the server publishes the object itself. `SkillArtProjectile` defaults `variant < 0`
  to `GrantedEffects.__col23` and falls back to variant 0 when `ProjectilesArtVariations` lacks that index (preserving
  boss/unique `vaal_thrown_weapon` and `creeping_frost` rows; RE 012's `0x1419417c0 -> 0x141f67770` and `0x14222a250`
  citations are 3.29.3b addresses). The variation row goes before `SharedProjectile`, which still borrows another
  `GrantedEffects` row's projectile on the same `ActiveSkills` row when nothing else names one.
  A pending swing reserves its generation through contact, so a blocked send gate cannot reserve duplicate attacks.
  Contact checks the original monster, action generation, life, range, pause and area lifetime at the send gate.
  Boss stages and emergence retain their own timing; the next ordinary action waits for stage completion's final
  transition, life refill and ActionEnded to pass through the gate together.
  Cadence, repath, attack duration, interruption and queued-stage guards have automated coverage.
  A native Hillock smoke check reached 1/311 life, completed the stage and refill to 311, then resumed ordinary attacks.
  Evidence: `artifacts/wand-ai-validation/ai-native-boss-stage.json` and `ai-after-gateway.log`.
  Three native AI-enable controls issued one chase each after 43, 38 and 50 ms.
  Four deliberate player turns produced four chase orders at 249 ms intervals, without repeated orders between turns.
  A Drowned with a 2.4 s attack started three attacks 2432 and 2428 ms apart; faster decisions did not shorten attacks.
  Actual Escape-menu pause held all 30 enemy samples at (589,368) with no actions.
  After resume, 61 samples advanced to (594,368) along the existing path without another chase order.
  Evidence: `artifacts/wand-ai-validation/ai-native-response-{1,2,3}.json`, `ai-native-turns.json`,
  `ai-native-attack-pacing.json` and `ai-native-menu-{paused,resumed}.json`.
  Those controls predate the surround cells and the merge onto the shared projectile runtime; the combined AI still
  needs a native recheck.
- **Fleeing** (`MonsterFlee`, wiki Fleeing). A player hit that leaves the monster alive rolls the hit's chance to
  cause monsters to flee (`AilmentsOnHitLocked`: an attack's `main_hand_hit_causes_monster_flee_%`, a spell's
  `global_hit_causes_monster_flee_%`, plus the skill's own), then the monster's `monster_chance_to_not_flee_%`
  ([14](14-monster-packs.md) §5: magic 50, rare and unique 100).
  The monster picks a floor cell 50 cells away within 60° of straight away from the player (eight tries, then eight at
  25 cells, else no flee).
  After a swing in progress, the AI orders the walk there (0x1ab Move, logged "flees").
  It does not chase, swing or give up its aggro until that walk ends, at the point or short of it.
  A freeze stops the walk and ends the flee.
  The distance is ours (the real server picks the point).
  Monster.ot also lists a `Flee` basic action (§2; ActionTypes `HASH16` 0xe1a9, factory `0x14199f5b0` on the same
  move-action base `0x14193d410` as Move); whether the real server uses it for this walk is not verified.
- **Defence.** The monster's accuracy is `DefaultMonsterStats.Accuracy` at its level (raised by its mods); the server
  rolls the player's
  evasion with the same `AccuracyHitChance` formula and sends no life update on a miss. The roll uses PoE's shared
  entropy counter (0–99): each attack adds its hit chance, 100 or more means a hit and subtracts 100, and the counter is
  randomized after 3.33 s without an attack. A hit is a critical strike only when the monster's data gives it a
  chance: monster attacks have none (the monster Melee stat sets' `AttackCritChance` is 0, Monster.ot only sets the
  130% `base_critical_strike_multiplier`), so only the of Deadliness mod makes one crit, at 130% less the player's
  `base_self_critical_strike_multiplier_-%` (at least 100%; [14](14-monster-packs.md) §5). Live 2026-10-26: a normal
  Hungry Corpse never crit, one with of Deadliness every time. The hit then goes through the player's armour
  (`MitigatePhysical`) and block. `/defences` prints the reference values.
  During a walk the roll uses the evasion rating with `evasion_rating_+%_while_moving` (`PlayerEvasion`;
  [Polytheist](../game/polytheist.md)).
- **Slowed by the player.** An attack that hits the player (not evaded, not blocked) records `HitPlayerAt` on the
  monster. For 4 s after it, the player's `enemies_that_hit_you_with_attack_recently_attack_speed_+%` (Devout of
  Gruthkul's -10) joins the monster's own increased attack speed (`MonsterModEffects.AttackSeconds`), so its next swings
  take longer: the AI's busy time, the contact at half the attack time and the 0x1ab log use `MonsterSwingSeconds`.
  The player's death ends it. The player tick (and the hit itself) sends the changed attack stats on the monster's Stats
  component again (0x1b3 on the monster, `SendAttackerSlows`), and the plain ones when it ends.
  Whether the client's swing animation follows them is unverified: the swing time is read through the action's stat
  provider (`FUN_141c09560`: 0x221a over 1 + 0x126 / 100, via `FUN_141940aa0`), which may be the skill's own stats in
  the Actor component; those keep the unslowed time.
- **Player life** (`Player.PlayerLife`, from the level/class/passive pools). At 0 the client plays the death
  animation and blocks moving. `/heal` sends full life: 0x1b1 from 0 runs the client's revive. The overhead life bar is
  hidden at 0 (`hide_mini_life_bar`, as for monsters) and shown again on revive.
- **Monster combos (`EmptyAction*`) & `.ot` `StateMachine` flags (3.29.3c, build 327984).**
  - *`EmptyAction*` combos (`MonsterCombos.cs`):* `EmptyActionAttack` (vtable `0x1434bbf28`) and `EmptyActionSpell`
    (vtable `0x1434b64b0`) are client animation shells — their event hooks do not spawn child skills client-side
    (`EmptyActionSpell` stores `GrantedEffect->Id` at `+0x320` and only runs `<Id>_start`/`<Id>_end` `StateMachine`
    transitions via `0x1419cfcf0`). The server starts the parent clip (`0x1ab`), advances on `AreaTime` through
    facing/motion control events (`StartFaceEventType`, `EndFaceEventType`, `face`, `move`, `move_stop`), and fires
    matched child `GrantedEffects` on named clip events via `S→C 0x1ce` (`flags |= 0x80` triggered action and `0x2000`
    origin overload, executor `0x14219c1f0` → `0x141e9a160` / `0x141db7cb0`) or direct `0x2bb` spawns.
  - *`StateMachine` shared states (`MonsterStateMachine.cs`, `MonsterStates.cs`, `object_type_state_meta`):* Networked
    shared states belong exclusively to `StateMachine` (typeId `209`, pool `0x1445c64a0`, vtable `0x1435ab870`; live
    subclass `ClientInternalStateMachine` typeId `125`, pool `0x1445cdf90`, ctor `0x142198750`, vtable `0x1435e5358`)
    and travel only in `S→C 0x2bb` (`0x142198880` → `0x141e42430` → `StateMachine::OnCreate` `0x141e41dd0`) and
    `S→C 0x2bc` (`0x141e42a90` → `StateMachine::SetState` `0x141e419a0`, full shared-state snapshot; `S→C 0x7b`, reader
    `0x1421a6dc0`, is UI Window Open, not StateMachine). Per-state wire `u8 flags`: bit `0x02` overrides per-player
    quest/league flag gating (`0x142198970`); bit `0x01` locks out client-side GEAL/C++ `SetStateByName` (`0x141e439d8`,
    `0x141663ea7`) and must never be set on client-mutated states (`arrow_visible`, etc.). The `.ot` parser
    (`0x141e3e820` → `0x141e40700` → `;`-splitter `0x141e4d930`) does not strip `/* ... */` inside `define_shared_state`
    strings, so `heistmonsterbase.ot`'s trailing comment is genuinely a 9th shared state (`ot_components.py` preserves
    this). `object-types` v14 adds `object_type_state_meta` (`flags`: `1` client listener, `2` client GEAL self-writer,
    `4` unconditional `DisableRendering()` at default; `enable_value`) so ordinary varieties hidden at their `.ot`
    default (`visible=0→1`, `render=1→2`, `norendering=1→0`) start visible unless owned by a bespoke boss controller,
    scripted spawn, or custom `shape`.
  - *Ordinary multi-skill kits & hooks (`MonsterKits.cs`, `MonsterKitHooks.cs`):* Ordinary monster kits allow up to
    `MaxOrdinaryKitSkills = 16` skills, enforce `MinRange` and `CooldownGroup`, reuse cached `GrantedSkill` arrays on
    unmodified Normal spawns, and expose module-agnostic `MonsterKitHooks` (`AddEffectFilter`, `AddComboBindings`,
    `AddClipEventObserver`, `AddActionLifecycleObserver`, `AddStateTransitions`).

**Revive Undead (5147):** the server stands an ordinary undead corpse up with no rewards, already risen
(a buried kind does not wait again). A corpse a player's Desecrate or Unearth placed is left alone. When the risen
monster dies,
its body bursts after the skill's effect duration (`base_skill_effect_duration`) for
`revenant_revive_explode_damage_%` of its maximum life. Reading the percentage as a share of life, the physical
secondary damage,
the 15-cell radius and one corpse a cast are the server's choice. The pending burst is not saved: after a module reload
or a saved area's restore the risen monster's body does not burst. The record of which bodies revivals took or raised is
lost too, so restless dead can stand a risen monster's body up again; its no-reward mark stays.

### Monster skills cast on a consumed corpse

A skill with `cast_on_corpse_consume` is no move of its own: no monster or spectre kit picks it, except Droolmaw's
`DroolmawSummonPillar` (3460) -- the boss kits have no consumed-corpse path, so its pillar stays an ordinary boss move.
An ordinary (non-unique) monster whose variety also has a `corpse_skill_has_triggers` skill keeps it in the kit,
and casts its summons when that skill takes a corpse.
Its other effects are not cast (the Bestiary Kiweth minion's geyser).
Unique boss, summoned and spectre kits do not hold it, except Droolmaw's pillar above.
The pairing of the two stats is inferred; no AI script was read.

**Necromancer Revive (2189-2191):** raises a corpse that has `undead_description` (`MonsterNecromancerRaisable`), up to
`necromancer_additional_rarity_levels_can_be_raised` rarity levels above normal, never a unique one.
The least time between casts (3 s; 2 s for a unique caster, the floor its kit gives every corpse skill), full life and
once a body are the server's choice.

## 7. The death screen

The client's `death_screen` panel (constructor `0x140290210`, setup `0x140290db0`) does not open by itself when the
local player dies: **S→C 0x55** opens it (instance group, class `0x1435e68a8`, read `0x1421a6190`, dispatcher case 0x14 →
listeners at instance +0xf78 → `0x140d5adf0` → a task → HUD vtable +0x4d0 `0x140d838f0`).

```
u16 0x0055, u8 flags: bit0, bit1 = hide, bit2, bit3, bit4
unless bit1: u32 BE (+0x18), u8 (+0x15) when that u32 is non-zero, u16 BE (+0x1c)     (meanings unknown, sent 0)
```

Title "You have died!" (ClientStrings ids are row + 1). Live 2026-10-17:

| Flags | Buttons |
|---|---|
| 0x0c (standard league) | "Resurrect in Town", "Resurrect at Checkpoint" |
| 0x00 | "Resurrect" |
| 0x01 (hardcore) | "Exit" ("Exit to the character selection screen": sends C→S 0x153) |
| 0x02 | hides the screen |

bit3 turns the left button into "Resurrect in Town", bit2 adds the checkpoint button (not with bit0); a third
"Spectate" button belongs to PvP. bit4 and the trailing fields are not mapped (Sanctum and other modes probably use them).

The buttons (`0x140291180`) send **C→S 0x54**: `u16 0x0054, u8 flags`, bit0 = "Resurrect in Town" (1) or the
checkpoint / plain "Resurrect" (0). The Gateway (`Resurrect`): hides the screen (0x55 bit1); in town → area change to
the character's last town (`LastTown` in Auth's "resolve" answer, the town the next login would start in; the new player
object has full life); at the checkpoint → 0x1b1 full life first (a teleport sent while
dead was ignored), then 0x1b7 next to the area's waypoint if the character has activated it, else to the area's arrival point
(`AreaLayout.Checkpoint`). `Game_LEAGUE=hardcore` sends 0x01;
`/death_screen [flags]` previews any variant.

Actual Hardcore deaths commit migration to the matching softcore league, preserving SSF.
Hardcore Ruthless deaths are permanent and remain stored in Void.
Resurrection packets are refused for the old Hardcore connection, including forged packets.
See [league modes](../game/league-modes.md) for persistence, stale-ticket checks and storage-failure retry.

## 8. Stat keys

**Client stat key = Stats.dat row + 1** with the vendored schema: every key read during an attack matches
(0xf5 → row 244 `movement_velocity_+%`, 0x7d → 124 `base_maximum_life`, 0x144 → 323
`main_hand_minimum_attack_distance`, 0x35a → 857 `is_totem`, 0xce6 → 3301 `virtual_action_speed_+%`, …).
`scripts/re/frida/trace-skill-stats.js` logs the keys, values and callers of the stat getter `0x1424d6510` while an
action is created (`0x1419473e0`) or started (`0x141e937b0`); `dump-stats-object.js` dumps the stored (key, value)
vector (stats +0xf0) of whichever stats object answers a key; `scripts/re/statkeys.py <key>…` lists the client code
that reads a key (`mov edx, key` + call). Stats like `main_hand_total_base_weapon_attack_duration_ms` are read by many
small calculators in `0x141b..`–`0x141d..`.

## 9. Gem skills: stats and casting

Live 2026-10-18 with the Witch's Fireball. Code: `SkillCatalog.EffectStats`, `GemSkills`, `CastOn`, `LaunchProjectile`
(Gateway).

- **Skill ids.** Gem skills take the ids after the default attack's that no ActionType `HASH16 & 0x3fff` uses
  (`SkillCatalog.SkillIds`): 0x0106, 0x010a and 0x0114 are basic actions in 3.29.3c, so plain counting from 0x0103 would
  have replaced one. Fireball is 0x0103.
- **Stats** (`SkillCatalog.EffectStats`): the effect's GrantedEffectStatSets row (ImplicitStats = 1, ConstantStats with
  ConstantStatsValues), its GESSPL row at the gem level (FloatStats with BaseResolvedValues, AdditionalStats with
  AdditionalStatsValues), the cast and the cost. Fireball level 1: `spell_minimum/maximum_base_fire_damage` 9–14,
  `active_skill_base_area_of_effect_radius` 10, `base_chance_to_ignite_%` 25, `base_is_projectile` 1, mana cost 5. The
  skill's list also carries the player's stats.
- **Cast time.** The client reads **`virtual_base_spell_cast_time_ms`** (0x24b9) when it starts the cast; without it
  the cast was instant (`trace-skill-stats.js`). The Gateway sends GrantedEffects `CastTime` (750 ms) there and in
  `base_spell_cast_time_ms`, and `hundred_times_casts_per_second`. `mana_cost` (0x2e72) is what the client spends.
- **Casting.** At the ground: C→S 0x25 with the gem skill's id. A **spell** stops where it stands and the server echoes
  0x1ab from there (no walk). An **attack** (ActiveSkillType Attack: Holy Strike, Ground Slam …) follows bit 0 of the
  message's flags, the client's **"Always Attack Without Moving"** setting (live 2026-10-25: 0x400 with it off, 0x401
  with it on; a skill bar slot's setting arrives as C→S 0x4f, §11):
  - bit 0 set: the player swings from where it stands; the server echoes 0x1ab there and pays at the swing.
  - bit 0 clear: a point **within the weapon's reach** is a swing at the ground, even with nothing standing there (live
    2026-10-26: standing and swinging at empty ground must cost the skill's mana, as it does on the client); the server
    echoes 0x1ab in place, pays the cost and runs the skill's area hit. A point **beyond** the reach is an
    **attack-move** — the client walks up to the weapon's range less one of the aimed point itself, sends no C→S 0x25
    Move for that walk, and swings there with no further message ([07](07-latency-visibility-movement.md) §5). The
    server walks its estimate after it (`Walk.Approach`) and answers 0x1ab from that estimate, like a move's echo, with
    no cost; on the estimate's arrival it swings as after a walk-up to a monster (`SwingAtGroundOnArrival`). Until
    2026-11-13 it only walked, and the client's swing at the end hit nothing. A monster inside the skill's hit radius adds nothing to the decision: within reach the point is a swing (the
    hit still covers every monster within the skill's radius of it, the client aiming at the cell rather than the
    object: Holy Strike on a monster sends 0x25, live 2026-10-25), beyond reach it is an attack-move.
    The reach is the action class's, as for a walk-up to a monster ([07](07-latency-visibility-movement.md) §5): a
    slam's or sweep's area (Ground Slam's wave), 120 for Bladestorm or a sweep at a point, the weapon's for the rest.
    The client's threshold for that choice is not traced: its action's walk-up (`0x141e95400`) gives MoveTo the range
    less one as the max range with no branch on the kind of target, as for a monster ([07](07-latency-visibility-movement.md)
    §5). The predictive melee estimate keeps the whole range for its initial distance test. A projectile attack uses
    its root action's maximum range less one for that test in both network modes ([07](07-latency-visibility-movement.md) §6).
    The client spends the skill's mana on every use it starts, including an attack-move it only walks for, so the
    Gateway answers an attack-move with the authoritative mana (S→C 0x1b1, at most four a second); otherwise the orb
    falls behind the server's and recovery flasks are refused as "full" ([13](13-items.md) §8).
  On a monster: C→S 0x24; an attack walks into the weapon's reach first (`Walk.Approach`, the swing is echoed on
  arrival, unlike a spell) and a spell casts from where it stands. An attack with "Always Attack Without Moving" on
  casts in place. On the player itself (Righteous Fire): C→S 0x24 with the player's id as the target; the server
  echoes 0x1ab in place.
  An **instant** skill (stat `skill_is_instant`, below) is not sent this way.
  C→S **0x191** carries an object target (8 bytes: u32 object id, u16 skill id).
  C→S **0x190** carries a ground aim (12 bytes: u32 x, u32 y, u16 skill id), without an action sequence.
  Sender `0x140123640` selects 0x190 for target mode 4 and 0x191 for object/self modes 5/6.
  The 0x190 class `0x1435cb150` writer `0x141f98850` confirms network order and these widths.
  Actual Frostblink Q sent `0190 0000011A 000000DC 0103`; unframed, this discarded the rest of its receive chunk.
  Both messages now frame independently, including fragments and coalesced following messages.
  Only an equipped Instant gem may use either route; movement currently supports ordinary Frostblink only.
  The server applies the effect and answers with S→C **0x1ce** (`InstanceProtocol.InstantAction`:
  object header, u16 skill id, u16 sequence (0xffff), u16 flags (0x20 → u32 target object), compact target position;
  handler `0x14219c1f0`): the client runs the skill's action without animation and consumes a use of the skill
  (actor vtable +0x198), which starts the skill bar's cooldown. Without it the tooltip showed the cooldown but the bar
  never ran it: the cooldown records had no entries (Frida, live 2026-10-21; not yet checked with 0x1ce).
  A location acceptance has flags 0, no object id, sequence 0xffff and the original ground aim.
  Ordinary Frostblink uses the existing mana and cooldown checks but skips the generic single-area hit approximation.
  Its server movement commits inside the 0x1ce send gate after repeating life, area, gem and placement checks.
  IceDash action `0x1412f3590` records its departure and aim; endpoint resolver `0x141c00cd0` clamps distance
  to an integer maximum `42 * (100 + skill_maximum_travel_distance_+%) / 100` and a 32-cell minimum.
  Component rounding is `floor(component * factor + .5)` in `0x1406722c0`, including negative components.
  The server uses the same emitted player/skill stat precedence, refuses overflow and unsupported minimum/maximum cases,
  and requires a captured grid, in-bounds aim/endpoint, clear straight terrain, quest barriers and endpoint clearance.
  It rejects cases needing the client's terrain endpoint search instead of guessing a destination.
  Manual native 0x1ce experiments confirmed near aim `(290,229) -> (300,220)` resolves to `(314,208)`;
  far aim `(311,220) -> (200,220)` resolves to `(269,220)`.
  While walking from `(279,221)`, aim `(310,220)` resolved to `(311,220)` and ended the old predicted Move.
  These manual protocol experiments establish resolver and walk-stop behavior separately from production validation.
  The server mirrors that walk stop with `Walk.Teleport`, preserving ActionCount, channel and pending release tokens.
  Hovering a monster sends Frostblink as **0x191**, rather than 0x190; the former nonmovement-only gate rejected it.
  The object confirmation uses flags 0x20 and the target id, with its raw cell as the coordinate fallback.
  Handler `0x14219c421..0x14219c47e` binds the entity through `0x1419437f0` and replaces the packet aim with its
  Positioned cell. IceDash `0x141c00c70` and `0x141c00cd0` then route a bound object through `0x141c010a0` before
  applying the usual distance limits. Simply passing the monster's centre to the ground resolver is incorrect.
  The object resolver first extends a short direction to 32 cells, rounds its components, then normalizes that
  rounded vector again and extends it by player Positioned size + target Positioned size + 2.
  Positioned size is `object_size - 1`; the normal player has size 1, and Ash Harvester ObjectSize 3 gives size 2.
  `0x141c04ae0` traces those candidates in inclusive Bresenham order, retaining the last valid cell.
  Its first terrain-layer threshold can abort the trace; other terrain or target-footprint failures skip a cell.
  The target-footprint check is `0x141c056c0 -> 0x141c06710`; the outer resolver may then search terrain again.
  The server accepts only a wholly clear candidate extension and the existing conservative final placement.
  Partial traces, coincident targets requiring seeded random direction, unknown sizes and other object types reject.
  Both preflight and the actual confirmation gate require a living monster whose current walk has ended.
  The object id makes the client resolve its target again on delivery, so moving-target parity is not claimed.
  At the gate the current equipped gem, player/area state, target, sizes, raw cell and placement are checked again;
  one game-time sample observes both walkers. No invalid preflight pays mana or reserves a cooldown.
  A start invalidated after payment retains the existing accepted-use cost policy, but sends no late confirmation.
  The object route skips generic area damage and preserves action/channel tokens, as the ground route does.
  Manual native object confirmations from `(280,220)` with player/target sizes 1/2 established these clear cases:
  target `(300,220)` traces `(312,220)..(317,220)` and lands `(317,220)`;
  target `(330,220)` traces `(330,220)..(335,220)` and lands at the 42-cell clamp `(322,220)`;
  target `(300,240)` traces `(303,243)..(307,247)` and lands `(307,247)`;
  target `(300,230)` traces `(309,234)..(314,236)` and lands `(314,236)`.
  The last case distinguishes normalizing the rounded minimum vector from reusing the original direction.
  Reflected target `(260,220)` computed `(248,220)..(243,220)`, but terrain retained `(248,220)` and the native
  fallback landed `(264,220)`; the server rejects such partial traces instead of guessing that fallback.
  Evidence is `logs/instant-location-object-manual-{near,far,diagonal,offaxis,reflected}.json` in integration.
  These are injected native protocol experiments, without server movement or production cost acceptance.
  Actual hovered Q before this extension produced 0x191, no confirmation, no cost and no movement.
  Production hovered Q now passed from `(280,220)` against stationary target `(300,220)`, with sizes 1/2.
  The native request hook recorded message 401 (`0x191`), skill 259 and target 12288.
  Exactly one 12-mana cost changed mana 175 to 163 and emitted one object-bound 0x1ce.
  Its flags were 0x20, target id 12288 and raw aim `(300,220)`.
  Native position and server `/pos` both became `(317,220)`.
  A framed ground 0x190 retry after 0.5 seconds produced no extra mana cost or confirmation.
  Combined #197 progress synchronization retained base 3000 ms, total 3 seconds and recovery rate 1.
  Near evidence: integration `logs/instant-location-object-live-near.json`.
  Final evidence: integration `logs/instant-location-object-live-near-final.json`.
  Framed production 0x191 controls from `(280,220)` matched native/server endpoints for two stationary targets.
  Off-axis target `(300,230)` reached `(314,236)`; far target `(330,220)` reached `(322,220)`.
  Each accepted control paid 12 mana once and emitted one object-bound confirmation.
  A framed request on a target walking from `(330,220)` toward `(283,220)` was rejected without cost or movement.
  Reflected partial terrain, missing target `0xdeadbeef` and noninstant Fireball 260 were also rejected.
  Those three framed invalid requests left mana 175, native cooldown entries empty and position `(280,220)`.
  They emitted no 0x1ce.
  These are production framed-request controls, distinct from actual hovered Q and injected native RE confirmations.
  Framed positives: integration `logs/instant-location-object-framed-{offaxis,far}.json`.
  Moving rejection: integration `logs/instant-location-object-framed-moving-reject.json`.
  Other invalid cases: integration `logs/instant-location-object-framed-invalid.json`.
  End-to-end stationary validation subsequently passed with actual Q input from `(280,220)`:
  raw aim `(308,221)` resolved to native/server `(312,221)`.
  Requests after 0.3 seconds, with noninstant Fireball, or with an unsigned-invalid x coordinate were rejected.
  Rejections sent no confirmation and changed no mana or position.
  A retry after 3.2 seconds aimed at `(300,220)` and reached native/server `(280,218)`.
  Exactly two accepted uses paid 12 mana each, generated two ground confirmations and consumed two native uses.
  The combined validation also included the separate #197 cooldown progress synchronization after each acceptance;
  its record retained base 3000 ms, total 3 seconds and rate 1.
  No 0x190 request remained unframed.
  Evidence: `logs/instant-location-live-default.json` in the integration validation checkout.
  Production ground Frostblink use during an active walk has not been measured;
  the walking evidence is manual native RE.
  Departure/arrival damage, chilled ground, nearby-enemy cooldown recovery,
  other location instant skills and complete movement restriction/terrain searches remain unimplemented.
- **Hit reaction.** A surviving monster receives S→C **0x1d1**, `ActorAnimation` type 5 (`TakeHit`), for recovery.
  A hit must pass the stun roll and needs a known TakeHit profile, no stun immunity and expiry of its previous recovery.
  A killing blow gets no flinch because the client's death runs instead.
  The server owns [chance and duration](../game/juggernaut.md#stun); it does not force a native rig variant.
  An accepted flinch now stops the server walk at its current game-time cell, clears the chase target and advances
  the monster's action generation, permanently invalidating queued old movement, swing echoes and contact damage.
  AI waits until the same recovery ends; a cancelled ordinary swing releases its old busy period, while boss-stage
  and emergence timing remain intact.
  The connection's send gate commits native `ActorAnimation` (0x1d1), type 5 (`TakeHit`), with the same requested
  recovery duration as `FlinchUntil`. The actor's ACT selects the actual presentation variant; the server does not
  force a rig index. Neither rig-only 0x1b2 nor 0x1ac followed
  by 0x1b2 stops native movement: an initial moving-Drowned probe kept sliding despite its accepted hurt clip.
  Do not append 0x1b2 after 0x1d1, which would replace the native recovery animation's completion lifecycle.
  Projectile contacts (ordinary arrows and bolts, skill projectiles) commit the same 0x1d1 from the runtime's hit
  (`CommitProjectileHit`) instead of a rig-only 0x1b2 clip, which left the client monster walking while the server's
  estimate had stopped. The static 0x1af decode (`research/poe-rea-reference`,
  `Agents/docs/re/action-hit-packet-3.29.3b.md` §4) agrees: 0x1d1 and the hit packet's stun share one interruption
  routine, and 0x1b2 only replaces the clip.
  Native type-5 TakeHit fits its non-looping clip to the requested duration. Verification on 2026-10-26 stopped a
  Drowned at (582,367): all 46 samples from 40 to 950 ms after the hit retained that cell and a zero movement step;
  enabling AI afterward started a new walk. Evidence: `artifacts/combat-validation/enemy-moving-flinch-final.json`
  and `enemy-movement-resume-final.json`.
  Monster identity, death, removal, area transfer, disconnection and pause are checked at that actual send point.
  Ordinary monster swing contact also commits under its original action generation at the send gate and waits on
  game time, so pause cannot consume its remaining windup and recovery expiry cannot revive an interrupted hit.
  `data/monster-takehit.json` (`python -I scripts/re/monster_takehit.py`) holds each MonsterVarieties
  row's index(es) and clip lengths: its `.act` maps `TakeHit` to a clip, and the `.ao`'s `AnimationController` names
  the rig. A rig whose parsed animations do not add up to the `.amd`'s count line is skipped (a missed entry would shift
  every later index to a wrong but in-range clip). 26 `.act`
  files map a pool — `flinch_01, flinch_02, flinch_03`, or `flinch_small:max_duration=0.45, flinch_large:min_duration=0.45`
  (the native condition selects by the requested recovery duration).
  The server randomly chooses a duration profile; the actor's native ACT chooses the actual presented variant.
  Every other variety has a single clip.
  An `@Name` alias is expanded to the whole list it names, and every
  `extends` parent is followed (not just the first), with "nothing" ending the chain. The client also has the directional
  types TakeHitForward/Backward/Left/Right, but the `.act` files that set them alias them all to `@TakeHit`, so they add
  no variants. 0x262 (a Life "changed by" event with a signed delta) reaches the Life listeners but plays no flinch,
  sound or blood.
- **Player hit recovery.** S→C **0x1d1** selects an `Animation.dat` type through the actor's current class/stance ACT.
  `InstanceProtocol.ActorAnimation` writes object header, BE float seconds, u8 animation type, u8 boolean.
  Type **5** is `TakeHit`; this is not a rig clip index.
  Reader `0x141fe51f0` widens the type to message `+0x24` and stores the boolean at `+0x28`.
  Actor handler `0x14219b333` calls virtual `+0xe0`, `0x141e9c700`.
  It ends predictive action `+0x1b8` through `0x141e96fe0`, cancels queued work, and sets Actor `+0x219` bit 2.
  Action gate `0x141e941a0` rejects starts while that bit is set.
  Completion `0x141e99d50` clears the bit and resumes queued/idle processing.
  Ground bow attacks reserve their pacing and token under the same recovery gate; queued arrow creation checks it.
  Live on a captured Strand, a 0.5 s packet stopped predictive walking and a subsequent cast.
  The predicted/current action became null, movement stopped, and recovery cleared after about 0.508 s.
  A new cast worked afterward.
  Integrated copied-save tests used a level 1 Witch (57 life, no ES) and Ash Harvester row 717 at level 7.
  Actual 24/27 physical damage hits stopped client prediction and the server walk estimate at cell (283, 216).
  TakeHit selected Witch clip 177 and cleared Actor `+0x219` bit 2 after the requested 429 ms recovery.
  A slow Fireball cast was cancelled before release, with no projectile created.
  An already released Fireball continued through recovery to impact and removal.
  A bow-equipped copied character also lost a pending Burning Arrow before release after an actual monster hit.
  An ordinary ground arrow request during recovery produced no action echo or projectile; a fresh request worked afterward.
  Burning Arrow released before the hit continued to removal, while native recovery blocked the new arrow request.
  With `cannot_be_stunned = 1`, another actual 24 damage hit sent no 0x1d1 and did not set the recovery flag.
  Evidence: `logs/monster-hit-recovery-{walk,cast,flight,immune}.json` in the validation checkout.
  In contrast, 0x1b2 merely replaced the clip while movement or server cast release continued.
  Its Play ABI is `0x141dbdbc0(controller, &resourcePair, index, speed, ...)`, with the index in **r8d**.
  Actor `+0x1a0` is the body controller; its main state is `+0x180`, clip index `+0x190`, elapsed `+0x1a4`.
  `trace-player-hit-animation.js` records these fields and Positioned movement without sending packets.
  The trailing 0x1d1 boolean enables a client avoid-interruption roll; the server sends false and decides eligibility.

  The supported slice is surviving, unblocked **physical monster melee**.
  [PoB's defence calculation](https://github.com/PathOfBuildingCommunity/PathOfBuilding/blob/16de4b82d57f1c0de6eb40f37143c32d4da36a02/src/Modules/CalcDefence.lua#L2154-L2250)
  gives effective physical damage a 25% bonus, then rolls `min(100, 200 × effectiveDamage / stunThreshold)`.
  Base chances at or below 20% are discarded before applying unconditional stun avoidance.
  The life threshold includes unconditional `stun_threshold_+%`; known stun immunity is respected.
  Duration uses PoB's 350 ms base, the extracted Monster.ot's 20% more melee stun duration, self duration modifiers,
  the player's final stun recovery and the current action-speed factor, rounded upward to a 33 ms frame (normally
  429 ms at 0% action speed).
  Invalid stats yielding a nonpositive duration or more than 60 s disable recovery rather than locking input.
  `SendPlayerHitRecovery` commits cancellation inside the send gate after rechecking survival and active recovery.
  It increments `ActionCount`, clears channel hits, and stops `PlayerWalk` at its current cell.
  Pending melee, casts and area hits retain their original token across awaits; released projectiles keep flying.
  Projectile creation rechecks the token inside the send gate; cancellation resets ordinary attack pacing too.
  Buffered 0x24/0x25/0x197 inputs are rejected using socket-read game time through the recovery end.
  Object walk-ups reserve movement and the original token under the same recovery check.
  Their delayed continuations and queued action/teleport echoes recheck that token.
  Recovery does not restart while active; flasks and instant skills keep their existing paths.
  This does not implement block-recovery animation/timing, ES stun avoidance, CI/mana/ES threshold substitutions, conditional defences,
  attacker-specific stun modifiers or monster spell/ranged stuns.
  Effective maximum ES or published base ES disables this slice until ES avoidance exists.
  Suppressed or converted raw equipment ES does not disable it by itself.
  This includes Discipline's effective ES pool and its published flat ES source.
  Conditional stun-defence builds, flat/substituted thresholds and CI are also skipped conservatively.
  An equipped skill with `skill_cannot_be_stunned` or contact-phase immunity disables this slice for the build.
  Its precise active action phase is not tracked, so even an inactive equipped skill is conservatively excluded.
- **Hit effects (2026-10-25).** The target's blood and the weapon impact sound come from S→C **0x1af** "action hit"
  (`InstanceProtocol.ActionHit`; class `0x1435e8558`, read `0x141fe43c0` → `0x1419c2100`, Actor handler `0x14219aa10`
  → `0x141e977f0`): object header (the attacker), u16 action sequence, u8 result stage, u8 derived action byte,
  u32 target id, u16 flags, u8 kind (bit 0: immediate processing rather than queueing, bit 1: hit data follows).
  Derived zero selects the current root action; nonzero selects a retained derived action, both with matching sequence.
  Local consumption matches `(sequence, derived, stage, target)`; kind bit 0 clear inserts without requiring an action.
  With bit 1: a u16 if `flags & 0x400` (`flags >> 10 & 1` in the reader), u8 code, u8 hit angle (0..255 a full turn,
  `atan2(dx, −dy)` from attacker to target), then a u16 for kind bit 2 and one for bit 3. The handler calls the
  attacker's `ProcessDamagePackageInternal` (vtable +0x230), which plays the effects; 0x1b1 stays authoritative on
  life. The attacker must have an Actor: the dispatcher (`0x14218e8c8`) passes the message on without checking the
  component lookup, and an attacker without one (an effect object, such as the flask meteor's warning) crashes the
  client reading +0x1b0 at `0x141e97829`. The server sends it before 0x1b1 on the default attack and on attack-gem hits (flags 0x4201, kind 3) and on a
  monster's hit on the player (kind 3, sequence 0xffff, flags 0x4201 plus 0x0040 when blocked and 0x0020 when critical,
  code = the largest damage component: 0 Physical, 1 Cold, 2 Fire, 3 Lightning, 4 Chaos; `HitCode`) and on an
  ordinary arrow's or wand bolt's contact (kind 3 with the shot's own action sequence, flags 0x4201 plus 0x0020 on a
  critical strike, code by type, the angle from the flight direction: blood, particles and the main-hand weapon
  effect, as GGG's server sends them on a bow hit); spells and gem projectiles skip it. The monster hit used to go out as 0x4601 with a 450 ms duration and kind 2. The static decode
  (`research/poe-rea-reference`, `Agents/docs/re/action-hit-packet-3.29.3b.md` §§1–4) shows that kind bit 0 clear
  only queues the package until an action with that sequence consumes it, which the fabricated 0xffff never
  guarantees, and that 0x0400 asks the client to stun the target itself, with its own avoidance roll, through the
  same interruption routine as 0x1d1; the player's recovery is already the authoritative 0x1d1 below.
  GGG's server does it differently (live capture 2026-10-29, §17).
  Sequenced bow shots use the main-hand bit `0x0200` and derived index 2 for the first arrow.
  Delayed rain landings and timed Kinetic Blast centres can queue kind 2 before admission.
  Each viewer matches the attacker and all eight key bytes (sequence, action byte, derived index and target).
  An admitted impact confirms once. A miss, replacement, hide, death or transfer discards the pending package.
  The preview does no damage. Ordinary melee and the first immediate cluster impact still use kind 3.
  Secondary hit flags include the damage type, e.g. `0x5001` for Impale and `0x5004` for a fire burst.

  Life updates use self or causal order. A pool retains up to 16 transitions per frame, keeping the first 15 and
  the final value on overflow. Recovery cannot sort ahead of the damage it follows.
  Kill credit (`0x0261` header object) may differ from the slayer (body). A finisher (`0x0230`) shares all ten
  header bytes. Legion flag 1 presents a breakout without touching the real death or fading a live actor.
  A Sand Spitter's hit on the player (live 2026-10-30) is kind 3, flags 0x4201 (0x4221 on a crit), code 0, skill
  index 2, with the sequence of the monster's own action (0x80c0…, from its 0x1ab), not 0xffff.

  KB/Rain target callbacks consume queued results; stage/end processing is mode/kind-filtered and retains ordinary
  queued records in the checked Predictive/Lockstep client bindings.
  S→C 0x1b0 carries the same handle and a process byte: remove the first match, optionally process; absent is a no-op.
  Its actual reader `0x141fe4440` normalizes every nonzero process byte to one. All multibyte result/handle fields
  above are big-endian. Including the common 12-byte header, 0x1af is 23..31 bytes and 0x1b0 is 21 bytes on these
  selected reader paths. Kind bits 2/3 add no fields unless bit 1 is also set. Optional fields default to zero in
  the fresh 0x1af factory; the payload reader itself preserves omitted fields on direct reread. See the
  [actual decoder contract](../re/projectiles/results-and-protocol.md#31-actual-payload-decoding-fresh-defaults-and-dispatch).
  See [RE 012: results and lifecycle](../re/projectiles/results-and-protocol.md) for duplicate handling,
  late-result limits, exact VAs and the distinction between local prediction and authoritative hit presentation.
  **Heavy Strike impact (2026-11-14).** Predictive Trarthus hits were observed entering `0x141e97e20`
  with a null action and stat view, after the pathing attack had gone; skill-specific hit callbacks require an action.
  The native `heavy_strike_02/heavy_strike_hit.ao` contains the impact mesh, particles and three sound events.
  Heavy Strike and its transfigured variants now present that AO as a short-lived server effect at a confirmed hit.
  Their generic immediate hit uses sequence `0xffff` to avoid a second skill impact if an action is still retained;
  it keeps typed blood/weapon feedback, critical flags and frame ordering. Other skills keep their action sequence.
  Impact removal uses the existing connection effect scheduler, including area retirement, rather than per-hit tasks.
- **Release.** A spell leaves at its cast animation's **contact** keyframe, which the client plays stretched to the cast
  time: the Witch's `spell_projectile_wand` in `Art/Models/CHARACTERS/Witch/rig.amd` is 1066 ms long with `contact` at
  599 ms, so Fireball leaves after 56% of the cast. `python -I scripts/re/anim_contacts.py` writes every class's
  contacts to data/animation-contacts.json (`AnimationContacts`); the Gateway waits cast time × that fraction.
  An area spell plays its action's Animation.dat row: the spell action base `0x1419e9840` asks virtual +0x4e0 (the
  base `0x141242690` returns 0x16, row 22 `SpellAreaOfEffect`); the IceNova action (ActionTypes 0x2748, constructor
  `0x141c02130`, vtable `0x143545408`) overrides it with `0x141243fd0`, `mov eax, 0x21`: row 33
  `SpellAreaOfEffectCold`. The class ACT maps that to `@SpellAreaOfEffect`, i.e. `spell_aoe_<stance>`
  (`spellaoe_` in the StrDex/DexInt/StrInt/StrDexInt rigs); the Witch's is 766 ms with contact at 266, so a 700 ms
  Ice Nova releases after 243 ms (`AnimationContacts.SpellAreaRelease`). `AreaSkillHit` waited the whole cast until
  2026-10-31, about 450 ms after the client's nova. Other area spells use the same lookup; their own action
  overrides were not read.
  **Ice Nova's ring.** The IceNova action's update (`0x141c02c10`, vtable slot 0x118) grows the ring by elapsed / 0.2 s
  (0.25 s with `skill_art_variation` 3) × `active_skill_area_of_effect_radius` (`0x141c02ec0`) and hits every target
  within it, so a victim at the edge is hit 0.2 s after one at the centre. `AreaSkillHit` sorts the victims by
  distance and waits for each (`IceNovaRing`); once released, the ring no longer depends on the player's action.
  Ordinary Ice Nova with level-one Spell Echo starts one ring per animation replay. Three 3.29.3c casts
  had two ring starts apiece, 542–546 ms apart, with the remaining repeat count falling from one to zero.
  None incremented the internal ring counter. Frostbolt casting remains unverified.
- **Cast speed (#192).** Genuine Spell/non-Attack skills keep the catalog milliseconds in both
  `base_spell_cast_time_ms` and `virtual_base_spell_cast_time_ms`. The native spell action already divides that
  virtual base by `1 + cast_speed_+% / 100`; pre-dividing it on the server applied cast speed twice.
  `SpellCastTiming` adjusts only the server duration and final `hundred_times_casts_per_second`, using the same
  computed cast-speed total. A 750 ms Fireball at +100% therefore takes 375 ms, and at -80% takes 3750 ms;
  the panel rates are 2.67 and 0.27 casts/s. The outgoing virtual base remains 750 in both cases.
  Native 3.29.3c evidence: `0x1419ea070` reads key 0x24b9 at `0x1419ea093`, divides by 1000 at
  `0x1419ea0a8`, then divides by one plus getter +0x498 / 100 at `0x1419ea0b0..0x1419ea0cd`.
  Its speed getter `0x1419e9f10` ordinarily reads `cast_speed_+%` (296) at `0x1419ea04c`.
  The alternate action `0x1419f1960` uses the same formula with getter +0x788.
  In the earlier recovery capture (`logs/monster-hit-recovery-cast.json`), a 1.066-second clip at playback speed
  0.0568533279 took 18.7500015 seconds: the old 3750 virtual milliseconds were divided by 0.2 again.
  Real-client Q casts in the combined validation build now have native clip durations 3.750000157 seconds at
  -80%, 0.375 seconds at +100%, and 0.75 seconds at zero. The native virtual base was 750 in all three captures;
  emitted cast rates were 27, 267 and 133 hundredths. Duration was measured as clip length / playback speed.
  Captures: `logs/skill-timing-after-fireball-{minus80,plus100,default}-real.json` in the integration checkout.
  These checks establish native clip duration; projectile release/contact alignment was not separately measured.
  Server projectile release, area-spell delay and the Portal spell's cast wait use the adjusted duration once.
  More cast speed: the native `cast_speed_+%` calculator `0x1427101c0` is
  `round((combined_cast_speed_+% + 100) × combined final − 100)`, at least −99; `0x14270ed40` multiplies the
  `_final` stats into that combined final. The stat getter `0x142502d90` runs no calculator, so the server sends the
  result. `FinalCastSpeedPct` builds that final as `0x14270ed40` does, in single precision and its order: each
  source is max(0, 1 + v / 100), multiplied, then ×100 − 100 rounded half away from zero. The sources are
  `active_skill_`, `righteous_fire_`, `suppressing_fire_debuff_`, `support_multicast_` (Spell Echo), `echoing_shrine_`
  and `cast_speed_+%_final`, `essence_support_` and `covered_in_spiders_attack_and_cast_speed_+%_final`, the weapon
  tree's main- and off-hand finals and `cast_speed_+%_final_for_minion`, unconditionally.
  The two totem supports' count when `is_totem` is 0, Fanaticism's when `casting_spell` is set and `is_not_hand_cast`
  is not. A module's own sources multiply after Fanaticism's (`GameEvents.CastSpeedMore`).
  The Frostbolt factor is min(200, per destroyed × destroyed recently) and the metamorphosis boss's is in permyriad.
  A genuine spell's record carries the total, a support's `base_cast_speed_+%` included, as its `cast_speed_+%`.
- **Spell repeats (Spell Echo).** The spell action base `0x1419e5460` gets `spell_repeat_count` (0x912) from its
  constructor (`0x1419e9b10`; the projectile action's `0x1419f13b0` passes it to `0x141ba4bf0`) and stores it at
  +0x2d4 (total) and +0x2d0 (left), both 0 for a Channel skill (type 0x30). At the animation's end `0x1419e6370`
  takes one off +0x2d0 and plays the animation again (virtuals 0x458, 0xf8) until none are left, so every repeat
  releases at the same contact a cast time after the last. `0x1419e5a40` applies the final-repeat stats when +0x2d0
  is 0 and +0x2d4 is not (`support_spell_echo_final_repeat_damage_+%_final` → `damage_+%_final_from_spell_echo_final_repeat`,
  the `spell_skills_*_on_final_repeat` crits, `support_greater_spell_echo_spell_damage_+%_final_per_repeat` × index).
  The count is calculator `0x1427eaec0`: `base_spell_repeat_count + skill_repeat_count`, plus
  `skill_repeat_count_if_mined` with `skill_is_mined`, and 0 with `disable_skill_repeats`. Spell Echo (SupportSpellEcho,
  item `SupportGemMulticast`) has `base_spell_repeat_count` 1, `support_echo_damage_+%_final` 0 and 40% more cast
  speed at level 1. The copy constructor `0x1419e5750` keeps +0x2d0, so every projectile's seeds take the repeats left:
  Spark's [sequence, 2 + index, left, owner], the random volley's third slot, the single random projectile's fourth
  (`0x141bb3e30`: [sequence, +0x11c, +0x458, +0x2d0, owner]) and the return roll's fourth.
  `SpellRepeats` sends the count with the skill and the server repeats its releases (`ScheduleGemProjectile`) and
  area hits (`LaunchProjectile`) a cast time apart, with the use's one cost and critical roll; a new action cancels the
  rest. A monster's projectile spells repeat the same way (`BossMoves.ShotRepeats`): one volley a cast, aimed anew each
  time, and the monster stays in its action until the last one. Its area and contact spells (`BossMoves.AreaRepeats`)
  land once a cast where the use was aimed, Fire Nova's later casts with `fire_nova_damage_+%_per_repeat_final` × index
  (ESTIMATED linear); Flameblast's count is its stages. Whether the client re-aims a repeat is not traced.
  The ordinary Ice Nova replay uses the same timing; see “Ice Nova's ring” above.
  Not modelled: the final-repeat and per-repeat stats (Greater and Awakened Spell Echo), and whether a repeat re-aims
  at a moving target.
  Lockstep holds a repeated use through all casts; ordinary Fireball/Freezing Pulse cancellation uses the first
  cast's early window and the last repeat's late window ([07](07-latency-visibility-movement.md) §6).
  Catalog instant skills retain their instant flag, zero server cast duration and no finite casts-per-second rate.
  A channelled spell's native base is preserved; its server interval uses the fractional supported cast duration
  without a new-action frame limit. This does not implement beam damage. Attack and non-spell timing are unchanged.
  For non-instant spells, a nonpositive speed factor or a duration exceeding signed integer milliseconds has
  no server duration, no hit/effect or mana cost, and zero displayed cast rate. Positive server durations round
  to milliseconds with a 1 ms numeric floor for integer waits; channel intervals and lockstep spell holds retain
  fractional seconds. This bound is not an official cast-speed cap. Conditional action-speed
  rules, skill-specific speed substitutions and further native timing mechanics remain outside this fix.
- **Instant skills.** The client knows an instant skill by its stat **`skill_is_instant`** (0x2064), not by the
  ActiveSkillType `Instant`; the server derives it from the type and sends it with `base_skill_is_instant`
  (`SkillCatalog.EffectStats`). Without it Haste's and Righteous Fire's actions used the spell action class (vtable
  `0x1434b84b8`, as Fireball's) and waited for a cast that never played: the action stayed the player's current
  action (+0x1b0, flag +0x218 bit 0x02), and the queued-action gate `0x141e941a0` refused every other skill (only
  Move passes it) until a move replaced it (Frida, live 2026-10-21). With the stat the client sends the skill as 0x191
  (above) instead. The 0x1ab handler skips a remote actor's action of a skill with 0x2064.
- **Bladefall of Trarthus** (`BladefallAltZ`, an instant toggle) times its volleys by the virtual
  **`bladefall_volley_frequency_ms`**, which the client reads from the skill record and does not derive itself. Without
  it (0) the client hung on the first use, the connection still open (#584). The record now carries it
  (`BladefallVolleys`: 700 ms / (1 + 2% per whole 100 maximum mana)). The original server, 2026-11-07, answers the use
  with 0x1ce, `skill_cost_over_time` (its list one 0) and `righteous_blades` (BuffVisuals: the blades raining), both with
  the skill bar's icon, and the player's `mana_spent_per_minute` (0x1b3: 300% of maximum mana, 2073 at 691); every
  volley (625 ms at 691 mana) it creates five `GroundBlade`s in the area (`GroundBladeObject`: Animated by MiscAnimated
  row, `BladefallGroundBladeAudio`, playing animation 2; a 0x2bc back to the type's own about a second later), each gone
  after the skill's duration; when the mana runs out it removes the buffs, sets the rate back to 0 and sends 0x2ca for
  the use. The Gateway does the same (`BladefallTrarthus.cs`) without the 0x2ca and the blob's one base-data entry
  (raw u32 `0x4ac375a4`), whose meaning is unknown; a second use while it runs is answered with nothing, as there.
  The server checks affordability before spending the cooldown and collects the first frame of cost before
  acknowledging the press with 0x1ce. It credits any rounding excess against later drain. For this skill the manual
  cast hook sees only paid mana, after Energy Shield or Life conversion. A repeated press leaves the toggle running.
  Each volley checks breakable props at impact, even without a monster target.
  The server removes the buffs and shared objects on exhaustion. The contributor observed that Predictive mode can
  keep drawing local rain and bursts until the gem is removed or the area changes (2026-12-13). Lockstep stopped both.
- **Cooldowns.** The client keeps a skill's cooldown itself (manager +0x170 records, cooldown group from the data, 36 =
  per skill; entries `{remaining s, total s, recovery rate, -NaN}` added by `0x141ef2840` when the skill is used), but
  only when the skill's stats have **`virtual_total_cooldown_count`** (0x4806; `0x141ef0ca0` returns no cooldown
  otherwise). The duration comes from the data (or `skill_cooldown_time_override_ms`) plus `virtual_cooldown_modifier_ms`.
  `SkillCatalog.EffectStats` sends `base_cooldown_count` and `virtual_total_cooldown_count` = GEPL StoredUses for
  skills with a GEPL Cooldown. The client creates the cooldown record when the skill is added (`0x141ef0f00`) and
  needs a cooldown time there: the skill's +0xc8, which comes from the **skill record** (the third u32 of the record's
  `u32, u32, u32, u8` → +0xc0, +0xc4, +0xc8, +0xcc in `0x141eedc30`), not from the data; or the stats
  `skill_cooldown_time_override_ms` / `skill_cooldown_is_4_seconds`. With 0 there the client kept no cooldown and the
  bar showed none (Frida: no records, +0xc8 = 0; live 2026-10-21); `GrantedSkill.CooldownMs` now carries GEPL Cooldown.
  +0xd0 (the cooldown group) comes from the GEPL row's CooldownGroup (+0x30).
  For ordinary one-use spells, attacks and warcries, the native base remains GEPL Cooldown; the final recovery
  percentage is player-computed `virtual_cooldown_speed_+%` (3398) + the skill's own base (3397) and virtual (3398)
  inputs once.
  A warcry adds the player's and the skill's `warcry_cooldown_speed_+%` (3640): PoB counts it as cooldown recovery
  for the Warcry skill type, and the client's own virtual (`0x142824b50`, checked against the disassembly) adds
  client stat 0xe38 when the skill has `is_warcry` (0xd7e), so the record's 3398 and the client's value agree.
  Dash quality 20 adds 10%; the player's base input is already included in its computed virtual value.
  `SingleUseCooldown` shares this resolution between granted skill stats and server readiness.
  The server retains remaining **base milliseconds**, subtracting elapsed game-clock time times the recovery rate;
  stat/skill refresh settles the old rate before installing the new one, and pause advances no game time.
  Its ordinary preflight atomically checks readiness, reserves one use, and changes action/movement under `Monsters`
  before an action echo or effect can run.
  A queued continuation keeps the original action/area ticket; cancellation consumes the accepted use without a refund.
  An attack approach only checks readiness, then reserves at arrival under its original action token.
  Instant 0x191 skills preserve the current action.
  A projectile's creation gate ends action cancellation; released flights continue with their existing area lifetime.
  Ordinary stored uses and Second Wind share the recovery state; spent uses recover one at a time.
  The first native queue entry retains progress, while later entries retain their full base-time budget.
  Same-effect gems retain shared recharge debt; recovery/capacity use the actual admitted socket instance.
  Blink (GEPL group 9) and Guard (10) debit each available member once. Warcries (1) share only with
  `warcry_skills_share_cooldowns`. Stances (11) and ordinary per-skill records (36) keep their own uses. The client reads
  `skill_cooldown_group_override` before its GEPL group at `0x141ef27e0`. Without an override of 36 a second
  independent warcry never sends its request. Peer progress is published only
  after the admitted use acknowledgement. Equipping a new group member inherits outstanding recovery debt.
  Unpayable ordinary uses are rejected before cooldown reservation and movement. Other extra-use sources,
  flat/override, pause-while-active, bypass, conditional/enemy recovery and official tick equivalence remain partial.
  A zero recovery rate stalls a spent use.
  Extreme input sums are bounded to avoid signed native `percent + 100` overflow.

  Native evidence: Actor +0x598 owns the manager; its +0x170/+0x178 range holds 0x48-byte records.
  A record's +0x10/+0x18 vector holds 0x10-byte entries: remaining base seconds, total base seconds, recovery rate,
  flags; record +0x30 is uses, +0x34 base ms, +0x3c skill id, +0x40 group.
  Constructor `0x141ef2730` reads skill +0xc8 unless an override applies.
  `0x141ef2840` takes the cooldown object at record +0x10 in RCX, recovery percent in EDX and group propagation in R8B;
  it stores base ms / 1000 and `(100 + percent) / 100` separately.
  Tick `0x141ef2610..0x141ef2628` subtracts elapsed time times rate.
  `0x141ef200a..0x141ef2047` can refresh active rates, but ordinary skill replacement does not call it for a positive
  rate change: `0x141ef1573..0x141ef15aa` only checks base/count changes or an existing zero rate.
  Likewise, SkillStats' `0x14219afcb..0x14219b047` checks modifier/count/override changes, not recovery percentage.
  Therefore updated 3398 alone leaves an active native entry at its old positive rate.
  A 0x2bc cooldown entry is taken as published (`total` and `remaining` both apply: an 11.365 s entry at rate 2.13 ran
  5.32 s), and a zero rate on it stops the ring with the icon dark and no sweep, as the official client's frozen entry
  (`3.00 / 3.00 / rate 0`) shows; the press prediction the client makes from 0x1ce keeps its own rate
  (`1 + 113 %` = 2.13 here), so the server's entry has to follow it. Every repeated entry replays the bar's cooldown
  animation, so one press must publish one entry. A 0x53 skill bar rebuild also re-creates the slot and resets its entry
  to the skill's own recovery rate (a held rate-0 entry sent before the rebuild counted again at rate 2.13 right after
  it), so a stat-only skill refresh — a guard or self buff starting/ending — does not rebuild the bar; only a skill added
  or removed does (#1127). Publishing the guard's held rate-0 entry *before* the 0x1ce also skips the press prediction
  altogether: `startCooldown` (`0x141ef2840`, called from the 0x1ce use through `0x141ef08db`) does not run when a zero-rate
  entry already exists (Frida: no `startCooldown`, the record's +0x10 vector stays `3.00 / 3.00 / rate 0`). The 0x1ce's
  native use refresh briefly restores the recovery rate, but the held remaining stays full so the ring does not move;
  `StartTriggeredGuard`'s held entry behind the 0x1ce freezes the rate again. Without the pre-entry the prediction swept
  ~109 ms (3.00 → 2.89) on a slow first press before the held entry froze it (#1127).
  The order of the two is not what the sends say: a 0x1ce world record waits for the area frame while the held send
  goes out at once, so the action can run after that entry and consume it, leaving the prediction with nothing to
  freeze it (live 2026-11-25: the ring swept through a whole buff and restarted when it ended). `UseInstantSkill`
  therefore publishes the held entry again about 150 ms after the action (`4 * FrameMs + 16`), in the area frame
  (`HeldGuardCooldownRefresh`), which freezes the running prediction without restarting its animation.
  A skill-list refresh (Actor 0x20, `SendSkills`) replaces every skill record, and that replacement refreshes an existing
  zero-rate entry (the `0x141ef1573` case above): a movement or conditional-item-stat refresh during the buff therefore
  started the held entry counting again at the recovery rate (Frida: `[3,3,0]` → `[3,3,1]` → counting, live 2026-11-19).
  `SendSkills` re-publishes the held rate-0 entry behind the list (`HeldGuardCooldownRefresh`), so the bar stays frozen
  through stat refreshes; a zero-rate refresh replaces the entry without restarting its animation (#1127).
  The regular guard group follows the cooldown of the guard that was used. While its buff is active, all equipped
  peers receive the same full, zero-rate entry. When the buff ends, their entries resume at the source's recovery rate.
  Manual and triggered guards use this group state. Vaal Molten Shell keeps its own cooldown.
  The cooldown-only Actor 0x40 trailer above fixes that without replacing a skill or consuming another use.
  `0x14219e694..0x14219e7eb` reads its entries; `0x14219e900..0x14219e948` replaces the matching cooldown's vector.
  `InstanceEntities.PlayerSingleUseCooldowns` sends remaining/total **base** seconds, recovery rate, flags `0xffffffff`.
  An empty vector clears a use that expired while the update waited; native base duration and group are untouched.
  Only eligible spent uses whose original action/instant acknowledgement reached its gate can request this refresh.
  The packet's factory samples game time and resolves the current skill id/effect map under `Monsters` at the actual
  send gate, after the skill-stat update; dead/old-area states and recycled skill ids cannot refresh the wrong entry.
  Unsynchronized progress stays dirty through rate round trips such as 1 -> 2 -> 1,
  including changes before acknowledgement.
  Rejected/unacknowledged uses send nothing.
  Predictive instant acknowledgements request one progress snapshot even at an unchanged rate.
  Lockstep 0x1ce consumes the native use itself: an immediate cooldown snapshot can arrive before its execution,
  causing 0x141ea44c0 to reject the already-spent use. It therefore refreshes only later changed recovery progress.
  Ordinary casts keep their native predicted initial timing and refresh only changed progress.
  A refresh replaces one entry, including zero-rate transitions, rather than appending or restarting it.
  Initial ordinary prediction/network alignment and official tick boundaries are not claimed exact.
  Pre-fix real-client Dash at +100% held base 2.5 s/rate 2 and completed natively within 1.4 s, but a raw 0x25 retry
  was echoed/moved before the server rejected it for 1132 ms remaining (`logs/cooldown-before-dash-plus100.json`).
  Automated checks cover 0/+100/-50%, source aggregation, quality, changing rates, pause,
  and atomic stale-use rejection.
  Real-client Dash checks pass for initial +100% (retry at 1.4 s), -50% (3 s refused, 5.2 s accepted), and an early
  0.3 s raw request with no echo, movement or mana charge.
  Pause held native remaining base time exactly through 1.2 s of wall time and refused the paused retry.
  Artifacts: `logs/cooldown-after-dash-{plus100,minus50,early,pause}.json` in the validation checkout.
  The initial rate-change check exposed the native positive-rate cache above: the server changed rate at 0.5 s,
  while the client retained rate 1 (`logs/cooldown-after-dash-rate-change.json`).
  A manual wire experiment replaced Frostblink's active entry with remaining 2.5/total 3/rate 2, retaining exactly one
  entry and native base 3000; this verified the reader, not the production refresh path
  (`logs/cooldown-manual-actor40-progress.json` in the validation checkout).
  The production Dash rate-change check now passes: an actual Q use retained native base 2500/total 2.5 seconds,
  and +100% recovery at 0.5 seconds changed the one existing entry from rate 1 to rate 2 without resetting progress.
  A raw retry at 1.3 seconds was refused without an echo or mana cost; at 1.7 seconds the native entry was empty and
  the next use succeeded. Exactly two accepted uses produced two action echoes and two mana costs.
  Artifact: `logs/cooldown-after-dash-rate-change-fixed.json` in the validation checkout.
  Layout, active/expired/zero/pause, rate-roundtrip and queued encrypted-send checks also pass.
  Frostblink's C→S 0x190 location-instant handling belongs to a separate contribution; it is not implemented here.
  [PoB](https://github.com/PathOfBuildingCommunity/PathOfBuilding/blob/dev/src/Modules/CalcOffence.lua)
  also divides base duration by recovery, then rounds ordinary one-use durations to its server tick.
  This server keeps its existing continuous game clock and does not claim that tick boundary behavior.
- **Cooldown bypass.** The skill record's u8 after the cooldown ms (skill +0xcc, §3) is the GEPL `CooldownBypassType`:
  1 Endurance, 2 Frenzy (Flicker Strike), 3 Power; `active_skill_cooldown_bypass_type_override_to_power_charge` on the
  skill makes it Power. While the skill cools down, `0x141ea4560` allows a use when the player's
  `current_removable_*_charges` of that type is above 0, and `0x141ea4290` takes one off the charges it counts in its
  buffs; the cooldown keeps running. At 0 (what the Gateway sent) the client never used Flicker Strike during its
  cooldown, whatever the charges (live 2026-11-09). `CooldownBypass` sends it and spends the server's charge.
- **Mana.** The server keeps the player's mana (`PlayerMana`): a cast pays the skill's `mana_cost` first (refused
  without enough), and `RunPlayerTick` regenerates 1.75% of maximum mana per second (Character.ot
  `mana_regeneration_rate_per_minute_%` 105) plus `base_mana_regeneration_rate_per_minute`, raised by
  `mana_regeneration_rate_+%`. Changes go out as 0x1b1 with pool 1. The same two formulas (`PanelStats.LifePerMinute`
  and `ManaPerMinute`) are sent per minute as `total_life_recovery_per_minute_from_regeneration` and
  `total_mana_recovery_per_minute_from_regeneration`, the Defence tab's Life / Mana Regeneration per Second rows,
  which the client divides by 60 — so the panel shows the regeneration the tick applies. An **attack** also waits for
  the shared attack timer (`AttackTiming`): the client re-aims a held attack every 50 ms, so before 2026-10-25 every
  use was a swing (Holy Strike: twelve a second, 6 mana each). Attack gem skills and the default attack share
  `Player.NextAttackAt`, a use may arrive a quarter of an attack early, and a use that arrives sooner is ignored:
  no cost, no swing, no 0x1b1. The client does not deduct the cost itself (a live trace of its Life pool showed the
  mana change at the server's 0x1b1), so no "cost back" update is needed.
- **Ground attack in dual wield crashes the client: the off hand's weapon stats were missing (issue #167, fixed
  2026-10-25).** A dual-wielded attack swings the off hand too, and the client sets that strike's weapon up from the
  hand's **own** final stats; it derives none (§4). The Gateway sent only `main_hand_*`, so the second weapon had no
  attack time, damage or reach on the client at all. A Holy Strike use on *empty ground* — an action the client starts by
  itself (`0x141e937b0` called from `0x141e94167`, its own click, not from the 0x1ab handler) and repeats one attack time
  later on its own — then animated the off-hand weapon (`holy_strike_animates_owners_main_hand_weapon`) with a null
  animation set: the weapon's `AnimationController` holds an animation set at +0x180 (Frida: rig animation id 493/494 in
  dual wield) and drops it when the animation ends, and the next action's first update (`0x141c9b190`) found +0x180 = 0
  and faulted at `mov r10, [r11+0xc8]` (0x141c9b351, access violation at 0xc8). Frida 2026-10-25 while the client builds
  the action read `off_hand_maximum_attack_distance` = 0 where the main hand's was 11. The Gateway now sends both hands'
  weapon stats from `WeaponStats()` (`WeaponFor` + `OffhandWeaponFor`, `SkillCatalog.Unarmed.OffStats`):
  `off_hand_minimum/maximum_physical_damage` (0x119/0x11a), `off_hand_minimum/maximum_total_damage` (0x2a0/0x2a1),
  `off_hand_base_weapon_attack_duration_ms` (0x143), `off_hand_total_base_weapon_attack_duration_ms` (0x221b),
  `off_hand_attack_speed_+%` (0x127) and `off_hand_base_maximum/maximum_attack_distance` (0x147/0x4d4). Live: the set is
  installed on every action (493/494 alternating) and holding the button on empty ground no longer crashes. What was
  *not* the cause: the echo's skill id, sending no 0x1ab for ground uses, dropping
  `holy_strike_animates_owners_main_hand_weapon`, the animated-weapons limit (the client derives
  `holy_strike_maximum_number_of_animated_weapons` itself from `base_holy_strike_maximum_number_of_animated_weapons` and
  `double_holy_strike_animated_weapons_limit`: 0x1400c3891 registers 0x1427a59e0), and the Templar rig's missing
  mace/sceptre stances (`Art/Models/CHARACTERS/Templar/rig.amd`).
- **Damage** (`SpellHit.cs`, `SpellDamage.cs`). Projectile hits, area hits and the selected spell's panel
  share the same typed packet: the catalog base hit, flat added spell damage scaled by damage effectiveness,
  conversion/gain with complete type history, then the matching generic/spell/elemental/typed/context increase bucket
  and supported aura/support more factors. Each visited modifier applies once, including ancestors of Chaos.
  Existing source precedence remains distinct at its established seams: interim `SpellHit` uses own-key overrides
  and player-first level-only conversion; final `SupportedHit` merges player and supported skill inputs with
  `MergeSkillStats`, retaining its existing base-field replacements and quality inputs. Panel and actual supported
  combat both finish with that same final supported packet.
  The final packet still applies the actual caster's spell-damage restriction and clears inherited hand rows.
  See [20](20-damage.md) section 2g for key 5341, zero-hit callbacks, RF and native verification boundaries.
  Damage ranges are floored only for display/rolls; the packet keeps fractions through conversion.
  The displayed per-use average and DPS retain the unrounded packet average, before critical strikes and target
  mitigation. DPS uses the skill's emitted casts-per-second value, not the weapon's attacks per second.
  This is the current server convention, not an official DPS calculation: crit weighting, target defences,
  per-type integer-roll expectation, cooldown/downtime and special skill mechanics are excluded.
  Hitless spells do not borrow weapon hits or turn flat added spell damage into a hit; their hit ranges and
  inherited weapon DPS/per-use fields are explicitly zeroed. This does not implement a beam or DoT damage panel.
  After linked supports finish their damage/type restrictions, the final supported spell packet replaces both
  `spell_minimum/maximum_*_damage` and inherited main-hand display fields. Zeroes clear a type removed by a support.
  The average and DPS use this final packet and the supported cast time, retaining the pre-critical convention above.
  Eight real-pipeline tests cover Controlled Destruction, Lesser Multiple Projectiles, Added Cold, Empower,
  combined supports, Brutality, unlink/relink/removal and a hitless Righteous Fire control with an equipped weapon.
  Native selected-panel checks cover twelve stages and fourteen captures on the isolated Standard fixture.
  Eleven positive captures bind the formatter's natural getter receiver to the current local player's live skill
  and freshly parsed primary stats; one removal capture proves Fireball's ID and previous instance are absent.
  Baseline, individual/combined supports, unlink/relink/removal and relog agree with the fixed native-table inputs.
  Brutality and hitless Righteous Fire publish explicit zero hit fields and show no damage rows. Their hidden
  zero rows have no independent formatter binding; Righteous Fire has no selected formatter receiver observation.
  Link changes use a held host and re-equipping it, so native in-place link mutation remains unmeasured.
  These checks establish this local pre-critical publication, not official critical-weighted DPS or DoT behavior.
- **Damage effectiveness.** `GrantedEffectStatSetsPerLevel.DamageEffectiveness` is an offset from 100%,
  normalized by `SkillCatalog` to `10000 + raw` permyriad before attack or added-spell consumers use it.
  KB level 1 raw 4000 means 140%, Clustering raw 0 means 100%, and Cyclone raw -1840 means 81.6%.
  Flicker Strike raw 7730/30890/69600 means 177.3%/408.9%/796% at levels 1/20/40.
  This follows pinned PoB `16de4b82`, `src/Export/Scripts/skills.lua` lines 311–321.
  The previous absolute-value interpretation under-scaled positive offsets and ignored negative offsets.
  Missing data retains the identity fallback; a known zero offset resolves to an explicit 100%.
  A spell's own base damage is already final; its added damage alone uses effectiveness (Fireball level 1: 300%).
  Attacks use the independently decoded `BaseMultiplier` for the local weapon packet and `DamageEffectiveness`
  for already-supported additions; local weapon flat damage stays in the former.
  Level-2 Tornado Shot offsets 110/100 mean 101.1%/101%, while Rain of Arrows -5140/-5100 mean 48.6%/49%.
  Pinned PoB `16de4b82`, `CalcOffence.lua` lines 3350–3356 applies these coefficients separately.
  New skill-specific added-damage inputs remain outside this correction (#368); native validation remains open.
  Normal KB's 40% less area damage is applied by the secondary-explosion profile, not the main-hit panel.
- **Per-level stats** add to a ConstantStats value of the same stat instead of replacing it (Righteous Fire's radius:
  18 + 0 at level 1).

### Upfront skill cost effects

3.29's ReminderTextUpfrontCost defines upfront costs as those that are not paid per second. Discrete payments include
paid channelling ticks and triggered skills. Link skills and Bladefall of Trarthus pay per-second costs separately.
Kitava's Thirst also requires the payment to use or trigger a skill, so an ongoing channelling tick does not qualify.

Scold's Bridle bases each Physical self-hit on the Mana actually spent on a qualifying payment. Tawhanuku's Timing
counts positive spell payments and recovers Energy Shield equal to the third payment, subject to recovery restrictions.
The ring settles before payment self-hits can trigger another spell. The count carries through area transfers and
clears when the ring's effect is lost or the resource state retires. Vaal resource costs count, but souls and
sacrifices do not.

## 9a. Gem skills without a projectile (first version, 2026-10-23)

Only projectile skills (Fireball) and Righteous Fire dealt damage: every other gem skill logged "no projectile". Now
`AreaSkillHit` gives them one hit, at the attack's contact keyframe (attacks, as the default attack but without the
walk-in offset) or at the area cast clip's contact (spells: `AnimationContacts.SpellAreaRelease`, see Release in §9;
until 2026-10-31 after the whole cast; Ice Nova's victims as its ring reaches them), on every living monster
within the skill's `active_skill_base_area_of_effect_radius` (in cells, else 12, grown by area of effect as Righteous
Fire's: `SkillArea`; halved before 2026-10-23, which the units do not support) of the aimed
point, or of the player when a melee skill is aimed too far. Attacks use the default attack's hit (`WeaponFor`: the
weapon in the hand by its WeaponTypes row with its local physical damage, added physical damage and attack speed mods,
else the class's unarmed attack; the player's stats on top), spells `SkillCatalog.HitDamage` with the player's stats; both convert and crit.
The player object of every area (`SendPlayer`) carries the same weapon attack, so the character panel's DPS includes the
weapon's local mods from the start (until 2026-10-23 it started with the unarmed attack, and only an equipment change,
`SendSkills`, brought the weapon's numbers).
`base_deal_no_damage` skills (Portal) deal none. An attack's hit carries the skill's damage effectiveness (§9). Not
modelled: the skills' shapes (waves, cones, chains, leaps) and stun. Area attacks now resolve evasion, block,
critical confirmation, damage and impale inside the admitted target lock, before any on-hit callback.
Decision: move contact rolls inside the existing admission gate rather than rolling before `HitMonster` and
discarding their result after cancellation. This keeps cancelled/paused/dead-owner actions from consuming RNG
or target state. Explicit blocked/evaded results reject the contact; treating them as zero-damage hits would
incorrectly update hit timestamps and callbacks. The roll policy and primary evidence are in [damage §2h](20-damage.md).
Current-branch native validation remains pending.

**Self-targeted spells** (ActiveSkillTargetTypes 4 or 10: Ice Nova, Discharge, Shock Nova;
`SkillCatalog.IsSelfTargeted`) go off around the caster wherever they are aimed (`SpellCentre`). Until 2026-10-29
every area spell was centred on the aimed point, so an Ice Nova cast on a monster went off around the monster while
the client drew it around the player. The client's own
action does the same: for a self-targeted skill (target types 4 and 10) it replaces the aimed point with the caster
unless `virtual_self_targeted_skills_target_location_instead` (0x2a6e) or `virtual_nova_spells_cast_at_marked_target`
(0x5361) is set (`FUN_1419439e0`).
Totem, mine and trap skills are left out, so Shockwave Totem and Stormblast Mine go off where they are aimed, and so do
Novas without a self target (Dark Pact, Ice Nova of Frostbolts). The totem's own shockwave is not this rule: with
`nova_spells_cast_at_target_location` it goes off on the nearest targetable monster in the totem's range
(`TotemUseLocked`), else around the totem.
0x2a6e is `casting_spell` AND `skill_is_nova_skill` (0x2a6c) AND the caster's `nova_spells_cast_at_target_location`
(0x2a6d) (`FUN_14289d210`, registered by `FUN_1400dc6c0`), and the skill input handler `FUN_140121a30` reads it for the
skill it builds a use for.
The Gateway therefore publishes `skill_is_nova_skill` = 1 in every Nova skill's record (ActiveSkillType Nova,
`SkillCatalog.IsNova`, `SkillCatalog.EffectStats`), and a caster with `nova_spells_cast_at_target_location` (Devout of
Lunaris) has its self-targeted Novas centred on the aimed point
([Polytheist](../game/polytheist.md)). Which point the client sends for a Nova (a ground use at the cursor, or a self
use) with and without the stat is not checked live yet; the Gateway log's 0x01ab line shows it.

**Melee area attacks** land on the aimed point within the area's radius plus the weapon's range, in front of the
player beyond it (`MeleeAreaCentre`). Holy Sweep's actions (`Sweep`, `SweepAltX`) swing around the player wherever
aimed, as the client draws them: centred on the target, the server's circle sat 15 cells towards it (live 2026-11-08).
Its hammers deal no damage: the client draws them, but the server has no hammerfall hits
(`holy_sweep_number_of_holy_bolts_to_create`, a 12-cell secondary area, `holy_sweep_hammerfall_damage_+%_final`).
Which other melee actions centre on the player is not known from the data (each skill's own client action decides).

**Shield Crush** (ActionTypes `ShieldWaves`, 0x0ee3) uses `ShieldBash` (Animation row 134, selected at
`0x141c1e730`). Each of its rig's three `wave` events calls `0x141c1e760` (event 0xe510). The cone offsets
are +30°, 0°, and −30° (`0x141c1ef20`), with the outer two reversed for class ID 5 (Templar). Each cone
has a 30° half-angle and an origin eight cells behind the player, with an eight-cell inner radius.
The base radius is 29 cells. `0x141c1ee20` doubles the centre's area before the centre-specific modifier
(`shield_crush_helmet_enchantment_aoe_+%_final`) and radius scaling; the third wave excludes targets
selected by the first. `animation_skill_clips` records the ACT stance's clip for the timing.

**Movement skills** (ActiveSkillType Movement: Leap Slam, Whirling Blades …): the server estimates their landing
when the skill starts (`Game.LandsAtAim`); keeping the starting cell made later resyncs pull the player back there
(live 2026-10-23). A resync follows at the end of the action ([07](07-latency-visibility-movement.md) §5).
Shield Charge instead walks there at its charge speed and hits on the way (§10k).

**Whirling Blades** (ActionTypes `BladeFlurry`, an old name: Blade Flurry itself is `ChargedAttackChannelled`) travels
the aim's distance clamped to 40 … 55 cells (25 and 55 for its monster variants, `skill_behaviour_variation` 2 and 1),
then stops before the first cell the player cannot stand on (setup `0x141b5cc70`). Its start check (`0x141b5dfe0`)
refuses a use whose line meets such a cell within the weapon's reach plus the player's size, or a ground aim beyond
120 cells; the client discards a refused use. Live 2026-12-08: the client discarded 9 uses into walls and 7 past 120
cells, and after both changes all 56 landings of a session matched the server's within 2 cells.
A Predictive use on a monster gives its ID, so the server estimates the relative aim from both walkers at input
time, from 250 ms before the simulation boundary through one tick after it. Both positions use the earlier
frame limit when the monster runs in Lockstep. A buffered input keeps that relative aim across path changes.
Observers get a ground aim within 120 cells that traces the same slide, even when the monster has crossed the player.
Different offsets can trace the same cells up to a wall. If no legal aim reproduces the slide, observers get placement.
The attack reservation and movement use one landing on the current simulation clock.

**Leap Slam** (ActionTypes `LeapSlam` 0x9779) resolves its range independently of its damage radius.
`0x1412fafd0` gives range 60, or 30 for `skill_behaviour_variation` 2 (Groundbreaking, from GrantedEffects.SkillID).
`0x1419fe630` scales the aim delta by `range / max(length - 1, 0)` when beyond range, rounding components with
`floor(x + 0.5)`; the integer endpoint is not a strict radius-60/30 circle.
`0x141a01520` searches from that candidate back toward the start for walking clearance and a clear layer-1 ray,
so a gap need not be walkable along the whole flight.
The server binds that landing to the use and resolves its area there, rather than applying an in-place melee reach test.

The native `leave_ground` and `hit_ground` events time the flight (`0x1419fd8e0`); its speed is distance divided by
that flight time (`0x1419fdaf0`). The named events and clip lengths are in `animation_clip_events` and `animation_clips`.
For total base duration B, final hand speed S and action speed A, the clip duration is
`B / 1000 / (1 + S/100) / (1 + A/100)`; `0x14270bce0` adds the skill's extra base milliseconds after the weapon's
local speed, before final speed (ordinary Leap Slam adds 550, Groundbreaking adds none).
The native startup skip seeks to `leave_ground - 0.01` animation seconds (`0x141944380`), not immediately to impact.
It requires behaviour other than 2, the character's skipping flag, and no active `instant_movement_skill_delay`
buff belonging to another action (`0x1419fda80`, `0x141944d40`). Flame Dash skips the same way (`0x141d397d6`).
The client never creates that buff. The Gateway grants it for the use's own attack or cast time, after GGG's statement
(Jatin_GGG, forum thread 2537995): movement skills are instant when first used and have their cast time when used
consecutively, until a delay that attack or cast speed shortens (`MovementSkillDelay.cs`).
Played live 2026-12-08 (held and repeated Flame Dash, Leap Slam): no end lag or snap back after a repeat.
After a startup skip, Predictive Leap Slam uses the remaining clip time for its repeat deadline.
Lockstep keeps the full swing, and a different attack may start at `hit_ground` in either mode.

Landing occupancy is separate from a successful hit: `0x1419fe0f0` pushes overlapping enemy centers apart by
source size + target size + 2, even without a hit roll. The server uses that geometry with its existing walkability,
knockback-immunity guards and queued position update; native displacement speed is not reproduced.
The `leap_slam_always_knockback_within_range` inner-circle argument reaches an empty default-client callback
(`0x1419fdce0`, vtable +0x530), so it does not establish the server's complete forced-knockback policy.
Server policy: a landing hit whose skill carries `leap_slam_always_knockback_within_range` forces knockback on every
enemy hit inside the landing radius (the quality/area-scaled hit radius, with no chance roll), using the ordinary
knockback immunity, distance, direction and native 0x1af presentation rules. The pre-hit occupancy displacement
(`LeapSlamDisplaceOccupants`) stays separate and unchanged; Vaal Ground Slam does not carry the stat.
Named movement-blocking regions and the native special-field landing gate also remain outside the server model.


**Flicker Strike** (ActionTypes `FlickerStrike` 0x6352, base class `0x141a5f640`) does not move the player on the
client: in 17 started Flicker actions with a target, nothing set the player's position (Frida, live 2026-11-09).
The action only picks its target (`0x141a5fa50`) and strikes. The pick: the clicked monster when its distance from
the player less its size is within 40 cells × (1 + `flicker_strike_teleport_range_+%` / 100) (`0x141a60380`; 60 with
`apply_cut_debuff_on_hit`), else the hostile monster in range nearest the aimed point (`0x141a60180`), else none and
it strikes in place. A predictive client's 0x1ab echo snaps only at 92+ cells, so the Gateway sends S→C 0x1b7 to
the landing (`FlickerStrike`); the action still keeps the use's sequence for the camera's smoothing (+0x11d0).
Where GGG lands the player beside the target is not on the client (nor published); the Gateway's local rule
(`FlickerDestination`, `PickFlickerLanding`): a random cell in a ring around the target (from just clear of its body to
`FlickerLandingOuterRadius`) that the player can stand on clear of stationary objects (NPCs, stashes, chests), in sight
of the target and within the strike's reach, preferring cells at least three cells from where the player stood, so
repeats on one target land around it; with no fitting ring cell, a cell inside the ring, else the movement landing, the
target's cell or a detour's end. A target behind a pillar or a corner is reached by a short walkable detour (bounded
`ClientPathfinder.FindPath`); one sealed behind a wall or a closed door is skipped for the next candidate, and with none
reachable the use is refused. The client's pick has no line-of-sight test (`0x141a5fa50`): skipping a sealed target is
the server's own rule. A Multistrike repeat goes to a random reachable monster in range. Not checked live.
Its buff (BuffDefinitions 1344 `flicker_strike_speed_boost`, `base_movement_velocity_+%`) is the server's too:
each use gives it for the skill's duration, scaled by `skill_buff_effect_+%` and `buff_effect_on_self_+%` (floored at
0%), and its bonus is in the movement speed the Gateway sends.

A transfigured gem (`AltX`, `AltY`) swings its base gem's rig clip: Holy Sweep of Hammerfalls shares Sweep's
Animation row 173 and `sweep_maul` (contact 350 of 1375 ms), so `GemAttackContactDelay` falls back to the base Id
(`TransfiguredBase`); with `sweepaltx`, which no rig has, the hit fell to attack1's 0.69 (live 2026-11-09).

**Holy Sweep's hammers** are the client's own actions. Their art (`sweep_hammer_fall`) scales to the skill's final
`active_skill_secondary_area_of_effect_radius` over its base size (`0x1414f44b0`, `0x1414f50e0`): the client derives
none, and until the Gateway sent it the hammers were drawn at scale 0 (live 2026-11-09).
The client picks and places every hammer itself, with draws the server repeats (live 2026-11-11, Frida on a
session client; every integer draw replayed with `AnimationVariantSelector.NativeRandom`):
- **Order.** Both scans list their candidates in the entity grid's order: 23-cell tiles row by row (x fastest), and in
  a tile the order the objects entered it (`0x141d7fb50` appends, `0x141d7fce0` keeps the rest in order, a tile change
  from `0x141e32360` removes and appends, `0x141d878e0`). Monsters spawned across two tile rows came row by row, each
  row in spawn order.
- **Holy Sweep** (`0x141b18a90`, at the swing's `0xC078` event): the monsters within its radius that pass a grid line
  test (`0x141d8a7f0`) and the client's own hit roll (`0x141940010` → `0x141ec38a0`, the target's attack entropy:
  [local hit prediction](../re/projectiles/local-hit-prediction.md)); 3 of 6 passed where the server's sweep landed on
  all 6. With more of them than `holy_sweep_number_of_holy_bolts_to_create` it draws indices over 0 … n (n counts as 0)
  from a TinyMT keyed [sequence, 0, player id, repeats left, 0, 0, 0, 0] until that many are flagged (`0x1419c73c0`
  reads 8 words; live: 13 candidates, 4 hammers, draws 10, 7, 6, 4). All are sorted by
  angle = atan2(offset) − atan2(target) + π/4 in 0 … 2π (`0x141b21c10`); flagged ones drop in that order, the first at
  contact and the rest as the swing passes their angle (0.22 s for angles 1.0 to 6.2 live; the per-frame rule is not
  read), each on its monster's cell 0.25 s before it hits (`0x141b19250`, `DAT_1436adc54`). The server uses its own
  landed hits as the candidates and drops all its hammers at contact.
- **Repeats** (Multistrike): an attack action's `+0x2d0` is its repeats left (set to the repeat count by
  `0x1419e5460`, lowered by each repeat in `0x1419e6370`, copied to its clones by `0x1419e5750`), and both keys carry it,
  so each repeat draws anew. A detached child's `+0x11c` is its parent's `+0x2d0` + 1 + `+0x11c` (`0x141943240`).
- **Hammerfalls** (`0x141b1a270` at the swing, a child action: `+0x11c` = repeats left + 1): waves every
  `holy_sweep_hammerfall_rate_ms` / 1000 / (1 + `combined_main_hand_attack_speed_+%` / 100) (floats, `+0x350`) while
  `skill_effect_duration` lasts, around the player's cell. Network stats run no calculator, so the client reads that
  stat only from the skill's stats: unsent, 16% attack speed still gave 0.7 s; the Gateway sends it. A wave
  (`0x141b19980`) takes the living monsters within `active_skill_area_of_effect_radius` plus their size (no hit roll),
  shuffles them front to back from a TinyMT keyed [sequence, left + 1, player id, left, wave], then std::sorts them
  by hammers taken (`0x141b22410`: insertion up to 32, else MSVC's introsort). Hammer h draws from [the same five, h]:
  a 0-99 roll per free candidate against 100 halved per hammer taken, else up to 3 points at angle Range(0, 6.28318)
  and distance Range(0, 1) × radius, (0, −d) turned and rounded half up (`0x1406654d0`), on walkable ground.
  `+0x2b8` was 0. Each hammer hits 0.1 s later in its secondary radius (`0x141b1a610`).
  A use the server forces on the player (an echo with a negative sequence, 07 §5) runs without its repeats, so the
  repeat keys are read from the code, not seen live.

**Channelled skills** (Cyclone): after the skill's 0x1ab start the client sends **C→S 0x197** (10 bytes: u32 BE x,
u32 BE y) every ~80 ms while the button is held, and **C→S 0x199** (2 bytes) when it is let go (live captures
2026-10-23). A channelled spell that stands still sends the same 10 bytes as **C→S 0x198** instead (Winter Orb, live
2026-11-09: same class and handler, and unregistered it was dropped as an unknown message, so the silence below ended
the channel one second in). A stationary Predictive channel can hold the same aim until release. Its 0x198 is
sent when the aim changes. The updates do not identify the network mode:
a native Predictive Cyclone sends 0x25 followed by 0x197 (3.29.3c). The 0x197 cell is where the channel is aimed now
(the cursor), not the player's cell: the first one, ~90 ms
after the start, is already at the 0x1ab target 45–60 cells away, then it drifts as the cursor and camera move
(live 2026-11-08). Taken as the player's cell it put Cyclone's sweeps around the cursor. Cyclone's player walks toward
it, an order re-aimed on each update, at the movement speed with the gem's `cyclone_movement_speed_+%_final`
(`ChannelAimedAt`, `Player.ChannelMovement`); a channel that stands ignores it. 0x197 does not come at the attack rate.
The hits run on the server's own timer (`RunChannel`, started with the channel): the first sweep lands as the channel
starts, then one sweep around the player's current cell every `SupportedAttackSeconds` (the skill's own speed, its
supports and the player's attack speed, as the tooltip shows), paying the cost each time, until 0x199, any other action,
running out of mana, death or travel. A moving Predictive channel also ends if its 0x197 updates stop for a second
(`LastChannelUpdateAt`, `Player.ChannelSkill`, `NextChannelHitAt`). One sweep resolves its damage
and multiplier once and rolls them per monster; every monster gets its hit, life update and death packet before the
sweep's deaths run their loot, experience and quest work (`AreaSkillHit`). Before, a sweep recalculated the whole skill
per monster and handled each death inline, spreading one sweep over up to 1.4 s in a crowd.

In lockstep, Cyclone's walk follows the client's own tick (traced per frame 2026-12-22):

- **Phase:** `CycloneChannelled::Tick` (`0x141d47910`) paths (`0x141d47c60`) in the action's first tick and every 100 ms
  after, a still cursor included. Actor ticks after Positioned has walked the frame, so a path laid in frame N takes its
  first step in N + 1. The server lays it at the start of N + 1, toward the target the client had in N
  (`RepathLockstepCyclone`).
- **Bodies:** its path block always asks for a phasing path (`+0x7a6`, set by the constructor `0x1412d1630`) and its steps'
  blocked test answers no, so living bodies never stop or turn it (`PlayerWalk.OrderBodies`, `Player.PhasingBlockers`).
  `PlayerWalk.StopAfter` clears `_orderBodies` before the stop frame's tick runs (`0x141e38420` clearing `+0x2c2` bit 4).
- **End:** after 0x1ae the client plays the rig's `ChannelEnd` clip at its natural pace (208 ms for the Witch, Duelist and
  Templar, 166 ms for the rest; attack speed does not scale it). A Move cuts it; any other action waits for its end
  (`HoldForChannelEndClip`).

An accepted channel owns `ChannelGeneration` as well as its action token.
The initial timer starts only after payment succeeds; 0x199 invalidates the generation under the combat lock.
Queued sweeps check it again after mana publication and inside each hit commit, so releasing and restarting the same
skill cannot revive old damage.
The sweep centre is sampled from the current walk after queued sends, rather than its earlier timer position.
Pause still rejects contacts, and each timer revalidates that its gem remains available before charging the next sweep.
A freeze or a stun's hit recovery (`PlayerActionBlocked`) suspends the timer: no stage is paid or swept until it ends.
A stage already paid when one lands is refused at its hit commit.
Blocked 0x197 updates are dropped. A moving Predictive channel can then reach its one-second silence limit.

**Storm Call** (`StormCall.cs`, `StormCallMarkers.cs`): each landing (the aim, a Spell Cascade area, a Spell Echo
repeat) sets a marker that strikes its area when the skill duration ends, and that strike also calls down every other
marker out; quality's chance strikes a new marker on cast. Storm Call and Vaal Storm Call capture the resolved skill
art for their server-created marker and impacts.

Consecrated Path's ground radius scales with the skill's area of effect.

Vaal skill duration also reaches Vaal Cleave's buffs, Vaal Lightning Warp's delay and a Mercenary's Vaal Lightning
Trap ground. It lengthens Vaal Molten Shell and Vaal Spark. It also lengthens the soul gain prevention of every Vaal
gem whose data lets skill effect duration affect it; where the data lets buff effect duration affect it (the Vaal
auras), increased skill effect duration applies there as well. Added projectiles lengthen Vaal Fireball's spiral.

**Vaal shapes:** the player's Vaal Burning Arrow explosion has base radius 16 (PoB `skills/VaalBurningArrow`
`radius = 16`; the 3.29.3c client's ground ring at +300% area spans about 30-33 cells, the server's 32); enemy and
mercenary Vaal Burning Arrows keep 12. Area of effect widens the player's Vaal Glacial Hammer ring; the player's Vaal
Ice Shot's Mirage Sharpshooters stand in a half circle in front of the caster.

**Multi-strike** (`SkillMultiStrike.cs`, `GemAttackStrikeGap`): a gem attack whose StatSet carries
`base_skill_number_of_additional_hits` repeats its whole sweep once per extra strike (Double Strike: 1). Each strike
has its own target scan, hit chance, damage roll, on-hit effects and ailments, and all share the use's one critical
roll ([poewiki Double Strike](https://www.poewiki.net/wiki/Double_Strike)); both use the main-hand weapon, as the wiki
says. The next strike lands on the clip's next contact keyframe (`data/animation-contacts.json` key `contacts`;
doublestrike_sword: 300 and 666 of 1000 ms on the Str rig, 299 and 899 of 1133 on the Dex rig), else half an attack
later. Spells, channels and Ground Slam's wave never repeat: a clip's number of contact frames is not evidence that each
deals damage (Cyclone's `whirl_*` has two per loop). The support form `skill_number_of_additional_hits` is not read, as
no source shows whether the two add.

Double Strike of Momentum uses its own stage counter (BuffDefinitions 2325). The client attack-speed calculator at
`0x142706610` multiplies speed by `(100 + double_strike_current_stages × double_strike_attack_speed_+%_final_per_stage) / 100`.
The server samples each pair's speed when reserving the use and applies the stage as that pair begins. The two contacts
keep the pair's timing.

**Ground Slam's wave** (`SkillArea.GroundSlamWave`): the skills whose ActionTypes action is `DistanceScaledGroundSlam`
(GrantedEffects GroundSlam, GroundSlamAltX, GroundSlamAltY, GroundSlamRoyale, PlaytestSlam) hit a sector from the
player whose front advances to the skill's reach; each monster is hit as the front reaches it, and the rest of the
sweep is dropped on death, area change or a closed connection.
Vaal Ground Slam's `VaalDistanceScaledGroundSlam` has a 39-cell base radius and a 0.375-second radial wave.
The 3.29.3c action begins at contact (0x141be7740) and advances its front by elapsed time over that duration (0x141be7b30).
The regular gem resolves to GrantedEffects `GroundSlam`; the +40% final radius and 4 melee repeats belong to the old
`ExileGroundSlam` row, which no GemEffects row grants. No player stat set or 3.29 Mod holds the four `ground_slam_*`
shape stats, so the wave uses estimates to calibrate live: 60 cells long at the generic 12-cell radius, shifted by the
skill's own radius; half angle 30 deg (half `ground_slam_cone_angle_override`'s cone), grown by `ground_slam_angle_+%`;
60 cells a second. Only the Vaal executor applies `groundslam_damage_to_close_targets_+%_final`.
The client queues a Move clicked during a swing instead of cancelling the swing (live 2026-11-07), so a gem melee swing
(`holdsItsSwing`: Melee, not channelled) keeps its hit over a moved action counter; only death, area change, pause,
freeze or hit recovery ends it. Its contact comes from its own rig clip (`GemAttackContactDelay`: groundslam_maul at
0.633 of the attack, attack1_maul at 0.692). The server walks on such a Move as it arrives while the client holds it
until the clip's cut-in (`Lockstep.cs`), so the server leads by up to about 0.3 s during a swing; holding the Move until
the contact (`HeldMove`) would align them.

**Winter Orb** fires `Metadata/Projectiles/FrostFuryMortar` (the effect's own name has no Projectiles row). While
channelling, a volley every `frost_fury_base_fire_interval_ms` (1200), with the 80% more while channelling and cast
speed added (`display_frost_fury_additive_cast_speed_modifiers_apply_to_fire_speed`), lands
its volley along a line across the nearest enemy: the count goes through the general projectile path, so the row's base count plus additional projectiles, with its gates and caps, decides how many area hits land. Stages build at the channel cast tick
(`hundred_times_casts_per_second` 400 with cast speed, the client's own rate) up to
`frost_fury_max_number_of_stages` (8) plus quality's `frost_fury_additional_max_number_of_stages`, each adding
`frost_fury_fire_speed_+%_per_stage` (20; the first none).
The stages are BuffDefinitions 1216 `frost_fury_stage` on one 0x1c1 instance updated in place: the count is bit2, and
after release the time left is bit1, drawn as a countdown under the count; a new instance per change restarts that
clock. A standing channel sends its aim as C→S 0x198 only when the aimed cell changes, so the orb ignores aim silence
while channelling. The orb is its own runtime: released, it fires at the released frequency while the stages decay one
at a time over the remaining duration (`base_skill_effect_duration` 1600 ms grown by `frost_fury_duration_+%_per_stage`
30 through `SkillDurationModifiers`: 5.44 s for 8 stages at level 1); re-channelling keeps the orb and its stages, and
death, area change and reload retire it. The buff plays the client's channelling art, which draws the orb, so the
server sends no orb object. Each shot is a `FrostFuryMortar` object glided to its cell at the row's 1500 units/s
(`ProjectileSpeed`); the area hit and MiscAnimated `FrostFuryExplode` (250 ms) land on arrival. Terrain blocks the
flight: a mortar stops at the first wall cell between the caster (or totem) and its landing cell, and the impact's
area hit does not reach enemies behind terrain.
The 0x1c1 trailing u32 list must not be empty for this buff: its visual starts the channelling art
(`0x1415d17d0` → `0x1417b6030`), which reads list entries 1 and 2 (buff +0x80) without a length check, so an empty
list faulted (`0xc0000005` at offset `0x17b6067`). Three entries (first form, not a totem) are enough.

**Dark Bargain**: at the cast's contact it explodes at the player's skeleton nearest the aim (else the player), paying
12% of its maximum life (never the last point) as added base chaos damage, then chains to the nearest unused skeletons;
with none in reach the player pays 12% of maximum life for 56% more damage. Radius 26, the default art scaled to it;
the seek and chain ranges are estimates.

## 10. Projectiles (experimental)

**Current implementation:** the [framework](../game/projectile-framework.md) owns gem/bow production routing and
the sole 30 Hz Core simulator. Without skill coverage, catalog-recognized projectiles use basic straight-flight
recipes; missing metadata is refused before costs. Coverage replaces recipes and presentation, never the engine.
The old callback flight, observed-motion estimator, fixed-gap spread and named return-policy helpers are removed.
The older native evidence below records packet discoveries and the replaced implementation: its 16 ms polling,
send-gate damage commits, return overshoot/debug flags and fixed-gap controls are not current runtime behavior.
Revalidate native gameplay against the current runtime; packet-layout evidence remains applicable.
The client's shared execution model is documented separately in [RE 012](../re/012-projectile-execution.md):
animation/contact-based emission, fan/Volley layouts, integer motion, local contacts, history/continuations and results.
Those static paths do not establish an official global 30 Hz cadence or a C→S per-projectile result-report contract.

**Hostile weapon shots.** A weapon variation selects the projectile before the equipped bow or wand fallback
(`DefaultArrow` or `WandProjectile`).
The server publishes these flights and omits native volley totals from the actor record to avoid a second visual.
In both network modes, a late joiner receives the active flight's creation before its movement.
Straight native mortars keep their variation and totals so the client draws them.
Both keep the windup aim, allowing a player to sidestep before contact.
A prepared volley includes skill arrows and spawn modifiers once.
A fixed skill count caps the volley.
A sequential barrage applies live modifiers when scheduling the volley,
so each scheduled release still produces one shot.

**Contact.** Cell-based flight uses the signed body size once and skips negative sizes.
Circular contact, pulses and area stages add the nonnegative body radius, treating a negative size as a point.
Walking totems use their path at the simulation time of the hit.

**Arrow modifiers.** The panel and release use the active hand and the supported attack's `skill_can_fire_arrows`.
A golem or companion uses its own weapon and skill flags, including when its owner changes weapons.
A bow attack's effective arrow pierce already includes generic pierce.
Compare it with the raw sum including legacy quiver stats 6408 and 6415, counting each source once.
A prohibition on piercing takes precedence over finite and always-pierce modifiers.

**The client predicts its own spell gem projectiles (Frida 2026-10-29, 2026-10-31).** One Fireball cast built two Projectile
components: one from the 0x2bb handler (`0x14218e5fa` → `0x141ec4a40`), one from the player's action
(`0x141e9a160` → `0x1419f16a0` → `0x141ec47e0`, a client-side object whose id the world assigns) with the same type,
`Metadata/Projectiles/StygianFireball`, 160 ms before the server's. With `number_of_additional_projectiles` 2 the
client built three before the server's three, so it predicts every primary projectile of the volley, from its own
position. The server therefore sends no object for a spell gem use's primary projectiles (`ProjectileOffense.ClientPredicted`,
`ProjectileSession.Publish`) and still simulates them; continuation children and area effects still go out. The
client made no explosion object of its own.
The older packet-driven Burning Arrow control on 2026-10-31 started action `0x415` but observed only the server
projectile. It did not establish the real local-input behavior: a mouse-triggered level-one Burning Arrow with a
Crude Bow on 2026-11-06 creates both the server object and a native client object 118 ms later, both
`Metadata/Projectiles/BurningArrow`. The native constructors come through `0x141ec4a40` and `0x141ec47e0`
respectively; both reach Projectile component construction `0x141e3ab90`. Suppress the duplicate primary server
visual for ordinary Burning Arrow (`ClientDrawsPrimaryProjectile`), preserving its existing server simulation and
continuation-child presentation. This visual correction does not generalize to unverified attack variants.
Repeating the mouse-input control after the correction creates one client Burning Arrow and no server arrow object.
Ordinary bow arrows and wand bolts (`ScheduleOrdinaryRanged`) are drawn by a lockstep client when the default attack's
record carries the count the server simulates (`OrdinaryRangedCountStats`; a bow's arrow totals too, as GGG's records).
Without that count, the 2026-10-29 ordinary-attack inputs produced only server objects. With it, a lockstep client drew
one `WandProjectile` or `DefaultArrow` per shot (live 2026-11-05, 39 and 36), so the server keeps their simulation but
sends no duplicate primary object. The record is sent again once the client shows it runs lockstep, since the player's
create goes out before it does. A predictive client's ordinary arrows and bolts retain their server objects.
These observations describe those supplied ordinary-attack inputs.


**Which actions predict (static, 2026-10-30).** The action class comes from ActiveSkills `ActionType` →
ActionTypes `HASH16` (Fireball 0xaa4e, factory `0x141283b40`, vtable `0x143451950`; Spark 0x7859, constructor
`0x141b37e20`, vtable `0x1435172b0`). Both derive from the projectile action (base vtable `0x1432452e8`) whose slot
0x618, `0x141bb3e30`, fires the volley: it reads `number_of_additional_projectiles` and creates each projectile as a
client object (`0x141ec47e0`, type from Projectiles.dat). Spark's slot 0x618 (`0x141b38e30`) only adjusts the count and
calls it, so Spark's sparks are predicted like Fireball's: the server must not send them. Spark's own overrides make
the flight a wander: slot 0x548 returns false (no fixed range), slot 0x558 (`0x141b384a0`) picks each leg, and slot
0x118 (`0x141b38c00`) counts the spark's life down and removes it at zero or 150 cells from where it started.
The life is set once, at `0x141b3860a`: `skill_effect_duration` (0x168) / 1000 seconds, ± up to 100% of
`spark_random_duration_%` (0x4397). That stat is virtual, so the client does not derive it from
`base_skill_effect_duration`: before the Gateway sent it (`GemSkills`, `SkillDurationModifiers.Seconds`) every client
spark died on its first tick and none was drawn (live 2026-10-30: sparks drawn).

Twister (`avian_tornado`, ActiveSkills row 1292) also uses Spark's ActionType 57.
SkillArtVariations `spark` selects ProjectilesArtVariations `spark_tornado` and Projectiles row 369,
`Metadata/Projectiles/SandTornadoSpark` (speed 250), rather than TriggeredSupportTornado.
Its 2,500 ms lifetime, nova, always-pierce and Avian-gain trigger come from the Twister stat set.
The client also needs final `skill_behaviour_variation=4`, absent from that stat set: without it the triggered action
creates ordinary Spark objects. Spark slot 0x310 selects the tornado branch at `0x141b35587`.
Variation 4 has no 150-cell leash and forgets client contacts every 100 ms; official server repeat parity remains unverified.

**Spark's wander (live 2026-10-31, Frida `scripts/re/frida/trace-spark-legs.js`, 1,084 sparks).** Each spark is its own
copy of the Spark action. Its first leg seeds the client's small generator (`0x14146fcd0`, the TinyMT32 key
initializer with this client's constants, as `AnimationVariantSelector.NativeRandom`) from four words: the use's
sequence (`+0x11a`), 2 + the spark's index in the volley (`+0x11c`), `+0x2d0` (0) and the owner's `+0x88` (the
player, 0x1000). Every draw is the float range `0x1404ce9b0`: N = (int)(hi − lo + 1) × 1000, k uniform in [0, N]
(`0x140485560`), value = k / N × (hi − lo) + lo in single precision; a zero-width range still draws.

- First leg (`0x141b384a0`): life (`skill_effect_duration` / 1000 × 1 ± min(`spark_random_duration_%`, 100)%), then a
  length of 15–25 cells toward the aim cell (target = start + round(delta × length / |delta|)), heading = atan2 of
  the delta, then a speed factor of 0.8–1.2 × the projectile speed (`0x141b38b10`).
- Each later leg (`0x141b38350`): a turn of ±45° (`0x141b38910`), or 0–2π after terrain stopped it, added to the
  heading and wrapped to [0, 2π]; a length of 15–25 (`0x141b38b80`); target = cell + truncate(cos, sin × length); a
  speed factor. Slots 0x4c8/0x4d8 (`0x141b38280`) end a leg by arrival, 0x4d0 (`0x141b38290`) by collision.
- `skill_behaviour_variation` (0x1921, slot 0x310 `0x14193ef20`) changes these: 6 gives ±120° turns and 10–40-cell
  legs, and 1, 2 and 4 forget hit enemies every 0.1 s instead of 0.66 s with no 150-cell limit. No player Spark gem
  sets it.

The Gateway flies the same legs (`SparkLegs`, `ProjectileProfile.Legs`): from the same seed, the server's legs are
the client's cell for cell (`SparkLegsTests`, three live sparks). The start cell is the server's walk position, which can be cells away from
the client's own (it snaps only beyond ~8.5 cells), so the drawn and simulated sparks then fly parallel paths.

**The client's volley (static RE 2026-10-31, `0x141bb3e30`, setup `0x141bb39b0`).** Every spell projectile the client
draws itself is aimed by one of four patterns, checked in this order: parallel (`0x141bbb460`, when
`support_parallel_projectile_number_of_points_per_side` is set), random directions (`0x141bbbd10`, seeded through
`0x140404fb0`, when `random_projectile_direction` is set), nova (`0x141bbbf90`, when `projectiles_nova` is set or a
Disgorge nova applies; projectile i flies i × 6.28318 / n from the aim), and the fan (`0x141bbc1c0`) otherwise.
The fan scales by k = (`multiple_projectiles_projectile_spread_+%` + 100) / 100 and steps
max(min(atan(k × width / aim distance), min(2π, k × 120°) / (n − 1)), 0.14279968 rad), where width is
`total_projectile_spread_angle_override` world units, else 60 (fitted to 175 live Spark volleys). A fixed spread
replaces that step with max(fixed, 0)° / (n − 1): it is −1, so no spread, with `projectile_remove_default_spread`, else
`fixed_projectile_spread`. The Gateway spreads every client-predicted spell this way (`ProjectileNativeVolley`,
`ClientDrawnVolley`); parallel is not ported yet and keeps the server's own fan.

Random directions: the setup fills a six-word key when the release asks for it (the plain release `0x141bb6a10` does)
and `random_projectile_direction` is set: [sequence `+0x11a`, `+0x11c`, `+0x2d0`, `+0x458`, the owner's `+0x88`, slot
0x540 (always 0)]. `0x141bbbd10` adds a 0, seeds `0x141bbcb00` (the keyed initializer for seven words) and turns the
aim of projectile i by its own float draw in 0–2π (x cos a − y sin a, y cos a + x sin a). A lone projectile takes
another path in `0x141bb3e30`: its detached copy seeds `0x141a0f3e0` (five words: sequence, its `+0x11c` = 2, its
`+0x458`, `+0x2d0`, owner), draws a in 0–2π and flies along (sin a, cos a) whatever the aim. The Gateway takes
`+0x11c`, `+0x2d0` and `+0x458` of the casting action as 0 (the action's initializer zeroes `+0x11c` and `+0x458`;
static only) (`RandomVolleyAngles`).

The client flies its own projectiles `projectile_maximum_range_override` cells, else 50 with
`reclaimed_malevolence_notable_abyss_searching`, else 150 (slot 0x600, `0x141ba8d60`); a return (`0x141bb5570`) aims
at the caster's cell and flies that range past it. The Gateway uses both for client-drawn projectiles (live 2026-10-31:
at the server's old 120 cells a returning Fireball hit before the drawn one came back).

The return chance (`0x141bb2f80`, slot 0x698, asked when a projectile ends its outward flight) is rolled by each
projectile's own copy: none with `skill_projectiles_cannot_return`; always with `projectiles_return`, or
`attack_projectiles_return` on an attack; otherwise `projectile_return_%_chance` under 100 rolls `0x1404d0990` in
0–99 from `0x1419c73c0` seeded with eight words, [sequence, `+0x11c` (2 + the projectile's index), owner, `+0x2d0`,
byte `+0x2b8`, 0, 0, 0], and returns below the chance. Only a decrement of `+0x2b8` was found (`0x141ba70b0`); the
Gateway takes it as 0 (`ReturnRolls`, `ProjectileProfile.ReturnRolls`), which needs a live check with a return chance.

The captures above are bounded runtime observations, not a universal attack-versus-spell rule.
The pinned executable has shared emission and final client bindings for ordinary ranged attacks and TS;
release eligibility, effective count aliases, selected resources and lifecycle determine whether emission occurs.
The earlier TS research branch enabled native mothers after publishing arrow aliases and reported duplicated
wind/children when server-created stages remained. That branch behavior is not a current-main implementation claim.
See [the client/server contract](../re/projectiles/client-server-contract.md) and
[external evidence](../re/projectiles/external-ranged-evidence.md) before changing prediction ownership.

The following object/move notes describe the historical server-created path.
The client's Projectile component (vtable `0x1435aada8`, 0x20 bytes) does little by itself:
slot 17 reads nothing and almost every other slot is a bare `ret`.
Native flight/contact logic resides in action/Positioned paths, not this small component.

- **Object.** A 0x2bb of the Projectiles.dat type named after the effect (`Metadata/Projectiles/Fireball`, hash of the
  path; the type register knows it from the table). `Metadata/Projectiles/Projectile` deserializes Positioned,
  Animated, BaseEvents and Projectile, so the blob is Positioned, one Animated byte and the tasks byte
  (`ProjectileObject`; the Animated component is index 1). Its byte 0 has 0x02, so the create wakes the object itself and
  no 0x1a9 follows ([07](07-latency-visibility-movement.md) §3). The real link between a skill and its projectile is
  unknown; the Gateway matches the Id, then the Id with a `Royale`, `AltX`, `AltY` or `AltZ` suffix removed: 3.29
  files the Royale and transfigured duplicates of a skill under its own name plus a suffix, and those
  duplicates fire the base skill's row (the Lightning Arrow gem grants `LightningArrowRoyale`, whose row is
  `Metadata/Projectiles/LightningArrow`). `ProjectileFallbacks` covers the effects no suffix rule reaches, because their
  row is named otherwise (Elemental Hit's `ElementalHitArrowCombined`). Multiple projectiles are one object each, spread around the
  aim (`ProjectileSpread`: `number_of_additional_projectiles`, `projectile_spread_radius` or 10°); the client also spawns its own copies of a gem use's volley (above), so those objects
  are no longer sent. Kinetic Blast's effect is ClusterBurst, which names no
  Projectiles row, so it falls back to the wand attack's `Metadata/Projectiles/WandProjectile` (3260) and plays
  `Metadata/Effects/Spells/cluster_burst/big.ao` where it lands; a landing on bare ground runs one area hit of the
  skill's radius (its secondary explosions are not modelled). Rolling Magma (once Magma Orb) creates
  `Metadata/Projectiles/MagmaOrbShort`, one client object per cast (Frida 2026-11-01, `trace-projectile-create.js`).
  Its ground bounces are the shared terminal `0x141ba9350` with no contact, once per impact: the action's chain budget
  (`0x141bb8fc0`, vtable +0x638) is the skill record's `virtual_number_of_chains_for_projectiles`, and the executed
  count +0x458 goes 0, 1, 2 across the impacts, 375 ms apart; the enemy search `0x141bb14f0` never runs, so the orb
  bounces straight on even beside monsters (`trace-chain-decisions.js`). The client reads the budget from the skill
  record it holds, which is only resent with the skill list: with 0 there (the server's ground chains are not
  `Chain`) the orb stopped at its first impact, and after the fix it bounced only once the gem was socketed again.
  Lightning Strike's row is `Metadata/Projectiles/LightningSlash` (1600), not `LightningStrike`.
  The 3.29.3c client creates its three bolts locally: a server create duplicates them.
  A Positioned trace aimed left from (391,352) starts all three at (388,352), rather than the sword's contact point.
  The native flights have different durations; their per-projectile speed variation is not yet mirrored.
  Lightning Strike of Arcing (`LightningStrikeAltX`) uses the same action and one bolt at base. The melee target is
  excluded from its bolt, and a successful melee hit makes the bolt unable to miss. Its stats give the bolt 50% less
  hit and ailment damage and 10% more per chain already made, so the first projectile contact has no chain bonus.
  Spectral Throw's row is `Metadata/Projectiles/ThrownWeapon` (1000). Its action (ThrownWeaponProjectile, HASH16
  0xcf7b) draws its own weapon, as a spell does, so the server sends none. Frida 2026-11-02
  (`scripts/re/frida/trace-projectile-path.js`, Positioned path of the client's object): the weapon slows evenly to a
  stop roughly 42 cells out on a stock throw, then speeds back to the thrower. The 3.29.3d outbound position is
  initial speed times elapsed time minus half the deceleration times elapsed time squared. Faster Projectiles
  therefore extends both the outward distance and the time to turn. The flight turns early at 130 cells.
  The release is not a throw clip: the class ACTs map `SpectralThrow = "@Melee"`, and with a one-handed sword, mace or
  axe and a shield (there is no one-handed mace or axe stance) that Melee alternates the views
  `attack_sword_shield_01a`/`01b` of `doublestrike_sword_shield`. Each view plays at its length over its ACT
  `attack_time` outside its slow span, which stretches as §4 describes (Scion: 0.886 and 1.686, measured). The Witch's
  01b played at 1.45 instead of 2.8, which is unexplained.
- **Pierce.** Pierce Support's `projectile_base_number_of_targets_to_pierce` (2 at level 1, 4 at level 20) and the other
  pierce stats give a hit budget of 1 + pierce: the projectile passes through that many monsters, each hit landing as
  the glide reaches its cell; the support's more Projectile Damage is part of `SupportedHit`. `always_pierce` is
  unlimited. The return leg uses the same budget; Returning Projectiles Support's `returning_projectiles_always_pierce`
  hits all targets. Contacts are observed during the flight, not selected along the launch line: a target that
  leaves the line before contact is missed, one that walks into it is hit, and the budget is spent only at real
  non-evaded contacts; blocked contacts still spend budget. The return leg is swept the same way as the projectile flies back.
- **Returning projectiles.** A projectile whose stats allow it (`projectiles_return`, `attack_projectiles_return`,
  `projectile_return_%_chance`; `skill_projectiles_cannot_return` forbids) returns
  from a target/terrain collision or from maximum distance (Freezing Pulse only from a collision), flies back to the
  caster and 15 m (150 cells) past them, and is then removed (`returned_projectile_speed_+%`). Only one return per projectile; Spark and the other self-moving/rain/tornado
  secondary projectiles cannot return; Fireball explodes after the return. The return leg damages every monster along
  it except the one it returned from, with Returning Projectiles Support's less Damage
  (`support_return_returning_projectiles_damage_+%_final`), and `returning_projectiles_always_pierce` lets it hit all
  of them (otherwise the first only). A simultaneous volley is shotgun-limited to one hit per target, out and back.
  The return's hits land as the returning projectile reaches each cell, not when the turn happens; ailments and
  pierce/fork/chain priority are not modelled.
- **Attack evasion (issue #75 review).** Gem projectile contacts now use `SupportedAccuracy` for the first
  evasion check and independent critical confirmation, including real Additional Accuracy support inputs,
  target modifiers/Blind/Masteries and raw cannot-evade flags. Spells bypass attack accuracy. A missed target
  does not stop the flight, spend a pierce allowance, trigger an impact/impale/on-hit callback, or enter the
  volley-wide exclusion. It is checked once per straight leg; another projectile or return leg may check it
  again using the defender's existing entropy. The same hit chance confirms critical results before return
  damage scaling. Piercing/returning critical hits now reach the critical flask callback too.
  Forward first-contact, piercing and returning sweeps admit state changes under the send gate and monster
  lock. Queued pause/transfer/dead-target checks precede random draws and mutations. Each simultaneous ordinary
  gem volley shares its forward exclusion; the old allocation inside the angle loop gave each projectile an
  independent set and could damage a target multiple times. Return exclusion remains separate. Kinetic Blast's
  existing special handling is retained, and its secondary-explosion/skill-specific rules still need review.
  [Official 2.0.0 notes](https://www.pathofexile.com/forum/view-thread/1304441) establish the general rule against
  multiple simultaneous direct projectile hits; they do not certify every modern skill exception.
  Decision: preserve gem inputs sampled at contact and ordinary bow inputs frozen at release. Uniformly freezing
  all gem sources would change their established lifecycle without snapshot evidence. Preserve the existing
  miss-continuation policy rather than consuming a collision as a zero-damage hit, which would stop the flight
  and trigger impacts. Do not mark remaining flight rules complete: pierce-budget terminal positioning,
  return-from-target exclusion, return terrain/endpoint sampling, secondary explosions, sequential volleys,
  special repeat rules and native parity require further work. Ordinary gem volleys and return hits now share
  the original per-use critical roll; see the conditional critical policy above.
  Twenty-four added automated cases cover real Burning Arrow/Fireball/support contacts, returning damage,
  simultaneous volley exclusion, missed/blocked budgets and delayed admission. The expanded focused run passes
  29 cases. This is automated validation, not a fresh native flight capture.
- **Flight.** S→C **0x1ba** to the target cell at the row's `ProjectileSpeed` (world units per second, 1040 → ~96
  cells per second at 250/23 world units per cell). The u32 at +0x28 is a **height**, not padding: the handler
  (`0x141e33fd0`) passes it to `0x141e37740`, which keeps the terrain height for 0x7fffffff and otherwise sets
  z = -marker * 7.8125, reading the packet height as the signed Positioned marker, not signed world-z steps.
  With 0 the fireball sat under the ground and did not seem to move; with 0x7fffffff it flies (slowed to 10 cells per
  second with `Game_PROJECTILE_SPEED` to watch it). Positioned's vtable +0xd8, which the move calls when the flag
  byte has bit 0, is a `ret`; the interpolation is `0x141e50880`.
- **Rotation.** Positioned rotation (+0x29c) = **atan2(dx, −dy)** in grid cells (the player's own moves traced with
  `trace-move.js`: facing (+15, −18) read 0.668).
- **Ordinary speed modifiers (2026-10-25; automated and live Fireball checks).** `ProjectileSpeed` scales the
  table's world-units/second by `1 + (player final projectile_speed_+% + skill base_projectile_speed_+%)/100`,
  then converts to cells/second with 250/23 world units per cell. `Stats.dat` marks `base_projectile_speed_+%`
  (client key 178) as a scalable non-virtual input and `projectile_speed_+%` (1407) as virtual. The player's
  `CharacterPlayerStats`/`PanelStats` total already includes its base input, so that input is not added again.
  Skill inputs are read separately from `SkillCatalog.EffectStats` at release, including level/quality, rather
  than overlaid on the player's raw values. For example, Freezing Pulse's quality row grants 2000 permille per
  quality: +40% at quality 20 adds to a player's +30%, giving 1.7 times table speed.
  The additive formula follows PoB's [ProjectileSpeed calculation](https://github.com/PathOfBuildingCommunity/PathOfBuilding/blob/16de4b82d57f1c0de6eb40f37143c32d4da36a02/src/Modules/CalcOffence.lua#L1152)
  and [modifier formula](https://github.com/PathOfBuildingCommunity/PathOfBuilding/blob/16de4b82d57f1c0de6eb40f37143c32d4da36a02/src/Modules/CalcTools.lua#L16),
  restricted here to additive increases/reductions. One resolved speed drives collision prediction, 0x1ba's
  duration and the server's flight delay. A finite positive `Game_PROJECTILE_SPEED` still overrides the result
  in cells/second. Invalid overrides fall back to the modified table speed. Finite positive overrides, including
  0.001 cells/second, are preserved when their flight duration is representable. Only a nonpositive speed or a
  flight exceeding [.NET's maximum Task.Delay duration](https://learn.microsoft.com/en-us/dotnet/api/system.threading.tasks.task.delay?view=net-10.0)
  (4,294,967,294 ms) gets a distance-dependent lower speed bound, before collision prediction. The bound includes
  endpoint rounding and is a numeric guard, not a measured official minimum speed.
  More/less modifiers, conditional and per-charge speed, support-gem application and special projectile speed
  rules remain unimplemented.
  Live validation used a copied OfflineWitch database and three Fireball casts over the same 116-cell path.
  At 0/+100/-50% raw player speed, the logs reported 95.7/191.4/47.8 cells per second; the actual 0x1ba payloads
  carried durations 1.212375/0.606187/2.424749 seconds. Before the patch, both 0 and +100% used 95.7 cells per second.
  These checks cover travel timing, not moving-target collision or pixel-level matching with the official game.
- **Maximum range and action speed (2026-10-31).** One movement instance is capped at 150 client units = 15 m
  (10 units per metre; 1 Gateway cell is 0.1 m). The Gateway baseline is now 150 cells through
  `system_settings.projectile_maximum_range_cells`; `projectile_distance_override` sets an exact shorter distance and
  `projectile_maximum_range_override` caps it. Fork, chain and split are new movement instances, so each continuation
  leg gets a fresh 15 m budget and total travel can exceed 15 m; return keeps its measured 150-cell overshoot.
  Action speed is not a projectile input: it changes attack/cast/movement pacing, not projectile speed or the cap.
  Projectile speed only changes the time to the endpoint (and how far a limited-duration projectile gets before it
  expires, up to the cap). `action_speed_-%` is composed additively with chill/freeze and then multiplies the final
  attack, cast, movement and stun-recovery paces; it does not change the attack/cast/movement stats themselves. New
  actions are limited to one per server frame (30/s); channelling repeats use their speed-only interval and are exempt
  from that cap. Trap/mine throwing, warcries, totem summoning, monster action-speed floors and the buff/debuff sources
  (Tailwind, Harbinger, Temporal Chains) remain outside this slice; the full contract is
  [#246](https://github.com/LocalExile/LocalExile/issues/246). Evidence: the client's Stats rows and PoE Wiki
  [Action speed](https://www.poewiki.net/wiki/Action_speed),
  [Projectile](https://www.poewiki.net/wiki/Projectile) and [Range](https://www.poewiki.net/wiki/Range); no live
  native flight or stun-animation capture yet.
- **Hit (reworked 2026-10-25).** `ProjectileFlight` advances from the
  connection's elapsed game clock, polled about every 16 ms. For each interval it solves the earliest intersection
  of the projectile segment and each living monster's observed movement segment in relative coordinates. A projectile
  the client draws itself (spells, `ProjectileOffense.ClientPredicted`) uses the client's contact rule below; any other
  keeps the 4-cell circle (`ProjectileProfile.Radius`) against the monster's centre. It keeps previous samples
  across movement orders, rather than choosing a future target at launch. A monster can walk out of a formerly
  predicted hit, walk into the path later, or intercept before a farther monster. Removed/dead monsters are omitted;
  new objects and replaced walk estimators are tested only at the current endpoint, without inventing past motion.
  The first contact stops the flight; range expiry without a contact removes it without an explosion.
  Live at 10 cells/s on The Twilight Strand: a monster ordered from (330, 220) to (330, 240) after release was
  missed, and the projectile reached the wall at (369, 220).
  Ordering the monster from (330, 240) into the ray after release produced a hit at (326, 220).
  These checks used actual monster movement orders; nearer interceptors and dead targets also have automated coverage.
- **The client's object contact (static RE 2026-10-31, checked against the disassembly).** Creation (`0x141bb3e30`)
  copies the Projectiles.dat row's `CollisionRadius` (+0x3d) to the projectile's Positioned +0x1e3 and
  `CollisionCandidateRadius` (+0x5f) to +0x1e4. Its move (`ActionProjectile` starts it through `0x141baf9f0` →
  `0x141e37560`, which stores the action's contact callback, std::function vtable `0x143537b38` → `0x141bafee0`, at
  Positioned +0x160) steps the flight one grid cell at a time (`0x141e35a50`, cell from `0x141e50a90`). Before each
  step it tests terrain with +0x1e3 + 1, then, at `0x141e35d0a`, objects with `0x141e4b140(grid, next cell,
  max(+0x1e3, +0x1e4) + 1, layer, positioned)`. That query walks the 23-cell tile buckets around the cell and, per
  object (`0x141e4b3a0`), contacts it when `max(|dx|, |dy|) − object +0x1e3 < reach`, all in integer grid cells
  (+0x294/+0x298), skipping objects of size −1 (`cmp r10b, 0xff`). So a projectile cell contacts a monster at
  Chebyshev distance ≤ max(CollisionRadius, CollisionCandidateRadius) + the monster's Positioned size (`ObjectSize − 1`):
  a square, not a circle, and the monster's size counts. Fireball (2, 2) and Spark (`Metadata/Projectiles/Spark`, 1, 2)
  both reach 2 cells; a common ObjectSize-3 monster is hit 4 cells from its cell on either axis.
  `0x141e36100` then filters team relations (matrix `0x144494810`) and calls the stored callback (+0x198, or +0x1d8 with
  +0x1e6 bit 0x40), which reaches `ActionProjectile::CollideWith` (`0x141baa5c0`, already-hit and immunity checks). Only
  for a target with neither Monster nor Player component, and a projectile whose +0x1e4 exceeds +0x1e3, does
  `CollideWith` narrow the reach to `CollisionRadius` (Chebyshev − target size ≤ +0x1e3). A projectile created
  inside a monster's square is tested once at creation (`0x141bac460` → `0x141bbae50`, reach 1).
  The server (`ProjectileProfile.ContactCells`, set in `ClientDrawnVolley` from `SkillCatalog.ProjectileContactCells`;
  `ProjectileActor.Size` from `LivingCollision.Size`) solves the same square in continuous coordinates: cells are
  centred on integers, so its half-width is reach + size + 0.5. Not live-checked yet.
- **Stopping at contact (static evidence and live verification, 2026-10-25).** The initial 0x1ba goes to the
  range/static-wall endpoint. At a discovered contact, S→C **0x1b7** relocates it to the rounded contact cell with the appropriate height,
  then the Animated swap below plays its impact. The 3.29.3c Positioned handler's switch (`0x141e33fd0`) maps 0x1b7
  to `0x141e340e7`: it stores the height at +0x290 and trailing u32 at +0x2b4, then calls `0x141e34540`. That routine's
  tail (`0x141e3496f`) calls `0x141e38590`, which clears the movement durations at +0x240/+0x280 and movement flags.
  Thus the explosion does not continue along the old glide. `InstanceProtocol.Teleport` now accepts an optional
  fixed-height marker and float world z; existing calls retain their two zero fields.
  Unlike 0x1ba, 0x1b7 copies the fixed pair directly. For a Positioned marker `m`, send
  marker `m` and float world z `-m * 7.8125`, matching the creation pair and the glide endpoint.
  Terrain is not resampled at impact; consistent native interpolation still needs the fresh integration check below.
  The height getter (`0x141e38b40`) compares +0x290 with 0x7fffffff first; that sentinel selects terrain sampling
  and ignores +0x2b4. Current flights use a fixed height, including the bare offset without a height grid.
  Every other marker immediately returns the float at +0x2b4; sending a non-sentinel marker with a zero float
  would snap the effect to world z zero.
  Live contact probes read zero native movement duration at both the monster and wall impacts.
  Separate raw 0x1b7 probes preserved marker/float pairs (-8, -62.5), (8, 62.5) and the terrain sentinel,
  with native movement duration zero in each case.
  These raw probes establish copy/stop semantics, independently of the marker/world-z relation in the
  creation blob. The moving-target and raw-stop live checks preceded the bow packet/height update; the merged
  bow/collision path needs a fresh live integration check. Broader surface-height accuracy remains open (#182).
  Impact damage is committed under the send gate and a short monster lock, rechecking connection/area/pause and
  target life. Packet writes and hit notifications await outside the monster lock. A transfer invalidates flights
  even after its pending ticket is consumed and removes outstanding projectile/impact objects before 0x2b4;
  a failed transfer permits new flights without reviving old ones or leaving their visuals behind.
  Cast release, flight and the explosion's 1.5-second lifetime use game time and wait through pause.
  Terminal model swaps and removals recheck pause inside the send gate and retry after resume;
  a transfer cancels the retry and takes ownership of visual cleanup.
  Live pause held the projectile at (289, 220) for 1.2 seconds, with no removal until the game resumed.
  Local validation captures: `logs/projectile-collision-live.json` and `logs/projectile-fixed-height-live.json`.
  These remain estimates: monster positions are integer `PlayerWalk` samples, movement between samples is a
  straight chord, the radius is shared across monsters, and the client has its own cell stepping/network delay.
  Static wall checks use a captured two-dimensional grid, not object/doodad colliders or three-dimensional geometry.
  Sharp turns between samples or long scheduling stalls can still differ from the client. This is not an official
  collision/tick-rate implementation; explosion area damage, pierce/chains and object-owned colliders are unchanged.
- **Walls (live 2026-10-18).** The client's walkability provider (walk-map hook `0x1410e00bd`) returns a second grid
  of the same size at +0x20/+0x28: what stops projectiles. 0 blocks, 1..5 (a distance gradient like the walk map's) lets
  them through. On The Coast seed 1 every walkable cell is open in it, cliffs and rocks are 0 in both, and 1.44 M cells
  the walk map blocks (the sea) are open. `scripts/walkmaps` saves it as `<area>_seed<seed>.projectile.bin`
  (`ProjectileGrid`). Static routes use a supercover grid trace with exact rational boundary comparisons,
  including non-45-degree diagonal corner cells, clipped to
  an open cell before the first blocker; the moving-target sweep uses that same endpoint. Earlier live checks: the fireball
  explodes on cliffs and flies over the sea. Doodads and objects with their own colliders (not in the grid) do not stop
  it yet. Grids exist for Lioneye's Watch and The Coast seed 1.
- **Explosion (live 2026-10-18).** Projectiles.dat names the impact as an animation of the projectile's own .ao
  (Fireball: ImpactAnimationIds `fireball_explode` → `point_impact.pet`). No server message found yet plays an
  animation by name, so on a hit the server swaps the projectile's animated object instead: S→C 0x2bc to component 1
  (Animated, in the order Positioned, Animated, BaseEvents) with flags bit0 and the path
  `Metadata/Effects/Spells/fireball/explode_new2.ao`, whose default animation `animate` plays the `splode` particles
  and the End sound (reader `0x141e5b9e0`: bit0 path, bit1 a 0x2c-table index, bit2 `0x141e5f300` attachments; no
  bit3 there). Only Fireball gets this explosion; a bow arrow's impact is `none` (it sticks/disappears and its
  burning is the monster's debuff). The object is removed 1.5 s later. `Metadata/Effects/Effect` (Positioned, BaseEvents, Animated, LimitedLifespan) would be the
  cleaner carrier but is not known to be in the client's type register; an unknown type throws in `0x14218ddf0`.
- **Tilt.** `Metadata/Projectiles/Projectile.ot` gives the client's Render `tilt_to_target` and
  `maintain_tilt_after_movement` (type data +0x76, +0x77; parser `0x1415f1720`). Render (`0x1415f7500`) pitches the
  model by −`0x141e38f40`(Positioned, maintain): atan(dz / distance) of the current move, or, when not moving and
  maintained, the angle at Positioned +0x2a0 (f1 0x10 in the blob; the client set it to π/2 on our fireball). Traced live:
  the tilt is 0 during the flight, and the yaw (1.497 to the east, 4.617 to the west) follows the flight on screen.
- **Height.** Heights are absolute, in steps of 7.8125 world units. The client's terrain height of a cell is
  `0x141d88190`(terrain, int cell[2]): terrain +0x18 / +0x20 = size in tiles of 23 cells, +0x28 = 0x38-byte tile
  entries (tile data pointer, +0x36 rotation code, +0x30 i16 height offset), result = the tile's height at the
  tile-local cell (`0x141d80790`) + terrain +0x104 × the tile's offset; `0x141e38b40` interpolates four cells. With a
  height grid (`TerrainHeights`, data/walkability/<area>_seed<seed>.heights.bin, int16 per cell, −32768 = unknown) the
  Gateway uses terrain + the release point's height as the Positioned marker `m`: the releasing clip's contact
  keyframe (`ProjectilePresentation.LaunchHeight`, from `data/animation-contacts.json` "positions" and
  `data/monster-contacts.json`: the Ranger's attack1_bow at −127.5 world units = 16 steps, its attack1_wand −94 = 12,
  the Sand Spitter's spit −71.6 = 9), else `Game_PROJECTILE_HEIGHT` steps (default 5; it had been tuned as "the torso"
  on a fireball, and left the arrow trail at the hip, live 2026-10-29).
  Positioned f0 0x04 carries i32 `m` and f32 world z `-m * 7.8125`; 0x1ba carries the same marker `m`.
  Without a grid it uses the bare offset.
  The grid covers natural terrain, not doodads/platforms; the protocol carries no player z, so platforms and doodads
  need a server-side world/surface height model (issue #182).
- **Capturing heights from the client** (2026-10-18): direct dumps from Frida's thread crashed or hung the client
  (the terrain was still being built; the lookup runs with several terrain pointers). The read-only capture below
  (`capture-terrain-tiles.js` + `heights.py`, no calls into the client) works; an offline `.tdt` calculation is still
  possible from the same tile files.
- **Heights in the .tdt (decoded offline, 2026-10-18).** The binary parser is `0x1429fc500`. After the header (§6 of
  08-area-transitions.md) come a u16 flags word, a hull-plane count byte (0 here), then a u16 subtile count (w × h)
  and one record per subtile, row by row: u16 flags, u8, [3 bytes if the high flag byte has bit 1, version ≥ 13],
  then, unless flags bit 2 is set, a **byte map** (`0x1429fed00`): header byte b, kind = b & 7, n = (b >> 3) & 3 extra
  bytes, size = (b >> 5) | extra << (3 + 8k). Kind 0 = a constant (size is the value; 0 = all zero); kinds 1..4 = an
  LZ4 block of `size` bytes that expands to the 69 / 137 / 281 / 529-byte palette form `0x141d932d0` reads (2 / 4 / 16
  int8 palette entries + 1 / 2 / 4-bit indices, LSB first, or 529 raw int8). Unless flags bits 0 and 1 are both set,
  a u16 length and that many bytes follow (a second per-cell map). Check: `beachencampment_v01_01.tdt` (15 × 18
  subtiles) placed at cell (69, 0) with the transposing code reproduces the Lioneye's Watch capture exactly (142 830
  cells, 0 differences, height offset 0).
- **Placed tiles of generated areas (live 2026-10-18).** `0x142047a50` loops over the finished terrain grid
  (arg0 +0x28: the 0x38-byte entries `0x141d88190` reads; entry +0 = subtile record whose heights vector is at +0/+8,
  +0x30 i16 height offset, +0x36 code; terrain +0x104 = multiplier, 1 in both areas). The read-only Frida hook
  `scripts/re/frida/capture-terrain-tiles.js` dumps them on entry (no calls into the client; the client stayed up);
  `scripts/walkmaps/heights.py` applies the client's lookup (code tables `0x142faa4d8`, `0x142fc2028`). The town
  capture reproduces the known grid exactly; The Coast seed 1 is 1725 × 1725, −37..90.
- **Sign.** World z points down, but 0x1ba's signed height marker points up: `marker = -z / 7.8125`.
  `ProjectileObject.Height` takes world-z steps and writes the opposite marker plus float world z.
  The move endpoint takes that encoded marker, not the API argument: marker +5 means world z -39.0625.
  Static 3.29.3c evidence: `0x141e37c61` passes the current marker and `0x141e37c5a` the packet endpoint marker
  into the 3D stepper `0x141e50880`; `0x141e37c9b..0x141e37cab` converts the packet marker to float, multiplies
  by 7.8125 (`0x1436ae4b0`) and flips its sign (`0x1436be400`) before render interpolation `0x141e50c10`.
  Using the opposite marker made a creation at -39.0625 glide toward +39.0625 before the stop reset its height.
  A raw same-path A/B probe showed marker -5 drifting toward positive z, while overriding the endpoint to +5
  returned it toward -39.0625.
  Corrected normal launches then retained marker 5/world z -39.0625 at creation, after the glide started,
  during a paused mid-flight sample and at moving-monster and wall contact stops.
  The same run verified a moving-away miss, a later-entry hit, pause/resume and zero native glide step after contact.
- **Flight (live 2026-10-18).** S→C 0x1ba's float is the move's **duration in seconds**, not a speed: the handler
  passes distance / it as the speed, and the step walker sets Positioned +0x23c = that speed and +0x240 = the time per
  cell step (duration / the path's longest axis), advancing +0x244 by the frame time (`0x141e35a50`). Sending the
  speed (95.7) made each step take ~1 s, so the fireball crawled (~10 world units/s, sampled with Frida); sending
  distance / speed it flies at ~1000 units/s. The fireball now starts `Game_PROJECTILE_AHEAD` cells (1.5) in front of
  the caster and flies on to its range (clamped to the area), stopped by the first
  monster or wall contact described above. `/mob_move` and `Game_MOVE_MODE=move` still pass a speed in that field.
- **Ordinary bow attacks (#203).** Ground and object uses share `LaunchOrdinaryRanged`:
  the action is confirmed, then the game clock waits for `attack1_bow` contact without the melee walk-in offset.
  The shot leaves from that keyframe's position (`OrdinaryRangedContact`, `ContactPoint`): the Ranger's bow
  59.8 units (5.5 cells) in front of the body along the aim, never past half way to it, at 127.5 units (16 steps) up;
  a wand bolt from the ACT-selected clip's tip (attack1_wand: 82 units ahead, 94 up). Without rig data for the class
  or weapon the old 1.5 cells ahead at `Game_PROJECTILE_HEIGHT` remain. The positions come from the rig .amd events
  (plus the .ao chain's event lists; the Ranger's parent DexNoWind.ao adds only trail and timing events), extracted
  by `scripts/re/anim_contacts.py` (manifest `animation-contacts` v3).
  The original action, life and area epoch must still be valid at creation. An already-paused use is rejected before
  changing action, walk or attack pacing; an accepted echo/creation queued behind a later pause waits for resume.
  Ground confirmation runs outside serial input dispatch, so resume and a cancelling move remain processable.
  After creation, later actions and player death do not cancel flight; pause freezes it and transfer/disconnect
  invalidate it. The clicked monster is an aim: another monster can intercept, and walls or a moved-away target
  can prevent damage. The object-use path returns before the old melee contact hit, so it cannot double-hit.
  Current player position, weapon/raw damage, added damage, player-first default-skill conversion, accuracy,
  attack crit chance/multiplier, impale chance and projectile speed are sampled after the contact wait, before
  enqueueing creation. Aim remains the original aim. This is the selected release snapshot policy; official-server
  snapshot equivalence has not been established.
  At the actual send gate, one game-time sample drives the target observation and swept contact test. Target
  evasion is checked there; on a hit, the direct packet and critical state are rolled, live impales trigger separately,
  and a new instance may store the actual pre-mitigation physical roll. Life is committed with the arrow's stop
  packet. Paused or obsolete queued samples consume no accuracy randomness or target state. Impale instances
  survive a killing hit until expiry/removal. Current damage excludes melee-only increases on bows and preserves
  separate penetration/local-source inputs; see the later issue #75 corrections in [20-damage.md](20-damage.md).
  Official snapshot, armour and entropy parity remain separate work.
  An evaded object is ignored for the rest of this straight flight, and a farther contact in the same sweep may
  hit. This is a bounded policy supported by the current community
  [Projectile](https://www.poewiki.net/wiki/Projectile) and [Avoidance](https://www.poewiki.net/wiki/Avoidance) pages;
  older mirrored descriptions disagree, and no primary GGG statement or official-server trace was found.
  Official evasion-continuation parity remains unverified. Null contact predicates preserve existing gem behavior.
  Ordinary arrows send ranged life/flinch/death notifications and, since 2026-10-29, a `0x1af` with flags 0x4201 (the
  main-hand bit included, as GGG's server sends it on bow hits) for the target's blood and particles; no Fireball
  explosion. The arrow object is created at the release point and its first move runs from there: the late lazy
  snapshot used to create it where the simulation already had it, one to ten cells past the bow (live 2026-10-29,
  "arrows do not come out of my body"). After an enemy or wall contact the stopped arrow stays one second
  (`OrdinaryRangedAttack.ArrowStuckSeconds`) before removal, as the arrow left in its target.
  Before-controls on 2026-10-25 showed object arrows created at bow-clip elapsed ~0.012 s and melee
  damage before flight impact, while a ground arrow crossed the same monster with no damage. On the combined
  runtime, actual right-click ground/object after-checks each caused one hit only at the native arrow stop:
  ground aim (363,224) hit at (296,221) for 13; object aim (300,220) hit at (296,220) for 6, without melee
  `0x1af 0x4201`. Creation was in `attack1_bow`, clip elapsed ~0.466/~0.448 rather than ~0.013;
  the expected clip contact
  is ~0.399, so frame/server scheduling delay remains visible and exact native timing equivalence is not claimed.
  A wall before the selected object stopped the arrow at (318,276) without damage; previously the selected
  monster still took damage. A nearer interceptor took one 7-damage hit while the selected target was untouched.
  A target ordered off-path after release was missed and the arrow continued to the wall. A framed Move before
  release cancelled creation/damage; after release it left the old arrow alive to deal one 13-damage hit.
  During flight pause, 35 native samples stayed at (286,220); that shot later missed and continued to the wall.
  A release paused before contact created nothing while paused, then created ~1.03 s after resume and hit once
  for 11. Paused raw ground/object requests were ignored and resume remained processable.
  A shot with 100 added cold captured at release still dealt 112 after those raw stats were cleared in flight:
  one killing hit and one 4-XP award. Loot was not measured. Live accuracy was not forced to 100%; at that source
  revision `/set_stat accuracy_rating` did not refresh `conn.Pools.Accuracy` used by ordinary combat.
  The issue #75 source correction above now rebuilds that pool, with command tests; this old native run does not
  establish the corrected behavior.
  Combined-only Frostblink checks: actual right-click then actual Q after release preserved one 13-damage hit.
  Actual right-click then a timed framed `0x190` before release moved the native player to (312,221); the arrow
  was created at (313,221) with the original aim (363,224), ending at the wall. This verifies local composition,
  not standalone Frostblink support or official-server mechanics. Combined-only hit-recovery controls showed
  native TakeHit (clip 163, 0.429 s) cancelling the pending bow without creating its arrow; input during recovery
  was denied and a fresh retry after expiry released. An arrow created before recovery still stopped/removed
  under its original id despite action cancellation. These recovery/Frostblink features are separate contributions.
  Evidence: integration-checkout `logs/ordinary-bow-after-{ground,object,wall-object,interceptor-object,
  moving-away-object,prerelease-cancel,released-move-hit,flight-pause,release-pause,paused-dispatch,
  release-snapshot-kill,released-native-frostblink,pending-bow-framed-frostblink}.json`.
  Recovery evidence: `logs/ordinary-bow-hit-recovery-{bow,flight}.json` in the same checkout.
  Automated sweep, release snapshot, actual send-gate lifecycle and paused-input dispatch checks also pass.
  Surface/platform height, supports, pierce, fork and chain are outside this change.
- **Ordinary wand attacks.** Ground and object default attacks use the shared ordinary ranged pipeline
  (`OrdinaryRangedAttack`, `OrdinaryRangedShot`, `Modules/Core/Game/Projectile/RangedAttacks.cs`).
  Wands create `Metadata/Projectiles/WandProjectile` (Projectiles row 62, speed 3260 world units/second) at the
  contact fraction of the actual ACT-selected main-hand attack clip, scaled to the native attack duration.
  Ranged release never takes the melee walk-in offset, and an object attack no longer also deals direct melee damage.
  The release snapshot and actual first swept collision determine accuracy and weapon damage, preserving bow behavior.
  At a collision the bolt stops, receives Animated kind-zero clip 0 (`impact`), remains for 500 ms of game time,
  then is removed; the native clip owns WandTrailImpact sound and wand_impact particles.
  `anim_contacts.py` reads all seven `Characters.ACTFile` assets and their AO/AMD rigs into
  `data/animation-contacts.json`; extraction manifest version 2 regenerates this expanded output automatically.
  The `defaultWand` pools preserve ACT order and resolve nested `WandShield`/`WandWand` Melee overrides or inheritance.
  Templar's dual-wand main hand inherits `attack1_wand`; its `attack1_wand_wand_right` assignment is OffMelee.
  Current ordinary main-hand pools are unconditional group-zero, weight-one entries with no exclusion.
  Aliases, modifiers or conditions in these pools fail extraction instead of guessing eligibility.
  The Witch's single-wand pool is attack1/2/3/4 with contacts 300/233/200/366 ms, each in a 600 ms rig clip.
  `AnimationContacts.TryDefaultWandContact` freezes the selected stance and contact from the accepted input sequence.
  Missing old metadata uses the existing contact fallback with an explicit approximation warning.
  Native action start `0x141e951cb..0x141e951d2` copies action `+0x11a` to Actor seed `+0x21c`.
  Request builder `0x141ba5b94..0x141ba5ba5` zero-extends that u16 sequence and adds action `+0x2d0`, wrapping as u32.
  The latter is intrinsic `attack_repeat_count` (stat 0x4eb), set by Melee constructor `0x141b71600` and decremented
  at completion `0x1419e6370`; it is zero for this ordinary attack, rather than a counter of held-button attacks.
  Fresh held-input actions receive a new sequence (`0x141e93c70`); repeated packets need no invented seed offset.
  Seed 0xffff is the zero-extended 65535.
  Duration selector `0x141e9fa80` uses the request seed, or Actor seed when the request seed is zero.
  Initializer `0x140e0a760`, next-word function `0x1404855a0` and bounded draw `0x140485560` implement the native RNG.
  `AnimationVariantSelector` mirrors its literal uint32 operations, including the right-shift state transition,
  eight warm-up steps and rejection sampling; this differs from the usual published TinyMT32 transition.
  Selection walks eligible entries in ACT order, accumulating weight and replacing the choice when the bounded draw
  is less than the current entry's weight; bound one returns zero without advancing the RNG.
  Sixteen actual ground RMB inputs, sequences 4097 through 4112, matched the native selected clip in every case,
  covering Witch rig clips 31/36/39/42 and all four contact times.
  At projectile creation, native clip elapsed time exceeded the selected contact by 6.1 to 31.4 ms in 15 samples;
  the first cold sample was 55.6 ms late, so deterministic clip selection does not imply zero scheduling latency.
  An actual object-targeted RMB input, sequence 4113, selected clip 39 in both client and server.
  Evidence: `artifacts/wand-ai-validation/wand-native-summary.json`, `wand-after-ground-*.json`
  and `wand-after-object.json` in that directory.
  Full off-hand selection/timing/damage and nonzero intrinsic attack repeats remain outside this main-hand model.
  Automated release, collision, cancellation, packet-order and paused/invalidated impact-tail checks accompany native
  verification in `artifacts/combat-validation/`. A real RMB default wand attack created type `0x8648b085`, hit
  a normal Drowned for 9, played native clip 0 with a 500 ms length, and removed the object 514 ms after impact.
  These observations establish projectile and impact behavior; the later captures above verify variant selection.
- **Rows the name rules miss** (`SkillCatalog.ProjectileFallbacks`): Tornado Shot fires `TornadoShotArrow`, Split
  Arrow `SplitArrowDefault`, Kinetic Bolt `ZigZagWandProjectile` and Ice Shot `IceArrow`; before, every use was
  refused and the server walked on while the client stopped.
- **Ice Shot**: the cone originates at the struck actor and excludes it. Penetration creates two cones perpendicular to
  the incoming arrow. The 3.29.3c impact handlers at `0x1414ffdd0` and `0x141332e40` select art by angle modifier and scale
  it by radius. The server estimates the base damage angle at 90 degrees before applying the gem's angle modifier.
- **Lightning Arrow**: each hit calls secondary strikes on up to 3 nearby enemies within 18 cells (`ContactTargets`,
  `lightning_arrow_maximum_number_of_extra_targets`), scaled by area of effect.
- **Lightning Arrow of Electrocution**: a completed enemy hit attaches an arrow. Its additional strikes use the
  original flight's attack inputs and the target's current state. The gem's attachment cap is shared per enemy.
- **Rolling Magma**: its base radius 14 and the 16 cells between impacts are estimates, not read from the client; its
  slower bounces (375 ms each) make a bounce's hits land about 0.1 s early.
- **Tornado Shot's secondaries**: each primary arrow pierces its contacts and emits three `TornadoShotSecondaryArrow`
  flights at its endpoint, spaced around the client's terminal RNG ray
  ([geometry](../re/projectiles/tornado-geometry.md)). The client predicts the primary and secondary arrows itself, so
  the server hides both and only simulates damage; one secondary per set can hit an enemy, and the children keep
  support Pierce/Fork/Chain. Their range uses the client's 0.3 s secondary action lifetime, so projectile speed scales
  it, and Point Blank / Far Shot distance includes the primary leg.
- **Bow arrow counts**: `number_of_additional_arrows` and
  `number_of_additional_arrows_while_main_hand_accuracy_is_3000_or_more` add primary arrows on top of the generic
  projectile additions, only for a real bow (not wand, spell or melee projectiles); the selected-skill panel publishes
  the arrow total.
- **Kinetic Bolt** (`KineticBoltLegs.cs`): `virtual_projectiles_cannot_fork = 1` turns forks into zig-zags, and the
  record carries `kinetic_bolt_number_of_zig_zags`. A primary bolt travels 15 cells, then alternates ±45 deg (10 cells)
  and ±90 deg (20 cells) at a leg's end, a non-evaded hit or a wall, without spending Pierce/Chain/Return, emitting
  `ZigZagSecondaryWandProjectile` with shared hit history (`HidePredictedVisual = true` when the client predicts it);
  the remaining Pierce/Chain/Return resume afterwards.
- **Attack and projectile speed.** Gem attacks use the supported attack speed (gem and support stats plus the GEPL
  inherent multiplier) for both admission and the swing interval, not `SkillAttackSeconds`. Projectile speed adds the
  player's `projectile_speed_+%` to the skill's `base_projectile_speed_+%`; the final speed is rounded to an integer
  before the flight duration.
- **Still wrong.** Without a surface-height model the projectile uses the captured terrain height; on a platform or
  doodad (which the terrain grid does not include) it spawns below the player (issue #182). The direction floats of
  Positioned's f1 0x04 block are not used; sending (dx, dy, 0, 0) put the fireball under the ground, so the Gateway no
  longer sends them.

## 10a. Weapon restrictions: why a skill is greyed out

The client decides itself whether a skill can be used (the skill bar's "[Skill can't be used]", ClientStrings 844
`SkillPopupSkillUnusable`): `FUN_141eee810(skill, mainType, offType)` sets the skill's +0xb0 (usable) / +0xb1, and
`FUN_141eeec70` checks a hand's type against the ActiveSkills `WeaponRestriction_ItemClassesKeys` (setting +0xb2 main
hand / +0xb3 off hand fits; neither → unusable). The types live in the ActiveSkillManager at +0x14c / +0x150, set
through its vtable +8 (`FUN_14219fb70`) from `FUN_141e9da30`, which reads them from the player's Inventories component
(`FUN_141e22970(inventories, 0 / 1)`: the slot's record's first field). A type is the item's **ItemClasses row + 1**
(`FUN_1423bf520`; `FUN_1424b1740` goes back): Two Hand Axe (row 16) = 17, no weapon = Unarmed 37, 0x68 = nothing.
That first field is the equipment record's first u8 (13-items.md "What the model wears"), which the Gateway sent as 1
for every item: every skill with a weapon restriction was greyed out (Ground Slam with a two-handed axe, live
2026-10-23, found with a Frida trace of `FUN_14219fb70`). The Gateway now sends ClassRow + 1 (`VisibleItem.Type`).

A worn weapon whose requirements are not met (`InactiveItems`) is not in the hands: `Looks` sends its main- or off-hand
slot empty, as an unequipped hand, so the model does not draw it, the client greys out every skill whose restriction
needs it (a bow for Burning Arrow) and the default attack stays on the bar and punches; the server's own weapon profile
and default attack already treated it as unarmed. `SendEquipment` recomputes qualification before building the model,
and `SendSkills` re-sends the model (`SendModelIfHandsChanged`, keyed by the hand slots last sent) when a level, a
passive or another item changes which weapons qualify. Because the client still sends a use of a greyed skill,
`GemDisabled` / `GemSkillInstanceDisabled` refuse it through `WeaponRestricted`: `SkillCatalog.WeaponRestrictions`
(the effect's ActiveSkills `WeaponRestriction_ItemClassesKeys`) against the active hands' ItemClasses rows, an empty or
inactive main hand counting as Unarmed (row 36), either hand fitting. Automated coverage only; awaiting a native check.
Varunastra also fits any listed one-hand melee class (here and for support restrictions); its ItemClasses row and
native weapon type stay a sword ([20](20-damage.md) §2b). Support resolution still reads only the main hand.

The rest of `FUN_141eee810` (Frida 2026-11-01, `scripts/re/frida/trace-skill-usable.js` and
`trace-skill-usable-stats.js`), with ebp the main and esi the off hand's type, every test reading the skill's stats:
+0xb0 starts at 1 and is cleared by `skill_number_of_triggers` over 1, `skill_disabled_by_stat`, an Attack (type 1)
with `disable_skill_if_melee_attack` (unless the main hand is 14 or 9) or `disable_skill_if_weapon_not_bow`,
RequiresShield (type 10) without an off-hand 0x1b, RequiresStaff (0x86) without a main-hand 0xf or 0x3a, and
RequiresOffHandNotWeapon (0x6a). DualWieldOnly (4) needs both hands fitting and, with DualWieldRequiresDifferentTypes
(0x77), different types (Varunastra's stats 0x1066/0x1067 excepted). Then neither hand fitting clears it, and so does
**`is_dual_wielding` (0xf6) with the main hand not fitting**, unless the off hand is 0x68, 0x1b or 0x15 and the main
hand fits. Shield Charge's only class is Shield, so the main hand never fits it: with `is_dual_wielding` 1, which the
client held because the server never sent it (stats from the network run no calculators,
[13](13-items.md) "Client weapon-type stats"), it stayed greyed out beside a sceptre (live 2026-11-01). The Gateway now
sends `is_dual_wielding` with both hands' weapon types, and the skill is usable.

## 10b. Actor restriction: warcry skills disabled

`your_warcry_skills_are_disabled` is Stats row 5408, wire key 5409 in 3.29.3b.
Rampager, PassiveSkills graph node 49937, supplies value 1.
`SkillCatalog.IsWarcry` follows GrantedEffects.ActiveSkill and ActiveSkills.ActiveSkillTypes to the Warcry type.
The extracted ActiveSkillType row is 62; classification resolves its Id instead of hardcoding names or spell status.
Enduring Cry is a Warcry and is not a Spell in these tables.

`ActorSkillDisabled` reads the actual caster through `CharacterPlayerStats`, before any skill stat overlay.
Passive and active equipment sources use the existing raw stat assembly; a raw dev value replaces their total.
Any signed nonzero value disables new warcry uses.
Explicit zero or source removal restores admission on the same connection without rebuilding resource pools.
The restriction leaves the Actor skill list and ordinary attacks, spells and auras available.
The caster stat builder does not call `GemDisabled` or build `PlayerSkills`, avoiding recursive admission checks.

`GemDisabled` shares the restriction with ground 0x25 and the `CastGemSkill` backstop.
`TryBeginCooldownUse` also checks it before creating or spending cooldown state or invoking action side effects.
This covers monster/self object 0x24 and eligible instant paths before a new action echo, cost or effect.
Instant aliases retain their existing supported subset; this does not add instant warcry executors.

The existing `CastGemSkill` check remains the cast admission boundary.
A queued action echo can pass preflight and then fail that check before payment.
After cast admission, a source change behind a queued paid mana packet does not add a late cancellation or refund.
An accepted warcry schedules its non-cancellable release in `UseWarcry` (the taunt, §12; Enduring Cry's charges, §15).
Later source or action changes do not cancel that release.
Enduring Cry remains partial: this change adds no healing engine or other warcry mechanics.

Automated coverage checks parsed 0x24/0x25 requests, payment, cooldown retry, source precedence and queued sends.
It also checks unsupported instant aliases and admitted instant Righteous Fire with the restriction present.
Seven native checks used a fresh unascended Witch, the real level-one gems and five normal nearby enemies.
Ground and self/object requests with positive or negative flags emitted no new action or cry effect and spent no Mana.
Clearing the source admitted a 13-Mana Enduring Cry, granting one actual native Endurance Charge from five power.
Reapplying the flag after payment did not cancel that accepted release; an ordinary Fireball still dealt 200 damage.
A refused request after the original eight-second cooldown spent no use; clearing the source allowed a paid retry.
The retry granted a second charge; an explicit warcry speed input kept it clear of the first charge's expiry.
Relog cleared the transient developer flag.
These controls verify the shared restriction, not Rampager allocation or complete Enduring Cry behavior.
Future composition with outgoing Spell or incoming armour changes must retain this caster-only admission check.

## 10c. Actor restriction: own aura skills disabled (#304)

Static inspection of the pinned 3.29.3b client establishes these virtuals (wire keys, not JSON row indices):

- `your_auras_are_disabled` (11075) is `base_your_auras_are_disabled` (21148) OR
  `keystone_herald_of_doom` (11881), with either signed nonzero input counting as true.
  Registration `0x1400dd410` selects callback `0x1428a0fe0`.
  Rampager node 49937 supplies 21148; its spell, warcry, scale and Rampage effects are independent.
- `skill_is_aura_skill` (15801), callback `0x1428d62e0`, is `base_skill_is_aura_skill` (3004) OR
  (`curse_apply_as_aura` (2730) AND `skill_is_curse` (2532)).
  Registration is `0x1400e5030`.
  `skill_disabled_by_stat` (15798), callback `0x1428d6330`, tests 15801 and then caster 11075 in its aura branch.
  Registration is `0x1400e5090`; other branches remain independent restrictions.

Classification follows GrantedEffects.ActiveSkill to ActiveSkills.ActiveSkillTypes and ActiveSkillType.Id.
Aura type row 38 has FlagStat row 3003, giving wire key 3004.
All 17 supported ordinary self auras are typed Aura, as are Pride (the enemy aura) and Flesh and Stone,
Vaal Haste and banners.
Reservation alone is insufficient: Heralds, Arctic Armour, Tempest Shield, Petrified Blood and Blood and Sand
are not Aura.
RF is not Aura even though one of its buffs is named `righteous_fire_aura`.
Neither BuffDefinitions.IsSkillBuff nor a buff's name or duration identifies an aura.
Accepted linked Blasphemy adds Aura and supplies 2730 to an AppliesCurse skill (flag 2532).
The metadata and native skill flags are published without adding a curse-aura executor.
Admission, preflight, cast and acknowledgement checks carry the actual skill ID and its accepted supports.
Two copies of Enfeeble can classify differently: the linked copy is an aura; an unlinked copy is not.
Remembered restoration checks the candidate gem's own requirements rather than another copy of the same effect.

The Gateway resolves the restriction from current caster passive/equipment sources before any skill overlay.
Developer values replace each complete raw input; an explicit final 11075 replacement also wins, including zero.
Actor 11075 and skill 3004/15801 are published coherently; an own-aura restriction sets skill 15798 to 1.
Publication preserves an independently supplied 15798 reason and never clears all skill flags.
Ground, object/self, eligible instant-object and the shared pre-cost/cooldown gate reuse the warcry admission seams.
The locked activation boundary rechecks the restriction; the unsupported instant-ground aura alias stays unsupported.
The skills and bindings stay granted while their uses are prohibited.
Ordinary ground/self/object acknowledgement gates recheck the current own-aura restriction under the state lock
before committing native use or cooldown publication; a refused acknowledgement cannot continue into a cast.
The original action/connection ownership predicates and independent accepted Warcry/RF behavior remain in force.

**LocalExile lifecycle policy:** a temporary restriction suspends active self-owned auras
and retains ActiveAuras intent.
Both source and received buff instances end once, reservation and bonuses cease, and current mana gains no refill.
Lifting the restriction restores available remembered ordinary self auras once, using fresh instances and a mana clamp.
Restoration is not a manual activation and does not recheck transient cast affordability.
Death still clears saved intent, including while runtime effects are suspended.
The inspected native admission virtuals do not prove this official-server lifecycle or automatic restoration policy.

Pool/raw-stat reads detach restricted self auras without recursing through CharacterPlayerStats or aura restoration.
At the send gate, reconciliation precedes player, Actor, mana and initial object snapshots.
Rage and Fortification full snapshots share this batch; unchanged Rage still publishes pending aura changes.
Presentation diffs against the instances actually sent on this connection, so queued adds cannot resurrect old buffs.
Loading may restore runtime intent before a player object exists; dirty/presented state remains pending until creation.
Initial 0x2bb contains reconciled stats/pools, then entry replays each pair once on that object.
Closed/leaving connections cannot restore or publish aura pairs.
RF, flasks, Fortification, other temporary effects and foreign received buff instances are outside this owned list.

Metadata, real-dispatch, source, decrypted loopback, creation-ordering and queued/lifecycle regressions are automated.
Fifteen native controls on source `01e458d` used a fresh unascended Witch and level-one Clarity, Haste and Fireball.
Actual Buffs vectors contained both owned instances for each active aura.
At 700 maximum Mana, Clarity reserved 34 and Clarity plus Haste reserved 384; their regeneration/movement bonuses rose.
The positive restriction removed both pairs, bonuses and reservation, retaining 316 current Mana without a refill.
Ground, self/object and instant-object retries started no action; ordinary Fireball still dealt 200 actual damage.
The installed Fortification buff and count remained present.
Clearing the source restored fresh pairs once and clamped current Mana; repeated snapshots kept the same instances.
Signed negative inputs, the Herald input and explicit final zero/negative replacements passed independent controls.
Relog cleared the transient developer source and replayed the saved Haste pair in the combat area.
Its Mana reservation was sampled after a zero Strength-mana source rebuild, after observing the entry pair.
Death while suspended cleared intent, and resurrection did not restore a phantom aura.
Initial attempts exposed observer gaps for null-GEPL basic actions and creation-only Mana, not gameplay failures.
Evidence is in local `logs/phrecia-completion/own-aura304-20261027-111846` with exact artifact versions and hashes.
Native grey-icon prediction, persistent restricting equipment and another client's party effects remain unverified.
11881 also drives Lone Messenger's single-Herald limit, 50% more Herald buff effect, 100% more Herald hit damage
(combat and secondary panel, also reading 11067), 50% more Herald damage over time (11902), and 25% more Herald minion
damage (11903). Rampager, Phrecia admission, and remaining Vaal systems remain tracked separately.
A foreign-source packet non-removal control establishes no party aura executor or gameplay behavior.

## 10d. Strike skills: spirit strikes and the previous location

A Strike is an ActiveSkills row typed `MeleeSingleTarget` (`SkillCatalog.IsStrike`).
The default attack (`Melee`) is one.
The client picks a Strike's extra targets itself when its melee action starts (`0x141c9eb00` → `0x141c9d7c0`) and
draws their hits.
The server makes the same choice as the swing starts (`StrikeExtrasLocked`, `StrikeTargets.cs`), so its damage lands
on the monsters the client strikes.

- Spirit strikes: the count is the client's `virtual_number_of_spirit_strikes` (`0x1428b7e90`).
  It is 0 with `no_spirit_strikes`, for a non-melee attack, a non-Strike or a Vaal skill, else
  `melee_attack_number_of_spirit_strikes`.
  The scan radius is (100 + `extra_target_targeting_distance_+%`) / 100 × 30 cells in f32, truncated: 30, or 45 with
  Ancestral Reach.
  A candidate is a living hostile monster within that radius plus its own size of the player's cell, more than
  9.95 cells away (squared distance over 99), and not the action's target.
  The list holds at most 20 (`0x141ca69c0`).
  The client sorts it by object id (`0x141a32ac0`) and shuffles it front to back with TinyMT32 `init_by_array`, seeded
  with the action's sequence and the player's object id (`0x1413ce240`; one uniform draw per place, `0x140485560`).
  The first N are struck.
- Previous location: `melee_strike_skill_number_of_previous_locations_to_strike` (`0x14289ced0`) needs a melee main
  hand, a Strike and `melee_strike_skill_strike_previous_location`.
  The client keeps each Strike skill's locations in the `skill_location_memory` buff (BuffDefinitions 1451, invisible,
  CancelOnDeath), which its melee action finds by skill id and the ActionTypes hash of the skill's bit-3 association.
  The buff's behaviour (`Id2` RecordSkillUseLocations, made by `0x141e0d520` → `0x142060950`) is a ring of 6 entries:
  u16 action sequence (action `+0x11a`), the player's cell and the target cell (i32 pairs; `0x80000000` is empty).
  At its creation it takes its first entry from the 0x1c1 message's u32 list (buff `+0x80`) without checking its
  length: sequence, player x, y, target x, y.
  It then records each use of the skill as it starts (`0x142060ba0`: the action's skill and ActionTypes hash match
  the buff's; the target object's cell, else the aimed cell).
  The melee action walks back from the current use's entry and strikes the earlier ones' target cells.
  A location is skipped while the player stands within 5 cells of where it stood then (squared distance under 25,
  `0x141ca9940`).
  The server keeps the last player cell and hit centre per skill (`StrikeTargets.Memory`) and clears them at death.
  At a skill's first use with the stat it sends the buff (S→C 0x1c1 on the player, with the source skill, its
  active-skill hash and that use as the first entry).
- Static Strike of Gathering Lightning uses `StaticStrikeNew` with `skill_behaviour_variation` 1. The contact at
  `0x141b16580` searches from the struck enemy for the first beam target, 35 cells away at most
  (`0x141b16ad0`). The beam continuation search reaches 50 cells (`0x141c7eb20`). Both ranges scale with
  chaining range. BuffDefinitions row 2687 carries the count in 0x1c1 bit 2. It has no inline recovery values.
  The beam limit reads `virtual_number_of_chains_for_beams` from the skill record (`0x14193ef80`).
- Hits: a gem Strike (`AreaSkillHit`) adds the spirit strike targets to its sweep, and for the previous location every
  living hostile monster within the skill's radius of the old centre.
  Frost Blades and Lightning Strike use the same target selection at their scheduled melee contact. The client's
  extra strike has a start cell eight cells behind its chosen enemy (`0x141c9d7c0`, per-axis rounding). Lightning
  Strike resolves the main and extra contacts and their projectile actions in `0x1413f2ac0` via `0x141c95340`.
  Each Frost Blades contact emits its ice blades from the struck enemy. The extra-location action uses the stored
  start and aim (`0x141ca9940`). Molten Strike also takes spirit targets and the previous location into its melee
  contact and launches its balls from the struck enemies. Other projectile Strikes still need their own checks.
  The default attack (`Attack`) hits each spirit strike target after its own target, then the living hostile monster
  nearest the old centre within the weapon's reach.
  Every extra hit rolls accuracy, block, crit and on-hit effects as the main one does.
  The melee sweep grants at most one Fortification and one Rage gain. Each monster takes at most one melee hit
  in the sweep. A projectile volley excludes the target of its own originating strike on the outbound leg.

Not mirrored: the client's line-of-sight test (`0x141d8a7f0`), which 20 candidates it keeps when more qualify (the
server keeps the 20 lowest ids), and the unarmed term (`unarmed_attack_number_of_spirit_strikes`).
Unverified: the client's strike at the previous location (a live check).
The previous-location target rules (the radius for gem Strikes, the nearest monster for the default attack) and the
one-hit-per-monster limit are the server's own and unverified.

## 10e. Passive skills' buffs and auras

One table serves every class (`PassiveBuffAuras.cs`). A passive's `PassiveSkillBuffs` (in Ruthless `BuffsHardmode`,
only for a row with `HasHardmodeAlternate`, as `PassiveTree` reads the stats) lists BuffTemplates rows.
A template names its BuffDefinitions row (`BuffDefinitionsKey`), the values of that row's `GrantedStats` in order
(`Buff_StatValues`; Stats row + 1 is the key; a template whose counts differ is left out), its `AuraRadius` in cells
(0: a buff on the player himself) and whom it affects (`__col4`: 1 self, 2 allies, 3 enemies).
Column 4 holds 3 on every enemy debuff aura (Born under Fire, Overwhelm, Augury of Penitence, the Occultist's, Saboteur's
blind), `[1, 2]` on the ally ones; that reading comes from comparing the rows, not from the client code.
Only templates whose stats have a consumer are applied, through three views:

- **Enemy auras** (`EnemyAurasFor`, `Game.EnemyAuraActs`): a module's own (`PassiveBuffAuras.Apply`: the Phrecia
  module's 672, Augury of Penitence 2551, `elemental_damage_taken_+%`, and its hit conversion, Born under Fire: 674,
  BuffDefinitions 2552, 60 cells, `base_physical_damage_%_to_convert_to_fire` 50), `SaboteurBlind` (below) and
  Overwhelm (`SlayerCritMultiplier`, 1343: -30 to a monster's crits on the player, `EnemyAuraStatLocked`).
  The others, such as the Occultist's resistances and Kaom's Binding's
  `base_from_enemy_physical_damage_%_to_convert_to_fire`, wait for consumers: their buff would show an effect that
  does not happen. The player tick shows them on monsters (`TickPassiveAuras` → `EnemyDebuffsTick`, §12 "The
  player's debuffs on monsters"). The stats act on the monster's hits at contact, by the radius at that moment:
  `MonsterSwing` converts the rolled hit and the ailment base with the auras' conversion stats
  (`EnemyAuraConversionLocked`, `DamageStats.Conversion`), and the elemental damage taken joins the monster's
  increased damage taken ([20](20-damage.md) §4).
- **Player-and-ally auras** (`AllyAurasFor`, targets `[1, 2]`): Elemental Valiance's and Unwavering Crusade's relic
  trigger (546, `GuardianAlliesSpawnRelicsForYouOnKill`; §12, Passive-granted skills).
- **Self buffs** (`SelfBuffsFor`, radius 0): a module's own (`PassiveBuffAuras.Apply`: the phreciaascendancies mod's 671 →
  Torment Touched 2550); §12, Passive self buffs.

## 10f. Skills that passives grant or trigger

One table serves every class (`PassiveGrantedSkills.cs`): the granted self auras (§12), Summon Elemental Relic, the
Spirit chieftains and Abberath's Fury's footsteps (§12, Passive-granted skills) read it.
A passive's `GrantedEffectsPerLevel` (`GrantedEffectsPerLevelHardmode` in Ruthless) names the skill it grants and its
level (`PassiveGrantedSkills.cs`).
A triggered one names its trigger twice: a `has_trigger_on_*` stat on the node and the same `trigger_on_*` flag in its
GrantedEffectStatSetsPerLevel row's AdditionalFlags; the server reads the node's stat (`TriggeredGrantsLocked`).
Ancestral Commander's Spirit chieftain skills are the ones with a consumer so far (`SpiritChieftains.cs`): a Unique
monster's crit, Savage Hit or blocked hit triggers its option's skill, whose shared cooldown, Leadership buff and
fighting chieftain (section 10h) [Ancestral Commander](../game/ancestral-commander.md) describes.
A blocked crit counts as taken (the wiki's Blocking page: a block does not prevent the defender's when-hit effects).
Server monsters crit only with a forced `always_crit` mod, so the crit trigger waits for monster critical strikes.
Their summon's buff is the BuffTemplates row whose `StatsKey` (the stats that give its values) the skill's own stats
hold; each of the row's BuffDefinitions `StatsKeys` takes the matching value.
The server sends no skill record for them: they have no bar use, and the client shows only the buff.
The client's cooldown virtual for a skill record (`0x142824b50`, checked against the disassembly at `0x142824c34`)
returns no recovery when the record's stats hold `skill_cooldown_does_not_tick`, the per-skill form of the Leadership
buff's `ancestral_buff_cooldown_does_not_tick`.

## 10g. Totems

A totem skill's ActiveSkills row names its totem (`SkillTotemId`); SkillTotemVariations maps that id and a skin to a
MonsterVarieties row, and skin 0 is the default (Rejuvenation Totem: 4 → `Metadata/Monsters/Totems/LifeRegenTotem`).
A support-made totem (`SkillTotemId` 22) picks its id as the client's 0x141b0e3f0 does: Earthbreaker 20; a ballista 12
for a channelled skill, 18 for a projectile one and 19 for a rain; a spell totem 1, 2 or 3 by GrantedEffects
`Attribute`. `totem_art_variation` picks the skin, falling back to 0.
The totem base type (`Metadata/Monsters/Totems/Totem`) reads only components the monster blob writer already has.
Its .ot files make it immobile with `set_is_totem_object`, play `Emerge` as its basic action, block movement (not the
players': it is sent with the minion bit, [10](10-chat-and-commands.md) Team) and give
it `monster_inherent_damage_taken_+%_final` -80.

The server (`Totems.Rules.cs`) keeps the player's totems in `Player.Totems`, never in `Monsters`: area hits,
monster AI, loot, experience and the instance save read only `Monsters`, so none of them sees a totem.
- Placement: the gem's use pays its mana, then waits the GrantedEffects CastTime (0.6 s) over
  `1 + summon_totem_cast_speed_+% / 100` and the action speed (the wiki's Totem page: cast speed does not apply).
  If the use is still current and the player lives, the totem appears at the aimed cell, moved out of walls and
  monsters as a spawn is.
  The server registers the type (S→C 0x20, `<Id>@<level>`), creates a team-0 monster object (0x2bb) and enters it
  in the wake zone (0x1a9) in one gated send, so a later Life update never precedes it, then plays the Emerge basic
  action at once (0x1ab, 0x1ac): a totem has no Transitionable, so the monster rise's 0x2bc does not apply.
  The placement wait does not gate on the cast's action token: live 2026-11-09 it dropped six of seven placements whose
  mana was paid (the client walked 0.38 s after the cast). Source, cooldown, Vaal and channel checks still cancel it.
- Level and Life: the totem's level is the gem level's `PlayerLevelReq`, as PoB's totem level.
  Its base Life is the variety's minion Life at that level (MonsterTypes `IsPlayerMinion`, `LifeMultiplier` 120:
  24 at gem level 1), times `1 + totem_life_+% / 100`; the maximum goes on the object's stats when it differs.
- Duration: `base_totem_duration` with `totem_duration_+%` only (the wiki: skill effect duration does not apply).
- Limit: Character.ot's `base_number_of_totems_allowed` 1 plus `number_of_additional_totems_allowed`.
  A summon past it kills the oldest living totem first.
  The client computes the same limit itself (`FUN_1427b75c0` builds `number_of_totems_allowed` 0x3be) and refuses
  a totem skill below one (`FUN_141962e30`).
- Death: at Life 0, at the end of its duration, when replaced past the limit, or when the player dies (wiki Totem and
  Soul Mantle).
  The player tick sends its Life (0x1b1, 0 at death) and removes it (0x2bd) a second after.
  An area change starts a new connection without totems.
- Rejuvenation Totem: its aura (BuffDefinitions 172 `totem_aura_life_regen`, base radius 10 with aura and spell area)
  gives the owner and nearby allied players and minions the skill's `base_life_regeneration_rate_per_minute`,
  scaled by the caster's aura effect. Each recipient uses the strongest covering totem.
  The player gets buff 172 (0x1c1, source the player) while covered by the ordinary aura. The Vaal aura uses row 2201.
- Damage taken from the nearest totem: `damage_removed_from_your_nearest_totem_before_life_or_es_%` (Forest of
  Ancestors, Kaom's Leadership) moves that share of each part of a monster or `/hit` hit, after mitigation and before
  Ward, Energy Shield and Life, to the nearest living totem's Life, capped by its Life (PoB `reducePoolsByDamage`).
  The client never reads that stat, nor `base_presence_radius` (0x3ee0): both are server-side.

Projectile totems use a proxy Actor skill `0x4000` with `Parent = (PlayerId, sourceSkill)`.
Fireball's `SkillTotemId = 22` has no dedicated variation; generic intelligence/dexterity skins are
`SkillTotemVariations` keys 3/2, skin 0, varieties 2272/2273. The proxy carries the underlying skill's
GEPL/statset and clears placement flags; its own entity sends the action and owns/emits the projectile.
On 3.29.3c the proxy action alone does not draw Spark. Its Projectiles.dat flight clip on server-created objects displays the simulated sparks.
The same holds for every projectile a totem emits (Fireball checked live 2026-11-19): the server creates it with its rig's flight and impact clips.
The installed support statset supplies 8000 ms duration, -40% final cast speed and level-one -55% final damage.
Its `totem_support_gem_level` supplies the monster level. Only placement pays player costs. The actual caster inherits
owner offensive stats and type prohibitions. Ancestral Bond is `keystone_ancestral_bond` (key 5336), not
`spell_skills_deal_no_damage` (5341, Gruthkul's Pelt); only the former's owner-only restriction is bypassed by proxies.
The existing tick selects enemies and queues cancellable casts; source item/host removal, death, replacement, expiry,
transfer and module retirement stop pending releases.
Siege/Shrapnel Ballista's native `TotemSnipe`/`TotemShotgun` actions bypass the generic projectile lookup;
their projectile rows are `CrossbowSnipeProjectile`/`CrossbowShotgunProjectile`, with skins 2373/8203.
Ranged placement is 0.5 s since 3.28, despite older Totem references listing 0.35 s; `base_totem_range` is targeting range.
Unimplemented payloads, including Artillery's mortar sequence, are refused before action/cost admission.
Focused Ballista (`ranged_attack_totem_only_attacks_when_owner_attacks`, Stats row 14486, granted by
`SupportFocusedBallista`) gates when its totem fires, not what it fires at: each attack the owner has had admitted
(the default attack, or an attack gem, on a monster or the ground; not a triggered skill, a totem placement or a
refused use) arms the totem for one volley at the target an ordinary ballista picks, still no faster than its attack
time, and two attacks within one cooldown buy one volley. Death, revival and leaving the area clear the owner's count.
Enemy targeting of totems, placement range and the aura buff's totem source remain open.

Dedicated totem skills (ActiveSkillType `SummonsTotem`; `SkillTotemId` is on every row) carry the spell totems'
proxy `0x4000` plus their radius and `skill_is_non_pathing`; with the gem's own `is_totem` the client plays no action. Shockwave Totem is a `Nova`: it casts while a hostile is
within `base_totem_range` (80) and hits within its radius (24) of itself at the end of each cast, as the Arc totem's hit.
Devouring Totem eats the nearest corpse in range once a cast while the player misses Life or Mana; the corpse is the
totem's, not the player's. Decoy Totem (its taunt is the separate `totem_taunt_triggerable`), the ancestral melee
totems (`ancestor_totem_parent_activiation_range`, owner buffs) and Searing Bond are still refused before cost.

## 10h. Player minions that fight

The native Actor also has an ownership list, separate from model/team and count stats.
Actor update flag `0x0100` (`0x142199c20`) reads a u16 count followed by `(u32 object, u16 source, u16 MinionType)`.
A zero source removes the id; other entries append, so a changed entry needs removal before addition.
The native vector at Actor `+0x740` uses twelve-byte entries after widening MinionType.
`MinionType` rows 1/2/3/4 describe normal/magic/rare/ascended Dominance; 50/51 are ordinary/ascended Absolution.
`MinionType` row 78 is the Holy Armament. Its body's native `HolyStrikeMinionAttack` reads the main-hand weapon copy.
An official owned minion's create (`0x2bb`) has object flag `0x02` (it wakes itself, no `0x1a9` follows) and base data
entries owner `0x9cfcf040`, [corpse's object id `0x79c80077` when raised from one], self `0x3aac50b3`, each
`key, kind, 1, 1, u32` (kinds 0, 0, 1). Compared against the official creates, byte for byte, this layout is exact for
MinionType 7 (zombie, 18 of 18), 39 (Herald of Agony spiders, 44 of 44), 20, 34, 18 and 4; the server writes it for the
zombie, Herald of Agony, raging spirit, animated guardian and Vaal Domination families. It is not what the official
servers send for corpse-raised spectres (MinionType 0: owner, corpse, then key `0x6c5687de` kind 0 with a type 10 value,
and no self entry; not yet written), MinionType 19, owner-only objects (mines, traps, pets, MinionType 1) or mercenaries,
so those keep the plain create and the separate wake. Any raised corpse is removed (`0x2bd`) once, in the same frame,
unless it was created as a corpse.

`ItemisedCorpse` maps the inventory base to its body. The placed corpse carries `is_spectre_corpse`, which the
client's Life predicate checks alongside the consuming skill context. `SpectreOverrides` maps ordinary corpse
rows to their raised counterparts. The three Marionette bodies share `AzmeriMannequinReviveAfterTime` with a
4,000 ms delay.

Phantasmal Might uses BuffDefinitions row 1472 with the spell physical minimum and maximum. The two values per
Phantasm come from its source's per-level stats.

Spectral Spirits use the `SpectralSummonedSkull` body while the Essence of Insanity grant is active. Soulwrest's
`TriggeredSummonGhostOnKill` row names a corpse-consumption trigger in its stats and supplies the Phantasm lifetime.

UpgradeMinion's availability check (`0x1412ea7d0`) requires a matching ownership entry.
It maps a skill id to `0xc000 | (id & 0x3fff)`, or `0x8000 | (id & 0x3fff)` for an id already tagged `0xc000`.
At the upgraded limit it also dereferences that source skill's limit stats: a roster entry without this skill record
can crash the client on a subsequent cast.
The module publishes a paired normal-skill proxy with that id and a parent reference to its ordinary source.
GE `SkillID` supplies `skill_behaviour_variation`: zero selects Absolution and one selects Dominance in this action.
Native verification covered Absolution and Dominance upgrades and full-cap refreshes with no ordinary sentinel remaining.

A player minion is a monster on the player's team kept in `Player.Monsters` and listed in `Player.Minions`
(`PlayerMinions.cs`).
The Spirit chieftains are the first (section 10f).
- Spawn: `SpawnMonster` with `friendly: true` (Positioned team 0) and the stats `is_player_minion` and
  `is_semantic_minion` 1 on its Stats component, which the client reads to treat it as the player's minion
  (`0x141bfaf20`).
  The player's `minion_damage_+%`, minion attack speed (`minion_attack_speed_+%`, `minion_attack_and_cast_speed_+%`)
  and `minion_movement_speed_+%` become its own damage, attack speed and movement mods at the summon.
- Kept apart: the instance save (`InstanceMonsters`), the player's area hits and default attack, and the on-kill
  charges skip it; an area change or logout drops it with the connection.
- AI (`StartMonsterAi`): the monster AI walks a friendly monster with the player and never lets an owned one give up.
  A fighting one goes for the nearest living hostile monster within its aggro range of both itself and the player,
  one a minion may target: a lurking one is, one a script holds is not.
  In reach (its `MaximumAttackDistance` plus the target's body) it stops and swings; otherwise it walks to the
  target's edge, re-ordered when the target moves 3 cells or, once there, every 0.5 s.
- Swing (`MinionSwing`): S→C 0x1ab with its first skill aimed at the target (flags 0x0408 | 0x80), the contact at half
  its attack time.
  There the hit needs both alive and within reach + 2; it rolls the minion's accuracy (DefaultMonsterStats at its
  level) against the target's evasion, then the target's block, then the target's mitigation (`MonsterTakesRolled`).
  S→C 0x1af shows the hit (the minion as source, kind 3, flags 0x4201, code by type), the target's Life follows,
  and a kill gives the player experience and loot through `MonsterKilled` (no on-kill charges: the player did not
  kill it).
  A minion's hit does not count as the player hitting.
- End: when it ends in play (its time is up, it is killed, its owner dies, or a new one replaces it past the
  limit) it dies (0x1b3 hiding its Life bar, 0x1b1 Life 0) and its body is removed 21 frames later (0x2bd).
  The 21 frames are the Gateway's implemented value (SummonBodySeconds); no live or capture source for the 21 frames
  is cited yet.

The timed chieftain controller still uses only its first skill. Golems have a separate controller and saved source
intent (`GolemState`), rather than persisting their area objects. Minion commands and party buff sharing remain partial.
A golem that dies is gone until its skill is used again, as in the game; only living golems follow the character to the
next area. Liege of the Primordial (`revive_golems_if_killed_by_enemies_ms`) resummons a golem killed in combat from the
same source after the delay, in the same area while its owner lives (the owner's death, an area change, logout or a new
cast of that golem cancels it). The owner's own skills (Death Wish, Bodyswap, a Reaper's meal) are not kills for Liege,
while a Marionette Spectre still reforms after its native delay; a minion dying of its own pools reforms in neither case.
Animated equipment admission respects melee/ranged variants, identification, item level and the six-socket weapon
exclusion. Skitterbots apply scaled chill and shock and trigger placed traps and mines, rearming a mine once.
Gem skill-id assignments live in the host too: a module-local allocator reset renumbered unchanged gems after reload,
making the golem controller retire their still-equipped sources.

Golem native skill ids follow the variety's full GrantedEffects order (`0x4000 + index`), including conditional skills.
Monster spell stat rows are selected by `PlayerLevelReq` at the minion's actor level, not by treating that level as
`GemLevel`; float interpolation 3 uses the effectiveness constants in `GameConstants`, and an additional stat with
interpolation 2 grows evenly with that level from the row's value to the next row's (the last row keeps its value).
Recovery buffs have extra packet fields: Safeguarding's `rock_golem_alt_buff` (592) needs `u82` and one recovery value;
Withered (506) needs `u82` and two. Omitting these misaligns the next packet and crashes the native parser.
Holy Relic regeneration (1181) and Reaper consumption (1870) have `IsRecovery=false`: omit recovery values even
when the server implements healing; an extra value likewise misaligns the stream (the 1181 packet is 31 bytes).
Reaper's `SummonedReaperUltimate` supplies its native animation; its internal GA damage effect has no independent
GroundSlam clip in that rig and must not be started as a second actor action.

Native manual admission reads final caps: Reaper `0x141c4fa50` reads `number_of_reapers_allowed` (0x3a0b),
SRS `0x141a46cb0` reads `number_of_raging_spirits_allowed` (0x866).
The placement action `0x141962e30` requires both the final trap/mine cap and `number_of_traps_to_throw` (0x718)
or `number_of_mines_to_place` (0x119a). Base inputs alone leave these zero; injected use packets bypass this check.
Blasphemy needs final `skill_is_instant` too; aiming its toggle at empty ground sends C→S 0x190, not 0x191.

Placed traps/mines are misc actors, not monster blobs: `TrapMineObject` preserves their component order, with
StateMachine only for RemoteMine. Trap metadata comes from `SkillTrapVariations`; the client accepts their native
skill list at `0x4000` and subsequent action packets without client-data changes.
Their payload skill's record flag 1 carries the parent object's u32 and source skill's u16, both blob-endian.
Use object stats `is_trap_object` / `is_remote_mine`, not the skill's `is_trap` or a nonexistent `is_mine`.
`BeThrown` (`0x141c11350`) selects the native throw+arm animation and calls `Positioned::StartMove` directly (a trailing
0x1ba would overwrite its flight speed); `Arm` is reserved for rearming. Placed-object `0x1ab` actions (`BeThrown`,
`Arm` and `0x4000` triggers) pair with `0x1ac` in the same frame so predictive clients release the queued non-local
action immediately (`0x141e9afc0` / `0x14219aa10`) instead of stalling until landing. Actor update flag0 bit7 publishes
detonation availability (Actor +0x219 bit3); `DetonateMines` admission (`0x141d26730`) reads this bit, not the
active-mine stat. Every Actor refresh must retain it. Official live captures show `canDetonateMines` flips `0 -> 1` in
the same packet as `BeThrown`, landing `Teleport` (`0x1b7`) arrives ~0.2 s after `BeThrown` (at `hit_ground`), and mines
can detonate immediately mid-air at their interpolated flight position. Server-side `DetonateMines` admission gates on
`CanDetonateMines` so empty presses do not emit a rejected `0x1ce`, and Skitterbots wait for landing and yield to mines
already scheduled for player detonation. Placed traps and mines also publish incremental `PlayerMinionsChange` roster
entries (`Actor` flag `0x0100`, `MinionType` rows `6` `TrapMinion` and `12` `RemoteMineMinion`) on spawn and remove them
on retirement or removal so the top-left HUD counter tracks live undetonated counts.
A throw takes the trap or mine throwing time (0.6 s and 0.3 s over throwing speed), not the spell's cast time.
With the button held, the 3.29.3c client sent its next use about 0.39 s after the last (live 2026-11-17, Fireball with
Trap Support). Under a 0.75 s cast-time wait every held throw but the last was dropped after its cost was paid, so a
throw replaced after half its time still lands. The flight (0.975 s) and arming (0.5 s) times are not from the client.
A triggered trap or mine whose skill is a projectile spell releases it from the object, drawn by the server.
It aims at the nearest enemy within 60 cells, or with none any way (seen on the official client, 2026-11-19).
A rain skill (Rain of Arrows, Blast Rain, Toxic Rain) comes down around that enemy, or on the object.
An attack thrown as a trap or mine is paced by the throw, not by the weapon's attack time.
A trap goes off when its duration ends (a Conversion Trap that was never set off only leaves); a mine is removed.
A monster's trap goes off at its end only when its skill has `traps_explode_on_timeout` (Rima's Ice Nova and Ice Storm
traps, Shade of a Shadow's fire, ice and lightning traps, Olmec's caustic bomb); any other one leaves.
Stormblast Mine's aura applies from arming to retirement. Its base range is 35 grid cells, and the increased
damage taken from overlapping mines caps at 150% before combining with other damage-taken modifiers.
Icicle Mine variants apply `cold_projectile_mine_aura` (`BuffDefinitions` row 1400, stat `0x28d4`) over the same 35-cell
base aura range while armed; overlapping mines stack additively and cap at 500% increased critical strike chance against
affected enemies (`0x142895200`).
[GGG mine aura range](https://www.pathofexile.com/forum/view-thread/3324396/page/2#p24823327) ·
[GGG Stormblast Mine behaviour](https://www.pathofexile.com/forum/view-thread/2627574).
A trap or mine removed in the packet that starts its action vanishes without showing it, and one removed in the packet
that creates another was shown moving to the new one's place (live 2026-11-17), so both removals are sent apart.
One Detonate Mines use queues every mine: the first goes off at once, each later one `base_mine_detonation_time_ms`
(250) after the one before, at 10% more detonation speed per mine already in the sequence.
Held cadence was 5/6 of the computed throw time for both kinds (0.39 s against 0.45 s, 0.246 s against 0.275 s).

## 10i. Warcry release: timing and release effects

A warcry's use time is its GrantedEffects CastTime over `1 + warcry_speed_+% / 100` (the player's and the gem's)
and over action speed, at least one server tick (`WarcryCastSeconds`; PoB CalcOffence `calcWarcryCastTime`, whose
0.8 s base is Enduring Cry's CastTime).
The client's warcry action (`0x141abf4b0`) divides the same CastTime (GrantedEffects row offset `+0x5f`) by
`1 + (warcry_speed_+% + warcry_speed_+%_if_not_warcried_recently + retaliation speed) / 100`; its animation runs at
the actor's action speed.
The two conditional terms are not modelled on the server.

At the release, after its own effect, every warcry runs `WarcryReleased` within its own radius around the player.
The client's action (`0x141abfb30`) takes its wide scan (`0x141ac29c0` → `0x141abfea0`) over that same radius
(vtable +0x498) when `warcry_gain_mp_from_corpses` (0x2fe9), Deathrattle's corpse explosion (0x46b6), the corpse
loot chance (0x4b75) or `open_nearby_chests_on_warcry` (0x4b74) is set.
That scan lists Chest objects and eligible corpses with a delay of distance / radius × 0.22 s and counts living
hostiles' power; which code consumes the list was not traced, so the server's removals and life updates stand.
- Corpse explosion (`nearby_corpses_explode_dealing_%_maximum_life_physical_damage_on_warcry`): every corpse in the
  radius explodes once. The eligible corpses are snapshotted at the release and each detonates after
  `distance / radius × 0.22 s` (the client's wave scan delay), re-checking that it is still the same unconsumed corpse
  when the wave reaches it.
  A corpse is a dead monster at zero Life whose Life type allows corpse use (`MonsterLifeData.IsUsableAsCorpse`) and
  that no explosion has consumed (`SpawnedMonster.CorpseConsumed`).
  The corpse is removed (S→C 0x2bd) and leaves `Player.Monsters`, so no later removal sends it again.
  The explosion hits living hostile monsters within 22 cells of it (PoB `EnemyExplode`, grown by area of effect) for
  the percentage of the corpse's maximum Life as physical damage plus the player's global flat added damage
  (`DamageStats.AddGlobalBaseDamage` through the shared `WarcryCorpseDamage`), scaled by the player's `damage_+%`,
  `physical_damage_+%`, `area_damage_+%` and Frenzy Charge more damage (poewiki Explode).
  Then the player's global conversion and gain as extra apply (`DamageStats.Conversion` without the attack- and
  spell-only lines), after the increases as in every server hit.
  It is neither an attack nor a spell: no block or evasion, and its base critical strike chance is 0% before flat
  added base chance (`CorpseExplosionRolls`; increases, more chance modifiers, double/triple damage and the target's
  critical modifiers apply). On-hit effects run through the shared secondary-explosion pipeline: elemental ailments,
  poison, blind, curses, exposure, wither, taunt, ignite (`IgniteOnHitLocked`) and stun (`OwnerStun`).
  Kills go through `MonsterKilled`.
  Each consumed corpse gets an effect object with the generic gore burst
  (`Metadata/Effects/Spells/monsters_effects/gore_explode/gore_explosion_no_gibs.ao`) for 2 s; the art the native
  warcry wave plays is not traced, so this choice is unverified.
  The same secondary-explosion damage, critical, on-hit and corpse helper is used by Infernal Cry's on-death fire
  explosion (which is not wave-delayed: it detonates at the marked monster's death time while the mark lasts), and by
  other skill corpse explosions. The 0.22 s scan delay is now modelled for corpse loot (`DropCorpseLoot`): the
  corpse's flag is set when the wave reaches it, so a corpse consumed on the way drops nothing, and of overlapping
  cries only the first to arrive rolls. The delay for chests is still not modelled.
- Chests (`open_nearby_chests_on_warcry`): the quest chests the server has (the Twilight Strand support gem chest and
  the Mud Flats Rhoa Nests) open through the same core as walking up to them, which saves first.

Only Enduring Cry has a warcry executor; the hook sits in its release so later executors inherit it.

## 10j. Actor restriction: spells disabled

`your_spells_are_disabled` (0x1520; Devout of Gruthkul) disables every spell: the client's `skill_disabled_by_stat`
(0x3db6, `FUN_1428d6330`, registered by `FUN_1400e5090`) is set when the caster has 0x1520 and the skill has
`casting_spell` (0x1b6), the flag `SkillCatalog` publishes for Spell skills that are not attacks. Auras, Heralds,
Righteous Fire, Portal and movement spells are spells too; warcries and attacks are not (wiki: they "cannot be cast or
triggered").
`ActorSkillDisabledCore` refuses such a use with "spells are disabled", read from the caster's raw sources
(`SpellsDisabled`, as for the own-aura restriction, so pool builds cannot recurse). Every route that checks the warcry
and own-aura restrictions checks it: ground 0x25, object/self 0x24, instant uses and `TryBeginCooldownUse`, the
`CastGemSkill` backstop, channels, the aura activation commit and remembered-aura restoration. The skill record also
carries 0x3db6 = 1, never written as 0 over another reason.
Running spell auras are suspended like restricted own auras (§10c), keeping their saved intent; they come back once the
node is refunded. This is the same LocalExile policy, not proven GGG behaviour.
A Righteous Fire already burning keeps burning: it deals the enemies no damage (`spell_skills_deal_no_damage`, 20-damage
§2g) and still burns the player, as the wiki describes for spells cast before Gruthkul's Pelt was equipped. Real-game
handling of an aura that is running when the restriction starts is unverified.
Coverage: `PhreciaFourClassesTests`, kept with the `phreciaascendancies` mod in `tests/` and not run yet (Polytheist's
admission).

## 10k. Shield Charge: the charge action

Found with Frida on 2026-11-01 (`scripts/re/frida/trace-action-state.js`, `trace-call-stats.js`, `trace-stat-source.js`,
`trace-charge-hits.js`); usability (the shield beside a one-handed weapon) is §10a.

**The action.** The client creates the local player's actions in `0x141ef0050` (manager, &action, skill id) and starts
them in `0x141e937b0`; an action's +0x118 is its type HASH16 and +0x11a the use's sequence (the skill id is not stored
there; older notes had the two swapped). Shield Charge is type 0x2bc0, vtable `0x14332f488` (constructor `0x1413c9170`).
It derives from a moving-attack class (`0x141a6e1e0`) whose per-frame update `0x141a6ea70` has three phases:

- **Travel** (+0x3e5 and +0x3e8 set): the setup `0x141a6e4f0` reads `shield_charge_range_+%`,
  `shield_charge_extra_distance` and `global_knockback`, clamps to 75 × `(100 + range) / 100` cells (`0x1406722c0`
  rounds each component), extends by `shield_charge_extra_distance`, and raycasts forward along walkable cells
  (`0x141a7b120`, stopping before the first unwalkable cell). Travel start `0x141a6ee30` checks `dx² + dy² < 0x240`
  (24 cells): below 24 cells it sets `+0x3e4 = 1` (no-charge), skips movement completely, and jumps directly to the
  in-place end bash (`0x141a70910`, `ShieldBash` 0x86 with ×1.3 attack time from `0x2720`
  `shield_charge_attack_time_+30%_if_no_charge`). At ≥ 24 cells, `CanCancel` (vtable +0x1a8 = `0x141a6fd50`) returns
  `false` for the entire travel phase (`+0x3e5 != 0`); `0x141a6f320` → `0x141e37560` moves at `+0x3ec` and calls the
  action's hit function (vtable +0x550, `0x1413c9dc0` → `0x141a701d0`) with kind 0 along the way.
- **Arrival**: `0x141a6f440` stops the mover and calls vtable +0x530. The parent's `0x141a6f570` would start the end
  phase at once (kind 2); Shield Charge overrides it with `0x1413c9b70`, which tail-calls `0x141a70910`: clears
  `+0x3e5 = 0`, lands the final hit (kind 1), and starts the end-of-charge attack (`charge_*_end`, `contact = 0`,
  so `0x141942e20` lets Move cancel immediately upon arrival).
- **End phase** (+0x3f8): only `0x141a701d0` with kind 2 sets it, from that animation's completion; it runs the scheduled
  events (count +0x3fc, next +0x400, elapsed +0x404 against duration +0x420) and ends the action.

**The end attack swings the shield.** Setup clears `+0x311 = 0` (off-hand), so `0x141b58740` reads
`off_hand_attack_speed_+%` (`0x127`) alongside `off_hand_total_base_weapon_attack_duration_ms`. At duration 0 the
animation never completed; without `0x127` the end bash ignored attack speed. Shield skills publish
`off_hand_base_weapon_attack_duration_ms`, `off_hand_total_base_weapon_attack_duration_ms`, `off_hand_attack_speed_+%`,
`combined_off_hand_attack_speed_+%` (`0x211e`), and `combined_off_hand_attack_speed_+%_final` (`0x531e`).

**Speed.** Travel speed (`0x141a70760`, stored at `+0x3ec`, recalculated on `0xf5`/`0xce6` by stat listener `0x141a70bc0`)
is `Pathfinding::GetSpeed(player)` (`0x141e827a0`: base × `(1 + movement_velocity_+% / 100)` ×
`(1 + virtual_action_speed_+% / 100)`, capped by `movement_velocity_cap`) multiplied by
`(1 + combined_off_hand_attack_speed_+% / 100) × max(0, 1 + combined_off_hand_attack_speed_+%_final / 100)` and capped
again by `movement_velocity_cap`. The gem's `base_movement_velocity_+%` (+90 at level 1, BuffDefinitions 1352) is added
into `movement_velocity_+%` and queued directly into `Area.Stats` so the `0x1b3` ships in the same lockstep frame as
`0x1ab` (`ShieldCharge.cs`, `Progression.cs`).

**Route.** The charge runs no path search. The setup lays a straight line to the aim, up to its maximum distance
(below); an aim off the floor moves back along the line to the first cell the mover can stand on. Per-step collision
(`FUN_141a6f9b0`) passes through non-target Actors and Chests (pushing hostile knockbackable enemies perpendicularly
aside at `60 × (1 + knockback_speed_+%/100)`), and stops on terrain, stationary non-Actor/non-Chest blockers, or an
object-targeted monster at ≥ 15 cells (`dist² > 0xe0`). A charge from inside a ring does not move at all
(`PlayerWalk.Charge`).

**Hits.** The client's (`trace-charge-hits.js`, four charges): kind 0 at its position as it starts and then about every
100 ms (every ~8 cells at charge speed) within 8 cells (`0x141a70170` returns the range), kind 1 within 16 cells where
it arrives, and kind 2 (range 28) when the end animation finishes. The Gateway spaces path hits by distance
travelled, once per monster along the path. The arrival hit and the forward wave share their target list. A Move
that cancels the end animation preserves the arrival hit. A queued follow-up preserves a completed wave.

**Maximum distance.** The setup stops a charge aimed further away at 75 cells × (1 + `shield_charge_range_+%` / 100)
(integer, `(100 + range) * 75 / 100`) along the aim; the Gateway clamps its walk the same way. The setup also adds
`shield_charge_extra_distance` past the aim, and uses 14 cells instead while its +0x2d0 is below +0x2d4 (not read).

**Walk-up.** Without flag 0x0001 the client walks a charge up first, as an attack's walk-up
([07](07-latency-visibility-movement.md) §5): max range the maximum distance less one, precision the player's size + 1,
and the line tested on the walk grid (layer 0) instead of the projectile grid. At a point the tolerance is 1 when the
aim's cell has a walk value of 1 or more, else −1 (range alone: a charge into a wall goes at once and stops there); at
a monster it is the monster's size. Live 2026-12-08: the client walked around a bonfire and a corner before charging,
and the Gateway's goal test agreed with all 130 of the client's that a probe logged.
A stats message during the charge changes only its speed: the client lays a walk again only for an active MoveTo
(`0x141ea3840` tests Pathfinding `+0x54c` bit 0), and the charge's own speed message, just after it starts, had laid
the server's charge again from a cell along it, clipping walls the client went past.

`ShieldCrushAltX` uses a separate fire range. Its level 20 stat set gives 389-583 base off-hand fire damage
and 16-24 added fire damage per 15 armour on the equipped shield.

**Damage.** A shield skill (Shield Charge, Shield Crush) swings the shield, which has no weapon damage: its base is the
gem's `off_hand_local_minimum/maximum_added_physical_damage` plus its added damage per 15 of the shield's own
(local) armour and evasion rating, at the gem's `AttackTime` (`ShieldWeapon`); hits and the Offence tab use it, the tab
at the off hand's speed. Shield Charge's description of `shield_charge_damage_+%_maximum` (skill_stat_descriptions.txt)
is "{0}% more Damage with Hits at Maximum Charge Distance": the Gateway scales each hit linearly by the distance from
the start over the maximum (a guess; the client's ramp is not read). Verified live: level 1 with a 219-armour shield,
base 51–83, panel 79–136 and 2.1 attacks per second, hits ×1.00 at the start up to ×1.83 at 62 cells.

**Accuracy.** Shield Waves and Shield Charge carry the selected-hand byte at `+0x311`. Spectral Shield Throw
sets `+0x518` in `0x141b720e0` and reads it at contact in `0x141b723e0`. Its selector in `0x141b725a0`
returns 0 when `0x1419e7570` finds only the off hand eligible. The hit roll reads off-hand accuracy and
cannot-evade fields `0x125` and `0x2b1` for this selector.

## 10f. Synthetic action instructions (S→C 0x1ce / 0x1cf)

These are action instructions, distinct from per-target hit results or C→S collision reports.
Actor dispatcher `0x14219aa10` sends both to executor `0x14219c1f0`.
It creates/configures an action, registers derived byte one, then invokes synthetic start/contact.
See [RE 012's execution contract](../re/projectiles/synthetic-start-and-server-commands.md)
for flags, actual final predicates, identity, cleanup and the separate Actor finalization receiver.
This is bounded static evidence for client 3.29.3b; it does not establish official route choice for every skill.
In 3.29.3c, `MonsterCombos` also uses `0x1ce` (`flags |= 0x80` triggered action, `0x2000` origin overload) to fire
child skills on `EmptyAction*` clip events (§6).

The event-bearing `0x1cf` factory is `0x1421ccac0`, selected branch `0x1421cce19`.
Table `0x1435ccac0` binds writer `0x141fe4b90`, reader `0x141fe4d50` and copy `0x141fe3ec0`.
The reader starts after message ID selection; the ID is not repeated inside this payload.
Successful reads consume the following in order (BE = big-endian):

```text
u32 BE, u32 BE, u16 BE          common object/action header → +10,+14,+18
u16 BE skill, sequence, flags   → +2a,+2c,+50
if flags & 0x20: u32 BE target  → +30; strip 0x20; absent target = 0
u32 BE animation context       → +20
u32 BE float bit pattern       → +24
u16 BE event hash              → +28
3 × u32 BE event vector bits   → +44,+48,+4c
if flags & 0x2000:
    2 × signed compact int     extra aim → +3c,+40; retain this flag
if flags & 0x10:
    action configuration       → +58; initialize defaults then decode; strip 0x10
2 × signed compact int         ground aim → +34,+38
```

The configuration's presence byte is message `+d0` (configuration `+78`).
Absent configuration clears presence and releases old containers; stale scalar bytes need not be erased.
Absent extra aim can retain old storage in a reused message; fresh factory defaults are zero.
Use presence/flags to decide whether those bytes apply.
The shared configuration reader `0x1419e7ee0` uses one mask byte.
Its inner bit `0x10` reads a BE u32 into configuration `+1c`, independently of the outer packet presence bit.
Both instructions copy that value through action `+80 → 0x141bb0d10` into action `+434` as a signed speed percentage.
A present default configuration with inner bit clear writes zero; an absent configuration skips this callback.
Inner bit `0x80` reads an unsigned compact count and count times four raw bytes without per-element swapping.
The other configuration fields and complete receiver chain are tabulated in RE 012.

Compact integers here use a prefix-length format, not LEB128 or zigzag.
Prefixes `00..7f / 80..bf / c0..df / e0..ef / f0..ff` select 1/2/3/4/5 total bytes.
Signed reader `0x141faa790` sign-extends 7/14/21/28 payload bits in the first four forms;
the final form consumes raw BE32. Unsigned count reader `0x14089dc40` omits sign extension.
Signed writer `0x141faa680` uses the four-byte form only for `[-67108864,67108864)`,
although that decoder form can represent more values; outside the writer's range it emits `f0` and BE32.

The event handler passes `+20/+28` to animation lookup `0x141db6f00`.
It advances matching records while message float `+24` is greater than current event time `+0c`.
Equality keeps the current event. Original `COMISS/JBE` also selects current on unordered comparisons;
this does not establish NaN as a valid official input.
The chosen event is copied, its vector replaced by `+44..+4f`, then passed to the executor.
Missing matching events take the existing failure path.
Original-instruction offline controls cover successful decoding/transfer and separate event comparisons;
failed I/O, allocation limits, actual official values and every skill's successful emission remain unverified.

The Hellscape screech uses clip 13 and key 39821 with each contact's own rig time and point (0.4–1.5 seconds).
A present empty configuration still writes a zero mask.
For Kirmes's CorpseErruption, `0x01d0` can clone a detached action and feeds slot `+0x2a0`
(`0x141310a80`) the 21-byte little-endian cast state ending in the corpse cell.
An existing geyser stops on a separate `0x02c8` with an empty payload (slot `+0x300`, `0x141310c30`).

## 11. The skill bar

- **C→S 0x4e** (5 bytes, class `0x1435ca670`): `u8 slot, u16 skill id` (big-endian). Slot 2 is the right mouse button.
  The skill bar UI (`0x140aec430`) sends it when the player puts a skill in a slot. The client also does it by itself
  when a skill is **added** to an existing player (0x2bc): it took the first free slot after socketing Fireball. Skills in
  the creation blob, or added before the HUD exists, stay unbound.
- **S→C 0x53** (instance group, class `0x1435e73a0`, read `0x1421a5f70`): `13 × u16` skill ids by slot (raw bytes, so
  little-endian; basic actions by their own id, Move = 0x2909), then two raw u16 slot bitmasks +0x2a and +0x2c (below). The bar (vtable `0x1431a7b88`) rebuilds from such an array in
  vtable +0x390 `0x140ae1d00`: it looks each id up in the ActiveSkillManager and fills the slot; an unknown id (0)
  clears it. Without 0x53 the bar is empty after every area change and login.
- **C→S 0x4f "Always Attack Without Moving"** (4 bytes, class `0x1435ca380`, writer `0x141f99a50`, sender
  `0x140aecf00`): `u8 slot, u8 on` (live 2026-11-02: `004F0301`, slot 3 on). The sender itself sets or clears bit
  `slot` of instance +0xcfd0, which the skill use reads (`0x142171634`) and the slot's option box shows (`0x140ae7a4e`).
  The use reads the bit of the first slot holding its skill id (`0x1421715e0` searches the bar's ids at instance
  +0xc7d8), so two slots with the same skill both follow the first one's setting (live 2026-11-02, slots 2 and 3).
  C→S **0x52** is the same class for a second mask at +0xcfd2 (senders `0x14216c100`, and the bind `0x140adf180`, which
  clears the slot's bit; read by `0x140123e93` indexed by input key − 7); its option is not identified. Case 0x13 copies
  0x53's +0x2a to +0xcfd0 and +0x2c to +0xcfd2 after the rebuild, so every 0x53 replaces both masks: a bar sent with 0
  cleared the option at the next skill update. The Gateway saves both masks with the bar and sends them back.
- **The 0x20 skill update can take a bound skill off the bar**: live 2026-10-21, Haste's slot emptied when its aura went
  on (the aura's stats resend every skill record), and the area change's 0x53 brought it back. A gem taken out and
  socketed again did not get its slot back either. `SendSkills` therefore sends the saved bar (0x53) after an
  update that adds or removes a skill, unless it adds one whose GrantedEffects Id the saved bar does not have: the
  client binds such a new skill to a free slot itself (0x4e), and a bar sent then would clear it. A stat-only update
  sends no bar (#1127); live 2026-11-19 (3.29.3c) Wrath on and off kept every bound slot without one.
- **The Gateway** saves each 0x4e (`CharacterSaves`, `data/characters.db`) as slot → a GrantedEffects Id for gems and the default
  attack (skill ids change with the socketed gems), `Action/<ActionTypes Id>` for a basic action (Move 0x2909 =
  "Move only"), or "" for a cleared slot. It sends 0x53 right after the player and area messages, no delay needed,
  with the default attack on slot 0 only when nothing was saved there. Live 2026-10-18: Fireball on the right mouse
  button and "Move only" on the left one came back after login and area changes, with the bar there at once.
- **New skills go into empty slots only** (`SkillBarLayout`, `FillSkillBar`). A new character's bar gets the default
  attack on the left mouse button (slot 0) and its gem skill on the right one (slot 2). `SendSkills` runs it before it sends the saved bar
  again (#108), so a gem skill that is nowhere on the bar takes the first empty slot in this order: the right mouse button, Q W E R T (3–7), the
  middle button, then the rest. Automatic placement skips manually cleared slots and skills removed from the bar. Slots the
  player set stay as they are, and a cleared left button stays cleared. Live 2026-10-20: a new Templar got the sword on
  the left button and Holy Strike on the right.

### Boneshatter

ActionTypes `TraumaStrike` (0x0b52, action constructor `0x141278480`) reads
`current_trauma` (0x38a8) in `0x141301df0` to choose impact particles at the 5- and 10-stack thresholds.
BuffDefinitions row 1873 is `trauma`, with a countdown and stack count. The native pulse asset is
`Metadata/Effects/Spells/trauma_strike/shockwave.ao`.

## 12. Buffs and Righteous Fire

- **S→C 0x1c1** (world group, class `0x1435e84f8`, read `0x141fe6090`, world handler case 0x1c1 → Buffs component
  `0x141e14d80`): object header (u32 id, u32, u16), u16 buff instance (+0x20), u16 BuffDefinitions row, u32 +0x64 (the
  source object), u16 +0x60 (the source skill; for a flask buff its flask-bar cell, under which the client draws the
  effect's timer bar, [13](13-items.md) §8a), u8 flags (bit0: u8 u32 u8 u16; bit1: +0x68, an f32 duration in seconds,
  default +infinity; bit2: u16 stacks,
  default 1; bit3: u16 u16; bit4: u16 BE BuffVisuals row override, default the row's, read after bit3's fields (a row past the table gives none); bit5: u8 +0x80, default 2; bit6 → +0x81;
  bit7: f32 +0x6c, default 1.0), a u16 when the row's bool at +0xff is set (`__col44` in the vendored schema), one u32
  per GrantedStats entry when the row's `IsRecovery` (+0x7c) is set, then a u32-counted list of u32. A row with either
  flag needs those fields, or the client misreads the message and the ones after it (the flask buffs, rows 5 and 9:
  [13](13-items.md) §8). `InstanceEntities.AddBuff` writes that u16 as `u82`: the chilled, frozen and shocked rows 1-3
  have the bool ([20](20-damage.md#outgoing-chill-freeze-and-shock-on-monsters)); the buff's shown value is increased
  by +0x82 percent. The client reads the BuffDefinitions row in memory as the
  .dat row (BuffVisualsKey at +0x55). **S→C 0x1c2** (class `0x1435e8418`): object header, u16 buff instance: removes it.
  The Buffs component has no 0x2bc update reader; its creation blob holds the same buffs, every field present and no
  flags byte ([04](04-player-entity.md) §4.3).
  Guard backends also require additional-data element 0: the remaining absorption capacity (or Immortal Call's
  consumed charge count). Getter `0x141f84000` dereferences Buff `+0x80` without a null check; an empty list
  crashes the HUD. Guard definitions are not `IsRecovery`, so no inline stat values precede that list.
  Hand-cast guards start that same buff (`SelfBuffSkills.cs`). An instant skill's S→C 0x1ce runs its action without
  an animation, so the client plays no cast art of its own and Immortal Call's activation sound (the SoundEvents of
  that art) is missing until the server sends it: an `EffectObject` of MiscAnimated `ImmortalCallCast`
  (`Metadata/Effects/Spells/immortal_call/rig.ao`), Animated bit3 so the `.ao`'s default animation plays, attached to
  the player's root bone and removed at 2 s (`TriggeredGuards.PresentImmortalCallCast`; the silence reported live
  2026-11-25). Phase Run and Blood Rage send their rows
  (`new_phase_run` 467 and `new_phase_run_damage` 468, not the older `phase_run` 65; `blood_rage` 11) as Flicker
  Strike's buff is sent, with no additional-data list; whether their backends read one is not known (unchecked live).
  The generic source-object/skill labels above are context-dependent: the concrete RapidFireCharge and
  Anticipation repeat backends consume retained Buff `+40/+42/+28` as count, last sequence and a consumed-count
  cache. Existing-instance partial updates copy decoded `+70/+60/+64` into those fields; omitted bit2 count
  supplies 1, not preservation. See [the exact repeat state/input contract](../re/projectiles/repeat-source-state.md).
  This identifies a supported input route, not official server values or timing for those definitions.
- **Rampage from items** (`Rampage.cs`, `RampageSession.cs`): `player_gain_rampage_stacks` starts a streak whose
  kills feed "1% increased Rarity of Items found per X Rampage Kills" (whole groups of X); the melee-hit source grants
  stacks on hits. The "on Rampage threshold" modifiers trigger once per tier crossed (life recovery, dispelling
  ailments, physical damage immunity, phasing); per-stack area (per 25 kills) and Chain Hook / Shield Charge attack
  speed (per 10) count, and a kill grants the extra Vaal Soul during a streak. The threshold smoke cloud, Unholy Might,
  the frenzy charge every 50 kills and starting at maximum Endurance Charges are modelled, and Wyrmsign loses every
  Endurance Charge when the streak ends (`Stat.LoseEnduranceChargesOnRampageEnd`). Not modelled: map and leaguestone
  Rampage modifiers, and Soulthirst's loss of eaten souls on flask use.
- **Flesh and Stone and Blood and Sand** share one persisted stance (`AuraCatalog.FleshAndStone*`): recasting switches
  both without releasing reservation, and `/auras off <name|effectId|all>` turns them off. Blood and Sand changes melee
  area damage and area; Flesh and Stone uses the gem's distance-dependent more physical hit damage and less incoming hit
  damage, with Sand Stance's hit reduction scaled by `BuffEffectOnSelfPlusPct` (excluding generic aura effect, 3.25+).
  Each skill has its own buff rows: Blood and Sand `blood_stance`/`sand_stance` (1308/1309), Flesh and Stone
  `blood_armour`/`sand_armour` (1325/1326, Flesh/Stone). With one row for both, the client drew the two skills as one
  Blood Stance with 2 stacks. The `BloodSandArmour` backend reads its `Buff+0x80` list unchecked and crashes the client
  without one: the ring's MiscAnimated row (3078/3079), its radius in grid units, and 0 to draw it
  (`BuffRows.BloodSandArmourList`). Flesh and Stone's source buff sends the aura's radius, which includes
  `flesh_and_stone_area_of_effect_+%`; the client scales the 200-unit ring by radius / (200 × 0.092).
- **Hexes and marks** (`MonsterCurses`) have their limits and combat effects; curse reflection and special payloads
  are partial.
- **Soul Eater** (`SoulEater.cs`): `gain_soul_eater_during_flask_effect` with any flask effect (a utility flask's
  running effect, Mageblood's permanent one, or a life/mana flask still recovering) puts `soul_eater_aura` (277,
  invisible; BuffVisuals 288's `soul_eater/epk.epk` attaches `souleater.ao`) and `soul_eater_player` (279, the icon and
  its count, `virtual_soul_eater_maximum_stacks` = 45 + `soul_eater_maximum_stacks_+`) on the player and sends
  `using_flask` = 1: the client computes `soul_eater_from_stat` only when that flag is set (0x14282d9d0 in 3.29.3c,
  reading keys 0xea5, 0xf4e and 0xf52), so without it its native flask/Soul Eater visuals stay off. Each kill within 60
  cells is one soul; the player tick presents the changed count and, per soul, a **ServerBeamEffect** from the corpse to
  the player. Soul Ascension's `gain_soul_eater_stack_on_hit_vs_unique_cooldown_ms` (500 ms in the 3.29.3c tables) adds
  a second, kill-independent source: the player's own hit on a rare or unique enemy eats one soul, no more than once
  per that cooldown, with no radius. That source sends no beam: the official server's object for a hit's soul has not
  been captured, so only the counted buff and the stats it changes go out. Its stat build also does not send
  `using_flask` (there is no flask), so the client's native soul computation stays off and the server's buffs and stats
  carry the effect. The official 3.29.3c capture of that object's Beam component (`0x1416710c0`):
  19 bytes of object header + Positioned + Animated, then u16 MiscBeams row + 1 (1 = SoulEaterBeam, row 0), a 16-bit
  flag word `0x0C97` (A0|A1|A2|A4|A7|B2|B3) and a zero third byte, then start world x/y, start object id, 0, end world
  x/y, end object id, 0. The endpoints are **world units (ten per grid cell)**; the client follows the two object ids
  and stretches the row's art by the distance over its `MiscBeams.__col2` (200). The object type's own Beam row is 673,
  which the update (`0x14166f7c0`) skips, so the reader's row value must differ (1).
- **Passive self buffs** (`PassiveBuffAuras.SelfBuffsFor`, §10e). A row without `IsRecovery` carries no values in
  0x1c1, so the client cannot apply them: the server adds the values to the allocated passives' stat sum and sends the
  buff for its icon and visual only. The buff goes out with 0x1c1 at area entry (each area's connection starts without
  buffs) and after an allocation, and comes off with 0x1c2 on the refund; one instance per template, however many
  nodes grant it. The other radius-0 templates have their own timing or condition (Trickster's alternation,
  Occultist's wither pulse, Chieftain's while stationary); those stay unhandled.
- **Righteous Fire** (`ActivateRighteousFire`, `RunPlayerTick`, `BurnAround`): cast on the player itself (§9), it puts
  two buffs on the player: `righteous_fire` (row 12, BuffVisuals 15: `ri_fire/bottom.epk`, the ring at the feet) and
  `righteous_fire_aura` (row 13, BuffVisuals 19: the ignite flames, and for a player model EPKFiles2
  `ri_fire/player.epk`, the burning hands). The self-burn is 90% of maximum Life plus 70% of maximum Energy Shield per
  second (nonlethal, stopping at 1 Life); the enemy burn is 70% of maximum Life plus Energy Shield per second
  (GrantedEffectStatSets 719, in percent per minute). A hostile monster within its radius plus its size carries
  `righteous_fire_aura`. It ends at death or on leaving the area (the kept instance's ring object and the monsters'
  marks are removed); casting it again does nothing. RF has no
  `spell_damage_modifiers_apply_to_skill_dot`, so the enemy burn takes increased area, fire, elemental and DoT damage but
  not spell damage (as PoB); DoT multipliers add together, and linked supports' more factors multiply. Lifetap and
  Inspiration count only for the part of a tick while their buff or charges are active. Nothing outgoing scales the self-burn.
  **The radius** is `active_skill_base_area_of_effect_radius`
  (18 at level 1; one unit is one cell) plus `active_skill_base_radius_+`, scaled as Path of Building's calcRadius:
  floor(base × floor(100 × √(area modifier)) / 100), where the modifier is (1 + `base_skill_area_of_effect_+%` +
  `skill_area_of_effect_+%` + `spell_area_of_effect_+%`) × each `…area_of_effect_+%_final`, then
  × (1 + `active_skill_area_of_effect_radius_+%_final`), from the player's stats under the skill's (`SkillArea`).
  Conditional area stats (per charge, per attribute, "recently") are not modelled.
  Every player area site reads `Game.SkillAreaStats`: the player's stats hold `base_skill_area_of_effect_+%` and the
  panel total `skill_area_of_effect_+%` that already includes it, so only the skill's own base form is kept, and the
  type-scoped increases (`melee_skills_…`, `attack_…`, `warcry_skill_…`, `vaal_skills_…`, totem, trap and mine) are
  added to the total for a skill of that type. A support's more area multiplies the modifier, so a radius grows by its
  square root (Fist of War's 59% is ×1.26). Durations go through `SkillDurationModifiers.Seconds`, whose `Kinds`
  (warcry, Vaal, buff, secondary) pick the type-scoped increases.
- **Passive blind aura** (`PassiveBuffAuras.BlindTemplate`, §10e). `SaboteurBlind` (Devout of Solaris, Born in the
  Shadows) is `generic_buff_aura` (1521: invisible, no stats, CancelOnDeath) with radius 35 (3.5 m in the wiki's
  distance table). Its effect is not in the definition: unnamed column `__col5` of the generic templates starts with an
  effect code that matches their Ids (1 chilled, 2 shocked, 9 blinded, 12 malediction, 19 taunted), not checked in the
  client; the server keys on the template Id. The player tick's `EnemyDebuffsTick` puts the `blinded` buff (179) on
  each living hostile monster within the radius of the living player with 0x1c1 and takes it off with 0x1c2 when it
  leaves, the player dies or the node is refunded; a vanished monster is forgotten without a message
  (`PassiveBuffAuras.BlindState`). The invisible aura buff on the player is not sent: nothing on the client reads it
  that we know of. `Game.Blinded` (smoke cloud, aura or a hit's Blind, below) is the one Blind condition the hits read: 20% less monster
  accuracy and evasion, `critical_strike_chance_+%_vs_blinded_enemies` in the player's increased critical chance
  against the target, `damage_taken_+%_from_blinded_enemies` on its hits ([Polytheist](../game/polytheist.md)).
- **Passive-granted skills** (`PassiveGrantedSkills.cs`, §10f): a passive's PassiveSkills `GrantedEffectsPerLevel`
  (`GrantedEffectsPerLevelHardmode` in Ruthless; for Devout of Abberath both name the same row) is a
  GrantedEffectsPerLevel row, which names the GrantedEffects row and its level. Only effects whose trigger runs on the server act; the others do nothing, and none
  joins the client's skill list. `RepeatingShockwave` (Abberath's Fury, Devout of Abberath's 45556: level 20, no cost,
  no cooldown) is triggered by footsteps: `WakeFootsteps` (a 50 ms poll per connection, stopped while paused) runs
  a run-animation clock while the walk lasts (`Walk.ArrivesAt`), at `Walk.Speed` over the base walking speed, and
  restarts it when the walk ends. The Templar rig's 18 run clips loop in 800 ms with footstepright at 233 ms and
  footstepleft at 633 ms, so each passed event is one trigger. A movement skill teleports the walk, so it takes no
  steps (the wiki: movement skills do not trigger it). The wiki's exception, Shield Charge (the player still walks,
  faster), now walks its charge (§10k), so the clock advances during it at the charge speed; not checked live yet.
  `TriggerFootstepSkill`
  sends the explosion where the player
  stands: an `EffectObject` with SkillArtVariations `repeating_shockwave`'s default (MiscAnimated 1173
  `AbberathsHoovesImpact`, `Abberaths_Hooves_fireimpact.ao`, whose own SoundEvent is the step sound), its wake zone, and
  a RemoveObject 700 ms later (the mesh's one 666 ms clip). It then hits every living hostile monster within the radius
  as an area spell sweep without a gem (`AreaSkillHit`'s per-monster block, crit, damage, Rage, flask charges and
  on-hit charges; deaths after every hit), and a landed hit can ignite the monster (its 25% chance or a critical
  strike; [20](20-damage.md) §3). No stat gives the radius, so it is the explosion mesh's 7 cells (`disjunction.sm`
  BoundingBox ±73.553 units, 6.8 cells), grown by spell area (`SkillArea`); unverified. The footprints are the
  client's: `FUN_141ec3ee0` returns footprint variation 0x19 (Footprints row 24, `FootprintsGoat`) when the player
  stats carry `goat_footprints_from_item` (0x1526) and no `footstep_effect_variation` (0x55f), and `FUN_14166cf30`
  draws it on the rig's footstep events. The client has its own `RepeatingShockwave` action, built by the generic
  action factory (`FUN_1412677f0`, `FUN_141971f60`), but nothing here sends it one. The
  `abberaths_hooves_display_buff` (BuffDefinitions 838, visible) is not sent: when the real game shows it is
  unverified ([Polytheist](../game/polytheist.md)).
- **A worn Righteous Fire effect** (its `skill_art_variation`, [23](23-microtransactions.md) §3) swaps both buffs'
  visuals through 0x1c1's BuffVisuals override and the ring's AO (`SkillArt`), also on the enemies' aura; NoRing
  draws no ring. A pick while the fire burns lights it again with the new art (casting again while it burns does
  nothing, so before 2026-10-23 a pick showed only after the fire ended).
- **Righteous Fire's orbs** (MiscAnimated `RighteousFireOrb`) belong on bones and are not sent.
- **The big burning circle** is not a buff visual: it is MiscAnimated `RighteousFireRing`
  (`Metadata/Effects/Spells/ri_fire/rifire.ao`), an effect object of its own. The client's effect script
  (`0x14208e210`) makes MiscAnimated effects as `Metadata/Effects/Effect`, `ServerEffect`, `PermanentServerEffect` …
  objects; `PermanentServerEffect` is Positioned, BaseEvents, Animated (Render client-only), so the Gateway creates one
  (`EffectObject`: the projectile's Positioned, Animated bit0 + the .ao path) attached to the player: Animated bit2's
  record (`0x141e5f300` → `0x141e5e990`, [04](04-player-entity.md) §4.5) with the player as parent, bone `<root>` and kind 4 (no rotation).
  The client carries it with its own predicted player position, so no packet moves it and latency cannot leave it
  behind; the 0x1ba glides it had before lagged a round trip behind the client's walk. It is also scaled to the radius: Positioned flags0 0x20's uniform scale (+0x2b0, the
  x / y stretches left at 1, [04](04-player-entity.md) §4.0). The art is drawn for the radius in its MiscAnimated row's
  `__col4`, in world units (RighteousFireRing 400, RighteousFireRingWhite 200, the league avatars' blue ring 380, the
  Vaal rings 500; 0 for art not scaled to an area); the meshes agree (`rifire.sm` ±463 with its flames at 380,
  `rifire_white.sm` half that). Scale = radius × 250/23 / `__col4`: 0.49 for the default ring at 18 cells (1.8 m), 0.98
  for the white one. Verified against a screenshot of the real game at level 1 (2026-10-23): with the health bar as the
  ruler, the outer ring is about twice the inner flame ring (the `righteous_fire` buff's `bot_02.ao`). Before, all
  three scale floats carried the scale, so the ring was drawn at its square (0.24) and hid under the inner ring.
- **Units.** A radius stat is in cells (one cell = 250/23 world units), and the client's tooltip shows it as metres at
  10 per metre (Righteous Fire's 18: "1.8 metres"). A world unit is about a centimetre (the Marauder's mesh,
  `Warrior.sm`, is 190 tall), so 18 cells ≈ 196 world units ≈ 1.8–2 m. Live 2026-10-18: with only the
  buffs the player had just the small ring at its feet; with the effect object the big circle shows and follows the
  player, and monsters around burn to death.
- **`/god`** toggles 1000% increased attack and cast speed, 200% increased area of effect
  (`base_skill_area_of_effect_+%`), life and mana regeneration (below), +10 000
  maximum life and +1000 to each attribute (`GodStats`, `PoolsFor`), and takes no damage and loses no life or
  energy shield to enemies or the area (`Player.Immune`, so it cannot die; its skill costs, life costs and
  Bladefall, still apply);
  `/set_aoe <percent> | off` sets the character's increased area of effect in place of it (a burning Righteous Fire is
  lit again with the new radius); `RunPlayerTick` applies the regeneration. Life regenerates 100% of maximum life per
  second (`life_regeneration_rate_per_minute_%` 6000), not a flat 10 000: Righteous Fire burns 90% per second,
  which outran a flat 10 000 once passives raised life above 11 111.
- **Resistances** (`CharacterStats`, `DamageModel`): the passives' `base_resist_all_elements_%` and
  `base_fire/cold/lightning/chaos_damage_resistance_%` are summed from the character's 0% base into `Pools`; the client
  applies the two permanent Kitava quest penalties itself, and the Gateway mirrors them from the same flags
  (`a5q6-CompletedBoss`/`SinOnKitavaDefeat`; `EndGameAvailable` once earned, QuestStaticRewards 39, or
  `a10q3-UsedRewardBook`: -30% each, not an aura). The final value is
  `clamp(resistance, -200, min(75 + max-resistance modifiers, 90))`, taken from Path of Building commit `16de4b8`:
  `src/Modules/Data.lua` (`ResistFloor = -200`, `MaxResistCap = 90`), `src/Data/Misc.lua`
  (`base_maximum_all_resistances_% = 75`) and `src/Modules/CalcDefence.lua` (the clamp). The project is cloned locally
  into the git-ignored `Tools/PathOfBuilding` as the source of these formulas. Righteous Fire's self-burn is mitigated
  by fire resistance; `/resistances` prints the modifier, penalty and final values and `/hit <type> <damage>` applies
  the same rule. Armour reduction and player evasion as avoidance against monster attacks now exist (see §4);
  penetration and max-resistance modifiers are still not modelled, and monster evasion is used for the player's
  accuracy check (§5).
- **Overcapped-resistance modifiers** (`ResistanceOvercap`, `DamageModel.Overcap`): while one of the flag stats is
  set, the uncapped resistance above its maximum is a generic increased modifier — PoB `16de4b8`,
  CalcDefence.lua's `ResistOverCap = max(0, total - max)` with the maximum capped at 90, applied as
  `Evasion` (INC) for `EvasionRatingIncreasedByOvercappedColdRes` and, in CalcOffence.lua lines 745-748, as `CritChance`
  (INC) for `CritChanceIncreasedByOvercappedLightningRes`: +1% increased evasion per 1% of cold overcap and +1%
  increased critical chance per 1% of lightning overcap, additive with the other increases, for attacks and spells
  alike. The flags are ordinary stats (keys 5320/5321), so any source sets them: the Surfcaster's Sea Legs notable
  (PassiveSkills graph 61696, with its +40% `cold_and_lightning_damage_resistance_%`, which the passive/item aggregator
  adds to both elements' raw resistance), an item mod, or `/set_stat`. An explicit dev value replaces its own input —
  the per-type, pair and all-element resistance stats, and per-type or global maximum resistance — rather than
  adding to the aggregate, and `/set_stat` rebuilds the pools at once.
  The shared inputs are `base_resist_all_elements_%`, `additional_maximum_all_resistances_%` and
  `additional_maximum_all_elemental_resistances_%`.
  `PoolsFor` derives the increases once per pool build (with the
  Kitava penalty inside the raw resistance; a penalty change rebuilds the pools again) and stores them in `Pools`, so
  the evade rolls, the panel and the spell consumers read the same numbers; the uncapped values stay in `Pools`
  untouched.
  The resolved stack adds the derived critical increase once to the signed pool sum, before final half-up rounding.
  An armed 830 base with 45% overcap gives 1204; raw spell stats expose the same derived source once.
  Selected skills use the complete pool sum so a clipped native raw stat cannot erase negative cancellation.
  Per-key resistance replacements include the active Purity contribution already in the pool bonus.
  Equipment 80 plus Purity 40 stays 120 when the typed raw key is replaced with 120, rather than becoming 160.
  An explicit zero replaces the typed resistance or maximum completely, while other raw keys remain independent.
  Real aura/catalog/pool tests cover cold, lightning and all-element replacements; this fix needs native rechecking.
  New automated regressions cover those combinations with explicit zero flags and cannot-crit.
  These thirteen native checks belong to original head `39cbda2`; recheck the resolved combinations natively.
  A fresh Witch verified 120% cold/lightning resistance with each flag:
  evasion 15 → 22 (45% additional increased evasion), spell crit 500 → 725 (45% increased chance).
  Raising maxima to 90 reduced these to 19 and 650; a global +5 maximum gave 21 and 700.
  Adding then clearing 40% all-element resistance gave 28/925 then 22/725.
  Act 5 and Act 10 penalties reduced these to 17/575 then 15/500; clearing the penalties restored 22/725.
  Zero flags and relog removed the development bonuses.
  These validate the generic consumers; allocating Sea Legs belongs to the separate ascendancy lifecycle change.
- **Spell Suppression** (`CharacterStats`, `DamageModel`): the passives' `base_spell_suppression_chance_%` is summed into
  `Pools` (raw base retained, displayed chance bounded to 0..100%, PoB `SuppressionChanceCap`).
  A successful roll makes a spell hit take 40% less damage
  (`SuppressionEffect` in PoB `src/Modules/Data.lua`). The passives' unconditional
  `base_spell_damage_%_suppressed` is added to the 40% effect (e.g. Inveterate +3, Primal Instinct -10); the effect is
  independent of conditional chance. Full Life, moving, recent enemy hit and full ES chance sources add to the raw
  base before one final 0..100 clamp. Full ES uses a living character's positive effective maximum and whole current
  ES at that maximum; zero ES and fractional recovery below maximum do not activate it. The native consumer gates
  stat 15406 with public flag 2431 (`0x1428cd422..0x1428cd47f`); this server supplies the condition from its ES model.
  Panel publication, `/suppression` and `/spellhit` share that result and the existing 250 ms condition refresh.
  Same-area resurrection sends its own restored stat snapshot: a pre-death tick cache must not retain the dead
  snapshot after ES refills. The native death/aura-clear/checkpoint sequence restored all three suppression keys.
  The effect is not hard-capped, matching PoB. Conditional effect stats (`...while_on_full_energy_shield`,
  `...if_not_suppressed_recently`, per-hit/per-bark) are not modelled yet. Chance above 100 is overcap
  (`SpellSuppressionChanceOverCap`), but the effective chance is still 100. The passive
  `spell_suppression_chance_is_lucky` rolls twice and keeps the better roll (PoB `suppressRolls`, effective
  `1 - (1 - p)^2`); an unlucky roll (`p^2`) is modelled for the dev probe but has no passive stat yet.
  `/suppression` shows the chance, effective chance, effect and roll mode; `/suppression_luck <lucky|unlucky|off>` forces
  the roll for testing, and `/spellhit <type>` rolls it. There are no monster spell hits yet, so this is a dev probe and a
  preparation for monster spells; `spell_damage_%_suppressed` effect modifiers and suppression-adjacent effects are not
  modelled.
- **Block / Spell Block** (`CharacterStats`, `DamageModel`): passives' `additional_block_%` (attack) and
  `base_spell_block_%` (spells) are summed, with `maximum_block_%` / `base_maximum_spell_block_%` raising the default
  75% maximum up to PoB's `BlockChanceCap = 90` (`src/Modules/Data.lua`; `Misc.lua` has the two 75 bases). The totals
  follow `CalcDefence.lua`: `round((base + flat) × (1 + block_chance_+%) × more)` for attack and
  `round(flat spell block × (1 + block_chance_+%) × more)` for spells, then floored at 0 and capped at the
  per-type maximum. An equipped
  shield adds `ShieldTypes.Block` (22 for the Twig Spirit Shield) to attack block, and the shield-specific passives
  (`shield_block_%`, `dual_wield_or_shield_block_%`, `block_chance_%_while_holding_shield` and their spell equivalents)
  apply only while it is equipped. Staff passives (`staff_block_%`, `additional_staff_block_%`,
  `spell_block_with_staff_%`, `spell_block_chance_%_while_holding_staff_or_shield`) apply with a staff; dual wielding
  adds the inherent 20% attack block and the dual-wield block/spell-block passives; bows use their own
  `with_bow_additional_block_%` / `spell_block_with_bow_%`. A blocked hit deals only its blocked share, 0 by default
  ([20](20-damage.md#damage-taken-from-hits)).
  Monster melee uses attack block; `/blockhit` tests attack/spell block and `/block` prints both chances. The character
  panel's attack row is `attack_block_%` with `uncapped_attack_block_%` in parentheses; a separate spell block row is
  drawn only when `display_spell_block_chance` is non-zero, so `ClassAttributes` sends both display stats. The Block
  Mastery effects (`PassiveSkillMasteryEffects.dat`) add +2 maximum attack block, +2 maximum spell block, 20 life and
  20 mana on a block, or +1% spell block per 5% attack block; the last uses the final capped attack block and is applied
  after the shield base. **Versatile Combatant** (`keystone_versatile_combatant`) reduces both maxima by 10% and adds
  2% spell block for each 1% of attack block above the reduced maximum (uncapped attack block minus maximum). **Glancing
  Blows** (`keystone_glancing_blows`) doubles both chances, a 100% more before the maxima (PoB ModParser), and adds its
  65% to the blocked share. Projectile block and other on-block triggers are not modelled. Lucky block
  (`base_block_luck`, `attack_block_luck`, `spell_block_luck`) uses `1 - (1 - p)²` (PoB CalcDefence); Svalinn's unique
  item modifiers themselves are not supported yet.
  A shield's local `local_additional_block_chance_%` adds to its `ShieldTypes.Block` base, and `local_no_block_chance`
  (Kongming's) removes it.

### The player's debuffs on monsters: passive enemy auras and taunt

- **Passive enemy auras** (`PassiveBuffAuras.EnemyAurasFor`, §10e). Each applied enemy aura's buff goes on every
  hostile living monster within its radius of the living player (0x1c1, the player as source) and comes off (0x1c2)
  when it leaves, dies, the node goes or the player dies; the blind aura shows the `blinded` buff instead (§12,
  Passive blind aura).
- **Pride's enemy buff** (BuffDefinitions 1331 `player_physical_damage_aura`) sends no stat-value words. A read-only
  probe of the running 3.29.3b client (2026-11-07) found `row+0x7c=0`, `row+0x7d=1`, and three entries at `row+0xdc`.
  The native `0x141fe6090` instructions test only `+0x7c` before reading value words; `+0x7d` is not this predicate.
  The earlier fifteen-word interpretation was incorrect. The counted list immediately follows the optional header;
  gameplay's Pride ramp is computed on the server.
- **Taunt** (`TauntLocked`). Every warcry taunts the hostile monsters within its radius when its cast ends (wiki
  Warcry: base radius 6 m, 60 cells, grown by area of effect), the Basalt Flask within its 30 cells. 3 s (wiki
  Taunt), raised by `taunt_duration_+%`; a new taunt replaces the player's older one; a death of the monster or the
  player ends it. BuffDefinitions 408 `taunted` shows it with its time left (flags bit1). The row is IsRecovery
  (+0x7c), so its 0x1c1 carries its two GrantedStats values: `taunt_target_id` (the player) and `is_taunted` 1.
- **Intimidate and Unnerve** (`HitDebuffs`). A player hit that lands on a living monster rolls
  `chance_to_intimidate_on_hit_%` (plus `attacks_intimidate_on_hit_%` for an attack) and `chance_to_unnerve_on_hit_%`
  (plus `chance_to_unnerve_on_hit_with_spells_%` for a spell), with `Random.Shared`; Grattus Signet's
  `spells_inflict_intimidate_on_crit` and `attacks_inflict_unnerve_on_crit` inflict them on a critical strike. Each lasts
  4 s from the latest hit that inflicts it (poedb: "Intimidate Enemies for 4 seconds on Hit"). `intimidated` (733) and
  `unnerved` (1412) show them with their time left, like the taunt; neither row is IsRecovery, so they carry no values.
  An intimidated monster takes 10% increased damage from attack hits and an unnerved one from spell hits (poedb), added
  to its `base_damage_taken_+%` in `MonsterTakesMitigated` and the hit's ailment damage, not in burns. Not read: the
  weapon-local chance, "Nearby Enemies are Intimidated" auras, the full-life, curse, block and warcry sources, minions'
  chances and Intimidate's stun duration stat.
- **Blind on hit** (`HitDebuffs.BlindRoll`). The same hit makes one roll for the sum of `global_chance_to_blind_on_hit_%`
  (the Blind support's 10%), `attacks_chance_to_blind_on_hit_%` for an attack and
  `%_chance_to_blind_on_critical_strike` on a critical strike. Blind lasts 4 s (poedb: "base duration of Blind is 4
  seconds") × (1 + `blind_duration_+%`/100) from the latest hit that inflicts it (`SpawnedMonster.BlindedUntil`), and
  `EnemyDebuffsTick` shows it with the `blinded` buff (179) and its time left, like Intimidate. `Game.Blinded` counts
  it, so it has the aura's effects above. Not read: `blind_effect_+%`, the weapon-local chance
  (`local_chance_to_blind_on_hit_%`, on the panel only), `cannot_be_blinded` and `avoid_blind_%` on monsters (no
  Blind source checks them), the conditional chances and minions' chances.
- **Withered on hit** (`HitDebuffs.WitherRoll`). The same hit makes one roll for `withered_on_hit_for_2_seconds_%_chance`
  (items, the weapon tree) plus Withering Touch's `withered_on_hit_chance_%`. A stack lasts the support's
  `support_withered_base_duration_ms` or else 2 s, divided by (1 + `wither_expire_speed_+%`/100) for the Eldritch gloves'
  "expires slower". Each gives 6% increased chaos damage taken × (1 + `withered_effect_+%`/100), up to 15 stacks with
  their own ends; a 16th replaces the one ending first (poedb Withered: 6%, "stacking up to 15 times"; the replacement is
  not checked). It adds to the monster's increased damage taken on the chaos part of a hit in `MonsterTakesMitigated`
  and on chaos damage over time in `MonsterDotTaken`. `EnemyDebuffsTick` shows the `withered` buff (506, IsRecovery:
  `chaos_damage_taken_+%` and `is_withered`, sent as one stack's value and 1) once, with the stack count and the time
  the last stack has left, again when either changes. Whether the client wants one instance per stack instead is not
  checked. A monster with `immune_to_wither` takes none. Not read: the weapon-local chance, the target's
  `withered_effect_on_self_+%`, Wither the skill, the auras and the conditional sources.
- **Where it runs.** The player tick (`RunPlayerTick`, 250 ms, not while paused) calls `TickPassiveAuras`, which
  does `EnemyDebuffsTick`; the step works at the send gate, so a removed monster gets no buff. The auras come from
  the allocated nodes at each step, `taunted_enemies_damage_taken_+%` from the stats last sent
  (`PlayerStatsWithCleared`). Each monster keeps the increased damage taken they give ([20](20-damage.md) §4).

### Blade Flurry

The 3.29.3c `ChargedAttackChannelled` action (0xaf62) places its acquisition centre 22 cells along
the aim from the actor (`0x141d07390`). While held, `0x141d07340` adds one stage before the scan up to
the skill's virtual maximum. The hit circle is 14 cells around the chosen opponent (`0x141d075b0`).
Release copies the last acquisition centre. Its scans widen from 22 to 28 cells (`0x141d06d50`).
All three radii use the skill's radius scale. The release copy runs one scan for each stage reached
(`0x141d06d10`), spaced by 25 ms after a 10 ms initial delay. The client's chosen contacts have a
70 ms visual lead. The seeded selection weights nearby enemies and lowers the weight of repeated targets.

The player's ordinary and Incision channels use the gained stage for each hit. Their release strikes
use the completed stage's damage or critical modifiers throughout. The area publishes the count on
the current charged attack stat and buff row 640 while held.

### Charged Dash projection and release

The 3.29.3c client uses action `0x2d76` for both gems. The plan at `0x141d093a0` applies separate 60-cell radial and 90-cell path limits using `skill_travel_distance_+%`. The path update at `0x141d09a40` records wave centres every 10 cells. A release before the projection stops copies those recorded centres. A stopped projection also records its endpoint. The contact radius at `0x141d09f80` grows with travel distance and can add a separate final-contact bonus. Native wave copies start at `0x141d09110` and their sampled contacts advance about one area frame apart.

The predictive client turns the active projection when the server sends `0x01ad` for the changed aim. The shared release action locally tries to teleport either gem. The server sends its authoritative landing (`0x01b7`) immediately after the finish (`0x01ae`). The normal gem can step back from the projection endpoint to a legal standing cell; the Projection gem's authoritative landing is its current cell.

### Cyclone area updates (2026-10-25)

`/set_aoe` sends the increased-area input, but Cyclone's visual also needs the final
`active_skill_area_of_effect_radius` in its granted skill record. The Gateway now computes and sends
that radius together with its base for Cyclone/CycloneAltX. The hit-radius calculation uses the same
base selection and `SkillArea.Radius`, so visual scaling and hit selection agree on the next cast.
Turning the override off resends the character's own modifiers and the newly calculated radius.

The exported Cyclone stat set has no explicit base radius. Use 16 cells for these two variants,
matching [Path of Building's skill definitions](https://github.com/PathOfBuildingCommunity/PathOfBuilding/blob/dev/src/Export/Skills/act_dex.txt);
an explicit positive base stat takes precedence. Other skills keep their existing data/fallback base.
Client evidence: `0x1414b37a0` reads final radius stat 0x4876 to scale its cyclone effect; the shared
cyclone path `0x141d45f80` also reads 0x4876 (or the base 0x4875 in its conditional-radius path).
Other area skills' effects read 0x4876 as well: every skill whose record has a base radius (0x4875) also gets its final
radius, the one its hit uses (`SkillRadius`). Without it Ice Nova's nova drew nothing (live 2026-10-30).
Increased area is not increased radius: +300% area changes radius 16 → 32, +0% restores 16 without
other modifiers. Tests cover this calculation, spell-area exclusion, explicit bases and the fallback.
Ordinary Cyclone and Tumult add the granted skill's increased area per cell of extra melee strike
range to the same area calculation. Tumult's action at `0x141d47fd0` reads the entity's current stage
stat (0x24de) and applies the skill's radius per stage (0x24df) before the radius scale. The area publishes
the entity stat as the stages gain or decay. The supported client places each stage's radius before the
area multiplier, so the granted skill record projects the un-staged base.
Live visual verification after restarting Gateway is pending.

**Follow-up after live failure:** sending only 0x4875/0x4876 did not change the rendered channel.
The live hit radius did change (24 → 42 cells after `/set_aoe 300` on the test character), so that
was insufficient evidence for visual scaling. The conditional-radius helper `0x14193efd0` reads
`total_skill_area_of_effect_radius_+%_including_final` (0x1591) on its normal branch and the
aggregated `skill_area_of_effect_+%` (0xd7), rather than the base input 0x1b5, on its conditional
branch. Cyclone's skill record now carries both derived values as well. +300% increased area is
+100% radius before other modifiers. Compute all outputs from the original inputs before writing
the aggregated 0xd7, to avoid counting 0x1b5 twice. The server's hit calculation still uses the
original input stats. `Cyclone area:` log lines record the transmitted base, radius, area increase
and radius scale. Live verification of this follow-up is pending.
Checked against the disassembly (2026-10-25): the conditional branch of `0x14193efd0` reads only 0xd7, never
0x1b5, so the record's aggregated 0xd7 is not counted twice; its more multipliers are 0x1670, 0x16ee and 0x28d7.
Its caller `0x14193f1f0` adds `active_skill_base_radius_+` (0x16c4) to the base itself, so the record carries the
base without it, as the server's `SkillArea.Radius` adds it to its own base.

## 13. Auras and reservation

**Persistent toggles (2026-10-25).** CharacterSaves.ActiveAuras stores stable GrantedEffects Ids,
updated transactionally on every successful manual toggle; a missing gem suspends runtime effects and retains intent.
On login/area connection, LoadProgress restores progress and evaluates usable gems first, then resolves
saved aura ids to fresh skill and source/recipient buff ids when town and caster restrictions allow them.
It recalculates pools with the restored bonuses and initializes the fresh connection's mana to the unreserved amount.
SendPlayer restores both buff records, so ground art, top-left icons and skill-bar indicators return.
An absent/unusable gem skips that aura without discarding saved intent; it can return after requirements are met.
Remembered restoration clamps reservation/current mana rather than rejecting saved intent for transient affordability.
Old saves without ActiveAuras start empty.

**Expanded activation (2026-10-25).** Determination (buff 142), Grace (143), Discipline (148),
Anger (149), Hatred (150), Wrath (151), Zealotry (1272), Malevolence (1274) and Envy (828)
now use the same toggle/reservation/source-and-recipient lifecycle as the original eight auras.
RequiredMana checks the uncapped total before adding an aura; ReservedMana remains capped for display.
Previously clamping before validation made the insufficient-reservation check unreachable.
Determination and Grace add their level/quality-based flat and more defences, including Iron Reflexes.
Anger/Envy supply added attack/spell damage, Hatred feeds gain-as-extra conversion, Wrath adds attack
lightning damage and more spell lightning damage, Zealotry supplies spell crit and more spell damage.
Spell added damage uses the gem's damage effectiveness. Malevolence's more DoT affects the implemented
Righteous Fire burn; its duration stat is published.
Discipline now contributes flat ES to the authoritative pool and its existing recharge-rate increase to recovery.
General DoT skills and Zealotry's conditional consecrated ground remain separate work.

**Source and recipient pair (2026-10-25).** Sending only the source fixed ground art but the live
client stopped showing top-left aura icons. Each self aura now owns two buff instances of its
BuffDefinitions row: a source with bit0 art and explicit display state 0 (bit5), and an ordinary
received buff with default display state 2 and bit3 skill association. The source is sent first;
both ids are removed on toggle-off or gem removal and restored on area entry. The server retains
one Aura record, so reservation and bonuses are counted once. Top-left recovery awaits live confirmation.

**Caster visuals (2026-10-25, awaiting live verification).** BuffVisuals' EPKFiles1 is the common
`affected_player.epk`; EPKFiles2 holds each aura's own art (Clarity, Vitality, Precision, Haste and
the four Purities). `0x14160a390` selects `m_AuraEffectPack` (row +0x20/+0x28) when Buff +0x30
is nonzero, otherwise `m_EffectPack` (+0x10/+0x18). AddBuff bit0's first byte (+0x76) becomes
that field via `0x141e0a880` and `0x141e098f0`. `auraSource: true` sends the complete bit0 group
`u8 1, u32 0, u8 0, u16 0` before other optional fields. All supported self auras use this on
activation and restoration; recipients and other buffs retain their existing default. These aura
rows have no MiscAnimated3 ring, so the nonzero marker only selects their EPK art; a radius-scaled
ring will require its actual radius rather than this marker. The skill-bar association is independent.

**Passive-granted skills.** A passive's PassiveSkills.dat `GrantedEffectsPerLevel` (the Hardmode column in Ruthless)
grants its skill at that row's level (`PassiveGrantedSkills`, ordinary and ascendancy nodes alike). The Gateway lists it
after the socketed gems in `GemSkillEffects` and `SupportedSkill`, keyed in `GemSkillIds` by a synthetic host
(`0xFFFF0000 | node`, socket 0), so its id is as stable as a gem's. It has the row's level, quality 0, no supports and
no requirements (gem-level and gem-quality bonuses raise gems only), and it casts, reserves, saves and ends through the
gem paths above. The skill record carries no item, so the client gets the same record as for a gem of that level.
Only self auras with an `AuraCatalog` effect are listed for now: a granted minion or other skill has no executor yet,
and listing it would offer the player a skill that does nothing. The Paladin's Paladin Aura options use it
([Paladin](../game/paladin.md)).

**Worn-item active grants.** An item mod's `GrantedEffectsPerLevelKeys` reference exact GrantedEffectsPerLevel rows.
`WornGrantedSkills` resolves those rows through GrantedEffects and preserves their effect id, level and
ActiveSkills `IsManuallyCasted` value. Doryani's Delusion references GEPL 28267, level-30 Purity of Lightning;
Severed in Sleep and United in Dream reference GEPL 47391, level-25 Envy; Aul's Uprising references GEPL 47390,
level-15 Envy. These Mods rows have no nonempty `GrantedEffectRuthless` override, and GemEffects has no HardMode
alternative for these effects, so the referenced rows remain authoritative in both data modes.
For a Mods row whose `GrantedEffectRuthless` list is nonempty, HardMode uses those GEPL rows instead and otherwise
keeps the normal list. The corrupted Determination and Grace controls select GEPL 17798/17486 and effects
`DeterminationHardMode`/`GraceHardMode`; Standard keeps 17758/17446 and the normal effects.
Socketed gems, worn grants and passive grants share one ordered source list for `GemSkillIds`, `GemSkillEffects`,
`SupportedSkill` and admission. A worn grant's stable key is its host item and synthetic host-local source slot, so it
does not collide with an active gem, a passive node or the same effect on another item. Ordinary support gems in the
granting host support its active skill independently of link groups; their own level and quality apply, while active
gem-level/quality bonuses do not raise the grant. SupportsGemsOnly supports such as Empower, Enhance, Enlighten,
Spellslinger, Automation, Autoexertion and Eclipse are excluded from non-gem grants.
Only manually cast worn effects with an existing executor are published. Trigger-only rows stay available through
`AllWornGrantedSkillsOf` for their future trigger owners, and unsupported beast/aspect/Madness/Unhinged/Aegis grants
remain out of the Actor list. A supported aura keeps its host identity in `AuraCatalog.Aura`; removing or inactivating
the source ends it without refilling mana, while a still-valid same-family gem or worn host keeps the saved intent and
takes ownership. A source with no alternative clears that spent intent so equipping another same-effect item does not
resurrect it. Area entry and relog restoration still enumerate current sources and reject stale ids.

**Triggered passive skills.** A granted triggered skill has no bar use and is never listed, since it runs from its trigger.
The one with an executor is Summon Elemental Relic, from Paladin's Elemental Valiance and the ordinary Guardian's
Unwavering Crusade (19641), which have the same buff and grant.
Its trigger is the node's ally buff template (`PassiveBuffAuras.AllyAurasFor`, targets `[1, 2]`) carrying
`can_trigger_summon_elemental_relic_on_nearby_ally_kill_or_on_hit_rare_or_unique`.
Ruthless reads `BuffsHardmode` only for a row with `HasHardmodeAlternate`, as for the stats; other rows keep
`PassiveSkillBuffs` (their `BuffsHardmode` is a copy or empty).
The hit and kill paths (`ApplyMonsterHitLocked`, the default attack, Righteous Fire's burn) call
`TriggerElementalRelicLocked` under the Monsters lock. It rolls the skill's chance stat, spends the skill's cooldown
through `SingleUseCooldown` (with cooldown recovery) and queues the summon for the minion step.
Tests replace `PlayerMinions.Random`.

**Owned minions** (`PlayerMinions`, `PlayerMinions.cs`). A minion is a monster made by `SpawnMonster` with
`friendly: true` (Positioned team 0) and the stats `is_player_minion` and `is_semantic_minion` 1 on its Stats component.
The client reads these two to know the player's minion (the link-target filter 0x141bfaf20).
`Player.Minions` keeps each one's skill, kind, end time, aura on the owner and death explosion, under the Monsters
lock. `StartPlayerMinions` runs `PlayerMinionsTick` every 100 ms of game time:

- A minion whose time is up dies (hide its life bar, 0x1b1 life 0) and explodes; its body goes (0x2bd) 1 second later (`PlayerMinions.cs` adds `now + 1`). Only `Summons.cs` uses `SummonBodySeconds` (21 * `Program.TickSeconds`, for golem bodies).
- The owner's death or the loss of the granting passive kills it without an explosion; with the passive lost, the
  living owner's links to it end without killing him.
- The queued summons are made, with the owner's `minion_maximum_life_+%` as the monster's `maximum_life_+%` and his
  `base_minion_duration_+%` added to the skill's increased duration (Path of Building: CreatesMinion skills).
- A minion with a teleport (RelicTeleport) beyond its aggro range (MaxAgroRange) jumps next to the owner (0x1b7, as
  `/mob_tp`): the monster AI follows only within that range.
- Each minion's aura goes on the owner (0x1c1, the minion as source) while he is within its radius, and comes off
  (0x1c2) when he leaves it or the minion ends. Its raw stats join the owner's stats (`MinionAuraStats`, unscaled by
  his aura effect; his own aura of the same family wins when it is at least as strong), and the stats are sent again.

The explosion hits the hostile monsters as the minion's hit (`ApplyMonsterHitLocked` with `allyAt`): the player's
hit-recently and on-kill charges do not count it, while experience and items do (`MonsterKilled`, `byMinion`).
The player's area skills and default attack skip friendly monsters. The instance save leaves minions out, so they never
come back; an area change or a logout ends them with the connection. Monsters do not attack minions.

**Link skills** (`LinkSkills`, `LinkSkills.cs`). A link gem's cast (`CastLink` from `CastGemSkill`, on any cast
route) links one target at the end of its cast time: the aimed object when it qualifies, else the nearest one. The
target must pass the client's filter (0x141bfaf20): within (100 + `link_skill_range_+%`) × 80 / 100 cells and, with
`link_skills_can_target_minions`, one of the player's living minions; there are no party allies. The link sends the
gem's source buff on the player and its target buff on the target (0x1c1), and `number_of_active_links` in 0x1b3, which
the client's aura effect (0x142829960) and `PassiveBonus` read for `non_curse_aura_effect_+%_while_linked`.
`LinkSkillsTick` runs after `PlayerMinionsTick` in every minion step. It pays the links' `mana_cost_per_minute` (GEPL
CostTypes 7) and breaks every link when that cannot be paid. It ends a link with its duration or after 4 s out of range,
and kills the player through `PlayerDied` when a linked target died or ended. The beam effect is not sent. Rules,
evidence and limits: [Paladin](../game/paladin.md#link-skills).

- **Reservation is in the data.** `GrantedEffectsPerLevel` has `ManaReservationFlat` and
  `ManaReservationPercent` (permyriad: `5000` = 50%); `SkillCatalog.Reservation` reads them. Standard
  auras reserve 50%, Purity of Fire/Ice/Lightning and Discipline 35%, Heralds 25%; Clarity, Vitality and
  Precision reserve flat amounts at level 1 (34, 28 and 22). No separate table is needed.
- **Reservation on the wire.** Both the initial Life component and every S→C 0x1b1 carry flat points and
  basis points separately for Life and Mana. The client adds `ceil(max × bp / 10000)` to the flat field
  (`0x1401f2340`). Sending the total in that field counts the percentage twice.
  In PoB's `CalcPerform`, flat and percent reservations are divided by
  `1 + mana reservation efficiency / 100`, the percent is rounded to two decimals per skill, and the total
  is `ceil(maximum mana × total percent / 100) + flat`. The maximum mana is unchanged; current mana is
  capped at `maximum - reserved`.
- **Activation.** The client sends an aura as a normal self/ground gem cast (C→S 0x24/0x25); the Gateway
  toggles it instead of paying a mana cost. The buff row comes from `AuraCatalog` (Purity of Elements 144,
  Purity of Fire/Ice/Lightning 145/146/147, Clarity 155, Vitality 153, Precision 1293) and is sent with
  S→C 0x1c1 with the player as source and the skill id as the source skill. A second cast removes it with
  0x1c2. The buff visual is the row's `BuffVisuals` (the `player_auras/...` EPKs); the server also sends
   the final stats, because the client derives none of them. The skill-bar indicator uses the buff's separate
   skill association (0x1c1 flags bit3): **u16 BE ActionTypes HASH16, then u16 BE server skill id**.
   The Gateway sends it for activation and when restoring auras on area entry. Removing the buff removes
   the association. The full action hash comes from GrantedEffects.ActiveSkill → ActiveSkills.ActionType
   → ActionTypes.HASH16; it must not be masked to the basic-action id.
   Client `0x140ad2150` draws `AuraFrame` and the rotating `AuraCircle` when `0x141e147e0` finds an
   IsSkillBuff whose +0x48/+0x4a match the skill's +0x40/+0x42. Reader `0x141fe6090` reads the action
   hash into message +0x74 and skill id into +0x72; `0x141e14d80` copies them to buff +0x4a/+0x48.
   The mandatory source skill (+0x60) alone does not satisfy this check. Automated wire/lookup tests
   cover the change; live icon verification is pending.
   Banners use a separate branch in `0x140ad2150` (3.29.3d): it finds `has_placed_banner` (row 2482),
   matches its source to the local player, and compares counted-list element 0 to the displayed skill id.
   These rows are not `IsSkillBuff`; the ordinary bit3 association does not activate their frame.
   Each planted skill has a separately tagged marker with `List = [skillId]`; its end removes only that marker.
   The aura received from the pole is independent of this owner-only marker.
   **Correction to the earlier notes:** 0x25f in `0x140ae1e80`/`0x140ae52a0` refers to Elemental
   Overload (BuffDefinitions row 606, returned one-based by `0x14245b6a0`), not an aura UI event or a
   network opcode. Sending a standalone 0x25f packet is invalid and is not needed for aura indicators.
  Tempest Shield (row 112, `TempestShieldBuff`) additionally requires a two-word counted list: art variation,
  alternate-shield flag. `0x1417a9410` dereferences `Buff+0x80` and its second word before any length check;
  `0x1417a9e70` passes the first word to MiscEffectPacks variation lookup. Empty-list activation reproduced
  an access violation at `0x1417a945f`. The base shield visual uses `[0, 0]`.
  Both the source and received buff instantiate this behaviour and require the list, even with source display disabled.
  Activation, active revalidation, and retaliation bolts enforce `ActiveSkillTypes.RequiresShield`.

  Temporal Rift (row 1915, `ChronomancerBuff`) also dereferences its list immediately: `0x141f83180`
  allocates the sample ring from word 0, and `0x141f832b0` reads the interval in milliseconds from word 1.
  An empty list reproduced an access violation at `0x141f831b1`. The server uses `[42, 100]`, retaining
  41 samples over four seconds; these sampling parameters are server choices, not captured retail traffic.
  Both source and received buff packets carry these two words. Its level-scaled `base_cooldown_speed_+%` stays
  skill-local (with `TemporalRiftCooldownSpeedPlusPct` scoped), 20% quality grants `debuff_time_passed_+%`, casting
  waits its unmodified 250 ms cast time, and recall broadcasts `PlayerLifeUpdate` when life changes.
- **Implemented effects.** Purity of Elements/Fire/Ice/Lightning add their resistances; Clarity and Vitality
  add their flat regeneration; Precision adds flat accuracy and increased critical strike chance; Haste adds
  attack, cast and movement speed. Generic
  `non_curse_aura_effect_+%` / `aura_effect_+%` and the Reservation mastery's self-aura effect scale the
  values; reservation efficiency comes from `base_mana_reservation_efficiency_+%`,
  `base_reservation_efficiency_+%` and the mana/global efficiency stats. `AuraCatalog.Bonus` and `RawStats`
  apply these to `Pools` and `CharacterStats`.
  Determination and Grace use the integer aura-scaling rule for both flat and more inputs.
  At level 20 with 50% aura effect, Determination supplies 1539 flat Armour and 73% more Armour;
  Grace supplies 2317 flat Evasion and 43% more Evasion.
  Their Ruthless variants have no flat defence and supply 88% more at the same level/effect.
  Quality changes area rather than these values.
  Aura and Basalt/Stibnite more factors multiply without rounding the combined percentage first.
  For example, 73% more and 20% more retain factor 2.076 until the final defence total is rounded.
  The integer input rule follows the pinned PoB reference below; other aura families retain their existing policy.
  Discipline grants 60 flat ES at level 1 or 217 at level 20, plus 30% increased ES recharge rate.
  Ordinary quality changes area of effect only.
  Its flat ES enters after equipment ES-to-Life conversion and receives Intelligence and global ES increases once.
  Shield-only increases and exclusions do not affect this global aura source.
  Aura effect truncates Discipline's integer flat ES and recharge increase before their character-wide calculations.
  This follows pinned PoB `16de4b82` `CalcPerform.lua:2462-2474` and `ModStore.lua:56-92`.
  For example, 217 ES with 50% increased aura effect supplies 325 flat ES; 30 recharge with 5% effect supplies 31.
  Exact official aura-effect arithmetic is unmeasured; this is the accepted 3.29.x reference rule.
  Pool assignment updates ES capacity without refilling it, clamps current ES when the aura ends, and feeds the
  same published maximum, damage absorption and recharge calculation.
  Raw aura-stat publication saturates instead of overflowing when combined with a large independent source.
  Native checks on an INT-200 Witch matched 84 ES at level 1 and 304 at level 20, with 257/734 mana reserved.
  Level 20 with 50% aura effect supplied 325 flat ES and 455 maximum ES; adding 100% global ES gave 780.
  A 40 fire hit changed current ES from 84 to 44 without Life loss, followed by delayed recovery at 2184 per minute.
  Native toggle, quality, gem-host, conversion, shield, town and death controls passed.
  Both fixture characters retained identical inventories and remembered intent across a Gateway restart.
  Pride is the enemy aura: its buff (BuffDefinitions 1331) goes on every hostile living monster within the aura's
  radius (base 40 cells plus the gem's `active_skill_base_radius_+`, 50 at level 20, scaled by the player's
  `base_aura_area_of_effect_+%` and the gem's quality), and the monster takes its
  `physical_damage_aura_nearby_enemies_physical_damage_taken_+%` (19% at level 20) rising linearly to `_max` (39%)
  after 4 seconds in the aura. Aura effect scales both ends. The ramp is kept per monster and resets when it leaves
  or the aura ends; `MonsterTakesMitigated` applies it to the physical part of every hit and `MonsterDotTaken` to
  physical damage over time. The buff is removed with the aura, the monster's death or the player's death.
  Live 2026-11-01: a level-20 Pride in a helmet showed `Auras: Pride (0 flat, 50%)`, the Rhoa received `0x01c1` with
  BuffDefinitions 1331, and `0x01c2` removed it when Pride was toggled off; death cleared both.
- **Additional reservation systems.** Heralds, Banners, Blasphemy curse auras, party/minion auras, Purity of Elements'
  full elemental ailment immunity (including `ImmuneToScorch`, `ImmuneToSap`, and `CannotGainBrittle`), and the
  Reservation masteries are now implemented; remaining gaps are tracked in `Agents/status/skills-and-combat.md`.
- **Life reservation.** GEPL `LifeReservationFlat` / `LifeReservationPercent` share the active aura's source identity
  with Mana reservation. A character stat paired with `base_skill_no_reservation` on the skill's `ActiveSkills` row
  waives both pools. Otherwise `base_skill_reserve_life_instead_of_mana` moves the Mana reservation to Life.
  Worn `life_reserved_by_stat_%` is permanent while its item qualifies (Midnight
  Bargain rolls 30), while Life reservation efficiency reprices skills per skill before summation. Full maximum Life
  remains `Pools.Life`; the owner exposes a separate unreserved cap used by payment, leech, flask/recovery, level,
  resurrection and wire publication. Proposed aura sets use a pure budget check; invalid or over-capacity sets are
  refused or retired before clamping current Life, retaining a living minimum. Removing a reservation releases the cap
  without adding current Life. Malachai's Awakening no-Life and Clear Mind no-Mana rows feed supported spell hits;
  Ivory Tower adds Energy Shield from the final reserved total.
- **Dev check.** `/auras` prints each aura's Mana and Life flat/percent reservation, reserved and unreserved pools,
  item versus skill Life reservation, both efficiencies and aura effect. Every player 0x1b1 Life update and the initial
  PlayerObject carry the same reserved Life. Area changes recreate the player object, so `SendPlayer` puts the running
  auras' buffs back on it.

## 14. Character panel sums

The panel's 387 rows depend on 357 virtual stats and 134 nonvirtual ones. A matching source name or a historical
native run does not make a virtual stat complete; each needs its sources, consumers and lifecycle traced.

Whaletooth Bangle's owner duration is projected by the phreciaascendancies mod (`GameEvents.DerivedStats`) in `CharacterPlayerStats`:
`skill_effect_duration_+%` gains the signed per-ten-Strength value (key 2817) for each complete group of ten final Strength.
It adds to ordinary raw duration once per rebuild, after attribute resolution; explicit final-stat overrides win.
The resulting stat reaches the normal player/GrantedSkill stat publication without changing message layouts.
Enduring Cry consumes that duration in its paid recovery interval, including compatible linked duration supports.
Its base 2500 ms becomes 3175 ms at 272 final Strength with Whaletooth, retaining the Power-based recovery rate.
Native paired recovery totals, expiry Life correction, transfer and cleanup are in
[Antiquarian](../game/antiquarian.md#strength-duration-and-stun).
Other skill/summon lifetime engines remain separate.
See [the ascendancy scope and lifecycle checks](../game/ascendancies.md#whaletooth-bangle-duration-stat).

The character panel (CharacterPanelStats.dat, 387 rows) reads mostly virtual stats that the server computes; the client
derives none of them (§4). Passives and item mods give the base form (`base_stun_recovery_+%`) while the Stun Recovery
row reads `stun_recovery_+%`. `PanelStats` (issue #75) lists, for about 150 display stats, what each one sums: the display
stat's own value (Haste gives `cast_speed_+%` itself), its base form and the unconditional combined stats that apply to
it:

| Display | Also counts |
|---|---|
| `avoid_ignite/chill/freeze/shock_%` | `avoid_all_elemental_status_%` (Avoid Elemental Ailments) |
| `self_*_duration_-%` (ignite, chill, freeze, shock) | `self_elemental_status_duration_-%`, minus `base_all_ailment_duration_on_self_+%` |
| `virtual_ignite/chill/freeze/shock/scorch/frostburn/sap_duration_+%` | `base_elemental_status_ailment_duration_+%`, `base_all_ailment_duration_+%`, the per-element ailment duration, `chill_and_freeze_duration_+%` |
| `virtual_chill/shock/scorch/frostburn/sap_effect_+%` | `non_damaging_ailment_effect_+%`, `cold_` / `lightning_ailment_effect_+%` |
| `chance_to_freeze_%`, `chance_to_shock_%`, the ignite chances | `chance_to_freeze_shock_ignite_%` |
| `reduce_enemy_fire/cold/lightning_resistance_%` | `reduce_enemy_elemental_resistance_%`, `base_penetrate_elemental_resistances_%` |
| `cast_speed_+%` | `attack_and_cast_speed_+%` (also counted in attack speed) |
| `attack_speed_+%_per_frenzy_charge`, `cast_speed_+%_per_frenzy_charge` | the matching `base_` coefficient and `attack_and_cast_speed_+%_per_frenzy_charge` |
| `life/mana_leech_from_*_damage_permyriad` | the elemental leech for fire, cold, lightning; life also `horrible_ugly_life_leech_from_*_damage_perhundredthousand` ÷ 10 |
| `virtual_life/mana/energy_shield_leech_speed_+%` | `life_mana_es_leech_speed_+%` |
| `virtual_endurance/frenzy/power_charge_duration_+%` | `charge_duration_+%`, `base_charge_duration_+%` |
| `virtual_block_recovery_+%` | `block_recovery_+%`, `base_stun_recovery_+%`, raw `stun_recovery_+%` |
| `life/mana/energy_shield_gained_on_enemy_death` | the matching `base_` amount and `*_gained_on_enemy_death_per_level` times actual player level |
| `virtual_flask_duration_+%` | `flask_duration_+%` and `flask_duration_+%_per_level` times actual player level |
| `display_skill_increased_item_rarity/quantity_+%` | `base_item_found_rarity/quantity_+%` |
| `virtual_trap/mine_throwing_speed_+%` | `trap_and_mine_throwing_speed_+%` (mine: `mine_laying_speed_+%`) |
| `minimum/maximum_*_damage_to_return_to_melee_attacker` | `*_damage_to_return_to_melee_attacker` (both ends) |
| `extra_damage_taken_from_crit_+%` | − `base_self_critical_strike_multiplier_-%` |
| `virtual_total_main_hand/off_hand_impale_on_hit_%_chance` | general + attack-only + that hand's local chance, capped 0–100 |
| `virtual_total_spell_impale_on_hit_%_chance` | general + spell-only chance, capped 0–100 |
| `intermediary_combined_action_speed_+%` | − `action_speed_-%` |
| `cannot_be_stunned_by_spells`, `cannot_be_stunned_by_attacks` | flags of their own (the all-stun flag stays its own row) |
| `brands_per_target_limit` | `base_number_of_sigils_allowed_per_target` (the selected brand's own 1 plus "additional brand attached" sources) |
| `virtual_maximum_spirit_charges` | `maximum_spirit_charges` (abyss-jewel counting is not modelled) |
| `virtual_physical_damage_taken_per_minute_per_siphoning_charge` | the `..._if_have_used_a_skill_recently` coefficient |

Beyond the sums, `PanelStats.Defence` works the Defence tab's estimate rows out against the reference monster of the
character's level (DefaultMonsterStats `Damage` and `Accuracy`, as Path of Building's CalcDefence does):
`display_estimated_physical_damage_reduciton_%` is `DamageModel.ArmourReduction` (armour / (armour + 5 × damage))
plus the additional physical reduction (Endurance Charges, passives), capped at 90%; "increased Armour against
Projectiles" adds `physical_damage_reduction_rating_against_projectiles`, `armour_differs_against_projectiles` and the
projectile estimate; "additional Physical Damage Reduction against Hits" adds `armour_differs_against_hits` and the hits
estimate; `chance_to_evade_%` is 100 − the reference monster's hit chance (`DamageModel.EvadeChance`) plus flat
`chance_to_evade_attacks_%`, capped at 95%; `ward_delay` (milliseconds, `WardState.Delay`) shows with Ward;
`mana_recharge_rate_per_minute` is the energy shield recharge rate on maximum mana when
`energy_shield_recharge_apply_to_mana` is set (nothing in 3.29 applies recharge to Life, so that row stays blank);
`omniscience_for_attribute_requirements` is Omniscience × `attribute_requirements_can_be_satisfied_by_%_of_ascendance`.

The Offence tab's remaining rows: a dual-wielded attack (the default attack and attack gems) sets `skill_uses_off_hand`
and publishes the off hand's own `off_hand_accuracy_rating`, chance to hit (plain and evasive), `off_hand_attack_speed_+%`,
critical strike chance and multiplier and the twelve `off_hand_*_damage` ranges (`Modules/Core/Game/Player/OffHandPanel.cs`: the shared
character buckets with the off-hand item's local accuracy, critical chance and attack speed in the main hand's place,
and the gem's own flat/increased accuracy and critical increases; a gem's off-hand hit is the same supported hit swung
with that weapon). While dual wielding, Damage per Use, Damage per Second and Attacks per Second average the two
hands' own values (`DualWieldPanel`, as PoB's "AVERAGE" weapon-pass combination; the off hand swings its own
duration at `off_hand_attack_speed_+%`). `spell_effective_total_chance_permyriad_for_hit_to_be_critical` / `_double_critical` apply the luck
policy and the Assassin's `spell_critical_strikes_bifurcate` (`CriticalStrikePolicy.EffectiveChance`: 1 − (1 − c)²,
and c² for both rolls). A spell flagged `display_skill_deals_secondary_damage` (Vaal Detonate Dead) also fills the
`secondary_*` damage and critical rows; a flagged skill without spell base damage (Bear Trap, Herald of Ice) fills them
from its own `secondary_*_base_*_damage` with the generic, area and projectile buckets only, the skill's base critical
chance with generic increases and the critical-weighted Damage per Use (`Modules/Core/Game/Player/SecondaryPanel.cs`,
`SkillCatalog.SecondaryHitDamage`). `skill_show_average_damage_instead_of_dps` follows the skill's `base_` flag
(movement skills). The Bleeding / Ignite / Poison damage per second rows per hand, spell and secondary context are
`AilmentPanelStats` ([20-damage.md §3](20-damage.md#3-damage-over-time-and-ailments)).

`PanelStats.Compute` receives the actual character level from `Pools.Level`, clamped to 1–100, not a gem level or
an arbitrary `level` stat. Per-level sources multiply before integer division using wide intermediates; only the final
published sum saturates to the native integer range. All aliases read the same raw snapshot before any result is
written back. In particular, Block Recovery adds the raw direct and base Stun Recovery once; it does not add the
newly derived Stun Recovery total a second time. Stun Recovery already expanded from held charges counts once too.
The on-kill rows add their direct/base amounts and per-player-level amounts; this does not implement on-kill resource
recovery, maximum-pool percentage sources, prohibitions or other conditional operators. The signed flask-duration
sum is a display coefficient; actual flask use and local/global factor composition are documented in
[13-items.md](13-items.md#8-life-and-mana-flasks).

Selected aliases derive from one immutable raw character snapshot plus the qualifying skill/support's own raw
inputs: `skill_area_of_effect_+%`, `display_skill_increased_item_rarity_+%`, `virtual_minion_damage_+%`,
`reduce_enemy_fire/cold/lightning_resistance_%`, the eight main/off-hand penetration aliases, and twelve
ailment duration/effect coefficients described below.
The rarity sum includes direct/base item rarity and `base_killed_monster_dropped_item_rarity_+%`; the minion sum
includes increased `minion_damage_+%`, keeping support MORE separate. Previously derived actor aliases are not fed
back as source inputs. The completed signed sum clamps once and retains explicit zero after cancellation/removal;
a final developer alias replacement, including zero, replaces the complete selected sum.
Both `PlayerSkills` refreshes and `SendPlayer` initial/area-transition object creation pass the same raw values,
override membership and actual player level into `GemSkills`. The selected overlay runs after Cyclone's radius
calculation, preserving its separate base/radius inputs: actor area 20 plus real Increased AoE own 30 gives area 50,
radius 19 from base 16, and radius-percent 22; unlinking restores area 20/radius 17 without counting the alias twice.
Real linked supports cover AoE 20+30=50, minion increased 15+quality 10=25 and ordinary rarity 10+40=50.
The historical LocalExile tests additionally excluded Item Rarity Support's own40 in Ruthless; that private
mode-specific availability is outside this branch. Actor sources and explicit final
replacements still work. Requirement failure, incompatible supports, unlink/relink/removal, unrelated/default skill
isolation and repeated builds are covered. This changes selected publication; it does not add minion combat or
item-drop execution, and native validation of these aliases remains outstanding.

The three elemental penetration aliases previously inherited only the character's value even when a linked
support supplied more penetration to the hit calculation.
Real level-one Fire/Cold/Lightning Penetration supports each grant 20 through their matching base stat.
Character 10 plus support 20 now publishes 30; adding general elemental penetration 5 gives 35 in both the
selected record and the existing hit consumer.
Nine Gateway regressions cover all three elements, link/source removal, signed cancellation, explicit final
zero/replacement, support requirement failure/recovery and unrelated/default-skill isolation.
These pass within 29 focused tests on this branch; fresh native panel verification remains pending.
The eight attack-hand penetration aliases now also include their attack-only typed and elemental base sources.
Selected attacks recompute those sums from raw actor/skill values and each active hand's own local modifiers.
The immutable publication snapshot retains both local dictionaries so recomputation cannot lose them or read an
already-derived alias as an additional source.
General 10 plus elemental 5 plus typed attack 7 plus elemental attack 3 gives 25 for each hand and 15 for spells.
Six real-support lifecycle regressions cover selected Heavy Strike for all three elements, five pure regressions
cover attack-only and local scope, and one real-modifier Gateway case preserves main 6/off 9 while excluding an
inactive weapon's 30; removing either active modifier or unlinking the support restores the corresponding values.
These are automated publication checks; native formatting remains unverified on this review's changes.
The player/own `cannot_penetrate_or_ignore_elemental_resistances` flag now explicitly clears all nine elemental
aliases, including zeros in the actor projection, while leaving the two chaos hand aliases intact.
Removing the flag restores the source totals. Explicit developer replacements retain their existing final priority.
Real Elemental Penetration support contributes its non-base elemental input (14 at level one), composing with
actor 10 and direct elemental 7 to show 31; attack-only 5 raises each hand alias to 36.
The combat consumer now reads these non-base general inputs and the attacking weapon's local inputs separately;
[20-damage.md](20-damage.md) records scope, timing, contact tests and remaining off-hand/conditional mechanics.
Decision: publish explicit elemental zeros when blocked, because a sparse omission could retain an earlier raw
alias. The alternative of merely hiding the row would leave the underlying selected value incorrect.

Selected ailment coefficients now include qualified skill/support inputs for seven durations
(`virtual_ignite/scorch/chill/freeze/frostburn/shock/sap_duration_+%`) and five non-damaging effects
(`virtual_scorch/chill/frostburn/shock/sap_effect_+%`). The existing raw source formulas remain shared with the
actor projection. Level-one Unbound Ailments grants `base_all_ailment_duration_+% = 35` and
`non_damaging_ailment_effect_+% = 35`; character 10 plus support 35 now publishes 45 instead of 10.
Its separate 10% more ailment damage does not enter either increased coefficient.
Twenty-four real-support regressions first reproduced 45 expected/10 actual, then verify source/link removal,
unrelated/default-skill isolation, signed cancellation, explicit final replacements and repeated publication.
Reference: extracted `SupportUnboundAilments` stat set and local library `pob/skills/SupportUnboundAilments`
at PoB `16de4b82d57f1c0de6eb40f37143c32d4da36a02` (labelled 3.29.x fallback).
Decision: recompute these twelve established coefficient formulas from raw inputs. The alternative of treating
every ailment row as a simple sum would gloss over critical weighting, prohibitions, damage eligibility
and actual duration/rate calculation. Those mechanics and native validation remain separate completion work;
this publication correction does not implement ailment application or certify the whole ailment system.

Leech projection now includes all 24 scoped coefficient aliases and three recovery-speed aliases in selected
skills. Each scope adds the general any-damage source, its applicable typed/spell/attack source, elemental sources
for fire/cold/lightning, and shared physical-attack Life/Mana sources only in the hand totals. Despite lacking
"attack" in its ID, `life_and_mana_leech_from_physical_damage_permyriad` is explicitly attack-only in its description.
Both previously missing physical/chaos ES aliases
are emitted. Physical-attack hand totals add only that qualified hand's physical, combined Life/Mana and general
local inputs. Mana Leech Support's `attack_skill_mana_leech_from_any_damage_permyriad` enters attack scopes only.
The overlapping aliases are display totals, not independent coefficients to add together in a hit consumer.

Level-one Life/Mana Leech supports supply 200 permyriad; Energy Leech supplies 150. Real linked supports now
add those amounts, follow unlink/removal and requirements, and leave unrelated/default skills isolated. The
Energy Leech item metadata is `SupportGemEnergyShieldLeech`, while its effect is `SupportEnergyLeech`.
Selected per-hundred-thousand Life sources combine across actor/own inputs before dividing by ten; separate
truncation previously lost a 6+4 boundary. Final developer replacements retain their established priority.
Pinned PoB `16de4b82` supplies the three support stat sets and the general/elemental/typed/local descriptions
(`Data/Skills/sup_str.lua`, `sup_dex.lua`, `sup_int.lua`, `Data/StatDescriptions/stat_descriptions.lua`).
Scope composition follows those descriptions; current native getter/formatting parity remains unverified.
Decision: derive each total once from raw sources rather than summing overlapping derived aliases or rounding
actor/support fractions separately. Ordinary active leech now consumes raw qualified sources at accepted contacts
and uses separate instance duration, total recovery and cap rules (damage §5b). Ghost Reaver converts independent
Life-source grants to ES and applies its cap/recharge effects. Conditional sources, other conversions,
skill-specific recovery-speed ownership and native validation remain open in the review ledger.
The owner now publishes actual leeching/full-ES conditions and refreshes selected skills when they change.
Energy Leech's full-ES MORE damage and quality increased damage while ES leeching use distinct buckets, with
real support/unlink and accepted projectile controls. General/resource/attack/physical leeching hit-damage sources
use the same live flags; expiry inspection preserves pending recovery. See damage §5b for decisions and remaining scopes.

Selected impale chance now recomputes all three virtual totals from the raw actor, own support and each hand's
local snapshot. Real Impale Support grants attack chance 60: actor 10 gives selected 70 while the actor/default
remain 10 and spell chance remains zero. Qualified local weapon modifiers 15/17 produce main 85/off 87 without
including the inactive weapon. Completed sums clamp to 0–100, and explicit final developer overrides retain
their normal priority. Unlinking, source removal, incompatible spell support and repeated reads are covered.
The old projection from attack chance into the general `impale_on_hit_%_chance` is removed: it erased source
scope and could make attack-only inputs apply to spells/secondary hits. Decision: use raw scoped inputs in combat
and recompute final display aliases, rather than feeding final aliases back into calculations. Native rendering,
critical-only spell chance presentation and the remaining conditional sources are still open; see §3a of the
damage module for the actual hit implementation and evidence.

`PanelStatDefaults` adds eight exact native `Character.ot` values to the original actor sources before derivation:

| Native stat | Inherent value |
|---|---|
| `base_total_number_of_sigils_allowed` | 3 |
| `chance_to_deal_triple_damage_%_per_brutal_charge` | 3 |
| `stun_threshold_+%_per_brutal_charge` | 10 |
| `ailment_damage_+%_final_per_affliction_charge` | 8 |
| `non_damaging_ailment_effect_+%_final_per_affliction_charge` | 8 |
| `elemental_damage_taken_goes_to_energy_shield_over_4_seconds_%_per_absorption_charge` | 12 |
| `physical_damage_%_to_add_as_cold_per_brine_charge` | 4 |
| `physical_damage_%_to_add_as_lightning_per_brine_charge` | 4 |

Item/passive additions enter once, repeated snapshots start from the original sources, and explicit developer
replacements, including zero, keep precedence. Native AdditionalBrand +1 and Brand Equity graph 64355 +2 give actor
limit 6; a compatible linked Foulgrasp contributes its own +2 for selected limit 8.
`SkillCatalog.EffectStats` supplies `skill_is_brand_skill` from native ActiveSkillType Brand, row 64 / FlagStat 8740,
only for the selected Brand. Fireball/default attack do not receive an actor-wide Brand gate.
The five special-charge values remain per-charge coefficients, independent of held counts and maxima.
The corresponding special maximum gates are described in §15; defaults do not implement Brand attachment/cap
enforcement or special-charge gain, expiry, combat effects or resource recoup.
Automated cases cover native sources, both modes, real support compatibility, explicit zero and source removal;
combined results are below and new native checks remain pending.

The added-base critical, native-default/mirror and selected-alias changes pass 93 new cases (52/19/22 respectively),
plus 95 existing focused controls, for 188/188 with no skips. Fresh full suites pass Gateway 3803, Core 648 and Data 37:
4488 freshly rerun cases, all passing without skips. The current diagnostic hook recorded six actual unobserved
disposed-NetworkStream task faults, all `MonsterKilled` at `Modules/Core/Game/Combat/Combat.cs` through
`Program.Send` (`Program.Connection.cs`); 385 first-chance records are separate from that fault count.
No diagnostic errors, text truncation or cap hit occurred, and no captured fault names a new operator path.
Passing suites therefore do not establish fault-free background execution.
Native validation of the defaults/mirrors and selected aliases remains outstanding; the bounded critical slice is in §5.
The historical G14/full 3710 and native results below do not validate these new operators or certify all 387 rows.

The four elemental self-duration reduction sums also subtract the unconditional raw
`base_all_ailment_duration_on_self_+%` source (wire key 17087). Native Harsh Lessons, PassiveSkills row 2598 / graph
27623, gives -20 in both modes and therefore adds +20 to each reduction. Typed, elemental and all-ailment sources
combine once; an increased self-duration source gives a signed negative reduction. Explicit final developer
replacements, including zero, still take precedence in the Gateway. This fixes the four declared numeric sums,
not ailment execution. Ring-slot keys 17088/17089 need actual left/right-slot selection and remain separate;
adding both as global sources would incorrectly cancel them. Other ailment families and conditional ES delay
also remain separate work. All 14 new pure/Gateway cases pass within the combined 53/53 focused batch, followed
by full Gateway 3710/3710 with no skips. Prior unchanged Core 648/Data 37 runs remain applicable (4395 applicable
cases, not 4395 newly rerun cases). The full-run diagnostics retain five actual unobserved disposed-stream task
faults: four `MonsterKilled` and one `NotifyMonsterHit` → `AreaSkillHit` → `LaunchProjectile`. No captured fault
mentions the new self-duration/flask-effect paths; passing tests do not mean fault-free background execution.
Native verification of these new operators remains outstanding.

The preceding panel/source batch covered actual level changes, real modifier identities, source qualification,
removal, explicit overrides, signed values and repeated builds in both modes. Its integrated panel/flask validation
passed 55 new and 80 existing focused cases, full Gateway 3657/3657, and Core 648/Data 37 (4342 applicable cases).
Those earlier results and native observations below do not validate the newly added self-duration operator or
subsequent flask-effect resolver. Their new automated results are stated separately above; no complete-387-row
or new native-coverage claim is made.
The combined native assessment contains 40 completed controls: 22 complete PASS and 18 complete zero controls
UNPROVED. The passes comprise 12 positive flat/level-source cases at actual levels 10, 20 and 100 in Standard and
Ruthless, six utility-duration uses and four Life-recovery uses. All positive source cases match the six fixed fields:
combined Block/Stun Recovery, the three on-kill amounts and the flask-duration coefficient. Across the six panel
fields, including clearing/restoration/relog transitions and retained observations, 138 verdicts are VERIFIED and
42 UNPROVED. Both Defence zero fields remain UNPROVED in all 18 zero controls; several Misc zeros remain UNPROVED
too. Missing callbacks or hidden rows never establish rendered zero. Actual duration/recovery values and the original
one-integer Life publication boundary are recorded in protocol 13 §8. Earlier failed readiness/vendor observations
remain preserved; these controls do not establish complete on-kill or block-animation mechanics.

Life/Mana Regeneration per Second and the corresponding native recovery inputs share `PanelStats`' calculation.
Flat plus maximum-pool percentage sources receive separate regeneration and recovery increases.
Ordinary prohibitions stop the matching resource; source removal clears its previously published total.
Ten native controls matched the published totals to actual recovery, clearing and relog.
Regeneration conversions, named conditional modifiers and specialised more factors remain separate.
See [20-damage.md](20-damage.md#5-continuous-resource-updates-2026-10-24) for the sources and evidence boundary.

**Energy Shield Regeneration per Second** (`CharacterPlayerStats`, issue #75) reads
`total_energy_shield_recovery_per_minute_from_regeneration` (client key 1058, `0x422`).
The native `ESRegen` row divides this per-minute total by 60.
The Gateway sends `EnergyShield.RegenPerMinute`, the same calculation the recovery loop applies, rounded to an integer.
It combines flat and maximum-ES percentage regeneration, then increased regeneration and increased recovery.
The total excludes recharge, including while the native prediction input combines both recovery sources.
Removing the source or prohibiting regeneration sends zero; an explicit `/set_stat` display override keeps precedence.
Native checks at 14 maximum ES received 120/minute from flat regeneration, 137 with 120%/minute added,
and 246 with 50% increased regeneration and 20% increased recovery.
The Defence panel rendered the flat input as 2 per second and removed the row when regeneration was prohibited.
During recharge a separate 60/minute control stayed at 60 while the prediction input changed from 60 to 340.
Clearing the sources and relog both restored zero.
See [20-damage.md](20-damage.md#player-energy-shield-2026-10-25) for supported ES mechanics and prediction limits.

**Main hand / off hand rows** (`main_hand_…` / `off_hand_…`, `virtual_total_main_hand_…`) add the global stats and that
hand's item's own local stats (`HandLocalStats`: active rows 2/3 only; inactive rows 14/15 contribute none):
`local_chance_to_bleed_on_hit_%`, `local_poison_on_hit_%`, `local_attacks_impale_on_hit_%_chance`,
`local_chance_to_blind_on_hit_%`, `local_fire/cold/lightning/chaos/elemental_penetration_%`,
`local_stun_threshold_reduction_+%`, `local_life/mana_gain_per_target`, `local_life/mana_leech_from_physical_damage_permyriad`
and `local_double_damage_to_chilled_enemies`. Spell and secondary rows use the global stats only (`spells_…` where the
game has a spell form).

**Damage rows from the hit the server swings with** (`PanelStats.HandDamage`, issue #75):
`main_hand_minimum_total_damage`, `main_hand_maximum_total_damage` and the per-type
`main_hand_minimum/maximum_{physical,fire,cold,lightning,chaos}_damage` are computed from
`Skills.UnarmedFor(ClassRow).HitDamage(stats)` after conversion, rounded down because the client shows whole numbers, and
sent with `skill_uses_main_hand = 1` — the client gates the rows on that flag, so the numbers alone leave them blank. Only
the main hand is filled, since the server attacks with it; an empty packet adds no rows.

**Critical- and accuracy-weighted hit averages (issue #75 review correction).** Ordinary main-hand attacks and selected
supported attacks/spells now weight `display_hundred_times_damage_per_skill_use` (2044) and
`hundred_times_damage_per_second` (679) by their current critical chance and multiplier. They use the same signed
luck policy as combat: probability `p`, `1-(1-p)^2` when lucky, or `p^2` when unlucky. Given that resulting critical
probability `c` and chance to land `h`, the mean multiplier per attempt is
`h * (1-c*h + c*h*criticalMultiplier/100)`. The inner `h` is independent critical confirmation; luck applies to
the critical roll before confirmation. Spells use `h=1`. Attacks use the normal reference monster's evasion at
the player's level and their ordinary/selected accuracy profile, including qualified raw cannot-evade sources.
Target Masteries stay out of this unconditional estimate. Ordinary main-hand normal/evasive chance aliases
also now respect cannot-evade. Explicit diagnostic chance aliases remain display replacements, not inputs to
this calculation. Critical prohibition supplies zero critical probability. Low-life/Focus/raw luck changes
therefore update the means without changing the noncritical minimum/maximum ranges. Hitless/suppressed packets
remain zero. Each supported skill uses its own critical support contributions, not the ordinary attack's values.

`SpellDamage.Display` is the shared hundredths formatter for all three paths. It retains fractional packet means
and the actual action duration until the final rounding, clamps negative results to zero and saturates values
above the native signed-int maximum. The selected constructors no longer calculate once with rounded APS/CPS
and then overwrite the same fields with a second calculation. Their rate parameter is now actions per second.
No per-hit or target random draw occurs during publication.

Decision: preserve the existing final precise-rate behavior while adding the critical policy already used by
combat. The alternative of multiplying the rounded displayed rate changes results at every rounding boundary;
the alternative of retaining precritical means continues to ignore real critical supports. Fractional means remain
continuous packet estimates, not the expectation of every integer damage-roll/rounding path.
[Mark_GGG's mechanics answer](https://www.pathofexile.com/forum/view-thread/1676002/filter-account-type/staff/page/1)
confirms tooltip DPS includes critical strikes and accuracy (the Lacerate/Double Strike answer). This correction
covers critical and reference-target accuracy/confirmation weighting; dual-hand and
multi-hit counts, cooldown/downtime, conditional more critical sources and damage-over-time DPS remain open.
Native validation is pending. The historical numeric observations below are precritical values from the older
implementation, not evidence for the corrected averages. Automated before-controls reproduce six omissions
across ordinary melee/bow, Cyclone, Caustic Arrow, Fireball and Ice Nova; source/luck/prohibition, actual rate,
hitless/support removal, fractional and overflow checks pass.

Pinned PoB `16de4b82d57f1c0de6eb40f37143c32d4da36a02`, `CalcOffence.lua:3146` applies hit chance after the
critical/luck calculation, and lines 3788–3801 weight the critical mean by landing chance and actual action rate.
This is an expected-damage reference, not native 3.29.3b rounding certification. Six additional before-fix
regressions reproduce missing attack weighting while a spell control passes. Nineteen added cases include
luck/bounds, real Additional Accuracy link/removal, local/global cannot-evade, diagnostic alias isolation and
unchanged spell/range outputs. The expanded focused run passes 55.
Decision: weight the critical bonus by both landing and confirmation, rather than applying accuracy only once
to the old critical mean or applying critical luck to the confirmation check. Keep the established normal
reference enemy and full-precision formatter instead of guessing target conditions or rounding intermediate
percentages. Selected gem attacks consume their own profile for both gameplay and these estimates;
per-use critical rolls are shared as documented above. Remaining source conditions and special repeats still require review.
[Damage §2h](20-damage.md#2h-ordinary-attack-evasion-and-critical-confirmation) records the source evidence,
snapshot/admission decisions, alternatives, parsed-contact controls and remaining native work.

**Selected attack-gem hit rows (#196)** (`SupportedHitInputsFor`, `AttackPanelStats`): main-hand total and per-type
ranges now use the same packet constructor as projectile and area attack combat.
The constructor scales local weapon and added damage with their separate level-aware coefficients (§9),
then resolves conversion/gain history and inherited modifiers together through `PlayerHitDamage`.
Supported rows use the same merged character/skill inputs as the hit and its captured ailment inputs.
Burning Arrow level one's two offsets of 18000 mean 280%, with 100% skill physical-to-fire conversion.
All twelve main-hand range fields are explicit and floored, including zeros for absent types after conversion.
`CharacterPanelStats` reads whole-number total keys 670/671, physical 279/280, fire 267/268, cold 263/264,
lightning 271/272 and chaos 275/276. These rows retain the existing main-hand and spell/secondary gates.
Per-use average (2044) and DPS (679) are hundredths; packet fractions are retained through the average. The
current final supported projection uses the exact action duration and critical weighting as described above.
Earlier standalone range tests use their explicitly supplied rates, while final publication uses the combat rate.
Copied-save GUI baseline: a 5-13 physical bow with Strength 14 showed 5-13 physical/total, per-use 9.18 and DPS 12.86
for both ordinary attack and Burning Arrow, while Burning Arrow already showed its corrected APS 0.98.
The preserved raw packet is 5.1-13.26; Burning Arrow resolves 9.18-23.868 fire, average 16.524.
Actual native checks now show 9-23 fire/total, physical zero, per-use 16.52 and DPS 16.19 at emitted APS 0.98.
Adding 5 flat cold attack damage showed cold 9-9, fire 9-23, total 18-32, per-use 25.52 and DPS 25.01.
An actual noncritical server hit dealt 24 damage to an 86-life Ash Harvester.
Clearing the added cold stat returned every cold field to zero and restored the 9-23 fire/total display.
Relog retained Burning Arrow's 9-23, per-use 16.52 and DPS 16.19; ordinary attack stayed 5-13 physical,
per-use 9.18, DPS 12.86 and APS 1.40.
The fixture is also regression-tested.
Those historical averages exclude critical weighting; the current correction is described above.
Accuracy, target mitigation, integer-roll expectation and downtime remain excluded.
Initial creation and refresh both pass raw `CharacterPlayerStats` plus the actual weapon into `GemSkills` separately
from inherited final display stats. Derived hand ranges cannot feed back into the packet.
Only attack gems receive this override; ordinary attacks, spells, non-attack actions and off-hand rows keep their
existing display paths. Supports, conditional mechanics, off-hand alternation and broader modifier-scope corrections
remain separate work. Existing character modifiers are preserved even where their weapon scope remains approximate.
Real catalog, packet/source-isolation, conversion, added-damage, flooring, absent-type and native-table tests pass.
Native skill selection, stat refresh/clearing and relog checks passed; equipment UI refresh was not separately exercised.
Local integration captures are `logs/attack-damage-burning-arrow-{default,added-cold,cleared,relog}.json`
and `logs/attack-damage-server-hit.json`; no extracted data changes are needed.

**Selected spell hit rows** (`SpellPanelStats`, issue #188): `spell_minimum/maximum_total_damage` and
`spell_minimum/maximum_{physical,fire,cold,lightning,chaos}_damage` come from `SpellHit.Resolve`, the same converted
packet used by projectile and area combat. Every spell range is written, including zeros for absent types and hitless
spells. CharacterPanelStats reads total keys 674/675, physical 261/262, fire 255/256, cold 253/254, lightning 257/259
and chaos 258/260 as whole integers, with `casting_spell` (438) required and
`display_skill_deals_secondary_damage` (1675) excluded. DPS (679), damage per use (2044) and casts per second (682)
are hundredths (the table's formatter 14), so range values must not be multiplied by 100.
For example, level-one Fireball's 9–14 with +12% spell damage gives a 10.08–15.68 packet: the range is 10–15,
per use is 12.88, and DPS at the emitted 1.33 casts/s is 17.13. These historical standalone averages exclude crit
and mitigation; final supported publication now uses the exact duration and current critical weighting above.
The same skill construction runs on initial player creation and subsequent refresh; character conversion inputs
are passed separately from the inherited final weapon/display stats. Attack and unsupported-action displays keep
their existing path.
Native panel/getter checks with a +12% spell-damage wand show Fireball 10-15 fire, 12.88 per use and 17.13 DPS,
and Freezing Pulse 10-15 cold, 12.88 per use and 19.84 DPS.
With 50% fire-to-chaos conversion and 20% fire gained as chaos, Fireball shows total 12-18, fire 5-7 and chaos 7-10,
15.46 per use and 20.56 DPS; an actual noncritical server hit dealt 14 damage.
Scorching Ray has twelve zero hit-range fields and zero DPS/per-use, also after adding 100 flat spell fire damage.
The same added-damage control gives Fireball 234-239 fire, confirming that hit-capable spells still receive it.
Automated packet, conversion, hitless, creation/refresh and table-format checks also pass.

**Rows that combine a pool with a stat** (`PanelStats.FromPools`): `projectile_attack_block_%` = attack block +
`additional_block_chance_against_projectiles_%`, `spell_projectile_block_%` = spell block + `base_spell_projectile_block_%`
(with `spell_block_differs_against_projectiles` 1, which shows the row), each capped at its maximum, and
`chaos_damage_over_time_resistance_%` (and its uncapped form) = chaos resistance +
`additional_chaos_resistance_against_damage_over_time_%`, capped at the chaos maximum. Each is sent only when its stat is set.

`PanelStats` does not independently evaluate conditional stats (while, if, per charge, against …); the explicit
player-level sources above and already resolved charge contributions use their supplied values. Flags (`cannot_be_frozen`, `immune_to_ignite`
…) are 1 when any source is set; "Immune to Ignite and Shock" sets both. Only non-zero values are sent; a sum that drops
to zero is cleared with the other stale stats (`PlayerStatsWithCleared`). A stat set with `/set_stat` keeps its value.
`cast_speed_+%` is now the total, so `CastSpeedPct` reads only it. Which combined stats count is from the game's
documented behaviour, not a capture; the signs of the crit-taken and action speed rows are not confirmed. Live
2026-10-20: `/set_stat base_stun_recovery_+% 30`, `avoid_all_elemental_status_% 20` and `base_cannot_be_frozen 1` show
on the Defence tab as Stun Recovery 30%, the four Avoidance rows at 20% and "Cannot be Frozen".

## 15. Endurance, Frenzy and Power charges

Issue #237, part of #75's Charges tab. Code: `Charges.cs` (state and limits), `ChargeGains.cs` (what grants them),
`ChargeEffects.cs` (what they do), `ChargeSession.cs` (one connection's charges at work), `ChargeBuffs.cs` (the HUD
buffs), `Modules/Core/Game/Combat/Resources/Charges.cs` (the Gateway glue) and `ChargePanelStats.cs` (the maxima).

- **Rules.** A charge lasts 10 seconds (poewiki's Charge page; Path of Building's CalcSetup `ChargeDuration` BASE 10;
  no game table holds it), × (1 + `charge_duration_+%` + `base_charge_duration_+%` + the type's own increase
  (`endurance_charge_duration_+%`, `base_frenzy_charge_duration_+%`, `power_charge_duration_+%`) +
  `frenzy_charge_duration_+%_per_frenzy_charge` × the Frenzy Charges after the gain) × (1 +
  `power_charge_duration_+%_final`), floored to milliseconds. Gaining a charge restarts the duration of every charge of
  its type, also at the maximum, where none is added, and all charges of a type expire together (poewiki). A grant can
  name its own duration (`ChargeEvent.Grant.DurationMs`): its charges last that long from the grant instead of the
  character's duration, while the cached limits and other grants keep the character's duration; zero or less gains
  nothing. The maximum is `ChargePanelStats`' (3 from Character.ot plus `max_*_charges`, the combined power-and-endurance
  mod and `maximum_frenzy_power_endurance_charges`; verified on the native Charges tab with all three
  baseline rows at `0 / 3`); the minimum is `base_minimum_*_charges` +
  `minimum_frenzy_power_endurance_charges`, at most the maximum, and is always held; a gain adds on top of what the
  character has (Path of Building: max(charges, min(maximum, minimum)); poewiki: the maximum takes priority). A lower
  maximum (an item taken off) removes the charges above it at the next step: the session observes the limits and the
  periodic stats whenever the character's stats are worked out (`ChargeSession.Observe` in `WithCharges`), and nothing
  polls them. "% chance that if you would gain … Charges, you instead gain up to maximum" is
  rolled on every gain. Time is the connection's game clock, which stops while the game is paused.
- **Special maximum publication.** The three native Domain 1 mirror modifiers, Mods rows 26064–26066, publish
  Brutal from completed Endurance maximum, Affliction from completed Frenzy maximum and Absorption from completed
  Power maximum only while their corresponding `maximum_*_charges_is_equal_to_maximum_*_charges` flag is present.
  They run after standard maximum derivation, so explicit final standard replacements, including zero, are visible;
  explicit final special replacements also keep precedence. Removing a flag publishes a zero special maximum and
  clears the removed raw flag without retaining a stale native gate. Real modifier fixtures resolve unequal standard
  maxima 4/5/6 and cover independent removal/recovery and zero overrides in both modes.
  The formulas follow pinned PoB `16de4b8` `CalcPerform` with exact native source identities, as a labelled 3.29.x
  fallback; every official virtual getter has not been independently traced. Combined automated results are in §14;
  new native checks remain pending. This bounded publication leaves standard held state/gains unchanged; the
  current counts and effects of the three converted types are the next bullet, and Spirit/Abyss-jewel counting is
  not implemented.
- **Converted charges** (Brutal, Affliction, Absorption; 2026-10-29). The three Domain 1 unique mods
  `gain_brutal_charges_instead_of_endurance_charges`, `gain_affliction_charges_instead_of_frenzy_charges` and
  `gain_absorption_charges_instead_of_power_charges` (`Charges.ConversionFlag`) are these charges' only 3.29 player
  sources. While the flag is held (observed with the limits, `ChargeSession.Observe`), the held Endurance / Frenzy /
  Power charges *are* the special type (pinned PoB CalcPerform: special = standard count, standard = 0): the held
  state, limits, gains, expiry and area carry stay the standard type's. `ChargeEffects.Expand(converted)` gives the
  standard per-charge and "with no / any … charges" stats zero charges of the type and the `Special` rules the count:
  `chance_to_deal_triple_damage_%_per_brutal_charge` → `base_chance_to_deal_triple_damage_%` (the hit's gambler roll)
  and `stun_threshold_+%_per_brutal_charge` → `stun_threshold_+%` (the stun chance; every stat `PerCharge` expands is
  excluded from `PlayerHitRecovery.UnsupportedStat`, `ChargeEffects.Expands`, Frenzy's stun recovery included),
  with `PanelStatDefaults`' coefficients counted. `ChargeEffects.DamageMore(ailment: true)` multiplies damage with
  ailments by `ailment_damage_+%_final_per_affliction_charge` × `current_affliction_charges` (the ailment panel rows;
  no server path applies player ailment damage yet). `Display` sends `current_brutal/affliction/absorption_charges`
  and `minimum_*` (under `modifiers_to_minimum_*_charges_instead_apply_to_*_charges`) and zero on the standard rows;
  the HUD uses BuffDefinitions 1757 `brutal_charge`, 1758 `affliction_charge`, 1759 `absorption_charge` (whose
  `Current_StatsKey` is `current_*_charges` itself) and swaps the buff when the flag changes. Live 2026-10-29 with the
  flags set by `/set_stat` (rows, buff swap and the swap back). Not modelled: the non-damaging ailment effect per
  Affliction Charge and the Absorption recoup (no consumer); no conversion unique is defined yet (#60).
- **Brine Charges** (Tidebreaker; `BrineCharges`, `ChargeSession.Brine.cs`). Each Endurance Charge gain rolls
  `chance_%_to_gain_brine_charge_instead_of_endurance_charge` once for the whole gain (multi-charge gains such as
  Enduring Cry grant either all Brine Charges or all Endurance Charges, never a mix; "up to maximum" gains such as
  Replica Farrul's Fur or Unflinching grant the missing Endurance Charges, at least one). Held charges live in
  `Charges.State.Brine` beside Endurance Charges, with the same maximum and the duration of the gain they replace and
  no minimum. A Brine Charge gain is not an Endurance Charge gain ("recently", sharing, "on reaching maximum"). Each
  charge held adds the two `PanelStatDefaults` coefficients to `physical_damage_%_to_add_as_cold` and
  `physical_damage_%_to_add_as_lightning`.
  None are gained while Endurance Charges are Brutal Charges. Stats: `current_brine_charges` and
  `virtual_maximum_brine_charges` (BuffDefinitions 30 `Current_StatsKey` / `Maximum_StatsKey`; 3.29
  `CharacterPanelStats` has no Brine Charge rows); HUD: BuffDefinitions 30 `brine_charge`. Rules: ReminderText 445 and
  the poewiki pages Brine Charge and Tidebreaker.
- **Blood Charges** (Reap; `Modules/Core/Game/Combat/Resources/BloodCharges.cs`). A player cast, including a triggered
  cast, gains one charge when it hits enemies and all of them survive. A marked enemy's death takes a charge from its
  caster. Lethal Reap hits settle once in `AreaSkillHit`. The maximum is Character.ot's
  `maximum_blood_scythe_charges` 5 (PoB Misc.lua) plus the raw stat (the Reap enchantment). Each charge held is the
  skill's own `blood_scythe_damage_+%_final_per_charge` (15%, +0.25 per quality) more damage on its hits, its debuff and its
  Offence rows (the hit's raw packet is scaled, so the ranges, ailment rows and per-use rows agree), and
  `blood_scythe_cost_+%_final_per_charge` (20%) more Life cost, one multiplier of value × charges (pinned PoB act_str.lua).
  Rows: `current_blood_scythe_charges`, `maximum_blood_scythe_charges` and `show_blood_charge_info` (1 while a socketed gem has the per-charge stat; the Blood
  Charges rows are gated by it); HUD: BuffDefinitions 1822 `blood_scythe_charge` with the count as stacks, re-sent on
  every change with `SendChargeStats`. The server currently holds them until spent, death or area transfer.
  Charge expiry outside Vaal Reap's temporary maximum remains open. Vaal Reap fills the raised maximum on a player
  cast. BuffDefinitions row 2194 displays the eight-second increase. Recasting refreshes it, and expiration clamps the
  held count to the normal maximum. Boiling Blood uses GroundEffects row 130 and samples enemies in its five-second
  area. Enemies keep taking the strongest applicable ground damage for four seconds after their last exposure.
- **Exsanguinate and Reap debuffs.** BuffDefinitions rows 1794 and 1823 present the physical damage debuffs.
  Exsanguinate has up to three applications with separate deadlines. The strongest active Reap application deals damage.
  Both use the levelled physical damage-per-minute stat and the monster's current physical damage taken.
  Blood tendrils use the gem's beam count and chain count. The cone currently uses a 30-degree half-angle.
  The chain search uses the 50-cell base and chaining range adjustment seen in the 3.29.3c beam travel calculation.
- **Death and area changes.** Death takes every gained charge at once (`PlayerDied`; BuffDefinitions `CancelOnDeath`
  on the three rows), so a pause or Resurrect in Town cannot keep them; the minimum stays. An area change (`Transfer`)
  hands the charges to the destination ticket with the time they had left;
  the new connection's ticker restores them and puts their buffs on the new player object, so loading does not count.
  A new login starts with none. Whether the official server keeps charges across areas is unverified: poewiki's Charge
  page says nothing about it. The rule is the one `CarryCharges` call in `Transfer`.
- **Gains** (`ChargeGains.Rules`): each source stat is its own roll of `rng.Next(100) < chance`; 100 and the "Gain a …
  Charge" flags gain without a roll, and a random type is drawn with `rng.Next(3)`. On kill:
  `endurance_charge_on_kill_%`, `add_frenzy_charge_on_kill_%_chance`, `add_power_charge_on_kill_%_chance`, the two kill
  flags, `power_frenzy_or_endurance_charge_on_kill_%`, the shield and dual-wield ones, and power and frenzy on killing
  a frozen enemy (`FrozenAtDeath`: the corpse kept a freeze, a spread or the killing hit's own, or shattered). On hit:
  `add_frenzy_charge_on_skill_hit_%` (the character's plus the used skill's), the rare-or-unique ones. On critical
  strike: power, endurance, melee endurance, frenzy, wand power, per enemy you crit. On non-critical strike: power,
  with claws or daggers. When hit: endurance, frenzy. On block: endurance, frenzy, attack-only frenzy, power,
  spell-only power, a random one. Over time (`ChargeGains.Periodics`): per second, every x ms (the body armour
  implicits), random every 6 seconds, each second if hit in the last 4 seconds, while stationary or moving (the walk
  estimate); not in towns. `gain_X_..._charges_per_second` carries the count, so a negative value
  takes charges away: Replica Fragility, Replica Pacifism and Replica Powerlessness store `-1` ("Lose an
  Endurance Charge each second") and lose one each second, never below the minimum; every other use of
  the stat is positive. Skills: the Frenzy gem's hit gives a Frenzy Charge once per use (ActiveSkills `frenzy`;
  it fires the weapon's projectile, and only the volley's first enemy hit counts), Flicker Strike's and Power
  Siphon's own on-hit chances count (Power Siphon's ActiveSkills text names a kill grant no 3.29 stat carries;
  its stats give 20% on hitting a rare or unique enemy), and Enduring Cry grants an
  Endurance Charge per 5 power (`endurance_charge_granted_per_X_monster_power_during_endurance_warcry`) of the hostile
  monsters within 60 cells grown by area (Path of Building's radius; power 1 normal, 2 magic, 10 rare, 20 unique) when
  its cast ends on the game clock, sped up by the player's and the gem's `warcry_speed_+%` and slowed by action speed
  (§10i); a later action does not cancel it (`cannot_cancel_skill_before_contact_point`).
  `warcries_have_infinite_power` makes the power 999999 (PoB's override): the grant reaches the maximum, and the
  regeneration stays at its 25-power cap.
  The combat code only enqueues events (`ChargesOnHit` at the default attack, area and projectile hits, `ChargesOnKill`
  in `MonsterKilled`, `ChargesWhenHit` in `MonsterSwing` and `/blockhit`); `RunCharges` rolls them every 50 ms, with
  the character's stats worked out outside the Monsters lock and only while events wait.
- **Effects** (`ChargeEffects`). Every character has Character.ot's per-charge stats (`Inherent`): 4% increased attack
  and cast speed and 4% more damage per Frenzy Charge, 4% physical and 4% elemental damage reduction per Endurance
  Charge, 50% increased critical strike chance per Power Charge (Path of Building's CalcSetup uses the same constants).
  They and the "per … charge" stats of passives, items and gems become, × the charges held, the stats the server
  already calculates with (`ChargeEffects.PerCharge`, added to the character's stat sources by `WithCharges`): attack
  and cast speed, critical strike chance and multiplier, increased and added damage, gain as extra chaos, resistances,
  armour, evasion, block, spell suppression, movement speed, accuracy, area, projectile speed, energy shield, life and
  mana regeneration, and panel sums (stun, cooldown, life on kill). The "with no Frenzy Charges" and "while you have
  any" stats follow the count (`Conditional`). The more damage per Frenzy Charge scales player hits once through
  `PlayerHitDamage`, including ordinary ranged and supported attacks, and Righteous Fire's burning separately
  (`ChargeDamageMore`). The physical damage reduction (with the
  passives' `base_additional_physical_damage_reduction_%`) adds to armour's and the elemental one applies after
  resistance, both capped at 90% (Path of Building's CalcDefence; `DamageModel.MitigatePhysical`, `DamageModel.Reduce`),
  for monster hits and the dev `/hit`, `/spellhit` and `/blockhit`.
- **Stats sent.** `current_*_charges` (the Charges tab's "x / y" rows, with `virtual_maximum_*_charges`),
  `actual_current_*_charges` (the buff rows' `Current_StatsKey`), `minimum_*_charges`, `current_removable_*_charges`,
  `additional_physical_damage_reduction_%`, `additional_elemental_damage_reduction_%` and the per-charge stats, which
  the per-charge rows read. A count change recomputes the pools and the walk speed and sends 0x1b3 and the skills'
  stats (the client swings and casts with the speed in its skill records), without the skill-bar work of
  `SendCharacterStats` (`SendChargeStats`).
  The Frenzy attack/cast speed rows publish the coefficient per charge, independent of the held count.
  Each includes its matching base coefficient and the combined attack/cast coefficient. Native Mods row 7236
  (`AttackAndCastSpeedPerFrenzyChargeUniqueBootsDex4`) supplies -4 to the combined coefficient, cancelling the
  inherent 4 for both rows. `WithCharges` already expands that raw source once for actual speed; display alias
  composition does not feed back into it. Seventeen selected automated cases (15 new) cover both modes,
  source removal, signed/zero replacements, held counts, typed composition and an explicit final zero.
  Eight native supplied-source controls verify owned player values, held-count speed, clearing and relog.
  Natural percentage formatting shows +4%, +6% and attack-only +5%; zero coefficients hide their rows, so
  explicit owned zero publication and visual suppression are distinct from a zero formatter callback.
  These raw controls do not equip the unique boots or establish official-server arithmetic.
- **The HUD** (live 2026-10-25). One buff per type: BuffDefinitions rows 28 `endurance_charge`, 27 `frenzy_charge` and
  29 `power_charge` (`ShowCount`; BuffVisuals 41, 40 and 42 with the BuffVisualOrbs `ChargeEndurance`, `ChargeFrenzy`,
  `ChargePower`), the player as its source. S→C 0x1c1 flags bit1 carries the time left (f32 seconds) and bit2 the
  count (u16, read after bit7's field and before bit3's). The icon at the top left shows the count from bit2 (a raw buff
  with 2 stacks and no charge stats showed "2") and a timer from bit1; without bit1 (minimum charges) it has no timer.
  The orbs circle the character. A change sends 0x1c2 for the old instance and a new 0x1c1. In towns the client draws
  no charge buff (Lioneye's Watch, the server's and a raw one alike); the server keeps counting the charges there.
- **`/charges`** shows each type's count, maximum, minimum, duration and time left; `/charges <type> <n>` sets a count,
  `/charges add <type> [n]` gains as a skill would (refresh, maximum chance) and `/charges clear` empties them. A stat
  set with `/set_stat` counts in the charge effects and limits too.
- **Not modelled.** Held state and gain/expiry for the charge types without a reachable player source here: Spirit
  and Siphoning (their maxima come only from abyss-jewel and Elder/Shaper item counts the server does not model),
  Blitz and Challenger (no 3.29 player source: their stats appear only in monster/mercenary skill stat sets), Brine,
  Divine, Crab and Celestial, beyond the three bounded maxima, the converted charges and the Blood Charges
  above; stealing charges (monsters hold none); expiry triggers that use a skill (The Eternal Apple's warcry);
  gains that need an attack's own freeze or ignite, a taunt, a knockback, close range, totems, mines, Vaal souls,
  allies or the Charged Traps/Mines supports; Malachai's Loop's self-shock; conditional maxima and minima (while
  affected by an aura, on low life, devotion, item-set counts); per-charge stats whose target the server does not
  calculate (damage over time multipliers, wand-only or one skill's damage, damage against low/full-life enemies,
  attack leech, elemental avoidance, the Flicker Strike enchantment's damage). The
  other gains, losses, triggers and maxima are `ChargeGains`, `ChargeTriggers`, `ChargeMaxima` and `ChargeScaling`.

**Discharge** and Discharge of Misery (`Discharge.cs`, `SkillHitPlan.cs`): per removable charge, Power adds
lightning, Endurance fire and Frenzy cold base damage, plus the gem's more area per charge. A use spends the charges
above the minimum once, shared by its Spell Echo repeat and kept by the quality chance; no removable charges deals
nothing. The skins are drawn by the client (`skill_art_variation`).

## 16. Rage

Generic Rage generation, loss, attack damage, transient ownership and native count/buff packets are implemented.
Skill lists prepared outside the send gate carry their resolved stat inputs, immutable equipped-item identities,
pools, life and skill cosmetics.
The gated snapshot reuses a list only while those inputs and the Rage value still match; otherwise it rebuilds from
current state instead of publishing old skill stats alongside a new character snapshot.
See [26-rage.md](26-rage.md) for inputs, primary evidence, versioned policies and the scoped native controls.
Automated parsed-dispatch coverage does not constitute native verification.

## 17. Live reference: ranged attacks on GGG's servers

Two captures of the retail 3.29.3b client on GGG's servers, made with an outside packet sniffer; the capture files hold
account data and are not committed.
On 2026-10-29: a level 1 Ranger with a bow, character creation, the Twilight Strand and Lioneye's Watch, about two
minutes, 30 default attacks and 15 uses of the starting gem.
On 2026-10-30: the same kind of character on the Twilight Strand, hit 11 times by Sand Spitters.

- **No arrow objects.** Over all 45 shots the server sent no `0x2bb` arrow and no `0x2bd` removal. A shot was the
  `0x1ab` echo, `0x1ac` and a `0x2bc` on the player at once, then `0x1af`, `0x1b3` and `0x1b1` on the target when it
  landed: the client draws its own arrows. The skill ids were `0x4000` for the default attack and `0x8002` for the gem.
- **`0x1af` on the player's arrow hits (43 hits):** the object header is the attacker's id, then a u32 that differs on
  every hit and u16 `0x0001`; the skill index byte is 2; the flags carry `0x0200` (main hand) on every hit, with
  `0x4201`/`0x4601` and `0x0001` (blood) for the default attack and `0x4204`/`0x4604` with `0x0004` for the gem;
  `0x0400` with a 300 ms stun on 22 hits, `0x0020` on 6 crits, `0x8000` once (meaning unknown). The damage code is 0
  or 8 (Physical, variation 0 or 1) for the default attack and 2, 10 or 18 (Fire, variations 0–2) for the gem; the
  kind is 3.
- **Hit timing.** The hit arrives 258 ms + 3.25 ms per cell of shooter-to-target distance after the echo, so the arrow
  flies about 308 cells/s (30 hits, 8–72 cells); delays fall on about 33 ms steps. The gem's hits fit 267 ms + 3.90 ms
  per cell.
- **Decoded since (§3.1):** S→C `0x1b4` went 27 times to the player only. It carries the attack's skill id (`0x4000`/`0x8002`)
  and a list of compact (stat key, value) pairs: it is a skill's stat update, not the shot's path.
- **Sand Spitters.** 0x20 registered `Metadata/Monsters/SandSpitters/SandSpitter12@1` (row 490); all 11 hits came from
  three of them (type `0xe63d7611`). No `0x2bb` was created around the spits, so the client draws the mortar too.
  Each spit is `0x1ab` flags `0x80` with the player as the target object and a real action sequence (`0x80bc`,
  `0x80bd`, …; the Spitter's skills there were `0x4000`–`0x4002`). Each hit is `0x1af` kind 3, flags `0x4201`
  (`0x4221` on the one crit), code 0, skill index 2, with the sequence of the spit that caused it.
  10 hits took exactly 4 life each and the crit took 5; the level 1 Spitter's table damage (`DefaultMonsterStats`
  level 1 `Damage` 4.99 × `DamageMultiplier` 120 = 5.99, ±20% `DamageSpread`) cannot give a constant 4, so the server
  computes or rolls this hit differently; how is open.
  A Spitter's spits were at least about 990 ms apart (its `AttackSpeed` 990), often 1–2.5 s.

## Open

- Monster attacks still land at half the attack time (the player's use the contact keyframe); "more" multipliers; energy shield (Righteous Fire's ES parts are ignored).
- A shared simulation loop remains open: `TickRate` bounds attack time, while hits use timers.
  Monster decisions use 50 ms of game time.
- Monsters use only their first granted effect; no ranged or spell skills, no monster skill choice.
- A damage model: armour, evasion, resistances, crits; the player's real life from level and stats.
- The death screen's bit4 and trailing fields (Sanctum and other modes).
- Skill record fields +0xc0/+0xc4 still have unproved semantic names.
- Projectiles: their height above the ground and model orientation (§10), collision, the explosion, the real
  skill → projectile link; damage for ground casts.
- Which slot option C→S 0x52 / 0x53's +0x2c mask is (§11).

### Aura lifecycle: town suppression and death

ActiveAuras records per-character enabled intent by GrantedEffects Id. LoadProgress restores every remembered aura whose gem is available, using fresh connection skill/buff ids. Restoration is not a new cast and does not drop saved auras when their combined reservation exceeds a transient mana pool; displayed reservation is clamped to maximum mana. New manual activations still validate the full reservation.

Campaign towns (WorldAreas.IsTown via WaypointCatalog) instantiate no aura runtime entries: no reservation, bonuses, source/recipient buffs, icons or floor effects. Saved intent stays untouched and restores automatically in hideouts, maps and campaign combat areas. Ground skill requests allow only Move in towns; gem/default attacks on objects and the shared gem cast entry point are refused there. NPC, stash and waypoint interactions remain available.

Skill removal suspends runtime effects without deleting enabled intent. A skill-list refresh resumes remembered effects when their gems become available again. Manual toggles update intent normally. Actual death paths end the runtime auras, stance and Petrified Blood before the death screen but keep their saved intent (current PoE: reserved skills persist through death); the player tick also handles death cleanup. Resurrection resets the per-death cleanup guard, and the next own-aura reconcile restores the remembered auras outside towns. Switching characters never changes another character's intent. Live lifecycle verification pending.

#### Aura restoration bootstrap correction

A real town/hideout round trip restored only Vitality despite saved Precision and Clarity. The log marked the body armour inactive because Precision needed 22 dexterity while initial pools still contained the class base 14. CharacterStatSources was checking socketed gems against stale/uninitialized pools while constructing those very pools, then disabling the entire item's global modifiers and all its gems.

Item activation now uses only the equipment's own requirements. Gem requirements remain enforced individually at socketing/casting against completed pools; an unavailable gem no longer suppresses its host armour, unrelated gems or their attributes. This removes the circular initialization gate on aura candidates. Restoration has no aura-count limit.

### Grace Period on combat-area entry

Each instance connection grants a fresh 60-second `grace_period` buff after creating the player and before
spawning monsters. WorldAreas.IsTown and owned hideout templates are excluded by this server's policy.
BuffDefinitions row 6 is visible, non-recovery, uses BuffVisuals row 8 (`invulnerability.dds`), and has
base_cannot_be_damaged / is_hidden_monster / in_grace_period and minion protection flags. Send ordinary
S→C 0x1c1 with a fresh buff instance and u68 holding IEEE-754 f32 **60.0 seconds** (0x42700000); remove once with 0x1c2.

GracePeriod tracks a per-entry deadline and initial cell using the pause-aware connection game clock.
The first actual grid step (including approach-to-object movement), expiry, skill/attack use or a successful
flask use ends protection. An idle/blocked move order alone does not remove it. Protection is checked at
hit time and ends immediately on movement/deadline even before the recovery loop sends the remove packet.
It cannot reactivate by returning to the starting cell. No state is persisted across connections.

While protected, the server grants immunity to every damage type, suppresses RF self-burning and outgoing
RF pulses, and prevents hostile AI targeting and pending monster hits. The only fighting minions (section 10h) need a monster's
hit to appear; cosmetic pets have no incoming/outgoing damage to protect.
GGG's [3.25.0 patch notes](https://www.pathofexile.com/forum/view-thread/3531661) explicitly identify the
Grace Period buff and protection from enemy targeting. The native buff metadata supplies the icon/name/stats;
the requested 60-second duration and town/hideout exclusions are server policy. See also the
[community mechanics reference](https://www.poewiki.net/wiki/Grace_Period) for action cancellation rules.
Automated coverage includes exact expiry, all exclusion combinations, native metadata/packet, one-step
movement and action cancellation. Real-client icon/timing verification is pending.

Grace Period countdown correction: packet +0x68 is copied by 0x141e0a880 to constructor parameters,
then by 0x141e098f0 to Buff +0x18 (initial duration) and +0x1c (remaining duration).
0x141e13b80 subtracts elapsed seconds multiplied by Buff +0x20 (packet +0x6c, rate default 1).
The omitted-duration default 0x14015a9b0 is float positive infinity (0x7f800000).
An integer 60000 was interpreted as a tiny subnormal float and immediately displayed 0:00.
The regression independently decodes the BE duration bits and checks float 60, rather than comparing two calls
to the same packet writer. Native icon was confirmed; corrected countdown awaits live verification.

### Brands, Snipe and General's Cry (3.29.3c client findings)

- **Brands (`ActiveSigil` buffs)**: `BuffDefinitions` rows `1218` (`conduit_sigil`), `1230` (`cataclysm_sigil`),
  `1547` (`magma_sigil`), `1548` (`immolation_sigil`) and `1549` (`trigger_sigil`) use `ActiveSigil` ctor
  `0x1415c6860` (`0x1415c68ee`, `0x1415c6a99`) and update `0x1415c6d60`, which read `buff+0x80` (`list`) entries
  `[0]` (`MiscAnimated` row `4478..4482`) and `[1]` (`0 = fadein`, `1 = chargeup_start`) unchecked. Every `0x1c1`
  for these buffs must include a 2-element `list`; omitting it dereferences null. `1551` (`magma_pustule`,
  `PenanceBrandCharge`) requires the maximum energy (20) in `list[0]` when updating the effect in 3.29.3d.
  HUD counters read `SigilDisplay` stats
  (`current_number_of_active_*_sigils`, `current_number_of_inactive_*_sigils`, `current_total_number_of_sigils`).
- **Snipe**: `BuffDefinitions` `1494` (`snipe_stacks`, `ShowCount`, `BuffVisuals` `1285` `snipe_stages`) displays
  channelled stages; unlinked releases fire `Metadata/Projectiles/ChannelledSnipeDefaultProjectile`.
- **General's Cry Mirage Warriors**: `Metadata/Monsters/MirageWarrior/MirageWarrior<Class>` (rows `8411..8417`)
  serialize with `NonBlocking` `Positioned` flags (`flags1 = 0x0a`, trailing `1` → `+0x1e6` bit `0x40`, matching
  `PetObject`) so the client never blocks player movement on the warrior's cell, and render via `BuffDefinitions`
  `1748` with `BuffVisuals` `1215` (`mirage_warrior_visual`).
- **Molten Strike and Zenith balls of Mirage Warriors and Tawhoa's Chosen** (server rule): they launch from the struck
  target only, none if it evades or blocks, even when other enemies are hit. If the sweep does not reach that target,
  they launch from the enemy hit nearest the aim. The player's extra Strike targets also launch balls; the mirages pick
  no extra ones.

### Channel release, action updates and combat deltas (3.29.3c client findings)

- **Channel end (`S→C 0x1ae`) and Divine Ire (`0x233f`)**: `0x141fe4740` ends held channels for predictive players,
  lockstep players, totems and channelled monster actions. Divine Ire release (`0x141d292d0` / `0x141d2a0c0`) reads
  live actor stat `0x233f` (`divine_tempest_current_number_of_stages`) and skips the beam when zero.
- **Flame Dash segment (`S→C 0x2c8`)**: `InstanceClientActionUpdate` (`0x141fe54d0`, Actor dispatch `0x14219be04`)
  carries `(u16 actionTypeHash, u16 skillId, u16 actionSequence, u8 detachId, blob16)`. Flame Dash's slot `+0x300`
  reader (`0x141478930` → `0x1414786c0` → `0x142196f20`) takes 20 LE bytes `(i32 x1, i32 y1, i32 x2, i32 y2, f32 duration)`.
- **Volcanic Fissure continuation (`S→C 0x2c8`)**: the first path starts at contact in the client. The continuation
  addresses the detached `VolcanicSlam` action (`0x5eea`, detach ID 2). Its reader `0x141bf05a0` takes a byte count,
  that many `(f32 x, f32 y)` world-unit points and an `f32` total world-unit length, all LE. At least two points
  start a new leg, and a count of zero by itself finishes the action.
- **Component updates (`S→C 0x2bc`)**: Shrine slot 20 (`0x1415e49f0`, index `7`) reads the creation layout
  (`0x141e3e0c0`, bit 7 claimed flag + `Shrines.dat` row) plus `u32 LE` taker object id; `GroundEffect` slot 20
  (`0x141e1ea90` → `0x141e1ead0`, index `2`) reads `(u8 state, f32 LE remainingSeconds)` (`<= 0` triggers `EndEffect`);
  `Beam` slot 20 (`0x1416710c0`, index `4`) shares the creation layout.
- **Combat/action deltas**: `S→C 0x00c6` (`0x141f99010`: `u32 itemId, u32 charges`), `S→C 0x0174` (`0x141f99e10`:
  `u32 inventoryId, u32 itemId, u8 result`, companion to `C→S 0x0057`), `S→C 0x00bb` (`0x1421a9480`: 1B `FreezeActions`
  bitfield), `S→C 0x00bc` (`0x1421a95d0`: `u8 active`, optional `u8 durationSeconds`), `S→C 0x01c9` (`0x1421afa00`:
  `u32 entityId, u16 soundEffectRow, u16 param`), `S→C 0x01ca` (`0x1421afcc0`: `MiscObjectSpawn`) and `S→C 0x02d9`
  (`0x1421b8d30`, table `0x1435e6c78`: `EntityVariantDelta` with raw LE tagged variants).
