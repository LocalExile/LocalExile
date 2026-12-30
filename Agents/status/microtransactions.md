# Status: Microtransactions and cosmetics

Part of [Status](../Status.md); what to build next in this area is in
[Roadmap](../Roadmap.md).

## Works (verified with the real client)

- Shop portal effects as game data (dev): `/cosmetic list [filter]`, `/cosmetic portal <name, number or part of a
  name>` (`CosmeticCatalog.Matches`: an ambiguous piece lists the matching effects with their numbers instead of
  applying the first), `/cosmetic off`.
  A portal cosmetic is the portal's own 0x008f variation (+0x26, a `MicrotransactionPortalVariations` row), so the
  client draws the shop effect in place of the base portal — also for portals already standing, which are listed again
  — with no second object, store or balance (seen live 2026-10-21: the Black Hole effect replaces the base portal
  visual on all six portals — its flat disc is the real art, and the client keeps each rig's own orientation, ignoring
  the object's rotation and the portal type; `/portal_rotation` is the dev knob for a rig that does come out
  misoriented); the choice is saved per character (`PortalCosmetic` in the save, verified to survive a relog).
  Code: `Cosmetics.cs`, `InstanceMapDevice.Portal`, Gateway (`ResendMapPortals`, `/cosmetic`).
  Docs: [21](../docs/protocol/21-hideouts.md) §5.
- Microtransactions: every account owns every cosmetic the client can show (the 7721 `MtxTypes` rows with an
  `MtxTypeGameSpecific` row); the Microtransactions panel (N), the store's ALREADY OWNED marks and the Cosmetics tab
  (K) load (C→S 0x1f2 → S→C 0x1f4, hideout and guild lists empty via 0x1f5 / 0x1f4);
  a pick in the Cosmetics tab (C→S 0x1f9) is saved per character and worn (S→C 0x1f3, also on every area entry);
  in the world: equipment skins and weapon effects (including the bow in its left-hand model slot), attachments and character effects on the model (Inventories component
  references), footprints through the stats, portals (the map device's), cursors and flask skins.
  Verified live 2026-10-23.
  Verified live 2026-11-12: a pet (Kiwi: spawned, beside the player again after a teleport, gone when the slot is
  emptied; rejoining its owner across disconnected arena rooms is built, not yet checked live; not yet the
  idle-relaxed animations, e.g. the Goblin Troupe's song) and a portrait in the character panel.
  Built, awaiting live verification: the portrait on the selection screen, skill effects (the Cosmetics tab's skill
  slots, picked with C→S 0x1fa, the effect's stats on that skill,
  Righteous Fire's ring and buff visuals, reservation-buff skill cosmetics such as Tempest Shield, auras, heralds and
  Arctic Armour, shock/chill/freeze ailment visuals, restyled at once when picked, and the projectile and explosion of
  projectile skills such as Fireball, and Smite's strike and aura buff in the Valkyrie, Unholy and Annihilation skins).
  Portrait frames (the Social Frame slot): a pick is saved and applies at the next login, as the client's own chat line
  says; the character list shows it at once. Verified live 2026-10-31: the client loaded the `SupporterIconFrame` art at
  selection and in game, and another player's client in a party; the frame stayed as it was through area changes until
  the next login, and emptying the slot went back to the default.
  Verified live 2026-11-12: a quiver skin on the worn quiver (a skin or weapon effect is drawn only on an item of a
  class it lists), the Goblin Shaman Skin's town and hideout form (the server sends the morph, its model and
  animation set), Alternate Charge Skins (the charge buffs name the skin's art), and a portal effect on a Portal
  Scroll's portal, which is listed twice so that a slow client cannot miss it and is restyled by a pick while it stands.
  Verified live 2026-11-22: Flask Effect slots (26-30, one per flask cell) restyle that cell's Mageblood flask buffs
  and flask phasing; Invisible Flask Effect hides them, at once when picked or emptied. A running utility flask's buff
  is sent again the same way, not yet checked by eye.
  Code: `InstanceMicrotransactions.cs`, `Microtransactions.cs` (`MtxCatalog`, `CosmeticEffects`), Gateway
  (`AnswerMtxRequest`, `PickCosmetic`, `Looks`, `CosmeticStats`), `CharacterSaves.Cosmetics`, `PetObject`,
  `SpawnPets`, `StepPetFollow`, `SkillSlots`.
  Pet walking applies entity speed modifiers to both the native movement stat and the arrival estimate;
  removing a modifier restores in-flight speed on the next tick.
  Equipped pets leave the old area with their owner and return if the transfer fails.
  Docs: [23](../docs/protocol/23-microtransactions.md).

## Partly working

- Apparitions follow the player and repeat on the area clock. Fade timing still needs live checks across skins.
- Armour and jewellery skins also show with nothing equipped in their slot (not checked live).
- Tiered MTX bytes (VisibleItem), incremental deltas (`0x1ff`–`0x205`, `0x0204` equip/unequip, `tag=2` passive jewel
  skill slots, `0x1f7`–`0x20f`), and mannequins (`0x5f`–`0x6f`) are built.
- Tier stats (`TieredMicrotransactions` __col6-8: Night Lotus vines, petal blood, Elemancer variations) join
  `CosmeticStats` at the worn tier. Seen live 2026-12-10 (on 0.7.3-beta as a core patch).
- Contagion spread art resolves worn skin IDs from `MtxTypes` in `client.db`; skins without `.ao` assets use the default.
- Kill streak (`KillstreakPresentation`): `mtx_current_killstreak_stacks` and its buff (BuffDefinitions 2104) count the
  kills while a worn cosmetic has a `..._track_killstreak(s)` stat. The 5 s window is Rampage's; no client table names
  one. Sent, not seen on screen; the tiers gated on a kill streak stay locked.
- Finishers (`OnKillEffect`): worn cosmetics emit native `S→C 0x0230` (`MicrotransactionOnKillEffect`, carrying
  `MicrotransactionOnKillEffects.HASH32` and the victim id) for `ObjectEffect1`/`ObjectEffect2`,
  `OnKillBeam`, effect packs and corpse scripts directly (live recheck pending).
  When the effect is done with the corpse (`CosmeticEffects.CorpseSecondsOf`) the body gets the visual-only
  `ritual_corpse_sink` buff. The area timer preserves corpse use for the party (live check pending).
- Past leagues' challenge tiers (Night Lotus, Chaosborn, Beastmaster, Victorious, Iridescent, Mischievous Hawker):
  their `…_league_challenges_completed` counts (and `virtual_effective_` forms) go out with the cosmetic stats at
  each league's top `TieredMicrotransactions` threshold (`CosmeticEffects.PastLeagueChallengeStats`). Tiers gated on
  play progress the server does not track yet (kill count, kill streak, collector sack wealth, Kalguuran Seafarer,
  the Chayula set) stay locked.
- Currency Orb Charge Effect: the orbs of the currencies the account has used are offered (Player +0x1e8 bits via
  private `0x2bc` flag 0x200, `UsedCurrencies.cs`). Picks and saved tiers require the matching account bit.
  The picked orb sends `mtx_currency_charges_active_tier`.
- Local cosmetic shop (`0x12c`–`0x139`, `0x204`–`0x206`, `0x26e`, `0x282`): resolves client SKUs (`MtxTypes.__col18`),
  acknowledges the requested package on `0x012d` (`0` / `242` / `243`), updates stash and open shop incrementally via
  `0x0204` without full `0x01f4` resends, and atomically grants `OriginatorsEffectBundle`, `AwakenersEffectBundle`, and
  the five-box `MysteryPackCurseOfTheAllflameBoxBundle` (verified live on 3.29.3d in Predictive and Lockstep: native
  Purchase Successful / Failed to purchase package UI, five Allflame boxes in Just Received and separate opens, unknown
  package rejection, and atomic 500-grant cap; other `MysteryBoxes.BundleId` SKUs still grant one box until verified).
- Cosmetics skill target lifetime and request validation (issue [#306](https://github.com/Wrathen/LocalExile/issues/306)).
  Key reuse across gem replacements and acceptance of stale/incompatible picks are reproduced in Gateway tests.
  Targets now retain keys only while unchanged; replacements and reappearances get fresh connection-local keys.
  Queued 0x1f3 refreshes sample current targets inside the send gate, with matching binding logs.
  0x1fa validates the current target and effect eligibility before changing the per-gem, per-slot saved choice.
  Automated coverage includes configured/cleared A → B → A, removal/reappearance, queueing, multiple skills,
  primary/totem slots, and preservation of Righteous Fire's saved art input.
  The reported native picker mismatch still needs user verification; packet tests do not establish a UI fix.
  Protocol evidence, limits and client acceptance steps: [23](../docs/protocol/23-microtransactions.md) §4.

- The Portal slot's two "random effect" choices give each portal a random effect; the panel's own display of the
  choice was not checked ([23](../docs/protocol/23-microtransactions.md) §4).
- Cosmetics whose stat the client reads only as a derived stat: the morphs (goblins, skeleton, Lunar and Wuzhiqi
  seen), the charge skins (seen) and the choices of art (surge, hit effect, ailment, mine and ring art, the
  phasing ring, chest effects, floating: sent, not seen on screen):
  [23](../docs/protocol/23-microtransactions.md) §3 and §4.

## Not working yet

- Cosmetics that count hits, blocks or skills used (kills, deaths, gold and currency pickups are counted;
  map-device kills use S→C 0x0091): [23](../docs/protocol/23-microtransactions.md) §4.
- The Ashbringer Wyvern, polymorph wand and pet morphs: [23](../docs/protocol/23-microtransactions.md) §4.
