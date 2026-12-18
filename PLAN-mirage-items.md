# Plan: Mirage items

Branch `feat/mirage-items` (from `main` 6d4c0b183). This file is the handoff plan and is removed before the PR is ready.

## Goal

A rare item can be **Miraged**. A Miraged item:

- has every number on its implicit and explicit mods raised by one rolled percentage, +2.5% to +25%, except discrete
  values such as "+2 Arrows" or gem levels;
- returns to exactly what it was when any other modifier is applied: original numbers, no Mirage, and then the
  modifier applies as usual;
- shows an animated, shimmering "Miraged" label, and its raised numbers shimmer too (LECE client half plus a LECE
  extension);
- has a shimmering item look (foil, see "Look").

How players get the Miraged state is decided later (D1).

## User decisions

1. Values: variant B. The raised numbers are the item's real mod values: any step, exact exclusion list. Not the
   `local_explicit_mod_effect_+%` implicit (variant A: whole percents only, no per-stat exclusions).
2. Any other modifier ends the Mirage and restores the item as it was.
3. The shimmer is animated, on the label and on the numbers.
4. LECE is extended where the stock SDK cannot do it.

## Constraints

- No client-archive writes, and `ClientBuilds.cs` stays strict. Without LECE the client only shows what it already
  draws: the raised numbers and a foil look. With LECE (LocalExile-ClientExtender, `Client/Mods/`, no edits to
  `Game.exe` or the archives) a mod's client half adds tooltip behaviour, rows and files.
- Layer: Mirage is custom content, so it is a **mod** (LocalExile-Mods, `Mods/`), dual: server half plus LECE client
  half. The framework only gets general hooks that name no mod. A replicated league never lists the mod. Dev commands
  go in the gm-commands mod.
- Hot path: stat building and item-stat lookup (`Agents/docs/dev/performance.md#hot-paths`). The framework hook below
  needs before/after `stat-builds` CPU measurements in its PR.
- Tests are run locally only and never committed.
- Name clash: the client already has the real Mirage league (Faridun: "Enter Mirage", "Mirage of {0}", Astral Chains,
  Mirage Wishes, Foulborn uniques). Tooltips and ContentData keys must not be confused with that content (D2).

## Design: values (server half)

- **Stored**: `Item.Mods` keep the **original** values. `Item.ContentData["Mirage"] = "1;<permille>;<fingerprint>"`:
  format version, the percentage in tenths (25-250) and a hash of the section, hash and values of every mod. Nothing
  else about the item changes in the save.
- **Shown**: a new general hook (next section) gives a derived view of the item's own mods and relic style for the wire
  and stat building, never saved. The mod's subscriber returns the raised values only while the fingerprint still
  matches `Item.Mods`; otherwise it returns null and the item is plain again.
- **Why not bake the values into `Item.Mods`**: reverting would need a hook in every path that changes mods. Only
  currency use, Hinekora's Lock, Awakener's Orb and Deepwater crafting call `GameEvents.ResolveCurrencyCrafted`; the
  bench, Harvest, Recombinator, Syndicate safehouse, Bestiary, lab enchants, corruption and Eldritch altars, vendor and
  divination recipes and others change mods without it. The Recombinator would also copy raised values onto a new item.
  With the view, any change to the mods breaks the fingerprint, from every path at once, and disabling the mod returns
  every item to normal.
- **Revert = as it was**: the modifier acts on the stored original values, so an Exalted Orb on a Miraged item gives the
  original mods plus one new mod and no Mirage; Hinekora's Lock previews the same. A `CurrencyCrafted` subscriber strips
  the stale key from the result so saves stay clean. Keys left by other paths are inert (fingerprint mismatch) and are
  stripped by the next craft.
- Changes that do not touch mods (quality, sockets, links, colours, a Vaal Orb "no change" outcome) keep the
  fingerprint, so they keep the Mirage (D5).
- **Raise**: each value `v` of a non-excluded stat on an Implicit or Explicit mod (crafted, fractured, influenced,
  synthesised and eldritch included; enchants, hidden and scourge mods not) becomes
  `sign(v) * floor(|v| * (1000 + permille) / 1000)`, the round-down of the game's own mod-effect scaling
  (`ItemModStats.Scale`, `src/GameServer.Gateway/Item/ItemModStats.cs:310`). Both numbers of "Adds X to Y" rise.
  Round-down already keeps values of 3 and less at +25% (3 x 1.25 = 3.75 -> 3), so +1/+2 Arrows, +1 charges and flags
  never change.
- **Exclusions** (exact, for values above 3): stats generated from client.db by id pattern and reviewed by hand: gem,
  skill and support levels (`*_level*`, "Socketed Gems are Supported by Level X", granted or triggered skill levels),
  counts (`number_of_*`, additional projectiles/arrows/chains/pierce/curses/totems/minions), maximum charges, sockets,
  boolean flags, and the divisor of "per X" stats (raising "per 10 Strength" makes the mod worse). `Stats.IsScalable`
  cannot decide this: it is 1 for `number_of_additional_arrows` and `local_socketed_gem_level_+`. The user reviews the
  list (P5).
- **Roll**: one percentage per item, 2.5% steps from 2.5% to 25% (10 tiers); weights in D8.
- **Who**: identified rare items of the allowed classes (D3), not Mirrored, not unique, not already Miraged (D4).
- Vanilla clients see the raised numbers and the foil header. The server half adds no LECE gameplay content, so
  `LeceHandshake` does not refuse them.

## Design: framework hook (LocalExile PR)

- `GameEvents.ItemModsView` (name open): `Func<Item, ItemModsView?>`, record
  `ItemModsView(IReadOnlyList<ItemMod> Mods, byte? RelicStyle)`: a derived replacement for the item's own mods and
  relic style, never saved. League-filtered and with a `Revision`, like `GameEvents.ItemExtraMods`
  (`src/GameServer.Gateway/Modding/GameEvents.cs:1531-1536`), which is the model to copy.
- Readers that use the view: the item's mods in the wire (`src/GameServer.Core/Protocol/Instance/InstanceItems.cs`,
  through a static `Item.ModsViewOf` wired next to `ModsWireOf`/`ExtraModsOf` at `GameEvents.cs:322-323`), the relic
  flag 0x10 and its u8 (`InstanceItems.cs:534-541`), `ItemModStats.AllMods` (`ItemModStats.cs:42`) with its cache
  revision (`ItemModStats.cs:403`, `GameLogic.cs:35`), and every other reader P2 finds (requirements, local weapon and
  armour properties, item-granted skills).
- Readers that keep stored values: crafting, saves, trade and inventory checks, `ItemCrafter`.
- Names no mod. Documented in `Agents/docs/dev/modding.md` (hook list).

## Design: client half (LECE) and the LECE extension

The stock LECE SDK has `ITooltipService`: it adds sections of `TooltipLine(Text, Color, Centered, RgbaColor)` after
`ui.item_popup_rebuild` (0x16bda90), with rich-text markup `<rgb()>`, `<size:N>`, `<bold>`, `<italic>`,
`<bg:argb()>`, `<outlinecolour:argb()>`, and `InvalidateHoveredItemTooltip()` rebuilds the popup on the next UI tick.
It cannot animate a line, touch stock lines (`TooltipAugmentMode.Replace` only replaces other augmenters' sections,
`TooltipService.cs:182-186`) or use another font. The extension (a PR to LocalExile/LocalExile-ClientExtender, which
calls itself a proposal outside LocalExile, so a fork may be needed):

| # | LECE extension | For | Work |
|---|---|---|---|
| X1 | Animated text effect for a tooltip line or span, e.g. `TooltipTextEffect.Shimmer(palette, period, wave)`: the native shim keeps the popup's label handles and re-sets their rich text at 20-30 Hz with per-glyph `<rgb()>` colours from a scrolling palette (sand gold, pale teal, lilac, white; optional `<outlinecolour>` pulse), only while the popup lives | the animated label and numbers | shim `src/native-shim/src/phase4_services.cpp` (per-frame tick, label text write as near `strip_rgb_markup`, `phase6_services.cpp:3123`), C# API, docs, example, shim tests |
| X2 | Stock line editor: after the rebuild, list the popup's stock labels with their kind (header, properties, requirements, implicit, explicit, crafted, fractured, flavour) and text; a mod may replace a line's text or put an X1 effect on spans | replace the "Foil (<variant>)" header (ClientStrings 7131) with "Miraged (+12.5%)"; shimmer the numbers in mod lines | RE of the ItemPopup section and label tree (`.codexmind/regressions/tooltip-normal-items-and-identity.md`, `ui.item_popup_build_sections` 0x16c5740, `ui.item_popup_add_section_control` 0x16c5d80, `ui.item_popup_create_text_line` 0x08a0e70) for every build in `address_table.cpp` (3.29.3c and 3.29.3d) |
| X3 | Item facts: rarity, class and relic variant in `HoveredItemInfo` if missing, plus a request/answer with the server over the host ruleset (C->S 0x02CA / S->C 0x02C9: LocalExile's `Client` channel and `GameEvents.RulesetAction`) | the client half must know the item is Miraged and its percentage | small SDK addition; the server half answers by inventory id and grid |
| X4 | Optional: own font for a span (LECE already patches UI font settings, `UiFontSettingsPatcher.cs`) | a "mirage" typeface | RE of per-label font choice; only if wanted after X1 (D10) |

- Number rule: on a Miraged item every number in implicit and explicit lines shimmers, except lines of excluded stats
  (the client half ships the exclusion list as line templates). In the Alt view only the value shimmers, not the
  "(min-max)" range. An exact line-to-mod map (RE of the stat-line builder) is a stretch goal. Optional: also shimmer
  the raised property values (Armour, Physical Damage, ...).
- Fallback if X1 cannot write labels in place: `InvalidateHoveredItemTooltip()` at 10-15 Hz (full rebuild; check
  flicker and cost).
- Performance: animate only visible popups (hovered and compared items); measure frame time with and without.
- Without X3 the client half can still tell a Miraged item (rare with the reserved relic variant) but not its
  percentage: the header then says just "Miraged".

## Look (item art)

The view gives a Miraged item a relic style (not saved). Which one is D9.

| Option | Look | Verdict |
|---|---|---|
| New influence bit (Base `+0xc6`, bits 6-7) | none: the client draws only 6 influences (`InfluenceTags`/`InfluenceExalts` have 6 rows, art chosen in code) | **Rejected** |
| New Mods flag bit (bit 0, bits 11-15 via `GameEvents.ItemModsWire` `ExtraFlags`) | unknown, probably nothing | Probe only (P10) |
| **Relic / foil** (Mods flag bit 4 + u8 `RelicItemEffectVariations` row) | animated iridescent foil; 13 variants incl. 6 "Celestial" galaxy gradients | **Base look**: already serialized and live-verified on uniques and a rare Valdo Map |
| Mirrored (bit 1) | flipped art, "Mirrored" line | Rejected: Miraged items must stay modifiable |
| Hinekora's Lock (bit 8) | purple glow | Rejected: Foreseeing semantics and tooltip |
| `ItemVisualShaderEffect` 0 `Hologram` / 7-8 `SupporterHologram*` | hologram shader | Chosen by data: `ItemVisualIdentity.__col60` lists an art's shader rows (stock: only `PrimordialWatchstone2` [2,1], `PrimordialWatchstone4` [17]); needs LECE (L6) |

Relic variants: 0 Default_Foil, 1 Amethyst, 2 Verdant, 3 Ruby, 4 Cobalt, 5 Sunset, 6 Aureate, 7 Celestial Quartz,
8 Celestial Ruby, 9 Celestial Emerald, 10 Celestial Aureate, 11 Celestial Pearl, 12 Celestial Amethyst. Candidates:
11, 7, 1, 5. The stock header says "Foil ({0})" (ClientStrings 7131) with the variant name; X2 replaces it.

| # | LECE look | How | Verdict |
|---|---|---|---|
| L1 | Own shimmer colours | `RelicItemEffectVariations` is not appendable: replace one stock gradient DDS (`Art/2DArt/Lookup/Gradients/*.dds`, `nativeClient.replaces`) with a generated mirage gradient; or add the table to LECE's appendable allowlist (RE: no fixed row count) and append a "Mirage" row | **Good**; replacing changes real foils of that variant too, so pick a rare one (12) |
| L3 | Own inventory art | appended `ItemVisualIdentity` rows with generated DDS, set as the item's `VisualIdentity` | One row per base; only on request |
| L4 | Worn shimmer | weapons: appended `ItemVisualEffect` row in `VisibleItem.EffectVisual`; armour: appended `BuffVisuals` row on a server buff | Needs a general framework hook: `Equipment.cs:404-424` fills worn effects only from MTX cosmetics |
| L5 | Ground look | appended `DropEffects` row, or `IWorldService.PlayEffect` | Low priority |
| L6 | Stock shader on the art | appended `ItemVisualIdentity` copy of the base's row with `__col60` = [0] (or [7], [8]) | Good, one row per base, generated by the client half |
| L7 | Own shader | replace the shader source of an unused effect (Hologram 0, SupporterHologram 7-8) through `nativeClient.replaces` | Unverified (P12) |

## Phase 0: probes (real client, `scripts/dev/live.ps1`, read `logs\`)

Server half (no LECE needed):

- **P1 Raised numbers in the client**: a throwaway dev command writes +25% values straight into a rare's mods. Check
  the normal and Alt tooltip (values above the tier range, tier header), weapon and armour property lines, the
  character sheet, save/load, trade, stash and vendor.
- **P2 Value readers**: list every server reader of `ItemMod.Values` outside `ItemModStats.AllMods` and decide which
  must see the view.
- **P3 Modification paths**: list every path that changes an item's mods (currency, bench, Harvest, Recombinator,
  safehouse, Bestiary, lab enchants, altars, recipes, ...). After Phase 1, apply each to a Miraged item and confirm it
  reverts, and that quality, socket, link and colour currencies keep the Mirage (D5).
- **P4 Foil on rares**: variants 0-12 on rare items of each allowed class; screenshots of the best 3-4 for D9.
- **P5 Exclusion list**: generate it from client.db (stats of rare-rollable mods: patterns above, values over 3) for
  the user to review.

LECE:

- **P6 LECE setup**: install LECE into the local client, start through `live.ps1`, confirm the handshake in `logs\`.
- **P7 Gradient swap (L1)**: replace one gradient DDS with a generated test gradient; confirm the foil uses it.
- **P8 Tooltip internals (X1, X2)**: on each LECE build, find the ItemPopup label tree, the section kinds, a label
  text write and a per-frame tick; measure per-glyph markup rewritten at 20-30 Hz on three popups.
- **P9 Item facts (X3)**: what `HoveredItemInfo` already exposes; a ruleset request/answer round trip.

Optional look probes: **P10** unknown Mods flag bits through `ItemModsWire`; **P11** shader identity (L6: appended
`ItemVisualIdentity` rows with `__col60` [0] and [7], then document `__col60` in `Agents/docs/protocol/13-items.md`
§2f); **P12** own shader (L7: find Hologram's shader source, replace it with a colour shift, confirm it recompiles on
DX11/DX12/Vulkan).

## Phase 1: build

1. Framework hook `ItemModsView` with `stat-builds` CPU before/after (LocalExile branch).
2. Server half, mod `mirage-items`: `Mirage(Item, permille)` with the checks, the view subscriber with the exclusion
   list and a per-item cache, the `CurrencyCrafted` cleanup, the refusals (D4, D6), the X3 answer; a `mirage[:percent]`
   dev state in gm-commands.
3. LECE extension: X3, X2, then X1 (X4 only on request).
4. Client half: header replacement, the label and number shimmer, the gradient (L1).

## Phase 2: user decisions

- **D1** How it is obtained: own currency, a drop in recreated "Mirage of ..." areas, an encounter reward, a vendor.
- **D2** Name: "Miraged" (clashes with the Faridun league) or another word.
- **D3** Classes: weapons, armour, shields, quivers, rings, amulets, belts, jewels (abyss, cluster?); not maps, flasks,
  tinctures, gems, currency.
- **D4** Miraging a Miraged item again: refused, or a reroll of the percentage from the originals.
- **D5** Quality, socket, link and colour currencies: keep the Mirage (as designed) or end it too.
- **D6** Mirror of Kalandra: refused, or the copy is not Miraged.
- **D7** Corrupted rares: can they be Miraged.
- **D8** Weights of the 10 percentage tiers.
- **D9** The look: foil variant or own gradient (L1), shader (L6/L7), worn and ground effects (L4/L5).
- **D10** Own font (X4) or the stock font with the animated colours.

## Phase 3: PRs (at most 3 open)

- LocalExile: the `ItemModsView` hook, `modding.md` entry, CPU numbers, one status line; this plan file removed.
- LocalExile-ClientExtender: X1-X3 (and X4) with docs, an example and an SDK version bump.
- LocalExile-Mods: `mirage-items` (server and LECE client halves) and the gm-commands dev state.
- Follow `Agents/docs/dev/review-checklist.md` and `pr-checks.md`.
