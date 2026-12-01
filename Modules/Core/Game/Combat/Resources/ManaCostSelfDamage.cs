using GameServer.Core.World;

public static partial class Game
{
    internal static void ManaCostSelfHitLocked(Player player, uint paid, IReadOnlyDictionary<uint, int> stats)
    {
        int percent = stats.GetValueOrDefault(Stat.SelfLightningDamageOnSkillUsePctManaSpentOnCost);
        if (paid == 0 || percent <= 0) return;
        int damage = (int)Math.Clamp((long)paid * percent / 100, 0, int.MaxValue);
        ApplyImmediateSelfHitLocked(player, DamagePacket.Of(DamageType.Lightning, damage, damage),
            ProjectileWorldTime(player), "death from mana cost self-damage");
    }
}
