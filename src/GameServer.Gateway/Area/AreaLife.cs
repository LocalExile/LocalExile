using System.Collections.Concurrent;
using GameServer.Core.Protocol.Instance;

/// <summary>
/// Component-driven wire replication flusher for <see cref="LifeComponent"/> (S→C <c>0x01b1</c>).
/// Each Player and Monster stores its own wire baseline and dirty flags directly on <see cref="LifeComponent"/>;
/// <see cref="AreaLife"/> maintains a zero-hash intrusive dirty list of <see cref="LifeComponent"/>s and flushes only
/// changed pools at the end of each frame.
/// </summary>
public sealed class AreaLife(World area)
{
    public const byte LifePool = 0, ManaPool = 1, EnergyShieldPool = 2;

    public static Func<Player, uint>? ReservedMana;
    public static Func<Player, (uint Flat, ushort PercentBp)>? ReservedManaWire;
    public static Func<Player, (uint Flat, ushort PercentBp)>? ReservedLifeWire;

    const byte Force = 1, LifeMark = 2, PoolsForce = 4, PoolsMark = 8, NoReason = ResourcePool.NoReason;

    readonly Lock dirtyGate = new();
    readonly List<LifeComponent> dirtyComponents = [];
    readonly List<LifeComponent> publishScratch = [];
    // Fallback only for non-entity objects (e.g. totems/golems without a LifeComponent).
    readonly ConcurrentDictionary<(uint Id, byte Pool), (uint Current, uint Reserved, ushort ReservedPctBp, byte Reason)> externalSet = new();
    readonly Dictionary<(uint Id, byte Pool), (uint Current, uint Reserved, ushort ReservedPctBp)> externalWritten = [];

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

    void MarkComponent(LifeComponent comp, byte flags, byte lifeReason, byte manaReason, byte esReason)
    {
        lock (dirtyGate)
        {
            comp.WireDirtyFlags |= flags;
            comp.WireLifeReason = MergeReason(comp.WireLifeReason, lifeReason);
            comp.WireManaReason = MergeReason(comp.WireManaReason, manaReason);
            comp.WireEsReason = MergeReason(comp.WireEsReason, esReason);
            if (!comp.InWireDirtyList)
            {
                comp.InWireDirtyList = true;
                dirtyComponents.Add(comp);
            }
        }
    }

    internal void Changed(uint monster) => Changed(monster, InstanceProtocol.LifeReasonHit);

    public void Changed(uint monster, byte reason)
    {
        if (area.EntityManager.FindById(monster)?.Life is { } comp)
            MarkComponent(comp, LifeMark, reason, NoReason, NoReason);
    }

    public void Changed(Player player) => Changed(player, InstanceProtocol.LifeReasonCost);
    public void Changed(Player player, byte reason) { player.LifeComp.PlayerSession = player; MarkComponent(player.LifeComp, LifeMark | PoolsMark, reason, reason, reason); }

    public void ChangedLife(Player player) => ChangedLife(player, InstanceProtocol.LifeReasonCost);
    public void ChangedLife(Player player, byte reason) { player.LifeComp.PlayerSession = player; MarkComponent(player.LifeComp, LifeMark, reason, NoReason, NoReason); }

    public void ResendPools(Player player) => ResendPools(player, InstanceProtocol.LifeReasonCost);
    public void ResendPools(Player player, byte reason) { player.LifeComp.PlayerSession = player; MarkComponent(player.LifeComp, PoolsForce, NoReason, reason, reason); }

    public void ChangedPool(Player player) => ChangedPool(player, InstanceProtocol.LifeReasonCost);
    public void ChangedPool(Player player, byte reason) { player.LifeComp.PlayerSession = player; MarkComponent(player.LifeComp, PoolsMark, NoReason, reason, reason); }

    public void ChangedMana(Player player, byte reason) { player.LifeComp.PlayerSession = player; MarkComponent(player.LifeComp, PoolsMark, NoReason, reason, NoReason); }
    public void ChangedEnergyShield(Player player, byte reason) { player.LifeComp.PlayerSession = player; MarkComponent(player.LifeComp, PoolsMark, NoReason, NoReason, reason); }

    public bool LifeChanged(Player player)
    {
        lock (dirtyGate) return (player.LifeComp.WireDirtyFlags & LifeMark) != 0;
    }

    public void LifePredicted(Player player)
    {
        player.LifeAheadOfWire = true;
        lock (dirtyGate)
        {
            player.LifeComp.WireDirtyFlags = (byte)(player.LifeComp.WireDirtyFlags & ~LifeMark);
            player.LifeComp.WireLifeReason = NoReason;
        }
    }

    public void Resend(Player player) => Resend(player, InstanceProtocol.LifeReasonCost);
    public void Resend(Player player, byte reason) { player.LifeComp.PlayerSession = player; MarkComponent(player.LifeComp, Force, reason, reason, reason); }

    public void Set(uint id, byte pool, uint current, uint reserved = 0) =>
        Set(id, pool, current, reserved, 0, InstanceProtocol.LifeReasonHit);

    public void Set(uint id, byte pool, uint current, uint reserved, ushort reservedPctBp,
        byte reason = InstanceProtocol.LifeReasonHit) => externalSet[(id, pool)] = (current, reserved, reservedPctBp, reason);

    public void RemovePlayer(Player player)
    {
        lock (dirtyGate)
        {
            player.LifeComp.ResetWireBaseline();
            dirtyComponents.Remove(player.LifeComp);
        }
    }

    public void Removed(uint id)
    {
        area.AssertOwner();
        if (area.EntityManager.FindById(id)?.Life is { } comp)
        {
            lock (dirtyGate)
            {
                comp.ResetWireBaseline();
                dirtyComponents.Remove(comp);
            }
        }
        externalWritten.Remove((id, LifePool));
        externalWritten.Remove((id, ManaPool));
        externalWritten.Remove((id, EnergyShieldPool));
        externalSet.TryRemove((id, LifePool), out _);
        externalSet.TryRemove((id, ManaPool), out _);
        externalSet.TryRemove((id, EnergyShieldPool), out _);
    }

    public void Publish()
    {
        area.AssertOwner();

        publishScratch.Clear();
        lock (dirtyGate)
        {
            if (dirtyComponents.Count > 0)
            {
                publishScratch.AddRange(dirtyComponents);
                dirtyComponents.Clear();
            }
        }

        if (publishScratch.Count > 0)
        {
            var lifeWire = Volatile.Read(ref ReservedLifeWire);
            var manaWire = Volatile.Read(ref ReservedManaWire);
            var manaFallback = Volatile.Read(ref ReservedMana);

            for (int i = 0; i < publishScratch.Count; i++)
            {
                var comp = publishScratch[i];
                byte marks, lifeReason, manaReason, esReason;
                lock (dirtyGate)
                {
                    marks = comp.WireDirtyFlags;
                    lifeReason = comp.WireLifeReason;
                    manaReason = comp.WireManaReason;
                    esReason = comp.WireEsReason;
                    comp.WireDirtyFlags = 0;
                    comp.WireLifeReason = comp.WireManaReason = comp.WireEsReason = NoReason;
                    comp.InWireDirtyList = false;
                }
                if (marks == 0) continue;

                var owner = comp.Owner;
                if (owner is not null && ReferenceEquals(owner.World, area) && owner.MonsterComp is { } mc)
                {
                    var m = mc.Body;
                    byte r = lifeReason == NoReason ? InstanceProtocol.LifeReasonHit : lifeReason;
                    WriteComponentLife(comp, owner.Id, m.Life, 0, (ushort)(Math.Clamp(m.LifeReservedPct, 0, 100) * 100), r, force: false);
                    continue;
                }

                var player = owner is not null && ReferenceEquals(owner.World, area) ? owner.PlayerComp?.Session : comp.PlayerSession;
                if (player is not null)
                {
                    if (player.Closed || !ReferenceEquals(player.Frames.Area, area) || !player.Connection.PlayerSent) continue;
                    bool force = (marks & Force) != 0, poolsForce = force || (marks & PoolsForce) != 0;
                    if (force || (marks & LifeMark) != 0)
                    {
                        var (flatLife, lifeBp) = lifeWire?.Invoke(player) ?? (player.PlayerReservedLife, (ushort)0);
                        byte lr = lifeReason == NoReason ? InstanceProtocol.LifeReasonCost : lifeReason;
                        WriteComponentLife(comp, player.Id, player.PlayerLife, flatLife, lifeBp, lr, force || player.LifeAheadOfWire);
                        player.LifeAheadOfWire = false;
                    }
                    if ((marks & (Force | PoolsForce | PoolsMark)) == 0) continue;
                    var (flatMana, manaBp) = manaWire?.Invoke(player) ?? (manaFallback?.Invoke(player) ?? 0, (ushort)0);
                    byte mr = manaReason == NoReason ? InstanceProtocol.LifeReasonCost : manaReason;
                    WriteComponentMana(comp, player.Id, player.PlayerMana, flatMana, manaBp, mr, poolsForce);
                    if (player.EnergyShield.Maximum > 0 || comp.WireEsSent)
                    {
                        byte er = esReason == NoReason ? InstanceProtocol.LifeReasonCost : esReason;
                        WriteComponentEs(comp, player.Id, player.EnergyShield.Current, er, poolsForce);
                    }
                }
            }
            publishScratch.Clear();
        }

        if (!externalSet.IsEmpty)
        {
            foreach (var kv in externalSet)
                if (externalSet.TryRemove(kv.Key, out var value))
                    WriteExternal(kv.Key.Id, kv.Key.Pool, value.Current, value.Reserved, value.ReservedPctBp, value.Reason);
        }
    }

    void WriteComponentLife(LifeComponent comp, uint id, uint current, uint reserved, ushort reservedPctBp, byte reason, bool force)
    {
        if (!force && comp.WireLifeSent && comp.WireLifeCurrent == current && comp.WireLifeReserved == reserved && comp.WireLifeReservedBp == reservedPctBp)
            return;
        comp.WireLifeSent = true;
        comp.WireLifeCurrent = current;
        comp.WireLifeReserved = reserved;
        comp.WireLifeReservedBp = reservedPctBp;
        area.Delta.Add(id, InstanceProtocol.LifeUpdate(id, current, reserved, LifePool, u2a: reservedPctBp, u2c: reason, orderKey: uint.MaxValue));
    }

    void WriteComponentMana(LifeComponent comp, uint id, uint current, uint reserved, ushort reservedPctBp, byte reason, bool force)
    {
        if (!force && comp.WireManaSent && comp.WireManaCurrent == current && comp.WireManaReserved == reserved && comp.WireManaReservedBp == reservedPctBp)
            return;
        comp.WireManaSent = true;
        comp.WireManaCurrent = current;
        comp.WireManaReserved = reserved;
        comp.WireManaReservedBp = reservedPctBp;
        area.Delta.Add(id, InstanceProtocol.LifeUpdate(id, current, reserved, ManaPool, u2a: reservedPctBp, u2c: reason, orderKey: uint.MaxValue));
    }

    void WriteComponentEs(LifeComponent comp, uint id, uint current, byte reason, bool force)
    {
        if (!force && comp.WireEsSent && comp.WireEsCurrent == current)
            return;
        comp.WireEsSent = true;
        comp.WireEsCurrent = current;
        area.Delta.Add(id, InstanceProtocol.LifeUpdate(id, current, 0, EnergyShieldPool, u2a: 0, u2c: reason, orderKey: uint.MaxValue));
    }

    void WriteExternal(uint id, byte pool, uint current, uint reserved, ushort reservedPctBp, byte reason)
    {
        if (externalWritten.TryGetValue((id, pool), out var was) && was == (current, reserved, reservedPctBp)) return;
        externalWritten[(id, pool)] = (current, reserved, reservedPctBp);
        area.Delta.Add(id, InstanceProtocol.LifeUpdate(id, current, reserved, pool, u2a: reservedPctBp, u2c: reason, orderKey: uint.MaxValue));
    }
}
