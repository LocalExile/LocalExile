/// <summary>Verified same-use multi-strike scheduling for player gem attacks.</summary>
public static class SkillMultiStrike
{
    static readonly string[] CountInputs = ["eligible", "additional_hits"];

    /// <summary>
    /// The stat also occurs on skills with different hit cadence rules. Only Double Strike's documented same-target
    /// double hit is enabled here; other skills keep their existing path.
    /// </summary>
    public static int StrikeCount(string? effectId, int additionalHits, bool immediate, bool channelled, bool spell, bool wave)
    {
        bool eligible = !immediate && !channelled && !spell && !wave
            && effectId is ("DoubleStrike" or "DoubleStrikeAltX" or "DoubleStrikeAltY" or "VaalDoubleStrike");
        int code = eligible ? 1 + Math.Max(0, additionalHits) : 1;
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(Quantities.Of("skill_multistrike_count", code, CountInputs, [eligible ? 1 : 0, additionalHits]), 1, int.MaxValue);
    }

    /// <summary>Snapshot caller-level exclusions before a multi-strike use adds its first-strike victims.</summary>
    public static ISet<uint>? SnapshotPriorTargets(ISet<uint>? once, int strikeCount) =>
        strikeCount > 1 ? once?.ToHashSet() : null;

    public static bool WasHitBeforeUse(ISet<uint>? priorTargets, uint targetId) => priorTargets?.Contains(targetId) == true;
}
