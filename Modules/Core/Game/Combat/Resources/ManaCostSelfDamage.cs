using GameServer.Core.World;

public static partial class Game
{
    // Commit the payment's effects before a self-hit can synchronously trigger another paid spell.
    static bool SettleSkillPaymentLocked(Player player, int effect, uint manaPaid, long totalPaid,
        IReadOnlyDictionary<uint, int> stats)
    {
        if (player.PlayerLife == 0) return false;
        TawhanukuOnPaidSpellLocked(player, effect, totalPaid, stats);
        if (manaPaid == 0) return true;

        ManaCostSelfHitLocked(player, manaPaid, stats);
        if (player.PlayerLife == 0) return false;
        int percent = stats.GetValueOrDefault(Stat.SelfPhysicalDamageOnSkillUsePctManaCost);
        if (percent > 0)
        {
            int damage = (int)Math.Min(int.MaxValue, (long)manaPaid * percent / 100);
            if (damage > 0)
                ApplyImmediateSelfHitLocked(player, DamagePacket.Of(DamageType.Physical, damage, damage),
                    AreaTime(player), "death from Scold's Bridle self-damage");
        }
        return player.PlayerLife > 0;
    }

    internal static void ManaCostSelfHitLocked(Player player, uint paid, IReadOnlyDictionary<uint, int> stats)
    {
        int percent = stats.GetValueOrDefault(Stat.SelfLightningDamageOnSkillUsePctManaSpentOnCost);
        if (paid == 0 || percent <= 0) return;
        int damage = (int)Math.Clamp((long)paid * percent / 100, 0, int.MaxValue);
        ApplyImmediateSelfHitLocked(player, DamagePacket.Of(DamageType.Lightning, damage, damage),
            ProjectileWorldTime(player), "death from mana cost self-damage");
    }
}
