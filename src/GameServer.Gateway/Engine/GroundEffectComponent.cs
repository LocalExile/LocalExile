/// <summary>
/// 1:1 port of Path of Exile's native <c>GroundEffect</c> component (<c>ComponentId.GroundEffect = 34</c>,
/// <c>0x141e1cfd0</c>, <c>0x141e1d570</c>, <c>0x141e1db90</c>).
/// Lives on a real <see cref="Entity"/> in <see cref="World"/> paired with <see cref="PositionedComponent"/>
/// (registered in <see cref="SpatialGrid"/> at <see cref="SpatialGrid.RankNonBlocking"/> across every 23×23 tile its
/// radius overlaps) and optional <see cref="DiesAfterTimeComponent"/>.
/// Unifies player damage/ailment grounds (Caustic Arrow, Burning/Chilled/Shocked/Consecrated/Desecrated Ground,
/// Flame Dash, Vortex) and hostile monster grounds onto one native entity component.
/// </summary>
public sealed class GroundEffectComponent : Component
{
    public override ComponentId TypeId => ComponentId.GroundEffect;
    public override bool TicksPerFrame => true;

    /// <summary>Owning caster/monster entity ID.</summary>
    public uint SourceEntityId { get; }

    /// <summary>Native <c>GroundEffects.dat</c> row (or <c>BuffDefinitions</c> row for buff-applying grounds).</summary>
    public ushort GroundEffectRow { get; set; }

    /// <summary>Variation index (e.g. CausticCloud variation 2, Celestial 7, Oblivion 13).</summary>
    public int Variation { get; set; }

    /// <summary>Radius in world grid cells.</summary>
    public float Radius { get; set; }

    /// <summary>Remaining lifetime in seconds (<c>GroundEffect + 0x44</c> in <c>0x141e1d570</c>).</summary>
    public float TimeLeft { get; set; }

    /// <summary>World clock expiry time in seconds.</summary>
    public double Until { get; set; }

    /// <summary>True if a client visual object was created for this ground.</summary>
    public bool Drawn { get; set; }

    /// <summary>True if drawn as an <c>EffectObject</c> instead of <c>GroundEffectObject</c>.</summary>
    public bool UsesEffectObject { get; set; }

    /// <summary>True if this ground harms players (hostile monster ground); false if it harms monsters (player ground).</summary>
    public bool Hostile { get; set; }

    /// <summary>Buff definition row applied to entities standing on this ground (0 if pure damage ground).</summary>
    public ushort AppliedBuffRow { get; set; }

    /// <summary>Optional stat dictionary carried by the applied ground buff.</summary>
    public IReadOnlyDictionary<uint, int>? BuffStats { get; set; }

    /// <summary>Optional per-frame tick hook invoked with <c>(entity, dt)</c>.</summary>
    public Action<Entity, float>? OnTick { get; set; }

    /// <summary>Optional cleanup hook invoked when this ground effect expires or is destroyed.</summary>
    public Action<Entity>? OnRemoved { get; set; }

    /// <summary>Optional module/owner source for bulk unload cleanup.</summary>
    public object? Source { get; set; }

    bool multiTileRegistered;
    int registeredX, registeredY, registeredRadius;

    public GroundEffectComponent(uint sourceEntityId, float radius, float duration,
        ushort groundEffectRow = 0, bool hostile = false, ushort appliedBuffRow = 0,
        IReadOnlyDictionary<uint, int>? buffStats = null, object? source = null)
    {
        SourceEntityId = sourceEntityId;
        Radius = radius;
        TimeLeft = duration;
        GroundEffectRow = groundEffectRow;
        Hostile = hostile;
        AppliedBuffRow = appliedBuffRow;
        BuffStats = buffStats;
        Source = source;
    }

    public override void OnPostInit()
    {
        World.ActiveGroundEffects.Add(this);
        if (Owner.Positioned is { } pos)
        {
            registeredX = pos.GridX;
            registeredY = pos.GridY;
            registeredRadius = Math.Max(0, (int)MathF.Ceiling(Radius));
            World.SpatialGrid.AddMultiTile(Owner.EntityId, registeredX, registeredY, registeredRadius, this, SpatialGrid.RankNonBlocking);
            multiTileRegistered = true;
        }
    }

    /// <summary>Native <c>GroundEffect::Update</c> (<c>0x141e1d570</c>): decrements <see cref="TimeLeft"/> and destroys entity on expiry.</summary>
    public override void Update(float dt)
    {
        if (dt <= 0f) return;
        OnTick?.Invoke(Owner, dt);
        if (float.IsPositiveInfinity(TimeLeft)) return;
        TimeLeft -= dt;
        if (TimeLeft <= 0f)
        {
            TimeLeft = 0f;
            Owner.Destroy();
        }
    }

    public override void OnDestroy()
    {
        World?.ActiveGroundEffects.Remove(this);
        if (multiTileRegistered && World is not null)
        {
            World.SpatialGrid.RemoveMultiTile(Owner.EntityId, registeredX, registeredY, registeredRadius, this);
            multiTileRegistered = false;
        }
        OnRemoved?.Invoke(Owner);
    }

    public bool Covers(int x, int y)
    {
        if (Owner.Positioned is not { } pos) return false;
        double dx = x - pos.GridX;
        double dy = y - pos.GridY;
        return dx * dx + dy * dy <= (double)Radius * Radius;
    }
}
