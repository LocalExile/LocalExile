using System.Buffers;
using System.Net.Sockets;
using System.Text;

namespace GameServer.Core.Diagnostics;

/// <summary>
/// The servers' console log (live.ps1 redirects it to logs\live-*.log). Install() puts the local time (HH:mm:ss.fff) in
/// front of every line of stdout and stderr, so the Gateway's log lines up with the client's Client.txt, Frida traces
/// (scripts/re/frida/trace-crash.js prints the same clock) and the other servers' logs, and writes any unhandled
/// exception, a fire-and-forget task's included, whole. Game_LOG_TIMESTAMPS=0 leaves the lines as they are.
/// </summary>
public static class ServerLog
{
    static int installed;
    static PacketLogQueue? diagnosticQueue;
    static volatile bool diagnosticsDrained;
    static readonly Lock DiagnosticGate = new();

    static PacketLogQueue? EnsureDiagnosticQueue()
    {
        if (diagnosticsDrained) return null;
        if (Volatile.Read(ref diagnosticQueue) is { } existing) return existing;
        lock (DiagnosticGate)
        {
            if (diagnosticsDrained) return null;
            if (diagnosticQueue is null)
                Volatile.Write(ref diagnosticQueue, new(Console.WriteLine, 4096, "diagnostic-log", "lines"));
            return diagnosticQueue;
        }
    }

    /// <summary>Queues a diagnostic without waiting for console output. Overflow is reported by the worker.</summary>
    public static void EnqueueDiagnostic(string line) => EnsureDiagnosticQueue()?.Write(line);

    /// <summary>Waits up to <paramref name="timeout"/> for queued diagnostic lines to drain at shutdown.</summary>
    public static void DrainDiagnostics(TimeSpan timeout)
    {
        PacketLogQueue? queue;
        lock (DiagnosticGate)
        {
            diagnosticsDrained = true;
            queue = diagnosticQueue;
        }
        queue?.CompleteAndWait(timeout);
    }

    public static void Install(string name)
    {
        if (Interlocked.Exchange(ref installed, 1) == 1) return;
        if (Environment.GetEnvironmentVariable("Game_LOG_TIMESTAMPS") != "0")
        {
            Console.SetOut(TextWriter.Synchronized(new TimestampedWriter(Console.Out)));
            Console.SetError(TextWriter.Synchronized(new TimestampedWriter(Console.Error)));
        }
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Console.Error.WriteLine($"[{name}] unhandled exception: {e.ExceptionObject}");
        // A task nobody awaited (`_ = HandleAsync(...)`) that failed: reported when the task is collected. On stdout: the
        // server keeps running, and live.ps1 reads anything on stderr at startup as a failed start.
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Console.WriteLine($"[{name}] unobserved task exception: {e.Exception}");
            e.SetObserved();
        };
    }

    /// <summary>
    /// An exception for a log line: the type and message for what a closing connection throws, the whole exception with
    /// its stack trace (and inner exceptions) for anything else, which is a bug to find.
    /// </summary>
    public static string Describe(Exception ex) =>
        ex is IOException or SocketException or ObjectDisposedException or OperationCanceledException
            ? $"{ex.GetType().Name}: {ex.Message}"
            : ex.ToString();
}

/// <summary>Writes the time at the start of every line to another writer. Not thread-safe: wrap it in TextWriter.Synchronized.</summary>
public sealed class TimestampedWriter(TextWriter inner, Func<DateTime>? clock = null) : TextWriter
{
    readonly Func<DateTime> now = clock ?? (() => DateTime.Now);
    bool lineStart = true;
    const int StampLength = 13; // "HH:mm:ss.fff "

    public override Encoding Encoding => inner.Encoding;

    public override void Write(char value)
    {
        Span<char> one = stackalloc char[1];
        one[0] = value;
        WriteCore(one, newLine: false);
    }

    // Console's own writer flushes after every write, so the text goes out in one write with its stamps. The line is
    // composed in a pooled buffer and written to the inner writer once; no per-line StringBuilder, stamp string or
    // concat string is allocated (the gateway logs several lines per hit).
    public override void Write(string? value)
    {
        if (string.IsNullOrEmpty(value)) return;
        WriteCore(value.AsSpan(), newLine: false);
    }

    public override void Write(char[] buffer, int index, int count) => WriteCore(buffer.AsSpan(index, count), newLine: false);

    public override void WriteLine(string? value) =>
        WriteCore(value is null ? ReadOnlySpan<char>.Empty : value.AsSpan(), newLine: true);

    void WriteCore(ReadOnlySpan<char> value, bool newLine)
    {
        if (value.IsEmpty && !newLine) return;
        if (!newLine && !lineStart && value.IndexOf('\n') < 0)
        {
            inner.Write(value);
            return;
        }
        int newlines = 0;
        for (int i = 0; i < value.Length; i++) if (value[i] == '\n') newlines++;
        if (newLine) newlines++;
        int capacity = value.Length + (newLine ? NewLine.Length : 0)
            + StampLength * (newlines + (lineStart ? 1 : 0)) + 4;
        char[] buffer = ArrayPool<char>.Shared.Rent(capacity);
        int at = 0;
        try
        {
            at = Append(value, buffer, at, ref lineStart);
            if (newLine) at = Append(NewLine, buffer, at, ref lineStart);
            if (at > 0) inner.Write(buffer, 0, at);
        }
        finally
        {
            ArrayPool<char>.Shared.Return(buffer);
        }
    }

    int Append(ReadOnlySpan<char> span, char[] buffer, int at, ref bool startOfLine)
    {
        int from = 0;
        while (from < span.Length)
        {
            if (startOfLine)
            {
                if (!now().TryFormat(buffer.AsSpan(at), out int written, "HH:mm:ss.fff ", null))
                    throw new FormatException("The timestamp could not be formatted.");
                at += written;
            }
            int end = span[from..].IndexOf('\n');
            int to = end < 0 ? span.Length : from + end + 1;
            span[from..to].CopyTo(buffer.AsSpan(at));
            at += to - from;
            startOfLine = end >= 0;
            from = to;
        }
        return at;
    }

    public override void Flush() => inner.Flush();
}

/// <summary>
/// The dev traces: log lines too many for every run, on with Game_TRACE=&lt;category&gt;[,…] or Game_TRACE=all.
/// Categories: move (movement messages with QPC stamps), latency (per-phase timings), ticks (every 50th 0x1b tick),
/// ai (monster chase moves), packets (every message in both directions, hex), client (every C→S message, ticks too, hex), projectiles (each projectile release,
/// flight visual, area object and end), sync (the server's position estimates every 50 ms, QPC stamped, for
/// scripts/re/sync_report.py), combat (each kill explosion and its hits), hits (each per-victim hit feedback, stun recovery and life line), skills (each gem skill a stat rebuild
/// resolves), drops (drop rolls and ground placements), budget (each world frame whose step, settle and write took longer than a frame). The older Game_MOVE_TRACE=1 and Game_LATENCY_METRICS=1 still turn on move and latency.
/// </summary>
public static class ServerTrace
{
    static readonly HashSet<string> On = Parse(Environment.GetEnvironmentVariable("Game_TRACE"));

    public static readonly bool Move = Enabled("move") || Environment.GetEnvironmentVariable("Game_MOVE_TRACE") == "1";
    public static readonly bool Latency = Enabled("latency") || Environment.GetEnvironmentVariable("Game_LATENCY_METRICS") == "1";
    public static readonly bool Ticks = Enabled("ticks");
    public static readonly bool Ai = Enabled("ai");
    public static readonly bool Packets = Enabled("packets");
    public static readonly bool Client = Enabled("client");
    public static readonly bool Sync = Enabled("sync");
    public static readonly bool Projectiles = Enabled("projectiles");
    public static readonly bool Combat = Enabled("combat");
    public static readonly bool Hits = Enabled("hits");
    public static readonly bool Skills = Enabled("skills");
    public static readonly bool Drops = Enabled("drops");
    public static readonly bool Budget = Enabled("budget");

    public static bool Enabled(string category) => On.Contains("all") || On.Contains(category);

    public static HashSet<string> Parse(string? value) =>
        (value ?? "").Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(c => c.ToLowerInvariant()).ToHashSet();
}
