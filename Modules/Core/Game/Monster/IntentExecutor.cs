/// <summary>Owns the one active action per monster body. The brain decides and validates the action; this executor is
/// the only place that starts, contacts, completes, or cancels it. A cancelled action can never contact because contact
/// is forwarded through the brain's action id. Keying by the body, not the id, keeps two areas with the same object id
/// from sharing an action.</summary>
sealed class IntentExecutor
{
    readonly Dictionary<SpawnedMonster, MonsterAction> active = [];

    public int ActiveCount => active.Count;

    public bool IsActive(SpawnedMonster monster) => active.ContainsKey(monster);

    public bool TryBegin(SpawnedMonster monster, MonsterBrain brain, int effect, ushort sequence, double now,
        double seconds, double contactFraction, out MonsterAction? action, out string? reason)
    {
        if (active.ContainsKey(monster))
        {
            action = null;
            reason = "another action is active";
            return false;
        }
        if (!brain.TryBeginAction(effect, sequence, now, seconds, contactFraction, out action, out reason))
            return false;
        active[monster] = action!;
        return true;
    }

    /// <summary>Accepts the contact for the owned action exactly once. A missing, cancelled, or superseded action is
    /// rejected.</summary>
    public bool TryContact(SpawnedMonster monster, MonsterBrain brain, out MonsterAction? contact)
    {
        contact = null;
        if (!active.TryGetValue(monster, out var owned)) return false;
        if (!brain.TryContact(owned.Id, out contact))
        {
            active.Remove(monster);
            return false;
        }
        active[monster] = contact!;
        return true;
    }

    public bool TryComplete(SpawnedMonster monster, MonsterBrain brain, double now)
    {
        if (!active.TryGetValue(monster, out var owned)) return false;
        if (!brain.TryComplete(owned.Id, now, out _)) return false;
        active.Remove(monster);
        return true;
    }

    /// <summary>Cancels the owned action. The second cancel of the same action returns false, which is the
    /// cancel-once rule a target change relies on.</summary>
    public bool TryCancel(SpawnedMonster monster, MonsterBrain brain, double now)
    {
        if (!active.TryGetValue(monster, out var owned)) return false;
        if (!brain.TryCancel(owned.Id, now, out _)) return false;
        active.Remove(monster);
        return true;
    }

    /// <summary>Drops a body that left the area without another action lifecycle step.</summary>
    public void Forget(SpawnedMonster monster) => active.Remove(monster);
}
