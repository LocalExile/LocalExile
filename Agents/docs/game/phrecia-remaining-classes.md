# Phrecia: the last nine classes

Blind Prophet, Architect of Chaos, Servant of Arakaali, Wildspeaker, Bog Shaman, Herald, Daughter of Oshabi,
Puppeteer and Scavenger, through the `phreciaascendancies` mod. Each is off until `Game_VERIFIED_<CLASS>=1`, with
the same read-only graph check as the other classes ([Phrecia modules](phrecia-modules.md)).

**Not checked live.** Node stats and values come from `data/client.db` (3.29.3c). Most have an engine from another
source (item, mastery, keystone); this list is what these classes added.

| Class | Added | Assumed |
|---|---|---|
| Blind Prophet | Formless: the passive Shade Form triggers when hit, with its stealth | |
| Architect of Chaos | life, Energy Shield and resistances per equipped corrupted item | "all resistances" includes chaos |
| Servant of Arakaali | physical damage gained as chaos at maximum Power Charges | |
| Wildspeaker | nothing new | |
| Bog Shaman | nearby enemies have Malediction; maximum resistances while poisoned | aura radius 60 |
| Herald | defences while affected by each Herald; less damage from an element for 4 seconds after it hits | |
| Daughter of Oshabi | `spellslinger_mana_reservation_+%` | |
| Puppeteer | nearby enemies have part of their Life reserved (`SpawnedMonster.LifeReservedPct`) | aura radius 60; one reserving player per monster |
| Scavenger | Scorching, Brittle and Sapping Conflux; spell damage leeched as life with a 30% block shield | a conflux also makes hits inflict its ailment |

Scavenger's Tabula Rasa has no stats or granted effect in the client data and does nothing.
