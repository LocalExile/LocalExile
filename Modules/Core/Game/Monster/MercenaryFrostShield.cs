using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    internal const int MercenaryFrostShield = 11453;
    const int FrostShieldBaseRadius = 22;

    sealed class MercenaryFrostGlobe
    {
        public readonly uint Owner;
        public readonly SpawnedMonster Source;
        public readonly double Placed;
        public readonly double Until;
        public readonly int LifePerStage;
        public readonly int MaxStages;
        public readonly double Interval;
        public readonly double DrainPerSecond;
        public readonly int Inside;
        public readonly int Outside;
        public readonly int CritPerStage;

        public int Stages = 1;
        public int Life;
        public double DrainedFor;
        public double DrainCarry;
        public bool Draining;
        public uint Visual;
        public readonly HashSet<Player> ChilledPlayers = [];

        public MercenaryFrostGlobe(uint owner, SpawnedMonster source, (int X, int Y) centre, double radius,
            double placed, double duration, IReadOnlyDictionary<uint, int> stats, Func<uint, int> caster)
        {
            Owner = owner;
            Source = source;
            Placed = placed;
            Until = placed + duration;
            Center = centre;
            Radius = radius;
            int Get(uint key) => ActorScale.Saturate((long)stats.GetValueOrDefault(key) + caster(key));
            LifePerStage = Get(Stat.FrostGlobeHealthPerStage);
            MaxStages = Get(Stat.FrostGlobeMaxStages);
            Interval = Get(Stat.FrostGlobeStageGainIntervalMs) / 1000d;
            DrainPerSecond = Get(Stat.EnergyShieldLostPerMinute) / 60d;
            Inside = Get(Stat.FrostGlobeAbsorbDamagePctEnemyInBubble);
            Outside = Get(Stat.FrostGlobeAbsorbDamagePctEnemyOutsideBubble);
            CritPerStage = Get(Stat.FrostGlobeAdditionalSpellBaseCriticalStrikeChancePerStage);
            Life = LifePerStage;
            Draining = MonsterEnergyShieldOf(source).Current > 0;
        }

        readonly (int X, int Y) Center;
        readonly double Radius;

        public bool Contains((int X, int Y) at) => Dist(Center, at) <= Radius;
        public bool Active(GameArea area, double now) => Life > 0 && now < Until
            && Source is { Hostile: true, Dead: false, Life: > 0 } && ReferenceEquals(area.Monsters.GetValueOrDefault(Owner), Source);

        public void Advance(GameArea area, double now)
        {
            if (!Draining || DrainPerSecond <= 0 || !MonsterEsStates.TryGetValue(Source, out var shield)) return;
            double elapsed = Math.Clamp(now - Placed, 0, 1);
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
        var zone = new MercenaryFrostGlobe(id, source, target, radius, now, duration, stats, key => source.Effects[key]);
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

    static void ReleaseMercenaryFrostShieldChill(MercenaryFrostGlobe zone, Player player)
    {
        if (!zone.ChilledPlayers.Remove(player)) return;
        double now = AreaTime(player);
        var stats = PlayerStatValues(player);
        player.ElementalAilments.HoldChill((uint)zone.Owner, 0, now, now, key => stats.GetValueOrDefault(key));
    }

    static void RemoveMercenaryFrostShieldLocked(GameArea area, SpawnedMonster caster)
    {
        if (!MercenaryFrostShields.TryGetValue(area, out var zones) || !zones.Remove(caster, out var zone)) return;
        foreach (var chilled in zone.ChilledPlayers.ToArray()) ReleaseMercenaryFrostShieldChill(zone, chilled);
        if (zone.Visual != 0) area.Delta.RemoveSharedObject(zone.Visual, InstanceProtocol.RemoveObject(zone.Visual));
    }

    internal static void RemoveMercenaryFrostShieldsOnUnload()
    {
        foreach (var (area, zones) in MercenaryFrostShields)
        {
            void Remove(GameArea world)
            {
                foreach (var (caster, zone) in zones.ToArray())
                {
                    foreach (var chilled in zone.ChilledPlayers.ToArray()) ReleaseMercenaryFrostShieldChill(zone, chilled);
                    if (zone.Visual != 0) world.Delta.RemoveSharedObject(zone.Visual, InstanceProtocol.RemoveObject(zone.Visual));
                }
                zones.Clear();
            }
            if (area.Driven && !area.Owned) area.Defer(Remove);
            else Remove(area);
        }
        MercenaryFrostShields.Clear();
    }

    internal static void StepMercenaryFrostShieldsLocked(GameArea area, double now, Player[] players)
    {
        if (!MercenaryFrostShields.TryGetValue(area, out var zones)) return;
        foreach (var (caster, zone) in zones.ToArray())
        {
            if (!zone.Active(area, now))
            {
                RemoveMercenaryFrostShieldLocked(area, caster);
                continue;
            }
            zone.Advance(area, now);
            if (zone.Life <= 0) { RemoveMercenaryFrostShieldLocked(area, caster); continue; }
            foreach (var player in players)
            {
                bool eligible = player is { Closed: false, LeavingArea: false, PlayerLife: > 0 }
                    && ReferenceEquals(player.Area, area) && zone.Contains(player.Walk.Position(now));
                if (eligible)
                {
                    int effectPct = zone.Source.Effects[Stat.ChillEffectPlusPct] + zone.Source.Effects[Stat.ColdAilmentEffectPlusPct];
                    int magnitude = Math.Max(0, (int)Math.Floor(10 * Math.Max(0, 1 + effectPct / 100d)));
                    if (magnitude >= 5)
                    {
                        var pStats = PlayerStatValues(player);
                        double until = Math.Min(zone.Until, now + Math.Max(.3, MonsterRegeneration.IntervalSeconds + .1));
                        player.ElementalAilments.HoldChill((uint)zone.Owner, magnitude, until, now,
                            key => pStats.GetValueOrDefault(key));
                        zone.ChilledPlayers.Add(player);
                    }
                    else zone.ChilledPlayers.Remove(player);
                }
                else if (zone.ChilledPlayers.Contains(player))
                    ReleaseMercenaryFrostShieldChill(zone, player);
            }
        }
    }

    internal static int MercenaryFrostShieldSpellCritPermyriad(SpawnedMonster source, double now)
    {
        if (source.ActiveArea is not { } area || !MercenaryFrostShields.TryGetValue(area, out var zones)
            || !zones.TryGetValue(source, out var zone) || !zone.Active(area, now)
            || !zone.Contains(source.Walk.Position(now)) || zone.CritPerStage <= 0) return 0;
        return zone.CritPerStage * zone.Stages;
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
        best.Life = Math.Max(0, best.Life - absorbed);
        if (best.Life == 0) RemoveMercenaryFrostShieldLocked(player.Area, best.Source);
        int left = damage - absorbed;
        chaos = (int)((long)chaos * left / damage);
        return left;
    }
}
