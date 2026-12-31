using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    internal const int MercenaryRingBallista = 5160;

    static (int X, int Y) MercenaryBallistaSpot(Player player, (int X, int Y) aim, double radius, double angle, int size)
    {
        var (sin, cos) = Math.SinCos(angle);
        var edge = (aim.X + (int)Math.Round(radius * cos), aim.Y + (int)Math.Round(radius * sin));
        foreach (var cell in ClientPathfinder.Line(edge, aim))
            if (player.Layout.WalkableFor(cell.X, cell.Y, Math.Max(0, size - 1)) && !player.Barrier.Contains(cell))
                return cell;
        return aim;
    }

    static void StartMercenaryRingBallista(Player player, uint id, SpawnedMonster body, MonsterAttack attack,
        SkillCatalog.MonsterProjectileInfo bolt, (int X, int Y) centre)
    {
        var area = player.Area;
        _ = AreaFrames.Start(async () =>
        {
            bool Current() => ReferenceEquals(player.Area, area) && MonsterPresent(player, id, body)
                && AreaTime(player) < body.ExpiresAt;
            var origin = body.Walk.Position(AreaTime(player));
            var aim = NonZeroTotemAim(origin, centre);
            ushort sequence = player.NextActionSequence();
            if (!await SendWorldRecord(player, id, () => Current()
                ? InstanceProtocol.ActionStarted(id, origin.X, origin.Y, aim.X, aim.Y, attack.SkillId, sequence, player.MonsterOrderFlags)
                : null)) return;

            await AreaDelay(player, MonsterLaunchDelay(attack, attack.Release?.Fraction ?? .5, attack.Seconds));
            using (ProjectileMutation(player))
            {
                if (!Current()) return;
                var session = EncounterProjectiles(player);
                var use = MonsterProjectileUse(session, id, body, attack, bolt, body.ActionGeneration,
                    orderedAim: aim, sequence: sequence);
                session.ReleaseNow(use);
            }
            await SendWorldRecord(player, id, () =>
            {
                if (!Current()) return null;
                EndMonsterSummonLocked(null, id, body, AreaTime(player));
                MonsterSoulEaterDeathLocked(player.Area, id, body, AreaTime(player));
                return InstanceProtocol.LifeUpdate(id, 0);
            });
        });
    }
}
