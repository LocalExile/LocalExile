public static partial class Game
{
    static int FinalChainCount(long chains, int more) =>
        (int)Math.Clamp(Math.Max(0, chains) * (100m + more) / 100m, 0, int.MaxValue);
}
