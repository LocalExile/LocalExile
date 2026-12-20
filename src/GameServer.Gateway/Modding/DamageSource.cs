/// <summary>Where a damage event came from, for <see cref="GameEvents.MonsterHitDealt"/> and <see cref="GameEvents.MonsterDamageOverTime"/>.
/// <paramref name="Kind"/> is one of "hit", "ignite", "bleed", "poison", "dot", "minion", "totem", "mine", "trap", "reflect", "unknown"
/// ("minion" only inside a minion scope; an indirect hit with no scope reads "unknown", never a guessed minion);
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
/// disposed (restoring the previous one). While a mod listens, it is an <see cref="AsyncLocal{T}"/>, so it follows awaits and
/// tasks started inside. While none does, it is kept in a per-thread slot instead (no allocation), which a subscriber that
/// arrives mid-scope still reads for the rest of that synchronous work; scopes must be disposed on the thread that entered them.</summary>
public static class DamageSourceScope
{
    static readonly AsyncLocal<DamageSource?> current = new();
    [ThreadStatic] static DamageSource? light;
    [ThreadStatic] static DamageSource?[]? lightStack;
    [ThreadStatic] static int lightDepth;

    /// <summary>The damage source in effect, or null outside any scope.</summary>
    public static DamageSource? Current => light ?? current.Value;

    /// <summary>Whether any mod listens to an event that carries a <see cref="DamageSource"/>. When none does, callers should
    /// not build a source (name lookups) for <see cref="Enter"/>.</summary>
    public static bool Observed => GameEvents.MonsterHitDealt.Any || GameEvents.MonsterDamageOverTime.Any;

    /// <summary>Makes <paramref name="source"/> the ambient one until the scope is disposed. Allocation-free while nothing is
    /// <see cref="Observed"/>.</summary>
    public static IDisposable Enter(DamageSource source)
    {
        if (!Observed)
        {
            var stack = lightStack ??= new DamageSource?[8];
            if (lightDepth == stack.Length) Array.Resize(ref stack, lightDepth * 2);
            lightStack = stack;
            stack[lightDepth++] = light;
            light = source;
            return LightScope.Instance;
        }
        var previous = current.Value;
        var previousLight = light;
        light = null;
        current.Value = source;
        return new Restore(previous, previousLight);
    }

    sealed class Restore(DamageSource? previous, DamageSource? previousLight) : IDisposable
    {
        public void Dispose() { current.Value = previous; light = previousLight; }
    }

    sealed class LightScope : IDisposable
    {
        public static readonly LightScope Instance = new();
        public void Dispose()
        {
            if (lightDepth == 0) { light = null; return; }
            light = lightStack![--lightDepth];
            lightStack[lightDepth] = null;
        }
    }
}
