using GameServer.Core;
using GameServer.Core.World;
using static CampaignBossHelpers;

public static partial class Game
{
    const int PitCrystalBreathFirst = 8405, PitCrystalBreathLast = 8407, PitCrystalExplosion = 7728;

    internal static bool UsesPitCrystalBreath(MonsterCatalog.Variety? variety, int? effect) =>
        variety?.Row == 10675 && effect is >= PitCrystalBreathFirst and <= PitCrystalBreathLast;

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
