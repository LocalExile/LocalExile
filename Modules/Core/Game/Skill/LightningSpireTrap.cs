using GameServer.Core.Diagnostics;
using GameServer.Core.Projectiles;
using GameServer.Core.World;

public static partial class Game
{
    const int MercenaryLightningSpireTrapEffect = 9461;
    const ushort LightningSpireSequence = ushort.MaxValue;

    sealed record LightningSpireStrikes(int Count, int IntervalMs, int Radius, double Seconds, int Variation);
    static readonly RuleTable<PlacedSkills.Placed, LightningSpireStrikes> LightningSpireTraps = new();

    public static bool IsLightningSpireTrap(string? effect) =>
        effect is "LightningSpireTrap" or "LightningSpireTrapAltX" or "LightningSpireTrapAltY"
            or "LightningSpireTrapRoyale" or "LightningSpireTrapMercenary";

    static int LightningSpireInterval(Player player, Func<uint, int> get)
    {
        int interval = get(Stat.LightningTowerTrapBaseIntervalDurationMs);
        if (interval <= 0 || get(Stat.ModifiersToTrapThrowSpeedApplyToLightningSpireTrapFrequency) == 0)
            return interval;
        int increase = PlacedThrowIncrease(get, false, EffectiveChargeCount(player, ChargeType.Frenzy),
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
        var critical = currentSkill ? CaptureSkillCriticalRoll(player, placed.Skill) : null;
        var targets = new List<KeyValuePair<uint, SpawnedMonster>>();
        ScheduleLightningSpireStrikes(player, placed.Id, placed.At, strikes,
            () => player.PlayerLife > 0 && GemSourceLifetimeCurrentLocked(player, placed.Skill, placed.Effect, placed.Source), (point, now) =>
            {
                if (strikes.Radius <= 0) return;
                targets.Clear();
                targets.AddRange(player.Area.MonstersNear(point, strikes.Radius));
                PlacedAreaDamageLocked(player, placed, point, strikes.Radius, now, more, currentSkill, spellDamage,
                    spatialSpell: true, sharedCritical: critical, selected: targets);
            }, refreshPlayerStats: true);
    }

    static LightningSpireStrikes MonsterLightningSpirePattern(Player player, SpawnedMonster source, IReadOnlyDictionary<uint, int> own)
    {
        int Own(uint key) => own.GetValueOrDefault(key);
        int Throw(uint key) => ActorScale.Add(key, Own(key), source.Effects[key]);
        int count = Math.Max(0, Own(Stat.LightningTowerTrapNumberOfBeams) + Throw(Stat.LightningTowerTrapAdditionalNumberOfBeams));
        int interval = Own(Stat.LightningTowerTrapBaseIntervalDurationMs);
        if (interval > 0 && Own(Stat.ModifiersToTrapThrowSpeedApplyToLightningSpireTrapFrequency) != 0)
        {
            int increase = PlacedThrowIncrease(Throw, false, 0, Throw(Stat.LightningTowerTrapThrowingSpeedPlusPct));
            interval = (int)Math.Clamp(interval / Math.Max(.01, 1 + increase / 100d), 1, int.MaxValue);
        }
        double duration = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), key => source.Effects[key], Own);
        double scale = source.Effects.AreaScaleFactor > 0 ? source.Effects.AreaScaleFactor : 1;
        int radius = (int)Math.Round(SkillArea.Radius(12, Own, spell: true) * scale);
        return new(count, interval, radius, duration, SkillsFor(player).BehaviourVariation(MercenaryLightningSpireTrapEffect));
    }

    static void StartMonsterLightningSpireTrap(Player player, MonsterPlacedObjects.Trap trap, LightningSpireStrikes strikes,
        ushort sequence)
    {
        using var mutation = ProjectileMutation(player);
        var session = EncounterProjectiles(player);
        var area = player.Area;
        bool Current() => ReferenceEquals(player.Area, area)
            && area.Monsters.GetValueOrDefault(trap.Owner) == trap.Monster
            && (!trap.Monster.Dead || trap.Monster.Effects[Stat.KillTrapsMinesAndTotemsOnDeath] == 0);
        System.Diagnostics.Debug.Assert(strikes.Count > 0 && strikes.IntervalMs > 0 && strikes.Radius > 0);
        ScheduleLightningSpireStrikes(player, trap.Id, trap.At, strikes, Current, (point, _) =>
        {
            var peers = AreaPlayers(player).Where(peer => !peer.Paused && peer.PlayerLife > 0).ToArray();
            session.Enqueue(() => Task.WhenAll(peers.Select(peer => MonsterPeerAreaHit(peer, area, trap.Owner,
                trap.Monster, trap.Payload, point, strikes.Radius, sequence, current: Current))));
        }, refreshPlayerStats: false);
    }

    static void ScheduleLightningSpireStrikes(Player player, uint id, (int X, int Y) centre, LightningSpireStrikes strikes,
        Func<bool> current, Action<(int X, int Y), double> hit, bool refreshPlayerStats)
    {
        if (strikes.Seconds <= 0 || strikes.IntervalMs <= 0 || strikes.Count <= 0) return;
        var session = EncounterProjectiles(player);
        var runtime = session.Runtime;
        long start = runtime.Now;
        long end = start + ProjectileRuntime.Time(strikes.Seconds);
        byte actionFrame = 0;
        var terrain = player.Layout;
        if (ServerTrace.Skills)
            Console.WriteLine($"[gateway] lightning spire 0x{id:x} interval-ms={strikes.IntervalMs} "
                + $"beams={strikes.Count} duration={strikes.Seconds:0.###}");
        runtime.Schedule(start, Strike);

        void Strike()
        {
            if (!session.Active || !current()) return;
            long at = runtime.Now;
            double now = at / (double)ProjectileRuntime.QuantaPerSecond;
            using PlayerStatScope stats = refreshPlayerStats ? new PlayerStatScope(player, fresh: true) : default;
            // The detached action starts at detail 2 and advances its hit frame even when terrain rejects a strike.
            var random = new AnimationVariantSelector.NativeRandom([LightningSpireSequence, 2, 0, id, actionFrame]);
            for (int i = 0; i < strikes.Count; i++, actionFrame++)
            {
                for (int attempt = 0; attempt < 49; attempt++)
                {
                    float angle = random.Range(0, 1) * MathF.Tau;
                    float distance = MathF.Sqrt(random.Range(0, 441)) + 3;
                    var point = (X: centre.X + (int)(MathF.Sin(angle) * distance),
                        Y: centre.Y - (int)(MathF.Cos(angle) * distance));
                    if (!terrain.WalkableFor(point.X, point.Y, 0) || !MeleeArcSight(player, centre, point)) continue;
                    hit(point, now);
                    if (ServerTrace.Skills)
                        Console.WriteLine($"[gateway] lightning spire 0x{id:x} frame={actionFrame} "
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
