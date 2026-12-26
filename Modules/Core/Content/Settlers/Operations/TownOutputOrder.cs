using GameServer.Modules.Settlers.Town;

namespace GameServer.Modules.Settlers.Operations;

/// <summary>
/// Sends what a town's commits changed in commit order, without holding the town meanwhile. A commit takes its turn
/// under the town lock and sends once every earlier turn is over: a slow client delays later output, never a later
/// commit. A town is listed only while one of its turns is open.
/// </summary>
internal static class TownOutputOrder
{
    static readonly Lock Gate = new();
    static readonly Dictionary<TownScope, Turn> Last = [];

    internal static int OpenTowns { get { lock (Gate) return Last.Count; } }

    /// <summary>The next turn of the town. Call it under the town lock, and always dispose the turn.</summary>
    public static Turn Take(string account, string league)
    {
        var scope = TownScope.Of(account, league);
        lock (Gate)
        {
            var turn = new Turn(scope, Last.TryGetValue(scope, out var before) ? before.Over : Task.CompletedTask);
            Last[scope] = turn;
            return turn;
        }
    }

    internal sealed class Turn(TownScope scope, Task before) : IDisposable
    {
        readonly TaskCompletionSource _over = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int _disposed;

        /// <summary>Completes once every earlier turn is over.</summary>
        public Task Ready => before;
        internal Task Over => _over.Task;

        // A turn given up before it was ready still ends after the earlier ones, so the next cannot overtake them.
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            if (before.IsCompleted) End();
            else before.ContinueWith(static (_, turn) => ((Turn)turn!).End(), this, CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        void End()
        {
            lock (Gate)
                if (Last.TryGetValue(scope, out var last) && ReferenceEquals(last, this)) Last.Remove(scope);
            _over.TrySetResult();
        }
    }
}
