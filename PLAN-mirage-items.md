# Plan: Mirage items

Branch `feat/mirage-items` (from `main` 6d4c0b183). This file is the handoff plan and is removed before the PR is ready.

## Goal

A rare item can be **Miraged**. A Miraged item:

- has every number on its implicit and explicit mods raised by one rolled percentage, +2.5% to +25%, except discrete
  values such as "+2 Arrows" or gem levels;
- returns to exactly what it was when any other modifier is applied: original numbers, no Mirage, and then the
  modifier applies as usual;
- shows an animated, shimmering "Miraged" label in its own font, and its raised numbers shimmer too (LECE client half
  plus a LECE extension);
- has its own foil gradient and the hologram shader on its art.

Players get it from rare drops in Mirages and from a new currency, the Mirror of Mirage.

It is an add-on to the `mirage` mod (LocalExile-Mods `mods/mirage`: Faridun's captive djinn, the Wishes and the Mirage
of the map), as its own mod `mirage-items` that depends on it.

## Decisions

| # | Point | Decision |
|---|---|---|
| 1 | Values | Variant B: the raised numbers are the item's real mod values (any step, exact exclusion list), not the `local_explicit_mod_effect_+%` implicit |
| 2 | Other modifiers | Any other modifier ends the Mirage and restores the item as it was |
| 3 | Shimmer | Animated, on the label and on the numbers |
| 4 | LECE | Extended where the stock SDK cannot do it |
| D1 | Sources | Rares dropped in a Mirage (the `mirage` mod's Mirage of the map) are Miraged at 10%; the Mirror of Mirage currency (below) |
| D2 | Name | "Miraged" on the item; ContentData key `LxMirage` (the `mirage` mod's instance keys are `mirage.*`) |
| D3 | Classes | Weapons; body armour, helmets, gloves, boots; shields and quivers; rings, amulets, belts; jewels and abyss jewels. Not cluster jewels, flasks, tinctures, maps, gems, currency |
| D4 | Miraged again | The Mirror of Mirage rerolls the percentage from the original values |
| D5 | Quality, sockets, links, colours | Keep the Mirage: only mod changes end it |
| D6 | Mirror of Kalandra | Refused on Miraged items |
| D7 | Corruption | Any corruption ends the Mirage, even an outcome that changes no mod; corrupted items cannot be Miraged |
| D8 | Weights | +2.5% 20, +5% 17, +7.5% 14, +10% 12, +12.5% 10, +15% 8, +17.5% 7, +20% 5, +22.5% 4, +25% 3 (sum 100) |
| D9 | Look | A new `RelicItemEffectVariations` row "Mirage" with its own gradient (LECE extension X5), and the stock Hologram shader on the art (L6). No own shader, worn or ground effects |
| D10 | Font | Own font: Uncial Antiqua (SIL OFL), for the label and the shimmering numbers (X4) |
| D11 | Percentage | Shown only while the advanced-tooltip key (Alt) is held: "Miraged", with Alt "Miraged (+12.5%)" |
| D12 | Currency | Name "Mirror of Mirage". Outside a Mirage it drops a hair more often than the Mirror of Kalandra (its weight x 1.1); in a Mirage 10 times that |
| D13 | Add-on | A separate mod `mirage-items` with `"depends": ["Game", "mirage"]`, so `mirage` itself keeps working without LECE |

## Constraints

- No client-archive writes, and `ClientBuilds.cs` stays strict. LECE (LocalExile-ClientExtender, `Client/Mods/`, no
  edits to `Game.exe` or the archives) adds the rows, files and tooltip behaviour.
- **Every player needs LECE and the mod's client half.** The currency (`BaseItemTypes`, `CurrencyItems`) and the relic
  row are gameplay rows, so `LeceHandshake.ContentRefusal` (`src/GameServer.Gateway/Modding/LeceHandshake.cs:38-49`)
  refuses clients whose gameplay digest does not match within 15 s (`Agents/docs/dev/modding.md:356-361`).
- Layer: Mirage is custom content, so it is a **mod** (LocalExile-Mods `mods/mirage-items`), dual: server half plus
  LECE client half, loaded after `mirage` and reloaded with it (`depends`, `Agents/docs/dev/modding.md:29`). `mirage`
  needs no client mod (its README) and stays so: only servers that add `mirage-items` need LECE. The framework only
  gets general hooks that name no mod. A replicated league never lists the mod. Dev commands go in the gm-commands mod.
- Hot path: stat building and item-stat lookup (`Agents/docs/dev/performance.md#hot-paths`). The framework hook below
  needs before/after `stat-builds` CPU measurements in its PR.
- No copyrighted assets in git: the font is OFL, the gradient and the currency art are generated or drawn for the mod.
- Tests are run locally only and never committed.

## Design: values (server half)

- **Stored**: `Item.Mods` keep the **original** values. `Item.ContentData["LxMirage"] = "1;<permille>;<fingerprint>"`:
  format version, the percentage in tenths (25-250) and a hash of the section, hash and values of every mod. Nothing
  else about the item changes in the save.
- **Shown**: a new general hook (next section) gives a derived view of the item for the wire and stat building, never
  saved. The mod's subscriber returns the raised values, the Mirage relic row and the hologram art only while the
  fingerprint still matches `Item.Mods` and the item is not corrupted; otherwise it returns null and the item is plain
  again.
- **Why not bake the values into `Item.Mods`**: reverting would need a hook in every path that changes mods. Only
  currency use, Hinekora's Lock, Awakener's Orb and Deepwater crafting call `GameEvents.ResolveCurrencyCrafted`; the
  bench, Harvest, Recombinator, Syndicate safehouse, Bestiary, lab enchants, corruption and Eldritch altars, vendor and
  divination recipes and others change mods without it. The Recombinator would also copy raised values onto a new item.
  With the view, any change to the mods breaks the fingerprint, from every path at once, and disabling the mod returns
  every item to normal.
- **Revert = as it was**: the modifier acts on the stored original values, so an Exalted Orb on a Miraged item gives the
  original mods plus one new mod and no Mirage; Hinekora's Lock previews the same. A `CurrencyCrafted` subscriber strips
  the stale key from the result (mods changed or corrupted) so saves stay clean. Keys left by other paths are inert and
  are stripped by the next craft.
- Changes that touch neither mods nor corruption (quality, sockets, links, colours) keep the Mirage (D5). Corruption
  always ends it (D7), including a Vaal Orb outcome that changes no mod.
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
- **Roll**: one percentage per Mirage, weighted by D8.
- **Who**: identified, not corrupted, not Mirrored, not unique rares of the D3 classes. A Miraged item can be Miraged
  again (new roll, D4). The Mirror of Kalandra is refused on Miraged items (D6, `GameEvents.CurrencyRefusal` or
  `MirroredCurrencyUse`).

## Design: sources (server half)

- **Mirage**: the `mirage` mod's own test, `MirageSource.IsMirage(player)` (`mods/mirage/Server/MirageSource.cs:112`:
  the instance's kept area stat 22366 `map_is_djinn_recreated_area`), referenced through `depends`. A rare of a D3
  class generated there is Miraged at 10% when it is created, through `GameEvents.GroundItemPreparing` (kills and
  containers alike; `mirage` already uses it for `MirageMaps.Prepare`). P13 confirms it also sees Djinn's Caches
  (`GameEvents.RunChestDrops(player, "mirage", ...)`, `MirageCaches.cs:56`), wish caches and strongboxes, and that
  Reflecting Mist pairs (`MirageReflection`) are left alone.
- **Mirror of Mirage**: a new stackable currency. Right-click, then left-click a rare: Mirages it, or rerolls the
  percentage of a Miraged one. Refused, with the stock refusal message, on anything outside "Who".
  - Client rows in the client half's `.datpatch.json`, as LECE's `examples/DualMod.SiphonOrb`: an `ItemVisualIdentity`
    row with the generated art, a `BaseItemTypes` row cloned from a stock orb (class `StackableCurrency`), a
    `CurrencyItems` row (stack size, directions, description).
  - Server: `ItemCatalog.RegisterOverlay` (`src/GameServer.Gateway/Item/ItemCatalog.cs:85`) with the row from
    `ContentRowMap.Find`, use through `GameEvents.CurrencyUse`.
  - Drops (D12): a currency pool entry (`DropPoolOverlays.Register`, `src/GameServer.Gateway/Data/DropPoolOverlays.cs`)
    with the Mirror of Kalandra's live weight x 1.1, read from the loaded currency table at mod load (today 0.001 at
    drop level 35, `sql/updates/world/2026_12_06_013941_complete_329_parity_and_future_pools.sql:44`), same drop level.
    A pool entry cannot see a Mirage (`DropContext` has no area stats; a Mirage has its map's area id), so in a Mirage
    a `GameEvents.Drops` subscriber sets the factor `roll.Weights.Items[<id>] = 10` (`DropWeights.cs:19-22`); P13
    checks the factor reaches overlay entries and chest drops. Both numbers are mod settings.
  - Rarity note: at 0.001 of a ~4,162 currency table total (`ItemDrops.cs:186` fallback) the Mirror of Kalandra is
    about 1 in 4 million currency drops; the Mirror of Mirage is then about 1 in 3.8 million outside a Mirage and 1 in
    380,000 inside, so Miraged rares from Mirages (10%) stay the main source.
  - Art: see "Palette and currency icon".

## Design: framework hook (LocalExile PR)

- `GameEvents.ItemView` (name open): `Func<Item, ItemView?>`, record
  `ItemView(IReadOnlyList<ItemMod>? Mods, byte? RelicStyle, ushort? VisualIdentity)`: a derived replacement for the
  item's own mods, relic style and art, never saved; null fields keep the stored ones. League-filtered and with a
  `Revision`, like `GameEvents.ItemExtraMods` (`src/GameServer.Gateway/Modding/GameEvents.cs:1531-1536`), which is the
  model to copy.
- Readers that use the view: the wire (`src/GameServer.Core/Protocol/Instance/InstanceItems.cs`, through a static
  `Item.ViewOf` wired next to `ModsWireOf`/`ExtraModsOf` at `GameEvents.cs:322-323`): the item's mods, the relic flag
  0x10 and its u8 (`InstanceItems.cs:534-541`), the Base component's `VisualIdentity` (`InstanceItems.cs:497`);
  `ItemModStats.AllMods` (`ItemModStats.cs:42`) with its cache revision (`ItemModStats.cs:403`, `GameLogic.cs:35`); and
  every other reader P2 finds (requirements, local weapon and armour properties, item-granted skills).
- Readers that keep stored values: crafting, saves, trade and inventory checks, `ItemCrafter`.
- Names no mod. Documented in `Agents/docs/dev/modding.md` (hook list).

## Design: client half (LECE) and the LECE extension

The stock LECE SDK has `ITooltipService`: it adds sections of `TooltipLine(Text, Color, Centered, RgbaColor)` after
`ui.item_popup_rebuild` (0x16bda90), with rich-text markup `<rgb()>`, `<size:N>`, `<bold>`, `<italic>`,
`<bg:argb()>`, `<outlinecolour:argb()>`; `ItemTooltipContext.IsAltHeld` tells the Alt view, and
`InvalidateHoveredItemTooltip()` rebuilds the popup on the next UI tick. It cannot animate a line, touch stock lines
(`TooltipAugmentMode.Replace` only replaces other augmenters' sections, `TooltipService.cs:182-186`), use another font
in a tooltip or append to `RelicItemEffectVariations`. The extension (a PR to LocalExile/LocalExile-ClientExtender,
which calls itself a proposal outside LocalExile, so a fork may be needed):

| # | LECE extension | For | Work |
|---|---|---|---|
| X1 | Animated text effect for a tooltip line or span, e.g. `TooltipTextEffect.Shimmer(palette, period, wave)`: the native shim keeps the popup's label handles and re-sets their rich text at 20-30 Hz with per-glyph `<rgb()>` colours from a scrolling palette (sand gold, pale teal, lilac, white; optional `<outlinecolour>` pulse), only while the popup lives | the animated label and numbers | shim `src/native-shim/src/phase4_services.cpp` (per-frame tick, label text write as near `strip_rgb_markup`, `phase6_services.cpp:3123`), C# API, docs, example, shim tests |
| X2 | Stock line editor: after the rebuild, list the popup's stock labels with their kind (header, properties, requirements, implicit, explicit, crafted, fractured, flavour) and text; a mod may replace a line's text or put an X1 effect or X4 font on spans | replace the "Foil (<variant>)" header (ClientStrings 7131) with "Miraged" / "Miraged (+12.5%)"; shimmer the numbers in mod lines | RE of the ItemPopup section and label tree (`.codexmind/regressions/tooltip-normal-items-and-identity.md`, `ui.item_popup_build_sections` 0x16c5740, `ui.item_popup_add_section_control` 0x16c5d80, `ui.item_popup_create_text_line` 0x08a0e70) for every build in `address_table.cpp` (3.29.3c and 3.29.3d) |
| X3 | Item facts: rarity, class and relic variant in `HoveredItemInfo` if missing, plus a request/answer with the server over the host ruleset (C->S 0x02CA / S->C 0x02C9: LocalExile's `Client` channel and `GameEvents.RulesetAction`) | the percentage for the Alt view | small SDK addition; the server half answers by inventory id and grid |
| X4 | Own font for a tooltip span: the mod ships a TTF, LECE registers it (it already patches UI font settings, `UiFontSettingsPatcher.cs`, and ships `UiShowcaseBold.ttf` in `examples/UiShowcase`) and X2 spans can name it | Uncial Antiqua on the label and the numbers | RE of the per-label font choice in the popup |
| X5 | `RelicItemEffectVariations` in the appendable allowlist (`Dat64SchemaRegistry.AppendableRegistryTables`, checked in `DatPatchMerger.ValidateTableAppendable`) | the "Mirage" foil row | RE that the client reads the row through the table (no fixed 13-row bound, `__col3` 1 plain / 2 celestial) and loads its DDS; schema, docs |

- The client half knows an item is Miraged from its relic row (the appended "Mirage" row is used by nothing else); the
  percentage comes from X3 and is shown only in the Alt view (D11).
- Number rule: on a Miraged item every number in implicit and explicit lines shimmers in Uncial Antiqua, except lines
  of excluded stats (the client half ships the exclusion list as line templates). In the Alt view only the value
  shimmers, not the "(min-max)" range. An exact line-to-mod map (RE of the stat-line builder) is a stretch goal.
  Optional: also shimmer the raised property values (Armour, Physical Damage, ...).
- Fallback if X1 cannot write labels in place: `InvalidateHoveredItemTooltip()` at 10-15 Hz (full rebuild; check
  flicker and cost).
- Performance: animate only visible popups (hovered and compared items); measure frame time with and without.

## Look (item art)

- **Foil**: the view sends the appended "Mirage" `RelicItemEffectVariations` row (X5; its index from
  `ContentRowMap.Find`). Its gradient is a generated sand-gold/teal/lilac DDS under the mod's
  `Art/2DArt/Lookup/Gradients/` path. Real foils keep their stock rows (Voidborn Reliquary sends 1-6, Valdo 7-12).
- **Hologram (L6)**: for each art row used by a D3 base (1,053 bases, 523 distinct `ItemVisualIdentity` rows, cluster
  jewels excluded), the client half appends a copy with `__col60` = [0] (Hologram) and a new unused HASH16; the server
  half maps base art to hologram art and the view sends it as `VisualIdentity`. Items with a skin transfer or another
  art keep theirs. `__col60` is used by stock data only on `PrimordialWatchstone2` [2,1] and `PrimordialWatchstone4`
  [17]; P11 confirms Hologram renders and documents `__col60` in `Agents/docs/protocol/13-items.md` §2f.
- Rejected: a new influence bit (the client draws only 6), Mirrored and Hinekora's Lock looks, own shader, worn and
  ground effects. A new Mods flag bit stays an optional probe (P10).

## Palette and currency icon

- Palette (proposed, one set for the foil gradient, the X1 shimmer and the icon): sand gold `#D8B26A`, pale teal
  `#8FD9CF`, lilac `#B8A2E6`, pearl white `#F4EFE6`; bronze shadow `#4A3420`.
- Icon: generated by the user with Nano Banana (Gemini image model), 1:1, highest resolution, on flat black (these
  models draw a fake checkerboard when asked for transparency); cut out to an RGBA PNG, 512x512 source in the mod's
  `assets-src/` like `examples/DualMod.SiphonOrb`, DDS at the stock 1x1 currency art size generated locally (P15).
  Original design, no copy of the Mirror of Kalandra or other game art. Four candidates (1024x1024 JPG, black
  background) are in `PLAN-mirage-items/mirror-of-mirage-1..4.jpg`, kept here only for handoff: the chosen one moves to
  the mod's `assets-src/` and the folder is removed with this plan. Prompt:

```text
A single fantasy currency item icon for a dark fantasy action RPG, in the painterly, semi-realistic 3D rendered style
of classic ARPG inventory art. The item is the "Mirror of Mirage": a small ornate hand mirror whose glass is shaped
like a pointed desert arch (keyhole arch). The frame is sun-bleached sandstone inlaid with tarnished antique gold,
carved with swirling wind-and-sand motifs like a djinn's smoke; the short handle is wrapped in faded teal silk with a
small lilac gem at its end. The mirror glass does not reflect the viewer: it shows a shimmering desert mirage, a
rippling heat haze over distant dunes, with an iridescent oil-slick sheen flowing from sand gold (#D8B26A) through
pale teal (#8FD9CF) and lilac (#B8A2E6) to pearl white (#F4EFE6). A faint, slightly offset ghost double of the mirror
outline hovers around it, as if the object itself were a mirage. A few glowing grains of golden sand drift around it.
Three-quarter view, slightly tilted, centered, filling about 85% of the frame, clean silhouette that still reads at
64 pixels. Warm rim light from the upper left, soft magical glow, deep bronze shadows (#4A3420), high detail, sharp
focus. Isolated on a perfectly flat, pure black background (#000000), no floor, no cast shadow, no text, no letters,
no watermark, no border, no UI, no checkerboard pattern.
```

## Phase 0: probes (real client, `scripts/dev/live.ps1`, read `logs\`)

Server half:

- **P1 Raised numbers in the client**: a throwaway dev command writes +25% values straight into a rare's mods. Check
  the normal and Alt tooltip (values above the tier range, tier header), weapon and armour property lines, the
  character sheet, save/load, trade, stash and vendor.
- **P2 Value readers**: list every server reader of `ItemMod.Values` outside `ItemModStats.AllMods`, and of
  `RelicStyle` and `VisualIdentity`, and decide which must see the view.
- **P3 Modification paths**: list every path that changes an item's mods or corrupts it (currency, bench, Harvest,
  Recombinator, safehouse, Bestiary, lab enchants, altars, recipes, Vaal side areas, Djinn-Touched Vaal, ...). After
  Phase 1, apply each to a Miraged item and confirm it reverts, and that quality, socket, link and colour currencies
  keep the Mirage.
- **P5 Exclusion list**: generate it from client.db (stats of rare-rollable mods: patterns above, values over 3) for
  the user to review.
- **P13 Sources**: with `mirage` loaded, confirm `GroundItemPreparing` sees every rare of a Mirage (monsters, Djinn's
  Caches, wish caches, strongboxes, Breaches) and runs after `MirageMaps.Prepare`; confirm the `DropWeights.Items`
  factor applies to the Mirror of Mirage's overlay entry in kills and chests (a dev setting with a huge weight).

LECE:

- **P6 LECE setup**: install LECE into the local client, start through `live.ps1`, confirm the handshake and the
  refusal of a client without the mod's client half in `logs\`.
- **P7 Relic row (X5)**: append a test `RelicItemEffectVariations` row with a generated gradient; confirm the foil uses
  it on 3.29.3c and 3.29.3d and that stock rows 0-12 are unchanged.
- **P8 Tooltip internals (X1, X2)**: on each LECE build, find the ItemPopup label tree, the section kinds, a label
  text write and a per-frame tick; measure per-glyph markup rewritten at 20-30 Hz on three popups.
- **P9 Item facts (X3)**: what `HoveredItemInfo` already exposes; a ruleset request/answer round trip.
- **P11 Hologram (L6)**: appended `ItemVisualIdentity` copies with `__col60` [0] for one base of each class; screenshots
  in inventory, stash, ground and tooltip.
- **P14 Font (X4)**: find how a popup label picks its font; show one span in Uncial Antiqua.
- **P15 Currency**: the Mirror of Mirage rows following `examples/DualMod.SiphonOrb` on both builds: icon, stack,
  tooltip, right-click targeting.

Optional: **P10** unknown Mods flag bits through `ItemModsWire`.

## Phase 1: build

1. Framework hook `ItemView` with `stat-builds` CPU before/after (LocalExile branch).
2. Server half, mod `mirage-items`: `Mirage(Item, random)` with the checks and D8 weights, the view subscriber with the
   exclusion list, relic row, hologram art map and a per-item cache, the `CurrencyCrafted` cleanup, the Mirror of
   Kalandra refusal, the Mirage-area drops, the Mirror of Mirage (catalog, use, drops), the X3 answer; a
   `mirage[:percent]` dev state in gm-commands.
3. LECE extension: X5, X3, X2, X1, X4.
4. Client half: `.datpatch.json` (currency, relic row, hologram art rows), generated gradient and currency art, the font,
   header replacement, the label and number shimmer.

## Still open

- The exclusion list (P5 output, reviewed by the user).
- The palette (proposed above) and which icon candidate to use; the gradient DDS is shown to the user before Phase 1
  step 4.

## Phase 3: PRs (at most 3 open)

- LocalExile: the `ItemView` hook, `modding.md` entry, CPU numbers, one status line; this plan file and the `PLAN-mirage-items/`
  folder removed.
- LocalExile-ClientExtender: X1-X5 with docs, an example and an SDK version bump.
- LocalExile-Mods: `mirage-items` (server and LECE client halves, `depends` on `mirage`) and the gm-commands dev state.
- Follow `Agents/docs/dev/review-checklist.md` and `pr-checks.md`.
