# Plan: Mirage items (feasibility)

Branch `feat/mirage-items` (from `main` 6d4c0b183). This file is the handoff plan and is removed before the PR is ready.

## Goal

Make a "Mirage" item: any item that has a visible shimmering, iridescent "mirage" effect, like an influence or the
mirrored state. This is a concept for now; how players get Mirage items is decided later.

## Constraints

- No client-archive writes, and `ClientBuilds.cs` stays strict. Without LECE we can only reuse visual states the
  3.29.3c/d client already draws (the options below). With LECE (LocalExile-ClientExtender, `Client/Mods/`, no edits to
  `Game.exe` or the archives) a mod's client half can add table rows, files and tooltip lines; see "LECE route".
- Layer: custom content goes in a **mod** (LocalExile-Mods, `Mods/`). The framework only gets general hooks that name no
  mod. A replicated league never lists the mod. With LECE it is a dual mod: server half plus LECE client half.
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
| `ItemVisualShaderEffect` row 0 `Hologram` / 7-8 `SupporterHologram*` | hologram shader, closest to a "mirage" | Chosen by data: `ItemVisualIdentity.__col60` lists the shader rows of an art (stock: only `PrimordialWatchstone2` [2,1] Elder+Shaper, `PrimordialWatchstone4` [17] ZanaPetals; rows 0/7/8 unused). Stock client has no row with Hologram, so it needs LECE (L6) |

Relic variants (`RelicItemEffectVariations`): 0 Default_Foil, 1 Amethyst, 2 Verdant, 3 Ruby, 4 Cobalt, 5 Sunset,
6 Aureate, 7 Celestial Quartz, 8 Celestial Ruby, 9 Celestial Emerald, 10 Celestial Aureate, 11 Celestial Pearl,
12 Celestial Amethyst. Candidates for "mirage": 11 Celestial Pearl, 7 Celestial Quartz, 1 Amethyst, 5 Sunset.

Tooltip text: the client header says "Foil Unique ({0})" (ClientStrings 6725) or "Foil ({0})" (7131) with the variant
name; it cannot say "Mirage". The name line can: `Item.CustomName` (MagicProperties bit 7, identified items) sends any
string, e.g. "Mirage Vaal Regalia" or a custom rare name.

## LECE route (client half)

LocalExile already speaks LECE: `src/GameServer.Gateway/Modding/LeceHandshake.cs` (host ruleset handshake),
`src/GameServer.Gateway/Data/ContentRowMap.cs` (appended row keys → row indices), merged cache read at Gateway start
(`Agents/docs/dev/modding.md`). The foil base stays; LECE adds what the stock client cannot show.

| # | What | How | Verdict |
|---|---|---|---|
| L1 | Own shimmer colours | `RelicItemEffectVariations` is not appendable; replace one stock gradient DDS (`Art/2DArt/Lookup/Gradients/*.dds`, `nativeClient.replaces`) with a generated mirage gradient (sand/heat-haze/pale teal) and use that variant | **Good**: cheap; real foils of that variant change too, so pick a rare one (e.g. 12 Celestial Amethyst) |
| L2 | "Mirage" in the tooltip | (a) appended `Mods` row + dead `Stats` slot + `StatDescriptions` text ("Mirage Item"), server adds the mod (row via `ContentRowMap.Find`); (b) `ITooltipService` (`ui.item_popup_rebuild`) prepends a coloured line or replaces the "Foil (...)" header for items that have the mod | **Good**: (a) is native and saved with the item, (b) styles it |
| L3 | Own inventory/model art | appended `ItemVisualIdentity` rows with generated DDS; server sets the item's `VisualIdentity` (Base component) | Possible but one row per base type; only for chosen bases/uniques |
| L4 | Worn shimmer | weapons: appended `ItemVisualEffect` row (cloned stock EPK) in `VisibleItem.EffectVisual`; armour: appended `BuffVisuals` row on a server buff while a Mirage item is worn | Possible; needs a general framework hook, `Equipment.cs:404-424` fills worn effects only from MTX cosmetics |
| L5 | Ground look | appended `DropEffects` row, or `IWorldService.PlayEffect` on Mirage world items | Possible, low priority |
| L6 | Stock shader on item art | appended `ItemVisualIdentity` row: a copy of the base's row with `__col60` = [0] Hologram (or [7], [8], or a combination); server sends its HASH16 as the item's `VisualIdentity` | **Good**, no raw hook; one row per base, so the client half should generate the rows from the stock table |
| L7 | Own shader | replace the client shader source of an effect stock data never uses (Hologram 0 / SupporterHologram 7-8) with own HLSL through `nativeClient.replaces`, then use it as in L6. A truly new `ItemVisualShaderEffect` row needs the table added to LECE's appendable allowlist plus RE of how a row maps to its shader | Possible, unverified: which file holds each effect, whether 3.29 compiles shader sources at runtime on DX11/DX12/Vulkan, and whether code uses Hologram elsewhere (P9) |
| - | New influence | influence bits and `InfluenceTags`/`InfluenceExalts` are compiled in / not appendable | Still **rejected** |

Costs: every player needs the LECE package. `LeceHandshake.ContentRefusal` refuses clients without the matching
gameplay digest only when the merged content has gameplay tables; cosmetic-only content has its own digest. Check which
of `Mods`/`Stats` (L2a) count as gameplay: if they do, L2b alone keeps vanilla clients able to join. No copyrighted
assets in git: derived DDS files are generated locally by the client half.

## Phase 0: live probes (real client, `scripts/dev/live.ps1`, read `logs\`)

- **P1 Foil coverage**: set `RelicStyle` 0-12 on normal, magic, rare and unique items of each class (weapon, armour,
  jewellery, jewel, flask, map, gem). Record inventory art, ground label, tooltip header and which variants animate.
  Screenshots of the best 3-4 variants go to the user to choose.
- **P2 Unknown Mods bits**: send bit 0 and bits 11-15 through an `ItemModsWire` test subscriber; confirm the client
  stays connected and note any visual change.
- **P3 Shader identity (L6)**: LECE datpatch appends a copy of one base's `ItemVisualIdentity` row with `__col60` [0],
  another with [7]; a dev command sets the item's `VisualIdentity` to it. Screenshot inventory art, ground and worn
  model; check the server can resolve the appended row's HASH16. Document `__col60` in `Agents/docs/protocol/13-items.md`
  §2f (`scripts/re/polish_audit.py` lists the table accessor `0x14227de10`).
- **P4 CustomName**: check that a custom name shows on normal/magic/rare/unique and survives save, trade, stash and
  vendor.
- **P5 Side effects of `RelicStyle`**: `VaalAspects.cs:66` refuses relic items; check other `RelicStyle` readers
  (`VoidbornReliquary`, `ValdoMaps`, `PrimordialFragments`) and crafting currencies on foil items.
- **P6 LECE setup**: install LECE into the local client, start through `live.ps1`, confirm the handshake in `logs\`.
- **P7 Gradient swap (L1)**: replace one gradient DDS with a generated test gradient; confirm the foil animation uses it.
- **P8 Tooltip (L2)**: appended `Mods` row with a dead stat and text; then an `ITooltipService` header replacement.
  Record whether vanilla clients are refused.
- **P9 Own shader (L7)**: extract the client's shader sources (`.ffx` fragments, `.hlsl`, `.fxgraph`), find the one for
  `Hologram`, check that code uses it nowhere else, replace it through LECE with a trivial colour shift and confirm the
  client recompiles it on each renderer (shader cache) without errors.

## Phase 1: prototype (after P1-P9)

Mod `mirage-items` in LocalExile-Mods:

- Marker `Item.ContentData["MirageItem"]` (saved with the item) plus `RelicStyle = <chosen variant>`; the marker
  separates Mirage items from real foil items.
- Optional `CustomName` prefix and, if P3/P9 succeed, the shader identity (L6/L7) instead of or together with foil.
- Dev toggle for testing: a `mirage` state in the gm-commands mod (or a `foil[:variant]` state in the shared
  `src/GameServer.Gateway/Item/ItemStates.cs`, which has no relic toggle yet).
- Framework change only if a probe shows a missing general hook (e.g. a wire-time `RelicStyle` override); none is
  expected for the foil route. L4 needs one (worn effect for a non-MTX item).
- LECE client half (if P6-P8 work): the gradient (L1) and tooltip (L2) first; L3-L7 only on request.

## Phase 2: decide with the user

1. The look: which foil variant or own LECE gradient (or a stock/own shader if P3/P9 work); add flipped mirrored art or not;
   worn/ground effects (L4/L5) or not; stock client only or LECE required.
2. The name: "Mirage" (clashes with the Faridun league) or another word ("Phantasmal", "Illusory", "Spectral").
3. Mechanics: purely cosmetic, or a bonus mod / implicit; can it still be crafted.
4. How it is obtained: currency, drop chance, encounter reward, vendor.

## Phase 3: PR

Mod PR in LocalExile-Mods (server and LECE client halves); a LocalExile PR only for general hooks or protocol docs
(§2f notes from P2/P3). Update one
status line, remove this plan file, follow `Agents/docs/dev/review-checklist.md` and `pr-checks.md`.
