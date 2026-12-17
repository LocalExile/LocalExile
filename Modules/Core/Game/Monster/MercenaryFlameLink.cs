using GameServer.Core;
using GameServer.Core.World;
using static Game;

public static partial class MonsterSkills
{
    internal const int MercenaryFlameLink = 12136;
    const string FlameLinkDamageSource = "mercenary Flame Link";
    static readonly RuleTable<GameArea, List<HostileFlameLink>> HostileFlameLinks = new();
    static readonly (ushort Source, ushort Target) FlameLinkRows = LinkSkills.Buffs["FlameLink"];

    sealed record HostileFlameLink(Player Viewer, InstanceState Instance, uint SourceId, SpawnedMonster Source,
        uint TargetId, SpawnedMonster Target, double Until, ushort Tag)
    {
        public double? AwaySince;
        public double End => Math.Min(Until, AwaySince + LinkSkills.BreakSeconds ?? double.PositiveInfinity);
    }

    static bool CanReceiveFlameLink(Player player, uint casterId, SpawnedMonster caster, uint allyId,
        SpawnedMonster ally, double now)
    {
        if (ReferenceEquals(ally, caster) || !caster.Hostile || !ally.Hostile
            || caster.TemporaryAllyUntil > now || ally.TemporaryAllyUntil > now
            || ally.Dead || ally.Life == 0 || ally.EntranceGrace || ally.WorldHidden
            || ally.Invulnerable || ally.Effects[Stat.BaseCannotBeDamaged] != 0 || ally.Attack is { Proxy: true }
            || !caster.CanFight(player) || !ally.CanFight(player)
            || !MercenaryAllyInParty(caster, casterId, ally, allyId))
            return false;
        return InFlameLinkReach(player, caster, ally, now);
    }

    static bool InFlameLinkReach(Player player, SpawnedMonster caster, SpawnedMonster target, double now)
    {
        var from = caster.Walk.Position(now);
        var to = target.Walk.Position(now);
        return Dist(from, to) <= LinkSkills.Range(caster.Effects[Stat.LinkSkillRangePlusPct])
            && MinionHasClearShot(player, from, to, targetRadius: 0);
    }

    static bool HasFlameLink(Player player, SpawnedMonster monster, double now, bool outgoing) =>
        HostileFlameLinks.TryGetValue(player.Area, out var links)
        && links.Any(link => now < link.End && ReferenceEquals(outgoing ? link.Source : link.Target, monster));

    static void StartHostileFlameLink(Player player, uint id, SpawnedMonster caster, uint targetId, SpawnedMonster target,
        MonsterAttack attack, MonsterSkillUse use)
    {
        double now = AreaTime(player);
        int baseMs = use.Stats.GetValueOrDefault(Stat.BaseSkillEffectDuration,
            (int)Math.Round(use.Seconds * 1000));
        double duration = SkillDurationModifiers.Seconds(baseMs, key => caster.Effects[key], use.Stats.GetValueOrDefault);
        if (duration <= 0 || !MonsterPresent(player, targetId, target)
            || !CanReceiveFlameLink(player, id, caster, targetId, target, now)
            || HasFlameLink(player, caster, now, outgoing: true) || HasFlameLink(player, target, now, outgoing: false))
            return;
        var links = HostileFlameLinks.GetOrCreateValue(player.Area);
        foreach (var old in links.Where(link => link.End <= now).ToArray())
            EndHostileFlameLink(player.Area, links, old);
        long effect = Math.Max(0, 100L + caster.Effects[Stat.LinkSkillBuffEffectPlusPct]
            + target.Effects[Stat.LinkBuffEffectOnSelfPlusPct]);
        long fromLife = (long)caster.MaxLife
            * use.Stats.GetValueOrDefault(Stat.FlameLinkAddedFireDamageFromLifePct, 5) / 100;
        int minimum = ActorScale.Saturate((fromLife + use.Stats.GetValueOrDefault(Stat.FlameLinkMinimumFireDamage)) * effect / 100);
        int maximum = ActorScale.Saturate((fromLife + use.Stats.GetValueOrDefault(Stat.FlameLinkMaximumFireDamage)) * effect / 100);
        int ignite = ActorScale.Saturate(use.Stats.GetValueOrDefault(Stat.FlameLinkGrantsChanceToIgnitePct) * effect / 100);
        target.SetTemporaryStats(FlameLinkDamageSource, new Dictionary<uint, int>
        {
            [Stat.GlobalMinimumAddedFireDamage] = minimum,
            [Stat.GlobalMaximumAddedFireDamage] = maximum,
            [Stat.BaseChanceToIgnitePct] = ignite,
        });
        ushort tag = player.NextBuff++;
        uint countdown = Buff.Seconds(duration);
        player.Area.Buffs.Set(id, new(FlameLinkRows.Source, id, attack.SkillId, U68: countdown, Tag: tag));
        player.Area.Buffs.Set(targetId, new(FlameLinkRows.Target, id, attack.SkillId,
            Values: [(uint)Math.Max(0, minimum), (uint)Math.Max(0, maximum), 0], U68: countdown, Tag: tag));
        links.Add(new(player, player.Instance, id, caster, targetId, target, now + duration, tag));
    }

    static void EndHostileFlameLink(GameArea area, List<HostileFlameLink> links, HostileFlameLink link)
    {
        links.Remove(link);
        link.Target.RemoveTemporaryStats(FlameLinkDamageSource);
        area.Buffs.Clear(link.SourceId, FlameLinkRows.Source, link.SourceId, tag: link.Tag);
        area.Buffs.Clear(link.TargetId, FlameLinkRows.Target, link.SourceId, tag: link.Tag);
    }

    internal static void TickHostileFlameLinks(Player player)
    {
        if (!IsMonsterRunner(player)) return;
        var area = player.Area;
        if (!HostileFlameLinks.TryGetValue(area, out var links) || links.Count == 0) return;
        using var mutation = ProjectileMutation(player, advance: false);
        double now = AreaTime(player);
        for (int i = links.Count - 1; i >= 0; i--)
        {
            var link = links[i];
            var viewer = AreaViewer(link.Viewer, link.Instance, area);
            if (viewer is null || now >= link.End || !MonsterPresent(player, link.SourceId, link.Source)
                || !MonsterPresent(player, link.TargetId, link.Target) || link.Source.Life == 0 || link.Target.Life == 0
                || !link.Source.Hostile || !link.Target.Hostile || link.Source.TemporaryAllyUntil > now
                || link.Target.TemporaryAllyUntil > now)
                EndHostileFlameLink(area, links, link);
            else
                link.AwaySince = InFlameLinkReach(viewer, link.Source, link.Target, now) ? null : link.AwaySince ?? now;
        }
    }

    internal static void RemoveHostileFlameLinksOnUnload()
    {
        foreach (var (area, links) in HostileFlameLinks)
        {
            void Remove(GameArea world)
            {
                foreach (var link in links.ToArray()) EndHostileFlameLink(world, links, link);
            }
            if (area.Driven && !area.Owned) area.Defer(Remove);
            else Remove(area);
        }
        HostileFlameLinks.Clear();
    }

    internal static (Player Player, uint Id, SpawnedMonster Source)? CloseHostileFlameLinksOnDeath(GameArea area, SpawnedMonster dead)
    {
        if (!HostileFlameLinks.TryGetValue(area, out var links)) return null;
        (Player, uint, SpawnedMonster)? death = null;
        for (int i = links.Count - 1; i >= 0; i--)
        {
            var link = links[i];
            if (!ReferenceEquals(dead, link.Source) && !ReferenceEquals(dead, link.Target)) continue;
            EndHostileFlameLink(area, links, link);
            if (ReferenceEquals(dead, link.Target) && link.Source is { Dead: false, Life: > 0 }
                && ReferenceEquals(area.Monsters.GetValueOrDefault(link.SourceId), link.Source)
                && AreaViewer(link.Viewer, link.Instance, area) is { } viewer
                && AreaTime(viewer) < link.End)
                death = (viewer, link.SourceId, link.Source);
        }
        return death;
    }
}

public static partial class Game
{
    static void KillHostileFlameLinkCasterLocked(GameArea area, SpawnedMonster dead)
    {
        if (MonsterSkills.CloseHostileFlameLinksOnDeath(area, dead) is not { } link) return;
        double now = AreaTime(link.Player);
        uint before = link.Source.Life;
        link.Source.Life = 0;
        link.Source.Dead = true;
        link.Source.Aggro = false;
        link.Source.ActionGeneration++;
        link.Source.LastHitBy = null;
        CleanupDeadMonsterLocked(area, link.Id, link.Source);
        CommitAcceptedHitLocked(link.Player, link.Id, link.Source, new(0, false), ActorScale.Saturate((long)before), now,
            "Flame Link", playerKill: false, stun: new(0));
    }
}
