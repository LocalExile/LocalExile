# Ingest report

* ledger: `F:\local exile\Agents\docs\re\boss-wave-2026-12-03\phase4-ai-combat`
* build: `3.29.3c`
* identity: whole file matches 3.29.3c
* records kept: 20, rejected: 0, copies of index names: 0
* ready to attach (the database has the address): 0
* waiting for their index row (the database has never seen the address): 20

## Rejected

* none

## Copies of names the index already owns

* none

## The rows the address index would gain

| address | kind | name |
|---|---|---|
| `0x1435219a8` | Fn | Melee action vtable (the native melee action; it asks the actor's .act for the Melee animation row) |
| `0x14355a9d8` | Fn | Frenzy action vtable (the frenzy attack action; it asks for the Frenzy animation row) |
| `0x14353d088` | Fn | Puncture action vtable (the puncture attack action; it asks for the Puncture animation row) |
| `0x143362fa0` | Fn | MonsterMortarAttack action vtable (a monster's mortar shot at a target; the animation row comes from the skill) |
| `0x1433512f8` | Fn | MonsterMortar action vtable (a monster's mortar shot; the animation row comes from the skill) |
| `0x143351a88` | Fn | MonsterMortarAroundCaster action vtable (a monster's mortar shot around itself; it asks for the SpellProjectile row) |
| `0x1434d5608` | Fn | MonsterProjectileSpell action vtable (a monster's spell projectile; the animation row comes from the skill) |
| `0x143526a90` | Fn | MonsterProjectileWeapon action vtable (a thrown weapon; the SpectralThrow or Throw row, else the skill's) |
| `0x14336b388` | Fn | MonsterProjectileEquippedWeapon action vtable (an equipped weapon throw; the Throw row, else the skill's) |
| `0x14334ce60` | Fn | MonsterFadingProjectileSpell action vtable (a monster's fading spell projectile; it asks for the SpellProjectile row) |
| `0x14334a808` | Fn | MonsterSoulrend action vtable (a monster's soulrend; it asks for the SpellProjectileChaos row) |
| `0x14334e570` | Fn | MonsterFrostFury action vtable (a monster's frost fury; it asks for the SpellProjectileLightning row) |
| `0x1433538f0` | Fn | MonsterStormBurst action vtable (a monster's storm burst; it asks for the SpellProjectileLightning row) |
| `0x143546cf8` | Fn | MonsterAreaOfEffectSpell action vtable (a monster's area spell; it asks for the SpellAreaOfEffect row) |
| `0x1433d2680` | Fn | MonsterTornado action vtable (a monster's tornado; it asks for the SpellAreaOfEffect row) |
| `0x1432d4440` | Fn | MonsterDetonateDeadArea action vtable (a monster's dead-area detonation; it asks for the SpellAreaOfEffect row) |
| `0x14332e590` | Fn | MonsterSlam action vtable (a monster's ground slam; it asks for the GroundSlam row) |
| `0x143331f80` | Fn | MonsterSelfSlam action vtable (a monster's slam on itself; it asks for the GroundSlam row) |
| `0x143527a08` | Fn | MonsterSnipe action vtable (a monster's aimed shot; it asks for the Snipe row, else the skill's) |
| `0x143525af0` | Fn | MonsterIceSpearAttack action vtable (a monster's ice spear; it asks for the Melee row, else the skill's) |
