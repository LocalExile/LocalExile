public static partial class Game
{
    internal const int ExpeditionIceQuake = 11939, ExpeditionIceQuakeAftershock = 11940;

    internal static MonsterAttack BuildExpeditionIceQuake(Player player, MonsterCatalog.Variety variety, byte level, ushort skill)
    {
        // Both events share the same rig contact; the second geometry has its own radius and conversion.
        const int length = 2333, slamAt = 652, aftershockAt = 1727;
        var contact = new ContactPoint(-3.28449f, -47.5065f, 0);
        var slam = BossKits.AttackFor(player, variety, level, ExpeditionIceQuake, skill)
            with { Effect = ExpeditionIceQuake, AreaRadius = 10, AreaAtSelf = true, AreaHitsAllPlayers = true };
        var aftershock = BossKits.AttackFor(player, variety, level, ExpeditionIceQuakeAftershock, MonsterCombos.ChildSkillIdBase)
            with { Effect = ExpeditionIceQuakeAftershock, AreaRadius = 15, AreaAtSelf = true, AreaHitsAllPlayers = true };
        return slam with
        {
            Seconds = length / 1000d,
            Range = Math.Max(slam.Range, 14),
            StationaryAttack = true,
            ComboSteps =
            [
                new("contact", slamAt, slamAt / (double)length, ExpeditionIceQuake, slam, MonsterComboDispatch.ParentArea, contact),
                new("explosion", aftershockAt, aftershockAt / (double)length, ExpeditionIceQuakeAftershock, aftershock,
                    MonsterComboDispatch.TriggeredAction, contact),
            ],
        };
    }
}
