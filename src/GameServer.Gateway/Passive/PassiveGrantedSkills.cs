using System.Net.Sockets;
using System.Text.Json;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;
using GameServer.Core;

/// <summary>
/// Skills that allocated passives grant or trigger (Agents/docs/protocol/11-skills.md §10f): "Grants Level 30
/// Determination Skill", "Trigger level 20 Summon Spirit of Kahuturoa Skill when ...", Abberath's Fury on each footstep.
/// PassiveSkills.dat GrantedEffectsPerLevel by PassiveSkillGraphId, GrantedEffectsPerLevelHardmode in Ruthless. The row
/// fixes the skill and its level. A passive-granted skill is not a gem: it has no supports, no quality, no gem-level
/// bonuses and no requirements. Ordinary and ascendancy nodes both count. Only skills with an executor act: granted
/// self auras (Program.GrantedSkillsOf), Summon Elemental Relic (Program.RelicTriggerOf), the Spirit chieftains
/// (Program.TriggeredGrantsLocked) and the footstep skill <c>RepeatingShockwave</c> (Abberath's Fury, Polytheist's Devout
/// of Abberath at level 20: a spell triggered by each of the player's footsteps while running, Program.WakeFootsteps).
/// Game data: the PassiveSkills client table, read when the catalog is made.
/// </summary>
public sealed class PassiveGrantedSkills
{
    readonly SkillCatalog skills;
    readonly string folder;
    readonly bool ruthless;

    public PassiveGrantedSkills(SkillCatalog skills, string folder = "data", bool ruthless = false)
    {
        this.skills = skills;
        this.folder = folder;
        this.ruthless = ruthless;
        _grants = Load(skills, folder, ruthless);
    }

    /// <summary>One granted skill: the node, its GrantedEffectsPerLevel row, the row's GrantedEffects row (and Id) and
    /// level.</summary>
    public readonly record struct Grant(ushort Node, int EffectsPerLevelRow, int Effect, string EffectId, int Level)
    {
        /// <summary>The host GemSkillIds keys the skill by (socket 0), so its skill id stays stable like a socketed
        /// gem's.</summary>
        public uint Host => HostBase | Node;
    }

    /// <summary>Synthetic hosts: item ids count up from 1 and never reach this range.</summary>
    public const uint HostBase = 0xFFFF0000;

    readonly Dictionary<ushort, Grant> _grants;

    /// <summary>The skills these nodes grant, in node order, each node once.</summary>
    public IReadOnlyList<Grant> For(IEnumerable<ushort> nodes) =>
        [.. nodes.Distinct().Where(_grants.ContainsKey).Select(n => _grants[n])];

    static Dictionary<ushort, Grant> Load(SkillCatalog skills, string folder, bool ruthless)
    {
        var grants = new Dictionary<ushort, Grant>();
        if (!ClientTables.Has("PassiveSkills")) return grants;
        foreach (var r in ClientTables.Table("PassiveSkills"))
        {
            int graphId = r.Int("PassiveSkillGraphId");
            // Ruthless uses its own column (Determination's points at DeterminationHardMode), as its gems use their
            // HardMode effects; HasHardmodeAlternate only marks the stat columns.
            if (graphId is <= 0 or > ushort.MaxValue
                || r.IntOrNull(ruthless ? "GrantedEffectsPerLevelHardmode" : "GrantedEffectsPerLevel") is not int v
                || skills.EffectsPerLevel(v) is not { } level
                || skills.EffectId(level.Effect) is not { } effectId) continue;
            grants.TryAdd((ushort)graphId, new((ushort)graphId, v, level.Effect, effectId, level.Level));
        }
        return grants;
    }

    /// <summary>A skill each footstep triggers (its trigger has a runtime: Program.WakeFootsteps).</summary>
    public static bool IsFootstepSkill(string effectId) => effectId == "RepeatingShockwave";

    /// <summary>Counts footsteps with the fallback run animation.</summary>
    public static int Footsteps(double from, double to) => Footsteps(from, to, null);

    // The fallback is the Templar's run animation (Art/Models/CHARACTERS/Templar/rig.amd, all 18 run_* clips): an
    // 800 ms loop with footstepright at 233 ms and footstepleft at 633 ms. It stands for every class, because only the
    // Templar has a passive that grants a footstep skill (the other rigs have 800-833 ms loops with other offsets);
    // read the class rig's run_* footstep events (F:/LocalExile-RE-Database/scripts/re/anim_contacts.py) when another
    // class gets one.

    /// <summary>The footsteps the run animation passes from <paramref name="from"/> to <paramref name="to"/> (its own clock:
    /// seconds since the run began at the animation's base rate): every footstep event in (from, to].</summary>
    public static int Footsteps(double from, double to, AnimationClip? run)
    {
        if (to <= from) return 0;
        // The Templar's 800 ms run is the fallback for an unavailable rig.
        if (run is not { Length: > 0, Events: { } events }) return CountAt(.233, .8) + CountAt(.633, .8);
        double period = run.Value.Length / 1000d;
        int steps = 0;
        Add("footstepleft");
        Add("footstepright");
        return steps;

        void Add(string name)
        {
            if (!events.TryGetValue(name, out var times)) return;
            for (int i = 0; i < times.Count; i++) steps += CountAt(times[i] / 1000d, period);
        }
        int CountAt(double at, double cycle) =>
            (int)(Math.Floor((to - at) / cycle) - Math.Floor((from - at) / cycle));
    }

    /// <summary>
    /// Abberath's Fury's base radius in cells. Its stats have no <c>active_skill_base_area_of_effect_radius</c>, and
    /// neither PoB nor poedb give one: the real radius is the game server's own. This is its explosion art's:
    /// MiscAnimated AbberathsHoovesImpact's mesh (Art/Microtransactions/Aura/Uniques/Disjunction/disjunction.sm, BoundingBox
    /// ±73.553 world units, 6.8 cells at 250/23 units per cell). Unverified against the real game.
    /// </summary>
    public const int FootstepExplosionRadius = 7;

    /// <summary>The explosion art: SkillArtVariations <c>repeating_shockwave</c>'s default (MiscAnimated 1173
    /// AbberathsHoovesImpact), which is not scaled to an area (MiscAnimated <c>__col4</c> 0).</summary>
    public const string ExplosionArtVariation = "repeating_shockwave";

    /// <summary>How long the explosion art plays: its one clip (disjunction.amd "animate", once, 666 ms).</summary>
    public const int ExplosionArtMs = 700;
}
