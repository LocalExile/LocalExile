using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace LocalExile.TestBench;

internal sealed record PillarResult(
    string Pillar,
    bool Passed,
    double DurationSeconds,
    Dictionary<string, object> Metrics,
    List<string> Errors);

internal static class BenchAssert
{
    public static void True(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException($"Assertion failed: {message}");
    }

    public static void Equal<T>(T expected, T actual, string message)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"Assertion failed: {message} (expected={expected}, actual={actual})");
    }
}

static class TestBenchMain
{
    static readonly ConcurrentQueue<string> UnobservedErrors = new();

    static async Task<int> Main(string[] args)
    {
        string pillarFilter = "all";
        string? jsonOut = null;
        int seed = 32901;

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--pillar" when i + 1 < args.Length:
                    pillarFilter = args[++i].Trim().ToLowerInvariant();
                    break;
                case "--json" when i + 1 < args.Length:
                    jsonOut = args[++i];
                    break;
                case "--seed" when i + 1 < args.Length && int.TryParse(args[++i], out int parsed):
                    seed = parsed;
                    break;
                case "--list":
                    foreach (var p in AllPillars(seed)) Console.WriteLine(p.Name);
                    return 0;
                case "--help":
                case "-h":
                    Console.WriteLine("usage: testbench [--pillar all|<name>] [--json <path>] [--seed <int>] [--list]");
                    return 0;
                default:
                    Console.Error.WriteLine($"Unknown argument: {args[i]}");
                    return 2;
            }
        }

        // Capture server/module stdout so Gateway chatter does not corrupt summary output; also scan for error lines.
        var originalOut = Console.Out;
        var originalErr = Console.Error;
        var capturedLog = new ConcurrentQueue<string>();
        using var logInterceptor = new CapturingWriter(capturedLog);
        Console.SetOut(logInterceptor);

        EventHandler<UnobservedTaskExceptionEventArgs> unobservedHandler = (_, e) =>
        {
            UnobservedErrors.Enqueue($"UnobservedTaskException: {e.Exception.Flatten().Message}");
            e.SetObserved();
        };
        TaskScheduler.UnobservedTaskException += unobservedHandler;

        var pillars = AllPillars(seed);
        if (pillarFilter != "all")
        {
            var wanted = pillarFilter.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            pillars = [.. pillars.Where(p => wanted.Contains(p.Name))];
            if (pillars.Count == 0)
            {
                originalErr.WriteLine($"Unknown pillar(s): {pillarFilter}. Available: {string.Join(", ", AllPillars(seed).Select(p => p.Name))}");
                return 2;
            }
        }

        var results = new List<PillarResult>();
        var totalWatch = Stopwatch.StartNew();
        try
        {
            InProcessServerStack.EnsureWorldLoaded();
            foreach (var (name, run) in pillars)
            {
                while (capturedLog.TryDequeue(out _)) { }
                while (UnobservedErrors.TryDequeue(out _)) { }

                var metrics = new Dictionary<string, object>(StringComparer.Ordinal);
                var errors = new List<string>();
                var sw = Stopwatch.StartNew();
                bool passed = true;
                try
                {
                    await run(metrics).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    passed = false;
                    errors.Add($"{ex.GetType().Name}: {ex.Message}\n{ex.StackTrace}");
                }

                // Force finalizers to surface any unobserved task exceptions from this pillar.
                GC.Collect();
                GC.WaitForPendingFinalizers();
                while (UnobservedErrors.TryDequeue(out var uex))
                {
                    passed = false;
                    errors.Add(uex);
                }

                // Scan captured Gateway logs for server faults (skip intentional fuzz disconnect lines in crashes-fuzz).
                int serverErrorLines = 0;
                var allLines = new List<string>();
                while (capturedLog.TryDequeue(out var line))
                {
                    allLines.Add(line);
                    if (IsFatalGatewayLine(line, allowFuzzRejection: name == "crashes-fuzz"))
                    {
                        serverErrorLines++;
                        if (errors.Count < 10) errors.Add($"GatewayLog: {line.Trim()}");
                    }
                }
                if (serverErrorLines > 0) passed = false;
                if (!passed && allLines.Count > 0)
                {
                    var tail = string.Join("\n           ", allLines.TakeLast(20).Select(l => l.Trim()));
                    errors.Add($"GatewayLogTail:\n           {tail}");
                }
                metrics["server_error_lines"] = serverErrorLines;

                sw.Stop();
                var res = new PillarResult(name, passed, Math.Round(sw.Elapsed.TotalSeconds, 3), metrics, errors);
                results.Add(res);
                string badge = passed ? "PASS" : "FAIL";
                originalOut.WriteLine($"[bench] {badge,-4} {name,-22} {res.DurationSeconds,6:0.00}s  {FormatMetrics(metrics)}");
                foreach (var err in errors) originalErr.WriteLine($"         -> {err}");
            }
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= unobservedHandler;
            Console.SetOut(originalOut);
            InProcessServerStack.CleanupWorld();
        }

        totalWatch.Stop();
        bool allPassed = results.All(r => r.Passed);
        var summary = new
        {
            ok = allPassed,
            seed,
            duration_seconds = Math.Round(totalWatch.Elapsed.TotalSeconds, 3),
            has_game_files = File.Exists(Path.Combine("data", "game-files.zip")),
            pillars = results,
        };

        if (!string.IsNullOrWhiteSpace(jsonOut))
        {
            if (Path.GetDirectoryName(Path.GetFullPath(jsonOut)) is { Length: > 0 } dir) Directory.CreateDirectory(dir);
            File.WriteAllText(jsonOut, JsonSerializer.Serialize(summary, new JsonSerializerOptions { WriteIndented = true }));
        }

        originalOut.WriteLine($"[bench] SUMMARY: {(allPassed ? "PASS" : "FAIL")} ({results.Count(r => r.Passed)}/{results.Count} pillars, {totalWatch.Elapsed.TotalSeconds:0.00}s)");
        return allPassed ? 0 : 1;
    }

    static List<(string Name, Func<Dictionary<string, object>, Task> Run)> AllPillars(int seed) =>
    [
        ("lockstep-predictive", m => Pillars.LockstepPredictivePillar.RunAsync(m, seed)),
        ("movement-drift", m => Pillars.MovementDriftPillar.RunAsync(m, seed)),
        ("equips", m => Pillars.EquipLifecyclePillar.RunAsync(m, seed)),
        ("interactions", m => Pillars.InteractionsPillar.RunAsync(m, seed)),
        ("saves", m => Pillars.SavesPillar.RunAsync(m, seed)),
        ("combat", m => Pillars.CombatAndBossesPillar.RunAsync(m, seed)),
        ("crashes-fuzz", m => Pillars.CrashesFuzzPillar.RunAsync(m, seed)),
    ];

    static bool IsFatalGatewayLine(string line, bool allowFuzzRejection)
    {
        if (line.Contains("Unhandled exception", StringComparison.OrdinalIgnoreCase)
            || line.Contains("NullReferenceException", StringComparison.Ordinal)
            || line.Contains("IndexOutOfRangeException", StringComparison.Ordinal)
            || line.Contains("InvalidOperationException", StringComparison.Ordinal)
            || line.Contains("error handling 0x", StringComparison.OrdinalIgnoreCase))
            return true;
        if (!allowFuzzRejection && line.Contains("stream no longer decodes", StringComparison.OrdinalIgnoreCase))
            return true;
        return false;
    }

    static string FormatMetrics(Dictionary<string, object> metrics) =>
        string.Join(", ", metrics.Where(kv => kv.Key != "server_error_lines").Select(kv => $"{kv.Key}={kv.Value}"));

    sealed class CapturingWriter(ConcurrentQueue<string> lines) : TextWriter
    {
        readonly StringBuilder _buf = new();
        readonly Lock _gate = new();
        public override System.Text.Encoding Encoding => System.Text.Encoding.UTF8;
        public override void Write(char value)
        {
            lock (_gate)
            {
                if (value == '\n') { lines.Enqueue(_buf.ToString()); _buf.Clear(); }
                else if (value != '\r') _buf.Append(value);
            }
        }
        public override void WriteLine(string? value) => lines.Enqueue(value ?? "");
    }
}
