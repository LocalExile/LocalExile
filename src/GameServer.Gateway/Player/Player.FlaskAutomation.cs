using System.Collections.Concurrent;

// Reload-persistent data only: no Game delegate, task, module type or lifetime is retained here.
public sealed record FlaskIgniteLeech(SpawnedMonster Target, double ExpectedDamage, int Epoch);
public readonly record struct FlaskAutomationEvent(FlaskEnchantments.Trigger Trigger, uint Item, byte Slot, long Activation = 0)
{
    public FlaskIgniteLeech? IgniteLeech { get; init; }
    // Pending membership uses trigger identity. The queue keeps the first accepted payload intact.
    internal FlaskAutomationEvent Identity => this with { IgniteLeech = null };
}
public sealed class FlaskAutomationChain
{
    public readonly HashSet<uint> Accepted = [];
    public readonly HashSet<FlaskAutomationEvent> Pending = [];
    public bool Finished;
    public int IgniteLeechRate;
}
public readonly record struct FlaskAutomationStep(FlaskAutomationEvent Signal, FlaskAutomationChain Chain, bool Root)
{
    public FlaskEnchantments.Trigger Trigger => Signal.Trigger;
    public uint Item => Signal.Item;
    public byte Slot => Signal.Slot;
    public long Activation => Signal.Activation;
}
public enum FlaskOutputPool { None, Life, Mana }
public sealed record FlaskOutput(byte[] Packet, string? Log = null, FlaskOutputPool Pool = FlaskOutputPool.None,
    UtilityFlasks.Active? UtilityStart = null, uint? WorldId = null, bool CreatesObject = false, bool RemovesObject = false)
{
    public static implicit operator FlaskOutput(byte[] packet) => new(packet);
}
public sealed class FlaskAutomationState
{
    readonly Lock gate = new();
    public readonly ConcurrentQueue<FlaskAutomationStep> Events = new();
    readonly HashSet<FlaskAutomationEvent> roots = [];
    public readonly SemaphoreSlim UseGate = new(1, 1);
    // Presentation receipts and revisions are accessed in the area's frame, including at the send gate.
    public readonly List<FlaskOutput> Packets = [];
    /// <summary>One publisher drains Packets at a time: several loops publish them (recovery, the projectile output,
    /// flask use), and two that took the same create each reserved its object id.</summary>
    public readonly SemaphoreSlim PublishGate = new(1, 1);
    public long StatRevision, PresentedStatRevision;
    public readonly ConcurrentDictionary<uint, (InstanceState Instance, double Until)> MovedChargeBlocks = new();
    /// <summary>Queues one trigger signal; false when the same signal is already in flight (a standing condition that
    /// is checked on every tick therefore queues one use, not one per tick).</summary>
    public bool Enqueue(FlaskAutomationEvent signal, FlaskAutomationChain? chain = null)
    {
        lock (gate)
        {
            bool root = chain is null;
            if (root && !roots.Add(signal.Identity)) return false;
            chain ??= new();
            if (chain.Finished || !chain.Pending.Add(signal.Identity)) return false;
            Events.Enqueue(new(signal, chain, root));
            return true;
        }
    }
    // Game calls these while holding Monsters. Its accepted callback also holds FlaskBarGate:
    // the head/progress check, charge deduction and accepted mark form one synchronous transaction.
    public bool CanAccept(FlaskAutomationStep step, uint item)
    {
        lock (gate) return Events.TryPeek(out var head) && head == step && !step.Chain.Finished
            && !step.Chain.Accepted.Contains(item);
    }
    public void Accepted(FlaskAutomationStep step, uint item)
    {
        lock (gate) step.Chain.Accepted.Add(item);
    }
    public void Complete(FlaskAutomationStep step) => TryComplete(step);
    public bool TryComplete(FlaskAutomationStep step)
    {
        lock (gate)
        {
            if (!Events.TryPeek(out var head) || head != step || !Events.TryDequeue(out _)) return false;
            if (step.Root) roots.Remove(step.Signal.Identity);
            step.Chain.Pending.Remove(step.Signal.Identity);
            if (step.Chain.Pending.Count == 0)
            { step.Chain.Finished = true; step.Chain.Accepted.Clear(); }
            return true;
        }
    }
    public void Discard()
    {
        lock (gate) while (Events.TryPeek(out var head)) Complete(head);
    }
}
public sealed partial class Player
{
    public FlaskAutomationState FlaskAutomation { get; } = new();
}
