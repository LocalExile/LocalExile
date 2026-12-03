using GameServer.Core.Protocol.Instance;

/// <summary>Inputs an existing controller needs to build a scripted actor's skill list. It is a value so the registry and
/// spawn path can pass it without a per-call allocation; the controller context owns no game state.</summary>
readonly record struct MonsterControllerContext(
    Player Player,
    MonsterCatalog.Variety Variety,
    byte Level,
    MonsterAttack Attack,
    GrantedSkill? Skill);

/// <summary>One scripted monster/encounter controller. This stage only requires <see cref="Matches"/>; the lifecycle
/// members are the seam later stages move existing controllers onto. Defaults are no-ops so a descriptor can be added
/// before its controller is migrated.</summary>
interface IMonsterController
{
    string Name { get; }

    bool Matches(MonsterCatalog.Variety variety);

    /// <summary>The actor's scripted skill list, or null when this controller does not own the actor's skills.</summary>
    IReadOnlyList<GrantedSkill>? SkillsFor(in MonsterControllerContext context) => null;

    Task Bind(Player player, uint id, SpawnedMonster monster) => Task.CompletedTask;

    Task Tick(Player player, uint id, SpawnedMonster monster, double now) => Task.CompletedTask;

    void OnDamaged(Player player, uint id, SpawnedMonster monster, int damage, double now) { }

    void OnAddDied(Player player, uint id, SpawnedMonster monster, SpawnedMonster add, double now) { }

    void OnPlayerLeft(Player player, uint id, SpawnedMonster monster) { }

    Task Cleanup(Player player, uint id, SpawnedMonster monster) => Task.CompletedTask;
}

/// <summary>A registry entry for an existing controller whose variety predicate is still its public entry point. A
/// controller with behavior of its own replaces the entry with a dedicated implementation.</summary>
sealed class PredicateMonsterController(string name, Func<MonsterCatalog.Variety, bool> matches) : IMonsterController
{
    public string Name => name;
    public bool Matches(MonsterCatalog.Variety variety) => matches(variety);
}

/// <summary>The Atlas pinnacle/memory bosses behind their own controller adapter. Sirus keeps his dedicated entry above;
/// <see cref="AtlasBosses.IsBoss"/> also includes his body, so the predicate excludes it.</summary>
sealed class AtlasBossController : IMonsterController
{
    public string Name => "atlas-bosses";
    public bool Matches(MonsterCatalog.Variety variety) =>
        AtlasBosses.IsBoss(variety) && !Sirus.IsActor(variety);

    public IReadOnlyList<GrantedSkill>? SkillsFor(in MonsterControllerContext context) =>
        AtlasBosses.SkillsFor(context.Player, context.Variety, context.Level, context.Attack);

    public Task Tick(Player player, uint id, SpawnedMonster monster, double now) =>
        AtlasBosses.TickFight(player, id, monster, now);
}

/// <summary>The King in the Mists and his fetishes. <see cref="Bind"/> is the first lifecycle hook moved off the spawn
/// path: it starts the existing fight exactly where <c>Monsters.cs</c> used to call <see cref="KingInMists.Begin"/>.</summary>
sealed class KingInMistsController : IMonsterController
{
    public string Name => "king-in-mists";
    public bool Matches(MonsterCatalog.Variety variety) =>
        KingInMists.IsBoss(variety) || KingInMists.IsFetish(variety) || KingInMists.IsGuidingLight(variety);

    public IReadOnlyList<GrantedSkill>? SkillsFor(in MonsterControllerContext context) =>
        KingInMists.IsFetish(context.Variety)
            ? KingInMists.FetishSkillsFor(context.Player, context.Variety, context.Level, context.Attack)
            : KingInMists.SkillsFor(context.Player, context.Variety, context.Level, context.Attack);

    public Task Bind(Player player, uint id, SpawnedMonster monster)
    {
        if (KingInMists.IsBoss(monster.Variety)) KingInMists.Begin(player, id);
        return Task.CompletedTask;
    }
}

/// <summary>The one place that answers "does a scripted controller own this variety". The order is the old
/// <c>IsBossControllerVariety</c> order; predicates must stay disjoint, which the registry test checks.
/// <para>State policy: the registry itself is stateless. Atlas fights live in a <c>Store&lt;InstanceState, ...&gt;</c>,
/// the King keeps his own instance store, and the variety match cache is a <c>RuleTable</c>. They survive within an
/// instance and reset on instance or module unload. Per-player cleanup is a default no-op until Stage 7 gives the area
/// one owner for bind/leave/cleanup.</para></summary>
static class MonsterControllers
{
    static readonly IMonsterController[] Controllers =
    [
        new PredicateMonsterController("sirus", static v => Sirus.IsActor(v)),
        new PredicateMonsterController("kitava-act-five", static v => KitavaActFive.IsActor(v)),
        new PredicateMonsterController("kitava-act-ten", static v => KitavaActTen.IsActor(v)),
        new PredicateMonsterController("depraved-trinity", static v => DepravedTrinity.IsBoss(v)),
        new PredicateMonsterController("vaal-oversoul", static v => VaalOversoul.IsBoss(v)),
        new PredicateMonsterController("doedre-sewers", static v => DoedreSewers.IsBoss(v)),
        new PredicateMonsterController("brine-king", static v => BrineKing.IsBoss(v)),
        new PredicateMonsterController("arakaali", static v => Arakaali.IsBoss(v)),
        new KingInMistsController(),
        new AtlasBossController(),
        new PredicateMonsterController("act-6-to-8", static v => Act6To8Encounters.IsBossControllerVariety(v.Id)),
        new PredicateMonsterController("act-9-to-10", static v => Act9To10Encounters.IsBossControllerVariety(v.Id)),
    ];

    // The old Monsters.cs `??` chain, in the same order. These providers return null when the variety is not theirs, so
    // the order is the only priority. A dedicated controller later replaces its entry.
    static readonly Func<MonsterControllerContext, IReadOnlyList<GrantedSkill>?>[] SkillProviders =
    [
        static c => Sirus.SkillsFor(c.Player, c.Variety, c.Level),
        static c => KitavaActFive.SkillsFor(c.Player, c.Variety, c.Level),
        static c => KitavaActTen.SkillsFor(c.Player, c.Variety, c.Level),
        static c => DepravedTrinity.SkillsFor(c.Player, c.Variety, c.Level),
        static c => VaalOversoul.SkillsFor(c.Player, c.Variety, c.Level),
        static c => DoedreSewers.SkillsFor(c.Player, c.Variety, c.Level),
        static c => BrineKing.SkillsFor(c.Player, c.Variety, c.Level, c.Attack),
        static c => Arakaali.SkillsFor(c.Player, c.Variety, c.Level),
        static c => IzaroSkills.SkillsFor(c.Player, c.Variety, c.Level, c.Attack, c.Skill),
        static c => IzaroIdols.SkillsFor(c.Player, c.Variety, c.Level, c.Attack, c.Skill),
        static c => GoddessOfJustice.SkillsFor(c.Player, c.Variety, c.Level, c.Attack, c.Skill),
        // Sirus's throne has no Sirus skill list but is an Atlas actor: the old chain fell through to AtlasBosses.
        static c => AtlasBosses.SkillsFor(c.Player, c.Variety, c.Level, c.Attack),
    ];

    // A Variety outlives this module; the match object must not pin it or this load across a hot reload.
    static readonly RuleTable<MonsterCatalog.Variety, Match> Matches = new();

    internal static IReadOnlyList<IMonsterController> All => Controllers;

    /// <summary>The actor's scripted skill list, or null for an ordinary monster. This is the old
    /// <c>Sirus.SkillsFor ?? Kitava... ?? AtlasBosses...</c> chain moved behind one call.</summary>
    public static IReadOnlyList<GrantedSkill>? SkillsFor(in MonsterControllerContext context)
    {
        // A controller that owns the actor's skill list answers first; otherwise the legacy provider order runs.
        for (int i = 0; i < Controllers.Length; i++)
            if (Controllers[i].Matches(context.Variety) && Controllers[i].SkillsFor(context) is { } skills)
                return skills;
        for (int i = 0; i < SkillProviders.Length; i++)
            if (SkillProviders[i](context) is { } legacySkills)
                return legacySkills;
        return null;
    }

    public static IMonsterController? For(MonsterCatalog.Variety? variety) =>
        variety is null ? null : Matches.GetValue(variety, static v => new(Find(v))).Controller;

    static IMonsterController? Find(MonsterCatalog.Variety variety)
    {
        for (int i = 0; i < Controllers.Length; i++)
            if (Controllers[i].Matches(variety))
                return Controllers[i];
        return null;
    }

    sealed class Match(IMonsterController? controller)
    {
        public IMonsterController? Controller => controller;
    }
}
