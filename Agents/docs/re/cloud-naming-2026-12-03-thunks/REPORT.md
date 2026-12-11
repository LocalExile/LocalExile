# Thunk sweep: the standalone tail-call stubs

* ledger: `names.jsonl`
* records: 7523
* **named: 1989**
* left not established: 5534
* distinct names: 1111
* evidence: 1968 `read-in-disassembler`, 21 `read-in-build`

## Which of the `thunk_of` rows are stubs at all

`data/decomp.db` calls a body that is one jump or one call a thunk, and it is right about
the bytes. It does not say whether the address is a function; `.pdata` does.

| class | meaning | verdict |
|---|---|---|
| `gap` | between two `.pdata` ranges | a standalone stub |
| `end` | exactly at a range's end | a standalone stub |
| `begin` | begins a range | a function in its own right |
| `inside` | inside another function's range | a fragment of that function |

5465 of the unnamed rows are `inside`. Measured over them: no caller, no data
reference, and no jump inside the covering function reaches them. They are cold bytes that
belong to the function around them, and a name of their own would describe an address
nothing can call. The 18 thunks the index named before this sweep are all `gap` or `end`,
never `inside`: the project's own precedent is the same rule.

## Why the rest are not established

* 50: it transfers control to a function the index has not named, so there is no name to carry
* 9: the target's own name is so long that the thunk's name would pass 120 characters
* 9: it jumps through a pointer that is not an import slot, so nothing in the build says what it reaches
* 1: the target's own name carries an address or a table, so it cannot be carried into a thunk name

## The families

| addresses | name |
|---|---|
| 154 | thunk to Requests the animation row |
| 134 | thunk to of DamageWhenHitEffects + ImpactSoundData (+2 more) (315 calls) with rcx = static object +0x18 |
| 64 | thunk to BlightBuilderWild path hash |
| 42 | thunk to Frees memory |
| 23 | thunk to Resolves the animation property |
| 23 | thunk to resource collector |
| 22 | thunk to Raises the invalid-parameter failure |
| 18 | thunk to Reaches the table cache |
| 16 | thunk to Binds the observer |
| 15 | thunk to return a raw table lookup pointer after releasing the temporary shared ownership |
| 15 | thunk to Builds a name-cache handle |
| 14 | thunk to Looks the component up by interned key |
| 12 | thunk to Shader |
| 11 | thunk to Fetches a caption |
| 11 | thunk to 0x20-stride vector teardown |
| 10 | thunk to Resource collector |
| 9 | thunk to MSVC STL |
| 9 | thunk to Returns the raw table entry |
| 8 | thunk to Reaches the state stack |
| 8 | thunk to projectile |
| 8 | thunk to Summon Storms resource collector |
| 8 | thunk to Reads the CRT errno |
| 7 | thunk to resource cleanup |
| 7 | thunk to Metadata/Effects/misc/flask_effects/phase_flask/phase.epk table request |
| 6 | thunk to Destroy vector of 0x18-byte records |
| 6 | thunk to Data/MiscAnimated.dat table request |
| 6 | thunk to Builds the float pair |
| 6 | thunk to Refreshes the table-cache stamp |
| 6 | thunk to Registry |
| 5 | thunk to releases a UI asset entry |
| 5 | thunk to 0x30-stride vector teardown |
| 5 | thunk to aligned container cleanup |
| 5 | thunk to packed record removal |
| 5 | thunk to Collect DelayedTriggerSkill object and area-effect resources selected by skill_art_variation |
| 5 | thunk to Dispatches the observer |
| 5 | thunk to MSVC vector storage cleanup with rcx = static object +0x18 |
| 4 | thunk to two-buffer teardown |
| 4 | thunk to Toggles the element's visibility |
| 4 | thunk to Destroy vector of 0x28-byte records |
| 4 | thunk to vector cleanup |
| 4 | thunk to UI teardown |
| 4 | thunk to looks up a shared container by key under an exclusive lock and optionally inserts an empty container |
| 4 | thunk to mutex-protected lazy singleton getter |
| 4 | thunk to thread-safe singleton accessor |
| 4 | thunk to 32-byte-record inline-vector cleanup |
| 4 | thunk to Container cleanup |
| 4 | thunk to Vulkan |
| 4 | thunk to free |
| 4 | thunk to Returns the thread-safe singleton |
| 4 | thunk to indexed-condition resource collector |
| 4 | thunk to table-cache key lookup |
| 4 | thunk to 'Metadata/Particles/spectral_weapon_throw/weapon_effects/large_weapon.epk' reaches the table cache |
| 4 | thunk to Reads past the blob end |
| 4 | thunk to keyed destructor |
| 4 | thunk to small-buffer vector cleanup |
| 3 | thunk to Destroys the wide string |
| 3 | thunk to village |
| 3 | thunk to allocation cleanup |
| 3 | thunk to Attaches the object to the table cache |
| 3 | thunk to Detaches the callback |
| 3 | thunk to aligned allocation |
| 3 | thunk to container teardown |
| 3 | thunk to cleanup |
| 3 | thunk to Returns the lazy singleton |
| 3 | thunk to CRT free wrapper |
| 3 | thunk to factory |
| 3 | thunk to collect ElementalStrikeHit and ElementalStrikeFireBlast resources alongside shared action resource sets |
| 3 | thunk to Chaos-weakness resource collector |
| 3 | thunk to prophecy raise-zombie resource collector |
| 3 | thunk to 0x450-byte factory with virtual-query fallbacks and a Melee-row handle at +0x430 |
| 3 | thunk to league mechanic |
| 3 | thunk to Looks the value up in the key map |
| 3 | thunk to Destroys 0x38-byte records by cleaning +0x20 and the leading narrow string, then frees the vector |
| 3 | thunk to Divides the signed rectangle |
| 3 | thunk to Computes the staged percentage |
| 3 | thunk to Install descriptor vtable and forward a temporary 22-byte narrow-string key to owner +0x10 |
| 3 | thunk to OpenSSL |
| 3 | thunk to 0x28-stride vector teardown |
| 3 | thunk to 0x38-stride vector teardown |
| 3 | thunk to path-hash derived constructor |
| 3 | thunk to Destroys the narrow string |
| 3 | thunk to MSVC CRT __doserrno |
| 3 | thunk to CRT heap free |
| 2 | thunk to large_weapon.epk' resolves the animation property |
| 2 | thunk to thread-safe Renderer singleton accessor |
| 2 | thunk to tagged payload destructor |
| 2 | thunk to EpicPortal relaunch |
| 2 | thunk to inline-capable vector destruction |
| 2 | thunk to attaches the object to the table cache |
| 2 | thunk to Destroy vector of 0x30-byte records |
| 2 | thunk to pointer-vector teardown |
| 2 | thunk to UI hierarchical position |
| 2 | thunk to tree ancestry predicate |
| 2 | thunk to 0x28-byte wide-string array teardown |
| 2 | thunk to 0x18-stride vector teardown |
| 2 | thunk to Table-storage teardown |
| 2 | thunk to Crypto++ with rdx = 1 |
| 2 | thunk to object destructor |
| 2 | thunk to 0x38-byte element vector destructor |
| 2 | thunk to callback detachment |
| 2 | thunk to +0x3c8 backlink unlinking and row-vector cleanup |
| 2 | thunk to trade-market Clean Ignore List confirmation dialog |
| 2 | thunk to UI scalar deleting destructor |
| 2 | thunk to shows or hides the element |
| 2 | thunk to 'acosf' handler |
| 2 | thunk to sets visibility of indexed 0x90-byte entry's +0x88 element and calls slot +0x388; false if out of range |
| 2 | thunk to object cleanup |
| 2 | thunk to aligned buffer pair cleanup |
| 2 | thunk to 0x20-byte vector cleanup |
| 2 | thunk to 0x58-stride vector teardown |
| 2 | thunk to C→S 0x003a sender |
| 2 | thunk to Places the UI element |
| 2 | thunk to pointer-vector cleanup |
| 2 | thunk to 0x28-byte element vector destructor |
| 2 | thunk to virtual-state query |
| 2 | thunk to Returns the shared handle at the table index |
| 2 | thunk to calls the cache getters of ActiveSkillRequirements + MonsterVarieties (+1 more) (116 calls) |
| 2 | thunk to Grows the byte buffer |
| 2 | thunk to 'blood_stance_celestial' resource collector |
| 2 | thunk to uses the GeometryProjectiles table (14 calls) |
| 2 | thunk to BuffDefinitions wrapper |
| 2 | thunk to three-predicate dispatch factory with a 0x338-byte fallback object and enabled trailing state |
| 2 | thunk to 'Metadata/Effects/Microtransactions/Spells/winter_orb/celestial/aura_channeling.epk' requests the animation row |
| 2 | thunk to Object factory |
| 2 | thunk to Picks the larger float |
| 2 | thunk to EmpoweringHowl resource collector |
| 2 | thunk to 'Metadata/Projectiles/ElderGuardianHolyCloneProjectile' reaches the table cache |
| 2 | thunk to projectile variation resource collector |
| 2 | thunk to uses the MonsterVarieties table (39 calls) |
| 2 | thunk to uses the MonsterVarieties table (26 calls) |
| 2 | thunk to Composite teardown |
| 2 | thunk to Takes the integer pair's magnitude |
| 2 | thunk to matching-entry stagger setup |
| 2 | thunk to Destroys 0x3e8-byte vector entries |
| 2 | thunk to Magnetic unregister wrapper |
| 2 | thunk to Keyed registry destructor |
| 2 | thunk to Functions keyed destructor |
| 2 | thunk to DelveLight keyed destructor |
| 2 | thunk to Monolith unregister wrapper |
| 2 | thunk to helper |
| 2 | thunk to Brackets unregister wrapper |
| 2 | thunk to 0x68-byte-element vector teardown |
| 2 | thunk to 0x30-byte element vector destructor |
| 2 | thunk to Reports through the event bus |
| 2 | thunk to Allocates aligned memory |
| 2 | thunk to SkinMesh entry loop |
| 2 | thunk to Lights component setter |
| 2 | thunk to Thread-safe singleton accessor initializing a 0x28-byte state with a tree sentinel and SRW lock |
| 2 | thunk to uses the MonsterVarieties table (12 calls) |
| 2 | thunk to uses the MonsterVarieties table (27 calls) |
| 2 | thunk to 'Metadata/Projectiles/UndyingFreezingPulse' reaches the table cache |
| 2 | thunk to Asset collector |
| 2 | thunk to component lookup by interned key |
| 2 | thunk to 0x50-byte record vector destructor |
| 2 | thunk to 0x48-byte element vector destructor |
| 2 | thunk to 0x60-byte element vector destructor |
| 2 | thunk to buffer compaction |
| 2 | thunk to Stats registration destructor |
| 2 | thunk to Transitionable keyed destructor |
| 2 | thunk to Erases TriggerableBlockage from the owner's narrow-string hash table after restoring its vtable |
| 2 | thunk to Actor registration destructor |
| 2 | thunk to 0x40-byte row vector destructor |
| 2 | thunk to 0x20-byte entry vector destructor |
| 2 | thunk to scalar deleting destructor |
| 2 | thunk to Cleans up the tagged payload |
| 2 | thunk to Component adapter |
| 2 | thunk to keyed unregistration cleanup |
| 2 | thunk to MSVC __security_check_cookie |
| 2 | thunk to MSVC CRT |
| 2 | thunk to locale names, recursive composite formats, ISO weeks and time zones |
| 2 | thunk to Frees memory with rcx = static object +8 |
| 1 | thunk to Initializes 68 guarded code pointer slots while preserving nonzero entries |
| 1 | thunk to Float tangent with SSE/FMA paths, pi/2 range reduction and odd-quadrant negative reciprocals |
| 1 | thunk to empty ret (no-op slot) |
| 1 | import thunk: jumps through the import slot of KERNEL32.dll!DeleteCriticalSection |
| 1 | thunk to inline-capacity record array cleanup |
| 1 | thunk to Tagged payload cleanup |
| 1 | thunk to clears entries via virtual +8/+0 calls, nulls linked +8 fields and resets the entry buffer to inline storage |
| 1 | thunk to return a selected pointer field after releasing temporary shared ownership |
| 1 | thunk to Eight-byte element vector range assignment with geometric capacity growth and exact requested length |
| 1 | thunk to Rebuild +0x90 subscriptions |
| 1 | thunk to Steam stats |
| 1 | thunk to ClientStrings getter |
| 1 | thunk to weak-reference predicate |
| 1 | thunk to loads the table on demand |
| 1 | thunk to 16-byte table-handle vector destructor |
| 1 | thunk to observer pointer vector destructor unregistering each entry |
| 1 | thunk to MSVC scalar vector storage cleanup |
| 1 | thunk to owned pointer vector teardown |
| 1 | thunk to observer binding vector cleanup |
| 1 | thunk to MSVC vector storage cleanup |
| 1 | thunk to client startup driver |
| 1 | thunk to 0x20-byte narrow-string vector destructor |
| 1 | thunk to std::vector<std::wstring> destructor |
| 1 | thunk to 0xd0-byte-element vector teardown |
| 1 | thunk to Container teardown |
| 1 | thunk to Big-number to decimal string |
| 1 | thunk to inline-capacity wide string array cleanup |
| 1 | thunk to CRT invalid parameter |
| 1 | thunk to 0x360-byte scalar deleting destructor |
| 1 | thunk to predicate |
| 1 | thunk to Reads the mutex-guarded field |
| 1 | thunk to inserts an entry into the 8-bucket hash table |
| 1 | thunk to MSVC STL with r8 = 1 |
| 1 | thunk to Context menu entry builder for the current state |
| 1 | thunk to reverse cleanup of 0x50-byte elements, then free header-backed storage unless it is inline at +0x18 |
| 1 | thunk to UI child visibility handler |
| 1 | thunk to destroys 0x48-byte-entry vector, releasing +0x38 targets with an inline-versus-heap flag |
| 1 | thunk to Destroy 0x58-byte element vector |
| 1 | thunk to Destroy 0x38-byte element vector |
| 1 | thunk to Entry diff emitter |
| 1 | thunk to containing bytes from this offset 0x2a8 and linked-object offset 0x4e2 |
| 1 | thunk to std::vector storage destructor for 0xc-byte trivial elements |
| 1 | thunk to limit |
| 1 | thunk to UI layered asset renderer with a width-scaled crop and optional overlay under saved color and alpha state |
| 1 | thunk to wide-string vector teardown |
| 1 | thunk to Refreshes child controls, notifies the linked control, reapplies alignment, and dispatches registered callbacks |
| 1 | thunk to Scalar deleting UI destructor |
| 1 | thunk to tab settings |
| 1 | thunk to 0x50-stride vector cleanup |
| 1 | thunk to releases vector backing storage and clears its begin, end, and capacity pointers |
| 1 | thunk to Stack-split dialog confirmation |
| 1 | thunk to Rebuilds a two-column text panel with paired action buttons and controller prompts |
| 1 | thunk to Outgoing texts |
| 1 | thunk to Destructor of the inventory square element |
| 1 | thunk to state stack state-id 4 virtual +0x78 query |
| 1 | thunk to Files' MessageBox asking to verify the game data on the next launch |
| 1 | thunk to 0x10-stride vector teardown |
| 1 | thunk to qword owner-handle vector cleanup |
| 1 | thunk to releases the +0x18 and +0x8 handles in each 0x28-byte entry, then frees and clears the array |
| 1 | thunk to destroy 0x20-byte rows via nested vector +8, free accounted storage and clear pointer triple |
| 1 | thunk to propagates byte +0x52a to 0xc004 children and invalidates their cached text when enabled |
| 1 | thunk to actor update that sends 0x002c with the +0x5c0 u32, the +0x550 object's +0x678 u32 and the byte triple 00 01 00 |
| 1 | thunk to signed +0x80 cleanup dispatcher |
| 1 | thunk to 0x18-byte entry array teardown |
| 1 | thunk to Record-container teardown |
| 1 | thunk to 192-byte-element small-vector teardown; destroys wide strings +0/+0x20/+0x40 |
| 1 | thunk to 0x50-byte vector teardown |
| 1 | thunk to destroys 0x30-byte-entry vector |
| 1 | thunk to Destroy vector of 0x68-byte records |
| 1 | thunk to releases a buffer of 0x28-byte entries, dropping each +8 handle reference at +0x3c |
| 1 | thunk to 0x10-stride reference-vector cleanup |
| 1 | thunk to Destroy vector of 0x80-byte records |
| 1 | thunk to 0x10-byte record vector teardown |
| 1 | thunk to uses the MercenaryInventories table (15 calls) |
| 1 | thunk to UI element update |
| 1 | thunk to Ctrl + click on an inventory item |
| 1 | thunk to UI element destructor |
| 1 | thunk to Looks the key up in the global hash table |
| 1 | thunk to vector destruction for 0x50-byte callable elements |
| 1 | thunk to Re-parent or duplicate hook |
| 1 | thunk to Switch active UI object +0x2f8, hide its old child and show the new child |
| 1 | thunk to UI element offset refresh |
| 1 | thunk to 'RandomElement called on an empty container with no default value specified' toggles the element's visibility |
| 1 | thunk to 16-byte-element small-vector teardown; clears entry qwords and frees non-inline backing |
| 1 | thunk to UI layout propagation |
| 1 | thunk to Deepwater voyage |
| 1 | thunk to inline-capacity pointer container destructor with reverse element cleanup |
| 1 | thunk to UI deleting destructor |
| 1 | thunk to releases a contiguous array's storage and clears its pointer header, checking large-allocation alignment |
| 1 | thunk to State stack adapter |
| 1 | thunk to Frees and resets two allocation-header-backed pointer triples at +0 and +0x18 |
| 1 | thunk to Set child +0x2e0 visibility from nonempty +0x318 range, readiness test and two virtual exclusion predicates |
| 1 | thunk to 0x40-byte wide-string-pair vector destructor |
| 1 | thunk to Destroy vector of 0x18-byte UI asset holders |
| 1 | thunk to heist |
| 1 | thunk to Vector cleanup |
| 1 | thunk to clears a 0x48-byte-entry vector |
| 1 | thunk to Releases the +0x18 and +0x28 handles in each 0x38-byte vector entry, then frees and clears the storage |
| 1 | thunk to Destroys a 0x50-byte array |
| 1 | thunk to packed table destructor |
| 1 | thunk to state stack singleton |
| 1 | thunk to UI visibility gate |
| 1 | thunk to 16-bit buffer append |
| 1 | thunk to CRT float sine |
| 1 | thunk to +0x47a from argument +0xb8 and +0xa8, then refreshes +0x443 visibility |
| 1 | thunk to paired member cleanup |
| 1 | thunk to Constructs a UI element |
| 1 | thunk to 0xb0-byte element vector teardown |
| 1 | thunk to 0xb8-stride buffer teardown |
| 1 | thunk to UI visibility propagation with rdx = 1 |
| 1 | thunk to Shipping port selection reset |
| 1 | thunk to 0x28-byte entry vector destructor |
| 1 | thunk to Destroys 0x28-byte array entries through +0x10 cleanup and +0x8 reference release, then frees the array |
| 1 | thunk to State callback |
| 1 | thunk to releases +0x20 and +0x8 handles per 0x28-byte entry, then frees and clears the array |
| 1 | thunk to updates a cached packed color by alpha scaling and channel lookup-table remapping |
| 1 | thunk to 0x58-byte element array destructor |
| 1 | thunk to a 0x590-byte UI panel with child, observer and 0x58-byte array members |
| 1 | thunk to 0x40-stride small-vector destructor |
| 1 | thunk to Ultimatum modifier-selection window refresh |
| 1 | thunk to Corner-map scalar deleting destructor |
| 1 | thunk to Betrayal hideout board |
| 1 | thunk to Observer vector destructor |
| 1 | thunk to toggle microtransaction betrayal_board_hideout_decoration_collapsed_state option |
| 1 | thunk to UI component teardown |
| 1 | thunk to uses the LeaderboardMapDeviceLabel table (29 calls) |
| 1 | thunk to tooltip |
| 1 | thunk to 0x68-byte-element storage teardown |
| 1 | thunk to UI element teardown |
| 1 | thunk to 'Art/2DArt/UIImages/InGame/LockedItems' fetches a caption |
| 1 | thunk to Toggle Trials of Chaos hideout-decoration collapsed state in microtransaction options |
| 1 | thunk to toggle microtransaction sacred_archives_map_mevice_collapsed_state option |
| 1 | thunk to Destroy 0x30-byte inline vector backwards |
| 1 | thunk to UI asset rectangle dispatcher |
| 1 | thunk to Resolves the UI asset geometry |
| 1 | thunk to 0x38-byte-element storage teardown |
| 1 | thunk to vectors with temporary-entry append and transition-to-empty callback |
| 1 | thunk to reverse cleanup of 0x108-byte elements, then free header-backed storage unless it is inline at +0x18 |
| 1 | thunk to Scrying map input handler |
| 1 | thunk to Reverse cleanup of 0x30-byte entries |
| 1 | thunk to 0xab8-byte UI deleting destructor |
| 1 | thunk to Destroy inline vector of 0x40-byte records |
| 1 | thunk to Reverse cleanup of 0x58-byte entries |
| 1 | thunk to Destroys 0x40-byte entries through virtual +0x20 on their +0x38 objects, frees storage and clears pointers |
| 1 | thunk to locked snapshot refresh |
| 1 | thunk to local Player UI asset refresh |
| 1 | thunk to 0x20-byte row vector teardown |
| 1 | thunk to Challenge progress bar completed idle update |
| 1 | thunk to Challenge progress bar completed hover update |
| 1 | thunk to Challenge progress bar idle sprite update |
| 1 | thunk to Challenge progress bar hover sprite update |
| 1 | thunk to Cleanup of 0x40-byte records |
| 1 | thunk to 0xe8-element vector teardown |
| 1 | thunk to frees the 16-byte blocks in the +0x8 pointer array, then its array storage and the +0x0 allocation |
| 1 | thunk to dispatches a packed callback list using a tracked cursor that tolerates mutation during calls |
| 1 | thunk to destroy 0x20-byte narrow-string vector, free accounted backing and reset pointer triple |
| 1 | thunk to Destroys 0x28-byte records by tag-dependent +0x20 cleanup, frees the aligned vector and zeros its pointers |
| 1 | thunk to nested vector move assignment |
| 1 | thunk to string copy constructor |
| 1 | thunk to ETrade response |
| 1 | thunk to tagged-value cleanup selected by the signed byte at +0xf0; tag -1 does nothing |
| 1 | thunk to uses the CharacterStartStateSet table (52 calls) |
| 1 | thunk to Refresh child +0x308 visibility from selected entry flags and update its mode-dependent position at +0x154 |
| 1 | thunk to 0xd0-element vector teardown |
| 1 | thunk to Destroys a 0x190-byte element range, frees its aligned buffer and zeros begin/end/capacity |
| 1 | thunk to table-container teardown |
| 1 | thunk to 8-byte-element storage teardown |
| 1 | thunk to Save changes prompt |
| 1 | thunk to atan2f |
| 1 | thunk to the cache getters of PassiveJewelSlots + PassiveSkillTrees (262 calls) |
| 1 | thunk to 0x128-byte element teardown |
| 1 | thunk to Reads the hierarchical position with r9 = 1 |
| 1 | thunk to Destroy qword-indexed wide-string list |
| 1 | thunk to Remove two observer callbacks, join and close the worker handle, then destroy owned containers and wide strings |
| 1 | thunk to 'Art/2DArt/UIImages/InGame/Console/ShopHoverBorderLeft' creates a UI object with rdx = 1 |
| 1 | thunk to shop tab row state |
| 1 | thunk to 'LargeNormal' fetches a caption |
| 1 | thunk to Destructor frees the +0x18 pointer vector, then 0x18-byte list nodes and the sentinel at +8 |
| 1 | thunk to Party Options panel ctor |
| 1 | thunk to Updates widget flag 0x800 from tagged UTF-16 matches and releases related UI capture/targets when clearing it |
| 1 | thunk to 0xa0-byte vector teardown |
| 1 | thunk to UI child metric refresh |
| 1 | thunk to UI +0x3b0 visibility update |
| 1 | thunk to Ring of 24-byte entries teardown |
| 1 | thunk to context-menu builder |
| 1 | thunk to Royale safe-zone and spectating panel refresh |
| 1 | thunk to UI child removal by byte slot |
| 1 | thunk to virtual-record dispatcher |
| 1 | thunk to releases a buffer of 0x48-byte entries, dropping each +8 handle reference at +0x3c |
| 1 | thunk to clean embedded ownership state +8 in 0x58-byte rows, free accounted backing and reset pointer triple |
| 1 | thunk to destroys 0x20-byte vector entries via +0x18 cleanup, frees aligned buffer and zeros bounds |
| 1 | thunk to ui per-frame pass |
| 1 | thunk to UI updater |
| 1 | thunk to Runs the UI target transition |
| 1 | thunk to __std_type_info_compare |
| 1 | thunk to veiled crafting recipe hover with rdx = 1 |
| 1 | thunk to Destroy 0x28-byte record vector with nested vector cleanup; free and zero backing storage |
| 1 | thunk to Detaches the callback with r9 = 1 |
| 1 | thunk to 0x448-byte UI deleting destructor |
| 1 | thunk to Cleans +8 entries backwards at 0x10-byte stride and frees non-inline backing (+0x18) |
| 1 | thunk to 0x3f0-byte UI deleting destructor |
| 1 | thunk to Reads the locked global key |
| 1 | thunk to Toggles child visibility with rdx = 1 |
| 1 | thunk to 0x4d68-byte object destroy helper |
| 1 | thunk to gateway_list.txt reader |
| 1 | thunk to login state enter |
| 1 | thunk to Login screen build |
| 1 | thunk to 0x10-byte vector teardown |
| 1 | thunk to 0x70-byte-element vector destructor |
| 1 | thunk to composite destructor |
| 1 | thunk to 0x40-byte string-pair vector destructor |
| 1 | thunk to UI update |
| 1 | thunk to ctor for the 'display_case_window' element |
| 1 | thunk to Quest-gated UI refresh |
| 1 | thunk to Destroy 0x48-byte record vector with narrow strings at +0x28/+0x8; free and zero backing storage |
| 1 | thunk to after trimming trailing zeros and reconcile the destination mode flag |
| 1 | thunk to mutex-protected singleton getter |
| 1 | thunk to Crypto++ |
| 1 | thunk to Frees aligned memory |
| 1 | thunk to 0x30-byte-element vector destructor |
| 1 | thunk to Destructor |
| 1 | import thunk: jumps through the import slot of KERNEL32.dll!GetTickCount |
| 1 | thunk to deadlock watchdog |
| 1 | thunk to Bundle index constructor |
| 1 | thunk to 0x18-byte entry vector destructor |
| 1 | thunk to allocator tracker destructor |
| 1 | thunk to destroy 0x18-stride rows by freeing pointer +0x10 in reverse; free backing unless inline at +0x18 |
| 1 | thunk to 0x60-stride container destructor |
| 1 | thunk to [D3D12] ResizeBuffers wrapper |
| 1 | thunk to reverse-destroys 0x78-byte elements and frees aligned backing storage unless it is the inline buffer at +0x18 |
| 1 | thunk to inline-backed 0xc8-byte-record array teardown |
| 1 | thunk to Vulkan instance factory |
| 1 | thunk to three-buffer teardown |
| 1 | thunk to +0x98 and releases the leading object via virtual +0x10 |
| 1 | thunk to Visibility rebuild |
| 1 | thunk to reverse-destroys 0x48-byte elements and frees aligned backing storage unless it is the inline buffer at +0x18 |
| 1 | thunk to Reverse cleanup of 0x28-byte entries through +0x270 callbacks; frees storage unless inline at +0x18 |
| 1 | thunk to 0x48-byte small-vector cleanup |
| 1 | thunk to Reverse-cleans 0x20-byte records through callback +0x2c8 with flag 1, then frees non-inline storage |
| 1 | thunk to reverse-destroys 0x10-byte elements and frees aligned backing storage unless it is the inline buffer at +0x18 |
| 1 | thunk to 0xa0-byte row vector destructor |
| 1 | thunk to small-buffer cleanup |
| 1 | thunk to destroys a range of 16-byte shared handles and frees storage unless it uses the +0x18 inline buffer |
| 1 | thunk to with dimension validation, per-image dispatch and cancellable progress |
| 1 | thunk to Aligned allocation free |
| 1 | thunk to 0x430-stride inline-vector teardown |
| 1 | thunk to tree teardown |
| 1 | thunk to DescriptorSetD3D12 handle-vector destructor |
| 1 | thunk to Releases tracked buffers at +0x30/+0x18, zeroes both pointer triples, then tail-calls member cleanup |
| 1 | thunk to renderer shader-library reset |
| 1 | thunk to Destroys 0x90-byte vector elements with four narrow strings, frees storage and zeros begin/end/capacity |
| 1 | thunk to Large UI object destructor |
| 1 | thunk to Scalar deleting destructor |
| 1 | thunk to Timed-scope completion |
| 1 | thunk to 0x20-stride vector destructor |
| 1 | thunk to Material shader-set cache |
| 1 | thunk to destroy 0x28-byte rows with narrow string +8, free accounted storage and reset pointer triple |
| 1 | thunk to tracked chain-container cleanup |
| 1 | thunk to 0xe0-byte element vector teardown |
| 1 | thunk to 0x48-byte record vector teardown |
| 1 | thunk to 0x18-byte element array teardown |
| 1 | thunk to thread-safe polymorphic singleton accessor |
| 1 | thunk to 0x60-byte record vector teardown |
| 1 | thunk to 0x34-byte record vector teardown |
| 1 | thunk to 0x238-byte vector destructor |
| 1 | thunk to 0x100-byte element vector destructor |
| 1 | thunk to 0x158-byte-element vector destructor |
| 1 | thunk to VolumetricFX Types singleton accessor |
| 1 | thunk to Runs the stack cookie check |
| 1 | thunk to 0x68-stride vector teardown |
| 1 | thunk to teardown |
| 1 | thunk to destroys a 24-byte-entry vector backwards and frees its buffer unless it is inline at +0x18 |
| 1 | thunk to owned-state teardown |
| 1 | thunk to eight-byte-element inline-vector cleanup |
| 1 | thunk to Cleanup |
| 1 | thunk to Bink video source opener |
| 1 | thunk to 0x430-byte UI scalar deleting destructor |
| 1 | thunk to Minimap tilemap geometry builder |
| 1 | thunk to ASN.1 BER SubjectPublicKeyInfo decoder |
| 1 | thunk to 0x20-stride nested-vector teardown |
| 1 | thunk to compound object teardown |
| 1 | thunk to compound destructor |
| 1 | thunk to clears and frees +0x330/+0x328 nodes when +0x338 is set, then resets the flag |
| 1 | thunk to Observer-handle reset |
| 1 | thunk to observer-handle vector teardown |
| 1 | thunk to append stat-selected MiscAnimated resources and ArtVariations entry 0x91 with row overrides |
| 1 | thunk to Metadata/Monsters/Breach/BreachFodderHandSpiderGraftSummoned table request |
| 1 | thunk to MiscAnimated row cache-handle append when virtual query 0x44a9 is nonzero, then forward original arguments |
| 1 | thunk to 'Metadata/Monsters/DoubleCryWarrior/DoubleCryWarriorMarauder' reaches the table cache |
| 1 | thunk to Divine Sentinel aura handler |
| 1 | thunk to collect condition-selected cache handles for an animated resource |
| 1 | thunk to 'Metadata/Projectiles/OilArrow' requests the animation row |
| 1 | thunk to HiddenBlade resource collector |
| 1 | thunk to 'Metadata/Projectiles/LancingSteelNewProjectileTemple' requests the animation row |
| 1 | thunk to 'Metadata/Projectiles/ImpactingSteelProjectileSecondary' requests the animation row |
| 1 | thunk to 'Metadata/Projectiles/AzmeriRootedOrb' reaches the table cache |
| 1 | thunk to asset-handle collector |
| 1 | thunk to mine/trap/totem dispatch factory |
| 1 | thunk to dispatches specialized object factories by virtual queries and initializes five observer handles |
| 1 | thunk to Select an object factory by three indexed conditions, otherwise construct a 888-byte derived object |
| 1 | thunk to Cyclone resource collector |
| 1 | thunk to 'hinder_from_stormbind' requests the animation row |
| 1 | thunk to 'Metadata/Monsters/AtlasExiles/OrionArenaObjects/OrionBeamBombClone' requests the animation row |
| 1 | thunk to Atlas corridor blast spawn |
| 1 | thunk to collect Orion meteor impact, rain, permanent damage and global hit effect cache handles |
| 1 | thunk to Collect three fixed MiscAnimated resources and two indexed MiscBeams resources after base collection |
| 1 | thunk to MambaStrike resource collector |
| 1 | thunk to 'Metadata/Projectiles/LegionKaruiHyrriSplitting' reaches the table cache |
| 1 | thunk to 'rt/Models/Items/Armours/Shields/ShieldStrInt/ShieldStrInt3.fmt' reaches the table cache |
| 1 | thunk to Armour variant effect |
| 1 | thunk to uses the LegionChestTypes table (5 calls) |
| 1 | thunk to 0x368-byte object factory |
| 1 | thunk to mode-dependent beam resource loader |
| 1 | thunk to 'Metadata/Effects/Microtransactions/Spells/divine_ire/automaton/superexile.epk' requests the animation row |
| 1 | thunk to 'dark_ritual_scientist' resource collector |
| 1 | thunk to uses the GeometryTrigger table (12 calls) |
| 1 | thunk to uses the GeometryTrigger table (14 calls) |
| 1 | thunk to Betrayal Frost Fury projectile resource setup |
| 1 | thunk to 0x550-byte object factory |
| 1 | thunk to 'Metadata/Projectiles/ShatteringSteelProjectileTemple' requests the animation row |
| 1 | thunk to delve |
| 1 | thunk to Chooses SynthesisFlameshard versus Azurite projectile path sets from selector 0x15d |
| 1 | thunk to Delve deflection dependency collection |
| 1 | thunk to uses the DelveDynamite table (14 calls) |
| 1 | thunk to uses the DelveDynamite table (13 calls) |
| 1 | thunk to divine sentinel aura resource collector |
| 1 | thunk to 'static_strike_kitava' effect setup |
| 1 | thunk to uses the SpawnObject table (11 calls) |
| 1 | thunk to KaomAncestorTotem |
| 1 | thunk to uses the TriggerBeam table (9 calls) |
| 1 | thunk to uses the ExpandingPulse table (11 calls) |
| 1 | thunk to Collects Lightning Tower Trap impact, emitter, and beam resources with Automaton selection |
| 1 | thunk to Factory selecting virtual-query alternatives before a 0x358-byte object with an empty tree at +0x348 |
| 1 | thunk to in/out animation append |
| 1 | thunk to uses the GeometryAttack table (15 calls) |
| 1 | thunk to uses the GeometryAttack table (20 calls) |
| 1 | thunk to state-selected resource collector |
| 1 | thunk to Collect cached animation and linked-row resource handles selected by virtual query 0x15d |
| 1 | thunk to Query-gated factory |
| 1 | thunk to 'Metadata/Projectiles/VilentaGasMortarFire' requests the animation row |
| 1 | thunk to 'vilenta_reflection_display_lightning' handles the buff visual |
| 1 | thunk to 'Metadata/Projectiles/UnholyTrioBallLightning' requests the animation row |
| 1 | thunk to 'corpse_warp' requests the animation row |
| 1 | thunk to virtual-query factory dispatch with fallback storing the indexed query result at +0x334 |
| 1 | thunk to 'etadata/Projectiles/AbberathBossFireball' requests the animation row |
| 1 | thunk to 'Metadata/Monsters/Totems/ancestor_totem/KaomAncestor/IronMaidenAncestorTotem.ao' requests the animation row |
| 1 | thunk to Collect stat-conditioned table resources plus fixed buff, animation and effect entries |
| 1 | thunk to uses the AreaTransitionInfo table (14 calls) |
| 1 | thunk to Black Hole Frost Bolt resource collector |
| 1 | thunk to Collect AtziriSpear projectile resources after shared stat-selected resources |
| 1 | thunk to 'Metadata/Effects/Spells/firebeam/FireBeam' reaches the table cache |
| 1 | thunk to Avarius teleport resource collector |
| 1 | thunk to uses the SkillArtVariations table (13 calls) |
| 1 | thunk to Metadata/Projectiles/BirdmanBloodBall |
| 1 | thunk to resource-list extension |
| 1 | thunk to appends BreachBallLightningResuming and one-based table row 40 resources to the handle vector |
| 1 | thunk to Brine King lightning resource collector |
| 1 | thunk to skill art variation resource collector |
| 1 | thunk to MiscAnimated.dat variant (0x15d) sweep |
| 1 | thunk to 0x368-byte factory |
| 1 | thunk to 'Metadata/Projectiles/LunarisCarpetBombPrimary' requests the animation row |
| 1 | thunk to Collect CloneShot animation, landing and death resources with an optional merchant clone callback |
| 1 | thunk to Looks up cold weakness aura entries for selector 2 or 3 and returns a retained table handle |
| 1 | thunk to 'contagion_scientist' resource collector |
| 1 | thunk to impact-particle resource collector |
| 1 | thunk to Skill object factory |
| 1 | thunk to Resolve cached sword_chargeup_epk.epk handle, pass it to +0x260 target and clear +0x438 |
| 1 | thunk to collects base resources and appends the MiscAnimated asset selected by indexed value 0x15d |
| 1 | thunk to calls the cache getters of GrantedEffects + GrantedEffectsPerLevel (41 calls) |
| 1 | thunk to NPC dialogue motive builder |
| 1 | thunk to Preload Doedre teleport start/end and full/blocked screech effects |
| 1 | thunk to 'corrupted_blood_rain' resource collector |
| 1 | thunk to 0x3b0-byte object factory |
| 1 | thunk to DominusMarkCast collector |
| 1 | thunk to Data/MiscAnimated.dat row selector |
| 1 | thunk to Collect four DoubleStrike impact variants and its sound, adding ImpaleSpikeExplode when the impale stat is set |
| 1 | thunk to Property-selected object factory |
| 1 | thunk to 'Metadata/Projectiles/GhostProjectile' requests the animation row |
| 1 | thunk to 'Metadata/Effects/Microtransactions/Spells/firebeam_divine/FireBeamDivine' reaches the table cache |
| 1 | thunk to fire elemental meteor resource collector |
| 1 | thunk to uses the SkillArtVariations table (12 calls) |
| 1 | thunk to Collect Flame Whip impact particles, selected animated resources and the fixed effect pack |
| 1 | thunk to Art-variation resource collector |
| 1 | thunk to 'Metadata/Projectiles/FlamethrowerBlue3' requests the animation row |
| 1 | thunk to Flicker resource collector |
| 1 | thunk to 'Metadata/Projectiles/FuseArrowRevenant' reaches the table cache |
| 1 | thunk to 0x458-byte factory |
| 1 | thunk to Metadata/Projectiles/GladiatorSword |
| 1 | thunk to Appends retained handle groups selected by virtual query 0x15d |
| 1 | thunk to Collect HandfingerHammer projectile resources after shared stat-selected resources |
| 1 | thunk to select remote-mine, trap or totem factories by stat queries; otherwise allocate a 0x3a8-byte default object |
| 1 | thunk to 'ground_fire_burn_blue' resource collector |
| 1 | thunk to 'Metadata/Projectiles/IceElementalSwordProjectile' reaches the table cache |
| 1 | thunk to Ice-shield resource collector |
| 1 | thunk to Looks up a resource path in the shared cache and appends the retained handle to an output vector |
| 1 | thunk to 'Metadata/Projectiles/InsectSpawnerSpit' reaches the table cache |
| 1 | thunk to Intimidating Cry |
| 1 | thunk to Kitava devouring darkness resource collector |
| 1 | thunk to resource dependency collector |
| 1 | thunk to three-query factory selector with a 0x548-byte fallback, six dispatch pointers and cleared trailing state |
| 1 | thunk to 'Metadata/Projectiles/BallLightning' reaches the table cache |
| 1 | thunk to name append |
| 1 | thunk to 'Metadata/Projectiles/LunarisDarkProjectile' requests the animation row |
| 1 | thunk to Append query-0x015d selected wide-name cache handle and row resource to the output vector |
| 1 | thunk to Appends the cache handle named by a fixed MiscAnimated row to an output vector |
| 1 | thunk to Malachai shield effect-pack reset |
| 1 | thunk to appends cached handles from table rows 0x00b0 and 0x00b1 to the output |
| 1 | thunk to 'Metadata/Projectiles/MatriarchFireMortar1' requests the animation row |
| 1 | thunk to 'Metadata/Projectiles/MinerThrowSpawn' reaches the table cache |
| 1 | thunk to mode-one resource loader |
| 1 | thunk to 'Metadata/Effects/Spells/monsters_effects/League_Synthesis/cavas_soul/warp_in.epk' requests the animation row |
| 1 | thunk to uses the MoveDaemon table (12 calls) |
| 1 | thunk to uses the MoveDaemon table (13 calls) |
| 1 | thunk to 'Metadata/Effects/Microtransactions/Spells/blade_vortex/impact_pet.pet' requests the animation row |
| 1 | thunk to 'Metadata/Projectiles/BurningNovaProjectileSpell' requests the animation row |
| 1 | thunk to 'offering_blood_celestial' resource collector |
| 1 | thunk to 'offering_defensive_celestial' resource collector |
| 1 | thunk to 'offering_offensive_celestial' resource collector |
| 1 | thunk to 'offering_spirit_celestial' resource collector |
| 1 | thunk to 'stealth_mode' resource collector |
| 1 | thunk to Collect PhoenixFirebombPulse and PhoenixFirebombExplode resources, then request two buff definitions |
| 1 | thunk to uses the ItemVisualIdentity table (30 calls) |
| 1 | thunk to uses the ItemVisualIdentity table (29 calls) |
| 1 | thunk to Demon Hand Cleave resource collector |
| 1 | thunk to Bladefall resource collector |
| 1 | thunk to uses the SpectreOverrides table (9 calls) |
| 1 | thunk to Spell impact lookup |
| 1 | thunk to Append RestoreEffectEnergyShield when virtual key 0x15d is 1, otherwise RestoreEffectLife |
| 1 | thunk to Collect buffs 17 and 18 plus table entry 53, adding RighteousFireSacrificeRing when the query result is not one |
| 1 | thunk to 'Metadata/Projectiles/RigwaldWolfBarrage' requests the animation row |
| 1 | thunk to 'tadata/Projectiles/Riptide' requests the animation row |
| 1 | thunk to Sandstorm resource collector |
| 1 | thunk to Metadata/Projectiles/ScavengerFire |
| 1 | thunk to Screech resource collector |
| 1 | thunk to appends a retained wide-name cache handle with a 40-character key after collecting stat-selected resources |
| 1 | thunk to Shield Charge resource collector |
| 1 | thunk to uses the SingleGroundLaser table (11 calls) |
| 1 | thunk to Solaris energy lance resource collector |
| 1 | thunk to Collect Solaris solar-flare effect and ground-decal resources after the shared condition resources |
| 1 | thunk to Solaris beam resource collector |
| 1 | thunk to 'Metadata/Projectiles/SpookyGhostBouncingProjectile' reaches the table cache |
| 1 | thunk to 'Metadata/Projectiles/SpiderGodRiptideBig' requests the animation row |
| 1 | thunk to Spirit Bomb projectile resource setup |
| 1 | thunk to 'Metadata/Projectiles/StatueSpearGold' refreshes the table-cache stamp |
| 1 | thunk to 'Metadata/Projectiles/YugulChromeProjectile' requests the animation row |
| 1 | thunk to uses the SuicideExplosion table (12 calls) |
| 1 | thunk to 'affliction_spawn_visual' resource collector |
| 1 | thunk to uses the TableCharge table (13 calls) |
| 1 | thunk to Temporal Chains curse effect |
| 1 | thunk to Cached-resource collector |
| 1 | thunk to 'Metadata/Effects/Spells/spectral_shield_throw/spectral.epk' reaches the table cache |
| 1 | thunk to Collect mirage-strike effect resources for default, celestial, and stygian variants |
| 1 | thunk to Collect resource handles |
| 1 | thunk to Factory |
| 1 | thunk to uses the SkillTrapVariations table (11 calls) |
| 1 | thunk to uses the SkillTrapVariations table (17 calls) |
| 1 | thunk to Metadata/Projectiles/TriggerProjectileSpell table loader |
| 1 | thunk to Virtual-query factory router |
| 1 | thunk to uses the MonsterVarieties table (34 calls) |
| 1 | thunk to 'Metadata/Projectiles/WaterVortexRed' reaches the table cache |
| 1 | thunk to 'wither_resistance_arcane' requests the animation row |
| 1 | thunk to Collect two MiscAnimated resources and MiscEffectPacks row 0x11d or 0x4d according to virtual query 0x15d |
| 1 | thunk to 'Metadata/Projectiles/PunctureArrowStygian' requests the animation row |
| 1 | thunk to 0x60-byte-element vector destructor |
| 1 | thunk to Melee completion |
| 1 | thunk to stage increment and old-range processing |
| 1 | thunk to '[ANIMATIONS] Animation(' looks the component up by interned key |
| 1 | thunk to combines query 0x087c times +0x658 with conditional query 0x21b2 for ids 0x4876/0x4875 |
| 1 | thunk to clears the shared handle at +0x3c0/+0x3c8 after passing a retained copy with flag 1 |
| 1 | thunk to Per-frame caster channel update |
| 1 | thunk to uses the SkillTrapVariations table (22 calls) |
| 1 | thunk to exact local hit-result consumption |
| 1 | thunk to Removes an attached object |
| 1 | thunk to 'Attempted to get invalid index for 'm_AttachedProjectileOverrides'' resolves the animation property |
| 1 | thunk to gladiator_throwing_sword.fmt |
| 1 | thunk to Effect-site spawner with rdx = 1 |
| 1 | thunk to Destroys a 0xb0-byte element vector, frees its capacity-sized allocation and zeros its three pointers |
| 1 | thunk to 0x30-byte vector storage release |
| 1 | thunk to stat 0x0168 scaling |
| 1 | thunk to random int in a range |
| 1 | thunk to WhirlingCharge resource setup |
| 1 | thunk to StateMachine moving-state reset |
| 1 | thunk to attached-object cleanup |
| 1 | thunk to Molten Strike setup |
| 1 | thunk to 0x18-byte vector storage release |
| 1 | thunk to Takes the float's absolute value |
| 1 | thunk to Remove the +0x338 attached effect, play the end animation on +0x348 and detach its observer |
| 1 | thunk to conditional query getter |
| 1 | thunk to random floating range sample |
| 1 | thunk to signed rectangle division |
| 1 | thunk to Beam effect spawner |
| 1 | thunk to Rotated-radius area action |
| 1 | thunk to Visit +0x3b0 shared handles with the owner's Render Z-axis rotation matrix |
| 1 | thunk to animation adapter |
| 1 | thunk to event fanout |
| 1 | thunk to Play the +0x378 object's first animation, pass it to the parent component and clear the owned handle |
| 1 | thunk to ShockwaveSlam action constructor |
| 1 | thunk to Storm cloud effect end |
| 1 | thunk to Skill effect handler |
| 1 | thunk to Coordinate-based orientation update |
| 1 | thunk to 0x18-stride vector destructor |
| 1 | thunk to Weighted rarity burst scheduler |
| 1 | thunk to 0x98-byte scalar deleting destructor |
| 1 | thunk to Stat selector with rdx = 1 |
| 1 | thunk to 0x40-byte record vector destructor |
| 1 | thunk to 0x58-byte record vector destructor |
| 1 | thunk to destroys 0x60-byte records with wide strings at +0/+0x38, cleans +0x20, frees and clears vector |
| 1 | thunk to 0x48-byte record vector destructor |
| 1 | thunk to 0x20-byte entry array teardown |
| 1 | thunk to 'asinf' handler |
| 1 | thunk to Composite tree teardown |
| 1 | thunk to Removes the observer node |
| 1 | thunk to 'Function List:' raises the invalid-parameter failure |
| 1 | thunk to Player refresh pass |
| 1 | thunk to appends a retained cache entry for wide names matching a three-character suffix |
| 1 | thunk to return true |
| 1 | thunk to Wheels component destructor |
| 1 | thunk to Sector component destructor |
| 1 | thunk to Targetable keyed destructor |
| 1 | thunk to Render component destructor |
| 1 | thunk to WorldItem keyed destructor |
| 1 | thunk to BaseEvents keyed destructor |
| 1 | thunk to Actor keyed destructor |
| 1 | thunk to SoundEmitter unregister |
| 1 | thunk to CritterAI keyed destructor |
| 1 | thunk to DelveNode keyed destructor |
| 1 | thunk to Installs vtable and erases Counter key from linked object's +0x10 string map |
| 1 | thunk to StateMachine unregister |
| 1 | thunk to Timer keyed destructor |
| 1 | thunk to Installs vtable and erases Pointer key from linked object's +0x10 string map |
| 1 | thunk to erase literal key 'Beam' from the owner +0x10 map; release the temporary string |
| 1 | thunk to Installs vtable and erases Preload key from linked object's +0x10 string map |
| 1 | thunk to erases HeistRewardDisplay from owner's +0x10 narrow-key map after installing its vptr |
| 1 | thunk to ControlZone keyed destructor |
| 1 | thunk to StatTracking unregister |
| 1 | thunk to ItemDisplayCase keyed destructor |
| 1 | thunk to GlobalAudioParamEvents keyed destructor |
| 1 | thunk to Mercenary keyed destructor |
| 1 | thunk to 0x40-byte-element vector destructor |
| 1 | thunk to Propagates +0x3cc bit 0x02 across child renders and locked collections, then dispatches a selected event list |
| 1 | thunk to vector storage release for 0x168-byte elements |
| 1 | thunk to 0x18-byte element vector destructor |
| 1 | thunk to reference-handle vector teardown |
| 1 | thunk to Updates +0x21 from threshold comparisons against the local entity and optional 0x18-stride entity list |
| 1 | thunk to uses the DelveRobotVariations table (13 calls) |
| 1 | thunk to Stat-picker stat resolver with r9 = 2 |
| 1 | thunk to Stat-picker stat resolver with r9 = 4 |
| 1 | thunk to Stat-picker stat resolver with r9 = 6 |
| 1 | thunk to Stat-picker stat resolver with r9 = 5 |
| 1 | thunk to Stat-picker stat resolver with r9 = 0xc |
| 1 | thunk to Stat-picker stat resolver with r9 = 3 |
| 1 | thunk to Stat-picker stat resolver with r9 = 0xb |
| 1 | thunk to 0x20-byte vector destructor |
| 1 | thunk to settings option handler |
| 1 | thunk to Compose localized text pairs from two language keys for alternate output paths |
| 1 | thunk to drains queued world steps and forwards sampled height with the selected object's position |
| 1 | thunk to cleans 0x20-byte entries, decrements their +0 owners, then frees and zeros the pointer range |
| 1 | thunk to 'delete_on_sleep_if_counting' behaviour lookup for 'play_identify_effect' |
| 1 | thunk to Reverse-destroys 0x28-byte records, releasing leading owners and wide strings, with inline-storage protection |
| 1 | thunk to aura refresh |
| 1 | thunk to to 0xc004 children and invalidates their cached text when enabled |
| 1 | thunk to Atlas pin hover popup constructor |
| 1 | thunk to uses the ItemVisualIdentity table (23 calls) |
| 1 | thunk to Destroy four cache handles and three callback registrations, then restore the base vtable |
| 1 | thunk to 'aux_weapon_attach' resolves the animation property |
| 1 | thunk to destroys a vector of 0x28-byte entries, releases handles at +8, frees storage and clears its pointers |
| 1 | thunk to skill gem |
| 1 | thunk to 'gemcutter_end_01' resolves the animation property |
| 1 | thunk to MSVC wide ostream integer insertion |
| 1 | thunk to 0x28-stride reverse range cleanup |
| 1 | thunk to prisoner lantern parameter update |
| 1 | thunk to reverse cleanup of 0x220-byte elements, then free header-backed storage unless it is inline at +0x18 |
| 1 | thunk to observer-list deleting destructor |
| 1 | thunk to 0xa0-byte deleting destructor |
| 1 | thunk to EffectsUtility::RemoveAttachedEffect |
| 1 | thunk to deleting destructor |
| 1 | thunk to observer subscription vector cleanup |
| 1 | thunk to vector destruction |
| 1 | thunk to UpdateWorldObjectDescriptionByGameObjectId |
| 1 | thunk to Set the SoundEvents component byte +0x184 to one on an Animated object; throw when unavailable |
| 1 | thunk to SoundEvents action |
| 1 | thunk to 0x70-stride vector teardown |
| 1 | thunk to Reads the hierarchical position |
| 1 | thunk to GDI font ctor |
| 1 | thunk to Destroys each +0x10 member in a 0x30-byte vector, frees capacity and zeros begin/end/limit |
| 1 | thunk to UI target transition |
| 1 | thunk to UI child placement by eight anchor modes, with scaled offsets, bounds clamping, and overlap side-switch |
| 1 | thunk to Ancestral Trial tournament result display |
| 1 | thunk to destroys a 0x60-stride buffer array, freeing non-inline element storage and non-inline outer storage |
| 1 | thunk to 0x30-stride vector cleanup |
| 1 | thunk to Arena UI factory |
| 1 | thunk to Entity marker and label rendering |
| 1 | thunk to tracked wide-string-chain cleanup |
| 1 | thunk to 16-byte-element inline-vector cleanup |
| 1 | thunk to context dispatch with rdx = 2 |
| 1 | thunk to Ring totem placement |
| 1 | thunk to Places an entity near its cell cursor by sampling TinyMT offsets, rejecting occupied or blocked cells |
| 1 | thunk to uses the MonsterVarieties table (18 calls) |
| 1 | thunk to 'frostglobe_degen' buff visual name registrar |
| 1 | thunk to 'etadata/Projectiles/Ember' reaches the table cache |
| 1 | thunk to ChannelledSnipeDefaultProjectile resource collector |
| 1 | thunk to 'tentacle_fiend_non_aura' buff visual lookup |
| 1 | thunk to Betrayal ballista resource collector |
| 1 | thunk to indexed-property factory selector |
| 1 | thunk to MiscAnimated lookup adapter |
| 1 | thunk to 'Metadata/Projectiles/FrostFuryCelestialMortar' reaches the table cache |
| 1 | thunk to uses the ExecuteGEAL table (16 calls) |
| 1 | thunk to 'Metadata/Projectiles/BetrayalPhantasmProjectile' reaches the table cache |
| 1 | thunk to VoidShotProjectile resource collector |
| 1 | thunk to 'Metadata/Projectiles/ElderProjectileDoom' reaches the table cache |
| 1 | thunk to Query-selected object factory |
| 1 | thunk to query-dispatched object factory |
| 1 | thunk to Skill-to-buff art adapter |
| 1 | thunk to Metadata/Monsters/Zombies/ZombieBossMinionEmerge table request |
| 1 | thunk to uses the MonsterVarieties table (10 calls) |
| 1 | thunk to calls the cache getters of AnimateWeaponUniques + MonsterVarieties (60 calls) |
| 1 | thunk to 'Metadata/Projectiles/ThrownWeapon' requests the animation row |
| 1 | thunk to AtlastFrostBoltBlackHole resource collector |
| 1 | thunk to Maligaro2LightningStrikeProjectile resource collector |
| 1 | thunk to 'Metadata/Projectiles/AvariusRapidProjectile' reaches the table cache |
| 1 | thunk to 'Metadata/Projectiles/BoneLanceThresholdProjectile' reaches the table cache |
| 1 | thunk to Metadata/Projectiles/BreachBallLightning table loader |
| 1 | thunk to 'Metadata/Projectiles/CurseNovaFirePlayer' reaches the table cache |
| 1 | thunk to Metadata/Projectiles/DoedreBloodBall table loader |
| 1 | thunk to Metadata/Projectiles/LightningSoul table loader |
| 1 | thunk to 'Metadata/Projectiles/EnchantmentIceArrow' reaches the table cache |
| 1 | thunk to append cache handle resolved from the row+8 zero-terminated wide name to an eight-byte-element vector |
| 1 | thunk to 'Metadata/Projectiles/FlamebreathMortarParasiteBoss' reaches the table cache |
| 1 | thunk to Metadata/Projectiles/HydraBarrage table loader |
| 1 | thunk to 'Metadata/Projectiles/HydraSnipeArrow' reaches the table cache |
| 1 | thunk to Metadata/Monsters/Hydra/HydraMinion table request |
| 1 | thunk to Metadata/Projectiles/HydraTurretProjectile table loader |
| 1 | thunk to KaomMortarMolten |
| 1 | thunk to Metadata/Projectiles/KitavaDebrisThrow table loader |
| 1 | thunk to 'Metadata/Projectiles/PoisonArrowTrapProjectile' reaches the table cache |
| 1 | thunk to 'Metadata/Projectiles/BallLightning' handler |
| 1 | thunk to 'Metadata/Projectiles/CelestialLightningTrap' reaches the table cache |
| 1 | thunk to Metadata/Projectiles/MalachaiShadowBarrage table loader |
| 1 | thunk to uses the MonsterVarieties table (11 calls) |
| 1 | thunk to MerveilFishSpear |
| 1 | thunk to requests GameObjectRegister, MonsterVarieties and both Seawitch summon tables before its own work |
| 1 | thunk to MinerLanternFire |
| 1 | thunk to 'adata/Projectiles/MoltenStrikeChunk' reaches the table cache |
| 1 | thunk to MortarLightning resource collector |
| 1 | thunk to append Mortar variation and auxiliary wide-name resources selected by virtual query 0x312 |
| 1 | thunk to 'Metadata/Projectiles/OfferingOfJudgementProjectileChaos' refreshes the table-cache stamp |
| 1 | thunk to 'Metadata/Projectiles/CorruptedBallLightning' reaches the table cache |
| 1 | thunk to 'Metadata/Projectiles/IcyProjectileNova' reaches the table cache |
| 1 | thunk to 'Metadata/Projectiles/CelestialPowerSiphonProjectile' reaches the table cache |
| 1 | thunk to uses the MonsterVarieties table (81 calls) |
| 1 | thunk to 'Metadata/Projectiles/SandSpitterChaos' refreshes the table-cache stamp |
| 1 | thunk to appends a retained wide-name cache handle with a 47-character key after collecting stat-selected resources |
| 1 | thunk to Metadata/Projectiles/ShavronneLevitatingProjectile table loader |
| 1 | thunk to 'Metadata/Projectiles/ShrapnelShot' reaches the table cache |
| 1 | thunk to 'siphon' projectile buff visual registrar |
| 1 | thunk to 'Metadata/Projectiles/SkeletonProjectileColdPlayerSkill' refreshes the table-cache stamp |
| 1 | thunk to 'Metadata/Projectiles/SkeletonProjectileFirePlayerSkill' refreshes the table-cache stamp |
| 1 | thunk to 'Metadata/Projectiles/SkeletonProjectileLightningPlayerSkill' refreshes the table-cache stamp |
| 1 | thunk to uses the MonsterVarieties table (31 calls) |
| 1 | thunk to Metadata/Monsters/InsectMinion/InsectMinionSpawned table request |
| 1 | thunk to Return a retained table-map value selected by a boolean and one of two fixed four-byte keys |
| 1 | thunk to Metadata/Projectiles/SplitSpellProjectile table loader |
| 1 | thunk to Metadata/Projectiles/StormflayLightningSlash table loader |
| 1 | thunk to uses the Chests table (10 calls) |
| 1 | thunk to calls the cache getters of Chests + SummonedSpecificBarrels (23 calls) |
| 1 | thunk to calls the cache getters of Chests + SummonedSpecificBarrels (14 calls) |
| 1 | thunk to calls the cache getters of MonsterGroupEntries + SummonedSpecificMonsters (18 calls) |
| 1 | thunk to uses the SummonedSpecificMonsters table (24 calls) |
| 1 | thunk to uses the SummonedSpecificMonsters table (13 calls) |
| 1 | thunk to uses the SummonedSpecificMonsters table (23 calls) |
| 1 | thunk to ShieldThrow resource collector |
| 1 | thunk to 'Metadata/Projectiles/CrossbowSnipeDemonicArcticProjectile' reaches the table cache |
| 1 | thunk to Metadata/Monsters/Tukohama/TukohamaSlamTotem table request |
| 1 | thunk to Metadata/Monsters/AnimatedItem/UniqueAnimatedWeapon table request |
| 1 | thunk to Metadata/Projectiles/CleansingFireWall table loader |
| 1 | thunk to 'Metadata/Projectiles/BlackStarBossComet' reaches the table cache |
| 1 | thunk to Elemental Hit projectile selector |
| 1 | thunk to Selects Frenzy arrow or wand projectile metadata, with Arcane variant when row id 0x15d equals 1 |
| 1 | thunk to turns toward a target or stored point by a bounded angular step, stopping outside the distance limit |
| 1 | thunk to Gated stance3 query |
| 1 | thunk to Action eligibility predicate |
| 1 | thunk to Runs the Bresenham line check with rdx = 1 |
| 1 | thunk to Build an animation request and choose animation-start or playback dispatch |
| 1 | thunk to clears the +0x320 registration flag, frees the +0x328 link and removes its matching packed callback |
| 1 | thunk to action stage advance |
| 1 | thunk to Callback cleanup |
| 1 | thunk to Removes the packed record |
| 1 | thunk to initializes Tiny Mersenne Twister state from a seed array and performs warm-up transitions |
| 1 | thunk to Pending animation request |
| 1 | thunk to remove the attached callback and clear +0x6c8 before base cleanup |
| 1 | thunk to action initialization |
| 1 | thunk to State +0x318 update |
| 1 | thunk to Transitionable byte advance |
| 1 | thunk to lazily registers +0x318 with two component arrays and replaces nodes at +0x328 and +0x330 |
| 1 | thunk to rounded stat 0x869 scaler |
| 1 | thunk to final selected attack |
| 1 | thunk to DiscorectangleSlam action constructor |
| 1 | thunk to Consume pending action-animation flag and submit the cached or default animation request |
| 1 | thunk to Hit-stage update |
| 1 | thunk to 0x38-byte record vector cleanup |
| 1 | thunk to 0x20-stride asset-record vector teardown |
| 1 | thunk to asset-pointer vector teardown |
| 1 | thunk to Installs vtable and erases EffectDrivenEvent key from linked object's +0x10 string map |
| 1 | thunk to Hull unregister wrapper |
| 1 | thunk to Melee registration destructor |
| 1 | thunk to StateMachine unregister destructor |
| 1 | thunk to Erases BaseAnimationEvents from the owner's narrow-string hash table after restoring its vtable |
| 1 | thunk to AOSet registration destructor |
| 1 | thunk to Locators unregister wrapper |
| 1 | thunk to StatTracking unregister destructor |
| 1 | thunk to 0x48-stride vector teardown |
| 1 | thunk to 0x108-byte-element vector teardown |
| 1 | thunk to Cart unregister wrapper |
| 1 | thunk to Sector registration destructor |
| 1 | thunk to SectorEvents keyed destructor |
| 1 | thunk to BeamController keyed destructor |
| 1 | thunk to Animated unregister wrapper |
| 1 | thunk to DelveNode registration destructor |
| 1 | thunk to AreaTransition keyed destructor |
| 1 | thunk to Life unregister wrapper |
| 1 | thunk to Buffs registration destructor |
| 1 | thunk to Erases ObjectMagicProperties from the owner's narrow-string hash table after restoring its vtable |
| 1 | thunk to Movement unregister wrapper |
| 1 | thunk to Positioned keyed destructor |
| 1 | thunk to WorldItem registration destructor |
| 1 | thunk to Portal keyed destructor |
| 1 | thunk to Shrine keyed destructor |
| 1 | thunk to Beam unregister wrapper |
| 1 | thunk to component registration destructor erasing the LabyrinthTrigger key |
| 1 | thunk to StateMachine keyed destructor |
| 1 | thunk to HeistRewardDisplay destructor |
| 1 | thunk to GroundEffect unregister destructor |
| 1 | thunk to Installs vtable and erases InteractionAction key from linked object's +0x10 string map |
| 1 | thunk to Installs vtable and erases ItemDisplayCase key from linked object's +0x10 string map |
| 1 | thunk to Destroy 0x88-byte record vector after cleaning each +0x8 subobject, then free and zero storage |
| 1 | thunk to Scales the float pair |
| 1 | thunk to Life |
| 1 | thunk to Actor |
| 1 | thunk to Destroys a 0x38-byte record buffer |
| 1 | thunk to Terrain edges loader |
| 1 | thunk to Terrain plugin registry |
| 1 | thunk to 0x60-byte vector destructor |
| 1 | thunk to Action key resolution |
| 1 | thunk to uses the Stats table (8 calls) |
| 1 | thunk to Destroys a 0x78-byte-element vector, cleans each element, frees its buffer and zeroes the pointer triple |
| 1 | thunk to circle-grid scan |
| 1 | thunk to 0x18-byte triple-pointer vector destructor |
| 1 | thunk to 'bridge_start' attaches the object to the table cache |
| 1 | thunk to Synthesis bridge marker layout |
| 1 | thunk to Critical path builder |
| 1 | thunk to 0x38-byte row vector destructor |
| 1 | thunk to EPK application helper |
| 1 | thunk to overlay argument parser |
| 1 | thunk to vector destructor for 0x30-byte entries |
| 1 | thunk to 0x18-byte-element vector destructor |
| 1 | thunk to 0x28-byte element array teardown |
| 1 | thunk to Destroys a 0x20-byte record buffer |
| 1 | thunk to clears +0x18 and +0x20, frees +0x10 pointer entries, releases the +0x8 array, then frees +0x0 |
| 1 | thunk to Member randomizer, twin |
| 1 | thunk to reverse 0x98-byte element teardown |
| 1 | thunk to vector range destructor |
| 1 | thunk to 0x20-byte element array teardown |
| 1 | thunk to 0x50-byte element vector destructor |
| 1 | thunk to heap-backed callable holding a tagged argument and a default-true flag |
| 1 | thunk to Remove matching packed callbacks from a shared component and clear its +0x50/+0x58 pointer list |
| 1 | thunk to StateMachine argument adapter |
| 1 | thunk to Validates that a tagged Game Object or Animated Object supplies the StateMachine shared component |
| 1 | thunk to Randomize Animated playback scalar over the current +0x1bc-minus-+0x1b8 span, accepting tagged game objects |
| 1 | thunk to room layout builder |
| 1 | thunk to vector destructor for 0x20-byte entries with nested vector at +0x8 and leading reference-counted control |
| 1 | thunk to 0x18-byte handle-vector destructor |
| 1 | thunk to Destroys a 0x58-byte record vector with wide strings at +8, frees backing storage and clears the span |
| 1 | thunk to 0x190-byte vector teardown |
| 1 | thunk to destroys a vector of 0x38-byte entries |
| 1 | thunk to Reads the lazy language cache |
| 1 | thunk to Portal unregister destructor |
| 1 | thunk to owned pointers at +0x00 through +0x50 and the inline member at +0x58 |
| 1 | thunk to UI object teardown |
| 1 | thunk to 0x48-byte-record vector teardown |
| 1 | thunk to 0x20-stride nested-vector cleanup |
| 1 | thunk to Mods keyed unregister |
| 1 | thunk to LocalStats keyed unregister |
| 1 | thunk to HeistBlueprint key unregistering destructor |
| 1 | thunk to UltimatumTrial keyed destructor |
| 1 | thunk to ExpeditionSaga keyed destructor |
| 1 | thunk to ArchnemesisMod/NUL keyed destructor |
| 1 | thunk to LakeTablet keyed unregister |
| 1 | thunk to SanctumKey keyed unregister |
| 1 | thunk to one-time wide-text handoff |
| 1 | thunk to Anointment group builder |
| 1 | thunk to object teardown |
| 1 | thunk to inline-storage array destructor |
| 1 | thunk to download worker |
| 1 | thunk to Destroy 0x48-byte record vector with wide string cleanup; free aligned storage and zero pointers |
| 1 | thunk to Destroys 0x20-byte entries in reverse, clearing +0x10/+0x18 and freeing non-inline vector storage |
| 1 | thunk to AnimatedRender key unregistering destructor |
| 1 | thunk to resets own vptr and erases SoundEvents from the owner's string-keyed map at +0x10 |
| 1 | thunk to BoneGroups map cleanup |
| 1 | thunk to Hull keyed unregister |
| 1 | thunk to Melee keyed destructor |
| 1 | thunk to Lights component destructor |
| 1 | thunk to resets own vptr and erases DecalEvents from the owner's string-keyed map at +0x10 |
| 1 | thunk to resets own vptr and erases ScreenShake from the owner's string-keyed map at +0x10 |
| 1 | thunk to component registration destructor erasing the DeepwaterLantern key |
| 1 | thunk to resets own vptr and erases SoundParams from the owner's string-keyed map at +0x10 |
| 1 | thunk to ObjectHiding registration destructor |
| 1 | thunk to component registration destructor erasing the ProximityTrigger key |
| 1 | thunk to animation update |
| 1 | thunk to ExprTk parameter-sequence loader |
| 1 | thunk to instance block refresh |
| 1 | thunk to reverse-destroys narrow strings and frees aligned backing storage unless it is the inline buffer at +0x18 |
| 1 | thunk to Destroys small-buffer vector of 0x38-byte entries |
| 1 | thunk to Destroys small-buffer vector of 0x30-byte entries |
| 1 | thunk to reverse 0x60-byte record vector teardown |
| 1 | thunk to 0x28-stride inline-capacity container cleanup |
| 1 | thunk to SleepableEffect holder ctor |
| 1 | thunk to AnimatedObjectEvent executor |
| 1 | thunk to visit non-null pointer entries in reverse and free non-inline backing storage |
| 1 | thunk to 0x2f0-byte object teardown |
| 1 | thunk to two-range post-dispatch wrapper |
| 1 | thunk to destroys and clears 0x90-byte-entry vector, destroying narrow strings at each entry +0/+0x20 |
| 1 | thunk to view-state update dispatcher |
| 1 | thunk to 0x120-byte vector destructor |
| 1 | thunk to thread-safe polymorphic singleton accessor with accounted payload allocation and exit cleanup |
| 1 | thunk to Drops dead entries from the five effect containers and reclaims each replaced effect from the hazard domain |
| 1 | thunk to Scaling-factor dispatch |
| 1 | thunk to Filter 0x10-byte pending entries by a slot-bound predicate, invoking flagged-entry callbacks before erasing |
| 1 | thunk to releases a buffer of 0xa8-byte records with strings at +0, +0x20 and +0x40 |
| 1 | thunk to inline-buffer vector teardown for 0x110-byte elements |
| 1 | thunk to inline-backed 0x338-byte-record array teardown |
| 1 | thunk to UniqueMesh reader |
| 1 | thunk to destroys a 168-byte-element inline vector and frees external per-element and outer buffers |
| 1 | thunk to 0xb8-stride inline-vector teardown |
| 1 | thunk to frees noninline buffers in reverse over 0x60-byte records, then frees the noninline outer buffer |
| 1 | thunk to reference-handle vector cleanup |
| 1 | thunk to vec_data_store release |
| 1 | thunk to small-buffer vector destructor |
| 1 | thunk to 0x78-stride vector teardown |
| 1 | thunk to Destroys 0xa0-byte records in reverse order and frees storage unless it is inline at +0x18 |
| 1 | import thunk: jumps through the import slot of WS2_32.dll!#151 |
| 1 | thunk to capped byte-string append |
| 1 | thunk to getaddrinfo thread starter |
| 1 | import thunk: jumps through the import slot of KERNEL32.dll!CloseHandle |
| 1 | thunk to curl |
| 1 | thunk to Exception pointer initializer |
| 1 | import thunk: jumps through the import slot of KERNEL32.dll!GetCurrentThreadId |
| 1 | import thunk: jumps through the import slot of KERNEL32.dll!SwitchToThread |
| 1 | import thunk: jumps through the import slot of KERNEL32.dll!AcquireSRWLockExclusive |
| 1 | import thunk: jumps through the import slot of KERNEL32.dll!AcquireSRWLockShared |
| 1 | import thunk: jumps through the import slot of KERNEL32.dll!ReleaseSRWLockExclusive |
| 1 | import thunk: jumps through the import slot of KERNEL32.dll!ReleaseSRWLockShared |
| 1 | import thunk: jumps through the import slot of KERNEL32.dll!Sleep |
| 1 | import thunk: jumps through the import slot of KERNEL32.dll!LocalFree |
| 1 | import thunk: jumps through the import slot of KERNEL32.dll!EnterCriticalSection |
| 1 | import thunk: jumps through the import slot of KERNEL32.dll!LeaveCriticalSection |
| 1 | thunk to wide-string storage teardown |
| 1 | thunk to component default slot 10 |
| 1 | import thunk: jumps through the import slot of bcrypt.dll!BCryptGenRandom |
| 1 | thunk to purge aligned 64-KiB segment blocks and update two 512-bit tracking masks |
| 1 | thunk to 'unable to use secure randomness\n' handler with rdx = 1 |
| 1 | thunk to heap statistics report |
| 1 | thunk to memset |
| 1 | thunk to Oodle LZ byte-string hash |
| 1 | thunk to 'Bad cast' raises a C++ exception |
| 1 | thunk to CRT heap allocator |
| 1 | thunk to memcpy |
| 1 | thunk to CRT signal with rcx = 1 |
| 1 | thunk to MSVC CRT _recalloc_base |
| 1 | thunk to FSR3 resource naming |
| 1 | import thunk: jumps through the import slot of KERNEL32.dll!FlsAlloc |
| 1 | import thunk: jumps through the import slot of KERNEL32.dll!FlsFree |
| 1 | import thunk: jumps through the import slot of KERNEL32.dll!FlsGetValue |
| 1 | import thunk: jumps through the import slot of KERNEL32.dll!FlsSetValue |
| 1 | import thunk: jumps through the import slot of KERNEL32.dll!GetStringTypeW |
| 1 | thunk to Group nearby same-direction segments into edge rings and derive partner links and majority flags |
| 1 | import thunk: jumps through the import slot of KERNEL32.dll!RtlUnwind |
| 1 | thunk to Frees memory with rcx = static object +0x10 |
| 1 | thunk to UI element destructor with rcx = static object +8 |
| 1 | thunk to narrow string destructor with rcx = static object +0x30 |
| 1 | thunk to narrow string destructor with rcx = static object +0x60 |
| 1 | thunk to narrow string destructor with rcx = static object +0x90 |
| 1 | thunk to narrow string destructor with rcx = static object +0xc0 |
| 1 | thunk to narrow string destructor with rcx = static object +0xf0 |
| 1 | thunk to narrow string destructor with rcx = static object +0x120 |
| 1 | thunk to narrow string destructor with rcx = static object +0x150 |
| 1 | thunk to narrow string destructor with rcx = static object +0x180 |
| 1 | thunk to narrow string destructor with rcx = static object +0x1b0 |
| 1 | thunk to narrow string destructor with rcx = static object +0x1e0 |
| 1 | thunk to narrow string destructor with rcx = static object +0x210 |
| 1 | thunk to narrow string destructor with rcx = static object +0x240 |
| 1 | thunk to narrow string destructor with rcx = static object +0x270 |
| 1 | thunk to narrow string destructor with rcx = static object +0x2a0 |
| 1 | thunk to narrow string destructor with rcx = static object +0x2d0 |
| 1 | thunk to narrow string destructor with rcx = static object +0x300 |
| 1 | thunk to narrow string destructor with rcx = static object +0x330 |
| 1 | thunk to narrow string destructor with rcx = static object +0x360 |
| 1 | thunk to narrow string destructor with rcx = static object +0x390 |
| 1 | thunk to narrow string destructor with rcx = static object +0x3c0 |
| 1 | thunk to narrow string destructor with rcx = static object +0x3f0 |
| 1 | thunk to narrow string destructor with rcx = static object +0x420 |
| 1 | thunk to narrow string destructor with rcx = static object +0x450 |
| 1 | thunk to narrow string destructor with rcx = static object +0x480 |
| 1 | thunk to narrow string destructor with rcx = static object +0x4b0 |
| 1 | thunk to narrow string destructor with rcx = static object +0x4e0 |
| 1 | thunk to narrow string destructor with rcx = static object +0x510 |
| 1 | thunk to narrow string destructor with rcx = static object +0x540 |
| 1 | thunk to narrow string destructor with rcx = static object +0x570 |
| 1 | thunk to narrow string destructor with rcx = static object +0x5a0 |
| 1 | thunk to narrow string destructor with rcx = static object +0x5d0 |
| 1 | thunk to narrow string destructor with rcx = static object +0x600 |
| 1 | thunk to narrow string destructor with rcx = static object +0x630 |
| 1 | thunk to narrow string destructor with rcx = static object +0x660 |
| 1 | thunk to narrow string destructor with rcx = static object +0x690 |
| 1 | thunk to narrow string destructor with rcx = static object +0x6c0 |
| 1 | thunk to pointed-to 0x80-byte object teardown with rcx = static object +0x31a0 |
| 1 | thunk to Download updater coordinator with rcx = static object +0x48 |
| 1 | thunk to Download updater coordinator with rcx = static object +0x90 |
| 1 | thunk to Download updater coordinator with rcx = static object +0xd8 |
| 1 | thunk to Download updater coordinator with rcx = static object +0x120 |
| 1 | thunk to Download updater coordinator with rcx = static object +0x168 |
| 1 | thunk to Download updater coordinator with rcx = static object +0x1b0 |
| 1 | thunk to Download updater coordinator with rcx = static object +0x1f8 |
| 1 | thunk to Download updater coordinator with rcx = static object +0x240 |
| 1 | thunk to CRT free wrapper with rcx = static object +8 |
| 1 | thunk to drop an intrusive reference and clear the leading pointer field with rcx = static object +8 |
| 1 | thunk to D3D12 render device ctor with rcx = static object +0x350 |
| 1 | thunk to Destroys the wide string with rcx = static object +0x4f0 |
| 1 | thunk to D3D12 render device ctor with rcx = static object +0x548 |
| 1 | thunk to 0x318-byte UI scalar deleting destructor with rcx = static object +8 |
| 1 | thunk to Action dispatcher with rcx = static object +0x30 |
| 1 | thunk to UI object destructor with rcx = static object +8 |
| 1 | thunk to Destroys the wide string with rcx = static object +8 |
| 1 | thunk to wide string destructor with rcx = TEB stack base +0x730 |
| 1 | thunk to narrow string destructor with rcx = TEB stack base +0x758 |
| 1 | thunk to MSVC iostream-derived object destructor with rcx = TEB stack base +0x780 |
| 1 | thunk to MSVC iostream-derived object destructor with rcx = TEB stack base +0x880 |
| 1 | thunk to MSVC vector storage cleanup with rcx = TEB stack base +0xa20 |
| 1 | thunk to wide string destructor with rcx = TEB stack base +0x6a8 |
| 1 | thunk to inline-storage array destructor with rcx = TEB stack base +0x1e0 |
| 1 | thunk to scalar deleting destructor with rcx = TEB stack base +0x688 |

## How it reached the database

1. `validate_ledger.py` on the ledger: every record passed, none rejected.
2. `re_db_ingest.py --write`: the 1,989 names went to `proposals.pending.json`, because the
   database had never seen their addresses.
3. `append_index.py`: the 1,989 rows appended to the address index under this run's title.
4. `re_db.py build`: symbols 210,064 -> 212,053.
5. `promote_pending.py`: the waiting proposals reattached to their rebuilt symbol ids and
   marked accepted; `re_db.py build` again.
6. `re_db.py check`: the database agrees with its sources. `re_db.py golden`: 38/38.

## Reproduce / verify

```powershell
cd F:\LocalExile-RE-Database
python -I -X utf8 scripts/re/naming/lead_thunk_batch.py --report <run>\REPORT.md
python -I -X utf8 scripts/re/naming/validate_ledger.py <run>\names.jsonl
python -I -X utf8 scripts/re/naming/lead_thunk_batch.py --from-ledger <run>\names.jsonl
python -I scripts/re/re_db.py build && python -I scripts/re/re_db.py check && python -I scripts/re/re_db.py golden
```

## What this sweep found on the way

* **`thunk_of` is not a list of thunks.** 5,465 of the 7,523 unnamed rows lie inside another
  function's `.pdata` range. Naming them from `thunk_of` alone would have put 5,465 names on
  addresses no call can reach.
* **The import table is what an indirect stub jumps to.** 21 stubs are one
  `jmp qword ptr [slot]` and the slot is a row of the import table: `Sleep`,
  `EnterCriticalSection`, `GetTickCount`, `BCryptGenRandom`, `RtlUnwind` and the rest. The
  module and symbol come from the build, so these carry `read-in-build`.
* **A stub of a stub exists.** The family rule takes `thunk to ` off the target's name, so a
  stub whose target is itself a stub reads `thunk to <family>`, not `thunk to thunk to`.
