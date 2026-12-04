/// <summary>
/// Flicker Strike (ActionTypes <c>FlickerStrike</c>, HASH16 0x6352): the monster it goes to, as the client's action picks
/// it (<c>0x141a5fa50</c>). That is the clicked monster when it is in range, else the monster in range nearest to the
/// aimed point, else none. In range means that the distance from the player, less the monster's size, is at most
/// 40 cells × (1 + <c>flicker_strike_teleport_range_+%</c> / 100), or 60 with <c>apply_cut_debuff_on_hit</c>
/// (<c>0x141a60380</c>, <c>0x141a60180</c>). The client's action never moves the player itself (traced live
/// 2026-11-09), so the server teleports it.
/// </summary>
public static class FlickerStrike
{
    public const ushort Action = 0x6352;

    /// <summary>The farthest a target may be, in cells (the client truncates the product).</summary>
    public static int Range(int teleportRangePct, bool cutDebuff) =>
        (int)((teleportRangePct + 100) / 100f * (cutDebuff ? 60 : 40));

    /// <summary>Whether a monster of this size at <paramref name="target"/> is within <paramref name="range"/> of the player.</summary>
    public static bool InRange((int X, int Y) player, (int X, int Y) target, int size, int range)
    {
        float dx = target.X - player.X, dy = target.Y - player.Y;
        float d = MathF.Sqrt(dx * dx + dy * dy);
        if (size > 0) d = MathF.Max(d - size, 0);
        return d * d <= (float)(range * range);
    }

    /// <summary>The hostile monster Flicker Strike goes to, or null when none is in range.</summary>
    public static (uint Id, (int X, int Y) At)? Pick(IEnumerable<(uint Id, (int X, int Y) At, int Size, bool Hostile)> monsters,
        (int X, int Y) player, (int X, int Y) aim, int range, uint clicked = 0)
    {
        (uint Id, (int X, int Y) At)? best = null;
        long bestDistance = 0;
        foreach (var (id, at, size, hostile) in monsters)
        {
            // Only hostile monsters, a clicked one included: the client's pick checks the factions (0x141a603e0, 0x141a61c00).
            if (!hostile || !InRange(player, at, size, range)) continue;
            if (clicked != 0 && id == clicked) return (id, at);
            long dx = at.X - aim.X, dy = at.Y - aim.Y, distance = dx * dx + dy * dy;
            // The client keeps a later monster at the same distance (<=).
            if (best is null || distance <= bestDistance) (best, bestDistance) = ((id, at), distance);
        }
        return best;
    }

    /// <summary>A uniformly random hostile monster in range (for Multistrike repeat auto-targeting), or null when none is in range.</summary>
    public static (uint Id, (int X, int Y) At)? PickRandom(IEnumerable<(uint Id, (int X, int Y) At, int Size, bool Hostile)> monsters,
        (int X, int Y) player, int range, Random rng)
    {
        (uint Id, (int X, int Y) At)? picked = null;
        int seen = 0;
        foreach (var (id, at, size, hostile) in monsters)
        {
            if (!hostile || !InRange(player, at, size, range)) continue;
            seen++;
            if (rng.Next(seen) == 0) picked = (id, at);
        }
        return picked;
    }

    /// <summary>Preferred outer radius around a monster of <paramref name="monsterSize"/> for Flicker Strike's landing ring.</summary>
    public static int LandingOuterRadius(int monsterSize)
    {
        int size = Math.Max(0, monsterSize);
        int minDist = Math.Max(2, size + 1);
        return Math.Max(minDist + 2, size + 3);
    }

    /// <summary>Picks a random reachable cell around <paramref name="target"/> instead of stacking on its center,
    /// preferring positions away from <paramref name="playerAt"/> so repeated strikes on a single target flicker around it.</summary>
    public static (int X, int Y) PickLanding((int X, int Y) playerAt, (int X, int Y) target, int monsterSize,
        (int X, int Y) fallback, Func<int, int, bool> canStand, Random rng)
    {
        int size = Math.Max(0, monsterSize);
        int minDist = Math.Max(2, size + 1);
        int maxDist = LandingOuterRadius(size);
        int minDistSq = minDist * minDist;
        int maxDistSq = maxDist * maxDist;
        int minStep = Math.Max(3, minDist);
        int minStepSq = minStep * minStep;

        (int X, int Y) preferred = fallback, ringOther = fallback, innerOther = fallback;
        int preferredCount = 0, ringOtherCount = 0, innerOtherCount = 0;

        for (int dy = -maxDist; dy <= maxDist; dy++)
        {
            int dySq = dy * dy;
            int y = target.Y + dy;
            for (int dx = -maxDist; dx <= maxDist; dx++)
            {
                int dSq = dx * dx + dySq;
                if (dSq == 0 || dSq > maxDistSq) continue;
                int x = target.X + dx;
                if (x == playerAt.X && y == playerAt.Y) continue;

                bool inRing = dSq >= minDistSq;
                if (preferredCount > 0)
                {
                    if (!inRing) continue;
                    int sdx = x - playerAt.X, sdy = y - playerAt.Y;
                    if (sdx * sdx + sdy * sdy < minStepSq) continue;
                    if (!canStand(x, y)) continue;
                    preferredCount++;
                    if (rng.Next(preferredCount) == 0) preferred = (x, y);
                    continue;
                }

                if (ringOtherCount > 0 && !inRing) continue;
                if (!canStand(x, y)) continue;

                if (inRing)
                {
                    int sdx = x - playerAt.X, sdy = y - playerAt.Y;
                    if (sdx * sdx + sdy * sdy >= minStepSq)
                    {
                        preferredCount = 1;
                        preferred = (x, y);
                    }
                    else
                    {
                        ringOtherCount++;
                        if (rng.Next(ringOtherCount) == 0) ringOther = (x, y);
                    }
                }
                else
                {
                    innerOtherCount++;
                    if (rng.Next(innerOtherCount) == 0) innerOther = (x, y);
                }
            }
        }

        if (preferredCount > 0) return preferred;
        if (ringOtherCount > 0) return ringOther;
        if (innerOtherCount > 0) return innerOther;
        return fallback;
    }
}
