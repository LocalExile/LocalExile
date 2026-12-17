using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    internal const int MercenaryFrostShield = 11453;
    const int FrostShieldBaseRadius = 22;

    sealed class MercenaryFrostGlobe(uint owner, SpawnedMonster source, (int X, int Y) centre, double radius,
        double placed, double duration, IReadOnlyDictionary<uint, int> stats)
    {
        public readonly uint Owner = owner;
        public readonly SpawnedMonster Source = source;
        public readonly double Until = placed + duration;
        public readonly int LifePerStage = stats.GetValueOrDefault(Stat.FrostGlobeHealthPerStage);
        public readonly int MaxStages = stats.GetValueOrDefault(Stat.FrostGlobeMaxStages);
        public readonly double Interval = stats.GetValueOrDefault(Stat.FrostGlobeStageGainIntervalMs) / 1000d;
        public readonly double DrainPerSecond = stats.GetValueOrDefault(Stat.EnergyShieldLostPerMinute) / 60d;
        public readonly int Inside = stats.GetValueOrDefault(Stat.FrostGlobeAbsorbDamagePctEnemyInBubble);
        public readonly int Outside = stats.GetValueOrDefault(Stat.FrostGlobeAbsorbDamagePctEnemyOutsideBubble);

        public int Stages = 1;
        public int Life = stats.GetValueOrDefault(Stat.FrostGlobeHealthPerStage);
        public double DrainedFor;
        public double DrainCarry;
        public bool Draining = MonsterEnergyShieldOf(source).Current > 0;
        public uint Visual;

        public bool Contains((int X, int Y) at) => Dist(centre, at) <= radius;
        public bool Active(GameArea area, double now) => Life > 0 && now < Until
            && Source is { Hostile: true, Dead: false, Life: > 0 } && ReferenceEquals(area.Monsters.GetValueOrDefault(Owner), Source);

        public void Advance(GameArea area, double now)
        {
            if (!Draining || DrainPerSecond <= 0 || !MonsterEsStates.TryGetValue(Source, out var shield)) return;
            double elapsed = Math.Clamp(now - placed, 0, 1);
            double available = elapsed - DrainedFor;
            if (available <= 0) return;
            double step = Math.Min(available, Math.Max(0, shield.Current - DrainCarry) / DrainPerSecond);
            DrainedFor += step;
            double drain = DrainCarry + step * DrainPerSecond;
            uint loss = (uint)Math.Min(shield.Current, Math.Floor(drain));
            DrainCarry = drain - loss;
            if (loss > 0)
            {
                shield.Current -= loss;
                area.Life.Set(Owner, AreaLife.EnergyShieldPool, shield.Current);
            }
            if (Interval > 0)
            {
                int stages = Math.Min(MaxStages, 1 + (int)Math.Floor(DrainedFor / Interval + 1e-9));
                Life = ActorScale.Saturate((long)Life + (stages - Stages) * (long)LifePerStage);
                Stages = stages;
            }
            Draining = step == available && elapsed < 1 && shield.Current > 0;
        }
    }

    static readonly RuleTable<GameArea, Dictionary<SpawnedMonster, MercenaryFrostGlobe>> MercenaryFrostShields = new();

    internal static void StartMercenaryFrostShieldLocked(Player player, uint id, SpawnedMonster source,
        (int X, int Y) target, IReadOnlyDictionary<uint, int> stats)
    {
        if (!source.Hostile || !MonsterPresent(player, id, source)) return;
        var area = player.Area;
        double now = AreaTime(player);
        double duration = SkillDurationModifiers.Seconds(stats.GetValueOrDefault(Stat.BaseSkillEffectDuration),
            key => source.Effects[key], stats.GetValueOrDefault);
        int basis = stats.GetValueOrDefault(Stat.ActiveSkillBaseAreaOfEffectRadius);
        if (basis <= 0) basis = FrostShieldBaseRadius;
        double radius = SkillArea.Radius(basis, stats.GetValueOrDefault, spell: true) * source.Effects.AreaScaleFactor;
        if (duration <= 0 || radius <= 0) return;
        var zone = new MercenaryFrostGlobe(id, source, target, radius, now, duration, stats);
        if (zone.Life <= 0 || zone.MaxStages <= 0) return;

        RemoveMercenaryFrostShieldLocked(area, source);
        MercenaryFrostShields.GetOrCreateValue(area).Add(source, zone);
        if (area.Owned && area.Driven)
        {
            zone.Visual = player.TakeObjectId();
            var art = new EffectObject(target.X, target.Y, "Metadata/Effects/Spells/FrostGlobe/shield/FrostGlobe.ao")
                { Scale = (float)(radius / FrostShieldBaseRadius) };
            area.Delta.Add(zone.Visual, InstanceEntities.CreateObject(zone.Visual,
                InstanceEntities.ObjectTypeHash(EffectObject.TypePath), art.Blob()), kind: AreaDelta.Kind.Create);
            area.Delta.Add(zone.Visual, InstanceProtocol.EnterWakeZone(zone.Visual));
        }
    }

    static void RemoveMercenaryFrostShieldLocked(GameArea area, SpawnedMonster caster)
    {
        if (!MercenaryFrostShields.TryGetValue(area, out var zones) || !zones.Remove(caster, out var zone)) return;
        if (zone.Visual != 0) area.Delta.RemoveSharedObject(zone.Visual, InstanceProtocol.RemoveObject(zone.Visual));
    }

    internal static void StepMercenaryFrostShieldsLocked(GameArea area, double now)
    {
        if (!MercenaryFrostShields.TryGetValue(area, out var zones)) return;
        foreach (var (caster, zone) in zones)
        {
            if (zone.Active(area, now)) zone.Advance(area, now);
            else RemoveMercenaryFrostShieldLocked(area, caster);
        }
    }

    static int AbsorbMercenaryFrostShieldLocked(Player player, SpawnedMonster target, int damage, ref int chaos,
        (int X, int Y)? attackerAt, double now)
    {
        if (damage <= 0 || !target.Hostile || target.Invulnerable || target.EntranceGrace
            || !MercenaryFrostShields.TryGetValue(player.Area, out var zones) || zones.Count == 0) return damage;
        var here = target.Walk.Position(now);
        var enemy = attackerAt ?? player.Walk.Position(now);
        MercenaryFrostGlobe? best = null;
        int absorbed = 0;
        foreach (var zone in zones.Values)
        {
            if (!zone.Active(player.Area, now) || !zone.Source.CanFight(player) || !zone.Contains(here)) continue;
            zone.Advance(player.Area, now);
            int share = FrostShieldAbsorption(damage, zone.Contains(enemy) ? zone.Inside : zone.Outside, zone.Life);
            if (share <= absorbed) continue;
            best = zone;
            absorbed = share;
        }
        if (best is null) return damage;
        best.Life -= absorbed;
        if (best.Life == 0) RemoveMercenaryFrostShieldLocked(player.Area, best.Source);
        int left = damage - absorbed;
        chaos = (int)((long)chaos * left / damage);
        return left;
    }
}
