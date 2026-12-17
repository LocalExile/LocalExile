using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    sealed record FaminebindSource(GameArea Area, object? Owner, Item Item, int PerMinute);

    static readonly RuleTable<Player, FaminebindSource> FaminebindSources = new();

    static void ReconcileFaminebind(Player player)
    {
        var belt = ItemsOf(player).Items(PlayerInventories.Belt).FirstOrDefault();
        int perMinute = CurrentGameRules && !player.Closed && !player.LeavingArea && !InTown(player)
            && belt is { Item.Rarity: ItemRarity.Unique } worn && !IsInactive(player, worn.Id)
            ? ItemModStats.LocalValue(worn.Item, ItemsFor(player).Mods, Stat.LocalDisplayAuraBaseChaosDamageToDealPerMinute)
            : 0;
        if (perMinute <= 0 || belt is null)
        {
            FaminebindSources.Remove(player);
            return;
        }

        if (FaminebindSources.TryGetValue(player, out var current) && ReferenceEquals(current.Area, player.Area)
            && ReferenceEquals(current.Owner, CombatLifetime) && ReferenceEquals(current.Item, belt.Item)
            && current.PerMinute == perMinute) return;

        var source = new FaminebindSource(player.Area, CombatLifetime, belt.Item, perMinute);
        FaminebindSources.AddOrUpdate(player, source);
        bool Running() => !player.Closed && !player.LeavingArea && ReferenceEquals(source.Area, player.Area)
            && ReferenceEquals(source.Owner, CombatLifetime)
            && FaminebindSources.TryGetValue(player, out var currentSource) && ReferenceEquals(source, currentSource);
        bool Active() => player.PlayerLife > 0 && !InGracePeriod(player);
        // The flat belt modifier has no display buff. Use the same nearby radius as the native chaos degen templates.
        StartDamageAura(player, new DamageAura
        {
            Name = "Faminebind",
            Radius = () => 30,
            BuffRow = 0,
            ShowBuff = false,
            Skill = 0,
            Marks = [],
            IndependentCarry = [],
            Running = Running,
            SourceCurrent = () => Running() && Active(),
            Active = Active,
            Sees = (origin, target) => MeleeArcSight(player, origin, target),
            Damage = seconds =>
            {
                var stats = CharacterPlayerStats(player);
                double perSecond = DamageStats.ProhibitedOverTime(DamageType.Chaos, stats.GetValueOrDefault)
                    || stats.GetValueOrDefault(Stat.DealNoDamageYourself) != 0
                    ? 0 : source.PerMinute / 60d;
                return (new DamageOverTime(DamageType.Chaos, perSecond, seconds), stats, default);
            },
        });
    }
}
