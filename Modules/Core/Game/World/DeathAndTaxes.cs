using GameServer.Core.Protocol.Instance;
using GameServer.Data.Terrain.Generation;
using static Game;
using static Program;

internal static class DeathAndTaxes
{
    internal const string Area = "MapWorldsNecropolisUnique";
    const string Objects = "Metadata/Terrain/EndGame/MapDeathAndTaxes/Objects/";
    const string Avatar = "Metadata/Monsters/Skeletons/SkeletonBossMapWest";
    const string Collector = "Metadata/Monsters/AnimatedItem/AnimatedWeaponWest";
    static readonly Store<InstanceState, Encounter> Encounters = new();

    internal sealed record Stage(PlacedTileObject Portal, PlacedTileObject[] Packs);
    sealed class Encounter(Stage[] stages)
    {
        public readonly Stage[] Stages = stages;
        public readonly SemaphoreSlim Gate = new(1, 1);
        public readonly CampaignBossHelpers.ArenaGate?[] Portals = new CampaignBossHelpers.ArenaGate?[stages.Length];
        public readonly List<uint> Collectors = [];
        public int Index;
        public uint Boss;
        public SpawnedMonster? Body;
        public uint Travelling;
        public SpawnedMonster? Traveller;
        public double NextOrder;
        public bool Presented;
        public bool Complete;
    }

    internal static bool IsAvatar(string id) =>
        id.Length == Avatar.Length + 1 && id.StartsWith(Avatar, StringComparison.Ordinal) && id[^1] is >= '1' and <= '4';

    internal static Stage[]? Markers(IReadOnlyList<PlacedTileObject>? objects)
    {
        if (objects is null) return null;
        Stage[] stages = new Stage[4];
        for (int i = 0; i < stages.Length; i++)
        {
            string portal = i == 0 ? "BossSpawner" : $"BossTransformTo{i + 1}Spawner";
            if (objects.FirstOrDefault(point => Is(point, portal)) is not { } at) return null;
            stages[i] = new(at, [.. objects.Where(point => Is(point, $"BossPackSpawner{i + 1}"))]);
        }
        return stages;
    }

    static bool Is(PlacedTileObject point, string suffix) =>
        string.Equals(point.Type, Objects + suffix, StringComparison.OrdinalIgnoreCase);

    public static async Task Enter(Player player)
    {
        if (player.Layout.Id != Area || player.Instance is not { } instance
            || Markers(player.Layout.Level?.RoomObjects) is not { } stages) return;
        var encounter = Encounters.GetValue(instance, _ => new(stages));
        await encounter.Gate.WaitAsync();
        try
        {
            if (encounter.Presented || !ReferenceEquals(player.Instance, instance) || player.Closed || player.LeavingArea) return;
            for (int i = 0; i < stages.Length; i++)
            {
                if (encounter.Portals[i] is not null) continue;
                var marker = stages[i].Portal;
                encounter.Portals[i] = await CampaignBossHelpers.CreateGate(player, marker.Type,
                    new(marker.Type, marker.Model, marker.X, marker.Y, marker.Rotation, marker.Z, marker.Code),
                    startLocked: false, lockedState: 2, unlockedState: 1);
            }
            encounter.Presented = true;
        }
        finally
        {
            encounter.Gate.Release();
        }
    }

    public static async Task Tick(Player player)
    {
        if (player.Instance is not { } instance || !Encounters.TryGetValue(instance, out var encounter)
            || !encounter.Presented || encounter.Complete || player.PlayerLife == 0 || !encounter.Gate.Wait(0)) return;
        var area = player.Area;
        bool Current() => ReferenceEquals(player.Area, area) && !player.Closed && !player.LeavingArea;
        try
        {
            double now = AreaTime(player);
            var at = player.Walk.Position(now);
            if (encounter.Body is null)
            {
                var first = encounter.Stages[0].Portal;
                if (Dist(at, (first.X, first.Y)) <= 35) await SpawnForm(player, encounter, 0, Current);
                return;
            }

            if (encounter.Body is not { Dead: true } corpse) return;
            int next = encounter.Index + 1;
            if (next == encounter.Stages.Length)
            {
                await CampaignBossHelpers.RetireMonsters(player, encounter.Collectors);
                encounter.Complete = true;
                return;
            }

            if (encounter.Traveller is null)
            {
                if (corpse.Variety is not { Supported: true } variety) return;
                var from = corpse.Walk.Position(now);
                uint id = await SpawnMonster(player, variety, corpse.Level, MonsterRarity.Unique, from.X, from.Y,
                    log: false, ownedCurrent: Current, scripted: true, nonBlocking: true, ownedMaximumLife: 1,
                    owned: (_, monster) =>
                    {
                        monster.DamageImmune = true;
                        monster.NoRewards = true;
                        encounter.Traveller = monster;
                    });
                if (id == 0) return;
                encounter.Travelling = id;
                await CampaignBossHelpers.RetireMonsters(player, [encounter.Boss]);
                return;
            }

            var traveller = encounter.Traveller!;
            var portal = encounter.Stages[next].Portal;
            var position = traveller.Walk.Position(now);
            if (Dist(position, (portal.X, portal.Y)) <= 9)
            {
                if (await SpawnForm(player, encounter, next, Current))
                {
                    uint previous = encounter.Travelling;
                    encounter.Travelling = 0;
                    encounter.Traveller = null;
                    await CampaignBossHelpers.RetireMonsters(player, [previous]);
                }
                return;
            }

            if (now < encounter.NextOrder || Dist(position, at) > 85 || Dist(position, at) <= 3) return;
            encounter.NextOrder = now + 0.5;
            await SendMonsterAction(player, encounter.Travelling, traveller, traveller.ActionGeneration, () =>
            {
                double placed = AreaTime(player);
                var start = traveller.Walk.Order(at.X, at.Y, placed);
                return InstanceProtocol.ActionStarted(encounter.Travelling, start.X, start.Y, at.X, at.Y,
                    0x2909, traveller.NextSequence(), player.MonsterOrderFlags);
            });
        }
        finally
        {
            encounter.Gate.Release();
        }
    }

    static async Task<bool> SpawnForm(Player player, Encounter encounter, int phase, Func<bool> current)
    {
        if (Monsters.Find(Avatar + (phase + 1)) is not { Supported: true } variety) return false;
        var stage = encounter.Stages[phase];
        var portal = stage.Portal;
        byte level = (byte)Math.Clamp(MapLevel(player), 1, 100);
        uint id = await SpawnMonster(player, variety, level, MonsterRarity.Unique, portal.X, portal.Y,
            log: false, ownedCurrent: current, owned: (_, monster) =>
            {
                encounter.Body = monster;
                monster.Aggro = true;
            });
        if (id == 0) return false;

        encounter.Boss = id;
        encounter.Index = phase;
        if (encounter.Portals[phase] is { } marker)
            await CampaignBossHelpers.SetGateLocked(player, marker, true);
        for (int i = 0; i < stage.Packs.Length && current(); i++)
        {
            var at = stage.Packs[i];
            if (Monsters.Find(Collector + ((phase * 2 + i) % 8 + 1)) is not { Supported: true } collector) continue;
            uint add = await SpawnMonster(player, collector, level, MonsterRarity.Normal, at.X, at.Y,
                log: false, ownedCurrent: current, owned: (_, monster) => { monster.Aggro = true; monster.NoRewards = true; });
            if (add != 0) encounter.Collectors.Add(add);
        }
        return true;
    }

    static int MapLevel(Player player) => MapRunOf(player) is { Area.Level: > 0 } run
        ? run.Area.Level : ServerLevels.PlayedLevel(Area, player.Seed);
}
