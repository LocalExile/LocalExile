using GameServer.Core.World;

[Flags]
public enum CombatSourceFlags
{
    None = 0, Attack = 1, Spell = 2, Secondary = 4, Projectile = 8, Area = 16, Melee = 32,
    DamageOverTime = 64, Triggered = 128, Reflected = 256, Culling = 512,
}

/// <summary>Value snapshot of a use. Preserve it on delayed work even if the skill is subsequently unequipped.</summary>
public readonly record struct CombatSourceContext
{
    static long next;
    readonly int rowPlusOne;
    readonly string? actor;

    public ushort SkillId { get; init; }
    public string? EffectId { get; init; }
    public int GrantedEffectRow { get => rowPlusOne - 1; init => rowPlusOne = value + 1; }
    public ulong ExecutionId { get; init; }
    public string SourceActor
    {
        get => actor ?? CombatActors.Self;
        init => actor = string.IsNullOrEmpty(value) || value == CombatActors.Self ? null : value;
    }
    public string SourceActorOrSelf => SourceActor;
    public int Depth { get; init; }
    public CombatSourceFlags Flags { get; init; }
    public string? SourceTag { get; init; }

    public bool HasSkill => SkillId != 0 || GrantedEffectRow >= 0 || !string.IsNullOrEmpty(EffectId);
    public bool IsAttack => (Flags & CombatSourceFlags.Attack) != 0;
    public bool IsSpell => (Flags & CombatSourceFlags.Spell) != 0;
    public bool IsSecondary => (Flags & CombatSourceFlags.Secondary) != 0;
    public bool IsProjectile => (Flags & CombatSourceFlags.Projectile) != 0;
    public bool IsArea => (Flags & CombatSourceFlags.Area) != 0;
    public bool IsMelee => (Flags & CombatSourceFlags.Melee) != 0;
    public bool IsDamageOverTime => (Flags & CombatSourceFlags.DamageOverTime) != 0;
    public bool IsTriggered => Depth > 0 || (Flags & CombatSourceFlags.Triggered) != 0;
    public bool IsReflected => (Flags & CombatSourceFlags.Reflected) != 0;
    public bool IsCulling => (Flags & CombatSourceFlags.Culling) != 0;

    public static int ComputeOverkill(int damage, int lifeLost, int shieldLost) =>
        (int)Math.Clamp((long)damage - lifeLost - shieldLost, 0, int.MaxValue);

    public static ulong NextExecutionId() => (ulong)Interlocked.Increment(ref next);

    public static CombatSourceContext Create(ushort skillId = 0, string? effectId = null, int grantedEffectRow = -1,
        CombatSourceFlags flags = default, string sourceActor = CombatActors.Self, int depth = 0, string? sourceTag = null) =>
        new()
        {
            SkillId = skillId, EffectId = effectId, GrantedEffectRow = grantedEffectRow, ExecutionId = NextExecutionId(),
            SourceActor = sourceActor, Depth = Math.Max(0, depth), SourceTag = sourceTag,
            Flags = depth > 0 ? flags | CombatSourceFlags.Triggered : flags,
        };

    public CombatSourceContext AsDot(string? tag = null) =>
        this with { Flags = Flags | CombatSourceFlags.DamageOverTime, SourceTag = string.IsNullOrEmpty(tag) ? SourceTag : tag };
}

/// <summary>Stored at damage commit, before death notifications can be deferred to another frame.</summary>
public readonly record struct KillingBlow(CombatSourceContext Source, int Damage, int LifeLost, int ShieldLost,
    bool Critical, DamageType? Type)
{
    public int Overkill { get; init; } = CombatSourceContext.ComputeOverkill(Damage, LifeLost, ShieldLost);
}

/// <summary>Only for synchronous combat mutations. Delayed work stores the value and re-enters at contact.
/// A ref struct prevents a scope from spanning an await.</summary>
public readonly ref struct CombatSourceScope
{
    [ThreadStatic] static CombatSourceContext current;
    readonly CombatSourceContext previous;
    public static CombatSourceContext Current => current;

    public CombatSourceScope(CombatSourceContext source)
    {
        previous = current;
        current = source;
    }

    public void Dispose() => current = previous;
}
