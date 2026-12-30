using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;
using static Program;

namespace GameServer.Modules.Atlas;

/// <summary>
/// The Rose Petals of Memory Influenced (Originator) maps: a monster killed in one with <c>drop_zana_influence_petals_on_death</c>
/// gives its killer petals, shown as the counted buff <c>zana_rose_petal_buff</c>. Its one stat,
/// <c>found_items_zana_influence_equipment_item_chance_+%_final_divide_by_5</c>, makes each five petals 1% more chance of
/// Memory Strands on found equipment (<see cref="OriginatorStrandDrops.ChancePct"/>). Petals belong only to the current
/// Memory-Influenced map instance: exiting to a Hideout, Town, or non-Memory map never displays or carries the buff, while
/// returning to the same Memory map instance retains that run's petals until death or a new instance.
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
    }

    static readonly ConditionalWeakTable<InstanceState, ConcurrentDictionary<string, Held>> InstanceHolders = new();

    static ushort BuffRow => BuffRows.Find("zana_rose_petal_buff");
    internal static int Limit => BuffRows.Of(BuffRow)?.Limit is > 0 and var limit
        ? Math.Min(limit, short.MaxValue) : DefaultLimit;

    static bool IsMemoryMap(Player player) =>
        player.Instance is not null
        && global::Game.MapModsOf(player) is { } mods
        && (mods.Get(Stat.MapZanaInfluence) > 0 || mods.Get(Stat.DropZanaInfluencePetalsOnDeath) > 0);

    static string CharacterKey(Player player) => PlayerOf(player).Character;

    static Held? HeldFor(Player player, bool create)
    {
        if (!IsMemoryMap(player) || player.Instance is not { } instance) return null;
        string key = CharacterKey(player);
        if (string.IsNullOrEmpty(key)) return null;
        if (create)
            return InstanceHolders.GetOrCreateValue(instance).GetOrAdd(key, static _ => new Held());
        return InstanceHolders.TryGetValue(instance, out var byChar) && byChar.TryGetValue(key, out var held)
            ? held : null;
    }

    internal static int Of(Player player) =>
        HeldFor(player, create: false) is { } held ? Volatile.Read(ref held.Count) : 0;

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
        if (gained <= 0 || player.Closed || player.LeavingArea) return;
        if (HeldFor(player, create: true) is not { } held) return;
        int limit = Limit;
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
        if (petals <= 0 || player.Closed || player.LeavingArea) return false;
        if (HeldFor(player, create: false) is not { } held) return false;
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

    static void ClearBuff(Player player)
    {
        ushort row = BuffRow;
        if (row != 0) player.Area.Buffs.Clear(player.Id, row, player.Id);
    }

    static void ClearLegacyCharacterData(Player player)
    {
        var data = WorldOf(PlayerOf(player)).CharacterData;
        if (data.Get(SavedKey) is not null) data.Remove(SavedKey);
    }

    internal static Task OnEntered(Player player)
    {
        if (!IsMemoryMap(player))
        {
            // Clean up any legacy character-persisted Rose Petals count and ensure the buff is never shown outside a Memory map.
            ClearLegacyCharacterData(player);
            ClearBuff(player);
            return Task.CompletedTask;
        }
        if (HeldFor(player, create: false) is { } held && Volatile.Read(ref held.Count) > 0)
            Show(player, held);
        else
            ClearBuff(player);
        return Task.CompletedTask;
    }

    internal static Task OnLeaving(Player player, string why)
    {
        // Petals stay scoped to the Memory map instance in InstanceHolders (cleared when the instance closes);
        // ensure no buff lingers on leaving and never write petals into CharacterData.
        ClearBuff(player);
        return Task.CompletedTask;
    }

    internal static Task OnDeath(PlayerDiedContext death)
    {
        var player = death.Player;
        if (HeldFor(player, create: false) is { } held)
            Volatile.Write(ref held.Count, 0);
        ClearBuff(player);
        return Task.CompletedTask;
    }

    /// <summary>Clears <c>zana_rose_petal_buff</c> from live players in tracked instances and drops holder state on unload.</summary>
    internal static IDisposable CleanupOnUnload() => new PetalCleanup();

    sealed class PetalCleanup : IDisposable
    {
        public void Dispose()
        {
            ushort row = BuffRow;
            foreach (var (instance, byChar) in InstanceHolders.ToArray())
            {
                if (row != 0)
                {
                    foreach (var player in instance.InGamePlayers())
                        player.Area.Buffs.Clear(player.Id, row, player.Id);
                }
                byChar.Clear();
            }
            InstanceHolders.Clear();
        }
    }
}
