/// <summary>Where a damage event came from, for <see cref="GameEvents.MonsterHitDealt"/> and <see cref="GameEvents.MonsterDamageOverTime"/>.
/// <paramref name="Kind"/> is one of "hit", "ignite", "bleed", "poison", "dot", "minion", "totem", "mine", "trap", "reflect", "unknown";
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
/// disposed (restoring the previous one); <see cref="AsyncLocal{T}"/> carries it into awaits and tasks started inside.</summary>
public static class DamageSourceScope
{
    static readonly AsyncLocal<DamageSource?> current = new();

    /// <summary>The damage source in effect, or null outside any scope.</summary>
    public static DamageSource? Current => current.Value;

    /// <summary>Whether any mod listens to an event that carries a <see cref="DamageSource"/>. When none does, <see cref="Enter"/>
    /// sets nothing and callers should not build a source (name lookups) for it.</summary>
    public static bool Observed => GameEvents.MonsterHitDealt.Any || GameEvents.MonsterDamageOverTime.Any;

    /// <summary>Makes <paramref name="source"/> the ambient one until the scope is disposed. Free (no AsyncLocal write, no
    /// allocation) while nothing is <see cref="Observed"/>.</summary>
    public static IDisposable Enter(DamageSource source)
    {
        if (!Observed) return NoScope.Instance;
        var previous = current.Value;
        current.Value = source;
        return new Restore(previous);
    }

    sealed class Restore(DamageSource? previous) : IDisposable
    {
        public void Dispose() => current.Value = previous;
    }
}

/// <summary>The scope handed out when nothing observes: disposing it does nothing, and it is never allocated twice.</summary>
sealed class NoScope : IDisposable
{
    public static readonly NoScope Instance = new();
    public void Dispose() { }
}
