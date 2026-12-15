using System.Diagnostics;
using System.Threading.Channels;
using GameServer.Core.Protocol.Instance;

/// <summary>
/// One connection's client messages, split as they are read (issue #46). The client's "network: N ms" is the time until
/// its oldest 0x1b tick is answered (Agents/docs/protocol/07 §1), so the read loop answers ticks at once, and every other
/// message waits here, in the order received, for the area's input phase (AreaFrames.Input), which handles them in the
/// frame. A slow handler (0x7d populating the area, an area change) no longer holds the 0x1c answers back.
/// </summary>
public sealed class ClientInbox(ConnectionPerformance? performance = null)
{
    /// <summary>A tick answered, or a handler run, later than this is logged.</summary>
    public static readonly TimeSpan SlowAfter = TimeSpan.FromMilliseconds(50);

    /// <summary>The messages framed from one read, without its ticks, and the read's unframed rest.</summary>
    /// <param name="ReadAt">When the read completed (Stopwatch timestamp): a click's time on the client is this read time
    /// (the client applies it right after its frame tick, ~0.7 ms before the read; Agents/docs/protocol/07 §5).</param>
    public sealed record Batch(IReadOnlyList<(ushort Id, byte[] Bytes)> Messages, byte[] Unknown, long ReadAt = 0,
        long EnqueuedAt = 0);

    /// <summary>Reads in a row in which nothing frames after which the client's stream is taken as lost: its bytes no
    /// longer decrypt with our cipher (live 2026-10-30, after the Glyph Wall opened: every later message was garbage and
    /// the connection stayed open, deaf). A healthy connection frames every read. The client's ticks alone make about
    /// five reads a second.</summary>
    public const int LostAfterUnframedReads = 25;

    /// <summary>The run of reads that framed nothing, after one more read: back to 0 when anything framed.</summary>
    public static int UnframedRun(int run, int framed, int unknownBytes) => framed > 0 ? 0 : unknownBytes > 0 ? run + 1 : run;

    /// <summary>0x1c's index that clears the client's whole send-time queue (≥ its size, 0x14215c280).</summary>
    public const ushort ClearQueue = ushort.MaxValue;

    /// <summary>
    /// 0x1c's server delay: 0. The client's 0x1c handler (0x14215222c) clamps its shown latency (+0xc490, F1 NETWORK and
    /// the latency graph) into [sample − delay, rtt − delay], each floored at 0. Each tick is answered only once the input
    /// read before it has been handled (DeferTick), so with no delay subtracted the meter shows the whole wait: the
    /// network, the client's next update and the server's input queue in a busy fight. 0xFFFF here (issue #49) zeroed
    /// both bounds and the meter read 0 always.
    /// </summary>
    public const ushort ServerDelayMs = 0;

    /// <summary>Maximum queued non-tick client batches before overflow protection drops excess writes.</summary>
    public const int MaxPendingBatches = 4096;

    /// <summary>Maximum deferred tick answers held in memory for one connection.</summary>
    public const int MaxPendingTicks = 1024;

    long _posted, _handled;
    readonly Queue<(long Target, Func<Task> Answer)> _ticks = new();
    readonly Queue<Func<Task>> _ready = new();
    bool _draining;
    int _frameTickCount;
    long _frameTickFirstReadAt, _frameTickLatestReadAt;
    long _frameTickTarget;

    /// <summary>Records an incoming <c>0x001b</c> tick during framed lockstep play so the next <c>0x02b7</c> frame
    /// flush emits one coalesced <c>0x001c</c> Pong carrying the real server frame delay (0..FrameMs) and
    /// <c>ackIndex = count - 1</c> (matching retail framing).</summary>
    public void QueueFrameTick(long readAt)
    {
        lock (_ticks)
        {
            if (_frameTickCount >= MaxPendingTicks)
                Interlocked.Exchange(ref _resync, 1);
            if (_frameTickCount == 0) _frameTickFirstReadAt = readAt;
            _frameTickCount++;
            _frameTickLatestReadAt = readAt;
            _frameTickTarget = Interlocked.Read(ref _posted);
        }
    }

    /// <summary>Takes queued frame-synced <c>0x001b</c> ticks as a raw <paramref name="tickCount"/> once prior input
    /// batches have been handled and no deferred tick is queued or in flight, so the caller can compute both
    /// <see cref="NextAckIndex(int)"/> and the HNC side-channel word atomically under the wire gate.</summary>
    internal bool TryTakeFramePongCount(long nowTimestamp, int maxDelayMs, out ushort serverDelayMs, out int tickCount, out long firstReadAt)
    {
        long latest;
        lock (_ticks)
        {
            if (_frameTickCount == 0 || _draining || _ticks.Count > 0 || _ready.Count > 0
                || Interlocked.Read(ref _handled) < _frameTickTarget)
            {
                serverDelayMs = 0;
                tickCount = 0;
                firstReadAt = 0;
                return false;
            }
            tickCount = _frameTickCount;
            // The wire acknowledges the newest tick. The longest wait belongs to the oldest.
            firstReadAt = _frameTickFirstReadAt;
            latest = _frameTickLatestReadAt;
            _frameTickCount = 0;
            _frameTickFirstReadAt = _frameTickLatestReadAt = 0;
        }
        int elapsed = latest != 0 ? (int)Math.Round(Stopwatch.GetElapsedTime(latest, nowTimestamp).TotalMilliseconds) : 0;
        serverDelayMs = (ushort)Math.Clamp(elapsed, 0, Math.Max(0, maxDelayMs));
        return true;
    }

    /// <summary>Drains any un-flushed frame tick count when falling back to immediate/deferred Pong (for example when
    /// entering pause right after a tick arrived) so no client tick is orphaned.</summary>
    public int DrainFrameTickCount() => DrainFrameTickCount(out _);

    internal int DrainFrameTickCount(out long firstReadAt)
    {
        lock (_ticks)
        {
            firstReadAt = _frameTickFirstReadAt;
            int count = _frameTickCount;
            _frameTickCount = 0;
            _frameTickFirstReadAt = _frameTickLatestReadAt = 0;
            return count;
        }
    }

    /// <summary>Answers a tick once every batch queued before it has been handled, in tick order: the client then
    /// measures how long the server took to take in what it sent, not only the network.</summary>
    public void DeferTick(Func<Task> answer)
    {
        bool start;
        lock (_ticks)
        {
            if (_ticks.Count >= MaxPendingTicks)
            {
                _ticks.Dequeue();
                Interlocked.Exchange(ref _resync, 1);
            }
            _ticks.Enqueue((Interlocked.Read(ref _posted), answer));
            start = MoveDueLocked();
        }
        if (start) ThreadPool.UnsafeQueueUserWorkItem(static inbox => _ = inbox.DrainAsync(), this, preferLocal: false);
    }

    /// <summary>The handler finished one batch: the ticks waiting for it go out.</summary>
    public void Handled()
    {
        Interlocked.Increment(ref _handled);
        AnswerDue();
    }

    void AnswerDue()
    {
        bool start;
        lock (_ticks) start = MoveDueLocked();
        if (start) ThreadPool.UnsafeQueueUserWorkItem(static inbox => _ = inbox.DrainAsync(), this, preferLocal: false);
    }

    bool MoveDueLocked()
    {
        long handled = Interlocked.Read(ref _handled);
        while (_ticks.TryPeek(out var tick) && tick.Target <= handled)
        {
            _ticks.Dequeue();
            _ready.Enqueue(tick.Answer);
        }
        if (_draining || _ready.Count == 0) return false;
        _draining = true;
        return true;
    }

    async Task DrainAsync()
    {
        while (true)
        {
            Func<Task> answer;
            lock (_ticks)
            {
                if (!_ready.TryDequeue(out answer!))
                {
                    _draining = false;
                    return;
                }
            }
            try { await answer().ConfigureAwait(false); }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or System.Net.Sockets.SocketException) { }
            catch (Exception ex) { Console.WriteLine($"[gateway] tick answer failed: {GameServer.Core.Diagnostics.ServerLog.Describe(ex)}"); }
        }
    }

    readonly Channel<Batch> _queue = Channel.CreateBounded<Batch>(new BoundedChannelOptions(MaxPendingBatches)
    {
        SingleReader = true,
        SingleWriter = true,
        FullMode = BoundedChannelFullMode.Wait,
    });
    int _resync = 1;
    int _completed;
    int _overflowed;
    int pending;
    public int PendingBatches => Volatile.Read(ref pending);
    public bool Overflowed => Volatile.Read(ref _overflowed) != 0;

    /// <summary>
    /// The ack index for the next 0x1c. The client keeps the send time of every 0x1b in a queue and index i drops entries
    /// 0..i. Ticks no server answered (sent while the client left the last area, or lost in unframed bytes) stay there
    /// for good, and index 0 then always pops a stale entry: the meter trailed by two tick intervals (~330 ms, live
    /// 2026-10-19). So the first 0x1c of a connection, and the first after an unframed read, clears the queue; the
    /// client then measures from its latest tick (+0xc470). The rest answer one tick each.
    /// </summary>
    public ushort NextAckIndex() => NextAckIndex(1);

    /// <summary>Coalesced ack index for <paramref name="tickCount"/> ticks answered by one <c>0x001c</c> Pong
    /// (<see cref="ClearQueue"/> on resync, else <c>tickCount - 1</c>).</summary>
    public ushort NextAckIndex(int tickCount) =>
        Interlocked.Exchange(ref _resync, 0) != 0 ? ClearQueue : (ushort)Math.Clamp(tickCount - 1, 0, ushort.MaxValue);

    /// <summary>Queues one read's messages for the handler task and returns its ticks, for the read loop to answer.</summary>
    public List<byte[]> Post(IReadOnlyList<(ushort Id, byte[] Bytes)> messages, byte[] unknown, long readAt = 0)
    {
        if (unknown.Length > 0) Interlocked.Exchange(ref _resync, 1);   // a tick may be in the bytes that could not be framed
        var ticks = new List<byte[]>();
        var rest = new List<(ushort, byte[])>();
        foreach (var m in messages)
            if (m.Id == InstanceProtocol.TickId) ticks.Add(m.Bytes);
            else rest.Add(m);
        if (rest.Count > 0 || unknown.Length > 0)
        {
            Interlocked.Increment(ref pending);
            performance?.QueueDelta(1);
            if (!_queue.Writer.TryWrite(new Batch(rest, unknown, readAt, System.Diagnostics.Stopwatch.GetTimestamp())))
            {
                Interlocked.Decrement(ref pending);
                performance?.QueueDelta(-1);
                if (Volatile.Read(ref _completed) == 0)
                {
                    Interlocked.Exchange(ref _overflowed, 1);
                    Interlocked.Exchange(ref _resync, 1);
                }
            }
            else Interlocked.Increment(ref _posted);
        }
        return ticks;
    }

    /// <summary>No more reads: the handler task ends after the queued batches.</summary>
    public void Complete()
    {
        Interlocked.Exchange(ref _completed, 1);
        _queue.Writer.TryComplete();
    }

    // Called after completing the writer and stopping enumeration, when a closed connection abandons its backlog.
    public void DiscardPending()
    {
        while (_queue.Reader.TryRead(out _))
        {
            Interlocked.Decrement(ref pending);
            performance?.QueueDelta(-1);
        }
        lock (_ticks) { _ticks.Clear(); _ready.Clear(); _frameTickCount = 0; _frameTickFirstReadAt = _frameTickLatestReadAt = 0; }
    }

    /// <summary>The next batch, for the area's input phase (AreaFrames.Input).</summary>
    public bool TryTake(out Batch batch)
    {
        if (!_queue.Reader.TryRead(out batch!)) return false;
        Interlocked.Decrement(ref pending);
        performance?.QueueDelta(-1);
        performance?.Elapsed(LatencyPhase.InputQueue, batch.ReadAt != 0 ? batch.ReadAt : batch.EnqueuedAt);
        return true;
    }
}
