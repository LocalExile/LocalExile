using GameServer.Core.Protocol.Instance;

/// <summary>Host-owned, callback-free golem state survives Game replacement; guarded by the area's Monsters lock.</summary>
public sealed class GolemState
{
    public sealed record MinionResourceSnapshot(uint Life, double LifeRegeneration, EnergyShield.Snapshot EnergyShield);
    public sealed record Saved(string Effect, ushort Skill, double Life = 1, double ReviveSeconds = 0,
        double SummonedSecondsRemaining = 0, MinionResourceSnapshot? Resources = null, uint? Host = null, int? Socket = null);
    public sealed class Golem(uint id, SpawnedMonster monster, GolemCatalog.Definition definition, ushort source,
        GemSourceLifetimes.SourceLifetime? gemSource = null)
    {
        public uint Id = id;
        public SpawnedMonster Monster = monster;
        public GolemCatalog.Definition Definition = definition;
        public ushort Source = source;
        public readonly GemSourceLifetimes.SourceLifetime? GemSource = gemSource;
        public int GemLevel, Quality, Limit;
        public double? BaseLifeOverride;
        public MonsterModSet InheritedMods = MonsterModSet.None;
        public object? SourceIdentity;
        public Dictionary<uint, int> RetainedSkillStats = [];
        public double SummonedAt, NextMove, LastStep, ReviveAt = double.PositiveInfinity;
        public bool RestoredInArea;
        public double FreshMeatUntil;
        public double RaisedAdrenalineUntil;
        public double OnslaughtUntil;
        public double UnholyMightUntil;
        public double Regeneration;
        public double RagingSpiritSelfDamageCarry;
        public double PoisonChaosCarry, PoisonNonChaosCarry;
        public double DeathsOathFrom, DeathsOathUntil, DeathsOathDps, DeathsOathCarry;
        public Flasks.Effects? RecoveryFlasks;
        public UtilityFlasks.Effects? UtilityFlasks;
        public StolenMods? LinkedModifiers;
        public Dictionary<int, Queue<double>>? RecentSkillIgnites;
        public Queue<double>? RecentShockedKills;
        public readonly EnergyShield ShieldPool = new();
        public uint Shield => ShieldPool.Current;
        public double PiousGroundUntil = double.NegativeInfinity;
        public uint MaximumShield => ShieldPool.Maximum;
        public int Combo;
        public uint Target;
        public readonly Dictionary<uint, double> Taunts = [];
        public GameServer.Core.World.DamageType? LastPrismaticElement;
        public bool CorpseEmpowered;
        public bool DeathBurstDone, DeathEffectsApplied;
        public double WrathUntil, NextOrb;
        public int InputHash;
        public Dictionary<uint, int> Own = [], OwnerBuff = [], Player = [];
        public Dictionary<uint, int> Auras = [], Utility = [];
        public readonly Dictionary<ushort, ushort> UtilityBuffs = [];
        public ushort SpectreBuff;
        public double ItemShockedGroundReadyAt;
        public double LastShockedEnemyAt = double.NegativeInfinity;
        public double RecallUntil, RecallRate, BlockedAt = double.NegativeInfinity;
        public double SuppressedAt = double.NegativeInfinity;
        public double LastNonCriticalHitAt = double.NegativeInfinity;
        public Dictionary<byte, Item> Equipment = [];
        public bool AnimatedLingeringBlade;
        public Dictionary<uint, int> Gear = [];
        public SkillCatalog.Unarmed? Weapon;
        public Item? SkeletonWeapon;
        public double HolyRegenerationSince, HolyRegenerationUntil, HolyRegenerationPerSecond;
        public readonly Dictionary<int, Queue<double>> Charges = [];
        public Charges.State? CombatCharges;
        public bool ChargesFollowOwner;
        public SoulEaterState? DevouredSouls;
        public double LastDevouredCorpseAt = double.NegativeInfinity;
        public IReadOnlyList<GrantedSkill> Skills = [];
        public IReadOnlyList<Ability> Abilities = [];
        public Action? Pending;
        public Action? Repeat;
        public readonly List<Hazard> Hazards = [];
        public readonly List<Pulse> Pulses = [];
    }
    public sealed record Ability(int Effect, ushort Skill, string Id, MonsterAttack Attack,
        IReadOnlyDictionary<uint, int> Stats, double Radius, double Cooldown, int Uses, double Contact,
        SkillCatalog.MonsterProjectileInfo? Projectile = null, int Crit = 0)
    {
        public GameServer.Core.World.DamageType? RandomAddedElement { get; init; }
        public int? WeaponRollSeed { get; init; }
        public int? RepeatCriticalRoll { get; init; }
        public int RepeatDoubleDamageChance { get; init; }
    }
    public sealed record Action(Ability Ability, uint Target, SpawnedMonster? Victim, (int X, int Y) Aim, double ContactAt, int Generation)
    {
        public bool Started;
        public bool WarpArrival;
        public double At = ContactAt;
        public Ability? Original;
        public int RepeatIndex, RepeatsRemaining;
        public (int X, int Y) RepeatInitialAim;
        public uint[]? RepeatTargets;
        public uint RepeatSeed;
        public int? RepeatCriticalRoll;
        public double UseDamageMore = 1, UseAilmentMore = 1;
    }
    public sealed record Hazard(int Effect, (int X, int Y) At, double Until, double Radius, double DamagePerSecond,
        GameServer.Core.World.DamageType Type, bool Follows = false, bool Wither = false,
        double UnitDamagePerSecond = 0, int NormalDamageIncrease = 0)
    {
        public double LastAt, NextDischarge;
        public uint? Object;
        public readonly Dictionary<uint, double> Carry = [];
        public readonly Dictionary<uint, double> DamageCarry = [];
    }
    public sealed record Incoming(uint Enemy, SpawnedMonster Monster, Golem Target, MonsterAttack Attack, int Generation)
    {
        public bool Started;
        public double ContactAt;
    }

    public sealed record Pulse(Ability Ability, (int X, int Y) At, double Until, double Interval, bool Follows = false, bool Once = false)
    {
        public double Next;
        public double DamageMultiplier { get; init; } = 1;
        public readonly HashSet<uint> Hit = [];
    }

    public readonly Dictionary<uint, Golem> All = [];
    public readonly List<Incoming> IncomingHits = [];
    public readonly Dictionary<ushort, (uint Source, ushort Instance)> Buffs = [];
    public readonly Dictionary<uint, int> OwnerStats = [];
    public bool Restored;
    public double LastSummoned = double.NegativeInfinity;
    public long Version;
    public double RefreshAt;

    public Golem? Replacement(string kind, int limit) => All.Values.Count(g => !g.Monster.Dead) < limit ? null
        : All.Values.Where(g => !g.Monster.Dead).OrderBy(g => g.Definition.Kind == kind ? 0 : 1).ThenBy(g => g.SummonedAt).FirstOrDefault();
}

public sealed partial class Player
{
    GolemState? golems;
    public GolemState Golems => System.Threading.LazyInitializer.EnsureInitialized(ref golems);
}
