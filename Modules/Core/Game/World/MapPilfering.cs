using System.Text.Json;
using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    const string PilferingSaveKey = "map.pilfering";
    sealed record PilferingSnapshot(bool Settled, List<CharacterSaves.SavedItem> Cards);
    sealed class PilferingRun(PilferingSnapshot snapshot, MapMods map)
    {
        public PilferingSnapshot Snapshot = snapshot;
        public int CardCount = ActorScale.Saturate(snapshot.Cards.Sum(card => (long)card.StackSize));
        public readonly int DamagePerCard = map.Get(Stat.MapBossDamagePlusPctPerDivinationCard);
        public readonly int ToughnessPerCard = map.Get(Stat.MapBossTankinessPlusPctPerDivinationCard);
    }

    static readonly RuleTable<InstanceState, PilferingRun> PilferingRuns = new();
    static readonly RuleTable<SpawnedMonster, PilferingRun> PilferingBosses = new();

    static PilferingRun PilferingOf(InstanceState instance, MapMods map) =>
        PilferingRuns.GetValue(instance, area =>
            new(area.ContentState.TryGetValue(PilferingSaveKey, out var saved)
                ? JsonSerializer.Deserialize<PilferingSnapshot>(saved) ?? new(false, [])
                : new(false, []), map));

    static bool IsPilferingBoss(Player player, SpawnedMonster monster)
    {
        if (!monster.OriginallyHostile || monster.Rarity != MonsterRarity.Unique || monster.Variety is not { } variety) return false;
        var rows = CompletionBosses(player.Layout.Id);
        return rows.Length > 0 ? Array.IndexOf(rows, variety.Row) >= 0
            : AtlasKeystoneMechanics.IsMapBoss(player, monster);
    }

    internal static void BindPilferingBoss(Player player, SpawnedMonster monster)
    {
        if (MapModsOf(player) is { } map && map.Get(Stat.MapDivinationCardsSentToBoss) > 0
            && IsPilferingBoss(player, monster))
            PilferingBosses.Add(monster, PilferingOf(player.Instance, map));
    }

    internal static int PilferingBossToughness(SpawnedMonster monster) =>
        PilferingBosses.TryGetValue(monster, out var run)
            ? ActorScale.Saturate((long)Volatile.Read(ref run.CardCount) * run.ToughnessPerCard) : 0;

    static double PilferingBossDamageFactor(SpawnedMonster monster) =>
        PilferingBosses.TryGetValue(monster, out var run)
            ? Math.Max(0, 1 + Volatile.Read(ref run.CardCount) * (double)run.DamagePerCard / 100) : 1;

    internal static void TransferPilferingCards(Player player, List<ItemDrops.Drop> drops, SpawnedMonster? killed = null)
    {
        if (MapModsOf(player) is not { } map || map.Get(Stat.MapDivinationCardsSentToBoss) <= 0) return;

        var instance = player.Instance;
        var run = PilferingOf(instance, map);
        lock (run)
        {
            if (run.Snapshot.Settled) return;
            if (killed is not null && IsPilferingPayout(player, killed))
            {
                var catalog = ItemsFor(player);
                var prizes = new List<ItemDrops.Drop>();
                int copies = map.Get(Stat.MapBossDivinationCardsDuplicated) > 0 ? 2 : 1;
                foreach (var saved in run.Snapshot.Cards)
                {
                    if (catalog.ByHash(saved.Type) is not { Class: "DivinationCard" } type) continue;
                    var card = CharacterSaves.FromSaved(saved, catalog);
                    for (int i = 0; i < copies; i++) prizes.Add(new(card, type));
                }
                for (int i = drops.Count - 1; i >= 0; i--)
                    if (copies > 1 && drops[i].Type.Class == "DivinationCard") prizes.Add(drops[i]);
                drops.AddRange(prizes);
                run.Snapshot = new(true, []);
                Volatile.Write(ref run.CardCount, 0);
            }
            else
            {
                bool IsCard(ItemDrops.Drop drop) => drop.Type.Class == "DivinationCard";
                if (!BankPilferingCards(run, drops.Where(IsCard).Select(drop => drop.Item))) return;
                drops.RemoveAll(IsCard);
            }
            instance.ContentState[PilferingSaveKey] = JsonSerializer.Serialize(run.Snapshot);
        }
    }

    internal static void TransferPilferingCards(Player player, List<Item> items)
    {
        if (MapModsOf(player) is not { } map || map.Get(Stat.MapDivinationCardsSentToBoss) <= 0) return;

        var instance = player.Instance;
        var run = PilferingOf(instance, map);
        var catalog = ItemsFor(player);
        bool IsCard(Item item) => catalog.ByHash(item.TypeHash) is { Class: "DivinationCard" };
        lock (run)
        {
            if (run.Snapshot.Settled || !BankPilferingCards(run, items.Where(IsCard))) return;
            items.RemoveAll(IsCard);
            instance.ContentState[PilferingSaveKey] = JsonSerializer.Serialize(run.Snapshot);
        }
    }

    static bool BankPilferingCards(PilferingRun run, IEnumerable<Item> cards)
    {
        var saved = cards.Select(card => CharacterSaves.ToSaved(card)).ToArray();
        if (saved.Length == 0) return false;
        run.Snapshot.Cards.AddRange(saved);
        Volatile.Write(ref run.CardCount, ActorScale.Saturate(run.CardCount + saved.Sum(card => (long)card.StackSize)));
        return true;
    }

    static bool IsPilferingPayout(Player player, SpawnedMonster monster) =>
        IsPilferingBoss(player, monster) && AtlasKeystoneMechanics.IsMapBoss(player, ModMonster(monster, default));
}
