# Phase 1 — monster skills (GrantedEffects): working notes

Wave: `Agents/docs/re/boss-wave-2026-12-03`. Task: `task-2`.
Client: `F:\LocalExile-RE-Database\Client\Game.patched.exe`, **3.29.3c, build 327984**.
The finding itself is in **`Agents/docs/re/monster-skills.md`**; this file holds the working tables.

---

## 1. Method

The extraction was already done (coverage report, `data/monster-contacts.json`,
`data/monster-takehit.json`) and was **not** redone. What this phase did:

1. Read the client's own action vocabulary out of the binary: every call to the string-keyed
   registrar `0x141947300` in `data/decomp.db` (`source_fts` over the decompiled bodies) →
   **1,312 registered names**, each with the address of its registration function.
2. Cross-checked that vocabulary against the client's own `ActionTypes` table
   (`F:/local exile/data/client.db`): **1,351 rows**.
3. Established the client's registry key: `ActionTypes.HASH16 == fold(FNV-1a(Id))` for
   **1,351/1,351** rows, `fold(h) = (h >> 16) ^ (h & 0xffff)`, FNV-1a with basis 0 and prime
   `0x1000193` — the algorithm in the registrar's own body.
4. Took the server's mirror for granted (`BossKits.IsUsable`, `MonsterKits.IsExcludedOrdinaryEffect`
   — both mirrored in `scripts/re/monster_skill_coverage.py`) and compared it, effect by effect,
   with the client's registry.

Scripts (all read-only on the client and on `client.db`; they write only into this directory):

| script | what it prints |
|---|---|
| `check_action_types.py` | the registered vocabulary vs the ActionTypes table; the two rows the server accepts and the client cannot play; the 347/2 disagreement |
| `check_kit_divergence.py` | per variety: the granted effects the client can play and the server drops |
| `check_kit_reasons.py` | the same, grouped by the reason the server drops them |

```
cd "F:\local exile"
$env:Game_CLIENT_DB = "F:/local exile/data/client.db"
python -I -X utf8 Agents/docs/re/boss-wave-2026-12-03/phase1-skills/check_action_types.py
python -I -X utf8 Agents/docs/re/boss-wave-2026-12-03/phase1-skills/check_kit_reasons.py
```

Data written here: `actiontype-registrations.json` (1,312 names → registration addresses),
`registrations-by-arity.json`, `kit-divergence.json` (per variety),
`kit-divergence-reasons.json` (per effect → reason → varieties).

---

## 2. The client's action vocabulary against the ActionTypes table

| | count |
|---|---|
| `ActionTypes` rows | 1,351 |
| names registered in the client | 1,312 |
| table rows **with** a registration | 1,303 |
| table rows **without** a registration | **48** |
| registered names that are not ActionTypes rows | 9 |

The 9 registered names that the table does not name:
`ActionRaiseZombie`, `EmptyActionLoopAttack2`, `EmptyActionLoopAttack3`, `EmptyActionLoopAttack4`,
`EmptyActionLoopAttack5`, `EmptyActionLoopSpell2`, `EmptyActionLoopSpell3`,
`EmptyActionLoopSpell4`, `EmptyActionLoopSpell5`.

### The 48 table rows the client does not implement

`Earthquake`, `DaressoSummonClonesSpell`, `EmptyActionSpellLoop2`, `EmptyActionSpellLoop3`,
`EmptyActionSpellLoop4`, `EmptyActionSpellLoop5`, `EmptyActionAttackLoop2`,
`EmptyActionAttackLoop3`, `EmptyActionAttackLoop4`, `EmptyActionAttackLoop5`,
`TranslateRotate`, `TranslateRotate2_`, `TranslateRotate3`, `TranslateRotate4`,
`TranslateRotate5`, `Flare`, `Advance`, `BlightPath`, `StrafeLeft`, `StrafeLeftFaceTarget`,
`StrafeRight`, `StrafeRightFaceTarget`, `AbsolutionBlastBlastHandler`, `AbsolutionBlastCounter`,
`AfflictionDaemonDestroyCorpseProjectileCascadeProjectile`, `AvariusSuperProjectileProjectile`,
`CorpseErruptionProjectile`, `DeployAction`, `ElementalStrikeCold`, `ElementalStrikeFire`,
`ElementalStrikeLightning`, `GroundBladeHandler`, `IceStrikeProjectile`,
`LightingStrikeProjectile`, `ManaVoidRuneHandler`, `MoltenStrikeProjectile`,
`SoulfeastCraterHandler`, `StaticStrikeBeam`, `StormWhipProjectile`, `SummonMirageArcher`,
`SummonSupportGhost`, `TempestShieldArc`, `ThrownShieldProjectileProjectile`,
`VolcanicSlamProjectile`, `StrafeRandom`, `GraftXophFireShieldProjectile`,
`GraftEshLightningClones`, `BrequelPath`.

**No monster's granted effect reaches any of them** (`check_action_types.py`: "monster varieties
that reach an ActionType the client does not implement" → 0 pairs). The eight
`EmptyAction*Loop2..5` rows are used by the ActiveSkills rows `empty_action_spell_loop2..5` and
`empty_action_loop_attack_2..5`, which **no** GrantedEffects row uses: the feature is dead in the
client too, and the table/code name transposition (`EmptyActionAttackLoop2` vs
`EmptyActionLoopAttack2`, keys `0xb9a7` vs `0xe158`; `EmptyActionSpellLoop2` vs
`EmptyActionLoopSpell2`, keys `0xdac8` vs `0x5d01`) is recorded as D6.

---

## 3. The two classification tests, side by side

Server: an effect is an action iff its `ActiveSkills` row carries the type `Attack`, `Spell` or
`Projectile` (`BossKits.cs:180`, `MonsterKits.cs:321`).
Client: an effect is playable iff its `ActiveSkills` row names an ActionType the client registered.

Over the 12,372 GrantedEffects rows that have an ActiveSkills row:

| | rows |
|---|---|
| both agree | 12,023 |
| **client can play, server's type test refuses** | **347** |
| server's type test accepts, client has no action class | 2 |

The 2 are `EarthquakeSpellTest` (`ActionType=Earthquake`) and `FlareImpact` (`ActionType=Flare`);
neither is reached by a monster.

---

## 4. Why the server drops an effect the client can play

All 4,074 varieties (of 10,691) that lose at least one client-playable effect, **145** of them with
a boss life bar. Grouped by the reason the server's `BossKits.IsUsable` gives:

| the server's reason | distinct effects | (variety, effect) pairs |
|---|---|---|
| `ActiveSkillTypes` has Movement | 492 | 1,649 |
| id contains `Daemon` | 397 | 605 |
| id contains `EmptyAction` | 282 | 946 |
| type test fails, no types at all | 224 | 1,598 |
| type test fails, types `Triggerable` | 88 | 287 |
| ActiveSkills target type 6 (a corpse) | 84 | 247 |
| `ActiveSkillTypes` has Aura | 77 | 209 |
| id contains `Teleport` | 73 | 217 |
| id contains `Emerge` | 67 | 831 |
| `cast_on_death_%` / `attack_on_death_%` | 54 | 204 |
| type test fails, types `Multicastable/Triggerable` | 37 | 83 |
| id contains `Mark` | 35 | 85 |
| type test fails, types `Area/Triggerable` | 25 | 63 |
| id contains `Souls` | 23 | 75 |
| `cast_on_damage_taken_%` | 22 | 49 |
| type test fails, types `Area/Buff/Cooldown/Duration/Warcry` | 14 | 43 |
| id contains `Bond` | 14 | 48 |
| type test fails, types `Duration` | 8 | 17 |
| id starts with `SpiderGodActivateLaser` | 8 | 13 |
| type test fails, types `Multicastable` | 8 | 8 |
| `GA*Leap*Damage` payload (GeometryAttack) | 5 | 63 |
| type test fails, types `CanTargetUnusableCorpse` | 4 | 70 |
| type test fails, types `Area/Chaos/Cooldown/Damage/Duration/Warcry` | 4 | 6 |
| id contains `MemoryGame` | 3 | 9 |
| id contains `Retreat` | 2 | 3 |
| type test fails, types `Area/Buff/Duration/Warcry` | 2 | 6 |
| id is `EASMercenaryPortalOut` | 1 | 26 |
| type test fails, types `Area/Damage` | 1 | 1 |
| type test fails, types `Channel` | 1 | 3 |

Most of these drops are **right** in substance: `Wait`, `WalkEmerge`, `ChangeToStance`,
`DoNothing`, `MonsterDodge`, `RootSpiderBurrow`, `Hide` are real client action classes, but they
are not attacks. The three classes in the finding are the ones where the client's action class
*is* an attack and the server's filter throws it away: movement attacks, aura attacks and
triggerable attacks.

### The three classes in detail

| class | effects | varieties | with a boss life bar |
|---|---|---|---|
| movement attacks (`LeapSlam`, `DashToTarget`, `ShieldCharge`, `FlickerStrike`, `BladeFlurry`, `TableCharge`, `IceDash`, `AbyssTeleportStrike`) | 324 | 929 | 47 |
| aura attacks (`CastAura*Damage`, `Smite`) | 106 | 145 | 0 |
| triggerables (`TriggerCascade`, `TriggerSpawners`) | 103 | 187 | 13 |

---

## 5. The server's own ActionType names, checked against the client's

Every hard-coded ActionType name the server tests exists in the client's registry — except one.

| the server's test | where | in the client's registry? |
|---|---|---|
| `"MaligaroVanish"` | `BossKits.cs:143` | yes |
| `"GeometryAttack"` | `BossKits.cs:187`, `BossKits.cs:474` | yes |
| `"CastGroundEffect"` | `BossKits.cs:474`, `BossKits.cs:560` | yes |
| `"Discharge"` | `BossKits.cs:770` | yes |
| `"RighteousFire"`, `"InvisibleFire"` | `BossKits.cs:568` | yes |
| `"ShieldCharge"`, `"NewShieldCharge"`, `"NewNewShieldCharge"` | `MonsterSkills.cs:359` | yes |
| `"BladeFlurry"` | `MonsterSkills.cs:393` | yes |
| `"WhirlingBlades"` | `MonsterSkills.cs:393` | **no — not an ActionTypes row at all** |

The Whirling Blades skill's own ActionType is `BladeFlurry`
(`WhirlingBlades`, `WhirlingBladesMercenary`, `WhirlingBladesAltX/Y`, `WhirlingBladesRoyale`,
`ExileWhirlingBlades` all point at `whirling_blades` → `BladeFlurry`), so the `"WhirlingBlades"`
arm in `MonsterSkills.cs:393` can never fire. D5.

---

## 6. The client's rule, one more time

1. The **server** picks the kit; the client receives the skill list (Actor slot 20, flag `0x40`) and
   reads it with `0x14219d650`.
2. The record names a **GEPL** row (`0x1424a7890`); the client walks
   GEPL → GrantedEffect → ActiveSkills → ActionTypes and takes the row's **u16 `HASH16`** as the
   action key (`0x141eef350` reads it from the instance at `+0x42`).
3. The action class is the one registered under that key in the client's ActionType registry
   (`0x141947300` registers; `0x14197bd40` inserts; `0x14197bee0` finds; `0x1419473e0` calls the
   factory). The key is `fold(FNV-1a(Id))` — the same number as the table's `HASH16`.
4. The action class decides what the skill does: the projectile comes from the client's monster
   tables by `monster_projectile_variation` (`0x14147b4d0`, `0x141b6da60`, `0x141b6dfd0`,
   `0x141b6e890`), the mortar action's constructor `0x141b6c390` takes its MonsterMortar row from
   `skill_behaviour_variation`; see [11-skills.md](../../protocol/11-skills.md) §6.

**The server's mirror replaces steps 2–4 with the tables and the GrantedEffects id string.** That
is fine for step 4 (the server has to simulate the hit) but it is where the divergences come from.

---

## 7. Coverage statement

**Read in the client:** the registrar `0x141947300`; the registry's insert/find/call
`0x14197bd40` / `0x14197bee0` / `0x1419473e0`; the `ActionTypes` cache getter `0x1419cb170` and
loader `0x1419cda70`; the action-key resolution `0x141eef350`; the basic-action path `0x141e914e0`;
the skill-record reader `0x14219d650`, its caller `0x14219eb40`, the GEPL reader `0x1424a7890`,
the `ActiveSkillInstance` ctor `0x141eedc30`, `AddSkill` `0x14219f6b0`; the registrations of
`MonsterMortar`, `MonsterMortarAttack`, `MonsterProjectileSpell`, `MonsterProjectileWeapon`,
`LeapSlam`, `ShieldCharge`, `FlickerStrike`, `CastAuraColdDamage`, `TriggerCascade`,
`EmptyActionAttack`, `EmptyActionSpell`, `Cyclone`, `BladeFlurry`, `MonsterDodge`,
`RootSpiderBurrow`, `Hide`, `Wait`, `WalkEmerge`, `DoNothing`, `CorpseErruption`, `DetonateDead`,
`VolatileDead`, `Smite`, `GeometryAttack`, `CastGroundEffect`, `Discharge`, `RighteousFire`,
`InvisibleFire`, `MaligaroVanish`, `MonsterTeleport`, `SummonSpecificMonsters`, `MoveDaemon`,
`ReviveSkeleton`, `DanceOnCorpse`, `Haunt`, `ChangeToStance1`, `Teleport`.

**Counted:** 1,351 `ActionTypes` rows, 12,829 `GrantedEffects` rows, 1,941 `ActiveSkills` rows,
10,691 `MonsterVarieties` rows.

**Not scanned:** the 612 action classes' own bodies (only their registrations were read); the
`ActionTypes` row layout beyond the `HASH16` column; the client's monster AI (there is none — the
server drives it); the client's own kit ordering and cooldown rules.

**Not established** (see `Agents/docs/re/monster-skills.md` §3): whether the client's movement
actions deal damage; what the client does with an ActionType that has no registration; the
client's `skill_unusable` handling; the server's cooldown-group normalisation.

---

## 8. Proposed names

`names.jsonl` in this directory, with `run.json` for the binary's identity. Validated with
`python -I -X utf8 scripts/re/re_db_ingest.py --ledger <this directory> --report <this directory>/ingest-report.md`:

* **2 rows the index would gain** (the address is in the binary but not in the index):
  `0x14197bd40` *Action class registry insert: sorted vector keyed by the 16-bit action key and a
  flag byte*, `0x14197bee0` *Action class registry lookup: binary search by the 16-bit action key
  and a flag byte*.
* **3 rows rejected as already named** — these are **renames** the ingest will not take; the Lead
  has to replace the index row by hand:
  * `0x1419473e0` — index says *Looks the component up by interned key*; should say
    *Action class registry call: builds the action for a 16-bit action key and a flag byte*.
  * `0x141947300` — index says *FNV-1a hash of a null-terminated string with the caller's seed and
    a 32-bit multiply*; should say *Action class registrar: hashes an ActionType name and stores
    its factory and label*.
  * `0x141eef350` — index says *uses the ActionTypes table (6 calls)*; should say
    *Action key resolution: the instance's u16 action key looked up in the ActionTypes table*.
