using System.Diagnostics.CodeAnalysis;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    const string FrostShieldEffect = "FrostShield";
    const string SigilOfPowerEffect = "SigilOfPower";
    const ushort FrostShieldBuff = 1609;
    const ushort SigilOfPowerBuff = 1611;
    const ushort FrostShieldCriticalBuff = 1622;

    static readonly Store<InstanceState, ZoneSpellArea> ZoneSpellAreas = new();

    sealed class ZoneSpellArea
    {
        public readonly Dictionary<Player, FrostShieldZone> Shields = [];
        public readonly Dictionary<Player, FrostShieldZone> CompanionShields = [];
        public readonly Dictionary<Player, SigilZone> Sigils = [];
        public readonly Dictionary<Player, SigilZone> CompanionSigils = [];
        public IEnumerable<SigilZone> AllSigils => Sigils.Values.Concat(CompanionSigils.Values);
    }

    static bool TryZoneSpellArea(Player player, [NotNullWhen(true)] out ZoneSpellArea? area)
    {
        area = null;
        return player.Instance is { } instance && ZoneSpellAreas.TryGetValue(instance, out area);
    }

    abstract class ZoneSpell(Player owner, ushort skill, int effect, GemSourceLifetimes.SourceLifetime? source,
        (int X, int Y) centre, int radius, double placed, double duration)
    {
        public readonly Player Owner = owner;
        public readonly uint Object = owner.TakeObjectId();
        public Player.ProjectileRegistration? Registration;
        public readonly GameArea Area = owner.Area;
        public readonly (int X, int Y) Centre = centre;
        public readonly int Radius = radius;
        public readonly double Placed = placed;
        public readonly double Until = placed + duration;
        public readonly HashSet<Player> Recipients = [];
        public int Stages = 1;
        public bool Ended;

        public abstract ushort Buff { get; }
        public bool Protects => this is FrostShieldZone;
        public bool Active(double at) => !Ended && at < Until && Owner is { Closed: false, LeavingArea: false, PlayerLife: > 0 }
            && ReferenceEquals(Owner.Area, Area) && (this is not SigilZone { CompanionCurrent: { } current } || current());

        public bool Contains((int X, int Y) point)
        {
            long x = (long)point.X - Centre.X, y = (long)point.Y - Centre.Y;
            return Math.Abs(x) <= Radius && Math.Abs(y) <= Radius && x * x + y * y <= (long)Radius * Radius;
        }

        public bool SourceCurrent() => Owner is { Closed: false, LeavingArea: false, PlayerLife: > 0 }
            && ReferenceEquals(Owner.Area, Area) && (source is not null ? GemSourceLifetimeCurrentLocked(Owner, skill, effect, source) : this is SigilZone { CompanionCurrent: { } current } && current());
    }

    sealed class FrostShieldZone(Player owner, ushort skill, int effect, GemSourceLifetimes.SourceLifetime? source,
        (int X, int Y) centre, int radius, double placed, double duration, IReadOnlyDictionary<uint, int> stats,
        IReadOnlyDictionary<uint, int> coldStats, ActiveCompanion? companion = null, EnergyShield? pool = null)
        : ZoneSpell(owner, skill, effect, source, centre, radius, placed, duration)
    {
        public readonly int LifePerStage = stats.GetValueOrDefault(Stat.FrostGlobeHealthPerStage);
        public readonly int MaxStages = stats.GetValueOrDefault(Stat.FrostGlobeMaxStages);
        public readonly double StageInterval = stats.GetValueOrDefault(Stat.FrostGlobeStageGainIntervalMs) / 1000d;
        public readonly double DrainPerSecond = stats.GetValueOrDefault(Stat.EnergyShieldLostPerMinute) / 60d;
        public readonly int CritPerStage = stats.GetValueOrDefault(Stat.FrostGlobeAdditionalSpellBaseCriticalStrikeChancePerStage);
        public readonly int InsideAbsorb = stats.GetValueOrDefault(Stat.FrostGlobeAbsorbDamagePctEnemyInBubble);
        public readonly int OutsideAbsorb = stats.GetValueOrDefault(Stat.FrostGlobeAbsorbDamagePctEnemyOutsideBubble);
        public readonly IReadOnlyDictionary<uint, int> ColdStats = coldStats;
        public readonly HashSet<SpawnedMonster> Chilled = [];
        public ulong ChillSource => Object;
        public int Life = stats.GetValueOrDefault(Stat.FrostGlobeHealthPerStage);
        public double DrainSeconds;
        public double DrainCarry;
        public readonly ActiveCompanion? Companion = companion;
        public readonly EnergyShield Pool = pool ?? owner.EnergyShield;
        public bool Draining = (pool ?? owner.EnergyShield).Current > 0;

        public override ushort Buff => FrostShieldBuff;
    }

    sealed class SigilZone(Player owner, ushort skill, int effect, GemSourceLifetimes.SourceLifetime? source,
        (int X, int Y) centre, int radius, double placed, double duration, IReadOnlyDictionary<uint, int> stats,
        IReadOnlyDictionary<uint, int> areaStats, bool fromProxy)
        : ZoneSpell(owner, skill, effect, source, centre, radius, placed, duration)
    {
        public readonly int MaxStages = stats.GetValueOrDefault(Stat.CircleOfPowerMaxStages);
        public readonly int ManaPerStage = (int)Math.Clamp(decimal.Round(
            stats.GetValueOrDefault(Stat.BaseCircleOfPowerManaSpendPerUpgrade)
                * (100m + areaStats.GetValueOrDefault(Stat.CircleOfPowerUpgradeCostPlusPct)) / 100m,
            0, MidpointRounding.AwayFromZero), 1, int.MaxValue);
        public readonly int CritPerStage = areaStats.GetValueOrDefault(Stat.CircleOfPowerCriticalStrikeChancePlusPctPerStage);
        public readonly int LightningMin = stats.GetValueOrDefault(Stat.CircleOfPowerMinAddedLightningPerStage);
        public readonly int LightningMax = stats.GetValueOrDefault(Stat.CircleOfPowerMaxAddedLightningPerStage);
        public readonly int EnemyDamage = stats.GetValueOrDefault(Stat.CircleOfPowerEnemyDamagePlusPctFinalAtMaxStages);
        public readonly bool UsesOwnerMana = !fromProxy;
        public long Mana;
        public double NextStage = placed + 1;

        public bool SelfOnly;
        public Func<bool>? CompanionCurrent;

        public override ushort Buff => SigilOfPowerBuff;
    }

    internal static bool? CastZoneSpell(Player player, string? id, ushort skill, (int X, int Y) target, Func<bool> current) =>
        (id is FrostShieldEffect or SigilOfPowerEffect) && !IsTotemSkill(player, skill)
            ? CreateZoneSpell(player, id, skill, target, current) : null;

    static bool CreateZoneSpell(Player player, string id, ushort skill, (int X, int Y) target, Func<bool> current,
        bool fromProxy = false)
    {
        if (player.Instance is not { } instance) return false;
        using var mutation = ProjectileMutation(player, advance: false);
        if (!current() || player.Closed || player.LeavingArea || player.PlayerLife == 0 || InTown(player)) return false;
        var gem = SupportedSkill(player, skill);
        if (!gem.RequirementsMet || CaptureGemSourceLifetimeLocked(player, skill, gem.Effect) is not { } source
            || !GemSourceLifetimeCurrentLocked(player, skill, gem.Effect, source)) return false;

        var stats = CharacterPlayerStats(player);
        var area = SkillAreaStats(player, gem.Stats, gem.Effect, stats);
        int Own(uint key) => gem.Stats.GetValueOrDefault(key);
        int AreaStat(uint key) => area.GetValueOrDefault(key);
        double duration = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), stats.GetValueOrDefault,
            Own, DurationKinds(player, gem.Effect));
        bool frost = id == FrostShieldEffect;
        // The unit radii of the exported skill definitions, as used in Path of Building's act_int.lua.
        int basis = AreaStat(Stat.ActiveSkillBaseAreaOfEffectRadius);
        if (basis <= 0) basis = frost ? 22 : 30;
        int radius = SkillArea.Radius(basis, AreaStat, spell: true);
        if (duration <= 0 || radius <= 0) return false;
        double now = AreaTime(player);
        var centre = player.Layout.Near(target);
        var state = ZoneSpellAreas.GetOrCreateValue(instance);
        if (frost)
        {
            if (state.Shields.Remove(player, out var old)) EndZoneSpell(old, now);
            var shield = new FrostShieldZone(player, skill, gem.Effect, source, centre, radius, now, duration, gem.Stats, area);
            if (fromProxy) shield.Draining = false;
            state.Shields.Add(player, shield);
            ShowZoneSpell(shield, "Metadata/Effects/Spells/FrostGlobe/shield/FrostGlobe.ao", basis);
            StepFrostShield(shield, now);
            UpdateZoneRecipients(shield, now, changedStage: false);
        }
        else
        {
            if (state.Sigils.Remove(player, out var old)) EndZoneSpell(old, now);
            var sigil = new SigilZone(player, skill, gem.Effect, source, centre, radius, now, duration, gem.Stats, area, fromProxy)
            {
                SelfOnly = StatSourceValues(player).GetValueOrDefault(Stat.BuffAurasDontAffectAllies) != 0,
            };
            state.Sigils.Add(player, sigil);
            ShowZoneSpell(sigil, "Metadata/Effects/Spells/circle_of_power/circle_of_power.ao", basis);
            UpdateZoneRecipients(sigil, now, changedStage: false);
        }
        return true;
    }

    public static void CreateCompanionFrostShieldLocked(Player player, ActiveCompanion companion, EnergyShield pool,
        ushort skill, int effect, IReadOnlyDictionary<uint, int> own, double now)
    {
        if (player.Instance is not { } instance || companion.Monster.Dead || player.Closed || player.LeavingArea) return;
        var caster = companion.Monster.Effects.Stats;
        var area = NonPlayerSkillAreaStats(player, own, effect, caster);
        double duration = SkillDurationModifiers.Seconds(own.GetValueOrDefault(Stat.BaseSkillEffectDuration),
            caster.GetValueOrDefault, own.GetValueOrDefault, DurationKinds(player, effect));
        int basis = area.GetValueOrDefault(Stat.ActiveSkillBaseAreaOfEffectRadius);
        if (basis <= 0) basis = 22;
        int radius = SkillArea.Radius(basis, area.GetValueOrDefault, spell: true);
        if (duration <= 0 || radius <= 0) return;
        var state = ZoneSpellAreas.GetOrCreateValue(instance);
        using var mutation = ProjectileMutation(player, advance: false);
        if (state.CompanionShields.Remove(player, out var old)) EndZoneSpell(old, now);
        var shield = new FrostShieldZone(player, skill, effect, default, companion.Monster.Walk.Position(now),
            radius, now, duration, own, area, companion, pool);
        state.CompanionShields.Add(player, shield);
        ShowZoneSpell(shield, "Metadata/Effects/Spells/FrostGlobe/shield/FrostGlobe.ao", basis);
        StepFrostShield(shield, now);
        UpdateZoneRecipients(shield, now, changedStage: false);
    }

    public static void CastCompanionSigil(Player player, int effect, (int X, int Y) target,
        IReadOnlyDictionary<uint, int> own, IReadOnlyDictionary<uint, int> caster, Func<bool> current)
    {
        if (player.Instance is not { } instance || !current()) return;
        var area = NonPlayerSkillAreaStats(player, own, effect, caster);
        int basis = area.GetValueOrDefault(Stat.ActiveSkillBaseAreaOfEffectRadius);
        if (basis <= 0) basis = 30;
        int radius = SkillArea.Radius(basis, area.GetValueOrDefault, spell: true);
        double duration = SkillDurationModifiers.Seconds(own.GetValueOrDefault(Stat.BaseSkillEffectDuration),
            caster.GetValueOrDefault, own.GetValueOrDefault, DurationKinds(player, effect));
        if (radius <= 0 || duration <= 0) return;
        double now = AreaTime(player);
        var state = ZoneSpellAreas.GetOrCreateValue(instance);
        using var mutation = ProjectileMutation(player, advance: false);
        if (state.CompanionSigils.Remove(player, out var old)) EndZoneSpell(old, now);
        var sigil = new SigilZone(player, 0, effect, default, player.Layout.Near(target), radius, now, duration, own, area, false)
            { CompanionCurrent = current };
        state.CompanionSigils.Add(player, sigil);
        ShowZoneSpell(sigil, "Metadata/Effects/Spells/circle_of_power/circle_of_power.ao", basis);
        UpdateZoneRecipients(sigil, now, changedStage: false);
    }

    public static void EndCompanionZoneSpellsLocked(Player player)
    {
        if (!TryZoneSpellArea(player, out var area)) return;
        double now = AreaTime(player);
        if (area.CompanionShields.Remove(player, out var companionShield)) EndZoneSpell(companionShield, now);
        if (area.CompanionSigils.Remove(player, out var companionSigil)) EndZoneSpell(companionSigil, now);
    }

    static void ShowZoneSpell(ZoneSpell zone, string art, int basis)
    {
        var visual = new EffectObject(zone.Centre.X, zone.Centre.Y, art) { Scale = zone.Radius / (float)basis };
        zone.Registration = zone.Owner.RegisterProjectileObject(zone.Object);
        if (zone.Registration is null) return;
        ProjectilesFor(zone.Owner).Create(zone.Object, () => zone.Ended ? null
            : InstanceEntities.CreateObject(zone.Object, InstanceEntities.ObjectTypeHash(EffectObject.TypePath), visual.Blob()), wake: true);
    }

    internal static Task TickZoneSpells(Player player)
    {
        if (!TryZoneSpellArea(player, out var area)
            || !(area.Shields.ContainsKey(player) || area.CompanionShields.ContainsKey(player) || area.Sigils.ContainsKey(player) || area.CompanionSigils.ContainsKey(player)))
            return Task.CompletedTask;
        using var mutation = ProjectileMutation(player, advance: false);
        double now = AreaTime(player);
        if (area.Shields.TryGetValue(player, out var shield))
        {
            if (!shield.Active(now) || !shield.SourceCurrent())
            {
                area.Shields.Remove(player);
                EndZoneSpell(shield, now);
            }
            else
            {
                int before = shield.Stages;
                StepFrostShield(shield, now);
                UpdateZoneRecipients(shield, now, shield.Stages != before);
            }
        }
        if (area.CompanionShields.TryGetValue(player, out var companionShield))
        {
            if (!companionShield.Active(now) || !ReferenceEquals(player.Area, companionShield.Area)
                || !ReferenceEquals(player.Companion, companionShield.Companion)
                || companionShield.Companion!.Monster is not { Dead: false, Life: > 0 })
            {
                area.CompanionShields.Remove(player);
                EndZoneSpell(companionShield, now);
            }
            else
            {
                int before = companionShield.Stages;
                StepFrostShield(companionShield, now);
                UpdateZoneRecipients(companionShield, now, companionShield.Stages != before);
            }
        }
        if (area.Sigils.TryGetValue(player, out var sigil))
        {
            if (!sigil.Active(now) || !sigil.SourceCurrent())
            {
                area.Sigils.Remove(player);
                EndZoneSpell(sigil, now);
            }
            else
            {
                if (player.StatSourcesCache is { } sources)
                    sigil.SelfOnly = sources.Sources.GetValueOrDefault(Stat.BuffAurasDontAffectAllies) != 0;
                UpdateZoneRecipients(sigil, now, changedStage: false);
            }
        }
        if (area.CompanionSigils.TryGetValue(player, out var companion))
        {
            if (companion.Active(now)) UpdateZoneRecipients(companion, now, changedStage: false);
            else
            {
                area.CompanionSigils.Remove(player);
                EndZoneSpell(companion, now);
            }
        }
        return Task.CompletedTask;
    }

    internal static void EndZoneSpells(Player player)
    {
        if (!TryZoneSpellArea(player, out var area)) return;
        var activeArea = player.Area;
        double now = AreaTime(player);
        void Remove(GameArea _)
        {
            using var mutation = ProjectileMutation(player, advance: false);
            if (area.Shields.Remove(player, out var shield)) EndZoneSpell(shield, now);
            if (area.CompanionShields.Remove(player, out var companionShield)) EndZoneSpell(companionShield, now);
            if (area.Sigils.Remove(player, out var sigil)) EndZoneSpell(sigil, now);
            if (area.CompanionSigils.Remove(player, out var companion)) EndZoneSpell(companion, now);
        }
        if (activeArea.Driven && !activeArea.Owned) activeArea.Defer(Remove);
        else Remove(activeArea);
    }

    static void EndZoneSpell(ZoneSpell zone, double now)
    {
        if (zone.Ended) return;
        zone.Ended = true;
        foreach (var player in zone.Recipients) RemoveZoneRecipient(zone, player);
        zone.Recipients.Clear();
        if (zone is FrostShieldZone shield)
        {
            foreach (var monster in shield.Chilled)
            {
                monster.Ailments.RemoveAura(MonsterElementalAilments.Kind.Chill, shield.ChillSource);
                EndGlacialCageAuraChill(monster, shield.Owner.Id, shield.ChillSource, Math.Min(now, shield.Until));
            }
            shield.Chilled.Clear();
        }
        if (zone.Registration is not { } registration) return;
        var owner = zone.Owner;
        if ((!zone.Area.Driven || registration.PublishedThrough is null) && !owner.Closed && !owner.LeavingArea
            && ReferenceEquals(owner.Area, zone.Area) && CurrentGameWork)
        {
            ProjectilesFor(owner).RemoveTrackedObject(zone.Object, registration);
            return;
        }
        if (!owner.UntrackProjectileObject(zone.Object, registration) || registration.PublishedThrough is not { } sequence)
            return;
        long generation = zone.Area.DriverGeneration;
        if (!zone.Area.Objects.RetireShared(zone.Object, null, generation, through: sequence) || generation != 0) return;
        if (!owner.Closed && !owner.LeavingArea && ReferenceEquals(owner.Area, zone.Area))
            owner.RetiredCombatObjects.Add(zone.Object);
        else if (owner.Instance is { } instance)
            foreach (var ally in instance.PlayersExcept(owner.Id))
                if (!ally.Closed && !ally.LeavingArea && ReferenceEquals(ally.Area, zone.Area)
                    && ally.Connection.IsAreaObjectPublished(zone.Object))
                    _ = SendWorldRemoval(ally, zone.Object, still: () => !ally.Closed && !ally.LeavingArea
                        && ReferenceEquals(ally.Area, zone.Area) && !zone.Area.Objects.Has(zone.Object));
    }

    static void StepFrostShield(FrostShieldZone zone, double now)
    {
        if (zone.Draining)
        {
            double delta = Math.Clamp(now - zone.Placed, 0, 1) - zone.DrainSeconds;
            if (delta > 0 && zone.DrainPerSecond > 0)
            {
                var energyShield = zone.Pool;
                uint before = energyShield.Current;
                double drainedFor = Math.Min(delta, before / zone.DrainPerSecond);
                energyShield.Lose(drainedFor * zone.DrainPerSecond, ref zone.DrainCarry);
                if (energyShield.Current < before) energyShield.Interrupt(now);
                if (zone.Companion is null) zone.Owner.Frames.Area?.Life.Changed(zone.Owner);
                else if (energyShield.Current < before)
                    zone.Area.Life.Set(zone.Companion.EntityId, AreaLife.EnergyShieldPool, energyShield.Current);
                zone.DrainSeconds += drainedFor;
                if (zone.StageInterval > 0)
                {
                    int stages = Math.Min(zone.MaxStages, 1 + (int)(zone.DrainSeconds / zone.StageInterval));
                    zone.Life = ActorScale.Saturate((long)zone.Life + (stages - zone.Stages) * (long)zone.LifePerStage);
                    zone.Stages = stages;
                }
                zone.Draining = drainedFor == delta && zone.DrainSeconds < 1 && energyShield.Current > 0;
            }
        }
        bool Chills(SpawnedMonster monster) => monster is { Hostile: true, Dead: false, Life: > 0 }
            && zone.Contains(monster.Walk.Position(now));
        zone.Chilled.RemoveWhere(monster =>
        {
            if (Chills(monster)) return false;
            monster.Ailments.RemoveAura(MonsterElementalAilments.Kind.Chill, zone.ChillSource);
            EndGlacialCageAuraChill(monster, zone.Owner.Id, zone.ChillSource, now);
            return true;
        });
        foreach (var (_, monster) in zone.Area.MonstersNear((zone.Centre.X, zone.Centre.Y), zone.Radius))
        {
            if (!Chills(monster)) continue;
            var applied = monster.Ailments.ApplyAuraEffect(MonsterElementalAilments.Kind.Chill, zone.ChillSource,
                Math.Min(.3, zone.Until - now), now, key => PanelStats.Of(key, zone.ColdStats.GetValueOrDefault),
                key => monster.Effects[key], stated: null, coldTakenFromChill: ChillingAreaIncreasesColdTaken(zone.ColdStats), owner: 0);
            if (applied is not null)
            {
                if (zone.Chilled.Add(monster) && zone.Companion is null)
                    RecoverLifeOnNewChillLocked(zone.Owner, monster, applied);
                if (zone.Companion is null) zone.Owner.RecentEvents.Record(StatConditions.ChilledEnemy, now);
            }
            else zone.Chilled.Remove(monster);
            if (zone.Companion is null)
                RecordGlacialCageAuraChill(monster, zone.Owner.Id, zone.ChillSource, now, applied?.Until ?? now,
                    zone.ColdStats.GetValueOrDefault(Stat.PermanentDamagePlusPctPerSecondOfChill));
        }
    }

    static bool ZoneReaches(ZoneSpell zone, Player player, double now) =>
        player is { Closed: false, LeavingArea: false, PlayerLife: > 0 } && ReferenceEquals(player.Area, zone.Area)
        && zone.Contains(player.Walk.Position(now))
        && (zone is not SigilZone { SelfOnly: true } || ReferenceEquals(zone.Owner, player));

    static void UpdateZoneRecipients(ZoneSpell zone, double now, bool changedStage)
    {
        zone.Recipients.RemoveWhere(player =>
        {
            if (ZoneReaches(zone, player, now))
            {
                if (changedStage) MarkPlayerStats(player, PlayerStatStep.Sources);
                return false;
            }
            RemoveZoneRecipient(zone, player);
            return true;
        });
        void Add(Player player)
        {
            if (!ZoneReaches(zone, player, now) || !zone.Recipients.Add(player)) return;
            zone.Area.Buffs.Set(player.Id, BuffRows.Spec(zone.Buff, zone.Object, null));
            if (zone is FrostShieldZone { Companion: null } && ReferenceEquals(player, zone.Owner))
                zone.Area.Buffs.Set(player.Id, BuffRows.Spec(FrostShieldCriticalBuff, zone.Object, null));
            MarkPlayerStats(player, PlayerStatStep.Sources);
        }
        Add(zone.Owner);
        foreach (var ally in zone.Owner.Instance.PlayersExcept(zone.Owner.Id)) Add(ally);
    }

    static void RemoveZoneRecipient(ZoneSpell zone, Player player)
    {
        zone.Area.Buffs.Clear(player.Id, zone.Buff, zone.Object);
        if (zone.Protects && ReferenceEquals(player, zone.Owner))
            zone.Area.Buffs.Clear(player.Id, FrostShieldCriticalBuff, zone.Object);
        MarkPlayerStats(player, PlayerStatStep.Sources);
    }

    internal static Dictionary<uint, int> ZoneSpellPlayerStats(Player player, Dictionary<uint, int> stats)
    {
        if (!TryZoneSpellArea(player, out var area) || (area.Shields.Count == 0 && area.Sigils.Count == 0 && area.CompanionSigils.Count == 0))
            return stats;
        double now = AreaTime(player);
        var here = player.Walk.Position(now);
        if (area.Shields.TryGetValue(player, out var shield) && shield.Active(now) && shield.Contains(here))
        {
            AddZoneStat(stats, Stat.SpellAdditionalCriticalStrikeChancePermyriad, (long)shield.CritPerStage * shield.Stages);
            StatsChangeIn(shield.Until - now);
        }
        AddSigilStats(area, here, now, stats, player);
        return stats;
    }

    public static void AddMinionSigilLightning(Player player, (int X, int Y) here, double now, Dictionary<uint, int> stats)
    {
        if (TryZoneSpellArea(player, out var area)) AddSigilStats(area, here, now, stats);
    }

    static void AddSigilStats(ZoneSpellArea area, (int X, int Y) here, double now, Dictionary<uint, int> stats, Player? recipient = null)
    {
        SigilZone? best = null;
        foreach (var sigil in area.AllSigils)
        {
            if (!sigil.Active(now) || !sigil.Contains(here) || sigil.SelfOnly && !ReferenceEquals(sigil.Owner, recipient)) continue;
            if (best is null || ((long)sigil.LightningMax * sigil.Stages, (long)sigil.CritPerStage * sigil.Stages)
                .CompareTo(((long)best.LightningMax * best.Stages, (long)best.CritPerStage * best.Stages)) > 0)
                best = sigil;
        }
        if (best is null) return;
        int effect = recipient is null ? 0 : stats.GetValueOrDefault(Stat.BuffEffectOnSelfPlusPct);
        AddZoneStat(stats, Stat.GlobalMinimumAddedLightningDamage,
            ScaleReceivedBuff(ActorScale.Saturate((long)best.LightningMin * best.Stages), effect));
        AddZoneStat(stats, Stat.GlobalMaximumAddedLightningDamage,
            ScaleReceivedBuff(ActorScale.Saturate((long)best.LightningMax * best.Stages), effect));
        AddZoneStat(stats, Stat.CriticalStrikeChancePlusPct,
            ScaleReceivedBuff(ActorScale.Saturate((long)best.CritPerStage * best.Stages), effect));
        StatsChangeIn(best.Until - now);
    }

    static void AddZoneStat(Dictionary<uint, int> stats, uint key, long value)
    {
        if (value != 0) stats[key] = ActorScale.Saturate(stats.GetValueOrDefault(key) + value);
    }

    sealed class EnemySigil(SpawnedMonster source, GameArea area, uint id, (int X, int Y) centre, double at,
        double radius, double duration, IReadOnlyDictionary<uint, int> stats)
    {
        public readonly SpawnedMonster Source = source;
        public readonly GameArea Area = area;
        public readonly uint Id = id;
        public readonly double Radius = radius;
        public readonly double Until = at + duration;
        public readonly IReadOnlyDictionary<uint, int> Stats = stats;
        public int Stage = 1;
        public long Mana;
        public double Next = at + 1;
        public bool Full => Stage >= Stats.GetValueOrDefault(Stat.CircleOfPowerMaxStages, 4);
        public bool Contains((int X, int Y) cell, double now)
        {
            double dx = cell.X - centre.X, dy = cell.Y - centre.Y;
            return now < Until && !Source.Dead && Source.Life > 0 && dx * dx + dy * dy <= Radius * Radius;
        }
    }

    static readonly RuleTable<GameArea, List<EnemySigil>> EnemySigils = new();

    internal static void RemoveEnemySigilsOnUnload()
    {
        foreach (var (area, zones) in EnemySigils)
        {
            ArenaHazards.RetireObjects(area, [.. zones.Select(z => z.Id).Where(id => id != 0)]);
            zones.Clear();
        }
        EnemySigils.Clear();
    }

    internal static async Task PlaceEnemySigil(Player player, SpawnedMonster source, MonsterSkillUse use)
    {
        double now = AreaTime(player);
        if (!source.Hostile || !source.CanFight(player) || MonsterDamageSuppressed(source, now)) return;
        var stats = use.Stats;
        int baseMs = stats.GetValueOrDefault(Stat.BaseSkillEffectDuration);
        if (baseMs <= 0) baseMs = (int)Math.Round(Math.Max(0, use.Seconds) * 1000);
        double duration = SkillDurationModifiers.Seconds(baseMs, key => source.Effects[key], key => stats.GetValueOrDefault(key));
        double baseRadius = Math.Max(1, use.Radius);
        double radius = NonPlayerSkillRadius(player, (int)Math.Round(baseRadius), stats, spell: true, 11461, source.Effects.Stats);
        if (duration <= 0 || radius <= 0) return;
        var centre = source.Walk.Position(now);
        var zones = EnemySigils.GetValue(player.Area, _ => new());
        zones.RemoveAll(z => z.Until <= now || z.Source == source);
        uint id = player.TakeObjectId();
        var zone = new EnemySigil(source, player.Area, id, centre, now, radius, duration, stats);
        zones.Add(zone);
        var visual = new EffectObject(centre.X, centre.Y, "Metadata/Effects/Spells/circle_of_power/circle_of_power.ao");
        var instance = player.Instance;
        await SendWorldCreate(player, id, () => InstanceEntities.CreateObject(id,
            InstanceEntities.ObjectTypeHash(EffectObject.TypePath), visual.Blob()), null, wake: true, awaitBirth: false);
        _ = AreaFrames.Start(async () =>
        {
            await AreaDelay(player, duration);
            if (!CurrentGameWork) return;
            zones.Remove(zone);
            if (LiveAreaPlayer(player, instance) is { } peer) await SendWorldRemoval(peer, id, null);
        });
    }

    static DamagePacket EnemySigilBonus(Player player, SpawnedMonster attacker, DamagePacket hit, double now)
    {
        if (!attacker.Hostile || !EnemySigils.TryGetValue(player.Area, out var zones)) return hit;
        int min = 0, max = 0;
        int effect = attacker.Effects[Stat.BuffEffectOnSelfPlusPct];
        foreach (var zone in zones)
        {
            if (!zone.Source.CanFight(player) || !zone.Contains(attacker.Walk.Position(now), now)) continue;
            int high = ScaleReceivedBuff(zone.Stage * zone.Stats.GetValueOrDefault(Stat.CircleOfPowerMaxAddedLightningPerStage), effect);
            if (high <= max) continue;
            max = high;
            min = ScaleReceivedBuff(zone.Stage * zone.Stats.GetValueOrDefault(Stat.CircleOfPowerMinAddedLightningPerStage), effect);
        }
        return max > 0 ? hit.Add(DamagePacket.Of(DamageType.Lightning, min, max)) : hit;
    }

    static void SigilManaSpent(Player player, uint amount, double now)
    {
        if (amount > 0 && EnemySigils.TryGetValue(player.Area, out var zones))
            foreach (var zone in zones)
            {
                if (zone.Full || !zone.Source.CanFight(player) || !zone.Contains(player.Walk.Position(now), now)) continue;
                int cost = Math.Max(1, zone.Stats.GetValueOrDefault(Stat.BaseCircleOfPowerManaSpendPerUpgrade));
                zone.Mana += amount;
                if (zone.Mana < cost || now < zone.Next) continue;
                zone.Mana -= cost;
                zone.Stage++;
                zone.Next = now + 1;
            }
        if (amount == 0 || !TryZoneSpellArea(player, out var area)) return;
        if (area.Sigils.TryGetValue(player, out var own)) Charge(own);
        foreach (var companion in area.CompanionSigils.Values) Charge(companion);

        void Charge(SigilZone sigil)
        {
            if (!sigil.UsesOwnerMana || !sigil.Active(now) || sigil.Stages >= sigil.MaxStages || !ZoneReaches(sigil, player, now)) return;
            sigil.Mana = Math.Min((long)sigil.ManaPerStage * (sigil.MaxStages - sigil.Stages), sigil.Mana + amount);
            if (sigil.Mana < sigil.ManaPerStage || now < sigil.NextStage) return;
            sigil.Mana -= sigil.ManaPerStage;
            sigil.Stages++;
            sigil.NextStage = now + 1;
            UpdateZoneRecipients(sigil, now, changedStage: true);
        }
    }

    internal static double SigilEnemyDamageFactor(Player player, SpawnedMonster attacker, double now)
    {
        if (!attacker.Hostile || !TryZoneSpellArea(player, out var area) || (area.Sigils.Count == 0 && area.CompanionSigils.Count == 0)) return 1;
        int modifier = 0;
        var here = attacker.Walk.Position(now);
        foreach (var sigil in area.AllSigils)
            if (sigil.Stages >= sigil.MaxStages && sigil.Active(now) && sigil.Contains(here))
                modifier = Math.Min(modifier, sigil.EnemyDamage);
        return Math.Max(0, 1 + modifier / 100d);
    }

    static bool HasFrostShieldZones(Player player) =>
        TryZoneSpellArea(player, out var area) && (area.Shields.Count > 0 || area.CompanionShields.Count > 0);

    static int AbsorbFrostShield(Player player, (int X, int Y) here, (int X, int Y) enemy, int damage, double now) =>
        (int)AbsorbFrostShield(player, here, enemy, (long)damage, now);

    static long AbsorbFrostShield(Player player, (int X, int Y) here, (int X, int Y) enemy, long damage, double now)
    {
        if (damage <= 0 || !TryZoneSpellArea(player, out var area)) return damage;
        FrostShieldZone? best = null;
        int absorb = 0;
        foreach (var shield in area.Shields.Values.Concat(area.CompanionShields.Values))
        {
            if (!shield.Active(now) || shield.Life <= 0 || !shield.Contains(here)
                || shield.Companion is { } source && (!ReferenceEquals(source, shield.Owner.Companion) || source.Monster.Dead))
                continue;
            int percent = Math.Clamp(shield.Contains(enemy) ? shield.InsideAbsorb : shield.OutsideAbsorb, 0, 100);
            long shareOfHit = damage / 100 * percent + damage % 100 * percent / 100;
            int share = (int)Math.Min(shield.Life, shareOfHit);
            if (share > absorb) { best = shield; absorb = share; }
        }
        if (best is null) return damage;
        best.Life -= absorb;
        if (best.Life <= 0)
        {
            (best.Companion is null ? area.Shields : area.CompanionShields).Remove(best.Owner);
            EndZoneSpell(best, now);
        }
        return damage - absorb;
    }

    static int FrostShieldAbsorption(long damage, int percent, int remaining)
    {
        percent = Math.Clamp(percent, 0, 100);
        return (int)Math.Min(remaining, damage / 100 * percent + damage % 100 * percent / 100);
    }
}
