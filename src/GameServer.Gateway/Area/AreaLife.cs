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

    /// <summary>A player's mana reservation split into wire flat points (+0x24) and percent basis points (+0x2a,
    /// 0..10000) so the client's <c>0x1401f2340</c> (<c>ceil(u2a * max / 10000) + flat</c>) matches total reserved
    /// without double-counting. Falls back to <see cref="ReservedMana"/> with 0 bp when unset.</summary>
    public static Func<Player, (uint Flat, ushort PercentBp)>? ReservedManaWire;

    /// <summary>A player's life reservation split into wire flat points (+0x24) and percent basis points (+0x2a,
    /// 0..10000). Falls back to <see cref="Player.PlayerReservedLife"/> with 0 bp when unset.</summary>
    public static Func<Player, (uint Flat, ushort PercentBp)>? ReservedLifeWire;

    readonly ConcurrentDictionary<uint, byte> monsters = new();
    // A marked player's pools to write: Force writes even an unchanged value, LifeMark that its life may have changed,
    // PoolsMark that its mana or energy shield may have changed. Each pool keeps its highest-priority u2c reason for
    // the frame (0x141e70550 fires OnDamageTaken only when new < old and (u2c & 0xfd) == 0).
    const byte Force = 1, LifeMark = 2, PoolsForce = 4, PoolsMark = 8, NoReason = 0xff;
    readonly record struct PlayerMark(byte Flags, byte LifeReason = NoReason, byte ManaReason = NoReason, byte EsReason = NoReason);
    readonly ConcurrentDictionary<Player, PlayerMark> players = new(ReferenceEqualityComparer.Instance);
    readonly Dictionary<(uint Id, byte Pool), (uint Current, uint Reserved, ushort ReservedPctBp)> written = [];
    readonly ConcurrentDictionary<(uint Id, byte Pool), (uint Current, uint Reserved, ushort ReservedPctBp, byte Reason)> set = new();

    static int ReasonPriority(byte reason) => reason switch
    {
        InstanceProtocol.LifeReasonCull => 4,
        InstanceProtocol.LifeReasonHit => 3,
        InstanceProtocol.LifeReasonDegen => 2,
        InstanceProtocol.LifeReasonClamp => 1,
        InstanceProtocol.LifeReasonCost => 0,
        _ => 2,
    };

    static byte MergeReason(byte existing, byte incoming) =>
        existing == NoReason ? incoming
        : incoming == NoReason ? existing
        : ReasonPriority(incoming) >= ReasonPriority(existing) ? incoming : existing;

    internal void Changed(uint monster) => Changed(monster, InstanceProtocol.LifeReasonHit);

    /// <summary>Marks a monster's life pool as changed with explicit S→C 0x01b1 <c>u2c</c> change reason.</summary>
    public void Changed(uint monster, byte reason) =>
        monsters.AddOrUpdate(monster, static (_, r) => r, static (_, existing, r) => MergeReason(existing, r), reason);

    void MarkPlayer(Player player, byte flags, byte lifeReason, byte manaReason, byte esReason)
    {
        var delta = new PlayerMark(flags, lifeReason, manaReason, esReason);
        players.AddOrUpdate(player,
            static (_, d) => d,
            static (_, m, d) => new((byte)(m.Flags | d.Flags),
                MergeReason(m.LifeReason, d.LifeReason),
                MergeReason(m.ManaReason, d.ManaReason),
                MergeReason(m.EsReason, d.EsReason)),
            delta);
    }

    /// <summary>The player's pools may have changed: life, mana and energy shield are all compared at the frame's end.</summary>
    public void Changed(Player player) => Changed(player, InstanceProtocol.LifeReasonCost);

    /// <summary>The player's pools may have changed with explicit <c>u2c</c> change reason.</summary>
    public void Changed(Player player, byte reason) => MarkPlayer(player, LifeMark | PoolsMark, reason, reason, reason);

    /// <summary>The player's life may have changed (their mana and energy shield did not): only life is compared at the frame's end.</summary>
    public void ChangedLife(Player player) => ChangedLife(player, InstanceProtocol.LifeReasonCost);

    /// <summary>The player's life may have changed with explicit <c>u2c</c> change reason.</summary>
    public void ChangedLife(Player player, byte reason) => MarkPlayer(player, LifeMark, reason, NoReason, NoReason);

    /// <summary>The client changed its mana or energy shield ahead of the server: they are written even unchanged, Life not.</summary>
    public void ResendPools(Player player) => ResendPools(player, InstanceProtocol.LifeReasonCost);

    /// <summary>Resends mana and energy shield with explicit <c>u2c</c> change reason.</summary>
    public void ResendPools(Player player, byte reason) => MarkPlayer(player, PoolsForce, NoReason, reason, reason);

    /// <summary>The player's mana or energy shield may have changed (their life did not).</summary>
    public void ChangedPool(Player player) => ChangedPool(player, InstanceProtocol.LifeReasonCost);

    /// <summary>The player's mana or energy shield may have changed with explicit <c>u2c</c> change reason.</summary>
    public void ChangedPool(Player player, byte reason) => MarkPlayer(player, PoolsMark, NoReason, reason, reason);

    /// <summary>The player's mana may have changed with explicit <c>u2c</c> change reason.</summary>
    public void ChangedMana(Player player, byte reason) => MarkPlayer(player, PoolsMark, NoReason, reason, NoReason);

    /// <summary>The player's energy shield may have changed with explicit <c>u2c</c> change reason.</summary>
    public void ChangedEnergyShield(Player player, byte reason) => MarkPlayer(player, PoolsMark, NoReason, NoReason, reason);

    /// <summary>Whether something marked the player's life since the last frame's end.</summary>
    public bool LifeChanged(Player player) => players.TryGetValue(player, out var mark) && (mark.Flags & LifeMark) != 0;

    /// <summary>The life steps since the last <see cref="LifeChanged"/> check were ones the client predicts itself (its life
    /// recovery rate): their marks go, and the life is written the next time anything else changes it, whatever it was
    /// when the area last wrote it.</summary>
    public void LifePredicted(Player player)
    {
        player.LifeAheadOfWire = true;
        players.AddOrUpdate(player, default(PlayerMark),
            static (_, m) => m with { Flags = (byte)(m.Flags & ~LifeMark), LifeReason = NoReason });
    }

    /// <summary>The client changed its own pools ahead of the server (a cost it paid, Eldritch Battery): the frame's end
    /// writes them even when the server's values have not changed.</summary>
    public void Resend(Player player) => Resend(player, InstanceProtocol.LifeReasonCost);

    /// <summary>Resends all player pools with explicit <c>u2c</c> change reason.</summary>
    public void Resend(Player player, byte reason) => MarkPlayer(player, Force, reason, reason, reason);

    /// <summary>A pool the area keeps outside its monsters and players (a totem's life, a golem's energy shield).</summary>
    public void Set(uint id, byte pool, uint current, uint reserved = 0) =>
        Set(id, pool, current, reserved, 0, InstanceProtocol.LifeReasonHit);

    /// <summary>A pool the area keeps outside its monsters and players with explicit reserved basis points and change reason.</summary>
    public void Set(uint id, byte pool, uint current, uint reserved, ushort reservedPctBp,
        byte reason = InstanceProtocol.LifeReasonHit) => set[(id, pool)] = (current, reserved, reservedPctBp, reason);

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
            if (monsters.TryRemove(id, out byte reason) && area.Monsters.TryGetValue(id, out var m))
                Write(id, LifePool, m.Life, 0, (ushort)(Math.Clamp(m.LifeReservedPct, 0, 100) * 100), reason, false);
        }
        foreach (var key in set.Keys)
            if (set.TryRemove(key, out var value))
                Write(key.Id, key.Pool, value.Current, value.Reserved, value.ReservedPctBp, value.Reason, false);
        var lifeWire = Volatile.Read(ref ReservedLifeWire);
        var manaWire = Volatile.Read(ref ReservedManaWire);
        var manaFallback = Volatile.Read(ref ReservedMana);
        foreach (var player in players.Keys)
        {
            if (!players.TryRemove(player, out var mark)) continue;
            byte marks = mark.Flags;
            // A player not written now (closed, elsewhere, not sent yet) keeps LifeAheadOfWire: nothing was written, so the
            // last written value is still behind and the next write must not be skipped as unchanged.
            if (player.Closed || !ReferenceEquals(player.Frames.Area, area) || !player.Connection.PlayerSent) continue;
            bool force = (marks & Force) != 0, poolsForce = force || (marks & PoolsForce) != 0;
            if (force || (marks & LifeMark) != 0)
            {
                var (flatLife, lifeBp) = lifeWire?.Invoke(player) ?? (player.PlayerReservedLife, (ushort)0);
                byte lifeReason = mark.LifeReason == NoReason ? InstanceProtocol.LifeReasonCost : mark.LifeReason;
                // Life regeneration the client predicted was never written: what was written may equal the value now.
                Write(player.Id, LifePool, player.PlayerLife, flatLife, lifeBp, lifeReason, force || player.LifeAheadOfWire);
                player.LifeAheadOfWire = false;
            }
            // No mana or energy shield change was marked (a pure predicted-life frame leaves no pool bit):
            // skip the pool writes, so a cleared LifeMark does not cost a ReservedMana walk every frame.
            if ((marks & (Force | PoolsForce | PoolsMark)) == 0) continue;
            var (flatMana, manaBp) = manaWire?.Invoke(player) ?? (manaFallback?.Invoke(player) ?? 0, (ushort)0);
            byte manaReason = mark.ManaReason == NoReason ? InstanceProtocol.LifeReasonCost : mark.ManaReason;
            Write(player.Id, ManaPool, player.PlayerMana, flatMana, manaBp, manaReason, poolsForce);
            if (player.EnergyShield.Maximum > 0 || written.ContainsKey((player.Id, EnergyShieldPool)))
            {
                byte esReason = mark.EsReason == NoReason ? InstanceProtocol.LifeReasonCost : mark.EsReason;
                Write(player.Id, EnergyShieldPool, player.EnergyShield.Current, 0, 0, esReason, poolsForce);
            }
        }
    }

    void Write(uint id, byte pool, uint current, uint reserved, ushort reservedPctBp, byte reason, bool force)
    {
        if (!force && written.TryGetValue((id, pool), out var was) && was == (current, reserved, reservedPctBp)) return;
        written[(id, pool)] = (current, reserved, reservedPctBp);
        area.Delta.Add(id, InstanceProtocol.LifeUpdate(id, current, reserved, pool, u2a: reservedPctBp, u2c: reason, orderKey: uint.MaxValue));
    }
}
