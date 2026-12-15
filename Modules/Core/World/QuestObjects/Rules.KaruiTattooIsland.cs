using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Data.Terrain.Generation;

static partial class QuestobjectsRules
{
    // Act 6 The Karui Fortress (2_6_5): tattoo_1.arm / tattoo_2.arm places the "ancestral-standalone-tukohama-island"
    // marker in the island centre. MonsterPacks row 2971 has WorldAreasKeys = [0], so ordinary area population skips it.
    // Spawning the Jadecrafter pack on AreaGenerated and dropping one standard Tattoo on the Jadecrafter's death
    // (gated per character by QuestFlags row 3532 "TukohamaFortressTattooDrop") restores the campaign island encounter.
    const string KaruiTattooPackId = "ancestral-standalone-tukohama-island";
    const string KaruiTattooBossVariety = "Metadata/Monsters/LeagueAncestral/AncestralJadecasterStandaloneIsland";
    const string KaruiTattooQuestFlag = "TukohamaFortressTattooDrop";
    const string KaruiTattooSpawnedState = "act6.karuiTattooIslandSpawned";
    const string KaruiTattooDroppedState = "act6.karuiTattooIslandDropped";

    internal static async Task SpawnKaruiTattooIsland(Player player)
    {
        if (player.Layout.Id != Act6Areas.KaruiFortress
            || Environment.GetEnvironmentVariable("Game_MONSTERS") == "0"
            || player.Instance is not { } instance
            || player.Layout.Level is not { } level
            || !instance.SetState(KaruiTattooSpawnedState))
            return;

        (int X, int Y)? spot = null;
        foreach (var record in level.Records)
        {
            if (record.FeatureWorldArea >= 0) continue;
            foreach (var room in record.Rooms)
            {
                foreach (var pt in room.Room.Points)
                {
                    if (!pt.Name.Equals(KaruiTattooPackId, StringComparison.OrdinalIgnoreCase)) continue;
                    var (px, py, _) = AreaObjects.Place(room, pt.X, pt.Y, pt.Angle);
                    spot = (px, py);
                    break;
                }
                if (spot is not null) break;
            }
            if (spot is not null) break;
        }
        if (spot is not { } centre) return;

        var pack = Packs.Find(KaruiTattooPackId);
        var bossVariety = Monsters.Find(KaruiTattooBossVariety);
        if (bossVariety is not { Supported: true }) return;

        byte areaLevel = (byte)Math.Clamp(LabyrinthDay.AreaLevel(Act6Areas.KaruiFortress, player.Seed), 1, 100);
        var rng = AreaRng(player);
        var bossAt = player.Layout.Walkable is { } walk && walk(centre.X, centre.Y) ? centre : player.Layout.Near(centre);
        await SpawnMonster(player, bossVariety, areaLevel, MonsterRarity.Rare, bossAt.X, bossAt.Y,
            placement: MonsterPlacement.Established, instanceOwned: true);

        if (pack is null || pack.Entries.Count == 0) return;
        int minCount = Math.Max(1, pack.MinCount);
        int maxCount = Math.Max(minCount, pack.MaxCount);
        int count = rng.Next(minCount, maxCount + 1);
        for (int i = 0; i < count; i++)
        {
            int varietyRow = pack.PickVariety(rng);
            if (Monsters.Find(varietyRow.ToString()) is not { Supported: true } guard) continue;
            double angle = i * (Math.Tau / count) + rng.NextDouble() * 0.4;
            int radius = 5 + rng.Next(4);
            var cell = CampaignBossHelpers.RingSpot(player, bossAt, angle, radius);
            await SpawnMonster(player, guard, areaLevel, MonsterRarity.Normal, cell.X, cell.Y,
                placement: MonsterPlacement.Established, instanceOwned: true);
        }
    }

    internal static void OnKaruiTattooBossKilled(KillContext kill)
    {
        if (kill.Player.Layout.Id != Act6Areas.KaruiFortress
            || kill.VarietyId != KaruiTattooBossVariety
            || kill.CreditedByGravebind
            || Environment.GetEnvironmentVariable("Game_DROPS") == "0"
            || kill.Player.Instance is not { } instance
            || !instance.SetState(KaruiTattooDroppedState))
            return;

        var player = kill.Player;
        var at = kill.At;
        kill.Later(async () =>
        {
            if (LiveAreaPlayer(player, instance) is not { } live) return;
            var catalog = ItemsFor(live);
            var pool = TattooCatalogue.All
                .Where(e => !e.IsRunegraft && !e.DropDisabled && !e.EventOnly && !e.HasAdjacency)
                .Select(e => catalog.Find(e.Id))
                .OfType<ItemCatalog.BaseType>()
                .Where(b => b.Supported)
                .ToArray();
            if (pool.Length == 0) return;

            var rng = AreaRng(live);
            var peers = instance.PlayersExcept(live.Id).Prepend(live)
                .Where(p => !p.Closed && !p.LeavingArea && ReferenceEquals(p.Instance, instance))
                .ToArray();
            foreach (var peer in peers)
            {
                if (ClientHasQuestFlag(peer, KaruiTattooQuestFlag)) continue;
                await SetQuestFlags(peer, [KaruiTattooQuestFlag]);
                var chosen = pool[rng.Next(pool.Length)];
                var dropAt = live.Layout.Walkable is { } walk && walk(at.X, at.Y)
                    ? at
                    : live.Layout.Near((at.X + rng.Next(-3, 4), at.Y + rng.Next(-3, 4)));
                var ground = new WorldItemObject(dropAt.X, dropAt.Y, ItemCatalog.Create(chosen, random: rng));
                uint id = instance.Ground.Add(ground, peer);
                await SendGroundItem(peer, id, ground, $"Jadecrafter drops {chosen.Name}", justDropped: true);
            }
        });
    }
}
