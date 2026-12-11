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
readonly record struct MonsterOrderIntent(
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
readonly record struct MonsterActionIntent(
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
    public static MonsterOrderIntent[] FromPlan(Game.MonsterAiPlan plan)
    {
        int total = plan.Moves.Count + plan.Chases.Count + plan.Legs.Count + plan.MoveLegs.Count;
        if (total == 0) return [];
        var intents = new MonsterOrderIntent[total];
        int i = 0;
        foreach (var (id, monster, action, from, to, why) in plan.Moves)
            intents[i++] = new(id, monster, action, MonsterOrderKind.Move, from, to, why);
        foreach (var (id, monster, action, from, to) in plan.Chases)
            intents[i++] = new(id, monster, action, MonsterOrderKind.Chase, from, to);
        foreach (var (id, monster, action, from, to) in plan.Legs)
            intents[i++] = new(id, monster, action, MonsterOrderKind.Leg, from, to);
        foreach (var (id, monster, action, from, to) in plan.MoveLegs)
            intents[i++] = new(id, monster, action, MonsterOrderKind.MoveLeg, from, to);
        return intents;
    }

    /// <summary>The records sent before the movement orders: ailment changes and ended actions.</summary>
    public static MonsterActionIntent[] PreludeFromPlan(Game.MonsterAiPlan plan)
    {
        int total = plan.Ailments.Count + plan.EndedActions.Count;
        if (total == 0) return [];
        var intents = new MonsterActionIntent[total];
        int i = 0;
        foreach (var (packet, log) in plan.Ailments)
            intents[i++] = new(MonsterActionIntentKind.Ailment, Packet: packet, Log: log);
        foreach (uint id in plan.EndedActions)
            intents[i++] = new(MonsterActionIntentKind.EndAction, id);
        return intents;
    }

    /// <summary>The plan's non-movement actions, in the order <c>MonsterAiActions</c> started them.</summary>
    public static MonsterActionIntent[] ActionsFromPlan(Game.MonsterAiPlan plan)
    {
        int total = plan.BossBars.Count + plan.Swings.Count + plan.ArrivedSwings.Count
            + plan.MinionSwings.Count + plan.WeaponSwings.Count + plan.DecoySwings.Count;
        if (total == 0) return [];
        var intents = new MonsterActionIntent[total];
        int i = 0;
        foreach (var (id, monster) in plan.BossBars)
            intents[i++] = new(MonsterActionIntentKind.BossBar, id, monster);
        foreach (var (id, monster, action) in plan.Swings)
            intents[i++] = new(MonsterActionIntentKind.Swing, id, monster, action);
        foreach (var (id, monster, action, begun) in plan.ArrivedSwings)
            intents[i++] = new(MonsterActionIntentKind.ArrivedSwing, id, monster, action, begun);
        foreach (var attack in plan.MinionSwings)
            intents[i++] = new(MonsterActionIntentKind.MinionSwing, Minion: attack);
        foreach (var (id, monster, action, target, weapon) in plan.WeaponSwings)
            intents[i++] = new(MonsterActionIntentKind.WeaponSwing, id, monster, action, Target: target, Weapon: weapon);
        foreach (var (id, monster, action, totem) in plan.DecoySwings)
            intents[i++] = new(MonsterActionIntentKind.DecoySwing, id, monster, action, Totem: totem);
        return intents;
    }
}
