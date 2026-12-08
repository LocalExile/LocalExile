using GameServer.Core.Protocol.Instance;
using GameServer.Modding;
using static Game;

/// <summary>The rarity-only decaying modifier from Horned Scarab of Glittering.</summary>
public static class MapGlittering
{
    public const string Content = "Glittering";
    public const ushort BuffRow = 2450;
    const int Cap = 400, DecayPerSecond = 10;

    sealed class Bonus
    {
        public readonly object Gate = new();
        public double Value;
        public double Updated;
    }

    sealed record KillBonus(InstanceState Instance, double? Death, int Rarity);
    static readonly Store<InstanceState, Bonus> Areas = new();
    static readonly RuleTable<SpawnedMonster, KillBonus> KillBonuses = new();

    static bool Enabled(MapMods? mods) => mods?.Get(Stat.MapPlayersHaveDecayQuantRarityBuff) > 0;
    static double Now(Player player) => player.Area.Driven ? player.Area.Time : AreaTime(player.Instance.World.Runner ?? player);
    static double Current(Bonus bonus, double now) => Math.Max(0, bonus.Value - Math.Max(0, now - bonus.Updated) * DecayPerSecond);

    public static void Opening(MapOpening request)
    {
        if (!request.Campaign && Enabled(request.Opening?.Mods)) request.HandledContent.Add(Content);
    }

    public static void Kill(KillContext kill)
    {
        var player = kill.Player;
        var monster = kill.Monster;
        if (!Enabled(MapModsOf(player)) || !monster.Hostile || !monster.Dead || MonsterGivesNoItems(monster)) return;
        var instance = player.Instance;
        var bonus = Areas.GetValue(instance, static _ => new());
        double now = Now(player);
        lock (bonus.Gate)
        {
            double? death = monster.LastLifeEndedAt;
            if (KillBonuses.TryGetValue(monster, out var prior) && ReferenceEquals(prior.Instance, instance)
                && prior.Death == death) return;
            int gain = monster.Rarity switch
            {
                MonsterRarity.Normal => 10,
                MonsterRarity.Magic => 30,
                MonsterRarity.Rare => 50,
                MonsterRarity.Unique => 200,
                _ => 0,
            };
            double at = Math.Max(now, bonus.Updated);
            bonus.Value = Math.Min(Cap, Current(bonus, at) + gain);
            bonus.Updated = at;
            KillBonuses.AddOrUpdate(monster, new(instance, death, (int)bonus.Value));
        }
    }

    public static int Rarity(Player player, SpawnedMonster? killed = null)
    {
        if (player.Instance is not { } instance || !Areas.TryGetValue(instance, out var bonus)) return 0;
        lock (bonus.Gate)
        {
            if (killed is not null && KillBonuses.TryGetValue(killed, out var award) && ReferenceEquals(award.Instance, instance)
                && award.Death == killed.LastLifeEndedAt)
                return award.Rarity;
            return (int)Current(bonus, Now(player));
        }
    }

    static readonly Store<Player, Shown> Presentation = new();
    sealed class Shown { public int Value; }

    public static Func<Player, double, Task>? ForArea(Player player) => Enabled(MapModsOf(player)) ? Present : null;

    static Task Present(Player player, double _)
    {
        int value = Rarity(player);
        var shown = Presentation.GetValue(player, static _ => new());
        if (shown.Value == value) return Task.CompletedTask;
        // Publish changes in single-second decay steps, while the drop roll reads the actual elapsed time.
        if (value != 0 && value < shown.Value && shown.Value - value < DecayPerSecond) return Task.CompletedTask;
        shown.Value = value;
        if (value == 0) player.Area.Buffs.Clear(player.Id, BuffRow, player.Id);
        else player.Area.Buffs.Set(player.Id, new(BuffRow, player.Id, Values: [0, (uint)value]));
        return Task.CompletedTask;
    }

    public static void Leave(Player player)
    {
        if (Presentation.Remove(player)) player.Area.Buffs.Clear(player.Id, BuffRow, player.Id);
    }

    public static IDisposable CleanupOnUnload() => new Cleanup();
    sealed class Cleanup : IDisposable
    {
        public void Dispose()
        {
            foreach (var (player, _) in Presentation) Leave(player);
        }
    }
}
