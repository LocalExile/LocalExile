using GameServer.Core.Diagnostics;
using GameServer.Core.Projectiles;
using GameServer.Core.World;

public static partial class Game
{
    const ushort IceTrapActionSequence = ushort.MaxValue;
    const double IceTrapRuneInterval = .2;

    sealed record IceTrapRunes(bool Hollow, int CentreRadius, int FirstRadius, int SecondRadius, float Distance);

    static readonly RuleTable<PlacedSkills.Placed, IceTrapRunes> IceTrapLayouts = new();

    static IceTrapRunes? CaptureIceTrap(string? effect, Dictionary<uint, int> payload,
        IReadOnlyDictionary<uint, int> areaStats)
    {
        if (effect is not ("IceTrap" or "IceTrapAltX")) return null;
        bool hollow = effect == "IceTrapAltX";
        int Radius(int baseRadius) => SkillArea.Radius(baseRadius, areaStats.GetValueOrDefault, spell: true);
        int main = payload.GetValueOrDefault(Stat.ActiveSkillAreaOfEffectRadius);
        int secondary = Radius(payload.GetValueOrDefault(Stat.ActiveSkillBaseSecondaryAreaOfEffectRadius));
        int tertiary = hollow ? 0 : Radius(payload.GetValueOrDefault(Stat.ActiveSkillBaseTertiaryAreaOfEffectRadius));
        payload[Stat.SkillBehaviourVariation] = hollow ? 1 : 0;
        payload[Stat.ActiveSkillSecondaryAreaOfEffectRadius] = secondary;
        if (!hollow) payload[Stat.ActiveSkillTertiaryAreaOfEffectRadius] = tertiary;
        // TrapIceRune's ring offset (3.29.3c 0x141c5fbd0) adds half the first ring's radius to the scaled 18 cells.
        int first = hollow ? main : secondary;
        return new(hollow, main, first, hollow ? secondary : tertiary, Radius(18) + first * .5f);
    }

    static void ReleaseIceTrap(Player player, PlacedSkills.Placed placed, IceTrapRunes runes,
        double now, double more, bool currentSkill, bool spellDamage)
    {
        var critical = currentSkill ? CaptureSkillCriticalRoll(player, placed.Skill) : null;
        void Hit((int X, int Y) point, int radius, double at, int wave)
        {
            if (radius <= 0) return;
            PlacedAreaDamageLocked(player, placed, point, radius, at, more, currentSkill, spellDamage,
                sharedCritical: critical);
            if (ServerTrace.Skills)
                Console.WriteLine($"[gateway] ice trap rune 0x{placed.Id:x} {wave} centre={point.X},{point.Y} "
                    + $"radius={radius} offset-ms={wave * IceTrapRuneInterval * 1000:0}");
        }

        if (!runes.Hollow) Hit(placed.At, runes.CentreRadius, now, 0);
        if (!currentSkill) return;

        var session = ProjectilesFor(player);
        var runtime = session.Runtime;
        long start = runtime.Now;
        // The detached TrapIceRune action uses child index 2 and a four-position ring rotated by its seeded angle.
        var random = new AnimationVariantSelector.NativeRandom([IceTrapActionSequence, 2, 0, placed.Id]);
        float angle = random.Range(0, BitConverter.Int32BitsToSingle(0x40c90fd0));
        var sight = player.Layout.Sight;
        ScheduleRing(1, angle, runes.FirstRadius);
        ScheduleRing(2, angle + MathF.PI / 4, runes.SecondRadius);

        void ScheduleRing(int wave, float direction, int radius)
        {
            if (radius <= 0) return;
            var points = new List<(int X, int Y)>(4);
            for (int i = 0; i < 4; i++, direction += MathF.PI / 2)
            {
                var point = (placed.At.X + (int)(MathF.Sin(direction) * runes.Distance),
                    placed.At.Y + (int)(-MathF.Cos(direction) * runes.Distance));
                if (sight is null || !ClientPathfinder.LineBelow(point, placed.At, sight, 1)) points.Add(point);
            }
            if (points.Count == 0) return;
            runtime.Schedule(start + ProjectileRuntime.Time(wave * IceTrapRuneInterval), () =>
            {
                if (!session.Active || player.PlayerLife == 0
                    || !GemSourceLifetimeCurrentLocked(player, placed.Skill, placed.Effect, placed.Source)) return;
                double at = runtime.Now / (double)ProjectileRuntime.QuantaPerSecond;
                foreach (var point in points) Hit(point, radius, at, wave);
            });
        }
    }
}
