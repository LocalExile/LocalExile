using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Program;

public static partial class Game
{
    internal const int DarkSeawitchMineEffect = 2814;
    static readonly IReadOnlyDictionary<uint, int> SmokeBlind = new Dictionary<uint, int> { [Stat.YouAreBlind] = 1 };

    internal static bool IsDarkSeawitchMine(MonsterCatalog.Variety? variety, int? effect) =>
        effect == DarkSeawitchMineEffect && variety?.Row == 2809;

    internal static MonsterSkillUse DarkSeawitchMineUse(SkillCatalog catalog, byte level)
    {
        var stats = GolemData.Skill(catalog, DarkSeawitchMineEffect, level).Stats;
        var ordinary = GolemData.Skill(catalog, 2803, 1).Stats;
        return new(MonsterSkillShape.Mine, 233, ordinary.GetValueOrDefault(Stat.BaseSkillEffectDuration) / 1000d, stats,
            Radius: DarkSeawitchSmokeRadius(stats), Reach: ordinary.GetValueOrDefault(Stat.BaseSecondarySkillEffectDuration) / 1000d);
    }

    internal static double DarkSeawitchSmokeRadius(IReadOnlyDictionary<uint, int> stats) =>
        SmokeMineCloudRadius * Math.Max(0, 1 + stats.GetValueOrDefault(Stat.ActiveSkillAreaOfEffectRadiusPlusPctFinal) / 100d);

    internal static async Task<bool> DetonateDarkSeawitchMine(Player player, uint boss, SpawnedMonster source,
        int action, MonsterAttack attack, MonsterSkillUse use, (int X, int Y) aim)
    {
        var catalog = SkillsFor(player);
        int Get(uint key) => use.Stats.GetValueOrDefault(key);
        if (catalog.FindByRow(0x4000, DarkSeawitchMineEffect, catalog.MaxLevelAt(DarkSeawitchMineEffect, source.Level), [])
            is not { } skill) return false;

        var instance = player.Instance;
        uint mine = 0;
        double armed = 0;
        double flight = PlacedFlightSeconds(true, Get);
        (int X, int Y) from = default, at = default;
        var proxy = skill with { Parent = (boss, attack.SkillId) };
        await SendWorldBatch(player, [], admission =>
        {
            if (!MonsterActionCurrent(player, boss, source, action)) return null;
            double now = AreaTime(player);
            from = source.Walk.Position(now);
            at = CampaignBossHelpers.WalkableNear(player, aim);
            if (at == from || !CanBlink(player, source, from, at)) return null;
            mine = player.TakeObjectId();
            armed = now + Math.Max(flight, PlacedArmSeconds);
            source.BusyUntil = Math.Max(source.BusyUntil, armed + player.LockstepActionTail);
            var bytes = new WorldRecordBuilder(player, admission);
            bytes.Create(mine, InstanceEntities.CreateObject(mine, InstanceEntities.ObjectTypeHash(PlacedObjectPath(true, Get)),
                new TrapMineObject(from.X, from.Y, true, [proxy], PlacedObjectStats(true, flight), Team: 1).Blob()));
            bytes.Presentation(mine, InstanceProtocol.EnterWakeZone(mine));
            if (!player.Connection.LockstepClient)
                foreach (var record in PlacedThrowRecords(player, mine, from, at, flight)) bytes.Presentation(mine, record);
            return bytes.Build();
        });
        if (mine == 0) return false;

        try
        {
            if (player.Connection.LockstepClient)
                await SendWorldRecords(player, mine, () => MonsterActionCurrent(player, boss, source, action)
                    ? [.. PlacedThrowRecords(player, mine, from, at, Math.Max(0, armed - AreaTime(player)))] : null,
                    "Tormented Temptress throws Smoke Mine after birth");
            if (!await WaitMonsterActionTime(player, boss, source, action, armed)) return false;

            bool detonated = false;
            bool moved = false;
            await SendWorldBatch(player, [], admission =>
            {
                if (!MonsterActionCurrent(player, boss, source, action)) return null;
                double now = AreaTime(player);
                from = source.Walk.Position(now);
                var bytes = new WorldRecordBuilder(player, admission);
                PlacedLandRecords(mine, at, bytes);
                bytes.World(mine, InstanceProtocol.ActionStarted(mine, at.X, at.Y, from.X, from.Y,
                    0x4000, 0xffff, player.MonsterOrderFlags));
                if (moved = CanBlink(player, source, from, at))
                {
                    source.Walk.Teleport(at.X, at.Y, now);
                    bytes.World(boss, InstanceProtocol.Teleport(boss, at.X, at.Y));
                }
                detonated = true;
                return bytes.Build();
            });
            if (!detonated) return false;
            if (GroundKindOf("Smoke", 5) is { } smoke && ReferenceEquals(player.Instance, instance))
            {
                double radius = use.Radius * source.Effects.AreaScaleFactor;
                await PlaceHostileGround(player, boss, smoke, SmokeBlind, from, radius, use.Reach);
                if (at != from && ReferenceEquals(player.Instance, instance))
                    await PlaceHostileGround(player, boss, smoke, SmokeBlind, at, radius, use.Reach);
            }
            return moved && MonsterActionCurrent(player, boss, source, action);
        }
        finally
        {
            var viewer = instance.Presence.PlayersExcept(player.Id).Prepend(player)
                .FirstOrDefault(p => ReferenceEquals(p.Instance, instance) && !p.Closed && !p.LeavingArea);
            if (viewer is not null) await SendWorldRemoval(viewer, mine, "Tormented Temptress Smoke Mine spent or interrupted");
        }
    }

    static bool CanBlink(Player player, SpawnedMonster source, (int X, int Y) from, (int X, int Y) to) =>
        player.Layout.WalkableFor(to.X, to.Y, Math.Max(1, source.Variety?.ObjectSize ?? 1))
        && ClientPathfinder.Line(from, to).All(cell => !player.SightBarrier.Contains(cell)
            && (player.Layout.Sight?.Invoke(cell.X, cell.Y) ?? (player.Layout.WalkableFor(cell.X, cell.Y, 0) ? 1 : 0)) >= 1);
}
