/// <summary>
/// The strike cells of a FireStorm action as the client picks them from the action it was sent (3.29.3,
/// Actions::FireStorm start, vtable slot 0x538): a skill whose behaviour variation is not the Vaal one (3).
/// One generator for the whole storm, seeded with the action's sequence, the byte at action +0x11c (2 in every
/// server-started cast seen in the client), and the actor's object id. Each strike draws its distance
/// (sqrt of a uniform draw up to radius squared) and then its angle. Measured in the 3.29.3c client on the
/// strongbox Firestorm and Lightning Storm daemons.
/// </summary>
public static class ClientStorm
{
    const uint ServerStartedByte = 2;

    // Far above any drop area a map gives. The server walks each strike's line a cell at a time, so an override past
    // this is cut, and its strikes then differ from the client's.
    const int MaxDropRadius = 1000;

    /// <summary>The drop radius (cells). The base is the client's own constant by behaviour variation, not the
    /// skill's base radius; the area percents add up, then the square root is taken in whole percents.
    /// <paramref name="stormAreaPct"/> (firestorm_base_area_of_effect_+%) must not be 0: the client then reads
    /// total_skill_area_of_effect_radius_+%_including_final instead, which no strongbox storm does (both rows carry
    /// 107).</summary>
    public static int DropRadius(int variation, int additionalRadius, int stormAreaPct, int skillAreaPct,
        int moreAreaPct, int radiusMorePct)
    {
        // Every factor is kept in 0..int.MaxValue: an override cannot turn the radius negative (squared, it would
        // still scatter strikes) or overflow the products.
        static long Bound(long value) => Math.Clamp(value, 0, int.MaxValue);
        long baseRadius = Bound((variation switch { 1 or 2 or 4 => 22, 3 => 20, _ => 25 }) + (long)additionalRadius);
        long area = Bound(Bound(100L + stormAreaPct + skillAreaPct) * Bound(100L + moreAreaPct) / 100);
        long side = (long)Math.Sqrt(area * 100);
        side = Bound(side * Bound(100L + radiusMorePct) / 100);
        return (int)Math.Min(baseRadius * side / 100, MaxDropRadius);
    }

    /// <summary>One strike per <paramref name="delayMs"/> from the start to the duration inclusive: seconds after
    /// the storm's start and the cell. The client leaves out a strike whose line from the aim is blocked, after its
    /// two draws, so the caller filters the result. No strikes without a delay; at most
    /// <see cref="SkillCatalog.StormInfo.MaxFalls"/>.</summary>
    public static (double After, (int X, int Y) Cell)[] Strikes(int delayMs, int durationMs, int radius,
        (int X, int Y) aim, uint owner, ushort sequence)
    {
        if (delayMs <= 0) return [];
        var random = new AnimationVariantSelector.NativeRandom([sequence, ServerStartedByte, owner, 0, 0, 0, 0, 0]);
        // In long: an extreme override duration would overflow the + 1 before the clamp.
        int count = (int)Math.Clamp((long)durationMs / delayMs + 1, 1, SkillCatalog.StormInfo.MaxFalls);
        var strikes = new (double, (int, int))[count];
        for (int i = 0; i < strikes.Length; i++)
        {
            float distance = MathF.Sqrt(random.Range(0, (float)radius * radius));
            float angle = random.Range(0, 6.2831855f);
            strikes[i] = (i * delayMs / 1000.0,
                (aim.X + (int)(MathF.Sin(angle) * distance), aim.Y + (int)(MathF.Cos(angle) * distance)));
        }
        return strikes;
    }
}
