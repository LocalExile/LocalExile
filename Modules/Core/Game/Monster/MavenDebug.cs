using System.Text.Json;

/// <summary>
/// Maven-only test controls. Config/maven-debug.json is read hot (250 ms throttle) so a single skill can be issued,
/// pinned or phase-driven without restarting Gateway. This is developer scaffolding, not encounter policy; defaults are inert.
/// </summary>
static class MavenDebug
{
    internal sealed record SkillRequest
    {
        public string Id { get; init; } = "";
        public string Actor { get; init; } = "maven";
        public string Skill { get; init; } = "";
    }

    internal sealed record Controls
    {
        public bool Trace { get; init; }
        public bool PlayerGod { get; init; }
        public bool AutoPhase { get; init; }
        public bool PauseRotation { get; init; }
        public string? PinnedSkill { get; init; }
        public int? ForceMavenBar { get; init; }
        public int? ForceNucleusBar { get; init; }
        public string? ForcePhase { get; init; }
        public SkillRequest? Request { get; init; }
    }

    static readonly HashSet<string> Skills = new(StringComparer.Ordinal)
    {
        "basic", "cascade", "tri-beam", "super-fire", "circle-slam", "collapse", "memory", "final-beams", "teleport",
        "ball", "large-barrage", "small-barrage", "decel", "ion", "blast", "beams", "volatiles",
        "frost-volley", "awaken-orbs",
    };

    internal static string? Normalize(string? skill)
    {
        if (string.IsNullOrWhiteSpace(skill)) return null;
        string value = skill.Trim().ToLowerInvariant().Replace('_', '-').Replace(' ', '-');
        while (value.Contains("--", StringComparison.Ordinal)) value = value.Replace("--", "-");
        if (value is "tribeam") value = "tri-beam";
        return Skills.Contains(value) ? value : null;
    }

    sealed record Ack { public string Id { get; init; } = ""; }
    static readonly object Gate = new();
    static Controls current = new();
    static string? loadedPath;
    static DateTime lastWriteUtc;
    static long nextCheckTick;
    static bool seen;
    static string? consumedId;
    static string? warned;

    static string ConfigPath => Environment.GetEnvironmentVariable("Game_MAVEN_DEBUG") is { Length: > 0 } path
        ? Path.GetFullPath(path)
        : Path.GetFullPath(Path.Combine(Environment.CurrentDirectory, "Config", "maven-debug.json"));

    static string AckPath(string path) => Path.Combine(Path.GetDirectoryName(path) ?? ".", "maven-debug-ack.json");

    internal static Controls Read()
    {
        string path = ConfigPath;
        lock (Gate)
        {
            long now = Environment.TickCount64;
            if (path == loadedPath && now < nextCheckTick) return current;
            nextCheckTick = now + 250;
            try
            {
                if (!File.Exists(path))
                {
                    if (seen || loadedPath != path)
                    {
                        current = new();
                        seen = false;
                        loadedPath = path;
                        Console.WriteLine($"[MavenDebug] no profile at {path}; controls disabled");
                    }
                    return current;
                }
                DateTime stamp = File.GetLastWriteTimeUtc(path);
                if (seen && path == loadedPath && stamp == lastWriteUtc) return current;
                var parsed = JsonSerializer.Deserialize<Controls>(File.ReadAllText(path), new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true,
                }) ?? new();
                parsed = parsed with
                {
                    ForceMavenBar = parsed.ForceMavenBar is >= 1 and <= 4 ? parsed.ForceMavenBar : null,
                    ForceNucleusBar = parsed.ForceNucleusBar is >= 1 and <= 3 ? parsed.ForceNucleusBar : null,
                    ForcePhase = parsed.ForcePhase?.ToLowerInvariant() is "maven" or "nucleus" or "blast" or "final"
                        ? parsed.ForcePhase.Trim().ToLowerInvariant() : null,
                    PinnedSkill = NormalizePinned(parsed.PinnedSkill),
                    Request = parsed.Request is null ? null : parsed.Request with { Skill = Normalize(parsed.Request.Skill) ?? "" },
                };
                string? ack = ReadAckId(path);
                current = parsed.Request is { Id.Length: > 0 } request && request.Id == ack
                    ? parsed with { Request = null }
                    : parsed;
                loadedPath = path;
                lastWriteUtc = stamp;
                seen = true;
                warned = null;
                Console.WriteLine($"[MavenDebug] loaded {path}; autoPhase={current.AutoPhase}, pause={current.PauseRotation}, pinned={current.PinnedSkill ?? "none"}, request={current.Request?.Actor + "/" + current.Request?.Skill ?? "none"}");
                return current;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                string message = $"{path}: {ex.Message}";
                if (message != warned)
                {
                    warned = message;
                    Console.WriteLine($"[MavenDebug] ignored invalid file: {message}");
                }
                return current;
            }
        }
    }

    static string? NormalizePinned(string? pinned)
    {
        if (string.IsNullOrWhiteSpace(pinned)) return null;
        string value = pinned.Trim();
        int colon = value.IndexOf(':');
        if (colon >= 0)
        {
            string actor = value[..colon].Trim().ToLowerInvariant();
            string? skill = Normalize(value[(colon + 1)..]);
            return skill is not null && actor is "maven" or "brain" ? $"{actor}:{skill}" : null;
        }
        return Normalize(value);
    }

    /// <summary>Consume a request once per id and acknowledge it before execution; actor is maven or brain.</summary>
    internal static SkillRequest? Consume(string actor)
    {
        var request = Read().Request;
        if (request is null || !string.Equals(request.Actor, actor, StringComparison.OrdinalIgnoreCase)) return null;
        lock (Gate)
        {
            if (request.Id == consumedId) return null;
            consumedId = request.Id;
            Acknowledge(request.Id);
        }
        return request;
    }

    static string? ReadAckId(string path)
    {
        try
        {
            string ackPath = AckPath(path);
            if (!File.Exists(ackPath)) return null;
            return JsonSerializer.Deserialize<Ack>(File.ReadAllText(ackPath), Options)?.Id;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException) { return null; }
    }

    static void Acknowledge(string id)
    {
        try { AtomicJson(AckPath(ConfigPath), new Ack { Id = id }); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { Console.WriteLine($"[MavenDebug] could not acknowledge request {id}: {ex.Message}"); }
    }

    static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true, WriteIndented = true };
    static void AtomicJson<T>(string path, T value)
    {
        string temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(value, Options));
        File.Move(temp, path, overwrite: true);
    }
}
