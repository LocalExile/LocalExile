using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    const uint MaloneyBowAttackChance = Stat.ChanceToTriggerSocketedBowSkillOnBowAttackPct;
    const uint MaloneySpellCastChance = Stat.TriggerSocketedBowSkillsOnSpellCastWhileWieldingABowPct;

    static bool IsMaloneySupport(GemSupports.Applied support) => support.Effect.Id == "SupportTriggerBowSkillOnBowAttack";

    static GemSupports.Applied? MaloneySupport(SupportedGem gem) => gem.Supports.FirstOrDefault(IsMaloneySupport);

    static bool MaloneyAttackExecutable(Player player, SupportedGem gem)
    {
        if (MaloneySupport(gem) is null) return false;
        var skills = SkillsFor(player);
        return skills.IsAttack(gem.Effect) && skills.HasType(gem.Effect, "RangedAttack") && !skills.IsChannelled(gem.Effect)
            && PlacedKind(gem) is (false, false) && gem.Stats.GetValueOrDefault(Stat.IsTotem) == 0
            && gem.Supports.Count(s => s.Effect.Added.Contains(36)) == 1
            && skills.VaalBudget(gem.Effect, gem.Level) is null
            && (ArrowRain(skills.EffectId(gem.Effect)) || TriggerPayloadAvailable(player, gem));
    }

    static void QueueMaloneyBowAttack(Player player, (int X, int Y) aim) =>
        QueueMaloneyAttack(player, MaloneyBowAttackChance, aim);

    static void QueueMaloneySpellCast(Player player, ushort driver, (int X, int Y) aim) =>
        QueueMaloneyAttack(player, MaloneySpellCastChance, aim, driver);

    static void QueueMaloneyAttack(Player player, uint chanceStat, (int X, int Y) aim, ushort? spellDriver = null)
    {
        if (!CurrentGameWork || PlayerStat(player, chanceStat) <= 0
            || player.Closed || player.LeavingArea || player.PlayerLife == 0 || InTown(player)
            || ActiveMainHand(player)?.Type?.Class != "Bow"
            || spellDriver is ushort driver
                && (IsTotemSkill(player, driver) || PlacedKind(SupportedSkill(player, driver)) is not (false, false))
            || ItemsOf(player).Items(PlayerInventories.Offhand1).FirstOrDefault() is not { } quiver
            || IsInactive(player, quiver.Id)) return;
        int chance = PlainItemSum(quiver.Item, ItemsFor(player).Mods).GetValueOrDefault(chanceStat);
        if (chance <= 0 || !RandomRolls.Chance(chance, 100, AreaRng(player))) return;

        // The item's support applies to every socket, including gems outside a linked group.
        var attacks = CaptureStoredItemSkills(player, GemSkillEffects(player)
            .Select(s => new LinkedSpell(s.Id, SupportedSkill(player, s.Id)))
            .Where(s => s.Gem.Host == quiver.Id && MaloneyAttackExecutable(player, s.Gem)));
        if (attacks.Length == 0) return;

        int epoch = player.ProjectileEpoch;
        var lifetime = CombatLifetime;
        player.Area.Defer(_ =>
        {
            if (!CurrentGameWork || !ReferenceEquals(lifetime, CombatLifetime) || !player.ProjectileActive(epoch)
                || ActiveMainHand(player)?.Type?.Class != "Bow"
                || ItemsOf(player).Items(PlayerInventories.Offhand1).FirstOrDefault()?.Id != quiver.Id) return;
            ReleaseRotatingStoredItemSpell(player, ProjectilesFor(player), quiver.Id, attacks, "Maloney", aim);
        });
    }
}
