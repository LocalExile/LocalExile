# Plan: Mirage items (feasibility)

Branch `feat/mirage-items` (from `main` 6d4c0b183). This file is the handoff plan and is removed before the PR is ready.

## Goal

Make a "Mirage" item: any item that has a visible shimmering, iridescent "mirage" effect, like an influence or the
mirrored state. This is a concept for now; how players get Mirage items is decided later.

## Constraints

- No client-archive writes, and `ClientBuilds.cs` stays strict, so the client cannot gain new art, new shaders or new
  influence data. We can only reuse visual states the 3.29.3c/d client already draws.
- Layer: custom content goes in a **mod** (LocalExile-Mods, `Mods/`). The framework only gets general hooks that name no
  mod. A replicated league never lists the mod.
- Tests are run locally only and never committed.
- Name clash: the client already has the real Mirage league (Faridun: "Enter Mirage", "Mirage of {0}", Astral Chains,
  Mirage Wishes, Foulborn uniques). Tooltips and ContentData keys must not be confused with that content.

## Options

| Option | Look | Verdict |
|---|---|---|
| New influence bit (Base `+0xc6`, bits 6-7) | none: the client draws only 6 influences (`InfluenceTags`/`InfluenceExalts` have 6 rows, art chosen in code) | **Rejected**: needs client data and art changes |
| New Mods flag bit (bit 0, bits 11-15 via `GameEvents.ItemModsWire` `ExtraFlags`) | unknown, probably nothing | Probe only (P2) |
| **Relic / foil** (`Item.RelicStyle`, Mods flag bit 4 + u8 `RelicItemEffectVariations` row) | animated iridescent foil; 13 variants incl. 6 "Celestial" galaxy gradients | **Recommended base**: already serialized, saved (`relic_style`) and live-verified on uniques and a rare Valdo Map |
| Mirrored (bit 1, art drawn flipped unless bit 3) | flipped art, "Mirrored" tooltip line | Optional add-on only: mirrored items cannot be modified (gameplay decision) |
| Hinekora's Lock (bit 8) | purple glow | Rejected: carries Foreseeing semantics and tooltip |
| `ItemVisualShaderEffect` row 0 `Hologram` / 7-8 `SupporterHologram*` | hologram shader, closest to a "mirage" | Unknown trigger, no table references it; probe P3 |

Relic variants (`RelicItemEffectVariations`): 0 Default_Foil, 1 Amethyst, 2 Verdant, 3 Ruby, 4 Cobalt, 5 Sunset,
6 Aureate, 7 Celestial Quartz, 8 Celestial Ruby, 9 Celestial Emerald, 10 Celestial Aureate, 11 Celestial Pearl,
12 Celestial Amethyst. Candidates for "mirage": 11 Celestial Pearl, 7 Celestial Quartz, 1 Amethyst, 5 Sunset.

Tooltip text: the client header says "Foil Unique ({0})" (ClientStrings 6725) or "Foil ({0})" (7131) with the variant
name; it cannot say "Mirage". The name line can: `Item.CustomName` (MagicProperties bit 7, identified items) sends any
string, e.g. "Mirage Vaal Regalia" or a custom rare name.

## Phase 0: live probes (real client, `scripts/dev/live.ps1`, read `logs\`)

- **P1 Foil coverage**: set `RelicStyle` 0-12 on normal, magic, rare and unique items of each class (weapon, armour,
  jewellery, jewel, flask, map, gem). Record inventory art, ground label, tooltip header and which variants animate.
  Screenshots of the best 3-4 variants go to the user to choose.
- **P2 Unknown Mods bits**: send bit 0 and bits 11-15 through an `ItemModsWire` test subscriber; confirm the client
  stays connected and note any visual change.
- **P3 Hologram trigger** (RE, Ghidra on 3.29.3c): find where the client selects `ItemVisualShaderEffect` rows 0/7/8
  and whether any wire field (item state, MTX/skin transfer, `ItemVisualIdentity`) reaches it. If yes, Hologram can be
  the Mirage look instead of foil; document the address in `Agents/docs/protocol/13-items.md` §2f.
- **P4 CustomName**: check that a custom name shows on normal/magic/rare/unique and survives save, trade, stash and
  vendor.
- **P5 Side effects of `RelicStyle`**: `VaalAspects.cs:66` refuses relic items; check other `RelicStyle` readers
  (`VoidbornReliquary`, `ValdoMaps`, `PrimordialFragments`) and crafting currencies on foil items.

## Phase 1: prototype (after P1-P5)

Mod `mirage-items` in LocalExile-Mods:

- Marker `Item.ContentData["MirageItem"]` (saved with the item) plus `RelicStyle = <chosen variant>`; the marker
  separates Mirage items from real foil items.
- Optional `CustomName` prefix and, if P3 succeeds, the Hologram state instead of or together with foil.
- Dev toggle for testing: a `mirage` state in the gm-commands mod (or a `foil[:variant]` state in the shared
  `src/GameServer.Gateway/Item/ItemStates.cs`, which has no relic toggle yet).
- Framework change only if a probe shows a missing general hook (e.g. a wire-time `RelicStyle` override); none is
  expected for the foil route.

## Phase 2: decide with the user

1. The look: which foil variant (or Hologram if P3 works); add flipped mirrored art or not.
2. The name: "Mirage" (clashes with the Faridun league) or another word ("Phantasmal", "Illusory", "Spectral").
3. Mechanics: purely cosmetic, or a bonus mod / implicit; can it still be crafted.
4. How it is obtained: currency, drop chance, encounter reward, vendor.

## Phase 3: PR

Mod PR in LocalExile-Mods; a LocalExile PR only for general hooks or protocol docs (§2f notes from P2/P3). Update one
status line, remove this plan file, follow `Agents/docs/dev/review-checklist.md` and `pr-checks.md`.
