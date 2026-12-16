# Phrecia: the last nine classes

Blind Prophet, Architect of Chaos, Servant of Arakaali, Wildspeaker, Bog Shaman, Herald, Daughter of Oshabi,
Puppeteer and Scavenger, through the `phreciaascendancies` mod. They are enabled with the other classes and use the
same read-only graph check ([Phrecia modules](phrecia-modules.md)).

**Not all checked live.** Node stats, granted skills and buff radii come from `data/client.db` (3.29.3c). Most stats
already run through existing item, mastery, keystone, `StatConditions` and `fx_modifiers` consumers; this list is
what these classes added or completed.

| Class | Added / completed | Already handled by existing consumers |
|---|---|---|
| Blind Prophet | Formless: passive `ShadeFormWhenHit` (lv 30, 20 s CD, 3 s duration, +100% stealth) triggers when hit | |
| Architect of Chaos | | Glimpse Chaos per-corrupted life/ES/all-res (`StatConditions.EquipmentAmountId`) |
| Servant of Arakaali | | Fatal Bite phys-as-chaos at max Power Charges (`fx_modifiers`); Envy/Spider no-reservation (`ActiveSkills` input stats); passive `RaiseSpiders`, `PenanceMark` |
| Wildspeaker | Boon of the First Ones: passive `local_display_enemies_killed_nearby_count_as_being_killed_by_you` (`BuffTemplates` 675, radius 60) in `HasGravebind` | Cat/Avian no-reservation (`ActiveSkills`); `SummonSpectralWolfTriggered` |
| Bog Shaman | Vile Imprecations: passive `local_display_nearby_enemies_have_malediction` (`BuffTemplates` 676, radius 60) | Venom Drinker max resistances while poisoned (`fx_modifiers`); `Pacify`, Fell Fen |
| Herald | Damnation: 25% reduced elemental damage taken for 4 s after being hit by that element | Future notables (`StatConditions.AuraSet`); Coming Calamity (`OwnAuraRestriction.BaseDisabled`) |
| Daughter of Oshabi | Spellslinging: `spellslinger_mana_reservation_+%` on mana-reserving Spellslinger links | Spellslinger cooldown (`KeystoneMechanics`); Oath of the Maji; Woodland Shrines; Forest Tracking |
| Puppeteer | Enervating Presence: nearby enemies reserve at least 20% Life (`BuffTemplates` 673, radius 60, `BuffDefinitions` 2168, `SpawnedMonster.LifeReservedPct`, co-op max aggregation, `AreaLife` `reservedPctBp`) | Marination (`GolemModifiers` `minion_` strip → `GolemPools`) |
| Scavenger | Leadership's Price: `all_damage_can_scorch`/`inflict_brittle`/`sap` in `fx_modifiers` + `StatConditions` (`BuffDefinitions` 1665–1667) and immediate attribute-equality re-evaluation | Cerberus Limb 30% block shield spell leech (`StatConditions.EquipmentPropertyThresholdId`); Starforge physical shock; Tawhoa's Felling |

Scavenger's Tabula Rasa has no stats or granted effect in the client data and does nothing.
Soul Taker's `melee_attacks_usable_without_mana_cost` lets melee attacks use the Mana that is left when insufficient
Mana would otherwise prevent them (0 Mana still attacks); the unique axe with the same stat uses that consumer too.
