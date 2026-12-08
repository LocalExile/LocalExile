public static partial class Game
{
    const int JusticarStaticStrike = 4729;

    sealed class MonsterStaticCharge
    {
        public int Generation;
    }

    static readonly RuleTable<SpawnedMonster, MonsterStaticCharge> MonsterStaticCharges = new();

    static void ArmMonsterStaticStrike(Player player, uint id, SpawnedMonster monster, MonsterAttack attack)
    {
        if (attack.Effect != JusticarStaticStrike || monster.Variety?.Row != 5209 || !monster.Hostile) return;

        var catalog = SkillsFor(player);
        var stats = GolemData.Skill(catalog, JusticarStaticStrike, monster.Level).Stats;
        int duration = stats.GetValueOrDefault(Stat.BaseSkillEffectDuration);
        if (duration <= 0) return;

        var charge = MonsterStaticCharges.GetOrCreateValue(monster);
        int generation = ++charge.Generation;
        var frames = player.Frames;
        var area = player.Area;
        double radius = SkillArea.Radius(25, key => stats.GetValueOrDefault(key), spell: false);
        var burst = attack with { Effect = null, CannotBeEvaded = true };
        InArea(player, a => a.Timers.After(a.Frame, AreaDelayFrames(duration / 1000d), _ =>
        {
            bool Current() => CurrentGameWork && charge.Generation == generation && monster.Hostile
                && !monster.Dead && monster.Life > 0 && ReferenceEquals(area.Monsters.GetValueOrDefault(id), monster);
            if (!Current()) return;
            foreach (var peer in frames.Players())
            {
                if (!ReferenceEquals(peer.Area, area) || peer.Closed || peer.LeavingArea) continue;
                ProjectilesFor(peer).Enqueue(() =>
                {
                    if (!Current() || !ReferenceEquals(peer.Area, area)) return Task.CompletedTask;
                    var center = monster.Walk.Position(AreaTime(peer));
                    return ArenaHazards.Hit(peer, id, monster, burst, point => Dist(center, point) <= radius, Current);
                });
            }
        }, source: CombatLifetime));
    }
}
