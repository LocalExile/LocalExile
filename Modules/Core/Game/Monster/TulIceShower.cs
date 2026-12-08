using GameServer.Core;
using GameServer.Core.World;
using static CampaignBossHelpers;

public static class TulIceShower
{
    public const int Start = 8365;
    public const int Geometry = 10384;
    public const int Impact = 7675;
    public const double BarrierAt = 1.871;
    public const double Recovery = 1.133;
    const string Art = "Metadata/Effects/Spells/monsters_effects/Breach/TulAndAshBoss/";
    internal const string Marker = Art + "ice_rain_marker.ao";
    internal const string Ice = Art + "ice_rain_impact.ao";
    internal const string Slam = Art + "ice_rain_slam.ao";

    public readonly record struct Plan(double Interval, double RainSeconds, int Rows, int Columns, int Spread, int Inner)
    {
        public double Duration => BarrierAt + RainSeconds + Recovery;
        public double WaveTime(int wave) => BarrierAt + (wave + 1) * RainSeconds / Rows;

        public static Plan Read()
        {
            var row = ClientTables.TableOrNull("GeometryTrigger")?.Row(468);
            return new(Math.Max(1, row?.Int("__col3") ?? 300) / 1000d,
                Math.Max(1, row?.Int("__col4") ?? 4000) / 1000d,
                Math.Clamp(row?.Int("__col5") ?? 4, 1, 16),
                Math.Clamp(row?.Int("__col6") ?? 4, 1, 16),
                Math.Max(1, row?.Int("__col7") ?? 100),
                Math.Max(0, row?.Int("__col8") ?? 28));
        }
    }
}

public static partial class Game
{
    internal static async Task TulIceShowerAt(Player player, uint id, SpawnedMonster tul, int action, double start,
        double seconds, ushort sequence)
    {
        if (tul.Kit.FirstOrDefault(e => e.Effect == TulIceShower.Impact) is not { } entry) return;
        var variety = tul.Variety!;
        var plan = TulIceShower.Plan.Read();
        double At(double offset) => start + offset * seconds / plan.Duration;
        Task<bool> Until(double offset) => WaitMonsterActionTime(player, id, tul, action, At(offset));
        bool Current() => MonsterActionCurrent(player, id, tul, action);
        var native = GolemData.Skill(SkillsFor(player), TulIceShower.Impact, tul.Level);
        var (min, max) = Monsters.BaseDamage(variety, tul.Level) ?? (1, 1);
        var payload = entry.Attack with
        {
            Damage = DamagePacket.Of(DamageType.Cold, min, max).Scale(native.Multiplier),
            Spell = true,
            AreaHitsAllPlayers = true,
        };
        double radius = (BossKits.AreaRadius(SkillsFor(player), TulIceShower.Impact, tul.Level) ?? 11)
            * tul.Effects.AreaScaleFactor;
        var effects = new List<TimedEffect>();
        var origin = tul.Walk.Position(start);
        var rng = AreaRng(player);
        double facing = rng.NextDouble() * Math.Tau;
        if (!await Until(TulIceShower.BarrierAt)) return;
        try
        {
            await SetMonsterStateAsync(player, id, tul, "barrier", 1);
            for (int wave = 0; wave < plan.Rows; wave++)
            {
                double strikesAt = plan.WaveTime(wave);
                if (!await Until(Math.Max(TulIceShower.BarrierAt, strikesAt - plan.Interval))) return;
                await ExpireEffects(player, effects, AreaTime(player));
                double distance = Math.Max(plan.Inner, plan.Spread * (wave + 1d) / plan.Rows);
                var points = new HashSet<(int X, int Y)>();
                for (int column = 0; column < plan.Columns; column++)
                {
                    double angle = facing + Math.Tau * (column + .25 * wave) / plan.Columns;
                    var desired = ((int)Math.Round(origin.X + distance * Math.Cos(angle)),
                        (int)Math.Round(origin.Y + distance * Math.Sin(angle)));
                    var spot = WalkableNear(player, desired);
                    if (Dist(desired, spot) <= 12) points.Add(spot);
                }
                foreach (var spot in points)
                    await SpawnTimedEffect(player, effects, spot, TulIceShower.Marker, At(strikesAt));
                if (!await Until(strikesAt)) return;
                await ExpireEffects(player, effects, AreaTime(player));
                foreach (var spot in points)
                {
                    await SpawnTimedEffect(player, effects, spot, TulIceShower.Ice, At(strikesAt) + .6);
                    if (Current())
                        await MonsterAreaHit(player, id, tul, payload, action, spot, radius, sequence);
                }
            }
            await SetMonsterStateAsync(player, id, tul, "barrier", 0);
            if (!await Until(TulIceShower.BarrierAt + plan.RainSeconds + .577)) return;
            await SpawnTimedEffect(player, effects, origin, TulIceShower.Slam, At(plan.Duration));
            await Until(plan.Duration);
        }
        finally
        {
            await SetMonsterStateAsync(player, id, tul, "barrier", 0);
            await ClearAllEffects(player, effects);
        }
    }
}
