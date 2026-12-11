# Monsters: how a granted effect becomes an attack

Build **3.29.3c, build 327984** (`F:\LocalExile-RE-Database\Client\Game.patched.exe`).
Evidence classes: `read-in-disassembler` (bytes read in this build), `read-in-build` (the client's own
tables), `inferred-from-caller`, `not-established`.

This is phase 1 of the boss wave (`Agents/docs/re/boss-and-monsters-brief.md`): the rule by which a
monster's granted effects become the attacks it makes, read out of the client's own code, and every
place the server's mirror of it (`Modules/Core/Game/Monster/BossKits.cs`, `MonsterSkills.cs`,
`MonsterKits.cs`, `src/GameServer.Gateway/Skill/SkillCatalog.cs`) diverges from it.

---

## 1. The rule, in the order the client applies it

### Step 1 — The server picks the kit; the client receives it

The client does **not** choose a monster's skills. The monster's Actor carries a skill list
(Actor slot 20, flag `0x40`) whose entries are GrantedEffects rows; the client's reader is
`0x14219d650` (skill record reader), called from `0x14219eb40` (read n skill records into the
manager), and it builds one `ActiveSkillInstance` per record with `0x141eedc30`
(*ActiveSkillInstance ctor — action id from GEPL → GrantedEffect → ActiveSkill → ActionType*).
The GEPL row itself is resolved by `0x1424a7890` (GrantedEffectsPerLevel reference reader).
(`read-in-build` for the names, already in the address index; `read-in-disassembler` for the call
graph, read in `data/decomp.db`.)

**Consequence for the server:** every rule about *which* effect a monster may play is a **server**
rule. The client only rules on *how* a published skill is played. The mirror in
`BossKits.IsUsable` / `MonsterKits.IsExcludedOrdinaryEffect` is therefore the server's own policy,
and the client's own vocabulary is what it must aim at.

### Step 2 — The action key is the ActionTypes row's `HASH16`

`0x141eef350` reads the instance's u16 action key (at instance `+0x42`) and resolves it in the
`ActionTypes` table (cache getter `0x1419cb170`, loader `0x1419cda70`).
(`read-in-disassembler`.)

That `HASH16` column is **not** an opaque client constant: it is the client's own action-registry
key, computed the same way the registry computes it.

* `0x141947300` — the string-keyed registrar — takes the action type's **name** and computes
  FNV-1 over it (multiply first, then xor the byte; basis **0**, prime **0x1000193**), folds 32 bits to 16:
  `key = (h >> 16) ^ (h & 0xffff)`. It then inserts `(factory, label)` into a **sorted vector**
  keyed by `(u16 key, u8 flag)`: insert `0x14197bd40`, find `0x14197bee0`, call `0x1419473e0`.
  (`read-in-disassembler`; anchor bytes below.)
* The client's own `ActionTypes` table satisfies `HASH16 == fold(FNV-1(Id))` for **1,351 of 1,351
  rows** — the table column *is* the registrar's key. (`read-in-build`; the arithmetic is
  reproducible from the registrar's own body.)

### Step 3 — The action class is the one registered under that name

The registry holds **1,312** names. The client's table names **1,351** ActionTypes.

| | count |
|---|---|
| ActionTypes rows | 1,351 |
| names registered in the client (`0x141947300`) | 1,312 |
| table rows **with** a registration | 1,303 |
| table rows **without** a registration (the client has no action class for them) | **48** |
| registered names that are not ActionTypes rows | 9 |

(`read-in-build` + `read-in-disassembler`; the extraction is
`Agents/docs/re/boss-wave-2026-12-03/phase1-skills/check_action_types.py`, the full list of the 48
is in that directory's `notes.md`.)

### Step 4 — The action class decides what the skill does

The projectile a monster skill flies comes from the client's own monster tables, keyed by the
`monster_projectile_variation` stat: `0x14147b4d0`, `0x141b6da60`, `0x141b6dfd0`, `0x141b6e890`
(use the `MonsterProjectileAttack` table), the `MonsterMortar` row of the mortar action's
constructor `0x141b6c390` (from the record's `skill_behaviour_variation`), and the art resolver
for `SkillArtProjectile` / `SharedProjectile` — see
[11-skills.md](../protocol/11-skills.md) §6, which already carries that chain.

### The rule in one line

> A monster's granted effect becomes an attack **iff its `ActiveSkills` row names an ActionType
> the client registered**. The client then plays the action class registered under that name, whose
> registry key is the `ActionTypes` row's `HASH16` = `fold(FNV-1(Id))`. The *server* decides which
> granted effects are offered; the client's vocabulary decides what can be played at all.

---

## 2. Where the server's mirror diverges

The server decides "is this an action" from the **`ActiveSkillTypes`** of the effect's ActiveSkills
row (`BossKits.cs:180`, `MonsterKits.cs:321`) and from **strings in the GrantedEffects id**
(`BossKits.cs:161-176`, `MonsterKits.cs:43-50,73-77`). The client decides it from the **ActionType
registry**. The two are different questions, and on the client's own data they disagree.

Across the 12,372 GrantedEffects rows that have an ActiveSkills row:

| | rows |
|---|---|
| both agree the effect is an action | 12,023 |
| **the client can play it, the server's type test refuses it** | **347** |
| the server's type test accepts it, the client has no action class | 2 |

`4,074` of the `10,691` MonsterVarieties rows have at least one granted effect that the client can
play and the server drops; **145** of those varieties carry a boss life bar.

### D1 — Movement attacks are dropped as "the walk, not a swing"

`BossKits.cs:155` drops every `Movement`-typed effect from a boss's kit (a summon keeps its
movement *attacks*). The comment reads *"a movement skill is the walk, not a swing"*.

The client's own registry says otherwise: `LeapSlam` (`0x14126caa0` → factory `0x14128ffb0`),
`DashToTarget`, `ShieldCharge` / `NewShieldCharge` / `NewNewShieldCharge` (`0x141267070`),
`FlickerStrike` (`0x14126a220`), `BladeFlurry`, `TableCharge`, `IceDash`, `AbyssTeleportStrike`
are **registered action classes**, not walks.

**324** such effects over **929** varieties, of which **47** carry a boss life bar. Examples of
bosses that lose a signature skill to this filter:

| variety | the effect it loses | the client's action |
|---|---|---|
| `Metadata/Monsters/Frog/FrogGod/SilverFrog` | `MonsterLeapSlamBehindEnemy` | `LeapSlam` |
| `Metadata/Monsters/Frog/FrogGod/SilverFrog` | `FrogGodCharge` | `NewShieldCharge` |
| `Metadata/Monsters/LeagueExpedition/Medved/MedvedBoss` | `DTTExpeditionMedved`, `DTTExpeditionMedvedMobility` | `DashToTarget` |
| `Metadata/Monsters/LeagueSanctum/Boss/Lycia2Boss` | `DTTSanctumLycia2Dash`, `DTTSanctumLycia2DashSlam` | `DashToTarget` |
| `Metadata/Monsters/AtlasInvaders/ConsumeMonsters/ConsumeBoss` | `DTTConsumeBossDash`, `DTTConsumeBossDashSlam` | `DashToTarget` |
| `Metadata/Monsters/ZombieBoss/ZombieBossHillockGauntlet` | `ZombieBossLeapSlam` | `LeapSlam` |
| `Metadata/Monsters/LeagueSynthesis/SynthesisSoulstealerGuardian` | `SynthesisDashToTargetGuardian1/2` | `DashToTarget` |

The server keeps movement *for summons* (`BossKits.cs:155`, `forSummon && catalog.IsAttack`), so the
rule is not "movement attacks are useless" — it is "a boss's movement skill is the walk".

### D2 — Aura attacks are dropped, and the server has no path that lets them hurt anybody

`BossKits.cs:157` drops every `Aura`-typed effect from the kit; the server instead keeps a
hostile unique's auras as **standing buffs** (`MonsterSkills.Auras`, `Monsters.cs:531`: *"their
stats are its own from the spawn"*).

But the client has action classes for auras that **deal damage**:
`CastAuraColdDamage` (`0x141976fa0` → factory `0x141994d70`), `CastAuraFireDamage`,
`CastAuraLightningDamage`, `CastAuraAccuracyAndCrit`, `CastAuraEvasion`, `Smite` (`0x14126dc10`).

**106** such effects over **145** varieties. They are the Rogue Exiles' archetype attacks:

| variety | the effect it loses | the client's action |
|---|---|---|
| `Metadata/Monsters/Exiles/ExileRanger1` (and its MapBoss / Supporter / Delve rows) | `ExileHatred` | `CastAuraColdDamage` |
| `Metadata/Monsters/Exiles/ExileDuelist4` | `ExileAnger`, `ExileWrath` | `CastAuraFireDamage`, `CastAuraLightningDamage` |
| `Metadata/Monsters/Exiles/ExileMarauder3`, `ExileWitch4`, `ExileTemplar1`, `ExileShadow2`, `ExileShadow6`, `ExileScion2` | `ExileHatred` / `ExileAnger` / `ExileWrath` | `CastAura*Damage` |
| `Metadata/Monsters/Avatar/Avatar15…Avatar25` | `AvatarHatred`, `AvatarAnger`, `AvatarWrath` | `CastAura*Damage` |

`ExileHatred`'s ActiveSkillTypes are `Area, AreaSpell, **Aura**, Buff, …, **Spell**, Totemable`, so
it passes the server's type test and is dropped only by the Aura rule — and the server's
`HatredAuraColdDamagePlusPctFinal` handling (`GolemSkills.cs:598`, `NativeMinionAuras.cs:62`) is a
damage *multiplier* on a minion's spell, not a hostile aura's damage. **Nothing in the server
turns a hostile Rogue Exile's Hatred into damage.**

### D3 — Triggerable attacks are dropped by the type test

88 effects whose `ActiveSkillTypes` are `Triggerable` (and 37 more typed
`Multicastable/Triggerable`, 25 `Area/Triggerable`) never reach the server's type test, so they are
dropped — although the client registers `TriggerCascade` (`0x1419700a0`) and `TriggerSpawners` as
action classes.

**103** triggerable effects over **187** varieties, **13** with a boss life bar:

| variety | the effect it loses |
|---|---|
| `Metadata/Monsters/UnholyTrio/UnholyTrio` (Maligaro) | `UnholyTrioTriggerCascade1`, `UnholyTrioTriggerCascade2` |
| `Metadata/Monsters/Doedre/DoedreSoul`, `DoedreSoul2` | `TriggerDoedreStonePillarEnfeeble`, `TriggerDoedreStonePillarTemporalChains` |
| `Metadata/Monsters/LunarisSolaris/Lunaris` | `TriggerCascadeLunaris` |
| `Metadata/Monsters/Abberath/Abberath` | `TriggerSpawnersAbberath2` |
| `Metadata/Monsters/DespairBear/DespairBear` | `TriggerSpawnersDespairBearProjectiles1…` |

Maligaro's cascade is implemented **by hand** on the server
(`Modules/Core/Game/Monster/RottingCoreSoulsEncounter.cs`, effect 8481), so the loss is silent
there; the other cases have no hand-written counterpart.

### D4 — The id-string filters have no client counterpart at all

`BossKits.cs:161-176` and `MonsterKits.cs:43-50` drop effects by substrings of the GrantedEffects
id (`Teleport`, `Daemon`, `Bond`, `Mark`, `Souls`, `MemoryGame`, `Emerge`, `Retreat`,
`EmptyAction`, `SpiderGodActivateLaser`, `ArakaaliHide`, `Spectre`, `Wait`, `Taunt`, `Burrow`,
`Impact`, `Trigger`, `Flee`, `Beacon`, `MapBoss`, …) and by prefixes (`GS`, `GT`, `EAS`, `GA`).

The client never looks at the GrantedEffects id: it reads the ActiveSkills row and the ActionTypes
row. The consequence is that **every** drop in these lists is a server policy, and the policy
happens to be right for most of them (`Wait`, `WalkEmerge`, `ChangeToStance`, `DoNothing`,
`MonsterDodge`, `RootSpiderBurrow`, `Hide` are real client action classes, but they are not
attacks). The list is the reason the counts in D1–D3 add up to 4,074 varieties.

The `EmptyAction*` filter is the one that is *not* a policy: the client's `EmptyActionAttack`
(`0x14196ecc0`) and `EmptyActionSpell` (`0x14196eea0`) are animation shells whose event hooks do
not spawn child skills client-side (see [11-skills.md](../protocol/11-skills.md) §6). The server
therefore has to drive the children itself — which is what `MonsterCombos` does. **The server's
model matches the client here**; the filter is correct, but for a reason the comment does not give.

### D5 — `"WhirlingBlades"` is not an ActionType; that arm can never fire

`MonsterSkills.cs:393` tests
`SkillCatalog.ActionTypeId(slideEffect) is "BladeFlurry" or "WhirlingBlades"`.
`"WhirlingBlades"` is **not** a row of the client's `ActionTypes` table (nor a registered action
name); the client's name for that action class is `BladeFlurry`. The `WhirlingBlades` arm is dead
code. (`Modules/Core/Game/Skill/WhirlingBlades.cs` matches on the *effect id* prefix, which is a
different thing and is fine.)

### D6 — The client's own table and its own code disagree on eight ActionType names

The table names `EmptyActionAttackLoop2..5` (rows 859–862) and `EmptyActionSpellLoop2..5`
(rows 830–833). The client registers the **transposed** names `EmptyActionLoopAttack2..5` and
`EmptyActionLoopSpell2..5`. Because the registry key is `fold(FNV-1(name))`, the two spellings
give different keys: the table's `0xb9a7` (`EmptyActionAttackLoop2`) has no registration, and the
registered `EmptyActionLoopAttack2` has a different key.

The eight `ActiveSkills` rows that point at them (`empty_action_spell_loop2..5`,
`empty_action_loop_attack_2..5`) are used by **no** GrantedEffects row, so no monster is affected
and the feature is dead in the client as well. Recorded because the server reads the same table.

---

## 3. What stayed *not-established*

* **Whether the client's movement actions deal damage.** The client's `LeapSlam` /
  `DashToTarget` / `ShieldCharge` action classes exist and are registered, and the server's own
  `BossKits.AttackFor` builds a `movementSlam` damage path (`BossKits.cs:830-836`) for skills
  whose id contains `LeapSlam`/`Slam`. **Not established**: that the client's own action class for
  `LeapSlam` applies damage on arrival — the action class body was not read in this phase. Until
  it is, D1 is a *naming/classification* divergence (the server calls these "the walk"), not a
  proven missed attack.
* **What the client does when an ActionType has no registration.** The eight `EmptyAction*Loop`
  rows are unreachable from any GrantedEffects, so the path was not exercised; the client's
  behaviour on a miss (null action, fallback, error) was not read.
* **The client's own kit-ordering or cooldown rules.** The server's kit *order* and *cooldown
  groups* (`BossKits.Choose`, `KitSkillConstraints`, `CooldownGroup`) have no client counterpart
  to check: the server chooses the order, the client only plays what it is told. The client's
  `GrantedEffectsPerLevel.CooldownGroup` normalisation (sentinel 36 → 0, `BossKits.cs:34`) was not
  checked against the client's code.
* **The player's own `skill_unusable` handling.** `MonsterKits.cs:67` skips effects whose stat
  `skill_unusable` is set. The client's own usability function `0x141eee810` was read only as far
  as its structure (it sets the instance's `+0xb0`); whether it reads that stat was not
  established.
* **Whether the 2 rows the server accepts and the client cannot play matter.** They are
  `EarthquakeSpellTest` (`ActionType=Earthquake`) and `FlareImpact` (`ActionType=Flare`); neither
  ActionType is registered in the client, and neither is reached by a monster's granted effect.

---

## 4. Coverage

**Read in the client (3.29.3c):** the action-class registrar `0x141947300` and its body; the
registry's insert/find/call `0x14197bd40`, `0x14197bee0`, `0x1419473e0`; the `ActionTypes` table
cache getter `0x1419cb170` and loader `0x1419cda70`; the runtime action-key resolution
`0x141eef350`; the basic-action path `0x141e914e0`; the skill-record reader `0x14219d650`, its
caller `0x14219eb40`, the GEPL reader `0x1424a7890` and the `ActiveSkillInstance` ctor
`0x141eedc30`; the action classes for `MonsterMortar`, `MonsterMortarAttack`, `MonsterProjectileSpell`,
`MonsterProjectileWeapon`, `LeapSlam`, `ShieldCharge`, `FlickerStrike`, `CastAuraColdDamage`,
`TriggerCascade`, `EmptyActionAttack`, `EmptyActionSpell`, `Cyclone`, `BladeFlurry`,
`MonsterDodge`, `RootSpiderBurrow`, `Hide`, `Wait`, `WalkEmerge`, `DoNothing`, `CorpseErruption`,
`DetonateDead`, `VolatileDead`, `Smite`, `GeometryAttack`, `CastGroundEffect`, `Discharge`,
`RighteousFire`, `InvisibleFire`, `MaligaroVanish`, `MonsterTeleport`, `SummonSpecificMonsters`,
`MoveDaemon`, `ReviveSkeleton`, `DanceOnCorpse`, `Haunt`, `ChangeToStance1`, `Teleport`.

**Counted over the client's own tables:** 1,351 `ActionTypes` rows, 12,829 `GrantedEffects` rows,
1,941 `ActiveSkills` rows, 10,691 `MonsterVarieties` rows.

**Not scanned:** the 612 action classes' bodies (only the registrations were read); the
`ActionTypes`-table row layout beyond the `HASH16` column; the client's own monster AI (there is
none — the server drives it).

**Server side read:** `BossKits.cs` (1,147 lines), `MonsterSkills.cs` (648), `MonsterKits.cs` (691),
`SkillCatalog.cs` (`BuildMonsterProjectiles`, `ActionSkillId`, `EffectId`, the type tests).

---

## 5. Repro

```
cd "F:\local exile"
$env:Game_CLIENT_DB = "F:/local exile/data/client.db"
python -I -X utf8 Agents/docs/re/boss-wave-2026-12-03/phase1-skills/check_action_types.py
python -I -X utf8 Agents/docs/re/boss-wave-2026-12-03/phase1-skills/check_kit_reasons.py
```

The scripts read `F:\LocalExile-RE-Database\data\decomp.db` (read-only) and
`F:\local exile\data\client.db` (read-only). They write only into this phase's directory.

## The hash variant, and two ways the tools disagree with the table

`ActionTypes.HASH16` is `fold(FNV-1(Id))`, **not** `fold(FNV-1a(Id))`. Recomputed over all 1,351 rows of
the 3.29.3c table: FNV-1 matches **1,351**, FNV-1a matches **0**. FNV-1 multiplies first and xors the byte
after; FNV-1a xors first. With the same basis (**0**) and prime (**0x1000193**) the two disagree on every
single row, so a tool built on the wrong variant reports "the table does not follow the registrar" instead
of reporting its own bug. (`read-in-build`; the arithmetic is four lines of Python over `data/tables/ActionTypes.json`.)

Two tool gaps found on the Elder's kit, both of which make a resolved action look unresolvable:

* `scripts/re/static/actctors.py` pairs a 32-bit immediate against the key, so it misses every action whose
  key is passed as a **signed short**: `ElderCloneShot` arrives as `-0x55f7` = `0xaa09`,
  `CorpseErruption` as `-0x6081` = `0x9f7f`, `EffectDrivenAttack` as `-0x4171` = `0xbe8f`. They are found
  with `xrefs.py imm` instead. (`read-in-disassembler`.)
* "A vtable's two references are both its constructors" does not hold as a rule: for the Elder's tentacle and
  doom actions, `0x141a2f860` and `0x141467e60` are **destructors**. The constructor is the function that
  carries the `HASH16` immediate, not every function the vtable points at. (`read-in-disassembler`.)

