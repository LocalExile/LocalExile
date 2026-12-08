public static partial class Game
{
    public const int PikerivetMinerBeacon = 5227;
    const string MinerBeaconMarker = "Metadata/Effects/Spells/monsters_effects/act4/miner/upheaval/aoe.ao";
    const string MinerBeaconImpact = "Metadata/Effects/Spells/monsters_effects/act4/miner/upheaval/rockodokos.ao";

    static async Task DeployPikerivetBeacons(Player player, uint id, SpawnedMonster miner, MonsterAttack attack,
        int action, (int X, int Y) aim)
    {
        var native = GolemData.Skill(SkillsFor(player), PikerivetMinerBeacon, miner.Level).Stats;
        int Get(uint stat) => native.GetValueOrDefault(stat);
        int count = Get(Stat.NumberOfBeacons);
        int placementRadius = Get(Stat.BeaconPlacementRadius);
        double lifetime = Get(Stat.BaseSkillEffectDuration) / 1000d;
        if (count <= 0 || placementRadius <= 0 || lifetime <= 0) return;

        double radius = SkillArea.Radius(18, Get, spell: true) * miner.Effects.AreaScaleFactor;
        var payload = attack with { AreaRadius = radius };
        var marker = new MonsterDelayedStrike(lifetime, MinerBeaconMarker, MinerBeaconImpact, .8, false);
        var random = AreaRng(player);
        var spots = new List<(int X, int Y)>(count);
        bool avoidUnwalkable = Get(Stat.FirestormAvoidUnwalkableTerrain) != 0;
        for (int attempt = 0; attempt < count * 32 && spots.Count < count; attempt++)
        {
            double angle = random.NextDouble() * Math.Tau;
            double distance = attempt == 0 ? 0 : placementRadius * Math.Sqrt(random.NextDouble());
            var at = (X: aim.X + (int)Math.Round(Math.Cos(angle) * distance),
                Y: aim.Y + (int)Math.Round(Math.Sin(angle) * distance));
            if (Dist(aim, at) > placementRadius || player.Barrier.Contains(at)
                || (avoidUnwalkable && !player.Layout.WalkableFor(at.X, at.Y, 0))
                || spots.Any(placed => Dist(placed, at) < 4))
                continue;
            spots.Add(at);
        }

        foreach (var at in spots)
        {
            if (!MonsterActionCurrent(player, id, miner, action)) break;
            await PlaceMonsterMarker(player, id, miner, payload, marker, at);
        }
    }
}
