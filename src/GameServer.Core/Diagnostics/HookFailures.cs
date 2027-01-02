using System.Collections.Concurrent;

namespace GameServer.Core.Diagnostics;

/// <summary>The log of mod hooks that failed and gave way to the game's own value. Some are asked every frame or for every
/// drop, so each hook writes at most one line per <see cref="IntervalMs"/>, with how many it left out.</summary>
public static class HookFailures
{
    public const long IntervalMs = 10_000;

    sealed class Entry { public long Next = long.MinValue; public int Skipped; }

    static readonly ConcurrentDictionary<string, Entry> Entries = new(StringComparer.Ordinal);

    /// <summary>Logs a failure of <paramref name="hook"/> (its member's name), unless it did so within the interval.</summary>
    public static void Report(string hook, string? about, string error)
    {
        var entry = Entries.GetOrAdd(hook, _ => new());
        int skipped;
        lock (entry)
        {
            long now = Environment.TickCount64;
            if (now < entry.Next) { entry.Skipped++; return; }
            (skipped, entry.Skipped, entry.Next) = (entry.Skipped, 0, now + IntervalMs);
        }
        Console.WriteLine($"[events] {hook} failed{(about is null ? "" : $" for {about}")}: {error}{(skipped > 0 ? $" ({skipped} more since the last line)" : "")}");
    }
}
