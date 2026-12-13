using GameServer.Core.World;

public static partial class Game
{
    // BlastRain, 3.29.3d 0x141b5f600. The attack's contact starts the timer.
    // The 330 ms descent follows the longer of flight and weapon recovery.
    internal static double BlastRainFirstImpact(int fallSpeed, double attackSeconds) =>
        .33f + Math.Max(.325f * Math.Clamp(100f / Math.Max(1, 100 + fallSpeed), 0f, 2.4f), .4f * (float)attackSeconds);

    internal static double BlastRainInterval(int delayMs) => Math.Max(.001f, delayMs * .001f);

    // Direct volleys use the first action contact and no outstanding repeats.
    // Each arrow consumes two draws even if the ray from the aim crosses a wall.
    internal static IEnumerable<((int X, int Y) Cell, int Step)> BlastRainCells(Player player, (int X, int Y) aim,
        int count, double radiusScale, ushort sequence, uint actor)
    {
        var random = new AnimationVariantSelector.NativeRandom([sequence, 1u, actor, 0, 0, 0, 0, 0]);
        var layout = player.Layout;
        var barriers = player.SightBarrier;
        for (int i = 0; i < count; ++i)
        {
            float r = random.Range(0, 17 * (float)radiusScale);
            float angle = random.Range(0, 6.28318f);
            var at = (X: aim.X + (int)(MathF.Sin(angle) * r), Y: aim.Y + (int)(MathF.Cos(angle) * r));
            if (at.X < 0 || at.X >= layout.GridW || at.Y < 0 || at.Y >= layout.GridH
                || layout.Sight is { } sight && ClientPathfinder.LineBelow(aim, at, sight, 1)
                || barriers.Count > 0 && ClientPathfinder.Line(aim, at).Any(barriers.Contains)) continue;
            yield return (at, i);
        }
    }
}
