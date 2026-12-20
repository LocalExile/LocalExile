using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public sealed class PlacedSkills
{
    public sealed record DamageProfile(DamagePacket Hit, MonsterIgnites.Settings Ignite,
        MonsterIgnites.Settings Bleed, MonsterPoisons.Settings Poison);
    public sealed record DamageSnapshot(DamageProfile Normal, DamageProfile Blinded,
        IReadOnlyDictionary<uint, int> Caster, bool Spell)
    {
        public SpiderDamageSource? Spider { get; init; }
        public IReadOnlyDictionary<uint, int>? WeaponLocal { get; init; }
        // Recomputed placement-time profile with extra raw Chaos damage before conversion and scaling (Dark Bargain's
        // sacrificed life). Kept as a delegate so the Game module owns the hit/ailment calculation.
        public Func<long, DamageProfile>? NormalWithBaseChaos { get; init; }
        public Func<long, DamageProfile>? BlindedWithBaseChaos { get; init; }
        public Func<bool, long, long, DamageProfile>? RecomputeProfile { get; init; }
    }

    public sealed record Placed(uint Id, ushort Skill, int Effect, (int X, int Y) At, bool Mine,
        double Armed, double Until, DamagePacket Damage, IReadOnlyDictionary<uint, int> Own,
        int Flat, int Percent, bool ReservesLife, int Efficiency)
    {
        // A placed proxy movement skill relocates the device; update the live placement in place so every
        // range/cleanup/rearm path sees the landing cell.
        public (int X, int Y) At { get; set; } = At;
        public DamageSnapshot? Offense { get; init; }
        public GemSourceLifetimes.SourceLifetime? Source { get; init; }
        public double EffectDurationSeconds { get; init; }
        public GrantedSkill? TrapPayload { get; init; }
        public double OuterDeviceDamageMore { get; init; } = 1;
        public long OwnerMineManaEfficiencyAtPlacement { get; init; }
        public long OwnerMineManaEfficiencyChange;
        public double DetonateAt = double.PositiveInfinity;
        public bool SkitterTriggered;
        // Tremor Rod: how often the mine re-arms after a detonation by its owner, and how often it has done so.
        public int ExtraUses { get; init; }
        public int ExtraUsesTaken;
        // The mine has landed before and now arms again, so its next landing shows the arming only.
        public bool Rearmed;
        public bool VaalPayloadUsed;
        public double VaalPreventionSeconds { get; init; }
        public int VaalTemptationPerMinute { get; init; }
        // The more-damage factor of the Vaal use that placed the device.
        public double VaalDamageMore { get; init; } = 1;
        public int TrapRepeatChance { get; init; }
        // Nonzero from the first successful repeat roll until this trap is retired.
        public double TrapRearmAt;
        public int Chain;
        // The detonation sequence that set the mine off last (PlacedSkills.Sequences numbers them); it stays when the mine arms again.
        public int Sequence;
        // Two active sequences may use different Detonate Mines gems.
        public (int SpeedPct, int RadiusPct) DetonationBonus;
        public double LandAt;
        public double TrapProtectedUntil { get; init; }
        public double PlacedAt { get; init; }
        public bool Landed = true;
        // How near a hostile monster sets a trap off, in cells (the Game module's TrapTriggerRadius).
        public double TriggerRadius = 10;
        public bool EnemiesCanTrigger { get; init; } = true;
    }
    public readonly Dictionary<uint, Placed> All = [];
    public sealed record Ground(uint Object, ushort Source, (int X, int Y) At, double Radius,
        double DamagePerSecond, double Until, double Created)
    {
        public volatile bool Cancelled;
    }
    public readonly List<Ground> Grounds = [];
    // Traps and mines that have gone off, until their object is removed (the Game module's RetirePlacedLocked).
    public readonly List<(uint Object, double At)> Leaving = [];
    public double NextSkitter;
    public double NextChain;
    public int Chain;
    public int TriggeredInChain;
    public int Sequences;
    public bool Dirty;
    public bool DetonationPublished;
    public static int Reserved(CharacterStats.Pools pools, IEnumerable<Placed> all, bool life) =>
        AuraCatalog.RequiredPlaced(pools, all, life);
}

public sealed partial class Player
{
    PlacedSkills? placedSkills;
    public PlacedSkills Placed => System.Threading.LazyInitializer.EnsureInitialized(ref placedSkills);
}
