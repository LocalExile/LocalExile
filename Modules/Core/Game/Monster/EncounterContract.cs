/// <summary>One authored encounter running in one area instance. The host owns the object, calls <see cref="Bind"/> for
/// every viewer, then the single <see cref="Step"/> for that area frame. <see cref="Leaving"/> and <see cref="Stop"/> are
/// the only lifecycle exits: <see cref="Stop"/> runs on module unload/reload and must release whatever the encounter
/// started, so no task survives the assembly.</summary>
internal interface IEncounter
{
    /// <summary>Per-viewer state (gates, doors, exposures, private actors). Idempotent and must not reset phases,
    /// timelines or the fight's start time.</summary>
    Task Bind(Player viewer);

    /// <summary>The one simulation step for the instance, on the area clock.</summary>
    Task Step(Player runner, double now);

    /// <summary>The per-player exit, mirroring the old per-class <c>Leaving</c> cleanup.</summary>
    Task Leaving(Player player);

    /// <summary>Module unload/reload or an explicit host replacement: stop tasks and clear references.</summary>
    void Stop();
}

/// <summary>Stable services an encounter is created with, once per running instance. It deliberately does not hold the
/// per-pass runner or time: those are <see cref="IEncounter.Step"/> parameters, so no stale frame is ever read. Service
/// groups (<c>Output</c>, <c>Combat</c>, <c>Math</c>) are added here only when a migrated family consumes them.</summary>
internal sealed class EncounterContext
{
    public required GameArea Area { get; init; }
    public required InstanceState Instance { get; init; }
    public required EncounterRng Rng { get; init; }
}

/// <summary>The area's seeded randomness, wrapped so an encounter cannot reach <see cref="Random.Shared"/> by accident:
/// the same area and actions produce the same rolls, as the authored fights already expect.</summary>
internal sealed class EncounterRng(Random random)
{
    public int Next(int max) => random.Next(max);
    public int Next(int min, int max) => random.Next(min, max);
    public double NextDouble() => random.NextDouble();
}

/// <summary>A registered factory for one encounter family in one area. The host keeps one live object per
/// <c>(GameArea, Name)</c> and replaces the factory, not the live object, on a repeated registration.</summary>
internal sealed record EncounterRegistration(string Area, string Name, Func<EncounterContext, IEncounter> Factory);

/// <summary>The transitional adapter for today's <see cref="Game.EncounterBinding"/> rows: same delegates, same order,
/// one object per instance. A family replaces this with its own <see cref="IEncounter"/> in its migration commit.</summary>
internal sealed class StaticEncounterAdapter(
    Func<Player, Task>? bind,
    Func<Player, Task> step,
    Func<Player, Task>? leaving = null) : IEncounter
{
    public Task Bind(Player viewer) => bind?.Invoke(viewer) ?? Task.CompletedTask;
    public Task Step(Player runner, double now) => step(runner);
    public Task Leaving(Player player) => leaving?.Invoke(player) ?? Task.CompletedTask;
    public void Stop() { }
}
