using System.Text.Json;

/// <summary>Typed runtime controls for the localhost Sirus debugger. No packets or executable code are accepted.</summary>
static partial class Sirus
{
    internal sealed record DebugRequest
    {
        public string Id { get; init; } = "";
        public int? Skill { get; init; }
        public int? AnimationEffect { get; init; }
    }

    internal sealed record DebugTuning
    {
        public int? Skill { get; init; }
        public int? CastMs { get; init; }
        public int? AnimationEffect { get; init; }
        public double? AngleDegrees { get; init; }
        public double? DistanceCells { get; init; }
        /// <summary>Apparition skill: 0 sweep, 1 geysers, 2 meteor shower. Independent of `Skill`, because the
        /// apparition is a different actor with its own three-skill rotation.</summary>
        public int? ApparitionSkill { get; init; }
        public int? ApparitionCount { get; init; }
        public double? ApparitionSpreadCells { get; init; }
        public double? ApparitionIntervalMs { get; init; }
        public int? ApparitionClipMs { get; init; }
        public double? ApparitionRadius { get; init; }
        /// <summary>`"apparitionSweepChance"`: how often the sweep interrupts the three-skill rotation, 0..1. Pinning
        /// `apparitionSkill` alone is not enough to watch one skill, because the sweep roll still fires and replaces
        /// whatever was pinned; setting this to 0 leaves the rotation alone.</summary>
        public double? ApparitionSweepChance { get; init; }
    }

    internal sealed record DebugSettings(
        DebugRequest? Request,
        int? PinnedSkill,
        int PinHoldSeconds,
        bool PauseRotation,
        bool Trace,
        DebugTuning Tuning,
        bool HasProfile,
        /// <summary>`"playerGod": true` in the profile. The encounter skips every point of damage it would deal to
        /// a player, which is what a test belt with an enormous life pool and regeneration would achieve: the
        /// character survives a full run so the phases can be watched. Damage to minions and all other rules are
        /// untouched, and nothing outside this fight reads the flag.</summary>
        bool PlayerGod = false,
        /// <summary>`"noStorms": true` in the profile. Every Deatomization Storm is retired on the next step and no
        /// new one is placed. The clouds are enormous and opaque, so with one on screen the apparition's landing
        /// markers cannot be seen at all; this is a debug-only switch for watching those skills.</summary>
        bool NoStorms = false);

    static class DebugProfile
    {
        sealed record Profile
        {
            public DebugRequest? Request { get; init; }
            public int? PinnedSkill { get; init; }
            public int PinHoldSeconds { get; init; } = 4;
            public bool PauseRotation { get; init; }
            public bool Trace { get; init; }
            public bool PlayerGod { get; init; }
            public bool NoStorms { get; init; }
            public DebugTuning Tuning { get; init; } = new();
        }

        sealed record Ack
        {
            public string Id { get; init; } = "";
        }

        static readonly object Gate = new();
        static string? loadedPath;
        static DateTime profileStamp = DateTime.MinValue;
        static DateTime ackStamp = DateTime.MinValue;
        static long nextPoll;
        static Profile current = new();
        static bool hasProfile;
        static string? warned;

        internal static string PathName => Environment.GetEnvironmentVariable("Sirus_DEBUG_CONFIG") is { Length: > 0 } path
            ? Path.GetFullPath(path)
            : Path.GetFullPath(Path.Combine(Environment.CurrentDirectory, "Config", "sirus-debug.json"));

        static string AckPath(string path) => Path.Combine(Path.GetDirectoryName(path)!, "sirus-debug-ack.json");

        internal static DebugSettings Read()
        {
            string path = PathName;
            lock (Gate)
            {
                long now = Environment.TickCount64;
                if (path == loadedPath && now < nextPoll)
                    return Snapshot();
                nextPoll = now + 250;
                try
                {
                    bool exists = File.Exists(path);
                    DateTime stamp = exists ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;
                    string ackPath = AckPath(path);
                    DateTime currentAckStamp = File.Exists(ackPath) ? File.GetLastWriteTimeUtc(ackPath) : DateTime.MinValue;
                    if (path == loadedPath && stamp == profileStamp && currentAckStamp == ackStamp)
                        return Snapshot();

                    Profile next = exists
                        ? JsonSerializer.Deserialize<Profile>(File.ReadAllText(path), JsonOptions) ?? new()
                        : new();
                    next = Normalize(next);
                    string? consumedId = ReadAckId(ackPath);
                    if (next.Request is { } request && request.Id == consumedId)
                        next = next with { Request = null };
                    current = next;
                    hasProfile = exists;
                    loadedPath = path;
                    profileStamp = stamp;
                    ackStamp = currentAckStamp;
                    warned = null;
                    Console.WriteLine($"[Sirus debug] loaded typed profile (request={next.Request?.Skill?.ToString() ?? (next.Request?.AnimationEffect is int effect ? $"animation:{effect}" : "none")}, pin={next.PinnedSkill?.ToString() ?? "rotation"})");
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
                {
                    string message = $"{path}: {ex.Message}";
                    if (message != warned)
                    {
                        Console.WriteLine($"[Sirus debug] ignored invalid profile: {message}");
                        warned = message;
                    }
                }
                return Snapshot();
            }
        }

        internal static bool Consume(DebugRequest request)
        {
            string path = PathName;
            lock (Gate)
            {
                try
                {
                    if (!File.Exists(path)) return false;
                    var profile = JsonSerializer.Deserialize<Profile>(File.ReadAllText(path), JsonOptions) ?? new();
                    if (profile.Request?.Id != request.Id) return false;
                    AtomicJson(AckPath(path), new Ack { Id = request.Id });
                    current = Normalize(profile with { Request = null });
                    loadedPath = path;
                    profileStamp = File.GetLastWriteTimeUtc(path);
                    ackStamp = File.GetLastWriteTimeUtc(AckPath(path));
                    hasProfile = true;
                    nextPoll = Environment.TickCount64 + 250;
                    Console.WriteLine($"[Sirus debug] consumed request {request.Id}");
                    return true;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
                {
                    Console.WriteLine($"[Sirus debug] could not acknowledge request {request.Id}: {ex.Message}");
                    return false;
                }
            }
        }

        static DebugSettings Snapshot() => new(current.Request, current.PinnedSkill, current.PinHoldSeconds,
            current.PauseRotation, current.Trace, current.Tuning, hasProfile, current.PlayerGod,
            current.NoStorms);

        static string? ReadAckId(string path)
        {
            if (!File.Exists(path)) return null;
            try { return JsonSerializer.Deserialize<Ack>(File.ReadAllText(path), JsonOptions)?.Id; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
        }

        static Profile Normalize(Profile value)
        {
            int? pin = value.PinnedSkill is >= 0 and <= 5 ? value.PinnedSkill : null;
            int hold = Math.Clamp(value.PinHoldSeconds, 1, 30);
            DebugRequest? request = value.Request;
            bool skillRequest = request?.Skill is >= 0 and <= 5
                && (request.AnimationEffect is null || request.Skill == 0 && AtlasBosses.SirusEffects.Contains(request.AnimationEffect.Value));
            if (request is not null && (string.IsNullOrWhiteSpace(request.Id) || request.Id.Length > 80 || !skillRequest))
                request = null;
            DebugTuning tuning = value.Tuning ?? new();
            if (tuning.Skill is < 0 or > 5) tuning = new();
            int? castMs = tuning.CastMs is >= 300 and <= 15000 ? tuning.CastMs : null;
            int? animationEffect = tuning.AnimationEffect is int effect && AtlasBosses.SirusEffects.Contains(effect) ? effect : null;
            double? angle = FiniteRange(tuning.AngleDegrees, -180, 180);
            double? distance = FiniteRange(tuning.DistanceCells, -80, 80);
            if (tuning.Skill != 0) { castMs = null; animationEffect = null; angle = null; distance = null; }
            // The apparition's controls stand on their own: they name a different actor's skill, so they are not
            // dropped when the body's tuning is cleared above.
            int? apparitionSkill = tuning.ApparitionSkill is >= 0 and <= 2 ? tuning.ApparitionSkill : null;
            double? apparitionSweep = FiniteRange(tuning.ApparitionSweepChance, 0, 1);
            int? apparitionCount = tuning.ApparitionCount is >= 1 and <= 40 ? tuning.ApparitionCount : null;
            double? apparitionSpread = FiniteRange(tuning.ApparitionSpreadCells, 0, 80);
            double? apparitionInterval = FiniteRange(tuning.ApparitionIntervalMs, 0, 3000);
            int? apparitionClip = tuning.ApparitionClipMs is >= 0 and <= 10000 ? tuning.ApparitionClipMs : null;
            double? apparitionRadius = FiniteRange(tuning.ApparitionRadius, 1, 40);
            return value with
            {
                Request = request,
                PinnedSkill = pin,
                PinHoldSeconds = hold,
                Tuning = new DebugTuning
                {
                    Skill = tuning.Skill, CastMs = castMs, AnimationEffect = animationEffect,
                    AngleDegrees = angle, DistanceCells = distance,
                    ApparitionSkill = apparitionSkill, ApparitionCount = apparitionCount,
                    ApparitionSpreadCells = apparitionSpread, ApparitionIntervalMs = apparitionInterval,
                    ApparitionClipMs = apparitionClip, ApparitionRadius = apparitionRadius,
                    ApparitionSweepChance = apparitionSweep,
                },
            };
        }

        static double? FiniteRange(double? value, double low, double high) => value is double d && double.IsFinite(d) && d >= low && d <= high ? d : null;

        static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true, WriteIndented = true };

        internal static void AtomicJson<T>(string path, T value)
        {
            string temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(value, JsonOptions));
            File.Move(temp, path, overwrite: true);
        }
    }

    internal static DebugSettings DebugControls => DebugProfile.Read();
    internal static bool ConsumeDebugRequest(DebugRequest request) => DebugProfile.Consume(request);
    /// <summary>Publishes what the encounter is doing right now so the dashboard can show it. The fight is the only
    /// thing that knows its own stage, phase, life and intermission deadline; the console reads the file this
    /// writes instead of guessing from the log. Best-effort: a locked or missing file must never disturb a fight,
    /// so every failure is swallowed.</summary>
    internal static void PublishState(string stage, int round, uint life, uint maxLife, bool invulnerable,
        double deadlineIn, int storms, int players, string detail)
    {
        try
        {
            string path = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(DebugProfile.PathName)!, "sirus-state.json"));
            DebugProfile.AtomicJson(path, new
            {
                at = DateTime.UtcNow.ToString("O"),
                stage,
                round,
                life,
                maxLife,
                lifePct = maxLife == 0 ? 0 : Math.Round(life * 100d / maxLife, 1),
                invulnerable,
                intermissionIn = Math.Round(deadlineIn, 2),
                storms,
                players,
                detail,
            });
        }
        catch { }
    }
}
