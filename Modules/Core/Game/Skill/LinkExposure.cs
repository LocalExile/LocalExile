public static partial class Game
{
    // Use the same nearby range as the existing exposure auras.
    const int LinkExposureRadius = 30;

    sealed class LinkExposureTargets(GameArea area)
    {
        public readonly GameArea Area = area;
        public HashSet<(uint Id, SpawnedMonster Monster)> Active = [];
        public HashSet<(uint Id, SpawnedMonster Monster)> Next = [];
    }

    static readonly RuleTable<Player, LinkExposureTargets> LinkExposureByCaster = new();

    static void RefreshLinkExposureLocked(Player player, IReadOnlyDictionary<uint, int> stats, double now)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0 || player.Links.Count == 0
            || stats.GetValueOrDefault(Stat.EnemiesNearLinkSkillTargetHaveExposure) == 0)
        {
            ClearLinkExposureLocked(player, now);
            return;
        }

        var area = player.Area;
        if (LinkExposureByCaster.TryGetValue(player, out var previous) && previous.Area != area)
            ClearLinkExposureLocked(player, now);
        var targets = LinkExposureByCaster.GetValue(player, _ => new(area));
        foreach (var link in player.Links.All)
        {
            if (now >= LinkEndAt(link) || !LinkTargetAliveLocked(player, link)
                || LinkTargetPosition(player, link, now) is not { } endpoint) continue;
            foreach (var (id, monster) in area.MonstersNear(endpoint, LinkExposureRadius))
                if (monster is { Hostile: true, Dead: false, Life: > 0, WorldHidden: false }
                    && monster.Effects[Stat.ImmuneToExposure] == 0
                    && Dist(endpoint, monster.Walk.Position(now)) <= LinkExposureRadius)
                    targets.Next.Add((id, monster));
        }

        foreach (var (id, monster) in targets.Active)
            if (!targets.Next.Contains((id, monster))) UpdateLinkExposure(area, id, monster, player.Id, null, now);
        foreach (var (id, monster) in targets.Next)
            UpdateLinkExposure(area, id, monster, player.Id, stats, now);
        (targets.Active, targets.Next) = (targets.Next, targets.Active);
        targets.Next.Clear();
    }

    static void ClearLinkExposureLocked(Player player, double now)
    {
        if (!LinkExposureByCaster.TryGetValue(player, out var targets)) return;
        foreach (var (id, monster) in targets.Active)
            UpdateLinkExposure(targets.Area, id, monster, player.Id, null, now);
        LinkExposureByCaster.Remove(player);
    }

    static void UpdateLinkExposure(GameArea area, uint id, SpawnedMonster monster, uint caster,
        IReadOnlyDictionary<uint, int>? stats, double now)
    {
        bool present = area.Monsters.TryGetValue(id, out var current) && ReferenceEquals(monster, current);
        for (int index = 0; index < ExposureTypes.Length; index++)
        {
            int value = stats is null ? 0 : InflictedExposure(stats.GetValueOrDefault, ExposureTypes[index], DefaultExposure);
            if (SetNearbyExposure(monster, index, caster, value, out _, linked: true) && present)
                PresentElementExposureLocked(area, id, monster, index, now);
        }
    }
}
