# Whisperer

Whisperer is the Phrecia `Deadeye@3.29.3b` capability in the mod `phreciaascendancies` (LocalExile-Mods),
`Classes/Whisperer`.
The actual Ascendancy catalog row is 4, Characters row 3 (Ranger), BaseClass 2, ClassNo 2, start 56856.
The displayed name is not its stable ID; normal Deadeye remains a separate family.
Admission requires `phreciaascendancies` in the league and the known reviewed graph bytes.
The policy verifies the ordinary and original/combined graph hashes in `data/game-files.zip` read-only; the mod's
LECE client half supplies the combined graph through its read-only overlay.
That extracted pack attests its captured bytes, not a subsequently modified native installation.
No runtime GGPK decoder, client directory, archive installation or archive repair is introduced.
Idols remains independent.

## Ownership and consumers

The mod supplies the exact descriptor and mode-aware allocated node stats through the current policy.
It owns no autonomous class worker.
Reusable Mana, Recoup, spending and Blind rules live in `Modules/Core/Game` and also accept ordinary/item sources.
Gateway only exposes an opaque transfer-capable resource slot, a keyed lifetime lease, synchronous cleanup,
a per-attribute pool hand-over (`GameEvents.PoolSources`) and a synchronous continuous-flask observer.
There are no Phrecia class IDs or opt-in branches in those generic layers.

The resource slot is independent of Rampage's owned actors, jobs and worker.
Both Game and optional source-provider host lifetimes own callback-free Gateway retirement resources.
Death, close and retirement clear transient state synchronously; current-generation checks reject stale mutation/output.
Only primitive buff-removal receipts survive cleanup.
An ordinary connection's resources do not depend on the optional provider's lifetime.
Current module reload policy closes affected optional areas; durable class progress remains available on re-entry.
Already active areas register a Gateway identity for current Game replacement to resume player updates.
A separate Game lifetime lease claims the current area loops, independently of Rampage and resources.
It starts recovery, the slower player tick, AI, monster regeneration, collisions, Charges, Fortification, Rage, flask charges,
grounds, and the current minion/link and footstep roles at their existing cadences.
Retirement cancels old roles, and completion cannot release a replacement's claim.
Gateway server frames retain their existing single framework loop.
Tour is a finite guarded continuation; its normal completion does not stop the area owner.
Pending boss stages and fighting-minion contacts resume their existing deadlines, and old projectile runtimes retire
with the host lifetime. The neutral minion roster stays on the connection; Game replacement preserves its identity.
Minions step before links at 100 ms. Spirit, totem and enemy-aura publication rejects retired rules before bookkeeping.
Owned monster creation commits its roster callback with native create/wake at the current gate; pending summons
are consumed only at admission. Footsteps keep their animation progress and temporary-art deadlines on the connection.
Relic expiry commits its death and explosion in the same synchronous transaction before network output.
Accepted fighting-minion contacts commit XP, gem XP, quest flags, league kill hooks and loot before awaiting output.
Owned kills retain `PlayerKill=false`, so player-only hooks and charge grants stay excluded.
The current minion role drains neutral packets and deferred flask gains through the existing send/bar gates.
Retired senders cannot consume those receipts; late completion cannot repeat rewards.
Body-removal records retain the original monster identity, and native removal refuses a replacement actor.
The two built-in quest-drop handlers commit into the atomic kill's packet sink; ordinary async kills retain their path.
Deferred quest kills commit under QuestGate, cipher gate and the normal level-before-monster mutation scope.
The operation completes phase/ring spawns, unlocks and NPC changes before yielding.
Its single creation batch precedes dependent actor output; retirement cannot replay rewards or forms.
Quest flag/tree/stat projections remain current at publication rather than capturing an older whole-player snapshot.
Freeze acknowledgement and held-move orders commit at the current cipher gate under the mutation lock.
A retired pending send leaves the freeze generation and held click for replacement; accepted writes finish across reload.
The grouped regression holds Maven phase output through distinct-Game replacement and checks all four ring actors,
once-only identities, pending freeze/held-move refusal and an accepted held-move write completing after retirement.

Send-gate generation checks reject queued old output; old full stat/skill refreshes cannot overwrite current Blind.
Ordinary connections keep their area and resume recovery and Blind publication without a new character action.
Retired monster contacts are refused before hit bookkeeping, and retired Rage publishers stop before stat construction.

| Notable | Consumer |
|---|---|
| 4174 an infinite pursuit | Final Dexterity adds flat Mana before increases; Intelligence's inherent Mana is removed |
| 22720 we know all | Existing maximum-Mana attack lightning; signed -100% cost reduction doubles the supported cost |
| 26415 don't panic yet | Nearest-totem redirection, Ward, typed ES, then defensive Mana ([20](../protocol/20-damage.md#damage-taken-from-hits)); 20% post-Ward hit damage recouped as Mana |
| 53715 breathe deep | Accepted continuous Mana flask recovery also earns Life; independent queues and enduring Mana remain |
| 2266 there is more | Existing maximum/minimum Power and Frenzy charge consumers |
| 863 wait a little | Actual accepted Mana spending grants 10 Rage per 200, retaining the remainder |
| 23799 have you forgotten? | Existing attack-only fork and additional-fork projectile parameters |
| 50932 your mind is destroyed | Existing spell increases/reductions applied to attacks at 150% |
| 5888 not a word | Blind immunity, 100% Blind on hit and 50% increased Blind effect |

The nine small nodes each supply 6% increased maximum Mana and 10% increased attack damage.
Three connected eight-point builds cover every small and notable:

| Build | Nodes |
|---|---|
| Mana/damage | 17123, 4174, 1116, 22720, 27553, 50932, 15390, 26415 |
| Recovery/charges | 30419, 53715, 21095, 2266, 540, 863, 9982, 5888 |
| Fork/Blind | 17123, 4174, 1116, 22720, 24726, 23799, 9982, 5888 |

## Resource and contact boundaries

Recoup uses four game seconds and keeps fractional earnings until whole Mana can be published.
Its basis includes post-Ward damage absorbed by ES or defensive Mana; blocked hits, costs and DoT create no grants.
Full-Mana settlement discards earned fractions while preserving future grants and spending progress.
Only accepted skill/Vaal payment counts as spending; defensive loss, reservation, clamps and flask removal do not.
The existing Vaal admission transaction retains its readiness, captured payment, once-only deadline and executor guards.
The current supported Vaal Ground Slam catalog has zero Mana cost; a positive captured-plan test is an engine control.

The recovery writer preserves Life, Zealot's Oath, RF and leech ordering.
Lethal Ignite clears transient resources/Blind before any await and prevents Mana recovery in the same frame.
Continuous flask Life copying uses the accepted use's recipient snapshot across a paid node refund.
Instant and at-end Mana do not copy; the original Mana queue and duration remain independent of the Life recipient.
Recovery-flask payment commits instant pools, continuous queues, captured Life recipient and Adjacent/LifeFlask edges
under the same flask-bar transaction, before any inventory-send await.
The accepted recipient is neutral effect data, retained over Game replacement without an old Game object.
The flask-bar gate rechecks the admitting owner and item/cell before spending, so queued retired uses cannot charge.
Current publication drains retained inventory/use-sound/buff receipts once and samples current pools at its send gate.
Game retirement preserves paid effects; explicit/source/death/connection retirement retains copied-effect cleanup.
Life copying from a Mana flask does not turn that use into a LifeFlask trigger.
Utility-flask payment installs the accepted stat snapshot, pause-clock deadline and output receipts in one transaction.
The current resource writer owns expiry; pending End edges and presentation data survive Game replacement.
End reuse checks the accepted activation, original item/cell and current enchant again at payment, so old expiry,
manual refresh, moved/replaced items and removed enchants cannot remove or reuse a newer effect.
Smoke, consecrated ground and taunt updates share the current area claim and keep pending output across replacement.
Stationary consecrated ground, lingering coverage and scaled effect retain main's rules. Taunt uses the accepted
character snapshot and duration modifiers; its recovery buff keeps values `[PlayerId, 1]`.
Linked-target utility effects are installed in the same accepted payment transaction, with main's distinct recipient
scaling and current link-step expiry. Onslaught retains the character's additional effect scaling.
Each trigger root retains neutral chain data for accepted recipients and its generated Adjacent edges.
Payment records recipient progress atomically; replacement skips paid recipients and finishes unprocessed ones.
Distinct later roots/End events use fresh progress, and reciprocal Adjacent edges terminate within their chain.
Accepted utility duration/stat/ward logs and Start/End receipt labels keep main's observable meanings and reasons.
SavageHit uses actual Life lost after Ward, ES and defensive Mana; Block and ailment-transition triggers are retained.

Successful travel uses the checkpoint captured at `TryBeginAreaChange`, before the Auth await.
Destination loading freezes remaining Recoup and player Blind duration until area activation.
A refused transfer resumes the live draft and separately discards loading recovery; it does not restore that checkpoint.
Transfer tickets are character-bound, one-use and tied to both host generations.

Timed Blind, smoke, passive-aura Blind and Rampage Blind share one strongest Accuracy/Evasion reduction, applied once.
Immunity, target identity and removal apply to combat and publication, including owned-actor contacts.
Native timed-buff renewal tracks its own duration independently of the merged strongest stat value.
Publication captures sources once per pass; target count does not multiply full player-stat construction.
Selected and off-hand Accuracy retain their own/local scope before Blind.
Released projectiles retain independent Blind and Ignite snapshots; spell prediction keeps main's spell-only rule.
Send gates refresh current sources and lifetime checks after awaits and paid refunds.
The generic `/blind [seconds]` development control uses normal immunity/liveness and current Blind publication.
Its default is four seconds and accepted explicit durations are finite values in `(0, 60]`.
Slash dispatch rebuilds the current league's command table through the existing Gateway factory before execution.
A completed Game/Commands reload therefore affects the next command in the same inbox batch as well as later packets.
Gateway Send/Reply sinks and dynamic mod fallback remain in that factory; retired Game publication guards stay active.
This dispatch boundary does not promise that every mid-command file-watcher race is safe beyond the existing guards.

## Current-main reconciliation

The isolated candidate reconstructs source `a8afe49e1036868c4a27e45a9b32e2e400f0ee14`, reconciled with main
`64b14bd6898408bb1d9f916327ef3fb8807bcffd` and its Labyrinth room traps.
It retains lockstep/server-frame dispatch beside resource activation and the current area-owner bridge.
Living collision keeps freeze presentation, held-move release, wake-zone maintenance and main's walker stepping.
The removed sweep, collision-position cache, crowd escape and Mercy modules stay removed.
Minion attack admission chooses the in-place or chasing native action inside its current-generation send gate.
Moving checks use main's walk state, while charge publication remains an atomic current batch.
Lifetap Life payment and flask recovery, Point Blank, melee proximity, profane grounds and the stat-tail cache remain.
The cache includes the captured Blind reduction and computes each hand's own rating before applying it.
The quest fixture registers the actual campaign tables and uses QuestObjects instead of deleted Mercy.
Accepted quest-item drops commit synchronously; remaining campaign kill effects use the current Game drainer.
The bounded quest operation cannot yield between phase creation and its remaining spawns or NPC mutations.
Trap degeneration shares the current scheduled recovery writer, can kill after ES absorption, and publishes death
through the same epoch/cipher gate as lethal ailments.
A resumed-writer regression verifies that lethal degeneration cannot grant Mana recovery after death.
Physical trap hits retain their type through the shared resource writer, including physical defensive Mana.

Exactly two new Gateway Facts remain; no Core or Data tests are added.
No production data paths, generators, extraction manifests or client archives are changed.
Current implementation validation and bounded native results are recorded in PR #333.
The publisher retains the clean source, eight artifact hashes, loader copies, process identities and logs
under `logs/pr333-current-native` in its isolated checkout.
The minion supplement is partial; its ordinary action-cadence and Ancestral coverage gaps are not accepted parity.

## Validation limits

The historical correction starts at `9ed98ec7920c8d63f7e610cbc6877148dc6bea94`, retaining reconciled main
`d377bd256036242d2fb43f53eb7110b4897e1862`, `57053948` and `bf1fd6d0` ancestry, the four newer descriptors and generic APIs.
Exact `9ed98ec7` passed the recorded build without warnings/errors, Core 436, Data 45, Gateway 25 and unchanged
native V4 all 36 controls. The supplemental minion runner stopped on output-oracle assertions twice; neither a full
supplement pass nor a native product-bug conclusion is claimed from those incomplete runs.
Independent R10 resolved the previous stale-tree and charge-time objections, but found an ordinary ticker's buffered
charge-buff tail could follow accepted expiry/removal output and leave an untracked native buff.
That ordering reproduced on exact `9ed98ec7`, with actual legal grants, a real kill/public-hook hold, actual RunCharges,
a claimed area role, the real cipher write and the manually advanced production clock, including converted Power charges.
Ordinary, accepted and projectile charge consumers now build and acknowledge their complete current presentation at
the actual send gate. A pure pending hint does not acknowledge buffs or add idle ticker stat builds/gate waits.
The projectile outbox retains its existing source/epoch and pause guards; delayed expiry and retirement controls cover
its gate-time wrapper. Existing per-buff diagnostics remain tied to the actual gate-time packets.
The R13 charge admission/periodic/moving clocks, original deadlines and neutral connection values/shown identities remain.
Current Life/XP/quest/passive/equipment projections and immutable accepted event/drop output retain their prior guards.
The same two Facts retain all earlier resource, actual player/owned kill, paid-refund, minion/quest-drop, snapshot and reload
controls. Build/focused checks are local preparation; real-time/native/Auth/account-level and complete class acceptance
require revision-specific full suites, fresh review and native receipts for this corrected head.

The evidence below is historical and keeps its tested source/base scope.

The modular feature was reconstructed at main `33ea01513d38a839da09c0e77900e106540459dc` from frozen `918fbc6e`,
originally based on merged main `825b9711`.
Parent reconciliation `5f284df6` merges the feature with actual main `cc0f9c344d121b9ca5d86a8800648a8446896dc3`;
that merge leaves the preceding feature production/test paths unchanged.
Original PR head `1aa9a177` and private candidates `33c9a0c2`/`918fbc6e` remain historical references.
Their obsolete Gateway foundations, fixtures and historical native results do not establish this port's readiness.
Two new deterministic Gateway Facts exercise the actual policy/catalog, legal node sources, paid refunds,
resources, shared Blind, transfer and retirement through production helpers without real-time waits.
Combined assertions retain actual-Life SavageHit and accepted recovery-trigger behavior from the current main.
The existing Behemoth admission Fact adds a positive captured-payment/once-only spending control.
The replacement regression drives the actual admitted-area loops and Game-replacement bridge with manual scheduling.
It checks one replacement writer, Life/Mana/ES/flask/new Recoup progress, current Blind expiry and late old output/completion.
An additional control in that same Fact loads two distinct Game assemblies sharing Gateway.
It drives the replacement AI's actual 100-damage contact and current Rage publication under Blind and a held send gate.
Retired contact/Rage callbacks cannot accept zero-damage hits, clear Blind rows or acknowledge current publication state.
Exact-head build, suite, review and native results are recorded in PR #333 and ignored validation receipts.
At `a8cb0ee6`, the recorded full suites passed Core 436, Data 45 and Gateway 15.
Fourteen partial native controls covered legal A/B nodes and resource/outgoing-Blind behavior, then stopped at missing `/blind`.
Incoming immunity/refund, reload and build C were not accepted by that run.
The reload fix and restored command require their own current-head acceptance; older passes do not establish it.
The `8c8898e9` full suites also passed, but its native harness did not execute and review found the retained AI/Rage bugs.
At `106ac5a0`, full suites passed Core 436, Data 45 and Gateway 15; R3 review resolved the earlier findings but found
that active utility expiry still lost End automation on reload. Its partial native V3 checks did not include an enchanted
utility fixture and cannot certify that behavior. The utility correction extends the same Fact with distinct Game
assemblies, actual accepted catalog effects, a held send gate, reload-gap expiry and the real current drainer/payment.
It checks remaining duration, pause, exact End/removal identity, once-only reuse and charge spending, stale item/cell/enchant
rejection, current smoke/consecration expiry and late old completion. Removing the expiry ownership guard makes it fail.
At `b26a1aec`, full suites passed Core 436, Data 45 and Gateway 15; independent R4 separately confirmed current
utility End reuse but found that recovery flasks could pay and lose their use during a blocked inventory send.
The recovery correction extends the same Fact with distinct Game assemblies and actual catalog admission for ordinary
50-Mana recovery, copied Life, instant Life/Mana, at-end/Enduring Mana and independent hybrid durations.
It drives current production recovery, verifies one payment/Adjacent classification and native sound/buff output,
and checks full-Mana leech/Recoup settlement plus retained pre-payment source-stop refusal.
The `b26a1aec` native V4 run was partial (29 checks); source triage confirmed stale cached Commands closures after
ordinary Game reload. The dispatch correction extends the same Fact with distinct actual Game and Commands assemblies
and their actual builders. A manually scheduled isolated dependency wave drives production slash dispatch in one batch,
then a later packet, requiring current strength publication while the old cached closure remains unable to send.
It also checks unchanged area/connection, current league filtering and Gateway sinks/mod-fallback wiring.
This deterministic control does not replace the unchanged native same-area reload acceptance flow.
Independent R5 at `5f284df6` resolved the earlier objections but found replay of an already-paid trigger recipient
across Game replacement. The same Fact now drives actual Block payment behind a held cipher gate with distinct Game
assemblies, unfinished recipients and reciprocal Adjacent edges. It checks no replay payment, later valid End/new roots,
and refusal before payment after old Game retirement. Captured production logs check accepted 7.2-second uses,
native Start/natural End labels and actual paid Iron Flask Ward restoration.
The `5f284df6` native V4 run was partial (34 checks), stopping on the missing accepted-use log before utility reload.
The corrected `57053948` on main `cc0f9c34` subsequently passed the recorded solution build (zero warnings/errors),
Core 436, Data 45, Gateway 15, unchanged native V4 all 36 controls and fresh independent R6 (no confirmed P1/P2).
That exact native run includes one enchanted utility surviving an extra Game reload and two 7.2-second uses
with charges 60 -> 30 -> 0 from one input. These are historical receipts for `57053948`, not the new combined base.
Current full-suite, independent-review and native acceptance require their own exact-head PR receipts;
these deterministic/build checks and historical full/native passes do not establish whole-class readiness.
