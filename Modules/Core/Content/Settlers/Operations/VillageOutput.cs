using GameServer.Core.Protocol.Instance;
using GameServer.Data;
using GameServer.Modules.Settlers.Town;

namespace GameServer.Modules.Settlers.Operations;

/// <summary>One commit's change of shared row 87 or 88, as each client of the town is told of it.</summary>
internal sealed record RowChange(
    byte Row, IReadOnlyList<uint> Removed, IReadOnlyList<InventoryItem> Added, string Label)
{
    public Task SendAsync(Player to) => VillageSharedInventories.TryOutputAsync(to, Label, () =>
        Send(to, InstanceItems.InventoryChange(PlayerInventories.InventoryId(Row), ItemsOf(to).NextRevision(Row),
            Removed, Added), Label));
}

/// <summary>
/// Sends each client the row changes of its town's commits, in commit order. A commit takes a place in every client's
/// queue under the town lock, so a client that does not read delays only its own output: never a commit, nor another
/// client. A client is listed only while it has an open place.
/// </summary>
internal static class VillageOutput
{
    static readonly Lock Gate = new();
    static readonly Dictionary<Player, Task> Last = [];

    /// <summary>
    /// Commits <paramref name="change"/> in one town transaction: it returns the row changes to send, null when it
    /// changed nothing. The town's other clients are sent them apart from the caller; the acting player's are left to
    /// the returned turn, which the caller disposes. <paramref name="ownOnly"/> tells no other client.
    /// </summary>
    public static Turn? Commit(IOperationsHost host, Player actor, string account, string league,
        Func<IReadOnlyList<RowChange>?> change, bool ownOnly = false)
    {
        IReadOnlyList<RowChange>? changes = null;
        List<Place> others = [];
        Turn? turn = null;
        try
        {
            host.WithTownTransaction(account, league, () =>
            {
                changes = change();
                if (changes is null) return;
                var peers = ownOnly || changes.Count == 0 ? []
                    : VillageTownService.OnlinePlayersInScope(TownScope.Of(account, league));
                lock (Gate)
                {
                    turn = new Turn(new Place(actor), changes);
                    foreach (var peer in peers)
                        if (!ReferenceEquals(peer, actor)) others.Add(new Place(peer));
                }
            });
        }
        catch
        {
            // The save failed after the places were taken: they must not hold up the clients' later output.
            foreach (var place in others) place.EndInOrder();
            turn?.Dispose();
            throw;
        }
        foreach (var place in others) _ = Detach(() => SendAllAsync(place, changes!));
        return turn;
    }

    static async Task SendAllAsync(Place place, IReadOnlyList<RowChange> changes)
    {
        await place.Before;
        try
        {
            foreach (var change in changes)
                if (place.Reachable) await change.SendAsync(place.Client);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[settlers] shared village rows not sent to {CharacterName(place.Client)}: {ex}");
        }
        finally { place.EndInOrder(); }
    }

    /// <summary>Runs output apart from the caller, without its AsyncLocal output delegates.</summary>
    public static Task Detach(Func<Task> send)
    {
        if (ExecutionContext.IsFlowSuppressed()) return Task.Run(send);
        using (ExecutionContext.SuppressFlow()) return Task.Run(send);
    }

    /// <summary>A place in one client's queue, taken under <see cref="Gate"/>. Its output was made for one visit: a
    /// client that has entered another area since got the rows anew with it.</summary>
    internal sealed class Place
    {
        readonly TaskCompletionSource _over = new(TaskCreationOptions.RunContinuationsAsynchronously);
        readonly long _visit;

        public Place(Player client)
        {
            Client = client;
            _visit = VillageTownService.VisitOf(client);
            Before = Last.GetValueOrDefault(client, Task.CompletedTask);
            Last[client] = _over.Task;
        }

        public Player Client { get; }
        public Task Before { get; }
        public bool Reachable =>
            !Client.Closed && !Client.LeavingArea && VillageTownService.VisitOf(Client) == _visit;

        /// <summary>Ends the place once those before it have ended, so that a place given up early lets no later
        /// output overtake them.</summary>
        public void EndInOrder()
        {
            if (Before.IsCompleted) End();
            else Before.ContinueWith(static (_, place) => ((Place)place!).End(), this, CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        void End()
        {
            lock (Gate)
                if (Last.TryGetValue(Client, out var last) && ReferenceEquals(last, _over.Task)) Last.Remove(Client);
            _over.TrySetResult();
        }
    }

    /// <summary>The acting player's place, and the row changes its caller sends there.</summary>
    internal sealed class Turn : IDisposable
    {
        readonly Place _own;

        internal Turn(Place own, IReadOnlyList<RowChange> changes) => (_own, Changes) = (own, changes);

        public IReadOnlyList<RowChange> Changes { get; }

        /// <summary>Completes once the player's earlier output is sent.</summary>
        public Task Ready => _own.Before;

        public Task SendAsync(RowChange change) => _own.Reachable ? change.SendAsync(_own.Client) : Task.CompletedTask;

        public async Task SendAllAsync()
        {
            foreach (var change in Changes) await SendAsync(change);
        }

        public void Dispose() => _own.EndInOrder();
    }
}
