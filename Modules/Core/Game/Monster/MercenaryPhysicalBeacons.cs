public static partial class Game
{
    internal const int MercenaryPhysicalBeaconEffect = 4293;

    static async Task PlaceMercenaryPhysicalBeacons(Player player, uint id, SpawnedMonster monster, MonsterAttack attack,
        int action, (int X, int Y) aim)
    {
        var area = player.Area;
        var stats = GolemData.Skill(SkillsFor(player), MercenaryPhysicalBeaconEffect, monster.Level).Stats;
        int Get(uint key) => stats.GetValueOrDefault(key);
        int count = Get(Stat.NumberOfBeacons), spread = Get(Stat.BeaconPlacementRadius);
        int regen = Get(Stat.LifeRegenerationRatePerMinutePct);
        double fuse = SkillDurationModifiers.Seconds(Get(Stat.BaseSkillEffectDuration), key => monster.Effects[key], Get);
        double radius = attack.AreaRadius * monster.Effects.AreaScaleFactor;
        if (count <= 0 || spread <= 0 || regen <= 0 || fuse <= 0 || radius <= 0) return;

        var layout = player.Layout;
        List<(int X, int Y)> spots = [];
        var rng = AreaRng(player);
        for (int tryIndex = 0; spots.Count < count && tryIndex < count * 12; tryIndex++)
        {
            double angle = rng.NextDouble() * Math.Tau;
            double distance = tryIndex == 0 ? 0 : spread * Math.Sqrt(rng.NextDouble());
            var at = (X: aim.X + (int)Math.Round(Math.Cos(angle) * distance), Y: aim.Y + (int)Math.Round(Math.Sin(angle) * distance));
            if (Dist(aim, at) > spread || !layout.WalkableFor(at.X, at.Y, 0) || player.Barrier.Contains(at)
                || spots.Contains(at))
                continue;
            spots.Add(at);
        }

        var strike = new MonsterDelayedStrike(fuse,
            "Metadata/Effects/Spells/monsters_effects/storm_call/stormcall_idle.ao",
            "Metadata/Effects/Spells/monsters_effects/storm_call/stormcall_impact.ao",
            IzaroChronos.ExplodeSeconds, StrikesTogether: false);
        var ground = new MonsterGroundSpec("Consecration", 0,
            new Dictionary<uint, int> { [Stat.LifeRegenerationRatePerMinutePct] = regen },
            ConsecratedGroundRadius, ConsecratedGroundDuration);
        foreach (var at in spots)
            await PlaceMonsterMarker(player, id, monster, attack with { AreaRadius = radius, Ground = ground }, strike, at, action);
    }
}
