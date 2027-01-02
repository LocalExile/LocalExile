using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;

/// <summary>
/// A trade between two players in one instance. Each client shows two offer inventories (manager 1): its own offer
/// (<see cref="Program.PlayerTradeMine"/>) and the other player's (<see cref="Program.PlayerTradeTheirs"/>). An offered
/// item stays reserved in its owner's inventory (PlayerInventories.Offer, hidden from that client like a sale) until the
/// trade completes or ends. Guarded by its own lock; the sends happen outside it.
/// </summary>
public sealed class PlayerTrade(Player a, Player b)
{
    public readonly Player A = a, B = b;
    public readonly object Lock = new();
    public bool Over;
    /// <summary>Monotonic <see cref="System.Diagnostics.Stopwatch.GetTimestamp"/> deadline before which trade accepts
    /// are rejected after an offer modification (0 when unlocked).</summary>
    public long AcceptLockUntilTicks;
    /// <summary>Per client: the revision of its own offer inventory and of the other's, as last sent to it.
    /// <c>0x00c0</c> AddInventory initializes client <c>Inventory+0x1e8</c> to <c>1</c> (<c>0x1421f4753</c>).</summary>
    public readonly Dictionary<Player, (uint Mine, uint Theirs)> Revisions = new() { [a] = (1, 1), [b] = (1, 1) };
    /// <summary>Per client: the revision of the other's offer it accepted, or null.</summary>
    public readonly Dictionary<Player, uint?> Accepted = new() { [a] = null, [b] = null };
    /// <summary>Per offering client: its item id → the id the other client sees it under (its own id space).</summary>
    public readonly Dictionary<Player, Dictionary<uint, uint>> Views = new() { [a] = [], [b] = [] };

    /// <summary>Items absent from each owner's inventory view. An offer can be cancelled before its removal is sent.</summary>
    public readonly Dictionary<Player, HashSet<uint>> Hidden = new() { [a] = [], [b] = [] };

    /// <summary>Per client: monotonic sequence number for <c>0x00b8</c> trade-state snapshots.</summary>
    public readonly Dictionary<Player, long> StateSeq = new() { [a] = 0, [b] = 0 };

    public Player Other(Player c) => ReferenceEquals(c, A) ? B : A;
}
