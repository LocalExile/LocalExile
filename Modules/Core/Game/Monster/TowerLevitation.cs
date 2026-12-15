using GameServer.Core.World;
using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    sealed record TowerWarning(GameArea Area, uint Id);
    static readonly RuleTable<SpawnedMonster, TowerWarning> TowerWarnings = new();

    internal static void RemoveTowerWarningsOnUnload()
    {
        foreach (var (_, warning) in TowerWarnings)
            ArenaHazards.RetireObjects(warning.Area, [warning.Id]);
    }

    internal static bool TowerLevitation(MonsterCatalog.Variety? variety, int? effect) =>
        variety?.Row == TowerPair.Bazur && effect == 6369;

    internal static async Task PlayTowerLevitation(Player player, uint id, SpawnedMonster boss, int action,
        MonsterAttack attack)
    {
        const string warning = "Metadata/Effects/Spells/monsters_effects/act4/shavronne/lightning_touch/lightningtouchglow_shav.ao";
        const string impact = "Metadata/Effects/Spells/monsters_effects/act4/shavronne/bruteslam_big.ao";
        var area = player.Area;
        double start = 0, seconds = 0;
        ushort sequence = 0;
        if (!await SendMonsterAction(player, id, boss, action, () =>
        {
            double now = AreaTime(player);
            if (!TowerPair.Allows(player, boss, attack.Effect, now)
                || MonsterSwingOrderLocked(player, boss, attack, action, false, attack.Seconds, now) is not { } order)
                return null;
            (start, seconds, sequence) = (order.StartedAt, order.Seconds, order.Sequence);
            return InstanceProtocol.ActionStarted(id, order.From.X, order.From.Y, order.Player.X, order.Player.Y,
                attack.SkillId, sequence, player.MonsterOrderFlags, targetObjectId: player.Id);
        })) return;

        // The levitationslam clip stops tracking at 2 s and hits the ground at 3.172 s of the four-second cast.
        if (!await WaitMonsterActionTime(player, id, boss, action, start + seconds * .5)) return;
        var at = player.Walk.Position(AreaTime(player));
        if (!player.Layout.WalkableFor(at.X, at.Y, 0) || player.Barrier.Contains(at))
            at = player.Layout.Near(at);
        if (!player.Layout.WalkableFor(at.X, at.Y, 0) || player.Barrier.Contains(at)) return;
        bool Current() => ReferenceEquals(player.Area, area) && MonsterActionCurrent(player, id, boss, action);
        uint telegraph = player.TakeObjectId();
        var marker = new EffectObject(at.X, at.Y, warning) { Flags0 = EffectObject.FixedRotation, Scale = 1.4f };
        bool shown = await SendWorldCreate(player, telegraph, () => InstanceEntities.CreateObject(telegraph,
            InstanceEntities.ObjectTypeHash(EffectObject.TypePath), marker.Blob()), null, still: Current,
            wake: true, awaitBirth: false);
        if (!shown) return;
        if (TowerWarnings.TryGetValue(boss, out var previous))
            ArenaHazards.RetireObjects(previous.Area, [previous.Id]);
        TowerWarnings.AddOrUpdate(boss, new(area, telegraph));
        try
        {
            if (!await WaitMonsterActionTime(player, id, boss, action, start + seconds * (3.172 / 4))) return;
            if (!await SendMonsterAction(player, id, boss, action, () =>
            {
                if (!player.Layout.WalkableFor(at.X, at.Y, 0) || player.Barrier.Contains(at)) return null;
                boss.Walk.Teleport(at.X, at.Y, AreaTime(player));
                // The 3.172 s contact is the ground landing (walkable cell `at`): terrain-following, not aerial elevation.
                return InstanceProtocol.Teleport(id, at.X, at.Y, worldZ: InstanceProtocol.FollowTerrainZ);
            })) return;
            double radius = attack.AreaRadius * boss.Effects.AreaScaleFactor;
            await MonsterAreaHit(player, id, boss, attack with { Use = null }, action, at, radius, sequence);
            await PlaceMonsterMarker(player, id, boss, attack with { Damage = DamagePacket.Empty, Use = null },
                new(0, null, impact, 1.3, false), at);
        }
        finally
        {
            if (TowerWarnings.TryGetValue(boss, out var active) && active.Id == telegraph)
            {
                TowerWarnings.Remove(boss);
                ArenaHazards.RetireObjects(area, [telegraph]);
            }
        }
    }
}
