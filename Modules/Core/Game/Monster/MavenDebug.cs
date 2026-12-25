using System.Text.Json;

/// <summary>
/// Maven-only test controls (developer scaffolding, not encounter policy). The file is read hot (250 ms throttle)
/// only when the process was explicitly opted in with the <c>Game_MAVEN_DEBUG</c> environment variable; without it
/// every control is inert and nothing on disk is read. The parser is bounded and strict: a malformed or duplicate-key
/// document resets to the inert defaults instead of retaining the previous controls. Requests are acknowledged only
/// after the encounter accepted and executed them.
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
        "frost-volley",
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

    const long MaxFileBytes = 32 * 1024;
    const int MaxTextLength = 128;

    /// <summary>Explicit opt-in: without Game_MAVEN_DEBUG no debug file is read and all controls stay inert.</summary>
    internal static bool Enabled => Environment.GetEnvironmentVariable("Game_MAVEN_DEBUG") is { Length: > 0 };
    static string ConfigPath => Environment.GetEnvironmentVariable("Game_MAVEN_DEBUG") is { Length: > 0 } path
        ? Path.GetFullPath(path)
        : string.Empty;

    static string AckPath(string path) => Path.Combine(Path.GetDirectoryName(path) ?? ".", "maven-debug-ack.json");

    internal static Controls Read()
    {
        if (!Enabled) return new();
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
                if (new FileInfo(path).Length > MaxFileBytes)
                    throw new JsonException($"file larger than {MaxFileBytes} bytes");
                string text = File.ReadAllText(path);
                using (var doc = JsonDocument.Parse(text))
                {
                    if (doc.RootElement.ValueKind != JsonValueKind.Object) throw new JsonException("root must be an object");
                    var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var property in doc.RootElement.EnumerateObject())
                        if (!seen.Add(property.Name)) throw new JsonException($"duplicate key {property.Name}");
                }
                var parsed = JsonSerializer.Deserialize<Controls>(text, new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true,
                }) ?? new();
                if (TooLong(parsed.Request?.Id) || TooLong(parsed.Request?.Actor) || TooLong(parsed.Request?.Skill)
                    || TooLong(parsed.PinnedSkill) || TooLong(parsed.ForcePhase))
                    throw new JsonException("string field too long");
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
                // A malformed replacement disables the controls instead of keeping the previous (stale) ones active.
                current = new();
                seen = true;
                loadedPath = path;
                lastWriteUtc = DateTime.MinValue;
                string message = $"{path}: {ex.Message}";
                if (message != warned)
                {
                    warned = message;
                    Console.WriteLine($"[MavenDebug] invalid file, controls reset to inert: {message}");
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

    /// <summary>Takes the pending request once per id for the actor (maven or brain); the caller acknowledges it
    /// after executing it, so an unacknowledged request stays pending until a target can admit it.</summary>
    internal static SkillRequest? Consume(string actor)
    {
        var request = Read().Request;
        if (request is null || !string.Equals(request.Actor, actor, StringComparison.OrdinalIgnoreCase)) return null;
        lock (Gate)
        {
            if (request.Id == consumedId) return null;
            consumedId = request.Id;
        }
        return request;
    }

    internal static void Acknowledge(SkillRequest request)
    {
        try { AtomicJson(AckPath(ConfigPath), new Ack { Id = request.Id }); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        { Console.WriteLine($"[MavenDebug] could not acknowledge request {request.Id}: {ex.Message}"); }
    }

    static bool TooLong(string? text) => text is { Length: > MaxTextLength };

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

    static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true, WriteIndented = true };
    static void AtomicJson<T>(string path, T value)
    {
        string temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(value, Options));
        File.Move(temp, path, overwrite: true);
    }
}
