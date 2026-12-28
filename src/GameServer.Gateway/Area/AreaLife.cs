using System.Runtime.InteropServices;
using GameServer.Core.Protocol.Instance;

/// <summary>
/// The Life component of the area's entities (S→C 0x1b1: life, mana and energy shield pools with their reserved amounts).
/// Each pool keeps its transitions until publication. The client observes damage and death on the edge, even if
/// recovery leaves the final value unchanged.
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

    const int MaxSteps = 16;
    readonly record struct Step(uint Current, uint Flat, ushort Bp, byte Reason, WorldOrder Order, bool Force, int Next = -1);
    struct Pool
    {
        public Player? Player;
        public Player.AreaRegistration? Registration;
        public SpawnedMonster? Monster;
        public int First, Previous, Last, Count;
        public (uint Before, byte Reason, WorldOrder Order)? Loss;
    }

    // Reuse the two frame buffers including their backing storage. Producers can mark during publication.
    sealed class Batch
    {
        public readonly Dictionary<(uint Id, byte Pool), Pool> Pools = [];
        public readonly List<Step> Steps = [];
    }
    readonly Lock gate = new();
    Batch pending = new(), publishing = new();
    readonly Dictionary<(uint Id, byte Pool), (uint Current, uint Flat, ushort Bp, Player.AreaRegistration? Owner)> written = [];

    void Queue(uint id, byte pool, Step value, Player? player = null, SpawnedMonster? monster = null)
    {
        lock (gate)
        {
            var registration = player?.Registration.Entity;
            if (registration is not null && !registration.CurrentEntity(area)) return;
            ref var p = ref CollectionsMarshal.GetValueRefOrAddDefault(pending.Pools, (id, pool), out _);
            // An id may be reused between removal and publication.
            if (monster != null && p.Monster != null && monster != p.Monster
                || player != null && p.Player != null && registration != p.Registration) p = default;
            if (player != null) (p.Player, p.Registration) = (player, registration);
            if (monster != null) p.Monster = monster;
            if (p.Loss is { } loss && value.Current < loss.Before)
            {
                value = value with { Reason = loss.Reason, Order = loss.Order };
                p.Loss = null;
            }
            var steps = pending.Steps;
            if (p.Count == 0) p.First = steps.Count;
            else
            {
                var last = steps[p.Last];
                // A setter marks the new value before the caller supplies the precise reason. A later generic
                // dirty mark or forced resync must not turn that hit back into a cost.
                if (last.Current == value.Current && last.Flat == value.Flat && last.Bp == value.Bp)
                {
                    if (player != null && value.Reason == InstanceProtocol.LifeReasonCost)
                        value = last with { Force = value.Force };
                    if (last.Reason == value.Reason && last.Order == value.Order
                        || player != null && last.Reason == InstanceProtocol.LifeReasonCost)
                    {
                        steps[p.Last] = value with { Force = last.Force || value.Force };
                        return;
                    }
                    // The value can stay put when only the reason or causal action changes.
                    value = value with { Force = true };
                }
                // On overflow retain the first transitions (especially damage) and the authoritative endpoint.
                if (p.Count == MaxSteps)
                {
                    // Keep the lowest life reached in the overflow tail as well as its final value.
                    // A recovery must not replace the only record of a lethal hit.
                    if (pool == LifePool && last.Current < steps[p.Previous].Current && last.Current < value.Current)
                        steps[p.Previous] = last with { Next = p.Last, Force = last.Force || steps[p.Previous].Force };
                    steps[p.Last] = value with { Force = last.Force || value.Force };
                    return;
                }
                p.Previous = p.Last;
                steps[p.Last] = last with { Next = steps.Count };
            }
            p.Last = steps.Count;
            p.Count++;
            steps.Add(value);
        }
    }

    internal void Changed(uint id, SpawnedMonster monster, byte reason = InstanceProtocol.LifeReasonHit) =>
        Queue(id, LifePool, new(monster.Life, 0, (ushort)(Math.Clamp(monster.LifeReservedPct, 0, 100) * 100), reason, new(id), false), monster: monster);

    public void Changed(uint monster, byte reason)
    {
        if (area.Monsters.TryGetValue(monster, out var m)) Changed(monster, m, reason);
    }

    // Damage calculation returns the loss to its caller. Tag the subsequent assignment, not the pre-hit value.
    public void LosingLife(Player player, byte reason, WorldOrder order = default)
    {
        lock (gate)
        {
            var registration = player.Registration.Entity;
            if (!registration.CurrentEntity(area)) return;
            ref var p = ref CollectionsMarshal.GetValueRefOrAddDefault(pending.Pools, (player.Id, LifePool), out _);
            if (p.Player != null && p.Registration != registration) p = default;
            (p.Player, p.Registration) = (player, registration);
            p.Loss = (player.PlayerLife, reason, order == default ? new(player.Id) : order);
        }
    }

    public void LosingLife(SpawnedMonster monster, byte reason, WorldOrder order)
    {
        lock (gate)
        {
            uint id = monster.ObjectId;
            ref var p = ref CollectionsMarshal.GetValueRefOrAddDefault(pending.Pools, (id, LifePool), out _);
            if (p.Monster != null && p.Monster != monster) p = default;
            p.Monster = monster;
            p.Loss = (monster.Life, reason, order == default ? new(id) : order);
        }
    }

    void Mark(Player player, byte pool, byte reason, bool force = false, WorldOrder order = default)
    {
        uint current = pool switch
        {
            LifePool => player.PlayerLife,
            ManaPool => player.PlayerMana,
            _ => player.EnergyShield.Current
        };
        Queue(player.Id, pool, new(current, 0, 0, reason, order == default ? new(player.Id) : order, force), player);
    }

    public void Changed(Player player) => Changed(player, InstanceProtocol.LifeReasonCost);
    public void Changed(Player player, byte reason) { ChangedLife(player, reason); ChangedPool(player, reason); }
    public void ChangedLife(Player player) => ChangedLife(player, InstanceProtocol.LifeReasonCost);
    public void ChangedLife(Player player, byte reason) => Mark(player, LifePool, reason);
    public void ChangedPool(Player player) => ChangedPool(player, InstanceProtocol.LifeReasonCost);
    public void ChangedPool(Player player, byte reason) { ChangedMana(player, reason); ChangedEnergyShield(player, reason); }
    public void ChangedMana(Player player, byte reason) => Mark(player, ManaPool, reason);
    public void ChangedEnergyShield(Player player, byte reason) => Mark(player, EnergyShieldPool, reason);
    public void ChangedMana(Player player, byte reason, WorldOrder order) => Mark(player, ManaPool, reason, order: order);
    public void ChangedEnergyShield(Player player, byte reason, WorldOrder order) => Mark(player, EnergyShieldPool, reason, order: order);

    public bool LifeChanged(Player player)
    {
        lock (gate) return pending.Pools.ContainsKey((player.Id, LifePool));
    }

    public void LifePredicted(Player player)
    {
        lock (gate)
        {
            if (!player.CanPublishToArea) return;
            player.LifeAheadOfWire = true;
            pending.Pools.Remove((player.Id, LifePool));
        }
    }

    public void Resend(Player player) => Resend(player, InstanceProtocol.LifeReasonCost);
    public void Resend(Player player, byte reason) { Mark(player, LifePool, reason, true); ResendPools(player, reason); }
    public void ResendPools(Player player) => ResendPools(player, InstanceProtocol.LifeReasonCost);
    public void ResendPools(Player player, byte reason)
    {
        Mark(player, ManaPool, reason, true);
        Mark(player, EnergyShieldPool, reason, true);
    }

    public void Set(uint id, byte pool, uint current, uint reserved = 0) =>
        Set(id, pool, current, reserved, 0, InstanceProtocol.LifeReasonHit);

    public void Set(uint id, byte pool, uint current, uint reserved, ushort reservedPctBp,
        byte reason = InstanceProtocol.LifeReasonHit) =>
        Queue(id, pool, new(current, reserved, reservedPctBp, reason, new(id), false));

    // The entity marker can already be gone across an unframed roster gap.
    // Even a temporary successor breaks continuity of the previous player's queue.
    internal void AdmitPlayer(Player player)
    {
        lock (gate)
            for (byte pool = LifePool; pool <= EnergyShieldPool; pool++)
                if (pending.Pools.TryGetValue((player.Id, pool), out var queued)
                    && queued.Registration is { } owner && owner != player.Registration.Entity)
                    pending.Pools.Remove((player.Id, pool));
    }

    public void RemovePlayer(Player player)
    {
        lock (gate)
            for (byte pool = LifePool; pool <= EnergyShieldPool; pool++)
                if (pending.Pools.TryGetValue((player.Id, pool), out var queued) && ReferenceEquals(queued.Player, player))
                    pending.Pools.Remove((player.Id, pool));
    }

    public void Removed(uint id)
    {
        area.AssertOwner();
        RemoveWritten(id);
        RemovePending(id);
    }

    internal void RemoveWritten(uint id)
    {
        for (byte pool = LifePool; pool <= EnergyShieldPool; pool++) written.Remove((id, pool));
    }

    internal void RemovePending(uint id)
    {
        lock (gate)
            for (byte pool = LifePool; pool <= EnergyShieldPool; pool++) pending.Pools.Remove((id, pool));
    }

    public void Publish()
    {
        area.AssertOwner();
        while (true)
        {
            area.Delta.DrainRetiredComponents();
            lock (gate)
            {
                if (area.Delta.RetirementPending) continue;
                (pending, publishing) = (publishing, pending);
                break;
            }
        }
        try { PublishBatch(); }
        finally
        {
            publishing.Pools.Clear();
            publishing.Steps.Clear();
            area.Delta.DrainRetiredComponents();
        }
    }

    void PublishBatch()
    {
        foreach (var (key, p) in publishing.Pools)
        {
            if (p.Count == 0 || p.Monster != null && area.Monsters.GetValueOrDefault(key.Id) != p.Monster) continue;
            var player = p.Player;
            bool predicted = false;
            (uint Flat, ushort Bp) reservation = default;
            if (player != null)
            {
                if (!p.Registration!.CurrentEntity(area) || !player.Connection.PlayerSent) continue;
                if (key.Pool == LifePool)
                {
                    reservation = Volatile.Read(ref ReservedLifeWire)?.Invoke(player) ?? (player.PlayerReservedLife, (ushort)0);
                    predicted = player.LifeAheadOfWire;
                    player.LifeAheadOfWire = false;
                }
                else if (key.Pool == ManaPool)
                    reservation = Volatile.Read(ref ReservedManaWire)?.Invoke(player)
                        ?? (Volatile.Read(ref ReservedMana)?.Invoke(player) ?? 0, (ushort)0);
                else if (player.EnergyShield.Maximum == 0
                    && (!written.TryGetValue(key, out var last) || last.Owner != p.Registration)) continue;
            }

            WorldOrder order = default;
            for (int i = p.First; i >= 0;)
            {
                var step = publishing.Steps[i];
                i = step.Next;
                if (player == null) reservation = (step.Flat, step.Bp);
                var value = (step.Current, reservation.Flat, reservation.Bp, p.Registration);
                if (!predicted && !step.Force && written.TryGetValue(key, out var was) && was == value) continue;
                predicted = false;
                written[key] = value;
                // WorldOutput sorts by W. A recovery earlier in that sort must stay behind the damage it follows.
                if (step.Order.CompareTo(order) > 0) order = step.Order;
                area.Delta.AddComponent(key.Id,
                    InstanceProtocol.LifeUpdate(key.Id, step.Current, reservation.Flat, key.Pool,
                    reservation.Bp, step.Reason, order.Key, order.Checkpoint));
            }
        }
    }
}
