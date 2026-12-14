using System.Globalization;
using System.Text.Json;

/// <summary>
/// Developer-only, file-backed overrides for boss presentation calibration. Values are read on demand when the file's
/// timestamp changes, so tweaking Config/boss-tuning.json does not require a module build or Gateway restart.
/// Invalid/missing settings fall back to the fight's authored values.
/// </summary>
static class BossSkillTuning
{
    internal sealed record ShaperBeam
    {
        public double? ActionSeconds { get; init; }
        public double? EffectSeconds { get; init; }
        public int? AnimationEffect { get; init; }
        public double AimAngleOffsetDegrees { get; init; }
        public double AimDistanceOffsetCells { get; init; }
        public double StartOffsetX { get; init; }
        public double StartOffsetY { get; init; }
        public double EndOffsetX { get; init; }
        public double EndOffsetY { get; init; }
        /// <summary>Provisional server hit-lane half-width in grid cells; no native width field has been established.</summary>
        public double HitWidthCells { get; init; } = 2.0;
    }

    internal sealed record ShaperFlickerSlam
    {
        public double? ActionSeconds { get; init; }
        public double? ContactFraction { get; init; }
        public int? AnimationEffect { get; init; }
        public double DisappearSeconds { get; init; } = 1.2;
        public double AppearSeconds { get; init; } = 1.2;
        public double ImpactEffectSeconds { get; init; } = 2.5;
        public double ImpactRadius { get; init; } = 9;
        public double ImpactOffsetX { get; init; }
        public double ImpactOffsetY { get; init; }
        public double? LandingDistanceCells { get; init; }
        public double? LandingAngleOffsetDegrees { get; init; }
    }

    /// <summary>`"shaperDebug"` in the profile: the switches a full Shaper run needs while it is being built. They
    /// are read every time the file changes, so a fight can be nudged without a module build or a Gateway restart.
    /// Nothing outside the Shaper encounter reads them.</summary>
    internal sealed record ShaperDebugControls
    {
        /// <summary>Force this skill instead of the rotation. Same vocabulary as a one-shot `test.skill`.</summary>
        public string? PinnedSkill { get; init; }
        /// <summary>Skip the rotation entirely: the fight only ever plays what `PinnedSkill` names.</summary>
        public bool PauseRotation { get; init; }
        /// <summary>Cut the banish intermission's dwell so the two intermissions can be watched back to back.</summary>
        public bool FastBanishReturn { get; init; }
        /// <summary>The encounter deals no damage to players, so a full run can be watched to the end.</summary>
        public bool PlayerGod { get; init; }
        /// <summary>Emit `[shaper-audit]` lines for every action, whether or not it was a calibration one.</summary>
        public bool Trace { get; init; }
        /// <summary>Constant acceleration for ShaperProjectile row 220 in cells/s² (0x1419f5f70 sets +0x524 = 50.0f;
        /// 0x1419f6180 integrates d(t) = v0*t + 0.5*50.0*t² with v0 = 5 * 0.092 = 0.46 cells/s).</summary>
        public double OrbAccelerationCellsPerSecondSquared { get; init; } = 50.0;
        /// <summary>How far (cells) from the player the Shaper blinks before each barrage. The retail Shaper is not in
        /// one fixed place when he fires, and the client only moves an actor between actions — a teleport sent
        /// mid-action is ignored and stops the visible nova, and the action's aim cell does not move him at all — so
        /// the blink happens before the cast and this distance rides on it. Development value: no client table and no
        /// native field carries it. 0 keeps him where he stands.</summary>
        public int BulletHellMoveCells { get; init; } = 14;
    }

    internal sealed record TestRequest
    {
        public string? Id { get; init; }
        public string? Skill { get; init; }
        /// <summary>1..100: clamp the boss's life to this percentage so a threshold can be reached in one hit.
        /// The Shaper carries 75 million life, which is a long walk to 50% or 25% otherwise.</summary>
        public int? ForceLifePercent { get; init; }
        /// <summary>1 or 2: run the first or second banish intermission on the next step.</summary>
        public int? ForceIntermission { get; init; }
        /// <summary>1..13: drive `TheShaper.ot`'s `Transitionable` state to this value on the next step, so the
        /// arena's own state machine can be stepped one state at a time.</summary>
        public int? StepTransitionState { get; init; }
    }

    /// <summary>The one-shot request ids already executed. Kept on disk so a module hot reload, or a re-read of an
    /// unchanged profile, cannot replay a request that already ran (the same guard `Sirus.Debug.cs` uses).</summary>
    sealed record Ack
    {
        public string Id { get; init; } = "";
    }

    sealed record FileSettings
    {
        public ShaperBeam? ShaperCelestialBeam { get; init; }
        public ShaperFlickerSlam? ShaperFlickerSlam { get; init; }
        public ShaperDebugControls? ShaperDebug { get; init; }
        public TestRequest? Test { get; init; }
    }

    /// <summary>Every skill a one-shot request may name. Matched case-insensitively, then normalized to the spelling
    /// used here, so `flickerslam`, `FlickerSlam` and `flickerSlam` are one request.</summary>
    internal static string? NormalizeSkill(string? skill) => skill?.Trim().ToLowerInvariant() switch
    {
        "melee" => "melee",
        "beam" => "beam",
        "volley" => "volley",
        "flickerslam" => "flickerSlam",
        "retreat" => "retreat",
        "bullethell" => "bulletHell",
        "portal" => "portal",
        "banish" => "banish",
        "uberbullethell" => "uberBulletHell",
        "uberteleport" => "uberTeleport",
        "anomaly" or "whiteball" => "anomaly",
        _ => null,
    };

    internal static TestRequest? PendingTest
    {
        get
        {
            var request = NormalizeTest(Settings().Test);
            if (request?.Id is not { Length: > 0 } requestId) return null;
            lock (Gate)
            {
                if (requestId == consumedTestId) return null;
                consumedTestId = requestId;
                Acknowledge(requestId);
                return request;
            }
        }
    }

    static readonly object Gate = new();
    static DateTime lastWriteUtc;
    static long nextCheckTick;
    static bool seen;
    static string? loadedPath;
    static FileSettings current = new();

    static string? warned;
    static string? consumedTestId;

    static string PathName => Environment.GetEnvironmentVariable("Game_BOSS_TUNING") is { Length: > 0 } custom
        ? Path.GetFullPath(custom)
        : Path.GetFullPath(Path.Combine(Environment.CurrentDirectory, "Config", "boss-tuning.json"));

    static string AckPath(string path) => Path.Combine(Path.GetDirectoryName(path) ?? ".", "boss-tuning-ack.json");

    static FileSettings Settings()
    {
        string path = PathName;
        lock (Gate)
        {
            long now = Environment.TickCount64;
            if (path == loadedPath && now < nextCheckTick) return current;
            nextCheckTick = now + 250;
            try
            {
                if (!File.Exists(path))
                {
                    if (seen || path != loadedPath)
                    {
                        current = new();
                        Console.WriteLine($"[boss-tuning] no profile at {path}; using authored values");
                    }
                    seen = false;
                    loadedPath = path;
                    return current;
                }
                DateTime stamp = File.GetLastWriteTimeUtc(path);
                if (seen && path == loadedPath && stamp == lastWriteUtc) return current;
                var parsed = JsonSerializer.Deserialize<FileSettings>(File.ReadAllText(path), new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true,
                }) ?? new();
                // Test requests are edge-triggered by id; after consuming one, don't treat an unchanged file as pending.
                current = parsed;
                // A request this process already executed (or a previous one did, before a hot reload) is not pending.
                if (current.Test is { } request && request.Id == ReadAckId(path)) current = current with { Test = null };
                Console.WriteLine($"[boss-tuning] loaded {path}; test request={parsed.Test?.Skill ?? "none"}"
                    + $"; debug={(parsed.ShaperDebug is { } debug && (debug.PinnedSkill is not null || debug.PauseRotation || debug.PlayerGod || debug.Trace) ? "on" : "off")}");
                lastWriteUtc = stamp;
                loadedPath = path;
                seen = true;
                warned = null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                string message = $"{path}: {ex.Message}";
                if (message != warned)
                {
                    Console.WriteLine($"[boss-tuning] ignored invalid file: {message}");
                    warned = message;
                }
                return current;
            }
            return current;
        }
    }

    static string? ReadAckId(string path)
    {
        string ack = AckPath(path);
        try
        {
            if (!File.Exists(ack)) return null;
            return JsonSerializer.Deserialize<Ack>(File.ReadAllText(ack), AckOptions)?.Id;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>Records the request id on disk before the fight acts on it, so nothing can replay it. Best-effort: a
    /// read-only Config folder must not stop the request that was already accepted.</summary>
    static void Acknowledge(string id)
    {
        try
        {
            AtomicJson(AckPath(PathName), new Ack { Id = id });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"[boss-tuning] could not acknowledge request {id}: {ex.Message}");
        }
    }

    static readonly JsonSerializerOptions AckOptions = new() { PropertyNameCaseInsensitive = true, WriteIndented = true };

    /// <summary>Clamps a request to the values the encounter can honour; anything out of range is dropped, not
    /// silently replaced, so a typo shows up as "no skill" instead of the wrong skill.</summary>
    internal static TestRequest? NormalizeTest(TestRequest? request)
    {
        if (request?.Id is not { Length: > 0 and <= 80 }) return null;
        string? skill = NormalizeSkill(request.Skill);
        int? forceLife = request.ForceLifePercent is >= 1 and <= 100 ? request.ForceLifePercent : null;
        int? forceIntermission = request.ForceIntermission is 1 or 2 ? request.ForceIntermission : null;
        int? stepTransition = request.StepTransitionState is >= 1 and <= 13 ? request.StepTransitionState : null;
        if (skill is null && forceLife is null && forceIntermission is null && stepTransition is null) return null;
        return request with
        {
            Skill = skill,
            ForceLifePercent = forceLife,
            ForceIntermission = forceIntermission,
            StepTransitionState = stepTransition,
        };
    }

    internal static ShaperBeam Beam
    {
        get
        {
            var value = Settings().ShaperCelestialBeam ?? new();
            return value with
            {
                ActionSeconds = In(value.ActionSeconds, 0.3, 15),
                EffectSeconds = In(value.EffectSeconds, 0.1, 30),
                AnimationEffect = value.AnimationEffect is > 0 and < 65536 ? value.AnimationEffect : null,
                AimAngleOffsetDegrees = FiniteClamp(value.AimAngleOffsetDegrees, -180, 180),
                AimDistanceOffsetCells = FiniteClamp(value.AimDistanceOffsetCells, -80, 80),
                StartOffsetX = FiniteClamp(value.StartOffsetX, -40, 40),
                StartOffsetY = FiniteClamp(value.StartOffsetY, -40, 40),
                EndOffsetX = FiniteClamp(value.EndOffsetX, -80, 80),
                EndOffsetY = FiniteClamp(value.EndOffsetY, -80, 80),
                HitWidthCells = FiniteClamp(value.HitWidthCells, 0.25, 20),
            };
        }
    }

    internal static ShaperFlickerSlam FlickerSlam
    {
        get
        {
            var value = Settings().ShaperFlickerSlam ?? new();
            return value with
            {
                ActionSeconds = In(value.ActionSeconds, 0.3, 15),
                ContactFraction = In(value.ContactFraction, 0, 1),
                AnimationEffect = value.AnimationEffect is > 0 and < 65536 ? value.AnimationEffect : null,
                DisappearSeconds = FiniteClamp(value.DisappearSeconds, 0.1, 10),
                AppearSeconds = FiniteClamp(value.AppearSeconds, 0.1, 10),
                ImpactEffectSeconds = FiniteClamp(value.ImpactEffectSeconds, 0.1, 30),
                ImpactRadius = FiniteClamp(value.ImpactRadius, 1, 40),
                ImpactOffsetX = FiniteClamp(value.ImpactOffsetX, -40, 40),
                ImpactOffsetY = FiniteClamp(value.ImpactOffsetY, -40, 40),
                LandingDistanceCells = In(value.LandingDistanceCells, 1, 20),
                LandingAngleOffsetDegrees = In(value.LandingAngleOffsetDegrees, -180, 180),
            };
        }
    }

    /// <summary>`"shaperDebug"` from the profile, normalized. An unknown pinned skill is dropped rather than guessed:
    /// a fight that silently plays the wrong skill is worse than one that plays its rotation.</summary>
    internal static ShaperDebugControls ShaperDebug
    {
        get
        {
            var value = Settings().ShaperDebug ?? new();
            return value with
            {
                PinnedSkill = NormalizeSkill(value.PinnedSkill),
                OrbAccelerationCellsPerSecondSquared = FiniteClamp(value.OrbAccelerationCellsPerSecondSquared, 0, 100),
            };
        }
    }

    static double? In(double? value, double min, double max) => value is { } number && double.IsFinite(number) && number >= min && number <= max
        ? number : null;

    static double FiniteClamp(double value, double min, double max) => double.IsFinite(value) ? Math.Clamp(value, min, max) : 0;

    /// <summary>Accept an animation override only when it is one of this spawned actor's actual granted effects.</summary>
    internal static int AnimationEffect(SpawnedMonster monster, int currentEffect, int? requestedEffect)
    {
        if (requestedEffect is not int effect) return currentEffect;
        return monster.SkillIds.Any(skill => skill.Effect == effect) ? effect : currentEffect;
    }

    static void AtomicJson<T>(string path, T value)
    {
        string temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(value, AckOptions));
        File.Move(temp, path, overwrite: true);
    }

    /// <summary>Publishes what the Shaper encounter is doing right now so the dashboard can show it, in the same
    /// shape `Sirus.PublishState` uses. The fight is the only thing that knows its stage, phase, transition state,
    /// life and intermission flags; the console reads this file instead of guessing from the log. Best-effort: a
    /// locked or missing file must never disturb a fight, so every failure is swallowed.</summary>
    internal static void PublishShaperState(
        string stage,
        int phaseCompleted,
        int nextPercent,
        byte transitionState,
        string stance,
        uint life,
        uint maxLife,
        bool shielding,
        ushort immunityBuffRow,
        bool zanaBubbleActive,
        bool banishActive,
        int activePortals,
        string? lastSkill,
        string detail)
    {
        try
        {
            string path = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(PathName) ?? ".", "shaper-state.json"));
            AtomicJson(path, new
            {
                at = DateTime.UtcNow.ToString("O"),
                stage,
                phaseCompleted,
                nextPercent,
                transitionState,
                stance,
                life,
                maxLife,
                lifePct = maxLife == 0 ? 0 : Math.Round(life * 100d / maxLife, 1),
                shielding,
                immunityBuffRow,
                zanaBubbleActive,
                banishActive,
                activePortals,
                lastSkill,
                detail,
            });
        }
        catch { }
    }

    /// <summary>One structured line per action, so the three clocks (action, effect lifetime, contact) and the damage
    /// framing can be checked against the client without reading the whole log. Off unless `shaperDebug.trace` is set
    /// or the caller forces it for a calibration run.</summary>
    internal static void LogShaperAudit(
        uint bossId,
        string skillName,
        int effectId,
        ushort wireSkillId,
        double actionSeconds,
        int effectDurationMs,
        double? contactFraction,
        string detail,
        bool force = false)
    {
        if (!force && !ShaperDebug.Trace) return;
        string contact = contactFraction is double c ? c.ToString("0.###", CultureInfo.InvariantCulture) : "none";
        Console.WriteLine($"[shaper-audit] boss=0x{bossId:x} skill={skillName} effect={effectId} wire=0x{wireSkillId:x4} "
            + $"actionMs={Math.Round(actionSeconds * 1000)} durationMs={effectDurationMs} contact={contact} {detail}");
    }
}
