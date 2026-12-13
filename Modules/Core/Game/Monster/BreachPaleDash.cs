using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    const int BreachPaleCharge = 12766, BreachPaleDash = 12767;
    const int BreachPaleExplosion = 12764, BreachPaleSwipe = 12765;
    const double PaleDashSeconds = .733;

    internal static bool IsBreachPaleCharge(MonsterCatalog.Variety? variety, int? effect) =>
        variety?.Row == 10457 && effect == BreachPaleCharge;

    internal static bool IsBreachPaleDashSkill(MonsterCatalog.Variety? variety, int effect) =>
        variety?.Row == 10457 && effect is BreachPaleCharge or BreachPaleDash;

    internal static MonsterKitSkill BuildBreachPaleDash(Player player, MonsterCatalog.Variety variety, byte level, int effect)
    {
        var catalog = SkillsFor(player);
        var attack = BossKits.AttackFor(player, variety, level, effect, 0x4000) with
        {
            Effect = effect, Seconds = effect == BreachPaleCharge ? 1 : PaleDashSeconds,
            StationaryAttack = true, Range = 45,
        };
        return new(effect, attack, catalog.CooldownMs(effect, catalog.MaxLevelAt(effect, level)) / 1000d)
        {
            ContinuationOnly = effect == BreachPaleDash,
        };
    }

    static async Task RunBreachPaleDash(Player player, uint id, SpawnedMonster monster, int action,
        double started, double seconds, (int X, int Y) origin, (int X, int Y) aim)
    {
        if (monster.Variety is not { } variety
            || monster.Kit.FirstOrDefault(skill => skill.Effect == BreachPaleDash) is not { } dash
            || ClientTables.TableOrNull("GeometryAttack") is not { } geometry
            || geometry.Row(1211) is not { } explosion || geometry.Row(1212) is not { } swipe) return;
        var stats = NativeMonsterSkillStats(SkillsFor(player), BreachPaleDash, monster.Level);
        double reach = Math.Max(NativeMonsterStat(stats, Stat.LeapSlamMinimumDistance),
            Dist(origin, aim) + NativeMonsterStat(stats, Stat.Of("walk_emerge_extra_distance")));
        var end = ArenaHazards.Landing(player, monster, origin, ArenaHazards.Toward(origin, aim, reach));
        double dashAt = started + seconds;
        monster.BusyUntil = Math.Max(monster.BusyUntil, dashAt + PaleDashSeconds + player.LockstepActionTail);
        if (!await WaitMonsterActionTime(player, id, monster, action, dashAt)) return;
        ushort seq = monster.NextSequence();
        if (!await SendMonsterAction(player, id, monster, action, () => InstanceProtocol.ActionStarted(
            id, origin.X, origin.Y, end.X, end.Y, dash.Attack.SkillId, seq, player.MonsterOrderFlags))) return;

        bool Current() => MonsterActionCurrent(player, id, monster, action);
        if (!await WaitMonsterActionTime(player, id, monster, action, dashAt + .100)) return;
        using (ProjectileMutation(player))
        {
            if (!Current()) return;
            monster.ClientActionWalkStop = null;
            monster.Walk.Slide(end.X, end.Y, .260, AreaTime(player));
        }
        if (!await WaitMonsterActionTime(player, id, monster, action, dashAt + .360)) return;
        double radius = explosion.Int("__col6") * monster.Effects.AreaScaleFactor;
        await Hit(BreachPaleExplosion, point => Dist(point, end) <= radius);

        if (!await WaitMonsterActionTime(player, id, monster, action, dashAt + .387709)) return;
        var dir = GroundSlamWave.Direction(origin, end);
        double len = Dist(origin, end);
        double width = swipe.Int("__col6") * monster.Effects.AreaScaleFactor / 2;
        await Hit(BreachPaleSwipe, point =>
        {
            double x = point.X - origin.X, y = point.Y - origin.Y;
            double ahead = x * dir.X + y * dir.Y;
            return ahead >= 0 && ahead <= len && Math.Abs(x * dir.Y - y * dir.X) <= width;
        });

        async Task Hit(int effect, Func<(int X, int Y), bool> covered)
        {
            var raw = BossKits.AttackFor(player, variety, monster.Level, effect, dash.Attack.SkillId);
            var attack = raw with { Effect = effect,
                Damage = monster.Effects.Hit(raw.Damage, monster.Level, raw.SkillPhysicalToCold) };
            var instance = player.Instance;
            foreach (var target in instance.Presence.PlayersExcept(player.Id).Prepend(player))
                if (ReferenceEquals(target.Instance, instance))
                    await ArenaHazards.Hit(target, id, monster, attack, covered, Current);
        }
    }
}
