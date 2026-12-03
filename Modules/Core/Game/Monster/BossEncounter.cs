using GameServer.Core.Protocol.Instance;

/// <summary>Shared base for a scripted encounter driven by a <see cref="PhaseController"/> and an
/// <see cref="EncounterTimeline"/>. It is the seam a controller migrates to; the existing boss code stays in its
/// subclass until parity is proven.</summary>
abstract class BossEncounter(PhaseController phases, EncounterTimeline timeline) : IMonsterController
{
    protected PhaseController Phases { get; } = phases;
    protected EncounterTimeline Timeline { get; } = timeline;

    public abstract string Name { get; }

    public abstract bool Matches(MonsterCatalog.Variety variety);

    public virtual IReadOnlyList<GrantedSkill>? SkillsFor(in MonsterControllerContext context) => null;

    public virtual Task Bind(Player player, uint id, SpawnedMonster monster)
    {
        MonsterAiTimelines.Register(monster, Timeline, Game.AreaTime(player), Phases);
        return Task.CompletedTask;
    }

    public abstract Task Tick(Player player, uint id, SpawnedMonster monster, double now);
}
