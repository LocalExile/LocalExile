using GameServer.Core.World;

public static partial class Game
{
    static GemSupports.Applied? KitavaCostSupport(SupportedGem gem) =>
        IsKitavaSpell(gem) ? gem.Supports.FirstOrDefault(s => s.Effect.Id is "SupportCastOnManaSpent" or "SupportCastOnLifeSpent") : null;

    static bool IsKitavaSpell(SupportedGem gem) => gem.Stats.GetValueOrDefault(Stat.SupportCastOnManaSpent) > 0
        || gem.Stats.GetValueOrDefault(Stat.SupportCastOnLifeSpent) > 0;

    static void QueueKitavaCostTrigger(Player player, SupportedGem paying, uint mana, int life,
        IReadOnlyDictionary<uint, int> playerStats)
    {
        int ManaChance(IReadOnlyDictionary<uint, int> stats) =>
            stats.GetValueOrDefault(Stat.CastSocketedSpellsOnXManaSpent) is > 0 and var threshold && mana >= threshold
                ? stats.GetValueOrDefault(Stat.CastSocketedSpellsOnManaSpentPctChance) : 0;
        int LifeChance(IReadOnlyDictionary<uint, int> stats) =>
            stats.GetValueOrDefault(Stat.CastSocketedSpellsOnXLifeSpent) is > 0 and var threshold && life >= threshold
                ? stats.GetValueOrDefault(Stat.CastSocketedSpellsOnLifeSpentPctChance) : 0;
        if ((mana == 0 || ManaChance(playerStats) <= 0) && (life <= 0 || LifeChance(playerStats) <= 0)) return;
        if (!CurrentGameWork || player.Closed || player.Paused || player.LeavingArea || player.PendingTransfer is not null
            || player.PlayerLife == 0 || InTown(player)
            || ItemsOf(player).Items(PlayerInventories.Helmet).FirstOrDefault() is not { } helmet
            || IsInactive(player, helmet.Id)) return;

        // A skill triggered by a different mechanism can drive the helmet. The helmet's own batch cannot re-enter it.
        if (paying.Host == helmet.Id && IsKitavaSpell(paying)) return;
        var mods = PlainItemSum(helmet.Item, ItemsFor(player).Mods);
        int manaChance = ManaChance(mods);
        int lifeChance = LifeChance(mods);
        var rng = AreaRng(player);
        SocketedItemTriggerSpell[] manaSpells = manaChance > 0 && RandomRolls.Chance(manaChance, 100, rng)
            ? CaptureStoredItemSpells(player, helmet.Id, s => SupportHas(s, Stat.SupportCastOnManaSpent)) : [];
        SocketedItemTriggerSpell[] lifeSpells = lifeChance > 0 && RandomRolls.Chance(lifeChance, 100, rng)
            ? CaptureStoredItemSpells(player, helmet.Id, s => SupportHas(s, Stat.SupportCastOnLifeSpent)) : [];
        if (manaSpells.Length == 0 && lifeSpells.Length == 0) return;

        int epoch = player.ProjectileEpoch;
        var lifetime = CombatLifetime;
        // Complete the original admission before another spell spends resources or modifies its action state.
        player.Area.Defer(_ =>
        {
            if (!CurrentGameWork || !ReferenceEquals(lifetime, CombatLifetime) || !player.ProjectileActive(epoch)
                || player.PlayerLife == 0 || player.Paused || player.PendingTransfer is not null) return;
            var session = ProjectilesFor(player);
            if (!session.Active) return;
            double now = ProjectileWorldTime(player);
            var origin = player.Walk.Position(now);
            var target = PlacedSpellTarget(player, origin, 60, now);
            var aim = target.Value?.Walk.Position(now) ?? PlacedProjectileAim(origin, origin, [], rng);
            HashSet<int> released = [];
            void Cast(SocketedItemTriggerSpell[] spells)
            {
                foreach (var spell in spells)
                    if (!released.Contains(spell.Spell.Gem.Effect)
                        && TryReleaseStoredItemSpell(player, session, spell, aim, "Kitava's Thirst cost", target.Key))
                        released.Add(spell.Spell.Gem.Effect);
            }
            Cast(manaSpells);
            Cast(lifeSpells);
            if (released.Count != 0) session.Enqueue(() => SendNativeCooldownRefresh(player));
        });
    }
}
