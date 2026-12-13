using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Game;

internal static class ScorpionBackstab
{
    internal const int Teleport = 10062, Strike = 9254;
    const double MoveMs = 770, StrikeMs = 917.476, Behind = 6;
    static readonly Dictionary<uint, int> Maim = new() { [Stat.MovementVelocityPlusPct] = -30 };

    internal static bool Handles(MonsterCatalog.Variety variety, int effect) =>
        variety.Row == 7747 && effect is Teleport or Strike;

    internal static MonsterAttack Build(Player player, MonsterCatalog.Variety variety, byte level, int effect, ushort skill)
    {
        var attack = BossKits.AttackFor(player, variety, level, effect, skill) with { Effect = effect, Use = null };
        var catalog = SkillsFor(player);
        if (effect == Teleport)
            return attack with
            {
                Damage = DamagePacket.Empty, Seconds = catalog.CastTimeMs(effect) / 1000d, Range = 36,
                Ranged = true, CannotBeStunnedDuringAction = true,
            };
        var stats = GolemData.Skill(catalog, Strike, level).Stats;
        return stats.GetValueOrDefault(Stat.GlobalMaimOnHit) != 0
            ? attack with { HitDebuffs = [.. attack.HitDebuffs, new(MaimedBuffRow, Maim, MaimSeconds)] }
            : attack;
    }

    internal static async Task Play(Player player, uint id, SpawnedMonster sentinel, int action, double start, double seconds)
    {
        var backstab = sentinel.Kit.FirstOrDefault(entry => entry.Effect == Strike)?.Attack;
        if (backstab is null || ClientTables.TableOrNull("GeometryAttack")?.Row(223) is not { } shape
            || shape.Int("Id") != 223) return;
        var catalog = SkillsFor(player);
        var pool = catalog.MonsterContactPool(sentinel.Variety!.Id, "vorici_teleport_attack");
        double clipMs = pool?.FirstOrDefault()?.LengthMs ?? catalog.CastTimeMs(Teleport);
        if (clipMs < StrikeMs) return;

        if (!await WaitMonsterActionTime(player, id, sentinel, action, start + seconds * MoveMs / clipMs)) return;
        (int X, int Y) landing = default, target = default;
        bool moved = false;
        if (!await SendMonsterAction(player, id, sentinel, action, () =>
        {
            double now = AreaTime(player);
            target = player.Walk.Position(now);
            var facing = player.Walk.Facing(now);
            var behind = GroundSlamWave.Direction(default, (facing.X, facing.Y));
            if (behind == default)
                behind = GroundSlamWave.Direction(sentinel.Walk.Position(now), target);
            var desired = (X: target.X - (int)Math.Round(Behind * behind.X),
                Y: target.Y - (int)Math.Round(Behind * behind.Y));
            landing = CampaignBossHelpers.WalkableNear(player, desired);
            if (!player.Layout.WalkableFor(landing.X, landing.Y, 0) || player.Barrier.Contains(landing)) return null;
            sentinel.Walk.Teleport(landing.X, landing.Y, now);
            moved = true;
            return InstanceProtocol.Teleport(id, landing.X, landing.Y);
        }) || !moved) return;

        if (!await WaitMonsterActionTime(player, id, sentinel, action, start + seconds * StrikeMs / clipMs)) return;
        var direction = GroundSlamWave.Direction(landing, target);
        double radius = shape.Int("__col6") * sentinel.Effects.AreaScaleFactor;
        double halfAngle = shape.Int("__col23") / 2d;
        bool Inside((int X, int Y) point) => GroundSlamWave.Covers(direction, landing, point, halfAngle, radius);
        var instance = player.Instance;
        foreach (var peer in instance.Presence.PlayersExcept(player.Id).Prepend(player))
            if (ReferenceEquals(peer.Instance, instance))
                await ArenaHazards.Hit(peer, id, sentinel, backstab, Inside, () => MonsterActionCurrent(player, id, sentinel, action));
    }
}
