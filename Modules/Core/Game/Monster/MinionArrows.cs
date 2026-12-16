// Spinehail: "Bow Attacks Sacrifice a random Damageable Minion to fire # additional Arrows". Every bow attack of the player does,
// a triggered one too; a totem, a trap, a mine and a Mirage Archer do not.
public static partial class Game
{
    static IEnumerable<GolemState.Golem> DamageableMinions(Player player, double now) => UtilityFighters(player).Where(g =>
        GolemCurrent(player, g) && !g.Monster.WorldHidden && !g.Monster.Invulnerable && !GolemCannotBeDamaged(g)
        && !MinionRecentlySummonedImmune(g, now));

    /// <summary>The additional arrows a minion's sacrifice gives the player's next bow attack; 0 without a minion to sacrifice.</summary>
    static int MinionArrows(Player player, IReadOnlyDictionary<uint, int> stats) =>
        stats.GetValueOrDefault(Stat.SacrificeMinionToFireXAdditionalArrows) is > 0 and var arrows
            && WeaponProfileFor(player, activeSet: true).Bow && DamageableMinions(player, AreaTime(player)).Any() ? arrows : 0;

    /// <summary>The same for one skill: 0 for another attack and for a spell.</summary>
    static int MinionArrowsFor(Player player, int effect) =>
        SkillsFor(player).IsAttack(effect) ? MinionArrows(player, CharacterPlayerStats(player)) : 0;

    /// <summary>Sacrifices the minion for <paramref name="arrows"/> additional arrows of the bow attack released now. Without a
    /// minion there are none.</summary>
    static int TakeMinionArrows(Player player, int arrows)
    {
        double now = ProjectileWorldTime(player);
        if (arrows == 0 || DamageableMinions(player, now).ToArray() is not { Length: > 0 } minions) return 0;
        GolemDieLocked(player, minions[AreaRng(player).Next(minions.Length)], now, ownerConsumed: true);
        return arrows;
    }
}
