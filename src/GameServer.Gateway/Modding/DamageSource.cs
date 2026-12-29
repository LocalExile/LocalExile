/// <summary>Where a damage event came from, for <see cref="GameEvents.MonsterHitDealt"/> and
/// <see cref="GameEvents.MonsterDamageOverTime"/>.
/// <paramref name="Kind"/> is one of "hit", "ignite", "bleed", "poison", "dot", "minion", "totem", "mine", "trap",
/// "reflect", "unknown" ("minion" only inside a minion scope; an indirect hit with no scope reads "unknown", never a
/// guessed minion);
/// <paramref name="Skill"/> is the granting skill's display name or id when known.</summary>
public readonly record struct DamageSource(string Kind, string? Skill = null)
{
    readonly string? kind = Kind;

    /// <summary>The source's kind; "unknown" for a <c>default</c> value or a null kind.</summary>
    public string Kind { get => kind ?? "unknown"; init => kind = value; }

    public bool Equals(DamageSource other) => Kind == other.Kind && Skill == other.Skill;
    public override int GetHashCode() => HashCode.Combine(Kind, Skill);

    public static DamageSource Unknown => new("unknown");
}

/// <summary>The ambient damage source of the work running now. <see cref="Enter"/> sets it until the returned scope is
/// disposed (restoring the previous one). It is an <see cref="AsyncLocal{T}"/>, so it follows awaits and tasks started
/// inside, and a scope held across an await never shows on the thread the work left. While no mod listens nothing is
/// recorded (no allocation): work whose scope was entered before the first subscriber arrived reads unknown, never
/// another skill's source. A scope entered while unobserved inside an observed one still records itself, so the outer
/// source never stands in for the inner one.</summary>
public static class DamageSourceScope
{
    static readonly AsyncLocal<DamageSource?> current = new();

    /// <summary>The damage source in effect, or null outside any scope.</summary>
    public static DamageSource? Current => current.Value;

    /// <summary>Whether any mod listens to an event that carries a <see cref="DamageSource"/>. When none does, callers
    /// should not build a source (name lookups) for <see cref="Enter"/>.</summary>
    public static bool Observed => GameEvents.MonsterHitDealt.Any || GameEvents.MonsterDamageOverTime.Any;

    /// <summary>Makes <paramref name="source"/> the ambient one until the scope is disposed. Allocation-free while
    /// nothing is <see cref="Observed"/> and no observed scope is open.</summary>
    public static IDisposable Enter(DamageSource source)
    {
        var previous = current.Value;
        if (previous is null && !Observed) return NoScope.Instance;
        current.Value = source;
        return new Restore(previous);
    }

    /// <summary>Clears the ambient source for the work running now (see <see cref="RecoverySourceScope.Clear"/>).
    /// </summary>
    public static void Clear() => current.Value = null;

    sealed class Restore(DamageSource? previous) : IDisposable
    {
        public void Dispose() => current.Value = previous;
    }

    sealed class NoScope : IDisposable
    {
        public static readonly NoScope Instance = new();
        public void Dispose() { }
    }
}
