/// <summary>Directional hit attribution zone relative to a monster's facing angle.
/// Angles use the native <c>Positioned</c>/client rotation convention <c>atan2(dx, -dy)</c>: 0 faces north (−Y),
/// +π/2 faces east (+X), and positive angles turn clockwise. The relative angle is the attacker direction minus the
/// monster's facing, wrapped to [−π, π].</summary>
public enum MonsterPartZone : byte
{
    /// <summary>Matches any hit regardless of attacker direction.</summary>
    Any = 0,
    /// <summary>Matches hits originating in front of the monster (relative angle near 0).</summary>
    Front = 1,
    /// <summary>Matches hits originating behind the monster (relative angle near ±π).</summary>
    Back = 2,
    /// <summary>Matches hits originating on the monster's left flank (relative angle near −π/2).</summary>
    Left = 3,
    /// <summary>Matches hits originating on the monster's right flank (relative angle near +π/2).</summary>
    Right = 4,
}

/// <summary>
/// Declarative specification of a breakable/severable monster body part (e.g. head, wings, tail).
/// </summary>
public sealed record MonsterPartDefinition
{
    // A create has a u16 blob length. Reserve space for Positioned and Animated around the UTF-16 path.
    public const int MaxPropPathLength = (ushort.MaxValue - 128) / 2;

    /// <summary>Reserved <see cref="SpawnedMonster.SetTemporaryStats"/> key prefix owned by breakable parts
    /// (<c>part_break:{slot}</c>). Mods and encounters must not write keys starting with this prefix.</summary>
    public const string BreakStatPrefix = "part_break:";

    /// <summary>The temporary-stat source key used for a broken part's <see cref="MonsterPartDefinition.BreakStats"/>.</summary>
    public static string BreakStatKey(int slot) => $"{BreakStatPrefix}{slot}";

    /// <summary>Unique part identifier within a monster (matched case-insensitively).</summary>
    public required string Id { get; init; }

    /// <summary>Cumulative part damage required to break (or sever) this part. Must be greater than 0.</summary>
    public required int BreakThreshold { get; init; }

    /// <summary>Optional damage interval for part stagger triggers (0 disables staggers).</summary>
    public int StaggerThreshold { get; init; }

    /// <summary>Directional zone used when attributing hits from attacker/monster coordinates.</summary>
    public MonsterPartZone Zone { get; init; } = MonsterPartZone.Any;

    /// <summary>Half-angle of the directional cone in radians (default π/3 = ±60°). Must be finite and in (0, π].</summary>
    public float ArcHalfAngleRadians { get; init; } = MathF.PI / 3f;

    /// <summary>Multiplier applied to raw hit damage when accumulating part damage. Must be finite and ≥ 0.</summary>
    public double DamageMultiplier { get; init; } = 1.0;

    /// <summary>Whether breaking this part counts as severing it (e.g. tail cut).</summary>
    public bool Severable { get; init; }

    /// <summary>Optional <c>.ao</c> path for a world prop/doodad spawned at the monster's position on break.</summary>
    public string? SeveredPropAoPath { get; init; }

    /// <summary>Uniform scale of the spawned severed-part prop. Must be finite and in (0, 100].</summary>
    public float SeveredPropScale { get; init; } = 1f;

    /// <summary>Optional <c>StateMachine</c> shared-state name updated when this part breaks.</summary>
    public string? StateMachineFlag { get; init; }

    /// <summary>Value written to <see cref="StateMachineFlag"/> when this part breaks (default 1).</summary>
    public int StateMachineBrokenValue { get; init; } = 1;

    /// <summary>Optional stat modifiers applied to the monster via <see cref="SpawnedMonster.SetTemporaryStats"/> when broken.
    /// Stored under the reserved <see cref="BreakStatPrefix"/> key namespace (<c>part_break:{slot}</c>).</summary>
    public IReadOnlyList<(uint StatKey, int Value)>? BreakStats { get; init; }

    /// <summary>Validates all numeric and string fields against host/mod safety invariants.</summary>
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Id))
            throw new ArgumentException("Part Id must be non-empty.", nameof(Id));
        if (!Enum.IsDefined(Zone))
            throw new ArgumentOutOfRangeException(nameof(Zone), Zone, "Unknown MonsterPartZone.");
        if (BreakThreshold <= 0)
            throw new ArgumentOutOfRangeException(nameof(BreakThreshold), BreakThreshold, "BreakThreshold must be > 0.");
        if (StaggerThreshold < 0)
            throw new ArgumentOutOfRangeException(nameof(StaggerThreshold), StaggerThreshold, "StaggerThreshold must be >= 0.");
        if (!float.IsFinite(ArcHalfAngleRadians) || ArcHalfAngleRadians <= 0f || ArcHalfAngleRadians > MathF.PI)
            throw new ArgumentOutOfRangeException(nameof(ArcHalfAngleRadians), ArcHalfAngleRadians, "ArcHalfAngleRadians must be finite and in (0, PI].");
        if (!double.IsFinite(DamageMultiplier) || DamageMultiplier < 0d)
            throw new ArgumentOutOfRangeException(nameof(DamageMultiplier), DamageMultiplier, "DamageMultiplier must be finite and >= 0.");
        if (!float.IsFinite(SeveredPropScale) || SeveredPropScale <= 0f || SeveredPropScale > 100f)
            throw new ArgumentOutOfRangeException(nameof(SeveredPropScale), SeveredPropScale, "SeveredPropScale must be finite and in (0, 100].");
        if (SeveredPropAoPath is not null && string.IsNullOrWhiteSpace(SeveredPropAoPath))
            throw new ArgumentException("SeveredPropAoPath cannot be empty or whitespace when specified.", nameof(SeveredPropAoPath));
        if (SeveredPropAoPath is { Length: > MaxPropPathLength })
            throw new ArgumentOutOfRangeException(nameof(SeveredPropAoPath), "Prop path exceeds the create packet limit.");
        if (StateMachineFlag is not null && string.IsNullOrWhiteSpace(StateMachineFlag))
            throw new ArgumentException("StateMachineFlag cannot be empty or whitespace when specified.", nameof(StateMachineFlag));
        if (SeveredPropAoPath is not null && SeveredPropAoPath.Any(char.IsControl))
            throw new ArgumentException("SeveredPropAoPath cannot contain control characters.", nameof(SeveredPropAoPath));
        if (StateMachineFlag is not null && StateMachineFlag.Any(char.IsControl))
            throw new ArgumentException("StateMachineFlag cannot contain control characters.", nameof(StateMachineFlag));
    }
}

/// <summary>Mutable runtime state for a single breakable monster part.</summary>
public sealed class MonsterPartRuntime
{
    public const int MaxBreakStats = 128;

    public MonsterPartRuntime(MonsterPartDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        definition.Validate();
        // Never retain an arbitrary mod collection (and its load context) on a persistent monster.
        Definition = definition;
        if (definition.BreakStats is { } stats)
        {
            var copy = new List<(uint, int)>();
            foreach (var stat in stats)
            {
                if (copy.Count == MaxBreakStats) throw new ArgumentOutOfRangeException(nameof(definition.BreakStats));
                copy.Add(stat);
            }
            Definition = definition with { BreakStats = copy.AsReadOnly() };
        }
    }

    public int Slot { get; internal init; }
    public MonsterPartDefinition Definition { get; }
    public long DamageAccumulated { get; internal set; }
    // Fractional part damage carries across hits so a small multiplier never rounds a hit to zero and discards it.
    internal double damageAccumulatedExact;
    public int StaggerCount { get; internal set; }
    public bool IsBroken { get; internal set; }
    public bool IsSevered => IsBroken && Definition.Severable;

    /// <summary>Optional world object id of a bone-attached <c>EffectObject</c> representing this intact part;
    /// automatically removed when the part breaks.</summary>
    public uint? AttachedVisualObjectId { get; private set; }
    WeakReference<byte[]>? visualCreate;

    /// <summary>Bind the current effect create, so a recycled id cannot remove its replacement. Call after the create
    /// has been admitted/recorded in the area (for example once <c>SendWorldCreate</c> succeeded or a create is in
    /// <c>Area.Objects</c>).</summary>
    public bool BindAttachedVisual(GameArea area, uint id)
    {
        if (area.Objects.EffectCreate(id) is not { } create) return false;
        lock (this)
        {
            visualCreate = new(create);
            AttachedVisualObjectId = id;
        }
        return true;
    }

    public uint? TakeAttachedVisual(GameArea area)
    {
        uint? id;
        WeakReference<byte[]>? binding;
        lock (this)
        {
            id = AttachedVisualObjectId;
            AttachedVisualObjectId = null;
            binding = visualCreate;
            visualCreate = null;
        }
        return id is uint key && binding is not null && binding.TryGetTarget(out var create)
            && ReferenceEquals(create, area.Objects.EffectCreate(key)) ? id : null;
    }

    /// <summary>World object id of the severed-part prop spawned when this part broke, if any. Cleared when the prop is
    /// retired, evicted or exploded, or by <c>Game.ResetMonsterParts</c>.</summary>
    public uint? SeveredPropObjectId { get; set; }
}

/// <summary>Immutable outcome of applying a hit to a single monster part.</summary>
public readonly record struct MonsterPartHitResult(
    string PartId,
    MonsterPartRuntime Part,
    int DamageApplied,
    long TotalDamage,
    bool Staggered,
    int StaggerCount,
    bool JustBroke,
    bool Severed);

/// <summary>
/// Thread-safe per-monster container tracking multi-part damage accumulation, staggers, and part breaks/severs.
/// All internal state transitions occur under an internal lock; callers dispatch hooks and wire updates outside it.
/// </summary>
public sealed class MonsterPartState
{
    public const int MaxParts = 64;
    long generation;
    public long Generation => Volatile.Read(ref generation);
    readonly Lock gate = new();
    readonly MonsterPartRuntime[] parts;
    readonly Dictionary<string, MonsterPartRuntime> byId;

    public MonsterPartState(IEnumerable<MonsterPartDefinition> definitions)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        var list = new List<MonsterPartRuntime>();
        var map = new Dictionary<string, MonsterPartRuntime>(StringComparer.OrdinalIgnoreCase);
        foreach (var def in definitions)
        {
            if (list.Count == MaxParts) throw new ArgumentOutOfRangeException(nameof(definitions));
            if (def is null) throw new ArgumentException("Part definition cannot be null.", nameof(definitions));
            def.Validate();
            string key = def.Id.Trim();
            if (!map.TryAdd(key, null!))
                throw new ArgumentException($"Duplicate monster part id '{def.Id}'.", nameof(definitions));
            var runtime = new MonsterPartRuntime(def with { Id = key }) { Slot = list.Count };
            map[key] = runtime;
            list.Add(runtime);
        }
        parts = [.. list];
        All = Array.AsReadOnly(parts);
        byId = map;
    }

    /// <summary>All parts registered on this monster in declaration order.</summary>
    public IReadOnlyList<MonsterPartRuntime> All { get; }

    /// <summary>Looks up a part by case-insensitive id, or <c>null</c> when absent.</summary>
    public MonsterPartRuntime? Get(string partId)
    {
        if (string.IsNullOrWhiteSpace(partId)) return null;
        return byId.TryGetValue(partId.Trim(), out var part) ? part : null;
    }

    public bool IsBroken(string partId)
    {
        if (Get(partId) is not { } part) return false;
        lock (gate) return part.IsBroken;
    }

    public bool IsSevered(string partId)
    {
        if (Get(partId) is not { } part) return false;
        lock (gate) return part.IsSevered;
    }

    /// <summary>
    /// Applies explicit hit-attributed damage to a named part. Returns <c>false</c> when the part does not exist,
    /// is already broken, or the scaled damage is ≤ 0.
    /// </summary>
    public bool TryApplyDamage(string partId, int rawDamage, out MonsterPartHitResult result)
    {
        result = default;
        if (rawDamage <= 0 || Get(partId) is not { } part) return false;
        lock (gate)
            return TryApplyLocked(part, rawDamage, out result);
    }

    /// <summary>
    /// Attributes a hit from <paramref name="attackerPos"/> against a monster at <paramref name="monsterPos"/> facing
    /// <paramref name="monsterFacingRadians"/> to all matching unbroken parts, returning every part that took damage.
    /// <paramref name="monsterFacingRadians"/> uses the native <c>Positioned</c> rotation convention
    /// <c>atan2(dx, -dy)</c> (0 faces −Y/north, +π/2 faces +X/east).
    /// </summary>
    public IReadOnlyList<MonsterPartHitResult> ApplyDirectionalDamage(int rawDamage, (int X, int Y) monsterPos,
        (int X, int Y) attackerPos, float monsterFacingRadians)
    {
        if (rawDamage <= 0 || parts.Length == 0) return [];
        float facing = float.IsFinite(monsterFacingRadians) ? monsterFacingRadians : 0f;
        double dx = (double)attackerPos.X - monsterPos.X;
        double dy = (double)attackerPos.Y - monsterPos.Y;
        bool hasDirection = dx != 0d || dy != 0d;
        float relAngle = hasDirection ? WrapAngle((float)Math.Atan2(dx, -dy) - facing) : 0f;

        List<MonsterPartHitResult>? results = null;
        lock (gate)
        {
            for (int i = 0; i < parts.Length; i++)
            {
                var part = parts[i];
                if (part.IsBroken) continue;
                if (!MatchesZone(part.Definition.Zone, part.Definition.ArcHalfAngleRadians, hasDirection, relAngle))
                    continue;
                if (TryApplyLocked(part, rawDamage, out var hit))
                    (results ??= []).Add(hit);
            }
        }
        return results is not null ? results : [];
    }

    /// <summary>Resets part damage counters, stagger counts and the broken flag, and advances <see cref="Generation"/>
    /// so pending hit/visual dispatches are discarded. It does not retire attached visuals or severed props, remove
    /// break stat sources, or restore part-written state-machine flags; use <c>Game.ResetMonsterParts</c> for a full
    /// reset of an attached monster.</summary>
    public void Reset()
    {
        lock (gate)
        {
            Interlocked.Increment(ref generation);
            for (int i = 0; i < parts.Length; i++)
            {
                parts[i].DamageAccumulated = 0;
                parts[i].damageAccumulatedExact = 0;
                parts[i].StaggerCount = 0;
                parts[i].IsBroken = false;
            }
        }
    }

    static bool TryApplyLocked(MonsterPartRuntime part, int rawDamage, out MonsterPartHitResult result)
    {
        result = default;
        if (part.IsBroken || rawDamage <= 0) return false;
        double scaledRaw = rawDamage * part.Definition.DamageMultiplier;
        if (!(scaledRaw > 0d) || double.IsNaN(scaledRaw)) return false;

        double prevExact = part.damageAccumulatedExact;
        double nextExact = prevExact + scaledRaw;
        if (!double.IsFinite(nextExact) || nextExact > long.MaxValue) nextExact = long.MaxValue;
        long prev = (long)Math.Floor(prevExact);
        long next = (long)Math.Floor(nextExact);
        long delta = next - prev;
        int applied = delta <= 0 ? 0 : delta >= int.MaxValue ? int.MaxValue : (int)delta;
        part.damageAccumulatedExact = nextExact;
        part.DamageAccumulated = next;

        bool staggered = false;
        int staggerThreshold = part.Definition.StaggerThreshold;
        if (staggerThreshold > 0)
        {
            long prevSteps = (long)Math.Floor(prevExact / staggerThreshold);
            long nextSteps = (long)Math.Floor(nextExact / staggerThreshold);
            if (nextSteps > prevSteps)
            {
                staggered = true;
                long totalStaggers = part.StaggerCount + (nextSteps - prevSteps);
                part.StaggerCount = totalStaggers >= int.MaxValue ? int.MaxValue : (int)totalStaggers;
            }
        }

        bool justBroke = false;
        if (nextExact >= part.Definition.BreakThreshold)
        {
            part.IsBroken = true;
            justBroke = true;
        }

        result = new MonsterPartHitResult(
            part.Definition.Id,
            part,
            applied,
            next,
            staggered,
            part.StaggerCount,
            justBroke,
            justBroke && part.Definition.Severable);
        return true;
    }

    internal static bool MatchesZone(MonsterPartZone zone, float halfAngle, bool hasDirection, float relAngle)
    {
        if (!float.IsFinite(relAngle) || !float.IsFinite(halfAngle)) return false;
        if (zone == MonsterPartZone.Any) return true;
        if (!hasDirection) return false;
        float center = zone switch
        {
            MonsterPartZone.Front => 0f,
            MonsterPartZone.Back => MathF.PI,
            MonsterPartZone.Left => -MathF.PI * 0.5f,
            MonsterPartZone.Right => MathF.PI * 0.5f,
            _ => float.NaN,
        };
        if (!float.IsFinite(center)) return false;
        float delta = MathF.Abs(WrapAngle(relAngle - center));
        return float.IsFinite(delta) && delta <= halfAngle + 1e-5f;
    }

    internal static float WrapAngle(float radians)
    {
        if (!float.IsFinite(radians)) return float.NaN;
        return MathF.IEEERemainder(radians, MathF.Tau);
    }
}
