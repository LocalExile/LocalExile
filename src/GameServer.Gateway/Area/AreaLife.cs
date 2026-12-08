using System.Collections.Concurrent;
using GameServer.Core.Protocol.Instance;

/// <summary>
/// The Life component of the area's entities (S→C 0x1b1: life, mana and energy shield pools with their reserved amounts).
/// A monster or player whose pools may have changed is marked; the frame's end writes each pool that differs from what
/// the area wrote the frame before, once, in the frame's last phase (after the frame's hits and actions; the client fires
/// the death slot when life drops below 1).
/// </summary>
public sealed class AreaLife(GameArea area)
{
    public const byte LifePool = 0, ManaPool = 1, EnergyShieldPool = 2;

    /// <summary>A player's reserved mana (the game's reservation rules); 0 without them.</summary>
    public static Func<Player, uint>? ReservedMana;

    readonly ConcurrentDictionary<uint, byte> monsters = new();
    // A marked player's pools to write: Force writes even an unchanged value, LifeMark that its life may have changed,
    // PoolsMark that its mana or energy shield may have changed.
    const byte Force = 1, LifeMark = 2, PoolsForce = 4, PoolsMark = 8;
    readonly ConcurrentDictionary<Player, byte> players = new(ReferenceEqualityComparer.Instance);
    readonly Dictionary<(uint Id, byte Pool), (uint Current, uint Reserved)> written = [];
    readonly ConcurrentDictionary<(uint Id, byte Pool), (uint Current, uint Reserved)> set = new();

    internal void Changed(uint monster) => monsters.TryAdd(monster, 0);

    /// <summary>The player's pools may have changed: life, mana and energy shield are all compared at the frame's end.</summary>
    public void Changed(Player player) => players.AddOrUpdate(player, LifeMark | PoolsMark, static (_, marks) => (byte)(marks | LifeMark | PoolsMark));

    /// <summary>The player's life may have changed (their mana and energy shield did not): only life is compared at the frame's end.</summary>
    public void ChangedLife(Player player) => players.AddOrUpdate(player, LifeMark, static (_, marks) => (byte)(marks | LifeMark));

    /// <summary>The client changed its mana or energy shield ahead of the server: they are written even unchanged, Life not.</summary>
    public void ResendPools(Player player) => players.AddOrUpdate(player, PoolsForce, static (_, marks) => (byte)(marks | PoolsForce));

    /// <summary>The player's mana or energy shield may have changed (their life did not).</summary>
    public void ChangedPool(Player player) => players.AddOrUpdate(player, PoolsMark, static (_, marks) => (byte)(marks | PoolsMark));

    /// <summary>Whether something marked the player's life since the last frame's end.</summary>
    public bool LifeChanged(Player player) => players.TryGetValue(player, out byte marks) && (marks & LifeMark) != 0;

    /// <summary>The life steps since the last <see cref="LifeChanged"/> check were ones the client predicts itself (its life
    /// recovery rate): their marks go, and the life is written the next time anything else changes it, whatever it was
    /// when the area last wrote it.</summary>
    public void LifePredicted(Player player)
    {
        player.LifeAheadOfWire = true;
        players.AddOrUpdate(player, 0, static (_, marks) => (byte)(marks & ~LifeMark));
    }

    /// <summary>The client changed its own pools ahead of the server (a cost it paid, Eldritch Battery): the frame's end
    /// writes them even when the server's values have not changed.</summary>
    public void Resend(Player player) => players.AddOrUpdate(player, Force, static (_, marks) => (byte)(marks | Force));

    /// <summary>A pool the area keeps outside its monsters and players (a totem's life, a golem's energy shield).</summary>
    public void Set(uint id, byte pool, uint current, uint reserved = 0) => set[(id, pool)] = (current, reserved);

    /// <summary>Forgets a departing player so empty areas whose driver has stopped do not retain closed sessions.</summary>
    public void RemovePlayer(Player player) => players.TryRemove(player, out _);

    /// <summary>An entity left the area: a later object with its id starts from nothing.</summary>
    public void Removed(uint id)
    {
        area.AssertOwner();
        foreach (byte pool in (byte[])[LifePool, ManaPool, EnergyShieldPool]) { written.Remove((id, pool)); set.TryRemove((id, pool), out _); }
        monsters.TryRemove(id, out _);
    }

    public void Publish()
    {
        area.AssertOwner();
        foreach (var id in monsters.Keys)
        {
            monsters.TryRemove(id, out _);
            if (area.Monsters.TryGetValue(id, out var m)) Write(id, LifePool, m.Life, 0, false);
        }
        foreach (var key in set.Keys)
            if (set.TryRemove(key, out var value)) Write(key.Id, key.Pool, value.Current, value.Reserved, false);
        foreach (var player in players.Keys)
        {
            players.TryRemove(player, out byte marks);
            // A player not written now (closed, elsewhere, not sent yet) keeps LifeAheadOfWire: nothing was written, so the
            // last written value is still behind and the next write must not be skipped as unchanged.
            if (player.Closed || !ReferenceEquals(player.Frames.Area, area) || !player.Connection.PlayerSent) continue;
            bool force = (marks & Force) != 0, poolsForce = force || (marks & PoolsForce) != 0;
            if (force || (marks & LifeMark) != 0)
            {
                // Life regeneration the client predicted was never written: what was written may equal the value now.
                Write(player.Id, LifePool, player.PlayerLife, player.PlayerReservedLife, force || player.LifeAheadOfWire);
                player.LifeAheadOfWire = false;
            }
            // No mana or energy shield change was marked (a pure predicted-life frame leaves no pool bit):
            // skip the pool writes, so a cleared LifeMark does not cost a ReservedMana walk every frame.
            if ((marks & (Force | PoolsForce | PoolsMark)) == 0) continue;
            Write(player.Id, ManaPool, player.PlayerMana, ReservedMana?.Invoke(player) ?? 0, poolsForce);
            if (player.EnergyShield.Maximum > 0 || written.ContainsKey((player.Id, EnergyShieldPool)))
                Write(player.Id, EnergyShieldPool, player.EnergyShield.Current, 0, poolsForce);
        }
    }

    void Write(uint id, byte pool, uint current, uint reserved, bool force)
    {
        if (!force && written.TryGetValue((id, pool), out var was) && was == (current, reserved)) return;
        written[(id, pool)] = (current, reserved);
        area.Delta.Add(id, InstanceProtocol.LifeUpdate(id, current, reserved, pool, orderKey: uint.MaxValue));
    }
}
