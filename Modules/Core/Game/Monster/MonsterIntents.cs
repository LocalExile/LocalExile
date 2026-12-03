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
}
