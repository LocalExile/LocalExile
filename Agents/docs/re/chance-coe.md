# Orb of Chance: admission check and CoE boundary

## Scope

Orb of Chance uses the shared 0x71/0x72 currency path.
The local outcome rule is deliberately **not** the official one: the roadmap keeps official Chance/Vaal outcome
distributions as separate work.
This change adds a validated `ItemRolls.Chance` entry point and hardens admission; the documented 30% rare / 70%
magic outcome is unchanged.
`CurrencyEffects.Chance` delegates to it.

The local rule remains: a modifiable normal non-magic-only item (weapon, armour, jewellery, jewel, map — excluding
flasks and tinctures) becomes rare (30%: 4-6 affixes and a rare name) or magic (1-2 affixes, at most one prefix and
one suffix: the magic limit, as a Transmutation), identified.
New refusals before rolling/spending: corrupted/mirrored items, unsupported/unknown or `Unmodifiable` bases, missing
Mods, and empty pools (previously `Roll` could spend an orb and leave an item with no affixes when the data was
missing).

## CoE boundary

Queried the external library's beta engine, dataset `3.29.3.1.2`, combined snapshot
`20261024T171803Z-combined-3.29.3.1.2`.
Exact correspondence to official 3.29.3b is explicitly unverified by the source.

The beta method tree has **no Orb of Chance handler**.
`craft methods` lists transmutation, alteration, augmentation, regal, alchemy, chaos, exalted, annulment, scouring,
divine, blessed, fracture, vaal and other currencies, but not Chance.
The adapter therefore cannot simulate the official Chance unique/rarity outcome, and no CoE probability or pool is
claimed here.

The official Orb of Chance can create uniques and uses per-unique rarity weights. `ItemRolls.Chance` remains the
Orb's fallback (30% Rare, 70% Magic). The Orb and bench Action 7 first use the estimated unique rate
`chance_orb_base_unique_chance_pct * min(1, TotalWeight / poolWeightCap)`. Omen of Fortune skips this rate check
for eligible bases. The bench retains its separate Normal, Magic and Rare fallback.

## Verification

No fresh real-client run was made for this change.
The old live check (2026-10-21) is not evidence for the new admission rules; native re-acceptance remains to be
recorded.
