using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Modules.Mercenary;

/// <summary>
/// Actor skill records of a mercenary. Retail puts every rolled skill at its own fixed slot
/// (<c>0x8080 + index * 0x400</c>), keeps the variety's leave skill at <c>0x4000</c>/0x4ff0, sends no support
/// references (<c>nsup = 0</c>) and bakes each skill's supports into its inline stats. Wild mercenaries use the
/// encounter GrantedEffect, allied ones the normal GrantedEffect.
/// <para>3.30 added an <c>0x0292</c> SkillTags message (on the opcode 3.29 uses for <c>0x0285</c> CallFunction);
/// 3.29 has no tag packet and derives a skill's ActiveSkillTypes from the granted effect carried here, so none is sent.</para>
/// </summary>
public static class MercenaryActorSkills
{
    /// <summary>First rolled skill slot; slot <c>i</c> is <c>0x8080 + i * 0x400</c> (0x8080..0x9480 for six skills).</summary>
    public const ushort FirstRolledSkillId = 0x8080, RolledSkillStride = 0x400;

    public static ushort RolledSkillId(int index) => (ushort)(FirstRolledSkillId + index * RolledSkillStride);

    /// <summary>The GrantedEffects row a rolled skill uses on the wire: encounter variant for wild mercenaries, the
    /// normal variant for allied ones.</summary>
    public static int EffectOf(MercenaryTables.SkillRow skill, bool encounter) =>
        encounter && skill.EncounterGrantedEffect >= 0 ? skill.EncounterGrantedEffect : skill.GrantedEffect;

    /// <summary>Gives kit entries the same skill ids as the rolled actor skill records so AI action packets name a skill
    /// the client actually has. Entries not tied to a rolled skill (a fallback attack) keep their kit id.</summary>
    public static IReadOnlyList<MonsterKitSkill> RemapKit(IReadOnlyList<MonsterKitSkill> kit,
        IReadOnlyList<MercenaryTables.RolledSkill> rolled, bool encounter)
    {
        if (kit.Count == 0 || rolled.Count == 0) return kit;
        var slots = new Dictionary<int, ushort>();
        for (int i = 0; i < rolled.Count; i++)
        {
            if (MercenaryTables.SkillOf(rolled[i].SkillRow) is not { } row) continue;
            int effect = EffectOf(row, encounter);
            if (effect >= 0) slots.TryAdd(effect, RolledSkillId(i));
        }
        if (slots.Count == 0) return kit;
        return [.. kit.Select(entry => slots.TryGetValue(entry.Effect, out ushort id)
            ? entry with { Attack = entry.Attack with { SkillId = id } } : entry)];
    }

    /// <summary>Builds the rolled skill records (and any extra kit-only fallback) with their inline effect, action and
    /// support stats. Child combo skills are appended when the kit has combo parents.</summary>
    public static IReadOnlyList<GrantedSkill> Build(Player player, MonsterCatalog.Variety variety, byte level,
        IReadOnlyList<MercenaryTables.RolledSkill> rolled, bool encounter,
        IReadOnlyList<MonsterKitSkill>? kit = null, MonsterModEffects? effects = null)
    {
        var catalog = SkillsFor(player);
        var byEffect = new Dictionary<int, MonsterKitSkill>();
        if (kit is not null)
            foreach (var entry in kit)
                if (entry.Effect >= 0) byEffect.TryAdd(entry.Effect, entry);

        List<GrantedSkill> skills = [];
        HashSet<int> used = [];
        for (int i = 0; i < rolled.Count; i++)
        {
            var folded = rolled[i];
            if (MercenaryTables.SkillOf(folded.SkillRow) is not { } row) continue;
            int effect = EffectOf(row, encounter);
            if (effect < 0) continue;
            int effectLevel = catalog.MaxLevelAt(effect, level);
            byEffect.TryGetValue(effect, out var kitEntry);
            var attack = kitEntry?.Attack ?? MinimalAttack(catalog, effect, effectLevel, RolledSkillId(i));
            var stats = BuildStats(player, catalog, effect, effectLevel, attack, effects, folded);
            if (catalog.FindByRow(RolledSkillId(i), effect, effectLevel, stats) is { } granted)
            {
                skills.Add(granted);
                used.Add(effect);
            }
        }

        // A kit-only fallback (MeleeAtAnimationSpeed) or special entry has no rolled slot: keep its kit id and give it
        // an actor record too, otherwise the client cannot play the action the server orders.
        if (kit is not null)
            foreach (var entry in kit)
            {
                if (entry.Effect < 0 || !used.Add(entry.Effect)) continue;
                int effectLevel = catalog.MaxLevelAt(entry.Effect, level);
                var stats = BuildStats(player, catalog, entry.Effect, effectLevel, entry.Attack, effects, null);
                if (catalog.FindByRow(entry.Attack.SkillId, entry.Effect, effectLevel, stats) is { } granted)
                    skills.Add(granted);
            }

        skills.Sort(static (a, b) => a.Id.CompareTo(b.Id));
        if (kit is { Count: > 0 })
            skills = [.. MonsterCombos.WithChildSkills(player, variety, level, kit, skills, effects).OrderBy(s => s.Id)];
        return skills;
    }

    static MonsterAttack MinimalAttack(SkillCatalog catalog, int effect, int effectLevel, ushort skillId)
    {
        int castMs = catalog.CastTimeMs(effect);
        return new MonsterAttack(skillId, castMs > 0 ? castMs / 1000.0 : 1.0, 0, DamagePacket.Empty)
        {
            Effect = effect, Spell = catalog.IsSpell(effect), Stationary = true,
        };
    }

    static IReadOnlyList<(uint Key, int Value)> BuildStats(Player player, SkillCatalog catalog, int effect, int effectLevel,
        MonsterAttack attack, MonsterModEffects? effects, MercenaryTables.RolledSkill? rolled)
    {
        var stats = new Dictionary<uint, int>();
        foreach (var (key, value) in catalog.EffectStats(effect, effectLevel)) stats[key] = value;
        foreach (var (key, value) in MonsterActionSkillStats(player, effect, effectLevel, attack, effects))
            stats[key] = value;
        if (rolled is not null)
            foreach (var (key, value) in MercenaryTables.SupportStatsOf([rolled]))
                stats[key] = stats.GetValueOrDefault(key) + value;
        return [.. stats.OrderBy(static p => p.Key).Select(static p => (p.Key, p.Value))];
    }
}
