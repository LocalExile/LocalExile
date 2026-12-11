# Ingest report

* ledger: `F:\local exile\Agents\docs\re\boss-wave-2026-12-03\phase1-skills`
* build: `3.29.3c`
* identity: code section matches 3.29.3c (Game.exe: whole file differs, .text is identical)
* records kept: 2, rejected: 3, copies of index names: 0
* ready to attach (the database has the address): 0
* waiting for their index row (the database has never seen the address): 2

## Rejected

* line 3, 0x1419473e0: the address index already names it: Looks the component up by interned key
* line 4, 0x141947300: the address index already names it: FNV-1a hash of a null-terminated string with the caller's se
* line 5, 0x141eef350: the address index already names it: uses the ActionTypes table (6 calls)

## Copies of names the index already owns

* none

## The rows the address index would gain

| address | kind | name |
|---|---|---|
| `0x14197bd40` | Fn | Action class registry insert: sorted vector keyed by the 16-bit action key and a flag byte |
| `0x14197bee0` | Fn | Action class registry lookup: binary search by the 16-bit action key and a flag byte |
