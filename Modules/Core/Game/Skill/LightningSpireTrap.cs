using GameServer.Core.Diagnostics;
using GameServer.Core.Projectiles;
using GameServer.Core.World;

public static partial class Game
{
    const ushort LightningSpireSequence = ushort.MaxValue;

    sealed record LightningSpireStrikes(int Count, int IntervalMs, int Radius, double Seconds, int Variation);
    static readonly RuleTable<PlacedSkills.Placed, LightningSpireStrikes> LightningSpireTraps = new();

    internal static bool IsLightningSpireTrap(string? effect) =>
        effect is "LightningSpireTrap" or "LightningSpireTrapAltX" or "LightningSpireTrapAltY"
            or "LightningSpireTrapRoyale" or "LightningSpireTrapMercenary";

    static int LightningSpireInterval(Player player, Func<uint, int> get)
    {
        int interval = get(Stat.LightningTowerTrapBaseIntervalDurationMs);
        if (interval <= 0 || get(Stat.ModifiersToTrapThrowSpeedApplyToLightningSpireTrapFrequency) == 0)
            return interval;
        int increase = PlacedThrowIncrease(get, false, ChargesOf(player).Effective(ChargeType.Frenzy),
            PlacedWeaponThrowSpeed(player, get, false) + get(Stat.LightningTowerTrapThrowingSpeedPlusPct));
        // Only increases and reductions to throwing speed apply, without action speed or more throwing-speed multipliers.
        return (int)Math.Clamp(interval / Math.Max(.01, 1 + increase / 100d), 1, int.MaxValue);
    }

    static LightningSpireStrikes? CaptureLightningSpireTrap(Player player, int effect, string? id,
        Dictionary<uint, int> payload, Func<uint, int> get)
    {
        if (!IsLightningSpireTrap(id)) return null;
        int count = Math.Max(0, ActorScale.Saturate((long)get(Stat.LightningTowerTrapNumberOfBeams)
            + get(Stat.LightningTowerTrapAdditionalNumberOfBeams)));
        int interval = LightningSpireInterval(player, get);
        int variation = SkillsFor(player).BehaviourVariation(effect);
        payload[Stat.SkillBehaviourVariation] = variation;
        payload[Stat.LightningTowerTrapNumberOfBeams] = count;
        payload[Stat.LightningTowerTrapIntervalDurationMs] = interval;
        // The strike action's area is 12 cells scaled by the final radius percentage.
        int radius = (int)(12 * (100L + payload[Stat.TotalSkillAreaOfEffectRadiusPlusPctIncludingFinal]) / 100);
        return new(count, interval, radius, payload.GetValueOrDefault(Stat.SkillEffectDuration) / 1000d, variation);
    }

    static void StartLightningSpireTrap(Player player, PlacedSkills.Placed placed, LightningSpireStrikes strikes,
        bool currentSkill, bool spellDamage, double more)
    {
        if (strikes.Seconds <= 0 || strikes.IntervalMs <= 0 || strikes.Count <= 0) return;
        var session = ProjectilesFor(player);
        var runtime = session.Runtime;
        long start = runtime.Now;
        long end = start + ProjectileRuntime.Time(strikes.Seconds);
        byte actionFrame = 0;
        var terrain = player.Layout;
        var critical = currentSkill ? CaptureSkillCriticalRoll(player, placed.Skill) : null;
        var targets = new List<KeyValuePair<uint, SpawnedMonster>>();
        if (ServerTrace.Skills)
            Console.WriteLine($"[gateway] lightning spire 0x{placed.Id:x} interval-ms={strikes.IntervalMs} "
                + $"beams={strikes.Count} duration={strikes.Seconds:0.###}");
        runtime.Schedule(start, Strike);

        void Strike()
        {
            if (!session.Active || player.PlayerLife == 0
                || !GemSourceLifetimeCurrentLocked(player, placed.Skill, placed.Effect, placed.Source)) return;
            long at = runtime.Now;
            double now = at / (double)ProjectileRuntime.QuantaPerSecond;
            using var stats = new PlayerStatScope(player, fresh: true);
            // The detached action starts at detail 2 and advances its hit frame even when terrain rejects a strike.
            var random = new AnimationVariantSelector.NativeRandom([LightningSpireSequence, 2, 0, placed.Id, actionFrame]);
            for (int i = 0; i < strikes.Count; i++, actionFrame++)
            {
                for (int attempt = 0; attempt < 49; attempt++)
                {
                    float angle = random.Range(0, 1) * MathF.Tau;
                    float distance = MathF.Sqrt(random.Range(0, 441)) + 3;
                    var point = (X: placed.At.X + (int)(MathF.Sin(angle) * distance),
                        Y: placed.At.Y - (int)(MathF.Cos(angle) * distance));
                    if (!terrain.WalkableFor(point.X, point.Y, 0) || !MeleeArcSight(player, placed.At, point)) continue;
                    if (strikes.Radius > 0)
                    {
                        targets.Clear();
                        targets.AddRange(player.Area.MonstersNear(point, strikes.Radius));
                        PlacedAreaDamageLocked(player, placed, point, strikes.Radius, now, more, currentSkill, spellDamage,
                            spatialSpell: true, sharedCritical: critical, selected: targets);
                    }
                    if (ServerTrace.Skills)
                        Console.WriteLine($"[gateway] lightning spire 0x{placed.Id:x} frame={actionFrame} "
                            + $"centre={point.X},{point.Y} radius={strikes.Radius} "
                            + $"offset-ms={(at - start) * 1000d / ProjectileRuntime.QuantaPerSecond:0.###}");
                    break;
                }
            }
            // Zapping uses the exact interval. Other variants draw a ±150 ms offset after placing all beams.
            double milliseconds = strikes.IntervalMs;
            if (strikes.Variation != 1) milliseconds += random.Range(0, 1) * 300 - 150;
            long next = at + ProjectileRuntime.Time(Math.Max(TickSeconds, milliseconds / 1000));
            if (next <= end) runtime.Schedule(next, Strike);
        }
    }
}
