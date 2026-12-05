public static partial class Game
{
    sealed record CelestialAttack(Player Owner, ushort Skill, int Cold);
    static readonly AsyncLocal<CelestialAttack?> CelestialAttackInUse = new();

    sealed class CelestialAttackScope : IDisposable
    {
        readonly CelestialAttack? previous = CelestialAttackInUse.Value;

        public CelestialAttackScope(CelestialAttack attack) => CelestialAttackInUse.Value = attack;
        public void Dispose() => CelestialAttackInUse.Value = previous;
    }

    static CelestialAttackScope? BeginCelestialAttack(Player player, ushort skill)
    {
        if (player.Ward.Maximum == 0 || StatSourceValues(player).GetValueOrDefault(Stat.KeystoneUhtredsFury) == 0)
            return null;
        using var mutation = ProjectileMutation(player, advance: false);
        if (player.PlayerLife == 0) return null;

        double now = ProjectileWorldTime(player);
        AdvanceWardLocked(player, now);
        uint ward = player.Ward.Current;
        if (ward == 0) return null;
        var stats = CharacterPlayerStats(player);
        if (!player.Ward.TryBreak(now, stats.GetValueOrDefault)) return null;

        OnPlayerWardBrokenLocked(player, ward, now, stats);
        return new(new(player, skill, (int)(ward / 4)));
    }

    static int CelestialAttackCold(Player player, ushort skill) =>
        CelestialAttackInUse.Value is { } attack && ReferenceEquals(attack.Owner, player) && attack.Skill == skill ? attack.Cold : 0;

    static void AddCelestialAttackCold(Dictionary<uint, int> stats, int value)
    {
        stats[Stat.AttackMinimumAddedColdDamage] = ActorScale.Saturate((long)stats.GetValueOrDefault(Stat.AttackMinimumAddedColdDamage) + value);
        stats[Stat.AttackMaximumAddedColdDamage] = ActorScale.Saturate((long)stats.GetValueOrDefault(Stat.AttackMaximumAddedColdDamage) + value);
    }

    static Action WrapCelestialAttackScheduled(Action command) =>
        CelestialAttackInUse.Value is not { } attack ? command : () =>
        {
            using var scope = new CelestialAttackScope(attack);
            command();
        };

    static Func<Task> WrapCelestialAttackIntent(Func<Task> command) =>
        CelestialAttackInUse.Value is not { } attack ? command : () =>
        {
            using var scope = new CelestialAttackScope(attack);
            return command();
        };
}
