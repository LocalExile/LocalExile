public static partial class Game
{
    // The bow mastery ramp is zero through 35 distance and reaches its full increased chance at 70
    // (Path of Building ModParser.lua, the arrow critical chance DistanceRamp).
    internal sealed record ArrowDistanceCritical(int Maximum, int BlindedIncrease, GroundCritical GroundIncreases,
        Func<long, int> Chance)
    {
        public int On(Player player, uint target, double distance)
        {
            long extra = (long)Math.Round(Maximum * Math.Clamp((distance - 35) / 35, 0, 1), MidpointRounding.AwayFromZero);
            bool blinded = Blinded(player, target);
            extra += GroundCriticalOn(player, target, GroundIncreases, blinded) ?? (blinded ? BlindedIncrease : 0);
            if (player.Area.Monsters.GetValueOrDefault(target) is { } monster)
                extra += IcicleMineCriticalChance(monster, ProjectileWorldTime(player));
            return Math.Clamp(Chance(extra) + EnemyCriticalBaseBonus(player, target), 0, 10_000);
        }
    }

    static ArrowDistanceCritical CaptureArrowDistanceCritical(Player player, int maximum, int blinded, Func<long, int> chance) =>
        new(maximum, blinded, GroundCriticalWith(player, extra => ActorScale.Saturate(extra), blinded, poisoned: 0), chance);
}
