using System.Globalization;
using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;
using static Program;

namespace GameServer.Modules.Atlas;

/// <summary>
/// The Rose Petals of Memory Influenced (Originator) maps: a monster killed in one with <c>drop_zana_influence_petals_on_death</c>
/// gives its killer petals, shown as the counted buff <c>zana_rose_petal_buff</c>. Its one stat,
/// <c>found_items_zana_influence_equipment_item_chance_+%_final_divide_by_5</c>, makes each five petals 1% more chance of
/// Memory Strands on found equipment (<see cref="OriginatorStrandDrops.ChancePct"/>). Death takes them; another area does not
/// (poewiki, "Memory influenced map"), so the count is saved with the character when it leaves one.
/// ESTIMATED: the petals of a kill, one for each Power of the monster (1 normal, 2 magic, 10 rare, 20 unique); retail publishes no
/// number. A summoned monster that gives no items gives none. The Memory Altar lines that consume petals are
/// <see cref="MemoryAltarPetals"/>; the ground clusters are <see cref="OriginatorPetalClusters"/>.
/// </summary>
internal static class OriginatorPetals
{
    const string SavedKey = "atlas.rosePetals";
    const int PetalsPerPercent = 5;
    const int DefaultLimit = 10_000;

    sealed class Held
    {
        public int Count;
        public int Saved;
        public volatile bool Left;
    }

    static readonly ConditionalWeakTable<Player, Held> Holders = new();

    static ushort BuffRow => BuffRows.Find("zana_rose_petal_buff");
    internal static int Limit => BuffRows.Of(BuffRow)?.Limit is > 0 and var limit
        ? Math.Min(limit, short.MaxValue) : DefaultLimit;

    static Held HeldFor(Player player) => Holders.GetValue(player, LoadHeld);

    static Held LoadHeld(Player player)
    {
        if (!int.TryParse(WorldOf(PlayerOf(player)).CharacterData.Get(SavedKey),
                NumberStyles.None, CultureInfo.InvariantCulture, out int saved) || saved <= 0)
            return new();
        return new() { Saved = saved, Count = Math.Min(Limit, saved) };
    }

    internal static int Of(Player player) => Volatile.Read(ref HeldFor(player).Count);

    /// <summary>The factor the player's petals put on a chance of Memory Strands.</summary>
    internal static double MoreChance(Player player) => 1 + Of(player) / (100.0 * PetalsPerPercent);

    /// <summary>The petals one kill is worth on average: the Memory Altar's quantity and a repeated memory's smaller gain applied.</summary>
    internal static double Expected(MapMods mods, MonsterRarity rarity) =>
        (double)mods.Get(Stat.DropZanaInfluencePetalsOnDeath) * global::Game.WarcryPower(rarity)
        * Math.Max(0, 100L + mods.Get(Stat.MapMonsterRosePetalQuantityPlusPct)) / 100
        * Math.Max(0, 100L + mods.Get(Stat.MapZanaInfluencePetalGainPlusPctFinal)) / 100;

    internal static void OnKill(KillContext kill)
    {
        var player = kill.Player;
        if (!kill.Monster.Hostile || global::Game.MonsterGivesNoRewards(kill.Monster)
            || player.PlayerLife == 0 || player.Closed || player.LeavingArea
            || global::Game.MapModsOf(player) is not { } mods) return;
        double expected = Expected(mods, kill.Monster.Rarity);
        if (expected <= 0) return;
        int limit = Limit;
        int gained = expected >= limit ? limit : (int)expected;
        if (gained < limit && global::Game.AreaRng(player).NextDouble() < expected - gained) gained++;
        if (gained <= 0) return;
        if (kill.Monster.Effects[Stat.DropZanaInfluencePetalsOnDeath] > 0 && MemoryPetals.Drop(kill, gained)) return;
        Collect(player, gained);
    }

    internal static void Collect(Player player, int gained)
    {
        int limit = Limit;
        var held = HeldFor(player);
        if (held.Left) return;
        int before, after;
        do
        {
            before = Volatile.Read(ref held.Count);
            after = (int)Math.Min(limit, (long)before + gained);
        }
        while (Interlocked.CompareExchange(ref held.Count, after, before) != before);
        if (after != before) Show(player, held);
    }

    /// <summary>Takes petals from the player for an effect: all of them, or none when it carries fewer.</summary>
    internal static bool TrySpend(Player player, int petals)
    {
        var held = HeldFor(player);
        if (petals <= 0 || held.Left) return false;
        int before;
        do
        {
            before = Volatile.Read(ref held.Count);
            if (before < petals) return false;
        }
        while (Interlocked.CompareExchange(ref held.Count, before - petals, before) != before);
        Show(player, held);
        return true;
    }

    static void Show(Player player, Held held)
    {
        ushort row = BuffRow;
        if (row == 0) return;
        int count = Volatile.Read(ref held.Count);
        if (count > 0) player.Area.Buffs.Set(player.Id, new(row, player.Id, Stacks: (ushort)count));
        else player.Area.Buffs.Clear(player.Id, row, player.Id);
    }

    internal static Task OnEntered(Player player)
    {
        var held = HeldFor(player);
        if (Volatile.Read(ref held.Count) > 0) Show(player, held);
        return Task.CompletedTask;
    }

    // An area left is followed by the old connection's end: only a count that changed since is written, so that the second call
    // cannot undo what the next area has saved.
    internal static Task OnLeaving(Player player, string why)
    {
        if (Holders.TryGetValue(player, out var held))
        {
            held.Left = true;
            Save(player, held);
        }
        return Task.CompletedTask;
    }

    internal static Task OnDeath(PlayerDiedContext death)
    {
        var held = HeldFor(death.Player);
        Volatile.Write(ref held.Count, 0);
        Show(death.Player, held);
        Save(death.Player, held);
        return Task.CompletedTask;
    }

    static void Save(Player player, Held held)
    {
        lock (held)
        {
            int count = Volatile.Read(ref held.Count);
            if (held.Saved == count) return;
            var data = WorldOf(PlayerOf(player)).CharacterData;
            if (count > 0) data.Change(SavedKey, _ => count.ToString(CultureInfo.InvariantCulture));
            else data.Remove(SavedKey);
            held.Saved = count;
        }
    }
}
