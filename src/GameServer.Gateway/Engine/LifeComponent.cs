using GameServer.Core.Protocol.Instance;

/// <summary>
/// Embedded resource pool matching Path of Exile's native <c>Life</c> pool structs
/// (<c>LifePool</c> at <c>+0x178</c> <c>0x141e71410</c>, <c>ManaPool</c> at <c>+0x1c8</c> <c>0x141e73140</c>,
/// <c>EnergyShieldPool</c> at <c>+0x210</c> <c>0x141e71a20</c>, <c>ReservedTotal</c> <c>0x1401f2340</c>).
/// </summary>
public struct ResourcePool
{
    public uint Max;
    public uint Current;
    public uint ReservedFlat;
    public ushort ReservedPercentBp; // 0..10000 basis points (0x1401f2340: ceil(bp * max * 0.0001f) + flat)
    public double Fractional;
    public double RegenPerSecond;
    public double DegenPerSecond;
    public double RechargeRatePerSecond;
    public double RechargeDelaySeconds;
    public double TimeSinceDamaged;
    public bool Recharging;
    public byte DirtyReason;
    public bool Dirty;

    public const byte NoReason = 0xff;

    /// <summary>1:1 port of <c>ResourcePool::ReservedTotal</c> (<c>0x1401f2340</c>).</summary>
    public readonly uint ReservedTotal
    {
        get
        {
            uint pct = ReservedPercentBp == 0 || Max == 0
                ? 0u
                : (uint)MathF.Ceiling(ReservedPercentBp * (float)Max * 0.0001f);
            ulong sum = (ulong)pct + ReservedFlat;
            return sum >= Max ? Max : (uint)sum;
        }
    }

    public readonly uint UnreservedMax => Max > ReservedTotal ? Max - ReservedTotal : 0u;

    /// <summary>1:1 port of <c>Life::ModifyPool</c> (<c>0x141e6fe80</c>).</summary>
    public bool SetCurrent(uint value, byte reason, bool clampToUnreserved = true)
    {
        if (clampToUnreserved)
        {
            uint cap = UnreservedMax;
            if (value > cap) value = cap;
        }
        if (value == Current) return false;
        Current = value;
        MarkDirty(reason);
        return true;
    }

    public bool ApplyDelta(double delta, byte reason)
    {
        if (delta == 0) return false;
        double exact = Current + Fractional + delta;
        uint cap = UnreservedMax;
        if (exact >= cap)
        {
            Fractional = 0;
            return SetCurrent(cap, reason);
        }
        if (exact <= 0)
        {
            Fractional = 0;
            return SetCurrent(0, reason);
        }
        uint whole = (uint)Math.Floor(exact);
        Fractional = exact - whole;
        return SetCurrent(whole, reason);
    }

    public void MarkDirty(byte reason)
    {
        Dirty = true;
        if (DirtyReason == NoReason || ReasonPriority(reason) >= ReasonPriority(DirtyReason))
            DirtyReason = reason;
    }

    public void ClearDirty()
    {
        Dirty = false;
        DirtyReason = NoReason;
    }

    static int ReasonPriority(byte reason) => reason switch
    {
        InstanceProtocol.LifeReasonCull => 4,
        InstanceProtocol.LifeReasonHit => 3,
        InstanceProtocol.LifeReasonDegen => 2,
        InstanceProtocol.LifeReasonClamp => 1,
        InstanceProtocol.LifeReasonCost => 0,
        _ => 2,
    };
}

/// <summary>
/// 1:1 port of Path of Exile's native <c>Life</c> component (<c>ComponentId.Life = 11</c>,
/// <c>0x141e6d6b0</c>, <c>0x141e6fe80</c>, <c>0x141e70550</c>, <c>0x141e70730</c>,
/// <c>0x141e71410</c>, <c>0x141e71a20</c>, <c>0x141e73140</c>, <c>0x141e718c0</c>).
/// Single source of truth for Life, Mana, Energy Shield, reservations, fractional burn/regen, and death state on
/// every living <see cref="Entity"/> (Players, Monsters, Minions, Totems).
/// </summary>
public sealed class LifeComponent : Component
{
    public override ComponentId TypeId => ComponentId.Life;
    public override bool TicksPerFrame => true;

    public bool EnableNativePoolTick { get; set; }

    public ResourcePool Life;
    public ResourcePool Mana;
    public ResourcePool EnergyShield;

    // Single source of truth for player pools, caps, and reservation counters on LifeComponent.
    public CharacterStats.Pools Pools = new(1, 50, 40, 2, 0);
    public int PlayerLifeCap = int.MaxValue;
    public int TemporarySkillLifeReserved;
    public int DissolutionLifeReserved;

    // Single source of truth for fractional DoT/regen & death/wire tracking (previously duplicated on Player/SpawnedMonster).
    public double BurnFractional;
    public double RegenFractional;
    public double? LastLifeEndedAt;
    public uint PreviousLife;
    public bool LifeAheadOfWire;
    public bool Dead;

    // Component-owned wire replication baseline & intrusive dirty tracking (zero AreaLife side-dictionaries).
    internal uint WireLifeCurrent, WireLifeReserved, WireManaCurrent, WireManaReserved, WireEsCurrent;
    internal ushort WireLifeReservedBp, WireManaReservedBp;
    internal bool WireLifeSent, WireManaSent, WireEsSent;
    internal byte WireDirtyFlags;
    internal byte WireLifeReason = ResourcePool.NoReason;
    internal byte WireManaReason = ResourcePool.NoReason;
    internal byte WireEsReason = ResourcePool.NoReason;
    internal bool InWireDirtyList;

    internal Player? PlayerSession;

    internal void ResetWireBaseline()
    {
        WireLifeSent = WireManaSent = WireEsSent = false;
        WireDirtyFlags = 0;
        WireLifeReason = WireManaReason = WireEsReason = ResourcePool.NoReason;
        InWireDirtyList = false;
    }

    public override void OnDestroy() => ResetWireBaseline();

    public bool IsDead => Dead || Life.Current == 0;
    public bool AnyDirty => Life.Dirty || Mana.Dirty || EnergyShield.Dirty;

    /// <summary>Native <c>Life::OnPoolEmptied</c> (<c>+0x118</c>).</summary>
    public Action<Entity>? OnDeath;

    /// <summary>Native <c>Life::OnPoolChanged</c> (<c>+0xf0</c>).</summary>
    public Action<Entity, byte>? OnPoolChanged;

    /// <summary>Native <c>Life::OnDamageTaken</c> (<c>0x141e70550</c>, fires when <c>new &lt; old &amp;&amp; (reason &amp; 0xfd) == 0</c>).</summary>
    public Action<Entity, uint, byte>? OnDamageTaken;

    public LifeComponent(uint maxLife = 1, uint maxMana = 0, uint maxEs = 0, uint initialLife = uint.MaxValue)
    {
        uint startLife = initialLife == uint.MaxValue ? maxLife : initialLife;
        Life = new ResourcePool { Max = maxLife, Current = startLife, DirtyReason = ResourcePool.NoReason };
        Mana = new ResourcePool { Max = maxMana, Current = maxMana, DirtyReason = ResourcePool.NoReason };
        EnergyShield = new ResourcePool { Max = maxEs, Current = maxEs, DirtyReason = ResourcePool.NoReason };
    }

    /// <summary>Sets Life directly with exact native <c>0x141e70550</c> damage-taken detection.</summary>
    public bool SetLife(uint value, byte reason = InstanceProtocol.LifeReasonHit, bool clampToUnreserved = false)
    {
        uint old = Life.Current;
        if (!Life.SetCurrent(value, reason, clampToUnreserved)) return false;
        PreviousLife = old;
        if (value < old && (reason & 0xfd) == 0)
        {
            NotifyDamaged();
            if (Owner is not null) OnDamageTaken?.Invoke(Owner, old - value, reason);
        }
        if (Owner is not null) OnPoolChanged?.Invoke(Owner, AreaLife.LifePool);
        if (Life.Current == 0 && Owner is not null) OnDeath?.Invoke(Owner);
        return true;
    }

    double monsterRecoveryAccum;

    /// <summary>
    /// Native <c>Life::Update</c> (<c>0x141e70730</c>): skips when dead, paused, or frozen-in-time (stat <c>0x1ede</c>),
    /// ticks per-monster 0.5 s regeneration/ES/ward recovery natively on awake monsters, and steps embedded
    /// Life (<c>0x141e71410</c>), Energy Shield (<c>0x141e71a20</c>), and Mana (<c>0x141e73140</c>) pools.
    /// </summary>
    public override void Update(float dt)
    {
        if (Dead || Life.Current == 0 || dt <= 0f || Owner is null) return;
        if (World.IsPaused) return;
        if (Owner.MonsterComp is not null && World.MonsterRecoveryStep is { } monsterStep)
        {
            monsterRecoveryAccum += dt;
            if (monsterRecoveryAccum >= 0.5)
            {
                double elapsed = monsterRecoveryAccum;
                monsterRecoveryAccum = 0;
                monsterStep(Owner, elapsed, World.Time);
            }
        }
        if (!EnableNativePoolTick) return;
        if (Owner.Stats is { } stats && stats.GetStat(0x1ede) != 0) return;

        double lifeNet = Life.RegenPerSecond - Life.DegenPerSecond;
        if (lifeNet != 0)
        {
            byte reason = lifeNet < 0 ? InstanceProtocol.LifeReasonDegen : InstanceProtocol.LifeReasonCost;
            if (Life.ApplyDelta(lifeNet * dt, reason))
                OnPoolChanged?.Invoke(Owner, AreaLife.LifePool);
        }

        if (EnergyShield.Max > 0)
        {
            EnergyShield.TimeSinceDamaged += dt;
            if (!EnergyShield.Recharging && EnergyShield.RechargeRatePerSecond > 0
                && EnergyShield.Current < EnergyShield.UnreservedMax
                && EnergyShield.TimeSinceDamaged >= EnergyShield.RechargeDelaySeconds)
            {
                EnergyShield.Recharging = true;
            }
            double esNet = EnergyShield.RegenPerSecond - EnergyShield.DegenPerSecond
                + (EnergyShield.Recharging ? EnergyShield.RechargeRatePerSecond : 0);
            if (esNet != 0)
            {
                byte reason = esNet < 0 ? InstanceProtocol.LifeReasonDegen : InstanceProtocol.LifeReasonCost;
                if (EnergyShield.ApplyDelta(esNet * dt, reason))
                    OnPoolChanged?.Invoke(Owner, AreaLife.EnergyShieldPool);
            }
            if (EnergyShield.Current >= EnergyShield.UnreservedMax)
                EnergyShield.Recharging = false;
        }

        if (Mana.Max > 0)
        {
            double manaNet = Mana.RegenPerSecond - Mana.DegenPerSecond;
            if (manaNet != 0)
            {
                byte reason = manaNet < 0 ? InstanceProtocol.LifeReasonDegen : InstanceProtocol.LifeReasonCost;
                if (Mana.ApplyDelta(manaNet * dt, reason))
                    OnPoolChanged?.Invoke(Owner, AreaLife.ManaPool);
            }
        }

        if (Life.Current == 0)
            OnDeath?.Invoke(Owner);
    }

    public void NotifyDamaged()
    {
        EnergyShield.TimeSinceDamaged = 0;
        EnergyShield.Recharging = false;
    }
}
