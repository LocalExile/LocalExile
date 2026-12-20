using GameServer.Core.Diagnostics;
using GameServer.Core.Projectiles;
using GameServer.Core.World;

public static partial class Game
{
    const ushort ExplosiveTrapActionSequence = ushort.MaxValue;
    const int ExplosiveTrapMaxBurstIntervalMs = 120;

    sealed record ExplosiveTrapBurst(int Count, int ScatterRadius, int BaseBlastRadius, IReadOnlyDictionary<uint, int> AreaStats)
    {
        public int Radius(int baseRadius) => SkillArea.Radius(baseRadius, AreaStats.GetValueOrDefault, spell: true);
    }

    static readonly RuleTable<PlacedSkills.Placed, ExplosiveTrapBurst> ExplosiveTrapBursts = new();

    static ExplosiveTrapBurst? CaptureExplosiveTrap(string? effect, Dictionary<uint, int> payload,
        IReadOnlyDictionary<uint, int> areaStats)
    {
        if (effect is not ("ExplosiveTrap" or "ExplosiveTrapAltX")) return null;
        int count = (int)Math.Clamp((long)areaStats.GetValueOrDefault(Stat.ShrapnelTrapNumberOfSecondaryExplosions)
            + areaStats.GetValueOrDefault(Stat.ShrapnelTrapNumberOfAdditionalSecondaryExplosions), 0, 256);
        int scatterBase = payload.GetValueOrDefault(Stat.ActiveSkillBaseSecondaryAreaOfEffectRadius);
        int blastBase = payload.GetValueOrDefault(Stat.ActiveSkillBaseTertiaryAreaOfEffectRadius);
        int scatter = SkillArea.Radius(scatterBase, areaStats.GetValueOrDefault, spell: true);
        var burst = new ExplosiveTrapBurst(count, scatter, blastBase, areaStats);
        payload[Stat.ShrapnelTrapNumberOfSecondaryExplosions] = count;
        payload[Stat.ActiveSkillSecondaryAreaOfEffectRadius] = scatter;
        payload[Stat.ActiveSkillTertiaryAreaOfEffectRadius] = burst.Radius(blastBase);
        return burst;
    }

    static void ReleaseExplosiveTrap(Player player, PlacedSkills.Placed placed, ExplosiveTrapBurst burst,
        double primaryRadius, double now, double more, bool currentSkill, bool spellDamage)
    {
        var critical = currentSkill ? CaptureSkillCriticalRoll(player, placed.Skill) : null;
        PlacedAreaDamageLocked(player, placed, placed.At, primaryRadius, now, more, currentSkill, spellDamage,
            sharedCritical: critical);
        if (!currentSkill || burst.Count == 0 || burst.BaseBlastRadius <= 0) return;

        var session = ProjectilesFor(player);
        var runtime = session.Runtime;
        long start = runtime.Now;
        double delay = 0;
        // The 3.29.3c action (0x141b7a4b0) samples distance squared and angle, then the base radius and delay.
        // Its key holds the action sequence, the two repeat fields (both zero for this proxy), and the proxy id.
        var random = new AnimationVariantSelector.NativeRandom([ExplosiveTrapActionSequence, 0, 0, placed.Id]);
        var sight = player.Layout.Sight;
        for (int i = 0; i < burst.Count; i++)
        {
            (int X, int Y) point = placed.At;
            bool found = false;
            for (int attempt = 0; attempt < 49; attempt++)
            {
                float distance = MathF.Sqrt(random.Range(0, (float)burst.ScatterRadius * burst.ScatterRadius));
                float angle = random.Range(0, 1) * MathF.Tau;
                point = (placed.At.X + (int)MathF.Floor(distance * MathF.Sin(angle) + .5f),
                    placed.At.Y + (int)MathF.Floor(-distance * MathF.Cos(angle) + .5f));
                if (!player.Layout.WalkableFor(point.X, point.Y, 0)
                    || sight is not null && ClientPathfinder.LineBelow(point, placed.At, sight, 1)) continue;
                found = true;
                break;
            }
            if (!found) continue;

            int baseRadius = (int)MathF.Floor((.7f + random.Range(0, 1) * .6f) * burst.BaseBlastRadius + .5f);
            int radius = burst.Radius(baseRadius);
            delay += (40 + 80 * random.Range(0, 1)) / 1000d;
            long contact = start + ProjectileRuntime.Time(delay);
            int index = i + 1;
            runtime.Schedule(contact, () =>
            {
                if (!session.Active || player.PlayerLife == 0
                    || !GemSourceLifetimeCurrentLocked(player, placed.Skill, placed.Effect, placed.Source)) return;
                double at = runtime.Now / (double)ProjectileRuntime.QuantaPerSecond;
                PlacedAreaDamageLocked(player, placed, point, radius, at, more, currentSkill, spellDamage,
                    sharedCritical: critical, includeTargetSize: true, targetSizeInset: 1);
                if (ServerTrace.Skills)
                    Console.WriteLine($"[gateway] explosive trap burst 0x{placed.Id:x} {index}/{burst.Count} "
                        + $"centre={point.X},{point.Y} radius={radius} offset-ms={(contact - start) * 1000d / ProjectileRuntime.QuantaPerSecond:0.##} scatter={burst.ScatterRadius}");
            });
        }
    }
}
