using static Game;
using static Program;

public static partial class MonsterSkills
{
    /// <summary>AtlasSpiderWeb (the Hybrid Widow): a web on the floor. "All spiders in these areas will gain phasing,
    /// attack faster and move faster" (wiki, Hybrid Widow, 2.4.1). The tables give the duration, the movement
    /// speed and
    /// the phasing, no attack speed. Assumed, as no table has them: the web lies where she casts, its radius is its
    /// art's, and "spiders" are the varieties the client tags spider.</summary>
    internal const int AtlasSpiderWebEffect = 6233;
    const string SpiderWebArt = "Metadata/Effects/Spells/ground_effects/spider_web/rig.ao";
    // Assumed: the web mesh the art draws (SpiderBoss/web/web.sm) spans 541 world units from its centre, 50 cells.
    internal const int SpiderWebRadius = 50;
    const double SpiderWebCheckSeconds = 0.25;

    static MonsterSkillUse SpiderWebUse(SkillCatalog skills, int effect, byte level)
    {
        var own = GolemData.Skill(skills, effect, level).Stats;
        return new(MonsterSkillShape.Self, BuffRows.GetValueOrDefault("aura_movement_speed_for_spiders"),
            own.GetValueOrDefault(Stat.BaseSkillEffectDuration) / 1000d, new Dictionary<uint, int>
            {
                [Stat.BaseMovementVelocityPlusPct] = own.GetValueOrDefault(Stat.MovementVelocityWhileSpiderPlusPct),
                [Stat.PhaseThroughObjects] = 1,
            });
    }

    internal static bool InSpiderWeb(MonsterCatalog.Variety? variety, (int X, int Y) web, (int X, int Y) at) =>
        variety is not null && MonsterModRolls.HasVarietyTag(variety.Row, "spider") && Dist(web, at) <= SpiderWebRadius;

    static async Task SpiderWeb(Player player, SpawnedMonster caster, uint casterId, MonsterSkillUse use,
        GameArea area, InstanceState instance)
    {
        // The module's rules may have been reloaded between the caller's await SendMonsterAction and here.
        if (!CurrentGameRules) return;
        // A web with no duration would spawn its art and then do nothing.
        if (use.Seconds <= 0) return;
        // The caller captured area and instance before its await SendMonsterAction; the first player may have
        // left in that time, so take a viewer still in this area (AreaViewer) and read its clock; with none,
        // return instead of placing the web at the caster's old coordinates.
        var viewer = AreaViewer(player, instance, area);
        if (viewer is null)
            return;
        var centre = caster.Walk.Position(AreaTime(viewer));
        double until = AreaTime(viewer) + use.Seconds;
        uint spawned = await SpawnMonsterEffectObject(viewer, instance, area, centre, SpiderWebArt, use.Seconds);
        // Nothing admitted (no viewer, or the rules retired mid-send): no web to run checks for.
        if (spawned == 0 || !CurrentGameRules) return;
        // Each spider in this web, with the tag of this web's buff on it: another web's buff stays when it
        // leaves this one.
        var inside = new Dictionary<uint, (SpawnedMonster Spider, ushort Tag)>();
        await Check();

        async Task Check()
        {
            // The module may have been reloaded between the spawn and this check: no buff, timer or lambda after it.
            if (!CurrentGameRules) return;
            var viewer = AreaViewer(player, instance, area);
            double now = viewer is null ? until : AreaTime(viewer);
            if (viewer is not null && now < until)
                foreach (var (id, spider) in area.MonstersNear(centre, SpiderWebRadius + 4))
                    if (!inside.ContainsKey(id) && spider.Hostile && !spider.Dead && spider.Life > 0 &&
                    !spider.EntranceGrace
                        && InSpiderWeb(spider.Variety, centre, spider.Walk.Position(now)))
                    {
                        inside[id] = (spider, ApplyBuff(viewer, id, spider, casterId,
                            use with { Seconds = until - now }, AtlasSpiderWebEffect));
                        LivingCollision.PublishPhasing(area, id, spider);
                    }
            foreach (var (id, (spider, tag)) in inside.ToArray())
                if (now >= until || spider.Dead || !InSpiderWeb(spider.Variety, centre, spider.Walk.Position(now)))
                {
                    inside.Remove(id);
                    LeaveSpiderWeb(area, id, spider, casterId, tag);
                }
            if (now < until) MonsterAreaAfter(viewer, area, SpiderWebCheckSeconds, Check);
        }
    }

    // The client's walker is told what the server's collision reads, so a monster that phases by itself keeps it.
    // The stat graph steps once a frame, so the phasing is published after the step that carries the buff, in the
    // gateway assembly (LivingCollision.PublishPhasing) so no module lambda is pinned by the unload path.

    static void LeaveSpiderWeb(GameArea area, uint id, SpawnedMonster spider, uint casterId, ushort tag)
    {
        if (spider.Dead) return;
        if (MonsterBuffs.TryGetValue(spider, out var buffs))
        {
            foreach (var entry in buffs.Active.FindAll(b => b.Effect == AtlasSpiderWebEffect &&
                    b.Caster == casterId && b.Buff == tag))
            {
                buffs.Active.Remove(entry);
                if (entry.Row > 0) area.Buffs.Clear(id, entry.Row, entry.Caster, tag: entry.Buff);
            }
            spider.BuffStats = buffs.Active.Count == 0 ? null : ActiveBuffStats(buffs);
        }
        LivingCollision.PublishPhasing(area, id, spider);
    }
}
