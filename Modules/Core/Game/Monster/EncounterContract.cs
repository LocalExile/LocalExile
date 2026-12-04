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
    public required EncounterOutput Output { get; init; }
    public required EncounterMath Formulas { get; init; }
    public required BossCombat Combat { get; init; }
}

/// <summary>Presentation and per-viewer sends. It delegates to the framework's helpers in this stage; only helpers a
/// migrated family consumes are added, so it never becomes a second <c>Game</c>.</summary>
internal sealed class EncounterOutput
{
    public Task SendWorldRecord(Player player, uint id, byte[] bytes, string? log) =>
        Game.SendWorldRecord(player, id, bytes, log);

    public Task AreaDelay(Player player, double seconds) => Game.AreaDelay(player, seconds);

    public Task<bool> SendWorldCreate(Player player, uint id, Func<byte[]?> create, string? log = null,
        Func<bool>? still = null, bool wake = false, bool awaitBirth = true) =>
        Game.SendWorldCreate(player, id, create, log, still, wake, awaitBirth);
}

/// <summary>Shared combat/math helpers an encounter uses. Pure or read-only; no per-fight state.</summary>
internal sealed class EncounterMath
{
    public bool InGracePeriod(Player player) => Game.InGracePeriod(player);

    public double ActionFactor(SpawnedMonster monster, double now) => Game.MonsterActionFactor(monster, now);
}

/// <summary>Shared combat primitives an encounter uses: visibility/shield toggles and per-player debuffs. Pure
/// forwarding in this stage; implementations move here only when a family's live behavior has been checked.</summary>
internal sealed class BossCombat
{
    public Task SetWorldHidden(Player player, uint id, SpawnedMonster monster, bool hidden) =>
        Game.SetWorldHidden(player, id, monster, hidden);

    public void SetEncounterProximityShield(GameArea area, SpawnedMonster monster, int radius) =>
        Game.SetEncounterProximityShield(area, monster, radius);

    public void SetChargeProjectileBlock(SpawnedMonster monster, double until) =>
        Game.SetChargeProjectileBlock(monster, until);

    public Task AddPlayerDebuff(Player player, ushort row, uint caster, IReadOnlyDictionary<uint, int> stats,
        double seconds) => Game.AddPlayerDebuff(player, row, caster, stats, seconds);

    public Task HoldPlayerDebuff(Player player, object holder, ushort row, uint caster,
        IReadOnlyDictionary<uint, int> stats) => Game.HoldPlayerDebuff(player, holder, row, caster, stats);

    public Task ReleasePlayerDebuff(Player player, object holder) => Game.ReleasePlayerDebuff(player, holder);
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
internal sealed record EncounterRegistration(string Area, string Name, Func<EncounterContext, IEncounter> Factory)
{
    /// <summary>Registered under this area id, the row runs in every area after that area's exact rows. The Atlas
    /// family needs it: its bosses appear in many map/arena areas, so a list of area ids would drift from the data.</summary>
    internal const string AllAreas = "*";
}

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
