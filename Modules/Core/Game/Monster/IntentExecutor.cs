/// <summary>Owns the one active action per monster. The brain decides and validates the action; this executor is the
/// only place that starts, contacts, completes, or cancels it. A cancelled action can never contact because contact is
/// forwarded through the brain's action id.</summary>
sealed class IntentExecutor
{
    readonly Dictionary<uint, MonsterAction> active = [];

    public int ActiveCount => active.Count;

    public bool IsActive(uint monsterId) => active.ContainsKey(monsterId);

    public bool TryBegin(uint monsterId, MonsterBrain brain, int effect, ushort sequence, double now,
        double seconds, double contactFraction, out MonsterAction? action, out string? reason)
    {
        if (active.ContainsKey(monsterId))
        {
            action = null;
            reason = "another action is active";
            return false;
        }
        if (!brain.TryBeginAction(effect, sequence, now, seconds, contactFraction, out action, out reason))
            return false;
        active[monsterId] = action!;
        return true;
    }

    /// <summary>Accepts the contact for the owned action exactly once. A missing, cancelled, or superseded action is
    /// rejected.</summary>
    public bool TryContact(uint monsterId, MonsterBrain brain, out MonsterAction? contact)
    {
        contact = null;
        if (!active.TryGetValue(monsterId, out var owned)) return false;
        if (!brain.TryContact(owned.Id, out contact))
        {
            active.Remove(monsterId);
            return false;
        }
        active[monsterId] = contact!;
        return true;
    }

    public bool TryComplete(uint monsterId, MonsterBrain brain, double now)
    {
        if (!active.TryGetValue(monsterId, out var owned)) return false;
        if (!brain.TryComplete(owned.Id, now, out _)) return false;
        active.Remove(monsterId);
        return true;
    }

    /// <summary>Cancels the owned action. The second cancel of the same action returns false, which is the
    /// cancel-once rule a target change relies on.</summary>
    public bool TryCancel(uint monsterId, MonsterBrain brain, double now)
    {
        if (!active.TryGetValue(monsterId, out var owned)) return false;
        if (!brain.TryCancel(owned.Id, now, out _)) return false;
        active.Remove(monsterId);
        return true;
    }
}
