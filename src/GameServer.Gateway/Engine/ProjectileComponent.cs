/// <summary>
/// 1:1 port of Path of Exile's native <c>Projectile</c> component (<c>ComponentId.Projectile = 27</c>,
/// <c>0x141e3ab90</c>). Attaches to projectile entities in <see cref="World"/> with <see cref="PositionedComponent"/>
/// and optional <see cref="DiesAfterTimeComponent"/>.
/// </summary>
public sealed class ProjectileComponent : Component
{
    public override ComponentId TypeId => ComponentId.Projectile;
    public override bool TicksPerFrame => true;

    public uint SourceEntityId { get; }
    public ushort SkillId { get; }
    public float Speed { get; set; }
    public float DirectionX { get; set; }
    public float DirectionY { get; set; }
    public float TraveledDistance { get; set; }
    public float MaxDistance { get; set; }
    public int PierceRemaining { get; set; }
    public int ChainRemaining { get; set; }
    public int ForkRemaining { get; set; }
    public bool Returning { get; set; }
    public Action<Entity, float>? OnStep { get; set; }

    public ProjectileComponent(uint sourceEntityId, ushort skillId, float speed, float dirX, float dirY, float maxDistance)
    {
        SourceEntityId = sourceEntityId;
        SkillId = skillId;
        Speed = speed;
        DirectionX = dirX;
        DirectionY = dirY;
        MaxDistance = maxDistance;
    }

    public override void Update(float dt) => OnStep?.Invoke(Owner, dt);
}
