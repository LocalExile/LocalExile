#!/usr/bin/env python3
"""Execution-context capability audit for LocalExile (maintainer-side, stdlib only).

Reads `data/client.db` and the repository's built Gateway/Game assemblies to evaluate every
active effect in the standard obtainable active-gem pool across all execution contexts
(direct, totem, trap, mine, trigger, brand, link, minion, aura).  The evaluation is performed
by the real C# capability model (`SkillExecutionProfileOf`/`SkillExecutionProfile`,
`TriggerPayloadRegistry.ResolveTriggerPayload`, `IsUnsupportedVaal*` via the refusal helpers)
in a temporary console project created outside the repository; this script does not mirror
those rules in Python.

The standard active pool filter and the support-effect pool filter are loaded from
`scripts/re/support_coverage_audit.py` (607 active variants / 342 SkillGems rows / 561 unique
active GrantedEffects; 231 standard support variants / 236 standard support effects and 10 meta
support effects).  The script asserts those counts with a message so a client-data or filter
change is visible.

Run from the repository root after a normal solution build (`dotnet build GameServer.slnx`):

    python3 scripts/re/execution_context_audit.py
    python3 scripts/re/execution_context_audit.py --json /tmp/execution-context-audit.json
    python3 scripts/re/execution_context_audit.py --matrix-out /tmp/execution-context-matrix.json
    python3 scripts/re/execution_context_audit.py --allow-gaps

Context representatives:
  * Direct, Brand, Link, Minion, Aura: the bare resolved gem (client skill types).
  * Totem, Trap, Mine, Trigger: the bare gem plus every compatible standard support effect
    that enables that context via the real `GemSupports.Resolve` compatibility model
    (is_totem stat / AddedActiveSkillTypes 32, 35, 36). Weapon-restricted supports resolve
    with a representative allowed weapon class (bow row 13 for Manaforged/Snipe/bow supports).
  * Attack skill profiles are evaluated against representative players holding each weapon
    family (unarmed, bow, wand, one-hand mace/sword/axe/dagger, two-hand mace/sword/axe,
    staff, dual one-hand melee and shield) and the results are unioned; the unarmed profile
    is also recorded separately, so weaponless refusals are not mistaken for capability gaps.
Each context result is `executable`, `explicit_refusal` (with reason), `unexplained_gap`
(data-compatible but neither executor nor reason), `unexpected_executable` (an executor
without data compatibility), or `not_applicable`. The audit verifies the profile contract
that every data-compatible context either executes or has an explicit non-empty refusal,
and fails on missing refusals or executors without data compatibility.

Trigger-family coverage evaluates every standard Triggerable effect (both spells and attacks)
against all ten trigger source families, and also exercises positive ItemGrant cases: a
synthetic worn/implicit grant and a one-Triggered-support item trigger, alongside the bare
negative baseline (with excluded reasons reported for each case).

Exit status:
  0  no unexplained gaps (and no runner errors)
  1  unexplained gaps remain (or runner errors); use `--allow-gaps` to make gaps non-fatal
  2  usage/setup failure (missing data, missing build, temporary project failure)

The script is deterministic (stable sorted output, no timestamps), reads client.db read-only,
and writes only to the requested output paths and a temporary directory outside the repo.
"""
import os
import sys

# Never write __pycache__ into the repository when loading the sibling audit helper.
sys.dont_write_bytecode = True

# scripts/re/dis.py shadows the stdlib `dis` module imported by inspect/dataclasses; remove
# the script directory from sys.path before importing anything else.
_SCRIPT_DIR = os.path.dirname(os.path.abspath(__file__))
sys.path = [p for p in sys.path if os.path.abspath(p or ".") != _SCRIPT_DIR]

import argparse
import importlib.util
import json
import platform
import shutil
import sqlite3
import subprocess
import tempfile
from collections import Counter
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
DB = ROOT / "data" / "client.db"
SUPPORT_AUDIT = ROOT / "scripts" / "re" / "support_coverage_audit.py"

CONTEXTS = [
    "Direct", "Totem", "Trap", "Mine", "Trigger",
    "Brand", "Link", "Minion", "Aura",
]
TRIGGER_FAMILIES = [
    "Spell", "Automation", "Autoexertion", "ManaforgedAttack", "MaloneyAttack",
    "SnipeAttack", "WarcryItem", "Hextouch", "MarkOnHit", "ItemGrant",
]

EXCLUDED_SUPPORT_IDS = {
    "Metadata/Items/Gems/SupportGemItemQuantity",
    "Metadata/Items/Gems/SupportGemSplit",
    "Metadata/Items/Gems/SupportGemVaalSoulHarvesting",
    "Metadata/Items/Gems/SupportGemTemporaryForTutorial",
}

# The C# runner is generated into a temporary directory outside the repo.  It references the
# already-built assemblies by path (no project reference, no build in the repository) and loads
# the same catalogs the Gateway loads at startup.
CSHARP_RUNNER = r"""
using System.Text.Json;
using System.Reflection;
using GameServer.Core;
using GameServer.Core.Accounts;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Game;

class Audit
{
    static readonly SkillExecutionContext[] Contexts =
    [
        SkillExecutionContext.Direct, SkillExecutionContext.Totem, SkillExecutionContext.Trap,
        SkillExecutionContext.Mine, SkillExecutionContext.Trigger, SkillExecutionContext.Brand,
        SkillExecutionContext.Link, SkillExecutionContext.Minion, SkillExecutionContext.Aura,
    ];

    static readonly TriggerSourceFamily[] Families = Enum.GetValues<TriggerSourceFamily>();

    static SkillExecutionCaps CapOf(SkillExecutionContext c) => c switch
    {
        SkillExecutionContext.Direct => SkillExecutionCaps.Direct,
        SkillExecutionContext.Totem => SkillExecutionCaps.Totem,
        SkillExecutionContext.Trap => SkillExecutionCaps.Trap,
        SkillExecutionContext.Mine => SkillExecutionCaps.Mine,
        SkillExecutionContext.Trigger => SkillExecutionCaps.Trigger,
        SkillExecutionContext.Brand => SkillExecutionCaps.Brand,
        SkillExecutionContext.Link => SkillExecutionCaps.Link,
        SkillExecutionContext.Minion => SkillExecutionCaps.Minion,
        SkillExecutionContext.Aura => SkillExecutionCaps.Aura,
        _ => SkillExecutionCaps.None,
    };

    sealed record EffectInfo(int Effect, string Id);
    sealed record Pool(List<EffectInfo> Effects, List<int> SupportEffects);

    sealed class ProfileVariant
    {
        public string Name = "";
        public SkillExecutionProfile Profile;
        public bool ProfileOk;
        public string? Error;
    }

    sealed record ProfilePlayer(string Name, Player Player);

    sealed class Rep
    {
        public int SupportRow = -1;
        public GemSupports.Applied? Applied;
        public SupportedGem Gem = null!;
        public ProfileVariant[] Variants = [];
    }

    static IReadOnlyDictionary<uint,int> BaseStats(int effect, int level = 1, int quality = 0) =>
        Program.Skills.EffectStats(effect, level, quality).ToDictionary(kv => kv.Item1, kv => kv.Item2);

    static Dictionary<uint,int> MergeStats(IReadOnlyDictionary<uint,int> baseStats,
        IReadOnlyList<GemSupports.Applied> supports)
    {
        var stats = new Dictionary<uint,int>(baseStats);
        foreach (var sup in supports)
            foreach (var (key, value) in sup.Stats)
            {
                uint stat = key;
                if (stat is Stat.BaseSpellCastTimeMs or Stat.VirtualBaseSpellCastTimeMs or Stat.HundredTimesCastsPerSecond
                    or Stat.CastingSpell or Stat.BaseLifeCost or Stat.LifeCost or Stat.BaseEsCost or Stat.EsCost
                    or Stat.BaseManaCost or Stat.ManaCost or Stat.BaseManaCostPerMinute or Stat.ManaCostPerMinute) continue;
                stats[key] = stats.GetValueOrDefault(key) + value;
            }
        return stats;
    }

    static SupportedGem MakeGem(int effect, IReadOnlyList<GemSupports.Applied> supports,
        WornGrantedSkills.Grant? worn = null) =>
        new(effect, 1, 0, supports, MergeStats(BaseStats(effect), supports), WornGrant: worn);

    static GemSupports.Applied ManualSupport(int row, int socket = 0)
    {
        var eff = Supports.Of(row) ?? throw new InvalidOperationException($"no support effect row {row}");
        return new GemSupports.Applied(new(row, 1, 0, socket), eff, 0, 100,
            Program.Skills.EffectStats(row, 1).ToList());
    }

    // Bow is ItemClasses row 13.  Weapon-restricted supports (Manaforged Arrows, Channelled
    // Snipe, Ballista Totem) cannot resolve with weaponClass=null; use a representative allowed
    // class (bow when allowed, otherwise the first allowed row) for the offline matrix.
    static int? SupportWeaponClass(int supportRow)
    {
        var support = supportRow >= 0 ? Supports.Of(supportRow) : null;
        if (support is not { Weapons.Length: > 0 }) return null;
        return support.Weapons.Contains(13) ? 13 : support.Weapons[0];
    }

    static void Main(string[] args)
    {
        string repo = args[0], input = args[1], output = args[2], tmp = args[3];
        Directory.SetCurrentDirectory(repo);
        var realOut = Console.Out;
        Console.SetOut(Console.Error);
        try
        {
            ClientTables.LoadAll();
            WorldLoader.Load(_ => { });
            Saves.Open(Path.Combine(tmp, "saves.db"));
            GameServer.Modules.Game.GameModule.LoadData();
        }
        finally { Console.SetOut(realOut); }

        var league = new LeagueRuntime(new League(LeagueCatalog.Standard, LeagueCatalog.Standard, false, false),
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Game" });

        Player MakeAuditPlayer(string name, params (byte Row, string TypeId)[] equipment)
        {
            var p = new Player(new(1, name, 1000, 1000, 100, 100, null, []), 1, 1) { LeagueModule = league };
            p.Character.Name = name;
            PlayerInventories.SetClass(name, p.Character.ClassRow);
            var catalog = ItemsFor(p);
            var inventory = PlayerInventories.For(name, catalog);
            foreach (var (row, typeId) in equipment)
            {
                var type = catalog.ById(typeId)
                    ?? throw new InvalidOperationException($"audit representative weapon missing: {typeId}");
                inventory.Add(row, 0, 0, ItemCatalog.Create(type));
            }
            return p;
        }

        const string BowType = "Metadata/Items/Weapons/TwoHandWeapons/Bows/Bow1";
        const string WandType = "Metadata/Items/Weapons/OneHandWeapons/Wands/Wand1";
        const string MaceType = "Metadata/Items/Weapons/OneHandWeapons/OneHandMaces/OneHandMace1";
        const string SwordType = "Metadata/Items/Weapons/OneHandWeapons/OneHandSwords/OneHandSwordC";
        const string AxeType = "Metadata/Items/Weapons/OneHandWeapons/OneHandAxes/OneHandAxe1";
        const string DaggerType = "Metadata/Items/Weapons/OneHandWeapons/Daggers/Dagger1";
        const string TwoHandMaceType = "Metadata/Items/Weapons/TwoHandWeapons/TwoHandMaces/TwoHandMace1";
        const string TwoHandSwordType = "Metadata/Items/Weapons/TwoHandWeapons/TwoHandSwords/TwoHandSword1";
        const string TwoHandAxeType = "Metadata/Items/Weapons/TwoHandWeapons/TwoHandAxes/TwoHandAxe1";
        const string StaffType = "Metadata/Items/Weapons/TwoHandWeapons/Staves/Staff1";
        const string ShieldType = "Metadata/Items/Armours/Shields/ShieldStr1";
        var profilePlayers = new ProfilePlayer[]
        {
            new("unarmed", MakeAuditPlayer("AuditUnarmed")),
            new("bow", MakeAuditPlayer("AuditBow", (PlayerInventories.Weapon1, BowType))),
            new("wand", MakeAuditPlayer("AuditWand", (PlayerInventories.Weapon1, WandType))),
            new("one_hand_mace", MakeAuditPlayer("AuditOneHandMace", (PlayerInventories.Weapon1, MaceType))),
            new("one_hand_sword", MakeAuditPlayer("AuditOneHandSword", (PlayerInventories.Weapon1, SwordType))),
            new("one_hand_axe", MakeAuditPlayer("AuditOneHandAxe", (PlayerInventories.Weapon1, AxeType))),
            new("dagger", MakeAuditPlayer("AuditDagger", (PlayerInventories.Weapon1, DaggerType))),
            new("staff", MakeAuditPlayer("AuditStaff", (PlayerInventories.Weapon1, StaffType))),
            new("two_hand_mace", MakeAuditPlayer("AuditTwoHandMace", (PlayerInventories.Weapon1, TwoHandMaceType))),
            new("two_hand_sword", MakeAuditPlayer("AuditTwoHandSword", (PlayerInventories.Weapon1, TwoHandSwordType))),
            new("two_hand_axe", MakeAuditPlayer("AuditTwoHandAxe", (PlayerInventories.Weapon1, TwoHandAxeType))),
            new("dual_one_hand_melee", MakeAuditPlayer("AuditDualMelee",
                (PlayerInventories.Weapon1, MaceType), (PlayerInventories.Offhand1, MaceType))),
            new("shield", MakeAuditPlayer("AuditShield",
                (PlayerInventories.Weapon1, SwordType), (PlayerInventories.Offhand1, ShieldType))),
        };
        var player = profilePlayers[0].Player;

        var opts = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        var pool = JsonSerializer.Deserialize<Pool>(File.ReadAllText(input), opts)
            ?? throw new InvalidOperationException("pool input could not be read");

        var supportById = pool.SupportEffects.ToDictionary(r => r, r => Supports.Of(r));
        List<int> Enablers(Func<int, GemSupports.Effect, bool> pred) =>
            pool.SupportEffects.Where(r => supportById[r] is { } e && pred(r, e)).OrderBy(r => r).ToList();

        var totemEnablers = Enablers((row, e) =>
            Program.Skills.EffectStats(row, 1).Any(kv => kv.Item1 == Stat.IsTotem && kv.Item2 != 0));
        var trapEnablers = Enablers((row, e) => e.Added.Contains(32));
        var mineEnablers = Enablers((row, e) => e.Added.Contains(35));
        var triggerEnablers = Enablers((row, e) => e.Added.Contains(36));

        var errors = new List<string>();
        var effectResults = new List<object>();
        var resolveMethod = typeof(Game).GetMethod("ResolveTriggerPayload", BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new InvalidOperationException("ResolveTriggerPayload not found");

        (bool Available, string? Kind, string? Reason) Resolve(ushort skillId, SupportedGem gem, TriggerSourceFamily family)
        {
            var res = resolveMethod.Invoke(null, [player, skillId, gem, family]);
            if (res is null) return (false, null, "null resolution");
            var t = res.GetType();
            bool avail = (bool)t.GetProperty("Available")!.GetValue(res)!;
            var kindObj = t.GetProperty("Kind")!.GetValue(res);
            var reason = (string?)t.GetProperty("Reason")!.GetValue(res);
            return (avail, kindObj?.ToString(), reason);
        }

        Rep BuildRep(int effect, int supportRow)
        {
            if (supportRow < 0)
                return new Rep { SupportRow = -1, Applied = null, Gem = MakeGem(effect, []) };
            var applied = Supports.Resolve(effect, [new GemSupports.Candidate(supportRow, 1, 0, 0)], Program.Skills,
                SupportWeaponClass(supportRow));
            if (applied.Count == 0)
                return new Rep { SupportRow = supportRow, Applied = null, Gem = MakeGem(effect, []) };
            return new Rep { SupportRow = supportRow, Applied = applied[0], Gem = MakeGem(effect, applied) };
        }

        void EnsureProfile(Rep rep)
        {
            if (rep.Variants.Length > 0) return;
            // Only attack profiles depend on the equipped weapon (weapon restrictions and attack-totem hand checks).
            var players = Program.Skills.IsAttack(rep.Gem.Effect) ? profilePlayers : [profilePlayers[0]];
            var variants = new List<ProfileVariant>(players.Length);
            foreach (var pp in players)
            {
                var variant = new ProfileVariant { Name = pp.Name };
                try
                {
                    variant.Profile = SkillExecutionProfileOf(pp.Player, rep.Gem);
                    variant.ProfileOk = true;
                }
                catch (Exception ex)
                {
                    variant.Error = $"{ex.GetType().Name}: {ex.Message}";
                }
                variants.Add(variant);
            }
            rep.Variants = variants.ToArray();
        }

        static string ContextState(bool data, bool exec, SortedSet<string> reasons, out string? refusal)
        {
            refusal = null;
            if (exec && !data) return "unexpected_executable";
            if (exec) return "executable";
            if (reasons.Count > 0) { refusal = string.Join("; ", reasons); return "explicit_refusal"; }
            if (data) return "unexplained_gap";
            return "not_applicable";
        }

        foreach (var ef in pool.Effects)
        {
            int effect = ef.Effect;
            var bare = BuildRep(effect, -1);
            EnsureProfile(bare);
            var contextReps = new Dictionary<SkillExecutionContext, List<Rep>>
            {
                [SkillExecutionContext.Direct] = [bare],
                [SkillExecutionContext.Totem] = [bare],
                [SkillExecutionContext.Trap] = [bare],
                [SkillExecutionContext.Mine] = [bare],
                [SkillExecutionContext.Trigger] = [bare],
                [SkillExecutionContext.Brand] = [bare],
                [SkillExecutionContext.Link] = [bare],
                [SkillExecutionContext.Minion] = [bare],
                [SkillExecutionContext.Aura] = [bare],
            };
            foreach (var (rows, ctx) in new[]
            {
                (totemEnablers, SkillExecutionContext.Totem),
                (trapEnablers, SkillExecutionContext.Trap),
                (mineEnablers, SkillExecutionContext.Mine),
                (triggerEnablers, SkillExecutionContext.Trigger),
            })
            {
                foreach (int row in rows)
                {
                    var rep = BuildRep(effect, row);
                    if (rep.Applied is null) continue;
                    EnsureProfile(rep);
                    contextReps[ctx].Add(rep);
                }
            }

            var ctxOut = new Dictionary<string, object>();
            foreach (var ctx in Contexts)
            {
                bool data = false, exec = false, weaponlessData = false, weaponlessExec = false;
                var reasons = new SortedSet<string>(StringComparer.Ordinal);
                var weaponlessReasons = new SortedSet<string>(StringComparer.Ordinal);
                foreach (var rep in contextReps[ctx])
                {
                    foreach (var variant in rep.Variants)
                    {
                        if (variant.Error is not null)
                        {
                            errors.Add($"{ef.Id} {ctx} support={rep.SupportRow} weapon={variant.Name}: {variant.Error}");
                            continue;
                        }
                        if (!variant.ProfileOk) continue;
                        var p = variant.Profile;
                        var cap = CapOf(ctx);
                        bool d = p.Has(p.Data, cap);
                        bool x = p.Executes(ctx);
                        var r = p.Refusal(ctx);
                        data |= d;
                        exec |= x;
                        if (!string.IsNullOrEmpty(r)) reasons.Add(r);
                        if (variant.Name == "unarmed")
                        {
                            weaponlessData |= d;
                            weaponlessExec |= x;
                            if (!string.IsNullOrEmpty(r)) weaponlessReasons.Add(r);
                        }
                    }
                }
                string state = ContextState(data, exec, reasons, out string? refusal);
                string weaponlessState = ContextState(weaponlessData, weaponlessExec, weaponlessReasons,
                    out string? weaponlessRefusal);
                ctxOut[ctx.ToString()] = new Dictionary<string, object?>
                {
                    ["state"] = state,
                    ["data"] = data,
                    ["executable"] = exec,
                    ["refusal"] = refusal,
                    ["weaponless_state"] = weaponlessState,
                    ["weaponless_data"] = weaponlessData,
                    ["weaponless_executable"] = weaponlessExec,
                    ["weaponless_refusal"] = weaponlessRefusal,
                };
            }
            effectResults.Add(new Dictionary<string, object?>
            {
                ["effect"] = effect,
                ["id"] = ef.Id,
                ["contexts"] = ctxOut,
            });
        }

        // Trigger-family coverage over every standard Triggerable effect (spells and attacks)
        // using the registry resolver, plus positive ItemGrant cases (synthetic worn/implicit
        // grant and one-Triggered-support item trigger) alongside the bare negative baseline.
        var triggerableEffects = new List<EffectInfo>();
        int triggerableSpells = 0, triggerableAttacks = 0;
        foreach (var ef in pool.Effects)
        {
            var eff = Supports.Of(ef.Effect);
            if (eff is null) continue;
            if (!eff.Types.Contains(31) || eff.Types.Contains(122)) continue;
            triggerableEffects.Add(ef);
            if (eff.Types.Contains(0)) triggerableAttacks++;
            else if (eff.Types.Contains(1)) triggerableSpells++;
        }
        int IsAttack(int effect) => Supports.Of(effect)?.Types.Contains(0) == true ? 1 : 0;

        int RowOf(string id) => Program.Skills.EffectRow(id);
        int PreferredRow(string[] ids)
        {
            foreach (var id in ids) { int r = RowOf(id); if (r >= 0) return r; }
            return -1;
        }
        int spellTriggerRow = PreferredRow(["SupportCastOnCritTriggered", "SupportCastWhileChannellingTriggered",
            "SupportCastOnDeath", "SupportCastWhenDamageTaken"]);
        if (spellTriggerRow < 0 && triggerEnablers.Count > 0) spellTriggerRow = triggerEnablers[0];
        var familySupportRow = new Dictionary<TriggerSourceFamily, int>
        {
            [TriggerSourceFamily.Spell] = spellTriggerRow,
            [TriggerSourceFamily.Automation] = RowOf("SupportAutomation"),
            [TriggerSourceFamily.Autoexertion] = RowOf("SupportAutoexertion"),
            [TriggerSourceFamily.ManaforgedAttack] = RowOf("SupportManaforgedArrows"),
            [TriggerSourceFamily.MaloneyAttack] = RowOf("SupportTriggerBowSkillOnBowAttack"),
            [TriggerSourceFamily.SnipeAttack] = RowOf("ChannelledSnipeSupport"),
            [TriggerSourceFamily.WarcryItem] = RowOf("SupportUniqueTriggerWarcryFromEnduranceChargeLost"),
            [TriggerSourceFamily.Hextouch] = RowOf("SupportCurseOnHitCurse"),
            [TriggerSourceFamily.MarkOnHit] = RowOf("SupportMarkOnHit"),
            [TriggerSourceFamily.ItemGrant] = -1,
        };

        Dictionary<string, object?> EvaluateTriggerFamily(TriggerSourceFamily fam, IEnumerable<EffectInfo> effects,
            int supportRow, bool wornGrant = false)
        {
            var results = new List<object>();
            int routed = 0, excluded = 0, gaps = 0;
            foreach (var ef in effects)
            {
                try
                {
                    SupportedGem gem;
                    bool compatible = true;
                    var worn = wornGrant
                        ? new WornGrantedSkills.Grant(1, -1, 0, "audit-worn-grant", 0, ef.Effect,
                            Program.Skills.EffectId(ef.Effect) ?? ef.Id, 1, true, false, false)
                        : (WornGrantedSkills.Grant?)null;
                    if (supportRow < 0)
                    {
                        gem = MakeGem(ef.Effect, [], worn);
                    }
                    else
                    {
                        var resolved = Supports.Resolve(ef.Effect,
                            [new GemSupports.Candidate(supportRow, 1, 0, 0)], Program.Skills,
                            SupportWeaponClass(supportRow));
                        compatible = resolved.Count > 0;
                        var applied = resolved.Count > 0 ? resolved : new[] { ManualSupport(supportRow) };
                        gem = MakeGem(ef.Effect, applied, worn);
                    }
                    var (avail, kind, reason) = Resolve(0, gem, fam);
                    if (avail) routed++;
                    else if (!string.IsNullOrEmpty(reason)) excluded++;
                    else gaps++;
                    results.Add(new Dictionary<string, object?>
                    {
                        ["effect"] = ef.Effect,
                        ["id"] = ef.Id,
                        ["is_attack"] = IsAttack(ef.Effect) != 0,
                        ["available"] = avail,
                        ["kind"] = avail ? kind : null,
                        ["reason"] = avail ? null : reason,
                        ["supportCompatible"] = compatible,
                    });
                }
                catch (Exception ex)
                {
                    gaps++;
                    errors.Add($"trigger {fam} {ef.Id}: {ex.GetType().Name}: {ex.Message}");
                    results.Add(new Dictionary<string, object?>
                    {
                        ["effect"] = ef.Effect,
                        ["id"] = ef.Id,
                        ["is_attack"] = IsAttack(ef.Effect) != 0,
                        ["available"] = false,
                        ["kind"] = null,
                        ["reason"] = null,
                        ["supportCompatible"] = false,
                    });
                }
            }
            return new Dictionary<string, object?>
            {
                ["routed"] = routed,
                ["excluded"] = excluded,
                ["gaps"] = gaps,
                ["results"] = results,
            };
        }

        var familyOut = new Dictionary<string, object>();
        foreach (var fam in Families)
            familyOut[fam.ToString()] = EvaluateTriggerFamily(fam, triggerableEffects, familySupportRow[fam]);

        var itemGrantCases = new Dictionary<string, object?>
        {
            ["worn_grant"] = EvaluateTriggerFamily(TriggerSourceFamily.ItemGrant, triggerableEffects, -1, wornGrant: true),
            ["triggered_support"] = EvaluateTriggerFamily(TriggerSourceFamily.ItemGrant, triggerableEffects, spellTriggerRow),
        };

        var payload = new Dictionary<string, object?>
        {
            ["effects"] = effectResults,
            ["trigger"] = new Dictionary<string, object?>
            {
                ["triggerableEffects"] = triggerableEffects.Count,
                ["triggerableSpells"] = triggerableSpells,
                ["triggerableAttacks"] = triggerableAttacks,
                ["families"] = familyOut,
                ["itemGrantCases"] = itemGrantCases,
            },
            ["errors"] = errors,
        };
        File.WriteAllText(output, JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }));
    }
}
"""


def die(message, code=2):
    print(f"execution_context_audit: {message}", file=sys.stderr)
    raise SystemExit(code)


def load_support_audit():
    if not SUPPORT_AUDIT.exists():
        die(f"missing {SUPPORT_AUDIT}")
    spec = importlib.util.spec_from_file_location("support_coverage_audit", SUPPORT_AUDIT)
    if spec is None or spec.loader is None:
        die(f"cannot load {SUPPORT_AUDIT}")
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def load_standard_pool():
    if not DB.exists():
        die(f"missing {DB}; start the servers once with scripts/dev/live.ps1 (which builds it)")
    support_audit = load_support_audit()
    conn = sqlite3.connect(f"file:{DB}?mode=ro", uri=True)
    conn.row_factory = sqlite3.Row
    try:
        tables = support_audit.read_tables(conn)
        gems = support_audit.build_catalog(tables)
        standard_bases, _sources = support_audit.standard_sources(tables, gems)
        active_rows = {k: v for k, v in gems.items() if not v["is_support"]}
        support_rows = {k: v for k, v in gems.items() if v["is_support"]}

        std_active = [
            (g, v)
            for g in active_rows.values()
            for v in g["variants"]
            if v["creatable"] and not support_audit.is_rgp(g, v) and g["base_row"] in standard_bases
        ]
        std_support = [
            (g, v)
            for g in support_rows.values()
            for v in g["variants"]
            if v["creatable"] and not support_audit.is_rgp(g, v)
            and g["base_id"] not in EXCLUDED_SUPPORT_IDS
        ]

        effects = {}
        for g, v in std_active:
            for effect in (v["effect"], v["effect2"]):
                if effect is None or effect < 0 or tables["GrantedEffects"][effect]["IsSupport"]:
                    continue
                entry = effects.setdefault(effect, {
                    "effect": effect,
                    "id": tables["GrantedEffects"][effect]["Id"],
                    "variants": set(),
                    "gem_rows": set(),
                })
                entry["variants"].add(v["name"])
                entry["gem_rows"].add(g["sg_row"])

        standard_support_effects = set()
        for _g, v in std_support:
            for effect in (v["effect"], v["effect2"]):
                if effect is not None and effect >= 0 and tables["GrantedEffects"][effect]["IsSupport"]:
                    standard_support_effects.add(effect)
        meta_support_effects = set()
        for _g, v in std_active:
            effect2 = v["effect2"]
            if effect2 is not None and effect2 >= 0 and tables["GrantedEffects"][effect2]["IsSupport"]:
                meta_support_effects.add(effect2)
        support_effects = standard_support_effects | meta_support_effects

        active_variant_count = len(std_active)
        gem_row_count = len({g["sg_row"] for g, _v in std_active})
        effect_count = len(effects)
        if (active_variant_count, gem_row_count, effect_count) != (607, 342, 561):
            die("standard active pool changed: got "
                f"{active_variant_count} variants / {gem_row_count} SkillGems rows / {effect_count} effects, "
                "expected 607 / 342 / 561 (update the audit expectations and report if client data changed)")
        if len(std_support) != 231:
            die(f"standard support pool changed: got {len(std_support)} support variants, expected 231")
        if len(standard_support_effects) != 236:
            die(f"standard support effects changed: got {len(standard_support_effects)}, expected 236 "
                "(match scripts/re/support_coverage_audit.py)")
        if len(meta_support_effects) != 10:
            die(f"meta support effects changed: got {len(meta_support_effects)}, expected 10 "
                "(match scripts/re/support_coverage_audit.py)")
        if len(support_effects) != len(standard_support_effects) + len(meta_support_effects):
            die("standard and meta support effect sets overlap: got "
                f"{len(support_effects)} combined from {len(standard_support_effects)} + "
                f"{len(meta_support_effects)}")

        pool_effects = []
        for effect in sorted(effects.values(), key=lambda e: (e["id"], e["effect"])):
            pool_effects.append({
                "effect": effect["effect"],
                "id": effect["id"],
                "variants": sorted(effect["variants"]),
                "gem_rows": sorted(effect["gem_rows"]),
            })
        return {
            "active_variants": active_variant_count,
            "skill_gems_rows": gem_row_count,
            "active_granted_effects": effect_count,
            "standard_support_variants": len(std_support),
            "standard_support_effects": len(standard_support_effects),
            "meta_support_effects": len(meta_support_effects),
            "support_effects_evaluated": len(support_effects),
            "effects": pool_effects,
            "support_effects": sorted(support_effects),
        }
    finally:
        conn.close()


def find_built_assemblies(configuration):
    gw_root = ROOT / "src" / "GameServer.Gateway" / "bin" / configuration
    candidates = sorted(gw_root.glob("net*/GameServer.Gateway.dll"))
    if not candidates:
        die(f"missing built Gateway assembly under {gw_root}; run `dotnet build GameServer.slnx` "
            f"(or pass --configuration Release after building that configuration)")
    preferred = [p for p in candidates if p.parent.name == "net10.0"]
    gateway_dll = (preferred or candidates)[-1]
    gateway_dir = gateway_dll.parent
    game_dll = ROOT / "Modules" / "Core" / "Game" / "bin" / "game.dll"
    if not game_dll.exists():
        die(f"missing built Game module assembly at {game_dll}; run `dotnet build GameServer.slnx`")
    return gateway_dir, game_dll


def runtime_identifier():
    system = platform.system().lower()
    machine = platform.machine().lower()
    arch = {
        "x86_64": "x64", "amd64": "x64",
        "aarch64": "arm64", "arm64": "arm64",
        "i386": "x86", "i686": "x86", "x86": "x86",
        "armv7l": "arm", "armv7": "arm",
        "ppc64le": "ppc64le", "s390x": "s390x", "riscv64": "riscv64",
    }.get(machine, machine)
    os_name = {"linux": "linux", "darwin": "osx", "windows": "win"}.get(system)
    return f"{os_name}-{arch}" if os_name else None


def xml_escape(value):
    return (str(value).replace("&", "&amp;").replace("<", "&lt;")
            .replace(">", "&gt;").replace('"', "&quot;"))


def write_temp_project(work_dir, gateway_dir, game_dll):
    dlls = sorted(gateway_dir.glob("*.dll"))
    refs = []
    for dll in dlls:
        refs.append(
            f'    <Reference Include="{xml_escape(dll.stem)}">'
            f'<HintPath>{xml_escape(dll)}</HintPath><Private>true</Private></Reference>'
        )
    refs.append(
        f'    <Reference Include="game">'
        f'<HintPath>{xml_escape(game_dll)}</HintPath><Private>true</Private></Reference>'
    )
    native_items = []
    rid = runtime_identifier()
    if rid:
        native_dir = gateway_dir / "runtimes" / rid / "native"
        if native_dir.is_dir():
            for item in sorted(p for p in native_dir.iterdir() if p.is_file()):
                native_items.append(
                    f'    <None Include="{xml_escape(item)}" Link="{xml_escape(item.name)}" '
                    f'CopyToOutputDirectory="PreserveNewest" />'
                )
    tfm = gateway_dir.name if gateway_dir.name.startswith("net") else "net10.0"
    csproj = f"""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>{xml_escape(tfm)}</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <AssemblyName>executioncontextaudit</AssemblyName>
    <InvariantGlobalization>true</InvariantGlobalization>
  </PropertyGroup>
  <ItemGroup>
{chr(10).join(refs)}
{chr(10).join(native_items)}
  </ItemGroup>
</Project>
"""
    project = work_dir / "executioncontextaudit.csproj"
    project.write_text(csproj, encoding="utf-8")
    (work_dir / "Program.cs").write_text(CSHARP_RUNNER.lstrip("\n"), encoding="utf-8")
    return project


def run_runner(pool, work_dir, gateway_dir, game_dll, verbose):
    project = write_temp_project(work_dir, gateway_dir, game_dll)
    env = dict(os.environ)
    env.setdefault("DOTNET_CLI_TELEMETRY_OPTOUT", "1")
    env.setdefault("DOTNET_NOLOGO", "1")
    build = subprocess.run(
        ["dotnet", "build", str(project), "-c", "Debug", "--nologo", "-v", "q", "-o", str(work_dir / "bin")],
        cwd=work_dir, env=env, capture_output=True, text=True,
    )
    if build.returncode != 0:
        die("temporary C# runner build failed:\n" + build.stdout + build.stderr)
    dll = work_dir / "bin" / "executioncontextaudit.dll"
    if not dll.exists():
        die(f"temporary runner output missing at {dll}")

    input_path = work_dir / "pool.json"
    output_path = work_dir / "raw-matrix.json"
    saves_dir = work_dir / "run"
    saves_dir.mkdir(parents=True, exist_ok=True)
    input_path.write_text(json.dumps({
        "effects": [{"effect": e["effect"], "id": e["id"]} for e in pool["effects"]],
        "supportEffects": pool["support_effects"],
    }), encoding="utf-8")

    run = subprocess.run(
        ["dotnet", str(dll), str(ROOT), str(input_path), str(output_path), str(saves_dir)],
        cwd=work_dir, env=env, capture_output=True, text=True,
    )
    if verbose:
        if run.stderr.strip():
            print(run.stderr, file=sys.stderr, end="" if run.stderr.endswith("\n") else "\n")
        if run.stdout.strip():
            print(run.stdout, end="" if run.stdout.endswith("\n") else "\n")
    if run.returncode != 0:
        die("temporary C# runner failed:\n" + run.stdout + run.stderr)
    if not output_path.exists():
        die("temporary C# runner produced no matrix output:\n" + run.stdout + run.stderr)
    try:
        return json.loads(output_path.read_text(encoding="utf-8"))
    except json.JSONDecodeError as error:
        die(f"temporary C# runner returned invalid JSON: {error}\n" + run.stderr)


def build_report(pool, raw):
    raw_effects = {row["effect"]: row for row in raw.get("effects", [])}
    if len(raw_effects) != len(pool["effects"]):
        die(f"runner returned {len(raw_effects)} effects, expected {len(pool['effects'])}")

    matrix = []
    for ef in pool["effects"]:
        raw_row = raw_effects.get(ef["effect"])
        if raw_row is None:
            die(f"runner omitted effect {ef['id']} ({ef['effect']})")
        contexts = {}
        for ctx in CONTEXTS:
            result = raw_row["contexts"][ctx]
            contexts[ctx] = {
                "state": result["state"],
                "data": bool(result["data"]),
                "executable": bool(result["executable"]),
                "refusal": result["refusal"],
                "weaponless_state": result.get("weaponless_state", result["state"]),
                "weaponless_data": bool(result.get("weaponless_data", result["data"])),
                "weaponless_executable": bool(result.get("weaponless_executable", result["executable"])),
                "weaponless_refusal": result.get("weaponless_refusal", result["refusal"]),
            }
        matrix.append({
            "id": ef["id"],
            "effect": ef["effect"],
            "variants": ef["variants"],
            "gem_rows": ef["gem_rows"],
            "contexts": contexts,
        })

    per_context = {}
    unexplained_gaps = []
    for ctx in CONTEXTS:
        counts = Counter(row["contexts"][ctx]["state"] for row in matrix)
        data_compatible = sum(1 for row in matrix if row["contexts"][ctx]["data"])
        refusal_reasons = Counter(
            row["contexts"][ctx]["refusal"]
            for row in matrix
            if row["contexts"][ctx]["state"] == "explicit_refusal"
            and row["contexts"][ctx]["refusal"]
        )
        weaponless_states = Counter(row["contexts"][ctx]["weaponless_state"] for row in matrix)
        per_context[ctx] = {
            "data_compatible": data_compatible,
            "executable": counts.get("executable", 0),
            "weaponless_executable": weaponless_states.get("executable", 0),
            "weaponless_explicit_refusal": weaponless_states.get("explicit_refusal", 0),
            "explicit_refusal": counts.get("explicit_refusal", 0),
            "unexplained_gap": counts.get("unexplained_gap", 0),
            "unexpected_executable": counts.get("unexpected_executable", 0),
            "weaponless_unexplained_gap": weaponless_states.get("unexplained_gap", 0),
            "not_applicable": counts.get("not_applicable", 0),
            "refusal_reasons": dict(sorted(refusal_reasons.items(), key=lambda kv: (-kv[1], kv[0]))),
        }
        for row in matrix:
            result = row["contexts"][ctx]
            for state, weaponless in ((result["state"], False), (result["weaponless_state"], True)):
                if state not in ("unexplained_gap", "unexpected_executable"):
                    continue
                unexplained_gaps.append({
                    "context": ctx,
                    "id": row["id"],
                    "effect": row["effect"],
                    "data": result["data"] if not weaponless else result["weaponless_data"],
                    "state": state,
                    "weaponless": weaponless,
                })

    trigger_raw = raw.get("trigger", {})
    raw_families = trigger_raw.get("families", {})
    if set(raw_families) != set(TRIGGER_FAMILIES):
        die(f"runner trigger families changed: got {sorted(raw_families)}, "
            f"expected {sorted(TRIGGER_FAMILIES)} (update TRIGGER_FAMILIES)")
    triggerable_effects = int(trigger_raw.get("triggerableEffects", 0))
    triggerable_spells = int(trigger_raw.get("triggerableSpells", 0))
    triggerable_attacks = int(trigger_raw.get("triggerableAttacks", 0))
    if triggerable_spells + triggerable_attacks != triggerable_effects:
        die(f"triggerable pool mismatch: {triggerable_spells} spells + {triggerable_attacks} attacks "
            f"!= {triggerable_effects} effects")
    trigger_gaps = []

    def summarize_trigger_case(label, info):
        results = []
        for result in info.get("results", []):
            item = {
                "id": result["id"],
                "effect": result["effect"],
                "is_attack": bool(result.get("is_attack", False)),
                "available": bool(result["available"]),
                "kind": result.get("kind"),
                "reason": result.get("reason"),
                "support_compatible": bool(result.get("supportCompatible")),
            }
            results.append(item)
            if not item["available"] and not item["reason"]:
                trigger_gaps.append({"family": label, "id": item["id"], "effect": item["effect"]})
        if len(results) != triggerable_effects:
            die(f"trigger case {label} evaluated {len(results)} effects, expected {triggerable_effects}")
        results.sort(key=lambda r: (r["id"], r["effect"]))
        reasons = Counter(r["reason"] for r in results if not r["available"] and r["reason"])
        spells = [r for r in results if not r["is_attack"]]
        attacks = [r for r in results if r["is_attack"]]
        return {
            "routed": sum(1 for r in results if r["available"]),
            "excluded": sum(1 for r in results if not r["available"] and r["reason"]),
            "gaps": sum(1 for r in results if not r["available"] and not r["reason"]),
            "spell_routed": sum(1 for r in spells if r["available"]),
            "spell_excluded": sum(1 for r in spells if not r["available"] and r["reason"]),
            "spell_gaps": sum(1 for r in spells if not r["available"] and not r["reason"]),
            "attack_routed": sum(1 for r in attacks if r["available"]),
            "attack_excluded": sum(1 for r in attacks if not r["available"] and r["reason"]),
            "attack_gaps": sum(1 for r in attacks if not r["available"] and not r["reason"]),
            "exclusion_reasons": dict(sorted(reasons.items(), key=lambda kv: (-kv[1], kv[0]))),
            "results": results,
        }

    families = {}
    for family in TRIGGER_FAMILIES:
        info = raw_families.get(family)
        if info is None:
            die(f"runner omitted trigger family {family}")
        families[family] = summarize_trigger_case(family, info)

    raw_item_cases = trigger_raw.get("itemGrantCases", {})
    expected_item_cases = {"worn_grant", "triggered_support"}
    if set(raw_item_cases) != expected_item_cases:
        die(f"runner ItemGrant cases changed: got {sorted(raw_item_cases)}, "
            f"expected {sorted(expected_item_cases)}")
    item_grant_cases = {"negative": families["ItemGrant"]}
    for name in ("worn_grant", "triggered_support"):
        item_grant_cases[name] = summarize_trigger_case(f"ItemGrant:{name}", raw_item_cases[name])

    errors = sorted(set(raw.get("errors", [])))
    return {
        "pool": {
            "active_variants": pool["active_variants"],
            "skill_gems_rows": pool["skill_gems_rows"],
            "active_granted_effects": pool["active_granted_effects"],
            "standard_support_variants": pool["standard_support_variants"],
            "standard_support_effects": pool["standard_support_effects"],
            "meta_support_effects": pool["meta_support_effects"],
            "support_effects_evaluated": pool["support_effects_evaluated"],
        },
        "context_order": CONTEXTS,
        "per_context": per_context,
        "unexplained_gaps": unexplained_gaps,
        "trigger_coverage": {
            "triggerable_effects": triggerable_effects,
            "triggerable_spells": triggerable_spells,
            "triggerable_attacks": triggerable_attacks,
            "families": families,
            "item_grant_cases": item_grant_cases,
        },
        "trigger_gaps": trigger_gaps,
        "errors": errors,
        "matrix": matrix,
    }


def write_json(path, payload):
    path = Path(path)
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(payload, indent=2, sort_keys=True) + "\n", encoding="utf-8")


def print_summary(report):
    pool = report["pool"]
    print(
        "Execution-context capability audit — "
        f"{pool['active_variants']} active variants / {pool['skill_gems_rows']} SkillGems rows / "
        f"{pool['active_granted_effects']} active GrantedEffects "
        f"({pool['standard_support_variants']} support variants / "
        f"{pool['standard_support_effects']} standard support effects + "
        f"{pool['meta_support_effects']} meta support effects = "
        f"{pool['support_effects_evaluated']} evaluated)"
    )
    header = (f"{'Context':<10} {'Data':>5} {'Exec':>5} {'Unarmed':>7} {'Refused':>8} {'Gap':>5} {'N/A':>5}")
    print(header)
    print("-" * len(header))
    for ctx in CONTEXTS:
        counts = report["per_context"][ctx]
        gaps = counts["unexplained_gap"] + counts["unexpected_executable"] + counts["weaponless_unexplained_gap"]
        print(
            f"{ctx:<10} {counts['data_compatible']:>5} {counts['executable']:>5} "
            f"{counts['weaponless_executable']:>7} "
            f"{counts['explicit_refusal']:>8} {gaps:>5} "
            f"{counts['not_applicable']:>5}"
        )

    print("\nExplicit refusal reasons:")
    for ctx in CONTEXTS:
        reasons = report["per_context"][ctx]["refusal_reasons"]
        if not reasons:
            continue
        print(f"  {ctx}:")
        for reason, count in reasons.items():
            print(f"    {count:>4}  {reason}")

    gaps = report["unexplained_gaps"]
    print(f"\nProfile contract gaps (unexplained gaps / unexpected executors): {len(gaps)}")
    by_context = {}
    for gap in gaps:
        label = f"{gap['id']} [{gap.get('state', 'unexplained_gap')}" + \
            (", weaponless" if gap.get("weaponless") else "") + "]"
        by_context.setdefault(gap["context"], []).append(label)
    for ctx in CONTEXTS:
        if ctx in by_context:
            ids = sorted(by_context[ctx])
            print(f"  {ctx} ({len(ids)}): {', '.join(ids)}")

    trigger = report["trigger_coverage"]
    print(
        f"\nTrigger-family coverage — standard Triggerable effects: {trigger['triggerable_effects']} "
        f"({trigger['triggerable_spells']} spells, {trigger['triggerable_attacks']} attacks)"
    )

    def print_case(prefix, info, indent="  "):
        print(
            f"{indent}{prefix}: {info['routed']} routed, {info['excluded']} excluded, {info['gaps']} gaps "
            f"[spells {info['spell_routed']}/{info['spell_excluded']}, "
            f"attacks {info['attack_routed']}/{info['attack_excluded']}]"
        )
        for reason, count in info["exclusion_reasons"].items():
            print(f"{indent}  {count:>4}  {reason}")

    for family in TRIGGER_FAMILIES:
        info = trigger["families"][family]
        print_case(family, info)
        if family == "Spell":
            for result in info["results"]:
                if not result["available"] and not result["is_attack"]:
                    print(f"    excluded: {result['id']} — {result['reason']}")

    print("\nItemGrant cases (standard Triggerable effects):")
    for case in ("negative", "worn_grant", "triggered_support"):
        print_case(case, trigger["item_grant_cases"][case])
    if report["trigger_gaps"]:
        print(f"\nTrigger gaps: {len(report['trigger_gaps'])}")
        for gap in report["trigger_gaps"]:
            print(f"  {gap['family']} {gap['id']}")

    if report["errors"]:
        print(f"\nErrors: {len(report['errors'])}")
        for error in report["errors"]:
            print(f"  {error}")


def main():
    parser = argparse.ArgumentParser(
        description="Execution-context capability audit over the standard active gem pool (LocalExile)."
    )
    parser.add_argument("--json", metavar="PATH", help="write the full audit report (summary, matrix, trigger coverage) JSON")
    parser.add_argument("--matrix-out", metavar="PATH", help="write the per-effect context matrix JSON")
    parser.add_argument("--configuration", default="Debug", help="build configuration of the Gateway assembly (default: Debug)")
    parser.add_argument("--allow-gaps", action="store_true",
                        help="exit 0 when unexplained gaps remain (default: fail)")
    parser.add_argument("--keep-temp", action="store_true", help="keep the temporary runner directory for diagnostics")
    parser.add_argument("--verbose", action="store_true", help="show temporary runner build/load logs")
    args = parser.parse_args()

    pool = load_standard_pool()
    gateway_dir, game_dll = find_built_assemblies(args.configuration)
    work_dir = Path(tempfile.mkdtemp(prefix="localexile-execution-context-audit-"))
    try:
        raw = run_runner(pool, work_dir, gateway_dir, game_dll, args.verbose)
        report = build_report(pool, raw)
    finally:
        if args.keep_temp:
            print(f"kept temporary runner directory: {work_dir}", file=sys.stderr)
        else:
            shutil.rmtree(work_dir, ignore_errors=True)

    print_summary(report)
    if args.json:
        write_json(args.json, report)
    if args.matrix_out:
        write_json(args.matrix_out, {
            "pool": report["pool"],
            "context_order": CONTEXTS,
            "effects": report["matrix"],
        })

    gap_failure = bool(report["unexplained_gaps"] or report["trigger_gaps"])
    if report["errors"]:
        return 1
    if gap_failure and not args.allow_gaps:
        print(
            f"\nResult: FAIL — {len(report['unexplained_gaps'])} unexplained context gap(s), "
            f"{len(report['trigger_gaps'])} trigger gap(s) (use --allow-gaps to exit 0)",
            file=sys.stderr,
        )
        return 1
    print("\nResult: OK")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
