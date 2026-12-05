using GameServer.Modding;

namespace GameServer.Gateway.Tests;

/// <summary>Keeps area time fixed while a test performs actions or supplies explicit timestamps.</summary>
internal sealed class FixedAreaClock : IPlayerUpdateSchedule, IDisposable
{
    readonly PlayerUpdatesState? previous = Game.AreaUpdateContext.Value;

    public FixedAreaClock(IModuleLifetime lifetime) => Game.AreaUpdateContext.Value = new(lifetime, this);

    public double Now(Player player) => 1;
    public Task Wait(int milliseconds, CancellationToken stopping) => Task.CompletedTask;
    public void Dispose() => Game.AreaUpdateContext.Value = previous;
}
