using System.Runtime.CompilerServices;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Modules.Incursion;

/// <summary>Infestation eggs are untargetable breakable chests. Each cluster is rolled once for the
/// instance. Only present the plants near a visitor, even when a high tier calls for 200 clusters.</summary>
static class TemplePlants
{
    sealed record Kind(QuestObjectTypes.Info Chest, int Weight, bool Parasite);
    sealed record Cluster(int Min, int Max, int Radius, List<Kind> Kinds);
    sealed class Egg(Kind kind, (int X, int Y) at)
    {
        public readonly Kind Kind = kind;
        public readonly (int X, int Y) At = at;
        public uint Id;
        public bool Open;
    }

    const int Cell = 96;
    static readonly Dictionary<uint, Cluster> Clusters = [];
    static readonly ConditionalWeakTable<InstanceState, Field> Fields = new();

    public static void Load()
    {
        Clusters.Clear();
        var chests = ClientTables.TableOrEmpty("Chests");
        var clusters = ClientTables.TableOrEmpty("ChestClusters");
        // The legacy explosive-egg stat predates SpawnAdditionalChestsOrClusters. Its green
        // variant has the same caustic daemon as the two explicitly linked Incursion clusters.
        foreach (var row in clusters)
            if (row.Text("Id") == "InfestationEggsGreen") Read(Stat.MapAreaContainsXAdditionalClustersOfExplosiveEggs, row);
        foreach (var row in ClientTables.TableOrEmpty("SpawnAdditionalChestsOrClusters"))
            if (row.IntOrNull("StatsKey") is int stat && (uint)stat + 1 is Stat.MapIncursionSpawnLargeCausticPlants
                or Stat.MapIncursionSpawnParasiticCausticPlants && row.IntOrNull("ChestClustersKey") is int key
                && clusters.Row(key) is { } cluster) Read((uint)stat + 1, cluster);

        void Read(uint stat, ClientRow row)
        {
            List<Kind> entries = [];
            foreach (var (key, weight) in row.Ints("ChestsKeys").Zip(row.Ints("__col2")))
            {
                if (weight <= 0 || chests.Row(key) is not { } chest || !chest.Ints("ModsKeys").Contains(8068)
                    || chest.Text("Id") is not { } type || chest.Text("InheritsFrom") is not { } parent
                    || QuestObjectTypes.Find(parent) is not { } info || !QuestObject.CanSerialize(info.Components)
                    || chest.Texts("AOFiles").FirstOrDefault() is not { } model) continue;
                entries.Add(new(info with { Type = type, Model = model }, weight, chest.Ints("ModsKeys").Contains(13665)));
            }
            if (entries.Count != 0) Clusters[stat] = new(row.Int("__col3"), row.Int("__col4"), row.Int("__col5"), entries);
        }
    }

    public static Func<Player, double, Task>? ForArea(Player player)
    {
        if (!TempleRun.IsTemple(player) || MapRunOf(player) is not { } run) return null;
        foreach (var (key, cluster) in Clusters)
        {
            if (run.Mods.Get(key) is not (> 0 and var count)) continue;
            var field = Fields.GetValue(player.Instance, _ => new(player, cluster, Math.Min(count, 200), (byte)run.Area.Level));
            CampaignChests.RegisterBreakables(player.Instance);
            double next = 0;
            return (p, _) =>
            {
                if (p.Paused || p.Closed || p.LeavingArea || p.PlayerLife == 0 || AreaTime(p) < next) return Task.CompletedTask;
                next = AreaTime(p) + .1;
                return field.Visit(p, p.Walk.Position(AreaTime(p)), 5, present: true);
            };
        }
        return null;
    }

    public static Task Hit(Player player, (int X, int Y) at, int radius) =>
        player.Instance is { } instance && Fields.TryGetValue(instance, out var field)
            ? field.Visit(player, at, radius, present: false) : Task.CompletedTask;

    sealed class Field
    {
        readonly Dictionary<(int X, int Y), List<Egg>> cells = [];
        readonly SemaphoreSlim gate = new(1);
        readonly byte level;

        public Field(Player player, Cluster cluster, int count, byte level)
        {
            this.level = level;
            var rng = new Random(unchecked((int)player.Seed ^ 0x504c414e));
            var used = new HashSet<(int, int)>();
            int total = cluster.Kinds.Sum(k => k.Weight);
            foreach (var (x, y) in MapStrongboxes.Positions(player.Layout, player.Seed ^ 0x504c414e, count, preferAmbushPoints: false))
            {
                int number = rng.Next(cluster.Min, cluster.Max + 1);
                for (int i = 0; i < number; i++)
                    for (int attempt = 0; attempt < 8; attempt++)
                    {
                        double angle = Math.Tau * rng.NextDouble(), distance = cluster.Radius * Math.Sqrt(rng.NextDouble());
                        int px = x + (int)Math.Round(distance * Math.Cos(angle)), py = y + (int)Math.Round(distance * Math.Sin(angle));
                        if (!player.Layout.WalkableFor(px, py, 1) || !used.Add((px, py))) continue;
                        int roll = rng.Next(total);
                        var kind = cluster.Kinds.First(k => (roll -= k.Weight) < 0);
                        var key = (px / Cell, py / Cell);
                        if (!cells.TryGetValue(key, out var bucket)) cells[key] = bucket = [];
                        bucket.Add(new(kind, (px, py)));
                        break;
                    }
            }
        }

        public async Task Visit(Player player, (int X, int Y) at, int radius, bool present)
        {
            if (!gate.Wait(0)) return;
            try
            {
                int size = present ? Cell : Math.Clamp(radius, 0, 2 * Cell);
                for (int x = (at.X - size) / Cell; x <= (at.X + size) / Cell; x++)
                    for (int y = (at.Y - size) / Cell; y <= (at.Y + size) / Cell; y++)
                    {
                        if (!cells.TryGetValue((x, y), out var bucket)) continue;
                        foreach (var egg in bucket)
                        {
                            if (egg.Open) continue;
                            if (player.Closed || player.LeavingArea) return;
                            long dx = at.X - egg.At.X, dy = at.Y - egg.At.Y, squared = dx * dx + dy * dy;
                            if (squared > size * size) continue;
                            if (egg.Id == 0 && present) await Show(player, egg);
                            if (egg.Id == 0 || squared > (long)radius * radius || egg.Open
                                || player.Layout.Sight is { } sight && ClientPathfinder.LineBelow(egg.At, at, sight, 1)) continue;
                            egg.Open = true;
                            if (!player.Instance.OpenChest(egg.At.X, egg.At.Y)) continue;
                            await ChestAnimations.Open(player, egg.Id);
                            await Burst(player, egg, level);
                        }
                    }
            }
            finally { gate.Release(); }
        }
    }

    static async Task Show(Player player, Egg egg)
    {
        var (x, y) = egg.At;
        if (player.Instance.ChestOpened(x, y)) { egg.Open = true; return; }
        string key = $"Incursion.plant.{x}.{y}";
        if (uint.TryParse(player.Instance.ContentState.GetValueOrDefault(key), out uint saved) && player.Area.Objects.Has(saved))
        { egg.Id = saved; return; }
        uint id = player.TakeObjectId();
        var info = egg.Kind.Chest;
        var obj = new QuestObject(x, y, info.Components, Model: info.Model, TransitionState: 1);
        if (!await SendWorldCreate(player, id, () => InstanceEntities.CreateObject(id,
            InstanceEntities.ObjectTypeHash(info.Type), obj.Blob()), null, wake: true, awaitBirth: false)) return;
        player.Instance.ContentState[key] = id.ToString();
        egg.Id = id;
    }

    // ChestEggCausticGreen (mod 8068) uses daemon 3377. The parasitic chest also has mod 13665
    // whose daemon 5456 summons six copies of 5455, each releasing one ParasiteAtlasBarrel.
    static async Task Burst(Player player, Egg egg, byte level)
    {
        var stats = GolemData.Skill(Skills, 5688, level).Stats;
        if (GroundKindOf("CausticCloud", stats.GetValueOrDefault(Stat.GroundCausticArtVariation)) is { } ground)
        {
            double radius = ground.ArtCells * (1 + stats.GetValueOrDefault(Stat.ActiveSkillAreaOfEffectRadiusPlusPctFinal) / 100d);
            var damage = new Dictionary<uint, int> { [Stat.BaseChaosDamageTakenPerMinute] = stats.GetValueOrDefault(Stat.BaseChaosDamageToDealPerMinute) };
            await PlaceHostileGround(player, egg.Id, ground, damage, egg.At, radius, stats.GetValueOrDefault(Stat.BaseSkillEffectDuration) / 1000d);
        }
        if (!egg.Kind.Parasite || Monsters.Find("Metadata/Monsters/Parasite/ParasiteAtlasBarrel") is not { Supported: true } variety) return;
        var summons = GolemData.Skill(Skills, 6310, level).Stats;
        int count = summons.GetValueOrDefault(Stat.NumberOfMonstersToSummon);
        await ChestAnimations.DropAfterOpen(player, summons.GetValueOrDefault(Stat.BaseSpellCastTimeMs) / 1000d, async viewer =>
        {
            for (int i = 0; i < count; i++)
            {
                double angle = i * Math.Tau / count;
                var at = viewer.Layout.Near((egg.At.X + (int)Math.Round(3 * Math.Cos(angle)), egg.At.Y + (int)Math.Round(3 * Math.Sin(angle))));
                await SpawnMonster(viewer, variety, level, MonsterRarity.Normal, at.X, at.Y);
            }
        });
    }
}
