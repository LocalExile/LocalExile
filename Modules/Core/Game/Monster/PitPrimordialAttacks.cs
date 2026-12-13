using GameServer.Core;
using GameServer.Core.World;
using static CampaignBossHelpers;

public static partial class Game
{
    const int PitCrystalBreathFirst = 8405, PitCrystalBreathLast = 8407, PitCrystalExplosion = 7728;

    internal static bool UsesPitCrystalBreath(MonsterCatalog.Variety? variety, int? effect) =>
        variety?.Row == 10675 && effect is >= PitCrystalBreathFirst and <= PitCrystalBreathLast;

    internal const int PitPrimordialLeap = 10581;
    internal const double PitPrimordialLeapSeconds = 1.333;

    internal static bool UsesPitPrimordialLeap(MonsterCatalog.Variety? variety, int? effect) =>
        variety?.Row == 10675 && effect == PitPrimordialLeap;

    static (int X, int Y) PitPrimordialLanding(Player player, SpawnedMonster bat,
        (int X, int Y) origin, (int X, int Y) aim)
    {
        var stats = NativeMonsterSkillStats(SkillsFor(player), PitPrimordialLeap, bat.Level);
        double reach = Math.Max(NativeMonsterStat(stats, Stat.LeapSlamMinimumDistance),
            Dist(origin, aim) + NativeMonsterStat(stats, Stat.Of("walk_emerge_extra_distance")));
        var dir = GroundSlamWave.Direction(origin, aim);
        return ArenaHazards.Landing(player, bat, origin,
            (origin.X + (int)Math.Round(dir.X * reach), origin.Y + (int)Math.Round(dir.Y * reach)));
    }

    static async Task RunPitPrimordialLeap(Player player, uint id, SpawnedMonster bat, MonsterAttack opener,
        int action, double start, double seconds, (int X, int Y) origin, (int X, int Y) end)
    {
        if (bat.Variety is not { } variety
            || ClientTables.TableOrNull("GeometryAttack")?.Row(1300) is not { } slash) return;
        const int slashEffect = 7729;
        double At(double beat) => start + seconds * beat / PitPrimordialLeapSeconds;
        bool Current() => MonsterActionCurrent(player, id, bat, action);
        if (!await WaitMonsterActionTime(player, id, bat, action, At(.267536))) return;
        using (ProjectileMutation(player))
        {
            if (!Current()) return;
            bat.ClientActionWalkStop = null;
            bat.Walk.Slide(end.X, end.Y, Math.Max(.01, At(.70355) - AreaTime(player)), AreaTime(player));
        }
        if (!await WaitMonsterActionTime(player, id, bat, action, At(.705839))) return;
        var raw = BossKits.AttackFor(player, variety, bat.Level, slashEffect, opener.SkillId);
        var hit = raw with { Effect = slashEffect, Damage = bat.Effects.Hit(raw.Damage, bat.Level, raw.SkillPhysicalToCold) };
        var dir = GroundSlamWave.Direction(origin, end);
        double length = slash.Int("__col6") * bat.Effects.AreaScaleFactor;
        double width = slash.Int("__col7") * bat.Effects.AreaScaleFactor / 2;
        bool Covered((int X, int Y) p)
        {
            double x = p.X - end.X, y = p.Y - end.Y;
            return Math.Abs(x * dir.X + y * dir.Y) <= length / 2 && Math.Abs(x * dir.Y - y * dir.X) <= width;
        }
        var instance = player.Instance;
        foreach (var peer in instance.Presence.PlayersExcept(player.Id).Prepend(player))
            if (ReferenceEquals(peer.Instance, instance))
                await ArenaHazards.Hit(peer, id, bat, hit, Covered, Current);
    }

    static async Task RunPitCrystalBreath(Player player, uint id, SpawnedMonster bat, MonsterAttack attack,
        int action, double started, double seconds, (int X, int Y) origin, (int X, int Y) aim)
    {
        const string crystal = "Metadata/Effects/Spells/monsters_effects/League_AbyssTwo/PrimordialBat/abyss_crystal.ao";
        if (bat.Variety is not { } variety || attack.Effect is not int effect
            || ClientTables.TableOrNull("GeometryAttack")?.Row(1299) is not { } shape
            || !await WaitMonsterActionTime(player, id, bat, action, started + seconds * (.8803675 / 2))) return;

        var instance = player.Instance;
        bool Present(Player peer) => ReferenceEquals(peer.Instance, instance) && !peer.Closed && !peer.LeavingArea;
        bool Current() => Present(player) && MonsterActionCurrent(player, id, bat, action);
        double radius = shape.Int("__col6") * bat.Effects.AreaScaleFactor;
        double baseAngle = Math.Atan2(aim.Y - origin.Y, aim.X - origin.X);
        double facing = baseAngle + (effect - PitCrystalBreathFirst - 1) * shape.Int("__col26") * Math.PI / 180;
        var points = new HashSet<(int X, int Y)>();
        double minimumReach = radius * 3.75;
        double reach = Math.Clamp(Dist(origin, aim), minimumReach, Math.Max(minimumReach, attack.Range + radius * 2));
        for (int i = 0; i < 2; ++i)
        {
            double range = reach - (1 - i) * radius * 2.25;
            var intended = (origin.X + (int)Math.Round(Math.Cos(facing) * range),
                origin.Y + (int)Math.Round(Math.Sin(facing) * range));
            var at = ArenaHazards.Landing(player, bat, origin, intended);
            if (at != origin) points.Add(at);
        }
        if (points.Count == 0) return;
        double impact = AreaTime(player) + shape.Int("__col3") / 1000d;
        var graphics = new List<TimedEffect>();
        try
        {
            foreach (var at in points)
                await SpawnTimedEffect(player, graphics, at, crystal, impact, rotation: (float)facing);
            if (!await WaitMonsterActionTime(player, id, bat, action, impact)) return;
            var raw = BossKits.AttackFor(player, variety, bat.Level, PitCrystalExplosion, attack.SkillId);
            var payload = raw with { Effect = PitCrystalExplosion,
                Damage = bat.Effects.Hit(raw.Damage, bat.Level, raw.SkillPhysicalToCold) };
            var artIndex = shape.Ints("Animation").FirstOrDefault();
            var art = ClientTables.TableOrNull("MiscAnimated")?.Row(artIndex)?.TextOrNull("AOFile");
            foreach (var at in points)
                if (art is not null)
                    await SpawnTimedEffect(player, graphics, at, art, impact + .4, rotation: (float)facing);
            foreach (var target in instance.Presence.PlayersExcept(player.Id).Prepend(player).Where(Present))
                await ArenaHazards.Hit(target, id, bat, payload, pos => points.Any(at => Dist(at, pos) <= radius), Current);
            await WaitMonsterActionTime(player, id, bat, action, impact + .4);
        }
        finally
        {
            var observer = instance.Presence.PlayersExcept(player.Id).Prepend(player).FirstOrDefault(Present);
            if (observer is not null) await ClearAllEffects(observer, graphics);
        }
    }
}
