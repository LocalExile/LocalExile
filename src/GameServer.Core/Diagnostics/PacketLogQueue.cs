using System.Collections.Concurrent;
using System.Text;

namespace GameServer.Core.Diagnostics;

/// <summary>Best-effort packet summaries: a slow log sink must not hold a connection's send lock.</summary>
public sealed class PacketLogQueue
{
    readonly BlockingCollection<string> pending;
    readonly Action<string> write;
    readonly Thread worker;
    readonly Lock admission = new();
    readonly string name, unit;
    long dropped;

    public PacketLogQueue(Action<string> write, int capacity = 1024)
        : this(write, capacity, "packet-log", "summaries") { }

    internal PacketLogQueue(Action<string> write, int capacity, string name, string unit)
    {
        ArgumentNullException.ThrowIfNull(write);
        this.write = write;
        this.name = name;
        this.unit = unit;
        pending = new(capacity);
        // Lazy startup must not keep the first producer's player or module alive via AsyncLocal.
        worker = new Thread(Drain) { IsBackground = true, Name = name };
        worker.UnsafeStart();
    }

    public void Write(string line)
    {
        // Only producers and shutdown share this lock. The sink never runs under it.
        lock (admission)
            if (!pending.IsAddingCompleted && !pending.TryAdd(line)) Interlocked.Increment(ref dropped);
    }

    public void Complete()
    {
        lock (admission) pending.CompleteAdding();
    }

    internal void CompleteAndWait(TimeSpan timeout)
    {
        Complete();
        if (Thread.CurrentThread != worker) worker.Join(timeout);
    }

    void ReportDrops()
    {
        long lost = Interlocked.Exchange(ref dropped, 0);
        if (lost != 0) write($"[{name}] dropped {lost} {unit} while the log sink was busy");
    }

    void Drain()
    {
        foreach (string line in pending.GetConsumingEnumerable())
        {
            try
            {
                ReportDrops();
                if (pending.TryTake(out string? next))
                {
                    var batch = new StringBuilder(line);
                    batch.Append(Environment.NewLine).Append(next);
                    for (int count = 2; count < 32 && pending.TryTake(out next); count++)
                        batch.Append(Environment.NewLine).Append(next);
                    write(batch.ToString());
                }
                else write(line);
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException)
            { /* Diagnostic output must not terminate the server. */ }
        }
        // The last batch may have consumed the lines queued before the final overflow.
        try { ReportDrops(); }
        catch (Exception e) when (e is IOException or ObjectDisposedException) { }
    }
}
