using GameServer.Core.Protocol.Instance;

/// <summary>
/// 1:1 port of Path of Exile's native <c>ActiveSkillInstance</c> (<c>0x141eedc30</c>).
/// Owns a <see cref="StatsMap"/> whose <see cref="StatsMap.Parent"/> points directly at the owning entity's
/// <see cref="StatsComponent.Map"/> (<c>0x1421ca070</c>), storing only local gem/support overrides and receiving
/// shadow-pruned dirty notifications (<c>0x1424d66d0</c>).
/// Supports sparse <c>0x01b4</c> wire stat delta emission without materializing full 450-entry arrays on untouched skills.
/// </summary>
public sealed class ActiveSkillInstance : IStatsListener
{
    public ushort SkillId { get; }
    public int GrantedEffectRow { get; set; }
    public int Level { get; set; }
    public int Quality { get; set; }
    public uint GemItemId { get; set; }
    public bool Enabled { get; set; } = true;

    /// <summary>Skill-local <see cref="StatsMap"/> parented directly to <see cref="StatsComponent.Map"/>.</summary>
    public StatsMap Stats { get; }

    /// <summary>Cooldown remaining in seconds (decremented by <see cref="ActorComponent.Update(float)"/>).</summary>
    public float CooldownRemaining { get; set; }

    /// <summary>Current cooldown/trap/mine/guard charges available.</summary>
    public int CurrentCharges { get; set; } = 1;

    /// <summary>Maximum cooldown charges.</summary>
    public int MaxCharges { get; set; } = 1;

    /// <summary>Vaal souls stored for this skill.</summary>
    public int VaalSouls { get; set; }

    /// <summary>Vaal stored uses available.</summary>
    public int VaalStoredUses { get; set; }

    /// <summary>Number of currently deployed objects (totems/traps/mines/minions) owned by this skill.</summary>
    public int DeployedCount { get; set; }

    /// <summary>True when a parent or local stat change invalidated this skill's derived values or wire stats.</summary>
    public bool Dirty { get; set; } = true;

    /// <summary>Last sent wire <see cref="GrantedSkill"/> snapshot for sparse <c>0x01b4</c> delta diffing.</summary>
    public GrantedSkill? LastWireSkill { get; set; }

    /// <summary>Exact sorted set of parent stat IDs read when computing this skill's local overrides.</summary>
    public uint[] ReadParentKeys { get; set; } = [];

    /// <summary>Accumulated changed parent stat IDs since last wire sync (for sparse <c>0x01b4</c> emission).</summary>
    readonly List<uint> pendingWireKeys = [];

    public ActiveSkillInstance(ushort skillId, int grantedEffectRow, StatsMap? parentStats = null)
    {
        SkillId = skillId;
        GrantedEffectRow = grantedEffectRow;
        Stats = new StatsMap(16, parentStats, subscribeToParent: parentStats is not null);
        Stats.AddListener(this);
    }

    public void RebindParent(StatsMap? parentStats)
    {
        Stats.SetParent(parentStats, subscribe: parentStats is not null);
        Dirty = true;
    }

    public void Dispose()
    {
        Stats.RemoveListener(this);
        Stats.DetachParentListener();
    }

    void IStatsListener.OnStatChanged(StatsMap source, uint statId)
    {
        if (ReadParentKeys.Length == 0 || Array.BinarySearch(ReadParentKeys, statId) >= 0)
            Dirty = true;
        pendingWireKeys.Add(statId);
    }

    void IStatsListener.OnStatsBatchChanged(StatsMap source, ReadOnlySpan<uint> changedKeys)
    {
        if (ReadParentKeys.Length == 0 || StatsMap.IntersectsSorted(ReadParentKeys, changedKeys))
            Dirty = true;
        for (int i = 0; i < changedKeys.Length; i++)
            pendingWireKeys.Add(changedKeys[i]);
    }

    /// <summary>
    /// Emits sparse <c>0x01b4</c> stat deltas directly from <see cref="pendingWireKeys"/> + <see cref="Stats"/>
    /// without allocating a full 450-entry merged array for untouched skills.
    /// </summary>
    public bool TryTakeSparseWireDeltas(List<(uint Key, int Value)> destination)
    {
        destination.Clear();
        if (pendingWireKeys.Count == 0) return false;
        if (pendingWireKeys.Count > 1) pendingWireKeys.Sort();
        uint prev = uint.MaxValue;
        for (int i = 0; i < pendingWireKeys.Count; i++)
        {
            uint k = pendingWireKeys[i];
            if (i > 0 && k == prev) continue;
            prev = k;
            destination.Add((k, Stats.GetStat(k)));
        }
        pendingWireKeys.Clear();
        return destination.Count > 0;
    }

    public void ClearPendingWireDeltas() => pendingWireKeys.Clear();
}

/// <summary>
/// 1:1 port of Path of Exile's native <c>ActiveSkillManager</c> (<c>0x141eedc30</c>, owned by <see cref="ActorComponent"/>).
/// Holds the entity's persistent <see cref="ActiveSkillInstance"/> list, manages cooldown recovery, and propagates
/// parent <see cref="StatsMap"/> rebinding.
/// </summary>
public sealed class ActiveSkillManager
{
    readonly List<ActiveSkillInstance> skills = [];
    readonly Dictionary<ushort, ActiveSkillInstance> byId = [];

    public IReadOnlyList<ActiveSkillInstance> All => skills;
    public int Count => skills.Count;

    public ActiveSkillInstance? Find(ushort skillId) => byId.TryGetValue(skillId, out var s) ? s : null;

    public ActiveSkillInstance GetOrAdd(ushort skillId, int grantedEffectRow, StatsMap? parentStats)
    {
        if (byId.TryGetValue(skillId, out var existing))
        {
            existing.GrantedEffectRow = grantedEffectRow;
            return existing;
        }
        var created = new ActiveSkillInstance(skillId, grantedEffectRow, parentStats);
        skills.Add(created);
        byId[skillId] = created;
        return created;
    }

    public bool Remove(ushort skillId)
    {
        if (!byId.Remove(skillId, out var removed)) return false;
        removed.Dispose();
        skills.Remove(removed);
        return true;
    }

    public void RebindParentStats(StatsMap? parentStats)
    {
        for (int i = 0; i < skills.Count; i++)
            skills[i].RebindParent(parentStats);
    }

    public void UpdateCooldowns(float dt)
    {
        if (skills.Count == 0 || dt <= 0f) return;
        for (int i = 0; i < skills.Count; i++)
        {
            var s = skills[i];
            if (s.CooldownRemaining > 0f)
            {
                s.CooldownRemaining -= dt;
                if (s.CooldownRemaining <= 0f)
                {
                    s.CooldownRemaining = 0f;
                    if (s.CurrentCharges < s.MaxCharges)
                        s.CurrentCharges++;
                }
            }
        }
    }

    public void Clear()
    {
        for (int i = 0; i < skills.Count; i++)
            skills[i].Dispose();
        skills.Clear();
        byId.Clear();
    }
}

/// <summary>Native PoE <c>Actor::Action</c> kinds (<c>0x141e94900</c> / <c>0x141e957f0</c>).</summary>
public enum ActorActionKind : byte
{
    None = 0,
    Move = 1,
    Melee = 2,
    Skill = 3,
    Channel = 4,
    Travel = 5,
    Triggered = 6,
}

/// <summary>
/// Represents an active or queued action on an <see cref="ActorComponent"/>
/// (mirrors native <c>Actor + 0x1b0</c> active action &amp; <c>Actor + 0x1c0</c> queued action in <c>0x141e94900</c>/<c>0x141e957f0</c>).
/// </summary>
public sealed class ActorActionState
{
    public ActorActionKind Kind { get; init; } = ActorActionKind.Skill;
    public ushort ActionId { get; init; }
    public ushort SkillId { get; init; }
    public uint TargetEntityId { get; set; }
    public int TargetX { get; set; }
    public int TargetY { get; set; }
    public float Elapsed { get; set; }
    public float Duration { get; set; }
    public float ContactAt { get; set; }
    public bool ContactFired { get; set; }
    public bool Channelled { get; init; }
    public float ChannelPulseInterval { get; set; } = 0.25f; // matches 0.25f in Actor::Update (0x141e957f0)
    public float ChannelPulseAccumulator { get; set; }
    public float QueuedRemaining { get; set; } = 0.4f;       // matches 400ms queued action window in Actor::StepAction (0x141e94900)
    public Action<Entity, ActorActionState>? OnContact { get; init; }
    public Action<Entity, ActorActionState>? OnChannelPulse { get; init; }
    public Action<Entity, ActorActionState>? OnComplete { get; init; }
}

/// <summary>
/// 1:1 port of Path of Exile's native <c>Actor</c> / <c>ClientActor</c> component
/// (<c>ComponentId.Actor = 35</c>, <c>0x141e8e760</c>, <c>0x141e957f0</c>, <c>0x1421991d0</c>).
/// Owns <see cref="Skills"/> (<see cref="ActiveSkillManager"/>), active action execution (<see cref="CurrentAction"/>),
/// action cooldown/recovery timers, and deployed entity tracking.
/// </summary>
public sealed class ActorComponent : Component
{
    public override ComponentId TypeId => ComponentId.Actor;
    public override bool TicksPerFrame => true;

    public readonly ActiveSkillManager Skills = new();

    /// <summary>Currently executing action (<c>Actor + 0x1b0</c>).</summary>
    public ActorActionState? CurrentAction { get; private set; }

    /// <summary>Queued next action (<c>Actor + 0x1c0</c>, expires after 400 ms if unpromoted, <c>0x141e94900</c>).</summary>
    public ActorActionState? QueuedAction { get; private set; }

    /// <summary>Next monotonically assigned wire action ID.</summary>
    public ushort NextActionId { get; private set; } = 1;

    /// <summary>Action flags (<c>Actor + 0x218</c>).</summary>
    public uint ActionFlags { get; set; }

    /// <summary>Remaining stun/freeze/lockout recovery time (<c>Actor + 0x284</c>).</summary>
    public float RecoveryRemaining { get; set; }

    /// <summary>Core player skill/aura/cooldown state owned directly by this Actor component.</summary>
    public readonly Dictionary<ushort, AuraCatalog.Aura> Auras = [];
    public bool AuraStatsDirty { get => auraStatsDirty; set { auraStatsDirty = value; if (value) AuraStatsDirtied?.Invoke(); } }
    bool auraStatsDirty;
    public Action? AuraStatsDirtied;
    public string Stance = "Blood";
    public readonly Dictionary<int, double> SkillReadyAt = [];
    public readonly Dictionary<int, SingleUseCooldownState> SingleUseCooldowns = [];
    public HashSet<ushort> ClientSkillIds = [];
    public IReadOnlyList<GrantedSkill>? PlayerSkillsCache;
    public double PlayerSkillsAt;
    public readonly Dictionary<uint, VaalSoulBudget> SentVaalSouls = [];

    /// <summary>Core monster attack/kit/cooldown state owned directly by this Actor component.</summary>
    public MonsterAttack? MonsterAttack { get; set; }
    public IReadOnlyList<MonsterKitSkill> MonsterKit { get; set; } = [];
    public MonsterKitSource? MonsterKitSource { get; set; }
    public IReadOnlyList<(int Effect, ushort Id)> MonsterSkillIds { get; set; } = [];
    public readonly Dictionary<int, double> MonsterKitReadyAt = [];
    public double[]? MonsterKitReadyAtSlot;
    public Dictionary<int, double>? MonsterKitCooldownGroupReadyAt;
    public readonly Dictionary<int, double> MonsterKitDamageTaken = [];

    /// <summary>Optional per-entity pending contact hook ticked directly inside <see cref="Update(float)"/> (replaces global contact queue scanning).</summary>
    public Action<Entity, float>? PendingContactTick { get; set; }

    /// <summary>Active skill set / snapshot inputs / sent skill list / skill-chance cache attached directly to this Actor component.</summary>
    public object? ActiveSkillSet { get; set; }
    public object? SkillInputs { get; set; }
    public object? SentSkillList { get; set; }
    public object? SkillChanceStats { get; set; }

    /// <summary>Entities currently deployed by this actor (totems, traps, mines, minions).</summary>
    readonly List<uint> deployedEntityIds = [];
    public IReadOnlyList<uint> DeployedEntityIds => deployedEntityIds;

    public override void OnPostInit()
    {
        if (Owner.Stats is { } stats)
            Skills.RebindParentStats(stats.Map);
    }

    public ushort AllocateActionId()
    {
        ushort id = NextActionId++;
        if (NextActionId == 0) NextActionId = 1;
        return id;
    }

    public void StartAction(ActorActionState action)
    {
        CurrentAction = action;
    }

    public void QueueAction(ActorActionState action)
    {
        QueuedAction = action;
    }

    public void CancelAction()
    {
        CurrentAction = null;
        QueuedAction = null;
    }

    public void RegisterDeployed(uint entityId)
    {
        if (!deployedEntityIds.Contains(entityId))
            deployedEntityIds.Add(entityId);
    }

    public void UnregisterDeployed(uint entityId) => deployedEntityIds.Remove(entityId);

    /// <summary>
    /// Native <c>Actor::Update</c> (<c>0x141e957f0</c>): advances skill cooldowns, recovery lockout, active action
    /// contact/completion, and 0.25s channel pulses.
    /// </summary>
    public override void Update(float dt)
    {
        if (dt <= 0f) return;

        Skills.UpdateCooldowns(dt);

        if (RecoveryRemaining > 0f)
        {
            RecoveryRemaining -= dt;
            if (RecoveryRemaining < 0f) RecoveryRemaining = 0f;
        }

        PendingContactTick?.Invoke(Owner, dt);

        if (QueuedAction is { } queued)
        {
            if (CurrentAction is null && RecoveryRemaining <= 0f)
            {
                CurrentAction = queued;
                QueuedAction = null;
            }
            else
            {
                queued.QueuedRemaining -= dt;
                if (queued.QueuedRemaining <= 0f) QueuedAction = null;
            }
        }

        var action = CurrentAction;
        if (action is null) return;

        action.Elapsed += dt;

        if (action.Channelled)
        {
            action.ChannelPulseAccumulator += dt;
            if (action.ChannelPulseAccumulator >= action.ChannelPulseInterval)
            {
                action.ChannelPulseAccumulator -= action.ChannelPulseInterval;
                action.OnChannelPulse?.Invoke(Owner, action);
            }
        }

        if (!action.ContactFired && action.Elapsed >= action.ContactAt)
        {
            action.ContactFired = true;
            action.OnContact?.Invoke(Owner, action);
        }

        if (!action.Channelled && action.Elapsed >= action.Duration)
        {
            CurrentAction = null;
            action.OnComplete?.Invoke(Owner, action);
            if (CurrentAction is null && QueuedAction is { } next && RecoveryRemaining <= 0f)
            {
                CurrentAction = next;
                QueuedAction = null;
            }
        }
    }

    public override void OnDestroy()
    {
        CurrentAction = null;
        deployedEntityIds.Clear();
    }
}
