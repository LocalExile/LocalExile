using GameServer.Core;
using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    const int ExpeditionLaser = 12090;

    internal static bool IsExpeditionLaser(MonsterCatalog.Variety? variety, int? effect) =>
        variety?.Row == 9283 && effect == ExpeditionLaser;

    internal static MonsterAttack BuildExpeditionLaser(SkillCatalog catalog, MonsterAttack attack) => attack with
    {
        Effect = ExpeditionLaser, Range = 75, Ranged = true, Spell = true, StationaryAttack = true,
        Projectile = null, Seconds = catalog.CastTimeMs(ExpeditionLaser) / 1000d,
    };

    static async Task RunExpeditionLaser(Player player, uint id, SpawnedMonster monster, MonsterAttack attack,
        int action, double start, double seconds, (int X, int Y) origin, (int X, int Y) aim)
    {
        if (ClientTables.TableOrNull("SingleGroundLaser")?.Row(9) is not { } laser
            || ClientTables.TableOrNull("MiscBeams")?.Row(laser.Int("MiscBeams")) is not { } art) return;
        var direction = GroundSlamWave.Direction(origin, aim);
        if (direction == default) return;
        double begins = start + seconds * (.510028 / 2), ends = start + seconds * (1.525410 / 2);
        if (!await WaitMonsterActionTime(player, id, monster, action, begins)) return;

        var instance = player.Instance;
        double reach = art.Real("__col2") / BeamEffectObject.WorldPerCell;
        var expected = (origin.X + (int)Math.Round(direction.X * reach), origin.Y + (int)Math.Round(direction.Y * reach));
        var end = ArenaHazards.Landing(player, monster, origin, expected);
        double length = Dist(origin, end);
        double halfWidth = laser.Int("__col6") * monster.Effects.AreaScaleFactor / 2;
        var beam = new BeamEffectObject(origin.X, origin.Y, id, end.X * BeamEffectObject.WorldPerCell,
            end.Y * BeamEffectObject.WorldPerCell, 0, (ushort)laser.Int("MiscBeams"), laser.TextOrNull("__col4"));
        uint beamId = player.TakeObjectId();
        bool shown = await SendWorldCreate(player, beamId, InstanceEntities.CreateObject(beamId,
            InstanceEntities.ObjectTypeHash(BeamEffectObject.TypePath), beam.Blob()), null);
        bool Current() => ReferenceEquals(player.Instance, instance) && MonsterActionCurrent(player, id, monster, action)
            && AreaTime(player) < ends;
        bool Inside((int X, int Y) point)
        {
            double dx = point.X - origin.X, dy = point.Y - origin.Y;
            double along = dx * direction.X + dy * direction.Y;
            return along >= 0 && along <= length && Math.Abs(dx * direction.Y - dy * direction.X) <= halfWidth;
        }

        var nextHit = new Dictionary<uint, double>();
        try
        {
            for (double tick = begins; tick < ends; tick += .05)
            {
                if (!await WaitMonsterActionTime(player, id, monster, action, tick) || !Current()) break;
                double now = AreaTime(player);
                foreach (var peer in player.Frames.Players())
                {
                    if (!ReferenceEquals(peer.Instance, instance)) continue;
                    await ArenaHazards.Hit(peer, id, monster, attack, Inside, Current, minionFactor: 1, actorSource: true, affectsMinions: true, contact: target =>
                    {
                        if (nextHit.GetValueOrDefault(target) > now) return false;
                        nextHit[target] = now + .25;
                        return true;
                    });
                }
            }
            await WaitMonsterActionTime(player, id, monster, action, ends);
        }
        finally
        {
            if (shown && ReferenceEquals(player.Instance, instance)) await SendWorldRemoval(player, beamId, null);
        }
    }
}
