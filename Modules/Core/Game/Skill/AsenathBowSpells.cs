using GameServer.Core.World;

public static partial class Game
{
    const uint AsenathChance = Stat.ChanceToTriggerSocketedSpellOnBowAttackPct;

    static bool IsAsenathSupport(GemSupports.Applied support) => support.Effect.Id == "SupportTriggerSpellOnBowAttack";

    static GemSupports.Applied? AsenathSupport(SupportedGem gem) => gem.Supports.FirstOrDefault(IsAsenathSupport);

    static void QueueAsenathBowSpell(Player player, (int X, int Y) aim, ushort? attackSkill = null)
    {
        if (PlayerStatValues(player).GetValueOrDefault(AsenathChance) <= 0 || !CurrentGameWork
            || player.Closed || player.LeavingArea || player.PlayerLife == 0 || InTown(player)
            || ActiveMainHand(player)?.Type?.Class != "Bow"
            || attackSkill is ushort skill && PlacedKind(SupportedSkill(player, skill)) is not (false, false)
            || ItemsOf(player).Items(PlayerInventories.Helmet).FirstOrDefault() is not { } helmet
            || IsInactive(player, helmet.Id)) return;
        int chance = PlainItemSum(helmet.Item, ItemsFor(player).Mods).GetValueOrDefault(AsenathChance);
        if (chance <= 0 || !RandomRolls.Chance(chance, 100, AreaRng(player))) return;
        var spells = CaptureStoredItemSpells(player, helmet.Id, IsAsenathSupport);
        if (spells.Length == 0) return;

        int epoch = player.ProjectileEpoch;
        var lifetime = CombatLifetime;
        // Costs and the original attack are admitted before a triggered spell can change the actor's state.
        player.Area.Defer(_ =>
        {
            if (!CurrentGameWork || !ReferenceEquals(lifetime, CombatLifetime) || !player.ProjectileActive(epoch)) return;
            ReleaseRotatingStoredItemSpell(player, ProjectilesFor(player), helmet.Id, spells, "Asenath", aim);
        });
    }
}
