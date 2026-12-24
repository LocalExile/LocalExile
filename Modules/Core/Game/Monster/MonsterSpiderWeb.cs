using GameServer.Core.Protocol.Instance;
using static CampaignBossHelpers;
using static Game;
using static Program;

public static partial class MonsterSkills
{
    /// <summary>AtlasSpiderWeb (the Hybrid Widow): a web on the floor where she casts. "All spiders in these areas will
    /// gain phasing, attack faster and move faster" (wiki, Hybrid Widow, 2.4.1). The tables give the duration, the movement
    /// speed and the phasing, no attack speed.</summary>
    internal const int AtlasSpiderWebEffect = 6233;
    const string SpiderWebArt = "Metadata/Effects/Spells/ground_effects/spider_web/rig.ao";
    // The web mesh the art draws (SpiderBoss/web/web.sm) spans 541 world units from its centre: 50 cells.
    internal const int SpiderWebRadius = 50;
    const double SpiderWebCheckSeconds = 0.25;

    static MonsterSkillUse SpiderWebUse(SkillCatalog skills, int effect, byte level)
    {
        var own = GolemData.Skill(skills, effect, level).Stats;
        return new(MonsterSkillShape.Self, BuffRows.GetValueOrDefault("aura_movement_speed_for_spiders"),
            own.GetValueOrDefault(Stat.BaseSkillEffectDuration) / 1000d, new Dictionary<uint, int>
            {
                [Stat.BaseMovementVelocityPlusPct] = own.GetValueOrDefault(Stat.MovementVelocityWhileSpiderPlusPct),
            });
    }

    internal static bool InSpiderWeb(MonsterCatalog.Variety? variety, (int X, int Y) web, (int X, int Y) at) =>
        variety?.Id.StartsWith("Metadata/Monsters/Spiders/", StringComparison.Ordinal) == true
        && Dist(web, at) <= SpiderWebRadius;

    static async Task SpiderWeb(Player player, SpawnedMonster caster, uint casterId, MonsterSkillUse use)
    {
        var area = player.Area;
        var layout = player.Layout;
        var centre = caster.Walk.Position(AreaTime(player));
        double until = AreaTime(player) + use.Seconds;
        List<TimedEffect> art = [];
        await SpawnTimedEffect(player, art, centre, SpiderWebArt, until);
        var inside = new Dictionary<uint, SpawnedMonster>();
        await Check();

        async Task Check()
        {
            bool here = !player.Closed && !player.LeavingArea && ReferenceEquals(layout, player.Layout);
            double now = here ? AreaTime(player) : until;
            if (now >= until)
            {
                foreach (var (id, spider) in inside)
                    if (here) LeaveSpiderWeb(player, id, spider);
                inside.Clear();
                if (here) await ClearAllEffects(player, art);
                else
                    foreach (var fx in art) area.Delta.RemoveSharedObject(fx.Id, InstanceProtocol.RemoveObject(fx.Id));
                return;
            }
            foreach (var (id, spider) in area.MonstersNear(centre, SpiderWebRadius + 4))
                if (!inside.ContainsKey(id) && spider.Hostile && !spider.Dead && spider.Life > 0 && !spider.EntranceGrace
                    && InSpiderWeb(spider.Variety, centre, spider.Walk.Position(now)))
                {
                    inside[id] = spider;
                    ApplyBuff(player, id, spider, casterId, use with { Seconds = until - now }, AtlasSpiderWebEffect);
                    SetSpiderWebPhasing(player, id, spider, true);
                }
            foreach (var (id, spider) in inside.ToArray())
                if (spider.Dead || !InSpiderWeb(spider.Variety, centre, spider.Walk.Position(now)))
                {
                    inside.Remove(id);
                    LeaveSpiderWeb(player, id, spider);
                }
            MonsterAreaAfter(player, area, SpiderWebCheckSeconds, Check);
        }
    }

    static void SetSpiderWebPhasing(Player player, uint id, SpawnedMonster spider, bool phasing)
    {
        // A monster that phases by itself keeps it when it leaves the web.
        int value = phasing || spider.Effects[Stat.PhaseThroughObjects] > 0 ? 1 : 0;
        SetStats(player, id, [(Stat.VirtualPhaseThroughObjects, value), (Stat.PhaseThroughObjects, value)]);
    }

    static void LeaveSpiderWeb(Player player, uint id, SpawnedMonster spider)
    {
        if (spider.Dead) return;
        SetSpiderWebPhasing(player, id, spider, false);
        if (!MonsterBuffs.TryGetValue(spider, out var buffs)) return;
        foreach (var entry in buffs.Active.FindAll(b => b.Effect == AtlasSpiderWebEffect))
        {
            buffs.Active.Remove(entry);
            if (entry.Row > 0) player.Area.Buffs.Clear(id, entry.Row, entry.Caster, tag: entry.Buff);
        }
        spider.BuffStats = buffs.Active.Count == 0 ? null : ActiveBuffStats(buffs);
    }
}
