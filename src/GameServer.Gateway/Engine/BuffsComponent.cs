/// <summary>
/// Flags on a live <see cref="BuffInstance"/> matching native PoE <c>Buff + 0xd0</c> / <c>Buff + 0x118</c>
/// (<c>0x141e13b80</c>).
/// </summary>
[Flags]
public enum BuffFlags : byte
{
    None = 0,
    /// <summary>Buff is currently inactive/suppressed (<c>Buff+0xd0 bit 4 / 0x10</c>).</summary>
    Inactive = 1 << 0,
    /// <summary>Buff timer is paused (<c>Buff+0x118 == 4</c>).</summary>
    Paused = 1 << 1,
    /// <summary>Buff is marked for removal at the end of the current tick.</summary>
    Removed = 1 << 2,
    /// <summary>Hidden from client buff bar (server-only stat/effect buff).</summary>
    Hidden = 1 << 3,
    /// <summary>Buff is an aura source emitting to nearby entities.</summary>
    AuraSource = 1 << 4,
    /// <summary>Buff is a hostile debuff/ailment/curse.</summary>
    Debuff = 1 << 5,
    /// <summary>Buff has infinite duration (never expires by countdown).</summary>
    Infinite = 1 << 6,
}

/// <summary>
/// 1:1 port of a live Path of Exile <c>Buff</c> instance stored in <see cref="BuffsComponent"/>
/// (<c>0x141e13b80</c>: <c>+0x1c</c> TimeLeft, <c>+0x20</c> TimeScale, <c>+0xd0</c> flags, <c>+0x148</c> periodic effect).
/// </summary>
public sealed class BuffInstance
{
    public ushort DefinitionRow { get; }
    public uint SourceEntityId { get; }
    public ushort SourceSkill { get; }
    public ushort Tag { get; }
    public ushort InstanceId { get; internal set; }

    public float Duration { get; set; }
    public float TimeLeft { get; set; }
    public float TimeScale { get; set; } = 1f;
    public ushort Charges { get; set; } = 1;
    public ushort MaxCharges { get; set; } = 1;
    public BuffFlags Flags { get; set; }

    /// <summary>Optional stat modifiers granted by this buff while active.</summary>
    public StatsMap? GrantedStats { get; set; }

    /// <summary>Optional wire buff descriptor emitted to <see cref="AreaBuffs"/> when present.</summary>
    public Buff? WireBuff { get; set; }

    /// <summary>Optional periodic tick behavior (DoT, ignite, bleed, poison, regeneration, ground aura pulse).</summary>
    public Action<BuffInstance, float>? OnTick { get; set; }

    /// <summary>Optional callback invoked when this buff expires or is removed.</summary>
    public Action<BuffInstance>? OnExpire { get; set; }

    /// <summary>Optional module/owner source for unload cleanup.</summary>
    public object? Source { get; set; }

    public BuffInstance(ushort definitionRow, uint sourceEntityId = 0, ushort sourceSkill = 0,
        float duration = 0f, ushort tag = 0, BuffFlags flags = BuffFlags.None)
    {
        DefinitionRow = definitionRow;
        SourceEntityId = sourceEntityId;
        SourceSkill = sourceSkill;
        Tag = tag;
        Duration = duration;
        TimeLeft = duration;
        Flags = duration <= 0f ? (flags | BuffFlags.Infinite) : flags;
    }

    public bool IsActive => (Flags & (BuffFlags.Inactive | BuffFlags.Removed)) == 0;
    public bool IsRemoved => (Flags & BuffFlags.Removed) != 0;
    public bool IsInfinite => (Flags & BuffFlags.Infinite) != 0;
}

/// <summary>
/// 1:1 port of Path of Exile's native <c>Buffs</c> component (<c>ComponentId.Buffs = 12</c>,
/// <c>0x141e132a0</c>, <c>0x141e13b80</c>, <c>0x141e13c80</c>).
/// Owns a contiguous <c>List&lt;BuffInstance&gt;</c> (<c>Buffs + 0x160/+0x168</c>), steps countdowns and periodic
/// tick handlers every frame, compacts expired buffs in place, and notifies <see cref="StatsComponent"/> whenever
/// stat-granting buffs change.
/// </summary>
public sealed class BuffsComponent : Component
{
    public override ComponentId TypeId => ComponentId.Buffs;
    public override bool TicksPerFrame => true;

    readonly List<BuffInstance> active = [];
    ushort nextInstanceId = 1;
    bool iterating;
    bool statsDirty;

    /// <summary>Direct component-owned buff/debuff/charge state slots (eliminates ConditionalWeakTable/Store side-tables).</summary>
    public object? DebuffSetSlot;
    public object? MonsterBuffsSlot;
    public object? DebuffStepsSlot;
    public object? ChargeSessionSlot;

    // Single source of truth for monster ailment/DoT/curse/debuff state (lazily allocated on demand).
    public MonsterIgnites MonsterIgnites => monsterIgnites ??= new();
    MonsterIgnites? monsterIgnites;
    public MonsterIgnites MonsterBleeds => monsterBleeds ??= new();
    MonsterIgnites? monsterBleeds;
    public MonsterPoisons MonsterPoisons => monsterPoisons ??= new();
    MonsterPoisons? monsterPoisons;
    public MonsterIgnites MonsterDecay => monsterDecay ??= new();
    MonsterIgnites? monsterDecay;
    public MonsterIgnites MonsterHeraldBurns => monsterHeraldBurns ??= new();
    MonsterIgnites? monsterHeraldBurns;
    public MonsterElementalAilments MonsterAilments => monsterAilments ??= new();
    MonsterElementalAilments? monsterAilments;
    public SpiderWebState SpiderWebs => spiderWebs ??= new();
    SpiderWebState? spiderWebs;
    public MonsterCurses? MonsterCurses;
    public RuleAilments RuleAilments => ruleAilments ??= new();
    RuleAilments? ruleAilments;

    // Single source of truth for player ailment/flask/rage/degen/buff state (lazily allocated on demand).
    public PlayerElementalAilments PlayerElementalAilments => playerElementalAilments ??= new();
    PlayerElementalAilments? playerElementalAilments;
    public IncomingDamagingAilments IncomingAilments => incomingAilments ??= new();
    IncomingDamagingAilments? incomingAilments;
    public RageState Rage => rage ??= new();
    RageState? rage;
    public GracePeriod EntryProtection => entryProtection ??= new();
    GracePeriod? entryProtection;
    public Flasks.Effects? FlaskEffects;
    public UtilityFlasks.Effects UtilityFlaskEffects => utilityFlaskEffects ??= new();
    UtilityFlasks.Effects? utilityFlaskEffects;
    public Tinctures.Effects TinctureEffects => tinctureEffects ??= new();
    Tinctures.Effects? tinctureEffects;
    public UtilityFlasks.RecoveryDuringEffects RecoveryFlaskStats => recoveryFlaskStats ??= new();
    UtilityFlasks.RecoveryDuringEffects? recoveryFlaskStats;
    public StolenMods StolenMods => stolenMods ??= new();
    StolenMods? stolenMods;
    public PlayerDegens Degens => degens ??= new();
    PlayerDegens? degens;

    public IReadOnlyList<BuffInstance> Active => active;
    public int Count => active.Count;

    /// <summary>Synchronizes a wire-staged buff directly into this component without re-entering <see cref="AreaBuffs"/>.</summary>
    internal void SyncFromWire(Buff wire)
    {
        bool auraSource = wire.AuraSource;
        float duration = wire.U68 is uint bits ? BitConverter.UInt32BitsToSingle(bits) : 0f;
        float rate = wire.F6c ?? 1f;
        for (int i = 0; i < active.Count; i++)
        {
            var existing = active[i];
            if (existing.IsRemoved) continue;
            if (existing.DefinitionRow == wire.Row && existing.SourceEntityId == wire.Source
                && existing.Tag == wire.Tag && ((existing.Flags & BuffFlags.AuraSource) != 0) == auraSource)
            {
                existing.Duration = duration;
                existing.TimeLeft = duration;
                existing.TimeScale = rate;
                existing.WireBuff = wire;
                if (duration <= 0f) existing.Flags |= BuffFlags.Infinite;
                else existing.Flags &= ~BuffFlags.Infinite;
                return;
            }
        }
        var flags = auraSource ? BuffFlags.AuraSource : BuffFlags.None;
        var added = new BuffInstance(wire.Row, wire.Source, wire.SourceSkill, duration, wire.Tag, flags)
        {
            TimeScale = rate,
            WireBuff = wire,
            InstanceId = nextInstanceId++,
        };
        if (nextInstanceId == 0) nextInstanceId = 1;
        active.Add(added);
    }

    internal void ClearFromWire(ushort row, uint sourceEntityId, bool auraSource, ushort tag)
    {
        bool any = false;
        for (int i = 0; i < active.Count; i++)
        {
            var b = active[i];
            if (b.IsRemoved) continue;
            if (b.DefinitionRow == row && b.SourceEntityId == sourceEntityId && b.Tag == tag
                && ((b.Flags & BuffFlags.AuraSource) != 0) == auraSource)
            {
                b.Flags |= BuffFlags.Removed;
                any = true;
            }
        }
        if (any && !iterating) CompactRemoved();
    }

    /// <summary>True if buff changes since the last flush affected granted stats.</summary>
    public bool ConsumeStatsDirty()
    {
        if (!statsDirty) return false;
        statsDirty = false;
        return true;
    }

    public BuffInstance AddOrRefresh(BuffInstance buff)
    {
        for (int i = 0; i < active.Count; i++)
        {
            var existing = active[i];
            if (existing.IsRemoved) continue;
            if (existing.DefinitionRow == buff.DefinitionRow
                && existing.SourceEntityId == buff.SourceEntityId
                && existing.Tag == buff.Tag
                && ((existing.Flags & BuffFlags.AuraSource) == (buff.Flags & BuffFlags.AuraSource)))
            {
                existing.Duration = buff.Duration;
                existing.TimeLeft = buff.TimeLeft;
                existing.TimeScale = buff.TimeScale;
                existing.Charges = buff.Charges;
                existing.MaxCharges = buff.MaxCharges;
                existing.Flags = buff.Flags;
                existing.WireBuff = buff.WireBuff;
                existing.OnTick = buff.OnTick;
                existing.OnExpire = buff.OnExpire;
                if (!ReferenceEquals(existing.GrantedStats, buff.GrantedStats))
                {
                    existing.GrantedStats = buff.GrantedStats;
                    MarkStatsDirty();
                }
                SyncWire(existing);
                return existing;
            }
        }

        buff.InstanceId = nextInstanceId++;
        if (nextInstanceId == 0) nextInstanceId = 1;
        active.Add(buff);
        if (buff.GrantedStats is { OwnCount: > 0 }) MarkStatsDirty();
        SyncWire(buff);
        return buff;
    }

    public bool Remove(ushort definitionRow, uint sourceEntityId = 0, ushort tag = 0, bool auraSource = false)
    {
        bool any = false;
        for (int i = 0; i < active.Count; i++)
        {
            var b = active[i];
            if (b.IsRemoved) continue;
            if (b.DefinitionRow == definitionRow && b.SourceEntityId == sourceEntityId && b.Tag == tag
                && ((b.Flags & BuffFlags.AuraSource) != 0) == auraSource)
            {
                RetireBuff(b);
                any = true;
            }
        }
        if (any && !iterating) CompactRemoved();
        return any;
    }

    public bool HasBuff(ushort definitionRow)
    {
        for (int i = 0; i < active.Count; i++)
        {
            var b = active[i];
            if (b.IsActive && b.DefinitionRow == definitionRow) return true;
        }
        return false;
    }

    public BuffInstance? Find(ushort definitionRow, uint sourceEntityId = 0, ushort tag = 0)
    {
        for (int i = 0; i < active.Count; i++)
        {
            var b = active[i];
            if (b.IsActive && b.DefinitionRow == definitionRow
                && (sourceEntityId == 0 || b.SourceEntityId == sourceEntityId)
                && b.Tag == tag)
                return b;
        }
        return null;
    }

    /// <summary>
    /// Native <c>Buffs::Update</c> (<c>0x141e13c80</c> → <c>0x141e13b80</c>): ticks every active buff's remaining
    /// duration and periodic effect, expiring and compacting dead buffs in place.
    /// </summary>
    public override void Update(float dt)
    {
        if (active.Count == 0 || dt <= 0f) return;

        bool anyRemoved = false;
        iterating = true;
        try
        {
            int count = active.Count;
            for (int i = 0; i < count; i++)
            {
                var buff = active[i];
                if (!buff.IsActive || (buff.Flags & BuffFlags.Paused) != 0) continue;

                float effectiveDt = buff.TimeScale * dt;
                buff.OnTick?.Invoke(buff, effectiveDt);
                if (buff.IsRemoved) { anyRemoved = true; continue; }

                if (!buff.IsInfinite)
                {
                    buff.TimeLeft -= effectiveDt;
                    if (buff.TimeLeft <= 0f)
                    {
                        buff.TimeLeft = 0f;
                        RetireBuff(buff);
                        anyRemoved = true;
                    }
                }
            }
        }
        finally
        {
            iterating = false;
        }

        if (anyRemoved) CompactRemoved();
    }

    public void Drop(object source)
    {
        bool any = false;
        for (int i = 0; i < active.Count; i++)
        {
            var b = active[i];
            if (!b.IsRemoved && ReferenceEquals(b.Source, source))
            {
                RetireBuff(b);
                any = true;
            }
        }
        if (any && !iterating) CompactRemoved();
    }

    public override void OnDestroy()
    {
        for (int i = 0; i < active.Count; i++)
        {
            var b = active[i];
            if (!b.IsRemoved)
            {
                b.Flags |= BuffFlags.Removed;
                b.OnExpire?.Invoke(b);
            }
        }
        active.Clear();
    }

    void RetireBuff(BuffInstance buff)
    {
        if (buff.IsRemoved) return;
        buff.Flags |= BuffFlags.Removed;
        if (buff.GrantedStats is { OwnCount: > 0 }) MarkStatsDirty();
        if (buff.WireBuff is { } wire && Owner?.World is { } world)
            world.Buffs.Clear(Owner.Id, wire.Row, wire.Source, wire.AuraSource, wire.Tag);
        buff.OnExpire?.Invoke(buff);
    }

    void SyncWire(BuffInstance buff)
    {
        if (buff.WireBuff is { } wire && Owner?.World is { } world)
            world.Buffs.Set(Owner.Id, wire);
    }

    void MarkStatsDirty()
    {
        statsDirty = true;
        if (Owner?.Stats is { } stats) stats.Dirty = true;
    }

    void CompactRemoved()
    {
        int write = 0;
        int n = active.Count;
        for (int i = 0; i < n; i++)
        {
            var b = active[i];
            if (b.IsRemoved) continue;
            if (write != i) active[write] = b;
            write++;
        }
        if (write < n) active.RemoveRange(write, n - write);
    }
}
