/// <summary>What kind of movement order one AI intent asks for. The first slice covers the four order lists that already
/// exist; swings, boss bars, and minion actions move here in later slices.</summary>
enum MonsterOrderKind
{
    Move,
    Chase,
    Leg,
    MoveLeg,
}

/// <summary>One movement intent from an AI pass. It carries only game data: the presenter turns it into a packet at the
/// send gate, where lockstep frame placement and sequence numbers belong.</summary>
sealed record MonsterOrderIntent(
    uint Id,
    SpawnedMonster Monster,
    int Action,
    MonsterOrderKind Kind,
    (int X, int Y) From,
    (int X, int Y) To,
    string? Why = null);

/// <summary>One action the AI pass starts besides its movement orders.</summary>
enum MonsterActionIntentKind
{
    Ailment,
    EndAction,
    BossBar,
    Swing,
    ArrivedSwing,
    WeaponSwing,
    DecoySwing,
    MinionSwing,
}

/// <summary>One action intent. The nullable fields are the union of the current plan lists; the kind says which are
/// meaningful.</summary>
sealed record MonsterActionIntent(
    MonsterActionIntentKind Kind,
    uint Id = 0,
    SpawnedMonster? Monster = null,
    int Action = 0,
    double BegunAt = 0,
    uint Target = 0,
    SpawnedMonster? Weapon = null,
    TotemState.Totem? Totem = null,
    PlayerMinions.Attack? Minion = null,
    byte[]? Packet = null,
    string? Log = null);

/// <summary>Converts the current <see cref="Game.MonsterAiPlan"/> lists into the intent model. The plan stays the source
/// of truth in this slice; later slices make the planner produce intents directly.</summary>
static class MonsterIntents
{
    public static List<MonsterOrderIntent> FromPlan(Game.MonsterAiPlan plan)
    {
        List<MonsterOrderIntent> intents = [];
        foreach (var (id, monster, action, from, to, why) in plan.Moves)
            intents.Add(new(id, monster, action, MonsterOrderKind.Move, from, to, why));
        foreach (var (id, monster, action, from, to) in plan.Chases)
            intents.Add(new(id, monster, action, MonsterOrderKind.Chase, from, to));
        foreach (var (id, monster, action, from, to) in plan.Legs)
            intents.Add(new(id, monster, action, MonsterOrderKind.Leg, from, to));
        foreach (var (id, monster, action, from, to) in plan.MoveLegs)
            intents.Add(new(id, monster, action, MonsterOrderKind.MoveLeg, from, to));
        return intents;
    }

    /// <summary>The records sent before the movement orders: ailment changes and ended actions.</summary>
    public static List<MonsterActionIntent> PreludeFromPlan(Game.MonsterAiPlan plan)
    {
        List<MonsterActionIntent> intents = [];
        foreach (var (packet, log) in plan.Ailments)
            intents.Add(new(MonsterActionIntentKind.Ailment, Packet: packet, Log: log));
        foreach (uint id in plan.EndedActions)
            intents.Add(new(MonsterActionIntentKind.EndAction, id));
        return intents;
    }

    /// <summary>The plan's non-movement actions, in the order <c>MonsterAiActions</c> started them.</summary>
    public static List<MonsterActionIntent> ActionsFromPlan(Game.MonsterAiPlan plan)
    {
        List<MonsterActionIntent> intents = [];
        foreach (var (id, monster) in plan.BossBars)
            intents.Add(new(MonsterActionIntentKind.BossBar, id, monster));
        foreach (var (id, monster, action) in plan.Swings)
            intents.Add(new(MonsterActionIntentKind.Swing, id, monster, action));
        foreach (var (id, monster, action, begun) in plan.ArrivedSwings)
            intents.Add(new(MonsterActionIntentKind.ArrivedSwing, id, monster, action, begun));
        foreach (var attack in plan.MinionSwings)
            intents.Add(new(MonsterActionIntentKind.MinionSwing, Minion: attack));
        foreach (var (id, monster, action, target, weapon) in plan.WeaponSwings)
            intents.Add(new(MonsterActionIntentKind.WeaponSwing, id, monster, action, Target: target, Weapon: weapon));
        foreach (var (id, monster, action, totem) in plan.DecoySwings)
            intents.Add(new(MonsterActionIntentKind.DecoySwing, id, monster, action, Totem: totem));
        return intents;
    }
}
