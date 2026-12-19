using GameServer.Core.Protocol.Instance;

/// <summary>
/// 1:1 port of Path of Exile's native <c>DiesAfterTime</c> component (<c>ComponentId.DiesAfterTime = 17</c>,
/// <c>0x141e1c550</c>, <c>0x141e1c810</c>, <c>0x141e1c8a0</c>).
/// Advances <see cref="Elapsed"/> by <c>dt</c> each frame; when <c>Elapsed &gt;= Duration</c>, kills
/// <see cref="Entity.Life"/> (if present) and calls <see cref="Entity.Destroy"/>.
/// </summary>
public sealed class DiesAfterTimeComponent : Component
{
    public override ComponentId TypeId => ComponentId.DiesAfterTime;
    public override bool TicksPerFrame => true;

    /// <summary>Elapsed lifetime in seconds (<c>DiesAfterTime + 0x28</c>).</summary>
    public float Elapsed { get; set; }

    /// <summary>Maximum lifetime in seconds (<c>DiesAfterTime + 0x2c</c>).</summary>
    public float Duration { get; set; }

    /// <summary>Whether the countdown is active (<c>DiesAfterTime + 0x30</c>).</summary>
    public bool Active { get; set; } = true;

    /// <summary>Whether expiry also destroys the entity (<c>DiesAfterTime + 0x31</c>).</summary>
    public bool DestroyOnExpiry { get; set; } = true;

    /// <summary>Whether expiry kills the entity's <see cref="LifeComponent"/> first (<c>DiesAfterTime + 0x32</c>).</summary>
    public bool KillLifeOnExpiry { get; set; } = true;

    /// <summary>Optional callback invoked right before destruction on expiry.</summary>
    public Action<Entity>? OnExpired { get; set; }

    public DiesAfterTimeComponent(float duration, bool killLifeOnExpiry = true, bool destroyOnExpiry = true, Action<Entity>? onExpired = null)
    {
        Duration = duration;
        KillLifeOnExpiry = killLifeOnExpiry;
        DestroyOnExpiry = destroyOnExpiry;
        OnExpired = onExpired;
    }

    public override void Update(float dt)
    {
        if (!Active || dt <= 0f) return;
        if (Elapsed >= Duration && Owner.Life is { IsDead: true }) return;
        Elapsed += dt;
        if (Elapsed >= Duration)
            Expire();
    }

    void Expire()
    {
        Active = false;
        if (KillLifeOnExpiry && !Owner.IsPendingDestroy && Owner.Life is { IsDead: false } life)
        {
            life.Life.SetCurrent(0, InstanceProtocol.LifeReasonDegen);
            life.OnDeath?.Invoke(Owner);
        }
        OnExpired?.Invoke(Owner);
        if (DestroyOnExpiry)
            Owner.Destroy();
    }
}

/// <summary>
/// 1:1 port of Path of Exile's native <c>LimitedLifespan</c> component (<c>ComponentId.LimitedLifespan = 22</c>,
/// <c>0x141e73380</c>, <c>0x141e73690</c>): destroys the owning entity when its lifespan ends or its parent entity dies.
/// </summary>
public sealed class LimitedLifespanComponent : Component
{
    public override ComponentId TypeId => ComponentId.LimitedLifespan;
    public override bool TicksPerFrame => true;

    public float TimeLeft { get; set; }
    public uint? ParentEntityId { get; set; }
    public bool DestroyWhenParentGone { get; set; }
    public Action<Entity>? OnExpired { get; set; }

    public LimitedLifespanComponent(float duration, uint? parentEntityId = null, bool destroyWhenParentGone = false, Action<Entity>? onExpired = null)
    {
        TimeLeft = duration;
        ParentEntityId = parentEntityId;
        DestroyWhenParentGone = destroyWhenParentGone;
        OnExpired = onExpired;
    }

    public override void Update(float dt)
    {
        if (DestroyWhenParentGone && ParentEntityId is { } parentId)
        {
            var parent = World.EntityManager.FindById(parentId);
            if (parent is null || !parent.IsAliveInWorld || parent.Life is { IsDead: true })
            {
                OnExpired?.Invoke(Owner);
                Owner.Destroy();
                return;
            }
        }

        if (float.IsPositiveInfinity(TimeLeft)) return;
        TimeLeft -= dt;
        if (TimeLeft <= 0f)
        {
            TimeLeft = 0f;
            OnExpired?.Invoke(Owner);
            Owner.Destroy();
        }
    }
}
