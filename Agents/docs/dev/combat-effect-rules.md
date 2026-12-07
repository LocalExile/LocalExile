# Combat effect rules

A combat effect rule in `world.db` (`fx_rules`, `fx_rule_sources`, `fx_rule_when`, `fx_rule_if`, `fx_rule_do`) names the source that supplies a value, the event that fires the rule, the conditions it must pass, and the action and its recipient. The Game module validates all enabled `built` rules and compiles them once per world-data snapshot inside the unified `EffectRules` / `FxRules` engine. If a rule fails validation on reload, the Gateway keeps the previous snapshot. [Compiler](../../../Modules/Core/Game/Effects/FxRules.cs) · [Runtime](../../../Modules/Core/Game/Effects/EffectRules.cs) · [World-data reload](../../../src/GameServer.Gateway/Data/GameData.cs) · [Data-driven architecture & mod hooks](data-driven-effect-rules.md)

## Frenzy on skill hit

A character or hostile monster with a chance to gain a Frenzy Charge on skill hit rolls that chance when it lands a hit. These are the five parts of the shipped `frenzy_on_skill_hit` rule:

| Table | Frenzy rule | Meaning |
| --- | --- | --- |
| `fx_rules` | `id = 'frenzy_on_skill_hit'`, `status = 'built'`, `enabled = 1`, `position = 10` | One switch controls the rule for both actors. |
| `fx_rule_sources` | `kind = 'stat'`, `key = 'add_frenzy_charge_on_skill_hit_%'` | The source stat supplies the chance as a percentage. |
| `fx_rule_when` | Two `hit` rows, one with `{}` and one with `{"who":"monster"}`. | The first applies to the player, the second to a hostile monster. |
| `fx_rule_if` | `chance` with `{"percent":{"from":"roll"}}` | Each eligible hit rolls the value of the source stat. |
| `fx_rule_do` | `charge` with `{"charge":"frenzy"}`, target `self` | The actor that landed the hit gains the charge through `EffectRules`. |

For a player, the chance is the sum of the character's stat and the stat on the skill used (`"skill": true`). For a monster, the chance comes from its own effects, including modifiers supplied by its map. `ord` numbers rows **within** a rule; `fx_rules.position` orders the rules of one event **for each actor**.
[Player events](../../../Modules/Core/Game/Combat/Resources/Charges.cs) · [Monster hits & rules](../../../Modules/Core/Game/Effects/MonsterRules.cs)

## Unified parts architecture

The single unified engine executes all `392` active `fx_rules` across `17` triggers (`fx_triggers`), `34` conditions (`fx_conditions`), `23` actions (`fx_actions`), `11` targets (`fx_targets`), `10` value modes (`fx_values`), `6` timers (`fx_timers`), `9` source kinds (`fx_givers`), and `5` rate/stack limits (`fx_limits`). There is no dual-engine toggle or fallback C# rule list.

For a new effect that fits the shipped parts:
1. Author a pending SQL update in `sql/updates/pending_world/` (or ship a data-only `fx_rules.json` bundle in a mod via `ModFxData`).
2. Assign a stable `fx_rules.id`, `status = 'built'`, valid `fx_rule_sources`, `fx_rule_when`, `fx_rule_if`, and `fx_rule_do` rows, and a unique `position` when order matters within an event.
3. Reload or reopen `world.db`; validation runs on `GameData.Current` via `EffectRules.Validate`.

## Verify an edit in a disposable world

Open PowerShell in the checkout folder that contains `GameServer.slnx` and run the verification tests with the .NET 10 SDK:

```powershell
dotnet test tests/GameServer.Gateway.Tests/GameServer.Gateway.Tests.csproj --filter "FullyQualifiedName~ChargeWorldRuleTests|FullyQualifiedName~EffectRulesEngineTests"
```

- `ChargeWorldRuleTests.Disabling_one_hit_rule_on_reload_changes_both_actors` opens a temporary world database, commits live SQL edits (`UPDATE fx_rules SET enabled = 0 WHERE id = 'frenzy_on_skill_hit'`), calls `GameData.Reload`, and verifies both player and monster hit rolls reflect the SQL change.
- `EffectRulesEngineTests` verifies single-engine invariants (no legacy `effect_rules` table, no `fx_rules.engine` column), JSON `ModFxData` loading/unloading, C# mod hooks (`RegisterCondition`, `RegisterValue`, `RegisterAction`, `Add`, `FireCustomTrigger`), and compiled `fx_quantities` formulas.
[Disposable-world charge tests](../../../tests/GameServer.Gateway.Tests/ChargeWorldRuleTests.cs) · [Unified engine tests](../../../tests/GameServer.Gateway.Tests/EffectRulesEngineTests.cs)
