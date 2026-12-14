using GameServer.Core.Projectiles;

public static partial class Game
{
    /// <summary>Terrain attachment chance in percent for a player projectile row: base Projectiles.dat terrain
    /// stick chance (__col18: DefaultArrow 80, FuseArrow 100) reduced by
    /// terrain_arrow_attachment_chance_reduction_+% as base / (1 + reduction / 100), matching the client's arrow
    /// presentation (3.29.3c 0x141376850). Support stats reach this through SupportedGem.Stats (ApplySupportStats),
    /// so standard, awakened and item-granted support effects share the same lookup. Null for rows without stuck
    /// arrow art.</summary>
    internal static int? ArrowTerrainAttachmentChancePercent(Player player, string metadata, Func<uint, int> get) =>
        SkillsFor(player).ProjectileAttachment(metadata) is { } attachment
            ? ArrowTerrainAttachmentChancePercent(attachment.TerrainStickChance, get)
            : null;

    internal static int ArrowTerrainAttachmentChancePercent(int baseChance, Func<uint, int> get)
    {
        int reduction = Math.Max(0, get(Stat.TerrainArrowAttachmentChanceReductionPlusPct));
        int chance = reduction == 0 ? baseChance : (int)(baseChance / (1 + reduction / 100d));
        return Math.Clamp(chance, 0, 100);
    }

    /// <summary>Adds the shared terrain arrow attachment rule to a projectile presentation when its Projectiles.dat
    /// row has stuck arrow art. The stopped arrow stays for the ordinary arrow stuck duration when the roll succeeds;
    /// bounce art for a failed stick is not sent (the arrow is removed as before).</summary>
    internal static ProjectilePresentation WithArrowTerrainAttachment(ProjectilePresentation presentation,
        Player player, string metadata, Func<uint, int> get)
    {
        if (ArrowTerrainAttachmentChancePercent(player, metadata, get) is not int chance) return presentation;
        return presentation with
        {
            TerrainArrowAttachmentChancePercent = chance,
            ImpactLifetime = Math.Max(presentation.ImpactLifetime, ProjectileRuntime.Time(OrdinaryRangedAttack.ArrowStuckSeconds)),
        };
    }

    /// <summary>Rolls a percent chance for the visual terrain arrow attachment (separate from layout gameplay RNG,
    /// as the client's own arrow presentation roll is).</summary>
    internal static bool ArrowTerrainAttachmentRoll(int chance) =>
        chance >= 100 || chance > 0 && Random.Shared.Next(100) < chance;
}
