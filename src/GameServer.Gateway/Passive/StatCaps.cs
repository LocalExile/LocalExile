/// <summary>
/// Caps the game sets in its own code rather than in a stat (such as "up to a maximum of 200%" in a stat's description),
/// by name, so a mod that scales stats can scale their caps with them. The names are the ones the game's code passes to
/// <see cref="Of"/>.
/// </summary>
public static class StatCaps
{
    /// <summary>Corpse Pact: the most attack and cast speed (%) attack_and_cast_speed_+%_per_corpse_consumed_recently gives.</summary>
    public const string CorpsePactSpeed = "attack_and_cast_speed_+%_per_corpse_consumed_recently";

    /// <summary>A cap's value: the name and the game's value. A mod sets it when it loads and puts null back when it
    /// unloads.</summary>
    public static Func<string, int, int>? Hook { get; set; }

    /// <summary>The cap <paramref name="name"/>: the game's <paramref name="value"/>, or what <see cref="Hook"/> makes of it.</summary>
    public static int Of(string name, int value) => Hook is { } hook ? hook(name, value) : value;
}
