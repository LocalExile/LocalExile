using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    internal const int OrmudWaterspoutEffect = 11697;
    const string OrmudImpact = "Metadata/Effects/Spells/monsters_effects/AtlasofWorldsBosses/djinn_demon/water_gout_aoe.ao";

    internal static bool OrmudWaterspoutSkill(MonsterCatalog.Variety variety, int effect) =>
        variety.Row == 8983 && effect == OrmudWaterspoutEffect;

    static async Task RunOrmudWaterspout(Player player, uint id, SpawnedMonster boss, MonsterAttack attack,
        int action, (int X, int Y) origin, double start, double seconds)
    {
        // DjinnDemon.ao waterspout_01: face, start_tracking, end_face, slam, and damage contact.
        double scale = seconds / 4;
        double facing = start + 1.52790 * scale;
        double tracking = start + 1.62691 * scale;
        double endFace = start + 3.17431 * scale;
        double locked = start + 3.24931 * scale;
        double contact = start + 3.58399 * scale;
        bool Current() => MonsterActionCurrent(player, id, boss, action);
        (int X, int Y)? last = null;
        for (double at = facing;; at = Math.Min(at < tracking ? tracking : at + .1, endFace))
        {
            if (!await WaitMonsterActionTime(player, id, boss, action, at)) return;
            var target = player.Walk.Position(at);
            if (target != last)
            {
                float rotation = MathF.Atan2(target.X - origin.X, origin.Y - target.Y);
                await SendWorldRecord(player, id, InstanceProtocol.Orientation(id, rotation, locked: false), null, Current);
                last = target;
            }
            if (at >= endFace) break;
        }
        if (!await WaitMonsterActionTime(player, id, boss, action, locked)) return;
        var landing = player.Layout.Near(player.Walk.Position(locked));
        if (!await WaitMonsterActionTime(player, id, boss, action, contact)) return;
        double radius = attack.AreaRadius * boss.Effects.AreaScaleFactor;
        await PlaceMonsterMarker(player, id, boss, attack with { AreaRadius = radius },
            new(0, null, OrmudImpact, .8, false), landing);
    }
}
